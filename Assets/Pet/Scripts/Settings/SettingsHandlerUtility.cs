using UnityEngine;

// Lightweight replacement for the old MEModLoader SettingsHandlerUtility:
// after a new avatar is loaded, ask every settings component to re-bind to it.
public static class SettingsHandlerUtility
{
    public static void ReloadAllSettingsHandlers()
    {
        foreach (var scale in Object.FindObjectsOfType<AvatarScaleController>(true))
        {
            if (scale != null) scale.SyncWithSlider();
        }

        foreach (var mb in Object.FindObjectsOfType<MonoBehaviour>(true))
        {
            if (mb == null) continue;
            mb.SendMessage("OnSettingsReloaded", SendMessageOptions.DontRequireReceiver);
        }
    }
}
