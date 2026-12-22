using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Renders the one-line "DSH 运行时" status row shared by the settings card and the DSH config
/// popup. Both panels used to compute the same ready/busy/failed colours, button caption and
/// CanvasGroup alpha separately; extracting it keeps the two rows in lockstep.
/// </summary>
public static class PetDshRuntimeRowUi
{
    /// <summary>
    /// Refreshes the row from <see cref="PetDshRuntimeInstaller.Instance"/>. Returns the new cache
    /// key; callers skip the work next frame when the returned key is unchanged.
    /// </summary>
    public static string Refresh(Text status, Button button, Text buttonLabel,
                                 bool brainEnabled, string idleReadyText, string idleText,
                                 string actionText, bool bindFailureHint, string lastKey)
    {
        if (status == null) return lastKey;
        var installer = PetDshRuntimeInstaller.Instance;
        bool ready = installer.IsInstalled;
        bool busy = installer.IsBusy;
        bool failed = installer.Phase == DshRuntimeInstallPhase.Failed;
        string statusText = installer.StatusText();
        string key = brainEnabled + "|" + statusText + "|" + ready + "|" + busy + "|" + failed;
        if (key == lastKey) return lastKey;

        if (!brainEnabled)
        {
            status.text = ready ? idleReadyText : idleText;
            status.color = PetUIFactory.TextFaint;
        }
        else
        {
            status.text = statusText;
            status.color = ready ? PetUIFactory.Ok
                : (failed ? PetUIFactory.Danger : (busy ? PetUIFactory.Accent : PetUIFactory.TextFaint));
        }

        if (buttonLabel != null)
        {
            if (!brainEnabled) buttonLabel.text = actionText;
            else if (ready) buttonLabel.text = "已安装";
            else if (busy) buttonLabel.text = "…";
            else if (failed) buttonLabel.text = "重试";
            else buttonLabel.text = actionText;
        }

        if (button != null)
        {
            bool clickable = brainEnabled && !busy && !ready;
            button.interactable = clickable;
            var cg = button.GetComponent<CanvasGroup>();
            if (cg == null) cg = button.gameObject.AddComponent<CanvasGroup>();
            cg.alpha = clickable ? 1f : (brainEnabled ? 0.45f : 0.35f);

            if (bindFailureHint && failed && !string.IsNullOrEmpty(installer.Error))
            {
                var hint = button.GetComponent<PetHintHover>();
                if (hint == null) hint = button.gameObject.AddComponent<PetHintHover>();
                hint.Bind(installer.Error);
            }
        }
        return key;
    }
}
