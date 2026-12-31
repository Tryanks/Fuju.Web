using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Fuju;
using Tryanks.Fuju.Web.Interop;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The messages between a desktop application and a page it serves (<c>js/fuju_remote.js</c>), one per WebSocket binary
/// message, little-endian, each starting with its kind. Strings in control messages are a 16-bit count of UTF-16 code
/// units and the units; a frame's strings are its UTF-16 string table, at an even offset.
/// </summary>
/// <remarks>
/// <para>
/// The page opens with <see cref="Hello"/> (the protocol version, what the page is, its viewport and locale). The application
/// answers <see cref="Welcome"/> (the faces to register, each served at a URL) and opens its window. From then on the
/// application sends windows, frames, bitmaps and window state, and the page sends what the WebAssembly module receives
/// as callbacks (<see cref="Browser.Callbacks"/>). A change in browser preferences sends <see cref="Locale"/>
/// with the same UTF-16 payload that follows the viewport in <see cref="Hello"/>.
/// </para>
/// <para>
/// Pacing: the page's animation frame is the clock. The application asks for a frame
/// (<see cref="RequestFrame"/>) when its window needs one and has not asked yet; the page answers with one
/// <see cref="Browser.Callbacks.Frame"/> callback at its next animation frame, after it has applied everything received
/// before; the application paints at most one frame for it. So a window has at most one frame on the way, and frames
/// never queue behind a slow page or network.
/// </para>
/// </remarks>
internal static class RemoteProtocol
{
    /// <summary>The version of these messages; the page sends the one it speaks, and a page that speaks another is refused.</summary>
    public const ushort Version = 5;

    // ---- From the page ----

    /// <summary>u16 version, u32 <see cref="PageFlags"/>, f64 CSS width, CSS height, device-pixel width, height, ratio, then the <see cref="Locale"/> data.</summary>
    public const byte Hello = 1;

    /// <summary>u8 slot, u8 count, count f64 numbers, u8 string count, each string a u32 count and UTF-16 units.</summary>
    public const byte Callback = 2;

    /// <summary>i32 surface: the page could not apply that surface's last frame and waits for a full one.</summary>
    public const byte FrameRefused = 3;

    /// <summary>UTF-16 to the end of the message. Comma-separated format locale, clock (12 or 24) and preferred languages.</summary>
    public const byte Locale = 4;

    // ---- From the application ----

    /// <summary>u16 version, u16 face count, each face: family, URL, u8 variable, f32 minimum and maximum weight, u16 weight, u8 italic.</summary>
    public const byte Welcome = 1;

    /// <summary>i32 window, u8 flags (1 the main window, 2 shown without the focus), f32 width, f32 height, title.</summary>
    public const byte WindowCreate = 2;

    /// <summary>i32 window.</summary>
    public const byte WindowDestroy = 3;

    /// <summary>i32 window, f32 delay in milliseconds (0: the next animation frame).</summary>
    public const byte RequestFrame = 4;

    /// <summary>u8 kind, 3 bytes of padding, i32 surface, i32 operation bytes, i32 string units, the operations, padding to an even offset, the strings.</summary>
    public const byte Frame = 5;

    /// <summary>u8 kind, 3 bytes of padding, i32 surface, i32 bitmap, i32 width, i32 height, width × height premultiplied RGBA pixels.</summary>
    public const byte Bitmap = 6;

    /// <summary>i32 window, title.</summary>
    public const byte Title = 7;

    /// <summary>i32 window, u8 cursor shape.</summary>
    public const byte Cursor = 8;

    /// <summary>i32 window, u8 active, u8 purpose, f32 caret x, y, width, height.</summary>
    public const byte TextInput = 9;

    /// <summary>One face added after <see cref="Welcome"/>, as a face there.</summary>
    public const byte Font = 10;

    /// <summary>The application ends the connection: a reason the page shows.</summary>
    public const byte Bye = 11;

    /// <summary>u8 level (0 information, 1 warning, 3 error), text: a line for the page's console.</summary>
    public const byte Log = 12;

    /// <summary>i32 window, u8 state (a <c>WindowState</c>). The page answers with the <c>State</c> callback, whether it took the state or not.</summary>
    public const byte WindowState = 13;

    // ---- Native text fields (RemoteTextFields); see there for the counts the page and the application keep ----

    /// <summary>i32 field, i32 surface, i32 window the field's keys go to.</summary>
    public const byte FieldCreate = 20;

    /// <summary>
    /// i32 field, u8 purpose, u16 flags, i32 length limit, u16 weight, u32 foreground, selection and caret colours
    /// (0xRRGGBBAA), u8 alignment, f32 font size, f32 line height, f32 letter spacing, CSS family, language, font features
    /// and font variations (<c>DomFieldStyle</c>).
    /// </summary>
    public const byte FieldUpdate = 21;

    /// <summary>i32 field, i32 text count, i32 reports read, i32 count of UTF-16 units and the units.</summary>
    public const byte FieldText = 22;

    /// <summary>i32 field, i32 reports read, i32 anchor, i32 caret.</summary>
    public const byte FieldSelection = 23;

    /// <summary>i32 field, i32 reports read, u8 focused.</summary>
    public const byte FieldFocus = 24;

    /// <summary>i32 field.</summary>
    public const byte FieldDestroy = 25;

    /// <summary>
    /// i32 number, the page's <see cref="Sync"/>: the application has acted on everything the page sent before it (the
    /// focus a key moved has been sent).
    /// </summary>
    public const byte Synced = 26;

    /// <summary>
    /// i32 field, i32 text count, i32 the refused report, the last read: the application gave up that edit and set no
    /// text, so the page undoes it as if the application had set the text it was made on.
    /// </summary>
    public const byte FieldRefused = 27;

    /// <summary>
    /// From the page: i32 number, answered with <see cref="Synced"/>. The page sends it after a key that moves the focus
    /// (Tab) and holds the keys typed after that key until the answer, so that they go where the application has moved
    /// the focus.
    /// </summary>
    public const byte Sync = 20;

    // ---- Popups and the accessibility mirror (RemotePopup, RemoteAccessibility): kinds 30 to 39 each way ----

    /// <summary>
    /// i32 popup, i32 owner (a window or a popup), f32 left, top, width, height in the page's viewport, i32 z-index, u8
    /// opaque: a popup, hidden until <see cref="PopupShow"/>.
    /// </summary>
    public const byte PopupCreate = 30;

    /// <summary>i32 popup, f32 left, top, width, height in the page's viewport.</summary>
    public const byte PopupMove = 31;

    /// <summary>i32 popup: its first frame has been sent, and it is shown once applied.</summary>
    public const byte PopupShow = 32;

    /// <summary>i32 popup.</summary>
    public const byte PopupDestroy = 33;

    /// <summary>
    /// i32 window, i32 the page's field reports read (<see cref="FieldFocus"/>'s), i32 UTF-16 units, the units: the
    /// window's accessibility tree as JSON (WebAccessibility.SerializeTree).
    /// </summary>
    public const byte AccessibilitySync = 34;

    /// <summary>i32 window: its accessibility mirror goes.</summary>
    public const byte AccessibilityDestroy = 35;

    /// <summary>
    /// From the page: i32 window, f64 left, top, width, height of its surface in the page's viewport, the viewport's
    /// width and height. Sent when the window is created and whenever its place or the viewport changes, so that a
    /// popup is placed without asking the page.
    /// </summary>
    public const byte WindowViewport = 30;

    // ---- The page's services: clipboard, files, links (RemoteServices; 40 to 59 both ways) ----
    // A long string is a u32 count of UTF-16 units and the units. Every request carries the application's u32 number;
    // the page answers each once (a long answer in parts), and the application acts only on answers it waits for.

    /// <summary>App: u32 request, u8 with HTML, text (long string), the HTML (long string) when with HTML. Page: <see cref="ClipboardAnswer"/>.</summary>
    public const byte ClipboardWrite = 40;

    /// <summary>App: u32 request and the format or query (u8). Page: <see cref="ClipboardAnswer"/>, in parts.</summary>
    public const byte ClipboardRead = 41;

    /// <summary>App: u32 request, the URI (long string). Page: <see cref="UriAnswer"/>.</summary>
    public const byte OpenUri = 42;

    /// <summary>App: u32 request, u8 kind (0 open, 1 save, 2 folder), u8 multiple, i32 start item, options JSON, accept (long strings).</summary>
    public const byte FilePick = 43;

    /// <summary>App: u32 request: the application no longer waits for it.</summary>
    public const byte FileCancel = 44;

    /// <summary>App: u32 request, i32 item: a snapshot of the file to read; the answer's handle and size.</summary>
    public const byte FileOpenRead = 45;

    /// <summary>App: u32 request, i32 snapshot, f64 offset, i32 count. Page: <see cref="FileData"/> (or a failed <see cref="FileAnswer"/>).</summary>
    public const byte FileRead = 46;

    /// <summary>App: i32 handle: the page forgets it.</summary>
    public const byte FileRelease = 47;

    /// <summary>App: u32 request, i32 item: a writer of the file; the answer's handle.</summary>
    public const byte FileOpenWrite = 48;

    /// <summary>App: u32 request, i32 writer, the bytes. Page: <see cref="FileAnswer"/> once they are written.</summary>
    public const byte FileWrite = 49;

    /// <summary>App: u32 request (0: no answer), i32 writer, u8 abort: closes a writer; a download's answer is the handle of what it saved.</summary>
    public const byte FileClose = 50;

    /// <summary>App: u32 request, i32 folder: the answer lists its entries.</summary>
    public const byte FolderList = 51;

    /// <summary>App: u32 request, i32 folder, name (long string): the answer lists the file.</summary>
    public const byte FolderCreateFile = 52;

    /// <summary>App: u32 request, the suggested name (long string): a writer whose content the page offers as a download when it closes.</summary>
    public const byte DownloadOpen = 53;

    /// <summary>App: i32 surface. The page listens for files dragged over it.</summary>
    public const byte EnableDrop = 54;

    /// <summary>App: u32 request, i32 batch. The answer lists the dropped files.</summary>
    public const byte ReadDrop = 55;

    /// <summary>App: i32 surface, i32 drag sequence, u8 effect (0 none, 1 copy).</summary>
    public const byte DropEffect = 56;

    /// <summary>
    /// App: u32 request, u8 whether the image is asked for. Page: a <see cref="FileAnswer"/> that lists the files of the
    /// paste just made, or its image (the clipboard's at another time) as a PNG file, or status 1 for none.
    /// </summary>
    public const byte ClipboardFiles = 57;

    /// <summary>App: u32 request, a PNG file's bytes. Page: <see cref="ClipboardAnswer"/>.</summary>
    public const byte ClipboardWriteImage = 58;

    /// <summary>Page: u8 status (0 refused or empty, 1 text read, 2 written), u8 last part, 2 bytes of padding, u32 request, the text's UTF-16 units.</summary>
    public const byte ClipboardAnswer = 40;

    /// <summary>Page: u8 last part, 2 bytes of padding, u32 request, i32 status, i32 handle, f64 number, the text's UTF-16 units (as the WebAssembly build's file callback).</summary>
    public const byte FileAnswer = 41;

    /// <summary>Page: 3 bytes of padding, u32 request, the bytes read.</summary>
    public const byte FileData = 42;

    /// <summary>Page: u8 opened, 2 bytes of padding, u32 request.</summary>
    public const byte UriAnswer = 43;

    /// <summary>Page, right after <see cref="Hello"/>: 3 bytes of padding, u32 file picker features (1 open, 2 save, 4 folder).</summary>
    public const byte PageFeatures = 44;

    /// <summary>The header of <see cref="ClipboardAnswer"/>; the units start here.</summary>
    public const int ClipboardAnswerHeader = 8;

    /// <summary>The header of <see cref="FileAnswer"/>; the units start here.</summary>
    public const int FileAnswerHeader = 24;

    /// <summary>The header of <see cref="FileData"/>; the bytes start here.</summary>
    public const int FileDataHeader = 8;

    /// <summary>The most bytes the application asks for in one <see cref="FileRead"/>: an answer stays within <see cref="MaxPageMessage"/>.</summary>
    public const int FileChunk = 60 * 1024;

    /// <summary>The header of <see cref="Frame"/>; the operations start here.</summary>
    public const int FrameHeader = 16;

    /// <summary>The header of <see cref="Bitmap"/>; the pixels start here.</summary>
    public const int BitmapHeader = 20;

    /// <summary>The longest message a page may send: input is small.</summary>
    public const int MaxPageMessage = 64 * 1024;

    /// <summary>The longest string a page may send in a callback.</summary>
    public const int MaxPageString = 16384;

    /// <summary>What the page reports about itself in <see cref="Hello"/>.</summary>
    [Flags]
    public enum PageFlags : uint
    {
        None = 0,
        SecureContext = 1,
        ApplePlatform = 2,
        VerifyContentHint = 4,
        IgnoreContentHint = 8,
        Dark = 16,
        HighContrast = 32,
        ReducesMotion = 64,
    }

    /// <summary>How many numbers each callback the application acts on carries; a callback with another count is malformed.</summary>
    public static int ArgumentCount(int slot) => slot switch
    {
        Browser.Callbacks.Frame => 2,
        Browser.Callbacks.Resize => 6,
        Browser.Callbacks.Pointer => 9,
        Browser.Callbacks.Wheel => 8,
        Browser.Callbacks.Pinch => 6,
        Browser.Callbacks.Drop => 8,
        Browser.Callbacks.Key => 6,
        Browser.Callbacks.Text => 5,
        Browser.Callbacks.Focus => 2,
        Browser.Callbacks.CloseRequested => 1,
        Browser.Callbacks.State => 2,
        Browser.Callbacks.Accessibility => 5,
        Browser.Callbacks.TextField => 7,
        _ => -1,
    };
}

/// <summary>The page's hello, read by <see cref="PageMessageReader"/>.</summary>
internal sealed class PageHello(ushort version, RemoteProtocol.PageFlags flags, double cssWidth, double cssHeight, double pixelWidth,
    double pixelHeight, double ratio, UiLocale locale)
{
    public UiLocale Locale { get; } = locale;

    public ushort Version { get; } = version;

    public RemoteProtocol.PageFlags Flags { get; } = flags;

    public double CssWidth { get; } = cssWidth;

    public double CssHeight { get; } = cssHeight;

    public double PixelWidth { get; } = pixelWidth;

    public double PixelHeight { get; } = pixelHeight;

    public double Ratio { get; } = ratio;
}

/// <summary>A callback from the page: the slot, its numbers and the strings it reads.</summary>
internal sealed class PageCallback(int slot, double[] numbers, string[] strings)
{
    /// <summary>The slot, one of <see cref="Browser.Callbacks"/>.</summary>
    public int Slot { get; } = slot;

    /// <summary>The numbers, as many as <see cref="RemoteProtocol.ArgumentCount"/> says, each finite.</summary>
    public double[] Numbers { get; } = numbers;

    /// <summary>The strings.</summary>
    public string[] Strings { get; } = strings;

    /// <summary>The number at <paramref name="index"/> as an integer.</summary>
    public int Int(int index) => (int)Numbers[index];
}

/// <summary>A message from the page was not one this version of the protocol has; the connection is closed.</summary>
internal sealed class RemoteProtocolException(string message) : Exception(message);

/// <summary>Reads one message from the page, checking everything it reads.</summary>
internal static class PageMessageReader
{
    /// <summary>The kind of a message.</summary>
    public static byte Kind(ReadOnlySpan<byte> message) =>
        message.Length > 0 && message.Length <= RemoteProtocol.MaxPageMessage ? message[0] : throw new RemoteProtocolException("Empty or oversized message.");

    public static PageHello ReadHello(ReadOnlySpan<byte> message)
    {
        if (message.Length < 1 + 2 + 4 + 5 * 8)
            throw new RemoteProtocolException("Malformed hello.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(message[1..]);
        // Version 2 ended after the viewport. Let OnHello send the reload message to a cached page.
        UiLocale locale = version == RemoteProtocol.Version ? ReadLocale(message[47..]) : UiLocale.System;
        var hello = new PageHello(
            version,
            (RemoteProtocol.PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(message[3..]),
            Finite(message, 7), Finite(message, 15), Finite(message, 23), Finite(message, 31), Finite(message, 39), locale);
        if (hello.CssWidth < 0 || hello.CssHeight < 0 || hello.CssWidth > 100_000 || hello.CssHeight > 100_000 || hello.Ratio <= 0 || hello.Ratio > 16)
            throw new RemoteProtocolException("A viewport out of range.");
        return hello;
    }

    public static UiLocale ReadLocale(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > 4096 || bytes.Length % 2 != 0)
            throw new RemoteProtocolException("Invalid locale length.");
        return BrowserLocale.Read(ReadUtf16(bytes)) ?? throw new RemoteProtocolException("Malformed locale.");
    }

    public static int ReadSync(ReadOnlySpan<byte> message) =>
        message.Length == 5 ? BinaryPrimitives.ReadInt32LittleEndian(message[1..]) : throw new RemoteProtocolException("Malformed sync.");

    public static int ReadFrameRefused(ReadOnlySpan<byte> message) =>
        message.Length == 5 ? BinaryPrimitives.ReadInt32LittleEndian(message[1..]) : throw new RemoteProtocolException("Malformed frame refusal.");

    /// <summary>Reads a callback, or returns null for one the application does not act on in this version.</summary>
    public static PageCallback? ReadCallback(ReadOnlySpan<byte> message)
    {
        if (message.Length < 4)
            throw new RemoteProtocolException("Malformed callback.");
        int slot = message[1];
        int count = message[2];
        int at = 3;
        if (at + count * 8 + 1 > message.Length)
            throw new RemoteProtocolException("A callback shorter than its numbers.");
        var numbers = new double[count];
        for (int i = 0; i < count; i++, at += 8)
            numbers[i] = Finite(message, at);
        int stringCount = message[at++];
        var strings = stringCount == 0 ? [] : new string[stringCount];
        for (int i = 0; i < stringCount; i++)
        {
            if (at + 4 > message.Length)
                throw new RemoteProtocolException("A callback shorter than its strings.");
            int length = BinaryPrimitives.ReadInt32LittleEndian(message[at..]);
            at += 4;
            if (length < 0 || length > RemoteProtocol.MaxPageString || at + length * 2 > message.Length)
                throw new RemoteProtocolException("A string out of range.");
            strings[i] = ReadUtf16(message.Slice(at, length * 2));
            at += length * 2;
        }

        if (at != message.Length)
            throw new RemoteProtocolException("Bytes after a callback.");
        int expected = RemoteProtocol.ArgumentCount(slot);
        if (expected < 0)
            return null;
        if (count != expected)
            throw new RemoteProtocolException($"Callback {slot} with {count} numbers.");
        for (int i = 0; i < count; i++)
        {
            if (Math.Abs(numbers[i]) > 1e9)
                throw new RemoteProtocolException("A number out of range.");
        }

        return new PageCallback(slot, numbers, strings);
    }

    private static double Finite(ReadOnlySpan<byte> message, int at)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(message[at..]);
        return double.IsFinite(value) ? value : throw new RemoteProtocolException("A number that is not finite.");
    }

    private static string ReadUtf16(ReadOnlySpan<byte> bytes)
    {
        if (BitConverter.IsLittleEndian)
            return new string(MemoryMarshal.Cast<byte, char>(bytes));
        var chars = new char[bytes.Length / 2];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]);
        return new string(chars);
    }
}

/// <summary>Writes the application's messages into a buffer it keeps, so that a steady frame allocates nothing.</summary>
internal sealed class MessageWriter
{
    private byte[] _buffer = new byte[256];
    private int _length;

    /// <summary>What has been written.</summary>
    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    public MessageWriter Start(byte kind)
    {
        _length = 0;
        return U8(kind);
    }

    public MessageWriter U8(int value)
    {
        Reserve(1)[0] = (byte)value;
        return this;
    }

    public MessageWriter U16(int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(Reserve(2), (ushort)value);
        return this;
    }

    public MessageWriter I32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), value);
        return this;
    }

    public MessageWriter F32(float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(Reserve(4), value);
        return this;
    }

    public MessageWriter String(string value)
    {
        int length = Math.Min(value.Length, ushort.MaxValue);
        U16(length);
        Chars(value.AsSpan(0, length));
        return this;
    }

    /// <summary>Pads with zeros to a multiple of <paramref name="alignment"/>.</summary>
    public MessageWriter Align(int alignment)
    {
        while (_length % alignment != 0)
            U8(0);
        return this;
    }

    public MessageWriter Bytes(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(Reserve(bytes.Length));
        return this;
    }

    public MessageWriter Chars(ReadOnlySpan<char> chars)
    {
        Span<byte> destination = Reserve(chars.Length * 2);
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(chars).CopyTo(destination);
        }
        else
        {
            for (int i = 0; i < chars.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(destination[(i * 2)..], chars[i]);
        }

        return this;
    }

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        Span<byte> span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }
}
