using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 主动搭话设置浮层：设置面板里只剩一行摘要 + 「设置」按钮，所有参数（启用/试运行/掷骰间隔/
/// 峰谷命中线/冷却/安静时段/触发文案/语音回复/演练与真发）都收在这张居中的卡片里，行为与
/// <see cref="PetPromptEditor"/> 一致（scrim + 缩放过渡 + 保存并关闭）。
/// 每项改动直接写进共享的 SpeakUpConfig（引擎每轮现读），不用等「保存设置」。
/// </summary>
public class PetSpeakUpEditor : MonoBehaviour
{
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float RowH = 30f;
    private const float Inset = 14f;
    private const float LabelW = 76f;
    private const float EditorW = 340f;
    private const float EditorH = 584f;
    private const float StatusH = 32f;
    private const float HintH = 52f;

    private RectTransform root;
    private RectTransform scrim;
    private PetPanelTransition transition;

    private PetConfig config;
    private ChatController chat;

    private Text statusLabel;
    private PetToggle enabledToggle;
    private PetToggle trialToggle;
    private PetToggle voiceToggle;
    private InputField intervalField;
    private InputField peakField;
    private InputField valleyField;
    private InputField cooldownField;
    private PetHourStepper quietStartStepper;
    private PetHourStepper quietEndStepper;
    private InputField triggerField;
    private InputField contextChanceField;
    private float statusTimer;

    /// <summary>Toast channel of the settings panel（已保存 / 演练完成…）.</summary>
    public Action<string> OnNotify;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    /// <summary>
    /// The settings panel and the running engine must share **one** SpeakUpConfig instance so
    /// edits apply on the very next roll; PetConfig.Load() hands out fresh instances each time.
    /// </summary>
    public static SpeakUpConfig EnsureShared(PetConfig cfg, ChatController controller)
    {
        if (cfg == null) return new SpeakUpConfig();
        if (cfg.speakUp == null) cfg.speakUp = new SpeakUpConfig();
        if (controller != null && controller.config != null)
        {
            if (controller.config.speakUp == null) controller.config.speakUp = new SpeakUpConfig();
            if (!ReferenceEquals(controller.config.speakUp, cfg.speakUp))
                controller.config.speakUp = cfg.speakUp;
        }
        return cfg.speakUp;
    }

    public void Setup(PetConfig cfg, ChatController controller)
    {
        config = cfg;
        chat = controller;
        EnsureShared(cfg, controller);
        // Toggles/fields are created with placeholder defaults in Build(); fill them from the
        // saved config right away so nothing can read stale (all-false) switch states before
        // the popup is ever opened.
        if (root != null) SyncFromConfig();
    }

    public void Build(RectTransform parent)
    {
        scrim = PetPopupChrome.CreateScrim(parent, "SpeakUpScrim", CommitAndClose);
        root = PetPopupChrome.CreateDialog(parent, "SpeakUpEditor", EditorW, EditorH, out transition);
        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);
        PetPopupChrome.CreateTitle(content, TitleH, "主动搭话", 14, CommitAndClose);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 6f, 0f, FooterH + 6f);

        float y = 0f;
        // 状态行：下次掷骰 + 最近一条记录（最多两行，超出省略）。
        statusLabel = PetUIFactory.Label(body, "—", 10, PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        statusLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        statusLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.AnchorTop((RectTransform)statusLabel.transform, 0f, StatusH);
        y += StatusH + 4f;

        enabledToggle = ToggleRow(body, ref y, "启用", on =>
        {
            SpeakUp().enabled = on;
            RefreshStatus();
        });
        trialToggle = ToggleRow(body, ref y, "试运行", on =>
        {
            SpeakUp().trialRun = on;
            RefreshStatus();
        });

        intervalField = NumberRow(body, ref y, "触发间隔", "30", "分钟", 34f, 1, 720,
            v => SpeakUp().intervalMinutes = v);
        peakField = NumberRow(body, ref y, "峰时触发率", "20", "%", 22f, 0, 100,
            v => SpeakUp().peakHitLine = v);
        valleyField = NumberRow(body, ref y, "谷时触发率", "60", "%", 22f, 0, 100,
            v => SpeakUp().valleyHitLine = v);
        cooldownField = NumberRow(body, ref y, "冷却时间", "20", "分钟", 34f, 0, 1440,
            v => SpeakUp().cooldownMinutes = v);

        // 安静时段：两个整点步进框「从 NN时 到 NN时」，悬停出上下箭头，整点循环。
        BuildQuietRow(body, ref y);

        var triggerRow = RowAt(body, ref y, "触发文案");
        triggerField = PetUIFactory.Input(triggerRow, "主动搭话的触发内容", false);
        PetUIFactory.FlexibleWidth(triggerField.gameObject);
        triggerField.onEndEdit.AddListener(txt =>
        {
            string t = (txt ?? "").Trim();
            if (t.Length > 0) SpeakUp().triggerText = t;
            else triggerField.text = SpeakUp().triggerText ?? "";
        });

        contextChanceField = NumberRow(body, ref y, "结合历史概率", "65", "%", 22f, 0, 100,
            v => SpeakUp().contextChance = v);

        voiceToggle = ToggleRow(body, ref y, "语音回复", on =>
        {
            if (config.interaction == null) config.interaction = new InteractionConfig();
            config.interaction.speakUpVoice = on;
        });

        // 说明小字。
        var hint = PetUIFactory.Label(body,
            "间隔按设定值上下浮动 30%，触发后才发起一轮对话。峰时为工作日 09:00–12:00 与 14:00–18:00。「结合历史概率」指主动搭话时参考最近对话的可能性，0% 为不参考，100% 为总是参考。「试运行」只记录结果，不实际发送。",
            10, PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        hint.horizontalOverflow = HorizontalWrapMode.Wrap;
        hint.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.AnchorTop((RectTransform)hint.transform, y, HintH);
        y += HintH + 4f;

        // 底部动作行：演练 / 真发。
        var actionRow = PetUIFactory.Row(body, RowH, 8f, false);
        PetUIFactory.AnchorTop(actionRow, y, RowH);
        var dryBtn = PetUIFactory.GhostBtn(actionRow, "演练一次", DryRun, 12);
        PetUIFactory.FlexibleWidth(dryBtn.gameObject);
        var forceBtn = PetUIFactory.GhostBtn(actionRow, "真发一次", ForceSpeak, 12);
        PetUIFactory.FlexibleWidth(forceBtn.gameObject);

        PetPopupChrome.CreateFooter(content, FooterH, CommitAndClose);

        root.gameObject.SetActive(false);
    }

    // ---- rows -------------------------------------------------------------

    private RectTransform RowAt(Transform body, ref float y, string label)
    {
        var row = PetUIFactory.Row(body, RowH, 8f, false);
        PetUIFactory.AnchorTop(row, y, RowH);
        y += RowH + 3f;
        if (label != null)
        {
            var lab = PetUIFactory.Label(row, label, 12, PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
            PetUIFactory.FixedWidth(lab.gameObject, LabelW);
        }
        return row;
    }

    private PetToggle ToggleRow(Transform body, ref float y, string label, Action<bool> onChanged)
    {
        var row = RowAt(body, ref y, label);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(row, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var wrap = PetUIFactory.KeepHeight(row, 24f, 42f);
        return PetUIFactory.Toggle(wrap, false, onChanged);
    }

    /// <summary>数值行：输入框在左、单位固定在右侧（不会和输入内容混在一起）。</summary>
    private InputField NumberRow(Transform body, ref float y, string label, string placeholder,
        string unit, float unitWidth, int min, int max, Action<int> apply)
    {
        var row = RowAt(body, ref y, label);
        var field = PetUIFactory.Input(row, placeholder, false);
        PetUIFactory.FlexibleWidth(field.gameObject);
        var unitLabel = PetUIFactory.Label(row, unit, 11, PetUIFactory.TextDim,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(unitLabel.gameObject, unitWidth);
        field.contentType = InputField.ContentType.IntegerNumber;
        field.onEndEdit.AddListener(txt =>
        {
            int v;
            if (!int.TryParse((txt ?? "").Trim(), out v)) v = min;
            v = Mathf.Clamp(v, min, max);
            apply(v);
            if (field.text != v.ToString()) field.text = v.ToString();
            RefreshStatus();
        });
        return field;
    }

    /// <summary>安静时段：两个整点步进框「从 NN时 到 NN时」，悬停出上下箭头。</summary>
    private void BuildQuietRow(Transform body, ref float y)
    {
        var row = RowAt(body, ref y, "安静时段");
        var startGo = new GameObject("QuietStart", typeof(RectTransform));
        startGo.transform.SetParent(row, false);
        quietStartStepper = startGo.AddComponent<PetHourStepper>();
        quietStartStepper.Build(1, h => SetQuietHour(true, h));

        var dash = PetUIFactory.Label(row, "到", 11, PetUIFactory.TextDim, TextAnchor.MiddleCenter, false);
        PetUIFactory.FixedWidth(dash.gameObject, 20f);

        var endGo = new GameObject("QuietEnd", typeof(RectTransform));
        endGo.transform.SetParent(row, false);
        quietEndStepper = endGo.AddComponent<PetHourStepper>();
        quietEndStepper.Build(8, h => SetQuietHour(false, h));

        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(row, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);

        // 关闭安静时段：start == end 即视为关闭，这里给一个显式按钮。
        var closeBtn = PetUIFactory.GhostBtn(row, "关闭", () => SetQuietHour(true, -1), 10);
        PetUIFactory.FixedWidth(closeBtn.gameObject, 40f);
    }

    /// <summary>-1 = 关闭安静时段；否则设置起点/终点，同时保持至少一小时的窗口。</summary>
    private void SetQuietHour(bool isStart, int hour)
    {
        var s = SpeakUp();
        if (hour < 0)
        {
            s.quietStartHour = 0;
            s.quietEndHour = 0;
        }
        else if (isStart)
        {
            s.quietStartHour = hour;
            if (s.quietEndHour == hour) s.quietEndHour = (hour + 1) % 24;
        }
        else
        {
            s.quietEndHour = hour;
            if (s.quietStartHour == hour) s.quietStartHour = (hour + 23) % 24;
        }
        SyncQuietLabels();
        RefreshStatus();
    }

    private void SyncQuietLabels()
    {
        var s = SpeakUp();
        if (quietStartStepper != null) quietStartStepper.Value = s.quietStartHour;
        if (quietEndStepper != null) quietEndStepper.Value = s.quietEndHour;
    }

    // ---- open / close -----------------------------------------------------

    /// <summary>Show the popup, pre-filled from the live config.</summary>
    public void Open()
    {
        if (root == null || config == null) return;
        SpeakUp();
        SyncFromConfig();
        FitToParent();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        RefreshStatus();
    }

    /// <summary>Hide without the close animation (settings card closed / reopened).</summary>
    public void HideNow()
    {
        if (root == null) return;
        DeactivateFields();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    void OnDisable()
    {
        DeactivateFields();
    }

    void Update()
    {
        if (!IsVisible || statusLabel == null) return;
        statusTimer -= Time.unscaledDeltaTime;
        if (statusTimer > 0f) return;
        statusTimer = 0.5f;
        RefreshStatus();
    }

    private void CommitAndClose()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        CommitFields();
        DeactivateFields();
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else
            root.gameObject.SetActive(false);
    }

    private void FitToParent()
    {
        PetPopupChrome.FitToParent(root, EditorW, EditorH, Inset, 250f, 220f);
    }

    // ---- state <-> config -------------------------------------------------

    private SpeakUpConfig SpeakUp()
    {
        return EnsureShared(config, chat);
    }

    private void SyncFromConfig()
    {
        var s = SpeakUp();
        if (enabledToggle != null) enabledToggle.Set(s.enabled, false);
        if (trialToggle != null) trialToggle.Set(s.trialRun, false);
        if (intervalField != null) intervalField.text = s.intervalMinutes.ToString();
        if (peakField != null) peakField.text = s.peakHitLine.ToString();
        if (valleyField != null) valleyField.text = s.valleyHitLine.ToString();
        if (cooldownField != null) cooldownField.text = s.cooldownMinutes.ToString();
        SyncQuietLabels();
        if (triggerField != null) triggerField.text = s.triggerText ?? "";
        if (contextChanceField != null) contextChanceField.text = s.contextChance.ToString();
        bool voice = config.interaction != null && config.interaction.speakUpVoice;
        if (voiceToggle != null) voiceToggle.Set(voice, false);
    }

    /// <summary>
    /// Parse every typed field into the shared SpeakUpConfig. Rows already write on edit, but a
    /// value typed and immediately saved (focus never left the box) would otherwise be lost.
    /// </summary>
    public void CommitFields()
    {
        if (config == null) return;
        // Every row already writes live into the shared SpeakUpConfig on user interaction.
        // When the popup is hidden its controls carry placeholder/stale values (switches are
        // built off), so committing them from 设置 → 保存设置 would overwrite the user's saved
        // 启用/试运行 preferences with false. Only flush fields while the popup is actually open.
        if (!IsVisible) return;
        var s = SpeakUp();
        if (intervalField != null) s.intervalMinutes = ParseClamped(intervalField, s.intervalMinutes, 1, 720);
        if (peakField != null) s.peakHitLine = ParseClamped(peakField, s.peakHitLine, 0, 100);
        if (valleyField != null) s.valleyHitLine = ParseClamped(valleyField, s.valleyHitLine, 0, 100);
        if (cooldownField != null) s.cooldownMinutes = ParseClamped(cooldownField, s.cooldownMinutes, 0, 1440);
        if (contextChanceField != null) s.contextChance = ParseClamped(contextChanceField, s.contextChance, 0, 100);
        if (triggerField != null)
        {
            string t = (triggerField.text ?? "").Trim();
            if (t.Length > 0) s.triggerText = t;
        }
        if (enabledToggle != null) s.enabled = enabledToggle.isOn;
        if (trialToggle != null) s.trialRun = trialToggle.isOn;
        if (voiceToggle != null)
        {
            if (config.interaction == null) config.interaction = new InteractionConfig();
            config.interaction.speakUpVoice = voiceToggle.isOn;
        }
    }

    private static int ParseClamped(InputField field, int fallback, int min, int max)
    {
        int v;
        if (field == null || !int.TryParse((field.text ?? "").Trim(), out v))
            return Mathf.Clamp(fallback, min, max);
        return Mathf.Clamp(v, min, max);
    }

    private void DeactivateFields()
    {
        if (intervalField != null) intervalField.DeactivateInputField();
        if (peakField != null) peakField.DeactivateInputField();
        if (valleyField != null) valleyField.DeactivateInputField();
        if (cooldownField != null) cooldownField.DeactivateInputField();
        if (contextChanceField != null) contextChanceField.DeactivateInputField();
        if (triggerField != null) triggerField.DeactivateInputField();
    }

    // ---- status / actions ------------------------------------------------

    private void RefreshStatus()
    {
        if (statusLabel == null) return;
        var agent = PetSpeakUpAgent.Instance;
        statusLabel.text = agent == null ? "尚未就绪（重启桌宠后可用）" : agent.StatusText();
    }

    /// <summary>演练：走一遍「本来要说什么」，绝不真发，也不花 token。</summary>
    private void DryRun()
    {
        var agent = PetSpeakUpAgent.Instance;
        if (agent == null) { Notify("主动搭话尚未就绪，请重启桌宠"); return; }
        agent.DryRun();
        RefreshStatus();
        Notify("演练完成（未实际发送）");
    }

    /// <summary>立刻真发一次：跳过等待与试运行，当场验证整条链路。</summary>
    private void ForceSpeak()
    {
        var agent = PetSpeakUpAgent.Instance;
        if (agent == null) { Notify("主动搭话尚未就绪，请重启桌宠"); return; }
        if (!agent.Ready)
        {
            Notify("暂时无法发送：需先将AI模式配置设为 DSH 智能体，并先完成一次对话");
            return;
        }
        agent.ForceSpeak();
        RefreshStatus();
        Notify("已发送，等待回复…");
    }

    private void Notify(string message)
    {
        if (OnNotify != null) OnNotify(message);
        else Debug.Log("[SpeakUp] " + message);
    }
}
