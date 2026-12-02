using KernSmith.Atlas;

namespace KernSmith;

/// <summary>
/// A live glyph-addition session for several fonts (different faces, sizes or styles) that
/// share one atlas. Each <see cref="AddFont"/> returns a <see cref="BmFontIncrementalSession"/>
/// for that font; its <see cref="BmFontIncrementalSession.AddGlyphs(string)"/> places glyphs
/// in the shared free space, and its <see cref="BmFontIncrementalSession.CurrentModel"/> is
/// that font's BMFont model, referring to the shared pages. Glyphs already placed, of any
/// font, never move, so the caller can blit each <see cref="Output.AddedGlyph"/> straight
/// into one live texture.
/// </summary>
/// <remarks>
/// <para><b>Not thread-safe.</b> All members, including those of the fonts' sessions, must
/// be called from one thread at a time.</para>
/// <para>The first batch with glyphs, from whichever font, sizes the page exactly as
/// <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/> would for that batch with that
/// font's options. Every font packs with its own padding and spacing.</para>
/// <para>The overflow policy applies to the whole atlas. Under
/// <see cref="AdditionOverflowPolicy.Grow"/> a batch of one font can enlarge the page; every
/// font's <see cref="BmFontIncrementalSession.PageWidth"/>/<see cref="BmFontIncrementalSession.PageHeight"/>
/// and model <c>scaleW</c>/<c>scaleH</c> change with it, and the
/// <see cref="Output.GlyphAdditionResult"/> of that batch reports the growth. Under
/// <see cref="AdditionOverflowPolicy.NewPage"/> every font's model gains the page.</para>
/// <para>Disposing this session disposes every font session it created. A font session
/// disposed on its own keeps its glyphs' space reserved.</para>
/// </remarks>
public sealed class BmFontSharedAtlasSession : IDisposable
{
    private readonly IncrementalAtlas _atlas;
    private bool _disposed;

    internal BmFontSharedAtlasSession(AdditionOverflowPolicy overflowPolicy)
    {
        _atlas = new IncrementalAtlas(overflowPolicy);
    }

    /// <summary>Current page width in pixels; 0 before the first glyph is added.</summary>
    public int PageWidth => _atlas.State?.PageWidth ?? 0;

    /// <summary>Current page height in pixels; 0 before the first glyph is added.</summary>
    public int PageHeight => _atlas.State?.PageHeight ?? 0;

    /// <summary>Current page count; 0 before the first glyph is added.</summary>
    public int PageCount => _atlas.State?.PageCount ?? 0;

    /// <summary>The fonts added so far, in the order they were added.</summary>
    public IReadOnlyList<BmFontIncrementalSession> Fonts => _atlas.Members;

    /// <summary>
    /// Adds a font to the shared atlas and returns its session. The font is parsed once
    /// without a character-set filter, as in <see cref="BmFont.BeginIncremental"/>; no glyph
    /// is placed until the returned session's
    /// <see cref="BmFontIncrementalSession.AddGlyphs(string)"/> is called.
    /// </summary>
    /// <remarks>
    /// The options unsupported by <see cref="BmFont.BeginIncremental"/> are unsupported here
    /// too (<see cref="NotSupportedException"/>). Every font must use the same
    /// <see cref="FontGeneratorOptions.MaxTextureWidth"/> and
    /// <see cref="FontGeneratorOptions.MaxTextureHeight"/>, since they cap the one shared page;
    /// a mismatch throws <see cref="ArgumentException"/>.
    /// </remarks>
    /// <param name="fontData">Raw TTF/OTF/WOFF/WOFF2 file bytes.</param>
    /// <param name="options">Generation options for this font, or null for defaults.</param>
    public BmFontIncrementalSession AddFont(byte[] fontData, FontGeneratorOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(fontData);
        options ??= new FontGeneratorOptions();
        BmFont.ValidateIncrementalOptions(options);

        if (_atlas.Members.Count > 0)
        {
            var first = _atlas.Members[0].Options;
            if (options.MaxTextureWidth != first.MaxTextureWidth || options.MaxTextureHeight != first.MaxTextureHeight)
                throw new ArgumentException(
                    $"Options max texture size {options.MaxTextureWidth}x{options.MaxTextureHeight} does not match " +
                    $"the shared atlas's {first.MaxTextureWidth}x{first.MaxTextureHeight}. Every font in a shared " +
                    "atlas must use the same MaxTextureWidth and MaxTextureHeight.",
                    nameof(options));
        }

        return BmFontIncrementalSession.Begin(fontData, options, _atlas);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var font in _atlas.Members)
            font.Dispose();
    }
}
