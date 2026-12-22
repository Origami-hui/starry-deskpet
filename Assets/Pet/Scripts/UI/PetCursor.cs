using System.Runtime.InteropServices;

/// <summary>
/// Native OS pointer shapes for UI hover feedback. Unity's Cursor.SetCursor needs a Texture2D
/// and cannot use the system hand cursor, so the Win32 cursor is set directly instead.
/// </summary>
public static class PetCursor
{
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private const int IDC_ARROW = 32512;
    private const int IDC_HAND = 32649;

    [DllImport("user32.dll")]
    private static extern System.IntPtr LoadCursor(System.IntPtr hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern System.IntPtr SetCursor(System.IntPtr hCursor);

    private static readonly System.IntPtr Arrow = LoadCursor(System.IntPtr.Zero, IDC_ARROW);
    private static readonly System.IntPtr Hand = LoadCursor(System.IntPtr.Zero, IDC_HAND);

    public static void ShowHand(bool hand)
    {
        SetCursor(hand ? Hand : Arrow);
    }
#else
    public static void ShowHand(bool hand) { }
#endif
}
