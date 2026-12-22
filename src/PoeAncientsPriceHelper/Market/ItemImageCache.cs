using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace PoeAncientsPriceHelper.Market;

// poe.ninja serves item art as .webp, which WPF's WIC decoders can't read on every Windows install.
// Decode once with SkiaSharp, re-encode as PNG on disk, and hand the UI a frozen BitmapSource.
public sealed class ItemImageCache
{
    private readonly HttpClient _http;
    private readonly string _dir;
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _tasks = new();
    private readonly SemaphoreSlim _throttle = new(6);

    public ItemImageCache(System.Net.Http.HttpClient http)
    {
        _http = http;
        _dir = Path.Combine(AppPaths.DataDir, "market-icons");
        Directory.CreateDirectory(_dir);
    }

    public Task<ImageSource?> GetAsync(string? url) =>
        string.IsNullOrEmpty(url) ? Task.FromResult<ImageSource?>(null) : _tasks.GetOrAdd(url, LoadAsync);

    private async Task<ImageSource?> LoadAsync(string url)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..16];
        var path = Path.Combine(_dir, hash + ".png");
        try
        {
            if (!File.Exists(path))
            {
                await _throttle.WaitAsync();
                try
                {
                    var bytes = await _http.GetByteArrayAsync(url);
                    using var bmp = SKBitmap.Decode(bytes);
                    if (bmp is null) return null;
                    using var img = SKImage.FromBitmap(bmp);
                    using var png = img.Encode(SKEncodedImageFormat.Png, 100);
                    await File.WriteAllBytesAsync(path, png.ToArray());
                }
                finally { _throttle.Release(); }
            }
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 64;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ItemImageCache] {url}: {ex.Message}");
            _tasks.TryRemove(url, out _);   // allow a retry next time
            return null;
        }
    }
}
