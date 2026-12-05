using Fuju;
using Fuju.Graphics;
using Fuju.Imaging;
using Fuju.Input;
using Fuju.Platform;
using Fuju.Theming;
using Fuju.Typography;

[assembly: PlatformEntry("browser", typeof(Tryanks.Fuju.NativeWeb.NativeWebPlatform), PlatformEntryKind.Async)]

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// The DOM/CSS/SVG browser platform (<see cref="IPlatform"/>) for Fuju applications running on WebAssembly.
/// </summary>
public sealed class NativeWebPlatform : IPlatform, IDisposable
{
    /// <summary>
    /// Runs a Fuju application in the browser asynchronously until it exits.
    /// </summary>
    /// <param name="app">The application instance to start.</param>
    /// <returns>The application exit code.</returns>
    public static Task<int> RunAsync(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Task.FromResult(0);
    }

    /// <inheritdoc/>
    public ITextSystem TextSystem => throw new NotSupportedException("Host initialization happens in N2.");

    /// <inheritdoc/>
    public IImageDecoder? ImageDecoder => null;

    /// <inheritdoc/>
    public IClipboard? Clipboard => null;

    /// <inheritdoc/>
    public KeyModifiers PrimaryModifier => KeyModifiers.Control;

    /// <inheritdoc/>
    public bool SupportsMultipleWindows => true;

    /// <inheritdoc/>
    public bool OpensContextMenuOnRelease => false;

    /// <inheritdoc/>
    public SystemAppearance Appearance => default;

    /// <inheritdoc/>
    public Action? ObserveAppearance(Action? onChanged) => null;

    /// <inheritdoc/>
    public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events) =>
        throw new NotSupportedException("Host initialization happens in N2.");

    /// <inheritdoc/>
    public void Post(Action action) => ArgumentNullException.ThrowIfNull(action);

    /// <inheritdoc/>
    public void Run(Action onReady) => ArgumentNullException.ThrowIfNull(onReady);

    /// <inheritdoc/>
    public void Quit() { }

    /// <inheritdoc/>
    public void Dispose() { }
}
