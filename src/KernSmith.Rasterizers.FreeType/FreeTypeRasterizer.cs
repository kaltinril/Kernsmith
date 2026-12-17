using System.Runtime.InteropServices;
using KernSmith.Font;
using KernSmith.Font.Models;
using KernSmith.Font.Tables;
using KernSmith.Rasterizer;
using FreeTypeSharp;

namespace KernSmith.Rasterizers.FreeType;

/// <summary>
/// FreeType-based rasterizer backend, wrapping the native FreeType library via FreeTypeSharp.
/// Cross-platform (requires the native FreeType dependency) and the most fully featured backend:
/// supports color fonts (CPAL/COLR), variable fonts, SDF generation and synthetic bold/italic,
/// across all anti-alias modes. It does not stroke outlines: <see cref="OutlineMode.Vector"/>
/// falls back to core's bitmap outline effect.
/// </summary>
public sealed class FreeTypeRasterizer : IRasterizer
{
    private static readonly IRasterizerCapabilities FreeTypeCapabilitiesInstance = new FreeTypeCapabilities();

    /// <inheritdoc />
    public IRasterizerCapabilities Capabilities => FreeTypeCapabilitiesInstance;

    private FreeTypeLibrary? _library;
    private GCHandle _pinnedFontData;
    private unsafe FT_FaceRec_* _face;
    private bool _symbolCharmap;
    private bool _disposed;

    /// <summary>
    /// Stored variation axis coordinates (FT_Fixed 16.16 values) to re-apply after FT_Set_Char_Size,
    /// which can reset variation state in some FreeType builds.
    /// </summary>
    private nint[]? _variationCoords;

    private float _lastSetSize;
    private int _lastSetDpi;
    private uint _lastSetSdfSpread;
    private ushort _paletteIndex;

    /// <inheritdoc />
    public unsafe void LoadFont(ReadOnlyMemory<byte> fontData, int faceIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            _library = new FreeTypeLibrary();

            // Pin a copy of the font data so FreeType can access it for the lifetime of the face.
            var fontBytes = fontData.ToArray();
            _pinnedFontData = GCHandle.Alloc(fontBytes, GCHandleType.Pinned);

            FT_FaceRec_* face;
            var error = FT.FT_New_Memory_Face(
                _library.Native,
                (byte*)_pinnedFontData.AddrOfPinnedObject(),
                (IntPtr)fontBytes.Length,
                (IntPtr)faceIndex,
                &face);

            if (error != FT_Error.FT_Err_Ok)
                throw new FreeTypeException(error);

            _face = face;

            // A font with only a Windows symbol cmap (3,0) maps its glyphs at U+F020-U+F0FF;
            // FreeType leaves no charmap selected for it, so pick the symbol one. Low codes
            // reach the same glyphs through GlyphIndex, as core's cmap parse exposes them.
            _symbolCharmap = FreeTypeNative.FT_Select_Charmap(face, FreeTypeNative.FT_ENCODING_UNICODE) != FT_Error.FT_Err_Ok
                && FreeTypeNative.FT_Select_Charmap(face, FreeTypeNative.FT_ENCODING_MS_SYMBOL) == FT_Error.FT_Err_Ok;

            _lastSetSize = 0f;
            _lastSetDpi = 0;
            _lastSetSdfSpread = 0;
        }
        catch (Exception ex) when (ex is not FontParsingException and not ObjectDisposedException)
        {
            throw new FontParsingException($"Failed to load font: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The glyph for a codepoint: through the selected charmap, and for a symbol font also
    /// through its U+F0xx code (<see cref="SymbolEncoding.ToSymbolCode"/>, BMFont's SYMBOL charset).
    /// </summary>
    private unsafe uint GlyphIndex(int codepoint)
    {
        var index = FT.FT_Get_Char_Index(_face, (UIntPtr)codepoint);
        if (index == 0 && _symbolCharmap && SymbolEncoding.ToSymbolCode(codepoint) is { } symbolCode)
            index = FT.FT_Get_Char_Index(_face, (UIntPtr)symbolCode);
        return index;
    }

    /// <summary>
    /// True when the glyph loads with <c>FT_LOAD_NO_HINTING</c>: hinting switched off, or an
    /// explicit <see cref="HintLevel.None"/>. Every other level (the pipeline only sends
    /// <see cref="HintLevel.Full"/>, this backend's default engine selection, or
    /// <see cref="HintLevel.Default"/>) keeps the default load flags.
    /// </summary>
    private static bool Unhinted(RasterOptions options) =>
        !options.EnableHinting || options.HintLevel == HintLevel.None;

    /// <summary>
    /// True when the glyph loads with <c>FT_LOAD_TARGET_LIGHT</c>: a hinted request at
    /// <see cref="HintLevel.Light"/>, or at <see cref="HintLevel.Default"/> with
    /// <see cref="AntiAliasMode.Light"/>. Light hinting is a load target, not a render mode
    /// (<c>FT_RENDER_MODE_LIGHT</c> gives the coverage <c>FT_RENDER_MODE_NORMAL</c> does), so the
    /// target has to be set here. An explicit <see cref="HintLevel.Full"/> keeps the default
    /// target whatever the anti-alias mode. <see cref="RasterizeGlyph"/> and
    /// <see cref="GetGlyphMetrics"/> must agree on it or the metrics describe another outline.
    /// </summary>
    private static bool LightHinted(RasterOptions options) =>
        !Unhinted(options)
        && (options.HintLevel == HintLevel.Light
            || (options.HintLevel == HintLevel.Default && options.AntiAlias == AntiAliasMode.Light));

    /// <summary>
    /// True when the glyph gets synthetic bold: bold was asked for and the face is not already
    /// bold (<c>FT_STYLE_FLAG_BOLD</c>), unless <see cref="RasterOptions.ForceSyntheticBold"/>.
    /// This matches GDI: requesting bold on an already-bold face adds no emboldening.
    /// </summary>
    private unsafe bool SyntheticBold(RasterOptions options) =>
        options.Bold && (options.ForceSyntheticBold || (_face->style_flags & FreeTypeNative.FT_STYLE_FLAG_BOLD) == 0);

    /// <summary>
    /// True when the glyph gets synthetic italic: italic was asked for and the face is not
    /// already italic (<c>FT_STYLE_FLAG_ITALIC</c>), unless <see cref="RasterOptions.ForceSyntheticItalic"/>.
    /// </summary>
    private unsafe bool SyntheticItalic(RasterOptions options) =>
        options.Italic && (options.ForceSyntheticItalic || (_face->style_flags & FreeTypeNative.FT_STYLE_FLAG_ITALIC) == 0);

    /// <summary>
    /// Selects a color palette by index for CPAL-based color fonts.
    /// Must be called after <see cref="LoadFont"/> and before rasterization.
    /// </summary>
    /// <param name="paletteIndex">Zero-based palette index.</param>
    /// <exception cref="ArgumentOutOfRangeException">If the font has no palette at <paramref name="paletteIndex"/>.</exception>
    public unsafe void SelectColorPalette(int paletteIndex)
    {
        if (_face == null)
            throw new InvalidOperationException("Font not loaded. Call LoadFont first.");

        // FreeType answers Invalid_Argument for an index past the CPAL palettes (or no CPAL at
        // all); report it as the out-of-range option it is, like the Native rasterizer does.
        var error = paletteIndex is < 0 or > ushort.MaxValue
            ? FT_Error.FT_Err_Invalid_Argument
            : FreeTypeNative.FT_Palette_Select(_face, (ushort)paletteIndex, IntPtr.Zero);
        if (error == FT_Error.FT_Err_Invalid_Argument)
            throw new ArgumentOutOfRangeException(nameof(paletteIndex), paletteIndex,
                "The font has no color palette at this index (palettes are indexed from 0).");
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        _paletteIndex = (ushort)paletteIndex;
    }

    /// <summary>
    /// Applies variation axis coordinates to the loaded face for variable fonts.
    /// Must be called after <see cref="LoadFont"/> and before rasterization.
    /// </summary>
    /// <param name="fvarAxes">The axes defined in the font's fvar table, in order.</param>
    /// <param name="userAxes">User-specified axis tag/value pairs (e.g., "wght" = 700).</param>
    public unsafe void SetVariationAxes(
        IReadOnlyList<VariationAxis> fvarAxes,
        Dictionary<string, float> userAxes)
    {
        if (_face == null)
            throw new InvalidOperationException("Font not loaded. Call LoadFont first.");

        if (fvarAxes.Count == 0)
            return;

        // Build the coordinate array in fvar axis order.
        // Axes not specified by the user get their default value.
        // FT_Fixed is a 16.16 fixed-point C long, pointer-sized in the bundled FreeType (as
        // FreeTypeSharp's own FT_F26Dot6 parameters are): an int array is read in pairs and
        // throws every axis to an extreme.
        var numAxes = fvarAxes.Count;
        var coordsArray = new nint[numAxes];

        for (var i = 0; i < numAxes; i++)
        {
            var axis = fvarAxes[i];
            var value = userAxes.TryGetValue(axis.Tag, out var userValue)
                ? userValue
                : axis.DefaultValue;

            // Clamp to the axis range.
            value = Math.Clamp(value, axis.MinValue, axis.MaxValue);

            coordsArray[i] = (int)(value * 65536.0f);
        }

        // Store the coordinates so they can be re-applied after FT_Set_Char_Size,
        // which resets variation state in some FreeType builds.
        _variationCoords = coordsArray;

        fixed (nint* coords = coordsArray)
        {
            var error = FreeTypeNative.FT_Set_Var_Design_Coordinates(
                _face, (uint)numAxes, coords);

            if (error != FT_Error.FT_Err_Ok)
                throw new FreeTypeException(error);
        }
    }

    /// <inheritdoc />
    public unsafe RasterizedGlyph? RasterizeGlyph(int codepoint, RasterOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_face == null || _library == null)
            throw new InvalidOperationException("Font not loaded. Call LoadFont first.");

        EnsureCharSize(options.Size, options.Dpi);

        // Get glyph index for the codepoint.
        var glyphIndex = GlyphIndex(codepoint);
        if (glyphIndex == 0)
            return null; // Missing glyph

        var slot = LoadStyledGlyph(glyphIndex, options);

        // Read before the layers below reload the slot.
        var styledAdvance = (long)slot->metrics.horiAdvance;
        var styledBearing = (long)slot->metrics.horiBearingX;
        if (RenderStyledColorLayers(glyphIndex, options) is { } layers)
        {
            PremultipliedBgraToStraightRgba(layers.Pixels);
            return new RasterizedGlyph
            {
                Codepoint = codepoint,
                GlyphIndex = (int)glyphIndex,
                BitmapData = layers.Pixels,
                Width = layers.Width,
                Height = layers.Height,
                Pitch = layers.Width * 4,
                Metrics = new GlyphMetrics(layers.Left, layers.Top, F26Dot6ToRounded((IntPtr)styledAdvance), layers.Width, layers.Height),
                Format = PixelFormat.Rgba32,
                Fractional = options.FractionalMetrics
                    ? FractionalMetricsFor(glyphIndex, options, styledAdvance, styledBearing)
                    : null,
            };
        }

        // Configure the SDF renderer's spread (search radius) before rendering.
        // The FreeType "sdf" module default is 8, so the default option value reproduces
        // current output exactly. Values are clamped to FreeType's valid range (2..32).
        if (options.Sdf)
            EnsureSdfSpread(options.SdfSpread);

        var renderMode = RenderModeFor(options);
        var blankOutline = IsBlankOutline(slot);

        // Render the glyph to bitmap. Skip rendering for bitmap-only glyphs
        // (e.g., CBDT/CBLC color emoji) that are already rasterized after FT_Load_Glyph.
        if (slot->format != FT_Glyph_Format_.FT_GLYPH_FORMAT_BITMAP)
        {
            var error = FT.FT_Render_Glyph(slot, renderMode);
            if (error != FT_Error.FT_Err_Ok)
                throw new FreeTypeException(error);
        }

        ref var bitmap = ref slot->bitmap;
        var bitmapWidth = (int)bitmap.width;
        var bitmapHeight = (int)bitmap.rows;
        var pitch = bitmap.pitch;

        // Use bitmap_left/bitmap_top for bearing — these are the actual pixel-snapped
        // positions after hinting, unlike slot->metrics which are outline metrics in
        // 26.6 fixed-point that don't reflect grid-fitting adjustments. This matters
        // most at small font sizes where hinting shifts glyphs by 1-2 pixels.
        ref var metrics = ref slot->metrics;
        var bearingX = slot->bitmap_left;
        var bearingY = slot->bitmap_top;

        // FreeType presets a 1x1 mono bitmap for an empty outline; a blank glyph has no box.
        if (blankOutline && bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_MONO)
        {
            bitmapWidth = 0;
            bitmapHeight = 0;
            pitch = 0;
            bearingX = 0;
            bearingY = 0;
        }

        // Copy bitmap data.
        byte[] bitmapData;
        if (bitmapWidth == 0 || bitmapHeight == 0)
        {
            // Zero-size glyph (e.g., space character).
            bitmapData = Array.Empty<byte>();
        }
        else
        {
            var absPitch = Math.Abs(pitch);
            bitmapData = new byte[absPitch * bitmapHeight];
            var src = (IntPtr)bitmap.buffer;
            for (var row = 0; row < bitmapHeight; row++)
            {
                Marshal.Copy(src + row * pitch, bitmapData, row * absPitch, absPitch);
            }
        }

        // Unpack 1bpp mono bitmap to 8bpp grayscale when anti-alias is off.
        if (bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_MONO && bitmapData.Length > 0)
        {
            var unpacked = new byte[bitmapWidth * bitmapHeight];
            var absPitch = Math.Abs(pitch);
            for (var row = 0; row < bitmapHeight; row++)
            {
                for (var col = 0; col < bitmapWidth; col++)
                {
                    var byteIndex = row * absPitch + col / 8;
                    var bitIndex = 7 - (col % 8); // MSB-first
                    unpacked[row * bitmapWidth + col] = (bitmapData[byteIndex] & (1 << bitIndex)) != 0
                        ? (byte)255
                        : (byte)0;
                }
            }
            bitmapData = unpacked;
            pitch = bitmapWidth;
        }

        // An LCD bitmap holds three subpixel bytes (R, G, B) per pixel, so bitmap.width counts
        // subpixels. Repack it as Rgba32 at the real pixel width, alpha = the strongest subpixel.
        // FreeType pads even an empty outline's LCD box sideways; with no rows that is a blank
        // glyph, reported as the same empty grayscale glyph the other modes give.
        var isLcd = bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_LCD && bitmapData.Length > 0;
        if (isLcd)
        {
            bitmapWidth /= 3;
            bitmapData = LcdSubpixelsToRgba(bitmapData, Math.Abs(pitch), bitmapWidth, bitmapHeight);
            pitch = bitmapWidth * 4;
        }
        else if (bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_LCD)
        {
            bitmapWidth = 0;
            bitmapHeight = 0;
            pitch = 0;
            bearingX = 0;
            bearingY = 0;
        }

        var glyphMetrics = new GlyphMetrics(
            BearingX: bearingX,
            BearingY: bearingY,
            Advance: F26Dot6ToRounded(metrics.horiAdvance),
            Width: bitmapWidth,
            Height: bitmapHeight);

        // Apply gamma correction to grayscale coverage values.
        // Semantics: Gamma is normalized so the default (1.8, matching Hiero's font.gamma)
        // is the no-op baseline. The current/main behavior applies NO gamma, so we treat
        // 1.8 as identity by raising normalized coverage to the power (1.8 / Gamma).
        //   Gamma == 1.8 -> exponent 1.0 -> identity (loop skipped, byte-identical output)
        //   Gamma  > 1.8 -> exponent < 1 -> brighter/heavier coverage
        //   Gamma  < 1.8 -> exponent > 1 -> darker/lighter coverage
        // Only applied to single-channel grayscale coverage (not MONO 0/255 output, not
        // color BGRA glyphs, and not SDF distance fields, where remapping would corrupt
        // the encoded distances).
        if (!options.Sdf
            && bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_GRAY
            && bitmapData.Length > 0)
        {
            ApplyGamma(bitmapData, options.Gamma);
        }

        // FreeType's color bitmaps are premultiplied BGRA; Rgba32 glyphs are straight-alpha RGBA
        // everywhere downstream, so swap the channel order and un-premultiply.
        if (bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_BGRA)
            PremultipliedBgraToStraightRgba(bitmapData);

        // Determine pixel format based on the FreeType pixel mode.
        var format = bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_BGRA || isLcd
            ? PixelFormat.Rgba32
            : PixelFormat.Grayscale8;

        // The slot's 26.6 metrics are read before the unhinted probe below reloads the slot.
        var fractional = options.FractionalMetrics
            ? FractionalMetricsFor(glyphIndex, options, (long)metrics.horiAdvance, (long)metrics.horiBearingX)
            : (FractionalGlyphMetrics?)null;

        return new RasterizedGlyph
        {
            Codepoint = codepoint,
            GlyphIndex = (int)glyphIndex,
            BitmapData = bitmapData,
            Width = bitmapWidth,
            Height = bitmapHeight,
            Pitch = Math.Abs(pitch),
            Metrics = glyphMetrics,
            Format = format,
            Fractional = fractional,
        };
    }

    /// <summary>True for a loaded outline glyph with no points, such as a space.</summary>
    private static unsafe bool IsBlankOutline(FT_GlyphSlotRec_* slot) =>
        slot->format == FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE && slot->outline.n_points == 0;

    /// <summary>
    /// The FreeType render mode for <paramref name="options"/>. FT_RENDER_MODE_SDF produces an
    /// 8-bit bitmap where 128 = on the glyph edge, >128 = inside, &lt;128 = outside, padded by the
    /// spread; SDF takes priority over the anti-alias setting since its output is inherently smooth.
    /// </summary>
    private static FT_Render_Mode_ RenderModeFor(RasterOptions options) => options.Sdf
        ? FT_Render_Mode_.FT_RENDER_MODE_SDF
        : options.AntiAlias switch
        {
            AntiAliasMode.None => FT_Render_Mode_.FT_RENDER_MODE_MONO,
            AntiAliasMode.Light => FT_Render_Mode_.FT_RENDER_MODE_LIGHT,
            AntiAliasMode.Lcd => FT_Render_Mode_.FT_RENDER_MODE_LCD,
            _ => FT_Render_Mode_.FT_RENDER_MODE_NORMAL
        };

    /// <summary>
    /// Loads a glyph into the face's slot with the load flags <paramref name="options"/> call for
    /// and applies synthetic bold and italic. <see cref="RasterizeGlyph"/> and
    /// <see cref="GetGlyphMetrics"/> both load through here so they see the same outline.
    /// </summary>
    private unsafe FT_GlyphSlotRec_* LoadStyledGlyph(uint glyphIndex, RasterOptions options, bool loadColor = true)
    {
        // An OT-SVG glyph has no renderer here, so it loads as its COLR layers, bitmap or outline.
        var loadFlags = options.ColorFont && loadColor
            ? (FT_LOAD)(FreeTypeNative.FT_LOAD_COLOR | FreeTypeNative.FT_LOAD_NO_SVG)
            : FT_LOAD.FT_LOAD_DEFAULT;

        // One hinting target at most (they share a bit field): light hinting when asked for it;
        // otherwise, when rendering mono, tell the hinter to optimize for 1-bit output — without
        // this, hinting targets grayscale, which places strokes poorly for a monochrome render.
        if (LightHinted(options))
            loadFlags |= (FT_LOAD)FreeTypeNative.FT_LOAD_TARGET_LIGHT;
        else if (options.AntiAlias == AntiAliasMode.None && !options.Sdf)
            loadFlags |= (FT_LOAD)FreeTypeNative.FT_LOAD_TARGET_MONO;

        if (Unhinted(options))
            loadFlags |= (FT_LOAD)FreeTypeNative.FT_LOAD_NO_HINTING;

        var error = FT.FT_Load_Glyph(_face, glyphIndex, loadFlags);
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        var slot = _face->glyph;

        if (SyntheticBold(options))
        {
            EmboldenGlyph(slot, _face);
        }

        if (SyntheticItalic(options))
        {
            FT.FT_GlyphSlot_Oblique(slot);
        }

        return slot;
    }

    /// <summary>A composed color glyph: premultiplied BGRA, placed by its top-left pixel.</summary>
    private readonly record struct ColorLayerBitmap(byte[] Pixels, int Left, int Top, int Width, int Height);

    /// <summary>The largest composed color bitmap, in pixels; anything larger is left to FreeType.</summary>
    private const long MaxColorLayerPixels = 16384L * 16384L;

    /// <summary>
    /// Draws a <c>COLR</c> version 0 glyph that FreeType's own path cannot: one with synthetic
    /// bold or italic, or a bilevel one. Returns null when the request is neither or the glyph
    /// has no usable layers (the slot then holds <paramref name="glyphIndex"/> again).
    /// FT_Render_Glyph reloads each layer itself, which discards a style applied to the slot, and
    /// its blend reads a 1-bit layer as 8-bit coverage, so these layers are loaded, styled,
    /// rendered and blended here.
    /// </summary>
    /// <remarks>
    /// INVARIANT: the blend is FreeType's <c>tt_face_colr_blend_layer</c> arithmetic (truncating
    /// divisions, source-over on premultiplied BGRA, foreground black, or white on a palette
    /// flagged for dark backgrounds), so glyphs drawn here and by FreeType match in tone.
    /// </remarks>
    private unsafe ColorLayerBitmap? RenderStyledColorLayers(uint glyphIndex, RasterOptions options)
    {
        if (!options.ColorFont)
            return null;

        var syntheticBold = SyntheticBold(options);
        var syntheticItalic = SyntheticItalic(options);
        var bilevel = options.AntiAlias == AntiAliasMode.None && !options.Sdf;
        if (!syntheticBold && !syntheticItalic && !bilevel)
            return null;

        var records = new List<(uint Glyph, uint Color)>();
        var iterator = default(FreeTypeNative.FT_LayerIterator);
        while (FreeTypeNative.FT_Get_Color_Glyph_Layer(_face, glyphIndex, out var layerGlyph, out var layerColor, ref iterator))
            records.Add((layerGlyph, layerColor));
        if (records.Count == 0)
            return null;

        byte* palette = null;
        FreeTypeNative.FT_Palette_Data paletteData;
        if (FreeTypeNative.FT_Palette_Select(_face, _paletteIndex, (IntPtr)(&palette)) != FT_Error.FT_Err_Ok
            || FreeTypeNative.FT_Palette_Data_Get(_face, &paletteData) != FT_Error.FT_Err_Ok
            || palette == null)
            return null;

        foreach (var (_, color) in records)
        {
            if (color != 0xFFFF && color >= paletteData.num_palette_entries)
                return null;
        }

        var forDarkBackground = paletteData.palette_flags != null
            && _paletteIndex < paletteData.num_palettes
            && (paletteData.palette_flags[_paletteIndex] & FreeTypeNative.FT_PALETTE_FOR_DARK_BACKGROUND) != 0;

        var renderMode = bilevel
            ? FT_Render_Mode_.FT_RENDER_MODE_MONO
            : FT_Render_Mode_.FT_RENDER_MODE_NORMAL;

        var rendered = new List<(byte[] Coverage, int Left, int Top, int Width, int Height, uint Color)>(records.Count);
        int left = int.MaxValue, top = int.MinValue, right = int.MinValue, bottom = int.MaxValue;
        try
        {
            foreach (var (glyph, color) in records)
            {
                var slot = LoadStyledGlyph(glyph, options, loadColor: false);

                // FreeType presets a 1x1 mono bitmap for an empty outline; a blank layer has no box.
                if (bilevel && IsBlankOutline(slot))
                    continue;

                if (slot->format != FT_Glyph_Format_.FT_GLYPH_FORMAT_BITMAP)
                {
                    var error = FT.FT_Render_Glyph(slot, renderMode);
                    if (error != FT_Error.FT_Err_Ok)
                        throw new FreeTypeException(error);
                }

                // An empty layer still widens the box to its origin, as FreeType's own blend does.
                var width = (int)slot->bitmap.width;
                var height = (int)slot->bitmap.rows;
                left = Math.Min(left, slot->bitmap_left);
                top = Math.Max(top, slot->bitmap_top);
                right = Math.Max(right, slot->bitmap_left + width);
                bottom = Math.Min(bottom, slot->bitmap_top - height);
                if (width > 0 && height > 0)
                    rendered.Add((LayerCoverage(slot), slot->bitmap_left, slot->bitmap_top, width, height, color));
            }
        }
        catch (FreeTypeException)
        {
            LoadStyledGlyph(glyphIndex, options);
            return null;
        }

        if (rendered.Count == 0)
            return new ColorLayerBitmap(Array.Empty<byte>(), 0, 0, 0, 0);

        var boxWidth = right - left;
        var boxHeight = top - bottom;
        if ((long)boxWidth * boxHeight > MaxColorLayerPixels)
        {
            LoadStyledGlyph(glyphIndex, options);
            return null;
        }

        var pixels = new byte[boxWidth * boxHeight * 4];
        foreach (var layer in rendered)
        {
            int b, g, r, alpha;
            if (layer.Color == 0xFFFF)
            {
                b = g = r = forDarkBackground ? 255 : 0;
                alpha = 255;
            }
            else
            {
                var entry = palette + layer.Color * 4; // FT_Color: blue, green, red, alpha
                (b, g, r, alpha) = (entry[0], entry[1], entry[2], entry[3]);
            }

            for (var y = 0; y < layer.Height; y++)
            {
                var dst = ((top - layer.Top + y) * boxWidth + layer.Left - left) * 4;
                for (var x = 0; x < layer.Width; x++, dst += 4)
                {
                    var fa = alpha * layer.Coverage[y * layer.Width + x] / 255;
                    var inverse = 255 - fa;
                    pixels[dst] = (byte)(pixels[dst] * inverse / 255 + b * fa / 255);
                    pixels[dst + 1] = (byte)(pixels[dst + 1] * inverse / 255 + g * fa / 255);
                    pixels[dst + 2] = (byte)(pixels[dst + 2] * inverse / 255 + r * fa / 255);
                    pixels[dst + 3] = (byte)(pixels[dst + 3] * inverse / 255 + fa);
                }
            }
        }

        return new ColorLayerBitmap(pixels, left, top, boxWidth, boxHeight);
    }

    /// <summary>The slot's rendered gray or mono bitmap as tightly packed 8-bit coverage.</summary>
    private static unsafe byte[] LayerCoverage(FT_GlyphSlotRec_* slot)
    {
        ref var bitmap = ref slot->bitmap;
        var width = (int)bitmap.width;
        var height = (int)bitmap.rows;
        var mono = bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_MONO;
        var coverage = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = bitmap.buffer + y * bitmap.pitch;
            for (var x = 0; x < width; x++)
            {
                coverage[y * width + x] = mono
                    ? (byte)((row[x / 8] & (0x80 >> (x % 8))) != 0 ? 255 : 0)
                    : row[x];
            }
        }
        return coverage;
    }

    /// <summary>
    /// The glyph's unrounded metrics for <see cref="RasterOptions.FractionalMetrics"/>: the
    /// advance and bearing of the unhinted outline (with the request's synthetic bold and italic,
    /// which move them) in 26.6 → pixels, and under hinting what the hinted slot's values differ
    /// by. The unhinted values come from a second, bitmap-less load with <c>FT_LOAD_NO_HINTING</c>
    /// unless the request was unhinted to begin with; a glyph that load cannot give (a bitmap
    /// strike) reports the rendered slot's own values with no deltas.
    /// </summary>
    private unsafe FractionalGlyphMetrics FractionalMetricsFor(uint glyphIndex, RasterOptions options, long hintedAdvance, long hintedBearing)
    {
        if (Unhinted(options))
            return new FractionalGlyphMetrics(hintedAdvance / 64f, hintedBearing / 64f);

        var loadFlags = (FT_LOAD)FreeTypeNative.FT_LOAD_NO_BITMAP | (FT_LOAD)FreeTypeNative.FT_LOAD_NO_HINTING;
        if (options.ColorFont)
            loadFlags |= (FT_LOAD)(FreeTypeNative.FT_LOAD_COLOR | FreeTypeNative.FT_LOAD_NO_SVG);
        if (FT.FT_Load_Glyph(_face, glyphIndex, loadFlags) != FT_Error.FT_Err_Ok)
            return new FractionalGlyphMetrics(hintedAdvance / 64f, hintedBearing / 64f);

        var slot = _face->glyph;
        if (SyntheticBold(options))
            EmboldenGlyph(slot, _face);
        if (SyntheticItalic(options))
            FT.FT_GlyphSlot_Oblique(slot);

        long advance = (long)slot->metrics.horiAdvance;
        long bearing = (long)slot->metrics.horiBearingX;
        return new FractionalGlyphMetrics(
            advance / 64f,
            bearing / 64f,
            (hintedAdvance - advance) / 64f,
            (hintedBearing - bearing) / 64f);
    }

    /// <summary>
    /// Rasterizes just the outline border of a glyph using FT_Stroker.
    /// Returns an RGBA glyph with the specified outline color, or null if the glyph is missing.
    /// </summary>
    internal unsafe RasterizedGlyph? RasterizeOutline(int codepoint, RasterOptions options, int outlineWidth, byte r, byte g, byte b)
    {
        if (_face == null || _library == null)
            throw new InvalidOperationException("Font not loaded. Call LoadFont first.");

        EnsureCharSize(options.Size, options.Dpi);

        var glyphIndex = GlyphIndex(codepoint);
        if (glyphIndex == 0)
            return null;

        // Load glyph outline (no bitmap, no hinting for cleaner strokes).
        var loadFlags = (FT_LOAD)FreeTypeNative.FT_LOAD_NO_BITMAP;
        if (Unhinted(options))
            loadFlags |= (FT_LOAD)FreeTypeNative.FT_LOAD_NO_HINTING;

        var error = FT.FT_Load_Glyph(_face, glyphIndex, loadFlags);
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        var slot = _face->glyph;

        if (SyntheticBold(options))
        {
            EmboldenGlyph(slot, _face);
        }
        if (SyntheticItalic(options))
        {
            FT.FT_GlyphSlot_Oblique(slot);
        }

        // Get a copy of the glyph.
        error = FreeTypeNative.FT_Get_Glyph(slot, out var ftGlyph);
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        // Create and configure the stroker.
        error = FreeTypeNative.FT_Stroker_New((IntPtr)_library.Native, out var stroker);
        if (error != FT_Error.FT_Err_Ok)
        {
            FreeTypeNative.FT_Done_Glyph(ftGlyph);
            throw new FreeTypeException(error);
        }

        try
        {
            // Radius in 26.6 fixed-point.
            var radius = outlineWidth * 64;
            FreeTypeNative.FT_Stroker_Set(stroker, radius,
                FreeTypeNative.FT_STROKER_LINECAP_ROUND,
                FreeTypeNative.FT_STROKER_LINEJOIN_ROUND, 0);

            // Stroke the outer border.
            error = FreeTypeNative.FT_Glyph_StrokeBorder(ref ftGlyph, stroker, false, true);
            if (error != FT_Error.FT_Err_Ok)
                throw new FreeTypeException(error);

            // Rasterize to bitmap (FT_RENDER_MODE_NORMAL = 0).
            error = FreeTypeNative.FT_Glyph_To_Bitmap(ref ftGlyph, 0, IntPtr.Zero, true);
            if (error != FT_Error.FT_Err_Ok)
                throw new FreeTypeException(error);

            // Read bitmap data from the FT_BitmapGlyphRec_.
            FreeTypeNative.ReadBitmapGlyph(ftGlyph,
                out var bmpLeft, out var bmpTop,
                out var bmpRows, out var bmpWidth, out var bmpPitch, out var bmpBuffer);

            if (bmpWidth == 0 || bmpRows == 0)
            {
                return new RasterizedGlyph
                {
                    Codepoint = codepoint,
                    GlyphIndex = (int)glyphIndex,
                    BitmapData = Array.Empty<byte>(),
                    Width = 0,
                    Height = 0,
                    Pitch = 0,
                    Metrics = new Font.Models.GlyphMetrics(
                        BearingX: bmpLeft,
                        BearingY: bmpTop,
                        Advance: F26Dot6ToRounded(slot->metrics.horiAdvance),
                        Width: 0,
                        Height: 0),
                    Format = PixelFormat.Rgba32
                };
            }

            // Convert grayscale outline bitmap to RGBA with the specified color.
            var absPitch = Math.Abs(bmpPitch);
            var rgbaData = new byte[bmpWidth * bmpRows * 4];

            for (var row = 0; row < bmpRows; row++)
            {
                for (var col = 0; col < bmpWidth; col++)
                {
                    var srcAlpha = Marshal.ReadByte(bmpBuffer, row * absPitch + col);
                    if (srcAlpha == 0) continue;

                    var dstIdx = (row * bmpWidth + col) * 4;
                    rgbaData[dstIdx + 0] = r;
                    rgbaData[dstIdx + 1] = g;
                    rgbaData[dstIdx + 2] = b;
                    rgbaData[dstIdx + 3] = srcAlpha;
                }
            }

            return new RasterizedGlyph
            {
                Codepoint = codepoint,
                GlyphIndex = (int)glyphIndex,
                BitmapData = rgbaData,
                Width = bmpWidth,
                Height = bmpRows,
                Pitch = bmpWidth * 4,
                Metrics = new Font.Models.GlyphMetrics(
                    BearingX: bmpLeft,
                    BearingY: bmpTop,
                    Advance: F26Dot6ToRounded(slot->metrics.horiAdvance),
                    Width: bmpWidth,
                    Height: bmpRows),
                Format = PixelFormat.Rgba32
            };
        }
        finally
        {
            FreeTypeNative.FT_Stroker_Done(stroker);
            FreeTypeNative.FT_Done_Glyph(ftGlyph);
        }
    }

    /// <inheritdoc />
    public unsafe Font.Models.GlyphMetrics? GetGlyphMetrics(int codepoint, RasterOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_face == null || _library == null)
            throw new InvalidOperationException("Font not loaded. Call LoadFont first.");

        EnsureCharSize(options.Size, options.Dpi);

        // Get glyph index for the codepoint.
        var glyphIndex = GlyphIndex(codepoint);
        if (glyphIndex == 0)
            return null; // Missing glyph

        var slot = LoadStyledGlyph(glyphIndex, options);
        var advance = F26Dot6ToRounded(slot->metrics.horiAdvance);
        if (RenderStyledColorLayers(glyphIndex, options) is { } layers)
            return new Font.Models.GlyphMetrics(layers.Left, layers.Top, advance, layers.Width, layers.Height);

        var renderMode = RenderModeFor(options);

        // These metrics must equal what RasterizeGlyph returns. slot->metrics cannot provide
        // that: synthetic italic (FT_GlyphSlot_Oblique) shears the outline without updating it,
        // and it is unsnapped when hinting is off.
        //
        // Grayscale, Light and SDF fill the outline's control box grown outward to whole pixels
        // (SDF then pads it by the spread), so those are measured without rendering. Mono snaps
        // the box differently, LCD pads it, and color layers span more than the base outline,
        // so those let FreeType render and report the bitmap box; embedded bitmaps are final
        // once loaded.
        if (slot->format != FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE
            || options.ColorFont
            || renderMode is FT_Render_Mode_.FT_RENDER_MODE_MONO or FT_Render_Mode_.FT_RENDER_MODE_LCD)
        {
            var blankOutline = IsBlankOutline(slot);
            if (slot->format != FT_Glyph_Format_.FT_GLYPH_FORMAT_BITMAP)
            {
                if (options.Sdf)
                    EnsureSdfSpread(options.SdfSpread);

                var error = FT.FT_Render_Glyph(slot, renderMode);
                if (error != FT_Error.FT_Err_Ok)
                    throw new FreeTypeException(error);
            }

            // The empty box RasterizeGlyph reports for a blank glyph's 1x1 mono preset.
            if (blankOutline && slot->bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_MONO)
                return new Font.Models.GlyphMetrics(0, 0, advance, 0, 0);

            var bitmapWidth = (int)slot->bitmap.width;
            var bitmapRows = (int)slot->bitmap.rows;
            if (slot->bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_LCD)
            {
                // The pixel-width box RasterizeGlyph repacks LCD to, blank glyphs included.
                if (bitmapWidth == 0 || bitmapRows == 0)
                    return new Font.Models.GlyphMetrics(0, 0, advance, 0, 0);
                bitmapWidth /= 3;
            }

            return new Font.Models.GlyphMetrics(
                BearingX: slot->bitmap_left,
                BearingY: slot->bitmap_top,
                Advance: advance,
                Width: bitmapWidth,
                Height: bitmapRows);
        }

        FreeTypeNative.FT_BBox cbox;
        FreeTypeNative.FT_Outline_Get_CBox(&slot->outline, &cbox);
        var xMin = (int)(cbox.xMin >> 6);
        var yMin = (int)(cbox.yMin >> 6);
        var xMax = (int)((cbox.xMax + 63) >> 6);
        var yMax = (int)((cbox.yMax + 63) >> 6);
        var bearingX = xMin;
        var bearingY = yMax;
        var width = xMax - xMin;
        var height = yMax - yMin;

        // FreeType's SDF renderer pads a non-empty outline glyph's bitmap by the spread on
        // every side.
        if (options.Sdf && width > 0 && height > 0)
        {
            var spread = ClampSdfSpread(options.SdfSpread);
            bearingX -= spread;
            bearingY += spread;
            width += 2 * spread;
            height += 2 * spread;
        }

        return new Font.Models.GlyphMetrics(
            BearingX: bearingX,
            BearingY: bearingY,
            Advance: advance,
            Width: width,
            Height: height);
    }

    /// <inheritdoc />
    public IReadOnlyList<RasterizedGlyph> RasterizeAll(IEnumerable<int> codepoints, RasterOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var results = new List<RasterizedGlyph>();
        foreach (var cp in codepoints)
        {
            var glyph = RasterizeGlyph(cp, options);
            if (glyph != null)
                results.Add(glyph);
        }
        return results;
    }

    /// <summary>
    /// Sets the character size on the FreeType face, skipping the native call when the
    /// requested size and DPI match what was last set. This avoids redundant per-glyph
    /// interop overhead since size/DPI never change within a generation run.
    /// </summary>
    private unsafe void EnsureCharSize(float size, int dpi)
    {
        if (Math.Abs(size - _lastSetSize) < 0.01f && dpi == _lastSetDpi)
            return;

        var sizeF26D6 = (IntPtr)checked((int)Math.Round(size * 64f));
        var error = FT.FT_Set_Char_Size(_face, sizeF26D6, sizeF26D6, (uint)dpi, (uint)dpi);
        if (error != FT_Error.FT_Err_Ok)
        {
            // Bitmap-only fonts (e.g., CBDT/CBLC emoji) do not have scalable outlines,
            // so FT_Set_Char_Size fails with "invalid pixel size". Fall back to selecting
            // the best available bitmap strike.
            if (_face->num_fixed_sizes > 0)
            {
                var bestIndex = 0;
                var bestDiff = float.MaxValue;
                for (var s = 0; s < _face->num_fixed_sizes; s++)
                {
                    var strikeHeight = _face->available_sizes[s].height;
                    var diff = Math.Abs(strikeHeight - size);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        bestIndex = s;
                    }
                }

                error = FreeTypeNative.FT_Select_Size(_face, bestIndex);
                if (error != FT_Error.FT_Err_Ok)
                    throw new FreeTypeException(error);
            }
            else
            {
                throw new FreeTypeException(error);
            }
        }

        // Re-apply variation coordinates after FT_Set_Char_Size, which can reset
        // variation state in some FreeType builds.
        if (_variationCoords != null)
        {
            fixed (nint* coords = _variationCoords)
            {
                error = FreeTypeNative.FT_Set_Var_Design_Coordinates(
                    _face, (uint)_variationCoords.Length, coords);
                if (error != FT_Error.FT_Err_Ok)
                    throw new FreeTypeException(error);
            }
        }

        _lastSetSize = size;
        _lastSetDpi = dpi;
    }

    /// <summary>
    /// Applies synthetic bold at <c>max(0.5px, y_ppem / 24)</c> — FreeType's own
    /// FT_GlyphSlot_Embolden strength (~1.3px at 32, 2px at 48, 3px at 72), floored at half a
    /// pixel — via FT_Outline_Embolden, then grows the slot metrics and advance by the strength
    /// as FT_GlyphSlot_Embolden does. Heavier than GDI's roughly fixed 1px at large sizes.
    /// </summary>
    /// <remarks>
    /// INVARIANT: the Native backend's <c>BoldTransform.StrengthInFontUnits</c> reproduces this
    /// strength exactly; change both together.
    /// </remarks>
    private static unsafe void EmboldenGlyph(FT_GlyphSlotRec_* slot, FT_FaceRec_* face)
    {
        var ppem = (int)face->size->metrics.y_ppem;
        var strength = Math.Max(32, ppem * 64 / 24); // 26.6 fixed-point, minimum 0.5px

        // Only embolden outline glyphs; bitmap glyphs would need FT_Bitmap_Embolden.
        if (slot->format != FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE)
            return;

        var err = FreeTypeNative.FT_Outline_Embolden(&slot->outline, strength);
        if (err != FT_Error.FT_Err_Ok)
            return;

        // The box comes from the emboldened outline's control box rounded outward to whole
        // pixels, as FreeType presets an anti-aliased bitmap from it: FT_Outline_Embolden grows
        // the outline by about `strength` in all, half per side, so a fixed adjustment misstates
        // it, and the slot's metrics must describe the emboldened glyph.
        FreeTypeNative.FT_BBox cbox;
        FreeTypeNative.FT_Outline_Get_CBox(&slot->outline, &cbox);
        var xMin = cbox.xMin & ~(nint)63;
        var yMin = cbox.yMin & ~(nint)63;
        var xMax = (cbox.xMax + 63) & ~(nint)63;
        var yMax = (cbox.yMax + 63) & ~(nint)63;
        slot->metrics.width = xMax - xMin;
        slot->metrics.height = yMax - yMin;
        slot->metrics.horiBearingX = xMin;
        slot->metrics.horiBearingY = yMax;
        slot->metrics.horiAdvance += (IntPtr)strength;
        slot->metrics.vertAdvance += (IntPtr)strength;
    }

    /// <summary>FreeType's built-in default SDF spread (search radius) in pixels.</summary>
    private const uint FreeTypeDefaultSdfSpread = 8;

    /// <summary>FreeType's minimum and maximum supported SDF spread values.</summary>
    private const uint MinSdfSpread = 2;
    private const uint MaxSdfSpread = 32;

    /// <summary>The spread FreeType renders with: rounded half away from zero, clamped to 2..32.</summary>
    private static int ClampSdfSpread(float spread) =>
        Math.Clamp((int)Math.Round(spread, MidpointRounding.AwayFromZero), (int)MinSdfSpread, (int)MaxSdfSpread);

    /// <summary>
    /// Sets the SDF renderer's spread on the "sdf" module via FT_Property_Set, skipping the
    /// native call when the requested spread matches what was last set. The spread is rounded
    /// to an integer and clamped to FreeType's valid range (2..32).
    /// </summary>
    /// <remarks>
    /// At the default spread (8) this leaves FreeType's own default in place and never calls
    /// FT_Property_Set, guaranteeing byte-identical output to current behavior. Only a
    /// non-default spread triggers the property set.
    /// </remarks>
    private unsafe void EnsureSdfSpread(float spread)
    {
        var rounded = (uint)ClampSdfSpread(spread);

        // Default spread: rely on FreeType's built-in default (no interop, no output change),
        // unless a non-default value was previously set on this library instance.
        if (rounded == FreeTypeDefaultSdfSpread && _lastSetSdfSpread == 0)
            return;

        if (rounded == _lastSetSdfSpread)
            return;

        var value = rounded;
        var error = FreeTypeNative.FT_Property_Set(
            (IntPtr)_library!.Native, "sdf", "spread", &value);
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        _lastSetSdfSpread = rounded;
    }

    /// <summary>
    /// The gamma value treated as the no-op baseline. This matches Hiero's default
    /// font.gamma (1.8) and the historical KernSmith behavior of applying no gamma curve.
    /// </summary>
    private const float BaselineGamma = 1.8f;

    /// <summary>
    /// Applies gamma correction to 8-bit grayscale coverage values in place.
    /// The exponent is (BaselineGamma / gamma) so the default gamma (1.8) is identity.
    /// When the resulting exponent is effectively 1.0 the method is a no-op, guaranteeing
    /// byte-identical output at the default gamma value.
    /// </summary>
    private static void ApplyGamma(byte[] coverage, float gamma)
    {
        // Guard against invalid/zero gamma; treat as no-op.
        if (gamma <= 0f)
            return;

        var exponent = BaselineGamma / gamma;

        // Identity case: skip entirely so default output is unchanged (no rounding drift).
        if (Math.Abs(exponent - 1.0f) < 1e-6f)
            return;

        // Precompute a 256-entry lookup table: out = round(255 * (in/255)^exponent).
        Span<byte> lut = stackalloc byte[256];
        lut[0] = 0;
        lut[255] = 255;
        for (var i = 1; i < 255; i++)
        {
            var normalized = i / 255.0;
            var corrected = Math.Pow(normalized, exponent) * 255.0;
            lut[i] = (byte)Math.Clamp((int)Math.Round(corrected, MidpointRounding.AwayFromZero), 0, 255);
        }

        for (var i = 0; i < coverage.Length; i++)
            coverage[i] = lut[coverage[i]];
    }

    /// <summary>
    /// Repacks an LCD bitmap (three subpixel coverage bytes per pixel, rows <paramref name="pitch"/>
    /// bytes apart) as tightly packed Rgba32: R, G, B are the subpixels in order and A is the
    /// largest of them, so a fully covered pixel is opaque white like a promoted grayscale glyph
    /// and no channel ever exceeds alpha.
    /// </summary>
    private static byte[] LcdSubpixelsToRgba(byte[] subpixels, int pitch, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            var src = row * pitch;
            var dst = row * width * 4;
            for (var x = 0; x < width; x++, src += 3, dst += 4)
            {
                byte r = subpixels[src], g = subpixels[src + 1], b = subpixels[src + 2];
                rgba[dst] = r;
                rgba[dst + 1] = g;
                rgba[dst + 2] = b;
                rgba[dst + 3] = Math.Max(r, Math.Max(g, b));
            }
        }
        return rgba;
    }

    /// <summary>
    /// Converts premultiplied BGRA pixels to straight-alpha RGBA in place. Each color channel is
    /// divided by alpha with round-to-nearest and clamped to 255 (a malformed channel above its
    /// alpha would otherwise overflow); alpha 0 stays transparent black and alpha 255 is
    /// unchanged apart from the swap.
    /// </summary>
    private static void PremultipliedBgraToStraightRgba(byte[] pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
            if (a == 0)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
            }
            else if (a == 255)
            {
                pixels[i] = (byte)r;
                pixels[i + 2] = (byte)b;
            }
            else
            {
                var half = a / 2;
                pixels[i] = (byte)Math.Min(255, (r * 255 + half) / a);
                pixels[i + 1] = (byte)Math.Min(255, (g * 255 + half) / a);
                pixels[i + 2] = (byte)Math.Min(255, (b * 255 + half) / a);
            }
        }
    }

    /// <summary>
    /// Convert a 26.6 fixed-point value to a rounded integer: (value + 32) >> 6.
    /// </summary>
    private static int F26Dot6ToRounded(IntPtr value)
    {
        var v = (long)value;
        return (int)((v + 32) >> 6);
    }

    /// <inheritdoc />
    public unsafe void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_face != null)
            {
                FT.FT_Done_Face(_face);
                _face = null;
            }
        }
        finally
        {
            try
            {
                _library?.Dispose();
                _library = null;
            }
            finally
            {
                if (_pinnedFontData.IsAllocated)
                    _pinnedFontData.Free();
            }
        }
    }

    private sealed class FreeTypeCapabilities : IRasterizerCapabilities
    {
        public bool SupportsColorFonts => true;
        public bool SupportsVariableFonts => true;
        public bool SupportsSdf => true;

        // False: this backend does not implement IRasterizer.RasterizeOutlineLayer, so the
        // pipeline draws its outlines (OutlineMode.Vector included) with the bitmap effect.
        public bool SupportsOutlineStroke => false;
        public bool HandlesOwnSizing => false;
        public bool SupportsSyntheticBold => true;
        public bool SupportsSyntheticItalic => true;

        public IReadOnlyList<AntiAliasMode> SupportedAntiAliasModes { get; } =
            Enum.GetValues<AntiAliasMode>();

        /// <summary>
        /// <see cref="HintLevel.None"/> loads with <c>FT_LOAD_NO_HINTING</c>; <see cref="HintLevel.Light"/>
        /// with <c>FT_LOAD_TARGET_LIGHT</c> (the auto-hinter's y-only mode, linear advances);
        /// <see cref="HintLevel.Full"/> is <c>FT_LOAD_DEFAULT</c> — FreeType's own per-font engine
        /// choice, this backend's hinted output as it has always been. Normal is not mapped (it
        /// would need <c>FT_LOAD_FORCE_AUTOHINT</c>) and steps down to Light.
        /// </summary>
        public IReadOnlyList<HintLevel> SupportedHintLevels { get; } = [HintLevel.None, HintLevel.Light, HintLevel.Full];
    }
}
