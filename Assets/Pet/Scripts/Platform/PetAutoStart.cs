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
    /// The player executable of this install (SplashLauncher.exe forwards to it, but the Run
    /// entry points straight at the player so it can carry the -silent switch reliably).
    /// Empty when no player can be found.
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
                string player = Path.Combine(dirs[i], "StarryDeskPet.exe");
                if (File.Exists(player)) return player;
            }
            return "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Command line for the Run value. Sign-in starts hidden in the notification area: -silent
    /// makes the player hide the native window before Unity paints its splash and stay in the
    /// tray until the user picks 显示桌宠. -popupwindow keeps the window borderless from frame 0
    /// (the earlier sign-in cursor-mapping bug came from a framed startup window). The initial
    /// -screen-width/-screen-height is the compact host size so Unity creates its swapchain at
    /// the final size from frame 0; resizing a hidden startup window left Screen stuck at the
    /// initial value and the character invisible when the tray showed the pet.
    /// </summary>
    public static string CommandLine(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return "";
        Vector2 size = PetSplashHost.HostSize();
        return "\"" + exe + "\" -silent -popupwindow -screen-fullscreen 0 -screen-width " +
               Mathf.RoundToInt(size.x) + " -screen-height " + Mathf.RoundToInt(size.y);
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
    /// build (bare player path, launcher path, or without -silent) is rewritten once on
    /// startup. Never creates an entry the user did not ask for.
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
                // Only touch an entry that still starts this install (player or the launcher
                // beside it); leave entries pointing at another folder alone.
                string dir = Path.GetDirectoryName(exe) ?? "";
                bool sameInstall = cur.IndexOf(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   (dir.Length > 0 && cur.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!sameInstall) return;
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
