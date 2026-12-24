using System.Collections;
using UnityEngine;

/// <summary>
/// Farewell motion before quitting: when the pet is standing on the desktop (not hidden, not
/// lying on the taskbar, not sitting on a window edge) it plays
/// StreamingAssets/pet-animations/thankful.bundle once and then exits. From any other state
/// (hidden in the tray, laid on the taskbar, ...) the app quits immediately.
/// Both the settings-card 退出 button and the tray menu's 退出程序 route through
/// <see cref="RequestQuit"/> so there is exactly one exit path.
/// </summary>
public class PetExitPlayer : MonoBehaviour
{
    public const string BundleStem = "thankful";
    private const float MinHoldSeconds = 0.35f;
    // Blend from whatever pose the pet was in (idle, a mood, ...) into the farewell motion
    // instead of snapping to it on the first frame.
    private const float ExitCrossFadeSeconds = 0.30f;

    private static bool requested;
    private static PetExitPlayer runner;

    /// <summary>Quit the app; plays the farewell motion once first if the pet is on the desktop.</summary>
    public static void RequestQuit()
    {
        if (requested) return;
        if (!CanPlayOnDesktop())
        {
            QuitNow();
            return;
        }
        requested = true;
        // If the farewell coroutine dies (e.g. the exit call itself throws), do not leave
        // `requested` latched forever: a second click on 退出 must be able to try again.
        if (runner == null)
        {
            var go = new GameObject("PetExitPlayer");
            DontDestroyOnLoad(go);
            runner = go.AddComponent<PetExitPlayer>();
        }
        runner.StartCoroutine(runner.RunSafe());
    }

    private IEnumerator RunSafe()
    {
        IEnumerator inner = Run();
        while (true)
        {
            bool moved;
            try
            {
                moved = inner.MoveNext();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[PetExitPlayer] farewell sequence failed, quitting directly: " + e);
                requested = false;
                QuitNow();
                yield break;
            }
            if (!moved) yield break;
            yield return inner.Current;
        }
    }

    private IEnumerator Run()
    {
        float seconds = MinHoldSeconds;
        var motion = FindObjectOfType<EmotionMotionPlayer>();
        if (motion != null)
        {
            float clipSeconds;
            if (motion.PlayOnce(BundleStem, out clipSeconds, ExitCrossFadeSeconds))
                seconds = Mathf.Max(MinHoldSeconds, ExitCrossFadeSeconds + clipSeconds);
        }
        // Let the controller swap land on screen, then play exactly one pass before exiting.
        yield return null;
        yield return new WaitForSecondsRealtime(seconds);
        QuitNow();
    }

    /// <summary>Only a pet visibly standing on the desktop gets the farewell motion.</summary>
    private static bool CanPlayOnDesktop()
    {
        if (!PetVisibility.IsVisible) return false;
        if (PetTaskbarLay.Active) return false;

        var rig = FindDanceAnimator();
        if (rig == null) return false;
        try
        {
            if (GetBool(rig, "isWindowSit") || GetBool(rig, "isTaskbarSit") ||
                GetBool(rig, "isSitting") || GetBool(rig, "isDragging"))
                return false;
            var st = rig.GetCurrentAnimatorStateInfo(0);
            if (st.IsName("WindowSit") || st.IsName("Sitting")) return false;
        }
        catch { }
        return true;
    }

    private static Animator FindDanceAnimator()
    {
        foreach (var a in FindObjectsOfType<Animator>(true))
        {
            if (a == null || !a.isActiveAndEnabled || a.runtimeAnimatorController == null) continue;
            foreach (var p in a.parameters)
                if (p.type == AnimatorControllerParameterType.Bool && p.name == "isCustomDancing")
                    return a;
        }
        return null;
    }

    private static bool GetBool(Animator rig, string name)
    {
        foreach (var p in rig.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && p.name == name)
                return rig.GetBool(p.nameHash);
        return false;
    }

    private static void QuitNow()
    {
#if UNITY_EDITOR
        // An editor-compiled assembly can end up inside a player by mistake; the UnityEditor
        // call then throws FileNotFoundException and the app never exits. Fall back to the
        // player's own quit so the button works in both cases.
        try
        {
            UnityEditor.EditorApplication.isPlaying = false;
            return;
        }
        catch (System.Exception)
        {
        }
#endif
        Application.Quit();
    }
}
