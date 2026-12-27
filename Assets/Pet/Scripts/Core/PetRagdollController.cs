using System.Collections.Generic;
using UnityEngine;

/// <summary>Body region a pointer press landed on. Used for the drag feedback + debug HUD.</summary>
public enum PetBodyPart
{
    None,
    Head,
    Chest,
    Waist,
    LeftArm,
    LeftHand,
    RightArm,
    RightHand,
    LeftLeg,
    LeftFoot,
    RightLeg,
    RightFoot
}

public static class PetBodyPartUtil
{
    public static string DisplayName(PetBodyPart p)
    {
        switch (p)
        {
            case PetBodyPart.Head: return "头部";
            case PetBodyPart.Chest: return "胸部";
            case PetBodyPart.Waist: return "腰部";
            case PetBodyPart.LeftArm: return "左臂";
            case PetBodyPart.LeftHand: return "左手";
            case PetBodyPart.RightArm: return "右臂";
            case PetBodyPart.RightHand: return "右手";
            case PetBodyPart.LeftLeg: return "左腿";
            case PetBodyPart.LeftFoot: return "左脚";
            case PetBodyPart.RightLeg: return "右腿";
            case PetBodyPart.RightFoot: return "右脚";
            default: return "无";
        }
    }

    /// <summary>ASCII label for the OnGUI overlay (default IMGUI font has no CJK glyphs).</summary>
    public static string AsciiName(PetBodyPart p)
    {
        switch (p)
        {
            case PetBodyPart.Head: return "Head";
            case PetBodyPart.Chest: return "Chest";
            case PetBodyPart.Waist: return "Waist";
            case PetBodyPart.LeftArm: return "LeftArm";
            case PetBodyPart.LeftHand: return "LeftHand";
            case PetBodyPart.RightArm: return "RightArm";
            case PetBodyPart.RightHand: return "RightHand";
            case PetBodyPart.LeftLeg: return "LeftLeg";
            case PetBodyPart.LeftFoot: return "LeftFoot";
            case PetBodyPart.RightLeg: return "RightLeg";
            case PetBodyPart.RightFoot: return "RightFoot";
            default: return "None";
        }
    }
}

/// <summary>
/// P0 debug parameters for the drag ragdoll. Persisted in pet-config.json under "devRagdoll";
/// sliders in 设置 → 开发者选项 edit this live while dragging.
/// </summary>
[System.Serializable]
public class RagdollConfig
{
    /// <summary>Bumped when defaults/mechanics change so old saved tuning is reset once.
    /// Initialised to 0 on purpose: a legacy pet-config.json without this field must read as 0
    /// and be migrated (a non-zero initializer could mask the upgrade if JsonUtility skips it).</summary>
    public int tuneVersion = 0;
    public bool enabled = true;
    public bool showDebugOverlay = true;
    /// <summary>Joint drive angular frequency squared (rad^2/s^2); springs are scaled per body inertia.</summary>
    public float jointSpring = 220f;
    /// <summary>Grab pull gain (m/s^2 per metre of error); the resulting acceleration is capped.</summary>
    public float grabSpring = 650f;
    /// <summary>Grab velocity damping (1/s).</summary>
    public float grabDamping = 32f;
    /// <summary>Root followers spring (N/m, applied at the hips).</summary>
    public float rootSpring = 900f;
    /// <summary>Upright pose PD gain (1/s^2 per radian), torque capped.</summary>
    public float uprightSpring = 300f;
    public float gravityScale = 1f;
    public float floorFriction = 0.55f;
    /// <summary>Strength of the procedural alternating leg swing while dragging on the ground.</summary>
    public float stepStrength = 1f;
}

/// <summary>Process-wide snapshot of the P0 tuning values; the controller reads it every physics step.</summary>
public static class PetRagdollSettings
{
    public const int TuneVersion = 6;
    public const float DefaultJointSpring = 220f;
    public const float DefaultGrabSpring = 650f;
    public const float DefaultGrabDamping = 32f;
    public const float DefaultRootSpring = 900f;
    public const float DefaultUprightSpring = 300f;
    public const float DefaultGravityScale = 1f;
    public const float DefaultFloorFriction = 0.55f;
    public const float DefaultStepStrength = 1f;

    public static bool Enabled = true;
    public static bool ShowDebugOverlay = true;
    public static float JointSpring = DefaultJointSpring;
    public static float GrabSpring = DefaultGrabSpring;
    public static float GrabDamping = DefaultGrabDamping;
    public static float RootSpring = DefaultRootSpring;
    public static float UprightSpring = DefaultUprightSpring;
    public static float GravityScale = DefaultGravityScale;
    public static float FloorFriction = DefaultFloorFriction;
    public static float StepStrength = DefaultStepStrength;

    public static void Apply(RagdollConfig c)
    {
        if (c == null) return;
        Enabled = c.enabled;
        ShowDebugOverlay = c.showDebugOverlay;
        JointSpring = Mathf.Clamp(c.jointSpring, 10f, 1000f);
        GrabSpring = Mathf.Clamp(c.grabSpring, 20f, 3000f);
        GrabDamping = Mathf.Clamp(c.grabDamping, 0f, 200f);
        RootSpring = Mathf.Clamp(c.rootSpring, 0f, 3000f);
        UprightSpring = Mathf.Clamp(c.uprightSpring, 0f, 300f);
        GravityScale = Mathf.Clamp(c.gravityScale, 0f, 3f);
        FloorFriction = Mathf.Clamp(c.floorFriction, 0f, 1f);
        StepStrength = Mathf.Clamp(c.stepStrength, 0f, 2.5f);
    }

    public static void ResetToDefaults(RagdollConfig c)
    {
        if (c == null) return;
        c.tuneVersion = TuneVersion;
        c.enabled = true;
        c.showDebugOverlay = true;
        c.jointSpring = DefaultJointSpring;
        c.grabSpring = DefaultGrabSpring;
        c.grabDamping = DefaultGrabDamping;
        c.rootSpring = DefaultRootSpring;
        c.uprightSpring = DefaultUprightSpring;
        c.gravityScale = DefaultGravityScale;
        c.floorFriction = DefaultFloorFriction;
        c.stepStrength = DefaultStepStrength;
        Apply(c);
    }
}

/// <summary>
/// P0 drag-time active ragdoll, tune v3.
///
/// Normal life is untouched: the Animator owns the character (Idle, taskbar lay, window sit...).
/// Only when a body drag starts, this component snapshots the current humanoid pose as PD
/// targets (ConfigurableJoint SlerpDrive), disables the Animator, puts Rigidbody/Collider/Joint
/// components on the humanoid bones and starts a small physics puppet.
///
/// Stability model (why it does not jelly / thrash any more):
///  - Every joint's angular spring/damper is scaled by that body's own rotational inertia
///    (m * lever^2), so all bones share the same natural frequency (~11-22 rad/s) and critical
///    damping instead of tiny bones getting near-zero stiffness and light limbs receiving huge
///    forces.
///  - The grabbed body is pulled with a mass-scaled, acceleration-clamped spring applied at its
///    centre of mass (no light-bone torque whip). The grabbed body's own joint stays firm
///    (hand/foot/head stay attached); only the parent joints (shoulder/elbow/hip/knee/neck)
///    become compliant so the limb swings as a chain toward the cursor.
///  - Whole-body weight is supported at the hips and the root spring carries the hips toward
///    cursor + initial grab offset, so the torso translates with the cursor without sagging or
///    flipping. The hips orientation is pose-locked to the snapshot (plus a small drag lean)
///    every physics step, so joint reactions or off-centre pulls can no longer flip the body.
///  - Airborne is detected from real foot clearance above the virtual floor. When the feet
///    leave the floor, limb joints are softened by airFactor so arms/legs dangle under gravity
///    while the torso stays upright. The virtual floor itself never moves.
///  - Walking on the ground drives the leg/arm joints through targetRotation offsets (PD pose
///    targets), instead of raw torque kicks, so no limb thrashing.
///
/// World re-basing: the scene model stays where it is (the camera + host window follow
/// PetOrigin). Every displayed frame the hips displacement in physics space is converted into
/// a PetOrigin delta and subtracted from every rigidbody, so motion transfers to the window.
/// </summary>
public class PetRagdollController : MonoBehaviour
{
    public static bool Active { get { return activeInstance != null && activeInstance._active; } }
    public static PetRagdollController ActiveInstance { get { return activeInstance; } }
    /// <summary>One-line status for the developer settings card (last drag or current grab).</summary>
    public static string LastStatus = "未拖动（开启后按住角色任意部位拖动）";
    private static PetRagdollController activeInstance;

    private class Body
    {
        public HumanBodyBones type;
        public Transform bone;
        public Rigidbody rb;
        public Collider col;
        public ConfigurableJoint joint;
        public Body parent;
        public float mass;
        public float radius;
        public float length;
        public float inertia;       // estimated rotational inertia about own centre (kg m^2)
        public float jointInertia;  // effective inertia of this bone + descendants about the joint
        public float baseDrive = 1f; // anatomy-based relative stiffness
        public float grabMul = 1f;   // per-drag grab multiplier (set once in BuildRagdoll)
        public float airFactor = 1f; // relative stiffness while airborne
        public Quaternion initWorldRot;
    }

    private readonly List<Body> _bodies = new List<Body>();
    private readonly List<Collider> _colliders = new List<Collider>();
    private readonly List<Collider> _preexistingColliders = new List<Collider>();
    private readonly List<Component> _tempComponents = new List<Component>();
    private readonly List<GameObject> _tempObjects = new List<GameObject>();

    private bool _active;
    private Animator _rig;
    private Camera _cam;
    private PetWindowLayout _layout;
    private Rigidbody _hipsRb;
    private Rigidbody _grabRb;
    private Vector3 _grabLocalPoint;
    private float _grabPlaneDepth;
    private Vector3 _rootOffset;
    private Quaternion _rootTargetRot;
    private Quaternion _desiredHipsRot;
    private Vector3 _lastTickAnchor;
    private Vector3 _startHipsPos;
    private float _prevFixedDelta;
    private bool _fixedDeltaChanged;
    private PhysicMaterial _floorMat;
    private Transform _floorTf;
    private Vector3 _floor0;
    private float _floorSurfaceY;
    private float _totalMass;
    private float _forceScale = 1f;
    private float _ruler;
    private PetBodyPart _part;
    private string _partBoneLabel = "";
    private float _startTime;
    private Vector2 _startPetOrigin;
    private Vector2 _lastCursor;
    private float _lastGrabError;
    private float _tiltDeg;
    private GUIStyle _overlayStyle;
    private bool _exploded;

    // Drag-walk / airborne state (air updated in FixedUpdate from foot clearance).
    private float _worldPerPixel = 0.002f;
    private Vector3 _stageVel;          // smoothed host travel speed in stage-world units/s
    private float _airBlend;            // 0 = feet on floor, 1 = lifted clear
    private float _walkPhase;
    private float _walkBlend;
    private bool _poseUpright;

    private const float FixedStep = 0.01f;      // 100 Hz physics while dragging
    private const float GrabMaxAccel = 45f;     // clamp on grab spring acceleration (m/s^2)
    private const float RootMaxForceBase = 1500f;
    private const float WalkUpperLegAmp = 0.42f;
    private const float WalkKneeAmp = 0.55f;
    private const float WalkArmAmp = 0.26f;
    private const float WalkLeanAmp = 0.13f;

    /// <summary>Lazily attach the controller to the object that owns the Animator.</summary>
    public static PetRagdollController Ensure(Animator rig)
    {
        if (rig == null) return null;
        var c = rig.GetComponent<PetRagdollController>();
        if (c == null) c = rig.gameObject.AddComponent<PetRagdollController>();
        return c;
    }

    public bool IsActive { get { return _active; } }
    public PetBodyPart GrabbedPart { get { return _part; } }
    public string GrabbedBoneLabel { get { return _partBoneLabel; } }
    public float LastGrabError { get { return _lastGrabError; } }
    public float AirBlend { get { return _airBlend; } }
    public float WalkBlend { get { return _walkBlend; } }
    public float LiftWorld { get { return 0f; } }

    // ---- lifecycle -----------------------------------------------------------------------

    public bool Begin(Animator rig, Camera cam, PetWindowLayout layout, PetBodyPart part,
        Transform grabBone, Vector3 grabWorldPoint, Vector2 cursorPx, out string error)
    {
        error = "";
        if (activeInstance != null && activeInstance != this && activeInstance._active)
            activeInstance.Abort();
        if (_active) Abort();
        if (rig == null || cam == null) { error = "缺少 Animator 或相机"; return false; }
        if (!rig.isHuman)
        {
            error = "模型不是 Humanoid，无法创建布娃娃";
            return false;
        }
        var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        var head = rig.GetBoneTransform(HumanBodyBones.Head);
        if (hips == null || head == null)
        {
            error = "缺少 Hips/Head 骨骼";
            return false;
        }

        _rig = rig;
        _cam = cam;
        _layout = layout;
        _part = part;
        _partBoneLabel = "";
        _lastGrabError = 0f;
        _tiltDeg = 0f;
        _lastCursor = cursorPx;
        _startTime = Time.unscaledTime;
        _startPetOrigin = layout != null ? layout.PetOrigin : Vector2.zero;
        _exploded = false;
        _stageVel = Vector3.zero;
        _airBlend = 0f;
        _walkPhase = 0f;
        _walkBlend = 0f;
        _poseUpright = true;
        float camH = cam.pixelHeight > 0 ? cam.pixelHeight : Mathf.Max(1, Screen.height);
        _worldPerPixel = 2f * cam.orthographicSize / Mathf.Max(1f, camH);

        // Drop an emotion-motion override so the rig comes back to the normal controller after
        // the drag instead of restoring a stale dance clip on top of Idle.
        var motion = GetComponent<EmotionMotionPlayer>();
        if (motion == null) motion = FindObjectOfType<EmotionMotionPlayer>();
        if (motion != null && motion.IsPlaying) motion.CancelForBasePose();

        // Self-heal: a previous interrupted drag may have left joint/rigidbody/collider
        // components on the bones. Clear them before measuring pre-existing colliders.
        if (rig != null) PurgeLeftoverPhysics(rig);

        // Collect pre-existing colliders before adding any: the baked model's oversized
        // root BoxCollider must not fight the ragdoll limbs.
        _preexistingColliders.Clear();
        var all = FindObjectsOfType<Collider>();
        for (int i = 0; i < all.Length; i++)
            if (all[i] != null) _preexistingColliders.Add(all[i]);

        activeInstance = this;
        _active = true;
        rig.enabled = false;

        bool ok;
        try
        {
            ok = BuildRagdoll(part, grabBone, grabWorldPoint, cursorPx, out error);
        }
        catch (System.Exception ex)
        {
            error = "布娃娃构建异常: " + ex.Message;
            Debug.LogException(ex);
            ok = false;
        }
        if (!ok)
        {
            _active = false;
            if (activeInstance == this) activeInstance = null;
            CleanupRagdoll();
            if (rig != null) rig.enabled = true;
            return false;
        }

        _prevFixedDelta = Time.fixedDeltaTime;
        Time.fixedDeltaTime = FixedStep;
        _fixedDeltaChanged = true;

        LastStatus = "拖动中：" + PetBodyPartUtil.DisplayName(part) + "（" +
                     PetBodyPartUtil.AsciiName(part) + " · " + _partBoneLabel + "）";
        Debug.Log("[RagdollDrag] begin part=" + PetBodyPartUtil.DisplayName(part) + " ascii=" +
                  PetBodyPartUtil.AsciiName(part) + " bone=" + _partBoneLabel +
                  " bodies=" + _bodies.Count + " ruler=" + _ruler.ToString("0.000") +
                  " mass=" + _totalMass.ToString("0.00") + " scale=" + _forceScale.ToString("0.00"));
        return true;
    }

    public void End()
    {
        if (!_active) return;
        float duration = Mathf.Max(0f, Time.unscaledTime - _startTime);
        float travel = _layout != null ? Vector2.Distance(_layout.PetOrigin, _startPetOrigin) : 0f;
        string summary = "上次：" + PetBodyPartUtil.DisplayName(_part) + "（" +
                         PetBodyPartUtil.AsciiName(_part) + " · " + _partBoneLabel + "）· " +
                         duration.ToString("0.0") + "s · 窗口位移 " + Mathf.RoundToInt(travel) + "px";
        LastStatus = summary;

        _active = false;
        if (activeInstance == this) activeInstance = null;

        var rig = _rig;
        CleanupRagdoll(true);

        if (rig != null)
        {
            var sway = rig.GetComponent<AvatarSwayController>();
            if (sway == null) sway = FindObjectOfType<AvatarSwayController>();
            if (sway != null) sway.ResetAfterRagdoll();
            rig.enabled = true;
            var ac = rig.GetComponent<AvatarAnimatorController>();
            if (ac == null) ac = FindObjectOfType<AvatarAnimatorController>();
            if (ac != null) ac.ReturnToIdleAfterRagdoll();
            else rig.Play("Base Layer.Idle", 0, 0f);
        }

        Debug.Log("[RagdollDrag] end " + summary + " exploded=" + _exploded);
        _rig = null;
        _cam = null;
        _layout = null;
    }

    public void Abort()
    {
        if (_active) End();
    }

    void OnDestroy()
    {
        if (_active)
        {
            _active = false;
            if (activeInstance == this) activeInstance = null;
            CleanupRagdoll(false);
        }
    }

    // ---- per-frame update called by PetBodyDragHandle -------------------------------------

    /// <summary>
    /// Move the host window by the hips' displacement since the previous frame's rebase and
    /// pull every rigidbody back, so the physics body stays in the same local world patch.
    /// </summary>
    public void Tick(Vector2 cursorPx)
    {
        if (!_active) return;
        _lastCursor = cursorPx;
        if (_hipsRb == null || _grabRb == null) return;

        float dt = Mathf.Min(0.05f, Mathf.Max(0.001f, Time.unscaledDeltaTime));

        Vector3 hipsNow = _hipsRb.position;
        Vector3 delta = hipsNow - _lastTickAnchor;
        Vector2 dd = Vector2.zero;
        if (delta.sqrMagnitude > 1e-12f && !float.IsNaN(delta.x) && !float.IsNaN(delta.y) && !float.IsNaN(delta.z))
        {
            if (_layout != null)
            {
                Vector2 oldDesk, newDesk;
                if (_layout.WorldToDesktop(_lastTickAnchor, out oldDesk) &&
                    _layout.WorldToDesktop(hipsNow, out newDesk))
                {
                    dd = newDesk - oldDesk;
                    if (dd.sqrMagnitude > 1e-8f) _layout.MovePetBy(dd);
                }
            }
            Rebase(delta);
        }
        _lastTickAnchor = _hipsRb.position;

        // Host travel speed in stage-world units: drives the alternating drag-walk gait.
        Vector3 travelWorld = new Vector3(dd.x * _worldPerPixel, -dd.y * _worldPerPixel, 0f);
        float vk = 1f - Mathf.Exp(-dt / 0.06f);
        _stageVel = Vector3.Lerp(_stageVel, travelWorld / dt, vk);

        // Runaway safety: if the solver ever blows up, end cleanly instead of leaving the pet
        // frozen mid-air.
        if (!_exploded)
        {
            float sq = _hipsRb.position.sqrMagnitude;
            float disp = Vector3.Distance(_hipsRb.position, _startHipsPos);
            if (float.IsNaN(disp) || disp > 4f * Mathf.Max(0.5f, _ruler * 8f) || sq > 400f)
            {
                _exploded = true;
                Debug.LogWarning("[RagdollDrag] instability detected, aborting drag. disp=" + disp +
                                 " pos=" + _hipsRb.position);
                End();
            }
        }
    }

    private void Rebase(Vector3 delta)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var rb = _bodies[i].rb;
            if (rb == null) continue;
            rb.position -= delta;
        }
    }

    // ---- physics --------------------------------------------------------------------------

    void FixedUpdate()
    {
        if (!_active || _hipsRb == null || _grabRb == null) return;

        // The virtual ground represents the desktop, not the host window: in stage space
        // (which is rebased to follow the window) the floor counter-travels by the total
        // window displacement, so lifting the pet really leaves the floor behind.
        if (_floorTf != null && _layout != null)
        {
            Vector2 od = _layout.PetOrigin - _startPetOrigin;
            _floorTf.position = new Vector3(_floor0.x - od.x * _worldPerPixel,
                _floor0.y + od.y * _worldPerPixel, _floor0.z);
            _floorSurfaceY = _floorTf.position.y + 0.06f;
        }

        UpdateWalkAndAir(FixedStep);
        ApplyJointSettings();

        if (_floorMat != null)
        {
            float f = PetRagdollSettings.FloorFriction;
            _floorMat.dynamicFriction = f;
            _floorMat.staticFriction = f;
        }

        Vector3 target = ComputeWorldTarget(_lastCursor);
        Vector3 grabPoint = _grabRb.position + _grabRb.rotation * _grabLocalPoint;
        _lastGrabError = Vector3.Distance(target, grabPoint);

        float gScale = PetRagdollSettings.GravityScale;
        if (gScale > 0.0001f)
        {
            Vector3 g = Vector3.down * (9.81f * gScale);
            for (int i = 0; i < _bodies.Count; i++)
            {
                var rb = _bodies[i].rb;
                if (rb != null) rb.AddForce(g * rb.mass, ForceMode.Force);
            }
            // Whole-body weight support at the hips (virtual hand carrying the puppet at the
            // hip line). The limbs still sag under gravity, but the root spring carries no
            // static load so the host window neither sags nor drifts.
            _hipsRb.AddForce(-g * _totalMass, ForceMode.Force);
        }

        // 1) Grabbed body: mass-scaled spring, acceleration-clamped, applied at its centre of
        //    mass so light limbs are pulled instead of torqued around their own small inertia.
        float gk = PetRagdollSettings.GrabSpring;
        float gc = PetRagdollSettings.GrabDamping;
        Vector3 grabVel = _grabRb.GetPointVelocity(grabPoint);
        Vector3 aGrab = (target - grabPoint) * gk - grabVel * gc;
        float maxGrabAccel = (_part == PetBodyPart.Chest || _part == PetBodyPart.Waist) ? 28f : GrabMaxAccel;
        aGrab = Vector3.ClampMagnitude(aGrab, maxGrabAccel);
        _grabRb.AddForce(aGrab * _grabRb.mass, ForceMode.Force);

        // 2) Root follower: brings the hips to cursor + initial grab offset with critical
        //    damping, so the whole body follows the cursor (and lifts when the cursor lifts).
        float rk = PetRagdollSettings.RootSpring * _forceScale;
        if (rk > 0.01f)
        {
            Vector3 rootTarget = target + _rootOffset;
            float rd = 2f * 0.9f * Mathf.Sqrt(rk * Mathf.Max(0.1f, _totalMass));
            Vector3 fRoot = (rootTarget - _hipsRb.position) * rk - _hipsRb.velocity * rd;
            fRoot = Vector3.ClampMagnitude(fRoot, RootMaxForceBase * _forceScale);
            _hipsRb.AddForce(fRoot, ForceMode.Force);
        }

        // 3) Upright pose lock: the hips rigidbody has FreezeRotation, so the pelvis can never
        //    be flipped by a pull regardless of where it is grabbed (the previous free-hips PD
        //    was overwhelmed by joint reactions on the tiny hips inertia and rotated 30-60 deg).
        //    We steer the locked orientation toward snapshot + small drag lean; torso joints
        //    still flex a little so the body reacts without ever falling over.
        float uk = PetRagdollSettings.UprightSpring;
        float lockAmount = Mathf.Clamp01(uk / 300f);
        if (lockAmount > 0.001f)
        {
            Quaternion nextRot = Quaternion.Slerp(_hipsRb.rotation, _desiredHipsRot, lockAmount);
            if (!float.IsNaN(nextRot.x) && !float.IsNaN(nextRot.y) && !float.IsNaN(nextRot.z) && !float.IsNaN(nextRot.w))
                _hipsRb.rotation = nextRot;
            _hipsRb.angularVelocity *= 1f - lockAmount;
        }
        _tiltDeg = Quaternion.Angle(_rootTargetRot, _hipsRb.rotation);

        // Velocity sanity clamps (keeps a wild flick from launching the model).
        for (int i = 0; i < _bodies.Count; i++)
        {
            var rb = _bodies[i].rb;
            if (rb == null) continue;
            Vector3 v = rb.velocity;
            if (v.sqrMagnitude > 64f) rb.velocity = v.normalized * 8f;
            Vector3 av = rb.angularVelocity;
            if (av.sqrMagnitude > 144f) rb.angularVelocity = av.normalized * 12f;
        }
    }

    /// <summary>
    /// Inertia-matched PD drives. Each joint gets spring = I_eff * omega^2 * factor and
    /// damping = 2*zeta*sqrt(omega^2 * factor) * I_eff, where I_eff is the effective inertia of
    /// the bone plus all descendants about the joint pivot. Stiff torso and light hands then
    /// share the same response frequency instead of the torso folding and the light limbs
    /// thrashing.
    /// </summary>
    void ApplyJointSettings()
    {
        float baseOmega2 = PetRagdollSettings.JointSpring;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.joint == null) continue;
            float factor = b.baseDrive * b.grabMul * Mathf.Lerp(1f, b.airFactor, _airBlend);
            float omega2 = baseOmega2 * Mathf.Max(0.02f, factor);
            float inertia = b.jointInertia > 0f ? b.jointInertia : b.inertia;
            float spring = inertia * omega2;
            float damper = 2f * 0.9f * Mathf.Sqrt(omega2) * inertia;
            float maxF = Mathf.Max(spring * 4f, inertia * 80f, 0.02f);
            var d = b.joint.slerpDrive;
            d.positionSpring = spring;
            d.positionDamper = damper;
            d.maximumForce = maxF;
            b.joint.slerpDrive = d;
        }
    }

    /// <summary>
    /// Airborne detection from real foot clearance + procedural drag-walk via joint target
    /// rotations (smooth PD pose targets, no raw torque kicks). Also computes the hips lean
    /// target used by the upright assist.
    /// </summary>
    private void UpdateWalkAndAir(float dt)
    {
        // ---- airborne: real clearance of the lowest foot above the virtual floor -----------
        float minFootY = float.PositiveInfinity;
        var lf = FindBody(HumanBodyBones.LeftFoot);
        var rf = FindBody(HumanBodyBones.RightFoot);
        if (lf != null && lf.bone != null) minFootY = Mathf.Min(minFootY, lf.bone.position.y - lf.radius);
        if (rf != null && rf.bone != null) minFootY = Mathf.Min(minFootY, rf.bone.position.y - rf.radius);
        if (float.IsInfinity(minFootY)) minFootY = _hipsRb != null ? _hipsRb.position.y - _ruler : _floorSurfaceY;
        float clearance = minFootY - _floorSurfaceY;
        float airTarget = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.015f, Mathf.Max(0.04f, _ruler * 0.30f), clearance));
        _airBlend = Mathf.MoveTowards(_airBlend, airTarget, dt * 4f);

        // ---- drag-walk ----------------------------------------------------------------------
        float speedH = Mathf.Abs(_stageVel.x);
        float strength = Mathf.Clamp(PetRagdollSettings.StepStrength, 0f, 2.5f);
        bool grounded = _airBlend < 0.35f;
        bool stepping = _poseUpright && grounded && speedH > 0.10f && strength > 0.01f;
        if (stepping)
        {
            float stride = Mathf.Max(0.08f, _ruler * 0.62f);
            float freq = Mathf.Clamp(speedH / (stride * 2.1f), 1.1f, 3.6f);
            _walkPhase += dt * freq * Mathf.PI * 2f;
            if (_walkPhase > Mathf.PI * 200f) _walkPhase -= Mathf.PI * 200f;
            _walkBlend = Mathf.MoveTowards(_walkBlend, 1f, dt * 5f);
        }
        else
        {
            _walkBlend = Mathf.MoveTowards(_walkBlend, 0f, dt * 4f);
        }

        // Reset all joint targets to the snapshot pose first.
        for (int i = 0; i < _bodies.Count; i++)
            if (_bodies[i].joint != null) _bodies[i].joint.targetRotation = Quaternion.identity;

        float blend = _walkBlend * strength;
        float dir = _stageVel.x >= 0f ? 1f : -1f;
        float speedScale = Mathf.Clamp01((speedH - 0.08f) / 0.45f);
        float intensity = blend * speedScale;
        bool grabLeftArm = _part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand;
        bool grabRightArm = _part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand;
        bool grabLeftLeg = _part == PetBodyPart.LeftLeg || _part == PetBodyPart.LeftFoot;
        bool grabRightLeg = _part == PetBodyPart.RightLeg || _part == PetBodyPart.RightFoot;

        if (intensity > 0.001f)
        {
            float ampU = WalkUpperLegAmp * intensity;
            float ampK = WalkKneeAmp * intensity;
            float ampA = WalkArmAmp * intensity;
            float phL = _walkPhase;
            float phR = _walkPhase + Mathf.PI;
            if (!grabLeftLeg)
            {
                SetJointWorldDelta(HumanBodyBones.LeftUpperLeg, Quaternion.AngleAxis(dir * Mathf.Sin(phL) * ampU, Vector3.forward));
                SetJointWorldDelta(HumanBodyBones.LeftLowerLeg, Quaternion.AngleAxis(-dir * Mathf.Max(0f, Mathf.Sin(phL)) * ampK, Vector3.forward));
            }
            if (!grabRightLeg)
            {
                SetJointWorldDelta(HumanBodyBones.RightUpperLeg, Quaternion.AngleAxis(dir * Mathf.Sin(phR) * ampU, Vector3.forward));
                SetJointWorldDelta(HumanBodyBones.RightLowerLeg, Quaternion.AngleAxis(-dir * Mathf.Max(0f, Mathf.Sin(phR)) * ampK, Vector3.forward));
            }
            // Opposite arm swing (left leg forward <-> right arm forward).
            if (!grabRightArm)
                SetJointWorldDelta(HumanBodyBones.RightUpperArm, Quaternion.AngleAxis(dir * Mathf.Sin(phL) * ampA, Vector3.forward));
            if (!grabLeftArm)
                SetJointWorldDelta(HumanBodyBones.LeftUpperArm, Quaternion.AngleAxis(-dir * Mathf.Sin(phL) * ampA, Vector3.forward));
        }

        // Hips lean into the drag direction while stepping (kept small).
        Quaternion lean = Quaternion.AngleAxis(-dir * WalkLeanAmp * intensity, Vector3.forward);
        _desiredHipsRot = lean * _rootTargetRot;

    }

    private void SetJointWorldDelta(HumanBodyBones type, Quaternion worldDelta)
    {
        var b = FindBody(type);
        if (b == null || b.joint == null) return;
        // targetRotation (relative to the joint's creation pose) expressed in the bone's local
        // frame so that the drive rotates the bone by worldDelta around the stage world axis.
        b.joint.targetRotation = Quaternion.Inverse(b.initWorldRot) * worldDelta * b.initWorldRot;
    }

    private Vector3 ComputeWorldTarget(Vector2 cursorPx)
    {
        Vector3 forward = _cam.transform.forward;
        Ray ray = _cam.ScreenPointToRay(new Vector3(cursorPx.x, cursorPx.y, 0f));
        Vector3 planePoint = _cam.transform.position + forward * _grabPlaneDepth;
        float t = Vector3.Dot(planePoint - ray.origin, forward);
        return ray.origin + forward * t;
    }

    // ---- ragdoll construction -------------------------------------------------------------

    private bool BuildRagdoll(PetBodyPart part, Transform grabBone, Vector3 grabWorldPoint,
        Vector2 cursorPx, out string error)
    {
        error = "";
        var hipsT = _rig.GetBoneTransform(HumanBodyBones.Hips);
        var headT = _rig.GetBoneTransform(HumanBodyBones.Head);
        _ruler = Mathf.Max(0.05f, Vector3.Distance(headT.position, hipsT.position));
        Transform lfT = _rig.GetBoneTransform(HumanBodyBones.LeftFoot);
        Transform rfT = _rig.GetBoneTransform(HumanBodyBones.RightFoot);
        float feetBelow = lfT != null && rfT != null
            ? hipsT.position.y - 0.5f * (lfT.position.y + rfT.position.y)
            : 0f;
        _poseUpright = Vector3.Dot((headT.position - hipsT.position).normalized, Vector3.up) > 0.5f &&
                       feetBelow > _ruler * 0.35f;
        float scale = Mathf.Clamp((_ruler / 0.273f) * (_ruler / 0.273f), 0.25f, 4f);
        _forceScale = scale;
        _totalMass = 0f;

        // Order matters: parent before child. baseDrive = anatomy stiffness factor; all joint
        // springs are multiplied by body inertia inside ApplyJointSettings.
        AddBody(HumanBodyBones.Hips, HumanBodyBones.Hips, HumanBodyBones.Spine, 3.2f, 1f, scale);
        AddBody(HumanBodyBones.Spine, HumanBodyBones.Hips, HumanBodyBones.Chest, 1.7f, 2.8f, scale);
        AddBody(HumanBodyBones.Chest, HumanBodyBones.Spine, HumanBodyBones.Neck, 2.5f, 2.4f, scale);
        AddBody(HumanBodyBones.Neck, HumanBodyBones.Chest, HumanBodyBones.Head, 0.35f, 3.8f, scale);
        AddBody(HumanBodyBones.Head, HumanBodyBones.Neck, HumanBodyBones.Head, 2.8f, 2.5f, scale);
        AddBody(HumanBodyBones.LeftUpperArm, HumanBodyBones.Chest, HumanBodyBones.LeftLowerArm, 0.5f, 1.7f, scale);
        AddBody(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftHand, 0.4f, 1.3f, scale);
        AddBody(HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, 0.3f, 1.2f, scale);
        AddBody(HumanBodyBones.RightUpperArm, HumanBodyBones.Chest, HumanBodyBones.RightLowerArm, 0.5f, 1.7f, scale);
        AddBody(HumanBodyBones.RightLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightHand, 0.4f, 1.3f, scale);
        AddBody(HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 0.3f, 1.2f, scale);
        AddBody(HumanBodyBones.LeftUpperLeg, HumanBodyBones.Hips, HumanBodyBones.LeftLowerLeg, 1.2f, 1.3f, scale);
        AddBody(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftFoot, 0.9f, 1.2f, scale);
        AddBody(HumanBodyBones.LeftFoot, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, 0.5f, 1.0f, scale);
        AddBody(HumanBodyBones.RightUpperLeg, HumanBodyBones.Hips, HumanBodyBones.RightLowerLeg, 1.2f, 1.3f, scale);
        AddBody(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightFoot, 0.9f, 1.2f, scale);
        AddBody(HumanBodyBones.RightFoot, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, 0.5f, 1.0f, scale);

        Body hipsBody = FindBody(HumanBodyBones.Hips);
        if (hipsBody == null || hipsBody.rb == null)
        {
            error = "无法创建 Hips 刚体";
            return false;
        }
        _hipsRb = hipsBody.rb;

        Body grab = null;
        Transform t = grabBone;
        while (t != null && grab == null)
        {
            for (int i = 0; i < _bodies.Count; i++)
                if (_bodies[i].bone == t) { grab = _bodies[i]; break; }
            if (grab == null) t = t.parent;
        }
        if (grab == null)
        {
            error = "抓取骨骼不在布娃娃内: " + (grabBone != null ? grabBone.name : "null");
            return false;
        }
        _grabRb = grab.rb;
        _partBoneLabel = grab.type.ToString() + "/" + grab.bone.name;

        ApplyGrabMultiplier(grab.type);
        ComputeJointInertias();

        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b == hipsBody || b.parent == null) continue;
            var joint = b.bone.gameObject.AddComponent<ConfigurableJoint>();
            _tempComponents.Add(joint);
            joint.connectedBody = b.parent.rb;
            joint.autoConfigureConnectedAnchor = false;
            joint.anchor = Vector3.zero;
            joint.connectedAnchor = b.parent.bone.InverseTransformPoint(b.bone.position);
            joint.axis = Vector3.right;
            joint.secondaryAxis = Vector3.up;
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Locked;
            joint.zMotion = ConfigurableJointMotion.Locked;
            joint.angularXMotion = ConfigurableJointMotion.Free;
            joint.angularYMotion = ConfigurableJointMotion.Free;
            joint.angularZMotion = ConfigurableJointMotion.Free;
            joint.rotationDriveMode = RotationDriveMode.Slerp;
            joint.targetRotation = Quaternion.identity;
            joint.enableCollision = false;
            joint.enablePreprocessing = false;
            joint.projectionMode = JointProjectionMode.None;
            b.joint = joint;
        }
        ApplyJointSettings();

        for (int i = 0; i < _colliders.Count; i++)
        {
            var ci = _colliders[i];
            if (ci == null) continue;
            for (int j = i + 1; j < _colliders.Count; j++)
                if (_colliders[j] != null) Physics.IgnoreCollision(ci, _colliders[j], true);
            for (int p = 0; p < _preexistingColliders.Count; p++)
                if (_preexistingColliders[p] != null) Physics.IgnoreCollision(ci, _preexistingColliders[p], true);
        }

        // Virtual floor at the lowest point of the starting pose. It stays fixed in stage space
        // (the rebase moves the body, not the floor), so lifting the cursor really lifts the
        // feet off the ground and lowering brings them back to the floor.
        float floorY = float.PositiveInfinity;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.bone != null) floorY = Mathf.Min(floorY, b.bone.position.y - b.radius);
        }
        if (float.IsInfinity(floorY)) floorY = hipsBody.bone.position.y - _ruler;
        _floorSurfaceY = floorY;

        _floorMat = new PhysicMaterial("PetRagdollFloorMat");
        _floorMat.dynamicFriction = PetRagdollSettings.FloorFriction;
        _floorMat.staticFriction = PetRagdollSettings.FloorFriction;
        _floorMat.bounciness = 0f;
        _floorMat.frictionCombine = PhysicMaterialCombine.Average;
        _floorMat.bounceCombine = PhysicMaterialCombine.Minimum;

        var floorGo = new GameObject("PetRagdollFloor");
        floorGo.transform.position = new Vector3(hipsBody.bone.position.x, floorY - 0.06f, hipsBody.bone.position.z);
        _floorTf = floorGo.transform;
        _floor0 = floorGo.transform.position;
        var floorBox = floorGo.AddComponent<BoxCollider>();
        floorBox.size = new Vector3(60f, 0.12f, 20f);
        floorBox.material = _floorMat;
        _tempObjects.Add(floorGo);
        _colliders.Add(floorBox);

        _grabPlaneDepth = Vector3.Dot(grabWorldPoint - _cam.transform.position, _cam.transform.forward);
        _grabLocalPoint = _grabRb.transform.InverseTransformPoint(grabWorldPoint);
        Vector3 target0 = ComputeWorldTarget(cursorPx);
        _rootOffset = _hipsRb.position - target0;
        _rootTargetRot = _hipsRb.rotation;
        _desiredHipsRot = _rootTargetRot;
        _lastTickAnchor = _hipsRb.position;
        _startHipsPos = _hipsRb.position;
        _lastGrabError = 0f;
        return true;
    }

    /// <summary>
    /// Per-drag joint compliance: lock the grabbed distal bone to its parent (wrist/ankle/head
    /// stay attached) and soften only the parent chain joints so the limb swings as a chain
    /// toward the cursor. Torso remains firm.
    /// </summary>
    private void ApplyGrabMultiplier(HumanBodyBones grabbed)
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            float m = 1f;
            switch (grabbed)
            {
                case HumanBodyBones.LeftHand:
                    if (b.type == HumanBodyBones.LeftHand) m = 3.2f;
                    else if (b.type == HumanBodyBones.LeftLowerArm) m = 0.55f;
                    else if (b.type == HumanBodyBones.LeftUpperArm) m = 0.35f;
                    break;
                case HumanBodyBones.RightHand:
                    if (b.type == HumanBodyBones.RightHand) m = 3.2f;
                    else if (b.type == HumanBodyBones.RightLowerArm) m = 0.55f;
                    else if (b.type == HumanBodyBones.RightUpperArm) m = 0.35f;
                    break;
                case HumanBodyBones.LeftLowerArm:
                    if (b.type == HumanBodyBones.LeftLowerArm) m = 2.0f;
                    else if (b.type == HumanBodyBones.LeftUpperArm) m = 0.50f;
                    break;
                case HumanBodyBones.RightLowerArm:
                    if (b.type == HumanBodyBones.RightLowerArm) m = 2.0f;
                    else if (b.type == HumanBodyBones.RightUpperArm) m = 0.50f;
                    break;
                case HumanBodyBones.LeftUpperArm:
                    if (b.type == HumanBodyBones.LeftUpperArm) m = 0.55f;
                    break;
                case HumanBodyBones.RightUpperArm:
                    if (b.type == HumanBodyBones.RightUpperArm) m = 0.55f;
                    break;
                case HumanBodyBones.Head:
                    if (b.type == HumanBodyBones.Head) m = 2.4f;
                    else if (b.type == HumanBodyBones.Neck) m = 0.60f;
                    else if (b.type == HumanBodyBones.Chest) m = 0.88f;
                    break;
                case HumanBodyBones.Neck:
                    if (b.type == HumanBodyBones.Neck) m = 1.6f;
                    else if (b.type == HumanBodyBones.Chest) m = 0.85f;
                    break;
                case HumanBodyBones.Chest:
                    if (b.type == HumanBodyBones.Chest) m = 1.05f;
                    else if (b.type == HumanBodyBones.Spine) m = 0.88f;
                    break;
                case HumanBodyBones.Spine:
                    if (b.type == HumanBodyBones.Spine) m = 1.05f;
                    else if (b.type == HumanBodyBones.Chest) m = 0.90f;
                    break;
                case HumanBodyBones.LeftFoot:
                    if (b.type == HumanBodyBones.LeftFoot) m = 3.2f;
                    else if (b.type == HumanBodyBones.LeftLowerLeg) m = 0.55f;
                    else if (b.type == HumanBodyBones.LeftUpperLeg) m = 0.70f;
                    break;
                case HumanBodyBones.RightFoot:
                    if (b.type == HumanBodyBones.RightFoot) m = 3.2f;
                    else if (b.type == HumanBodyBones.RightLowerLeg) m = 0.55f;
                    else if (b.type == HumanBodyBones.RightUpperLeg) m = 0.70f;
                    break;
                case HumanBodyBones.LeftLowerLeg:
                    if (b.type == HumanBodyBones.LeftLowerLeg) m = 2.0f;
                    else if (b.type == HumanBodyBones.LeftUpperLeg) m = 0.55f;
                    break;
                case HumanBodyBones.RightLowerLeg:
                    if (b.type == HumanBodyBones.RightLowerLeg) m = 2.0f;
                    else if (b.type == HumanBodyBones.RightUpperLeg) m = 0.55f;
                    break;
                case HumanBodyBones.LeftUpperLeg:
                    if (b.type == HumanBodyBones.LeftUpperLeg) m = 0.60f;
                    break;
                case HumanBodyBones.RightUpperLeg:
                    if (b.type == HumanBodyBones.RightUpperLeg) m = 0.60f;
                    break;
            }
            b.grabMul = m;
        }
    }

    private Body AddBody(HumanBodyBones type, HumanBodyBones parentType, HumanBodyBones endType,
        float baseMass, float baseDrive, float scale)
    {
        var bone = _rig.GetBoneTransform(type);
        if (bone == null) return null;

        Body parent = null;
        if (type != HumanBodyBones.Hips)
        {
            parent = FindBody(parentType);
            if (parent == null || parent.type == type) parent = FindBody(HumanBodyBones.Hips);
            if (parent == null) return null;
        }

        var end = endType == type ? null : _rig.GetBoneTransform(endType);
        float radius;
        float length = end != null ? Vector3.Distance(bone.position, end.position) : 0f;
        switch (type)
        {
            case HumanBodyBones.Hips: radius = _ruler * 0.36f; break;
            case HumanBodyBones.Spine: radius = _ruler * 0.33f; break;
            case HumanBodyBones.Chest: radius = _ruler * 0.34f; break;
            case HumanBodyBones.Neck: radius = _ruler * 0.16f; break;
            case HumanBodyBones.Head: radius = _ruler * 0.46f; break;
            case HumanBodyBones.LeftHand:
            case HumanBodyBones.RightHand: radius = _ruler * 0.125f; break;
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm:
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm:
                radius = Mathf.Clamp(length * 0.38f, 0.018f, 0.06f); break;
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg:
                radius = Mathf.Clamp(length * 0.30f, 0.03f, 0.075f); break;
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg:
                radius = Mathf.Clamp(length * 0.26f, 0.028f, 0.07f); break;
            case HumanBodyBones.LeftFoot:
            case HumanBodyBones.RightFoot: radius = _ruler * 0.15f; break;
            default: radius = _ruler * 0.25f; break;
        }
        radius = Mathf.Max(0.015f, radius);

        float mass = Mathf.Max(0.05f, baseMass * scale);
        float lever = Mathf.Max(radius, length * 0.55f);
        float inertia = mass * lever * lever;

        var rb = bone.gameObject.AddComponent<Rigidbody>();
        _tempComponents.Add(rb);
        rb.mass = mass;
        rb.useGravity = false;
        rb.drag = 0.4f;
        rb.angularDrag = 5f;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        rb.constraints = RigidbodyConstraints.None;
        rb.maxAngularVelocity = 12f;
        rb.maxDepenetrationVelocity = 2f;
        rb.solverIterations = 12;
        rb.solverVelocityIterations = 8;

        var colGo = new GameObject("RagCol_" + type);
        colGo.transform.SetParent(bone, false);
        _tempObjects.Add(colGo);
        Vector3 ls = bone.lossyScale;
        float s = Mathf.Max(0.0001f, (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f);
        Collider col;
        bool sphere = end == null || type == HumanBodyBones.Head || type == HumanBodyBones.LeftHand ||
                      type == HumanBodyBones.RightHand || type == HumanBodyBones.LeftFoot || type == HumanBodyBones.RightFoot ||
                      length < 1e-4f;
        if (sphere)
        {
            colGo.transform.position = bone.position;
            colGo.transform.rotation = bone.rotation;
            var sc = colGo.AddComponent<SphereCollider>();
            sc.radius = radius / s;
            col = sc;
        }
        else
        {
            Vector3 dir = (end.position - bone.position).normalized;
            colGo.transform.position = Vector3.Lerp(bone.position, end.position, 0.5f);
            colGo.transform.rotation = Quaternion.FromToRotation(Vector3.up, dir);
            var cap = colGo.AddComponent<CapsuleCollider>();
            cap.direction = 1;
            cap.radius = radius / s;
            cap.height = Mathf.Max(length + radius * 0.8f, radius * 2f) / s;
            col = cap;
        }
        _colliders.Add(col);
        _totalMass += rb.mass;

        float airFactor;
        switch (type)
        {
            case HumanBodyBones.Hips:
            case HumanBodyBones.Spine:
            case HumanBodyBones.Chest: airFactor = 1f; break;
            case HumanBodyBones.Neck:
            case HumanBodyBones.Head: airFactor = 0.85f; break;
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm: airFactor = 0.45f; break;
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm: airFactor = 0.40f; break;
            case HumanBodyBones.LeftHand:
            case HumanBodyBones.RightHand: airFactor = 0.55f; break;
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg: airFactor = 0.42f; break;
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg: airFactor = 0.38f; break;
            default: airFactor = 0.45f; break; // feet
        }

        var body = new Body
        {
            type = type,
            bone = bone,
            rb = rb,
            col = col,
            parent = parent,
            mass = mass,
            radius = radius,
            length = length,
            inertia = inertia,
            baseDrive = baseDrive,
            grabMul = 1f,
            airFactor = airFactor,
            initWorldRot = bone.rotation
        };
        _bodies.Add(body);
        return body;
    }

    /// <summary>
    /// Effective inertia each joint has to rotate: the bone's own inertia plus every descendant
    /// bone's mass at its distance from the joint pivot. This makes the torso chain (which
    /// carries head + arms) firm while keeping the same response frequency as light limbs, so
    /// the upper body no longer folds under a grab.
    /// </summary>
    private void ComputeJointInertias()
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            float total = b.inertia;
            for (int j = 0; j < _bodies.Count; j++)
            {
                var d = _bodies[j];
                if (d == b || !IsDescendant(d, b)) continue;
                float dist = Vector3.Distance(b.bone.position, d.bone.position);
                total += d.mass * (dist * dist + 0.4f * d.radius * d.radius);
            }
            b.jointInertia = Mathf.Max(b.inertia, total);
        }
    }

    private static bool IsDescendant(Body candidate, Body ancestor)
    {
        var p = candidate.parent;
        while (p != null)
        {
            if (p == ancestor) return true;
            p = p.parent;
        }
        return false;
    }

    private Body FindBody(HumanBodyBones type)
    {
        for (int i = 0; i < _bodies.Count; i++)
            if (_bodies[i].type == type) return _bodies[i];
        return null;
    }

    private void PurgeLeftoverPhysics(Animator rig)
    {
        // Joints first, then the rigidbodies they depend on.
        var joints = rig.GetComponentsInChildren<Joint>(true);
        for (int i = joints.Length - 1; i >= 0; i--)
            if (joints[i] != null) DestroyImmediate(joints[i]);
        var rbs = rig.GetComponentsInChildren<Rigidbody>(true);
        for (int i = rbs.Length - 1; i >= 0; i--)
            if (rbs[i] != null) DestroyImmediate(rbs[i]);

        var cols = FindObjectsOfType<Collider>();
        for (int i = 0; i < cols.Length; i++)
        {
            var c = cols[i];
            if (c != null && c.gameObject.name.StartsWith("RagCol_")) DestroyImmediate(c.gameObject);
        }
        var floor = GameObject.Find("PetRagdollFloor");
        if (floor != null) DestroyImmediate(floor);
    }

    private void CleanupRagdoll(bool immediate = true)
    {
        // Destroy joints synchronously before their rigidbodies, otherwise Unity defers the
        // rigidbody removal, refuses it while the joint exists and leaves orphan rigidbodies.
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.joint != null)
            {
                b.joint.connectedBody = null;
                if (immediate) DestroyImmediate(b.joint); else Destroy(b.joint);
                b.joint = null;
            }
            if (b.rb != null)
            {
                b.rb.velocity = Vector3.zero;
                b.rb.angularVelocity = Vector3.zero;
                b.rb.isKinematic = true;
                b.rb.detectCollisions = false;
                if (immediate) DestroyImmediate(b.rb); else Destroy(b.rb);
                b.rb = null;
            }
        }
        for (int i = 0; i < _tempComponents.Count; i++)
        {
            var c = _tempComponents[i];
            if (c == null) continue;
            if (immediate) DestroyImmediate(c); else Destroy(c);
        }
        for (int i = 0; i < _tempObjects.Count; i++)
        {
            var go = _tempObjects[i];
            if (go == null) continue;
            go.SetActive(false);
            if (immediate) DestroyImmediate(go); else Destroy(go);
        }
        if (_floorMat != null)
        {
            if (immediate) DestroyImmediate(_floorMat); else Destroy(_floorMat);
            _floorMat = null;
        }
        if (_fixedDeltaChanged)
        {
            Time.fixedDeltaTime = _prevFixedDelta;
            _fixedDeltaChanged = false;
        }
        _bodies.Clear();
        _colliders.Clear();
        _preexistingColliders.Clear();
        _tempComponents.Clear();
        _tempObjects.Clear();
        _hipsRb = null;
        _grabRb = null;
        _floorTf = null;
        _totalMass = 0f;
        _airBlend = 0f;
        _stageVel = Vector3.zero;
        _walkPhase = 0f;
        _walkBlend = 0f;
        _lastTickAnchor = Vector3.zero;
        _partBoneLabel = "";
        _lastGrabError = 0f;
        _tiltDeg = 0f;
    }

    // ---- debug overlay --------------------------------------------------------------------

    void OnGUI()
    {
        if (!_active || !PetRagdollSettings.ShowDebugOverlay) return;
        if (_overlayStyle == null)
        {
            _overlayStyle = new GUIStyle(GUI.skin.box);
            _overlayStyle.alignment = TextAnchor.UpperLeft;
            _overlayStyle.fontSize = 12;
            _overlayStyle.wordWrap = false;
            _overlayStyle.padding = new RectOffset(7, 7, 5, 5);
        }
        string text = "RAGDOLL DRAG  " + PetBodyPartUtil.AsciiName(_part) + " (" + _partBoneLabel + ")\n" +
                      "lead error " + _lastGrabError.ToString("0.000") + "m   joint " +
                      PetRagdollSettings.JointSpring.ToString("0") + "   grab " +
                      PetRagdollSettings.GrabSpring.ToString("0") + "   root " +
                      PetRagdollSettings.RootSpring.ToString("0") + "\n" +
                      "air " + _airBlend.ToString("0.00") + "  tilt " + _tiltDeg.ToString("0") +
                      "deg  walk " + _walkBlend.ToString("0.00") + "  step " +
                      PetRagdollSettings.StepStrength.ToString("0.00");
        float gx = Mathf.Clamp(_lastCursor.x + 18f, 4f, Mathf.Max(4f, Screen.width - 360f));
        float gy = Mathf.Clamp(Screen.height - _lastCursor.y - 72f, 4f, Mathf.Max(4f, Screen.height - 78f));
        GUI.Box(new Rect(gx, gy, 356f, 66f), text, _overlayStyle);
    }
}
