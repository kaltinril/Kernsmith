using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;
using KernSmith.Atlas;
using KernSmith.Font;
using KernSmith.Font.Models;
using KernSmith.Output;
using KernSmith.Output.Model;
using KernSmith.Rasterizer;

namespace KernSmith;

/// <summary>
/// The main API for generating and loading BMFont bitmap fonts.
/// </summary>
public static class BmFont
{
    private static readonly Lazy<DefaultSystemFontProvider> s_systemFontProvider = new();

    /// <summary>Shared system font provider, used by FontCache.</summary>
    internal static DefaultSystemFontProvider SystemFontProvider => s_systemFontProvider.Value;

    // Key: "FamilyName" or "FamilyName|Style" (lowercase)
    private static readonly ConcurrentDictionary<string, FontLoadResult> s_fontRegistry = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers raw font data (TTF/OTF/WOFF/WOFF2) under a family name so that
    /// <see cref="GenerateFromSystem(string, FontGeneratorOptions?)"/> can resolve it without accessing system fonts.
    /// This is essential on platforms where system fonts are unavailable (e.g., Blazor WASM)
    /// and recommended for cross-platform consistency.
    /// </summary>
    /// <param name="familyName">Font family name (e.g., "Arial").</param>
    /// <param name="fontData">Raw font file bytes.</param>
    /// <param name="style">
    /// Optional style name (e.g., "Bold", "Italic", "Bold Italic").
    /// When null, registers as the default/regular variant.
    /// </param>
    /// <param name="faceIndex">TTC face index (0 for single-face font files).</param>
    public static void RegisterFont(string familyName, byte[] fontData, string? style = null, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        ArgumentNullException.ThrowIfNull(fontData);

        var key = style == null ? familyName : $"{familyName}|{style}";
        s_fontRegistry[key] = new FontLoadResult(fontData, faceIndex);
        FaceCache.Invalidate(familyName);
    }

    /// <summary>
    /// Pre-populates the system font resolver's cache with a consumer-supplied file path for
    /// a family name, so <see cref="GenerateFromSystem(string, FontGeneratorOptions?)"/> can
    /// skip OS-specific resolution (Windows registry, heuristic filename match, full directory
    /// scan) for it entirely. This is the lightweight alternative to <see cref="RegisterFont"/>
    /// for a consumer who already knows where one of its fonts lives on disk but doesn't want
    /// to load its bytes up front.
    /// </summary>
    /// <remarks>
    /// The hint is validated exactly like any other cache or seed-table entry — the file must
    /// exist and its parsed font-table family name must match <paramref name="familyName"/> —
    /// before it is ever trusted. A wrong hint costs one bounded failed check, then normal
    /// resolution proceeds as if no hint had been given; a correct hint skips OS resolution
    /// entirely on the next lookup for that family.
    /// </remarks>
    /// <param name="familyName">Font family name the hint applies to (e.g., "Arial").</param>
    /// <param name="path">Path to the font file believed to contain that family.</param>
    /// <param name="faceIndex">TTC face index (0 for single-face font files).</param>
    public static void HintFontLocation(string familyName, string path, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        ArgumentNullException.ThrowIfNull(path);

        s_systemFontProvider.Value.AddResolvedFontHint(familyName, path, faceIndex);
        FaceCache.Invalidate(familyName);
    }

    /// <summary>
    /// Removes a previously registered font. Returns true if a font was removed.
    /// </summary>
    /// <param name="familyName">Font family name.</param>
    /// <param name="style">Optional style name, or null for the default variant.</param>
    public static bool UnregisterFont(string familyName, string? style = null)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        var key = style == null ? familyName : $"{familyName}|{style}";
        var removed = s_fontRegistry.TryRemove(key, out _);
        FaceCache.Invalidate(familyName);
        return removed;
    }

    /// <summary>
    /// Removes all registered fonts.
    /// </summary>
    public static void ClearRegisteredFonts()
    {
        s_fontRegistry.Clear();
        FaceCache.Clear();
    }

    /// <summary>
    /// Resolves a font family and style to its font bytes and face index the way
    /// <see cref="GenerateFromSystem(string, FontGeneratorOptions?)"/> does: fonts registered with
    /// <see cref="RegisterFont"/> first, then system fonts. Use it to feed a family name to an API
    /// that takes font bytes, such as
    /// <see cref="BeginIncremental(byte[], FontGeneratorOptions?, AdditionOverflowPolicy, IncrementalAtlas?)"/>
    /// or <see cref="ResumeIncremental(byte[], FontGeneratorOptions, BmFontModel, AdditionOverflowPolicy)"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> A registered family gives the registered face of the requested style
    /// ("Bold Italic", "Bold" or "Italic"), else its regular registered face; a bold and italic
    /// request with neither of those registered tries "Bold", then "Italic". When none of these
    /// is registered, the system fonts are tried in the order "Bold Italic", "Bold", "Italic",
    /// regular. A regular face returned for a styled request gets the style synthetically when
    /// generated.</para>
    /// <para><b>Using the result.</b> Set <see cref="FontGeneratorOptions.FaceIndex"/> to
    /// <see cref="FontLoadResult.FaceIndex"/>, and keep <see cref="FontGeneratorOptions.Bold"/> and
    /// <see cref="FontGeneratorOptions.Italic"/> as you would for <c>GenerateFromSystem</c>: a face
    /// that is itself bold or italic is not styled again, and a regular face is styled
    /// synthetically. Pass <paramref name="bold"/> as <c>options.Bold &amp;&amp; !options.ForceSyntheticBold</c>
    /// (and <paramref name="italic"/> likewise), so a forced synthetic style is drawn on the regular
    /// face, as <c>GenerateFromSystem</c> draws it:</para>
    /// <code>
    /// var font = BmFont.ResolveFont("Arial",
    ///     bold: options.Bold &amp;&amp; !options.ForceSyntheticBold,
    ///     italic: options.Italic &amp;&amp; !options.ForceSyntheticItalic)
    ///     ?? throw new FontParsingException("Arial not found");
    /// options.FaceIndex = font.FaceIndex;
    /// using var session = BmFont.BeginIncremental(font.Data, options);
    /// </code>
    /// <para>The glyphs then match <c>GenerateFromSystem</c>'s. One backend difference: for a
    /// regular face of a system font (not a registered one; no style found, no forced synthetic
    /// style) GDI and DirectWrite load the family by name through the operating system in
    /// <c>GenerateFromSystem</c>, but from these bytes in a session; for an installed font both draw
    /// the same glyphs. GDI cannot load a face other than
    /// the first of a font collection (.ttc) from bytes, so a nonzero
    /// <see cref="FontLoadResult.FaceIndex"/> needs another backend there.</para>
    /// <para><see cref="FontLoadResult.Data"/> can be the registered array itself or an array
    /// <see cref="FaceCache"/> keeps, not a copy: do not modify it. With <see cref="FaceCache.Enabled"/> the
    /// resolution is cached per family and style, shared with <c>GenerateFromSystem</c>.</para>
    /// </remarks>
    /// <param name="familyName">Font family name, like "Arial" (case-insensitive).</param>
    /// <param name="bold">Look for a bold face.</param>
    /// <param name="italic">Look for an italic face.</param>
    /// <returns>The font bytes and face index, or null when neither the registered fonts nor the
    /// system fonts have the family.</returns>
    public static FontLoadResult? ResolveFont(string familyName, bool bold = false, bool italic = false)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        return ResolveFontCore(familyName, bold, italic)?.Font;
    }

    /// <summary>
    /// Attempts to load a font from the registry.
    /// </summary>
    private static FontLoadResult? LoadFromRegistry(string familyName, string? styleName = null)
    {
        if (styleName != null && s_fontRegistry.TryGetValue($"{familyName}|{styleName}", out var styled))
            return styled;

        if (s_fontRegistry.TryGetValue(familyName, out var regular))
            return regular;

        return null;
    }

    /// <summary>Generates a BMFont from raw font bytes.</summary>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult Generate(byte[] fontData, FontGeneratorOptions? options = null)
        => GenerateCore(fontData, options, sourceFontFile: null, sourceFontName: null);

    /// <summary>
    /// Generates a BMFont from raw font bytes, letting <see cref="FaceCache"/> reuse the parsed face
    /// and loaded rasterizer across calls that pass the same <paramref name="faceCacheKey"/>.
    /// </summary>
    /// <remarks>
    /// <b>Contract:</b> the same key must always mean the same font bytes, and the caller guarantees
    /// it. On a cache hit the array is not read, hashed or compared: the cached face is used.
    /// A key is independent of any family name, so only <see cref="FaceCache.Clear"/> (or turning
    /// <see cref="FaceCache.Enabled"/> off) drops it. With the cache off this behaves exactly like
    /// <see cref="Generate(byte[], FontGeneratorOptions?)"/>.
    /// </remarks>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes, or null when <see cref="FaceCache.Contains"/>
    /// is true for <paramref name="faceCacheKey"/> (the cached font is used). Null with no cached font throws
    /// <see cref="InvalidOperationException"/>.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <param name="faceCacheKey">A caller-chosen identity for these bytes, such as the font's path or asset name.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult Generate(byte[]? fontData, FontGeneratorOptions? options, string faceCacheKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(faceCacheKey);

        // The cache remembers the bytes per key, so a caller may pass null once FaceCache.Contains(key).
        var bytes = FaceCache.ResolveKeyedBytes(faceCacheKey, fontData)
            ?? throw new InvalidOperationException(
                $"fontData is null and FaceCache holds no font for key '{faceCacheKey}'. Pass the font bytes, " +
                "or check FaceCache.Contains(key) first (the cache must be enabled and not cleared in between).");

        return GenerateCore(bytes, options, sourceFontFile: null, sourceFontName: null,
            faceKey: FaceCache.Enabled ? FaceCache.BytesKey(faceCacheKey) : null);
    }

    #region Incremental sessions (phase 183 — runtime glyph addition with stable packing)

    /// <summary>
    /// Starts an empty <see cref="BmFontIncrementalSession"/> for adding glyphs at runtime.
    /// The font is parsed once without a character-set filter, so any character the font
    /// contains can be added later. The first
    /// <see cref="BmFontIncrementalSession.AddGlyphs(string)"/> call computes the initial
    /// atlas page size exactly as <see cref="Generate(byte[], FontGeneratorOptions?)"/> would for that batch.
    /// </summary>
    /// <remarks>
    /// With <see cref="FontGeneratorOptions.Variants"/>, each added character's variant glyphs pack
    /// into the same pages as its main glyph; see <see cref="BmFontIncrementalSession.CurrentVariantModels"/>
    /// and <see cref="Output.GlyphAdditionResult.VariantAdded"/>.
    /// Not supported in a session (throws <see cref="NotSupportedException"/>):
    /// <see cref="FontGeneratorOptions.Variants"/> with a custom <see cref="FontGeneratorOptions.Channels"/>
    /// layout (as in <see cref="Generate(byte[], FontGeneratorOptions?)"/>), <see cref="FontGeneratorOptions.ChannelPacking"/>,
    /// <see cref="FontGeneratorOptions.TargetRegion"/>, <see cref="FontGeneratorOptions.CustomGlyphs"/>.
    /// A custom <see cref="FontGeneratorOptions.Channels"/> layout is supported: an added glyph has the
    /// same cell, offsets and pixels as in a full <see cref="Generate(byte[], FontGeneratorOptions?)"/>.
    /// A <see cref="PackingAlgorithm.Skyline"/> configuration — or a custom
    /// <see cref="FontGeneratorOptions.Packer"/> — silently uses MaxRects for
    /// additions (arbitrary packer state cannot be reconstructed incrementally).
    /// </remarks>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <param name="overflowPolicy">What to do when a new glyph does not fit (default: grow the page).
    /// With an <paramref name="atlas"/>, the atlas's policy applies; passing a different
    /// non-default policy throws <see cref="ArgumentException"/>.</param>
    /// <param name="atlas">An <see cref="IncrementalAtlas"/> shared with other fonts, or null for
    /// an atlas of this font's own. With an atlas, the font packs into it and the font's own
    /// <see cref="FontGeneratorOptions.MaxTextureWidth"/>/<see cref="FontGeneratorOptions.MaxTextureHeight"/>
    /// are ignored.</param>
    public static BmFontIncrementalSession BeginIncremental(
        byte[] fontData,
        FontGeneratorOptions? options = null,
        AdditionOverflowPolicy overflowPolicy = AdditionOverflowPolicy.Grow,
        IncrementalAtlas? atlas = null)
    {
        ArgumentNullException.ThrowIfNull(fontData);
        options ??= new FontGeneratorOptions();
        ValidateIncrementalOptions(options);
        if (atlas is null)
            return BmFontIncrementalSession.Begin(fontData, options, overflowPolicy);

        if (overflowPolicy != AdditionOverflowPolicy.Grow && overflowPolicy != atlas.OverflowPolicy)
            throw new ArgumentException(
                $"Overflow policy {overflowPolicy} conflicts with the atlas's {atlas.OverflowPolicy}. " +
                "With an atlas, set the policy on the IncrementalAtlas.",
                nameof(overflowPolicy));
        return BmFontIncrementalSession.Begin(fontData, options, atlas);
    }

    /// <summary>
    /// Starts an empty <see cref="BmFontIncrementalSession"/> packing into
    /// <paramref name="atlas"/>, which other fonts may share. See
    /// <see cref="BeginIncremental(byte[], FontGeneratorOptions?, AdditionOverflowPolicy, IncrementalAtlas?)"/>.
    /// </summary>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <param name="atlas">The atlas to pack into; it holds the page-size cap and overflow policy.</param>
    public static BmFontIncrementalSession BeginIncremental(
        byte[] fontData, FontGeneratorOptions? options, IncrementalAtlas atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        return BeginIncremental(fontData, options, atlas.OverflowPolicy, atlas);
    }

    /// <summary>
    /// Resumes a <see cref="BmFontIncrementalSession"/> from an existing model (e.g. a
    /// parsed .fnt or a previous <see cref="Generate(byte[], FontGeneratorOptions?)"/> result): occupancy, page geometry,
    /// character list and kerning are recovered from <paramref name="existing"/>, and new
    /// glyphs are placed without moving anything already there. <paramref name="options"/>
    /// must be the same settings the model was generated with — padding, spacing, size and
    /// outline mismatches throw <see cref="ArgumentException"/>. See
    /// <see cref="BeginIncremental(byte[], FontGeneratorOptions?, AdditionOverflowPolicy, IncrementalAtlas?)"/> for the options unsupported in a session.
    /// </summary>
    /// <remarks>
    /// <see cref="FontGeneratorOptions.Bold"/>, <see cref="FontGeneratorOptions.Italic"/> and
    /// <see cref="FontGeneratorOptions.MatchCharHeight"/> cannot be verified from the model
    /// and must match the original generation, or added glyphs will not match the atlas.
    /// </remarks>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes of the same font the model was generated from.</param>
    /// <param name="options">The generation options the existing model was generated with.</param>
    /// <param name="existing">The existing font model providing occupancy and metrics.</param>
    /// <param name="overflowPolicy">What to do when a new glyph does not fit (default: grow the page).</param>
    public static BmFontIncrementalSession ResumeIncremental(
        byte[] fontData,
        FontGeneratorOptions options,
        BmFontModel existing,
        AdditionOverflowPolicy overflowPolicy = AdditionOverflowPolicy.Grow)
    {
        ArgumentNullException.ThrowIfNull(fontData);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(existing);
        ValidateIncrementalOptions(options);
        if (options.Variants is { Count: > 0 })
            throw new ArgumentException(
                "FontGeneratorOptions.Variants is set: the variant models hold the variant glyphs' placements. " +
                "Use the ResumeIncremental overload that takes existingVariants.",
                nameof(options));
        return BmFontIncrementalSession.Resume(fontData, options, existing, existingVariants: null, overflowPolicy);
    }

    /// <summary>
    /// Resumes a <see cref="BmFontIncrementalSession"/> for a font with
    /// <see cref="FontGeneratorOptions.Variants"/> (e.g. a drop-shadow silhouette) from its existing
    /// main and variant models, such as <see cref="BmFontResult.Model"/> and
    /// <see cref="BmFontResult.VariantModels"/>. Occupancy is recovered from all of them, and each
    /// added character's variant glyphs are placed on the same pages as its main glyph. See
    /// <see cref="ResumeIncremental(byte[], FontGeneratorOptions, BmFontModel, AdditionOverflowPolicy)"/>
    /// for the requirements on <paramref name="options"/>.
    /// </summary>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes of the same font the models were generated from.</param>
    /// <param name="options">The generation options the existing models were generated with.</param>
    /// <param name="existing">The existing main font model.</param>
    /// <param name="existingVariants">The existing variant models, keyed by <see cref="AtlasVariant.Name"/>;
    /// the keys must be exactly the names in <see cref="FontGeneratorOptions.Variants"/>.</param>
    /// <param name="overflowPolicy">What to do when a new glyph does not fit (default: grow the page).</param>
    /// <exception cref="ArgumentException">The variant names do not match <paramref name="options"/>, or a
    /// variant model's page geometry differs from <paramref name="existing"/>'s.</exception>
    public static BmFontIncrementalSession ResumeIncremental(
        byte[] fontData,
        FontGeneratorOptions options,
        BmFontModel existing,
        IReadOnlyDictionary<string, BmFontModel> existingVariants,
        AdditionOverflowPolicy overflowPolicy = AdditionOverflowPolicy.Grow)
    {
        ArgumentNullException.ThrowIfNull(fontData);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(existingVariants);
        ValidateIncrementalOptions(options);

        var names = options.Variants?.Select(v => v.Name).ToList() ?? new List<string>();
        if (names.Count != existingVariants.Count || names.Any(n => !existingVariants.ContainsKey(n)))
            throw new ArgumentException(
                $"existingVariants ({string.Join(", ", existingVariants.Keys)}) must hold exactly the variants " +
                $"in FontGeneratorOptions.Variants ({string.Join(", ", names)}).",
                nameof(existingVariants));
        foreach (var (name, model) in existingVariants)
        {
            if (model.Common.ScaleW != existing.Common.ScaleW || model.Common.ScaleH != existing.Common.ScaleH
                || model.Common.Pages != existing.Common.Pages)
                throw new ArgumentException(
                    $"Variant \"{name}\" has pages {model.Common.Pages} x {model.Common.ScaleW}x{model.Common.ScaleH}, " +
                    $"but the main model has {existing.Common.Pages} x {existing.Common.ScaleW}x{existing.Common.ScaleH}.",
                    nameof(existingVariants));
        }

        return BmFontIncrementalSession.Resume(fontData, options, existing, existingVariants, overflowPolicy);
    }

    /// <summary>v1 unsupported-options guard for incremental sessions (phase 183).</summary>
    private static void ValidateIncrementalOptions(FontGeneratorOptions options)
    {
        if (options.MaxTextureWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), $"MaxTextureWidth must be positive, was {options.MaxTextureWidth}.");
        if (options.MaxTextureHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), $"MaxTextureHeight must be positive, was {options.MaxTextureHeight}.");
        if (options.Variants is { Count: > 0 } && ShouldApplyChannelConfig(options))
            throw new NotSupportedException("FontGeneratorOptions.Variants is not supported together with a custom Channels configuration.");
        if (options.ChannelPacking)
            throw new NotSupportedException("FontGeneratorOptions.ChannelPacking is not supported in an incremental session.");
        if (options.TargetRegion is not null)
            throw new NotSupportedException("FontGeneratorOptions.TargetRegion is not supported in an incremental session.");
        if (options.CustomGlyphs is { Count: > 0 })
            throw new NotSupportedException("FontGeneratorOptions.CustomGlyphs is not supported in an incremental session.");
    }

    #endregion

    internal static RasterizationResult RasterizeFont(byte[] fontData, FontGeneratorOptions options, string? systemFontName = null, string? faceKey = null)
    {
        // One-shot composition of the prepare/per-add split (phase 183): setup once, rasterize
        // the resolved character set once, then release the setup (PreparedRasterization honors
        // the caller-owned options.Rasterizer rule on Dispose).
        using var prepared = PreparedRasterization.Prepare(
            fontData, options, systemFontName, subsetToCharacterSet: true, faceKey);
        var codepoints = prepared.ResolveCodepoints();
        var result = prepared.RasterizeAndProcess(codepoints, equalizeSpan: null);

        // Resolving drops requested characters the font has no glyph for; they failed too, as an
        // incremental session reports them.
        var available = prepared.FontInfo.AvailableCodepoints.ToHashSet();
        var failed = result.FailedCodepoints;
        var reported = failed.ToHashSet();
        foreach (var cp in options.Characters.GetCodepoints())
        {
            if (!available.Contains(cp) && reported.Add(cp))
                failed.Add(cp);
        }
        failed.Sort();
        return result;
    }

    internal static int EncodeCombinedId(int fontIndex, int codepoint)
    {
        if ((uint)fontIndex > 0x7FF)
            throw new ArgumentOutOfRangeException(nameof(fontIndex), $"Font index {fontIndex} exceeds the maximum of 2047 for combined ID encoding.");
        return (fontIndex << 21) | (codepoint & 0x1FFFFF);
    }
    internal static (int FontIndex, int Codepoint) DecodeCombinedId(int combinedId) => (combinedId >>> 21, combinedId & 0x1FFFFF);

    private static BmFontResult GenerateCore(byte[] fontData, FontGeneratorOptions? options, string? sourceFontFile, string? sourceFontName, string? systemFontFamily = null, string? faceKey = null)
    {
        ArgumentNullException.ThrowIfNull(fontData);

        options ??= new FontGeneratorOptions();

        if (options.MaxTextureWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), $"MaxTextureWidth must be positive, was {options.MaxTextureWidth}.");
        if (options.MaxTextureHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), $"MaxTextureHeight must be positive, was {options.MaxTextureHeight}.");
        if (options.Variants is { Count: > 0 } && options.TargetRegion is not null)
            throw new NotSupportedException("FontGeneratorOptions.Variants is not supported together with TargetRegion.");
        if (options.Variants is { Count: > 0 } && options.ChannelPacking)
            throw new NotSupportedException("FontGeneratorOptions.Variants is not supported together with ChannelPacking.");
        if (options.Variants is { Count: > 0 } && ShouldApplyChannelConfig(options))
            throw new NotSupportedException("FontGeneratorOptions.Variants is not supported together with a custom Channels configuration.");
        if (options.TargetRegion is not null && ShouldApplyChannelConfig(options))
            throw new NotSupportedException("FontGeneratorOptions.TargetRegion is not supported together with a custom Channels configuration.");

        var metrics = options.CollectMetrics ? new PipelineMetrics() : null;

        metrics?.Begin("Rasterization");
        var rasterResult = RasterizeFont(fontData, options, systemFontFamily, faceKey);
        metrics?.End();

        var fontInfo = rasterResult.FontInfo;
        var glyphs = rasterResult.Glyphs;
        var failedCodepoints = rasterResult.FailedCodepoints;

        // 5. Pack into atlas (Phase 78F outline empty-glyph substitution already ran
        // inside RasterizeAndProcess)
        var packer = options.Packer ?? (options.PackingAlgorithm == PackingAlgorithm.Skyline
            ? new SkylinePacker()
            : new MaxRectsPacker());
        var padding = options.Padding;
        var spacing = options.Spacing;

        // Issue #115: a custom ChannelConfig that routes outline content into a channel
        // produces glyphs that are larger than the base glyphs (each dimension grows by
        // 2*outlineWidth). Generate those outline glyphs up front so the atlas size estimate,
        // the AutofitTexture verification pack, and the real pack all operate on the SAME
        // (expanded) dimensions. Otherwise sizing is computed from the smaller base glyphs and
        // the larger outline glyphs spill onto extra pages — while the default-channel path,
        // which expands glyphs during rasterization, sizes correctly.
        var (channelOutlineGlyphs, channelShadowGlyphs) = BuildChannelLayers(glyphs, options, rasterResult.ChannelOutlineMasks);

        // Size each packed cell (and, below, its .fnt entry) as the box ChannelCompositor draws:
        // the union of the glyph and its outline/shadow layers, so neither overlay is clipped or
        // spills out of the cell, and the offsets put the glyph where it is drawn.
        IReadOnlyList<RasterizedGlyph> rectGlyphs = channelOutlineGlyphs is null && channelShadowGlyphs is null
            ? glyphs
            : glyphs.Select((g, i) => ChannelCompositor.Cell(g, channelOutlineGlyphs?[i], channelShadowGlyphs?[i])).ToList();
        var glyphRects = rectGlyphs.Select(g => new GlyphRect(
            g.Codepoint,
            g.Width + padding.Left + padding.Right + spacing.Horizontal,
            g.Height + padding.Up + padding.Down + spacing.Vertical
        )).ToList();

        int pageWidth, pageHeight;

        // Target region: render into an existing PNG image.
        if (options.TargetRegion is { } region)
        {
            // Load source PNG bytes.
            byte[] sourcePngBytes;
            if (region.SourcePngData != null)
            {
                sourcePngBytes = region.SourcePngData;
            }
            else if (region.SourcePngPath != null)
            {
                if (!File.Exists(region.SourcePngPath))
                    throw new FileNotFoundException($"Source PNG file not found: {region.SourcePngPath}", region.SourcePngPath);
                sourcePngBytes = File.ReadAllBytes(region.SourcePngPath);
            }
            else
            {
                throw new ArgumentException("TargetRegion must specify either SourcePngPath or SourcePngData.");
            }

            // Validate region dimensions.
            if (region.Width <= 0 || region.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "TargetRegion Width and Height must be positive.");

            // Decode source PNG.
            var (sourcePixels, sourceWidth, sourceHeight) = StbPngDecoder.DecodePng(sourcePngBytes);

            // Validate region fits within source image.
            if (region.X < 0 || region.Y < 0
                || region.X + region.Width > sourceWidth
                || region.Y + region.Height > sourceHeight)
                throw new ArgumentException(
                    $"TargetRegion ({region.X},{region.Y} {region.Width}x{region.Height}) exceeds source image bounds ({sourceWidth}x{sourceHeight}).");

            // Pack glyphs into the region dimensions.
            pageWidth = region.Width;
            pageHeight = region.Height;

            metrics?.Begin("AtlasPacking");
            var packResult = packer.Pack(glyphRects, pageWidth, pageHeight);
            metrics?.End();

            if (packResult.PageCount > 1)
                throw new AtlasPackingException("Glyphs do not fit in target region.");

            // Build atlas page at region dimensions.
            metrics?.Begin("AtlasEncoding");
            var encoder = options.AtlasEncoder ?? new PngEncoder();
            var atlasPages = AtlasBuilder.Build(glyphs, packResult, padding, encoder);
            var atlasPage = atlasPages[0];

            // Ensure atlas page is RGBA for compositing.
            var atlasPixels = atlasPage.PixelData;
            if (atlasPage.Format == PixelFormat.Grayscale8)
            {
                // Promote grayscale to RGBA (white with alpha).
                var rgba = new byte[atlasPage.Width * atlasPage.Height * 4];
                for (var i = 0; i < atlasPage.Width * atlasPage.Height; i++)
                {
                    rgba[i * 4 + 0] = 255;
                    rgba[i * 4 + 1] = 255;
                    rgba[i * 4 + 2] = 255;
                    rgba[i * 4 + 3] = atlasPixels[i];
                }
                atlasPixels = rgba;
            }

            // Composite atlas page onto source image.
            AtlasBuilder.CompositeOnto(sourcePixels, sourceWidth, region.X, region.Y, atlasPixels, atlasPage.Width, atlasPage.Height);

            // Re-encode the composited full image as the output page.
            var compositedPage = new AtlasPage
            {
                PageIndex = 0,
                Width = sourceWidth,
                Height = sourceHeight,
                PixelData = sourcePixels,
                Format = PixelFormat.Rgba32
            };
            compositedPage.SetEncoder(encoder);
            var pages = new List<AtlasPage> { compositedPage };
            metrics?.End();

            // Build BmFontModel with offsets so char coordinates are in full-image space.
            metrics?.Begin("ModelAssembly");
            var model = BmFontModelBuilder.Build(fontInfo, glyphs, packResult, options,
                charOffsetX: region.X, charOffsetY: region.Y,
                overrideScaleW: sourceWidth, overrideScaleH: sourceHeight,
                effectiveSize: rasterResult.EffectiveSize,
                rasterizerFontMetrics: rasterResult.RasterizerFontMetrics,
                rasterizerKerningPairs: rasterResult.RasterizerKerningPairs,
                kerningAdjustments: rasterResult.RasterizerKerningAdjustments,
                superSampleLevel: rasterResult.SuperSampleLevel,
                fractionalMetrics: rasterResult.FractionalMetrics);
            metrics?.End();

            return new BmFontResult(model, pages, failedCodepoints, metrics, options, sourceFontFile, sourceFontName);
        }

        // Build sizing options from generator options.
        var sizingOptions = AtlasSizeEstimator.BuildSizingOptions(options);

        // Atlas variants (phase-182 / issue #175): additional character-set renderings (e.g. a
        // dropshadow silhouette), packed into the SAME shared atlas as the primary glyphs via
        // AtlasGroupBuilder, each still producing its own complete BmFontModel/.fnt.
        if (options.Variants is { Count: > 0 })
        {
            return GenerateWithVariants(fontInfo, glyphs, glyphRects, options, packer, padding, spacing,
                sizingOptions, rasterResult, failedCodepoints, metrics, sourceFontFile, sourceFontName);
        }

        metrics?.Begin("AtlasSizeEstimation");
        // Estimate + constraints + (with AutofitTexture) a one-page verification pack
        // and one-step bump — the same sequence a session's first add runs.
        PackResult? verificationPack = null;
        int verifiedWidth = 0, verifiedHeight = 0;
        (pageWidth, pageHeight) = AtlasSizeEstimator.ComputeInitialPageSize(
            glyphRects, options, sizingOptions,
            (w, h) =>
            {
                verificationPack = packer.Pack(glyphRects, w, h);
                (verifiedWidth, verifiedHeight) = (w, h);
                return verificationPack.PageCount == 1;
            });
        metrics?.End();

        metrics?.Begin("AtlasPacking");
        {
            // The built-in packers are deterministic and leave their input alone, so a
            // verification pack at the final size already is the real pack. A caller's packer
            // promises neither and is asked again.
            var packResult = options.Packer == null && verificationPack != null
                && verifiedWidth == pageWidth && verifiedHeight == pageHeight
                ? verificationPack
                : packer.Pack(glyphRects, pageWidth, pageHeight);
            metrics?.End();

            // 6. Build atlas pages
            metrics?.Begin("AtlasEncoding");
            var encoder = options.AtlasEncoder ?? (options.TextureFormat switch
            {
                TextureFormat.Tga => new TgaEncoder(),
                TextureFormat.Dds => new DdsEncoder(),
                _ => new PngEncoder()
            });
            IReadOnlyList<AtlasPage> pages;
            IReadOnlyDictionary<int, int>? glyphChannels = null;

            if (ShouldApplyChannelConfig(options) && options.Channels is { } channelConfig)
            {
                // Outline/shadow glyphs (when any channel needs them) were generated up front
                // and already drove the atlas size estimate, the AutofitTexture verification,
                // and packResult above — so the packed cells are sized for the largest fringe
                // and the result stays on a single page when it fits (issue #115, issue #167).
                var outlineGlyphs = channelOutlineGlyphs;
                var shadowGlyphs = channelShadowGlyphs;

                // Build atlas pages with original glyphs for glyph channels, outline glyphs
                // for outline channels, and shadow glyphs for the shadow-only channel.
                pages = ChannelCompositor.Build(glyphs, outlineGlyphs, shadowGlyphs, packResult, padding, channelConfig, encoder);

                if (outlineGlyphs != null || shadowGlyphs != null)
                {
                    // The model takes the union cells (rectGlyphs, computed above), so .fnt
                    // width, height, xoffset and yoffset describe exactly what was drawn.
                    glyphs = rectGlyphs.ToList();
                }
            }
            else if (options.ChannelPacking)
            {
                var channelResult = ChannelPackedAtlasBuilder.Build(glyphs, packResult, padding, encoder);
                pages = channelResult.Pages;
                glyphChannels = channelResult.GlyphChannels;
            }
            else
            {
                pages = AtlasBuilder.Build(glyphs, packResult, padding, encoder);
            }
            metrics?.End();

            // 7. Assemble BMFont model
            metrics?.Begin("ModelAssembly");
            var model = BmFontModelBuilder.Build(fontInfo, glyphs, packResult, options, glyphChannels,
                effectiveSize: rasterResult.EffectiveSize,
                rasterizerFontMetrics: rasterResult.RasterizerFontMetrics,
                rasterizerKerningPairs: rasterResult.RasterizerKerningPairs,
                kerningAdjustments: rasterResult.RasterizerKerningAdjustments,
                superSampleLevel: rasterResult.SuperSampleLevel,
                fractionalMetrics: rasterResult.FractionalMetrics);
            metrics?.End();

            return new BmFontResult(model, pages, failedCodepoints, metrics, options, sourceFontFile, sourceFontName);
        }
    }

    /// <summary>
    /// Generates a <see cref="BmFontResult"/> when <see cref="FontGeneratorOptions.Variants"/> is
    /// non-empty: primary glyphs and each variant's glyphs (e.g. a dropshadow silhouette) are
    /// packed together into ONE shared atlas via <see cref="AtlasGroupBuilder"/>, so the primary
    /// and every variant <see cref="BmFontModel"/> reference the exact same <see cref="PageEntry"/>
    /// filenames — one physical PNG serves all of them. See phase-182 (issue #175).
    /// </summary>
    private static BmFontResult GenerateWithVariants(
        FontInfo fontInfo,
        IReadOnlyList<RasterizedGlyph> glyphs,
        IReadOnlyList<GlyphRect> primaryRects,
        FontGeneratorOptions options,
        IAtlasPacker packer,
        Padding padding,
        Spacing spacing,
        AtlasSizingOptions sizingOptions,
        RasterizationResult rasterResult,
        IReadOnlyList<int> failedCodepoints,
        PipelineMetrics? metrics,
        string? sourceFontFile,
        string? sourceFontName)
    {
        metrics?.Begin("VariantGeneration");

        // Guaranteed non-null: RasterizeFont populates this whenever options.Variants is non-empty.
        var variantSourceGlyphs = rasterResult.RawGlyphsForVariants!;

        var variantGlyphsByName = new Dictionary<string, List<RasterizedGlyph>>();
        var groupSources = new List<AtlasGroupBuilder.GroupSource> { new("primary", primaryRects) };

        foreach (var variant in options.Variants!)
        {
            var variantProcessor = CreateVariantProcessor(variant);
            var variantGlyphs = variantSourceGlyphs.Select(variantProcessor.Process).ToList();
            var variantRects = variantGlyphs.Select(g => new GlyphRect(
                g.Codepoint,
                g.Width + padding.Left + padding.Right + spacing.Horizontal,
                g.Height + padding.Up + padding.Down + spacing.Vertical
            )).ToList();

            variantGlyphsByName[variant.Name] = variantGlyphs;
            groupSources.Add(new AtlasGroupBuilder.GroupSource(variant.Name, variantRects));
        }

        // Combined sizing across every source's rects (phase-182 item 2), not just the primary's.
        var combinedRects = groupSources.SelectMany(s => s.Rects).ToList();
        var groupSizingOptions = sizingOptions with { ChannelPacking = false, EqualizedCellHeights = false };

        metrics?.Begin("AtlasSizeEstimation");
        var (groupWidth, groupHeight) = AtlasSizeEstimator.Estimate(combinedRects, groupSizingOptions);
        metrics?.End();

        if (options.SizeConstraints is { } sizeConstraints)
        {
            var (cw, ch) = AtlasSizeEstimator.ApplyConstraints(
                groupWidth, groupHeight, sizeConstraints, groupSizingOptions, combinedRects);
            groupWidth = cw;
            groupHeight = ch;
        }

        metrics?.Begin("AtlasPacking");
        var (shared, placementsByTag) = AtlasGroupBuilder.Pack(packer, groupSources, groupWidth, groupHeight);

        if (options.AutofitTexture && shared.PageCount > 1)
        {
            // The same one-step bump Generate applies without variants: the smaller dimension
            // that can still grow, else the other.
            (groupWidth, groupHeight) = AtlasSizeEstimator.BumpSize(
                groupWidth, groupHeight, groupSizingOptions.PowerOfTwo,
                options.MaxTextureWidth, options.MaxTextureHeight);

            (shared, placementsByTag) = AtlasGroupBuilder.Pack(packer, groupSources, groupWidth, groupHeight);
        }
        metrics?.End();

        // Render ALL sources' glyphs onto one shared set of atlas pages. AtlasBuilder.Build
        // keys glyphs by Codepoint against packResult.Placements' Id — since composite ids
        // (not original codepoints) are what shared.Placements carries, re-tag each render
        // glyph's Codepoint with the same composite id AtlasGroupBuilder computed internally.
        metrics?.Begin("AtlasEncoding");
        var encoder = options.AtlasEncoder ?? (options.TextureFormat switch
        {
            TextureFormat.Tga => new TgaEncoder(),
            TextureFormat.Dds => new DdsEncoder(),
            _ => new PngEncoder()
        });

        var renderGlyphs = new List<RasterizedGlyph>();
        for (var sourceIndex = 0; sourceIndex < groupSources.Count; sourceIndex++)
        {
            var sourceGlyphs = sourceIndex == 0 ? glyphs : variantGlyphsByName[groupSources[sourceIndex].Tag];
            foreach (var g in sourceGlyphs)
            {
                renderGlyphs.Add(new RasterizedGlyph
                {
                    Codepoint = AtlasGroupBuilder.MakeCompositeId(sourceIndex, g.Codepoint),
                    GlyphIndex = g.GlyphIndex,
                    BitmapData = g.BitmapData,
                    Width = g.Width,
                    Height = g.Height,
                    Pitch = g.Pitch,
                    Metrics = g.Metrics,
                    Format = g.Format
                });
            }
        }

        var pages = AtlasBuilder.Build(renderGlyphs, shared, padding, encoder);
        metrics?.End();

        metrics?.Begin("ModelAssembly");
        var model = BmFontModelBuilder.Build(fontInfo, glyphs, shared, options,
            placementOverride: placementsByTag["primary"],
            effectiveSize: rasterResult.EffectiveSize,
            rasterizerFontMetrics: rasterResult.RasterizerFontMetrics,
            rasterizerKerningPairs: rasterResult.RasterizerKerningPairs,
            kerningAdjustments: rasterResult.RasterizerKerningAdjustments,
            superSampleLevel: rasterResult.SuperSampleLevel,
            fractionalMetrics: rasterResult.FractionalMetrics);
        model = BmFontModelBuilder.WithVariantLinks(model, variantOf: null,
            variants: options.Variants.Select(v => v.Name).ToList());

        var variantModelsDict = new Dictionary<string, BmFontModel>();
        var variantPagesDict = new Dictionary<string, IReadOnlyList<AtlasPage>>();

        foreach (var variant in options.Variants)
        {
            var variantModel = BmFontModelBuilder.Build(fontInfo, variantGlyphsByName[variant.Name], shared, options,
                placementOverride: placementsByTag[variant.Name],
                effectiveSize: rasterResult.EffectiveSize,
                rasterizerFontMetrics: rasterResult.RasterizerFontMetrics,
                rasterizerKerningPairs: rasterResult.RasterizerKerningPairs,
                kerningAdjustments: rasterResult.RasterizerKerningAdjustments,
                superSampleLevel: rasterResult.SuperSampleLevel);
            variantModel = BmFontModelBuilder.WithVariantLinks(variantModel, variantOf: fontInfo.FamilyName, variants: null);

            variantModelsDict[variant.Name] = variantModel;
            // Same physical pages as the primary -- one shared PNG.
            variantPagesDict[variant.Name] = pages;
        }
        metrics?.End();

        return new BmFontResult(model, pages, failedCodepoints, metrics, options, sourceFontFile, sourceFontName,
            variantModelsDict, variantPagesDict);
    }

    /// <summary>
    /// The processor that turns a variant's source glyph (the bare, pre-effect coverage in
    /// <see cref="RasterizationResult.RawGlyphsForVariants"/>) into the variant glyph. Shared with
    /// <see cref="BmFontIncrementalSession"/> so added variant glyphs match full generation.
    /// </summary>
    internal static IGlyphPostProcessor CreateVariantProcessor(AtlasVariant variant) => variant.Kind switch
    {
        AtlasVariantKind.ShadowSilhouette => new ShadowCoveragePostProcessor(
            offsetX: 0, offsetY: 0, blurRadius: variant.BlurRadius,
            opacity: 1.0f, hardShadow: variant.HardShadow),
        _ => throw new NotSupportedException($"Unsupported AtlasVariantKind: {variant.Kind}")
    };

    /// <summary>Generates a BMFont from raw font bytes at the given size.</summary>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="size">Font size in pixels.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult Generate(byte[] fontData, int size)
        => Generate(fontData, new FontGeneratorOptions { Size = size });

    /// <summary>Generates a BMFont from a font file on disk.</summary>
    /// <param name="fontPath">Path to a TTF/OTF/WOFF/WOFF2 file.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult Generate(string fontPath, FontGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontPath);
        return GenerateCore(FaceCache.ReadFile(fontPath), options, sourceFontFile: fontPath, sourceFontName: null,
            faceKey: FaceCache.Enabled ? FaceCache.FileKey(fontPath) : null);
    }

    /// <summary>Generates a BMFont from a font file on disk at the given size.</summary>
    /// <param name="fontPath">Path to a TTF/OTF/WOFF/WOFF2 file.</param>
    /// <param name="size">Font size in pixels.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult Generate(string fontPath, int size)
    {
        ArgumentNullException.ThrowIfNull(fontPath);
        return GenerateCore(FaceCache.ReadFile(fontPath), new FontGeneratorOptions { Size = size }, sourceFontFile: fontPath, sourceFontName: null,
            faceKey: FaceCache.Enabled ? FaceCache.FileKey(fontPath) : null);
    }

    /// <summary>Generates a BMFont from a system-installed font, looked up by family name (e.g., "Arial").</summary>
    /// <param name="fontFamily">Font family name, like "Arial" or "Times New Roman".</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    /// <exception cref="FontParsingException">Thrown if the font family is not installed.</exception>
    public static BmFontResult GenerateFromSystem(string fontFamily, FontGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontFamily);
        options ??= new FontGeneratorOptions();

        // Try to load a style-specific variant (e.g., "Bold", "Italic", "Bold Italic")
        // to match GDI behavior: if the font family has a dedicated bold face, use it
        // directly without synthetic emboldening. If no styled variant exists, fall back
        // to the regular face and let the rasterizer apply synthetic bold/italic.
        // ForceSyntheticBold/ForceSyntheticItalic skip the variant lookup for that axis,
        // always using the regular face with synthetic styling.
        bool lookupBold = options.Bold && !options.ForceSyntheticBold;
        bool lookupItalic = options.Italic && !options.ForceSyntheticItalic;

        var (fontResult, loadedStyledVariant, registered) = ResolveFontCore(fontFamily, lookupBold, lookupItalic)
            ?? throw new FontParsingException($"System font '{fontFamily}' not found");
        var resolvedKey = FaceCache.SystemKey(fontFamily, lookupBold, lookupItalic);

        var originalFaceIndex = options.FaceIndex;
        try
        {
            options.FaceIndex = fontResult.FaceIndex;

            // When a styled variant was found (e.g., Georgia Bold), use LoadFont(data) so the
            // rasterizer gets the actual bold font bytes. Don't clear options.Bold/Italic --
            // rasterizers need them (GDI uses them in LOGFONTW to select the correct face,
            // FreeType checks style_flags to avoid double-applying, DirectWrite ignores
            // redundant simulations on already-styled faces).
            //
            // When ForceSynthetic is set, also use LoadFont(data) with the regular face so
            // rasterizers apply synthetic styling on the regular font rather than GDI's font
            // mapper silently selecting the real bold/italic face via the system font path.
            //
            // A registered face is always loaded from its bytes: its family need not be
            // installed, and by name GDI would draw an OS substitute and DirectWrite would throw.
            bool forceSynthetic = options.ForceSyntheticBold || options.ForceSyntheticItalic;
            var sysFamily = (loadedStyledVariant || forceSynthetic || registered) ? null : fontFamily;
            return GenerateCore(fontResult.Data, options, sourceFontFile: null, sourceFontName: fontFamily, systemFontFamily: sysFamily,
                faceKey: FaceCache.Enabled ? resolvedKey : null);
        }
        finally
        {
            options.FaceIndex = originalFaceIndex;
        }
    }

    /// <summary>
    /// Resolves a family and style to font bytes for <see cref="GenerateFromSystem(string, FontGeneratorOptions?)"/>
    /// and <see cref="ResolveFont"/>, which must never resolve differently. Registered fonts first,
    /// then system fonts. A style lookup returns a registered family's regular face when that style
    /// is not registered, so "Bold Italic" falls back to the regular face before it tries "Bold" or
    /// "Italic"; <c>StyledVariant</c> is then still true (the bytes are loaded as data, not through a
    /// rasterizer's own system-font path). <c>Registered</c> is true for a face from the registry,
    /// which is likewise never loaded by family name. Null when neither has the family.
    /// </summary>
    private static (FontLoadResult Font, bool StyledVariant, bool Registered)? ResolveFontCore(string fontFamily, bool lookupBold, bool lookupItalic)
    {
        FontLoadResult? fontResult = null;
        bool loadedStyledVariant = false;

        // Opt-in FaceCache: a family resolved before skips the registry/OS lookup and the file read.
        var resolvedKey = FaceCache.SystemKey(fontFamily, lookupBold, lookupItalic);
        var resolvedFromCache = FaceCache.TryGetResolved(resolvedKey, out var cachedFont, out var cachedStyled, out var cachedRegistered);
        if (resolvedFromCache)
            return (cachedFont, cachedStyled, cachedRegistered);

        // Check the font registry first (registered fonts take priority over system fonts).
        if (lookupBold && lookupItalic)
        {
            fontResult = LoadFromRegistry(fontFamily, "Bold Italic");
            if (fontResult != null)
                loadedStyledVariant = true;
        }

        if (fontResult == null && lookupBold)
        {
            fontResult = LoadFromRegistry(fontFamily, "Bold");
            if (fontResult != null)
                loadedStyledVariant = true;
        }

        if (fontResult == null && lookupItalic)
        {
            fontResult = LoadFromRegistry(fontFamily, "Italic");
            if (fontResult != null)
                loadedStyledVariant = true;
        }

        fontResult ??= LoadFromRegistry(fontFamily);
        var registered = fontResult != null;

        // Fall back to system font provider if nothing was registered.
        if (fontResult == null)
        {
            if (lookupBold && lookupItalic)
            {
                fontResult = s_systemFontProvider.Value.LoadFont(fontFamily, "Bold Italic");
                if (fontResult != null)
                    loadedStyledVariant = true;
            }

            if (fontResult == null && lookupBold)
            {
                fontResult = s_systemFontProvider.Value.LoadFont(fontFamily, "Bold");
                if (fontResult != null)
                    loadedStyledVariant = true;
            }

            if (fontResult == null && lookupItalic)
            {
                fontResult = s_systemFontProvider.Value.LoadFont(fontFamily, "Italic");
                if (fontResult != null)
                    loadedStyledVariant = true;
            }

            fontResult ??= s_systemFontProvider.Value.LoadFont(fontFamily);
            if (fontResult == null)
                return null;
        }

        FaceCache.StoreResolved(resolvedKey, fontResult, loadedStyledVariant, registered);
        return (fontResult, loadedStyledVariant, registered);
    }

    /// <summary>Generates a BMFont from a system-installed font at the given size.</summary>
    /// <param name="fontFamily">Font family name, like "Arial".</param>
    /// <param name="size">Font size in pixels.</param>
    /// <returns>The generated bitmap font result containing the .fnt descriptor and atlas pages.</returns>
    public static BmFontResult GenerateFromSystem(string fontFamily, int size)
    {
        ArgumentNullException.ThrowIfNull(fontFamily);
        return GenerateFromSystem(fontFamily, new FontGeneratorOptions { Size = size });
    }

    /// <summary>Queries the estimated atlas size from raw font bytes, without building an atlas.</summary>
    /// <remarks>Reads each glyph's metrics instead of building an atlas, but a metrics call can
    /// still render: FreeType renders each outline glyph for <see cref="AntiAliasMode.None"/>,
    /// <see cref="AntiAliasMode.Lcd"/> and <see cref="FontGeneratorOptions.ColorFont"/>, and Native
    /// and StbTrueType render for <see cref="AntiAliasMode.None"/>.</remarks>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>Estimated atlas dimensions and page count.</returns>
    public static AtlasSizeInfo QueryAtlasSize(byte[] fontData, FontGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontData);
        return QueryAtlasSizeCore(fontData, options);
    }

    /// <summary>Queries the estimated atlas size from a font file on disk, without building an atlas.</summary>
    /// <remarks>Reads each glyph's metrics instead of building an atlas, but a metrics call can
    /// still render: FreeType renders each outline glyph for <see cref="AntiAliasMode.None"/>,
    /// <see cref="AntiAliasMode.Lcd"/> and <see cref="FontGeneratorOptions.ColorFont"/>, and Native
    /// and StbTrueType render for <see cref="AntiAliasMode.None"/>.</remarks>
    /// <param name="fontPath">Path to a TTF/OTF/WOFF/WOFF2 file.</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>Estimated atlas dimensions and page count.</returns>
    public static AtlasSizeInfo QueryAtlasSize(string fontPath, FontGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontPath);
        return QueryAtlasSizeCore(File.ReadAllBytes(fontPath), options);
    }

    /// <summary>Queries the estimated atlas size from a system-installed font, without building an atlas.</summary>
    /// <remarks>The family is resolved as <see cref="GenerateFromSystem(string, FontGeneratorOptions?)"/>
    /// resolves it (see <see cref="ResolveFont"/>): registered fonts first, and the bold or italic
    /// face that <see cref="FontGeneratorOptions.Bold"/> and <see cref="FontGeneratorOptions.Italic"/>
    /// select. <see cref="FontGeneratorOptions.FaceIndex"/> is left as the caller set it.
    /// Reads each glyph's metrics instead of building an atlas, but a metrics call can
    /// still render: FreeType renders each outline glyph for <see cref="AntiAliasMode.None"/>,
    /// <see cref="AntiAliasMode.Lcd"/> and <see cref="FontGeneratorOptions.ColorFont"/>, and Native
    /// and StbTrueType render for <see cref="AntiAliasMode.None"/>.</remarks>
    /// <param name="fontFamily">Font family name, like "Arial".</param>
    /// <param name="options">Generation options, or null for defaults.</param>
    /// <returns>Estimated atlas dimensions and page count.</returns>
    public static AtlasSizeInfo QueryAtlasSizeFromSystem(string fontFamily, FontGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontFamily);
        options ??= new FontGeneratorOptions();

        // Resolves the face GenerateFromSystem draws: registered fonts first, a styled face
        // unless the style is forced synthetic.
        var (fontResult, _, _) = ResolveFontCore(fontFamily,
                options.Bold && !options.ForceSyntheticBold,
                options.Italic && !options.ForceSyntheticItalic)
            ?? throw new FontParsingException($"System font '{fontFamily}' not found");

        var originalFaceIndex = options.FaceIndex;
        try
        {
            options.FaceIndex = fontResult.FaceIndex;
            return QueryAtlasSizeCore(fontResult.Data, options);
        }
        finally
        {
            options.FaceIndex = originalFaceIndex;
        }
    }

    /// <summary>Reads font metadata from raw font file bytes without generating a bitmap font.</summary>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 font file bytes.</param>
    /// <param name="faceIndex">Face index for .ttc font collections (default 0).</param>
    /// <returns>Font metadata including family name, metrics, available codepoints, and kerning pairs.</returns>
    /// <remarks>
    /// A variable font is read at its default instance: <see cref="Font.Models.FontInfo.KerningPairs"/>
    /// and the design metrics are the default instance's, and there is no way to ask for another
    /// one here. <see cref="Generate(byte[], FontGeneratorOptions?)"/> with
    /// <see cref="FontGeneratorOptions.VariationAxes"/> writes the kerning of the selected instance
    /// into the result's <c>Model.KerningPairs</c> (in pixels), on a backend that supports
    /// variable fonts.
    /// </remarks>
    public static Font.Models.FontInfo ReadFontInfo(byte[] fontData, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(fontData);

        // Auto-detect and decompress WOFF/WOFF2
        if (WoffDecompressor.IsWoff(fontData) || WoffDecompressor.IsWoff2(fontData))
            fontData = WoffDecompressor.Decompress(fontData);

        var reader = new TtfFontReader();
        return reader.ReadFont(fontData, faceIndex);
    }

    /// <summary>Reads font metadata from a font file on disk without generating a bitmap font.</summary>
    /// <param name="fontPath">Path to a TTF/OTF/WOFF/WOFF2 font file.</param>
    /// <param name="faceIndex">Face index for .ttc font collections (default 0).</param>
    /// <returns>Font metadata including family name, metrics, available codepoints, and kerning pairs.</returns>
    /// <remarks>A variable font is read at its default instance; see <see cref="ReadFontInfo(byte[], int)"/>.</remarks>
    public static Font.Models.FontInfo ReadFontInfo(string fontPath, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(fontPath);
        return ReadFontInfo(File.ReadAllBytes(fontPath), faceIndex);
    }

    private static AtlasSizeInfo QueryAtlasSizeCore(byte[] fontData, FontGeneratorOptions? options)
    {
        options ??= new FontGeneratorOptions();

        // 1. Parse the font and set up the backend exactly as generation does (cell-height ppem,
        // synthetic-style guards, anti-alias negotiation, render scale, effects).
        using var prepared = PreparedRasterization.Prepare(
            fontData, options, systemFontName: null, subsetToCharacterSet: true);

        // 2. Resolve character set (fallback included)
        var codepoints = prepared.ResolveCodepoints();
        prepared.RejectLcdConflicts(codepoints);

        // 3. Size each glyph from its metrics
        var padding = options.Padding;
        var spacing = options.Spacing;

        var glyphRects = new List<GlyphRect>();
        foreach (var cp in codepoints)
        {
            if (prepared.MeasureGlyph(cp) is { } size)
            {
                glyphRects.Add(new GlyphRect(
                    cp,
                    size.Width + padding.Left + padding.Right + spacing.Horizontal,
                    size.Height + padding.Up + padding.Down + spacing.Vertical));
            }
        }

        // 4. Estimate atlas size
        var sizingOptions = AtlasSizeEstimator.BuildSizingOptions(options);

        var (estWidth, estHeight) = AtlasSizeEstimator.Estimate(glyphRects, sizingOptions);

        // 5. Apply size constraints if specified.
        if (options.SizeConstraints is { } sizeConstraints)
        {
            var (cw, ch) = AtlasSizeEstimator.ApplyConstraints(
                estWidth, estHeight, sizeConstraints, sizingOptions, glyphRects);
            estWidth = cw;
            estHeight = ch;
        }

        // 6. Calculate estimated efficiency
        long totalGlyphArea = 0;
        foreach (var r in glyphRects)
            totalGlyphArea += (long)r.Width * r.Height;

        long atlasArea = (long)estWidth * estHeight;
        var efficiency = atlasArea > 0 ? (float)totalGlyphArea / atlasArea : 0f;

        // Determine page count estimate (simple: how many full pages worth of glyph area).
        var pageCount = atlasArea > 0
            ? Math.Max(1, (int)Math.Ceiling((double)totalGlyphArea / (atlasArea * options.PackingEfficiencyHint)))
            : 1;

        return new AtlasSizeInfo
        {
            Width = estWidth,
            Height = estHeight,
            PageCount = pageCount,
            GlyphCount = glyphRects.Count,
            EstimatedEfficiency = efficiency
        };
    }

    /// <summary>Generates a bitmap font from a config file, auto-detecting .bmfc or .hiero format.</summary>
    /// <param name="bmfcPath">Path to a configuration file. Despite the name, this accepts both <c>.bmfc</c> and <c>.hiero</c> files (auto-detected by inspecting the file content; the extension is used only as a fallback when the content is inconclusive).</param>
    /// <returns>The generated bitmap font result.</returns>
    public static BmFontResult FromConfig(string bmfcPath)
    {
        ArgumentNullException.ThrowIfNull(bmfcPath);
        var config = ConfigFormatFactory.ReadConfig(bmfcPath);
        return FromConfig(config);
    }

    /// <summary>Generates a bitmap font from a parsed configuration (from a <c>.bmfc</c> or <c>.hiero</c> file).</summary>
    /// <param name="config">The parsed configuration. <see cref="BmfcConfig"/> is the shared model for both the BMFont <c>.bmfc</c> and libGDX Hiero <c>.hiero</c> formats.</param>
    /// <returns>The generated bitmap font result.</returns>
    public static BmFontResult FromConfig(BmfcConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!string.IsNullOrEmpty(config.FontFile))
        {
            return GenerateCore(
                File.ReadAllBytes(config.FontFile),
                config.Options,
                sourceFontFile: config.FontFile,
                sourceFontName: config.FontName);
        }

        if (!string.IsNullOrEmpty(config.FontName))
        {
            return GenerateFromSystem(config.FontName, config.Options);
        }

        throw new InvalidOperationException(
            "The .bmfc config must specify either a FontFile or FontName.");
    }

    /// <summary>
    /// Loads a BMFont from a .fnt file, auto-detecting text/XML/binary format.
    /// Also loads atlas images (.png) from the same directory.
    /// </summary>
    /// <param name="fntPath">Path to the .fnt file.</param>
    /// <returns>The loaded bitmap font result with descriptor model and atlas pages.</returns>
    public static BmFontResult Load(string fntPath)
    {
        ArgumentNullException.ThrowIfNull(fntPath);
        var fntData = File.ReadAllBytes(fntPath);
        var model = BmFontReader.Read(fntData);

        var dir = Path.GetDirectoryName(fntPath) ?? ".";
        var pages = new List<Atlas.AtlasPage>();

        foreach (var pageEntry in model.Pages)
        {
            var pagePath = Path.Combine(dir, Path.GetFileName(pageEntry.File));
            if (File.Exists(pagePath))
            {
                var pngBytes = File.ReadAllBytes(pagePath);
                pages.Add(new Atlas.AtlasPage
                {
                    PageIndex = pageEntry.Id,
                    Width = model.Common.ScaleW,
                    Height = model.Common.ScaleH,
                    PixelData = pngBytes,
                    Format = PixelFormat.Rgba32,
                });
            }
        }

        return new BmFontResult(model, pages);
    }

    /// <summary>Loads a BMFont model from raw .fnt bytes. Does not load atlas images.</summary>
    /// <param name="fntData">Raw .fnt file bytes.</param>
    /// <returns>The parsed BMFont descriptor model.</returns>
    public static Output.Model.BmFontModel LoadModel(byte[] fntData)
    {
        ArgumentNullException.ThrowIfNull(fntData);
        return BmFontReader.Read(fntData);
    }

    /// <summary>Loads a BMFont model from a text-format .fnt string. Does not load atlas images.</summary>
    /// <param name="fntContent">Text-format .fnt content.</param>
    /// <returns>The parsed BMFont descriptor model.</returns>
    public static Output.Model.BmFontModel LoadModel(string fntContent)
    {
        ArgumentNullException.ThrowIfNull(fntContent);
        return BmFontReader.ReadText(fntContent);
    }

    /// <summary>Creates a fluent builder for BMFont generation.</summary>
    /// <returns>A new fluent builder instance.</returns>
    public static BmFontBuilder Builder() => new();

    /// <summary>
    /// Decides whether a non-default per-channel <see cref="ChannelConfig"/> should be honored.
    /// Honored whenever a non-default config is present — <see cref="ChannelCompositor"/> (the
    /// path this gate guards) natively supports routing outline/shadow content into individual
    /// channels, whether or not other effects are active. This is a separate mechanism from
    /// <see cref="FontGeneratorOptions.ChannelPacking"/> (grayscale-per-glyph packing via
    /// <c>ChannelPackedAtlasBuilder</c>), which remains mutually exclusive with effects via its
    /// own guard in <c>Generate</c>.
    /// </summary>
    internal static bool ShouldApplyChannelConfig(FontGeneratorOptions options) =>
        options.Channels is { IsDefault: false };

    /// <summary>
    /// The outline and shadow layers a honored <see cref="FontGeneratorOptions.Channels"/> layout
    /// routes into its channels, one per glyph (null when no channel needs the layer). An outline
    /// layer needs a real <see cref="FontGeneratorOptions.Outline"/> width; without one the
    /// Outline-content channels fall back to glyph coverage in the compositor.
    /// </summary>
    internal static (IReadOnlyList<RasterizedGlyph>? Outline, IReadOnlyList<RasterizedGlyph>? Shadow) BuildChannelLayers(
        IReadOnlyList<RasterizedGlyph> glyphs, FontGeneratorOptions options, IReadOnlyDictionary<int, OutlineMask>? masks)
    {
        if (!ShouldApplyChannelConfig(options) || options.Channels is not { } cfg)
            return (null, null);

        IReadOnlyList<RasterizedGlyph>? outline = null;
        if (RoutesOutline(cfg) && options.Outline > 0)
        {
            var outlineProcessor = new OutlinePostProcessor(options.Outline, options.OutlineR, options.OutlineG, options.OutlineB)
            {
                Smooth = options.AntiAlias != AntiAliasMode.None,
                Shape = options.OutlineShape
            };
            // OutlineMode.Vector: a glyph the backend drew a layer for takes it instead.
            outline = glyphs.Select(g => masks is not null && masks.TryGetValue(g.Codepoint, out var mask)
                ? VectorOutlineEffect.ChannelGlyph(g, mask, options.Outline)
                : outlineProcessor.Process(g)).ToList();
        }

        IReadOnlyList<RasterizedGlyph>? shadow = null;
        if (RoutesShadow(options) && options.HasShadow)
        {
            var shadowProcessor = new ShadowCoveragePostProcessor(
                options.ShadowOffsetX, options.ShadowOffsetY, options.ShadowBlur,
                options.ShadowOpacity, options.HardShadow, options.ShadowBlurPasses, options.ShadowBlurKernelSize);
            shadow = glyphs.Select(g => shadowProcessor.Process(g)).ToList();
        }

        return (outline, shadow);
    }

    /// <summary>True when any channel of <paramref name="channels"/> carries outline content.</summary>
    internal static bool RoutesOutline(ChannelConfig channels) =>
        channels.Alpha is ChannelContent.Outline or ChannelContent.GlyphAndOutline
        || channels.Red is ChannelContent.Outline or ChannelContent.GlyphAndOutline
        || channels.Green is ChannelContent.Outline or ChannelContent.GlyphAndOutline
        || channels.Blue is ChannelContent.Outline or ChannelContent.GlyphAndOutline;

    /// <summary>True when a honored channel layout routes shadow content into a channel.</summary>
    internal static bool RoutesShadow(FontGeneratorOptions options) =>
        options.Channels is { IsDefault: false } channels
        && (channels.Alpha == ChannelContent.Shadow
            || channels.Red == ChannelContent.Shadow
            || channels.Green == ChannelContent.Shadow
            || channels.Blue == ChannelContent.Shadow);

    /// <summary>Generates multiple BMFonts in batch, with optional parallelism and font caching.</summary>
    /// <param name="jobs">The batch jobs to run.</param>
    /// <param name="options">Batch options, or null for sequential execution.</param>
    /// <returns>Batch results with per-job outcomes and timing.</returns>
    public static BatchResult GenerateBatch(IReadOnlyList<BatchJob> jobs, BatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        options ??= new BatchOptions();
        var maxParallelism = options.MaxParallelism == 0 ? Environment.ProcessorCount : options.MaxParallelism;

        // Build font cache — either use provided or create temporary
        var cache = options.FontCache ?? new FontCache();

        // Pre-load all fonts into cache
        foreach (var job in jobs)
        {
            if (job.FontData != null) continue; // Already has bytes

            if (job.FontPath != null)
            {
                if (!cache.Contains(job.FontPath))
                    cache.LoadFile(job.FontPath);
            }
            else if (job.SystemFont != null)
            {
                cache.LoadSystemFont(job.SystemFont);
            }
        }

        var totalSw = Stopwatch.StartNew();

        if (options.AtlasMode == BatchAtlasMode.Combined)
        {
            var (combinedResults, sharedPages) = GenerateBatchCombined(jobs, cache, options);
            totalSw.Stop();
            return new BatchResult { Results = combinedResults, SharedPages = sharedPages, TotalElapsed = totalSw.Elapsed };
        }

        var results = new BatchJobResult[jobs.Count];

        if (maxParallelism <= 1)
        {
            // Sequential
            for (int i = 0; i < jobs.Count; i++)
                results[i] = RunBatchJob(i, jobs[i], cache);
        }
        else
        {
            // Parallel — falls back to sequential if platform doesn't support threading (e.g., WASM).
            try
            {
                var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = maxParallelism };
                Parallel.For(0, jobs.Count, parallelOptions, i =>
                {
                    results[i] = RunBatchJob(i, jobs[i], cache);
                });
            }
            catch (PlatformNotSupportedException)
            {
                for (int i = 0; i < jobs.Count; i++)
                    results[i] = RunBatchJob(i, jobs[i], cache);
            }
        }

        totalSw.Stop();
        return new BatchResult { Results = results, TotalElapsed = totalSw.Elapsed };
    }

    private static (BatchJobResult[] Results, IReadOnlyList<AtlasPage> SharedPages) GenerateBatchCombined(IReadOnlyList<BatchJob> jobs, FontCache cache, BatchOptions batchOptions)
    {
        // Validate: all jobs must use same TextureFormat.
        TextureFormat? requiredFormat = null;
        for (int i = 0; i < jobs.Count; i++)
        {
            var fmt = jobs[i].Options.TextureFormat;
            if (requiredFormat == null)
                requiredFormat = fmt;
            else if (fmt != requiredFormat.Value)
                throw new ArgumentException(
                    $"Combined atlas mode requires all jobs to use the same TextureFormat. " +
                    $"Job 0 uses {requiredFormat.Value}, but job {i} uses {fmt}.");
        }

        // Validate: channel packing is not supported in combined mode.
        for (int i = 0; i < jobs.Count; i++)
        {
            if (jobs[i].Options.ChannelPacking)
                throw new InvalidOperationException(
                    $"Channel packing cannot be used with combined atlas mode (job {i}). " +
                    "Combined mode packs all fonts into a single atlas, which is incompatible with channel packing.");
        }

        // 1. Rasterize all fonts. A job that fails here fails alone, as in Separate mode, and
        // contributes nothing to the shared atlas.
        var results = new BatchJobResult[jobs.Count];
        var rasterResults = new RasterizationResult?[jobs.Count];
        for (int i = 0; i < jobs.Count; i++)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                byte[] fontData = ResolveFontData(i, jobs[i], cache);
                rasterResults[i] = RasterizeFont(fontData, jobs[i].Options);
            }
            catch (Exception ex)
            {
                sw.Stop();
                results[i] = new BatchJobResult { Index = i, Success = false, Error = ex, Elapsed = sw.Elapsed };
            }
        }

        var firstValid = Array.FindIndex(rasterResults, r => r is not null);
        if (firstValid < 0)
            return (results, Array.Empty<AtlasPage>());

        // 2. Build merged glyph list with composite IDs.
        var allGlyphs = new List<RasterizedGlyph>();
        var maxPadding = new Padding(0, 0, 0, 0);
        var maxSpacing = new Spacing(0, 0);

        for (int i = 0; i < rasterResults.Length; i++)
        {
            if (rasterResults[i] is not { } raster)
                continue;

            var jobOptions = jobs[i].Options;
            var p = jobOptions.Padding;
            var s = jobOptions.Spacing;

            maxPadding = new Padding(
                Math.Max(maxPadding.Up, p.Up),
                Math.Max(maxPadding.Right, p.Right),
                Math.Max(maxPadding.Down, p.Down),
                Math.Max(maxPadding.Left, p.Left));
            maxSpacing = new Spacing(
                Math.Max(maxSpacing.Horizontal, s.Horizontal),
                Math.Max(maxSpacing.Vertical, s.Vertical));

            foreach (var glyph in raster.Glyphs)
            {
                var combinedId = EncodeCombinedId(i, glyph.Codepoint);
                allGlyphs.Add(new RasterizedGlyph
                {
                    Codepoint = combinedId,
                    GlyphIndex = glyph.GlyphIndex,
                    BitmapData = glyph.BitmapData,
                    Width = glyph.Width,
                    Height = glyph.Height,
                    Pitch = glyph.Pitch,
                    Metrics = glyph.Metrics,
                    Format = glyph.Format
                });
            }
        }

        // 3. Build GlyphRect list with composite IDs.
        var glyphRects = allGlyphs.Select(g => new GlyphRect(
            g.Codepoint,
            g.Width + maxPadding.Left + maxPadding.Right + maxSpacing.Horizontal,
            g.Height + maxPadding.Up + maxPadding.Down + maxSpacing.Vertical
        )).ToList();

        // 4. Estimate and pack.
        var firstOptions = jobs[firstValid].Options;
        var sizingOptions = new AtlasSizingOptions
        {
            PackingEfficiency = firstOptions.PackingEfficiencyHint,
            PowerOfTwo = firstOptions.PowerOfTwo,
            AllowNonSquare = true,
            MaxWidth = batchOptions.CombinedMaxTextureWidth,
            MaxHeight = batchOptions.CombinedMaxTextureHeight,
        };

        var (estWidth, estHeight) = AtlasSizeEstimator.Estimate(glyphRects, sizingOptions);
        var packer = firstOptions.Packer ?? (firstOptions.PackingAlgorithm == PackingAlgorithm.Skyline
            ? new SkylinePacker()
            : new MaxRectsPacker());
        var packResult = packer.Pack(glyphRects, estWidth, estHeight);

        // 5. Build shared atlas pages.
        var encoder = firstOptions.AtlasEncoder ?? (firstOptions.TextureFormat switch
        {
            TextureFormat.Tga => new TgaEncoder(),
            TextureFormat.Dds => new DdsEncoder(),
            _ => new PngEncoder()
        });
        // Each glyph is drawn inside its max-padding rect at its own job's padding, because
        // that job's .fnt describes the glyph with its own padding (BuildCharEntry).
        var blitPlacements = packResult.Placements.Select(p =>
        {
            var own = jobs[DecodeCombinedId(p.Id).FontIndex].Options.Padding;
            return new GlyphPlacement(p.Id, p.PageIndex, p.X + own.Left, p.Y + own.Up);
        }).ToList();
        var blitPack = new PackResult
        {
            Placements = blitPlacements,
            PageCount = packResult.PageCount,
            PageWidth = packResult.PageWidth,
            PageHeight = packResult.PageHeight,
        };
        var sharedPages = AtlasBuilder.Build(allGlyphs, blitPack, new Padding(0, 0, 0, 0), encoder);

        // 6. For each font, extract placements and build BmFontModel.
        for (int i = 0; i < jobs.Count; i++)
        {
            if (rasterResults[i] is not { } rr)
                continue;

            var sw = Stopwatch.StartNew();
            try
            {
                var jobOptions = rr.Options;

                // Extract placements for this font by decoding composite IDs.
                var placementOverride = new Dictionary<int, GlyphPlacement>();
                foreach (var placement in packResult.Placements)
                {
                    var (fontIndex, codepoint) = DecodeCombinedId(placement.Id);
                    if (fontIndex == i)
                    {
                        placementOverride[codepoint] = new GlyphPlacement(
                            codepoint, placement.PageIndex, placement.X, placement.Y);
                    }
                }

                var model = BmFontModelBuilder.Build(
                    rr.FontInfo, rr.Glyphs, packResult, jobOptions,
                    placementOverride: placementOverride,
                    effectiveSize: rr.EffectiveSize,
                    rasterizerFontMetrics: rr.RasterizerFontMetrics,
                    rasterizerKerningPairs: rr.RasterizerKerningPairs,
                    kerningAdjustments: rr.RasterizerKerningAdjustments,
                    superSampleLevel: rr.SuperSampleLevel,
                    fractionalMetrics: rr.FractionalMetrics);
                var fontResult = new BmFontResult(model, sharedPages, rr.FailedCodepoints);

                sw.Stop();
                results[i] = new BatchJobResult { Index = i, Success = true, Result = fontResult, Elapsed = sw.Elapsed };
            }
            catch (Exception ex)
            {
                sw.Stop();
                results[i] = new BatchJobResult { Index = i, Success = false, Error = ex, Elapsed = sw.Elapsed };
            }
        }

        return (results, sharedPages);
    }

    private static byte[] ResolveFontData(int index, BatchJob job, FontCache cache)
    {
        if (job.FontData != null)
            return job.FontData;

        // A family name is not a path: it must never resolve to a file of the same relative name.
        if (job.FontPath != null)
            return cache.Get(job.FontPath);
        if (job.SystemFont != null)
            return cache.GetByExactKey(job.SystemFont);
        throw new ArgumentException($"Job {index}: no font source specified");
    }

    private static BatchJobResult RunBatchJob(int index, BatchJob job, FontCache cache)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var fontData = ResolveFontData(index, job, cache);
            var result = Generate(fontData, job.Options);
            sw.Stop();
            return new BatchJobResult { Index = index, Success = true, Result = result, Elapsed = sw.Elapsed };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new BatchJobResult { Index = index, Success = false, Error = ex, Elapsed = sw.Elapsed };
        }
    }

    private static int NextPowerOfTwo(int v)
    {
        v--;
        v |= v >> 1;
        v |= v >> 2;
        v |= v >> 4;
        v |= v >> 8;
        v |= v >> 16;
        return v + 1;
    }
}
