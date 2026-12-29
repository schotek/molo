using System.Runtime.InteropServices;

namespace Molo.App;

// Molo's icon in the notification area, while tunnels are on and the window is
// closed: they run inside Molo, so Molo stays. WinUI has none of its own, so
// this is Shell_NotifyIcon with a window of its own for the messages.
sealed partial class Tray : IDisposable {
    const int WM_APP = 0x8000, Callback = WM_APP + 1, WM_CONTEXTMENU = 0x007B, WM_LBUTTONUP = 0x0202, NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401;
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const int NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    const int MF_STRING = 0, MF_SEPARATOR = 0x800, TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass {
        public int cbSize, style;
        public WindowProcedure lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    delegate IntPtr WindowProcedure(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(int message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WindowClass c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int exStyle, string className, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr menu, int flags, IntPtr id, string? text);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, int flags, int x, int y, IntPtr hWnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadImageW(IntPtr instance, string name, int type, int cx, int cy, int flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);

    readonly WindowProcedure procedure;
    readonly IntPtr window, icon;
    bool shown;
    string tip = "Molo";

    // The menu's items, by what they say; the first is what a click does.
    public Func<IReadOnlyList<(string Text, Action Act)>>? Menu { get; set; }
    public Action? Clicked { get; set; }

    public Tray() {
        procedure = Procedure;
        var c = new WindowClass { cbSize = Marshal.SizeOf<WindowClass>(), lpfnWndProc = procedure, hInstance = GetModuleHandleW(null), lpszClassName = "MoloTray" };
        RegisterClassExW(ref c);
        window = CreateWindowExW(0, "MoloTray", "Molo", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, c.hInstance, IntPtr.Zero);
        // 1: an icon, 0x10: from a file, 0x40: the size the system asks for.
        icon = LoadImageW(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "molo.ico"), 1, 0, 0, 0x10 | 0x40);
    }

    NotifyIconData Data() => new() {
        cbSize = Marshal.SizeOf<NotifyIconData>(), hWnd = window, uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP, uCallbackMessage = Callback, hIcon = icon, szTip = tip, szInfo = "", szInfoTitle = "",
    };

    public void Show(string text) {
        tip = text.Length > 127 ? text[..127] : text;
        var data = Data();
        if (shown) {
            Shell_NotifyIconW(NIM_MODIFY, ref data);
            return;
        }
        shown = Shell_NotifyIconW(NIM_ADD, ref data);
        data.uVersion = 4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    public void Hide() {
        if (!shown)
            return;
        var data = Data();
        Shell_NotifyIconW(NIM_DELETE, ref data);
        shown = false;
    }

    IntPtr Procedure(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) {
        if (msg == Callback) {
            // With version 4 the event is in the low word.
            switch ((int)(lParam.ToInt64() & 0xFFFF)) {
            case NIN_SELECT:
            case NIN_KEYSELECT:
            case WM_LBUTTONUP:
                Clicked?.Invoke();
                break;
            case WM_CONTEXTMENU:
                ShowMenu();
                break;
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    void ShowMenu() {
        var items = Menu?.Invoke() ?? [];
        var menu = CreatePopupMenu();
        for (var i = 0; i < items.Count; i++)
            if (items[i].Text.Length == 0)
                AppendMenuW(menu, MF_SEPARATOR, IntPtr.Zero, null);
            else
                AppendMenuW(menu, MF_STRING, i + 1, items[i].Text);
        GetCursorPos(out var at);
        // Without this the menu stays open when clicked away from.
        SetForegroundWindow(window);
        var picked = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, at.X, at.Y, window, IntPtr.Zero);
        DestroyMenu(menu);
        if (picked > 0)
            items[picked - 1].Act();
    }

    public void Dispose() {
        Hide();
        DestroyWindow(window);
        if (icon != IntPtr.Zero)
            DestroyIcon(icon);
    }
}
