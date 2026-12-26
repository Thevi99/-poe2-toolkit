using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PoeAncientsPriceHelper.Crafting;

// One row of the card: a coloured marker, the text, and an optional right-aligned note.
internal sealed record CardLine(string Text, Color Color, string Marker = "", string Note = "", bool Header = false);

// Everything the overlay draws, prepared on the UI thread (strings already localised).
internal sealed record CraftCard(
    string Title, string Subtitle, string Grade, Color GradeColor, string ScoreText,
    IReadOnlyList<CardLine> Lines, string NextStep, string Footer);

// Click-through layered card shown next to the cursor after the craft-check hotkey. Sized to its
// content (not the whole screen) so it is cheap to push, and drawn in physical pixels.
internal sealed class CraftOverlayForm : Form
{
    private Bitmap? _buffer;
    private Point _origin;

    public CraftOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = new Rectangle(0, 0, 10, 10);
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

    public void Present(CraftCard card, Point cursor, Rectangle screen, bool topCenter = false)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Present(card, cursor, screen)); return; }
        float scale = Math.Clamp(screen.Height / 1080f, 0.85f, 2.2f);
        var size = Measure(card, scale);
        int w = (int)Math.Ceiling(size.Width), h = (int)Math.Ceiling(size.Height);
        // Prefer the right of the cursor (where the item tooltip isn't); flip left when it would clip.
        int x = cursor.X + (int)(24 * scale);
        if (x + w > screen.Right) x = cursor.X - w - (int)(24 * scale);
        int y = Math.Clamp(cursor.Y - h / 3, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - h - 8));
        // Zone reminders sit near the top middle of the game, clear of the HUD and the cursor.
        if (topCenter) { x = screen.Left + (screen.Width - w) / 2; y = screen.Top + (int)(screen.Height * 0.09); }
        _origin = new Point(Math.Max(screen.Left, x), y);
        _buffer?.Dispose();
        _buffer = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_buffer))
        {
            g.Clear(Color.FromArgb(0));
            PaintCard(g, card, scale, w, h);
        }
        if (!Visible) Show();
        Push();
    }

    public void HideNow()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(HideNow); return; }
        Hide();
    }

    private const string FontName = "Leelawadee UI";   // covers Thai and Latin

    private static SizeF Measure(CraftCard card, float s)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var title = new Font(FontName, 17 * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font(FontName, 13.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font(FontName, 12 * s, FontStyle.Regular, GraphicsUnit.Pixel);
        float maxW = 520 * s;
        float w = Math.Max(g.MeasureString(card.Title, title).Width + 70 * s, g.MeasureString(card.Subtitle, small).Width + 70 * s);
        float h = 16 * s + LineH(title) + LineH(small) + 10 * s;
        foreach (var l in card.Lines)
        {
            var f = l.Header ? small : body;
            var tw = g.MeasureString(l.Text, f).Width + (l.Note.Length > 0 ? g.MeasureString(l.Note, small).Width + 16 * s : 0) + 34 * s;
            w = Math.Max(w, tw);
            h += LineH(f) + (l.Header ? 6 * s : 1 * s);
        }
        if (card.NextStep.Length > 0)
        {
            var next = g.MeasureString(card.NextStep, body, (int)(maxW - 40 * s));
            h += 12 * s + next.Height + 14 * s;
        }
        else h += 10 * s;
        if (card.Footer.Length > 0) h += LineH(small) + 4 * s;
        return new SizeF(Math.Min(Math.Max(w, 300 * s), maxW) + 4, h + 4);
    }

    private static float LineH(Font f) => f.GetHeight() + 2;

    private static void PaintCard(Graphics g, CraftCard card, float s, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var title = new Font(FontName, 17 * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font(FontName, 13.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bodyBold = new Font(FontName, 13.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font(FontName, 12 * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var gradeFont = new Font("Segoe UI", 24 * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.FromArgb(238, 241, 247));
        using var dimBrush = new SolidBrush(Color.FromArgb(150, 160, 180));

        var rect = new RectangleF(1, 1, w - 3, h - 3);
        using (var path = Rounded(rect, 12 * s))
        using (var fill = new SolidBrush(Color.FromArgb(240, 14, 17, 25)))
        using (var edge = new Pen(Color.FromArgb(200, card.GradeColor), 1.5f * s))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }

        float pad = 14 * s, x = pad, y = 10 * s;
        // Grade badge, top-right.
        float bw = 50 * s;
        var badge = new RectangleF(w - bw - pad + 4 * s, y + 2 * s, bw, bw * 0.86f);
        using (var bpath = Rounded(badge, 9 * s))
        using (var bfill = new SolidBrush(Color.FromArgb(60, card.GradeColor)))
        using (var bedge = new Pen(card.GradeColor, 1.2f * s))
        using (var gb = new SolidBrush(card.GradeColor))
        {
            g.FillPath(bfill, bpath);
            g.DrawPath(bedge, bpath);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(card.Grade, gradeFont, gb, new RectangleF(badge.X, badge.Y - 2 * s, badge.Width, badge.Height * 0.78f), sf);
            g.DrawString(card.ScoreText, small, gb, new RectangleF(badge.X, badge.Bottom - 17 * s, badge.Width, 16 * s), sf);
        }

        g.DrawString(card.Title, title, textBrush, x, y);
        y += LineH(title);
        g.DrawString(card.Subtitle, small, dimBrush, x, y);
        y += LineH(small) + 10 * s;

        foreach (var l in card.Lines)
        {
            if (l.Header)
            {
                y += 4 * s;
                g.DrawString(l.Text, small, dimBrush, x, y);
                y += LineH(small) + 2 * s;
                continue;
            }
            using var brush = new SolidBrush(l.Color);
            if (l.Marker.Length > 0) g.DrawString(l.Marker, bodyBold, brush, x, y);
            g.DrawString(l.Text, body, l.Marker.Length > 0 ? brush : textBrush, x + 20 * s, y);
            if (l.Note.Length > 0)
            {
                var nw = g.MeasureString(l.Note, small).Width;
                g.DrawString(l.Note, small, dimBrush, w - pad - nw, y + 1.5f * s);
            }
            y += LineH(body) + 1 * s;
        }

        // Next step box (left out when the card has none).
        y += 8 * s;
        if (card.NextStep.Length > 0)
        {
            var nextSize = g.MeasureString(card.NextStep, bodyBold, (int)(w - 2 * pad - 20 * s));
            var box = new RectangleF(x - 4 * s, y, w - 2 * pad + 8 * s, nextSize.Height + 10 * s);
            using (var npath = Rounded(box, 8 * s))
            using (var nfill = new SolidBrush(Color.FromArgb(38, 124, 156, 255)))
            using (var nb = new SolidBrush(Color.FromArgb(200, 214, 255)))
            {
                g.FillPath(nfill, npath);
                g.DrawString(card.NextStep, bodyBold, nb, new RectangleF(box.X + 8 * s, box.Y + 5 * s, box.Width - 16 * s, nextSize.Height + 2));
            }
            y = box.Bottom + 6 * s;
        }
        if (card.Footer.Length > 0) g.DrawString(card.Footer, small, dimBrush, x, y);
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

    // Renders a card to a PNG (used by --craft-test so the layout can be checked without the game).
    internal static void SavePreview(CraftCard card, string path, int screenHeight = 1080)
    {
        float scale = Math.Clamp(screenHeight / 1080f, 0.85f, 2.2f);
        var size = Measure(card, scale);
        using var bmp = new Bitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(255, 40, 40, 40));
            PaintCard(g, card, scale, bmp.Width, bmp.Height);
        }
        bmp.Save(path, ImageFormat.Png);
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
            var dst = new POINT { x = _origin.X, y = _origin.Y };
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
        if (disposing) _buffer?.Dispose();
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

// Hosts the card on its own Per-Monitor-V2 STA thread, like the other overlays.
internal static class CraftOverlayManager
{
    private static CraftOverlayForm? _form;
    private static readonly object Lock = new();

    public static bool IsShowing { get; private set; }

    // `cursor` in physical screen pixels.
    public static void Present(CraftCard card, Point cursor)
    {
        Ensure();
        Interlocked.Increment(ref _generation);   // cancels a pending reminder auto-hide
        CraftOverlayForm? f;
        lock (Lock) f = _form;
        var screen = Screen.FromPoint(cursor).Bounds;
        IsShowing = true;
        try { f?.Present(card, cursor, screen); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    private static int _generation;

    // A card at the top middle of `screen` that hides itself after `hideAfter` unless something
    // newer (another card, or an F9 check) has replaced it by then.
    public static void PresentTop(CraftCard card, Rectangle screen, TimeSpan hideAfter)
    {
        Ensure();
        CraftOverlayForm? f;
        lock (Lock) f = _form;
        int gen = Interlocked.Increment(ref _generation);
        IsShowing = true;
        try { f?.Present(card, new Point(screen.Left + screen.Width / 2, screen.Top), screen, topCenter: true); }
        catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        _ = Task.Delay(hideAfter).ContinueWith(_ => { if (Volatile.Read(ref _generation) == gen) HideNow(); });
    }

    public static void HideNow()
    {
        if (!IsShowing) return;
        IsShowing = false;
        CraftOverlayForm? f;
        lock (Lock) f = _form;
        try { f?.HideNow(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    private static void Ensure()
    {
        lock (Lock)
        {
            if (_form is { IsDisposed: false }) return;
            // The STA thread must not take Lock (we hold it while waiting): it hands the form back
            // through `created`, and we publish it once the handle exists.
            using var ready = new ManualResetEventSlim(false);
            CraftOverlayForm? created = null;
            var t = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(new IntPtr(-4));
                var form = new CraftOverlayForm();
                form.FormClosed += (_, _) => System.Windows.Forms.Application.ExitThread();
                var _ = form.Handle;
                created = form;
                ready.Set();
                System.Windows.Forms.Application.Run();
            }) { IsBackground = true, Name = "CraftOverlay-STA" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (ready.Wait(TimeSpan.FromSeconds(2))) _form = created;
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
