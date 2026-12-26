using System.Drawing;
using PoeAncientsPriceHelper.Market;

namespace PoeAncientsPriceHelper.Crafting;

// Glue between the data, the live market and the UI: evaluates a copied item for the chosen plan and
// turns the result into an overlay card. Thai/English text is chosen by the UI language.
internal sealed class CraftService
{
    private readonly Func<MarketSnapshot?> _snapshot;

    public CraftData Data { get; private set; }

    public CraftService(Func<MarketSnapshot?> snapshot, CraftData? data = null)
    {
        _snapshot = snapshot;
        Data = data ?? CraftData.Load();
    }

    public void Reload() => Data = CraftData.Load();

    public decimal? PriceInExalted(string currencyName)
    {
        var snap = _snapshot();
        var q = snap?.Quotes.FirstOrDefault(x => string.Equals(x.Name, currencyName, StringComparison.OrdinalIgnoreCase));
        if (q is not null) return q.Exalted;
        return string.Equals(currencyName, "Exalted Orb", StringComparison.OrdinalIgnoreCase) ? 1m : null;
    }

    public CraftEvaluation Evaluate(ParsedItem item, AppConfig config) =>
        new WaystoneEvaluator(Data, PriceInExalted).Evaluate(item, config.CraftStrategy, config.CraftBlockedMods);

    public static Color VerdictColor(Verdict v) => v switch
    {
        Verdict.Good => Color.FromArgb(61, 220, 132),
        Verdict.Neutral => Color.FromArgb(200, 208, 224),
        Verdict.Unknown => Color.FromArgb(150, 160, 180),
        Verdict.Warn => Color.FromArgb(232, 194, 106),
        Verdict.Danger => Color.FromArgb(255, 140, 70),
        _ => Color.FromArgb(255, 92, 108),
    };

    public static string VerdictMarker(Verdict v) => v switch
    {
        Verdict.Good => "✓",
        Verdict.Neutral => "·",
        Verdict.Unknown => "?",
        Verdict.Warn => "!",
        Verdict.Danger => "⚠",
        _ => "✖",
    };

    public static Color GradeColor(string grade) => grade switch
    {
        "S" => Color.FromArgb(232, 194, 106),
        "A" => Color.FromArgb(61, 220, 132),
        "B" => Color.FromArgb(124, 156, 255),
        "C" => Color.FromArgb(200, 208, 224),
        "D" => Color.FromArgb(150, 160, 180),
        _ => Color.FromArgb(255, 92, 108),
    };

    public static string PlanName(StrategyDef s, bool thai) => thai && s.NameTh.Length > 0 ? s.NameTh : s.Name;

    public static string ModNote(ModVerdict m, bool thai)
    {
        string side = m.Line.Affix switch
        {
            AffixKind.Prefix => "P",
            AffixKind.Suffix => "S",
            AffixKind.Corrupted => thai ? "คอรัป" : "corr",
            _ => m.Def?.Affix switch { "prefix" => "P", "suffix" => "S", _ => "" },
        };
        string tier = m.Line.Tier is { } t ? $"T{t}" : "";
        string roll = RollQuality.Of(m) is { } q ? (thai ? $"โรล {q}%" : $"roll {q}%") : "";
        return string.Join(" ", new[] { side, tier, roll }.Where(x => x.Length > 0));
    }

    public CraftCard BuildCard(CraftEvaluation e, bool thai, string hotkey)
    {
        var item = e.Item;
        string kind = item.IsTablet ? "Tablet" : (thai ? "แมพ" : "Waystone");
        string title = item.Name.Length > 0 && item.Name != item.BaseType ? $"{item.Name}" : item.BaseType;
        var sub = new List<string>();
        if (item.Name != item.BaseType && item.BaseType.Length > 0) sub.Add(item.BaseType);
        else sub.Add(kind);
        if (item.Tier is { } tier && !string.Join(" ", sub).Contains("Tier", StringComparison.Ordinal)) sub.Add($"T{tier}");
        sub.Add(item.Rarity);
        if (item.Corrupted) sub.Add("Corrupted");
        sub.Add((thai ? "สาย " : "Plan: ") + PlanName(e.Strategy, thai));

        var lines = new List<CardLine>();
        if (e.Highlights.Count > 0)
        {
            lines.Add(new CardLine(thai ? "ค่าของแมพ" : "Map bonuses", Color.Gray, Header: true));
            foreach (var (name, value) in e.Highlights)
                lines.Add(new CardLine($"{PropertyLabel(name, thai)}  {value}", Color.FromArgb(200, 214, 255), "•"));
        }
        if (e.Mods.Count > 0)
        {
            lines.Add(new CardLine(thai ? $"ม็อด ({e.Mods.Count})" : $"Modifiers ({e.Mods.Count})", Color.Gray, Header: true));
            foreach (var m in e.Mods)
            {
                var color = VerdictColor(m.Verdict);
                lines.Add(new CardLine(Shorten(m.Line.Text, 60), color, VerdictMarker(m.Verdict), ModNote(m, thai)));
                if (thai && m.Def is { Th.Length: > 0 } d && m.Verdict is Verdict.Danger or Verdict.Blocked or Verdict.Warn)
                    lines.Add(new CardLine("   " + Shorten(d.Th, 64), Color.FromArgb(170, color), ""));
            }
        }
        else if (item.RarityKind == RarityKind.Normal)
        {
            lines.Add(new CardLine(thai ? "ยังไม่มีม็อด" : "No modifiers yet", Color.Gray, "·"));
        }

        string verdict = e.Runnable
            ? (e.DangerCount > 0 ? (thai ? $"ลงได้ แต่ระวังม็อดอันตราย {e.DangerCount} ตัว" : $"Runnable — {e.DangerCount} dangerous mod(s)") : "")
            : (thai ? $"ห้ามลง: มีม็อดต้องห้าม {e.BlockedCount} ตัว" : $"Don't run: {e.BlockedCount} blocked mod(s)");
        if (verdict.Length > 0)
            lines.Insert(0, new CardLine(verdict, e.Runnable ? VerdictColor(Verdict.Danger) : VerdictColor(Verdict.Blocked),
                e.Runnable ? "⚠" : "✖"));

        var step = e.Next;
        string next = (thai ? "ขั้นต่อไป: " : "Next: ") + (thai ? step.ActionTh : step.Action);
        if (step.CostExalted is { } c && c > 0) next += $"  (~{Compact(c)} ex)";

        string footer = thai
            ? $"{hotkey} อีกครั้งหรือ Esc เพื่อปิด · ตั้งม็อดต้องห้ามได้ที่หน้า คราฟแมพ"
            : $"{hotkey} again or Esc to close · set blocked mods on the Map crafting page";

        string score = e.Runnable ? $"{e.Score}%" : "";
        return new CraftCard(title, string.Join(" · ", sub), e.Grade, GradeColor(e.Grade), score, lines, next, footer);
    }

    public static string PropertyLabel(string name, bool thai) => !thai ? name : name switch
    {
        "Item Rarity" => "Item Rarity (ความหายากของไอเทม)",
        "Pack Size" or "Monster Pack Size" => "Pack Size (ขนาดฝูงมอน)",
        "Monster Rarity" => "Monster Rarity (มอนเมจิก/แรร์)",
        "Monster Effectiveness" => "Monster Effectiveness (มอนเก่งขึ้น ดรอปเยอะขึ้น)",
        "Magic Monsters" => "มอนเมจิก",
        "Rare Monsters" => "มอนแรร์",
        "Waystone Drop Chance" => "Waystone Drop Chance (โอกาสดรอปแมพ)",
        "Item Quantity" => "จำนวนไอเทม",
        "Revives Available" => "ชุบได้",
        "Tablet slots" => "ช่อง Tablet",
        _ => name,
    };

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Compact(decimal v) =>
        v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.#") : v.ToString("0.##");
}
