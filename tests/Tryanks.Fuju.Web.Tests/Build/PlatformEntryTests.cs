using System.Reflection;
using Fuju;
using Fuju.Platform;

namespace Tryanks.Fuju.Web.Tests.Build;

/// <summary>
/// Verifies the generated browser entry point contract (<see cref="PlatformEntryAttribute"/> and
/// <see cref="WebPlatform.RunAsync"/>) and the interfaces implemented by <see cref="WebPlatform"/>.
/// </summary>
[TestClass]
public sealed class PlatformEntryTests
{
    [TestMethod]
    public void PlatformDeclaresBrowserPlatformEntryAndExpectedContracts()
    {
        PlatformEntryAttribute? attr = typeof(WebPlatform).Assembly
            .GetCustomAttributes<PlatformEntryAttribute>()
            .FirstOrDefault(a => a.Platform == "browser");

        Assert.IsNotNull(attr);
        Assert.AreEqual(typeof(WebPlatform), attr.PlatformType);
        Assert.AreEqual(PlatformEntryKind.Async, attr.Kind);

        Func<App, Task<int>> run = WebPlatform.RunAsync;
        Assert.IsNotNull(run);
        Assert.IsTrue(typeof(IPlatform).IsAssignableFrom(typeof(WebPlatform)));
        Assert.IsTrue(typeof(IPlatformUriLauncher).IsAssignableFrom(typeof(WebPlatform)));
        Assert.IsTrue(typeof(IPlatformSettingsStore).IsAssignableFrom(typeof(WebPlatform)));
        Assert.AreEqual("Tryanks.Fuju.Web", typeof(WebPlatform).Assembly.GetName().Name);
    }
}
