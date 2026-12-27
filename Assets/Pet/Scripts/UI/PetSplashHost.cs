using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Keep Unity's Personal splash small and on the pet's monitor.
///
/// Unity Personal draws its splash full-window, and the native window is created BEFORE any
/// managed code runs. A bare double-click restores the previous registry size (up to both
/// monitors), and SplashLauncher passes -screen-width/-screen-height for one whole 2560x1440
/// monitor. Either way the splash used to cover a full screen with black for several seconds.
///
/// BeforeSplashScreen is the earliest managed callback — after the native window exists but
/// before Unity paints the splash — so we resize it there to a small 720x540 box centred on the
/// saved pet. The splash is still shown (Unity Personal requires it), but it no longer blacks out
/// the desktop. The window also starts with a small swapchain instead of a 2560x1440 MSAA one,
/// which removes a large chunk of the startup commit. PetWindowLayout uses the same rect and
/// switches to the compact host once the splash is gone.
/// </summary>
public static class PetSplashHost
{
    /// <summary>
    /// Sign-in auto-start must not show even Unity's splash window. BeforeSplashScreen hides it
    /// once, but the engine shows the native window again when it renders the Personal splash;
    /// this tiny watcher puts it back to SW_HIDE until PetHUD.Start finishes wiring the pet
    /// (StopSilentGuard). The tray menu's 显示桌宠 shows it later on demand.
    /// </summary>
    private static volatile bool silentGuardStop;
    private static System.Threading.Thread silentGuardThread;

    private static void StartSilentGuard(IntPtr initial)
    {
        silentGuardStop = false;
        if (silentGuardThread != null && silentGuardThread.IsAlive) return;
        silentGuardThread = new System.Threading.Thread(delegate()
        {
            IntPtr hwnd = initial;
            // ShowWindowAsync only posts the command: a synchronous cross-thread ShowWindow
            // blocks while the player thread is busy loading and lets the splash flash through.
            if (hwnd != IntPtr.Zero) ShowWindowAsync(hwnd, SW_HIDE);
            while (!silentGuardStop)
            {
                if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                    hwnd = FindWindowW("UnityWndClass", null);
                if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
                    ShowWindowAsync(hwnd, SW_HIDE);
                System.Threading.Thread.Sleep(5);
            }
        });
        silentGuardThread.IsBackground = true;
        silentGuardThread.Start();
    }

    /// <summary>Called once the pet finished starting; a later tray show is left alone.</summary>
    public static void StopSilentGuard()
    {
        silentGuardStop = true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void ConfineBeforeSplash()
    {
        if (Application.isEditor || !Application.isPlaying) return;
        try
        {
            IntPtr hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd == IntPtr.Zero) return;

            // Sign-in auto-start: hide before the splash paints. The window then stays in the
            // notification area (tray icon is installed by PetTrayIcon) until the user picks
            // 显示桌宠; PetWindowLayout keeps the hidden state while sizing the host.
            if (PetLaunchArgs.SilentStart)
            {
                ShowWindow(hwnd, SW_HIDE);
                StartSilentGuard(hwnd);
                Debug.Log("[PetSplashHost] silent start -> window hidden before splash");
            }

            RECT win;
            if (!GetWindowRect(hwnd, out win)) return;
            int winW = win.Right - win.Left;
            int winH = win.Bottom - win.Top;
            if (winW <= 0 || winH <= 0) return;

            // Enumerate monitors in virtual-desktop coordinates.
            var rects = new List<RECT>();
            EnumDisplayMonitorsProc cb = delegate(IntPtr hMonitor, IntPtr hdc, ref RECT r, IntPtr data)
            {
                rects.Add(r);
                return true;
            };
            if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero) || rects.Count == 0)
                return;

            // Find the monitor containing the saved pet centre; fall back to the nearest one.
            Vector2 centre = SavedPetCentre();
            RECT target = rects[0];
            float best = float.PositiveInfinity;
            foreach (var r in rects)
            {
                float cx = Mathf.Clamp(centre.x, r.Left, r.Right);
                float cy = Mathf.Clamp(centre.y, r.Top, r.Bottom);
                float dx = centre.x - cx;
                float dy = centre.y - cy;
                float d = dx * dx + dy * dy;
                if (d < best) { best = d; target = r; }
                if (d <= 0.001f) break;
            }

            Rect splash = SplashRect(centre.x, centre.y, target.Left, target.Top,
                                     target.Right, target.Bottom);
            int sx = Mathf.RoundToInt(splash.x);
            int sy = Mathf.RoundToInt(splash.y);
            int sw = Mathf.RoundToInt(splash.width);
            int sh = Mathf.RoundToInt(splash.height);

            if (Math.Abs(win.Left - sx) <= 2 && Math.Abs(win.Top - sy) <= 2 &&
                Math.Abs(winW - sw) <= 2 && Math.Abs(winH - sh) <= 2)
                return;

            // SWP_NOZORDER | SWP_NOACTIVATE: keep topmost ordering and focus untouched. Resize
            // before the splash paints so both the splash surface and the swapchain are small.
            SetWindowPos(hwnd, IntPtr.Zero, sx, sy, sw, sh,
                         SWP_NOZORDER | SWP_NOACTIVATE);
            Debug.Log("[PetSplashHost] compact splash host @" + sx + "," + sy + " " + sw + "x" + sh +
                      " (Unity window was @(" + win.Left + "," + win.Top + ") " + winW + "x" + winH + ")");
        }
        catch (Exception e)
        {
            // Never let a diagnostic layout step abort startup.
            Debug.LogWarning("[PetSplashHost] " + e.Message);
        }
    }

    /// <summary>
    /// The compact host size for the saved pet (see PetWindowLayout.DesiredHostRect:
    /// HostPadX=200, HostPadTop=120, HostPadBottom=100). Both the sign-in Run entry and
    /// BeforeSplashScreen use this so Unity creates its window/swapchain at the final host
    /// size from frame 0 - no post-splash hidden resize that Unity's Screen never adopts.
    /// </summary>
    public static Vector2 HostSize()
    {
        Vector2 pet = SavedPetSize();
        return new Vector2(Mathf.RoundToInt(pet.x + 400f), Mathf.RoundToInt(pet.y + 220f));
    }

    /// <summary>Initial splash/host rect around the saved pet, clamped to one monitor.</summary>
    public static Rect SplashRect(float cx, float cy, float left, float top, float right, float bottom)
    {
        Vector2 host = HostSize();
        float w = Mathf.Min(host.x, Mathf.Max(320f, right - left));
        float h = Mathf.Min(host.y, Mathf.Max(240f, bottom - top));
        float x = Mathf.Clamp(cx - w * 0.5f, left, Mathf.Max(left, right - w));
        float y = Mathf.Clamp(cy - h * 0.5f, top, Mathf.Max(top, bottom - h));
        return new Rect(x, y, w, h);
    }

    private static Vector2 SavedPetSize()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, "pet-config.json");
            if (System.IO.File.Exists(path))
            {
                // JsonUtility cannot deserialize Nullable<T> (windowX/Y are float?), and Newtonsoft
                // is already referenced by PetConfig — use its JObject to read just these fields.
                var o = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path));
                float w = (float?)o["windowWidth"] ?? 256f;
                float h = (float?)o["windowHeight"] ?? 365f;
                return new Vector2(w > 0 ? w : 256f, h > 0 ? h : 365f);
            }
        }
        catch { }
        return new Vector2(256f, 365f);
    }

    private static Vector2 SavedPetCentre()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, "pet-config.json");
            if (System.IO.File.Exists(path))
            {
                var o = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path));
                float? x = (float?)o["windowX"];
                float? y = (float?)o["windowY"];
                if (x.HasValue && y.HasValue)
                {
                    Vector2 size = SavedPetSize();
                    return new Vector2(x.Value + size.x * 0.5f, y.Value + size.y * 0.5f);
                }
            }
        }
        catch { }
        // No saved position: primary monitor's top-left region is where Unity defaults to.
        return Vector2.zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool EnumDisplayMonitorsProc(IntPtr hMonitor, IntPtr hdc, ref RECT r, IntPtr data);

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int SW_HIDE = 0;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumDisplayMonitorsProc cb, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
