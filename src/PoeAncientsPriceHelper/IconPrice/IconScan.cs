using System.Drawing;
using System.Drawing.Imaging;
using PoeAncientsPriceHelper.Market;

namespace PoeAncientsPriceHelper.IconPrice;

// One recognised item, in physical screen pixels. Several names when the art is shared / ambiguous.
internal sealed record IconRow(Rectangle Bounds, string[] Names, MarketQuote[] Entries, double Score)
{
    private const decimal SamePrice = 1.3m;   // candidates within this ratio may share one label

    // (lowest possible value in the chosen currency, currency code, certain?). Null = no trade data.
    // Not certain = the art could be several items at different prices → shown as "at least".
    public (decimal Value, string Code, bool Certain)? Price(PriceCurrency currency)
    {
        var priced = Entries.Where(e => e.HasMarketData).ToList();
        if (priced.Count == 0) return null;
        decimal low = priced.Min(e => e.Divine), high = priced.Max(e => e.Divine);
        var (code, pick) = currency switch
        {
            PriceCurrency.Divine => ("div", (Func<MarketQuote, decimal>)(e => e.Divine)),
            PriceCurrency.Chaos => ("c", e => e.Chaos),
            PriceCurrency.Exalted => ("ex", e => e.Exalted),
            _ => low >= 1m ? ("div", (Func<MarketQuote, decimal>)(e => e.Divine)) : ("ex", e => e.Exalted),
        };
        bool same = high <= low * SamePrice || low == high;
        return (priced.Min(pick), code, same && priced.Count == Entries.Length);
    }

    public decimal SortValue => Entries.Where(e => e.HasMarketData).Select(e => e.Divine).DefaultIfEmpty(0).Min();
}

internal sealed record IconScanResult(int Grids, List<IconRow> Rows, Rectangle Area);

internal static class IconScan
{
    // icon URL → { display name → quote } for everything drawn with that art.
    public static Dictionary<string, Dictionary<string, MarketQuote>> BuildIndex(MarketSnapshot snap)
    {
        var index = new Dictionary<string, Dictionary<string, MarketQuote>>(StringComparer.Ordinal);
        foreach (var q in snap.Quotes)
        {
            if (string.IsNullOrEmpty(q.ImageUrl)) continue;
            var name = q.IsVariant && q.BaseType is { Length: > 0 } b ? $"{q.Name} ({b})" : q.Name;
            if (!index.TryGetValue(q.ImageUrl, out var names)) index[q.ImageUrl] = names = new(StringComparer.Ordinal);
            names.TryAdd(name, q);
        }
        return index;
    }

    // Screenshot of the game's client area (falls back to the primary screen) as BGRA bytes.
    public static (byte[] Pixels, int Width, int Height, Rectangle Area) Capture()
    {
        var area = GameWindow.TryGet(out var game) && game.ClientBounds.Width >= 400 && game.ClientBounds.Height >= 300
            ? game.ClientBounds
            : (System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
        using var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(area.Left, area.Top, 0, 0, area.Size, CopyPixelOperation.SourceCopy);
        var data = bmp.LockBits(new Rectangle(0, 0, area.Width, area.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[area.Width * area.Height * 4];
            for (int y = 0; y < area.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * area.Width * 4, area.Width * 4);
            return (bytes, area.Width, area.Height, area);
        }
        finally { bmp.UnlockBits(data); }
    }

    public static async Task<IconScanResult> ScanAsync(byte[] pixels, int width, int height, Rectangle area,
        IconMatch.IconLibrary library, Dictionary<string, Dictionary<string, MarketQuote>> index)
    {
        // (grid, rescaled image, scale)
        var found = new List<(IconMatch.Grid Grid, byte[] Px, int W, int H, double Scale)>();
        foreach (var factor in IconMatch.CellScales)
        {
            double scale = IconMatch.Cell / (IconMatch.CellPerHeight * height * factor);
            var (small, w, h) = await IconImaging.ResizeAsync(pixels, width, height, scale);
            foreach (var g in await Task.Run(() => IconMatch.FindGrids(small, w, h)))
                found.Add((g, small, w, h, scale));
        }
        if (found.Count == 0) return new IconScanResult(0, [], area);

        var grids = PickGrids(found);
        var rows = await Task.Run(() =>
        {
            var list = new List<IconRow>();
            foreach (var (grid, px, w, h, scale) in grids)
                foreach (var hit in IconMatch.MatchGrid(px, w, h, grid, library))
                {
                    var prices = new Dictionary<string, MarketQuote>();
                    foreach (var key in hit.Icons)
                        if (index.TryGetValue(key, out var names))
                            foreach (var (name, q) in names) prices.TryAdd(name, q);
                    if (prices.Count == 0) continue;
                    var bounds = new Rectangle(
                        area.Left + (int)Math.Round(hit.X / scale), area.Top + (int)Math.Round(hit.Y / scale),
                        (int)Math.Round(hit.W / scale), (int)Math.Round(hit.H / scale));
                    list.Add(new IconRow(bounds, prices.Keys.ToArray(), prices.Values.ToArray(), hit.Score));
                }
            return list;
        });
        return new IconScanResult(grids.Count, rows, area);
    }

    // The same grid can be found at both slot sizes — keep the one whose measured pitch fits best,
    // preferring full 12-wide detections (a wrong size usually only catches part of the grid).
    private static List<(IconMatch.Grid Grid, byte[] Px, int W, int H, double Scale)> PickGrids(
        List<(IconMatch.Grid Grid, byte[] Px, int W, int H, double Scale)> found)
    {
        static double Misfit(IconMatch.Grid g) => Math.Abs(g.PitchX - IconMatch.Cell) + Math.Abs(g.PitchY - IconMatch.Cell);
        static (double, double, double, double) Box((IconMatch.Grid Grid, byte[] Px, int W, int H, double Scale) f) =>
            (f.Grid.X / f.Scale, f.Grid.Y / f.Scale,
             (f.Grid.X + f.Grid.Cols * f.Grid.PitchX) / f.Scale, (f.Grid.Y + f.Grid.Rows * f.Grid.PitchY) / f.Scale);

        var outp = new List<(IconMatch.Grid, byte[], int, int, double)>();
        foreach (var item in found.OrderBy(f => -f.Grid.Cols).ThenBy(f => Misfit(f.Grid)))
        {
            var (x0, y0, x1, y1) = Box(item);
            if (!outp.Select(Box).Any(b => x0 < b.Item3 && b.Item1 < x1 && y0 < b.Item4 && b.Item2 < y1))
                outp.Add(item);
        }
        return outp;
    }
}
