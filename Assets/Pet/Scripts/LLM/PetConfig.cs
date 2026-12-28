using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Pet-level configuration (LLM + voice + window + visuals), ported from the
/// Electron demo's config.json. Persisted to persistentDataPath/pet-config.json.
/// </summary>
[Serializable]
public class PetConfig
{
    [Header("LLM")]
    public string apiKey = "";
    public string baseUrl = "https://api.deepseek.com";
    public string model = "deepseek-flash";
    public bool webTools = true;

    /// <summary>
    /// 当前选中的大模型服务商（deepseek / openai / doubao / qwen）。每个厂商的 Key、地址、模型
    /// 独立保存，切换预设时互不覆盖。对话/本地直连走这里的配置，与"大脑"(DSH) 完全解耦。
    /// </summary>
    public string llmProvider = "deepseek";
    /// <summary>按厂商保存的连接参数。老配置只有顶层 apiKey/baseUrl/model，加载时归入 deepseek。</summary>
    public System.Collections.Generic.Dictionary<string, LlmProviderConfig> providers =
        new System.Collections.Generic.Dictionary<string, LlmProviderConfig>();
    /// <summary>
    /// 深度思考（思考模式）：开启时模型先输出思维链再作答，更准但更慢、更费 token。
    /// 默认 true，与 DeepSeek / DSH 的默认（reasoningEffort=high，thinking 开启）一致。
    /// DSH 后端映射为 initialize.reasoningEffort = high / off；本地直连映射为
    /// chat/completions 的 thinking.type = enabled / disabled。
    /// </summary>
    public bool deepThinking = true;
    /// <summary>默认性格提示词。设置面板「性格设定」可改，这里留作一键恢复默认。</summary>
    public const string DefaultSystemPrompt =
        "你是 Starry，一个住在用户桌面上的 Q 版少女桌宠。说话简短、可爱、口语化，每次回复控制在两三句话以内。" +
        "你可以使用联网搜索和阅读链接工具：遇到天气、新闻、价格等需要实时信息的问题时，先调用搜索工具再回答，不要说自己不能上网。";

    public string systemPrompt = DefaultSystemPrompt;

    [Header("Voice")]
    public bool enableVoice = true;
    public string voiceHotkey = "LeftShift";
    public string whisperLanguage = "zh";
    // Empty => first microphone. Exposed in the settings panel because the default device is
    // often not the one the user is actually speaking into.
    public string micDevice = "";

    [Header("Window / visuals")]
    public int windowWidth = 380;
    public int windowHeight = 540;
    // Start the pet automatically when Windows signs in (HKCU Run key). Off by default; only
    // the settings panel toggle writes it.
    public bool autoStart = false;
    // Virtual-desktop position of the pet window. null means "never saved", in which case the
    // player keeps its default position. Nullable so monitors being unplugged can be detected.
    public float? windowX = null;
    public float? windowY = null;
    public float shadingShift = 0f;
    // Model brightness, 0..1. Nullable so a config written before this field existed falls
    // back to PetVisualTweaks.DefaultBrightness instead of loading as a fully dark model.
    public float? brightness = null;

    /// <summary>
    /// Edge-cling overhang, in virtual-desktop pixels: how far the character's visible
    /// silhouette may hang past the outer screen edge while clinging. Positive = further out,
    /// negative = pulled back in. The cling pose is anchored by its silhouette on both sides,
    /// so this is the TOTAL overhang (no hidden pose compensation stacked on top).
    /// </summary>
    public float edgeAlignOffsetPx = 180f;

    [Header("Sound effects")]
    public bool sfxEnabled = true;
    [Range(0f, 1f)] public float sfxVolume = 0.7f;

    // Drop the idle frame rate to 30 so the player stops pegging a core while the pet just
    // stands there. Nullable so configs written before this field existed default to ON.
    public bool? powerSave = null;

    // Hide the pet while a fullscreen app (a game, a fullscreen video) owns the foreground:
    // the topmost desktop-sized transparent window otherwise competes with it for GPU and
    // blocks DWM's optimized presentation path. Nullable so older configs default to ON.
    public bool? hideOnFullscreenApp = null;

    [Header("Session")]
    public string lastConversationId = "";

    /// <summary>
    /// Directory for generated files (images / SVG / exports). Empty = persistentDataPath/output.
    /// memory/ is reserved for long-term memory only. See PetOutputPaths.
    /// </summary>
    public string outputDir = "";

    /// <summary>
    /// Directory for the conversation archive (chats.json). Empty = persistentDataPath/chats.
    /// See PetChatArchive.
    /// </summary>
    public string chatDir = "";

    /// <summary>
    /// Context compression threshold in thousands of estimated tokens. When a conversation's
    /// history grows past this, older turns are collapsed into a short extractive summary
    /// before the request is sent; the visible chat history is never modified.
    /// Allowed values: 128 / 300 / 1000 (K tokens). Default 300K.
    /// </summary>
    public int contextLimitK = 300;

    [JsonIgnore]
    public int ContextLimitTokens
    {
        get
        {
            if (contextLimitK == 128 || contextLimitK == 1000) return contextLimitK * 1000;
            return 300000;
        }
    }

    [Header("Harness (pluggable brain)")]
    public HarnessConfig harness = new HarnessConfig();

    /// <summary>
    /// "大脑"选择：dsh = 启用 DSH 智能体（工具/记忆/agent loop）；none = 不启用大脑，
    /// 只用上面的大模型 API 做普通对话。未来引入新大脑时在这里加枚举值即可。
    /// </summary>
    public string brain = "dsh";

    /// <summary>DSH 大脑专用凭据，独立于对话 API Key——换大模型厂商不影响 DSH。</summary>
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string dshApiKey = "";
    /// <summary>DSH 大脑使用的模型（DeepSeek 官方模型名）。默认 deepseek-flash 是支持看图的模型；
    /// deepseek-v4-flash 只接受文本，配它会导致图片轮次模型看不到内容。</summary>
    [DefaultValue("deepseek-flash"), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string dshModel = "deepseek-flash";
    /// <summary>
    /// DSH 大脑使用的服务商：deepseek = 内置 deepseek-official 适配器（dshApiKey / dshModel）；
    /// openai / doubao / qwen / custom = 经 DSH 的 llm-pi-ai 路由（OpenAI 兼容 Chat Completions）
    /// 接入。配置独立保存在 dshProviders，不占用对话 API 的 providers。
    /// </summary>
    public string dshProvider = "deepseek";
    /// <summary>DSH 大脑各服务商的独立配置（Key / 接口地址 / 模型）。</summary>
    public Dictionary<string, LlmProviderConfig> dshProviders = new Dictionary<string, LlmProviderConfig>();

    [Header("Interaction")]
    public InteractionConfig interaction = new InteractionConfig();

    /// <summary>
    /// 主动搭话设置（掷骰 / 命中线 / 冷却 / 安静时段 / 触发文案）。
    /// 以前住在全局 DSH 客户端的插件设置页里，现在由桌宠自己算、自己配。
    /// </summary>
    [Header("Proactive speak-up")]
    public SpeakUpConfig speakUp = new SpeakUpConfig();

    /// <summary>
    /// Editable emotion → body-motion bundle catalogue. Seeded from EmotionMotionPlayer's shipped
    /// mapping on first load, then owned by the developer "动作库" panel (add/delete/play).
    /// </summary>
    [Header("Motion library (emotion → bundles)")]
    public MotionLibraryConfig motionLibrary = new MotionLibraryConfig();

    /// <summary>
    /// P0 drag-ragdoll debug knobs (设置 → 开发者选项 → 拖拽布娃娃). Persisted with the rest of
    /// the config; PetHUD applies it to PetRagdollSettings on startup and on every save.
    /// </summary>
    [Header("Developer: drag ragdoll (P0)")]
    public RagdollConfig devRagdoll = new RagdollConfig();

    [Header("Tools (function calling / MCP)")]
    public ToolsConfig tools = new ToolsConfig();

    [Header("Skills (SKILL.md folders)")]
    public SkillsConfig skills = new SkillsConfig();

    [Header("TTS")]
    public TTSConfig tts = new TTSConfig();

    [Header("Remote chat (WeChat via DSH dsh-im)")]
    public WeChatConfig wechat = new WeChatConfig();

    [Header("Speech recognition")]
    public AsrConfig asr = new AsrConfig();

    [JsonIgnore]
    public KeyCode Hotkey
    {
        get { return ParseKey(voiceHotkey); }
    }

    public static KeyCode ParseKey(string name)
    {
        if (string.IsNullOrEmpty(name)) return KeyCode.LeftShift;
        try
        {
            return (KeyCode)Enum.Parse(typeof(KeyCode), name, true);
        }
        catch
        {
            return KeyCode.LeftShift;
        }
    }

    public static string FilePath
    {
        get { return Path.Combine(Application.persistentDataPath, "pet-config.json"); }
    }

    public static PetConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                // Replace, not append: every collection field is already initialised by its
                // initialiser (backendOrder = ["dsh","local"]), and Newtonsoft's default
                // ObjectCreationHandling.Auto *adds* the JSON array to that instance instead of
                // replacing it. That is why the saved file grew by two entries on every launch
                // (58 items ≈ 28 starts), even though HarnessRegistry de-duplicated at runtime.
                var settings = new JsonSerializerSettings
                {
                    ObjectCreationHandling = ObjectCreationHandling.Replace
                };
                var cfg = JsonConvert.DeserializeObject<PetConfig>(json, settings);
                if (cfg != null)
                {
                    if (cfg.brightness.HasValue)
                        cfg.brightness = Mathf.Clamp01(cfg.brightness.Value);
                    bool migrated = cfg.MigrateLegacyProperties(json);
                    bool provMigrated = cfg.MigrateProviders();   // brain + providers must be ready before Normalize
                    bool dshMigrated = cfg.MigrateDshProviders();
                    if (cfg.MigrateTtsCredentials() | migrated | provMigrated | dshMigrated | cfg.Normalize())
                        cfg.Save();     // one-off cleanup of a file written by older builds
                    return cfg;
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetConfig] load failed: " + e.Message);
        }
        return new PetConfig();
    }

    /// <summary>
    /// Older builds serialised the computed accessors <c>Brightness</c> / <c>PowerSave</c> next to
    /// the real fields, and <c>AsrApiKey</c> next to <c>asr.apiKey</c>. Those are now [JsonIgnore]d,
    /// so a config that only has the capitalised spelling would lose its value on load — read it
    /// back here once, before the next save rewrites the file without them.
    /// </summary>
    private bool MigrateLegacyProperties(string json)
    {
        bool changed = false;
        try
        {
            var o = JObject.Parse(json);
            if (!brightness.HasValue && o["Brightness"] != null)
            {
                brightness = Mathf.Clamp01(o["Brightness"].Value<float>());
                changed = true;
            }
            if (!powerSave.HasValue && o["PowerSave"] != null)
            {
                powerSave = o["PowerSave"].Value<bool>();
                changed = true;
            }
            // Same story for the recognition key: keep a file that only has the top-level copy.
            if (o["AsrApiKey"] != null)
            {
                if (asr == null) asr = new AsrConfig();
                if (string.IsNullOrEmpty(asr.apiKey))
                {
                    asr.apiKey = o["AsrApiKey"].Value<string>() ?? "";
                    changed = true;
                }
            }
        }
        catch (Exception)
        {
            // A hand-edited or truncated file must never block startup.
        }
        return changed;
    }

    /// <summary>
    /// One-off migration: older configs only had top-level apiKey/baseUrl/model (DeepSeek).
    /// Move those values into the deepseek preset so switching providers never destroys them,
    /// and seed any missing provider so the panel has a full cycle. brain/harness.enabled are
    /// kept in sync: the top-level `brain` field is now the single source of truth.
    /// </summary>
    private bool MigrateProviders()
    {
        bool changed = false;
        if (providers == null) providers = new System.Collections.Generic.Dictionary<string, LlmProviderConfig>();
        if (!LlmProviderConfig.IsKnown(llmProvider)) llmProvider = "deepseek";

        // Old save with credentials but no per-provider block -> they belong to DeepSeek.
        if (!providers.ContainsKey("deepseek") &&
            (!string.IsNullOrEmpty(apiKey) || !string.IsNullOrEmpty(baseUrl) || !string.IsNullOrEmpty(model)))
        {
            providers["deepseek"] = new LlmProviderConfig
            {
                apiKey = apiKey ?? "",
                baseUrl = string.IsNullOrEmpty(baseUrl) ? "https://api.deepseek.com" : baseUrl,
                model = string.IsNullOrEmpty(model) ? "deepseek-flash" : model
            };
            changed = true;
        }
        foreach (string id in LlmProviderConfig.Ids)
        {
            if (providers.ContainsKey(id)) continue;
            string url, mdl;
            LlmProviderConfig.Defaults(id, out url, out mdl);
            providers[id] = new LlmProviderConfig { apiKey = "", baseUrl = url, model = mdl };
            changed = true;
        }

        // Back-compat: an old config that disabled the harness means "no brain".
        // If brain was never written (empty), derive it from the legacy enabled flag.
        if (string.IsNullOrEmpty(brain))
        {
            brain = (harness != null && !harness.enabled) ? "none" : "dsh";
            changed = true;
        }
        if (brain != "dsh" && brain != "none") brain = "dsh";

        // DSH key: older builds reused the main chat key. Seed it once so DSH keeps working
        // after the split, then never touch it again when the chat provider changes.
        if (string.IsNullOrEmpty(dshApiKey) && string.IsNullOrEmpty(brain) == false && brain == "dsh")
        {
            var ds = providers.ContainsKey("deepseek") ? providers["deepseek"] : null;
            string seed = ds != null ? ds.apiKey : apiKey;
            if (!string.IsNullOrEmpty(seed)) { dshApiKey = seed; changed = true; }
        }
        return changed;
    }

    /// <summary>
    /// Normalizes the DSH per-provider table and keeps the legacy DeepSeek pair
    /// (dshApiKey / dshModel, still read by the WeChat sidecar and old configs) in sync.
    /// </summary>
    private bool MigrateDshProviders()
    {
        bool changed = false;
        if (dshProviders == null)
        {
            dshProviders = new Dictionary<string, LlmProviderConfig>();
            changed = true;
        }
        if (!LlmProviderConfig.IsKnown(dshProvider))
        {
            dshProvider = "deepseek";
            changed = true;
        }
        foreach (string id in LlmProviderConfig.Ids)
        {
            string url, mdl;
            LlmProviderConfig.Defaults(id, out url, out mdl);
            LlmProviderConfig p;
            if (!dshProviders.TryGetValue(id, out p) || p == null)
            {
                p = new LlmProviderConfig
                {
                    apiKey = id == "deepseek" ? (dshApiKey ?? "") : "",
                    baseUrl = url,
                    model = id == "deepseek" && !string.IsNullOrEmpty(dshModel) ? dshModel : mdl
                };
                dshProviders[id] = p;
                changed = true;
            }
            else
            {
                if (string.IsNullOrEmpty(p.baseUrl)) { p.baseUrl = url; changed = true; }
                if (string.IsNullOrEmpty(p.model)) { p.model = mdl; changed = true; }
            }
        }
        // The legacy DeepSeek fields stay authoritative for the official adapter; mirror them
        // into the deepseek slot so the provider dropdown shows the same key/model.
        var ds = dshProviders["deepseek"];
        if (!string.IsNullOrEmpty(dshApiKey) && ds.apiKey != dshApiKey) { ds.apiKey = dshApiKey; changed = true; }
        if (!string.IsNullOrEmpty(dshModel) && ds.model != dshModel) { ds.model = dshModel; changed = true; }
        if (string.IsNullOrEmpty(dshApiKey) && !string.IsNullOrEmpty(ds.apiKey)) { dshApiKey = ds.apiKey; changed = true; }
        if (string.IsNullOrEmpty(dshModel)) { dshModel = "deepseek-flash"; changed = true; }
        return changed;
    }

    /// <summary>Currently selected provider block, never null (falls back to a fresh preset).</summary>
    [JsonIgnore]
    public LlmProviderConfig ActiveProviderConfig
    {
        get
        {
            if (providers != null && providers.ContainsKey(llmProvider) && providers[llmProvider] != null)
                return providers[llmProvider];
            string url, mdl;
            LlmProviderConfig.Defaults(llmProvider, out url, out mdl);
            return new LlmProviderConfig { apiKey = apiKey, baseUrl = url, model = mdl };
        }
    }

    /// <summary>DSH 大脑当前选中的服务商 id（deepseek / openai / doubao / qwen / custom）。</summary>
    [JsonIgnore]
    public string DshProvider
    {
        get { return LlmProviderConfig.IsKnown(dshProvider) ? dshProvider : "deepseek"; }
    }

    /// <summary>
    /// DSH 大脑当前服务商的配置，永不返回 null。DeepSeek 走官方适配器（dshApiKey / dshModel
    /// 为准，地址固定）；其他服务商取 dshProviders 里各自的 Key / 地址 / 模型。
    /// </summary>
    [JsonIgnore]
    public LlmProviderConfig ActiveDshProviderConfig
    {
        get
        {
            string id = DshProvider;
            LlmProviderConfig p = null;
            if (dshProviders != null) dshProviders.TryGetValue(id, out p);
            string url, mdl;
            LlmProviderConfig.Defaults(id, out url, out mdl);
            if (id == "deepseek")
            {
                return new LlmProviderConfig
                {
                    apiKey = !string.IsNullOrEmpty(dshApiKey) ? dshApiKey : (p != null ? (p.apiKey ?? "") : ""),
                    baseUrl = url,
                    model = !string.IsNullOrEmpty(dshModel)
                        ? dshModel
                        : (p != null && !string.IsNullOrEmpty(p.model) ? p.model : mdl)
                };
            }
            if (p != null)
            {
                return new LlmProviderConfig
                {
                    apiKey = p.apiKey ?? "",
                    baseUrl = string.IsNullOrEmpty(p.baseUrl) ? url : p.baseUrl,
                    model = string.IsNullOrEmpty(p.model) ? mdl : p.model
                };
            }
            return new LlmProviderConfig { apiKey = "", baseUrl = url, model = mdl };
        }
    }

    [JsonIgnore]
    public bool BrainEnabled { get { return brain == "dsh"; } }

    /// <summary>
    /// Collapse a dirty <c>harness.backendOrder</c> into the canonical shape: known ids only,
    /// no duplicates, local always present as the last resort, dsh first when enabled.
    /// Returns true when something had to change (so Load can rewrite the file).
    /// </summary>
    public bool Normalize()
    {
        if (harness == null) harness = new HarnessConfig();
        bool wechatChanged = NormalizeWeChat();
        bool speakUpChanged = NormalizeSpeakUp();
        bool skillsChanged = NormalizeSkills();
        if (harness.idleStopMinutes < 0) harness.idleStopMinutes = 0;
        if (harness.idleStopMinutes > 1440) harness.idleStopMinutes = 1440;
        if (devRagdoll == null) devRagdoll = new RagdollConfig();
        bool ragdollAdded = false;
        if (devRagdoll.tuneVersion < PetRagdollSettings.TuneVersion)
        {
            // Mechanics/defaults changed (tune v2: limb stiffness split, airborne hanging, drag
            // walk). Reset the tuning numbers once, keeping the user's on/off + overlay choices.
            bool keepEnabled = devRagdoll.enabled;
            bool keepOverlay = devRagdoll.showDebugOverlay;
            PetRagdollSettings.ResetToDefaults(devRagdoll);
            devRagdoll.enabled = keepEnabled;
            devRagdoll.showDebugOverlay = keepOverlay;
            ragdollAdded = true;
        }
        if (devRagdoll.jointSpring <= 0f) { devRagdoll.jointSpring = PetRagdollSettings.DefaultJointSpring; ragdollAdded = true; }
        if (devRagdoll.grabSpring <= 0f) { devRagdoll.grabSpring = PetRagdollSettings.DefaultGrabSpring; ragdollAdded = true; }
        if (devRagdoll.grabDamping < 0f) { devRagdoll.grabDamping = PetRagdollSettings.DefaultGrabDamping; ragdollAdded = true; }
        if (devRagdoll.rootSpring < 0f) { devRagdoll.rootSpring = PetRagdollSettings.DefaultRootSpring; ragdollAdded = true; }
        if (devRagdoll.uprightSpring < 0f) { devRagdoll.uprightSpring = PetRagdollSettings.DefaultUprightSpring; ragdollAdded = true; }
        if (devRagdoll.gravityScale < 0f) { devRagdoll.gravityScale = PetRagdollSettings.DefaultGravityScale; ragdollAdded = true; }
        if (devRagdoll.stepStrength < 0f) { devRagdoll.stepStrength = PetRagdollSettings.DefaultStepStrength; ragdollAdded = true; }
        if (devRagdoll.recoverTime <= 0f || devRagdoll.recoverTime > 1.5f)
        {
            devRagdoll.recoverTime = PetRagdollSettings.DefaultRecoverTime;
            ragdollAdded = true;
        }
        int contextClean = (contextLimitK == 128 || contextLimitK == 1000) ? contextLimitK : 300;
        bool contextChanged = contextClean != contextLimitK;
        contextLimitK = contextClean;
        var clean = new List<string>();
        if (harness.backendOrder != null)
        {
            foreach (var raw in harness.backendOrder)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                string id = raw.Trim().ToLowerInvariant();
                if (id != "dsh" && id != "local") continue;
                if (!clean.Contains(id)) clean.Add(id);
            }
        }
        if (clean.Count == 0)
        {
            clean.Add("dsh");
            clean.Add("local");
        }
        if (!clean.Contains("local")) clean.Add("local");
        // `brain` is the single source of truth; keep the legacy harness.enabled flag in sync.
        // dsh must be re-inserted when the brain is re-enabled: removing it while brain=none
        // used to leave backendOrder as ["local"] forever, so the saved file disagreed with
        // the selected brain and only BuildContext's runtime override hid the mismatch.
        bool brainOn = BrainEnabled;
        harness.enabled = brainOn;
        clean.Remove("dsh");
        if (brainOn) clean.Insert(0, "dsh");
        if (!brainOn) clean.Remove("dsh");

        bool changed = clean.Count != (harness.backendOrder != null ? harness.backendOrder.Count : 0);
        if (!changed)
        {
            for (int i = 0; i < clean.Count; i++)
            {
                if (clean[i] != harness.backendOrder[i]) { changed = true; break; }
            }
        }
        harness.backendOrder = clean;
        bool motionChanged = NormalizeMotionLibrary();
        // 语音输出的历史 enabled 字段与「输出方式」重复，而设置面板只有后者：一旦旧配置里
        // enabled=false，界面仍显示「云端 (火山)」却永远不朗读，且没有任何开关能改回来。
        // 以 provider 为唯一开关来源，Normalize 时同步该字段。
        if (tts == null) { tts = new TTSConfig(); changed = true; }
        bool wantTts = !string.IsNullOrEmpty(tts.provider) && tts.provider != "off";
        if (tts.enabled != wantTts) { tts.enabled = wantTts; changed = true; }
        return changed || motionChanged || wechatChanged || speakUpChanged || contextChanged || skillsChanged || ragdollAdded;
    }

    private bool NormalizeSkills()
    {
        bool changed = false;
        if (skills == null) { skills = new SkillsConfig(); changed = true; }
        string r = (skills.rootDir ?? "").Trim();
        if (r != (skills.rootDir ?? "")) { skills.rootDir = r; changed = true; }
        if (skills.maxBodyChars < 1000) { skills.maxBodyChars = 1000; changed = true; }
        if (skills.maxBodyChars > 32000) { skills.maxBodyChars = 32000; changed = true; }
        return changed;
    }

    /// <summary>
    /// 旧配置没有主动搭话这一段，补齐默认值（不启用任何自动行为之外的东西）。
    /// 试运行默认开着：先让用户看几轮节奏，再自己关掉。
    /// </summary>
    private bool NormalizeSpeakUp()
    {
        bool changed = false;
        if (speakUp == null) { speakUp = new SpeakUpConfig(); changed = true; }
        if (speakUp.intervalMinutes < 1) { speakUp.intervalMinutes = 30; changed = true; }
        if (speakUp.peakHitLine < 0 || speakUp.peakHitLine > 100) { speakUp.peakHitLine = 20; changed = true; }
        if (speakUp.valleyHitLine < 0 || speakUp.valleyHitLine > 100) { speakUp.valleyHitLine = 60; changed = true; }
        if (speakUp.quietStartHour < 0 || speakUp.quietStartHour > 23) { speakUp.quietStartHour = 1; changed = true; }
        if (speakUp.quietEndHour < 0 || speakUp.quietEndHour > 23) { speakUp.quietEndHour = 8; changed = true; }
        if (speakUp.cooldownMinutes < 0) { speakUp.cooldownMinutes = 20; changed = true; }
        if (speakUp.contextChance < 0 || speakUp.contextChance > 100) { speakUp.contextChance = 65; changed = true; }
        if (speakUp.missBonus < 0) { speakUp.missBonus = 10; changed = true; }
        if (speakUp.bonusCap < 0) { speakUp.bonusCap = 40; changed = true; }
        if (string.IsNullOrEmpty(speakUp.triggerText))
        {
            speakUp.triggerText = "好久没人跟我说话了，我该主动去打个招呼";
            changed = true;
        }
        return changed;
    }

    /// <summary>Old configs have no wechat block; fill defaults without enabling anything.</summary>
    private bool NormalizeWeChat()
    {
        bool changed = false;
        if (wechat == null) { wechat = new WeChatConfig(); changed = true; }
        if (string.IsNullOrWhiteSpace(wechat.model)) { wechat.model = "deepseek-flash"; changed = true; }
        // `wechat.enabled` is the user's saved preference and must survive brain=none:
        // host/mirror/UI gate on BrainEnabled at runtime, so wechat stays stopped while the
        // brain is off and resumes automatically when DSH is switched back on.
        return changed;
    }

    /// <summary>
    /// Seed the editable motion library from the shipped mapping once. After that the user owns
    /// the list: an emptied mood stays empty, deleted rows are never resurrected.
    /// </summary>
    private bool NormalizeMotionLibrary()
    {
        if (motionLibrary == null) motionLibrary = new MotionLibraryConfig();
        if (motionLibrary.moods == null) motionLibrary.moods = new List<MoodMotionEntry>();

        bool changed = false;
        if (motionLibrary.moods.Count == 0)
        {
            foreach (var kv in EmotionMotionPlayer.DefaultMoods())
                motionLibrary.moods.Add(new MoodMotionEntry(kv.Key) { bundles = new List<string>(kv.Value) });
            changed = true;
        }

        for (int i = motionLibrary.moods.Count - 1; i >= 0; i--)
        {
            var e = motionLibrary.moods[i];
            if (e == null || string.IsNullOrEmpty(e.mood))
            {
                motionLibrary.moods.RemoveAt(i);
                changed = true;
                continue;
            }
            if (e.bundles == null)
            {
                e.bundles = new List<string>();
                changed = true;
                continue;
            }
            for (int j = e.bundles.Count - 1; j >= 0; j--)
            {
                if (string.IsNullOrEmpty(e.bundles[j]))
                {
                    e.bundles.RemoveAt(j);
                    changed = true;
                }
            }
        }

        // Idle animation playlist (auto-rotated by AvatarAnimatorController). Older configs have
        // no seed marker, so seed the shipped list once; after that the user owns the list and
        // can add/remove clips from 开发者选项 → 动作库 → idle.
        if (motionLibrary.idleClips == null)
        {
            motionLibrary.idleClips = new List<string>();
            changed = true;
        }
        if (motionLibrary.idleSeedVersion < 1)
        {
            motionLibrary.idleClips.Clear();
            motionLibrary.idleClips.AddRange(AvatarAnimatorController.DefaultIdleClips);
            motionLibrary.idleSeedVersion = 1;
            changed = true;
        }
        for (int i = motionLibrary.idleClips.Count - 1; i >= 0; i--)
        {
            string id = motionLibrary.idleClips[i];
            // Drop blanks, duplicates and names that no longer map to a blend-tree slot.
            if (string.IsNullOrEmpty(id) || !AvatarAnimatorController.IsKnownIdleClip(id) ||
                motionLibrary.idleClips.IndexOf(id) != i)
            {
                motionLibrary.idleClips.RemoveAt(i);
                changed = true;
            }
        }

        // Sit-loop playlist used when the taskbar lay rolls onto the KAWAII seated action.
        // Same one-time seed rule as idleClips: the user owns the list afterwards and an
        // emptied list stays empty (the player falls back to the built-in seated clip).
        if (motionLibrary.sitLoopClips == null)
        {
            motionLibrary.sitLoopClips = new List<string>();
            changed = true;
        }
        if (motionLibrary.sitLoopSeedVersion < 1)
        {
            motionLibrary.sitLoopClips.Clear();
            motionLibrary.sitLoopClips.AddRange(AvatarAnimatorController.DefaultSitLoopClips);
            motionLibrary.sitLoopSeedVersion = 1;
            changed = true;
        }
        for (int i = motionLibrary.sitLoopClips.Count - 1; i >= 0; i--)
        {
            string id = motionLibrary.sitLoopClips[i];
            // Uploaded sit-loop bundles are valid too: keep any name whose bundle exists on
            // disk, not just the shipped whitelist. Missing files are dropped on load.
            string bundlePath = string.IsNullOrEmpty(id)
                ? null
                : Path.Combine(Application.streamingAssetsPath, "pet-animations", id + ".bundle");
            if (string.IsNullOrEmpty(id) || motionLibrary.sitLoopClips.IndexOf(id) != i ||
                (!AvatarAnimatorController.IsKnownSitLoopClip(id) &&
                 (bundlePath == null || !File.Exists(bundlePath))))
            {
                motionLibrary.sitLoopClips.RemoveAt(i);
                changed = true;
            }
        }

        // The retired "taskbar_lay" pseudo-category (动作库 → 趴下) is no longer managed in the
        // action library; taskbar lay picks its two built-in clips directly. Drop any legacy
        // entry left in an older config so it disappears from the panel and the saved json.
        for (int i = motionLibrary.moods.Count - 1; i >= 0; i--)
        {
            var e = motionLibrary.moods[i];
            if (e != null && string.Equals(e.mood, "taskbar_lay", StringComparison.OrdinalIgnoreCase))
            {
                motionLibrary.moods.RemoveAt(i);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// The old settings UI only offered "语音 Key / 音色 ID / 语音地址" (DeepSeek fields).
    /// Volcano / surfcore voice-cloud users naturally pasted AppID + Access Key into those
    /// boxes, and the DeepSeek provider then posted to an invalid URL with no visible error.
    /// Detect that exact shape once and move the values into the dedicated cloud fields,
    /// so an already-filled config starts working without re-typing secrets.
    /// </summary>
    private bool MigrateTtsCredentials()
    {
        if (tts == null) tts = new TTSConfig();
        if (!string.IsNullOrEmpty(tts.cloudAppId) || !string.IsNullOrEmpty(tts.cloudAccessKey)) return false;
        string voice = tts.voice ?? "";
        string addr = tts.baseUrl ?? "";
        string key = tts.apiKey ?? "";
        // Voice ids from 声音复刻 2.0 are "S_xxx"; DeepSeek's are stella / tide.
        if (!voice.StartsWith("S_", StringComparison.OrdinalIgnoreCase)) return false;
        // A real base url starts with http; anything else here is a pasted credential.
        if (string.IsNullOrEmpty(addr) || addr.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(key)) return false;

        // "api-key-2026..." is the auto-generated *name* of a new-console API Key, not an
        // AppID. In that case the uuid-shaped value is the key itself: leave AppID empty so
        // the provider authenticates with X-Api-Key. Legacy console gives a numeric AppID
        // plus a uuid-shaped Access Token, so keep whichever value looks like the token.
        string app, access;
        if (addr.StartsWith("api-key-", StringComparison.OrdinalIgnoreCase))
        {
            app = "";
            access = LooksLikeGuid(key) || !LooksLikeGuid(addr) ? key : addr;
        }
        else
        {
            bool keyIsGuid = LooksLikeGuid(key);
            bool addrIsGuid = LooksLikeGuid(addr);
            access = keyIsGuid || !addrIsGuid ? key : addr;
            app = access == key ? addr : key;
        }
        tts.cloudAppId = app;
        tts.cloudAccessKey = access;
        tts.cloudVoice = voice;
        tts.provider = "volcengine";
        tts.apiKey = "";
        tts.baseUrl = "";
        tts.voice = "stella";
        Debug.Log("[PetConfig] migrated legacy TTS fields into volcano cloud credentials.");
        return true;
    }

    private static bool LooksLikeGuid(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length != 36) return false;
        foreach (char c in s)
            if (!char.IsDigit(c) && !(c >= 'a' && c <= 'f') && !(c >= 'A' && c <= 'F') && c != '-')
                return false;
        return true;
    }

    /// <summary>
    /// API Key for 流式语音识别 2.0. Never inherited from the TTS block: the two consoles issue
    /// different credential kinds, and silently reusing the old token is what produced the
    /// "load grant not found" dead end. Read-only accessor — [JsonIgnore] keeps the value in
    /// <c>asr.apiKey</c> only, instead of duplicating the secret at the file's top level.
    /// </summary>
    [JsonIgnore]
    public string AsrApiKey
    {
        get { return asr != null ? (asr.apiKey ?? "").Trim() : ""; }
    }

    /// <summary>Effective brightness: saved value, or the default for older configs.</summary>
    [JsonIgnore]
    public float Brightness
    {
        get { return brightness.HasValue ? Mathf.Clamp01(brightness.Value) : PetVisualTweaks.DefaultBrightness; }
        set { brightness = Mathf.Clamp01(value); }
    }

    /// <summary>Idle frame cap: on unless a saved config explicitly turned it off.</summary>
    [JsonIgnore]
    public bool PowerSave
    {
        get { return powerSave ?? true; }
        set { powerSave = value; }
    }

    /// <summary>Hide while a fullscreen app is foreground: on unless a saved config turned it off.</summary>
    [JsonIgnore]
    public bool HideOnFullscreenApp
    {
        get { return hideOnFullscreenApp ?? true; }
        set { hideOnFullscreenApp = value; }
    }

    public void Save()
    {
        try
        {
            if (!brightness.HasValue) brightness = PetVisualTweaks.DefaultBrightness;
            if (!powerSave.HasValue) powerSave = true;
            if (!hideOnFullscreenApp.HasValue) hideOnFullscreenApp = true;
            // NullValueHandling.Ignore only drops nulls (windowX/Y before the window has ever been
            // moved). DefaultValueHandling.Ignore is deliberately NOT used: it would drop every
            // `false`, silently losing choices like harness.enabled=false on the next load.
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            PetFileUtil.WriteAllTextAtomic(FilePath, JsonConvert.SerializeObject(this, Formatting.Indented, settings), "PetConfig");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetConfig] save failed: " + e.Message);
        }
    }

    public LLMConfig ToLLMConfig()
    {
        var a = asr ?? (asr = new AsrConfig());
        var p = ActiveProviderConfig;
        var c = new LLMConfig
        {
            apiKey = p.apiKey,
            baseUrl = string.IsNullOrEmpty(p.baseUrl) ? baseUrl : p.baseUrl,
            model = string.IsNullOrEmpty(p.model) ? model : p.model,
            provider = llmProvider,
            systemPrompt = systemPrompt,
            deepThinking = deepThinking,
            enableSpeechRecognition = enableVoice,
            whisperLanguage = whisperLanguage,
            micDevice = micDevice ?? "",
            asrProvider = string.IsNullOrEmpty(a.provider) ? "volcengine" : a.provider,
            asrApiKey = AsrApiKey
        };
        return c;
    }
}

/// <summary>
/// Speech-recognition settings. "volcengine" streams the push-to-talk clip to 火山 流式语音识别
/// 2.0 (much better on Chinese than the bundled whisper-base); "whisper" stays fully offline.
/// Whatever is chosen, a cloud failure falls back to whisper so voice input never dies.
/// </summary>
[Serializable]
public class AsrConfig
{
    public string provider = "volcengine";   // volcengine | whisper
    /// <summary>火山 流式语音识别 2.0 的 API Key（控制台 → 语音技术 → API Key 管理）。</summary>
    public string apiKey = "";
}

/// <summary>Pluggable brain settings. Missing fields default to DSH-first then Local fallback.</summary>
[Serializable]
public class HarnessConfig
{
    public bool enabled = true;
    public List<string> backendOrder = new List<string> { "dsh", "local" };
    public string permissionMode = "danger-full-access";
    public bool approvalRequests = false;
    // Empty means "use the built-in location". Kept out of the file when unset so the config
    // does not grow a block of blank overrides nobody chose.
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string dshRuntimeDir = "";   // empty => StreamingAssets/dsh-runtime
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string dshHomeDir = "";      // empty => persistentDataPath/dsh-home
    public string sessionId = "";       // last DSH session id for session/resume
    // Function-calling / MCP tools: mount the pet tool bridge into the DSH brain.
    public bool toolsEnabled = true;
    // The SDK runtime costs ~190 MB of private memory. Defer its launch until the first
    // chat message so merely having the desktop pet open does not keep a full Node process
    // resident. Set false in pet-config.json to restore the old launch-at-startup behaviour.
    [DefaultValue(true), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool lazyStart = true;
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string pythonPath = "";      // explicit Python exe for the MCP bridge; empty => auto-detect
    /// <summary>Idle shutdown for the DSH runtime: 0 = keep resident, default 30 minutes. The next
    /// chat turn (or any backend Send) lazily starts it again and resumes the same session.</summary>
    [DefaultValue(30), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int idleStopMinutes = 30;
}

[Serializable]
public class SkillsConfig
{
    public bool enabled = true;
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string rootDir = "";
    public bool injectCatalog = true;
    public int maxBodyChars = 8000;
}

/// <summary>One saved LLM provider preset. Fields mirror the OpenAI-compatible contract.</summary>
[Serializable]
public class LlmProviderConfig
{
    public string apiKey = "";
    public string baseUrl = "";
    public string model = "";

    /// <summary>Full provider cycle order. Presets only prefill; the user may edit freely.</summary>
    public static string[] Ids
    {
        get { return new[] { "deepseek", "openai", "doubao", "qwen", "custom" }; }
    }

    public static string DisplayName(string id)
    {
        switch ((id ?? "").ToLowerInvariant())
        {
            case "openai": return "OpenAI / GPT";
            case "doubao": return "豆包（火山方舟）";
            case "qwen": return "千问（通义）";
            case "custom": return "自定义";
            default: return "DeepSeek";
        }
    }

    /// <summary>Default baseUrl/model for a preset. Custom defaults to empty.</summary>
    public static void Defaults(string id, out string baseUrl, out string model)
    {
        switch ((id ?? "").ToLowerInvariant())
        {
            case "openai":
                baseUrl = "https://api.openai.com/v1"; model = "gpt-4o-mini"; break;
            case "doubao":
                baseUrl = "https://ark.cn-beijing.volces.com/api/v3"; model = "doubao-seed-1-6-flash"; break;
            case "qwen":
                model = "qwen-plus"; baseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1"; break;
            case "custom":
                baseUrl = ""; model = ""; break;
            default:
                baseUrl = "https://api.deepseek.com"; model = "deepseek-flash"; break;
        }
    }

    public static bool IsKnown(string id)
    {
        return id == "deepseek" || id == "openai" || id == "doubao" || id == "qwen" || id == "custom";
    }
}

[Serializable]
public class InteractionConfig
{
    public string mode = "chat"; // chat | agent

    // Mood-driven body motion: on a mood event, play a matching Humanoid clip from
    // StreamingAssets/pet-animations via the CUSTOM_DANCE override slot.
    public bool emotionMotion = true;
    [DefaultValue(0f)] public float emotionMotionMaxSeconds = 0f; // 0 = use clip length

    /// <summary>
    /// Cursor-proximity hand reach (PetReachIK): when the pointer comes close to the chest the
    /// pet lifts the nearer arm and follows the cursor. Default on; the 设置 → 其他 toggle can
    /// switch the hands off without touching head/eye tracking.
    /// </summary>
    public bool handTracking = true;

    /// <summary>
    /// Speak the proactive reply out loud when dsh-speak-up makes Starry start a conversation
    /// on her own. Off by default: a spontaneous message that suddenly talks can be startling,
    /// and the user may only want the text in the chat panel.
    /// </summary>
    public bool speakUpVoice = false;
}

/// <summary>
/// 主动搭话设置。以前这些旋钮住在**全局 DSH 客户端**的 dsh-speak-up 插件设置页里，
/// 用户必须装 DSH 客户端、还得到那个面板里去勾「目标会话」。现在整套搬到桌宠自己的
/// 设置面板：掷骰、命中线、峰谷分时、安静时段、冷却、没中加成全在桌宠本地算，
/// 掷中之后由桌宠把念头送进**自己内置的 DSH 运行时的那一个会话**。
/// </summary>
[Serializable]
public class SpeakUpConfig
{
    /// <summary>总开关：关掉就完全不动。</summary>
    public bool enabled = true;
    /// <summary>试运行：掷中了也只记账、**不真发**（先看几轮节奏，再关掉它）。</summary>
    public bool trialRun = true;
    /// <summary>多久掷一次骰子（分钟）。</summary>
    public int intervalMinutes = 30;
    /// <summary>峰时（贵）命中线（%）：峰时少开口。</summary>
    public int peakHitLine = 20;
    /// <summary>谷时（便宜）命中线（%）：谷时多开口。</summary>
    public int valleyHitLine = 60;
    /// <summary>安静时段（小时，含起不含止）：这段时间里根本不掷。起 == 止 = 不启用。</summary>
    public int quietStartHour = 1;
    public int quietEndHour = 8;
    /// <summary>没掷中就攒加成（百分点）：每没中一次，下一次命中线加这么多。0 = 关掉。</summary>
    public int missBonus = 10;
    /// <summary>加成上限（百分点）：命中线最多加到这么多。</summary>
    public int bonusCap = 40;
    /// <summary>刚聊过（分钟内）→ 命中线乘这个因子（更难开口）。</summary>
    public int nearThresholdMinutes = 20;
    public float nearFactor = 0.15f;
    /// <summary>冷太久（分钟）→ 命中线乘这个因子（更容易开口）。</summary>
    public int farThresholdMinutes = 360;
    public float farFactor = 1.5f;
    /// <summary>搭话冷却（分钟）：她真的说了话之后，这么多分钟内不再开口。0 = 不冷却。</summary>
    public int cooldownMinutes = 20;
    /// <summary>触发文案：这是**她的动机**，不是系统提示，写得像她自己越好。</summary>
    public string triggerText = "好久没人跟我说话了，我该主动去打个招呼";
    /// <summary>结合最近对话记录开口的概率（%）：命中则引用最近几轮聊天，未命中则随心所欲不提旧话题。0 = 全随心，100 = 全结合。</summary>
    public int contextChance = 65;
}

/// <summary>One emotion's playable bundle list ( stems inside StreamingAssets/pet-animations ).</summary>
[Serializable]
public class MoodMotionEntry
{
    public string mood = "";
    public List<string> bundles = new List<string>();

    public MoodMotionEntry() { }
    public MoodMotionEntry(string name) { mood = name; }
}

/// <summary>
/// Persisted category → bundle catalogue, owned by the developer 动作库 panel. Keeping it in
/// PetConfig (rather than a hardcoded dictionary) means uploaded/deleted motions survive restarts
/// and are shared by both the live emotion router and the debug player.
/// </summary>
[Serializable]
public class MotionLibraryConfig
{
    public List<MoodMotionEntry> moods = new List<MoodMotionEntry>();

    /// <summary>Idle clip names (in playback order) that auto-rotate while the pet is idle.</summary>
    public List<string> idleClips = new List<string>();
    /// <summary>0 = old config without an idle playlist; 1 = seeded (even if later emptied).</summary>
    public int idleSeedVersion = 0;

    /// <summary>Sit-loop bundle stems (playback order) auto-rotated while lying on the taskbar seat.</summary>
    public List<string> sitLoopClips = new List<string>();
    /// <summary>0 = old config without a sit-loop playlist; 1 = seeded (even if later emptied).</summary>
    public int sitLoopSeedVersion = 0;

    public MoodMotionEntry Find(string mood)
    {
        if (moods == null || string.IsNullOrEmpty(mood)) return null;
        foreach (var e in moods)
            if (e != null && string.Equals(e.mood, mood, StringComparison.OrdinalIgnoreCase)) return e;
        return null;
    }

    public MoodMotionEntry Ensure(string mood)
    {
        var e = Find(mood);
        if (e != null) return e;
        if (moods == null) moods = new List<MoodMotionEntry>();
        e = new MoodMotionEntry(mood);
        moods.Add(e);
        return e;
    }
}

/// <summary>
/// Function-calling / MCP tool management. `states` records enable/disable per tool name
/// (shared by both backends); `extra` holds definitions of tools installed beyond the built-ins.
/// All of this is surfaced in the DSH settings panel and projected into OpenAI tools and the
/// DSH MCP server by ToolRegistry.
/// </summary>
[Serializable]
public class ToolsConfig
{
    public List<ToolRegistry.ToolState> states = new List<ToolRegistry.ToolState>();
    public List<ExtraToolDef> extra = new List<ExtraToolDef>();
}

/// <summary>A user-installed tool definition (MCP-style name/description/JSON-schema).</summary>
[Serializable]
public class ExtraToolDef
{
    public string name = "";
    public string description = "";
    public string parameters = "{\"type\":\"object\",\"properties\":{}}";
}


/// <summary>TTS provider selection. Local口子 kept configurable per decision D6/S5.4.</summary>
[Serializable]
public class TTSConfig
{
    public bool enabled = true;
    public string provider = "deepseek"; // deepseek | local-voxd | off
    // DeepSeek TTS: leave apiKey empty to reuse the main chat key; baseUrl empty => main baseUrl.
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string apiKey = "";
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string baseUrl = "";
    public string voice = "stella";       // voice_id: stella | tide (DeepSeek)
    // Local voxd / surfcore-compatible endpoint.
    public string localBaseUrl = "http://127.0.0.1:8765";
    [DefaultValue(""), JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string localVoice = "";        // optional voice id for local endpoint
    // Volcano 豆包声音复刻 2.0 (same credentials as surfcore voice-cloud).
    public string cloudAppId = "";
    public string cloudAccessKey = "";
    public string cloudVoice = "";        // S_xxx from 控制台 > 音色库
    public string cloudBaseUrl = "https://openspeech.bytedance.com/api/v3/tts/unidirectional";
    // P0 expressiveness: pass the turn's emotion to the engine and let the user tune strength/pace.
    public bool emotionStyle = true;      // 情感语气（把 set_emotion 的情绪传给 TTS）
    public int emotionStrength = 2;       // 1 轻柔 / 2 自然 / 3 明显  (0 旧配置按 2 处理)
    public int speechRateStep = 0;        // -1 稍慢 / 0 标准 / 1 稍快
}

/// <summary>
/// Remote chat over WeChat (DSH web-profile sidecar + @xmanrui/dsh-im plugin).
/// Off by default; nothing is copied or launched until the user enables it.
/// </summary>
[Serializable]
public class WeChatConfig
{
    public bool enabled = false;
    /// <summary>Model the sidecar's DSH agent uses (deepseek-flash is the vision-capable default).</summary>
    public string model = "deepseek-flash";
    /// <summary>Reuse the pet's systemPrompt as the WeChat agent's personaPrefix.</summary>
    public bool sharePersona = true;
    /// <summary>Mirror WeChat conversations from dsh-im's session logs into chats.json (read-only).</summary>
    public bool mirrorHistory = true;
    /// <summary>Show a small HUD toast when a new WeChat reply arrives while the pet is running.</summary>
    public bool notifyOnMessage = true;
}
