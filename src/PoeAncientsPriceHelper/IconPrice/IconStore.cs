using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace PoeAncientsPriceHelper.IconPrice;

// On-disk + in-memory library of icon templates, keyed by icon URL. Icons are fetched only from
// poe.ninja's asset host and GGG's image CDN, only when the user first runs an icon scan, and cached as
// pre-scaled pixels under %LocalAppData%\…\icon-templates so later scans need no network.
internal sealed class IconStore
{
    private static readonly HashSet<string> Hosts = ["assets.poe.ninja", "web.poecdn.com"];
    private const int MaxBytes = 2_000_000;

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly ConcurrentDictionary<string, IconMatch.IconTemplate> _templates = new();

    public int Failed { get; private set; }

    public IconStore(HttpClient http, string? folder = null)
    {
        _http = http;
        _folder = folder ?? Path.Combine(AppPaths.DataDir, "icon-templates");
    }

    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && Hosts.Contains(u.Host);

    private string PathFor(string url) =>
        Path.Combine(_folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant() + ".bgra");

    // Library for the requested URLs; icons that fail are skipped (retried next time).
    public async Task<IconMatch.IconLibrary> LoadAsync(IEnumerable<string> urls, Action<int, int>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_folder);
        var wanted = urls.Where(Allowed).Distinct().ToList();
        var missing = wanted.Where(u => !_templates.ContainsKey(u) && !TryRead(u)).ToList();
        Failed = 0;
        if (missing.Count > 0)
        {
            int done = 0, failed = 0;
            await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct },
                async (url, token) =>
                {
                    if (!await DownloadAsync(url, token)) Interlocked.Increment(ref failed);
                    int n = Interlocked.Increment(ref done);
                    if (n % 25 == 0 || n == missing.Count) progress?.Invoke(n, missing.Count);
                });
            Failed = failed;
            foreach (var url in missing) TryRead(url);
        }
        return new IconMatch.IconLibrary(wanted.Where(_templates.ContainsKey).Select(u => _templates[u]));
    }

    private bool TryRead(string url)
    {
        try
        {
            var path = PathFor(url);
            if (!File.Exists(path)) return false;
            var data = File.ReadAllBytes(path);
            int w = data[0], h = data[1];
            int fine = w * h * IconMatch.Cell * IconMatch.Cell * 4, small = w * h * IconMatch.Coarse * IconMatch.Coarse * 4;
            if (data.Length != 2 + fine + small) return false;
            _templates[url] = new IconMatch.IconTemplate(url, w, h, data[2..(2 + fine)], data[(2 + fine)..]);
            return true;
        }
        catch (Exception) { return false; }
    }

    private async Task<bool> DownloadAsync(string url, CancellationToken ct)
    {
        var path = PathFor(url);
        var temp = path + ".tmp";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "PoeAncientsPriceHelper (icon scan)");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("icon too large");
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("icon too large");
            await File.WriteAllBytesAsync(temp, await IconImaging.DecodeIconAsync(bytes), ct);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[IconStore] {url}: {ex.Message}");
            try { File.Delete(temp); } catch { }
            return false;
        }
    }
}
