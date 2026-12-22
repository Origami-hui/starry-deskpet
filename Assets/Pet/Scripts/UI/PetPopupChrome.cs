using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Shared chrome for the modal popups (对话 API / DSH 配置 / 性格设定 / 主动搭话 / 微信绑定 /
/// 长期记忆 / 动作库).
///
/// Every popup used to hand-build the same six pieces: a full-size click-blocking scrim with
/// alpha-0 image, a centered rounded panel, the PetPanelTransition values (.13/.10/.90), a
/// bold title row with the × button, a footer with a primary "保持并关闭" button, and the
/// FitToParent clamp. They had already drifted (two popups used .92 scale, one forgot the
/// raycastable title row). Building them here keeps behaviour identical without copy-paste.
/// </summary>
public static class PetPopupChrome
{
    public const float OpenDuration = 0.13f;
    public const float CloseDuration = 0.10f;

    /// <summary>Full-rect transparent click blocker under a popup. Clicking it calls onClick.</summary>
    public static RectTransform CreateScrim(RectTransform parent, string name, UnityAction onClick)
    {
        var scrim = PetUIFactory.Inset(parent, name, 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var btn = scrim.gameObject.AddComponent<Button>();
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(onClick);
        return scrim;
    }

    /// <summary>Centered rounded card with the standard popup transition attached.</summary>
    public static RectTransform CreateDialog(RectTransform parent, string name, float width, float height,
                                             out PetPanelTransition transition, float scale = 0.9f)
    {
        var root = PetUIFactory.Panel(parent, name, PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = new Vector2(width, height);
        root.anchoredPosition = Vector2.zero;

        transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = scale;
        transition.openDuration = OpenDuration;
        transition.closeDuration = CloseDuration;
        transition.closeTo = scale;
        return root;
    }

    /// <summary>
    /// Title row anchored at the top of <paramref name="content"/>: bold title on the left,
    /// optional decoration (count badge / extra buttons) before the × close button.
    /// </summary>
    public static Text CreateTitle(RectTransform content, float titleH, string title, int fontSize,
                                   UnityAction onClose, bool expandWidth = false,
                                   Action<RectTransform> decorate = null)
    {
        var titleRow = PetUIFactory.Row(content, titleH, 8f, expandWidth, false);
        PetUIFactory.AnchorTop(titleRow, 0f, titleH);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);

        var label = PetUIFactory.Label(titleRow, title, fontSize, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(label.gameObject);
        PetUIFactory.Height(label.gameObject, titleH);
        if (decorate != null) decorate(titleRow);
        PetUIFactory.CloseBtn(titleRow, onClose, 26f);
        return label;
    }

    /// <summary>
    /// Footer anchored at the bottom of <paramref name="content"/>: optional reset button on the
    /// left, flexible spacer, primary "keep" button on the right.
    /// </summary>
    public static RectTransform CreateFooter(RectTransform content, float footerH, UnityAction onKeep,
                                             string keepLabel = "保持并关闭", UnityAction onReset = null,
                                             string resetLabel = "恢复默认", float resetWidth = 82f)
    {
        var footer = PetUIFactory.Row(content, footerH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, footerH);
        if (onReset != null)
        {
            var reset = PetUIFactory.GhostBtn(footer, resetLabel, onReset, 12);
            PetUIFactory.FixedWidth(reset.gameObject, resetWidth);
        }
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var keep = PetUIFactory.PrimaryBtn(footer, keepLabel, onKeep, 12);
        PetUIFactory.FixedWidth(keep.gameObject, 100f);
        return footer;
    }

    /// <summary>Clamp a popup to its parent card so it never overflows on a small screen.</summary>
    public static void FitToParent(RectTransform root, float width, float height, float inset,
                                   float minWidth, float minHeight)
    {
        if (root == null) return;
        var parent = root.parent as RectTransform;
        float w = width, h = height;
        if (parent != null && parent.rect.width > 1f && parent.rect.height > 1f)
        {
            w = Mathf.Min(width, parent.rect.width - inset * 2f);
            h = Mathf.Min(height, parent.rect.height - inset * 2f);
        }
        root.sizeDelta = new Vector2(Mathf.Max(minWidth, w), Mathf.Max(minHeight, h));
    }
}
