namespace PoeAncientsPriceHelper;

// Picks which of the visible Island Rumours is worth sailing to, from the sheet's tier ratings.
// Pure (no UI), so it is unit-tested. Rows the OCR could not resolve never win.
internal sealed record RumourAdvice(IReadOnlySet<int> Best, RumourAdvice.Verdict Kind, string Headline, string? Detail, string? Tip)
{
    internal enum Verdict { None, Go, Skip }
}

internal static class RumourAdvisor
{
    // Tier → score. C and below is "not worth a logbook".
    public static int Score(RatingTier tier) => tier switch
    {
        RatingTier.SPlus => 9, RatingTier.S => 8, RatingTier.APlus => 7, RatingTier.A => 6,
        RatingTier.BPlus => 5, RatingTier.B => 4, RatingTier.C => 3, RatingTier.D => 2, RatingTier.F => 1,
        _ => 0,
    };

    private const int WorthIt = 4;   // B or better

    public static RumourAdvice Advise(IReadOnlyList<RumourResultRow> rows, bool thai)
    {
        var scored = rows.Select((r, i) => (i, r.Entry, S: r.Entry is { } e ? Score(RumourRating.Tier(e.Rating)) : 0)).ToList();
        int top = scored.Count == 0 ? 0 : scored.Max(x => x.S);
        // The panel shows up to 3 rumours, but a region can hold more: they rotate when the item layout changes.
        string? tip = rows.Count >= 3
            ? (thai ? "อาจมี rumour ซ่อนอยู่: ขยับของในกระเป๋า 1 ช่อง แล้วชี้ไอคอนเรือใหม่"
                    : "More rumours may be hidden: move an inventory item one slot, then hover the ship again")
            : null;
        if (top == 0)
            return new RumourAdvice(new HashSet<int>(), RumourAdvice.Verdict.None, "", null, tip);

        var best = scored.Where(x => x.S == top).ToList();
        var bestSet = best.Select(x => x.i).ToHashSet();
        var e = best[0].Entry!;
        if (top < WorthIt)
        {
            string head = thai ? $"ไม่คุ้ม — ดีสุดแค่ {e.Rating}: ข้าม logbook นี้ได้"
                               : $"Not worth it — best is only {e.Rating}: skip this logbook";
            return new RumourAdvice(bestSet, RumourAdvice.Verdict.Skip, head, null, tip);
        }

        string names = string.Join(" / ", best.Select(x => x.Entry!.Rumor).Distinct());
        string headline = (thai ? "แนะนำไป: " : "Sail to: ") + names + $"  ({e.Rating})";
        var parts = new List<string>();
        if (e.Kind.Length > 0) parts.Add(e.Kind);
        if (e.MapType.Length > 0) parts.Add(e.MapType);
        if (e.Mods.Length > 0) parts.Add(e.Mods);
        if (e.Note.Length > 0) parts.Add(e.Note);
        if (e.Rating.Contains("RNG", StringComparison.OrdinalIgnoreCase) || e.Rating.Contains("gamble", StringComparison.OrdinalIgnoreCase))
            parts.Add(thai ? "ดวงล้วน" : "a gamble");
        return new RumourAdvice(bestSet, RumourAdvice.Verdict.Go, headline, parts.Count > 0 ? string.Join(" · ", parts) : null, tip);
    }
}
