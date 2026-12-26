using System.IO;
using Newtonsoft.Json;

namespace PoeAncientsPriceHelper.Campaign;

internal sealed class CampaignAct
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameTh { get; set; } = "";
    // Area-id prefixes that belong to this act, e.g. "G1_". The longest matching prefix wins.
    public string[] Prefixes { get; set; } = [];
}

// One permanent reward the player can miss.
internal sealed class CampaignEntry
{
    public string Id { get; set; } = "";
    public string Act { get; set; } = "";
    public string[] AreaIds { get; set; } = [];
    public string Area { get; set; } = "";
    public string AreaTh { get; set; } = "";
    public string Quest { get; set; } = "";
    public string Action { get; set; } = "";
    public string ActionTh { get; set; } = "";
    public string Reward { get; set; } = "";
    public string RewardTh { get; set; } = "";
    // passive | weaponset | spirit | resist | life | ascendancy | other
    public string Type { get; set; } = "other";
    public double? Amount { get; set; }
    public bool Optional { get; set; }
    public bool Unverified { get; set; }
    // For a reward that makes you pick one option (Venom Draught, Goddess of Justice, ...).
    public List<CampaignChoice> Choices { get; set; } = [];

    public string AreaText(bool thai) => thai && AreaTh.Length > 0 ? AreaTh : Area;
    public string ActionText(bool thai) => thai && ActionTh.Length > 0 ? ActionTh : Action;
    public string RewardText(bool thai) => thai && RewardTh.Length > 0 ? RewardTh : Reward;
}

internal sealed class CampaignChoice
{
    public string Text { get; set; } = "";
    public string Th { get; set; } = "";
    public string Label(bool thai) => thai && Th.Length > 0 ? Th : Text;
}

internal sealed record CampaignTotal(string Type, double Done, double Total);

internal sealed class CampaignData
{
    public string GameVersion { get; set; } = "";
    public string Updated { get; set; } = "";
    public string[] Sources { get; set; } = [];
    public List<CampaignAct> Acts { get; set; } = [];
    public List<CampaignEntry> Entries { get; set; } = [];
    // Internal area id -> English zone name (the log's scene line is often "(null)" or just "Act 1").
    public Dictionary<string, string> Areas { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Types in the order the page shows their totals.
    public static readonly string[] TypeOrder = ["passive", "weaponset", "spirit", "resist", "life", "ascendancy", "other"];

    public static CampaignData Load()
    {
        // A copy in the data folder overrides the shipped one, so the list can be fixed without a rebuild.
        foreach (var p in new[] { Path.Combine(AppPaths.DataDir, "campaign_data.json"), Path.Combine(AppContext.BaseDirectory, "Campaign", "campaign_data.json") })
        {
            if (!File.Exists(p)) continue;
            try { return FromJson(File.ReadAllText(p)); }
            catch (Exception ex) { AppPaths.LogActivity($"campaign data unreadable {p}: {ex.Message}"); }
        }
        return new CampaignData();
    }

    public static CampaignData FromJson(string json) => JsonConvert.DeserializeObject<CampaignData>(json) ?? new CampaignData();

    public CampaignAct? ActOf(string areaId)
    {
        CampaignAct? best = null;
        int bestLen = 0;
        foreach (var act in Acts)
            foreach (var p in act.Prefixes)
                if (p.Length > bestLen && areaId.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    best = act;
                    bestLen = p.Length;
                }
        return best;
    }

    // The log also uses lettered variants of one zone ("G4_8b" for "G4_8a", "G2_3a" for "G2_3"); compare
    // ids with a single trailing letter after a digit removed.
    public static string BaseId(string id) =>
        id.Length > 2 && char.IsAsciiLetterLower(id[^1]) && char.IsDigit(id[^2]) ? id[..^1] : id;

    public static bool SameArea(string a, string b) =>
        string.Equals(BaseId(a), BaseId(b), StringComparison.OrdinalIgnoreCase);

    public string AreaName(string id) =>
        Areas.TryGetValue(id, out var n) || Areas.TryGetValue(BaseId(id), out n) ? n : "";

    public static bool IsTown(string areaId) =>
        areaId.Contains("town", StringComparison.OrdinalIgnoreCase) ||
        areaId.Contains("hideout", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<CampaignEntry> EntriesIn(string areaId) =>
        Entries.Where(e => e.AreaIds.Any(a => SameArea(a, areaId)));

    // Rewards in zones the player has already been to but not ticked, oldest act first.
    public int ActIndex(string? actId) => actId is null ? -1 : Acts.FindIndex(a => a.Id == actId);

    // "Missing" = a reward the character has already gone past without taking: everything in an act
    // before the current one, plus zones of the current act the log saw them enter. Optional
    // alternatives never count. With no current zone known, only visited zones count.
    public bool IsMissing(CampaignEntry e, string? currentAreaId, ICollection<string> visited, ICollection<string> done)
    {
        if (e.Optional || done.Contains(e.Id)) return false;
        int cur = currentAreaId is null ? -1 : ActIndex(ActOf(currentAreaId)?.Id);
        // After the campaign (maps, hideouts) every act counts as passed once the log has seen act 6.
        if (cur < 0 && currentAreaId is not null && visited.Any(v => ActOf(v)?.Id == Acts.LastOrDefault()?.Id)) cur = Acts.Count;
        if (ActIndex(e.Act) is var idx && idx >= 0 && idx < cur) return true;
        return e.AreaIds.Any(a => visited.Any(v => SameArea(a, v)));
    }

    public IEnumerable<CampaignEntry> Missed(ICollection<string> visited, ICollection<string> done) =>
        Entries.Where(e => !done.Contains(e.Id) && !e.Optional &&
                           e.AreaIds.Any(a => visited.Any(v => SameArea(a, v))));

    public IEnumerable<CampaignTotal> Totals(ICollection<string> done, IDictionary<string, int>? choices = null) =>
        TypeOrder
            // Optional entries are alternatives (Trial of Chaos vs Sekhemas), so they don't add to the total.
            .Select(t => (t, list: Entries.Where(e => e.Type == t && !e.Optional).ToList()))
            .Where(x => x.list.Count > 0)
            .Select(x => new CampaignTotal(x.t,
                x.list.Where(e => done.Contains(e.Id)).Sum(e => DoneWeight(e, choices)),
                x.list.Sum(Weight)));

    // Points, Spirit and resistance % add up; life mixes flat and % so it counts rewards instead.
    private static double Weight(CampaignEntry e) => e.Type is "life" or "other" ? 1 : e.Amount ?? 1;

    // A tattoo counts toward resistances only when the resistance (option 0) was taken.
    private static double DoneWeight(CampaignEntry e, IDictionary<string, int>? choices) =>
        e.Type == "resist" && e.Choices.Count > 0 && choices is not null && choices.TryGetValue(e.Id, out var c) && c != 0 ? 0 : Weight(e);
}

// What to tell the player when they enter a zone.
internal sealed record CampaignReminder(string AreaId, string AreaName, bool InTown,
    IReadOnlyList<CampaignEntry> Here, IReadOnlyList<CampaignEntry> Missed);

internal static class CampaignAdvisor
{
    // Here: rewards in the zone just entered that are not ticked. Missed: shown only in a town,
    // rewards from zones already visited that are still not ticked. Null when there is nothing to say.
    public static CampaignReminder? For(CampaignData data, AreaEvent ev, ICollection<string> visited, ICollection<string> done)
    {
        var here = data.EntriesIn(ev.AreaId).Where(e => !done.Contains(e.Id)).ToList();
        bool town = CampaignData.IsTown(ev.AreaId);
        var missed = town
            ? data.Missed(visited, done).Where(e => !here.Contains(e)).ToList()
            : [];
        if (here.Count == 0 && missed.Count == 0) return null;
        var name = data.AreaName(ev.AreaId);
        return new CampaignReminder(ev.AreaId, name.Length > 0 ? name : ev.Name, town, here, missed);
    }
}
