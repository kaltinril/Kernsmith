using KernSmith.Output.Model;
using Shouldly;

namespace KernSmith.Tests.Integration;

/// <summary>
/// <see cref="AdditionOverflowPolicy.GrowThenNewPage"/>: the page grows to the size cap, then
/// overflow goes to new max-size pages; placed glyphs never move.
/// </summary>
[Collection("RasterizerFactory")]
public class GrowThenNewPageTests
{
    private const string Shadow = "shadow";
    private const string Ascii = "!\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";

    private static byte[] Roboto() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Roboto-Regular.ttf"));

    private static Dictionary<(string Model, int Id), (int Page, int X, int Y)> Positions(
        params (string Name, BmFontModel Model)[] models)
    {
        var positions = new Dictionary<(string, int), (int, int, int)>();
        foreach (var (name, model) in models)
            foreach (var c in model.Characters)
                positions[(name, c.Id)] = (c.Page, c.X, c.Y);
        return positions;
    }

    private static void ShouldKeepPositions(
        Dictionary<(string Model, int Id), (int Page, int X, int Y)> before,
        Dictionary<(string Model, int Id), (int Page, int X, int Y)> after)
    {
        foreach (var (key, position) in before)
            after[key].ShouldBe(position, $"{key.Model} U+{key.Id:X4} moved");
    }

    /// <summary>Every cell lies inside its page, and no two cells on a page overlap.</summary>
    private static void ShouldBeValidAtlas(int pageWidth, int pageHeight, int pageCount,
        params (string Name, BmFontModel Model)[] models)
    {
        var all = models
            .SelectMany(m => m.Model.Characters.Select(c => (m.Name, c)))
            .Where(x => x.c.Width > 0 && x.c.Height > 0)
            .ToList();
        foreach (var (name, c) in all)
        {
            c.Page.ShouldBeLessThan(pageCount, $"{name} U+{c.Id:X4}");
            (c.X + c.Width).ShouldBeLessThanOrEqualTo(pageWidth, $"{name} U+{c.Id:X4} leaves the page");
            (c.Y + c.Height).ShouldBeLessThanOrEqualTo(pageHeight, $"{name} U+{c.Id:X4} leaves the page");
        }
        for (var i = 0; i < all.Count; i++)
        {
            for (var j = i + 1; j < all.Count; j++)
            {
                var (a, b) = (all[i].c, all[j].c);
                var overlaps = a.Page == b.Page
                    && a.X < b.X + b.Width && b.X < a.X + a.Width
                    && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
                overlaps.ShouldBeFalse($"{all[i].Name} U+{a.Id:X4} overlaps {all[j].Name} U+{b.Id:X4}");
            }
        }
    }

    [Fact]
    public void SingleFont_GrowsToMax_ThenAddsMaxSizePages_AndNothingMoves()
    {
        var options = new FontGeneratorOptions { Size = 32, MaxTextureWidth = 128, MaxTextureHeight = 128 };
        using var session = BmFont.BeginIncremental(Roboto(), options, AdditionOverflowPolicy.GrowThenNewPage);

        var first = session.AddGlyphs("A");
        (first.PageWidth * first.PageHeight).ShouldBeLessThan(128 * 128, "the first page must start small");

        var reachedMaxOnOnePage = false;
        var addedPage = false;
        foreach (var ch in Ascii.Where(c => c != 'A'))
        {
            var before = Positions(("main", session.CurrentModel));
            var result = session.AddGlyphs(ch.ToString());

            if (result.PageCount == 1 && (result.PageWidth, result.PageHeight) == (128, 128))
                reachedMaxOnOnePage = true;
            if (result.PageCount > 1)
            {
                // A new page appears only after the first one is at the cap, and at the cap size.
                reachedMaxOnOnePage.ShouldBeTrue("a page was added before the first page reached the cap");
                (result.PageWidth, result.PageHeight).ShouldBe((128, 128));
                addedPage = true;
            }
            result.PageWidth.ShouldBeLessThanOrEqualTo(128);
            result.PageHeight.ShouldBeLessThanOrEqualTo(128);

            ShouldKeepPositions(before, Positions(("main", session.CurrentModel)));
        }

        addedPage.ShouldBeTrue("the ASCII set never overflowed onto a new page");
        var model = session.CurrentModel;
        (model.Common.ScaleW, model.Common.ScaleH, model.Common.Pages)
            .ShouldBe((128, 128, session.PageCount));
        model.Pages.Count.ShouldBe(session.PageCount);
        model.Characters.ShouldContain(c => c.Page == 0 && c.X + c.Width > first.PageWidth || c.Page == 0 && c.Y + c.Height > first.PageHeight,
            "the first page kept glyphs in its grown area");
        ShouldBeValidAtlas(128, 128, session.PageCount, ("main", model));
    }

    [Fact]
    public void SingleFont_OneBatchCrossesGrowAndNewPage_ReportsBoth()
    {
        var options = new FontGeneratorOptions { Size = 32, MaxTextureWidth = 128, MaxTextureHeight = 128 };
        using var session = BmFont.BeginIncremental(Roboto(), options, AdditionOverflowPolicy.GrowThenNewPage);
        session.AddGlyphs("A");
        var before = Positions(("main", session.CurrentModel));

        var result = session.AddGlyphs(Ascii);

        result.PageGrown.ShouldBeTrue();
        result.PageCount.ShouldBeGreaterThan(1);
        (result.PageWidth, result.PageHeight).ShouldBe((128, 128));
        ShouldKeepPositions(before, Positions(("main", session.CurrentModel)));
        ShouldBeValidAtlas(128, 128, result.PageCount, ("main", session.CurrentModel));

        // Already at the cap: a further overflow adds a page without growing.
        var latin1 = new string(Enumerable.Range(0xC0, 0x40).Select(c => (char)c).ToArray());
        var more = session.AddGlyphs(latin1);
        more.PageGrown.ShouldBeFalse();
        more.PageCount.ShouldBeGreaterThan(result.PageCount);
        (more.PageWidth, more.PageHeight).ShouldBe((128, 128));
    }

    [Fact]
    public void SingleFont_GlyphLargerThanMaxPage_ThrowsAndRollsBack()
    {
        var options = new FontGeneratorOptions { Size = 32, MaxTextureWidth = 16, MaxTextureHeight = 128 };
        using var session = BmFont.BeginIncremental(Roboto(), options, AdditionOverflowPolicy.GrowThenNewPage);
        session.AddGlyphs("l");
        var (width, height, pages) = (session.PageWidth, session.PageHeight, session.PageCount);
        height.ShouldBeLessThan(128, "the first page must start below the cap");
        var before = Positions(("main", session.CurrentModel));

        // The tall narrow glyphs sort first and need the page grown and new pages; 'W' is wider
        // than a whole 16-pixel page and fails after they placed.
        const string narrow = "()[]{}|!ij1I/\\";
        Should.Throw<AtlasPackingException>(() => session.AddGlyphs(narrow + "W"));

        (session.PageWidth, session.PageHeight, session.PageCount).ShouldBe((width, height, pages));
        session.CurrentModel.Characters.Select(c => c.Id).ShouldBe(new[] { (int)'l' });

        // The same batch without 'W' does cross the grow and new-page steps, so the failed batch
        // rolled them back.
        var retry = session.AddGlyphs(narrow);
        retry.PageGrown.ShouldBeTrue();
        retry.PageCount.ShouldBeGreaterThan(pages);
        ShouldKeepPositions(before, Positions(("main", session.CurrentModel)));
        ShouldBeValidAtlas(retry.PageWidth, retry.PageHeight, retry.PageCount, ("main", session.CurrentModel));
    }

    [Fact]
    public void SharedAtlas_TwoFontsAndShadowVariant_CrossGrowAndNewPage()
    {
        var fontData = Roboto();
        var atlas = new IncrementalAtlas(128, 128, AdditionOverflowPolicy.GrowThenNewPage);
        using var shadowed = BmFont.BeginIncremental(fontData, new FontGeneratorOptions
        {
            Size = 32,
            Variants = new[] { new AtlasVariant(Shadow, AtlasVariantKind.ShadowSilhouette, BlurRadius: 2) },
        }, atlas);
        using var other = BmFont.BeginIncremental(fontData, new FontGeneratorOptions { Size = 20 }, atlas);

        (string, BmFontModel)[] Models() => new[]
        {
            ("main", shadowed.CurrentModel),
            (Shadow, shadowed.CurrentVariantModels[Shadow]),
            ("other", other.CurrentModel),
        };

        var grew = false;
        var addedPageWithoutGrowing = false;
        var chunks = new[] { "AB", "xy", "CDEF", "abcd", "GHIJKLMN", "efghijkl", "OPQRSTUV", "mnopqrst", "WXYZ0123", "uvwz4567" };
        for (var i = 0; i < chunks.Length; i++)
        {
            var session = i % 2 == 0 ? shadowed : other;
            var before = Positions(Models());
            var pagesBefore = atlas.PageCount;

            var result = session.AddGlyphs(chunks[i]);

            grew |= result.PageGrown;
            addedPageWithoutGrowing |= !result.PageGrown && result.PageCount > pagesBefore && pagesBefore > 0;
            (result.PageWidth, result.PageHeight, result.PageCount)
                .ShouldBe((atlas.PageWidth, atlas.PageHeight, atlas.PageCount));
            ShouldKeepPositions(before, Positions(Models()));
        }

        grew.ShouldBeTrue("no add grew the shared page");
        atlas.PageCount.ShouldBeGreaterThan(1, "no add appended a page");
        addedPageWithoutGrowing.ShouldBeTrue("no add appended a page after the cap");
        (atlas.PageWidth, atlas.PageHeight).ShouldBe((128, 128));

        foreach (var (name, model) in Models())
        {
            (model.Common.ScaleW, model.Common.ScaleH, model.Common.Pages)
                .ShouldBe((128, 128, atlas.PageCount), name);
            model.Pages.Count.ShouldBe(atlas.PageCount, name);
        }
        ShouldBeValidAtlas(128, 128, atlas.PageCount, Models());
    }

    [Fact]
    public void ForRegion_GrowThenNewPagePolicy_ThrowsArgumentException()
    {
        var ex = Should.Throw<ArgumentException>(() =>
            IncrementalAtlas.ForRegion(512, 512, 0, 0, 128, 128, AdditionOverflowPolicy.GrowThenNewPage));
        ex.Message.ShouldContain("NewPage", Case.Sensitive);
    }
}
