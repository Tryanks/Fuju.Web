using System.Globalization;
using System.Text.RegularExpressions;
using Fuju;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Tests.Platform;

/// <summary>
/// Checks that <see cref="Browser"/> P/Invokes, <c>fuju_domweb.lib.js</c> exports, callback slots,
/// <see cref="FrameOp"/> instruction constants, cursor tables, input modes, and MSBuild props/targets agree.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed partial class WebPlatformContractTests
{
    [TestMethod]
    public void SettingsAreNamedAfterTheApplicationIdTheBuildConfigures()
    {
        string targets = File.ReadAllText(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/build/Tryanks.Fuju.Web.targets"));
        Assert.Contains($"<RuntimeHostConfigurationOption Include=\"{WebPlatform.ApplicationIdOption}\"", targets);

        Assert.AreEqual("org.example.Notes", WebPlatform.ResolveSettingsPrefix(" org.example.Notes ", ["Notes.dll"]));
        Assert.AreEqual("Notes", WebPlatform.ResolveSettingsPrefix(null, ["Notes.dll"]));
        Assert.AreEqual("app", WebPlatform.ResolveSettingsPrefix("", []));
    }

    [TestMethod]
    public void BrowserInteropMatchesJsLibraryOpsCursorsInputModesAndTargets()
    {
        string root = Build.RepositoryPaths.FindRepoRoot();
        string browserCs = File.ReadAllText(Path.Combine(root, "src/Tryanks.Fuju.Web/Interop/Browser.cs"));
        // The page's core (fuju_domweb.core.js) holds the slots, operations and tables; the module's imports are in
        // fuju_domweb.lib.js.
        string js = File.ReadAllText(Path.Combine(root, "src/Tryanks.Fuju.Web/js/fuju_domweb.core.js")) +
            File.ReadAllText(Path.Combine(root, "src/Tryanks.Fuju.Web/js/fuju_domweb.lib.js"));
        string props = File.ReadAllText(Path.Combine(root, "src/Tryanks.Fuju.Web/build/Tryanks.Fuju.Web.props"));
        string targets = File.ReadAllText(Path.Combine(root, "src/Tryanks.Fuju.Web/build/Tryanks.Fuju.Web.targets"));

        List<string> imported = [];
        foreach (Match match in BrowserImportPattern().Matches(browserCs))
            imported.Add(match.Groups["name"].Value);
        Assert.IsGreaterThan(30, imported.Count);
        foreach (string symbol in imported)
            Assert.IsTrue(Regex.IsMatch(js, $@"\b{Regex.Escape(symbol)}\s*:"), $"Missing JS export for '{symbol}' in fuju_domweb.lib.js.");

        Assert.IsTrue(props.Contains("<FujuSceneRendering Condition=\"'$(FujuSceneRendering)' == ''\">false</FujuSceneRendering>", StringComparison.Ordinal));
        // A browser build, unless FujuPlatformPackagePlatform confines the package to another platform (Fuju.Sdk then
        // references Fuju's own package for this one).
        const string browserBuild = "('$(FujuPlatformPackagePlatform)' == '' or '$(FujuPlatformPackagePlatform)' == 'browser') and " +
            "('$(RuntimeIdentifier)' == 'browser-wasm' or '$(UsingMicrosoftNETSdkWebAssembly)' == 'true' or '$(FujuPlatform)' == 'browser')";
        Assert.Contains($"<PropertyGroup Condition=\"{browserBuild}\">", props, "Scene rendering is turned off for browser builds only.");
        Assert.Contains($"<_FujuDomWebApplies Condition=\"{browserBuild}\">", targets, "the props and the targets agree on what a browser build is.");
        Assert.IsTrue(targets.Contains($"<DirectPInvoke Include=\"{Libraries.Browser}\" />", StringComparison.Ordinal));
        Assert.IsTrue(targets.Contains("<DirectPInvoke Include=\"fuju_native\" />", StringComparison.Ordinal));
        Assert.IsFalse(targets.Contains("webgpu", StringComparison.OrdinalIgnoreCase), "DOM backend must not reference WebGPU.");
        Assert.IsFalse(targets.Contains("fuju_web", StringComparison.Ordinal), "Independent backend must not reference fuju_web symbols.");

        Match cursorsMatch = Regex.Match(js, @"CURSORS:\s*\[(?<items>[^\]]+)\]", RegexOptions.Singleline);
        Assert.IsTrue(cursorsMatch.Success);
        int cursorCount = cursorsMatch.Groups["items"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.AreEqual(Enum.GetValues<CursorShape>().Length, cursorCount, "CURSORS count in fuju_domweb.core.js must match CursorShape.");

        Match inputModesMatch = Regex.Match(js, @"INPUT_MODES:\s*\[(?<items>[^\]]+)\]", RegexOptions.Singleline);
        Assert.IsTrue(inputModesMatch.Success);
        int inputModeCount = inputModesMatch.Groups["items"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.AreEqual(Enum.GetValues<TextInputPurpose>().Length, inputModeCount, "INPUT_MODES count in fuju_domweb.core.js must match TextInputPurpose.");

        Match slotsMatch = Regex.Match(js, @"// Must match Browser\.Callbacks[^\n]*\n(?<slots>.*?)\n\s*// Must match FrameOp", RegexOptions.Singleline);
        Assert.IsTrue(slotsMatch.Success);
        Dictionary<string, int> jsSlots = [];
        foreach (Match slot in Regex.Matches(slotsMatch.Groups["slots"].Value, @"(?<name>[A-Z_]+):\s*(?<value>\d+)"))
            jsSlots.Add(slot.Groups["name"].Value.Replace("_", "", StringComparison.Ordinal), int.Parse(slot.Groups["value"].Value, CultureInfo.InvariantCulture));

        int callbackCount = 0;
        foreach (Match constant in Regex.Matches(browserCs[browserCs.IndexOf("class Callbacks", StringComparison.Ordinal)..], @"public const int (?<name>\w+) = (?<value>\d+);"))
        {
            string name = constant.Groups["name"].Value;
            int value = int.Parse(constant.Groups["value"].Value, CultureInfo.InvariantCulture);
            if (name == "Count")
            {
                Assert.AreEqual(jsSlots.Count, value, "Browser.Callbacks.Count must match slot count in fuju_domweb.core.js.");
                continue;
            }

            callbackCount++;
            Assert.IsTrue(jsSlots.TryGetValue(name.ToUpperInvariant(), out int jsValue), $"No JS callback slot for Browser.Callbacks.{name}.");
            Assert.AreEqual(value, jsValue, $"Browser.Callbacks.{name} and JS slot differ.");
        }
        Assert.AreEqual(jsSlots.Count, callbackCount);

        Match opsMatch = Regex.Match(js, @"// Must match FrameOp[^\n]*\n(?<ops>.*?)\n\s*call\(", RegexOptions.Singleline);
        Assert.IsTrue(opsMatch.Success);
        Dictionary<string, byte> jsOps = [];
        foreach (Match op in Regex.Matches(opsMatch.Groups["ops"].Value, @"OP_(?<name>[A-Z_]+):\s*(?<value>\d+)"))
            jsOps.Add(op.Groups["name"].Value.Replace("_", "", StringComparison.Ordinal), byte.Parse(op.Groups["value"].Value, CultureInfo.InvariantCulture));

        FrameOp[] frameOps = Enum.GetValues<FrameOp>();
        Assert.AreEqual(frameOps.Length, jsOps.Count, "JS OP_* constants must match FrameOp count.");
        foreach (FrameOp op in frameOps)
        {
            string normalized = op.ToString().ToUpperInvariant();
            Assert.IsTrue(jsOps.TryGetValue(normalized, out byte jsOpValue), $"Missing JS OP_* constant for FrameOp.{op}.");
            Assert.AreEqual((byte)op, jsOpValue, $"Opcode value mismatch for FrameOp.{op}.");
        }
    }

    [GeneratedRegex(@"\[DllImport\(Libraries\.Browser\)\]\s+public\s+static\s+extern\s+[\w.<>*]+\s+(?<name>fuju_domweb_\w+)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex BrowserImportPattern();
}
