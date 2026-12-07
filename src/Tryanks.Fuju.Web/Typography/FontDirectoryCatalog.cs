using System.IO.MemoryMappedFiles;
using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// The font files in a set of directories (and their subdirectories), for the HarfRust text system of an application
/// that serves browsers with no desktop (<see cref="Remote.ServerPlatform"/>): no fontconfig, Core Text or DirectWrite,
/// only the files. They are read when the text system first resolves a font, each file mapped while its faces' names
/// are read; a face the text system then opens stays mapped (read-only, shared with other processes, only the pages
/// read are loaded).
/// </summary>
/// <remarks>
/// The interface font is the first of a few common families found (<see cref="InterfaceFamilies"/>), else the first
/// face. A fallback list is every face, colour faces first for emoji and last otherwise, the faces of the requested
/// family first; the text system takes the first that covers each character. Which face that is decides the width
/// measured for text the pages' fonts lack, which the browser then draws in its own fonts at that width.
/// </remarks>
internal sealed unsafe class FontDirectoryCatalog : IFontCatalog
{
    /// <summary>Families taken for the interface font when present, in this order.</summary>
    internal static readonly string[] InterfaceFamilies =
        ["Noto Sans", "DejaVu Sans", "Liberation Sans", "Segoe UI", "Helvetica Neue", "Helvetica", "Arial"];

    /// <summary>
    /// Families tried first for what the interface font lacks, before the rest in the order of their files: the fonts
    /// browsers themselves fall back to for Chinese, Japanese and Korean, whose kana and Hangul are as wide as an em.
    /// </summary>
    internal static readonly string[] FallbackFamilies =
        ["Noto Sans CJK JP", "Noto Sans CJK SC", "Noto Sans CJK TC", "Noto Sans CJK KR", "Source Han Sans", "Hiragino Sans",
         "Hiragino Kaku Gothic ProN", "PingFang SC", "Apple SD Gothic Neo", "Yu Gothic UI", "Microsoft YaHei UI", "Malgun Gothic",
         "Noto Sans", "Noto Sans Hebrew", "Arial", "Arial Unicode MS", "DejaVu Sans"];

    private static readonly string[] s_extensions = [".ttf", ".otf", ".ttc", ".otc"];

    private readonly IReadOnlyList<string> _directories;
    private readonly Dictionary<string, Mapping> _mapped = new(StringComparer.Ordinal);
    private Face[]? _faces;

    /// <param name="directories">The directories; those that do not exist are skipped.</param>
    public FontDirectoryCatalog(IReadOnlyList<string> directories) => _directories = directories;

    /// <summary>The faces found, reading the directories the first time.</summary>
    internal IReadOnlyList<Face> Faces => _faces ??= Scan();

    /// <summary>The system's font directories, which a served application measures with unless told otherwise.</summary>
    public static string[] SystemDirectories()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return ["/System/Library/Fonts", "/Library/Fonts", .. home.Length > 0 ? [Path.Combine(home, "Library/Fonts")] : Array.Empty<string>()];
        if (OperatingSystem.IsWindows())
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return [.. new[] { windows, local.Length > 0 ? Path.Combine(local, "Microsoft", "Windows", "Fonts") : "" }.Where(d => d.Length > 0)];
        }

        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg
            : home.Length > 0 ? Path.Combine(home, ".local", "share") : "";
        return ["/usr/share/fonts", "/usr/local/share/fonts", .. data.Length > 0 ? [Path.Combine(data, "fonts")] : Array.Empty<string>(),
            .. home.Length > 0 ? [Path.Combine(home, ".fonts")] : Array.Empty<string>()];
    }

    /// <inheritdoc/>
    public bool Match(string? family, int weight, bool italic, out FaceMatch match)
    {
        IReadOnlyList<Face> faces = Faces;
        if (family is null)
        {
            foreach (string name in InterfaceFamilies)
            {
                if (Best(faces, name, weight, italic, out match))
                    return true;
            }

            for (int i = 0; i < faces.Count; i++)
            {
                if (!faces[i].Colour)
                {
                    match = faces[i].Match;
                    return true;
                }
            }

            match = default;
            return false;
        }

        return Best(faces, family, weight, italic, out match);
    }

    /// <summary>
    /// The faces that may measure what <paramref name="family"/> lacks: its own, then <see cref="FallbackFamilies"/>, then
    /// every other face in the order of its file. Emoji are measured in none (an empty list for <paramref name="colour"/>,
    /// and no colour face in another): each system draws emoji at a size of its own (Apple Color Emoji at about 1.27 em
    /// through Core Text, more than its advance in the font), so an emoji is estimated (1.2 em) rather than measured in a
    /// font the browser does not draw it in.
    /// </summary>
    public IFallbackList Sort(string family, int weight, bool italic, string? language, bool colour)
    {
        IReadOnlyList<Face> faces = colour ? [] : Faces;
        var order = new List<int>(faces.Count);
        var taken = new bool[faces.Count];
        void Take(Func<Face, bool> wanted)
        {
            for (int i = 0; i < faces.Count; i++)
            {
                if (!taken[i] && !faces[i].Colour && wanted(faces[i]))
                {
                    taken[i] = true;
                    order.Add(i);
                }
            }
        }

        Take(f => Named(f, family));
        foreach (string name in FallbackFamilies)
            Take(f => Named(f, name));
        Take(_ => true);
        return new FallbackList(faces, [.. order]);
    }

    /// <inheritdoc/>
    public FontFace? OpenFace(string path, int index)
    {
        if (!_mapped.TryGetValue(path, out Mapping? mapping))
        {
            mapping = Mapping.Open(path);
            if (mapping is null)
                return null;
            _mapped[path] = mapping;
        }

        return FontFace.FromMemory(mapping.Data, (uint)mapping.Length, index, path);
    }

    /// <summary>Unmaps the files; the faces opened from them must have been disposed (the text system disposes them first).</summary>
    public void Dispose()
    {
        foreach (Mapping mapping in _mapped.Values)
            mapping.Dispose();
        _mapped.Clear();
    }

    private static bool Named(in Face face, string family) =>
        string.Equals(face.Info.Family, family, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(face.Info.LegacyFamily, family, StringComparison.OrdinalIgnoreCase);

    private static bool Best(IReadOnlyList<Face> faces, string family, int weight, bool italic, out FaceMatch match)
    {
        int best = -1, bestScore = int.MaxValue;
        for (int i = 0; i < faces.Count; i++)
        {
            if (!Named(faces[i], family))
                continue;
            FontFaceInfo info = faces[i].Info;
            int score = (info.Italic == italic ? 0 : 10_000) + (info.IsVariable ? 0 : Math.Abs(info.Weight - weight));
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        match = best >= 0 ? faces[best].Match : default;
        return best >= 0;
    }

    private Face[] Scan()
    {
        var files = new List<string>();
        foreach (string directory in _directories)
        {
            try
            {
                if (!Directory.Exists(directory))
                    continue;
                foreach (string file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    string extension = Path.GetExtension(file);
                    if (Array.Exists(s_extensions, e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase)))
                        files.Add(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A directory that cannot be read gives no fonts.
            }
        }

        files.Sort(StringComparer.Ordinal);
        var faces = new List<Face>();
        foreach (string file in files)
        {
            using Mapping? mapping = Mapping.Open(file);
            if (mapping is null)
                continue;
            FontFaceInfo[] infos;
            try
            {
                infos = FontFaceInfo.Read(new ReadOnlySpan<byte>(mapping.Data, (int)Math.Min(mapping.Length, int.MaxValue)));
            }
            catch (Exception)
            {
                continue; // Not a font after all.
            }

            foreach (FontFaceInfo info in infos)
            {
                if (string.IsNullOrEmpty(info.Family) && string.IsNullOrEmpty(info.LegacyFamily))
                    continue;
                bool colour = info.Family.Contains("Emoji", StringComparison.OrdinalIgnoreCase);
                faces.Add(new Face(file, info, colour));
            }
        }

        return [.. faces];
    }

    /// <summary>A face found in a file.</summary>
    internal readonly struct Face(string path, FontFaceInfo info, bool colour)
    {
        public FontFaceInfo Info { get; } = info;

        /// <summary>Whether it is an emoji face (its family says so).</summary>
        public bool Colour { get; } = colour;

        public FaceMatch Match { get; } = new(path, info.Index, info.Family.Length > 0 ? info.Family : info.LegacyFamily,
            info.IsVariable ? 400 : info.Weight, info.Italic);
    }

    private sealed class FallbackList(IReadOnlyList<Face> faces, int[] order) : IFallbackList
    {
        public int Count => order.Length;

        public bool Covers(int index, int codePoint) => true; // The text system reads each face's cmap.

        public bool Read(int index, out FaceMatch match)
        {
            match = faces[order[index]].Match;
            return true;
        }
    }

    /// <summary>A file mapped read-only.</summary>
    private sealed class Mapping : IDisposable
    {
        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;

        private Mapping(MemoryMappedFile file, MemoryMappedViewAccessor view, byte* data, long length)
        {
            _file = file;
            _view = view;
            Data = data;
            Length = length;
        }

        public byte* Data { get; }

        public long Length { get; }

        public static Mapping? Open(string path)
        {
            MemoryMappedFile? file = null;
            MemoryMappedViewAccessor? view = null;
            try
            {
                long length = new FileInfo(path).Length;
                if (length is <= 12 or > uint.MaxValue)
                    return null;
                file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
                view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
                byte* data = null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
                return new Mapping(file, view, data + view.PointerOffset, length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                view?.Dispose();
                file?.Dispose();
                return null;
            }
        }

        public void Dispose()
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
        }
    }
}
