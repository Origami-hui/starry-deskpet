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
    // Box anchored to the VISIBLE body's screen bounds (baked skinned meshes, refreshed at
    // 8 Hz), not to humanoid bones. On this Q-style VRM the Head bone sits at the neck base
    // and the Chest bone near the waist, so every bone-interpolated chest box landed on the
    // belly and missed the blue-box chest area entirely. Fractions are relative to the
    // visible body's screen rect: centre 29% down from the top, width 0.84×body, height
    // 0.32×body, with a soft fade near the edge. The head and legs stay outside the box.
    [Range(0.1f, 1.2f)] public float chestZoneWidthScale = 0.84f;
    [Range(0.1f, 1.2f)] public float chestZoneHeightScale = 0.32f;
    [Range(0.05f, 0.8f)] public float chestZoneCenterDown = 0.29f;
    [Range(0.05f, 0.5f)] public float chestZoneFade = 0.25f;   // soft fade near the box edge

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
    private SkinnedMeshRenderer[] bodyRenderers;
    private Mesh bodyBakeBuffer;
    private Rect visibleBodyRect;
    private bool visibleBodyRectValid;
    private float nextBodyRectAt;

    private float leftWeight, rightWeight;
    private Vector3 leftTarget, rightTarget;
    private bool targetValid;
    private float handHolderSweepAt;

    private AvatarAnimatorController dragState;
    private float dragStateRefreshAt;
    private static readonly bool reachDiag = PetLaunchArgs.Has("-reachdiag");
    private float nextReachDiagAt;
    private float nextReachTrigDiagAt;
    private int ikPassCalls;

    // Self-test hook: aim the reach without a real cursor.
    [System.NonSerialized] public bool useDebugMouse;
    [System.NonSerialized] public Vector2 debugMouse;

    // Read the OS cursor, not Input.mousePosition: the compact host window is click-through on
    // transparent pixels and stops receiving mouse moves as soon as the pointer leaves it, so
    // Unity's reading froze right where the reach zone lives (most visible on the side of the
    // pet parked against the screen edge, where the host's pad is cut off).
    private Vector2 MousePos { get { return useDebugMouse ? debugMouse : AvatarMouseTracking.ScreenCursor(mainCam); } }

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
        var skins = avatarAnimator.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var enabledSkins = new System.Collections.Generic.List<SkinnedMeshRenderer>(skins.Length);
        foreach (var r in skins)
        {
            if (r == null || !r.enabled) continue;
            renderers.Add(r);
            enabledSkins.Add(r);
        }
        bodyRenderers = enabledSkins.ToArray();
        visibleBodyRectValid = false;
        nextBodyRectAt = 0f;
    }

    void Update()
    {
        if (mainCam == null) mainCam = Camera.main;

        if (disableHandHolder) SweepHandHolder();

        Vector2 mouse = MousePos;
        Rect bodyRect;
        bool bodyOk = TryGetVisibleBodyRect(out bodyRect);
        if (reachDiag && Time.unscaledTime >= nextReachDiagAt)
        {
            nextReachDiagAt = Time.unscaledTime + 0.4f;
            Vector2 hs = ScreenPos(head), ps = ScreenPos(hips), ms = MousePos;
            Rect silDiag;
            bool silOk = TryGetSilhouette(out silDiag);
            Debug.Log("[ReachDiag] gate drag=" + IsBeingDragged() + " en=" + enableReach +
                      " valid=" + IsValid() + " state=" + IsInAllowedState() +
                      " cam=" + (mainCam != null) + " ikCalls=" + ikPassCalls +
                      " mouse=" + ms + " head=" + hs + " hips=" + ps +
                      " body=" + (bodyOk ? RectStr(bodyRect) : "none") +
                      " sil=" + (silOk ? RectStr(silDiag) : "none") +
                      " screen=" + Screen.width + "x" + Screen.height +
                      " weights=" + leftWeight.ToString("0.00") + "/" + rightWeight.ToString("0.00"));
        }

        if (IsBeingDragged() || !enableReach || !IsValid() || !IsInAllowedState() || mainCam == null || !bodyOk)
        {
            Relax();
            return;
        }

        // Chest box anchored to the VISIBLE body's screen bounds, not to humanoid bones:
        // on this Q-style VRM the Head bone sits at the neck base and the Chest bone near the
        // waist, so any bone-interpolated box landed on the belly and missed the drawn chest.
        Vector2 chestCenter = new Vector2(bodyRect.center.x, bodyRect.yMax - bodyRect.height * chestZoneCenterDown);
        Vector2 half = new Vector2(bodyRect.width * chestZoneWidthScale, bodyRect.height * chestZoneHeightScale) * 0.5f;
        Vector2 d = new Vector2(Mathf.Abs(mouse.x - chestCenter.x) / Mathf.Max(1f, half.x),
                                Mathf.Abs(mouse.y - chestCenter.y) / Mathf.Max(1f, half.y));
        float trigger = 1f - Mathf.InverseLerp(1f - chestZoneFade, 1f, Mathf.Max(d.x, d.y));

        if (reachDiag && Time.unscaledTime >= nextReachTrigDiagAt)
        {
            nextReachTrigDiagAt = Time.unscaledTime + 0.4f;
            Debug.Log("[ReachTrig] mouse=" + mouse + " chest=" + chestCenter + " half=" + half +
                      " d=" + d + " trig=" + trigger.ToString("0.00") + " body=" + RectStr(bodyRect));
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

        Vector3 target = ComputeTarget(mouse, chestCenter);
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
    /// Mouse point at the visible chest's depth, pulled inside the arm's reach and nudged
    /// toward the camera so the elbow never hyper-extends. Anchored at the same screen-space
    /// chest centre as the trigger box, not at the low Chest bone.
    /// </summary>
    Vector3 ComputeTarget(Vector2 mouse, Vector2 chestScreen)
    {
        Vector3 boneRef = chest != null ? chest.position : (head != null ? head.position : hips.position);
        float depth = mainCam.WorldToScreenPoint(boneRef).z;
        Vector3 anchor = mainCam.ScreenToWorldPoint(new Vector3(chestScreen.x, chestScreen.y, depth));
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

        // The visible chest can sit above the Head bone on a chibi rig, so allow headroom
        // above it instead of clamping the hand back down to the waist.
        if (hips != null && head != null)
            target.y = Mathf.Clamp(target.y, hips.position.y - 0.15f, head.position.y + 0.55f);

        return target;
    }

    private static float ArmLength(Transform upper, Transform lower, Transform hand)
    {
        if (upper == null || lower == null || hand == null) return 0f;
        return Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, hand.position);
    }

    void OnAnimatorIK(int layerIndex)
    {
        ikPassCalls++;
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

    /// <summary>
    /// Screen rect of the ACTUAL posed body, obtained by baking the skinned meshes and
    /// projecting their vertices through the camera (refreshed at 8 Hz). Unlike
    /// Renderer.bounds (bind-pose box) or humanoid bone positions, this follows the visible
    /// mesh in any pose, roll or zoom, so the chest box lands on the drawn chest.
    /// </summary>
    bool TryGetVisibleBodyRect(out Rect rect)
    {
        if (visibleBodyRectValid && Time.unscaledTime < nextBodyRectAt)
        {
            rect = visibleBodyRect;
            return true;
        }
        nextBodyRectAt = Time.unscaledTime + 0.12f;
        if (bodyRenderers == null || bodyRenderers.Length == 0) CacheRig();
        if (bodyRenderers == null || bodyRenderers.Length == 0 || mainCam == null)
            return TryGetSilhouette(out rect);

        if (bodyBakeBuffer == null) bodyBakeBuffer = new Mesh();
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        int baked = 0;
        for (int i = 0; i < bodyRenderers.Length; i++)
        {
            var smr = bodyRenderers[i];
            if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy || smr.sharedMesh == null) continue;
            smr.BakeMesh(bodyBakeBuffer, false);
            baked++;
            Vector3[] verts = bodyBakeBuffer.vertices;
            Transform tr = smr.transform;
            for (int v = 0; v < verts.Length; v++)
            {
                Vector3 sp = mainCam.WorldToScreenPoint(tr.TransformPoint(verts[v]));
                if (sp.z <= 0f) continue;
                if (sp.x < minX) minX = sp.x;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.y > maxY) maxY = sp.y;
            }
        }
        if (baked == 0 || maxX <= minX || maxY <= minY)
            return TryGetSilhouette(out rect);

        visibleBodyRect = new Rect(minX, minY, maxX - minX, maxY - minY);
        visibleBodyRectValid = true;
        rect = visibleBodyRect;
        return true;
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
