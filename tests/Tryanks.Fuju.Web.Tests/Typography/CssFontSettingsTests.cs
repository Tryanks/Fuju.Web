using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust.Interop;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Typography;

[TestClass]
public sealed class CssFontSettingsTests
{
    [TestMethod]
    public void FeaturesAndAxesAreWrittenAsCssReadsThem()
    {
        Assert.AreEqual("", CssFontSettings.Features(null));
        Assert.AreEqual("\"liga\" 0, \"ss01\" 2", CssFontSettings.Features(FontFeatures.Of(new FontFeature("ss01", 2), new FontFeature("liga", 0))));

        HrVariation[] axes = [new() { Tag = new FontVariation("slnt", 0).Tag, Value = -12 }, new() { Tag = new FontVariation("wdth", 0).Tag, Value = 87.5f }];
        string variations = CssFontSettings.Variations(axes);
        Assert.AreEqual("\"slnt\" -12, \"wdth\" 87.5", variations);
        Assert.AreEqual("\"slnt\" -12, \"wdth\" 87.5, \"opsz\" 14.5", CssFontSettings.WithOpticalSize(variations, 14.5f));
        Assert.AreEqual("\"opsz\" 14", CssFontSettings.WithOpticalSize("", 14));
    }
}
