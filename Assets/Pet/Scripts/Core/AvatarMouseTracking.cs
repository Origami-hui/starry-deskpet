using System;
using System.Collections.Generic;
using UnityEngine;
using UniVRM10;
using Kirurobo;

[Serializable]
public class TrackingPermission
{
    public string stateOrParameterName;
    public bool isParameter;
    public bool allowHead = true, allowSpine = true, allowEye = true;
}

[RequireComponent(typeof(Animator))]
public class AvatarMouseTracking : MonoBehaviour
{
    [Header("Mouse Tracking Settings")]
    public bool enableMouseTracking = true;
    public List<TrackingPermission> trackingPermissions = new();

    [Range(0f, 90f)] public float headYawLimit = 50f, headPitchLimit = 42f;
    [Range(1f, 20f)] public float headSmoothness = 10f;
    [Range(-90f, 90f)] public float spineMinRotation = -15f, spineMaxRotation = 15f;
    [Range(1f, 50f)] public float spineSmoothness = 25f;
    [Range(1f, 10f)] public float spineFadeSpeed = 5f;
    // How far the cursor has to travel to reach the configured limits, expressed in body
    // lengths (head-to-hips screen distance). The old value was a fraction of the DESKTOP
    // height (~860 px on a 1440p screen), so moving the cursor around a 380 px tall pet barely
    // turned the head and the right side - with the pet parked near the right screen edge -
    // looked frozen. Scaling by the character keeps the response identical at any zoom and on
    // any screen size.
    [Range(0.3f, 3f)] public float aimSpanScale = 1.2f;

    [Tooltip("Vertical travel is scaled by this before hitting the pitch limit. Below 1 the head " +
             "reaches its up/down extremes closer to the character, which is what makes a nod read " +
             "as a nod instead of a barely visible tilt.")]
    [Range(0.3f, 1.5f)] public float pitchSpanScale = 0.85f;
    [Range(0f, 90f)] public float eyeYawLimit = 12f, eyePitchLimit = 12f;
    [Range(1f, 20f)] public float eyeSmoothness = 10f;
    // Blend matches the reference project: the head does most of the turning and the chest
    // follows a little. At 1/1 the two rotations stack, so a 45° head aim plus a 15° chest
    // aim swung the whole head ~60° in world space, which on a big-headed chibi reads as a
    // broken neck.
    [Range(0f, 1f)] public float headBlend = 0.8f, spineBlend = 0.5f, eyeBlend = 1f;

    // Activation range around the character, in body lengths (head-to-hips screen distance).
    // The reference open-source tracker (Mate-Engine) has NO proximity gate at all: it maps the
    // cursor's angle relative to the head across the whole screen and only clamps yaw/pitch, so
    // the pet keeps staring at the pointer even when it is on the far side of the desktop.
    // Here the follow only engages near the character: full response inside trackRangeScale,
    // fading out to the rest pose across the outer band trackRangeFadeScale (both × ruler).
    [Tooltip("Radius (in head-to-hips lengths) around the character inside which head/eye/spine tracking fully engages.")]
    [Range(0.5f, 8f)] public float trackRangeScale = 3.2f;
    [Tooltip("Fade-out band width (in head-to-hips lengths) outside the inner radius; past it the head returns to rest.")]
    [Range(0.05f, 4f)] public float trackRangeFadeScale = 0.8f;

    Animator animator;
    Camera mainCam;

    Transform headBone, hipsBone, spineBone, chestBone, upperChestBone;
    Transform leftEyeBone, rightEyeBone, headDriver, spineDriver;
    Transform leftEyeDriver, rightEyeDriver, eyeCenter, vrmLookAtTarget;

    Quaternion headInitRot, spineInitRot;
    float spineTrackingWeight;
    // Smoothed aim angles (degrees). Easing the angle rather than the pose matters: the
    // animator overwrites the bone every frame, so an eased pose never converges.
    float smoothYaw, smoothPitch;
    float lastYaw, lastPitch;
    float lastHeadVsChest;
    float lastFacePitch;
    float lastDeltaAngle;
    Vector3 lastDeltaAxis;
#if UNITY_STANDALONE_WIN
    static System.IntPtr cursorHwnd;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WinPoint { public int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WinRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetCursorPos(out WinPoint lpPoint);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ScreenToClient(System.IntPtr hWnd, ref WinPoint lpPoint);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetClientRect(System.IntPtr hWnd, out WinRect lpRect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindow(System.IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(System.IntPtr hWnd, out uint lpdwProcessId);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern System.IntPtr FindWindowW(string lpClassName, string lpWindowName);

    static int cursorSelfPid;
    static bool cursorDiagLogged;
#endif

    // Smoothed proximity weight: 1 inside the activation radius, 0 once the cursor has left the
    // outer fade band. Multiplying the normalised aim by it pulls the head back to rest instead
    // of freezing it at the last pose.
    float rangeWeight = 1f;

    // Once the cursor is out of range and the head has fully eased back, the tracker parks
    // itself (rangeResting): no animator queries, no bone rotations, no cursor reads, no bone
    // screen projections. Only a timestamp check runs each frame plus one cheap proximity probe
    // every RangeProbeInterval.
    bool rangeResting;
    float nextRangeProbeAt;
    const float RangeProbeInterval = 0.15f;

    // Per-frame caches: the OS cursor read and the two bone screen projections are the only
    // non-trivial work here, so each happens at most once per frame and none while resting.
    int metricsFrame = -1;
    bool metricsValid;
    Vector2 headScreenCache;
    Vector2 bodyCenterCache;
    float rulerCache;
    int cursorFrame = -1;
    Vector2 cursorCache;

    // Self-test hook: lets the harness aim the head without a real cursor.
    [System.NonSerialized] public bool useDebugMouse;
    [System.NonSerialized] public Vector2 debugMouse;

    // While a chat reply motion (EmotionMotionPlayer, e.g. a mood clip like laugh/cry/yay) is
    // playing, that clip owns the body: the head must play the clip's own motion instead of
    // being overlaid with mouse aim. Resolved lazily (the player is added by PetHUD at runtime).
    EmotionMotionPlayer emotionMotion;
    float nextEmotionLookupAt;
    bool motionSuppressed;
    // Eye rest rotations, restored when tracking is dropped so un-animated eye bones do not
    // keep the last tracked pose.
    Quaternion leftEyeRestRot, rightEyeRestRot;
    bool hasEyeRest;

    /// <summary>True while a reply mood motion is driving the avatar; tracking stays parked.</summary>
    bool IsEmotionMotionPlaying()
    {
        if (emotionMotion == null)
        {
            if (Time.unscaledTime < nextEmotionLookupAt) return false;
            nextEmotionLookupAt = Time.unscaledTime + 1f;
            emotionMotion = FindObjectOfType<EmotionMotionPlayer>();
            if (emotionMotion == null) return false;
        }
        return emotionMotion.IsPlaying;
    }

    /// <summary>Drop eased state and put the eyes back to their rest pose.</summary>
    void ResetTrackingState()
    {
        smoothYaw = smoothPitch = 0f;
        lastYaw = lastPitch = lastHeadVsChest = 0f;
        spineTrackingWeight = 0f;
        rangeResting = false;
        if (hasEyeRest)
        {
            if (leftEyeDriver != null) leftEyeDriver.localRotation = leftEyeRestRot;
            if (rightEyeDriver != null) rightEyeDriver.localRotation = rightEyeRestRot;
            if (leftEyeBone != null) leftEyeBone.localRotation = leftEyeRestRot;
            if (rightEyeBone != null) rightEyeBone.localRotation = rightEyeRestRot;
        }
    }

    Vector3 MousePos
    {
        get
        {
            if (useDebugMouse) return debugMouse;
            if (cursorFrame != Time.frameCount)
            {
                cursorFrame = Time.frameCount;
                cursorCache = CursorOnScreen();
            }
            return cursorCache;
        }
    }

    /// <summary>
    /// Cursor position in this window's screen space, read from the OS.
    ///
    /// The aim needs the cursor over the whole desktop, not just over the pet: this window is
    /// 355x520 with the character filling a small slice of it, so a window-local reading is a
    /// poor reference. The window controller already polls the cursor through Win32, which does
    /// not depend on Unity's input backend or on the window holding focus. Verified to return
    /// exactly Input.mousePosition while the player is focused, including positions far outside
    /// the window (the values go negative), which is what the aim math needs.
    /// </summary>
    Vector2 CursorOnScreen()
    {
        return ScreenCursor(mainCam);
    }

    /// <summary>
    /// Cursor position in this window's screen space, read from the OS.
    ///
    /// Shared with PetReachIK: Input.mousePosition stops updating whenever the pointer is over
    /// a transparent (click-through) pixel or outside the compact host window, which is most of
    /// the area around the character. The OS cursor is independent of focus and hit-testing.
    ///
    /// basisCamera: the camera whose WorldToScreenPoint results the cursor will be compared
    /// against. Its pixelWidth x pixelHeight is the projection space; passing it keeps the
    /// cursor and the bone/body projections on one basis even if Screen.width/height briefly
    /// lags a host resize or a DPI change that was absorbed in the window procedure.
    /// </summary>
    public static Vector2 ScreenCursor(Camera basisCamera = null)
    {
        if (Application.isEditor) return Input.mousePosition;

#if UNITY_STANDALONE_WIN
        // Win32 client coordinates, converted with the projection basis. This shares the exact
        // origin and scale of Camera.WorldToScreenPoint (the bone positions), unlike the
        // UniWindowController windowPosition/cursorPosition pair whose origin is the primary
        // monitor's bottom-left and whose cached X/Y scale drifted whenever the compact host
        // was reshaped (panel expand, taskbar seat, DPI/monitor change) - that drift made the
        // chest reach box miss the visible chest and only hit in one extreme corner.
        System.IntPtr hwnd = cursorHwnd;
        if (!IsOwnPlayerWindow(hwnd)) cursorHwnd = hwnd = ResolveCursorWindow();
        if (hwnd != System.IntPtr.Zero &&
            GetCursorPos(out WinPoint p) && ScreenToClient(hwnd, ref p) &&
            GetClientRect(hwnd, out WinRect cr))
        {
            float cw = cr.Right - cr.Left, ch = cr.Bottom - cr.Top;
            if (cw >= 50f && ch >= 50f && cw <= 20000f && ch <= 20000f)
            {
                float sw = Mathf.Max(1, Screen.width), sh = Mathf.Max(1, Screen.height);
                if (basisCamera != null)
                {
                    int pw = basisCamera.pixelWidth, ph = basisCamera.pixelHeight;
                    if (pw >= 50 && ph >= 50) { sw = pw; sh = ph; }
                }
                if (!cursorDiagLogged)
                {
                    cursorDiagLogged = true;
                    Debug.Log("[ScreenCursor] window=0x" + hwnd.ToInt64().ToString("X") +
                              " client=" + cw + "x" + ch + " screen=" + Screen.width + "x" + Screen.height +
                              " cam=" + sw + "x" + sh);
                }
                return new Vector2(p.X * sw / cw, (ch - p.Y) * sh / ch);
            }
        }
#endif
        var ctrl = UniWindowController.current;
        if (ctrl == null) return Input.mousePosition;
        return (UniWindowController.GetCursorPosition() - ctrl.windowPosition) *
               Mathf.Clamp(Screen.height / Mathf.Max(1f, ctrl.clientSize.y), 0.25f, 4f);
    }

#if UNITY_STANDALONE_WIN
    /// <summary>True when h is a living top-level window owned by THIS process.</summary>
    static bool IsOwnPlayerWindow(System.IntPtr h)
    {
        if (h == System.IntPtr.Zero || !IsWindow(h)) return false;
        if (cursorSelfPid == 0) cursorSelfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        return pid == (uint)cursorSelfPid;
    }

    /// <summary>
    /// Resolve the player's own window and never another Unity application's window:
    /// FindWindowW("UnityWndClass", null) returns the first match on the whole desktop, which
    /// at sign-in can be a second Unity app that auto-started alongside the pet. Latching that
    /// handle mapped every cursor position into the wrong rectangle for the rest of the
    /// session, so head/eye tracking and the chest reach both stopped responding while drag
    /// and edge-cling (which never use this cursor) kept working.
    /// </summary>
    static System.IntPtr ResolveCursorWindow()
    {
        // 1) The window PetClickThrough subclassed is by definition our player window.
        System.IntPtr h = PetClickThrough.HookedWindow;
        if (IsOwnPlayerWindow(h)) return h;
        // 2) Same lookup the layout uses, accepted only when it belongs to this process.
        h = FindWindowW("UnityWndClass", null);
        if (IsOwnPlayerWindow(h)) return h;
        // 3) Process.MainWindowHandle, validated against a hidden helper window as well.
        h = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
        if (IsOwnPlayerWindow(h)) return h;
        return System.IntPtr.Zero;
    }
#endif

    /// <summary>Head/hips screen projection done once per frame and shared by AimSpan, the
    /// range probe and TryGetAim.</summary>
    void EnsureMetrics()
    {
        if (metricsFrame == Time.frameCount) return;
        metricsFrame = Time.frameCount;
        metricsValid = false;
        if (headBone == null || mainCam == null) return;
        Vector3 a = mainCam.WorldToScreenPoint(headBone.position);
        if (a.z <= 0f) return;
        headScreenCache = new Vector2(a.x, a.y);
        Vector2 center = headScreenCache;
        float ruler = 0f;
        if (hipsBone != null)
        {
            Vector3 b = mainCam.WorldToScreenPoint(hipsBone.position);
            if (b.z > 0f)
            {
                Vector2 hp = new Vector2(b.x, b.y);
                center = (headScreenCache + hp) * 0.5f;
                ruler = Vector2.Distance(headScreenCache, hp);
            }
        }
        bodyCenterCache = center;
        rulerCache = ruler;
        metricsValid = true;
    }

    /// <summary>Cursor travel, in window screen units, that drives the aim to its limit.</summary>
    float AimSpan()
    {
        float ruler = BodyRulerPixels();
        // No skeleton yet (first frames / broken rig): fall back to a window-relative span so
        // the head still responds instead of being pinned or frozen.
        if (ruler <= 2f) ruler = Screen.height * 0.35f;
        return Mathf.Max(40f, aimSpanScale * ruler);
    }

    /// <summary>
    /// Head-to-hips distance in screen pixels, measured in 2D. Body-relative so the aim feels
    /// the same whether the pet is zoomed in or out; 2D so a lying pose (Taskbar Lay) still
    /// gives the real torso length instead of collapsing to zero as |dy| would.
    /// </summary>
    float BodyRulerPixels()
    {
        EnsureMetrics();
        return metricsValid ? rulerCache : 0f;
    }

    Vrm10Instance vrm10;
    int currStateHash, nextStateHash;
    bool trackingReady;
    float nextBindAt;
    bool bindWarned;

    /// <summary>Used by VRMLoader's reflection-based component injection.</summary>
    public void SetAnimator(Animator anim) { if (anim != null) animator = anim; }

    void Start()
    {
        animator = animator != null ? animator : GetComponent<Animator>();
        mainCam = Camera.main;
        TryBindRig();
    }

    /// <summary>
    /// Resolves the humanoid rig and its bones. Deliberately retried from LateUpdate: on a
    /// freshly loaded/swapped VRM this component is added before the Animator has finished its
    /// rebind (GetBoneTransform can return null for a frame), and the old one-shot Start simply
    /// gave up - which is exactly why the head stopped following the cursor after a model swap.
    /// </summary>
    bool TryBindRig()
    {
        nextBindAt = Time.unscaledTime + 0.5f;
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null) animator = GetComponentInParent<Animator>();
        if (mainCam == null) mainCam = Camera.main;
        if (animator == null || !animator.isHuman || mainCam == null)
        {
            if (!bindWarned)
            {
                bindWarned = true;
                Debug.LogWarning("[AvatarMouseTracking] waiting for humanoid rig: animator=" + (animator != null) +
                                 " human=" + (animator != null && animator.isHuman) + " cam=" + (mainCam != null));
            }
            return false;
        }

        vrm10 = GetComponentInChildren<Vrm10Instance>() ?? GetComponentInParent<Vrm10Instance>();
        hipsBone = animator.GetBoneTransform(HumanBodyBones.Hips);
        InitHead();
        if (headBone == null)
        {
            if (!bindWarned)
            {
                bindWarned = true;
                Debug.LogWarning("[AvatarMouseTracking] humanoid rig has no Head bone yet; retrying");
            }
            return false;
        }
        InitSpine();
        InitEye();
        trackingReady = true;
        Debug.Log("[AvatarMouseTracking] bound head=" + headBone.name + " spine=" + (spineBone != null) +
                  " chest=" + (chestBone != null) + " eyes=" + (leftEyeBone != null && rightEyeBone != null) +
                  " vrm10=" + (vrm10 != null));
        return true;
    }

    void InitHead()
    {
        headBone = animator.GetBoneTransform(HumanBodyBones.Head);
        if (!headBone) return;
        headDriver = new GameObject("HeadDriver").transform;
        headDriver.SetParent(headBone.parent, false);
        headDriver.localPosition = headBone.localPosition;
        headDriver.localRotation = headBone.localRotation;
        headInitRot = headBone.localRotation;
    }

    void InitSpine()
    {
        spineBone = animator.GetBoneTransform(HumanBodyBones.Spine);
        chestBone = animator.GetBoneTransform(HumanBodyBones.Chest);
        upperChestBone = animator.GetBoneTransform(HumanBodyBones.UpperChest);
        if (!spineBone) return;
        spineDriver = new GameObject("SpineDriver").transform;
        spineDriver.SetParent(spineBone.parent, false);
        spineDriver.localPosition = spineBone.localPosition;
        spineDriver.localRotation = spineBone.localRotation;
        spineInitRot = spineBone.localRotation;
    }

    void InitEye()
    {
        leftEyeBone = animator.GetBoneTransform(HumanBodyBones.LeftEye);
        rightEyeBone = animator.GetBoneTransform(HumanBodyBones.RightEye);

        // VRM10's look-at runs in LateUpdate and rewrites the head bone from the yaw/pitch it
        // derives for the target, overwriting whatever DoHead just applied (and its own range
        // is baked into the asset, which made head following vanish). Bones are driven
        // directly instead.
        if (vrm10 != null) vrm10.LookAtTarget = null;

        if (!leftEyeBone || !rightEyeBone)
        {
            foreach (var t in animator.GetComponentsInChildren<Transform>())
            {
                var n = t.name.ToLower();
                if (!leftEyeBone && (n.Contains("lefteye") || n.Contains("eye.l"))) leftEyeBone = t;
                else if (!rightEyeBone && (n.Contains("righteye") || n.Contains("eye.r"))) rightEyeBone = t;
            }
        }
        if (leftEyeBone && rightEyeBone)
        {
            eyeCenter = new GameObject("EyeCenter").transform;
            eyeCenter.SetParent(leftEyeBone.parent, false);
            eyeCenter.position = (leftEyeBone.position + rightEyeBone.position) * 0.5f;
            leftEyeDriver = new GameObject("LeftEyeDriver").transform;
            leftEyeDriver.SetParent(leftEyeBone.parent, false);
            leftEyeDriver.localPosition = leftEyeBone.localPosition;
            leftEyeDriver.localRotation = leftEyeBone.localRotation;
            rightEyeDriver = new GameObject("RightEyeDriver").transform;
            rightEyeDriver.SetParent(rightEyeBone.parent, false);
            rightEyeDriver.localPosition = rightEyeBone.localPosition;
            rightEyeDriver.localRotation = rightEyeBone.localRotation;
            leftEyeRestRot = leftEyeBone.localRotation;
            rightEyeRestRot = rightEyeBone.localRotation;
            hasEyeRest = true;
        }
    }

    void LateUpdate()
    {
        // P0 active-ragdoll drag: the grabbed limb leads and the bones are physics-driven, so
        // aiming the head/eyes/spine on top of it would fight the ragdoll. Clear the eased state
        // so tracking resumes from rest once the drag ends.
        if (PetRagdollController.Active)
        {
            if (!motionSuppressed)
            {
                motionSuppressed = true;
                ResetTrackingState();
            }
            else
            {
                smoothYaw = smoothPitch = 0f;
                spineTrackingWeight = 0f;
            }
            rangeWeight = 0f;
            return;
        }
        if (!trackingReady)
        {
            if (Time.unscaledTime < nextBindAt) return;
            if (!TryBindRig()) return;
        }
        if (!mainCam || !animator) return;
        if (!enableMouseTracking)
        {
            // Drop the eased state so turning tracking back on does not snap the head.
            ResetTrackingState();
            rangeWeight = 1f;
            motionSuppressed = false;
            return;
        }
        // A reply mood motion clip owns the whole body while it plays: leave the head/eyes to
        // the clip (its default animated pose) instead of overlaying mouse aim on top of it.
        if (!useDebugMouse && IsEmotionMotionPlaying())
        {
            if (!motionSuppressed)
            {
                motionSuppressed = true;
                ResetTrackingState();
            }
            else
            {
                // Keep the eased state cleared so resuming after the clip starts from rest.
                smoothYaw = smoothPitch = 0f;
                spineTrackingWeight = 0f;
            }
            // Next engagement fades in from rest rather than jumping to the cursor angle.
            rangeWeight = 0f;
            return;
        }
        motionSuppressed = false;
        UpdateRangeWeight();
        // Cursor is far away and the head has returned to rest: do no per-frame tracking work.
        if (rangeResting) return;

        var info = animator.GetCurrentAnimatorStateInfo(0);
        var next = animator.GetNextAnimatorStateInfo(0);
        bool trans = animator.IsInTransition(0);
        if (trans) nextStateHash = next.shortNameHash;
        else { currStateHash = info.shortNameHash; nextStateHash = 0; }

        if (IsAllowed("Head")) DoHead();
        DoSpine();
        if (IsAllowed("Eye")) DoEye();

        // Head/eyes finished easing back: park the tracker until the cursor probes near again.
        if (rangeWeight <= 0f && Mathf.Abs(smoothYaw) < 0.05f && Mathf.Abs(smoothPitch) < 0.05f)
        {
            smoothYaw = smoothPitch = 0f;
            lastYaw = lastPitch = 0f;
            rangeResting = true;
            nextRangeProbeAt = Time.unscaledTime + RangeProbeInterval;
        }
    }

    bool IsAllowed(string f)
    {
        // An empty permission list means "everything allowed". The reference scene lists one
        // entry per animation state; a ported scene usually ships the list empty, which used to
        // silently disable all tracking.
        if (trackingPermissions == null || trackingPermissions.Count == 0) return true;

        bool? a = null, b = null;
        foreach (var t in trackingPermissions)
        {
            if (t.isParameter && animator.GetBool(t.stateOrParameterName)) return Get(t, f);
            int hash = Animator.StringToHash(t.stateOrParameterName);
            if (currStateHash == hash) a = Get(t, f);
            if (animator.IsInTransition(0) && nextStateHash == hash) b = Get(t, f);
        }
        if (animator.IsInTransition(0) && b.HasValue) return b.Value;
        return a ?? false;
    }
    bool Get(TrackingPermission e, string f) => f == "Head" ? e.allowHead : f == "Spine" ? e.allowSpine : e.allowEye;

    void DoHead()
    {
        if (!headBone) return;
        float nx, ny;
        if (!TryGetAim(out nx, out ny)) return;

        // Smooth the angle (not the resulting pose): the animator rewrites the bone every
        // frame, so easing the pose itself would never converge on the target.
        float k = Mathf.Clamp01(Time.deltaTime * headSmoothness);
        smoothYaw = Mathf.Lerp(smoothYaw, nx * headYawLimit, k);
        smoothPitch = Mathf.Lerp(smoothPitch, ny * headPitchLimit, k);
        lastYaw = smoothYaw;
        lastPitch = smoothPitch;

        // Rotate about the camera's own axes, with explicit yaw and pitch. The previous version
        // built a target direction from headBone.forward and took one FromToRotation to it:
        // that collapsed yaw and pitch into a single minimal arc (so the pitch was partly eaten)
        // and it used the opposite sign, which tipped the head down when the cursor was above.
        // Composing two axis rotations keeps the two components independent and correctly signed.
        Quaternion yawQ = Quaternion.AngleAxis(-smoothYaw, mainCam.transform.up);
        Quaternion pitchQ = Quaternion.AngleAxis(smoothPitch, mainCam.transform.right);
        Quaternion delta = Quaternion.Slerp(Quaternion.identity, yawQ * pitchQ, Mathf.Clamp01(headBlend));
        headBone.rotation = delta * headBone.rotation;

        Vector3 axis;
        float angle;
        delta.ToAngleAxis(out angle, out axis);
        lastDeltaAngle = angle > 180f ? 360f - angle : angle;
        lastDeltaAxis = axis;

        // Actual elevation of the face, measured after applying: the yaw reading above says
        // nothing about pitch, so this is the only honest check that the head tips up and down.
        lastFacePitch = MeasureFacePitch();

        // Measured after applying, inside LateUpdate: the animator overwrote the bone in
        // Update, so anything read from a coroutine would miss this rotation.
        if (chestBone != null)
        {
            Vector3 up = mainCam.transform.up;
            Vector3 hf = Vector3.ProjectOnPlane(headBone.forward, up);
            Vector3 cf = Vector3.ProjectOnPlane(chestBone.forward, up);
            if (hf.sqrMagnitude > 0.0001f && cf.sqrMagnitude > 0.0001f)
                lastHeadVsChest = Vector3.SignedAngle(cf, hf, up);
        }
    }

    /// <summary>
    /// Cursor offset from the head in screen space, normalised to [-1, 1] where 1 means
    /// "far enough to hit the limit".
    ///
    /// The reference implementation casts the cursor onto the near clip plane and takes the
    /// direction to the head. That only works with a perspective camera: an orthographic one
    /// puts that point essentially at the camera, so the horizontal component collapses and
    /// the clamp pins the head to the limit permanently.
    /// </summary>
    /// <summary>
    /// Eases the proximity gate: 1 while the cursor is inside trackRangeScale body lengths of the
    /// character's middle (head/hips midpoint), fading smoothly to 0 across the outer band.
    /// </summary>
    void UpdateRangeWeight()
    {
        // The self-test aims with synthetic far-away coordinates; keep tracking responsive there
        // so those probes still exercise the head rotation itself.
        if (useDebugMouse) { rangeWeight = 1f; rangeResting = false; return; }

        float now = Time.unscaledTime;
        bool probing = rangeResting;
        // Sleeping: a single float compare per frame; only probe the cursor every 0.15s.
        if (probing && now < nextRangeProbeAt) return;

        EnsureMetrics();
        float target = 1f;
        if (metricsValid)
        {
            float ruler = rulerCache > 2f ? rulerCache : Screen.height * 0.25f;
            float inner = Mathf.Max(40f, trackRangeScale * ruler);
            float outer = inner + Mathf.Max(1f, trackRangeFadeScale * ruler);
            float d = Vector2.Distance(MousePos, bodyCenterCache);
            if (d <= inner) target = 1f;
            else if (d >= outer) target = 0f;
            else target = Mathf.SmoothStep(0f, 1f, 1f - Mathf.InverseLerp(inner, outer, d));
        }
        if (probing && target <= 0f)
        {
            // Still outside: stay parked, schedule the next probe.
            nextRangeProbeAt = now + RangeProbeInterval;
            return;
        }
        rangeResting = false;
        // Fast enough to feel responsive when the cursor approaches/leaves, slow enough not to
        // pop at the boundary.
        rangeWeight = Mathf.MoveTowards(rangeWeight, target, Time.deltaTime * 4f);
    }

    bool TryGetAim(out float nx, out float ny)
    {
        nx = ny = 0f;
        if (mainCam == null || headBone == null) return false;
        EnsureMetrics();
        if (!metricsValid) return false;

        Vector3 mouse = MousePos;
        float span = AimSpan();   // cursor travel that reaches the limit
        float ySpan = Mathf.Max(1f, span * pitchSpanScale);
        nx = Mathf.Clamp((mouse.x - headScreenCache.x) / span, -1f, 1f) * rangeWeight;
        ny = Mathf.Clamp((mouse.y - headScreenCache.y) / ySpan, -1f, 1f) * rangeWeight;
        return true;
    }

    /// <summary>
    /// Elevation of the face direction in camera space, in degrees. The eye midpoint sits above
    /// the head joint, so this has a constant offset that cancels out when comparing two aims.
    /// </summary>
    float MeasureFacePitch()
    {
        Vector3 dir;
        if (leftEyeBone != null && rightEyeBone != null)
            dir = (leftEyeBone.position + rightEyeBone.position) * 0.5f - headBone.position;
        else
            dir = headBone.forward;

        if (dir.sqrMagnitude < 1e-8f) return lastFacePitch;
        float up = Vector3.Dot(dir.normalized, mainCam.transform.up);
        return Mathf.Asin(Mathf.Clamp(up, -1f, 1f)) * Mathf.Rad2Deg;
    }

    /// <summary>World point in front of the face that the aim offset points at (for the eyes).</summary>
    Vector3 AimWorld()
    {
        float nx, ny;
        if (!TryGetAim(out nx, out ny)) return headBone.position;
        Vector3 towardCamera = (mainCam.transform.position - headBone.position).normalized;
        return headBone.position
               + mainCam.transform.right * (-nx * 0.9f)
               + mainCam.transform.up * (ny * 0.6f)
               + towardCamera * 1.5f;
    }

    void DoSpine()
    {
        if (!spineBone) return;

        float targetW = IsAllowed("Spine") ? 1f : 0f;
        spineTrackingWeight = Mathf.MoveTowards(spineTrackingWeight, targetW, Time.deltaTime * spineFadeSpeed);

        float nx, ny;
        if (!TryGetAim(out nx, out ny)) return;

        float want = nx * (nx >= 0f ? spineMaxRotation : -spineMinRotation);
        Quaternion delta = Quaternion.AngleAxis(-want, mainCam.transform.up);

        float applied = spineTrackingWeight * spineBlend;
        Quaternion offset = Quaternion.Slerp(Quaternion.identity, delta, applied);
        spineBone.rotation = offset * spineBone.rotation;
        if (chestBone)
            chestBone.rotation = Quaternion.Slerp(Quaternion.identity, delta, 0.8f * applied) * chestBone.rotation;
        if (upperChestBone)
            upperChestBone.rotation = Quaternion.Slerp(Quaternion.identity, delta, 0.6f * applied) * upperChestBone.rotation;
    }

    void DoEye()
    {
        var world = AimWorld();
        if (vrm10 && vrmLookAtTarget)
        {
            vrmLookAtTarget.position = world;
            var par = vrmLookAtTarget.parent ?? transform;
            Matrix4x4 mtx = Matrix4x4.TRS(par.position, par.rotation, Vector3.one);
            var (rawYaw, rawPitch) = mtx.CalcYawPitch(world);
            float yaw = Mathf.Clamp(-rawYaw, -eyeYawLimit, eyeYawLimit);
            float pitch = Mathf.Clamp(rawPitch, -eyePitchLimit, eyePitchLimit);
            var currFwd = vrmLookAtTarget.forward;
            var tgtFwd = Quaternion.Euler(-pitch, yaw, 0f) * Vector3.forward;
            var smooth = Vector3.Slerp(currFwd, tgtFwd, Time.deltaTime * eyeSmoothness);
            vrmLookAtTarget.rotation = Quaternion.LookRotation(smooth);
            return;
        }
        if (!leftEyeBone || !rightEyeBone || !eyeCenter) return;
        eyeCenter.position = (leftEyeBone.position + rightEyeBone.position) * 0.5f;
        var dir = (world - eyeCenter.position).normalized;
        var localDir = eyeCenter.parent.InverseTransformDirection(dir);
        float eyeYaw = Mathf.Clamp(Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg, -eyeYawLimit, eyeYawLimit);
        float eyePitch = Mathf.Clamp(Mathf.Asin(localDir.y) * Mathf.Rad2Deg, -eyePitchLimit, eyePitchLimit);
        var eyeRot = Quaternion.Euler(-eyePitch, eyeYaw, 0f);
        leftEyeDriver.localRotation = Quaternion.Slerp(leftEyeDriver.localRotation, eyeRot, Time.deltaTime * eyeSmoothness);
        rightEyeDriver.localRotation = Quaternion.Slerp(rightEyeDriver.localRotation, eyeRot, Time.deltaTime * eyeSmoothness);
        leftEyeBone.localRotation = Quaternion.Slerp(leftEyeBone.localRotation, leftEyeDriver.localRotation, eyeBlend);
        rightEyeBone.localRotation = Quaternion.Slerp(rightEyeBone.localRotation, rightEyeDriver.localRotation, eyeBlend);
    }

    /// <summary>Debug helper used by the self test.</summary>
    public string Describe()
    {
        // Head yaw relative to the chest, measured right after the rotation is applied in
        // LateUpdate. Base-pose independent: opposite signs for the two corners prove the head
        // turns toward the cursor side.
        float relChest = lastHeadVsChest;

        return "enabled=" + enableMouseTracking +
               " allowed(head/spine/eye)=" + IsAllowed("Head") + "/" + IsAllowed("Spine") + "/" + IsAllowed("Eye") +
               " headBone=" + (headBone != null) +
               " yaw=" + lastYaw.ToString("0.0") + " pitch=" + lastPitch.ToString("0.0") +
               " headVsChest=" + relChest.ToString("0.0") +
               " facePitch=" + lastFacePitch.ToString("0.0") +
               " applied=" + lastDeltaAngle.ToString("0.0") + "deg@(" +
               lastDeltaAxis.x.ToString("0.00") + "," + lastDeltaAxis.y.ToString("0.00") + "," +
               lastDeltaAxis.z.ToString("0.00") + ")" +
               " inputMouse=(" + Input.mousePosition.x.ToString("0") + "," + Input.mousePosition.y.ToString("0") + ")" +
               " osCursor=(" + CursorOnScreen().x.ToString("0") + "," + CursorOnScreen().y.ToString("0") + ")" +
               " span=" + AimSpan().ToString("0") +
               " rangeWeight=" + rangeWeight.ToString("0.00") +
               " motionSuppressed=" + motionSuppressed;
    }

    void OnDestroy()
    {
        Destroy(headDriver?.gameObject);
        Destroy(spineDriver?.gameObject);
        Destroy(leftEyeDriver?.gameObject);
        Destroy(rightEyeDriver?.gameObject);
        Destroy(eyeCenter?.gameObject);
        Destroy(vrmLookAtTarget?.gameObject);
    }
}
