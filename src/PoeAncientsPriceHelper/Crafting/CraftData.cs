using Newtonsoft.Json;

namespace PoeAncientsPriceHelper.Crafting;

// A known Waystone / Precursor Tablet modifier. `Text` is the in-game line with every number written
// as "#"; `Aliases` lists other wordings that mean the same mod (e.g. the Thai client's text).
public sealed class ModDef
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string[] Aliases { get; set; } = [];
    // "waystone" or "tablet".
    public string Item { get; set; } = "waystone";
    // "prefix", "suffix" or "" when unknown / either.
    public string Affix { get; set; } = "";
    // 0 harmless, 1 annoying, 2 dangerous for most builds, 3 bricks many builds.
    public int Danger { get; set; }
    // What the mod is about: "rarity", "pack_size", "rare_monsters", "expedition", "curse", "no_regen", ...
    public string[] Tags { get; set; } = [];
    // Short Thai / English explanations shown next to the mod.
    public string Th { get; set; } = "";
    public string Note { get; set; } = "";
    public bool CorruptedOnly { get; set; }
    // Further lines printed by the same modifier (e.g. the crit-damage half of "Destructive"); a
    // matching line right after this mod is folded into it instead of counted as a new mod.
    public string[] Continuation { get; set; } = [];
    // Min/max of the mod's first number (1.0 tablets have a single tier), for the roll-quality hint.
    public double[] Range { get; set; } = [];
}

// A farming plan ("Expedition", "Breach", ...): what to look for on waystones and what to slot.
public sealed class StrategyDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameTh { get; set; } = "";
    public string Icon { get; set; } = "🗺";
    public string Summary { get; set; } = "";
    public string SummaryTh { get; set; } = "";
    // Waystone property name ("Item Rarity", "Monster Pack Size", ...) → weight used for the score.
    public Dictionary<string, double> PropertyWeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // Mod tag → bonus weight (a mod carrying the tag is marked as good for this plan).
    public Dictionary<string, double> TagWeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // Mod ids this plan suggests avoiding on top of the user's own blocked list.
    public string[] AvoidMods { get; set; } = [];
    public string[] WantMods { get; set; } = [];
    public string[] Tablets { get; set; } = [];
    public string[] TabletMods { get; set; } = [];
    public string[] Atlas { get; set; } = [];
    public string[] Tips { get; set; } = [];
    public string[] TipsTh { get; set; } = [];
    // Whether a full rare waystone should be corrupted (Vaal Orb) for this plan.
    public bool CorruptFullRares { get; set; } = true;
    // Juice value of a "good" 6-mod T15 waystone for this plan; the score is reported as a % of it.
    // 0 = derived from PropertyWeights and typical 6-mod values.
    public double ScoreReference { get; set; }
    // Juice per explicit waystone mod (plans that care about mod count, e.g. tablet slots for Breach).
    public double ModCountWeight { get; set; }
    // Tablet bases this plan wants ("Expedition Tablet", ...): a matching tablet gets TabletBaseBonus.
    public string[] TabletBases { get; set; } = [];
    public double TabletBaseBonus { get; set; } = 10;
    // Juice of a "good" tablet for this plan (tablets have no header numbers, only tags).
    public double TabletScoreReference { get; set; } = 30;
}

public sealed class CraftRules
{
    public int MaxPrefixes { get; set; } = 3;
    public int MaxSuffixes { get; set; } = 3;
    public int MaxMagicMods { get; set; } = 2;
    // From this tier, start every waystone with an Orb of Alchemy (below it: transmute/augment).
    public int AlchemyFromTier { get; set; } = 6;
    // From this tier, rares are worth exalting up to ExaltTargetMods (5 keeps one revive).
    public int ExaltFromTier { get; set; } = 14;
    public int ExaltTargetMods { get; set; } = 5;
    // Currency names used for cost lookups in the live market (poe.ninja names).
    public Dictionary<string, string> Currency { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["transmute"] = "Orb of Transmutation",
        ["augment"] = "Orb of Augmentation",
        ["regal"] = "Regal Orb",
        ["alchemy"] = "Orb of Alchemy",
        ["exalt"] = "Exalted Orb",
        ["chaos"] = "Chaos Orb",
        ["annul"] = "Orb of Annulment",
        ["vaal"] = "Vaal Orb",
    };
    public string[] Notes { get; set; } = [];
}

public sealed class CraftData
{
    public string GameVersion { get; set; } = "";
    public string Updated { get; set; } = "";
    public string[] Sources { get; set; } = [];
    public CraftRules Rules { get; set; } = new();
    public List<ModDef> Mods { get; set; } = [];
    public List<StrategyDef> Strategies { get; set; } = [];

    private Dictionary<string, ModDef>? _byTemplate;

    public const string FileName = "craft_data.json";

    // The bundled data next to the exe, overridden by a user copy in the data folder when present
    // (so a patch's new mods can be added without a new build).
    public static CraftData Load()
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
            catch (Exception ex) { AppPaths.LogActivity($"craft data: {path} unreadable: {ex.Message}"); }
        }
        return new CraftData();
    }

    public static CraftData? FromJson(string json) => JsonConvert.DeserializeObject<CraftData>(json);

    public StrategyDef Strategy(string? id) =>
        Strategies.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Strategies.FirstOrDefault()
        ?? new StrategyDef { Id = "general", Name = "General" };

    public ModDef? ById(string id) => Mods.FirstOrDefault(m => m.Id == id);

    // Finds the catalog entry for a printed modifier line (numbers are ignored).
    public ModDef? Match(string line)
    {
        _byTemplate ??= BuildIndex();
        var key = Key(line);
        if (_byTemplate.TryGetValue(key, out var def)) return def;
        // Some lines are printed with a leading sign or "an additional" wording — try a looser key.
        var loose = Loose(key);
        return _byTemplate.Values.FirstOrDefault(d => Loose(Key(d.Text)) == loose
                                                      || d.Aliases.Any(a => Loose(Key(a)) == loose));
    }

    // True when `line` is a later line of the multi-line modifier `def`.
    public static bool IsContinuation(ModDef def, string line)
    {
        var key = Key(line);
        return def.Continuation.Any(c => Key(c) == key);
    }

    private Dictionary<string, ModDef> BuildIndex()
    {
        var map = new Dictionary<string, ModDef>(StringComparer.Ordinal);
        foreach (var m in Mods)
        {
            map.TryAdd(Key(m.Text), m);
            foreach (var a in m.Aliases) map.TryAdd(Key(a), m);
        }
        return map;
    }

    // Signs are part of the roll, not the wording: "+#%" / "-#%" / "#%" all match.
    private static string Key(string s) => ItemText.Template(s).ToLowerInvariant().Replace("+#", "#").Replace("-#", "#");
    private static string Loose(string key) => new(key.Where(char.IsLetter).ToArray());
}
