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

        // The pet must stay grabbable while a panel is open: the panel is a sibling UI object,
        // so a press on the character (not on the panel) reaches this full-rect handle. The
        // press still has to land on the character; transparent space stays click-through.
        if (!OnPet(eventData.position)) return;

        RefreshRig();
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
        PetAudio.DragStart();
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!dragging || win == null || pinned) return;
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
    public void PinAt(Vector2 origin)
    {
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
        pinned = false;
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
