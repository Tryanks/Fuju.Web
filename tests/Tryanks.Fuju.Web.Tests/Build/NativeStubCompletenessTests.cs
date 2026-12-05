using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Tryanks.Fuju.Web.Tests.Build;

/// <summary>
/// Ensures every desktop-only <c>fuju_native</c> symbol (AccessKit tree builder and native image decoders) that the
/// referenced Fuju assembly imports has a weak trap stub in <c>native/fuju_domweb_stubs.c</c>, and that the targets
/// compile and link those stubs with <c>ScanForPInvokes="false"</c>.
/// </summary>
[TestClass]
public sealed partial class NativeStubCompletenessTests
{
    [TestMethod]
    public void WeakStubArchiveCoversNativeSymbolsAndTargetsConfig()
    {
        string root = RepositoryPaths.FindRepoRoot();
        string stubsPath = Path.Combine(root, "src/Tryanks.Fuju.Web/native/fuju_domweb_stubs.c");
        string targetsPath = Path.Combine(root, "src/Tryanks.Fuju.Web/build/Tryanks.Fuju.Web.targets");
        string stubs = File.ReadAllText(stubsPath);
        string targets = File.ReadAllText(targetsPath);

        Assert.IsTrue(targets.Contains("<DirectPInvoke Include=\"fuju_native\" />", StringComparison.Ordinal));
        Assert.IsTrue(targets.Contains("fuju_domweb_stubs.a\" ScanForPInvokes=\"false\"", StringComparison.Ordinal));

        List<string> definedStubs = [];
        foreach (Match match in StubDefinitionPattern().Matches(stubs))
            definedStubs.Add(match.Groups["name"].Value);

        Assert.IsGreaterThan(80, definedStubs.Count, "Expected AccessKit and native decoder weak stubs.");
        Assert.IsTrue(definedStubs.Contains("fuju_jpeg_decode_rgba"));
        Assert.IsTrue(definedStubs.Contains("fuju_webp_decode"));
        Assert.IsTrue(definedStubs.Contains("fuju_gif_decoder_new"));
        Assert.IsTrue(definedStubs.Any(s => s.StartsWith("accesskit_", StringComparison.Ordinal)));

        // Every P/Invoke into fuju_native that the two desktop-only types declare, read from the Fuju assembly this
        // test project references (its path is compiled in, see the project file).
        List<string> requiredSymbols = NativeImports(
            FujuAssembly.Path,
            "fuju_native",
            ["Fuju.Imaging.NativeDecoders", "Fuju.Accessibility.AccessKit.AccessKitNative"]);

        foreach (string symbol in requiredSymbols)
        {
            bool defined = Regex.IsMatch(stubs, $@"STUB_(?:VOID|RET)\s*\([^)]*\b{Regex.Escape(symbol)}\b");
            Assert.IsTrue(defined, $"Missing weak browser stub for '{symbol}' in {stubsPath}.");
        }
    }

    private static List<string> NativeImports(string assemblyPath, string module, string[] typeNames)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        MetadataReader reader = pe.GetMetadataReader();
        var symbols = new List<string>();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(typeHandle);
            string name = reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
            if (Array.IndexOf(typeNames, name) < 0)
                continue;
            int before = symbols.Count;
            foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
            {
                MethodImport import = reader.GetMethodDefinition(methodHandle).GetImport();
                if (import.Module.IsNil)
                    continue;
                if (reader.GetString(reader.GetModuleReference(import.Module).Name) == module)
                    symbols.Add(reader.GetString(import.Name));
            }
            found[name] = symbols.Count - before;
        }

        foreach (string typeName in typeNames)
        {
            Assert.IsTrue(found.TryGetValue(typeName, out int count), $"{typeName} is not in {assemblyPath}.");
            Assert.IsGreaterThan(0, count, $"{typeName} in {assemblyPath} imports nothing from {module}.");
        }
        return symbols;
    }

    [GeneratedRegex(@"^STUB_(?:VOID|RET)\s*\(\s*(?:[^,)]+\s*,\s*)?(?<name>\w+)\s*,", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex StubDefinitionPattern();
}

internal static class RepositoryPaths
{
    public static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Tryanks.Fuju.Web.slnx")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Could not find Tryanks.Fuju.Web.slnx from test base directory.");
    }
}
