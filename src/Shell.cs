using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FastExplorer
{
    sealed class TypeInfo { public string Name; public int Icon; public bool PerFile; }

    /// <summary>System icons and type names, looked up once per extension.</summary>
    static class Icons
    {
        public static IntPtr Small; // shared system image list, never destroyed
        public static int LinkOverlay;
        static readonly ConcurrentDictionary<string, TypeInfo> cache = new ConcurrentDictionary<string, TypeInfo>(StringComparer.OrdinalIgnoreCase);
        static TypeInfo folder;
        static readonly HashSet<string> perFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".scr", ".msc", ".appref-ms", ".cpl" };

        public static TypeInfo Folder { get { if (folder == null) folder = Query("folder", 0x10); return folder; } }

        static TypeInfo Query(string name, uint attrs)
        {
            var fi = new SHFILEINFO();
            IntPtr l = Native.SHGetFileInfoW(name, attrs, ref fi, Marshal.SizeOf(typeof(SHFILEINFO)), 0x10 | 0x4000 | 0x1 | 0x400);
            if (l != IntPtr.Zero && Small == IntPtr.Zero) Small = l;
            return new TypeInfo { Name = string.IsNullOrEmpty(fi.type) ? "File" : fi.type, Icon = fi.iIcon };
        }
        public static string ExtOf(string name) { int i = name.LastIndexOf('.'); return i < 0 ? "" : name.Substring(i); }

        public static TypeInfo TypeOf(Entry e)
        {
            if (e.Type != null) return e.Type;
            TypeInfo t;
            if (e.IsDir) t = Folder;
            else
            {
                string x = ExtOf(e.Name);
                if (!cache.TryGetValue(x, out t))
                {
                    t = Query("x" + x, 0x80); t.PerFile = perFile.Contains(x);
                    cache[x] = t;
                }
            }
            e.Type = t;
            return t;
        }
        /// <summary>Real icon of one particular file (slow: touches the file). Call from a background STA thread.</summary>
        public static int ForPath(string path)
        {
            var fi = new SHFILEINFO();
            IntPtr l = Native.SHGetFileInfoW(path, 0, ref fi, Marshal.SizeOf(typeof(SHFILEINFO)), 0x4000 | 0x1);
            return l == IntPtr.Zero ? -1 : fi.iIcon;
        }
        public static string DisplayName(string path)
        {
            var fi = new SHFILEINFO();
            Native.SHGetFileInfoW(path, 0, ref fi, Marshal.SizeOf(typeof(SHFILEINFO)), 0x200 | 0x400);
            return string.IsNullOrEmpty(fi.display) ? path : fi.display;
        }
        public static void Warm()
        {
            var f = Folder;
            foreach (string x in new[] { ".txt", ".pdf", ".jpg", ".png", ".zip", ".docx", ".xlsx", ".exe", ".dll", ".mp4", ".mp3", ".html", ".json", ".js", ".lnk", "" })
                TypeOf(new Entry { Name = "x" + x, Attrs = 0x80 });
            int o = Native.SHGetIconOverlayIndexW(null, 0x0FFFFFFF); // IDO_SHGIOI_LINK
            LinkOverlay = o > 0 ? o : 0;
        }
    }

    /// <summary>Background STA worker that serves the newest request first (what the user is looking at now).</summary>
    sealed class LifoWorker<T>
    {
        readonly LinkedList<T> q = new LinkedList<T>(); readonly Action<T> work; readonly int cap;
        public LifoWorker(string name, int threads, int cap, Action<T> work)
        {
            this.work = work; this.cap = cap;
            for (int i = 0; i < threads; i++)
            {
                var t = new Thread(Loop); t.IsBackground = true; t.Name = name; t.Priority = ThreadPriority.BelowNormal;
                t.SetApartmentState(ApartmentState.STA); t.Start();
            }
        }
        public Action<T> Dropped;
        public void Add(T item)
        {
            T drop = default(T); bool d = false;
            lock (q) { q.AddLast(item); if (q.Count > cap) { drop = q.First.Value; q.RemoveFirst(); d = true; } Monitor.Pulse(q); }
            if (d && Dropped != null) Dropped(drop);
        }
        public void Clear() { lock (q) q.Clear(); }
        void Loop()
        {
            while (true)
            {
                T item;
                lock (q) { while (q.Count == 0) Monitor.Wait(q); item = q.Last.Value; q.RemoveLast(); }
                try { work(item); } catch { }
            }
        }
    }

    sealed class Thumb { public IntPtr Bmp; public int W, H; public LinkedListNode<string> Node; }

    /// <summary>Thumbnails / large icons through the Windows thumbnail cache, kept in a small LRU.</summary>
    sealed class Thumbs : IDisposable
    {
        public readonly int Px; readonly int cap; readonly Action changed;
        readonly Dictionary<string, Thumb> map = new Dictionary<string, Thumb>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> lru = new LinkedList<string>();
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly LifoWorker<string[]> worker;
        bool dead;

        public Thumbs(int px, Action changed)
        {
            Px = px; this.changed = changed;
            cap = Math.Max(120, Math.Min(800, 80 * 1024 * 1024 / (px * px * 4)));
            worker = new LifoWorker<string[]>("thumbs", 3, 200, Load);
            worker.Dropped = delegate(string[] r) { lock (map) asked.Remove(r[0]); };
        }
        static IntPtr Fetch(string path, int px, int flags)
        {
            Guid iid = typeof(IShellItemImageFactory).GUID; object o;
            Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o);
            IntPtr h; int hr = ((IShellItemImageFactory)o).GetImage(new SIZE { W = px, H = px }, flags, out h);
            Marshal.ReleaseComObject(o);
            return hr == 0 ? h : IntPtr.Zero;
        }
        /// <summary>Real thumbnail if there is one (also when Windows is set to "always show icons"), otherwise the icon.</summary>
        static IntPtr Best(string path, int px)
        {
            IntPtr h = IntPtr.Zero; try { h = Fetch(path, px, 8); } catch { }
            return h != IntPtr.Zero ? h : Fetch(path, px, 0);
        }
        void Load(string[] r)
        {
            IntPtr h = IntPtr.Zero;
            try { h = r[2] == "i" || !Settings.Thumbnails ? Fetch(r[1], Px, 4) : Fetch(r[1], Px, 8); } catch { }
            Thumb t = h != IntPtr.Zero ? Normalize(h) : null;
            if (t == null) try { t = One(r[1], Px); } catch { }
            if (t == null) t = new Thumb();
            lock (map)
            {
                asked.Remove(r[0]);
                if (dead || map.ContainsKey(r[0])) { if (t.Bmp != IntPtr.Zero) Native.DeleteObject(t.Bmp); return; }
                t.Node = lru.AddLast(r[0]); map[r[0]] = t;
                while (map.Count > cap)
                {
                    string k = lru.First.Value; lru.RemoveFirst();
                    if (map[k].Bmp != IntPtr.Zero) Native.DeleteObject(map[k].Bmp);
                    map.Remove(k);
                }
            }
            changed();
        }
        /// <summary>Copies to a 32-bit premultiplied DIB; pictures without an alpha channel are made opaque.</summary>
        public static unsafe Thumb Normalize(IntPtr h)
        {
            BITMAP b; Native.GetObjectW(h, Marshal.SizeOf(typeof(BITMAP)), out b);
            var bi = new BITMAPINFOHEADER(); bi.size = 40; bi.w = b.w; bi.h = -b.h; bi.planes = 1; bi.bpp = 32;
            IntPtr bits, dc = Native.CreateCompatibleDC(IntPtr.Zero);
            IntPtr dib = Native.CreateDIBSection(dc, &bi, 0, out bits, IntPtr.Zero, 0);
            if (dib != IntPtr.Zero)
            {
                Native.GetDIBits(dc, h, 0, (uint)b.h, (void*)bits, &bi, 0);
                uint* p = (uint*)bits; int n = b.w * b.h; bool alpha = false;
                if (b.bpp == 32) for (int i = 0; i < n; i++) if (p[i] >> 24 != 0) { alpha = true; break; }
                if (!alpha) for (int i = 0; i < n; i++) p[i] |= 0xFF000000;
                else
                {
                    // Windows returns either kind; a colour brighter than its alpha can only be non-premultiplied
                    bool straight = false;
                    for (int i = 0; i < n && !straight; i++) { uint c = p[i], a = c >> 24; straight = (c & 0xFF) > a || (c >> 8 & 0xFF) > a || (c >> 16 & 0xFF) > a; }
                    if (straight) for (int i = 0; i < n; i++)
                    {
                        uint c = p[i], a = c >> 24;
                        p[i] = a << 24 | ((c >> 16 & 0xFF) * a / 255) << 16 | ((c >> 8 & 0xFF) * a / 255) << 8 | (c & 0xFF) * a / 255;
                    }
                }
            }
            Native.DeleteDC(dc); Native.DeleteObject(h);
            return new Thumb { Bmp = dib, W = b.w, H = b.h };
        }
        Thumb Get(string key, string path, bool iconOnly)
        {
            Thumb t;
            if (map.TryGetValue(key, out t)) { lru.Remove(t.Node); lru.AddLast(t.Node); return t.Bmp == IntPtr.Zero ? null : t; }
            if (asked.Add(key)) worker.Add(new[] { key, path, iconOnly ? "i" : "t" });
            return null;
        }
        public void Draw(IntPtr hdc, RECT rc, Entry e, string path, bool ghost)
        {
            lock (map)
            {
                string ext = e.IsDir ? "\\dir" : Icons.ExtOf(e.Name);
                Thumb t = Get(path + "|" + e.MTime, path, false);
                if (t == null) t = Get("*" + ext, path, true);
                if (t == null) return;
                int bw = rc.R - rc.L, bh = rc.B - rc.T;
                double k = Math.Min(1.0, Math.Min((double)Px / t.W, (double)Px / t.H));
                int w = (int)(t.W * k), h = (int)(t.H * k);
                Blend(hdc, t, rc.L + (bw - w) / 2, rc.T + (bh - h) / 2, w, h, ghost ? (byte)120 : (byte)255);
            }
        }
        public static void Blend(IntPtr hdc, Thumb t, int x, int y, int w, int h, byte alpha)
        {
            IntPtr dc = Native.CreateCompatibleDC(hdc), old = Native.SelectObject(dc, t.Bmp);
            Native.AlphaBlend(hdc, x, y, w, h, dc, 0, 0, t.W, t.H, new BLEND { op = 0, flags = 0, alpha = alpha, format = 1 });
            Native.SelectObject(dc, old); Native.DeleteDC(dc);
        }
        static Thumb Picture(string path, int px)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var img = System.Drawing.Image.FromStream(f, false, false))
            {
                foreach (var p in img.PropertyItems) if (p.Id == 0x112) // camera orientation
                    img.RotateFlip(p.Value[0] == 3 ? System.Drawing.RotateFlipType.Rotate180FlipNone : p.Value[0] == 6 ? System.Drawing.RotateFlipType.Rotate90FlipNone : p.Value[0] == 8 ? System.Drawing.RotateFlipType.Rotate270FlipNone : System.Drawing.RotateFlipType.RotateNoneFlipNone);
                double k = Math.Min(1.0, Math.Min((double)px / img.Width, (double)px / img.Height));
                using (var b = new System.Drawing.Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)), System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(img, 0, 0, b.Width, b.Height); }
                    return Normalize(b.GetHbitmap(System.Drawing.Color.FromArgb(0)));
                }
            }
        }
        public static Thumb One(string path, int px)
        {
            switch (Icons.ExtOf(path).ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".bmp": case ".gif": case ".tif": case ".tiff":
                    try { return Picture(path, px); } catch { } break;
            }
            IntPtr h = Best(path, px);
            return h == IntPtr.Zero ? null : Normalize(h);
        }
        public void Dispose()
        {
            worker.Clear();
            lock (map) { dead = true; foreach (var t in map.Values) if (t.Bmp != IntPtr.Zero) Native.DeleteObject(t.Bmp); map.Clear(); lru.Clear(); }
        }
    }

    enum OpKind { Copy, Move, Recycle, Delete, NewFolder, Restore }

    sealed class Pair { public string From, To; public Pair(string f, string t) { From = f; To = t; } }

    sealed class UndoStep
    {
        public OpKind Kind; public bool Rename;
        public List<Pair> Pairs = new List<Pair>();     // From = original place, To = where it is now
        public string Text
        {
            get
            {
                int n = Pairs.Count;
                string w = Rename ? "rename" : Kind == OpKind.Copy ? "copy" : Kind == OpKind.Move ? "move" : Kind == OpKind.Recycle ? "delete" : "new item";
                return "Undo " + w + (n > 1 ? " (" + n + " items)" : "");
            }
        }
    }

    sealed class OpResult { public bool Ok, Aborted; public string Error; public List<string> Created = new List<string>(); public UndoStep Undo; }

    /// <summary>File operations through IFileOperation: the normal Windows progress, conflict and admin prompts.</summary>
    static class Ops
    {
        public static bool Silent; // tests only
        const uint ALLOWUNDO = 0x40, NOCONFIRM = 0x10, NOMKDIR = 0x200, RENAME = 0x8, SILENT = 0x4, NOERR = 0x400, NUKEWARN = 0x4000, ELEVATE = 0x40000, RECYCLE = 0x80000;

        public static IShellItem Item(string path)
        {
            Guid iid = typeof(IShellItem).GUID; object o;
            Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o);
            return (IShellItem)o;
        }
        static string PathOf(IShellItem i)
        {
            if (i == null) return null;
            IntPtr p;
            try { i.GetDisplayName(0x80058000, out p); } catch { return null; }
            string s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); return s;
        }

        sealed class Sink : IFileOperationProgressSink
        {
            public OpKind Kind; public HashSet<string> Top = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Existed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public OpResult R; public UndoStep U = new UndoStep();
            void Made(IShellItem src, int hr, IShellItem made)
            {
                if (hr < 0) return;
                string s = PathOf(src), d = PathOf(made);
                if (d == null || (s != null && Top.Count > 0 && !Top.Contains(s))) return;
                R.Created.Add(d);
                if (!Existed.Contains(d)) U.Pairs.Add(new Pair(s, d)); // merged/overwritten targets are not undoable
            }
            public int StartOperations() { return 0; }
            public int FinishOperations(int hr) { return 0; }
            public int PreRenameItem(uint f, IShellItem i, string n) { return 0; }
            public int PostRenameItem(uint f, IShellItem i, string n, int hr, IShellItem c) { return 0; }
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) { return 0; }
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int hr, IShellItem c)
            {
                if (hr >= 0 && c != null)
                {
                    // the source item may already describe the new place, so take the original from the order of arrival
                    string to = PathOf(c), src = PathOf(i);
                    if (src == null || !Top.Contains(src)) src = Pending(to);
                    if (to == null || src == null) return 0;
                    Top.Remove(src); R.Created.Add(to);
                    if (!Existed.Contains(to)) U.Pairs.Add(new Pair(src, to));
                }
                return 0;
            }
            string Pending(string to)
            {
                if (to == null) return null;
                foreach (string s in Top) if (string.Equals(Fs.Leaf(s), Fs.Leaf(to), StringComparison.OrdinalIgnoreCase)) return s;
                return null;
            }
            public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) { return 0; }
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int hr, IShellItem c) { Made(i, hr, c); return 0; }
            public int PreDeleteItem(uint f, IShellItem i) { return 0; }
            public int PostDeleteItem(uint f, IShellItem i, int hr, IShellItem c)
            {
                string from = PathOf(i), bin = PathOf(c); // c is the item inside the Recycle Bin, null when it was erased for good
                if (hr >= 0 && bin != null && from != null && Top.Contains(from)) U.Pairs.Add(new Pair(from, bin));
                return 0;
            }
            public int PreNewItem(uint f, IShellItem d, string n) { return 0; }
            public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int hr, IShellItem c) { Made(null, hr, c); return 0; }
            public int UpdateProgress(uint t, uint d) { return 0; }
            public int ResetTimer() { return 0; }
            public int PauseTimer() { return 0; }
            public int ResumeTimer() { return 0; }
        }

        /// <summary>Runs on its own STA thread; done is called on that thread.</summary>
        public static void Start(IntPtr owner, OpKind kind, List<string> src, string dest, string newName, Action<OpResult> done)
        {
            var t = new Thread(delegate() { OpResult r; try { r = Run(owner, kind, src, dest, newName); } catch (Exception x) { r = new OpResult { Error = x.Message }; } done(r); });
            t.SetApartmentState(ApartmentState.STA); t.Name = "fileop"; t.Start(); // foreground: closing the window does not cut a copy short
        }

        public static OpResult Run(IntPtr owner, OpKind kind, List<string> src, string dest, string newName)
        {
            var r = new OpResult();
            var op = (IFileOperation)new FileOperationClass();
            var sink = new Sink { Kind = kind, R = r }; sink.U.Kind = kind;
            uint flags = NOMKDIR | ELEVATE;
            if (kind == OpKind.Recycle) flags |= ALLOWUNDO | RECYCLE | NUKEWARN;
            if (kind == OpKind.Delete) flags |= NOCONFIRM; // the caller has asked already
            bool sameDir = kind == OpKind.Copy && src.Count > 0 && string.Equals(Fs.Parent(src[0]), dest, StringComparison.OrdinalIgnoreCase);
            if (sameDir) flags |= RENAME;
            if (Silent) flags |= NOCONFIRM | SILENT | NOERR;
            op.SetOperationFlags(flags);
            if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
            IShellItem d = dest != null ? Item(dest) : null;
            if (kind == OpKind.NewFolder) op.NewItem(d, 0x10, newName, null, sink);
            else
            {
                foreach (string s in src)
                {
                    IShellItem it;
                    try { it = Item(s); } catch (Exception x) { r.Error = Fs.Leaf(s) + ": " + x.Message; continue; }
                    sink.Top.Add(s);
                    if (dest != null) { string target = Fs.Join(dest, newName ?? Fs.Leaf(s)); if (Fs.Exists(target)) sink.Existed.Add(target); }
                    if (kind == OpKind.Copy) op.CopyItem(it, d, newName, sink);
                    else if (kind == OpKind.Move) op.MoveItem(it, d, newName, sink);
                    else op.DeleteItem(it, sink);
                }
            }
            int hr = 0;
            if (kind == OpKind.NewFolder || sink.Top.Count > 0) hr = op.PerformOperations();
            bool ab = false; try { op.GetAnyOperationsAborted(out ab); } catch { }
            r.Aborted = ab; r.Ok = hr >= 0 && !ab && r.Error == null;
            if (hr < 0 && !ab && r.Error == null) r.Error = new System.ComponentModel.Win32Exception(hr).Message;
            if (sink.U.Pairs.Count > 0) r.Undo = sink.U;
            Marshal.ReleaseComObject(op);
            return r;
        }

        public static void StartUndo(IntPtr owner, UndoStep u, Action<OpResult> done)
        {
            var t = new Thread(delegate() { OpResult r; try { r = Undo(owner, u); } catch (Exception x) { r = new OpResult { Error = x.Message }; } r.Undo = null; done(r); });
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        public static OpResult Undo(IntPtr owner, UndoStep u)
        {
            var all = new OpResult { Ok = true };
            if (u.Kind == OpKind.Recycle)
            {
                foreach (Pair p in u.Pairs)
                {
                    if (!Fs.Exists(p.To)) { all.Ok = false; all.Error = "'" + Fs.Leaf(p.From) + "' is no longer in the Recycle Bin."; continue; }
                    string parent = Fs.Parent(p.From); if (!Fs.IsFolder(parent)) Directory.CreateDirectory(parent);
                    if (Fs.Exists(p.From) || !Native.MoveFileW(Fs.Long(p.To), Fs.Long(p.From)))
                    {
                        var r = Run(owner, OpKind.Move, new List<string> { p.To }, parent, Fs.Leaf(p.From)); // name taken meanwhile: Windows asks
                        if (!r.Ok || Fs.Exists(p.To)) { all.Ok = false; all.Error = r.Error; all.Aborted = r.Aborted; if (r.Aborted) break; continue; }
                    }
                    all.Created.Add(p.From);
                    // $Rxxxx is the content, $Ixxxx the bin's record of it: without content the record is useless
                    string leaf = Fs.Leaf(p.To); if (leaf.StartsWith("$R", StringComparison.Ordinal)) try { File.Delete(Fs.Join(Fs.Parent(p.To), "$I" + leaf.Substring(2))); } catch { }
                }
                return all;
            }
            if (u.Kind == OpKind.Move)
            {
                for (int i = u.Pairs.Count - 1; i >= 0; i--)
                {
                    Pair p = u.Pairs[i];
                    if (u.Rename && !Fs.Exists(p.From) && Native.MoveFileW(Fs.Long(p.To), Fs.Long(p.From))) { all.Created.Add(p.From); continue; }
                    var r = Run(owner, OpKind.Move, new List<string> { p.To }, Fs.Parent(p.From), Fs.Leaf(p.From));
                    all.Created.AddRange(r.Created);
                    if (!r.Ok) { all.Ok = false; all.Error = r.Error; all.Aborted = r.Aborted; if (r.Aborted) break; }
                }
                return all;
            }
            var made = new List<string>(); foreach (Pair p in u.Pairs) made.Add(p.To);
            return Run(owner, OpKind.Recycle, made, null, null); // undoing a copy/new item sends it to the Recycle Bin
        }

        public static string ResolveLink(string lnk)
        {
            object o = new ShellLinkClass();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(lnk, 0);
                var sb = new StringBuilder(1024); ((IShellLinkW)o).GetPath(sb, 1024, IntPtr.Zero, 0);
                return sb.ToString();
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(o); }
        }
    }

    /// <summary>The real Windows context menu, with whatever other programs have added to it.</summary>
    sealed class ShellMenu : IDisposable
    {
        public static Guid SFUIObject = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5"), SFObject = new Guid("3981e224-f559-11d3-8e3a-00c04f6837d5");
        IContextMenu cm; IContextMenu2 cm2; IContextMenu3 cm3; readonly List<IntPtr> pidls = new List<IntPtr>();
        public const uint First = 1000, Last = 0x7FFF;

        public static ShellMenu ForItems(List<string> paths)
        {
            var m = new ShellMenu();
            foreach (string p in paths) { IntPtr id; uint a; if (Native.SHParseDisplayName(p, IntPtr.Zero, out id, 0, out a) == 0) m.pidls.Add(id); }
            if (m.pidls.Count == 0) return null;
            IShellItemArray arr; if (Native.SHCreateShellItemArrayFromIDLists((uint)m.pidls.Count, m.pidls.ToArray(), out arr) < 0) return null;
            Guid iid = typeof(IContextMenu).GUID; object o;
            arr.BindToHandler(IntPtr.Zero, ref SFUIObject, ref iid, out o);
            m.Set(o); return m;
        }
        public static ShellMenu ForBackground(string folder, IntPtr hwnd)
        {
            var m = new ShellMenu(); IShellItem it = Ops.Item(folder);
            Guid sf = typeof(IShellFolder).GUID, iid = typeof(IContextMenu).GUID; object f, o;
            it.BindToHandler(IntPtr.Zero, ref SFObject, ref sf, out f);
            ((IShellFolder)f).CreateViewObject(hwnd, ref iid, out o);
            m.Set(o); return m;
        }
        void Set(object o) { cm = (IContextMenu)o; cm2 = o as IContextMenu2; cm3 = o as IContextMenu3; }
        public void Fill(IntPtr menu, uint flags) { cm.QueryContextMenu(menu, (uint)Native.GetMenuItemCount(menu), First, Last, flags); }
        public string Verb(int id)
        {
            IntPtr b = Marshal.AllocCoTaskMem(1024);
            try { Marshal.WriteInt16(b, 0); return cm.GetCommandString((IntPtr)(id - First), 4, IntPtr.Zero, b, 512) == 0 ? Marshal.PtrToStringUni(b) : ""; }
            catch { return ""; }
            finally { Marshal.FreeCoTaskMem(b); }
        }
        public void Invoke(int id, IntPtr hwnd, string dir, POINT pt)
        {
            var ci = new CMINVOKE(); ci.cbSize = Marshal.SizeOf(typeof(CMINVOKE));
            ci.fMask = 0x4000 | 0x20000000; // UNICODE | PTINVOKE
            ci.hwnd = hwnd; ci.lpVerb = ci.lpVerbW = (IntPtr)(id - First); ci.nShow = 1; ci.pt = pt;
            IntPtr a = Marshal.StringToHGlobalAnsi(dir), w = Marshal.StringToHGlobalUni(dir);
            ci.lpDirectory = a; ci.lpDirectoryW = w;
            cm.InvokeCommand(ref ci);
            Marshal.FreeHGlobal(a); Marshal.FreeHGlobal(w);
        }
        public static int InvokeVerb(IContextMenu cm, string verb, IntPtr hwnd)
        {
            IntPtr m = Native.CreatePopupMenu(); cm.QueryContextMenu(m, 0, First, Last, 0);
            var ci = new CMINVOKE(); ci.cbSize = Marshal.SizeOf(typeof(CMINVOKE)); ci.fMask = 0x4000 | (Ops.Silent ? 0x400u : 0); ci.hwnd = hwnd; ci.nShow = 1;
            ci.lpVerb = Marshal.StringToHGlobalAnsi(verb); ci.lpVerbW = Marshal.StringToHGlobalUni(verb);
            int hr = cm.InvokeCommand(ref ci);
            Marshal.FreeHGlobal(ci.lpVerb); Marshal.FreeHGlobal(ci.lpVerbW); Native.DestroyMenu(m);
            return hr;
        }
        /// <summary>Loads the menu add-ins of other programs ahead of time, so the first right click is quick.</summary>
        public static void Warm(string file)
        {
            var t = new Thread(delegate()
            {
                try { Thread.Sleep(700); foreach (string p in new[] { file, Fs.Parent(file) }) using (var m = ForItems(new List<string> { p })) { IntPtr h = Native.CreatePopupMenu(); m.Fill(h, 0x10); Native.DestroyMenu(h); } } catch { }
            });
            t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        public int Verb(string verb, IntPtr hwnd) { return InvokeVerb(cm, verb, hwnd); }
        public bool Handle(int msg, IntPtr w, IntPtr l, ref IntPtr result)
        {
            if (cm3 != null) { IntPtr r; if (cm3.HandleMenuMsg2((uint)msg, w, l, out r) == 0) { result = r; return true; } }
            else if (cm2 != null && cm2.HandleMenuMsg((uint)msg, w, l) == 0) { result = IntPtr.Zero; return true; }
            return false;
        }
        public void Dispose() { foreach (IntPtr p in pidls) Marshal.FreeCoTaskMem(p); pidls.Clear(); if (cm != null) Marshal.ReleaseComObject(cm); cm = null; cm2 = null; cm3 = null; }
    }
}
