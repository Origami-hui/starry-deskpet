using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// History card: a SEPARATE panel that opens beside the chat card, not a dropdown inside it.
///
/// The old list was a 128px box that unfolded under the chat toolbar, which pushed the log
/// down, could only show three conversations, and offered no way to rename or delete a
/// conversation. As its own card it gets the full window height, stays put while the user
/// flips through conversations, and each row can carry its own 重命名 / 删除 actions.
///
/// It has no drag handle on purpose: it is parked next to the chat card and re-anchors itself
/// every frame, so dragging the chat card (which carries the character) keeps both glued
/// together instead of leaving the list behind.
/// </summary>
public class PetHistoryPanel
{
    private const float TitleH = 34f;
    private const float Width = 272f;
    private const float RowH = 28f;
    private const float RowGap = 7f;
    private const float IconSize = 24f;    // square action buttons at the end of each row
    private const float RowSpacing = 4f;
    private const float ListPad = 8f;      // VerticalLayoutGroup padding, top + bottom
    private const float Gap = 8f;          // gap between the chat card and this one
    private const float MinH = 150f;
    private const float MaxH = 460f;
    private const float Edge = 8f;         // canvas margin

    private RectTransform root;
    private RectTransform list;            // the ScrollRect content
    private ScrollRect scroll;
    private ChatController chat;
    private RectTransform anchor;          // chat card this panel sits beside

    private string renamingId;
    private InputField renameField;
    private string confirmDeleteId;
    private float confirmUntil;
    private Text titleText;                 // also used for one-line export feedback
    private float statusUntil;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(Transform canvas, ChatController controller, RectTransform anchorPanel)
    {
        chat = controller;
        anchor = anchorPanel;

        root = PetPanelChrome.CreateRoot(canvas, "HistoryPanel");
        root.sizeDelta = new Vector2(Width, MaxH);
        // Same reason as the chat card: this one usually hangs outside the character's
        // rectangle, so the window clip has to fold it into the visible region.
        root.gameObject.AddComponent<PetClipContributor>();
        var transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = 0.94f;
        transition.openDuration = 0.15f;
        transition.closeDuration = 0.11f;

        var content = PetPanelChrome.AddTitle(root, "历史对话", () => Show(false), TitleH, out titleText);

        list = PetUIFactory.Scroll(content, out scroll);
        PetUIFactory.Stretch((RectTransform)scroll.transform, 0f, TitleH + 6f, 0f, 8f);

        // A new conversation, a derived title or a finished turn all change the list; the
        // panel is often open while chatting, so keep it live (never during a rename, which
        // would destroy the box the user is typing into).
        chat.OnConversationChanged += _ =>
        {
            if (IsVisible && string.IsNullOrEmpty(renamingId)) { Rebuild(); Place(false); }
        };

        root.gameObject.SetActive(false);
    }

    public void Toggle()
    {
        Show(!IsVisible);
    }

    public void Show(bool visible)
    {
        if (root == null) return;
        if (!visible)
        {
            if (renamingId != null) CommitRename(false);
            confirmDeleteId = null;
            // The list is a satellite of the chat card: while the chat card is still open the
            // host must stay expanded. Collapsing it here made the host shrink and then
            // re-expand on the next HUD frame, which flashed the chat card several times.
            bool chatOpen = anchor != null && anchor.gameObject.activeSelf;
            if (chatOpen)
            {
                var at = anchor.GetComponent<PetPanelTransition>();
                if (at != null && at.IsClosing) chatOpen = false;
            }
            PetPanelChrome.Show(root, false, null, chatOpen);
            return;
        }
        Rebuild();
        PetPanelChrome.Show(root, true, ShowNow);
    }

    /// <summary>Hide without the shrink animation (used when the chat card goes away).</summary>
    public void HideNow()
    {
        if (root == null) return;
        renamingId = null;
        confirmDeleteId = null;
        PetPanelChrome.HideWithoutLayout(root);
    }

    private void ShowNow()
    {
        if (root == null) return;
        var tr = root.GetComponent<PetPanelTransition>();
        if (root.gameObject.activeSelf && (tr == null || !tr.IsClosing))
        {
            root.SetAsLastSibling();
            Place(true);
            return;
        }
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        Place(true);
        if (tr != null) tr.Open();
        else root.localScale = Vector3.one;
    }

    /// <summary>
    /// Slide the card with the dragged character by a screen-pixel delta (canvas Y up).
    /// Mirrors the main card's ShiftByScreen, clamped to the visible part of the host canvas.
    /// </summary>
    public void ShiftByScreen(Vector2 deltaPixels)
    {
        if (root == null || !root.gameObject.activeSelf) return;
        var canvas = root.GetComponentInParent<Canvas>();
        float scale = canvas != null && canvas.scaleFactor > 0.001f ? canvas.scaleFactor : 1f;
        Vector2 p = root.anchoredPosition + deltaPixels / scale;
        var parent = root.parent as RectTransform;
        if (parent == null) return;
        Vector2 area = parent.rect.size;
        float left = p.x;
        float top = -p.y;
        float w = root.sizeDelta.x, h = root.sizeDelta.y;
        float minLeft = Edge, maxLeft = Mathf.Max(minLeft, area.x - Edge - w);
        float minTop = Edge, maxTop = Mathf.Max(minTop, area.y - Edge - h);
        Rect visible;
        var layout = PetWindowLayout.Instance;
        if (layout != null && layout.TryGetVisibleCanvasRect(out visible))
        {
            float visLeft = visible.xMin + area.x * 0.5f + Edge;
            float visRight = visible.xMax + area.x * 0.5f - Edge - w;
            float visTop = area.y * 0.5f - visible.yMax + Edge;
            float visBottom = area.y * 0.5f - visible.yMin - Edge - h;
            minLeft = Mathf.Max(minLeft, visLeft);
            maxLeft = Mathf.Min(maxLeft, visRight);
            minTop = Mathf.Max(minTop, visTop);
            maxTop = Mathf.Min(maxTop, visBottom);
            if (maxLeft < minLeft) maxLeft = minLeft = visLeft;
            if (maxTop < minTop) maxTop = minTop = visTop;
        }
        left = Mathf.Clamp(left, Mathf.Min(minLeft, maxLeft), Mathf.Max(minLeft, maxLeft));
        top = Mathf.Clamp(top, Mathf.Min(minTop, maxTop), Mathf.Max(minTop, maxTop));
        root.anchoredPosition = new Vector2(left, -top);
    }

    public bool ContainsScreenPoint(Vector2 screenPoint)
    {
        return PetPanelChrome.ContainsScreenPoint(root, screenPoint);
    }

    /// <summary>Self-test: both cards' rects, so a placement regression is visible as numbers.</summary>
    public string DumpRects()
    {
        if (root == null) return "history=<null>";
        string chat = anchor != null
            ? " chatPos=" + anchor.anchoredPosition.ToString("0") + " chatSize=" + anchor.rect.size.ToString("0")
            : " chat=<null>";
        return "historyPos=" + root.anchoredPosition.ToString("0") +
               " historySize=" + root.rect.size.ToString("0") +
               " pivot=" + root.pivot + " visible=" + IsVisible + chat;
    }

    /// <summary>
    /// Per-frame housekeeping from the HUD: follow the chat card, and drop a stale delete
    /// confirmation so a row cannot stay armed forever.
    /// </summary>
    public void Tick()
    {
        if (!IsVisible) return;
        if (confirmDeleteId != null && Time.unscaledTime > confirmUntil)
        {
            confirmDeleteId = null;
            Rebuild();
        }
        if (statusUntil > 0f && Time.unscaledTime > statusUntil)
        {
            statusUntil = 0f;
            if (titleText != null) titleText.text = "历史对话";
        }
        Place(false);
    }

    // ---- list ------------------------------------------------------------
    private void Rebuild()
    {
        if (list == null) return;
        foreach (Transform child in list) DestroyGo(child.gameObject);
        renameField = null;

        var items = ChatStore.List();
        FitHeight(items.Count);
        if (items.Count == 0)
        {
            var empty = PetUIFactory.Label(list, "还没有历史对话", 12, PetUIFactory.TextFaint,
                TextAnchor.MiddleLeft, false);
            PetUIFactory.Height(empty.gameObject, 26f);
            return;
        }
        foreach (var c in items) BuildRow(c);
        if (renamingId != null) FocusRename();
    }

    private void BuildRow(Conversation conv)
    {
        var c = conv;
        bool current = chat != null && chat.Current != null && chat.Current.id == c.id;

        if (renamingId == c.id)
        {
            // expandWidth:false — with childForceExpandWidth the layout forces flexible=1 on
            // EVERY child, which silently overrides FixedWidth and splits the row into thirds
            // (the title box came out 59px wide and clipped its text).
            var editRow = PetUIFactory.Row(list, RowH, 5f, false);
            renameField = PetUIFactory.Input(editRow, "对话名称");
            renameField.text = c.title ?? "";
            renameField.characterLimit = 24;
            PetUIFactory.FlexibleWidth(renameField.gameObject);
            // Enter keeps, losing focus does nothing: 取消 must not first commit what was typed.
            renameField.onEndEdit.AddListener(_ =>
            {
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                    CommitRename(true);
            });
            var ok = PetUIFactory.PrimaryBtn(editRow, "确定", () => CommitRename(true), 11);
            PetUIFactory.FixedWidth(ok.gameObject, 42f);
            var cancel = PetUIFactory.GhostBtn(editRow, "取消", () => CommitRename(false), 11);
            PetUIFactory.FixedWidth(cancel.gameObject, 42f);
            return;
        }

        var row = PetUIFactory.Row(list, RowH, RowSpacing, false);

        string title = string.IsNullOrEmpty(c.title) ? "新对话" : c.title;
        if (c.IsMirror) title = "[微信] " + title;
        var open = PetUIFactory.GhostBtn(row, Shorten(title), () => OpenConversation(c.id), 11,
            current ? PetUIFactory.Accent : PetUIFactory.TextMain, 8);
        var label = open.GetComponentInChildren<Text>();
        if (label != null)
        {
            label.alignment = TextAnchor.MiddleLeft;
            PetUIFactory.Stretch((RectTransform)label.transform, 9f, 2f, 5f, 2f);
        }
        PetUIFactory.FlexibleWidth(open.gameObject);

        // Icons instead of words: three of these fit in a 272px card, and each explains
        // itself on hover (see PetTooltip), so the row stays quiet at rest.
        PetUIFactory.IconAction(row, PetGlyph.Pencil, "重命名", () => StartRename(c.id), IconSize);
        PetUIFactory.IconAction(row, PetGlyph.Download, "导出会话记录", () => ExportConversation(c.id), IconSize);
        var del = PetUIFactory.IconAction(row, PetGlyph.Trash, "删除对话",
            () => DeleteConversation(c.id), IconSize, null, null, true, "再次点击确认删除");
        if (confirmDeleteId == c.id) del.SetArmed(true, false);
    }

    private void FitHeight(int rows)
    {
        var parent = root.parent as RectTransform;
        float areaH = parent != null ? parent.rect.height : 700f;

        float listH = rows * (RowH + RowGap) + ListPad * 2f + 2f;
        float h = TitleH + 14f + listH + 10f;
        h = Mathf.Clamp(h, MinH, Mathf.Min(MaxH, Mathf.Max(MinH, areaH - Edge * 2f)));

        var size = root.sizeDelta;
        if (!Mathf.Approximately(size.y, h)) root.sizeDelta = new Vector2(size.x, h);
    }

    private void OpenConversation(string id)
    {
        if (chat == null) return;
        chat.OpenConversation(id);
        // Stay open on purpose: the list is a side card now, so flipping through conversations
        // is the point. Rebuild only to move the accent highlight.
        renamingId = null;
        confirmDeleteId = null;
        Rebuild();
        Place(true);
    }

    private void StartRename(string id)
    {
        renamingId = id;
        confirmDeleteId = null;
        Rebuild();
    }

    private void FocusRename()
    {
        if (renameField == null) return;
        renameField.Select();
        renameField.ActivateInputField();
        renameField.caretPosition = renameField.text != null ? renameField.text.Length : 0;
    }

    private void CommitRename(bool commit)
    {
        string id = renamingId;
        string text = renameField != null ? (renameField.text ?? "").Trim() : "";
        renamingId = null;
        if (renameField != null) renameField.DeactivateInputField();
        renameField = null;
        if (commit && !string.IsNullOrEmpty(id) && text.Length > 0 && chat != null)
            chat.RenameConversation(id, text);
        Rebuild();
        Place(true);
    }

    private void DeleteConversation(string id)
    {
        if (confirmDeleteId != id)
        {
            confirmDeleteId = id;
            confirmUntil = Time.unscaledTime + 3f;
            Rebuild();
            return;
        }
        confirmDeleteId = null;
        if (chat != null) chat.DeleteConversation(id);
        Rebuild();
        Place(true);
    }

    /// <summary>
    /// Writes one conversation to a Markdown file and reveals it in Explorer. Feedback goes
    /// into the card title for two seconds — the row has no space for a toast, and the action
    /// itself is only an icon.
    /// </summary>
    private void ExportConversation(string id)
    {
        var conv = ChatStore.Find(id);
        if (conv == null)
        {
            SetStatus("找不到这条对话");
            return;
        }
        string path = ChatExport.Export(conv);
        if (string.IsNullOrEmpty(path))
        {
            SetStatus("导出失败");
            return;
        }
        SetStatus("已导出");
        ChatExport.Reveal(path);
    }

    private void SetStatus(string text)
    {
        if (titleText == null) return;
        titleText.text = text;
        statusUntil = Time.unscaledTime + 2.2f;
    }

    /// <summary>Self-test: widths actually assigned to a row's children (layout sanity).</summary>
    public string DumpRowLayout()
    {
        if (list == null || list.childCount == 0) return "no rows";
        var row = list.GetChild(0) as RectTransform;
        if (row == null) return "no row rect";
        var sb = new System.Text.StringBuilder("rowW=" + row.rect.width.ToString("0.0"));
        for (int i = 0; i < row.childCount; i++)
        {
            var ch = row.GetChild(i) as RectTransform;
            if (ch == null) continue;
            var le = ch.GetComponent<LayoutElement>();
            sb.Append(" | " + ch.name + " w=" + ch.rect.width.ToString("0.0") +
                      " pref=" + (le != null ? le.preferredWidth.ToString("0.0") : "noLE") +
                      " flex=" + (le != null ? le.flexibleWidth.ToString("0.0") : "-"));
        }
        return sb.ToString();
    }

    /// <summary>Self-test hook: park the hover caption on a row's export button.</summary>
    public void DebugShowTooltip(int index)
    {
        if (list == null || index < 0 || index >= list.childCount) return;
        var row = list.GetChild(index) as RectTransform;
        if (row == null || row.childCount < 3) return;
        PetTooltip.Show("导出会话记录", row.GetChild(2) as RectTransform);
    }

    /// <summary>Self-test hook: enter rename mode on the row at <paramref name="index"/>.</summary>
    public void DebugStartRename(int index)
    {
        var items = ChatStore.List();
        if (index < 0 || index >= items.Count) return;
        StartRename(items[index].id);
        Place(true);
    }

    // ---- placement -------------------------------------------------------
    /// <summary>
    /// Parks the card on the far side of the chat card (the side away from the character), top
    /// edges aligned, clamped into the canvas. Re-run every frame while visible so the two cards
    /// travel together when the chat card — and the pet — is dragged.
    /// </summary>
    private void Place(bool force)
    {
        if (root == null || anchor == null) return;
        var parent = root.parent as RectTransform;
        if (parent == null) return;
        Vector2 area = parent.rect.size;
        if (area.x < 2f || area.y < 2f) return;

        Rect chatRect = RectOf(anchor);
        Vector2 petCentre = PetCentre(area);

        float w = Mathf.Clamp(Width, 180f, Mathf.Max(180f, area.x - Edge * 2f));
        float h = root.sizeDelta.y;

        // Same visible-monitor bounds as the main card: the host canvas can hang past a screen
        // edge, so clamping to its full rect would park the list off-screen.
        float minLeft = Edge;
        float maxLeft = Mathf.Max(minLeft, area.x - Edge - w);
        float minTopLimit = Edge;
        float maxTopLimit = Mathf.Max(minTopLimit, area.y - Edge - h);
        var layout = PetWindowLayout.Instance;
        Rect visible;
        if (layout != null && layout.TryGetVisibleCanvasRect(out visible))
        {
            float visLeft = visible.xMin + area.x * 0.5f;
            float visRight = visible.xMax + area.x * 0.5f;
            float visTop = area.y * 0.5f - visible.yMax;
            float visBottom = area.y * 0.5f - visible.yMin;
            minLeft = Mathf.Max(minLeft, visLeft + Edge);
            maxLeft = Mathf.Min(maxLeft, visRight - Edge - w);
            minTopLimit = Mathf.Max(minTopLimit, visTop + Edge);
            maxTopLimit = Mathf.Min(maxTopLimit, visBottom - Edge - h);
            if (maxLeft < minLeft) maxLeft = minLeft = (visLeft + visRight - w) * 0.5f;
            if (maxTopLimit < minTopLimit) maxTopLimit = minTopLimit = (visTop + visBottom - h) * 0.5f;
        }

        // Prefer the side of the chat card facing away from the pet, so the list never covers
        // the character. Flip when that side has no room; clamping handles the rest.
        bool toRight = chatRect.center.x >= petCentre.x;
        float left = toRight ? chatRect.xMax + Gap : chatRect.xMin - Gap - w;
        if (left < minLeft || left > maxLeft)
        {
            float flipped = toRight ? chatRect.xMin - Gap - w : chatRect.xMax + Gap;
            if (flipped >= minLeft && flipped <= maxLeft) left = flipped;
        }
        left = Mathf.Clamp(left, minLeft, maxLeft);

        float top = Mathf.Clamp(chatRect.yMin, minTopLimit, maxTopLimit);

        root.pivot = new Vector2(0f, 1f);
        var size = new Vector2(w, h);
        if (!Mathf.Approximately(root.sizeDelta.x, w) || !Mathf.Approximately(root.sizeDelta.y, h))
            root.sizeDelta = size;

        // Only write when the position actually moved: assigning anchoredPosition every frame
        // would dirty the layout for nothing while the pet stands still.
        var target = new Vector2(left, -top);
        if (force || (root.anchoredPosition - target).sqrMagnitude > 0.25f)
            root.anchoredPosition = target;
    }

    /// <summary>
    /// Card rect in the canvas' top-left, Y-DOWN frame (so <c>yMin</c> is the TOP edge).
    /// Both cards are created by <see cref="PetPanelChrome.CreateRoot"/>, whose anchor sits on
    /// the canvas' top-left corner, which is what makes this a plain offset computation.
    /// </summary>
    private static Rect RectOf(RectTransform rt)
    {
        Vector2 size = rt.rect.size;
        Vector2 pivot = rt.pivot;
        Vector2 pos = rt.anchoredPosition;
        float left = pos.x - pivot.x * size.x;
        float top = -pos.y - (1f - pivot.y) * size.y;
        return new Rect(left, top, size.x, size.y);
    }

    /// <summary>Character centre in the same Y-DOWN frame, for the "away from the pet" choice.</summary>
    private static Vector2 PetCentre(Vector2 area)
    {
        var layout = PetWindowLayout.Instance;
        Rect pet;
        if (layout != null && layout.TryGetPetCanvasRect(out pet))
            return new Vector2(pet.center.x + area.x * 0.5f, area.y * 0.5f - pet.center.y);
        return new Vector2(area.x * 0.5f, area.y * 0.5f);
    }

    private static string Shorten(string title)
    {
        if (string.IsNullOrEmpty(title)) return "新对话";
        return title.Length > 11 ? title.Substring(0, 11) + "…" : title;
    }

    private static void DestroyGo(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying) Object.Destroy(go);
        else Object.DestroyImmediate(go);
    }
}
