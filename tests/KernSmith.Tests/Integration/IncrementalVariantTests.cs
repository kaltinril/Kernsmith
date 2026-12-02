using KernSmith.Output;
using KernSmith.Output.Model;
using Shouldly;

namespace KernSmith.Tests.Integration;

/// <summary>
/// <see cref="FontGeneratorOptions.Variants"/> in an incremental session: each added character's
/// variant glyphs (e.g. the drop-shadow silhouette) pack into the same pages as the main glyphs,
/// and the variant model grows with the main one.
/// </summary>
[Collection("RasterizerFactory")]
public class IncrementalVariantTests
{
    private const string Shadow = "shadow";
    private const string Ascii = "!\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";

    private static byte[] LoadTestFont() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Roboto-Regular.ttf"));

    private static FontGeneratorOptions Options(string? characters = null) => new()
    {
        Size = 32,
        Characters = characters is null ? CharacterSet.Ascii : CharacterSet.FromChars(characters),
        Variants = new[] { new AtlasVariant(Shadow, AtlasVariantKind.ShadowSilhouette, BlurRadius: 2) },
    };

    private static bool Overlaps(CharEntry a, CharEntry b)
    {
        if (a.Page != b.Page) return false;
        return a.X < b.X + b.Width && b.X < a.X + a.Width
            && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
    }

    /// <summary>Every char of both models lies inside the pages, and no two cells overlap.</summary>
    private static void ShouldBeValidSharedAtlas(BmFontIncrementalSession session)
    {
        var all = session.CurrentModel.Characters
            .Concat(session.CurrentVariantModels[Shadow].Characters)
            .Where(c => c.Width > 0 && c.Height > 0)
            .ToList();
        foreach (var c in all)
        {
            c.Page.ShouldBeLessThan(session.PageCount);
            (c.X + c.Width).ShouldBeLessThanOrEqualTo(session.PageWidth);
            (c.Y + c.Height).ShouldBeLessThanOrEqualTo(session.PageHeight);
        }
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                Overlaps(all[i], all[j]).ShouldBeFalse($"cells of U+{all[i].Id:X4} and U+{all[j].Id:X4} overlap");
    }

    /// <summary>Sizes, offsets and advances match a full Generate; atlas positions may differ.</summary>
    private static void MetricsShouldMatch(IEnumerable<CharEntry> actual, BmFontModel expected, string label)
    {
        var expectedById = expected.Characters.ToDictionary(c => c.Id);
        foreach (var c in actual)
        {
            var e = expectedById[c.Id];
            (c.Width, c.Height, c.XOffset, c.YOffset, c.XAdvance)
                .ShouldBe((e.Width, e.Height, e.XOffset, e.YOffset, e.XAdvance), $"{label} U+{c.Id:X4}");
        }
    }

    [Fact]
    public void BeginIncremental_AddGlyphs_AddsVariantGlyphsIntoTheGrowingPages()
    {
        var fontData = LoadTestFont();
        using var session = BmFont.BeginIncremental(fontData, Options());

        var first = session.AddGlyphs("AB");
        var before = session.CurrentVariantModels[Shadow].Characters.ToDictionary(c => c.Id);
        var second = session.AddGlyphs(Ascii);

        second.PageGrown.ShouldBeTrue();
        first.VariantAdded[Shadow].Select(g => g.Codepoint).ShouldBe(first.Added.Select(g => g.Codepoint), ignoreOrder: true);
        second.VariantAdded[Shadow].Select(g => g.Codepoint).ShouldBe(second.Added.Select(g => g.Codepoint), ignoreOrder: true);

        var main = session.CurrentModel;
        var variant = session.CurrentVariantModels[Shadow];
        variant.Characters.Select(c => c.Id).ShouldBe(main.Characters.Select(c => c.Id), ignoreOrder: true);
        foreach (var ch in Ascii)
            variant.Characters.ShouldContain(c => c.Id == ch);
        (variant.Common.ScaleW, variant.Common.ScaleH, variant.Common.Pages)
            .ShouldBe((session.PageWidth, session.PageHeight, session.PageCount));

        // Already-placed variant glyphs never move.
        var after = variant.Characters.ToDictionary(c => c.Id);
        foreach (var (id, c) in before)
            (after[id].X, after[id].Y, after[id].Page).ShouldBe((c.X, c.Y, c.Page));

        ShouldBeValidSharedAtlas(session);

        session.GetVariantFntText(Shadow).ShouldContain($"char id={(int)'Q'} ", Case.Sensitive);
        Should.Throw<KeyNotFoundException>(() => session.GetVariantFntText("bold"));
    }

    [Fact]
    public void BeginIncremental_VariantMetricsMatchFullGenerate()
    {
        var fontData = LoadTestFont();
        using var session = BmFont.BeginIncremental(fontData, Options());
        session.AddGlyphs("AB");
        session.AddGlyphs("gjQ");

        var generated = BmFont.Generate(fontData, Options("ABgjQ"));

        MetricsShouldMatch(session.CurrentModel.Characters, generated.Model, "main");
        MetricsShouldMatch(session.CurrentVariantModels[Shadow].Characters, generated.VariantModels[Shadow], "shadow");
        session.CurrentModel.Extended!.Variants.ShouldBe(new[] { Shadow });
        session.CurrentVariantModels[Shadow].Extended!.VariantOf.ShouldBe(generated.VariantModels[Shadow].Extended!.VariantOf);
    }

    [Fact]
    public void BeginIncremental_VariantPixelsMatchFullGenerate()
    {
        var fontData = LoadTestFont();
        using var session = BmFont.BeginIncremental(fontData, Options());
        var added = session.AddGlyphs("AB").VariantAdded[Shadow]
            .Concat(session.AddGlyphs("gjQ").VariantAdded[Shadow])
            .ToList();

        var generated = BmFont.Generate(fontData, Options("ABgjQ"));
        var expectedById = generated.VariantModels[Shadow].Characters.ToDictionary(c => c.Id);
        var pages = generated.VariantPages[Shadow];

        added.Count.ShouldBe(5);
        foreach (var g in added)
        {
            // Padding is zero, so the cell is the glyph bitmap.
            var e = expectedById[g.Codepoint];
            var page = pages[e.Page];
            g.RawFormat.ShouldBe(page.Format, $"U+{g.Codepoint:X4}");
            (g.Width, g.Height).ShouldBe((e.Width, e.Height), $"U+{g.Codepoint:X4}");
            g.RawPixels.ShouldContain(b => b != 0, $"U+{g.Codepoint:X4} has no coverage");

            var bytesPerPixel = page.Format == PixelFormat.Rgba32 ? 4 : 1;
            var rowBytes = g.Width * bytesPerPixel;
            for (var row = 0; row < g.Height; row++)
            {
                var actualRow = g.RawPixels.AsSpan(row * g.Pitch, rowBytes).ToArray();
                var expectedRow = page.PixelData.AsSpan(
                    ((e.Y + row) * page.Width + e.X) * bytesPerPixel, rowBytes).ToArray();
                actualRow.ShouldBe(expectedRow, $"U+{g.Codepoint:X4} row {row}");
            }
        }
    }

    [Fact]
    public void BeginIncremental_AlreadyPresentChar_IsANoOpForMainAndVariant()
    {
        using var session = BmFont.BeginIncremental(LoadTestFont(), Options());
        session.AddGlyphs("AB");
        var mainCount = session.CurrentModel.Characters.Count;
        var variantCount = session.CurrentVariantModels[Shadow].Characters.Count;

        var result = session.AddGlyphs("A");

        result.Added.ShouldBeEmpty();
        result.VariantAdded[Shadow].ShouldBeEmpty();
        result.AlreadyPresent.ShouldBe(new[] { (int)'A' });
        session.CurrentModel.Characters.Count.ShouldBe(mainCount);
        session.CurrentVariantModels[Shadow].Characters.Count.ShouldBe(variantCount);
    }

    [Fact]
    public void ResumeIncremental_WithExistingVariants_AddsVariantGlyphsWithoutOverlap()
    {
        var fontData = LoadTestFont();
        var options = Options("ABC");
        var generated = BmFont.Generate(fontData, options);
        var existingVariant = generated.VariantModels[Shadow].Characters.ToDictionary(c => c.Id);

        using var session = BmFont.ResumeIncremental(fontData, options, generated.Model, generated.VariantModels);
        var result = session.AddGlyphs("XYZ" + Ascii);

        result.Added.ShouldNotBeEmpty();
        result.VariantAdded[Shadow].Select(g => g.Codepoint).ShouldBe(result.Added.Select(g => g.Codepoint), ignoreOrder: true);

        var variant = session.CurrentVariantModels[Shadow];
        foreach (var ch in "ABCXYZ")
            variant.Characters.ShouldContain(c => c.Id == ch);
        foreach (var (id, c) in existingVariant)
            variant.Characters.Single(v => v.Id == id).ShouldBe(c);

        ShouldBeValidSharedAtlas(session);

        var full = BmFont.Generate(fontData, Options("ABC" + "XYZ" + Ascii));
        MetricsShouldMatch(session.CurrentModel.Characters, full.Model, "main");
        MetricsShouldMatch(variant.Characters, full.VariantModels[Shadow], "shadow");

        var again = session.AddGlyphs("A");
        again.Added.ShouldBeEmpty();
        again.VariantAdded[Shadow].ShouldBeEmpty();
    }

    [Fact]
    public void ResumeIncremental_WithVariantsButNoExistingVariants_Throws()
    {
        var fontData = LoadTestFont();
        var options = Options("ABC");
        var generated = BmFont.Generate(fontData, options);

        var ex = Should.Throw<ArgumentException>(() => BmFont.ResumeIncremental(fontData, options, generated.Model));
        ex.Message.ShouldContain("existingVariants", Case.Sensitive);
    }

    [Fact]
    public void ResumeIncremental_ExistingVariantsNotMatchingOptions_Throws()
    {
        var fontData = LoadTestFont();
        var options = Options("ABC");
        var generated = BmFont.Generate(fontData, options);

        Should.Throw<ArgumentException>(() => BmFont.ResumeIncremental(fontData, options, generated.Model,
            new Dictionary<string, BmFontModel> { ["glow"] = generated.VariantModels[Shadow] }));
    }

    [Fact]
    public void SharedAtlas_VariantFontAndSecondFont_NeverOverlapAcrossGrowAndRollback()
    {
        var fontData = LoadTestFont();
        var atlas = new IncrementalAtlas(256, 256);
        using var shadowed = BmFont.BeginIncremental(fontData, Options(), atlas);
        using var other = BmFont.BeginIncremental(fontData, new FontGeneratorOptions { Size = 20 }, atlas);

        var grew = false;
        grew |= shadowed.AddGlyphs("AB").PageGrown;
        grew |= other.AddGlyphs("xy").PageGrown;
        grew |= shadowed.AddGlyphs("CDEFGHIJ").PageGrown;
        grew |= other.AddGlyphs("abc").PageGrown;
        grew.ShouldBeTrue("no add grew the shared page");

        // Too much for the 256x256 cap: some glyphs place before one fails, and the batch
        // rolls back by rebuilding free space from every font's committed occupancy.
        var tooMuch = Ascii + new string(Enumerable.Range(0xC0, 0x40).Select(c => (char)c).ToArray());
        Should.Throw<AtlasPackingException>(() => shadowed.AddGlyphs(tooMuch));
        shadowed.CurrentModel.Characters.ShouldNotContain(c => c.Id == (int)'Z');

        other.AddGlyphs("defghijklmnopqrstuvwz0123456789");
        shadowed.AddGlyphs("K");

        var all = shadowed.CurrentModel.Characters.Select(c => ("main", c))
            .Concat(shadowed.CurrentVariantModels[Shadow].Characters.Select(c => ("shadow", c)))
            .Concat(other.CurrentModel.Characters.Select(c => ("other", c)))
            .Where(x => x.c.Width > 0 && x.c.Height > 0)
            .ToList();
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                Overlaps(all[i].c, all[j].c).ShouldBeFalse(
                    $"{all[i].Item1} U+{all[i].c.Id:X4} overlaps {all[j].Item1} U+{all[j].c.Id:X4}");

        foreach (var model in new[] { shadowed.CurrentModel, shadowed.CurrentVariantModels[Shadow], other.CurrentModel })
            (model.Common.ScaleW, model.Common.ScaleH, model.Common.Pages)
                .ShouldBe((atlas.PageWidth, atlas.PageHeight, atlas.PageCount));
    }

    [Fact]
    public void NoVariants_VariantResultsAreEmpty()
    {
        using var session = BmFont.BeginIncremental(LoadTestFont(), new FontGeneratorOptions { Size = 32 });
        var result = session.AddGlyphs("AB");

        result.VariantAdded.ShouldBeEmpty();
        session.CurrentVariantModels.ShouldBeEmpty();
    }

    [Fact]
    public void BeginIncremental_VariantsWithCustomChannels_ThrowsNotSupported()
    {
        var options = Options();
        options.Channels = new ChannelConfig(Alpha: ChannelContent.GlyphAndOutline);
        options.Outline = 1;
        Should.Throw<NotSupportedException>(() => BmFont.BeginIncremental(LoadTestFont(), options));
    }
}
