using BillsMinimalApi.Receipts;
using SkiaSharp;

namespace BillsMinimalApi.UnitTests;

public sealed class ReceiptImageNormalizerTests
{
    [Fact]
    public void Oversized_and_exif_rotated_images_normalize_and_corrupt_bytes_pass_through()
    {
        // (a) 2400x1800 PNG -> normalized to 1600x1200 JPEG.
        var pngBytes = EncodeSolidBitmap(2400, 1800, SKEncodedImageFormat.Png, 100);
        var normalizedPng = ReceiptImageNormalizer.Normalize(new ReceiptImage("image/png", pngBytes));

        Assert.Equal("image/jpeg", normalizedPng.ContentType);
        using (var pngCodec = OpenCodec(normalizedPng.Bytes))
        {
            Assert.Equal(SKEncodedImageFormat.Jpeg, pngCodec.EncodedFormat);
            Assert.Equal(1600, pngCodec.Info.Width);
            Assert.Equal(1200, pngCodec.Info.Height);
            Assert.Equal(SKEncodedOrigin.TopLeft, pngCodec.EncodedOrigin);
        }

        // (b) 800x600 JPEG with EXIF Orientation 6 (RightTop, 90° CW) -> upright 600x800 JPEG.
        // Stored bottom-left (Blue) must rotate 90° CW to visual top-left; stored top-left (Red) to visual top-right.
        var quadrantJpeg = EncodeQuadrantJpeg(800, 600);
        var exifRotatedJpeg = InjectExifOrientation(quadrantJpeg, orientation: 6);
        using (var preCodec = OpenCodec(exifRotatedJpeg))
        {
            Assert.Equal(SKEncodedOrigin.RightTop, preCodec.EncodedOrigin);
        }

        var normalizedExif = ReceiptImageNormalizer.Normalize(new ReceiptImage("image/jpeg", exifRotatedJpeg));

        Assert.Equal("image/jpeg", normalizedExif.ContentType);
        using (var postCodec = OpenCodec(normalizedExif.Bytes))
        {
            Assert.Equal(600, postCodec.Info.Width);
            Assert.Equal(800, postCodec.Info.Height);
            Assert.Equal(SKEncodedOrigin.TopLeft, postCodec.EncodedOrigin);
        }

        using (var decoded = SKBitmap.Decode(normalizedExif.Bytes))
        {
            Assert.NotNull(decoded);
            Assert.Equal(600, decoded.Width);
            Assert.Equal(800, decoded.Height);

            var topLeft = decoded.GetPixel(20, 20);
            Assert.True(topLeft.Blue > 200 && topLeft.Red < 50 && topLeft.Green < 50,
                $"Expected Blue at top-left after 90° CW EXIF normalization, got {topLeft}");

            var topRight = decoded.GetPixel(580, 20);
            Assert.True(topRight.Red > 200 && topRight.Green < 50 && topRight.Blue < 50,
                $"Expected Red at top-right after 90° CW EXIF normalization, got {topRight}");
        }

        // (c) Corrupt bytes and empty bytes pass through unchanged without throwing.
        var corrupt = new ReceiptImage("image/jpeg", new byte[] { 1, 2, 3 });
        var corruptResult = ReceiptImageNormalizer.Normalize(corrupt);
        Assert.Same(corrupt.Bytes, corruptResult.Bytes);
        Assert.Equal("image/jpeg", corruptResult.ContentType);

        var empty = new ReceiptImage("image/png", Array.Empty<byte>());
        var emptyResult = ReceiptImageNormalizer.Normalize(empty);
        Assert.Same(empty.Bytes, emptyResult.Bytes);
    }

    [Fact]
    public void Small_upright_jpeg_passes_through_without_reencoding()
    {
        var smallJpegBytes = EncodeSolidBitmap(800, 600, SKEncodedImageFormat.Jpeg, 80);
        Assert.True(smallJpegBytes.Length <= ReceiptImageNormalizer.PassThroughMaxBytes);

        var input = new ReceiptImage("image/jpeg", smallJpegBytes);
        var result = ReceiptImageNormalizer.Normalize(input);

        Assert.Same(input.Bytes, result.Bytes);
        Assert.Equal("image/jpeg", result.ContentType);

        // ContentType comparison is case-insensitive.
        var upperInput = new ReceiptImage("IMAGE/JPEG", smallJpegBytes);
        var upperResult = ReceiptImageNormalizer.Normalize(upperInput);
        Assert.Same(upperInput.Bytes, upperResult.Bytes);
    }

    [Fact]
    public void NormalizeAll_preserves_image_order()
    {
        var first = new ReceiptImage("image/png", EncodeSolidBitmap(2400, 1800, SKEncodedImageFormat.Png, 100));
        var second = new ReceiptImage("image/jpeg", InjectExifOrientation(EncodeQuadrantJpeg(800, 600), orientation: 6));
        var third = new ReceiptImage("image/jpeg", EncodeSolidBitmap(400, 300, SKEncodedImageFormat.Jpeg, 80));

        var results = ReceiptImageNormalizer.NormalizeAll(new[] { first, second, third });

        Assert.Equal(3, results.Count);

        using (var c0 = OpenCodec(results[0].Bytes))
        {
            Assert.Equal(1600, c0.Info.Width);
            Assert.Equal(1200, c0.Info.Height);
        }

        using (var c1 = OpenCodec(results[1].Bytes))
        {
            Assert.Equal(600, c1.Info.Width);
            Assert.Equal(800, c1.Info.Height);
        }

        Assert.Same(third.Bytes, results[2].Bytes);
    }

    private static SKCodec OpenCodec(byte[] bytes)
    {
        var codec = SKCodec.Create(new SKMemoryStream(bytes));
        Assert.NotNull(codec);
        return codec;
    }

    private static byte[] EncodeSolidBitmap(int width, int height, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    private static byte[] EncodeQuadrantJpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        int halfW = width / 2;
        int halfH = height / 2;

        using var paint = new SKPaint();
        paint.Color = SKColors.Red;
        canvas.DrawRect(0, 0, halfW, halfH, paint);
        paint.Color = SKColors.Green;
        canvas.DrawRect(halfW, 0, halfW, halfH, paint);
        paint.Color = SKColors.Blue;
        canvas.DrawRect(0, halfH, halfW, halfH, paint);
        paint.Color = SKColors.Yellow;
        canvas.DrawRect(halfW, halfH, halfW, halfH, paint);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    private static byte[] InjectExifOrientation(byte[] jpegBytes, ushort orientation)
    {
        // JPEG starts with SOI (FF D8). Insert an APP1 EXIF segment right after SOI.
        Assert.True(jpegBytes.Length >= 2 && jpegBytes[0] == 0xFF && jpegBytes[1] == 0xD8);

        byte[] app1 =
        {
            0xFF, 0xE1, // APP1 marker
            0x00, 0x22, // Length = 34 bytes (2 length + 6 Exif\0\0 + 8 TIFF + 18 IFD0)
            0x45, 0x78, 0x69, 0x66, 0x00, 0x00, // "Exif\0\0"
            0x49, 0x49, // Little-endian ("II")
            0x2A, 0x00, // TIFF magic (42)
            0x08, 0x00, 0x00, 0x00, // Offset to IFD0 = 8
            0x01, 0x00, // IFD0 entry count = 1
            0x12, 0x01, // Tag 0x0112 (Orientation)
            0x03, 0x00, // Type 3 (SHORT)
            0x01, 0x00, 0x00, 0x00, // Count = 1
            (byte)(orientation & 0xFF), (byte)(orientation >> 8), 0x00, 0x00, // Orientation value
            0x00, 0x00, 0x00, 0x00 // Next IFD offset = 0
        };

        var result = new byte[jpegBytes.Length + app1.Length];
        result[0] = jpegBytes[0];
        result[1] = jpegBytes[1];
        Buffer.BlockCopy(app1, 0, result, 2, app1.Length);
        Buffer.BlockCopy(jpegBytes, 2, result, 2 + app1.Length, jpegBytes.Length - 2);
        return result;
    }
}
