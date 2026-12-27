using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Conversation state machine and the single chat entry point. Owns the current conversation,
/// routes sends through the pluggable HarnessRegistry (DSH -> Local fallback), and streams
/// normalized HarnessEvents into the existing panel events. UI code keeps its old event surface.
/// </summary>
public class ChatController : MonoBehaviour
{
    public PetConfig config;

    public event Action<Conversation> OnConversationChanged; // new/loaded/deleted
    public event Action<ChatMessage> OnMessageAdded;         // user or empty assistant
    public event Action<string> OnAssistantDelta;            // streamed chunk
    public event Action<string> OnError;

    // Presentation hooks (F5 emotion, F9 TTS+lip sync). Kept separate from chat text so the panel
    // stays backend-agnostic; PetEmotionRouter / PetVoicePlayer subscribe.
    public event Action<string, float> OnMood;               // mood, intensity
    public event Action<string> OnSpokenText;                // final clean text to speak (TTS)
    public event Action<string, Dictionary<string, string>> OnAction; // play_motion / open_url ...
    public event Action<HarnessStatus> OnBackendStatus;
    /// <summary>User-facing toast from the backend registry, e.g. "已切换到本地大模型…" (title, message).</summary>
    public event Action<string, string> OnBackendNotice;
    /// <summary>Normalized in-turn process entries (reasoning / tool calls / errors / status).</summary>
    public event Action<HarnessTraceEvent> OnTrace;
    /// <summary>
    /// A proactive turn finished: the pet started a conversation on her own (主动搭话).
    /// The reply does NOT go into the current conversation — it is recorded in the current
    /// WeChat conversation (and pushed to the user's WeChat chat), so an unprompted remark
    /// never pollutes the local chat the user is having.
    /// </summary>
    public event Action<string> OnProactiveReply;
    /// <summary>
    /// 主动搭话这一轮失败了（后端不可用 / 超时 / 没有正文）。和 <see cref="OnProactiveReply"/>
    /// 分开，因为它不是"她说了一句话"，而是"这一轮没能说出口"。
    /// </summary>
    public event Action<string> OnProactiveError;

    private LLMClient client;
    private HarnessRegistry registry;
    private LocalBackend localBackend;
    private DshBackend dshBackend;
    private ChatMessage pendingAssistant;
    private string accumulated;
    private bool turnStreaming;
    // True from the moment a turn is dispatched until the answer text starts arriving (or the
    // turn ends): AI 思考 / 调用工具阶段. Drives the looping thinking motion in EmotionMotionPlayer.
    private bool awaitingAnswer;
    // True while a 主动搭话 turn is in flight: its traces / errors must not touch the
    // conversation the user is currently looking at.
    private bool proactiveTurn;
    // Bounds for the persisted process card so a runaway tool loop cannot bloat chats.json.
    private const int MaxTraceEntries = 60;
    private const int MaxTraceTitleChars = 120;
    private const int MaxReasoningChars = 2000;
    private const int MaxTraceDetailChars = 1600;
    // Context compression: only kicks in when the estimated context passes the configured
    // threshold (default 300K tokens). Older turns become a deterministic extractive summary;
    // no extra model call and no change to the visible chat history.
    private const int SingleMessageChars = 20000;
    private const int SummaryMaxChars = 2500;
    private const int RecentBudgetDivisor = 2;        // recent turns get ~half the token budget
    // memory/memories.jsonl revision baked into the current persona/backends. When a tool call or
    // the settings editor changed it, the next new conversation rebuilds so the fresh session
    // starts with the updated long-term memory (DSH caches the persona at runtime start).
    private long builtMemoryRevision;
    private long builtSkillsRevision;
    private void RefreshPersonaIfMemoryChanged()
    {
        bool memoryChanged = PetMemoryStore.Revision != builtMemoryRevision;
        PetSkillStore.Configure(config);
        bool skillsChanged = PetSkillStore.Revision != builtSkillsRevision;
        if (!memoryChanged && !skillsChanged) return;
        Debug.Log("[Persona] " + (memoryChanged ? "long-term memory" : "") +
                  (memoryChanged && skillsChanged ? " + " : "") +
                  (skillsChanged ? "skills" : "") +
                  " changed; rebuilding persona for the next conversation");
        ApplyConfig(config);
    }
    /// <summary>
    /// Seconds of complete silence after which a live turn is abandoned. A DSH tool loop can
    /// wedge (runtime alive but no event ever arrives) and the old code waited forever, leaving
    /// the bubble on "…" and the send button dead — the "卡住之后就没有回复了" symptom.
    /// </summary>
    private const float TurnStallSeconds = 120f;
    private float lastTurnActivity;

    /// <summary>Debug / self-test mode: replies are produced locally and no network request is made.</summary>
    [System.NonSerialized] public bool offlineMode;
    private bool mockStreaming;

    public Conversation Current { get; private set; }
    public bool IsStreaming { get { return mockStreaming || turnStreaming || (client != null && client.IsBusy); } }

    /// <summary>
    /// True while a turn is waiting for the answer to start: the model is thinking / calling
    /// tools and no reply text has been produced yet. The pet loops its "thinking" motion list
    /// for exactly this window.
    /// </summary>
    public bool IsAwaitingAnswer { get { return awaitingAnswer; } }

    private void SetAwaitingAnswer(bool on)
    {
        if (awaitingAnswer == on) return;
        awaitingAnswer = on;
    }

    /// <summary>
    /// Unix ms of the last message the **user** sent. 主动搭话 uses it to judge how long
    /// she has been left alone (近/远时机因子). 0 = the user has never spoken.
    /// </summary>
    public long LastUserMessageAtMs { get; private set; }

    /// <summary>Interaction mode (chat = single fast turn, agent = full tool loop).</summary>
    public InteractionMode Mode { get; private set; }

    public string ActiveBackendId { get { return registry != null && registry.Current != null ? registry.Current.Id : "none"; } }
    public HarnessCapability ActiveCapabilities { get { return registry != null ? registry.CurrentCapabilities : HarnessCapability.None; } }

    void Awake()
    {
        config = PetConfig.Load();
        // Conversation archive folder (chats.json): move the legacy root file into the configured
        // folder once and make it active before any store read.
        PetChatArchive.Prepare(config);
        // One-off: move generated files out of memory/ into the output dir and rewrite their
        // references before any persona/session is built. Idempotent on later launches.
        PetOutputPaths.Ensure(PetOutputPaths.ResolveDir(config));
        PetOutputPaths.MigrateLegacy(config);
        offlineMode = PetLaunchArgs.Has("-offline-llm");
        Mode = ResolveMode(config);

        // LLMClient is still the transport for LocalBackend; keep the component for compatibility.
        client = GetComponent<LLMClient>();
        if (client == null) client = gameObject.AddComponent<LLMClient>();

        localBackend = new LocalBackend(client);
        dshBackend = gameObject.AddComponent<DshBackend>();

        // The DSH runtime is downloaded on demand (PetDshRuntimeInstaller): once it lands, rebuild
        // the backends so a DSH brain that booted in Local-fallback mode switches to the agent.
        PetDshRuntimeInstaller.Instance.Installed += OnDshRuntimeInstalled;

        registry = new HarnessRegistry();
        if (config.harness != null && config.harness.backendOrder != null)
            registry.SetOrder(config.harness.backendOrder);
        registry.Register(localBackend);
        registry.Register(dshBackend);
        var ctx = BuildContext();
        registry.Initialize(ctx, HandleHarnessEvent);

        // 恢复上次选中的会话（包括微信镜像会话）；找不到时退回最近一条可写会话。
        PetSkillStore.Configure(config);
        var saved = ChatStore.Find(config.lastConversationId);
        if (saved == null)
        {
            var all = ChatStore.List();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null) { saved = all[i]; break; }
            }
        }
        Current = saved ?? ChatStore.Create();
        if (saved != null && config.lastConversationId != saved.id)
        {
            config.lastConversationId = saved.id;
            config.Save();
        }
    }

    private HarnessContext BuildContext()
    {
        // Load the shared tool enable/install state once for every backend (single source of truth).
        ToolRegistry.Configure(config.tools != null ? config.tools.states : null);
        PetSkillStore.Configure(config);
        bool skillsOn = config.skills != null && config.skills.enabled;

        // Append a short tool-usage coda to the persona so models actually call set_emotion.
        // Kept out of the user's saved systemPrompt so editing 性格设定 never disturbs it.
        // NOTE: use ToolRegistry.IsActive (default-enabled when no state row exists) — the old
        // check required an explicit "set_emotion" row in config.tools.states, which most configs
        // never have, so the coda was silently skipped and every reply stayed mood=neutral.
        string persona = config.systemPrompt;
        if (!string.IsNullOrEmpty(persona) && ToolRegistry.IsActive("set_emotion"))
        {
            persona += "\n\n你可以调用 set_emotion 工具来表达当下的情绪（happy 开心 / sad 难过 / surprised 惊讶 / " +
                       "angry 生气 / thinking 思考 / neutral 平静），情绪明显时调用一次并给出 0~1 的强度。";
        }
        // DSH's bridge parses and strips an inline [mood:xxx|0.8] tag (tool calls are skipped by
        // the model surprisingly often). Requiring the tag on every reply gives the expression /
        // motion / TTS layers a reliable emotion signal without an extra tool round-trip.
        if (!string.IsNullOrEmpty(persona) && config.BrainEnabled)
        {
            persona += "\n\n【情绪标记】每次回复正文的最开头都必须先写一个情绪标记，格式 [mood:情绪|强度]，" +
                       "例如 [mood:happy|0.8]、[mood:sad|0.6]、[mood:surprised|0.7]、[mood:angry|0.5]、" +
                       "[mood:thinking|0.5]、[mood:neutral|0.3]。情绪只能是 happy/sad/angry/surprised/thinking/neutral，" +
                       "强度 0~1。这个标记会被系统自动移除、用户看不到，但它决定桌宠的表情、动作和语音语气，" +
                       "所以每一轮都要写，并且贴合正文的真实情绪。";
        }
        // P0: replies are read aloud by TTS — coach spoken-style wording and keep URLs out of speech.
        bool ttsOn = config.tts != null && config.tts.enabled &&
                     !string.IsNullOrEmpty(config.tts.provider) && config.tts.provider != "off";
        if (!string.IsNullOrEmpty(persona) && ttsOn)
        {
            persona += "\n\n你的回复会被朗读出来：要像真人发语音一样口语化、有情绪起伏，多用短句、语气词" +
                       "（呀、诶、嘿嘿、唔……）和感叹号、问号、省略号来表达语气，别像念稿子；不要输出网址或 Markdown 链接，" +
                       "提到网页时只说名称。";
        }

        // 大脑选择以 config.brain 为准：none = 只用大模型 API 做普通对话，不启用 DSH。
        bool brainOn = config.BrainEnabled;
        var active = config.ActiveProviderConfig;
        if (registry != null)
            registry.SetOrder(brainOn
                ? new List<string> { "dsh", "local" }
                : new List<string> { "local" });
        // Long-term memory (memory/memories.jsonl): injected into the persona so every new session
        // starts with it; the remember_memory / recall_memory tools let the model append/search.
        if (ToolRegistry.IsActive("remember_memory"))
            persona += PetMemoryStore.RememberToolHint;
        persona += PetMemoryStore.PromptBlock();
        // Tell the model where generated files belong so it stops writing them into memory/.
        persona += PetOutputPaths.Hint(config);
        // Skills: DSH reads the skill root natively (starry-skills.patch.yml); local-API mode
        // needs the catalog + save hint injected into the persona instead.
        if (skillsOn)
        {
            bool dshReady = brainOn &&
                PetDshRuntime.FindRuntime(PetDshRuntime.ResolveDir(config.harness.dshRuntimeDir)) != null;
            if (!dshReady && config.skills.injectCatalog) persona += PetSkillPrompt.CatalogBlock();
            if (ToolRegistry.IsActive("save_skill")) persona += PetSkillPrompt.SaveSkillHint;
        }
        builtMemoryRevision = PetMemoryStore.Revision;
        builtSkillsRevision = PetSkillStore.Revision;
        // DSH 大脑凭据：DeepSeek 走官方适配器（沿用 dshApiKey/dshModel，留空回退主 Key）；
        // 其他厂商走 llm-pi-ai 路由，只用该厂商自己的 Key/地址/模型，绝不借用别的厂商凭据。
        string dshProvider = config.DshProvider;
        bool dshOfficial = dshProvider == "deepseek";
        var dshProviderCfg = config.ActiveDshProviderConfig;
        string dshKey = dshOfficial
            ? (string.IsNullOrEmpty(config.dshApiKey) ? active.apiKey : config.dshApiKey)
            : (dshProviderCfg != null ? (dshProviderCfg.apiKey ?? "") : "");
        string dshBaseUrl = dshOfficial ? "" : (dshProviderCfg != null ? (dshProviderCfg.baseUrl ?? "") : "");
        string dshModel = dshProviderCfg != null ? (dshProviderCfg.model ?? "") : "";
        if (string.IsNullOrEmpty(dshModel))
        {
            string _, defModel;
            LlmProviderConfig.Defaults(dshProvider, out _, out defModel);
            dshModel = dshOfficial ? "deepseek-flash" : defModel;
        }
        return new HarnessContext
        {
            ApiKey = active.apiKey,
            BaseUrl = string.IsNullOrEmpty(active.baseUrl) ? config.baseUrl : active.baseUrl,
            Model = string.IsNullOrEmpty(active.model) ? config.model : active.model,
            Provider = config.llmProvider,
            // DSH 大脑用独立凭据，与当前大模型厂商彻底解耦。
            DshApiKey = dshKey,
            DshModel = dshModel,
            DshProvider = dshProvider,
            DshBaseUrl = dshBaseUrl,
            SystemPrompt = persona,
            DeepThinking = config.deepThinking,
            DshRuntimeDir = config.harness.dshRuntimeDir,
            DshHomeDir = string.IsNullOrEmpty(config.harness.dshHomeDir)
                ? Path.Combine(Application.persistentDataPath, "dsh-home")
                : config.harness.dshHomeDir,
            DshSessionId = config.harness.sessionId,
            PermissionMode = string.IsNullOrEmpty(config.harness.permissionMode)
                ? "danger-full-access" : config.harness.permissionMode,
            ApprovalRequests = config.harness.approvalRequests,
            ToolsEnabled = config.harness.toolsEnabled,
            DshLazyStart = config.harness.lazyStart,
            DshIdleStopMinutes = config.harness.idleStopMinutes,
            SkillsEnabled = skillsOn,
            SkillsRoot = PetSkillStore.RootDir,
            SkillsDisabled = PetSkillStore.DisabledNames(),
            PythonPath = config.harness.pythonPath,
            SaveSessionId = id =>
            {
                if (config.harness.sessionId != id) { config.harness.sessionId = id; config.Save(); }
            },
            Notify = (title, msg) => OnBackendNotice?.Invoke(title, msg)
        };
    }

    void OnDestroy()
    {
        if (registry != null) registry.Shutdown();
        if (PetDshRuntimeInstaller.hasInstance) PetDshRuntimeInstaller.Instance.Installed -= OnDshRuntimeInstalled;
    }

    private void OnDshRuntimeInstalled()
    {
        if (config == null || !config.BrainEnabled) return;
        Debug.Log("[Chat] DSH runtime installed; re-applying config to activate the DSH backend.");
        ApplyConfig(config);
    }

    void OnApplicationQuit()
    {
        if (registry != null) registry.Shutdown();
    }

    public void ApplyConfig(PetConfig cfg)
    {
        config = cfg;
        // The backends are about to be rebuilt: an in-flight proactive turn dies with them.
        // (Only for the proactive case — a normal user turn keeps its existing behaviour.)
        if (proactiveTurn)
        {
            proactiveTurn = false;
            turnStreaming = false;
        }
        // Rebuilding the backends drops any in-flight turn, so the thinking phase is over too.
        SetAwaitingAnswer(false);
        // Stored interaction.mode is the user's preference; without the DSH brain agent tools
        // are unavailable so the effective mode degrades to Chat without overwriting that
        // preference (switching the brain back on restores Agent automatically).
        Mode = ResolveMode(cfg);
        // Re-initialize backends with fresh config (key / model / paths may have changed).
        // Reuse the same DshBackend component: AddComponent here would leave an orphan whose
        // Update keeps running after Shutdown disposed its transport.
        if (registry != null) registry.Shutdown();
        registry = new HarnessRegistry();
        // Backend order is decided in BuildContext() from config.brain (the single source of truth).
        localBackend = new LocalBackend(client);
        if (dshBackend == null) dshBackend = gameObject.AddComponent<DshBackend>();
        registry.Register(localBackend);
        registry.Register(dshBackend);
        registry.Initialize(BuildContext(), HandleHarnessEvent);
        Debug.Log("[Chat] config reapplied; backend=" + ActiveBackendId + " mode=" + Mode);
    }

    private static InteractionMode ResolveMode(PetConfig cfg)
    {
        bool agent = cfg != null && cfg.BrainEnabled &&
                     cfg.interaction != null && cfg.interaction.mode == "agent";
        return agent ? InteractionMode.Agent : InteractionMode.Chat;
    }

    public void SetMode(InteractionMode mode)
    {
        if (mode == InteractionMode.Agent && (config == null || !config.BrainEnabled))
            mode = InteractionMode.Chat;
        Mode = mode;
        if (config.interaction == null) config.interaction = new InteractionConfig();
        config.interaction.mode = mode == InteractionMode.Agent ? "agent" : "chat";
        config.Save();
        Debug.Log("[Chat] interaction mode = " + Mode);
    }

    // ---- unified event sink --------------------------------------------
    /// <summary>
    /// Single exit for process-card entries: persist the entry onto the in-flight assistant
    /// message (so it is saved into chats.json with the turn) and forward it to the live UI.
    /// Without persistence the card existed only in PetChatPanel's in-memory list and was lost
    /// as soon as another conversation was opened.
    /// </summary>
    private void EmitTrace(HarnessTraceEvent ev)
    {
        if (ev == null) return;
        if (proactiveTurn)
        {
            // 主动搭话这一轮的推理 / 工具轨迹属于「她自己那件事」，不能塞进用户正在看的
            // 对话过程卡片里（那会让当前聊天凭空多出一段不相干的日志）。
            Debug.Log("[Chat][proactive] " + ev.Title + " · " + ev.Detail);
            return;
        }
        RecordTrace(ev);
        OnTrace?.Invoke(ev);
    }

    private void RecordTrace(HarnessTraceEvent ev)
    {
        var target = pendingAssistant;
        if (target == null && Current != null && Current.messages != null && Current.messages.Count > 0)
        {
            // Late event after the turn closed (e.g. a delayed DSH frame): attach it to the last
            // assistant bubble instead of dropping it.
            var last = Current.messages[Current.messages.Count - 1];
            if (last != null && last.role == "assistant") target = last;
        }
        if (target == null) return;
        // "Status" rows are protocol bookkeeping (已提交 / 开始一步 / 正在处理); they are useful
        // live but only add size to chats.json, so they are never persisted.
        if (ev.Kind == HarnessTraceKind.Status) return;
        if (target.trace == null) target.trace = new List<ChatTraceEntry>();
        var list = target.trace;

        // Consecutive reasoning deltas are one entry (same rule the UI applies while streaming).
        if (ev.Kind == HarnessTraceKind.Reasoning && list.Count > 0 &&
            list[list.Count - 1].kind == "Reasoning")
        {
            string merged = (list[list.Count - 1].detail ?? "") + (ev.Detail ?? "");
            if (merged.Length > MaxReasoningChars) merged = merged.Substring(0, MaxReasoningChars);
            list[list.Count - 1].detail = merged;
            return;
        }
        if (list.Count >= MaxTraceEntries) return;

        string detail = ev.Detail ?? "";
        int max = ev.Kind == HarnessTraceKind.Reasoning ? MaxReasoningChars : MaxTraceDetailChars;
        if (detail.Length > max) detail = detail.Substring(0, max);
        string title = ev.Title ?? "";
        if (title.Length > MaxTraceTitleChars) title = title.Substring(0, MaxTraceTitleChars);
        list.Add(new ChatTraceEntry { kind = ev.Kind.ToString(), title = title, detail = detail });
    }

    private void HandleHarnessEvent(HarnessEvent ev)
    {
        // Any event at all means the backend is still working: feed the stall watchdog.
        if (turnStreaming) lastTurnActivity = Time.unscaledTime;

        var text = ev as TextDeltaEvent;
        if (text != null)
        {
            // Answer text has started: the thinking / tool-calling phase is over.
            SetAwaitingAnswer(false);
            HandleDelta(text.Text);
            return;
        }

        var status = ev as StatusChangedEvent;
        if (status != null)
        {
            if (status.Status == HarnessStatus.Thinking)
            {
                turnStreaming = true;
                SetAwaitingAnswer(true);
            }
            else SetAwaitingAnswer(false);
            // 主动搭话期间的 Idle / Error 不打扰用户：她是自己开口的，失败也不该弹气泡。
            if (!proactiveTurn) OnBackendStatus?.Invoke(status.Status);
            return;
        }

        // 主动搭话的回合结果：独立事件，绝不写进当前对话。
        var pdone = ev as ProactiveTurnDoneEvent;
        if (pdone != null)
        {
            proactiveTurn = false;
            turnStreaming = false;
            SetAwaitingAnswer(false);
            if (pdone.HasMood) OnMood?.Invoke(pdone.Mood, pdone.Intensity);
            OnProactiveReply?.Invoke(pdone.RawReply ?? "");
            return;
        }

        var done = ev as TurnDoneEvent;
        if (done != null)
        {
            // DSH delivers a whole assistant message (no deltas). Fill the bubble with clean text.
            if (!string.IsNullOrEmpty(done.RawReply) && pendingAssistant != null &&
                pendingAssistant.content.Length < done.RawReply.Length)
            {
                string delta = done.RawReply.Substring(pendingAssistant.content.Length);
                if (!string.IsNullOrEmpty(delta)) OnAssistantDelta?.Invoke(delta);
                pendingAssistant.content = done.RawReply;
            }
            // A completed turn is never in the thinking phase, whether or not it carried mood.
            SetAwaitingAnswer(false);
            if (done.HasMood) OnMood?.Invoke(done.Mood, done.Intensity);
            turnStreaming = false;
            HandleDone();
            // Speak the clean text (TTS subscribes; lip-sync follows audio timeline).
            if (!string.IsNullOrEmpty(done.RawReply)) OnSpokenText?.Invoke(done.RawReply);
            return;
        }

        var mood = ev as MoodEvent;
        if (mood != null) { OnMood?.Invoke(mood.Mood, mood.Intensity); return; }

        var trace = ev as HarnessTraceEvent;
        if (trace != null) { EmitTrace(trace); return; }

        var action = ev as ActionRequestedEvent;
        if (action != null) { OnAction?.Invoke(action.Name, action.Args); return; }

        var proactive = ev as ProactiveMessageEvent;
        if (proactive != null) { OnError?.Invoke(proactive.Text); return; }

        var unavailable = ev as BackendUnavailableEvent;
        if (unavailable != null)
        {
            SetAwaitingAnswer(false);
            if (proactiveTurn)
            {
                proactiveTurn = false;
                turnStreaming = false;
                Debug.LogWarning("[Chat][proactive] backend unavailable: " + unavailable.Reason);
                OnProactiveError?.Invoke("AI模式配置暂时用不了（" + unavailable.Reason + "），这一轮没能说出口");
                return;
            }
            // Registry handles degradation; only surface API-key issues to the user as a bubble,
            // but every backend switch is recorded in the collapsible process card.
            EmitTrace(new HarnessTraceEvent(HarnessTraceKind.Error, "后端不可用", unavailable.Reason));
            bool wasLive = turnStreaming;
            turnStreaming = false;
            if (unavailable.Reason == "missing_api_key")
            {
                HandleError("还没填 API Key，先到设置里填一下。");
            }
            else if (wasLive && pendingAssistant != null)
            {
                // The backend died mid-turn: close the "…" bubble instead of leaving the chat
                // looking like it is still waiting for a reply that will never arrive.
                HandleError("后端断开了（" + unavailable.Reason + "），这一轮没有回复。");
            }
            return;
        }

        var backendError = ev as BackendErrorEvent;
        if (backendError != null)
        {
            SetAwaitingAnswer(false);
            if (proactiveTurn)
            {
                proactiveTurn = false;
                turnStreaming = false;
                Debug.LogWarning("[Chat][proactive] turn failed: " + backendError.Message);
                OnProactiveError?.Invoke(backendError.Message);
                return;
            }
            // A real API/network failure: remove the empty assistant bubble and show the reason,
            // otherwise the user just sees the text stop with no explanation.
            EmitTrace(new HarnessTraceEvent(HarnessTraceKind.Error, "回复失败", backendError.Message));
            HandleError("回复失败：" + backendError.Message);
            turnStreaming = false;
        }
    }

    // ---- conversation lifecycle (unchanged public surface) -------------
    public void NewConversation()
    {
        if (IsStreaming) return;
        RefreshPersonaIfMemoryChanged();
        Current = ChatStore.Create();
        config.lastConversationId = Current.id;
        ResetAgentSession();
        config.Save();
        OnConversationChanged?.Invoke(Current);
    }

    /// <summary>
    /// The pet's chat list and the agent's own transcript are separate stores. DSH persists one
    /// resumable session (config.harness.sessionId) and used to resume it for every conversation,
    /// so a freshly created chat still "remembered" unrelated earlier chats. Clearing both the
    /// saved id and the live backend session is what actually starts from zero.
    /// </summary>
    private void ResetAgentSession()
    {
        if (config.harness != null) config.harness.sessionId = "";
        if (registry != null) registry.NewSession();
    }

    public void OpenConversation(string id)
    {
        if (IsStreaming) return;
        var conv = ChatStore.Find(id);
        if (conv == null) return;
        Current = conv;
        // 用户要求：选了哪条就记住哪条，包括微信镜像会话，重启后仍打开它。
        RememberCurrentConversation();
        OnConversationChanged?.Invoke(Current);
    }

    /// <summary>持久化当前打开的会话，供下次启动时恢复（聊天面板每次打开都会调用）。</summary>
    public void RememberCurrentConversation()
    {
        if (Current == null || config == null) return;
        if (config.lastConversationId == Current.id) return;
        config.lastConversationId = Current.id;
        config.Save();
    }

    /// <summary>Refresh the on-screen view when the mirror saw new messages for this conversation.</summary>
    public void RefreshMirrorConversation(Conversation conv)
    {
        if (conv == null || Current == null || Current.id != conv.id) return;
        Current = conv;
        OnConversationChanged?.Invoke(Current);
    }

    public void DeleteCurrent()
    {
        if (IsStreaming) return;
        RefreshPersonaIfMemoryChanged();
        ChatStore.Delete(Current != null ? Current.id : null);
        Current = ChatStore.Create();
        config.lastConversationId = "";
        ResetAgentSession();
        config.Save();
        OnConversationChanged?.Invoke(Current);
    }

    /// <summary>
    /// Rename from the history card. The chat card's header reads <c>Current.title</c>, so firing
    /// the change event here is what keeps the two in sync — no second code path in the UI.
    /// </summary>
    public void RenameConversation(string id, string title)
    {
        title = (title ?? "").Trim();
        if (string.IsNullOrEmpty(id) || title.Length == 0) return;
        if (title.Length > 24) title = title.Substring(0, 24) + "…";
        ChatStore.Rename(id, title);
        if (Current != null && Current.id == id)
        {
            Current.title = title;
            OnConversationChanged?.Invoke(Current);
        }
    }

    /// <summary>
    /// Delete any conversation from the history card. Deleting the open one goes through
    /// <see cref="DeleteCurrent"/> (it also has to mint a replacement and reset the agent
    /// session); deleting another one just drops it from the store.
    /// </summary>
    public void DeleteConversation(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (Current != null && Current.id == id) { DeleteCurrent(); return; }
        ChatStore.Delete(id);
    }

    public void Send(string text) { SendCore(text, null); }

    /// <summary>
    /// 当前停在只读会话（微信镜像 / 主动搭话记录）上时，用户还是要说话（语音热键或
    /// 直接在面板里输入）：不要弹"只读"报错，而是静默切回**最近的一条可写会话**
    /// （没有就新建一条），把这句话发到那里去。返回 true 表示发生了切换。
    /// </summary>
    public bool EnsureWritableConversation()
    {
        if (Current == null || !Current.IsMirror) return false;
        if (IsStreaming) return false;

        Conversation target = FindLatestWritable();   // 还没有任何可写会话就新建一条

        Current = target;
        config.lastConversationId = Current.id;
        config.Save();
        Debug.Log("[Chat] left read-only conversation, switched to " + Current.id +
                  " (" + (Current.title ?? "") + ")");
        OnConversationChanged?.Invoke(Current);
        return true;
    }

    private static Conversation FindLatestWritable()
    {
        var all = ChatStore.List();   // updatedAt 倒序
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (c == null || c.IsMirror) continue;
            return c;
        }
        return ChatStore.Create();   // 还没有任何可写会话：开一条新的
    }

    /// <summary>
    /// 技能面板点「使用」时跳到最近的一条可写会话（微信镜像/只读会话不算）。不打断正在进行的回合；
    /// 如果当前已经停在最近可写会话上则原地保留。
    /// </summary>
    public void OpenLatestWritableConversation()
    {
        if (IsStreaming) return;
        var target = FindLatestWritable();
        if (Current != null && Current.id == target.id) return;
        Current = target;
        config.lastConversationId = Current.id;
        config.Save();
        OnConversationChanged?.Invoke(Current);
    }

    /// <summary>
    /// Send a turn with an attachment: an image (PNG/JPEG/GIF/WebP, ≤16MB) goes to the model
    /// as a native image block, while a document (PDF / TXT / CSV / JSON / DOCX / XLSX / PPTX,
    /// ≤16MB) has its text extracted locally and appended to the turn as reference context.
    /// </summary>
    public void SendWithAttachment(string text, string attachmentPath)
    {
        if (!string.IsNullOrEmpty(attachmentPath) &&
            PetAttachment.Classify(attachmentPath) == PetAttachmentKind.Unsupported)
        {
            OnError?.Invoke(File.Exists(attachmentPath) ? PetAttachment.UnsupportedMessage() : "附件文件不存在或已被移动");
            return;
        }
        SendCore(text, attachmentPath);
    }

    /// <summary>Backward-compatible alias for image-only callers.</summary>
    public void SendWithImage(string text, string imagePath) { SendWithAttachment(text, imagePath); }

    private void SendCore(string text, string attachmentPath)
    {
        // An attachment-only turn has no caption but is still a valid question - only bail when
        // there is neither text nor any attachment to send.
        if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(attachmentPath)) return;
        if (IsStreaming) return;
        // 只读会话（微信 / 主动搭话）不能直接发：先静默切到最近的可写会话，再往下走。
        EnsureWritableConversation();

        if (!offlineMode && string.IsNullOrWhiteSpace(config.apiKey))
        {
            OnError?.Invoke("还没填 API Key，先到设置里填一下。");
            return;
        }

        // Classify the attachment before touching the conversation: documents are flattened to
        // text here (a scanned/empty PDF fails loudly instead of sending a contentless turn).
        PetAttachmentKind attachmentKind = PetAttachmentKind.Unsupported;
        string imagePath = null;
        string docBlock = null;
        if (!string.IsNullOrEmpty(attachmentPath))
        {
            attachmentKind = PetAttachment.Classify(attachmentPath);
            if (attachmentKind == PetAttachmentKind.Image)
            {
                imagePath = attachmentPath;
            }
            else if (attachmentKind == PetAttachmentKind.Document)
            {
                string docText, docError;
                if (!PetAttachment.TryExtractDocument(attachmentPath, out docText, out docError))
                {
                    OnError?.Invoke(docError ?? "附件无法读取");
                    return;
                }
                docBlock = PetAttachment.FormatForModel(attachmentPath, docText);
            }
            else
            {
                OnError?.Invoke(File.Exists(attachmentPath) ? PetAttachment.UnsupportedMessage() : "附件文件不存在或已被移动");
                return;
            }
        }

        // Rebuild the LLM transport history from the authoritative conversation BEFORE adding
        // this turn's placeholders. The old code never called SetHistory, so LLMClient kept only
        // assistant messages in its own buffer; on turn 2+ DeepSeek saw
        // [system, assistant, assistant..., user] and rejected it with HTTP 400
        // "an assistant message must follow a user message". Current.messages is the truth.
        SyncLlmHistory();

        string caption = text == null ? "" : text.Trim();
        // On-demand memory injection: the persisted bubble stays exactly what the user typed,
        // but the model sees a few relevant core/structured entries for this turn. The block is
        // explicitly marked as reference data, not instructions.
        string modelText = caption;
        if (ToolRegistry.IsActive("recall_memory"))
        {
            string recalled = PetMemoryStore.RecallBlock(caption, 4, 700);
            if (!string.IsNullOrEmpty(recalled)) modelText = caption + recalled;
        }
        // Local-API mode: every inline "/name" reference anywhere in the message loads that
        // skill's SKILL.md body into this turn (DSH reads the skills root natively via
        // dsh-tool-skill, so this is skipped when the DSH backend answers). Tokens that do not
        // name a real skill (e.g. "/usr/bin" paths) are ignored silently.
        string skillNotice = null;
        if (ActiveBackendId != "dsh" && config.skills != null && config.skills.enabled)
        {
            var tokens = PetSkillPrompt.ExtractSkillTokens(caption);
            if (tokens.Count > 0)
            {
                var loaded = new StringBuilder();
                var loadedNames = new List<string>();
                var skippedNames = new List<string>();
                foreach (string tokenName in tokens)
                {
                    var sk = PetSkillStore.Get(tokenName);
                    if (sk == null) continue;
                    if (!sk.IsActive)
                    {
                        if (!skippedNames.Contains(sk.Name)) skippedNames.Add(sk.Name);
                        continue;
                    }
                    if (loadedNames.Contains(sk.Name)) continue;
                    loadedNames.Add(sk.Name);
                    string body = PetSkillStore.ReadBody(sk, PetSkillStore.MaxBody);
                    loaded.Append(PetSkillPrompt.WrapSkillContent(sk, body)).Append("\n\n");
                }
                if (loaded.Length > 0) modelText = loaded + modelText;
                var notices = new List<string>();
                if (loadedNames.Count > 0) notices.Add("已加载技能 " + string.Join("、", loadedNames));
                foreach (string skipped in skippedNames)
                    if (!loadedNames.Contains(skipped)) notices.Add("技能 " + skipped + " 已停用");
                if (notices.Count > 0) skillNotice = string.Join("，", notices);
            }
        }
        if (attachmentKind == PetAttachmentKind.Document && !string.IsNullOrEmpty(docBlock))
        {
            // Empty caption + document: still give the model an explicit reading request.
            modelText = string.IsNullOrEmpty(modelText)
                ? "请阅读我上传的附件并帮我处理。\n\n" + docBlock
                : modelText + "\n\n" + docBlock;
        }
        var user = new ChatMessage("user", caption);
        user.imagePath = attachmentPath;   // display-only bubble marker; never persisted or sent in history
        var assistant = new ChatMessage("assistant", "");
        Current.messages.Add(user);
        Current.messages.Add(assistant);
        pendingAssistant = assistant;
        accumulated = "";
        lastTurnActivity = Time.unscaledTime;
        // 记下用户最后一次开口的时间：主动搭话靠它算"被冷落了多久"（近/远时机因子）。
        LastUserMessageAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (string.IsNullOrEmpty(Current.title) || Current.title == "新对话")
            Current.title = ChatStore.DeriveTitle(Current);

        OnMessageAdded?.Invoke(user);
        // Start a fresh process card for this turn: it sits between the user bubble and the
        // assistant bubble, and every backend reasoning/tool/error event appends into it.
        EmitTrace(new HarnessTraceEvent(HarnessTraceKind.Status, "正在处理",
            "后端 " + ActiveBackendId + " · " + (Mode == InteractionMode.Agent ? "智能体" : "闲聊") + "模式"));
        if (!string.IsNullOrEmpty(skillNotice))
            EmitTrace(new HarnessTraceEvent(HarnessTraceKind.Status, "技能", skillNotice));
        OnMessageAdded?.Invoke(assistant);
        // The thought / tool-calling phase starts now; it ends when the first answer text
        // arrives (or the turn finishes without one).
        SetAwaitingAnswer(true);

        if (offlineMode)
        {
            StartCoroutine(MockReply());
            return;
        }

        // Chat mode = single fast turn; Agent mode = full tool loop. Same session / same memory.
        // Arm the watchdog before handing off: if the backend dies without emitting anything,
        // no Thinking event would ever arrive and the bubble would sit on "…" forever.
        turnStreaming = true;
        lastTurnActivity = Time.unscaledTime;
        // DSH owns a resumable transcript; compact it once when this conversation crosses the
        // configured context limit, otherwise the full history is replayed every turn.
        CompactDshContextIfNeeded(ref modelText);
        var options = TurnOptions.WithImage(Mode == InteractionMode.Agent, imagePath);
        registry.Send(modelText, options);
    }

    /// <summary>
    /// 主动搭话：桌宠自己开口的一轮。
    ///
    /// 走的是和她跟用户聊天**完全相同**的后端与会话（config.harness.sessionId 那个 DSH 会话），
    /// 所以人格、历史、工具、记忆全都是她自己的；唯一区别是这一轮**不写进当前聊天**，
    /// 回复由 ProactiveTurnDoneEvent 交给「主动搭话」会话去展示。
    ///
    /// 前提条件：不打断用户正在进行的对话（IsStreaming 时直接拒绝）、大脑必须是 DSH 智能体。
    /// 不要求事先有 config.harness.sessionId：DSH 运行时在首次 session/prompt 时会自己
    /// 创建并持久化会话（PetDshSessionBridge.SetSession(null)），懒启动下直接主动发一轮即可。
    /// </summary>
    public bool SendProactive(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        if (offlineMode) return false;
        if (IsStreaming) return false;                       // 用户正在聊天：不插队
        if (config == null || !config.BrainEnabled) return false;   // 主动搭话依赖 DSH 大脑
        if (registry == null) return false;
        // 只有「完整智能体循环」的后端才认主动回合。若 DSH 掉线后降级到了本地大模型 API，
        // 主动搭话会变成一次普通的用户发言，混进用户正在看的对话——所以直接拒绝。
        if ((registry.CurrentCapabilities & HarnessCapability.AgentTools) == 0) return false;

        proactiveTurn = true;
        turnStreaming = true;
        SetAwaitingAnswer(true);
        lastTurnActivity = Time.unscaledTime;
        try
        {
            registry.Send(prompt, new TurnOptions
            {
                AgentLoop = Mode == InteractionMode.Agent,
                Proactive = true
            });
        }
        catch (Exception e)
        {
            proactiveTurn = false;
            turnStreaming = false;
            SetAwaitingAnswer(false);
            Debug.LogWarning("[Chat] proactive turn could not start: " + e.Message);
            OnProactiveError?.Invoke("这一轮没能发出去：" + e.Message);
            return false;
        }
        Debug.Log("[Chat] proactive turn started");
        return true;
    }

    /// <summary>
    /// Feed the persisted conversation into LLMClient as a strictly alternating user/assistant
    /// history. Empty placeholders and trailing incomplete turns are skipped; consecutive same-
    /// role messages are merged. This is the missing link that made multi-turn chat fail (400).
    /// </summary>
    private void SyncLlmHistory()
    {
        if (client == null || Current == null || Current.messages == null) return;
        var history = BuildHistoryObjects(Current.messages);
        history = GovernHistory(history, config != null ? config.ContextLimitTokens : 300000);
        client.SetHistory(history);
    }

    private static List<JObject> BuildHistoryObjects(List<ChatMessage> messages)
    {
        var history = new List<JObject>();
        foreach (var m in messages)
        {
            if (m == null || (m.role != "user" && m.role != "assistant")) continue;
            if (string.IsNullOrEmpty(m.content)) continue; // skip the empty assistant placeholder
            string content = Clip(m.content, SingleMessageChars);
            if (history.Count > 0 && (string)history[history.Count - 1]["role"] == m.role)
            {
                // DeepSeek requires roles to alternate; merge same-role neighbours.
                history[history.Count - 1]["content"] = (string)history[history.Count - 1]["content"] + "\n" + content;
            }
            else
            {
                history.Add(new JObject { ["role"] = m.role, ["content"] = content });
            }
        }
        return history;
    }

    /// <summary>
    /// Compress ONLY when the estimated context passes the configured threshold. Older turns
    /// become a short extractive summary attached to the oldest retained user message, so role
    /// alternation is preserved. No extra model call, no change to the visible chat history.
    /// </summary>
    private static List<JObject> GovernHistory(List<JObject> history, int tokenLimit)
    {
        if (history == null || history.Count == 0) return history ?? new List<JObject>();
        if (HistoryTokens(history) <= tokenLimit) return history;

        int recentBudget = Math.Max(2000, tokenLimit / RecentBudgetDivisor);
        int keep = history.Count;
        while (keep > 2)
        {
            var tail = history.GetRange(history.Count - keep, keep);
            if (HistoryTokens(tail) <= recentBudget) break;
            keep -= 2;
        }
        if (keep < 2) keep = 2;
        int cut = history.Count - keep;
        // Always start on a user turn: an assistant-first window is rejected by the API.
        if (cut > 0 && (string)history[cut]["role"] != "user") cut++;
        if (cut <= 0) return history;

        string summary = Summarize(history, cut);
        var kept = new List<JObject>();
        for (int i = cut; i < history.Count; i++)
        {
            var copy = new JObject(history[i]);
            if (i == cut && (string)copy["role"] == "user" && summary.Length > 0)
                copy["content"] = summary + "\n\n" + (string)copy["content"];
            kept.Add(copy);
        }
        Debug.Log("[Context] compressed " + cut + " messages (limit " + tokenLimit + " tokens)");
        return kept;
    }

    /// <summary>
    /// DSH keeps its own resumable transcript. Once this conversation crosses the threshold,
    /// start a fresh agent session and hand it the compressed context as the first prompt, so
    /// the old transcript is not replayed to the model on every later turn.
    /// </summary>
    private void CompactDshContextIfNeeded(ref string modelText)
    {
        if (ActiveBackendId != "dsh" || Current == null || Current.messages == null) return;
        int limit = config != null ? config.ContextLimitTokens : 300000;
        int start = Current.contextBaseMessageCount > 0 &&
                    Current.contextBaseMessageCount <= Current.messages.Count
                    ? Current.contextBaseMessageCount : 0;
        var window = Current.messages.Skip(start).ToList();
        long tokens = HistoryTokens(BuildHistoryObjects(window)) + EstimateTokens(modelText);
        if (tokens <= limit) return;

        var full = BuildHistoryObjects(Current.messages);
        var governed = GovernHistory(full, limit);
        if (governed.Count == full.Count) return; // nothing could be safely dropped

        var sb = new StringBuilder();
        sb.Append("【历史上下文已压缩；以下是保留的最近对话与较早摘要，原聊天记录未改动】\n");
        foreach (var h in governed)
        {
            sb.Append((string)h["role"] == "user" ? "用户：" : "Starry：")
              .Append((string)h["content"]).Append("\n\n");
        }
        sb.Append("请基于以上内容继续本轮对话。\n\n");
        modelText = sb.ToString() + modelText;

        ResetAgentSession();
        Current.contextCompactedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Current.contextBaseMessageCount = Current.messages.Count;
        ChatStore.Save(Current);
        Debug.Log("[Context] DSH session reset with compressed context (" + full.Count + " -> " +
                  governed.Count + " messages)");
    }

    private static long HistoryTokens(List<JObject> history)
    {
        long n = 0;
        foreach (var h in history) n += EstimateTokens((string)h["content"]);
        return n;
    }

    /// <summary>Conservative estimate: CJK ≈ 1 token, other non-space chars ≈ 0.3 token.</summary>
    private static int EstimateTokens(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        double n = 0;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            n += c >= 0x2E80 ? 1.0 : 0.3;
        }
        return Mathf.CeilToInt((float)n);
    }

    private static string Summarize(List<JObject> history, int count)
    {
        if (count <= 0) return "";
        var sb = new StringBuilder();
        sb.Append("【较早对话摘要（原始记录仍在历史里，这里只是压缩上下文）】\n");
        int used = 0;
        for (int i = 0; i < count && used < SummaryMaxChars; i += 2)
        {
            string u = (string)history[i]["content"] ?? "";
            string a = i + 1 < count ? (string)history[i + 1]["content"] ?? "" : "";
            string line = "- " + Clip(u, 46) + (a.Length > 0 ? " → " + Clip(a, 46) : "") + "\n";
            if (used + line.Length > SummaryMaxChars) break;
            sb.Append(line);
            used += line.Length;
        }
        sb.Append("（共 ").Append(count).Append(" 条较早消息已压缩）");
        return sb.ToString();
    }

    private static string Clip(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
        int head = Math.Max(1, max * 2 / 3);
        int tail = Math.Max(1, max - head - 12);
        return s.Substring(0, head) + " …（中间省略）… " + s.Substring(s.Length - tail);
    }

    private System.Collections.IEnumerator MockReply()
    {
        const string reply = "（离线调试回复）我在呢，今天也要开开心心的～";
        mockStreaming = true;
        for (int i = 0; i < reply.Length; i++)
        {
            HandleDelta(reply[i].ToString());
            yield return new WaitForSeconds(0.03f);
        }
        mockStreaming = false;
        pendingAssistant.content = reply;
        HandleDone();
        OnSpokenText?.Invoke(reply);
    }

    private void HandleDelta(string delta)
    {
        if (pendingAssistant != null) pendingAssistant.content += delta;
        OnAssistantDelta?.Invoke(delta);
    }

    private void HandleDone()
    {
        SetAwaitingAnswer(false);
        if (pendingAssistant != null && string.IsNullOrEmpty(pendingAssistant.content))
            Current.messages.Remove(pendingAssistant);
        pendingAssistant = null;

        if (!offlineMode)
        {
            ChatStore.Save(Current);
            config.lastConversationId = Current.id;
            config.Save();
        }
        StartCoroutine(NotifyChangedNextFrame());
    }

    private System.Collections.IEnumerator NotifyChangedNextFrame()
    {
        yield return null;
        OnConversationChanged?.Invoke(Current);
    }

    private void HandleError(string message)
    {
        SetAwaitingAnswer(false);
        if (pendingAssistant != null)
        {
            // A failed turn still carries a useful process card (reasoning / tool calls that ran
            // before the failure). Turn the empty placeholder into a persisted system notice so
            // both the error text and its trace survive switching conversations or restarting.
            if (pendingAssistant.trace != null && pendingAssistant.trace.Count > 0)
            {
                pendingAssistant.role = "system";
                pendingAssistant.content = message ?? "";
                pendingAssistant = null;
                turnStreaming = false;
                if (!offlineMode)
                {
                    ChatStore.Save(Current);
                    config.lastConversationId = Current.id;
                    config.Save();
                    StartCoroutine(NotifyChangedNextFrame());
                }
                OnError?.Invoke(message);
                return;
            }
            Current.messages.Remove(pendingAssistant);
            pendingAssistant = null;
        }
        OnError?.Invoke(message);
    }

    public void Cancel()
    {
        if (registry != null) registry.Cancel();
        if (client != null) client.Cancel();
        turnStreaming = false;
        proactiveTurn = false;
        SetAwaitingAnswer(false);
    }

    /// <summary>
    /// Watchdog for a turn that stopped producing events. Runs on the controller (not the panel)
    /// so a hidden chat window still recovers: otherwise the pet kept "thinking" forever and
    /// every later Send() was rejected by IsStreaming.
    /// </summary>
    void Update()
    {
        if (!turnStreaming || offlineMode) return;
        if (Time.unscaledTime - lastTurnActivity < TurnStallSeconds) return;

        turnStreaming = false;
        SetAwaitingAnswer(false);
        if (registry != null) registry.Cancel();
        if (client != null) client.Cancel();
        Debug.LogWarning("[Chat] turn stalled: no event for " + TurnStallSeconds + "s; aborted");

        if (proactiveTurn)
        {
            // 主动搭话卡住：只记一笔，不在用户的聊天里弹错误气泡。
            proactiveTurn = false;
            OnProactiveError?.Invoke("这一轮卡住了（超过" + Mathf.RoundToInt(TurnStallSeconds) + "秒没有进展），没能说出口");
            return;
        }

        EmitTrace(new HarnessTraceEvent(HarnessTraceKind.Error, "响应超时",
            "超过" + Mathf.RoundToInt(TurnStallSeconds) + "秒没有任何进展，已中止这一轮"));
        HandleError("这次调用卡住了（" + Mathf.RoundToInt(TurnStallSeconds) + "秒没有进展），我先停了下来。要不再发一次？");
    }

    // ---- headless self test --------------------------------------------
    private void Start()
    {
        if (PetLaunchArgs.Has("-selftest-chat"))
            StartCoroutine(SelfTestChat());
    }

    private System.Collections.IEnumerator SelfTestChat()
    {
        yield return new WaitForSeconds(1.5f);
        if (offlineMode)
        {
            Debug.LogError("[SelfTest] -offline-llm is active; drop that switch to test the real API.");
            Application.Quit();
            yield break;
        }
        string reply = "";
        OnAssistantDelta += d => reply += d;
        OnError += e => Debug.LogError("[SelfTest] error: " + e);
        Debug.Log("[SelfTest] backend=" + ActiveBackendId + " apiKey=" +
                  (string.IsNullOrEmpty(config.apiKey) ? "<empty>" : "set") + " model=" + config.model);
        Send("用一句话介绍你自己");
        float waited = 0f;
        while (IsStreaming && waited < 40f) { yield return null; waited += Time.deltaTime; }
        yield return new WaitForSeconds(0.5f);
        Debug.Log("[SelfTest] reply: " + reply);
        Application.Quit();
    }
}

public enum InteractionMode { Chat, Agent }
