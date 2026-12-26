using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Typography;

[TestClass]
public sealed class WebFontCatalogTests
{
    [TestMethod]
    public void MatchesRegisteredFacesByWeightItalicAndCssGenericFamilies()
    {
        using var catalog = new WebFontCatalog();
        Assert.IsFalse(catalog.Match("Roboto", 400, italic: false, out _));

        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 400, Italic: false, IsVariable: false), "mem://roboto-reg.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 700, Italic: false, IsVariable: false), "mem://roboto-bold.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 400, Italic: true, IsVariable: false), "mem://roboto-italic.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Georgia", "Georgia", 400, Italic: false, IsVariable: false), "mem://georgia.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "JetBrains Mono", "JetBrains Mono", 400, Italic: false, IsVariable: false), "mem://jbmono.ttf", isMonospace: true);
        catalog.AddFaceForTest(new FontFaceInfo(0, "Twemoji", "Twemoji", 400, Italic: false, IsVariable: false), "mem://emoji.ttf", hasColourGlyphs: true);

        Assert.IsTrue(catalog.Match("Roboto", 700, italic: false, out FaceMatch bold));
        Assert.AreEqual("mem://roboto-bold.ttf", bold.Path);
        Assert.AreEqual(700, bold.Weight);

        Assert.IsTrue(catalog.Match("Roboto", 400, italic: true, out FaceMatch italic));
        Assert.AreEqual("mem://roboto-italic.ttf", italic.Path);
        Assert.IsTrue(italic.Italic);

        string Family(string? name)
        {
            Assert.IsTrue(catalog.Match(name, 400, italic: false, out FaceMatch face), name ?? "default");
            return face.Family;
        }

        Assert.AreEqual("Roboto", Family("sans-serif"));
        Assert.AreEqual("Roboto", Family("system-ui"));
        Assert.AreEqual("Georgia", Family("serif"));
        Assert.AreEqual("JetBrains Mono", Family("monospace"));
        Assert.AreEqual("Twemoji", Family("emoji"));
        Assert.AreEqual("Roboto", Family(null));
        Assert.IsFalse(catalog.Match("MissingFontFamily", 400, italic: false, out _));
    }
}
