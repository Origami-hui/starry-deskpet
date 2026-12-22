using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Hover feedback for the thin runtime scrollbar built by <see cref="PetUIFactory.Scroll"/>:
/// while the pointer is over the bar it thickens (and darkens a little) and the OS cursor turns
/// into the hand pointer. Width/colour ease with unscaled time so it also animates in menus.
/// </summary>
public class PetScrollbarHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public RectTransform bar;
    public Image track;
    public Image handle;
    public float restWidth = 5f;
    public float hoverWidth = 9f;
    public float easeDuration = 0.12f;

    private Color trackRest;
    private Color trackHover;
    private Color handleRest;
    private Color handleHover;
    private float hoverT;
    private bool hovered;

    public void Setup(RectTransform barRect, Image trackImage, Image handleImage,
                      float widthRest, float widthHover, Color colorTrackHover, Color colorHandleHover)
    {
        bar = barRect;
        track = trackImage;
        handle = handleImage;
        restWidth = widthRest;
        hoverWidth = widthHover;
        trackHover = colorTrackHover;
        handleHover = colorHandleHover;
        trackRest = trackImage != null ? trackImage.color : Color.clear;
        handleRest = handleImage != null ? handleImage.color : Color.clear;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = true;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        PetCursor.ShowHand(false);
    }

    void OnDisable()
    {
        hovered = false;
        hoverT = 0f;
        Apply(0f);
        PetCursor.ShowHand(false);
    }

    void Update()
    {
        float target = hovered ? 1f : 0f;
        float step = easeDuration > 0.0001f ? Time.unscaledDeltaTime / easeDuration : 1f;
        hoverT = Mathf.MoveTowards(hoverT, target, step);
        Apply(Mathf.SmoothStep(0f, 1f, hoverT));
        if (hovered) PetCursor.ShowHand(true);
    }

    private void Apply(float t)
    {
        if (bar != null)
        {
            Vector2 size = bar.sizeDelta;
            size.x = Mathf.Lerp(restWidth, hoverWidth, t);
            bar.sizeDelta = size;
        }
        if (track != null) track.color = Color.Lerp(trackRest, trackHover, t);
        if (handle != null) handle.color = Color.Lerp(handleRest, handleHover, t);
    }
}
