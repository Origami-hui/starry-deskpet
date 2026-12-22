using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 安静时段的整点步进控件：一个显示「NN时」的小框，平时只有数值；鼠标悬停时浮出
/// 上/下箭头，点击框的上半部＝小时 +1、下半部＝小时 -1（0~23 循环）。只选整点，
/// 没有分钟，也没有展开的网格面板——用来替代旧的 24 小时弹层。
/// 箭头只是视觉提示，不参与 raycast；整个框自己是唯一的点击目标，因此 hover 时
/// 箭头出现/消失不会打断点击。
/// </summary>
public class PetHourStepper : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
{
    private Text valueText;
    private Text upArrow;
    private Text downArrow;
    private int hour;
    private Action<int> onChanged;

    public int Value
    {
        get { return hour; }
        set { Set(value, false); }
    }

    /// <summary>Build the stepper inside its parent row (which owns the horizontal layout).</summary>
    public void Build(int initial, Action<int> changed, float width = 62f, float height = 30f)
    {
        onChanged = changed;
        PetUIFactory.FixedWidth(gameObject, width);
        var le = GetComponent<LayoutElement>();
        if (le == null) le = gameObject.AddComponent<LayoutElement>();
        le.preferredHeight = height;
        le.minHeight = height;

        // Transparent self-image is the single raycast target for hover + click.
        var selfImg = GetComponent<Image>();
        if (selfImg == null) selfImg = gameObject.AddComponent<Image>();
        selfImg.color = new Color(1f, 1f, 1f, 0.004f);
        selfImg.raycastTarget = true;

        var plate = MakeGraphic("Plate", new Color(0.955f, 0.958f, 0.968f, 1f));
        PetUIFactory.Stretch(plate, 0f, 0f, 0f, 0f);
        plate.GetComponent<Image>().raycastTarget = false;

        valueText = MakeText("Value", "", 12, PetUIFactory.TextMain, TextAnchor.MiddleCenter);
        PetUIFactory.Stretch(valueText.rectTransform, 0f, 6f, 0f, 6f);

        upArrow = MakeText("Up", "▲", 9, PetUIFactory.Accent, TextAnchor.UpperCenter);
        upArrow.rectTransform.anchorMin = new Vector2(0f, 1f);
        upArrow.rectTransform.anchorMax = new Vector2(1f, 1f);
        upArrow.rectTransform.pivot = new Vector2(0.5f, 1f);
        upArrow.rectTransform.sizeDelta = new Vector2(0f, 11f);
        upArrow.rectTransform.anchoredPosition = Vector2.zero;

        downArrow = MakeText("Down", "▼", 9, PetUIFactory.Accent, TextAnchor.LowerCenter);
        downArrow.rectTransform.anchorMin = new Vector2(0f, 0f);
        downArrow.rectTransform.anchorMax = new Vector2(1f, 0f);
        downArrow.rectTransform.pivot = new Vector2(0.5f, 0f);
        downArrow.rectTransform.sizeDelta = new Vector2(0f, 11f);
        downArrow.rectTransform.anchoredPosition = Vector2.zero;

        SetArrows(false);
        Set(initial, false);
    }

    private RectTransform MakeGraphic(string name, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        go.GetComponent<Image>().color = color;
        return rt;
    }

    private Text MakeText(string name, string text, int size, Color color, TextAnchor align)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(transform, false);
        var t = go.GetComponent<Text>();
        t.text = text;
        t.font = PetUIFactory.UIFont;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        return t;
    }

    private void Set(int value, bool notify)
    {
        hour = ((value % 24) + 24) % 24;
        if (valueText != null) valueText.text = hour.ToString("00") + "时";
        if (notify && onChanged != null) onChanged(hour);
    }

    private void SetArrows(bool visible)
    {
        if (upArrow != null) upArrow.color = WithAlpha(PetUIFactory.Accent, visible ? 1f : 0f);
        if (downArrow != null) downArrow.color = WithAlpha(PetUIFactory.Accent, visible ? 1f : 0f);
    }

    private static Color WithAlpha(Color c, float a) { return new Color(c.r, c.g, c.b, a); }

    public void OnPointerEnter(PointerEventData eventData) { SetArrows(true); }
    public void OnPointerExit(PointerEventData eventData) { SetArrows(false); }

    public void OnPointerClick(PointerEventData eventData)
    {
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                (RectTransform)transform, eventData.position, eventData.pressEventCamera, out local)) return;
        // 上半部 = +1（上箭头），下半部 = -1（下箭头）。
        Set(hour + (local.y >= 0f ? 1 : -1), true);
    }

    void OnDisable() { SetArrows(false); }
}
