using System;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Makes DWM composite this window with the swapchain's alpha channel.
///
/// Without it the cleared backbuffer (alpha = 0 everywhere) is shown the way a normal window is
/// shown - as opaque black - so the pet ends up in a black box instead of floating on the
/// desktop. The composite only happens when the window is a plain DWM-managed window, so this
/// class does two things that the plugin's own transparency call does not guarantee:
///
///   1. strips WS_EX_LAYERED. A layered window is composited by the older layered-window path,
///      which ignores the alpha channel and (with LWA_ALPHA) applies one uniform opacity. That
///      path is the colour-key world; it must be off for per-pixel alpha.
///   2. applies the classic Aero-glass pair: DwmExtendFrameIntoClientArea(-1) tells DWM the
///      whole client area is "glass", i.e. it should honour the alpha the app renders, and
///      DwmEnableBlurBehindWindow arms it. Since Windows 8 this no longer blurs anything, it
///      just enables the alpha composite.
///
/// Both calls are cheap and idempotent, so the guard simply re-asserts them on a slow timer:
/// window re-creation (Unity re-creates the swapchain on resize / monitor move / graphics device
/// reset) silently drops the DWM attributes again.
///
/// Prerequisite, and the reason this only works together with one project setting:
/// Player Settings > Resolution and Presentation > **"Use DXGI Flip Model Swapchain for D3D11"
/// must stay OFF**. Unity's own documentation states that a flip-model swapchain does not
/// support transparency through DwmExtendFrameIntoClientArea - the window then renders as an
/// opaque black rectangle even though both DWM calls return S_OK. Turning that checkbox on to
/// "get the alpha channel through" does the exact opposite. Keep it off.
/// </summary>
public class PetWindowAlphaFix : MonoBehaviour
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int left, right, top, bottom;
        public Margins(int l, int r, int t, int b) { left = l; right = r; top = t; bottom = b; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind
    {
        public uint flags;
        [MarshalAs(UnmanagedType.Bool)] public bool enable;
        public IntPtr region;
        [MarshalAs(UnmanagedType.Bool)] public bool transitionOnMaximized;
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint DWM_BB_ENABLE = 0x00000001;

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref BlurBehind bb);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out int crKey,
                                                          out byte alpha, out int flags);

    private const int LWA_ALPHA = 0x00000002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);

    /// <summary>How often the cheap style check runs, in seconds.</summary>
    public float checkInterval = 0.25f;

    /// <summary>How often the cheap poll double-checks that the window is still armed.</summary>
    public float heartbeatInterval = 5f;

    // Static so the layout code can re-arm the attributes the instant it re-shapes the window
    // (startup, or a display being plugged in). A re-shaped window gets a brand-new DWM surface,
    // and a surface that arrives before the glass attributes do is shown as an opaque rectangle.
    private static IntPtr hwnd;
    private static bool reportedOk;
    private static bool armed;
    private static IntPtr lastRearmedHwnd;
    private static bool lastRearmedLayered;
    private static float failRetryAt;
    private static float lastForceAt = -10f;

    private float nextCheck;
    private float nextHeartbeat;

    void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + Mathf.Max(0.05f, checkInterval);
        // Never force a periodic DWM re-arm: DwmExtendFrameIntoClientArea rebuilds the
        // composition surface and can show one opaque frame. The cheap poll below still
        // detects real regressions (new handle, LWA_ALPHA flattening) and repairs them.
        if (Time.unscaledTime >= nextHeartbeat)
            nextHeartbeat = Time.unscaledTime + Mathf.Max(1f, heartbeatInterval);
        ReapplyNow(false);
    }

    /// <summary>
    /// <summary>
    /// Idempotent; safe to call from anywhere that just touched the window's style or rectangle.
    /// <paramref name="force"/> re-arms even when the handle and style look unchanged - needed
    /// after SetWindowPos reshapes the window, because the new DWM surface arrives unarmed.
    ///
    /// The two DWM calls are NOT free: each re-arm makes DWM re-evaluate the window's glass frame
    /// and rebuild the full-desktop composition surface. The old code re-armed unconditionally
    /// every 0.25 s (plus 1 s from the keeper), i.e. ~5 full-desktop DWM re-composites a second
    /// for a window that had not changed at all - visible as periodic hitches in video and games.
    /// Now the cheap P/Invoke poll only detects real changes (new handle, WS_EX_LAYERED
    /// appearing/disappearing, a flattened LWA_ALPHA) and the DWM pair runs only then.
    /// </summary>
    public static void ReapplyNow(bool force = false, bool ignoreThrottle = false)
    {
        // The colour-key window is not DWM-composited at all: touching its extended style here
        // would destroy the key and put the pet back in an opaque box.
        if (PetWindowBootstrap.OwnsTransparency) return;

        IntPtr h = ResolveWindow();
        if (h == IntPtr.Zero) return;
        hwnd = h;

        int ex = GetWindowLongW(hwnd, GWL_EXSTYLE);
        // WS_EX_LAYERED is deliberately left in place: it is required for click-through (Windows
        // only skips the hit test for a window carrying both LAYERED and TRANSPARENT - see
        // PetClickThrough), and it does not break the DWM composite by itself. What breaks it is
        // SetLayeredWindowAttributes(LWA_ALPHA): that call switches the window back to the old
        // uniform-opacity path and flattens the per-pixel alpha into an opaque box. The plugin
        // makes exactly that call from applyWindowAlphaValue() every time it re-attaches to the
        // window (device reset, monitor move), and it only works once LAYERED happens to be set.
        // Strip and re-add LAYERED in that case: the attribute state is dropped, the visual
        // returns to DWM's per-pixel composite, and the bit stays on for the hit test.
        bool flattened = false;
        if ((ex & WS_EX_LAYERED) != 0)
        {
            int crKey; byte lwaAlpha; int lwaFlags;
            if (GetLayeredWindowAttributes(hwnd, out crKey, out lwaAlpha, out lwaFlags) &&
                (lwaFlags & LWA_ALPHA) != 0)
            {
                SetWindowLongW(hwnd, GWL_EXSTYLE, ex & ~WS_EX_LAYERED);
                SetWindowLongW(hwnd, GWL_EXSTYLE, ex);
                Debug.Log("[AlphaFix] cleared LWA_ALPHA (a=" + lwaAlpha + ") that would have flattened the window");
                flattened = true;
            }
        }

        bool layered = (ex & WS_EX_LAYERED) != 0;
        // A forced re-arm is only safe when we are not moving the window across monitors:
        // the DWM surface rebuild itself is what produces the visible flash. WS_EX_LAYERED
        // toggling on/off (click-through style changes) is deliberately NOT a trigger here
        // either - the bit does not break the per-pixel alpha composite, and re-arming on
        // every drag start/end added a flash of its own. LWA_ALPHA flattening is detected
        // above and always repaired.
        if (force)
        {
            if (PetBodyDragHandle.IsDragActive) force = false;
            else if (!ignoreThrottle && Time.unscaledTime - lastForceAt < 0.8f) force = false;
            else lastForceAt = Time.unscaledTime;
        }
        bool changed = force || flattened || hwnd != lastRearmedHwnd;
        if (!changed)
        {
            if (reportedOk) return;                          // steady state: zero DWM calls
            if (Time.unscaledTime < failRetryAt) return;     // DWM refused earlier; retry slowly
        }

        var margins = new Margins(-1, -1, -1, -1);
        int extend = DwmExtendFrameIntoClientArea(hwnd, ref margins);

        var bb = new BlurBehind { flags = DWM_BB_ENABLE, enable = true, region = IntPtr.Zero };
        int blur = DwmEnableBlurBehindWindow(hwnd, ref bb);

        // Report once when it worked, and again whenever the result changes, so the log stays
        // readable while still showing a later regression (window re-created, composition
        // disabled by the user, etc).
        bool ok = extend == 0 && blur == 0;
        lastRearmedHwnd = hwnd;
        lastRearmedLayered = layered;
        if (!ok) failRetryAt = Time.unscaledTime + 2f;
        if (ok != reportedOk || !armed)
        {
            reportedOk = ok;
            armed = true;
            Debug.Log("[AlphaFix] hwnd=" + hwnd + " extend=0x" + extend.ToString("X8") +
                      " blur=0x" + blur.ToString("X8") + " layered=" + layered +
                      (ok ? " -> per-pixel alpha armed" : " -> DWM refused, window will show the cleared backbuffer"));
        }
    }

    private static IntPtr ResolveWindow()
    {
        IntPtr h = FindWindowW("UnityWndClass", null);
        if (h != IntPtr.Zero) return h;
        return FindWindowW(null, Application.productName);
    }
}
