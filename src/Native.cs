using System;
using System.Runtime.InteropServices;
using System.Text;

namespace FastExplorer
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    unsafe struct FindData
    {
        public uint Attrs; public long CTime, ATime, MTime;
        public uint SizeHigh, SizeLow, Tag, Res1;
        public fixed char Name[260]; public fixed char Alt[14];
    }

    [StructLayout(LayoutKind.Sequential)] struct NMHDR { public IntPtr hwnd; public IntPtr id; public int code; }

    [StructLayout(LayoutKind.Sequential)]
    struct LVITEM
    {
        public uint mask; public int iItem, iSubItem; public uint state, stateMask; public IntPtr pszText;
        public int cchTextMax, iImage; public IntPtr lParam; public int iIndent, iGroupId; public uint cColumns;
        public IntPtr puColumns, piColFmt; public int iGroup;
    }
    [StructLayout(LayoutKind.Sequential)] struct NMLVDISPINFO { public NMHDR hdr; public LVITEM item; }
    [StructLayout(LayoutKind.Sequential)]
    struct NMLISTVIEW { public NMHDR hdr; public int iItem, iSubItem; public uint uNewState, uOldState, uChanged; public POINT pt; public IntPtr lParam; }
    [StructLayout(LayoutKind.Sequential)]
    struct NMCUSTOMDRAW { public NMHDR hdr; public uint stage; public IntPtr hdc; public RECT rc; public IntPtr item; public uint itemState; public IntPtr lParam; }
    [StructLayout(LayoutKind.Sequential)]
    struct NMLVCUSTOMDRAW { public NMCUSTOMDRAW nmcd; public int clrText, clrTextBk, iSubItem; }
    [StructLayout(LayoutKind.Sequential)]
    struct LVCOLUMN { public uint mask; public int fmt, cx; public IntPtr pszText; public int cchTextMax, iSubItem, iImage, iOrder, cxMin, cxDefault, cxIdeal; }
    [StructLayout(LayoutKind.Sequential)]
    struct HDITEM { public uint mask; public int cxy; public IntPtr pszText; public IntPtr hbm; public int cchTextMax, fmt; public IntPtr lParam; public int iImage, iOrder; public uint type; public IntPtr pvFilter; public uint state; }
    [StructLayout(LayoutKind.Sequential)] struct LVHITTEST { public POINT pt; public uint flags; public int iItem, iSubItem, iGroup; }
    [StructLayout(LayoutKind.Sequential)]
    struct NMLVFINDITEM { public NMHDR hdr; public int iStart; public uint flags; public IntPtr psz; public IntPtr lParam; public POINT pt; public uint vk; }
    [StructLayout(LayoutKind.Sequential)]
    struct TVITEM { public uint mask; public IntPtr hItem; public uint state, stateMask; public IntPtr pszText; public int cchTextMax, iImage, iSelectedImage, cChildren; public IntPtr lParam; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint attrs;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string display;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int type, w, h, stride; public ushort planes, bpp; public IntPtr bits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public uint size; public int w, h; public ushort planes, bpp; public uint comp, imgSize; public int xp, yp; public uint used, imp; }
    [StructLayout(LayoutKind.Sequential)] struct BLEND { public byte op, flags, alpha, format; }
    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int L, R, T, B; }

    static unsafe class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        public static extern IntPtr FindFirstFileExW(string name, int level, FindData* data, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        public static extern bool FindNextFileW(IntPtr h, FindData* data);
        [DllImport("kernel32.dll", ExactSpelling = true)] public static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] public static extern uint GetFileAttributesW(string p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] public static extern bool MoveFileW(string a, string b);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] public static extern bool CreateDirectoryW(string a, IntPtr sec);
        [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint m);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] public static extern IntPtr SendMessageStr(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenuW(IntPtr m, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool InsertMenuW(IntPtr m, uint pos, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] public static extern int GetMenuItemCount(IntPtr m);
        [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(IntPtr m, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string ids);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] public static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] public static extern void FlushMenuThemes();
        [DllImport("uxtheme.dll", EntryPoint = "#133")] public static extern bool AllowDarkModeForWindow(IntPtr h, bool allow);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);

        [DllImport("comctl32.dll")] public static extern IntPtr ImageList_Create(int cx, int cy, uint flags, int init, int grow);
        [DllImport("comctl32.dll")] public static extern int ImageList_Add(IntPtr l, IntPtr bmp, IntPtr mask);
        [DllImport("comctl32.dll")] public static extern bool ImageList_DrawEx(IntPtr l, int i, IntPtr hdc, int x, int y, int dx, int dy, uint bk, uint fg, uint style);
        [DllImport("comctl32.dll")] public static extern bool ImageList_Destroy(IntPtr l);
        [DllImport("comctl32.dll")] public static extern bool ImageList_Draw(IntPtr l, int i, IntPtr hdc, int x, int y, uint style);
        [DllImport("comctl32.dll")] public static extern bool ImageList_GetIconSize(IntPtr l, out int cx, out int cy);
        [DllImport("comctl32.dll")] public static extern bool InitCommonControlsEx(uint* icc);

        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr h);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr h);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern int GetObjectW(IntPtr h, int size, out BITMAP b);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, IntPtr bits);
        [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, void* bits, BITMAPINFOHEADER* bi, uint usage);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, BITMAPINFOHEADER* bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
        [DllImport("msimg32.dll")] public static extern bool AlphaBlend(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, BLEND b);

        [DllImport("shlwapi.dll")] public static extern int SHAutoComplete(IntPtr h, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SHGetFileInfoW(string p, uint attrs, ref SHFILEINFO i, int cb, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHParseDisplayName(string n, IntPtr bc, out IntPtr pidl, uint a, out uint b);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        public static extern void SHCreateItemFromParsingName(string p, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
        [DllImport("shell32.dll")] public static extern int SHCreateShellItemArrayFromIDLists(uint n, IntPtr[] pidls, out IShellItemArray a);
        [DllImport("shell32.dll")] public static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object o, out IntPtr pidl);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetIconOverlayIndexW(string p, int i);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern bool SHObjectProperties(IntPtr h, uint type, string name, string page);
        [DllImport("shell32.dll")] public static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr tok, out IntPtr path);

        public static IntPtr Send(IntPtr h, int msg, int w, int l) { return SendMessageW(h, msg, (IntPtr)w, (IntPtr)l); }
        public static IntPtr Send(IntPtr h, int msg, int w, void* l) { return SendMessageW(h, msg, (IntPtr)w, (IntPtr)l); }
    }

    // ---- shell COM interfaces -------------------------------------------------------------
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr bc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object o);
        void GetParent(out IShellItem p);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint a);
        void Compare(IShellItem i, uint hint, out int order);
    }
    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler(IntPtr bc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object o);
    }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(IntPtr h, IntPtr bc, [MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr eaten, out IntPtr pidl, IntPtr a);
        void EnumObjects(IntPtr h, uint flags, out IntPtr e);
        void BindToObject(IntPtr pidl, IntPtr bc, ref Guid riid, out IntPtr o);
        void BindToStorage(IntPtr pidl, IntPtr bc, ref Guid riid, out IntPtr o);
        [PreserveSig] int CompareIDs(IntPtr l, IntPtr a, IntPtr b);
        void CreateViewObject(IntPtr h, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object o);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct CMINVOKE
    {
        public int cbSize; public uint fMask; public IntPtr hwnd, lpVerb, lpParameters, lpDirectory; public int nShow; public uint dwHotKey; public IntPtr hIcon;
        public IntPtr lpTitle, lpVerbW, lpParametersW, lpDirectoryW, lpTitleW; public POINT pt;
    }
    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr m, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKE i);
        [PreserveSig] int GetCommandString(IntPtr id, uint type, IntPtr res, IntPtr name, uint cch);
    }
    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr m, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKE i);
        [PreserveSig] int GetCommandString(IntPtr id, uint type, IntPtr res, IntPtr name, uint cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr w, IntPtr l);
    }
    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr m, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKE i);
        [PreserveSig] int GetCommandString(IntPtr id, uint type, IntPtr res, IntPtr name, uint cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr w, IntPtr l);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr w, IntPtr l, out IntPtr res);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint f, IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostRenameItem(uint f, IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem created);
        [PreserveSig] int PreMoveItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostMoveItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem created);
        [PreserveSig] int PreCopyItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostCopyItem(uint f, IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, int hr, IShellItem created);
        [PreserveSig] int PreDeleteItem(uint f, IShellItem i);
        [PreserveSig] int PostDeleteItem(uint f, IShellItem i, int hr, IShellItem created);
        [PreserveSig] int PreNewItem(uint f, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n);
        [PreserveSig] int PostNewItem(uint f, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, [MarshalAs(UnmanagedType.LPWStr)] string t, uint a, int hr, IShellItem created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IFileOperationProgressSink s, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint f);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string m);
        void SetProgressDialog(IntPtr d);
        void SetProperties(IntPtr p);
        void SetOwnerWindow(IntPtr h);
        void ApplyPropertiesToItem(IShellItem i);
        void ApplyPropertiesToItems(IntPtr i);
        void RenameItem(IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n, IFileOperationProgressSink s);
        void RenameItems(IntPtr i, [MarshalAs(UnmanagedType.LPWStr)] string n);
        void MoveItem(IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, IFileOperationProgressSink s);
        void MoveItems(IntPtr i, IShellItem d);
        void CopyItem(IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string n, IFileOperationProgressSink s);
        void CopyItems(IntPtr i, IShellItem d);
        void DeleteItem(IShellItem i, IFileOperationProgressSink s);
        void DeleteItems(IntPtr i);
        void NewItem(IShellItem d, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string n, [MarshalAs(UnmanagedType.LPWStr)] string t, IFileOperationProgressSink s);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool a);
    }
    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")] class FileOperationClass { }

    [ComImport, Guid("000214f9-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW { [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int cch, IntPtr fd, uint flags); }
    [ComImport, Guid("00021401-0000-0000-c000-000000000046")] class ShellLinkClass { }
}
