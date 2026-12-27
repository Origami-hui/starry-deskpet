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
    private Vector3 _grabLocalPoint;
    private float _grabPlaneDepth;
    private Vector3 _rootOffset;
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
    private float _torsoPitch;          // small forward lean when dragging the torso (deg)
    private Vector3 _leanAxis = Vector3.forward;
    private Vector3 _lookDirWorld;      // world-space head aim direction for the current drag

    // Pull-driven reach (v10): screen-plane drag direction + strength, independent of the
    // alternating walk cycle so every drag shows the same reach toward where the mouse goes.
    private Vector2 _pullDir;           // screen-plane unit direction (x right, y up)
    private float _pullAmp;             // 0..1 smoothed strength
    private float _holdAmp;             // strength kept while the pointer holds still mid-drag
    private Vector2 _dbgPull;
    private Vector3 _rootOffset0;       // carry offset at grab time
    private Vector3 _rootOffsetReachNow; // root offset steered so the grabbed limb points at the cursor
    // Screen-plane arm geometry captured at grab time (arm hangs from shoulder toward cursor).
    private Vector2 _armRestDir2 = Vector2.down;
    private Vector2 _armShoulderOff2;   // shoulder - hips in the screen plane
    private float _armLen2;             // upper arm + forearm length in the screen plane

    // Head/eyes stay facing the screen (viewer); no cursor tracking.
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

    private float _dbgIntensity;

    // Anatomical world axes captured at drag start; joint limits and the sagittal gait use them.
    private Vector3 _lateralAxis = Vector3.right;
    private Vector3 _bodyUpAxis = Vector3.up;

    // Post-release pose blend back into Idle (Animator stays disabled while the body recovers).
    private bool _recovering;
    private float _recoverElapsed;
    private float _recoverDuration;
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
    private const float MaxKneeBendDeg = 75f;     // comfort cap on the added knee flexion
    private const float MaxHipBendDeg = 65f;      // comfort cap on the added hip flexion
    private const float MaxLeanRollDeg = 8f;      // lateral body tilt toward the drag direction
    private const float MaxLeanRollLegDeg = 12f;  // deeper lower-body tilt when dragging a foot/leg
    private const float TorsoPitchDeg = 6f;       // slight forward lean on a torso drag
    private const float LeanFullSpeed = 1.25f;    // horizontal speed (ruler lengths/s) for full lean
    // Pull reach (v14): normal drags reach full strength quickly; PullHoldAmp keeps the pose
    // while the pointer pauses so the limb stays pointing where the user dragged it.
    private const float PullFullSpeed = 0.28f;    // ruler/s for full pull amplitude
    private const float PullHoldAmp = 0.92f;      // amplitude kept while holding still mid-drag
    private const float ArmSwingNearDeg = 34f;    // free arm on the travel side sweeps toward it
    private const float ArmSwingFarDeg = 20f;     // opposite free arm helps toward it
    private const float ArmRaiseUpDeg = 42f;      // upward pull raises both arms outward-up
    private const float ArmRaiseDownDeg = 12f;    // downward pull flares the arms a little
    private const float LegSwingNearDeg = 16f;    // free leg on the travel side sweeps toward it
    private const float LegSplitDeg = 8f;         // opposite free leg counter-swings slightly
    private const float LegFlareUpDeg = 10f;      // upward pull splays both legs slightly
    private const float DraggedLegHorizLiftDeg = 16f; // horizontal drag: small hip swing, bend the knee
    private const float DraggedLegLiftMaxDeg = 78f; // human range cap on the in-plane leg raise
    private const float DraggedKneeFoldDeg = 52f; // in-plane knee fold while the leg is raised
    private const float DraggedHipSagittalDeg = 8f; // small natural toward-camera hip flex
    private const float ArmReachMaxDeg = 75f;     // human shoulder range toward the cursor (never overhead)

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
        _torsoPitch = 0f;
        _leanAxis = Vector3.forward;
        _pullDir = Vector2.zero;
        _pullAmp = 0f;
        _holdAmp = 0f;
        _dbgPull = Vector2.zero;
        _rootOffset0 = Vector3.zero;
        _rootOffsetReachNow = Vector3.zero;
        _armRestDir2 = Vector2.down;
        _armShoulderOff2 = Vector2.zero;
        _armLen2 = 0f;
        _lookYaw = 0f;
        _lookPitch = 0f;
        _lookDirWorld = Vector3.zero;
        _dbgIntensity = 0f;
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
                  " mass=" + _totalMass.ToString("0.00") + " scale=" + _forceScale.ToString("0.00") +
                  " upright=" + PetRagdollSettings.UprightSpring.ToString("0") +
                  " poseUpright=" + _poseUpright);
        return true;
    }

    public void End()
    {
        if (!_active) return;
        if (_recovering) { FinishRecovery(true); return; }
        float duration = Mathf.Max(0f, Time.unscaledTime - _startTime);
        float travel = _layout != null ? Vector2.Distance(_layout.PetOrigin, _startPetOrigin) : 0f;
        string summary = "上次：" + PetBodyPartUtil.DisplayName(_part) + "（" +
                         PetBodyPartUtil.AsciiName(_part) + " · " + _partBoneLabel + "）· " +
                         duration.ToString("0.0") + "s · 窗口位移 " + Mathf.RoundToInt(travel) + "px";
        LastStatus = summary;

        var rig = _rig;

        // Snapshot the final physics pose while the Animator is still suspended, clean up the
        // temporary physics, then sample the Idle start pose once and blend the bones back to
        // it over RecoverTime. The Animator stays disabled during the blend so nothing snaps.
        // Eyes/head first: the drag gaze offset must not leak into the Idle start pose sample.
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
            _recoverDuration = recover;
            float poseDelta = MaxPoseDelta();
            Debug.Log("[RagdollDrag] end " + summary + " exploded=" + _exploded +
                      " recover=" + recover.ToString("0.00") + "s poseDelta=" + poseDelta.ToString("0.0") + "deg");
        }
        else
        {
            FinishRecovery(true);
            Debug.Log("[RagdollDrag] end " + summary + " exploded=" + _exploded + " recover=instant");
        }
    }

    public void Abort()
    {
        if (_recovering) { FinishRecovery(true); return; }
        if (_active) End();
    }

    void OnDestroy()
    {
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
        if (!_recovering) return;
        float dt = Mathf.Min(0.1f, Mathf.Max(0f, Time.unscaledDeltaTime));
        _recoverElapsed += dt;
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
        if (u >= 1f) FinishRecovery(false);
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
            if (activeInstance == this) activeInstance = null;
            ClearRecoverPose();
            _rig = null;
            _cam = null;
            _layout = null;
            return;
        }
        _recovering = false;
        if (immediate) RestorePose(_recoverToRot, _recoverToPos);
        var rig = _rig;
        if (rig != null)
        {
            rig.enabled = true;
            var ac = rig.GetComponent<AvatarAnimatorController>();
            if (ac == null) ac = FindObjectOfType<AvatarAnimatorController>();
            if (ac != null) ac.ReturnToIdleAfterRagdoll();
            else rig.Play("Base Layer.Idle", 0, 0f);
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
        if (!_active || _recovering) return;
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

        // Pointer travel speed in stage-world units: drives the drag-walk gait and the pull
        // reach. Clamp the per-frame velocity so a stalled frame followed by a quick delta
        // cannot inject a huge bogus speed spike into the pose targets.
        Vector3 frameVel = travelWorld / dt;
        if (frameVel.magnitude > 8f) frameVel = frameVel.normalized * 8f;
        float vk = 1f - Mathf.Exp(-dt / 0.06f);
        _stageVel = Vector3.Lerp(_stageVel, frameVel, vk);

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
    /// Head and eyes simply face the screen while dragging (no cursor tracking). The neck
    /// target stays at the snapshot pose and the eye bones stay at their rest rotations.
    /// </summary>
    void LateUpdate()
    {
        if (!_active || _recovering || _cam == null) return;
        if (_leftEyeBone == null || _rightEyeBone == null) return;
        _leftEyeBone.localRotation = _leftEyeRestRot;
        _rightEyeBone.localRotation = _rightEyeRestRot;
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
        _lastGrabAccel = aGrab.magnitude;
        _grabRb.AddForce(aGrab * _grabRb.mass, ForceMode.Force);

        // 2) Root follower: brings the hips to cursor + initial grab offset with critical
        //    damping, so the whole body follows the cursor (and lifts when the cursor lifts).
        float rk = PetRagdollSettings.RootSpring * _forceScale;
        if (rk > 0.01f)
        {
            // Root target follows the cursor + carry offset; UpdateWalkAndPose steers this offset
            // so the grabbed arm or leg points toward the cursor along the drag direction.
            Vector3 rootOff = _rootOffsetReachNow;
            if (float.IsNaN(rootOff.x) || float.IsNaN(rootOff.y) || float.IsNaN(rootOff.z)) rootOff = _rootOffset0;
            Vector3 rootTarget = target + rootOff - Vector3.up * _hipsDrop;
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
            float stiffen = Mathf.Max(_walkBlend * 0.62f, Mathf.Max(bendBoost * 0.70f, _pullAmp * 0.60f));
            // A grabbed limb chain must follow its screen-plane aim-at-cursor target firmly;
            // b.grabMul deliberately softens that chain for dangling, so compensate here.
            bool reachChain =
                ((_part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand) &&
                 (b.type == HumanBodyBones.LeftUpperArm || b.type == HumanBodyBones.LeftLowerArm)) ||
                ((_part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand) &&
                 (b.type == HumanBodyBones.RightUpperArm || b.type == HumanBodyBones.RightLowerArm)) ||
                ((_part == PetBodyPart.LeftLeg || _part == PetBodyPart.LeftFoot) &&
                 (b.type == HumanBodyBones.LeftUpperLeg || b.type == HumanBodyBones.LeftLowerLeg)) ||
                ((_part == PetBodyPart.RightLeg || _part == PetBodyPart.RightFoot) &&
                 (b.type == HumanBodyBones.RightUpperLeg || b.type == HumanBodyBones.RightLowerLeg));
            if (reachChain) stiffen = Mathf.Max(stiffen, _pullAmp * 0.90f);
            // Keep the neck rigidly level against head inertia/gravity while dragging.
            if (b.type == HumanBodyBones.Neck) stiffen = 1f;
            float factor = b.baseDrive * b.grabMul * Mathf.Lerp(b.relaxFactor, 1f, stiffen);
            // The lifted leg must reach its knee-up target quickly even with the user's low
            // jointSpring: boost its hip/knee drives on top of the damping-matched PD.
            if (bendBoost > 0.001f) factor *= 1f + 1.2f * bendBoost;
            if (reachChain) factor *= 1f + 0.9f * _pullAmp;
            if (b.type == HumanBodyBones.Neck) factor *= 3f;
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
        float strength = Mathf.Clamp(PetRagdollSettings.StepStrength, 0f, 2.5f);
        float unit = Mathf.Max(0.05f, _ruler);

        // Pointer travel in the screen plane: stage-world +X = screen right, +Y = up.
        Vector2 travel2D = new Vector2(_stageVel.x, _stageVel.y);
        float sp = travel2D.magnitude;
        float speedNorm = sp / unit;
        _dbgSpeedNorm = speedNorm;

        // Measure the real thigh swing (signed around the lateral axis; negative = flexion).
        Transform dbgLU = _rig.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        Transform dbgLL = _rig.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        if (dbgLU != null && dbgLL != null)
        {
            Vector3 dbgTh = (dbgLL.position - dbgLU.position).normalized;
            float dbgAng = Vector3.SignedAngle(-_bodyUpAxis, dbgTh, _lateralAxis);
            if (dbgAng < _dbgThighMin) _dbgThighMin = dbgAng;
            if (dbgAng > _dbgThighMax) _dbgThighMax = dbgAng;
        }

        bool grabLeftArm = _part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand;
        bool grabRightArm = _part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand;
        bool grabLeftLeg = _part == PetBodyPart.LeftLeg || _part == PetBodyPart.LeftFoot;
        bool grabRightLeg = _part == PetBodyPart.RightLeg || _part == PetBodyPart.RightFoot;
        bool grabArm = grabLeftArm || grabRightArm;
        bool grabLeg = grabLeftLeg || grabRightLeg;
        bool grabTorso = !grabArm && !grabLeg;

        // ---- Pull state: where the mouse is dragging, in the screen plane ------------------
        float targetAmp = Mathf.Clamp01((speedNorm - 0.05f) / PullFullSpeed);
        if (_poseUpright && sp > 1e-4f && targetAmp > 0.05f)
        {
            Vector2 d = travel2D / sp;
            _pullDir = _pullDir.sqrMagnitude < 1e-6f
                ? d
                : Vector2.Lerp(_pullDir, d, 1f - Mathf.Exp(-dt * 12f)).normalized;
            _holdAmp = Mathf.Max(targetAmp, PullHoldAmp);
        }
        float wantAmp = _poseUpright ? _holdAmp : 0f;
        _pullAmp = Mathf.MoveTowards(_pullAmp, wantAmp, dt * 10f);
        // v11: the dragged leg's lift/fold/root-offset are all gated by _legBend. It must be
        // driven here; leaving it at 0 disables the entire dragged-leg reach (v10 regression).
        float legBendTarget = grabLeg && _poseUpright ? Mathf.Max(_pullAmp, 0.92f) : 0f;
        _legBend = Mathf.MoveTowards(_legBend, legBendTarget, dt * 10f);
        Vector2 pull = _pullDir * _pullAmp;
        float px = pull.x, py = pull.y;
        float upP = Mathf.Max(0f, py), downP = Mathf.Max(0f, -py);
        _dbgPull = pull;

        // Alternating sagittal gait (depth motion, adds life beneath the screen-plane reach).
        bool stepping = _poseUpright && speedNorm > 0.12f && strength > 0.01f;
        if (stepping)
        {
            float freq = Mathf.Clamp(speedNorm * 0.85f, 1.1f, 2.6f);
            _walkPhase += dt * freq * Mathf.PI * 2f;
            if (_walkPhase > Mathf.PI * 200f) _walkPhase -= Mathf.PI * 200f;
            _walkBlend = Mathf.MoveTowards(_walkBlend, 1f, dt * 6f);
        }
        else
        {
            _walkBlend = Mathf.MoveTowards(_walkBlend, 0f, dt * 4f);
        }

        // Reset all joint targets to the snapshot pose first.
        for (int i = 0; i < _bodies.Count; i++)
            if (_bodies[i].joint != null) _bodies[i].joint.targetRotation = Quaternion.identity;

        // Torso drags keep the limbs hanging naturally: no drag-walk gait and no in-plane
        // arm/leg swing. Only a limb grab activates the gait / reach pose.
        float limbMotion = grabTorso ? 0f : 1f;
        float blend = _walkBlend * strength * limbMotion;
        float dir = _stageVel.x >= 0f ? 1f : -1f;
        float speedScale = Mathf.Clamp01((speedNorm - 0.06f) / 0.40f);
        float intensity = blend * speedScale;
        _dbgIntensity = intensity;
        float ampU = WalkUpperLegAmp * intensity;
        float ampK = WalkKneeAmp * intensity;
        float ampA = WalkArmAmp * intensity;
        float ampE = WalkElbowAmp * intensity;
        float swingL = dir * Mathf.Sin(_walkPhase);
        float swingR = -swingL;
        float gaitLegL = swingL * ampU;
        float gaitLegR = swingR * ampU;
        float gaitKneeL = Mathf.Max(0f, -swingL) * ampK;
        float gaitKneeR = Mathf.Max(0f, -swingR) * ampK;
        float gaitArmL = swingR * ampA;
        float gaitArmR = swingL * ampA;
        float gaitElbL = Mathf.Max(0f, -swingR) * ampE;
        float gaitElbR = Mathf.Max(0f, -swingL) * ampE;

        // ---- Pelvis tilt toward the drag direction ----------------------------------------
        // _leanAxis is the view axis (0,0,-1): a positive angle rolls the top toward screen right.
        float leanGain = grabLeg ? MaxLeanRollLegDeg : MaxLeanRollDeg;
        float leanTarget = _poseUpright ? px * leanGain : 0f;
        _leanRoll = Mathf.MoveTowards(_leanRoll, leanTarget, dt * 60f);

        // ---- Free limbs: gentle sagittal gait + in-screen-plane swing toward the pull ------
        // The model faces the camera, so rotations about the anatomical lateral axis happen in
        // depth (foreshortened); the visible reach toward the mouse is about _leanAxis.
        // SetJointWorldDelta applies the INVERSE of its worldDelta argument, and the pelvis
        // already rolled by +_leanRoll, so pass (_leanRoll - desiredWorldAngle) about _leanAxis.
        // AngleAxis takes DEGREES.
        float freeScale = (grabTorso ? 0f : 0.55f);
        float alphaArmL = (-px * (px >= 0f ? ArmSwingNearDeg : ArmSwingFarDeg)
                           - upP * ArmRaiseUpDeg
                           + downP * ArmRaiseDownDeg) * freeScale;
        float alphaArmR = (-px * (px < 0f ? ArmSwingNearDeg : ArmSwingFarDeg)
                           + upP * ArmRaiseUpDeg
                           - downP * ArmRaiseDownDeg) * freeScale;
        float alphaLegL = (-px * (px >= 0f ? LegSwingNearDeg : -LegSplitDeg)
                           - upP * LegFlareUpDeg) * freeScale;
        float alphaLegR = (-px * (px < 0f ? LegSwingNearDeg : -LegSplitDeg)
                           + upP * LegFlareUpDeg) * freeScale;

        if (!grabLeftLeg)
        {
            SetJointWorldDelta(HumanBodyBones.LeftUpperLeg,
                Quaternion.AngleAxis(_leanRoll - alphaLegL, _leanAxis) *
                Quaternion.AngleAxis(gaitLegL, _lateralAxis));
            SetJointWorldDelta(HumanBodyBones.LeftLowerLeg,
                Quaternion.AngleAxis(gaitKneeL, _lateralAxis));
        }
        if (!grabRightLeg)
        {
            SetJointWorldDelta(HumanBodyBones.RightUpperLeg,
                Quaternion.AngleAxis(_leanRoll - alphaLegR, _leanAxis) *
                Quaternion.AngleAxis(gaitLegR, _lateralAxis));
            SetJointWorldDelta(HumanBodyBones.RightLowerLeg,
                Quaternion.AngleAxis(gaitKneeR, _lateralAxis));
        }
        if (!grabRightArm)
        {
            SetJointWorldDelta(HumanBodyBones.RightUpperArm,
                Quaternion.AngleAxis(_leanRoll - alphaArmR, _leanAxis) *
                Quaternion.AngleAxis(gaitArmR, _lateralAxis));
            SetJointWorldDelta(HumanBodyBones.RightLowerArm,
                Quaternion.AngleAxis(-gaitElbR, _lateralAxis));
        }
        if (!grabLeftArm)
        {
            SetJointWorldDelta(HumanBodyBones.LeftUpperArm,
                Quaternion.AngleAxis(_leanRoll - alphaArmL, _leanAxis) *
                Quaternion.AngleAxis(gaitArmL, _lateralAxis));
            SetJointWorldDelta(HumanBodyBones.LeftLowerArm,
                Quaternion.AngleAxis(-gaitElbL, _lateralAxis));
        }

        // ---- Grabbed arm: shoulder trails opposite the drag so the arm reaches at the mouse --
        // All of this happens in the SCREEN PLANE (about _leanAxis). Previously the grabbed arm
        // was aimed in 3D and the body was flipped below the hand, making the arm point out of
        // the screen instead of toward the pointer. hips = cursor - (shoulder - hips + armDir*L).
        if (grabArm)
        {
            Vector2 rest2 = _armRestDir2.sqrMagnitude > 1e-6f ? _armRestDir2.normalized : Vector2.down;
            // Clamp the desired arm direction to a human shoulder range relative to the
            // hanging arm BEFORE blending: an upward drag must not throw the arm straight
            // overhead, it reaches outward toward the pointer within ArmReachMaxDeg.
            float restAng = Mathf.Atan2(rest2.x, -rest2.y) * Mathf.Rad2Deg;
            float wantAng = _pullDir.sqrMagnitude > 1e-6f
                ? Mathf.Atan2(_pullDir.x, -_pullDir.y) * Mathf.Rad2Deg
                : restAng;
            float reachAng = restAng + Mathf.Clamp(Mathf.DeltaAngle(restAng, wantAng),
                                                   -ArmReachMaxDeg, ArmReachMaxDeg);
            float reachRad = reachAng * Mathf.Deg2Rad;
            Vector2 reachDir = new Vector2(Mathf.Sin(reachRad), -Mathf.Cos(reachRad));
            Vector2 armDir = Vector2.Lerp(rest2, reachDir, _pullAmp);
            if (armDir.sqrMagnitude < 1e-6f) armDir = rest2;
            armDir.Normalize();
            // The shoulder-to-hips offset rolls with the pelvis; compensate so the arm's
            // world-plane direction stays armDir and the hand lands on the cursor.
            Vector2 shoulderOff = RotateLean2(_armShoulderOff2, _leanRoll);
            Vector2 hang2 = -(shoulderOff + armDir * _armLen2);
            float b = _pullAmp * _pullAmp * (3f - 2f * _pullAmp);
            _rootOffsetReachNow = Vector3.Lerp(
                _rootOffset0, new Vector3(hang2.x, hang2.y, _rootOffset0.z), b);
            // Desired world angle about _leanAxis is -SignedAngle(rest2, armDir). The joint
            // drive inverts its argument and the torso already rolled by _leanRoll, so pass
            // (_leanRoll + SignedAngle(rest2, armDir)) to land the arm on armDir.
            float wantDelta = Mathf.Clamp(-Vector2.SignedAngle(rest2, armDir), -ArmReachMaxDeg, ArmReachMaxDeg);
            float delta = _leanRoll - wantDelta;
            if (Mathf.Abs(delta) > 0.01f)
            {
                HumanBodyBones armType = grabLeftArm ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
                SetJointWorldDelta(armType, Quaternion.AngleAxis(delta, _leanAxis));
            }
            _kneeBendDeg = 0f; _hipsDrop = 0f; _hipFlexNow = 0f; _kneeFlexNow = 0f;
        }
        // ---- Grabbed leg: lifted toward the mouse in the SCREEN PLANE with a natural knee ---
        else if (grabLeg && _bendLeg >= 0 && _bendLeg < 2)
        {
            bool bendLeft = _bendLeg == 0;
            float side = bendLeft ? 1f : -1f;    // +1 = left leg (screen right), -1 = right leg
            // Angle about _leanAxis whose hanging direction (-sin a, -cos a) equals pullDir.
            // This never cancels the horizontal and upward terms, so any diagonal drag lifts
            // the leg toward exactly where the mouse is going.
            // Continuous outward bias on upward drags: left leg (screen right) lifts to the
            // right-up, right leg to the left-up, so atan2 never flips across +-180.
            Vector2 legDir = new Vector2(px + side * 0.22f * upP, py);
            if (legDir.sqrMagnitude < 1e-6f) legDir = new Vector2(side * 0.22f, 1f);
            legDir.Normalize();
            float rawA = Mathf.Atan2(-legDir.x, -legDir.y) * Mathf.Rad2Deg;
            // Horizontal drags bend the knee instead of swinging the whole leg out sideways;
            // only an upward pull raises the thigh toward the pointer.
            float maxLift = Mathf.Lerp(DraggedLegHorizLiftDeg, DraggedLegLiftMaxDeg, upP);
            float alphaDeg = Mathf.Clamp(rawA, -maxLift, maxLift) * _legBend;
            float liftFactor = Mathf.Clamp01(Mathf.Abs(rawA) / 50f);
            float foldDeg = DraggedKneeFoldDeg * _legBend * liftFactor;
            float shinSign = Mathf.Abs(alphaDeg) > 1f ? Mathf.Sign(alphaDeg) : -side;
            float shinDeg = alphaDeg - shinSign * foldDeg;
            // Small anatomical forward hip/knee flexion keeps the knee bending the natural way.
            float dKnee = Mathf.Min(MaxKneeBendDeg, _legKneeRoom[_bendLeg]) * _legBend * 0.45f;
            float dHip = Mathf.Min(Mathf.Min(MaxHipBendDeg, _legHipRoom[_bendLeg]), dKnee * 0.88f) * liftFactor;
            HumanBodyBones upperType = bendLeft ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg;
            HumanBodyBones lowerType = bendLeft ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
            // The joint drive inverts its worldDelta argument and the pelvis already rolled by
            // +_leanRoll, so pass (_leanRoll - desiredWorldAngle) to make the real thigh/shin
            // angles equal alphaDeg/shinDeg used by footRel below.
            Quaternion thighR = Quaternion.AngleAxis(_leanRoll - alphaDeg, _leanAxis) *
                                Quaternion.AngleAxis(-dHip - DraggedHipSagittalDeg * _legBend, _lateralAxis);
            Quaternion shinR = Quaternion.AngleAxis(_leanRoll - shinDeg, _leanAxis) *
                               Quaternion.AngleAxis(dKnee, _lateralAxis);
            _dbgHipR = thighR; _dbgKneeR = shinR;
            SetJointWorldDelta(upperType, thighR);
            SetJointWorldDelta(lowerType, shinR);
            _kneeBendDeg = dKnee + foldDeg;
            float h0 = _legHip0[_bendLeg] * Mathf.Deg2Rad;
            float k0 = _legKnee0[_bendLeg] * Mathf.Deg2Rad;
            float h1 = h0 + dHip * Mathf.Deg2Rad;
            float k1 = k0 + dKnee * Mathf.Deg2Rad;
            float reach0 = _legThighLen[_bendLeg] * Mathf.Cos(h0) + _legShinLen[_bendLeg] * Mathf.Cos(h0 - k0);
            float reach1 = _legThighLen[_bendLeg] * Mathf.Cos(h1) + _legShinLen[_bendLeg] * Mathf.Cos(h1 - k1);
            _hipsDrop = Mathf.Max(0f, reach0 - reach1);
            _hipFlexNow = HipFlexAngle(bendLeft);
            _kneeFlexNow = KneeFlexAngle(bendLeft);
            // Screen-plane foot position relative to the hips; hips = cursor - that.
            float aR = alphaDeg * Mathf.Deg2Rad;
            float sR = shinDeg * Mathf.Deg2Rad;
            float T = _legThighLen[_bendLeg];
            float S2 = _legShinLen[_bendLeg];
            Vector2 footRel = new Vector2(T * (-Mathf.Sin(aR)) + S2 * (-Mathf.Sin(sR)),
                                          T * (-Mathf.Cos(aR)) + S2 * (-Mathf.Cos(sR)));
            float b = _legBend * _legBend * (3f - 2f * _legBend);
            _rootOffsetReachNow = Vector3.Lerp(
                _rootOffset0, new Vector3(-footRel.x, -footRel.y, _rootOffset0.z), b);
        }
        else
        {
            _kneeBendDeg = 0f; _hipsDrop = 0f; _hipFlexNow = 0f; _kneeFlexNow = 0f;
            // Torso grab: small waist lift and trailing offset so the body leans toward the
            // drag direction while the arms/legs simply hang.
            Vector3 trail = new Vector3(-px, -py, 0f) * (unit * 0.18f * _pullAmp)
                          + Vector3.up * (unit * 0.06f * _pullAmp);
            _rootOffsetReachNow = _rootOffset0 + trail;
        }

        // Head and eyes stay level facing the screen: counter-rotate the neck against the
        // pelvis roll / forward pitch so dragging never tilts or turns the head.
        _lookYaw = 0f;
        _lookPitch = 0f;
        _torsoPitch = grabTorso ? TorsoPitchDeg * _pullAmp : 0f;
        Quaternion bodyRot = Quaternion.AngleAxis(_torsoPitch, _lateralAxis) *
                             Quaternion.AngleAxis(_leanRoll, _leanAxis);
        _desiredHipsRot = bodyRot * _rootTargetRot;
        // SetJointWorldDelta applies the inverse of its argument: passing bodyRot cancels the
        // parent rotation exactly, keeping the head at the snapshot screen-facing rotation.
        SetJointWorldDelta(HumanBodyBones.Neck, bodyRot);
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
        Vector3 lookDir = _faceForwardAxis;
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

    private static Vector2 Screen2(Vector3 v, Vector3 camRight, Vector3 camUp)
    {
        return new Vector2(Vector3.Dot(v, camRight), Vector3.Dot(v, camUp));
    }

    /// <summary>
    /// Rotate a screen-plane vector by deg about _leanAxis (positive rolls up toward screen
    /// right): x' = x*cos + y*sin, y' = -x*sin + y*cos.
    /// </summary>
    private static Vector2 RotateLean2(Vector2 v, float deg)
    {
        float r = deg * Mathf.Deg2Rad;
        float c = Mathf.Cos(r), s = Mathf.Sin(r);
        return new Vector2(v.x * c + v.y * s, -v.x * s + v.y * c);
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
            {
                bool grabbedArm = (_part == PetBodyPart.LeftArm || _part == PetBodyPart.LeftHand)
                    ? type == HumanBodyBones.LeftUpperArm
                    : (_part == PetBodyPart.RightArm || _part == PetBodyPart.RightHand) &&
                      type == HumanBodyBones.RightUpperArm;
                // The grabbed arm reaches toward the cursor in the screen plane (joint Z =
                // view axis). Keep the swing cone inside human shoulder range: the previous
                // 160 deg cone let the arm rotate overhead / behind the back when dragged.
                if (grabbedArm) { lowX = -100f; highX = 60f; limY = 35f; limZ = 82f; return; }
                lowX = -100f; highX = 60f; limY = 35f; limZ = 55f; return;
            }
            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm:
            {
                float flex = Mathf.Clamp(ElbowFlexAngle(type == HumanBodyBones.LeftLowerArm), 0f, 130f);
                lowX = -(140f - flex);
                highX = flex + 12f;
                limY = 25f; limZ = 12f;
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
                limY = 30f;
                // Dragged leg: it lifts sideways in the screen plane toward the drag direction,
                // which is rotation about the view axis = the joint's Z (abduction) axis.
                // A <= 80 deg cone keeps the leg from doing a full split.
                bool draggedLeg = (_bendLeg == 0 && type == HumanBodyBones.LeftUpperLeg) ||
                                  (_bendLeg == 1 && type == HumanBodyBones.RightUpperLeg);
                limZ = draggedLeg ? 80f : 45f;
                return;
            }
            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg:
            {
                float flex = Mathf.Clamp(KneeFlexAngle(type == HumanBodyBones.LeftLowerLeg), 0f, 130f);
                lowX = -(flex + 8f);      // straighten (plus a little hyperextension)
                highX = 135f - flex;      // bend up to 135 deg total
                bool draggedKnee = (_bendLeg == 0 && type == HumanBodyBones.LeftLowerLeg) ||
                                   (_bendLeg == 1 && type == HumanBodyBones.RightLowerLeg);
                limY = draggedKnee ? 15f : 8f;
                // In-plane knee fold of the raised dragged leg (about the view axis = joint Z).
                limZ = draggedKnee ? 55f : 6f;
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

    private Vector3 ApplyUprightPose(Vector3 grabPoint)
    {
        var hips = _rig.GetBoneTransform(HumanBodyBones.Hips);
        var chest = _rig.GetBoneTransform(HumanBodyBones.Chest);
        if (chest == null) chest = _rig.GetBoneTransform(HumanBodyBones.Spine);
        var head = _rig.GetBoneTransform(HumanBodyBones.Head);
        var leftArm = _rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var rightArm = _rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        if (hips == null) return grabPoint;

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
        Quaternion delta = targetBasis * Quaternion.Inverse(curBasis);
        float angle = Quaternion.Angle(Quaternion.identity, delta);
        if (angle < 0.05f) return grabPoint;

        // Rotate every humanoid bone rigidly about the pelvis pivot. Non-bone children (hair,
        // accessories, mesh attachments) inherit from their bone transforms automatically.
        var transforms = new List<Transform>();
        var oldPos = new List<Vector3>();
        var oldRot = new List<Quaternion>();
        for (int i = 0; i < UprightBoneTypes.Length; i++)
        {
            var t = _rig.GetBoneTransform(UprightBoneTypes[i]);
            if (t == null) continue;
            transforms.Add(t);
            oldPos.Add(t.position);
            oldRot.Add(t.rotation);
        }
        // Pivot around the grabbed surface point so the limb the user is holding stays exactly
        // under the cursor while the rest of the body swings upright around it.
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
        _leftEyeRestRot = _leftEyeBone != null ? _leftEyeBone.localRotation : Quaternion.identity;
        _rightEyeRestRot = _rightEyeBone != null ? _rightEyeBone.localRotation : Quaternion.identity;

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
            // anatomical limits but its target stays neutral so the head faces the screen; the
            // head joint stays locked to the neck so eyes+head aim as one unit.
            bool rigidTorso = b.type == HumanBodyBones.Spine || b.type == HumanBodyBones.Chest ||
                              b.type == HumanBodyBones.Head;
            if (b.type == HumanBodyBones.Neck)
            {
                // Tight limits + strong drive keep the head level facing the screen; only the
                // small counter-rotation against the pelvis roll/pitch is permitted.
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
        // Screen-plane arm geometry at grab time: used to place the shoulder opposite the drag
        // so the grabbed arm points at the cursor IN the screen plane (never into depth).
        bool armGrabPre = part == PetBodyPart.LeftArm || part == PetBodyPart.LeftHand ||
                          part == PetBodyPart.RightArm || part == PetBodyPart.RightHand;
        Vector3 camR = _cam != null ? _cam.transform.right : Vector3.right;
        Vector3 camU = _cam != null ? _cam.transform.up : Vector3.up;
        if (armGrabPre)
        {
            bool leftArmPre = part == PetBodyPart.LeftArm || part == PetBodyPart.LeftHand;
            var uaT = _rig.GetBoneTransform(leftArmPre ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            var laT = _rig.GetBoneTransform(leftArmPre ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            var hdT = _rig.GetBoneTransform(leftArmPre ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            if (uaT != null && laT != null && hdT != null)
            {
                Vector2 dir2 = Screen2(laT.position - uaT.position, camR, camU);
                if (dir2.sqrMagnitude > 1e-8f) _armRestDir2 = dir2.normalized;
                Vector3 grabPt = _grabRb != null ? _grabRb.worldCenterOfMass : hdT.position;
                _armLen2 = Mathf.Max(0.05f, Screen2(grabPt - uaT.position, camR, camU).magnitude);
                _armShoulderOff2 = Screen2(uaT.position - hipsT.position, camR, camU);
            }
            else
            {
                _armRestDir2 = Vector2.down;
                _armLen2 = _ruler * 0.55f;
                _armShoulderOff2 = new Vector2(0f, _ruler * 0.72f);
            }
        }
        else
        {
            _armRestDir2 = Vector2.down;
            _armLen2 = 0f;
            _armShoulderOff2 = Vector2.zero;
        }
        _rootTargetRot = _hipsRb.rotation;
        _desiredHipsRot = _rootTargetRot;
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
        _torsoPitch = 0f;
        _pullDir = Vector2.zero;
        _pullAmp = 0f;
        _holdAmp = 0f;
        _dbgPull = Vector2.zero;
        _rootOffset0 = Vector3.zero;
        _rootOffsetReachNow = Vector3.zero;
        _armRestDir2 = Vector2.down;
        _armShoulderOff2 = Vector2.zero;
        _armLen2 = 0f;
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
