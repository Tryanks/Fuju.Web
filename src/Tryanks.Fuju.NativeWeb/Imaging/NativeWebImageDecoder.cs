using System.Runtime.InteropServices;
using Fuju.Imaging;
using Fuju.Imaging.Png;
using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb.Imaging;

/// <summary>
/// Browser raster image decoder for <see cref="NativeWebPlatform"/>: handles PNG and APNG synchronously in C# via
/// <see cref="PngDecoder"/> and delegates other image formats (JPEG with EXIF orientation, animated/still WebP,
/// GIF, AVIF, etc.) asynchronously to the browser's native decoders.
/// </summary>
public sealed unsafe class NativeWebImageDecoder : IImageDecoder
{
    private readonly PngDecoder _png = new();
    private readonly NativeWebPlatform? _platform;

    /// <summary>Creates a web image decoder bound to the current <see cref="NativeWebPlatform"/> when decoding non-PNG formats.</summary>
    public NativeWebImageDecoder()
        : this(null)
    {
    }

    internal NativeWebImageDecoder(NativeWebPlatform? platform)
    {
        _platform = platform;
    }

    /// <inheritdoc/>
    public bool IsAsynchronous => true;

    /// <inheritdoc/>
    public ImageInfo ReadInfo(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new ImageDecodeException("The image data is empty or incomplete.");
        if (PngDecoder.IsPng(data))
            return _png.ReadInfo(data);
        throw new NotSupportedException("Synchronous decoding on the web is only supported for PNG; call ReadInfoAsync.");
    }

    /// <inheritdoc/>
    public DecodedImage Decode(ReadOnlySpan<byte> data, PixelSize desiredSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length < 4)
            throw new ImageDecodeException("The image data is empty or incomplete.");
        if (PngDecoder.IsPng(data))
            return _png.Decode(data, desiredSize, cancellationToken);
        throw new NotSupportedException("Synchronous decoding on the web is only supported for PNG; call DecodeAsync.");
    }

    /// <inheritdoc/>
    public ValueTask<ImageInfo> ReadInfoAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length < 4)
            throw new ImageDecodeException("The image data is empty or incomplete.");
        if (PngDecoder.IsPng(data.Span))
            return new ValueTask<ImageInfo>(_png.ReadInfo(data.Span));

        NativeWebPlatform platform = RequirePlatform();
        return new ValueTask<ImageInfo>(platform.ReadImageInfoAsync(data, cancellationToken));
    }

    /// <inheritdoc/>
    public ValueTask<DecodedImage> DecodeAsync(ReadOnlyMemory<byte> data, PixelSize desiredSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length < 4)
            throw new ImageDecodeException("The image data is empty or incomplete.");
        if (PngDecoder.IsPng(data.Span))
            return new ValueTask<DecodedImage>(_png.Decode(data.Span, desiredSize, cancellationToken));

        NativeWebPlatform platform = RequirePlatform();
        return new ValueTask<DecodedImage>(platform.DecodeImageAsync(data, desiredSize, cancellationToken));
    }

    private NativeWebPlatform RequirePlatform() =>
        _platform ?? NativeWebPlatform.Current
        ?? throw new InvalidOperationException("Decoding non-PNG images requires an active NativeWebPlatform.");
}
