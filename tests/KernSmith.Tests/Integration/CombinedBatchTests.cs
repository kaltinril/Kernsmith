using KernSmith.Output;
using KernSmith.Atlas;
using KernSmith.Rasterizer;
using Shouldly;

namespace KernSmith.Tests.Integration;

[Collection("RasterizerFactory")]
public class CombinedBatchTests
{
    private static byte[] LoadTestFont() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Roboto-Regular.ttf"));

    // ---------------------------------------------------------------
    // 1. Combined mode shares pages
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_CombinedMode_SharesPages()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var result = BmFont.GenerateBatch(jobs, options);

        // Assert
        result.SharedPages.ShouldNotBeNull("combined mode should produce shared pages");
        result.SharedPages!.Count.ShouldBeGreaterThan(0);
        result.Results.Count.ShouldBe(2);
        result.Results[0].Success.ShouldBeTrue();
        result.Results[1].Success.ShouldBeTrue();

        // Both font results should reference the shared pages (same page file names in model)
        var pages0 = result.Results[0].Result!.Model.Pages;
        var pages1 = result.Results[1].Result!.Model.Pages;
        pages0.Select(p => p.File).ShouldBe(pages1.Select(p => p.File),
            "both fonts should reference the same shared page file names");
    }

    // ---------------------------------------------------------------
    // 2. Separate mode preserves behavior
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_SeparateMode_PreservesBehavior()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Separate };

        // Act
        var result = BmFont.GenerateBatch(jobs, options);

        // Assert
        result.SharedPages.ShouldBeNull("separate mode should not produce shared pages");
        result.Results.Count.ShouldBe(2);
        result.Results[0].Success.ShouldBeTrue();
        result.Results[1].Success.ShouldBeTrue();

        // Each result should have its own pages
        result.Results[0].Result!.Pages.Count.ShouldBeGreaterThan(0);
        result.Results[1].Result!.Pages.Count.ShouldBeGreaterThan(0);
    }

    // ---------------------------------------------------------------
    // 3. Different texture formats throws
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_DifferentTextureFormats_Throws()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, TextureFormat = TextureFormat.Png }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, TextureFormat = TextureFormat.Tga }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var act = () => BmFont.GenerateBatch(jobs, options);

        // Assert
        Should.Throw<ArgumentException>(act);
    }

    // ---------------------------------------------------------------
    // 4. Same font, different sizes — game-engine use case
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_SameFontDifferentSizes_CombinedMode_ValidCharacters()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var result = BmFont.GenerateBatch(jobs, options);

        // Assert — both results should have valid characters with positions within atlas bounds
        var sharedPage = result.SharedPages![0];
        foreach (var jobResult in result.Results)
        {
            jobResult.Success.ShouldBeTrue();
            var model = jobResult.Result!.Model;
            model.Characters.Count.ShouldBeGreaterThan(0);

            foreach (var ch in model.Characters)
            {
                ch.X.ShouldBeGreaterThanOrEqualTo(0, $"char {ch.Id} X should be >= 0");
                ch.Y.ShouldBeGreaterThanOrEqualTo(0, $"char {ch.Id} Y should be >= 0");
                (ch.X + ch.Width).ShouldBeLessThanOrEqualTo(sharedPage.Width,
                    $"char {ch.Id} should fit within atlas width");
                (ch.Y + ch.Height).ShouldBeLessThanOrEqualTo(sharedPage.Height,
                    $"char {ch.Id} should fit within atlas height");
            }
        }
    }

    // ---------------------------------------------------------------
    // 5. Channel packing with combined mode throws
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_ChannelPackingWithCombined_Throws()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, ChannelPacking = true }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32 }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var act = () => BmFont.GenerateBatch(jobs, options);

        // Assert
        Should.Throw<InvalidOperationException>(act);
    }

    // ---------------------------------------------------------------
    // 5b. A job rejected during rasterization fails alone
    // ---------------------------------------------------------------

    private static BatchJob ValidJob(byte[] fontData, int size) => new()
    {
        FontData = fontData,
        Options = new FontGeneratorOptions
        {
            Size = size,
            Characters = CharacterSet.FromChars("ABg"),
            Backend = RasterizerBackend.FreeType,
        },
    };

    private static BatchJob RejectedJob(byte[] fontData) => new()
    {
        FontData = fontData,
        Options = new FontGeneratorOptions
        {
            Size = 20,
            Characters = CharacterSet.FromChars("ABg"),
            Backend = RasterizerBackend.FreeType,
            AntiAlias = AntiAliasMode.Lcd,
            FillColorR = 255,
            FillColorG = 128,
            FillColorB = 0,
        },
    };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void GenerateBatch_CombinedMode_RejectedJobFailsAlone(int rejectedIndex)
    {
        var fontData = LoadTestFont();
        var jobs = new List<BatchJob> { ValidJob(fontData, 16), ValidJob(fontData, 32) };
        var alone = BmFont.GenerateBatch(jobs, new BatchOptions { AtlasMode = BatchAtlasMode.Combined });
        jobs.Insert(rejectedIndex, RejectedJob(fontData));

        var result = BmFont.GenerateBatch(jobs, new BatchOptions { AtlasMode = BatchAtlasMode.Combined });

        result.Failed.ShouldBe(1);
        result.Succeeded.ShouldBe(2);
        result.Results.Select(r => r.Index).ShouldBe([0, 1, 2]);

        var rejected = result.Results[rejectedIndex];
        rejected.Success.ShouldBeFalse();
        rejected.Result.ShouldBeNull();
        rejected.Error.ShouldBeOfType<InvalidOperationException>().Message.ShouldContain("fill color");

        foreach (var valid in result.Results.Where(r => r.Index != rejectedIndex))
            valid.Result!.Model.Characters.Count.ShouldBe(3);

        // The rejected job leaves no trace in the shared atlas.
        result.SharedPages!.Count.ShouldBe(alone.SharedPages!.Count);
        result.SharedPages[0].PixelData.ShouldBe(alone.SharedPages[0].PixelData);
    }

    [Fact]
    public void GenerateBatch_CombinedMode_EveryJobRejected_ReportsEachWithoutThrowing()
    {
        var fontData = LoadTestFont();

        var result = BmFont.GenerateBatch(
            [RejectedJob(fontData), RejectedJob(fontData)],
            new BatchOptions { AtlasMode = BatchAtlasMode.Combined });

        result.Failed.ShouldBe(2);
        result.SharedPages.ShouldNotBeNull().ShouldBeEmpty();
    }

    // ---------------------------------------------------------------
    // 6. Combined mode preserves glyph count vs separate mode
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_CombinedMode_PreservesGlyphCount()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };

        // Act — generate in both modes
        var combinedResult = BmFont.GenerateBatch(jobs,
            new BatchOptions { AtlasMode = BatchAtlasMode.Combined });
        var separateResult = BmFont.GenerateBatch(jobs,
            new BatchOptions { AtlasMode = BatchAtlasMode.Separate });

        // Assert — each font should have the same character count in both modes
        for (var i = 0; i < jobs.Length; i++)
        {
            var combinedCount = combinedResult.Results[i].Result!.Model.Characters.Count;
            var separateCount = separateResult.Results[i].Result!.Model.Characters.Count;
            combinedCount.ShouldBe(separateCount,
                $"job {i} should have the same glyph count in combined and separate modes");
        }
    }

    // ---------------------------------------------------------------
    // 7. Combined mode shared pages contain pixel data
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_CombinedMode_SharedPagesContainPixelData()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var result = BmFont.GenerateBatch(jobs, options);

        // Assert — shared pages should have non-zero pixel data (glyphs were actually rendered)
        result.SharedPages.ShouldNotBeNull();
        result.SharedPages![0].PixelData.ShouldContain(b => b != 0,
            "shared page pixel data should contain rendered glyph pixels, not all zeros");
    }

    // ---------------------------------------------------------------
    // 8. No character overlap between fonts in combined mode
    // ---------------------------------------------------------------

    [Fact]
    public void GenerateBatch_CombinedMode_NoCharacterOverlap()
    {
        // Arrange
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 16, Characters = CharacterSet.Ascii }
            },
            new BatchJob
            {
                FontData = fontData,
                Options = new FontGeneratorOptions { Size = 32, Characters = CharacterSet.Ascii }
            }
        };
        var options = new BatchOptions { AtlasMode = BatchAtlasMode.Combined };

        // Act
        var result = BmFont.GenerateBatch(jobs, options);

        // Assert — characters from different fonts should not occupy the exact same rectangle
        var chars0 = result.Results[0].Result!.Model.Characters;
        var chars1 = result.Results[1].Result!.Model.Characters;

        foreach (var c0 in chars0)
        {
            foreach (var c1 in chars1)
            {
                // Skip zero-size characters (e.g., space)
                if (c0.Width == 0 && c0.Height == 0) continue;
                if (c1.Width == 0 && c1.Height == 0) continue;

                var sameRect = c0.X == c1.X && c0.Y == c1.Y
                    && c0.Width == c1.Width && c0.Height == c1.Height;
                sameRect.ShouldBeFalse(
                    $"char {c0.Id} from font 0 and char {c1.Id} from font 1 should not share the exact same rectangle ({c0.X},{c0.Y} {c0.Width}x{c0.Height})");
            }
        }
    }

    [Fact]
    public void GenerateBatch_CombinedMode_DifferentPadding_EveryCharRectHoldsItsWholeGlyph()
    {
        // The shared atlas is blitted with the largest padding of any job, so each job's char
        // rects must describe that, or a job with less padding points its quads 4 px up-left
        // of its ink and crops the far edges.
        var fontData = LoadTestFont();
        FontGeneratorOptions Options(int padding) => new()
        {
            Size = 32,
            Characters = CharacterSet.FromChars("HOW"),
            Padding = new Padding(padding),
        };
        var batch = BmFont.GenerateBatch(new[]
        {
            new BatchJob { FontData = fontData, Options = Options(0) },
            new BatchJob { FontData = fontData, Options = Options(4) },
        }, new BatchOptions { AtlasMode = BatchAtlasMode.Combined });
        var alone = BmFont.Generate(fontData, Options(0));

        foreach (var id in new[] { 'H', 'O', 'W' })
        {
            InkInRect(batch.Results[0].Result!, id).ShouldBe(InkInRect(alone, id), $"char {id}");
        }
    }

    [Fact]
    public void GenerateBatch_CombinedMode_RespectsCombinedMaxTextureSize()
    {
        var fontData = LoadTestFont();
        var jobs = new[]
        {
            new BatchJob { FontData = fontData, Options = new FontGeneratorOptions { Size = 96, Characters = CharacterSet.Ascii } },
            new BatchJob { FontData = fontData, Options = new FontGeneratorOptions { Size = 128, Characters = CharacterSet.Ascii } },
        };

        var result = BmFont.GenerateBatch(jobs, new BatchOptions
        {
            AtlasMode = BatchAtlasMode.Combined,
            CombinedMaxTextureWidth = 512,
            CombinedMaxTextureHeight = 512,
        });

        result.Results.ShouldAllBe(r => r.Success);
        result.SharedPages!.Count.ShouldBeGreaterThan(1, "the glyphs need more than one 512x512 page");
        foreach (var page in result.SharedPages!)
        {
            page.Width.ShouldBeLessThanOrEqualTo(512);
            page.Height.ShouldBeLessThanOrEqualTo(512);
        }
    }

    private static long InkInRect(BmFontResult result, int id)
    {
        var ch = result.Model.Characters.Single(c => c.Id == id);
        var page = result.Pages[ch.Page];
        var bpp = page.Format == PixelFormat.Rgba32 ? 4 : 1;
        long sum = 0;
        for (var y = ch.Y; y < ch.Y + ch.Height; y++)
            for (var x = ch.X; x < ch.X + ch.Width; x++)
                sum += page.PixelData[(y * page.Width + x) * bpp + (bpp - 1)];
        return sum;
    }
}
