using System.Runtime.InteropServices;

namespace Tryanks.Fuju.Web.HarfRust.Interop;

/// <summary>
/// The functions of HarfRust's C API (<c>native/include/harfrust/hr.h</c> and <c>hr-draw.h</c>) the text system calls,
/// bound directly to Fuju's native library. The API follows HarfBuzz's (<c>hb_*</c> as <c>hr_*</c>).
/// </summary>
internal static unsafe partial class HarfRust
{
    internal const string Library = "fuju_native";
    public const int HR_MEMORY_MODE_READONLY = 1;
    public const uint HR_DIRECTION_LTR = 4;
    public const uint HR_DIRECTION_RTL = 5;
    public const uint HR_BUFFER_FLAG_BOT = 1;
    public const uint HR_BUFFER_FLAG_EOT = 2;
    public const int HR_BUFFER_CLUSTER_LEVEL_MONOTONE_GRAPHEMES = 0;

    // ---- Blobs, faces, fonts ----

    [LibraryImport(Library)] public static partial nint hr_blob_create_or_fail(byte* data, uint length, int mode, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_blob_destroy(nint blob);
    [LibraryImport(Library)] public static partial byte* hr_blob_get_data(nint blob, uint* length);
    [LibraryImport(Library)] public static partial uint hr_face_count(nint blob);
    [LibraryImport(Library)] public static partial nint hr_face_create_or_fail(nint blob, uint index);
    [LibraryImport(Library)] public static partial void hr_face_destroy(nint face);
    [LibraryImport(Library)] public static partial uint hr_face_get_upem(nint face);
    [LibraryImport(Library)] public static partial uint hr_face_get_glyph_count(nint face);
    [LibraryImport(Library)] public static partial nint hr_face_reference_table(nint face, uint tag);
    [LibraryImport(Library)] public static partial nint hr_font_create(nint face);
    [LibraryImport(Library)] public static partial void hr_font_destroy(nint font);
    [LibraryImport(Library)] public static partial void hr_font_set_scale(nint font, int xScale, int yScale);
    [LibraryImport(Library)] public static partial void hr_font_set_variations(nint font, HrVariation* variations, uint length);
    [LibraryImport(Library)] public static partial void hr_font_set_var_named_instance(nint font, uint instance);
    [LibraryImport(Library)] public static partial int hr_font_get_nominal_glyph(nint font, uint unicode, uint* glyph);
    [LibraryImport(Library)] public static partial int hr_font_get_variation_glyph(nint font, uint unicode, uint variationSelector, uint* glyph);
    [LibraryImport(Library)] public static partial int hr_font_get_glyph_h_advance(nint font, uint glyph);
    [LibraryImport(Library)] public static partial uint hr_ot_var_get_axis_infos(nint face, uint startOffset, uint* axesCount, HrAxisInfo* axes);

    // ---- Buffers and shaping ----

    [LibraryImport(Library)] public static partial nint hr_buffer_create();
    [LibraryImport(Library)] public static partial void hr_buffer_destroy(nint buffer);
    [LibraryImport(Library)] public static partial void hr_buffer_clear_contents(nint buffer);
    [LibraryImport(Library)] public static partial int hr_buffer_allocation_successful(nint buffer);
    [LibraryImport(Library)] public static partial void hr_buffer_add_utf16(nint buffer, char* text, int textLength, uint itemOffset, int itemLength);
    [LibraryImport(Library)] public static partial void hr_buffer_set_direction(nint buffer, uint direction);
    [LibraryImport(Library)] public static partial void hr_buffer_set_script(nint buffer, uint script);
    [LibraryImport(Library)] public static partial void hr_buffer_set_language(nint buffer, nint language);
    [LibraryImport(Library)] public static partial void hr_buffer_set_flags(nint buffer, uint flags);
    [LibraryImport(Library)] public static partial void hr_buffer_set_cluster_level(nint buffer, int level);
    [LibraryImport(Library)] public static partial uint hr_buffer_get_length(nint buffer);
    [LibraryImport(Library)] public static partial HrGlyphInfo* hr_buffer_get_glyph_infos(nint buffer, uint* length);
    [LibraryImport(Library)] public static partial HrGlyphPosition* hr_buffer_get_glyph_positions(nint buffer, uint* length);
    [LibraryImport(Library)] public static partial void hr_shape(nint font, nint buffer, void* features, uint featureCount);
    [LibraryImport(Library)] public static partial uint hr_script_from_iso15924_tag(uint tag);
    [LibraryImport(Library)] public static partial nint hr_language_from_string(byte* text, int length);
    [LibraryImport(Library)] public static partial nint hr_language_get_default();

    // ---- Outlines (hr-draw.h) ----

    [LibraryImport(Library)] public static partial nint hr_draw_funcs_create();
    [LibraryImport(Library)] public static partial void hr_draw_funcs_destroy(nint funcs);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_make_immutable(nint funcs);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_set_move_to_func(nint funcs, delegate* unmanaged<nint, void*, void*, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_set_line_to_func(nint funcs, delegate* unmanaged<nint, void*, void*, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_set_quadratic_to_func(nint funcs, delegate* unmanaged<nint, void*, void*, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_set_cubic_to_func(nint funcs, delegate* unmanaged<nint, void*, void*, float, float, float, float, float, float, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial void hr_draw_funcs_set_close_path_func(nint funcs, delegate* unmanaged<nint, void*, void*, void*, void> func, void* userData, nint destroy);
    [LibraryImport(Library)] public static partial int hr_font_draw_glyph_or_fail(nint font, uint glyph, nint funcs, void* drawData);

    /// <summary>An OpenType tag from its four characters.</summary>
    public static uint Tag(char a, char b, char c, char d) => ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | d;
}

/// <summary><c>hr_glyph_info_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrGlyphInfo
{
    public uint Codepoint;
    public uint Mask;
    public uint Cluster;
    public uint Var1;
    public uint Var2;
}

/// <summary><c>hr_glyph_position_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrGlyphPosition
{
    public int XAdvance;
    public int YAdvance;
    public int XOffset;
    public int YOffset;
    public uint Var;
}

/// <summary><c>hr_feature_t</c>: a feature's value over a range of clusters.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrFeature
{
    public uint Tag;
    public uint Value;
    public uint Start;
    public uint End;
}

/// <summary><c>hr_variation_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrVariation
{
    public uint Tag;
    public float Value;
}

/// <summary><c>hr_ot_var_axis_info_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HrAxisInfo
{
    public uint AxisIndex;
    public uint Tag;
    public uint NameId;
    public uint Flags;
    public float MinValue;
    public float DefaultValue;
    public float MaxValue;
    public uint Reserved;
}
