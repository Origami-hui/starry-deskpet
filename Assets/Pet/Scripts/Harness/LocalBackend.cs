using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// Local fallback backend: wraps the existing LLMClient (DeepSeek chat completions SSE).
/// Always available when an API key is present. No tools / no long-term memory / no agent loop.
/// This is the "关掉不残废" guarantee - if DSH is absent or dies, the pet still talks.
/// </summary>
public class LocalBackend : IHarnessBackend
{
    private static readonly Regex MoodTag = new Regex(@"\[\s*mood\s*:\s*([a-zA-Z]+)\s*(\|\s*([0-9.]+)\s*)?\]",
        RegexOptions.IgnoreCase);

    private LLMClient client;
    private HarnessContext ctx;
    private bool doneExpected;
    private string reply;
    private string emitted;
    private string mood;

    public string Id { get { return "local"; } }
    public string DisplayName { get { return "本地直连"; } }
    public HarnessCapability Capabilities { get { return HarnessCapability.Chat | HarnessCapability.Stream; } }
    public bool IsAvailable { get { return client != null && !string.IsNullOrEmpty(ctx?.ApiKey); } }

    public event Action<HarnessEvent> OnEvent;

    public LocalBackend(LLMClient llmClient) { client = llmClient; }

    public void Initialize(HarnessContext context)
    {
        ctx = context;
        if (client == null) return;
        client.config = new LLMConfig
        {
            apiKey = ctx.ApiKey,
            baseUrl = ctx.BaseUrl,
            model = ctx.Model,
            provider = ctx.Provider,
            systemPrompt = ctx.SystemPrompt,
            // DeepSeek 内置联网工具只对 DeepSeek 有效；其他厂商不认，交给 LLMClient 按 provider 门控。
            webTools = string.IsNullOrEmpty(ctx.Provider) ||
                       ctx.Provider.Equals("deepseek", StringComparison.OrdinalIgnoreCase),
            functionTools = true,   // ToolRegistry tools -> OpenAI function calling loop
            deepThinking = ctx.DeepThinking
        };
        client.OnDelta -= HandleDelta;
        client.OnDone -= HandleDone;
        client.OnError -= HandleError;
        client.OnReasoning -= HandleReasoning;
        client.OnToolEvent -= HandleToolEvent;
        client.OnHarnessEvent -= HandleToolHarnessEvent;
        client.OnDelta += HandleDelta;
        client.OnDone += HandleDone;
        client.OnError += HandleError;
        client.OnReasoning += HandleReasoning;
        client.OnToolEvent += HandleToolEvent;
        client.OnHarnessEvent += HandleToolHarnessEvent;
    }

    /// <summary>Tool calls executed by LLMClient surface here as normalized events (mood/motion),
    /// so the presentation layer reacts without knowing anything about function calling.</summary>
    private void HandleToolHarnessEvent(HarnessEvent ev)
    {
        var trace = ev as HarnessTraceEvent;
        if (trace != null) { OnEvent?.Invoke(trace); return; }
        OnEvent?.Invoke(ev);
    }

    public void Send(string text, TurnOptions options)
    {
        if (!IsAvailable)
        {
            OnEvent?.Invoke(new BackendUnavailableEvent("missing_api_key"));
            return;
        }
        if (options != null && options.AgentLoop)
        {
            // Local cannot run an agent loop; stay chat and let the controller surface the hint.
            OnEvent?.Invoke(new StatusChangedEvent(HarnessStatus.Thinking));
        }
        reply = "";
        emitted = "";
        mood = null;
        doneExpected = true;
        OnEvent?.Invoke(new StatusChangedEvent(HarnessStatus.Thinking));
        client.Send(text, options != null ? options.ImagePath : null);
    }

    private void HandleDelta(string delta)
    {
        reply += delta;
        // The persona asks the model to lead with [mood:happy|0.8]. Strip that tag from both the
        // visible stream and the spoken text, and hold back a potential partial tag at the start.
        string trimmed = reply.TrimStart();
        if (trimmed.StartsWith("[") && trimmed.IndexOf(']') < 0 && trimmed.Length < 24)
            return;
        string clean = MoodTag.Replace(reply, "").TrimStart();
        var m = MoodTag.Match(reply);
        if (m.Success)
        {
            mood = m.Groups[1].Value.ToLowerInvariant();
            float.TryParse(m.Groups[3].Value, out float intensity);
            if (intensity <= 0f) intensity = 0.7f;
            lastMoodIntensity = intensity;
        }
        if (clean.Length <= emitted.Length) return;
        if (!clean.StartsWith(emitted, StringComparison.Ordinal)) return;
        string toEmit = clean.Substring(emitted.Length);
        emitted = clean;
        if (toEmit.Length > 0) OnEvent?.Invoke(new TextDeltaEvent(toEmit));
    }

    private float lastMoodIntensity;

    private void HandleReasoning(string delta)
    {
        OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Reasoning, "深度思考", delta));
    }

    private void HandleToolEvent(string raw)
    {
        string detail = raw != null && raw.Length > 600 ? raw.Substring(0, 600) + "…" : raw;
        OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.ToolCall, "联网工具", detail));
    }

    private void HandleDone()
    {
        if (!doneExpected) return;
        doneExpected = false;
        OnEvent?.Invoke(new StatusChangedEvent(HarnessStatus.Idle));
        string clean = MoodTag.Replace(reply, "").Trim();
        OnEvent?.Invoke(new TurnDoneEvent(clean, mood, lastMoodIntensity));
    }

    private void HandleError(string message)
    {
        if (!doneExpected) return;
        doneExpected = false;
        OnEvent?.Invoke(new StatusChangedEvent(HarnessStatus.Error));
        // A failed API call is not a dead backend. Keep Local available (it is the eternal
        // fallback) and surface the real error to the user instead of silently degrading.
        OnEvent?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "请求失败", message));
        OnEvent?.Invoke(new BackendErrorEvent(message));
    }

    public void Cancel()
    {
        if (client != null) client.Cancel();
        doneExpected = false;
    }

    public void Resume() { }

    /// <summary>Stateless by design: every turn rebuilds its messages from the pet's own
    /// conversation, so a new chat needs nothing here.</summary>
    public void NewSession() { }

    public void Shutdown()
    {
        if (client == null) return;
        client.OnDelta -= HandleDelta;
        client.OnDone -= HandleDone;
        client.OnError -= HandleError;
        client.OnReasoning -= HandleReasoning;
        client.OnToolEvent -= HandleToolEvent;
        client.OnHarnessEvent -= HandleToolHarnessEvent;
        Cancel();
    }
}
