using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

/// <summary>
/// Keeps Windows from declaring the pet window "not responding" and swapping it for a frozen
/// "Ghost" snapshot.
///
/// Measured on this player (Unity 2022.3, borderless topmost transparent window, never
/// focused, run-in-background): once the window is not foreground the player stops pumping its
/// own messages. Windows marks a window hung 5 s after the last message that was actually
/// dispatched to its window procedure, and DWM then covers it with a class "Ghost" window
/// showing a stale bitmap. An empty PeekMessage loop does NOT reset that timer; only a message
/// that is retrieved and dispatched to the window does.
///
/// Two layers:
///   1. every frame, drain this thread's Win32 queue and dispatch what is there, so input,
///      paint, tray callbacks and cross-process sends reach their windows again;
///   2. every 200 ms, post a private registered message to the player window. It is dispatched
///      to the window procedure (which ignores it), which resets the hung timer.
/// DisableProcessWindowsGhosting is a seat belt for a genuine stall (e.g. a long loading
/// frame): a full-desktop overlay must never be replaced by a frozen snapshot.
/// </summary>
[DefaultExecutionOrder(-30000)]
public class PetMessagePump : MonoBehaviour
{
    private const uint PM_REMOVE = 0x0001;
    private const uint WakeFallback = 0x8000 + 0x3F;   // WM_APP + 63 if registration fails
    private const long WakeIntervalTicks = 200 * TimeSpan.TicksPerMillisecond;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [DllImport("user32.dll", EntryPoint = "PeekMessageW", SetLastError = true)]
    private static extern bool PeekMessageW(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern void DisableProcessWindowsGhosting();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    private static bool installed;
    private static uint wakeMessage;

    // Counters: written on the main thread every frame, read by the watchdog thread for TICK lines.
    private static long lastPumpAt;
    private static int peekCalls;
    private static int msgsDispatched;
    private static int wakesPosted;
    private static int lastMsg;
    private static volatile string lastErr = "";

    private long lastWakeAt;
    private IntPtr targetHwnd;

    /// <summary>The private keep-alive message; the window hook filters it out of its log ring.</summary>
    public static uint WakeMessage { get { return wakeMessage != 0 ? wakeMessage : WakeFallback; } }

    /// <summary>Milliseconds since the last pumped frame; -1 before the first one.</summary>
    public static long PumpIdleMs
    {
        get
        {
            long t = Interlocked.Read(ref lastPumpAt);
            return t == 0 ? -1 : (DateTime.UtcNow.Ticks - t) / TimeSpan.TicksPerMillisecond;
        }
    }

    public static string Diag
    {
        get
        {
            return "peeks=" + Interlocked.CompareExchange(ref peekCalls, 0, 0) +
                   " dispatched=" + Interlocked.CompareExchange(ref msgsDispatched, 0, 0) +
                   " wakes=" + Interlocked.CompareExchange(ref wakesPosted, 0, 0) +
                   " lastMsg=0x" + Interlocked.CompareExchange(ref lastMsg, 0, 0).ToString("X4") +
                   (lastErr.Length == 0 ? "" : " err=" + lastErr);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (installed) return;
        installed = true;

        wakeMessage = RegisterWindowMessageW("StarryDeskPet.MessagePumpWake");
        try { DisableProcessWindowsGhosting(); } catch (Exception) { /* pre-Vista: the pump is the fix */ }

        try
        {
            var go = new GameObject("PetMessagePump");
            DontDestroyOnLoad(go);
            go.AddComponent<PetMessagePump>();
            Debug.Log("[PetMessagePump] installed (ghost disable, per-frame pump, wake msg=0x" +
                      WakeMessage.ToString("X") + ")");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetMessagePump] install failed: " + e.Message);
        }
    }

    private void Update()
    {
        long now = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref lastPumpAt, now);
        try
        {
            Pump();
            Wake(now);
        }
        catch (Exception e) { lastErr = e.GetType().Name + ": " + e.Message; }
    }

    /// <summary>Take every queued message for this thread and dispatch it to its window.</summary>
    private static void Pump()
    {
        Interlocked.Increment(ref peekCalls);
        MSG msg;
        while (PeekMessageW(out msg, IntPtr.Zero, 0, 0, PM_REMOVE))
        {
            Interlocked.Exchange(ref lastMsg, (int)msg.message);
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
            Interlocked.Increment(ref msgsDispatched);
        }
    }

    /// <summary>Post the private wake message to the player window about five times a second.</summary>
    private void Wake(long now)
    {
        if (now - lastWakeAt < WakeIntervalTicks) return;
        lastWakeAt = now;

        // The hook knows the window once installed; FindWindow covers the frames before that
        // and re-resolves if the player recreated its window.
        IntPtr h = targetHwnd;
        if (h != IntPtr.Zero && PostMessageW(h, WakeMessage, IntPtr.Zero, IntPtr.Zero))
        {
            Interlocked.Increment(ref wakesPosted);
            return;
        }
        h = PetClickThrough.HookedWindow;
        if (h == IntPtr.Zero) h = FindWindowW("UnityWndClass", null);
        targetHwnd = h;
        if (h != IntPtr.Zero && PostMessageW(h, WakeMessage, IntPtr.Zero, IntPtr.Zero))
            Interlocked.Increment(ref wakesPosted);
    }
}
