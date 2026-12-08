using SkiaSharp;

namespace Alusekis.Api.Labels;

public enum ImageProblem
{
    None,

    /// <summary>Neither JPEG nor PNG, judged by the content.</summary>
    UnsupportedType,

    /// <summary>Looks like one of them but cannot be decoded, or is absurdly large in pixels.</summary>
    Broken,
}

/// <param name="Jpeg">The image to hand on, when <see cref="Problem"/> is none.</param>
public sealed record PreparedImage(ImageProblem Problem, byte[]? Jpeg = null);

/// <summary>
/// Checks an uploaded photo by its content and re-encodes it: the pixels are turned upright,
/// scaled down and written to a new JPEG, which carries none of the original metadata (EXIF,
/// position, camera). Everything stays in memory.
/// </summary>
public static class ImagePreparer
{
    /// <summary>Longest side of the image handed to the model.</summary>
    public const int MaxSide = 1280;

    /// <summary>Refused before decoding: a small file can claim a huge picture.</summary>
    public const long MaxPixels = 50_000_000;

    private const int JpegQuality = 85;

    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static PreparedImage Prepare(byte[] content)
    {
        if (!content.AsSpan().StartsWith(JpegSignature) && !content.AsSpan().StartsWith(PngSignature))
        {
            return new PreparedImage(ImageProblem.UnsupportedType);
        }

        var broken = new PreparedImage(ImageProblem.Broken);
        using var data = SKData.CreateCopy(content);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            return broken;
        }

        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
        {
            return broken;
        }

        using var decoded = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
        {
            return broken; // truncated or damaged
        }

        var scale = Math.Min(1f, (float)MaxSide / Math.Max(width, height));
        var scaled = new SKImageInfo(
            Math.Max(1, (int)(width * scale)),
            Math.Max(1, (int)(height * scale)),
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        using var resized = decoded.Resize(scaled, new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (resized is null)
        {
            return broken;
        }

        // The orientation lives in EXIF, which is dropped, so it is applied to the pixels here.
        var origin = codec.EncodedOrigin;
        var sideways = origin
            is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (outWidth, outHeight) = sideways ? (resized.Height, resized.Width) : (resized.Width, resized.Height);

        using var upright = new SKBitmap(new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(upright))
        {
            canvas.Clear(SKColors.White); // transparent PNG areas
            canvas.SetMatrix(Orientation(origin, outWidth, outHeight));
            canvas.DrawBitmap(resized, 0, 0, SKSamplingOptions.Default);
        }

        using var image = SKImage.FromBitmap(upright);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return jpeg is null ? broken : new PreparedImage(ImageProblem.None, jpeg.ToArray());
    }

    /// <summary>Maps the stored pixels to the upright picture of size <paramref name="w"/> x <paramref name="h"/>.</summary>
    private static SKMatrix Orientation(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
        _ => SKMatrix.Identity,
    };
}
