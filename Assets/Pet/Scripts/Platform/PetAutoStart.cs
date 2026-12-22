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
                    key.SetValue(ValueName, "\"" + exe + "\"", Microsoft.Win32.RegistryValueKind.String);
                    Debug.Log("[AutoStart] enabled -> " + exe);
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
}
