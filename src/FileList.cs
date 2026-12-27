using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FastExplorer
{
    enum ViewMode { Details, List, Medium, Large, Huge }

    /// <summary>
    /// Thin wrapper over the native owner-data list view. Windows only asks for the rows that are on
    /// screen, so a folder with 100,000 files costs the same to show as one with 30.
    /// </summary>
    sealed unsafe class FileList : Control
    {
        public Func<int, int, string> GetText;      // item, column
        public Func<int, int> GetIcon;
        public Func<int, bool> IsGhost, IsLink;
        public Action<IntPtr, int, RECT> DrawBig;   // icon views
        public Func<IntPtr, int, int, RECT, bool> DrawCell; // details sub item
        public Action SelectionChanged, Activated, BeginDrag;
        public Action<int> ColumnClick;
        public Func<int, bool> CanRename;
        public Action<int, string> Renamed;
        public Action<Point, bool> Menu;            // screen point, from keyboard
        public Func<string, int, int> Find;
        public string EmptyText = "";
        public bool CustomCells;
        public int Count { get; private set; }
        public ViewMode Mode { get; private set; }
        public int DropIndex = -1;
        public bool Editing { get; private set; }
        IntPtr blank, rowBlank; int blankPx, iconW, iconH;

        const int M = 0x1000;

        public FileList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            uint* icc = stackalloc uint[2]; icc[0] = 8; icc[1] = 0x1 | 0x2; Native.InitCommonControlsEx(icc);
        }
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams; p.ClassName = "SysListView32";
                p.Style |= 0x1 | 0x8 | 0x40 | 0x100 | 0x200 | 0x1000; // report, showselalways, shareimagelists, autoarrange, editlabels, ownerdata
                return p;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.Send(Handle, 0x2005, 1, 0);              // unicode notifications
            Native.Send(Handle, M + 54, 0, 0x20 | 0x10 | 0x10000 | 0x4000); // full row, header drag, double buffer, label tips
            Native.Send(Handle, M + 11, 4 | 8, 0);          // we supply cut and drop highlight state
            Native.Send(Handle, 0x127, 1 | (1 << 16), 0);   // no dotted focus rectangle
            ApplyTheme();
        }
        public void ApplyTheme()
        {
            if (!IsHandleCreated) return;
            Native.AllowDarkModeForWindow(Handle, Theme.Dark);
            Native.SetWindowTheme(Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
            IntPtr hd = Header; Native.AllowDarkModeForWindow(hd, Theme.Dark);
            Native.SetWindowTheme(hd, Theme.Dark ? "DarkMode_ItemsView" : "ItemsView", null);
            Native.Send(Handle, M + 1, 0, ColorTranslator.ToWin32(Theme.List));
            Native.Send(Handle, M + 38, 0, ColorTranslator.ToWin32(Theme.List));
            Native.Send(Handle, M + 36, 0, ColorTranslator.ToWin32(Theme.Text));
            Invalidate();
        }
        public IntPtr Header { get { return Native.Send(Handle, M + 31, 0, 0); } }

        /// <summary>One fully transparent image: it reserves the space, the icon itself is drawn by us.</summary>
        static IntPtr Blank(int w, int h)
        {
            IntPtr l;
            var ones = new byte[(w + 15) / 16 * 2 * h]; for (int i = 0; i < ones.Length; i++) ones[i] = 0xFF;
            fixed (byte* p = ones)
            using (var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                IntPtr c = b.GetHbitmap(), m = Native.CreateBitmap(w, h, 1, 1, (IntPtr)p);
                l = Native.ImageList_Create(w, h, 0x18 | 1, 0, 1); Native.ImageList_Add(l, c, m);
                Native.DeleteObject(c); Native.DeleteObject(m);
            }
            return l;
        }
        /// <summary>Row height of the details view (the native control takes it from the small image list).</summary>
        public void SetRowHeight(int px)
        {
            Native.ImageList_GetIconSize(Icons.Small, out iconW, out iconH);
            if (rowBlank != IntPtr.Zero) Native.ImageList_Destroy(rowBlank);
            rowBlank = Blank(iconW + 4, px); Native.SendMessageW(Handle, M + 3, (IntPtr)1, rowBlank);
        }

        public void SetMode(ViewMode m, int px, int spacingX, int spacingY, int listWidth)
        {
            Mode = m;
            if (m >= ViewMode.Medium)
            {
                if (blankPx != px)
                {
                    IntPtr old = blank; blank = Blank(px, px); blankPx = px;
                    Native.SendMessageW(Handle, M + 3, IntPtr.Zero, blank);
                    if (old != IntPtr.Zero) Native.ImageList_Destroy(old);
                }
                Native.Send(Handle, M + 142, 0, 0);
                Native.Send(Handle, M + 53, 0, (spacingY << 16) | (spacingX & 0xFFFF));
                Native.Send(Handle, M + 22, 0, 0); // arrange
            }
            else
            {
                Native.Send(Handle, M + 142, m == ViewMode.Details ? 1 : 3, 0);
                if (m == ViewMode.List) Native.Send(Handle, M + 30, 0, listWidth);
            }
            Invalidate();
        }

        // ---- columns
        public void SetColumns(string[] names, int[] widths, bool[] right)
        {
            colRight = right; while (Native.Send(Handle, M + 28, 0, 0) != IntPtr.Zero) { }
            for (int i = 0; i < names.Length; i++)
                fixed (char* s = names[i])
                {
                    var c = new LVCOLUMN(); c.mask = 1 | 2 | 4 | 8; c.fmt = right[i] ? 1 : 0; c.cx = widths[i]; c.pszText = (IntPtr)s; c.iSubItem = i;
                    Native.Send(Handle, M + 97, i, &c);
                }
        }
        public int ColumnWidth(int i) { return (int)Native.Send(Handle, M + 29, i, 0); }
        public void ShowSort(int col, bool desc)
        {
            IntPtr h = Header; int n = (int)Native.Send(h, 0x1200, 0, 0);
            for (int i = 0; i < n; i++)
            {
                var d = new HDITEM(); d.mask = 4; Native.Send(h, 0x120B, i, &d);
                d.fmt &= ~0x600; if (i == col) d.fmt |= desc ? 0x200 : 0x400;
                Native.Send(h, 0x120C, i, &d);
            }
        }

        // ---- items
        public void SetCount(int n, bool keepScroll)
        {
            Count = n; Native.Send(Handle, M + 47, n, keepScroll ? 2 : 0);
            if (n == 0) Native.Send(Handle, M + 84, 0, 0);
            Invalidate();
        }
        void SetState(int i, uint state, uint mask) { var it = new LVITEM(); it.state = state; it.stateMask = mask; Native.Send(Handle, M + 43, i, &it); }
        public void ClearSelection() { SetState(-1, 0, 2); }
        public void SelectAll() { SetState(-1, 2, 2); }
        public void Select(int i, bool on) { SetState(i, on ? 2u : 0, 2); }
        public void Focus(int i) { SetState(i, 1, 1); Native.Send(Handle, M + 67, 0, i); }
        public bool IsSelected(int i) { return (int)Native.Send(Handle, M + 44, i, 2) != 0; }
        public int SelectedCount { get { return (int)Native.Send(Handle, M + 50, 0, 0); } }
        public int FocusedIndex { get { return (int)Native.Send(Handle, M + 12, -1, 1); } }
        public List<int> Selected()
        {
            var r = new List<int>(); int i = -1;
            while ((i = (int)Native.Send(Handle, M + 12, i, 2)) >= 0) r.Add(i);
            return r;
        }
        public void Ensure(int i) { Native.Send(Handle, M + 19, i, 0); }
        public int TopIndex { get { return (int)Native.Send(Handle, M + 39, 0, 0); } }
        public int PerPage { get { return (int)Native.Send(Handle, M + 40, 0, 0); } }
        /// <summary>Scroll so that item i is the first visible one (details view) or at least visible.</summary>
        public void ScrollTo(int i)
        {
            if (i <= 0 || i >= Count) return;
            if (Mode == ViewMode.Details) Ensure(Count - 1);
            Ensure(i);
        }
        public void Redraw(int a, int b) { Native.Send(Handle, M + 21, a, b); }
        public RECT ItemRect(int i, int part) { var r = new RECT(); r.L = part; Native.Send(Handle, M + 14, i, &r); return r; }
        public int HitTest(Point client) { var h = new LVHITTEST(); h.pt = new POINT(client.X, client.Y); return (int)Native.Send(Handle, M + 18, 0, &h); }
        public void SetDrop(int i)
        {
            if (i == DropIndex) return; int o = DropIndex; DropIndex = i;
            if (o >= 0) Redraw(o, o); if (i >= 0) Redraw(i, i);
        }
        public void BeginEdit(int i) { Focus(); Ensure(i); Native.Send(Handle, M + 118, i, 0); }
        public void CancelEdit() { Native.Send(Handle, M + 179, 0, 0); }

        // every key goes to the native control (and its rename box); shortcuts are taken earlier by the window
        protected override bool IsInputKey(Keys k) { return true; }
        protected override bool IsInputChar(char c) { return true; }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x201: case 0x203: case 0x204: case 0x206: // button down: the native control runs its own loop
                    DefWndProc(ref m); return;
                case 0x7B: // WM_CONTEXTMENU
                    if (Editing || m.WParam != Handle) { if (m.WParam != Handle) return; break; }
                    long lp = (long)m.LParam;
                    if ((int)lp == -1)
                    {
                        int f = FocusedIndex; var pt = new Point(20, 40);
                        if (f >= 0 && IsSelected(f)) { RECT r = ItemRect(f, 1); pt = new Point((r.L + r.R) / 2, (r.T + r.B) / 2); }
                        Menu(PointToScreen(pt), true);
                    }
                    else Menu(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)), false);
                    return;
                case 0x4E: // from the header
                    {
                        var h = (NMHDR*)m.LParam;
                        if (h->code == -12 && Theme.Dark && h->hwnd == Header)
                        {
                            var cd = (NMCUSTOMDRAW*)m.LParam;
                            if (cd->stage == 1) { m.Result = (IntPtr)0x20; return; }
                            if (cd->stage == 0x10001) { SetTextColor(cd->hdc, ColorTranslator.ToWin32(Theme.Text)); m.Result = IntPtr.Zero; return; }
                        }
                        break;
                    }
                case 0x204E: Notify(ref m); return;
                case 0x2055: m.Result = (IntPtr)2; return; // reflected WM_NOTIFYFORMAT: unicode
                case 0x14: if (Mode == ViewMode.Details) { m.Result = (IntPtr)1; return; } break;
            }
            base.WndProc(ref m);
        }
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int c);

        void Notify(ref Message m)
        {
            var h = (NMHDR*)m.LParam;
            switch (h->code)
            {
                case -177: // LVN_GETDISPINFO
                    {
                        LVITEM* it = &((NMLVDISPINFO*)m.LParam)->item;
                        if (it->iItem < 0 || it->iItem >= Count) return;
                        if ((it->mask & 1) != 0 && it->pszText != IntPtr.Zero && it->cchTextMax > 0)
                        {
                            string s = GetText(it->iItem, it->iSubItem) ?? "";
                            char* d = (char*)it->pszText; int n = Math.Min(s.Length, it->cchTextMax - 1);
                            for (int i = 0; i < n; i++) d[i] = s[i]; d[n] = '\0';
                        }
                        if ((it->mask & 2) != 0) it->iImage = 0;
                        if ((it->mask & 8) != 0)
                        {
                            it->state = 0;
                            if (IsGhost(it->iItem)) it->state |= 4;
                            if (it->iItem == DropIndex) it->state |= 8;
                        }
                        return;
                    }
                case -12: CustomDraw(ref m); return;
                case -101: { var n = (NMLISTVIEW*)m.LParam; if ((n->uChanged & 8) != 0 && ((n->uNewState ^ n->uOldState) & 2) != 0 || n->iItem < 0) SelectionChanged(); return; }
                case -115: SelectionChanged(); return;
                case -108: ColumnClick(((NMLISTVIEW*)m.LParam)->iSubItem); return;
                case -109: BeginDrag(); return;
                case -114: Activated(); return;
                case -175: // LVN_BEGINLABELEDIT
                    {
                        int i = ((NMLVDISPINFO*)m.LParam)->item.iItem;
                        if (!CanRename(i)) { m.Result = (IntPtr)1; return; }
                        Editing = true; editing = i; IntPtr ed = Native.Send(Handle, M + 24, 0, 0);
                        string s = GetText(i, 0); int dot = EditStem(i, s);
                        Native.PostMessageW(ed, 0xB1, IntPtr.Zero, (IntPtr)dot);
                        return;
                    }
                case -176: // LVN_ENDLABELEDIT
                    {
                        Editing = false; LVITEM it = ((NMLVDISPINFO*)m.LParam)->item; m.Result = IntPtr.Zero;
                        if (it.pszText != IntPtr.Zero) { string s = Marshal.PtrToStringUni(it.pszText); int i = it.iItem; BeginInvoke((Action)delegate { Renamed(i, s); }); }
                        return;
                    }
                case -179: // LVN_ODFINDITEM: type to jump
                    {
                        var f = (NMLVFINDITEM*)m.LParam; m.Result = (IntPtr)(-1);
                        if ((f->flags & 0xA) != 0 && f->psz != IntPtr.Zero) m.Result = (IntPtr)Find(Marshal.PtrToStringUni(f->psz), f->iStart);
                        return;
                    }
                case -187: // LVN_GETEMPTYMARKUP
                    {
                        byte* p = (byte*)m.LParam + sizeof(NMHDR); *(uint*)p = 1; char* d = (char*)(p + 4);
                        string s = EmptyText; int n = Math.Min(s.Length, 2000); for (int i = 0; i < n; i++) d[i] = s[i]; d[n] = '\0';
                        m.Result = (IntPtr)1; return;
                    }
            }
        }
        public Func<int, string, int> EditStem;

        void CustomDraw(ref Message m)
        {
            var cd = (NMLVCUSTOMDRAW*)m.LParam; uint st = cd->nmcd.stage;
            if (st == 1) { m.Result = (IntPtr)0x20; if (Mode == ViewMode.Details) MeasureColumns(); return; }
            int i = (int)cd->nmcd.item; if (i < 0 || i >= Count) return;
            if (st == 0x10001 && Mode == ViewMode.Details) { DrawRow(cd->nmcd.hdc, i, (cd->nmcd.itemState & 0x40) != 0); m.Result = (IntPtr)4; return; }
            if (st == 0x10001)
            {
                if (IsSelected(i)) cd->nmcd.itemState &= ~0x10u; // the highlight is enough, no focus frame on top of it
                m.Result = (IntPtr)0x10; return;
            }
            if (st == 0x10002)
            {
                RECT ir = ItemRect(i, 1);
                if (Mode >= ViewMode.Medium) { DrawBig(cd->nmcd.hdc, i, ir); return; }
                uint style = 1u | (IsGhost(i) ? 4u : 0) | (IsLink(i) ? (uint)Icons.LinkOverlay << 8 : 0);
                Native.ImageList_DrawEx(Icons.Small, GetIcon(i), cd->nmcd.hdc, ir.L + 1, ir.T + (ir.B - ir.T - iconH) / 2, 0, 0, 0xFFFFFFFF, 0xFFFFFFFF, style);
            }
        }
        int[] colX = new int[0], colW = new int[0]; bool[] colRight; int editing = -1;
        void MeasureColumns()
        {
            int n = (int)Native.Send(Header, 0x1200, 0, 0); if (colX.Length != n) { colX = new int[n]; colW = new int[n]; }
            for (int c = 0; c < n; c++) { var r = new RECT(); Native.Send(Header, 0x1207, c, &r); colX[c] = r.L; colW[c] = r.R - r.L; } // follows dragged columns
        }
        /// <summary>One line of the details view, drawn completely by us (see Gdi for why).</summary>
        void DrawRow(IntPtr dc, int i, bool hot)
        {
            RECT b = ItemRect(i, 0); int pad = iconW / 3; bool sel = IsSelected(i), drop = i == DropIndex, active = Focused || Editing;
            Color bg = drop || sel && active ? Theme.Sel : sel ? Theme.SelOff : hot ? Theme.HotRow : Theme.List;
            if (sel || hot || drop) Gdi.Fill(dc, b, bg);
            if (!sel && Focused && FocusedIndex == i) { var u = b; u.T = u.B - 1; Gdi.Fill(dc, u, Theme.Track); }
            for (int c = 0; c < colX.Length; c++)
            {
                var r = new RECT { L = b.L + colX[c] + pad, R = b.L + colX[c] + colW[c] - pad, T = b.T, B = b.B };
                if (c == 0)
                {
                    uint style = 1u | (IsGhost(i) ? 4u : 0) | (IsLink(i) ? (uint)Icons.LinkOverlay << 8 : 0);
                    if (colW[0] > iconW) Native.ImageList_DrawEx(Icons.Small, GetIcon(i), dc, r.L, b.T + (b.B - b.T - iconH) / 2, 0, 0, 0xFFFFFFFF, 0xFFFFFFFF, style);
                    r.L = ItemRect(i, 2).L + 2; if (Editing && i == editing) continue;
                }
                else if (CustomCells && DrawCell(dc, i, c, new RECT { L = b.L + colX[c], R = b.L + colX[c] + colW[c], T = b.T, B = b.B })) continue;
                Gdi.Text(dc, Font, GetText(i, c), r, c == 0 ? Theme.Text : Theme.Dim, colRight != null && c < colRight.Length && colRight[c] ? 1 : 0);
            }
        }
        protected override void Dispose(bool d)
        {
            base.Dispose(d);
            if (blank != IntPtr.Zero) Native.ImageList_Destroy(blank); if (rowBlank != IntPtr.Zero) Native.ImageList_Destroy(rowBlank);
            blank = rowBlank = IntPtr.Zero;
        }
    }

    static class Theme
    {
        public static bool Dark;
        public static Color Strip, Bar, Field, List, Text, Dim, Off, Line, Hover, Press, Accent, Glyph, Track, Sel, SelOff, HotRow;
        public static void Set(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                Strip = Color.FromArgb(32, 32, 32); Bar = Color.FromArgb(44, 44, 44); Field = Color.FromArgb(56, 56, 56); List = Color.FromArgb(25, 25, 25);
                Text = Color.White; Dim = Color.FromArgb(170, 170, 170); Off = Color.FromArgb(105, 105, 105); Line = Color.FromArgb(62, 62, 62);
                Hover = Color.FromArgb(62, 62, 62); Press = Color.FromArgb(72, 72, 72); Accent = Color.FromArgb(96, 205, 255); Glyph = Color.FromArgb(230, 230, 230); Track = Color.FromArgb(70, 70, 70); Sel = Color.FromArgb(20, 66, 104); SelOff = Color.FromArgb(62, 62, 62); HotRow = Color.FromArgb(42, 42, 42);
            }
            else
            {
                Strip = Color.FromArgb(232, 238, 245); Bar = Color.FromArgb(248, 250, 252); Field = Color.White; List = Color.White;
                Text = Color.FromArgb(26, 26, 26); Dim = Color.FromArgb(96, 96, 96); Off = Color.FromArgb(170, 170, 170); Line = Color.FromArgb(226, 229, 233);
                Hover = Color.FromArgb(232, 236, 241); Press = Color.FromArgb(220, 226, 233); Accent = Color.FromArgb(0, 95, 184); Glyph = Color.FromArgb(50, 50, 50); Track = Color.FromArgb(222, 226, 231); Sel = Color.FromArgb(204, 232, 255); SelOff = Color.FromArgb(222, 222, 222); HotRow = Color.FromArgb(236, 245, 253);
            }
            try { Native.SetPreferredAppMode(dark ? 2 : 3); Native.FlushMenuThemes(); } catch { }
        }
        public static bool SystemDark()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Convert.ToInt32(k.GetValue("AppsUseLightTheme", 1)) == 0;
            }
            catch { return false; }
        }
    }
}
