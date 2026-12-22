using PoeAncientsPriceHelper.IconPrice;
using PoeAncientsPriceHelper.Market;
using static PoeAncientsPriceHelper.IconPrice.IconMatch;

namespace PoeAncientsPriceHelper.Tests;

// Offline icon-scan tests: icons and screens are synthesised, no game images. Mirrors the
// tests/test_icon_match.py suite of poe-price-check (Nokranger, MIT) that the matcher is ported from.
public class IconMatchTests
{
    internal static IconTemplate MakeIcon(string key, int w = 1, int h = 1, int seed = 0)
    {
        var rnd = new Random(seed);
        int pw = w * Cell, ph = h * Cell;
        var blocks = new Dictionary<(int, int), byte[]>();
        var px = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
            {
                if (x < 4 || x >= pw - 4 || y < 4 || y >= ph - 4) continue;
                if (!blocks.TryGetValue((x / 4, y / 4), out var b))
                    blocks[(x / 4, y / 4)] = b = [(byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256)];
                int i = (y * pw + x) * 4;
                px[i] = b[0]; px[i + 1] = b[1]; px[i + 2] = b[2]; px[i + 3] = 255;
            }
        return new IconTemplate(key, w, h, px);
    }

    // Fake screen: dark floor + brown slot lines + items on navy slot backgrounds.
    internal sealed class Screen(int w, int h)
    {
        public readonly int W = w, H = h;
        public readonly byte[] Px = Enumerable.Range(0, w * h).SelectMany(_ => new byte[] { 10, 12, 14, 255 }).ToArray();

        public void Rect(int x, int y, int w, int h, (byte B, byte G, byte R) c)
        {
            for (int j = y; j < y + h; j++)
                for (int i = x; i < x + w; i++)
                {
                    int d = (j * W + i) * 4;
                    Px[d] = c.B; Px[d + 1] = c.G; Px[d + 2] = c.R; Px[d + 3] = 255;
                }
        }

        public void Grid(int x, int y, int cols, int rows, params (IconTemplate Icon, int I, int J)[] items)
        {
            foreach (var (icon, i, j) in items) Rect(x + i * Cell, y + j * Cell, icon.W * Cell, icon.H * Cell, (52, 6, 6));
            for (int i = 0; i <= cols; i++) Rect(x + i * Cell, y, 1, rows * Cell + 1, (30, 52, 62));
            for (int j = 0; j <= rows; j++) Rect(x, y + j * Cell, cols * Cell + 1, 1, (30, 52, 62));
            foreach (var (icon, i, j) in items) Paste(icon, x + i * Cell, y + j * Cell);
        }

        public void Paste(IconTemplate icon, int x, int y)
        {
            int pw = icon.W * Cell;
            for (int j = 0; j < icon.H * Cell; j++)
                for (int i = 0; i < pw; i++)
                {
                    int s = (j * pw + i) * 4;
                    if (icon.Pixels[s + 3] == 0) continue;
                    int d = ((y + j) * W + x + i) * 4;
                    Px[d] = icon.Pixels[s]; Px[d + 1] = icon.Pixels[s + 1]; Px[d + 2] = icon.Pixels[s + 2];
                }
        }
    }

    // ---- grids --------------------------------------------------------------------------------------

    [Fact]
    public void FindsTwoGridsAtDifferentOffsets()
    {
        var s = new Screen(900, 520);
        s.Grid(21, 40, 12, 9);
        s.Grid(450, 75, 12, 5);
        var grids = FindGrids(s.Px, s.W, s.H);
        Assert.Equal(new HashSet<(int, int)> { (12, 9), (12, 5) }, grids.Select(g => (g.Cols, g.Rows)).ToHashSet());
        foreach (var g in grids)
        {
            var want = g.Rows == 9 ? (21, 40) : (450, 75);
            Assert.InRange(Math.Abs(g.X - want.Item1), 0, 1);
            Assert.InRange(Math.Abs(g.Y - want.Item2), 0, 1);
        }
    }

    [Fact]
    public void MeasuresRealPitchWhenScaleIsSlightlyOff()
    {
        var s = new Screen(520, 260);
        for (int i = 0; i < 13; i++) s.Rect((int)Math.Round(30 + i * 32.3), 40, 1, 162, (30, 52, 62));
        for (int j = 0; j < 6; j++) s.Rect(30, (int)Math.Round(40 + j * 32.3), 389, 1, (30, 52, 62));
        var grid = Assert.Single(FindGrids(s.Px, s.W, s.H));
        Assert.Equal((12, 5), (grid.Cols, grid.Rows));
        var (x, y) = grid.CellAt(11, 4);
        Assert.InRange(Math.Abs(x - (30 + 11 * 32.3)), 0, 1.5);
        Assert.InRange(Math.Abs(y - (40 + 4 * 32.3)), 0, 1.5);
    }

    [Fact]
    public void NoGridOnPlainOrNoisyScreen()
    {
        var plain = new Screen(400, 300);
        Assert.Empty(FindGrids(plain.Px, 400, 300));
        var noise = new byte[400 * 300 * 4];
        new Random(1).NextBytes(noise);
        Assert.Empty(FindGrids(noise, 400, 300));
    }

    // ---- matching -----------------------------------------------------------------------------------

    private static readonly List<IconTemplate> Icons =
        Enumerable.Range(0, 6).Select(n => MakeIcon($"small{n}", seed: n))
            .Concat(Enumerable.Range(0, 3).Select(n => MakeIcon($"armour{n}", 2, 3, seed: 50 + n)))
            .ToList();

    private static readonly IconLibrary Library = new(Icons);

    private static Dictionary<(int, int), string[]> Scan((IconTemplate, int, int)[] items, IconLibrary? library = null)
    {
        var s = new Screen(440, 260);
        s.Grid(20, 30, 12, 6, items);
        var hits = MatchGrid(s.Px, s.W, s.H, new Grid(20, 30, 12, 6), library ?? Library);
        return hits.ToDictionary(h => ((h.X - 20) / Cell, (h.Y - 30) / Cell), h => h.Icons);
    }

    [Fact]
    public void IdentifiesSingleAndMultiCellItems()
    {
        var found = Scan([(Icons[2], 0, 0), (Icons[7], 1, 0), (Icons[4], 5, 4)]);
        Assert.Equal(3, found.Count);
        Assert.Equal(["small2"], found[(0, 0)]);
        Assert.Equal(["armour1"], found[(1, 0)]);
        Assert.Equal(["small4"], found[(5, 4)]);
    }

    [Fact]
    public void UnknownItemIsNotGuessed() => Assert.Empty(Scan([(MakeIcon("stranger", seed: 999), 3, 3)]));

    [Fact]
    public void EmptyCellsGiveNothing() => Assert.Empty(Scan([]));

    [Fact]
    public void ThreeDigitStackNumberDoesNotHideItem()
    {
        var s = new Screen(440, 260);
        s.Grid(20, 30, 12, 6, (Icons[3], 0, 0));
        s.Rect(22, 32, 17, 9, (255, 255, 255));   // stands in for "460" in the top-left corner
        var hits = MatchGrid(s.Px, s.W, s.H, new Grid(20, 30, 12, 6), Library);
        Assert.Equal(["small3"], Assert.Single(hits).Icons);
    }

    [Fact]
    public void ReservedRitualItemWithGoldFrameAndBadge()
    {
        var s = new Screen(440, 260);
        s.Grid(20, 30, 12, 6, (Icons[5], 4, 2));
        int x = 20 + 4 * Cell, y = 30 + 2 * Cell;
        (byte, byte, byte) gold = (40, 130, 180);
        foreach (var (rx, ry, rw, rh) in new[] { (x + 1, y + 1, 30, 2), (x + 1, y + 29, 30, 2), (x + 1, y + 1, 2, 30),
                                                (x + 29, y + 1, 2, 30), (x + 20, y + 20, 11, 11) })
            s.Rect(rx, ry, rw, rh, gold);
        var hits = MatchGrid(s.Px, s.W, s.H, new Grid(20, 30, 12, 6), Library);
        Assert.Equal(["small5"], Assert.Single(hits).Icons);
    }

    [Fact]
    public void NearIdenticalIconsAreReportedTogether()
    {
        var twin = new IconTemplate("twin", 1, 1, Icons[0].Pixels);
        var found = Scan([(Icons[0], 0, 0)], new IconLibrary([.. Icons, twin]));
        Assert.Equal(new HashSet<string> { "small0", "twin" }, found[(0, 0)].ToHashSet());
    }

    [Fact]
    public void OffsetOfTwoPixelsIsTolerated()
    {
        var s = new Screen(440, 260);
        s.Grid(20, 30, 12, 6, (Icons[1], 2, 2));
        var hits = MatchGrid(s.Px, s.W, s.H, new Grid(22, 29, 12, 6), Library);
        Assert.Equal(["small1"], Assert.Single(hits).Icons);
    }

    [Fact]
    public void FullPipelineFindsGridThenItems()
    {
        var s = new Screen(600, 360);
        s.Grid(37, 52, 12, 8, (Icons[0], 0, 0), (Icons[6], 3, 1), (Icons[2], 11, 7));
        var grid = Assert.Single(FindGrids(s.Px, s.W, s.H));
        var hits = MatchGrid(s.Px, s.W, s.H, grid, Library).Select(h => h.Icons[0]).Order().ToArray();
        Assert.Equal(["armour0", "small0", "small2"], hits);
    }

    // ---- prices / helpers ---------------------------------------------------------------------------

    private static MarketQuote Q(decimal div, decimal ex, bool has = true) =>
        new("x", "x", "x", "c", "Currency", null, div, ex, div * 30, 0, null, [], has);

    private static IconRow Row(params MarketQuote[] e) =>
        new(new System.Drawing.Rectangle(0, 0, 1, 1), e.Select((_, i) => i.ToString()).ToArray(), e, 1.0);

    [Fact]
    public void SinglePrice() => Assert.Equal((2m, "div", true), Row(Q(2, 600)).Price(PriceCurrency.Divine));

    [Fact]
    public void SharedIconShowsLowestAndUnsure() =>
        Assert.Equal((150m, "ex", false), Row(Q(2, 600), Q(0.5m, 150)).Price(PriceCurrency.Exalted));

    [Fact]
    public void SharedIconWithSimilarPriceIsSure() =>
        Assert.Equal((1m, "div", true), Row(Q(1, 1), Q(1.1m, 1.1m)).Price(PriceCurrency.Divine));

    [Fact]
    public void NoMarketData()
    {
        Assert.Null(Row(Q(0, 0, has: false)).Price(PriceCurrency.Divine));
        Assert.Equal((1m, "div", false), Row(Q(0, 0, has: false), Q(1, 1)).Price(PriceCurrency.Divine));
    }

    [Fact]
    public void AutoCurrencyUsesExaltedBelowOneDivine()
    {
        Assert.Equal("ex", Row(Q(0.2m, 60)).Price(PriceCurrency.Auto)!.Value.Code);
        Assert.Equal("div", Row(Q(3, 900)).Price(PriceCurrency.Auto)!.Value.Code);
    }

    [Theory]
    [InlineData(47, 47, 1, 1)]
    [InlineData(94, 141, 2, 3)]
    [InlineData(47, 189, 1, 4)]
    [InlineData(188, 47, 4, 1)]
    [InlineData(108, 108, 1, 1)]
    [InlineData(80, 80, 1, 1)]
    [InlineData(212, 420, 2, 4)]
    [InlineData(316, 212, 3, 2)]
    public void CellShapeFromArtSize(int w, int h, int cw, int ch) => Assert.Equal((cw, ch), IconImaging.CellShape(w, h));

    [Theory]
    [InlineData("https://assets.poe.ninja/a.webp", true)]
    [InlineData("https://web.poecdn.com/a.png", true)]
    [InlineData("http://web.poecdn.com/a.png", false)]
    [InlineData("https://evil.com/a.png", false)]
    [InlineData("file:///c:/a.png", false)]
    [InlineData("https://web.poecdn.com.evil.com/a.png", false)]
    [InlineData("https://web.poecdn.com@evil.com/a.png", false)]
    public void OnlyTwoHttpsIconHostsAreAllowed(string url, bool ok) => Assert.Equal(ok, IconStore.Allowed(url));

    [Fact]
    public void IndexGroupsQuotesByIcon()
    {
        MarketQuote E(string name, string? icon, decimal v) => new(name, name, name, "c", "Currency", icon, v, v, v, 0, null, [], true);
        var snap = new MarketSnapshot("L", [E("Chaos Orb", "c", 1), E("Perfect Chaos Orb", "c", 9), E("No Picture", null, 1)], 300, 30, DateTime.Now);
        var index = IconScan.BuildIndex(snap);
        Assert.Equal(["c"], index.Keys.ToArray());
        Assert.Equal(new HashSet<string> { "Chaos Orb", "Perfect Chaos Orb" }, index["c"].Keys.ToHashSet());
    }
}
