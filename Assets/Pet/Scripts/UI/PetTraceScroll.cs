using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Height-capped inner scroll view for an expanded process card (深度思考 / 工具调用).
/// The card body is as tall as its entries while they fit; past <see cref="maxHeight"/> it
/// stops growing and the rest is reachable with the mouse wheel inside the box. When the
/// content fits, or the wheel is pushed past the inner top/bottom edge, the gesture is handed
/// to the outer chat log so scrolling never gets stuck in the nested view.
/// </summary>
public class PetTraceScroll : ScrollRect
{
    public ScrollRect outer;
    public RectTransform body;
    public LayoutElement host;
    public float maxHeight = 280f;

    /// <summary>
    /// Re-measures the body and updates the capped height. Call after entries are added or
    /// their text changes, and when the card is expanded. With <paramref name="stickBottom"/>
    /// the inner view follows the newest entry (live reasoning / tool output).
    /// </summary>
    public void RefreshFit(bool stickBottom)
    {
        if (body == null || host == null) return;
        // A collapsed card has an inactive box: nothing to measure and nothing to resize.
        if (!host.gameObject.activeInHierarchy || !body.gameObject.activeInHierarchy) return;
        bool atBottom = true;
        if (isActiveAndEnabled && body.gameObject.activeInHierarchy && viewport != null && viewport.rect.height > 0.5f)
            atBottom = verticalNormalizedPosition <= 0.03f ||
                       (content != null && content.rect.height <= viewport.rect.height + 0.5f);

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(body);
        float wanted = LayoutUtility.GetPreferredHeight(body);
        host.preferredHeight = Mathf.Max(1f, Mathf.Min(wanted, maxHeight));
        host.minHeight = 0f;
        host.flexibleHeight = 0f;

        // Reflow the card now so the outer log sees the new card height in this frame.
        var card = host.transform.parent as RectTransform;
        if (card != null) LayoutRebuilder.ForceRebuildLayoutImmediate(card);

        bool overflow = wanted > maxHeight + 0.5f;
        vertical = overflow;
        horizontal = false;
        if (overflow && (stickBottom || atBottom || verticalNormalizedPosition <= 0.001f))
            verticalNormalizedPosition = 0f;
    }

    public override void OnScroll(PointerEventData data)
    {
        if (data == null) return;
        if (content == null || viewport == null)
        {
            if (outer != null) outer.OnScroll(data);
            return;
        }
        float contentH = content.rect.height;
        float vpH = viewport.rect.height;
        if (contentH <= vpH + 0.5f)
        {
            // Everything fits: the box is not scrollable, let the chat log take the wheel.
            if (outer != null) outer.OnScroll(data);
            return;
        }
        float dy = data.scrollDelta.y;
        if (outer != null)
        {
            if (dy > 0f && verticalNormalizedPosition >= 0.999f) { outer.OnScroll(data); return; }
            if (dy < 0f && verticalNormalizedPosition <= 0.001f) { outer.OnScroll(data); return; }
        }
        base.OnScroll(data);
    }
}
