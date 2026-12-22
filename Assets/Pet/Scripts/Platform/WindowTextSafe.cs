using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Cross-process-safe replacement for <c>GetWindowTextLength</c>.
///
/// WHY: GetWindowTextLength() sends WM_GETTEXTLENGTH to the target window with
/// SendMessage semantics and NO timeout. The pet enumerates all top-level windows
/// several times per second; a single hung window (a game, a stalled browser, a
/// UWP shell, Task Manager's elevated windows) then blocks the Unity main thread
/// forever. Windows reports that as AppHangB1 ("Stopped responding and was closed")
/// with no managed exception in Player.log - exactly the observed symptom.
///
/// SendMessageTimeout + SMTO_ABORTIFHUNG bounds a SINGLE call, but that is not
/// enough: every enumerated window is probed (some twice), so a desktop full of
/// slow/elevated windows multiplies the timeout into multiple seconds of blocking.
/// That is why the hang appeared only when Task Manager was open (many new, partly
/// unresponsive windows) and never at idle. Two extra guards fix the cumulative case:
///   1. a short per-call timeout (60ms);
///   2. a per-frame budget: once the enumeration has spent BUDGET_MS in total,
///      further probes return 0 immediately. One slow desktop can no longer stall
///      the whole frame.
/// Slow probes are counted in memory and reported at most once, never written to
/// disk from inside the enumeration loop (synchronous File IO there made it worse).
/// </summary>
public static class WindowTextSafe
{
    private const uint WM_GETTEXTLENGTH = 0x000E;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint TIMEOUT_MS = 60;
    private const long BUDGET_MS = 40;          // max total probe time per enumeration burst
    private const int MAX_TITLE_CHARS = 8192;

    private static readonly Stopwatch Burst = Stopwatch.StartNew();
    private static int slowProbes;
    private static bool slowReported;
    private static readonly Dictionary<IntPtr, CachedLen> Cache =
        new Dictionary<IntPtr, CachedLen>();

    private struct CachedLen
    {
        public int length;
        public float expiresAt;
    }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam,
        IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    /// <summary>Title length, or 0 when hung / no title / probe budget exhausted.</summary>
    public static int Length(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return 0;

        // Short-lived cache: the same window is probed twice per enumeration, and the
        // enumeration runs several times a second. A 0.5s entry removes the duplicate
        // cross-process sends without ever going stale enough to matter for window sitting.
        float now = Time.unscaledTime;
        CachedLen cached;
        if (Cache.TryGetValue(hWnd, out cached) && now < cached.expiresAt) return cached.length;

        // Global per-burst budget. BeginBurst() resets the clock once at the start of each
        // enumeration; once spent, every remaining window in that burst is skipped.
        if (Burst.ElapsedMilliseconds >= BUDGET_MS)
        {
            Cache[hWnd] = new CachedLen { length = 0, expiresAt = now + 0.25f };
            return 0;
        }

        var sw = Stopwatch.StartNew();
        UIntPtr result;
        IntPtr ok = SendMessageTimeout(hWnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero,
            SMTO_ABORTIFHUNG, TIMEOUT_MS, out result);
        sw.Stop();

        int len = 0;
        if (ok != IntPtr.Zero)
        {
            ulong v = result.ToUInt64();
            if (v > 0 && v <= MAX_TITLE_CHARS) len = (int)v;
        }
        if (sw.ElapsedMilliseconds >= 40) slowProbes++;

        Cache[hWnd] = new CachedLen { length = len, expiresAt = now + 0.5f };
        return len;
    }

    /// <summary>Call once at the start of a window-enumeration pass.</summary>
    public static void BeginBurst()
    {
        Burst.Restart();
        if (Cache.Count > 512) Cache.Clear();   // bound memory over long sessions
    }

    /// <summary>Report accumulated slow probes once (safe to call from a normal Update).</summary>
    public static void ReportSlow()
    {
        if (slowProbes == 0 || slowReported) return;
        slowReported = true;
        PetCrashLogger.Write("[WindowTextSafe] " + slowProbes +
                             " slow/hung window title probes this session (budgeted, not blocking)");
    }
#else
    public static int Length(IntPtr hWnd) { return 0; }
    public static void BeginBurst() { }
    public static void ReportSlow() { }
#endif
}
