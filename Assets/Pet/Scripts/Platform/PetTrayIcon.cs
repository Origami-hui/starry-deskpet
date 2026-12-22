#if UNITY_STANDALONE_WIN
using System;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
#endif

/// <summary>
/// Keeps the pet out of the taskbar and in the notification area instead.
///
/// Two independent pieces, both Win32-only:
///   * the taskbar button is removed by giving the host window WS_EX_TOOLWINDOW in
///     <see cref="PetWindowLayout"/> (a tool window is never listed), and
///   * the tray icon is a Shell_NotifyIcon entry whose callbacks arrive at a tiny hidden window
///     this component owns. The window is created on the Unity main thread, so its messages are
///     dispatched there; Update also drains it explicitly in case the player's message pump does
///     not pick up foreign windows.
///
/// The reference project does not need any of this: it keeps a normal window. A full-screen
/// always-on-top overlay, however, only ever reads as "another app" in the taskbar, so the icon
/// is moved to the tray where a background pet belongs.
/// </summary>
public sealed class PetTrayIcon : MonoBehaviour
{
#if UNITY_STANDALONE_WIN
    private const string ClassName = "StarryDeskPetTrayWnd";
    private const int TrayId = 1;
    private const int TrayMessage = 0x8000 + 101;      // WM_APP + 101
    private const int MenuQuit = 1;
    private const int MenuToggle = 2;

    private const int WM_NULL = 0x0000;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const int NIF_MESSAGE = 0x01;
    private const int NIF_ICON = 0x02;
    private const int NIF_TIP = 0x04;
    private const int NIF_SHOWTIP = 0x80;

    private const uint WS_POPUP = 0x80000000;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const int SM_CXSMICON = 49;
    private const uint PM_REMOVE = 0x0001;

    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;

    private IntPtr hwnd;
    private IntPtr icon;
    private IntPtr instance;
    private bool installed;
    private bool quitRequested;
    private bool toggleRequested;
    private float settleAt;
    private int settleTries;

    // The pet is a background companion: its icon belongs behind the "^" chevron, not in the
    // always-visible strip. Windows 11 remembers per-app placement (and a freshly installed app
    // can end up promoted), so we write "hidden" once per build and then stop touching it — a
    // user who drags it out on purpose keeps that choice. Pass -promote for the opposite.
    private static readonly bool wantVisible = PetLaunchArgs.Has("-promote");
    private const string HiddenMarker = "tray-hidden.marker";

    // The delegate is held in a field on purpose: the window stores a raw function pointer, and a
    // collected delegate would crash the process on the first tray message.
    private WndProcDelegate wndProc;

    void Awake()
    {
        if (!Application.isEditor) Install();
    }

    void Update()
    {
        if (hwnd != IntPtr.Zero)
        {
            // Drain only OUR window's queue. Unity's own pump may already have dispatched these
            // (it then finds nothing here), and nothing belonging to the player is touched.
            MSG msg;
            while (PeekMessageW(out msg, hwnd, 0, 0, PM_REMOVE))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        if (toggleRequested)
        {
            toggleRequested = false;
            PetVisibility.Toggle();
            // Showing the pet during fullscreen game mode is an explicit "I want to see it":
            // keep it visible (at the throttled game rate) instead of re-hiding it next frame.
            if (PetVisibility.IsVisible && PetPerformance.Instance != null)
                PetPerformance.Instance.NotifyShownByUser();
        }
        if (quitRequested)
        {
            quitRequested = false;
            Quit();
            return;
        }

        if (installed && settleAt > 0f && Time.unscaledTime >= settleAt)
        {
            settleTries++;
            bool done = wantVisible ? TrySetPromoted(true) : EnsureHidden();
            // Explorer writes the settings entry asynchronously after NIM_ADD, so the first
            // attempt can legitimately find nothing; retry a few times, then leave it alone.
            settleAt = (done || settleTries >= 4) ? 0f : Time.unscaledTime + 1.5f;
        }
    }

    void OnDestroy() { Remove(); }
    void OnApplicationQuit() { Remove(); }

    private void Install()
    {
        instance = GetModuleHandleW(null);
        wndProc = OnMessage;

        var wc = new WNDCLASSEX();
        wc.cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX));
        wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc);
        wc.hInstance = instance;
        wc.lpszClassName = ClassName;
        if (RegisterClassExW(ref wc) == 0)
        {
            Debug.LogWarning("[PetTrayIcon] RegisterClassEx failed, no tray icon");
            return;
        }

        hwnd = CreateWindowExW(0, ClassName, "", WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            Debug.LogWarning("[PetTrayIcon] CreateWindowEx failed, no tray icon");
            return;
        }

        icon = LoadTrayIcon();
        var data = BaseData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = TrayMessage;
        data.hIcon = icon;
        data.szTip = "Starry Desk Pet - 右键菜单";
        installed = Shell_NotifyIconW(NIM_ADD, ref data);
        settleAt = Time.unscaledTime + 1.5f;
        Debug.Log("[PetTrayIcon] tray icon " + (installed ? "installed" : "FAILED"));
    }

    private void Remove()
    {
        if (installed && hwnd != IntPtr.Zero)
        {
            var data = BaseData();
            Shell_NotifyIconW(NIM_DELETE, ref data);
            installed = false;
        }
        if (hwnd != IntPtr.Zero)
        {
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
        if (icon != IntPtr.Zero)
        {
            DestroyIcon(icon);
            icon = IntPtr.Zero;
        }
    }

    private NOTIFYICONDATA BaseData()
    {
        var data = new NOTIFYICONDATA();
        data.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA));
        data.hWnd = hwnd;
        data.uID = TrayId;
        return data;
    }

    private IntPtr OnMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == TrayMessage)
        {
            int ev = (int)(lParam.ToInt64() & 0xFFFF);
            // Right-click is the documented gesture and the one the user asked for. A single left
            // click deliberately does nothing: a quick double click would otherwise open the menu,
            // and the second click could land on "exit" while the pet is just being poked.
            if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU || ev == WM_LBUTTONDBLCLK) ShowMenu();
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        POINT p;
        if (!GetCursorPos(out p)) return;

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        // Read the state when the menu opens, so the item always says what the next click does.
        AppendMenuW(menu, MF_STRING, new UIntPtr(MenuToggle),
                    PetVisibility.IsVisible ? "隐藏桌宠" : "显示桌宠");
        AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenuW(menu, MF_STRING, new UIntPtr(MenuQuit), "退出程序");

        // The menu is modal and must own the foreground, or clicking elsewhere would leave it
        // hanging on screen. The WM_NULL afterwards is the documented way to release it.
        SetForegroundWindow(hwnd);
        int cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                                 p.X, p.Y, 0, hwnd, IntPtr.Zero);
        PostMessageW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);

        // Defer to Update: the commands touch Unity objects, and this call arrives from a
        // window message dispatched inside the same frame's message drain.
        if (cmd == MenuQuit) quitRequested = true;
        else if (cmd == MenuToggle) toggleRequested = true;
    }

    /// <summary>
    /// Puts the tray entry behind the "^" chevron, once per build. Explorer keeps per-app
    /// placement in HKCU\Control Panel\NotifyIconSettings\{id}\IsPromoted; a marker file records
    /// that we already did this, so a deliberate later "show in taskbar" by the user survives
    /// every following launch instead of being reset under them.
    /// </summary>
    private static bool EnsureHidden()
    {
        string exe = CurrentExePath();
        string marker = System.IO.Path.Combine(Application.persistentDataPath, HiddenMarker);
        try
        {
            // One line per exe path: build / release / test-folder copies are separate Explorer
            // entries, and a demote done for one must not count as done for another.
            if (System.IO.File.Exists(marker) &&
                System.IO.File.ReadAllLines(marker).Any(l =>
                    string.Equals(l.Trim(), exe, StringComparison.OrdinalIgnoreCase)))
                return true;    // already hidden by us for this build; respect any manual change since
        }
        catch (Exception) { /* marker is an optimisation, never a requirement */ }

        if (!TrySetPromoted(false)) return false;
        try
        {
            string existing = System.IO.File.Exists(marker) ? System.IO.File.ReadAllText(marker) : "";
            // Keep one path per line even if an older marker was written without a trailing break,
            // otherwise the next append would glue two paths together and neither would match.
            if (existing.Length > 0 && !existing.EndsWith("\n")) existing += Environment.NewLine;
            System.IO.File.WriteAllText(marker, existing + exe + Environment.NewLine);
        }
        catch (Exception) { }
        return true;
    }

    /// <summary>
    /// Writes IsPromoted for our own entry. The store keys each entry by an opaque name, so the
    /// entry is located by ExecutablePath. Returns false when no entry exists yet (retry later);
    /// true when the wanted state is already in place or was written.
    /// </summary>
    private static bool TrySetPromoted(bool promoted)
    {
        int wanted = promoted ? 1 : 0;
        try
        {
            string exe = CurrentExePath();
            using (var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Control Panel\NotifyIconSettings", true))
            {
                if (root == null) return promoted;   // no such store (Win10): nothing to write
                foreach (string name in root.GetSubKeyNames())
                {
                    using (var key = root.OpenSubKey(name, true))
                    {
                        if (key == null) continue;
                        string path = key.GetValue("ExecutablePath") as string;
                        if (string.IsNullOrEmpty(path)) continue;
                        path = Environment.ExpandEnvironmentVariables(path).Trim('"');
                        if (!string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;

                        object raw = key.GetValue("IsPromoted");
                        int current = raw is int v ? v : 0;
                        if (current == wanted) return true;
                        key.SetValue("IsPromoted", wanted, Microsoft.Win32.RegistryValueKind.DWord);
                        Debug.Log("[PetTrayIcon] tray icon " + (promoted ? "promoted" : "hidden in overflow") +
                                  " (" + name + ")");
                        return true;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetTrayIcon] tray placement skipped: " + e.Message);
            return true;    // a denied write must not be retried forever
        }
        return false;
    }

    private static string CurrentExePath()
    {
        return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
    }

    private IntPtr LoadTrayIcon()
    {
        // The tray wants a small icon; a 9-size .ico lets Windows pick the exact one for the
        // current DPI instead of scaling a single bitmap.
        int cx = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        string path = System.IO.Path.Combine(Application.streamingAssetsPath, "pet_tray.ico");
        if (System.IO.File.Exists(path))
        {
            IntPtr loaded = LoadImageW(IntPtr.Zero, path, IMAGE_ICON, cx, cx, LR_LOADFROMFILE);
            if (loaded != IntPtr.Zero) return loaded;
        }
        return LoadIconW(IntPtr.Zero, new IntPtr(32512));   // IDI_APPLICATION
    }

    private static void Quit()
    {
        // Plays the one-shot farewell motion when the pet is standing on the desktop, then quits.
        PetExitPlayer.RequestQuit();
    }

    // --- Win32 -------------------------------------------------------------
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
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
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessageW(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr inst, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr inst, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
#endif
}
