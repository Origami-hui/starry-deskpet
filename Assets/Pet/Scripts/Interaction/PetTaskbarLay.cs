using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Lays the character down when its feet reach the bottom taskbar.
///
/// Ported from the reference project's window-sit path, which keeps three pieces together:
///   * detection - the window enumeration tags Shell_TrayWnd / Shell_SecondaryTrayWnd;
///   * probe     - ONE seat point, tested against the bar's top edge within a small radius;
///   * state     - isWindowSit + isTaskbarSit + WindowSitIndex drive the WindowSit blend tree,
///                 whose 10 / 12 thresholds are BETA_PET_WINDOW_LAY (the lying pose).
///
/// The reference keeps one invariant that matters more than any of the three: the point it probes
/// is the same point it puts on the edge (ComputeSeatDesktop -> PinToTarget at top + seatOffsetPx).
/// What snaps is what gets placed, so the pet can never trigger "early" or land "high".
///
/// This build broke that invariant twice and both were reported by the user:
///   1. The probe was the logical rectangle's bottom edge. That rectangle is filled by the
///      bind-pose bounds, so its bottom does not coincide with the soles, and a 34 px tolerance
///      on top of it laid the pet down while the shoes were still visibly clear of the bar.
///   2. The seat was the silhouette's single lowest vertex. On this avatar a long curl of hair and
///      a couple of ribbons hang below the body, so the body kept hovering with one strand
///      grazing the bar.
///
/// Both are the same bug, so they share one anchor now (see <see cref="TryMeasureContact"/>): the
/// lowest row of the silhouette that is still WIDE enough to be the body. Shoes are wide, a lie's
/// hip/skirt is wide, a hanging curl is not, so one rule covers the standing and the lying pose
/// without a per-avatar constant.
///
/// Two things differ from the reference on purpose:
///   1. The reference pins the WHOLE window to the taskbar with MoveWindow. This build hosts the
///      pet in one full-monitor window and places the character by moving the camera, so moving
///      the window would tear the layout apart. The pose changes and the camera is offset; the
///      logical rectangle does not move.
///   2. The reference only snaps while dragging. Here the feet can reach the bar while standing
///      idle, so the state is entered with Play (the shipped controller has no Idle -> WindowSit
///      transition, and CrossFade never lands on it).
/// </summary>
public sealed class PetTaskbarLay : MonoBehaviour
{
    [Header("Detection")]
    [Tooltip("Lay the character down when its feet reach the taskbar.")]
    public bool enable = true;

    [Tooltip("How far the character's feet may be from the taskbar's top edge and still count as\n" +
             "reaching it, in desktop pixels. Three pixels is essentially contact: the pose only\n" +
             "starts when the feet are actually at the edge. Detection uses the baked silhouette's\n" +
             "wide underside, so this stays reliable across idle clips.")]
    public float probeRadiusPx = 3f;

    [Tooltip("How far the feet must be lifted before the pose is released. Hysteresis, so a pet\n" +
             "standing exactly on the threshold - or switching between idle clips - does not\n" +
             "flicker between standing and lying.")]
    public float exitHysteresisPx = 40f;

    [Tooltip("How often the taskbar rectangles are re-read. Taskbars move rarely; 8 Hz is enough\n" +
             "and keeps the EnumWindows cost off the render budget.")]
    public float scanFps = 8f;

    [Header("State machine")]
    [Tooltip("Animator state that owns the window-sit blend tree.")]
    public string windowSitState = "WindowSit";

    [Tooltip("WindowSitIndex threshold. In the shipped controller 10 and 12 are\n" +
             "BETA_PET_WINDOW_LAY; the other indices are seated clips.")]
    public int layAnimIndex = 10;

    [Tooltip("WindowSitIndex threshold of the secondary lay clip (KA_Sit_Speak03_Loop) added to\n" +
             "the WindowSit blend tree. The two lay motions are picked at random.")]
    public int sitLayAnimIndex = 14;

    [Tooltip("Height of the Hips bone above the taskbar's top edge, as a fraction of the pet's\n" +
             "on-screen height, for ALL upright seated clips. A seated body rests on the ledge at\n" +
             "its pelvis, so the hip joint sits half a pelvis above the edge; because every sitting\n" +
             "motion shares the same humanoid rig, one value seats every clip - including ones added\n" +
             "later - with no per-clip measurement or calibration.")]
    public float sitHipAboveBarScale = 0.093f;
    int activeLayIndex = 10;

    [Header("Seat")]
    [Tooltip("A row of the silhouette only counts as the body's underside when it is at least this\n" +
             "fraction of the widest row. Hair, ribbons and other thin things hanging below the\n" +
             "body are narrower and are skipped, so the body rests on the edge instead of hovering\n" +
             "above it with one strand touching.")]
    public float contactWidthFraction = 0.3f;

    [Tooltip("Absolute minimum width (desktop pixels) for a row to count as the body.")]
    public float minContactWidthPx = 14f;

    [Tooltip("Manual nudge for the seat in desktop pixels, positive = lower the body. Only for\n" +
             "fine tuning an avatar whose silhouette the width rule reads oddly.")]
    public float contactBiasPx = 0f;

    [Tooltip("Gap between the seated body and the taskbar's top edge, in desktop pixels. 0 rests\n" +
             "on the edge; negative sinks it a little into the bar like a real ledge.")]
    public float layGapPx = -10f;

    [Tooltip("Counter-clockwise tilt of the WHOLE character while lying on the edge. Applied as a\n" +
             "camera roll, so the screen-space overlay UI is never rotated with it.")]
    public float layTiltCcwDeg = 14f;

    [Tooltip("Seconds before a FAILED first seating is retried. The normal path seats synchronously\n" +
             "in SetLaid (pose forced with Play+Update(0), then the camera is placed), so this is only\n" +
             "a safety net for the rare frame where the skinned meshes are not ready to bake yet.")]
    public float alignDelay = 0.05f;

    [Tooltip("How many times a failed seating is retried. Normally zero retries are needed because\n" +
             "the pose is evaluated before the seat is measured.")]
    public int alignRetries = 2;

    static readonly int IsWindowSitHash = Animator.StringToHash("isWindowSit");
    static readonly int IsTaskbarSitHash = Animator.StringToHash("isTaskbarSit");
    static readonly int WindowSitIndexHash = Animator.StringToHash("WindowSitIndex");
    static readonly int IsDraggingHash = Animator.StringToHash("isDragging");
    static readonly int IsDancingHash = Animator.StringToHash("isDancing");
    static readonly int IsBigScreenAlarmHash = Animator.StringToHash("isBigScreenAlarm");

    /// <summary>True while the lay pose owns the character. PetBodyDragHandle reads this so the
    /// "sitting locks Y" rule does not trap a character that is lying on the bar.</summary>
    public static bool Active { get; private set; }

    Animator animator;
    IntPtr ownHwnd;
    readonly List<RECT> bars = new List<RECT>(4);
    // Windows 11 hides Shell_TrayWnd from the visible-window list while Start / Search / a
    // taskbar flyout is open. Keep the last real bar rects so a transient shell popup is not
    // mistaken for the pet's feet leaving the taskbar (which made it stand up until a click
    // elsewhere dismissed the popup).
    readonly List<RECT> lastBars = new List<RECT>(4);
    readonly HashSet<int> boolParams = new HashSet<int>();
    readonly HashSet<int> floatParams = new HashSet<int>();
    bool paramsCached;
    float nextScanAt;
    float nextAssertAt;
    float laidSince;
    bool laid;
    int hardFallbacks;

    // Seating the lying body onto the bar (see the class summary).
    float layTargetY;        // desktop Y the lying clip's seat should reach
    float layBarTop;         // desktop Y of the taskbar edge the pet landed on
    bool laySeated;
    float layAlignAt = float.PositiveInfinity;
    float layAlignedForHeight;
    int alignTries;
    float layProbeContactY;  // seat that latched, and the rectangle foot edge at that moment
    float layProbeRectFootY;
    // Sit-loop rotation cross-fades WindowSitIndex between the two seated slots (14 <-> 15)
    // over IDLE_TRANSITION_TIME (3 s), swapping the clip under the pose. Every seated clip
    // shares the same Hips-bone anchor, so the raw seat is the same regardless of which clip
    // is playing - including clips the user adds later - and the camera offset stays still.
    // The transition tracking below keeps the offset continuous across the blend and acts as
    // a fallback if the anchor is ever unavailable for a frame.
    float lastWindowSitIndex = -1f;
    int reseatHold;
    bool seatBlendActive;
    float seatBlendFrom, seatBlendTo;          // WindowSitIndex values of outgoing / incoming slot
    float seatBlendRawFrom, seatBlendRawTo;    // raw seat (contact - applied offset) of each clip
    bool seatBlendRawToValid;
    int seatBlendWarmup;                       // frames to wait before probing the incoming slot
    float nextBlendMeasureAt;                  // periodic re-probe of the incoming clip during a 3 s cross-fade
    // One authoritative re-seat shortly after a pose/blend settles. The 0.25 s entry transition
    // and the 3 s sit-loop cross-fade can leave the frozen seat a few dozen pixels off when a
    // clip's bones have not fully caught up at the exact frame the blend was declared settled
    // (observed as "initial sit is slightly high" / "one particular sit clip drops too low").
    float postSettleCheckAt = float.PositiveInfinity;
    int postSettleChecks;
    // Screen-Y lock for the Hips bone: calibrated by every SeatNow from the body's measured
    // contact, then followed every frame through the bone (cheap, no bake). The lying clip
    // loops for 20 s with the shins/feet/head moving; the silhouette seat must not be left
    // frozen at a single instant of that loop or the body ends up floating a few seconds in.
    bool hipLockValid;
    float hipLockY;
    float lastSeatPoseY;
    float lastContactY;
    float lastLowestY;
    int lastBakedMeshes;
    float lastHipY;
    float lastWidest;
    float lastNeed;
    float lastSelectedWidth;
    string lastSeatAnchor = "silhouette";

    // Silhouette scratch: one bake per pose change, never per frame.
    Mesh bakeBuffer;
    SkinnedMeshRenderer[] skinned;
    Animator skinnedOwner;
    // Per skinned mesh: vertices dominated by the leg chain. The lying clip's underside must be
    // the pelvis / skirt / torso resting on the edge - the kicking shins and feet swing well
    // below it and must not pick the body up off the bar.
    bool[][] legMasks;
    Transform[] legMaskMeshes;
    bool legMaskBuilt;
    HashSet<Transform> legBones;
    Animator legBonesOwner;
    readonly List<Vector2> silhouette = new List<Vector2>(1 << 15);
    float[] rowMinX;
    float[] rowMaxX;
    int[] rowCount;
    const float RowPx = 2f;

    // Cached probe value. Measured a few times a second and only when a bar is close enough to
    // matter - baking metres away from the taskbar would cost milliseconds for a decision that
    // cannot change there.
    float nextContactAt;
    float probeContactY;
    float contactOriginY;    // rectangle origin the cached measurement was taken at
    bool haveProbeContact;

    // Cached so the per-scan callback does not allocate a fresh delegate.
    EnumWindowsProc enumProc;

    // Opt-in diagnostic (-taskbardiag): logs the probe geometry once a second and parks the feet
    // on the bar once, so "it never triggers" can be diagnosed from Player.log instead of by eye.
    static readonly bool diag = PetLaunchArgs.Has("-taskbardiag");
    static readonly bool layDiag = PetLaunchArgs.Has("-laydiag");
    static readonly bool diagStay = PetLaunchArgs.Has("-taskbardiagstay");
    static readonly int diagForceLay = PetLaunchArgs.TryPrefixedValue("-taskbardiagforce=", out int forcedLay) ? forcedLay : -1;
    bool diagParked;
    bool diagLifted;
    bool diagNearMiss;
    float diagParkedAt;
    float diagLiftedAt;
    float nextDiagAt;

    void Awake()
    {
        animator = GetComponent<Animator>();
        ownHwnd = ResolveOwnHwnd();
        enumProc = OnEnumWindow;
        enumMonitorsProc = OnEnumMonitor;
        CacheParameters();
    }

    /// <summary>Called by the loader right after the component is created, so the pose is wired
    /// to the animator that owns the character before the first Update.</summary>
    public void SetAnimator(Animator value)
    {
        if (value == null) return;
        animator = value;
        paramsCached = false;
        CacheParameters();
    }

    /// <summary>
    /// Called by PetRagdollController when a drag starts from a taskbar-lay pose: exit the lay
    /// state in this same frame so the Animator plays its natural lay -> Idle stand-up blend and
    /// the camera's roll / seat offset ease back to zero, instead of snapping the view away.
    /// </summary>
    public void ReleaseLayForDrag()
    {
        if (laid) SetLaid(false);
    }

    void OnDisable()
    {
        SetLaid(false);
    }

    void OnDestroy()
    {
        if (bakeBuffer != null) Destroy(bakeBuffer);
    }

    void Update()
    {
        // P0 active-ragdoll drag owns the pose (Animator suspended, bones physics-driven):
        // drop the lay seat once on entry and stay hands-off until the drag ends. The normal
        // contact check resumes on the first frame after release and re-lays if still on a bar.
        if (PetRagdollController.Active)
        {
            if (laid) SetLaid(false);
            return;
        }
        if (!enable) { if (laid) SetLaid(false); return; }
        // Resolve the animator that actually drives the visible character, not just whatever
        // sits next to this component: the injected copy can end up on the template object,
        // whose Animator carries no controller. PetWindowLayout owns the authoritative lookup.
        if (animator == null || !animator.isActiveAndEnabled ||
            animator.runtimeAnimatorController == null)
        {
            var local = GetComponent<Animator>();
            if (local != null && local.runtimeAnimatorController != null) animator = local;
            else if (PetWindowLayout.Instance != null) animator = PetWindowLayout.CurrentAnimator();
            else if (local != null) animator = local;
            paramsCached = false;
            CacheParameters();
        }
        if (animator == null || PetWindowLayout.Instance == null)
        {
            if (laid) SetLaid(false);
            return;
        }
        // The controller may be assigned after this component is created; re-read the parameter
        // list once it appears instead of assuming an empty list means "no parameters".
        if (paramsCached && boolParams.Count == 0 && animator.runtimeAnimatorController != null)
            paramsCached = false;

        // A drag in progress, a dance, or the big-screen alarm own the pose. An open panel
        // (chat / settings / history) does NOT: expanding the compact host only grows the host
        // rectangle around the unchanged pet rectangle, so the lay seat stays valid and the
        // character must keep lying on the taskbar while the user reads or types.
        bool blocked = animator.GetBool(IsDraggingHash) ||
                       (HasBool(IsDancingHash) && animator.GetBool(IsDancingHash)) ||
                       (HasBool(IsBigScreenAlarmHash) && animator.GetBool(IsBigScreenAlarmHash));
        if (blocked)
        {
            if (laid) SetLaid(false);
            return;
        }

        // A host resize (opening/closing a panel expands or shrinks the window, moving hostPos
        // and the camera mapping over several hidden frames). WorldToDesktop is half-applied
        // until Unity adopts the new client size, so measuring the seat or following the Hips
        // lock here would write a bogus offset - visible as the model shifting for a moment and
        // then returning to its taskbar spot once the window is back. Leave the pose offset
        // completely untouched while the host is in transition.
        if (PetWindowLayout.Instance.IsHostTransitioning) return;

        if (Time.unscaledTime >= nextScanAt)
        {
            nextScanAt = Time.unscaledTime + 1f / Mathf.Max(1f, scanFps);
            ScanTaskbars();
        }

        Vector2 origin = PetWindowLayout.Instance.PetOrigin;
        Vector2 size = PetWindowLayout.Instance.PetSize;
        float footX = origin.x + size.x * 0.5f;
        float rectFootY = origin.y + size.y;

        // Probe with the character's real feet/underside, not the logical rectangle's bottom edge:
        // the rectangle is filled by the bind-pose bounds, so it is not the soles (see the class
        // summary). Fall back to the rectangle only when there is nothing to measure yet.
        float footY = rectFootY;
        float contact;
        if (TryGetContact(origin, rectFootY, out contact)) footY = contact;
        footY += contactBiasPx;

        // Asymmetric band: the pose is entered once the feet reach the bar's top edge OR drop
        // below it (parking the legs anywhere on/under the taskbar lays the character down, not
        // only a knife-edge contact), and released only once it is lifted clear above the edge.
        float band = laid ? Mathf.Max(probeRadiusPx, exitHysteresisPx) : Mathf.Max(0f, probeRadiusPx);

        bool touching = false;
        float touchedTop = 0f;
        for (int i = 0; i < bars.Count; i++)
        {
            RECT b = bars[i];
            if (footX < b.Left || footX > b.Right) continue;
            // Feet reaching the bar's top edge, or anywhere at/below it, counts as contact.
            // There must be NO lower bound while laid: the unlaid path accepts a pet parked
            // arbitrarily far below the bar (legs under the taskbar), so rejecting it again
            // once laid would flip laid -> released -> laid every frame and make the pose
            // strobe between Idle and WindowSit. Release is handled purely by the upper
            // (lifted-above-the-edge) hysteresis check above.
            if (footY < b.Top - band) continue;
            touching = true;
            touchedTop = b.Top;
            break;
        }

        if (touching != laid)
        {
            // The bar the feet landed on decides where the lying body has to end up: its seat is
            // pushed to this edge.
            if (touching) { layBarTop = touchedTop; layTargetY = touchedTop - layGapPx; }
            SetLaid(touching, footY, rectFootY);
        }
        // The controller has an AnyState -> WindowSit transition on isWindowSit, so the flag is
        // normally enough and the 0.25 s blend plays. Re-assert while the pose owns the character:
        // a state can be lost to a pending transition on a freshly loaded avatar, and if the
        // transition is ever missing from a user-supplied controller the hard Play below makes the
        // pose land anyway (nothing else may take it while laid - drag / dance / alarm clear the
        // flag above).
        else if (laid && animator.GetCurrentAnimatorStateInfo(0).IsName(windowSitState) == false &&
                 Time.unscaledTime >= nextAssertAt)
        {
            nextAssertAt = Time.unscaledTime + 0.5f;
            ApplyLayState(Time.unscaledTime - laidSince >= 0.5f);
        }

        if (laid) TrackSeat(size);

        if (diag || layDiag) Diag(origin, size, footX, footY, band, touching);
    }

    /// <summary>
    /// Keeps the underside on the edge while the lay clip blends in. The pose itself animates
    /// normally (0.25 s transition); only the camera follows each measured pose immediately, so
    /// the character folds down ON the ledge rather than lying in mid-air and sliding to it.
    /// Once the transition has finished the seat is frozen, avoiding per-frame bakes while idle.
    /// Sit-loop rotation is handled separately: during the 3 s cross-fade the incoming clip's
    /// seat is measured once up front and the camera offset is interpolated with the blend
    /// weight (see <see cref="BeginSitSeatBlend"/> / <see cref="ApplySitSeatBlend"/>).
    /// </summary>
    /// <summary>
    /// True while WindowSit is either the current state or the target of an in-flight transition.
    /// Unity reports the SOURCE state from GetCurrentAnimatorStateInfo during the 0.25 s
    /// AnyState -> WindowSit blend, so checking only the current state skips seat correction for
    /// the entire entry transition and can leave the first seated frame slightly high.
    /// </summary>
    bool InWindowSitState()
    {
        if (animator == null) return false;
        if (animator.GetCurrentAnimatorStateInfo(0).IsName(windowSitState)) return true;
        return animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).IsName(windowSitState);
    }

    void TrackSeat(Vector2 size)
    {
        var layout = PetWindowLayout.Instance;
        if (layout == null || animator == null) return;
        if (!InWindowSitState()) return;
        if (Mathf.Abs(size.y - layAlignedForHeight) > 0.5f)
        {
            layAlignedForHeight = size.y;
            laySeated = false;
            seatBlendActive = false;
            hipLockValid = false;
        }

        float sitIndex = HasFloat(WindowSitIndexHash) ? animator.GetFloat(WindowSitIndexHash) : layAnimIndex;

        if (seatBlendActive)
        {
            ApplySitSeatBlend(layout, sitIndex);
            return;
        }

        // One authoritative re-seat once the entry transition has fully finished for UPRIGHT
        // seated clips: their anchor is the Hips bone, which does not move in the clip, so a
        // re-probe is free and simply confirms the same offset.
        //
        // The lying clip (BETA_PET_WINDOW_LAY) is different and must NOT be re-probed: its
        // torso-only silhouette still varies over the 20 s loop (arms / hands / hair and any
        // hips-weighted skirt fold keep moving), so every later SeatNow measures a different
        // "underside" and eases the whole body up or down a second after it lay down - the
        // "rose again after a moment" the user sees now and then. The lying seat is calibrated
        // ONCE on the settled frame and from then on the Hips-bone lock (FollowLockedHips)
        // holds the pelvis at that exact height for the whole loop, exactly like the seated
        // clips hold their own Hips anchor. So prone gets zero post-settle checks.
        bool prone = !IsSeatedLayIndex(activeLayIndex);
        int maxPostChecks = prone ? 0 : 2;
        if (laySeated && postSettleChecks < maxPostChecks && Time.unscaledTime >= postSettleCheckAt)
        {
            if (SeatNow(layout, false))
            {
                postSettleChecks++;
                postSettleCheckAt = postSettleChecks < maxPostChecks
                    ? Time.unscaledTime + 0.3f
                    : float.PositiveInfinity;
                laySeated = true;
                layAlignAt = float.PositiveInfinity;
            }
            else
            {
                postSettleCheckAt = Time.unscaledTime + 0.25f;
            }
            return;
        }

        bool indexChanged = Mathf.Abs(sitIndex - lastWindowSitIndex) > 0.0005f;

        // A sit-loop rotation has just started sliding WindowSitIndex from one seated slot
        // (14 or 15) toward the other. Begin the per-clip seat interpolation instead of the
        // per-frame silhouette tracking below - the index changes on every frame of the slide.
        if (indexChanged && HasFloat(WindowSitIndexHash) && IsSitSlot(lastWindowSitIndex))
        {
            float from = lastWindowSitIndex;
            float to = Mathf.Abs(from - AvatarAnimatorController.SitLoopThresholdA) < 0.5f
                ? AvatarAnimatorController.SitLoopThresholdB
                : AvatarAnimatorController.SitLoopThresholdA;
            if (Mathf.Abs(sitIndex - from) > 0.0005f)
            {
                BeginSitSeatBlend(from, to);
                ApplySitSeatBlend(layout, sitIndex);
                return;
            }
        }

        if (indexChanged)
        {
            lastWindowSitIndex = sitIndex;
            laySeated = false;
            hipLockValid = false;
            reseatHold = 2;
        }
        if (laySeated && !indexChanged)
        {
            // Hold the pelvis at the measured contact height for the LYING clip only: its 20 s
            // loop animates the shins/feet/head and the torso silhouette still breathes, so the
            // body would otherwise float/rise seconds after laying down. Upright seated clips
            // must keep the old frozen-offset behaviour: their own Hips animation is part of
            // the sit motion, and pinning the Hips here visibly slides the whole character
            // up/down after sitting down (reported regression).
            if (!IsSeatedLayIndex(activeLayIndex)) FollowLockedHips(layout);
            return;
        }

        if (!SeatNow(layout))
        {
            // Nothing baked yet (skin meshes come online a frame later on a fresh avatar).
            // Fall back to the slower retry path rather than leaving the body in mid-air.
            layAlignAt = Time.unscaledTime + Mathf.Max(0f, alignDelay);
            AlignToBar(size);
            return;
        }
        // IsInTransition covers the controller's blend; reseatHold covers the animator
        // evaluating the final parameter write one frame late.
        bool settled = !indexChanged && !animator.IsInTransition(0);
        if (reseatHold > 0)
        {
            reseatHold--;
            settled = false;
        }
        if (settled)
        {
            laySeated = true;
            layAlignAt = float.PositiveInfinity;
            if (postSettleChecks == 0)
                postSettleCheckAt = Time.unscaledTime + (IsSeatedLayIndex(activeLayIndex) ? 0.35f : 0.8f);
        }
    }

    static bool IsSitSlot(float index)
    {
        return Mathf.Abs(index - AvatarAnimatorController.SitLoopThresholdA) < 0.01f ||
               Mathf.Abs(index - AvatarAnimatorController.SitLoopThresholdB) < 0.01f;
    }

    /// <summary>
    /// Start a sit-loop cross-fade seat: remember the outgoing clip's raw seat (the one the
    /// camera offset is currently built on) and measure the incoming clip's raw seat once so
    /// the offset can ride the blend without chasing per-frame silhouette noise.
    /// </summary>
    void BeginSitSeatBlend(float fromIndex, float toIndex)
    {
        seatBlendActive = true;
        seatBlendFrom = fromIndex;
        seatBlendTo = toIndex;
        seatBlendRawFrom = lastSeatPoseY;
        seatBlendRawTo = seatBlendRawFrom;
        seatBlendRawToValid = false;
        // The incoming clip was bound to its slot just before this frame's index write; let
        // the animator do one normal update with the new override before probing that slot,
        // otherwise the probe could still evaluate the clip the slot held before.
        seatBlendWarmup = 1;
        nextBlendMeasureAt = Time.unscaledTime + 0.35f;
        laySeated = false;
        hipLockValid = false;
    }

    /// <summary>
    /// Evaluate the incoming slot's clip alone (0 s step, never rendered), bake its silhouette
    /// and restore the visible blend in the same frame. This yields the incoming clip's raw
    /// seat (desktop contact minus the currently applied camera offset) before any of it shows
    /// on screen, which is what lets the camera move in lockstep with the cross-fade instead
    /// of drifting for the whole blend and snapping at the end.
    /// </summary>
    void TryMeasureBlendTarget()
    {
        var layout = PetWindowLayout.Instance;
        if (layout == null || animator == null || !HasFloat(WindowSitIndexHash)) return;
        float saved = animator.GetFloat(WindowSitIndexHash);
        animator.SetFloat(WindowSitIndexHash, seatBlendTo);
        animator.Update(0f);
        float contact, lowest;
        int meshes;
        bool ok = TryMeasureSeat(out contact, out lowest, out meshes);
        animator.SetFloat(WindowSitIndexHash, saved);
        animator.Update(0f);
        if (!ok) return;
        float applied = layout.PoseOffsetAppliedPx;
        seatBlendRawTo = contact - applied;
        seatBlendRawToValid = true;
        lastContactY = contact;
        lastLowestY = lowest - applied;
        lastBakedMeshes = meshes;
    }

    /// <summary>
    /// One frame of the sit-loop cross-fade: offset = target - lerp(rawSeatOutgoing,
    /// rawSeatIncoming, w), with w taken from WindowSitIndex so it follows the exact same
    /// SmoothStep curve as the clip blend. At w = 0 the offset is unchanged; at w = 1 it is
    /// exactly the incoming clip's seat, so the body is seated with no rise/fall/snap. When
    /// built-in clips rotate the two raw seats are (near) equal and the camera does not move.
    /// </summary>
    void ApplySitSeatBlend(PetWindowLayout layout, float sitIndex)
    {
        if (!seatBlendRawToValid)
        {
            if (seatBlendWarmup > 0) seatBlendWarmup--;
            else TryMeasureBlendTarget();
        }
        else if (Time.unscaledTime >= nextBlendMeasureAt)
        {
            // A 3 s cross-fade is long enough for the incoming clip's evaluated pose to differ
            // from the very first probe (motion smoothing / blended bones). Re-probe occasionally
            // so the offset converges on the real destination instead of a stale first frame.
            nextBlendMeasureAt = Time.unscaledTime + 0.35f;
            TryMeasureBlendTarget();
        }
        float span = seatBlendTo - seatBlendFrom;
        float w = Mathf.Abs(span) < 0.0001f
            ? 1f
            : Mathf.Clamp01((sitIndex - seatBlendFrom) / span);
        float raw = seatBlendRawToValid
            ? Mathf.Lerp(seatBlendRawFrom, seatBlendRawTo, w)
            : seatBlendRawFrom;
        float target = SeatTargetY(layout);
        layout.SnapPoseOffset(target - raw);
        lastSeatPoseY = raw;
        lastWindowSitIndex = sitIndex;

        if (w >= 0.9995f && !animator.IsInTransition(0))
        {
            seatBlendActive = false;
            // Authoritative final measurement on the pure incoming pose. The predicted raw seat
            // can be off when a clip's first probe happened while the animator was still blending;
            // a single SeatNow here is what prevents a particular sit clip from landing too low.
            if (SeatNow(layout))
            {
                laySeated = true;
                layAlignAt = float.PositiveInfinity;
                postSettleChecks = 0;
                postSettleCheckAt = Time.unscaledTime + 0.35f;
            }
            else
            {
                // Measurement never succeeded: let the normal SeatNow path seat the settled
                // clip on the next frame instead of freezing a wrong offset.
                laySeated = false;
                postSettleCheckAt = Time.unscaledTime + 0.25f;
            }
        }
    }

    /// <summary>
    /// Places the CURRENT pose's underside on the target edge, with no camera easing. Returns
    /// false only when the silhouette could not be baked.
    /// </summary>
    bool SeatNow(PetWindowLayout layout, bool ease = false)
    {
        float contact, lowest;
        int meshes;
        if (!TryMeasureSeat(out contact, out lowest, out meshes)) return false;

        // The camera may still be easing home from a previous sit; subtract what is actually on
        // screen so the correction measures the pose, not the previous correction.
        float applied = layout.PoseOffsetAppliedPx;
        float seat = contact - applied;
        float target = SeatTargetY(layout);
        float shift = Mathf.Clamp(target - seat, -layout.PetSize.y, layout.PetSize.y*2f);
        // seat is the pose's raw position with the applied offset already backed out, so the
        // desired offset is shift itself (not applied + shift, which would accumulate).
        if (ease) layout.PoseOffsetPx = shift;
        else layout.SnapPoseOffset(shift);

        // Lock the Hips bone's on-screen height to where this measured seat puts it: the
        // silhouette contact is the truth (torso-only for the lying pose, so a kicking foot
        // cannot pick the body up), and following the bone keeps that truth forever instead of
        // at one frozen frame. rawHip = deskHip - currently applied offset; once the new
        // offset is reached the hip lands at rawHip + shift.
        float hipScreenY;
        if (TryGetHipScreenY(out hipScreenY))
        {
            hipLockY = (hipScreenY - applied) + shift;
            hipLockValid = true;
        }
        else
        {
            hipLockValid = false;
        }

        lastSeatPoseY = seat;
        lastContactY = contact;
        lastLowestY = lowest - applied;
        lastBakedMeshes = meshes;
        layAlignedForHeight = layout.PetSize.y;
        return Mathf.Abs(target - (seat + shift)) <= 1.5f;
    }

    /// <summary>Desktop Y of the Hips joint right now, including the offset currently applied.</summary>
    bool TryGetHipScreenY(out float y)
    {
        y = 0f;
        var layout = PetWindowLayout.Instance;
        var hip = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        Vector2 d;
        if (layout == null || hip == null || !layout.WorldToDesktop(hip.position, out d)) return false;
        y = d.y;
        return true;
    }

    /// <summary>
    /// Continuous Hips-height hold while laid. The clipped 20 s lying loop moves its shins,
    /// feet and head; keeping the pelvis at the calibrated screen height means the torso stays
    /// resting on the edge for the whole loop (no "rises a few seconds after laying down").
    /// Recomputed from the currently applied offset each frame, so it is a pure position
    /// correction with the layout's own easing, not an accumulating delta.
    /// </summary>
    void FollowLockedHips(PetWindowLayout layout)
    {
        if (!hipLockValid || layout == null) return;
        if (animator == null || animator.IsInTransition(0)) return;
        float hipScreenY;
        if (!TryGetHipScreenY(out hipScreenY)) return;
        float applied = layout.PoseOffsetAppliedPx;
        float err = hipLockY - hipScreenY;     // positive: hip is higher on screen -> push down
        if (Mathf.Abs(err) < 0.6f) return;
        layout.PoseOffsetPx = applied + err;
    }

    /// <summary>
    /// Seats the lying body on the bar. The clip is authored at standing hip height, so without
    /// this the character lies in mid-air above the bar - the problem the reference project's
    /// seat calibration exists to solve. Normally SeatNow has already finished the job; this is
    /// only a safety net for a frame in which the skinned meshes were not ready to bake.
    /// </summary>
    void AlignToBar(Vector2 petSize)
    {
        var layout = PetWindowLayout.Instance;
        if (layout == null) return;

        // A zoom or another avatar changes the body's size on screen without moving the bar, so
        // the seat has to be found again instead of keeping the old offset.
        if (Mathf.Abs(petSize.y - layAlignedForHeight) > 0.5f)
        {
            laySeated = false;
            layAlignedForHeight = petSize.y;
            layAlignAt = Time.unscaledTime + 0.05f;
            alignTries = 0;
        }
        if (laySeated || Time.unscaledTime < layAlignAt) return;
        if (!InWindowSitState()) return;

        float contact = 0f, lowest = 0f;
        int meshes = 0;
        if (!TryMeasureSeat(out contact, out lowest, out meshes)) return;

        // The camera already carries whatever offset is applied, so back it out to measure the
        // pose itself; otherwise a second pass would chase its own correction.
        float applied = layout.PoseOffsetAppliedPx;
        float seat = contact - applied;
        float target = SeatTargetY(layout);
        float shift = Mathf.Clamp(target - seat, -petSize.y, petSize.y*2f);
        layout.PoseOffsetPx = shift;

        float fallbackHipY;
        if (TryGetHipScreenY(out fallbackHipY))
        {
            hipLockY = (fallbackHipY - applied) + shift;
            hipLockValid = true;
        }

        alignTries++;
        lastSeatPoseY = seat;
        lastContactY = contact;
        lastLowestY = lowest - applied;
        lastBakedMeshes = meshes;

        bool done = Mathf.Abs(target - (seat + shift)) <= 1.5f ||
                    alignTries >= Mathf.Max(1, alignRetries);
        laySeated = done;
        layAlignAt = done ? float.PositiveInfinity : Time.unscaledTime + 0.4f;
    }

    /// <summary>
    /// Seat anchor of the CURRENT pose in desktop Y (Y down, larger = lower).
    ///
    /// Upright seated clips cannot be aligned by the silhouette's lowest wide row: hair, ribbons,
    /// skirt hem and swinging feet shift that row by ~90 px between clips while the part that
    /// actually rests on the ledge - the hips - stays within ~5 px. Diagnostics on this avatar
    /// showed rawHip = 1253..1258 px across six seated clips while rawSeat ranged 1217..1331 px,
    /// which is exactly why some clips sat too low and others floated high. For seated clips we
    /// therefore anchor every seated clip directly on the Hips bone - the same humanoid joint
    /// in every sitting motion - at a fixed height above the taskbar edge. No mesh baking and no
    /// per-clip values. The lying clip keeps the silhouette rule, which already seats it correctly.
    /// </summary>
    bool TryMeasureSeat(out float contactY, out float lowestY, out int meshesBaked)
    {
        if (IsSeatedLayIndex(activeLayIndex))
        {
            var layout = PetWindowLayout.Instance;
            var hip = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            Vector2 hd;
            if (layout != null && hip != null && layout.WorldToDesktop(hip.position, out hd))
            {
                contactY = hd.y;
                lowestY = hd.y;
                meshesBaked = 0;
                lastHipY = hd.y;
                lastContactY = contactY;
                lastLowestY = hd.y - layout.PoseOffsetAppliedPx;
                lastBakedMeshes = 0;
                lastWidest = 0f;
                lastNeed = 0f;
                lastSelectedWidth = 0f;
                lastSeatAnchor = "hips";
                return true;
            }
        }
        return TryMeasureContact(out contactY, out lowestY, out meshesBaked, true);
    }

    /// <summary>
    /// Desktop Y the current seat anchor must reach. For all upright seated clips the anchor IS
    /// the Hips bone, placed a fixed fraction of the pet's height above the taskbar edge; the
    /// lying clip keeps aligning its silhouette underside to layTargetY. One shared rule covers
    /// the entire seated playlist, including clips added by the user later.
    /// </summary>
    float SeatTargetY(PetWindowLayout layout)
    {
        if (IsSeatedLayIndex(activeLayIndex))
            return layBarTop - layout.PetSize.y * Mathf.Max(0f, sitHipAboveBarScale) - contactBiasPx;
        return layTargetY - contactBiasPx;
    }

    /// <summary>
    /// Seat of the CURRENT pose in desktop Y (Y down, larger = lower), measured from a baked
    /// (posed) copy of the skinned meshes.
    ///
    /// Neither cheaper probe works here. <see cref="Renderer.bounds"/> is the bind-pose box on
    /// this avatar - a lying pose still reports the standing box, so every alignment became a
    /// no-op (the diagnostic showed the identical 1364.9 for both poses). The lowest humanoid
    /// joint is not the seat either: on this Q-style rig the head is half the body and the hair
    /// hangs ~50 px below the lowest bone.
    ///
    /// What is measured is not the lowest VERTEX but the lowest WIDE ROW of the silhouette. That
    /// single rule reads a standing pose as the soles (shoes are wide), a lying pose as the hip /
    /// skirt underside, and skips the thin curl of hair or ribbon that reaches lower - which is
    /// exactly the distinction between "resting on the edge" and "hanging next to it".
    /// </summary>
    bool TryMeasureContact(out float contactY, out float lowestY, out int meshesBaked,
                           bool torsoOnly = false)
    {
        contactY = 0f;
        lowestY = 0f;
        meshesBaked = 0;
        var layout = PetWindowLayout.Instance;
        if (layout == null || animator == null) return false;
        var smrs = SkinnedMeshes();
        if (smrs.Length == 0) return false;
        if (bakeBuffer == null) bakeBuffer = new Mesh();

        silhouette.Clear();
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        for (int m = 0; m < smrs.Length; m++)
        {
            var smr = smrs[m];
            if (smr == null || !smr.enabled || smr.sharedMesh == null) continue;
            smr.BakeMesh(bakeBuffer, false);
            meshesBaked++;
            Vector3[] verts = bakeBuffer.vertices;
            Transform tr = smr.transform;
            // The lying pose rests on its torso/hip; swinging shins and feet must not define
            // the contact or the body lifts off the bar whenever they kick below it.
            bool[] legs = torsoOnly ? LegMaskFor(smrs, m, smr, verts.Length) : null;
            for (int i = 0; i < verts.Length; i++)
            {
                if (legs != null && legs[i]) continue;
                Vector2 d;
                if (!layout.WorldToDesktop(tr.TransformPoint(verts[i]), out d)) continue;
                silhouette.Add(d);
                if (d.y < minY) minY = d.y;
                if (d.y > maxY) maxY = d.y;
            }
        }
        if (meshesBaked == 0 || silhouette.Count == 0 || float.IsInfinity(minY)) return false;
        lowestY = maxY;

        int rows = Mathf.Max(1, Mathf.CeilToInt((maxY - minY) / RowPx) + 1);
        if (rowMinX == null || rowMinX.Length < rows)
        {
            rowMinX = new float[rows];
            rowMaxX = new float[rows];
            rowCount = new int[rows];
        }
        for (int r = 0; r < rows; r++)
        {
            rowMinX[r] = float.PositiveInfinity;
            rowMaxX[r] = float.NegativeInfinity;
            rowCount[r] = 0;
        }

        for (int i = 0; i < silhouette.Count; i++)
        {
            Vector2 d = silhouette[i];
            int r = Mathf.Clamp((int)((d.y - minY) / RowPx), 0, rows - 1);
            if (d.x < rowMinX[r]) rowMinX[r] = d.x;
            if (d.x > rowMaxX[r]) rowMaxX[r] = d.x;
            rowCount[r]++;
        }

        float widest = 0f;
        for (int r = 0; r < rows; r++)
            if (rowCount[r] > 0) widest = Mathf.Max(widest, rowMaxX[r] - rowMinX[r]);

        float need = Mathf.Max(Mathf.Max(0f, minContactWidthPx),
                               widest * Mathf.Clamp01(contactWidthFraction));
        lastWidest = widest;
        lastNeed = need;
        lastSelectedWidth = 0f;
        lastSeatAnchor = "silhouette";
        var hip = animator.GetBoneTransform(HumanBodyBones.Hips);
        Vector2 hd;
        lastHipY = hip != null && layout.WorldToDesktop(hip.position, out hd) ? hd.y : 0f;
        for (int r = rows - 1; r >= 0; r--)
        {
            if (rowCount[r] < 4) continue;
            float w = rowMaxX[r] - rowMinX[r];
            if (w < need) continue;
            lastSelectedWidth = w;
            contactY = minY + (r + 0.5f) * RowPx;
            return true;
        }
        // Nothing wide enough (a very thin avatar seen edge-on): the silhouette's bottom is the
        // only honest answer left.
        lastSelectedWidth = widest;
        contactY = maxY;
        return true;
    }

    /// <summary>
    /// Cached wrapper around <see cref="TryMeasureContact"/> for the per-frame probe. Measuring
    /// bakes every skinned mesh, so it runs a few times a second and only while a bar is close
    /// enough for the answer to matter; elsewhere the rectangle's own foot edge is returned.
    /// </summary>
    bool TryGetContact(Vector2 origin, float rectFootY, out float contactY)
    {
        // While laid the probe is pinned to the rectangle. The pose itself is a bad witness here:
        // the lay clip is authored at standing height, so for the first half second the lying body
        // legitimately sits ~50 px above the bar until the camera seats it - measuring it would
        // release the pose it just entered (observed as a flicker). The rectangle, on the other
        // hand, only moves when something actually carries the pet, which is the condition the
        // exit test is about.
        if (laid)
        {
            contactY = layProbeContactY + (rectFootY - layProbeRectFootY);
            return true;
        }

        // What was measured is the DISTANCE between the rectangle's foot edge and the body's seat,
        // and that distance belongs to the pose - so carry it along when the pet is carried
        // instead of baking on every move, which a drag would turn into a per-frame cost.
        contactY = haveProbeContact ? probeContactY + (origin.y - contactOriginY) : rectFootY;
        if (Time.unscaledTime < nextContactAt) return haveProbeContact;

        // Far from every bar the answer cannot change any decision, so the bake is skipped; the
        // diagnostic skips the skip so a parked test does not have to walk up to the bar first.
        if (!diag && !NearAnyBar(rectFootY, 160f))
        {
            nextContactAt = Time.unscaledTime + 0.5f;
            return haveProbeContact;
        }
        nextContactAt = Time.unscaledTime + 0.2f;

        float contact, lowest;
        int meshes;
        if (!TryMeasureContact(out contact, out lowest, out meshes)) return haveProbeContact;
        probeContactY = contact;
        contactOriginY = origin.y;
        haveProbeContact = true;
        lastContactY = contact;
        lastLowestY = lowest;
        lastBakedMeshes = meshes;
        contactY = contact;
        return true;
    }

    bool NearAnyBar(float desktopY, float within)
    {
        for (int i = 0; i < bars.Count; i++)
        {
            RECT b = bars[i];
            if (desktopY > b.Top - within && desktopY < b.Bottom + within) return true;
        }
        return false;
    }

    /// <summary>Skinned meshes of the visible avatar, cached until the animator changes.</summary>
    SkinnedMeshRenderer[] SkinnedMeshes()
    {
        if (skinned != null && skinnedOwner == animator) return skinned;
        skinnedOwner = animator;
        skinned = animator != null
            ? animator.GetComponentsInChildren<SkinnedMeshRenderer>()
            : new SkinnedMeshRenderer[0];
        // Different avatar/rig -> its meshes have their own bone weights.
        legMaskBuilt = false;
        legMasks = null;
        legMaskMeshes = null;
        return skinned;
    }

    /// <summary>
    /// Vertices whose dominant skin weight belongs to the leg chain (thigh, shin, foot, toes
    /// and anything parented below a thigh). Null when the avatar has no usable weights or no
    /// leg bones - callers then simply treat every vertex as body.
    /// </summary>
    bool[] LegMaskFor(SkinnedMeshRenderer[] smrs, int index, SkinnedMeshRenderer smr, int vertexCount)
    {
        if (smrs == null || index < 0 || index >= smrs.Length) return null;
        if (!legMaskBuilt || legMasks == null || legMaskMeshes == null ||
            legMasks.Length != smrs.Length)
        {
            legMaskBuilt = true;
            legMasks = new bool[smrs.Length][];
            legMaskMeshes = new Transform[smrs.Length];
            for (int i = 0; i < smrs.Length; i++)
                legMaskMeshes[i] = smrs[i] != null ? smrs[i].transform : null;
        }
        else if (legMaskMeshes[index] != (smr != null ? smr.transform : null))
        {
            legMasks[index] = null;
            legMaskMeshes[index] = smr != null ? smr.transform : null;
        }
        if (legMasks[index] != null && legMasks[index].Length == vertexCount)
            return legMasks[index];
        if (smr == null || smr.sharedMesh == null || smr.bones == null) return null;
        var legs = LegBones();
        if (legs == null || legs.Count == 0) return null;
        var bw = smr.sharedMesh.boneWeights;
        if (bw == null || bw.Length < vertexCount || smr.bones.Length == 0) return null;
        var mask = new bool[vertexCount];
        Transform[] bones = smr.bones;
        for (int i = 0; i < vertexCount; i++)
        {
            BoneWeight w = bw[i];
            float w0 = w.weight0, w1 = w.weight1, w2 = w.weight2, w3 = w.weight3;
            int bi;
            float best;
            if (w0 >= w1 && w0 >= w2 && w0 >= w3) { bi = w.boneIndex0; best = w0; }
            else if (w1 >= w2 && w1 >= w3) { bi = w.boneIndex1; best = w1; }
            else if (w2 >= w3) { bi = w.boneIndex2; best = w2; }
            else { bi = w.boneIndex3; best = w3; }
            if (best <= 0.0001f || bi < 0 || bi >= bones.Length) continue;
            Transform bone = bones[bi];
            if (bone != null && legs.Contains(bone)) mask[i] = true;
        }
        legMasks[index] = mask;
        return mask;
    }

    HashSet<Transform> LegBones()
    {
        if (legBones != null && legBonesOwner == animator && legBones.Count > 0) return legBones;
        legBonesOwner = animator;
        legBones = new HashSet<Transform>();
        if (animator == null || !animator.isHuman) return legBones;
        Transform[] roots =
        {
            animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
            animator.GetBoneTransform(HumanBodyBones.RightUpperLeg)
        };
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] == null) continue;
            var all = roots[i].GetComponentsInChildren<Transform>(true);
            for (int j = 0; j < all.Length; j++)
                if (all[j] != null) legBones.Add(all[j]);
        }
        return legBones;
    }

    /// <summary>Desktop Y of a humanoid bone with the current camera pose offset backed out, so
    /// values are comparable across clips regardless of the applied seat correction.</summary>
    float RawBoneY(HumanBodyBones bone, float applied)
    {
        var t = animator != null ? animator.GetBoneTransform(bone) : null;
        Vector2 d;
        if (t == null || PetWindowLayout.Instance == null ||
            !PetWindowLayout.Instance.WorldToDesktop(t.position, out d)) return float.NaN;
        return d.y - applied;
    }

    void Diag(Vector2 origin, Vector2 size, float footX, float footY, float band, bool touching)
    {
        if (Time.unscaledTime < nextDiagAt) return;
        nextDiagAt = Time.unscaledTime + 1f;

        string barsText = bars.Count == 0 ? "none" : "";
        for (int i = 0; i < bars.Count; i++)
        {
            RECT b = bars[i];
            barsText += "L" + b.Left + " T" + b.Top + " R" + b.Right + " B" + b.Bottom + " ";
        }
        var clips = animator.GetCurrentAnimatorClipInfo(0);
        string clip = clips.Length > 0 && clips[0].clip != null ? clips[0].clip.name : "none";
        string clipWeights = "";
        for (int i = 0; i < clips.Length; i++)
            clipWeights += (clips[i].clip != null ? clips[i].clip.name : "?") + ":" +
                           clips[i].weight.ToString("0.00") + " ";
        float diagApplied = PetWindowLayout.Instance != null ? PetWindowLayout.Instance.PoseOffsetAppliedPx : 0f;
        string bones = "hips=" + RawBoneY(HumanBodyBones.Hips, diagApplied).ToString("0.0") +
                       " spine=" + RawBoneY(HumanBodyBones.Spine, diagApplied).ToString("0.0") +
                       " chest=" + RawBoneY(HumanBodyBones.Chest, diagApplied).ToString("0.0") +
                       " head=" + RawBoneY(HumanBodyBones.Head, diagApplied).ToString("0.0") +
                       " lLeg=" + RawBoneY(HumanBodyBones.LeftUpperLeg, diagApplied).ToString("0.0") +
                       " rLeg=" + RawBoneY(HumanBodyBones.RightUpperLeg, diagApplied).ToString("0.0") +
                       " lFoot=" + RawBoneY(HumanBodyBones.LeftFoot, diagApplied).ToString("0.0") +
                       " rFoot=" + RawBoneY(HumanBodyBones.RightFoot, diagApplied).ToString("0.0") +
                       " layIdx=" + activeLayIndex;
        UnityEngine.Debug.Log("[TaskbarLay] bars=" + bars.Count + " [" + barsText + "] pet=" + origin + "+" + size +
                  " footX=" + footX.ToString("0.0") + " footY=" + footY.ToString("0.0") +
                  " band=" + band.ToString("0.0") + " touching=" + touching + " laid=" + laid +
                  " inWindowSit=" + animator.GetCurrentAnimatorStateInfo(0).IsName(windowSitState) +
                  " clip=" + clip + " [" + clipWeights + "] sitIndex=" +
                  (HasFloat(WindowSitIndexHash) ? animator.GetFloat(WindowSitIndexHash).ToString("0.00") : "-") +
                  " hardFallbacks=" + hardFallbacks +
                  " targetY=" + layTargetY.ToString("0.0") + " seated=" + laySeated +
                  " tries=" + alignTries +
                  " contact=" + lastContactY.ToString("0.0") + " seatPose=" + lastSeatPoseY.ToString("0.0") +
                  " lowest=" + lastLowestY.ToString("0.0") + " hipY=" + lastHipY.ToString("0.0") +
                  " widest=" + lastWidest.ToString("0.0") + " need=" + lastNeed.ToString("0.0") +
                  " rowW=" + lastSelectedWidth.ToString("0.0") + " anchor=" + lastSeatAnchor +
                  " bones=[" + bones + "] baked=" + lastBakedMeshes +
                  " poseOffset=" + (PetWindowLayout.Instance != null
                      ? PetWindowLayout.Instance.PoseOffsetAppliedPx.ToString("0.0") + "/" +
                        PetWindowLayout.Instance.PoseOffsetPx.ToString("0.0")
                      : "-"));

        if (!diag) return;

        // Staging for -taskbardiag only: walk the SEAT onto the bar's top edge, then take it away
        // again and park it just above the edge. The nudge repeats because the idle clip that
        // takes over after the spawn can stand a good 30 px higher than the pose the first
        // measurement saw - one placement is not enough to prove anything.
        if (!diagLifted)
        {
            if (bars.Count > 0 && size.y > 1f)
            {
                if (!diagParked) { diagParked = true; diagParkedAt = Time.unscaledTime; }
                RECT b = bars[0];
                if (!laid && Mathf.Abs(b.Top - footY) > 3f)
                {
                    PetWindowLayout.Instance.PetOrigin = new Vector2(
                        (b.Left + b.Right) * 0.5f - size.x * 0.5f,
                        origin.y + (b.Top - footY));
                }
                if (!diagStay && Time.unscaledTime - diagParkedAt >= 8f)
                {
                    diagLifted = true;
                    diagLiftedAt = Time.unscaledTime;
                    PetWindowLayout.Instance.PetOrigin =
                        PetWindowLayout.Instance.PetOrigin - new Vector2(0f, 400f);
                    UnityEngine.Debug.Log("[TaskbarLay] lifted pet away from the bar");
                }
            }
        }
        // Finally park the seat 35 px ABOVE the edge. The old 34 px tolerance laid the pet down
        // there, which is exactly what the user reported; the tighter band has to refuse it, and
        // the log line a second later is the proof.
        else if (!diagNearMiss && Time.unscaledTime - diagLiftedAt >= 2f && bars.Count > 0)
        {
            diagNearMiss = true;
            RECT b = bars[0];
            float target = b.Top - 35f;
            PetWindowLayout.Instance.PetOrigin = new Vector2(
                (b.Left + b.Right) * 0.5f - size.x * 0.5f,
                origin.y + (target - footY));
            UnityEngine.Debug.Log("[TaskbarLay] near-miss: seat -> " + target.ToString("0.0") +
                      " (barTop=" + b.Top + "), touching=" + touching + " laid=" + laid);
        }
    }

    void SetLaid(bool on, float contactY = 0f, float rectFootY = 0f)
    {
        laid = on;
        Active = on;
        var layout = PetWindowLayout.Instance;
        if (animator == null)
        {
            if (layout != null) { layout.PoseOffsetPx = 0f; layout.PoseRollDeg = 0f; }
            return;
        }

        if (on)
        {
            // A chat mood motion may be driving an override controller right now. Drop it
            // without letting it restore the Idle pose (which would flash the pet standing),
            // then put the lay state on the base controller immediately below.
            bool preemptedMotion = false;
            var motion = FindObjectOfType<EmotionMotionPlayer>();
            if (motion != null && motion.IsPlaying)
            {
                motion.CancelForBasePose();
                preemptedMotion = true;
            }
            // Pick one of the configured taskbar-lay motions (动作库 → 趴下) for this lay-down.
            activeLayIndex = PickLayAnimIndex();
            // When the roll lands on the KAWAII seated action, hand the pose over to the
            // rotating sit-loop playlist before the blend starts so the very first frame
            // already uses the chosen sit-loop clip (same seat offset as the built-in clip).
            SyncSitLoopPlaylist();
            // Negative camera roll renders the 3D character counter-clockwise; the overlay UI
            // stays upright. It eases with the same time constant as the seat, following the
            // lay blend instead of snapping at the doorstep. The seated clip is upright, so it
            // gets no roll.
            if (layout != null)
                layout.PoseRollDeg = IsSeatedLayIndex(activeLayIndex) ? 0f : -Mathf.Abs(layTiltCcwDeg);
            laidSince = Time.unscaledTime;
            laySeated = false;
            seatBlendActive = false;
            hipLockValid = false;
            alignTries = 0;
            lastWindowSitIndex = -1f;
            reseatHold = 0;
            postSettleChecks = 0;
            // The lying clip needs longer than the upright seated clips to finish its entry
            // motion smoothing before its silhouette can be measured reliably.
            postSettleCheckAt = Time.unscaledTime + (IsSeatedLayIndex(activeLayIndex) ? 0.4f : 0.9f);
            // Latch the geometry that triggered the pose: while laid, the rectangle's travel from
            // this point IS the probe (see TryGetContact).
            layProbeContactY = contactY;
            layProbeRectFootY = rectFootY;
            // Remember the height the seat was measured at, or the re-seat check would think the
            // character was just zoomed and pull the alignment forward.
            layAlignedForHeight = layout != null ? layout.PetSize.y : 0f;
            layAlignAt = Time.unscaledTime + Mathf.Max(0f, alignDelay);
            // The probe must reflect the new pose before the next decision.
            nextContactAt = 0f;

            // Let the controller's AnyState -> WindowSit blend PLAY: the body folds down over
            // ~0.25 s. While it blends, TrackSeat bakes the changing silhouette and re-seats the
            // body in the same frame, so it folds down ON the edge instead of lying in mid-air
            // and then sliding to the bar.
            // When a chat motion was preempted the controller was just swapped back (default
            // Intro state), so force the lay state in the same frame instead of showing a
            // standing pose until the fallback timer fires.
            if (preemptedMotion) ApplyLayState(true, true);
            else ApplyLayState(false);
        }
        else
        {
            animator.SetBool(IsWindowSitHash, false);
            if (HasBool(IsTaskbarSitHash)) animator.SetBool(IsTaskbarSitHash, false);
            SyncSitLoopPlaylist();
            laySeated = false;
            seatBlendActive = false;
            hipLockValid = false;
            alignTries = 0;
            lastWindowSitIndex = -1f;
            reseatHold = 0;
            postSettleChecks = 0;
            postSettleCheckAt = float.PositiveInfinity;
            layAlignAt = float.PositiveInfinity;
            if (layout != null) { layout.PoseOffsetPx = 0f; layout.PoseRollDeg = 0f; }
            // Throw the cached seat away: the pose is about to blend back to idle, and a
            // measurement taken during that blend reports a lying body for a standing pet - which
            // would look like "the pet lies down while its feet are still a hundred pixels up".
            haveProbeContact = false;
            nextContactAt = Time.unscaledTime + 0.35f;
        }
    }

    void ApplyLayState(bool allowHardEnter, bool immediate = false)
    {
        if (animator == null) return;
        if (HasFloat(WindowSitIndexHash))
            animator.SetFloat(WindowSitIndexHash, Mathf.Clamp(activeLayIndex, 0, 20));
        animator.SetBool(IsWindowSitHash, true);
        if (HasBool(IsTaskbarSitHash)) animator.SetBool(IsTaskbarSitHash, true);

        if (immediate)
        {
            // The shipped controller's AnyState -> WindowSit transition costs a 0.25 s blend and
            // its CrossFade is unreliable here, so entering by Play is the deterministic route.
            // Update(0f) makes the pose observable to BakeMesh in this same frame.
            animator.Play(windowSitState, 0, 0f);
            animator.Update(0f);
            return;
        }
        if (animator.GetCurrentAnimatorStateInfo(0).IsName(windowSitState)) return;

        // Normal path: the controller's AnyState -> WindowSit transition reacts to isWindowSit and
        // blends the pose in. The explicit Play is only the fallback for a controller without that
        // transition (CrossFade cannot be used: with this controller it waits forever for a
        // pending transition to settle and never lands).
        if (allowHardEnter)
        {
            hardFallbacks++;
            animator.Play(windowSitState, 0, 0f);
        }
    }

    AvatarAnimatorController sitLoopController;

    AvatarAnimatorController ResolveSitLoopController()
    {
        if (sitLoopController == null) sitLoopController = GetComponent<AvatarAnimatorController>();
        if (sitLoopController == null) sitLoopController = FindObjectOfType<AvatarAnimatorController>();
        return sitLoopController;
    }

    /// <summary>
    /// The seated KAWAII action (WindowSitIndex = sitLayAnimIndex) plays a rotating sit-loop
    /// playlist instead of its single built-in clip. Every rotated clip uses the same Hips-bone
    /// anchor rule (see <see cref="TryMeasureSeat"/> / <see cref="SeatTargetY"/>).
    /// </summary>
    void SyncSitLoopPlaylist()
    {
        var ctrl = ResolveSitLoopController();
        if (ctrl != null) ctrl.SetSitLoopActive(laid && IsSeatedLayIndex(activeLayIndex));
    }

    bool IsSeatedLayIndex(int index)
    {
        return index == Mathf.Clamp(sitLayAnimIndex, 0, 19);
    }

    /// <summary>
    /// Pick a WindowSitIndex for this lay-down: the two built-in clips (original lying pose and
    /// the KAWAII seated loop) with equal probability. They are no longer listed in 动作库.
    /// </summary>
    int PickLayAnimIndex()
    {
        if (diagForceLay >= 0) return diagForceLay;
        return UnityEngine.Random.value < 0.5f ? layAnimIndex : sitLayAnimIndex;
    }

    void ScanTaskbars()
    {
        bars.Clear();
        if (ownHwnd == IntPtr.Zero) ownHwnd = ResolveOwnHwnd();
        if (ownHwnd == IntPtr.Zero) return;
        EnumWindows(enumProc, IntPtr.Zero);
        if (bars.Count > 0)
        {
            lastBars.Clear();
            lastBars.AddRange(bars);
        }
        else if (lastBars.Count > 0)
        {
            bars.AddRange(lastBars);
        }
        // Windows 11 hides Shell_TrayWnd (and can change its rect) while Start, Search or a
        // taskbar flyout is open. On a multi-monitor setup the secondary tray stays visible,
        // so "bars.Count == 0" never triggers the cache above and the main monitor's bar vanishes
        // from the list -> the pet thinks its feet left the bar and stands up until the popup
        // closes. The monitor work area always excludes the docked taskbar even while the shell
        // popup is up, so derive the bar edge from rcMonitor - rcWork as a stable fallback.
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, enumMonitorsProc, IntPtr.Zero);
    }

    EnumMonitorsProc enumMonitorsProc;

    bool OnEnumMonitor(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData)
    {
        var info = new MONITORINFO();
        info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetMonitorInfo(hMonitor, ref info)) return true;
        RECT m = info.rcMonitor, w = info.rcWork;
        AddBarIfAbsent(m.Left, m.Top, m.Right, w.Top);       // bottom bar
        AddBarIfAbsent(m.Left, w.Bottom, m.Right, m.Bottom); // top bar
        AddBarIfAbsent(m.Left, m.Top, w.Left, m.Bottom);     // left bar
        AddBarIfAbsent(w.Right, m.Top, m.Right, m.Bottom);   // right bar
        return true;
    }

    void AddBarIfAbsent(int left, int top, int right, int bottom)
    {
        if (right - left < 40 || bottom - top < 4 || bottom - top > 200) return;
        // Deduplicate against an already enumerated real taskbar window on the same edge.
        foreach (var b in bars)
            if (Mathf.Abs(b.Left - left) <= 8 && Mathf.Abs(b.Right - right) <= 8 &&
                Mathf.Abs(b.Top - top) <= 8 && Mathf.Abs(b.Bottom - bottom) <= 8) return;
        bars.Add(new RECT { Left = left, Top = top, Right = right, Bottom = bottom });
    }

    readonly System.Text.StringBuilder className = new System.Text.StringBuilder(128);

    bool OnEnumWindow(IntPtr hWnd, IntPtr lParam)
    {
        if (hWnd == ownHwnd || !IsWindowVisible(hWnd) || !GetWindowRect(hWnd, out RECT r)) return true;
        className.Clear();
        GetClassName(hWnd, className, className.Capacity);
        // Shell_TrayWnd is the main taskbar; Shell_SecondaryTrayWnd covers every other monitor.
        if (Eq(className, "Shell_TrayWnd") || Eq(className, "Shell_SecondaryTrayWnd")) bars.Add(r);
        return true;
    }

    static bool Eq(System.Text.StringBuilder sb, string s)
    {
        if (sb.Length != s.Length) return false;
        for (int i = 0; i < s.Length; i++)
            if (sb[i] != s[i]) return false;
        return true;
    }

    void CacheParameters()
    {
        boolParams.Clear();
        floatParams.Clear();
        paramsCached = true;
        if (animator == null) return;
        var ps = animator.parameters;
        for (int i = 0; i < ps.Length; i++)
        {
            if (ps[i].type == AnimatorControllerParameterType.Bool) boolParams.Add(ps[i].nameHash);
            else if (ps[i].type == AnimatorControllerParameterType.Float) floatParams.Add(ps[i].nameHash);
        }
    }

    // Optional parameters (isDancing / isTaskbarSit / ...) may be absent in a given controller.
    bool HasBool(int hash)
    {
        if (!paramsCached) CacheParameters();
        return boolParams.Contains(hash);
    }

    bool HasFloat(int hash)
    {
        if (!paramsCached) CacheParameters();
        return floatParams.Contains(hash);
    }

    static IntPtr ResolveOwnHwnd()
    {
        IntPtr h = Process.GetCurrentProcess().MainWindowHandle;
        if (h != IntPtr.Zero) return h;
#if UNITY_STANDALONE_WIN
        return FindWindowW("UnityWndClass", null);
#else
        return IntPtr.Zero;
#endif
    }

#if UNITY_STANDALONE_WIN
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    delegate bool EnumMonitorsProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, EnumMonitorsProc lpfnEnum, IntPtr dwData);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);
#else
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    delegate bool EnumMonitorsProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    static bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, EnumMonitorsProc cb, IntPtr dwData) => false;
    static bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi) => false;
#endif
}
