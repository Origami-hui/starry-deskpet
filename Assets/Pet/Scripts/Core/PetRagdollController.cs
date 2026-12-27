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
    public bool enabled = true;
    public bool showDebugOverlay = true;
    public float jointSpring = 160f;
    public float grabSpring = 450f;
    public float grabDamping = 28f;
    public float rootSpring = 650f;
    public float uprightSpring = 35f;
    public float gravityScale = 1f;
    public float floorFriction = 0.25f;
}

/// <summary>Process-wide snapshot of the P0 tuning values; the controller reads it every physics step.</summary>
public static class PetRagdollSettings
{
    public const float DefaultJointSpring = 160f;
    public const float DefaultGrabSpring = 450f;
    public const float DefaultGrabDamping = 28f;
    public const float DefaultRootSpring = 650f;
    public const float DefaultUprightSpring = 35f;
    public const float DefaultGravityScale = 1f;
    public const float DefaultFloorFriction = 0.25f;

    public static bool Enabled = true;
    public static bool ShowDebugOverlay = true;
    public static float JointSpring = DefaultJointSpring;
    public static float GrabSpring = DefaultGrabSpring;
    public static float GrabDamping = DefaultGrabDamping;
    public static float RootSpring = DefaultRootSpring;
    public static float UprightSpring = DefaultUprightSpring;
    public static float GravityScale = DefaultGravityScale;
    public static float FloorFriction = DefaultFloorFriction;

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
    }

    public static void ResetToDefaults(RagdollConfig c)
    {
        if (c == null) return;
        c.enabled = true;
        c.showDebugOverlay = true;
        c.jointSpring = DefaultJointSpring;
        c.grabSpring = DefaultGrabSpring;
        c.grabDamping = DefaultGrabDamping;
        c.rootSpring = DefaultRootSpring;
        c.uprightSpring = DefaultUprightSpring;
        c.gravityScale = DefaultGravityScale;
        c.floorFriction = DefaultFloorFriction;
        Apply(c);
    }
}

/// <summary>
/// P0 drag-time active ragdoll.
///
/// Normal life is untouched: the Animator owns the character (Idle, taskbar lay, window sit...).
/// Only when a body drag starts, this component snapshots the current humanoid pose as muscles
/// (ConfigurableJoint SlerpDrive targets), disables the Animator, puts Rigidbody/Collider/Joint
/// components on the humanoid bones and drives the grabbed part toward the cursor with a spring.
///
/// World re-basing: the scene model stays where it is (the camera + host window follow PetOrigin).
/// Every displayed frame the hips displacement in physics space is converted into a PetOrigin
/// delta (which moves the camera and host window) and then subtracted from every rigidbody, so
/// the body stays in the same local patch of world while its motion is transferred to the window.
/// A virtual floor under the initial pose catches the feet; the root stays pinned by the rebase,
/// so the character never flops/falls over when not dragged.
///
/// Grab rules: the grabbed bone's joint drive is softened (wrist/elbow/neck/leg), the grab spring
/// pulls the grabbed rigidbody at the exact hit point, and the hips follow the cursor through a
/// weaker root spring. The grabbed part therefore moves first and the rest of the body follows
/// with a physical lag; upright assist keeps the snapshot torso orientation (standing or lying).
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
        public float driveFactor;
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
    private Vector3 _lastTickHipsPos;
    private Vector3 _startHipsPos;
    private float _prevFixedDelta;
    private bool _fixedDeltaChanged;
    private PhysicMaterial _floorMat;
    private float _totalMass;
    private float _forceScale = 1f;
    private float _ruler;
    private PetBodyPart _part;
    private string _partBoneLabel = "";
    private float _startTime;
    private Vector2 _startPetOrigin;
    private Vector2 _lastCursor;
    private float _lastGrabError;
    private GUIStyle _overlayStyle;
    private bool _exploded;

    private const float FixedStep = 0.01f;      // 100 Hz physics while dragging
    private const float GrabMaxForceBase = 140f;
    private const float RootMaxForceBase = 1200f;
    private const float UprightMaxAccel = 40f;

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
        _lastCursor = cursorPx;
        _startTime = Time.unscaledTime;
        _startPetOrigin = layout != null ? layout.PetOrigin : Vector2.zero;
        _exploded = false;

        // Drop an emotion-motion override so the rig comes back to the normal controller after
        // the drag instead of restoring a stale dance clip on top of Idle.
        var motion = GetComponent<EmotionMotionPlayer>();
        if (motion == null) motion = FindObjectOfType<EmotionMotionPlayer>();
        if (motion != null && motion.IsPlaying) motion.CancelForBasePose();

        // Self-heal: a previous interrupted drag may have left joint/rigidbody/collider
        // components on the bones. Clear them before measuring pre-existing colliders.
        if (rig != null) PurgeLeftoverPhysics(rig);

        // Collect pre-existing colliders before adding any: the baked model's oversized
        // BoxCollider (on the model root itself) must not fight the ragdoll limbs. Do NOT filter
        // by hierarchy - the root BoxCollider sits on this very transform and IsChildOf(self) is true.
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
            // Never let a half-built ragdoll leave the rig frozen with the Animator disabled and
            // the controller stuck "active": roll everything back and let the drag fall back to
            // the normal window carry.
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
        if (_hipsRb == null) return;

        Vector3 hipsNow = _hipsRb.position;
        Vector3 delta = hipsNow - _lastTickHipsPos;
        if (delta.sqrMagnitude > 1e-12f && !float.IsNaN(delta.x) && !float.IsNaN(delta.y) && !float.IsNaN(delta.z))
        {
            if (_layout != null)
            {
                Vector2 oldDesk, newDesk;
                if (_layout.WorldToDesktop(_lastTickHipsPos, out oldDesk) &&
                    _layout.WorldToDesktop(hipsNow, out newDesk))
                {
                    Vector2 dd = newDesk - oldDesk;
                    if (dd.sqrMagnitude > 1e-8f) _layout.MovePetBy(dd);
                }
            }
            Rebase(delta);
        }
        _lastTickHipsPos = _hipsRb.position;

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

        // Live tuning from the settings sliders (applied every step so a drag can be tuned
        // without releasing the mouse).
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
            // Feed-forward the whole-body weight back onto the hips. The limbs still fall and
            // settle against the floor, but the root spring no longer has to carry 18 kg of
            // static load: without this the body sagged ~0.27 m at rootSpring=650, and since
            // the rebase turns root motion into host-window motion a purely horizontal drag
            // also slid the window ~130 px DOWN on screen.
            _hipsRb.AddForce(-g * _totalMass, ForceMode.Force);
        }

        // 1) The exact grabbed point is pulled toward the cursor: the grabbed limb moves first.
        float gk = PetRagdollSettings.GrabSpring * _forceScale;
        float gc = PetRagdollSettings.GrabDamping * _forceScale;
        Vector3 grabVel = _grabRb.GetPointVelocity(grabPoint);
        Vector3 fGrab = (target - grabPoint) * gk - grabVel * gc;
        fGrab = Vector3.ClampMagnitude(fGrab, GrabMaxForceBase * _forceScale);
        _grabRb.AddForceAtPosition(fGrab, grabPoint, ForceMode.Force);

        // 2) A softer root spring makes the whole body follow the same cursor target with lag.
        float rk = PetRagdollSettings.RootSpring * _forceScale;
        if (rk > 0.01f)
        {
            Vector3 rootTarget = target + _rootOffset;
            float rd = 2f * 0.85f * Mathf.Sqrt(rk * Mathf.Max(0.1f, _totalMass));
            Vector3 fRoot = (rootTarget - _hipsRb.position) * rk - _hipsRb.velocity * rd;
            fRoot = Vector3.ClampMagnitude(fRoot, RootMaxForceBase * _forceScale);
            _hipsRb.AddForce(fRoot, ForceMode.Force);
        }

        // 3) Upright / pose assist: a gentle world-space PD torque keeps the torso at the
        //    snapshot orientation. It resists tipping without locking the body rigidly, so the
        //    character leans under the pull but does not fall flat on its back.
        float uk = PetRagdollSettings.UprightSpring;
        if (uk > 0.01f)
        {
            Quaternion err = _rootTargetRot * Quaternion.Inverse(_hipsRb.rotation);
            err.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            if (!float.IsNaN(angle) && !float.IsNaN(axis.x))
            {
                float damp = 2f * 0.8f * Mathf.Sqrt(uk);
                Vector3 torque = axis * (angle * Mathf.Deg2Rad * uk) - _hipsRb.angularVelocity * damp;
                torque = Vector3.ClampMagnitude(torque, UprightMaxAccel);
                _hipsRb.AddTorque(torque, ForceMode.Acceleration);
            }
        }

        // Velocity sanity clamps (keeps a wild flick from launching the model).
        for (int i = 0; i < _bodies.Count; i++)
        {
            var rb = _bodies[i].rb;
            if (rb == null) continue;
            Vector3 v = rb.velocity;
            if (v.sqrMagnitude > 100f) rb.velocity = v.normalized * 10f;
            Vector3 av = rb.angularVelocity;
            if (av.sqrMagnitude > 225f) rb.angularVelocity = av.normalized * 15f;
        }
    }

    void ApplyJointSettings()
    {
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.joint == null) continue;
            float spring = PetRagdollSettings.JointSpring * _forceScale * b.driveFactor;
            float damper = Mathf.Max(1.5f, spring * 0.10f);
            float maxF = Mathf.Max(30f, spring * 2.4f);
            var d = b.joint.slerpDrive;
            d.positionSpring = spring;
            d.positionDamper = damper;
            d.maximumForce = maxF;
            b.joint.slerpDrive = d;
        }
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
        float scale = Mathf.Clamp((_ruler / 0.273f) * (_ruler / 0.273f), 0.25f, 4f);
        _forceScale = scale;
        _totalMass = 0f;

        // Order matters: parent before child.
        AddBody(HumanBodyBones.Hips, HumanBodyBones.Hips, HumanBodyBones.Spine, 3.2f, 1.00f, scale);
        AddBody(HumanBodyBones.Spine, HumanBodyBones.Hips, HumanBodyBones.Chest, 1.7f, 1.15f, scale);
        AddBody(HumanBodyBones.Chest, HumanBodyBones.Spine, HumanBodyBones.Neck, 2.5f, 1.15f, scale);
        AddBody(HumanBodyBones.Neck, HumanBodyBones.Chest, HumanBodyBones.Head, 0.35f, 0.85f, scale);
        AddBody(HumanBodyBones.Head, HumanBodyBones.Neck, HumanBodyBones.Head, 2.8f, 0.85f, scale);
        AddBody(HumanBodyBones.LeftUpperArm, HumanBodyBones.Chest, HumanBodyBones.LeftLowerArm, 0.5f, 1.00f, scale);
        AddBody(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftHand, 0.4f, 1.00f, scale);
        AddBody(HumanBodyBones.LeftHand, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, 0.3f, 0.95f, scale);
        AddBody(HumanBodyBones.RightUpperArm, HumanBodyBones.Chest, HumanBodyBones.RightLowerArm, 0.5f, 1.00f, scale);
        AddBody(HumanBodyBones.RightLowerArm, HumanBodyBones.RightUpperArm, HumanBodyBones.RightHand, 0.4f, 1.00f, scale);
        AddBody(HumanBodyBones.RightHand, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 0.3f, 0.95f, scale);
        AddBody(HumanBodyBones.LeftUpperLeg, HumanBodyBones.Hips, HumanBodyBones.LeftLowerLeg, 1.2f, 1.15f, scale);
        AddBody(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftFoot, 0.9f, 1.15f, scale);
        AddBody(HumanBodyBones.LeftFoot, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, 0.5f, 1.00f, scale);
        AddBody(HumanBodyBones.RightUpperLeg, HumanBodyBones.Hips, HumanBodyBones.RightLowerLeg, 1.2f, 1.15f, scale);
        AddBody(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightFoot, 0.9f, 1.15f, scale);
        AddBody(HumanBodyBones.RightFoot, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, 0.5f, 1.00f, scale);

        Body hipsBody = FindBody(HumanBodyBones.Hips);
        if (hipsBody == null || hipsBody.rb == null)
        {
            error = "无法创建 Hips 刚体";
            return false;
        }
        _hipsRb = hipsBody.rb;

        // Resolve the grabbed rigidbody: exact bone first, then walk up the hierarchy.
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

        // Soften the grabbed joint chain so that this limb is what leads toward the cursor.
        ApplyGrabSoftness(grab.type);

        // Joints (after softening so driveFactor is final).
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
            joint.projectionMode = JointProjectionMode.PositionAndRotation;
            joint.projectionDistance = 0.02f;
            joint.projectionAngle = 15f;
            b.joint = joint;
        }
        ApplyJointSettings();

        // Ignore collisions between ragdoll parts and with the old static model collider.
        for (int i = 0; i < _colliders.Count; i++)
        {
            var ci = _colliders[i];
            if (ci == null) continue;
            for (int j = i + 1; j < _colliders.Count; j++)
                if (_colliders[j] != null) Physics.IgnoreCollision(ci, _colliders[j], true);
            for (int p = 0; p < _preexistingColliders.Count; p++)
                if (_preexistingColliders[p] != null) Physics.IgnoreCollision(ci, _preexistingColliders[p], true);
        }

        // Virtual floor at the lowest point of the starting pose.
        float floorY = float.PositiveInfinity;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.bone != null) floorY = Mathf.Min(floorY, b.bone.position.y - b.radius);
        }
        if (float.IsInfinity(floorY)) floorY = hipsBody.bone.position.y - _ruler;

        _floorMat = new PhysicMaterial("PetRagdollFloorMat");
        _floorMat.dynamicFriction = PetRagdollSettings.FloorFriction;
        _floorMat.staticFriction = PetRagdollSettings.FloorFriction;
        _floorMat.bounciness = 0f;
        _floorMat.frictionCombine = PhysicMaterialCombine.Average;
        _floorMat.bounceCombine = PhysicMaterialCombine.Minimum;

        var floorGo = new GameObject("PetRagdollFloor");
        floorGo.transform.position = new Vector3(hipsBody.bone.position.x, floorY - 0.05f, hipsBody.bone.position.z);
        var floorBox = floorGo.AddComponent<BoxCollider>();
        floorBox.size = new Vector3(20f, 0.1f, 8f);
        floorBox.material = _floorMat;
        _tempObjects.Add(floorGo);
        _colliders.Add(floorBox);

        // Spring anchors.
        _grabPlaneDepth = Vector3.Dot(grabWorldPoint - _cam.transform.position, _cam.transform.forward);
        _grabLocalPoint = _grabRb.transform.InverseTransformPoint(grabWorldPoint);
        Vector3 target0 = ComputeWorldTarget(cursorPx);
        _rootOffset = _hipsRb.position - target0;
        _rootTargetRot = _hipsRb.rotation;
        _lastTickHipsPos = _hipsRb.position;
        _startHipsPos = _hipsRb.position;
        _lastGrabError = 0f;
        return true;
    }

    private void ApplyGrabSoftness(HumanBodyBones grabbed)
    {
        // Multipliers on top of the per-body driveFactor. The grabbed bone + its immediate
        // neighbours become compliant; the rest of the skeleton (especially legs/torso) stays
        // firm so the pose does not collapse.
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            float m = 1f;
            switch (grabbed)
            {
                case HumanBodyBones.LeftHand:
                    if (b.type == HumanBodyBones.LeftHand) m = 0.16f;
                    else if (b.type == HumanBodyBones.LeftLowerArm) m = 0.50f;
                    else if (b.type == HumanBodyBones.LeftUpperArm) m = 0.85f;
                    break;
                case HumanBodyBones.RightHand:
                    if (b.type == HumanBodyBones.RightHand) m = 0.16f;
                    else if (b.type == HumanBodyBones.RightLowerArm) m = 0.50f;
                    else if (b.type == HumanBodyBones.RightUpperArm) m = 0.85f;
                    break;
                case HumanBodyBones.LeftLowerArm:
                    if (b.type == HumanBodyBones.LeftLowerArm) m = 0.20f;
                    else if (b.type == HumanBodyBones.LeftUpperArm) m = 0.62f;
                    else if (b.type == HumanBodyBones.LeftHand) m = 0.70f;
                    break;
                case HumanBodyBones.RightLowerArm:
                    if (b.type == HumanBodyBones.RightLowerArm) m = 0.20f;
                    else if (b.type == HumanBodyBones.RightUpperArm) m = 0.62f;
                    else if (b.type == HumanBodyBones.RightHand) m = 0.70f;
                    break;
                case HumanBodyBones.LeftUpperArm:
                    if (b.type == HumanBodyBones.LeftUpperArm) m = 0.26f;
                    else if (b.type == HumanBodyBones.LeftLowerArm) m = 0.78f;
                    break;
                case HumanBodyBones.RightUpperArm:
                    if (b.type == HumanBodyBones.RightUpperArm) m = 0.26f;
                    else if (b.type == HumanBodyBones.RightLowerArm) m = 0.78f;
                    break;
                case HumanBodyBones.Head:
                    if (b.type == HumanBodyBones.Head) m = 0.28f;
                    else if (b.type == HumanBodyBones.Neck) m = 0.42f;
                    break;
                case HumanBodyBones.Neck:
                    if (b.type == HumanBodyBones.Neck) m = 0.30f;
                    else if (b.type == HumanBodyBones.Head) m = 0.60f;
                    break;
                case HumanBodyBones.Chest:
                    if (b.type == HumanBodyBones.Chest) m = 0.45f;
                    else if (b.type == HumanBodyBones.Spine) m = 0.65f;
                    break;
                case HumanBodyBones.Spine:
                    if (b.type == HumanBodyBones.Spine) m = 0.38f;
                    else if (b.type == HumanBodyBones.Chest) m = 0.75f;
                    break;
                case HumanBodyBones.LeftFoot:
                    if (b.type == HumanBodyBones.LeftFoot) m = 0.18f;
                    else if (b.type == HumanBodyBones.LeftLowerLeg) m = 0.58f;
                    break;
                case HumanBodyBones.RightFoot:
                    if (b.type == HumanBodyBones.RightFoot) m = 0.18f;
                    else if (b.type == HumanBodyBones.RightLowerLeg) m = 0.58f;
                    break;
                case HumanBodyBones.LeftLowerLeg:
                    if (b.type == HumanBodyBones.LeftLowerLeg) m = 0.22f;
                    else if (b.type == HumanBodyBones.LeftUpperLeg) m = 0.62f;
                    else if (b.type == HumanBodyBones.LeftFoot) m = 0.70f;
                    break;
                case HumanBodyBones.RightLowerLeg:
                    if (b.type == HumanBodyBones.RightLowerLeg) m = 0.22f;
                    else if (b.type == HumanBodyBones.RightUpperLeg) m = 0.62f;
                    else if (b.type == HumanBodyBones.RightFoot) m = 0.70f;
                    break;
                case HumanBodyBones.LeftUpperLeg:
                    if (b.type == HumanBodyBones.LeftUpperLeg) m = 0.26f;
                    else if (b.type == HumanBodyBones.LeftLowerLeg) m = 0.78f;
                    break;
                case HumanBodyBones.RightUpperLeg:
                    if (b.type == HumanBodyBones.RightUpperLeg) m = 0.26f;
                    else if (b.type == HumanBodyBones.RightLowerLeg) m = 0.78f;
                    break;
            }
            // If the humanoid mapping produced an unexpected grabbed bone, at least make the
            // grabbed body itself compliant.
            b.driveFactor *= m;
        }
    }

    private Body AddBody(HumanBodyBones type, HumanBodyBones parentType, HumanBodyBones endType,
        float baseMass, float driveFactor, float scale)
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

        var rb = bone.gameObject.AddComponent<Rigidbody>();
        _tempComponents.Add(rb);
        rb.mass = Mathf.Max(0.05f, baseMass * scale);
        rb.useGravity = false;
        rb.drag = 0.25f;
        rb.angularDrag = 2.5f;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        rb.constraints = RigidbodyConstraints.None;
        rb.maxAngularVelocity = 14f;
        rb.maxDepenetrationVelocity = 3f;
        rb.solverIterations = 10;
        rb.solverVelocityIterations = 6;

        // Collider lives on a child object so the capsule can be oriented along the bone
        // without tilting the bone itself.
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

        var body = new Body
        {
            type = type,
            bone = bone,
            rb = rb,
            col = col,
            parent = parent,
            mass = rb.mass,
            radius = radius,
            driveFactor = driveFactor
        };
        _bodies.Add(body);
        return body;
    }

    private Body FindBody(HumanBodyBones type)
    {
        for (int i = 0; i < _bodies.Count; i++)
            if (_bodies[i].type == type) return _bodies[i];
        return null;
    }

    private void PurgeLeftoverPhysics(Animator rig)
    {
        // Joints first, then the rigidbodies they depend on (removing a configurable joint's
        // rigidbody while the joint is still attached is rejected by Unity).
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
        // Order matters: each ConfigurableJoint references its body's Rigidbody. Destroy() is
        // deferred to the end of the frame, and Unity processed the Rigidbody removals while
        // the joints still existed ("Can't remove Rigidbody because ConfigurableJoint depends
        // on it"), leaving 16 orphan rigidbodies on the bones. The next drag's
        // AddComponent<Rigidbody>() then returned null -> NullReferenceException. Remove joints
        // first, synchronously for drag ends so a re-drag in the same session starts clean.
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
        // Defensive: anything tracked in _tempComponents that was neither joint nor rigidbody.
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
        _totalMass = 0f;
        _partBoneLabel = "";
        _lastGrabError = 0f;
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
                      PetRagdollSettings.RootSpring.ToString("0");
        float gx = Mathf.Clamp(_lastCursor.x + 18f, 4f, Mathf.Max(4f, Screen.width - 330f));
        float gy = Mathf.Clamp(Screen.height - _lastCursor.y - 52f, 4f, Mathf.Max(4f, Screen.height - 56f));
        GUI.Box(new Rect(gx, gy, 326f, 46f), text, _overlayStyle);
    }
}
