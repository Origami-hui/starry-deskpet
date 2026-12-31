using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Changes the OS pointer while the mouse is over this UI element: hand for buttons,
/// vertical resize (↕) for the composer's drag divider. Re-applies every frame while hovered
/// because Unity resets the cursor shape on its own.
/// </summary>
public class PetCursorHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public PetCursor.Kind kind = PetCursor.Kind.Hand;

    private bool hovered;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!isActiveAndEnabled) return;
        var selectable = GetComponent<Selectable>();
        if (selectable != null && !selectable.interactable) return;
        hovered = true;
        PetCursor.Hover(this, kind);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        PetCursor.Release(this);
    }

    private void Update()
    {
        if (!hovered) return;
        var selectable = GetComponent<Selectable>();
        if (selectable != null && !selectable.interactable)
        {
            hovered = false;
            PetCursor.Release(this);
            return;
        }
        PetCursor.Hover(this, kind);
    }

    private void OnDisable()
    {
        if (!hovered) return;
        hovered = false;
        PetCursor.Release(this);
    }
}
