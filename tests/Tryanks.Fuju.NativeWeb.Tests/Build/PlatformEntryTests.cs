using System.Reflection;
using Fuju;
using Fuju.Platform;

namespace Tryanks.Fuju.NativeWeb.Tests.Build;

/// <summary>
/// Verifies the generated browser entry point contract (<see cref="PlatformEntryAttribute"/> and
/// <see cref="NativeWebPlatform.RunAsync"/>) and the interfaces implemented by <see cref="NativeWebPlatform"/>.
/// </summary>
[TestClass]
public sealed class PlatformEntryTests
{
    [TestMethod]
    public void PlatformDeclaresBrowserPlatformEntryAndExpectedContracts()
    {
        PlatformEntryAttribute? attr = typeof(NativeWebPlatform).Assembly
            .GetCustomAttributes<PlatformEntryAttribute>()
            .FirstOrDefault(a => a.Platform == "browser");

        Assert.IsNotNull(attr);
        Assert.AreEqual(typeof(NativeWebPlatform), attr.PlatformType);
        Assert.AreEqual(PlatformEntryKind.Async, attr.Kind);

        Func<App, Task<int>> run = NativeWebPlatform.RunAsync;
        Assert.IsNotNull(run);
        Assert.IsTrue(typeof(IPlatform).IsAssignableFrom(typeof(NativeWebPlatform)));
        Assert.IsTrue(typeof(IPlatformUriLauncher).IsAssignableFrom(typeof(NativeWebPlatform)));
        Assert.IsTrue(typeof(IPlatformSettingsStore).IsAssignableFrom(typeof(NativeWebPlatform)));
        Assert.AreEqual("Tryanks.Fuju.NativeWeb", typeof(NativeWebPlatform).Assembly.GetName().Name);
    }
}
