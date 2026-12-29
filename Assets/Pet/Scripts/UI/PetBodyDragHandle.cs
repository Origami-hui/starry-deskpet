using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.EventSystems;
using Kirurobo;

/// <summary>
/// Grabs the window only when the pointer is genuinely on the character.
///
/// The canvas needs a full-rect raycast target for a left-drag to reach Unity at all, so
/// <see cref="UniWindowMoveHandle"/> would start dragging from any transparent pixel — the
/// user would feel the window even though they cannot see it. This handle keeps the same
/// mechanics (cursor delta, Y locked while sitting on a taskbar/window) but rejects a press
/// that does not land on the skeleton.
/// </summary>
public class PetBodyDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerUpHandler
{
    [Tooltip("While sitting on a taskbar or a window edge, only slide horizontally.")]
    public bool lockYWhileSitting = true;

    [Range(0f, 100f)] public float dragSmooth = 0f;

    public bool IsDragging { get { return dragging; } }

    /// <summary>True while the drag is driven by the P0 active-ragdoll controller.</summary>
    public bool IsRagdollDragging { get { return ragdollDragging; } }

    /// <summary>Which body region the current ragdoll drag grabbed (None in window-drag mode).</summary>
    public PetBodyPart RagdollPart { get; private set; }

    /// <summary>True while any pet window is being carried. Read by the reach IK to stand down.</summary>
    public static bool IsDragActive { get; private set; }

    /// <summary>Self-test hook: drives the flag without a real pointer drag.</summary>
    public static void DebugSetDragActive(bool value) { IsDragActive = value; }

    private UniWindowController win;
    // The pet no longer lives in a small OS window; its position is a logical rectangle inside
    // the stable full-desktop host. Fall back to the old window position if the layout is absent.
    private Vector2 PetOrigin
    {
        get
        {
            var layout = PetWindowLayout.Instance;
            if (layout != null) return layout.PetOrigin;
            return win != null ? win.windowPosition : Vector2.zero;
        }
        set
        {
            var layout = PetWindowLayout.Instance;
            if (layout != null) layout.PetOrigin = value;
            else if (win != null) win.windowPosition = value;
        }
    }

    private bool dragging;
    // P0 active-ragdoll drag: the Animator is suspended, the body follows the grabbed limb.
    private bool ragdollDragging;
    private PetRagdollController ragdoll;
    private float ragdollStartTime;
#if UNITY_STANDALONE_WIN
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
#endif
    // While an edge-hide sequence owns the pet the drag target is pinned to the snapped
    // origin; the pointer can keep moving (or be released) without pulling it away.
    private bool pinned;
    private Vector2 pinnedOrigin;
    // Last cursor sample in the plugin's coordinate system (Y UP from the main monitor's
    // bottom-left). Only the INCREMENT crosses into the layout's Y-DOWN desktop coordinates -
    // see OnDrag. Keeping an absolute grab offset across the two coordinate systems was the
    // source of the vertical mirroring and the jump on the first drag frame.
    private Vector2 lastCursor;
    private Vector2 dragTarget;
    private Vector2 dragVel;
    private bool hitTestWas;
    private bool hitTestStored;

    private Animator rig;
    private bool hasSitParam;
    private Vector2 dragStartPos;

    private const float MaxSmoothTime = 0.35f;
    private static readonly int IsWindowSitHash = Animator.StringToHash("isWindowSit");

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left) return;

        if (win == null) win = PetWindowBootstrap.Controller;
        if (win == null) win = FindObjectOfType<UniWindowController>();
        if (win == null) return;

        RefreshRig();

        // P0 active-ragdoll path. Try the OS cursor first (the EventSystem position can lag on
        // transparent pixels), then the event position as a fallback. If the ragdoll refuses
        // (non-humanoid etc.) the original whole-window carry below still runs unchanged.
        bool ragdollStarted = false;
        Camera cam = Camera.main;
        if (cam == null) cam = FindObjectOfType<Camera>();
        if (PetRagdollSettings.Enabled && rig != null && cam != null)
        {
            Vector2 cursorPx = AvatarMouseTracking.ScreenCursor(cam);
            PetBodyPart part;
            Transform bone;
            Vector3 world;
            bool hit = PetHitTest.TryHitPart(cam, rig, cursorPx, out part, out bone, out world);
            if (!hit) hit = PetHitTest.TryHitPart(cam, rig, eventData.position, out part, out bone, out world);
            if (hit)
            {
                ragdoll = PetRagdollController.Ensure(rig);
                string err = "";
                bool began = false;
                try
                {
                    began = ragdoll != null &&
                            ragdoll.Begin(rig, cam, PetWindowLayout.Instance, part, bone, world, cursorPx, out err);
                }
                catch (System.Exception ex)
                {
                    err = ex.Message;
                    Debug.LogException(ex);
                }
                if (began)
                {
                    ragdollStarted = true;
                    ragdollDragging = true;
                    ragdollStartTime = Time.unscaledTime;
                    RagdollPart = part;
                }
                else
                {
                    Debug.LogWarning("[RagdollDrag] begin failed: " + err);
                    if (ragdoll != null) ragdoll.Abort();
                }
            }
        }
        if (!ragdollStarted && !OnPet(eventData.position)) return;

        lastCursor = win.cursorPosition;

        if (!dragging)
        {
            hitTestWas = win.isHitTestEnabled;
            hitTestStored = true;
            // Drop the per-pixel hit test for the duration of the drag, otherwise the pointer
            // crossing a transparent pixel would hand the mouse back to the desktop.
            win.isHitTestEnabled = false;
            win.isClickThrough = false;
        }

        dragging = true;
        IsDragActive = true;
        pinned = false;
        dragVel = Vector2.zero;
        dragTarget = PetOrigin;
        dragStartPos = PetOrigin;
        if (!ragdollStarted) { ragdollDragging = false; RagdollPart = PetBodyPart.None; }
        PetAudio.DragStart();
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!dragging || win == null || pinned || ragdollDragging) return;
        if (eventData.button != PointerEventData.InputButton.Left) return;

        // A window-snap sit pins the pet to a window edge, so Y is locked. The taskbar-lay pose
        // does NOT move the window - the camera places the character - so dragging must stay free
        // in both axes or the pet could never be pulled off the taskbar.
        bool lockY = lockYWhileSitting && rig != null && hasSitParam &&
                     rig.GetBool(IsWindowSitHash) && !PetTaskbarLay.Active;

        Vector2 cursor = win.cursorPosition;
        Vector2 delta = cursor - lastCursor;   // plugin space: Y UP
        lastCursor = cursor;

        // UniWindowController reports the cursor with Y UP from the main monitor's bottom-left
        // (documented in its README). petOrigin / the drag target are virtual-desktop pixels
        // with Y DOWN from the top-left. Mixing the two as an absolute offset used to mirror
        // vertical drags and add ~2*screen-height of error; only a delta is portable across
        // coordinate systems, and its Y has to be flipped.
        dragTarget += new Vector2(delta.x, -delta.y);
        if (lockY) dragTarget.y = dragStartPos.y;
    }

    public void OnEndDrag(PointerEventData eventData) { EndDragging(); }
    public void OnPointerUp(PointerEventData eventData) { EndDragging(); }

    void Update()
    {
        if (!dragging || win == null) return;

        if (ragdollDragging)
        {
            // The ragdoll can end on its own mid-gesture (instability abort, build failure,
            // edge pin). Hand the rest of the still-held drag to the normal window carry
            // instead of leaving the handled gesture pointing at a dead controller, which
            // used to freeze the pet in mid-air until the mouse was released.
            if (ragdoll == null || !ragdoll.Busy)
            {
                ragdollDragging = false;
                RagdollPart = PetBodyPart.None;
                lastCursor = win != null ? win.cursorPosition : Vector2.zero;
                dragTarget = PetOrigin;
                dragStartPos = PetOrigin;
                dragVel = Vector2.zero;
                return;
            }
            Camera cam = Camera.main;
            if (cam == null) cam = FindObjectOfType<Camera>();
            Vector2 cursorPx = cam != null ? AvatarMouseTracking.ScreenCursor(cam) : (Vector2)Input.mousePosition;
            try
            {
                ragdoll.Tick(cursorPx);
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogWarning("[RagdollDrag] tick failed, falling back to window carry");
                ragdoll.Abort();
                ragdollDragging = false;
                RagdollPart = PetBodyPart.None;
                lastCursor = win != null ? win.cursorPosition : Vector2.zero;
                dragTarget = PetOrigin;
                dragStartPos = PetOrigin;
                dragVel = Vector2.zero;
                return;
            }
            // Once the drag is owned by the ragdoll the cursor can outrun the compact host
            // window, so do not rely on the UI release event alone: poll the OS button state.
            if (Time.unscaledTime - ragdollStartTime > 0.05f && !LeftButtonHeld())
                EndDragging();
            return;
        }

        if (pinned)
        {
            PetOrigin = pinnedOrigin;
            return;
        }

        float t = Mathf.Clamp01(dragSmooth * 0.01f) * MaxSmoothTime;
        if (t <= 0f) PetOrigin = dragTarget;
        else PetOrigin = Vector2.SmoothDamp(PetOrigin, dragTarget, ref dragVel, t);
    }

    /// <summary>
    /// Freeze the carried pet at <paramref name="origin"/> while an edge-hide clip plays. The drag
    /// stays active (so the avatar's "being carried" state/hide transitions keep working), but
    /// pointer movement no longer moves the pet.
    /// </summary>
    private static bool LeftButtonHeld()
    {
#if UNITY_STANDALONE_WIN
        if (!Application.isEditor)
            return (GetAsyncKeyState(0x01) & 0x8000) != 0;
#endif
        return Input.GetMouseButton(0);
    }

    public void PinAt(Vector2 origin)
    {
        if (ragdollDragging)
        {
            EndDragging();
            // Edge cling/other pins take over immediately: finish the ragdoll recovery at once
            // (Idle pose + Animator enabled) instead of blending for RecoverTime while the
            // cling clip is already expected to play.
            if (ragdoll != null) ragdoll.Abort();
        }
        pinned = true;
        pinnedOrigin = origin;
        dragTarget = origin;
        dragVel = Vector2.zero;
        if (dragging) PetOrigin = origin;
    }

    /// <summary>
    /// Give the carried pet back to the pointer after an edge-hide sequence was interrupted.
    /// While pinned, OnDrag stops updating lastCursor, so the cursor travel accumulated during
    /// the cling would otherwise arrive as one huge delta on the first unpinned frame. Rebase
    /// the cursor sample and the drag target on the current position so the pet simply follows
    /// the hand from where it is instead of jumping.
    /// </summary>
    public void ResumeFromPin()
    {
        pinned = false;
        if (!dragging) return;
        if (win == null) win = FindObjectOfType<UniWindowController>();
        lastCursor = win != null ? win.cursorPosition : Vector2.zero;
        dragTarget = PetOrigin;
        dragStartPos = PetOrigin;
        dragVel = Vector2.zero;
    }

    /// <summary>
    /// Abort the current drag without the release sound and restore click-through hit testing.
    /// Used once the pet has been hidden to the tray at a screen edge.
    /// </summary>
    public void CancelDrag()
    {
        pinned = false;
        if (ragdollDragging)
        {
            ragdollDragging = false;
            RagdollPart = PetBodyPart.None;
            if (ragdoll != null) ragdoll.Abort();
        }
        if (dragging)
        {
            if (win != null && hitTestStored) win.isHitTestEnabled = hitTestWas;
            hitTestStored = false;
            dragging = false;
            IsDragActive = false;
            dragVel = Vector2.zero;
        }
    }

    private void EndDragging()
    {
        bool wasDragging = dragging;
        bool wasRagdoll = ragdollDragging;
        pinned = false;
        ragdollDragging = false;
        RagdollPart = PetBodyPart.None;
        if (wasRagdoll && ragdoll != null) ragdoll.End();
        if (dragging && win != null && hitTestStored) win.isHitTestEnabled = hitTestWas;
        hitTestStored = false;
        dragging = false;
        IsDragActive = false;
        dragVel = Vector2.zero;

        // A press that never moved the window is not a "drop": swallowing it keeps a plain
        // click on the character silent.
        if (wasDragging && win != null && (PetOrigin - dragStartPos).sqrMagnitude > 9f)
            PetAudio.DragEnd();
    }

    void OnDisable()
    {
        EndDragging();
    }

    private bool OnPet(Vector2 screenPoint)
    {
        var cam = Camera.main;
        if (cam == null) cam = FindObjectOfType<Camera>();
        if (rig == null) RefreshRig();
        return PetHitTest.IsOnPet(cam, rig, screenPoint);
    }

    private void RefreshRig()
    {
        rig = null;
        var loader = FindObjectOfType<VRMLoader>();
        var model = loader != null ? loader.GetCurrentModel() : null;
        if (model != null) rig = model.GetComponentInChildren<Animator>(true);
        if (rig == null) rig = FindObjectOfType<Animator>();

        hasSitParam = false;
        if (rig == null) return;
        var ps = rig.parameters;
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].nameHash == IsWindowSitHash) { hasSitParam = true; break; }
    }
}
