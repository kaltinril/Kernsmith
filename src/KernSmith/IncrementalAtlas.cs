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
/// cap. Every font packs with its own padding and spacing.</para>
/// <para>When one font's add grows the page (<see cref="AdditionOverflowPolicy.Grow"/>) or adds
/// one (<see cref="AdditionOverflowPolicy.NewPage"/>), every font's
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

    /// <summary>Maximum page width in pixels.</summary>
    public int MaxWidth { get; }

    /// <summary>Maximum page height in pixels.</summary>
    public int MaxHeight { get; }

    /// <summary>What happens when a new glyph of any font does not fit.</summary>
    public AdditionOverflowPolicy OverflowPolicy { get; }

    /// <summary>Current page width in pixels; 0 before the first glyph is added.</summary>
    public int PageWidth => State?.PageWidth ?? 0;

    /// <summary>Current page height in pixels; 0 before the first glyph is added.</summary>
    public int PageHeight => State?.PageHeight ?? 0;

    /// <summary>Current page count; 0 before the first glyph is added.</summary>
    public int PageCount => State?.PageCount ?? 0;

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

        var state = new MaxRectsState(pageWidth, pageHeight, Math.Max(pageCount, 1));
        state.SubtractAll(occupied);
        return state;
    }
}
