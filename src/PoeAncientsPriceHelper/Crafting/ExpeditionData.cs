using Newtonsoft.Json;
using PoeAncientsPriceHelper.Market;

namespace PoeAncientsPriceHelper.Crafting;

// Expedition (1.0) reference data for the Expedition page: farming goals with step lists, Remnant
// slot rules, the rune list (good / neutral / build-killer), what each Expedition currency is for, and
// a short note per Island Rumour. Bundled as Crafting/expedition_data.json; a copy in the data folder
// overrides it, like craft_data.json.
public sealed class ExpeditionGoal
{
    public string Id { get; set; } = "";
    public string Strategy { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameTh { get; set; } = "";
    public string[] Steps { get; set; } = [];
    public string[] StepsTh { get; set; } = [];
}

public sealed class RemnantSlotRule
{
    public string Slots { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string Text { get; set; } = "";
    public string Th { get; set; } = "";
}

public sealed class RuneDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    // "good", "neutral" or "danger".
    public string Tier { get; set; } = "neutral";
    // Which builds it ruins ("melee", "leech", ...), empty when it's generally dangerous.
    public string Kills { get; set; } = "";
    // Part of the "suggested" never-take set: hurts almost every build.
    public bool Suggest { get; set; }
    public string Text { get; set; } = "";
    public string Th { get; set; } = "";
}

public sealed class ExpeditionItemInfo
{
    // Substring of the poe.ninja item name; the first entry that matches wins, so specific names go first.
    public string Match { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public string Th { get; set; } = "";
}

public sealed class ExpeditionData
{
    public const string FileName = "expedition_data.json";

    public string GameVersion { get; set; } = "";
    public string Updated { get; set; } = "";
    public string[] Sources { get; set; } = [];
    public List<ExpeditionGoal> Goals { get; set; } = [];
    public List<RemnantSlotRule> RemnantSlots { get; set; } = [];
    public string[] RemnantNotes { get; set; } = [];
    public string[] RemnantNotesTh { get; set; } = [];
    public List<RuneDef> Runes { get; set; } = [];
    public List<ExpeditionItemInfo> Items { get; set; } = [];
    // normalized rumour name → "English|Thai".
    public Dictionary<string, string> RumourNotes { get; set; } = [];

    public static ExpeditionData Load()
    {
        foreach (var path in new[]
                 {
                     Path.Combine(AppPaths.DataDir, FileName),
                     Path.Combine(AppContext.BaseDirectory, "Crafting", FileName),
                 })
        {
            try
            {
                if (File.Exists(path) && FromJson(File.ReadAllText(path)) is { } d) return d;
            }
            catch (Exception ex) { AppPaths.LogActivity($"expedition data: {path} unreadable: {ex.Message}"); }
        }
        return new ExpeditionData();
    }

    public static ExpeditionData? FromJson(string json) => JsonConvert.DeserializeObject<ExpeditionData>(json);

    public ExpeditionGoal Goal(string? id) =>
        Goals.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Goals.FirstOrDefault()
        ?? new ExpeditionGoal { Id = "grand", Name = "Grand Expedition" };

    public ExpeditionItemInfo? InfoFor(string itemName) =>
        Items.FirstOrDefault(i => itemName.Contains(i.Match, StringComparison.OrdinalIgnoreCase));

    // The note for a rumour: exact normalized key first, then a key the rumour starts with
    // ("Sulphite!" → "sulphite", "Fallen Stars..." → "fallen stars").
    public string RumourNote(string rumour, bool thai)
    {
        var key = NameNormalizer.Normalize(rumour);
        if (!RumourNotes.TryGetValue(key, out var note))
            note = RumourNotes.FirstOrDefault(kv => key.StartsWith(kv.Key, StringComparison.Ordinal)).Value;
        if (string.IsNullOrEmpty(note)) return "";
        var parts = note.Split('|', 2);
        return thai && parts.Length > 1 ? parts[1] : parts[0];
    }

    // Expedition-relevant quotes from the live market (poe.ninja "Expedition" + "Verisium"), most
    // valuable first, with the note on where each comes from.
    public IReadOnlyList<(MarketQuote Quote, ExpeditionItemInfo? Info)> PriceBoard(MarketSnapshot? snap) =>
        snap is null ? [] :
        snap.Quotes
            .Where(q => q.ApiType is "Expedition" or "Verisium" && !q.IsVariant)
            .OrderByDescending(q => q.Divine)
            .Select(q => (q, InfoFor(q.Name)))
            .ToList();
}
