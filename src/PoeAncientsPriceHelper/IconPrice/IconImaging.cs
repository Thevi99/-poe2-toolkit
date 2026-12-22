using System.Runtime.InteropServices.WindowsRuntime;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PoeAncientsPriceHelper.IconPrice;

// Image plumbing for icon matching. Resizing goes through Windows Imaging (WIC) with Fant interpolation
// — the same scaler poe-price-check uses — because the tuned match thresholds assume its output.
internal static class IconImaging
{
    // 32bpp top-down BI_RGB bitmap around raw BGRA pixels (alpha is ignored by the decoder).
    public static byte[] ToBmp(byte[] bgra, int width, int height)
    {
        const int offset = 14 + 40;
        var bmp = new byte[offset + bgra.Length];
        using var ms = new MemoryStream(bmp);
        using var w = new BinaryWriter(ms);
        w.Write((byte)'B'); w.Write((byte)'M'); w.Write(offset + bgra.Length); w.Write(0); w.Write(offset);
        w.Write(40); w.Write(width); w.Write(-height); w.Write((short)1); w.Write((short)32); w.Write(0);
        w.Write(bgra.Length); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        w.Write(bgra);
        return bmp;
    }

    private static async Task<BitmapDecoder> OpenAsync(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        return await BitmapDecoder.CreateAsync(stream);
    }

    private static async Task<byte[]> PixelsAsync(BitmapDecoder decoder, int width, int height)
    {
        var t = new BitmapTransform
        {
            ScaledWidth = (uint)width,
            ScaledHeight = (uint)height,
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    // Rescale a BGRA screenshot so one in-game slot = IconMatch.Cell pixels.
    public static async Task<(byte[] Pixels, int Width, int Height)> ResizeAsync(byte[] bgra, int width, int height, double scale)
    {
        int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
        var decoder = await OpenAsync(ToBmp(bgra, width, height));
        return (await PixelsAsync(decoder, w, h), w, h);
    }

    // Slots an item occupies, from its art size. Unique art = 47 px per slot, other art ≈ 106 px per slot
    // (a few odd 80x80 images are a single slot).
    public static (int W, int H) CellShape(int width, int height)
    {
        int unit = width % 47 <= 1 && height % 47 <= 1 ? 47 : 106;
        return (Math.Max(1, (int)Math.Round(width / (double)unit)), Math.Max(1, (int)Math.Round(height / (double)unit)));
    }

    // Icon file (png/webp) → cache record: [w slots][h slots] + pixels at Cell per slot + pixels at Coarse.
    // WebP is decoded with Skia first (the Windows WebP codec isn't installed everywhere).
    public static async Task<byte[]> DecodeIconAsync(byte[] data)
    {
        byte[] png;
        using (var bmp = SKBitmap.Decode(data) ?? throw new InvalidDataException("undecodable icon"))
        using (var img = SKImage.FromBitmap(bmp))
        using (var enc = img.Encode(SKEncodedImageFormat.Png, 100))
            png = enc.ToArray();
        var decoder = await OpenAsync(png);
        var (w, h) = CellShape((int)decoder.PixelWidth, (int)decoder.PixelHeight);
        var fine = await PixelsAsync(decoder, w * IconMatch.Cell, h * IconMatch.Cell);
        var coarse = await PixelsAsync(decoder, w * IconMatch.Coarse, h * IconMatch.Coarse);
        var record = new byte[2 + fine.Length + coarse.Length];
        record[0] = (byte)w; record[1] = (byte)h;
        System.Buffer.BlockCopy(fine, 0, record, 2, fine.Length);
        System.Buffer.BlockCopy(coarse, 0, record, 2 + fine.Length, coarse.Length);
        return record;
    }
}
