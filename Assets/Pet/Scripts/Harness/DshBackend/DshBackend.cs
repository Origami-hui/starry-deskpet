using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Default harness backend: supervises a hidden DSH SDK runtime and speaks its stdio NDJSON
/// JSON-RPC. Three sub-modules: PetDshRuntime (process), PetDshJsonRpc (frames),
/// PetDshSessionBridge (session events -> normalized HarnessEvents).
/// Capabilities report the full set including AgentTools; availability is false when the runtime
/// exe is missing so the registry degrades to Local automatically ("关掉不残废").
/// </summary>
public class DshBackend : MonoBehaviour, IHarnessBackend
{
    private PetDshRuntime runtime;
    private PetDshJsonRpc rpc;
    private PetDshSessionBridge bridge;
    private HarnessContext ctx;
    private bool initialized;
    // Deferred launch: the backend is selectable at startup but the ~190 MB Node runtime is
    // only spawned when the user actually sends a chat message (or explicitly resumes).
    private bool lazyStart;
    private float handshakeDeadline;
    private bool handshakeSent;
    // The runtime answers `initialize` (and resumes its session) asynchronously. A lazy start
    // used to hand the first prompt to stdio immediately after spawning, so the runtime rejected
    // it with "prompt failed: SDK server is not initialized" and only the second message worked.
    // Hold the first turn until the handshake (and session resume, when there is one) is done.
    private bool handshakeReady;
    private bool pendingSend;
    private string pendingText;
    private bool pendingAgentLoop;
    private string pendingImage;
    private bool pendingProactive;   // 主动搭话：排队的这一轮是桌宠自己开口的
    private float retryAt = -1f;
    private int failures;
    // Idle shutdown: the Node runtime costs ~190 MB; after DshIdleStopMinutes without a turn
    // (and with no turn in flight / handshake pending) it is stopped and the next Send lazily
    // starts + resumes the persisted session. idleStopped keeps Update from treating that
    // deliberate exit as a runtime failure.
    private float lastActiveAt;
    private bool inFlight;
    private bool idleStopped;
    private int idleStopSeconds;

    public string Id { get { return "dsh"; } }
    public string DisplayName { get { return "DSH 智能体"; } }
    public HarnessCapability Capabilities
    {
        get
        {
            return HarnessCapability.Chat | HarnessCapability.Stream | HarnessCapability.Memory |
                   HarnessCapability.Tools | HarnessCapability.TTS | HarnessCapability.AgentTools;
        }
    }
    public bool IsAvailable
    {
        get
        {
            if (!initialized || failures >= 3) return false;
            // A lazy backend is available before its process exists; EnsureStarted() spawns it
            // on the first turn. Once spawned, the normal liveness check applies.
            return lazyStart || idleStopped || (runtime != null && runtime.IsRunning);
        }
    }

    public event Action<HarnessEvent> OnEvent;

    void Awake()
    {
        runtime = new PetDshRuntime();
    }

    public void Initialize(HarnessContext context)
    {
        ctx = context;
        failures = 0;
        retryAt = -1f;
        lazyStart = ctx.DshLazyStart;
        idleStopSeconds = Mathf.Max(0, ctx.DshIdleStopMinutes) * 60;
        lastActiveAt = Time.realtimeSinceStartup;
        inFlight = false;
        idleStopped = false;

        string dir = PetDshRuntime.ResolveDir(ctx.DshRuntimeDir);

        // Cheap existence check even in lazy mode. The runtime is no longer shipped in the
        // player; the first time DSH is enabled it is downloaded/extracted into
        // persistentDataPath/dsh-runtime. Until that finishes (or if it fails) the backend stays
        // unavailable and the registry naturally falls back to Local — no error trace is emitted
        // here because the installer / settings card already report progress.
        if (PetDshRuntime.FindRuntime(dir) == null)
        {
            Debug.LogWarning("[DshBackend] runtime not installed at '" + dir + "'; starting one-time download/initialize.");
            initialized = false;
            PetDshRuntimeInstaller.Instance.EnsureInstalled();
            return;
        }

        if (lazyStart)
        {
            initialized = true;
            Debug.Log("[DshBackend] lazy mode: runtime deferred until first chat turn (~190 MB saved while idle)");
            return;
        }
        StartNow();
    }

    /// <summary>Spawn the Node runtime and open the JSON-RPC transport. Called on first turn in
    /// lazy mode, or from Initialize when lazy mode is disabled.</summary>
    private bool StartNow()
    {
        string dir = PetDshRuntime.ResolveDir(ctx.DshRuntimeDir);

        // DSH 大脑用独立凭据，与当前大模型 API 厂商解耦；未填时回退到主 key 保持兼容（仅 DeepSeek）。
        string dshKey = string.IsNullOrEmpty(ctx.DshApiKey) ? ctx.ApiKey : ctx.DshApiKey;
        if (!PetDshRuntime.IsOfficialProvider(ctx.DshProvider) && string.IsNullOrEmpty(ctx.DshApiKey))
            dshKey = "";   // 第三方服务商绝不借用别的厂商的 Key
        bool started = runtime.Start(dir, ctx.DshHomeDir, dshKey, ctx.PermissionMode,
            BuildPersona(ctx.SystemPrompt),
            ctx.ToolsEnabled ? ToolRegistry.ToMcpToolsJson() : null,
            ctx.PythonPath, ctx.SkillsEnabled ? ctx.SkillsRoot : null, ctx.SkillsDisabled,
            ctx.DshProvider, ctx.DshBaseUrl, ctx.DshModel);
        if (!started)
        {
            initialized = false;
            OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "DSH 运行时启动失败", dir));
            OnEvent?.Invoke(new BackendUnavailableEvent("runtime_start_failed"));
            return false;
        }

        rpc = new PetDshJsonRpc(runtime.Stdin, runtime.Stdout, msg => Debug.Log(msg));
        bridge = new PetDshSessionBridge(rpc);
        bridge.Bind(OnBridgeEvent);
        idleStopped = false;
        inFlight = false;
        lastActiveAt = Time.realtimeSinceStartup;
        bridge.OnSessionIdChanged += id => ctx.SaveSessionId?.Invoke(id);
        rpc.OnNotification += HandleNotification;
        rpc.OnServerRequest += HandleServerRequest;
        rpc.Start();

        // initialize handshake (InitializeParams: cwd, provider, model; approvalRequests per config).
        handshakeSent = false;
        handshakeReady = false;
        handshakeDeadline = Time.realtimeSinceStartup + 15f;
        SendHandshake();
        initialized = true;
        Debug.Log("[DshBackend] runtime started, handshake sent, waiting…");
        return true;
    }

    private bool EnsureStarted()
    {
        if (runtime != null && runtime.IsRunning) return true;
        if (!lazyStart && !idleStopped) return true;
        Debug.Log(idleStopped
            ? "[DshBackend] new turn after idle stop: restarting DSH runtime + resuming session…"
            : "[DshBackend] first chat turn: starting deferred DSH runtime…");
        return StartNow();
    }

    /// <summary>
    /// Deliberate idle shutdown (DshIdleStopMinutes without activity): tear the transport down but
    /// keep the backend initialized and reusable so the next turn restarts + resumes the session.
    /// idleStopped tells Update()/IsAvailable that a dead process here is NOT a failure.
    /// </summary>
    private void StopIdle()
    {
        if (runtime == null) return;
        if (bridge != null) bridge.Unbind();
        if (rpc != null)
        {
            rpc.OnNotification -= HandleNotification;
            rpc.OnServerRequest -= HandleServerRequest;
            try { rpc.Notify("shutdown", null); } catch { }
        }
        try { runtime.Shutdown(null); } catch { }
        if (rpc != null) rpc.Dispose();
        rpc = null;
        bridge = null;
        handshakeSent = false;
        handshakeReady = false;
        pendingSend = false;
        pendingText = null;
        pendingImage = null;
        inFlight = false;
        idleStopped = true;
        failures = 0;
    }

    /// <summary>
    /// The persona handed to the runtime's system-prompt plugin. The chat backend sends
    /// systemPrompt verbatim as a system message; DSH instead builds its own prompt and only
    /// exposes `personaPrefix`, so the same text is injected there plus one short coda.
    /// Without the coda the agent keeps its "coding agent" instincts: it reads env vars, prints
    /// tables and code blocks, and never answers in the 2–3 sentence chat voice.
    /// </summary>
    private static string BuildPersona(string prompt)
    {
        string body = string.IsNullOrEmpty(prompt) || prompt.Trim().Length == 0
            ? PetConfig.DefaultSystemPrompt
            : prompt.Trim();
        return body + "\n\n" +
               "（注意：你是在桌宠里跟用户聊天，不是写工程报告。）" +
               "回复保持两三句话、口语化、先说结论；不要罗列环境变量、配置项、表格或代码块，" +
               "不要介绍自己查了哪些文件、用了哪些工具、读了哪些设定。" +
               "需要实时信息（天气、新闻、价格）就直接调用工具查完再答，不要说不能上网。" +
               "只有用户明确要求展开细节时才长回复。";
    }

    private void SendHandshake()
    {
        handshakeSent = true;
        // The reply can arrive after this transport has already been torn down (a re-initialise
        // disposes it and fails every pending request with "transport closed"). A callback from a
        // superseded transport must stay silent — reporting it as a handshake failure painted
        // 握手失败 / 运行时异常 / 后端不可用 into the chat under a reply that actually worked.
        var pending = rpc;
        bool officialProvider = PetDshRuntime.IsOfficialProvider(ctx.DshProvider);
        var p = new JObject
        {
            ["cwd"] = ctx.DshHomeDir,
            // DeepSeek keeps the built-in deepseek-official adapter; every other preset is a
            // hand-declared llm-pi-ai route (starry-<preset>) written by PetDshRuntime.WriteLlmPatch.
            ["provider"] = PetDshRuntime.ProviderRouteId(ctx.DshProvider),
            // deepseek-flash is the vision-capable model; deepseek-v4-flash is text-only and made
            // image turns arrive as "[image omitted ... accepts text only]" (model saw no picture).
            ["model"] = string.IsNullOrEmpty(ctx.DshModel)
                ? (officialProvider ? "deepseek-flash" : "") : ctx.DshModel,
            ["approvalRequests"] = ctx.ApprovalRequests
        };
        // Only the DeepSeek official adapter accepts reasoningEffort levels. pi-ai routes leave
        // thinking to the model's own default (passing an undeclared level fails initialize with
        // "model does not support reasoning effort").
        if (officialProvider)
        {
            // deepseek-official adapter: off | low | high | max. `off` sends thinking.type=disabled;
            // `high` (= its default) enables thinking and sends reasoning_effort=high. Set once at
            // session creation and immutable afterwards, so applying settings rebuilds the backend.
            p["reasoningEffort"] = ctx.DeepThinking ? "high" : "off";
        }
        rpc.Request("initialize", p, (result, error) =>
        {
            if (!ReferenceEquals(rpc, pending)) return;   // superseded: ignore
            if (error != null)
            {
                string why = error?["message"]?.ToString() ?? "unknown";
                Debug.LogWarning("[DshBackend] initialize rejected: " + why);
                OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "握手失败", why));
                Fail();
                return;
            }
            string server = result?["serverInfo"]?["name"]?.ToString();
            Debug.Log("[DshBackend] handshake ok: " + server);
            failures = 0;
            // Resume the last persisted session if any (session/resume returns {}). The queued
            // first turn must wait for this too: sending session/prompt into a cold runtime
            // before initialize/resume is exactly what produced "SDK server is not initialized".
            if (!string.IsNullOrEmpty(ctx.DshSessionId))
                bridge.Resume(ctx.DshSessionId, ctx.PermissionMode, ok =>
                {
                    if (!ReferenceEquals(rpc, pending)) return;
                    if (!ok) bridge.SetSession(null);
                    handshakeReady = true;
                    lastActiveAt = Time.realtimeSinceStartup;
                    FlushPendingSend();
                });
            else
            {
                bridge.SetSession(null);
                handshakeReady = true;
                lastActiveAt = Time.realtimeSinceStartup;
                FlushPendingSend();
            }
        });
    }

    private void OnBridgeEvent(HarnessEvent ev)
    {
        lastActiveAt = Time.realtimeSinceStartup;
        if (ev is TurnDoneEvent || ev is ProactiveTurnDoneEvent || ev is BackendErrorEvent ||
            ev is BackendUnavailableEvent)
            inFlight = false;
        OnEvent?.Invoke(ev);
    }

    private void HandleNotification(JObject note)
    {
        lastActiveAt = Time.realtimeSinceStartup;
        // RPC connectivity signal: session.status / session.event both imply the runtime is alive.
        string method = (string)note["method"];
        if (method == "session.status" || method == "session.event") failures = 0;
        if (method == "session.query.completed")
        {
            string reason = (note["params"] as JObject)?["finishReason"]?.ToString();
            if (!string.IsNullOrEmpty(reason))
                OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Status, "命令完成", reason));
        }
    }

    /// <summary>
    /// Server→client JSON-RPC requests (approval/request, user-question/ask). The runtime
    /// blocks on a response, so answer immediately with the configured full-access policy;
    /// otherwise a turn would hang with only a silent log line. Also record it in the process card.
    /// </summary>
    private void HandleServerRequest(JObject frame, JObject _)
    {
        string method = (string)frame["method"];
        var id = frame["id"];
        OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Status, "运行时请求", method ?? "unknown"));
        // Echo the id token as-is: parsing it as int threw on a non-numeric id, which left the
        // runtime blocked on an answer that was never sent (a silently hung turn).
        if (id == null || rpc == null) return;
        if (method == "approval/request")
            rpc.Respond(id, new JObject { ["outcome"] = "allowed-once" });
        else if (method == "user-question/ask")
            rpc.Respond(id, new JObject { ["cancelled"] = true });
        else
            rpc.Respond(id, new JObject());
    }

    void Update()
    {
        if (rpc == null) return;
        rpc.Pump();

        if (!runtime.IsRunning)
        {
            if (initialized && !idleStopped) Fail();
            return;
        }

        // Handshake timeout: no initialize response in time -> unavailable -> Local takes over.
        if (handshakeSent && failures == 0 && Time.realtimeSinceStartup > handshakeDeadline)
        {
            // We cannot know for sure the handshake failed; keep backend but flag soft failure once.
            handshakeSent = false; // don't re-send; just stop the timer
        }

        // Retry node after a cooldown if a single turn failed transiently.
        if (retryAt > 0f && Time.realtimeSinceStartup >= retryAt)
        {
            retryAt = -1f;
            if (initialized && !runtime.IsRunning) Fail();
        }

        // Idle shutdown: no turn in flight, handshake complete, and nothing happened for
        // idleStopSeconds -> free the ~190 MB Node runtime; the next Send restarts + resumes.
        if (idleStopSeconds > 0 && initialized && !idleStopped && handshakeReady &&
            !pendingSend && !inFlight && failures == 0 &&
            Time.realtimeSinceStartup - lastActiveAt >= idleStopSeconds)
        {
            Debug.Log("[DshBackend] idle stop after " + idleStopSeconds + "s without activity; freeing runtime memory");
            StopIdle();
        }
    }

    /// <summary>
    /// A DSH session is a resumable transcript on disk, so it is the pet's real memory. Clearing
    /// it here is what makes 「新建对话」 actually start from scratch: without this the new
    /// conversation kept resuming the previous session and the pet "remembered" other chats.
    /// SetSession(null) mints a fresh id and persists it through ctx.SaveSessionId.
    /// </summary>
    public void NewSession()
    {
        ctx.DshSessionId = null;
        if (bridge != null) bridge.SetSession(null);
    }

    private void Fail()
    {
        failures++;
        initialized = false;
        handshakeReady = false;
        pendingSend = false;
        inFlight = false;
        OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "DSH 运行时异常", "runtime_error (failures=" + failures + ")"));
        OnEvent?.Invoke(new BackendUnavailableEvent("runtime_error"));
        Debug.LogWarning("[DshBackend] marked unavailable (failures=" + failures + ")");
    }

    public void Send(string text, TurnOptions options)
    {
        if (!IsAvailable) { OnEvent?.Invoke(new BackendUnavailableEvent("not_available")); return; }
        if (!EnsureStarted()) return;
        if (bridge == null) { OnEvent?.Invoke(new BackendUnavailableEvent("not_available")); return; }
        inFlight = true;
        lastActiveAt = Time.realtimeSinceStartup;
        if (!handshakeReady)
        {
            // Runtime is spawned but initialize/resume is still in flight: queue this first turn
            // and send it from FlushPendingSend once the server is actually initialized.
            pendingSend = true;
            pendingText = text;
            pendingAgentLoop = options != null && options.AgentLoop;
            pendingImage = options != null ? options.ImagePath : null;
            pendingProactive = options != null && options.Proactive;
            Debug.Log("[DshBackend] first prompt queued; waiting for initialize handshake");
            return;
        }
        bridge.Send(text, options != null && options.AgentLoop, options != null ? options.ImagePath : null,
                   options != null && options.Proactive);
    }

    private void FlushPendingSend()
    {
        if (!pendingSend) return;
        pendingSend = false;
        string text = pendingText, image = pendingImage;
        bool agent = pendingAgentLoop;
        bool proactive = pendingProactive;
        pendingText = null;
        pendingImage = null;
        if (bridge == null || runtime == null || !runtime.IsRunning) return;
        Debug.Log("[DshBackend] flush queued first prompt");
        bridge.Send(text, agent, image, proactive);
    }

    public void Cancel() { if (bridge != null) bridge.Cancel(); }

    public void Resume()
    {
        // Do not spawn the runtime just to resume: the handshake after the deferred start
        // resumes the persisted session anyway.
        if (bridge != null && !string.IsNullOrEmpty(ctx?.DshSessionId))
            bridge.Resume(ctx.DshSessionId, ctx.PermissionMode, ok => { if (!ok) bridge.SetSession(null); });
    }

    public void Shutdown()
    {
        if (runtime == null) return;
        if (bridge != null) bridge.Unbind();
        if (rpc != null)
        {
            rpc.OnNotification -= HandleNotification;
            rpc.OnServerRequest -= HandleServerRequest;
            rpc.Notify("shutdown", null);
        }
        runtime.Shutdown(null);
        if (rpc != null) rpc.Dispose();
        rpc = null;
        bridge = null;
        initialized = false;
        handshakeReady = false;
        pendingSend = false;
        inFlight = false;
        idleStopped = false;
        lazyStart = false;
    }

    void OnDestroy() { Shutdown(); }
    void OnApplicationQuit() { Shutdown(); }
}
