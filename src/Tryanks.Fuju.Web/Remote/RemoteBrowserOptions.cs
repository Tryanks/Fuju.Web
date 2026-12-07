using System.Net;
using Fuju.Imaging;
using Fuju.Typography;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>How <see cref="RemoteBrowserServer"/> listens, and what it measures and decodes with.</summary>
public sealed class RemoteBrowserOptions
{
    /// <summary>
    /// The address to listen on: the loopback address by default, so that only this computer's browsers can connect.
    /// Another address (<see cref="IPAddress.Any"/>, a network interface's) lets other computers connect; their pages
    /// are not a secure context over plain HTTP.
    /// </summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>The port to listen on; 0, the default, takes a free one (<see cref="RemoteBrowserServer.Port"/>).</summary>
    public int Port { get; init; }

    /// <summary>
    /// A text system that measures text the bundled fonts lack (Chinese, Japanese, Korean, emoji) with the system's own
    /// fonts, which the browser then draws in its own at that width: the application's platform's, such as
    /// <c>Fuju.Apple.Typography.CoreTextSystem</c>. Without one such text is given the width it usually has (an em for an
    /// ideograph or an emoji).
    /// </summary>
    public ITextSystem? FallbackTextSystem { get; init; }

    /// <summary>
    /// The decoder of the images the pages' windows show, such as the application's platform's
    /// (<c>Fuju.Apple.Imaging.ImageIODecoder</c>); without one, PNG images are decoded (<see cref="PngDecoder"/>) and others fail.
    /// </summary>
    public IImageDecoder? ImageDecoder { get; init; }
}
