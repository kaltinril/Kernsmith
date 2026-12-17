using KernSmith.Atlas;
using KernSmith.Font.Models;
using KernSmith.Output;
using KernSmith.Output.Model;
using KernSmith.Rasterizer;

namespace KernSmith;

/// <summary>
/// A live glyph-addition session (phase 183): the font is parsed once (unfiltered, so any
/// character the font contains stays addable), the rasterizer stays loaded, and the MaxRects
/// free-rectangle state is held between calls — so each <see cref="AddGlyphs(string)"/> costs
/// work proportional to the glyphs being added, never to the font or the atlas. Glyphs that
/// are already placed never move ("stable packing"): the caller can blit
/// <see cref="AddedGlyph"/> bytes straight into a live GPU texture.
/// </summary>
/// <remarks>
/// <para><b>Not thread-safe.</b> All members must be called from one thread at a time.</para>
/// <para>Created via <see cref="BmFont.BeginIncremental(byte[], FontGeneratorOptions?, AdditionOverflowPolicy, IncrementalAtlas?)"/> (empty session; the first
/// <see cref="AddGlyphs(string)"/> sizes the atlas exactly as
/// <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/>
/// would) or <see cref="BmFont.ResumeIncremental(byte[], FontGeneratorOptions, BmFontModel, AdditionOverflowPolicy)"/> (occupancy recovered from an existing
/// <see cref="BmFontModel"/>). Begin with an <see cref="IncrementalAtlas"/> to share one atlas
/// with other fonts; page size and count are then the shared atlas's.</para>
/// <para>Additions always pack with MaxRects. A <see cref="PackingAlgorithm.Skyline"/>
/// configuration — or a custom <see cref="FontGeneratorOptions.Packer"/> — falls back to
/// MaxRects for additions: arbitrary packer state cannot be reconstructed from occupied
/// rectangles, but existing placements stay valid; only the placement strategy for new
/// glyphs differs.</para>
/// </remarks>
public sealed class BmFontIncrementalSession : IDisposable
{
    /// <summary>A kerning pair touching the indexed codepoint. Amount is pre-scaled pixels
    /// when the index was built from rasterizer pairs, else raw font design units.</summary>
    private readonly record struct IndexedKerningPair(int Left, int Right, int Amount);

    private readonly PreparedRasterization _prepared;
    private readonly FontGeneratorOptions _options;
    private readonly IncrementalAtlas _atlas;
    private readonly HashSet<int> _availableCodepoints;
    private readonly HashSet<int> _present = new();
    private readonly List<CharEntry> _chars = new();
    private readonly List<KerningEntry> _kerning = new();
    private readonly List<FractionalCharMetrics> _fractional = new();
    private readonly int _advanceAdjustX;

    // Variants (e.g. the drop-shadow silhouette), in options.Variants order: each holds one
    // glyph per main char, on the same pages, built from the same rasterization batch.
    private readonly IReadOnlyList<AtlasVariant> _variants;
    private readonly IGlyphPostProcessor[] _variantProcessors;
    private readonly List<CharEntry>[] _variantChars;

    // Resume-only: reused verbatim in CurrentModel so a resumed session keeps referring
    // to the caller's existing page files and info block.
    private readonly InfoBlock? _existingInfo;
    private readonly IReadOnlyList<PageEntry>? _existingPages;
    private InfoBlock?[]? _existingVariantInfo;

    // Kerning index: codepoint -> pairs touching it, built once on the first rasterization
    // (which is when rasterizer-provided pair availability is known).
    private Dictionary<int, List<IndexedKerningPair>>? _kerningIndex;
    private bool _kerningPreScaled;

    private EqualizedSpan? _equalizeTarget;
    private (int LineHeight, int BaseLine)? _lineMetrics;
    private bool _fallbackResolved;
    private BmFontModel? _cachedModel;
    private IReadOnlyDictionary<string, BmFontModel>? _cachedVariantModels;
    // Page geometry the cached model was built with: in a shared atlas another font can
    // grow the page or add one, which must invalidate this font's model too.
    private (int Width, int Height, int Count) _cachedGeometry;
    private bool _disposed;

    private BmFontIncrementalSession(
        PreparedRasterization prepared,
        FontGeneratorOptions options,
        IncrementalAtlas atlas,
        InfoBlock? existingInfo,
        IReadOnlyList<PageEntry>? existingPages)
    {
        _prepared = prepared;
        _options = options;
        _atlas = atlas;
        _existingInfo = existingInfo;
        _existingPages = existingPages;
        _availableCodepoints = new HashSet<int>(prepared.FontInfo.AvailableCodepoints);
        _advanceAdjustX = (int)Math.Round(options.AdvanceAdjustX, MidpointRounding.AwayFromZero);
        _variants = options.Variants ?? Array.Empty<AtlasVariant>();
        _variantProcessors = _variants.Select(BmFont.CreateVariantProcessor).ToArray();
        _variantChars = _variants.Select(_ => new List<CharEntry>()).ToArray();
    }

    /// <summary>Current page width in pixels; 0 before the first <see cref="AddGlyphs(string)"/> of a begin-session.</summary>
    public int PageWidth => _atlas.State?.PageWidth ?? 0;

    /// <summary>Current page height in pixels; 0 before the first <see cref="AddGlyphs(string)"/> of a begin-session.</summary>
    public int PageHeight => _atlas.State?.PageHeight ?? 0;

    /// <summary>Current page count; 0 before the first <see cref="AddGlyphs(string)"/> of a begin-session.</summary>
    public int PageCount => _atlas.State?.PageCount ?? 0;

    internal static BmFontIncrementalSession Begin(
        byte[] fontData, FontGeneratorOptions options, AdditionOverflowPolicy overflowPolicy)
        => Begin(fontData, options, new IncrementalAtlas(options.MaxTextureWidth, options.MaxTextureHeight, overflowPolicy));

    /// <summary>
    /// Starts an empty session packing into <paramref name="atlas"/>, which may already hold
    /// other fonts' glyphs. The session joins the atlas's members.
    /// </summary>
    internal static BmFontIncrementalSession Begin(
        byte[] fontData, FontGeneratorOptions options, IncrementalAtlas atlas)
    {
        // Unfiltered parse (F7): a charset-subsetted parse would silently drop
        // later-added characters and their kerning pairs.
        var prepared = PreparedRasterization.Prepare(
            fontData, options, systemFontName: null, subsetToCharacterSet: false);
        try
        {
            var session = new BmFontIncrementalSession(prepared, options, atlas,
                existingInfo: null, existingPages: null);
            atlas.AddMember(session);
            return session;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    internal static BmFontIncrementalSession Resume(
        byte[] fontData, FontGeneratorOptions options, BmFontModel existing,
        IReadOnlyDictionary<string, BmFontModel>? existingVariants, AdditionOverflowPolicy overflowPolicy)
    {
        // A wrong-options resume must fail loudly: padding/spacing shape both the occupied
        // geometry and every future CharEntry, so a mismatch would silently corrupt the atlas.
        if (options.Padding != existing.Info.Padding)
            throw new ArgumentException(
                $"Options padding {options.Padding} does not match the existing model's padding " +
                $"{existing.Info.Padding}. Resume must use the same options the model was generated with.",
                nameof(options));
        if (options.Spacing != existing.Info.Spacing)
            throw new ArgumentException(
                $"Options spacing {options.Spacing} does not match the existing model's spacing " +
                $"{existing.Info.Spacing}. Resume must use the same options the model was generated with.",
                nameof(options));
        // External BMFont .fnt files may carry a negative size (match-char-height mode),
        // so the magnitude is compared; KernSmith itself writes options.Size verbatim.
        if (Math.Abs(Math.Abs(existing.Info.Size) - options.Size) > 0.001f)
            throw new ArgumentException(
                $"Options size {options.Size} does not match the existing model's size " +
                $"{existing.Info.Size}. Resume must use the same options the model was generated with.",
                nameof(options));
        if (options.Outline != existing.Info.Outline)
            throw new ArgumentException(
                $"Options outline {options.Outline} does not match the existing model's outline " +
                $"{existing.Info.Outline}. Resume must use the same options the model was generated with.",
                nameof(options));
        if (existing.Common.ScaleW <= 0 || existing.Common.ScaleH <= 0)
            throw new ArgumentException(
                $"Existing model has invalid page dimensions {existing.Common.ScaleW}x{existing.Common.ScaleH}.",
                nameof(existing));

        var prepared = PreparedRasterization.Prepare(
            fontData, options, systemFontName: null, subsetToCharacterSet: false);
        try
        {
            var atlas = new IncrementalAtlas(options.MaxTextureWidth, options.MaxTextureHeight, overflowPolicy);
            var session = new BmFontIncrementalSession(prepared, options, atlas,
                existingInfo: existing.Info, existingPages: existing.Pages);
            atlas.AddMember(session);

            var padding = options.Padding;

            foreach (var c in existing.Characters)
            {
                session._present.Add(c.Id);
                session._chars.Add(c);
            }
            if (existingVariants is not null && session._variants.Count > 0)
            {
                session._existingVariantInfo = new InfoBlock?[session._variants.Count];
                for (var i = 0; i < session._variants.Count; i++)
                {
                    var variantModel = existingVariants[session._variants[i].Name];
                    session._existingVariantInfo[i] = variantModel.Info;
                    session._variantChars[i].AddRange(variantModel.Characters);
                }
            }
            atlas.State = atlas.Rebuild(
                existing.Common.ScaleW, existing.Common.ScaleH, existing.Common.Pages);
            session._kerning.AddRange(existing.KerningPairs);
            if (existing.Extended?.FractionalMetrics is { } existingFractional)
                session._fractional.AddRange(existingFractional);

            // Line metrics come from the model so added CharEntries stay consistent with
            // the existing atlas (yoffset is relative to the same base line).
            session._lineMetrics = (existing.Common.LineHeight, existing.Common.Base);

            // The equalized cell is recoverable from any char (F3): every cell has the same top
            // row (its yoffset) and height. ForceOffsetsToZero hides the top, which is the line
            // top (0) unless a glyph reached above the line.
            if (options.EqualizeCellHeights && existing.Characters.Count > 0)
            {
                var c = existing.Characters[0];
                var top = options.ForceOffsetsToZero ? 0 : c.YOffset + padding.Up;
                session._equalizeTarget = new EqualizedSpan(top, top + c.Height - padding.Up - padding.Down);
            }

            return session;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Adds the unique characters of <paramref name="characters"/> to the atlas.
    /// Characters already in the session are reported in
    /// <see cref="GlyphAdditionResult.AlreadyPresent"/>; characters the font cannot render
    /// land in <see cref="GlyphAdditionResult.FailedCodepoints"/>. Surrogate pairs are
    /// interpreted as single codepoints.
    /// </summary>
    public GlyphAdditionResult AddGlyphs(string characters)
    {
        ArgumentNullException.ThrowIfNull(characters);

        var codepoints = new List<int>(characters.Length);
        var seen = new HashSet<int>();
        foreach (var cp in CharacterSet.EnumerateCodepoints(characters))
        {
            if (seen.Add(cp))
                codepoints.Add(cp);
        }

        return AddGlyphsCore(codepoints);
    }

    /// <summary>
    /// Adds the given unique codepoints to the atlas. See <see cref="AddGlyphs(string)"/>.
    /// </summary>
    public GlyphAdditionResult AddGlyphs(IEnumerable<int> codepoints)
    {
        ArgumentNullException.ThrowIfNull(codepoints);

        var list = new List<int>();
        var seen = new HashSet<int>();
        foreach (var cp in codepoints)
        {
            if (seen.Add(cp))
                list.Add(cp);
        }

        return AddGlyphsCore(list);
    }

    private GlyphAdditionResult AddGlyphsCore(List<int> requested)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // A begin-session's first add appends the configured fallback character, exactly
        // as PreparedRasterization.ResolveCodepoints does for Generate (FallbackCodepoint
        // takes precedence over FallbackCharacter). A resumed model already contains its
        // fallback.
        if (_existingInfo is null && !_fallbackResolved)
        {
            _fallbackResolved = true;
            var fallback = _options.FallbackCodepoint
                ?? (_options.FallbackCharacter.HasValue ? (int)_options.FallbackCharacter.Value : (int?)null);
            if (fallback.HasValue && !requested.Contains(fallback.Value)
                && _availableCodepoints.Contains(fallback.Value))
            {
                requested.Add(fallback.Value);
            }
        }

        var alreadyPresent = new List<int>();
        var failed = new List<int>();
        var toAdd = new List<int>(requested.Count);
        foreach (var cp in requested)
        {
            if (_present.Contains(cp))
                alreadyPresent.Add(cp);
            else if (!_availableCodepoints.Contains(cp))
                failed.Add(cp);
            else
                toAdd.Add(cp);
        }

        if (toAdd.Count == 0)
            return EmptyResult(failed, alreadyPresent);

        // Canonical ascending order, matching CharacterSet.Resolve in Generate: the packer's
        // height sort is stable, so batch order is the tie-breaker for equal-sized glyphs —
        // this keeps AddGlyphs("ASDF") placement-identical to Generate("ASDF") regardless of
        // the order the caller listed the characters in.
        toAdd.Sort();

        // Rasterize through the cached pipeline. _equalizeTarget is null on a begin-session's
        // first add — that batch establishes the target below. A glyph taller than an
        // established target throws InvalidOperationException before any state changes.
        var raster = _prepared.RasterizeAndProcess(toAdd, _equalizeTarget);
        foreach (var cp in raster.FailedCodepoints)
            failed.Add(cp);

        // Phase 78F outline empty-glyph substitution already ran inside RasterizeAndProcess.
        var glyphs = raster.Glyphs;

        if (glyphs.Count == 0)
            return EmptyResult(failed, alreadyPresent);

        // A begin-session's first equalized batch with visible glyphs establishes the
        // session's cell (the line box grown to cover them). A whitespace-only batch must not:
        // its cell is the bare line box, and a later glyph reaching outside it would throw, so
        // the target stays unestablished until a batch with ink arrives.
        if (_options.EqualizeCellHeights && _equalizeTarget is null)
        {
            var visible = false;
            foreach (var g in glyphs)
                visible |= g.Width > 0 && g.BitmapData.Any(v => v != 0);
            if (visible)
                _equalizeTarget = raster.EqualizedSpan;
        }

        _lineMetrics ??= BmFontModelBuilder.ComputeLineMetrics(
            _prepared.FontInfo, (float)(_prepared.EffectiveSize * BmFontModelBuilder.DpiScale(_prepared.Options)),
            raster.RasterizerFontMetrics, _options.HeightPercent);

        _kerningIndex ??= BuildKerningIndex(raster.RasterizerKerningPairs, raster.RasterizerKerningAdjustments);

        // Packed rect = glyph + padding + spacing, exactly as Generate builds them.
        var padding = _options.Padding;
        var spacing = _options.Spacing;

        // A routed Channels layout: build the outline/shadow layers for the added glyphs only,
        // size each cell as the union of glyph and layers, and compose into the layout, as
        // Generate does. Without a layout, glyphs pass through untouched.
        Dictionary<int, byte[]>? composed = null;
        if (BmFont.ShouldApplyChannelConfig(_options) && _options.Channels is { } channels)
        {
            var (outlineLayers, shadowLayers) = BmFont.BuildChannelLayers(glyphs, _options, raster.ChannelOutlineMasks);
            if (outlineLayers is not null || shadowLayers is not null)
            {
                composed = new Dictionary<int, byte[]>(glyphs.Count);
                var cells = new List<RasterizedGlyph>(glyphs.Count);
                for (var i = 0; i < glyphs.Count; i++)
                {
                    var cell = ChannelCompositor.Cell(glyphs[i], outlineLayers?[i], shadowLayers?[i]);
                    composed[glyphs[i].Codepoint] = ChannelCompositor.Compose(glyphs[i], outlineLayers?[i], shadowLayers?[i], channels);
                    cells.Add(cell);
                }
                glyphs = cells;
            }
            else
            {
                // Outline channels with no outline width fall back to glyph coverage.
                composed = new Dictionary<int, byte[]>(glyphs.Count);
                foreach (var g in glyphs)
                    composed[g.Codepoint] = ChannelCompositor.Compose(g, null, null, channels);
            }
        }

        // Source 0 is the main font; source v + 1 is variant v, built from the batch's bare
        // pre-effect glyphs (index-aligned with glyphs) exactly as Generate builds it. All
        // sources pack in one batch, so a variant glyph is never committed without its main glyph.
        var items = new List<(GlyphRect Rect, int Source, RasterizedGlyph Glyph)>(glyphs.Count * (1 + _variants.Count));
        foreach (var g in glyphs)
            items.Add((PackedRect(g), 0, g));
        for (var v = 0; v < _variants.Count; v++)
        {
            foreach (var raw in raster.RawGlyphsForVariants!)
            {
                var g = _variantProcessors[v].Process(raw);
                items.Add((PackedRect(g), v + 1, g));
            }
        }

        // Height-desc, width-desc, stable — the same order as MaxRectsPacker.SortForPacking.
        var sorted = items
            .OrderByDescending(x => x.Rect.Height)
            .ThenByDescending(x => x.Rect.Width)
            .ToList();

        var createdInitialState = false;
        if (_atlas.State is null)
        {
            // Sized over main and variant rects together, as Generate sizes a variant atlas.
            _atlas.State = CreateInitialState(sorted.Select(x => x.Rect).ToList());
            createdInitialState = true;
        }
        var packState = _atlas.State;

        // Transactional batch: nothing is committed to session state until every
        // placement succeeds, so a mid-batch overflow (Throw policy, Grow at the
        // maximum size, or a glyph larger than a whole page) leaves the session exactly
        // at its pre-batch state. The pack state — already mutated by the batch's successful placements — is rebuilt
        // from the committed occupancy of every font in the atlas, the same reconstruction
        // Resume performs.
        var preBatchWidth = packState.PageWidth;
        var preBatchHeight = packState.PageHeight;
        var preBatchPages = packState.PageCount;
        var pageGrown = false;
        var added = new List<AddedGlyph>(glyphs.Count);
        var variantAdded = _variants.Select(_ => new List<AddedGlyph>(glyphs.Count)).ToArray();
        try
        {
            foreach (var (rect, source, g) in sorted)
            {
                var placement = packState.TryPlace(rect) ?? PlaceWithOverflow(packState, rect, ref pageGrown);

                // CharEntry construction shares BmFontModelBuilder's helper, using the
                // session's held base line so entries stay consistent with the existing atlas.
                var charEntry = BmFontModelBuilder.BuildCharEntry(
                    g, placement, _options, _lineMetrics.Value.BaseLine, _advanceAdjustX, channel: 15);

                if (source > 0)
                {
                    variantAdded[source - 1].Add(new AddedGlyph(
                        g.Codepoint, g.Width, g.Height, placement.PageIndex, placement.X, placement.Y,
                        charEntry, g.BitmapData, g.Format, g.Pitch));
                    continue;
                }

                added.Add(composed is not null
                    ? new AddedGlyph(
                        g.Codepoint, g.Width, g.Height, placement.PageIndex, placement.X, placement.Y,
                        charEntry, composed[g.Codepoint], PixelFormat.Rgba32, g.Width * 4)
                    : new AddedGlyph(
                        g.Codepoint, g.Width, g.Height, placement.PageIndex, placement.X, placement.Y,
                        charEntry, g.BitmapData, g.Format, g.Pitch));
            }
        }
        catch
        {
            _atlas.State = createdInitialState
                ? null
                : _atlas.Rebuild(preBatchWidth, preBatchHeight, preBatchPages);
            throw;
        }

        // All placements succeeded — commit the batch.
        var addedSet = new HashSet<int>(added.Count);
        foreach (var a in added)
        {
            _chars.Add(a.Char);
            _present.Add(a.Codepoint);
            addedSet.Add(a.Codepoint);
            if (raster.FractionalMetrics is { } fractional && fractional.TryGetValue(a.Codepoint, out var f))
                _fractional.Add(BmFontModelBuilder.FractionalEntry(a.Codepoint, f, _options));
        }
        var newKerning = ComputeKerningDelta(addedSet);
        _kerning.AddRange(newKerning);

        var variantAddedByName = new Dictionary<string, IReadOnlyList<AddedGlyph>>(_variants.Count);
        for (var v = 0; v < _variants.Count; v++)
        {
            foreach (var a in variantAdded[v])
                _variantChars[v].Add(a.Char);
            variantAddedByName[_variants[v].Name] = variantAdded[v];
        }

        _cachedModel = null;
        _cachedVariantModels = null;

        return new GlyphAdditionResult(
            added, newKerning, failed, alreadyPresent, pageGrown, PageWidth, PageHeight, PageCount,
            variantAddedByName);

        GlyphRect PackedRect(RasterizedGlyph g) => new(
            g.Codepoint,
            g.Width + padding.Left + padding.Right + spacing.Horizontal,
            g.Height + padding.Up + padding.Down + spacing.Vertical);
    }

    private GlyphAdditionResult EmptyResult(List<int> failed, List<int> alreadyPresent)
    {
        var variantAdded = new Dictionary<string, IReadOnlyList<AddedGlyph>>(_variants.Count);
        foreach (var variant in _variants)
            variantAdded[variant.Name] = Array.Empty<AddedGlyph>();
        return new GlyphAdditionResult(
            Array.Empty<AddedGlyph>(), Array.Empty<KerningEntry>(),
            failed, alreadyPresent, pageGrown: false, PageWidth, PageHeight, PageCount, variantAdded);
    }

    /// <summary>
    /// Appends this font's committed occupancy: occupied rect = char + this font's spacing
    /// (padding is already inside Char.Width/Height). Read by
    /// <see cref="IncrementalAtlas.Rebuild"/> for Resume and the mid-batch rollback.
    /// </summary>
    internal void CollectOccupancy(List<OccupiedRect> occupied)
    {
        var spacing = _options.Spacing;
        foreach (var chars in _variantChars.Prepend(_chars))
        {
            foreach (var c in chars)
            {
                occupied.Add(new OccupiedRect(
                    c.Page, c.X, c.Y,
                    c.Width + spacing.Horizontal,
                    c.Height + spacing.Vertical));
            }
        }
    }

    /// <summary>
    /// The full BMFont model for everything added so far. Round-trips through the standard
    /// formatters/readers like a <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/> model. Materialized on demand
    /// and cached; each <see cref="AddGlyphs(string)"/> invalidates the cache.
    /// </summary>
    public BmFontModel CurrentModel
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureModels();
            return _cachedModel!;
        }
    }

    private void EnsureModels()
    {
        var geometry = (PageWidth, PageHeight, PageCount);
        if (_cachedModel is null || _cachedVariantModels is null || _cachedGeometry != geometry)
        {
            (_cachedModel, _cachedVariantModels) = BuildModels();
            _cachedGeometry = geometry;
        }
    }

    /// <summary>
    /// The model of each <see cref="FontGeneratorOptions.Variants"/> item for everything added so
    /// far, keyed by <see cref="AtlasVariant.Name"/>, as <see cref="BmFontResult.VariantModels"/>
    /// holds them for a full generation. Variant glyphs share the main font's pages. Empty when
    /// the font has no variants. Materialized and cached like <see cref="CurrentModel"/>.
    /// </summary>
    public IReadOnlyDictionary<string, BmFontModel> CurrentVariantModels
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureModels();
            return _cachedVariantModels!;
        }
    }

    /// <summary>
    /// Returns the BMFont descriptor in text format for a variant, as
    /// <see cref="BmFontResult.GetVariantFntText(string)"/> does for a full generation.
    /// </summary>
    /// <param name="variantName">The variant's name, as keyed in <see cref="CurrentVariantModels"/>.</param>
    /// <returns>The <c>.fnt</c> text for the requested variant.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no variant with the given name exists.</exception>
    public string GetVariantFntText(string variantName)
    {
        if (!CurrentVariantModels.TryGetValue(variantName, out var variantModel))
            throw new KeyNotFoundException(
                $"No variant named \"{variantName}\" was found. Available variants: {string.Join(", ", CurrentVariantModels.Keys)}");

        return new TextFormatter().FormatText(variantModel);
    }

    /// <summary>
    /// Returns the BMFont descriptor in text format for everything added so far, as
    /// <see cref="BmFontResult.FntText"/> does for a full generation (the text of
    /// <see cref="CurrentModel"/>).
    /// </summary>
    /// <remarks>
    /// After one <see cref="AddGlyphs(string)"/> it has the lines of a
    /// <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/> of the same characters, but the
    /// char, kerning and kernsmithchar lines are in the order the glyphs were placed, not by
    /// codepoint. Glyphs added later are placed in the space left, so their positions and the page
    /// size differ from a full generation's. <c>info face</c> is the font's own family name, as in a
    /// full generation (not the name it was registered or resolved under); a resumed session keeps
    /// the existing model's info line and page file names. The page file names are the session's
    /// default <c>{FamilyName}_{index}</c> plus the texture extension: KernSmith writes no page
    /// files for a session, so rename them to the files you save, and in a shared
    /// <see cref="IncrementalAtlas"/> each font names the shared pages after its own family. A
    /// session begun empty has no pages or chars before its first add, and <c>lineHeight</c> and
    /// <c>base</c> are 0 until then.
    /// </remarks>
    /// <returns>The <c>.fnt</c> text.</returns>
    public string GetFntText() => new TextFormatter().FormatText(CurrentModel);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _prepared.Dispose();
    }

    // ---------------------------------------------------------------
    // Packing
    // ---------------------------------------------------------------

    /// <summary>
    /// Computes the initial page size for a begin-session's first add exactly as
    /// <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/> does: estimate, size constraints, and the
    /// AutofitTexture verify+bump.
    /// </summary>
    private MaxRectsState CreateInitialState(IReadOnlyList<GlyphRect> sortedRects)
    {
        // A region atlas's page is the caller's whole texture; only the region is free.
        if (_atlas.Region is not null)
            return _atlas.CreateState(_atlas.MaxWidth, _atlas.MaxHeight, 1);

        // The atlas cap replaces the font's own MaxTexture*: they are equal for a single-font
        // session, and a shared atlas ignores each font's. The clamp bounds AutofitTexture's
        // bump, which reads the font's options.
        var sizingOptions = AtlasSizeEstimator.BuildSizingOptions(_options) with
        {
            MaxWidth = _atlas.MaxWidth,
            MaxHeight = _atlas.MaxHeight,
            AllowNonSquare = _atlas.MaxWidth != _atlas.MaxHeight,
        };
        var (pageWidth, pageHeight) = AtlasSizeEstimator.ComputeInitialPageSize(
            sortedRects, _options, sizingOptions,
            (w, h) => FitsOnOnePage(sortedRects, w, h));

        return new MaxRectsState(Math.Min(pageWidth, _atlas.MaxWidth), Math.Min(pageHeight, _atlas.MaxHeight), 1);
    }

    private static bool FitsOnOnePage(IReadOnlyList<GlyphRect> sortedRects, int pageWidth, int pageHeight)
    {
        var candidate = new MaxRectsState(pageWidth, pageHeight, 1);
        foreach (var rect in sortedRects)
        {
            if (candidate.TryPlace(rect) is null)
                return false;
        }
        return true;
    }

    private GlyphPlacement PlaceWithOverflow(MaxRectsState state, GlyphRect rect, ref bool pageGrown)
    {
        switch (_atlas.OverflowPolicy)
        {
            case AdditionOverflowPolicy.Throw:
                throw new AtlasPackingException(
                    $"Glyph U+{rect.Id:X4} ({rect.Width}x{rect.Height}) does not fit in the atlas " +
                    (_atlas.Region is { } region
                        ? $"region ({region.X},{region.Y} {region.Width}x{region.Height}) "
                        : "") +
                    $"({state.PageWidth}x{state.PageHeight}, {state.PageCount} page(s)) and the " +
                    $"overflow policy is {nameof(AdditionOverflowPolicy.Throw)}.");

            case AdditionOverflowPolicy.NewPage:
                return PlaceOnNewPage(state, rect);

            default: // AdditionOverflowPolicy.Grow or GrowThenNewPage
                {
                    while (true)
                    {
                        var width = state.PageWidth;
                        var height = state.PageHeight;

                        // POT-double the smaller growable dimension (mirroring the
                        // AutofitTexture bump), capped at the configured maximums.
                        var (newWidth, newHeight) = AtlasSizeEstimator.BumpSize(
                            width, height, powerOfTwo: true,
                            _atlas.MaxWidth, _atlas.MaxHeight);

                        if (newWidth == width && newHeight == height)
                        {
                            if (_atlas.OverflowPolicy == AdditionOverflowPolicy.GrowThenNewPage)
                                return PlaceOnNewPage(state, rect);
                            throw new AtlasPackingException(
                                $"Glyph U+{rect.Id:X4} ({rect.Width}x{rect.Height}) does not fit and the atlas " +
                                $"is already at its maximum size ({width}x{height}, " +
                                $"MaxTextureWidth={_atlas.MaxWidth}, MaxTextureHeight={_atlas.MaxHeight}).");
                        }

                        state.Grow(newWidth, newHeight);
                        pageGrown = true;

                        var placement = state.TryPlace(rect);
                        if (placement is not null)
                            return placement.Value;
                    }
                }
        }
    }

    private static GlyphPlacement PlaceOnNewPage(MaxRectsState state, GlyphRect rect)
    {
        state.AddPage();
        var placement = state.TryPlace(rect);
        if (placement is null)
            throw new AtlasPackingException(
                $"Glyph U+{rect.Id:X4} ({rect.Width}x{rect.Height}) is larger than an entire " +
                $"{state.PageWidth}x{state.PageHeight} page.");
        return placement.Value;
    }

    // ---------------------------------------------------------------
    // Kerning
    // ---------------------------------------------------------------

    private Dictionary<int, List<IndexedKerningPair>> BuildKerningIndex(
        IReadOnlyList<ScaledKerningPair>? rasterizerKerningPairs,
        IReadOnlyList<ScaledKerningAdjustment>? kerningAdjustments)
    {
        var index = new Dictionary<int, List<IndexedKerningPair>>();

        // Mirror BmFontModelBuilder's preference: rasterizer-provided pre-scaled pairs
        // when available, else the font tables' pairs (scaled at delta time). With the
        // backend's spacing corrections (BakeHintingIntoKerning) the merge is the model's own,
        // pre-scaled, over the corrections of the first batch: a glyph added later has none.
        if (_options.Kerning && kerningAdjustments is { Count: > 0 })
        {
            _kerningPreScaled = true;
            float metricSize = (float)(_prepared.EffectiveSize * BmFontModelBuilder.DpiScale(_prepared.Options));
            foreach (var entry in BmFontModelBuilder.MergeKerning(_prepared.FontInfo, metricSize, _options, rasterizerKerningPairs, kerningAdjustments, restrictTo: null))
                AddToIndex(index, new IndexedKerningPair(entry.First, entry.Second, entry.Amount));
        }
        else if (_options.Kerning && rasterizerKerningPairs is not null)
        {
            _kerningPreScaled = true;
            foreach (var pair in rasterizerKerningPairs)
                AddToIndex(index, new IndexedKerningPair(pair.LeftCodepoint, pair.RightCodepoint, pair.Amount));
        }
        else if (_options.Kerning && _prepared.FontInfo.KerningPairs.Count > 0)
        {
            foreach (var pair in _prepared.FontInfo.KerningPairs)
                AddToIndex(index, new IndexedKerningPair(pair.LeftCodepoint, pair.RightCodepoint, pair.XAdvanceAdjustment));
        }

        return index;

        static void AddToIndex(Dictionary<int, List<IndexedKerningPair>> index, IndexedKerningPair pair)
        {
            if (!index.TryGetValue(pair.Left, out var leftList))
                index[pair.Left] = leftList = new List<IndexedKerningPair>();
            leftList.Add(pair);

            if (pair.Right == pair.Left)
                return;
            if (!index.TryGetValue(pair.Right, out var rightList))
                index[pair.Right] = rightList = new List<IndexedKerningPair>();
            rightList.Add(pair);
        }
    }

    /// <summary>
    /// Computes the kerning delta for a batch: pairs where one side is newly added and the
    /// counterpart is anywhere in the session (<c>_present</c> already includes the batch).
    /// O(pairs touching the new codepoints), never O(all pairs).
    /// </summary>
    private List<KerningEntry> ComputeKerningDelta(HashSet<int> addedSet)
    {
        var result = new List<KerningEntry>();
        if (_kerningIndex is null || _kerningIndex.Count == 0)
            return result;

        foreach (var codepoint in addedSet)
        {
            if (!_kerningIndex.TryGetValue(codepoint, out var pairs))
                continue;

            foreach (var pair in pairs)
            {
                // Emit each pair once: from its left side, or from its right side only
                // when the left side is not part of this batch.
                if (pair.Left != codepoint && (pair.Right != codepoint || addedSet.Contains(pair.Left)))
                    continue;
                if (!_present.Contains(pair.Left) || !_present.Contains(pair.Right))
                    continue;

                var amount = pair.Amount;
                if (!_kerningPreScaled)
                {
                    amount = (int)Math.Round(
                        (double)amount * _prepared.EffectiveSize * BmFontModelBuilder.DpiScale(_prepared.Options) / _prepared.FontInfo.UnitsPerEm * (_prepared.Options.WidthPercent / 100.0),
                        MidpointRounding.AwayFromZero);
                }
                if (amount == 0)
                    continue;

                result.Add(new KerningEntry(pair.Left, pair.Right, amount));
            }
        }

        return result;
    }

    // ---------------------------------------------------------------
    // Model materialization
    // ---------------------------------------------------------------

    /// <summary>
    /// The main model and, as Generate links them, one model per variant: the same page
    /// geometry, page files and kerning, the variant's own chars, and no fractional metrics.
    /// </summary>
    private (BmFontModel Main, IReadOnlyDictionary<string, BmFontModel> Variants) BuildModels()
    {
        var main = BuildModel();
        var variants = new Dictionary<string, BmFontModel>(_variants.Count);
        if (_variants.Count == 0)
            return (main, variants);

        main = BmFontModelBuilder.WithVariantLinks(main, variantOf: null, variants: _variants.Select(v => v.Name).ToList());
        for (var v = 0; v < _variants.Count; v++)
        {
            var model = new BmFontModel
            {
                Info = _existingVariantInfo?[v] ?? main.Info,
                Common = main.Common,
                Pages = main.Pages,
                Characters = _variantChars[v].ToArray(),
                KerningPairs = main.KerningPairs,
                Extended = BmFontModelBuilder.BuildExtendedMetadata(_options),
            };
            variants[_variants[v].Name] = BmFontModelBuilder.WithVariantLinks(
                model, variantOf: _prepared.FontInfo.FamilyName, variants: null);
        }
        return (main, variants);
    }

    private BmFontModel BuildModel()
    {
        var info = _existingInfo ?? BmFontModelBuilder.BuildInfo(_prepared.FontInfo, _options, _prepared.SuperSampleLevel);
        var (lineHeight, baseLine) = _lineMetrics ?? default;
        var common = BmFontModelBuilder.BuildCommon(
            _options, lineHeight, baseLine, PageWidth, PageHeight, PageCount);

        var (pageStem, pageExtension) = ResolvePageNaming();
        var pages = new List<PageEntry>(PageCount);
        for (var i = 0; i < PageCount; i++)
        {
            if (_existingPages is not null && i < _existingPages.Count)
                pages.Add(_existingPages[i]);
            else
                pages.Add(new PageEntry(i, $"{pageStem}_{i}{pageExtension}"));
        }

        return new BmFontModel
        {
            Info = info,
            Common = common,
            Pages = pages,
            Characters = _chars.ToArray(),
            KerningPairs = _kerning.ToArray(),
            Extended = BmFontModelBuilder.BuildExtendedMetadata(_options, _fractional.Count > 0 ? _fractional.ToArray() : null)
        };
    }

    /// <summary>
    /// Overflow pages of a resumed session keep the existing pages' naming: the stem and
    /// extension come from the last existing page's file name when it follows the
    /// <c>{stem}_{index}.{ext}</c> pattern. Begin-sessions (and unparseable names) use
    /// <c>{FamilyName}_{index}{TextureExtension}</c>, matching full generation.
    /// </summary>
    private (string Stem, string Extension) ResolvePageNaming()
    {
        if (_existingPages is { Count: > 0 })
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                _existingPages[^1].File, @"^(.+)_\d+(\.[^.]+)$");
            if (match.Success)
                return (match.Groups[1].Value, match.Groups[2].Value);
        }

        return (BmFontModelBuilder.PageStem(_prepared.FontInfo.FamilyName), BmFontModelBuilder.TextureExtension(_options));
    }
}
