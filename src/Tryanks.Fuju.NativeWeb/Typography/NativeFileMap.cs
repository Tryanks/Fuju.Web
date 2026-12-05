namespace Tryanks.Fuju.NativeWeb.HarfRust;

/// <summary>Browser stub for POSIX file mapping: fonts in the web target are opened from in-memory copies.</summary>
internal static class NativeFileMap
{
    /// <summary>Returns <see langword="false"/> on the web because font files live in memory rather than on disk.</summary>
    public static bool MapReadOnly(string path, out nint mapping, out nuint size)
    {
        _ = path;
        mapping = 0;
        size = 0;
        return false;
    }

    /// <summary>No-op on the web.</summary>
    public static void Unmap(nint mapping, nuint size)
    {
    }
}
