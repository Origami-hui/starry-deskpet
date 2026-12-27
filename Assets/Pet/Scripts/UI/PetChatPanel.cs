using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using SFB;

/// <summary>
/// Chat card (log + input + conversation management), rebuilt in code:
/// header with the conversation title and close, a small toolbar, a streaming
/// message log with light bubbles, and an input row. Draggable by its title bar.
/// </summary>
public class PetChatPanel
{
    private const float TitleH = 38f;
    private const float ToolbarH = 30f;
    // Input composer height is user-resizable by dragging the divider above it (persisted in
    // PlayerPrefs). 60px is the smallest height that fits one text line + the embedded bottom
    // button strip; larger values grow upward while the buttons stay pinned to the corners.
    private const float InputHMin = 60f;
    private const float InputHMax = 180f;
    private const string InputHeightPref = "starry.chatInputHeight";
    private float inputH = InputHMin;
    // Breathing room below the input row, matching the 10px gap between the separator and the
    // input above it, so the row no longer hugs the card's bottom edge.
    private const float InputBottomPad = 10f;
    // Composer skin: attach (bottom-left) and send (bottom-right) live INSIDE the input frame.
    // Text/placeholder reserve the bottom strip; chip and buttons keep fixed sizes on resize.
    private const float InputSidePad = 11f;
    private const float InputTopPad = 6f;
    private const float InputBtnBottom = 4f;
    private const float InputBtnSize = 26f;
    private const float InputSendW = 46f;
    private const float InputTextBottom = InputBtnBottom + InputBtnSize + 2f;   // 32
    // Bubbles no longer span the whole card: a narrower chip reads as a chat, and leaves a
    // clear left/right gutter so the two speakers are distinguishable at a glance.
    private const float BubbleWidth = 236f;
    // Expanded process card (思考 / 工具调用) body cap: beyond this the entries scroll inside the
    // card with the wheel instead of pushing the conversation off screen.
    private const float TraceBodyMaxHeight = 280f;

    private const float ListTop = TitleH + 10f + ToolbarH + 8f;   // 86
    private float ListBottom { get { return inputH + InputBottomPad + 14f; } }
    // Pending-image chip: sits directly under the log. While it is visible the log bottom moves
    // up by this height so the two never overlap.
    private const float AttachRowH = 26f;
    private float AttachRowBottom { get { return inputH + InputBottomPad + 13f; } }

    private RectTransform root;
    private PetPanelDrag drag;
    private RectTransform logGo;
    private RectTransform logContent;
    private ScrollRect logScroll;
    private InputField input;
    private Text titleText;
    private ChatController chat;
    // Pending attachment for the next turn. Selected with the attach icon, cleared after send.
    private string pendingAttachmentPath;
    private RectTransform attachRow;
    private Image attachThumb;
    private Text attachThumbExt;
    private Text attachName;
    private PetIconButton attachRemove;
    private Texture2D pendingTexture;
    // True only while attachThumb.sprite is a per-image Sprite.Create (not the shared Round sprite).
    private bool attachThumbOwned;
    private GameObject previewOverlay;
    private PetIconButton attachBtn;

    /// <summary>
    /// The history list lives in its own card beside this one (see <see cref="PetHistoryPanel"/>);
    /// the toolbar's 历史 button only toggles it. The HUD wires the two together because the
    /// history card needs this card's rect to park itself next to it.
    /// </summary>
    public PetHistoryPanel History;
    private PetRichText streamingText;
    // Raw Markdown received so far. The label is re-rendered from this every delta, because
    // converting incrementally would leave half-open bold tags behind and turn the rest of
    // the message bold.
    private string streamingRaw = "";
    private PetIconButton deleteBtn;
    private float lastDeleteClick = -10f;

    // ---- history pagination ----------------------------------------------
    // Long conversations used to build every bubble and every process card up front, which made
    // opening an old chat slower the longer it grew. Only the newest page is materialised now;
    // scrolling to the top of the log prepends the previous page on demand.
    private const int MessagePageSize = 10;
    private int windowStart;          // index in Current.messages of the first rendered message
    private string windowConvId = ""; // conversation the window belongs to
    private bool deferScroll;         // building a page must not auto-scroll on every bubble
    private float nextOlderLoadAt;    // small cooldown after a rebuild / page load
    private Text olderHint;           // "scroll up to load older" row at the top of the log

    /// <summary>
    /// One collapsible "process" card, anchored to the assistant bubble that follows it.
    /// Kept as data (not just GameObjects) so a full log rebuild (OnConversationChanged at
    /// the end of every turn) preserves both the entries and the user's expand/collapse state.
    /// </summary>
    private class TraceBlock
    {
        public string ConversationId;
        public int AnchorMessageIndex;
        public readonly List<HarnessTraceEvent> Entries = new List<HarnessTraceEvent>();
        public bool Expanded;                 // collapsed by default, click to expand
        public RectTransform Root;
        public RectTransform ScrollHost;     // capped scroll box (shown only while expanded)
        public RectTransform Body;           // content inside the scroll viewport
        public PetTraceScroll Scroll;
        public RectTransform HeaderRow;      // the clickable header line (kept fixed while expanding)
        public Text HeaderText;
        public int Reasoning, ToolCall, ToolResult, Status, Error;
        // Last tool that was called, so the collapsed header can say what is running right now.
        public string LastToolName;
        // Consecutive reasoning deltas are merged into one entry (streaming thinking).
        public HarnessTraceEvent ReasoningEntry;
        public Text ReasoningDetailLabel;
    }

    private readonly List<TraceBlock> traceBlocks = new List<TraceBlock>();
    // Persisted conversations can have more than the old 20-card in-memory cap; this keeps a
    // long history's process cards until the conversation itself is reloaded.
    private const int MaxTraceBlocks = 80;
    private TraceBlock currentBlock;
    private int currentAnchor = -1;
    private float spinnerTimer;
    private int spinnerFrame;

    // ---- "/" skill picker ------------------------------------------------
    // Typing "/" (or "/prefix") at the caret opens a slim list right above the input row;
    // Up/Down move, Tab/Enter insert "/name " without sending, Esc closes.
    private const int MaxSkillRows = 6;
    private const float SkillRowH = 22f;
    private const float SkillPopupH = 5f + MaxSkillRows * SkillRowH + (MaxSkillRows - 1) * 1f + 5f;
    private RectTransform skillPopup;
    private Text skillPopupEmpty;
    private readonly Text[] skillRowText = new Text[MaxSkillRows];
    private readonly Image[] skillRowBg = new Image[MaxSkillRows];
    private readonly Button[] skillRowBtn = new Button[MaxSkillRows];
    private readonly List<PetSkill> skillMatches = new List<PetSkill>();
    private int skillIndex;
    private bool skillPopupOpen;
    private float skillPopupIgnoreInputUntil;
    private int suppressSubmitFrame = -1;
    // Selected skill is shown as a violet pill at the head of the input (like DSH /
    // WorkBuddy's skill mention); the InputField holds only the draft after the pill and
    // ComposeInputText() re-attaches "/name " on submit.
    private RectTransform skillChip;
    private Text skillChipText;
    private float skillChipWidth;
    private string activeSkillName = "";
    private bool settingSkillChip;
    // Set when the "/" picker is open and Enter makes uGUI's MultiLineNewline InputField insert
    // a '\n' before Tick runs; Tick removes that transient newline and picks the skill instead.
    private int pendingEnterNewlineAt = -1;

    // ---- resizable input row ---------------------------------------------
    private RectTransform inputRt;
    private RectTransform footLineRt;
    private Image footLineImg;
    private RectTransform dividerRt;
    private Image dividerImg;
    private Color footLineBaseColor;
    private bool resizingInput;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    /// <summary>The card rect, so the history card can sit beside it.</summary>
    public RectTransform Root { get { return root; } }

    public void Build(Transform canvas, ChatController controller)
    {
        chat = controller;
        var canvasRt = canvas as RectTransform;

        root = PetPanelChrome.CreateRoot(canvas, "ChatPanel");
        drag = PetPanelChrome.AddDrag(root, canvasRt);
        // The card is taller than the character, so the clip contributor added above keeps the
        // bottom rows (input box, footer) inside the window instead of cutting them off.
        var content = PetPanelChrome.AddTitle(root, "对话", () => Show(false), TitleH, out titleText);

        // ---- toolbar -----------------------------------------------------
        // expandWidth:false — with childForceExpandWidth the layout forces flexible=1 on every
        // child and the 30px trash button silently stretches to fill the rest of the row.
        var toolbar = PetUIFactory.Row(content, ToolbarH, 6f, false);
        PetUIFactory.AnchorTop(toolbar, TitleH + 10f, ToolbarH);
        PetUIFactory.IconTextAction(toolbar, PetGlyph.List, "历史", "在独立面板中查看历史对话",
            () => { if (History != null) History.Toggle(); }, 72f);
        PetUIFactory.IconTextAction(toolbar, PetGlyph.Plus, "新建", "新建空白对话",
            () => { chat.NewConversation(); RefreshAll(); }, 72f);
        // Push the destructive action to the far edge so it is nowhere near the two safe ones.
        var toolbarSpacer = new GameObject("Spacer", typeof(RectTransform));
        toolbarSpacer.transform.SetParent(toolbar, false);
        PetUIFactory.FlexibleWidth(toolbarSpacer, 1f);
        deleteBtn = PetUIFactory.IconAction(toolbar, PetGlyph.Trash, "删除当前对话",
            DeleteWithConfirm, ToolbarH, null, null, true, "再次点击确认删除");

        inputH = Mathf.Clamp(PlayerPrefs.GetFloat(InputHeightPref, InputHMin), InputHMin, InputHMax);

        // ---- message log -------------------------------------------------
        logContent = PetUIFactory.Scroll(content, out logScroll);
        logGo = (RectTransform)logScroll.transform;
        PetUIFactory.FillBetween(logGo, ListTop, ListBottom);

        // ---- separator + drag handle above the input ---------------------
        var footLine = PetUIFactory.Hairline(content, 1f);
        footLineRt = (RectTransform)footLine.transform;
        footLineImg = footLine;
        footLineBaseColor = footLineImg.color;
        PetUIFactory.AnchorBottom(footLineRt, inputH + InputBottomPad + 10f, 1f);

        // An 8px transparent strip over the hairline: drag up/down to resize the input row.
        var dividerGo = new GameObject("InputResize", typeof(RectTransform), typeof(Image), typeof(EventTrigger));
        dividerGo.transform.SetParent(content, false);
        dividerRt = (RectTransform)dividerGo.transform;
        dividerImg = dividerGo.GetComponent<Image>();
        dividerImg.color = new Color(1f, 1f, 1f, 0f);
        dividerImg.raycastTarget = true;
        PetUIFactory.AnchorBottom(dividerRt, inputH + InputBottomPad + 7f, 8f);
        BuildInputResizeTrigger(dividerGo.GetComponent<EventTrigger>());

        // ---- input composer ----------------------------------------------
        // One rounded input frame: the text area sits on top while the attach key (bottom-left)
        // and send key (bottom-right) live INSIDE the frame. Dragging the divider above only
        // changes the frame height; both keys keep their fixed size, pinned to the corners.
        input = PetUIFactory.Input(content, "和 Starry 说点什么…");
        inputRt = (RectTransform)input.transform;
        PetUIFactory.AnchorBottom(inputRt, InputBottomPad, inputH);
        // MultiLineNewline makes the resizable height useful: Enter submits (handled in Tick,
        // skipping IME composition), Shift+Enter inserts a newline.
        input.lineType = InputField.LineType.MultiLineNewline;
        input.textComponent.alignment = TextAnchor.UpperLeft;
        input.textComponent.verticalOverflow = VerticalWrapMode.Overflow;
        input.textComponent.horizontalOverflow = HorizontalWrapMode.Wrap;
        var phText = input.placeholder as Text;
        if (phText != null) phText.alignment = TextAnchor.UpperLeft;
        input.onEndEdit.AddListener(OnInputEndEdit);
        input.onValueChanged.AddListener(OnInputChanged);
        BuildSkillChip();
        ApplyInputInsets();

        // 附件按钮：内嵌输入框左下角，回形针图标（支持图片 / PDF / TXT / Excel / Word / PPT 等）。
        var attachBg = new Color(0.067f, 0.067f, 0.102f, 0.06f);
        attachBtn = PetUIFactory.IconAction(input.transform, PetGlyph.Paperclip,
            "上传附件（图片 / PDF / TXT / Excel / Word / PPT 等）", PickAttachment,
            InputBtnSize, PetUIFactory.TextDim, attachBg);
        PinInputCorner((RectTransform)attachBtn.transform, false, 8f, InputBtnBottom, InputBtnSize, InputBtnSize);

        // 发送按钮：内嵌输入框右下角，拖拽改高度时保持固定尺寸。
        var sendBtn = PetUIFactory.IconAction(input.transform, PetGlyph.Send, "发送（Enter）", Submit,
            InputBtnSize, Color.white, PetUIFactory.Accent, false, null, InputSendW);
        PinInputCorner((RectTransform)sendBtn.transform, true, 8f, InputBtnBottom, InputSendW, InputBtnSize);

        // Pending-attachment chip above the composer: image thumbnail (click to zoom) or a
        // file-type tile for documents, then the name and a remove key.
        attachRow = PetUIFactory.Row(content, AttachRowH, 5f, false);
        PetUIFactory.AnchorBottom(attachRow, AttachRowBottom, AttachRowH);

        var thumbGo = new GameObject("AttachmentThumb", typeof(RectTransform), typeof(Image), typeof(Button));
        thumbGo.transform.SetParent(attachRow, false);
        attachThumb = thumbGo.GetComponent<Image>();
        attachThumb.color = Color.white;
        attachThumb.preserveAspect = true;
        attachThumb.raycastTarget = true;
        var thumbBtn = thumbGo.GetComponent<Button>();
        thumbBtn.targetGraphic = attachThumb;
        thumbBtn.onClick.AddListener(OnAttachmentThumbClick);
        PetUIFactory.FixedWidth(thumbGo, AttachRowH - 2f);

        attachThumbExt = PetUIFactory.Label(thumbGo.transform, "", 9, PetUIFactory.Accent,
            TextAnchor.MiddleCenter, false, true);
        PetUIFactory.Stretch((RectTransform)attachThumbExt.transform, 0f, 0f, 0f, 0f);
        attachThumbExt.raycastTarget = false;
        attachThumbExt.gameObject.SetActive(false);

        attachName = PetUIFactory.Label(attachRow, "", 11, PetUIFactory.TextDim,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(attachName.gameObject);

        attachRemove = PetUIFactory.IconAction(attachRow, PetGlyph.Close, "移除附件",
            ClearPendingAttachment, AttachRowH - 4f);
        attachRow.gameObject.SetActive(false);

        BuildSkillPopup(content);

        chat.OnConversationChanged += _ => RefreshAll();
        chat.OnMessageAdded += OnMessageAdded;
        chat.OnAssistantDelta += OnDelta;
        chat.OnError += ShowError;
        chat.OnTrace += OnTrace;

        RefreshAll();
        root.gameObject.SetActive(false);
    }

    /// <summary>
    /// Slides the card by a screen-pixel delta. The pet's "position" is a logical rectangle
    /// (the camera compensates), so the uGUI panel does not move with it on its own; the HUD
    /// calls this each frame while the character is being dragged so the card travels with it.
    /// </summary>
    public void ShiftByScreen(Vector2 deltaPixels)
    {
        PetPanelChrome.ShiftByScreen(root, drag, deltaPixels);
    }

    /// <summary>True when the screen point is over this (visible) card.</summary>
    public bool ContainsScreenPoint(Vector2 screenPoint)
    {
        return PetPanelChrome.ContainsScreenPoint(root, screenPoint);
    }

    /// <summary>Current card position, for the self test.</summary>
    public Vector2 RootPosition { get { return PetPanelChrome.RootPosition(root); } }

    /// <summary>Hide without touching the host window. Used when swapping panels so the
    /// outgoing panel cannot cancel the incoming one's pending host transition.</summary>
    public void HideWithoutLayout()
    {
        CloseImagePreview();
        CloseSkillPopup();
        if (History != null) History.HideNow();
        PetPanelChrome.HideWithoutLayout(root);
    }

    public void Show(bool visible)
    {
        // 每次打开聊天面板都把当前会话记成“最后一次选择”，重启后原样恢复。
        if (visible && chat != null) chat.RememberCurrentConversation();
        if (!visible) { CloseImagePreview(); CloseSkillPopup(); }
        // The history card is a satellite of this one: it must never outlive it.
        if (!visible && History != null && History.IsVisible) History.Show(false);
        bool changed = PetPanelChrome.Show(root, visible, ShowNow);
        if (changed) { if (visible) PetAudio.PanelOpen(); else PetAudio.PanelClose(); }
    }

    private void ShowNow()
    {
        if (root == null) return;
        var tr = root.GetComponent<PetPanelTransition>();
        // Re-opening during the shrink must cancel it instead of being ignored.
        if (root.gameObject.activeSelf && (tr == null || !tr.IsClosing)) return;

        root.gameObject.SetActive(true);
        SyncPosition();
        if (tr != null) tr.Open();
        else root.localScale = Vector3.one;
    }

    private void SyncPosition()
    {
        Canvas.ForceUpdateCanvases();
        if (drag != null) drag.PlaceBesidePet();
        // The log is kept in sync by the chat events even while hidden. Rebuilding every bubble
        // here would add a visible hitch to the open transition for no benefit.
        ScrollToBottom();
    }

    /// <summary>Self-test hook: append a message straight into the log (no network, no store).</summary>
    public void DebugAppend(string text, string role)
    {
        if (root == null || !root.gameObject.activeSelf) return;
        AppendBubble(text, role);
    }

    /// <summary>External (non-backend) error, e.g. TTS synthesis failure, shown in the same
    /// collapsible process card as backend traces and expanded immediately.</summary>
    public void AppendTraceError(string message)
    {
        if (root == null || string.IsNullOrEmpty(message)) return;
        OnTrace(new HarnessTraceEvent(HarnessTraceKind.Error, "语音输出", message));
    }

    public void FocusInput()
    {
        if (input != null) input.ActivateInputField();
    }

    /// <summary>Pins a child to one bottom corner of the input frame with a fixed size.</summary>
    private static void PinInputCorner(RectTransform rt, bool right, float sidePad, float bottomPad,
                                       float width, float height)
    {
        float ax = right ? 1f : 0f;
        rt.anchorMin = rt.anchorMax = new Vector2(ax, 0f);
        rt.pivot = new Vector2(ax, 0f);
        rt.anchoredPosition = new Vector2(right ? -sidePad : sidePad, bottomPad);
        rt.sizeDelta = new Vector2(width, height);
    }

    /// <summary>
    /// InputField's text/placeholder are stretched children; keep their insets in sync with the
    /// bottom button strip and the optional skill pill so they never overlap the keys or chip.
    /// </summary>
    private void ApplyInputInsets()
    {
        if (input == null || input.textComponent == null) return;
        float left = InputSidePad;
        if (skillChip != null && skillChip.gameObject.activeSelf) left += skillChipWidth + 6f;
        var tr = (RectTransform)input.textComponent.transform;
        tr.offsetMin = new Vector2(left, InputTextBottom);
        tr.offsetMax = new Vector2(-InputSidePad, -InputTopPad);
        if (input.placeholder != null)
        {
            var pr = (RectTransform)input.placeholder.transform;
            pr.offsetMin = new Vector2(left, InputTextBottom);
            pr.offsetMax = new Vector2(-InputSidePad, -InputTopPad);
        }
    }

    private static void AddEventTrigger(EventTrigger trigger, EventTriggerType type,
                                        UnityAction<BaseEventData> fn)
    {
        var entry = new EventTrigger.Entry { eventID = type };
        entry.callback.AddListener(fn);
        trigger.triggers.Add(entry);
    }

    private void BuildInputResizeTrigger(EventTrigger trigger)
    {
        if (trigger == null) return;
        AddEventTrigger(trigger, EventTriggerType.PointerEnter, _ =>
        {
            if (footLineImg != null) footLineImg.color = PetUIFactory.Accent;
        });
        AddEventTrigger(trigger, EventTriggerType.PointerExit, _ =>
        {
            if (footLineImg != null && !resizingInput) footLineImg.color = footLineBaseColor;
        });
        AddEventTrigger(trigger, EventTriggerType.BeginDrag, _ => resizingInput = true);
        AddEventTrigger(trigger, EventTriggerType.Drag, e =>
        {
            if (!resizingInput) return;
            var pe = e as PointerEventData;
            if (pe == null) return;
            var c = root != null ? root.GetComponentInParent<Canvas>() : null;
            float scale = c != null && c.scaleFactor > 0.01f ? c.scaleFactor : 1f;
            SetInputHeight(inputH + pe.delta.y / scale);
        });
        AddEventTrigger(trigger, EventTriggerType.EndDrag, _ =>
        {
            resizingInput = false;
            if (footLineImg != null) footLineImg.color = footLineBaseColor;
        });
    }

    private void SetInputHeight(float h)
    {
        h = Mathf.Clamp(h, InputHMin, InputHMax);
        if (Mathf.Abs(h - inputH) < 0.25f) return;
        inputH = h;
        PlayerPrefs.SetFloat(InputHeightPref, inputH);
        PlayerPrefs.Save();
        ApplyInputHeight();
    }

    private void ApplyInputHeight()
    {
        if (logGo != null) PetUIFactory.FillBetween(logGo, ListTop, ListBottom);
        if (footLineRt != null) PetUIFactory.AnchorBottom(footLineRt, inputH + InputBottomPad + 10f, 1f);
        if (dividerRt != null) PetUIFactory.AnchorBottom(dividerRt, inputH + InputBottomPad + 7f, 8f);
        if (inputRt != null) PetUIFactory.AnchorBottom(inputRt, InputBottomPad, inputH);
        if (attachRow != null) PetUIFactory.AnchorBottom(attachRow, AttachRowBottom, AttachRowH);
        if (skillPopup != null) PetUIFactory.AnchorBottom(skillPopup, inputH + InputBottomPad + 6f, SkillPopupH);
        ScrollToBottom();
    }

    /// <summary>True when the chat card is visible and the input field owns keyboard focus.</summary>
    public bool IsInputFocused
    {
        get
        {
            return input != null && input.isFocused &&
                   root != null && root.gameObject.activeSelf;
        }
    }

    /// <summary>
    /// Voice transcript captured while the input was focused: put the full text into the input
    /// for editing instead of sending it. An active skill pill (if any) stays at the head of
    /// the row and the transcript goes into the draft after it, so Submit() still composes
    /// "/name " + edited text. Returns false when the card is not visible so the voice caller
    /// can fall back to the normal auto-send path.
    /// </summary>
    public bool AppendVoiceDraft(string text)
    {
        if (string.IsNullOrEmpty(text) || input == null || root == null || !root.gameObject.activeSelf)
            return false;
        CloseSkillPopup();
        string existing = input.text ?? "";
        string merged = string.IsNullOrEmpty(existing) ? text : existing + text;
        // Suppress onValueChanged so the programmatic text never re-opens the "/" picker.
        settingSkillChip = true;
        input.text = merged;
        int caret = input.text.Length;
        input.caretPosition = caret;
        input.selectionAnchorPosition = caret;
        input.selectionFocusPosition = caret;
        settingSkillChip = false;
        input.ActivateInputField();
        input.MoveTextEnd(false);
        return true;
    }

    /// <summary>Called every frame by the HUD to reset the delete button hint.</summary>
    public void Tick()
    {
        if (deleteBtn != null && deleteBtn.Armed && Time.unscaledTime - lastDeleteClick > 2f)
            deleteBtn.SetArmed(false);
        TickSpinner();
        CheckScrollForOlderPage();
        TickSkillPopup();
        TickSkillChip();
        // MultiLineNewline does not fire onEndEdit on Enter, so submit explicitly here.
        // Shift+Enter inserts a newline, and Enter while composing an IME candidate is ignored.
        if (!skillPopupOpen && suppressSubmitFrame != Time.frameCount &&
            input != null && input.isFocused && Input.GetKeyDown(KeyCode.Return) &&
            !Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift) &&
            string.IsNullOrEmpty(Input.compositionString))
            Submit();
    }

    /// <summary>
    /// While the log is open, reaching the very top asks for the previous page of history.
    /// Only fires when the content actually scrolls (otherwise "at the top" just means it fits)
    /// and a short cooldown keeps one wheel burst from loading several pages in a frame.
    /// </summary>
    private void CheckScrollForOlderPage()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        if (logScroll == null || logContent == null || deferScroll) return;
        if (Time.unscaledTime < nextOlderLoadAt) return;
        if (!HasOlderMessages) return;
        RectTransform vp = logScroll.viewport != null ? logScroll.viewport : logGo;
        float vpH = vp != null ? vp.rect.height : 0f;
        if (vpH <= 0f) return;
        if (logContent.rect.height <= vpH + 1f) return;
        if (logScroll.verticalNormalizedPosition < 0.999f) return;
        LoadOlderPage();
    }

    private bool HasOlderMessages
    {
        get
        {
            return chat != null && chat.Current != null && chat.Current.messages != null &&
                   chat.Current.messages.Count > 0 &&
                   windowConvId == chat.Current.id && windowStart > 0;
        }
    }

    private void TrimTraceBlocks()
    {
        // Evict the block anchored to the oldest message, not simply the first list entry:
        // pagination hydrates older pages after the newest ones, so insertion order no longer
        // tracks message order.
        while (traceBlocks.Count > MaxTraceBlocks)
        {
            int oldest = 0;
            for (int i = 1; i < traceBlocks.Count; i++)
                if (traceBlocks[i].AnchorMessageIndex < traceBlocks[oldest].AnchorMessageIndex) oldest = i;
            var old = traceBlocks[oldest];
            if (old.Root != null) DestroyGo(old.Root.gameObject);
            traceBlocks.RemoveAt(oldest);
        }
    }

    /// <summary>Materialise the page of messages older than the current window and keep the
    /// viewport on what the user was reading (content grows above it, not below).</summary>
    private bool LoadOlderPage()
    {
        if (!HasOlderMessages) return false;
        var messages = chat.Current.messages;
        string convId = windowConvId;
        int oldStart = windowStart;
        int newStart = Mathf.Max(0, oldStart - MessagePageSize);

        // Restore persisted process cards for this page (they were never hydrated or were
        // evicted by the in-memory block cap while older pages were off screen).
        HydrateSavedTraces(convId, newStart, oldStart);
        TrimTraceBlocks();

        float vpH = logScroll != null && logScroll.viewport != null ? logScroll.viewport.rect.height : 0f;
        if (vpH <= 0.5f && logGo != null) vpH = logGo.rect.height;
        float oldH = logContent.rect.height;
        float oldScrollable = Mathf.Max(0f, oldH - vpH);
        float normalized = logScroll != null ? logScroll.verticalNormalizedPosition : 0f;
        float fromBottom = oldScrollable * Mathf.Clamp01(normalized);

        int beforeChildren = logContent.childCount;
        // Building old assistant bubbles resets the live streaming label/raw text; keep them so
        // a turn still in flight keeps updating its own bubble after the prepend.
        string savedRaw = streamingRaw;
        var savedStreamingText = streamingText;
        deferScroll = true;
        try
        {
            for (int i = newStart; i < oldStart; i++)
            {
                var block = traceBlocks.Find(b => b.ConversationId == convId && b.AnchorMessageIndex == i);
                if (block != null && block.Root == null) BuildTraceCard(block);
                AppendBubble(messages[i].content, messages[i].role);
            }
        }
        finally
        {
            deferScroll = false;
            streamingRaw = savedRaw;
            streamingText = savedStreamingText;
        }

        // New nodes were appended at the bottom; move them (order preserved) right after the
        // top hint row, ahead of the existing messages.
        int created = logContent.childCount - beforeChildren;
        if (created > 0)
        {
            var moved = new List<Transform>(created);
            for (int i = 0; i < created; i++) moved.Add(logContent.GetChild(beforeChildren + i));
            for (int i = 0; i < moved.Count; i++) moved[i].SetSiblingIndex(1 + i);
        }

        windowStart = newStart;
        UpdateOlderHint();

        // Recompute layout, then restore the previous distance from the bottom of the content.
        LayoutRebuilder.ForceRebuildLayoutImmediate(logContent);
        Canvas.ForceUpdateCanvases();
        float newScrollable = Mathf.Max(0f, logContent.rect.height - vpH);
        if (logScroll != null && newScrollable > 0.5f)
            logScroll.verticalNormalizedPosition = Mathf.Clamp01(fromBottom / newScrollable);
        nextOlderLoadAt = Time.unscaledTime + 0.12f;
        return true;
    }

    private void CreateOlderHint()
    {
        olderHint = PetUIFactory.Label(logContent, "", 11, PetUIFactory.TextDim,
            TextAnchor.MiddleCenter, false);
        olderHint.gameObject.name = "OlderHint";
        olderHint.raycastTarget = false;
        olderHint.gameObject.SetActive(false);
    }

    private void UpdateOlderHint()
    {
        if (olderHint == null) return;
        int older = HasOlderMessages ? windowStart : 0;
        if (older > 0)
        {
            olderHint.text = "↑ 上滑加载更早的消息（还有 " + older + " 条）";
            olderHint.gameObject.SetActive(true);
        }
        else olderHint.gameObject.SetActive(false);
    }

    /// <summary>
    /// Composer attach key: pick an image or a document. Documents are validated right here
    /// (so a scanned/empty PDF fails immediately instead of at send time); the text is
    /// re-extracted by ChatController when the turn is actually submitted.
    /// </summary>
    private void PickAttachment()
    {
        var filters = new[]
        {
            new ExtensionFilter("支持的附件",
                "png", "jpg", "jpeg", "gif", "webp",
                "pdf", "txt", "md", "csv", "tsv", "json", "xml", "yaml", "yml", "log",
                "docx", "xlsx", "xlsm", "pptx"),
            new ExtensionFilter("图片", "png", "jpg", "jpeg", "gif", "webp"),
            new ExtensionFilter("文档", "pdf", "txt", "md", "csv", "tsv", "json", "xml",
                "docx", "xlsx", "xlsm", "pptx", "log"),
            new ExtensionFilter("所有文件", "*")
        };
        string[] paths = StandaloneFileBrowser.OpenFilePanel("选择附件（图片 / PDF / TXT / Excel / Word 等）",
            "", filters, false);
        if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;
        string path = paths[0];
        PetAttachmentKind kind = PetAttachment.Classify(path);
        if (kind == PetAttachmentKind.Unsupported)
        {
            ShowError(File.Exists(path) ? PetAttachment.UnsupportedMessage() : "附件文件不存在或已被移动");
            return;
        }

        if (kind == PetAttachmentKind.Image)
        {
            if (!ImageAttachment.IsSupportedImage(path))
            {
                ShowError("图片无法读取（支持 PNG/JPEG/GIF/WebP，≤16MB）");
                return;
            }
            Texture2D tex = LoadImageTexture(path);
            if (tex == null)
            {
                ShowError("图片预览失败（PNG/JPEG 可直接预览，GIF/WebP 仍可发送）");
                // Keep the attachment: preview is cosmetic, the model still receives the original.
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.SetPixel(0, 0, PetUIFactory.TextDim);
                tex.SetPixel(1, 1, PetUIFactory.TextDim);
                tex.Apply();
            }
            if (pendingTexture != null) Object.Destroy(pendingTexture);
            pendingTexture = tex;
            pendingAttachmentPath = path;
            if (attachThumb != null)
            {
                if (attachThumb.sprite != null && attachThumbOwned) Object.Destroy(attachThumb.sprite);
                attachThumb.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f), 100f);
                attachThumbOwned = true;
                attachThumb.type = Image.Type.Simple;
                attachThumb.preserveAspect = true;
                attachThumb.color = Color.white;
            }
            if (attachThumbExt != null) attachThumbExt.gameObject.SetActive(false);
        }
        else
        {
            string extracted, err;
            if (!PetAttachment.TryExtractDocument(path, out extracted, out err))
            {
                ShowError(err ?? "附件无法读取");
                return;
            }
            if (pendingTexture != null)
            {
                Object.Destroy(pendingTexture);
                pendingTexture = null;
            }
            if (attachThumb != null)
            {
                if (attachThumb.sprite != null && attachThumbOwned) Object.Destroy(attachThumb.sprite);
                attachThumb.sprite = PetUIFactory.Round(6);
                attachThumbOwned = false;
                attachThumb.type = Image.Type.Sliced;
                attachThumb.preserveAspect = false;
                attachThumb.color = PetUIFactory.AccentSoft;
            }
            pendingAttachmentPath = path;
            if (attachThumbExt != null)
            {
                attachThumbExt.text = PetAttachment.TileLabel(path);
                attachThumbExt.gameObject.SetActive(true);
            }
        }

        if (attachName != null)
        {
            string nm = PetAttachment.DisplayName(pendingAttachmentPath);
            string type = kind == PetAttachmentKind.Image ? "" : " · " + PetAttachment.TypeLabel(pendingAttachmentPath);
            attachName.text = nm + type;
        }
        if (attachRow != null) attachRow.gameObject.SetActive(true);
        if (logScroll != null) PetUIFactory.FillBetween(logGo, ListTop, ListBottom + AttachRowH);
        ScrollToBottom();
    }

    private static Texture2D LoadImageTexture(string path)
    {
        try
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            return tex.LoadImage(File.ReadAllBytes(path)) ? tex : null;
        }
        catch
        {
            return null;
        }
    }

    private void OnAttachmentThumbClick()
    {
        if (!string.IsNullOrEmpty(pendingAttachmentPath) &&
            PetAttachment.Classify(pendingAttachmentPath) == PetAttachmentKind.Image)
            OpenImagePreview();
    }

    private void ClearPendingAttachment()
    {
        CloseImagePreview();
        pendingAttachmentPath = null;
        if (pendingTexture != null)
        {
            Object.Destroy(pendingTexture);
            pendingTexture = null;
        }
        if (attachThumb != null)
        {
            if (attachThumb.sprite != null && attachThumbOwned) Object.Destroy(attachThumb.sprite);
            attachThumb.sprite = null;
            attachThumbOwned = false;
            attachThumb.type = Image.Type.Simple;
            attachThumb.color = Color.white;
        }
        if (attachThumbExt != null)
        {
            attachThumbExt.text = "";
            attachThumbExt.gameObject.SetActive(false);
        }
        if (attachName != null) attachName.text = "";
        if (attachRow != null) attachRow.gameObject.SetActive(false);
        if (logScroll != null) PetUIFactory.FillBetween(logGo, ListTop, ListBottom);
        ScrollToBottom();
    }

    private void OpenImagePreview()
    {
        if (string.IsNullOrEmpty(pendingAttachmentPath) || pendingTexture == null || previewOverlay != null) return;

        if (root == null) return;

        // Anchor the overlay to the chat card, NOT the root Canvas. The canvas spans the whole
        // (dual-monitor) transparent host window, so a full-stretch child there dimmed both
        // screens and centred the card in the gap between them. Inside `root` the cover only
        // darkens the panel and the preview sits where the user actually clicked.
        var cover = new GameObject("ImagePreviewOverlay", typeof(RectTransform), typeof(Image), typeof(Button));
        cover.transform.SetParent(root, false);
        cover.transform.SetAsLastSibling();
        var coverRt = (RectTransform)cover.transform;
        PetUIFactory.Stretch(coverRt, 0f, 0f, 0f, 0f);
        var coverImg = cover.GetComponent<Image>();
        // Keep the dim modest and let the panel's own rounded sprite/clip define the silhouette;
        // a solid black over the whole canvas edge read as an ugly opaque rectangle.
        coverImg.color = new Color(0.06f, 0.05f, 0.10f, 0.62f);
        coverImg.raycastTarget = true;
        var coverBtn = cover.GetComponent<Button>();
        coverBtn.targetGraphic = coverImg;
        coverBtn.onClick.AddListener(CloseImagePreview);

        // Card fits inside the 356px-wide panel with a small gutter. Critical: Image.type must be
        // Sliced. Assigning the 9-slice sprite to a plain Simple image stretched its 36px corners
        // to 320x400 and produced the jagged border the user saw.
        float cardW = Mathf.Min(320f, PetUIFactory.PanelWidth - 24f);
        float cardH = Mathf.Min(400f, PetUIFactory.PanelMaxHeight - 120f);
        var card = new GameObject("PreviewCard", typeof(RectTransform), typeof(Image));
        card.transform.SetParent(coverRt, false);
        var cardRt = (RectTransform)card.transform;
        cardRt.anchorMin = cardRt.anchorMax = new Vector2(0.5f, 0.5f);
        cardRt.pivot = new Vector2(0.5f, 0.5f);
        cardRt.sizeDelta = new Vector2(cardW, cardH);
        var cardImg = card.GetComponent<Image>();
        cardImg.sprite = PetUIFactory.Round(16);
        cardImg.type = Image.Type.Sliced;
        cardImg.color = Color.white;
        cardImg.raycastTarget = true;

        var big = new GameObject("BigImage", typeof(RectTransform), typeof(Image));
        big.transform.SetParent(cardRt, false);
        var bigRt = (RectTransform)big.transform;
        PetUIFactory.Stretch(bigRt, 14f, 14f, 14f, 14f);
        var bigImg = big.GetComponent<Image>();
        bigImg.sprite = attachThumb != null ? attachThumb.sprite : null;
        bigImg.preserveAspect = true;
        bigImg.raycastTarget = false;

        var closeBtn = PetUIFactory.IconAction(cardRt, PetGlyph.Close, "关闭预览",
            CloseImagePreview, 28f);
        var closeRt = (RectTransform)closeBtn.transform;
        closeRt.anchorMin = closeRt.anchorMax = new Vector2(1f, 1f);
        closeRt.pivot = new Vector2(1f, 1f);
        closeRt.anchoredPosition = new Vector2(-8f, -8f);

        previewOverlay = cover;
    }

    private void CloseImagePreview()
    {
        if (previewOverlay == null) return;
        DestroyGo(previewOverlay);
        previewOverlay = null;
    }

    public void Submit()
    {
        if (input == null) return;
        if (suppressSubmitFrame == Time.frameCount) return;
        if (skillPopupOpen)
        {
            // Enter while the picker is open selects a skill instead of sending.
            if (skillMatches.Count > 0)
            {
                ConsumePendingEnterNewline();
                PickSkillAt(skillIndex);
            }
            else CloseSkillPopup();
            return;
        }
        string text = ComposeInputText();
        // Allow an attachment-only turn: a file with no caption is a valid question.
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrEmpty(pendingAttachmentPath)) return;
        // 只读会话（主动搭话记录 / 微信镜像）不拦也不报错：ChatController 会静默切到最近的
        // 可写会话并把这一句发进去（语音热键走同一条路），用户只看到对话列表自动换了一张。
        input.text = "";
        ClearActiveSkill();
        streamingText = null;
        string attachment = pendingAttachmentPath;
        ClearPendingAttachment();
        if (!string.IsNullOrEmpty(attachment))
            chat.SendWithAttachment(text, attachment);
        else
            chat.Send(text);
        ScrollToBottom();
    }

    private void OnInputEndEdit(string _)
    {
        if (suppressSubmitFrame == Time.frameCount) return;
        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            Submit();
    }

    // ---- "/" skill picker & skill pill ------------------------------------

    /// <summary>
    /// Violet pill at the head of the input (same look as the earlier DSH-style skill chip).
    /// The pill is a separate child of the input frame; the InputField only stores the draft
    /// text after it, and ComposeInputText() re-attaches "/name " on submit.
    /// </summary>
    private void BuildSkillChip()
    {
        if (input == null) return;
        var go = new GameObject("SkillChip", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(input.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(InputSidePad, -5f);
        rt.sizeDelta = new Vector2(80f, 22f);
        var img = go.GetComponent<Image>();
        img.sprite = PetUIFactory.Round(6);
        img.type = Image.Type.Sliced;
        img.color = PetUIFactory.AccentSoft;
        img.raycastTarget = true;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(ClearActiveSkill);
        skillChipText = PetUIFactory.Label(go.transform, "", 11, PetUIFactory.Accent,
            TextAnchor.MiddleCenter, false, true);
        PetUIFactory.Stretch((RectTransform)skillChipText.transform, 6f, 0f, 6f, 0f);
        go.AddComponent<PetHintHover>().Bind("技能引用，点击移除（或在开头按退格）");
        skillChip = rt;
        skillChip.gameObject.SetActive(false);
    }

    private void SetActiveSkill(string name, string rest)
    {
        activeSkillName = name ?? "";
        if (skillChip == null || skillChipText == null || input == null) return;
        skillChipText.text = "/" + activeSkillName;
        Canvas.ForceUpdateCanvases();
        skillChipWidth = Mathf.Clamp(skillChipText.preferredWidth + 16f, 48f, 200f);
        skillChip.sizeDelta = new Vector2(skillChipWidth, 22f);
        skillChip.gameObject.SetActive(true);
        ApplyInputInsets();
        settingSkillChip = true;
        input.text = rest ?? "";
        int pos = input.text.Length;
        input.caretPosition = pos;
        input.selectionAnchorPosition = pos;
        input.selectionFocusPosition = pos;
        settingSkillChip = false;
    }

    private void ClearActiveSkill()
    {
        activeSkillName = "";
        skillChipWidth = 0f;
        if (skillChip != null) skillChip.gameObject.SetActive(false);
        ApplyInputInsets();
    }

    private string ComposeInputText()
    {
        string raw = input != null ? (input.text ?? "") : "";
        return string.IsNullOrEmpty(activeSkillName) ? raw : ("/" + activeSkillName + " " + raw);
    }

    private void TickSkillChip()
    {
        if (input == null || !input.isFocused || string.IsNullOrEmpty(activeSkillName)) return;
        if (Input.GetKeyDown(KeyCode.Backspace) && input.caretPosition == 0 &&
            input.selectionAnchorPosition == input.selectionFocusPosition)
            ClearActiveSkill();
    }

    private static bool TryLeadingSkill(string text, out string name, out string rest)
    {
        name = "";
        rest = "";
        if (string.IsNullOrEmpty(text) || text[0] != '/') return false;
        int i = 1;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '-' || text[i] == '_')) i++;
        if (i <= 1 || i >= text.Length || text[i] != ' ') return false;
        name = text.Substring(1, i - 1);
        if (name.Length > 32) return false;
        var sk = PetSkillStore.Get(name);
        if (sk == null || !sk.IsActive) return false;
        rest = text.Substring(i + 1);
        return true;
    }

    private void BuildSkillPopup(RectTransform content)
    {
        skillPopup = PetUIFactory.Card(content, "SkillPopup", 8, PetUIFactory.CardBg, PetUIFactory.BorderColor);
        PetUIFactory.AnchorBottom(skillPopup, inputH + InputBottomPad + 6f, SkillPopupH);
        var vlg = skillPopup.gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.spacing = 1f;
        vlg.padding = new RectOffset(5, 5, 5, 5);
        vlg.childControlHeight = true;
        vlg.childControlWidth = true;
        vlg.childForceExpandHeight = false;
        vlg.childForceExpandWidth = true;
        vlg.childAlignment = TextAnchor.UpperLeft;
        var le = skillPopup.gameObject.AddComponent<LayoutElement>();
        le.preferredHeight = SkillPopupH;

        skillPopupEmpty = PetUIFactory.Label(skillPopup, "", 11, PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        PetUIFactory.Height(skillPopupEmpty.gameObject, SkillRowH);
        skillPopupEmpty.horizontalOverflow = HorizontalWrapMode.Overflow;

        for (int i = 0; i < MaxSkillRows; i++)
        {
            var go = new GameObject("SkillRow" + i, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(skillPopup, false);
            var img = go.GetComponent<Image>();
            img.sprite = PetUIFactory.Round(6);
            img.type = Image.Type.Sliced;
            img.color = Color.clear;
            img.raycastTarget = true;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.None;
            int idx = i;
            btn.onClick.AddListener(() => PickSkillAt(idx));
            var rowLe = go.AddComponent<LayoutElement>();
            rowLe.preferredHeight = SkillRowH;
            rowLe.flexibleHeight = 0f;
            var label = PetUIFactory.Label(go.transform, "", 11, PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
            PetUIFactory.Stretch((RectTransform)label.transform, 6f, 0f, 6f, 0f);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            skillRowText[i] = label;
            skillRowBg[i] = img;
            skillRowBtn[i] = btn;
        }
        skillPopup.gameObject.SetActive(false);
        // PetUIFactory.Card adds its own layout-group-free rect; make sure the card paints above
        // the log and below nothing important.
        skillPopup.SetAsLastSibling();
    }

    private void OnInputChanged(string text)
    {
        if (settingSkillChip || suppressSubmitFrame == Time.frameCount) return;
        string cur = text ?? "";
        // Enter confirming the "/" picker: uGUI's MultiLineNewline InputField inserts '\n'
        // BEFORE PetHUD.Tick runs. Without this guard that newline closes the picker as "no
        // slash token" and Tick then sends the half-typed text. Hold the picker open and
        // remember the transient newline; TickConfirm removes it and picks the highlighted skill.
        if (skillPopupOpen && skillMatches.Count > 0 && input != null && cur.Length > 0 &&
            string.IsNullOrEmpty(Input.compositionString) &&
            (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
        {
            int pos = Mathf.Clamp(input.caretPosition, 1, cur.Length);
            if (cur[pos - 1] == '\n')
            {
                pendingEnterNewlineAt = pos - 1;
                return;
            }
        }
        string leadName, leadRest;
        if (TryLeadingSkill(cur, out leadName, out leadRest))
        {
            SetActiveSkill(leadName, leadRest);
            cur = leadRest;
        }
        if (!skillPopupOpen && string.IsNullOrEmpty(cur)) return;
        if (!string.IsNullOrEmpty(cur) && cur.IndexOf('/') < 0) { CloseSkillPopup(); return; }
        RefreshSkillPopup();
    }

    private void RefreshSkillPopup()
    {
        if (input == null || skillPopup == null) return;
        string text = input.text ?? "";
        int caret = Mathf.Clamp(input.caretPosition, 0, text.Length);
        int tokenStart = caret;
        while (tokenStart > 0 && !char.IsWhiteSpace(text[tokenStart - 1])) tokenStart--;
        string token = text.Substring(tokenStart, caret - tokenStart);
        if (token.Length == 0 || token[0] != '/' || !IsSkillToken(token.Substring(1)))
        {
            CloseSkillPopup();
            return;
        }
        string prefix = token.Substring(1).ToLowerInvariant();
        var all = PetSkillStore.EnabledSkills();
        skillMatches.Clear();
        foreach (var sk in all)
        {
            if (sk == null || !sk.IsValid) continue;
            string n = (sk.Name ?? "").ToLowerInvariant();
            string d = (sk.Description ?? "").ToLowerInvariant();
            if (prefix.Length == 0 || n.StartsWith(prefix) || n.Contains(prefix) || d.Contains(prefix))
                skillMatches.Add(sk);
        }
        // Name-prefix matches first, then alphabetical.
        skillMatches.Sort((a, b) =>
        {
            bool ap = a.Name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase);
            bool bp = b.Name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase);
            if (ap != bp) return ap ? -1 : 1;
            return string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase);
        });
        if (skillMatches.Count > MaxSkillRows) skillMatches.RemoveRange(MaxSkillRows, skillMatches.Count - MaxSkillRows);
        skillIndex = Mathf.Clamp(skillIndex, 0, Mathf.Max(0, skillMatches.Count - 1));

        if (!skillPopupOpen)
        {
            skillPopupOpen = true;
            skillPopup.gameObject.SetActive(true);
            skillPopup.SetAsLastSibling();
        }
        Canvas.ForceUpdateCanvases();
        // Card padding 5+5 and row label inset 6+6.
        float maxW = Mathf.Max(60f, skillPopup.rect.width - 22f);
        bool empty = skillMatches.Count == 0;
        skillPopupEmpty.gameObject.SetActive(empty);
        if (empty)
        {
            string emptyText = string.IsNullOrEmpty(prefix)
                ? "还没有技能，去「技能」面板创建或导入"
                : "没有匹配「/" + prefix + "」的技能";
            skillPopupEmpty.text = FitSkillRowText(skillPopupEmpty, emptyText, maxW);
        }
        for (int i = 0; i < MaxSkillRows; i++)
        {
            bool on = i < skillMatches.Count;
            if (skillRowBtn[i] != null) skillRowBtn[i].gameObject.SetActive(on);
            if (!on) continue;
            var sk = skillMatches[i];
            string desc = string.IsNullOrEmpty(sk.Description) ? "" : "  " + ClipSkillDesc(sk.Description, 80);
            skillRowText[i].text = FitSkillRowText(skillRowText[i], "/" + sk.Name + desc, maxW);
            skillRowBg[i].color = i == skillIndex ? PetUIFactory.AccentSoft : new Color(0, 0, 0, 0);
        }
    }

    /// <summary>Trim a popup row to the actual pixel width and append "…" instead of overflowing.</summary>
    private static string FitSkillRowText(Text label, string text, float maxWidth)
    {
        if (label == null || string.IsNullOrEmpty(text) || maxWidth <= 10f) return text;
        var settings = label.GetGenerationSettings(new Vector2(maxWidth, label.fontSize * 2f));
        var gen = new TextGenerator();
        if (gen.GetPreferredWidth(text, settings) <= maxWidth) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (gen.GetPreferredWidth(text.Substring(0, mid) + "…", settings) <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return lo > 0 ? text.Substring(0, lo) + "…" : "…";
    }

    private static bool IsSkillToken(string s)
    {
        if (string.IsNullOrEmpty(s)) return true;
        if (s.Length > 32) return false;
        foreach (char c in s)
        {
            if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '-' && c != '_')
                return false;
        }
        return true;
    }

    private static string ClipSkillDesc(string s, int max)
    {
        s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > max ? s.Substring(0, max) + "…" : s;
    }

    private void CloseSkillPopup()
    {
        pendingEnterNewlineAt = -1;
        if (!skillPopupOpen) return;
        skillPopupOpen = false;
        skillMatches.Clear();
        if (skillPopup != null) skillPopup.gameObject.SetActive(false);
    }

    /// <summary>
    /// uGUI inserted a '\n' on the Enter that is supposed to pick the highlighted skill (it is
    /// a MultiLineNewline field, so Return is processed as a character in EventSystem.Update,
    /// before PetHUD.Tick). Remove exactly that transient character and put the caret back
    /// where it was so PickSkillAt sees the original "/prefix" token.
    /// </summary>
    private void ConsumePendingEnterNewline()
    {
        if (pendingEnterNewlineAt < 0 || input == null) return;
        int at = pendingEnterNewlineAt;
        pendingEnterNewlineAt = -1;
        string s = input.text ?? "";
        if (at < 0 || at >= s.Length || s[at] != '\n') return;
        string cleaned = s.Remove(at, 1);
        settingSkillChip = true;
        input.text = cleaned;
        int c = Mathf.Clamp(at, 0, cleaned.Length);
        input.caretPosition = c;
        input.selectionAnchorPosition = c;
        input.selectionFocusPosition = c;
        settingSkillChip = false;
    }

    private void TickSkillPopup()
    {
        if (!skillPopupOpen || input == null || root == null || !root.gameObject.activeSelf) return;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            CloseSkillPopup();
            return;
        }
        if (skillMatches.Count == 0) return;
        if (Input.GetKeyDown(KeyCode.DownArrow))
        {
            skillIndex = (skillIndex + 1) % skillMatches.Count;
            RefreshSkillPopup();
        }
        else if (Input.GetKeyDown(KeyCode.UpArrow))
        {
            skillIndex = (skillIndex - 1 + skillMatches.Count) % skillMatches.Count;
            RefreshSkillPopup();
        }
        else if (Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
        {
            if (!string.IsNullOrEmpty(Input.compositionString)) return;
            ConsumePendingEnterNewline();
            PickSkillAt(skillIndex);
        }
    }

    private void PickSkillAt(int i)
    {
        if (i < 0 || i >= skillMatches.Count) { CloseSkillPopup(); return; }
        string name = skillMatches[i].Name;
        string text = input != null ? (input.text ?? "") : "";
        int caret = input != null ? Mathf.Clamp(input.caretPosition, 0, text.Length) : text.Length;
        int tokenStart = caret;
        while (tokenStart > 0 && !char.IsWhiteSpace(text[tokenStart - 1])) tokenStart--;
        string before = text.Substring(0, tokenStart);
        string after = caret < text.Length ? text.Substring(caret) : "";
        CloseSkillPopup();
        if (input == null) return;
        SetActiveSkill(name, before + after);
        // Re-focus in all cases: a mouse pick on a row steals focus from the input first,
        // while a keyboard pick arrives with the field already focused.
        input.ActivateInputField();
        input.MoveTextEnd(false);
        suppressSubmitFrame = Time.frameCount;
        // Ignore the programmatic onValueChanged echo in this frame.
        skillPopupIgnoreInputUntil = Time.unscaledTime + 0.01f;
    }

    /// <summary>技能面板「使用」：在输入框显示技能引用标签并聚焦，用户接着写请求后回车。</summary>
    public void BeginSkill(string name)
    {
        if (input == null || string.IsNullOrEmpty(name)) return;
        CloseSkillPopup();
        SetActiveSkill(name, "");
        input.ActivateInputField();
        input.MoveTextEnd(false);
        suppressSubmitFrame = Time.frameCount;
        skillPopupIgnoreInputUntil = Time.unscaledTime + 0.01f;
    }

    private void RefreshAll()
    {
        if (logContent == null) return;
        string convId = chat.Current != null ? chat.Current.id : "";
        // Process cards belong to a conversation; drop the ones from a previous one, then
        // restore the persisted cards for this conversation (history reload / app restart).
        traceBlocks.RemoveAll(b => b.ConversationId != convId);
        var allMessages = chat.Current != null ? chat.Current.messages : null;
        int total = allMessages != null ? allMessages.Count : 0;
        // Default view is the newest page only: a long history is materialised page by page
        // as the user scrolls up, instead of building every bubble up front.
        windowConvId = convId;
        windowStart = Mathf.Max(0, total - MessagePageSize);
        HydrateSavedTraces(convId, windowStart, total);
        TrimTraceBlocks();
        currentBlock = null;
        int newestAnchor = int.MinValue;
        foreach (var b in traceBlocks)
        {
            if (b.AnchorMessageIndex >= newestAnchor)
            {
                newestAnchor = b.AnchorMessageIndex;
                currentBlock = b;
            }
        }
        foreach (var b in traceBlocks)
        {
            b.Root = null; b.ScrollHost = null; b.Body = null; b.Scroll = null; b.HeaderRow = null;
            b.HeaderText = null; b.ReasoningDetailLabel = null;
        }
        foreach (Transform child in logContent) DestroyGo(child.gameObject);
        streamingText = null;
        streamingRaw = "";
        CreateOlderHint();

        deferScroll = true;
        try
        {
            if (allMessages != null)
            {
                for (int i = windowStart; i < total; i++)
                {
                    var block = traceBlocks.Find(b => b.ConversationId == convId && b.AnchorMessageIndex == i);
                    if (block != null) BuildTraceCard(block);
                    AppendBubble(allMessages[i].content, allMessages[i].role);
                }
            }
            // Cards whose anchor matches no rendered message (e.g. a startup backend error) go
            // last. Cards belonging to older, not-yet-loaded pages stay dormant data only.
            foreach (var b in traceBlocks)
                if (b.Root == null && (b.AnchorMessageIndex < 0 || b.AnchorMessageIndex >= total))
                    BuildTraceCard(b);
        }
        finally { deferScroll = false; }

        UpdateOlderHint();
        if (titleText != null)
        {
            string t = chat.Current != null && !string.IsNullOrEmpty(chat.Current.title)
                ? chat.Current.title
                : "对话";
            if (chat.Current != null && chat.Current.IsMirror) t = "[微信] " + t;
            titleText.text = t.Length > 16 ? t.Substring(0, 16) + "…" : t;
        }
        ScrollToBottom();
        nextOlderLoadAt = Time.unscaledTime + 0.25f;
    }

    /// <summary>
    /// Rebuilds TraceBlock data from <see cref="ChatMessage.trace"/> (saved in chats.json) for
    /// messages in [from, to) whose card is not already in memory. Called per rendered page so
    /// a long conversation only hydrates the cards that are actually shown. Cards from the live
    /// turn are always newer/more complete than the last saved snapshot, so they are left untouched.
    /// </summary>
    private void HydrateSavedTraces(string convId, int from, int to)
    {
        var msg = chat != null && chat.Current != null ? chat.Current.messages : null;
        if (msg == null || string.IsNullOrEmpty(convId)) return;
        int start = Mathf.Max(0, from);
        int end = Mathf.Min(to, msg.Count);
        for (int i = start; i < end; i++)
        {
            var saved = msg[i] != null ? msg[i].trace : null;
            if (saved == null || saved.Count == 0) continue;
            if (traceBlocks.Exists(b => b.ConversationId == convId && b.AnchorMessageIndex == i)) continue;
            var block = new TraceBlock { ConversationId = convId, AnchorMessageIndex = i };
            foreach (var s in saved)
            {
                if (s == null) continue;
                HarnessTraceKind kind;
                if (!System.Enum.TryParse<HarnessTraceKind>(s.kind ?? "", true, out kind))
                    kind = HarnessTraceKind.Status;
                var ev = new HarnessTraceEvent(kind, s.title ?? "", s.detail ?? "");
                block.Entries.Add(ev);
                CountTrace(block, kind);
                if (kind == HarnessTraceKind.ToolCall) block.LastToolName = ShortToolName(ev.Title);
            }
            if (block.Entries.Count > 0) traceBlocks.Add(block);
        }
    }

    private void AppendBubble(string text, string role, bool streaming = false)
    {
        if (role == "system")
        {
            var wrap = PetUIFactory.Card(logContent, "ErrorCard", 10, PetUIFactory.DangerSoft, PetUIFactory.DangerSoft);
            var errorLayout = wrap.gameObject.AddComponent<VerticalLayoutGroup>();
            errorLayout.padding = new RectOffset(11, 11, 9, 9);
            errorLayout.childControlHeight = true;
            errorLayout.childControlWidth = true;
            errorLayout.childForceExpandHeight = false;
            errorLayout.childForceExpandWidth = true;
            wrap.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            PetUIFactory.Label(wrap, "⚠ " + text, 12, PetUIFactory.Danger, TextAnchor.UpperLeft);
            ScrollToBottom();
            return;
        }

        bool isUser = role == "user";
        // A full-width row aligns its single (narrow) bubble to the right for the user and
        // to the left for Starry. Without it the scroll view's VerticalLayoutGroup stretches
        // every chip to the card width and both speakers look identical.
        // Built directly (not via PetUIFactory.Row): Row() writes preferredHeight=0, which
        // would fight the ContentSizeFitter and collapse the bubble.
        var rowGo = new GameObject("BubbleRow", typeof(RectTransform), typeof(HorizontalLayoutGroup),
            typeof(ContentSizeFitter));
        rowGo.transform.SetParent(logContent, false);
        var row = (RectTransform)rowGo.transform;
        row.anchorMin = new Vector2(0f, 1f);
        row.anchorMax = new Vector2(1f, 1f);
        row.pivot = new Vector2(0.5f, 1f);
        row.sizeDelta = new Vector2(0f, 0f);
        row.anchoredPosition = Vector2.zero;
        var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
        rowLayout.padding = new RectOffset(0, 0, 0, 0);
        rowLayout.spacing = 0f;
        rowLayout.childAlignment = isUser ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
        rowLayout.childControlWidth = false;
        rowLayout.childForceExpandWidth = false;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandHeight = false;
        rowGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var bubble = PetUIFactory.Bubble(row, "Bubble",
            isUser ? PetUIFactory.Accent : new Color(0.957f, 0.957f, 0.969f, 1f), isUser);
        var bubbleRt = (RectTransform)bubble.transform;
        bubbleRt.anchorMin = new Vector2(isUser ? 1f : 0f, 1f);
        bubbleRt.anchorMax = bubbleRt.anchorMin;
        bubbleRt.pivot = new Vector2(isUser ? 1f : 0f, 1f);
        bubbleRt.anchoredPosition = Vector2.zero;
        bubbleRt.sizeDelta = new Vector2(BubbleWidth, 0f);
        var le = bubble.gameObject.AddComponent<LayoutElement>();
        le.minWidth = BubbleWidth;
        le.preferredWidth = BubbleWidth;
        le.flexibleWidth = 0f;

        var layout = bubble.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(13, 13, 9, 9);
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        bubble.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // An empty assistant bubble is the "waiting for the first token" state. "…" alone read as
        // a stuck ellipsis, so say what is happening; DSH sends no deltas, which means this label
        // is what the user stares at for the whole tool loop.
        string shown = string.IsNullOrEmpty(text) ? (isUser ? "…" : "◌ 正在思考…") : text;
        if (isUser)
        {
            // User input keeps its literal Markdown, but URLs are still clickable.
            var plain = PetUIFactory.RichLabel(bubble, MarkdownText.EscapeOnly(shown), 13,
                Color.white, TextAnchor.UpperLeft);
            plain.lineSpacing = 1.16f;
            plain.SetLinks(ChatMarkdown.LinksInPlain(shown));
            streamingText = null;
        }
        else
        {
            streamingRaw = string.IsNullOrEmpty(text) ? "" : text;
            FillAssistantBubble(bubble, shown, streaming);
        }
        ScrollToBottom();
    }

    /// <summary>
    /// Assistant content: rich text with underlined links, plus inline images / flowcharts.
    /// While streaming we only refresh the text label (media appears once the reply is complete).
    /// </summary>
    private void FillAssistantBubble(RectTransform bubble, string raw, bool streaming)
    {
        streamingText = null;
        if (streaming)
        {
            string rich;
            List<PetRichText.LinkSpan> links;
            ChatMarkdown.ParseTextOnly(raw, out rich, out links);
            streamingText = PetUIFactory.RichLabel(bubble, rich, 13, PetUIFactory.TextMain, TextAnchor.UpperLeft);
            streamingText.lineSpacing = 1.16f;
            streamingText.SetLinks(links);
            return;
        }

        foreach (var block in ChatMarkdown.Parse(raw))
        {
            if (block.Kind == ChatMarkdown.BlockKind.Text)
            {
                var label = PetUIFactory.RichLabel(bubble, block.Rich, 13,
                    PetUIFactory.TextMain, TextAnchor.UpperLeft);
                label.lineSpacing = 1.16f;
                label.SetLinks(block.Links);
            }
            else if (block.Kind == ChatMarkdown.BlockKind.Image)
            {
                PetChatMedia.AddImage(bubble, block.Url, block.Alt);
            }
            else if (block.Kind == ChatMarkdown.BlockKind.Mermaid)
            {
                PetChatMedia.AddFlowChart(bubble, block.Code);
            }
        }
    }

    private void OnMessageAdded(ChatMessage m)
    {
        if (m != null && m.role == "user")
        {
            // Both the user and the empty assistant placeholder are already in Current.messages;
            // anchor this turn's process card right before that assistant bubble.
            currentAnchor = chat.Current != null && chat.Current.messages != null
                ? chat.Current.messages.Count - 1 : -1;
            currentBlock = null;
        }
        // Display-only attachment marker. It lives only in the bubble — never in m.content, so
        // it cannot leak into the LLM history on later turns.
        string shown = m != null ? m.content : "";
        if (m != null && !string.IsNullOrEmpty(m.imagePath))
        {
            bool image = PetAttachment.Classify(m.imagePath) == PetAttachmentKind.Image;
            string mark = (image ? "🖼 " : "📎 ") + PetAttachment.DisplayName(m.imagePath);
            shown = string.IsNullOrEmpty(shown) ? mark : mark + "\n" + shown;
        }
        AppendBubble(shown, m != null ? m.role : "assistant",
            m != null && m.role == "assistant");
    }

    // ---- collapsible process card (WorkBuddy-style "thought / tool call" block) --------
    private void OnTrace(HarnessTraceEvent ev)
    {
        if (logContent == null || ev == null) return;
        string convId = chat.Current != null ? chat.Current.id : "";
        if (currentBlock == null || currentBlock.Root == null ||
            currentBlock.ConversationId != convId || currentBlock.AnchorMessageIndex != currentAnchor)
        {
            currentBlock = traceBlocks.Find(b => b.ConversationId == convId && b.AnchorMessageIndex == currentAnchor);
            if (currentBlock == null)
            {
                currentBlock = new TraceBlock { ConversationId = convId, AnchorMessageIndex = currentAnchor };
                traceBlocks.Add(currentBlock);
                if (traceBlocks.Count > MaxTraceBlocks) TrimTraceBlocks();
            }
            if (currentBlock.Root == null) BuildTraceCard(currentBlock);
        }

        // SSE reasoning arrives one chunk at a time; merge consecutive chunks into a single row.
        if (ev.Kind == HarnessTraceKind.Reasoning && currentBlock.ReasoningEntry != null &&
            currentBlock.Entries.Count > 0 &&
            ReferenceEquals(currentBlock.Entries[currentBlock.Entries.Count - 1], currentBlock.ReasoningEntry))
        {
            string merged = currentBlock.ReasoningEntry.Detail + ev.Detail;
            if (merged.Length > 2000) merged = merged.Substring(0, 2000);
            currentBlock.ReasoningEntry.Detail = merged;
            if (currentBlock.ReasoningDetailLabel != null)
                currentBlock.ReasoningDetailLabel.text = MarkdownText.EscapeOnly(merged);
            if (currentBlock.Scroll != null) currentBlock.Scroll.RefreshFit(true);
            ScrollToBottom();
            return;
        }

        currentBlock.Entries.Add(ev);
        CountTrace(currentBlock, ev.Kind);
        if (ev.Kind == HarnessTraceKind.ToolCall) currentBlock.LastToolName = ShortToolName(ev.Title);
        var detailLabel = AddTraceEntry(currentBlock, ev);
        if (ev.Kind == HarnessTraceKind.Reasoning)
        {
            currentBlock.ReasoningEntry = ev;
            currentBlock.ReasoningDetailLabel = detailLabel;
        }
        if (currentBlock.Scroll != null) currentBlock.Scroll.RefreshFit(true);
        // The card stays collapsed while the turn runs: the header already carries the live
        // state and the counts, and auto-expanding on an error used to leave an unrelated
        // failure showing pages of model reasoning for the rest of the conversation.
        UpdateTraceHeader(currentBlock);
        ScrollToBottom();
    }

    private void BuildTraceCard(TraceBlock block)
    {
        var card = PetUIFactory.Card(logContent, "TraceCard", 10,
            new Color(0.969f, 0.967f, 0.988f, 1f), PetUIFactory.BorderColor);
        var vl = card.gameObject.AddComponent<VerticalLayoutGroup>();
        vl.padding = new RectOffset(8, 8, 6, 6);
        vl.spacing = 4f;
        vl.childControlHeight = true;
        vl.childControlWidth = true;
        vl.childForceExpandHeight = false;
        vl.childForceExpandWidth = true;
        card.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var header = PetUIFactory.GhostBtn(card, "", () => ToggleTrace(block), 11, PetUIFactory.TextDim, 7);
        PetUIFactory.Height(header.gameObject, 26f);
        var ht = header.GetComponentInChildren<Text>();
        if (ht != null)
        {
            ht.alignment = TextAnchor.MiddleLeft;
            PetUIFactory.Stretch((RectTransform)ht.transform, 9f, 2f, 8f, 2f);
        }
        block.HeaderRow = (RectTransform)header.transform;
        block.HeaderText = ht;

        // Capped scroll box: the expanded trace card never grows past TraceBodyMaxHeight; the
        // remaining entries live inside this view and scroll with the wheel (see PetTraceScroll).
        var box = new GameObject("TraceScroll", typeof(RectTransform), typeof(PetTraceScroll),
            typeof(LayoutElement));
        box.transform.SetParent(card, false);
        var scroll = box.GetComponent<PetTraceScroll>();
        var host = box.GetComponent<LayoutElement>();
        host.preferredHeight = 1f;
        host.minHeight = 0f;
        host.flexibleHeight = 0f;

        var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
        viewport.transform.SetParent(box.transform, false);
        var vpImg = viewport.GetComponent<Image>();
        vpImg.color = new Color(1f, 1f, 1f, 0.004f);
        viewport.GetComponent<Mask>().showMaskGraphic = false;
        var vpRt = (RectTransform)viewport.transform;
        PetUIFactory.Stretch(vpRt, 0f, 0f, 0f, 0f);

        var body = new GameObject("TraceBody", typeof(RectTransform), typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        body.transform.SetParent(viewport.transform, false);
        var bodyRt = (RectTransform)body.transform;
        bodyRt.anchorMin = new Vector2(0f, 1f);
        bodyRt.anchorMax = new Vector2(1f, 1f);
        bodyRt.pivot = new Vector2(0.5f, 1f);
        bodyRt.offsetMin = Vector2.zero;
        bodyRt.offsetMax = Vector2.zero;
        var bl = body.GetComponent<VerticalLayoutGroup>();
        bl.padding = new RectOffset(4, 10, 2, 2);
        bl.spacing = 6f;
        bl.childControlHeight = true;
        bl.childControlWidth = true;
        bl.childForceExpandHeight = false;
        bl.childForceExpandWidth = true;
        body.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll.outer = logScroll;
        scroll.body = bodyRt;
        scroll.host = host;
        scroll.maxHeight = TraceBodyMaxHeight;
        scroll.viewport = vpRt;
        scroll.content = bodyRt;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 60f;
        scroll.inertia = false;
        // Slim bar on the right edge of the capped box; shown only while the body overflows.
        var traceBar = PetUIFactory.VerticalScrollbar(box.transform, 4f, 2f, 2f);
        scroll.verticalScrollbar = traceBar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        scroll.verticalScrollbarSpacing = 0f;

        block.Scroll = scroll;
        block.ScrollHost = (RectTransform)box.transform;
        block.Body = bodyRt;
        box.SetActive(block.Expanded);

        block.Root = card;
        block.ReasoningEntry = null;
        block.ReasoningDetailLabel = null;
        block.LastToolName = null;
        foreach (var e in block.Entries)
        {
            var label = AddTraceEntry(block, e);
            if (e.Kind == HarnessTraceKind.Reasoning)
            {
                block.ReasoningEntry = e;
                block.ReasoningDetailLabel = label;
            }
            else if (e.Kind == HarnessTraceKind.ToolCall)
            {
                block.LastToolName = ShortToolName(e.Title);
            }
        }
        UpdateTraceHeader(block);
        if (block.Expanded && block.Scroll != null) block.Scroll.RefreshFit(false);
    }

    /// <summary>Returns the detail label so streaming reasoning can keep appending to it.</summary>
    private Text AddTraceEntry(TraceBlock block, HarnessTraceEvent ev)
    {
        if (block.Body == null) return null;
        var row = new GameObject("TraceEntry", typeof(RectTransform), typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        row.transform.SetParent(block.Body, false);
        var vl = row.GetComponent<VerticalLayoutGroup>();
        vl.padding = new RectOffset(4, 4, 2, 2);
        vl.spacing = 2f;
        vl.childControlHeight = true;
        vl.childControlWidth = true;
        vl.childForceExpandHeight = false;
        vl.childForceExpandWidth = true;
        row.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var title = PetUIFactory.Label(row.transform,
            TraceIcon(ev.Kind) + " " + MarkdownText.EscapeOnly(ev.Title), 11,
            TraceColor(ev.Kind), TextAnchor.UpperLeft, true, true);
        title.lineSpacing = 1.1f;
        if (!string.IsNullOrEmpty(ev.Detail))
        {
            string d = ev.Detail.Length > 1600 ? ev.Detail.Substring(0, 1600) + "…" : ev.Detail;
            var detail = PetUIFactory.Label(row.transform, MarkdownText.EscapeOnly(d), 11,
                PetUIFactory.TextDim, TextAnchor.UpperLeft);
            detail.lineSpacing = 1.14f;
            return detail;
        }
        return null;
    }

    private void ToggleTrace(TraceBlock block)
    {
        // Expanding/collapsing changes the card's height in the middle of the log. The header the
        // user just clicked must stay exactly where it is on screen and the body unfolds below
        // it - never let a layout shift or a scroll-to-bottom drag that line up under the cursor.
        // Anchor on the HEADER ROW (not the card: the card's pivot is its centre, so its own
        // position moves by half the height change when it grows).
        bool anchored = logScroll != null && logScroll.viewport != null && block.HeaderRow != null;
        Vector2 beforeLocal = anchored
            ? (Vector2)logScroll.viewport.InverseTransformPoint(block.HeaderRow.position)
            : Vector2.zero;

        block.Expanded = !block.Expanded;
        if (block.ScrollHost != null) block.ScrollHost.gameObject.SetActive(block.Expanded);
        if (block.Expanded && block.Scroll != null)
        {
            block.Scroll.RefreshFit(false);
            block.Scroll.verticalNormalizedPosition = 1f;   // read from the top of the process
        }
        UpdateTraceHeader(block);
        if (anchored) KeepLogAnchor(block.HeaderRow, beforeLocal);
    }

    /// <summary>
    /// Reflows the chat log after a process card expanded/collapsed, then nudges the log's
    /// content so <paramref name="target"/> sits at the same viewport-local Y it had before
    /// (<paramref name="beforeLocal"/>), clamped to the scrollable range. Keeps the clicked
    /// header line in place while its body grows or shrinks beneath it.
    /// </summary>
    private void KeepLogAnchor(RectTransform target, Vector2 beforeLocal)
    {
        if (logScroll == null || logScroll.viewport == null || logContent == null || target == null) return;
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(logContent);
        Canvas.ForceUpdateCanvases();
        Vector2 after = logScroll.viewport.InverseTransformPoint(target.position);
        float dy = after.y - beforeLocal.y;   // canvas units, positive = the header drifted upward
        if (Mathf.Abs(dy) > 0.1f)
        {
            Vector2 p = logContent.anchoredPosition;
            p.y -= dy;
            logContent.anchoredPosition = p;
            LayoutRebuilder.ForceRebuildLayoutImmediate(logContent);
        }
        float maxScroll = Mathf.Max(0f, logContent.rect.height - logScroll.viewport.rect.height);
        Vector2 q = logContent.anchoredPosition;
        q.y = Mathf.Clamp(q.y, 0f, maxScroll);
        logContent.anchoredPosition = q;
    }

    private void UpdateTraceHeader(TraceBlock block)
    {
        if (block.HeaderText == null) return;
        // Live state: the card is collapsed while a turn runs, so the header is the only place
        // the user can see that the pet is still thinking / which tool is currently running.
        bool live = block == currentBlock && chat != null && chat.IsStreaming;
        string lead = "";
        if (live)
        {
            string state;
            if (block.ToolCall > block.ToolResult && !string.IsNullOrEmpty(block.LastToolName))
                state = "正在运行工具 " + block.LastToolName;
            else if (block.Reasoning == 0 && block.ToolCall == 0)
                state = "正在处理";
            else
                state = "正在思考";
            lead = "◌ " + state + Dots(spinnerFrame) + " · ";
        }

        var parts = new List<string>();
        if (block.Reasoning > 0) parts.Add("思考 " + block.Reasoning);
        if (block.ToolCall > 0) parts.Add("工具 " + block.ToolCall);
        if (block.ToolResult > 0) parts.Add("结果 " + block.ToolResult);
        // "状态" rows are protocol bookkeeping (已提交 / 开始一步); counting them made the
        // one-line header too long once the live label was added, so they stay in the body only.
        if (block.Error > 0) parts.Add("⚠ 错误 " + block.Error);
        string summary = parts.Count > 0 ? string.Join(" · ", parts) : "过程详情";
        // The "(点击展开)" hint is dropped while live: the animated line is already long enough
        // to fill the header, and a second line would be clipped by the 26px header row.
        string tail = block.Expanded || live ? "" : "  (点击展开)";
        block.HeaderText.text = (block.Expanded ? "▾ " : "▸ ") + lead + summary + tail;
        block.HeaderText.color = block.Error > 0 ? PetUIFactory.Danger : PetUIFactory.TextDim;
    }

    /// <summary>
    /// Drives the loading dots on the live process card. Called from the HUD's Update (this
    /// class is not a MonoBehaviour) and only ticks while a turn is streaming.
    /// </summary>
    private void TickSpinner()
    {
        if (chat == null || !chat.IsStreaming || currentBlock == null) return;
        spinnerTimer += Time.unscaledDeltaTime;
        if (spinnerTimer < 0.32f) return;
        spinnerTimer = 0f;
        spinnerFrame = (spinnerFrame + 1) % 4;
        UpdateTraceHeader(currentBlock);
    }

    private static string Dots(int phase)
    {
        switch (phase)
        {
            case 1: return "·";
            case 2: return "··";
            case 3: return "···";
            default: return "";
        }
    }

    /// <summary>"调用工具 · pash" -> "pash" for the one-line live header.</summary>
    private static string ShortToolName(string title)
    {
        if (string.IsNullOrEmpty(title)) return null;
        int i = title.LastIndexOf('·');
        string name = i >= 0 ? title.Substring(i + 1).Trim() : title.Trim();
        if (name.Length > 12) name = name.Substring(0, 12) + "…";
        return name;
    }

    private static void CountTrace(TraceBlock b, HarnessTraceKind k)
    {
        switch (k)
        {
            case HarnessTraceKind.Reasoning: b.Reasoning++; break;
            case HarnessTraceKind.ToolCall: b.ToolCall++; break;
            case HarnessTraceKind.ToolResult: b.ToolResult++; break;
            case HarnessTraceKind.Status: b.Status++; break;
            case HarnessTraceKind.Error: b.Error++; break;
        }
    }

    private static string TraceIcon(HarnessTraceKind k)
    {
        switch (k)
        {
            case HarnessTraceKind.Reasoning: return "◌";
            case HarnessTraceKind.ToolCall: return "›";
            case HarnessTraceKind.ToolResult: return "✓";
            case HarnessTraceKind.Error: return "⚠";
            default: return "·";
        }
    }

    private static Color TraceColor(HarnessTraceKind k)
    {
        switch (k)
        {
            case HarnessTraceKind.Reasoning: return PetUIFactory.Accent;
            case HarnessTraceKind.ToolCall: return PetUIFactory.TextMain;
            case HarnessTraceKind.ToolResult: return PetUIFactory.Ok;
            case HarnessTraceKind.Error: return PetUIFactory.Danger;
            default: return PetUIFactory.TextDim;
        }
    }

    private void OnDelta(string delta)
    {
        if (streamingText != null)
        {
            streamingRaw += delta;
            string rich;
            List<PetRichText.LinkSpan> links;
            ChatMarkdown.ParseTextOnly(streamingRaw, out rich, out links);
            streamingText.text = rich;
            streamingText.SetLinks(links);
            ScrollToBottom();
        }
    }

    private void ShowError(string message)
    {
        streamingText = null;
        if (logContent == null) return;
        AppendBubble("⚠ " + message, "system");
    }

    private void DeleteWithConfirm()
    {
        if (Time.unscaledTime - lastDeleteClick > 2f)
        {
            lastDeleteClick = Time.unscaledTime;
            if (deleteBtn != null) deleteBtn.SetArmed(true);
            return;
        }
        lastDeleteClick = -10f;
        if (deleteBtn != null) deleteBtn.SetArmed(false);
        chat.DeleteCurrent();
        RefreshAll();
    }

    private void ScrollToBottom()
    {
        // While a page is being built (RefreshAll / LoadOlderPage) each bubble would otherwise
        // trigger its own canvas rebuild and fight the scroll position the page preserves.
        if (logScroll == null || deferScroll) return;
        Canvas.ForceUpdateCanvases();
        logScroll.verticalNormalizedPosition = 0f;
    }

    private static void DestroyGo(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying) Object.Destroy(go);
        else Object.DestroyImmediate(go);
    }
}
