using System.Text;
using KernSmith.Font;
using KernSmith.Output;
using KernSmith.Output.Model;
using KernSmith.Rasterizer;
using KernSmith.Tests.Font;
using KernSmith.Tests.Rasterizer.StbStructure;
using Shouldly;

namespace KernSmith.Tests;

/// <summary>
/// <see cref="BmFont.ResolveFont"/>: family and style to font bytes, in the order
/// <see cref="BmFont.GenerateFromSystem(string, FontGeneratorOptions?)"/> resolves them, so a
/// caller of a byte-taking API (incremental sessions) gets the same face and the same glyphs.
/// The font registry and <see cref="FaceCache"/> are process-wide, so these run serially with
/// the other tests that touch them, under family names no other test uses.
/// </summary>
[Collection("RasterizerFactory")]
public sealed class ResolveFontTests : IDisposable
{
    private const string Family = "ResolveFontTestFamily";

    // The fixture's family name with the same length, so it can be swapped in place: no other
    // test and no installed font has it, which keeps GDI's name lookup and the system provider
    // from finding anything but the font under test.
    private const string FixtureFamily = "Noto Sans";
    private const string UniqueFamily = "Resolvfnt";

    private static readonly byte[] Regular = SfntEditor.Fixture("Roboto-Regular.ttf");

    public ResolveFontTests() => FaceCache.Enabled = false;

    public void Dispose()
    {
        FaceCache.Enabled = false;
        BmFont.ClearRegisteredFonts();
    }

    /// <summary>Replaces a name-table string in place with one of the same length.</summary>
    private static byte[] Rename(byte[] font, string from, string to)
    {
        to.Length.ShouldBe(from.Length);
        var (fromBytes, toBytes) = (Encoding.BigEndianUnicode.GetBytes(from), Encoding.BigEndianUnicode.GetBytes(to));
        int at;
        while ((at = font.AsSpan().IndexOf(fromBytes)) >= 0)
            toBytes.CopyTo(font, at);
        return font;
    }

    /// <summary>The Noto Sans fixture under <see cref="UniqueFamily"/>.</summary>
    private static byte[] UniqueFont()
    {
        var font = Rename(SfntEditor.Fixture("NotoSans-Regular-Latin.ttf"), FixtureFamily, UniqueFamily);
        BmFont.ReadFontInfo(font).FamilyName.ShouldBe(UniqueFamily);
        return font;
    }

    /// <summary>
    /// <see cref="UniqueFont"/> flagged as a real bold or italic face (OS/2 weight class and
    /// fsSelection, name table subfamily), so no backend may style it again.
    /// </summary>
    private static byte[] StyledFont(bool bold = false, bool italic = false)
    {
        const int weightClass = 4, fsSelection = 62;
        var editor = new SfntEditor(UniqueFont())
            .SetU16("OS/2", weightClass, bold ? 700 : 400)
            .SetU16("OS/2", fsSelection, (bold ? 0x20 : 0) | (italic ? 0x01 : 0));
        if (italic)
            Rename(editor.Bytes, "Regular", "Italic "); // IsItalic is read from the subfamily name

        var info = BmFont.ReadFontInfo(editor.Bytes);
        (info.IsBold, info.IsItalic).ShouldBe((bold, italic));
        return editor.Bytes;
    }

    // ---------------------------------------------------------------
    // Resolution
    // ---------------------------------------------------------------

    [Fact]
    public void ResolveFont_RegisteredFamily_ReturnsItsBytesAndFaceIndex()
    {
        BmFont.RegisterFont(Family, Regular, faceIndex: 3);

        var result = BmFont.ResolveFont(Family.ToUpperInvariant()).ShouldNotBeNull();

        result.Data.ShouldBeSameAs(Regular);
        result.FaceIndex.ShouldBe(3);
    }

    [Theory]
    // Every style registered: each request gets its own face.
    [InlineData("regular,Bold,Italic,Bold Italic", false, false, "regular")]
    [InlineData("regular,Bold,Italic,Bold Italic", true, false, "Bold")]
    [InlineData("regular,Bold,Italic,Bold Italic", false, true, "Italic")]
    [InlineData("regular,Bold,Italic,Bold Italic", true, true, "Bold Italic")]
    // A missing style falls back to the regular face, for synthetic styling. Bold + italic goes
    // there before it tries a lone Bold or Italic.
    [InlineData("regular", true, false, "regular")]
    [InlineData("regular", true, true, "regular")]
    [InlineData("regular,Italic", true, false, "regular")]
    [InlineData("regular,Bold,Italic", true, true, "regular")]
    // Without a regular face, bold + italic takes Bold, then Italic.
    [InlineData("Bold,Italic", true, true, "Bold")]
    [InlineData("Italic", true, true, "Italic")]
    public void ResolveFont_RegisteredStyles_FallBackInGenerateFromSystemOrder(
        string registered, bool bold, bool italic, string expected)
    {
        // Each style is a distinct font whose face name says which one it is.
        var faces = registered.Split(',').ToDictionary(style => style, NamedFont);
        foreach (var (style, data) in faces)
            BmFont.RegisterFont(Family, data, style == "regular" ? null : style);

        var result = BmFont.ResolveFont(Family, bold, italic).ShouldNotBeNull();

        result.Data.ShouldBeSameAs(faces[expected]);
        BmFont.GenerateFromSystem(Family, new FontGeneratorOptions
        {
            Size = 20,
            Bold = bold,
            Italic = italic,
            Characters = CharacterSet.FromChars("A"),
        }).Model.Info.Face.ShouldBe(BmFont.ReadFontInfo(faces[expected]).FamilyName);

        static byte[] NamedFont(string style) =>
            Rename(UniqueFont(), UniqueFamily, style.Replace(" ", "").PadRight(UniqueFamily.Length, '_')[..UniqueFamily.Length]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveFont_RegisteredFamily_WinsOverTheSystemFont(bool faceCache)
    {
        // A hinted file stands in for an installed font.
        var path = Path.Combine(Path.GetTempPath(), $"kernsmith-resolve-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, UniqueFont());
        try
        {
            FaceCache.Enabled = faceCache;
            BmFont.HintFontLocation(UniqueFamily, path);
            BmFont.ResolveFont(UniqueFamily).ShouldNotBeNull().Data.ShouldBe(File.ReadAllBytes(path), "system font");

            BmFont.RegisterFont(UniqueFamily, Regular);
            BmFont.ResolveFont(UniqueFamily).ShouldNotBeNull().Data.ShouldBeSameAs(Regular, "registered font");

            BmFont.UnregisterFont(UniqueFamily).ShouldBeTrue();
            BmFont.ResolveFont(UniqueFamily).ShouldNotBeNull().Data.ShouldBe(File.ReadAllBytes(path), "system font again");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ResolveFont_SystemFamilyWithoutTheStyle_FallsBackToItsRegularFace()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kernsmith-resolve-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, UniqueFont());
        try
        {
            BmFont.HintFontLocation(UniqueFamily, path);

            BmFont.ResolveFont(UniqueFamily, bold: true, italic: true)
                .ShouldNotBeNull().Data.ShouldBe(File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveFont_AfterUnregister_ReturnsNull(bool faceCache)
    {
        FaceCache.Enabled = faceCache;
        BmFont.RegisterFont(Family, Regular);
        BmFont.ResolveFont(Family).ShouldNotBeNull();

        BmFont.UnregisterFont(Family).ShouldBeTrue();

        BmFont.ResolveFont(Family).ShouldBeNull();
        Should.Throw<FontParsingException>(() => BmFont.GenerateFromSystem(Family, 20))
            .Message.ShouldBe($"System font '{Family}' not found");
    }

    [Fact]
    public void ResolveFont_UnknownFamily_ReturnsNull() =>
        BmFont.ResolveFont("ResolveFontUnknown_" + Guid.NewGuid().ToString("N")[..8], bold: true).ShouldBeNull();

    [Fact]
    public void ResolveFont_NullFamilyName_ThrowsArgumentNullException() =>
        Should.Throw<ArgumentNullException>(() => BmFont.ResolveFont(null!));

    [Theory]
    [InlineData(RasterizerBackend.FreeType)]
    [InlineData(RasterizerBackend.Gdi)]
    public void ResolveFont_WithFaceCache_GeneratesTheSameFontAfterwards(RasterizerBackend backend)
    {
        Assert.SkipUnless(RasterizerFactory.IsRegistered(backend), $"{backend} is not available in this build.");

        // ResolveFont and GenerateFromSystem share the cached resolution, including whether it
        // found a styled face (GDI would otherwise look the family up by name, and it is not installed).
        BmFont.RegisterFont(Family, Regular);
        BmFont.RegisterFont(Family, StyledFont(bold: true), "Bold");
        FontGeneratorOptions Bold() => new() { Size = 24, Backend = backend, Bold = true, Characters = CharacterSet.FromChars("Ag") };
        var expected = BmFont.GenerateFromSystem(Family, Bold());

        FaceCache.Enabled = true;
        BmFont.ResolveFont(Family, bold: true);
        var actual = BmFont.GenerateFromSystem(Family, Bold());

        actual.FntText.ShouldBe(expected.FntText);
        actual.Pages[0].PixelData.ShouldBe(expected.Pages[0].PixelData);
    }

    // ---------------------------------------------------------------
    // Resolved bytes in an incremental session draw what GenerateFromSystem draws
    // ---------------------------------------------------------------

    public enum Registered { RegularOnly, RegularAndBold, RegularAndItalic }

    public static TheoryData<RasterizerBackend, Registered, bool, bool, bool> SessionCases()
    {
        var data = new TheoryData<RasterizerBackend, Registered, bool, bool, bool>();
        foreach (var backend in new[] { RasterizerBackend.FreeType, RasterizerBackend.StbTrueType, RasterizerBackend.Gdi, RasterizerBackend.DirectWrite })
        {
            data.Add(backend, Registered.RegularAndBold, true, false, false);  // the real bold face
            data.Add(backend, Registered.RegularAndBold, true, false, true);   // synthetic bold forced over it
            data.Add(backend, Registered.RegularOnly, true, false, false);     // synthetic bold
            data.Add(backend, Registered.RegularAndItalic, false, true, false);
            data.Add(backend, Registered.RegularOnly, false, true, false);
            data.Add(backend, Registered.RegularAndItalic, true, true, true);  // forced bold over the real italic
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SessionCases))]
    public void ResolveFont_InAnIncrementalSession_MatchesGenerateFromSystem(
        RasterizerBackend backend, Registered registered, bool bold, bool italic, bool forceBold)
    {
        Assert.SkipUnless(RasterizerFactory.IsRegistered(backend), $"{backend} is not available in this build.");

        const string text = "AVgo@";
        BmFont.RegisterFont(Family, UniqueFont());
        if (registered == Registered.RegularAndBold)
            BmFont.RegisterFont(Family, StyledFont(bold: true), "Bold");
        if (registered == Registered.RegularAndItalic)
            BmFont.RegisterFont(Family, StyledFont(italic: true), "Italic");
        FontGeneratorOptions Options() => new()
        {
            Size = 32,
            Backend = backend,
            Bold = bold,
            Italic = italic,
            ForceSyntheticBold = forceBold,
            Characters = CharacterSet.FromChars(text),
        };

        var generated = BmFont.GenerateFromSystem(Family, Options());

        var options = Options();
        var font = BmFont.ResolveFont(
            Family,
            bold: options.Bold && !options.ForceSyntheticBold,
            italic: options.Italic && !options.ForceSyntheticItalic).ShouldNotBeNull();
        options.FaceIndex = font.FaceIndex;
        using var session = BmFont.BeginIncremental(font.Data, options);
        var added = session.AddGlyphs(text).Added;

        Glyphs(added).ShouldBe(Glyphs(generated));

        // The comparison means nothing unless the style was applied, and applied once: a real
        // face draws as it is, a synthetic style changes the face it is put on.
        var unstyled = Options();
        (unstyled.Bold, unstyled.Italic, unstyled.ForceSyntheticBold) = (false, false, false);
        var plain = Glyphs(BmFont.Generate(font.Data, unstyled));
        var isRealFaceAsIs = registered != Registered.RegularOnly && !forceBold;
        if (isRealFaceAsIs)
            Glyphs(added).ShouldBe(plain, "a real styled face was styled again");
        else if (!(backend == RasterizerBackend.FreeType && registered == Registered.RegularAndItalic))
            Glyphs(added).ShouldNotBe(plain, "no synthetic style was applied");
        // FreeTypeRasterizer tests FT_STYLE_FLAG_ITALIC (0x01) before synthetic bold, so it draws
        // none on an italic face, in GenerateFromSystem as in the session.
    }

    [Fact]
    public void ResolveFont_CollectionFace_IsTheOneASessionDraws()
    {
        var collection = Woff2TestSupport.BuildTtc(Regular, UniqueFont());
        BmFont.RegisterFont(Family, collection, faceIndex: 1);
        FontGeneratorOptions Options() => new() { Size = 32, Characters = CharacterSet.FromChars("AVgo") };
        var generated = BmFont.GenerateFromSystem(Family, Options());

        var font = BmFont.ResolveFont(Family).ShouldNotBeNull();
        var options = Options();
        options.FaceIndex = font.FaceIndex;
        using var session = BmFont.BeginIncremental(font.Data, options);
        var added = session.AddGlyphs("AVgo").Added;

        Glyphs(added).ShouldBe(Glyphs(generated));
        session.CurrentModel.Info.Face.ShouldBe(UniqueFamily);
        generated.Model.Info.Face.ShouldBe(UniqueFamily);
    }

    // ---------------------------------------------------------------
    // A registered face is drawn from its bytes, never looked up by name
    // ---------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenerateFromSystem_RegisteredRegularFace_LoadsItsBytesNotTheFamilyName(bool faceCache)
    {
        // The family is not installed: a backend that loads system fonts by name would get an OS
        // substitute (GDI) or fail (DirectWrite). The second call reads the cached resolution.
        BmFont.RegisterFont(UniqueFamily, UniqueFont());
        FaceCache.Enabled = faceCache;

        for (var call = 0; call < 2; call++)
        {
            var spy = new LoadSpyRasterizer();
            BmFont.GenerateFromSystem(UniqueFamily, new FontGeneratorOptions { Size = 20, Rasterizer = spy, Characters = CharacterSet.FromChars("A") });
            spy.Loads.ShouldBe(["bytes"], $"call {call + 1}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenerateFromSystem_SystemRegularFace_StillLoadsByFamilyName(bool faceCache)
    {
        // A hinted file stands in for an installed font: the system provider found it.
        var path = Path.Combine(Path.GetTempPath(), $"kernsmith-resolve-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, UniqueFont());
        try
        {
            BmFont.HintFontLocation(UniqueFamily, path);
            FaceCache.Enabled = faceCache;

            for (var call = 0; call < 2; call++)
            {
                var spy = new LoadSpyRasterizer();
                BmFont.GenerateFromSystem(UniqueFamily, new FontGeneratorOptions { Size = 20, Rasterizer = spy, Characters = CharacterSet.FromChars("A") });
                spy.Loads.ShouldBe([$"system:{UniqueFamily}"], $"call {call + 1}");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RasterizerBackend.Gdi, false)]
    [InlineData(RasterizerBackend.Gdi, true)]
    [InlineData(RasterizerBackend.DirectWrite, false)]
    [InlineData(RasterizerBackend.DirectWrite, true)]
    public void GenerateFromSystem_RegisteredRegularFace_DrawsWhatGenerateFromItsBytesDraws(RasterizerBackend backend, bool faceCache)
    {
        Assert.SkipUnless(RasterizerFactory.IsRegistered(backend), $"{backend} is not available in this build.");

        var font = UniqueFont();
        BmFont.RegisterFont(UniqueFamily, font);
        FontGeneratorOptions Options() => new() { Size = 32, Backend = backend, Characters = CharacterSet.FromChars("AVgo@") };
        var expected = BmFont.Generate(font, Options());

        FaceCache.Enabled = faceCache;
        var first = BmFont.GenerateFromSystem(UniqueFamily, Options());
        var second = BmFont.GenerateFromSystem(UniqueFamily, Options());

        Glyphs(first).ShouldBe(Glyphs(expected));
        Glyphs(second).ShouldBe(Glyphs(expected));
    }

    // ---------------------------------------------------------------
    // QueryAtlasSizeFromSystem resolves as GenerateFromSystem does
    // ---------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)] // forced synthetic bold: the regular face
    public void QueryAtlasSizeFromSystem_RegisteredFamily_EstimatesTheFaceGenerateFromSystemDraws(bool bold, bool forceBold)
    {
        var regular = UniqueFont();
        var boldFace = StyledFont(bold: true);
        BmFont.RegisterFont(UniqueFamily, regular);
        BmFont.RegisterFont(UniqueFamily, boldFace, "Bold");
        FontGeneratorOptions Options() => new() { Size = 32, Bold = bold, ForceSyntheticBold = forceBold, Characters = CharacterSet.Ascii };

        var query = BmFont.QueryAtlasSizeFromSystem(UniqueFamily, Options());

        var face = bold && !forceBold ? boldFace : regular;
        Size(query).ShouldBe(Size(BmFont.QueryAtlasSize(face, Options())));

        // The glyph area it packed is the area GenerateFromSystem's glyphs take.
        var options = Options();
        var generated = BmFont.GenerateFromSystem(UniqueFamily, options);
        double queriedArea = (double)query.EstimatedEfficiency * query.Width * query.Height;
        double actualArea = generated.Model.Characters
            .Where(c => c.Width > 0 && c.Height > 0)
            .Sum(c => (double)(c.Width + options.Padding.Left + options.Padding.Right + options.Spacing.Horizontal)
                      * (c.Height + options.Padding.Up + options.Padding.Down + options.Spacing.Vertical));
        (queriedArea / actualArea).ShouldBeInRange(0.99, 1.01);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueryAtlasSizeFromSystem_CollectionFace_LeavesTheCallersFaceIndex(bool registered)
    {
        var collection = Woff2TestSupport.BuildTtc(Regular, UniqueFont());
        var path = Path.Combine(Path.GetTempPath(), $"kernsmith-resolve-{Guid.NewGuid():N}.ttc");
        File.WriteAllBytes(path, collection);
        try
        {
            if (registered)
                BmFont.RegisterFont(UniqueFamily, collection, faceIndex: 1);
            else
                BmFont.HintFontLocation(UniqueFamily, path, faceIndex: 1);
            var options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii, FaceIndex = 0 };

            var query = BmFont.QueryAtlasSizeFromSystem(UniqueFamily, options);

            options.FaceIndex.ShouldBe(0);
            var faceOne = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii, FaceIndex = 1 };
            Size(query).ShouldBe(Size(BmFont.QueryAtlasSize(collection, faceOne)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---------------------------------------------------------------
    // GenerateBatch resolves system-font jobs as GenerateFromSystem does
    // ---------------------------------------------------------------

    [Theory]
    [InlineData(BatchAtlasMode.Separate)]
    [InlineData(BatchAtlasMode.Combined)]
    public void GenerateBatch_RegisteredFamilyJob_DrawsWhatGenerateFromSystemDraws(BatchAtlasMode mode)
    {
        BmFont.RegisterFont(UniqueFamily, UniqueFont());
        FontGeneratorOptions Options() => new() { Size = 32, Characters = CharacterSet.FromChars("AVgo@") };
        var expected = BmFont.GenerateFromSystem(UniqueFamily, Options());

        var batch = BmFont.GenerateBatch(
            [new BatchJob { SystemFont = UniqueFamily, Options = Options() }],
            new BatchOptions { AtlasMode = mode });

        batch.Results[0].Error.ShouldBeNull();
        if (mode == BatchAtlasMode.Separate)
        {
            var actual = batch.Results[0].Result.ShouldNotBeNull();
            actual.FntText.ShouldBe(expected.FntText);
            actual.Pages[0].PixelData.ShouldBe(expected.Pages[0].PixelData);
        }
    }

    [Fact]
    public void FontCache_LoadSystemFont_TakesTheRegisteredFontFirst()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kernsmith-resolve-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, UniqueFont());
        try
        {
            BmFont.HintFontLocation(UniqueFamily, path); // the "installed" font it must not take
            BmFont.RegisterFont(UniqueFamily, Regular);
            var cache = new FontCache();

            cache.LoadSystemFont(UniqueFamily);

            cache.Get(UniqueFamily).ShouldBeSameAs(Regular);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static (int Width, int Height, int PageCount, int GlyphCount, float Efficiency) Size(AtlasSizeInfo info) =>
        (info.Width, info.Height, info.PageCount, info.GlyphCount, info.EstimatedEfficiency);

    /// <summary>Claims system-font support, records how the face was loaded, and draws 8x8 blocks.</summary>
    private sealed class LoadSpyRasterizer : IRasterizer
    {
        public List<string> Loads { get; } = [];

        public IRasterizerCapabilities Capabilities { get; } = new Caps();

        public void LoadFont(ReadOnlyMemory<byte> fontData, int faceIndex = 0) => Loads.Add("bytes");

        public void LoadSystemFont(string familyName) => Loads.Add($"system:{familyName}");

        public RasterizedGlyph? RasterizeGlyph(int codepoint, RasterOptions options) => new()
        {
            Codepoint = codepoint,
            GlyphIndex = codepoint,
            BitmapData = Enumerable.Repeat((byte)255, 8 * 8).ToArray(),
            Width = 8,
            Height = 8,
            Pitch = 8,
            Metrics = new KernSmith.Font.Models.GlyphMetrics(0, 8, 10, 8, 8),
            Format = PixelFormat.Grayscale8,
        };

        public IReadOnlyList<RasterizedGlyph> RasterizeAll(IEnumerable<int> codepoints, RasterOptions options) =>
            codepoints.Select(c => RasterizeGlyph(c, options)!).ToList();

        public void Dispose()
        {
        }

        private sealed class Caps : IRasterizerCapabilities
        {
            public bool SupportsColorFonts => false;
            public bool SupportsVariableFonts => false;
            public bool SupportsSdf => false;
            public bool SupportsOutlineStroke => false;
            public bool SupportsSystemFonts => true;
            public IReadOnlyList<AntiAliasMode> SupportedAntiAliasModes { get; } = [AntiAliasMode.Grayscale];
        }
    }

    private static string[] Glyphs(IEnumerable<AddedGlyph> added) =>
        [.. added.OrderBy(g => g.Codepoint).Select(g => Describe(g.Char, g.RawPixels, g.Pitch, 0, 0, g.RawFormat))];

    private static string[] Glyphs(BmFontResult result) =>
        [.. result.Model.Characters.OrderBy(c => c.Id).Select(c =>
        {
            var page = result.Pages[c.Page];
            var bytesPerPixel = page.Format == PixelFormat.Rgba32 ? 4 : 1;
            return Describe(c, page.PixelData, page.Width * bytesPerPixel, c.X, c.Y, page.Format);
        })];

    /// <summary>A glyph's metrics and pixels, wherever it is placed (no padding, so the cell is the bitmap).</summary>
    private static string Describe(CharEntry c, byte[] pixels, int pitch, int x, int y, PixelFormat format)
    {
        var bytesPerPixel = format == PixelFormat.Rgba32 ? 4 : 1;
        var rows = Enumerable.Range(0, c.Height).Select(row =>
            Convert.ToHexString(pixels, (y + row) * pitch + x * bytesPerPixel, c.Width * bytesPerPixel));
        return $"{(char)c.Id} {c.Width}x{c.Height} ({c.XOffset},{c.YOffset}) +{c.XAdvance} {format} {string.Join('|', rows)}";
    }
}
