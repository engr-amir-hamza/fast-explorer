using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FastExplorer
{
    /// <summary>Side pane: picture/PDF/video thumbnail or the beginning of a text file, plus the basic facts.</summary>
    sealed class PreviewPane : Control
    {
        Thumb thumb; string title = "", facts = "", text; int gen; readonly Font bold; public Font Mono;
        public PreviewPane(Font f)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = f; bold = new Font(f.FontFamily, f.Size + 1.5f, FontStyle.Bold); Mono = new Font("Consolas", f.Size);
        }
        void Drop() { if (thumb != null && thumb.Bmp != IntPtr.Zero) Native.DeleteObject(thumb.Bmp); thumb = null; }
        public void ShowItem(string path, Entry e, string message)
        {
            int g = Interlocked.Increment(ref gen); Drop(); text = null;
            if (e == null) { title = ""; facts = message ?? "Select a file to preview"; Invalidate(); return; }
            title = e.Name;
            facts = Icons.TypeOf(e).Name + (e.Size >= 0 ? "\n" + Fs.SizeText(e.Size) : "") + (e.MTime > 0 ? "\nModified " + Fs.DateText(e.MTime) : "");
            Invalidate();
            int px = Math.Max(64, Math.Min(Width - 30, 900)); bool dir = e.IsDir;
            bool cloud = (e.Attrs & (0x400000 | 0x1000)) != 0; // online-only: do not trigger a download
            var t = new Thread(delegate()
            {
                Thumb b = null; string s = null;
                try { if (!dir && !cloud) s = ReadText(path); } catch { }
                try { if (s == null) b = Thumbs.One(path, px); } catch { }
                try { BeginInvoke((Action)delegate { if (g != gen) { if (b != null) Native.DeleteObject(b.Bmp); return; } Drop(); thumb = b; text = s; Invalidate(); }); }
                catch { if (b != null) Native.DeleteObject(b.Bmp); }
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        static string ReadText(string path)
        {
            string x = Icons.ExtOf(path).ToLowerInvariant();
            if (x == ".pdf" || x == ".svg" || x == ".rtf") return null;
            var buf = new byte[32768]; int n;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) n = f.Read(buf, 0, buf.Length);
            if (n == 0) return "(empty file)";
            if (n > 1 && buf[0] == 0xFF && buf[1] == 0xFE) return Encoding.Unicode.GetString(buf, 2, (n - 2) & ~1);
            int odd = 0;
            for (int i = 0; i < n; i++) { if (buf[i] == 0) return null; if (buf[i] < 9 || (buf[i] > 13 && buf[i] < 32 && buf[i] != 27)) odd++; }
            if (odd > n / 50) return null;
            return Encoding.UTF8.GetString(buf, 0, n).TrimStart('\uFEFF');
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Theme.List);
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, 0, 0, 0, Height);
            int m = Font.Height, y = m; var full = new Rectangle(m, y, Math.Max(10, Width - 2 * m), Height);
            if (thumb != null && thumb.Bmp != IntPtr.Zero)
            {
                double k = Math.Min(1.0, Math.Min((double)full.Width / thumb.W, Height * 0.6 / thumb.H));
                int w = Math.Max(1, (int)(thumb.W * k)), h = Math.Max(1, (int)(thumb.H * k));
                IntPtr dc = g.GetHdc(); Thumbs.Blend(dc, thumb, full.X + (full.Width - w) / 2, y, w, h, 255); g.ReleaseHdc(dc);
                y += h + m;
            }
            const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis;
            if (title.Length > 0)
            {
                int h = Math.Min(bold.Height * 3, TextRenderer.MeasureText(g, title, bold, new Size(full.Width, 1000), wrap).Height);
                TextRenderer.DrawText(g, title, bold, new Rectangle(full.X, y, full.Width, h), Theme.Text, wrap); y += h + m / 3;
            }
            int fh = TextRenderer.MeasureText(g, facts, Font, new Size(full.Width, 1000), wrap).Height;
            TextRenderer.DrawText(g, facts, Font, new Rectangle(full.X, y, full.Width, fh), Theme.Dim, wrap); y += fh + m;
            if (text != null && y < Height)
            {
                using (var p = new Pen(Theme.Line)) g.DrawLine(p, full.X, y, full.Right, y); y += m / 2;
                int lines = Math.Max(1, (Height - y) / Mono.Height), at = 0;
                for (int i = 0; i < lines && at < text.Length; i++)
                {
                    int nl = text.IndexOf('\n', at); if (nl < 0) nl = text.Length;
                    string s = text.Substring(at, Math.Min(nl - at, 300)).TrimEnd('\r').Replace("\t", "    ");
                    TextRenderer.DrawText(g, s, Mono, new Rectangle(full.X, y, full.Width, Mono.Height), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    y += Mono.Height; at = nl + 1;
                }
            }
        }
    }
}
