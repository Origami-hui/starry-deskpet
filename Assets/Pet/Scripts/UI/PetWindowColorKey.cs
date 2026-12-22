using System;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Own window-transparency path, used instead of the plugin's Windows mode.
///
/// Why this exists: on this machine the plugin's build ends up composited by DWM as an
/// *additive* layer - every frame is ADDED on top of the desktop instead of covering it.
/// Measured against solid backdrops, a character pixel of (152,127,116) over black became
/// (152+40) over grey 40, clipped to white over grey 128, and several consecutive frames stayed
/// visible as a motion trail. Over a bright wallpaper the character therefore vanishes
/// completely - the "turns white / invisible on a white background" report.
///
/// The additive result means the surface DWM receives carries a zero alpha channel, so its
/// "over" degenerates into "plus". Instead of fighting Unity's swapchain alpha, this uses the
/// Win32 layered-window colour key: the camera is cleared to a magic colour and LWA_COLORKEY
/// makes exactly those pixels disappear. Colour-key never blends, so the character is drawn
/// fully opaque whatever is behind it.
///
/// Trade-off (deliberate): no anti-aliasing at the silhouette - MSAA stays off, because AA would
/// blend edge pixels towards the key colour. "Always readable" beats "soft edges that disappear".
/// </summary>
public static class PetWindowColorKey
{
    // Linear-space value; the framebuffer gets the sRGB-encoded byte (see KeyByte).
    // Public so the window's second "key clear" camera can paint exactly the same colour: any
    // pixel DWM composites that is not the key shows up as black, and that camera exists to make
    // every un-rendered pixel of the window key-coloured.
    public static readonly Color ClearColor = new Color(3f / 255f, 0f, 3f / 255f, 1f);

    public static Color32 KeyColor { get; private set; }
    public static bool Applied { get; private set; }
    public static string LastError { get; private set; }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_COLORKEY = 0x00000001;

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Byte the cleared pixel actually ends up as. Measured: the player writes the authored clear
    /// colour straight into the swapchain without the Linear->sRGB encode, so a 3/255 clear comes
    /// back as exactly 3. LWA_COLORKEY compares exact RGB values, so the key is that same byte.
    /// </summary>
    private static byte Encoded(byte authored)
    {
        return authored;
    }

    private const int WS_VISIBLE = 0x10000000;

    /// <summary>
    /// Locate the actual player window. GetActiveWindow() returns the foreground thread window,
    /// which is NULL whenever the pet is not focused - exactly the normal desktop-pet state. Use
    /// the class name first so the colour key is applied to the Unity surface, not a stray window.
    /// </summary>
    private static IntPtr ResolveWindow()
    {
        IntPtr hwnd = FindWindowW("UnityWndClass", null);
        if (hwnd != IntPtr.Zero) return hwnd;
        return GetActiveWindow();
    }

    private static IntPtr lastHwnd = IntPtr.Zero;
    private static float nextResolveAt;

    /// <summary>
    /// Keep the camera on the key colour and repair the layered style when it is lost.
    ///
    /// The window is almost never foreground (so GetActiveWindow() is NULL) and Unity can
    /// recreate the native HWND after DWM/transparency changes; that is why the handle is
    /// re-resolved periodically and the key re-applied on a NEW handle.
    ///
    /// Nothing needs re-asserting in the steady state: LWA_COLORKEY is a persistent window
    /// attribute, not a per-frame state. Calling SetLayeredWindowAttributes every frame on a
    /// monitor-sized layered surface forced DWM to re-evaluate the whole surface 165 times a
    /// second, which is a large part of why the full-desktop build measured 117 fps against a
    /// 165 fps cap.
    /// </summary>
    public static void Tick(Camera cam)
    {
        EnforceCamera(cam);

        // Both the handle and the layered-style check are low-frequency concerns: LWA_COLORKEY
        // is a persistent attribute and the native HWND is only recreated on transparency changes.
        // Running the P/Invoke pair once per 0.5 s instead of every frame removes ~165 Win32 calls
        // per second from the hot path; a lost style is restored within the same 0.5 s window.
        if (lastHwnd != IntPtr.Zero && Time.unscaledTime < nextResolveAt) return;
        nextResolveAt = Time.unscaledTime + 0.5f;

        IntPtr hwnd = ResolveWindow();
        if (hwnd == IntPtr.Zero) return;

        if (hwnd != lastHwnd || (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) == 0)
        {
            lastHwnd = hwnd;
            ApplyStyle(hwnd);
        }
    }

    /// <summary>Apply the layered colour-key window style. Safe to call more than once.</summary>
    public static void Apply(Camera cam)
    {
        EnforceCamera(cam);
        ApplyStyle();
    }

    private static void EnforceCamera(Camera cam)
    {
        if (cam == null) return;
        if (cam.clearFlags != CameraClearFlags.SolidColor) cam.clearFlags = CameraClearFlags.SolidColor;
        if (cam.allowHDR) cam.allowHDR = false;   // HDR would encode the clear colour differently
        if (cam.backgroundColor != ClearColor) cam.backgroundColor = ClearColor;
    }

    private static void ApplyStyle() { ApplyStyle(ResolveWindow()); }

    private static void ApplyStyle(IntPtr hwnd)
    {
        byte key = Encoded((byte)Mathf.RoundToInt(ClearColor.r * 255f));
        KeyColor = new Color32(key, 0, key, 255);
        uint colorRef = (uint)(key | (0 << 8) | (key << 16));

        if (hwnd == IntPtr.Zero)
        {
            Applied = false;
            LastError = "no active window";
            return;
        }

        // Border style is owned by the plugin / Unity; do not touch GWL_STYLE here. Changing it
        // at runtime recreates Unity's swapchain and the surface stops presenting content.

        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_LAYERED) == 0)
        {
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);
            ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        }

        Applied = SetLayeredWindowAttributes(hwnd, colorRef, 255, LWA_COLORKEY);
        LastError = Applied ? null : "SetLayeredWindowAttributes failed";
        lastHwnd = hwnd;
        nextResolveAt = Time.unscaledTime + 0.5f;
        Debug.Log("[ColorKey] hwnd=" + hwnd + " layered=" + ((ex & WS_EX_LAYERED) != 0) +
                  " key=RGB(" + key + ",0," + key + ") space=" + QualitySettings.activeColorSpace +
                  " ok=" + Applied + (Applied ? "" : " err=" + LastError));
    }
}

/// <summary>
/// Per-frame guard: the plugin restores the camera background whenever it thinks transparency
/// changed, and Windows drops WS_EX_LAYERED when Unity recreates the window. Both silently turn
/// the window back into an opaque black rectangle, so they are reverted every frame.
/// </summary>
public class PetWindowColorKeyGuard : MonoBehaviour
{
    public Camera target;

    private void LateUpdate()
    {
        if (!PetWindowBootstrap.OwnsTransparency) return;
        PetWindowColorKey.Tick(target);
    }
}
