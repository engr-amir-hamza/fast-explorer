using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace FastExplorer
{
    sealed class Tab
    {
        public string Path = "", Search = ""; public Rectangle Rect; public int Icon = -1;
        public readonly List<string> Back = new List<string>(), Fwd = new List<string>();
        public Col Sort = Col.Name; public bool Desc;
        public HashSet<string> Selected; public int Top;
        public string Title { get { return Search.Length > 0 ? "Search: " + Search : MainForm.TitleOf(Path); } }
    }

    /// <summary>Navigation, loading, search, file operations and menus.</summary>
    sealed partial class MainForm
    {
        internal readonly List<Tab> tabs = new List<Tab>(); internal Tab cur;
        readonly List<string> closed = new List<string>();
        internal List<Entry> items = new List<Entry>();      // what the list shows
        List<Entry> folderItems = new List<Entry>();         // the folder itself, also while searching
        internal bool searching; bool searchSorted; bool canPaste, muteSearch;
        internal int selCount; internal double loadMs; string loadError;
        readonly Dictionary<string, List<Entry>> cache = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> cacheOrder = new List<string>();
        int loadGen; bool loading; LoadJob current;
        readonly Timer selTimer = new Timer(), searchTimer = new Timer(), pollTimer = new Timer(), watchTimer = new Timer(), redrawTimer = new Timer();
        internal SearchJob job; FileSystemWatcher watcher; string watched;
        HashSet<string> cut = new HashSet<string>(StringComparer.OrdinalIgnoreCase); uint cutSeq;
        internal readonly List<UndoStep> undo = new List<UndoStep>();
        internal int opsRunning;
        Thumbs thumbs; LifoWorker<Entry> iconWorker, sizeWorker; volatile int sizeGen;
        Col[] cols = new Col[0]; string colMode = "";
        static readonly Dictionary<string, string> driveLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ViewMode View_ = ViewMode.Details;
        string pendingEdit; List<string> pendingSelect;

        internal static string DriveLabel(string p) { string s; lock (driveLabels) return driveLabels.TryGetValue(p, out s) ? s : p.TrimEnd('\\'); }
        internal static string TitleOf(string p) { return p.Length == 0 ? "This PC" : p.Length <= 3 ? DriveLabel(p) : Fs.Leaf(p); }
        internal bool Editable { get { return searching || cur.Path.Length > 0; } }
        internal string PathOf(Entry e) { return e.Full ?? Fs.Join(e.Dir ?? cur.Path, e.Name); }

        void InitBrowse()
        {
            list.GetText = CellText; list.GetIcon = IconOf; list.IsGhost = delegate(int i) { return items[i].IsHidden || cut.Count > 0 && cut.Contains(PathOf(items[i])); };
            list.IsLink = delegate(int i) { return items[i].Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase); };
            list.DrawBig = delegate(IntPtr dc, int i, RECT r) { if (thumbs != null) thumbs.Draw(dc, r, items[i], PathOf(items[i]), list.IsGhost(i)); };
            list.DrawCell = DrawUsage;
            list.SelectionChanged = delegate { if (!selTimer.Enabled) selTimer.Start(); };
            list.Activated = delegate { OpenSelected(false); };
            list.BeginDrag = DragOut; list.ColumnClick = delegate(int c) { SortBy(cols[c], cur.Sort == cols[c] ? !cur.Desc : cols[c] == Col.Date || cols[c] == Col.Size); };
            list.CanRename = delegate(int i) { return Editable && i < items.Count && items[i].Full == null; };
            list.EditStem = delegate(int i, string s) { int d = s.LastIndexOf('.'); return items[i].IsDir || d <= 0 || !Settings.Extensions ? s.Length : d; };
            list.Renamed = RenameTo; list.Menu = ShowMenu; list.Find = FindPrefix;
            list.AllowDrop = tree.AllowDrop = true;
            list.DragOver += delegate(object o, DragEventArgs e) { DropOver(e, DropTarget(e, true)); };
            list.DragDrop += delegate(object o, DragEventArgs e) { string t = DropTarget(e, true); list.SetDrop(-1); DropOn(e, t); };
            list.DragLeave += delegate { list.SetDrop(-1); };
            tree.DragOver += delegate(object o, DragEventArgs e) { DropOver(e, TreeTarget(e)); }; tree.DragDrop += delegate(object o, DragEventArgs e) { DropOn(e, TreeTarget(e)); };
            list.MouseDown += delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Middle) return; int i = list.HitTest(e.Location);
                if (i >= 0 && items[i].IsDir) AddTab(PathOf(items[i]), false, null);
            };
            list.MouseUp += SideButtons; tree.MouseUp += SideButtons;
            list.MouseWheel += delegate(object o, MouseEventArgs e)
            {
                if ((ModifierKeys & Keys.Control) == 0) return;
                int v = (int)View_ + (e.Delta > 0 ? 1 : -1); if (v >= 0 && v <= 4) SetView((ViewMode)v);
                ((HandledMouseEventArgs)e).Handled = true;
            };
            selTimer.Interval = 30; selTimer.Tick += delegate { selTimer.Stop(); SelectionChanged(); };
            searchTimer.Interval = 130; searchTimer.Tick += delegate { searchTimer.Stop(); StartSearch(search.Text.Trim()); };
            pollTimer.Interval = 80; pollTimer.Tick += delegate { PollSearch(); };
            watchTimer.Interval = 180; watchTimer.Tick += delegate { watchTimer.Stop(); Load_(true); };
            redrawTimer.Interval = 30; redrawTimer.Tick += delegate { redrawTimer.Stop(); list.Invalidate(); };
            iconWorker = new LifoWorker<Entry>("icons", 1, 400, delegate(Entry e)
            {
                int i = Icons.ForPath(e.Full ?? Fs.Join(e.Dir, e.Name)); if (i >= 0) { e.Icon = i; SoonRedraw(); }
            });
            iconWorker.Dropped = delegate(Entry e) { e.Icon = -1; };
            sizeWorker = new LifoWorker<Entry>("sizes", 2, 5000, delegate(Entry e)
            {
                int g = sizeGen; long s = Fs.FolderSize(Fs.Join(e.Dir, e.Name), delegate { return g != sizeGen; });
                if (s >= 0) { e.Size = s; e.SizeText = null; SoonRedraw(); }
            });
            tree.BeforeExpand += delegate(object o, TreeViewCancelEventArgs e) { FillNode(e.Node); };
            tree.AfterExpand += delegate(object o, TreeViewEventArgs e) { foreach (TreeNode n in e.Node.Nodes) TreeIcon(n); };
            tree.NodeMouseClick += delegate(object o, TreeNodeMouseClickEventArgs e)
            {
                string p = (string)e.Node.Tag; if (p == null) return;
                if (e.Button == MouseButtons.Left && tree.HitTest(e.Location).Location != TreeViewHitTestLocations.PlusMinus) { if (p.StartsWith("shell:")) Launch("explorer.exe", p, null); else Go(p); }
                else if (e.Button == MouseButtons.Middle && !p.StartsWith("shell:")) AddTab(p, false, null);
                else if (e.Button == MouseButtons.Right && !p.StartsWith("shell:")) TreeMenu(p, tree.PointToScreen(e.Location));
            };
            tree.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter && tree.SelectedNode != null) { var p = tree.SelectedNode.Tag as string; if (p != null && !p.StartsWith("shell:")) Go(p); e.Handled = e.SuppressKeyPress = true; } };
        }
        void SideButtons(object o, MouseEventArgs e) { if (e.Button == MouseButtons.XButton1) Do(Cmd.Back, null, Rectangle.Empty); else if (e.Button == MouseButtons.XButton2) Do(Cmd.Forward, null, Rectangle.Empty); }

        void UI(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
        int redrawAsked;
        void SoonRedraw() { if (Interlocked.Exchange(ref redrawAsked, 1) == 0) UI(delegate { redrawAsked = 0; if (!redrawTimer.Enabled) redrawTimer.Start(); }); }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            list.SetRowHeight(D(26)); tree.ItemHeight = D(28);
            SetupColumns(); ApplyView(); Relayout();
            // the first folder was already being read while the window was created
            LoadJob j = current; int gen = loadGen;
            if (j.Ready.WaitOne(100)) Finish(j, gen, false); else ThreadPool.QueueUserWorkItem(delegate { j.Ready.WaitOne(); UI(delegate { Finish(j, gen, false); }); });
            Program.Mark("folder on screen"); BuildTree(); Program.Mark("tree");
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e); shown = true; Program.Mark("shown"); list.Focus(); ClipboardChanged(); ShellMenu.Warm(Application.ExecutablePath);
            ThreadPool.QueueUserWorkItem(delegate { ReadDrives(); Icons.Warm(); UI(delegate { RefreshTreeDrives(); BuildBars(); Invalidate(); Cue(); list.Invalidate(); }); });
        }
        bool wasActive = true;
        protected override void OnActivated(EventArgs e) { base.OnActivated(e); if (!wasActive && watcher == null && cur != null && cur.Path.Length > 0 && !searching) Load_(true); wasActive = true; }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); wasActive = false; }
        void StopEverything() { StopSearch(); sizeGen++; Watch(null); }

        // ================================================================ tabs
        internal void AddTab(string path, bool activate, string select)
        {
            var t = new Tab { Path = path };
            int at = cur == null ? 0 : tabs.IndexOf(cur) + 1; tabs.Insert(at, t);
            if (activate) { if (select != null) pendingSelect = new List<string> { select }; SwitchTab(t); } else { BuildBars(); Invalidate(); }
        }
        void SaveTabState()
        {
            if (cur == null || !list.IsHandleCreated) return;
            cur.Top = list.TopIndex; cur.Selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (list.SelectedCount < 5000) foreach (int i in list.Selected()) cur.Selected.Add(items[i].Name);
        }
        internal void SwitchTab(Tab t)
        {
            if (t == cur) return;
            SaveTabState(); StopSearch(); cur = t;
            muteSearch = true; search.Text = t.Search; muteSearch = false;
            searching = false; Show_(t.Search.Length == 0);
            if (t.Search.Length > 0) StartSearch(t.Search);
        }
        internal void CloseTab(Tab t)
        {
            if (tabs.Count == 1) { Close(); return; }
            int i = tabs.IndexOf(t); if (i < 0) return;
            closed.Add(t.Path); tabs.RemoveAt(i);
            if (t == cur) { cur = null; SwitchTab(tabs[Math.Min(i, tabs.Count - 1)]); } else { BuildBars(); Invalidate(); }
        }

        // ================================================================ navigation
        internal void Go(string path)
        {
            if (string.Equals(path, cur.Path, StringComparison.OrdinalIgnoreCase) && !searching) { Load_(true); return; }
            if (cur.Path != path) { cur.Back.Add(cur.Path); if (cur.Back.Count > 200) cur.Back.RemoveAt(0); cur.Fwd.Clear(); }
            Jump(path, null);
        }
        void Jump(string path, string selectName)
        {
            StopSearch(); searching = false; cur.Search = ""; muteSearch = true; search.Text = ""; muteSearch = false;
            cur.Path = path; cur.Selected = null; cur.Top = 0; cur.Icon = -1;
            if (selectName != null) pendingSelect = new List<string> { selectName };
            Show_(true);
        }
        void Step(List<string> from, List<string> to)
        {
            if (from.Count == 0) return; string p = from[from.Count - 1], old = cur.Path; from.RemoveAt(from.Count - 1); to.Add(old);
            Jump(p, Fs.Parent(old) == p ? (old.Length <= 3 ? DriveLabel(old) : Fs.Leaf(old)) : null);
        }
        void GoUp()
        {
            if (searching) { ClearSearch(); return; }
            string p = Fs.Parent(cur.Path); if (p == null) return; string old = cur.Path;
            cur.Back.Add(old); cur.Fwd.Clear(); Jump(p, old.Length <= 3 ? DriveLabel(old) : Fs.Leaf(old));
        }

        /// <summary>Show the current tab's folder: from the cache at once if we have it, and always from disk.</summary>
        void Show_(bool load)
        {
            string p = cur.Path; Text = TitleOf(p) + " - Fast Explorer"; sizeGen++; sizeWorker.Clear();
            ViewMode v; View_ = p.Length > 0 && Settings.FolderViews.TryGetValue(p, out v) ? v : Settings.View;
            loadError = null; SetupColumns(); ApplyView();
            List<Entry> c; folderItems = cache.TryGetValue(p, out c) ? c : new List<Entry>();
            Tab t = cur; List<Entry> sorted = null;
            if (c != null) { foreach (Entry x in c) if (x.Size < 0) x.SizeAsked = false; sorted = Sorted(c, new EntryComparer(t.Sort, t.Desc)); }
            if (load) { if (sorted != null) Display(sorted, false); Load_(sorted != null); }
            else Load_(true);
            Watch(p); BuildBars(); Cue(); Invalidate(); SyncTree();
        }

        static List<Entry> Sorted(List<Entry> l, EntryComparer c)
        {
            int i = 1; while (i < l.Count && c.Compare(l[i - 1], l[i]) <= 0) i++;
            if (i >= l.Count) return l; var s = new List<Entry>(l); s.Sort(c); return s;
        }
        sealed class LoadJob { public string Path; public List<Entry> Items; public int Err; public double Ms; public readonly ManualResetEvent Ready = new ManualResetEvent(false); public int Taken; }

        internal void Load_(bool refresh)
        {
            int gen = ++loadGen; var j = new LoadJob { Path = cur.Path }; bool hidden = Settings.Hidden; var cmp = new EntryComparer(cur.Sort, cur.Desc);
            loading = true; current = j;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var sw = Stopwatch.StartNew(); double next = 250;
                try
                {
                    j.Items = j.Path.Length == 0 ? ReadHome() : Fs.List(j.Path, hidden, out j.Err, delegate(List<Entry> sofar)
                    {
                        if (gen != loadGen) return false;
                        if (!refresh && sw.ElapsedMilliseconds > next)
                        {
                            next = sw.ElapsedMilliseconds * 2 + 250; var part = new List<Entry>(sofar); part.Sort(cmp);
                            UI(delegate { if (gen == loadGen && loading) { folderItems = part; Display(part, true); } });
                        }
                        return true;
                    });
                    if (j.Path.Length > 0) j.Items.Sort(cmp);
                }
                catch (Exception x) { j.Items = new List<Entry>(); j.Err = Marshal.GetHRForException(x) & 0xFFFF; }
                j.Ms = sw.Elapsed.TotalMilliseconds; j.Ready.Set();
                UI(delegate { Finish(j, gen, refresh); });
            });
            // most folders are ready within a few ms: wait briefly so they appear in one step, without a flash
            if (!refresh && IsHandleCreated && j.Ready.WaitOne(60)) Finish(j, gen, false);
            else if (!refresh) { list.EmptyText = "Working on it..."; Display(new List<Entry>(), false); }
        }
        void Finish(LoadJob j, int gen, bool refresh)
        {
            if (gen != loadGen || j.Taken++ > 0) return;
            loading = false; loadMs = j.Ms;
            if (j.Err != 0)
            {
                if (refresh && (j.Err == 3 || j.Err == 2 || j.Err == 53 || j.Err == 21))
                { string p = cur.Path; while (!string.IsNullOrEmpty(p) && !Fs.IsFolder(p)) p = Fs.Parent(p); if (p != cur.Path) { cache.Remove(cur.Path); Jump(p ?? "", null); return; } }
                loadError = j.Err == 5 ? "You don't have permission to open this folder." : new System.ComponentModel.Win32Exception(j.Err).Message;
            }
            else loadError = null;
            Remember(j.Path, j.Items);
            if (refresh && Same(folderItems, j.Items)) { if (!searching) { if (items.Count == 0) Display(j.Items, true); FinishPending(); UpdateStatus(); } folderItems = j.Items.Count == 0 ? j.Items : folderItems; return; }
            if (refresh) Carry(folderItems, j.Items);
            folderItems = j.Items;
            if (!searching) Display(j.Items, refresh);
        }
        void Remember(string p, List<Entry> l)
        {
            if (l.Count > 200000) return;
            if (cache.ContainsKey(p)) cacheOrder.Remove(p); cache[p] = l; cacheOrder.Add(p);
            int total = 0; foreach (var x in cache.Values) total += x.Count;
            while (cacheOrder.Count > 1 && (cacheOrder.Count > 100 || total > 400000)) { total -= cache[cacheOrder[0]].Count; cache.Remove(cacheOrder[0]); cacheOrder.RemoveAt(0); }
        }
        bool Same(List<Entry> a, List<Entry> b)
        {
            if (a.Count != b.Count) return false;
            if (a.Count == 0) return items.Count == 0;
            var m = new Dictionary<string, Entry>(a.Count); foreach (Entry e in a) m[e.Name] = e;
            foreach (Entry e in b) { Entry o; if (!m.TryGetValue(e.Name, out o) || o.MTime != e.MTime || o.Attrs != e.Attrs || (!e.IsDir && o.Size != e.Size) || o.Free != e.Free) return false; }
            return true;
        }
        static void Carry(List<Entry> old, List<Entry> now)
        {
            var m = new Dictionary<string, Entry>(old.Count); foreach (Entry e in old) m[e.Name] = e;
            foreach (Entry e in now) { Entry o; if (m.TryGetValue(e.Name, out o) && o.MTime == e.MTime && o.IsDir == e.IsDir) { if (o.Icon >= 0) e.Icon = o.Icon; if (e.IsDir) e.Size = o.Size; } }
        }

        /// <summary>Puts a list on screen. keep: same place, so selection, focus and scroll position stay.</summary>
        void Display(List<Entry> l, bool keep)
        {
            if (!list.IsHandleCreated) { items = l; return; }
            HashSet<string> sel = null; string foc = null; int top = 0; bool byPath = searching;
            if (keep)
            {
                int n = list.SelectedCount; top = list.TopIndex;
                if (n > 0 && n <= 20000) { sel = new HashSet<string>(StringComparer.OrdinalIgnoreCase); foreach (int i in list.Selected()) if (i < items.Count) sel.Add(byPath ? PathOf(items[i]) : items[i].Name); }
                int f = list.FocusedIndex; if (f >= 0 && f < items.Count) foc = byPath ? PathOf(items[f]) : items[f].Name;
            }
            else if (cur.Selected != null) { sel = cur.Selected; top = cur.Top; }
            cur.Selected = null;
            if (list.Editing) list.CancelEdit();
            list.EmptyText = loading && l.Count == 0 ? "Working on it..." : loadError ?? (searching ? (job != null && !job.Done ? "Searching..." : "No items match your search.") : "This folder is empty.");
            list.ClearSelection(); items = l; list.SetCount(l.Count, keep);
            if (!keep) { if (l.Count > 0) { list.Ensure(0); } if (top > 0) list.ScrollTo(top); }
            if (sel != null || foc != null)
                for (int i = 0; i < l.Count; i++)
                {
                    string k = byPath ? PathOf(l[i]) : l[i].Name;
                    if (foc != null && string.Equals(k, foc, StringComparison.OrdinalIgnoreCase)) { list.Focus(i); foc = null; }
                    if (sel != null && sel.Contains(k)) list.Select(i, true);
                }
            FinishPending();
            if (!selTimer.Enabled) selTimer.Start();
            UpdateStatus(); list.Update();
        }
        void FinishPending()
        {
            if (pendingSelect != null && items.Count > 0)
            {
                var want = new HashSet<string>(pendingSelect, StringComparer.OrdinalIgnoreCase); int first = -1, hits = 0;
                for (int i = 0; i < items.Count && hits < want.Count; i++)
                    if (want.Contains(items[i].Name)) { if (first < 0) { first = i; list.ClearSelection(); } list.Select(i, true); hits++; }
                if (first >= 0) { list.Focus(first); list.Ensure(first); }
                if (first >= 0 || !loading) pendingSelect = null;
            }
            if (pendingEdit != null)
                for (int i = 0; i < items.Count; i++)
                    if (string.Equals(items[i].Name, pendingEdit, StringComparison.OrdinalIgnoreCase)) { pendingEdit = null; list.BeginEdit(i); break; }
        }

        // ================================================================ home page
        static readonly string[][] Known = {
            new[] { "Desktop", "B4BFCC3A-DB2C-424C-B029-7FE99A87C641" }, new[] { "Downloads", "374DE290-123F-4565-9164-39C4925E467B" }, new[] { "Documents", "FDD39AD0-238F-46AF-ADB4-6C85480369C7" },
            new[] { "Pictures", "33E28130-4E1E-4676-835A-98395C3BC3BB" }, new[] { "Music", "4BD8D571-6D19-48D3-BE97-422220080E43" }, new[] { "Videos", "18989B1D-99B5-455B-841C-AB7C74E4DDFC" } };
        internal static List<KeyValuePair<string, string>> KnownFolders()
        {
            var r = new List<KeyValuePair<string, string>>();
            foreach (var k in Known)
            {
                var id = new Guid(k[1]); IntPtr p;
                if (Native.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) == 0) { string s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); if (Fs.Exists(s)) r.Add(new KeyValuePair<string, string>(k[0], s)); }
            }
            return r;
        }
        static List<Entry> ReadDrives()
        {
            var r = new List<Entry>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                var e = new Entry { Full = d.Name, Attrs = 0x10, Size = -1 };
                try { if (d.IsReady) { e.Total = d.TotalSize; e.Free = d.AvailableFreeSpace; } } catch { }
                e.Name = Icons.DisplayName(d.Name); lock (driveLabels) driveLabels[d.Name] = e.Name;
                e.Type = new TypeInfo { Name = d.DriveType == DriveType.Fixed ? "Local Disk" : d.DriveType == DriveType.Removable ? "Removable Disk" : d.DriveType == DriveType.Network ? "Network Drive" : d.DriveType == DriveType.CDRom ? "CD Drive" : "Drive", Icon = Icons.Folder.Icon, PerFile = true };
                r.Add(e);
            }
            return r;
        }
        static List<Entry> ReadHome()
        {
            var r = new List<Entry>();
            foreach (var k in KnownFolders()) r.Add(new Entry { Name = k.Key, Full = k.Value, Attrs = 0x10, Size = -1, Type = new TypeInfo { Name = "Folder", Icon = Icons.Folder.Icon, PerFile = true } });
            r.AddRange(ReadDrives()); return r;
        }
        void DrivesChanged() { ThreadPool.QueueUserWorkItem(delegate { ReadDrives(); UI(delegate { RefreshTreeDrives(); if (cur.Path.Length == 0 && !searching) Load_(true); }); }); }

        // ================================================================ tree
        TreeNode pc; readonly Dictionary<string, int> treeIcons = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        TreeNode Node(string text, string path) { return new TreeNode(text) { Tag = path }; }
        internal void BuildTree()
        {
            tree.BeginUpdate(); tree.Nodes.Clear();
            foreach (var k in KnownFolders()) tree.Nodes.Add(Lazy(Node(k.Key, k.Value)));
            foreach (string p in Settings.Pins) if (Fs.Exists(p)) tree.Nodes.Add(Lazy(Node(TitleOf(p), p)));
            string od = Environment.GetEnvironmentVariable("OneDrive"); if (!string.IsNullOrEmpty(od) && Fs.Exists(od)) tree.Nodes.Add(Lazy(Node("OneDrive", od)));
            pc = Node("This PC", ""); tree.Nodes.Add(pc); 
            foreach (string d in Environment.GetLogicalDrives()) pc.Nodes.Add(Lazy(Node(DriveLabel(d), d)));
            tree.Nodes.Add(Node("Network", "shell:NetworkPlacesFolder")); tree.Nodes.Add(Node("Recycle Bin", "shell:RecycleBinFolder"));
            tree.EndUpdate(); pc.Expand();
            foreach (TreeNode n in tree.Nodes) TreeIcon(n);
            SyncTree();
        }
        void RefreshTreeDrives()
        {
            if (pc == null) return; var now = new List<string>(Environment.GetLogicalDrives());
            for (int i = pc.Nodes.Count - 1; i >= 0; i--) { string p = (string)pc.Nodes[i].Tag; if (p == null || !now.Contains(p)) pc.Nodes.RemoveAt(i); else { pc.Nodes[i].Text = DriveLabel(p); now.Remove(p); } }
            foreach (string d in now) { var n = Lazy(Node(DriveLabel(d), d)); pc.Nodes.Add(n); TreeIcon(n); }
        }
        static TreeNode Lazy(TreeNode n) { n.Nodes.Add(new TreeNode("")); return n; }
        void FillNode(TreeNode n)
        {
            if (n == pc) return; string p = (string)n.Tag; int err;
            var l = Fs.List(p, Settings.Hidden, out err, null); l.RemoveAll(delegate(Entry e) { return !e.IsDir; }); l.Sort(new EntryComparer(Col.Name, false));
            tree.BeginUpdate(); n.Nodes.Clear();
            var add = new List<TreeNode>();
            foreach (Entry e in l) { string f = Fs.Join(p, e.Name); var c = Node(e.Name, f); if (Fs.HasSubdir(f, Settings.Hidden)) Lazy(c); add.Add(c); }
            n.Nodes.AddRange(add.ToArray()); tree.EndUpdate();
        }
        void TreeIcon(TreeNode n)
        {
            string p = n.Tag as string; if (p == null) return;
            if (n.Level > (n.Parent == pc ? 1 : 0)) { tree.SetIcon(n, Icons.Folder.Icon); return; }
            int ic; if (treeIcons.TryGetValue(p, out ic)) { tree.SetIcon(n, ic); return; }
            tree.SetIcon(n, Icons.Folder.Icon);
            var t = new Thread(delegate()
            {
                int i = -1; string q = p.Length == 0 ? "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" : p == "shell:RecycleBinFolder" ? "::{645FF040-5081-101B-9F08-00AA002F954E}" : p == "shell:NetworkPlacesFolder" ? "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" : null;
                if (q == null) i = Icons.ForPath(p);
                else { IntPtr pidl; uint a; if (Native.SHParseDisplayName(q, IntPtr.Zero, out pidl, 0, out a) == 0) { var fi = new SHFILEINFO(); if (SHGetFileInfoPidl(pidl, 0, ref fi, Marshal.SizeOf(typeof(SHFILEINFO)), 0x4000 | 1 | 8) != IntPtr.Zero) i = fi.iIcon; Marshal.FreeCoTaskMem(pidl); } }
                if (i >= 0) UI(delegate { treeIcons[p] = i; tree.SetIcon(n, i); });
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")] static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attrs, ref SHFILEINFO i, int cb, uint flags);
        void SyncTree()
        {
            if (pc == null) return; TreeNode hit = null;
            var st = new Stack<TreeNode>(); for (int i = tree.Nodes.Count - 1; i >= 0; i--) st.Push(tree.Nodes[i]);
            while (st.Count > 0 && hit == null) { var n = st.Pop(); if (string.Equals(n.Tag as string, cur.Path, StringComparison.OrdinalIgnoreCase)) hit = n; else if (n.IsExpanded) foreach (TreeNode c in n.Nodes) st.Push(c); }
            tree.SelectedNode = hit;
        }

        // ================================================================ list contents
        string CellText(int i, int sub)
        {
            Entry e = items[i];
            switch (sub == 0 ? Col.Name : cols[sub])
            {
                case Col.Name: if (!Settings.Extensions && !e.IsDir) { int d = e.Name.LastIndexOf('.'); if (d > 0) return e.Name.Substring(0, d); } return e.Name;
                case Col.Date: if (e.DateText == null) e.DateText = Fs.DateText(e.MTime); return e.DateText;
                case Col.Type: return Icons.TypeOf(e).Name;
                case Col.Folder: return e.Dir;
                case Col.Free: return e.Total > 0 ? Fs.SizeText(e.Free) : "";
                case Col.Total: return e.Total > 0 ? Fs.SizeText(e.Total) : "";
                case Col.Size:
                    if (e.SizeText == null) { if (e.Size >= 0) e.SizeText = Fs.SizeText(e.Size); else if (Settings.FolderSizes && e.IsDir && !e.SizeAsked && e.Full == null) { e.SizeAsked = true; if (e.Dir == null) e.Dir = cur.Path; sizeWorker.Add(e); } }
                    return e.SizeText ?? (Settings.FolderSizes && e.IsDir ? "..." : "");
            }
            return "";
        }
        int IconOf(int i)
        {
            Entry e = items[i]; if (e.Icon >= 0) return e.Icon; TypeInfo t = Icons.TypeOf(e);
            if (e.Icon == -1 && (t.PerFile || e.IsDir && (e.Attrs & 5) != 0)) { e.Icon = -2; if (e.Dir == null) e.Dir = cur.Path; iconWorker.Add(e); }
            return t.Icon;
        }
        bool DrawUsage(IntPtr dc, int i, int sub, RECT r)
        {
            Entry e = items[i]; if (sub >= cols.Length || cols[sub] != Col.Used || e.Total <= 0) return false;
            using (Graphics g = Graphics.FromHdc(dc))
            {
                int h = D(8), w = Math.Min(r.R - r.L - D(14), D(180)); if (w < D(20)) return false; int y = (r.T + r.B - h) / 2; double k = 1 - (double)e.Free / e.Total;
                using (var b = new SolidBrush(Theme.Track)) g.FillRectangle(b, r.L + D(6), y, w, h);
                using (var b = new SolidBrush(k > 0.9 ? Color.FromArgb(210, 55, 45) : Theme.Accent)) g.FillRectangle(b, r.L + D(6), y, (int)(w * k), h);
            }
            return true;
        }
        int FindPrefix(string s, int start)
        {
            int n = items.Count;
            for (int k = 0; k < n; k++) { int i = (start + k) % n; if (items[i].Name.StartsWith(s, StringComparison.CurrentCultureIgnoreCase)) return i; }
            return -1;
        }
        static string ColName(Col c) { return c == Col.Date ? "Date modified" : c == Col.Used ? "Used" : c == Col.Free ? "Free space" : c == Col.Total ? "Total size" : c.ToString(); }
        void SaveColumns() { if (list.IsHandleCreated) for (int i = 0; i < cols.Length; i++) Settings.Put("col." + colMode + "." + cols[i], list.ColumnWidth(i)); }
        void SetupColumns()
        {
            if (!list.IsHandleCreated) return;
            string mode = searching ? "search" : cur.Path.Length == 0 ? "home" : "folder";
            if (mode != colMode)
            {
                SaveColumns(); colMode = mode; list.CustomCells = mode == "home";
                cols = mode == "search" ? new[] { Col.Name, Col.Folder, Col.Date, Col.Type, Col.Size } : mode == "home" ? new[] { Col.Name, Col.Type, Col.Used, Col.Free, Col.Total } : new[] { Col.Name, Col.Date, Col.Type, Col.Size };
                var names = new string[cols.Length]; var ws = new int[cols.Length]; var right = new bool[cols.Length];
                for (int i = 0; i < cols.Length; i++)
                {
                    Col c = cols[i]; names[i] = ColName(c); right[i] = c == Col.Size || c == Col.Free || c == Col.Total;
                    ws[i] = Math.Max(D(30), Settings.Int("col." + mode + "." + c, D(c == Col.Name ? 320 : c == Col.Folder ? 280 : c == Col.Used ? 200 : c == Col.Date ? 150 : c == Col.Type ? 170 : 100)));
                }
                list.SetColumns(names, ws, right);
            }
            list.ShowSort(searching && !searchSorted ? -1 : Array.IndexOf(cols, cur.Sort), cur.Desc);
        }
        internal void SortBy(Col c, bool desc)
        {
            if (cur.Path.Length == 0 && !searching) return;
            cur.Sort = c; cur.Desc = desc; searchSorted = true; Cursor.Current = Cursors.WaitCursor;
            var l = new List<Entry>(items); l.Sort(new EntryComparer(c, desc)); SetupColumns(); Display(l, true); if (!searching) { folderItems = l; }
            Cursor.Current = Cursors.Default;
        }
        internal void SetView(ViewMode v)
        {
            View_ = v; Settings.View = cur.Path.Length == 0 ? Settings.View : v;
            if (cur.Path.Length > 0) { Settings.FolderViews[cur.Path] = v; if (Settings.FolderViews.Count > 300) Settings.FolderViews.Clear(); }
            ApplyView(); BuildBars(); Invalidate();
        }
        void ApplyView()
        {
            if (!list.IsHandleCreated) return; int px = View_ == ViewMode.Medium ? D(48) : View_ == ViewMode.Large ? D(96) : D(256);
            if (View_ >= ViewMode.Medium) { if (thumbs == null || thumbs.Px != px) { if (thumbs != null) thumbs.Dispose(); thumbs = new Thumbs(px, SoonRedraw); } }
            else if (thumbs != null) { thumbs.Dispose(); thumbs = null; }
            if (list.Mode != View_ || View_ == ViewMode.List) list.SetMode(View_, px, px + D(View_ == ViewMode.Medium ? 46 : 28), px + D(54), D(260));
            else list.Invalidate();
        }

        void SelectionChanged()
        {
            selCount = list.SelectedCount; BuildBars(); Invalidate(new Rectangle(0, tabsH + navH, ClientSize.Width, cmdH)); UpdateStatus();
            if (Settings.Preview) ShowPreview();
        }
        void ShowPreview()
        {
            if (selCount != 1) { preview.ShowItem(null, null, selCount == 0 ? null : selCount + " items selected"); return; }
            int i = list.Selected()[0]; if (i < items.Count) preview.ShowItem(PathOf(items[i]), items[i], null);
        }
        internal string StatusText;
        void UpdateStatus()
        {
            string s = items.Count.ToString("N0") + (items.Count == 1 ? " item" : " items"), r = "";
            int n = list.IsHandleCreated ? list.SelectedCount : 0;
            if (n > 0)
            {
                long sum = 0; bool dirs = false;
                if (n == items.Count) foreach (Entry e in items) { if (e.Size > 0) sum += e.Size; dirs |= e.IsDir && e.Size < 0; }
                else foreach (int i in list.Selected()) if (i < items.Count) { if (items[i].Size > 0) sum += items[i].Size; dirs |= items[i].IsDir && items[i].Size < 0; }
                s += "   |   " + n.ToString("N0") + " selected" + (sum > 0 ? "   " + Fs.SizeText(sum) + (dirs ? " + folders" : "") : "");
            }
            if (searching && job != null) r = job.Done ? (job.Cancelled ? "Stopped at " + SearchJob.Limit.ToString("N0") + " results" : "Searched " + job.Scanned.ToString("N0") + " items in " + job.Seconds.ToString("0.0") + " s") : "Searching... " + job.Scanned.ToString("N0");
            else if (opsRunning > 0) r = "Working...";
            else if (loadError == null && !loading) r = "Listed in " + (loadMs < 10 ? loadMs.ToString("0.0") : loadMs.ToString("0")) + " ms";
            StatusText = s + " / " + r; SetStatus(s, r);
        }

        // ================================================================ watching for changes
        int watchGen;
        void Watch(string p)
        {
            if (p != null && p == watched) return; watched = p; int g = ++watchGen;
            var old = watcher; watcher = null; if (old != null) ThreadPool.QueueUserWorkItem(delegate { old.Dispose(); });
            if (string.IsNullOrEmpty(p)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    // holding a handle would block "safely remove", so USB drives are re-read on activation instead
                    if (p[1] == ':' && new DriveInfo(p.Substring(0, 2)).DriveType == DriveType.Removable) return;
                    var w = new FileSystemWatcher(p); w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes; w.InternalBufferSize = 32768;
                    FileSystemEventHandler h = delegate { Changed(g); }; w.Created += h; w.Deleted += h; w.Changed += h; w.Renamed += delegate { Changed(g); }; w.Error += delegate { Changed(g); };
                    w.EnableRaisingEvents = true; UI(delegate { if (g == watchGen) watcher = w; else w.Dispose(); });
                }
                catch { }
            });
        }
        int changeAsked;
        void Changed(int g)
        {
            if (g != watchGen || Interlocked.Exchange(ref changeAsked, 1) != 0) return;
            UI(delegate { changeAsked = 0; if (g != watchGen) return; watchTimer.Interval = (int)Math.Max(180, Math.Min(3000, loadMs * 6)); if (!watchTimer.Enabled) watchTimer.Start(); });
        }

        // ================================================================ search
        void SearchChanged() { if (muteSearch) return; searchTimer.Stop(); if (search.TextLength == 0) ClearSearch(); else searchTimer.Start(); BuildBars(); Invalidate(new Rectangle(0, tabsH, ClientSize.Width, navH)); }
        void StopSearch() { searchTimer.Stop(); pollTimer.Stop(); if (job != null) { job.Cancelled = true; job = null; } }
        internal void ClearSearch()
        {
            StopSearch(); muteSearch = true; search.Text = ""; muteSearch = false; if (!searching) return;
            searching = false; cur.Search = ""; cur.Top = 0; cur.Selected = null; Show_(true);
        }
        internal void StartSearch(string text)
        {
            StopSearch(); if (text.Length == 0) { ClearSearch(); return; }
            Query q = Query.Parse(text); if (q.Empty) return;
            searching = true; searchSorted = false; cur.Search = text; loadError = null; SetupColumns(); if (View_ == ViewMode.List) { View_ = ViewMode.Details; ApplyView(); }
            var roots = new List<string>(); var l = new List<Entry>();
            if (cur.Path.Length == 0) { foreach (DriveInfo d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.Fixed) roots.Add(d.Name); }
            else
            {
                roots.Add(cur.Path); bool stale = loading; // folder not read yet: let the walker report it too
                if (!stale) foreach (Entry e in folderItems) if (q.Match(e)) { var c = e.Clone(); c.Dir = cur.Path; l.Add(c); }
                job = new SearchJob(roots, q, Settings.Hidden, stale ? null : cur.Path);
            }
            if (job == null) job = new SearchJob(roots, q, Settings.Hidden, null);
            Display(l, false); pollTimer.Start(); BuildBars(); Invalidate();
        }
        void PollSearch()
        {
            if (job == null) { pollTimer.Stop(); return; }
            bool done = job.Done; var f = job.Take();
            if (f != null) { items.AddRange(f); list.SetCount(items.Count, true); }
            if (done) { pollTimer.Stop(); if (items.Count == 0) { list.EmptyText = "No items match your search."; list.SetCount(0, false); } }
            UpdateStatus();
        }
        void SearchKey(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { ClearSearch(); list.Focus(); }
            else if (e.KeyCode == Keys.Enter) { if (searchTimer.Enabled) { searchTimer.Stop(); StartSearch(search.Text.Trim()); } list.Focus(); if (items.Count > 0) { list.Focus(0); list.Select(0, true); } }
            else if (e.KeyCode == Keys.Down) { list.Focus(); if (items.Count > 0) { list.Focus(0); list.Select(0, true); } }
            else return;
            e.Handled = e.SuppressKeyPress = true;
        }

        // ================================================================ address box
        void EditAddress() { addr.Text = cur.Path; addr.Visible = true; BuildBars(); Relayout(); addr.BringToFront(); addr.Focus(); addr.SelectAll(); }
        void EndAddr() { if (!addr.Visible) return; addr.Visible = false; BuildBars(); Invalidate(); }
        void AddrKey(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { list.Focus(); EndAddr(); }
            else if (e.KeyCode == Keys.Enter) { string t = addr.Text; list.Focus(); EndAddr(); Open(t); }
            else return;
            e.Handled = e.SuppressKeyPress = true;
        }
        /// <summary>Anything typed in the address box: a folder, a file, %VAR%, shell:name, cmd...</summary>
        internal void Open(string t)
        {
            t = Environment.ExpandEnvironmentVariables(t.Trim().Trim('"')); if (t.Length == 0) return;
            if (string.Equals(t, "This PC", StringComparison.OrdinalIgnoreCase)) { Go(""); return; }
            foreach (var k in KnownFolders()) if (string.Equals(k.Key, t, StringComparison.OrdinalIgnoreCase)) { Go(k.Value); return; }
            string dir = cur.Path.Length > 0 ? cur.Path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("::")) { Launch("explorer.exe", t, null); return; }
            string p = Normalize(t, dir);
            if (p != null && Fs.IsFolder(p)) { Go(p); return; }
            if (p != null && Fs.Exists(p)) { Launch(p, null, Fs.Parent(p)); return; }
            if (t.StartsWith(@"\\") && t.TrimEnd('\\').IndexOf('\\', 2) < 0) { Launch("explorer.exe", t, null); return; } // bare server name
            if (t.IndexOf('\\') < 0 && t.IndexOf('/') < 0 && t.IndexOf(':') < 0) { try { Process.Start(new ProcessStartInfo(t) { WorkingDirectory = dir, UseShellExecute = true }); return; } catch { } }
            MessageBox.Show(this, "Windows can't find '" + t + "'. Check the spelling and try again.", "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        internal static string Normalize(string t, string dir)
        {
            try
            {
                t = t.Replace('/', '\\'); if (t.Length == 2 && t[1] == ':') t += "\\";
                string p = Path.GetFullPath(Path.Combine(dir, t)); return p.Length > 3 ? p.TrimEnd('\\') : char.ToUpperInvariant(p[0]) + p.Substring(1);
            }
            catch { return null; }
        }

        // ================================================================ opening
        void Launch(string file, string args, string dir)
        {
            var t = new Thread(delegate()
            {
                try { Process.Start(new ProcessStartInfo(file, args ?? "") { UseShellExecute = true, WorkingDirectory = dir ?? "", ErrorDialog = false }); }
                catch (System.ComponentModel.Win32Exception x)
                {
                    if (x.NativeErrorCode == 1223) return; // cancelled
                    if (x.NativeErrorCode == 1155) { try { Process.Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + file); return; } catch { } }
                    UI(delegate { MessageBox.Show(this, Fs.Leaf(file) + "\n\n" + x.Message, "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning); });
                }
                catch { }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        internal List<Entry> SelectedEntries() { var r = new List<Entry>(); foreach (int i in list.Selected()) if (i < items.Count) r.Add(items[i]); return r; }
        internal List<string> SelectedPaths() { var r = new List<string>(); foreach (Entry e in SelectedEntries()) r.Add(PathOf(e)); return r; }
        internal void OpenSelected(bool newTab)
        {
            var sel = SelectedEntries(); if (sel.Count == 0) return;
            if (sel.Count > 15 && MessageBox.Show(this, "Open " + sel.Count + " items?", "Fast Explorer", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            bool first = true;
            foreach (Entry e in sel)
            {
                string p = PathOf(e), dir = null;
                if (e.IsDir) dir = p; else if (e.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) { string t = Ops.ResolveLink(p); if (!string.IsNullOrEmpty(t) && Fs.IsFolder(t)) dir = t; }
                if (dir == null) Launch(p, null, Fs.Parent(p)); else if (newTab || !first || sel.Count > 1) AddTab(dir, false, null); else Go(dir);
                first = false;
            }
        }

        // ================================================================ file operations
        void Op(OpKind kind, List<string> src, string dest, bool recordUndo)
        {
            if (src.Count == 0) return; string here = cur.Path; opsRunning++; UpdateStatus();
            Ops.Start(IsHandleCreated ? Handle : IntPtr.Zero, kind, src, dest, null, delegate(OpResult r) { UI(delegate { OpDone(r, here, dest, src, recordUndo); }); });
        }
        internal OpResult lastResult;
        void OpDone(OpResult r, string here, string dest, List<string> touched, bool recordUndo)
        {
            opsRunning--; lastResult = r;
            if (recordUndo && r.Undo != null) { undo.Add(r.Undo); if (undo.Count > 50) undo.RemoveAt(0); }
            if (searching) { if (touched != null) { var gone = new HashSet<string>(touched, StringComparer.OrdinalIgnoreCase); var l = new List<Entry>(items); if (l.RemoveAll(delegate(Entry e) { string p = PathOf(e); return gone.Contains(p) && !Fs.Exists(p); }) > 0) Display(l, true); } }
            else if (cur.Path.Length > 0)
            {
                if (r.Created.Count > 0 && r.Created.Count < 5000 && string.Equals(Fs.Parent(r.Created[0]), cur.Path, StringComparison.OrdinalIgnoreCase)) { pendingSelect = new List<string>(); foreach (string c in r.Created) pendingSelect.Add(Fs.Leaf(c)); }
                Load_(true);
            }
            UpdateStatus();
            if (r.Error != null && !r.Aborted && !Ops.Silent) MessageBox.Show(this, r.Error, "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        internal void Undo()
        {
            if (undo.Count == 0) return; UndoStep u = undo[undo.Count - 1]; undo.RemoveAt(undo.Count - 1); opsRunning++; string here = cur.Path;
            Ops.StartUndo(Handle, u, delegate(OpResult r) { UI(delegate { OpDone(r, here, null, null, false); }); });
        }
        internal static DataObject FileData(List<string> paths, bool cutting)
        {
            var d = new DataObject(); var c = new StringCollection(); c.AddRange(paths.ToArray()); d.SetFileDropList(c);
            d.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cutting ? 2 : 5))); return d;
        }
        internal void SetClipboard(bool cutting)
        {
            var paths = SelectedPaths(); if (paths.Count == 0 || cutting && !Editable) return;
            try { Clipboard.SetDataObject(FileData(paths, cutting), true, 5, 50); } catch (ExternalException) { return; }
            cut = new HashSet<string>(cutting ? paths : new List<string>(), StringComparer.OrdinalIgnoreCase); cutSeq = Native.GetClipboardSequenceNumber(); list.Invalidate();
        }
        void ClipboardChanged()
        {
            if (cut.Count > 0 && Native.GetClipboardSequenceNumber() != cutSeq) { cut.Clear(); list.Invalidate(); }
            bool can = false; try { can = Clipboard.ContainsFileDropList() || Clipboard.ContainsData("FileGroupDescriptorW") || Clipboard.ContainsData("Shell IDList Array"); } catch { }
            if (can != canPaste && cur != null) { canPaste = can; BuildBars(); Invalidate(new Rectangle(0, tabsH + navH, ClientSize.Width, cmdH)); }
        }
        internal void Paste(string dest)
        {
            if (string.IsNullOrEmpty(dest)) return;
            try
            {
                if (Clipboard.ContainsFileDropList()) { if (PasteData(Clipboard.GetDataObject(), dest)) { Clipboard.Clear(); cut.Clear(); } return; }
                using (var m = ShellMenu.ForBackground(dest, Handle)) m.Verb("paste", Handle); // files from a zip, a phone, remote desktop...
            }
            catch (Exception x) { MessageBox.Show(this, x.Message, "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        /// <returns>true when it was a cut, which can be pasted only once</returns>
        internal bool PasteData(IDataObject d, string dest)
        {
            var src = new List<string>((string[])d.GetData(DataFormats.FileDrop)); var ms = d.GetData("Preferred DropEffect") as MemoryStream;
            int fx = ms != null && ms.Length >= 1 ? ms.ToArray()[0] : 1; bool move = (fx & 2) != 0 && (fx & 1) == 0;
            if (move) src.RemoveAll(delegate(string s) { return string.Equals(Fs.Parent(s), dest, StringComparison.OrdinalIgnoreCase); });
            Op(move ? OpKind.Move : OpKind.Copy, src, dest, true); return move;
        }
        internal void DeleteSelected(bool forever)
        {
            if (!Editable) return; var p = SelectedPaths(); if (p.Count == 0) return;
            if (forever && !Ops.Silent && MessageBox.Show(this, "Permanently delete " + (p.Count == 1 ? "'" + Fs.Leaf(p[0]) + "'" : p.Count + " items") + "?\n\nThis can't be undone.", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Op(forever ? OpKind.Delete : OpKind.Recycle, p, null, true);
        }
        internal static string Unique(string dir, string stem, string ext)
        {
            string n = stem + ext; for (int i = 2; Fs.Exists(Fs.Join(dir, n)); i++) n = stem + " (" + i + ")" + ext; return n;
        }
        internal void NewFolder()
        {
            if (cur.Path.Length == 0 || searching) return; string n = Unique(cur.Path, "New folder", ""), full = Fs.Join(cur.Path, n);
            if (!Native.CreateDirectoryW(Fs.Long(full), IntPtr.Zero))
            {
                if (Marshal.GetLastWin32Error() != 5) { MessageBox.Show(this, new System.ComponentModel.Win32Exception().Message, "Fast Explorer"); return; }
                string here = cur.Path; opsRunning++; Ops.Start(Handle, OpKind.NewFolder, new List<string>(), here, n, delegate(OpResult r) { UI(delegate { OpDone(r, here, here, null, true); }); }); return;
            }
            Made(full);
        }
        internal void NewFile(string stem, string ext)
        {
            if (cur.Path.Length == 0 || searching) return; string full = Fs.Join(cur.Path, Unique(cur.Path, stem, ext));
            try { using (new FileStream(full, FileMode.CreateNew)) { } } catch (Exception x) { MessageBox.Show(this, x.Message, "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Made(full);
        }
        void Made(string full)
        {
            var u = new UndoStep { Kind = OpKind.NewFolder }; u.Pairs.Add(new Pair(null, full)); undo.Add(u);
            pendingSelect = new List<string> { Fs.Leaf(full) }; pendingEdit = Fs.Leaf(full); Load_(true);
        }
        internal void RenameTo(int index, string text)
        {
            if (index >= items.Count) return; text = text.Trim().TrimEnd('.'); Entry e = items[index];
            if (text.Length == 0) return; if (!Settings.Extensions && !e.IsDir) { int d = e.Name.LastIndexOf('.'); if (d > 0) text += e.Name.Substring(d); }
            if (text == e.Name) return;
            if (text.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0) { MessageBox.Show(this, "A file name can't contain any of these characters:\n\\ / : * ? \" < > |", "Rename", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (!Ops.Silent && !e.IsDir && !string.Equals(Icons.ExtOf(e.Name), Icons.ExtOf(text), StringComparison.OrdinalIgnoreCase) && Icons.ExtOf(e.Name).Length > 1 &&
                MessageBox.Show(this, "If you change a file name extension, the file might become unusable.\n\nChange it anyway?", "Rename", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            var sel = SelectedEntries(); if (sel.Count < 2 || !sel.Contains(e)) sel = new List<Entry> { e }; else { sel.Remove(e); sel.Insert(0, e); }
            var u = new UndoStep { Kind = OpKind.Move, Rename = true }; var select = new List<string>(); int num = 1;
            string stem = text, ext = ""; if (!e.IsDir) { ext = Icons.ExtOf(text); stem = text.Substring(0, text.Length - ext.Length); }
            foreach (Entry x in sel)
            {
                string from = PathOf(x), dir = Fs.Parent(from), name = text;
                if (sel.Count > 1) { string xe = x.IsDir ? "" : Icons.ExtOf(x.Name); do name = stem + " (" + num++ + ")" + xe; while (Fs.Exists(Fs.Join(dir, name)) && !string.Equals(name, x.Name, StringComparison.OrdinalIgnoreCase)); }
                string to = Fs.Join(dir, name);
                if (Native.MoveFileW(Fs.Long(from), Fs.Long(to))) { u.Pairs.Add(new Pair(from, to)); select.Add(name); x.Name = name; x.Type = null; x.Icon = -1; continue; }
                string f2 = from, n2 = name, here = cur.Path; opsRunning++; // conflict, admin rights...: let Windows ask
                Ops.Start(Handle, OpKind.Move, new List<string> { f2 }, dir, n2, delegate(OpResult r) { UI(delegate { if (r.Undo != null) r.Undo.Rename = true; OpDone(r, here, dir, null, true); }); });
            }
            if (u.Pairs.Count > 0) undo.Add(u);
            if (!searching) { pendingSelect = select; Load_(true); } else list.Invalidate();
        }

        // ================================================================ drag and drop
        bool dragging;
        void DragOut()
        {
            var p = SelectedPaths(); if (p.Count == 0) return; var d = new DataObject(); var c = new StringCollection(); c.AddRange(p.ToArray()); d.SetFileDropList(c);
            dragging = true; try { list.DoDragDrop(d, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); } finally { dragging = false; list.SetDrop(-1); }
        }
        string DropTarget(DragEventArgs e, bool mark)
        {
            int i = list.HitTest(list.PointToClient(new Point(e.X, e.Y))); bool dir = i >= 0 && i < items.Count && items[i].IsDir; if (mark) list.SetDrop(dir ? i : -1);
            return dir ? PathOf(items[i]) : searching || cur.Path.Length == 0 ? null : cur.Path;
        }
        string TreeTarget(DragEventArgs e) { TreeNode n = tree.GetNodeAt(tree.PointToClient(new Point(e.X, e.Y))); string p = n == null ? null : n.Tag as string; return string.IsNullOrEmpty(p) || p.StartsWith("shell:") ? null : p; }
        internal static DragDropEffects Effect(int keys, List<string> src, string dest)
        {
            if (dest == null || src.Count == 0) return DragDropEffects.None;
            foreach (string s in src) if (string.Equals(s, dest, StringComparison.OrdinalIgnoreCase) || (dest + "\\").StartsWith(s.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return DragDropEffects.None;
            bool same = string.Equals(Fs.Parent(src[0]), dest, StringComparison.OrdinalIgnoreCase);
            if ((keys & 8) != 0) return DragDropEffects.Copy; if (same) return DragDropEffects.None; if ((keys & 4) != 0) return DragDropEffects.Move;
            return string.Equals(Path.GetPathRoot(src[0]), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase) ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        static List<string> Dropped(DragEventArgs e) { var a = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null; return a == null ? new List<string>() : new List<string>(a); }
        void DropOver(DragEventArgs e, string target) { var x = Effect(e.KeyState, Dropped(e), target); e.Effect = x & e.AllowedEffect; }
        void DropOn(DragEventArgs e, string target)
        {
            var src = Dropped(e); var x = Effect(e.KeyState, src, target) & e.AllowedEffect; e.Effect = DragDropEffects.None; // we do the move ourselves, the source must not delete
            if (x == DragDropEffects.Move) Op(OpKind.Move, src, target, true); else if (x == DragDropEffects.Copy) Op(OpKind.Copy, src, target, true);
        }

        // ================================================================ commands and keys
        internal void Do(Cmd c, object tag, Rectangle r)
        {
            switch (c)
            {
                case Cmd.Back: Step(cur.Back, cur.Fwd); break;
                case Cmd.Forward: Step(cur.Fwd, cur.Back); break;
                case Cmd.Up: GoUp(); break;
                case Cmd.Refresh: if (searching) StartSearch(cur.Search); else { cache.Remove(cur.Path); Load_(true); } break;
                case Cmd.NewTab: AddTab("", true, null); break;
                case Cmd.CloseTab: CloseTab((Tab)tag); break;
                case Cmd.Crumb: Go(((KeyValuePair<string, string>)tag).Value); break;
                case Cmd.CrumbDrop: CrumbMenu(tag, r); break;
                case Cmd.Cut: SetClipboard(true); break;
                case Cmd.Copy: SetClipboard(false); break;
                case Cmd.Paste: Paste(cur.Path); break;
                case Cmd.Rename: Rename(); break;
                case Cmd.Delete: DeleteSelected(false); break;
                case Cmd.New: Popup(NewItems(), r); break;
                case Cmd.Sort: Popup(SortItems(), r); break;
                case Cmd.View: Popup(ViewItems(), r); break;
                case Cmd.More: Popup(MoreItems(), r); break;
                case Cmd.AsDetails: SetView(ViewMode.Details); break;
                case Cmd.AsIcons: SetView(ViewMode.Large); break;
                case Cmd.ClearSearch: ClearSearch(); list.Focus(); break;
                case Cmd.Preview: Settings.Preview = !Settings.Preview; Relayout(); if (Settings.Preview) ShowPreview(); break;
            }
        }
        internal void Rename() { int f = list.FocusedIndex; var s = list.Selected(); if (s.Count == 0) return; list.BeginEdit(s.Contains(f) ? f : s[0]); }
        void NextTab(int d) { int i = tabs.IndexOf(cur); SwitchTab(tabs[(i + d + tabs.Count) % tabs.Count]); }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (list.Editing) return false;
            bool typing = addr.Focused || search.Focused, tr = tree.Focused; Rectangle no = Rectangle.Empty;
            switch (k)
            {
                case Keys.Control | Keys.T: AddTab("", true, null); return true;
                case Keys.Control | Keys.W: case Keys.Control | Keys.F4: CloseTab(cur); return true;
                case Keys.Control | Keys.Tab: NextTab(1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab: NextTab(-1); return true;
                case Keys.Control | Keys.Shift | Keys.T: if (closed.Count > 0) { string p = closed[closed.Count - 1]; closed.RemoveAt(closed.Count - 1); AddTab(p, true, null); } return true;
                case Keys.Control | Keys.N: Launch(Application.ExecutablePath, "\"" + cur.Path.TrimEnd('\\') + (cur.Path.Length == 3 ? "\\." : "") + "\"", null); return true;
                case Keys.Control | Keys.L: case Keys.Alt | Keys.D: case Keys.F4: EditAddress(); return true;
                case Keys.Control | Keys.F: case Keys.Control | Keys.E: case Keys.F3: search.Focus(); search.SelectAll(); return true;
                case Keys.Alt | Keys.Left: Do(Cmd.Back, null, no); return true;
                case Keys.Alt | Keys.Right: Do(Cmd.Forward, null, no); return true;
                case Keys.Alt | Keys.Up: GoUp(); return true;
                case Keys.F5: case Keys.Control | Keys.R: Do(Cmd.Refresh, null, no); return true;
                case Keys.Alt | Keys.P: Do(Cmd.Preview, null, no); return true;
                case Keys.Control | Keys.H: ToggleHidden(); return true;
                case Keys.Control | Keys.Shift | Keys.N: NewFolder(); return true;
                case Keys.Tab: if (tr) search.Focus(); else if (search.Focused) list.Focus(); else tree.Focus(); return true;
                case Keys.Shift | Keys.Tab: if (tr) list.Focus(); else if (search.Focused) tree.Focus(); else search.Focus(); return true;
            }
            if (typing || tr) return base.ProcessCmdKey(ref m, k);
            switch (k)
            {
                case Keys.Back: Do(Cmd.Back, null, no); return true;
                case Keys.Escape: if (cut.Count > 0) { try { Clipboard.Clear(); } catch { } cut.Clear(); list.Invalidate(); } else if (searching) ClearSearch(); else list.ClearSelection(); return true;
                case Keys.F2: if (Editable) Rename(); return true;
                case Keys.Delete: case Keys.Control | Keys.D: DeleteSelected(false); return true;
                case Keys.Shift | Keys.Delete: DeleteSelected(true); return true;
                case Keys.Control | Keys.A: list.SelectAll(); return true;
                case Keys.Control | Keys.C: SetClipboard(false); return true;
                case Keys.Control | Keys.X: SetClipboard(true); return true;
                case Keys.Control | Keys.V: if (!searching) Paste(cur.Path); return true;
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.Enter: OpenSelected(true); return true;
                case Keys.Alt | Keys.Enter: Properties(); return true;
                case Keys.Control | Keys.Shift | Keys.C: CopyPaths(); return true;
                case Keys.Control | Keys.Shift | Keys.D1: SetView(ViewMode.Huge); return true;
                case Keys.Control | Keys.Shift | Keys.D2: SetView(ViewMode.Large); return true;
                case Keys.Control | Keys.Shift | Keys.D3: SetView(ViewMode.Medium); return true;
                case Keys.Control | Keys.Shift | Keys.D5: SetView(ViewMode.List); return true;
                case Keys.Control | Keys.Shift | Keys.D6: SetView(ViewMode.Details); return true;
            }
            return base.ProcessCmdKey(ref m, k);
        }
        internal void ToggleHidden() { Settings.Hidden = !Settings.Hidden; cache.Clear(); cacheOrder.Clear(); if (searching) StartSearch(cur.Search); else Load_(true); if (pc != null) BuildTree(); }
        void CopyPaths() { var p = SelectedPaths(); if (p.Count == 0 && cur.Path.Length > 0) p.Add(cur.Path); if (p.Count == 0) return; for (int i = 0; i < p.Count; i++) p[i] = "\"" + p[i] + "\""; try { Clipboard.SetText(string.Join("\r\n", p.ToArray())); } catch { } }
        void Properties()
        {
            var p = SelectedPaths(); if (p.Count == 0) { if (cur.Path.Length > 0) Native.SHObjectProperties(Handle, 2, cur.Path, null); return; }
            if (p.Count == 1) Native.SHObjectProperties(Handle, 2, p[0], null); else using (var m = ShellMenu.ForItems(p)) if (m != null) m.Verb("properties", Handle);
        }
        void Terminal() { string d = cur.Path.Length > 0 ? cur.Path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); try { Process.Start(new ProcessStartInfo("wt.exe", "-d \"" + d.TrimEnd('\\') + (d.Length == 3 ? "\\." : "") + "\"") { UseShellExecute = true }); } catch { Launch("powershell.exe", null, d); } }

        // ================================================================ menus
        static MenuItem MI(string t, bool check, Action a) { var m = new MenuItem(t, delegate { a(); }); m.Checked = check; m.RadioCheck = false; return m; }
        void Popup(MenuItem[] it, Rectangle r) { using (var m = new ContextMenu(it)) m.Show(this, new Point(r.X, r.Bottom + D(2))); }
        MenuItem[] NewItems()
        {
            return new[] { MI("&Folder\tCtrl+Shift+N", false, NewFolder), MI("-", false, null), MI("&Text document", false, delegate { NewFile("New Text Document", ".txt"); }), MI("&Markdown file", false, delegate { NewFile("New File", ".md"); }), MI("&Empty file", false, delegate { NewFile("New File", ""); }) };
        }
        MenuItem[] SortItems()
        {
            var l = new List<MenuItem>(); foreach (Col c in searching ? new[] { Col.Name, Col.Folder, Col.Date, Col.Type, Col.Size } : new[] { Col.Name, Col.Date, Col.Type, Col.Size }) { Col k = c; l.Add(MI(ColName(k), cur.Sort == k, delegate { SortBy(k, cur.Desc); })); }
            l.Add(MI("-", false, null)); l.Add(MI("&Ascending", !cur.Desc, delegate { SortBy(cur.Sort, false); })); l.Add(MI("&Descending", cur.Desc, delegate { SortBy(cur.Sort, true); })); return l.ToArray();
        }
        MenuItem[] ViewItems()
        {
            Func<string, ViewMode, MenuItem> v = delegate(string s, ViewMode m) { return MI(s, View_ == m, delegate { SetView(m); }); };
            return new[] { v("E&xtra large icons\tCtrl+Shift+1", ViewMode.Huge), v("La&rge icons\tCtrl+Shift+2", ViewMode.Large), v("&Medium icons\tCtrl+Shift+3", ViewMode.Medium), v("&List\tCtrl+Shift+5", ViewMode.List), v("&Details\tCtrl+Shift+6", ViewMode.Details), MI("-", false, null),
                MI("&Preview pane\tAlt+P", Settings.Preview, delegate { Do(Cmd.Preview, null, Rectangle.Empty); }), MI("&Hidden items\tCtrl+H", Settings.Hidden, ToggleHidden),
                MI("File name &extensions", Settings.Extensions, delegate { Settings.Extensions = !Settings.Extensions; list.Invalidate(); }),
                MI("&Thumbnails in icon views", Settings.Thumbnails, delegate { Settings.Thumbnails = !Settings.Thumbnails; if (thumbs != null) { thumbs.Dispose(); thumbs = null; } ApplyView(); }),
                MI("Folder &sizes", Settings.FolderSizes, delegate { Settings.FolderSizes = !Settings.FolderSizes; sizeGen++; foreach (Entry e in items) if (e.IsDir) e.SizeAsked = false; list.Invalidate(); }) };
        }
        MenuItem[] MoreItems()
        {
            Func<string, string, MenuItem> th = delegate(string s, string n) { return MI(s, Settings.ThemeName == n, delegate { Settings.ThemeName = n; Theme.Set(n == "dark" || n == "auto" && Theme.SystemDark()); ApplyColors(); }); };
            var u = MI(undo.Count > 0 ? undo[undo.Count - 1].Text + "\tCtrl+Z" : "Undo\tCtrl+Z", false, Undo); u.Enabled = undo.Count > 0;
            bool f = cur.Path.Length > 0; bool pinned = Settings.Pins.Contains(cur.Path);
            var pin = MI(pinned ? "Un&pin this folder from the sidebar" : "&Pin this folder to the sidebar", false, delegate { if (pinned) Settings.Pins.Remove(cur.Path); else Settings.Pins.Add(cur.Path); BuildTree(); }); pin.Enabled = f;
            return new[] { u, MI("-", false, null), MI("Select &all\tCtrl+A", false, list.SelectAll), MI("&Invert selection", false, delegate { var s = new HashSet<int>(list.Selected()); list.SelectAll(); foreach (int i in s) list.Select(i, false); }), MI("&Copy path\tCtrl+Shift+C", false, CopyPaths), MI("-", false, null),
                pin, MI("Open &terminal here", false, Terminal), MI("Open in &Windows Explorer", false, delegate { Launch("explorer.exe", f ? "\"" + cur.Path + "\"" : "shell:MyComputerFolder", null); }), MI("P&roperties\tAlt+Enter", false, Properties), MI("-", false, null),
                new MenuItem("T&heme", new[] { th("Use &system setting", "auto"), th("&Light", "light"), th("&Dark", "dark") }), MI("&Keyboard shortcuts and search tips", false, Help) };
        }
        void Help()
        {
            MessageBox.Show(this, "Ctrl+T / Ctrl+W\tnew / close tab\nCtrl+Tab\t\tnext tab\nCtrl+Shift+T\treopen closed tab\nCtrl+L\t\ttype a path\nCtrl+F\t\tsearch this folder and below\nAlt+Left / Right / Up\tback / forward / up\nF2, Del, Shift+Del\trename, recycle, delete for good\nCtrl+Z\t\tundo\nCtrl+Shift+N\tnew folder\nCtrl+Shift+C\tcopy path\nCtrl+H\t\thidden items\nAlt+P\t\tpreview pane\nCtrl+wheel\tchange view\nMiddle click\topen folder in new tab\n\nSearch examples:\nreport 2026\t\tboth words, any order\n*.pdf   or   ext:pdf,docx\nsize:>100mb   size:<1kb\ndate:today   date:week   date:>2026-01-31\nkind:folder   \"exact phrase\"", "Fast Explorer");
        }
        void TabMenu(Tab t, Point p)
        {
            using (var m = new ContextMenu(new[] { MI("&Close tab", false, delegate { CloseTab(t); }), MI("Close &other tabs", false, delegate { foreach (Tab x in tabs.ToArray()) if (x != t) CloseTab(x); }), MI("&Duplicate tab", false, delegate { AddTab(t.Path, true, null); }) })) m.Show(this, p);
        }
        void CrumbMenu(object tag, Rectangle r)
        {
            var l = new List<MenuItem>(); var parents = tag as List<KeyValuePair<string, string>>;
            if (parents != null) { for (int i = parents.Count - 1; i >= 0; i--) { string p = parents[i].Value; l.Add(MI(parents[i].Key.Replace("&", "&&"), false, delegate { Go(p); })); } }
            else
            {
                string dir = (string)tag; int err; List<Entry> es = dir.Length == 0 ? ReadHome() : Fs.List(dir, Settings.Hidden, out err, null); es.RemoveAll(delegate(Entry e) { return !e.IsDir; }); if (dir.Length > 0) es.Sort(new EntryComparer(Col.Name, false));
                foreach (Entry e in es) { if (l.Count >= 400) break; string p = e.Full ?? Fs.Join(dir, e.Name); var mi = MI(e.Name.Replace("&", "&&"), false, delegate { Go(p); }); mi.DefaultItem = cur.Path.StartsWith(p, StringComparison.OrdinalIgnoreCase) && (cur.Path.Length == p.Length || p.Length == 3 || cur.Path[p.Length] == '\\'); l.Add(mi); }
            }
            if (l.Count == 0) { var none = MI("(no subfolders)", false, null); none.Enabled = false; l.Add(none); }
            Popup(l.ToArray(), r);
        }
        void ShowMenu(Point pt, bool keyboard) { var p = SelectedPaths(); if (p.Count > 0) ItemMenu(p, pt); else if (cur.Path.Length > 0 && !searching) FolderMenu(pt); }

        const uint SEP = 0x800;
        static void Add(IntPtr m, uint id, string t, bool on) { Native.AppendMenuW(m, on ? 0u : 1u, (UIntPtr)id, t); }
        int Track(IntPtr m, ShellMenu s, Point pt) { openMenu = s; try { return Native.TrackPopupMenuEx(m, 0x100 | 0x2, pt.X, pt.Y, Handle, IntPtr.Zero); } finally { openMenu = null; } }

        void ItemMenu(List<string> paths, Point pt)
        {
            IntPtr m = Native.CreatePopupMenu(); ShellMenu s = null;
            try
            {
                bool dir = Fs.IsFolder(paths[0]); bool pinned = Settings.Pins.Contains(paths[0]);
                if (dir) Add(m, 1, "Open in new &tab\tCtrl+Enter", true);
                if (dir && paths.Count == 1) Add(m, 3, pinned ? "Unpin from sidebar" : "Pin to sidebar", true);
                if (searching) Add(m, 4, "Open file &location", true);
                Add(m, 2, "Copy pat&h\tCtrl+Shift+C", true); Native.AppendMenuW(m, SEP, UIntPtr.Zero, null);
                Cursor.Current = Cursors.WaitCursor;
                try { s = ShellMenu.ForItems(paths); if (s != null) s.Fill(m, 0x10 | 0x4 | ((ModifierKeys & Keys.Shift) != 0 ? 0x100u : 0)); } catch { }
                Cursor.Current = Cursors.Default;
                int id = Track(m, s, pt); if (id == 0) return;
                if (id == 1) { foreach (string p in paths) if (Fs.IsFolder(p)) AddTab(p, false, null); return; }
                if (id == 2) { CopyPaths(); return; }
                if (id == 3) { if (pinned) Settings.Pins.Remove(paths[0]); else Settings.Pins.Add(paths[0]); BuildTree(); return; }
                if (id == 4) { string f = paths[0]; cur.Back.Add(cur.Path); cur.Fwd.Clear(); Jump(Fs.Parent(f), Fs.Leaf(f)); return; }
                switch (s.Verb(id).ToLowerInvariant())
                {
                    case "rename": if (Editable) BeginInvoke((Action)Rename); return;
                    case "delete": DeleteSelected((ModifierKeys & Keys.Shift) != 0); return;
                    case "cut": SetClipboard(true); return;
                    case "copy": SetClipboard(false); return;
                    case "paste": Paste(paths[0]); return;
                    case "open": case "explore": OpenSelected(false); return;
                }
                s.Invoke(id, Handle, cur.Path.Length > 0 ? cur.Path : Fs.Parent(paths[0]), new POINT(pt.X, pt.Y));
            }
            catch (COMException) { }
            finally { Native.DestroyMenu(m); if (s != null) s.Dispose(); }
        }
        void FolderMenu(Point pt)
        {
            IntPtr m = Native.CreatePopupMenu(); ShellMenu s = null;
            try
            {
                Add(m, 1, "New &folder\tCtrl+Shift+N", true); Add(m, 2, "R&efresh\tF5", true); Add(m, 3, "&Paste\tCtrl+V", canPaste); Add(m, 4, undo.Count > 0 ? undo[undo.Count - 1].Text + "\tCtrl+Z" : "Undo\tCtrl+Z", undo.Count > 0);
                Add(m, 5, "Open &terminal here", true); Native.AppendMenuW(m, SEP, UIntPtr.Zero, null);
                try { s = ShellMenu.ForBackground(cur.Path, Handle); s.Fill(m, 0); } catch { }
                int id = Track(m, s, pt);
                switch (id) { case 0: return; case 1: NewFolder(); return; case 2: Do(Cmd.Refresh, null, Rectangle.Empty); return; case 3: Paste(cur.Path); return; case 4: Undo(); return; case 5: Terminal(); return; }
                if (s.Verb(id).ToLowerInvariant() == "paste") { Paste(cur.Path); return; }
                s.Invoke(id, Handle, cur.Path, new POINT(pt.X, pt.Y));
            }
            catch (COMException) { }
            finally { Native.DestroyMenu(m); if (s != null) s.Dispose(); }
        }
        void TreeMenu(string path, Point pt)
        {
            bool pinned = Settings.Pins.Contains(path); var l = new List<MenuItem> { MI("&Open", false, delegate { Go(path); }), MI("Open in new &tab", false, delegate { AddTab(path, false, null); }) };
            if (path.Length > 0) { l.Add(MI(pinned ? "Unpin from sidebar" : "Pin to sidebar", false, delegate { if (pinned) Settings.Pins.Remove(path); else Settings.Pins.Add(path); BuildTree(); })); l.Add(MI("&Copy path", false, delegate { try { Clipboard.SetText(path); } catch { } })); l.Add(MI("P&roperties", false, delegate { Native.SHObjectProperties(Handle, 2, path, null); })); }
            using (var m = new ContextMenu(l.ToArray())) m.Show(this, PointToClient(pt));
        }
    }
}
