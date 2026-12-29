using System;
using UnityEngine;
using UniVRM10;
using VRM;

/// <summary>
/// Locks every avatar's eye bones at the model's own rest angle so the pupils never rotate
/// independently: they only turn with the head. Works for any VRM0 / VRM1 / baked model without
/// per-model configuration or hardcoded angles - a model whose eyes are naturally offset keeps
/// that exact offset, and a model with neutral eyes keeps neutral eyes.
///
/// Gaze sources silenced here:
///   - AvatarMouseTracking's former cursor eye drive (removed);
///   - VRM1 Vrm10Instance.LookAtTarget / Runtime.LookAt.LookAtInput (bone or expression lookAt);
///   - VRM0 VRMLookAtHead.Target (bone or blendshape lookAt);
///   - PetRagdollController's former identity eye reset (removed).
///
/// Runs after Vrm10Instance's DefaultExecutionOrder(11000) so VRM runtime look-at updates in
/// Update/LateUpdate cannot leave the eyes rotated on this frame.
/// </summary>
[DefaultExecutionOrder(12000)]
public class PetEyeGazeLock : MonoBehaviour
{
    private Animator animator;
    private Transform leftEye, rightEye;
    private Quaternion leftRest = Quaternion.identity, rightRest = Quaternion.identity;
    private Vrm10Instance vrm10;
    private VRMLookAtHead vrm0LookAt;
    private bool bound;
    private bool logged;

    /// <summary>Used by VRMLoader's reflection-based component injection.</summary>
    public void SetAnimator(Animator anim) { if (anim != null) animator = anim; }

    void Awake()
    {
        Bind();
    }

    void Start()
    {
        if (!bound) Bind();
    }

    /// <summary>
    /// Captures the eye bones' local rotation relative to their parent (normally the head) as
    /// the model's rest angle, and disables VRM gaze drivers at the source.
    /// </summary>
    public void Bind()
    {
        if (animator == null) animator = GetComponent<Animator>() ?? GetComponentInParent<Animator>();
        if (animator == null) return;

        FindEyeBones(animator, out leftEye, out rightEye);
        if (leftEye != null) leftRest = leftEye.localRotation;
        if (rightEye != null) rightRest = rightEye.localRotation;

        vrm10 = GetComponentInChildren<Vrm10Instance>(true) ?? GetComponentInParent<Vrm10Instance>();
        vrm0LookAt = GetComponentInChildren<VRMLookAtHead>(true) ?? GetComponentInParent<VRMLookAtHead>();
        if (vrm0LookAt != null)
        {
            vrm0LookAt.Target = null;
            vrm0LookAt.enabled = false;
        }
        SilenceVrmGaze();
        bound = true;

        if (!logged)
        {
            logged = true;
            Debug.Log("[PetEyeGazeLock] eye gaze fixed to head: bones=" +
                      (leftEye != null ? leftEye.name : "none") + "/" +
                      (rightEye != null ? rightEye.name : "none") +
                      " vrm1=" + (vrm10 != null) + " vrm0LookAt=" + (vrm0LookAt != null));
        }
    }

    void LateUpdate()
    {
        if (!bound)
        {
            Bind();
            if (!bound) return;
        }
        SilenceVrmGaze();
        RestoreEye(leftEye, leftRest);
        RestoreEye(rightEye, rightRest);
    }

    private void SilenceVrmGaze()
    {
        if (vrm10 != null)
        {
            if (vrm10.LookAtTarget != null) vrm10.LookAtTarget = null;
            var runtime = vrm10.Runtime;
            var look = runtime != null ? runtime.LookAt : null;
            if (look != null &&
                (look.LookAtInput.YawPitch.HasValue || look.LookAtInput.WorldPosition.HasValue))
                look.LookAtInput = default;
        }
        if (vrm0LookAt != null && vrm0LookAt.Target != null) vrm0LookAt.Target = null;
    }

    private static void RestoreEye(Transform eye, Quaternion rest)
    {
        if (eye == null) return;
        if (Mathf.Abs(Quaternion.Dot(eye.localRotation, rest)) < 0.999999f)
            eye.localRotation = rest;
    }

    /// <summary>
    /// Model-agnostic eye bone discovery: humanoid eye bones first, then a conservative name
    /// fallback (skipping helper transforms). Shared by the pet behaviours so every system
    /// agrees on which bones are the eyeballs.
    /// </summary>
    public static void FindEyeBones(Animator anim, out Transform left, out Transform right)
    {
        left = right = null;
        if (anim == null) return;
        left = anim.GetBoneTransform(HumanBodyBones.LeftEye);
        right = anim.GetBoneTransform(HumanBodyBones.RightEye);
        if (left != null && right != null) return;

        foreach (var t in anim.GetComponentsInChildren<Transform>(true))
        {
            if (t == null) continue;
            string n = t.name.ToLowerInvariant();
            if (n.Contains("driver") || n.Contains("center") || n.Contains("look_at") || n.Contains("lookat")) continue;
            bool isLeft = n.Contains("lefteye") || n.Contains("eye.l") || n.Contains("eye_l") || n.Contains("left_eye");
            bool isRight = n.Contains("righteye") || n.Contains("eye.r") || n.Contains("eye_r") || n.Contains("right_eye");
            if (left == null && isLeft) left = t;
            else if (right == null && isRight) right = t;
        }
    }
}
