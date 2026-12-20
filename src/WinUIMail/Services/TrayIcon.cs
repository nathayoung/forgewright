using System.Runtime.InteropServices;

namespace WinUIMail.Services;

/// <summary>
/// Moth's icon in the notification area (by the clock) while it runs in the background. Click it to open Moth;
/// right-click for a menu. Plain Win32 (Shell_NotifyIcon), since WinUI has no tray icon of its own.
/// </summary>
public sealed partial class TrayIcon : IDisposable
{
    /// <summary>A menu item: its text, or null for a separator line.</summary>
    public sealed record MenuItem(string? Text, Action? Invoke);

    private const int WM_APP_TRAY = 0x8000 + 77;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2;

    private readonly WndProc _proc; // kept alive: Windows calls it
    private readonly IntPtr _window;
    private readonly IntPtr _icon;
    private readonly uint _taskbarCreated;
    private readonly Action _open;
    private readonly Func<IReadOnlyList<MenuItem>> _menu;
    private string _tooltip = "Moth";
    private bool _shown;

    /// <param name="iconPng">A square PNG for the icon (Windows draws PNG icons since Vista).</param>
    /// <param name="open">A click on the icon.</param>
    /// <param name="menu">The right-click menu, built each time it opens.</param>
    public TrayIcon(byte[] iconPng, Action open, Func<IReadOnlyList<MenuItem>> menu)
    {
        _open = open;
        _menu = menu;
        _proc = WindowProc;
        var className = "MothTrayWindow" + Environment.ProcessId;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className,
        };
        RegisterClassExW(ref wc);
        // A hidden top-level window (not message-only), so it hears "TaskbarCreated" when Explorer restarts.
        _window = CreateWindowExW(0, className, "Moth tray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        var size = GetSystemMetrics(SM_CXSMICON) is var s and > 0 ? s : 16;
        _icon = CreateIconFromResourceEx(iconPng, (uint)iconPng.Length, true, 0x00030000, size, size, 0);
    }

    private const int SM_CXSMICON = 49;

    /// <summary>The text shown when the pointer rests on the icon, such as "Moth: 3 unread".</summary>
    public string Tooltip
    {
        get => _tooltip;
        set
        {
            _tooltip = value.Length > 120 ? value[..120] : value;
            if (_shown) Update(NIM_MODIFY);
        }
    }

    public bool IsVisible => _shown;

    public void Show()
    {
        if (_shown) return;
        _shown = Update(NIM_ADD);
    }

    public void Hide()
    {
        if (!_shown) return;
        Update(NIM_DELETE);
        _shown = false;
    }

    private bool Update(uint message)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _window,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_APP_TRAY,
            hIcon = _icon,
            szTip = _tooltip,
        };
        return Shell_NotifyIconW(message, ref data);
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_APP_TRAY)
            {
                switch ((int)(lParam.ToInt64() & 0xFFFF))
                {
                    case WM_LBUTTONUP:
                        _open();
                        break;
                    case WM_RBUTTONUP:
                    case WM_CONTEXTMENU:
                        ShowMenu();
                        break;
                }

                return IntPtr.Zero;
            }

            if (msg == _taskbarCreated && _shown)
            {
                // Explorer restarted and lost its icons: put ours back.
                Update(NIM_ADD);
            }
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Tray icon");
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Text is { } text) AppendMenuW(menu, MF_STRING, (UIntPtr)(i + 1), text);
                else AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            }

            GetCursorPos(out var point);
            // Needed so the menu closes when you click elsewhere.
            SetForegroundWindow(_window);
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, point.X, point.Y, _window, IntPtr.Zero);
            if (chosen > 0 && chosen <= items.Count) items[chosen - 1].Invoke?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        Hide();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        if (_window != IntPtr.Zero) DestroyWindow(_window);
    }

    // ------------------------------------------------------------------ Win32

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] data, uint size, bool icon, uint version, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
