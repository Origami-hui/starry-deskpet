using System;
using System.Collections.Generic;

/// <summary>
/// Stable capabilities a harness backend can advertise. The presentation layer uses this
/// bitmask to decide which entry points to show - never a concrete backend type check.
/// This is the contract that makes backends pluggable (PRD F1 / Tech Design §3.1).
/// </summary>
[Flags]
public enum HarnessCapability
{
    None = 0,
    Chat = 1,
    Stream = 2,
    Memory = 4,
    Tools = 8,
    Proactive = 16,
    TTS = 32,
    LongTermMemory = 64,
    QQ = 128,
    AgentTools = 256   // full agent loop (DSH yes, Local no)
}

public enum HarnessStatus { Idle, Thinking, Error }

/// <summary>
/// Normalized events every backend emits and the presentation layer consumes. No backend
/// concept (session / host.json / token) ever leaks through this vocabulary.
/// </summary>
public abstract class HarnessEvent { }

public class TextDeltaEvent : HarnessEvent
{
    public string Text;
    public TextDeltaEvent(string text) { Text = text; }
}

public class TurnDoneEvent : HarnessEvent
{
    public string RawReply;
    public string Mood;        // happy | sad | surprised | thinking | angry | neutral (nullable)
    public float Intensity;    // 0..1
    public bool HasMood;
    public TurnDoneEvent(string raw, string mood, float intensity)
    {
        RawReply = raw; Mood = mood; Intensity = intensity; HasMood = !string.IsNullOrEmpty(mood);
    }
}

public class StatusChangedEvent : HarnessEvent
{
    public HarnessStatus Status;
    public StatusChangedEvent(HarnessStatus s) { Status = s; }
}

/// <summary>
/// A mood/motion tool was executed mid-turn (function calling). Unlike TurnDoneEvent.HasMood
/// (DSH attaches mood to the final message), this fires as soon as the tool call is handled,
/// so the pet reacts even while the model is still composing its answer.
/// </summary>
public class MoodEvent : HarnessEvent
{
    public string Mood;
    public float Intensity;
    public MoodEvent(string mood, float intensity) { Mood = mood; Intensity = intensity; }
}

public class ActionRequestedEvent : HarnessEvent
{
    public string Name;
    public Dictionary<string, string> Args;
    public ActionRequestedEvent(string name, Dictionary<string, string> args)
    {
        Name = name; Args = args ?? new Dictionary<string, string>();
    }
}

public class ProactiveMessageEvent : HarnessEvent
{
    public string Text;
    public ProactiveMessageEvent(string text) { Text = text; }
}

/// <summary>
/// A proactive turn finished (主动搭话): the pet started a conversation on her own.
/// It is deliberately a **different** event from <see cref="TurnDoneEvent"/> so the reply
/// never lands in the conversation the user is having — it goes into the separate
/// 「[主动] Starry 主动搭话」 transcript instead.
/// </summary>
public class ProactiveTurnDoneEvent : HarnessEvent
{
    public string RawReply;
    public string Mood;
    public float Intensity;
    public bool HasMood;
    public ProactiveTurnDoneEvent(string raw, string mood, float intensity)
    {
        RawReply = raw; Mood = mood; Intensity = intensity; HasMood = !string.IsNullOrEmpty(mood);
    }
}

public class BackendUnavailableEvent : HarnessEvent
{
    public string Reason;
    public BackendUnavailableEvent(string reason) { Reason = reason; }
}

/// <summary>
/// A single request failed (HTTP error, network error, ...) but the backend itself is still
/// usable. The registry forwards this unchanged; unlike BackendUnavailableEvent it does NOT
/// trigger degradation. The controller surfaces the message to the user and clears the bubble.
/// </summary>
public class BackendErrorEvent : HarnessEvent
{
    public string Message;
    public BackendErrorEvent(string message) { Message = message; }
}

/// <summary>Kind of a "behind the scenes" entry rendered in the collapsible process card.</summary>
public enum HarnessTraceKind { Reasoning, ToolCall, ToolResult, Status, Error }

/// <summary>
/// One observable step of a turn: deep reasoning, tool invocation/result, backend status or
/// an error. Backends normalize their own protocol into this vocabulary, so the chat panel can
/// render a WorkBuddy-style collapsible "process" block without knowing any backend detail.
/// </summary>
public class HarnessTraceEvent : HarnessEvent
{
    public HarnessTraceKind Kind;
    public string Title;
    public string Detail;
    public HarnessTraceEvent(HarnessTraceKind kind, string title, string detail = "")
    {
        Kind = kind; Title = title ?? ""; Detail = detail ?? "";
    }
}

/// <summary>Per-turn policy. Mode is a strategy-layer concept, not a backend implementation.</summary>
public class TurnOptions
{
    public bool AgentLoop;
    /// <summary>
    /// Optional local image file to attach to this turn. Backends that support images turn this
    /// into an image content block; backends that don't ignore it. Never persisted in history.
    /// </summary>
    public string ImagePath;
    /// <summary>
    /// This turn is a **proactive** one (主动搭话): the pet speaks first, unprompted. The
    /// backend routes it into the agent's own session (her persona / history / tools) and
    /// reports the answer as a ProactiveTurnDoneEvent, not as a normal turn.
    /// </summary>
    public bool Proactive;
    public static TurnOptions Chat { get { return new TurnOptions { AgentLoop = false }; } }
    public static TurnOptions Agent { get { return new TurnOptions { AgentLoop = true }; } }
    public static TurnOptions WithImage(bool agentLoop, string imagePath)
    {
        return new TurnOptions { AgentLoop = agentLoop, ImagePath = imagePath };
    }
}

/// <summary>Configuration handed to a backend. Deliberately does not expose other backends.</summary>
public class HarnessContext
{
    public string ApiKey;
    public string BaseUrl;      // 当前大模型 API 的 base url（仅本地直连用）
    public string Model;        // 当前大模型 API 的模型（仅本地直连用）
    public string Provider;     // 当前大模型厂商 id（deepseek/openai/doubao/qwen/custom）
    /// <summary>DSH 大脑专用凭据与模型，独立于上面的大模型 API。</summary>
    public string DshApiKey;
    public string DshModel;
    /// <summary>DSH 大脑服务商 id：deepseek = 官方适配器；openai / doubao / qwen / custom = pi-ai 路由。</summary>
    public string DshProvider = "deepseek";
    /// <summary>第三方服务商的 API 地址（OpenAI 兼容 /chat/completions；DeepSeek 官方不用）。</summary>
    public string DshBaseUrl;
    public string SystemPrompt;
    /// <summary>DeepSeek 深度思考开关。DSH 官方适配器映射为 reasoningEffort=high / off（第三方 pi-ai 路由不传）。</summary>
    public bool DeepThinking = true;
    public string DshRuntimeDir; // directory holding the bundled DSH sdk runtime (may be empty)
    public string DshHomeDir;    // DSH_HOME working dir (persistent sessions live here)
    public string DshSessionId;  // last session id to resume (may be empty)
    public string PermissionMode = "danger-full-access";
    public bool ApprovalRequests = false;
    /// <summary>Whether to mount the pet tool MCP server into DSH (function calling tools).</summary>
    public bool ToolsEnabled = true;
    /// <summary>Optional explicit Python interpreter path for the MCP bridge (empty => auto-detect).</summary>
    public string PythonPath = "";
    /// <summary>Defer the SDK runtime launch until the first chat turn (saves ~190 MB while idle).</summary>
    public bool DshLazyStart = true;
    /// <summary>Minutes of inactivity after which the DSH runtime shuts down (0 = stay resident).
    /// The next Send lazily starts it again and resumes the same session.</summary>
    public int DshIdleStopMinutes = 30;
    /// <summary>Absolute path of the shared skills root (SKILL.md folders), mounted into DSH.</summary>
    public string SkillsRoot = "";
    public bool SkillsEnabled = true;
    /// <summary>Skill names disabled in PetConfig; excluded from DSH's tool-skill plugin.</summary>
    public List<string> SkillsDisabled = new List<string>();
    public Action<string> SaveSessionId; // callback to persist a (new) session id
    public Action<string, string> Notify; // (title, message) optional UI toast
}

/// <summary>
/// The single, stable backend contract. Implementations own their protocol / process; the pet
/// only calls these methods and listens to OnEvent.
/// </summary>
public interface IHarnessBackend
{
    string Id { get; }
    string DisplayName { get; }
    HarnessCapability Capabilities { get; }
    bool IsAvailable { get; }

    void Initialize(HarnessContext ctx);
    void Send(string text, TurnOptions options);
    void Resume();
    void Cancel();
    /// <summary>Drop the backend's own conversation state (new chat / deleted chat).</summary>
    void NewSession();
    void Shutdown();

    event Action<HarnessEvent> OnEvent;
}

/// <summary>Conversation truth, decoupled from any backend transport.</summary>
public interface IBackendSession
{
    List<ChatMessage> GetHistory();
    void Append(string role, string text);
    void Save();
    void Resume();
}
