using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using Kirurobo;
using IntPtr = System.IntPtr;

/// <summary>
/// Reads the monitor rectangles from UniWindowController's own native wrapper.
///
/// UniWinCore is internal to the third-party assembly, so its public static monitor helpers
/// are not directly reachable from our code. Going through reflection is deliberate: the
/// values then come from the exact same API whose coordinates windowPosition uses (see
/// UniWinCore.FitToMonitor), which is what keeps a pet on a secondary display from jumping.
/// If the lookup ever fails, all callers fall back to a single primary-monitor rectangle.
/// </summary>
internal static class PetMonitorInfo
{
    private const System.Reflection.BindingFlags Flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;

    private static System.Reflection.MethodInfo countMethod;
    private static System.Reflection.MethodInfo rectMethod;
    private static bool unavailable;

    private static bool Ensure()
    {
        if (countMethod != null && rectMethod != null) return true;
        if (unavailable) return false;
        try
        {
            var t = typeof(UniWindowController).Assembly.GetType("Kirurobo.UniWinCore", true);
            countMethod = t.GetMethod("GetMonitorCount", Flags);
            rectMethod = t.GetMethod("GetMonitorRectangle", Flags);
            if (countMethod == null || rectMethod == null) { unavailable = true; return false; }
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[PetMonitorInfo] monitor API unavailable: " + e.Message);
            unavailable = true;
            return false;
        }
    }

    /// <summary>
    /// Virtual-desktop monitor rectangles in Win32 physical pixels (origin top-left, Y down),
    /// the same coordinate system used by hostPos/hostSize and Win32 SetWindowPos.
    /// PetSplashHost uses EnumDisplayMonitors directly; PetWindowLayout must query the exact
    /// same API so a mixed-DPI multi-monitor startup never places the splash host on a
    /// different monitor than the compact host (a cross-DPI move rescales the window by the
    /// DPI ratio while Unity's Screen/swapchain stays at the old size).
    /// </summary>
    public static List<Rect> Win32Rects()
    {
        var rects = new List<Rect>();
        EnumWin32Proc cb = delegate(IntPtr hMonitor, IntPtr hdc, ref Win32Rect r, IntPtr data)
        {
            if (r.Right > r.Left && r.Bottom > r.Top)
                rects.Add(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        };
        try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero); }
        catch (System.Exception e)
        {
            Debug.LogWarning("[PetMonitorInfo] EnumDisplayMonitors failed: " + e.Message);
        }
        return rects;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWin32Proc(IntPtr hMonitor, IntPtr hdc, ref Win32Rect r, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumWin32Proc cb, IntPtr data);

    /// <summary>Virtual-desktop monitor rectangles in the plugin's own coordinate system.</summary>
    public static List<Rect> Rects()
    {
        var rects = new List<Rect>();
        if (!Ensure()) return rects;
        PetCrashLogger.Mark("MONITOR_QUERY");
        try
        {
            int count = (int)countMethod.Invoke(null, null);
            for (int i = 0; i < count; i++)
            {
                object[] args = { i, Vector2.zero, Vector2.zero };
                if (!(bool)rectMethod.Invoke(null, args)) continue;
                Vector2 p = (Vector2)args[1];
                Vector2 s = (Vector2)args[2];
                if (s.x > 1f && s.y > 1f) rects.Add(new Rect(p.x, p.y, s.x, s.y));
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[PetMonitorInfo] monitor query failed: " + e.Message);
        }
        PetCrashLogger.Mark("IDLE");
        return rects;
    }
}

/// <summary>
/// Makes the player window behave like a desktop pet window and gives it something to grab.
///
/// Reference project (Mate Engine) does it with a scene object carrying
/// <see cref="UniWindowController"/> set to transparent + topmost + opacity hit-test, plus a
/// full-screen invisible uGUI image called "WindowMoveHandle" carrying
/// <see cref="UniWindowMoveHandle"/> on the bottom of the canvas. That whole rig is missing
/// here, so it is built in code: the character is drawn on a transparent window, opaque
/// pixels catch the mouse, everything else falls through to the desktop, and a left-drag on
/// the character moves the window.
/// </summary>
public static class PetWindowBootstrap
{
    public static UniWindowController Controller { get; private set; }
    public static bool DragHandleReady { get; private set; }

    /// <summary>
    /// True when the window transparency is implemented by PetWindowColorKey rather than by the
    /// plugin's DWM path.
    ///
    /// The DWM per-pixel alpha path is the default: the swapchain keeps a real alpha channel, so
    /// every antialiased edge (panel corners, card shadows, glyphs, text) is blended by DWM
    /// against the desktop and comes out smooth. The colour key can only be "exactly keyed" or
    /// "opaque" - no partial alpha - which forces the whole UI into binary edges and is what made
    /// the panels look stair-stepped.
    ///
    /// `-ownck` switches to that colour-key fallback (see PetWindowColorKey) for machines where
    /// DWM compositing misbehaves; the UI then turns deliberately hard-edged (OwnsTransparency
    /// also drives the AA/point-sampling switches in PetUIFactory and PetPerformance).
    /// </summary>
    public static bool OwnsTransparency { get; private set; }

    private static bool OwnsTransparencyByDefault => false;

    /// <summary>Call once, right after the pet canvas exists.</summary>
    public static UniWindowController Ensure(Transform canvasRoot, Camera cam)
    {
        Controller = Object.FindObjectOfType<UniWindowController>();
        Debug.Log("[PetWindowBootstrap] existing controller=" +
                  (Controller != null ? PathOf(Controller.transform) + " enabled=" + Controller.isActiveAndEnabled : "none"));

        if (Controller == null)
        {
            var go = new GameObject("UniWindowController");
            Controller = go.AddComponent<UniWindowController>();
            Object.DontDestroyOnLoad(go);
        }

        bool colorKey = PetLaunchArgs.Has("-colorkey");
        // -ownck bypasses the plugin's window compositing completely and keys the window with
        // Win32 LWA_COLORKEY instead (see PetWindowColorKey). It is now only the fallback for
        // machines where the DWM alpha composite does not behave; the default is alpha.
        bool ownKey = PetLaunchArgs.Has("-ownck") || OwnsTransparencyByDefault;
        OwnsTransparency = ownKey;

        // Same profile as the reference scene: alpha transparency, always on top, and the
        // plugin's opacity hit-test so clicks on empty pixels reach the windows below.
        Controller.isTransparent = !ownKey;
        Controller.alphaValue = 1f;
        Controller.isTopmost = true;
        Controller.isBottommost = false;
        // Hit testing is never the plugin's job here.
        //  - Colour key: Windows keys the surface itself, so it decides pixel-exactly, with no
        //    code involved; the plugin's probe would fight that OS-level answer.
        //  - Alpha: the plugin's opacity probe samples the pixel under the cursor with
        //    ReadPixels, which on the BitBlt swapchain (required for DWM alpha) comes back opaque
        //    everywhere - the window would then swallow every click on the desktop.
        //    PetClickThrough answers the same question from the scene graph instead.
        Controller.hitTestType = UniWindowController.HitTestType.None;
        Controller.isHitTestEnabled = false;
        Controller.opacityThreshold = 0.1f;
        // Transparency mode (only meaningful when the plugin still owns the window).
        Controller.transparentType = colorKey
            ? UniWindowController.TransparentType.ColorKey
            : UniWindowController.TransparentType.Alpha;
        if (colorKey)
        {
            // Near-black magenta: no asset or UI colour in this project comes near it, so only
            // the camera clear colour is ever keyed out.
            Controller.keyColor = new Color32(1, 0, 1, 255);
        }
        Controller.autoSwitchCameraBackground = !ownKey;   // the colour-key path owns the clear colour
        if (cam != null) Controller.currentCamera = cam;

        if (canvasRoot != null) BuildDragHandle(canvasRoot);
        if (canvasRoot != null && canvasRoot.GetComponent<PetWindowKeeper>() == null)
            canvasRoot.gameObject.AddComponent<PetWindowKeeper>();
        // A background pet belongs in the notification area, not next to the user's apps: the
        // window loses its taskbar button (see PetWindowLayout) and gains a tray icon whose
        // right-click menu exits. See PetTrayIcon for the message plumbing.
        if (canvasRoot != null && canvasRoot.GetComponent<PetTrayIcon>() == null)
            canvasRoot.gameObject.AddComponent<PetTrayIcon>();
        if (canvasRoot != null && canvasRoot.GetComponent<PetWindowGeometryKeeper>() == null)
            canvasRoot.gameObject.AddComponent<PetWindowGeometryKeeper>();
        // A desktop-sized transparent surface at an uncapped frame rate is what pins the CPU;
        // PetPerformance installs the adaptive cap and drops the render features we do not use.
        if (canvasRoot != null) PetPerformance.Ensure(canvasRoot.gameObject);

        if (ownKey)
        {
            // Must run after the controller and the render settings so nothing overwrites the
            // clear colour afterwards. The guard re-asserts both every frame.
            PetWindowColorKey.Apply(cam);
            if (canvasRoot != null && canvasRoot.GetComponent<PetWindowColorKeyGuard>() == null)
                canvasRoot.gameObject.AddComponent<PetWindowColorKeyGuard>().target = cam;
        }
        else if (canvasRoot != null)
        {
            // The plugin arms transparency once; the DWM attributes it relies on are dropped
            // whenever Unity re-creates the swapchain. This guard re-asserts them.
            if (canvasRoot.GetComponent<PetWindowAlphaFix>() == null)
                canvasRoot.gameObject.AddComponent<PetWindowAlphaFix>();
            // ...and this one decides, per frame, whether the window should receive the click
            // at all. See PetClickThrough for why the plugin's pixel probe cannot do it.
            if (canvasRoot.GetComponent<PetClickThrough>() == null)
                canvasRoot.gameObject.AddComponent<PetClickThrough>();
        }
        // The host rectangle is configured once by PetWindowLayout.ConfigureHost; moving the
        // window here would only be overwritten and could flash the old frame at a new spot.
        return Controller;
    }

    /// <summary>Monitor rectangles in the plugin's virtual-desktop coordinates.</summary>
    private static List<Rect> MonitorRects()
    {
        var rects = PetMonitorInfo.Rects();
        if (rects.Count == 0)
            rects.Add(new Rect(0f, 0f, Display.main.systemWidth, Display.main.systemHeight));
        return rects;
    }

    /// <summary>
    /// A window parked fully outside every monitor can never be grabbed again. The old check
    /// only knew about Display.main, so a pet legitimately sitting on a secondary display was
    /// "rescued" back to the primary on every launch.
    /// </summary>
    public static void KeepOnScreen(UniWindowController win)
    {
        if (win == null) return;

        Vector2 size = win.windowSize;
        Vector2 pos = win.windowPosition;
        if (size.x < 1f || size.y < 1f) return;

        var rects = MonitorRects();
        const float minVisible = 60f;
        bool visible = false;
        foreach (var r in rects)
        {
            float ix = Mathf.Min(pos.x + size.x, r.xMax) - Mathf.Max(pos.x, r.xMin);
            float iy = Mathf.Min(pos.y + size.y, r.yMax) - Mathf.Max(pos.y, r.yMin);
            if (ix >= minVisible && iy >= minVisible) { visible = true; break; }
        }
        if (visible) return;

        // Recentre on the monitor the window is closest to, not always the primary one.
        Vector2 centre = pos + size * 0.5f;
        Rect best = rects[0];
        float bestDist = float.PositiveInfinity;
        foreach (var r in rects)
        {
            float dx = Mathf.Max(Mathf.Max(r.xMin - centre.x, 0f), centre.x - r.xMax);
            float dy = Mathf.Max(Mathf.Max(r.yMin - centre.y, 0f), centre.y - r.yMax);
            if (dx * dx + dy * dy < bestDist) { bestDist = dx * dx + dy * dy; best = r; }
        }
        win.windowPosition = new Vector2(best.center.x - size.x * 0.5f, best.center.y - size.y * 0.5f);
        Debug.Log("[PetWindowBootstrap] window was off screen (" + pos + "), recentred to " + win.windowPosition);
    }

    /// <summary>
    /// The host window is now a permanent full-desktop surface. The saved size/position belong
    /// to the logical pet rectangle inside it, so restoration is owned by PetWindowLayout.
    /// </summary>
    public static void RestoreGeometry(UniWindowController win, PetConfig cfg)
    {
        if (win == null || cfg == null) return;
        var layout = PetWindowLayout.Instance;
        if (layout != null) layout.ConfigureHost(win, cfg);
        else Debug.LogWarning("[PetWindowBootstrap] RestoreGeometry called before PetWindowLayout exists");
    }

    /// <summary>"Root/Child/Leaf" for logs.</summary>
    public static string PathOf(Transform t)
    {
        if (t == null) return "?";
        string path = t.name;
        while (t.parent != null)
        {
            t = t.parent;
            path = t.name + "/" + path;
        }
        return path;
    }

    /// <summary>
    /// Invisible image stretched over the whole canvas and placed behind every panel:
    /// it is what a left-drag on the character actually grabs.
    /// </summary>
    private static void BuildDragHandle(Transform canvasRoot)
    {
        if (canvasRoot.Find("WindowMoveHandle") != null)
        {
            DragHandleReady = true;
            return;
        }

        var go = new GameObject("WindowMoveHandle", typeof(RectTransform), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(canvasRoot, false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        var img = go.GetComponent<Image>();
        // Alpha 0 keeps it invisible but still raycastable: uGUI hit-tests the rect, and the
        // window itself stays transparent because nothing is actually painted. The handle below
        // throws away presses that are not on the character, so this rect never becomes a
        // grabbable "window" from the user's point of view.
        img.color = new Color(0f, 0f, 0f, 0f);
        img.raycastTarget = true;

        var handle = go.AddComponent<PetBodyDragHandle>();
        handle.dragSmooth = 15f;
        go.AddComponent<PetDragBridge>();

        // Behind every other UI element, so buttons and panels keep their clicks.
        rt.SetAsFirstSibling();
        DragHandleReady = true;
    }
}

/// <summary>
/// Feeds the window-drag state to the avatar so the "being carried" animation plays.
/// The animator cannot detect it by itself any more: the full-canvas drag handle makes
/// EventSystem report "pointer over UI" everywhere, which suppresses its old click check.
/// </summary>
public class PetDragBridge : MonoBehaviour
{
    private PetBodyDragHandle handle;
    private AvatarAnimatorController animator;
    private float nextAnimatorLookup;

    void Update()
    {
        if (handle == null)
        {
            handle = GetComponent<PetBodyDragHandle>();
            if (handle == null) return;
        }
        if (animator == null)
        {
            // The animator is injected with the VRM after startup; retry at a low cadence
            // instead of walking the scene on every frame while the model is loading.
            if (Time.unscaledTime < nextAnimatorLookup) return;
            nextAnimatorLookup = Time.unscaledTime + 0.25f;
            animator = FindObjectOfType<AvatarAnimatorController>();
            if (animator == null) return;
        }
        animator.SetDraggingExternal(handle.IsDragging);
    }
}

/// <summary>
/// Re-applies the "always on top" style after whatever cleared it.
///
/// The window is created topmost, but several things can undo the WS_EX_TOPMOST bit later:
/// Unity's own window re-creation, the plugin's DWM re-attach when transparency or the size
/// changes, and AvatarWindowHandler calling SetWindowPos(... NOTOPMOST ...) from the saved
/// settings. None of them report back, so the only reliable fix is a cheap periodic check that
/// repairs the state when the OS says it is no longer topmost.
/// </summary>
public class PetWindowKeeper : MonoBehaviour
{
    public float checkInterval = 1f;
    /// <summary>How often the cheap Win32 z-order check runs (no DWM / no window-title reads).</summary>
    public float zOrderInterval = 0.4f;

    private float nextCheck;
    private float nextZOrderCheck;
    private float lastPromoteLogAt;
    private int ownPid;
    private Kirurobo.UniWindowController win;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const uint GW_HWNDPREV = 3;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(
        IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(
        string className, string windowName);

    void Update()
    {
        float now = Time.unscaledTime;
        if (now >= nextZOrderCheck)
        {
            nextZOrderCheck = now + Mathf.Max(0.1f, zOrderInterval);
            GuardZOrder();
        }
        if (now < nextCheck) return;
        nextCheck = now + checkInterval;

        if (win == null)
        {
            win = PetWindowBootstrap.Controller;
            if (win == null) win = FindObjectOfType<Kirurobo.UniWindowController>();
        }
        if (win == null) return;

        bool wantTopmost = true;
        var save = SaveLoadHandler.Instance;
        if (save != null) wantTopmost = save.data.isTopmost;

        // The plugin's cached flag can claim "topmost" after the OS dropped WS_EX_TOPMOST, so the
        // real repair lives in GuardZOrder() (native style + z-order). Keep this for plugin state.
        if (wantTopmost && !win.isTopmost) win.isTopmost = true;
        // The colour-key path owns transparency at the OS level (LWA_COLORKEY) and keeps the
        // plugin's isTransparent=false on purpose. Re-enabling the plugin here would composite an
        // additive surface over the key colour and bring back the "invisible on white" bug.
        if (!PetWindowBootstrap.OwnsTransparency && !win.isTransparent) win.isTransparent = true;

        // There used to be a monitor-change watcher here that re-issued the layered window when
        // the pet crossed screens. It is gone on purpose: the window now covers the whole virtual
        // desktop and never moves, so no crossing ever happens. It was also harmful - re-issuing
        // meant SetTransparentType(), which internally clears the glass margins and sets them
        // again, so it produced exactly one white frame every time it fired.
        if (!PetWindowBootstrap.OwnsTransparency) PetWindowAlphaFix.ReapplyNow();
    }

    /// <summary>
    /// Keeps the pet as the topmost window for real, not just in the plugin's bookkeeping.
    ///
    /// Problems this fixes:
    ///  - something clears WS_EX_TOPMOST (window re-creation, another component); the cached
    ///    plugin flag still says true, so the old check never noticed.
    ///  - the window is topmost but ranks BELOW another topmost window that overlaps it. The
    ///    Windows taskbar (Shell_TrayWnd / Shell_SecondaryTrayWnd) is topmost too and Explorer
    ///    promotes it whenever Start / a taskbar flyout is used, which left the lying-on-taskbar
    ///    pet and the panel behind the black taskbar bar.
    /// A repeated Windows.Position(HWND_TOPMOST) moves the pet to the top of the topmost band.
    /// Popups that must stay above the pet (our tray menu, tooltips, IME candidates, shell
    /// flyouts / Start / taskbar thumbnails) are skipped so we never cover them.
    /// </summary>
    private void GuardZOrder()
    {
        if (Application.isEditor) return;
        if (ownPid == 0) ownPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        bool wantTopmost = true;
        var save = SaveLoadHandler.Instance;
        if (save != null) wantTopmost = save.data.isTopmost;
        if (!wantTopmost) return;

        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return;

        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_TOPMOST) == 0)
        {
            PromoteTopmost(hwnd, "WS_EX_TOPMOST was missing");
            return;
        }
        if (IsCoveredByOtherWindow(hwnd))
            PromoteTopmost(hwnd, "raised above overlapping topmost window (taskbar?)");
    }

    private void PromoteTopmost(IntPtr hwnd, string why)
    {
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (Time.unscaledTime - lastPromoteLogAt >= 2f)
        {
            lastPromoteLogAt = Time.unscaledTime;
            Debug.Log("[Topmost] re-asserted: " + why);
        }
    }

    private bool IsCoveredByOtherWindow(IntPtr hwnd)
    {
        RECT my;
        if (!GetWindowRect(hwnd, out my)) return false;

        var sb = new StringBuilder(96);
        IntPtr cur = GetWindow(hwnd, GW_HWNDPREV);
        int guard = 0;
        while (cur != IntPtr.Zero && guard++ < 96)
        {
            if (IsWindowVisible(cur))
            {
                RECT r;
                if (GetWindowRect(cur, out r) &&
                    r.Right > r.Left && r.Bottom > r.Top &&
                    r.Left < my.Right && r.Right > my.Left &&
                    r.Top < my.Bottom && r.Bottom > my.Top)
                {
                    uint pid;
                    GetWindowThreadProcessId(cur, out pid);
                    if (pid != ownPid)
                    {
                        sb.Length = 0;
                        GetClassNameW(cur, sb, sb.Capacity);
                        if (!ShouldStayAbove(sb.ToString()))
                            return true;
                        // A shell popup / menu is above the pet on purpose: leave it alone until
                        // it closes rather than promoting the pet over it right now.
                        return false;
                    }
                }
            }
            cur = GetWindow(cur, GW_HWNDPREV);
        }
        return false;
    }

    private static bool ShouldStayAbove(string cls)
    {
        if (string.IsNullOrEmpty(cls)) return false;
        if (cls == "#32768") return true;                    // popup menus (tray menu, context menu)
        if (cls == "tooltips_class32") return true;
        if (cls == "IME" || cls == "MSCTFIME UI" || cls == "ForegroundStaging") return true;
        if (cls == "ThumbnailDeviceHelperWnd") return true;
        if (cls.StartsWith("XamlExplorerHostIslandWindow")) return true;   // Start / flyouts / alt-tab
        if (cls == "ShellExperienceHost" || cls == "Start" || cls == "SearchHost" ||
            cls == "Windows.UI.Core.CoreWindow" || cls == "TaskListThumbnailWnd" ||
            cls == "MultitaskingViewFrame") return true;
        return false;
    }
}

/// <summary>
/// Persists the pet window's size AND position.
///
/// Zoom, dragging, the settings panel and the window-sitting animation all move/resize the
/// same window from different places, so instead of chasing every call site this watches the
/// actual window rectangle and writes it to pet-config.json shortly after it settles. While a
/// panel is hosted the window belongs to the monitor, so those temporary full-screen values
/// are deliberately skipped — otherwise the next launch would open a screen-sized pet.
///
/// The config is reloaded on each write so settings saved by other panels in the meantime are
/// not rolled back by a stale in-memory copy.
/// </summary>
public class PetWindowGeometryKeeper : MonoBehaviour
{
    private const float PollInterval = 0.2f;
    private const float SaveDelay = 0.8f;

    private UniWindowController win;
    private AvatarHideHandler edgeHandler;
    private Vector2 lastSize, lastPos;
    private bool baseline;
    private bool dirty;
    private float dirtyAt;
    private float nextPoll;

    void Update()
    {
        if (win == null)
        {
            win = PetWindowBootstrap.Controller;
            if (win == null) win = FindObjectOfType<UniWindowController>();
            return;
        }

        if (Time.unscaledTime < nextPoll) { FlushIfDue(); return; }
        nextPoll = Time.unscaledTime + PollInterval;

        // Edge-cling (and its developer preview) temporarily parks the pet past the border.
        // Persisting that transient position would make the next launch start hugging the
        // edge, so the saved resting spot stays wherever it was before the cling.
        if (edgeHandler == null) edgeHandler = FindObjectOfType<AvatarHideHandler>();
        if (edgeHandler != null && edgeHandler.IsEdgeBusy) { FlushIfDue(); return; }

        // The host rectangle never changes; persist the logical pet rectangle instead.
        var layout = PetWindowLayout.Instance;
        Vector2 size = layout != null ? layout.PetSize : win.windowSize;
        Vector2 pos = layout != null ? layout.PetOrigin : win.windowPosition;
        if (size.x < 1f || size.y < 1f) return;

        if (!baseline)
        {
            lastSize = size;
            lastPos = pos;
            baseline = true;
            Debug.Log("[PetWindowGeometry] baseline " + size + " @ " + pos);
            return;
        }

        if ((size - lastSize).sqrMagnitude > 1f || (pos - lastPos).sqrMagnitude > 1f)
        {
            lastSize = size;
            lastPos = pos;
            dirty = true;
            dirtyAt = Time.unscaledTime;
        }
        FlushIfDue();
    }

    private void FlushIfDue()
    {
        if (dirty && Time.unscaledTime - dirtyAt >= SaveDelay) Flush();
    }

    private void Flush()
    {
        if (!dirty || !baseline) return;
        dirty = false;

        var cfg = PetConfig.Load();
        cfg.windowWidth = Mathf.RoundToInt(lastSize.x);
        cfg.windowHeight = Mathf.RoundToInt(lastSize.y);
        cfg.windowX = Mathf.RoundToInt(lastPos.x);
        cfg.windowY = Mathf.RoundToInt(lastPos.y);
        cfg.Save();
        Debug.Log("[PetWindowGeometry] saved " + cfg.windowWidth + "x" + cfg.windowHeight +
                  " @ " + cfg.windowX + "," + cfg.windowY);
    }

    /// <summary>
    /// Read the live rectangle on exit instead of relying on the 0.2s poll: a wheel notch
    /// followed by a quick quit could otherwise be lost before the next sample.
    /// </summary>
    private void CaptureOnExit()
    {
        if (edgeHandler == null) edgeHandler = FindObjectOfType<AvatarHideHandler>();
        if (edgeHandler != null && edgeHandler.IsEdgeBusy) return;
        var layout = PetWindowLayout.Instance;
        Vector2 size = layout != null ? layout.PetSize : (win != null ? win.windowSize : Vector2.zero);
        Vector2 pos = layout != null ? layout.PetOrigin : (win != null ? win.windowPosition : Vector2.zero);
        if (size.x < 1f || size.y < 1f) return;
        lastSize = size;
        lastPos = pos;
        baseline = true;
        dirty = true;
    }

    void OnApplicationQuit() { CaptureOnExit(); Flush(); }
    void OnDisable() { Flush(); }
}
