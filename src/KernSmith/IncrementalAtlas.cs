using KernSmith.Atlas;

namespace KernSmith;

/// <summary>
/// An atlas that several <see cref="BmFontIncrementalSession"/>s (different faces, sizes or
/// styles) grow into together. Pass the same instance to
/// <see cref="BmFont.BeginIncremental(byte[], FontGeneratorOptions?, IncrementalAtlas)"/> for each
/// font: every font's glyphs share the same free space and page coordinates, and glyphs already
/// placed, of any font, never move.
/// </summary>
/// <remarks>
/// <para><b>Not thread-safe.</b> The atlas and every session packing into it must be used from
/// one thread at a time.</para>
/// <para>The atlas holds the page-size cap and the overflow policy; each font's own
/// <see cref="FontGeneratorOptions.MaxTextureWidth"/>/<see cref="FontGeneratorOptions.MaxTextureHeight"/>
/// are ignored. The first batch with glyphs, from whichever font, sizes the page as
/// <see cref="BmFont.Generate(byte[], FontGeneratorOptions?)"/> would for that batch, within the
/// cap; a <see cref="ForRegion"/> atlas's page is the whole texture. Every font packs with its own padding and spacing.</para>
/// <para>When one font's add grows the page (<see cref="AdditionOverflowPolicy.Grow"/>) or adds
/// one (<see cref="AdditionOverflowPolicy.NewPage"/>, or both under
/// <see cref="AdditionOverflowPolicy.GrowThenNewPage"/>), every font's
/// <see cref="BmFontIncrementalSession.CurrentModel"/> reports the new page size and count;
/// that add's <see cref="Output.GlyphAdditionResult"/> reports the change.</para>
/// <para>The atlas does not own the sessions: dispose each one. A disposed session keeps its
/// glyphs' space reserved.</para>
/// </remarks>
public sealed class IncrementalAtlas
{
    private readonly List<BmFontIncrementalSession> _members = new();

    /// <summary>Creates an empty shared atlas.</summary>
    /// <param name="maxWidth">Maximum page width in pixels, for initial sizing and <see cref="AdditionOverflowPolicy.Grow"/>.</param>
    /// <param name="maxHeight">Maximum page height in pixels, for initial sizing and <see cref="AdditionOverflowPolicy.Grow"/>.</param>
    /// <param name="overflowPolicy">What to do when a new glyph of any font does not fit (default: grow the page).</param>
    public IncrementalAtlas(int maxWidth, int maxHeight, AdditionOverflowPolicy overflowPolicy = AdditionOverflowPolicy.Grow)
    {
        if (maxWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth), $"maxWidth must be positive, was {maxWidth}.");
        if (maxHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxHeight), $"maxHeight must be positive, was {maxHeight}.");

        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
        OverflowPolicy = overflowPolicy;
    }

    /// <summary>
    /// Creates an empty shared atlas bound to a rectangle of a texture the caller owns (a
    /// sprite sheet, a render target). Glyphs of every font packed into it land inside the
    /// rectangle, and every position (<see cref="Output.AddedGlyph"/> and each model's chars)
    /// is in full-texture space, so the caller blits the returned pixels straight into its
    /// texture. KernSmith never reads or writes the texture itself.
    /// </summary>
    /// <remarks>
    /// Each font's <c>scaleW</c>/<c>scaleH</c>, and <see cref="PageWidth"/>/<see cref="PageHeight"/>,
    /// report the full texture size, as <see cref="FontGeneratorOptions.TargetRegion"/> does.
    /// Under <see cref="AdditionOverflowPolicy.NewPage"/>, glyphs that do not fit the rectangle
    /// go to new KernSmith-owned pages of the full texture size, packed from (0, 0).
    /// </remarks>
    /// <param name="textureWidth">Width of the caller's texture in pixels.</param>
    /// <param name="textureHeight">Height of the caller's texture in pixels.</param>
    /// <param name="x">Left edge of the rectangle in the texture.</param>
    /// <param name="y">Top edge of the rectangle in the texture.</param>
    /// <param name="width">Width of the rectangle in pixels.</param>
    /// <param name="height">Height of the rectangle in pixels.</param>
    /// <param name="overflowPolicy">What to do when a new glyph does not fit the rectangle:
    /// <see cref="AdditionOverflowPolicy.Throw"/> (default) or <see cref="AdditionOverflowPolicy.NewPage"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive or the rectangle is not inside the texture.</exception>
    /// <exception cref="ArgumentException"><paramref name="overflowPolicy"/> is
    /// <see cref="AdditionOverflowPolicy.Grow"/> or <see cref="AdditionOverflowPolicy.GrowThenNewPage"/>:
    /// the caller's rectangle cannot grow.</exception>
    public static IncrementalAtlas ForRegion(
        int textureWidth, int textureHeight, int x, int y, int width, int height,
        AdditionOverflowPolicy overflowPolicy = AdditionOverflowPolicy.Throw)
    {
        if (overflowPolicy is AdditionOverflowPolicy.Grow or AdditionOverflowPolicy.GrowThenNewPage)
            throw new ArgumentException(
                "A region atlas cannot grow; use AdditionOverflowPolicy.Throw or NewPage.", nameof(overflowPolicy));
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"width must be positive, was {width}.");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), $"height must be positive, was {height}.");
        if (x < 0 || y < 0 || (long)x + width > textureWidth || (long)y + height > textureHeight)
            throw new ArgumentOutOfRangeException(nameof(x),
                $"Region ({x},{y} {width}x{height}) is not inside the {textureWidth}x{textureHeight} texture.");

        return new IncrementalAtlas(textureWidth, textureHeight, overflowPolicy)
        {
            Region = new MaxRectsState.Rect(x, y, width, height),
        };
    }

    /// <summary>Maximum page width in pixels; the texture width for a <see cref="ForRegion"/> atlas.</summary>
    public int MaxWidth { get; }

    /// <summary>Maximum page height in pixels; the texture height for a <see cref="ForRegion"/> atlas.</summary>
    public int MaxHeight { get; }

    /// <summary>What happens when a new glyph of any font does not fit.</summary>
    public AdditionOverflowPolicy OverflowPolicy { get; }

    /// <summary>Current page width in pixels; 0 before the first glyph is added.</summary>
    public int PageWidth => State?.PageWidth ?? 0;

    /// <summary>Current page height in pixels; 0 before the first glyph is added.</summary>
    public int PageHeight => State?.PageHeight ?? 0;

    /// <summary>Current page count; 0 before the first glyph is added.</summary>
    public int PageCount => State?.PageCount ?? 0;

    /// <summary>The caller's texture region for a <see cref="ForRegion"/> atlas, else null.</summary>
    internal MaxRectsState.Rect? Region { get; private init; }

    /// <summary>Null until the first batch with glyphs sizes the page.</summary>
    internal MaxRectsState? State { get; set; }

    internal IReadOnlyList<BmFontIncrementalSession> Members => _members;

    internal void AddMember(BmFontIncrementalSession session) => _members.Add(session);

    /// <summary>
    /// Reconstructs the free-list state from every member's committed occupancy, each
    /// char extended by its own font's spacing. Used by Resume and the mid-batch rollback.
    /// </summary>
    internal MaxRectsState Rebuild(int pageWidth, int pageHeight, int pageCount)
    {
        var occupied = new List<OccupiedRect>();
        foreach (var member in _members)
            member.CollectOccupancy(occupied);

        var state = CreateState(pageWidth, pageHeight, Math.Max(pageCount, 1));
        state.SubtractAll(occupied);
        return state;
    }

    /// <summary>Fresh free space: fully free pages, except page 0 of a region atlas, whose
    /// free space is the region.</summary>
    internal MaxRectsState CreateState(int pageWidth, int pageHeight, int pageCount)
        => new(pageWidth, pageHeight, pageCount, Region);
}
