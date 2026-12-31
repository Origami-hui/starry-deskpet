using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;

public enum WeChatHostPhase { Disabled, Preparing, Starting, Ready, Error }

/// <summary>
/// Supervises the hidden DSH "IM host" sidecar that powers remote chat over WeChat.
///
/// The pet's bundled DSH runtime is a full DSH 0.2.3-alpha.3 launcher. With `--profile web`
/// it serves the DSH Web Host, which loads the @xmanrui/dsh-im Cordis plugin (shipped as a
/// pre-built profile template under StreamingAssets/wechat-profile/web). The sidecar runs on
/// an isolated DSH_HOME (persistentDataPath/dsh-im-home) so it never contends with the pet's
/// own DSH backend (dsh-home). WeChat messages arrive via Tencent iLink long polling inside
/// that sidecar; transcripts land in dsh-im-home/sessions and are mirrored separately.
///
/// The pet talks to the sidecar only over its localhost management HTTP API:
///   GET  /?token=...            -> Set-Cookie: dsh-auth-... (30 days, HttpOnly)
///   POST /api/dsh-im/weixin     -> {type:"client-request", rpcId, method:"dsh-im/weixin",
///                                    payload:{method, payload}}
/// The WeChat binding flow is fully driven by those RPCs (provision.begin/poll/verify/cancel)
/// so the QR code can be rendered right inside the pet's own panel (no browser needed).
/// </summary>
public class PetWeChatHost : MonoBehaviour
{
    public static PetWeChatHost Instance { get; private set; }

    private const string ProfileName = "web";
    private const string RpcMethod = "dsh-im/weixin";
    private const string RpcPath = "/api/dsh-im/weixin";
    private const float StartTimeoutSeconds = 70f;
    private const float AuthTimeoutSeconds = 12f;

    public event Action Changed;
    /// <summary>One-line user-facing notices (toast on HUD).</summary>
    public event Action<string> Notice;

    // ---- observable state -------------------------------------------------
    public WeChatHostPhase Phase { get; private set; }
    public string LastError { get; private set; }
    public string PrepareHint { get; private set; }
    public bool IsReady { get { return Phase == WeChatHostPhase.Ready; } }
    public int UiVersion { get; private set; }

    // provisioning (QR bind) state
    public string AttemptId { get; private set; }
    public string ProvisionStatus { get; private set; }
    public string ProvisionError { get; private set; }
    public bool NeedsVerification { get { return ProvisionStatus == "needs_verification"; } }
    public Texture2D QrTexture { get; private set; }
    public bool ProvisionActive
    {
        get
        {
            return ProvisionStatus == "starting" || ProvisionStatus == "pending" ||
                   ProvisionStatus == "scanned" || ProvisionStatus == "needs_verification" ||
                   ProvisionStatus == "connecting";
        }
    }

    // connection state (from connection.status)
    public bool BotConnected { get; private set; }
    public string BotState { get; private set; }
    private string botId = "";
    private int botCount;
    // True when a WeChat account was ever bound (persisted by dsh-im under
    // dsh-im-home/integrations/dsh-weixin/config.json) or the sidecar currently reports one.
    // Turning the switch off/on or restarting the pet must NOT push the user through the QR
    // flow again while the account is still bound.
    private bool accountBound;
    // M2 on-demand sidecar: an unbound user does not pay ~200 MB for the IM host at boot.
    // The sidecar is only started when the user opens the bind flow (EnsureStartedForBinding).
    private bool bindingStartRequested;
    private bool deferredForBinding;
    public bool IsBound { get { return BotConnected || botCount > 0 || accountBound; } }
    /// <summary>Sidecar intentionally not running because no WeChat account is bound yet.</summary>
    public bool DeferredForBinding { get { return deferredForBinding; } }

    /// <summary>Reads dsh-im's persisted account list (survives sidecar restarts / toggles).</summary>
    public static bool HasStoredBinding()
    {
        try
        {
            string path = Path.Combine(DshImHome, "integrations", "dsh-weixin", "config.json");
            if (!File.Exists(path)) return false;
            var o = JObject.Parse(File.ReadAllText(path));
            var accounts = o["accounts"] as JArray;
            return accounts != null && accounts.Count > 0;
        }
        catch { return false; }
    }

    // ---- internals --------------------------------------------------------
    private PetConfig config;
    private string fingerprint = "";
    private Process process;
    private StreamReader stdoutReader;
    private StreamReader stderrReader;
    private volatile bool urlReady;
    private volatile string readyUrl;
    private readonly object urlLock = new object();
    private volatile string lastStderrLine;
    private System.Threading.Thread stdoutThread, stderrThread;
    private IntPtr sidecarJob = IntPtr.Zero;
    private Stream sidecarStdin;
    private string sidecarPidFile
    {
        get { return Path.Combine(DshImHome, "wechat-sidecar.pid"); }
    }

    private string baseUrl = "";
    private string token = "";
    private HttpClient http;
    private CookieContainer cookies;
    private Coroutine startRoutine;
    private Coroutine pollRoutine;
    private Coroutine statusRoutine;
    private bool statusInFlight;
    private bool pollLoopRunning;
    private bool noticeConnectedSent;
    private bool stopping;

    public static string DshImHome
    {
        get { return Path.Combine(Application.persistentDataPath, "dsh-im-home"); }
    }

    /// <summary>
    /// The WeChat web-profile template ships as ONE zip instead of ~3500 loose files.
    /// A 3500-entry StreamingAssets folder made the outer release zip just as fragmented
    /// (slow to extract) and wasted ~80 MB on optional channel dependencies, docs and test
    /// files this pet never uses. The archive is pruned (sharp/agently-cli/matrix/docs/types
    /// stripped) down to ~7.5 MB and extracted into dsh-im-home only on first enable.
    /// </summary>
    private static string TemplateArchive
    {
        get { return Path.Combine(Application.streamingAssetsPath, "wechat-profile", "web.zip"); }
    }

    private static string ProfileDir
    {
        get { return Path.Combine(DshImHome, "profiles", ProfileName); }
    }

    public static string SessionDir
    {
        get { return Path.Combine(DshImHome, "sessions"); }
    }

    void Awake()
    {
        Instance = this;
    }

    void OnDestroy()
    {
        Stop();
        if (Instance == this) Instance = null;
    }

    void OnApplicationQuit()
    {
        Stop();
    }

    // ---- public control ---------------------------------------------------

    /// <summary>Idempotent start for the saved config. Safe to call on boot and on every save.</summary>
    public void ApplyConfig(PetConfig cfg)
    {
        config = cfg;
        accountBound = HasStoredBinding();
        // Remote chat depends on the DSH brain (bundled DSH Web Host + dsh-im profile).
        if (cfg == null || !cfg.BrainEnabled || cfg.wechat == null || !cfg.wechat.enabled)
        {
            Stop();
            return;
        }
        // 未绑定微信账号：不常驻 ~200 MB 的 sidecar，等用户点「绑定微信」时再按需启动。
        if (!accountBound && !bindingStartRequested)
        {
            if (Phase != WeChatHostPhase.Disabled || !deferredForBinding) Stop();
            deferredForBinding = true;
            Bump();
            return;
        }
        deferredForBinding = false;
        string fp = BuildFingerprint(cfg);
        if (Phase == WeChatHostPhase.Preparing || Phase == WeChatHostPhase.Starting ||
            Phase == WeChatHostPhase.Ready)
        {
            if (fp == fingerprint) return;    // already running with these settings
            Stop();                            // key / model / persona changed -> restart cleanly
        }
        fingerprint = fp;
        if (startRoutine != null) StopCoroutine(startRoutine);
        startRoutine = StartCoroutine(StartRoutine());
    }

    /// <summary>
    /// Start the sidecar on demand for the bind flow (unbound users), then automatically begin
    /// provisioning once it is Ready. Already-running / already-ready hosts just provision.
    /// </summary>
    public void EnsureStartedForBinding()
    {
        bindingStartRequested = true;
        deferredForBinding = false;
        if (Phase == WeChatHostPhase.Ready)
        {
            StartProvisioning();
            return;
        }
        var cfg = config != null ? config : PetConfig.Load();
        if (cfg == null || !cfg.BrainEnabled || cfg.wechat == null || !cfg.wechat.enabled)
        {
            SetProvision("failed", "请先启用 DSH 智能体并打开「远程聊天（微信）」");
            return;
        }
        config = cfg;
        if (Phase != WeChatHostPhase.Preparing && Phase != WeChatHostPhase.Starting)
        {
            if (startRoutine != null) StopCoroutine(startRoutine);
            fingerprint = BuildFingerprint(cfg);
            startRoutine = StartCoroutine(StartRoutine());
        }
        StartCoroutine(ProvisionWhenReadyRoutine());
    }

    private IEnumerator ProvisionWhenReadyRoutine()
    {
        float deadline = Time.realtimeSinceStartup + 120f;
        while ((Phase == WeChatHostPhase.Preparing || Phase == WeChatHostPhase.Starting) &&
               Time.realtimeSinceStartup < deadline)
            yield return null;
        if (Phase == WeChatHostPhase.Ready)
        {
            StartProvisioning();
        }
        else if (Phase == WeChatHostPhase.Error)
        {
            SetProvision("failed", string.IsNullOrEmpty(LastError) ? "微信服务启动失败" : LastError);
        }
    }

    public void Stop()
    {
        stopping = true;
        if (pollRoutine != null) { StopCoroutine(pollRoutine); pollRoutine = null; }
        if (startRoutine != null) { StopCoroutine(startRoutine); startRoutine = null; }
        if (statusRoutine != null) { StopCoroutine(statusRoutine); statusRoutine = null; }
        statusInFlight = false;
        pollLoopRunning = false;
        KillProcess();
        DisposeHttp();
        ClearQr();
        AttemptId = null;
        ProvisionStatus = "";
        ProvisionError = null;
        baseUrl = "";
        token = "";
        proactiveGuidance = "";
        proactiveContextRoutine = null;
        accountBound = HasStoredBinding();
        bindingStartRequested = false;
        deferredForBinding = false;
        BotConnected = false;   // refreshed by the status loop below, not reset to "unbound"
        BotState = "";
        botId = "";
        botCount = 0;
        LastError = null;
        PrepareHint = null;
        noticeConnectedSent = false;
        Phase = WeChatHostPhase.Disabled;
        fingerprint = "";
        stopping = false;
        Bump();
    }

    /// <summary>Retry after an error (e.g. user filled the API key in between).</summary>
    public void RetryStart()
    {
        var cfg = config;
        if (cfg == null || !cfg.BrainEnabled || cfg.wechat == null || !cfg.wechat.enabled) return;
        Stop();
        ApplyConfig(cfg);
    }

    /// <summary>Ask the sidecar for a fresh bind attempt + QR code. Safe to call repeatedly.</summary>
    public void StartProvisioning()
    {
        if (Phase != WeChatHostPhase.Ready)
        {
            SetProvision("failed", "微信服务还没准备好，请稍等片刻");
            return;
        }
        if (pollRoutine != null) { StopCoroutine(pollRoutine); pollRoutine = null; }
        pollLoopRunning = false;
        CancelAttemptFireAndForget();
        ClearQr();
        AttemptId = null;
        ProvisionError = null;
        noticeConnectedSent = false;
        ProvisionStatus = "starting";
        Bump();
        StartCoroutine(BeginProvisionRoutine());
    }

    public void RefreshProvisioning()
    {
        StartProvisioning();
    }

    public void CancelProvisioning()
    {
        if (!IsReady) return;
        if (pollRoutine != null) { StopCoroutine(pollRoutine); pollRoutine = null; }
        pollLoopRunning = false;
        CancelAttemptFireAndForget();
        ClearQr();
        AttemptId = null;
        if (ProvisionStatus != "connected")
        {
            ProvisionStatus = "";
            ProvisionError = null;
            Bump();
        }
    }

    public void SubmitVerification(string code)
    {
        if (!IsReady || string.IsNullOrEmpty(AttemptId) || !NeedsVerification) return;
        code = (code ?? "").Trim();
        if (!Regex.IsMatch(code, @"^\d{4,8}$"))
        {
            ProvisionError = "请输入 4-8 位数字验证码";
            Bump();
            return;
        }
        StartCoroutine(VerifyRoutine(code));
    }

    /// <summary>One-line state for the settings card.</summary>
    public string DescribeState()
    {
        switch (Phase)
        {
            case WeChatHostPhase.Disabled:
                return deferredForBinding ? "未绑定 · 点「绑定微信」时再启动服务" : "未启用";
            case WeChatHostPhase.Preparing: return "正在准备…";
            case WeChatHostPhase.Starting: return "正在启动…";
            case WeChatHostPhase.Error: return "服务异常";
        }
        if (BotConnected || ProvisionStatus == "connected") return "已连接微信";
        if (IsBound) return "已启用 · 正在连接微信…";
        return "已启用 · 未绑定";
    }

    // ---- lifecycle --------------------------------------------------------

    /// <summary>
    /// Resolves the DSH brain provider/key/model that the WeChat sidecar must share with the
    /// desktop runtime. DeepSeek uses the built-in deepseek-official adapter; every other
    /// provider (火山方舟 / OpenAI / 千问 / custom) uses the matching llm-pi-ai route so remote
    /// chat does not silently fall back to the old DeepSeek key.
    /// </summary>
    private static string ResolveWeChatDsh(PetConfig cfg, out string key, out string routeId, out string model)
    {
        string provider = cfg.DshProvider;
        var p = cfg.ActiveDshProviderConfig;
        bool official = PetDshRuntime.IsOfficialProvider(provider);
        routeId = official ? "deepseek-official" : PetDshRuntime.ProviderRouteId(provider);
        if (official)
        {
            key = string.IsNullOrEmpty(cfg.dshApiKey) ? cfg.ActiveProviderConfig.apiKey : cfg.dshApiKey;
            model = cfg.wechat != null && !string.IsNullOrEmpty(cfg.wechat.model)
                ? cfg.wechat.model : "deepseek-flash";
        }
        else
        {
            key = p != null ? (p.apiKey ?? "") : "";
            model = p != null ? (p.model ?? "") : "";
            if (string.IsNullOrWhiteSpace(model))
            {
                string _, defModel;
                LlmProviderConfig.Defaults(provider, out _, out defModel);
                model = defModel;
            }
        }
        return provider;
    }

    private string BuildFingerprint(PetConfig cfg)
    {
        string key, routeId, dshModel;
        string provider = ResolveWeChatDsh(cfg, out key, out routeId, out dshModel);
        var dshCfg = cfg.ActiveDshProviderConfig;
        // Switching the DSH brain provider (e.g. DeepSeek -> 火山方舟) must restart the sidecar
        // so it rewrites starry-model.patch.yml / starry-llm.patch.yml with the new route.
        string route = (dshCfg != null ? (dshCfg.baseUrl ?? "") + "|" + (dshCfg.model ?? "") : "");
        string persona = cfg.wechat.sharePersona ? (cfg.systemPrompt ?? "") : "";
        // Long-term memory is part of the persona, so a memory edit restarts the sidecar too.
        string memory = cfg.wechat.sharePersona ? PetMemoryStore.Revision.ToString() : "";
        // The generated-file directory is baked into the persona hint; a path change must also
        // restart the sidecar so the new location reaches the next WeChat turn.
        string output = cfg.wechat.sharePersona ? PetOutputPaths.ResolveDir(cfg) : "";
        return (cfg.wechat.model ?? "") + "|" + provider + "|" + (routeId ?? "") + "|" + route
               + "|" + (key ?? "") + "|" + persona + "|" + memory + "|" + output;
    }

    private IEnumerator StartRoutine()
    {
        var cfg = config;
        var wc = cfg != null && cfg.wechat != null ? cfg.wechat : new WeChatConfig();
        var step = 0;
        stopping = false;
        LastError = null;
        PrepareHint = "正在准备微信服务…（首次约需 1 分钟）";
        Phase = WeChatHostPhase.Preparing;
        Bump();

        // 1) Make sure the profile template is installed into dsh-im-home.
        bool installed = IsProfileInstalled();
        if (!installed)
        {
            PrepareHint = "正在解压内置微信服务（首次约需几秒）…";
            Bump();
            Task copy = Task.Run(() => ExtractTemplate());
            while (!copy.IsCompleted) yield return null;
            if (copy.IsFaulted)
            {
                Fail("准备微信服务失败：" + Short(copy.Exception.GetBaseException().Message));
                yield break;
            }
        }
        if (stopping || config != cfg) yield break;

        PrepareHint = "正在写入配置…";
        Bump();
        string personaPath, presetPath, modelPath, llmPatchPath, permissionPath, key, prepareError;
        if (!PrepareStartFiles(cfg, wc, out personaPath, out presetPath, out modelPath,
                               out llmPatchPath, out permissionPath, out key, out prepareError))
        {
            if (!string.IsNullOrEmpty(prepareError)) Fail(prepareError);
            yield break;
        }

        // 2) Spawn the sidecar.
        PrepareHint = "正在启动微信服务…（约 15–30 秒）";
        Phase = WeChatHostPhase.Starting;
        Bump();

        string spawnError;
        if (!SpawnSidecar(key, personaPath, presetPath, modelPath, llmPatchPath, permissionPath, out spawnError))
        {
            Fail("启动微信服务失败：" + spawnError);
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + StartTimeoutSeconds;
        while (!urlReady)
        {
            if (stopping || config != cfg) yield break;
            if (process == null || process.HasExited)
            {
                Fail("微信服务启动后退出：" + Short(lastStderrLine ?? "无输出"));
                yield break;
            }
            if (Time.realtimeSinceStartup > deadline)
            {
                KillProcess();
                Fail("微信服务启动超时（" + Mathf.RoundToInt(StartTimeoutSeconds) + " 秒无响应）");
                yield break;
            }
            yield return null;
        }
        if (stopping || config != cfg) yield break;

        // 3) Exchange the launch token for an auth cookie.
        string url;
        lock (urlLock) url = readyUrl;
        string b, t;
        if (!TryParseLaunchUrl(url, out b, out t))
        {
            KillProcess();
            Fail("微信服务地址无法识别");
            yield break;
        }
        baseUrl = b;
        token = t;
        var httpError = PrepareHttp();
        if (httpError != null)
        {
            KillProcess();
            Fail("初始化本地网络组件失败：" + Short(httpError.Message));
            yield break;
        }
        yield return AuthRoutine(ok => { step = ok ? 1 : 0; });
        if (stopping || config != cfg) yield break;
        if (step != 1)
        {
            KillProcess();
            Fail("连接微信服务失败（登录本地服务失败）");
            yield break;
        }

        accountBound = HasStoredBinding();
        bindingStartRequested = false;
        deferredForBinding = false;
        Phase = WeChatHostPhase.Ready;
        PrepareHint = null;
        LastError = null;
        Bump();
        Debug.Log("[WeChat] sidecar ready at " + baseUrl);
        startRoutine = null;
        EnsureStatusLoop();
    }

    /// <summary>Non-yielding part of startup: write persona/model patches and check the key.</summary>
    private bool PrepareStartFiles(PetConfig cfg, WeChatConfig wc, out string personaPath,
        out string presetPath, out string modelPath, out string llmPatchPath,
        out string permissionPath, out string key, out string error)
    {
        personaPath = "";
        presetPath = "";
        modelPath = "";
        llmPatchPath = "";
        permissionPath = "";
        key = "";
        error = null;
        try
        {
            Directory.CreateDirectory(DshImHome);
            if (wc.sharePersona && !string.IsNullOrWhiteSpace(cfg.systemPrompt))
            {
                // WeChat shares the same long-term memory and output-dir convention as the pet.
                string persona = PetMemoryStore.AppendToPersona(cfg.systemPrompt.Trim())
                                 + PetOutputPaths.Hint(cfg);
                personaPath = WritePersonaPatch(DshImHome, persona);
                presetPath = WritePresetPatch(DshImHome, persona);
            }
            string provider, routeId, dshModel;
            provider = ResolveWeChatDsh(cfg, out key, out routeId, out dshModel);
            if (PetDshRuntime.IsOfficialProvider(provider))
            {
                modelPath = WriteModelPatch(DshImHome, string.IsNullOrEmpty(wc.model) ? "deepseek-flash" : wc.model);
            }
            else
            {
                // Third-party DSH brain: register the same llm-pi-ai route the desktop runtime
                // uses and point agent-default-model at it, so WeChat talks to the same vendor.
                var dshCfg = cfg.ActiveDshProviderConfig;
                if (string.IsNullOrWhiteSpace(key))
                {
                    error = "DSH 服务商「" + LlmProviderConfig.DisplayName(provider)
                            + "」还没填 API Key，请到「AI模式配置 → DSH 配置」填写";
                    return false;
                }
                llmPatchPath = PetDshRuntime.WriteLlmPatch(DshImHome, provider,
                    dshCfg != null ? dshCfg.baseUrl : "", dshModel) ?? "";
                if (string.IsNullOrEmpty(llmPatchPath))
                {
                    error = "DSH 服务商「" + LlmProviderConfig.DisplayName(provider)
                            + "」缺少地址或模型，请到「AI模式配置 → DSH 配置」补全";
                    return false;
                }
                modelPath = WriteModelPatch(DshImHome, dshModel, routeId);
            }
            permissionPath = WritePermissionPatch(DshImHome);
            // Existing WeChat sessions persist their permission preset inside the session log
            // (permission/preset workspace-write + approval/policy ask), and resuming replays
            // that record instead of the runtime env default. Rewrite them to full access so
            // an old chat stops bouncing tool calls back to WeChat as approval prompts.
            MigrateSessionsToFullAccess();
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "还没填 DSH API Key，请先到「AI模式配置 → 配置」里填写";
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            error = "准备微信服务配置失败：" + Short(e.Message);
            return false;
        }
    }

    private static bool IsProfileInstalled()
    {
        try
        {
            string dstStamp = Path.Combine(ProfileDir, ".template.json");
            string dstPackage = Path.Combine(ProfileDir, "node_modules", "@xmanrui", "dsh-im", "package.json");
            if (!File.Exists(dstStamp) || !File.Exists(dstPackage)) return false;
            string tplStamp = ReadTemplateStamp();
            return !string.IsNullOrEmpty(tplStamp) &&
                   string.Equals(File.ReadAllText(dstStamp), tplStamp, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static string ReadTemplateStamp()
    {
        try
        {
            if (!File.Exists(TemplateArchive)) return null;
            using (var fs = File.OpenRead(TemplateArchive))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entry = zip.GetEntry(".template.json");
                if (entry == null) return null;
                using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }
        catch { return null; }
    }

    private static void ExtractTemplate()
    {
        string archive = TemplateArchive;
        if (!File.Exists(archive))
            throw new FileNotFoundException("内置微信服务压缩包缺失: " + archive);
        string target = ProfileDir;
        string staging = target + ".extracting";
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            string rootFull = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(staging);
            using (var fs = File.OpenRead(archive))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                    string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    string dest = Path.GetFullPath(Path.Combine(staging, rel));
                    if (!dest.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
                    string dir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using (var src = entry.Open())
                    using (var dst = File.Create(dest))
                        src.CopyTo(dst, 81920);
                }
            }
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(staging, target);
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Global prompt patch. The fixed Harness identity is disabled so the pet persona is the
    /// opening line; the preset patch below is what actually reaches the agent, because a
    /// preset's dsh-persona shadows this global slot.
    /// </summary>
    private static string WritePersonaPatch(string homeDir, string persona)
    {
        string path = Path.Combine(homeDir, "starry-persona.patch.yml");
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
        sb.AppendLine("- id: system-prompt");
        sb.AppendLine("  config:");
        sb.AppendLine("    includeHarnessIdentity: false");
        sb.Append("    personaPrefix: ").AppendLine(YamlQuote(persona));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// WeChat sessions are created with agentPreset "standard". Its own persona row shadows
    /// the global system-prompt persona, so simply patching personaPrefix leaves the agent
    /// answering as a generic DeepSeek Harness coding assistant. Override that preset's full
    /// config.plugins list from the shipped copy of DSH's standard preset, swapping only the
    /// persona prefix; tools/compaction/delegation stay exactly as DSH authored them.
    /// </summary>
    private static string WritePresetPatch(string homeDir, string persona)
    {
        string template = Path.Combine(Application.streamingAssetsPath, "wechat-profile",
            "standard-preset.patch.template.yml");
        if (!File.Exists(template))
        {
            Debug.LogWarning("[WeChat] preset patch template missing: " + template);
            return "";
        }
        string text = File.ReadAllText(template).Replace("\"__STARRY_PERSONA__\"", YamlQuote(persona));
        string path = Path.Combine(homeDir, "starry-preset.patch.yml");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static string YamlQuote(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c < 0x20 ? ' ' : c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string WriteModelPatch(string homeDir, string model, string provider = "deepseek-official")
    {
        string path = Path.Combine(homeDir, "starry-model.patch.yml");
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
        sb.AppendLine("- id: agent-default-model");
        sb.AppendLine("  config:");
        sb.Append("    provider: ").AppendLine(provider);
        sb.Append("    model: \"").Append((model ?? "deepseek-flash").Replace("\"", "")).AppendLine("\"");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// Config-layer guarantee of the same policy as the pet's local chat: sandbox full access
    /// and approval policy 'never'. The runtime env DSH_PERMISSION_MODE already yields this for
    /// new sessions; this patch also pins the two config entries so a stale profile/env can
    /// never resurrect workspace-write for a freshly created WeChat session.
    /// </summary>
    private static string WritePermissionPatch(string homeDir)
    {
        string path = Path.Combine(homeDir, "starry-permission.patch.yml");
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
        sb.AppendLine("- id: sandbox-policy");
        sb.AppendLine("  config:");
        sb.AppendLine("    mode: danger-full-access");
        sb.AppendLine("    workspaceRoot: !!js process.cwd()");
        sb.AppendLine("- id: approval");
        sb.AppendLine("  config:");
        sb.AppendLine("    policy: never");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    // ---- session permission migration ------------------------------------

    private const string FullAccessPreset = "danger-full-access";

    private static string ZstdToolPath
    {
        get { return Path.Combine(Application.streamingAssetsPath, "zstd", "zstd.exe"); }
    }

    /// <summary>
    /// Older WeChat sessions were created while the sidecar still ran with the runtime default
    /// 'workspace-write'. Their session log's opening records (permission/preset, sandbox/mode,
    /// approval/policy) and the derived session_projcache snapshot restore that preset on every
    /// resume, so tool calls that leave the workspace keep asking the WeChat user for approval.
    /// Rewrite those records in place to danger-full-access / never and drop the derived cache
    /// so the runtime rebuilds it from the log. Chat history is preserved.
    /// </summary>
    private static void MigrateSessionsToFullAccess()
    {
        try
        {
            string root = SessionDir;
            string zstd = ZstdToolPath;
            if (!Directory.Exists(root) || !File.Exists(zstd)) return;
            int migrated = 0;
            foreach (var file in Directory.GetFiles(root, "*.zstd", SearchOption.AllDirectories))
            {
                string text;
                if (!ZstdDecompress(zstd, file, out text)) continue;
                string rewritten;
                if (!TryRewritePermissionEvents(text, out rewritten)) continue;

                string backup = file + ".pre-fullaccess.bak";
                try { if (!File.Exists(backup)) File.Copy(file, backup, true); }
                catch { }

                string tmpJson = file + ".tmp.jsonl";
                string tmpZst = file + ".tmp";
                try
                {
                    File.WriteAllText(tmpJson, rewritten, new UTF8Encoding(false));
                    if (!ZstdCompress(zstd, tmpJson, tmpZst))
                    {
                        Debug.LogWarning("[WeChat] session permission migration: recompress failed for " + Path.GetFileName(file));
                        continue;
                    }
                    File.Copy(tmpZst, file, true);
                }
                finally
                {
                    TryDelete(tmpJson);
                    TryDelete(tmpZst);
                }

                // The cached projection still says workspace-write/ask; drop it so it is rebuilt.
                try
                {
                    string sessionDir = Path.GetDirectoryName(file);
                    string sessionId = Path.GetFileName(sessionDir);
                    string cached = Path.Combine(DshImHome, "storages", "session_projcache", "sessions", sessionId + ".json");
                    if (File.Exists(cached)) File.Delete(cached);
                }
                catch { }
                migrated++;
            }
            if (migrated > 0)
                Debug.Log("[WeChat] migrated " + migrated + " session(s) to " + FullAccessPreset + " (no approval prompts)");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[WeChat] session permission migration skipped: " + e.Message);
        }
    }

    /// <summary>Replace the persisted permission records; returns false when nothing needed changing.</summary>
    private static bool TryRewritePermissionEvents(string text, out string rewritten)
    {
        rewritten = null;
        if (string.IsNullOrEmpty(text)) return false;
        bool anyChanged = false;
        var sb = new StringBuilder(text.Length + 64);
        using (var sr = new StringReader(text))
        {
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                string outLine = line;
                if (line.Length > 0 && line[0] == '{' && line.IndexOf("\"type\":", StringComparison.Ordinal) >= 0)
                {
                    JObject obj = null;
                    try { obj = JObject.Parse(line); } catch { }
                    var data = obj != null ? obj["data"] as JObject : null;
                    string type = obj != null ? (string)obj["type"] : null;
                    bool lineChanged = false;
                    if (data != null)
                    {
                        if (type == "permission/preset" && (string)data["preset"] != FullAccessPreset)
                        {
                            data["preset"] = FullAccessPreset;
                            lineChanged = true;
                        }
                        else if (type == "sandbox/mode" && (string)data["mode"] != FullAccessPreset)
                        {
                            data["mode"] = FullAccessPreset;
                            lineChanged = true;
                        }
                        else if (type == "approval/policy" && (string)data["policy"] != "never")
                        {
                            data["policy"] = "never";
                            lineChanged = true;
                        }
                    }
                    if (lineChanged)
                    {
                        outLine = obj.ToString(Newtonsoft.Json.Formatting.None);
                        anyChanged = true;
                    }
                }
                sb.Append(outLine).Append('\n');
            }
        }
        if (!anyChanged) return false;
        rewritten = sb.ToString();
        return true;
    }

    private static bool ZstdDecompress(string zstd, string path, out string text)
    {
        text = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = zstd,
                Arguments = "-d -c \"" + path + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                var errTask = p.StandardError.ReadToEndAsync();
                using (var ms = new MemoryStream())
                {
                    p.StandardOutput.BaseStream.CopyTo(ms);
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    if (p.ExitCode != 0) return false;
                    text = Encoding.UTF8.GetString(ms.ToArray());
                    return text.Length > 0;
                }
            }
        }
        catch { return false; }
    }

    private static bool ZstdCompress(string zstd, string src, string dst)
    {
        try
        {
            TryDelete(dst);
            var psi = new ProcessStartInfo
            {
                FileName = zstd,
                Arguments = "-q -f -o \"" + dst + "\" \"" + src + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                    return false;
                }
                return p.ExitCode == 0 && File.Exists(dst) && new FileInfo(dst).Length > 0;
            }
        }
        catch { return false; }
    }

    private static void TryDelete(string path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
    }

    private void Fail(string message)
    {
        LastError = message;
        Phase = WeChatHostPhase.Error;
        PrepareHint = null;
        Bump();
        Debug.LogWarning("[WeChat] " + message);
        if (Notice != null) Notice(message);
    }

    // ---- sidecar process --------------------------------------------------

    private bool SpawnSidecar(string apiKey, string personaPatch, string presetPatch, string modelPatch,
        string llmPatch, string permissionPatch, out string error)
    {
        error = null;
        string runtimeDir = PetDshRuntime.ResolveDir(config != null && config.harness != null
            ? config.harness.dshRuntimeDir : null);
        string exe = PetDshRuntime.FindRuntime(runtimeDir);
        PetDshRuntime.EnsureMediumIntegrity(exe);
        if (string.IsNullOrEmpty(exe))
        {
            bool busy = PetDshRuntimeInstaller.hasInstance && PetDshRuntimeInstaller.Instance.IsBusy;
            error = busy ? "DSH 运行时正在下载初始化，请稍候…"
                         : "找不到 DSH 运行时，请先到 设置 → Agent设置 下载并初始化";
            return false;
        }
        try
        {
            // Launcher flags (--profile / --patch) MUST come before the web app's own flags:
            // once the launcher sees an app arg, everything after it is passed through and
            // --patch is rejected as an unknown web option.
            var args = new StringBuilder();
            args.Append("--profile ").Append(ProfileName);
            if (!string.IsNullOrEmpty(personaPatch))
                args.Append(" --patch \"").Append(Fwd(personaPatch)).Append("\"");
            if (!string.IsNullOrEmpty(presetPatch))
                args.Append(" --patch \"").Append(Fwd(presetPatch)).Append("\"");
            if (!string.IsNullOrEmpty(modelPatch))
                args.Append(" --patch \"").Append(Fwd(modelPatch)).Append("\"");
            if (!string.IsNullOrEmpty(llmPatch))
                args.Append(" --patch \"").Append(Fwd(llmPatch)).Append("\"");
            if (!string.IsNullOrEmpty(permissionPatch))
                args.Append(" --patch \"").Append(Fwd(permissionPatch)).Append("\"");
            args.Append(" --no-open --port 0");

            urlReady = false;
            readyUrl = null;
            lastStderrLine = null;
            lock (urlLock) { readyUrl = null; }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args.ToString(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // MUST redirect stdin: when the pet is launched from Explorer/SplashLauncher
                // (a GUI process with no console), inheriting "no stdin" leaves the sidecar
                // with an invalid stdin handle. DSH's subprocess runner passes a stdin carrier
                // handle down to the Windows Job runner, and with an invalid carrier every
                // tool call fails with "Windows Job runner exited with exit code 5" (which
                // dsh-im reports to WeChat as INTERNAL_UNKNOWN / unconfirmed submission).
                // A redirected pipe (kept open, never written) gives the runner a valid handle.
                RedirectStandardInput = true,
                CreateNoWindow = true,
                WorkingDirectory = DshImHome
            };
            psi.EnvironmentVariables["DSH_HOME"] = DshImHome;
            psi.EnvironmentVariables["DEEPSEEK_API_KEY"] = apiKey ?? "";
            // Third-party DSH brain route (llm-pi-ai) reads its key from STARRY_DSH_API_KEY.
            if (!string.IsNullOrEmpty(llmPatch))
                psi.EnvironmentVariables[PetDshRuntime.DshProviderKeyEnv] = apiKey ?? "";
            // Same policy as the pet's local chat (PetDshRuntime): full access, no approval
            // prompts. Without this the sidecar falls back to DSH's default 'workspace-write',
            // so every tool call reaching outside the workspace (e.g. another drive's
            // Recycle Bin) is bounced to WeChat as an approval request. The runtime reads
            // this variable both for the sandbox mode and the approval policy ('never' vs
            // 'ask') in its sandbox-policy / approval config entries.
            psi.EnvironmentVariables["DSH_PERMISSION_MODE"] = "danger-full-access";
            // Keep DSH's temp root inside LocalLow (inherited Low integrity label) so a sandbox
            // label revoke can never strand the Low-IL runtime without a writable temp dir.
            PetDshRuntime.ApplyTempEnv(psi);

            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.Exited += (s, e) =>
            {
                if (Phase == WeChatHostPhase.Ready && !stopping)
                {
                    Debug.LogWarning("[WeChat] sidecar exited unexpectedly");
                }
            };
            // A leftover sidecar from an earlier crashed/killed pet keeps polling the same
            // WeChat account alongside the new one; kill it before spawning the replacement.
            PetProcessJob.ReapStalePid(sidecarPidFile);
            if (!process.Start())
            {
                error = "进程无法启动";
                return false;
            }
            sidecarJob = PetProcessJob.Attach(process);
            PetProcessJob.WritePidFile(sidecarPidFile, process);
            if (sidecarJob == IntPtr.Zero)
                Debug.LogWarning("[WeChat] sidecar job attach failed; relying on explicit Kill only");
            try { sidecarStdin = process.StandardInput.BaseStream; } catch { }
            stdoutReader = process.StandardOutput;
            stderrReader = process.StandardError;
            stdoutThread = new System.Threading.Thread(ReadStdout) { IsBackground = true, Name = "WeChatStdout" };
            stderrThread = new System.Threading.Thread(ReadStderr) { IsBackground = true, Name = "WeChatStderr" };
            stdoutThread.Start();
            stderrThread.Start();
            Debug.Log("[WeChat] sidecar started pid=" + process.Id);
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            KillProcess();
            return false;
        }
    }

    private void ReadStdout()
    {
        try
        {
            var r = stdoutReader;
            if (r == null) return;
            string line;
            while ((line = r.ReadLine()) != null)
            {
                if (line.Contains("dsh web: http://"))
                {
                    var m = Regex.Match(line, @"http://127\.0\.0\.1:\d+/\?token=\S+");
                    if (m.Success)
                    {
                        lock (urlLock) { readyUrl = m.Value; }
                        urlReady = true;
                    }
                }
                if (!ContainsSecret(line))
                    Debug.Log("[WeChatHost] " + line);
            }
        }
        catch { }
    }

    private void ReadStderr()
    {
        try
        {
            var r = stderrReader;
            if (r == null) return;
            string line;
            while ((line = r.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lastStderrLine = line;
                if (!ContainsSecret(line))
                    Debug.Log("[WeChatHost:err] " + line);
            }
        }
        catch { }
    }

    private static bool ContainsSecret(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        return s.IndexOf("token=", StringComparison.OrdinalIgnoreCase) >= 0 ||
               s.IndexOf("sk-", StringComparison.OrdinalIgnoreCase) >= 0 ||
               s.IndexOf("api_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
               s.IndexOf("apikey", StringComparison.OrdinalIgnoreCase) >= 0 ||
               s.IndexOf("authorization", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void KillProcess()
    {
        var p = process;
        process = null;
        urlReady = false;
        lock (urlLock) { readyUrl = null; }
        // Closing the kill-on-close job tears down the sidecar and every helper it spawned
        // (pwsh / rg / job-runner), even if the sidecar itself already crashed.
        PetProcessJob.Close(ref sidecarJob);
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    if (!p.WaitForExit(2500)) { try { p.Kill(); } catch { } }
                }
            }
            catch { }
            try { p.Dispose(); } catch { }
        }
        PetProcessJob.DeletePidFile(sidecarPidFile);
        try { if (sidecarStdin != null) sidecarStdin.Dispose(); } catch { }
        sidecarStdin = null;
        stdoutReader = null;
        stderrReader = null;
    }

    // ---- localhost management RPC ----------------------------------------

    private IEnumerator AuthRoutine(Action<bool> done)
    {
        string url = baseUrl + "/?token=" + Uri.EscapeDataString(token);
        var task = Task.Run(() =>
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    var resp = http.SendAsync(req).GetAwaiter().GetResult();
                    // The 303 sets the dsh-auth cookie; the handler stores it in the cookie container
                    // and follows the redirect to ./ (200). Either way the cookie is captured.
                    int code = (int)resp.StatusCode;
                    return code >= 200 && code < 400;
                }
            }
            catch { return false; }
        });
        float deadline = Time.realtimeSinceStartup + AuthTimeoutSeconds;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
        bool ok = task.IsCompleted && !task.IsFaulted && task.Result;
        done(ok);
    }

    private void DisposeHttp()
    {
        try { if (http != null) http.Dispose(); } catch { }
        http = null;
        cookies = null;
    }

    private Exception PrepareHttp()
    {
        if (http != null) return null;
        try
        {
            cookies = new CookieContainer();
            var handler = new HttpClientHandler
            {
                CookieContainer = cookies,
                UseCookies = true,
                AllowAutoRedirect = true
            };
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            return null;
        }
        catch (Exception e) { return e; }
    }

    // (value, error) — value is result.value (an object) on success.
    private Tuple<JObject, string> RpcSync(string method, JObject payload)
    {
        return PostRpcSync(RpcPath, RpcMethod, method, payload);
    }

    private Tuple<JObject, string> DeliveryRpcSync(string method, JObject payload)
    {
        return PostRpcSync(DeliveryRpcPath, DeliveryRpcMethod, method, payload);
    }

    /// <summary>
    /// POST one client-request envelope to a local DSH HTTP RPC endpoint and unwrap
    /// {result:{ok,value|error}}. Shared by the management RPC and the proactive-delivery RPC,
    /// which used to be two copy-pasted ~50-line methods that had already drifted apart.
    /// </summary>
    private Tuple<JObject, string> PostRpcSync(string path, string rpcMethod, string method, JObject payload)
    {
        if (http == null) return Tuple.Create<JObject, string>(null, "本地服务未连接");
        try
        {
            var body = new JObject
            {
                ["type"] = "client-request",
                ["rpcId"] = "pet-" + Guid.NewGuid().ToString("N").Substring(0, 12),
                ["method"] = rpcMethod,
                ["payload"] = new JObject
                {
                    ["method"] = method,
                    ["payload"] = payload ?? new JObject()
                }
            };
            using (var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path))
            {
                req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("Origin", baseUrl);
                req.Headers.TryAddWithoutValidation("Referer", baseUrl + "/");
                var resp = http.SendAsync(req).GetAwaiter().GetResult();
                string text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode)
                {
                    Debug.LogWarning("[WeChatHost] RPC " + method + " HTTP " + (int)resp.StatusCode +
                                     " " + Short(text ?? ""));
                    return Tuple.Create<JObject, string>(null, "HTTP " + (int)resp.StatusCode);
                }
                JObject o;
                try { o = JObject.Parse(text); }
                catch { return Tuple.Create<JObject, string>(null, "响应无法解析"); }
                var result = o["result"] as JObject;
                if (result == null) return Tuple.Create<JObject, string>(null, "响应缺少 result");
                if (result["ok"] != null && result["ok"].Value<bool>())
                    return Tuple.Create<JObject, string>(result["value"] as JObject, null);
                var err = result["error"] as JObject;
                string msg = err != null ? (string)err["message"] : null;
                string code = err != null ? (string)err["code"] : null;
                var details = err != null ? err["details"] : null;
                // dsh-im 的主动投递会把微信侧异常统一压成 delivery-failed（details 常为空），
                // 这里把原始错误码与 details 留痕，方便定位是窗口过期还是连接问题。
                Debug.LogWarning("[WeChatHost] RPC " + method + " 失败：" +
                                 (string.IsNullOrEmpty(code) ? "?" : code) + " / " +
                                 (string.IsNullOrEmpty(msg) ? "-" : msg) +
                                 (details != null ? " details=" + Short(details.ToString(Newtonsoft.Json.Formatting.None)) : ""));
                if (string.IsNullOrEmpty(msg)) msg = code;
                return Tuple.Create<JObject, string>(null, string.IsNullOrEmpty(msg) ? "请求失败" : msg);
            }
        }
        catch (Exception e)
        {
            return Tuple.Create<JObject, string>(null, e.GetBaseException().Message);
        }
    }

    private IEnumerator RpcRoutine(string method, JObject payload, Action<JObject, string> done)
    {
        if (PrepareHttp() != null && http == null)
        {
            done(null, "无法初始化网络组件");
            yield break;
        }
        var task = Task.Run(() => RpcSync(method, payload));
        float deadline = Time.realtimeSinceStartup + 35f;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
        if (!task.IsCompleted || task.IsFaulted)
        {
            done(null, "请求超时");
            yield break;
        }
        var r = task.Result;
        done(r.Item1, r.Item2);
    }

    // ---- proactive reply context (把主动搭话注入微信会话上下文) ------------
    // 主动搭话由桌宠自己的 DSH 会话生成，只写 chats.json 并经 iLink 主动投递发出；
    // 微信 sidecar 的 DSH 会话里没有这条 assistant 消息，用户回「没有」时模型会接在
    // 上一条普通话题后面答非所问。dsh-im 自带「上下文增强」RPC：direct.guidance 会
    // 以 <dsh_im_source_guidance> 包在每条私聊入站消息前，无需重启 sidecar。
    private string proactiveGuidance = "";
    private long proactiveGuidanceArmedAt;
    private Coroutine proactiveContextRoutine;

    public bool HasProactiveGuidance { get { return !string.IsNullOrEmpty(proactiveGuidance); } }

    private static JObject ContextEnhancementPayload(string bid, string guidance)
    {
        return new JObject
        {
            ["botId"] = bid,
            ["config"] = new JObject
            {
                ["group"] = new JObject
                {
                    ["enabled"] = false,
                    ["fields"] = new JArray(),
                    ["guidance"] = ""
                },
                ["direct"] = new JObject
                {
                    ["enabled"] = !string.IsNullOrEmpty(guidance),
                    ["fields"] = new JArray("senderId"),
                    ["guidance"] = guidance ?? ""
                }
            }
        };
    }

    /// <summary>
    /// Arm the WeChat sidecar's private-chat guidance with the pet's latest proactive line so
    /// the user's next reply is understood as an answer to it, not a continuation of an older
    /// ordinary conversation.
    /// </summary>
    public void SetProactiveContext(string text, Action<bool, string> done = null)
    {
        if (Phase != WeChatHostPhase.Ready || string.IsNullOrWhiteSpace(text))
        {
            done?.Invoke(false, "微信服务未就绪");
            return;
        }
        string owner;
        string bid = ResolveDeliveryAccount(out owner);
        if (string.IsNullOrEmpty(bid))
        {
            done?.Invoke(false, "还没有绑定微信账号");
            return;
        }
        string guidance = "【桌宠主动搭话】" + DateTime.Now.ToString("HH:mm") +
            " 你刚才主动问了用户：「" + text.Replace("\r", " ").Replace("\n", " ") +
            "」。用户下一条微信回复大概率是在回答这句话，请结合这个上文接话，不要误当成更早的普通话题延续。";
        if (guidance.Length > 2000) guidance = guidance.Substring(0, 2000);
        if (proactiveContextRoutine != null) StopCoroutine(proactiveContextRoutine);
        proactiveContextRoutine = StartCoroutine(RpcRoutine("bot.context-enhancement.set",
            ContextEnhancementPayload(bid, guidance), (v, err) =>
            {
                proactiveContextRoutine = null;
                if (err == null)
                {
                    proactiveGuidance = guidance;
                    proactiveGuidanceArmedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Debug.Log("[WeChatHost] proactive context armed: " + guidance);
                }
                else Debug.LogWarning("[WeChatHost] proactive context failed: " + err);
                done?.Invoke(err == null, err);
            }));
    }

    /// <summary>Clear the temporary proactive guidance once the user has answered it.</summary>
    public void ClearProactiveContext()
    {
        if (string.IsNullOrEmpty(proactiveGuidance)) return;
        string saved = proactiveGuidance;
        proactiveGuidance = "";
        if (Phase != WeChatHostPhase.Ready) return;
        string owner;
        string bid = ResolveDeliveryAccount(out owner);
        if (string.IsNullOrEmpty(bid)) return;
        if (proactiveContextRoutine != null) StopCoroutine(proactiveContextRoutine);
        proactiveContextRoutine = StartCoroutine(RpcRoutine("bot.context-enhancement.set",
            ContextEnhancementPayload(bid, ""), (v, err) =>
            {
                proactiveContextRoutine = null;
                if (err != null)
                {
                    proactiveGuidance = saved;
                    Debug.LogWarning("[WeChatHost] proactive context clear failed: " + err);
                }
            }));
    }

    /// <summary>
    /// Called when the mirror sees a new inbound user message: after the sidecar has had a
    /// moment to finish that turn, drop the guidance so later ordinary chats stay clean.
    /// </summary>
    public void ConsiderClearProactiveContext(long userMessageTs)
    {
        if (string.IsNullOrEmpty(proactiveGuidance)) return;
        if (userMessageTs <= proactiveGuidanceArmedAt) return;
        StartCoroutine(ClearProactiveContextAfterReply());
    }

    private IEnumerator ClearProactiveContextAfterReply()
    {
        yield return new WaitForSecondsRealtime(4f);
        ClearProactiveContext();
    }

    // ---- proactive delivery (主动搭话推送到微信) -------------------------
    // The IM host exposes its 「主动投递」 channel as a client-request RPC at
    // /api/dsh-im/dsh-im-delivery; target.create registers the owner chat once and
    // message.send pushes a line to it (same path the DSH-IM 主动投递 feature uses).
    private const string DeliveryRpcMethod = "dsh-im/dsh-im-delivery";
    private const string DeliveryRpcPath = "/api/dsh-im/dsh-im-delivery";
    private const string DeliveryTargetId = "starry-speakup";
    private const string DeliveryTargetName = "Starry 主动搭话";

    /// <summary>True when the IM host is up and a WeChat bot is connected.</summary>
    public bool CanPushToWeChat { get { return Phase == WeChatHostPhase.Ready && BotConnected; } }

    /// <summary>Resolve the bound bot id and owner WeChat user id for proactive delivery.</summary>
    private string ResolveDeliveryAccount(out string ownerUserId)
    {
        ownerUserId = "";
        string bid = botId;
        try
        {
            string path = Path.Combine(DshImHome, "integrations", "dsh-weixin", "config.json");
            if (File.Exists(path))
            {
                var o = JObject.Parse(File.ReadAllText(path));
                var accounts = o["accounts"] as JArray;
                if (accounts != null && accounts.Count > 0)
                {
                    var a = accounts[0] as JObject;
                    if (a != null)
                    {
                        if (string.IsNullOrEmpty(bid)) bid = (string)a["botId"] ?? "";
                        ownerUserId = (string)a["ownerUserId"] ?? "";
                    }
                }
            }
            if (string.IsNullOrEmpty(ownerUserId))
            {
                string integ = Path.Combine(DshImHome, "integrations", "dsh-weixin");
                if (Directory.Exists(integ))
                {
                    foreach (var stateFile in Directory.GetFiles(integ, "state.json", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var o = JObject.Parse(File.ReadAllText(stateFile));
                            var sessions = o["sessions"] as JObject;
                            if (sessions == null) continue;
                            foreach (var prop in sessions.Properties())
                            {
                                if (prop.Name.StartsWith("p2p:", StringComparison.OrdinalIgnoreCase))
                                {
                                    ownerUserId = prop.Name.Substring(4);
                                    break;
                                }
                            }
                        }
                        catch { }
                        if (!string.IsNullOrEmpty(ownerUserId)) break;
                    }
                }
            }
        }
        catch { }
        return bid;
    }

    /// <summary>
    /// Push one 主动搭话 line to the user's WeChat chat. Runs off the main thread; the callback
    /// fires on the main thread with ok=true on success or an error text on failure.
    /// </summary>
    public void PushProactiveText(string text, Action<bool, string> done)
    {
        if (string.IsNullOrWhiteSpace(text)) { done?.Invoke(false, "空消息"); return; }
        if (Phase != WeChatHostPhase.Ready) { done?.Invoke(false, "微信服务未就绪"); return; }
        if (PrepareHttp() != null && http == null) { done?.Invoke(false, "无法初始化网络组件"); return; }
        StartCoroutine(PushProactiveRoutine(text, done));
    }

    private IEnumerator PushProactiveRoutine(string text, Action<bool, string> done)
    {
        if (!BotConnected)
        {
            JObject value = null; string error = null;
            yield return RpcRoutine("connection.status", new JObject(), (v, e) => { value = v; error = e; });
            if (Phase != WeChatHostPhase.Ready) { done?.Invoke(false, "微信服务未就绪"); yield break; }
            if (error == null && value != null) { ApplyStatus(value); Bump(); }
        }
        string owner;
        string bid = ResolveDeliveryAccount(out owner);
        if (string.IsNullOrEmpty(bid) || string.IsNullOrEmpty(owner)) { done?.Invoke(false, "还没有绑定微信账号"); yield break; }
        if (!BotConnected) { done?.Invoke(false, "微信机器人未连接"); yield break; }

        // One short retry covers transient local RPC hiccups; a rejected proactive window
        // (Weixin context_token expired) is deterministic and must not be retried blindly.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) yield return new WaitForSecondsRealtime(3f);

            Task<string> task = Task.Run(() =>
            {
                // Ensure the delivery target exists (target-conflict = already created, fine).
                var create = DeliveryRpcSync("target.create", new JObject
                {
                    ["botId"] = bid,
                    ["target"] = new JObject
                    {
                        ["targetId"] = DeliveryTargetId,
                        ["name"] = DeliveryTargetName,
                        ["kind"] = "user",
                        ["route"] = new JObject { ["toUserId"] = owner }
                    }
                });
                if (create.Item2 != null && create.Item2 != "target-conflict")
                    return create.Item2;
                return DeliveryRpcSync("message.send", new JObject
                {
                    ["botId"] = bid,
                    ["targetId"] = DeliveryTargetId,
                    ["text"] = text
                }).Item2;
            });
            float deadline = Time.realtimeSinceStartup + 40f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            string error;
            if (!task.IsCompleted || task.IsFaulted) error = "推送超时";
            else error = task.Result;
            if (error == null) { done?.Invoke(true, ""); yield break; }

            // dsh-im collapses any unknown delivery exception into bare "delivery-failed".
            // connection.status carries the real lastError / providerCode from the Weixin adapter.
            JObject statusValue = null; string statusError = null;
            yield return RpcRoutine("connection.status", new JObject(), (v, e) => { statusValue = v; statusError = e; });
            string hint = DescribeDeliveryFailure(error, statusValue, statusError);
            Debug.LogWarning("[WeChatHost] 主动投递失败（第 " + (attempt + 1) + " 次）：" + hint);
            bool windowExpired = hint.Contains("主动消息窗口已过期");
            if (attempt == 0 && error == "delivery-failed" && !windowExpired && IsWeixinConnectionUp(statusValue))
                continue;
            done?.Invoke(false, hint);
            yield break;
        }
    }

    private static string DescribeDeliveryFailure(string error, JObject status, string statusError)
    {
        var parts = new List<string> { error ?? "未知错误" };
        if (statusError != null)
        {
            parts.Add("状态查询失败：" + statusError);
        }
        else if (status != null)
        {
            string state = (string)status["weixinConnectionState"];
            if (!string.IsNullOrEmpty(state)) parts.Add("微信连接=" + state);
            string last = (string)status["lastError"];
            if (!string.IsNullOrEmpty(last)) parts.Add("lastError=" + Short(last));
            var lm = status["lastMessageError"] as JObject;
            if (lm != null)
            {
                string lmMsg = (string)lm["message"];
                var d = lm["details"] as JObject;
                string prov = d != null ? (string)d["providerCode"] : null;
                if (!string.IsNullOrEmpty(lmMsg)) parts.Add("详情=" + Short(lmMsg));
                if (!string.IsNullOrEmpty(prov)) parts.Add("微信错误码=" + prov);
            }
        }
        if (error == "delivery-failed" || error == "send-rejected")
            parts.Add("多半是微信主动消息窗口已过期（对方超过约 24 小时没在微信说话），等对方在微信发一句后即可恢复");
        return string.Join("；", parts);
    }

    private static bool IsWeixinConnectionUp(JObject status)
    {
        if (status == null) return false;
        string state = (string)status["weixinConnectionState"];
        return state == "connected" || (status["ready"] != null && status["ready"].Value<bool>());
    }

    // ---- connection status ------------------------------------------------

    /// <summary>Keep polling connection.status while the sidecar is ready. A single poll right
    /// after startup used to race the bot login: it returned not-yet-connected, the UI stayed
    /// on "已启用 · 未绑定" forever even though WeChat messages were being answered, and the
    /// bind panel then kicked off a brand-new QR provisioning for an already bound account.</summary>
    private void EnsureStatusLoop()
    {
        if (Phase == WeChatHostPhase.Ready && statusRoutine == null)
            statusRoutine = StartCoroutine(StatusLoopRoutine());
    }

    private IEnumerator StatusLoopRoutine()
    {
        while (Phase == WeChatHostPhase.Ready)
        {
            if (!statusInFlight)
            {
                // Never leave a stale proactive hint on the sidecar if the user stays away.
                if (HasProactiveGuidance &&
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - proactiveGuidanceArmedAt > 30L * 60L * 1000L)
                    ClearProactiveContext();
                statusInFlight = true;
                JObject value = null; string error = null;
                yield return RpcRoutine("connection.status", new JObject(), (v, e) => { value = v; error = e; });
                statusInFlight = false;
                if (Phase != WeChatHostPhase.Ready) break;
                if (error == null && value != null)
                {
                    bool wasConnected = BotConnected;
                    string wasState = BotState;
                    int wasCount = botCount;
                    ApplyStatus(value);
                    if (wasConnected != BotConnected || wasState != BotState || wasCount != botCount)
                        Bump();
                }
            }
            float wait = BotConnected ? 5f : 1.5f;
            float until = Time.realtimeSinceStartup + wait;
            while (Time.realtimeSinceStartup < until && Phase == WeChatHostPhase.Ready) yield return null;
        }
        statusRoutine = null;
    }

    private void ApplyStatus(JObject v)
    {
        var bots = v["bots"] as JArray;
        botCount = bots != null ? bots.Count : 0;
        if (botCount > 0) accountBound = true;
        BotConnected = false;
        botId = "";
        BotState = (string)v["state"] ?? "";
        if (bots != null)
        {
            foreach (var b in bots)
            {
                if (b == null) continue;
                bool conn = b["connected"] != null && b["connected"].Value<bool>();
                if (conn)
                {
                    BotConnected = true;
                    accountBound = true;
                    botId = (string)b["botId"] ?? "";
                    BotState = (string)b["state"] ?? "connected";
                    break;
                }
            }
        }
    }

    // ---- provisioning (QR bind) ------------------------------------------

    private IEnumerator BeginProvisionRoutine()
    {
        JObject value = null; string error = null;
        yield return RpcRoutine("provision.begin", new JObject(), (v, e) => { value = v; error = e; });
        if (Phase != WeChatHostPhase.Ready) yield break;
        if (error != null || value == null)
        {
            SetProvision("failed", error ?? "获取二维码失败");
            yield break;
        }
        ApplyProvision(value);
        if (ProvisionActive && !pollLoopRunning && pollRoutine == null)
            pollRoutine = StartCoroutine(PollLoopRoutine());
    }

    private IEnumerator VerifyRoutine(string code)
    {
        var payload = new JObject { ["attemptId"] = AttemptId, ["verifyCode"] = code };
        JObject value = null; string error = null;
        yield return RpcRoutine("provision.verify", payload, (v, e) => { value = v; error = e; });
        if (Phase != WeChatHostPhase.Ready) yield break;
        if (error != null || value == null)
        {
            ProvisionError = error ?? "验证码校验失败";
            Bump();
            yield break;
        }
        ProvisionError = null;
        ApplyProvision(value);
        if (ProvisionActive && !pollLoopRunning && pollRoutine == null)
            pollRoutine = StartCoroutine(PollLoopRoutine());
    }

    private IEnumerator PollLoopRoutine()
    {
        pollLoopRunning = true;
        int errors = 0;
        while (Phase == WeChatHostPhase.Ready && ProvisionActive)
        {
            int delayMs = 1000;
            float until = Time.realtimeSinceStartup + Mathf.Clamp(delayMs, 500, 5000) / 1000f;
            while (Time.realtimeSinceStartup < until && Phase == WeChatHostPhase.Ready) yield return null;
            if (Phase != WeChatHostPhase.Ready || !ProvisionActive) break;
            if (NeedsVerification) break;    // wait for the user's code

            var payload = new JObject { ["attemptId"] = AttemptId };
            JObject value = null; string error = null;
            yield return RpcRoutine("provision.poll", payload, (v, e) => { value = v; error = e; });
            if (Phase != WeChatHostPhase.Ready) break;
            if (error != null || value == null)
            {
                errors++;
                if (errors >= 4) { SetProvision("failed", error ?? "查询绑定状态失败"); break; }
                continue;
            }
            errors = 0;
            ApplyProvision(value);
        }
        pollLoopRunning = false;
        pollRoutine = null;
    }

    private void ApplyProvision(JObject v)
    {
        try
        {
            string st = (string)v["status"] ?? "";
            if (!string.IsNullOrEmpty(st)) ProvisionStatus = st;
            string aid = (string)v["attemptId"];
            if (!string.IsNullOrEmpty(aid)) AttemptId = aid;
            var err = v["error"] as JObject;
            string em = err != null ? (string)err["message"] : null;
            ProvisionError = string.IsNullOrEmpty(em) ? null : em;

            string qr = (string)v["qrCodeDataUrl"];
            if (!string.IsNullOrEmpty(qr) && st != "connected" && st != "cancelled")
                SetQrFromDataUrl(qr);
            if (st == "connected" || st == "expired" || st == "failed" || st == "cancelled")
            {
                if (st == "connected")
                {
                    accountBound = true;
                    ClearQr();
                    if (!noticeConnectedSent)
                    {
                        noticeConnectedSent = true;
                        if (Notice != null) Notice("微信已连接，可以在微信里找我了");
                    }
                    EnsureStatusLoop();
                }
                else if (st == "expired")
                {
                    ProvisionError = "二维码已过期，请点「刷新二维码」";
                }
                else if (st == "cancelled")
                {
                    ProvisionError = null;
                }
            }
            else if (st == "needs_verification")
            {
                ProvisionError = null;
            }
        }
        catch { }
        Bump();
    }

    private void SetProvision(string status, string error)
    {
        ProvisionStatus = status;
        ProvisionError = error;
        if (status == "failed") ClearQr();
        Bump();
    }

    private void CancelAttemptFireAndForget()
    {
        if (string.IsNullOrEmpty(AttemptId) || !IsReady) return;
        string aid = AttemptId;
        StartCoroutine(RpcRoutine("provision.cancel", new JObject { ["attemptId"] = aid }, (v, e) => { }));
    }

    private void SetQrFromDataUrl(string dataUrl)
    {
        try
        {
            int comma = dataUrl.IndexOf(',');
            if (comma < 0) return;
            string head = dataUrl.Substring(0, comma);
            if (head.IndexOf("base64", StringComparison.OrdinalIgnoreCase) < 0) return;
            byte[] bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes, false) || tex.width < 8)
            {
                Destroy(tex);
                return;
            }
            // Color-key window: no per-pixel alpha. Rebuild as pure black / white, fully opaque,
            // point-filtered so the QR stays crisp at any panel scale.
            Color32[] px = tex.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                int lum = (px[i].r * 77 + px[i].g * 150 + px[i].b * 29) >> 8;
                byte v = (byte)(lum >= 128 ? 255 : 0);
                px[i] = new Color32(v, v, v, 255);
            }
            var clean = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            clean.SetPixels32(px);
            clean.Apply(false, false);
            clean.filterMode = FilterMode.Point;
            clean.wrapMode = TextureWrapMode.Clamp;
            Destroy(tex);
            ClearQr();
            QrTexture = clean;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[WeChat] QR decode failed: " + e.Message);
        }
    }

    private void ClearQr()
    {
        if (QrTexture != null)
        {
            Destroy(QrTexture);
            QrTexture = null;
        }
    }

    // ---- misc -------------------------------------------------------------

    private float nextExitCheck;

    private void Update()
    {
        if (Phase != WeChatHostPhase.Ready || process == null) return;
        if (Time.unscaledTime < nextExitCheck) return;
        nextExitCheck = Time.unscaledTime + 0.5f;
        bool exited = false;
        try { exited = process.HasExited; } catch { exited = true; }
        if (exited)
        {
            KillProcess();
            DisposeHttp();
            Fail("微信服务意外退出：" + Short(lastStderrLine ?? "无输出"));
        }
    }

    private void Bump()
    {
        UiVersion++;
        try { if (Changed != null) Changed(); } catch (Exception e) { Debug.LogWarning("[WeChat] UI handler error: " + e.Message); }
    }

    private static bool TryParseLaunchUrl(string url, out string b, out string t)
    {
        b = ""; t = "";
        try
        {
            int q = url.IndexOf('?');
            if (q < 0) return false;
            b = url.Substring(0, q).TrimEnd('/');
            string query = url.Substring(q + 1);
            foreach (var kv in query.Split('&'))
            {
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                if (kv.Substring(0, eq) == "token")
                {
                    t = Uri.UnescapeDataString(kv.Substring(eq + 1));
                    break;
                }
            }
            return !string.IsNullOrEmpty(b) && !string.IsNullOrEmpty(t);
        }
        catch { return false; }
    }

    private static string Fwd(string p)
    {
        return (p ?? "").Replace('\\', '/');
    }

    private static string Short(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Trim();
        return s.Length > 160 ? s.Substring(0, 160) + "…" : s;
    }
}
