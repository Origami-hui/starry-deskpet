using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Small popup card that edits the personality prompt (<see cref="PetConfig.systemPrompt"/>).
///
/// The settings list only keeps a one-line summary plus an 编辑 button: the prompt is 100+
/// characters of prose, and parking that multi-line box inline pushed every other setting
/// off the bottom of the card. The popup commits into the config (and the caller persists it),
/// so 保持并关闭 never loses what was typed, while 恢复默认 refills the box with the shipped
/// persona without closing the editor.
/// </summary>
public class PetPromptEditor : MonoBehaviour
{
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float Inset = 14f;

    // Reusable editor: defaults describe 性格设定; the settings card also mounts a second
    // instance configured for 长期记忆 (title/hint/placeholder/default button can be swapped
    // before Build()).
    public float editorW = 324f;
    public float editorH = 300f;
    public string titleText = "性格设定";
    public string hintText = "随每条消息发出；改完点保持并关闭";
    public string placeholderText = "描述它的身份、语气和说话长短…";
    public string defaultText = PetConfig.DefaultSystemPrompt;
    public bool showDefaultButton = true;

    private RectTransform root;
    private RectTransform scrim;
    private InputField field;
    private PetPanelTransition transition;

    /// <summary>Called with the (already trimmed) text when the editor is kept.</summary>
    public Action<string> OnCommit;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    /// <summary>Builds the popup as the last child of <paramref name="parent"/> so it draws on top.</summary>
    public void Build(RectTransform parent)
    {
        // Click-blocker under the popup: a fully transparent Image still hit-tests in uGUI, so
        // the rows behind cannot be toggled by accident, and a click outside keeps + closes
        // exactly like × does. (Alpha 0 blending leaves the card's pixels untouched, so the
        // colour-key window never sees a black sheet.)
        scrim = PetUIFactory.Inset(parent, "PromptScrim", 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var scrimBtn = scrim.gameObject.AddComponent<Button>();
        scrimBtn.transition = Selectable.Transition.None;
        scrimBtn.onClick.AddListener(CommitAndClose);

        root = PetUIFactory.Panel(parent, "PromptEditor", PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = new Vector2(0.5f, 0.5f);
        root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = new Vector2(editorW, editorH);
        root.anchoredPosition = Vector2.zero;

        transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = 0.9f;
        transition.openDuration = 0.13f;
        transition.closeDuration = 0.1f;
        transition.closeTo = 0.9f;

        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);

        // ---- title -------------------------------------------------------
        var titleRow = PetUIFactory.Row(content, TitleH, 8f, false, false);
        PetUIFactory.AnchorTop(titleRow, 0f, TitleH);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);
        var title = PetUIFactory.Label(titleRow, titleText, 14, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(title.gameObject);
        PetUIFactory.Height(title.gameObject, TitleH);
        // × and 保持并关闭 do the same thing on purpose: a stray click on the chrome must not
        // silently throw away a paragraph the user just typed.
        PetUIFactory.CloseBtn(titleRow, CommitAndClose, 26f);

        // ---- prompt box --------------------------------------------------
        field = PetUIFactory.InputArea(content, placeholderText, 12);
        var fieldRt = (RectTransform)field.transform;
        fieldRt.anchorMin = Vector2.zero;
        fieldRt.anchorMax = Vector2.one;
        fieldRt.offsetMin = new Vector2(0f, FooterH + 18f);   // leaves room for the hint line
        fieldRt.offsetMax = new Vector2(0f, -(TitleH + 8f));

        var hint = PetUIFactory.Label(content, hintText, 10,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        PetUIFactory.AnchorBottom((RectTransform)hint.transform, FooterH + 3f, 12f);

        // ---- footer ------------------------------------------------------
        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        if (showDefaultButton)
        {
            var reset = PetUIFactory.GhostBtn(footer, "恢复默认", RestoreDefault, 12);
            PetUIFactory.FixedWidth(reset.gameObject, 82f);
        }
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var keep = PetUIFactory.PrimaryBtn(footer, "保持并关闭", CommitAndClose, 12);
        PetUIFactory.FixedWidth(keep.gameObject, 100f);

        root.gameObject.SetActive(false);
    }

    /// <summary>Shows the popup, pre-filled with the current prompt, sized to fit its parent card.</summary>
    public void Open(string text)
    {
        if (root == null) return;
        field.text = text ?? "";
        FitToParent();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        // Focus immediately so the user can type / paste without a second click.
        field.Select();
        field.ActivateInputField();
    }

    /// <summary>Hides without running the close animation (used when the settings card closes).</summary>
    public void HideNow()
    {
        if (root == null) return;
        field.DeactivateInputField();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    /// <summary>The card can be shorter than the popup on a small screen; never overflow it.</summary>
    private void FitToParent()
    {
        var parent = root.parent as RectTransform;
        float w = editorW, h = editorH;
        if (parent != null && parent.rect.width > 1f && parent.rect.height > 1f)
        {
            w = Mathf.Min(editorW, parent.rect.width - Inset * 2f);
            h = Mathf.Min(editorH, parent.rect.height - Inset * 2f);
        }
        root.sizeDelta = new Vector2(Mathf.Max(220f, w), Mathf.Max(190f, h));
    }

    private void RestoreDefault()
    {
        field.text = defaultText ?? "";
        field.Select();
        field.ActivateInputField();
    }

    private void CommitAndClose()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        string text = field.text != null ? field.text.Trim() : "";
        field.DeactivateInputField();
        // Drop the blocker first so a second click during the shrink cannot re-commit.
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (OnCommit != null) OnCommit(text);
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else
            root.gameObject.SetActive(false);
    }

    void OnDisable()
    {
        if (field != null) field.DeactivateInputField();
    }
}
