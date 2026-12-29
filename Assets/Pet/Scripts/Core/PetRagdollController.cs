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
    /// <summary>Strength of the procedural alternating leg swing while dragging on the ground.</summary>
    public float stepStrength = 1f;
    /// <summary>Seconds the body takes to blend from its ragdoll pose back into Idle after release.</summary>
    public float recoverTime = 0.4f;
}

/// <summary>Process-wide snapshot of the P0 tuning values; the controller reads it every physics step.</summary>
public static class PetRagdollSettings
{
    public const int TuneVersion = 8;
    public const float DefaultJointSpring = 220f;
    public const float DefaultGrabSpring = 650f;
    public const float DefaultGrabDamping = 32f;
    public const float DefaultRootSpring = 900f;
    public const float DefaultUprightSpring = 300f;
    public const float DefaultGravityScale = 1f;
    public const float DefaultStepStrength = 1f;
    public const float DefaultRecoverTime = 0.4f;

    public static bool Enabled = true;
    public static bool ShowDebugOverlay = true;
    public static float JointSpring = DefaultJointSpring;
    public static float GrabSpring = DefaultGrabSpring;
    public static float GrabDamping = DefaultGrabDamping;
    public static float RootSpring = DefaultRootSpring;
    public static float UprightSpring = DefaultUprightSpring;
    public static float GravityScale = DefaultGravityScale;
    public static float StepStrength = DefaultStepStrength;
    public static float RecoverTime = DefaultRecoverTime;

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
        StepStrength = Mathf.Clamp(c.stepStrength, 0f, 2.5f);
        RecoverTime = Mathf.Clamp(c.recoverTime, 0.1f, 1.5f);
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
        c.stepStrength = DefaultStepStrength;
        c.recoverTime = DefaultRecoverTime;
        Apply(c);
    }
}

/// <summary>
/// P0 drag-time active ragdoll, tune v6.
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
///    flipping. The pelvis Rigidbody has FreezeRotation (a real solver constraint) and is
///    re-seated on the snapshot orientation every step, while the spine/chest/neck joints use
///    stiff drives, so the whole upper body stays upright with no forward/backward lean no
///    matter which limb is pulled (no drag lean is added).
///  - Limbs use a relaxed drive factor so arms/legs hang and settle under gravity while the
///    torso stays upright. There is no virtual floor: nothing collides with a plane, the body
///    simply hangs from the grab/root springs.
///  - The torso chain (pelvis→spine→chest→neck→head) is orientation-locked (rigid upright) and
///    the pelvis Rigidbody is rotation-frozen, so pulling any limb can never pitch the head
///    back or lay the body down.
///  - Every limb ConfigurableJoint has anatomical angular limits (X = lateral flexion/extension,
///    Y = up twist, Z = forward side bend) relative to the snapshot pose; elbows/knees/hips
///    measure the snapshot flexion so sitting poses can still straighten while no joint can
///    spin 360 degrees.
///  - Dragging horizontally drives the leg/arm joints through targetRotation offsets (PD pose
///    targets) in the sagittal plane, instead of raw torque kicks.
///  - On drag start the whole snapshot pose is rigidly rotated about the pelvis so the torso is
///    vertical and faces the viewer: picking up a pet that was lying/seated on the taskbar
///    brings it upright immediately instead of dragging it around flat or tilted.
///  - On release the final pose is kept and the whole skeleton blends smoothly back to the
///    Idle start pose over RecoverTime (default 0.4 s) with the Animator still suspended, so
///    there is no snap.
///  - The host window follows the pointer 1:1 (cursor desktop delta) while the physics target
///    stays fixed in world space, so quick drags neither lag behind the mouse nor thrash the
///    limbs through the old window<->physics feedback loop.
///  - Dragging a leg/foot upward flexes that knee (and hip) within the anatomical limits and
///    lowers the pelvis target by the matching leg shortening, so the raised foot folds the
///    leg naturally instead of sticking out straight.
///  - Neck/head joints stay limited and stiff and aim at the cursor, while the eye bones are
///    posed in LateUpdate to keep looking at the cursor during the whole drag.
///
/// Cursor follow: the scene model stays at its world spot while the camera + host window pan
/// with the pointer (PetOrigin moves by the cursor's desktop delta). In physics space the
/// cursor target is therefore stationary; the body settles onto it without spring lag.
/// </summary>
public class PetRagdollController : MonoBehaviour
{
    public static bool Active { get { return activeInstance != null && (activeInstance._active || activeInstance._rising); } }
    public static PetRagdollController ActiveInstance { get { return activeInstance; } }
    /// <summary>True while the ragdoll owns the drag gesture (rising or physics active).</summary>
    public bool Busy { get { return _active || _rising; } }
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
        public float relaxFactor = 1f; // relative limb softness so free limbs dangle naturally under gravity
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
    // Hard grab anchor: a kinematic body parked at the cursor world target, position-locked
    // to the grabbed point on _grabRb. A locked joint holds the grabbed point under the
    // pointer far more accurately than a force-limited spring (which the limb's own joint
    // drives could pull off the cursor by several pixels).
    private Rigidbody _grabAnchor;
    private ConfigurableJoint _grabAnchorJoint;
    private Vector3 _grabLocalPoint;
    private float _grabPlaneDepth;
    private Vector3 _rootOffset;
    // Screen-plane reach state (built on the anatomical limit framework)
    private Vector3 _rootOffset0;
    private Vector3 _rootOffsetReachNow;
    private Vector2 _armRestDir2;       // shoulder -> grab point at drag start (screen plane)
    private float _armSide;             // +1 = shoulder sits on screen right of the hips, -1 = left
    private float _armRestAng;          // angle of _armRestDir2 (0 = straight down, + = screen right)
    private float _armReach;            // full shoulder -> grab chain length (straight arm)
    private Vector3 _armShoulderToGrabW; // shoulder -> grab point at drag start (world, 3D)
    private float _armAim;              // 0..1 ease of the arm reach pose
    private float _armAimAng;           // smoothed shoulder swing from rest (deg, screen plane)
    private float _grabArmElbowFlex0;   // snapshot elbow flexion of the grabbed arm (deg)
    private float _armAimDeltaDeg;      // last driven shoulder delta from rest (deg)
    private float _armElbowDeltaDeg;    // last driven elbow delta from snapshot (deg)
    private float _maxGrabError;        // worst grab-point error of the current drag (world m)
    private float _pullAmp;
    private float _holdAmp;
    private Vector2 _pullDir;
    private float _torsoPitch;
    private Quaternion _rootTargetRot;
    private Quaternion _desiredHipsRot;
    private Vector3 _startHipsPos;
    private float _prevFixedDelta;
    private bool _fixedDeltaChanged;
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
    private float _lastGrabAccel;

    // Drag-walk state (vertical hanging comes from gravity itself; there is no virtual floor).
    private float _worldPerPixel = 0.002f;
    private Vector3 _stageVel;          // smoothed cursor travel speed in stage-world units/s
    private float _walkPhase;
    private float _walkBlend;
    private bool _poseUpright;

    // Cursor-follow drag: the window pans by the pointer's desktop delta each tick while the
    // physics target stays put in world space (under the pointer pixel in the window).
    private Vector2 _lastCursorDesktop;
    private bool _hasLastCursorDesktop;
    private Vector3 _dragTravelWorld;   // accumulated pointer travel since grab (world axes, +Y up)

    // Dragging a leg/foot upward: knee/hip flex that follows the lift, clamped to the anatomical
    // joint-limit room and a comfortable maximum; the pelvis target drops by the leg shortening.
    private float _legBend;             // 0..1 smoothed lift factor
    private int _bendLeg = -1;          // 0 = left, 1 = right, -1 = grabbed part is not a leg
    private readonly float[] _legHip0 = new float[2];
    private readonly float[] _legKnee0 = new float[2];
    private readonly float[] _legThighLen = new float[2];
    private readonly float[] _legShinLen = new float[2];
    private readonly float[] _legKneeRoom = new float[2];
    private readonly float[] _legHipRoom = new float[2];
    private float _kneeBendDeg;
    private float _hipsDrop;
    private float _hipFlexNow;          // signed hip flexion of the bent leg (deg, + = thigh forward)
    private float _kneeFlexNow;         // signed knee flexion of the bent leg (deg, + = heel backward)
    private Quaternion _dbgHipR = Quaternion.identity;
    private Quaternion _dbgKneeR = Quaternion.identity;

    // Lateral drag lean: the rigid body rolls a few degrees toward the horizontal drag direction
    // while moving, then settles upright again when the pointer stops.
    private float _leanRoll;
    private Vector3 _leanAxis = Vector3.forward;
    private Vector3 _lookDirWorld;      // world-space head aim direction for the current drag

    // Head/eye cursor look-at while dragging.
    private Transform _headBone;
    private Transform _neckBone;
    private Transform _leftEyeBone;
    private Transform _rightEyeBone;
    private Quaternion _leftEyeRestRot = Quaternion.identity;
    private Quaternion _rightEyeRestRot = Quaternion.identity;
    private Vector3 _faceForwardAxis = Vector3.forward;
    private Vector3 _pitchAxis = Vector3.right;
    private float _lookYaw;
    private float _lookPitch;

    // Anatomical world axes captured at drag start; joint limits and the sagittal gait use them.
    private Vector3 _lateralAxis = Vector3.right;
    private Vector3 _bodyUpAxis = Vector3.up;

    // Pre-physics righting transition. Picking the pet up from a prone/taskbar-lay pose lets the
    // Animator play its normal lay -> Idle blend (a natural, joint-by-joint stand-up) while the
    // camera roll / seat offset ease back to zero, THEN builds the ragdoll from the settled upright
    // pose. No rigid rotation of the whole skeleton, no camera snap, no solver explosion, no resize.
    private bool _rising;
    private float _riseElapsed;
    // Matches the controller's ~0.25s WindowSit->Idle blend plus the 0.08s pose ease settling.
    private const float RiseTime = 0.45f;
    private const float RiseMinAngle = 25f;
    private Animator _riseRig;
    private PetBodyPart _risePart;
    private Transform _riseGrabBone;
    private Vector3 _riseGrabLocal;

    // Post-release pose blend back into Idle (Animator stays disabled while the body recovers).
    private bool _recovering;
    private float _recoverElapsed;
    private float _recoverDuration;
    // Self-healing watchdogs (unscaled seconds). The handle calls Tick every frame while the
    // pointer drag is alive; if it ever stops (lost release event, stray state, exception in
    // another script) the drag must not leave the Animator suspended in a frozen mid-air pose.
    private float _tickWatch;
    private float _recoverWatch;
    private float _riseWatch;
    private const float TickStallTimeout = 1.5f;
    private readonly List<Transform> _recoverTransforms = new List<Transform>();
    private readonly List<Quaternion> _recoverFromRot = new List<Quaternion>();
    private readonly List<Quaternion> _recoverToRot = new List<Quaternion>();
    private readonly List<Vector3> _recoverFromPos = new List<Vector3>();
    private readonly List<Vector3> _recoverToPos = new List<Vector3>();

    private const float FixedStep = 0.01f;      // 100 Hz physics while dragging
    private const float GrabMaxAccel = 45f;     // clamp on grab spring acceleration (m/s^2)
    private const float RootMaxForceBase = 1500f;
    private const float WalkUpperLegAmp = 0.80f;
    private const float WalkKneeAmp = 1.05f;
    private const float WalkArmAmp = 0.62f;
    private const float WalkElbowAmp = 0.75f;
    private const float WalkPlaneAmp = 0.85f;     // in-screen-plane reach toward the travel side
    private const float DragLiftFullScale = 1.2f; // upward pointer travel (× ruler) for full knee bend
    private const float MaxKneeBendDeg = 90f;     // comfort cap on the added knee flexion
    private const float MaxHipBendDeg = 80f;      // comfort cap on the added hip flexion
    private const float MaxLeanRollDeg = 9f;       // lateral body tilt toward the drag direction
    private const float TorsoPitchDeg = 6f;        // slight forward lean on a torso drag
    // Shoulder aim limits, expressed as an ABSOLUTE screen angle of the arm direction:
    // 0 = straight down, + = screen right, +-180 = straight up. The front-facing model's left
    // hand sits on the screen-right side, so the left arm abducts toward + and the right arm
    // toward -. The raise cap stays 30 deg short of vertical so a raised arm goes up beside
    // the head on its OWN side instead of sweeping through the head to the other side, and the
    // cross cap only lets the arm cross the body midline by a few degrees.
    private const float GrabArmRaiseAbsDeg = 150f; // max direction from straight down on own side
    private const float GrabArmCrossAbsDeg = 15f;  // max direction past the midline toward other side
    private const float GrabArmElbowRestDeg = 6f;   // slight natural elbow bend while reaching
    private const float GrabLegHorizDeg = 18f;     // horizontal foot drag: small hip swing, knee bends
    private const float GrabLegUpDeg = 45f;        // upward foot drag: thigh raises within hip limit
    private const float RootTrailLeg = 0.40f;      // hips trail opposite the drag (fraction of leg length)
    private const float PullFullSpeed = 0.30f;     // ruler/s for full pull amplitude
    private const float PullHoldAmp = 0.85f;       // hold the reach pose while the pointer pauses
    private const float LeanFullSpeed = 1.25f;    // horizontal speed (ruler lengths/s) for full lean
    private const float LookYawLimitDeg = 55f;    // total head yaw toward the cursor (neck + head)
    private const float LookPitchLimitDeg = 30f;  // total head pitch toward the cursor
    private const float EyeYawLimitDeg = 14f;
    private const float EyePitchLimitDeg = 12f;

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
    public float WalkBlend { get { return _walkBlend; } }
    public float WalkSpeedNorm { get { return _dbgSpeedNorm; } }
    public float WalkAmpDeg { get { return _dbgAmpDeg; } }
    public float ThighSwingMinDeg { get { return _dbgThighMin; } }
    public float ThighSwingMaxDeg { get { return _dbgThighMax; } }
    private float _dbgSpeedNorm, _dbgAmpDeg, _dbgThighMin = 999f, _dbgThighMax = -999f;
    public bool Recovering { get { return _recovering; } }
    public float TiltDeg { get { return _tiltDeg; } }
    public float HipsTiltFromRoot { get { return _hipsRb != null ? Quaternion.Angle(_rootTargetRot, _hipsRb.rotation) : -1f; } }
    public float DesiredHipsAngle { get { return _hipsRb != null ? Quaternion.Angle(_rootTargetRot, _desiredHipsRot) : -1f; } }
    public float GrabSpringAccel { get { return _lastGrabAccel; } }
    /// <summary>Extra knee flexion (degrees) currently applied by the foot-lift bend.</summary>
    public float KneeBendDeg { get { return _kneeBendDeg; } }
    /// <summary>Driven shoulder aim delta from rest (deg) and elbow delta from snapshot (deg).</summary>
    public float ArmAimDeltaDeg { get { return _armAimDeltaDeg; } }
    public float ArmElbowDeltaDeg { get { return _armElbowDeltaDeg; } }
    /// <summary>Smoothed head yaw/pitch (degrees) toward the cursor during the drag.</summary>
    public float LookYawDeg { get { return _lookYaw; } }
    public float LookPitchDeg { get { return _lookPitch; } }
    /// <summary>Lateral body tilt toward the horizontal drag direction (degrees, + = screen right).</summary>
    public float LeanRollDeg { get { return _leanRoll; } }
    /// <summary>Signed hip/knee flexion of the bent leg for diagnostics (+ = anatomical flexion).</summary>
    public float LegHipFlexDeg { get { return _hipFlexNow; } }
    public float LegKneeFlexDeg { get { return _kneeFlexNow; } }
    public string DiagnoseLeg(int side)
    {
        bool left = side == 0;
        var upT = _rig != null ? _rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg) : null;
        var lowT = _rig != null ? _rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg) : null;
        var footT = _rig != null ? _rig.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot) : null;
        if (upT == null || lowT == null || footT == null) return "legdiag=null";
        Vector3 thigh = (lowT.position - upT.position).normalized;
        Vector3 shin = (footT.position - lowT.position).normalized;
        var sb = new System.Text.StringBuilder();
        sb.Append("thighFwd=").Append(Vector3.Dot(thigh, _faceForwardAxis).ToString("0.00"));
        sb.Append(" shinFwd=").Append(Vector3.Dot(shin, _faceForwardAxis).ToString("0.00"));
        sb.Append(" thighUp=").Append(Vector3.Dot(thigh, _bodyUpAxis).ToString("0.00"));
        sb.Append(" hip=").Append(HipFlexAngle(left).ToString("0.0"));
        sb.Append(" knee=").Append(KneeFlexAngle(left).ToString("0.0"));
        AppendRotDiag(sb, " hipWant", _dbgHipR);
        AppendRotDiag(sb, " kneeWant", _dbgKneeR);
        var bu = FindBody(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        var bl = FindBody(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        if (bu != null)
        {
            Quaternion cur = bu.rb != null ? bu.rb.rotation : bu.bone.rotation;
            AppendRotDiag(sb, " hipAct", cur * Quaternion.Inverse(bu.initWorldRot));
            if (bu.joint != null)
                AppendRotDiag(sb, " hipTgtEff", bu.initWorldRot * bu.joint.targetRotation * Quaternion.Inverse(bu.initWorldRot));
        }
        if (bl != null)
        {
            Quaternion cur = bl.rb != null ? bl.rb.rotation : bl.bone.rotation;
            AppendRotDiag(sb, " kneeAct", cur * Quaternion.Inverse(bl.initWorldRot));
            if (bl.joint != null)
                AppendRotDiag(sb, " kneeTgtEff", bl.initWorldRot * bl.joint.targetRotation * Quaternion.Inverse(bl.initWorldRot));
        }
        return sb.ToString();
    }

    private void AppendRotDiag(System.Text.StringBuilder sb, string tag, Quaternion q)
    {
        Vector3 ax; float ang;
        q.ToAngleAxis(out ang, out ax);
        if (ang > 180f) ang -= 360f;
        sb.Append(tag).Append("=").Append(ang.ToString("0.0"))
          .Append("(lat").Append(Vector3.Dot(ax, _lateralAxis).ToString("0.00"))
          .Append(",up").Append(Vector3.Dot(ax, _bodyUpAxis).ToString("0.00"))
          .Append(",fwd").Append(Vector3.Dot(ax, _faceForwardAxis).ToString("0.00"))
          .Append(")");
    }
    public string DiagnoseTorso()
    {
        var sb = new System.Text.StringBuilder();
        var types = new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head };
        for (int i = 0; i < types.Length; i++)
        {
            var b = FindBody(types[i]);
            if (b == null || b.bone == null) continue;
            Quaternion cur = b.rb != null ? b.rb.rotation : b.bone.rotation;
            float w = Quaternion.Angle(b.initWorldRot, cur);
            string st = b.joint != null
                ? " sp=" + b.joint.slerpDrive.positionSpring.ToString("0") +
                  " mf=" + b.joint.slerpDrive.maximumForce.ToString("0") +
                  " tgt=" + Quaternion.Angle(b.joint.targetRotation, Quaternion.identity).ToString("0.0") +
                  " limX=" + b.joint.lowAngularXLimit.limit.ToString("0") + ".." + b.joint.highAngularXLimit.limit.ToString("0")
                : "";
            sb.Append(types[i].ToString().Substring(0, 4)).Append("=").Append(w.ToString("0.0")).Append(st).Append(" | ");
        }
        return sb.ToString();
    }

    // ---- lifecycle -----------------------------------------------------------------------

    public bool Begin(Animator rig, Camera cam, PetWindowLayout layout, PetBodyPart part,
        Transform grabBone, Vector3 grabWorldPoint, Vector2 cursorPx, out string error)
    {
        error = "";
        // Also cancel an in-flight release blend: otherwise its per-frame pose blend would
        // keep writing the skeleton on top of the new ragdoll (and a second End() would
        // overwrite the recovery snapshot), leaving the model locked in a frozen pose.
        if (activeInstance != null && activeInstance != this &&
            (activeInstance._active || activeInstance._rising || activeInstance._recovering))
            activeInstance.Abort();
        if (_active || _rising || _recovering) Abort();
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
        _walkPhase = 0f;
        _walkBlend = 0f;
        _dbgSpeedNorm = 0f;
        _dbgAmpDeg = 0f;
        _dbgThighMin = 999f;
        _dbgThighMax = -999f;
        _poseUpright = true;
        _lateralAxis = Vector3.right;
        _bodyUpAxis = Vector3.up;
        _hasLastCursorDesktop = false;
        _lastCursorDesktop = Vector2.zero;
        _dragTravelWorld = Vector3.zero;
        _legBend = 0f;
        _bendLeg = -1;
        _kneeBendDeg = 0f;
        _hipsDrop = 0f;
        _hipFlexNow = 0f;
        _kneeFlexNow = 0f;
        _leanRoll = 0f;
        _leanAxis = Vector3.forward;
        _rootOffset0 = Vector3.zero;
        _rootOffsetReachNow = Vector3.zero;
        _armRestDir2 = Vector2.down;
        _armSide = 0f;
        _armRestAng = 0f;
        _armReach = 0f;
        _armShoulderToGrabW = Vector3.zero;
        _armAim = 0f;
        _armAimAng = 0f;
        _grabArmElbowFlex0 = 0f;
        _armAimDeltaDeg = 0f;
        _armElbowDeltaDeg = 0f;
        _maxGrabError = 0f;
        _grabAnchor = null;
        _grabAnchorJoint = null;
        _tickWatch = 0f;
        _recoverWatch = 0f;
        _riseWatch = 0f;
        _pullAmp = 0f;
        _holdAmp = 0f;
        _pullDir = Vector2.zero;
        _torsoPitch = 0f;
        _lookYaw = 0f;
        _lookPitch = 0f;
        _lookDirWorld = Vector3.zero;
        _headBone = null;
        _neckBone = null;
        _leftEyeBone = null;
        _rightEyeBone = null;
        _leftEyeRestRot = Quaternion.identity;
        _rightEyeRestRot = Quaternion.identity;
        _faceForwardAxis = Vector3.forward;
        _pitchAxis = Vector3.right;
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

        // Pre-physics righting: dragging out of a prone/taskbar-lay pose needs a large rotation
        // to stand up. Instead of rotating the whole skeleton rigidly (which looked like being
        // swung around by one limb) or snapping the camera roll/seat away (which teleported the
        // pet on frame one), let the Animator play its own lay -> Idle blend while the camera's
        // poseRoll/poseOffset ease back to zero. Only once the body and view have settled do we
        // disable the Animator and build the ragdoll from that upright pose. Seated poses have
        // a small delta and go straight to ActivateRagdoll.
        Quaternion riseDelta; float riseAngle;
        List<Transform> riseTransforms; List<Vector3> riseOldPos; List<Quaternion> riseOldRot;
        if (ComputeUprightDelta(grabWorldPoint, out riseDelta, out riseAngle,
                out riseTransforms, out riseOldPos, out riseOldRot) && riseAngle >= RiseMinAngle)
        {
            _riseRig = rig;
            _risePart = part;
            _riseGrabBone = grabBone;
            _riseGrabLocal = grabBone != null ? grabBone.InverseTransformPoint(grabWorldPoint) : Vector3.zero;
            _riseElapsed = 0f;
            _rising = true;
            // Keep the grab ray depth so Tick's 1:1 window follow maps the cursor cleanly
            // during the rise, and BuildRagdoll picks up the same plane afterwards.
            _grabPlaneDepth = Vector3.Dot(grabWorldPoint - cam.transform.position, cam.transform.forward);
            // Release the taskbar lay NOW so the Animator starts its lay->Idle blend and the
            // camera roll/seat offset start easing in this same frame (PetRagdollController.Active
            // already includes _rising, so PetTaskbarLay stays hands-off afterwards).
            var lay = FindObjectOfType<PetTaskbarLay>();
            if (lay != null) lay.ReleaseLayForDrag();
            // Clear the normal Drag clip this same frame (PetWindowBootstrap re-arms it every
            // frame, but AvatarAnimatorController.SetDraggingExternal now filters it out while
            // PetRagdollController.Active). Otherwise the tilted carried pose can flash for a
            // frame before the lay -> Idle stand-up blend takes over.
            var ac = FindObjectOfType<AvatarAnimatorController>();
            if (ac != null) ac.SetDraggingExternal(false);
            Debug.Log("[RagdollDrag] animator rise start delta=" + riseAngle.ToString("0.0") + "deg");
            return true;
        }

        return ActivateRagdoll(rig, part, grabBone, grabWorldPoint, cursorPx, out error);
    }

    private bool ActivateRagdoll(Animator rig, PetBodyPart part, Transform grabBone,
        Vector3 grabWorldPoint, Vector2 cursorPx, out string error)
    {
        _active = true;
        if (rig != null) rig.enabled = false;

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
                  " mass=" + _totalMass.ToString("0.00") + " scale=" + _forceScale.ToString("0.00") +
                  " upright=" + PetRagdollSettings.UprightSpring.ToString("0") +
                  " poseUpright=" + _poseUpright);
        return true;
    }

    private void UpdateRise()
    {
        if (!_rising) return;
        _riseElapsed += Time.unscaledDeltaTime;
        if (_riseElapsed < RiseTime) return;

        _rising = false;
        _riseWatch = 0f;
        _tickWatch = 0f;
        var rig = _riseRig;
        var part = _risePart;
        var grabBone = _riseGrabBone;
        // The Animator has stood the body up; sample the grabbed surface point on the CURRENT
        // pose so BuildRagdoll's cursor re-anchor only compensates the small residual offset
        // instead of jumping from the original lying-down grab point.
        Vector3 grabWorldPoint = grabBone != null
            ? grabBone.TransformPoint(_riseGrabLocal)
            : _rig != null && _rig.GetBoneTransform(HumanBodyBones.Hips) != null
                ? _rig.GetBoneTransform(HumanBodyBones.Hips).position
                : Vector3.zero;
        _riseRig = null;
        _riseGrabBone = null;
        string error;
        if (!ActivateRagdoll(rig, part, grabBone, grabWorldPoint, _lastCursor, out error))
        {
            Debug.LogWarning("[RagdollDrag] begin failed after rise: " + error);
            if (activeInstance == this) activeInstance = null;
            if (rig != null) rig.enabled = true;
        }
    }

    public void End()
    {
        if (_rising) { CancelRise(); return; }
        if (!_active) return;
        if (_recovering) { FinishRecovery(true); return; }
        float duration = Mathf.Max(0f, Time.unscaledTime - _startTime);
        float travel = _layout != null ? Vector2.Distance(_layout.PetOrigin, _startPetOrigin) : 0f;
        // Capture diagnostics before CleanupRagdoll resets the per-drag fields.
        float grabErrPx = _maxGrabError / Mathf.Max(1e-6f, _worldPerPixel);
        float armAimDeg = _armAimDeltaDeg;
        float armElbowDeg = _armElbowDeltaDeg;
        string summary = "上次：" + PetBodyPartUtil.DisplayName(_part) + "（" +
                         PetBodyPartUtil.AsciiName(_part) + " · " + _partBoneLabel + "）· " +
                         duration.ToString("0.0") + "s · 窗口位移 " + Mathf.RoundToInt(travel) + "px";
        LastStatus = summary;

        var rig = _rig;
        _tickWatch = 0f;

        // Snapshot the final physics pose while the Animator is still suspended, clean up the
        // temporary physics, then sample the Idle start pose once and blend the bones back to
        // it over RecoverTime. The Animator stays disabled during the blend so nothing snaps.
        // Eyes/head first: the drag gaze offset must not leak into the Idle start pose sample.
        // The whole handover runs inside try/catch: any exception here used to leave the
        // Animator disabled (or `_recovering` unset) with the skeleton frozen in the ragdoll
        // pose - the "stuck hanging in mid-air" bug. On failure the rig is restored immediately.
        try
        {
            RestoreGaze();
            BuildRecoverTransforms(rig);
            CapturePose(_recoverFromRot, _recoverFromPos);
            CleanupRagdoll(true);
            _cam = null;
            _layout = null;

            float recover = Mathf.Clamp(PetRagdollSettings.RecoverTime, 0.1f, 1.5f);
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
                // Force one Animator evaluation so the Idle start pose can be captured, then put
                // the ragdoll pose back; the blend below animates from that pose to the Idle one.
                rig.Update(0f);
                CapturePose(_recoverToRot, _recoverToPos);
                rig.enabled = false;
                RestorePose(_recoverFromRot, _recoverFromPos);
                _recovering = true;
                _recoverElapsed = 0f;
                _recoverWatch = 0f;
                _recoverDuration = recover;
                float poseDelta = MaxPoseDelta();
                Debug.Log("[RagdollDrag] end " + summary + " exploded=" + _exploded +
                          " recover=" + recover.ToString("0.00") + "s poseDelta=" + poseDelta.ToString("0.0") +
                          "deg grabErr=" + grabErrPx.ToString("0.0") + "px armAim=" + armAimDeg.ToString("0.0") +
                          "deg armElbow=" + armElbowDeg.ToString("0.0") + "deg");
            }
            else
            {
                FinishRecovery(true);
                Debug.Log("[RagdollDrag] end " + summary + " exploded=" + _exploded + " recover=instant");
                Debug.Log("[RagdollDrag] endDiag grabErr=" + grabErrPx.ToString("0.0") + "px armAim=" +
                          armAimDeg.ToString("0.0") + "deg armElbow=" + armElbowDeg.ToString("0.0") + "deg");
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex);
            Debug.LogWarning("[RagdollDrag] end failed (" + ex.Message + ") -> forcing Idle restore");
            ForceReleaseRig();
        }
    }

    public void Abort()
    {
        try
        {
            if (_rising) { CancelRise(); return; }
            if (_recovering) { FinishRecovery(true); return; }
            if (_active) End();
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex);
            Debug.LogWarning("[RagdollDrag] abort failed -> forcing Idle restore");
            ForceReleaseRig();
        }
    }

    /// <summary>Last-resort recovery: destroy any leftover physics, re-enable the Animator and put
    /// the rig back on Idle no matter what state the controller was left in. Never throws.</summary>
    private void ForceReleaseRig()
    {
        Debug.LogWarning("[RagdollDrag] force release rig (active=" + _active + " recovering=" + _recovering +
                         " rising=" + _rising + ")");
        try { CleanupRagdoll(true); }
        catch (System.Exception ex) { Debug.LogException(ex); }
        var rig = _rig;
        _recovering = true;   // take the full FinishRecovery path
        _riseWatch = 0f;
        _tickWatch = 0f;
        try { FinishRecovery(true); }
        catch (System.Exception ex) { Debug.LogException(ex); }
        _recovering = false;
        _active = false;
        _rising = false;
        if (activeInstance == this) activeInstance = null;
        ClearRecoverPose();
        _rig = null;
        _cam = null;
        _layout = null;
        if (rig != null)
        {
            rig.enabled = true;
            var ac = rig.GetComponent<AvatarAnimatorController>();
            if (ac == null) ac = FindObjectOfType<AvatarAnimatorController>();
            if (ac != null) ac.ReturnToIdleAfterRagdoll();
            else rig.Play("Base Layer.Idle", 0, 0f);
        }
        Debug.Log("[RagdollDrag] recover done (forced)");
    }

    /// <summary>Release cancelled during the pre-physics rise: the Animator stayed enabled the
    /// whole time, so simply drop ownership and let the normal Idle/edge-cling logic resume.</summary>
    private void CancelRise()
    {
        _rising = false;
        _riseWatch = 0f;
        _riseRig = null;
        _riseGrabBone = null;
        if (activeInstance == this) activeInstance = null;
    }

    void OnDestroy()
    {
        if (_rising) CancelRise();
        if (_active)
        {
            bool wasRecovering = _recovering;
            _recovering = false;
            _active = false;
            if (activeInstance == this) activeInstance = null;
            CleanupRagdoll(false);
            if (wasRecovering) ClearRecoverPose();
        }
    }

    // ---- post-drag blend back to Idle -----------------------------------------------------

    void Update()
    {
        float realDt = Mathf.Min(0.1f, Mathf.Max(0f, Time.unscaledDeltaTime));
        if (_rising)
        {
            _riseWatch += realDt;
            UpdateRise();
            if (_rising && _riseWatch > RiseTime + 1.2f)
            {
                Debug.LogWarning("[RagdollDrag] rise watchdog: cancelling stuck rise after " +
                                 _riseWatch.ToString("0.00") + "s");
                var riseRig = _riseRig;
                CancelRise();
                if (riseRig != null) riseRig.enabled = true;
            }
            return;
        }
        if (_active && !_recovering)
        {
            // The drag handle ticks every frame while the pointer gesture is alive. If Tick stops
            // arriving (release event lost, handle disabled mid-gesture, exception elsewhere),
            // end the drag ourselves instead of leaving the pet suspended in its ragdoll pose.
            _tickWatch += realDt;
            if (_tickWatch > TickStallTimeout)
            {
                Debug.LogWarning("[RagdollDrag] drag watchdog: no Tick for " + _tickWatch.ToString("0.00") +
                                 "s -> ending drag");
                try { End(); }
                catch (System.Exception ex) { Debug.LogException(ex); ForceReleaseRig(); }
                return;
            }
        }
        if (!_recovering) return;
        _recoverWatch += realDt;
        try
        {
            _recoverElapsed += realDt;
            float u = _recoverDuration > 0.0001f ? Mathf.Clamp01(_recoverElapsed / _recoverDuration) : 1f;
            float t = Mathf.SmoothStep(0f, 1f, u);
            for (int i = 0; i < _recoverTransforms.Count; i++)
            {
                var tr = _recoverTransforms[i];
                if (tr == null) continue;
                if (i < _recoverFromRot.Count && i < _recoverToRot.Count)
                    tr.localRotation = Quaternion.Slerp(_recoverFromRot[i], _recoverToRot[i], t);
                if (i < _recoverFromPos.Count && i < _recoverToPos.Count)
                    tr.localPosition = Vector3.Lerp(_recoverFromPos[i], _recoverToPos[i], t);
            }
            if (u >= 1f)
            {
                FinishRecovery(false);
                return;
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogException(ex);
            Debug.LogWarning("[RagdollDrag] recovery blend failed -> forcing Idle restore");
            ForceReleaseRig();
            return;
        }
        // Hard failsafe: the blend must always complete in bounded real time even if the time
        // base or the transform list misbehaves.
        if (_recoverWatch > _recoverDuration + 1.0f)
        {
            Debug.LogWarning("[RagdollDrag] recovery watchdog: blend exceeded " +
                             _recoverWatch.ToString("0.00") + "s -> finishing immediately");
            FinishRecovery(true);
        }
    }

    private void BuildRecoverTransforms(Animator rig)
    {
        _recoverTransforms.Clear();
        if (rig == null) return;
        var all = rig.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
            if (all[i] != null && all[i] != rig.transform) _recoverTransforms.Add(all[i]);
    }

    private void CapturePose(List<Quaternion> rots, List<Vector3> pos)
    {
        rots.Clear();
        pos.Clear();
        for (int i = 0; i < _recoverTransforms.Count; i++)
        {
            var tr = _recoverTransforms[i];
            if (tr == null) { rots.Add(Quaternion.identity); pos.Add(Vector3.zero); continue; }
            rots.Add(tr.localRotation);
            pos.Add(tr.localPosition);
        }
    }

    private void RestorePose(List<Quaternion> rots, List<Vector3> pos)
    {
        for (int i = 0; i < _recoverTransforms.Count; i++)
        {
            var tr = _recoverTransforms[i];
            if (tr == null) continue;
            if (i < rots.Count) tr.localRotation = rots[i];
            if (i < pos.Count) tr.localPosition = pos[i];
        }
    }

    private float MaxPoseDelta()
    {
        float max = 0f;
        int n = Mathf.Min(_recoverFromRot.Count, _recoverToRot.Count);
        for (int i = 0; i < n && i < _recoverTransforms.Count; i++)
        {
            if (_recoverTransforms[i] == null) continue;
            float a = Quaternion.Angle(_recoverFromRot[i], _recoverToRot[i]);
            if (a > max) max = a;
        }
        return max;
    }

    private void ClearRecoverPose()
    {
        _recoverTransforms.Clear();
        _recoverFromRot.Clear();
        _recoverToRot.Clear();
        _recoverFromPos.Clear();
        _recoverToPos.Clear();
        _recoverDuration = 0f;
        _recoverElapsed = 0f;
    }

    private void FinishRecovery(bool immediate)
    {
        if (!_recovering)
        {
            _active = false;
            _tickWatch = 0f;
            _recoverWatch = 0f;
            if (activeInstance == this) activeInstance = null;
            ClearRecoverPose();
            _rig = null;
            _cam = null;
            _layout = null;
            return;
        }
        _recovering = false;
        _tickWatch = 0f;
        _recoverWatch = 0f;
        if (immediate) RestorePose(_recoverToRot, _recoverToPos);
        var rig = _rig;
        if (rig != null)
        {
            rig.enabled = true;
            try
            {
                var ac = rig.GetComponent<AvatarAnimatorController>();
                if (ac == null) ac = FindObjectOfType<AvatarAnimatorController>();
                if (ac != null) ac.ReturnToIdleAfterRagdoll();
                else rig.Play("Base Layer.Idle", 0, 0f);
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                rig.enabled = true;
            }
        }
        _active = false;
        if (activeInstance == this) activeInstance = null;
        ClearRecoverPose();
        _rig = null;
        _cam = null;
        _layout = null;
        Debug.Log("[RagdollDrag] recover done immediate=" + immediate);
    }

    // ---- per-frame update called by PetBodyDragHandle -------------------------------------

    /// <summary>
    /// Carry the pet with the pointer 1:1: the host window (and therefore the camera mapping)
    /// moves by the cursor's desktop delta each tick, so the pointer pixel keeps sampling the
    /// same world point. In physics space the grab target stays stationary, which removes the
    /// spring-lag behind fast cursor motion and the old window<->physics feedback loop that
    /// made limbs thrash during quick drags.
    /// </summary>
    public void Tick(Vector2 cursorPx)
    {
        _tickWatch = 0f;
        if (_rising)
        {
            // While the Animator stands the body up (before physics exists), keep the GRABBED
            // SKIN POINT under the cursor instead of only following the cursor's desktop delta.
            // Standing up moves the grabbed bone relative to the rig root, so a delta-only follow
            // let the grabbed point drift tens of pixels away; BuildRagdoll then snapped the hips
            // by the whole accumulated drift in one frame (the "vertical teleport" at handover).
            // Correcting the current screen-space error each frame makes the stand-up continuous
            // and leaves anchorShift ~= 0 when the ragdoll takes over.
            _lastCursor = cursorPx;
            Vector3 anchorWorld = ComputeWorldTarget(cursorPx);
            Vector2 anchorDesk;
            Vector3 grabNow = Vector3.zero;
            bool haveGrab = false;
            if (_riseGrabBone != null)
            {
                grabNow = _riseGrabBone.TransformPoint(_riseGrabLocal);
                haveGrab = true;
            }
            else if (_riseRig != null)
            {
                var hips = _riseRig.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null) { grabNow = hips.position; haveGrab = true; }
            }
            Vector2 grabDesk;
            if (_layout != null && _cam != null && haveGrab &&
                _layout.WorldToDesktop(anchorWorld, out anchorDesk) &&
                _layout.WorldToDesktop(grabNow, out grabDesk) &&
                !float.IsNaN(anchorDesk.x) && !float.IsNaN(anchorDesk.y) &&
                !float.IsNaN(grabDesk.x) && !float.IsNaN(grabDesk.y))
            {
                Vector2 riseDd = anchorDesk - grabDesk;
                // Guard against a wild single-frame pose glitch; normal stand-up drift is < 10 px.
                float cap = Mathf.Max(40f, _layout.PetSize.y * 0.25f);
                if (riseDd.magnitude > cap) riseDd = riseDd.normalized * cap;
                if (riseDd.sqrMagnitude > 1e-6f) _layout.MovePetBy(riseDd);
                _lastCursorDesktop = anchorDesk;
                _hasLastCursorDesktop = true;
            }
            return;
        }
        if (!_active || _recovering) return;
        if (_cam == null) { Debug.LogWarning("[RagdollDrag] camera lost during drag, aborting"); Abort(); return; }
        _lastCursor = cursorPx;
        if (_hipsRb == null || _grabRb == null) return;

        float dt = Mathf.Min(0.05f, Mathf.Max(0.001f, Time.unscaledDeltaTime));

        Vector3 targetNow = ComputeWorldTarget(cursorPx);
        Vector2 dd = Vector2.zero;
        if (_layout != null)
        {
            // targetNow is the world point under the pointer pixel; its current desktop mapping
            // IS the pointer's desktop position. The delta between ticks is therefore the exact
            // pointer travel, so the window follows the hand 1:1 (no spring lag, no feedback
            // between the window position and the cursor-local raycast that used to thrash the
            // limbs during quick drags).
            Vector2 curDesk;
            if (_layout.WorldToDesktop(targetNow, out curDesk) && !float.IsNaN(curDesk.x) && !float.IsNaN(curDesk.y))
            {
                if (_hasLastCursorDesktop)
                {
                    dd = curDesk - _lastCursorDesktop;
                    if (float.IsNaN(dd.x) || float.IsNaN(dd.y)) dd = Vector2.zero;
                    if (dd.sqrMagnitude > 1e-6f) _layout.MovePetBy(dd);
                }
                _lastCursorDesktop = curDesk;
                _hasLastCursorDesktop = true;
            }
        }
        // Cursor travel in stage-world units (desktop Y is down): drives the drag-walk gait and
        // the upward foot-lift knee bend.
        Vector3 travelWorld = new Vector3(dd.x * _worldPerPixel, -dd.y * _worldPerPixel, 0f);
        if (float.IsNaN(travelWorld.x) || float.IsNaN(travelWorld.y)) travelWorld = Vector3.zero;
        _dragTravelWorld += travelWorld;
        // Keep the kinematic grab anchor on the freshly moved cursor target in the same frame
        // as the window pan, so the hand does not trail the pointer by a physics step.
        if (_grabAnchor != null)
        {
            Vector3 tNow = ComputeWorldTarget(cursorPx);
            if (!float.IsNaN(tNow.x) && !float.IsNaN(tNow.y) && !float.IsNaN(tNow.z))
                _grabAnchor.position = tNow;
        }

        // Pointer travel speed in stage-world units: drives the alternating drag-walk gait.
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

    /// <summary>
    /// Eye residual gaze: the neck joint physically turns the head toward the cursor in the
    /// solver step; the eye bones (no Rigidbody, visual only) take the remaining angle within
    /// their small limits. Runs in LateUpdate so it always reflects the final physics pose.
    /// RestoreGaze puts the eyes back before the release blend samples Idle.
    /// </summary>
    void LateUpdate()
    {
        // The neck joint only has +/-14/4/28 deg limits and a soft PD drive, so limb pulls and
        // the pelvis lean can still tip/turn the head away from the monitor during a drag. Pin
        // the visual head to a level, screen-facing orientation after physics so the gaze is
        // exact regardless of joint limits or drag direction. Skipped during the release blend
        // (the bones belong to the Idle recovery then), and after the drag ends so that
        // AvatarMouseTracking's normal head/eye tracking works again.
        if (!_active || _recovering || _headBone == null) return;
        // Use the SAME screen-facing basis as the physics snapshot's levelHead. If these two
        // differ by even a few degrees, this LateUpdate override fights the neck joint's PD
        // target every frame (head rb carries a Rigidbody, so Unity teleports it into the next
        // physics step), and the resulting twist reads as a stiff shrug around the shoulders.
        _headBone.rotation = Quaternion.LookRotation(ScreenFacingDir(), Vector3.up);
        if (_leftEyeBone != null) _leftEyeBone.localRotation = Quaternion.identity;
        if (_rightEyeBone != null) _rightEyeBone.localRotation = Quaternion.identity;
    }

    /// <summary>Horizontal direction that faces the monitor. Shared by the physics snapshot and
    /// the LateUpdate head pin so the two never fight each other.</summary>
    private Vector3 ScreenFacingDir()
    {
        Vector3 face = _cam != null
            ? Vector3.ProjectOnPlane(-_cam.transform.forward, Vector3.up)
            : Vector3.zero;
        if (face.sqrMagnitude < 1e-6f) face = Vector3.ProjectOnPlane(_faceForwardAxis, Vector3.up);
        if (face.sqrMagnitude < 1e-6f) face = Vector3.forward;
        return face.normalized;
    }

    private void RestoreGaze()
    {
        if (_leftEyeBone != null) _leftEyeBone.localRotation = _leftEyeRestRot;
        if (_rightEyeBone != null) _rightEyeBone.localRotation = _rightEyeRestRot;
        _lookYaw = 0f;
        _lookPitch = 0f;
    }

    // ---- physics --------------------------------------------------------------------------

    void FixedUpdate()
    {
        if (!_active || _recovering || _hipsRb == null || _grabRb == null) return;

        UpdateWalkAndPose(FixedStep);
        ApplyJointSettings();

        Vector3 target = ComputeWorldTarget(_lastCursor);
        Vector3 grabPoint = _grabRb.position + _grabRb.rotation * _grabLocalPoint;
        _lastGrabError = Vector3.Distance(target, grabPoint);
        if (_lastGrabError > _maxGrabError) _maxGrabError = _lastGrabError;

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

        // 1) Grabbed body: when the kinematic cursor anchor exists it holds the grabbed point
        //    directly (position-locked joint, exact follow). The spring below is only the
        //    fallback for a failed joint.
        if (_grabAnchorJoint == null)
        {
            float gk = PetRagdollSettings.GrabSpring;
            float gc = PetRagdollSettings.GrabDamping;
            Vector3 grabVel = _grabRb.GetPointVelocity(grabPoint);
            Vector3 aGrab = (target - grabPoint) * gk - grabVel * gc;
            float maxGrabAccel = (_part == PetBodyPart.Chest || _part == PetBodyPart.Waist) ? 28f : GrabMaxAccel;
            aGrab = Vector3.ClampMagnitude(aGrab, maxGrabAccel);
            _lastGrabAccel = aGrab.magnitude;
            _grabRb.AddForce(aGrab * _grabRb.mass, ForceMode.Force);
        }
        else
        {
            _lastGrabAccel = 0f;
            if (_grabAnchor != null && (_grabAnchor.position - target).sqrMagnitude > 1e-12f)
                _grabAnchor.position = target;
        }

        // 2) Root follower: brings the hips to cursor + initial grab offset with critical
        //    damping, so the whole body follows the cursor (and lifts when the cursor lifts).
        float rk = PetRagdollSettings.RootSpring * _forceScale;
        if (rk > 0.01f)
        {
            Vector3 rootTarget = target + _rootOffsetReachNow - Vector3.up * _hipsDrop;
            float rd = 2f * 0.9f * Mathf.Sqrt(rk * Mathf.Max(0.1f, _totalMass));
            Vector3 fRoot = (rootTarget - _hipsRb.position) * rk - _hipsRb.velocity * rd;
            fRoot = Vector3.ClampMagnitude(fRoot, RootMaxForceBase * _forceScale);
            _hipsRb.AddForce(fRoot, ForceMode.Force);
        }

        // 3) Upright pose lock: the hips Rigidbody now really has FreezeRotation (a solver
        //    constraint, not just a comment), so the pelvis cannot be spun by joint reactions
        //    within a physics step regardless of where the pet is grabbed. We re-seat it on the
        //    snapshot orientation (no lean); stiff torso drives keep the upper body upright.
        float uk = PetRagdollSettings.UprightSpring;
        float lockAmount = Mathf.Clamp01(uk / 300f);
        // Freeze the pelvis rotation unconditionally while the ragdoll is active: the torso
        // chain joints are rigid, so a free pelvis would carry the whole upper body (and the
        // head) into a lean regardless of the tuned upright assist value. The slider now only
        // controls how quickly script re-seats the pelvis onto the snapshot orientation.
        if (_hipsRb.constraints != RigidbodyConstraints.FreezeRotation)
            _hipsRb.constraints = RigidbodyConstraints.FreezeRotation;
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
    /// <summary>True when the current drag part leaves this limb to be driven by the drag-walk gait.</summary>
    private bool IsGaitDriven(HumanBodyBones type)
    {
        bool grabLeftArm = _part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand;
        bool grabRightArm = _part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand;
        bool grabLeftLeg = _part == PetBodyPart.LeftLeg || _part == PetBodyPart.LeftFoot;
        bool grabRightLeg = _part == PetBodyPart.RightLeg || _part == PetBodyPart.RightFoot;
        switch (type)
        {
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.LeftLowerLeg: return !grabLeftLeg;
            case HumanBodyBones.RightUpperLeg:
            case HumanBodyBones.RightLowerLeg: return !grabRightLeg;
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.LeftLowerArm: return !grabLeftArm;
            case HumanBodyBones.RightUpperArm:
            case HumanBodyBones.RightLowerArm: return !grabRightArm;
            default: return false;
        }
    }

    void ApplyJointSettings()
    {
        float baseOmega2 = PetRagdollSettings.JointSpring;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            if (b.joint == null) continue;
            // Limbs stay relaxed so they hang and settle under gravity; while stepping the drive
            // is stiffened toward the walk pose targets. The lifted leg is stiffened the same
            // way while the foot-lift knee bend is active so the knee actually reaches the
            // clamped flex target instead of lagging behind as a dangling limb. Torso stays firm.
            float bendBoost = 0f;
            if (_bendLeg == 0 && (b.type == HumanBodyBones.LeftUpperLeg || b.type == HumanBodyBones.LeftLowerLeg))
                bendBoost = _legBend;
            else if (_bendLeg == 1 && (b.type == HumanBodyBones.RightUpperLeg || b.type == HumanBodyBones.RightLowerLeg))
                bendBoost = _legBend;
            // Grabbed arm: stiffen shoulder + elbow while reaching so the arm actually holds
            // its raised/spread target pose against gravity (same idea as the lifted leg).
            float armBoost = 0f;
            if ((_part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand) &&
                (b.type == HumanBodyBones.LeftUpperArm || b.type == HumanBodyBones.LeftLowerArm))
                armBoost = _armAim;
            else if ((_part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand) &&
                     (b.type == HumanBodyBones.RightUpperArm || b.type == HumanBodyBones.RightLowerArm))
                armBoost = _armAim;
            float stiffen = Mathf.Max(Mathf.Max(_walkBlend * 0.62f, bendBoost * 0.70f), armBoost * 0.65f);
            float factor = b.baseDrive * b.grabMul * Mathf.Lerp(b.relaxFactor, 1f, stiffen);
            // The lifted leg must reach its knee-up target quickly even with the user's low
            // jointSpring: boost its hip/knee drives on top of the damping-matched PD.
            if (bendBoost > 0.001f) factor *= 1f + 2.0f * bendBoost;
            if (armBoost > 0.001f) factor *= 1f + 2.6f * armBoost;
            // Gait-driven limbs get the same kind of boost while stepping so normal-speed drags
            // visibly swing hands and feet (relaxed limb drives otherwise track only ~1/3 of
            // the commanded swing at the walk frequency).
            if (_walkBlend > 0.001f && _poseUpright && IsGaitDriven(b.type))
                factor *= 1f + 1.4f * _walkBlend;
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
    /// Procedural drag-walk via joint target rotations (smooth PD pose targets, no raw torque
    /// kicks), driven by the host travel speed in the sagittal plane. Also computes the hips
    /// lean target used by the upright assist. No virtual floor exists: gravity alone makes
    /// the relaxed limbs hang and settle.
    /// </summary>
    private void UpdateWalkAndPose(float dt)
    {
        float speedH = Mathf.Sqrt(_stageVel.x * _stageVel.x + _stageVel.y * _stageVel.y);
        float strength = Mathf.Clamp(PetRagdollSettings.StepStrength, 0f, 2.5f);
        // Gait speed is normalised by body size (ruler lengths/s) instead of raw world m/s:
        // the pet model is only ~2.6 rulers tall, so absolute world thresholds needed very fast
        // pointer moves before anything lifted. Normal drag speeds now reach full stride.
        float unit = Mathf.Max(0.05f, _ruler);
        float speedNorm = speedH / unit;
        _dbgSpeedNorm = speedNorm;
        // Measure the real thigh swing (signed around the lateral axis; negative = flexion).
        // Diagnostic-only: skipped unless the debug overlay is on, so the 100 Hz solver loop
        // pays nothing for the two bone lookups + SignedAngle when the user has the HUD off.
        if (PetRagdollSettings.ShowDebugOverlay)
        {
            Transform dbgLU = _rig.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform dbgLL = _rig.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            if (dbgLU != null && dbgLL != null)
            {
                Vector3 dbgTh = (dbgLL.position - dbgLU.position).normalized;
                float dbgAng = Vector3.SignedAngle(-_bodyUpAxis, dbgTh, _lateralAxis);
                if (dbgAng < _dbgThighMin) _dbgThighMin = dbgAng;
                if (dbgAng > _dbgThighMax) _dbgThighMax = dbgAng;
            }
        }
        bool stepping = _poseUpright && speedNorm > 0.12f && strength > 0.01f;
        if (stepping)
        {
            // Keep stride frequency inside the limb drive's bandwidth: a 3.8 Hz limit made
            // normal drags oscillate the target faster than the relaxed drives could follow,
            // so the feet stayed low (selftest footLift was only ~0.012 m). 1.1..2.6 Hz with
            // the walk stiffening below lets the swing actually reach its amplitude.
            float freq = Mathf.Clamp(speedNorm * 0.85f, 1.1f, 2.6f);
            _walkPhase += dt * freq * Mathf.PI * 2f;
            if (_walkPhase > Mathf.PI * 200f) _walkPhase -= Mathf.PI * 200f;
            _walkBlend = Mathf.MoveTowards(_walkBlend, 1f, dt * 6f);
        }
        else
        {
            _walkBlend = Mathf.MoveTowards(_walkBlend, 0f, dt * 4f);
        }

        // Lateral drag lean: roll toward the horizontal drag direction while moving, then
        // settle upright when the pointer stops. This is a side tilt (roll), never a forward
        // or backward pitch, so the torso still stays over the body.
        float leanTarget = _poseUpright
            ? Mathf.Clamp(_stageVel.x / unit / LeanFullSpeed, -1f, 1f) * MaxLeanRollDeg
            : 0f;
        _leanRoll = Mathf.MoveTowards(_leanRoll, leanTarget, dt * 70f);

        // Foot/leg lift: dragging the foot folds that leg. The lift amount follows the pointer
        // travel in ANY screen-plane direction (not just straight up) plus current drag speed,
        // so dragging the foot sideways/diagonally also bends the knee toward where the mouse goes.
        if (_bendLeg >= 0 && _bendLeg < 2)
        {
            float trMag = new Vector2(_dragTravelWorld.x, _dragTravelWorld.y).magnitude;
            float lift = Mathf.Clamp01(trMag / Mathf.Max(0.05f, _ruler * DragLiftFullScale));
            float speedLift = Mathf.Clamp01((speedNorm - 0.08f) / 0.8f) * 0.75f;
            lift = Mathf.Max(lift, speedLift);
            _legBend = Mathf.MoveTowards(_legBend, lift, dt * 7f);
        }
        else
        {
            _legBend = Mathf.MoveTowards(_legBend, 0f, dt * 7f);
        }

        // Reset all joint targets to the snapshot pose first.
        for (int i = 0; i < _bodies.Count; i++)
            if (_bodies[i].joint != null) _bodies[i].joint.targetRotation = Quaternion.identity;
        _rootOffsetReachNow = _rootOffset0;

        bool grabLeftArm = _part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand;
        bool grabRightArm = _part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand;
        bool grabLeftLeg = _part == PetBodyPart.LeftLeg || _part == PetBodyPart.LeftFoot;
        bool grabRightLeg = _part == PetBodyPart.RightLeg || _part == PetBodyPart.RightFoot;
        bool grabTorso = !grabLeftArm && !grabRightArm && !grabLeftLeg && !grabRightLeg;

        // Pull direction/strength is independent of the user's StepStrength so the grabbed limb
        // reaches the pointer at normal drag speeds; PullHoldAmp keeps the pose when pausing.
        float sp = Mathf.Sqrt(_stageVel.x * _stageVel.x + _stageVel.y * _stageVel.y);
        float targetAmp = Mathf.Clamp01((speedNorm - 0.04f) / PullFullSpeed);
        // Track the drag direction even on slow moves: the grabbed arm aims along it, so
        // waiting for a faster threshold used to leave the arm stuck in its previous pose.
        if (_poseUpright && sp > 1e-4f && speedNorm > 0.02f)
        {
            Vector2 d = new Vector2(_stageVel.x, _stageVel.y) / sp;
            _pullDir = _pullDir.sqrMagnitude < 1e-6f
                ? d : Vector2.Lerp(_pullDir, d, 1f - Mathf.Exp(-dt * 12f)).normalized;
            if (targetAmp > 0.05f) _holdAmp = Mathf.Max(targetAmp, PullHoldAmp);
        }
        _pullAmp = Mathf.MoveTowards(_pullAmp, _poseUpright ? _holdAmp : 0f, dt * 10f);

        float blend = _walkBlend * strength;
        float dir = _stageVel.x >= 0f ? 1f : -1f;
        // Full stride already at modest drag speeds (speedNorm ~0.45 ruler/s).
        float speedScale = Mathf.Clamp01((speedNorm - 0.06f) / 0.40f);
        // Torso drags keep the limbs hanging naturally: no gait, no in-plane swing.
        float intensity = blend * speedScale * (grabTorso ? 0f : 1f);
        // Screen-plane drag direction (x = screen right, y = up). The front-facing model's
        // sagittal plane is perpendicular to the screen, so stepping about the lateral axis
        // alone was nearly invisible and read as "limbs stay down". Limbs now also swing in
        // the screen plane about the view axis toward the travel side, and tuck up when the
        // pointer moves up, so hands/feet reach toward where the mouse is going.
        float reachX = Mathf.Clamp(_stageVel.x / unit / 1.15f, -1f, 1f);
        float reachY = Mathf.Clamp(_stageVel.y / unit / 1.15f, -1f, 1f);
        float tuck = Mathf.Max(0f, reachY);
        float drop = Mathf.Max(0f, -reachY);

        if (intensity > 0.001f)
        {
            float ampU = WalkUpperLegAmp * intensity;
            if (ampU * Mathf.Rad2Deg > _dbgAmpDeg) _dbgAmpDeg = ampU * Mathf.Rad2Deg;
            float ampK = WalkKneeAmp * intensity;
            float ampA = WalkArmAmp * intensity;
            float ampE = WalkElbowAmp * intensity;
            float ampP = WalkPlaneAmp * intensity;
            float phL = _walkPhase;
            float phR = _walkPhase + Mathf.PI;
            float swingL = dir * Mathf.Sin(phL);
            float swingR = dir * Mathf.Sin(phR);
            float sway = 0.4f * Mathf.Sin(_walkPhase);
            // SetJointWorldDelta applies the INVERSE of its argument: +angle about _leanAxis
            // swings a hanging limb toward screen-right, matching horizontal travel.
            float plane = reachX * ampP;
            float liftA = -tuck * 0.50f * intensity + drop * 0.15f * intensity;
            // Positive around the anatomical lateral axis swings a leg backward, negative
            // forward; knee flexion is positive (heel toward the back) while the leg swings
            // forward so the stepping leg lifts instead of scraping straight through.
            if (!grabLeftLeg)
            {
                SetJointWorldDelta(HumanBodyBones.LeftUpperLeg,
                    Quaternion.AngleAxis(swingL * ampU - tuck * 0.55f * intensity, _lateralAxis) *
                    Quaternion.AngleAxis(plane * (0.65f + sway), _leanAxis));
                SetJointWorldDelta(HumanBodyBones.LeftLowerLeg,
                    Quaternion.AngleAxis(Mathf.Max(0f, -swingL) * ampK + tuck * 0.70f * intensity, _lateralAxis));
            }
            if (!grabRightLeg)
            {
                SetJointWorldDelta(HumanBodyBones.RightUpperLeg,
                    Quaternion.AngleAxis(swingR * ampU - tuck * 0.55f * intensity, _lateralAxis) *
                    Quaternion.AngleAxis(plane * (0.65f - sway), _leanAxis));
                SetJointWorldDelta(HumanBodyBones.RightLowerLeg,
                    Quaternion.AngleAxis(Mathf.Max(0f, -swingR) * ampK + tuck * 0.70f * intensity, _lateralAxis));
            }
            // Opposite arm swing with an elbow bend on the forward swing; arms also reach in
            // the screen plane toward the travel side so the hands lift clearly in the front view.
            if (!grabRightArm)
            {
                SetJointWorldDelta(HumanBodyBones.RightUpperArm,
                    Quaternion.AngleAxis(swingL * ampA + liftA, _lateralAxis) *
                    Quaternion.AngleAxis(plane * (0.85f - sway), _leanAxis));
                SetJointWorldDelta(HumanBodyBones.RightLowerArm,
                    Quaternion.AngleAxis(-Mathf.Max(0f, -swingL) * ampE - tuck * 0.35f * intensity, _lateralAxis));
            }
            if (!grabLeftArm)
            {
                SetJointWorldDelta(HumanBodyBones.LeftUpperArm,
                    Quaternion.AngleAxis(swingR * ampA + liftA, _lateralAxis) *
                    Quaternion.AngleAxis(plane * (0.85f + sway), _leanAxis));
                SetJointWorldDelta(HumanBodyBones.LeftLowerArm,
                    Quaternion.AngleAxis(-Mathf.Max(0f, -swingR) * ampE - tuck * 0.35f * intensity, _lateralAxis));
            }
        }

        // Grabbed arm: the arm reaches toward the DRAG direction in the screen plane (lifting the
        // pointer raises the arm up on its OWN side beside the head, sideways drags spread it
        // out), clamped to the anatomical shoulder range and kept off the head. The grabbed
        // point itself is hard-locked to the cursor by the ragdoll anchor, and the root target
        // places the shoulder at (cursor - armDir * reach): the whole body therefore hangs
        // behind/below the held hand and the straight arm points at the pointer.
        if (grabLeftArm || grabRightArm)
        {
            _kneeBendDeg = 0f; _hipsDrop = 0f; _hipFlexNow = 0f; _kneeFlexNow = 0f;
            _armAim = Mathf.MoveTowards(_armAim, _poseUpright ? 1f : 0f, dt * 5f);
            Vector2 restDir2 = _armRestDir2.sqrMagnitude > 1e-6f ? _armRestDir2.normalized : Vector2.down;
            Vector2 dir2 = _pullDir.sqrMagnitude > 1e-6f ? _pullDir.normalized : restDir2;
            float restAng = _armRestAng;
            // Drag direction as an absolute screen angle: 0 = down, + = screen right, +-180 = up.
            float wantAbs = Mathf.Atan2(dir2.x, -dir2.y) * Mathf.Rad2Deg;
            // Each arm may abduct/raise on its OWN side of the body up to GrabArmRaiseAbsDeg
            // (stopping short of vertical so the raised arm clears the head) and may only cross
            // the body midline by GrabArmCrossAbsDeg. The own side is the shoulder's side in
            // screen space (_armSide, captured at drag start from shoulder vs hips), so it is
            // independent of screen handedness and of how close to the shoulder it was grabbed.
            // Clamp on the circle so a target beyond the opposite side lands on the nearest legal
            // pose on the arm's OWN side instead of folding over the head to the other side.
            float sideSign = Mathf.Abs(_armSide) > 0.5f
                ? _armSide
                : (Mathf.Abs(restDir2.x) > 0.15f ? Mathf.Sign(restDir2.x) : (grabLeftArm ? 1f : -1f));
            float lo = sideSign > 0f ? -GrabArmCrossAbsDeg : -GrabArmRaiseAbsDeg;
            float hi = sideSign > 0f ?  GrabArmRaiseAbsDeg :  GrabArmCrossAbsDeg;
            float aimAbs = ClampNearestArc(wantAbs, lo, hi);
            float delta = Mathf.DeltaAngle(restAng, aimAbs);

            // Smooth the swing; 480 deg/s keeps a hand flick responsive while the transition
            // around the shoulder arc still reads as a natural raise instead of a snap.
            // `delta` is the desired change of the arm's absolute screen angle; `swing` is that
            // change signed in screen space (+ = toward screen right / CCW in x-right/y-up).
            _armAimAng = Mathf.MoveTowardsAngle(_armAimAng, delta, dt * 480f);
            float aimK = _armAim;
            float swing = _armAimAng * aimK;

            HumanBodyBones upArm = grabLeftArm ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
            // The joint slerp drive applies the INVERSE of the argument, so passing -swing makes
            // the upper arm physically rotate by +swing (toward the intended screen angle).
            // +_leanRoll cancels the pelvis lean so the world-space arm direction matches the aim.
            SetJointWorldDelta(upArm, Quaternion.AngleAxis(-swing + _leanRoll, _leanAxis));

            // Elbow: straighten toward a slight natural bend so the arm actually reaches along
            // the aim (the snapshot pose may carry a bent elbow), clamped to the elbow's own
            // anatomical limit room.
            float flexDelta = Mathf.Clamp(GrabArmElbowRestDeg - _grabArmElbowFlex0,
                                          -(140f - _grabArmElbowFlex0), _grabArmElbowFlex0 + 12f) * aimK;
            HumanBodyBones lowArm = grabLeftArm ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
            SetJointWorldDelta(lowArm, Quaternion.AngleAxis(-flexDelta, _lateralAxis));
            _armAimDeltaDeg = swing;
            _armElbowDeltaDeg = flexDelta;

            // Root trail: shoulder target = cursor - armDir * reach, i.e.
            // rootOffset = (hips0 - shoulder0) - armDir * reach. The body therefore hangs
            // behind the held hand along the true physical arm direction (rest angle + swing).
            float rad = (restAng + swing) * Mathf.Deg2Rad;
            Vector2 armDir2 = new Vector2(Mathf.Sin(rad), -Mathf.Cos(rad));
            Vector3 camR = _cam != null ? _cam.transform.right : Vector3.right;
            Vector3 camU = _cam != null ? _cam.transform.up : Vector3.up;
            Vector3 armDirW = camR * armDir2.x + camU * armDir2.y;
            Vector3 reachOff = _rootOffset0 + _armShoulderToGrabW - armDirW * _armReach;
            _rootOffsetReachNow = Vector3.LerpUnclamped(_rootOffset0, reachOff, aimK);
        }
        else
        {
            _armAim = 0f;
            _armAimAng = 0f;
            _armAimDeltaDeg = 0f;
            _armElbowDeltaDeg = 0f;
        }

        // Leg-lift bend: the grabbed leg raises its knee FORWARD and folds the shin inside the
        // joint's remaining anatomical room. The hip flexion follows the knee flexion closely
        // (0.88x) so the thigh lifts forward and the shin hangs almost straight down under the
        // knee; the earlier 48 deg hip vs 95 deg knee ratio tilted the shin backwards behind
        // the body (heel-kick look, like the knee bending backwards). The pelvis target is
        // lowered by the resulting leg shortening (computed in the solver step) so the body
        // settles instead of stretching while the foot rises with the pointer.
        if (_bendLeg >= 0 && _bendLeg < 2 && _legBend > 0.001f)
        {
            bool bendLeft = _bendLeg == 0;
            // Fold toward the pointer travel direction in the screen plane: sideways travel tilts
            // the whole leg toward that side (in-plane rotation about the view axis, within the
            // hip abduction limit), upward travel folds hip/knee up as before. Previously the
            // bend only moved in the sagittal plane (perpendicular to the screen), so the leg
            // lifted "up" instead of toward where the mouse moved.
            Vector2 tr = new Vector2(_dragTravelWorld.x, _dragTravelWorld.y);
            Vector2 td = tr.sqrMagnitude > 1e-8f ? tr.normalized
                : new Vector2(_stageVel.x, _stageVel.y).sqrMagnitude > 1e-8f
                    ? new Vector2(_stageVel.x, _stageVel.y).normalized
                    : Vector2.up;
            float upW = Mathf.Clamp(td.y, -1f, 1f);
            float dKnee = Mathf.Min(MaxKneeBendDeg, _legKneeRoom[_bendLeg]) * _legBend;
            float fold = Mathf.Clamp01(0.30f + 0.70f * Mathf.Max(0f, upW));
            float dHip = Mathf.Min(Mathf.Min(MaxHipBendDeg, _legHipRoom[_bendLeg]), dKnee * 0.88f) * fold;
            // Horizontal drags bend the knee with only a small hip swing; upward drags raise
            // the thigh within the anatomical abduction limit. Never fold the shin sideways:
            // knee flexion stays exclusively around the anatomical lateral axis.
            float horizLimit = Mathf.Lerp(GrabLegHorizDeg, GrabLegUpDeg, Mathf.Clamp01(upW));
            float sideDeg = Mathf.Clamp(Mathf.Atan2(td.x, -td.y) * Mathf.Rad2Deg,
                                        -horizLimit, horizLimit) * _legBend;
            HumanBodyBones upperType = bendLeft ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg;
            HumanBodyBones lowerType = bendLeft ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
            Quaternion hipR = Quaternion.AngleAxis(-dHip, _lateralAxis) *
                              Quaternion.AngleAxis(sideDeg + _leanRoll, _leanAxis);
            Quaternion kneeR = Quaternion.AngleAxis(dKnee, _lateralAxis);
            _dbgHipR = hipR;
            _dbgKneeR = kneeR;
            SetJointWorldDelta(lowerType, kneeR);
            SetJointWorldDelta(upperType, hipR);
            _kneeBendDeg = dKnee;
            float h0 = _legHip0[_bendLeg] * Mathf.Deg2Rad;
            float k0 = _legKnee0[_bendLeg] * Mathf.Deg2Rad;
            float h1 = h0 + dHip * Mathf.Deg2Rad;
            float k1 = k0 + dKnee * Mathf.Deg2Rad;
            float reach0 = _legThighLen[_bendLeg] * Mathf.Cos(h0) + _legShinLen[_bendLeg] * Mathf.Cos(h0 - k0);
            float reach1 = _legThighLen[_bendLeg] * Mathf.Cos(h1) + _legShinLen[_bendLeg] * Mathf.Cos(h1 - k1);
            _hipsDrop = Mathf.Max(0f, reach0 - reach1);
            _hipFlexNow = HipFlexAngle(bendLeft);
            _kneeFlexNow = KneeFlexAngle(bendLeft);
            // Hips trail opposite the lifted foot so the leg points toward the mouse direction.
            float sideRad = sideDeg * Mathf.Deg2Rad;
            Vector2 footRel = new Vector2(Mathf.Sin(sideRad) * (_legThighLen[_bendLeg] + _legShinLen[_bendLeg]),
                                          -reach1 * Mathf.Cos(sideRad));
            Vector2 trailLeg = -footRel * RootTrailLeg * _legBend;
            _rootOffsetReachNow = _rootOffset0 + new Vector3(trailLeg.x, trailLeg.y, 0f);
        }
        else
        {
            _kneeBendDeg = 0f;
            _hipsDrop = 0f;
            _hipFlexNow = 0f;
            _kneeFlexNow = 0f;
            // Torso grab: small trailing offset + slight lift; limbs hang naturally. Arm grabs
            // keep the reach offset computed above (writing the torso trail here used to wipe
            // it out every step, so the body never moved under the raised hand).
            if (!grabLeftArm && !grabRightArm)
            {
                Vector3 trailTorso = new Vector3(-_pullDir.x, -_pullDir.y, 0f) * (unit * 0.06f * _pullAmp)
                                   + Vector3.up * (unit * 0.05f * _pullAmp);
                _rootOffsetReachNow = _rootOffset0 + trailTorso;
            }
        }

        // Head and eyes stay level facing the screen: cancel the pelvis roll and torso pitch
        // at the neck joint (SetJointWorldDelta applies the inverse of its argument).
        _lookYaw = 0f;
        _lookPitch = 0f;
        _lookDirWorld = Vector3.zero;
        _torsoPitch = (grabTorso && _poseUpright) ? TorsoPitchDeg * _pullAmp : 0f;
        Quaternion bodyRot = Quaternion.AngleAxis(_torsoPitch, _lateralAxis) *
                             Quaternion.AngleAxis(_leanRoll, _leanAxis);
        _desiredHipsRot = bodyRot * _rootTargetRot;
        SetJointWorldDelta(HumanBodyBones.Neck, bodyRot);
    }

    /// <summary>
    /// World-space direction the head should aim while dragging: while the pointer travels it
    /// blends toward the travel direction (screen plane, biased toward the viewer so the turn
    /// reads left/right/up/down in the front view); when still it looks at the cursor point.
    /// </summary>
    private Vector3 ComputeLookDirection()
    {
        if (_headBone == null) return Vector3.zero;
        Vector3 toCursor = ComputeWorldTarget(_lastCursor) - _headBone.position;
        float sp = Mathf.Sqrt(_stageVel.x * _stageVel.x + _stageVel.y * _stageVel.y);
        float k = Mathf.Clamp01((sp / Mathf.Max(0.05f, _ruler) - 0.06f) / 0.40f);
        if (k > 0.001f && sp > 1e-4f)
        {
            // Screen-plane travel (world X = screen right, world Y = up) with a bias toward
            // the viewer so pure sideways/vertical moves still map inside the neck limits.
            Vector3 travel = new Vector3(_stageVel.x / sp, _stageVel.y / sp, -0.55f).normalized;
            Vector3 baseDir = toCursor.sqrMagnitude > 1e-8f ? toCursor.normalized : travel;
            return Vector3.Slerp(baseDir, travel, k);
        }
        return toCursor;
    }

    private static Vector2 Screen2(Vector3 v, Vector3 camRight, Vector3 camUp)
    {
        return new Vector2(Vector3.Dot(v, camRight), Vector3.Dot(v, camUp));
    }

    /// <summary>Clamp an angle (degrees, already wrapped to [-180,180]) into the angular
    /// interval [lo, hi] using circular distance, so the +-180 seam is transparent.</summary>
    private static float ClampNearestArc(float a, float lo, float hi)
    {
        if (a < lo)
        {
            float a2 = a + 360f;
            if (a2 <= hi) return a2;
            return (a2 - hi < lo - a) ? hi : lo;
        }
        if (a > hi)
        {
            float a2 = a - 360f;
            if (a2 >= lo) return a2;
            return (a - hi < lo - a2) ? hi : lo;
        }
        return a;
    }

    private void SetJointWorldDelta(HumanBodyBones type, Quaternion worldDelta)
    {
        var b = FindBody(type);
        if (b == null || b.joint == null) return;
        // targetRotation (relative to the joint's rest pose) expressed in the bone's local
        // frame. Unity's ConfigurableJoint slerp drive applies this delta in the OPPOSITE
        // rotation sense (verified by selftest: replacing this with the plain value rotated
        // hips/knees/neck by the inverse angle). Invert it so "forward"/"flexion" drives
        // actually swing the limb that way.
        Quaternion local = Quaternion.Inverse(b.initWorldRot) * worldDelta * b.initWorldRot;
        b.joint.targetRotation = Quaternion.Inverse(local);
    }

    public string DiagnoseGaze()
    {
        if (_headBone == null) return "gaze=null";
        Vector3 lookDir = _lookDirWorld.sqrMagnitude > 1e-10f ? _lookDirWorld : ComputeLookDirection();
        Vector3 flatLook = Vector3.ProjectOnPlane(lookDir, _bodyUpAxis);
        if (flatLook.sqrMagnitude < 1e-8f) return "gaze=flat0";
        flatLook.Normalize();
        float wantYaw = Vector3.SignedAngle(_faceForwardAxis, flatLook, _bodyUpAxis);
        Vector3 fwdNow = _faceForwardAxis;
        var nb = FindBody(HumanBodyBones.Neck);
        if (nb != null)
        {
            Quaternion cur = nb.rb != null ? nb.rb.rotation : nb.bone.rotation;
            Quaternion qd = cur * Quaternion.Inverse(nb.initWorldRot);
            fwdNow = qd * _faceForwardAxis;
            fwdNow = Vector3.ProjectOnPlane(fwdNow, _bodyUpAxis).normalized;
        }
        float gotYaw = Vector3.SignedAngle(_faceForwardAxis, fwdNow, _bodyUpAxis);
        return "wantYaw=" + wantYaw.ToString("0.0") + " gotYaw=" + gotYaw.ToString("0.0") +
               " dot=" + Vector3.Dot(fwdNow, flatLook).ToString("0.00");
    }

    /// <summary>
    /// Standard humanoid ragdoll joint limits (degrees). Joint X = anatomical lateral
    /// (flexion/extension), Y = body up (twist), Z = body forward (side bend / abduction).
    /// Hinge joints (elbow/knee) and hips measure the snapshot flexion so the anatomical range
    /// stays reachable from poses like sitting (bent knees) instead of locking the limb.
    /// </summary>
    private void ComputeJointLimits(HumanBodyBones type, out float lowX, out float highX, out float limY, out float limZ)
    {
        switch (type)
        {
            case HumanBodyBones.Spine:
                lowX = -22f; highX = 25f; limY = 30f; limZ = 18f; return;
            case HumanBodyBones.Chest:
                lowX = -18f; highX = 22f; limY = 25f; limZ = 16f; return;
            case HumanBodyBones.Neck:
                lowX = -30f; highX = 30f; limY = 40f; limZ = 22f; return;
            case HumanBodyBones.Head:
                lowX = -25f; highX = 25f; limY = 35f; limZ = 20f; return;
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm:
                // Local X is the lateral raise axis on this rig (verified by selftest): positive
                // rotation lifts the arm outward/overhead on its OWN side (previously capped at
                // 55, which blocked real arm raises while the -165 side folded the arm across
                // the head), negative rotation adducts across the body (capped at 40). Y is
                // twist 70, Z is the sagittal swing 168.
                lowX = -40f; highX = 165f; limY = 70f; limZ = 168f; return;
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm:
            {
                float flex = Mathf.Clamp(ElbowFlexAngle(type == HumanBodyBones.LeftLowerArm), 0f, 130f);
                lowX = -(140f - flex);
                highX = flex + 12f;
                limY = 70f; limZ = 12f;
                return;
            }
            case HumanBodyBones.LeftHand:
            case HumanBodyBones.RightHand:
                lowX = -60f; highX = 65f; limY = 35f; limZ = 25f; return;
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg:
            {
                float flex = Mathf.Clamp(HipFlexAngle(type == HumanBodyBones.LeftUpperLeg), 0f, 110f);
                lowX = -(120f - flex);
                highX = flex + 30f;
                limY = 35f; limZ = 50f;
                return;
            }
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg:
            {
                float flex = Mathf.Clamp(KneeFlexAngle(type == HumanBodyBones.LeftLowerLeg), 0f, 130f);
                lowX = -(flex + 8f);      // straighten (plus a little hyperextension)
                highX = 135f - flex;      // bend up to 135 deg total
                limY = 8f; limZ = 6f;
                return;
            }
            case HumanBodyBones.LeftFoot:
            case HumanBodyBones.RightFoot:
                lowX = -40f; highX = 35f; limY = 25f; limZ = 20f; return;
            default:
                lowX = -30f; highX = 30f; limY = 30f; limZ = 25f; return;
        }
    }

    private float ElbowFlexAngle(bool left)
    {
        Transform upper = _rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
        Transform lower = _rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
        Transform hand = _rig.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
        if (upper == null || lower == null || hand == null) return 0f;
        Vector3 d1 = lower.position - upper.position;
        Vector3 d2 = hand.position - lower.position;
        if (d1.sqrMagnitude < 1e-8f || d2.sqrMagnitude < 1e-8f) return 0f;
        // Forearm flexion swings forward = negative around anatomical right.
        return -Vector3.SignedAngle(d1, d2, _lateralAxis);
    }

    private float HipFlexAngle(bool left)
    {
        Transform upper = _rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        Transform lower = _rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        if (upper == null || lower == null) return 0f;
        Vector3 thigh = lower.position - upper.position;
        if (thigh.sqrMagnitude < 1e-8f) return 0f;
        // Thigh forward (flexion) = negative around anatomical right.
        return -Vector3.SignedAngle(-_bodyUpAxis, thigh, _lateralAxis);
    }

    private float KneeFlexAngle(bool left)
    {
        Transform upper = _rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        Transform lower = _rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        Transform foot = _rig.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
        if (upper == null || lower == null || foot == null) return 0f;
        Vector3 thigh = lower.position - upper.position;
        Vector3 shin = foot.position - lower.position;
        if (thigh.sqrMagnitude < 1e-8f || shin.sqrMagnitude < 1e-8f) return 0f;
        // Knee flexion swings the shin backward = positive around anatomical right.
        return Vector3.SignedAngle(thigh, shin, _lateralAxis);
    }

    private Vector3 ComputeWorldTarget(Vector2 cursorPx)
    {
        Vector3 forward = _cam.transform.forward;
        Ray ray = _cam.ScreenPointToRay(new Vector3(cursorPx.x, cursorPx.y, 0f));
        Vector3 planePoint = _cam.transform.position + forward * _grabPlaneDepth;
        float t = Vector3.Dot(planePoint - ray.origin, forward);
        return ray.origin + forward * t;
    }

    /// <summary>
    /// Reorient the whole humanoid pose rigidly around the grabbed point so the torso points
    /// straight up with its facing flattened to the horizontal plane (toward the camera when the
    /// body is lying too flat for a usable yaw). Pets dragged while lying/seated on the taskbar
    /// therefore come up standing upright pivoting around the cursor instead of staying tilted or
    /// flat, and every joint/limit built afterwards shares the same upright frame. The grab point
    /// itself stays under the cursor (returns it unchanged).
    /// </summary>
    private static readonly HumanBodyBones[] UprightBoneTypes =
    {
        HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest,
        HumanBodyBones.Neck, HumanBodyBones.Head,
        HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
        HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes,
        HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes
    };

    /// <summary>
    /// Compute the rigid rotation that brings a lying/seated pose upright around the grabbed
    /// point, plus the bone snapshot needed to apply it (either in one step or eased over
    /// RiseTime before physics is built). Returns false when the pose is already upright.
    /// </summary>
    private bool ComputeUprightDelta(Vector3 grabPoint, out Quaternion delta, out float angle,
        out List<Transform> transforms, out List<Vector3> oldPos, out List<Quaternion> oldRot)
    {
        delta = Quaternion.identity;
        angle = 0f;
        transforms = null;
        oldPos = null;
        oldRot = null;
        var hips = _rig.GetBoneTransform(HumanBodyBones.Hips);
        var chest = _rig.GetBoneTransform(HumanBodyBones.Chest);
        if (chest == null) chest = _rig.GetBoneTransform(HumanBodyBones.Spine);
        var head = _rig.GetBoneTransform(HumanBodyBones.Head);
        var leftArm = _rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var rightArm = _rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        if (hips == null) return false;

        Vector3 up = chest != null ? chest.position - hips.position : Vector3.zero;
        if (up.sqrMagnitude < 1e-6f && head != null) up = head.position - hips.position;
        if (up.sqrMagnitude < 1e-6f) up = _rig.transform.up;
        up.Normalize();

        Vector3 right = Vector3.zero;
        if (leftArm != null && rightArm != null) right = rightArm.position - leftArm.position;
        right -= up * Vector3.Dot(right, up);
        if (right.sqrMagnitude < 1e-6f) right = Vector3.Cross(up, _cam != null ? _cam.transform.forward : Vector3.forward);
        if (right.sqrMagnitude < 1e-6f) right = Vector3.Cross(up, Vector3.forward);
        if (right.sqrMagnitude < 1e-6f) right = Vector3.right;
        right.Normalize();
        Vector3 forward = Vector3.Cross(right, up).normalized;

        Vector3 flatF = Vector3.ProjectOnPlane(forward, Vector3.up);
        // Use the character's own facing when it is already mostly upright; once it is lying
        // down (forward near vertical) fall back to facing the camera horizontally.
        if (up.y < 0.80f || flatF.sqrMagnitude < 0.04f)
        {
            Vector3 camForward = _cam != null ? _cam.transform.forward : Vector3.forward;
            flatF = Vector3.ProjectOnPlane(-camForward, Vector3.up);
        }
        if (flatF.sqrMagnitude < 1e-6f) flatF = Vector3.ProjectOnPlane(Vector3.forward, Vector3.up);
        if (flatF.sqrMagnitude < 1e-6f) flatF = Vector3.forward;
        flatF.Normalize();

        Quaternion curBasis = Quaternion.LookRotation(forward, up);
        Quaternion targetBasis = Quaternion.LookRotation(flatF, Vector3.up);
        delta = targetBasis * Quaternion.Inverse(curBasis);
        angle = Quaternion.Angle(Quaternion.identity, delta);
        if (angle < 0.05f) return false;

        // Snapshot every humanoid bone before rotating; non-bone children (hair, accessories,
        // mesh attachments) inherit from their bone transforms automatically.
        transforms = new List<Transform>();
        oldPos = new List<Vector3>();
        oldRot = new List<Quaternion>();
        for (int i = 0; i < UprightBoneTypes.Length; i++)
        {
            var t = _rig.GetBoneTransform(UprightBoneTypes[i]);
            if (t == null) continue;
            transforms.Add(t);
            oldPos.Add(t.position);
            oldRot.Add(t.rotation);
        }
        return true;
    }

    /// <summary>Apply a rigid upright delta about the grabbed surface point (called once the
    /// pre-physics rise has finished, where the remaining delta is near zero).</summary>
    private Vector3 ApplyUprightPose(Vector3 grabPoint)
    {
        Quaternion delta; float angle;
        List<Transform> transforms;
        List<Vector3> oldPos;
        List<Quaternion> oldRot;
        if (!ComputeUprightDelta(grabPoint, out delta, out angle, out transforms, out oldPos, out oldRot))
            return grabPoint;

        Vector3 pivot = grabPoint;
        for (int i = 0; i < transforms.Count; i++)
        {
            var t = transforms[i];
            if (t == null) continue;
            t.SetPositionAndRotation(pivot + delta * (oldPos[i] - pivot), delta * oldRot[i]);
        }
        Debug.Log("[RagdollDrag] upright align delta=" + angle.ToString("0.0") + "deg bones=" + transforms.Count);
        return grabPoint;
    }

    // ---- ragdoll construction -------------------------------------------------------------

    private bool BuildRagdoll(PetBodyPart part, Transform grabBone, Vector3 grabWorldPoint,
        Vector2 cursorPx, out string error)
    {
        error = "";
        var hipsT = _rig.GetBoneTransform(HumanBodyBones.Hips);
        var headT = _rig.GetBoneTransform(HumanBodyBones.Head);
        if (hipsT == null || headT == null)
        {
            error = "缺少 Hips/Head 骨骼";
            return false;
        }
        // Keep the grab ray depth from before reorienting; the cursor plane stays where the
        // user clicked even though the skeleton is rotated upright around the pelvis.
        float grabDepth = Vector3.Dot(grabWorldPoint - _cam.transform.position, _cam.transform.forward);
        // Taskbar lay gives the camera a roll + seat offset while the pet lies on the bar. Drop
        // that immediately (not eased over the next frames) so the drag runs in one stable
        // upright camera mapping instead of the view unrolling underneath the cursor.
        if (_layout != null) _layout.ResetPoseForRagdoll();
        _grabPlaneDepth = grabDepth;
        grabWorldPoint = ApplyUprightPose(grabWorldPoint);
        // The camera pose may have been rolled before; put the grabbed point back under the
        // cursor pixel in the freshly reset camera so the held limb stays in the user's hand.
        // Translate ONLY the pelvis once: every humanoid bone (and any attachment) hangs off
        // Hips, so moving each bone by the offset again would double-shift nested children
        // (Spine/Chest/Head/limbs) and stretch the skeleton apart.
        Vector3 anchorNow = ComputeWorldTarget(cursorPx);
        Vector3 anchorShift = anchorNow - grabWorldPoint;
        if (!float.IsNaN(anchorShift.x) && !float.IsNaN(anchorShift.y) && !float.IsNaN(anchorShift.z) &&
            anchorShift.sqrMagnitude > 1e-10f)
        {
            float maxShift = Mathf.Max(1f, (_cam != null ? _cam.orthographicSize : 1f) * 4f);
            if (anchorShift.magnitude > maxShift) anchorShift = anchorShift.normalized * maxShift;
            float unitsPerPixel = _worldPerPixel > 1e-6f ? _worldPerPixel : 0.0033f;
            if (anchorShift.magnitude / unitsPerPixel > 3f)
                Debug.Log("[RagdollDrag] anchorShift=" + (anchorShift.magnitude / unitsPerPixel).ToString("0.0") + "px");
            hipsT.position += anchorShift;
        }
        grabWorldPoint = anchorNow;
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

        // Anatomical frame at drag start: up = pelvis→head, right = left shoulder→right
        // shoulder, both projected orthogonal. Joint limits and sagittal gait use these world
        // axes converted into each bone's local space, so they do not depend on bone roll.
        Vector3 bodyUp = headT.position - hipsT.position;
        if (bodyUp.sqrMagnitude < 1e-8f) bodyUp = _rig.transform.up;
        bodyUp.Normalize();
        Vector3 lateral = Vector3.zero;
        var rArmT = _rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        var lArmT = _rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        if (rArmT != null && lArmT != null) lateral = rArmT.position - lArmT.position;
        if (lateral.sqrMagnitude < 1e-6f)
        {
            var rLegT = _rig.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            var lLegT = _rig.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            if (rLegT != null && lLegT != null) lateral = rLegT.position - lLegT.position;
        }
        lateral -= bodyUp * Vector3.Dot(lateral, bodyUp);
        if (lateral.sqrMagnitude < 1e-6f) lateral = Vector3.Cross(bodyUp, _rig.transform.forward);
        if (lateral.sqrMagnitude < 1e-6f) lateral = Vector3.Cross(bodyUp, Vector3.forward);
        lateral.Normalize();
        _lateralAxis = lateral;
        _bodyUpAxis = bodyUp;

        // Facing/pitch axes follow the same anatomical frame; the head/eye gaze rotates about
        // them in world space so it never depends on bone roll.
        Vector3 faceF = Vector3.Cross(_lateralAxis, _bodyUpAxis);
        if (faceF.sqrMagnitude < 1e-8f) faceF = Vector3.forward;
        _faceForwardAxis = faceF.normalized;
        Vector3 pitchAx = Vector3.Cross(_faceForwardAxis, _bodyUpAxis);
        if (pitchAx.sqrMagnitude < 1e-8f) pitchAx = Vector3.right;
        _pitchAxis = pitchAx.normalized;
        // Roll axis for the lateral drag lean: rotating up toward screen-right. Derived from
        // the camera so the tilt follows what the user sees whichever way the view is turned.
        Vector3 camRight = _cam != null ? _cam.transform.right : Vector3.right;
        Vector3 leanAx = Vector3.Cross(Vector3.up, camRight);
        _leanAxis = leanAx.sqrMagnitude > 1e-6f ? leanAx.normalized : _faceForwardAxis;

        // Leg measurements for the foot-lift knee/hip bend (angles + remaining limit room).
        _bendLeg = (part == PetBodyPart.LeftLeg || part == PetBodyPart.LeftFoot) ? 0 :
                   (part == PetBodyPart.RightLeg || part == PetBodyPart.RightFoot) ? 1 : -1;
        for (int s = 0; s < 2; s++)
        {
            bool leftLeg = s == 0;
            var upT = _rig.GetBoneTransform(leftLeg ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
            var lowT = _rig.GetBoneTransform(leftLeg ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
            var footT2 = _rig.GetBoneTransform(leftLeg ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
            _legThighLen[s] = upT != null && lowT != null ? Vector3.Distance(upT.position, lowT.position) : 0f;
            _legShinLen[s] = lowT != null && footT2 != null ? Vector3.Distance(lowT.position, footT2.position) : 0f;
            _legHip0[s] = Mathf.Clamp(HipFlexAngle(leftLeg), 0f, 110f);
            _legKnee0[s] = Mathf.Clamp(KneeFlexAngle(leftLeg), 0f, 130f);
            _legHipRoom[s] = Mathf.Max(0f, 120f - _legHip0[s]);
            _legKneeRoom[s] = Mathf.Max(0f, 135f - _legKnee0[s]);
        }

        // Gaze bones: head plus eyes (humanoid first, then a conservative name fallback that
        // skips AvatarMouseTracking's helper drivers parked at the same spot).
        _headBone = headT;
        _neckBone = _rig.GetBoneTransform(HumanBodyBones.Neck);
        _leftEyeBone = _rig.GetBoneTransform(HumanBodyBones.LeftEye);
        _rightEyeBone = _rig.GetBoneTransform(HumanBodyBones.RightEye);
        if (_leftEyeBone == null || _rightEyeBone == null)
        {
            var allBones = _rig.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allBones.Length; i++)
            {
                var tb = allBones[i];
                if (tb == null) continue;
                string n = tb.name.ToLowerInvariant();
                if (n.Contains("driver") || n.Contains("center")) continue;
                if (_leftEyeBone == null && (n.Contains("lefteye") || n.Contains("eye.l"))) _leftEyeBone = tb;
                else if (_rightEyeBone == null && (n.Contains("righteye") || n.Contains("eye.r"))) _rightEyeBone = tb;
            }
        }
        // The Idle/Drag animation and AvatarMouseTracking can leave the head turned or tilted
        // at the exact frame the user grabs the pet. Begin() disables the Animator, so that
        // pose is frozen into the snapshot joint rotations as the drag's rest pose: the neck's
        // small angular limits then cannot bring the head back to level, no matter what the
        // neck target is set to. Neutralise head + eyes BEFORE AddBody snapshots the pose so
        // the whole ragdoll starts with a straight, screen-facing level gaze.
        Quaternion levelHead = Quaternion.LookRotation(ScreenFacingDir(), Vector3.up);
        headT.rotation = levelHead;
        if (_leftEyeBone != null) _leftEyeBone.localRotation = Quaternion.identity;
        if (_rightEyeBone != null) _rightEyeBone.localRotation = Quaternion.identity;
        _leftEyeRestRot = Quaternion.identity;
        _rightEyeRestRot = Quaternion.identity;

        // Order matters: parent before child. baseDrive = anatomy stiffness factor; all joint
        // springs are multiplied by body inertia inside ApplyJointSettings.
        AddBody(HumanBodyBones.Hips, HumanBodyBones.Hips, HumanBodyBones.Spine, 3.2f, 1f, scale);
        AddBody(HumanBodyBones.Spine, HumanBodyBones.Hips, HumanBodyBones.Chest, 1.7f, 4.0f, scale);
        AddBody(HumanBodyBones.Chest, HumanBodyBones.Spine, HumanBodyBones.Neck, 2.5f, 4.0f, scale);
        AddBody(HumanBodyBones.Neck, HumanBodyBones.Chest, HumanBodyBones.Head, 0.35f, 5.0f, scale);
        AddBody(HumanBodyBones.Head, HumanBodyBones.Neck, HumanBodyBones.Head, 2.8f, 4.0f, scale);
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
            // X = anatomical lateral (flexion/extension), Y = up (twist), Z = forward (side).
            Vector3 lx = b.bone.InverseTransformDirection(_lateralAxis);
            Vector3 ly = b.bone.InverseTransformDirection(_bodyUpAxis);
            if (lx.sqrMagnitude < 1e-8f) lx = Vector3.right; else lx.Normalize();
            ly -= lx * Vector3.Dot(ly, lx);
            if (ly.sqrMagnitude < 1e-8f) ly = Vector3.up; else ly.Normalize();
            joint.axis = lx;
            joint.secondaryAxis = ly;
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Locked;
            joint.zMotion = ConfigurableJointMotion.Locked;
            // The torso chain (pelvis→spine→chest→head) is kept rigid upright: the user wants
            // the head to stay over the body no matter which limb is pulled, never to pitch
            // back / lie down like a suspended puppet. Neck is the one exception: it keeps its
            // anatomical limits so the head can turn toward the cursor while dragging; the
            // head joint stays locked to the neck so eyes+head aim as one unit.
            bool rigidTorso = b.type == HumanBodyBones.Spine || b.type == HumanBodyBones.Chest ||
                              b.type == HumanBodyBones.Head;
            if (b.type == HumanBodyBones.Neck)
            {
                joint.angularXMotion = ConfigurableJointMotion.Limited;
                joint.angularYMotion = ConfigurableJointMotion.Limited;
                joint.angularZMotion = ConfigurableJointMotion.Limited;
                joint.lowAngularXLimit = new SoftJointLimit { limit = -14f };
                joint.highAngularXLimit = new SoftJointLimit { limit = 14f };
                joint.angularYLimit = new SoftJointLimit { limit = 4f };
                joint.angularZLimit = new SoftJointLimit { limit = 28f };
            }
            else if (rigidTorso)
            {
                joint.angularXMotion = ConfigurableJointMotion.Locked;
                joint.angularYMotion = ConfigurableJointMotion.Locked;
                joint.angularZMotion = ConfigurableJointMotion.Locked;
            }
            else
            {
                float lowX, highX, limY, limZ;
                ComputeJointLimits(b.type, out lowX, out highX, out limY, out limZ);
                joint.angularXMotion = ConfigurableJointMotion.Limited;
                joint.angularYMotion = ConfigurableJointMotion.Limited;
                joint.angularZMotion = ConfigurableJointMotion.Limited;
                // ConfigurableJoint measures its X angle opposite to our anatomical rotation
                // sense around the lateral axis (same convention quirk as targetRotation).
                // Swap+negate so the computed flexion room stays flexion (hips/knees reach
                // their bent range) and extension/hyperextension stays the small guard.
                joint.lowAngularXLimit = new SoftJointLimit { limit = -highX };
                joint.highAngularXLimit = new SoftJointLimit { limit = -lowX };
                joint.angularYLimit = new SoftJointLimit { limit = limY };
                joint.angularZLimit = new SoftJointLimit { limit = limZ };
            }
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

        _grabPlaneDepth = grabDepth;
        _grabLocalPoint = _grabRb.transform.InverseTransformPoint(grabWorldPoint);
        Vector3 target0 = ComputeWorldTarget(cursorPx);
        _rootOffset = _hipsRb.position - target0;
        _rootOffset0 = _rootOffset;
        _rootOffsetReachNow = _rootOffset0;
        AttachGrabAnchor(target0);
        // Screen-plane shoulder geometry for the grabbed arm: lets the body hang behind the
        // held hand with the straight arm pointing along the drag direction.
        bool armGrabPre = part == PetBodyPart.LeftArm || part == PetBodyPart.LeftHand ||
                          part == PetBodyPart.RightArm || part == PetBodyPart.RightHand;
        Vector3 camR = _cam != null ? _cam.transform.right : Vector3.right;
        Vector3 camU = _cam != null ? _cam.transform.up : Vector3.up;
        if (armGrabPre)
        {
            bool leftArmPre = part == PetBodyPart.LeftArm || part == PetBodyPart.LeftHand;
            var uaT = _rig.GetBoneTransform(leftArmPre ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            var laT = _rig.GetBoneTransform(leftArmPre ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            if (uaT != null && laT != null)
            {
                Vector3 grabW = _grabRb.transform.TransformPoint(_grabLocalPoint);
                Vector3 shToGrab = grabW - uaT.position;
                _armShoulderToGrabW = shToGrab;
                Vector2 d2 = Screen2(shToGrab, camR, camU);
                _armRestDir2 = d2.sqrMagnitude > 1e-8f ? d2.normalized : Vector2.down;
                _armRestAng = Mathf.Atan2(_armRestDir2.x, -_armRestDir2.y) * Mathf.Rad2Deg;
                // Which side of the body this shoulder sits on in screen space (+ = screen right).
                // Robust even when the grabbed point is close to the shoulder (arm grab), where
                // the shoulder->grab direction alone would be nearly vertical.
                var hipsSideT = _rig.GetBoneTransform(HumanBodyBones.Hips);
                float shDx = Vector3.Dot(uaT.position - (hipsSideT != null ? hipsSideT.position : uaT.position), camR);
                _armSide = Mathf.Abs(shDx) > 0.005f ? Mathf.Sign(shDx)
                    : (Mathf.Abs(_armRestDir2.x) > 0.15f ? Mathf.Sign(_armRestDir2.x) : (leftArmPre ? 1f : -1f));
                // Full straight chain length shoulder -> grabbed point. Using the bent snapshot
                // distance instead would cap the reach far below a real arm's extension.
                bool gripUpper = _grabRb == null || _grabRb.gameObject == uaT.gameObject;
                float upperLen = Vector3.Distance(uaT.position, laT.position);
                float lowerLen = Vector3.Distance(laT.position, grabW);
                _armReach = Mathf.Max(0.03f, gripUpper ? Vector3.Distance(uaT.position, grabW) : upperLen + lowerLen);
                _grabArmElbowFlex0 = Mathf.Clamp(ElbowFlexAngle(leftArmPre), 0f, 140f);
            }
            else
            {
                _armRestDir2 = Vector2.down;
                _armRestAng = 0f;
                _armReach = _ruler * 0.55f;
                _armShoulderToGrabW = new Vector3(0f, -_armReach, 0f);
                _grabArmElbowFlex0 = 0f;
            }
        }
        else
        {
            _armRestDir2 = Vector2.down;
            _armRestAng = 0f;
            _armReach = 0f;
            _armShoulderToGrabW = Vector3.zero;
            _grabArmElbowFlex0 = 0f;
        }
        _rootTargetRot = _hipsRb.rotation;
        _desiredHipsRot = _rootTargetRot;
        _startHipsPos = _hipsRb.position;
        _lastGrabError = 0f;
        _maxGrabError = 0f;
        return true;
    }

    /// <summary>
    /// Kinematic anchor + locked ConfigurableJoint: holds the grabbed surface point on
    /// <see cref="_grabRb"/> at the cursor world target with solver precision. A spring could
    /// be pulled several pixels off the cursor by the limb's own anatomical joint drives, which
    /// reads as the hand slightly missing the pointer.
    /// </summary>
    private void AttachGrabAnchor(Vector3 worldTarget)
    {
        if (_grabRb == null) return;
        var go = new GameObject("RagGrabAnchor");
        _tempObjects.Add(go);
        go.transform.position = worldTarget;
        var ab = go.AddComponent<Rigidbody>();
        ab.isKinematic = true;
        ab.useGravity = false;
        ab.interpolation = RigidbodyInterpolation.None;
        _grabAnchor = ab;
        var j = go.AddComponent<ConfigurableJoint>();
        _tempComponents.Add(j);
        j.connectedBody = _grabRb;
        j.autoConfigureConnectedAnchor = false;
        // The anchor body sits exactly on the target; the connected anchor is the grabbed
        // point in the grabbed bone's local frame. Position locked, rotation free so the limb
        // can still pivot naturally around the held point.
        j.anchor = Vector3.zero;
        j.connectedAnchor = _grabLocalPoint;
        j.xMotion = ConfigurableJointMotion.Locked;
        j.yMotion = ConfigurableJointMotion.Locked;
        j.zMotion = ConfigurableJointMotion.Locked;
        j.angularXMotion = ConfigurableJointMotion.Free;
        j.angularYMotion = ConfigurableJointMotion.Free;
        j.angularZMotion = ConfigurableJointMotion.Free;
        j.enableCollision = false;
        j.enablePreprocessing = false;
        j.projectionMode = JointProjectionMode.None;
        _grabAnchorJoint = j;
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
                    if (b.type == HumanBodyBones.Neck) m = 4.0f;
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
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        // The pelvis must never be spun by joint reactions inside a physics step: without a real
        // constraint the joint solver could rotate it tens of degrees per step and rendering
        // showed the body pitched back even though FixedUpdate re-set the rotation every step.
        rb.constraints = type == HumanBodyBones.Hips ? RigidbodyConstraints.FreezeRotation : RigidbodyConstraints.None;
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

        float relaxFactor;
        switch (type)
        {
            case HumanBodyBones.Hips:
            case HumanBodyBones.Spine:
            case HumanBodyBones.Chest: relaxFactor = 1f; break;
            case HumanBodyBones.Neck:
            case HumanBodyBones.Head: relaxFactor = 0.85f; break;
            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm: relaxFactor = 0.45f; break;
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm: relaxFactor = 0.40f; break;
            case HumanBodyBones.LeftHand:
            case HumanBodyBones.RightHand: relaxFactor = 0.55f; break;
            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg: relaxFactor = 0.42f; break;
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg: relaxFactor = 0.38f; break;
            default: relaxFactor = 0.45f; break; // feet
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
            relaxFactor = relaxFactor,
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
        // Legacy cleanup: old builds created a PetRagdollFloor object; remove any stragglers.
        var floor = GameObject.Find("PetRagdollFloor");
        if (floor != null) DestroyImmediate(floor);
    }

    private void CleanupRagdoll(bool immediate = true)
    {
        // Detach the cursor anchor first so the grabbed body can be destroyed without leaving
        // a joint pointing at a dead Rigidbody.
        if (_grabAnchorJoint != null)
        {
            _grabAnchorJoint.connectedBody = null;
            if (immediate) DestroyImmediate(_grabAnchorJoint); else Destroy(_grabAnchorJoint);
            _grabAnchorJoint = null;
        }
        _grabAnchor = null;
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
        if (_fixedDeltaChanged)
        {
            Time.fixedDeltaTime = _prevFixedDelta;
            _fixedDeltaChanged = false;
        }
        _rising = false;
        _riseRig = null;
        _riseGrabBone = null;
        _bodies.Clear();
        _colliders.Clear();
        _preexistingColliders.Clear();
        _tempComponents.Clear();
        _tempObjects.Clear();
        _hipsRb = null;
        _grabRb = null;
        _totalMass = 0f;
        _stageVel = Vector3.zero;
        _walkPhase = 0f;
        _walkBlend = 0f;
        _legBend = 0f;
        _bendLeg = -1;
        _kneeBendDeg = 0f;
        _hipsDrop = 0f;
        _leanRoll = 0f;
        _rootOffset0 = Vector3.zero;
        _rootOffsetReachNow = Vector3.zero;
        _armRestDir2 = Vector2.down;
        _armSide = 0f;
        _armRestAng = 0f;
        _armReach = 0f;
        _armShoulderToGrabW = Vector3.zero;
        _armAim = 0f;
        _armAimAng = 0f;
        _grabArmElbowFlex0 = 0f;
        _armAimDeltaDeg = 0f;
        _armElbowDeltaDeg = 0f;
        _maxGrabError = 0f;
        _grabAnchor = null;
        _grabAnchorJoint = null;
        _tickWatch = 0f;
        _recoverWatch = 0f;
        _riseWatch = 0f;
        _pullAmp = 0f;
        _holdAmp = 0f;
        _pullDir = Vector2.zero;
        _torsoPitch = 0f;
        _headBone = null;
        _neckBone = null;
        _leftEyeBone = null;
        _rightEyeBone = null;
        _lookYaw = 0f;
        _lookPitch = 0f;
        _partBoneLabel = "";
        _lastGrabError = 0f;
        _tiltDeg = 0f;
    }

    // ---- debug overlay --------------------------------------------------------------------

    void OnGUI()
    {
        if (!_active || _recovering || !PetRagdollSettings.ShowDebugOverlay) return;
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
                      "tilt " + _tiltDeg.ToString("0") +
                      "deg  walk " + _walkBlend.ToString("0.00") + "  step " +
                      PetRagdollSettings.StepStrength.ToString("0.00") +
                      "  knee " + _kneeBendDeg.ToString("0") +
                      "deg  look " + _lookYaw.ToString("0") + "/" + _lookPitch.ToString("0") +
                      "deg  limits on";
        float gx = Mathf.Clamp(_lastCursor.x + 18f, 4f, Mathf.Max(4f, Screen.width - 360f));
        float gy = Mathf.Clamp(Screen.height - _lastCursor.y - 72f, 4f, Mathf.Max(4f, Screen.height - 78f));
        GUI.Box(new Rect(gx, gy, 356f, 66f), text, _overlayStyle);
    }
}
