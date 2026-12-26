using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PoeAncientsPriceHelper.IconPrice;

// Click-through layered overlay that pins a price tag onto every recognised slot (F7 icon scan), plus
// a small status/summary card. Same layered-window approach as the rumour and price overlays: the scene
// is drawn in physical pixels and pushed with UpdateLayeredWindow.
internal sealed class IconPriceOverlayForm : Form
{
    private readonly Rectangle _screen;
    private readonly Bitmap? _div, _ex, _chaos;
    private IReadOnlyList<IconRow> _rows = [];
    private PriceCurrency _currency;
    private string _status = "";
    private string _detail = "";
    private Rectangle _area;
    private Bitmap? _buffer;

    public IconPriceOverlayForm(Rectangle screen, Bitmap? div, Bitmap? ex, Bitmap? chaos)
    {
        _screen = screen;
        _div = div; _ex = ex; _chaos = chaos;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = screen;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x08000000 /*NOACTIVATE*/ | 0x00000080 /*TOOLWINDOW*/;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void Present(IReadOnlyList<IconRow> rows, PriceCurrency currency, string status, string detail, Rectangle area)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Present(rows, currency, status, detail, area)); return; }
        _rows = rows; _currency = currency; _status = status; _detail = detail; _area = area;
        if (!Visible) Show();
        Render();
    }

    public void HideNow()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(HideNow); return; }
        _rows = [];
        Hide();
    }

    // Draws the scene onto any surface (used by tests / previews; Render() uses the same painters).
    internal void PaintPreview(Graphics g, IReadOnlyList<IconRow> rows, PriceCurrency currency, string status, string detail, Rectangle area)
    {
        _rows = rows; _currency = currency; _status = status; _detail = detail; _area = area;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        PaintTags(g);
        PaintCard(g);
    }

    private Bitmap? IconFor(string code) => code switch { "div" => _div, "ex" => _ex, _ => _chaos };

    private void Render()
    {
        int w = _screen.Width, h = _screen.Height;
        if (_buffer is null || _buffer.Width != w || _buffer.Height != h)
        {
            _buffer?.Dispose();
            _buffer = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        }
        using (var g = Graphics.FromImage(_buffer))
        {
            g.Clear(Color.FromArgb(0));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TranslateTransform(-_screen.Left, -_screen.Top);
            PaintTags(g);
            PaintCard(g);
        }
        Push();
    }

    private static string Compact(decimal v) =>
        v >= 10_000 ? (v / 1000m).ToString("0") + "k"
        : v >= 100 ? v.ToString("0")
        : v >= 10 ? v.ToString("0.#")
        : v >= 1 ? v.ToString("0.##")
        : v >= 0.01m ? v.ToString("0.##")
        : v > 0 ? "<.01" : "0";

    private void PaintTags(Graphics g)
    {
        if (_rows.Count == 0) return;
        // Highlight the most valuable slots so the best pick jumps out.
        var ranked = _rows.Where(r => r.Price(_currency) is not null).OrderByDescending(r => r.SortValue).ToList();
        var best = ranked.FirstOrDefault();
        var top3 = ranked.Take(3).ToHashSet();

        foreach (var row in _rows)
        {
            var b = row.Bounds;
            int cell = Math.Min(b.Width, b.Height);
            var price = row.Price(_currency);
            string text = price is { } p ? (p.Certain ? "" : "≥") + Compact(p.Value) : "?";
            var icon = price is { } pp ? IconFor(pp.Code) : null;

            // Shrink the font until the tag fits inside its slot, so neighbouring tags never collide.
            float fontPx = Math.Clamp(cell * 0.27f, 11f, 22f);
            Font font;
            SizeF textSize;
            float iconSize, padX, gap, tagW, tagH;
            while (true)
            {
                font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                textSize = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
                iconSize = icon is null ? 0 : fontPx * 1.05f;
                padX = fontPx * 0.3f; gap = icon is null ? 0 : fontPx * 0.15f;
                tagW = textSize.Width + iconSize + gap + padX * 2; tagH = fontPx * 1.35f;
                if (tagW <= b.Width - 2 || fontPx <= 9f) break;
                font.Dispose();
                fontPx -= 0.5f;
            }
            using var _font = font;
            float tx = b.Left + (b.Width - tagW) / 2f, ty = b.Bottom - tagH - 1;

            bool isBest = ReferenceEquals(row, best);
            bool isTop = top3.Contains(row);
            if (isTop)
            {
                using var frame = new Pen(isBest ? Color.FromArgb(235, 61, 220, 132) : Color.FromArgb(220, 232, 194, 106), isBest ? 3f : 2f);
                using var framePath = Rounded(new RectangleF(b.Left + 1, b.Top + 1, b.Width - 2, b.Height - 2), cell * 0.12f);
                g.DrawPath(frame, framePath);
            }

            using (var path = Rounded(new RectangleF(tx, ty, tagW, tagH), tagH / 2.2f))
            using (var fill = new SolidBrush(isBest ? Color.FromArgb(235, 18, 60, 36) : Color.FromArgb(225, 12, 14, 20)))
            using (var edge = new Pen(isBest ? Color.FromArgb(200, 61, 220, 132) : Color.FromArgb(90, 255, 255, 255), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
            }
            var color = price is null ? Color.FromArgb(160, 160, 170)
                      : isBest ? Color.FromArgb(61, 220, 132)
                      : isTop ? Color.FromArgb(232, 194, 106)
                      : price.Value.Certain ? Color.White : Color.FromArgb(200, 210, 230);
            using (var brush = new SolidBrush(color))
                g.DrawString(text, font, brush, tx + padX, ty + (tagH - textSize.Height) / 2f, StringFormat.GenericTypographic);
            if (icon is not null)
                g.DrawImage(icon, tx + padX + textSize.Width + gap, ty + (tagH - iconSize) / 2f, iconSize, iconSize);
        }
    }

    private void PaintCard(Graphics g)
    {
        if (string.IsNullOrEmpty(_status)) return;
        using var title = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        var s1 = g.MeasureString(_status, title);
        var s2 = string.IsNullOrEmpty(_detail) ? SizeF.Empty : g.MeasureString(_detail, body);
        float w = Math.Max(s1.Width, s2.Width) + 28, h = s1.Height + (s2.Height > 0 ? s2.Height + 2 : 0) + 18;
        var anchor = _area.IsEmpty ? _screen : _area;
        float x = anchor.Left + (anchor.Width - w) / 2f, y = anchor.Top + 14;
        using (var path = Rounded(new RectangleF(x, y, w, h), 10))
        using (var fill = new SolidBrush(Color.FromArgb(232, 16, 19, 28)))
        using (var edge = new Pen(Color.FromArgb(160, 124, 156, 255), 1.2f))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        using var accent = new SolidBrush(Color.FromArgb(238, 241, 247));
        using var dim = new SolidBrush(Color.FromArgb(160, 170, 190));
        g.DrawString(_status, title, accent, x + 14, y + 9);
        if (s2.Height > 0) g.DrawString(_detail, body, dim, x + 14, y + 9 + s1.Height + 2);
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private void Push()
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hBitmap = _buffer!.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(memDc, hBitmap);
            var size = new SIZE { cx = _buffer.Width, cy = _buffer.Height };
            var src = new POINT();
            var dst = new POINT { x = _screen.Left, y = _screen.Top };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memDc, old);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _buffer?.Dispose(); _div?.Dispose(); _ex?.Dispose(); _chaos?.Dispose(); }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
        ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
}

// Hosts the overlay on its own STA thread (Per-Monitor-V2, physical pixels), like the other overlays.
internal static class IconPriceOverlayManager
{
    private static IconPriceOverlayForm? _form;
    private static Rectangle _formScreen;
    private static readonly object Lock = new();

    public static bool IsShowingResult { get; private set; }

    public static void Present(Rectangle area, IReadOnlyList<IconRow> rows, PriceCurrency currency, string status, string detail,
        IconCache? icons, bool isResult)
    {
        var screen = Screen.FromRectangle(area.IsEmpty ? new Rectangle(0, 0, 1, 1) : area).Bounds;
        Ensure(screen, icons);
        IconPriceOverlayForm? f;
        lock (Lock) f = _form;
        IsShowingResult = isResult;
        try { f?.Present(rows, currency, status, detail, area); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    public static void HideNow()
    {
        IsShowingResult = false;
        IconPriceOverlayForm? f;
        lock (Lock) f = _form;
        try { f?.HideNow(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    public static void Close()
    {
        IconPriceOverlayForm? f;
        lock (Lock) { f = _form; _form = null; }
        try { f?.Invoke(() => { if (!f.IsDisposed) f.Close(); }); } catch { }
    }

    private static void Ensure(Rectangle screen, IconCache? icons)
    {
        lock (Lock)
        {
            if (_form is { IsDisposed: false } && _formScreen == screen) return;
            var old = _form;
            _form = null;
            try { old?.BeginInvoke(() => old.Close()); } catch { }

            // Clone the currency bitmaps: GDI+ images must not be shared across threads.
            Bitmap? Clone(Bitmap? b) { try { return b is null ? null : new Bitmap(b); } catch { return null; } }
            var div = Clone(icons?.Divine); var ex = Clone(icons?.Exalted); var chaos = Clone(icons?.Chaos);

            // The STA thread must not take Lock: we hold it while waiting for `ready`, so a lock there
            // stalled every first scan for the full 2 s timeout and the first card was dropped (_form was
            // still null when Present read it). The thread hands the form back; we publish it here.
            using var ready = new ManualResetEventSlim(false);
            IconPriceOverlayForm? created = null;
            var t = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(new IntPtr(-4));
                var form = new IconPriceOverlayForm(screen, div, ex, chaos);
                form.FormClosed += (_, _) => System.Windows.Forms.Application.ExitThread();
                var _ = form.Handle;   // create now so Present can marshal immediately
                created = form;
                ready.Set();
                System.Windows.Forms.Application.Run();
            }) { IsBackground = true, Name = "IconPriceOverlay-STA" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (ready.Wait(TimeSpan.FromSeconds(2))) { _form = created; _formScreen = screen; }
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
