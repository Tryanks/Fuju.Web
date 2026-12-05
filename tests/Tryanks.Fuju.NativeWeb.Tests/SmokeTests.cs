using System.Reflection;
using Fuju;
using Fuju.Platform;

namespace Tryanks.Fuju.NativeWeb.Tests;

[TestClass]
public sealed class SmokeTests
{
    [TestMethod]
    public void PlatformDeclaresBrowserPlatformEntryAttribute()
    {
        PlatformEntryAttribute? attr = typeof(NativeWebPlatform).Assembly
            .GetCustomAttributes<PlatformEntryAttribute>()
            .FirstOrDefault(a => a.Platform == "browser");

        Assert.IsNotNull(attr);
        Assert.AreEqual(typeof(NativeWebPlatform), attr.PlatformType);
        Assert.AreEqual(PlatformEntryKind.Async, attr.Kind);
        Func<App, Task<int>> entry = NativeWebPlatform.RunAsync;
        Assert.IsNotNull(entry);
    }
}
