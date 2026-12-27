using System;
using System.IO;
using System.Reflection;
using System.Runtime;
using System.Runtime.Versioning;
using System.Windows.Forms;

[assembly: AssemblyTitle("Fast Explorer")]
[assembly: AssemblyProduct("Fast Explorer")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace FastExplorer
{
    static class Program
    {
        /// <summary>Start-up timing, only when FASTEXPLORER_TIMING names a file.</summary>
        internal static void Mark(string what)
        {
            if (timing == null) return;
            File.AppendAllText(timing, (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds.ToString("0").PadLeft(6) + " ms  " + what + "\r\n");
        }
        static readonly string timing = Environment.GetEnvironmentVariable("FASTEXPLORER_TIMING");

        [STAThread]
        static void Main(string[] args)
        {
            Mark("Main"); Native.SetErrorMode(1); // no "insert a disk" boxes
            try
            {
                // remembers which methods start-up needs and compiles them on a second core next time
                string d = Path.Combine(Path.GetTempPath(), "FastExplorer"); Directory.CreateDirectory(d);
                ProfileOptimization.SetProfileRoot(d); ProfileOptimization.StartProfile("startup");
            }
            catch { }
            // the system icon list and the first fonts each take a while: load them side by side
            var icons = new System.Threading.Thread(delegate() { var f = Icons.Folder; }); icons.SetApartmentState(System.Threading.ApartmentState.STA); icons.Start();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object o, System.Threading.ThreadExceptionEventArgs e)
            {
                try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "FastExplorer", "errors.log"), DateTime.Now + "\r\n" + e.Exception + "\r\n\r\n"); } catch { }
                MessageBox.Show(e.Exception.Message, "Fast Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Mark("app set up"); Settings.Load();
            string path = null, select = null;
            foreach (string a in args)
            {
                string s = a.Trim().Trim('"');
                if (s.StartsWith("/select,", StringComparison.OrdinalIgnoreCase)) { string f = MainForm.Normalize(s.Substring(8).Trim('"'), Environment.CurrentDirectory); if (f != null) { path = Fs.Parent(f); select = Fs.Leaf(f); } }
                else if (s.Length > 0) path = MainForm.Normalize(s, Environment.CurrentDirectory);
            }
            if (path != null && path.Length > 0 && !Fs.IsFolder(path)) { if (Fs.Exists(path)) { select = Fs.Leaf(path); path = Fs.Parent(path); } else path = null; }
            var font = new System.Drawing.Font("Segoe UI", 9f).Height; icons.Join(); Mark("icons and fonts"); var form = new MainForm(path, select); Mark("window object");
            Application.Run(form);
        }
    }
}
