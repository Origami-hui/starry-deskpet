using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using Process = System.Diagnostics.Process;

/// <summary>
/// Keeps child helper processes (DSH runtime / WeChat sidecar) from outliving the pet.
///
/// A plain Process.Kill only stops the direct child, and if the Unity player exits abnormally
/// (crash, taskkill /F, test harness) the child is not stopped at all. A leftover DSH web
/// sidecar keeps polling the same WeChat account and sharing the same DSH_HOME, so the next
/// launch ends up with two pollers flipping over the same bound account: WeChat gets
/// "Message submission was attempted, but the task outcome is unconfirmed" notices while the
/// live sidecar is still busy on the same turn, and the sidecar's subprocess job runner fails.
///
/// Two layers of protection:
///   1. Each spawned child is assigned to a Windows Job Object with KILL_ON_JOB_CLOSE. When
///      this process dies - even without running OnApplicationQuit - the OS closes the job
///      handle and terminates the whole child tree.
///   2. The child pid is written to a small pid file before/after start. On the next spawn the
///      pid file is reaped first, covering builds/runs that predate the job object (or runs
///      where assigning the job failed).
/// </summary>
public static class PetProcessJob
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// Puts the started child (and anything it spawns later) into a kill-on-close job.
    /// Returns the job handle, or IntPtr.Zero when the OS rejects it (callers still keep the
    /// pid file fallback). Never throws.
    /// </summary>
    public static IntPtr Attach(Process p)
    {
        if (p == null) return IntPtr.Zero;
        IntPtr job = IntPtr.Zero;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                Debug.LogWarning("[PetProcJob] CreateJobObject failed err=" + Marshal.GetLastWin32Error());
                return IntPtr.Zero;
            }
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            bool ok = SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));
            if (!ok)
            {
                Debug.LogWarning("[PetProcJob] SetInformationJobObject failed err=" + Marshal.GetLastWin32Error());
                CloseHandle(job);
                return IntPtr.Zero;
            }
            if (!AssignProcessToJobObject(job, p.Handle))
            {
                Debug.LogWarning("[PetProcJob] AssignProcessToJobObject failed err=" + Marshal.GetLastWin32Error() +
                                 " pid=" + SafePid(p));
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetProcJob] attach failed: " + e.Message);
            if (job != IntPtr.Zero) { try { CloseHandle(job); } catch { } }
            return IntPtr.Zero;
        }
    }

    /// <summary>Closes the job handle; with KILL_ON_JOB_CLOSE this also kills the child tree.</summary>
    public static void Close(ref IntPtr job)
    {
        if (job == IntPtr.Zero) return;
        try { CloseHandle(job); } catch { }
        job = IntPtr.Zero;
    }

    public static void WritePidFile(string pidFile, Process p)
    {
        if (string.IsNullOrEmpty(pidFile) || p == null) return;
        try
        {
            string dir = Path.GetDirectoryName(pidFile);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(pidFile, p.Id.ToString(), Encoding.ASCII);
        }
        catch { }
    }

    public static void DeletePidFile(string pidFile)
    {
        if (string.IsNullOrEmpty(pidFile)) return;
        try { if (File.Exists(pidFile)) File.Delete(pidFile); } catch { }
    }

    /// <summary>
    /// Kills a process recorded in a pid file from an earlier run, but only when it is still
    /// one of our DSH runtime processes (guards against pid reuse by an unrelated process).
    /// </summary>
    public static void ReapStalePid(string pidFile)
    {
        if (string.IsNullOrEmpty(pidFile)) return;
        try
        {
            if (!File.Exists(pidFile)) return;
            string text = File.ReadAllText(pidFile).Trim();
            int pid;
            if (int.TryParse(text, out pid) && pid > 0)
            {
                try
                {
                    var p = Process.GetProcessById(pid);
                    string name = p.ProcessName ?? "";
                    if (name.StartsWith("deepseek-harness", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogWarning("[PetProcJob] reaping stale runtime pid=" + pid + " name=" + name);
                        try { p.Kill(); p.WaitForExit(1500); } catch { }
                    }
                }
                catch (ArgumentException) { /* already exited */ }
                catch (InvalidOperationException) { /* already exited */ }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetProcJob] reap failed: " + e.Message);
        }
        DeletePidFile(pidFile);
    }

    private static int SafePid(Process p)
    {
        try { return p.Id; } catch { return -1; }
    }
}
