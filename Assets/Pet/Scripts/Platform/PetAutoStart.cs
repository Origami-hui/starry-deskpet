using System;
using System.IO;
using UnityEngine;

/// <summary>
/// Windows sign-in auto-start via the per-user Run key (HKCU, no admin rights needed).
/// Off by default: nothing is written until the user flips 设置 → 其他 → 开机自启动.
/// </summary>
public static class PetAutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "StarryDeskPet";

    /// <summary>
    /// The launcher to put in the Run key: SplashLauncher.exe beside (or one level above) the
    /// player when the user has one - that is the supported way to start the pet - otherwise
    /// the player executable itself. Empty when neither can be found.
    /// </summary>
    public static string ExecutablePath()
    {
        try
        {
            string dir = Path.GetDirectoryName(Application.dataPath);
            if (string.IsNullOrEmpty(dir)) return "";
            string[] dirs =
            {
                dir,
                Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? ""
            };
            for (int i = 0; i < dirs.Length; i++)
            {
                if (string.IsNullOrEmpty(dirs[i])) continue;
                string launcher = Path.Combine(dirs[i], "SplashLauncher.exe");
                if (File.Exists(launcher)) return launcher;
            }
            string player = Path.Combine(dir, "StarryDeskPet.exe");
            if (File.Exists(player)) return player;
            return "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Command line for the Run value. SplashLauncher takes no extra flags (it adds the popup
    /// / monitor arguments itself). Launched directly, the player must be told to create the
    /// borderless popup window up front: without -popupwindow Unity first creates a framed
    /// window at its own default size/placement and PetWindowLayout only strips the frame
    /// afterwards, which is exactly the sign-in path that left the pet's screen metrics and
    /// cursor mapping inconsistent while a normal launch (same borderless window from frame 0)
    /// was fine.
    /// </summary>
    public static string CommandLine(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return "";
        string cmd = "\"" + exe + "\"";
        if (exe.EndsWith("StarryDeskPet.exe", StringComparison.OrdinalIgnoreCase))
            cmd += " -popupwindow -screen-fullscreen 0";
        return cmd;
    }

    /// <summary>Writes or removes the Run entry. Returns false when the registry write failed.</summary>
    public static bool Apply(bool enabled)
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return false;
                if (enabled)
                {
                    string exe = ExecutablePath();
                    if (string.IsNullOrEmpty(exe)) return false;
                    string cmd = CommandLine(exe);
                    key.SetValue(ValueName, cmd, Microsoft.Win32.RegistryValueKind.String);
                    Debug.Log("[AutoStart] enabled -> " + cmd);
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                    Debug.Log("[AutoStart] disabled");
                }
            }
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[AutoStart] failed: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Keep an existing sign-in entry in step with this executable: an entry left by an older
    /// build (bare player path without the popup flags, or pointing at a folder that now has
    /// SplashLauncher beside the player) is rewritten once on startup. Never creates an entry
    /// the user did not ask for.
    /// </summary>
    public static void RepairIfNeeded()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return;
                string cur = key.GetValue(ValueName, null) as string;
                if (string.IsNullOrEmpty(cur)) return;
                string exe = ExecutablePath();
                if (string.IsNullOrEmpty(exe)) return;
                string want = CommandLine(exe);
                if (string.Equals(cur.Trim(), want, StringComparison.OrdinalIgnoreCase)) return;
                // Only touch an entry that still starts this folder's player; leave anything else.
                if (cur.IndexOf(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase) < 0) return;
                key.SetValue(ValueName, want, Microsoft.Win32.RegistryValueKind.String);
                Debug.Log("[AutoStart] repaired Run entry -> " + want + " (was " + cur + ")");
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[AutoStart] repair failed: " + e.Message);
        }
    }
}
