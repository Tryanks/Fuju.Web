using System.Text.RegularExpressions;

namespace Tryanks.Fuju.NativeWeb.Tests.Build;

/// <summary>
/// Ensures every desktop-only <c>fuju_native</c> symbol (AccessKit tree builder and native image decoders) has a weak
/// trap stub in <c>native/fuju_nativeweb_stubs.c</c> and that the targets compile and link those stubs with
/// <c>ScanForPInvokes="false"</c>.
/// </summary>
[TestClass]
public sealed partial class NativeStubCompletenessTests
{
    [TestMethod]
    public void WeakStubArchiveCoversNativeSymbolsAndTargetsConfig()
    {
        string root = NativeWebTestPaths.FindRepoRoot();
        string stubsPath = Path.Combine(root, "src/Tryanks.Fuju.NativeWeb/native/fuju_nativeweb_stubs.c");
        string targetsPath = Path.Combine(root, "src/Tryanks.Fuju.NativeWeb/build/Tryanks.Fuju.NativeWeb.targets");
        string stubs = File.ReadAllText(stubsPath);
        string targets = File.ReadAllText(targetsPath);

        Assert.IsTrue(targets.Contains("<DirectPInvoke Include=\"fuju_native\" />", StringComparison.Ordinal));
        Assert.IsTrue(targets.Contains("fuju_nativeweb_stubs.a\" ScanForPInvokes=\"false\"", StringComparison.Ordinal));

        List<string> definedStubs = [];
        foreach (Match match in StubDefinitionPattern().Matches(stubs))
            definedStubs.Add(match.Groups["name"].Value);

        Assert.IsGreaterThan(80, definedStubs.Count, "Expected AccessKit and native decoder weak stubs.");
        Assert.IsTrue(definedStubs.Contains("fuju_jpeg_decode_rgba"));
        Assert.IsTrue(definedStubs.Contains("fuju_webp_decode"));
        Assert.IsTrue(definedStubs.Contains("fuju_gif_decoder_new"));
        Assert.IsTrue(definedStubs.Any(s => s.StartsWith("accesskit_", StringComparison.Ordinal)));

        string? siblingFujuRoot = NativeWebTestPaths.TryFindSiblingFujuRoot(root);
        if (siblingFujuRoot is null)
            return;

        string[] fujuSources =
        [
            Path.Combine(siblingFujuRoot, "src/Fuju/Imaging/NativeImageDecoder.cs"),
            Path.Combine(siblingFujuRoot, "src/Fuju/Accessibility/AccessKit/AccessKitNative.cs"),
        ];

        List<string> requiredSymbols = [];
        foreach (string sourcePath in fujuSources)
        {
            if (!File.Exists(sourcePath))
                continue;
            string source = File.ReadAllText(sourcePath);
            foreach (Match m in LibraryImportPattern().Matches(source))
            {
                string explicitName = m.Groups["entry"].Value;
                string methodName = m.Groups["method"].Value;
                requiredSymbols.Add(string.IsNullOrEmpty(explicitName) ? methodName : explicitName);
            }
        }

        Assert.IsGreaterThan(80, requiredSymbols.Count, "Expected AccessKit and native decoder imports in sibling Fuju repo.");
        foreach (string symbol in requiredSymbols)
        {
            bool defined = Regex.IsMatch(stubs, $@"STUB_(?:VOID|RET)\s*\([^)]*\b{Regex.Escape(symbol)}\b");
            Assert.IsTrue(defined, $"Missing weak browser stub for '{symbol}' in {stubsPath}.");
        }
    }

    [GeneratedRegex(@"^STUB_(?:VOID|RET)\s*\(\s*(?:[^,)]+\s*,\s*)?(?<name>\w+)\s*,", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex StubDefinitionPattern();

    [GeneratedRegex(@"\[LibraryImport\(Library(?:\s*,\s*EntryPoint\s*=\s*""(?<entry>[^""]+)"")?\)\]\s*(?:public|internal|private)\s+static\s+partial\s+\S+\s+(?<method>\w+)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryImportPattern();
}

internal static class NativeWebTestPaths
{
    public static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Tryanks.Fuju.NativeWeb.slnx")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Could not find Tryanks.Fuju.NativeWeb.slnx from test base directory.");
    }

    public static string? TryFindSiblingFujuRoot(string repoRoot)
    {
        string? parent = Directory.GetParent(repoRoot)?.FullName;
        if (parent is null)
            return null;
        string candidate = Path.Combine(parent, "Fuju");
        return File.Exists(Path.Combine(candidate, "Fuju.slnx")) ? candidate : null;
    }
}
