using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Long-term memory manager popup (设置 → Agent设置 → 长期记忆 → 管理).
///
/// Replaces the plain multi-line editor: every remembered fact is its own bordered row with a
/// two-step delete button on the right, and a single-line input pinned to the bottom adds a new
/// memory by Enter or 添加. Every change writes memories.jsonl immediately (no 保存 step to forget),
/// and <see cref="OnChanged"/> lets the settings card re-apply the persona to the chat/WeChat
/// backends right away.
/// </summary>
public class PetMemoryPanel : MonoBehaviour
{
    private const float PanelW = 392f;
    private const float PanelH = 440f;
    private const float Inset = 14f;
    private const float TitleH = 30f;
    private const float InputH = 34f;
    private const float HintH = 16f;
    private const float BottomAreaH = 66f;   // scroll stops above the add row + hint
    private const float DelSize = 24f;
    private const float RowTextLeft = 12f;
    private const float RowTextRight = 38f;  // reserved for the delete icon
    private const float RowPadV = 8f;
    private const float LineH = 17f;
    private const float MinRowH = 34f;
    private const float TextWidth = 308f;    // usable width inside a row at 12px

    private const string DefaultHint = "输入后按回车或点“添加”即可记住；新对话与微信下一条起生效。";
    private const int DefaultHintSize = 10;

    private static readonly Color RowBg = new Color(0.976f, 0.976f, 0.984f, 1f);

    private RectTransform root;
    private RectTransform scrim;
    private RectTransform list;             // scroll content
    private ScrollRect scroll;
    private PetPanelTransition transition;
    private InputField addField;
    private Text countLabel;
    private Text hintLabel;

    private int confirmDeleteIndex = -1;
    private float confirmUntil;
    private float statusUntil;
    private Coroutine focusCo;
    private bool suppressStoreEvent;

    /// <summary>Raised after a memory is added or deleted (settings card re-applies persona).</summary>
    public Action OnChanged;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetUIFactory.Inset(parent, "MemoryScrim", 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var scrimBtn = scrim.gameObject.AddComponent<Button>();
        scrimBtn.transition = Selectable.Transition.None;
        scrimBtn.onClick.AddListener(Close);

        root = PetUIFactory.Panel(parent, "MemoryPanel", PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = new Vector2(0.5f, 0.5f);
        root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = new Vector2(PanelW, PanelH);
        root.anchoredPosition = Vector2.zero;

        transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = 0.92f;
        transition.openDuration = 0.13f;
        transition.closeDuration = 0.1f;
        transition.closeTo = 0.92f;

        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);

        // ---- title ---------------------------------------------------------
        var titleRow = PetUIFactory.Row(content, TitleH, 8f, false, false);
        PetUIFactory.AnchorTop(titleRow, 0f, TitleH);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);
        var title = PetUIFactory.Label(titleRow, "长期记忆", 14, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(title.gameObject);
        PetUIFactory.Height(title.gameObject, TitleH);
        countLabel = PetUIFactory.Label(titleRow, "", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleRight, false);
        PetUIFactory.FixedWidth(countLabel.gameObject, 56f);
        PetUIFactory.CloseBtn(titleRow, Close, 26f);

        // ---- scroll list ---------------------------------------------------
        list = PetUIFactory.Scroll(content, out scroll);
        PetUIFactory.Stretch((RectTransform)scroll.transform, 0f, TitleH + 8f, 0f, BottomAreaH);

        // ---- bottom add row + hint ----------------------------------------
        var addRow = PetUIFactory.Row(content, InputH, 8f, false);
        PetUIFactory.AnchorBottom(addRow, 0f, InputH);
        addField = PetUIFactory.Input(addRow, "写下一条要长期记住的事…");
        addField.characterLimit = PetMemoryStore.MaxLineChars;
        PetUIFactory.FlexibleWidth(addField.gameObject);
        addField.onEndEdit.AddListener(_ =>
        {
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                SubmitAdd();
        });
        var addBtn = PetUIFactory.PrimaryBtn(addRow, "添加", SubmitAdd, 12);
        PetUIFactory.FixedWidth(addBtn.gameObject, 58f);

        hintLabel = PetUIFactory.Label(content, DefaultHint, DefaultHintSize,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        hintLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.AnchorBottom((RectTransform)hintLabel.transform, InputH + 6f, HintH);

        PetMemoryStore.Changed += OnStoreChanged;
        root.gameObject.SetActive(false);
    }

    public void Open()
    {
        if (root == null) return;
        confirmDeleteIndex = -1;
        ResetHint();
        if (addField != null) addField.text = "";
        RebuildList();
        FitToParent();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        if (scroll != null) scroll.verticalNormalizedPosition = 0f;
    }

    public void Close()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        if (focusCo != null) { StopCoroutine(focusCo); focusCo = null; }
        if (addField != null) addField.DeactivateInputField();
        confirmDeleteIndex = -1;
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else root.gameObject.SetActive(false);
    }

    /// <summary>Hide without the shrink animation (used when the settings card closes).</summary>
    public void HideNow()
    {
        if (root == null) return;
        if (focusCo != null) { StopCoroutine(focusCo); focusCo = null; }
        if (addField != null) addField.DeactivateInputField();
        confirmDeleteIndex = -1;
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    void OnDestroy()
    {
        PetMemoryStore.Changed -= OnStoreChanged;
    }

    void Update()
    {
        if (confirmDeleteIndex >= 0 && Time.unscaledTime > confirmUntil)
        {
            confirmDeleteIndex = -1;
            RebuildList();
        }
        if (statusUntil > 0f && Time.unscaledTime > statusUntil)
        {
            statusUntil = 0f;
            ResetHint();
        }
    }

    // ---- list ------------------------------------------------------------

    private void OnStoreChanged()
    {
        if (suppressStoreEvent) return;
        // External write (DSH remember_memory / MCP server) while the popup is open.
        if (!IsVisible) return;
        confirmDeleteIndex = -1;
        RebuildList();
    }

    private void RebuildList()
    {
        if (list == null) return;
        for (int i = list.childCount - 1; i >= 0; i--) DestroyGo(list.GetChild(i).gameObject);

        var items = PetMemoryStore.List();
        if (countLabel != null) countLabel.text = "共 " + items.Count + " 条";
        if (items.Count == 0)
        {
            var empty = PetUIFactory.Label(list,
                "还没有长期记忆\n在下方输入一条，或聊天时说「记住…」",
                12, PetUIFactory.TextFaint, TextAnchor.MiddleCenter, true, false);
            PetUIFactory.Height(empty.gameObject, 58f);
            return;
        }
        for (int i = 0; i < items.Count; i++) BuildRow(i, items[i]);
    }

    private void BuildRow(int index, string textValue)
    {
        int idx = index;
        float h = EstimateRowHeight(textValue);
        var row = PetUIFactory.Card(list, "MemoryRow", 10, RowBg, PetUIFactory.BorderColor);
        PetUIFactory.Height(row.gameObject, h);

        var label = PetUIFactory.Label(row, textValue, 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, true, false);
        label.supportRichText = false;   // model-written text may contain '<'
        label.verticalOverflow = VerticalWrapMode.Truncate;
        var lrt = (RectTransform)label.transform;
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = new Vector2(RowTextLeft, RowPadV);
        lrt.offsetMax = new Vector2(-RowTextRight, -RowPadV);

        var del = PetUIFactory.IconAction(row, PetGlyph.Trash, "删除这条记忆",
            () => DeleteMemory(idx), DelSize, null, null, true, "再点一次确认删除");
        var drt = (RectTransform)del.transform;
        drt.anchorMin = new Vector2(1f, 0.5f);
        drt.anchorMax = new Vector2(1f, 0.5f);
        drt.pivot = new Vector2(1f, 0.5f);
        drt.anchoredPosition = new Vector2(-6f, 0f);
        if (confirmDeleteIndex == idx) del.SetArmed(true, false);
    }

    private static float EstimateRowHeight(string s)
    {
        float units = 0f;
        if (!string.IsNullOrEmpty(s))
        {
            foreach (char c in s)
            {
                if (c >= 0x2E80) units += 1f;          // CJK full-width glyph
                else if (c == ' ') units += 0.3f;
                else units += 0.56f;                   // latin / digits / punctuation
            }
        }
        int lines = Mathf.Max(1, Mathf.CeilToInt(units * 1.04f * 12f / TextWidth));
        return Mathf.Max(MinRowH, lines * LineH + RowPadV * 2f);
    }

    // ---- actions ---------------------------------------------------------

    private void SubmitAdd()
    {
        if (addField == null) return;
        string raw = addField.text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            SetHint("先写下要记住的内容", PetUIFactory.Danger, 2.2f);
            FocusAddField();
            return;
        }
        string err = null;
        bool ok;
        suppressStoreEvent = true;
        try { ok = PetMemoryStore.TryAdd(raw, out err); }
        finally { suppressStoreEvent = false; }
        if (!ok)
        {
            // Keep the typed text so the user can edit it.
            SetHint(err ?? "添加失败", PetUIFactory.Danger, 2.6f);
            FocusAddField();
            return;
        }
        addField.text = "";
        RebuildList();
        if (list != null && scroll != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(list);
            scroll.verticalNormalizedPosition = 0f;   // newest memory sits at the bottom
        }
        SetHint("已添加，新对话与微信下一条起生效", PetUIFactory.Ok, 2.4f);
        NotifyChanged();
        FocusAddField();
    }

    private void DeleteMemory(int index)
    {
        if (confirmDeleteIndex != index)
        {
            confirmDeleteIndex = index;
            confirmUntil = Time.unscaledTime + 3f;
            RebuildList();
            return;
        }
        confirmDeleteIndex = -1;
        bool ok;
        suppressStoreEvent = true;
        try { ok = PetMemoryStore.RemoveAt(index); }
        finally { suppressStoreEvent = false; }
        RebuildList();
        if (ok)
        {
            SetHint("已删除这条长期记忆", PetUIFactory.Ok, 2.2f);
            NotifyChanged();
        }
    }

    private void NotifyChanged()
    {
        if (OnChanged != null) OnChanged();
    }

    private void FocusAddField()
    {
        if (addField == null || !isActiveAndEnabled) return;
        if (focusCo != null) StopCoroutine(focusCo);
        focusCo = StartCoroutine(FocusNextFrame());
    }

    private IEnumerator FocusNextFrame()
    {
        yield return null;
        focusCo = null;
        if (addField != null && root != null && root.gameObject.activeSelf)
        {
            addField.Select();
            addField.ActivateInputField();
        }
    }

    // ---- chrome ----------------------------------------------------------

    private void SetHint(string msg, Color color, float seconds)
    {
        if (hintLabel == null) return;
        hintLabel.text = msg;
        hintLabel.color = color;
        statusUntil = seconds > 0f ? Time.unscaledTime + seconds : 0f;
    }

    private void ResetHint()
    {
        if (hintLabel == null) return;
        hintLabel.text = DefaultHint;
        hintLabel.color = PetUIFactory.TextFaint;
        statusUntil = 0f;
    }

    private void FitToParent()
    {
        var parent = root.parent as RectTransform;
        float w = PanelW, h = PanelH;
        if (parent != null && parent.rect.width > 1f && parent.rect.height > 1f)
        {
            w = Mathf.Min(PanelW, parent.rect.width - Inset * 2f);
            h = Mathf.Min(PanelH, parent.rect.height - Inset * 2f);
        }
        root.sizeDelta = new Vector2(Mathf.Max(260f, w), Mathf.Max(240f, h));
    }

    private static void DestroyGo(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying) Destroy(go);
        else DestroyImmediate(go);
    }
}
