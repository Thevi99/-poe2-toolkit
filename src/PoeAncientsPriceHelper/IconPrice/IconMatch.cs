namespace PoeAncientsPriceHelper.IconPrice;

// Recognise items by their ICON in a slot grid (Ritual reward window, inventory, stash) — for panels
// that show no item names for OCR to read.
//
// Ported from poe-price-check by Nokranger (MIT License, https://github.com/nokranger/poe-price-check,
// poe_price/icon_match.py). The algorithm and its tuned constants are theirs; this is a C# translation.
//
// Works on a screenshot already rescaled so that one in-game slot = Cell pixels:
//   1. FindGrids  locate slot grids from thin bright divider lines spaced Cell px apart
//   2. MatchGrid  every occupied slot (tinted background) is compared with every icon of that footprint
// Matching is two-stage: an 8x8-per-slot coarse pass shortlists candidates, a 16x16 pass decides.
// Score = normalised correlation over the colour channels (1.0 = identical), so it tolerates brightness
// differences but still separates same-shape omens of different colours.
internal static class IconMatch
{
    public const int Cell = 32;      // px per slot after rescaling
    public const int Coarse = 8;     // px per slot, coarse (shortlist) pass
    public const int Fine = 16;      // px per slot, fine (decision) pass

    // Slot size relative to game window height (1080p = 52.67 px). PoE's UI scales with height only.
    public const double CellPerHeight = 52.67 / 1080;
    // Controller UI draws the inventory slightly larger than the Ritual grid next to it — try both.
    public static readonly double[] CellScales = [1.0, 54.0 / 52.67];

    public const double MinScore = 0.84;    // real captures: right item 0.89-0.99, unpriced items <= 0.80
    public const double ClearScore = 0.80;  // accept down to this when clearly ahead of the runner-up
    public const double ClearGap = 0.10;
    public const double TieMargin = 0.04;   // runner-up within this = indistinguishable
    private const int Top = 8;
    private const double CoarseStart = 0.45;
    private const double CoarseMin = 0.6;
    private const int AlphaMin = 76;
    private static readonly (int B, int G, int R) Navy = (50, 5, 5);   // occupied-slot background (BGR)

    private const int LineContrast = 20;
    private const int MaxCols = 12;          // PoE item grids are always 12 slots wide
    private const int MinGridCells = 12;
    private const int Sample = 2;            // sample every Nth lane when looking for lines
    private const int Seg = Cell / Sample;   // sampled lanes per slot

    // ---- types ----------------------------------------------------------------------------------

    internal readonly record struct Grid(double X, double Y, int Cols, int Rows, double PitchX = Cell, double PitchY = Cell)
    {
        public (int X, int Y) CellAt(int i, int j) => ((int)Math.Round(X + i * PitchX), (int)Math.Round(Y + j * PitchY));
    }

    internal sealed record IconHit(int X, int Y, int W, int H, string[] Icons, double Score);

    internal sealed class Template
    {
        public required double[] Unit;
        public required bool[] Mask;
        public required int[] Idx;
        public required double N;
    }

    internal sealed class IconTemplate
    {
        public string Key { get; }
        public int W { get; }
        public int H { get; }
        public byte[] Pixels { get; }      // BGRA premultiplied, (W*Cell) x (H*Cell)
        public Template? CoarseT { get; }

        public IconTemplate(string key, int w, int h, byte[] pixels, byte[]? coarse = null)
        {
            if (pixels.Length != w * h * Cell * Cell * 4) throw new ArgumentException($"icon size mismatch: {key}");
            Key = key; W = w; H = h; Pixels = pixels;
            var small = coarse ?? Shrink(pixels, w * Cell, h * Cell, Cell / Coarse);
            CoarseT = MakeTemplate(small, w, h, Coarse, Navy);
        }
    }

    internal sealed class IconLibrary
    {
        public List<((int W, int H) Shape, List<IconTemplate> Icons)> ByShape { get; } = new();
        public int Count { get; private set; }

        public IconLibrary(IEnumerable<IconTemplate> icons)
        {
            foreach (var icon in icons)
            {
                var slot = ByShape.FindIndex(s => s.Shape == (icon.W, icon.H));
                if (slot < 0) { ByShape.Add(((icon.W, icon.H), new List<IconTemplate>())); slot = ByShape.Count - 1; }
                ByShape[slot].Icons.Add(icon);
                Count++;
            }
        }
    }

    // ---- pixel helpers ----------------------------------------------------------------------------

    // Box-average a 4-channel image down by `step` (integer average, like the original).
    public static byte[] Shrink(byte[] px, int w, int h, int step)
    {
        int ow = w / step, oh = h / step, n = step * step, stride = w * 4;
        var outp = new byte[ow * oh * 4];
        int o = 0;
        for (int y = 0; y < h; y += step)
            for (int x = 0; x < w; x += step)
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int k = 0; k < step; k++)
                    {
                        int row = (y + k) * stride + x * 4 + c;
                        for (int m = 0; m < step; m++) sum += px[row + m * 4];
                    }
                    outp[o++] = (byte)(sum / n);
                }
        return outp;
    }

    // Template over (icon composited on bg), zero-mean and unit length; 0 outside the mask. `digits` is
    // the width (in /32 of a slot) left for the stack-count digits. Null when too transparent/flat.
    internal static Template? MakeTemplate(byte[] pixels, int w, int h, int cell, (int B, int G, int R) bg, int digits = 9)
    {
        int size = w * cell, height = h * cell;
        bool stackable = w == 1 && h == 1;
        int tlW = cell * digits / 32, tlH = cell * 11 / 32;
        int brX = cell - cell * 17 / 32, brY = cell - cell * 14 / 32;   // level / "reserved" badge
        int len = size * height * 4;
        var values = new double[len];
        var mask = new bool[len];
        double n = 0, sum = 0;
        int i = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < size; x++, i += 4)
            {
                int a = pixels[i + 3];
                if (a <= AlphaMin || (stackable && ((x < tlW && y < tlH) || (x >= brX && y >= brY)))) continue;
                double k = 1.0 - a / 255.0;
                values[i] = pixels[i] + bg.B * k;
                values[i + 1] = pixels[i + 1] + bg.G * k;
                values[i + 2] = pixels[i + 2] + bg.R * k;
                mask[i] = mask[i + 1] = mask[i + 2] = true;
                sum += values[i] + values[i + 1] + values[i + 2];
                n += 3;
            }
        if (n < 3 * cell * cell * 0.08) return null;
        double mean = sum / n, norm = 0;
        for (int j = 0; j < len; j++)
            if (mask[j]) { values[j] -= mean; norm += values[j] * values[j]; }
        norm = Math.Sqrt(norm);
        if (norm < 1e-6) return null;
        var idx = new List<int>((int)n);
        for (int j = 0; j < len; j++)
            if (mask[j]) { values[j] /= norm; idx.Add(j); }
        return new Template { Unit = values, Mask = mask, Idx = idx.ToArray(), N = n };
    }

    private static double Score(double[] patch, double[] squares, Template t)
    {
        double total = 0, sq = 0, dot = 0;
        foreach (var j in t.Idx) { total += patch[j]; sq += squares[j]; dot += patch[j] * t.Unit[j]; }
        double var = sq - total * total / t.N;
        return var > 1.0 ? dot / Math.Sqrt(var) : 0.0;
    }

    // ---- grid detection ---------------------------------------------------------------------------

    // Prefix counts of "thin bright line here (±1 px)" per position, over sampled lanes.
    // pref[pos][k] = number of lanes < k with a line at pos.
    private sealed class LineBits
    {
        public readonly int Length, Lanes;
        private readonly bool[] _bits;     // [pos * Lanes + lane]
        private readonly int[] _pref;      // [pos * (Lanes+1) + k]

        public LineBits(Func<int, int, byte> sample, int lanes, int length)
        {
            Length = length; Lanes = lanes;
            var flags = new bool[lanes * length];
            for (int r = 0; r < lanes; r++)
                for (int p = 2; p <= length - 3; p++)
                {
                    int a = sample(r, p);
                    flags[r * length + p] = a + a - sample(r, p - 2) - sample(r, p + 2) > LineContrast;
                }
            _bits = new bool[length * lanes];
            _pref = new int[length * (lanes + 1)];
            for (int p = 0; p < length; p++)
            {
                int acc = 0;
                for (int r = 0; r < lanes; r++)
                {
                    bool b = flags[r * length + p]
                             || (p > 0 && flags[r * length + p - 1])
                             || (p + 1 < length && flags[r * length + p + 1]);
                    _bits[p * lanes + r] = b;
                    _pref[p * (lanes + 1) + r] = acc;
                    if (b) acc++;
                }
                _pref[p * (lanes + 1) + lanes] = acc;
            }
        }

        public bool Bit(int pos, int lane) => _bits[pos * Lanes + lane];

        // Lanes with a line at `pos`, in the slot-long window starting at pixel `start`.
        public int Count(int pos, int start)
        {
            int k0 = Math.Clamp(start / Sample, 0, Lanes), k1 = Math.Clamp(start / Sample + Seg, 0, Lanes);
            return _pref[pos * (Lanes + 1) + k1] - _pref[pos * (Lanes + 1) + k0];
        }
    }

    private static List<int> Phases(LineBits bits, int limit = 6)
    {
        var votes = new int[Cell];
        for (int x = 0; x < bits.Length - Cell; x++)
        {
            int c = 0;
            for (int r = 0; r < bits.Lanes; r++) if (bits.Bit(x, r) && bits.Bit(x + Cell, r)) c++;
            votes[x % Cell] += c;
        }
        var outp = new List<int>();
        foreach (var p in Enumerable.Range(0, Cell).OrderByDescending(p => votes[p]))
        {
            if (outp.All(q => Math.Min(Math.Abs(p - q), Cell - Math.Abs(p - q)) > 2)) outp.Add(p);
            if (outp.Count == limit) break;
        }
        return outp;
    }

    private static Grid? Trim(HashSet<(int I, int J)> part, int px, int py)
    {
        int i0 = part.Min(c => c.I), i1 = part.Max(c => c.I), j0 = part.Min(c => c.J), j1 = part.Max(c => c.J);
        while (i0 <= i1 && j0 <= j1)
        {
            int cols = i1 - i0 + 1, rows = j1 - j0 + 1;
            int Col(int i) { int s = 0; for (int j = j0; j <= j1; j++) if (part.Contains((i, j))) s++; return s; }
            int Row(int j) { int s = 0; for (int i = i0; i <= i1; i++) if (part.Contains((i, j))) s++; return s; }
            if (Col(i0) * 2 < rows) i0++;
            else if (Col(i1) * 2 < rows) i1--;
            else if (Row(j0) * 2 < cols) j0++;
            else if (Row(j1) * 2 < cols) j1--;
            else if (cols * rows < MinGridCells || Math.Min(cols, rows) < 2) return null;
            else return new Grid(px + i0 * Cell, py + j0 * Cell, cols, rows);
        }
        return null;
    }

    private static HashSet<(int, int)> TakeConnected(HashSet<(int I, int J)> cells)
    {
        var first = cells.First();
        cells.Remove(first);
        var stack = new Stack<(int I, int J)>();
        stack.Push(first);
        var part = new HashSet<(int, int)> { first };
        while (stack.Count > 0)
        {
            var (i, j) = stack.Pop();
            foreach (var nb in new[] { (i + 1, j), (i - 1, j), (i, j + 1), (i, j - 1) })
                if (cells.Remove(nb)) { part.Add(nb); stack.Push(nb); }
        }
        return part;
    }

    // Extend a grid row/column at a time while at least half the new slots still look like slots
    // (occupied slots wash out their divider lines, so the core found from empty slots is often partial).
    private static Grid Grow(Grid grid, byte[] pixels, int width, int height, Func<int, int, int> edges)
    {
        double LooksLikeCells(IEnumerable<(int X, int Y)> cellsEnum)
        {
            var cells = cellsEnum.ToList();
            if (cells.Any(c => c.X < 0 || c.Y < 0 || c.X + Cell >= width || c.Y + Cell >= height)) return 0.0;
            return cells.Count(c => edges(c.X, c.Y) >= 2 || Background(pixels, width, c.X, c.Y) is not null) / (double)cells.Count;
        }

        int x0 = (int)grid.X, y0 = (int)grid.Y, cols = grid.Cols, rows = grid.Rows;
        while (true)
        {
            var ys = Enumerable.Range(0, rows).Select(j => y0 + j * Cell).ToList();
            var xs = Enumerable.Range(0, cols).Select(i => x0 + i * Cell).ToList();
            var sides = new List<(double Score, string Side)>
            {
                (LooksLikeCells(xs.Select(x => (x, y0 - Cell))), "up"),
                (LooksLikeCells(xs.Select(x => (x, y0 + rows * Cell))), "down"),
            };
            if (cols < MaxCols)
            {
                sides.Add((LooksLikeCells(ys.Select(y => (x0 - Cell, y))), "left"));
                sides.Add((LooksLikeCells(ys.Select(y => (x0 + cols * Cell, y))), "right"));
            }
            // Python max() over (score, name) tuples: ties broken by the larger name.
            var (best, side) = sides.OrderByDescending(s => s.Score).ThenByDescending(s => s.Side, StringComparer.Ordinal).First();
            if (best < 0.5 || rows > MaxCols * 2) return new Grid(x0, y0, cols, rows);
            switch (side)
            {
                case "up": y0 -= Cell; rows++; break;
                case "down": rows++; break;
                case "left": x0 -= Cell; cols++; break;
                default: cols++; break;
            }
        }
    }

    // All slot grids in the image (largest first, non-overlapping).
    public static List<Grid> FindGrids(byte[] pixels, int width, int height)
    {
        byte G(int x, int y) => pixels[(y * width + x) * 4 + 1];
        int vLanes = (height + Sample - 1) / Sample, hLanes = (width + Sample - 1) / Sample;
        var vert = new LineBits((lane, x) => G(x, lane * Sample), vLanes, width);
        var horz = new LineBits((lane, y) => G(lane * Sample, y), hLanes, height);
        double need = Seg * 0.6;

        bool EdgeV(int x, int y) => vert.Count(x, y) >= need;
        bool EdgeH(int y, int x) => horz.Count(y, x) >= need;
        int Edges(int x, int y) =>
            (EdgeV(x, y) ? 1 : 0) + (EdgeV(x + Cell, y) ? 1 : 0) + (EdgeH(y, x) ? 1 : 0) + (EdgeH(y + Cell, x) ? 1 : 0);

        var found = new List<(int Size, Grid Grid)>();
        foreach (var px in Phases(vert))
            foreach (var py in Phases(horz))
            {
                var cells = new HashSet<(int I, int J)>();
                int i = 0;
                for (int x = px; x < width - Cell; x += Cell, i++)
                {
                    int j = 0;
                    for (int y = py; y < height - Cell; y += Cell, j++)
                        // The middle of a slot must be line-free, otherwise it's busy texture, not a grid.
                        if (Edges(x, y) == 4 && !EdgeV(x + Cell / 2, y) && !EdgeH(y + Cell / 2, x))
                            cells.Add((i, j));
                }
                while (cells.Count > 0)
                {
                    var part = TakeConnected(cells);
                    if (Trim(part, px, py) is { } grid)
                        found.Add((part.Count, Grow(grid, pixels, width, height, Edges)));
                }
            }

        var grids = new List<Grid>();
        foreach (var (_, g) in found.OrderByDescending(f => f.Size))
            if (!grids.Any(o => g.X < o.X + o.Cols * Cell && o.X < g.X + g.Cols * Cell
                                && g.Y < o.Y + o.Rows * Cell && o.Y < g.Y + g.Rows * Cell))
                grids.Add(g);
        return grids.Select(g => Refine(g, pixels, width, height)).ToList();
    }

    // Measure each divider line to sub-pixel precision and fit a straight line through them → true
    // origin + true pitch. Matching is very sensitive to 2-3 px drift, so this matters a lot.
    private static Grid Refine(Grid grid, byte[] pixels, int width, int height)
    {
        byte G(int x, int y) => pixels[(y * width + x) * 4 + 1];

        (double Start, double Pitch) Fit(double start, int count, int length, Func<int, int[]> sample)
        {
            var lines = new List<(int K, double[] Power)>();
            for (int k = 0; k <= count; k++)
            {
                int at = (int)Math.Round(start) + k * Cell;
                if (at - 6 < 0 || at + 6 >= length) continue;
                var lanes = Enumerable.Range(-6, 13).Select(d => sample(at + d)).ToArray();
                var power = new double[9];
                for (int d = 2; d <= 10; d++)
                {
                    double s = 0;
                    var b = lanes[d - 2]; var a = lanes[d]; var c = lanes[d + 2];
                    for (int m = 0; m < a.Length; m++) s += Math.Max(0, Math.Min(40, a[m] + a[m] - b[m] - c[m]));
                    power[d - 2] = s;
                }
                lines.Add((k, power));
            }
            if (lines.Count < 3) return (start, Cell);
            var shared = Enumerable.Range(0, 9).Select(d => lines.Sum(l => l.Power[d])).ToArray();
            int common = ArgMax(shared, 0, 9);
            var points = new List<(int K, double P, double W)>();
            foreach (var (k, power) in lines)
            {
                int peak = ArgMax(power, Math.Max(0, common - 2), Math.Min(9, common + 3));
                int n0 = Math.Max(0, peak - 1), n1 = Math.Min(9, peak + 2);
                double total = 0, moment = 0;
                for (int d = n0; d < n1; d++) { total += power[d]; moment += d * power[d]; }
                if (total > 0) points.Add((k, Math.Round(start) + k * Cell - 4 + moment / total, total));
            }
            if (points.Count < 3) return (start, Cell);
            double weight = points.Sum(p => p.W);
            double mk = points.Sum(p => p.K * p.W) / weight, mp = points.Sum(p => p.P * p.W) / weight;
            double var = points.Sum(p => p.W * (p.K - mk) * (p.K - mk));
            double pitch = points.Sum(p => p.W * (p.K - mk) * (p.P - mp)) / var;
            if (Math.Abs(pitch - Cell) > 0.7) return (start, Cell);
            return (mp - mk * pitch, pitch);
        }

        int top = (int)grid.Y, bottom = Math.Min(height, (int)grid.Y + grid.Rows * Cell);
        int left = (int)grid.X, right = Math.Min(width, (int)grid.X + grid.Cols * Cell);
        int[] Column(int at) { var l = new List<int>(); for (int y = top; y < bottom; y += Sample) l.Add(G(at, y)); return l.ToArray(); }
        int[] Row(int at) { var l = new List<int>(); for (int x = left; x < right; x += Sample) l.Add(G(x, at)); return l.ToArray(); }
        var (x, px) = Fit(grid.X, grid.Cols, width, Column);
        var (y, py) = Fit(grid.Y, grid.Rows, height, Row);
        return new Grid(x, y, grid.Cols, grid.Rows, px, py);
    }

    private static int ArgMax(double[] a, int from, int to)
    {
        int best = from;
        for (int i = from + 1; i < to; i++) if (a[i] > a[best]) best = i;
        return best;
    }

    // ---- matching ---------------------------------------------------------------------------------

    // Background colour of a slot if it holds an item (navy/green/red tint); null = empty slot. Read
    // from the inner border the icon rarely covers. Real backgrounds have ONE dominant channel, so the
    // gold frame of a reserved Ritual item (red+green) isn't mistaken for one.
    internal static (int B, int G, int R)? Background(byte[] pixels, int width, int x, int y)
    {
        var ring = new List<(int, int, int)>();
        foreach (var inset in new[] { 3, 5 })
            for (int k = inset; k < Cell - 2; k += 3)
                foreach (var (px, py) in new[] { (k, inset), (k, Cell - 1 - inset), (inset, k), (Cell - 1 - inset, k) })
                {
                    int i = ((y + py) * width + x + px) * 4;
                    ring.Add((pixels[i], pixels[i + 1], pixels[i + 2]));
                }

        static bool IsTint((int, int, int) c)
        {
            Span<int> v = [c.Item1, c.Item2, c.Item3];
            v.Sort();
            return v[2] - v[1] >= 14 && v[1] - v[0] <= 12 && v[2] < 110;
        }

        var tinted = ring.Where(IsTint).ToList();
        if (tinted.Count < ring.Count * 0.15) return null;
        int mid = tinted.Count / 2;
        return (tinted.Select(c => c.Item1).Order().ElementAt(mid),
                tinted.Select(c => c.Item2).Order().ElementAt(mid),
                tinted.Select(c => c.Item3).Order().ElementAt(mid));
    }

    private static byte[] Patch(byte[] pixels, int width, int x, int y, int w, int h)
    {
        var outp = new byte[w * h * 4];
        for (int j = 0; j < h; j++)
            Buffer.BlockCopy(pixels, ((y + j) * width + x) * 4, outp, j * w * 4, w * 4);
        return outp;
    }

    // Is the patch CLEARLY closer to template a than b, judged only where the two differ? Many runes and
    // essences differ in a small central glyph, so whole-icon scores are nearly equal.
    private static bool Closer(double[] patch, Template a, Template b)
    {
        var both = new List<int>();
        for (int i = 0; i < a.Mask.Length; i++) if (a.Mask[i] && b.Mask[i]) both.Add(i);
        if (both.Count < 60) return false;
        int n = both.Count;
        var x = both.Select(i => patch[i]).ToArray();

        double[] Residual(double[] unit)
        {
            var t = both.Select(i => unit[i]).ToArray();
            double mt = t.Sum() / n, mx = x.Sum() / n;
            double var = t.Sum(v => v * v) - n * mt * mt;
            double dotTx = 0; for (int i = 0; i < n; i++) dotTx += t[i] * x[i];
            double gain = var > 1e-9 ? (dotTx - n * mt * mx) / var : 0.0;
            var r = new double[n];
            for (int i = 0; i < n; i++) { var e = x[i] - mx - gain * (t[i] - mt); r[i] = e * e; }
            return r;
        }

        var diff = both.Select(i => Math.Abs(a.Unit[i] - b.Unit[i])).ToArray();
        var sorted = diff.Order().ToArray();
        double cut = sorted[sorted.Length - Math.Max(30, n / 12)];
        var ra = Residual(a.Unit);
        var rb = Residual(b.Unit);
        double sa = 0, sb = 0;
        for (int k = 0; k < n; k++) if (diff[k] >= cut) { sa += ra[k]; sb += rb[k]; }
        return sa < 0.6 * sb;
    }

    private static (double[] Values, double[] Squares) Prepare(byte[] raw, int w, int h, int step)
    {
        var small = Shrink(raw, w, h, step);
        var v = new double[small.Length];
        var s = new double[small.Length];
        for (int i = 0; i < small.Length; i++) { v[i] = small[i]; s[i] = v[i] * v[i]; }
        return (v, s);
    }

    // (score, candidate keys) at this slot; several keys = indistinguishable. Null = nothing fits.
    // Tries ±2 px shifts because grid edges don't land on whole pixels after rescaling.
    private static (double Score, string[] Keys)? MatchAt(byte[] pixels, int width, int height, int x, int y,
        (int W, int H) shape, List<IconTemplate> icons, (int B, int G, int R) bg)
    {
        int w = shape.W * Cell, h = shape.H * Cell;
        byte[]? PatchAt(int dx, int dy) =>
            x + dx < 0 || y + dy < 0 || x + dx + w > width || y + dy + h > height ? null : Patch(pixels, width, x + dx, y + dy, w, h);

        // Coarse pass: score the whole set at the centre, then only promising ones at the shifts.
        var best = new Dictionary<int, (double S, int Dx, int Dy)>();
        var pool = Enumerable.Range(0, icons.Count).Where(i => icons[i].CoarseT is not null).ToList();
        foreach (var (dx, dy) in new[] { (0, 0), (-2, 0), (2, 0), (0, -2), (0, 2) })
        {
            var raw = PatchAt(dx, dy);
            if (raw is null) continue;
            var (patch, squares) = Prepare(raw, w, h, Cell / Coarse);
            foreach (var i in pool)
            {
                var s = Score(patch, squares, icons[i].CoarseT!);
                if (s > (best.TryGetValue(i, out var cur) ? cur.S : -1.0)) best[i] = (s, dx, dy);
            }
            if ((dx, dy) == (0, 0))
            {
                pool = best.Keys.Where(i => best[i].S >= CoarseStart).OrderByDescending(i => best[i].S).Take(Top * 3).ToList();
                if (pool.Count == 0) return null;
            }
        }

        var cache = new Dictionary<(int, int), (double[] V, double[] S)>();
        var outp = new List<(double Score, string Key, Template T, (int, int) At)>();
        foreach (var i in best.Keys.OrderByDescending(k => best[k].S).Take(Top))
        {
            var (s0, cx, cy) = best[i];
            if (s0 < CoarseMin) break;
            var small = Shrink(icons[i].Pixels, w, h, Cell / Fine);
            double top = 0.0; (int, int) at = (cx, cy); Template? template = null;
            // 1x1 stackables try two digit widths: one-digit counts vs 2-3 digit counts (e.g. 460).
            foreach (var digits in shape == (1, 1) ? new[] { 9, 18 } : new[] { 9 })
            {
                var tried = MakeTemplate(small, shape.W, shape.H, Fine, bg, digits);
                if (tried is null) continue;
                for (int dx = cx - 1; dx <= cx + 1; dx++)
                    for (int dy = cy - 1; dy <= cy + 1; dy++)
                    {
                        if (!cache.TryGetValue((dx, dy), out var c))
                        {
                            var raw = PatchAt(dx, dy);
                            if (raw is null) continue;
                            cache[(dx, dy)] = c = Prepare(raw, w, h, Cell / Fine);
                        }
                        var s = Score(c.V, c.S, tried);
                        if (s > top) { top = s; at = (dx, dy); template = tried; }
                    }
            }
            if (template is not null) outp.Add((top, icons[i].Key, template, at));
        }
        outp = outp.OrderByDescending(o => o.Score).ToList();
        if (outp.Count == 0) return null;
        double second = outp.Count > 1 ? outp[1].Score : 0.0;
        if (outp[0].Score < MinScore && (outp[0].Score < ClearScore || outp[0].Score - second < ClearGap)) return null;
        var first = outp[0];
        var ties = outp.Skip(1)
            .Where(o => o.Score >= first.Score - TieMargin && !Closer(cache[first.At].V, first.T, o.T))
            .Select(o => o.Key);
        return (first.Score, new[] { first.Key }.Concat(ties).ToArray());
    }

    // Recognise every item in the grid. Slots without a confident match are left out (never guessed).
    public static List<IconHit> MatchGrid(byte[] pixels, int width, int height, Grid grid, IconLibrary library)
    {
        var todo = new Dictionary<(int I, int J), (int B, int G, int R)>();
        var order = new List<(int I, int J)>();
        for (int j = 0; j < grid.Rows; j++)
            for (int i = 0; i < grid.Cols; i++)
            {
                var (x, y) = grid.CellAt(i, j);
                if (x < 0 || y < 0 || x + Cell > width || y + Cell > height) continue;
                if (Background(pixels, width, x, y) is { } bg) { todo[(i, j)] = bg; order.Add((i, j)); }
            }

        var hits = new List<IconHit>();
        var taken = new HashSet<(int, int)>();
        foreach (var (i, j) in order)
        {
            if (!todo.ContainsKey((i, j))) continue;   // covered by an earlier multi-slot item
            var (x, y) = grid.CellAt(i, j);
            (double Score, (int W, int H) Shape, string[] Keys)? best = null;
            foreach (var (shape, icons) in library.ByShape)
            {
                var covered = new List<(int, int)>();
                for (int a = 0; a < shape.W; a++) for (int b = 0; b < shape.H; b++) covered.Add((i + a, j + b));
                // A big item can hide the background of some of its slots — more than half visible is enough.
                if (i + shape.W > grid.Cols || j + shape.H > grid.Rows || covered.Any(taken.Contains)
                    || covered.Count(todo.ContainsKey) * 2 < covered.Count) continue;
                var match = MatchAt(pixels, width, height, x, y, shape, icons, todo[(i, j)]);
                if (match is { } m && (best is null || m.Score > best.Value.Score)) best = (m.Score, shape, m.Keys);
            }
            if (best is not { } hit) continue;
            for (int a = 0; a < hit.Shape.W; a++)
                for (int b = 0; b < hit.Shape.H; b++) { todo.Remove((i + a, j + b)); taken.Add((i + a, j + b)); }
            hits.Add(new IconHit(x, y, hit.Shape.W * Cell, hit.Shape.H * Cell, hit.Keys, hit.Score));
        }
        return hits;
    }
}
