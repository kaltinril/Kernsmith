using KernSmith.Output.Model;
using Shouldly;

namespace KernSmith.Tests.Integration;

/// <summary>
/// <see cref="BmFontSharedAtlasSession"/>: several fonts growing glyph by glyph in one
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
    public void AddFont_TwoFacesAndSizes_ShareOnePage()
    {
        using var shared = BmFont.BeginSharedAtlas();
        var options = new[] { Options(32), Options(20) };
        var roboto = shared.AddFont(Roboto(), options[0]);
        var noto = shared.AddFont(NotoSans(), options[1]);

        roboto.AddGlyphs("ASDF");
        noto.AddGlyphs("xyz");

        shared.PageCount.ShouldBe(1);
        foreach (var font in new[] { roboto, noto })
        {
            var model = font.CurrentModel;
            model.Common.Pages.ShouldBe(1);
            model.Common.ScaleW.ShouldBe(shared.PageWidth);
            model.Common.ScaleH.ShouldBe(shared.PageHeight);
            model.Characters.ShouldAllBe(c => c.Page == 0);
        }
        roboto.CurrentModel.Characters.Count.ShouldBe(4);
        noto.CurrentModel.Characters.Count.ShouldBe(3);
        roboto.CurrentModel.Info.Face.ShouldNotBe(noto.CurrentModel.Info.Face);

        ShouldNotOverlap(Cells(new[] { roboto, noto }, options), shared.PageWidth, shared.PageHeight);
    }

    [Fact]
    public void AddGlyphs_InterleavedAcrossFonts_NeverMovesExistingPlacements()
    {
        using var shared = BmFont.BeginSharedAtlas();
        var options = new[] { Options(32), Options(24) };
        var fonts = new[] { shared.AddFont(Roboto(), options[0]), shared.AddFont(NotoSans(), options[1]) };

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
            ShouldNotOverlap(cells, shared.PageWidth, shared.PageHeight);
            before = after;
        }
    }

    [Fact]
    public void AddGlyphs_MixedPaddingAndSpacing_EachFontUsesItsOwn()
    {
        using var shared = BmFont.BeginSharedAtlas();
        var options = new[]
        {
            Options(32, new Padding(3, 2, 1, 4), new Spacing(0, 0)),
            Options(24, Padding.Zero, new Spacing(5, 6)),
        };
        var padded = shared.AddFont(Roboto(), options[0]);
        var spaced = shared.AddFont(NotoSans(), options[1]);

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

        ShouldNotOverlap(Cells(new[] { padded, spaced }, options), shared.PageWidth, shared.PageHeight);
    }

    [Fact]
    public void Grow_OtherFontOverflows_EveryModelReportsGrownPageAndNothingMoves()
    {
        using var shared = BmFont.BeginSharedAtlas(AdditionOverflowPolicy.Grow);
        var options = new[] { Options(32), Options(48) };
        var roboto = shared.AddFont(Roboto(), options[0]);
        var noto = shared.AddFont(NotoSans(), options[1]);

        roboto.AddGlyphs("ASDF");
        var initialWidth = shared.PageWidth;
        var initialHeight = shared.PageHeight;
        var robotoModelBefore = roboto.CurrentModel; // cached before the other font grows the page
        robotoModelBefore.Common.ScaleW.ShouldBe(initialWidth);
        var before = Positions(Cells(new[] { roboto, noto }, options));

        var result = noto.AddGlyphs(Alphabet);

        result.PageGrown.ShouldBeTrue();
        result.PageCount.ShouldBe(1);
        (result.PageWidth * result.PageHeight).ShouldBeGreaterThan(initialWidth * initialHeight);
        shared.PageWidth.ShouldBe(result.PageWidth);
        shared.PageHeight.ShouldBe(result.PageHeight);
        shared.PageCount.ShouldBe(1);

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
        ShouldNotOverlap(cells, shared.PageWidth, shared.PageHeight);
    }

    [Fact]
    public void NewPage_OtherFontOverflows_AddsPageForEveryModelAndKeepsSize()
    {
        using var shared = BmFont.BeginSharedAtlas(AdditionOverflowPolicy.NewPage);
        var options = new[] { Options(32), Options(48) };
        var roboto = shared.AddFont(Roboto(), options[0]);
        var noto = shared.AddFont(NotoSans(), options[1]);

        roboto.AddGlyphs("ASDF");
        var width = shared.PageWidth;
        var height = shared.PageHeight;
        roboto.CurrentModel.Common.Pages.ShouldBe(1); // cached before the other font adds pages
        var before = Positions(Cells(new[] { roboto, noto }, options));

        var result = noto.AddGlyphs(Alphabet);

        result.PageGrown.ShouldBeFalse();
        result.PageCount.ShouldBeGreaterThan(1);
        result.PageWidth.ShouldBe(width);
        result.PageHeight.ShouldBe(height);
        shared.PageCount.ShouldBe(result.PageCount);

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
        using var shared = BmFont.BeginSharedAtlas(AdditionOverflowPolicy.Throw);
        var options = new[] { Options(32), Options(12) };
        var roboto = shared.AddFont(Roboto(), options[0]);
        var noto = shared.AddFont(NotoSans(), options[1]);

        roboto.AddGlyphs("ASDF");
        var width = shared.PageWidth;
        var height = shared.PageHeight;
        var before = Positions(Cells(new[] { roboto, noto }, options));

        Should.Throw<AtlasPackingException>(() => noto.AddGlyphs(Alphabet + Alphabet.ToLowerInvariant() + "!@#$%^&*()"));

        // All-or-nothing, and the page is untouched.
        noto.CurrentModel.Characters.ShouldBeEmpty();
        shared.PageWidth.ShouldBe(width);
        shared.PageHeight.ShouldBe(height);
        shared.PageCount.ShouldBe(1);

        // The rebuilt free space must still exclude the other font's glyphs.
        var retry = noto.AddGlyphs(".");
        retry.Added.ShouldHaveSingleItem();
        var cells = Cells(new[] { roboto, noto }, options);
        ShouldKeepPositions(before, Positions(cells));
        ShouldNotOverlap(cells, width, height);
    }

    [Fact]
    public void AddFont_DifferentMaxTextureSizes_AreAccepted()
    {
        using var shared = BmFont.BeginSharedAtlas();
        shared.AddFont(Roboto(), Options(32));
        var other = Options(20);
        other.MaxTextureWidth = 2048;

        shared.AddFont(NotoSans(), other);

        shared.Fonts.Count.ShouldBe(2);
    }

    [Fact]
    public void Grow_SessionCapLimitsGrowth_FontsOwnMaxTextureSizeIgnored()
    {
        using var shared = BmFont.BeginSharedAtlas(AdditionOverflowPolicy.Grow, maxTextureWidth: 128, maxTextureHeight: 128);
        var roboto = shared.AddFont(Roboto(), Options(32)); // own cap: the 1024 default
        var noto = shared.AddFont(NotoSans(), Options(48));

        roboto.AddGlyphs("ASDF");
        shared.PageWidth.ShouldBeLessThanOrEqualTo(128);
        shared.PageHeight.ShouldBeLessThanOrEqualTo(128);

        // 62 glyphs at 48px cannot fit 128x128; growing past the session cap must throw.
        Should.Throw<AtlasPackingException>(() => noto.AddGlyphs(Alphabet));
        shared.PageWidth.ShouldBeLessThanOrEqualTo(128);
        shared.PageHeight.ShouldBeLessThanOrEqualTo(128);
        noto.CurrentModel.Characters.ShouldBeEmpty();
    }

    [Fact]
    public void AddFont_UnsupportedOption_ThrowsNotSupported()
    {
        using var shared = BmFont.BeginSharedAtlas();
        var options = Options(32);
        options.ChannelPacking = true;

        Should.Throw<NotSupportedException>(() => shared.AddFont(Roboto(), options));
    }
}
