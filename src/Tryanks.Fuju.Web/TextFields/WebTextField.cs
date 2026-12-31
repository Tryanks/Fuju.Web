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
internal sealed unsafe class WebTextField : IDomTextField
{
    private readonly WebPlatform _platform;
    private readonly INativeTextFieldClient _client;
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

    /// <inheritdoc/>
    public string InputTag { get; private set; } = "input";

    /// <inheritdoc/>
    public string InputType { get; private set; } = "text";

    public void Update(in NativeTextFieldState state)
    {
        if (_disposed || _platform.IsDisconnected)
            return;

        DomFieldStyle style = DomFieldStyle.From(_platform.TextSystem, state);
        InputTag = style.InputTag;
        InputType = style.InputType;

        int* values = stackalloc int[8];
        values[0] = (int)state.Purpose;
        values[1] = style.Flags;
        values[2] = state.LengthLimit;
        values[3] = style.Weight;
        values[4] = unchecked((int)style.Foreground);
        values[5] = unchecked((int)style.SelectionBackground);
        values[6] = unchecked((int)style.CaretColor);
        values[7] = (int)state.Alignment;

        string cssFamily = style.CssFamily;
        string? language = style.Language;
        fixed (char* familyPtr = cssFamily)
        fixed (char* langPtr = language)
        fixed (char* featuresPtr = style.Features)
        fixed (char* variationsPtr = style.Variations)
        {
            Browser.fuju_domweb_textfield_update(
                Id,
                values,
                state.FontSize,
                state.LineHeight,
                familyPtr,
                cssFamily.Length,
                langPtr,
                language?.Length ?? 0,
                state.LetterSpacing,
                featuresPtr,
                style.Features.Length,
                variationsPtr,
                style.Variations.Length);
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

    // Each answers whether the core took what the page reports: the page undoes an edit and gives back a focus it did not.
    internal bool DeliverTextReplaced(int start, int length, ReadOnlySpan<char> text) =>
        _disposed || _client.OnTextReplaced(start, length, text);

    internal bool DeliverSelectionChanged(int anchor, int caret) => _disposed || _client.OnSelectionChanged(anchor, caret);

    internal bool DeliverFocusChanged(bool focused) => _disposed || _client.OnFocusChanged(focused);

    internal bool DeliverCompositionChanged(bool composing) => _disposed || _client.OnCompositionChanged(composing);

    internal bool DeliverPaste()
    {
        if (!_disposed)
            _client.OnPaste();
        return true;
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
}
