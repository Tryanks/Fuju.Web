using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Fuju;
using Fuju.Imaging;
using Fuju.Platform;
using Fuju.Theming;
using Fuju.Typography;
using Tryanks.Fuju.Web.Imaging;
using Tryanks.Fuju.Web.Input;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.TextFields;
using Tryanks.Fuju.Web.Typography;

[assembly: PlatformEntry("browser", typeof(Tryanks.Fuju.Web.WebPlatform), PlatformEntryKind.Async)]

namespace Tryanks.Fuju.Web;

/// <summary>
/// The <see cref="IPlatform"/> of the browser rendered with DOM, CSS, and SVG elements.
/// </summary>
public sealed class WebPlatform : IPlatform, IPlatformLocale, IPlatformUriLauncher, IPlatformSettingsStore, IPlatformStorageAccess, IDisposable
{
    private const int InitialScratchChars = 256;

    private static readonly Task<bool> s_uriOpened = Task.FromResult(true);
    private static readonly Task<bool> s_uriRefused = Task.FromResult(false);

    private static WebPlatform? s_current;

    private ITextSystem? _textSystem;
    private WebTextSystem? _ownedTextSystem;
    private readonly Dictionary<int, WebWindow> _windows = [];
    private readonly Dictionary<int, IWebSurface> _surfaces = [];
    private readonly Dictionary<int, WebTextField> _textFields = [];
    private string? _settingsPrefix;
    private readonly Dictionary<int, TaskCompletionSource<(int Status, byte[]? Bytes)>> _pendingFetches = [];
    private readonly Dictionary<int, TaskCompletionSource<int>> _pendingFonts = [];
    private readonly Dictionary<int, PendingImageDecode> _pendingImages = [];
    private readonly WebImageDecoder _imageDecoder;
    private readonly Lock _postLock = new();
    private readonly Queue<Action> _posted = new();
    private readonly TaskCompletionSource<int> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebClipboard? _clipboard;
    private readonly WebFiles _files;
    private Browser.PageFlags _page;
    private unsafe char* _scratch;
    private int _scratchChars;
    private bool _drainPending;
    private bool _started;
    private bool _stopped;
    private bool _disposed;
    private bool _rebuildPosted;
    private int _nextWindowId;
    private int _nextFetchId;
    private int _nextFontId;
    private int _nextImageId;
    private int _nextTextFieldId;
    private Action? _appearanceChanged;
    private ExceptionDispatchInfo? _error;

    /// <summary>Creates the platform. Call <see cref="StartAsync"/> before creating windows.</summary>
    /// <param name="textSystem">Optional custom text system; when <see langword="null"/>, a <see cref="WebTextSystem"/> is created.</param>
    public WebPlatform(ITextSystem? textSystem = null)
    {
        if (s_current is not null && !s_current._disposed)
            throw new InvalidOperationException("A page has one WebPlatform; dispose the current one first.");
        _textSystem = textSystem;
        _imageDecoder = new WebImageDecoder(this);
        _files = new WebFiles(this);
        s_current = this;
    }

    /// <summary>
    /// Starts the platform, opens the application's main window, and returns when the application exits.
    /// </summary>
    /// <param name="app">The application to run.</param>
    /// <returns>The exit code.</returns>
    public static Task<int> RunAsync(App app) => RunAsync(app, null);

    /// <summary>Starts the platform with a caller-supplied text system.</summary>
    /// <param name="app">The application to run.</param>
    /// <param name="textSystem">The text system, owned by the caller.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(App app, ITextSystem? textSystem)
    {
        ArgumentNullException.ThrowIfNull(app);
        var platform = new WebPlatform(textSystem);
        try
        {
            await platform.StartAsync().ConfigureAwait(false);
            using AppSession session = App.Start(app, platform);
            session.OpenMainWindow();
            int endedCode = await platform.WhenEnded.ConfigureAwait(false);
            return session.ExitCode != 0 ? session.ExitCode : endedCode;
        }
        catch (Exception e)
        {
            if (platform._error is null)
                platform.ReportFailure(e);
            throw;
        }
        finally
        {
            platform.Dispose();
        }
    }

    /// <summary>Whether the page is a secure context (HTTPS or localhost).</summary>
    public bool IsSecureContext => (_page & Browser.PageFlags.SecureContext) != 0;

    /// <summary>What the windows' sinks do with the core's <c>contentChanged</c> hint, as the page asked.</summary>
    internal ContentHintMode ContentHint =>
        (_page & Browser.PageFlags.VerifyContentHint) != 0 ? ContentHintMode.Verify
        : (_page & Browser.PageFlags.IgnoreContentHint) != 0 ? ContentHintMode.Ignore
        : ContentHintMode.Use;

    /// <summary>Creates the sink a window or popup paints into, set up as the page asked.</summary>
    internal DomPaintSink CreatePaintSink(int surfaceId)
    {
        var sink = new DomPaintSink(surfaceId, TextSystem) { ContentHint = ContentHint };
        sink.ContentMismatch = node => Browser.Log(3,
            "Fuju: a node painted as unchanged sent other content than before (" + node.GetType().Name + " '" + node.TestIdentifier + "').");
        return sink;
    }

    /// <summary>A task that completes when the application ends.</summary>
    public Task<int> WhenEnded => _ended.Task;

    /// <inheritdoc />
    public IImageDecoder? ImageDecoder => _imageDecoder;

    /// <inheritdoc />
    public ITextSystem TextSystem => EnsureTextSystem();

    private ITextSystem EnsureTextSystem()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_textSystem is not null)
            return _textSystem;
        _ownedTextSystem ??= new WebTextSystem();
        _textSystem = _ownedTextSystem;
        return _textSystem;
    }

    /// <inheritdoc />
    public IClipboard? Clipboard => _clipboard;

    /// <inheritdoc />
    public bool CanOpenUris => true;

    /// <inheritdoc />
    public unsafe Task<bool> OpenUriAsync(Uri uri, IPlatformWindow? owner)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (_scratch == null || _disposed || !uri.IsAbsoluteUri || string.Equals(uri.Scheme, "javascript", StringComparison.OrdinalIgnoreCase))
            return s_uriRefused;
        string text = uri.AbsoluteUri;
        int result;
        fixed (char* chars = text)
            result = Browser.fuju_domweb_open_uri(chars, text.Length);
        return result > 0 ? s_uriOpened : s_uriRefused;
    }

    /// <inheritdoc />
    public KeyModifiers PrimaryModifier => (_page & Browser.PageFlags.ApplePlatform) != 0 ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <inheritdoc />
    public ScrollProfile WheelScrollProfile => PrimaryModifier == KeyModifiers.Meta ? ScrollProfile.MacOS : ScrollProfile.Windows;

    /// <inheritdoc />
    public UiLocale Locale
    {
        get
        {
            int length = IsDisconnected ? 0 : Browser.fuju_domweb_locale();
            return length <= 0 ? UiLocale.System : BrowserLocale.Read(new string(Scratch(0, length))) ?? UiLocale.System;
        }
    }

    /// <inheritdoc />
    public unsafe SystemAppearance Appearance
    {
        get
        {
            if (_scratch == null || _disposed)
                return default;
            double* v = stackalloc double[Browser.AppearanceValues];
            new Span<double>(v, Browser.AppearanceValues).Clear();
            Browser.fuju_domweb_appearance(v);
            int flags = (int)v[0];
            Color At(int index) => new((float)v[1 + index * 4], (float)v[2 + index * 4], (float)v[3 + index * 4], (float)v[4 + index * 4]);
            HighContrastColors? palette = (flags & 4) == 0 ? null : new HighContrastColors(At(1), At(2), At(3), At(4), At(5), At(6), At(7), At(8));
            return new SystemAppearance(
                IsDark: (flags & 1) != 0,
                IsHighContrast: (flags & 2) != 0,
                ReducesMotion: (flags & 8) != 0,
                AccentColor: (flags & 16) != 0 ? At(0) : null,
                HighContrastColors: palette);
        }
    }

    /// <inheritdoc />
    public unsafe void ObserveAppearance(Action? changed)
    {
        _appearanceChanged = changed;
        if (_scratch != null && !_disposed)
            Browser.fuju_domweb_observe_appearance(changed is null ? 0 : 1);
    }

    /// <inheritdoc />
    public Task<StorageItem?> RestoreAsync(string token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        return _files.RestoreAsync(token, cancellationToken);
    }

    internal IReadOnlyCollection<WebWindow> Windows => _windows.Values;

    internal static WebPlatform? Current => s_current;

    /// <summary>
    /// Connects to the page and loads bundled fonts before windows are created.
    /// </summary>
    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            return;
        Connect();
        await LoadBundledFontsAsync().ConfigureAwait(false);
        _started = true;
    }

    private async Task LoadBundledFontsAsync()
    {
        ITextSystem textSystem = EnsureTextSystem();
        try
        {
            await LoadManifestFontsAsync(textSystem).ConfigureAwait(false);
        }
        finally
        {
            // Every face added from now on (by the application, at any time) becomes a FontFace too, whether or not
            // the page has a manifest. One that finishes loading after the windows opened repaints them.
            if (textSystem is WebTextSystem webText)
            {
                var pending = new List<FontFaceRegistration>();
                webText.DrainPendingRegistrations(pending);
                foreach (FontFaceRegistration reg in pending)
                    _ = RegisterLateFontAsync(reg);
                webText.SetRegistrationHandler(reg => _ = RegisterLateFontAsync(reg));
            }
        }
    }

    private async Task LoadManifestFontsAsync(ITextSystem textSystem)
    {
        (int status, byte[]? manifest) = await FetchBytesAsync("./fuju-fonts.json").ConfigureAwait(false);
        if (status == 404 || manifest is null || manifest.Length == 0)
            return;
        if (status != 0)
        {
            Browser.Log(1, $"Fuju: Failed to load fuju-fonts.json (status {status}).");
            return;
        }

        List<string> urls = ParseFontManifest(manifest);
        if (urls.Count == 0)
            return;

        var tasks = new Task<(int Status, byte[]? Bytes)>[urls.Count];
        for (int i = 0; i < urls.Count; i++)
            tasks[i] = FetchBytesAsync(urls[i]);
        (int Status, byte[]? Bytes)[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        List<Task<int>>? registerTasks = null;
        var pending = new List<FontFaceRegistration>();
        for (int i = 0; i < results.Length; i++)
        {
            (int fontStatus, byte[]? bytes) = results[i];
            if (fontStatus != 0 || bytes is null || bytes.Length == 0)
            {
                Browser.Log(1, $"Fuju: Failed to load bundled font '{urls[i]}' (status {fontStatus}).");
                continue;
            }

            textSystem.AddFont(bytes);
            if (textSystem is WebTextSystem webText)
            {
                webText.DrainPendingRegistrations(pending);
                foreach (FontFaceRegistration reg in pending)
                {
                    registerTasks ??= [];
                    registerTasks.Add(RegisterFontAsync(reg));
                }
                pending.Clear();
            }
            else
            {
                global::Fuju.Imaging.SvgFontFamilies.AddFontData(bytes);
            }
        }

        if (registerTasks is { Count: > 0 })
            await Task.WhenAll(registerTasks).ConfigureAwait(false);
    }

    /// <summary>
    /// Registers a face added after start-up and, once the page has it, repaints every surface from scratch: text drawn
    /// before the face arrived was laid out on the page in another font.
    /// </summary>
    private async Task RegisterLateFontAsync(FontFaceRegistration reg)
    {
        int status;
        try
        {
            status = await RegisterFontAsync(reg).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (status == 0 && !_rebuildPosted)
        {
            _rebuildPosted = true;
            Post(RebuildSurfaces);
        }
    }

    private void RebuildSurfaces()
    {
        _rebuildPosted = false;
        if (_disposed || _stopped || _surfaces.Count == 0)
            return;
        var surfaces = new IWebSurface[_surfaces.Count];
        _surfaces.Values.CopyTo(surfaces, 0);
        foreach (IWebSurface surface in surfaces)
            surface.RebuildPresentation();
    }

    private unsafe Task<int> RegisterFontAsync(in FontFaceRegistration reg)
    {
        if (_disposed || _scratch == null)
            return Task.FromResult(0);
        int id = ++_nextFontId;
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingFonts.Add(id, tcs);
        fixed (char* familyPtr = reg.CssFamily)
        fixed (byte* dataPtr = reg.Data)
        {
            Browser.fuju_domweb_font_register(
                id,
                familyPtr,
                reg.CssFamily.Length,
                dataPtr,
                reg.Data.Length,
                reg.IsVariable ? 1 : 0,
                reg.MinWeight,
                reg.MaxWeight,
                reg.Weight,
                reg.Italic ? 1 : 0);
        }
        return tcs.Task;
    }

    private static List<string> ParseFontManifest(byte[] json)
    {
        var urls = new List<string>();
        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartArray)
                return urls;
            while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
            {
                if (reader.TokenType == System.Text.Json.JsonTokenType.String && reader.GetString() is { Length: > 0 } url)
                    urls.Add(url);
            }
        }
        catch (System.Text.Json.JsonException e)
        {
            Browser.Log(1, "Fuju: Invalid fuju-fonts.json manifest: " + e.Message);
        }

        return urls;
    }

    internal unsafe Task<(int Status, byte[]? Bytes)> FetchBytesAsync(string url)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        ObjectDisposedException.ThrowIf(_disposed, this);
        int id = ++_nextFetchId;
        var tcs = new TaskCompletionSource<(int Status, byte[]? Bytes)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingFetches.Add(id, tcs);
        fixed (char* ptr = url)
            Browser.fuju_domweb_fetch_bytes(id, ptr, url.Length);
        return tcs.Task;
    }

    /// <inheritdoc />
    public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
            throw new InvalidOperationException("Await WebPlatform.StartAsync before creating windows.");
        int id = ++_nextWindowId;
        var window = new WebWindow(this, id, options, events, isMain: _windows.Count == 0);
        _windows.Add(id, window);
        _surfaces.Add(id, window);
        return window;
    }

    internal WebPopup CreatePopup(IWebPopupOwner owner, in PopupRequest request, IWindowEvents events)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int id = ++_nextWindowId;
        var popup = new WebPopup(this, owner, id, request, events);
        _surfaces.Add(id, popup);
        return popup;
    }

    /// <inheritdoc />
    public void Run(Action onReady)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
            throw new InvalidOperationException("Await WebPlatform.StartAsync before running.");
        Guard(onReady);
    }

    /// <summary>Runs <paramref name="onReady"/> and returns a task that completes when the platform quits.</summary>
    public Task RunAsync(Action onReady)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
            throw new InvalidOperationException("Await WebPlatform.StartAsync before running.");
        Guard(onReady);
        return _ended.Task;
    }

    /// <inheritdoc />
    public unsafe void Quit()
    {
        if (_stopped)
            return;
        Stop();
        CloseAllWindows();
        Browser.fuju_domweb_report_exit(0, 0, null, 0);
        _ended.TrySetResult(0);
    }

    /// <inheritdoc />
    public unsafe void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        bool wake;
        lock (_postLock)
        {
            if (_stopped || _disposed)
                return;
            _posted.Enqueue(action);
            wake = !_drainPending;
            _drainPending = true;
        }
        if (wake && _scratch != null)
            Browser.fuju_domweb_post_wake();
    }

    /// <summary>Stops the platform and releases host resources.</summary>
    public unsafe void Dispose()
    {
        if (_disposed)
            return;
        Stop();
        CloseAllWindows();
        if (_scratch != null && _appearanceChanged is not null)
            Browser.fuju_domweb_observe_appearance(0);
        _appearanceChanged = null;
        _disposed = true;
        foreach (TaskCompletionSource<(int Status, byte[]? Bytes)> pending in _pendingFetches.Values)
            pending.TrySetCanceled();
        _pendingFetches.Clear();
        foreach (TaskCompletionSource<int> pending in _pendingFonts.Values)
            pending.TrySetCanceled();
        _pendingFonts.Clear();
        foreach (PendingImageDecode pending in _pendingImages.Values)
            pending.Cancel();
        _pendingImages.Clear();
        _files.CancelAll();
        _ownedTextSystem?.Dispose();
        _ownedTextSystem = null;
        if (_scratch != null)
        {
            NativeMemory.Free(_scratch);
            _scratch = null;
        }
        if (s_current == this)
            s_current = null;
    }

    internal static TimeSpan PageTime(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    internal bool IsStopped => _stopped;

    internal unsafe bool IsDisconnected => _scratch == null || _disposed;

    internal WebFiles Files => _files;

    internal string StorageName(string suffix) => (_settingsPrefix ??= ResolveSettingsPrefix()) + "." + suffix;

    internal unsafe string? ReadSetting(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (_disposed || _scratch == null)
            return null;
        string storageKey = SettingsKey(key);
        int length;
        fixed (char* ptr = storageKey)
            length = Browser.fuju_domweb_storage_get(ptr, storageKey.Length);
        return length < 0 ? null : new string(Scratch(0, length));
    }

    internal unsafe void WriteSetting(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (_disposed || _scratch == null)
            return;
        string storageKey = SettingsKey(key);
        if (value is null)
        {
            fixed (char* ptr = storageKey)
                Browser.fuju_domweb_storage_remove(ptr, storageKey.Length);
            return;
        }

        fixed (char* kPtr = storageKey)
        fixed (char* vPtr = value)
            Browser.fuju_domweb_storage_set(kPtr, storageKey.Length, vPtr, value.Length);
    }

    string? IPlatformSettingsStore.ReadSetting(string key) => ReadSetting(key);

    void IPlatformSettingsStore.WriteSetting(string key, string? value) => WriteSetting(key, value);

    internal string SettingsKey(string key) => (_settingsPrefix ??= ResolveSettingsPrefix()) + ".settings." + key;

    /// <summary>The runtime configuration option the build sets to the application's id (Tryanks.Fuju.Web.targets).</summary>
    internal const string ApplicationIdOption = "Tryanks.Fuju.Web.ApplicationId";

    /// <summary>
    /// The prefix of the application's keys in the page's storage: the id the build configured, else the entry
    /// program's name, else <c>app</c>.
    /// </summary>
    internal static string ResolveSettingsPrefix() =>
        ResolveSettingsPrefix(AppContext.GetData(ApplicationIdOption) as string, Environment.GetCommandLineArgs());

    internal static string ResolveSettingsPrefix(string? configured, string[] arguments)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim();
        string name = arguments.Length > 0 ? Path.GetFileNameWithoutExtension(arguments[0]) : "";
        return string.IsNullOrWhiteSpace(name) ? "app" : name;
    }

    internal void OnWindowClosed(WebWindow window)
    {
        _windows.Remove(window.Id);
        _surfaces.Remove(window.Id);
    }

    internal void OnSurfaceClosed(int id) => _surfaces.Remove(id);

    internal unsafe ReadOnlySpan<char> Scratch(int start, int length) =>
        start < 0 || length < 0 || start + length > _scratchChars ? default : new ReadOnlySpan<char>(_scratch + start, length);

    internal static void ReportCallbackError(Exception exception)
    {
        WebPlatform? platform = s_current;
        if (platform is null)
        {
            Browser.Log(2, "Fuju: " + exception.ToString());
            return;
        }
        platform.Fail(exception);
    }

    private void Fail(Exception exception)
    {
        if (_error is not null)
            return;
        _error = ExceptionDispatchInfo.Capture(exception);
        Stop();
        ReportFailure(exception);
        _ended.TrySetException(exception);
    }

    private unsafe void ReportFailure(Exception exception)
    {
        string message = exception.ToString();
        fixed (char* text = message)
            Browser.fuju_domweb_report_exit(1, 1, text, message.Length);
    }

    private void Stop()
    {
        lock (_postLock)
        {
            _stopped = true;
            _posted.Clear();
        }
    }

    private void CloseAllWindows()
    {
        if (_windows.Count == 0)
            return;
        WebWindow[] open = new WebWindow[_windows.Count];
        _windows.Values.CopyTo(open, 0);
        foreach (WebWindow window in open)
            window.CloseFromPlatform();
    }

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private unsafe void Connect()
    {
        if (_scratch != null)
            return;
        _scratch = (char*)NativeMemory.Alloc(InitialScratchChars, sizeof(char));
        _scratchChars = InitialScratchChars;
        void** callbacks = stackalloc void*[Browser.Callbacks.Count];
        callbacks[Browser.Callbacks.Frame] = (delegate* unmanaged<int, double, void>)&OnFrame;
        callbacks[Browser.Callbacks.Resize] = (delegate* unmanaged<int, double, double, int, int, double, void>)&OnResize;
        callbacks[Browser.Callbacks.Pointer] = (delegate* unmanaged<int, int, int, int, int, int, double, double, int, void>)&OnPointer;
        callbacks[Browser.Callbacks.Wheel] = (delegate* unmanaged<int, double, double, double, double, int, int, int, void>)&OnWheel;
        callbacks[Browser.Callbacks.Key] = (delegate* unmanaged<int, int, int, int, int, int, int>)&OnKey;
        callbacks[Browser.Callbacks.Text] = (delegate* unmanaged<int, int, int, int, int, void>)&OnText;
        callbacks[Browser.Callbacks.Focus] = (delegate* unmanaged<int, int, void>)&OnFocus;
        callbacks[Browser.Callbacks.Clipboard] = (delegate* unmanaged<int, int, int, void>)&OnClipboard;
        callbacks[Browser.Callbacks.Posted] = (delegate* unmanaged<void>)&OnPosted;
        callbacks[Browser.Callbacks.Scratch] = (delegate* unmanaged<int, nint>)&OnScratch;
        callbacks[Browser.Callbacks.Appearance] = (delegate* unmanaged<void>)&OnAppearance;
        callbacks[Browser.Callbacks.Fetch] = (delegate* unmanaged<int, int, int, void>)&OnFetch;
        callbacks[Browser.Callbacks.Image] = (delegate* unmanaged<int, int, int, int, int, int, int, int, void>)&OnImage;
        callbacks[Browser.Callbacks.CloseRequested] = (delegate* unmanaged<int, void>)&OnCloseRequested;
        callbacks[Browser.Callbacks.SafeArea] = (delegate* unmanaged<int, double, double, double, double, double, double, double, double, void>)&OnSafeArea;
        callbacks[Browser.Callbacks.Accessibility] = (delegate* unmanaged<int, int, int, int, int, void>)&OnAccessibility;
        callbacks[Browser.Callbacks.State] = (delegate* unmanaged<int, int, void>)&OnState;
        callbacks[Browser.Callbacks.File] = (delegate* unmanaged<int, int, int, double, int, void>)&OnFile;
        callbacks[Browser.Callbacks.Font] = (delegate* unmanaged<int, int, void>)&OnFont;
        callbacks[Browser.Callbacks.Drop] = (delegate* unmanaged<int, int, double, double, int, int, int, int, int>)&OnDrop;
        callbacks[Browser.Callbacks.Pinch] = (delegate* unmanaged<int, int, double, double, double, double, void>)&OnPinch;
        callbacks[Browser.Callbacks.TextField] = (delegate* unmanaged<int, int, int, int, int, void>)&OnTextField;
        _page = Browser.fuju_domweb_init(callbacks, Browser.Callbacks.Count, _scratch, _scratchChars);
        _clipboard = new WebClipboard(this);
        if (_appearanceChanged is not null)
            Browser.fuju_domweb_observe_appearance(1);
    }

    private void RunPostedActions()
    {
        int count;
        lock (_postLock)
        {
            _drainPending = false;
            count = _posted.Count;
        }

        for (int i = 0; i < count; i++)
        {
            Action? action;
            lock (_postLock)
            {
                if (_stopped || !_posted.TryDequeue(out action))
                    return;
            }
            action();
        }
    }

    private static IWebSurface? Surface(int id)
    {
        WebPlatform? platform = s_current;
        if (platform is null || platform._stopped)
            return null;
        return platform._surfaces.TryGetValue(id, out IWebSurface? surface) ? surface : null;
    }

    private static WebWindow? Window(int id)
    {
        WebPlatform? platform = s_current;
        if (platform is null || platform._stopped)
            return null;
        return platform._windows.TryGetValue(id, out WebWindow? window) ? window : null;
    }

    [UnmanagedCallersOnly]
    private static void OnFrame(int id, double time)
    {
        try
        {
            Surface(id)?.DeliverFrame(PageTime(time));
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnResize(int id, double cssWidth, double cssHeight, int pixelWidth, int pixelHeight, double ratio)
    {
        try
        {
            Surface(id)?.DeliverResize(cssWidth, cssHeight, pixelWidth, pixelHeight, ratio);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPointer(int id, int kind, int pointerId, int pointerType, int button, int clickCount, double x, double y, int modifiers)
    {
        try
        {
            Surface(id)?.DeliverPointer(kind, (uint)pointerId, pointerType, button, clickCount, x, y, modifiers);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnDrop(int id, int phase, double x, double y, int copy, int modifiers, int batch, int sequence)
    {
        try
        {
            if (Surface(id) is { IsClosed: false, DropTarget: { } target })
                return target.Deliver(phase, x, y, copy, modifiers, batch, sequence);
            if (batch > 0)
                Browser.fuju_domweb_file_release(batch);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static void OnPinch(int id, int phase, double x, double y, double scale, double degrees)
    {
        try
        {
            Surface(id)?.DeliverPinch(PinchMapping.Map(phase, x, y, scale, degrees));
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWheel(int id, double x, double y, double deltaX, double deltaY, int deltaMode, int notched, int modifiers)
    {
        try
        {
            Surface(id)?.DeliverWheel(x, y, deltaX, deltaY, deltaMode, notched != 0, modifiers);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnKey(int id, int up, int codeLength, int keyLength, int modifiers, int repeat)
    {
        try
        {
            WebWindow? window = Window(id);
            if (window is null)
                return 0;
            WebPlatform platform = s_current!;
            return window.DeliverKey(up != 0, platform.Scratch(0, codeLength), platform.Scratch(codeLength, keyLength), modifiers, repeat != 0) ? 1 : 0;
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnText(int id, int kind, int length, int selectionStart, int selectionLength)
    {
        try
        {
            Window(id)?.DeliverText(kind, s_current!.Scratch(0, length), selectionStart, selectionLength);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFocus(int id, int focused)
    {
        try
        {
            Window(id)?.DeliverFocus(focused != 0);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnClipboard(int request, int status, int length)
    {
        try
        {
            WebPlatform? platform = s_current;
            platform?._clipboard?.Complete(request, status, platform.Scratch(0, length));
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPosted()
    {
        try
        {
            s_current?.RunPostedActions();
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnCloseRequested(int id)
    {
        try
        {
            Surface(id)?.DeliverCloseRequested();
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnSafeArea(int id, double sTop, double sRight, double sBottom, double sLeft, double kTop, double kRight, double kBottom, double kLeft)
    {
        try
        {
            Window(id)?.DeliverSafeArea(
                new Edges((float)sLeft, (float)sTop, (float)sRight, (float)sBottom),
                new Edges((float)kLeft, (float)kTop, (float)kRight, (float)kBottom));
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnState(int id, int state)
    {
        try
        {
            Window(id)?.DeliverState((WindowState)state);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnAccessibility(int id, int idLow, int idHigh, int actionKind, int payloadLength)
    {
        try
        {
            WebWindow? window = Window(id);
            if (window is null)
                return;
            WebPlatform platform = s_current!;
            ulong elementId = ((ulong)(uint)idHigh << 32) | (uint)idLow;
            window.DeliverAccessibilityAction(elementId, actionKind, payloadLength > 0 ? platform.Scratch(0, payloadLength) : default);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFile(int request, int status, int handle, double number, int length)
    {
        try
        {
            WebPlatform? platform = s_current;
            platform?._files.Complete(request, status, handle, number, length > 0 ? platform.Scratch(0, length) : default);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFont(int request, int status)
    {
        try
        {
            WebPlatform? platform = s_current;
            if (platform is not null && platform._pendingFonts.Remove(request, out TaskCompletionSource<int>? pending))
                pending.TrySetResult(status);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    internal WebTextField? CreateTextField(int surfaceId, int rootWindowId, INativeTextFieldClient client)
    {
        if (_disposed || _stopped)
            return null;
        int id = ++_nextTextFieldId;
        var field = new WebTextField(this, id, surfaceId, rootWindowId, client);
        _textFields.Add(id, field);
        return field;
    }

    internal void UnregisterTextField(int id) => _textFields.Remove(id);

    [UnmanagedCallersOnly]
    private static void OnTextField(int fieldId, int kind, int arg0, int arg1, int length)
    {
        try
        {
            WebPlatform? platform = s_current;
            if (platform is null || platform._stopped || !platform._textFields.TryGetValue(fieldId, out WebTextField? field))
                return;
            switch (kind)
            {
                case 0:
                    field.DeliverTextReplaced(arg0, arg1, length > 0 ? platform.Scratch(0, length) : default);
                    break;
                case 1:
                    field.DeliverSelectionChanged(arg0, arg1);
                    break;
                case 2:
                    field.DeliverFocusChanged(arg0 != 0);
                    break;
                case 3:
                    field.DeliverCompositionChanged(arg0 != 0);
                    break;
            }
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnAppearance()
    {
        try
        {
            WebPlatform? platform = s_current;
            if (platform is not null && !platform._stopped)
                platform._appearanceChanged?.Invoke();
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnFetch(int request, int status, int byteLength)
    {
        try
        {
            WebPlatform? platform = s_current;
            if (platform is null || !platform._pendingFetches.Remove(request, out TaskCompletionSource<(int Status, byte[]? Bytes)>? pending))
                return;
            byte[]? bytes = null;
            if (status == 0 && platform._scratch != null && byteLength >= 0)
            {
                bytes = byteLength == 0
                    ? []
                    : new ReadOnlySpan<byte>((byte*)platform._scratch, byteLength).ToArray();
            }

            pending.TrySetResult((status, bytes));
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    internal unsafe Task<ImageInfo> ReadImageInfoAsync(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        int id = ++_nextImageId;
        var pending = PendingImageDecode.ForInfo(token, () => _pendingImages.Remove(id));
        _pendingImages.Add(id, pending);
        fixed (byte* ptr = data.Span)
            Browser.fuju_domweb_image_info(id, ptr, data.Length);
        return pending.InfoTask;
    }

    internal unsafe Task<DecodedImage> DecodeImageAsync(ReadOnlyMemory<byte> data, PixelSize desiredSize, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        int id = ++_nextImageId;
        var pending = PendingImageDecode.ForDecode(token, () => _pendingImages.Remove(id));
        _pendingImages.Add(id, pending);
        fixed (byte* ptr = data.Span)
            Browser.fuju_domweb_image_decode(id, ptr, data.Length, desiredSize.Width, desiredSize.Height);
        return pending.DecodeTask;
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnImage(int request, int kind, int a, int b, int c, int d, int e, int f)
    {
        try
        {
            WebPlatform? platform = s_current;
            if (platform is null || !platform._pendingImages.TryGetValue(request, out PendingImageDecode? pending))
                return;
            pending.Handle(platform, request, kind, a, b, c, d, e, f);
        }
        catch (Exception ex)
        {
            ReportCallbackError(ex);
        }
    }

    private sealed class PendingImageDecode
    {
        private readonly CancellationTokenRegistration _registration;
        private readonly Action _remove;
        private readonly TaskCompletionSource<ImageInfo>? _infoTcs;
        private readonly TaskCompletionSource<DecodedImage>? _decodeTcs;
        private int _width;
        private int _height;
        private int _intrinsicWidth;
        private int _intrinsicHeight;
        private int _loopCount;
        private ImageFrame[]? _frames;
        private int _finished;

        private PendingImageDecode(CancellationToken token, Action remove, TaskCompletionSource<ImageInfo>? infoTcs, TaskCompletionSource<DecodedImage>? decodeTcs)
        {
            _remove = remove;
            _infoTcs = infoTcs;
            _decodeTcs = decodeTcs;
            if (token.CanBeCanceled)
                _registration = token.Register(Cancel);
        }

        public Task<ImageInfo> InfoTask => _infoTcs!.Task;

        public Task<DecodedImage> DecodeTask => _decodeTcs!.Task;

        public static PendingImageDecode ForInfo(CancellationToken token, Action remove) =>
            new(token, remove, new TaskCompletionSource<ImageInfo>(TaskCreationOptions.RunContinuationsAsynchronously), null);

        public static PendingImageDecode ForDecode(CancellationToken token, Action remove) =>
            new(token, remove, null, new TaskCompletionSource<DecodedImage>(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Cancel()
        {
            if (Interlocked.Exchange(ref _finished, 1) != 0)
                return;
            _remove();
            _registration.Dispose();
            _infoTcs?.TrySetCanceled();
            _decodeTcs?.TrySetCanceled();
        }

        public unsafe void Handle(WebPlatform platform, int request, int kind, int a, int b, int c, int d, int e, int f)
        {
            if (Volatile.Read(ref _finished) != 0)
                return;
            try
            {
                switch (kind)
                {
                    case 0:
                        string msg = a > 0 ? new string(platform.Scratch(0, a)) : "The image could not be decoded.";
                        FinishError(new ImageDecodeException(msg));
                        break;

                    case 1:
                        FinishInfo(new ImageInfo(a, b, c != 0));
                        break;

                    case 2:
                        _width = a;
                        _height = b;
                        _intrinsicWidth = c;
                        _intrinsicHeight = d;
                        int frameCount = Math.Max(1, e);
                        _loopCount = Math.Max(0, f);
                        _frames = new ImageFrame[frameCount];
                        break;

                    case 3:
                        if (_frames is null || (uint)a >= (uint)_frames.Length)
                            throw new ImageDecodeException("Invalid decoded frame index.");
                        int expectedBytes = checked(_width * _height * 4);
                        if (c != expectedBytes || platform._scratch == null)
                            throw new ImageDecodeException("Decoded frame buffer size mismatch.");
                        var pixels = new byte[expectedBytes];
                        new ReadOnlySpan<byte>((byte*)platform._scratch, expectedBytes).CopyTo(pixels);
                        ImagePixels.Premultiply(pixels);
                        int duration = _frames.Length > 1 ? ImagePixels.FrameDuration(b) : 0;
                        _frames[a] = new ImageFrame(pixels, duration);
                        break;

                    case 4:
                        if (_frames is null || Array.IndexOf(_frames, null) >= 0)
                            throw new ImageDecodeException("The decoded image has missing frames.");
                        FinishDecode(new DecodedImage(_width, _height, _intrinsicWidth, _intrinsicHeight, _frames, _loopCount));
                        break;
                }
            }
            catch (Exception ex) when (ex is ImageDecodeException)
            {
                FinishError(ex);
            }
            catch (Exception ex)
            {
                FinishError(new ImageDecodeException("The image could not be decoded.", ex));
            }

            void FinishInfo(ImageInfo info)
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0)
                    return;
                platform._pendingImages.Remove(request);
                _registration.Dispose();
                _infoTcs?.TrySetResult(info);
            }

            void FinishDecode(DecodedImage image)
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0)
                    return;
                platform._pendingImages.Remove(request);
                _registration.Dispose();
                _decodeTcs?.TrySetResult(image);
            }

            void FinishError(Exception err)
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0)
                    return;
                platform._pendingImages.Remove(request);
                _registration.Dispose();
                _infoTcs?.TrySetException(err);
                _decodeTcs?.TrySetException(err);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static unsafe nint OnScratch(int chars)
    {
        WebPlatform? platform = s_current;
        if (platform is null || chars <= 0)
            return 0;
        try
        {
            int capacity = Math.Max(chars, platform._scratchChars * 2);
            char* scratch = (char*)NativeMemory.Realloc(platform._scratch, (nuint)capacity * sizeof(char));
            platform._scratch = scratch;
            platform._scratchChars = capacity;
            return (nint)scratch;
        }
        catch (OutOfMemoryException)
        {
            return 0;
        }
    }
}
