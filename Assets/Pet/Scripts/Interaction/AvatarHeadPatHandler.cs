using System.Linq;
using UnityEngine;

/// <summary>
/// Head-pat interaction, ported from the Mate Engine reference and adapted to the
/// full-desktop transparent host used by this project.
///
/// While the pointer is held over the character's head, a spring-bone collider follows the
/// cursor (VRM 0.x and 1.0) and the "HairStroke" animator bool drives the Head Pat state,
/// so the character leans into the touch. A short Joy/Fun expression is layered on top so the
/// reaction is visible even on avatars whose Head Pat clip is subtle.
///
/// Hit testing is proportional to the head→hips distance instead of a fixed pixel radius, so
/// it stays correct when the pet is zoomed or moved to a high-DPI monitor.
/// </summary>
public class AvatarHeadPatHandler : MonoBehaviour
{
    [Header("Settings")]
    public float mouseColliderRadius = 0.04f;
    [Tooltip("Head hit radius as a fraction of the head→hips screen distance.")]
    [Range(0.1f, 1.5f)] public float headHitScale = 0.62f;
    public bool enableHeadPat = true;

    private Animator avatarAnimator;
    private Camera mainCamera;
    private GameObject mouseColliderObj;
    private VRM.VRMSpringBoneColliderGroup mouseSpringColliderGroupVRM0;
    private UniVRM10.VRM10SpringBoneColliderGroup mouseSpringColliderGroupVRM1;
    private UniVRM10.VRM10SpringBoneCollider mouseSpringColliderVRM1;
    private static readonly int HairStrokeHash = Animator.StringToHash("HairStroke");
    private bool hasHairStrokeParam;
    private UniversalBlendshapes blendshapes;
    private PetBodyDragHandle dragHandle;
    private float dragHandleLookup;

    // Last frame the touch was active, exposed for the self test.
    private bool touching;
    public bool IsTouching { get { return touching; } }
    public static AvatarHeadPatHandler Instance { get; private set; }

    /// <summary>Used by VRMLoader's reflection-based component injection.</summary>
    public void SetAnimator(Animator anim) { avatarAnimator = anim; }

    void Awake()
    {
        Instance = this;
        avatarAnimator = GetComponent<Animator>();
        mainCamera = Camera.main;
        RefreshParams();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void RefreshParams()
    {
        hasHairStrokeParam = avatarAnimator != null && AnimatorHasBool(avatarAnimator, "HairStroke");
        blendshapes = GetComponent<UniversalBlendshapes>();
        if (blendshapes == null)
            blendshapes = GetComponentInChildren<UniversalBlendshapes>(true);
    }

    void Update()
    {
        if (!enableHeadPat || avatarAnimator == null || mainCamera == null)
        {
            EndTouch();
            return;
        }

        // Re-resolve expressions after a runtime VRM swap (the component may be injected later).
        if (blendshapes == null) RefreshParams();

        // A single click must always give feedback, even if it turns into a drag. The press
        // edge is sampled independently of the held state so a quick tap is never lost.
        bool clickedHead = Input.GetMouseButtonDown(0) && IsPointerNearHead() && !IsWindowDragging();
        if (clickedHead)
        {
            if (blendshapes != null)
            {
                blendshapes.Joy = 0.85f;          // smile
                blendshapes.Fun = 0.55f;          // playful squint
            }
        }

        bool wantTouch = Input.GetMouseButton(0) && IsPointerNearHead();
        if (wantTouch && !IsWindowDragging())
        {
            if (!touching)
            {
                touching = true;
                if (hasHairStrokeParam) avatarAnimator.SetBool(HairStrokeHash, true);
            }
            HandleSpringBoneTouch();
        }
        else
        {
            EndTouch();
        }
    }

    private void EndTouch()
    {
        if (touching && blendshapes != null)
        {
            // UniversalBlendshapes fades these back to zero on its own; clearing here avoids
            // holding the expression after the pointer leaves.
            blendshapes.Joy = 0f;
            blendshapes.Fun = 0f;
        }
        touching = false;
        Cleanup();
        if (hasHairStrokeParam && avatarAnimator != null)
            avatarAnimator.SetBool(HairStrokeHash, false);
    }

    bool AnimatorHasBool(Animator anim, string name)
    {
        foreach (var p in anim.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && p.name == name)
                return true;
        return false;
    }

    /// <summary>
    /// <see cref="PetBodyDragHandle"/> is created at runtime with the UI canvas, so it is
    /// looked up lazily (and re-tried once a second while it does not exist yet).
    /// </summary>
    bool IsWindowDragging()
    {
        if (dragHandle == null)
        {
            if (Time.unscaledTime < dragHandleLookup) return false;
            dragHandleLookup = Time.unscaledTime + 1f;
            dragHandle = FindObjectOfType<PetBodyDragHandle>();
            if (dragHandle == null) return false;
        }
        return dragHandle.IsDragging;
    }

    /// <summary>Head hit test proportional to the character's on-screen size.</summary>
    bool IsPointerNearHead()
    {
        var head = avatarAnimator.GetBoneTransform(HumanBodyBones.Head);
        if (head == null) return false;

        Vector3 headScreen = mainCamera.WorldToScreenPoint(head.position);
        if (headScreen.z <= 0) return false;

        float ruler = PetHitTest.HeadToHipsPixels(mainCamera, avatarAnimator);
        float radius = ruler > 2f ? ruler * headHitScale : 90f;
        Vector2 delta = (Vector2)Input.mousePosition - (Vector2)headScreen;
        return delta.magnitude <= radius;
    }

    void HandleSpringBoneTouch()
    {
        if (mouseColliderObj == null)
        {
            mouseColliderObj = new GameObject("MouseSpringBoneCollider");
            mouseColliderObj.hideFlags = HideFlags.HideAndDontSave;

            // VRM 0.x
            var vrmSpringBones = avatarAnimator.GetComponentsInChildren<VRM.VRMSpringBone>();
            if (vrmSpringBones != null && vrmSpringBones.Length > 0)
            {
                mouseSpringColliderGroupVRM0 = mouseColliderObj.AddComponent<VRM.VRMSpringBoneColliderGroup>();
                var sc = new VRM.VRMSpringBoneColliderGroup.SphereCollider
                {
                    Offset = Vector3.zero,
                    Radius = mouseColliderRadius
                };
                mouseSpringColliderGroupVRM0.Colliders = new[] { sc };
                foreach (var sb in vrmSpringBones)
                {
                    var list = sb.ColliderGroups?.ToList() ?? new System.Collections.Generic.List<VRM.VRMSpringBoneColliderGroup>();
                    if (!list.Contains(mouseSpringColliderGroupVRM0))
                    {
                        list.Add(mouseSpringColliderGroupVRM0);
                        sb.ColliderGroups = list.ToArray();
                    }
                }
            }

            // VRM 1.0
            var vrm10SpringBones = avatarAnimator.GetComponentsInChildren<UniVRM10.VRM10SpringBoneJoint>();
            if (vrm10SpringBones != null && vrm10SpringBones.Length > 0)
            {
                mouseSpringColliderGroupVRM1 = mouseColliderObj.AddComponent<UniVRM10.VRM10SpringBoneColliderGroup>();
                mouseSpringColliderGroupVRM1.Name = "MouseColliderGroup";
                mouseSpringColliderGroupVRM1.Colliders = new System.Collections.Generic.List<UniVRM10.VRM10SpringBoneCollider>();
                mouseSpringColliderVRM1 = mouseColliderObj.AddComponent<UniVRM10.VRM10SpringBoneCollider>();
                mouseSpringColliderVRM1.ColliderType = UniVRM10.VRM10SpringBoneColliderTypes.Sphere;
                mouseSpringColliderVRM1.Offset = Vector3.zero;
                mouseSpringColliderVRM1.Radius = mouseColliderRadius;
                mouseSpringColliderGroupVRM1.Colliders.Add(mouseSpringColliderVRM1);

                var vrm10Root = avatarAnimator.GetComponentInParent<UniVRM10.Vrm10Instance>();
                if (vrm10Root != null && vrm10Root.SpringBone != null &&
                    !vrm10Root.SpringBone.ColliderGroups.Contains(mouseSpringColliderGroupVRM1))
                {
                    vrm10Root.SpringBone.ColliderGroups.Add(mouseSpringColliderGroupVRM1);
                }
            }
        }

        // Move collider to the cursor at the head's depth.
        var headBone = avatarAnimator.GetBoneTransform(HumanBodyBones.Head);
        float zDist = 1.0f;
        if (headBone != null)
        {
            Vector3 headScreen = mainCamera.WorldToScreenPoint(headBone.position);
            zDist = Mathf.Max(0.4f, headScreen.z);
        }
        Vector3 mouse = Input.mousePosition;
        mouse.z = zDist;
        mouseColliderObj.transform.position = mainCamera.ScreenToWorldPoint(mouse);
    }

    void Cleanup()
    {
        if (mouseColliderObj == null) return;

        if (mouseSpringColliderGroupVRM0 != null && avatarAnimator != null)
        {
            foreach (var sb in avatarAnimator.GetComponentsInChildren<VRM.VRMSpringBone>())
            {
                var list = sb.ColliderGroups?.ToList() ?? new System.Collections.Generic.List<VRM.VRMSpringBoneColliderGroup>();
                if (list.Remove(mouseSpringColliderGroupVRM0))
                    sb.ColliderGroups = list.ToArray();
            }
        }
        if (mouseSpringColliderGroupVRM1 != null)
        {
            var vrm10Root = avatarAnimator.GetComponentInParent<UniVRM10.Vrm10Instance>();
            if (vrm10Root != null && vrm10Root.SpringBone != null)
                vrm10Root.SpringBone.ColliderGroups.Remove(mouseSpringColliderGroupVRM1);
        }

        Destroy(mouseColliderObj);
        mouseColliderObj = null;
        mouseSpringColliderGroupVRM0 = null;
        mouseSpringColliderGroupVRM1 = null;
        mouseSpringColliderVRM1 = null;
    }

    void OnDisable()
    {
        EndTouch();
    }
}
