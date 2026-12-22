using System.Text;

namespace PoeAncientsPriceHelper;

// Parses the community rumour sheet's CSV export (columns: Rumor, Map Type, Mods, Rating) into entries.
// Tolerant of the sheet's quirks: the header row, blank separator rows, and section-header rows
// ("Sagas,,," / "Unique Maps,,," / "Bosses,,,") are all dropped because a real entry needs both a name
// and a rating. Quoted fields with embedded commas ("Wild,.Roaming Free") are handled, and values
// (including the "(see notes)" / slash-separated mods) are preserved verbatim.
internal static class RumourCsv
{
    public static List<RumourEntry> Parse(string csv)
    {
        var result = new List<RumourEntry>();
        var remarks = new List<string>();
        string section = "";
        using var reader = new StringReader(csv);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var fields = SplitLine(line);
            if (fields.Count < 4) continue;

            string rumor = fields[0].Trim();
            string mapType = fields[1].Trim();
            string mods = fields[2].Trim();
            string rating = fields[3].Trim();

            if (rumor.Equals("Rumor", StringComparison.OrdinalIgnoreCase)) continue;   // header row
            // A data row needs both a name and a rating; this drops blank separators and the section
            // headers (whose Rating column is empty). A lone first-column cell is either a section header
            // ("Sagas") or a free-text remark the sheet adds under the table.
            if (rumor.Length == 0) continue;
            if (rating.Length == 0)
            {
                if (mapType.Length == 0 && mods.Length == 0)
                {
                    if (rumor.Length <= 20 && !rumor.Contains(' ')) section = SectionKind(rumor);
                    else remarks.Add(rumor);
                }
                continue;
            }

            // "D (เลื่อนดูข้างล่าง)" = "scroll down in the sheet": meaningless outside the sheet, so drop it.
            rating = System.Text.RegularExpressions.Regex.Replace(rating, @"\s*\([^)]*เลื่อน[^)]*\)", "").Trim();

            // The Thai sheet tags each name: "Fallen Stars (Grand Expedition ดีสุด)", "A good fellow ( UNIQUE MAP)",
            // "It's Warm(Warm but Risky) (Grand Expedition)". Peel trailing (...) groups into kind / note /
            // alternate on-screen wording.
            string kind = section, note = "";
            var aliases = new List<string>();
            while (TrailingGroup(rumor) is { } g)
            {
                rumor = g.Head;
                string inner = g.Inner, lower = inner.ToLowerInvariant();
                if (section == "Saga") { note = Join(inner, note); continue; }
                string? k = lower.Contains("unique map") ? "Unique Map"
                          : lower.Contains("grand expedition") ? "Grand Expedition"
                          : lower.Contains("boss") ? "Boss" : null;
                if (k is not null)
                {
                    kind = k;
                    var rest = System.Text.RegularExpressions.Regex.Replace(inner, "(?i)unique map|grand expedition|boss", "").Trim();
                    if (rest.Length > 0) note = Join(rest, note);
                }
                else aliases.Add(inner);
            }
            if (rumor.Length == 0) continue;

            result.Add(new RumourEntry(rumor, mapType, mods, rating, kind, note));
            foreach (var alias in aliases)   // the panel may show the alternate wording ("Warm but risky...")
                result.Add(new RumourEntry(alias, mapType, mods, rating, kind, note));
        }

        // Attach a free-text remark to the rumour it talks about ("Fallen Star ดีที่สุดเพราะ ...").
        for (int i = 0; i < result.Count; i++)
        {
            var words = result[i].Rumor.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) continue;
            string stem = words[0] + " " + words[1].TrimEnd('s', 'S');
            var hit = remarks.FirstOrDefault(r => r.StartsWith(stem, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) result[i] = result[i] with { Note = Join(result[i].Note, hit[stem.Length..].TrimStart('s', 'S').Trim()) };
        }
        return result;
    }

    private static string SectionKind(string header) => header.ToLowerInvariant() switch
    {
        "sagas" or "saga" => "Saga",
        "bosses" or "boss" => "Boss",
        "unique maps" => "Unique Map",
        _ => "",
    };

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + " · " + b;

    // "Name (inner)" -> ("Name", "inner"); null when the text doesn't end with a bracket group.
    private static (string Head, string Inner)? TrailingGroup(string s)
    {
        s = s.TrimEnd();
        if (!s.EndsWith(')')) return null;
        int open = s.LastIndexOf('(');
        if (open < 0) return null;
        return (s[..open].Trim(), s[(open + 1)..^1].Trim());
    }

    // Minimal RFC-4180-style field splitter: double-quoted fields may contain commas, and "" is an
    // escaped quote. (The sheet has no newlines inside fields, so line-by-line reading is safe.)
    private static List<string> SplitLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
