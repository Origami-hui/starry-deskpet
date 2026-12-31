using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Shared window chrome for the two sliding cards (chat + settings).
///
/// Both panels used to build the same root rect, drag bridge, clip contributor, transition,
/// content inset, title bar and divider by hand, then repeat the same shift / hit-test /
/// show / hide implementations. That duplication was how the panels drifted apart (one got
/// the clamp fix, the other did not). Keeping the mechanism here leaves each panel with only
/// its own content and show callback.
/// </summary>
public static class PetPanelChrome
{
    /// <summary>Creates and positions a card root inside the overlay canvas.</summary>
    public static RectTransform CreateRoot(Transform canvas, string name)
    {
        var root = PetUIFactory.Panel(canvas, name, PetUIFactory.PanelBg, 18, PetUIFactory.BorderColor);
        root.anchorMin = new Vector2(0f, 1f);
        root.anchorMax = new Vector2(0f, 1f);
        root.pivot = new Vector2(0f, 1f);
        root.sizeDelta = new Vector2(PetUIFactory.PanelWidth, PetUIFactory.PanelMaxHeight);
        root.anchoredPosition = new Vector2(PetUIFactory.PanelMargin, -PetUIFactory.PanelMargin);
        return root;
    }

    /// <summary>Wires dragging and the window-clip rectangle for a card root.</summary>
    public static PetPanelDrag AddDrag(RectTransform root, RectTransform canvasRt)
    {
        var drag = root.gameObject.AddComponent<PetPanelDrag>();
        drag.panel = root;
        drag.bounds = canvasRt;
        root.gameObject.AddComponent<PetClipContributor>();
        root.gameObject.AddComponent<PetPanelTransition>();
        return drag;
    }

    /// <summary>Builds the inset content rect, the draggable title row and its divider.</summary>
    public static RectTransform AddTitle(RectTransform root, string title, UnityAction onClose,
                                         float titleHeight, out Text titleText)
    {
        var content = PetUIFactory.Inset(root, "Content", PetUIFactory.Pad, 0f, PetUIFactory.Pad, 0f);

        var titleRow = PetUIFactory.Row(content, titleHeight, 8f, false, false);
        PetUIFactory.AnchorTop(titleRow, 0f, titleHeight);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);

        titleText = PetUIFactory.Label(titleRow, title, 17, PetUIFactory.TextMain,
                                       TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(titleText.gameObject);
        PetUIFactory.Height(titleText.gameObject, titleHeight);
        PetUIFactory.CloseBtn(titleRow, onClose, 28f);

        var headLine = PetUIFactory.Hairline(content, 1f);
        PetUIFactory.AnchorTop((RectTransform)headLine.transform, titleHeight, 1f);
        return content;
    }

    /// <summary>Slides a card by screen pixels while it is visible, keeping it in the window.</summary>
    public static void ShiftByScreen(RectTransform root, PetPanelDrag drag, Vector2 deltaPixels)
    {
        if (root == null || !root.gameObject.activeSelf) return;
        var canvas = root.GetComponentInParent<Canvas>();
        float scale = canvas != null && canvas.scaleFactor > 0.001f ? canvas.scaleFactor : 1f;
        root.anchoredPosition += deltaPixels / scale;
        if (drag != null) drag.ClampPosition();
    }

    public static bool ContainsScreenPoint(RectTransform root, Vector2 screenPoint)
    {
        return root != null && root.gameObject.activeSelf &&
               RectTransformUtility.RectangleContainsScreenPoint(root, screenPoint, null);
    }

    public static Vector2 RootPosition(RectTransform root)
    {
        return root != null ? root.anchoredPosition : Vector2.zero;
    }

    /// <summary>Hides without letting the host-window transition fight a pending open.</summary>
    public static void HideWithoutLayout(RectTransform root)
    {
        if (root == null) return;
        var transition = root.GetComponent<PetPanelTransition>();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
    }

    /// <summary>
    /// Shared show/close sequence. Returns true when the visibility actually changed so the
    /// caller can play its open/close sound exactly once.
    /// </summary>
    public static bool Show(RectTransform root, bool visible, Action onShow, bool keepExpanded = false)
    {
        if (root == null) return false;
        var transition = root.GetComponent<PetPanelTransition>();
        bool changed = root.gameObject.activeSelf != visible ||
                       (transition != null && transition.IsClosing != !visible);

        var layout = PetWindowLayout.Instance;
        if (visible)
        {
            layout.SetExpanded(true, onShow);
        }
        else if (changed && (transition == null || !transition.IsClosing))
        {
            if (transition != null)
            {
                transition.Close(() =>
                {
                    if (!keepExpanded && layout != null) layout.SetExpanded(false);
                    root.gameObject.SetActive(false);
                });
            }
            else
            {
                if (!keepExpanded && layout != null) layout.SetExpanded(false);
                root.gameObject.SetActive(false);
            }
        }
        return changed;
    }
}
