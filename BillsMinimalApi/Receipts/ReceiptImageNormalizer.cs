using SkiaSharp;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Normalizes uploaded receipt images before sending them to a vision model:
/// bakes EXIF orientation into pixel order, scales oversized images so the
/// longest edge is at most <see cref="MaxEdge"/> pixels, and re-encodes as
/// baseline JPEG at <see cref="JpegQuality"/> while passing small upright
/// JPEGs and unreadable inputs through untouched.
/// </summary>
public static class ReceiptImageNormalizer
{
    public const int MaxEdge = 1600;

    public const int JpegQuality = 80;

    public const int PassThroughMaxBytes = 250 * 1024;

    public static ReceiptImage Normalize(ReceiptImage image)
    {
        if (image.Bytes.Length == 0)
        {
            return image;
        }

        using var stream = new SKMemoryStream(image.Bytes);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            return image;
        }

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0)
        {
            return image;
        }

        var origin = codec.EncodedOrigin;
        bool isJpeg = string.Equals(image.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase);
        bool isUpright = origin == SKEncodedOrigin.TopLeft;
        int rawMaxEdge = Math.Max(info.Width, info.Height);

        if (isJpeg && isUpright && rawMaxEdge <= MaxEdge && image.Bytes.Length <= PassThroughMaxBytes)
        {
            return image;
        }

        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
        {
            return image;
        }

        bool swapsAxes = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;

        int orientedWidth = swapsAxes ? decoded.Height : decoded.Width;
        int orientedHeight = swapsAxes ? decoded.Width : decoded.Height;
        int orientedMaxEdge = Math.Max(orientedWidth, orientedHeight);

        int targetWidth;
        int targetHeight;
        if (orientedMaxEdge > MaxEdge)
        {
            if (orientedWidth >= orientedHeight)
            {
                targetWidth = MaxEdge;
                targetHeight = Math.Max(1, (int)Math.Round((double)orientedHeight * MaxEdge / orientedWidth));
            }
            else
            {
                targetHeight = MaxEdge;
                targetWidth = Math.Max(1, (int)Math.Round((double)orientedWidth * MaxEdge / orientedHeight));
            }
        }
        else
        {
            targetWidth = orientedWidth;
            targetHeight = orientedHeight;
        }

        var targetInfo = new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(targetInfo);
        if (surface is null)
        {
            return image;
        }

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        if (targetWidth != orientedWidth || targetHeight != orientedHeight)
        {
            canvas.Scale((float)targetWidth / orientedWidth, (float)targetHeight / orientedHeight);
        }

        ApplyOriginTransform(canvas, origin, decoded.Width, decoded.Height);

        using var sourceImage = SKImage.FromBitmap(decoded);
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        canvas.DrawImage(sourceImage, 0, 0, sampling);
        canvas.Flush();

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        if (encoded is null)
        {
            return image;
        }

        var encodedBytes = encoded.ToArray();

        if (isJpeg && isUpright && orientedMaxEdge <= MaxEdge && encodedBytes.Length >= image.Bytes.Length)
        {
            return image;
        }

        return new ReceiptImage("image/jpeg", encodedBytes);
    }

    public static IReadOnlyList<ReceiptImage> NormalizeAll(IReadOnlyList<ReceiptImage> images)
    {
        if (images.Count == 0)
        {
            return images;
        }

        var normalized = new ReceiptImage[images.Count];
        for (int i = 0; i < images.Count; i++)
        {
            normalized[i] = Normalize(images[i]);
        }

        return normalized;
    }

    private static void ApplyOriginTransform(SKCanvas canvas, SKEncodedOrigin origin, int width, int height)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopLeft:
                break;
            case SKEncodedOrigin.TopRight:
                canvas.Translate(width, 0);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(width, height);
                canvas.RotateDegrees(180);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, height);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.Scale(1, -1);
                canvas.RotateDegrees(-90);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(height, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(height, width);
                canvas.Scale(-1, 1);
                canvas.RotateDegrees(-90);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, width);
                canvas.RotateDegrees(-90);
                break;
        }
    }
}
