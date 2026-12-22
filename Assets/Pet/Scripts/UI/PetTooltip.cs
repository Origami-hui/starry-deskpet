using System;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Hover labels drawn by Windows itself (the common controls tooltip), not by uGUI.
///
/// Why: the previous implementation was a uGUI card whose plate width came from
/// <c>Text.preferredWidth</c> in the same frame the text was assigned. For an OS dynamic font that
/// value is still stale (=0) until the text has been laid out, so the 9-sliced frame collapsed to
/// its two border ends and the label spilled across them - the "[" "]" artefact users reported.
/// A native tooltip also gives the exact system look (Segoe UI, system colours, DPI scaling, dark
/// mode) for free, and it is a separate top-level window, so it is never clipped by our colour-key
/// surface.
///
/// The tip runs in "track" mode: we own the lifetime (show on pointer-enter, hide on exit) and
/// only supply a screen point; Windows handles wrapping, theming and placement near the cursor.
/// </summary>
public static class PetTooltip
{
    private const int WM_SETFONT = 0x0030;
    private const int WM_USER = 0x0400;
    private const int TTM_SETMAXTIPWIDTH = WM_USER + 24;
    private const int TTM_UPDATETIPTEXTW = WM_USER + 57;
    private const int TTM_TRACKACTIVATE = WM_USER + 17;
    private const int TTM_TRACKPOSITION = WM_USER + 18;
    private const int TTM_ADDTOOLW = WM_USER + 50;
    private const int TTM_POP = WM_USER + 28;

    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int TTS_ALWAYSTIP = 0x01;   // show even when the pet is not the foreground app
    private const int TTS_NOPREFIX = 0x02;    // do not eat '&' as a mnemonic
    private const int TTF_TRACK = 0x0020;     // we position it, Windows does not hit-test
    private const int TTF_ABSOLUTE = 0x0080;
    private const int DEFAULT_GUI_FONT = 17;

    [StructLayout(LayoutKind.Sequential)]
    private struct TOOLINFO
    {
        public uint cbSize;
        public uint uFlags;
        public IntPtr hwnd;
        public IntPtr uId;
        public int left, top, right, bottom;
        public IntPtr hinst;
        public IntPtr lpszText;
        public IntPtr lParam;
        public IntPtr lpReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x, y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName,
        int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref TOOLINFO lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    private static IntPtr tip;
    private static IntPtr owner;
    private static IntPtr textPtr;
    private static TOOLINFO info;
    private static bool active;
    private static string current;

    /// <summary>Shows <paramref name="text"/> next to the pointer. <paramref name="target"/> only
    /// anchors the "is this still valid" check — Windows decides the final position.</summary>
    public static void Show(string text, RectTransform target)
    {
        if (string.IsNullOrEmpty(text) || target == null) return;
        if (!Ensure()) return;

        if (!active || current != text)
        {
            SetText(text);
            active = true;
        }

        POINT cursor;
        if (!GetCursorPos(out cursor)) return;
        // Native tips sit just below-right of the hotspot; the cursor keeps its own arrow visible.
        SendMessage(tip, TTM_TRACKPOSITION, IntPtr.Zero, MakeLong(cursor.x + 14, cursor.y + 20));
        SendMessage(tip, TTM_TRACKACTIVATE, (IntPtr)1, ref info);
    }

    public static void Hide()
    {
        if (tip == IntPtr.Zero || !active) return;
        active = false;
        SendMessage(tip, TTM_TRACKACTIVATE, IntPtr.Zero, ref info);
        SendMessage(tip, TTM_POP, IntPtr.Zero, IntPtr.Zero);
    }

    private static void SetText(string text)
    {
        current = text;
        if (textPtr != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(textPtr);      // the control copied it back on the previous update
            textPtr = IntPtr.Zero;
        }
        textPtr = Marshal.StringToHGlobalUni(text);
        info.lpszText = textPtr;
        SendMessage(tip, TTM_UPDATETIPTEXTW, IntPtr.Zero, ref info);
    }

    /// <summary>Creates the tooltip window on first use, and again if the player HWND changed.</summary>
    private static bool Ensure()
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (tip != IntPtr.Zero && hwnd == owner) return true;

        if (tip != IntPtr.Zero)
        {
            DestroyWindow(tip);
            tip = IntPtr.Zero;
        }
        owner = hwnd;

        // Parented to the player window so Windows tears it down with the app and keeps it above
        // the (topmost, layered) pet surface.
        tip = CreateWindowExW(WS_EX_TOPMOST, "tooltips_class32", null,
            WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX, 0, 0, 0, 0,
            hwnd, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (tip == IntPtr.Zero) return false;

        SendMessage(tip, WM_SETFONT, GetStockObject(DEFAULT_GUI_FONT), (IntPtr)1);
        SendMessage(tip, TTM_SETMAXTIPWIDTH, IntPtr.Zero, (IntPtr)320);

        info = new TOOLINFO
        {
            cbSize = (uint)Marshal.SizeOf(typeof(TOOLINFO)),
            uFlags = TTF_TRACK | TTF_ABSOLUTE,
            hwnd = hwnd,
            uId = (IntPtr)1
        };
        SendMessage(tip, TTM_ADDTOOLW, IntPtr.Zero, ref info);
        return true;
    }

    private static IntPtr MakeLong(int x, int y)
    {
        return (IntPtr)((y << 16) | (x & 0xFFFF));
    }
}
