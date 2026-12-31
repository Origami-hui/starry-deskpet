using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using SFB;

/// <summary>
/// Settings card, rebuilt in code on top of <see cref="PetUIFactory"/>, in three groups:
///   Agent设置     — AI 框架 / AI 模式 / 性格设定摘要（正文在 <see cref="PetPromptEditor"/> 弹窗里）
///   AI能力设置    — 对话设置（模型 / Key / 接口地址）
///                   语音输入（开关 / 热键 / 麦克风 / 识别引擎 / 识别 Key / 上次识别）
///                   语音输出（引擎 / 云端凭据）
///                   远程聊天（微信：开关 / 扫码绑定；依赖 DSH 智能体大脑，关闭时置灰）
///   其他          — 桌宠模型 / 音效 / 全屏隐藏 / 开机自启动
/// Light surface, label-left / control-right rows, draggable title bar.
/// </summary>
public class PetSettingsPanel : MonoBehaviour
{
    private const float TitleH = 38f;
    private const float FooterH = 36f;
    private const float FooterGap = 8f;
    // The card's bottom edge sits this much further down than the rect the footer anchors to,
    // so the strip has to be lifted to stay inside the card instead of being sliced by it.
    private const float FooterLift = 34f;
    private const float LabelW = 82f;
    private const float SettingRowH = 34f;
    private const float BodyTop = TitleH + 9f;                      // 47
    // The footer floats above the card's bottom edge by FooterLift, so the scrolling body has to
    // reserve that lift as well. Reserving only (FooterH + FooterGap) left the last rows sitting
    // underneath the 退出 / 保存设置 buttons.
    private const float BodyBottom = FooterH + FooterGap + FooterLift;   // 78

    private RectTransform root;
    private PetPanelDrag drag;

    private Text hotkeyLabel;
    private PetToggle voiceToggle;
    private PetToggle sfxToggle;
    private PetToggle handTrackingToggle;
    private PetToggle fullscreenHideToggle;
    private PetToggle autoStartToggle;
    private PetToggle deepThinkingToggle;
    private PetToggle emotionMotionToggle;
    private PetToggle wechatToggle;
    private Button wechatBindBtn;
    private Text wechatStateLabel;
    private PetWeChatBindPanel wechatPanel;
    private PetWeChatHost boundWeChatHost;
    private Text brainLabel;            // 大脑: DSH 智能体 / 无
    private Button brainConfigBtn;      // 按大脑状态打开 DSH 配置 / 对话 API 配置
    private Text brainConfigLabel;      // 「配置」按钮文字
    private Text dshRuntimeLabel;       // DSH 运行时: 未安装 / 下载中 xx% / 已就绪
    private Button dshRuntimeBtn;       // 下载并初始化 / 重试
    private Text dshRuntimeBtnLabel;
    private float runtimeTimer;
    private string lastRuntimeText;
    private Text modeLabel;             // AI 模式: 闲聊 / 智能体
    private Button modeCycleBtn;        // 智能体模式开关（DSH 专属）
    private Button speakUpEditBtn;      // 主动搭话设置按钮（DSH 专属）
    private PetToggle ttsToggle;        // 语音输出总开关（默认开）
    private readonly List<GameObject> ttsDetailRows = new List<GameObject>();
    private Text ttsProviderLabel;      // volcengine / deepseek / local-voxd
    private Text asrLabel;              // speech recognition: 云端 2.0 / whisper
    private InputField asrApiField;     // 流式语音识别 2.0 API Key
    private Text promptSummary;         // "内置默认" / "已自定义 · 168 字"
    private PetPromptEditor promptEditor;
    private Text memorySummary;         // "已记住 N 条 · 跨对话保留"
    private PetMemoryPanel memoryPanel; // 长期记忆管理弹窗（逐条展示 / 删除 / 新增）
    private Text contextLabel;          // 上下文上限: 128K / 300K / 1M
    private RectTransform contextTriggerRt;
    private GameObject contextPopup;
    private RectTransform contextPopupRt;
    private readonly List<Button> contextOptions = new List<Button>();
    private readonly List<Text> contextOptionLabels = new List<Text>();
    private PetDshConfigEditor dshEditor;
    private PetApiConfigEditor apiEditor;           // 对话 API 配置（大脑 = 无 时）
    private PetMotionLibraryEditor motionEditor;   // 开发者选项 → 动作库
    private Text asrDiagLabel;          // "火山 0.42s · 12 字" — which engine answered last
    private Text micLabel;              // capture device
    private float diagTimer;
    private float speakTimer;
    private float nextMemoryCheckAt;
    private static KeyCode[] allKeyCodes;
    // Three rows, relabelled depending on the selected engine (surfcore-style cloud credentials).
    private InputField ttsFieldA, ttsFieldB, ttsFieldC;
    private Text ttsLabelA, ttsLabelB, ttsLabelC;
    private Text modelLabel;
    private Text outputDirLabel;        // 产出文件路径（图片/SVG/导出）
    private Text chatArchiveLabel;      // 对话存档路径（chats.json 所在目录）
    private float pathLabelWidth;       // last laid-out label width (drives one-line ellipsis)
    private Button outputChangeBtn;     // 更改产出目录（迁移中禁用）
    private Button chatArchiveChangeBtn;// 更改对话存档目录（迁移中禁用）
    private Task<PetOutputPaths.DirMigrationResult> outputMoveTask;
    private string outputMoveTarget;
    private Task<PetChatArchive.MoveResult> chatMoveTask;
    private string chatMoveTarget;
    private string chatMovePrevDir;     // 迁移失败时回滚的 chatDir 配置值
    // 开发者选项：运行时加载 .bundle 里的 AnimationClip 试播，方便动作导入调试。
    private Text devClipLabel;             // 已选动作文件路径 / 名称
    private Text devClipStatus;            // 载入 / 播放 / 错误信息
    private Button devClipToggleBtn;       // 选择文件后变为 "播放/停止"
    private Text devClipToggleLabel;
    // P0 拖拽布娃娃调试区（开发者选项）：开关 + 参数滑条 + 上次拖拽状态摘要。
    private PetToggle ragdollToggle;
    private PetToggle ragdollOverlayToggle;
    private readonly List<Slider> ragdollSliders = new List<Slider>();
    private readonly List<Text> ragdollSliderValues = new List<Text>();
    private readonly List<Func<float>> ragdollSliderGetters = new List<Func<float>>();
    private readonly List<string> ragdollSliderFormats = new List<string>();
    private Text ragdollStatusLabel;
    private float ragdollUiTimer;
    // 主动搭话：设置收在独立浮层（PetSpeakUpEditor）里，卡片上只留一行摘要 + 「设置」按钮。
    private Text speakUpSummary;
    private PetSpeakUpEditor speakUpEditor;
    private ScrollRect bodyScroll;
    private RectTransform bodyContent;
    private RectTransform footerRow;   // "退出 / 保存设置" strip

    // Hint rows measured at layout time so their height matches the wrapped text.
    private struct HintRef { public RectTransform Row; public Text Label; }
    private readonly System.Collections.Generic.List<HintRef> hints =
        new System.Collections.Generic.List<HintRef>();

    private PetConfig config;
    private ChatController chat;
    private bool waitingHotkey;

    private static PetSettingsPanel instance;

    /// <summary>Used by the tray menu to open the card from outside the HUD.</summary>
    public static PetSettingsPanel Instance { get { return instance; } }

    /// <summary>
    /// True while the 改键 row is waiting for a keystroke. The voice hotkey stands down during
    /// that, otherwise rebinding it would immediately start a recording with the same press.
    /// </summary>
    public static bool CapturingHotkey
    {
        get { return instance != null && instance.waitingHotkey && instance.IsVisible; }
    }

    void OnDestroy()
    {
        FlushLiveSave();
        if (DevClipPlayer.Instance != null)
            DevClipPlayer.Instance.StateChanged -= RefreshDevClipButtons;
        if (boundWeChatHost != null) boundWeChatHost.Changed -= RefreshWeChatState;
        PetMemoryStore.Changed -= RefreshMemorySummary;
        if (instance == this) instance = null;
    }

    public Action<PetConfig> OnApplied;
    public Action<string> OnNotify;
    /// <summary>Supplied by the HUD: one-line report of the last recognition attempt.</summary>
    public Func<string> AsrStatusProvider;
    /// <summary>Supplied by the HUD: re-send the last clip to the cloud, then report the text.</summary>
    public Action<Action<string>> AsrRetryProvider;
    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(Transform canvas, PetConfig cfg, ChatController controller)
    {
        instance = this;
        config = cfg;
        chat = controller;
        // Share one SpeakUpConfig between the panel, the editor popup and the running engine:
        // every edit reaches the engine immediately, without waiting for 保存设置.
        PetSpeakUpEditor.EnsureShared(cfg, controller);
        var canvasRt = canvas as RectTransform;

        root = PetPanelChrome.CreateRoot(canvas, "SettingsPanel");
        // The clip contributor added here keeps the settings card (which sizes itself to its
        // content) inside the window clip.
        drag = PetPanelChrome.AddDrag(root, canvasRt);
        Text title;
        var content = PetPanelChrome.AddTitle(root, "设置", () => Show(false), TitleH, out title);

        // ---- scrollable body ---------------------------------------------
        bodyContent = PetUIFactory.Scroll(content, out bodyScroll);
        PetUIFactory.FillBetween((RectTransform)bodyScroll.transform, BodyTop, BodyBottom);

        // ================= 分类 1：Agent设置 =================
        SectionTitle(bodyContent, "Agent设置");
        var cardAi = GroupCard(bodyContent);

        // AI模式配置：DSH 智能体（工具 + 记忆）或"无"（只用下面的大模型 API 做普通对话）。
        // DSH 凭据在其独立弹窗里配，与对话 API 完全解耦。
        var brainRow = Line(cardAi, "AI模式配置");
        brainLabel = PetUIFactory.Label(brainRow, BrainLabel(cfg), 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(brainLabel.gameObject);
        brainConfigBtn = PetUIFactory.GhostBtn(brainRow, "配置", OpenBrainConfig, 12);
        brainConfigLabel = brainConfigBtn.GetComponentInChildren<Text>();
        PetUIFactory.FixedWidth(brainConfigBtn.gameObject, 48f);
        HintOn(brainConfigBtn, "设置当前AI模式配置的凭据和模型：DSH 智能体与对话 API 各自选择服务商和凭据。");
        var brainCycle = PetUIFactory.GhostBtn(brainRow, "切换", CycleBrain, 12);
        PetUIFactory.FixedWidth(brainCycle.gameObject, 48f);
        HintOn(brainCycle, "DSH 为可选的AI模式配置，需单独配置；选择「无」时只使用大模型 API 对话。");

        // DSH 运行时：不随安装包分发，首次启用 DSH 时按需从官方源下载并解压到本地目录。
        var runtimeRow = Line(cardAi, "DSH 运行时");
        dshRuntimeLabel = PetUIFactory.Label(runtimeRow, "", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(dshRuntimeLabel.gameObject);
        dshRuntimeBtn = PetUIFactory.GhostBtn(runtimeRow, "初始化", OnDshRuntimeButton, 11);
        dshRuntimeBtnLabel = dshRuntimeBtn.GetComponentInChildren<Text>();
        PetUIFactory.FixedWidth(dshRuntimeBtn.gameObject, 58f);
        HintOn(dshRuntimeBtn, "首次启用 DSH 时自动下载官方运行时（约 85 MB）并解压到本地目录，之后直接启动。");

        // 模式：闲聊＝一问一答；智能体＝多步工具循环（需要 DSH 框架）。
        var modeRow = Line(cardAi, "AI 模式");
        modeLabel = PetUIFactory.Label(modeRow, ModeLabel(cfg), 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(modeLabel.gameObject);
        modeCycleBtn = PetUIFactory.GhostBtn(modeRow, "切换", CycleMode, 12);
        PetUIFactory.FixedWidth(modeCycleBtn.gameObject, 52f);
        HintOn(modeCycleBtn, "闲聊为单轮问答；智能体可使用工具完成多步任务，需启用 DSH 智能体（AI模式配置）。");

        // 性格设定 = systemPrompt. The prose itself lives in the popup editor: a 100+ character
        // box inline dominated every other setting and pushed the list off the card, while the
        // row only has to say whether the persona is the shipped one or the user's own.
        var promptRow = Line(cardAi, "性格设定");
        promptSummary = PetUIFactory.Label(promptRow, PromptSummary(cfg), 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        promptSummary.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(promptSummary.gameObject);
        var promptEdit = PetUIFactory.GhostBtn(promptRow, "编辑", OpenPromptEditor, 12);
        PetUIFactory.FixedWidth(promptEdit.gameObject, 52f);

        // 长期记忆：统一持久化在 memory/memories.jsonl，跨会话注入人设；模型也能用 remember_memory 追加。
        var memRow = Line(cardAi, "长期记忆");
        memorySummary = PetUIFactory.Label(memRow, MemorySummary(), 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        memorySummary.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(memorySummary.gameObject);
        var memEdit = PetUIFactory.GhostBtn(memRow, "管理", OpenMemoryEditor, 12);
        PetUIFactory.FixedWidth(memEdit.gameObject, 52f);
        HintOn(memEdit, "长期记忆跨对话保留，用于记录个人信息、偏好和约定；可在这里查看、添加或删除，也可由对话自动写入。");

        // 上下文压缩阈值：超过后把较早对话压成摘要，只把摘要+最近消息发给模型。
        // 下拉框建在卡片最后（见 BuildContextDropdown），避免被滚动内容裁剪。
        var contextRow = Line(cardAi, "上下文上限");
        var contextSpacer = new GameObject("Spacer", typeof(RectTransform));
        contextSpacer.transform.SetParent(contextRow, false);
        PetUIFactory.FlexibleWidth(contextSpacer.gameObject);
        var contextBtn = PetUIFactory.GhostBtn(contextRow, "", OpenContextPopup, 11);
        contextTriggerRt = contextBtn.GetComponent<RectTransform>();
        PetUIFactory.FixedWidth(contextBtn.gameObject, 88f);
        // Dropdown look: value on the left, a chevron on the right.
        contextLabel = PetUIFactory.Label(contextBtn.transform, ContextLimitLabel(cfg), 11,
            PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.Stretch((RectTransform)contextLabel.transform, 10f, 2f, 20f, 2f);
        var chevron = PetUIFactory.Label(contextBtn.transform, "▾", 11,
            PetUIFactory.TextDim, TextAnchor.MiddleCenter, false);
        var chevronRt = (RectTransform)chevron.transform;
        chevronRt.anchorMin = new Vector2(1f, 0f);
        chevronRt.anchorMax = new Vector2(1f, 1f);
        chevronRt.pivot = new Vector2(1f, 0.5f);
        chevronRt.sizeDelta = new Vector2(16f, 0f);
        chevronRt.anchoredPosition = new Vector2(-3f, 0f);
        HintOn(contextBtn, "对话达到上限时自动压缩较早内容为摘要，不改变聊天记录；可选 128K / 300K / 1M。");

        // ================= 分类 2：AI能力设置 =================
        SectionTitle(bodyContent, "AI能力设置");

        // ---- 对话行为 ----------------------------------------------------
        // 服务商 / 模型 / Key / 接口地址只对「大脑 = 无（对话 API）」生效，已收进
        // 「Agent设置 → 大脑 → 配置」弹窗（PetApiConfigEditor），避免和 DSH 混淆。
        // 这里只留两种大脑都用的全局行为开关。
        SubTitle(bodyContent, "对话行为");
        var cardChat = GroupCard(bodyContent);

        // 深度思考开关：开启时模型先想再答，更准但更慢、更费 token。
        // DSH 大脑映射为 reasoningEffort；本地直连对 DeepSeek 发 thinking.type，对其他厂商发 reasoning_effort。
        var thinkRow = Line(cardChat, "深度思考");
        var thinkSpacer = new GameObject("Spacer", typeof(RectTransform));
        thinkSpacer.transform.SetParent(thinkRow, false);
        PetUIFactory.FlexibleWidth(thinkSpacer, 1f);
        var thinkWrap = PetUIFactory.KeepHeight(thinkRow, 24f, 42f);
        deepThinkingToggle = PetUIFactory.Toggle(thinkWrap, cfg.deepThinking, on =>
        {
            config.deepThinking = on;
            CommitLive(true);
        });
        HintOn(thinkWrap, "开启后回复前先进行推理，响应更慢但更准确；改动立即生效。");

        // 情绪动作：回复带情绪时按情绪播放对应身体动作（Humanoid bundle）。
        bool motionOn = cfg.interaction == null || cfg.interaction.emotionMotion;
        var motionRow = Line(cardChat, "情绪动作");
        var motionSpacer = new GameObject("Spacer", typeof(RectTransform));
        motionSpacer.transform.SetParent(motionRow, false);
        PetUIFactory.FlexibleWidth(motionSpacer, 1f);
        var motionWrap = PetUIFactory.KeepHeight(motionRow, 24f, 42f);
        emotionMotionToggle = PetUIFactory.Toggle(motionWrap, motionOn, on =>
        {
            if (config.interaction == null) config.interaction = new InteractionConfig();
            config.interaction.emotionMotion = on;
            CommitLive(true);
        });
        HintOn(motionWrap, "开启后根据回复情绪播放对应动作；关闭后仅显示面部表情。");

        // ---- 主动搭话 ----------------------------------------------------
        // 设置收进独立浮层（PetSpeakUpEditor）：这里只留一行摘要 + 「设置」按钮，
        // 不再把十几行参数堆在设置卡片里。
        SubTitle(bodyContent, "主动搭话");
        var cardSpeakUp = GroupCard(bodyContent);
        var spRow = Line(cardSpeakUp, "主动搭话");
        speakUpSummary = PetUIFactory.Label(spRow, SpeakUpSummary(), 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        speakUpSummary.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(speakUpSummary.gameObject);
        speakUpEditBtn = PetUIFactory.GhostBtn(spRow, "设置", OpenSpeakUpEditor, 12);
        PetUIFactory.FixedWidth(speakUpEditBtn.gameObject, 52f);

        // ---- 语音输入 ----------------------------------------------------
        SubTitle(bodyContent, "语音输入");
        var cardAsr = GroupCard(bodyContent);

        var toggleRow = Line(cardAsr, "启用语音输入");
        var toggleSpacer = new GameObject("Spacer", typeof(RectTransform));
        toggleSpacer.transform.SetParent(toggleRow, false);
        PetUIFactory.FlexibleWidth(toggleSpacer, 1f);
        var toggleWrap = PetUIFactory.KeepHeight(toggleRow, 24f, 42f);
        voiceToggle = PetUIFactory.Toggle(toggleWrap, cfg.enableVoice, on =>
        {
            config.enableVoice = on;
            CommitLive(true);
        });

        var voiceRow = Line(cardAsr, "语音热键");
        hotkeyLabel = PetUIFactory.Label(voiceRow, KeyLabel(cfg.voiceHotkey), 12, PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(hotkeyLabel.gameObject);
        var hotkeyBtn = PetUIFactory.GhostBtn(voiceRow, "改键", () =>
        {
            waitingHotkey = true;
            hotkeyLabel.text = "请按键…";
            hotkeyLabel.color = PetUIFactory.Accent;
        }, 12);
        PetUIFactory.FixedWidth(hotkeyBtn.gameObject, 56f);

        // Capture device. The system default is often a laptop array mic or a virtual cable,
        // which is a silent cause of "recognition is inaccurate" — let the user pick.
        var micRow = Line(cardAsr, "麦克风");
        micLabel = PetUIFactory.Label(micRow, MicLabel(cfg), 11, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(micLabel.gameObject);
        var micCycle = PetUIFactory.GhostBtn(micRow, "切换", CycleMic, 12);
        PetUIFactory.FixedWidth(micCycle.gameObject, 52f);

        // 识别引擎：火山云端 (2.0) 或随包离线 whisper；云端失败时自动回退本地。
        var asrRow = Line(cardAsr, "语音识别");
        asrLabel = PetUIFactory.Label(asrRow, AsrLabel(cfg), 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(asrLabel.gameObject);
        var asrCycle = PetUIFactory.GhostBtn(asrRow, "切换", CycleAsr, 12);
        PetUIFactory.FixedWidth(asrCycle.gameObject, 52f);

        // 火山「流式语音识别 2.0」只认 API Key（控制台 → 语音技术 → API Key 管理）。
        asrApiField = InputLine(cardAsr, "识别 API Key", "流式语音识别 2.0 的 API Key", true);
        PetSecretInput.Attach(asrApiField);
        asrApiField.onEndEdit.AddListener(s =>
        {
            if (config.asr == null) config.asr = new AsrConfig();
            config.asr.apiKey = (s ?? "").Trim();
            CommitLive(true);
        });

        // Which engine actually answered the last clip. This is the answer to "did it really
        // go to the cloud?" — the transcript alone cannot tell cloud from whisper.
        var diagRow = Line(cardAsr, "上次识别");
        asrDiagLabel = PetUIFactory.Label(diagRow, "还没有识别记录", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        asrDiagLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        asrDiagLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(asrDiagLabel.gameObject);
        var retryBtn = PetUIFactory.GhostBtn(diagRow, "重测", RetryCloud, 11);
        PetUIFactory.FixedWidth(retryBtn.gameObject, 40f);
        var logBtn = PetUIFactory.GhostBtn(diagRow, "日志", OpenVoiceLogs, 11);
        PetUIFactory.FixedWidth(logBtn.gameObject, 40f);
        HintOn(asrApiField, "云端识别失败时自动切换到本地 whisper。");

        // ---- 语音输出 ----------------------------------------------------
        SubTitle(bodyContent, "语音输出");
        var cardTts = GroupCard(bodyContent);

        // 总开关：关闭后隐藏下面所有语音输出配置，也不再朗读回复。
        var ttsToggleRow = Line(cardTts, "启用语音输出");
        var ttsToggleSpacer = new GameObject("Spacer", typeof(RectTransform));
        ttsToggleSpacer.transform.SetParent(ttsToggleRow, false);
        PetUIFactory.FlexibleWidth(ttsToggleSpacer, 1f);
        var ttsToggleWrap = PetUIFactory.KeepHeight(ttsToggleRow, 24f, 42f);
        ttsToggle = PetUIFactory.Toggle(ttsToggleWrap, cfg.tts == null || cfg.tts.enabled, OnTtsToggle);
        HintOn(ttsToggleWrap, "关闭后不再朗读回复，相关的语音输出配置也会暂时收起；默认开启。");

        // 语音输出引擎：火山云端 (surfcore voice-cloud 同款) / DeepSeek / 本地 TTS。
        var ttsRow = Line(cardTts, "输出方式");
        ttsDetailRows.Add(ttsRow.gameObject);
        ttsProviderLabel = PetUIFactory.Label(ttsRow, TtsLabel(cfg), 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(ttsProviderLabel.gameObject);
        var ttsTest = PetUIFactory.GhostBtn(ttsRow, "试听", TestTts, 12);
        PetUIFactory.FixedWidth(ttsTest.gameObject, 52f);
        var ttsCycle = PetUIFactory.GhostBtn(ttsRow, "切换", CycleTtsProvider, 12);
        PetUIFactory.FixedWidth(ttsCycle.gameObject, 52f);
        HintOn(ttsCycle, "云端语音需填写数字 AppID、Access Key 和音色 ID（S_ 开头）。");

        // Three rows are reused for whichever engine is selected:
        //   火山云端: AppID / Access Key / 音色 ID (exactly surfcore voice-cloud's three fields)
        //   DeepSeek: 语音 Key / 音色 ID / 接口地址
        //   本地 TTS: 服务地址
        ttsFieldA = TtsInputLine(cardTts, "AppID", "", out ttsLabelA);
        ttsFieldB = TtsInputLine(cardTts, "Access Key", "", out ttsLabelB);
        ttsFieldC = TtsInputLine(cardTts, "音色 ID", "", out ttsLabelC);
        ttsDetailRows.Add(ttsFieldA.transform.parent.gameObject);
        ttsDetailRows.Add(ttsFieldB.transform.parent.gameObject);
        ttsDetailRows.Add(ttsFieldC.transform.parent.gameObject);
        // AppID / Access Key / 语音 Key are credentials: mask them with an eye toggle.
        // The third row is reused for 音色 ID / 服务地址, which is not a secret.
        PetSecretInput.Attach(ttsFieldA);
        PetSecretInput.Attach(ttsFieldB);
        PetSecretInput.Attach(ttsFieldC);
        // Commit credentials/voice as soon as the user finishes editing a field, no 保存设置 needed.
        foreach (var field in new[] { ttsFieldA, ttsFieldB, ttsFieldC })
        {
            field.onEndEdit.AddListener(_ =>
            {
                if (config.tts == null) config.tts = new TTSConfig();
                SaveTtsFields(string.IsNullOrEmpty(config.tts.provider) || config.tts.provider == "off"
                    ? "volcengine" : config.tts.provider);
                CommitLive(true);
            });
        }

        // 情感语气与语速保持代码里的默认设定，不再在面板里提供切换行。
        RefreshTtsFields();

        // ---- 远程聊天（微信） ----------------------------------------------
        // 微信远程聊天跑在内置 DSH Web Host + dsh-im 插件上，属于 DSH 大脑能力，因此放在
        // AI能力设置里；只有「大脑」选了 DSH 智能体时才可操作，否则整块置灰（RefreshWeChatState）。
        SubTitle(bodyContent, "远程聊天（微信）");
        var cardWeChat = GroupCard(bodyContent);

        var wechatRow = Line(cardWeChat, "远程聊天（微信）");
        var wechatSpacer = new GameObject("Spacer", typeof(RectTransform));
        wechatSpacer.transform.SetParent(wechatRow, false);
        PetUIFactory.FlexibleWidth(wechatSpacer, 1f);
        var wechatWrap = PetUIFactory.KeepHeight(wechatRow, 24f, 42f);
        wechatToggle = PetUIFactory.Toggle(wechatWrap, cfg.wechat != null && cfg.wechat.enabled, OnWeChatToggle);
        HintOn(wechatWrap, "需先将AI模式配置设为 DSH 智能体；开启后扫码绑定，微信聊天记录会同步到本地历史。");

        var wechatBindRow = Line(cardWeChat, "微信绑定");
        wechatStateLabel = PetUIFactory.Label(wechatBindRow, "未启用", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(wechatStateLabel.gameObject);
        wechatBindBtn = PetUIFactory.GhostBtn(wechatBindRow, "扫码绑定", OpenWeChatBind, 11);
        PetUIFactory.FixedWidth(wechatBindBtn.gameObject, 60f);

        // ================= 分类 3：其他 =================
        SectionTitle(bodyContent, "其他");
        var cardPet = GroupCard(bodyContent);

        var modelRow = Line(cardPet, "桌宠模型");
        modelLabel = PetUIFactory.Label(modelRow, CurrentModelName(), 12, PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(modelLabel.gameObject);
        RefreshModelLabel();
        var importBtn = PetUIFactory.GhostBtn(modelRow, "导入…", ImportModel, 12);
        PetUIFactory.FixedWidth(importBtn.gameObject, 56f);

        var modelRow2 = Line(cardPet, null);
        var restoreBtn = PetUIFactory.GhostBtn(modelRow2, "恢复内置模型", RestoreDefaultModel, 12);
        PetUIFactory.FlexibleWidth(restoreBtn.gameObject);
        var folderBtn = PetUIFactory.GhostBtn(modelRow2, "打开文件夹", OpenModelFolder, 12);
        PetUIFactory.FlexibleWidth(folderBtn.gameObject);

        // Generated files (images / SVG / exports) live in their own folder; memory/ is reserved
        // for long-term memory. Clicking 更改 opens a native folder picker.
        var outputRow = Line(cardPet, "产出文件路径");
        outputDirLabel = PetUIFactory.Label(outputRow, OutputDirLabel(cfg), 11,
            PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(outputDirLabel.gameObject);
        BindPathLabel(outputDirLabel, OutputDirLabel(cfg));
        outputChangeBtn = PetUIFactory.GhostBtn(outputRow, "更改", ChooseOutputDir, 11);
        PetUIFactory.FixedWidth(outputChangeBtn.gameObject, 46f);
        HintOn(outputChangeBtn, "更改后会把原目录中已有的产出文件迁移到新目录，在后台进行。");
        var outputOpenBtn = PetUIFactory.GhostBtn(outputRow, "打开", OpenOutputDir, 11);
        PetUIFactory.FixedWidth(outputOpenBtn.gameObject, 46f);

        // Conversation archive (chats.json) folder, right below the output folder row.
        var chatArchiveRow = Line(cardPet, "对话存档路径");
        chatArchiveLabel = PetUIFactory.Label(chatArchiveRow, ChatArchiveDirLabel(cfg), 11,
            PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(chatArchiveLabel.gameObject);
        BindPathLabel(chatArchiveLabel, ChatArchiveDirLabel(cfg));
        chatArchiveChangeBtn = PetUIFactory.GhostBtn(chatArchiveRow, "更改", ChooseChatArchiveDir, 11);
        PetUIFactory.FixedWidth(chatArchiveChangeBtn.gameObject, 46f);
        HintOn(chatArchiveChangeBtn, "更改后会把原目录中已有的对话存档迁移到新目录，在后台进行。");
        var chatArchiveOpenBtn = PetUIFactory.GhostBtn(chatArchiveRow, "打开", OpenChatArchiveDir, 11);
        PetUIFactory.FixedWidth(chatArchiveOpenBtn.gameObject, 46f);

        var sfxRow = Line(cardPet, "音效");
        var sfxSpacer = new GameObject("Spacer", typeof(RectTransform));
        sfxSpacer.transform.SetParent(sfxRow, false);
        PetUIFactory.FlexibleWidth(sfxSpacer, 1f);
        var sfxWrap = PetUIFactory.KeepHeight(sfxRow, 24f, 42f);
        sfxToggle = PetUIFactory.Toggle(sfxWrap, cfg.sfxEnabled, on =>
        {
            config.sfxEnabled = on;
            PetAudio.Enabled = on;      // immediate, no need to press 保存
            CommitLive(true);
        });

        // Cursor-proximity hand reach (PetReachIK). Head/eye tracking stays on either way.
        var handRow = Line(cardPet, "手部追踪");
        var handSpacer = new GameObject("Spacer", typeof(RectTransform));
        handSpacer.transform.SetParent(handRow, false);
        PetUIFactory.FlexibleWidth(handSpacer, 1f);
        var handWrap = PetUIFactory.KeepHeight(handRow, 24f, 42f);
        handTrackingToggle = PetUIFactory.Toggle(handWrap,
            cfg.interaction == null || cfg.interaction.handTracking, on =>
            {
                if (config.interaction == null) config.interaction = new InteractionConfig();
                config.interaction.handTracking = on;
                CommitLive(true);
            });
        HintOn(handWrap, "开启后鼠标靠近胸口时桌宠会伸手跟随；关闭后不伸手（头部与眼神跟随不受影响）。改动立即生效。");

        // Fullscreen apps (games, fullscreen video): the desktop-sized topmost transparent
        // window costs ~45% of a laptop GPU and blocks the game's fast presentation path, so
        // by default the pet steps aside while a fullscreen app has the foreground.
        var fullRow = Line(cardPet, "全屏游戏时隐藏");
        var fullSpacer = new GameObject("Spacer", typeof(RectTransform));
        fullSpacer.transform.SetParent(fullRow, false);
        PetUIFactory.FlexibleWidth(fullSpacer, 1f);
        var fullWrap = PetUIFactory.KeepHeight(fullRow, 24f, 42f);
        fullscreenHideToggle = PetUIFactory.Toggle(fullWrap, cfg.HideOnFullscreenApp, on =>
        {
            config.HideOnFullscreenApp = on;
            if (PetPerformance.Instance != null) PetPerformance.Instance.SetHideOnFullscreen(on);
            CommitLive(true);
        });

        // Windows sign-in auto-start (HKCU Run). Off by default; writes the registry immediately
        // and saves the preference so the two never disagree.
        var autoStartRow = Line(cardPet, "开机自启动");
        var autoStartSpacer = new GameObject("Spacer", typeof(RectTransform));
        autoStartSpacer.transform.SetParent(autoStartRow, false);
        PetUIFactory.FlexibleWidth(autoStartSpacer, 1f);
        var autoStartWrap = PetUIFactory.KeepHeight(autoStartRow, 24f, 42f);
        autoStartToggle = PetUIFactory.Toggle(autoStartWrap, cfg.autoStart, OnAutoStartToggle);

        // ================= 分类 4：开发者选项 =================
        SectionTitle(bodyContent, "开发者选项");
        SubTitle(bodyContent, "动作调试");
        var cardDev = GroupCard(bodyContent);

        // 当前动作文件：显示文件名（完整路径可能很长，截断显示，鼠标悬停 tooltip 给全路径）。
        var devFileRow = Line(cardDev, "动作文件");
        devClipLabel = PetUIFactory.Label(devFileRow, "未选择", 11, PetUIFactory.TextDim,
            TextAnchor.MiddleLeft, false);
        devClipLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        devClipLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(devClipLabel.gameObject);
        var devPickBtn = PetUIFactory.GhostBtn(devFileRow, "选择…", PickDevClip, 12);
        PetUIFactory.FixedWidth(devPickBtn.gameObject, 56f);
        HintOn(devPickBtn, ".fbx 需先按 Humanoid 导入，再通过 Assets → Convert FBX to Animation Bundle 转为 .bundle；程序无法直接读取 .fbx。");

        // 播放 / 停止 共用一个按钮：选中文件后可播放，播放中点击即停止恢复。
        var devPlayRow = Line(cardDev, null);
        devClipToggleBtn = PetUIFactory.GhostBtn(devPlayRow, "播放动作", ToggleDevClip, 12);
        PetUIFactory.FlexibleWidth(devClipToggleBtn.gameObject);
        devClipToggleLabel = devClipToggleBtn.GetComponentInChildren<Text>();

        devClipStatus = PetUIFactory.Label(Line(cardDev, null), "选择 .bundle 文件后即可试播", 11,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        devClipStatus.horizontalOverflow = HorizontalWrapMode.Wrap;
        devClipStatus.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(devClipStatus.gameObject);


        // 动作库：查看/播放/上传/删除每个分类绑定的 bundle（改动即保存到 pet-config.json）。
        var motionLibRow = Line(cardDev, "动作库");
        var motionSummary = PetUIFactory.Label(motionLibRow, "查看 · 播放 · 上传 · 删除", 11,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(motionSummary.gameObject);
        var motionLibBtn = PetUIFactory.GhostBtn(motionLibRow, "打开…", OpenMotionLibrary, 12);
        PetUIFactory.FixedWidth(motionLibBtn.gameObject, 58f);

        // ---- P0 拖拽布娃娃（主动布娃娃）调试区 -------------------------------
        // 开关与参数滑条即时写入 PetRagdollSettings 并自动持久化到 pet-config.json 的 devRagdoll，
        // 「保存设置」按钮仍可做一次完整应用。
        SubTitle(bodyContent, "拖拽布娃娃（P0 实验）");
        var cardRagdoll = GroupCard(bodyContent);
        if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
        var rdEnableRow = Line(cardRagdoll, "布娃娃拖拽");
        var rdEnableSpacer = new GameObject("Spacer", typeof(RectTransform));
        rdEnableSpacer.transform.SetParent(rdEnableRow, false);
        PetUIFactory.FlexibleWidth(rdEnableSpacer);
        var rdEnableWrap = PetUIFactory.KeepHeight(rdEnableRow, 24f, 42f);
        ragdollToggle = PetUIFactory.Toggle(rdEnableWrap, config.devRagdoll.enabled, on =>
        {
            if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
            config.devRagdoll.enabled = on;
            CommitLive(true);
        });
        HintOn(rdEnableWrap, "开：按住角色身体任意部位拖动时启用主动布娃娃（识别被抓部位、被抓处最先跟随光标、关节带人体旋转限位、松手平滑过渡回 Idle）。关：回到原来的窗口拖拽。");

        var rdOverlayRow = Line(cardRagdoll, "调试浮层");
        var rdOverlaySpacer = new GameObject("Spacer", typeof(RectTransform));
        rdOverlaySpacer.transform.SetParent(rdOverlayRow, false);
        PetUIFactory.FlexibleWidth(rdOverlaySpacer);
        var rdOverlayWrap = PetUIFactory.KeepHeight(rdOverlayRow, 24f, 42f);
        ragdollOverlayToggle = PetUIFactory.Toggle(rdOverlayWrap, config.devRagdoll.showDebugOverlay, on =>
        {
            if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
            config.devRagdoll.showDebugOverlay = on;
            CommitLive(true);
        });
        HintOn(rdOverlayWrap, "拖动时在光标旁显示当前抓到的部位、骨骼与实时参数。");

        ragdollSliders.Clear();
        ragdollSliderValues.Clear();
        ragdollSliderGetters.Clear();
        ragdollSliderFormats.Clear();
        AddRagdollSlider(cardRagdoll, "关节刚度", 20f, 600f, "0",
            () => config.devRagdoll.jointSpring, v => config.devRagdoll.jointSpring = v);
        AddRagdollSlider(cardRagdoll, "抓取力度", 50f, 2000f, "0",
            () => config.devRagdoll.grabSpring, v => config.devRagdoll.grabSpring = v);
        AddRagdollSlider(cardRagdoll, "抓取阻尼", 0f, 120f, "0",
            () => config.devRagdoll.grabDamping, v => config.devRagdoll.grabDamping = v);
        AddRagdollSlider(cardRagdoll, "根跟随", 0f, 2000f, "0",
            () => config.devRagdoll.rootSpring, v => config.devRagdoll.rootSpring = v);
        AddRagdollSlider(cardRagdoll, "直立辅助", 0f, 600f, "0",
            () => config.devRagdoll.uprightSpring, v => config.devRagdoll.uprightSpring = v);
        AddRagdollSlider(cardRagdoll, "重力", 0f, 2f, "0.00",
            () => config.devRagdoll.gravityScale, v => config.devRagdoll.gravityScale = v);
        AddRagdollSlider(cardRagdoll, "拖步强度", 0f, 2f, "0.00",
            () => config.devRagdoll.stepStrength, v => config.devRagdoll.stepStrength = v);
        AddRagdollSlider(cardRagdoll, "回 Idle 过渡", 0.1f, 1.2f, "0.00",
            () => config.devRagdoll.recoverTime, v => config.devRagdoll.recoverTime = v);

        var rdResetRow = Line(cardRagdoll, null);
        var rdResetBtn = PetUIFactory.GhostBtn(rdResetRow, "恢复默认参数", () =>
        {
            if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
            PetRagdollSettings.ResetToDefaults(config.devRagdoll);
            SyncRagdollUiFromConfig();
            CommitLive(true);
            Notify("布娃娃参数已恢复默认");
        }, 12);
        PetUIFactory.FlexibleWidth(rdResetBtn.gameObject);

        var rdStatusRow = Line(cardRagdoll, "拖拽状态");
        ragdollStatusLabel = PetUIFactory.Label(rdStatusRow, PetRagdollController.LastStatus, 11,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        ragdollStatusLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        ragdollStatusLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(ragdollStatusLabel.gameObject);

        // 主动搭话的「语音回复」开关已经和其余设置一起收进「AI能力设置 → 主动搭话 → 设置…」
        // 浮层里，开发者选项不再保留任何主动搭话面板。

        // ---- footer ------------------------------------------------------
        // The divider belongs to the END of the scrolling content, not to the card: pinning it
        // above the footer made a "content ends here" line show up while rows were still
        // scrollable underneath. Inside the content it only appears at the bottom.
        PetUIFactory.Row(bodyContent, 3f, 0f, false);
        var ruleRow = PetUIFactory.Row(bodyContent, 1f, 8f, false);
        var ruleLeft = new GameObject("Spacer", typeof(RectTransform));
        ruleLeft.transform.SetParent(ruleRow, false);
        PetUIFactory.FixedWidth(ruleLeft, 2f);
        var footLine = PetUIFactory.Hairline(ruleRow, 1f);
        PetUIFactory.FlexibleWidth(footLine.gameObject);
        var ruleRight = new GameObject("Spacer", typeof(RectTransform));
        ruleRight.transform.SetParent(ruleRow, false);
        PetUIFactory.FixedWidth(ruleRight, 2f);

        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, FooterGap + FooterLift, FooterH);
        footerRow = footer;
        var footSpacer = new GameObject("Spacer", typeof(RectTransform));
        footSpacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(footSpacer, 1f);
        var minimize = PetUIFactory.GhostBtn(footer, "最小化到托盘", MinimizeToTray, 12);
        PetUIFactory.FixedWidth(minimize.gameObject, 108f);
        var quit = PetUIFactory.GhostBtn(footer, "退出", Quit, 13, PetUIFactory.Danger);
        PetUIFactory.FixedWidth(quit.gameObject, 68f);
        var save = PetUIFactory.PrimaryBtn(footer, "保存设置", Apply, 13);
        PetUIFactory.FixedWidth(save.gameObject, 104f);

        // The footer must live on the card, not inside the scroll content: the scroll viewport
        // carries a mask, which used to slice the buttons in half along its bottom edge.
        footerRow.SetParent(root, true);

        // ---- 性格设定 popup ----------------------------------------------
        // A child of the card itself (not of the masked scroll body) so it centres on the card,
        // draws above every row and travels with the card while it is dragged.
        promptEditor = root.gameObject.AddComponent<PetPromptEditor>();
        promptEditor.Build(root);
        promptEditor.OnCommit = CommitPrompt;

        // 长期记忆管理弹窗：每条记忆单独一段，可逐条删除，底部输入框手动新增。
        memoryPanel = root.gameObject.AddComponent<PetMemoryPanel>();
        memoryPanel.Build(root);
        memoryPanel.OnChanged = ApplyMemoryChange;
        PetMemoryStore.Changed += RefreshMemorySummary;

        // DSH 大脑独立配置弹窗（Key / 模型），与对话 API 完全分开。
        dshEditor = root.gameObject.AddComponent<PetDshConfigEditor>();
        dshEditor.Build(root);
        dshEditor.OwnerConfig = config;
        dshEditor.OnCommit = CommitDshConfig;
        dshEditor.OnNotify = Notify;
        dshEditor.OnToolsCommit = CommitDshTools;
        dshEditor.OnRestartDsh = () =>
        {
            if (chat != null && !chat.IsStreaming) chat.ApplyConfig(config);
        };

        // 对话 API 配置弹窗（服务商 / 模型 / Key / 地址），仅「大脑 = 无」时由配置按钮打开。
        apiEditor = root.gameObject.AddComponent<PetApiConfigEditor>();
        apiEditor.Build(root);
        apiEditor.OnNotify = Notify;

        // 开发者选项的动作库弹窗：直接操作 config.motionLibrary，保存即时生效。
        motionEditor = root.gameObject.AddComponent<PetMotionLibraryEditor>();
        motionEditor.Build(root);
        motionEditor.OnNotify = Notify;

        // 微信远程聊天扫码绑定弹窗（桌宠内直出二维码）。
        wechatPanel = root.gameObject.AddComponent<PetWeChatBindPanel>();
        wechatPanel.Build(root);
        boundWeChatHost = PetWeChatHost.Instance;
        if (boundWeChatHost != null) boundWeChatHost.Changed += RefreshWeChatState;

        // 主动搭话设置浮层：掷骰/命中线/安静时段/语音回复/演练与真发都收在这张卡片里。
        speakUpEditor = root.gameObject.AddComponent<PetSpeakUpEditor>();
        speakUpEditor.Build(root);
        speakUpEditor.Setup(config, chat);
        speakUpEditor.OnNotify = Notify;

        // Developer clip player lives on the (persistent) HUD object. Subscribe for button/status
        // refresh and initialise the controls from its current state.
        if (DevClipPlayer.Instance == null)
            gameObject.AddComponent<DevClipPlayer>();
        if (DevClipPlayer.Instance != null)
        {
            DevClipPlayer.Instance.StateChanged += RefreshDevClipButtons;
            var dcp = DevClipPlayer.Instance;
            if (!string.IsNullOrEmpty(dcp.LoadedPath))
            {
                devClipLabel.text = dcp.ClipName;
                SetDevStatus(dcp.IsPlaying ? "正在播放：" + dcp.ClipName : "已载入，可试播");
            }
        }
        RefreshDevClipButtons();
        BuildContextDropdown(root);
        ApplySingleLineEllipsis();

        root.gameObject.SetActive(false);
    }

    /// <summary>
    /// Keep every value label on one line. Wrap + Truncate with a fixed one-line height makes
    /// Unity append "…" instead of growing the row (e.g. a long output directory path).
    /// </summary>
    private static void OneLineEllipsis(Text label)
    {
        if (label == null) return;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        var le = PetUIFactory.Height(label.gameObject, 18f);
        le.flexibleHeight = 0f;   // do not let the row stretch it back to two lines
    }

    private void ApplySingleLineEllipsis()
    {
        OneLineEllipsis(brainLabel);
        OneLineEllipsis(modeLabel);
        OneLineEllipsis(hotkeyLabel);
        OneLineEllipsis(micLabel);
        OneLineEllipsis(asrLabel);
        OneLineEllipsis(asrDiagLabel);
        OneLineEllipsis(ttsProviderLabel);
        OneLineEllipsis(wechatStateLabel);
        OneLineEllipsis(promptSummary);
        OneLineEllipsis(memorySummary);
        OneLineEllipsis(modelLabel);
        OneLineEllipsis(devClipLabel);
        OneLineEllipsis(speakUpSummary);
        OneLineEllipsis(dshRuntimeLabel);
    }

    private static readonly int[] ContextLimitValues = { 128, 300, 1000 };

    private static string ContextLimitLabel(PetConfig cfg)
    {
        int k = cfg != null ? cfg.contextLimitK : 300;
        if (k == 128) return "128K";
        if (k == 1000) return "1M";
        return "300K";
    }

    /// <summary>Three-value dropdown built after the scroll content so it draws above the card.</summary>
    private void BuildContextDropdown(RectTransform host)
    {
        var catcher = new GameObject("ContextPopupCatcher", typeof(RectTransform), typeof(Image), typeof(Button));
        catcher.transform.SetParent(host, false);
        var catcherRt = (RectTransform)catcher.transform;
        PetUIFactory.Stretch(catcherRt, 0f, 0f, 0f, 0f);
        var img = catcher.GetComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0.002f);
        img.raycastTarget = true;
        var btn = catcher.GetComponent<Button>();
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(CloseContextPopup);
        catcher.SetActive(false);
        contextPopup = catcher;

        contextPopupRt = PetUIFactory.Card(host, "ContextPopup", 10, PetUIFactory.CardBg, PetUIFactory.BorderColor);
        contextPopupRt.anchorMin = new Vector2(0f, 1f);
        contextPopupRt.anchorMax = new Vector2(0f, 1f);
        contextPopupRt.pivot = new Vector2(0f, 1f);
        contextPopupRt.sizeDelta = new Vector2(120f, ContextLimitValues.Length * 26f + 10f);
        contextPopupRt.anchoredPosition = Vector2.zero;
        contextOptions.Clear();
        contextOptionLabels.Clear();
        for (int i = 0; i < ContextLimitValues.Length; i++)
        {
            int idx = i;
            var opt = PetUIFactory.GhostBtn(contextPopupRt, "", () => SelectContextLimit(idx), 11);
            var optRt = (RectTransform)opt.transform;
            PetUIFactory.AnchorTop(optRt, 5f + i * 26f, 24f, 5f);
            var optText = opt.GetComponentInChildren<Text>();
            optText.alignment = TextAnchor.MiddleLeft;
            PetUIFactory.Stretch((RectTransform)optText.transform, 10f, 2f, 8f, 2f);
            contextOptions.Add(opt);
            contextOptionLabels.Add(optText);
        }
        contextPopupRt.gameObject.SetActive(false);
    }

    private void OpenContextPopup()
    {
        if (contextPopup == null || contextPopupRt == null) return;
        Canvas.ForceUpdateCanvases();
        var corners = new Vector3[4];
        contextTriggerRt.GetWorldCorners(corners);
        // anchoredPosition is relative to the anchor reference point, while InverseTransformPoint
        // is relative to the parent pivot. Derive the offset from the actual anchors/pivot so the
        // popup lines up with the trigger regardless of how the panel root is anchored.
        RectTransform parent = (RectTransform)contextPopupRt.parent;
        Vector3 local = parent.InverseTransformPoint(corners[0]);
        Vector2 anchorRef = new Vector2(
            Mathf.Lerp(parent.rect.xMin, parent.rect.xMax, contextPopupRt.anchorMin.x),
            Mathf.Lerp(parent.rect.yMin, parent.rect.yMax, contextPopupRt.anchorMin.y));
        float width = Mathf.Max(100f, contextTriggerRt.rect.width);
        contextPopupRt.sizeDelta = new Vector2(width, contextPopupRt.sizeDelta.y);
        contextPopupRt.anchoredPosition = new Vector2(local.x - anchorRef.x, local.y - anchorRef.y - 4f);
        RefreshContextOptions();
        contextPopup.SetActive(true);
        contextPopupRt.gameObject.SetActive(true);
        contextPopupRt.SetAsLastSibling();
    }

    private void RefreshContextOptions()
    {
        int current = config != null ? config.contextLimitK : 300;
        for (int i = 0; i < contextOptions.Count; i++)
        {
            bool selected = ContextLimitValues[i] == current;
            var btn = contextOptions[i];
            var colors = btn.colors;
            colors.normalColor = selected ? new Color(0.90f, 0.95f, 1f, 1f) : Color.white;
            colors.highlightedColor = selected ? colors.normalColor : new Color(0.95f, 0.96f, 0.98f, 1f);
            btn.colors = colors;
            if (i < contextOptionLabels.Count)
            {
                string label = ContextLimitLabel(new PetConfig { contextLimitK = ContextLimitValues[i] });
                contextOptionLabels[i].text = selected ? "✓  " + label : "     " + label;
                contextOptionLabels[i].color = selected ? PetUIFactory.Accent : PetUIFactory.TextMain;
            }
        }
    }

    private void CloseContextPopup()
    {
        if (contextPopup != null) contextPopup.SetActive(false);
        if (contextPopupRt != null) contextPopupRt.gameObject.SetActive(false);
    }

    private void SelectContextLimit(int index)
    {
        if (config == null || index < 0 || index >= ContextLimitValues.Length) return;
        config.contextLimitK = ContextLimitValues[index];
        CommitLive(true);
        if (contextLabel != null) contextLabel.text = ContextLimitLabel(config);
        CloseContextPopup();
        PetAudio.Success();
    }


    private void Start()
    {
        // Layout is done synchronously now; the panel must be fully placed before it is shown.
        FitHeightNow(false);
    }

    void Update()
    {
        PollPathMigrations();
        if (liveSavePending && Time.unscaledTime >= liveSaveDueAt) FlushLiveSave();

        // A conversation tool (DSH MCP server / WeChat sidecar) can write memories.jsonl
        // while this card is open; check its cheap file revision so the count updates live.
        if (IsVisible && Time.unscaledTime >= nextMemoryCheckAt)
        {
            nextMemoryCheckAt = Time.unscaledTime + 0.5f;
            PetMemoryStore.NotifyExternalChange();
        }

        // Poll the last recognition result while the card is open: the hotkey keeps working
        // with the panel on screen, so the user can watch the engine switch live.
        if (asrDiagLabel != null && IsVisible)
        {
            diagTimer -= Time.unscaledDeltaTime;
            if (diagTimer <= 0f)
            {
                diagTimer = 0.5f;
                RefreshAsrDiag();
                RefreshWeChatState();
            }
        }

        // One-line ellipsis needs the final laid-out label width; while the panel is hidden
        // (width 0) the full text is kept and trimmed on the first visible frame.
        if (IsVisible && (outputDirLabel != null || chatArchiveLabel != null))
        {
            float w = outputDirLabel != null ? outputDirLabel.rectTransform.rect.width
                    : chatArchiveLabel.rectTransform.rect.width;
            if (w > 8f && Mathf.Abs(w - pathLabelWidth) > 0.5f)
            {
                pathLabelWidth = w;
                RefreshPathLabels();
            }
        }

        // The speak-up summary row follows the live settings (the popup writes them directly).
        if (speakUpSummary != null && IsVisible)
        {
            speakTimer -= Time.unscaledDeltaTime;
            if (speakTimer <= 0f)
            {
                speakTimer = 0.5f;
                RefreshSpeakUpSummary();
            }
        }

        // 拖拽状态摘要：面板打开时每 0.25s 刷新一次，拖动结束后能看到"上次拖了哪个部位"。
        if (ragdollStatusLabel != null && IsVisible)
        {
            ragdollUiTimer -= Time.unscaledDeltaTime;
            if (ragdollUiTimer <= 0f)
            {
                ragdollUiTimer = 0.25f;
                RefreshRagdollStatus();
            }
        }

        // DSH 运行时下载/解压进度（下载中每 0.15s 刷新一次百分比）。
        if (dshRuntimeLabel != null && IsVisible)
        {
            runtimeTimer -= Time.unscaledDeltaTime;
            if (runtimeTimer <= 0f)
            {
                runtimeTimer = 0.15f;
                RefreshDshRuntimeRow();
            }
        }

        if (!waitingHotkey) return;

        // Same reason the hotkey itself reads the OS: this window is a click-through overlay,
        // so Input only reports keys while the window happens to be active. Ask the focused
        // path first (it is what users expect when they did click the pet), then the global
        // one. Input.GetKeyDown consumes nothing, so both can look at the same keystroke.
        KeyCode captured = KeyCode.None;

        var allKeys = allKeyCodes ?? (allKeyCodes = (KeyCode[])Enum.GetValues(typeof(KeyCode)));
        for (int ki = 0; ki < allKeys.Length; ki++)
        {
            KeyCode k = allKeys[ki];
            if (k == KeyCode.None) continue;
            if (!Input.GetKeyDown(k)) continue;
            captured = k;
            break;
        }
        if (captured == KeyCode.None) captured = GlobalKeys.PressedKeyCode();
        if (captured == KeyCode.None) return;

        if (captured == KeyCode.Escape)
        {
            waitingHotkey = false;
            hotkeyLabel.text = KeyLabel(config.voiceHotkey);
            hotkeyLabel.color = PetUIFactory.TextMain;
            return;
        }
        waitingHotkey = false;
        config.voiceHotkey = captured.ToString();
        hotkeyLabel.text = KeyLabel(config.voiceHotkey);
        hotkeyLabel.color = PetUIFactory.TextMain;
        CommitLive(true);
    }

    /// <summary>
    /// Slides the card by a screen-pixel delta so it travels with the dragged character.
    /// The pet position is a logical rectangle (camera compensation), so the uGUI card has to
    /// be moved explicitly by the HUD while dragging.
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
        FlushLiveSave();
        if (promptEditor != null) promptEditor.HideNow();
        if (memoryPanel != null) memoryPanel.HideNow();
        if (dshEditor != null) dshEditor.HideNow();
        if (apiEditor != null) apiEditor.HideNow();
        if (motionEditor != null) motionEditor.Close();
        if (wechatPanel != null) wechatPanel.HideNow();
        if (speakUpEditor != null) speakUpEditor.HideNow();
        CloseContextPopup();
        PetPanelChrome.HideWithoutLayout(root);
    }

    public void Show(bool visible)
    {
        if (root == null) return;
        if (!visible) FlushLiveSave();
        if (!visible) CloseContextPopup();
        if (!visible && apiEditor != null) apiEditor.HideNow();
        if (!visible && wechatPanel != null) wechatPanel.Close();
        // Leaving the card must not leave the 改键 row armed (it would swallow the next key
        // the user types anywhere, and the label would reopen saying "请按键…").
        if (!visible && waitingHotkey)
        {
            waitingHotkey = false;
            if (hotkeyLabel != null)
            {
                hotkeyLabel.text = KeyLabel(config.voiceHotkey);
                hotkeyLabel.color = PetUIFactory.TextMain;
            }
        }
        Debug.Log("[SettingsPanel] Show(" + visible + ") active=" + root.gameObject.activeSelf);
        bool changed = PetPanelChrome.Show(root, visible, ShowNow);
        if (changed) { if (visible) PetAudio.PanelOpen(); else PetAudio.PanelClose(); }
        if (visible) { RefreshDevClipButtons(); RefreshSpeakUpSummary(); }
    }

    private void ShowNow()
    {
        if (root == null) return;
        var tr = root.GetComponent<PetPanelTransition>();
        if (root.gameObject.activeSelf && (tr == null || !tr.IsClosing)) return;

        root.gameObject.SetActive(true);
        if (promptEditor != null) promptEditor.HideNow();   // never reopen with last edit left over
        if (memoryPanel != null) memoryPanel.HideNow();
        if (dshEditor != null) dshEditor.HideNow();
        if (apiEditor != null) apiEditor.HideNow();
        if (motionEditor != null) motionEditor.Close();
        if (wechatPanel != null) wechatPanel.HideNow();
        if (speakUpEditor != null) speakUpEditor.HideNow();
        SyncFieldsFromConfig();
        Canvas.ForceUpdateCanvases();
        pathLabelWidth = 0f;            // recompute the ellipsis against the laid-out width
        RefreshPathLabels();
        FitHeightNow(true);
        if (tr != null) tr.Open();
        else root.localScale = Vector3.one;
    }

    public void ScrollToBottom()
    {
        if (bodyScroll == null) return;
        Canvas.ForceUpdateCanvases();
        bodyScroll.verticalNormalizedPosition = 0f;
    }

    public string DumpRects()
    {
        if (root == null) return "no root";
        return "panel=" + root.rect.size + " pos=" + root.anchoredPosition +
               " content=" + (bodyContent != null ? bodyContent.rect.size.ToString() : "?");
    }

    /// <summary>Test hook: simulates a drag then re-applies the clamp.</summary>
    public void DebugNudge(Vector2 delta)
    {
        if (drag == null || drag.panel == null) return;
        drag.panel.anchoredPosition += delta;
        drag.ClampPosition();
    }

    // ---- construction helpers ------------------------------------------

    /// <summary>Row: dim label on the left, controls on the right.</summary>
    private RectTransform Line(Transform body, string label)
    {
        var row = PetUIFactory.Row(body, SettingRowH, 8f, false);
        if (label != null)
        {
            var lab = PetUIFactory.Label(row, label, 12, PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
            PetUIFactory.FixedWidth(lab.gameObject, LabelW);
        }
        else
        {
            var spacer = new GameObject("Spacer", typeof(RectTransform));
            spacer.transform.SetParent(row, false);
            PetUIFactory.FixedWidth(spacer, LabelW);
        }
        return row;
    }

    private InputField InputLine(Transform body, string label, string placeholder, bool password = false)
    {
        var row = Line(body, label);
        var field = PetUIFactory.Input(row, placeholder, password);
        PetUIFactory.FlexibleWidth(field.gameObject);
        return field;
    }

    /// <summary>Input row whose label can be retargeted when the TTS engine changes.</summary>
    private InputField TtsInputLine(Transform body, string label, string placeholder, out Text labelText)
    {
        var row = Line(body, label);
        labelText = row.GetComponentInChildren<Text>();
        var field = PetUIFactory.Input(row, placeholder, false);
        PetUIFactory.FlexibleWidth(field.gameObject);
        return field;
    }

    /// <summary>
    /// Re-label and re-fill the three rows from the active provider. "语音地址" used to be
    /// ambiguous (DeepSeek base url vs local endpoint vs where to paste an Access Key), so the
    /// field is now always named after the thing it actually holds.
    /// </summary>
    private void RefreshTtsFields()
    {
        if (config == null) return;
        var t = config.tts ?? (config.tts = new TTSConfig());
        bool on = t.enabled;
        if (ttsToggle != null) ttsToggle.Set(on, false);
        for (int i = 0; i < ttsDetailRows.Count; i++)
            if (ttsDetailRows[i] != null) ttsDetailRows[i].SetActive(on);
        if (!on) return;
        string p = string.IsNullOrEmpty(t.provider) || t.provider == "off" ? "volcengine" : t.provider;
        if (ttsProviderLabel != null) ttsProviderLabel.text = TtsLabel(config);

        ShowRow(ttsFieldA, true); ShowRow(ttsFieldB, true); ShowRow(ttsFieldC, true);
        if (p == "volcengine")
        {
            SetRow(ttsLabelA, ttsFieldA, "AppID", "火山控制台 → 语音技术 → AppID", t.cloudAppId, true);
            SetRow(ttsLabelB, ttsFieldB, "Access Key", "控制台的 Access Token / Access Key", t.cloudAccessKey, true);
            SetRow(ttsLabelC, ttsFieldC, "音色 ID", "S_ 开头的复刻音色 ID", t.cloudVoice, false);
        }
        else if (p == "deepseek")
        {
            SetRow(ttsLabelA, ttsFieldA, "语音 Key", "留空＝复用上方 API Key", t.apiKey, true);
            SetRow(ttsLabelB, ttsFieldB, "音色 ID", "stella / tide", t.voice, false);
            SetRow(ttsLabelC, ttsFieldC, "接口地址", "留空＝复用主接口地址", t.baseUrl, false);
        }
        else if (p == "local-voxd")
        {
            ShowRow(ttsFieldA, false); ShowRow(ttsFieldB, false);
            SetRow(ttsLabelC, ttsFieldC, "服务地址", "http://127.0.0.1:8765（或云端包 8767）", t.localBaseUrl, false);
        }
        else
        {
            ShowRow(ttsFieldA, false); ShowRow(ttsFieldB, false); ShowRow(ttsFieldC, false);
        }
    }

    private static void SetRow(Text label, InputField field, string title, string placeholder, string value, bool password)
    {
        if (label != null) label.text = title;
        if (field == null) return;
        var ph = field.placeholder as Text;
        if (ph != null) ph.text = placeholder;
        var secret = PetSecretInput.Get(field);
        if (secret != null) secret.SetSecret(password);
        else field.contentType = password ? InputField.ContentType.Password : InputField.ContentType.Standard;
        field.text = value ?? "";
    }

    private static void ShowRow(InputField field, bool visible)
    {
        if (field != null && field.transform.parent != null)
            field.transform.parent.gameObject.SetActive(visible);
    }

    /// <summary>
    /// Tinted card that groups related rows: rounded, hairline border, its own
    /// vertical layout and a size fitter so the rows size it.
    /// </summary>
    private RectTransform GroupCard(Transform body)
    {
        var card = PetUIFactory.Card(body, "Group", 12,
            new Color(0.976f, 0.976f, 0.984f, 1f), PetUIFactory.BorderColor);

        var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 7, 7);
        layout.spacing = 4f;
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.childAlignment = TextAnchor.UpperLeft;

        card.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return card;
    }

    /// <summary>Shrinks the card to the height of its content (capped), in the same frame.</summary>
    private void FitHeightNow(bool reposition)
    {
        Canvas.ForceUpdateCanvases();
        ReflowHints();          // row widths are only valid after the first layout pass
        ReflowHints();          // second pass: heights changed, so widths may have shifted

        float contentH = bodyContent != null ? bodyContent.rect.height : 0f;
        if (contentH > 1f)
        {
            // Reserve title + footer strip. The footer is anchored to the bottom of the scroll
            // content, so if the card is even a few pixels short the buttons land just below its
            // clip and look sliced in half.
            float wanted = contentH + BodyTop + BodyBottom + 3f;
            float h = Mathf.Clamp(wanted, 240f, PetUIFactory.PanelMaxHeight);
            root.sizeDelta = new Vector2(PetUIFactory.PanelWidth, h);
            Canvas.ForceUpdateCanvases();
        }
        if (drag != null)
        {
            if (reposition) drag.PlaceBesidePet();
            else drag.FitToBounds(false);
        }
    }

    // ---- state sync ------------------------------------------------------

    private void SyncFieldsFromConfig()
    {
        if (config == null) return;
        if (brainLabel != null) brainLabel.text = BrainLabel(config);
        if (contextLabel != null) contextLabel.text = ContextLimitLabel(config);
        RefreshBrainConfigButton();
        hotkeyLabel.text = KeyLabel(config.voiceHotkey);
        hotkeyLabel.color = PetUIFactory.TextMain;
        if (voiceToggle != null) voiceToggle.Set(config.enableVoice, false);
        if (deepThinkingToggle != null) deepThinkingToggle.Set(config.deepThinking, false);
        if (sfxToggle != null) sfxToggle.Set(config.sfxEnabled, false);
        if (handTrackingToggle != null)
            handTrackingToggle.Set(config.interaction == null || config.interaction.handTracking, false);
        if (fullscreenHideToggle != null) fullscreenHideToggle.Set(config.HideOnFullscreenApp, false);
        if (autoStartToggle != null) autoStartToggle.Set(config.autoStart, false);
        RefreshModelLabel();
        RefreshPathLabels();
        if (config.asr == null) config.asr = new AsrConfig();
        if (config.wechat == null) config.wechat = new WeChatConfig();
        if (wechatToggle != null) wechatToggle.Set(config.wechat.enabled, false);
        RefreshWeChatState();
        RefreshDshDependentControls();
        if (micLabel != null) micLabel.text = MicLabel(config);
        if (asrApiField != null) asrApiField.text = config.asr.apiKey ?? "";
        RefreshPromptSummary();
        RefreshMemorySummary();
        RefreshSpeakUpSummary();
        if (asrLabel != null) asrLabel.text = AsrLabel(config);
        RefreshAsrDiag();
        RefreshTtsFields();
        SyncRagdollUiFromConfig();
    }

    // ---- P0 drag-ragdoll debug controls -----------------------------------

    private void AddRagdollSlider(Transform card, string label, float min, float max, string fmt,
        Func<float> getter, Action<float> setter)
    {
        if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
        var row = Line(card, label);
        float initial = Mathf.Clamp(getter(), min, max);
        int idx = ragdollSliders.Count;
        ragdollSliderGetters.Add(getter);
        ragdollSliderFormats.Add(fmt);
        var slider = PetUIFactory.Slider(row, min, max, initial, v =>
        {
            setter(v);
            CommitLive(applyConsumers: false);   // live physics params + debounced save
            if (idx < ragdollSliderValues.Count && ragdollSliderValues[idx] != null)
                ragdollSliderValues[idx].text = v.ToString(ragdollSliderFormats[idx]);
        });
        PetUIFactory.FlexibleWidth(slider.gameObject);
        ragdollSliders.Add(slider);
        var valueText = PetUIFactory.Label(row, initial.ToString(fmt), 11, PetUIFactory.TextDim,
            TextAnchor.MiddleRight, false);
        PetUIFactory.FixedWidth(valueText.gameObject, 44f);
        ragdollSliderValues.Add(valueText);
    }

    private void SyncRagdollUiFromConfig()
    {
        if (config == null) return;
        if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
        var rd = config.devRagdoll;
        if (ragdollToggle != null) ragdollToggle.Set(rd.enabled, false);
        if (ragdollOverlayToggle != null) ragdollOverlayToggle.Set(rd.showDebugOverlay, false);
        for (int i = 0; i < ragdollSliders.Count; i++)
        {
            if (i >= ragdollSliderGetters.Count) break;
            float v = ragdollSliderGetters[i]();
            if (ragdollSliders[i] != null && Mathf.Abs(ragdollSliders[i].value - v) > 0.0001f)
                ragdollSliders[i].SetValueWithoutNotify(v);
            if (i < ragdollSliderValues.Count && ragdollSliderValues[i] != null)
                ragdollSliderValues[i].text = v.ToString(ragdollSliderFormats[i]);
        }
        PetRagdollSettings.Apply(rd);
        RefreshRagdollStatus();
    }

    private void RefreshRagdollStatus()
    {
        if (ragdollStatusLabel == null) return;
        ragdollStatusLabel.text = PetRagdollController.LastStatus;
    }

    private static string KeyLabel(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "LeftControl";
        switch (raw)
        {
            case "LeftControl": return "左 Ctrl";
            case "RightControl": return "右 Ctrl";
            case "LeftShift": return "左 Shift";
            case "RightShift": return "右 Shift";
            case "LeftAlt": return "左 Alt";
            case "RightAlt": return "右 Alt";
            case "Space": return "空格";
            case "CapsLock": return "CapsLock";
            case "Mouse0": return "鼠标左键";
            case "Mouse1": return "鼠标右键";
        }
        return raw;
    }

    private void Notify(string message)
    {
        if (OnNotify != null) OnNotify(message);
        else Debug.Log("[Settings] " + message);
    }

    // ---- avatar model ----------------------------------------------------

    private string CurrentModelName()
    {
        var loader = FindObjectOfType<VRMLoader>();
        var model = loader != null ? loader.GetCurrentModel() : null;
        if (model == null) return "内置模型";

        // The loaded GameObject's name comes from the VRM metadata (often just "VRM" or a
        // generic title), not the file the user actually picked. Show the selected file's
        // name so the row identifies the VRM on disk.
        string path = SaveLoadHandler.Instance != null
            ? SaveLoadHandler.Instance.data.selectedModelPath
            : null;
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                string fileName = Path.GetFileName(path);
                if (fileName.EndsWith(".opt.vrm", StringComparison.OrdinalIgnoreCase))
                    fileName = fileName.Substring(0, fileName.Length - ".opt.vrm".Length) + ".vrm";
                if (!string.IsNullOrWhiteSpace(fileName)) return fileName;
            }
            catch { }
        }

        string name = model.name.Replace("(Clone)", "").Trim();
        return string.IsNullOrEmpty(name) ? "内置模型" : name;
    }

    /// <summary>Show the selected model's file name (single line with ellipsis), with the
    /// full path available on hover.</summary>
    private void RefreshModelLabel()
    {
        if (modelLabel == null) return;
        string name = CurrentModelName();
        modelLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
        modelLabel.text = Ellipsize(modelLabel, name);
        string path = SaveLoadHandler.Instance != null
            ? SaveLoadHandler.Instance.data.selectedModelPath
            : null;
        HintOn(modelLabel, !string.IsNullOrEmpty(path) ? path : name);
    }

    // ---- 开发者选项：动作调试 -------------------------------------------

    private void OpenMotionLibrary()
    {
        if (motionEditor == null) { Notify("动作库面板未就绪"); return; }
        motionEditor.Open(config);
    }

    private void PickDevClip()
    {
        var filters = new[]
        {
            new ExtensionFilter("Unity AssetBundle", "bundle", "unity3d", "assetbundle"),
            new ExtensionFilter("所有文件", "*")
        };
        string[] paths = StandaloneFileBrowser.OpenFilePanel("选择动作 AssetBundle", "", filters, false);
        if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;

        var player = DevClipPlayer.Instance;
        if (player == null)
        {
            Notify("开发者播放器未就绪");
            return;
        }

        string path = paths[0];
        string message;
        if (!player.Load(path, out message))
        {
            SetDevStatus(message);
            Notify(message);
            return;
        }
        devClipLabel.text = player.ClipName;
        SetDevStatus(message);
        RefreshDevClipButtons();
        Notify("动作已载入，点「播放动作」试播");
    }

    private void ToggleDevClip()
    {
        var player = DevClipPlayer.Instance;
        if (player == null) { Notify("开发者播放器未就绪"); return; }

        string message;
        if (player.IsPlaying)
        {
            player.Stop(out message);
            SetDevStatus(message);
        }
        else
        {
            if (!player.HasClip)
            {
                SetDevStatus("请先选择动作文件");
                return;
            }
            if (!player.Play(out message))
                SetDevStatus(message);
            else
                SetDevStatus(message);
        }
        RefreshDevClipButtons();
        Notify(message);
    }

    private void RefreshDevClipButtons()
    {
        if (devClipToggleBtn == null) return;
        bool playing = DevClipPlayer.Instance != null && DevClipPlayer.Instance.IsPlaying;
        if (devClipToggleLabel != null)
            devClipToggleLabel.text = playing ? "停止动作" : "播放动作";
        devClipToggleBtn.interactable = DevClipPlayer.Instance != null && DevClipPlayer.Instance.HasClip;
    }

    private void SetDevStatus(string message)
    {
        if (devClipStatus != null) devClipStatus.text = message;
    }

    // ---- 主动搭话 ---------------------------------------------------------

    /// <summary>One-line summary of the live speak-up settings shown in the card.</summary>
    private string SpeakUpSummary()
    {
        if (config == null || !config.BrainEnabled) return "需先将AI模式配置设为 DSH 智能体";
        var s = config.speakUp;
        if (s == null || !s.enabled) return "已关闭";
        string text = "当前每 " + s.intervalMinutes + " 分钟左右触发一次";
        if (s.trialRun) text += " · 试运行";
        if (config.interaction != null && config.interaction.speakUpVoice) text += " · 语音回复";
        return text;
    }

    private void RefreshSpeakUpSummary()
    {
        if (speakUpSummary == null) return;
        speakUpSummary.text = SpeakUpSummary();
        var s = config != null ? config.speakUp : null;
        speakUpSummary.color = config != null && config.BrainEnabled && s != null && s.enabled
            ? PetUIFactory.TextMain : PetUIFactory.TextFaint;
    }

    private void OpenSpeakUpEditor()
    {
        if (config == null || !config.BrainEnabled)
        {
            Notify("主动搭话需先将AI模式配置设为 DSH 智能体");
            return;
        }
        if (speakUpEditor == null) return;
        speakUpEditor.Open();
    }

    private void ImportModel()
    {
        var loader = FindObjectOfType<VRMLoader>();
        if (loader == null) { Notify("没有找到模型加载器"); return; }
        loader.OpenFileDialogAndLoadVRM();
        Notify("已选择模型文件，正在加载…");
        StartCoroutine(RefreshModelLabelLater());
    }

    private void RestoreDefaultModel()
    {
        var loader = FindObjectOfType<VRMLoader>();
        if (loader == null) { Notify("没有找到模型加载器"); return; }
        loader.ActivateDefaultModel();
        Notify("已恢复内置模型");
        StartCoroutine(RefreshModelLabelLater());
    }

    private void OpenModelFolder()
    {
        Application.OpenURL("file:///" + Application.persistentDataPath.Replace("\\", "/"));
        Notify("模型目录：" + Application.persistentDataPath);
    }

    private static string OutputDirLabel(PetConfig cfg)
    {
        string dir = PetOutputPaths.ResolveDir(cfg);
        return string.IsNullOrEmpty(dir) ? "未设置" : dir;
    }

    private static string NormalizePickedDir(string path)
    {
        try { return Path.GetFullPath(path.Trim()); }
        catch { return path.Trim(); }
    }

    private static string ChatArchiveDirLabel(PetConfig cfg)
    {
        string dir = PetChatArchive.ResolveDir(cfg);
        return string.IsNullOrEmpty(dir) ? "未设置" : dir;
    }

    private void RefreshPathLabels()
    {
        if (config == null) return;
        RefreshModelLabel();
        if (outputDirLabel != null) BindPathLabel(outputDirLabel, OutputDirLabel(config));
        if (chatArchiveLabel != null) BindPathLabel(chatArchiveLabel, ChatArchiveDirLabel(config));
    }

    /// <summary>
    /// Path value label: always one line, trimmed with a trailing "…" to its laid-out width;
    /// hovering it shows the complete path in the native tooltip.
    /// </summary>
    private static void BindPathLabel(Text label, string full)
    {
        if (label == null) return;
        full = full ?? "";
        label.raycastTarget = true;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        var hover = label.GetComponent<PetHintHover>();
        if (hover == null) hover = label.gameObject.AddComponent<PetHintHover>();
        if (hover.text != full) hover.Bind(full);
        string shown = Ellipsize(label, full);
        if (label.text != shown) label.text = shown;
    }

    private static string Ellipsize(Text label, string full)
    {
        if (string.IsNullOrEmpty(full)) return "";
        float width = label.rectTransform.rect.width;
        if (width < 8f) return full;          // not laid out yet; refreshed once visible
        width -= 1f;
        var gen = label.cachedTextGeneratorForLayout;
        if (gen == null) return full;
        var settings = label.GetGenerationSettings(Vector2.zero);
        float ppu = Mathf.Max(0.01f, label.pixelsPerUnit);
        if (gen.GetPreferredWidth(full, settings) / ppu <= width) return full;
        const string tail = "…";
        if (gen.GetPreferredWidth(tail, settings) / ppu > width) return "";
        int lo = 0, hi = full.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            string cand = full.Substring(0, mid) + tail;
            if (gen.GetPreferredWidth(cand, settings) / ppu <= width) lo = mid;
            else hi = mid - 1;
        }
        return full.Substring(0, lo) + tail;
    }

    private void RefreshPathButtons()
    {
        bool busy = outputMoveTask != null || chatMoveTask != null;
        if (outputChangeBtn != null) outputChangeBtn.interactable = !busy;
        if (chatArchiveChangeBtn != null) chatArchiveChangeBtn.interactable = !busy;
    }

    private void ChooseOutputDir()
    {
        if (outputMoveTask != null || chatMoveTask != null)
        {
            Notify("路径正在迁移中，请稍候");
            return;
        }
        string oldDir = PetOutputPaths.ResolveDir(config);
        string[] paths = StandaloneFileBrowser.OpenFolderPanel("选择产出文件目录", oldDir, false);
        if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;
        string chosen = NormalizePickedDir(paths[0]);
        if (string.Equals(chosen, oldDir, StringComparison.OrdinalIgnoreCase))
        {
            Notify("产出文件路径未变化");
            return;
        }
        if (PetOutputPaths.PathsOverlap(oldDir, chosen))
        {
            Notify("新目录不能与原目录相同或相互包含");
            return;
        }
        string def = PetOutputPaths.DefaultDir;
        // Storing the default as empty keeps configs portable across machines.
        config.outputDir = string.Equals(chosen, def, StringComparison.OrdinalIgnoreCase)
            ? "" : chosen;
        config.Save();
        string target = PetOutputPaths.ResolveDir(config);
        PetOutputPaths.Ensure(target);
        RefreshPathLabels();
        // Keep the live chat controller on the same folder so the persona hint points at the
        // new location immediately; the old files move in the background.
        if (chat != null && chat.config != null) chat.config.outputDir = config.outputDir;
        if (chat != null) chat.ApplyConfig(config);

        if (!PetOutputPaths.IsSafeMigrationSource(oldDir))
        {
            Notify("产出文件路径已更新；原目录不是专用目录，未自动迁移旧文件");
            return;
        }
        outputMoveTarget = target;
        outputMoveTask = Task.Run(() => PetOutputPaths.MoveDirectoryFiles(oldDir, target));
        RefreshPathButtons();
        Notify("产出文件路径已更新，正在后台迁移已有文件…");
    }

    private void OpenOutputDir()
    {
        string dir = PetOutputPaths.ResolveDir(config);
        PetOutputPaths.Ensure(dir);
        Application.OpenURL("file:///" + dir.Replace("\\", "/"));
        Notify("产出文件目录：" + dir);
    }

    private void ChooseChatArchiveDir()
    {
        if (outputMoveTask != null || chatMoveTask != null)
        {
            Notify("路径正在迁移中，请稍候");
            return;
        }
        string oldDir = PetChatArchive.ActiveDir;
        string[] paths = StandaloneFileBrowser.OpenFolderPanel("选择对话存档目录", oldDir, false);
        if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;
        string chosen = NormalizePickedDir(paths[0]);
        if (string.Equals(chosen, oldDir, StringComparison.OrdinalIgnoreCase))
        {
            Notify("对话存档路径未变化");
            return;
        }
        if (PetOutputPaths.PathsOverlap(oldDir, chosen))
        {
            Notify("新目录不能与原目录相同或相互包含");
            return;
        }
        chatMovePrevDir = config.chatDir ?? "";
        string def = PetChatArchive.DefaultDir;
        config.chatDir = string.Equals(chosen, def, StringComparison.OrdinalIgnoreCase)
            ? "" : chosen;
        config.Save();
        string target = PetChatArchive.ResolveDir(config);
        try { Directory.CreateDirectory(target); } catch { }
        if (chat != null && chat.config != null) chat.config.chatDir = config.chatDir;
        RefreshPathLabels();
        chatMoveTarget = target;
        // Old folder stays active until the worker switches it under the ChatStore lock, so
        // messages saved during the move land in the archive instead of a fresh empty file.
        chatMoveTask = Task.Run(() => PetChatArchive.MoveArchive(oldDir, target));
        RefreshPathButtons();
        Notify("对话存档路径已更新，正在后台迁移已有存档…");
    }

    private void OpenChatArchiveDir()
    {
        string dir = chatMoveTask != null ? PetChatArchive.ActiveDir : PetChatArchive.ResolveDir(config);
        try { Directory.CreateDirectory(dir); } catch { }
        Application.OpenURL("file:///" + dir.Replace("\\", "/"));
        Notify("对话存档目录：" + dir);
    }

    private void PollPathMigrations()
    {
        var ot = outputMoveTask;
        if (ot != null && ot.IsCompleted)
        {
            outputMoveTask = null;
            PetOutputPaths.DirMigrationResult r;
            if (ot.IsFaulted || ot.IsCanceled) r = new PetOutputPaths.DirMigrationResult { error = "后台任务异常" };
            else r = ot.Result;
            string target = outputMoveTarget;
            outputMoveTarget = null;
            if (!string.IsNullOrEmpty(r.error))
            {
                Debug.LogWarning("[Output] migration failed: " + r.error);
                Notify("产出文件迁移失败：" + r.error);
            }
            else if (r.moved > 0 || r.skipped > 0 || r.failed > 0)
            {
                string msg = "产出文件已迁移 " + r.moved + " 个到 " + target;
                if (r.skipped > 0) msg += "，" + r.skipped + " 个重名已跳过";
                if (r.failed > 0) msg += "，" + r.failed + " 个失败";
                Notify(msg);
            }
            RefreshPathLabels();
            RefreshPathButtons();
        }

        var ct = chatMoveTask;
        if (ct != null && ct.IsCompleted)
        {
            chatMoveTask = null;
            PetChatArchive.MoveResult r;
            if (ct.IsFaulted || ct.IsCanceled) r = new PetChatArchive.MoveResult { error = "后台任务异常" };
            else r = ct.Result;
            string target = chatMoveTarget;
            chatMoveTarget = null;
            if (r.ok)
            {
                string msg = "对话存档已迁移到 " + target;
                if (r.conversations > 0) msg += "（" + r.conversations + " 条对话）";
                Notify(msg);
            }
            else
            {
                Debug.LogWarning("[ChatArchive] migration failed: " + r.error);
                config.chatDir = chatMovePrevDir ?? "";
                config.Save();
                if (chat != null && chat.config != null) chat.config.chatDir = config.chatDir;
                Notify("对话存档迁移失败：" + (string.IsNullOrEmpty(r.error) ? "未知错误" : r.error));
            }
            chatMovePrevDir = null;
            RefreshPathLabels();
            RefreshPathButtons();
        }
    }

    private IEnumerator RefreshModelLabelLater()
    {
        // VRM import is async and a large model can take longer than 2.5s; keep refreshing
        // briefly so the row settles on the new file name once loading finishes.
        float waited = 0f;
        while (waited < 12f)
        {
            yield return new WaitForSecondsRealtime(0.5f);
            waited += 0.5f;
            RefreshModelLabel();
        }
    }

    private static string BrainLabel(PetConfig cfg)
    {
        bool on = cfg == null || cfg.BrainEnabled;
        return on ? "DSH 智能体" : "无（仅大模型对话）";
    }

    private static string ModeLabel(PetConfig cfg)
    {
        string m = cfg != null && cfg.interaction != null ? cfg.interaction.mode : "chat";
        return m == "agent" ? "智能体 (可调工具)" : "闲聊 (快速)";
    }

    /// <summary>Section caption above a group card: Agent设置 / AI能力设置 / 其他.</summary>
    private static void SectionTitle(Transform body, string title)
    {
        var row = PetUIFactory.Row(body, 16f, 0f, false);
        var lab = PetUIFactory.Label(row, title, 11, PetUIFactory.TextDim, TextAnchor.LowerLeft, false, true);
        PetUIFactory.FlexibleWidth(lab.gameObject);
    }

    /// <summary>Second-level caption inside AI能力设置: 对话设置 / 语音输入 / 语音输出.</summary>
    private static void SubTitle(Transform body, string title)
    {
        var row = PetUIFactory.Row(body, 13f, 0f, false);
        var indent = new GameObject("Spacer", typeof(RectTransform));
        indent.transform.SetParent(row, false);
        PetUIFactory.FixedWidth(indent, 2f);
        var lab = PetUIFactory.Label(row, title, 10, PetUIFactory.TextDim, TextAnchor.LowerLeft, false);
        PetUIFactory.FlexibleWidth(lab.gameObject);
    }

    // ---- personality prompt ---------------------------------------------

    /// <summary>One-line state of the persona: shipped default or the user's own text.</summary>
    private static string PromptSummary(PetConfig cfg)
    {
        string p = cfg != null ? cfg.systemPrompt : null;
        if (string.IsNullOrWhiteSpace(p)) return "未设置";
        p = p.Trim();
        if (p == PetConfig.DefaultSystemPrompt) return "内置默认";
        return "已自定义 · " + p.Length + " 字";
    }

    private void RefreshPromptSummary()
    {
        if (promptSummary == null) return;
        promptSummary.text = PromptSummary(config);
        promptSummary.color = config != null &&
                              !string.IsNullOrWhiteSpace(config.systemPrompt) &&
                              config.systemPrompt.Trim() != PetConfig.DefaultSystemPrompt
            ? PetUIFactory.TextMain
            : PetUIFactory.TextFaint;
    }

    private void OpenPromptEditor()
    {
        if (promptEditor == null) return;
        promptEditor.Open(config.systemPrompt);
    }

    // ---- long-term memory ---------------------------------------------

    private static string MemorySummary()
    {
        int n = PetMemoryStore.List().Count;
        return n == 0 ? "还没有记住任何事" : "已记住 " + n + " 条 · 跨对话保留";
    }

    private void RefreshMemorySummary()
    {
        if (memorySummary == null) return;
        int n = PetMemoryStore.List().Count;
        memorySummary.text = n == 0 ? "还没有记住任何事" : "已记住 " + n + " 条 · 跨对话保留";
        memorySummary.color = n > 0 ? PetUIFactory.TextMain : PetUIFactory.TextFaint;
    }

    private void OpenMemoryEditor()
    {
        if (memoryPanel == null) return;
        memoryPanel.Open();
    }

    /// <summary>
    /// After a memory is added/deleted in the manager popup: the persona/patches carry the
    /// memory block, so rebuild the backend now when idle and let WeChat restart with it.
    /// </summary>
    private void ApplyMemoryChange()
    {
        RefreshMemorySummary();
        if (chat != null && !chat.IsStreaming) chat.ApplyConfig(config);
        if (PetWeChatHost.Instance != null) PetWeChatHost.Instance.ApplyConfig(config);
        if (PetWeChatMirror.Instance != null) PetWeChatMirror.Instance.ApplyConfig(config);
    }

    /// <summary>
    /// 保存并关闭: write the edited prose back into the config, persist it and rebuild the
    /// harness when idle so the new persona takes effect without pressing 保存设置.
    /// </summary>
    private void CommitPrompt(string text)
    {
        if (config == null) return;
        config.systemPrompt = string.IsNullOrWhiteSpace(text) ? PetConfig.DefaultSystemPrompt : text.Trim();
        RefreshPromptSummary();
        CommitLive(true);
        if (chat != null && !chat.IsStreaming) chat.ApplyConfig(config);
        Notify("性格设定已更新");
    }

    /// <summary>把说明文字挂到控件的 hover 提示上（替代行下方的小字）。</summary>
    private static void HintOn(Component control, string text)
    {
        if (control == null) return;
        var hover = control.GetComponent<PetHintHover>();
        if (hover == null) hover = control.gameObject.AddComponent<PetHintHover>();
        hover.Bind(text);
    }

    /// <summary>Small grey one-line explanation under a setting row.</summary>
    private void Hint(Transform body, string text)
    {
        var row = PetUIFactory.Row(body, 15f, 8f, false);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(row, false);
        PetUIFactory.FixedWidth(spacer, LabelW);
        var label = PetUIFactory.Label(row, text, 10, PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        PetUIFactory.FlexibleWidth(label.gameObject);
        // Safety net: even if a measurement is off, a hint must never paint over the next row.
        label.verticalOverflow = VerticalWrapMode.Truncate;
        hints.Add(new HintRef { Row = row, Label = label });
    }

    /// <summary>
    /// Give every hint row the height its wrapped text actually needs. The rows used to be a
    /// fixed 20px while the text could wrap to three lines, so the overflow spilled out of the
    /// card and covered the "音色 ID" field.
    /// </summary>
    private void ReflowHints()
    {
        if (hints.Count == 0) return;
        var gen = new TextGenerator();
        bool changed = false;
        foreach (var hint in hints)
        {
            if (hint.Row == null || hint.Label == null) continue;
            float width = hint.Label.rectTransform.rect.width;
            if (width < 8f) continue;
            var settings = hint.Label.GetGenerationSettings(new Vector2(width, 0f));
            float needed = gen.GetPreferredHeight(hint.Label.text, settings);
            float target = Mathf.Max(14f, Mathf.Ceil(needed) + 1f);
            var le = hint.Row.GetComponent<LayoutElement>();
            if (le == null) le = hint.Row.gameObject.AddComponent<LayoutElement>();
            if (Mathf.Abs(le.preferredHeight - target) > 0.5f)
            {
                le.preferredHeight = target;
                le.minHeight = target;
                changed = true;
            }
        }
        if (changed) Canvas.ForceUpdateCanvases();
    }

    private void CycleBrain()
    {
        if (config == null) return;
        bool toDsh = !config.BrainEnabled;
        config.brain = toDsh ? "dsh" : "none";
        if (config.harness == null) config.harness = new HarnessConfig();
        config.harness.enabled = toDsh;   // keep legacy flag in sync
        // 不清除用户的微信开关与模式偏好：大脑关闭期间运行时自动停掉微信服务、临时按闲聊执行；
        // 切回 DSH 后 ChatController / WeChatHost / Mirror 会按保存的偏好自动恢复。
        if (!toDsh && wechatPanel != null) wechatPanel.Close();
        // 切换即生效：先归一并落盘，再立即重建大脑后端（DSH ⇄ 本地大模型 API），
        // 不再要求用户额外点「保存设置」甚至重启程序。
        config.Normalize();
        config.Save();
        if (chat != null)
        {
            if (chat.IsStreaming) chat.Cancel();
            chat.ApplyConfig(config);
        }
        if (PetWeChatHost.Instance != null) PetWeChatHost.Instance.ApplyConfig(config);
        if (PetWeChatMirror.Instance != null) PetWeChatMirror.Instance.ApplyConfig(config);
        if (brainLabel != null) brainLabel.text = BrainLabel(config);
        if (modeLabel != null) modeLabel.text = ModeLabel(config);
        RefreshDshDependentControls();
        RefreshWeChatState();
        var installer = PetDshRuntimeInstaller.Instance;
        string runtimeNote;
        bool needDownload = toDsh && !installer.IsInstalled;
        if (needDownload)
        {
            // 启用 DSH 即触发一次初始化（下载 + 校验 + 解压）；完成后 ChatController 会重建后端。
            installer.EnsureInstalled();
            runtimeNote = installer.IsBusy ? "，正在下载运行时…" : "，运行时下载失败，可在上方重试";
        }
        else
        {
            runtimeNote = "";
        }
        bool wechatBack = toDsh && config.wechat != null && config.wechat.enabled && !needDownload;
        Notify(toDsh
            ? "已启用 DSH 智能体（AI模式配置，立即生效）" + runtimeNote + (wechatBack ? "，微信远程聊天已恢复" : "，配置见右侧")
            : "已切到快速闲聊（仅大模型 API）");
        RefreshDshRuntimeRow();
    }

    private void RefreshBrainConfigButton()
    {
        if (brainConfigBtn == null) return;
        // 两种大脑都有各自的配置弹窗：DSH → 凭据/模型/工具；无 → 对话 API 服务商/模型/Key。
        // 按钮始终可点，只是文字随大脑状态变化，避免用户以为「无大脑」时无处可配。
        brainConfigBtn.interactable = true;
        var cg = brainConfigBtn.GetComponent<CanvasGroup>();
        if (cg == null) cg = brainConfigBtn.gameObject.AddComponent<CanvasGroup>();
        cg.alpha = 1f;
        if (brainConfigLabel != null) brainConfigLabel.color = PetUIFactory.TextMain;
    }

    /// <summary>
    /// DSH-only rows (智能体模式 / 主动搭话 / DSH 配置 / 微信) are greyed out and cannot be
    /// opened while the brain is set to「无」. Provider selection is NOT part of this: the chat
    /// provider is independent of the DSH brain (see the hint in 对话设置).
    /// </summary>
    private void RefreshDshDependentControls()
    {
        bool dshOn = config != null && config.BrainEnabled;
        SetButtonEnabled(modeCycleBtn, dshOn);
        SetButtonEnabled(speakUpEditBtn, dshOn);
        if (modeLabel != null)
            modeLabel.color = dshOn ? PetUIFactory.TextMain : PetUIFactory.TextFaint;
        RefreshBrainConfigButton();
        RefreshSpeakUpSummary();
        RefreshDshRuntimeRow();
    }

    private void OnDshRuntimeButton()
    {
        if (config == null || !config.BrainEnabled) return;
        var installer = PetDshRuntimeInstaller.Instance;
        if (installer.IsBusy) return;
        if (installer.IsInstalled)
        {
            RefreshDshRuntimeRow();
            return;
        }
        installer.EnsureInstalled(true);
        lastRuntimeText = null;
        RefreshDshRuntimeRow();
        Notify("开始下载 DSH 运行时（约 85 MB），完成后自动启用 DSH 智能体（AI模式配置）");
    }

    /// <summary>Refresh the 「DSH 运行时」 row: install state, progress and action button.</summary>
    private void RefreshDshRuntimeRow()
    {
        bool dshOn = config != null && config.BrainEnabled;
        lastRuntimeText = PetDshRuntimeRowUi.Refresh(dshRuntimeLabel, dshRuntimeBtn, dshRuntimeBtnLabel,
            dshOn, "已就绪（DSH 未启用）", "未启用 DSH", "初始化", false, lastRuntimeText);
    }

    private static void SetButtonEnabled(Button btn, bool enabled)
    {
        if (btn == null) return;
        btn.interactable = enabled;
        var cg = btn.GetComponent<CanvasGroup>();
        if (cg == null) cg = btn.gameObject.AddComponent<CanvasGroup>();
        cg.alpha = enabled ? 1f : 0.35f;
        var label = btn.GetComponentInChildren<Text>();
        if (label != null) label.color = enabled ? PetUIFactory.TextMain : PetUIFactory.TextFaint;
    }

    /// <summary>「AI模式配置」行的配置按钮：按当前配置状态打开对应配置弹窗。</summary>
    private void OpenBrainConfig()
    {
        if (config == null) return;
        if (config.BrainEnabled) OpenDshConfig();
        else OpenApiConfig();
    }

    private void OpenApiConfig()
    {
        if (apiEditor == null) return;
        // 先把主面板当前状态落盘，保证弹窗读到的是最新配置。
        if (config != null) config.Save();
        apiEditor.Open(config);
    }

    private void OpenDshConfig()
    {
        if (dshEditor == null || config == null || !config.BrainEnabled)
        {
            Notify("请先在「AI模式配置」中启用 DSH 智能体");
            return;
        }
        if (config.harness == null) config.harness = new HarnessConfig();
        // Ensure the registry reflects the saved tool states before the panel lists them.
        ToolRegistry.Configure(config.tools != null ? config.tools.states : null);
        // Opening the DSH config means the user is engaging with DSH: start the one-time runtime
        // download now if it is not installed yet (no-op when installed/busy/already failed).
        PetDshRuntimeInstaller.Instance.EnsureInstalled();
        RefreshDshRuntimeRow();
        // DSH 现在有自己的服务商列表（deepseek / openai / doubao / qwen / custom），配置存在
        // dshProviders 里，与对话 API 的 providers 分开；弹窗直接从 OwnerConfig 读取各厂商配置。
        dshEditor.OwnerConfig = config;
        dshEditor.Open(config.harness.toolsEnabled, config.harness.pythonPath);
    }

    private void CommitDshConfig(string provider, Dictionary<string, LlmProviderConfig> edited)
    {
        if (config == null) return;
        if (config.dshProviders == null) config.dshProviders = new Dictionary<string, LlmProviderConfig>();
        if (edited != null)
        {
            foreach (var kv in edited)
            {
                string id = kv.Key ?? "";
                if (!LlmProviderConfig.IsKnown(id) || kv.Value == null) continue;
                string url, mdl;
                LlmProviderConfig.Defaults(id, out url, out mdl);
                config.dshProviders[id] = new LlmProviderConfig
                {
                    apiKey = (kv.Value.apiKey ?? "").Trim(),
                    model = string.IsNullOrEmpty(kv.Value.model) ? mdl : kv.Value.model.Trim(),
                    baseUrl = string.IsNullOrEmpty(kv.Value.baseUrl) ? url : kv.Value.baseUrl.Trim().TrimEnd('/')
                };
            }
        }
        string oldProvider = config.DshProvider;
        config.dshProvider = LlmProviderConfig.IsKnown(provider) ? provider : "deepseek";
        // DeepSeek 官方适配器仍读 dshApiKey / dshModel（微信 sidecar 与旧配置也依赖它们），保持同步。
        LlmProviderConfig ds;
        if (config.dshProviders.TryGetValue("deepseek", out ds) && ds != null)
        {
            config.dshApiKey = (ds.apiKey ?? "").Trim();
            config.dshModel = string.IsNullOrEmpty(ds.model) ? "deepseek-flash" : ds.model.Trim();
        }
        // A resumed DSH session is bound to its previous adapter/provider; switching provider
        // starts a fresh DSH session (pet-side chat history stays intact).
        bool providerChanged = oldProvider != config.dshProvider;
        if (providerChanged && config.harness != null) config.harness.sessionId = "";
        CommitLive(true);
        if (chat != null && !chat.IsStreaming) chat.ApplyConfig(config);
        Notify("DSH 配置已更新（" + LlmProviderConfig.DisplayName(config.dshProvider) + "），已立即生效" +
               (providerChanged ? "；已切换服务商，下次对话将新建 DSH 会话" : ""));
    }

    private void CommitDshTools(bool enabled, string pythonPath, List<ToolRegistry.ToolState> states)
    {
        if (config == null) return;
        if (config.harness == null) config.harness = new HarnessConfig();
        config.harness.toolsEnabled = enabled;
        config.harness.pythonPath = pythonPath ?? "";
        if (config.tools == null) config.tools = new ToolsConfig();
        config.tools.states = states != null ? states : new List<ToolRegistry.ToolState>();
        CommitLive(true);
        if (chat != null && !chat.IsStreaming) chat.ApplyConfig(config);
        Notify("工具配置已更新，已立即生效");
    }

    private void CycleMode()
    {
        if (config == null) return;
        if (config.interaction == null) config.interaction = new InteractionConfig();
        if (!config.BrainEnabled)
        {
            Notify("智能体模式需要先在「AI模式配置」里启用 DSH 智能体");
            return;
        }
        bool toAgent = config.interaction.mode != "agent";
        config.interaction.mode = toAgent ? "agent" : "chat";
        CommitLive(true);
        if (chat != null) chat.SetMode(toAgent ? InteractionMode.Agent : InteractionMode.Chat);
        if (modeLabel != null) modeLabel.text = ModeLabel(config);
        Notify(toAgent ? "已切到智能体模式" : "已切到闲聊模式");
    }

    private static string TtsLabel(PetConfig cfg)
    {
        string p = cfg != null && cfg.tts != null ? cfg.tts.provider : "volcengine";
        if (p == "volcengine") return "云端 (火山)";
        if (p == "local-voxd") return "本地 TTS";
        if (p == "off") return "云端 (火山)"; // legacy config normalized on load
        return "DeepSeek";
    }

    private static string AsrLabel(PetConfig cfg)
    {
        string p = cfg != null && cfg.asr != null ? cfg.asr.provider : "volcengine";
        if (!string.IsNullOrEmpty(p) && p != "volcengine") return "本地 whisper";
        return string.IsNullOrEmpty(cfg.AsrApiKey) ? "云端 2.0（未填 Key）" : "云端 2.0";
    }

    private static string MicLabel(PetConfig cfg)
    {
        var devices = Microphone.devices;
        if (devices == null || devices.Length == 0) return "未检测到麦克风";
        string want = cfg != null ? cfg.micDevice : "";
        string name = string.IsNullOrEmpty(want) ? devices[0] : want;
        if (name.Length > 15) name = name.Substring(0, 15) + "…";
        return name;
    }

    /// <summary>Cycles the capture device: wrong-mic input is a classic "it mis-hears me".</summary>
    private void CycleMic()
    {
        var devices = Microphone.devices;
        if (devices == null || devices.Length == 0)
        {
            Notify("没有检测到麦克风");
            return;
        }
        int idx = Array.IndexOf(devices, config.micDevice ?? "");
        idx = (idx + 1) % devices.Length;
        config.micDevice = devices[idx];
        CommitLive(true);
        if (micLabel != null) micLabel.text = MicLabel(config);
        Notify("麦克风已切到：" + devices[idx]);
    }

    private void RefreshAsrDiag()
    {
        if (asrDiagLabel == null) return;
        string s = AsrStatusProvider != null ? AsrStatusProvider() : "";
        if (string.IsNullOrEmpty(s))
        {
            asrDiagLabel.text = "还没有记录";
            asrDiagLabel.color = PetUIFactory.TextFaint;
            return;
        }
        asrDiagLabel.text = s;
        if (s.StartsWith("火山")) asrDiagLabel.color = PetUIFactory.Ok;
        else if (s.StartsWith("本地")) asrDiagLabel.color = PetUIFactory.TextMain;
        else asrDiagLabel.color = PetUIFactory.Danger;
    }

    /// <summary>Opens the folder with last_asr.wav + asr-history.jsonl for offline inspection.</summary>
    /// <summary>
    /// Sends the last recorded clip to the cloud again. The transcript on screen may have come
    /// from whisper (silent fallback), so re-running the exact same audio through 火山 is the
    /// only way to tell "the cloud is inaccurate" from "the cloud never ran".
    /// </summary>
    private void RetryCloud()
    {
        if (AsrRetryProvider == null)
        {
            Notify("语音组件还没就绪");
            return;
        }
        if (asrDiagLabel != null)
        {
            asrDiagLabel.text = "正在用火山重测上一句…";
            asrDiagLabel.color = PetUIFactory.Accent;
        }
        AsrRetryProvider(msg =>
        {
            Notify(msg);
            if (asrDiagLabel != null)
            {
                asrDiagLabel.text = msg;
                asrDiagLabel.color = msg.StartsWith("云端：") ? PetUIFactory.Ok : PetUIFactory.Danger;
            }
        });
    }

    private void OpenVoiceLogs()
    {
        try
        {
            string dir = VoiceTranscriber.LogDir;
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start("explorer.exe", "\"" + dir.Replace('/', '\\') + "\"");
            Notify("日志目录：voice-logs");
        }
        catch (Exception e)
        {
            Notify("打不开日志目录：" + e.Message);
        }
    }

    /// <summary>
    /// Flip between cloud recognition and the offline CLI. Nothing else has to change: the
    /// transcriber re-reads the config on every hotkey press.
    /// </summary>
    private void CycleAsr()
    {
        if (config.asr == null) config.asr = new AsrConfig();
        string p = string.IsNullOrEmpty(config.asr.provider) ? "volcengine" : config.asr.provider;
        string next = p == "volcengine" ? "whisper" : "volcengine";
        config.asr.provider = next;
        // Adopt the field the user typed before the switch so it is not lost.
        if (asrApiField != null) config.asr.apiKey = asrApiField.text.Trim();
        CommitLive(true);
        if (asrLabel != null) asrLabel.text = AsrLabel(config);
        Notify(next == "whisper"
            ? "语音识别已切到本地 whisper（离线，中文准确度一般）"
            : "语音识别已切到火山云端（失败会自动回退本地）");
    }

    private void OnTtsToggle(bool on)
    {
        if (config == null) return;
        if (config.tts == null) config.tts = new TTSConfig();
        // Preserve whatever the user typed in the currently visible engine row before hiding it.
        SaveTtsFields(string.IsNullOrEmpty(config.tts.provider) || config.tts.provider == "off"
            ? "volcengine" : config.tts.provider);
        config.tts.enabled = on;
        CommitLive(true);
        RefreshTtsFields();
        Notify(on ? "语音输出已开启" : "语音输出已关闭");
    }

    private void CycleTtsProvider()
    {
        if (config.tts == null) config.tts = new TTSConfig();
        string p = string.IsNullOrEmpty(config.tts.provider) || config.tts.provider == "off"
            ? "volcengine" : config.tts.provider;
        string next = p == "volcengine" ? "deepseek"
            : (p == "deepseek" ? "local-voxd" : "volcengine");
        // Keep the values of the engine we are leaving before re-labelling the rows.
        SaveTtsFields(p);
        config.tts.provider = next;
        CommitLive(true);
        RefreshTtsFields();
    }

    // ---- 远程聊天（微信） ------------------------------------------------

    private void OnAutoStartToggle(bool on)
    {
        if (config == null) return;
        if (!PetAutoStart.Apply(on))
        {
            config.autoStart = !on;
            if (autoStartToggle != null) autoStartToggle.Set(!on, false);
            Notify(on ? "开机自启动设置失败：无法写入启动项" : "关闭开机自启动失败");
            return;
        }
        config.autoStart = on;
        CommitLive(true);
        Notify(on ? "已开启开机自启动，下次登录 Windows 自动启动" : "已关闭开机自启动");
    }

    private void OnWeChatToggle(bool on)
    {
        if (config == null) return;
        if (on && !config.BrainEnabled)
        {
            if (wechatToggle != null) wechatToggle.Set(false, false);
            Notify("请先在「AI模式配置」中启用 DSH 智能体，再开启微信远程聊天");
            RefreshWeChatState();
            return;
        }
        if (config.wechat == null) config.wechat = new WeChatConfig();
        config.wechat.enabled = on;
        config.Normalize();
        CommitLive(true);
        // 已绑定过微信的用户再次开关不需要重新扫码：后台自动复用已保存的账号重连。
        bool bound = PetWeChatHost.HasStoredBinding() ||
                     (PetWeChatHost.Instance != null && PetWeChatHost.Instance.IsBound);
        RefreshWeChatState();
        if (on)
        {
            if (bound)
            {
                Notify("已开启远程聊天（微信），正在恢复连接…");
            }
            else
            {
                Notify("已开启远程聊天（微信），请用微信扫描二维码绑定");
                OpenWeChatBind();
            }
        }
        else
        {
            if (wechatPanel != null) wechatPanel.Close();
            Notify("已关闭远程聊天（微信）");
        }
    }

    private void OpenWeChatBind()
    {
        if (config == null || !config.BrainEnabled)
        {
            Notify("请先在「AI模式配置」中启用 DSH 智能体");
            return;
        }
        if (config.wechat == null || !config.wechat.enabled)
        {
            Notify("请先开启「远程聊天（微信）」");
            return;
        }
        if (wechatPanel == null) { Notify("微信绑定面板未就绪"); return; }
        if (PetWeChatHost.Instance != null)
        {
            // 未绑定账号时 sidecar 是按需启动的：进入绑定流程才拉起，并在 Ready 后自动开始扫码。
            PetWeChatHost.Instance.EnsureStartedForBinding();
            Notify("正在准备微信服务，稍等片刻会出现二维码…");
        }
        if (PetWeChatMirror.Instance != null) PetWeChatMirror.Instance.ApplyConfig(config);
        wechatPanel.Open();
    }

    private void RefreshWeChatState()
    {
        // 微信远程聊天依赖 DSH 智能体大脑：大脑为「无」时开关和绑定按钮都置灰，
        // 状态标签提示原因；只有在启用 DSH 后才能打开。
        bool dshOn = config != null && config.BrainEnabled;
        if (wechatToggle != null)
        {
            wechatToggle.SetInteractable(dshOn);
            wechatToggle.Set(dshOn && config.wechat != null && config.wechat.enabled, false);
        }
        if (wechatBindBtn != null)
        {
            wechatBindBtn.interactable = dshOn;
            var cg = wechatBindBtn.GetComponent<CanvasGroup>();
            if (cg == null) cg = wechatBindBtn.gameObject.AddComponent<CanvasGroup>();
            cg.alpha = dshOn ? 1f : 0.42f;
        }
        if (wechatStateLabel == null) return;
        if (!dshOn)
        {
            wechatStateLabel.text = "需先将AI模式配置设为 DSH 智能体";
            wechatStateLabel.color = PetUIFactory.TextFaint;
            return;
        }
        bool enabled = config != null && config.wechat != null && config.wechat.enabled;
        if (!enabled)
        {
            wechatStateLabel.text = "未启用";
            wechatStateLabel.color = PetUIFactory.TextFaint;
            return;
        }
        var host = PetWeChatHost.Instance;
        if (host == null)
        {
            wechatStateLabel.text = "已启用";
            wechatStateLabel.color = PetUIFactory.TextMain;
            return;
        }
        wechatStateLabel.text = host.DescribeState();
        bool connected = host.BotConnected || host.ProvisionStatus == "connected";
        wechatStateLabel.color = connected ? PetUIFactory.Ok
            : (host.Phase == WeChatHostPhase.Error ? PetUIFactory.Danger : PetUIFactory.TextMain);
    }

    private void TestTts()
    {
        if (config.tts == null || !config.tts.enabled) return;
        SaveTtsFields(config.tts.provider);
        config.Save();
        var player = FindObjectOfType<PetVoicePlayer>();
        if (player == null) return;
        player.Configure(config);
        // Audition with an emotional line so the effect of 情感语气/语速 is immediately audible.
        player.SetMood("happy", 0.85f);
        player.Speak("你好呀，我是 Starry，今天也要开开心心的呀！");
        Notify("正在试听（失败会在对话面板显示原因）");
    }

    /// <summary>Write the three rows back into the fields belonging to the given provider.</summary>
    private void SaveTtsFields(string provider)
    {
        if (config.tts == null) config.tts = new TTSConfig();
        string a = ttsFieldA != null ? ttsFieldA.text.Trim() : "";
        string b = ttsFieldB != null ? ttsFieldB.text.Trim() : "";
        string c = ttsFieldC != null ? ttsFieldC.text.Trim() : "";
        if (provider == "volcengine")
        {
            config.tts.cloudAppId = a;
            config.tts.cloudAccessKey = b;
            config.tts.cloudVoice = c;
        }
        else if (provider == "deepseek")
        {
            config.tts.apiKey = a;
            config.tts.voice = string.IsNullOrEmpty(b) ? "stella" : b;
            config.tts.baseUrl = c;
        }
        else if (provider == "local-voxd")
        {
            config.tts.localBaseUrl = string.IsNullOrEmpty(c) ? "http://127.0.0.1:8765" : c;
        }
    }

    private bool liveSavePending;
    private float liveSaveDueAt;

    /// <summary>
    /// Make every edit in the settings card take effect immediately, without waiting for
    /// 保存设置. Re-applies the runtime consumers that cache config values and marks the config
    /// dirty for an atomic save (debounced so dragging a slider doesn't rewrite the file every
    /// frame). The 保存设置 button stays available as an explicit full apply / confirmation.
    /// </summary>
    private void CommitLive(bool immediate = false, bool applyConsumers = true)
    {
        if (config == null) return;
        // Keep the chat controller on this exact instance so live field edits are visible to
        // the next turn without reconstructing the backends.
        if (chat != null && !ReferenceEquals(chat.config, config)) chat.config = config;
        PetRagdollSettings.Apply(config.devRagdoll);
        if (applyConsumers)
        {
            PetAudio.Apply(config);
            var player = FindObjectOfType<PetVoicePlayer>();
            if (player != null) player.Configure(config);
            var emotionPlayer = FindObjectOfType<EmotionMotionPlayer>();
            if (emotionPlayer != null)
            {
                emotionPlayer.Configure(config.interaction == null || config.interaction.emotionMotion,
                    config.interaction != null ? config.interaction.emotionMotionMaxSeconds : 0f);
                emotionPlayer.SetLibrary(config.motionLibrary);
            }
            if (OnApplied != null) OnApplied.Invoke(config);
        }

        liveSavePending = true;
        liveSaveDueAt = Time.unscaledTime + (immediate ? 0f : 0.25f);
        if (immediate) FlushLiveSave();
    }

    private void FlushLiveSave()
    {
        if (!liveSavePending || config == null) return;
        liveSavePending = false;
        config.Save();
    }

    private void Apply()
    {
        FlushLiveSave();
        // 对话 API 的服务商/模型/Key/地址已收进 PetApiConfigEditor，由弹窗自己保存并镜像
        // 顶层字段；这里只处理主面板上的全局行为开关。
        if (deepThinkingToggle != null) config.deepThinking = deepThinkingToggle.isOn;
        if (config.interaction == null) config.interaction = new InteractionConfig();
        if (handTrackingToggle != null) config.interaction.handTracking = handTrackingToggle.isOn;
        if (config.devRagdoll == null) config.devRagdoll = new RagdollConfig();
        PetRagdollSettings.Apply(config.devRagdoll);
        // brain 字段是大脑选择的唯一来源；同步旧 harness 标记并归一后端顺序。
        if (config.harness == null) config.harness = new HarnessConfig();
        config.harness.enabled = config.BrainEnabled;
        config.Normalize();
        // The prompt editor already committed into the config; an empty one would leave the
        // model with no persona at all, so fall back to the shipped one here too.
        if (string.IsNullOrWhiteSpace(config.systemPrompt))
            config.systemPrompt = PetConfig.DefaultSystemPrompt;
        else
            config.systemPrompt = config.systemPrompt.Trim();
        RefreshPromptSummary();
        if (config.interaction == null) config.interaction = new InteractionConfig();
        if (config.tts == null) config.tts = new TTSConfig();
        if (config.asr == null) config.asr = new AsrConfig();
        SaveTtsFields(config.tts.provider);
        if (asrApiField != null) config.asr.apiKey = asrApiField.text.Trim();
        // 浮层里的输入��即使没失焦也一并写回（兜底；平时每项改动已经即时生效）。
        if (speakUpEditor != null) speakUpEditor.CommitFields();
        config.Save();

        PetAudio.Apply(config);
        if (chat != null) chat.ApplyConfig(config);
        var player = FindObjectOfType<PetVoicePlayer>();
        if (player != null) player.Configure(config);
        var emotionPlayer = FindObjectOfType<EmotionMotionPlayer>();
        if (emotionPlayer != null)
        {
            emotionPlayer.Configure(config.interaction.emotionMotion, config.interaction.emotionMotionMaxSeconds);
            emotionPlayer.SetLibrary(config.motionLibrary);
        }
        if (OnApplied != null) OnApplied.Invoke(config);
        PetAudio.Success();
        Notify("设置已保存");
    }

    private void MinimizeToTray()
    {
        // Leave the card open: coming back from the tray should resume where the user left off.
        // Hiding is handled on the native window, so the pet also stops intercepting clicks.
        PetVisibility.SetVisible(false);
    }

    private void Quit()
    {
        // Plays the one-shot farewell motion when the pet is standing on the desktop, then quits.
        PetExitPlayer.RequestQuit();
    }
}
