using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One single window covering the UNION of every monitor: a transparent, topmost, borderless
/// surface sized to the whole virtual desktop, with the character and its panels laid out inside
/// it in screen pixels. This is what makes carrying the pet from one screen to another a pure
/// content move - the window itself never moves or resizes, so DWM never hands out a fresh
/// surface and there is nothing to flash, clip or re-arm mid-drag.
///
/// The earlier design covered only the pet's current monitor and re-positioned the window with
/// SetWindowPos when the pet crossed screens. Every such move rebuilt the DWM surface: a white
/// frame while it was re-armed, and - when the two monitors differed in size - a client area that
/// could stay stale, showing the character gone and the screen white. The cost of following the
/// character that way was far higher than simply covering one more monitor.
///
/// This must not be confused with an even earlier design that kept a full-desktop back-buffer but
/// clipped the *visible* area with SetWindowRgn. That clip was the source of its artefacts (a
/// region recomputed while dragging, black rims, one-frame lag, a camera viewport forced to track
/// it). Here there is no region at all: client == window == virtual desktop, and empty corners of
/// a non-rectangular monitor layout are simply transparent pixels the DWM composite discards.
///
/// The character is a logical rectangle (<see cref="petOrigin"/>/<see cref="petSize"/>) in
/// virtual-desktop pixels. Moving it moves the camera, not the window, so dragging is pixel
/// exact and the desktop is never re-composited.
/// </summary>
public class PetWindowLayout : MonoBehaviour
{
    public static PetWindowLayout Instance { get { return instance; } }
    private static PetWindowLayout instance;

    public Canvas canvas;
    public Camera cam;
    public float panelWidth = PetUIFactory.PanelWidth;

    [Tooltip("Gap between the character and the panel when it opens.")]
    public float panelGap = 14f;

    private Kirurobo.UniWindowController win;
    private CanvasScaler scaler;

    private Vector2 baseSize = new Vector2(380f, 540f);
    private Vector2 petSize = new Vector2(380f, 540f);
    private Vector2 petOrigin;
    private Vector2 hostPos;
    private Vector2 hostSize;
    private float baseOrtho = 1.1f;
    private bool configured;
    private bool expanded;

    // The launcher starts the player with -screen-width/-monitor so Unity Personal's splash
    // render inside exactly one monitor. Expanding to the whole virtual desktop in Start() used
    // to happen while that splash was doing its final ~0.3s fade, so the fading logo inherited
    // the new 5120x1440 window and covered both screens. Keep the launcher's window geometry
    // until the fade is over, then reshape once.
    private bool startupConfined;
    private float expandAfter;
    // The Personal splash is still fading when the scene starts. Shrinking the window to the
    // compact host during that fade makes the "Made with Unity" splash visibly collapse into
    // the small window, so wait a brief beat after splash end before the one startup reshape.
    // Kept short (was 3 s) because black delay after the splash is the dominant startup cost.
    private const float SplashFadeGrace = 0.15f;

    // ---- compact host ---------------------------------------------------------
    // The host window hugs the character instead of covering the whole virtual desktop, and it
    // follows the pet when the pet moves. This is the single biggest runtime cost lever: a DWM
    // per-pixel-alpha window is composited over its ENTIRE rectangle on every presented frame,
    // so a desktop-sized host (5120x1440 here = 7.4 Mpx) made DWM blend 7.4 Mpx per pet frame no
    // matter that the character only covers ~120 kpx - the reason videos and games stuttered
    // while the pet was on screen. Small-window pets (Shimeji / VPet / Electron pets) all work
    // this way; the earlier design avoided moving the window only because its monitor-tracking
    // reshape re-created the swapchain. A pure move keeps the existing surface, so that trade is
    // gone.
    //
    // The three pads cover everything drawn outside the logical pet rectangle while no panel is
    // open: the right-click menu beside the head (about 105 px past the pet's right edge), the
    // toast under the feet / above the head (378 px wide), the reach gesture and the lying poses,
    // whose silhouette is wider than the standing rectangle. The bottom/top pads are also large
    // enough to hold a ragdoll-dragged leg or arm swung past the standing rectangle, so the feet
    // and hands are never clipped by the host window edge while dragging (a fixed, generous pad
    // avoids the visible swapchain rebuild that a mid-drag window resize would otherwise cause).
    private const float HostPadX = 200f;
    private const float HostPadTop = 220f;
    private const float HostPadBottom = 260f;
    // Room reserved beside / above an open panel: panel gap (26) + margin (8) + pop overshoot.
    private const float PanelHostGap = 26f;
    private const float PanelHostExtra = 40f;

    // A panel open callback waits for Unity to pick up the resized window (Screen reports the
    // new client area one message-loop later) before it places the card against the canvas.
    private System.Action pendingSettle;
    private int settleFrames;
    // After a resize, keep re-asserting the DWM glass attributes for a few frames: Unity
    // processes its own WM_SIZE one frame later and that swapchain rebuild can drop them again.
    private float rearmUntil;
    // Closing a panel shrinks the host back to the compact rect. Unity only adopts the new
    // client size on its next message loop, so a visible resize + same-frame ApplyView made one
    // frame render with mismatched surface/camera (the character blinked away and came back).
    // The shrink therefore runs at end-of-frame with the window briefly hidden until the new
    // surface has been rendered once; see ShrinkAfterClose.
    private bool shrinkPending;
    private bool resizeHidden;
    private Coroutine shrinkRoutine;
    // Opening a panel grows the host to the expanded rectangle (roughly doubles the client
    // size). Just like the shrink, a visible resize makes Unity rebuild the swapchain a frame
    // later, so the very frame the enlarged surface is first composited can be blank/mismatched
    // and the character blinks away. ExpandAfterOpen mirrors the shrink transition: snapshot
    // cover, hide, resize, render one frame at the new size, then show.
    private bool expandPending;
    private Coroutine expandRoutine;
    // Silent sign-in start keeps the window hidden while the compact host reshapes. A hidden
    // window gets no WM_SIZE / swapchain rebuild, so the tray's later ShowWindow emits no
    // WM_SIZE either (the native rect already matches) and Unity keeps rendering at the
    // splash size - the pet is off-surface and only the transparent frame is visible.
    // Defer that first reshape until the window is shown, then follow Screen until it syncs.
    private bool pendingShownResize;
    private float shownRepairUntil;
    private float shownRepairStepAt;
    private int shownRepairStep;
    private float screenCheckAt;
    // Windows rescales a PerMonitorV2 window when it crosses between monitors with different
    // DPI (e.g. 150% primary -> 125% secondary = x5/6). WM_DPICHANGED is swallowed in the
    // WndProc hook to stop the suggested-rect flicker, but the native client then disagrees
    // with Unity's Screen/swapchain until we re-assert the fixed physical host rect, which
    // emits a WM_SIZE and lets Unity rebuild its surface.
    private bool dpiResizePending;

    // Vertical correction applied to the character on screen only, in desktop pixels, positive =
    // down. A pose is authored around the rig's own origin, not around the pet rectangle: the
    // window-sit lay clip keeps the hips at standing height (it has no root translation), so the
    // body ends up hovering above whatever edge the feet reached. Shifting the camera instead of
    // petOrigin keeps the logical rectangle - and with it the taskbar probe, the drag handle and
    // panel anchoring - meaning exactly what it did before.
    private float poseOffset;
    private float poseOffsetTarget;
    // Roll of the camera around its own viewing axis. The canvas is ScreenSpaceOverlay, so this
    // tilts the 3D pet without rotating a single UI pixel. Negative camera roll renders the
    // character rotated counter-clockwise (the camera basis turns the other way).
    private float poseRoll;
    private float poseRollTarget;

    // Client rectangle versus window rectangle. With -popupwindow (and the borderless fallback)
    // both are identical; keeping the difference lets a frame that Windows re-adds still map the
    // camera correctly instead of shifting the character.
    private Vector2 clientSize;
    private float frameLeft, frameTop, frameBottom, frameRight;
    private bool loggedFrame;
    private IntPtr frameHwnd;
    private float frameNextAt;

    private IntPtr styledHwnd;
    private float styleNextAt;
    private IntPtr sizedHwnd;
    private float nextHostCheck;
    private float dpiLogAt;
    private float driftLogAt;

    // Measured world height of the character, locked after the model loads. The camera is scaled
    // from it so one pet pixel stays one screen pixel: whatever rig the VRM uses, filling
    // petSize.y of the desktop is what the saved rectangle means.
    private float modelUnits;
    private const float CharacterFill = 0.98f;
    private Transform measuredModel;
    private Vector3 bboxOffset;      // bounds.center - model.position, measured once
    private bool bboxMeasured;
    // Renderer cache is scoped to the model it was collected for. On a model swap the old
    // GameObject is Destroy()'d (deferred to end of frame) while the new one is already live,
    // so a time-only cache can measure the dying avatar - or nothing at all - and lock ortho
    // at baseOrtho / the old avatar's height, shrinking the character when the panel closes.
    private Transform petRendererRoot;
    private float boundsRetryUntil;
    private static readonly bool DebugView = PetLaunchArgs.Has("-viewdiag");
    private float nextViewLog;

    public bool IsExpanded { get { return expanded; } }
    public bool IsTransitioning { get { return pendingSettle != null; } }

    /// <summary>
    /// True while the host window is being reshaped/re-shown for a panel open/close, or before
    /// Unity has adopted the new client size in Screen/camera projection. During those frames
    /// hostPos, clientSize and Screen dimensions disagree, so WorldToDesktop returns a
    /// half-applied mapping. Anything that anchors the character in desktop pixels (the taskbar
    /// seat) must leave its calibrated offset untouched until this is false again - otherwise
    /// opening a panel shifts the pet for a moment and then eases it back to the bar.
    /// </summary>
    public bool IsHostTransitioning
    {
        get
        {
            if (!configured) return false;
            if (expandPending || expandRoutine != null || shrinkPending || shrinkRoutine != null ||
                resizeHidden || pendingSettle != null || startupConfined)
                return true;
            int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
            return Mathf.Abs(Screen.width - wantW) > 1 || Mathf.Abs(Screen.height - wantH) > 1;
        }
    }

    public Vector2 PetOrigin
    {
        get { return petOrigin; }
        set { SetPetRect(value, petSize); }
    }

    public void MovePetBy(Vector2 desktopDelta)
    {
        if (desktopDelta.sqrMagnitude < 0.0001f) return;
        SetPetRect(petOrigin + desktopDelta, petSize);
    }

    public Vector2 PetSize { get { return petSize; } }
    public Vector2 PetBaseSize { get { return baseSize; } }
    public float Zoom { get { return petSize.y / Mathf.Max(1f, baseSize.y); } }
    public Vector2 HostPosition { get { return hostPos; } }
    public Vector2 HostSize { get { return hostSize; } }

    /// <summary>
    /// How far the visible character is pushed down on screen (desktop pixels) without moving its
    /// logical rectangle. Set by the sitting poses that are authored at standing hip height;
    /// it eases in so the body slides onto an edge instead of teleporting.
    /// </summary>
    public float PoseOffsetPx
    {
        get { return poseOffsetTarget; }
        set { poseOffsetTarget = value; }
    }

    /// <summary>
    /// Called by VRMLoader right after a model swap (or restoring the baked model). Forces the
    /// next ApplyView to measure the NEW avatar's height and bounds from its own renderers,
    /// instead of reusing a cached renderer list / measured height from the previous avatar.
    /// </summary>
    public void InvalidateModelBounds()
    {
        measuredModel = null;
        modelUnits = 0f;
        bboxMeasured = false;
        bboxOffset = Vector3.zero;
        petRendererRefreshAt = 0f;
        petRendererRoot = null;
        petRenderers.Clear();
        boundsRetryUntil = 0f;
        if (configured) ApplyView();
    }

    /// <summary>
    /// Drop any taskbar-lay seat shift / camera roll immediately and re-apply the view, so an
    /// active-ragdoll drag starts from a clean upright camera and the mapping stays stable
    /// throughout the drag (no camera unroll crossing the cursor mid-drag).
    /// </summary>
    public void ResetPoseForRagdoll()
    {
        poseOffset = 0f;
        poseOffsetTarget = 0f;
        poseRoll = 0f;
        poseRollTarget = 0f;
        ApplyView();
    }

    /// <summary>
    /// Places the body in one frame, with no easing. The reference project calls
    /// animator.Update(0f) and MoveWindow before the frame is presented for exactly this reason:
    /// a ledge sit should already be on the ledge when the pose first becomes visible, not lie
    /// down in mid-air and slide there afterwards.
    /// </summary>
    public void SnapPoseOffset(float px)
    {
        poseOffsetTarget = px;
        poseOffset = px;
        if (configured) ApplyView();
    }

    /// <summary>Camera roll in degrees. Negative values render the character rotated
    /// counter-clockwise. Eased like <see cref="PoseOffsetPx"/> so the tilt blends with the pose.</summary>
    public float PoseRollDeg
    {
        get { return poseRollTarget; }
        set { poseRollTarget = value; }
    }

    /// <summary>
    /// The offset that is on screen RIGHT NOW, which lags <see cref="PoseOffsetPx"/> while it
    /// eases. Callers that measure something in desktop pixels have to subtract this one, not the
    /// target, or a measurement taken mid-ease corrects for a shift that has not been applied yet.
    /// </summary>
    public float PoseOffsetAppliedPx
    {
        get { return poseOffset; }
    }

    /// <summary>
    /// Kept for source compatibility with <see cref="PetClipContributor"/>. The visible area is
    /// the whole desktop again, so there is no clip for a UI root to contribute to.
    /// </summary>
    public static void RegisterClip(RectTransform rt) { }
    public static void UnregisterClip(RectTransform rt) { }

    // --- Win32 -------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_BORDER = 0x00800000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_VISIBLE = 0x10000000;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOSIZE = 0x0001;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_SIZE = 0x0005;

    void Awake()
    {
        instance = this;
        PetVisibility.Shown += OnPetShownAgain;
    }

    void OnDestroy()
    {
        PetVisibility.Shown -= OnPetShownAgain;
        if (instance == this) instance = null;
    }

    public void Init(Canvas canvasRef, Camera cameraRef)
    {
        canvas = canvasRef;
        cam = cameraRef;
        scaler = canvasRef != null ? canvasRef.GetComponent<CanvasScaler>() : null;
        if (cam != null) baseOrtho = cam.orthographicSize;
    }

    /// <summary>Configure the compact host around the pet and restore the pet rectangle.</summary>
    public void ConfigureHost(Kirurobo.UniWindowController controller, PetConfig cfg)
    {
        win = controller;
        if (win == null) win = FindObjectOfType<Kirurobo.UniWindowController>();

        configured = true;
        RestorePetRect(cfg);          // petOrigin decides where the character starts

        // The host is a compact rectangle around the character (plus the room an open panel
        // needs) and it follows the pet. See the compact-host note at the top of the class.
        //
        // Do NOT position via win.windowPosition: the plugin's coordinate system has its origin
        // at the MAIN MONITOR's BOTTOM-LEFT with Y UP (see its README), while hostPos is the
        // window's top-left in virtual-desktop pixels with Y DOWN. Plain Win32 SetWindowPos is
        // the only writer of hostPos/hostSize now.
        //
        // Startup is the exception: PetSplashHost has already sized the window to a small
        // splash box. Update() switches to the compact host once the splash is gone.
        if (Application.isEditor)
        {
            Rect want = DesiredHostRect();
            hostPos = new Vector2(want.xMin, want.yMin);
            hostSize = new Vector2(want.width, want.height);
        }
        else
        {
            ConfigureStartupHost();
        }

        // -popupwindow already gives a borderless window; this is just a fallback.
        EnsureBorderless(true);
        ApplyHostRect(true);
        frameNextAt = 0f;
        RefreshFrame();
        ApplyView();
        Debug.Log("[PetWindowLayout] host: pos=" + hostPos + " size=" + hostSize +
                  " pet=" + petOrigin + " " + petSize + " screen=" + Screen.width + "x" + Screen.height);
    }

    /// <summary>
    /// Startup host: keep the native window small around the pet while Unity's Personal splash
    /// fades. PetSplashHost already resized it to this rect in BeforeSplashScreen; using the same
    /// rect here avoids a second full-monitor swapchain allocation before the splash is gone.
    /// Once the splash fades, ExpandHostAfterSplash switches to the normal compact host.
    /// </summary>
    private void ConfigureStartupHost()
    {
        Vector2 centre = petOrigin + petSize * 0.5f;
        Rect monitor = NearestMonitor(centre);
        Rect splash = PetSplashHost.SplashRect(centre.x, centre.y,
            monitor.xMin, monitor.yMin, monitor.xMax, monitor.yMax);
        hostPos = new Vector2(splash.x, splash.y);
        hostSize = new Vector2(splash.width, splash.height);
        startupConfined = true;
        expandAfter = Time.realtimeSinceStartup + SplashFadeGrace;
        Debug.Log("[PetWindowLayout] startup host kept small for splash: pos=" + hostPos +
                  " size=" + hostSize + " (Unity created " + Screen.width + "x" + Screen.height + ")");
    }

    private static Rect CurrentWindowRect()
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        RECT r;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out r) && r.Right > r.Left && r.Bottom > r.Top)
            return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

        // No native window yet: fall back to the launcher's / Unity's own screen size.
        return new Rect(0f, 0f, Mathf.Max(1f, Screen.width), Mathf.Max(1f, Screen.height));
    }

    /// <summary>The one reshape allowed once Unity's splash is gone: monitor-sized -> compact host.</summary>
    private void ExpandHostAfterSplash()
    {
        startupConfined = false;
        if (PetVisibility.IsVisible)
        {
            SyncHost();
            // The compact host has a different origin and height than the splash host. The camera
            // mapping (camera position, orthographic size and canvas scaler) is derived from hostPos
            // and the client size, so it MUST be rebuilt right here: without this the character was
            // still drawn with the monitor-sized mapping - shifted out of the small window and
            // scaled down - until some later drag/zoom/panel happened to call ApplyView.
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();
        }
        else
        {
            // Silent sign-in start: PetSplashHost hid the window before the splash painted.
            // Resizing a hidden window leaves Unity's Screen/swapchain at the splash size with
            // no WM_SIZE to rebuild it, and ShowWindow later emits no WM_SIZE either because
            // the native rect no longer changes. Cache the rect and make the REAL visible
            // resize once the tray shows the pet (OnPetShownAgain).
            SyncHostLogical();
            pendingShownResize = true;
        }
        Debug.Log("[PetWindowLayout] post-splash compact host: pos=" + hostPos + " size=" + hostSize +
                  " screen=" + Screen.width + "x" + Screen.height +
                  (pendingShownResize ? " (hidden; deferred to tray show)" : ""));
    }

    /// <summary>Cache the desired host rect without touching the native window or DWM surface.</summary>
    private void SyncHostLogical()
    {
        if (!configured || startupConfined) return;
        Rect want = DesiredHostRect();
        hostPos = new Vector2(Mathf.RoundToInt(want.x), Mathf.RoundToInt(want.y));
        hostSize = new Vector2(Mathf.RoundToInt(want.width), Mathf.RoundToInt(want.height));
    }

    /// <summary>
    /// Bounding rectangle of all monitors, in virtual-desktop pixels (Y down). This is the
    /// surface the window covers; empty corners of a non-rectangular layout simply stay transparent.
    /// </summary>
    private static Rect VirtualDesktop()
    {
        var rects = PetMonitorInfo.Win32Rects();
        if (rects.Count == 0)
            return new Rect(0f, 0f, Mathf.Max(1f, Display.main.systemWidth), Mathf.Max(1f, Display.main.systemHeight));
        Rect r = rects[0];
        for (int i = 1; i < rects.Count; i++)
        {
            r.xMin = Mathf.Min(r.xMin, rects[i].xMin);
            r.yMin = Mathf.Min(r.yMin, rects[i].yMin);
            r.xMax = Mathf.Max(r.xMax, rects[i].xMax);
            r.yMax = Mathf.Max(r.yMax, rects[i].yMax);
        }
        return r;
    }

    private void RestorePetRect(PetConfig cfg)
    {
        if (cfg != null)
            baseSize = new Vector2(Mathf.Clamp(cfg.windowWidth, 220f, 2400f), Mathf.Clamp(cfg.windowHeight, 260f, 2400f));
        petSize = baseSize;
        if (cfg != null && cfg.windowX.HasValue && cfg.windowY.HasValue)
        {
            petOrigin = new Vector2(cfg.windowX.Value, cfg.windowY.Value);
            KeepPetOnScreen();
        }
        else
        {
            Rect monitor = NearestMonitor(Vector2.zero);
            petOrigin = new Vector2(monitor.center.x - petSize.x * 0.5f, monitor.center.y - petSize.y * 0.5f);
        }
    }

    private void KeepPetOnScreen()
    {
        var rects = PetMonitorInfo.Win32Rects();
        if (rects.Count == 0) return;
        const float minVisible = 60f;
        foreach (var r in rects)
        {
            float ix = Mathf.Min(petOrigin.x + petSize.x, r.xMax) - Mathf.Max(petOrigin.x, r.xMin);
            float iy = Mathf.Min(petOrigin.y + petSize.y, r.yMax) - Mathf.Max(petOrigin.y, r.yMin);
            if (ix >= minVisible && iy >= minVisible) return;
        }
        Rect best = NearestMonitor(petOrigin + petSize * 0.5f);
        petOrigin = new Vector2(best.center.x - petSize.x * 0.5f, best.center.y - petSize.y * 0.5f);
    }

    private Rect[] monitorCache;
    private float monitorCacheAt;

    /// <summary>Monitor rectangles in virtual-desktop pixels (Y down), refreshed at most once a
    /// second so callers like the toast placement can ask every frame without paying for the
    /// reflection-based query each time.</summary>
    private Rect[] Monitors()
    {
        if (monitorCache == null || Time.unscaledTime >= monitorCacheAt)
        {
            monitorCache = PetMonitorInfo.Win32Rects().ToArray();
            monitorCacheAt = Time.unscaledTime + 1f;
        }
        return monitorCache;
    }

    /// <summary>
    /// Canvas-space rectangle of the host client area that is actually on a monitor. The host
    /// hugs the pet with fixed pads, so when the pet is parked on or under the taskbar those
    /// pads hang past the monitor; UI deciding "is there room below the pet" has to use this
    /// instead of the full canvas, or its card is drawn off-screen and never seen.
    /// </summary>
    public bool TryGetVisibleCanvasRect(out Rect rect)
    {
        rect = new Rect();
        if (!configured || canvas == null) return false;
        var rt = canvas.transform as RectTransform;
        if (rt == null) return false;
        float s = canvas.scaleFactor > 0.001f ? canvas.scaleFactor : 1f;
        Vector2 area = rt.rect.size;
        if (area.x < 1f || area.y < 1f) return false;

        float hostLeft = hostPos.x + frameLeft;
        float hostTop = hostPos.y + frameTop;
        float hostRight = hostLeft + area.x * s;
        float hostBottom = hostTop + area.y * s;
        float vLeft = hostLeft, vRight = hostRight, vTop = hostTop, vBottom = hostBottom;

        Rect[] monitors = Monitors();
        if (monitors != null && monitors.Length > 0)
        {
            Vector2 c = petOrigin + petSize * 0.5f;
            for (int i = 0; i < monitors.Length; i++)
            {
                Rect m = monitors[i];
                if (c.x < m.xMin || c.x > m.xMax || c.y < m.yMin || c.y > m.yMax) continue;
                vLeft = Mathf.Max(hostLeft, m.xMin);
                vRight = Mathf.Min(hostRight, m.xMax);
                vTop = Mathf.Max(hostTop, m.yMin);
                vBottom = Mathf.Min(hostBottom, m.yMax);
                break;
            }
        }
        if (vRight <= vLeft || vBottom <= vTop) return false;

        float left = (vLeft - hostLeft) / s - area.x * 0.5f;
        float right = (vRight - hostLeft) / s - area.x * 0.5f;
        float top = area.y * 0.5f - (vTop - hostTop) / s;
        float bottom = area.y * 0.5f - (vBottom - hostTop) / s;
        rect = Rect.MinMaxRect(left, bottom, right, top);
        return true;
    }

    private static Rect NearestMonitor(Vector2 point)
    {
        var rects = PetMonitorInfo.Win32Rects();
        if (rects.Count == 0)
            return new Rect(0f, 0f, Mathf.Max(1f, Display.main.systemWidth), Mathf.Max(1f, Display.main.systemHeight));
        Rect best = rects[0];
        float bestDist = float.PositiveInfinity;
        foreach (var r in rects)
        {
            float dx = Mathf.Max(Mathf.Max(r.xMin - point.x, 0f), point.x - r.xMax);
            float dy = Mathf.Max(Mathf.Max(r.yMin - point.y, 0f), point.y - r.yMax);
            float d = dx * dx + dy * dy;
            if (d < bestDist) { bestDist = d; best = r; }
        }
        return best;
    }

    void Update()
    {
        if (!configured) return;

        // A panel's open callback fires once Unity has seen the resized client area, so its
        // "park beside the pet" placement works against the new canvas rect instead of the old.
        // Wait until a host transition has actually re-showed the window: during the guarded
        // resize the old hostSize still equals Screen and would fire the callback too early.
        if (pendingSettle != null && !resizeHidden && expandRoutine == null && !expandPending)
        {
            settleFrames++;
            int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
            bool seen = Screen.width == wantW && Screen.height == wantH;
            if (seen || settleFrames >= 4)
            {
                var cb = pendingSettle;
                pendingSettle = null;
                if (cb != null) cb();
            }
        }

        // Re-assert the alpha surface for a few frames after a resize (Unity applies the new
        // client size on its next message pump and may reset the glass attributes then).
        if (rearmUntil > 0f)
        {
            if (Time.unscaledTime <= rearmUntil) PetWindowAlphaFix.ReapplyNow(true);
            else rearmUntil = 0f;
        }
        if (dpiResizePending && PetVisibility.IsVisible)
        {
            dpiResizePending = false;
            // Windows rescaled the native client across monitors with different DPI while
            // WM_DPICHANGED was swallowed. Re-assert the exact physical host rect so Unity
            // receives a WM_SIZE and rebuilds Screen/swapchain at the same size the camera uses.
            ApplyHostRect(true);
            PetWindowAlphaFix.ReapplyNow(true, true);
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();
            rearmUntil = Time.unscaledTime + 0.3f;
            Debug.Log("[PetWindowLayout] restored physical host after DPI crossing: " +
                      hostPos + " " + hostSize + " screen=" + Screen.width + "x" + Screen.height);
        }
        if (shownRepairUntil > 0f) StepShownRepair();

        // Deferred compact reshape: the splash is gone by now, so shrinking the window cannot
        // squash the "Made with Unity" fade.
        if (startupConfined && Time.realtimeSinceStartup >= expandAfter &&
            (!Application.isShowingSplashScreen || Time.realtimeSinceStartup >= expandAfter + 1.5f))
            ExpandHostAfterSplash();

        // Only runs while a pose offset is easing towards its target (a few hundred ms).
        StepPoseOffset();
        // A freshly imported VRM may not have evaluated its skinned mesh bounds on the very
        // first frame. Retry the measurement for a short window instead of leaving ortho at
        // baseOrtho (which visibly shrank the character when the settings panel closed).
        if (boundsRetryUntil > 0f)
        {
            if (Time.unscaledTime >= boundsRetryUntil) boundsRetryUntil = 0f;
            else ApplyView();
        }
        if (Time.unscaledTime >= screenCheckAt)
        {
            screenCheckAt = Time.unscaledTime + 2f;
            bool mismatch = Mathf.Abs(Screen.width - hostSize.x) > 1 ||
                            Mathf.Abs(Screen.height - hostSize.y) > 1;
            if (mismatch || Time.realtimeSinceStartup < 10f)
                Debug.Log("[ScreenCheck] screen=" + Screen.width + "x" + Screen.height +
                          " host=" + hostSize + " client=" + clientSize +
                          " visible=" + PetVisibility.IsVisible +
                          " transition=" + IsHostTransitioning);
        }

        // Window enumeration is not free, and nothing here needs a per-frame cadence: 4 Hz is
        // plenty to notice Unity recreating the native window or Windows re-adding a frame.
        if (Time.unscaledTime < nextHostCheck) return;
        nextHostCheck = Time.unscaledTime + 0.25f;

        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd == IntPtr.Zero) return;
        bool newHandle = hwnd != sizedHwnd;
        sizedHwnd = hwnd;
        if (newHandle)
        {
            frameNextAt = 0f;
            EnsureBorderless(true);
            ApplyHostRect(true);
            RefreshFrame();
            ApplyView();
        }
        else
        {
            if (Time.unscaledTime >= styleNextAt) EnsureBorderless(false);
            ReassertHostRect(hwnd);
        }
        // Last-resort self-heal: if Unity's render surface ever disagrees with the host while
        // the window is visible and settled (style rebuild, DWM reset, tray show racing splash),
        // force Screen.SetResolution through ApplyHostRect and re-map the camera.
        if (PetVisibility.IsVisible && shownRepairUntil <= 0f && dpiResizePending == false &&
            !PetBodyDragHandle.IsDragActive && !startupConfined && !resizeHidden &&
            expandPending == false && expandRoutine == null &&
            shrinkPending == false && shrinkRoutine == null && pendingSettle == null &&
            (Mathf.Abs(Screen.width - hostSize.x) > 1 || Mathf.Abs(Screen.height - hostSize.y) > 1))
        {
            ApplyHostRect(true);
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();
        }
    }

    /// <summary>
    /// Called by the window-procedure subclass when Windows offers its DPI-change rectangle
    /// (WM_DPICHANGED). The message is swallowed there so neither Unity nor DefWindowProc
    /// rescales the fixed-pixel host; this only records the event, rate-limited, so a
    /// cross-monitor move is visible in the log without flooding it.
    ///
    /// Important: DO NOT re-arm DWM glass here. DwmExtendFrameIntoClientArea /
    /// DwmEnableBlurBehindWindow tear down and rebuild the window's composition surface,
    /// so calling them on a DPI crossing makes the transparent window flash opaque for a
    /// frame - and crossing a mixed-DPI boundary while dragging fires this repeatedly.
    /// Swallowing the message is enough; the DWM alpha surface stays intact.
    /// </summary>
    public void OnDpiChangedAbsorbed(IntPtr wParam)
    {
        dpiResizePending = true;
        if (Time.unscaledTime < dpiLogAt) return;
        dpiLogAt = Time.unscaledTime + 1f;
        int dpi = (int)(wParam.ToInt64() & 0xFFFF);
        Debug.Log("[PetWindowLayout] absorbed WM_DPICHANGED dpi=" + dpi +
                  " (restoring fixed host " + hostPos + " " + hostSize + ")" +
                  " screen=" + Screen.width + "x" + Screen.height);
    }

    /// <summary>
    /// Safety net for anything that still changes the native window rectangle behind the
    /// layout's back: put the host back on the cached rect instead of leaving the camera mapped
    /// to a client size that no longer matches. Skipped during the guarded open/close
    /// transitions (which reshape on purpose) and during a drag (where a mismatch is either a
    /// same-frame ordering artefact or the edge-pinned pose, never a persistent drift).
    /// </summary>
    private void ReassertHostRect(IntPtr hwnd)
    {
        if (startupConfined || resizeHidden || expandPending || expandRoutine != null ||
            shrinkPending || shrinkRoutine != null || pendingSettle != null) return;
        if (shownRepairUntil > 0f || !PetVisibility.IsVisible) return;
        if (PetBodyDragHandle.IsDragActive) return;

        RECT wr;
        if (!GetWindowRect(hwnd, out wr)) return;
        int wantX = Mathf.RoundToInt(hostPos.x), wantY = Mathf.RoundToInt(hostPos.y);
        int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
        int gotW = wr.Right - wr.Left, gotH = wr.Bottom - wr.Top;
        if (Mathf.Abs(wr.Left - wantX) <= 1 && Mathf.Abs(wr.Top - wantY) <= 1 &&
            Mathf.Abs(gotW - wantW) <= 1 && Mathf.Abs(gotH - wantH) <= 1) return;

        if (Time.unscaledTime >= driftLogAt)
        {
            driftLogAt = Time.unscaledTime + 1f;
            Debug.LogWarning("[PetWindowLayout] host rect changed externally (" + gotW + "x" + gotH +
                             " @ " + wr.Left + "," + wr.Top + ") -> restoring " + wantW + "x" + wantH +
                             " @ " + wantX + "," + wantY);
        }
        ApplyHostRect(true);
        frameNextAt = 0f;
        RefreshFrame();
        ApplyView();
    }

    /// <summary>
    /// Eases the pose offset towards its target. The exponential form has no overshoot and no
    /// state to reset, and it costs nothing once settled because the method returns immediately.
    /// </summary>
    private void StepPoseOffset()
    {
        bool offsetChanging = Mathf.Abs(poseOffset - poseOffsetTarget) >= 0.01f;
        bool rollChanging = Mathf.Abs(poseRoll - poseRollTarget) >= 0.05f;
        if (!offsetChanging && !rollChanging) return;

        float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.08f);
        if (offsetChanging)
        {
            poseOffset = Mathf.Lerp(poseOffset, poseOffsetTarget, k);
            if (Mathf.Abs(poseOffset - poseOffsetTarget) < 0.25f) poseOffset = poseOffsetTarget;
        }
        if (rollChanging)
        {
            poseRoll = Mathf.Lerp(poseRoll, poseRollTarget, k);
            if (Mathf.Abs(poseRoll - poseRollTarget) < 0.1f) poseRoll = poseRollTarget;
        }
        ApplyView();
    }

    /// <summary>
    /// Raised by PetVisibility right after ShowWindow(SW_SHOWNOACTIVATE). This is the first
    /// moment a silent-start window has been visible, so perform the deferred compact resize
    /// here (a real visible size change -> Unity emits WM_SIZE -> swapchain/Screen rebuild),
    /// re-arm DWM's per-pixel alpha on the fresh surface, and keep the camera mapping aligned
    /// until Screen catches up.
    /// </summary>
    private void OnPetShownAgain()
    {
        if (!configured) return;
        // Capture the flag BEFORE clearing it: SyncHost is a no-op when SyncHostLogical already
        // cached the target rect, so ApplyHostRect(true) is the only real visible resize here.
        bool wasDeferred = pendingShownResize;
        pendingShownResize = false;
        shownRepairUntil = Time.unscaledTime + 3f;
        shownRepairStep = 0;
        shownRepairStepAt = Time.unscaledTime;
        SyncHost();
        bool screenMismatch = Mathf.Abs(Screen.width - hostSize.x) > 1 ||
                              Mathf.Abs(Screen.height - hostSize.y) > 1;
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        RECT wr;
        bool rectMismatch = !GetWindowRect(hwnd, out wr) ||
                            Mathf.Abs((wr.Right - wr.Left) - hostSize.x) > 1 ||
                            Mathf.Abs((wr.Bottom - wr.Top) - hostSize.y) > 1;
        if (screenMismatch || (wasDeferred && rectMismatch)) ApplyHostRect(true);
        // Silent start kept the window SW_HIDE for its entire startup: Unity/DXGI can treat the
        // swapchain as occluded and skip Present, so even when Screen already matches hostSize
        // the visible surface stays empty (a transparent window outline with no model). Deliver
        // a real WM_SIZE now that the window is visible and force DWM alpha to re-arm on the
        // resulting surface - bypassing ReapplyNow's 0.8s throttle, which used to swallow this.
        if (hwnd != IntPtr.Zero)
        {
            int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
            PostMessageW(hwnd, WM_SIZE, IntPtr.Zero, new IntPtr((wantH << 16) | wantW));
        }
        PetWindowAlphaFix.ReapplyNow(true, true);
        frameNextAt = 0f;
        RefreshFrame();
        ApplyView();
        rearmUntil = Time.unscaledTime + 0.6f;
        Debug.Log("[PetWindowLayout] shown again: repaired host " + hostPos + " " + hostSize +
                  " screen=" + Screen.width + "x" + Screen.height +
                  " (forced visible WM_SIZE + alpha rearm)");
    }

    private void StepShownRepair()
    {
        if (Time.unscaledTime > shownRepairUntil) { shownRepairUntil = 0f; return; }
        int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
        bool synced = Mathf.Abs(Screen.width - wantW) <= 1 && Mathf.Abs(Screen.height - wantH) <= 1;
        if (shownRepairStep == 0)
        {
            // Give Unity's WM_SIZE handler a moment to adopt the resize done in OnPetShownAgain.
            if (Time.unscaledTime - shownRepairStepAt < 0.35f) return;
            if (!synced)
            {
                // Fallback: force a visible 4px resize away and back so a stuck swapchain must
                // rebuild. ReassertHostRect is suspended while shownRepairUntil is active.
                IntPtr hwnd = FindWindowW("UnityWndClass", null);
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, IntPtr.Zero,
                        Mathf.RoundToInt(hostPos.x), Mathf.RoundToInt(hostPos.y),
                        Mathf.Max(160, wantW - 4), Mathf.Max(160, wantH - 4),
                        SWP_NOZORDER | SWP_NOACTIVATE);
                shownRepairStep = 1;
                shownRepairStepAt = Time.unscaledTime;
            }
            else
            {
                shownRepairStep = 2;
                shownRepairStepAt = Time.unscaledTime;
            }
        }
        else if (shownRepairStep == 1 && Time.unscaledTime >= shownRepairStepAt + 0.15f)
        {
            ApplyHostRect(true);
            IntPtr hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero)
                PostMessageW(hwnd, WM_SIZE, IntPtr.Zero, new IntPtr((wantH << 16) | wantW));
            PetWindowAlphaFix.ReapplyNow(true, true);
            shownRepairStep = 2;
            shownRepairStepAt = Time.unscaledTime;
        }
        else if (shownRepairStep == 2)
        {
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();
            if (synced && Time.unscaledTime >= shownRepairStepAt + 0.5f)
            {
                // The new surface is live: arm DWM alpha unconditionally once more so the pet
                // is not left on an unarmed (transparent/black) composition surface.
                PetWindowAlphaFix.ReapplyNow(true, true);
                shownRepairUntil = 0f;
            }
        }
    }

    private void ApplyHostRect(bool resize)
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd == IntPtr.Zero) return;
        int wantX = Mathf.RoundToInt(hostPos.x), wantY = Mathf.RoundToInt(hostPos.y);
        int wantW = Mathf.RoundToInt(hostSize.x), wantH = Mathf.RoundToInt(hostSize.y);
        uint flags = SWP_NOZORDER | SWP_NOACTIVATE | (resize ? 0u : SWP_NOSIZE);

        SetWindowPos(hwnd, IntPtr.Zero, wantX, wantY, wantW, wantH, flags);

        // A re-shaped window gets a brand-new DWM surface. Re-arm the glass attributes in the
        // same frame, before DWM composites, otherwise the fresh surface is shown as an opaque
        // rectangle until the next periodic check sees the new handle. A pure MOVE (same size)
        // keeps the surface DWM already has: re-arming there - or even calling the DWM APIs
        // while dragging - would rebuild the whole composition surface on every drag frame.
        if (resize)
        {
            // On sign-in auto-start (-popupwindow + DWM glass) Unity does not always adopt an
            // external SetWindowPos resize: native client became 656x585 while Screen / the
            // swapchain stayed at the initial 719x540 (or 706x502), so the camera rendered
            // into a buffer of the wrong size and the character was composited out of view.
            // Deliver an explicit WM_SIZE on the next message pump so Unity's window proc
            // rebuilds Screen/swapchain at the exact client size. (Screen.SetResolution was
            // tried first but it moves the native window to the primary monitor's centre.)
            if (!Application.isEditor && (Screen.width != wantW || Screen.height != wantH))
            {
                Debug.Log("[PetWindowLayout] post WM_SIZE " + wantW + "x" + wantH +
                          " (screen=" + Screen.width + "x" + Screen.height + ")");
                PostMessageW(hwnd, WM_SIZE, IntPtr.Zero, new IntPtr((wantH << 16) | wantW));
            }
            PetWindowAlphaFix.ReapplyNow(true, true);
            rearmUntil = Time.unscaledTime + 0.15f;
        }
    }

    /// <summary>
    /// The window rectangle the host should occupy for the current pet rectangle and panel state.
    /// Pads are whole pixels so the window rect and hostPos/hostSize never disagree by a fraction.
    /// </summary>
    private Rect DesiredHostRect()
    {
        float left = petOrigin.x - HostPadX;
        float top = petOrigin.y - HostPadTop;
        float right = petOrigin.x + petSize.x + HostPadX;
        float bottom = petOrigin.y + petSize.y + HostPadBottom;
        if (expanded)
        {
            float scale = UiScale();
            float side = PetUIFactory.PanelWidth * scale + PanelHostGap + PetUIFactory.PanelMargin + PanelHostExtra;
            // Panels park their BOTTOM edge `lift` canvas units ABOVE the character's feet (see
            // PetPanelDrag.PlaceBesidePet) and grow upward up to PanelMaxHeight. The host top
            // must cover lift + the full card + margin + slack: otherwise the visible-area
            // clamp pushes the card down (it no longer sits raised beside the pet) and, when
            // the pet is parked on the taskbar, the card's top is clipped by the host edge.
            float lift = Mathf.Max(18f * scale, petSize.y * 0.14f);
            float panelH = PetUIFactory.PanelMaxHeight * scale + lift +
                           PetUIFactory.PanelMargin * scale + PanelHostExtra;
            left = Mathf.Min(left, petOrigin.x - side);
            right = Mathf.Max(right, petOrigin.x + petSize.x + side);
            top = Mathf.Min(top, petOrigin.y + petSize.y - panelH);
            // The card is placed inside the part of the host that lies on the pet's monitor.
            // When the pet sits near the top (or bottom) edge, the reservation above the feet
            // would hang off-screen and the visible height would be shorter than the card,
            // which clips its header. Cover the monitor's full height while a panel is open so
            // the card always has its whole height on-screen somewhere beside the pet.
            Rect expandedMonitor = NearestMonitor(petOrigin + petSize * 0.5f);
            top = Mathf.Min(top, expandedMonitor.yMin);
            bottom = Mathf.Max(bottom, expandedMonitor.yMax);
        }
        left = Mathf.Floor(left); top = Mathf.Floor(top);
        right = Mathf.Ceil(right); bottom = Mathf.Ceil(bottom);
        return new Rect(left, top, Mathf.Max(160f, right - left), Mathf.Max(160f, bottom - top));
    }

    /// <summary>Device pixels per canvas unit - the same formula ApplyView hands to the scaler.</summary>
    private float UiScale()
    {
        float referenceH = scaler != null && scaler.referenceResolution.y > 1f ? scaler.referenceResolution.y : 540f;
        return Mathf.Max(1f, petSize.y / referenceH) * PetUIFactory.UIScaleBoost;
    }

    /// <summary>
    /// Keep the host window glued to the character: move it when the pet moves, resize it when a
    /// panel opens or closes (or the pet is zoomed). A pure move is one SetWindowPos with the
    /// same size, which just shifts the surface DWM already holds - no swapchain rebuild, no
    /// re-arm, nothing to flash.
    /// </summary>
    private void SyncHost()
    {
        if (!configured || startupConfined) return;
        Rect want = DesiredHostRect();
        int x = Mathf.RoundToInt(want.x), y = Mathf.RoundToInt(want.y);
        int w = Mathf.RoundToInt(want.width), h = Mathf.RoundToInt(want.height);
        int cx = Mathf.RoundToInt(hostPos.x), cy = Mathf.RoundToInt(hostPos.y);
        int cw = Mathf.RoundToInt(hostSize.x), ch = Mathf.RoundToInt(hostSize.y);
        if (x == cx && y == cy && w == cw && h == ch) return;

        bool resized = w != cw || h != ch;
        hostPos = new Vector2(x, y);
        hostSize = new Vector2(w, h);
        ApplyHostRect(resized);
        if (resized)
        {
            frameNextAt = 0f;
            RefreshFrame();
        }
    }

    /// <summary>
    /// Strip the caption and the sizing border so the window is a pure transparent surface the
    /// size of the desktop. A visible title bar at the edge of the screen is exactly what the user
    /// reported, and it also makes the client area smaller than the window (offset camera mapping).
    /// Done once per handle, and only when a caption is actually present: changing the style
    /// recreates the swap-chain, which is harmless while it happens before the first frame but
    /// must not run every frame.
    /// </summary>
    private void EnsureBorderless(bool force)
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd == IntPtr.Zero) return;
        if (!force && hwnd == styledHwnd && Time.unscaledTime < styleNextAt) return;

        int style = GetWindowLong(hwnd, GWL_STYLE);
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        bool framed = (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0 ||
                      (style & WS_BORDER) != 0;
        // A tool window never gets a taskbar button or an Alt+Tab entry. A background pet has to
        // live in the notification area instead - otherwise a full-screen overlay reads as just
        // another app in the taskbar, which is what the user reported.
        bool toolWindow = (exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0;
        if (framed || !toolWindow)
        {
            int want = style & ~(WS_CAPTION | WS_THICKFRAME | WS_BORDER |
                                 WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
            // Keep the current visibility (WS_VISIBLE lives in GWL_STYLE): a silent sign-in
            // launch hides the window before the splash and EnsureBorderless must not bring it
            // back while the compact host is being configured.
            want |= WS_POPUP;
            SetWindowLong(hwnd, GWL_STYLE, want);
            int wantEx = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, wantEx);
            SetWindowPos(hwnd, IntPtr.Zero,
                Mathf.RoundToInt(hostPos.x), Mathf.RoundToInt(hostPos.y),
                Mathf.RoundToInt(hostSize.x), Mathf.RoundToInt(hostSize.y),
                SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOACTIVATE);
            frameNextAt = 0f;
            // SWP_FRAMECHANGED rebuilds the DWM surface too - force the re-arm.
            PetWindowAlphaFix.ReapplyNow(true);
            Debug.Log("[PetWindowLayout] borderless: style 0x" + style.ToString("X8") +
                      " -> 0x" + want.ToString("X8") + " ex 0x" + exStyle.ToString("X8") +
                      " -> 0x" + wantEx.ToString("X8"));
        }

        styledHwnd = hwnd;
        styleNextAt = Time.unscaledTime + 1f;

        // WS_EX_TOOLWINDOW stops a NEW taskbar button from appearing, but Explorer has usually
        // already created one by the time the pet's window exists, and changing the style does not
        // take it away (verified: the button stayed). ITaskbarList.DeleteTab is the documented way
        // to remove an existing one.
        if (hwnd != taskbarClearedHwnd)
        {
            RemoveTaskbarTab(hwnd);
            taskbarClearedHwnd = hwnd;
        }
    }

    private IntPtr taskbarClearedHwnd;
    private ITaskbarList taskbarList;

    private void RemoveTaskbarTab(IntPtr hwnd)
    {
        PetCrashLogger.Mark("SHELL_COM_DELETETAB");
        try
        {
            if (taskbarList == null)
            {
                taskbarList = new TaskbarList() as ITaskbarList;
                if (taskbarList == null) return;
                taskbarList.HrInit();
            }
            taskbarList.DeleteTab(hwnd);
            PetCrashLogger.Mark("IDLE");
            Debug.Log("[PetWindowLayout] taskbar tab removed for 0x" + hwnd.ToInt64().ToString("X"));
        }
        catch (Exception e)
        {
            // A missing shell (or a shimmed one) must not stop the pet from running.
            PetCrashLogger.Mark("IDLE");
            Debug.LogWarning("[PetWindowLayout] taskbar tab removal failed: " + e.Message);
            taskbarList = null;
        }
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarList { }

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    /// <summary>
    /// Distance between the client area and the window rectangle, so the camera mapping stays
    /// exact even if Windows re-attaches a frame. Cached: this runs during dragging.
    /// </summary>
    private void RefreshFrame()
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd == IntPtr.Zero) return;
        if (hwnd == frameHwnd && Time.unscaledTime < frameNextAt) return;
        frameNextAt = Time.unscaledTime + 0.5f;

        RECT wr, cr;
        if (!GetWindowRect(hwnd, out wr) || !GetClientRect(hwnd, out cr)) return;
        POINT origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin)) return;

        frameHwnd = hwnd;
        frameLeft = Mathf.Max(0, origin.X - wr.Left);
        frameTop = Mathf.Max(0, origin.Y - wr.Top);
        clientSize = new Vector2(cr.Right, cr.Bottom);
        frameBottom = Mathf.Max(0, (wr.Bottom - wr.Top) - frameTop - clientSize.y);
        frameRight = Mathf.Max(0, (wr.Right - wr.Left) - frameLeft - clientSize.x);

        if (!loggedFrame)
        {
            loggedFrame = true;
            Debug.Log("[PetWindowLayout] frame L/T/R/B=" + frameLeft + "/" + frameTop + "/" + frameRight + "/" + frameBottom +
                      " client=" + clientSize + " screen=" + Screen.width + "x" + Screen.height +
                      " window=" + (wr.Right - wr.Left) + "x" + (wr.Bottom - wr.Top));
        }
    }

    /// <summary>
    /// One pixel of the logical pet rectangle == one pixel of the screen. The camera covers the
    /// whole client area and is shifted so the pet rectangle lands exactly where it does on the
    /// desktop; UI density follows the pet size, so zooming the character grows the card with it.
    /// </summary>
    private void ApplyView()
    {
        if (!configured || cam == null || petSize.y < 1f) return;
        RefreshFrame();

        float cw = clientSize.x >= 8f ? clientSize.x : Screen.width;
        float ch = clientSize.y >= 8f ? clientSize.y : Screen.height;

        cam.rect = new Rect(0f, 0f, 1f, 1f);
        // Roll the camera, never the canvas: the overlay UI stays upright while the 3D character
        // tilts. The camera has no rotated parent (the 180 degree Y turn lives on the Model root),
        // so a local Z rotation is a pure roll around the viewing axis.
        cam.transform.localRotation = Quaternion.Euler(0f, 0f, poseRoll);

        // Orthographic size picks the character's on-screen height. A constant (baseOrtho) would
        // depend on whatever the scene camera happened to be authored with; measuring the model
        // instead makes the saved pet rectangle authoritative: the character fills it, zoom
        // multiplies it, and a different VRM avatar lands at the same size.
        var model = CurrentModel();
        if (model != null && model != measuredModel)
        {
            // A freshly loaded avatar: re-measure its height and its bounds offset.
            // Only when a model actually exists: a transient null must not wipe the locked
            // height/offset (that fallback shrank the character while the Animator was paused).
            measuredModel = model;
            modelUnits = 0f;
            bboxMeasured = false;
            petRendererRefreshAt = 0f;
            petRendererRoot = null;
            petRenderers.Clear();
        }
        if (model != null && modelUnits <= 0.01f)
        {
            modelUnits = MeasureModelHeight(model);
            // Do not settle for baseOrtho when the new avatar's skinned bounds were not ready
            // yet: keep retrying each frame for up to 2 s so the character keeps its size.
            boundsRetryUntil = modelUnits > 0.01f ? 0f : Time.unscaledTime + 2f;
        }
        float ortho = baseOrtho;
        if (modelUnits > 0.01f)
            ortho = modelUnits * ch / (2f * Mathf.Max(1f, petSize.y) * CharacterFill);

        cam.orthographicSize = ortho;
        cam.aspect = cw / Mathf.Max(1f, ch);

        // The viewport and the UI scale must be right even before the avatar finishes loading
        // (a panel can be opened while the model is still streaming in); only the centring needs
        // the model.
        if (model != null)
        {
            float unitsPerPixel = (2f * ortho) / Mathf.Max(1f, ch);

            // Align the character's real bounding box with the pet rectangle instead of the root
            // transform: a VRM rig's origin sits near the soles, but its bind-pose bounds reach a
            // little above and below, which used to leave the shoes outside the saved rectangle.
            // The offset is measured once - re-reading bounds.center every frame would make the
            // camera bob along with the idle animation.
            if (!bboxMeasured)
            {
                Bounds first;
                if (TryGetPetBounds(out first, model))
                {
                    bboxOffset = first.center - model.position;
                    bboxMeasured = true;
                }
            }
            Vector3 anchor = model.position + bboxOffset;

            // Desktop Y grows DOWN, overlay canvas / camera Y grows UP from the client's bottom
            // edge. Mixing the two put the character below its rectangle by the height of the
            // screen minus twice the pet position.
            // poseOffset is subtracted because the target is expressed in desktop pixels going
            // down: a positive offset must move the camera UP, which slides the character DOWN.
            Vector2 petCentreClient = new Vector2(
                petOrigin.x + petSize.x * 0.5f - hostPos.x - frameLeft,
                (hostPos.y + frameTop + ch) - (petOrigin.y + petSize.y * 0.5f) - poseOffset);

            // The camera is rolled while the pet lies down. Keep the anchor at the SAME screen
            // point regardless of roll by placing the camera in the camera's own right/up basis.
            // The previous version only compensated the seat offset (poseOffset) there and left
            // the base offset (pet centre relative to screen centre) uncompensated. Near the
            // taskbar that base offset is large, so sin(roll) turned it into a big sideways slide.
            // dot(anchor - camera, right)/upp == screenX - cw/2, likewise for up and screenY,
            // so the camera position below is exact for any roll angle. right/up are read after
            // the rotation above, so no sign guessing about the roll direction is needed.
            Vector3 right = cam.transform.right;
            Vector3 up = cam.transform.up;
            float screenDX = (petCentreClient.x - cw * 0.5f) * unitsPerPixel;
            float screenDY = (petCentreClient.y - ch * 0.5f) * unitsPerPixel;

            Vector3 p = cam.transform.position;
            cam.transform.position = new Vector3(
                anchor.x - right.x * screenDX - up.x * screenDY,
                anchor.y - right.y * screenDX - up.y * screenDY,
                p.z);
        }

        if (DebugView && Time.unscaledTime >= nextViewLog)
        {
            nextViewLog = Time.unscaledTime + 1f;
            Rect mr;
            bool has = TryGetModelScreenRect(out mr);
            Debug.Log("[View] base=" + baseOrtho.ToString("0.000") + " ortho=" + ortho.ToString("0.000") +
                      " units=" + modelUnits.ToString("0.000") + " cw=" + cw + " ch=" + ch +
                      " pet=" + petSize + " at=" + petOrigin +
                      " modelScreen=" + (has ? mr.ToString("0.0") : "none"));
        }

        if (scaler != null)
        {
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            float referenceH = scaler.referenceResolution.y > 1f ? scaler.referenceResolution.y : 540f;
            // The boost enlarges ALL canvas units (panel, rows, radii, glyphs) by the same
            // ratio, so the UI and the menu card grow together instead of being stretched.
            // Larger device-pixel glyphs also let the OS dynamic font rasterise Chinese
            // strokes with real hinting instead of a 13px smudge.
            // NEVER let the UI scale drop below 1 device pixel per canvas unit. petSize is the
            // user-configurable window size (here 237x338), so petSize.y/540 = 0.63: tying
            // scaleFactor to it rasterised Chinese glyphs at ~10px and corner textures at ~13
            // texels - the blurry text and staircased corners. Clamp the size-derived factor at
            // 1 (UI still grows in proportion when the pet is enlarged), then apply the boost.
            float sizeScale = Mathf.Max(1f, petSize.y / referenceH);
            float uiScale = sizeScale * PetUIFactory.UIScaleBoost;
            scaler.scaleFactor = uiScale;
            // Rounded sprites are 9-sliced: their corners are drawn `radius * scaleFactor` screen
            // pixels wide, so they must be generated at that density or they are magnified into a
            // block staircase. Rebuilt here, where the scale is decided.
            PetUIFactory.SetDensity(uiScale);
        }
    }

    public void SetExpanded(bool on, System.Action onSettled = null)
    {
        if (on && (shrinkPending || shrinkRoutine != null))
        {
            // Reopened before the deferred compact shrink finished: keep/restore the expanded host.
            CancelPendingShrink();
        }

        bool changed = expanded != on;
        if (on || !configured)
        {
            expanded = on;
        }
        if (!on) pendingSettle = null;     // a pending "open and show" must not fire after a close
        if (changed && configured)
        {
            if (on)
            {
                if (Application.isEditor)
                {
                    SyncHost();
                    ApplyView();
                }
                else
                {
                    // Defer the expanded resize like the shrink: the visible half is what makes
                    // the character blink out for a frame during the swapchain rebuild.
                    expandPending = true;
                    if (expandRoutine == null) expandRoutine = StartCoroutine(ExpandAfterOpen());
                }
            }
            else
            {
                if (expandPending || expandRoutine != null)
                {
                    // Closed before the expand finished: let that transition retarget the compact
                    // host instead of starting a second transition over the same window.
                    expandPending = false;
                    expanded = false;
                    shrinkPending = false;
                }
                else
                {
                    // Defer the compact resize to the end of the frame, hidden around the surface
                    // swap. See the note on shrinkPending / ShrinkAfterClose.
                    shrinkPending = true;
                    if (shrinkRoutine == null) shrinkRoutine = StartCoroutine(ShrinkAfterClose());
                }
            }
        }
        if (onSettled == null) return;
        if (!changed || !configured)
        {
            onSettled();
            return;
        }
        pendingSettle = onSettled;
        settleFrames = 0;
    }

    private void CancelPendingShrink()
    {
        shrinkPending = false;
        if (shrinkRoutine != null)
        {
            StopCoroutine(shrinkRoutine);
            shrinkRoutine = null;
        }
        // A shrink that was already interrupted mid-flight has already set expanded=false and
        // resized (or is resizing) the host. Restore visibility and let SetExpanded see
        // expanded!=on and run the guarded expand transition instead of snapping the window to
        // the expanded rectangle while it is visible (which would blink on this fast reopen).
        PetResizeMask.Hide();
        if (resizeHidden)
        {
            resizeHidden = false;
            IntPtr hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
    }

    /// <summary>
    /// Close a panel without the one-frame teleport: the compact host resize happens after the
    /// frame that finished the close tween, with the window hidden across the native resize and
    /// the one frame Unity needs to adopt the new surface; it is shown again only once a frame
    /// has been rendered with the new camera mapping.
    /// </summary>
    private System.Collections.IEnumerator ShrinkAfterClose()
    {
        yield return new WaitForEndOfFrame();
        if (!shrinkPending || !configured)
        {
            shrinkRoutine = null;
            yield break;
        }
        shrinkPending = false;

        IntPtr hwnd = IntPtr.Zero;
        if (!Application.isEditor)
        {
            hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
            {
                // Freeze the visible desktop inside the compact rectangle for the frames the
                // window spends hidden (snapshot of pet + background at its final pixels): the
                // hide/resize/re-render swap then has no visible "character vanished" frame.
                bool wasExpanded = expanded;
                expanded = false;
                Rect compact = DesiredHostRect();
                expanded = wasExpanded;
                PetResizeMask.Show(Mathf.RoundToInt(compact.x), Mathf.RoundToInt(compact.y),
                    Mathf.RoundToInt(compact.width), Mathf.RoundToInt(compact.height));
                ShowWindow(hwnd, SW_HIDE);
                resizeHidden = true;
            }
        }

        expanded = false;
        SyncHost();                 // native resize + RefreshFrame with the compact client size
        int wantW = Mathf.RoundToInt(hostSize.x);
        int wantH = Mathf.RoundToInt(hostSize.y);
        int guard = 0;
        while (guard++ < 6 && (Screen.width != wantW || Screen.height != wantH))
            yield return null;

        if (expanded)
        {
            // A new panel opened while Unity was adopting the compact client size; the reopen
            // already resized the host, so just make sure the camera mapping matches it again.
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();
        }
        else
        {
            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();

            // Render one frame at the new size while still hidden, then show the fresh buffer.
            yield return new WaitForEndOfFrame();
        }
        if (resizeHidden)
        {
            resizeHidden = false;
            hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
        PetResizeMask.Hide();
        shrinkRoutine = null;
    }

    /// <summary>
    /// Open-side twin of <see cref="ShrinkAfterClose"/>: cover the current compact view with a
    /// frozen desktop snapshot, hide the window across the native resize and the frame Unity
    /// adopts the larger swapchain, render one hidden frame with the expanded camera mapping,
    /// then show and drop the cover. If the panel is closed before the transition finishes,
    /// <see cref="expanded"/> flips back and the loop retargets the compact host while still
    /// hidden, so the same cover carries it through both resizes.
    /// </summary>
    private System.Collections.IEnumerator ExpandAfterOpen()
    {
        yield return new WaitForEndOfFrame();
        if (!expandPending || !configured || !expanded)
        {
            expandPending = false;
            expandRoutine = null;
            yield break;
        }
        expandPending = false;

        IntPtr hwnd = IntPtr.Zero;
        if (!Application.isEditor)
        {
            hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
            {
                // Snapshot the compact host rectangle that is on screen right now; the pet keeps
                // the same desktop pixels after the resize, so this frozen patch lines up with
                // where the character reappears.
                PetResizeMask.Show(Mathf.RoundToInt(hostPos.x), Mathf.RoundToInt(hostPos.y),
                    Mathf.RoundToInt(hostSize.x), Mathf.RoundToInt(hostSize.y));
                ShowWindow(hwnd, SW_HIDE);
                resizeHidden = true;
            }
        }

        int rounds = 0;
        while (rounds++ < 3)
        {
            SyncHost();             // native resize + RefreshFrame with the target client size
            int wantW = Mathf.RoundToInt(hostSize.x);
            int wantH = Mathf.RoundToInt(hostSize.y);
            int guard = 0;
            while (guard++ < 6 && (Screen.width != wantW || Screen.height != wantH))
                yield return null;

            frameNextAt = 0f;
            RefreshFrame();
            ApplyView();

            // Render one frame at the new size while still hidden, then show the fresh buffer.
            yield return new WaitForEndOfFrame();

            Rect want = DesiredHostRect();
            if (Mathf.RoundToInt(hostPos.x) == Mathf.RoundToInt(want.x) &&
                Mathf.RoundToInt(hostPos.y) == Mathf.RoundToInt(want.y) &&
                Mathf.RoundToInt(hostSize.x) == Mathf.RoundToInt(want.width) &&
                Mathf.RoundToInt(hostSize.y) == Mathf.RoundToInt(want.height))
                break;
        }

        if (resizeHidden)
        {
            resizeHidden = false;
            hwnd = FindWindowW("UnityWndClass", null);
            if (hwnd != IntPtr.Zero) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
        PetResizeMask.Hide();
        expandPending = false;
        expandRoutine = null;
    }

    public void ApplyClosedSize(float width, float height)
    {
        Vector2 footCentre = petOrigin + new Vector2(petSize.x * 0.5f, 0f);
        baseSize = new Vector2(Mathf.Clamp(width, 220f, 2400f), Mathf.Clamp(height, 260f, 2400f));
        SetPetRect(new Vector2(footCentre.x - baseSize.x * 0.5f, petOrigin.y), baseSize);
    }

    public void SetPetRect(Vector2 origin, Vector2 size)
    {
        petOrigin = origin;
        petSize = size;
        if (!configured) return;
        SyncHost();
        ApplyView();
    }

    /// <summary>Kept for callers that used to announce a card height to the clip.</summary>
    public void SetPanelHeight(float px) { }

    /// <summary>
    /// The pet rectangle in canvas-local coordinates (origin at canvas centre, Y UP), derived
    /// from the authoritative logical rectangle instead of a bone. Used to park a toast just
    /// under (or above) the character and to keep it glued there while the pet is carried.
    /// </summary>
    public bool TryGetPetCanvasRect(out Rect rect)
    {
        rect = new Rect();
        if (canvas == null || petSize.y < 1f) return false;
        var rt = canvas.transform as RectTransform;
        if (rt == null) return false;
        float s = canvas.scaleFactor > 0.001f ? canvas.scaleFactor : 1f;
        Vector2 area = rt.rect.size;

        // petOrigin/hostPos are virtual-desktop pixels with Y DOWN; subtract the host
        // position and the non-client frame to get client pixels, then convert to canvas units.
        float x = (petOrigin.x - hostPos.x - frameLeft) / s;
        float yDown = (petOrigin.y - hostPos.y - frameTop) / s;
        float w = petSize.x / s;
        float h = petSize.y / s;
        float left = x - area.x * 0.5f;
        float top = area.y * 0.5f - yDown;
        rect = new Rect(left, top - h, w, h);
        return true;
    }

    /// <summary>
    /// The character's real silhouette (every pet renderer) in virtual-desktop pixels, Y down.
    /// Unlike <see cref="TryGetPetCanvasRect"/> this follows the CURRENT pose, which is what a
    /// lying pose needs: its body sits far below the standing rectangle's foot edge.
    /// The rectangle already includes <see cref="PoseOffsetPx"/>.
    /// </summary>
    public bool TryGetPetDesktopRect(out Rect rect)
    {
        rect = new Rect();
        Rect screen;
        if (!TryGetModelScreenRect(out screen)) return false;
        float cw = clientSize.x >= 8f ? clientSize.x : Screen.width;
        float ch = clientSize.y >= 8f ? clientSize.y : Screen.height;
        float pw = cam.pixelWidth > 0 ? cam.pixelWidth : Mathf.Max(1f, Screen.width);
        float ph = cam.pixelHeight > 0 ? cam.pixelHeight : Mathf.Max(1f, Screen.height);
        float xMin = hostPos.x + frameLeft + screen.xMin * cw / pw;
        float xMax = hostPos.x + frameLeft + screen.xMax * cw / pw;
        float yTop = hostPos.y + frameTop + (ph - screen.yMax) * ch / ph;
        float yBottom = hostPos.y + frameTop + (ph - screen.yMin) * ch / ph;
        rect = Rect.MinMaxRect(xMin, yTop, xMax, yBottom);
        return true;
    }

    /// <summary>World point to virtual-desktop pixels (Y down). Used to anchor a pose against a
    /// desktop edge; the camera already includes <see cref="PoseOffsetPx"/>.</summary>
    public bool WorldToDesktop(Vector3 world, out Vector2 desktop)
    {
        desktop = Vector2.zero;
        if (cam == null) return false;
        Vector3 sp = cam.WorldToScreenPoint(world);
        if (sp.z <= 0f) return false;
        float cw = clientSize.x >= 8f ? clientSize.x : Screen.width;
        float ch = clientSize.y >= 8f ? clientSize.y : Screen.height;
        float pw = cam.pixelWidth > 0 ? cam.pixelWidth : Mathf.Max(1f, Screen.width);
        float ph = cam.pixelHeight > 0 ? cam.pixelHeight : Mathf.Max(1f, Screen.height);
        desktop = new Vector2(hostPos.x + frameLeft + sp.x * cw / pw,
                              hostPos.y + frameTop + (ph - sp.y) * ch / ph);
        return true;
    }

    public bool TryGetPetCanvasAnchor(out Vector2 centre, out float halfWidth)
    {
        centre = Vector2.zero; halfWidth = 0f;
        if (canvas == null || cam == null) return false;
        var rig = CurrentAnimator();
        if (rig == null) return false;
        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        Transform hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        if (head == null || hips == null) return false;
        Vector2 hp, ht;
        if (!TryWorldToCanvas(head.position, out hp) || !TryWorldToCanvas(hips.position, out ht)) return false;
        centre = (hp + ht) * 0.5f;
        halfWidth = Mathf.Max(48f, Vector2.Distance(hp, ht) * 0.42f);
        return true;
    }

    private bool TryWorldToCanvas(Vector3 world, out Vector2 local)
    {
        local = Vector2.zero;
        Vector3 sp = cam.WorldToScreenPoint(world);
        if (sp.z <= 0f) return false;
        var rt = canvas.transform as RectTransform;
        return rt != null && RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, sp, null, out local);
    }

    /// <summary>The avatar animator currently driving the visible character: an active humanoid
    /// on the Model layer, whoever owns it in the hierarchy.</summary>
    public static Animator CurrentAnimator()
    {
        int mask = LayerMask.GetMask("Model");
        if (mask == 0) mask = 1 << 10;
        Animator fallback = null;
        // During a ragdoll drag the controller temporarily disables the Animator so it stops
        // overwriting the physics pose. The rig is still the visible pet: if we ignored it here
        // the layout would treat the model as missing, drop the measured height and fall back to
        // baseOrtho - which shrank and un-centred the character for the whole drag.
        bool allowRagdollDisabled = PetRagdollController.Active;
        // During a model swap the outgoing avatar's Destroy is deferred to end of frame, so
        // both rigs can still be active on the Model layer. Ask VRMLoader which avatar is the
        // current one first, otherwise FindObjectsOfType can pick the dying avatar and lock the
        // camera height / bounds offset to the wrong model.
        var loader = FindObjectOfType<VRMLoader>();
        var selected = loader != null ? loader.GetCurrentModel() : null;
        if (selected != null)
        {
            var preferred = selected.GetComponentInChildren<Animator>(true);
            if (preferred != null && preferred.isHuman &&
                (preferred.isActiveAndEnabled ||
                 (allowRagdollDisabled && preferred.enabled == false && preferred.gameObject.activeInHierarchy)))
                return preferred;
        }
        foreach (var a in FindObjectsOfType<Animator>())
        {
            if (a == null || !a.isHuman) continue;
            if (!a.isActiveAndEnabled &&
                !(allowRagdollDisabled && a.enabled == false && a.gameObject.activeInHierarchy)) continue;
            if (((1 << a.gameObject.layer) & mask) != 0) return a;
            if (fallback == null) fallback = a;
        }
        return fallback;
    }

    private static Transform CurrentModel()
    {
        var animator = CurrentAnimator();
        return animator != null ? animator.transform : null;
    }

    private readonly System.Collections.Generic.List<Renderer> petRenderers =
        new System.Collections.Generic.List<Renderer>();
    private float petRendererRefreshAt;
    private static readonly Vector3[] boundsBuffer = new Vector3[8];

    private void RefreshPetRenderers(Transform modelRoot)
    {
        petRenderers.Clear();
        int mask = LayerMask.GetMask("Model");
        if (mask == 0) mask = 1 << 10;
        foreach (var r in FindObjectsOfType<Renderer>())
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (((1 << r.gameObject.layer) & mask) == 0) continue;
            // When measuring a specific avatar exclude any previous model still pending Destroy.
            if (modelRoot != null && !r.transform.IsChildOf(modelRoot)) continue;
            petRenderers.Add(r);
        }
    }

    private bool TryGetPetBounds(out Bounds bounds, Transform modelRoot = null)
    {
        bounds = default(Bounds);
        if (Time.unscaledTime >= petRendererRefreshAt ||
            (modelRoot != null && petRendererRoot != modelRoot))
        {
            petRendererRefreshAt = Time.unscaledTime + 1f;
            petRendererRoot = modelRoot;
            RefreshPetRenderers(modelRoot);
        }
        bool any = false;
        for (int i = 0; i < petRenderers.Count; i++)
        {
            var r = petRenderers[i];
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (!any) { bounds = r.bounds; any = true; }
            else bounds.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>World-space height of the character, measured once after the model appears.</summary>
    private float MeasureModelHeight(Transform modelRoot)
    {
        Bounds b;
        if (!TryGetPetBounds(out b, modelRoot)) return 0f;
        float h = b.size.y;
        // A bind-pose bounds can be absurd (a stray mesh at 100x); only trust a plausible range.
        return h > 0.05f && h < 100f ? h : 0f;
    }

    /// <summary>Character silhouette in Unity screen pixels (Y up), for diagnostics.</summary>
    private bool TryGetModelScreenRect(out Rect rect)
    {
        rect = new Rect();
        Bounds b;
        if (cam == null || !TryGetPetBounds(out b)) return false;
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i < 8; i++)
        {
            boundsBuffer[i] = new Vector3(
                (i & 1) == 0 ? b.min.x : b.max.x,
                (i & 2) == 0 ? b.min.y : b.max.y,
                (i & 4) == 0 ? b.min.z : b.max.z);
            Vector3 sp = cam.WorldToScreenPoint(boundsBuffer[i]);
            if (sp.z <= 0f) continue;
            minX = Mathf.Min(minX, sp.x); maxX = Mathf.Max(maxX, sp.x);
            minY = Mathf.Min(minY, sp.y); maxY = Mathf.Max(maxY, sp.y);
        }
        if (maxX <= minX || maxY <= minY) return false;
        rect = Rect.MinMaxRect(minX, minY, maxX, maxY);
        return true;
    }
}
