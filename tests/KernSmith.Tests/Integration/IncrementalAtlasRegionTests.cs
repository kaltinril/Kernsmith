using KernSmith.Output.Model;
using Shouldly;

namespace KernSmith.Tests.Integration;

/// <summary>
/// <see cref="IncrementalAtlas.ForRegion"/>: incremental fonts packed into a caller-supplied
/// rectangle of a caller-owned texture, with positions in full-texture space.
/// </summary>
[Collection("RasterizerFactory")]
public class IncrementalAtlasRegionTests
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private static byte[] Roboto() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Roboto-Regular.ttf"));

    private static byte[] NotoSans() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "NotoSans-Regular-Latin.ttf"));

    private static void ShouldBeInside(IEnumerable<CharEntry> chars, int x, int y, int width, int height)
    {
        foreach (var c in chars)
        {
            c.X.ShouldBeGreaterThanOrEqualTo(x, $"U+{c.Id:X4} left of the region");
            c.Y.ShouldBeGreaterThanOrEqualTo(y, $"U+{c.Id:X4} above the region");
            (c.X + c.Width).ShouldBeLessThanOrEqualTo(x + width, $"U+{c.Id:X4} right of the region");
            (c.Y + c.Height).ShouldBeLessThanOrEqualTo(y + height, $"U+{c.Id:X4} below the region");
        }
    }

    [Fact]
    public void ForRegion_FirstGlyph_PlacedAtRegionOriginInTextureSpace()
    {
        var atlas = IncrementalAtlas.ForRegion(1024, 1024, x: 300, y: 200, width: 256, height: 256);
        using var session = BmFont.BeginIncremental(Roboto(), new FontGeneratorOptions { Size = 32 }, atlas);

        var result = session.AddGlyphs("A");

        var added = result.Added.ShouldHaveSingleItem();
        added.X.ShouldBe(300);
        added.Y.ShouldBe(200);
        added.PageIndex.ShouldBe(0);
        session.CurrentModel.Characters.ShouldHaveSingleItem().X.ShouldBe(300);
        session.CurrentModel.Characters.ShouldHaveSingleItem().Y.ShouldBe(200);
    }

    [Fact]
    public void ForRegion_ManyGlyphs_NothingPlacedOutsideRegion()
    {
        var atlas = IncrementalAtlas.ForRegion(1024, 1024, x: 300, y: 200, width: 256, height: 256);
        using var session = BmFont.BeginIncremental(Roboto(), new FontGeneratorOptions { Size = 20 }, atlas);

        foreach (var batch in new[] { "ASDF", "xyz", Alphabet })
        {
            var result = session.AddGlyphs(batch);
            foreach (var a in result.Added)
            {
                a.X.ShouldBeGreaterThanOrEqualTo(300);
                a.Y.ShouldBeGreaterThanOrEqualTo(200);
                (a.X + a.Width).ShouldBeLessThanOrEqualTo(556);
                (a.Y + a.Height).ShouldBeLessThanOrEqualTo(456);
            }
        }

        session.CurrentModel.Characters.ShouldAllBe(c => c.Page == 0);
        ShouldBeInside(session.CurrentModel.Characters, 300, 200, 256, 256);
    }

    [Fact]
    public void ForRegion_ScaleWAndScaleH_ReportFullTexture()
    {
        var atlas = IncrementalAtlas.ForRegion(2048, 512, x: 64, y: 32, width: 256, height: 128);
        using var session = BmFont.BeginIncremental(Roboto(), new FontGeneratorOptions { Size = 16 }, atlas);

        var result = session.AddGlyphs("Hello");

        result.PageWidth.ShouldBe(2048);
        result.PageHeight.ShouldBe(512);
        atlas.PageWidth.ShouldBe(2048);
        atlas.PageHeight.ShouldBe(512);
        session.CurrentModel.Common.ScaleW.ShouldBe(2048);
        session.CurrentModel.Common.ScaleH.ShouldBe(512);
        session.CurrentModel.Common.Pages.ShouldBe(1);
    }

    [Fact]
    public void ForRegion_DefaultPolicy_ThrowsOnOverflowAndRollsBackInsideRegion()
    {
        var atlas = IncrementalAtlas.ForRegion(512, 512, x: 100, y: 100, width: 96, height: 96);
        atlas.OverflowPolicy.ShouldBe(AdditionOverflowPolicy.Throw);
        using var session = BmFont.BeginIncremental(Roboto(), new FontGeneratorOptions { Size = 32 }, atlas);
        session.AddGlyphs("A");

        Should.Throw<AtlasPackingException>(() => session.AddGlyphs(Alphabet));

        session.CurrentModel.Characters.Count.ShouldBe(1);
        atlas.PageCount.ShouldBe(1);
        atlas.PageWidth.ShouldBe(512);
        atlas.PageHeight.ShouldBe(512);

        // The rebuilt free space must still be the region minus "A".
        session.AddGlyphs("B").Added.ShouldHaveSingleItem();
        ShouldBeInside(session.CurrentModel.Characters, 100, 100, 96, 96);
    }

    [Fact]
    public void ForRegion_NewPage_SpillsOntoFullSizePagesAtOrigin()
    {
        var atlas = IncrementalAtlas.ForRegion(512, 256, x: 200, y: 100, width: 64, height: 64,
            AdditionOverflowPolicy.NewPage);
        using var session = BmFont.BeginIncremental(Roboto(), new FontGeneratorOptions { Size = 32 }, atlas);

        var result = session.AddGlyphs(Alphabet);

        result.PageCount.ShouldBeGreaterThan(1);
        result.PageGrown.ShouldBeFalse();
        var model = session.CurrentModel;
        model.Common.ScaleW.ShouldBe(512);
        model.Common.ScaleH.ShouldBe(256);
        model.Common.Pages.ShouldBe(result.PageCount);

        var onRegionPage = model.Characters.Where(c => c.Page == 0).ToList();
        onRegionPage.ShouldNotBeEmpty();
        ShouldBeInside(onRegionPage, 200, 100, 64, 64);

        var spilled = model.Characters.Where(c => c.Page > 0).ToList();
        spilled.ShouldNotBeEmpty();
        ShouldBeInside(spilled, 0, 0, 512, 256);
        spilled.ShouldContain(c => c.Page == 1 && c.X == 0 && c.Y == 0);
        // A spill page is a full page: glyphs use space outside the region's footprint.
        spilled.ShouldContain(c => c.X + c.Width > 264 || c.Y + c.Height > 164 || c.X < 200 || c.Y < 100);
    }

    [Fact]
    public void ForRegion_GrowPolicy_ThrowsArgumentException()
    {
        Should.Throw<ArgumentException>(() =>
            IncrementalAtlas.ForRegion(512, 512, 0, 0, 128, 128, AdditionOverflowPolicy.Grow));
    }

    [Theory]
    [InlineData(400, 0, 128, 128)]   // past the right edge
    [InlineData(0, 400, 128, 128)]   // past the bottom edge
    [InlineData(-1, 0, 128, 128)]
    [InlineData(0, 0, 0, 128)]
    public void ForRegion_RegionNotInsideTexture_Throws(int x, int y, int width, int height)
    {
        Should.Throw<ArgumentOutOfRangeException>(() =>
            IncrementalAtlas.ForRegion(512, 512, x, y, width, height));
    }

    [Fact]
    public void ForRegion_TwoFonts_ShareRegionWithoutOverlap()
    {
        var atlas = IncrementalAtlas.ForRegion(1024, 1024, x: 512, y: 256, width: 256, height: 256);
        var robotoOptions = new FontGeneratorOptions { Size = 24, Spacing = new Spacing(1, 1) };
        var notoOptions = new FontGeneratorOptions { Size = 16, Spacing = new Spacing(2, 2) };
        using var roboto = BmFont.BeginIncremental(Roboto(), robotoOptions, atlas);
        using var noto = BmFont.BeginIncremental(NotoSans(), notoOptions, atlas);

        roboto.AddGlyphs("ASDF");
        noto.AddGlyphs("xyz");
        roboto.AddGlyphs("QWER");
        noto.AddGlyphs("0123456789");

        var cells = roboto.CurrentModel.Characters.Select(c => (c, s: robotoOptions.Spacing))
            .Concat(noto.CurrentModel.Characters.Select(c => (c, s: notoOptions.Spacing)))
            .ToList();
        ShouldBeInside(cells.Select(x => x.c), 512, 256, 256, 256);
        foreach (var font in new[] { roboto, noto })
        {
            font.CurrentModel.Common.ScaleW.ShouldBe(1024);
            font.CurrentModel.Common.ScaleH.ShouldBe(1024);
        }

        for (var i = 0; i < cells.Count; i++)
        {
            for (var j = 0; j < cells.Count; j++)
            {
                if (i == j) continue;
                var (a, sa) = cells[i];
                var (b, _) = cells[j];
                var overlaps = a.X < b.X + b.Width && b.X < a.X + a.Width + sa.Horizontal
                    && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height + sa.Vertical;
                overlaps.ShouldBeFalse($"U+{a.Id:X4} overlaps U+{b.Id:X4}");
            }
        }
    }
}
