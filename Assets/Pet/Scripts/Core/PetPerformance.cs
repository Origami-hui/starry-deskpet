using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

/// <summary>
/// Power tuning for a pet window that covers the whole virtual desktop.
///
/// The host window is deliberately desktop-sized (that is what makes panels and the
/// "invisible window" feel possible), but that also means every frame shades ~7 Mpx.
/// With vSync off and no frame cap the player happily runs at several hundred frames per
/// second, which pins a core and a half and spins the fans for a character that only
/// breathes. A desk pet needs full refresh while the pointer is on it, a lower cap while it
/// idles, and a lower cap still in power-saving mode, so this component caps the frame rate
/// adaptively and drops the render features that cost bandwidth without changing how the
/// character looks.
/// </summary>
public class PetPerformance : MonoBehaviour
{
    public static PetPerformance Instance { get; private set; }

    [Tooltip("Frame rate while the pointer is interacting with the pet or a panel is animating.\n" +
             "0 = follow the monitor refresh rate (set in Awake).")]
    [Range(0, 240)] public int activeFps = 0;

    [Tooltip("Frame rate while the pet just idles on the desktop. 0 = follow the monitor refresh\n" +
             "rate, the same as activeFps: with the compact host the pet no longer throttles itself\n" +
             "just because focus moved to another window.")]
    [Range(0, 240)] public int idleFps = 0;

    [Tooltip("Idle frame rate when the power-saving toggle is on. 0 = one third of the monitor\n" +
             "refresh rate (144 -> 48). Interaction still runs at the full active rate.")]
    [Range(0, 240)] public int powerSaveFps = 0;

    [Tooltip("How long after the last input the player keeps running at the active rate.")]
    public float idleDelay = 1.5f;

    [Tooltip("MSAA level. The character is small on screen, so 2x is visually enough and " +
             "4x cheaper than the 8x the quality asset asks for.")]
    public int antiAliasing = 2;

    // The three fields below are runtime mirrors of PetConfig / command line defaults, not
    // inspector assets. They are deliberately [NonSerialized]: Unity's asset-bundle export
    // compares the serialized field layout of this class between the editor and player
    // assemblies (BuildAssetBundles), and any field added to the public-serialized layout
    // makes an editor still holding the previous domain fail with
    // "has an extra field ... in the player and thus can't be serialized".
    [Tooltip("Hide the pet while a fullscreen app (game, fullscreen video) is in the foreground.")]
    [NonSerialized] public bool hideOnFullscreen = true;

    [Tooltip("Frame rate while a fullscreen app is foreground and the pet is hidden.")]
    [Range(1, 30)] [NonSerialized] public int gameHiddenFps = 2;

    [Tooltip("Frame rate while a fullscreen app is foreground and the pet stays visible.")]
    [Range(1, 30)] [NonSerialized] public int gameVisibleFps = 8;

    /// <summary>Frame rate currently requested from the player.</summary>
    public int TargetFps => appliedFps;

    /// <summary>True while a fullscreen (not merely maximized) app owns the foreground.</summary>
    public bool GameModeActive => gameActive;

    /// <summary>Frames per second measured over the last second (diagnostics).</summary>
    public float AverageFps { get; private set; }

    private int appliedFps = -1;
    private int normalIdleFps;
    private int savingIdleFps;
    private bool fpsForced;
    private float lastActivityAt;
    private Vector3 lastPointer;
    private float fpsWindowStart;
    private bool gameActive;            // a fullscreen app owns the foreground
    private bool hiddenByGame;          // we hid the window for it and must show it again
    private bool keepVisibleThisGame;   // user pressed "show" in the tray during game mode
    private float nextGameCheck;
    private ChatController chatRef;     // cached lazily, only to notice "reply is streaming"
    private PetVoicePlayer voiceRef;    // cached lazily, only to notice "pet is speaking"
    private float nextAuxLookup;
    private static readonly bool diagMode = PetLaunchArgs.Has("-shotdiag") || PetLaunchArgs.Has("-shotdiag-panel");
    private static readonly bool memDiag = PetLaunchArgs.Has("-memdiag");
    private float nextMemDiagAt = 10f;
    private bool diagShot;
    private bool diagPanel;
    private int fpsFrames;
    private bool memLogged;

    public static PetPerformance Ensure(GameObject host)
    {
        if (host == null) return null;
        var perf = host.GetComponent<PetPerformance>();
        if (perf == null) perf = host.AddComponent<PetPerformance>();
        return perf;
    }

    private void Awake()
    {
        Instance = this;
        lastActivityAt = Time.unscaledTime;
        lastPointer = Input.mousePosition;
        fpsWindowStart = Time.unscaledTime;
        ApplyRenderSettings();

        // Match the display refresh rate. A desk pet is a continuously animated character, so a
        // non-integer division of the refresh (e.g. 60 on a 144 Hz panel) shows up as stutter:
        // frames alternate between 2 and 3 refresh periods instead of landing evenly.
        int refresh = Screen.currentResolution.refreshRate;
        if (refresh < 30 || refresh > 240) refresh = 60;

        // The host window is now a compact rectangle hugging the character, so a frame no longer
        // composites the whole desktop. Automatic idle throttling ("focus moved elsewhere -> 30
        // fps") was removed: it made the pet visibly choppy while the user worked in another
        // window. Idle now follows the monitor refresh (same as active); the explicit power-saving
        // toggle remains the only way to lower the idle rate (24 fps).
        normalIdleFps = refresh;
        savingIdleFps = 24;

        if (activeFps <= 0) activeFps = refresh;
        if (idleFps <= 0) idleFps = normalIdleFps;
        if (powerSaveFps <= 0) powerSaveFps = savingIdleFps;
        normalIdleFps = idleFps;
        savingIdleFps = powerSaveFps;

        // -fps=N forces a specific cap for diagnostics / user override.
        int forced;
        if (PetLaunchArgs.TryPrefixedValue("-fps=", out forced) && forced >= 15 && forced <= 240)
        {
            activeFps = idleFps = powerSaveFps = forced;
            normalIdleFps = savingIdleFps = forced;
            fpsForced = true;
        }
        if (PetLaunchArgs.Has("-nogamehide")) hideOnFullscreen = false;

        Debug.Log("[Perf] display refresh=" + refresh + " active=" + activeFps +
                  " idle=" + idleFps + " powerSave=" + powerSaveFps);
        Apply(activeFps);

        // M5: reclaim memory only while hidden (tray / fullscreen game mode).
        if (GetComponent<PetMemoryTrim>() == null) gameObject.AddComponent<PetMemoryTrim>();
    }

    /// <summary>
    /// Nothing here changes the silhouette or the shading model: HDR is unused (no post
    /// processing), anisotropic filtering is wasted on a camera that faces the character
    /// head-on, and mip streaming only adds IO for a handful of textures that fit in VRAM.
    /// </summary>
    private void ApplyRenderSettings()
    {
        QualitySettings.vSyncCount = 0;              // the frame cap below is the pacer
        // Keep at most one frame queued: the present path is the expensive part of this app, and
        // letting two full-desktop frames pile up in the queue only adds latency and back-pressure
        // while a video or game is presenting at the same time.
        QualitySettings.maxQueuedFrames = 1;
        // MSAA stays on only for the plugin's alpha path (it just smooths the silhouette).
        // Colour-key has no alpha to blend, so AA would blend edge pixels towards the key colour
        // and leave a fringe around the character.
        bool colorKey = PetWindowBootstrap.OwnsTransparency;
        QualitySettings.antiAliasing = colorKey ? 0 : Mathf.Clamp(antiAliasing, 0, 8);
        QualitySettings.realtimeReflectionProbes = false;
        QualitySettings.softParticles = false;
        QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
        QualitySettings.streamingMipmapsActive = false;

        // HDR is OFF. A transparent player window is composited by DWM from the swapchain
        // surface; with an HDR camera the image goes through an extra RGBA16F target and the
        // final blit to the backbuffer drops the alpha channel. The window then reaches DWM
        // with alpha == 0 everywhere, and DWM's "over" degenerates into "plus": the pet is
        // added on top of the desktop instead of covering it. On a dark wallpaper that looks
        // fine, on a bright/white one every pixel saturates and the character disappears.
        // -hdr keeps the old behaviour so the two can be compared side by side.
        bool useHdr = PetLaunchArgs.Has("-hdr");
        foreach (var cam in Camera.allCameras)
            cam.allowHDR = useHdr;

        Debug.Log("[Perf] render: aa=" + QualitySettings.antiAliasing +
                  " hdr=" + (useHdr ? "on" : "off") + " aniso=off mipStreaming=off vsync=0 queued=1");
    }

    private void Update()
    {
        DetectActivity();

        // One-shot memory snapshot after the model/animations have loaded. This is the only
        // reliable way to tell an engine-side allocation from a Node sidecar in Task Manager.
        if (!memLogged && Time.unscaledTime > 8f)
        {
            memLogged = true;
            long mb = 1048576L;
            Debug.Log("[Perf] memory snapshot: allocated=" +
                      (UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / mb) + "MB reserved=" +
                      (UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() / mb) + "MB unused=" +
                      (UnityEngine.Profiling.Profiler.GetTotalUnusedReservedMemoryLong() / mb) +
                      "MB mono=" + (GC.GetTotalMemory(false) / mb) + "MB");
        }

        // M6: -memdiag prints a breakdown every 60s (textures / meshes / audio / bundles / WS).
        if (memDiag && Time.unscaledTime >= nextMemDiagAt)
        {
            nextMemDiagAt = Time.unscaledTime + 60f;
            LogMemDiag();
        }

        // Command-line diagnostics are parsed once; the normal player never pays for it.
        if (diagMode)
        {
            bool panelMode = PetLaunchArgs.Has("-shotdiag-panel");
            if (!diagShot && panelMode && !diagPanel && Time.unscaledTime > 5f)
            {
                diagPanel = true;
                var sp = FindObjectOfType<PetSettingsPanel>();
                if (sp != null) sp.Show(true);
                Debug.Log("[Diag] settings panel opened");
            }
            if (!diagShot && Time.unscaledTime > 6f)
            {
                diagShot = true;
                Time.timeScale = 0f;   // freeze so the screen grab sees the very same frame
                var tex = ScreenCapture.CaptureScreenshotAsTexture();
                int opaque = 0, partial = 0, clear = 0;
                for (int y = 0; y < tex.height; y += 8)
                for (int x = 0; x < tex.width; x += 8)
                {
                    float a = tex.GetPixel(x, y).a;
                    if (a < 0.02f) clear++; else if (a > 0.98f) opaque++; else partial++;
                }
                var pet = tex.GetPixel(Mathf.Clamp(tex.width / 2, 0, tex.width - 1),
                                       Mathf.Clamp(tex.height / 2, 0, tex.height - 1));
                Debug.Log("[Diag] backbuffer " + tex.width + "x" + tex.height + " alpha opaque=" + opaque +
                          " partial=" + partial + " clear=" + clear + " petPx=" + pet);
                var p = System.IO.Path.Combine(Application.persistentDataPath, "diag_render.png");
                System.IO.File.WriteAllBytes(p, tex.EncodeToPNG());
                Debug.Log("[Diag] render-grab written to " + p);
            }
        }

        UpdateGameMode();

        bool interacting = Time.unscaledTime - lastActivityAt < idleDelay;
        int want;
        if (hiddenByGame)
        {
            // Window is SW_HIDDEN: nothing reaches DWM at all; a trickle of frames keeps state
            // (voice, chat callbacks, screen probes) alive.
            want = gameHiddenFps;
        }
        else if (gameActive)
        {
            // Fullscreen app foreground but the user asked to keep the pet visible.
            want = gameVisibleFps;
        }
        else
        {
            // No automatic idle/focus throttling: idleFps equals the refresh rate unless the user
            // explicitly turned power-saving on, in which case interacting restores full rate.
            want = interacting ? activeFps : idleFps;
        }
        if (want != appliedFps) Apply(want);

        // Rolling one-second FPS measurement for the self test.
        fpsFrames++;
        float now = Time.unscaledTime;
        if (now - fpsWindowStart >= 1f)
        {
            AverageFps = fpsFrames / (now - fpsWindowStart);
            fpsFrames = 0;
            fpsWindowStart = now;
        }
    }

    /// <summary>M6: detailed memory breakdown for verifying the optimization pass.</summary>
    private static void LogMemDiag()
    {
        long mb = 1048576L;
        long ws = 0;
        try { ws = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / mb; } catch { }
        Debug.Log("[MemDiag] allocated=" + UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / mb +
                  "MB reserved=" + UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() / mb +
                  "MB unused=" + UnityEngine.Profiling.Profiler.GetTotalUnusedReservedMemoryLong() / mb +
                  "MB mono=" + GC.GetTotalMemory(false) / mb + "MB ws=" + ws + "MB");

        var textures = new List<Texture>();
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture>())
            if (t != null) textures.Add(t);
        long texBytes = 0;
        var topTex = new List<KeyValuePair<long, string>>();
        foreach (var t in textures)
        {
            long b = (long)t.width * t.height * 4L;
            texBytes += b;
            topTex.Add(new KeyValuePair<long, string>(b, t.name + " " + t.width + "x" + t.height));
        }
        topTex.Sort((a, b) => b.Key.CompareTo(a.Key));
        Debug.Log("[MemDiag] textures=" + textures.Count + " ≈" + texBytes / mb + "MB top: " +
                  string.Join(", ", topTex.Take(8).Select(kv => kv.Value + "(" + kv.Key / mb + "MB)")));

        var meshes = Resources.FindObjectsOfTypeAll<Mesh>();
        int meshVerts = 0;
        foreach (var m in meshes) if (m != null) meshVerts += m.vertexCount;
        var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
        var anims = Resources.FindObjectsOfTypeAll<AnimationClip>();
        int bundles = 0;
        try { foreach (var b in AssetBundle.GetAllLoadedAssetBundles()) bundles++; } catch { }
        Debug.Log("[MemDiag] meshes=" + meshes.Length + " verts=" + meshVerts +
                  " audioClips=" + clips.Length + " animClips=" + anims.Length +
                  " loadedBundles=" + bundles +
                  " gameObjects=" + Resources.FindObjectsOfTypeAll<GameObject>().Length);
    }

    /// <summary>
    /// "Interaction" is pointer activity ON the pet (or its open panel) - not any mouse motion on
    /// the desktop. The old check promoted the pet to the full active cap whenever the pointer
    /// moved anywhere, so simply moving the mouse while watching a video or playing a windowed
    /// game put the full-desktop window back to 144 composites per second.
    /// </summary>
    private void DetectActivity()
    {
        Vector3 pointer = Input.mousePosition;
        bool moved = (pointer - lastPointer).sqrMagnitude > 2f;   // > ~1.4 px, ignore jitter
        lastPointer = pointer;

        bool hot = IsPointerOnPet(pointer);
        bool clicked = hot && (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2) ||
                               Input.GetMouseButtonDown(0) || Input.GetMouseButtonUp(0));
        bool scrolled = hot && Mathf.Abs(Input.mouseScrollDelta.y) > 0f;
        bool carried = PetBodyDragHandle.IsDragActive;

        if ((moved && hot) || clicked || scrolled || carried || AuxiliaryBusy())
            lastActivityAt = Time.unscaledTime;
    }

    /// <summary>Pointer over the pet rectangle (with a small margin for reach/pat effects) or an open panel.</summary>
    private static bool IsPointerOnPet(Vector3 mouse)
    {
        var layout = PetWindowLayout.Instance;
        if (layout == null) return true;              // before layout: keep the old always-active behaviour
        if (layout.IsExpanded) return true;           // chat / settings / history card open
        Vector2 host = layout.HostPosition;
        Vector2 hs = layout.HostSize;
        float sw = Screen.width, sh = Screen.height;
        if (hs.x < 1f || hs.y < 1f || sw < 1f || sh < 1f) return true;

        // Input.mousePosition: client pixels, origin bottom-left. petOrigin: virtual desktop
        // pixels, origin top-left of the host window. Convert, then test against the pet rect.
        float dx = host.x + mouse.x * (hs.x / sw);
        float dy = host.y + hs.y - mouse.y * (hs.y / sh);
        Vector2 o = layout.PetOrigin;
        Vector2 s = layout.PetSize;
        const float pad = 40f;
        return dx >= o.x - pad && dx <= o.x + s.x + pad &&
               dy >= o.y - pad && dy <= o.y + s.y + pad;
    }

    /// <summary>Chat reply streaming or TTS speaking: the character is doing something worth full rate.</summary>
    private bool AuxiliaryBusy()
    {
        if (chatRef == null || voiceRef == null)
        {
            if (Time.unscaledTime < nextAuxLookup) return false;
            nextAuxLookup = Time.unscaledTime + 1f;
            if (chatRef == null) chatRef = FindObjectOfType<ChatController>();
            if (voiceRef == null) voiceRef = FindObjectOfType<PetVoicePlayer>();
        }
        return (chatRef != null && chatRef.IsStreaming) ||
               (voiceRef != null && voiceRef.IsSpeakingAudio);
    }

    private void Apply(int fps)
    {
        appliedFps = Mathf.Max(1, fps);
        Application.targetFrameRate = appliedFps;
    }

    private void OnApplicationFocus(bool focused)
    {
        // A desk pet lives in the background by definition. Never lower the frame rate when focus
        // moves to another window; only refresh the activity timer (relevant if power-saving on).
        lastActivityAt = Time.unscaledTime;
    }

    private void OnApplicationQuit()
    {
        Debug.Log("[Perf] exit: target=" + appliedFps + " measured=" + AverageFps.ToString("0.0") + " fps");
    }

    /// <summary>Called by the settings panel when the user toggles power saving.</summary>
    public void SetPowerSave(bool on)
    {
        if (fpsForced) return;   // a -fps=N diagnostic override wins over the UI toggle
        // 省电 trims the idle rate to 24 fps; off restores the full refresh rate.
        idleFps = on ? savingIdleFps : normalIdleFps;
        appliedFps = -1;   // force a re-apply on the next frame
    }

    /// <summary>Called by the settings panel when "hide in fullscreen apps" is toggled.</summary>
    public void SetHideOnFullscreen(bool on)
    {
        hideOnFullscreen = on;
        if (!on && hiddenByGame)
        {
            hiddenByGame = false;
            RestoreWindow();
        }
        appliedFps = -1;
    }

    /// <summary>Tray "show" pressed while a fullscreen app is in the foreground: honour it.</summary>
    public void NotifyShownByUser()
    {
        if (!gameActive) return;
        keepVisibleThisGame = true;
        hiddenByGame = false;
        appliedFps = -1;
    }

    /// <summary>
    /// A second launch of the app asked the running pet to show itself: undo every kind of
    /// hiding (tray toggle, edge-hide, fullscreen game mode), re-assert topmost and re-arm the
    /// DWM alpha, without stealing focus from whatever the user is doing.
    /// </summary>
    public void ShowPetFromExternalRequest()
    {
        NotifyShownByUser();
        RestoreWindow();
    }

    // ---- fullscreen / game mode --------------------------------------------

    /// <summary>
    /// Why this exists: the pet host is a desktop-sized, topmost, DWM-alpha window refreshed at
    /// the monitor refresh rate (idle: half). Measured on this machine it costs ~45% of the GPU
    /// and makes DWM composite the whole desktop on top of everything, so a borderless-fullscreen
    /// game cannot use the flip/overlay path and both fight over the GPU - the user sees the
    /// game drop frames and recovers the instant the pet is closed.
    ///
    /// So when a fullscreen app owns the foreground (a game, a fullscreen video), the pet gets
    /// out of the way: the window is hidden (ShowWindow SW_HIDE, same call the tray uses) and
    /// the player drops to 2 fps, which removes the GPU, DWM and CPU cost entirely. Alt-tabbing
    /// back restores the window without taking focus. If the user turns the hide toggle off the
    /// pet stays visible but throttles to gameVisibleFps.
    /// </summary>
    private enum ForegroundKind
    {
        None,        // small / ordinary window, a maximized window, or the pet itself
        Fullscreen,  // covers the whole monitor and is not merely maximized: fullscreen game / video
    }

    private void UpdateGameMode()
    {
        if (Time.unscaledTime < nextGameCheck) return;
        nextGameCheck = Time.unscaledTime + 0.25f;

        IntPtr fg;
        string cls;
        ForegroundKind kind = ClassifyForeground(out fg, out cls);
        bool fullscreen = kind == ForegroundKind.Fullscreen;

        if (fullscreen == gameActive) return;
        gameActive = fullscreen;
        if (gameActive)
        {
            if (hideOnFullscreen && !keepVisibleThisGame && PetVisibility.IsVisible)
            {
                PetVisibility.SetVisible(false);
                hiddenByGame = true;
            }
            Debug.Log("[Perf] fullscreen foreground hwnd=0x" + fg.ToInt64().ToString("X") + " cls=" + cls +
                      " -> game mode hidden=" + hiddenByGame +
                      " fps=" + (hiddenByGame ? gameHiddenFps : gameVisibleFps));
        }
        else
        {
            keepVisibleThisGame = false;
            if (hiddenByGame)
            {
                hiddenByGame = false;
                RestoreWindow();
            }
            Debug.Log("[Perf] fullscreen gone -> normal caps active=" + activeFps + " idle=" + idleFps);
        }
        appliedFps = -1;
    }

    /// <summary>
    /// Classify the foreground window: Fullscreen only when a non-maximized window covers the
    /// entire monitor (fullscreen game / video). Maximized browsers and windowed games are None:
    /// the compact host is cheap enough now, so they no longer trigger hidden/throttled mode.
    /// </summary>
    private static ForegroundKind ClassifyForeground(out IntPtr fg, out string cls)
    {
        fg = IntPtr.Zero;
        cls = "";
        if (Application.isEditor) return ForegroundKind.None;

        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h)) return ForegroundKind.None;

        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == 0 || pid == GetCurrentProcessId()) return ForegroundKind.None;

        var sb = new StringBuilder(64);
        GetClassNameW(h, sb, sb.Capacity);
        cls = sb.ToString();
        if (IsShellClass(cls)) return ForegroundKind.None;

        RECT r;
        if (!GetWindowRect(h, out r)) return ForegroundKind.None;
        IntPtr mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
        if (mon == IntPtr.Zero) return ForegroundKind.None;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        if (!GetMonitorInfoW(mon, ref mi)) return ForegroundKind.None;

        if (IsOwnLauncher(pid)) return ForegroundKind.None;
        fg = h;

        RECT m = mi.rcMonitor;
        const int tol = 2;
        bool coversMonitor = r.Left <= m.Left + tol && r.Top <= m.Top + tol &&
                             r.Right >= m.Right - tol && r.Bottom >= m.Bottom - tol;
        if (coversMonitor && !IsZoomed(h)) return ForegroundKind.Fullscreen;

        return ForegroundKind.None;
    }

    private static bool IsShellClass(string cls)
    {
        if (string.IsNullOrEmpty(cls)) return false;
        // Windows 11 shell surfaces (Start / search / task view / alt-tab / taskbar flyouts and
        // thumbnail helpers) cover the monitor but are not fullscreen apps: hiding the pet for
        // them made it vanish every time the user opened Start or alt-tabbed to another window.
        if (cls.StartsWith("XamlExplorerHostIslandWindow")) return true;
        return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
               cls == "Shell_SecondaryTrayWnd" || cls == "SysListView32" ||
               cls == "MultitaskingViewFrame" || cls == "ShellExperienceHost" ||
               cls == "Start" || cls == "SearchHost" || cls == "Windows.UI.Core.CoreWindow" ||
               cls == "TaskListThumbnailWnd" || cls == "ThumbnailDeviceHelperWnd";
    }

    /// <summary>The SplashLauncher window is fullscreen too; it must never trigger game mode.</summary>
    private static bool IsOwnLauncher(uint pid)
    {
        IntPtr p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (p == IntPtr.Zero) return false;
        try
        {
            var path = new StringBuilder(260);
            uint len = (uint)path.Capacity;
            if (!QueryFullProcessImageNameW(p, 0, path, ref len)) return false;
            string exe = path.ToString();
            int slash = exe.LastIndexOf('\\');
            string name = slash >= 0 ? exe.Substring(slash + 1) : exe;
            return string.Equals(name, "SplashLauncher.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "StarryDeskPet.exe", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(p); }
    }

    /// <summary>Show the pet again without taking focus and re-arm what a re-show can drop.</summary>
    private static void RestoreWindow()
    {
        if (Application.isEditor) return;
        PetVisibility.SetVisible(true);
        IntPtr h = FindWindowW("UnityWndClass", null);
        if (h != IntPtr.Zero)
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        PetWindowAlphaFix.ReapplyNow(true);
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfoW(IntPtr hMon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after,
        int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string windowName);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint flags, StringBuilder exeName, ref uint size);
}
