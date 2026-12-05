using Fuju;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Input;

namespace Tryanks.Fuju.NativeWeb.Tests.Input;

[TestClass]
public sealed class InputMappingTests
{
    [TestMethod]
    public void EveryKeyCodeIsReachedByItsW3cName()
    {
        foreach (KeyCode code in Enum.GetValues<KeyCode>())
        {
            if (code == KeyCode.Unidentified)
                continue;
            Assert.AreEqual(code, KeyMap.Code(code.ToString()), code.ToString());
        }
        Assert.AreEqual(KeyCode.Unidentified, KeyMap.Code(""));
        Assert.AreEqual(KeyCode.Unidentified, KeyMap.Code("NoSuchKey"));
        Assert.AreEqual(KeyCode.MetaLeft, KeyMap.Code("OSLeft"));
    }

    [TestMethod]
    public void EveryNamedKeyIsReachedByItsW3cName()
    {
        foreach (NamedKey named in Enum.GetValues<NamedKey>())
        {
            if (named is NamedKey.Unidentified or NamedKey.Character)
                continue;
            Key key = KeyMap.Key(named.ToString(), "", KeyModifiers.None);
            Assert.IsFalse(key.IsCharacter, named.ToString());
            Assert.AreEqual(named, key.Named, named.ToString());
        }
        Assert.AreEqual(NamedKey.Escape, KeyMap.Key("Esc", "Escape", KeyModifiers.None).Named);
    }

    [TestMethod]
    public void ShortcutsOnNonLatinLayoutsUseTheLatinLetterOfTheKey()
    {
        Assert.AreEqual('c', KeyMap.Key("с", "KeyC", KeyModifiers.Meta).CodePoint);
        Assert.AreEqual('C', KeyMap.Key("С", "KeyC", KeyModifiers.Control | KeyModifiers.Shift).CodePoint);
        Assert.AreEqual('α', KeyMap.Key("α", "Digit1", KeyModifiers.Control).CodePoint);
        Assert.AreEqual('/', KeyMap.Key("/", "KeyC", KeyModifiers.Control).CodePoint);
    }

    [TestMethod]
    public void WheelMappingScalesPixelsLinesAndPages()
    {
        ScrollEvent lineScroll = WheelMapping.Map(new Point(10, 20), 1, 2, deltaMode: 1, notched: true, KeyModifiers.Shift, windowHeight: 600);
        Assert.AreEqual(WheelMapping.LineHeight, lineScroll.DeltaX);
        Assert.AreEqual(WheelMapping.LineHeight * 2, lineScroll.DeltaY);
        Assert.IsFalse(lineScroll.IsPrecise);
        Assert.AreEqual(KeyModifiers.Shift, lineScroll.Modifiers);

        ScrollEvent pageScroll = WheelMapping.Map(new Point(10, 20), 0, 1, deltaMode: 2, notched: true, KeyModifiers.None, windowHeight: 720);
        Assert.AreEqual(720f, pageScroll.DeltaY);
    }

    [TestMethod]
    public void TapsAreCountedAcrossTimeAndSlop()
    {
        var taps = new TapCounter();
        TimeSpan t = TimeSpan.FromSeconds(10);
        TimeSpan Ms(int ms) => t + TimeSpan.FromMilliseconds(ms);
        const PointerType touch = PointerType.Touch;
        const PointerButton primary = PointerButton.Primary;

        Assert.AreEqual(1, taps.Press(Ms(0), new Point(10, 10), touch, primary));
        Assert.AreEqual(1, taps.Release(Ms(80), touch, primary));
        Assert.AreEqual(2, taps.Press(Ms(300), new Point(40, 30), touch, primary));
        Assert.AreEqual(2, taps.Release(Ms(380), touch, primary));
        Assert.AreEqual(3, taps.Press(Ms(500), new Point(40, 30), touch, primary));
        taps.Release(Ms(560), touch, primary);

        Assert.AreEqual(1, taps.Press(Ms(900), new Point(40, 30), touch, primary));
        taps.Release(Ms(950), touch, primary);
        Assert.AreEqual(1, taps.Press(Ms(1100), new Point(40 + TapCounter.DoubleTapSlop + 1, 30), touch, primary));
        taps.Release(Ms(1150), touch, primary);
        Assert.AreEqual(1, taps.Press(Ms(1300), new Point(141, 30), PointerType.Pen, primary));

        Assert.AreEqual(1, taps.Release(Ms(1800), PointerType.Pen, primary));
        Assert.AreEqual(1, taps.Press(Ms(1900), new Point(141, 30), PointerType.Pen, primary));
        taps.Move(new Point(141, 30 + TapCounter.TouchSlop + 1));
        taps.Release(Ms(1950), PointerType.Pen, primary);
        Assert.AreEqual(1, taps.Press(Ms(2050), new Point(141, 30), PointerType.Pen, primary));
        Assert.AreEqual(0, taps.Release(Ms(2100), touch, primary));
    }
}
