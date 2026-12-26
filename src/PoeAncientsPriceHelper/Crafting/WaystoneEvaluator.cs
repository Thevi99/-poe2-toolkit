namespace PoeAncientsPriceHelper.Crafting;

public enum Verdict { Good, Neutral, Unknown, Warn, Danger, Blocked }

public sealed record ModVerdict(ModLine Line, ModDef? Def, Verdict Verdict);

// How high a roll sits inside its mod's range, 0–100 (null when the mod has no range, a fixed value, or
// the number is far outside the known range — e.g. a different tablet base with other values).
public static class RollQuality
{
    public static int? Of(ModVerdict m)
    {
        if (m.Def is not { Range: [var min, var max] } || max <= min) return null;
        if (ItemText.FirstNumber(m.Line.Text) is not { } raw) return null;
        double v = Math.Abs((double)raw);
        if (v < min * 0.8 || v > max * 1.25) return null;
        return (int)Math.Round(Math.Clamp((v - min) / (max - min), 0, 1) * 100);
    }
}

// One step of advice: which currency to use next (or none), and why.
public sealed record CraftStep(string? CurrencyKey, string Action, string ActionTh, decimal? CostExalted = null);

public sealed record CraftEvaluation(
    ParsedItem Item,
    StrategyDef Strategy,
    IReadOnlyList<ModVerdict> Mods,
    double Juice,
    int Score,
    string Grade,
    bool Runnable,
    IReadOnlyList<(string Name, string Value)> Highlights,
    CraftStep Next)
{
    public int BlockedCount => Mods.Count(m => m.Verdict == Verdict.Blocked);
    public int DangerCount => Mods.Count(m => m.Verdict == Verdict.Danger);
    public int GoodCount => Mods.Count(m => m.Verdict == Verdict.Good);
}

// Pure (no UI) waystone / tablet evaluation for PoE 2 1.0: classify every mod for the chosen plan,
// score the waystone's header bonuses, and recommend the next crafting step. Prices come from an
// optional lookup so it stays unit-testable without the live market.
public sealed class WaystoneEvaluator(CraftData data, Func<string, decimal?>? priceInExalted = null)
{
    // Header bonuses a 1.0 waystone prints (each mod adds a fixed amount to one of them), in display
    // order, with a typical value on a 6-mod T15 waystone used to derive a plan's score reference.
    public static readonly (string Name, double Typical)[] JuiceProperties =
    [
        ("Item Rarity", 45), ("Pack Size", 24), ("Monster Rarity", 60), ("Monster Effectiveness", 45),
        ("Waystone Drop Chance", 110),
        // Pre-0.5 names, still parsed for old items.
        ("Monster Pack Size", 24), ("Rare Monsters", 30), ("Magic Monsters", 30), ("Item Quantity", 20),
    ];

    public CraftEvaluation Evaluate(ParsedItem item, string? strategyId, IReadOnlyCollection<string> blocked)
    {
        var plan = data.Strategy(strategyId);
        var avoid = new HashSet<string>(plan.AvoidMods, StringComparer.OrdinalIgnoreCase);
        var want = new HashSet<string>(plan.WantMods.Concat(plan.TabletMods), StringComparer.OrdinalIgnoreCase);
        var blockedSet = new HashSet<string>(blocked, StringComparer.OrdinalIgnoreCase);

        var verdicts = new List<ModVerdict>();
        ModDef? lastDef = null;
        string? lastGroup = null;
        foreach (var line in item.Mods)
        {
            // Implicits (tablet type / uses) and unique-only lines are never something to craft around.
            if (line.Affix == AffixKind.Implicit) continue;
            if (lastDef is not null && CraftData.IsContinuation(lastDef, line.Text)) continue;
            var def = data.Match(line.Text);
            // Unknown follow-up line under the same advanced header as a known mod: part of that mod.
            if (def is null && lastDef is not null && line.AffixName is not null && line.AffixName == lastGroup) continue;
            lastDef = def;
            lastGroup = line.AffixName;

            Verdict v;
            if (def is null) v = Verdict.Unknown;
            else if (blockedSet.Contains(def.Id)) v = Verdict.Blocked;
            else if (def.Danger >= 2) v = Verdict.Danger;
            else if (avoid.Contains(def.Id) || def.Danger == 1) v = Verdict.Warn;
            else if (want.Contains(def.Id) || def.Tags.Any(t => plan.TagWeights.TryGetValue(t, out var w) && w > 0)) v = Verdict.Good;
            else v = Verdict.Neutral;
            verdicts.Add(new ModVerdict(line, def, v));
        }

        double juice = 0;
        var highlights = new List<(string, string)>();
        foreach (var (p, _) in JuiceProperties)
        {
            if (!item.Properties.TryGetValue(p, out var raw)) continue;
            highlights.Add((p, raw.Replace("(augmented)", "").Trim()));
            if (item.Number(p) is { } value && plan.PropertyWeights.TryGetValue(p, out var w)) juice += (double)value * w;
        }
        foreach (var mv in verdicts)
            if (mv.Def is not null)
                foreach (var t in mv.Def.Tags)
                    if (plan.TagWeights.TryGetValue(t, out var w)) juice += w;

        int explicitMods = verdicts.Count;
        double reference;
        if (item.IsTablet)
        {
            if (plan.TabletBases.Any(b => item.BaseType.Contains(b.Replace(" Tablet", ""), StringComparison.OrdinalIgnoreCase)
                                          || item.Name.Contains(b.Replace(" Tablet", ""), StringComparison.OrdinalIgnoreCase)))
                juice += plan.TabletBaseBonus;
            reference = plan.TabletScoreReference;
        }
        else
        {
            juice += explicitMods * plan.ModCountWeight;
            if (item.Properties.ContainsKey("Revives Available"))
                highlights.Add(("Revives Available", item.Properties["Revives Available"].Replace("(augmented)", "").Trim()));
            highlights.Add(("Tablet slots", TabletSlots(explicitMods).ToString()));
            reference = plan.ScoreReference > 0 ? plan.ScoreReference : DerivedReference(plan);
        }

        bool blockedAny = verdicts.Any(m => m.Verdict == Verdict.Blocked);
        int dangers = verdicts.Count(m => m.Verdict == Verdict.Danger);
        int score = reference > 0 ? (int)Math.Round(Math.Clamp(juice / reference, 0, 1.5) * 100) : 0;
        if (blockedAny) score = Math.Min(score, 15);
        else score = Math.Max(0, score - dangers * 10);

        string grade = blockedAny ? "✖" : score switch
        {
            >= 100 => "S",
            >= 75 => "A",
            >= 50 => "B",
            >= 25 => "C",
            _ => "D",
        };

        var next = Advise(item, verdicts, plan);
        return new CraftEvaluation(item, plan, verdicts, juice, score, grade, !blockedAny, highlights, next);
    }

    // 1.0: 1 tablet slot with 0–2 waystone mods, 2 with 3–5, 3 with 6+.
    public static int TabletSlots(int mods) => mods >= 6 ? 3 : mods >= 3 ? 2 : 1;

    // 1.0: revives = 6 − mods, capped at 5, floor 0.
    public static int Revives(int mods) => Math.Clamp(6 - mods, 0, 5);

    internal static double DerivedReference(StrategyDef plan)
    {
        double r = 6 * plan.ModCountWeight;
        foreach (var (p, typical) in JuiceProperties)
            if (plan.PropertyWeights.TryGetValue(p, out var w)) r += typical * w;
        return r;
    }

    private CraftStep Step(string? key, string en, string th) =>
        new(key, en, th, key is null ? null : Cost(key));

    private decimal? Cost(string key) =>
        priceInExalted is not null && data.Rules.Currency.TryGetValue(key, out var name) ? priceInExalted(name) : null;

    internal CraftStep Advise(ParsedItem item, IReadOnlyList<ModVerdict> mods, StrategyDef plan)
    {
        var r = data.Rules;
        int tier = item.Tier ?? 0;
        int count = mods.Count;
        int prefixes = mods.Count(m => m.Line.Affix == AffixKind.Prefix || (m.Line.Affix == AffixKind.Unknown && m.Def?.Affix == "prefix"));
        int suffixes = mods.Count(m => m.Line.Affix == AffixKind.Suffix || (m.Line.Affix == AffixKind.Unknown && m.Def?.Affix == "suffix"));
        int bad = mods.Count(m => m.Verdict is Verdict.Blocked);

        if (item.IsTablet)
        {
            if (item.RarityKind == RarityKind.Unique) return Step(null, "Unique tablet — slot it.", "Tablet ยูนีค ใส่ได้เลย");
            if (bad > 0) return Step(null, "Has a blocked mod — use another tablet (Vaal Orb can't be used on tablets).",
                "มีม็อดต้องห้าม เปลี่ยนไปใช้ Tablet อันอื่น (ใช้ Vaal กับ Tablet ไม่ได้)");
            if (item.Corrupted) return Step(null, "Corrupted — use as is.", "ติด Corrupted แล้ว ใช้ได้เลย");
            return item.RarityKind switch
            {
                RarityKind.Normal => Step("transmute", "Transmute for a first mod (or Orb of Chance for a unique).",
                    "ใช้ Transmutation เพิ่มม็อดแรก (หรือ Orb of Chance ลุ้นยูนีค)"),
                RarityKind.Magic when count < 2 => Step("augment", "Augment for the second mod.", "ใช้ Augmentation เพิ่มม็อดที่สอง"),
                RarityKind.Magic => Step(null, "Ready — slot it. Regal only if you unlocked rare tablets on the Atlas.",
                    "พร้อมใช้แล้ว (ใช้ Regal ต่อได้ถ้าปลดล็อก Tablet แรร์ใน Atlas แล้ว)"),
                RarityKind.Rare when count < 4 => Step("exalt", "Exalt to add a mod (rare tablets hold up to 4).",
                    "ใช้ Exalted เพิ่มม็อด (Tablet แรร์ได้สูงสุด 4 ม็อด)"),
                _ => Step(null, "Ready — slot it.", "พร้อมแล้ว ใส่ลง Map Device ได้เลย"),
            };
        }

        if (item.Unidentified) return Step(null, "Identify it first (waystones must be identified to run).",
            "ต้อง Identify ก่อน (แมพที่ยังไม่ identify ใช้ไม่ได้)");
        if (item.Corrupted)
            return bad > 0
                ? Step(null, "Corrupted with a blocked mod — can't be changed; don't run it with this build.",
                    "ติด Corrupted และมีม็อดต้องห้าม แก้ไม่ได้แล้ว ไม่ควรลงกับบิลด์นี้")
                : Step(null, "Corrupted — run it.", "ติด Corrupted แล้ว ลงได้เลย");

        switch (item.RarityKind)
        {
            case RarityKind.Normal:
                if (tier > 0 && tier < r.AlchemyFromTier)
                    return Step("transmute", "Transmute (+ Augment) — cheap is fine at this tier.", "ใช้ Transmutation (+ Augmentation) แมพเทียร์นี้ไม่ต้องลงทุนมาก");
                return Step("alchemy", "Orb of Alchemy → rare with 4 mods.", "ใช้ Orb of Alchemy ทำเป็นแรร์ 4 ม็อด");
            case RarityKind.Magic:
                if (bad > 0) return Step("regal", "Blocked mod on a magic map: Regal, then Annul/Chaos it away — or just use another map.",
                    "มีม็อดต้องห้ามบนแมพเมจิก: Regal แล้วใช้ Annulment/Chaos ลบทิ้ง หรือเปลี่ยนแมพ");
                if (count < 2) return Step("augment", "Augment for the second mod.", "ใช้ Augmentation เพิ่มม็อดที่สอง");
                return Step("regal", "Regal to rare.", "ใช้ Regal ทำเป็นแรร์");
            case RarityKind.Rare:
                if (bad > 0)
                    return bad == 1
                        ? Step("annul", "One blocked mod: Orb of Annulment (random, loses that mod's bonus) or Chaos Orb (swaps a random mod). Re-check after each orb.",
                            "มีม็อดต้องห้าม 1 ตัว: ใช้ Annulment (ลบสุ่ม 1 ม็อด) หรือ Chaos (สุ่มเปลี่ยน 1 ม็อด) แล้วกดเช็คใหม่ทุกครั้ง")
                        : Step(null, "Several blocked mods — not worth fixing; run a different map.",
                            "มีม็อดต้องห้ามหลายตัว ไม่คุ้มแก้ เปลี่ยนไปลงแมพอื่น");
                bool full = count >= r.MaxPrefixes + r.MaxSuffixes
                            || (prefixes >= r.MaxPrefixes && suffixes >= r.MaxSuffixes);
                int target = tier >= r.ExaltFromTier ? r.ExaltTargetMods : 4;
                if (!full && count < target)
                {
                    string side = prefixes >= r.MaxPrefixes ? " (prefixes full → suffix)" : suffixes >= r.MaxSuffixes ? " (suffixes full → prefix)" : "";
                    string sideTh = prefixes >= r.MaxPrefixes ? " (prefix เต็ม จะได้ suffix)" : suffixes >= r.MaxSuffixes ? " (suffix เต็ม จะได้ prefix)" : "";
                    string why = count + 1 == 6 ? " 6 mods = 0 revives but 3 tablet slots." : "";
                    string whyTh = count + 1 == 6 ? " ม็อดที่ 6 ทำให้ชุบเหลือ 0 แต่ได้ช่อง Tablet ที่ 3" : "";
                    return Step("exalt", $"Exalted Orb to add a mod{side}.{why}", $"ใช้ Exalted เพิ่มม็อด{sideTh}{whyTh}");
                }
                if (full && plan.CorruptFullRares && tier >= r.ExaltFromTier)
                    return Step("vaal", "Done. Optional Vaal: 25% nothing · 25% tier ±1 (T16!) · 25% one side reforged · 25% up to 8 mods. Can make the map much harder.",
                        "เสร็จแล้ว ถ้าจะลุ้นใช้ Vaal: 25% ไม่เปลี่ยน · 25% เทียร์ ±1 (ได้ T16) · 25% สุ่มฝั่งหนึ่งใหม่ · 25% ม็อดเพิ่มสูงสุด 8 (แมพอาจยากขึ้นมาก)");
                return Step(null, "Ready — run it.", "พร้อมแล้ว ลงได้เลย");
            default:
                return Step(null, "Nothing to craft.", "ไม่มีอะไรให้คราฟ");
        }
    }
}
