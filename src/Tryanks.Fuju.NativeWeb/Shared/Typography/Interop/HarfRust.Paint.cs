using System.Runtime.InteropServices;

namespace Tryanks.Fuju.NativeWeb.HarfRust.Interop;

/// <summary>
/// HarfRust's colour glyph painting (<c>native/include/harfrust/hr-paint.h</c>, the <c>harfrust-paint</c> feature of the
/// native library): COLR versions 0 and 1, CBDT and sbix strikes and SVG documents through paint callbacks. Reached only
/// from <see cref="ColorGlyphPainter"/>, so that an application without colour glyphs links none of it.
/// </summary>
internal static unsafe partial class HarfRust
{
    public const uint HR_PAINT_IMAGE_FORMAT_PNG = 0x706E6720;  // 'png '
    public const uint HR_PAINT_IMAGE_FORMAT_SVG = 0x73766720;  // 'svg '
    public const uint HR_PAINT_IMAGE_FORMAT_BGRA = 0x42475241; // 'BGRA'
    public const uint HR_PAINT_EXTEND_PAD = 0;
    public const uint HR_PAINT_EXTEND_REPEAT = 1;
    public const uint HR_PAINT_EXTEND_REFLECT = 2;

    [LibraryImport(Library)] public static partial nint hr_paint_funcs_create();
    [LibraryImport(Library)] public static partial void hr_paint_funcs_destroy(nint funcs);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_make_immutable(nint funcs);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_transform_func(nint funcs, delegate* unmanaged<nint, void*, float, float, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_pop_transform_func(nint funcs, delegate* unmanaged<nint, void*, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_clip_glyph_func(nint funcs, delegate* unmanaged<nint, void*, uint, nint, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_clip_rectangle_func(nint funcs, delegate* unmanaged<nint, void*, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_clip_path_start_func(nint funcs, delegate* unmanaged<nint, void*, void**, void*, nint> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_clip_path_end_func(nint funcs, delegate* unmanaged<nint, void*, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_pop_clip_func(nint funcs, delegate* unmanaged<nint, void*, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_color_func(nint funcs, delegate* unmanaged<nint, void*, int, uint, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_fill_glyph_func(nint funcs, delegate* unmanaged<nint, void*, uint, nint, int, uint, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_image_func(nint funcs, delegate* unmanaged<nint, void*, nint, uint, uint, uint, float, HrGlyphExtents*, void*, int> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_linear_gradient_func(nint funcs, delegate* unmanaged<nint, void*, HrColorLine*, float, float, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_radial_gradient_func(nint funcs, delegate* unmanaged<nint, void*, HrColorLine*, float, float, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_sweep_gradient_func(nint funcs, delegate* unmanaged<nint, void*, HrColorLine*, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_group_func(nint funcs, delegate* unmanaged<nint, void*, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_push_group_for_func(nint funcs, delegate* unmanaged<nint, void*, uint, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_paint_funcs_set_pop_group_func(nint funcs, delegate* unmanaged<nint, void*, uint, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial uint hr_color_line_get_color_stops(HrColorLine* line, uint start, uint* count, HrColorStop* stops);
    [LibraryImport(Library)] public static partial uint hr_color_line_get_extend(HrColorLine* line);
    [LibraryImport(Library)] public static partial int hr_font_paint_glyph_or_fail(nint font, uint glyph, nint funcs, void* data, uint palette, uint foreground);
    [LibraryImport(Library)] public static partial void hr_font_set_ppem(nint font, uint xPpem, uint yPpem);
}

/// <summary><c>hr_glyph_extents_t</c>: an ink box in the font's scaled units, y up; <see cref="Height"/> is measured downwards (negative).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrGlyphExtents
{
    public int XBearing;
    public int YBearing;
    public int Width;
    public int Height;
}

/// <summary><c>hr_color_stop_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrColorStop
{
    public float Offset;
    public int IsForeground;

    /// <summary><c>hr_color_t</c>: blue, green, red and alpha bytes from the most significant, straight alpha.</summary>
    public uint Color;
}

/// <summary><c>hr_color_line_t</c>, read only through <see cref="HarfRust.hr_color_line_get_color_stops"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct HrColorLine
{
    public void* Data;
    public void* GetColorStops;
    public void* GetColorStopsUserData;
    public void* GetExtend;
    public void* GetExtendUserData;
    public fixed ulong Reserved[8];
}
