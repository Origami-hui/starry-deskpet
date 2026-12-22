using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Credential input with a small eye button on the right. The value stays masked by default
/// (InputField.ContentType.Password); tapping the eye reveals it in place, tapping again hides
/// it. Attached directly to an existing <see cref="PetUIFactory.Input"/> so every call site can
/// keep using <c>field.text</c> as before.
/// </summary>
public class PetSecretInput : MonoBehaviour
{
    private InputField field;
    private Button eye;
    private Image icon;
    private bool secret = true;
    private bool revealed;

    public bool Revealed { get { return revealed; } }
    public InputField Field { get { return field; } }

    /// <summary>Attach to an input (idempotent). Calling again only updates the secret flag.</summary>
    public static PetSecretInput Attach(InputField input, bool isSecret = true)
    {
        if (input == null) return null;
        var ctl = input.GetComponent<PetSecretInput>();
        if (ctl == null) ctl = input.gameObject.AddComponent<PetSecretInput>();
        ctl.secret = isSecret;
        if (ctl.field == null) ctl.Init();
        ctl.Apply();
        return ctl;
    }

    public static PetSecretInput Get(InputField input)
    {
        return input != null ? input.GetComponent<PetSecretInput>() : null;
    }

    private void Init()
    {
        field = GetComponent<InputField>();
        if (field == null) return;

        // Leave room for the eye so a long key never runs underneath it.
        var t = field.transform.Find("Text") as RectTransform;
        if (t != null) PetUIFactory.Stretch(t, 11f, 3f, 31f, 3f);
        var ph = field.transform.Find("Placeholder") as RectTransform;
        if (ph != null) PetUIFactory.Stretch(ph, 11f, 3f, 31f, 3f);

        eye = PetUIFactory.IconBtn(field.transform, "", ToggleReveal, 22f);
        eye.name = "RevealBtn";
        var rt = (RectTransform)eye.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot = new Vector2(1f, 0.5f);
        rt.sizeDelta = new Vector2(26f, 26f);
        rt.anchoredPosition = new Vector2(-2f, 0f);
        eye.transform.SetAsLastSibling();
        icon = PetIcons.Add(eye.transform, PetGlyph.Eye, PetUIFactory.TextDim, 14f);
    }

    /// <summary>Change whether this row holds a secret (TTS rows reuse the same three inputs).</summary>
    public void SetSecret(bool isSecret)
    {
        secret = isSecret;
        if (!isSecret) revealed = false;
        Apply();
    }

    public void SetValue(string value)
    {
        if (field != null) field.text = value ?? "";
        Apply();
    }

    public void SetPlaceholder(string value)
    {
        var ph = field != null ? field.placeholder as Text : null;
        if (ph != null) ph.text = value ?? "";
    }

    public void SetVisible(bool visible)
    {
        if (field != null && field.transform.parent != null)
            field.transform.parent.gameObject.SetActive(visible);
    }

    private void ToggleReveal()
    {
        revealed = !revealed;
        Apply();
        if (field != null)
        {
            field.ActivateInputField();
            field.caretPosition = field.text != null ? field.text.Length : 0;
        }
    }

    private void Apply()
    {
        if (field == null) return;
        string value = field.text;
        field.contentType = secret && !revealed
            ? InputField.ContentType.Password
            : InputField.ContentType.Standard;
        field.asteriskChar = '•';
        if (!string.Equals(field.text, value)) field.text = value;
        if (eye != null) eye.gameObject.SetActive(secret);
        if (icon != null) PetIcons.Set(icon, revealed ? PetGlyph.EyeOff : PetGlyph.Eye, PetUIFactory.TextDim);
    }
}
