# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- `BmFont.ResolveFont(familyName, bold, italic)` returns the font bytes and face index for a family name in the same order as `GenerateFromSystem` (registered fonts, then system fonts), or null when neither has it, so a family name can be passed to `BeginIncremental`, `ResumeIncremental` or any other API that takes font bytes (issue #374). `GenerateFromSystem` resolves through the same code, so the two cannot disagree.
- `BmFontIncrementalSession.GetFntText()` returns the session's `.fnt` text, as `BmFontResult.FntText` does for a full generation (issue #375).

### Changed

- `KernSmith.Rasterizers.DirectWrite.TerraFX` depends on `TerraFX.Interop.Windows` 10.0.28000 (was 10.0.26100.6). Output is unchanged.

### Fixed

- `BmFont.GenerateFromSystem` draws a registered font's regular face from its registered bytes on GDI and DirectWrite. It passed the family name to the backend's system-font path instead, so a registered family that is not installed rendered as an OS substitute on GDI (with the registered face's name in the `.fnt`) and threw on DirectWrite. Installed fonts still load by name.
- `BmFont.QueryAtlasSizeFromSystem` resolves the family as `GenerateFromSystem` does. It ignored registered fonts, and with `Bold` or `Italic` set it measured the regular face instead of the bold or italic face `GenerateFromSystem` draws. It also overwrote the caller's `FontGeneratorOptions.FaceIndex`.
- `BmFont.GenerateBatch` jobs that set `SystemFont`, and `FontCache.LoadSystemFont`, find fonts registered with `BmFont.RegisterFont`, ahead of system fonts as `GenerateFromSystem` does. They asked the system font provider only, so a registered-only family failed with "System font not found".
- FreeType: synthetic bold is skipped only on a bold face and synthetic italic only on an italic one. The face's style flags were read with the bold and italic bits swapped, so bold was never drawn on an italic face (for example `ForceSyntheticBold` with `Italic` on a family with an italic face, or `Generate` with `Bold` on italic font bytes), italic was never drawn on a bold face, and a face flagged bold but not italic could be emboldened again. `ForceSyntheticBold` and `ForceSyntheticItalic` now apply the style whatever the face's flags, as on the other backends. Output changes on FreeType for those requests.
- Documentation: the root and NuGet READMEs and the package description cover `AdditionOverflowPolicy.GrowThenNewPage` and the combined batch atlas, and the NuGet README covers incremental addition; the desktop app README lists Recent Fonts, the Keyboard Shortcuts and About dialogs, View > Reset Layout, preview zoom and UI scaling; the API reference namespace table lists the incremental types. In `reference/`, REF-11 describes Native as a working WASM rasterizer and the FreeType plugin split as done, REF-09 covers Native's `ItalicAngle` and `OutlineMode.Vector`, REF-09 states that FreeType's `FT_Stroker` path is not wired up, and REF-12 states that DirectWrite's color and variable-font methods throw.

## [0.31.0] - 2026-12-02

### Added

- `AdditionOverflowPolicy.GrowThenNewPage` for incremental sessions and `IncrementalAtlas`: the page grows like `Grow` up to the size cap, then overflow goes to new pages at the cap size instead of throwing. Placed glyphs never move. `GlyphAdditionResult` reports both (`PageGrown`, `PageCount`). `IncrementalAtlas.ForRegion` rejects it, as it rejects `Grow`.

## [0.30.0] - 2026-12-02

### Added

- `IncrementalAtlas` lets several fonts (different faces, sizes or styles) share one atlas and each add glyphs at runtime: pass the same atlas to `BmFont.BeginIncremental` for each font. Placed glyphs of any font never move. The atlas holds the size cap and the `AdditionOverflowPolicy` (all three apply to the whole atlas); each font's own `MaxTextureWidth`/`MaxTextureHeight` is ignored.
- `IncrementalAtlas.ForRegion` packs incremental fonts into a rectangle of a texture the caller owns. Positions are in full-texture space and `scaleW`/`scaleH` report the full texture. Overflow defaults to `Throw`; `NewPage` spills onto full-size KernSmith-owned pages, and `Grow` is rejected.
- Incremental sessions support `FontGeneratorOptions.Variants` (e.g. the `ShadowSilhouette` drop shadow): each added character also adds its variant glyphs to the same pages. New `GlyphAdditionResult.VariantAdded`, `BmFontIncrementalSession.CurrentVariantModels` and `GetVariantFntText(string)`, and a `BmFont.ResumeIncremental` overload taking the existing variant models; the existing overload throws `ArgumentException` when `Variants` is set.

### Fixed

- `BmFont.GenerateBatch` in `Combined` mode now honors `BatchOptions.CombinedMaxTextureWidth`/`CombinedMaxTextureHeight`. It used a fixed 4096 limit, so shared pages could exceed the configured maximum instead of spilling onto extra pages.

## [0.29.0] - 2026-11-23

Code that catches `InvalidOperationException` for an oversized glyph must change (see Changed). FreeType color, LCD and no-anti-aliasing output changes, so regenerate those fonts and check them.

### Changed

- **Behaviour change:** a glyph larger than an atlas page now throws `AtlasPackingException` (part of the `BmFontException` hierarchy) from `MaxRectsPacker`/`SkylinePacker` instead of `InvalidOperationException`, with `GlyphWidth`, `GlyphHeight` and `MaxTextureSize` (the page dimension the glyph exceeds) set. `AtlasPackingException` does not derive from `InvalidOperationException`, so code that caught `InvalidOperationException` for this case must catch `AtlasPackingException` (or `BmFontException`) instead. The desktop UI now shows its "glyphs too large for max texture size" message for it. `kernsmith generate` and `kernsmith benchmark` still exit with code 4; the `generate` error line now names the rasterizer.

### Fixed

- **FreeType color glyphs are now straight alpha.** FreeType returns CBDT/sbix bitmaps and COLR layers premultiplied, but KernSmith treats RGBA glyphs as straight alpha, so anti-aliased color edges came out too dark and `GetPremultipliedRgbaPixelData()` premultiplied them a second time. FreeType color font output changes on those edge pixels, so regenerate your fonts and check them.
- Regression harness compares the `kernsmith` `.fnt` line. Only its `version`/`commit` tokens are ignored now, so a change to `sdfSpread`, outline or other extended metadata is reported instead of passing as identical.
- `KernSmith.Fonts.Web`: an italic request at a non-400 weight returned the 400 italic. `WebFontSource` asked for `family=Roboto:ital,700`, which Google Fonts and Bunny Fonts both read as two variants (italic 400 + regular 700); it now asks for `family=Roboto:700italic`. A `WebFontProvider.Custom` endpoint must accept that `{weight}italic` form.
- `kernsmith generate --dry-run` printed the output as `./<path>.fnt` built from the raw `-o` value, so a config's absolute `outputPath` showed as `./C:\...` and an output directory as `./dir/.fnt`. It now prints the full path of the `.fnt` the real run writes, without creating the output directory.
- FreeType: `AntiAlias = Lcd` glyphs are RGBA at their real pixel width (R, G, B = the three subpixel coverages, A = the largest), matching Native. The raw subpixel buffer was passed on as a grayscale bitmap three times as wide as the glyph, so LCD glyphs were stretched 3x in the atlas. FreeType LCD atlases change size and format (now 32-bit), so regenerate them.
- **Behaviour change:** `ChannelPacking` with LCD output now throws `InvalidOperationException` from `BmFont.Generate` and `QueryAtlasSize`. LCD glyphs are RGBA and the packer skipped them, so FreeType and Native wrote a blank atlas while the `.fnt` still listed every glyph. Backends that render LCD as grayscale (GDI, DirectWrite, StbTrueType), distance fields and bitmap-only faces produce no LCD pixels and keep packing.
- **Behaviour change:** `ChannelPacking` with a non-default fill color or an RGBA custom glyph now throws `InvalidOperationException` from `BmFont.Generate` and `QueryAtlasSize`. Both hand the packer an RGBA glyph, which it skipped, so a fill left the whole atlas blank and an RGBA custom glyph left its own cell blank. Grayscale custom glyphs still pack, and a custom `Channels` layout or `TargetRegion` never reaches the packer and is unaffected.
- **Behaviour change:** a non-default fill color over real LCD glyphs now throws `InvalidOperationException` from `BmFont.Generate`, `QueryAtlasSize` and an incremental session's `AddGlyphs`. LCD pixels hold subpixel coverage, so the fill was lost. Backends that render LCD as grayscale, distance fields, bitmap-only faces, color glyphs and custom glyphs keep working, and a fill under a gradient is still unused.
- FreeType: with `ColorFont` on, a font with OT-SVG glyphs no longer fails. FreeType cannot render SVG without hooks KernSmith does not install, so generation threw `FreeTypeException` for any such glyph (167 of Reem Kufi Ink's 667). These glyphs now render from their COLR layers, bitmap or plain outline, so an SVG-only glyph comes out uncolored, as it does on Native.
- Desktop UI: after a failed generation, Export wrote the previous successful font without warning. It now refuses and shows the reason, and the preview and atlas figures clear until a generation succeeds.
- **Behaviour change:** `kernsmith generate --dry-run` now generates in memory, so options a real run rejects fail with the same error and exit code 4 instead of reporting success. It still writes nothing, but takes as long as generating.
- `BmFont.GenerateBatch` in `Combined` mode: a job that fails during rasterization now fails alone, as in `Separate` mode, and the other jobs still share an atlas. It used to throw and lose the whole batch.
- `FontCache`: `Get`, `TryGet` and `Contains` now find a file under any spelling of the path given to `LoadFile`. A relative or forward-slash path was stored by its full path but looked up as typed, so `GenerateBatch` and `kernsmith batch` failed with "Font not cached".
- **Security:** a crafted font could spend seconds of CPU in GPOS kerning from a table under 1 MB. The work budget charged a `ClassDef` or `Coverage` by the glyphs it yielded, so 65,535 overlapping or inverted range records cost almost nothing per visit, and one lookup could be visited tens of thousands of times. Every record read is now charged, and a lookup listed more than once is read once. Kerning from real fonts is unchanged.
- `BmFont.Builder().FromConfig(...)` dropped `FillColor*`, `AdvanceAdjustX/Y`, `GradientOffset/Scale/Cyclic`, `ShadowBlurKernelSize/Passes`, `Variants`, `SizeConstraints` and `TargetRegion` when copying a config's options, so they were lost on that path (`BmFont.FromConfig` and the CLI were unaffected). They now apply, so builder output changes for configs that set them. A `.bmfc` or `.hiero` can set the fill, advance, gradient and shadow options; `Variants` comes only from `.bmfc` `variantShadow`; `SizeConstraints` and `TargetRegion` have no config-file key and reach this path only through a `BmfcConfig` built in code. **Behaviour change:** a config combining `variantShadow=1` with a custom channel layout (for example `alphaChnl=1`) now throws `NotSupportedException` from the builder, as `BmFont.FromConfig` and the CLI already did, instead of silently generating without the variant.
- FreeType: synthetic bold and italic now apply to `COLR` color glyphs. FreeType re-loads each color layer while rendering, which discarded the style, so a bold or italic color font came out as the regular one with a bold advance. Output changes for color fonts generated with bold or italic on FreeType.
- Native: a composite glyph with a scaled component no longer loses a partial edge column. Its box stopped at the `glyf` header, which is rounded to whole font units, so Roboto's en dash (left edge at 160.6 px at 2048 px) started at 161. The box now holds the transformed outline's ink.
- FreeType: with `AntiAlias = None`, a blank glyph such as the space has an empty box, as in every other mode and on Native. FreeType's mono renderer gave it a 1x1 bitmap, so it took an atlas cell and wrote `width=1 height=1` to the `.fnt`. Mono FreeType atlases can repack.
- FreeType: `COLR` color glyphs with `AntiAlias = None` have correct pixels. FreeType's blend read each 1-bit layer as 8-bit coverage, so these glyphs came out with corrupt alpha and colors. Layers are now blended as solid or empty pixels, and a blank color glyph such as the space has an empty box. Output changes for FreeType color fonts generated without anti-aliasing, so regenerate them.
- FreeType: `GetGlyphMetrics` (used by `BmFont.QueryAtlasSize`) now reports the box `RasterizeGlyph` produces. It read FreeType's slot metrics, which synthetic italic never updates and which are unsnapped without hinting, and it ignored the mono and color load flags, so italic, unhinted, mono, LCD and color requests were measured with the wrong bearings or size. `QueryAtlasSize` results can change for those modes; generated fonts do not.

## [0.28.0] - 2026-11-15

No public API changes. Outline and kerning output can change, so regenerate your fonts and check them.

### Changed

- **Outlines are measured from the glyph's anti-aliased edge** (issue #127). Rounded tops (`o`, `s`, `a`, `n`) now get an outline that follows the arc instead of a flat cap, and the thickness is the same wherever an edge falls on the pixel grid. An edge already on a pixel boundary now gets `Outline` solid pixels instead of `Outline - 1` plus a half-transparent one. This makes GDI outlines noticeably heavier at small sizes: about +10% to +26% at 12-24 px. FreeType stays within about +-3%, StbTrueType and DirectWrite come out a few percent lighter, and at 48-72 px everything is within about 1%. Cell sizes, offsets and `.fnt` values are unchanged.
- **`AntiAlias = None` outlines are unchanged** unless `SuperSampleLevel` is above 1, `HeightPercent` is not 100, or the glyphs are color glyphs. Those get tighter (up to a pixel).
- **CLI `list-rasterizers` output is corrected** (issue #321). FreeType's platform note is now `Windows, Linux x64, macOS, Android`, the capability list adds `MSDF`, `Width Scale` and `Italic Angle`, and each backend lists its anti-alias modes and hint levels.

### Fixed

- **A font with both GPOS pair kerning and a legacy `kern` table now uses GPOS only** (issue #312). Pairs that exist only in `kern` are lost. Example: Segoe UI at 24 px goes from 590 to 395 pairs. LiberationSans, Arial, Times New Roman, Verdana, Calibri and Consolas are unchanged.
- **Variable-font GPOS kerning follows the selected instance** (issue #291), on FreeType and Native. Before, every instance got the default instance's kerning.
- **UI Export As honours the Text/XML/Binary format** (issue #320). It always wrote a text `.fnt`.

## [0.27.0] - 2026-11-06

### Added

- **`FaceCache`** — an opt-in cache (`FaceCache.Enabled`, default off; `FaceCache.Clear()`) that reuses the resolved font, the parsed face and the loaded rasterizer across generations from the same face, for `Generate(path)`, `GenerateFromSystem` (including the bold/italic lookups) and `Generate(byte[], options, faceCacheKey)`. Output is byte-identical on or off. Fonts must not change while it is enabled; `RegisterFont`/`UnregisterFont`/`ClearRegisteredFonts`/`HintFontLocation` drop the affected family. Concurrent generations each lease their own rasterizer. Variation axes, color palettes, a custom rasterizer or reader, and incremental sessions bypass it.
- **`BmFont.Generate(byte[] fontData, FontGeneratorOptions? options, string faceCacheKey)`** — lets `FaceCache` cache a font generated from bytes. The caller guarantees the same key always means the same bytes; a hit does not read the array. A key is independent of family names: only `FaceCache.Clear()` or disabling the cache drops it. `fontData` may be `null` once `FaceCache.Contains(key)` is true (the cache remembers the bytes per key), so a caller can skip reading the font file: `BmFont.Generate(FaceCache.Contains(path) ? null : ReadFontFileBytes(path), options, path)`; null with nothing cached throws `InvalidOperationException`.
- **`FaceCache.Contains(string faceCacheKey)`** — true when the cache is enabled and holds the font for that key.

### Fixed

- **Incremental sessions now support a custom `Channels` layout** (issue #327). `BeginIncremental`/`ResumeIncremental` build the routed outline and shadow layers for added glyphs, size each cell as the union of glyph and layers, and compose into the layout, so an added glyph matches the same glyph from a full `Generate` (cell, offsets, pixels). The previous `NotSupportedException` is gone.

## [0.26.0] - 2026-11-01

### Added

- **`HintLevel`** — a public choice of how strongly glyph outlines are grid-fitted, independent of the anti-alias mode: `Default` (the backend's existing `EnableHinting` behaviour, so nothing changes unless you set it), `None`, `Light`, `Normal` and `Full` (the font's own hinting where it has it, else the auto-hinter — FreeType's default engine selection). `FontGeneratorOptions.HintLevel` and `RasterOptions.HintLevel`, `BmFontBuilder.WithHintLevel`, the `.bmfc` key `hintLevel=default|none|light|normal|full` (written only when set; `useHinting` keeps its meaning) and CLI `--hint-level <level>` (`generate` and `init`). Each backend lists the levels it implements in `IRasterizerCapabilities.SupportedHintLevels` (a default interface member, empty for existing third-party backends) and an unlisted level silently steps down to the nearest one it does list, as an unsupported anti-alias mode does. Today: FreeType `None`, `Light` and `Full` (`Normal` steps down to `Light`); DirectWrite `None` and `Light`; GDI `Full`; StbTrueType `None`; Native `None`, `Light` and `Normal` — on Native, `HintLevel.Light` is the existing vertical auto-hinter and now also applies to `Grayscale` and bilevel output, `Normal` is the new both-axis auto-hinter below (and, with its size taper, what Native's `Default` now means — see Changed), and `Full` steps down to `Normal` until Native has a font-native engine. `EnableHinting = false` combined with a level other than `None` is rejected with an `ArgumentException` (the CLI reports a usage error).
- **Native `HintLevel.Normal`** — Native's own both-axis auto-hinter (`.bmfc` `hintLevel=normal`, CLI `--hint-level normal`), for grayscale and mono, which makes small text on the experimental Native backend as crisp as the FreeType backend's: vertical stems land in whole pixel columns (a sub-pixel stem inside one column at its true coverage, so Roboto's 0.82 px stems at 12 px read as one ~83% column instead of two half columns), stem pitches and the font's standard stem width stay consistent across glyphs, the baseline-to-x-height band is stretched so the x-height lands on a whole row while caps, ascenders and descenders keep their own size, bowl and arch extrema are fitted as round edges wherever they fall on the curve (not only where the font put a node), slightly sloped serif tops still snap to their zone, a script face with no straight stems (Dancing Script) is fitted in y only, and every advance stays the font's — the fitted ink is placed inside it by side, left bearing at or just under the font's — so a line of hinted text is exactly as long as the unhinted one and tabular digits and fixed-pitch fonts keep their columns. In bilevel (`AntiAliasMode.None`) the fit runs before the 50% threshold with whole-pixel stems and counters kept at least one pixel wide, so 'h', 'm', 'o' and 'e' keep FreeType's 1-2-1 shapes. Full strength up to 16 ppem; the stem fitting and placement fade to nothing by 24 ppem and the vertical alignment by 40, above which output is exactly unhinted. Applies to TrueType and CFF outlines and variable instances (a color glyph's layers get the vertical fitter, so they stay registered); `Lcd` and distance fields stay unhinted. Against the FreeType backend on Roboto at a 12 px cell: mean SSIM 0.94 (unhinted 0.88, `Light` 0.88), mean pixel difference 5.2 (13.8), stems one column wide with zero width variance; the parity bar of phase 188 is not met yet.

- **`BakeHintingIntoKerning`** (`FontGeneratorOptions`/`RasterOptions`, `bool?`; `.bmfc` `bakeHintingIntoKerning=1|0`; CLI `--bake-kerning`/`--no-bake-kerning`) — a backend that places glyphs on the pixel grid can report, per pair, where two glyphs would touch, and core folds that into the `.fnt` kerning pairs (added to the font's own pair before the one rounding, a new pair where the font has none) through the new `IRasterizer.GetKerningAdjustments`. Unset, it is the backend's choice: Native bakes exactly when it hints at `Normal`, opening only pairs with no white between their inks (in grayscale only where two solid columns meet — "rn" into "m"), taking a pixel back from a pair of the same glyph that has white to spare, never between two digits, never for a fixed-pitch font, and emitting only non-zero pairs (Roboto at a 12 px cell: 392 pairs grayscale, 3044 bilevel over ASCII). A renderer that ignores BMFont kerning gets the touching pairs unhinted text has. Needs `Kerning`.
- **Legibility score and constant sweep in the hint-parity tool** (`tests/hint-parity`, not shipped): `--legibility` scores FreeType's and Native's output on a FreeType-independent legibility metric — topology against the font's own 8× ideal (the contrast-band term, plus a graded topology-error term and a broken-ring term for counters whole at the faint cut but open at the read cut), shape fidelity, ink concentration, confusable-pair separability, alignment, stem uniformity and spacing, each reported — and `--sweep` tunes the Native `Normal` hinter's constants against it with a hold-out. `parity.json` also carries the ten strip-level features of the pairwise judgement page, and `--weights <file>` replaces the term weights with a `{term: weight}` object or a `fit_bt.py` `weights.json` mapped onto the terms by sign. The constants are now one internal `HintTuning` record (defaults unchanged, output byte-identical).
- **`FractionalMetrics`** (`FontGeneratorOptions`/`RasterOptions`, `BmFontBuilder.WithFractionalMetrics`, `.bmfc` `fractionalMetrics=1`, CLI `--fractional-metrics`; off by default, so existing output is unchanged) — writes each glyph's unrounded advance and left side bearing, in output pixels at 1/64 px, to the extended metadata: text `kernsmithchar id=65 advance=5.4375 lsb=0.28125 ...` lines after the `kernsmith` line, XML `<char>` children of `<kernsmith>`, a `chars` array in binary block 6, read back by `BmFontReader` into `ExtendedMetadata.FractionalMetrics`. BMFont's integer `xadvance` drifts a line of small text by a pixel every few characters against the font's own spacing; a renderer that positions text fractionally can use `advance` instead. Where the backend hinted the glyph and can say — FreeType and Native — `advanceDelta` and `lsbDelta` give what hinting added, so `advance + advanceDelta` is the hinted advance `xadvance` was rounded from; GDI, DirectWrite and StbTrueType get the font's design metrics at the size with no deltas. Backends supply the values on the new `RasterizedGlyph.Fractional`.

### Changed

- **Native now hints small text by default.** A request that names no `HintLevel` is hinted at `Normal` on the experimental Native backend whenever `EnableHinting` is on (the default) — in every anti-alias mode, `Light` included, which no longer selects the vertical-only fitter by itself — at full strength up to 16 ppem and tapering off with size to exactly unhinted output from 40 ppem; `EnableHinting = false` or `HintLevel.None` still renders unhinted. With it the kerning bake above is on by default, so a generated `.fnt` from Native carries extra kerning pairs when `Kerning` is on. Native is not published, so no shipped output changes; its goldens and characterization hashes were regenerated.
- **Native's `Normal` hinter keeps small letters' apertures, hairlines and dots legible.** Bilevel: a closed aperture whose rim has a stroke end now drops that terminal pixel (the terminals of an `s` or the tail of an `e` landed a sub-pixel mouth from the spine or bar and bridged it, so `s` drew as an `8` and `e` as an `o` with a nub), and never a pixel whose loss would split the glyph — Roboto at 9-13 px cells now has FreeType's auto-hinter topology on `e a s c 8 B` (60-62 of 62 letters and digits match the font's own high-resolution topology, from 55-61); the x phase of a bilevel glyph accounts for the counter between two thin strokes, so the two strokes of `"` stay a column apart. Grayscale: a stroke under half a pixel (a serif face's horizontals) is fitted at a 0.6 px hairline weight below 12 ppem, fading out by 14, so rings and eyes read at the 50% threshold (Georgia at 10-14 px cells keeps 11-16 counters instead of 1-9; Source Serif 13-19 instead of 1-10); a sans's stems and bars, all half a pixel or more, are untouched (Roboto grayscale at 11-16 px cells is byte-identical). Both modes: a dot whose zone would land it on its stem moves a whole pixel out instead, so `i`/`j` keep a row of white under the dot at 9-10 px cells.
- **Native's `Normal` hinter keeps the font's advances** instead of rebuilding them from the fitted ink (which drifted lines by up to 21% in bilevel), and recognises a fixed-pitch font from its advances (95% of printable ASCII at one width) when `post.isFixedPitch` is unset, so monospaced fonts stay in columns in both anti-alias modes.
- **Native's `Normal` hinter reads what a font says about its own hinting.** A TrueType font with bytecode (`fpgm`, `prep` or glyph instructions) whose `head.flags` bit 3 asks for integer ppem — Arial, Verdana, Tahoma, Georgia and most hinted system fonts — is fitted and rendered at `round(ppem)`, as FreeType's interpreter and GDI render it, so the designer's per-ppem x-height and cap rows come out (Verdana and Tahoma now match FreeType's at every cell from 8 to 16 px, where a third of the sizes were a row off), with the x-height rounded to the nearest row instead of pushed up; its advances are the linear advance at the integer ppem, rounded once, in both anti-alias modes (what FreeType's grayscale reports: Georgia, Tahoma and Verdana 94–95 of 95 printable ASCII glyphs at 10–14 px cells, Arial 82–95), the space included, so word gaps follow. The font's `hdmx` device-metrics table is parsed but deliberately not used for advances: it records the advances that go with the bytecode's own outlines, which Native does not draw, so with Native's ink (a pixel narrower than FreeType's bilevel Georgia on `h n c r w` at a 12 px cell) those advances set a line visibly loose in both modes. Any font's `gasp` table is honoured: at the sizes it says not to grid-fit (8 ppem and under for the Microsoft fonts) `Normal` leaves the outline unfitted, and bilevel output there is the threshold renderer's, not the stroke renderer's. The glyph sits in the same cell core sized at the fractional ppem, so it can be up to ±4% off the cell's nominal size, as it is on FreeType. Fonts without bytecode (Roboto) or without bit 3 (ttfautohinted Noto Sans), CFF fonts, `Light`, `None`, hinting off, `Lcd` and distance fields are byte-identical to before; Roboto Flex (a `prep` table and bit 3) changes.
- **Native's `Normal` hinter rounds the space up at text sizes, and bakes kerning where a font's `gasp` table withholds the fit.** Up to 16 ppem a blank glyph's advance — the space, the no-break space — rounds up instead of to nearest, in both anti-alias modes, and in bilevel a blank at least as wide as the space is never under two columns: the letters around a space sit in whole columns with one column of white between them, so a space rounded down (Roboto at a 12 px cell: 2.26 px → 2) made a word gap of a single column and "lazy dogs" read as "lazydogs"; it is now 3, and Roboto's bilevel pangram line goes from 185 to 193 px against FreeType's 204 (the pairwise judgments of 2026-11-01 preferred the wider gaps). `FractionalMetrics` reports the added pixel as the space's `advanceDelta`, so `advance + advanceDelta` still closes to `xadvance`. Unhinted, `Light`, sizes past 16 ppem and fixed-pitch fonts keep the font's rounding. The kerning bake now also runs over glyphs whose fit the `gasp` table withheld (Verdana at 8 ppem and under): they are set in whole columns all the same, and twelve lowercase pairs of a pangram touched there with no pair opened. Every `.fnt` Native writes at text sizes with hinting on changes its space advance; the goldens and determinism manifest were regenerated.

- **Native output is now guaranteed byte-identical on every host** — CLI, desktop, MonoGame/KNI, Blazor WebAssembly (interpreted and AOT), NativeAOT, x64 and arm64, .NET 8 and 10 — and CI proves it. The rasterizer's few transcendental calls (`Math.Pow` for the sRGB transfer tables, `Sin`/`Cos`/`Tan` for `COLR` paint transforms and non-default italic angles, `Atan2` for sweep gradients, `Acos` for round joins) went through the host C library, whose last bit differs between Windows, glibc, Apple and the browser; they now use Native's own `DeterministicMath`, built from IEEE-exact operations only (existing output is unchanged: every golden stayed byte-identical). A source scan test keeps libm, parallel loops and unproven SIMD out of Native and `KernSmith.Imaging`. New `tests/KernSmith.Rasterizers.Native.Tests/Determinism/manifest.json` pins the SHA-256 of the `.fnt` and raw atlas pixels for 242 configurations; the Native tests assert it on Windows, Linux, macOS (Apple Silicon) and Linux arm64, the Blazor sample now shows the same hash on its page (`?backend=native&font=fonts/Roboto-Regular.ttf` ships Roboto for it) and CI compares it from headless Chromium, and a NativeAOT build of the new `tests/KernSmith.DeterminismProbe` compares it from a native binary. Promised are the pixels and metrics, not the `.png` file bytes (deflate follows the runtime's zlib).

### Fixed

- **`BmFontBuilder.FromConfig` dropped `BakeHintingIntoKerning` and `Gamma`.** The builder copies a parsed config's options field by field and skipped both, so a `.bmfc` with `bakeHintingIntoKerning=0` or a non-default `gamma=` loaded through the builder rendered with the defaults (the CLI maps them itself and was unaffected).
- **Native's `Normal` hinter no longer moves a serif glyph's serifs away from their stem.** The fitter merges same-side edges that line up (an 'S' terminal with the bowl above it, the arms of an 'E'); a merged edge's length was the span between its parts, so the two 0.3 px serif tips on one side of a Source Serif 'n' or 'x' counted as a 3.5 px straight edge and were snapped to the pixel grid by themselves, up to half a pixel away from the stem they belong to — 'x' lost a third of a pixel and a column, 'k', 'r' and 'l' grew 0.4-0.56 px, 'n' and 'h' 0.79 px, with the slack landing as a blank column after some letters and an overhang into the next after others ("fons tiv"). A merged edge is now as long as the ink of its parts, so tips too short to hold a place follow their stem, while the ends of an '='s bars still snap together. Source Serif at a 12 px cell: 'x', 'k', 'r', 'l' keep the font's width, 'n'/'h' grow only by their stem pitch (0.35 px), touching pairs in the pangram 20 → 17 (27 → 22 at 10 px); Roboto at 12 and 16 px cells is byte-identical.
- **Native bilevel output no longer draws a zero-area contour** (a collinear or out-and-back path) as a hairline under the `Normal` stroke renderer.
- **Super-sampled text is no longer cramped.** With `SuperSampleLevel` above 1 (`.bmfc` `aa=2..4`, CLI `--super-sample`), core divided each glyph's high-resolution advance and bearings by the level with integer division, so any advance whose remainder was at least half the level came out a pixel short — a quarter of Roboto's ASCII glyphs at 12px x4 on every backend ('#' 5.6 px became 5, ',' 1.8 px became 1) — and every bearing was pulled toward the pen. Advances and bearings now round to the nearest pixel (halves away from zero). BMFont truncates them, so this is a deliberate departure from BMFont parity in favour of legibility; super-sampled `.fnt` `xadvance`/`xoffset`/`yoffset` values change, bitmaps do not.
- **FreeType `AntiAliasMode.Light` was byte-identical to `Grayscale`.** Light hinting is a FreeType *load* target, but the backend only switched the *render* mode, so `Light` rendered the normally hinted outline. `Light` (and the new `HintLevel.Light`, which FreeType now advertises alongside `None` and `Full`; `Normal` steps down to `Light`) loads `FT_LOAD_TARGET_LIGHT`: vertical-only auto-hinting with the unhinted advances. An explicit `HintLevel.Full` keeps FreeType's default engine whatever the anti-alias mode, and `EnableHinting = false` still disables hinting entirely. FreeType output for `antiAlias=light` with hinting on changes; `None`, `Grayscale` and `Lcd` are unchanged.
- **StbTrueType `AntiAliasMode.None` glyph boxes are cropped to the ink**, as FreeType's and Native's mono boxes are. stb_truetype's box is the outline's extent rounded outward, so after thresholding most small glyphs carried an empty edge row or column (73 of 94 Roboto glyphs at 12px; boxes 30% larger in area than Native's), wasting atlas space and shifting `.fnt` offsets by a pixel against the other backends. `GetGlyphMetrics` reports the cropped box (it renders the glyph to measure it in `None` mode, as Native does). Grayscale output is unchanged.
- **StbTrueType with anti-aliasing off (`AntiAliasMode.None`, `.bmfc` `useSmoothing=0`, CLI `--aa none`) no longer erases thin strokes.** Thresholding stb_truetype's coverage at 50% dropped any stem under half a pixel wide or split evenly over two pixels, so small text lost whole strokes (Roboto at 12px rendered "The quick brown fox jumps" as "I ne quick brown fox umos"). The backend now applies dropout control, the rule the Native backend uses: along each row and column of pixel centres, a stretch of the glyph's interior that lit no pixel lights the pixel at its midpoint. It is computed in KernSmith's wrapper from the glyph's outline, so stb_truetype itself is unchanged. Glyphs that lost no stroke render exactly as before (inside the ink-cropped box above), and grayscale output is unaffected.

## [0.25.0] - 2026-10-31

### Added

- **The experimental Native rasterizer is now close to feature-complete**, still entirely KernSmith's own managed C# and still unpublished (use a source build or the CLI's `--rasterizer native`):
  - **OpenType fonts with PostScript outlines** (`.otf`): CFF, CID-keyed CFF and CFF2. A malformed CFF table fails `LoadFont` with a `FontFormatException` instead of the old blanket rejection of every CFF font.
  - **Variable fonts** at the requested instance (`VariationAxes`, `.bmfc` `variationAxes`, CLI `--axis`): `fvar`/`avar` normalization, `gvar` outline deltas (composites and inferred deltas included) for TrueType, charstring `blend`/`vsindex` for CFF2, `HVAR` advances (phantom points for a TrueType font without `HVAR`) and `MVAR` line metrics. `SupportsVariableFonts` is true.
  - **Color fonts** with `ColorFont`: `COLR` version 1 paint graphs (solid fills, linear/radial/sweep gradients with pad/repeat/reflect, glyph clips, reused color glyphs, every transform, all 28 composite modes, clip boxes, and variable paints at the selected instance) and `COLR` version 0 layers, filled from the font's `CPAL` palettes into straight-alpha RGBA glyphs; `ColorPaletteIndex` selects the palette. Version 1 gradients and composites are computed in linear light, as the `COLR` spec requires; cyclic or invalid paints are skipped, and graphs too deep or large fall back to plain coverage. Glyphs with no color definition render as grayscale. `SupportsColorFonts` is true.
  - **Color bitmap glyphs** with `ColorFont`: `CBDT`/`CBLC` (index formats 1-5, PNG image formats 17-19) and `sbix` (`'png '` graphics, `'dupe'` records, origin offsets), so bitmap-only fonts such as Noto Color Emoji now load. Each glyph uses the smallest strike at or above the requested size (else the largest), scaled to that size — area averaging down, bilinear up — where the FreeType backend returns the strike's own size; at the strike size the two match. `COLR` wins over a bitmap, a bitmap over the outline; without `ColorFont` a bitmap-only font renders grayscale ink coverage. PNGs are decoded by the new **`KernSmith.Imaging`** project — our own pure managed, hardened PNG decoder (every color type and bit depth, Adam7, CRC and size checks, decompression-bomb limits; tested against the full PngSuite), not yet published.
  - **Synthetic bold and italic** as outline transforms matched to the FreeType backend: the same emboldening strength (`max(0.5px, ppem/24)`, advance grown to match) and the same 12° slant, sized from the styled outline so nothing is clipped. They apply to variable instances, color layers and glyph clips, and distance fields. Native reports `SupportsSyntheticBold` / `SupportsSyntheticItalic`, so core skips a caller's `BoldPostProcessor` / `ItalicPostProcessor` for it as for the other backends.
  - **Signed distance fields** (`Sdf`) computed from the outline, matching FreeType's SDF output (encoding, padding, bearings) and honoring `SdfSpread` and `SdfScale`. Overlapping contours leave no interior seam (FreeType's SDF has one). `SupportsSdf` is true, and the package tags advertise `sdf` again.
  - **LCD subpixel output** for `AntiAliasMode.Lcd`: RGBA glyphs with one subpixel per colour channel and alpha set to the strongest subpixel, so an LCD atlas is an RGBA page. By default (RGB order, one-pixel box filter) it matches the FreeType backend's LCD output per channel; `LcdSubpixelOrder` and `LcdFilter` (below) select BGR or vertical panels and other filters. Distance fields take precedence over LCD, and color glyphs ignore it, as on FreeType.
  - **Light auto-hinting**: an `AntiAlias = Light` request with `EnableHinting` on (`.bmfc` `antiAlias=light` + `useHinting=1`) is grid-fitted vertically — baseline, x-height, cap-height, ascender and descender blue zones measured from the font's own reference glyphs, horizontal strokes rounded to whole pixels, everything in between interpolated. Advances and horizontal positions are unchanged; TrueType and CFF outlines and color layers are hinted, LCD and distance fields never are. Fonts without Latin reference glyphs or `OS/2` heights render unhinted. Native now lists `None`, `Grayscale`, `Light` and `Lcd` in `SupportedAntiAliasModes`; default (`Grayscale`) output is unchanged.
- **Vector outlines, synthetic width and italic angle** (opt-in; default output of every backend is unchanged): `OutlineMode.Vector` (`.bmfc` `outlineMode=vector`, CLI `--outline-mode vector`, `BmFontBuilder.WithOutlineMode`) has the backend draw the outline layer from the glyph's vector outline through the new `IRasterizer.RasterizeOutlineLayer` (default `null`) — same width, color, corner shape, cells and offsets as the bitmap effect, composited the same way with shadow, gradient, channel routing, supersampling and height stretch, but with a crisp exact-area ring edge and solid narrow counters. `WidthPercent` (`widthPercent`, `--width-percent`) condenses or expands outlines, advances and kerning; `ItalicAngle` (`italicAngle`, `--italic-angle`, default 12°) sets the synthetic italic slant. The Native backend supports all three (`SupportsOutlineStroke`, and the new `SupportsWidthScale` / `SupportsItalicAngle`); other backends keep the bitmap outline and throw `NotSupportedException` for a non-default width or angle. `OutlineMode.Vector` with SDF is rejected; with `ColorFont`, a face with `COLR` or `CBDT`/`sbix` color glyphs keeps the bitmap outline for every glyph, and color bitmap glyphs ignore width and angle as they do bold and italic. FreeType's `SupportsOutlineStroke` is now `false` (it never stroked outlines; output unchanged).
- **Multi-channel signed distance fields**: `SdfMode` (`None`, `Sdf`, `Msdf`, `Mtsdf`) on `FontGeneratorOptions` and `RasterOptions` (with `EffectiveSdfMode`), `BmFontBuilder.WithSdfMode`, the `.bmfc` key `sdfMode=msdf|mtsdf` and CLI `--sdf-mode <none|sdf|msdf|mtsdf>`. MSDF writes RGBA atlases with `alphaChnl=4` and `sdfMode=` in the `.fnt` `kernsmith` line (MTSDF keeps the single-channel distance in alpha) and cannot be combined with effects, a fill color, channel packing or configuration, atlas variants or `ColorFont`; single-channel SDF with `ColorFont` keeps color glyphs in color, as on FreeType. `IRasterizerCapabilities.SupportsMsdf` (default false) gates it; only the Native backend supports it, with edge coloring, per-channel pseudo-distances and artifact correction checked against the true distance field. The existing `bool Sdf` keeps working unchanged.
- **LCD filter and subpixel order**: `LcdFilter` (`Default`, `Light`, `Smooth`, `None`) and `LcdSubpixelOrder` (`Rgb`, `Bgr`, `VRgb`, `VBgr`) on `FontGeneratorOptions` and `RasterOptions`, `BmFontBuilder.WithLcdFilter` / `WithLcdSubpixelOrder`, `.bmfc` keys `lcdFilter=` / `lcdOrder=` and CLI `--lcd-filter` / `--lcd-order`. The Native backend honors them: `Default` is `Light`, the one-pixel box it already used (existing LCD output is unchanged), `Smooth` the five-tap [1,2,3,2,1]/9 kernel, `None` unfiltered; `Bgr` swaps red and blue, and the vertical orders resolve rows in thirds for rotated panels. Other backends ignore them.
- **WOFF2 input.** Core decodes `.woff2` (including WOFF2 font collections, which become a TTC) before any backend sees the bytes, so every backend renders a WOFF2 exactly like the TTF it was made from. Brotli is decoded by KernSmith's own pure managed RFC 7932 decoder rather than `System.IO.Compression.BrotliDecoder`, so WOFF2 also works on browser-wasm, where the BCL decoder has no native library. Malformed, truncated or corrupt WOFF2 input throws `FontParsingException`. The desktop UI's Browse dialogs and drag-and-drop, and the Blazor WASM sample's file picker, accept `.woff2` files.
- **Trying the Native rasterizer from a source checkout** ([TESTING-NATIVE.md](TESTING-NATIVE.md)): the desktop UI lists **Native** in its Rasterizer dropdown (its tooltip marks it experimental), and its anti-alias checkbox and SDF checkbox become an **Anti-Alias** mode combo (None/Grayscale/Light/LCD) and a **Distance Field** combo (None/SDF/MSDF/MTSDF), each listing only what the selected backend supports, plus a color **Palette** index. The rasterizer, anti-alias mode, distance-field mode, palette and variation axes now reach generation and survive project save/load (they were dropped or collapsed before), changing the rasterizer regenerates, the Sample tab decodes SDF/MSDF/MTSDF pages into glyph shapes, and `--ui-rasterizer <backend>` renders the app's own Gum text through `KernSmithFontCreator` on that backend. The MonoGame minimal sample takes `--rasterizer native`.
- The desktop UI exposes the newer options ([TESTING-NATIVE.md](TESTING-NATIVE.md)): **LCD Filter** / **LCD Order** (enabled in LCD mode), **Width %** and **Italic Angle** (Effects > Font Style), outline **Mode** Effect/Vector (Effects > Outline) and **SDF Scale** (Effects > Advanced). Width, angle and Vector are enabled only on a backend that supports them (Native), and Vector only without a distance field; on other backends generation and project save use the defaults instead of throwing. All of them survive project save/load (SDF scale was reset to 1 on save before), and a `.hiero` save lists the ones Hiero cannot store.
- The CLI docs list the process exit codes.
- The Blazor WASM sample offers the Native backend alongside StbTrueType, and `?backend=native&font=<url>` generates on load without a click (for headless checks).
- Contributors: golden masters pin the Native rasterizer's exact output for every committed fixture font across sizes, anti-alias modes, distance fields, styles, variation instances and color, plus `BmFont.Generate` `.fnt` and atlas output (`KERNSMITH_UPDATE_GOLDENS=1` regenerates them locally, refused in CI); `NativeSimilarityMatrixTests` scores Native against FreeType and stb_truetype; a seeded fuzz harness (`NativeFuzzTests`) damages every fixture. BenchmarkDotNet gains `NativeComparison*` (Native vs StbTrueType vs FreeType, plus GDI and DirectWrite in the `net10.0-windows` build), `NativeFeature*` (each Native feature path next to the same work on FreeType and StbTrueType) and `Woff2DecodeBenchmarks`, every benchmark finds its fixture fonts from any working directory, and `benchmarks/KernSmith.ColdStart` measures a fresh process's first and steady-state `Generate` calls under JIT, ReadyToRun and NativeAOT. The `tests/bmfont-compare` harness gains configs for SDF scale 1, MSDF, CFF and CFF2 `.otf`, variable instances, COLR and CBDT color, LCD (BGR, vertical with the smooth filter, super sampled), hinting pairs, WOFF2, vector outlines, condensed width and italic angle.

### Changed

- **The StbTrueType backend is documented as for trusted fonts only.** stb_truetype does no bounds checking of font data, so a malformed font can crash the process instead of throwing; the README, the package README and the package description now say so and recommend the Native or FreeType backend for untrusted fonts. The README's "hardened font parsing" note now names core's parser and the Native backend specifically.
- **The StbTrueType backend now checks a font's structure against the OpenType spec before using it, and rejects non-conforming fonts with `FontParsingException`.** When a font loads, the backend checks the file header and table directory and every table it reads (`head`, `hhea`, `maxp`, `hmtx`, `cmap`, and `loca`/`glyf` or `CFF `); the first time a glyph is measured or rendered, it checks that glyph's outline data (its `glyf` record and components, or its charstring and subroutines), with limits on composite nesting, charstring work and outline points. A glyph bitmap over 16384 px per side fails with `RasterizationException` before it is allocated. A `cmap` entry naming a glyph the font does not have is treated as unmapped, and a font with no Unicode (or Windows symbol) `cmap` now fails with `FontParsingException` instead of a plain `Exception`. Fonts that conform render exactly as before, except that a one-point off-curve contour (some Windows fonts draw their space glyphs this way) no longer makes stb_truetype read past its own buffer, which could give those glyphs a stray box in bold or italic. This is defense in depth, not a guarantee: StbTrueType is still for trusted fonts only.
- KernSmith core now resolves the requested anti-alias mode against the backend's `SupportedAntiAliasModes` before rendering: an unadvertised `Light` or `Lcd` is handed to the backend as `Grayscale` (silently), `None` always passes, and the caller's options are untouched. No built-in backend's output changes — GDI, DirectWrite and StbTrueType already rendered those modes as grayscale, and FreeType supports all four. A custom `IRasterizer` now only receives modes it advertises.
- LCD output is no longer super sampled: with `SuperSampleLevel > 1`, a backend rendering `Lcd` (Native, and the FreeType backend) is given the final size (and `SuperSample = 1`) instead of having its subpixel pattern box-filtered away. Backends that render `Lcd` as grayscale still supersample.
- `KernSmith.Fonts.Web` downloads the `.woff2` source of an `@font-face` rule when the CDN offers one (smaller), falling back to `.woff`; a source's format is read from its `format()` hint, else its file extension. The disk cache names files `.woff2` or `.woff` to match (older `.woff` cache files are still read).
- Native rasterizer performance: a new, independently derived coverage fill (one pooled per-row delta buffer resolved by a prefix sum, no edge copies, sorting or active-edge list) makes grayscale rasterization roughly 15-25% faster; `GetGlyphMetrics` (which `BmFont.QueryAtlasSize` uses) measures simple TrueType glyphs from their declared box without building their outlines, about 3x faster and allocation-free; per-glyph allocations drop about 70%. Grayscale output differs from before by at most one level on under 0.3% of pixels (float rounding of the same exact-area coverage).
- Native rasterizer feature paths are faster with byte-identical output: `None` (dropout control), color bitmap (`CBDT`/`sbix`) scaling and PNG decoding, light hinting, `COLR` v0 metrics, LCD filtering, SDF and MSDF fields, `COLR` v1 compositing, and CFF2 and synthetic-bold metrics. Per glyph, SDF is about 1.9x faster, MSDF 1.55x, `COLR` v1 2.1x, `COLR` v0 metrics 1.5x, color bitmaps and `None` 1.4x and LCD 1.2x. Per-glyph allocation drops about 80% for color bitmap glyphs, CFF2 metrics and bold metrics, and about a quarter for plain grayscale glyphs.
- Core pipeline performance, every backend, output byte-identical: MaxRects packing tests only the new free rectangles after each placement (6-21x fewer containment checks), and an `AutofitTexture` run whose size estimate fits reuses its verification pack instead of packing twice; GPOS pair kerning indexes coverage once and filters to the requested glyphs per glyph rather than per pair; the kerning merge, `name`/`hmtx`/`cmap` parsing and font-info bookkeeping allocate less; the outline effect reads its anti-aliased ring from a table, the compositor copies opaque pixels and tabulates blends onto empty ones, the super-sample downscale sweeps rows once, and the shadow blur computes four outputs per SIMD instruction where the hardware allows (same per-output arithmetic, scalar on browser-wasm). With the Native passes above, `BmFont.Generate` is 1.2-3.9x faster end to end on every backend (Roboto 32px: Native ASCII 1.22 → 0.37 ms and ASCII + Latin-1 3.95 → 1.02 ms; FreeType ASCII 1.65 → 0.74 ms; StbTrueType 1.38 → 0.60 ms; DirectWrite 2.61 → 1.97 ms; GDI 4.31 → 3.60 ms) and allocates 180-270 KB less per call; a fresh process's first call drops too (Native: 128 → 109 ms under JIT, 11.6 → 3.7 ms under NativeAOT).
- **PNG atlas encoding is 3-4x faster and the files 16-42% smaller**, with identical pixels. Pages are now written by KernSmith's own encoder over the runtime's zlib (`System.IO.Compression`) instead of StbImageWriteSharp, which the core package no longer depends on: Roboto 32px ASCII's 256x256 page encodes in 0.50 ms instead of 1.85 ms and Latin-1's in 0.80 ms instead of 3.0 ms, which was most of a `ToFile`/`GetPngData` call. The PNG bytes now come from the runtime's zlib, so the same pixels can encode to different bytes on .NET 8 and .NET 10.
- WOFF2's managed Brotli decoder is about 1.5x faster, bringing it to about 1.5x the BCL native decoder's time. Output is identical.
- `regression_check.py` (the `tests/bmfont-compare` harness) never compares against stale files, reports configs present on only one side as `NEW`/`REMOVED`, and fails when a (config, backend) pair that produced output on the base fails on the branch.
- Build and test tooling bumped: `Microsoft.SourceLink.GitHub` 10.0.403 (the Blazor WASM sample's own override included), `Microsoft.NET.Test.Sdk` 18.11.0, ASP.NET Core WebAssembly 10.0.14 for the Blazor WASM sample, `System.Drawing.Common` 10.0.14 for the bmfont-compare tools, and `actions/setup-java` v6 in CI. The library, rasterizer backends and CLI are unchanged.

### Fixed

- **`BmFontResult.ToFile` always wrote PNG pages**, whatever `TextureFormat` (or `AtlasEncoder`) the font was generated with, while the `.fnt` named `.tga`/`.dds` files — so `TextureFormat = Tga|Dds`, and the CLI's `--texture-format tga|dds` / `.bmfc` `textureFormat=tga|dds`, produced a `.fnt` pointing at files that did not exist. Pages are now encoded with the generation's encoder and named by its extension.
- **The space (and any other blank glyph) kept its super-sampled advance**: with `SuperSampleLevel` 2 or 4 its `xadvance` came out 2× or 4× too wide (Roboto 32: 12 or 24 instead of 6), on every backend. Blank glyphs are now scaled back down like inked ones.
- **Kerning and the table-derived `lineHeight`/`base` ignored `Dpi`.** Glyphs render at `Size × Dpi / 72` on every backend, but kerning amounts (all backends) and the OS/2 line metrics used for FreeType and DirectWrite were computed at 72 DPI, so at `Dpi = 144` kerning was half what it should be and FreeType glyphs overflowed a too-short line. Both now scale with `Dpi`; output at the default 72 is unchanged.
- **A shadow routed to its own channel (`ChannelContent.Shadow`) was also baked into the glyph**, so the Glyph channels carried the glyph plus its shadow and the shadow channel showed a shadow of that, at twice the offset. The routed shadow is now drawn only in its channel.
- **Combined-atlas batches (`BatchAtlasMode.Combined`) with different `Padding` per job** drew every glyph at the largest padding while each job's `.fnt` described its own, so a job with less padding pointed its quads up-left of the ink and cropped it. Each glyph is now drawn at its own job's padding.
- The XML `.fnt` declared `encoding="utf-16"` but is written as UTF-8, so loaders that honour the declaration (`XmlDocument.Load` on the file, XmlSerializer-based engine loaders) rejected it. It now declares `utf-8`. `BmFontReader.Read(byte[])` also skips a UTF-8 byte order mark, which made a BOM-prefixed XML `.fnt` fail as malformed text.
- `.bmfc` files were written in the current culture, so on sv-SE (U+2212 minus) a negative `fontSize` (match char height) or shadow offset could not be read back. They are written in the invariant culture, like the `.fnt`. Saving a `.hiero` config whose character set spans the surrogate block (e.g. `chars=0-65535`) no longer throws.
- CLI `generate --config`: the config's `powerOfTwo` and `dontIncludeKerningPairs` were always overridden by the CLI defaults (power-of-two textures, kerning on), and `--padding`, `--spacing` and `--max-texture` were ignored in favour of the config's values. Config values now stand unless the flag is given, and these flags override the config like the others. `--gradient-angle` and `--axis` now parse decimals in the invariant culture (under de-DE `--axis wght=87.5` read as 875).
- The desktop UI's saved projects lost the packing algorithm and fallback character (both reloaded as defaults), and some shadow opacities reloaded one percent lower (53% as 52%).
- **`lineHeight` (and sometimes `base`) was often one pixel taller than the requested size** (#266). With BMFont cell sizing the size becomes a fractional ppem, so the line box scaled back from it is exactly the size in theory but a hair above it in floating point for about half of all sizes, and the ceiling turned that into `size + 1` (Roboto 32 wrote 33). Line metrics now round up through the new public `RasterizerFontMetrics.CeilingToPixels`, which treats a value within one part per million of a whole pixel as that pixel; a genuinely fractional line box still rounds up so glyphs are not clipped. This changes `lineHeight`/`base` by −1 for the affected font/size pairs on FreeType, DirectWrite, StbTrueType and Native (GDI's metrics are whole pixels already), so text laid out from `lineHeight` tightens by a pixel for them; glyph pixels are unchanged. Native and FreeType, which could disagree with each other here, now agree.
- **Text and XML `.fnt` files depended on the machine's culture.** Numbers were formatted with the current culture, so on sv-SE (and other cultures with U+2212 minus) every negative offset and kerning amount was written with a non-ASCII minus, and on de-DE fractional `kernsmith`-line values (`advanceAdjustY`, `outlineThickness`, `axis_*`) with a decimal comma — files that `BmFontReader` and other BMFont readers on another machine misread (offsets became 0). `BmFontReader` likewise parsed integers in the current culture, failing on `-` under fa-IR or ar-SA. Both now always use the invariant culture; output on invariant/English cultures is unchanged.
- The MonoGame minimal sample drew its atlas as a solid white square: it uploaded straight-alpha `GetRgbaPixelData()` but drew with the premultiplied `BlendState.AlphaBlend`. It now uploads `GetPremultipliedRgbaPixelData()`.
- The published Blazor WASM sample could not generate: trimming removed the StbTrueType assembly, so auto-discovery found no backend. The sample now registers its backends explicitly, and the README's Blazor snippet does the same.
- The StbTrueType backend honours `SdfSpread`: its distance field falls from 128 on the glyph edge to 0 at the spread, with padding to hold it, as the FreeType backend's does, where it reached about 2 pixels whatever the spread. SDF glyphs from StbTrueType change: at the default spread of 8 the field is a quarter as steep and padded by 8 pixels. (#260)
- The StbTrueType backend's bold and italic SDF glyphs are no longer inverted: their distance field is above 128 inside the glyph and below it outside, as the regular path's and the FreeType backend's are, where it was the other way round.
- **The StbTrueType backend's synthetic-bold SDF glyphs had 1-pixel horizontal streaks** (#264): emboldening shifted each contour's start point and the duplicate closing vertex stb_truetype ends it with by different amounts, so the contour no longer closed and rows through the gap read as inside from the glyph's left edge (Roboto 32px: 52 of 94 ASCII glyphs). Coincident vertices now take the same shift, so contours stay closed; bold and bold-italic SDF glyphs lose the streaks, and non-SDF synthetic bold on StbTrueType can change by a few edge pixels where the gap used to be.
- **The StbTrueType backend's bold and italic SDF glyphs read overlapping contours as outside** (#263): its styled SDF path decided inside from the ray-crossing parity (even-odd), so where two contours overlap — fonts that ship them unmerged, such as Roboto Flex, or parts brought together by emboldening — solid ink came out below 128, a hole in the rendered glyph. It now uses the non-zero winding number, the TrueType fill rule and the test stb_truetype's own (regular) SDF uses. Glyphs without overlapping contours are unchanged.
- **GPOS kerning took a class pair's value over the font's specific exception** (#268): where a kerning lookup has a specific pair (PairPos format 1) and a later class subtable (format 2) also covering it, the later value overwrote the earlier one, though shapers (HarfBuzz) apply the first subtable that matches. Source Serif 4 kerned `V` `ä` -80 instead of -60 and `Y` `î` +30 instead of -20; Dancing Script `Ç` `a` -40 instead of -68. Now, within a lookup, the first matching subtable wins (an explicit zero exception included, so it cancels the class kern), and each lookup the `kern` feature lists applies once, with the values of several lookups adding up instead of the last one replacing the rest. This changes the `.fnt` kerning of fonts that have such conflicts on every backend; fonts without them, Arial, Georgia, Roboto's Latin and Noto Sans among them, are unchanged. Contextual positioning lookups are still not read.
- **Kerning was lost for characters that share a glyph** (#289): a glyph mapped to several codepoints (Source Serif 4 maps U+2019 and U+02BC to one apostrophe; a unicase font such as Bungee maps each lowercase letter to its capital's glyph) carried its kerning only on the lowest codepoint, so with both requested, `P` `’` had no kerning while `P` `ʼ` had 20, and Bungee's lowercase letters had none at all. Every codepoint of the glyph now gets its pairs, in `Generate`, `ReadFontInfo` and incremental sessions alike. This adds `.fnt` kerning pairs for such characters when more than one of them is in the character set, on every backend; other output is unchanged.
- **GPOS class kerning against "every other glyph" was dropped without a character subset** (#277): in a pair-class subtable, second glyphs the class definition does not list belong to class 0, but `ReadFontInfo` and incremental sessions (which parse the whole font) left them out, so a non-zero class-0 kerning value was lost there while `Generate` kept it. They are now included. No font among the test fixtures or the Windows fonts uses a non-zero class-0 value, so their output is unchanged; `Generate` output is unchanged for every font.
- **The fallback character lost its kerning in `Generate`** (#303): `FallbackCharacter`/`FallbackCodepoint` is added to the font after the character set, but `Generate` parsed the font's tables for the character set alone, so the fallback's kerning pairs were missing from the `.fnt` (an incremental session kept them). They are now written; this adds kerning pairs to `.fnt` files that set a fallback character outside the character set. Other output is unchanged.
- **`BmFont.QueryAtlasSize` under-estimated SDF atlases on FreeType and StbTrueType** (#262): their `GetGlyphMetrics` left out the distance field's padding (the spread on every side), so each estimated cell was `2 x spread` too small per axis — at the default spread, Roboto 32px ASCII came out at about a third of the real glyph area. Both now include it, as Native already did, so SDF metrics match the rasterized glyph box. Generated output is unchanged.
- **FreeType's synthetic-bold `GetGlyphMetrics` box was 1-3 px larger than the glyph it renders** (#276): it added twice the embolden strength to the outline box, though emboldening grows the outline by the strength in all, so `BmFont.QueryAtlasSize` over-estimated bold FreeType atlases (Roboto 32px `"`: 10x11 reported, 8x10 rendered). The box now comes from the emboldened outline, as the bitmap does. Generated output is unchanged.
- **`BmFont.QueryAtlasSize` sized glyphs differently from generation** (#262): it measured at `Size` as the em size, though generation converts `Size` to the cell-height ppem unless `MatchCharHeight` (Roboto 32px ASCII: about 1.6 times the real glyph area), and left out outline and shadow growth, the `SdfScale` and super-sampling downscale, `HeightPercent` and the outline cell of blank glyphs. It now prepares the font exactly as generation does and sizes each cell from that, so for Roboto ASCII on FreeType and StbTrueType (plain, SDF, `SdfScale`, outline, shadow, super sampling, bold, `HeightPercent`) the estimated glyph area equals the generated one. It also now rejects option combinations generation rejects (e.g. SDF with super sampling) instead of estimating them. Generated output is unchanged.
- **Damaged fonts could crash, hang or exhaust memory instead of failing with a KernSmith exception** (found by the new fuzz harness over every Native fixture and the WOFF2 path). Native: out-of-range `HVAR`/`MVAR`/`gvar`/item-variation-store offsets threw `OverflowException`/`ArgumentOutOfRangeException`, and hostile region, delta-row or shared-tuple counts overflowed or allocated gigabytes; a tiny `unitsPerEm`, oversized `COLR` v1 transforms or clip boxes, or a huge `SdfSpread`/DPI made glyphs too large to allocate or took minutes in the distance field — a glyph box over 64 ems, or a bitmap over 16384 px per side, is now a `RasterizationException`; a non-positive or non-finite `Size`, or negative `Dpi`, is an `ArgumentOutOfRangeException`; variation values beyond 16.16 range clamped to the wrong end on .NET 8 and NaN clamped to the minimum (now: nearest end, and NaN keeps the default). Core's font parser: a truncated table directory or TTC offset, `GPOS` subtable offsets past their table, `fvar` axis arrays overflowing `int`, and a `cmap` subtable at the table's last byte threw `ArgumentOutOfRangeException` (now `FontParsingException`, or the damaged optional subtable is skipped); coverage/class ranges ending at glyph 65535 looped forever; a `GPOS` pair-class subtable whose class counts push a record offset past 2^31 threw `ArgumentOutOfRangeException` (now skipped); overlapping `cmap` format 4 segments and format 12 groups starting past Unicode or spanning it repeatedly ran for billions of iterations.
- **Hardened parsing of malformed fonts and files** (security review). Core's GPOS kerning, `fvar` and `cmap` format 12 parsing are bounded so malformed tables can no longer hang the parser or exhaust memory; malformed WOFF 1.0 and WOFF2 input throws `FontParsingException` and no longer over-allocates; font family names are sanitized before they are written into `.fnt` files and default page names; `CharacterSet.FromRanges` (and `.bmfc` `chars=`) clamps ranges to U+0000-U+10FFFF; `BmFontReader.ReadBinary` reports malformed input as `FormatException`; `kernsmith convert` only copies atlas pages that stay inside the input and output directories. Output for well-formed fonts is unchanged.
- **FreeType rendered a scrambled instance for every variable-font request.** `SetVariationAxes` passed the axis coordinates to FreeType as 32-bit integers, but the bundled FreeType's `FT_Fixed` is pointer-sized, so it read them in pairs and pushed every axis to an extreme — even asking for the default values changed the glyphs. Coordinates are now marshalled at the correct width.
- `BmFontBuilder.FromConfig` now carries `SdfSpread` and `SdfScale` from the config; it dropped them, so builder-based generation (including the `tests/bmfont-compare` harness's `sdf.bmfc`) rendered SDF at the default spread 8 and scale 1.
- CLI `--instance <name>` was parsed but ignored, so the font rendered at its default instance. It now applies the named instance's axis values (individual `--axis` values still override them); an unknown name (or any name, on a font without named instances) is a generation error (exit code 4, as for a `--color-palette` the font lacks) that lists the font's instances.
- `kernsmith generate` crashed with "Unhandled exception" and a stack trace when the chosen backend rejected the font or an option (a `RasterizationException` or other `BmFontException`, or `NotSupportedException`, e.g. `--rasterizer stbtruetype --color-font`). It now prints a one-line `Error: Generation error (<backend> rasterizer): <message>` to stderr and exits with code 4.
- A `--color-palette` index the font does not have now exits with code 4 (generation error, naming the backend) on every backend: Native exited with 1 and FreeType crashed with an unhandled `FreeTypeException`; `FreeTypeRasterizer.SelectColorPalette` now throws `ArgumentOutOfRangeException` for it, as Native does. `list-rasterizers` labels `SupportsOutlineStroke` as "Vector Outline", and `generate --help` names every color format `--color-font` covers. Contributors: the Native allocation tests no longer fail intermittently in a full parallel run (a garbage collection inside the measured window was counted as allocation; they now measure in a window no collection paused).
- **Native's mono output (`AntiAlias = None`, `.bmfc` `useSmoothing=0`) erased thin strokes.** It thresholds coverage at 50%, so a stroke under half a pixel wide, or a one-pixel stroke split evenly over two pixels, vanished — Roboto's `l`, `I`, `|`, `.` and `:` came out blank at 6-8px, as did the ExtraLight CFF `L` and `T` of Source Code at 16px. It now applies dropout control after the TrueType specification's smart dropout rule: along every row and column of pixel centres, an inside run that lit no pixel turns on the pixel at its midpoint. Only pixels are added, only where ink was lost; grayscale output is unchanged.
- **Native's mono glyph boxes had empty edge rows and columns.** Thresholding leaves an edge row or column of the outward-rounded box empty wherever the outline covers under half of it — about nine glyphs in ten had one. Mono glyphs, color glyphs included, are now cropped to their ink after rendering: every lit pixel keeps its position relative to the pen, and the `.fnt` `xoffset`/`yoffset`/`width`/`height` shrink to fit.
- **Native placed TrueType glyphs by their `glyf` xMin instead of their `hmtx` left side bearing.** Where the two disagree, a glyph is now positioned by its left side bearing phantom point (pp1 = xMin - lsb), as the TrueType spec and FreeType do; a composite with a `USE_MY_METRICS` component takes that component's phantom point, and a variable font adds the varied `gvar` pp1 delta. Roboto has 52 such glyphs, each off by one font unit (e.g. `&` and `8`); fonts with larger mismatches were off by many pixels.
- **Native advanced a `USE_MY_METRICS` composite by its own `hmtx` entry instead of the component's.** The flagged component's advance now applies (its `HVAR` or phantom-point delta at a variation instance), as the TrueType spec intends and FreeType does. Static fonts in the test fixtures are unaffected; Roboto Flex at `wdth=25,wght=700` had 30 accented/Greek composites advancing differently from FreeType (by up to a few hundred units at other instances), and Dancing Script at `wght=700` two (`ï`, `₫`).
- **Native clipped or shifted TrueType glyphs whose `glyf` header box is stale.** It sized untransformed glyphs from the header box as stored, so a header that no longer contains the outline cut ink off. A header that misses a stored point by more than a unit, and the drawn outline too, is now replaced by the points' control box — the box FreeType always measures. Correct headers are used exactly as before (no golden master or harness output changes).
- **Native's Light hinting moved parts of some glyphs by 2-4 pixels** (`AntiAlias = Light` with `EnableHinting`): hairline curves such as a swash tail or a tilde were fitted as stacked one-pixel strokes, edges up to 0.02 em outside a blue zone (1.4 px at 72 px) were captured by it, and strokes up to 15% off the standard thickness were fitted at the standard width. Dancing Script's `Q` tail dropped 3 px at 8px, Source Serif 4's `Ã` tilde rose 3 px at 8px, its accents sank 2 px at 72px, and Source Code Black's `¤` stretched 4 px down at 72px. Zone capture and standard-width snapping now reach at most half a pixel, and no fitted point moves more than one pixel from the unhinted outline, so hinted ink stays within a row of the unhinted glyph's. Other Light-hinted glyphs can change by a row; Grayscale, mono, LCD and distance-field output is unchanged.
- **Native rounded an advance of exactly half a pixel to even** (`Math.Round`'s default), so Roboto `D` at 16px (1344 × 16 / 2048 = 10.5 px) advanced 10 where FreeType advances 11. An exact half pixel now rounds up, as FreeType's does; other advances are unchanged.
- **Native rejected `Dpi = 0`**, which FreeType reads as 72; Native now does the same (a negative `Dpi` is still an `ArgumentOutOfRangeException`).
- After **Load Project** the desktop UI kept showing the previous values in most of its controls, although the loaded values were the ones generated: the Size, Advance X and gradient Offset/Scale boxes, every slider (outline width, shadow offsets/blur/opacity/kernel/passes, gradient angle, SDF spread, gamma), every color row (fill, outline, shadow, gradient start/end), the Bold/Italic/Synthetic, Hinting, Outline, Shadow, Hard Shadow, Gradient, Cyclic, Channel Packing and Color Font checkboxes, and the Super Sample combo, so a checkbox showing the old state took two clicks to change (the first only re-applied the loaded value). Every control now shows the loaded value, the Browse File / System Font choice follows a loaded font file, and turning on Color Font now also unticks the Gradient checkbox it switches off. Opening a `.ttc` font collection (Browse, drag-and-drop or a project) failed with "Index was outside the bounds of the array"; it now loads, and the Face combo shows a project's face.
- `KernSmith.Fonts.Web` with `WebFontProvider.GoogleFonts` threw `InvalidOperationException` for every font: Google serves only `.woff2` to the browser User-Agent the package sends, and the package only accepted `.woff`.
- `KernSmith.Fonts.Web` could hang on malformed CSS from a CDN: an unclosed `url(` followed by a long run of whitespace made its CSS patterns backtrack catastrophically (20,000 spaces did not finish in 30 s). The patterns now run on .NET's non-backtracking regex engine, so parsing time is linear in the response size; well-formed CSS parses as before.
- `KernSmith.Fonts.Web` in the browser (Blazor WebAssembly) failed with a `NetworkError` in Firefox: the `User-Agent` it set became a non-CORS-safelisted `fetch()` header, and Bunny and Google Fonts reject the resulting preflight. In the browser it now leaves the User-Agent to the browser.
- Documentation: the backend tables, `COMPARISON.md`, `docs/rasterizers/`, the CLI docs, the reference docs and the `RasterizerBackend.Native` XML doc describe the Native backend as it now is; no backend is listed with an "outline stroke" any more (every backend's outline was core's bitmap effect); the backend package READMEs' samples set `Backend`, the property that exists, not `RasterizerBackend`; the CLI README no longer documents a `list-rasterizers --json` flag that does not exist, and its sample `.bmfc` uses the real flat `key=value` format instead of an invented sectioned one; StbTrueType is no longer said to reject CFF (it renders CFF `.otf` fonts and WOFF/WOFF2 wrapping them; only CFF2 is unsupported); FreeType's docs state that it renders `COLR` version 1 glyphs as plain grayscale and that its LCD glyphs are three times as wide.
- The super-sample downscale read past a glyph's own pixels when the glyph was narrower or shorter than `SuperSampleLevel` (a 1-pixel-wide stroke at 2x): its pitch padding or the next row was averaged in as ink, making such glyphs darker. Only the glyph's pixels are averaged now (#302).
- **The super-sample downscale dropped a glyph's last column and row of ink** whenever its super-sampled size was not a multiple of `SuperSampleLevel`, clipping right and bottom edges. The downscaled size now rounds up, as BMFont's does, so super-sampled glyphs can be one pixel wider or taller than before, with that edge ink kept (#294).
- **StbTrueType, GDI and DirectWrite super sampled twice.** Core renders at `Size × SuperSampleLevel` and box-filters down, but also passed `SuperSample = level` to the backend, which multiplied the size again and downscaled on its own — so `SuperSampleLevel = 2` rendered at 4x (16x at level 4) and rounded the bearings twice. The backend now gets `SuperSample = 1` for glyphs and renders once at the level, so super-sampled glyphs from these three backends change (slightly less smoothing, offsets rounded once); GDI now renders at `fontSize × aa`, as BMFont does. FreeType and Native, which ignore `SuperSample`, are unchanged, and so are `lineHeight`/`base` (#293).
- **Effects shrank with super sampling**: the outline, shadow and gradient were applied before the super-sample downscale, so `Outline = 2` at `SuperSampleLevel = 2` drew a 1-pixel outline (and a shadow offset or blur came out halved). Glyphs are now downscaled first, so effect sizes are output pixels at every level, as BMFont's outline is — super-sampled glyphs with an outline or shadow get wider rings, offsets and cells than before. Custom `PostProcessors` likewise now run on the downscaled glyph, and a `OutlineMode.Vector` layer is drawn at `Outline × level` and downscaled with the glyph (#300).
- **`CustomGlyphs` were shrunk by `SuperSampleLevel` or `SdfScale`**: the supplied image went through the super-sample downscale with the rendered glyphs, so a 32x32 image came out 16x16 at level 2 (and its advance halved). Custom glyphs now keep the size, pixels and advance they were given (#301).
- The `.fnt` `info` line always wrote `aa=1` and `stretchH=100`. It now writes the super-sample level the glyphs were rendered at (`SuperSampleLevel`; 1 for an LCD render, which is never super sampled) and the height percent (`HeightPercent`), as BMFont does; fonts generated at the defaults are unchanged (#298).
- **`HeightPercent` stretched the glyphs but not `lineHeight` or `base`**, so at 150% tall glyphs rose above the line (negative `yoffset`) and lines overlapped. Both now stretch with the glyphs and round up, as BMFont's `scaleH` does (Arial 32 at 150%: `lineHeight` 48 and `base` 39 instead of 32 and 26), which also moves every glyph's `yoffset` down by the base's growth; output at 100% is unchanged (#299).
- **`BmFontResult.FailedCodepoints` never listed characters missing from the font** — only ones a backend failed to render — although it is documented to, and an incremental session already reports them. `Generate` (and each combined-batch job) now lists every requested character the font has no glyph for, so a character set wider than the font (e.g. 0-255 with control characters) reports those, and the desktop UI's "N failed" count includes them (#290).
- **An outline and a shadow routed to channels together overflowed their cells**: each cell was sized from whichever of the outline or shadow glyph was larger, but both are drawn — so ink spilled past the char rect (into neighbouring cells) and the `.fnt` offsets misplaced the glyph. Cells, and their `width`/`height`/`xoffset`/`yoffset`, are now the union of the glyph, its outline and its shadow; a routed outline or shadow on its own is unchanged (#288).
- **`ChannelPacking` atlases were sized for a quarter of their glyphs**: the size estimate assumed four glyphs share each pixel, but channel-packed glyphs are placed side by side like any others (each writes one channel of its own cell). The undersized estimate then grew in unpredictable ways — Roboto 32 ASCII came out 512x512 (or 32x1024 with `EqualizeCellHeights`) where the unpacked atlas is 256x256. Channel-packed atlases are now sized like unpacked ones (#295).
- With atlas `Variants` and `AutofitTexture`, a shared atlas whose width was already at `MaxTextureWidth` never grew its height, so it spilled onto a second page that a taller page would have avoided. It now grows like an atlas without variants: the other dimension when one is at its maximum (#296).
- **An incremental session (`BeginIncremental`/`ResumeIncremental`) and `TargetRegion` silently ignored a custom `Channels` configuration**: neither runs the channel compositor, so a routed outline or shadow was dropped and the cells sized without it (Roboto `I` with `Outline = 3`: 3x18 where `Generate` gives 9x24). Both now throw `NotSupportedException` for a non-default `Channels`, as they already do for `ChannelPacking` and `Variants`. Note that a `.bmfc` written by BMFont usually carries `alphaChnl=1`, which reads as a non-default layout (#297).
- `BmFontResult.ToFile` treated a dot in the output name as an extension when naming page images: `ToFile("out/my.font")` wrote `my.font.fnt` but `my_0.png`, and a CLI batch over `Roboto.Condensed.ttf` and `Roboto.Mono.ttf` wrote both atlases to `Roboto_0.png`. Pages now keep the whole name (`my.font_0.png`).
- The CLI dropped several `.bmfc` fields: `shadowOpacity`, `sdfScale`, `advanceAdjustY`, a supplementary-plane `fallbackChar`, `hardShadow`, `variantShadow` and `forceSyntheticBold`/`forceSyntheticItalic` were read but never reached generation (`generate --config`, `batch`) or `--save-config`, and a blur-only shadow (`shadowBlur` with no offset) was not drawn. `init` and `--save-config` also wrote ASCII instead of the `-c`/`--chars`/`--chars-file` character set, and `init -o x.bmfc` set `outputPath=x.bmfc`, so a later `generate --config x.bmfc` wrote `x.bmfc.fnt`; it now writes `x.fnt`.
- CLI `batch` crashed with an unhandled exception when a config named no font, a font file that does not exist, or a system font that is not installed, and on a non-numeric `--parallel`; the job now fails on its own (the others still run, exit 1) and a bad `--parallel` is an invalid argument. A malformed number in any `generate`/`init` flag (`-s abc`) exited 10 ("config file could not be parsed") and an out-of-range one (`--padding 99999999999`) crashed; both are now invalid arguments (exit 1) naming the flag.
- `.bmfc` boolean keys only recognized `1` (and `useSmoothing` only `0`), although the CLI README documents `true`/`false` and `yes`/`no` too, so `isBold=true` read as not bold and `useSmoothing=false` left anti-aliasing on. `BmfcConfigReader` now accepts `1`/`0`, `true`/`false` and `yes`/`no` in any case.
- Binary `.fnt` files wrote the common block's `packed` flag as `0x80`; BMFont numbers that bit field from the most significant end, so `packed` is `0x01` (what BMFont64 writes with `fourChnlPacked=1`), and other loaders read KernSmith's channel-packed binary fonts as unpacked. It is now `0x01`; `BmFontReader` still reads `0x80` as packed.
- A `.bmfc` fallback character U+0001-U+0009 was written as a single digit (`fallbackChar=5`) and read back as that digit (`'5'`, U+0035), because the reader takes a one-character value literally. The codepoint is now written with at least two digits (`05`). `BmfcConfigReader.Parse(string)` also skips a leading byte order mark, as `Read` and the Hiero reader already did; before, a BOM-prefixed first key was ignored.
- The desktop UI: opening a project whose font file no longer exists kept the previously loaded font, so the project generated (and re-saved) with a font it does not name and the status bar showed the old family. The font is now unloaded and the status bar names the missing file. Choosing a system font also kept the face index (and face list) of a font collection loaded before it, so it could render the wrong face; it now takes the system font's own face.
- The fallback character was recorded in `ExtendedMetadata.FallbackCharacter` but never written to the `.fnt`, so it was lost on a save and reload. It is now the `fallbackChar` field (its codepoint) of the `kernsmith` line, the XML `<kernsmith>` element and the binary block 6, and `BmFontReader` reads it back.
- `Size = NaN` passed option validation (every comparison with NaN is false) and failed later with an `OverflowException`; `Generate` and `QueryAtlasSize` now reject it with the same `ArgumentOutOfRangeException` as any other size outside 1-10000.
- **Every `.fnt` carried KernSmith's extended metadata** (a `kernsmith version="..."` line, an XML `<kernsmith>` element and binary block 6), although it is documented to be written only when it holds a field beyond the generator version. A font with no extended field (SDF, a fallback character, variation axes, color, variants, ...) is now a plain BMFont file with none of the three, and `BmFontResult.Model.Extended` is null for it. Readers, ours and Gum's included, accept files with and without it (#311).
- **`EqualizeCellHeights` (`.bmfc` `useFixedHeight=1`, CLI `--equalize-heights`) did not align glyphs to a common baseline**, as documented: it padded each glyph at the bottom to the tallest glyph's height and kept each glyph's own `yoffset`. It now does what BMFont's `useFixedHeight` does: every cell spans the line, with `yoffset` 0, `height` = `lineHeight` and the baseline at row `base` in every cell; a glyph reaching above or below the line box grows every cell to cover it. Equalized fonts change: taller cells (the full line), one `yoffset` for all chars, and the same glyph pixels in the same on-screen place. In an incremental session, a later glyph taller than the first batch's now fits the established line-box cell; only one reaching outside it throws (#313).
- **Symbol fonts (Wingdings, Webdings, Symbol) could not be used** (#292): their only `cmap` subtable is the Windows symbol one (platform 3, encoding 0), which core and every backend rejected or mapped nothing from (core found no characters, StbTrueType threw `FontParsingException`, GDI could not read the family name). They now work on every backend, BMFont-compatibly: each glyph is available at its U+F0xx code and at that byte decoded as Windows-1252 (byte 0x41 as `A`, 0x80 as `€`), as BMFont's SYMBOL charset writes them — Wingdings 32 gives the same 446 characters as bmfont64, with no kerning. The symbol subtable is used only when a font has no Unicode one, so other fonts are unchanged. The new public `KernSmith.Font.SymbolEncoding` (`ToSymbolCode`, `ToUnicode`, `IsSymbolFont`) does the mapping for backends; StbTrueType's structure check accepts and validates a (3,0) subtable.

## [0.24.0] - 2026-10-18

### Added

- `FontGeneratorOptions.OutlineShape` (`Round`, `Square`, `Plus`) and `BmFontBuilder.WithOutlineShape`. `Square` fills diagonals (8-neighbour, Chebyshev distance), `Plus` is 4-neighbour (Manhattan distance), `Round` stays the default. Persisted in `.bmfc` as `outlineShape`. Also available as CLI `--outline-shape <round|square|plus>` and as an outline shape selector in the desktop UI (saved with projects). (#242)
- `README.md` has a Discord badge and link.

### Fixed

- Windows system font lookup no longer drops parentheses from family names, so fonts like `Mana Seed Title (monospace)` resolve by their exact name. (#243)

## [0.23.1] - 2026-10-17

### Fixed

- With `AntiAlias = None`, `Outline = N` now gives N fully opaque pixels around the glyph (a hard round threshold) instead of N-1 solid rings plus a 50% alpha ring. The soft ramp is unchanged when anti-aliasing is on. (#239)

## [0.23.0] - 2026-10-14

### Added

- Platform smoke test (`tests/KernSmith.PlatformSmoke`): one app that generates fonts with the StbTrueType, FreeType and Native backends on desktop, Android, iOS and Mac Catalyst, run in CI by the new `mobile-smoke.yml` workflow (desktop on Windows/Linux/macOS, Android emulator, iOS simulator, Mac Catalyst). iOS (simulator) and Mac Catalyst are verified for StbTrueType and Native. iOS apps must not reference `KernSmith.Rasterizers.FreeType`: FreeTypeSharp's static iOS library references libpng, so the app fails to link.
- `README.md` has a Platform Support table (platform × backend, marking what is verified versus expected) with mobile notes: register backends explicitly in trimmed/AOT apps, and load font bytes since there are no system fonts on mobile. Backend READMEs and docs list iOS as verified for StbTrueType and Native.

### Changed

- Platform docs corrected: the FreeType Android x86_64 fix is stated as 0.23.0 or later, Native and StbTrueType list their verified platforms, Blazor WASM is described as built in CI rather than verified, and the FreeType package description names its supported platforms.

### Fixed

- `KernSmith.Rasterizers.FreeType` failed on Android x86_64 with `DllNotFoundException` (`libm.so.6` not found): NuGet's RID fallback (android-x64 -> linux-x64) packaged FreeTypeSharp's desktop glibc `libfreetype.so` into the APK over the Android build. The package now ships `build/`/`buildTransitive/` targets that drop FreeTypeSharp's desktop native libraries from Android builds, which also removes the only library that failed Android 15+'s 16KB page-size alignment check (XA0141).

## [0.22.1] - 2026-10-12

### Changed

- Desktop UI dependencies bumped: `MonoGame.Framework.DesktopGL` 3.8.6 and the Gum family in lockstep to 2026.10.1.1 (`Gum.MonoGame`, `Gum.Themes.Editor.MonoGame`, `KernSmith.GumCommon`, `KernSmith.MonoGameGum`), with the UI's resulting nullable warnings fixed. The library, rasterizer backends and CLI are unchanged.
- Test and docs tooling bumped: `xunit.v3` 4.0.2, `xunit.runner.visualstudio` 4.0.1, `Microsoft.NET.Test.Sdk` 18.10.1, `coverlet.collector` 10.1.0, `docfx` 2.81.0.
- The docs site links the KernSmith Discord server.

### Fixed

- `THIRD-PARTY-NOTICES.md` versions updated for the UI dependency bumps (`MonoGame.Framework.DesktopGL` 3.8.6 with `MonoGame.Library.OpenAL` 1.24.3.4, Gum 2026.10.1.1), and the stale note about unreferenced `MonoGame.Extended`/`NativeFileDialogSharp` packages is removed.
- `COMPARISON.md`: the rasterizer Feature Support table is contiguous again (the WOFF note had split it mid-table, breaking the rows from Hinting down), and the Rasterization table lists the experimental Native backend.
- The CLI README documents the `--max-texture-size` alias of `--max-texture`.
- `FreeTypeRasterizer`'s public interface members carry `<inheritdoc />` like the other backends.
- The Native rasterizer's package tags no longer advertise `sdf`; it does not support SDF rendering.

## [0.22.0] - 2026-09-09

### Changed

- Dependencies bumped to the latest stable releases (#222): the Gum family in lockstep to 2026.9.2.1 (`Gum.MonoGame`, `Gum.Themes.Editor.MonoGame`, `KernSmith.GumCommon`, `KernSmith.MonoGameGum`), `xunit.v3` and `xunit.runner.visualstudio` 4.0.0, `Microsoft.NET.Test.Sdk` 18.10.0, `Microsoft.SourceLink.GitHub` 10.0.401, `MonoGame.Framework.DesktopGL` 3.8.5.1, `StbImageSharp` 2.30.16, `StbTrueTypeSharp` 1.26.13. The Blazor WASM sample moves to ASP.NET Core WebAssembly 10.0.12 and the bmfont-compare tools to `System.Drawing.Common` 10.0.12. Generated font output is unchanged (verified with the `tests/bmfont-compare` harness across every backend).
- `dotnet test` now runs in Microsoft.Testing.Platform mode (`global.json` `test.runner`), which xunit.v3 4.x requires on the .NET 10 SDK. Contributors invoke a project as `dotnet test --project <csproj>`; CI and the publish workflow use `--report-xunit-trx` in place of the VSTest `--logger trx` / `--blame-hang` flags.
- The desktop UI uses Gum's `AbsoluteWidth`/`AbsoluteHeight` in place of the now-obsolete `GetAbsoluteWidth()`/`GetAbsoluteHeight()`.
- Dependabot also scans the Blazor WASM sample and the bmfont-compare tool projects, which opt out of Central Package Management and were previously unmonitored.

### Fixed

- Documentation claimed the GDI, StbTrueType and Native backends reject WOFF fonts. They do not: WOFF1 is decompressed to sfnt by KernSmith core before any rasterizer sees the bytes, so every backend accepts a WOFF whose outlines it otherwise supports. The backend capability tables in `README.md`, `COMPARISON.md`, `docs/rasterizers/index.md`, the Native rasterizer README, `reference/REF-12-rasterizer-backends.md` and the `RasterizerBackend.Native` XML doc are corrected, and `WoffAllBackendsTests` now locks the behavior in across every backend. WOFF2 remains unsupported.
- `THIRD-PARTY-NOTICES.md` package versions, several stale "verified against KernSmith `<version>`" markers in `docs/` and `reference/`, the UI README dependency list, and the core NuGet package description are brought back in line with the code.

## [0.21.0] - 2026-08-28

### Added

- **`BmFontIncrementalSession` — add glyphs to an existing atlas at runtime without moving anything already placed** (phase 183, #208). `BmFont.BeginIncremental(fontData, options, overflowPolicy)` starts an empty session (the first `AddGlyphs` sizes the atlas exactly as `Generate` would); `BmFont.ResumeIncremental(fontData, options, existingModel, overflowPolicy)` recovers occupancy, character list and kerning from an existing `BmFontModel`/.fnt. `AddGlyphs(string | IEnumerable<int>)` returns a `GlyphAdditionResult`: per-glyph `AddedGlyph` with a reserved placement, the zero-copy `RawPixels` backend buffer, a lazy tightly-packed RGBA32 `Pixels` promotion ready for GPU upload (blit at `(X + Padding.Left, Y + Padding.Up)`), and a lazy premultiplied `PremultipliedPixels` view for premultiplied-alpha pipelines; plus the kerning-pair delta, failed/already-present codepoints, and current page geometry. The font is parsed once unfiltered, the rasterizer stays loaded, and the MaxRects free-rect state is held live, so a per-add costs work proportional to the glyphs added. No-fit behavior is caller-chosen via `AdditionOverflowPolicy`: `Grow` (POT-double the smaller page dimension up to `MaxTextureWidth/Height`, default), `NewPage`, or `Throw`. `CurrentModel` materializes a full `BmFontModel` that round-trips through the standard formatters. Not supported in a session (throws at Begin/Resume): `Variants`, `ChannelPacking`, `TargetRegion`, `CustomGlyphs`; a Skyline packing configuration falls back to MaxRects for additions. Usage, the blit contract, overflow policies and v1 limits are documented in `docs/core/incremental-glyph-addition.md`. Measured (BenchmarkDotNet, Arial ASCII @32px): a 1-glyph add into a warm ~95-char session is ~53x cheaper than a full regenerate (~74 us vs ~3.9 ms) and allocates ~2.6 KB vs ~1.8 MB.
- Incremental session review hardening: `AddGlyphs` batches are transactional (a mid-batch overflow rolls the session back), page growth exposes free space spanning the old page edge, and `ResumeIncremental` also validates size/outline.

### Changed

- The Native rasterizer's intentionally-exact horizontal-edge float comparisons now use `float.Equals` (bitwise-identical to `==`) so CodeQL's `cs/equality-on-floats` no longer flags them; output is unchanged.

## [0.20.0] - 2026-08-05

### Added

- `FontInfo.DesignMetrics` — per-glyph advance width and left side bearing, in unscaled font design units, keyed by codepoint. Backed by a new `hmtx` table parser in core. Lets consumers measure text width (e.g. word-wrap) without rasterizing, and avoids the small cross-size jitter a hinted, rasterized advance width can show. (#205)
- **The Native rasterizer is now selectable from the CLI**: `--rasterizer native`, and `list-rasterizers` reports it as available. The CLI project-references `KernSmith.Rasterizers.Native`, so auto-discovery registers it. (#146)
- `docs/rasterizers/native.md` documents the backend, and it now appears in the backend/capability tables in `README.md`, `COMPARISON.md`, `docs/index.md`, `docs/rasterizers/index.md` and the CLI README. Every entry states the same limits: **TrueType (`glyf`) outlines only** (a CFF/OTF font is rejected with a `RasterizationException`), no WOFF, hinting, SDF, outline stroke, synthetic bold/italic, variable fonts, color fonts or system fonts, and `None`/`Grayscale` anti-aliasing only. The package is still unpublished, so `RasterizerBackend.Native` resolves from a source build or the CLI, not from the released NuGet packages.

### Fixed

- **Synthetic bold/italic no longer silently vanishes on a backend that cannot apply it.** The core skipped a caller-supplied `BoldPostProcessor`/`ItalicPostProcessor` whenever `Bold`/`Italic` was set, assuming the rasterizer had already done the work — without ever checking `IRasterizerCapabilities.SupportsSyntheticBold`/`SupportsSyntheticItalic`. On Native, the first backend to report `false`, nobody applied the transform, so asking for bold produced *thinner* glyphs than not asking, with no error. The skip now requires the capability. The four shipped backends all report `true`, so their output is byte-identical.
- **A malformed `cmap` format 12 subtable is rejected instead of exhausting memory.** `numGroups` was read from the font and used to size three arrays with no bounds check, so a hostile or corrupt file escaped as `OverflowException`/`OutOfMemoryException` rather than the `FontFormatException` every other parse path raises. It is now validated against the bytes actually present before anything is allocated.
- **A composite glyph can no longer hang the native parser.** The `maxComponentDepth` limit bounds recursion *depth* but not total work: a chain where each glyph has two components pointing at the next never trips the depth guard yet expands to 2^depth nodes, so a table of a few dozen 22-byte glyphs pinned a core indefinitely. Glyph expansion is now also capped by a total component budget, orders of magnitude above any real composite.

### Changed

- `RasterizerBackend.Native`'s XML doc no longer says the backend is unusable — it now describes a working but experimental TrueType-only rasterizer, and enumerates what it does not support. (#146)

## [0.19.0] - 2026-07-30

### Fixed

- **Desktop UI no longer discards per-channel content routing.** A `.bmfc` loaded with `alphaChnl`/`redChnl`/... lost its routing on both generate and save, because `GenerationService` never assigned `Channels` and `ProjectService.BuildOptions` never persisted it. The config is now carried through load -> generate -> save unmodified. (The UI still has no per-channel editor; this is preservation, not editing.)
- **UI no longer conflates channel *content* with channel *packing*.** `ProjectService` set `ChannelPackingEnabled` from `options.Channels != null`, so loading a config with channel routing silently ticked the unrelated "Channel Packing" checkbox -- while `options.ChannelPacking` itself was never read, meaning a genuine `fourChnlPacked=1` did *not* tick it. Both directions are fixed, and `ChannelPacking` is now persisted on save.
- `BmfcConfigWriter` now writes the per-channel `.bmfc` keys (`alphaChnl`, `redChnl`, `greenChnl`, `blueChnl`, `invA`, `invR`, `invG`, `invB`), which `BmfcConfigReader` has always parsed. A `ChannelConfig` previously survived a read but was silently dropped on write, so a load/save round trip lost the channel routing. Nothing is emitted for an unset or all-default configuration, so `.bmfc` output stays byte-identical for fonts that do not use channel routing; a channel-configured font gains the eight keys.
- **`.bmfc` `aa` key no longer corrupts the anti-alias mode.** The writer emitted the AA mode into `aa` (`2` for `AntiAliasMode.Light`, otherwise `1`), but `aa` is BMFont's *supersampling factor* -- which is how `BmfcConfigReader` and BMFont.exe both read it. Generating with `--anti-alias light` and re-loading the emitted config silently produced `SuperSampleLevel = 2` with the mode downgraded to `Grayscale`, changing pixel output. `aa` now carries `SuperSampleLevel`, and `Light`/`Lcd` round-trip through a new `antiAlias` extension key (`None` is still conveyed by `useSmoothing=0`, `Grayscale` is the default). The now-redundant `superSample` extension is no longer written; it is still read, so configs written by earlier versions keep working.
- **Desktop UI tooltips no longer state the opposite of what the backends support.** Four tooltips claimed DirectWrite handled color and variable fonts -- `DirectWriteCapabilities` reports `false` for both and FreeType is the only backend supporting them -- and the SDF tooltip claimed FreeType-only when StbTrueType supports it too. The tooltips contradicted the enable/disable state of the very controls they described, since that logic reads the real `IRasterizerCapabilities`. The backend dropdown tooltip also omitted StbTrueType, which is in the dropdown.
- Documentation corrections: the `docs/rasterizers/` code samples set a nonexistent `RasterizerBackend` property instead of `FontGeneratorOptions.Backend` (10 samples across 5 pages, none of which compiled); GDI was listed as "System fonts only" for font formats despite loading TTF/OTF bytes; `benchmark-fonts` was missing from three command lists; and `RasterizerBackend.Native` was named in `docs/rasterizers/custom-backend.md`. `reference/REF-12` was corrected on FreeType packaging (a separate package, not built into core), backend pre-registration (nothing is pre-registered), and Native's publish status.
- `.bmfc` now persists `ShadowOpacity`, `SdfScale`, `HardShadow`, and `VariationAxes`, which were silently dropped on write despite `.hiero` persisting several of them. `HardShadow` also feeds the `variantShadow` round trip -- `BmfcConfigReader` rebuilds the shadow `AtlasVariant` from it -- so losing it degraded the variant too. All four emit nothing at their defaults.

### Changed

- **`RasterizerBackend.Native` now states that it is unfinished instead of advertising itself as a shipped backend.** Its XML doc described a working pure-C# rasterizer, and `RasterizerFactory.Create(RasterizerBackend.Native)` failed with the generic "install the corresponding NuGet package" advice -- but no such package is published, so the value type-checked, compiled, and then always threw with no way to tell why. The doc now says it is under development and points at the released backends, and the factory gives `Native` its own message. The enum value is retained so the API does not change shape when the backend ships. (#146)
- `KernSmith.Rasterizers.Native` is no longer packable. The publish workflow packs backends by explicit path so it was never released, but a solution-wide `dotnet pack` would have produced a package whose rendering methods throw.
- CI now runs `KernSmith.Rasterizers.Native.Tests` (65 tests that were built but never executed on CI) and the new `KernSmith.Ui.Tests`.

## [0.18.2] - 2026-07-28

### Added

- `BmFontResult.GetVariantFntText` — public serialization of a variant `BmFontModel` (e.g. a shadow `AtlasVariant`) to BMFont `.fnt` text. (#184)

## [0.18.1] - 2026-07-28

### Fixed

- `ShadowCoveragePostProcessor` now bakes the `AtlasVariantKind.ShadowSilhouette` glyph as white RGB with coverage in alpha, instead of black, so consumers can tint the shadow at draw time. (#175)

## [0.18.0] - 2026-07-27

### Added

- `AtlasVariant` — a shadow silhouette variant packed alongside the primary font glyphs, sharing atlas layout via a new `AtlasGroupBuilder` mechanism (general-purpose, not dropshadow-specific). (#172, #174)
- `ChannelContent.Shadow` for routing isolated shadow-coverage into its own atlas channel. (#167)

### Fixed

- `ShouldApplyChannelConfig` gate now honors `Channels` configuration when effects are active, instead of skipping channel routing. (#169)

## [0.17.0] - 2026-07-18

### Added

- `KernSmith.Fonts.Web` is now published to NuGet. It provides `WebFontSource`, an `IFontSource` implementation that fetches WOFF fonts from CSS-based font CDNs (Bunny Fonts, Google Fonts) by parsing `@font-face` responses — useful in browser/WASM scenarios (e.g. Blazor WebAssembly) where there is no filesystem.

### Changed

- Bumped `MonoGame.Framework.DesktopGL` to 3.8.5 and the Gum packages (`Gum.MonoGame`, `Gum.Themes.Editor.MonoGame`) to 2026.7.6.1.

### Removed

- The four Gum integration packages — `KernSmith.GumCommon`, `KernSmith.KniGum`, `KernSmith.MonoGameGum`, and `KernSmith.FnaGum` — are no longer built or published from this repository. They are now maintained and published from the upstream Gum repository (https://github.com/vchelaru/Gum) and consumed from NuGet.

### Fixed

- Corrected the rasterizer backend capability tables in `COMPARISON.md` to match the code: color and variable fonts are supported by FreeType (not DirectWrite, which stubs both), StbTrueType supports synthetic bold/italic, and DirectWrite antialiasing is ClearType-hinted grayscale rather than subpixel.

## [0.16.0] - 2026-07-12

### Added

- `BmFont.HintFontLocation(familyName, path)` — lets a consumer pre-populate the system font resolver's cache with a known file path for a family name, as a lighter-weight alternative to `RegisterFont` when the font doesn't need to be loaded into memory up front. Validated the same way as any other cache/seed entry (file exists, parsed family matches) before being trusted. (#152)
- [System Font Resolution](docs/core/system-font-resolution.md) docfx guide — documents the four-tier fallback chain, the built-in seed table, the heuristic filename-match tier, and what each diagnostic message means, with a focus on macOS (the one platform that regularly exercises every tier). (#155)

### Changed

- `DefaultSystemFontProvider` now logs a `Trace.TraceInformation` message at each font-resolution tier miss (invalid cache/hint/seed entry, no filename-narrowed heuristic candidates, heuristic candidates failing verification, and full directory scan fallback), so a consumer can identify which family names are paying for the expensive resolution tiers without profiling. (#152)

## [0.15.3] - 2026-07-12

### Fixed

- System font directory scans (`GetInstalledFonts()`, `GenerateFromSystem()`'s scan fallback) no longer parse GPOS kerning, `kern`, `fvar`, and color-glyph tables per font face when only the family/style name is needed. This cut a real-world 699-font directory scan from ~2.7-3.0s to ~600-650ms in local testing. (#139)
- `fc-list` (used for fast font discovery on Linux/macOS) failing to launch — most commonly on stock macOS, which doesn't ship fontconfig — is now logged via `Trace.TraceInformation` instead of silently falling back with no visibility. (#139)

## [0.15.2] - 2026-06-28

### Fixed

- Outline effect now draws the inner ring on enclosed glyph counters (e.g. `a`, `d`, `e`, `o`, `g`, `b`, `p`, `q`, `0`, `6`, `8`, `9`). The layered outline pipeline previously skipped all counter (hole) pixels, so interior outlines were missing — most visibly when combined with a drop shadow, where the shadow showed through the unoutlined hole. (#126)
- CLI now honors per-channel content declared in `.bmfc` config files (`alphaChnl`/`redChnl`/`greenChnl`/`blueChnl`), gated so configs without channel routing keep their baked effects unchanged. Previously the CLI `.bmfc` path silently ignored channel configuration that the UI/Gum path already respected.

## [0.15.1] - 2026-06-15

### Fixed

- Custom `FontGeneratorOptions.Channels` (`ChannelConfig`) that routed outline content into a channel spilled glyphs across multiple atlas pages where the default channel config fit on a single page, and `AutofitTexture` failed to consolidate the result. Atlas size estimation, the `AutofitTexture` verification pack, and the final pack now all account for the outline-expanded glyph dimensions, so the result stays on a single page when it fits. `Spacing` is now also honored on the custom-channel path. (#115)

## [0.15.0] - 2026-06-06

### Added

- Advanced effect, fill, and rendering options exposed across the core library, CLI, and desktop UI (phase 100):
  - Fill color to tint the base glyph body (`FillColorR`/`G`/`B`/`A`; CLI `--fill-color`)
  - Two-parameter shadow blur control (`ShadowBlurKernelSize`, `ShadowBlurPasses`; CLI `--shadow-blur-kernel`, `--shadow-blur-passes`)
  - Extended gradient controls — offset, scale, and cyclic tiling (`GradientOffset`, `GradientScale`, `GradientCyclic`; CLI `--gradient-offset`, `--gradient-scale`, `--gradient-cyclic`)
  - FreeType gamma correction (`Gamma`; CLI `--gamma`)
  - SDF spread and scale controls (`SdfSpread`, `SdfScale`; CLI `--sdf-spread`)
  - Global per-glyph horizontal advance adjustment (`AdvanceAdjustX`; CLI `--advance-x`)
  - All new options round-trip through `.bmfc` and `.hiero` config files
- API reference documentation under `docs/api-reference/` covering `BmFont`, the fluent builder, `FontGeneratorOptions`, `BmFontResult`, `BmFontModel`, and exception types

### Changed

- CI now also builds and tests against .NET 8.0 (in addition to .NET 10.0)

## [0.14.0] - 2026-06-03

### Added

- Hiero `.hiero` (libGDX) configuration file format support (read and write) — `HieroConfigReader` and `HieroConfigWriter` (`KernSmith` namespace)
- `ConfigFormatFactory.ReadConfig()` auto-detects config format (`.bmfc` / `.hiero`) by inspecting file content (extension used only when content is inconclusive); `ConfigFormatFactory.WriteConfig()` selects format by file extension
- `BmFont.FromConfig()` and `BmFontBuilder.FromConfig()` now auto-detect `.bmfc` and `.hiero` configs by inspecting file content (extension used only when content is inconclusive)
- Config-format auto-detection treats any non-`.hiero` extension (including no extension) as BMFont `.bmfc`, preserving backward compatibility (lenient `ConfigFormatFactory` behavior)
- `BmFontResult.ToHiero()` — export an equivalent Hiero `.hiero` config string (mirrors `ToBmfc()`)
- CLI: `--config` and `--save-config` accept `.hiero` files; `init -o foo.hiero` writes a `.hiero` config (no extension defaults to `.bmfc`; an explicit extension — even an unusual one like `.cfg` — is now kept verbatim instead of being suffixed with `.bmfc`, and BMFont content is written for any non-`.hiero` extension); `batch` processes mixed `.bmfc` and `.hiero` globs
- UI: Load/Save project dialogs and drag-and-drop accept `.hiero` files, with a warning when saving `.hiero` with settings it cannot represent (channel packing, variable axes, super sampling, color font)
- `AtlasPage.GetRgbaPixelData()` — returns RGBA32 pixel bytes (grayscale pages expand to `255,255,255,v` alpha-coverage layout) for straight-alpha GPU upload
- `AtlasPage.GetAlpha8PixelData()` — returns 8-bit alpha-coverage bytes (one byte per pixel) for single-channel/coverage textures and custom shaders
- `AtlasPage.GetPremultipliedRgbaPixelData()` — returns premultiplied RGBA32 bytes for premultiplied-alpha blend pipelines (e.g. MonoGame's default `BlendState.AlphaBlend`)
- `THIRD-PARTY-NOTICES.md` with third-party license attribution (FreeType FTL credit, MonoGame Ms-PL, SDL2/Zlib, OpenAL Soft LGPL, Gum/KNI, etc.); packaged into every NuGet package and shipped alongside the CLI and UI binaries
- Attribution for the FreeType-derived embolden (synthetic-bold) port in the StbTrueType backend — source header, package README, and `THIRD-PARTY-NOTICES.md`

### Changed

- Core `KernSmith` library is now Native AOT– and trimming-compatible (`IsAotCompatible` plus trim/AOT analyzers enabled)
- Assembly version is now read via a compile-time constant instead of runtime assembly reflection
- Under AOT/trimming, a rasterizer backend must be registered explicitly because auto-discovery is reflection-based — StbTrueType recommended. See [Native AOT and Trimming](docs/rasterizers/index.md#native-aot-and-trimming)

## [0.13.0] - 2026-05-04

### Changed

- **Breaking:** `FontGeneratorOptions.Size`, `RasterOptions.Size`, and `BmFontModel.Info.Size` (`InfoBlock.Size`) are now `float` (default `32f`) -- previously `int`. Existing code passing integer literals (e.g. `Size = 32`) continues to compile via implicit widening
- **Breaking:** `BmFontBuilder.WithSize(float)` -- previously `WithSize(int)`. Existing integer call sites still compile
- BMFont on-disk formats (text/XML/binary `.fnt`, `.bmfc`) still store integer size; formatters round fractional sizes at the write boundary using `Math.Round` (banker's rounding -- `10.5` rounds to `10`)
- FreeType, StbTrueType, and DirectWrite rasterizers honor fractional sizes natively. The GDI rasterizer rounds to the nearest integer because Win32 `LOGFONTW.lfHeight` is integer-only
- The CLI `--size` flag now accepts fractional values, e.g. `--size 10.5`. Use `.` as the decimal separator regardless of system locale -- `--size 10,5` is rejected

## [0.12.4] - 2026-04-10

### Added

- Version bump and documentation updates

## [0.12.3] - 2026-04-05

### Added

- Rasterizer auto-discovery — `RasterizerFactory` now auto-discovers built-in backends via `Type.GetType()` on first call to `Create()`, `GetAvailableBackends()`, or `IsRegistered()`. No manual `RuntimeHelpers` registration needed
- ILLink trimmer protection (`ILLink.Descriptors.xml`) for all 4 rasterizer packages, enabling correct behavior under AOT/trimming

### Removed

- Manual `RuntimeHelpers.RunModuleConstructor()` workarounds from 13 files (UI, CLI, GumCommon, Blazor WASM sample, 9 test files)
- Redundant `[DynamicDependency]` attribute from `StbTrueTypeRegistration` (replaced by `ILLink.Descriptors.xml`)
- `TestAssemblyInitializer.cs` (auto-discovery handles test rasterizer registration)

### Fixed

- Race condition in concurrent `RasterizerFactory.Create()` calls during discovery — replaced `Interlocked.CompareExchange` with double-checked locking so concurrent callers wait for discovery to complete

## [0.12.2] - 2026-04-03

### Fixed

- Rasterizer error message now says "No backends have been registered." instead of showing a confusing empty list ("Available backends: .")
- Gum integration packages (MonoGameGum, KniGum, FnaGum) now include FreeType backend automatically — users no longer need to manually reference KernSmith.Rasterizers.FreeType

## [0.12.1] - 2026-04-02

### Fixed

- StbTrueType synthetic bold collapsing counters (hollow sections in A, B, 4, e, @) — rewrote `EmboldenContour` to faithfully port FreeType's `FT_Outline_EmboldenXY` algorithm: halved strength with uniform offset, unnormalized bisector for natural damping at sharp angles, and min-segment/sin clamping to prevent thin feature collapse

## [0.12.0] - 2026-04-01

### Added

- `KernSmithFontCreator` now accepts an optional `RasterizerBackend` in the constructor, enabling Blazor WASM and other platforms to use StbTrueType without reimplementing the class
- `GumFontGenerator.Generate()` now accepts an optional `RasterizerBackend` parameter to override the default backend
- Synthetic bold/italic bitmap post-processors (`BoldPostProcessor`, `ItalicPostProcessor`) for any rasterizer backend
- Outline-level synthetic bold/italic for StbTrueType rasterizer via stb_truetype shape API
- Pixel-diff comparison tool for regression detection (`tests/bmfont-compare/diff_comparisons.py`)
- FontStashSharp technique insights distilled into native rasterizer phases 160-180

### Fixed

- SDF `GetFontMetrics` inconsistency — `aa` calculation now matches `RasterizeGlyph`/`GetGlyphMetrics` when SDF + SuperSample are both set
- `ItalicPostProcessor` now adjusts advance width to prevent glyph overlap
- Double-bold/italic guard when both `options.Bold` and `BoldPostProcessor` are active
- WOFF decompressor: destination bounds check and integer overflow on offset+length
- Cmap Format 12: entry limit (200k) and numGroups overflow guard to prevent resource exhaustion
- Table directory offset/length validation against file bounds
- GPOS parser: slice bounds checks on untrusted offsets
- Kern table: infinite loop guard when subtableLength == 0
- CLI: sanitize font family name in output path to prevent path traversal

### Changed

- BoldPostProcessor kernel falloff precomputed once per glyph, eliminating per-pixel `MathF.Sqrt` calls
- Generation pipeline consolidated from 6 `.Select().ToList()` chains into a single for-loop
- UI preview: raw pixel data uploaded directly to GPU via `Texture2D.SetData()`, eliminating PNG encode/decode round-trip (~800ms savings)
- UI effects toggles regenerate immediately (removed 300ms debounce); remaining debounce reduced to 10ms
- UI texture caching: atlas textures decoded once per generation, not per page/tab switch
- SDF no longer auto-disables when outline/shadow/gradient are enabled; shows informational warning instead

## [0.11.0] - 2026-04-01

### Added

- StbTrueType rasterizer backend -- pure C#, cross-platform, no native dependencies. Supports SDF rendering. Ideal for Blazor WASM, iOS AOT, and serverless
- Blazor WASM sample and validation — client-side font generation with StbTrueType backend, AOT compilation support, CI publish gate, native dependency scanning tests

### Fixed

- FreeType rasterizer not appearing in UI dropdown — missing assembly force-load after extraction to separate package
- Test suite race condition — `ResetForTesting()` could clear rasterizer registry while integration tests ran in parallel; added `[Collection("RasterizerFactory")]` to all rasterizer-dependent test classes
- CLI and UI README docs now list StbTrueType as an available rasterizer backend

## [0.10.4] - 2026-03-31

### Added

- Version bump and documentation updates

## [0.10.3] - 2026-03-30

### Added

- Rasterizer plugin template and sample project for custom backends
- Synthetic bold/italic CLI flags (`--synthetic-bold`, `--synthetic-italic`) and UI controls
- Guard against double bold/italic when font file is already styled
- DirectWrite synthetic bold/italic support
- Font registration API: `BmFont.RegisterFont()` for registering raw font data by family name, enabling `GenerateFromSystem()` on platforms without system font access (Blazor WASM, mobile, containers)
- `BmFont.UnregisterFont()` and `BmFont.ClearRegisteredFonts()` for managing registrations
- Registered fonts take priority over system fonts with automatic fallback
- Documentation pass: updated tooltips, READMEs, docfx docs, CHANGELOG, reference docs, and NuGet descriptions

### Fixed

- Space character now gets a transparent atlas entry when outline > 0, matching BMFont behavior
- Known limitations deferred to a later release: color fonts, variable fonts, channel-based outlines, and GDI `MatchCharHeight`

## [0.10.2] - 2026-03-28

### Changed

- Restructure docs: per-package integration pages, per-backend rasterizer pages
- Add sidebar navigation and top-nav dropdown for docs sections
- Fix Docs nav link to go to docs index instead of Core Library
- Add toc.yml and index.md to docs workflow path triggers

## [0.10.1] - 2026-03-28

### Fixed

- System font dropdown now always visible regardless of rasterizer backend
- Fast font discovery: Windows registry scan (~25ms), fc-list on Linux/macOS, directory scan fallback
- UI-thread marshaling for font list population

## [0.10.0] - 2026-03-28

### Added

- CLI `--rasterizer` flag to select backend (freetype, gdi, directwrite)
- CLI `list-rasterizers` command showing available backends and capabilities
- UI rasterizer dropdown with capability-aware option disabling
- Multi-package NuGet publishing — all packages (core, rasterizers, integrations) publish from a single workflow
- Split publish workflow into parallel ubuntu/windows pack jobs for faster CI
- NuGet metadata (readme, tags, authors, URL) for rasterizer packages
- Updated RELEASING.md with multi-package architecture docs
- Comprehensive UI guide for docs site (layout, workflows, shortcuts, all features)
- Docs for `list-rasterizers` CLI command
- Integrations and Rasterizers sections on docs landing page

### Fixed

- Docs site logo now links to site root from any page
- Docs sidebar shows all sections instead of hiding behind section scoping
- CLI tests use `dotnet exec` instead of `dotnet run` — fixes net10.0 test host hang and speeds up tests ~20x

### Changed

- Directory.Build.props defaults IsPackable=false; each package opts in explicitly
- Package READMEs use absolute GitHub URL instead of relative file path
- KniGum uses TargetFrameworks (plural) to fix pack failure
- FnaGum excluded from packing until build issues resolved

## [0.9.6] - 2026-03-28

### Added

- Pluggable rasterizer architecture — IRasterizer, IRasterizerCapabilities, RasterizerFactory, RasterizerBackend enum
- GDI rasterizer backend for BMFont pixel-perfect parity via Win32 P/Invoke (Windows-only)
- GDI parity fixes — TEXTMETRIC metrics, GetKerningPairs kerning, LoadSystemFont support
- DirectWrite rasterizer backend with sizing fixes
- Font sizing and DPI parity verification across all backends
- Super-sampling support across all rasterizer backends
- README for bmfont comparison tools

### Changed

- Channel settings added to the bundled fire comparison config for BMFont64 outline separation

## [0.9.5] - 2026-03-23

### Fixed

- Outline counter-fill: EDT outlines no longer expand into letter counters (holes in e/o/a/H) — uses BFS flood-fill to distinguish exterior vs counter pixels
- Synthetic bold counter bloat: replaced FT_GlyphSlot_Embolden with lighter FT_Outline_Embolden (ppem/36) to preserve counters at large sizes

### Changed

- Renamed reference/gum-forms-cheatsheet.md to REF-07-gum-forms-cheatsheet.md
- Updated REF-09 with synthetic bold/italic/outline rendering findings
- Moved completed plans (phase 76, 76B, docfx) to plan/done/

## [0.9.4] - 2026-03-22

### Fixed

- Publish workflow: add `-f net10.0` to `dotnet publish` for CLI and UI binaries (multi-target projects require explicit framework for self-contained publish)

## [0.9.3] - 2026-03-22

### Added

- GitHub Release workflow with CLI + UI binaries for 5 platforms (win-x64, win-arm64, linux-x64, osx-arm64, osx-x64)
- Manual dispatch trigger for publish workflow (Actions → Run workflow)
- RELEASING.md documenting the full release process
- publish.bat as CLI alternative for tagging releases

### Changed

- Bumped all GitHub Actions to latest versions (checkout v6, setup-dotnet v5, upload/download-artifact v7/v8)
- NuGet license uses PackageLicenseExpression instead of PackageLicenseFile

### Fixed

- CA1416 warnings: added [SupportedOSPlatform("windows")] to Registry-accessing methods
- CI Ubuntu hang: continue-on-error for known .NET test host hang
- NU5033: resolved duplicate license property conflict between Directory.Build.props and csproj

## [0.9.2] - 2026-03-22

### Added

- XML doc comments across core library (95%+ coverage), CLI tool, and UI app
- UI README.md with architecture overview and build instructions
- Namespace-level documentation (8 NamespaceDoc.cs files)
- docfx API reference site with GitHub Pages deployment
- GitHub Actions workflow for automatic doc site builds

### Changed

- Unified versioning: single `<Version>` in Directory.Build.props shared by all projects
- CLI and UI version displays now read from assembly (no more hardcoded versions)
- publish.bat uses wildcard for .nupkg filename

### Fixed

- CI hang on Ubuntu: added `--blame-hang` timeout to dotnet test
- LICENSE copyright updated to "KernSmith contributors"

## [0.9.1] - 2026-03-22

### Changed

- License changed from proprietary to MIT

## [0.9.0] - 2026-03-20

### Added

- Package icon added and wired into NuGet package
- CLI tool now has a Windows application icon
- `BmFont.FromConfig()` -- generate a bitmap font directly from a .bmfc config file
- `BmFontResult.FntText`, `.FntXml`, `.FntBinary` -- convenience properties for in-memory .fnt access
- `BmFontResult.GetPngData()`, `.GetTgaData()`, `.GetDdsData()` -- encode atlas pages to byte arrays
- `BmFontResult.ToBmfc()` -- round-trip config output from a generation result
- `BmFontBuilder.FromConfig()` -- load a .bmfc config as the builder starting point
- `AtlasPage.ToTga()`, `.ToDds()` -- encode individual atlas pages to TGA or DDS format
- `ToFile()` now also writes a .bmfc config file alongside .fnt and atlas pages

### Changed

- Version bumped from 0.8.0 to 0.9.0
- Assets moved to `assets/` folder (icon, favicons, social preview)
- .gitignore updated for generated font files
- License changed from MIT to proprietary
- Benchmark CI workflow changed to manual-only trigger

## [0.8.0] - 2026-03-20

### Added

- BMFont-compatible bitmap font generation from TTF/OTF/WOFF files
- Text, XML, and binary .fnt output formats
- PNG, TGA, and DDS texture atlas output
- Signed Distance Field (SDF) rendering
- Layered glyph effects: outline, gradient, shadow, glow
- Color font support (COLRv0/CPAL, sbix, CBDT)
- Variable font support
- Font subsetting with custom character sets
- Channel packing for multi-font atlas optimization
- Super-sampling for higher quality rasterization
- GPOS kerning pair extraction
- Multi-page atlas support with configurable max texture size
- In-memory pipeline with optional file output
- Fluent builder API for font generation configuration
- CLI tool for batch bitmap font generation
- Extended metadata in .fnt output
- BmFont .fnt reader for loading existing bitmap fonts
- Library: `BmfcConfigReader` and `BmfcConfigWriter` for programmatic .bmfc file handling
- CLI: `init` command to generate .bmfc config files from CLI flags
