using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Last-chance diagnostics for "桌宠开着开着卡退".
///
/// Windows records these events as AppHangB1 / AppHangXProcB1 (UI thread stopped
/// responding) but Player.log stops at startup and no managed exception exists.
/// This logger:
///   1. appends Unity errors/exceptions (with stack traces) to pet-diag.log;
///   2. watches a main-thread heartbeat from a background thread. When the heartbeat
///      stops for 2.5 s (before Windows' ~5 s AppHang dialog lets the user kill the
///      process) it captures the hung main thread itself:
///        - the last marked stage (PetCrashLogger.Mark)
///        - RIP + a scan of the main thread stack mapped to module+offset
///        - the wait chain (GetThreadWaitChain): whether the thread is blocked on a
///          SendMessage / COM / ALPC and WHICH process/thread it is waiting on
///      and APPENDS the report to pet-hang.txt. The file is never overwritten at
///      startup, so evidence survives the next launch.
///   3. writes a clean-exit marker so a killed process is distinguishable.
///
/// Files: %USERPROFILE%\AppData\LocalLow\DefaultCompany\Starry Desk Pet\
///   pet-diag.log   (errors, start/exit)
///   pet-hang.txt   (stage trace + hang snapshots, append-only)
/// </summary>
public static class PetCrashLogger
{
    // Windows raises AppHang after ~5 s of not pumping messages and the process is usually
    // closed right after the dialog appears. Capture at 2 s, then again every 1.5 s while the
    // condition persists.
    private const int HangMs = 2000;
    private const int CaptureIntervalMs = 1500;

    private static readonly object Sync = new object();
    private static readonly object HangLock = new object();
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    private static string logPath;
    private static string hangPath;
    private static long lastHeartbeat;
    private static volatile string stage = "startup";
    private static volatile bool watching;
    private static uint mainThreadId;
    private static int captureSeq;
    private static long nextCaptureAt;
    private static int stackCaptureBusy;
    private static long nextTickAt;
    private static IntPtr ownHwnd;
    private static long ownHwndAt;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Init()
    {
        try
        {
            logPath = Path.Combine(Application.persistentDataPath, "pet-diag.log");
            hangPath = Path.Combine(Application.persistentDataPath, "pet-hang.txt");
            RotateIfNeeded(logPath, 2L * 1024 * 1024);
            RotateIfNeeded(hangPath, 256L * 1024);
            mainThreadId = GetCurrentThreadId();
            AppendHang("\n=== START " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
                       " unity=" + Application.unityVersion + " tid=" + mainThreadId + " ===\n");
            Write("=== START " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                  " unity=" + Application.unityVersion + " ===");
        }
        catch { }

        Application.logMessageReceived += OnUnityLog;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        Application.quitting += OnQuit;

        lastHeartbeat = DateTime.UtcNow.Ticks;
        nextCaptureAt = lastHeartbeat;
        if (!watching)
        {
            watching = true;
            var watcher = new Thread(WatchLoop)
            {
                IsBackground = true,
                Name = "PetCrashWatch"
            };
            watcher.Start();
        }

        // A minimal MonoBehaviour supplies the heartbeat: when the main thread
        // blocks in a native call, Update stops and the watcher notices.
        try
        {
            var go = new GameObject("PetDiagHeartbeat");
            go.AddComponent<Heartbeat>();
            UnityEngine.Object.DontDestroyOnLoad(go);
        }
        catch (Exception e) { Write("heartbeat install failed: " + e.Message); }
    }

    private sealed class Heartbeat : MonoBehaviour
    {
        private void Update() { Interlocked.Exchange(ref lastHeartbeat, DateTime.UtcNow.Ticks); }
    }

    private static void WatchLoop()
    {
        while (watching)
        {
            Thread.Sleep(250);
            try
            {
                long now = DateTime.UtcNow.Ticks;
                long idleMs = (now - Interlocked.Read(ref lastHeartbeat)) / TimeSpan.TicksPerMillisecond;

                // Two independent hang definitions:
                //  (a) our managed heartbeat (Update stopped being called at all), and
                //  (b) Windows' own verdict (IsHungAppWindow) — true when the window stopped
                //      pumping messages even if something in managed land still ticks.
                // TICK lines prove the watchdog itself is alive and what both signals said.
                IntPtr hwnd = ResolveOwnWindow(now);
                bool hungWin = false;
                if (hwnd != IntPtr.Zero)
                {
                    try { hungWin = IsHungAppWindow(hwnd); } catch { }
                }

                if (now >= nextTickAt)
                {
                    // Liveness proof only: every 30 s (was 2 s) keeps the file small while still
                    // showing the watchdog was alive. The file is also rotated live at 256 KB
                    // instead of only on the next launch.
                    nextTickAt = now + TimeSpan.TicksPerSecond * 30;
                    lock (HangLock) { RotateIfNeeded(hangPath, 256L * 1024); }
                    AppendHang("TICK " + DateTime.Now.ToString("HH:mm:ss.fff") +
                               " idle=" + idleMs + "ms hungwin=" + (hungWin ? "True" : "False") +
                               " pumpIdle=" + PetMessagePump.PumpIdleMs + "ms " + PetMessagePump.Diag +
                               " hwnd=0x" + hwnd.ToInt64().ToString("X") +
                               " stage=[" + stage + "]\n");
                }

                bool stale = idleMs >= HangMs;
                if (stale || hungWin)
                {
                    if (now >= nextCaptureAt)
                    {
                        nextCaptureAt = now + TimeSpan.TicksPerMillisecond * CaptureIntervalMs;
                        int seq = Interlocked.Increment(ref captureSeq);
                        uint tid = mainThreadId;
                        try
                        {
                            if (hwnd != IntPtr.Zero)
                            {
                                uint pid;
                                uint wtid = GetWindowThreadProcessId(hwnd, out pid);
                                if (wtid != 0) tid = wtid;
                            }
                        }
                        catch { }
                        CaptureHang(idleMs, seq, hungWin, tid);
                    }
                }
                else if (captureSeq != 0)
                {
                    AppendHang("=== RECOVERED " + DateTime.Now.ToString("HH:mm:ss.fff") +
                               " heartbeat back, idle=" + idleMs + "ms ===\n");
                    captureSeq = 0;
                    nextCaptureAt = 0;
                }
            }
            catch (Exception e)
            {
                try { AppendHang("watch error: " + e.Message + "\n"); } catch { }
            }
        }
    }

    private static IntPtr ResolveOwnWindow(long now)
    {
        if (ownHwnd != IntPtr.Zero && now < ownHwndAt) return ownHwnd;
        ownHwndAt = now + TimeSpan.TicksPerSecond * 3;
        try
        {
            IntPtr h = Process.GetCurrentProcess().MainWindowHandle;
            if (h != IntPtr.Zero) ownHwnd = h;
        }
        catch { }
        return ownHwnd;
    }

    private static void CaptureHang(long idleMs, int seq, bool hungWin, uint tid)
    {
        // Write the header FIRST: if any capture step below blocks, the stage at least
        // survives. Last time the whole report was lost because AppendHang ran only after
        // every step and GetThreadContext blocked forever (main thread in a kernel wait
        // keeps SuspendThread pending, so GetThreadContext never returns).
        AppendHang("\n--- HANG #" + seq + " " + DateTime.Now.ToString("HH:mm:ss.fff") +
                   " idle=" + idleMs + "ms hungwin=" + (hungWin ? "True" : "False") +
                   " tid=" + tid + " stage=[" + stage + "] ---\n");
        try { AppendHang(DescribeWaitChain(tid)); }
        catch (Exception e) { AppendHang("waitchain error: " + e.Message + "\n"); }
        if (seq == 1)
        {
            try { AppendHang(PetClickThrough.DumpRecentMessages()); }
            catch { }
        }

        // Register/stack harvest runs on its own throw-away thread and may block forever
        // without holding back the wait-chain report or the next capture.
        if (Interlocked.CompareExchange(ref stackCaptureBusy, 1, 0) == 0)
        {
            try
            {
                var t = new Thread(() =>
                {
                    try { AppendHang(DescribeRegistersAndStack(tid)); }
                    catch (Exception e) { AppendHang("stack error: " + e.Message + "\n"); }
                    finally { Interlocked.Exchange(ref stackCaptureBusy, 0); }
                }) { IsBackground = true, Name = "PetCrashStack" };
                t.Start();
            }
            catch { Interlocked.Exchange(ref stackCaptureBusy, 0); }
        }
    }

    // ---- wait chain ---------------------------------------------------------

    private static string DescribeWaitChain(uint tid)
    {
        var sb = new StringBuilder();
        IntPtr h = OpenThreadWaitChainSession(0, IntPtr.Zero);
        if (h == IntPtr.Zero)
        {
            sb.Append("OpenThreadWaitChainSession failed err=").Append(Marshal.GetLastWin32Error()).Append('\n');
            return sb.ToString();
        }
        try
        {
            const int MaxNodes = 16;
            const int NodeSize = 280;   // sizeof(WAITCHAIN_NODE_INFO)
            uint count = MaxNodes;
            var buf = new byte[MaxNodes * NodeSize];
            int cycle;
            bool ok = GetThreadWaitChain(h, IntPtr.Zero, 0, tid, ref count, buf, out cycle);
            if (!ok)
            {
                count = MaxNodes;
                ok = GetThreadWaitChain(h, IntPtr.Zero, 7, tid, ref count, buf, out cycle);
            }
            if (!ok)
            {
                sb.Append("GetThreadWaitChain failed err=").Append(Marshal.GetLastWin32Error()).Append('\n');
                return sb.ToString();
            }
            sb.Append("WaitChain cycle=").Append(cycle).Append(" nodes=").Append(count).Append('\n');
            for (int i = 0; i < count && i < MaxNodes; i++)
            {
                int b = i * NodeSize;
                uint type = BitConverter.ToUInt32(buf, b);
                uint status = BitConverter.ToUInt32(buf, b + 4);
                sb.Append("  node").Append(i).Append(" type=").Append(type).Append(TypeName(type))
                  .Append(" status=").Append(status);
                if (type == 1)
                {
                    uint pid = BitConverter.ToUInt32(buf, b + 8);
                    uint th = BitConverter.ToUInt32(buf, b + 12);
                    uint wait = BitConverter.ToUInt32(buf, b + 16);
                    uint cs = BitConverter.ToUInt32(buf, b + 20);
                    string pname = "";
                    try { pname = Process.GetProcessById((int)pid).ProcessName; } catch { }
                    sb.Append(" pid=").Append(pid).Append(pid == tid ? "(self)" : "")
                      .Append(" thread=").Append(th).Append('(').Append(pname).Append(')')
                      .Append(" waitTime=").Append(wait).Append(" ctxSwitches=").Append(cs);
                }
                else
                {
                    string name = Encoding.Unicode.GetString(buf, b + 8, 256);
                    int z = name.IndexOf('\0');
                    if (z >= 0) name = name.Substring(0, z);
                    if (name.Length > 0) sb.Append(" name=").Append(name);
                    long timeout = BitConverter.ToInt64(buf, b + 264);
                    if (timeout != 0) sb.Append(" timeout=").Append(timeout);
                }
                sb.Append('\n');
            }
        }
        finally { CloseThreadWaitChainSession(h); }
        return sb.ToString();
    }

    private static string TypeName(uint t)
    {
        switch (t)
        {
            case 1: return "(Thread)";
            case 2: return "(Com)";
            case 3: return "(CriticalSection)";
            case 4: return "(SendMessage)";
            case 5: return "(Mutex)";
            case 6: return "(Alpc)";
            case 7: return "(ComActivation)";
            default: return "";
        }
    }

    // ---- registers + stack of the hung main thread --------------------------

    private const uint THREAD_SUSPEND_RESUME = 0x0002;
    private const uint THREAD_GET_CONTEXT = 0x0008;
    private const uint THREAD_QUERY_INFORMATION = 0x0040;
    private const uint CONTEXT_CONTROL_X64 = 0x00100001; // CONTEXT_AMD64 | CONTEXT_CONTROL
    private const int CTX_FLAGS_OFF = 0x30;
    private const int CTX_RSP_OFF = 0x98;
    private const int CTX_RIP_OFF = 0xF8;

    private struct ModRange { public ulong start, end; public string name; }
    private static List<ModRange> modules;

    private static void EnsureModules()
    {
        if (modules != null) return;
        var list = new List<ModRange>();
        try
        {
            foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            {
                ulong b = (ulong)m.BaseAddress.ToInt64();
                list.Add(new ModRange { start = b, end = b + (ulong)m.ModuleMemorySize, name = m.ModuleName });
            }
        }
        catch { }
        modules = list;
    }

    private static string Resolve(ulong addr)
    {
        foreach (var m in modules)
            if (addr >= m.start && addr < m.end) return m.name + "+0x" + (addr - m.start).ToString("X");
        return "0x" + addr.ToString("X");
    }

    private static string DescribeRegistersAndStack(uint tid)
    {
        var sb = new StringBuilder();
        EnsureModules();
        IntPtr h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, false, tid);
        if (h == IntPtr.Zero)
        {
            sb.Append("OpenThread failed err=").Append(Marshal.GetLastWin32Error()).Append('\n');
            return sb.ToString();
        }
        try
        {
            IntPtr raw = Marshal.AllocHGlobal(0x500 + 16);
            try
            {
                IntPtr ctx = new IntPtr((raw.ToInt64() + 15) & ~15L);
                Marshal.Copy(new byte[0x500], 0, ctx, 0x500);
                Marshal.WriteInt32(ctx, CTX_FLAGS_OFF, unchecked((int)CONTEXT_CONTROL_X64));
                SuspendThread(h);
                try
                {
                    if (!GetThreadContext(h, ctx))
                    {
                        sb.Append("GetThreadContext failed err=").Append(Marshal.GetLastWin32Error()).Append('\n');
                    }
                    else
                    {
                        ulong rip = (ulong)Marshal.ReadInt64(ctx, CTX_RIP_OFF);
                        ulong rsp = (ulong)Marshal.ReadInt64(ctx, CTX_RSP_OFF);
                        sb.Append("RIP=").Append(Resolve(rip)).Append(" (0x").Append(rip.ToString("X")).Append(")\n");
                        sb.Append("RSP=0x").Append(rsp.ToString("X")).Append('\n');

                        const int StackBytes = 6144;
                        var buf = new byte[StackBytes];
                        IntPtr read;
                        if (ReadProcessMemory(GetCurrentProcess(), new IntPtr((long)rsp), buf,
                                new IntPtr(StackBytes), out read))
                        {
                            int n = (int)read;
                            int shown = 0;
                            for (int off = 0; off + 8 <= n && shown < 80; off += 8)
                            {
                                ulong v = BitConverter.ToUInt64(buf, off);
                                string m = null;
                                foreach (var mr in modules)
                                    if (v >= mr.start && v < mr.end)
                                    {
                                        m = mr.name + "+0x" + (v - mr.start).ToString("X");
                                        break;
                                    }
                                if (m == null) continue;
                                sb.Append("  [sp+0x").Append(off.ToString("X3")).Append("] ").Append(m).Append('\n');
                                shown++;
                            }
                        }
                        else
                        {
                            sb.Append("ReadProcessMemory failed err=").Append(Marshal.GetLastWin32Error()).Append('\n');
                        }
                    }
                }
                finally { ResumeThread(h); }
            }
            finally { Marshal.FreeHGlobal(raw); }
        }
        finally { CloseHandle(h); }
        return sb.ToString();
    }

    // ---- stage marks + files -------------------------------------------------

    private static void AppendHang(string text)
    {
        if (string.IsNullOrEmpty(hangPath)) return;
        try
        {
            lock (HangLock) { File.AppendAllText(hangPath, text, Utf8); }
        }
        catch { }
    }

    /// <summary>
    /// Mark the last main-thread operation. Single volatile write, never touches disk:
    /// the watchdog reads it when a hang is detected.
    /// </summary>
    public static void Mark(string where)
    {
        if (!string.IsNullOrEmpty(where)) stage = where;
    }

    private static int diagWrites;

    /// <summary>Append one line to pet-diag.log. Safe from any thread.</summary>
    public static void Write(string message)
    {
        if (string.IsNullOrEmpty(logPath) || string.IsNullOrEmpty(message)) return;
        try
        {
            lock (Sync)
            {
                File.AppendAllText(logPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine,
                    Utf8);
                // Rotate while running too: a long session with repeated warnings used to grow
                // the file without bound until the next launch.
                if (++diagWrites >= 200)
                {
                    diagWrites = 0;
                    RotateIfNeeded(logPath, 2L * 1024 * 1024);
                }
            }
        }
        catch { }
    }

    private static void RotateIfNeeded(string path, long maxBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < maxBytes) return;
            string old = path + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(path, old);
        }
        catch { }
    }

    private static void OnUnityLog(string condition, string stackTrace, LogType type)
    {
        if (type == LogType.Log || type == LogType.Warning) return;
        Write("[" + type + "] " + condition +
              (string.IsNullOrEmpty(stackTrace) ? "" : Environment.NewLine + stackTrace));
    }

    private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        Write("!!! UNHANDLED EXCEPTION: " + e.ExceptionObject);
    }

    private static void OnQuit()
    {
        Write("=== CLEAN EXIT " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
        AppendHang("=== CLEAN EXIT " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " ===\n");
        watching = false;
    }

    // ---- P/Invoke ------------------------------------------------------------

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint SuspendThread(IntPtr hThread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr hThread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetThreadContext(IntPtr hThread, IntPtr lpContext);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr baseAddr,
        [Out] byte[] buffer, IntPtr size, out IntPtr bytesRead);

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr OpenThreadWaitChainSession(uint flags, IntPtr callback);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetThreadWaitChain(IntPtr handle, IntPtr context, uint flags,
        uint threadId, ref uint nodeCount, [Out] byte[] nodes, out int isCycle);
    [DllImport("advapi32.dll")]
    private static extern void CloseThreadWaitChainSession(IntPtr handle);
}
