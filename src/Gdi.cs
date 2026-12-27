using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace FastExplorer
{
    /// <summary>
    /// Direct GDI text. DrawText and the native list view lay out every string for a possible "..." each time,
    /// which costs about ten times as much as the drawing itself; here that only happens when a text does not fit.
    /// </summary>
    static unsafe class Gdi
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern bool ExtTextOutW(IntPtr dc, int x, int y, uint o, RECT* r, char* s, int n, IntPtr dx);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern bool GetTextExtentExPointW(IntPtr dc, char* s, int n, int max, int* fit, IntPtr dx, SIZE* size);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int c);
        [DllImport("gdi32.dll")] static extern int SetBkColor(IntPtr dc, int c);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int m);
        static readonly Dictionary<Font, IntPtr> fonts = new Dictionary<Font, IntPtr>(); // a handful, kept for the life of the program

        public static IntPtr Handle(Font f) { IntPtr h; if (!fonts.TryGetValue(f, out h)) fonts[f] = h = f.ToHfont(); return h; }
        public static void Fill(IntPtr dc, RECT r, Color c) { SetBkColor(dc, ColorTranslator.ToWin32(c)); ExtTextOutW(dc, 0, 0, 2, &r, null, 0, IntPtr.Zero); }

        /// <param name="align">0 left, 1 right, 2 centre</param>
        public static void Text(IntPtr dc, Font f, string s, RECT r, Color c, int align)
        {
            if (string.IsNullOrEmpty(s) || r.R <= r.L) return;
            IntPtr old = Native.SelectObject(dc, Handle(f)); SetTextColor(dc, ColorTranslator.ToWin32(c)); SetBkMode(dc, 1);
            int w = r.R - r.L, n = Math.Min(s.Length, 1000), fit; SIZE z, e = new SIZE();
            fixed (char* p = s)
            {
                GetTextExtentExPointW(dc, p, n, w, &fit, IntPtr.Zero, &z);
                bool cut = fit < n;
                if (cut)
                {
                    char dots = '\u2026'; int one; GetTextExtentExPointW(dc, &dots, 1, w, &one, IntPtr.Zero, &e);
                    GetTextExtentExPointW(dc, p, n, Math.Max(0, w - e.W), &fit, IntPtr.Zero, &z); GetTextExtentExPointW(dc, p, fit, w, &one, IntPtr.Zero, &z);
                }
                int y = r.T + (r.B - r.T - Math.Max(z.H, e.H)) / 2, x = cut || align == 0 ? r.L : align == 1 ? r.R - z.W : r.L + (w - z.W) / 2;
                ExtTextOutW(dc, x, y, 4, &r, p, cut ? fit : n, IntPtr.Zero);
                if (cut) { char dots = '\u2026'; ExtTextOutW(dc, x + z.W, y, 4, &r, &dots, 1, IntPtr.Zero); }
            }
            Native.SelectObject(dc, old);
        }
        public static void Text(Graphics g, Font f, string s, Rectangle r, Color c, int align)
        {
            IntPtr dc = g.GetHdc(); Text(dc, f, s, new RECT { L = r.X, T = r.Y, R = r.Right, B = r.Bottom }, c, align); g.ReleaseHdc(dc);
        }
        public static int Width(Graphics g, Font f, string s)
        {
            IntPtr dc = g.GetHdc(), old = Native.SelectObject(dc, Handle(f)); SIZE z; int fit; fixed (char* p = s) GetTextExtentExPointW(dc, p, s.Length, 1 << 20, &fit, IntPtr.Zero, &z);
            Native.SelectObject(dc, old); g.ReleaseHdc(dc); return z.W;
        }
    }
}
