using KernSmith.Atlas;
using KernSmith.Font;
using KernSmith.Output;
using KernSmith.Rasterizer;

namespace KernSmith;

/// <summary>
/// All the settings for generating a BMFont. Sensible defaults are provided.
/// </summary>
public class FontGeneratorOptions
{
    /// <summary>Font size in pixels (default 32). Fractional values are supported by FreeType,
    /// StbTrueType, and DirectWrite backends; the GDI backend rounds to the nearest integer.</summary>
    public float Size { get; set; } = 32f;

    /// <summary>Character set to include in the generated font.</summary>
    public CharacterSet Characters { get; set; } = CharacterSet.Ascii;

    /// <summary>If true, requests bold. Uses a native bold face when available, falling back to synthetic emboldening.</summary>
    public bool Bold { get; set; }

    /// <summary>If true, requests italic. Uses a native italic face when available, falling back to synthetic oblique.</summary>
    public bool Italic { get; set; }

    /// <summary>If true, forces synthetic bold even when a native bold face exists.</summary>
    public bool ForceSyntheticBold { get; set; }

    /// <summary>If true, forces synthetic italic even when a native italic face exists.</summary>
    public bool ForceSyntheticItalic { get; set; }

    /// <summary>Anti-aliasing mode. Default is grayscale.</summary>
    public AntiAliasMode AntiAlias { get; set; } = AntiAliasMode.Grayscale;

    /// <summary>
    /// The low-pass filter for <see cref="AntiAliasMode.Lcd"/> output (default
    /// <see cref="KernSmith.LcdFilter.Default"/>, the backend's choice). Honoured by the Native
    /// backend; others ignore it.
    /// </summary>
    public LcdFilter LcdFilter { get; set; }

    /// <summary>
    /// The display's subpixel layout for <see cref="AntiAliasMode.Lcd"/> output (default
    /// <see cref="KernSmith.LcdSubpixelOrder.Rgb"/>). Honoured by the Native backend; others
    /// ignore it.
    /// </summary>
    public LcdSubpixelOrder LcdSubpixelOrder { get; set; }

    /// <summary>
    /// Shortcut to set both MaxTextureWidth and MaxTextureHeight at once.
    /// Reading returns MaxTextureWidth.
    /// </summary>
    public int MaxTextureSize
    {
        get => MaxTextureWidth;
        set { MaxTextureWidth = value; MaxTextureHeight = value; }
    }

    /// <summary>Maximum atlas texture width in pixels (default 1024).</summary>
    public int MaxTextureWidth { get; set; } = 1024;

    /// <summary>Maximum atlas texture height in pixels (default 1024).</summary>
    public int MaxTextureHeight { get; set; } = 1024;

    /// <summary>Padding around each glyph in the atlas.</summary>
    public Padding Padding { get; set; } = new Padding(0, 0, 0, 0);

    /// <summary>Spacing between glyphs in the atlas.</summary>
    public Spacing Spacing { get; set; } = new Spacing(1, 1);

    /// <summary>
    /// Global horizontal advance adjustment (default 0) added to every glyph's xadvance.
    /// Distinct from <see cref="Spacing"/> (inter-glyph atlas spacing). Maps to Hiero's <c>pad.advance.x</c>.
    /// </summary>
    public float AdvanceAdjustX { get; set; }

    /// <summary>
    /// Global vertical advance adjustment (default 0) added to every glyph's yadvance.
    /// Distinct from <see cref="Spacing"/> (inter-glyph atlas spacing). Maps to Hiero's <c>pad.advance.y</c>.
    /// </summary>
    public float AdvanceAdjustY { get; set; }

    /// <summary>Algorithm used for packing glyphs into atlas pages.</summary>
    public PackingAlgorithm PackingAlgorithm { get; set; } = PackingAlgorithm.MaxRects;

    /// <summary>
    /// If true, includes kerning pairs in the output (default true). They come from the font's
    /// GPOS pair kerning; its legacy kern table is used only when GPOS has none.
    /// </summary>
    public bool Kerning { get; set; } = true;

    /// <summary>Outline thickness in pixels. 0 = no outline.</summary>
    public int Outline { get; set; }

    /// <summary>
    /// Corner shape of the outline: <see cref="OutlineShape.Round"/> (default), <see cref="OutlineShape.Square"/>
    /// (8-neighbour) or <see cref="OutlineShape.Plus"/> (4-neighbour). Mostly visible with <see cref="AntiAliasMode.None"/>.
    /// </summary>
    public OutlineShape OutlineShape { get; set; } = OutlineShape.Round;

    /// <summary>
    /// How the outline is drawn: <see cref="KernSmith.OutlineMode.Effect"/> (default), the pipeline's
    /// bitmap outline, or <see cref="KernSmith.OutlineMode.Vector"/>, a stroke of the glyph's
    /// vector outline drawn by a backend that reports
    /// <see cref="Rasterizer.IRasterizerCapabilities.SupportsOutlineStroke"/> (others keep the effect).
    /// </summary>
    public OutlineMode OutlineMode { get; set; } = OutlineMode.Effect;

    /// <summary>Outline color red channel (default 0 = black).</summary>
    public byte OutlineR { get; set; }

    /// <summary>Outline color green channel (default 0 = black).</summary>
    public byte OutlineG { get; set; }

    /// <summary>Outline color blue channel (default 0 = black).</summary>
    public byte OutlineB { get; set; }

    /// <summary>
    /// If true, generates a single-channel signed distance field (SDF) font. Equivalent to
    /// <see cref="SdfMode"/> = <see cref="KernSmith.SdfMode.Sdf"/>, which supersedes it when set.
    /// </summary>
    public bool Sdf { get; set; }

    /// <summary>
    /// The distance field to generate (default <see cref="KernSmith.SdfMode.None"/>). When left at
    /// <see cref="KernSmith.SdfMode.None"/>, <see cref="Sdf"/> decides; see <see cref="EffectiveSdfMode"/>.
    /// <see cref="KernSmith.SdfMode.Msdf"/> and <see cref="KernSmith.SdfMode.Mtsdf"/> produce RGBA
    /// atlases and need a backend that reports <see cref="Rasterizer.IRasterizerCapabilities.SupportsMsdf"/>.
    /// </summary>
    public SdfMode SdfMode { get; set; }

    /// <summary>
    /// The distance field actually generated: <see cref="SdfMode"/> when set, otherwise
    /// <see cref="KernSmith.SdfMode.Sdf"/> if <see cref="Sdf"/> is true, otherwise none.
    /// </summary>
    public SdfMode EffectiveSdfMode =>
        SdfMode != SdfMode.None ? SdfMode : Sdf ? SdfMode.Sdf : SdfMode.None;

    /// <summary>
    /// SDF supersampling scale factor (default 1). Higher values render the distance field
    /// at a larger size for finer precision. Maps to Hiero's <c>DistanceFieldEffect</c> Scale.
    /// </summary>
    public int SdfScale { get; set; } = 1;

    /// <summary>
    /// SDF spread (search radius) in pixels (default 8, matching the FreeType SDF default).
    /// Larger values capture distance information further from the glyph edge.
    /// Maps to Hiero's <c>DistanceFieldEffect</c> Spread.
    /// </summary>
    public float SdfSpread { get; set; } = 8f;

    /// <summary>If true, atlas dimensions are rounded up to powers of two (default true).</summary>
    public bool PowerOfTwo { get; set; } = true;

    /// <summary>Rendering DPI (default 72). 72 DPI is standard for screen rendering.</summary>
    public int Dpi { get; set; } = 72;

    /// <summary>Face index for font collections (TTC/OTC). 0 = first face.</summary>
    public int FaceIndex { get; set; }

    /// <summary>
    /// If true, packs multiple glyphs into separate RGBA channels for smaller textures. Each glyph
    /// must be single-channel, so effects, <see cref="ColorFont"/>, LCD output, a non-default fill
    /// color (<see cref="FillColorR"/> and its siblings) and an RGBA entry in
    /// <see cref="CustomGlyphs"/> are rejected with an <see cref="InvalidOperationException"/>.
    /// <see cref="AntiAliasMode.Lcd"/> is rejected only where the backend really renders it: one
    /// that degrades it to grayscale, a distance field and a bitmap-only face still pack. The fill
    /// and custom glyph rejections do not apply with a custom <see cref="Channels"/> layout or a
    /// <see cref="TargetRegion"/>, which build their page without the channel packer.
    /// </summary>
    public bool ChannelPacking { get; set; }

    /// <summary>If true, renders color font glyphs (COLR/CPAL layers, CBDT/sbix bitmaps, like emoji fonts).</summary>
    public bool ColorFont { get; set; }

    /// <summary>Which CPAL color palette to use for color fonts. 0 = default palette.</summary>
    public int ColorPaletteIndex { get; set; }

    /// <summary>
    /// Variable font axis values, keyed by tag. For example: { "wght", 700 } for bold weight.
    /// A backend that supports variable fonts draws the glyphs at that instance, and the GPOS
    /// kerning is read there too; other backends keep the default instance for both.
    /// </summary>
    public Dictionary<string, float>? VariationAxes { get; set; }

    /// <summary>
    /// Super sampling level (1-4). Higher values render at Nx size then
    /// downscale for smoother edges. 1 = no super sampling. Not applied when the backend
    /// renders <see cref="AntiAliasMode.Lcd"/>: downscaling would average the subpixel pattern
    /// away, so LCD glyphs render at the final size.
    /// </summary>
    public int SuperSampleLevel { get; set; } = 1;

    /// <summary>
    /// Character to show for missing glyphs. Common choices: '?' or '\uFFFD'.
    /// For supplementary plane characters (above U+FFFF), use <see cref="FallbackCodepoint"/> instead.
    /// </summary>
    public char? FallbackCharacter { get; set; }

    /// <summary>
    /// Unicode codepoint to show for missing glyphs. Supports the full Unicode range (U+0000 to U+10FFFF),
    /// including supplementary plane characters that cannot be represented by <see cref="FallbackCharacter"/>.
    /// When both <see cref="FallbackCodepoint"/> and <see cref="FallbackCharacter"/> are set,
    /// <see cref="FallbackCodepoint"/> takes precedence.
    /// </summary>
    public int? FallbackCodepoint { get; set; }

    /// <summary>Texture format for atlas output (PNG, TGA, or DDS). Default is PNG.</summary>
    public TextureFormat TextureFormat { get; set; } = TextureFormat.Png;

    /// <summary>
    /// If true, enables the backend's hinting for crisp small text (how strongly is
    /// <see cref="HintLevel"/>). If false, renders without hinting for smoother curves.
    /// </summary>
    public bool EnableHinting { get; set; } = true;

    /// <summary>
    /// How strongly outlines are fitted to the pixel grid (default <see cref="KernSmith.HintLevel.Default"/>,
    /// the backend's existing behaviour). An explicit level owns hinting: it decides regardless of
    /// <see cref="AntiAlias"/>, and a backend without it renders the nearest lower level it supports.
    /// <see cref="EnableHinting"/> = false with a level other than <see cref="KernSmith.HintLevel.None"/>
    /// or <see cref="KernSmith.HintLevel.Default"/> is contradictory and rejected with an
    /// <see cref="ArgumentException"/> at generation.
    /// </summary>
    public HintLevel HintLevel { get; set; }

    /// <summary>
    /// Folds the hinter's pair collisions into the kerning pairs. A hinter that fits stems to
    /// the pixel grid (<see cref="KernSmith.HintLevel.Normal"/> on Native) keeps every advance
    /// the font's, so a few pairs come out with no white between their inks; the backend
    /// reports those pairs and the <c>.fnt</c> kerning opens them — added to the font's own
    /// pair before the one rounding, a new pair where the font has none, never between two
    /// digits, balanced by closing a pair of the same glyph that has white to spare — while a
    /// renderer that ignores BMFont kerning gets the touching pairs unhinted text has today.
    /// Null (the default) is the backend's choice: Native bakes exactly when it hints at
    /// <c>Normal</c>, which its default hinting is at text sizes; false turns it off, true asks
    /// for it. Needs <see cref="Kerning"/>; a fixed-pitch font is never kerned by it. Only
    /// backends that hint spacing report corrections; the others are unchanged.
    /// </summary>
    public bool? BakeHintingIntoKerning { get; set; }

    /// <summary>
    /// Writes each glyph's unrounded advance and left side bearing — and, where the backend
    /// hinted the glyph and can say, how far hinting moved them — to the extended metadata
    /// (<see cref="Output.Model.ExtendedMetadata.FractionalMetrics"/>: text <c>kernsmithchar</c>
    /// lines, XML <c>&lt;char&gt;</c> children of <c>&lt;kernsmith&gt;</c>, binary block 6
    /// <c>chars</c>), in output pixels at 1/64 px, for renderers that position glyphs
    /// fractionally: BMFont's integer <c>xadvance</c> drifts a line of text by up to a pixel
    /// per few characters against the font's own spacing. Default false, so default output is
    /// unchanged. Native and FreeType report their own values; the other backends get the
    /// font's design advance and bearing at the size, with no hinting deltas. Standard BMFont
    /// readers ignore the extra lines.
    /// </summary>
    public bool FractionalMetrics { get; set; }

    /// <summary>
    /// Gamma correction of grayscale coverage, on the FreeType and Native backends (default 1.8,
    /// matching Hiero, which leaves coverage unchanged). Not applied to bilevel, LCD, distance-field
    /// or color output. Maps to Hiero's <c>font.gamma</c>.
    /// </summary>
    public float Gamma { get; set; } = 1.8f;

    /// <summary>
    /// If true, picks the smallest power-of-two texture that fits all glyphs.
    /// MaxTextureWidth/MaxTextureHeight remain an upper bound (the chosen size is capped to them).
    /// </summary>
    public bool AutofitTexture { get; set; }

    /// <summary>
    /// If true, every glyph cell spans the whole line, as BMFont's <c>useFixedHeight</c> does:
    /// <c>yoffset</c> 0 and <c>height</c> = <c>lineHeight</c> for every char, with the baseline at
    /// row <c>base</c> of every cell. A glyph reaching above or below the line box grows every
    /// cell to cover it (the same top and height for all).
    /// </summary>
    public bool EqualizeCellHeights { get; set; }

    /// <summary>
    /// If true, zeroes out all xoffset/yoffset values. Useful for monospace or grid-based rendering.
    /// </summary>
    public bool ForceOffsetsToZero { get; set; }

    /// <summary>
    /// Per-channel control over what goes into each RGBA channel (glyph, outline, both, zero, or one).
    /// </summary>
    public ChannelConfig? Channels { get; set; }

    /// <summary>
    /// Vertical height scaling. 100 = normal, 150 = 50% taller, 75 = 25% shorter.
    /// </summary>
    public int HeightPercent { get; set; } = 100;

    /// <summary>
    /// Synthetic condensed/expanded width as a percentage (default 100; 10 to 1000): 80 draws every
    /// glyph, its advance and kerning 20% narrower. Applied to the outline before rasterizing, so it
    /// needs a backend that reports <see cref="Rasterizer.IRasterizerCapabilities.SupportsWidthScale"/>;
    /// any other value on another backend throws <see cref="NotSupportedException"/>.
    /// </summary>
    public int WidthPercent { get; set; } = 100;

    /// <summary>
    /// Slant of synthetic italic, in degrees from vertical; positive leans right (default 12, -60
    /// to 60). Only used when synthetic italic is applied (<see cref="Italic"/> on a font that is
    /// not already italic, or <see cref="ForceSyntheticItalic"/>). A value other than 12 needs a
    /// backend that reports <see cref="Rasterizer.IRasterizerCapabilities.SupportsItalicAngle"/>;
    /// other backends throw <see cref="NotSupportedException"/> rather than slant by their own angle.
    /// </summary>
    public float ItalicAngle { get; set; } = 12f;

    /// <summary>
    /// Custom glyph images keyed by character code. These replace or add glyphs.
    /// You must supply raw pixel data (not encoded PNG/etc).
    /// </summary>
    public Dictionary<int, CustomGlyph>? CustomGlyphs { get; set; }

    /// <summary>
    /// If true, scales the font so the tallest character exactly matches the requested pixel size.
    /// </summary>
    public bool MatchCharHeight { get; set; }

    /// <summary>
    /// Base glyph fill color red channel (default 255 = white). Any non-default fill color (red,
    /// green, blue or alpha) throws <see cref="InvalidOperationException"/> with
    /// <see cref="ChannelPacking"/> when glyphs reach the channel packer, and over real LCD glyphs,
    /// whose RGB is subpixel coverage. It is allowed where <see cref="AntiAliasMode.Lcd"/> produces
    /// no LCD pixels (a backend that degrades it to grayscale, a distance field, a bitmap-only
    /// face, color and custom glyphs) and is unused under a gradient.
    /// </summary>
    public byte FillColorR { get; set; } = 255;

    /// <summary>Base glyph fill color green channel (default 255 = white). See <see cref="FillColorR"/>.</summary>
    public byte FillColorG { get; set; } = 255;

    /// <summary>Base glyph fill color blue channel (default 255 = white). See <see cref="FillColorR"/>.</summary>
    public byte FillColorB { get; set; } = 255;

    /// <summary>Base glyph fill color alpha channel (default 255 = opaque). See <see cref="FillColorR"/>.
    /// Hiero's ColorEffect stores only RGB, so this defaults to 255 on import.</summary>
    public byte FillColorA { get; set; } = 255;

    /// <summary>Gradient start (top) color red channel.</summary>
    public byte? GradientStartR { get; set; }

    /// <summary>Gradient start (top) color green channel.</summary>
    public byte? GradientStartG { get; set; }

    /// <summary>Gradient start (top) color blue channel.</summary>
    public byte? GradientStartB { get; set; }

    /// <summary>Gradient end (bottom) color red channel.</summary>
    public byte? GradientEndR { get; set; }

    /// <summary>Gradient end (bottom) color green channel.</summary>
    public byte? GradientEndG { get; set; }

    /// <summary>Gradient end (bottom) color blue channel.</summary>
    public byte? GradientEndB { get; set; }

    /// <summary>Gradient angle in degrees (default 90 = top-to-bottom).</summary>
    public float GradientAngle { get; set; } = 90f;

    /// <summary>Gradient midpoint bias (0.0 to 1.0, default 0.5).</summary>
    public float GradientMidpoint { get; set; } = 0.5f;

    /// <summary>
    /// Gradient positional offset (default 0). Shifts the gradient along its axis.
    /// Composes with <see cref="GradientAngle"/>/<see cref="GradientMidpoint"/>. Maps to Hiero's <c>GradientEffect</c> Offset.
    /// </summary>
    public float GradientOffset { get; set; }

    /// <summary>
    /// Gradient scale factor (default 1). Stretches or compresses the gradient along its axis.
    /// Composes with <see cref="GradientAngle"/>/<see cref="GradientMidpoint"/>. Maps to Hiero's <c>GradientEffect</c> Scale.
    /// </summary>
    public float GradientScale { get; set; } = 1f;

    /// <summary>
    /// If true, the gradient repeats (cycles) instead of clamping at its ends (default false).
    /// Maps to Hiero's <c>GradientEffect</c> Cyclic.
    /// </summary>
    public bool GradientCyclic { get; set; }

    /// <summary>True if gradient start and end colors are both set.</summary>
    internal bool HasGradient => GradientStartR.HasValue && GradientEndR.HasValue;

    /// <summary>Shadow horizontal offset in pixels (positive = right).</summary>
    public int ShadowOffsetX { get; set; }

    /// <summary>Shadow vertical offset in pixels (positive = down).</summary>
    public int ShadowOffsetY { get; set; }

    /// <summary>Shadow color red channel.</summary>
    public byte ShadowR { get; set; }

    /// <summary>Shadow color green channel.</summary>
    public byte ShadowG { get; set; }

    /// <summary>Shadow color blue channel.</summary>
    public byte ShadowB { get; set; }

    /// <summary>Shadow opacity (0.0 to 1.0, default 1.0).</summary>
    public float ShadowOpacity { get; set; } = 1.0f;

    /// <summary>Shadow blur radius. 0 = hard shadow.</summary>
    public int ShadowBlur { get; set; }

    /// <summary>
    /// Shadow blur kernel size (default 0 = no kernel blur). Maps to Hiero's <c>ShadowEffect</c> "Blur kernel size".
    /// Additive to the legacy <see cref="ShadowBlur"/> radius for finer two-parameter control.
    /// </summary>
    public int ShadowBlurKernelSize { get; set; }

    /// <summary>
    /// Number of shadow blur passes (default 1). Maps to Hiero's <c>ShadowEffect</c> "Blur passes".
    /// More passes produce a softer, wider blur.
    /// </summary>
    public int ShadowBlurPasses { get; set; } = 1;

    /// <summary>When true, shadow uses a hard (binarized) silhouette instead of the antialiased glyph alpha.</summary>
    public bool HardShadow { get; set; }

    /// <summary>True if any shadow offset or blur is set.</summary>
    internal bool HasShadow => ShadowOffsetX != 0 || ShadowOffsetY != 0 || ShadowBlur > 0;

    /// <summary>
    /// Expected packing efficiency (0.50 to 0.99). Lower values waste more space but
    /// reduce the chance of needing multiple atlas pages. Default 0.90.
    /// </summary>
    internal float PackingEfficiencyHint { get; set; } = 0.90f;

    /// <summary>
    /// Custom font reader. When null, uses the built-in TTF parser. A custom reader is not told
    /// the <see cref="VariationAxes"/>, so the kerning it returns is used as it is: only the
    /// built-in parser reads a variable font's kerning at the selected instance.
    /// </summary>
    public IFontReader? FontReader { get; set; }

    /// <summary>Custom rasterizer. When null, uses FreeType.</summary>
    public IRasterizer? Rasterizer { get; set; }

    /// <summary>Which rasterizer backend to use when Rasterizer is not set. Default is FreeType.</summary>
    public RasterizerBackend Backend { get; set; } = RasterizerBackend.FreeType;

    /// <summary>Custom atlas packer. When null, uses the PackingAlgorithm setting.
    /// Incremental sessions (<see cref="BmFont.BeginIncremental(byte[], FontGeneratorOptions?, AdditionOverflowPolicy, IncrementalAtlas?)"/>) ignore a custom packer
    /// and always use MaxRects for additions.</summary>
    public IAtlasPacker? Packer { get; set; }

    /// <summary>Custom atlas encoder. When null, uses the TextureFormat setting.</summary>
    public IAtlasEncoder? AtlasEncoder { get; set; }

    /// <summary>Extra post-processors to run on each glyph after rasterization.</summary>
    public IReadOnlyList<IGlyphPostProcessor>? PostProcessors { get; set; }

    /// <summary>If true, records how long each pipeline stage takes. Check BmFontResult.Metrics for results.</summary>
    public bool CollectMetrics { get; set; }

    /// <summary>Atlas size constraints (force square, force power-of-two, fixed width).</summary>
    public AtlasSizeConstraints? SizeConstraints { get; set; }

    /// <summary>
    /// When set, renders glyphs into a region of an existing PNG image. Not supported together
    /// with <see cref="Variants"/> or a non-default <see cref="Channels"/> configuration.
    /// </summary>
    public AtlasTargetRegion? TargetRegion { get; set; }

    /// <summary>
    /// Additional character-set renderings (e.g. a dropshadow silhouette) generated alongside
    /// the primary font. Not supported together with <see cref="TargetRegion"/>. See
    /// <see cref="AtlasVariant"/> and phase-181 plan doc (issue #175).
    /// </summary>
    public IReadOnlyList<AtlasVariant>? Variants { get; set; }
}
