using UnityEngine;

/// <summary>
/// Edge hide: carrying the pet to the OUTER left or right edge of the desktop plays the
/// edge-cling clip (PET_HIDE_SHOW_LOOP_LEFT / PET_HIDE_SHOW_LOOP_RIGHT, wired as the animator's
/// Hide Left / Hide Right states through the HideLeft / HideRight bools), keeps the character
/// flush against that edge, then hides the pet window to the tray. Showing it again from the
/// tray steps it inwards so it does not immediately hide itself again.
///
/// With multiple monitors only the leftmost monitor's left edge and the rightmost monitor's
/// right edge count; inner borders between monitors are ignored.
///
/// The old implementation of this component moved the native window and snapped to window
/// rectangles. That belonged to the single-monitor window era; the host now covers the whole
/// virtual desktop and the character lives in a logical rectangle (PetWindowLayout), so the
/// edge test and the placement are both done in desktop pixels through the layout.
/// </summary>
public class AvatarHideHandler : MonoBehaviour
{
    [Tooltip("How close (desktop px) the character's silhouette has to come to the outer screen edge while being carried before it clings and hides. Sub-pixel on purpose: the edge should only catch a character that is dragged right up to the border.")]
    public float snapThresholdPx = 0.5f;

    [Tooltip("Fallback seconds used only when the Hide state's clip length cannot be read from the animator. Normally the full edge-cling clip plays before the pet is hidden.")]
    public float hideDelaySeconds = 2.0f;

    [Tooltip("How far (desktop px) the pet is moved inward when shown again from the tray, so the edge trigger does not fire again immediately. Generous because the cling pose sits further inward than the standing pose: the restore also has to undo that shift.")]
    public float restoreInsetPx = 170f;

    [Tooltip("How far (desktop px) the character's visible silhouette may hang past the screen edge while clinging. Positive = further out, negative = pulled back in. The cling pose is anchored by the silhouette itself, so this is the TOTAL overhang - no hidden pose compensation is added on top. Mirrors PetConfig.edgeAlignOffsetPx.")]
    public float alignOffsetPx = 0f;

    // Silhouette drift under this many desktop pixels is ignored while hanging on the edge,
    // so sub-pixel bound jitter cannot make the character tremble.
    private const float EdgeAlignDeadbandPx = 1.0f;

    // While the cling clip plays, most of the character hangs past the screen edge (the fixed
    // 180 px overhang leaves only a narrow sliver visible). Skeleton-capsule hit testing misses
    // clicks on that sliver far too often, so the visible strip gets a small grab tolerance
    // around the silhouette - enough to reliably start a drag that cancels the hide, still far
    // narrower than the host window so the desktop stays clickable.
    private const float EdgeCatchPadPx = 48f;
    private static AvatarHideHandler instance;

    // How far (desktop px) the pet has to be carried AWAY from the edge during a drag before
    // the edge catch arms itself. A drag that starts inside the trigger zone (pet restored
    // from the tray, or launched at a saved edge position) must not re-cling until the user
    // has pulled it clear first.
    private const float RearmClearancePx = 24f;

    private enum Side { None, Left, Right }

    private Animator animator;
    private AvatarAnimatorController controller;
    private PetBodyDragHandle dragHandle;

    private readonly int hideLeftHash = Animator.StringToHash("HideLeft");
    private readonly int hideRightHash = Animator.StringToHash("HideRight");
    private static readonly int hideLeftStateHash = Animator.StringToHash("Base Layer.Hide Left");
    private static readonly int hideRightStateHash = Animator.StringToHash("Base Layer.Hide Right");

    private Side side = Side.None;          // active cling sequence (window still visible)
    private Side hiddenSide = Side.None;    // side recorded when the window was hidden
    private bool hiddenByEdge;
    private bool restorePending;            // FinishHide already moved the origin inward
    private bool snapArmed;                 // drag has carried the pet clear of the edge
    // The drag that was already holding the pet when the edge caught it stays pinned: it is the
    // gesture that triggered the cling. A NEW drag while the cling/hide clip is playing means
    // the user changed their mind and must cancel the hide and hand the pet back to the pointer.
    private bool dragAtCatch;
    private float hideAt;
    private bool hideClockStarted;          // the Hide Left/Right state has been entered
    private float hideFallbackAt;           // start the fallback clock if the state never arrives
    private float hideClipLength;
    private Vector2 edgeOrigin;

    private float leftEdge, rightEdge;
    private bool edgesValid;
    private float nextEdgeCheckAt;
    private float nextSideLog;

    // Hips screen anchor captured at the instant the edge catch fires. The cling clip is
    // authored around a different root (RootT.x ~0.376 vs standing ~-0.32) and with a slight
    // body rotation, so the visible body slides inward once the clip blends in. Pinning the
    // hips back to this anchor cancels that slide exactly, regardless of the model's layer or
    // whether SkinnedMeshRenderer.bounds tracks the animation.
    private bool hipsAnchorValid;
    private float hipsAnchorDesktopX;

    // edgeOrigin is the BASE origin: the pose-compensated position before the user's extra
    // alignOffsetPx is added. The offset is applied as an absolute value each frame.
    private bool edgeBaseValid;
    private float appliedPushPx;

    void Start()
    {
        instance = this;
        // This component is injected onto the model by VRMLoader AFTER PetHUD.Start has
        // already called ApplyAlign(config.edgeAlignOffsetPx), so that call missed this
        // instance and the saved fine-tune stayed at the template's 0. Pull it here too.
        var bootCfg = PetConfig.Load();
        if (bootCfg != null) alignOffsetPx = bootCfg.edgeAlignOffsetPx;
        Bind();
        Debug.Log("[AvatarHideHandler] ready threshold=" + snapThresholdPx + "px delay=" + hideDelaySeconds +
                  "s offset=" + alignOffsetPx.ToString("0") + "px bound=" + (animator != null && controller != null && dragHandle != null));
    }

    void OnEnable()
    {
        PetVisibility.Shown += OnPetShown;
    }

    void OnDisable()
    {
        if (instance == this) instance = null;
        PetVisibility.Shown -= OnPetShown;
        ClearHideFlags();
        side = Side.None;
        hipsAnchorValid = false;
        edgeBaseValid = false;
        hideClockStarted = false;
        hiddenSide = Side.None;
        hiddenByEdge = false;
        restorePending = false;
        snapArmed = false;
        dragAtCatch = false;
    }

    private void Bind()
    {
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null) animator = FindObjectOfType<Animator>();
        if (controller == null) controller = GetComponent<AvatarAnimatorController>();
        if (controller == null) controller = FindObjectOfType<AvatarAnimatorController>();
        if (dragHandle == null) dragHandle = FindObjectOfType<PetBodyDragHandle>();
    }

    private float nextBindAt;

    void Update()
    {
        // P0 active-ragdoll drag keeps the edge detection live: carrying the pet to the outer
        // left/right edge must still cling and hide. StartEdge -> PinAt ends the ragdoll drag
        // (and finishes its recovery immediately in PinAt) so the Hide Left/Right clip can play.
        if (animator == null || controller == null || dragHandle == null)
        {
            // Runtime-injected avatar components may not exist yet on the first frames; poll
            // for them at 4 Hz instead of running three full-scene FindObjectOfType scans every frame.
            if (Time.unscaledTime < nextBindAt) return;
            nextBindAt = Time.unscaledTime + 0.25f;
            Bind();
            if (animator == null || controller == null || dragHandle == null) return;
        }

        // The window was shown again (tray toggle, or anything else calling PetVisibility).
        if (hiddenByEdge && PetVisibility.IsVisible)
        {
            OnPetShown();
            return;
        }

        if (side != Side.None)
        {
            // User takeover: a fresh drag while the cling/hide clip is playing cancels the
            // edge sequence. The drag that originally carried the pet into the edge is still
            // pinned (dragAtCatch), because that is the gesture which triggered the cling;
            // it must not cancel itself. Releasing that drag and pressing again starts a new
            // one, which is exactly the "I changed my mind" gesture we want to honour.
            if (!dragHandle.IsDragging)
                dragAtCatch = false;
            else if (!dragAtCatch)
            {
                CancelEdgeByDrag();
                return;
            }

            // Keep the character pinned while the clip plays, even if the pointer moves or is
            // released mid-animation.
            //
            // The cling clip is authored around its own root: compared with the standing pose
            // that triggered the hide, its body sits noticeably further inward (RootT.x ~0.376
            // vs ~-0.32, ~85 px on a 397 px tall pet). The old hips anchor sampled the hips on
            // the FIRST cling frame - before the clip had blended in - and then pushed the
            // origin outward to hold that stale anchor. That drift compensation (~85 px) was
            // ADDED to the user's alignOffsetPx (120 px), so the total overhang reached ~205 px,
            // wider than the silhouette itself (~162 px): on the right edge the character's
            // head disappeared completely while the left edge looked merely tight.
            //
            // Anchor the visible silhouette directly instead. "gap" is the distance from the
            // silhouette to the edge (positive = still inside, negative = hanging past it);
            // the target is exactly -alignOffsetPx on BOTH sides. The clip's root slide is
            // absorbed by the same feedback, with no hidden per-side compensation.
            var layout = PetWindowLayout.Instance;
            float lastGap = float.NaN;
            if (layout != null)
            {
                Vector2 baseOrigin = edgeOrigin;
                float correction = 0f;
                Rect reach;
                if (layout.TryGetPetDesktopRect(out reach))
                {
                    float gap = side == Side.Left ? reach.xMin - leftEdge : rightEdge - reach.xMax;
                    // Safety cap: never let a large offset push the whole character off-screen.
                    // 85% of the silhouette width keeps the tuned 120 px overhang effective
                    // (the silhouette is ~162 px wide; the old 60% cap clipped it to ~97 px)
                    // while a tiny pet still keeps a visible strip on screen.
                    float targetOverhang = ClampedOverhang(layout);
                    float err = gap + targetOverhang;
                    lastGap = gap;
                    if (Mathf.Abs(err) > EdgeAlignDeadbandPx)
                    {
                        // Silhouette bounds breathe a few pixels with the idle/cling motion, so
                        // converge smoothly instead of chasing every frame's bound jitter.
                        float step = Mathf.Clamp(err * 0.35f, -12f, 12f);
                        correction = side == Side.Left ? -step : step;
                    }
                }
                else if (animator != null && animator.isHuman)
                {
                    // Fallback for rigs whose renderers cannot be enumerated: hold the hips.
                    Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                    Vector2 hipsNow;
                    if (hips != null && layout.WorldToDesktop(hips.position, out hipsNow))
                    {
                        float pushNow = side == Side.Left ? -alignOffsetPx : alignOffsetPx;
                        if (!hipsAnchorValid)
                        {
                            hipsAnchorDesktopX = hipsNow.x - pushNow;
                            hipsAnchorValid = true;
                        }
                        float drift = hipsAnchorDesktopX - (hipsNow.x - pushNow);
                        lastGap = drift;
                        if (Mathf.Abs(drift) > EdgeAlignDeadbandPx) correction = drift;
                    }
                }

                if (Mathf.Abs(correction) > EdgeAlignDeadbandPx)
                    baseOrigin.x += correction;
                edgeOrigin = baseOrigin;
                edgeBaseValid = true;
                // The user's fine-tune is applied as an absolute value on top of the base
                // origin, so it never accumulates into edgeOrigin across frames.
                ApplyOffsetToLayout(layout);
            }
            if (dragHandle.IsDragging)
                dragHandle.PinAt(layout != null ? layout.PetOrigin : edgeOrigin);

            // Hide only after the whole cling clip has played once. The clip is authored as a
            // loop, so the library's default transition is short and a fixed 2 s timer used to
            // cut it off mid-gesture. Wait for the animator to actually enter Hide Left/Right,
            // then run for the state's own length. If the controller has no such state (custom
            // rigs), fall back to hideDelaySeconds.
            if (!hideClockStarted)
            {
                AnimatorStateInfo st = animator.GetCurrentAnimatorStateInfo(0);
                if (st.IsName("Hide Left") || st.IsName("Hide Right"))
                {
                    hideClockStarted = true;
                    hideClipLength = st.length > 0.05f ? st.length : Mathf.Max(0.05f, hideDelaySeconds);
                    hideAt = Time.unscaledTime + hideClipLength;
                    Debug.Log("[AvatarHideHandler] hide clip started state=" + st.IsName("Hide Left") +
                              " length=" + hideClipLength.ToString("0.00") + "s -> hide at +" + hideClipLength.ToString("0.00") + "s");
                }
                else if (Time.unscaledTime >= hideFallbackAt)
                {
                    hideClockStarted = true;
                    hideClipLength = Mathf.Max(0.05f, hideDelaySeconds);
                    hideAt = Time.unscaledTime + hideClipLength;
                    Debug.LogWarning("[AvatarHideHandler] Hide state not reached, fallback timer " + hideClipLength.ToString("0.00") + "s");
                }
            }

            if (Time.unscaledTime >= nextSideLog)
            {
                nextSideLog = Time.unscaledTime + 0.5f;
                Debug.Log("[AvatarHideHandler] clinging side=" + side + " t=" + Time.unscaledTime.ToString("0.00") +
                          (hideClockStarted ? " hideIn=" + (hideAt - Time.unscaledTime).ToString("0.00") + "s" : " hideIn=waiting-state") +
                          " dragging=" + dragHandle.IsDragging +
                          " edge=" + leftEdge.ToString("0") + "/" + rightEdge.ToString("0") +
                          " gap=" + (float.IsNaN(lastGap) ? "no-bounds" : lastGap.ToString("0.0")) +
                          " push=" + appliedPushPx.ToString("0.0") +
                          " originX=" + (layout != null ? layout.PetOrigin.x.ToString("0") : "-") +
                          "/" + edgeOrigin.x.ToString("0"));
            }

            if (hideClockStarted && Time.unscaledTime >= hideAt)
            {
                Debug.Log("[AvatarHideHandler] full hide clip finished (" + hideClipLength.ToString("0.00") + "s), hiding");
                FinishHide();
            }
            return;
        }

        if (hiddenByEdge) return;
        if (!dragHandle.IsDragging) { snapArmed = false; return; }
        var l = PetWindowLayout.Instance;
        if (l == null) return;

        if (!edgesValid || Time.unscaledTime >= nextEdgeCheckAt) RefreshEdges();
        if (!edgesValid) return;

        Rect visual;
        if (!l.TryGetPetDesktopRect(out visual))
        {
            Vector2 o = l.PetOrigin;
            Vector2 sz = l.PetSize;
            visual = new Rect(o.x, o.y, sz.x, sz.y);
        }

        float leftGap = visual.xMin - leftEdge;
        float rightGap = rightEdge - visual.xMax;
        float threshold = Mathf.Max(0f, snapThresholdPx);

        // Re-snap guard: the edge only catches a pet that is carried INTO it. If the drag
        // starts with the pet already inside the trigger zone, the user has to pull it clear
        // (more than RearmClearancePx away) before the catch is armed again - otherwise a
        // tiny nudge right after showing from the tray would immediately re-trigger the hide.
        if (!snapArmed)
        {
            if (Mathf.Min(leftGap, rightGap) > RearmClearancePx)
                snapArmed = true;
            else
                return;
        }

        if (leftGap <= threshold && leftGap <= rightGap)
            StartEdge(Side.Left, leftEdge - visual.xMin, l);
        else if (rightGap <= threshold)
            StartEdge(Side.Right, rightEdge - visual.xMax, l);
    }

    private void RefreshEdges()
    {
        nextEdgeCheckAt = Time.unscaledTime + 0.5f;
        var rects = PetMonitorInfo.Rects();
        if (rects.Count == 0) { edgesValid = false; return; }
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        for (int i = 0; i < rects.Count; i++)
        {
            min = Mathf.Min(min, rects[i].xMin);
            max = Mathf.Max(max, rects[i].xMax);
        }
        leftEdge = min;
        rightEdge = max;
        edgesValid = true;
    }

    private void StartEdge(Side which, float deltaX, PetWindowLayout layout)
    {
        Bind();
        Vector2 origin = layout.PetOrigin;
        origin.x += deltaX;
        edgeOrigin = origin;          // base origin, before the user's fine-tune
        edgeBaseValid = true;
        snapArmed = false;
        dragAtCatch = dragHandle != null && dragHandle.IsDragging;
        side = which;
        bool wasRagdoll = dragHandle != null && dragHandle.IsRagdollDragging;
        if (!wasRagdoll) ApplyOffsetToLayout(layout);
        if (dragHandle != null && dragHandle.IsDragging) dragHandle.PinAt(layout.PetOrigin);

        // PinAt ends the ragdoll drag and snaps the bones back to the narrow Idle pose, while
        // deltaX was measured on the stretched ragdoll silhouette. Re-seat the Origin against
        // the Idle silhouette with the SAME overhang the Update() feedback loop targets, so
        // the push is applied once (not stacked on top of deltaX + alignOffsetPx).
        if (wasRagdoll)
        {
            Rect idle;
            if (layout.TryGetPetDesktopRect(out idle))
            {
                float overhang = ClampedOverhang(layout);
                float gap = which == Side.Left ? idle.xMin - leftEdge : rightEdge - idle.xMax;
                float fix = -overhang - gap;
                Vector2 desiredOrigin = layout.PetOrigin;
                desiredOrigin.x += which == Side.Left ? fix : -fix;
                float push = which == Side.Left ? -overhang : overhang;
                edgeOrigin = desiredOrigin;
                edgeOrigin.x -= push;
                edgeBaseValid = true;
                ApplyOffsetToLayout(layout);
                if (dragHandle != null && dragHandle.IsDragging) dragHandle.PinAt(layout.PetOrigin);
            }
        }

        // The anchor is sampled on the first cling frame (Update) rather than here, so the
        // camera has caught up with the reposition above before the hips reading is taken.
        hipsAnchorValid = false;

        if (animator != null)
        {
            // PinAt -> EndDragging sets isDragging=false, so even if we force Play(Drag) the
            // Drag state's isDragging==false transition kicks it back to Idle on the very next
            // frame - before the Drag -> Hide Left/Right transition can fire. That is why the
            // ragdoll path kept falling into the 2 s fallback while the narrow Idle pose was
            // pushed almost entirely off-screen. Jump straight into the Hide state instead:
            // it is the exact same state/clip the non-ragdoll path transitions into, and its
            // only exit is HideLeft/HideRight == false, so the bools below keep it playing.
            if (wasRagdoll)
                animator.Play(which == Side.Left ? hideLeftStateHash : hideRightStateHash, 0, 0f);
            animator.SetBool(hideLeftHash, which == Side.Left);
            animator.SetBool(hideRightHash, which == Side.Right);
        }
        hideClockStarted = false;
        hideClipLength = 0f;
        hideAt = float.MaxValue;
        hideFallbackAt = Time.unscaledTime + 2.0f;
        Debug.Log("[AvatarHideHandler] edge touch side=" + which + " base=" + origin +
                  " final=" + layout.PetOrigin + " push=" + appliedPushPx.ToString("0.0") +
                  " -> playing Hide " + which + " until its clip finishes" +
                  " hipsAnchor=pending");
    }

    /// <summary>
    /// A new drag interrupts the cling/hide sequence: stop the hide animation, leave the pet
    /// where the user grabbed it (no positional jump) and let the drag handle follow the pointer
    /// again. The animator's Hide Left/Right bools are cleared so the controller blends back to
    /// the normal carried pose; PetDragBridge already reports isDragging from the live handle.
    /// </summary>
    private void CancelEdgeByDrag()
    {
        Side which = side;
        Debug.Log("[AvatarHideHandler] drag interrupted edge animation side=" + which +
                  " -> resume drag, hide cancelled");
        side = Side.None;
        hipsAnchorValid = false;
        edgeBaseValid = false;
        appliedPushPx = 0f;
        hideClockStarted = false;
        hideClipLength = 0f;
        hideAt = float.MaxValue;
        hideFallbackAt = 0f;
        hiddenByEdge = false;
        hiddenSide = Side.None;
        restorePending = false;
        dragAtCatch = false;
        // Do not re-catch the same gesture: the user has to pull away from the edge first.
        snapArmed = false;
        ClearHideFlags();
        if (dragHandle != null) dragHandle.ResumeFromPin();
    }

    private void FinishHide()
    {
        Side which = side;
        side = Side.None;
        hipsAnchorValid = false;
        edgeBaseValid = false;
        appliedPushPx = 0f;
        hideClockStarted = false;
        dragAtCatch = false;
        hiddenSide = which;
        hiddenByEdge = true;
        restorePending = true;

        // Move the pet to its "shown again" spot right now, while it is still invisible:
        // the geometry keeper then persists the inward position instead of the clinging
        // one (which sits past the border because of the align offset). Otherwise the next
        // launch would start hugging the edge and any tiny drag would re-trigger the hide.
        var layout = PetWindowLayout.Instance;
        if (layout != null)
        {
            Vector2 restored = RestoredOrigin(layout, layout.PetOrigin, which);
            layout.PetOrigin = restored;
            Debug.Log("[AvatarHideHandler] restore point " + restored + " side=" + which +
                      " push=" + alignOffsetPx.ToString("0") + " (recorded before hiding)");
        }

        Debug.Log("[AvatarHideHandler] hide clip finished, hiding to tray side=" + which);
        if (dragHandle != null) dragHandle.CancelDrag();
        PetVisibility.SetVisible(false);
        Debug.Log("[AvatarHideHandler] hidden to tray at " + which + " edge visible=" + PetVisibility.IsVisible);
    }

    /// <summary>
    /// Where the pet sits when shown again from the tray: moved inward from the given
    /// (clinging) origin by restoreInsetPx. The user's align offset pushed the pet further
    /// towards the border, so it has to be added back too, otherwise the restored spot ends
    /// up almost on the trigger line and a small drag re-clings immediately.
    /// </summary>
    private Vector2 RestoredOrigin(PetWindowLayout layout, Vector2 from, Side which)
    {
        float inset = Mathf.Max(restoreInsetPx, layout.PetSize.x * 0.2f) + Mathf.Abs(alignOffsetPx);
        Vector2 origin = from;
        origin.x += which == Side.Left ? inset : -inset;
        return origin;
    }

    /// <summary>Raised by PetVisibility when the window becomes visible again.</summary>
    private void OnPetShown()
    {
        if (!hiddenByEdge && side == Side.None) return;
        bool alreadyRestored = restorePending;

        hiddenByEdge = false;
        restorePending = false;
        side = Side.None;
        hipsAnchorValid = false;
        edgeBaseValid = false;
        hideClockStarted = false;
        snapArmed = false;
        dragAtCatch = false;
        appliedPushPx = 0f;
        ClearHideFlags();
        if (dragHandle != null) dragHandle.CancelDrag();

        var layout = PetWindowLayout.Instance;
        if (layout != null && hiddenSide != Side.None && !alreadyRestored)
        {
            Vector2 origin = RestoredOrigin(layout, layout.PetOrigin, hiddenSide);
            layout.PetOrigin = origin;
            Debug.Log("[AvatarHideHandler] restored from " + hiddenSide + " edge, moved inward to " + origin);
        }
        hiddenSide = Side.None;
    }

    /// <summary>
    /// True while the pet is being held at an edge (real cling). The geometry keeper ignores
    /// positions during this window: they are transient pose-compensated positions past the
    /// border and must not become the saved resting spot.
    /// </summary>
    public bool IsEdgeBusy { get { return side != Side.None; } }

    /// <summary>True while any live edge-hide sequence is playing its cling clip.</summary>
    public static bool IsEdgeCatching { get { return instance != null && instance.side != Side.None; } }

    /// <summary>
    /// Desktop point (Win32 pixels, Y down) inside the visible grab tolerance around the
    /// clinging character. Used by click-through and the drag handle so the user can always
    /// interrupt the hide by grabbing the visible part of the pet, even when the skeleton
    /// capsules are entirely outside the screen because of the overhang.
    /// </summary>
    public static bool IsOverVisibleCatchArea(float desktopX, float desktopY)
    {
        var h = instance;
        if (h == null || h.side == Side.None) return false;
        var layout = PetWindowLayout.Instance;
        if (layout == null) return false;

        Rect r;
        if (!layout.TryGetPetDesktopRect(out r))
            r = new Rect(layout.PetOrigin.x, layout.PetOrigin.y, layout.PetSize.x, layout.PetSize.y);
        r = new Rect(r.xMin - EdgeCatchPadPx, r.yMin - EdgeCatchPadPx,
                     r.width + EdgeCatchPadPx * 2f, r.height + EdgeCatchPadPx * 2f);
        return r.Contains(new Vector2(desktopX, desktopY));
    }

    /// <summary>
    /// Applies the saved fine-tune offset. Positive pushes towards the active edge, negative
    /// pulls back in. Takes effect on the next frame without a restart.
    /// </summary>
    public void ApplyAlign(float offsetPx)
    {
        alignOffsetPx = offsetPx;
        if (side != Side.None && edgeBaseValid)
        {
            var layout = PetWindowLayout.Instance;
            if (layout != null) ApplyOffsetToLayout(layout);
        }
    }

    /// <summary>
    /// Writes the base origin plus the user's fine-tune to the layout. Positive always means
    /// "towards the border", so one slider works for both edges.
    /// </summary>
    private float ClampedOverhang(PetWindowLayout layout)
    {
        Rect r;
        float overhang = alignOffsetPx;
        if (layout != null && layout.TryGetPetDesktopRect(out r))
            overhang = Mathf.Clamp(alignOffsetPx, -80f, Mathf.Max(20f, r.width * 0.85f));
        return overhang;
    }

    private void ApplyOffsetToLayout(PetWindowLayout layout)
    {
        float overhang = ClampedOverhang(layout);
        float push = side == Side.Left ? -overhang : overhang;
        Vector2 desired = edgeOrigin;
        desired.x += push;
        // The hips anchor lives in base space and the frame loop subtracts the current push,
        // so it needs no adjustment here: the offset stays additive across slider changes.
        appliedPushPx = push;
        if ((layout.PetOrigin - desired).sqrMagnitude > 0.0001f)
            layout.PetOrigin = desired;
    }

    private void ClearHideFlags()
    {
        if (animator == null) return;
        animator.SetBool(hideLeftHash, false);
        animator.SetBool(hideRightHash, false);
    }
}
