using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// M5: when the pet window has been hidden for a while (tray hide / fullscreen game mode),
/// reclaim unused Unity assets and trim the process working set so a hidden pet stops holding
/// tens of MB of pages it cannot show anyway. Never runs while visible.
/// </summary>
public class PetMemoryTrim : MonoBehaviour
{
    public float hiddenDelaySeconds = 30f;
    public float visibleCooldownSeconds = 60f;

    private bool hiddenSinceSet;
    private float hiddenSince;
    private float nextAllowedAt;
    private bool busy;
    private float nextCheckAt;

    private void Awake()
    {
        hiddenDelaySeconds = 30f;
        visibleCooldownSeconds = 60f;
    }

    private void Update()
    {
        if (busy) return;
        float now = Time.unscaledTime;
        if (now < nextCheckAt) return;
        nextCheckAt = now + 2f;

        bool visible = PetVisibility.IsVisible;
        if (visible)
        {
            hiddenSinceSet = false;
            return;
        }
        if (!hiddenSinceSet)
        {
            hiddenSinceSet = true;
            hiddenSince = now;
            return;
        }
        if (now < nextAllowedAt) return;
        if (now - hiddenSince < hiddenDelaySeconds) return;
        StartCoroutine(TrimRoutine());
    }

    private IEnumerator TrimRoutine()
    {
        busy = true;
        float started = Time.unscaledTime;
        yield return Resources.UnloadUnusedAssets();
        yield return null;
        int before = (int)(System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20);
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
        try
        {
            SetProcessWorkingSetSize(GetCurrentProcess(), new System.IntPtr(-1), new System.IntPtr(-1));
        }
        catch { }
        int after = (int)(System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20);
        Debug.Log("[MemoryTrim] hidden for " + Mathf.RoundToInt(Time.unscaledTime - started) +
                  "s+, working set " + before + "MB -> " + after + "MB");
        nextAllowedAt = Time.unscaledTime + visibleCooldownSeconds;
        hiddenSince = Time.unscaledTime;   // re-arm: one trim per hidden stretch
        busy = false;
    }

    [DllImport("kernel32.dll")]
    private static extern System.IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(System.IntPtr hProcess, System.IntPtr min, System.IntPtr max);
}
