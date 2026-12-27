using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FastExplorer
{
    sealed class Entry
    {
        public string Name;         // display/file name
        public string Dir;          // containing folder; null = the folder being shown
        public string Full;         // explicit full path (drives, known folders)
        public long Size;           // -1 = not known (folders)
        public long MTime;
        public uint Attrs;
        public int Icon = -1;       // -1 not asked, -2 asked, >=0 system image list index
        public TypeInfo Type;
        public string DateText, SizeText;
        public long Total, Free;    // drives only
        public bool SizeAsked;
        public bool IsDir { get { return (Attrs & 0x10) != 0; } }
        public bool IsHidden { get { return (Attrs & 0x2) != 0; } }
        public bool IsDrive { get { return Full != null && Full.Length == 3; } }
        public Entry Clone() { return (Entry)MemberwiseClone(); }
    }

    static unsafe class Fs
    {
        public static readonly IntPtr Bad = new IntPtr(-1);

        public static string Long(string p)
        {
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }
        public static string Join(string dir, string name)
        {
            return dir.Length > 0 && dir[dir.Length - 1] == '\\' ? dir + name : dir + "\\" + name;
        }
        public static bool Exists(string p) { return Native.GetFileAttributesW(Long(p)) != 0xFFFFFFFF; }
        public static bool IsFolder(string p) { uint a = Native.GetFileAttributesW(Long(p)); return a != 0xFFFFFFFF && (a & 0x10) != 0; }
        public static string Parent(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            if (p.Length <= 3) return "";
            int i = p.LastIndexOf('\\');
            if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int share = p.IndexOf('\\', 2);
                if (share < 0 || i <= share) return "";
                return p.Substring(0, i);
            }
            if (i < 0) return "";
            return i == 2 ? p.Substring(0, 3) : p.Substring(0, i);
        }
        public static string Leaf(string p)
        {
            if (p.Length <= 3) return p;
            return p.Substring(p.LastIndexOf('\\') + 1);
        }
        public static bool IsLink(FindData* d) { return (d->Attrs & 0x400) != 0 && (d->Tag == 0xA0000003 || d->Tag == 0xA000000C); }
        static bool Dots(char* n) { return n[0] == '.' && (n[1] == 0 || (n[1] == '.' && n[2] == 0)); }

        public static IntPtr First(string dir, FindData* d)
        {
            // FindExInfoBasic (no 8.3 names) + FIND_FIRST_EX_LARGE_FETCH
            return Native.FindFirstFileExW(Join(Long(dir), "*"), 1, d, 0, IntPtr.Zero, 2);
        }
        public static bool Skip(FindData* d) { return Dots(d->Name); }
        public static int NameLen(char* n) { int i = 0; while (n[i] != 0) i++; return i; }

        /// <summary>Reads a folder. progress (optional) is called now and then with what has been read so far; return false from it to stop.</summary>
        public static List<Entry> List(string dir, bool hidden, out int err, Func<List<Entry>, bool> progress)
        {
            var res = new List<Entry>(256);
            err = 0;
            FindData d;
            IntPtr h = First(dir, &d);
            if (h == Bad)
            {
                err = Marshal.GetLastWin32Error();
                if (err == 2) err = Exists(dir) ? 0 : 3; // an empty drive root has no "." entry
                return res;
            }
            int n = 0;
            try
            {
                do
                {
                    if (!Dots(d.Name) && (hidden || (d.Attrs & 2) == 0))
                    {
                        var e = new Entry();
                        e.Name = new string(d.Name);
                        e.Attrs = d.Attrs;
                        e.MTime = d.MTime;
                        e.Size = (d.Attrs & 0x10) != 0 ? -1 : ((long)d.SizeHigh << 32) | d.SizeLow;
                        res.Add(e);
                    }
                    if ((++n & 127) == 0 && progress != null && !progress(res)) break;
                } while (Native.FindNextFileW(h, &d));
            }
            finally { Native.FindClose(h); }
            return res;
        }

        public static bool HasSubdir(string dir, bool hidden)
        {
            FindData d; IntPtr h = First(dir, &d);
            if (h == Bad) return false;
            try { do { if ((d.Attrs & 0x10) != 0 && !Dots(d.Name) && (hidden || (d.Attrs & 2) == 0)) return true; } while (Native.FindNextFileW(h, &d)); }
            finally { Native.FindClose(h); }
            return false;
        }

        public static long FolderSize(string root, Func<bool> cancelled)
        {
            long total = 0; var st = new Stack<string>(); st.Push(root); FindData d;
            while (st.Count > 0)
            {
                if (cancelled()) return -1;
                string dir = st.Pop(); IntPtr h = First(dir, &d);
                if (h == Bad) continue;
                do
                {
                    if ((d.Attrs & 0x10) != 0) { if (!Dots(d.Name) && !IsLink(&d)) st.Push(Join(dir, new string(d.Name))); }
                    else total += ((long)d.SizeHigh << 32) | d.SizeLow;
                } while (Native.FindNextFileW(h, &d));
                Native.FindClose(h);
            }
            return total;
        }

        static readonly string[] Units = { "bytes", "KB", "MB", "GB", "TB", "PB" };
        public static string SizeText(long s)
        {
            if (s < 0) return "";
            if (s < 1024) return s + (s == 1 ? " byte" : " bytes");
            double v = s; int u = 0;
            while (v >= 1024 && u < 5) { v /= 1024; u++; }
            if (v >= 999.5 && u < 5) { v /= 1024; u++; }
            return v.ToString(v < 10 ? "0.##" : v < 100 ? "0.#" : "0") + " " + Units[u];
        }
        public static string DateText(long t)
        {
            if (t <= 0) return "";
            try { return DateTime.FromFileTime(t).ToString("g"); } catch { return ""; }
        }
    }

    enum Col { Name, Date, Type, Size, Folder, Used, Free, Total }

    sealed class EntryComparer : IComparer<Entry>
    {
        readonly Col col; readonly int dir;
        public EntryComparer(Col c, bool desc) { col = c; dir = desc ? -1 : 1; }
        public int Compare(Entry a, Entry b)
        {
            if (ReferenceEquals(a, b)) return 0;
            bool da = a.IsDir, db = b.IsDir;
            if (da != db) return da ? -1 : 1;
            int c = 0;
            switch (col)
            {
                case Col.Date: c = a.MTime.CompareTo(b.MTime); break;
                case Col.Size: c = a.Size.CompareTo(b.Size); break;
                case Col.Type: c = string.Compare(Icons.TypeOf(a).Name, Icons.TypeOf(b).Name, StringComparison.CurrentCultureIgnoreCase); break;
                case Col.Folder: c = Natural.Compare(a.Dir ?? "", b.Dir ?? ""); break;
                case Col.Free: c = a.Free.CompareTo(b.Free); break;
                case Col.Used: c = (a.Total - a.Free).CompareTo(b.Total - b.Free); break;
                case Col.Total: c = a.Total.CompareTo(b.Total); break;
            }
            if (c != 0) return c * dir;
            c = Natural.Compare(a.Name, b.Name);
            return col == Col.Name ? c * dir : c;
        }
    }

    /// <summary>Explorer-style ordering: punctuation, then numbers by value, then letters ignoring case.</summary>
    static class Natural
    {
        static readonly int[] W = Build();
        static int[] Build()
        {
            var w = new int[65536];
            for (int i = 0; i < 65536; i++)
            {
                char c = (char)i;
                if (i < 128)
                {
                    if (c >= '0' && c <= '9') w[i] = (0x100 + c) << 8;
                    else if (c >= 'a' && c <= 'z') w[i] = (0x200 + c - 32) << 8;
                    else if (c >= 'A' && c <= 'Z') w[i] = (0x200 + c) << 8;
                    else w[i] = (i + 1) << 8;
                }
                else w[i] = (0x1000 + char.ToUpperInvariant(c)) << 8;
            }
            w['_'] = w['-'] - 1; // as Windows does
            for (int i = 0xC0; i < 0x250; i++) // accented Latin letters sort right after their base letter
            {
                char u = char.ToUpperInvariant((char)i);
                string s = u.ToString().Normalize(System.Text.NormalizationForm.FormD);
                if (s.Length > 1 && s[0] < 128) w[i] = w[s[0]] | (u & 0xFF);
            }
            return w;
        }
        static bool Dig(char c) { return c >= '0' && c <= '9'; }
        public static int Compare(string a, string b)
        {
            int i = 0, j = 0, la = a.Length, lb = b.Length, tie = 0;
            while (i < la && j < lb)
            {
                char c = a[i], d = b[j];
                if (Dig(c) && Dig(d))
                {
                    int zi = i, zj = j;
                    while (i < la && a[i] == '0') i++;
                    while (j < lb && b[j] == '0') j++;
                    int si = i, sj = j;
                    while (i < la && Dig(a[i])) i++;
                    while (j < lb && Dig(b[j])) j++;
                    int r = (i - si) - (j - sj);
                    if (r != 0) return r;
                    for (int k = 0; k < i - si; k++) { r = a[si + k] - b[sj + k]; if (r != 0) return r; }
                    if (tie == 0) tie = (sj - zj) - (si - zi);
                    continue;
                }
                if (c != d) { int r = W[c] - W[d]; if (r != 0) return r; }
                i++; j++;
            }
            int left = (la - i) - (lb - j);
            if (left != 0) return left;
            return tie != 0 ? tie : string.CompareOrdinal(a, b);
        }
    }

    /// <summary>Search text: words (all must match), *wild?cards, "exact phrase", ext:pdf,docx  size:>10mb  date:week  kind:folder|file</summary>
    sealed unsafe class Query
    {
        static char[] up;
        static char[] Up { get { if (up == null) { var u = new char[65536]; for (int i = 0; i < 65536; i++) u[i] = char.ToUpperInvariant((char)i); up = u; } return up; } }
        readonly List<char[]> terms = new List<char[]>();
        readonly List<char[]> wild = new List<char[]>();
        List<char[]> exts;
        long minSize = -1, maxSize = long.MaxValue, minDate = 0, maxDate = long.MaxValue;
        int kind; // 1 = folders, 2 = files
        public bool Empty = true;
        readonly char[] U = Up;

        static char[] Upper(string s) { return s.ToUpperInvariant().ToCharArray(); }

        public static Query Parse(string text)
        {
            var q = new Query(); int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && text[i] == ' ') i++;
                if (i >= text.Length) break;
                if (text[i] == '"')
                {
                    int e = text.IndexOf('"', i + 1); if (e < 0) e = text.Length;
                    if (e > i + 1) { q.terms.Add(Upper(text.Substring(i + 1, e - i - 1))); q.Empty = false; }
                    i = e + 1; continue;
                }
                int s = text.IndexOf(' ', i); if (s < 0) s = text.Length;
                string t = text.Substring(i, s - i); i = s;
                if (!q.Special(t))
                {
                    if (t.IndexOf('*') >= 0 || t.IndexOf('?') >= 0) q.wild.Add(Upper(t)); else q.terms.Add(Upper(t));
                }
                q.Empty = false;
            }
            return q;
        }
        bool Special(string t)
        {
            int c = t.IndexOf(':'); if (c <= 0) return false;
            string k = t.Substring(0, c).ToLowerInvariant(), v = t.Substring(c + 1).ToLowerInvariant();
            switch (k)
            {
                case "ext":
                    if (exts == null) exts = new List<char[]>();
                    foreach (string x in v.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)) exts.Add(Upper("." + x.TrimStart('.', '*')));
                    return true;
                case "kind": case "type": kind = v.StartsWith("fo") || v.StartsWith("dir") ? 1 : v.StartsWith("fi") ? 2 : 0; return true;
                case "size":
                    {
                        bool lt = v.StartsWith("<"); long n = ParseSize(v.TrimStart('<', '>', '='));
                        if (n >= 0) { if (lt) maxSize = n; else minSize = n; }
                        if (kind == 0) kind = 2;
                        return true;
                    }
                case "date":
                    {
                        DateTime now = DateTime.Now, d;
                        if (v == "today") minDate = now.Date.ToFileTime();
                        else if (v == "yesterday") { minDate = now.Date.AddDays(-1).ToFileTime(); maxDate = now.Date.ToFileTime(); }
                        else if (v == "week") minDate = now.AddDays(-7).ToFileTime();
                        else if (v == "month") minDate = now.AddMonths(-1).ToFileTime();
                        else if (v == "year") minDate = now.AddYears(-1).ToFileTime();
                        else if (DateTime.TryParse(v.TrimStart('<', '>', '='), CultureInfo.CurrentCulture, DateTimeStyles.None, out d) && d.Year > 1601)
                        {
                            if (v.StartsWith("<")) maxDate = d.ToFileTime();
                            else { minDate = d.ToFileTime(); if (!v.StartsWith(">")) maxDate = d.AddDays(1).ToFileTime(); }
                        }
                        return true;
                    }
            }
            return false;
        }
        static long ParseSize(string s)
        {
            int i = 0; while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
            double n; if (!double.TryParse(s.Substring(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return -1;
            string u = s.Substring(i).Trim();
            long m = u.StartsWith("k") ? 1L << 10 : u.StartsWith("m") ? 1L << 20 : u.StartsWith("g") ? 1L << 30 : u.StartsWith("t") ? 1L << 40 : 1;
            return (long)(n * m);
        }
        public bool Match(Entry e) { fixed (char* p = e.Name) return Match(p, e.Name.Length, e.Attrs, e.Size, e.MTime); }
        public bool Match(char* s, int n, uint attrs, long size, long mtime)
        {
            bool dir = (attrs & 0x10) != 0;
            if (kind == 1 && !dir || kind == 2 && dir) return false;
            if (!dir && (size < minSize || size > maxSize)) return false;
            if (mtime < minDate || mtime > maxDate) return false;
            for (int i = 0; i < terms.Count; i++) if (!Contains(s, n, terms[i])) return false;
            for (int i = 0; i < wild.Count; i++) if (!Wild(s, n, wild[i])) return false;
            if (exts != null)
            {
                if (dir) return false;
                bool ok = false;
                foreach (char[] x in exts) if (n >= x.Length && At(s + n - x.Length, x)) { ok = true; break; }
                if (!ok) return false;
            }
            return true;
        }
        bool At(char* s, char[] t) { for (int k = 0; k < t.Length; k++) if (U[s[k]] != t[k]) return false; return true; }
        bool Contains(char* s, int n, char[] t)
        {
            char f = t[0]; int last = n - t.Length;
            for (int i = 0; i <= last; i++) if (U[s[i]] == f && At(s + i, t)) return true;
            return false;
        }
        bool Wild(char* s, int n, char[] p)
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (i < n)
            {
                if (j < p.Length && p[j] == '*') { star = j++; mark = i; }
                else if (j < p.Length && (p[j] == '?' || p[j] == U[s[i]])) { i++; j++; }
                else if (star >= 0) { j = star + 1; i = ++mark; }
                else return false;
            }
            while (j < p.Length && p[j] == '*') j++;
            return j == p.Length;
        }
    }

    /// <summary>Walks folder trees on several threads and hands over matches as they are found.</summary>
    sealed unsafe class SearchJob
    {
        public const int Limit = 200000;
        readonly Stack<string> todo = new Stack<string>();
        readonly Query q; readonly bool hidden; readonly string skipRoot;
        readonly object gate = new object(), outGate = new object();
        List<Entry> found = new List<Entry>();
        int idle, total; readonly int workers;
        public volatile bool Cancelled, Done;
        public long Scanned; public readonly Stopwatch Clock = Stopwatch.StartNew(); public double Seconds;

        /// <param name="skipRoot">Files directly in this folder are not reported (they are already on screen).</param>
        public SearchJob(IEnumerable<string> roots, Query q, bool hidden, string skipRoot)
        {
            this.q = q; this.hidden = hidden; this.skipRoot = skipRoot;
            foreach (string r in roots) todo.Push(r);
            workers = Math.Max(2, Math.Min(8, Environment.ProcessorCount));
            for (int i = 0; i < workers; i++) { var t = new Thread(Work); t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Start(); }
        }
        public List<Entry> Take()
        {
            lock (outGate) { if (found.Count == 0) return null; var f = found; found = new List<Entry>(); return f; }
        }
        void Work()
        {
            var subs = new List<string>(); var hits = new List<Entry>(); FindData d;
            while (true)
            {
                string dir;
                lock (gate)
                {
                    while (todo.Count == 0)
                    {
                        idle++;
                        if (idle == workers || Done) { if (!Done) { Seconds = Clock.Elapsed.TotalSeconds; Done = true; } Monitor.PulseAll(gate); return; }
                        Monitor.Wait(gate);
                        if (Done) return;
                        idle--;
                    }
                    if (Cancelled) { Done = true; Monitor.PulseAll(gate); return; }
                    dir = todo.Pop();
                }
                IntPtr h = Fs.First(dir, &d);
                if (h == Fs.Bad) continue;
                bool report = dir != skipRoot; int n = 0;
                do
                {
                    if (Fs.Skip(&d) || (!hidden && (d.Attrs & 2) != 0)) continue;
                    n++;
                    bool isDir = (d.Attrs & 0x10) != 0;
                    if (isDir && !Fs.IsLink(&d)) subs.Add(Fs.Join(dir, new string(d.Name)));
                    long size = isDir ? -1 : ((long)d.SizeHigh << 32) | d.SizeLow;
                    if (report && q.Match(d.Name, Fs.NameLen(d.Name), d.Attrs, size, d.MTime))
                    {
                        var e = new Entry(); e.Name = new string(d.Name); e.Dir = dir; e.Attrs = d.Attrs; e.MTime = d.MTime; e.Size = size;
                        hits.Add(e);
                    }
                } while (Native.FindNextFileW(h, &d) && !Cancelled);
                Native.FindClose(h);
                Interlocked.Add(ref Scanned, n);
                if (hits.Count > 0)
                {
                    lock (outGate) found.AddRange(hits);
                    if (Interlocked.Add(ref total, hits.Count) > Limit) Cancelled = true;
                    hits.Clear();
                }
                if (subs.Count > 0)
                {
                    lock (gate) { for (int i = subs.Count - 1; i >= 0; i--) todo.Push(subs[i]); if (idle > 0) Monitor.PulseAll(gate); }
                    subs.Clear();
                }
            }
        }
    }
}
