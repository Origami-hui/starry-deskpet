/// <summary>
/// Single source of truth for "is the pet on screen".
///
/// The host is a transparent, click-through overlay covering the virtual desktop, so hiding
/// the pet is simply ShowWindow(SW_HIDE) on the native Unity window: nothing is left on screen,
/// nothing intercepts clicks, and every gameplay system (voice hotkeys included) keeps running.
/// SW_SHOWNOACTIVATE is used on the way back so the tray never steals focus from the user's app.
/// </summary>
public static class PetVisibility
{
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    /// <summary>
    /// Raised after the window has just been shown again (tray toggle, game-mode restore, ...).
    /// Lets a feature that hid the pet on its own undo its visual state before the next frame
    /// is drawn, instead of relying on a polling frame of "visible" afterwards.
    /// </summary>
    public static event System.Action Shown;

    public static bool IsVisible
    {
        get
        {
            System.IntPtr h = FindWindowW("UnityWndClass", null);
            return h != System.IntPtr.Zero && IsWindowVisible(h);
        }
    }

    public static void SetVisible(bool visible)
    {
        System.IntPtr h = FindWindowW("UnityWndClass", null);
        if (h == System.IntPtr.Zero) return;
        bool wasVisible = IsWindowVisible(h);
        ShowWindow(h, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
        if (visible && !wasVisible)
        {
            var handler = Shown;
            if (handler != null)
            {
                try { handler(); }
                catch (System.Exception e) { UnityEngine.Debug.LogWarning("[PetVisibility] Shown handler failed: " + e.Message); }
            }
        }
    }

    public static void Toggle() { SetVisible(!IsVisible); }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern System.IntPtr FindWindowW(string className, string windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(System.IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(System.IntPtr hWnd, int nCmdShow);
#else
    // Never touch the editor's own window from a "minimize to tray" click.
    public static event System.Action Shown { add { } remove { } }
    public static bool IsVisible { get { return true; } }
    public static void SetVisible(bool visible) { }
    public static void Toggle() { }
#endif
}
