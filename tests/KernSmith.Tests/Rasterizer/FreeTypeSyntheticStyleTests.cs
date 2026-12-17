using KernSmith.Rasterizer;
using KernSmith.Rasterizers.FreeType;
using KernSmith.Tests.Rasterizer.StbStructure;
using Shouldly;

namespace KernSmith.Tests.Rasterizer;

/// <summary>
/// FreeType skips a synthetic style the face already has, read from <c>FT_Face.style_flags</c>
/// (<c>FT_STYLE_FLAG_ITALIC</c> = 1, <c>FT_STYLE_FLAG_BOLD</c> = 2, set from OS/2 fsSelection):
/// bold is skipped only on a bold face, italic only on an italic one, and a forced synthetic
/// style is drawn regardless.
/// </summary>
public class FreeTypeSyntheticStyleTests
{
    private const int Size = 48;

    /// <summary>Roboto flagged in OS/2 fsSelection as a bold (bit 5) and/or italic (bit 0) face.</summary>
    private static byte[] Face(bool bold = false, bool italic = false)
    {
        const int fsSelection = 62;
        return SfntEditor.Roboto()
            .SetU16("OS/2", fsSelection, (bold ? 0x20 : 0) | (italic ? 0x01 : 0))
            .Bytes;
    }

    private static string Render(byte[] font, bool bold = false, bool italic = false, bool forceBold = false, bool forceItalic = false)
    {
        using var rasterizer = new FreeTypeRasterizer();
        rasterizer.LoadFont(font);
        var glyph = rasterizer.RasterizeGlyph('H', new RasterOptions
        {
            Size = Size,
            Dpi = 72,
            Bold = bold,
            Italic = italic,
            ForceSyntheticBold = forceBold,
            ForceSyntheticItalic = forceItalic,
        }).ShouldNotBeNull();
        return $"{glyph.Width}x{glyph.Height} +{glyph.Metrics.Advance} {Convert.ToHexString(glyph.BitmapData)}";
    }

    public static TheoryData<bool, bool> Faces() => new()
    {
        { false, false },
        { true, false },
        { false, true },
        { true, true },
    };

    [Theory]
    [MemberData(nameof(Faces))]
    public void Bold_IsSyntheticOnlyOnAFaceThatIsNotBold(bool boldFace, bool italicFace)
    {
        var font = Face(boldFace, italicFace);

        var bold = Render(font, bold: true);

        if (boldFace)
            bold.ShouldBe(Render(font), "a bold face was emboldened again");
        else
            bold.ShouldNotBe(Render(font), "no synthetic bold was applied");
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void Italic_IsSyntheticOnlyOnAFaceThatIsNotItalic(bool boldFace, bool italicFace)
    {
        var font = Face(boldFace, italicFace);

        var italic = Render(font, italic: true);

        if (italicFace)
            italic.ShouldBe(Render(font), "an italic face was slanted again");
        else
            italic.ShouldNotBe(Render(font), "no synthetic italic was applied");
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void ForcedSyntheticStyles_ApplyToAnyFace(bool boldFace, bool italicFace)
    {
        var font = Face(boldFace, italicFace);
        var plain = Render(font);

        Render(font, bold: true, forceBold: true).ShouldNotBe(plain, "forced synthetic bold was not applied");
        Render(font, italic: true, forceItalic: true).ShouldNotBe(plain, "forced synthetic italic was not applied");
    }
}
