using System.Runtime.InteropServices;
using Fuju.Graphics;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.TextFields;

/// <summary>
/// A browser-native <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> element backing a <see cref="TextEditorNode"/>
/// via <see cref="IPlatformNativeTextField"/>.
/// </summary>
internal sealed unsafe class WebTextField : IPlatformNativeTextField
{
    private readonly WebPlatform _platform;
    private readonly INativeTextFieldClient _client;
    private string _lastA11yKey = "";
    private bool _hasA11y;
    private bool _disposed;

    public WebTextField(WebPlatform platform, int id, int surfaceId, int rootWindowId, INativeTextFieldClient client)
    {
        _platform = platform;
        Id = id;
        SurfaceId = surfaceId;
        RootWindowId = rootWindowId;
        _client = client;
        Browser.fuju_domweb_textfield_create(id, surfaceId, rootWindowId);
    }

    public int Id { get; }

    public int SurfaceId { get; }

    public int RootWindowId { get; }

    public void Update(in NativeTextFieldState state)
    {
        if (_disposed || _platform.IsDisconnected)
            return;

        string cssFamily = "sans-serif";
        int weight = 400;
        bool italic = false;
        bool synBold = false;
        bool synItalic = false;
        string? language = null;
        if (_platform.TextSystem is IDomGlyphSource textSystem &&
            textSystem.TryDescribeForDom(state.Font, out DomFontDescriptor desc))
        {
            cssFamily = desc.CssFamily;
            weight = desc.Weight;
            italic = desc.Italic;
            synBold = desc.SyntheticBold;
            synItalic = desc.SyntheticItalic;
            language = desc.Language;
        }

        int flags =
            (state.IsMultiline ? 1 : 0) |
            (state.WrapsLines ? 2 : 0) |
            (state.IsReadOnly ? 4 : 0) |
            (state.IsEnabled ? 8 : 0) |
            (state.IsRightToLeft ? 16 : 0) |
            (italic ? 32 : 0) |
            (synBold ? 64 : 0) |
            (synItalic ? 128 : 0);

        uint fgRgba = PackRgba(state.Foreground);
        uint selRgba = PackRgba(state.SelectionBackground);
        uint caretRgba = PackRgba(state.CaretColor);

        int* values = stackalloc int[8];
        values[0] = (int)state.Purpose;
        values[1] = flags;
        values[2] = state.LengthLimit;
        values[3] = weight;
        values[4] = unchecked((int)fgRgba);
        values[5] = unchecked((int)selRgba);
        values[6] = unchecked((int)caretRgba);
        values[7] = (int)state.Alignment;

        fixed (char* familyPtr = cssFamily)
        fixed (char* langPtr = language)
        {
            Browser.fuju_domweb_textfield_update(
                Id,
                values,
                state.FontSize,
                state.LineHeight,
                familyPtr,
                cssFamily.Length,
                langPtr,
                language?.Length ?? 0);
        }
    }

    public void SetText(ReadOnlySpan<char> text)
    {
        if (_disposed || _platform.IsDisconnected)
            return;
        fixed (char* ptr = text)
            Browser.fuju_domweb_textfield_set_text(Id, ptr, text.Length);
    }

    public void SetSelection(int anchor, int caret)
    {
        if (_disposed || _platform.IsDisconnected)
            return;
        Browser.fuju_domweb_textfield_set_selection(Id, anchor, caret);
    }

    /// <summary>
    /// Gives the element the page's focus, or hands it to the window. Focusing a field that has the focus does nothing
    /// (the core asks again when its window is activated).
    /// </summary>
    public void SetFocused(bool focused)
    {
        if (_disposed || _platform.IsDisconnected)
            return;
        Browser.fuju_domweb_textfield_set_focused(Id, focused ? 1 : 0);
    }

    internal void SetAccessibility(
        string? testId,
        string? name,
        string? description,
        string? placeholder,
        bool isRequired,
        bool isInvalid,
        string? roleDescription)
    {
        if (_disposed || _platform.IsDisconnected)
            return;

        int flags = (isRequired ? 1 : 0) | (isInvalid ? 2 : 0);
        string key = string.Concat(
            testId ?? "", "\0",
            name ?? "", "\0",
            description ?? "", "\0",
            placeholder ?? "", "\0",
            roleDescription ?? "", "\0",
            isRequired ? "1" : "0",
            isInvalid ? "1" : "0");
        if (_hasA11y && string.Equals(key, _lastA11yKey, StringComparison.Ordinal))
            return;

        _hasA11y = true;
        _lastA11yKey = key;

        fixed (char* testIdPtr = testId)
        fixed (char* namePtr = name)
        fixed (char* descPtr = description)
        fixed (char* placeholderPtr = placeholder)
        fixed (char* roleDescPtr = roleDescription)
        {
            Browser.fuju_domweb_textfield_set_a11y(
                Id,
                testIdPtr, testId?.Length ?? 0,
                namePtr, name?.Length ?? 0,
                descPtr, description?.Length ?? 0,
                placeholderPtr, placeholder?.Length ?? 0,
                flags,
                roleDescPtr, roleDescription?.Length ?? 0);
        }
    }

    internal void ClearAccessibility()
    {
        if (_hasA11y)
            SetAccessibility(null, null, null, null, false, false, null);
    }

    internal void DeliverTextReplaced(int start, int length, ReadOnlySpan<char> text)
    {
        if (!_disposed)
            _client.OnTextReplaced(start, length, text);
    }

    internal void DeliverSelectionChanged(int anchor, int caret)
    {
        if (!_disposed)
            _client.OnSelectionChanged(anchor, caret);
    }

    internal void DeliverFocusChanged(bool focused)
    {
        if (!_disposed)
            _client.OnFocusChanged(focused);
    }

    internal void DeliverCompositionChanged(bool composing)
    {
        if (!_disposed)
            _client.OnCompositionChanged(composing);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _platform.UnregisterTextField(Id);
        if (!_platform.IsDisconnected)
            Browser.fuju_domweb_textfield_destroy(Id);
    }

    private static uint PackRgba(Color c)
    {
        uint r = (uint)Math.Clamp((int)MathF.Round(c.R * 255f), 0, 255);
        uint g = (uint)Math.Clamp((int)MathF.Round(c.G * 255f), 0, 255);
        uint b = (uint)Math.Clamp((int)MathF.Round(c.B * 255f), 0, 255);
        uint a = (uint)Math.Clamp((int)MathF.Round(c.A * 255f), 0, 255);
        return (r << 24) | (g << 16) | (b << 8) | a;
    }
}
