using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace FastExplorer
{
    /// <summary>Plain key=value file next to the program (or in AppData when that folder is read-only).</summary>
    static class Settings
    {
        static readonly Dictionary<string, string> v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static string FilePath;
        public static bool Hidden, FolderSizes, Preview, Extensions = true, Thumbnails = true;
        public static ViewMode View = ViewMode.Details;
        public static string ThemeName = "auto";
        public static readonly List<string> Pins = new List<string>();
        public static readonly Dictionary<string, ViewMode> FolderViews = new Dictionary<string, ViewMode>(StringComparer.OrdinalIgnoreCase);

        public static string Get(string k, string d) { string s; return v.TryGetValue(k, out s) ? s : d; }
        public static int Int(string k, int d) { int i; return int.TryParse(Get(k, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : d; }
        public static void Put(string k, object o) { v[k] = Convert.ToString(o, CultureInfo.InvariantCulture); }

        static string Locate()
        {
            string env = Environment.GetEnvironmentVariable("FASTEXPLORER_SETTINGS");
            if (!string.IsNullOrEmpty(env)) return env;
            string near = Path.Combine(Application.StartupPath, "FastExplorer.ini");
            if (File.Exists(near)) return near;
            try { using (File.Open(near + ".tmp", FileMode.Create)) { } File.Delete(near + ".tmp"); return near; }
            catch { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FastExplorer", "FastExplorer.ini"); }
        }
        public static void Load()
        {
            FilePath = Locate();
            try
            {
                if (File.Exists(FilePath)) foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('='); if (i <= 0) continue;
                    string k = line.Substring(0, i), s = line.Substring(i + 1);
                    if (k == "pin") { Pins.Add(s); continue; }
                    if (k == "folderview") { int b = s.IndexOf('|'); ViewMode m; if (b > 0 && Enum.TryParse(s.Substring(0, b), out m)) FolderViews[s.Substring(b + 1)] = m; continue; }
                    v[k] = s;
                }
            }
            catch { }
            ReadFlags();
        }
        static bool WindowsShowsThumbnails()
        {
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced")) return k == null || Convert.ToInt32(k.GetValue("IconsOnly", 0)) == 0; }
            catch { return true; }
        }
        static void ReadFlags()
        {
            Hidden = Int("hidden", 0) == 1; FolderSizes = Int("foldersizes", 0) == 1; Preview = Int("preview", 0) == 1; Extensions = Int("extensions", 1) == 1;
            Thumbnails = Int("thumbnails", WindowsShowsThumbnails() ? 1 : 0) == 1;
            ViewMode vm; if (Enum.TryParse(Get("view", "Details"), out vm)) View = vm;
            ThemeName = Get("theme", "auto");
        }
        public static void Save()
        {
            Put("hidden", Hidden ? 1 : 0); Put("foldersizes", FolderSizes ? 1 : 0); Put("preview", Preview ? 1 : 0); Put("extensions", Extensions ? 1 : 0);
            Put("thumbnails", Thumbnails ? 1 : 0); Put("view", View); Put("theme", ThemeName);
            var l = new List<string>();
            foreach (var p in v) l.Add(p.Key + "=" + p.Value);
            foreach (string p in Pins) l.Add("pin=" + p);
            foreach (var p in FolderViews) l.Add("folderview=" + p.Value + "|" + p.Key);
            try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllLines(FilePath, l.ToArray()); } catch { }
        }
    }
}
