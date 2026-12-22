using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// An icon-only (or icon + label) action button that explains itself on hover.
///
/// Buttons are rebuilt all the time (every history rebuild destroys the rows), so the tooltip
/// is not owned here — it is one shared card in <see cref="PetTooltip"/>. This component only
/// reports enter/exit, and drops the tooltip when it is disabled mid-hover, which is exactly
/// what happens when a row is destroyed under the pointer.
/// </summary>
public class PetIconButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public Button button;
    public Image icon;
    public Text label;

    private PetGlyph glyph;
    private Color tint = Color.white;
    private Color armedTint = PetUIFactory.Danger;
    private string hint;
    private string armedHint;
    private bool armed;
    // True when the Text is the button's own caption (icon + label mode) and must never be
    // repurposed as the armed 确认 state.
    private bool labelIsCaption;

    public bool Armed { get { return armed; } }

    public void Bind(Button btn, Image ico, Text lbl, PetGlyph g, Color color, string hover,
                     string armedHover, bool labelShown, Color? armedColor = null)
    {
        button = btn;
        icon = ico;
        label = lbl;
        glyph = g;
        tint = color;
        hint = hover;
        armedHint = armedHover;
        if (armedColor.HasValue) armedTint = armedColor.Value;
        labelIsCaption = labelShown;
        if (label != null && !labelShown)
        {
            label.text = "";
            label.gameObject.SetActive(false);
        }
    }

    /// <summary>Two-step destructive action: the glyph is replaced by a red 确认 until it lapses.</summary>
    public void SetArmed(bool on, bool showTip = true)
    {
        if (armed == on) return;
        armed = on;
        if (icon != null) icon.gameObject.SetActive(!on);
        if (label != null && !labelIsCaption)
        {
            label.gameObject.SetActive(on);
            label.text = on ? "确认" : "";
            label.color = armedTint;
            label.fontSize = 10;
        }
        if (on) { if (showTip) PetTooltip.Show(armedHint, (RectTransform)transform); }
        else PetTooltip.Hide();
    }

    public void SetGlyph(PetGlyph g, Color color)
    {
        glyph = g;
        tint = color;
        if (icon != null) PetIcons.Set(icon, g, color);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        string text = armed && !string.IsNullOrEmpty(armedHint) ? armedHint : hint;
        PetTooltip.Show(text, (RectTransform)transform);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        PetTooltip.Hide();
    }

    private void OnDisable()
    {
        PetTooltip.Hide();
    }
}
