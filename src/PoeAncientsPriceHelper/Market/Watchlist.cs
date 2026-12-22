using Newtonsoft.Json;

namespace PoeAncientsPriceHelper.Market;

// A starred item, optionally with price alerts. Thresholds are in Divine so they survive a change of
// display currency; the UI converts when editing.
public sealed class WatchEntry
{
    public string Key { get; set; } = "";          // ApiType|Id
    public string Name { get; set; } = "";
    public decimal? AlertAboveDivine { get; set; }
    public decimal? AlertBelowDivine { get; set; }
    // Last alert direction fired (+1 above, -1 below, 0 none), so an alert fires once per crossing
    // instead of on every refresh while the price stays past the threshold.
    public int LastFired { get; set; }
}

public sealed class Watchlist
{
    private static string FilePath => Path.Combine(AppPaths.DataDir, "watchlist.json");
    private readonly Dictionary<string, WatchEntry> _entries;

    private Watchlist(Dictionary<string, WatchEntry> entries) => _entries = entries;

    public static Watchlist Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonConvert.DeserializeObject<List<WatchEntry>>(File.ReadAllText(FilePath)) ?? [];
                return new Watchlist(list.Where(e => !string.IsNullOrEmpty(e.Key)).ToDictionary(e => e.Key));
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[Watchlist] load failed: {ex.Message}"); }
        return new Watchlist([]);
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(_entries.Values.ToList(), Formatting.Indented));
        }
        catch (Exception ex) { Console.Error.WriteLine($"[Watchlist] save failed: {ex.Message}"); }
    }

    public bool Contains(string key) => _entries.ContainsKey(key);
    public WatchEntry? Get(string key) => _entries.GetValueOrDefault(key);
    public IEnumerable<WatchEntry> All => _entries.Values;

    public WatchEntry Add(string key, string name)
    {
        if (!_entries.TryGetValue(key, out var e))
            _entries[key] = e = new WatchEntry { Key = key, Name = name };
        Save();
        return e;
    }

    public void Remove(string key)
    {
        if (_entries.Remove(key)) Save();
    }

    // Returns the alerts that newly crossed their threshold for this snapshot.
    public List<(WatchEntry Entry, MarketQuote Quote, bool Above)> Evaluate(MarketSnapshot snap)
    {
        var fired = new List<(WatchEntry, MarketQuote, bool)>();
        var byKey = snap.Quotes.ToDictionary(q => q.ApiType + "|" + q.Id);
        bool dirty = false;
        foreach (var e in _entries.Values)
        {
            if (!byKey.TryGetValue(e.Key, out var q) || !q.HasMarketData) continue;
            int state = e.AlertAboveDivine is { } hi && q.Divine >= hi ? 1
                      : e.AlertBelowDivine is { } lo && q.Divine <= lo ? -1 : 0;
            if (state != e.LastFired)
            {
                if (state != 0) fired.Add((e, q, state > 0));
                e.LastFired = state;
                dirty = true;
            }
        }
        if (dirty) Save();
        return fired;
    }
}
