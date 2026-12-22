using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Lets the user drag a floating panel around by its title bar, clamped to the
/// canvas so it can never be parked completely off-screen.
/// Attach to the panel root (or its title row) and point <see cref="panel"/> at
/// the RectTransform that should move.
/// </summary>
public class PetPanelDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    /// <summary>True while a card is being carried. The HUD's drag-follow must stand down.</summary>
    public static bool AnyDragging { get; private set; }

    public RectTransform panel;
    public RectTransform bounds;
    public float maxHeight = PetUIFactory.PanelMaxHeight;
    public float margin = PetUIFactory.PanelMargin;
    [Tooltip("Gap between the character's silhouette and the panel when it opens.")]
    public float petGap = 26f;

    /// <summary>Resize to fit the canvas and clamp back inside it.</summary>
    public void FitToBounds(bool keepPosition)
    {
        if (panel == null || bounds == null) return;

        Vector2 area = bounds.rect.size;
        if (area.x < 1f || area.y < 1f) return;

        // The panel may size itself to its content; only shrink it when it no longer
        // fits, never force it to the maximum (that would undo content fitting).
        float maxAvailable = Mathf.Max(240f, area.y - margin * 2f);
        float h = Mathf.Clamp(panel.sizeDelta.y, 240f, Mathf.Min(maxHeight, maxAvailable));
        panel.sizeDelta = new Vector2(panel.sizeDelta.x, h);

        if (!keepPosition)
            SetLeftTop(margin, h * 0.5f);   // vertically centred, as before

        ClampPosition();
    }

    /// <summary>
    /// Place the card by its left/top edges in canvas-local coordinates. Written in terms of the
    /// current pivot so the pop animation can grow from the edge nearest the character without
    /// shifting the final resting position.
    /// </summary>
    private void SetLeftTop(float left, float top)
    {
        if (panel == null || bounds == null) return;
        Vector2 area = bounds.rect.size;
        Vector2 p = panel.pivot;
        panel.anchoredPosition = new Vector2(
            left + p.x * panel.sizeDelta.x + area.x * 0.5f,
            top - (1f - p.y) * panel.sizeDelta.y - area.y * 0.5f);
    }

    /// <summary>
    /// Park the panel beside the character: whichever side has room for it, otherwise the side
    /// with more room. The panel is vertically centred on the model's torso. Called on every
    /// open so the menu always appears next to the pet instead of in the canvas corner.
    /// </summary>
    public void PlaceBesidePet()
    {
        FitToBounds(true);
        if (panel == null || bounds == null) return;

        // Tell the host how tall the card really is before it recomputes the clip, so the
        // visible region hugs the panel instead of the (now generous) safety ceiling.
        var host = PetWindowLayout.Instance;
        if (host != null) host.SetPanelHeight(panel.sizeDelta.y * ScaleFactor());

        Vector2 area = bounds.rect.size;
        float w = panel.sizeDelta.x;
        float h = panel.sizeDelta.y;

        var layout = PetWindowLayout.Instance;
        Vector2 pet;
        float halfWidth;
        if (layout == null || !layout.TryGetPetCanvasAnchor(out pet, out halfWidth))
        {
            // Fallback: centre vertically on the left edge, as before.
            panel.pivot = new Vector2(0f, 1f);
            SetLeftTop(margin, h * 0.5f);
            ClampPosition();
            return;
        }

        // The panel's BOTTOM edge is parked at the character's feet. TryGetPetCanvasRect returns
        // the same logical rectangle the toast uses, so its yMin is the foot line in canvas space
        // (Y UP). Fall back to the bone midpoint if the rect is unavailable.
        Rect petRect;
        float footY = layout != null && layout.TryGetPetCanvasRect(out petRect)
            ? petRect.yMin
            : pet.y;

        // "Does the card fit on the right?" has to be judged against the part of the host that
        // is actually on the pet's monitor. The host grows symmetrically past the screen edges
        // to make room for a card, so on its full canvas there is always a panel-wide column to
        // the right - even when that column hangs off-screen and the user sees nothing there.
        float leftEdge = -area.x * 0.5f;
        float rightEdge = area.x * 0.5f;
        float bottomEdge = -area.y * 0.5f;
        float topEdge = area.y * 0.5f;
        Rect visible;
        if (layout != null && layout.TryGetVisibleCanvasRect(out visible))
        {
            leftEdge = Mathf.Max(leftEdge, visible.xMin);
            rightEdge = Mathf.Min(rightEdge, visible.xMax);
            bottomEdge = Mathf.Max(bottomEdge, visible.yMin);
            topEdge = Mathf.Min(topEdge, visible.yMax);
        }
        if (rightEdge - leftEdge < 1f || topEdge - bottomEdge < 1f)
        {
            leftEdge = -area.x * 0.5f;
            rightEdge = area.x * 0.5f;
            bottomEdge = -area.y * 0.5f;
            topEdge = area.y * 0.5f;
        }

        float petLeft = pet.x - halfWidth;
        float petRight = pet.x + halfWidth;
        float rightSpace = rightEdge - petRight - margin;
        float leftSpace = petLeft - leftEdge - margin;

        // Prefer the right; if it cannot fit inside the visible monitor area, take the left.
        // If neither fits, take the roomier visible side and let ClampPosition keep the card
        // on screen.
        bool goRight = rightSpace >= w || (leftSpace < w && rightSpace >= leftSpace);
        float panelLeft = goRight ? petRight + petGap : petLeft - petGap - w;
        float minLeft = leftEdge + margin;
        float maxLeft = Mathf.Max(minLeft, rightEdge - w - margin);
        panelLeft = Mathf.Clamp(panelLeft, minLeft, maxLeft);

        // Park the card just above the character's feet: lift its bottom edge a little above
        // the foot line so it sits higher beside the body (same feel as the raised menu).
        // If the card is too tall or sits near the top of the monitor, clamp it into the
        // VISIBLE vertical range so the header/input never land outside the screen.
        Rect petRectForLift;
        float lift = layout.TryGetPetCanvasRect(out petRectForLift)
            ? Mathf.Max(18f, petRectForLift.height * 0.14f)
            : 26f;
        float minTop = bottomEdge + margin + h;
        float maxTop = topEdge - margin;
        float panelTop = minTop <= maxTop
            ? Mathf.Clamp(footY + lift + h, minTop, maxTop)
            : maxTop;   // taller than the visible area: keep the header inside, never clip the top
        panel.pivot = goRight ? new Vector2(0f, 0.5f) : new Vector2(1f, 0.5f);
        SetLeftTop(panelLeft, panelTop);
        ClampPosition();

        Debug.Log("[PetPanelDrag] beside pet: side=" + (goRight ? "right" : "left") +
                  " pet=" + pet.ToString("0.0") + " half=" + halfWidth.ToString("0.0") +
                  " pos=" + panel.anchoredPosition.ToString("0.0"));
    }

    public void ClampPosition()
    {
        if (panel == null || bounds == null) return;

        Vector2 area = bounds.rect.size;
        Vector2 pivot = panel.pivot;
        Vector2 p = panel.anchoredPosition;
        float w = panel.sizeDelta.x;
        float h = panel.sizeDelta.y;

        // Clamp the rectangle's edges, not the pivot's coordinates.
        float minX = margin + pivot.x * w;
        float maxX = Mathf.Max(minX, area.x - margin - (1f - pivot.x) * w);
        float maxY = -margin - (1f - pivot.y) * h;
        float minY = Mathf.Min(maxY, -area.y + margin + pivot.y * h);

        // The host canvas can extend past the monitor when the pet is near a screen edge. Clamp
        // against the visible intersection so a dragged/placed card can never sit off-screen.
        Rect visible;
        var layout = PetWindowLayout.Instance;
        if (layout != null && layout.TryGetVisibleCanvasRect(out visible))
        {
            float leftPad = visible.xMin + area.x * 0.5f + margin;
            float rightPad = visible.xMax + area.x * 0.5f - margin;
            minX = leftPad + pivot.x * w;
            maxX = rightPad - (1f - pivot.x) * w;
            float topPad = visible.yMax - area.y * 0.5f - margin;
            float bottomPad = visible.yMin - area.y * 0.5f + margin;
            maxY = topPad - (1f - pivot.y) * h;
            minY = bottomPad + pivot.y * h;
        }

        // When the card is larger than the visible area (tiny monitor / huge pet), pin its
        // top-left edge inside the visible region instead of centring: centring slices the
        // header (title + close button) off the top, which is the part the user needs.
        p.x = maxX >= minX ? Mathf.Clamp(p.x, minX, maxX) : minX;
        p.y = maxY >= minY ? Mathf.Clamp(p.y, minY, maxY) : maxY;
        panel.anchoredPosition = p;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        AnyDragging = true;
        if (panel != null) panel.SetAsLastSibling();
        Kirurobo.WinApi.POINT p;
        hasCursor = Kirurobo.WinApi.GetCursorPos(out p);
        if (hasCursor) { lastCursorX = p.x; lastCursorY = p.y; }
    }

    public void OnEndDrag(PointerEventData eventData) { AnyDragging = false; }

    void OnDisable() { AnyDragging = false; }

    // Last OS cursor sample (virtual-desktop pixels, Y down) while a card is carried. Unity's
    // eventData.delta is window-local: once the host window follows the cursor the pointer's
    // local position stops changing, so the drag has to be driven from the OS cursor instead.
    private int lastCursorX, lastCursorY;
    private bool hasCursor;

    /// <summary>Dragging the card carries the character with it.</summary>
    public void OnDrag(PointerEventData eventData)
    {
        if (panel == null) return;

        // The card keeps its place inside the canvas; carrying it moves the CHARACTER and the
        // host window follows the character (PetWindowLayout.SyncHost). So the card, the pet and
        // the window all travel by the pointer delta together. Moving the card's anchoredPosition
        // as well would double its travel against the cursor.
        var layout = PetWindowLayout.Instance;
        if (layout != null)
        {
            float dx, dy;
            Kirurobo.WinApi.POINT p;
            if (Kirurobo.WinApi.GetCursorPos(out p))
            {
                if (!hasCursor) { hasCursor = true; lastCursorX = p.x; lastCursorY = p.y; return; }
                dx = p.x - lastCursorX;
                dy = p.y - lastCursorY;
                lastCursorX = p.x; lastCursorY = p.y;
            }
            else
            {
                // eventData.delta is screen pixels with Y up; MovePetBy takes desktop pixels Y down.
                dx = eventData.delta.x;
                dy = -eventData.delta.y;
            }
            if (Mathf.Abs(dx) < 0.001f && Mathf.Abs(dy) < 0.001f) return;
            layout.MovePetBy(new Vector2(dx, dy));
            return;
        }

        float s = ScaleFactor();
        panel.anchoredPosition += eventData.delta / s;
        ClampPosition();
    }

    private float ScaleFactor()
    {
        var canvas = GetComponentInParent<Canvas>();
        return canvas != null && canvas.scaleFactor > 0.001f ? canvas.scaleFactor : 1f;
    }
}
