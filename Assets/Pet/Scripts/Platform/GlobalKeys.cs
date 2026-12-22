using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Global keyboard state — read straight from the OS, so it keeps working while the pet
/// window does not own the focus.
///
/// Why not Unity's Input: the player only receives key messages when its window is active,
/// and this window is a click-through desktop pet that the user is almost never focused on,
/// so a hold-to-talk hotkey polled through Input silently never fires in normal use.
///
/// Why GetAsyncKeyState and not a WH_KEYBOARD_LL hook: the hook has to live on a thread with
/// its own message pump, must be re-installed after any failure, and — worst — its callback
/// points into managed code, so a domain reload (editor) or a crashed pump leaves the OS
/// holding a dangling pointer for every keystroke on the machine. GetAsyncKeyState needs no
/// installation, cannot corrupt anything, and its low bit ("pressed since the previous call")
/// still catches a key that went down *and* up between two frames, which is the only thing
/// a plain state poll would miss.
///
/// Cost: one P/Invoke per key we ask about. Single-key queries run every frame; the
/// "did any other key get pressed" sweep (~250 keys, roughly 30us) only runs while the
/// talk key is actually held, so idle cost stays at one call per frame.
/// </summary>
public static class GlobalKeys
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    /// <summary>First scanned virtual-key code: 1..6 are the mouse buttons, never "a key".</summary>
    private const int VkFirst = 0x08;
    private const int VkLast = 0xFE;

    private const int DownMask = 0x8000;
    private const int PressedMask = 0x0001;

    private static readonly Dictionary<KeyCode, int> ToVkMap = new Dictionary<KeyCode, int>(180);
    private static readonly Dictionary<int, KeyCode> FromVkMap = new Dictionary<int, KeyCode>(180);

    static GlobalKeys()
    {
        BuildMaps();
    }

    // ---------------------------------------------------------------- query

    /// <summary>
    /// Reads both bits of one key in a single OS call. <paramref name="pressed"/> is
    /// "went down since the previous read of this key" and is consumed by the read, so call
    /// this once per key per frame.
    /// </summary>
    public static bool Read(int vk, out bool down, out bool pressed)
    {
        down = false;
        pressed = false;
        if (vk <= 0 || vk > 0xFF) return false;
        int state = (ushort)GetAsyncKeyState(vk);
        down = (state & DownMask) != 0;
        pressed = (state & PressedMask) != 0;
        return true;
    }

    /// <summary>
    /// True when any key other than <paramref name="exceptVk"/> is held down or went down since
    /// the last sweep. Holding is what a modifier combination looks like, the pressed bit is
    /// what catches a tap that finished inside one frame.
    /// </summary>
    public static bool AnyOtherInput(int exceptVk)
    {
        for (int vk = VkFirst; vk <= VkLast; vk++)
        {
            if (vk == exceptVk || IsAlias(vk, exceptVk)) continue;
            int state = (ushort)GetAsyncKeyState(vk);
            if ((state & PressMask(vk)) != 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Which bits of a GetAsyncKeyState result mean "this key was involved".
    ///
    /// Toggle keys are the trap here: for CapsLock / NumLock / ScrollLock the low bit is the
    /// lock *state*, not "pressed since last call" (MSDN documents this). Treating it as a
    /// keypress makes a machine with CapsLock on report "another key is down" on every single
    /// frame — the hotkey would then never arm at all. Only their down bit is meaningful.
    /// </summary>
    private static int PressMask(int vk)
    {
        switch (vk)
        {
            case 0x14:   // VK_CAPITAL
            case 0x90:   // VK_NUMLOCK
            case 0x91:   // VK_SCROLL
                return DownMask;
            default:
                return DownMask | PressedMask;
        }
    }

    /// <summary>
    /// Generic modifier codes are aliases of their side-specific ones: with the left Shift
    /// physically down, a query for VK_SHIFT (0x10) reports "down" as well. Scanning the whole
    /// keyboard while the hotkey is held would therefore see the hotkey itself as "another
    /// key" on every single frame and cancel instantly. Left/right of the *same* modifier is
    /// not an alias — RightShift next to a LeftShift hotkey is a genuine second key.
    /// </summary>
    private static bool IsAlias(int vk, int exceptVk)
    {
        switch (vk)
        {
            case 0x10: return exceptVk == 0xA0 || exceptVk == 0xA1;   // VK_SHIFT
            case 0x11: return exceptVk == 0xA2 || exceptVk == 0xA3;   // VK_CONTROL
            case 0x12: return exceptVk == 0xA4 || exceptVk == 0xA5;   // VK_MENU (Alt)
            case 0xE5:                                                // VK_PROCESSKEY, never physical
            case 0xE7:                                                // VK_PACKET
            case 0xFF: return true;                                   // no such key
            default: return false;
        }
    }

    /// <summary>
    /// First key that went down since the last call, as a Unity KeyCode, or KeyCode.None.
    /// Used by the settings card's 改键 capture, which has the same focus problem as the
    /// hotkey itself.
    /// </summary>
    public static KeyCode PressedKeyCode()
    {
        for (int vk = VkFirst; vk <= VkLast; vk++)
        {
            // Lock keys report their toggle state in the pressed bit; never let a lit CapsLock
            // "capture" itself as the new hotkey.
            if (vk == 0x14 || vk == 0x90 || vk == 0x91) continue;
            if (((ushort)GetAsyncKeyState(vk) & PressedMask) == 0) continue;
            KeyCode k;
            if (FromVkMap.TryGetValue(vk, out k)) return k;
        }
        return KeyCode.None;
    }

    // ---------------------------------------------------------------- key mapping

    /// <summary>Unity KeyCode to Windows virtual-key code; 0 when the key has no mapping.</summary>
    public static int ToVirtualKey(KeyCode key)
    {
        int vk;
        return ToVkMap.TryGetValue(key, out vk) ? vk : 0;
    }

    private static void Add(KeyCode key, int vk)
    {
        if (ToVkMap.ContainsKey(key)) return;
        ToVkMap[key] = vk;
        if (!FromVkMap.ContainsKey(vk)) FromVkMap[vk] = key;
    }

    private static void BuildMaps()
    {
        // Letters / digits / keypad / function keys are contiguous in KeyCode, and their
        // virtual-key codes are too, so the arithmetic beats a 100-line table.
        for (int i = (int)KeyCode.A; i <= (int)KeyCode.Z; i++) Add((KeyCode)i, i - 32);        // 'A'..'Z'
        for (int i = (int)KeyCode.Alpha0; i <= (int)KeyCode.Alpha9; i++) Add((KeyCode)i, i);   // 0x30..0x39
        for (int i = (int)KeyCode.Keypad0; i <= (int)KeyCode.Keypad9; i++) Add((KeyCode)i, i - 160);
        for (int i = (int)KeyCode.F1; i <= (int)KeyCode.F15; i++) Add((KeyCode)i, i - 170);    // 0x70..

        Add(KeyCode.Backspace, 0x08);
        Add(KeyCode.Tab, 0x09);
        Add(KeyCode.Clear, 0x0C);
        Add(KeyCode.Return, 0x0D);
        Add(KeyCode.KeypadEnter, 0x0D);
        Add(KeyCode.Pause, 0x13);
        Add(KeyCode.Escape, 0x1B);
        Add(KeyCode.Space, 0x20);

        Add(KeyCode.PageUp, 0x21);
        Add(KeyCode.PageDown, 0x22);
        Add(KeyCode.End, 0x23);
        Add(KeyCode.Home, 0x24);
        Add(KeyCode.LeftArrow, 0x25);
        Add(KeyCode.UpArrow, 0x26);
        Add(KeyCode.RightArrow, 0x27);
        Add(KeyCode.DownArrow, 0x28);
        Add(KeyCode.Insert, 0x2D);
        Add(KeyCode.Delete, 0x2E);
        Add(KeyCode.Help, 0x2F);
        Add(KeyCode.Print, 0x2C);

        Add(KeyCode.CapsLock, 0x14);
        Add(KeyCode.Numlock, 0x90);
        Add(KeyCode.ScrollLock, 0x91);
        Add(KeyCode.Menu, 0x5D);

        // Punctuation, so a hotkey can be a symbol key too.
        Add(KeyCode.Comma, 0xBC);
        Add(KeyCode.Period, 0xBE);
        Add(KeyCode.Slash, 0xBF);
        Add(KeyCode.Semicolon, 0xBA);
        Add(KeyCode.Quote, 0xDE);
        Add(KeyCode.LeftBracket, 0xDB);
        Add(KeyCode.RightBracket, 0xDD);
        Add(KeyCode.Backslash, 0xDC);
        Add(KeyCode.BackQuote, 0xC0);
        Add(KeyCode.Minus, 0xBD);
        Add(KeyCode.Equals, 0xBB);

        // Modifiers. The side-specific codes are what a low-level read reports, so the
        // settings card's "LeftShift" is matched literally rather than through VK_SHIFT.
        Add(KeyCode.LeftShift, 0xA0);
        Add(KeyCode.RightShift, 0xA1);
        Add(KeyCode.LeftControl, 0xA2);
        Add(KeyCode.RightControl, 0xA3);
        Add(KeyCode.LeftAlt, 0xA4);
        Add(KeyCode.RightAlt, 0xA5);
        Add(KeyCode.LeftCommand, 0x5B);
        Add(KeyCode.RightCommand, 0x5C);
        Add(KeyCode.LeftApple, 0x5B);
        Add(KeyCode.RightApple, 0x5C);
        Add(KeyCode.LeftWindows, 0x5B);
        Add(KeyCode.RightWindows, 0x5C);

        Add(KeyCode.KeypadPeriod, 0x6E);
        Add(KeyCode.KeypadDivide, 0x6F);
        Add(KeyCode.KeypadMultiply, 0x6A);
        Add(KeyCode.KeypadMinus, 0x6D);
        Add(KeyCode.KeypadPlus, 0x6B);
    }
}
