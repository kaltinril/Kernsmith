# KernSmith

KernSmith is a cross-platform .NET library that generates BMFont-compatible bitmap fonts from TTF, OTF, WOFF, and WOFF2 files. It combines a pluggable rasterizer backend (FreeType, GDI, DirectWrite, or StbTrueType -- installed separately, plus the experimental in-repo [Native](rasterizers/native.md) backend) for glyph rasterization with custom TTF table parsers for GPOS kerning, packs glyphs into texture atlases, and outputs BMFont `.fnt` + `.png` pairs ready for game engines and rendering frameworks.

## Key Capabilities

- **Multiple font formats** -- TTF, OTF, WOFF, and WOFF2 input
- **BMFont output** -- text, XML, and binary `.fnt` formats with PNG, TGA, or DDS atlas pages
- **Layered effects** -- outline, gradient, and drop shadow compositing
- **Advanced rendering** -- SDF, super sampling, color fonts (COLR/CPAL, CBDT/sbix), variable fonts, channel packing
- **Atlas packing** -- MaxRects and Skyline algorithms with autofit and power-of-two support
- **In-memory pipeline** -- the entire pipeline runs without touching disk unless you explicitly write output
- **Incremental generation** -- add glyphs to an atlas at runtime without moving placed ones, for one font or several sharing an atlas (see [Incremental Glyph Addition](core/incremental-glyph-addition.md))
- **Batch generation** -- parallel multi-font generation with font caching and pipeline metrics, or one combined atlas for every font
- **Config formats** -- read and write BMFont `.bmfc` and libGDX Hiero `.hiero` configuration files

## Documentation Sections

| Section | Description |
|---------|-------------|
| [Core Library](core/index.md) | Namespaces, pipeline flow, and key classes in the KernSmith library |
| [API Reference Guide](api-reference/index.md) | Curated guide to the public API: `BmFont`, the fluent builder, `FontGeneratorOptions`, `BmFontResult`, `BmFontModel`, and exceptions |
| [CLI Reference](cli/index.md) | Command-line tool for generating bitmap fonts |
| [UI Guide](ui/index.md) | Visual interface for font configuration and preview |
| [Rasterizer Backends](rasterizers/index.md) | Four backends ship as separate packages: FreeType (cross-platform default), GDI and DirectWrite (Windows), StbTrueType (cross-platform managed). A fifth, Native (KernSmith's own pure-C# rasterizer), is experimental and not published to NuGet yet |
| [API Reference](../api/KernSmith.html) | Auto-generated API documentation |

## Quick Start

Install the [NuGet package](https://www.nuget.org/packages/KernSmith):

```
dotnet add package KernSmith
```

Generate a bitmap font:

```csharp
using KernSmith;

var result = BmFont.Generate("path/to/font.ttf", new FontGeneratorOptions
{
    Size = 32,
    Characters = CharacterSet.Ascii
});

result.ToFile("output/myfont");
```

Or use the fluent builder:

```csharp
var result = BmFont.Builder()
    .WithFont("path/to/font.ttf")
    .WithSize(32)
    .WithCharacters(CharacterSet.Ascii)
    .WithKerning()
    .Build();
```

## Community

Questions, feedback, or showing off what you built? Join the [#kernsmith channel](https://discord.gg/nmgG28qHNP) on the FlatRedBall Discord server.
