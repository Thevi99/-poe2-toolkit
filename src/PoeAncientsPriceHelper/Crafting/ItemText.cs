using System.Globalization;
using System.Text.RegularExpressions;

namespace PoeAncientsPriceHelper.Crafting;

public enum AffixKind { Unknown, Prefix, Suffix, Implicit, Enchant, Corrupted }

// One modifier line as the game printed it. `Affix` is only known from the advanced copy (Ctrl+Alt+C),
// which prints a "{ Prefix Modifier "Name" (Tier: n) }" header above each modifier's lines.
public sealed record ModLine(string Text, AffixKind Affix, string? AffixName, int? Tier);

// The parts of a Ctrl+C / Ctrl+Alt+C item copy that the crafting helper needs.
public sealed class ParsedItem
{
    public string ItemClass { get; init; } = "";
    public string Rarity { get; init; } = "";
    public string Name { get; init; } = "";
    public string BaseType { get; init; } = "";
    public int? ItemLevel { get; init; }
    public int? Tier { get; init; }
    public bool Corrupted { get; init; }
    public bool Unidentified { get; init; }
    public bool Advanced { get; init; }
    // "Key: Value" lines from the property block (Waystone Tier, Monster Pack Size, Item Rarity, ...).
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<ModLine> Mods { get; init; } = [];

    public bool IsWaystone => ItemClass.Contains("Waystone", StringComparison.OrdinalIgnoreCase)
                              || BaseType.Contains("Waystone", StringComparison.OrdinalIgnoreCase);
    public bool IsTablet => ItemClass.Contains("Tablet", StringComparison.OrdinalIgnoreCase)
                            || BaseType.Contains("Tablet", StringComparison.OrdinalIgnoreCase);

    public RarityKind RarityKind => Rarity.ToLowerInvariant() switch
    {
        "normal" => RarityKind.Normal,
        "magic" => RarityKind.Magic,
        "rare" => RarityKind.Rare,
        "unique" => RarityKind.Unique,
        _ => RarityKind.Other,
    };

    // A property such as "Monster Pack Size: +12% (augmented)" as a number (12). Null when absent.
    public decimal? Number(string property) =>
        Properties.TryGetValue(property, out var v) ? ItemText.FirstNumber(v) : null;
}

public enum RarityKind { Normal, Magic, Rare, Unique, Other }

public static partial class ItemText
{
    private const string Separator = "--------";
    private const string UnscalableSuffix = "— Unscalable Value";

    // Lines that are never modifiers even though they sit in a modifier-looking section.
    private static readonly string[] NoiseStarts =
    [
        "Item Level:", "Requires", "Requirements:", "Level:", "Note:", "Stack Size:", "Sockets:",
        "Place into", "Can be used", "Right click", "Travel to", "Use this", "Waystones can", "Tablets can",
        "Precursor Tablets", "Can only be", "This item can", "Can be modified", "Bring this",
    ];

    // True when the text looks like a PoE item copy at all (the clipboard may hold anything).
    public static bool LooksLikeItem(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Contains("Rarity:", StringComparison.Ordinal)
                                          && text.Contains(Separator, StringComparison.Ordinal);

    public static ParsedItem? Parse(string? text)
    {
        if (!LooksLikeItem(text)) return null;
        var lines = text!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).ToList();
        var sections = new List<List<string>>();
        var current = new List<string>();
        foreach (var line in lines)
        {
            if (line.Trim() == Separator) { sections.Add(current); current = []; continue; }
            if (line.Length > 0) current.Add(line);
        }
        sections.Add(current);
        sections.RemoveAll(s => s.Count == 0);
        if (sections.Count == 0) return null;

        // Header: "Item Class: X", "Rarity: Y", then the name line(s).
        string itemClass = "", rarity = "";
        var names = new List<string>();
        foreach (var l in sections[0])
        {
            if (l.StartsWith("Item Class:", StringComparison.Ordinal)) itemClass = l["Item Class:".Length..].Trim();
            else if (l.StartsWith("Rarity:", StringComparison.Ordinal)) rarity = l["Rarity:".Length..].Trim();
            else names.Add(l.Trim());
        }
        string name = names.Count > 0 ? names[0] : "";
        string baseType = names.Count > 1 ? names[^1] : name;

        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<ModLine>();
        int? ilvl = null;
        bool corrupted = false, unid = false, advanced = false;

        for (int si = 1; si < sections.Count; si++)
        {
            var sec = sections[si];
            // A whole section of "Key: Value" property lines (the block right after the header).
            if (si == 1 && sec.All(IsProperty))
            {
                foreach (var l in sec)
                {
                    int c = l.IndexOf(':');
                    var key = l[..c].Trim();
                    if (key == "Item Level") { ilvl = (int?)FirstNumber(l); continue; }   // tablets: first block
                    props[key] = l[(c + 1)..].Trim();
                }
                continue;
            }

            AffixKind pending = AffixKind.Unknown;
            string? pendingName = null;
            int? pendingTier = null;
            foreach (var raw in sec)
            {
                var l = raw.Trim();
                if (l.StartsWith("Item Level:", StringComparison.Ordinal)) { ilvl = (int?)FirstNumber(l); continue; }
                if (l == "Corrupted") { corrupted = true; continue; }
                if (l == "Unidentified") { unid = true; continue; }
                if (l.StartsWith('{'))
                {
                    advanced = true;
                    (pending, pendingName, pendingTier) = ParseAdvancedHeader(l);
                    continue;
                }
                if (NoiseStarts.Any(n => l.StartsWith(n, StringComparison.OrdinalIgnoreCase))) continue;
                if (IsProperty(l) && !char.IsDigit(l[0]) && !l.Contains('%') && mods.Count == 0 && pending == AffixKind.Unknown)
                {
                    int c = l.IndexOf(':');
                    props.TryAdd(l[..c].Trim(), l[(c + 1)..].Trim());
                    continue;
                }

                var affix = pending;
                // Fixed-value mods end with " — Unscalable Value" in the advanced copy.
                var text2 = l.EndsWith(UnscalableSuffix, StringComparison.Ordinal) ? l[..^UnscalableSuffix.Length].TrimEnd() : l;
                foreach (var (tag, kind) in TagKinds)
                {
                    if (text2.EndsWith(tag, StringComparison.OrdinalIgnoreCase))
                    {
                        text2 = text2[..^tag.Length].TrimEnd();
                        if (kind != AffixKind.Unknown) affix = kind;
                    }
                }
                // Flavour text is usually quoted or italic prose; skip obvious quote lines.
                if (text2.StartsWith('"') && text2.EndsWith('"')) continue;
                mods.Add(new ModLine(StripRanges(text2), affix, pendingName, pendingTier));
            }
        }

        int? tier = null;
        if (props.TryGetValue("Waystone Tier", out var wt)) tier = (int?)FirstNumber(wt);
        else if (TierInName().Match(baseType) is { Success: true } m) tier = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);

        return new ParsedItem
        {
            ItemClass = itemClass,
            Rarity = rarity,
            Name = name,
            BaseType = baseType,
            ItemLevel = ilvl,
            Tier = tier,
            Corrupted = corrupted,
            Unidentified = unid,
            Advanced = advanced,
            Properties = props,
            Mods = mods,
        };
    }

    private static readonly (string Tag, AffixKind Kind)[] TagKinds =
    [
        ("(implicit)", AffixKind.Implicit), ("(enchant)", AffixKind.Enchant), ("(corrupted)", AffixKind.Corrupted),
        ("(crafted)", AffixKind.Unknown), ("(rune)", AffixKind.Unknown), ("(augmented)", AffixKind.Unknown),
        ("(desecrated)", AffixKind.Unknown), ("(fractured)", AffixKind.Unknown),
    ];

    private static bool IsProperty(string l)
    {
        int c = l.IndexOf(": ", StringComparison.Ordinal);
        return c > 0 && c < 40 && !l.StartsWith('{');
    }

    // { Prefix Modifier "Burning" (Tier: 1) }  /  { Implicit Modifier }  /  { Corrupted Suffix Modifier ... }
    private static (AffixKind, string?, int?) ParseAdvancedHeader(string l)
    {
        var kind = AffixKind.Unknown;
        if (l.Contains("Prefix", StringComparison.OrdinalIgnoreCase)) kind = AffixKind.Prefix;
        else if (l.Contains("Suffix", StringComparison.OrdinalIgnoreCase)) kind = AffixKind.Suffix;
        else if (l.Contains("Implicit", StringComparison.OrdinalIgnoreCase)) kind = AffixKind.Implicit;
        else if (l.Contains("Corrupted", StringComparison.OrdinalIgnoreCase)) kind = AffixKind.Corrupted;
        else if (l.Contains("Enchant", StringComparison.OrdinalIgnoreCase)) kind = AffixKind.Enchant;
        var nm = QuotedName().Match(l);
        var tm = TierTag().Match(l);
        return (kind, nm.Success ? nm.Groups[1].Value : null,
            tm.Success ? int.Parse(tm.Groups[1].Value, CultureInfo.InvariantCulture) : null);
    }

    // Advanced copy prints rolled values with their range: "30(20-30)% increased ..." → "30% increased ...".
    public static string StripRanges(string s) => RangeAfterNumber().Replace(s, "$1");

    // Replace every number in a line with "#" so it can be matched against catalog templates.
    public static string Template(string s) => NumberToken().Replace(StripRanges(s), "#").Trim();

    public static IReadOnlyList<decimal> Numbers(string s) =>
        NumberToken().Matches(StripRanges(s)).Select(m => decimal.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();

    public static decimal? FirstNumber(string s)
    {
        var m = NumberToken().Match(s);
        return m.Success ? decimal.Parse(m.Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\(\s*-?\d+(?:\.\d+)?\s*-\s*-?\d+(?:\.\d+)?\s*\)")]
    private static partial Regex RangeAfterNumber();
    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex NumberToken();
    [GeneratedRegex(@"\(Tier\s+(\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex TierInName();
    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedName();
    [GeneratedRegex(@"Tier:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TierTag();
}
