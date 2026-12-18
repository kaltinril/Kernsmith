# BmFont -- Entry Point

Namespace: `KernSmith`

`BmFont` is a `static` class. It is the single entry point for generating, querying, and
loading bitmap fonts.

## Generating a font

| Method | Description |
|--------|-------------|
| `Generate(byte[] fontData, FontGeneratorOptions? options = null)` | Generate from raw TTF/OTF/WOFF/WOFF2 bytes. |
| `Generate(byte[] fontData, FontGeneratorOptions? options, string faceCacheKey)` | Generate from bytes, letting [`FaceCache`](#facecache) reuse the parsed face under your key. |
| `Generate(byte[] fontData, int size)` | Convenience overload using default options at the given size. |
| `Generate(string fontPath, FontGeneratorOptions? options = null)` | Generate from a font file on disk. |
| `Generate(string fontPath, int size)` | Convenience overload using default options at the given size. |
| `GenerateFromSystem(string fontFamily, FontGeneratorOptions? options = null)` | Generate from a system-installed font, looked up by family name (e.g. `"Arial"`). |
| `GenerateFromSystem(string fontFamily, int size)` | Convenience overload using default options. |

All `Generate*` methods return a [`BmFontResult`](result.md).

### FaceCache

An opt-in cache that reuses the resolved font, parsed face and loaded rasterizer across generations
from the same face. Output is identical on or off.

| Member | Description |
|--------|-------------|
| `FaceCache.Enabled` | `false` by default. Fonts must not change while it is on. |
| `FaceCache.Contains(key)` | True when the cache holds the font for a `Generate(byte[], options, faceCacheKey)` key; pass `null` bytes then to skip reading the file (null with nothing cached throws `InvalidOperationException`). |
| `FaceCache.Clear()` | Drops everything cached. `RegisterFont`, `UnregisterFont`, `ClearRegisteredFonts` and `HintFontLocation` drop the affected family. |

It covers `Generate(path)`, `GenerateFromSystem` (and `ResolveFont`, which shares its font lookup) and the keyed `Generate(byte[], options, faceCacheKey)`,
where the same key must always mean the same bytes (a hit does not read the array; only `Clear()` or
disabling the cache drops a keyed entry). `Generate(byte[])` without a key, variation axes, color
palettes, a custom rasterizer or reader, and incremental sessions are never cached. Each cached face
costs about the size of its font file.

> WOFF and WOFF2 input is auto-detected and decompressed to TTF/OTF before parsing; a WOFF2
> font collection decodes to a TTC (select a face with `FaceIndex`).

```csharp
// From a file
var result = BmFont.Generate("font.ttf", new FontGeneratorOptions { Size = 48 });

// From bytes (e.g. an embedded resource or downloaded font)
byte[] bytes = File.ReadAllBytes("font.otf");
var result2 = BmFont.Generate(bytes, 32);

// From an installed system font
var result3 = BmFont.GenerateFromSystem("Segoe UI", 24);
```

## Incremental glyph addition

Start a `BmFontIncrementalSession` to add glyphs to an atlas at runtime without moving anything
already placed — see [Incremental Glyph Addition](../core/incremental-glyph-addition.md) for
the session API, the blit contract, and overflow policies.

| Method | Description |
|--------|-------------|
| `BeginIncremental(byte[] fontData, FontGeneratorOptions? options = null, AdditionOverflowPolicy overflowPolicy = Grow)` | Start an empty session; the first `AddGlyphs` sizes the atlas exactly as `Generate` would. |
| `ResumeIncremental(byte[] fontData, FontGeneratorOptions options, BmFontModel existing, AdditionOverflowPolicy overflowPolicy = Grow)` | Resume from an existing model (e.g. a loaded `.fnt`); occupancy, characters, and kerning are recovered from it. Options must match the ones the model was generated with. |
| `ResumeIncremental(byte[] fontData, FontGeneratorOptions options, BmFontModel existing, IReadOnlyDictionary<string, BmFontModel> existingVariants, AdditionOverflowPolicy overflowPolicy = Grow)` | Resume a font with `Variants` (e.g. a drop shadow) from its main and variant models, such as `BmFontResult.Model` and `BmFontResult.VariantModels`. The keys must be exactly the variant names in `options.Variants`, and every variant model must have the main model's page geometry. |
| `BeginIncremental(byte[] fontData, FontGeneratorOptions? options, IncrementalAtlas atlas)` | Start a session packing into an `IncrementalAtlas` shared with other fonts. The atlas (`new IncrementalAtlas(int maxWidth, int maxHeight, AdditionOverflowPolicy overflowPolicy = Grow)`) holds the size cap and policy; the font's own `MaxTextureWidth`/`MaxTextureHeight` are ignored. `IncrementalAtlas.ForRegion(textureWidth, textureHeight, x, y, width, height, overflowPolicy = Throw)` packs into a rectangle of a caller-owned texture instead (full-texture positions and `scaleW`/`scaleH`; `Grow` and `GrowThenNewPage` rejected). The four-argument `BeginIncremental` also takes an optional `atlas`. |

## Generating from a config file

| Method | Description |
|--------|-------------|
| `FromConfig(string bmfcPath)` | Generate from a `.bmfc` or `.hiero` config file (format auto-detected by inspecting content; extension is only a fallback). |
| `FromConfig(BmfcConfig config)` | Generate from an already-parsed config. `BmfcConfig` is the shared model for both formats. |

```csharp
var result = BmFont.FromConfig("MyFont.bmfc");
```

## Loading existing BMFont output

| Method | Description |
|--------|-------------|
| `Load(string fntPath)` | Load an existing `.fnt` (text/XML/binary auto-detected) and its `.png` atlas pages from the same directory. |
| `LoadModel(byte[] fntData)` | Parse a `.fnt` descriptor from bytes. Does not load atlas images. |
| `LoadModel(string fntContent)` | Parse a text-format `.fnt` from a string. Does not load atlas images. |

`Load` returns a [`BmFontResult`](result.md); the `LoadModel` overloads return a
[`BmFontModel`](model.md).

## Reading font metadata

| Method | Description |
|--------|-------------|
| `ReadFontInfo(byte[] fontData, int faceIndex = 0)` | Read family name, metrics, available codepoints, and kerning without generating a font, including per-glyph design-unit advance widths (`FontInfo.DesignMetrics`). |
| `ReadFontInfo(string fontPath, int faceIndex = 0)` | Same, from a file on disk. |

Returns a `KernSmith.Font.Models.FontInfo`.

A variable font is read at its **default instance**: `FontInfo.KerningPairs` (font units) and the design metrics are the default instance's, and `ReadFontInfo` has no parameter to select another one. To get the kerning of an instance, generate with [`VariationAxes`](options.md) on a backend that supports variable fonts (FreeType, Native) and read `Model.KerningPairs` from the result (pixels at the generated size). For example, Dancing Script kerns "To" by -86 units at its default `wght` 400 and by -110 at `wght` 700; `ReadFontInfo` reports -86 either way.

## Querying atlas size

These estimate the atlas dimensions and page count from each glyph's metrics, without building an atlas. That is not always render-free: FreeType renders each outline glyph to measure it for `AntiAlias = None`, `Lcd` and `ColorFont`, and Native and StbTrueType do for `None`, so those queries cost about as much as rasterizing the character set.

| Method | Description |
|--------|-------------|
| `QueryAtlasSize(byte[] fontData, FontGeneratorOptions? options = null)` | Estimate from raw bytes. |
| `QueryAtlasSize(string fontPath, FontGeneratorOptions? options = null)` | Estimate from a file. |
| `QueryAtlasSizeFromSystem(string fontFamily, FontGeneratorOptions? options = null)` | Estimate from a family name, resolved as `GenerateFromSystem` resolves it (registered fonts first, the styled face `Bold`/`Italic` select). |

Each returns an `AtlasSizeInfo` (`Width`, `Height`, `PageCount`, `GlyphCount`,
`EstimatedEfficiency`).

## Fluent builder

| Method | Description |
|--------|-------------|
| `Builder()` | Returns a new [`BmFontBuilder`](builder.md) for chained configuration. |

## Batch generation

| Method | Description |
|--------|-------------|
| `GenerateBatch(IReadOnlyList<BatchJob> jobs, BatchOptions? options = null)` | Generate multiple fonts, optionally in parallel with font caching. Returns a `BatchResult` with per-job outcomes and timing. |

`BatchOptions.AtlasMode = BatchAtlasMode.Combined` packs every job into one shared atlas, returned in `BatchResult.SharedPages` and capped by `CombinedMaxTextureWidth`/`CombinedMaxTextureHeight` (default 4096). All jobs must use the same `TextureFormat`; channel packing is not supported. The default, `Separate`, gives each font its own atlas.

A job's `SystemFont` is resolved by `FontCache.LoadSystemFont` to the family's regular face, registered fonts first, then system fonts.

## Font registration

On platforms without system font access (e.g. Blazor WASM, containers), register raw font
data so `GenerateFromSystem`, `QueryAtlasSizeFromSystem` and `GenerateBatch` jobs that set
`SystemFont` can resolve it by family name. Registered fonts take priority
over system fonts, and are always drawn from their bytes: GDI and DirectWrite load a regular face
by family name through the operating system only when it came from the installed fonts.

| Method | Description |
|--------|-------------|
| `RegisterFont(string familyName, byte[] fontData, string? style = null, int faceIndex = 0)` | Register raw font bytes under a family name (and optional style such as `"Bold"`). |
| `UnregisterFont(string familyName, string? style = null)` | Remove a previously registered font. Returns `true` if one was removed. |
| `ClearRegisteredFonts()` | Remove all registered fonts. |
| `ResolveFont(string familyName, bool bold = false, bool italic = false)` | The `FontLoadResult` (bytes and face index) `GenerateFromSystem` would use for that family and style, registered fonts first, or `null` when neither the registry nor the system has it. For byte-taking APIs such as `BeginIncremental`; see [Starting from a family name](../core/incremental-glyph-addition.md#starting-from-a-family-name). |

```csharp
BmFont.RegisterFont("MyFont", fontBytes);
BmFont.RegisterFont("MyFont", boldBytes, style: "Bold");

var result = BmFont.GenerateFromSystem("MyFont", new FontGeneratorOptions
{
    Size = 32,
    Bold = true
});
```

## Font location hints

If you already know where a system font lives on disk, `HintFontLocation` is a lighter-weight
alternative to `RegisterFont` — it skips OS-specific resolution (Windows registry, filename
heuristics, full directory scan) for that family without loading the font's bytes into memory
up front. The hint is validated the same way as any other cached/seeded entry (the file must
exist and its parsed family name must match) before it's trusted, so a wrong hint just falls
through to normal resolution.

| Method | Description |
|--------|-------------|
| `HintFontLocation(string familyName, string path, int faceIndex = 0)` | Pre-populate the system font resolver's cache with a known file path for a family name. |

```csharp
BmFont.HintFontLocation("Arial", @"C:\Windows\Fonts\arial.ttf");

var result = BmFont.GenerateFromSystem("Arial", new FontGeneratorOptions { Size = 32 });
```

If a family name resolves through the expensive full directory scan (the last-resort tier),
`DefaultSystemFontProvider` logs a `Trace.TraceInformation` message naming that family — a
good signal to add a hint (or call `RegisterFont`) for it. See
[System Font Resolution](../core/system-font-resolution.md) for the full fallback chain, the
built-in seed table, and what each diagnostic message means.
