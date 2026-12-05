using Fuju.Typography;
using Tryanks.Fuju.NativeWeb.HarfRust;
using Tryanks.Fuju.NativeWeb.Typography;

namespace Tryanks.Fuju.NativeWeb.Tests.Typography;

[TestClass]
public sealed class NativeWebFontCatalogTests
{
    [TestMethod]
    public void MatchesRegisteredFacesByWeightItalicAndCssGenericFamilies()
    {
        using var catalog = new NativeWebFontCatalog();
        Assert.IsFalse(catalog.Match("Roboto", 400, italic: false, out _));

        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 400, Italic: false, IsVariable: false), "mem://roboto-reg.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 700, Italic: false, IsVariable: false), "mem://roboto-bold.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Roboto", "Roboto", 400, Italic: true, IsVariable: false), "mem://roboto-italic.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "Georgia", "Georgia", 400, Italic: false, IsVariable: false), "mem://georgia.ttf");
        catalog.AddFaceForTest(new FontFaceInfo(0, "JetBrains Mono", "JetBrains Mono", 400, Italic: false, IsVariable: false), "mem://jbmono.ttf", isMonospace: true);
        catalog.AddFaceForTest(new FontFaceInfo(0, "Emoji", "Emoji", 400, Italic: false, IsVariable: false), "mem://emoji.ttf", hasColourGlyphs: true);

        Assert.IsTrue(catalog.Match("Roboto", 700, italic: false, out FaceMatch bold));
        Assert.AreEqual("mem://roboto-bold.ttf", bold.Path);
        Assert.AreEqual(700, bold.Weight);

        Assert.IsTrue(catalog.Match("Roboto", 400, italic: true, out FaceMatch italic));
        Assert.AreEqual("mem://roboto-italic.ttf", italic.Path);
        Assert.IsTrue(italic.Italic);

        Assert.IsTrue(catalog.Match("sans-serif", 400, italic: false, out FaceMatch sans));
        Assert.AreEqual("Roboto", sans.Family);

        Assert.IsTrue(catalog.Match("system-ui", 400, italic: false, out FaceMatch sys));
        Assert.AreEqual("Roboto", sys.Family);

        Assert.IsTrue(catalog.Match("serif", 400, italic: false, out FaceMatch serif));
        Assert.AreEqual("Georgia", serif.Family);

        Assert.IsTrue(catalog.Match("monospace", 400, italic: false, out FaceMatch mono));
        Assert.AreEqual("JetBrains Mono", mono.Family);

        Assert.IsTrue(catalog.Match("emoji", 400, italic: false, out FaceMatch emoji));
        Assert.AreEqual("Emoji", emoji.Family);

        Assert.IsFalse(catalog.Match("MissingFontFamily", 400, italic: false, out _));
        Assert.IsTrue(catalog.Match(null, 400, italic: false, out FaceMatch fallback));
        Assert.AreEqual("Roboto", fallback.Family);
    }
}
