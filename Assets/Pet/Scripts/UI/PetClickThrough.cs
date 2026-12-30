using System;
using System.Runtime.InteropServices;
using Kirurobo;
using UnityEngine;

/// <summary>
/// Click-through for the DWM alpha window, decided by what the pet actually draws.
///
/// The mechanism is the one the upstream plugin uses (LibUniWinC.cpp, SetClickThrough): Windows
/// only skips a window during hit-testing when BOTH of these extended styles are present
///
///     WS_EX_LAYERED | WS_EX_TRANSPARENT
///
/// Setting WS_EX_TRANSPARENT on its own does nothing for the mouse - measured with
/// WindowFromPoint, the window kept owning every point. That missing LAYERED bit is why the
/// earlier attempt looked correct in the log (the style was verifiably set) yet the desktop
/// stayed unclickable. LAYERED is safe next to DwmExtendFrameIntoClientArea as long as
/// SetLayeredWindowAttributes is never called: that call is what would flatten the visual into
/// one uniform opacity. The plugin takes the same position - it sets the bit and never touches
/// the attributes.
///
/// The decision never reads pixels. The window keeps the click while the cursor is over
/// something the pet paints - the character's skeleton capsules, an open card, or the menu bar -
/// and hands it to the desktop everywhere else, so the hot area follows the animation.
///
/// A subclassed window procedure answering WM_NCHITTEST with HTTRANSPARENT is kept as a
/// secondary path for same-thread cases; it is not the mechanism that makes this work across
/// processes.
/// </summary>
public class PetClickThrough : MonoBehaviour
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;

    private const int WM_NCHITTEST = 0x0084;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_DPICHANGED = 0x02E0;
    private const int HTTRANSPARENT = -1;
    private const int GWLP_WNDPROC = -4;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProcW(IntPtr prevProc, IntPtr hWnd, uint msg,
                                                 IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    // Static: the OS holds a raw function pointer for the lifetime of the window, so the delegate
    // must outlive this component and must never be collected.
    private static WndProcDelegate proc;
    private static IntPtr prevProc;
    private static IntPtr hookedHwnd;

    /// <summary>True while the pet should receive the click; read by the window procedure.</summary>
    private static volatile bool petOwnsClick = true;

    /// <summary>Handle of the player window once subclassed (used by the message pump).</summary>
    public static IntPtr HookedWindow { get { return hookedHwnd; } }

    // Diagnostics: shows whether the style is actually being toggled and how many hit tests were
    // answered. Without it, "style set but still blocked" and "style never set" look identical.
    private static int styleFlips, hitTests, transparentAnswers;
    public static string Diag
    {
        get { return "flips=" + styleFlips + " hits=" + hitTests + " answers=" + transparentAnswers; }
    }

    private IntPtr hwnd;
    private UniWindowController win;
    private PetHUD hud;
    private Animator rig;
    private Camera cam;
    private float nextRigRetry;
    private IntPtr ourProc;
    private int rehooks;
    private bool lastThrough = true;      // forces the first style write
    private int lastCursorX = int.MinValue, lastCursorY = int.MinValue;
    private float nextHitEval;

    void Update()
    {
        if (hookedHwnd == IntPtr.Zero) { InstallHook(); return; }

        // Hover state only changes when the cursor moves, or when something changes under a still
        // cursor (panel opens, drag ends, the character walks under the pointer). Re-evaluating
        // every frame cost 4-6 Win32 calls plus a skeleton hit-test at up to 144 fps for a pet
        // that is just standing there; poll the cheap cursor position instead, and run the full
        // evaluation on movement, during a drag, or every 0.5 s as a safety net.
        bool dragging = PetBodyDragHandle.IsDragActive;
        WinApi.POINT cursor;
        bool haveCursor = WinApi.GetCursorPos(out cursor);
        bool moved = !haveCursor || cursor.x != lastCursorX || cursor.y != lastCursorY;
        if (moved || dragging || Time.unscaledTime >= nextHitEval)
        {
            if (haveCursor) { lastCursorX = cursor.x; lastCursorY = cursor.y; }
            nextHitEval = Time.unscaledTime + 0.5f;

            // Unity re-installs its own window procedure whenever it re-creates or re-styles the
            // window (present-mode change, resize, device reset). Take the subclass back so the
            // secondary path keeps working.
            if (GetWindowLongPtrW(hookedHwnd, GWLP_WNDPROC) != ourProc)
            {
                IntPtr previous = SetWindowLongPtrW(hookedHwnd, GWLP_WNDPROC, ourProc);
                if (previous != IntPtr.Zero && previous != ourProc)
                {
                    prevProc = previous;
                    rehooks++;
                }
            }

            petOwnsClick = IsOverPet();

            // Re-asserted on every evaluation instead of cached: Unity and the plugin both
            // rewrite the extended style on resize / monitor move / device reset, and a stale
            // cache would leave the window swallowing the desktop again with no visible symptom.
            // (ApplyClickThrough itself skips the SetWindowLong when the style already matches.)
            ApplyClickThrough(!petOwnsClick);
        }

        if (diagMode && Time.unscaledTime >= nextDiag)
        {
            nextDiag = Time.unscaledTime + 2f;
            Debug.Log("[ClickThrough] " + Diag + " rehooks=" + rehooks + " owns=" + petOwnsClick +
                      " " + Geometry());
        }
    }

    /// <summary>Diagnostics only: the raw numbers the decision was made from.</summary>
    private string Geometry()
    {
        if (win == null) win = PetWindowBootstrap.Controller;
        if (win == null) return "win=null";
        Vector2 size = win.clientSize;
        float nx, ny;
        if (!TryCursorNormalized(out nx, out ny))
        {
            Vector2 cursor = win.cursorPosition;
            Vector2 origin = win.windowPosition;
            nx = size.x > 0f ? (cursor.x - origin.x) / size.x : -9f;
            ny = size.y > 0f ? (cursor.y - origin.y) / size.y : -9f;
        }
        return "size=" + size +
               " n=" + nx.ToString("F3") + "," + ny.ToString("F3") +
               " screen=" + Screen.width + "x" + Screen.height +
               " drag=" + PetBodyDragHandle.IsDragActive;
    }

    private static readonly bool diagMode = PetLaunchArgs.Has("-hitdiag");
    private float nextDiag;

    private void InstallHook()
    {
        IntPtr h = FindWindowW("UnityWndClass", null);
        if (h == IntPtr.Zero) return;

        if (proc == null) proc = Hook;
        ourProc = Marshal.GetFunctionPointerForDelegate(proc);

        IntPtr previous = SetWindowLongPtrW(h, GWLP_WNDPROC, ourProc);
        if (previous == IntPtr.Zero)
        {
            Debug.LogWarning("[ClickThrough] subclassing failed, err=" + Marshal.GetLastWin32Error());
            return;
        }

        prevProc = previous;
        hookedHwnd = h;
        hwnd = h;
        Debug.Log("[ClickThrough] WM_NCHITTEST hooked on hwnd=" + h);
    }

    /// <summary>
    /// Mirrors LibUniWinC's SetClickThrough: add LAYERED and TRANSPARENT together to let clicks
    /// fall through; on the way back only TRANSPARENT is cleared, because dropping LAYERED would
    /// flicker the window out of the layered path (the plugin comments that line out for the
    /// same reason).
    /// </summary>
    private void ApplyClickThrough(bool through)
    {
        IntPtr h = hookedHwnd;
        if (h == IntPtr.Zero) return;

        int ex = GetWindowLongW(h, GWL_EXSTYLE);
        int want = through
            ? (ex | WS_EX_LAYERED | WS_EX_TRANSPARENT)
            : (ex & ~WS_EX_TRANSPARENT);

        if (want == ex)
        {
            lastThrough = through;
            return;
        }

        SetWindowLongW(h, GWL_EXSTYLE, want);
        styleFlips++;
        if (through != lastThrough)
        {
            lastThrough = through;
            if (diagMode)
                Debug.Log("[ClickThrough] " + (through ? "pass-through" : "interactive") +
                          " ex=0x" + want.ToString("X8"));
        }
    }

    // Ring of the most recent messages the subclassed window procedure saw, so a hang snapshot
    // can show what arrived just before Windows declared the window hung. Fixed-size structs and
    // no formatting on the hot path: the window procedure runs on the main thread for every
    // message, including mouse-move floods.
    private struct WndMsg
    {
        public long ticks;
        public uint msg;
        public IntPtr wParam;
        public IntPtr lParam;
    }

    private const int MsgRingSize = 24;
    private static readonly WndMsg[] msgRing = new WndMsg[MsgRingSize];
    private static readonly object ringLock = new object();
    private static int msgRingAt;

    private static void RecordMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        lock (ringLock)
        {
            msgRing[msgRingAt] = new WndMsg
            {
                ticks = DateTime.UtcNow.Ticks,
                msg = msg,
                wParam = wParam,
                lParam = lParam
            };
            msgRingAt = (msgRingAt + 1) % MsgRingSize;
        }
    }

    public static string DumpRecentMessages()
    {
        var sb = new System.Text.StringBuilder();
        lock (ringLock)
        {
            for (int i = 0; i < MsgRingSize; i++)
            {
                WndMsg m = msgRing[(msgRingAt + i) % MsgRingSize];
                if (m.ticks == 0) continue;
                sb.Append("  wndproc ")
                  .Append(new DateTime(m.ticks, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss.fff"))
                  .Append(" msg=0x").Append(m.msg.ToString("X4"))
                  .Append(" w=0x").Append(m.wParam.ToInt64().ToString("X"))
                  .Append(" l=0x").Append(m.lParam.ToInt64().ToString("X")).Append('\n');
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// The one message that decides whether Windows gives the click to the pet or to the desktop.
    /// </summary>
    private static IntPtr Hook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // The message pump's own wake message is pure timer maintenance: keep it out of the
        // diagnostics ring so it cannot push real messages out.
        if (msg != PetMessagePump.WakeMessage) RecordMessage(msg, wParam, lParam);
        if (msg == WM_NCHITTEST)
        {
            hitTests++;
            if (!petOwnsClick) { transparentAnswers++; return new IntPtr(HTTRANSPARENT); }
        }
        // A DWM alpha window has nothing to erase: answering WM_ERASEBKGND with the default
        // window proc paints an opaque background for one frame whenever Windows repaints the
        // window after a monitor switch. Claiming it handled avoids that black/white flash.
        if (msg == WM_ERASEBKGND) return new IntPtr(1);
        // The host is a fixed-pixel compact window and the character is mapped 1:1 to desktop
        // pixels, so a DPI change must not rescale it. Windows offers a DPI-scaled "suggested
        // rectangle" through this message; if it reaches Unity (or DefWindowProc) the window is
        // resized on every crossing between monitors with different scaling, the swapchain is
        // rebuilt and the pet visibly blinks - and when the suggested rect straddles the border
        // the window flips back and forth between the two DPIs. Swallow the message: the native
        // rect stays exactly as the layout set it.
        if (msg == WM_DPICHANGED)
        {
            var layout = PetWindowLayout.Instance;
            if (layout != null) layout.OnDpiChangedAbsorbed(wParam);
            return IntPtr.Zero;
        }
        if (prevProc == IntPtr.Zero) return DefWindowProcW(hWnd, msg, wParam, lParam);
        return CallWindowProcW(prevProc, hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Global cursor position from the OS. UniWindowController.cursorPosition comes from Unity
    /// Input and freezes once a browser takes focus; using it here left the pet window interactive
    /// forever after opening a link, swallowing every desktop click.
    /// </summary>
    private bool TryCursorNormalized(out float nx, out float ny)
    {
        nx = ny = -9f;
        IntPtr h = hookedHwnd != IntPtr.Zero ? hookedHwnd : hwnd;
        if (h == IntPtr.Zero) return false;

        WinApi.POINT p;
        WinApi.RECT r;
        if (!WinApi.GetCursorPos(out p) || !WinApi.GetWindowRect(h, out r)) return false;
        float w = r.right - r.left;
        float hgt = r.bottom - r.top;
        if (w < 1f || hgt < 1f) return false;

        nx = (p.x - r.left) / w;
        ny = (r.bottom - p.y) / hgt;   // screen Y grows down; Unity coords grow up
        return true;
    }

    /// <summary>True when the cursor is over anything the pet paints and therefore owns the click.</summary>
    private bool IsOverPet()
    {
        // A drag keeps the window live no matter where the cursor wandered to: dropping the
        // hit-test mid-drag would hand the button release to the desktop.
        if (PetBodyDragHandle.IsDragActive) return true;

        // During an edge-cling animation most of the avatar hangs off-screen, so the skeleton
        // hit test can miss the narrow visible sliver. Keep the small visible catch area live
        // so a click there can start the drag that cancels the hide.
        if (AvatarHideHandler.IsEdgeCatching)
        {
            WinApi.POINT p;
            if (WinApi.GetCursorPos(out p) && AvatarHideHandler.IsOverVisibleCatchArea(p.x, p.y))
                return true;
        }

        if (win == null) win = PetWindowBootstrap.Controller;
        if (win == null) win = FindObjectOfType<UniWindowController>();
        if (win == null) return true;      // no geometry knowledge: never fall through

        float nx, ny;
        if (!TryCursorNormalized(out nx, out ny))
        {
            // Fallback for the first frames before the hook is installed: the plugin's position
            // is still fine while Unity owns focus, just not after a browser steals it.
            Vector2 size = win.clientSize;
            if (size.x < 1f || size.y < 1f) return true;
            Vector2 cursor = win.cursorPosition;
            Vector2 origin = win.windowPosition;
            nx = (cursor.x - origin.x) / size.x;
            ny = (cursor.y - origin.y) / size.y;
        }
        if (nx < 0f || nx > 1f || ny < 0f || ny > 1f) return false;

        Vector2 screen = new Vector2(nx * Screen.width, ny * Screen.height);

        if (hud == null) hud = FindObjectOfType<PetHUD>();
        if (hud != null && hud.IsScreenPointInteractive(screen)) return true;

        if (rig == null && Time.unscaledTime >= nextRigRetry)
        {
            nextRigRetry = Time.unscaledTime + 1f;
            var loader = FindObjectOfType<VRMLoader>();
            var model = loader != null ? loader.GetCurrentModel() : null;
            if (model != null) rig = model.GetComponentInChildren<Animator>(true);
            if (rig == null) rig = FindObjectOfType<Animator>();
        }
        if (cam == null) cam = Camera.main;

        return PetHitTest.IsOnPet(cam, rig, screen);
    }

    /// <summary>
    /// Put Unity's own window procedure back. Leaving a dangling pointer in the chain would be a
    /// crash waiting for the next attach, even though the process is shutting down right after.
    /// </summary>
    void OnDisable()
    {
        if (hookedHwnd == IntPtr.Zero || prevProc == IntPtr.Zero) return;
        SetWindowLongPtrW(hookedHwnd, GWLP_WNDPROC, prevProc);
        prevProc = IntPtr.Zero;
        hookedHwnd = IntPtr.Zero;
    }
}
