using System;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Covers the one-to-two frames where <see cref="PetWindowLayout.ShrinkAfterClose"/> hides the
/// pet window so Unity can adopt the smaller client size/swapchain.
///
/// Without any cover the desktop (with no character) is composited for a frame, which reads as
/// "the character disappears for a frame and then comes back" every time a panel closes. This
/// helper snapshots the composited desktop inside the target compact rectangle (the pet is still
/// visible at that moment, sitting at its final pixels) and shows that snapshot in a topmost,
/// click-through layered popup while the real window is hidden/resized. Once the real window is
/// shown again the popup is destroyed in the same frame, so the eye sees only a frozen
/// background patch - never an empty desktop where the pet should be.
///
/// Best effort: any failure (GDI/window creation, capture) simply returns without a mask and
/// the old hide/show path still works.
/// </summary>
public static class PetResizeMask
{
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    private const string ClassName = "StarryDeskPetResizeMask";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint ULW_ALPHA = 0x00000002;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint DIB_RGB_COLORS = 0;
    private const int SWP_NOACTIVATE = 0x0010;
    private const int SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc,
        ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, int flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(
        IntPtr hdcDst, int x, int y, int cx, int cy, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();

    private static bool classReady;
    private static WndProc classWndProc;   // keep the delegate alive for the registered class
    private static IntPtr maskHwnd = IntPtr.Zero;
    private static IntPtr maskMemDc = IntPtr.Zero;
    private static IntPtr maskBitmap = IntPtr.Zero;

    public static bool Visible { get { return maskHwnd != IntPtr.Zero && IsWindow(maskHwnd); } }

    public static bool Show(int x, int y, int w, int h)
    {
        Hide();
        if (w < 8 || h < 8) return false;
        try
        {
            if (!classReady)
            {
                var wc = new WNDCLASSEX();
                wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
                classWndProc = new WndProc(DefWindowProcW);
                wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(classWndProc);
                wc.hInstance = GetModuleHandleW(null);
                wc.lpszClassName = ClassName;
                ushort atom = RegisterClassExW(ref wc);
                classReady = atom != 0 || Marshal.GetLastWin32Error() == 1410; // 1410 = already registered
                if (!classReady) return false;
            }

            // 1. Capture the current composited desktop inside the target rectangle (top-down 32bpp).
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            IntPtr memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) { ReleaseDC(IntPtr.Zero, screenDc); return false; }
            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            IntPtr bits;
            IntPtr bmp = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero || bits == IntPtr.Zero)
            {
                DeleteDC(memDc); ReleaseDC(IntPtr.Zero, screenDc); return false;
            }
            IntPtr old = SelectObject(memDc, bmp);
            bool copied = BitBlt(memDc, 0, 0, w, h, screenDc, x, y, SRCCOPY);
            GdiFlush();
            ReleaseDC(IntPtr.Zero, screenDc);
            if (!copied)
            {
                SelectObject(memDc, old); DeleteObject(bmp); DeleteDC(memDc); return false;
            }

            // 2. Opaque layered bitmap: GDI leaves the alpha byte 0, set it to 255 (premultiplied
            //    with a=255 is just the same RGB values).
            int count = w * h;
            var px = new int[count];
            Marshal.Copy(bits, px, 0, count);
            for (int i = 0; i < count; i++) px[i] |= unchecked((int)0xFF000000);
            Marshal.Copy(px, 0, bits, count);

            // 3. Topmost click-through popup showing the snapshot at the exact desktop rectangle.
            IntPtr hwnd = CreateWindowExW(
                WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
                ClassName, "StarryResizeMask", WS_POPUP | WS_VISIBLE,
                x, y, w, h, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                SelectObject(memDc, old); DeleteObject(bmp); DeleteDC(memDc); return false;
            }
            var dst = new POINT { x = x, y = y };
            var size = new SIZE { cx = w, cy = h };
            var src = new POINT { x = 0, y = 0 };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            bool ok = UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            if (!ok)
            {
                DestroyWindow(hwnd);
                SelectObject(memDc, old); DeleteObject(bmp); DeleteDC(memDc);
                return false;
            }
            SetWindowPos(hwnd, new IntPtr(-1), x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            SelectObject(memDc, old);
            maskHwnd = hwnd;
            maskMemDc = memDc;
            maskBitmap = bmp;
            return true;
        }
        catch
        {
            Hide();
            return false;
        }
    }

    public static void Hide()
    {
        try { if (maskHwnd != IntPtr.Zero) DestroyWindow(maskHwnd); } catch { }
        maskHwnd = IntPtr.Zero;
        try { if (maskMemDc != IntPtr.Zero) DeleteDC(maskMemDc); } catch { }
        maskMemDc = IntPtr.Zero;
        try { if (maskBitmap != IntPtr.Zero) DeleteObject(maskBitmap); } catch { }
        maskBitmap = IntPtr.Zero;
    }
#else
    public static bool Visible { get { return false; } }
    public static bool Show(int x, int y, int w, int h) { return false; }
    public static void Hide() { }
#endif
}
