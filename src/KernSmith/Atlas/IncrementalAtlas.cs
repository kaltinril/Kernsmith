namespace KernSmith.Atlas;

/// <summary>
/// The packing state behind one or more <see cref="BmFontIncrementalSession"/>s: one
/// <see cref="MaxRectsState"/>, one overflow policy, one page-size cap, and the fonts placed in it. A
/// single-font session owns a private one; <see cref="BmFontSharedAtlasSession"/> shares one
/// across all its fonts.
/// </summary>
internal sealed class IncrementalAtlas
{
    private readonly List<BmFontIncrementalSession> _members = new();

    public IncrementalAtlas(AdditionOverflowPolicy overflowPolicy, int maxWidth, int maxHeight)
    {
        OverflowPolicy = overflowPolicy;
        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
    }

    public AdditionOverflowPolicy OverflowPolicy { get; }

    /// <summary>Page width cap for initial sizing and Grow; members' own options are not consulted.</summary>
    public int MaxWidth { get; }

    /// <summary>Page height cap for initial sizing and Grow; members' own options are not consulted.</summary>
    public int MaxHeight { get; }

    /// <summary>Null until the first batch with glyphs sizes the page.</summary>
    public MaxRectsState? State { get; set; }

    public IReadOnlyList<BmFontIncrementalSession> Members => _members;

    public void AddMember(BmFontIncrementalSession session) => _members.Add(session);

    /// <summary>
    /// Reconstructs the free-list state from every member's committed occupancy, each
    /// char extended by its own font's spacing. Used by the mid-batch rollback.
    /// </summary>
    public MaxRectsState Rebuild(int pageWidth, int pageHeight, int pageCount)
    {
        var occupied = new List<OccupiedRect>();
        foreach (var member in _members)
            member.CollectOccupancy(occupied);

        var state = new MaxRectsState(pageWidth, pageHeight, Math.Max(pageCount, 1));
        state.SubtractAll(occupied);
        return state;
    }
}
