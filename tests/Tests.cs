using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FastExplorer
{
    /// <summary>Self-checking tests. Usage: Tests.exe core|gui|perf workfolder. Only touches files it creates in workfolder.</summary>
    static class Tests
    {
        static int fails, passes; static string root;
        static void Check(bool ok, string what) { if (ok) passes++; else fails++; Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); }
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

        [STAThread]
        static int Main(string[] a)
        {
            root = Path.GetFullPath(a[1]); if (Directory.Exists(root)) { Console.WriteLine("work folder must not exist: " + root); return 2; }
            Directory.CreateDirectory(root); Ops.Silent = true;
            Environment.SetEnvironmentVariable("FASTEXPLORER_SETTINGS", Path.Combine(root, "settings.ini"));
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { Check(false, "unhandled: " + e.Exception); };
            try { if (a[0] == "core") Core(); else if (a[0] == "prof") Prof(); else if (a[0] == "gui") Gui(a.Length > 2 ? a[2] : null); else Perf(); }
            catch (Exception x) { Check(false, "exception: " + x); }
            Console.WriteLine(a[0] + ": " + passes + " passed, " + fails + " failed"); return fails == 0 ? 0 : 1;
        }
        static string P(params string[] s) { return Path.Combine(new[] { root }.Concat(s).ToArray()); }
        static void Put(string p, string text) { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, text); }

        static void Core()
        {
            // sorting
            var names = new[] { "file10.txt", "file2.txt", "File1.txt", "a b", "a-b", "a_b", "10", "9", "09", "Zeta", "alpha", "_x", "x", "file 3", "1.2.10", "1.2.9", "(1)", "file" };
            var mine = names.OrderBy(x => x, Comparer<string>.Create(Natural.Compare)).ToArray(); var win = names.OrderBy(x => x, Comparer<string>.Create(StrCmpLogicalW)).ToArray();
            Console.WriteLine("       mine: " + string.Join(" | ", mine)); Console.WriteLine("       Win : " + string.Join(" | ", win));
            Check(Natural.Compare("file2", "file10") < 0 && Natural.Compare("FILE2", "file2") != 1000 && Natural.Compare("a", "B") < 0, "natural order");
            var rnd = new Random(5); var pool = new string[300]; for (int i = 0; i < 300; i++) pool[i] = new string(Enumerable.Range(0, rnd.Next(1, 6)).Select(_ => "aAbB01299_-. é"[rnd.Next(14)]).ToArray());
            bool sane = true; for (int i = 0; i < 40000; i++) { string x = pool[rnd.Next(300)], y = pool[rnd.Next(300)], z = pool[rnd.Next(300)]; int xy = Math.Sign(Natural.Compare(x, y)); if (xy != -Math.Sign(Natural.Compare(y, x))) sane = false; if (xy < 0 && Natural.Compare(y, z) < 0 && Natural.Compare(x, z) >= 0) sane = false; }
            Check(sane, "sort order is consistent (antisymmetric, transitive)");
            // listing against .NET
            int err; foreach (string d in new[] { Environment.SystemDirectory, Environment.GetEnvironmentVariable("WINDIR"), @"C:\" })
            { var l = Fs.List(d, true, out err, null); var n = new DirectoryInfo(d).GetFileSystemInfos(); Check(err == 0 && l.Count == n.Length && new HashSet<string>(l.Select(e => e.Name)).SetEquals(n.Select(x => x.Name)), "listing matches .NET: " + d + " (" + l.Count + ")"); }
            Put(P("m", "one.txt"), "12345"); var m1 = Fs.List(P("m"), true, out err, null)[0]; Check(m1.Size == 5 && DateTime.FromFileTime(m1.MTime) == File.GetLastWriteTime(P("m", "one.txt")), "size and date");
            Fs.List(P("nope"), true, out err, null); Check(err == 3, "missing folder reports error");
            Directory.CreateDirectory(P("empty")); Check(Fs.List(P("empty"), true, out err, null).Count == 0 && err == 0, "empty folder");
            Check(Fs.Parent(@"C:\a\b") == @"C:\a" && Fs.Parent(@"C:\a") == @"C:\" && Fs.Parent(@"C:\") == "" && Fs.Parent(@"\\s\h\x") == @"\\s\h" && Fs.Parent(@"\\s\h") == "", "parent paths");
            string deep = root; for (int i = 0; i < 12; i++) deep += "\\" + new string('d', 30); Native.CreateDirectoryW(Fs.Long(P("x")), IntPtr.Zero); string cur = root; foreach (string s in deep.Substring(root.Length + 1).Split('\\')) { cur += "\\" + s; Native.CreateDirectoryW(Fs.Long(cur), IntPtr.Zero); }
            Check(deep.Length > 300 && Fs.IsFolder(deep) && Fs.List(Fs.Parent(deep), true, out err, null).Count == 1, "paths longer than 260 characters"); 
            Check(Fs.SizeText(0) == "0 bytes" && Fs.SizeText(1536) == (1.5).ToString() + " KB" && Fs.SizeText(1048575).EndsWith("MB"), "size text");
            // query
            Func<string, string, long, bool> q = delegate(string text, string name, long size) { return Query.Parse(text).Match(new Entry { Name = name, Size = size, Attrs = size < 0 ? 0x10u : 0x20u, MTime = DateTime.Now.ToFileTime() }); };
            Check(q("rep 26", "Report-2026.PDF", 1) && !q("rep 27", "Report-2026.PDF", 1), "words"); Check(q("*.pdf", "a.PDF", 1) && !q("*.pdf", "a.pdfx", 1) && q("r?p*", "report", 1), "wildcards");
            Check(q("ext:pdf,docx", "a.docx", 1) && !q("ext:pdf", "pdf", 1) && !q("ext:pdf", "a.pdf", -1), "ext:"); Check(q("size:>1mb", "a", 2000000) && !q("size:>1mb", "a", 5) && q("size:<1kb", "a", 5) && !q("size:>1mb", "a", -1), "size:");
            Check(q("kind:folder x", "x", -1) && !q("kind:folder x", "x", 1) && q("date:today", "x", 1) && !q("date:<2020-01-01", "x", 1), "kind: and date:"); Check(q("\"a b\"", "xa bx", 1) && !q("\"a b\"", "ab", 1), "phrase");
            // operations
            Put(P("src", "a.txt"), "A"); Put(P("src", "sub", "b.txt"), "B"); Directory.CreateDirectory(P("dst"));
            var r = Ops.Run(IntPtr.Zero, OpKind.Copy, new List<string> { P("src", "a.txt"), P("src", "sub") }, P("dst"), null);
            Check(r.Ok && File.ReadAllText(P("dst", "sub", "b.txt")) == "B" && File.Exists(P("src", "a.txt")) && r.Created.Count == 2 && r.Undo.Pairs.Count == 2, "copy file and folder tree");
            var u = Ops.Undo(IntPtr.Zero, r.Undo); Check(u.Ok && !File.Exists(P("dst", "a.txt")) && !Directory.Exists(P("dst", "sub")) && File.Exists(P("src", "a.txt")), "undo copy");
            r = Ops.Run(IntPtr.Zero, OpKind.Copy, new List<string> { P("src", "a.txt") }, P("src"), null); Check(r.Ok && Directory.GetFiles(P("src")).Length == 2 && File.ReadAllText(P("src", "a.txt")) == "A", "copy into same folder makes '" + Fs.Leaf(r.Created[0]) + "'");
            r = Ops.Run(IntPtr.Zero, OpKind.Move, new List<string> { P("src", "a.txt"), P("src", "sub") }, P("dst"), null); Check(r.Ok && !File.Exists(P("src", "a.txt")) && File.Exists(P("dst", "sub", "b.txt")) && r.Undo != null && r.Undo.Pairs.Count == 2, "move");
            u = Ops.Undo(IntPtr.Zero, r.Undo); Check(u.Ok && File.Exists(P("src", "a.txt")) && File.Exists(P("src", "sub", "b.txt")) && !File.Exists(P("dst", "a.txt")), "undo move");
            Put(P("dst", "sub", "keep.txt"), "K"); Put(P("dst", "a.txt"), "OLD"); r = Ops.Run(IntPtr.Zero, OpKind.Copy, new List<string> { P("src", "a.txt"), P("src", "sub") }, P("dst"), null);
            Check(r.Undo == null || r.Undo.Pairs.Count == 0, "merging into an existing folder is never undone by deleting it"); Check(File.Exists(P("dst", "sub", "keep.txt")) && File.Exists(P("dst", "sub", "b.txt")), "merge keeps existing files");
            string v1 = "fe-test-" + Guid.NewGuid().ToString("N") + ".txt"; Put(P("bin", v1), "R"); r = Ops.Run(IntPtr.Zero, OpKind.Recycle, new List<string> { P("bin", v1) }, null, null);
            Check(r.Ok && !File.Exists(P("bin", v1)) && r.Undo != null && r.Undo.Pairs.Count == 1, "delete goes to the Recycle Bin");
            if (r.Undo != null) { Ops.Undo(IntPtr.Zero, r.Undo); for (int i = 0; i < 40 && !File.Exists(P("bin", v1)); i++) { Application.DoEvents(); Thread.Sleep(50); } Check(File.Exists(P("bin", v1)) && File.ReadAllText(P("bin", v1)) == "R", "undo delete restores it"); }
            r = Ops.Run(IntPtr.Zero, OpKind.Delete, new List<string> { P("bin", v1) }, null, null); Check(r.Ok && !File.Exists(P("bin", v1)) && r.Undo == null, "permanent delete");
            r = Ops.Run(IntPtr.Zero, OpKind.Delete, new List<string> { P("bin", "missing") }, null, null); Check(!r.Ok && r.Error != null, "deleting a missing file reports an error");
            // drop rules
            var one = new List<string> { @"C:\a\f" }; Check(MainForm.Effect(0, one, @"C:\b") == DragDropEffects.Move && MainForm.Effect(0, one, @"D:\b") == DragDropEffects.Copy && MainForm.Effect(8, one, @"C:\b") == DragDropEffects.Copy && MainForm.Effect(4, one, @"D:\b") == DragDropEffects.Move && MainForm.Effect(0, one, @"C:\a") == 0 && MainForm.Effect(0, one, @"C:\a\f\g") == 0, "drag rules (never into itself)");
            // search against brute force
            for (int i = 0; i < 40; i++) for (int k = 0; k < 5; k++) Put(P("tree", "d" + i % 7, "e" + i, (k == 2 ? "needle" : "hay") + i + ".txt"), "x");
            var j = new SearchJob(new[] { P("tree") }, Query.Parse("needle"), true, null); while (!j.Done) Thread.Sleep(5); var f = j.Take(); Check(f.Count == 40 && f.All(e => File.Exists(Fs.Join(e.Dir, e.Name))), "search finds every match once");
            Check(Fs.FolderSize(P("tree"), delegate { return false; }) == 80, "folder size");
        }

        static bool Wait(Func<bool> c, int ms) { var s = Stopwatch.StartNew(); while (!c()) { if (s.ElapsedMilliseconds > ms) return false; Application.DoEvents(); Thread.Sleep(3); } return true; }
        static void Rest(int ms) { var s = Stopwatch.StartNew(); while (s.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(3); } }
        static void Shot(Form f, string dir, string name)
        {
            if (dir == null) return; Paint(f); Rest(900); using (var b = new Bitmap(f.Width, f.Height)) { using (var g = Graphics.FromImage(b)) { IntPtr h = g.GetHdc(); Native.PrintWindow(f.Handle, h, 2); g.ReleaseHdc(h); } b.Save(Path.Combine(dir, name + ".png")); }
        }
        /// <summary>Off-screen windows get no paint messages, so ask for the picture.</summary>
        static bool Paint(Form f) { using (var b = new Bitmap(f.Width, f.Height)) using (var g = Graphics.FromImage(b)) { IntPtr h = g.GetHdc(); Native.PrintWindow(f.Handle, h, 2); g.ReleaseHdc(h); } return true; }
        static string[] Names(MainForm f) { return f.items.Select(e => e.Name).ToArray(); }

        static void Gui(string shots)
        {
            string w = P("Demo folder"); foreach (string n in new[] { "Projects", "Photos", "Archive", "Invoices 2026" }) Directory.CreateDirectory(Path.Combine(w, n));
            for (int i = 1; i <= 12; i++) Put(Path.Combine(w, "report " + i + ".txt"), new string('x', i * 900)); Put(Path.Combine(w, "notes.md"), "# Notes\r\n\r\nFirst line\r\nSecond line\r\n"); Put(Path.Combine(w, "data.json"), "{ \"a\": 1 }"); Put(Path.Combine(w, "Projects", "report deep.txt"), "x"); Put(Path.Combine(w, "table.csv"), "a,b\r\n1,2");
            var rn = new Random(3); string[] col = { "Sunrise", "Lake", "Forest" }; int ci = 0;
            foreach (string n in col) using (var b = new Bitmap(800, 500)) { using (var g = Graphics.FromImage(b)) using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0, 0), new Point(0, 500), new[] { Color.Orange, Color.SkyBlue, Color.LightGreen }[ci], new[] { Color.Purple, Color.Navy, Color.DarkGreen }[ci++])) g.FillRectangle(br, 0, 0, 800, 500); b.Save(Path.Combine(w, n + ".png")); }
            File.SetAttributes(Path.Combine(w, "data.json"), FileAttributes.Hidden);
            Settings.Load(); Settings.ThemeName = "light"; var warm = Icons.Folder;
            MainForm.Quiet = true; var f = new MainForm(w, null); f.Location = new Point(-4000, 60); f.Show(); Check(Wait(() => f.items.Count == 21, 3000), "folder shown: " + f.items.Count + " items, hidden one left out");
            Check(Names(f).Take(5).SequenceEqual(new[] { "Archive", "Invoices 2026", "Photos", "Projects", "Forest.png" }) && Array.IndexOf(Names(f), "report 2.txt") < Array.IndexOf(Names(f), "report 10.txt"), "folders first, natural order");
            f.list.Select(5, true); f.list.Select(6, true); Rest(100); Check(f.selCount == 2 && f.StatusText.Contains("2 selected"), "selection: " + f.StatusText); Shot(f, shots, "details");
            Put(Path.Combine(w, "appeared.txt"), "x"); bool seen = Wait(() => Names(f).Contains("appeared.txt"), 3000); Rest(100); Check(seen, "a new file shows up by itself"); Check(f.list.SelectedCount == 2 && f.selCount == 2, "selection kept: " + string.Join(", ", f.SelectedEntries().Select(e => e.Name))); File.Delete(Path.Combine(w, "appeared.txt")); Check(Wait(() => !Names(f).Contains("appeared.txt"), 3000), "a deleted file disappears by itself");
            f.SortBy(Col.Size, true); var sz = f.items.Where(e => !e.IsDir).Select(e => e.Size).ToArray(); Check(sz.SequenceEqual(sz.OrderByDescending(x => x)), "sort by size"); f.SortBy(Col.Name, false);
            f.Go(Path.Combine(w, "Projects")); Check(Wait(() => f.items.Count == 1, 2000), "open subfolder"); f.Do(Cmd.Back, null, Rectangle.Empty); Check(Wait(() => f.items.Count == 21, 2000) && f.SelectedEntries().Any(e => e.Name == "Projects"), "back, with the folder we left selected"); f.Do(Cmd.Forward, null, Rectangle.Empty); Check(f.cur.Path.EndsWith("Projects"), "forward"); f.Do(Cmd.Up, null, Rectangle.Empty); Wait(() => f.items.Count == 21, 2000);
            int ix = Array.IndexOf(Names(f), "report 3.txt"); f.list.ClearSelection(); f.list.Select(ix, true); f.RenameTo(ix, "renamed.txt"); Check(Wait(() => Names(f).Contains("renamed.txt"), 2000) && File.Exists(Path.Combine(w, "renamed.txt")), "rename"); f.Undo(); Check(Wait(() => File.Exists(Path.Combine(w, "report 3.txt")) && Names(f).Contains("report 3.txt"), 3000), "undo rename");
            f.NewFolder(); Check(Wait(() => f.list.Editing, 3000) && Directory.Exists(Path.Combine(w, "New folder")), "new folder opens its name for typing"); f.list.CancelEdit(); f.Undo(); Check(Wait(() => !Directory.Exists(Path.Combine(w, "New folder")) && !Names(f).Contains("New folder"), 4000), "undo new folder");
            f.search.Text = "report 1"; Check(Wait(() => f.searching && f.job != null && f.job.Done && f.items.Count == 4, 3000), "search as you type: " + f.items.Count); f.search.Text = "deep"; Check(Wait(() => f.items.Count == 1 && f.items[0].Dir != null && f.items[0].Dir.EndsWith("Projects"), 3000), "search looks in subfolders"); f.search.Text = "report"; Wait(() => f.job != null && f.job.Done && f.items.Count == 13, 3000); Rest(150); Shot(f, shots, "search"); f.ClearSearch(); Check(Wait(() => f.items.Count == 21 && !f.searching, 2000), "clear search");
            f.ToggleHidden(); Check(Wait(() => f.items.Count == 22, 2000), "show hidden"); f.ToggleHidden(); Wait(() => f.items.Count == 21, 2000);
            f.AddTab("", true, null); Check(Wait(() => f.items.Any(e => e.IsDrive), 3000) && f.tabs.Count == 2, "new tab shows drives"); Paint(f); Check(Wait(() => f.items.All(e => e.Icon >= 0), 4000), "real icons for drives and known folders"); Shot(f, shots, "home"); f.AddTab(Environment.SystemDirectory, true, null); Check(Wait(() => f.items.Count > 1000, 3000), "System32: " + f.items.Count + " items in " + f.StatusText); f.CloseTab(f.cur); f.SwitchTab(f.tabs[0]); Check(Wait(() => f.items.Count == 21, 2000), "switch tab");
            Settings.Thumbnails = true; f.SetView(ViewMode.Large); Settings.Preview = true; f.Relayout(); ix = Array.IndexOf(Names(f), "Lake.png"); f.list.ClearSelection(); f.list.Select(ix, true); Rest(1500); Shot(f, shots, "icons"); f.SetView(ViewMode.List); Rest(200); Shot(f, shots, "list"); f.SetView(ViewMode.Details); f.list.ClearSelection(); f.list.Select(Array.IndexOf(Names(f), "notes.md"), true); Rest(400);
            Settings.ThemeName = "dark"; Theme.Set(true); typeof(MainForm).GetMethod("ApplyColors", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(f, null); Shot(f, shots, "dark");
            // the same through real window messages: keys, the rename box, a toolbar click
            Action<IntPtr, int> key = (h, vk) => { Native.PostMessageW(h, 0x100, (IntPtr)vk, IntPtr.Zero); Native.PostMessageW(h, 0x101, (IntPtr)vk, (IntPtr)unchecked((int)0xC0000001)); };
            Action<string> pick = n => { Wait(() => Names(f).Contains(n), 2000); int k = Array.IndexOf(Names(f), n); f.list.ClearSelection(); f.list.Select(k, true); f.list.Focus(k); f.list.Focus(); Rest(60); };
            Action<Cmd> click = c => { var hs = (List<Hot>)typeof(MainForm).GetField("hots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(f); var r = hs.First(x => x.Id == c).R; IntPtr at = (IntPtr)((r.Y + r.Height / 2) << 16 | (c == Cmd.EditAddr ? r.Right - 10 : r.X + r.Width / 2)); Native.SendMessageW(f.Handle, 0x201, (IntPtr)1, at); Native.SendMessageW(f.Handle, 0x202, IntPtr.Zero, at); };
            pick("Projects"); key(f.list.Handle, 0x0D); Check(Wait(() => f.cur.Path.EndsWith("Projects"), 2000), "Enter opens a folder"); click(Cmd.Back); Check(Wait(() => f.cur.Path == w, 2000), "clicking the Back button"); 
            pick("report 5.txt"); key(f.list.Handle, 0x71); Check(Wait(() => f.list.Editing, 2000), "F2 opens the rename box"); IntPtr box = Native.Send(f.list.Handle, 0x1018, 0, 0); Rest(60); int selr = (int)Native.Send(box, 0xB0, 0, 0); Check((selr & 0xFFFF) == 0 && (selr >> 16) == 8, "only the name without .txt is marked"); Native.SendMessageStr(box, 0x0C, IntPtr.Zero, "typed.txt"); key(box, 0x0D);
            Check(Wait(() => File.Exists(Path.Combine(w, "typed.txt")) && Names(f).Contains("typed.txt"), 3000), "typing a new name and Enter"); f.Undo(); Wait(() => f.opsRunning == 0 && Names(f).Contains("report 5.txt"), 3000);
            pick("report 5.txt"); key(f.list.Handle, 0x2E); Check(Wait(() => !File.Exists(Path.Combine(w, "report 5.txt")) && f.opsRunning == 0, 5000), "Del key recycles"); f.Undo(); Check(Wait(() => File.Exists(Path.Combine(w, "report 5.txt")) && f.opsRunning == 0, 5000), "and undo brings it back");
            click(Cmd.EditAddr); Check(f.addr.Visible, "clicking the address bar lets you type"); f.addr.Text = Path.Combine(w, "Archive"); key(f.addr.Handle, 0x0D); Check(Wait(() => f.cur.Path.EndsWith("Archive") && !f.addr.Visible, 2000), "typed path opens"); key(f.list.Handle, 0x08); Check(Wait(() => f.cur.Path == w, 2000), "Backspace goes back");
            // shell menus really load
            using (var m = ShellMenu.ForItems(new List<string> { Path.Combine(w, "notes.md") })) { IntPtr h = Native.CreatePopupMenu(); var s = Stopwatch.StartNew(); m.Fill(h, 0x10); s.Stop(); using (var m2 = ShellMenu.ForItems(new List<string> { Path.Combine(w, "table.csv") })) { IntPtr h2 = Native.CreatePopupMenu(); var s2 = Stopwatch.StartNew(); m2.Fill(h2, 0x10); Console.WriteLine("       second menu " + s2.ElapsedMilliseconds + " ms"); Native.DestroyMenu(h2); } var verbs = new List<string>(); int n = Native.GetMenuItemCount(h); for (int i = 0; i < 400; i++) { string v = m.Verb(1000 + i); if (v != "") verbs.Add(v); } Check(n > 5 && verbs.Contains("delete") && verbs.Contains("rename"), "file context menu: " + n + " entries in " + s.ElapsedMilliseconds + " ms"); Native.DestroyMenu(h); }
            using (var m = ShellMenu.ForBackground(w, f.Handle)) { IntPtr h = Native.CreatePopupMenu(); m.Fill(h, 0); Check(Native.GetMenuItemCount(h) > 2, "folder context menu"); Native.DestroyMenu(h); }
            // cut/copy + paste with the same data the clipboard would carry (the real clipboard is left alone)
            string note = Path.Combine(w, "notes.md"), arch = Path.Combine(w, "Archive"), moved = Path.Combine(arch, "notes.md"); var src = new List<string> { note };
            Check(f.PasteData(MainForm.FileData(src, true), arch), "cut data is recognised"); Check(Wait(() => f.opsRunning == 0, 5000) && File.Exists(moved) && !File.Exists(note), "cut and paste"); f.Undo(); Check(Wait(() => f.opsRunning == 0, 5000) && File.Exists(note) && !File.Exists(moved), "undo cut and paste");
            Check(!f.PasteData(MainForm.FileData(src, false), arch), "copy data is recognised"); Check(Wait(() => f.opsRunning == 0, 5000) && File.Exists(moved) && File.Exists(note), "copy and paste"); f.Undo(); Check(Wait(() => f.opsRunning == 0, 5000) && !File.Exists(moved) && File.Exists(note), "undo copy and paste");
            Wait(() => Names(f).Contains("report 7.txt"), 2000); f.list.ClearSelection(); f.list.Select(Array.IndexOf(Names(f), "report 7.txt"), true); f.list.Select(Array.IndexOf(Names(f), "report 8.txt"), true); f.DeleteSelected(false); Check(Wait(() => f.opsRunning == 0 && !Names(f).Contains("report 7.txt") && !Names(f).Contains("report 8.txt"), 5000), "delete from the window"); f.Undo(); Check(Wait(() => f.opsRunning == 0 && Names(f).Contains("report 7.txt") && Names(f).Contains("report 8.txt"), 5000), "undo delete from the window");
            string sub = Path.Combine(w, "Photos"); f.Go(sub); Rest(200); f.Go(w); Rest(200); f.Go(sub); Rest(100); Directory.Delete(sub); Check(Wait(() => f.cur.Path == w, 4000), "folder deleted elsewhere: falls back to its parent");
            f.WindowState = FormWindowState.Maximized; Rest(300); Rectangle wa = Screen.FromControl(f).WorkingArea; Check(Math.Abs(f.PointToScreen(Point.Empty).Y - wa.Y) <= 2, "maximized window starts at the screen edge"); f.WindowState = FormWindowState.Normal; Rest(200); var b0 = f.Bounds; f.WindowState = FormWindowState.Minimized; Rest(200); f.WindowState = FormWindowState.Normal; Rest(200); Check(f.Bounds == b0, "size survives minimize/restore " + b0 + " " + f.Bounds);
            f.WindowState = FormWindowState.Maximized; Rest(200); f.Close(); Check(File.Exists(Settings.FilePath), "settings saved");
            Settings.Load(); f = new MainForm(w, null); f.Show(); Rest(300); bool mx = f.WindowState == FormWindowState.Maximized; f.WindowState = FormWindowState.Normal; Rest(200); Check(mx && f.Size == b0.Size, "reopens maximized, then restores to its old size " + f.Size); f.Close();
        }

        static double Best(int n, Action a) { double b = 1e9; for (int i = 0; i < n; i++) { var s = Stopwatch.StartNew(); a(); b = Math.Min(b, s.Elapsed.TotalMilliseconds); } return b; }
        static int ShellList(string dir)
        {
            // what Windows' own Explorer view goes through: IShellFolder enumeration (+ name/size/date per item)
            Guid sf = typeof(IShellFolder).GUID; object o; Ops.Item(dir).BindToHandler(IntPtr.Zero, ref ShellMenu.SFObject, ref sf, out o); IntPtr en; ((IShellFolder)o).EnumObjects(IntPtr.Zero, 0x20 | 0x40 | 0x80, out en);
            var e = (IEnumIDList)Marshal.GetObjectForIUnknown(en); int n = 0; var a = new IntPtr[1]; int got; while (e.Next(1, a, out got) == 0 && got == 1) { n++; Marshal.FreeCoTaskMem(a[0]); } Marshal.ReleaseComObject(e); Marshal.Release(en); return n;
        }
        [ComImport, Guid("000214f2-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IEnumIDList { [PreserveSig] int Next(int c, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] a, out int got); }

        static void T(string n, int k, Action a) { a(); var s = Stopwatch.StartNew(); for (int i = 0; i < k; i++) a(); Console.WriteLine("  " + n.PadRight(44) + (s.Elapsed.TotalMilliseconds / k).ToString("0.00") + " ms"); }
        static object Call(object o, string m, params object[] a) { return o.GetType().GetMethod(m, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Invoke(o, a); }
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool ExtTextOutW(IntPtr dc, int x, int y, uint o, ref RECT r, string s, int n, IntPtr dx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawTextW(IntPtr dc, string s, int n, ref RECT r, uint f);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        static void RawText(Form f)
        {
            using (Graphics g = f.CreateGraphics())
            {
                IntPtr wdc = g.GetHdc(), dc = Native.CreateCompatibleDC(wdc), bmp = CreateCompatibleBitmap(wdc, 1400, 900), o = Native.SelectObject(dc, bmp);
                foreach (string name in new[] { "Segoe UI", "Segoe UI Variable Text", "Tahoma" })
                    using (var font = new Font(name, 9f))
                    {
                        IntPtr hf = font.ToHfont(), of = Native.SelectObject(dc, hf); var r = new RECT { L = 10, T = 10, R = 300, B = 40 }; Console.WriteLine("  " + name + " -> " + font.Name);
                        T("   100 ExtTextOut", 10, () => { for (int i = 0; i < 100; i++) ExtTextOutW(dc, 10, 10, 4, ref r, "12/27/2026 1:14 PM", 18, IntPtr.Zero); GdiFlush(); });
                        T("   100 DrawText ellipsis", 10, () => { for (int i = 0; i < 100; i++) DrawTextW(dc, "12/27/2026 1:14 PM", 18, ref r, 0x8000 | 0x20 | 0x4 | 0x800); GdiFlush(); });
                        T("   100 DrawText ellipsis cut", 10, () => { for (int i = 0; i < 100; i++) DrawTextW(dc, "api-ms-win-core-something-very-long-l1-1-0-and-more.dll", 55, ref r, 0x8000 | 0x20 | 0x4 | 0x800); GdiFlush(); });
                        Native.SelectObject(dc, of); Native.DeleteObject(hf);
                    }
                Native.SelectObject(dc, o); Native.DeleteObject(bmp); Native.DeleteDC(dc); g.ReleaseHdc(wdc);
            }
        }
        /// <summary>Where the time of one navigation goes.</summary>
        static void Prof()
        {
            Settings.Load(); var warm = Icons.Folder; MainForm.Quiet = true; string s32 = Environment.SystemDirectory; var f = new MainForm(s32, null); f.Show(); Rest(2500);
            T("list repaint", 20, () => { f.list.Invalidate(); f.list.Update(); });
            var gt = f.list.GetText; int calls = 0; f.list.GetText = (i, c) => { calls++; return gt(i, c); }; f.list.Invalidate(); f.list.Update(); Console.WriteLine("  text requests per repaint: " + calls); f.list.GetText = gt;
            Action rp = () => { f.list.Invalidate(); f.list.Update(); }; const int M = 0x1000;
            if (Environment.GetEnvironmentVariable("DEEP") != null)
            {
                IntPtr h = f.list.Handle; T("again", 20, rp);
                Native.Send(h, M + 54, 0x4000, 0); T(" no label tips", 20, rp); Native.Send(h, M + 54, 0x10000, 0); T(" no double buffer", 20, rp); Native.Send(h, M + 54, 0x10000, 0x10000);
                Native.SetWindowTheme(h, "", ""); T(" no theme", 20, rp); Native.SetWindowTheme(h, "Explorer", null);
                var big = f.items; T(" SetCount(0) repaint", 20, () => { f.list.SetCount(0, false); f.list.Update(); }); f.list.SetCount(big.Count, false);
                RawText(f);
                int dc = 0; var gi = f.list.GetIcon; f.list.GetIcon = i => { dc++; return gi(i); }; rp(); Console.WriteLine("  icons drawn per repaint: " + dc); f.list.GetIcon = gi;
                using (var bmp = new Bitmap(1400, 900)) using (var g = Graphics.FromImage(bmp)) { T("TextRenderer x20", 20, () => { for (int i = 0; i < 20; i++) TextRenderer.DrawText(g, "Hello there", f.Font, new Rectangle(5, 5, 200, 30), Color.Black); }); IntPtr hd = g.GetHdc(); T("20 icons", 20, () => { for (int i = 0; i < 20; i++) Native.ImageList_DrawEx(Icons.Small, 3, hd, 5, 5, 0, 0, 0xFFFFFFFF, 0xFFFFFFFF, 1); }); g.ReleaseHdc(hd); }
            }
            T("texts for 40 rows", 20, () => { for (int i = 0; i < 40; i++) for (int c = 0; c < 4; c++) gt(i, c); });
            T("icons for 40 rows", 20, () => { for (int i = 0; i < 40; i++) f.list.GetIcon(i); });
            T("form bars repaint", 20, () => { f.Invalidate(); f.Update(); });
            T("BuildBars", 20, () => f.BuildBars()); T("SetupColumns", 20, () => Call(f, "SetupColumns")); T("SyncTree", 20, () => Call(f, "SyncTree")); T("Cue", 20, () => Call(f, "Cue"));
            var l = f.items; T("Display", 20, () => Call(f, "Display", l, false)); T("SetCount", 20, () => f.list.SetCount(l.Count, false)); T("UpdateStatus", 20, () => Call(f, "UpdateStatus"));
            T("scroll to random row", 30, () => { f.list.Ensure(Environment.TickCount * 7 % l.Count & 0xFFF); f.list.Update(); });
            T("Text=", 20, () => { f.Text = "a" + Environment.TickCount; });
            T("Go away and back (x2)", 10, () => { f.Go(P()); f.Go(s32); }); f.Close();
            for (int i = 0; i < 2; i++) { var j = new SearchJob(new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }, Query.Parse("explorer.exe"), true, null); while (!j.Done) Thread.Sleep(5); Console.WriteLine("  search Program Files: " + j.Scanned + " items " + j.Seconds.ToString("0.00") + " s"); }
        }

        static void Perf()
        {
            int err; string big = P("big"); Directory.CreateDirectory(big); const int N = 50000;
            System.Threading.Tasks.Parallel.For(0, N, i => { using (File.Create(Path.Combine(big, "file " + i + (i % 3 == 0 ? ".txt" : i % 3 == 1 ? ".jpg" : ".pdf")))) { } });
            foreach (string d in new[] { Environment.SystemDirectory, big })
            {
                int n = Fs.List(d, true, out err, null).Count, m = 0; double a = Best(4, () => Fs.List(d, true, out err, null)), s = Best(4, () => m = ShellList(d)); var l = Fs.List(d, true, out err, null);
                Console.WriteLine(string.Format("  {0,-22} {1,6} items: read {2,6:0.0} ms   sort {3,6:0.0} ms   Windows shell enumeration {4,6:0.0} ms ({5} items)", Fs.Leaf(d), n, a, Best(3, () => new List<Entry>(l).Sort(new EntryComparer(Col.Name, false))), s, m));
            }
            Settings.Load(); var warm = Icons.Folder; MainForm.Quiet = true; var f = new MainForm(P(), null); f.Show(); Rest(1200);
            var sw = Stopwatch.StartNew(); f.Go(big); Wait(() => f.items.Count == N, 9000); f.list.Update(); Console.WriteLine("  window: open 50,000-file folder, first time   " + sw.Elapsed.TotalMilliseconds.ToString("0") + " ms");
            f.Go(P()); Rest(200); sw.Restart(); f.Go(big); f.list.Update(); double t = sw.Elapsed.TotalMilliseconds; Check(f.items.Count == N, "cached folder is complete at once"); Console.WriteLine("  window: open it again (cached)                " + t.ToString("0") + " ms");
            f.Go(P()); Rest(300); double nav = 0; for (int i = 0; i < 10; i++) { sw.Restart(); f.Go(Environment.SystemDirectory); f.Update(); f.list.Update(); nav += sw.Elapsed.TotalMilliseconds; f.Go(P()); Rest(60); } Console.WriteLine("  window: open System32, average of 10          " + (nav / 10).ToString("0") + " ms");
            f.Go(big); Rest(600); sw.Restart(); for (int i = 0; i < 50; i++) { f.list.Ensure((i * 997) % N); f.list.Update(); } Console.WriteLine("  window: jump to a random place and repaint    " + (sw.Elapsed.TotalMilliseconds / 50).ToString("0.0") + " ms");
            sw.Restart(); f.search.Text = "49999"; Wait(() => f.searching && f.items.Count == 1, 5000); Console.WriteLine("  window: search among 50,000 (130 ms is typing delay) " + sw.ElapsedMilliseconds + " ms"); f.Close();
            var j = new SearchJob(new[] { @"C:\" }, Query.Parse("explorer.exe"), true, null); while (!j.Done && j.Clock.ElapsedMilliseconds < 60000) Thread.Sleep(20); j.Cancelled = true; var r = j.Take(); Console.WriteLine("  search all of C: " + j.Scanned.ToString("N0") + " items in " + j.Clock.Elapsed.TotalSeconds.ToString("0.0") + " s, " + (r == null ? 0 : r.Count) + " matches, finished: " + j.Done);
            Console.WriteLine("  memory: " + Process.GetCurrentProcess().PrivateMemorySize64 / 1048576 + " MB");
        }
    }
}
