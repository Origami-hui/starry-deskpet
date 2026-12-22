using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Keep Unity's Personal splash on a single monitor for a bare double-click of StarryDeskPet.exe.
///
/// Root cause: Unity Personal draws its splash full-window. The native window is created BEFORE
/// any managed code runs, sized from the registry key HKCU\Software\DefaultCompany\Starry Desk Pet
/// ("Screenmanager Resolution Width/Height"), which our own ExpandHostAfterSplash writes as the
/// full virtual desktop (5120x1440) on every run. On the next bare launch Unity restores that
/// value and paints the splash across BOTH screens. SplashLauncher.exe hides this by passing
/// -screen-width/-screen-height/-monitor (command-line flags beat the registry), but a plain
/// double-click has no flags.
///
/// boot.config screen-width=... does NOT help: measured on this machine, Unity still created a
/// 5118x1440 window with those keys present (registry cache wins over boot.config).
///
/// Fix: BeforeSplashScreen is the earliest managed callback — it fires after the native window
/// exists but before Unity paints the splash. Move/resize the window to fill the single monitor
/// that owns the saved pet position right there, so the splash fills that screen. This must work
/// in BOTH directions: a stale registry can make Unity create a window LARGER than one monitor
/// (spans two screens), and a previous compact-host run can leave a registry size SMALLER than
/// the monitor (1290x1055 here), which painted the splash inside that small box. The old code
/// returned early for anything not larger than a monitor, so the small-window case was never
/// fixed. PetWindowLayout keeps this monitor-sized host until the splash is gone, then switches
/// to the compact host. When SplashLauncher already sized the window to the monitor, the rect
/// check below is a no-op so the two paths never conflict.
/// </summary>
public static class PetSplashHost
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void ConfineBeforeSplash()
    {
        if (Application.isEditor || !Application.isPlaying) return;
        try
        {
            IntPtr hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd == IntPtr.Zero) return;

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

            int mwTarget = target.Right - target.Left;
            int mhTarget = target.Bottom - target.Top;

            // Already exactly the monitor rect (the launcher passed -screen-width/-monitor, or a
            // previous run already matched): nothing to do.
            if (Math.Abs(win.Left - target.Left) <= 2 && Math.Abs(win.Top - target.Top) <= 2 &&
                Math.Abs(winW - mwTarget) <= 2 && Math.Abs(winH - mhTarget) <= 2)
                return;

            // SWP_NOZORDER | SWP_NOACTIVATE: keep topmost ordering and focus untouched. Resize
            // before the splash paints so the engine's splash surface is created monitor-sized
            // (growing a small Unity-created window is what keeps the splash from staying small).
            SetWindowPos(hwnd, IntPtr.Zero, target.Left, target.Top, mwTarget, mhTarget,
                         SWP_NOZORDER | SWP_NOACTIVATE);
            Debug.Log("[PetSplashHost] splash host set to monitor @(" + target.Left + "," +
                      target.Top + ") " + mwTarget + "x" + mhTarget +
                      " (Unity window was @(" + win.Left + "," + win.Top + ") " + winW + "x" + winH + ")");
        }
        catch (Exception e)
        {
            // Never let a diagnostic layout step abort startup.
            Debug.LogWarning("[PetSplashHost] " + e.Message);
        }
    }

    private static Vector2 SavedPetCentre()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, "pet-config.json");
            if (System.IO.File.Exists(path))
            {
                string json = System.IO.File.ReadAllText(path);
                // JsonUtility cannot deserialize Nullable<T> (windowX/Y are float?), and Newtonsoft
                // is already referenced by PetConfig — use its JObject to read just these fields.
                var o = Newtonsoft.Json.Linq.JObject.Parse(json);
                float? x = (float?)o["windowX"];
                float? y = (float?)o["windowY"];
                if (x.HasValue && y.HasValue)
                {
                    float w = (float?)o["windowWidth"] ?? 276f;
                    float h = (float?)o["windowHeight"] ?? 388f;
                    return new Vector2(x.Value + (w > 0 ? w : 276f) * 0.5f,
                                       y.Value + (h > 0 ? h : 388f) * 0.5f);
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumDisplayMonitorsProc cb, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
