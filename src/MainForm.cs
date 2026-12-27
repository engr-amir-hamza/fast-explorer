using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FastExplorer
{
    enum Cmd
    {
        None, Back, Forward, Up, Refresh, NewTab, Tab, CloseTab, Crumb, CrumbDrop, EditAddr, New, Cut, Copy, Paste, Rename, Delete, Sort, View, More,
        AsDetails, AsIcons, Min, Max, Close, ClearSearch, Preview
    }
    sealed class Hot { public Rectangle R; public Cmd Id; public object Tag; public bool On = true; public string Tip; }

    /// <summary>Window frame, tab strip, toolbars and layout. All bars are painted directly on the form: no child windows to create.</summary>
    sealed partial class MainForm : Form
    {
        internal readonly FileList list = new FileList();
        internal readonly NavTree tree = new NavTree();
        internal readonly TextBox addr = new TextBox(); internal readonly HintBox search = new HintBox();
        internal readonly PreviewPane preview;
        readonly ToolTip tips = new ToolTip();
        readonly List<Hot> hots = new List<Hot>();
        Hot hover, pressed; int ncHover;
        readonly int dpi; readonly Font ui, glyphs, small, tiny;
        int treeW, prevW, splitting, tabsH, navH, cmdH, statusH; Rectangle addrBox, searchBox;
        Tab dragTab;
        string statusLeft = "", statusRight = "";

        int D(int v) { return v * dpi / 96; }

        internal MainForm(string startPath, string selectName)
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = (int)g.DpiX;
            ui = new Font("Segoe UI", 9f); small = new Font("Segoe UI", 8.25f);
 glyphs = GlyphFont(11f); tiny = GlyphFont(7f);
            Theme.Set(Settings.ThemeName == "dark" || Settings.ThemeName == "auto" && Theme.SystemDark());
 preview = new PreviewPane(ui);
            Text = "Fast Explorer"; Font = ui; KeyPreview = false; AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
 try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
 tabsH = D(40); navH = D(46); cmdH = D(42); statusH = D(26);
            MinimumSize = new Size(D(560), D(360));
            treeW = Settings.Int("tree", D(230)); prevW = Settings.Int("previewwidth", D(300));
            RestoreBounds_();

            foreach (TextBox t in new[] { addr, search }) { t.BorderStyle = BorderStyle.None; t.Font = ui; }
            addr.Visible = false; addr.KeyDown += AddrKey; addr.LostFocus += delegate { EndAddr(); };
            addr.HandleCreated += delegate { Native.SHAutoComplete(addr.Handle, 1 | 0x10000000); };
            search.TextChanged += delegate { SearchChanged(); }; search.KeyDown += SearchKey;
            preview.Visible = Settings.Preview;
 InitBrowse();
            Controls.Add(list); Controls.Add(tree); Controls.Add(preview); Controls.Add(search); Controls.Add(addr);
 ApplyColors();
            ActiveControl = list;
            AddTab(startPath ?? "", true, selectName);
        }

        static Font GlyphFont(float size)
        {
            var f = new Font("Segoe Fluent Icons", size);
            if (f.Name != "Segoe Fluent Icons") { f.Dispose(); f = new Font("Segoe MDL2 Assets", size); }
            return f;
        }

        void RestoreBounds_()
        {
            StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(D(1180), wa.Width * 9 / 10), h = Math.Min(D(760), wa.Height * 9 / 10);
            var r = new Rectangle(Settings.Int("x", wa.X + (wa.Width - w) / 2), Settings.Int("y", wa.Y + (wa.Height - h) / 2), Settings.Int("w", w), Settings.Int("h", h));
            bool seen = false;
            foreach (Screen s in Screen.AllScreens) if (s.WorkingArea.IntersectsWith(new Rectangle(r.X + D(40), r.Y + 4, Math.Max(1, r.Width - D(80)), D(30)))) seen = true;
            if (!seen) r = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            Bounds = r;
            if (Settings.Int("max", 0) == 1) WindowState = FormWindowState.Maximized;
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Settings.Put("x", r.X); Settings.Put("y", r.Y); Settings.Put("w", r.Width); Settings.Put("h", r.Height);
            Settings.Put("max", WindowState == FormWindowState.Maximized ? 1 : 0); Settings.Put("tree", treeW); Settings.Put("previewwidth", prevW);
            SaveColumns(); Settings.Save();
            StopEverything();
            base.OnFormClosing(e);
        }

        void ApplyColors()
        {
            BackColor = Theme.Bar; addr.BackColor = search.BackColor = Theme.Field; addr.ForeColor = search.ForeColor = Theme.Text;
            tree.ApplyTheme(); list.ApplyTheme();
            if (IsHandleCreated) { int v = Theme.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref v, 4); }
            Invalidate(true);
        }
        void Cue() { search.Hint = "Search " + (cur == null ? "" : TitleOf(cur.Path)); if (search.IsHandleCreated) search.Invalidate(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int v = Theme.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref v, 4);
            Native.AddClipboardFormatListener(Handle);
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x20 | 1 | 2 | 4 | 0x10); // recalculate the frame
        }

        // ---------------------------------------------------------------- layout
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (WindowState != FormWindowState.Minimized) Relayout(); }
        int BarsH { get { return tabsH + navH + cmdH; } }

        internal void Relayout()
        {
            int w = ClientSize.Width, h = ClientSize.Height; if (w <= 0 || h <= 0 || cur == null) return;
            int top = BarsH, bh = Math.Max(10, h - top - statusH), gap = D(4);
            treeW = Math.Max(D(120), Math.Min(treeW, w - D(260)));
            int pw = Settings.Preview ? Math.Max(D(160), Math.Min(prevW, w - treeW - D(240))) : 0;
            SuspendLayout();
            tree.Bounds = new Rectangle(0, top + 1, treeW, bh - 1);
            int lx = treeW + gap, lw = w - lx - (pw > 0 ? pw + gap : 0);
            list.Bounds = new Rectangle(lx, top + 1, Math.Max(50, lw), bh - 1);
            preview.Visible = pw > 0; if (pw > 0) preview.Bounds = new Rectangle(w - pw, top + 1, pw, bh - 1);
            BuildBars();
            int th = search.PreferredHeight;
            search.Bounds = new Rectangle(searchBox.X + D(32), searchBox.Y + (searchBox.Height - th) / 2, searchBox.Width - D(32) - D(30), th);
            addr.Bounds = new Rectangle(addrBox.X + D(12), addrBox.Y + (addrBox.Height - th) / 2, addrBox.Width - D(24), th);
            ResumeLayout(false);
            Invalidate();
        }
        Hot Put(Cmd id, Rectangle r, object tag, bool on, string tip) { var x = new Hot { Id = id, R = r, Tag = tag, On = on, Tip = tip }; hots.Add(x); return x; }

        internal void BuildBars()
        {
            hots.Clear(); hover = null;
            int w = ClientSize.Width;
            // tab strip
            int bw = D(46), right = w - 3 * bw;
            Put(Cmd.Min, new Rectangle(right, 0, bw, D(32)), null, true, null);
            Put(Cmd.Max, new Rectangle(right + bw, 0, bw, D(32)), null, true, null);
            Put(Cmd.Close, new Rectangle(right + 2 * bw, 0, bw, D(32)), null, true, null);
            int x = D(8), room = right - x - D(60), tw = Math.Max(D(40), Math.Min(D(230), room / Math.Max(1, tabs.Count)));
            foreach (Tab t in tabs)
            {
                var r = new Rectangle(x, D(8), tw - D(2), tabsH - D(8)); t.Rect = r;
                Put(Cmd.Tab, r, t, true, t.Path.Length == 0 ? "This PC" : t.Path);
                if (tw > D(80) || t == cur) Put(Cmd.CloseTab, new Rectangle(r.Right - D(28), r.Y + (r.Height - D(22)) / 2, D(22), D(22)), t, true, "Close tab (Ctrl+W)");
                x += tw;
            }
            Put(Cmd.NewTab, new Rectangle(x + D(4), D(10), D(28), D(26)), null, true, "New tab (Ctrl+T)");
            // navigation row
            int y = tabsH, s = D(34), by = y + (navH - s) / 2; x = D(8);
            Put(Cmd.Back, new Rectangle(x, by, s, s), null, cur.Back.Count > 0, "Back (Alt+Left)"); x += s + D(2);
            Put(Cmd.Forward, new Rectangle(x, by, s, s), null, cur.Fwd.Count > 0, "Forward (Alt+Right)"); x += s + D(2);
            Put(Cmd.Up, new Rectangle(x, by, s, s), null, cur.Path.Length > 0, "Up (Alt+Up)"); x += s + D(2);
            Put(Cmd.Refresh, new Rectangle(x, by, s, s), null, true, "Refresh (F5)"); x += s + D(8);
            int sw = Math.Max(D(150), Math.Min(D(280), w / 4));
            searchBox = new Rectangle(w - sw - D(12), by, sw, s);
            addrBox = new Rectangle(x, by, Math.Max(20, searchBox.X - x - D(10)), s);
            if (search.TextLength > 0) Put(Cmd.ClearSearch, new Rectangle(searchBox.Right - D(28), searchBox.Y + D(5), D(24), s - D(10)), null, true, "Clear (Esc)");
            if (!addr.Visible) BuildCrumbs();
            // command row
            y = tabsH + navH; s = D(32); by = y + (cmdH - s) / 2 - D(2); x = D(8);
            bool sel = selCount > 0, folder = cur.Path.Length > 0;
            int nw = D(76); Put(Cmd.New, new Rectangle(x, by, nw, s), null, folder && !searching, "New"); x += nw + D(10);
            Put(Cmd.Cut, new Rectangle(x, by, s + D(4), s), null, sel && Editable, "Cut (Ctrl+X)"); x += s + D(6);
            Put(Cmd.Copy, new Rectangle(x, by, s + D(4), s), null, sel, "Copy (Ctrl+C)"); x += s + D(6);
            Put(Cmd.Paste, new Rectangle(x, by, s + D(4), s), null, canPaste && folder && !searching, "Paste (Ctrl+V)"); x += s + D(6);
            Put(Cmd.Rename, new Rectangle(x, by, s + D(4), s), null, sel && Editable, "Rename (F2)"); x += s + D(6);
            Put(Cmd.Delete, new Rectangle(x, by, s + D(4), s), null, sel && Editable, "Delete (Del)"); x += s + D(16);
            Put(Cmd.Sort, new Rectangle(x, by, D(84), s), null, true, "Sort"); x += D(86);
            Put(Cmd.View, new Rectangle(x, by, D(84), s), null, true, "View"); x += D(86);
            Put(Cmd.More, new Rectangle(x, by, s + D(4), s), null, true, "More options");
            Put(Cmd.Preview, new Rectangle(w - D(100), by, D(90), s), null, true, "Preview pane (Alt+P)");
            // status row
            int sy = ClientSize.Height - statusH; s = D(24);
            Put(Cmd.AsIcons, new Rectangle(w - D(30), sy + D(1), s, s), null, true, "Large icons");
            Put(Cmd.AsDetails, new Rectangle(w - D(56), sy + D(1), s, s), null, true, "Details");
        }

        void BuildCrumbs()
        {
            var parts = new List<KeyValuePair<string, string>>(); // text, path
            string p = cur.Path;
            while (!string.IsNullOrEmpty(p)) { parts.Insert(0, new KeyValuePair<string, string>(CrumbText(p), p)); p = Fs.Parent(p); }
            parts.Insert(0, new KeyValuePair<string, string>("This PC", ""));
            int drop = D(18), pad = D(7), avail = addrBox.Width - D(50);
            var ws = new List<int>(); int sum = 0;
            foreach (var c in parts) { int cw = Math.Min(D(260), TextRenderer.MeasureText(c.Key, ui, Size.Empty, TextFormatFlags.NoPrefix).Width + pad); ws.Add(cw); sum += cw + drop; }
            int start = 0; while (start < parts.Count - 1 && sum > avail) { sum -= ws[start] + drop; start++; }
            Put(Cmd.EditAddr, addrBox, null, true, null);
            int x = addrBox.X + D(6), y = addrBox.Y + D(3), h = addrBox.Height - D(6);
            if (start > 0) { Put(Cmd.CrumbDrop, new Rectangle(x, y, D(26), h), parts.GetRange(0, start), true, "Parent folders"); x += D(28); }
            for (int i = start; i < parts.Count; i++)
            {
                int cw = Math.Min(ws[i], Math.Max(D(30), addrBox.Right - x - drop - D(6)));
                Put(Cmd.Crumb, new Rectangle(x, y, cw, h), parts[i], true, null); x += cw;
                if (x + drop < addrBox.Right) Put(Cmd.CrumbDrop, new Rectangle(x, y, drop, h), parts[i].Value, true, null); x += drop;
            }
        }
        string CrumbText(string p) { return p.Length <= 3 ? DriveLabel(p) : p.StartsWith(@"\\", StringComparison.Ordinal) && Fs.Parent(p) == "" ? p : Fs.Leaf(p); }

        // ---------------------------------------------------------------- painting
        static GraphicsPath Round(Rectangle r, int rad, bool topOnly)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            if (topOnly) { p.AddLine(r.Right, r.Bottom, r.X, r.Bottom); }
            else { p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); }
            p.CloseFigure(); return p;
        }
        static void Fill(Graphics g, Rectangle r, int rad, Color c, bool topOnly) { using (var b = new SolidBrush(c)) using (var p = Round(r, rad, topOnly)) g.FillPath(b, p); }
        void Glyph(Graphics g, string s, Rectangle r, Color c) { Gdi.Text(g, glyphs, s, r, c, 2); }
        void Str(Graphics g, string s, Rectangle r, Color c, Font f) { Gdi.Text(g, f, s, r, c, 0); }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = ClientSize.Width, h = ClientSize.Height; Rectangle clip = e.ClipRectangle;
            g.Clear(Theme.Bar); g.SmoothingMode = SmoothingMode.AntiAlias;
            if (cur == null) return;
            if (clip.Y < tabsH) using (var b = new SolidBrush(Theme.Strip)) g.FillRectangle(b, 0, 0, w, tabsH);
            using (var p = new Pen(Theme.Line))
            {
                if (clip.Bottom > BarsH) { using (var b = new SolidBrush(Theme.List)) g.FillRectangle(b, 0, BarsH, w, h - BarsH - statusH); g.DrawLine(p, 0, BarsH, w, BarsH); }
                int gx = treeW + D(2); g.DrawLine(p, gx, BarsH, gx, h - statusH);
                if (clip.Y < tabsH + navH && clip.Bottom > tabsH)
                {
                    foreach (Rectangle r in new[] { addrBox, searchBox })
                    {
                        Fill(g, r, D(4), Theme.Field, false);
                        bool focus = r == addrBox ? addr.Visible : search.Focused;
                        using (var q = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), D(4), false)) g.DrawPath(p, q);
                        if (focus) using (var a = new Pen(Theme.Accent, D(2))) g.DrawLine(a, r.X + D(3), r.Bottom - 1, r.Right - D(4), r.Bottom - 1);
                    }
                    Glyph(g, "\uE721", new Rectangle(searchBox.X, searchBox.Y, D(32), searchBox.Height), Theme.Dim);
                }
            }
            foreach (Hot x in hots) if (clip.IntersectsWith(x.R)) DrawHot(g, x);
            if (clip.Bottom > h - statusH)
            {
                int rw = Gdi.Width(g, small, statusRight) + D(8);
                Str(g, statusLeft, new Rectangle(D(10), h - statusH, w - rw - D(80), statusH), Theme.Dim, small);
                Str(g, statusRight, new Rectangle(w - rw - D(62), h - statusH, rw, statusH), Theme.Dim, small);
            }
        }

        void DrawHot(Graphics g, Hot x)
        {
            bool hot = x == hover && x.On, down = x == pressed && hot; Color c = x.On ? Theme.Glyph : Theme.Off; Rectangle r = x.R;
            switch (x.Id)
            {
                case Cmd.Tab:
                    {
                        var t = (Tab)x.Tag;
                        if (t == cur) Fill(g, r, D(7), Theme.Bar, true); else if (hot) Fill(g, r, D(7), Theme.Hover, true);
                        int ic; TypeInfo f = Icons.Folder; ic = t.Icon >= 0 ? t.Icon : f.Icon;
                        IntPtr dc = g.GetHdc(); Native.ImageList_Draw(Icons.Small, ic, dc, r.X + D(10), r.Y + (r.Height - D(16)) / 2, 1); g.ReleaseHdc(dc);
                        Str(g, t.Title, new Rectangle(r.X + D(32), r.Y, r.Width - D(32) - (r.Width > D(80) || t == cur ? D(28) : D(2)), r.Height), t == cur ? Theme.Text : Theme.Dim, ui);
                        return;
                    }
                case Cmd.Min: case Cmd.Max: case Cmd.Close:
                    {
                        int id = x.Id == Cmd.Min ? 8 : x.Id == Cmd.Max ? 9 : 20; bool h2 = ncHover == id;
                        if (h2) using (var b = new SolidBrush(id == 20 ? Color.FromArgb(196, 43, 28) : Theme.Press)) g.FillRectangle(b, r);
                        string s = id == 8 ? "\uE921" : id == 20 ? "\uE8BB" : WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922";
                        Gdi.Text(g, tiny, s, r, h2 && id == 20 ? Color.White : Theme.Text, 2);
                        return;
                    }
                case Cmd.EditAddr: return;
            }
            bool active = x.Id == Cmd.AsDetails && View_ == ViewMode.Details || x.Id == Cmd.AsIcons && View_ == ViewMode.Large || x.Id == Cmd.Preview && Settings.Preview;
            if (down) Fill(g, r, D(4), Theme.Press, false); else if (hot || active) Fill(g, r, D(4), Theme.Hover, false);
            switch (x.Id)
            {
                case Cmd.Back: Glyph(g, "\uE72B", r, c); break;
                case Cmd.Forward: Glyph(g, "\uE72A", r, c); break;
                case Cmd.Up: Glyph(g, "\uE74A", r, c); break;
                case Cmd.Refresh: Glyph(g, "\uE72C", r, c); break;
                case Cmd.NewTab: Glyph(g, "\uE710", r, c); break;
                case Cmd.CloseTab: case Cmd.ClearSearch: Gdi.Text(g, tiny, "\uE8BB", r, c, 2); break;
                case Cmd.Cut: Glyph(g, "\uE8C6", r, c); break;
                case Cmd.Copy: Glyph(g, "\uE8C8", r, c); break;
                case Cmd.Paste: Glyph(g, "\uE77F", r, c); break;
                case Cmd.Rename: Glyph(g, "\uE8AC", r, c); break;
                case Cmd.Delete: Glyph(g, "\uE74D", r, c); break;
                case Cmd.More: Glyph(g, "\uE712", r, c); break;
                case Cmd.AsDetails: Glyph(g, "\uE8FD", r, c); break;
                case Cmd.AsIcons: Glyph(g, "\uE80A", r, c); break;
                case Cmd.New: Labeled(g, "\uE710", "New", r, c, x.On ? Theme.Accent : Theme.Off, true); break;
                case Cmd.Sort: Labeled(g, "\uE8CB", "Sort", r, c, c, true); break;
                case Cmd.View: Labeled(g, "\uE8A9", "View", r, c, c, true); break;
                case Cmd.Preview: Labeled(g, "\uE8A1", "Preview", r, c, c, false); break;
                case Cmd.Crumb: Str(g, ((KeyValuePair<string, string>)x.Tag).Key, new Rectangle(r.X + D(2), r.Y, r.Width, r.Height), Theme.Text, ui); break;
                case Cmd.CrumbDrop: Gdi.Text(g, tiny, x.Tag is string ? "\uE76C" : "\uE712", r, Theme.Dim, 2); break;
            }
        }
        void Labeled(Graphics g, string glyph, string s, Rectangle r, Color c, Color gc, bool arrow)
        {
            Glyph(g, glyph, new Rectangle(r.X + D(4), r.Y, D(26), r.Height), gc);
            Str(g, s, new Rectangle(r.X + D(30), r.Y, r.Width - D(30), r.Height), c, ui);
            if (arrow) Gdi.Text(g, tiny, "\uE70D", new Rectangle(r.Right - D(18), r.Y, D(14), r.Height), Theme.Dim, 2);
        }
        void SetStatus(string l, string r)
        {
            if (l == statusLeft && r == statusRight) return;
            statusLeft = l; statusRight = r; Invalidate(new Rectangle(0, ClientSize.Height - statusH, ClientSize.Width, statusH));
        }

        // ---------------------------------------------------------------- mouse on the bars
        Hot At(Point p) { for (int i = hots.Count - 1; i >= 0; i--) if (hots[i].R.Contains(p)) return hots[i]; return null; }
        int SplitAt(Point p)
        {
            if (p.Y <= BarsH || p.Y >= ClientSize.Height - statusH) return 0;
            if (p.X >= treeW && p.X <= treeW + D(4)) return 1;
            return Settings.Preview && p.X >= list.Right && p.X <= preview.Left ? 2 : 0;
        }
        void SetHover(Hot h)
        {
            if (h == hover) return;
            if (hover != null) Invalidate(hover.R); hover = h; if (h != null) Invalidate(h.R);
            tips.SetToolTip(this, h == null ? null : h.Tip);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (splitting != 0)
            {
                if (splitting == 1) treeW = e.X - D(2); else prevW = ClientSize.Width - e.X - D(2);
                Relayout(); Update(); return;
            }
            if (dragTab != null && e.Button == MouseButtons.Left)
            {
                int from = tabs.IndexOf(dragTab);
                for (int i = 0; i < tabs.Count; i++)
                    if (i != from && tabs[i].Rect.Contains(e.X, tabs[i].Rect.Y + 1) && (i > from ? e.X > tabs[i].Rect.X + tabs[i].Rect.Width / 2 : e.X < tabs[i].Rect.X + tabs[i].Rect.Width / 2))
                    { tabs.RemoveAt(from); tabs.Insert(i, dragTab); BuildBars(); Invalidate(); break; }
            }
            Hot h = At(e.Location); SetHover(h);
            Cursor = SplitAt(e.Location) != 0 ? Cursors.VSplit : h != null && h.Id == Cmd.EditAddr ? Cursors.IBeam : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(null); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            splitting = e.Button == MouseButtons.Left ? SplitAt(e.Location) : 0; if (splitting != 0) return;
            Hot h = At(e.Location); if (h == null) { if (addr.Visible) list.Focus(); return; }
            if (e.Button == MouseButtons.Left)
            {
                if (h.Id == Cmd.Tab) { SwitchTab((Tab)h.Tag); dragTab = (Tab)h.Tag; return; }
                if (!h.On) return;
                if (h.Id == Cmd.EditAddr) { EditAddress(); return; }
                if (h.Id == Cmd.New || h.Id == Cmd.Sort || h.Id == Cmd.View || h.Id == Cmd.More || h.Id == Cmd.CrumbDrop) { Do(h.Id, h.Tag, h.R); return; }
                pressed = h; Invalidate(h.R);
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); splitting = 0; dragTab = null;
            Hot h = At(e.Location), p = pressed; pressed = null;
            if (e.Button == MouseButtons.XButton1) { Do(Cmd.Back, null, Rectangle.Empty); return; }
            if (e.Button == MouseButtons.XButton2) { Do(Cmd.Forward, null, Rectangle.Empty); return; }
            if (e.Button == MouseButtons.Middle && h != null)
            {
                if (h.Id == Cmd.Tab || h.Id == Cmd.CloseTab) CloseTab((Tab)h.Tag);
                else if (h.Id == Cmd.Crumb) AddTab(((KeyValuePair<string, string>)h.Tag).Value, false, null);
                return;
            }
            if (e.Button == MouseButtons.Right && h != null && h.Id == Cmd.Tab) { TabMenu((Tab)h.Tag, e.Location); return; }
            if (e.Button == MouseButtons.Left && p != null) { Invalidate(p.R); if (p == h) Do(p.Id, p.Tag, p.R); }
        }

        // ---------------------------------------------------------------- frame without a title bar
        [StructLayout(LayoutKind.Sequential)] struct NCCALC { public RECT r0, r1, r2; public IntPtr pos; }
        ShellMenu openMenu;

        protected override unsafe void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x05: case 0x47: if (shown && restoreFlags != null) restoreFlags.SetValue(this, BoundsSpecified.None); break;
                case 0x83: // WM_NCCALCSIZE: keep the resize borders, drop the caption
                    if (m.WParam != IntPtr.Zero)
                    {
                        RECT* r = (RECT*)m.LParam; int top = r->T; base.WndProc(ref m);
                        r->T = top;
                        if (IsZoomed(Handle)) r->T += Native.GetSystemMetrics(33) + Native.GetSystemMetrics(92);
                        m.Result = IntPtr.Zero; return;
                    }
                    break;
                case 0x84: // WM_NCHITTEST
                    {
                        base.WndProc(ref m); if ((int)m.Result != 1) return;
                        long l = (long)m.LParam; Point p = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
                        if (p.Y >= tabsH) return;
                        Hot h = At(p); bool zoom = WindowState == FormWindowState.Maximized;
                        if (!zoom && p.Y < D(5)) { m.Result = (IntPtr)(p.X < D(8) ? 13 : p.X > ClientSize.Width - D(8) ? 14 : 12); return; }
                        m.Result = (IntPtr)(h == null ? 2 : h.Id == Cmd.Min ? 8 : h.Id == Cmd.Max ? 9 : h.Id == Cmd.Close ? 20 : 1);
                        return;
                    }
                case 0xA0: NcHover((int)m.WParam); break;
                case 0x2A2: NcHover(0); break;
                case 0x200: NcHover(0); break;
                case 0xA1: { int ht = (int)m.WParam; if (ht == 8 || ht == 9 || ht == 20) { m.Result = IntPtr.Zero; return; } break; }
                case 0xA2:
                    switch ((int)m.WParam)
                    {
                        case 8: WindowState = FormWindowState.Minimized; NcHover(0); return;
                        case 9: WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; NcHover(0); return;
                        case 20: Close(); return;
                    }
                    break;
                case 0x31D: ClipboardChanged(); break;
                case 0x219: if ((int)m.WParam == 0x8000 || (int)m.WParam == 0x8004) DrivesChanged(); break;
                case 0x1A: if (Settings.ThemeName == "auto" && Theme.SystemDark() != Theme.Dark) { Theme.Set(!Theme.Dark); ApplyColors(); } break;
                case 0x117: case 0x2B: case 0x2C: case 0x120:
                    if (openMenu != null) { IntPtr res = IntPtr.Zero; if (openMenu.Handle(m.Msg, m.WParam, m.LParam, ref res)) { m.Result = m.Msg == 0x120 ? res : (IntPtr)(m.Msg == 0x117 ? 0 : 1); return; } }
                    break;
            }
            base.WndProc(ref m);
        }
        // WinForms still thinks there is a caption and would add its height on every restore: make it forget its own copy of the bounds
        static readonly System.Reflection.FieldInfo restoreFlags = typeof(Form).GetField("restoredWindowBoundsSpecified", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        bool shown; internal static bool Quiet; // tests: do not take the focus
        protected override bool ShowWithoutActivation { get { return Quiet; } }
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        void NcHover(int ht)
        {
            int n = ht == 8 || ht == 9 || ht == 20 ? ht : 0; if (n == ncHover) return;
            ncHover = n; Invalidate(new Rectangle(ClientSize.Width - D(140), 0, D(140), D(34))); if (n != 0) SetHover(null);
        }
    }

    /// <summary>Text box with a grey hint; the built-in one is unreadable on dark backgrounds.</summary>
    sealed class HintBox : TextBox
    {
        public string Hint = "";
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x0F && TextLength == 0) using (Graphics g = CreateGraphics()) Gdi.Text(g, Font, Hint, new Rectangle(D1, 0, Width - D1, Height), Theme.Dim, 0);
        }
        const int D1 = 2;
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    }

    /// <summary>Folder tree on the left.</summary>
    sealed class NavTree : TreeView
    {
        public NavTree()
        {
            BorderStyle = BorderStyle.None; ShowLines = false; HotTracking = true; FullRowSelect = true; HideSelection = false; ShowRootLines = true; ShowNodeToolTips = false;
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.Send(Handle, 0x112C, 0x44, 0x44); // double buffer, fading expanders
            Native.SendMessageW(Handle, 0x1109, IntPtr.Zero, Icons.Small);
            ApplyTheme();
        }
        public void ApplyTheme()
        {
            BackColor = Theme.List; ForeColor = Theme.Text;
            if (!IsHandleCreated) return;
            Native.AllowDarkModeForWindow(Handle, Theme.Dark); Native.SetWindowTheme(Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
        }
        public unsafe void SetIcon(TreeNode n, int icon)
        {
            if (!IsHandleCreated || n.TreeView != this || icon < 0) return;
            var it = new TVITEM(); it.mask = 0x2 | 0x20; it.hItem = n.Handle; it.iImage = it.iSelectedImage = icon;
            Native.Send(Handle, 0x113F, 0, &it);
        }
    }
}
