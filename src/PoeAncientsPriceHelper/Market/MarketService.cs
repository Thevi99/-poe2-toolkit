using System.Net.Http;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PoeAncientsPriceHelper.Market;

// One tradable line of the poe.ninja exchange, with every value already converted into the three
// reference currencies so the UI can switch display currency without refetching.
public sealed record MarketQuote(
    string Id,
    string DetailsId,
    string Name,
    string Category,
    string ApiType,
    string? ImageUrl,
    decimal Divine,
    decimal Exalted,
    decimal Chaos,
    decimal VolumeDivine,
    double? Change7d,
    double?[] Sparkline,
    bool HasMarketData)
{
    public string? BaseType { get; init; }
    // A unique's base-specific duplicate, kept only so its distinct art can be icon-matched.
    public bool IsVariant { get; init; }
}

public sealed record MarketSnapshot(
    string League,
    IReadOnlyList<MarketQuote> Quotes,
    decimal ExaltedPerDivine,
    decimal ChaosPerDivine,
    DateTime FetchedAt);

public sealed record HistoryPoint(DateTime Time, double Rate, double Volume);

// Live market feed for the Market tab. Independent of PriceRepository (which feeds the in-game overlay
// with only the types the exchange panel can show): this pulls every poe.ninja exchange category, keeps
// sparkline/volume/icon data, and refreshes on its own, faster cadence.
public sealed class MarketService : IDisposable
{
    // poe.ninja exchange "type" → friendly category. Order = chip order in the UI.
    public static readonly (string ApiType, string Label)[] Categories =
    [
        ("Currency", "Currency"),
        ("Fragments", "Fragments"),
        ("Runes", "Runes"),
        ("SoulCores", "Soul Cores"),
        ("Essences", "Essences"),
        ("Ritual", "Omens"),
        ("Expedition", "Expedition"),
        ("Verisium", "Verisium"),
        ("UncutGems", "Uncut Gems"),
        ("LineageSupportGems", "Lineage Gems"),
        ("Abyss", "Abyss"),
        ("Delirium", "Delirium"),
        ("Breach", "Breach"),
        ("Idols", "Idols"),
        ("Forgemarks", "Forgemarks"),
        // Uniques live on the stash item endpoint (different JSON shape, no exchange history).
        ("UniqueWeapons", "Unique Weapons"),
        ("UniqueArmours", "Unique Armours"),
        ("UniqueAccessories", "Unique Accessories"),
        ("UniqueFlasks", "Unique Flasks"),
        ("UniqueCharms", "Unique Charms"),
        ("UniqueJewels", "Unique Jewels"),
        ("UniqueSanctumRelics", "Unique Relics"),
        ("UniqueTablets", "Unique Tablets"),
    ];

    public static bool IsUniqueType(string apiType) => apiType.StartsWith("Unique", StringComparison.Ordinal);

    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private System.Threading.Timer? _timer;
    private string _league = "";

    public MarketSnapshot? Current { get; private set; }
    public MarketSnapshot? Previous { get; private set; }
    public TimeSpan Interval { get; private set; } = TimeSpan.FromMinutes(2);
    public DateTime? NextRefreshAt { get; private set; }
    public bool IsRefreshing { get; private set; }

    // Fire on a thread-pool thread; subscribers marshal to the UI thread.
    public event Action<MarketSnapshot>? Updated;
    public event Action<string>? Failed;
    public event Action? RefreshStarted;

    internal MarketService(HttpClient http) => _http = http;

    public void Start(string league, TimeSpan interval)
    {
        bool leagueChanged = league != _league;
        _league = league;
        Interval = interval;
        if (leagueChanged) { Current = null; Previous = null; }
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ => _ = RefreshAsync(), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public void SetInterval(TimeSpan interval)
    {
        Interval = interval;
        NextRefreshAt = DateTime.Now + interval;
        try { _timer?.Change(interval, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    public async Task RefreshAsync()
    {
        if (_cts.IsCancellationRequested || string.IsNullOrEmpty(_league)) return;
        if (!await _gate.WaitAsync(0)) return;   // a refresh is already running
        var league = _league;
        IsRefreshing = true;
        RefreshStarted?.Invoke();
        try
        {
            var results = await Task.WhenAll(Categories.Select(c => FetchTypeAsync(league, c.ApiType, c.Label, _cts.Token)));
            var quotes = new List<MarketQuote>();
            decimal exPerDiv = 0, chaosPerDiv = 0;
            var seen = new HashSet<string>();
            foreach (var r in results)
            {
                if (r is null) continue;
                if (exPerDiv == 0 && r.Value.exPerDiv > 0) { exPerDiv = r.Value.exPerDiv; chaosPerDiv = r.Value.chaosPerDiv; }
                foreach (var q in r.Value.quotes)
                    if (seen.Add(q.ApiType + "|" + q.Id)) quotes.Add(q);
            }
            if (league != _league) return;   // league switched mid-flight
            if (quotes.Count == 0) { Failed?.Invoke("poe.ninja returned no data"); return; }

            Previous = Current;
            Current = new MarketSnapshot(league, quotes, exPerDiv, chaosPerDiv, DateTime.Now);
            Updated?.Invoke(Current);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Failed?.Invoke(ex.Message);
        }
        finally
        {
            IsRefreshing = false;
            NextRefreshAt = DateTime.Now + Interval;
            try { _timer?.Change(Interval, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
            _gate.Release();
        }
    }

    private HttpRequestMessage Request(string url, string league, string apiType)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36");
        var slug = league.Replace(" ", "").ToLowerInvariant();
        var typeSlug = apiType == "Ritual" ? "omens" : apiType.ToLowerInvariant();
        req.Headers.TryAddWithoutValidation("Referer", $"https://poe.ninja/poe2/economy/{slug}/{typeSlug}");
        return req;
    }

    private async Task<(List<MarketQuote> quotes, decimal exPerDiv, decimal chaosPerDiv)?> FetchTypeAsync(
        string league, string apiType, string label, CancellationToken ct)
    {
        try
        {
            var endpoint = IsUniqueType(apiType) ? "stash/current/item" : "exchange/current";
            var url = $"https://poe.ninja/poe2/api/economy/{endpoint}/overview?league={Uri.EscapeDataString(league)}&type={apiType}";
            using var resp = await _http.SendAsync(Request(url, league, apiType), ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            return IsUniqueType(apiType) ? ParseUnique(json, apiType, label) : Parse(json, apiType, label);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Market] {apiType}: {ex.Message}");
            return null;
        }
    }

    internal static (List<MarketQuote> quotes, decimal exPerDiv, decimal chaosPerDiv) Parse(string json, string apiType, string label)
    {
        var obj = JObject.Parse(json);
        var items = new Dictionary<string, JToken>(StringComparer.OrdinalIgnoreCase);
        if (obj["items"] is JArray arr)
            foreach (var it in arr)
                if (it["id"]?.Value<string>() is { } id) items[id] = it;

        var core = obj["core"];
        var primary = core?["primary"]?.Value<string>() ?? "divine";
        var rates = core?["rates"];
        decimal Rate(string key) => primary == key ? 1m
            : rates?[key] is { Type: JTokenType.Float or JTokenType.Integer } t ? Math.Max(0m, t.Value<decimal>()) : 0m;
        decimal div = Rate("divine"), ex = Rate("exalted"), ch = Rate("chaos");
        // Normalise to "per 1 divine" so the KPI row is meaningful regardless of the primary currency.
        decimal exPerDiv = div > 0 ? ex / div : 0, chaosPerDiv = div > 0 ? ch / div : 0;

        var list = new List<MarketQuote>();
        if (obj["lines"] is not JArray lines) return (list, exPerDiv, chaosPerDiv);
        foreach (var line in lines)
        {
            var id = line["id"]?.Value<string>();
            if (id is null || !items.TryGetValue(id, out var item)) continue;
            var name = item["name"]?.Value<string>() ?? id;
            var pv = line["primaryValue"];
            bool has = pv is not null && pv.Type != JTokenType.Null;
            decimal p = has ? pv!.Value<decimal>() : 0m;
            decimal vol = line["volumePrimaryValue"] is { Type: JTokenType.Float or JTokenType.Integer } v ? v.Value<decimal>() : 0m;
            double? change = null;
            double?[] spark = [];
            if (line["sparkline"] is JObject sp)
            {
                if (sp["totalChange"] is { Type: JTokenType.Float or JTokenType.Integer } tc) change = tc.Value<double>();
                if (sp["data"] is JArray data)
                    spark = data.Select(d => d.Type is JTokenType.Float or JTokenType.Integer ? d.Value<double>() : (double?)null).ToArray();
            }
            list.Add(new MarketQuote(id,
                item["detailsId"]?.Value<string>() ?? id,
                name, label, apiType,
                item["image"]?.Value<string>(),
                p * div, p * ex, p * ch, vol * div,
                change, spark, has));
        }
        return (list, exPerDiv, chaosPerDiv);
    }

    // Stash item overview (uniques): names repeat per base / corruption. Keep the line a player most
    // likely holds — not corrupted, priced, most listed — the same choice poe-price-check makes.
    internal static (List<MarketQuote> quotes, decimal exPerDiv, decimal chaosPerDiv) ParseUnique(string json, string apiType, string label)
    {
        var obj = JObject.Parse(json);
        var core = obj["core"];
        var primary = core?["primary"]?.Value<string>() ?? "divine";
        var rates = core?["rates"];
        decimal Rate(string key) => primary == key ? 1m
            : rates?[key] is { Type: JTokenType.Float or JTokenType.Integer } t ? Math.Max(0m, t.Value<decimal>()) : 0m;
        decimal div = Rate("divine"), ex = Rate("exalted"), ch = Rate("chaos");
        decimal exPerDiv = div > 0 ? ex / div : 0, chaosPerDiv = div > 0 ? ch / div : 0;

        var best = new Dictionary<string, ((bool, bool, int) rank, JToken line)>(StringComparer.OrdinalIgnoreCase);
        if (obj["lines"] is JArray lines)
            foreach (var line in lines)
            {
                var name = line["name"]?.Value<string>();
                if (string.IsNullOrEmpty(name)) continue;
                var pv = line["primaryValue"];
                var rank = (!(line["corrupted"]?.Value<bool>() ?? false),
                            pv is not null && pv.Type != JTokenType.Null,
                            line["listingCount"]?.Value<int?>() ?? 0);
                // A base-specific variant (same name, different icon) is kept too, keyed by name|base.
                foreach (var key in new[] { name, name + "|" + (line["baseType"]?.Value<string>() ?? "") })
                    if (!best.TryGetValue(key, out var cur) || rank.CompareTo(cur.rank) > 0)
                        best[key] = (rank, line);
            }

        var list = new List<MarketQuote>();
        var seenIcons = new HashSet<string>();
        foreach (var (key, (_, line)) in best)
        {
            var name = line["name"]!.Value<string>()!;
            bool variant = key.Contains('|');
            var icon = line["icon"]?.Value<string>();
            // Variants only matter when their art differs from the name-level line (icon matching).
            if (variant && (icon is null || !seenIcons.Add(icon))) continue;
            if (!variant && icon is not null) seenIcons.Add(icon);
            var pv = line["primaryValue"];
            bool has = pv is not null && pv.Type != JTokenType.Null;
            decimal p = has ? pv!.Value<decimal>() : 0m;
            double? change = null;
            double?[] spark = [];
            if (line["sparkLine"] is JObject sp)
            {
                if (sp["totalChange"] is { Type: JTokenType.Float or JTokenType.Integer } tc) change = tc.Value<double>();
                if (sp["data"] is JArray data)
                    spark = data.Select(d => d.Type is JTokenType.Float or JTokenType.Integer ? d.Value<double>() : (double?)null).ToArray();
            }
            var id = variant ? key : name;
            list.Add(new MarketQuote(id, line["detailsId"]?.Value<string>() ?? name, name, label, apiType, icon,
                p * div, p * ex, p * ch, 0m, change, spark, has)
            { BaseType = line["baseType"]?.Value<string>(), IsVariant = variant });
        }
        return (list, exPerDiv, chaosPerDiv);
    }

    // Daily history for one item against the requested pair currency ("divine"/"exalted"/"chaos").
    // Falls back to whichever pair poe.ninja has the most history for. Returned oldest → newest.
    public async Task<(string Pair, List<HistoryPoint> Points)> FetchHistoryAsync(MarketQuote q, string preferredPair)
    {
        if (IsUniqueType(q.ApiType)) return (preferredPair, []);   // no exchange history for uniques
        var url = $"https://poe.ninja/poe2/api/economy/exchange/current/details?league={Uri.EscapeDataString(_league)}&type={q.ApiType}&id={Uri.EscapeDataString(q.DetailsId)}";
        using var resp = await _http.SendAsync(Request(url, _league, q.ApiType), _cts.Token);
        resp.EnsureSuccessStatusCode();
        var obj = JObject.Parse(await resp.Content.ReadAsStringAsync(_cts.Token));
        if (obj["pairs"] is not JArray pairs || pairs.Count == 0) return (preferredPair, []);
        var pair = pairs.FirstOrDefault(p => (string?)p["id"] == preferredPair && (p["history"] as JArray)?.Count > 1)
                   ?? pairs.OrderByDescending(p => (p["history"] as JArray)?.Count ?? 0).First();
        var points = new List<HistoryPoint>();
        if (pair["history"] is JArray hist)
            foreach (var h in hist)
            {
                if (h["timestamp"]?.Value<DateTime>() is not { } ts) continue;
                if (h["rate"] is not { Type: JTokenType.Float or JTokenType.Integer } r) continue;
                double vol = h["volumePrimaryValue"] is { Type: JTokenType.Float or JTokenType.Integer } v ? v.Value<double>() : 0;
                points.Add(new HistoryPoint(ts.ToLocalTime(), r.Value<double>(), vol));
            }
        points.Sort((a, b) => a.Time.CompareTo(b.Time));
        return ((string?)pair["id"] ?? preferredPair, points);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _timer?.Dispose();
        _timer = null;
    }
}
