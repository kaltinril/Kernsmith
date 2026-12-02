using KernSmith.Output.Model;
using Shouldly;

namespace KernSmith.Tests.Integration;

/// <summary>
/// <see cref="IncrementalAtlas"/>: several incremental sessions growing glyph by glyph in one
/// shared atlas, with stable packing across every font.
/// </summary>
[Collection("RasterizerFactory")]
public class SharedAtlasSessionTests
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private static byte[] Roboto() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Roboto-Regular.ttf"));

    private static byte[] NotoSans() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "NotoSans-Regular-Latin.ttf"));

    private static FontGeneratorOptions Options(float size, Padding? padding = null, Spacing? spacing = null)
    {
        var options = new FontGeneratorOptions { Size = size };
        if (padding is { } p) options.Padding = p;
        if (spacing is { } s) options.Spacing = s;
        return options;
    }

    private readonly record struct Cell(int Font, int Id, int Page, int X, int Y, int Width, int Height, Spacing Spacing);

    private static List<Cell> Cells(IReadOnlyList<BmFontIncrementalSession> fonts, IReadOnlyList<FontGeneratorOptions> options)
    {
        var cells = new List<Cell>();
        for (var f = 0; f < fonts.Count; f++)
        {
            foreach (var c in fonts[f].CurrentModel.Characters)
                cells.Add(new Cell(f, c.Id, c.Page, c.X, c.Y, c.Width, c.Height, options[f].Spacing));
        }
        return cells;
    }

    /// <summary>
    /// Every cell, extended by its own font's spacing, is disjoint from every other cell, and
    /// every cell lies inside the page.
    /// </summary>
    private static void ShouldNotOverlap(List<Cell> cells, int pageWidth, int pageHeight)
    {
        foreach (var a in cells)
        {
            (a.X + a.Width).ShouldBeLessThanOrEqualTo(pageWidth, $"font {a.Font} U+{a.Id:X4} leaves the page");
            (a.Y + a.Height).ShouldBeLessThanOrEqualTo(pageHeight, $"font {a.Font} U+{a.Id:X4} leaves the page");
            foreach (var b in cells)
            {
                if (a.Equals(b) || a.Page != b.Page) continue;
                var overlaps = a.X < b.X + b.Width && b.X < a.X + a.Width + a.Spacing.Horizontal
                    && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height + a.Spacing.Vertical;
                overlaps.ShouldBeFalse($"font {a.Font} U+{a.Id:X4} (with its spacing) overlaps font {b.Font} U+{b.Id:X4}");
            }
        }
    }

    private static Dictionary<(int Font, int Id), (int Page, int X, int Y)> Positions(List<Cell> cells) =>
        cells.ToDictionary(c => (c.Font, c.Id), c => (c.Page, c.X, c.Y));

    private static void ShouldKeepPositions(
        Dictionary<(int Font, int Id), (int Page, int X, int Y)> before,
        Dictionary<(int Font, int Id), (int Page, int X, int Y)> after)
    {
        foreach (var (key, pos) in before)
            after[key].ShouldBe(pos, $"font {key.Font} U+{key.Id:X4} moved");
    }

    [Fact]
    public void SharedAtlas_TwoFacesAndSizes_ShareOnePage()
    {
        var atlas = new IncrementalAtlas(1024, 1024);
        var options = new[] { Options(32), Options(20) };
        using var roboto = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), options[1], atlas);

        roboto.AddGlyphs("ASDF");
        noto.AddGlyphs("xyz");

        atlas.PageCount.ShouldBe(1);
        foreach (var font in new[] { roboto, noto })
        {
            var model = font.CurrentModel;
            model.Common.Pages.ShouldBe(1);
            model.Common.ScaleW.ShouldBe(atlas.PageWidth);
            model.Common.ScaleH.ShouldBe(atlas.PageHeight);
            model.Characters.ShouldAllBe(c => c.Page == 0);
        }
        roboto.CurrentModel.Characters.Count.ShouldBe(4);
        noto.CurrentModel.Characters.Count.ShouldBe(3);
        roboto.CurrentModel.Info.Face.ShouldNotBe(noto.CurrentModel.Info.Face);

        ShouldNotOverlap(Cells(new[] { roboto, noto }, options), atlas.PageWidth, atlas.PageHeight);
    }

    [Fact]
    public void AddGlyphs_InterleavedAcrossFonts_NeverMovesExistingPlacements()
    {
        var atlas = new IncrementalAtlas(1024, 1024);
        var options = new[] { Options(32), Options(24) };
        using var roboto = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), options[1], atlas);
        var fonts = new[] { roboto, noto };

        var steps = new (int Font, string Chars)[]
        {
            (0, "ASDF"), (1, "abc"), (0, "QW"), (1, Alphabet), (0, Alphabet),
        };
        var before = new Dictionary<(int Font, int Id), (int Page, int X, int Y)>();
        foreach (var (font, chars) in steps)
        {
            fonts[font].AddGlyphs(chars);
            var cells = Cells(fonts, options);
            var after = Positions(cells);
            ShouldKeepPositions(before, after);
            ShouldNotOverlap(cells, atlas.PageWidth, atlas.PageHeight);
            before = after;
        }
    }

    [Fact]
    public void AddGlyphs_MixedPaddingAndSpacing_EachFontUsesItsOwn()
    {
        var atlas = new IncrementalAtlas(1024, 1024);
        var options = new[]
        {
            Options(32, new Padding(3, 2, 1, 4), new Spacing(0, 0)),
            Options(24, Padding.Zero, new Spacing(5, 6)),
        };
        using var padded = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var spaced = BmFont.BeginIncremental(NotoSans(), options[1], atlas);

        var paddedResult = padded.AddGlyphs("ASDF");
        var spacedResult = spaced.AddGlyphs("ASDF");

        foreach (var g in paddedResult.Added)
        {
            g.Char.Width.ShouldBe(g.Width + 2 + 4);
            g.Char.Height.ShouldBe(g.Height + 3 + 1);
        }
        foreach (var g in spacedResult.Added)
        {
            g.Char.Width.ShouldBe(g.Width);
            g.Char.Height.ShouldBe(g.Height);
        }
        padded.CurrentModel.Info.Padding.ShouldBe(options[0].Padding);
        spaced.CurrentModel.Info.Spacing.ShouldBe(options[1].Spacing);

        ShouldNotOverlap(Cells(new[] { padded, spaced }, options), atlas.PageWidth, atlas.PageHeight);
    }

    [Fact]
    public void Grow_OtherFontOverflows_EveryModelReportsGrownPageAndNothingMoves()
    {
        var atlas = new IncrementalAtlas(1024, 1024, AdditionOverflowPolicy.Grow);
        var options = new[] { Options(32), Options(48) };
        using var roboto = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), options[1], atlas);

        roboto.AddGlyphs("ASDF");
        var initialWidth = atlas.PageWidth;
        var initialHeight = atlas.PageHeight;
        var robotoModelBefore = roboto.CurrentModel; // cached before the other font grows the page
        robotoModelBefore.Common.ScaleW.ShouldBe(initialWidth);
        var before = Positions(Cells(new[] { roboto, noto }, options));

        var result = noto.AddGlyphs(Alphabet);

        result.PageGrown.ShouldBeTrue();
        result.PageCount.ShouldBe(1);
        (result.PageWidth * result.PageHeight).ShouldBeGreaterThan(initialWidth * initialHeight);
        atlas.PageWidth.ShouldBe(result.PageWidth);
        atlas.PageHeight.ShouldBe(result.PageHeight);
        atlas.PageCount.ShouldBe(1);

        foreach (var font in new[] { roboto, noto })
        {
            font.PageWidth.ShouldBe(result.PageWidth);
            font.PageHeight.ShouldBe(result.PageHeight);
            font.CurrentModel.Common.ScaleW.ShouldBe(result.PageWidth);
            font.CurrentModel.Common.ScaleH.ShouldBe(result.PageHeight);
            font.CurrentModel.Common.Pages.ShouldBe(1);
        }

        var cells = Cells(new[] { roboto, noto }, options);
        ShouldKeepPositions(before, Positions(cells));
        ShouldNotOverlap(cells, atlas.PageWidth, atlas.PageHeight);
    }

    [Fact]
    public void NewPage_OtherFontOverflows_AddsPageForEveryModelAndKeepsSize()
    {
        var atlas = new IncrementalAtlas(1024, 1024, AdditionOverflowPolicy.NewPage);
        var options = new[] { Options(32), Options(48) };
        using var roboto = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), options[1], atlas);

        roboto.AddGlyphs("ASDF");
        var width = atlas.PageWidth;
        var height = atlas.PageHeight;
        roboto.CurrentModel.Common.Pages.ShouldBe(1); // cached before the other font adds pages
        var before = Positions(Cells(new[] { roboto, noto }, options));

        var result = noto.AddGlyphs(Alphabet);

        result.PageGrown.ShouldBeFalse();
        result.PageCount.ShouldBeGreaterThan(1);
        result.PageWidth.ShouldBe(width);
        result.PageHeight.ShouldBe(height);
        atlas.PageCount.ShouldBe(result.PageCount);

        foreach (var font in new[] { roboto, noto })
        {
            font.PageCount.ShouldBe(result.PageCount);
            font.CurrentModel.Common.Pages.ShouldBe(result.PageCount);
            font.CurrentModel.Pages.Count.ShouldBe(result.PageCount);
            font.CurrentModel.Common.ScaleW.ShouldBe(width);
            font.CurrentModel.Common.ScaleH.ShouldBe(height);
        }

        var cells = Cells(new[] { roboto, noto }, options);
        ShouldKeepPositions(before, Positions(cells));
        ShouldNotOverlap(cells, width, height);
    }

    [Fact]
    public void Throw_OtherFontOverflows_ThrowsAndRollsBackAgainstEveryFontsOccupancy()
    {
        var atlas = new IncrementalAtlas(1024, 1024, AdditionOverflowPolicy.Throw);
        var options = new[] { Options(32), Options(12) };
        using var roboto = BmFont.BeginIncremental(Roboto(), options[0], atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), options[1], atlas);

        roboto.AddGlyphs("ASDF");
        var width = atlas.PageWidth;
        var height = atlas.PageHeight;
        var before = Positions(Cells(new[] { roboto, noto }, options));

        Should.Throw<AtlasPackingException>(() => noto.AddGlyphs(Alphabet + Alphabet.ToLowerInvariant() + "!@#$%^&*()"));

        // All-or-nothing, and the page is untouched.
        noto.CurrentModel.Characters.ShouldBeEmpty();
        atlas.PageWidth.ShouldBe(width);
        atlas.PageHeight.ShouldBe(height);
        atlas.PageCount.ShouldBe(1);

        // The rebuilt free space must still exclude the other font's glyphs.
        var retry = noto.AddGlyphs(".");
        retry.Added.ShouldHaveSingleItem();
        var cells = Cells(new[] { roboto, noto }, options);
        ShouldKeepPositions(before, Positions(cells));
        ShouldNotOverlap(cells, width, height);
    }

    [Fact]
    public void Grow_AtlasCapLimitsGrowth_FontsOwnMaxTextureSizeIgnored()
    {
        var atlas = new IncrementalAtlas(maxWidth: 128, maxHeight: 128);
        using var roboto = BmFont.BeginIncremental(Roboto(), Options(32), atlas); // own cap: the 1024 default
        using var noto = BmFont.BeginIncremental(NotoSans(), Options(48), atlas);

        roboto.AddGlyphs("ASDF");
        atlas.PageWidth.ShouldBeLessThanOrEqualTo(128);
        atlas.PageHeight.ShouldBeLessThanOrEqualTo(128);

        // 62 glyphs at 48px cannot fit 128x128; growing past the atlas cap must throw.
        Should.Throw<AtlasPackingException>(() => noto.AddGlyphs(Alphabet));
        atlas.PageWidth.ShouldBeLessThanOrEqualTo(128);
        atlas.PageHeight.ShouldBeLessThanOrEqualTo(128);
        noto.CurrentModel.Characters.ShouldBeEmpty();
    }

    [Fact]
    public void BeginIncremental_AtlasWithConflictingOverflowPolicy_ThrowsArgumentException()
    {
        var atlas = new IncrementalAtlas(1024, 1024, AdditionOverflowPolicy.Grow);

        Should.Throw<ArgumentException>(() =>
            BmFont.BeginIncremental(Roboto(), Options(32), AdditionOverflowPolicy.Throw, atlas));
        atlas.PageCount.ShouldBe(0);
    }

    [Fact]
    public void BeginIncremental_AtlasWithUnsupportedOption_ThrowsNotSupported()
    {
        var atlas = new IncrementalAtlas(1024, 1024);
        var options = Options(32);
        options.ChannelPacking = true;

        Should.Throw<NotSupportedException>(() => BmFont.BeginIncremental(Roboto(), options, atlas));
    }
}
