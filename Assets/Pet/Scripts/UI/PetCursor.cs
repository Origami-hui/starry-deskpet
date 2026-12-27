using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Native OS pointer shapes for UI hover feedback. Unity's Cursor.SetCursor needs a Texture2D
/// and cannot use the system hand/size cursors, so the Win32 cursor is set directly instead.
/// Several widgets can be hovered through ownership changes in one frame, so active requests
/// are kept in a small registry keyed by owner and the strongest one wins (SizeNS > Hand > Arrow).
/// </summary>
public static class PetCursor
{
    public enum Kind
    {
        Arrow = 0,
        Hand = 1,
        SizeNS = 2,   // vertical resize (↕)
    }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private const int IDC_ARROW = 32512;
    private const int IDC_HAND = 32649;
    private const int IDC_SIZENS = 32645;

    [DllImport("user32.dll")]
    private static extern System.IntPtr LoadCursor(System.IntPtr hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern System.IntPtr SetCursor(System.IntPtr hCursor);

    private static readonly System.IntPtr Arrow = LoadCursor(System.IntPtr.Zero, IDC_ARROW);
    private static readonly System.IntPtr Hand = LoadCursor(System.IntPtr.Zero, IDC_HAND);
    private static readonly System.IntPtr SizeNS = LoadCursor(System.IntPtr.Zero, IDC_SIZENS);
#endif

    // Key reserved for the legacy ShowHand(bool) callers (scrollbar / rich-text links).
    private const int LegacyOwner = 0;

    private static readonly Dictionary<int, Kind> active = new Dictionary<int, Kind>();

    /// <summary>Registers (or refreshes) the pointer shape wanted by <paramref name="owner"/>.</summary>
    public static void Hover(Object owner, Kind kind)
    {
        if (owner == null) return;
        active[owner.GetInstanceID()] = kind;
        Apply();
    }

    /// <summary>Drops a widget's request when the pointer leaves or the widget is disabled.</summary>
    public static void Release(Object owner)
    {
        if (owner == null) return;
        if (active.Remove(owner.GetInstanceID())) Apply();
    }

    /// <summary>Legacy 0/1 API: true = hand pointer, false = stop requesting.</summary>
    public static void ShowHand(bool hand)
    {
        if (hand) active[LegacyOwner] = Kind.Hand;
        else if (!active.Remove(LegacyOwner)) { Apply(); return; }
        Apply();
    }

    private static void Apply()
    {
        Kind best = Kind.Arrow;
        foreach (KeyValuePair<int, Kind> kv in active)
            if (kv.Value > best) best = kv.Value;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        System.IntPtr h = best == Kind.Hand ? Hand : (best == Kind.SizeNS ? SizeNS : Arrow);
        SetCursor(h);
#endif
    }
}
