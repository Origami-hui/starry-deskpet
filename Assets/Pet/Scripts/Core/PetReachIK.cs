using UnityEngine;

/// <summary>
/// Cursor-proximity hand reach: when the pointer comes close to the character it lifts the
/// nearer arm and lets the hand follow the cursor, inside an envelope that the arm can
/// actually reach. Built on Animator IK because the base layer of the animator controller
/// has an IK pass, so it composes with the idle clips instead of replacing them.
///
/// The reference project (Mate Engine) only reacts when the cursor is right on a hand
/// (HandHolder, ~0.2 units). This uses the whole body silhouette plus a margin, which is the
/// "come closer and it reaches out" feel.
/// </summary>
[RequireComponent(typeof(Animator))]
public class PetReachIK : MonoBehaviour
{
    [Header("Binding")]
    public Animator avatarAnimator;
    public Camera mainCam;
    public bool enableReach = true;

    [Header("Trigger (screen space)")]
    // Chest-centred box, measured in units of the head→hips screen distance, so it scales
    // with the window / model size. Derived from the head and hips bones rather than the Chest
    // bone (which can sit lower than the visible chest on some VRM rigs). Defaults match the
    // marked chest rectangle on the screenshot: centre 44% down from head, width 0.80×ruler,
    // height 0.74×ruler. A silhouette-relative box is used as a second hit test so rigs whose
    // bones sit off the visible mesh still respond in the exact same screen area.
    [Range(0.1f, 1.2f)] public float chestZoneWidthScale = 0.80f;
    [Range(0.1f, 1.2f)] public float chestZoneHeightScale = 0.74f;
    [Range(0.1f, 0.9f)] public float chestZoneCenterDown = 0.44f;
    [Range(0.05f, 0.5f)] public float chestZoneFade = 0.15f;   // soft fade near the box edge

    [Header("Reach envelope")]
    [Range(0.3f, 1f)] public float armReach = 0.90f;        // fraction of the real arm length
    [Range(0f, 1f)] public float minReach = 0.32f;          // never fold the arm inside the chest
    public float forwardPush = 0.10f;                       // keep the hand in front of the body
    public float verticalOffset = 0.02f;
    public float followSpeed = 14f;

    [Header("Blend")]
    [Range(0f, 1f)] public float maxIKWeight = 1f;
    public float blendInTime = 0.20f;
    public float blendOutTime = 0.55f;
    public float elbowHintDistance = 0.18f;

    [Header("State filter")]
    // Blocklist instead of an allowlist: the pet has many valid idle/seated state names
    // (Idle, Head Pat, WindowSit, SitLoop, HoverReaction, ...), and an allowlist that misses
    // one of them silently disables hand reach altogether. Only poses that own the arms are
    // excluded - while the pet is carried the cursor sits right on its body, which would make
    // the hand chase the grab point for the whole drag.
    public string[] blockedStates = { "Drag", "Hide", "Hide Left", "Hide Right", "Dance", "BigScreenAlarm", "Sleeping" };

    [Header("Coexistence")]
    // HandHolder drives the same hands from a much smaller zone; two IK writers flicker.
    public bool disableHandHolder = true;

    private Transform leftHand, rightHand, leftLowerArm, rightLowerArm;
    private Transform leftUpperArm, rightUpperArm, chest, hips, head;
    private readonly System.Collections.Generic.List<Renderer> renderers = new System.Collections.Generic.List<Renderer>();

    private float leftWeight, rightWeight;
    private Vector3 leftTarget, rightTarget;
    private bool targetValid;
    private float handHolderSweepAt;

    private AvatarAnimatorController dragState;
    private float dragStateRefreshAt;

    // Self-test hook: aim the reach without a real cursor.
    [System.NonSerialized] public bool useDebugMouse;
    [System.NonSerialized] public Vector2 debugMouse;

    // Read the OS cursor, not Input.mousePosition: the compact host window is click-through on
    // transparent pixels and stops receiving mouse moves as soon as the pointer leaves it, so
    // Unity's reading froze right where the reach zone lives (most visible on the side of the
    // pet parked against the screen edge, where the host's pad is cut off).
    private Vector2 MousePos { get { return useDebugMouse ? debugMouse : AvatarMouseTracking.ScreenCursor(); } }

    public float LeftWeight { get { return leftWeight; } }
    public float RightWeight { get { return rightWeight; } }

    void Awake()
    {
        if (avatarAnimator == null) avatarAnimator = GetComponent<Animator>();
    }

    void Start()
    {
        if (mainCam == null) mainCam = Camera.main;
        CacheRig();
    }

    /// <summary>Re-read the skeleton; the VRM can be swapped at runtime.</summary>
    public void CacheRig()
    {
        if (avatarAnimator == null) avatarAnimator = GetComponent<Animator>();
        if (avatarAnimator == null || !avatarAnimator.isHuman)
        {
            leftHand = rightHand = null;
            return;
        }

        leftHand = avatarAnimator.GetBoneTransform(HumanBodyBones.LeftHand);
        rightHand = avatarAnimator.GetBoneTransform(HumanBodyBones.RightHand);
        leftLowerArm = avatarAnimator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        rightLowerArm = avatarAnimator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        leftUpperArm = avatarAnimator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        rightUpperArm = avatarAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        chest = avatarAnimator.GetBoneTransform(HumanBodyBones.Chest);
        if (chest == null) chest = avatarAnimator.GetBoneTransform(HumanBodyBones.Spine);
        hips = avatarAnimator.GetBoneTransform(HumanBodyBones.Hips);
        head = avatarAnimator.GetBoneTransform(HumanBodyBones.Head);

        renderers.Clear();
        foreach (var r in avatarAnimator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (r != null && r.enabled) renderers.Add(r);
    }

    void Update()
    {
        if (mainCam == null) mainCam = Camera.main;

        if (disableHandHolder) SweepHandHolder();

        if (IsBeingDragged() || !enableReach || !IsValid() || !IsInAllowedState() || mainCam == null)
        {
            Relax();
            return;
        }

        Vector2 headScreen = ScreenPos(head);
        Vector2 hipsScreen = ScreenPos(hips);
        if (headScreen.x < -9000f || hipsScreen.x < -9000f) { Relax(); return; }

        Vector2 mouse = MousePos;
        float ruler = Vector2.Distance(headScreen, hipsScreen);
        if (ruler <= 2f) { Relax(); return; }

        // Only the chest box triggers a reach: moving the cursor up to the head or down to
        // the legs must not lift the hand. Work with the head/hips interpolation rather than
        // the Chest bone, which sits near the waist on some VRM rigs.
        Vector2 chestCenter = Vector2.Lerp(headScreen, hipsScreen, chestZoneCenterDown);
        Vector2 half = new Vector2(chestZoneWidthScale, chestZoneHeightScale) * (0.5f * ruler);
        Vector2 d = new Vector2(Mathf.Abs(mouse.x - chestCenter.x) / Mathf.Max(1f, half.x),
                                Mathf.Abs(mouse.y - chestCenter.y) / Mathf.Max(1f, half.y));
        float trigger = 1f - Mathf.InverseLerp(1f - chestZoneFade, 1f, Mathf.Max(d.x, d.y));

        // Second hit test against the visible body silhouette: some rigs/projections put the
        // head/hips bones far enough from the mesh that the bone box misses the drawn chest.
        // The silhouette box is the same chest band (17%..42% down from the head, centre 50%).
        if (trigger <= 0.001f && TryGetSilhouette(out Rect sil))
        {
            Vector2 sc = new Vector2(sil.xMin + sil.width * 0.50f, sil.yMin + sil.height * 0.295f);
            Vector2 sh = new Vector2(sil.width * 0.47f, sil.height * 0.121f);
            Vector2 sd = new Vector2(Mathf.Abs(mouse.x - sc.x) / Mathf.Max(1f, sh.x),
                                     Mathf.Abs(mouse.y - sc.y) / Mathf.Max(1f, sh.y));
            trigger = 1f - Mathf.InverseLerp(1f - chestZoneFade, 1f, Mathf.Max(sd.x, sd.y));
        }
        if (trigger <= 0.001f)
        {
            Relax();
            return;
        }

        // The hand nearest to the cursor does the reaching.
        float dl = Vector2.Distance(mouse, ScreenPos(leftHand));
        float dr = Vector2.Distance(mouse, ScreenPos(rightHand));
        bool useLeft = dl <= dr;

        float wantLeft = useLeft ? trigger * maxIKWeight : 0f;
        float wantRight = useLeft ? 0f : trigger * maxIKWeight;

        leftWeight = Mathf.MoveTowards(leftWeight, wantLeft, StepTime(wantLeft, leftWeight, blendInTime, blendOutTime));
        rightWeight = Mathf.MoveTowards(rightWeight, wantRight, StepTime(wantRight, rightWeight, blendInTime, blendOutTime));

        Vector3 target = ComputeTarget(mouse);
        if (!targetValid)
        {
            leftTarget = rightTarget = target;
            targetValid = true;
        }
        leftTarget = Vector3.Lerp(leftTarget, target, Time.deltaTime * followSpeed);
        rightTarget = Vector3.Lerp(rightTarget, target, Time.deltaTime * followSpeed);
    }

    float StepTime(float want, float current, float inTime, float outTime)
    {
        float t = want > current ? Mathf.Max(0.01f, inTime) : Mathf.Max(0.01f, outTime);
        return Time.deltaTime / t;
    }

    void Relax()
    {
        targetValid = false;
        leftWeight = Mathf.MoveTowards(leftWeight, 0f, Time.deltaTime / Mathf.Max(0.01f, blendOutTime));
        rightWeight = Mathf.MoveTowards(rightWeight, 0f, Time.deltaTime / Mathf.Max(0.01f, blendOutTime));
    }

    /// <summary>
    /// Mouse point at the chest's depth, pulled inside the arm's reach, nudged toward the
    /// camera and kept between hips and head so the elbow never hyper-extends. Uses the same
    /// head→hips interpolated anchor as the trigger box (the Chest bone can sit near the waist).
    /// </summary>
    Vector3 ComputeTarget(Vector2 mouse)
    {
        Vector3 anchor = Vector3.Lerp(head.position, hips.position, chestZoneCenterDown);
        float depth = mainCam.WorldToScreenPoint(anchor).z;
        Vector3 world = mainCam.ScreenToWorldPoint(new Vector3(mouse.x, mouse.y, depth));
        Vector3 fromChest = world - anchor;
        if (fromChest.sqrMagnitude < 0.0001f) fromChest = avatarAnimator.transform.forward;

        float armLength = ArmLength(leftUpperArm, leftLowerArm, leftHand);
        if (armLength <= 0.01f) armLength = 0.55f;

        Vector3 dir = fromChest.normalized;
        float want = Mathf.Clamp(fromChest.magnitude, armLength * minReach, armLength * armReach);
        Vector3 target = anchor + dir * want;

        Vector3 toCamera = (mainCam.transform.position - anchor).normalized;
        target += toCamera * forwardPush;
        target.y += verticalOffset;

        if (hips != null && head != null)
            target.y = Mathf.Clamp(target.y, hips.position.y + 0.02f, head.position.y + 0.10f);

        return target;
    }

    private static float ArmLength(Transform upper, Transform lower, Transform hand)
    {
        if (upper == null || lower == null || hand == null) return 0f;
        return Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, hand.position);
    }

    void OnAnimatorIK(int layerIndex)
    {
        if (avatarAnimator == null) return;

        // Clear immediately rather than waiting for Relax's blend-out: a hand still pointing
        // at the grab point during a drag is exactly the awkward pose we want to avoid.
        if (IsBeingDragged() || !enableReach || !IsValid())
        {
            ClearWeights();
            return;
        }

        Apply(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, leftWeight, leftTarget, leftUpperArm, true);
        Apply(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, rightWeight, rightTarget, rightUpperArm, false);
    }

    void Apply(AvatarIKGoal goal, AvatarIKHint hint, float weight, Vector3 position, Transform shoulder, bool isLeft)
    {
        avatarAnimator.SetIKPositionWeight(goal, weight);
        avatarAnimator.SetIKRotationWeight(goal, weight);
        avatarAnimator.SetIKHintPositionWeight(hint, weight);
        if (weight <= 0.001f) return;

        avatarAnimator.SetIKPosition(goal, position);
        avatarAnimator.SetIKRotation(goal, Quaternion.LookRotation(avatarAnimator.transform.forward, avatarAnimator.transform.up));
        avatarAnimator.SetIKHintPosition(hint, ElbowHint(shoulder, position, isLeft));
    }

    Vector3 ElbowHint(Transform shoulder, Vector3 target, bool isLeft)
    {
        if (shoulder == null) return target;
        Vector3 toTarget = (target - shoulder.position).normalized;
        Vector3 bend = Vector3.Cross(toTarget, avatarAnimator.transform.up);
        if (bend.sqrMagnitude < 0.0001f) bend = avatarAnimator.transform.right;
        bend.Normalize();
        if (!isLeft) bend = -bend;
        // Elbows point down and slightly back, like a relaxed reach.
        return shoulder.position + bend * elbowHintDistance + avatarAnimator.transform.up * -0.05f;
    }

    void ClearWeights()
    {
        PetIKUtil.ClearHandIKWeights(avatarAnimator);
    }

    bool IsInAllowedState()
    {
        if (avatarAnimator == null || blockedStates == null || blockedStates.Length == 0) return true;
        var state = avatarAnimator.GetCurrentAnimatorStateInfo(0);
        for (int i = 0; i < blockedStates.Length; i++)
            if (!string.IsNullOrEmpty(blockedStates[i]) && state.IsName(blockedStates[i])) return false;
        return true;
    }

    /// <summary>
    /// The drag handle is the authority (it starts every carry); the animator flag is a
    /// fallback for a drag started elsewhere. Cached so we do not search the scene every frame.
    /// </summary>
    bool IsBeingDragged()
    {
        if (PetBodyDragHandle.IsDragActive) return true;

        if (dragState == null && Time.unscaledTime >= dragStateRefreshAt)
        {
            dragStateRefreshAt = Time.unscaledTime + 1f;
            dragState = FindObjectOfType<AvatarAnimatorController>();
        }
        return dragState != null && dragState.isDragging;
    }

    /// <summary>Screen rect of the visible body, narrowed to cancel the bind-pose overshoot.</summary>
    bool TryGetSilhouette(out Rect rect)
    {
        rect = new Rect();
        if (renderers.Count == 0) CacheRig();
        if (renderers.Count == 0 || mainCam == null) return false;

        Bounds bounds = default;
        bool any = false;
        for (int i = 0; i < renderers.Count; i++)
        {
            var r = renderers[i];
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (!any) { bounds = r.bounds; any = true; }
            else bounds.Encapsulate(r.bounds);
        }
        if (!any) return false;

        Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? bounds.min.x : bounds.max.x,
                (i & 2) == 0 ? bounds.min.y : bounds.max.y,
                (i & 4) == 0 ? bounds.min.z : bounds.max.z);
            Vector3 sp = mainCam.WorldToScreenPoint(corner);
            if (sp.z <= 0f) continue;
            min = Vector2.Min(min, sp);
            max = Vector2.Max(max, sp);
        }
        if (max.x <= min.x || max.y <= min.y) return false;

        float trim = (max.x - min.x) * 0.18f;   // the bind pose is wider than the current one
        rect = new Rect(min.x + trim, min.y, Mathf.Max(1f, max.x - min.x - trim * 2f), max.y - min.y);
        return true;
    }

    private static float DistanceToRect(Vector2 p, Rect r)
    {
        float dx = Mathf.Max(Mathf.Max(r.xMin - p.x, 0f), p.x - r.xMax);
        float dy = Mathf.Max(Mathf.Max(r.yMin - p.y, 0f), p.y - r.yMax);
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    Vector2 ScreenPos(Transform bone)
    {
        if (bone == null || mainCam == null) return new Vector2(-9999f, -9999f);
        Vector3 sp = mainCam.WorldToScreenPoint(bone.position);
        return sp.z <= 0f ? new Vector2(-9999f, -9999f) : new Vector2(sp.x, sp.y);
    }

    float HeadToHipsPixels()
    {
        if (head == null || hips == null || mainCam == null) return 0f;
        Vector3 a = mainCam.WorldToScreenPoint(head.position);
        Vector3 b = mainCam.WorldToScreenPoint(hips.position);
        if (a.z <= 0f || b.z <= 0f) return 0f;
        return Vector2.Distance(new Vector2(a.x, a.y), new Vector2(b.x, b.y));
    }

    /// <summary>HandHolder is injected with the model, so keep checking until it shows up.</summary>
    void SweepHandHolder()
    {
        if (Time.unscaledTime < handHolderSweepAt) return;
        handHolderSweepAt = Time.unscaledTime + 1f;
        foreach (var h in FindObjectsOfType<HandHolder>(true))
            if (h != null && h.enableHandHolding) h.enableHandHolding = false;
    }

    bool IsValid()
    {
        return avatarAnimator != null && avatarAnimator.isHuman &&
               leftHand != null && rightHand != null &&
               head != null && hips != null;
    }

    /// <summary>Debug helper for the self test.</summary>
    public string Describe()
    {
        string stateInfo = "?";
        if (avatarAnimator != null && avatarAnimator.isActiveAndEnabled)
        {
            var st = avatarAnimator.GetCurrentAnimatorStateInfo(0);
            stateInfo = st.shortNameHash + "(allowed=" + IsInAllowedState() +
                        " taskbar=" + PetTaskbarLay.Active + " cam=" + (mainCam != null) +
                        " layer=" + avatarAnimator.GetLayerName(0) + ")";
        }
        return "enabled=" + enableReach +
               " valid=" + IsValid() +
               " dragging=" + IsBeingDragged() +
               " state=" + stateInfo +
               " weight(L/R)=" + leftWeight.ToString("0.00") + "/" + rightWeight.ToString("0.00") +
               " rect=" + (TryGetSilhouette(out Rect r) ? RectStr(r) : "none");
    }

    private static string RectStr(Rect r)
    {
        return "(" + Mathf.RoundToInt(r.xMin) + "," + Mathf.RoundToInt(r.yMin) + "," +
               Mathf.RoundToInt(r.width) + "x" + Mathf.RoundToInt(r.height) + ")";
    }
}
