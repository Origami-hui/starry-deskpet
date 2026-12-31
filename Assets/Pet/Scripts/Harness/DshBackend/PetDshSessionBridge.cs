using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Bridges DSH session events to normalized HarnessEvents. Owns: session id, prompt enqueue,
/// turn boundary detection (session.status idle / turn/end), assistant text extraction, and
/// emotion/motion tool-call parsing (set_emotion / play_motion) with inline [mood:] fallback.
///
/// Verified protocol shapes (HEAD bb6cdc3):
///  - session/event notification: { method:"session.event", params:{ sessionId, event:{ type, data, seq } } }
///  - assistant text: event.type=="assistant/message", event.data.message.content[] text blocks have .text
///  - tool call: content block type=="tool-call", .name + .arguments (JSON string)
///  - turn end: session.status notification { status:"idle" } or event.type=="turn/end"
///  - prompt result: { messageId } (durable enqueue receipt, NOT a model result)
/// </summary>
public class PetDshSessionBridge
{
    private readonly PetDshJsonRpc rpc;
    private string sessionId;
    private string pendingMessageId;
    private readonly List<string> assistantTexts = new List<string>();
    private string mood;
    private float intensity;
    private readonly List<string> motions = new List<string>();
    // tool/call session events and assistant message tool-call blocks describe the same call;
    // dedupe on (name, raw arguments) so the process card shows each invocation once.
    private readonly HashSet<string> seenCalls = new HashSet<string>();
    private bool turnActive;
    private bool receiptSeen;
    private bool turnProactive;
    private string turnEndError;
    private Action<HarnessEvent> emit;

    // Inline [mood:xxx] / [mood:xxx|0.8] fallback, stripped from display text.
    private static readonly Regex MoodTag = new Regex(@"\s*\[\s*mood\s*:\s*([a-zA-Z]+)\s*(\|\s*([0-9.]+)\s*)?\]", RegexOptions.IgnoreCase);

    public string SessionId { get { return sessionId; } }
    public bool TurnActive { get { return turnActive; } }
    public Action<string> OnSessionIdChanged;

    public PetDshSessionBridge(PetDshJsonRpc rpc) { this.rpc = rpc; }

    public void Bind(Action<HarnessEvent> eventSink)
    {
        emit = eventSink;
        rpc.OnNotification += HandleNotification;
    }

    public void Unbind()
    {
        rpc.OnNotification -= HandleNotification;
    }

    /// <summary>Set a session id to send on (mints a fresh one when empty).</summary>
    public void SetSession(string id)
    {
        sessionId = string.IsNullOrEmpty(id) ? NewSessionId() : id;
        OnSessionIdChanged?.Invoke(sessionId);
    }

    private static string NewSessionId()
    {
        return "session-" + Guid.NewGuid().ToString("N");
    }

    /// <summary>Resume a persisted session (no new input). session/resume returns {}.</summary>
    public void Resume(string id, string permissionMode, Action<bool> done)
    {
        if (string.IsNullOrEmpty(id)) { done?.Invoke(false); return; }
        sessionId = id;
        var p = new JObject { ["sessionId"] = id };
        if (!string.IsNullOrEmpty(permissionMode)) p["permissionMode"] = permissionMode;
        rpc.Request("session/resume", p, (result, error) =>
        {
            bool ok = error == null;
            if (ok) OnSessionIdChanged?.Invoke(sessionId);
            done?.Invoke(ok);
        });
    }

    /// <summary>
    /// Enqueue one user turn. Activity ends when status goes idle (SDK client run() contract).
    /// <paramref name="proactive"/> marks a **主动搭话** turn: the pet opened the conversation
    /// herself, so the answer is reported as a ProactiveTurnDoneEvent and never lands in the
    /// conversation the user is having.
    /// </summary>
    public void Send(string text, bool agentLoop, string imagePath = null, bool proactive = false)
    {
        if (string.IsNullOrEmpty(sessionId)) SetSession(null);
        assistantTexts.Clear();
        mood = null;
        intensity = 0f;
        motions.Clear();
        seenCalls.Clear();
        pendingMessageId = null;
        receiptSeen = false;
        turnEndError = null;
        turnActive = true;
        turnProactive = proactive;

        emit?.Invoke(new StatusChangedEvent(HarnessStatus.Thinking));
        EmitTrace(HarnessTraceKind.Status, "已提交到 DSH 智能体", "会话 " + sessionId);

        var content = new JArray();
        if (!string.IsNullOrEmpty(text))
            content.Add(new JObject { ["type"] = "text", ["text"] = text });

        // Verified against the bundled runtime: {"type":"image","data":base64,"mimeType":...}
        // is stored as an attachment and deepseek-flash reads it via its read_image tool.
        if (!string.IsNullOrEmpty(imagePath))
        {
            string mime;
            string b64 = ImageAttachment.ToBase64(imagePath, out mime);
            if (b64 != null)
                content.Add(new JObject
                {
                    ["type"] = "image",
                    ["data"] = b64,
                    ["mimeType"] = mime
                });
            else
                emit?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "图片未能附上",
                    "文件过大或格式不支持（支持 PNG/JPEG/GIF/WebP，≤16MB）"));
        }

        var p = new JObject { ["sessionId"] = sessionId, ["contentBlocks"] = content };
        rpc.Request("session/prompt", p, (result, error) =>
        {
            if (error != null)
            {
                turnActive = false;
                string why = "prompt failed: " + (PetJson.StrOrNull(error["message"]) ?? "unknown");
                emit?.Invoke(new StatusChangedEvent(HarnessStatus.Error));
                // Surface the real failure to the panel instead of only degrading silently.
                emit?.Invoke(new HarnessTraceEvent(HarnessTraceKind.Error, "发送请求失败", why));
                emit?.Invoke(new BackendErrorEvent(why));
                emit?.Invoke(new BackendUnavailableEvent("prompt_failed"));
                return;
            }
            pendingMessageId = PetJson.StrOrNull(result?["messageId"]);
            // Note: receipt is a queue ack, not a model result. Activity completes on status idle.
        });
    }

    private void HandleNotification(JObject note)
    {
        // A malformed frame must never abort the turn: an exception here used to propagate out
        // of Pump() and skip FinishTurn(), leaving the reply bubble stuck on "…" forever.
        try { HandleNotificationInner(note); }
        catch (Exception e) { Debug.LogWarning("[DSH] event handler error: " + e.Message + "\n" + e.StackTrace); }
    }

    private void HandleNotificationInner(JObject note)
    {
        string method = PetJson.StrOrNull(note["method"]);
        var ps = note["params"] as JObject;
        if (ps == null) return;

        if (method == "session.status")
        {
            if (PetJson.StrOrNull(ps["sessionId"]) != sessionId) return;
            string status = PetJson.StrOrNull(ps["status"]);
            // Receipt is only a queue ack; the turn is over when the session goes idle. Requiring
            // the receipt here meant a missing/late agent-inbox frame hung the bubble forever.
            if (status == "idle" && turnActive)
                FinishTurn();
            return;
        }

        if (method != "session.event") return;
        if (PetJson.StrOrNull(ps["sessionId"]) != sessionId) return;
        var ev = ps["event"] as JObject;
        if (ev == null) return;
        string type = PetJson.StrOrNull(ev["type"]);

        // Receipt detection: the first event of this turn is agent/inbox/spliced containing our messageId.
        if (!receiptSeen && type == "agent/inbox/spliced" && !string.IsNullOrEmpty(pendingMessageId))
        {
            var inserted = ev["data"]?["inserted"] as JArray;
            if (inserted != null)
            {
                foreach (var m in inserted)
                    if (PetJson.StrOrNull(m?["id"]) == pendingMessageId) { receiptSeen = true; break; }
            }
        }

        // Every session event is a candidate for the collapsible process card.
        EmitTraceFor(type, ev);

        if (type == "assistant/message")
        {
            var data = ev["data"] as JObject;
            var message = data?["message"] as JObject;
            var content = message?["content"] as JArray;
            if (content == null) return;
            foreach (var block in content)
            {
                string bt = PetJson.StrOrNull(block?["type"]);
                if (bt == "text")
                {
                    string txt = PetJson.StrOrNull(block["text"]);
                    if (!string.IsNullOrEmpty(txt)) assistantTexts.Add(txt);
                }
                else if (bt == "reasoning")
                {
                    // dsh-llm ReasoningBlock: { type:"reasoning", text }. Deep thinking is
                    // never shown in the answer bubble, only in the process card.
                    string txt = PetJson.StrOrNull(block["text"]);
                    if (!string.IsNullOrEmpty(txt))
                        EmitTrace(HarnessTraceKind.Reasoning, "深度思考", Compact(txt, 2000));
                }
                else if (bt == "tool-call")
                {
                    string name = PetJson.StrOrNull(block["name"]);
                    string args = PetJson.StrOrNull(block["arguments"]);
                    ParseToolCall(name, args);
                    EmitToolCall(name, args);
                }
            }
        }
        else if (type == "turn/end" && turnActive)
        {
            FinishTurn();
        }
    }

    /// <summary>
    /// Safe JToken -> string. Newtonsoft's explicit string cast throws for JObject/JArray
    /// ("Can not convert Object to String"), which is exactly what killed the turn handler:
    /// turn/end carries data.reason as {kind:"completed"} / {kind:"error",error:{...}}.
    /// </summary>
    /// <summary>
    /// Translate DSH's dsh-session event vocabulary into normalized trace entries.
    /// Verified against packages/core/session/src/known-event-types.ts and
    /// packages/llm/llm/src/types.ts (text / reasoning / tool-call content blocks).
    /// </summary>
    private void EmitTraceFor(string type, JObject ev)
    {
        var d = ev["data"] as JObject;
        switch (type)
        {
            case "tool/call":
                string name = PetJson.StrOrNull(d?["name"]);
                string args = PetJson.StrOrNull(d?["arguments"]) ?? "";
                // Emotion / motion tools may arrive as a standalone session event.
                ParseToolCall(name, args);
                EmitToolCall(name, args);
                break;
            case "tool/result":
                EmitToolResult(d);
                break;
            case "assistant/attempt":
                var stream = d?["stream"] as JArray;
                EmitTrace(HarnessTraceKind.Status, "模型请求未产生回复",
                    "已记录 " + (stream != null ? stream.Count : 0) + " 段原始流（重试 / 取消 / 流错误）");
                break;
            case "llm/retry":
            case "llm/retry-started":
                EmitTrace(HarnessTraceKind.Status, "模型请求重试", type);
                break;
            case "turn/end":
                // reason is NOT a string: {kind:"completed"} or {kind:"error",error:{message,code}}.
                // The old (string) cast threw here and killed the whole notification handler.
                var reasonTok = d?["reason"];
                var reasonObj = reasonTok as JObject;
                string kind = PetJson.StrOrNull(reasonObj != null ? reasonObj["kind"] : reasonTok);
                string failure = PetJson.StrOrNull(reasonObj?["error"]?["message"]) ?? PetJson.StrOrNull(reasonObj?["error"]?["code"]);
                if (string.IsNullOrEmpty(failure)) failure = PetJson.StrOrNull(reasonObj?["error"]);
                if (string.IsNullOrEmpty(failure) && reasonTok != null && reasonObj == null)
                    failure = PetJson.StrOrNull(reasonTok);
                if (!string.IsNullOrEmpty(failure))
                {
                    turnEndError = failure;
                    EmitTrace(HarnessTraceKind.Error, "回合出错", Compact(failure, 600));
                }
                else if (!string.IsNullOrEmpty(kind) && kind != "completed")
                {
                    EmitTrace(HarnessTraceKind.Status, "回合结束", kind);
                }
                break;
            case "step/start":
            case "tool-workflow/run-start":
                EmitTrace(HarnessTraceKind.Status, "开始一步", type);
                break;
        }
    }

    private void EmitToolCall(string name, string arguments)
    {
        if (string.IsNullOrEmpty(name)) return;
        // The same call is reported twice (session tool/call event + assistant/message block) with
        // only whitespace differences in the JSON, which used to show the call twice in the card.
        if (!seenCalls.Add(CallKey(name, arguments))) return;
        EmitTrace(HarnessTraceKind.ToolCall, "调用工具 · " + name, Compact(arguments ?? "", 600));
    }

    private static string CallKey(string name, string args)
    {
        return string.IsNullOrEmpty(args)
            ? name
            : name + "\u0001" + Regex.Replace(args, @"\s+", "");
    }

    private void EmitToolResult(JObject data)
    {
        var msg = data?["message"] as JObject;
        var blocks = msg?["content"] as JArray;
        var texts = new List<string>();
        if (blocks != null)
            foreach (var b in blocks)
            {
                string t = PetJson.StrOrNull(b?["text"]);
                if (!string.IsNullOrEmpty(t)) texts.Add(t);
            }
        var err = data?["error"] as JObject;
        bool failed = err != null || (bool?)msg?["isError"] == true;
        string reason = PetJson.StrOrNull(err?["reason"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["code"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["name"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["message"]);
        string detail = string.Join("\n", texts);
        if (!string.IsNullOrEmpty(reason)) detail = reason + (detail.Length > 0 ? " · " + detail : "");
        EmitTrace(failed ? HarnessTraceKind.Error : HarnessTraceKind.ToolResult,
            failed ? "工具执行失败" : "工具返回结果", Compact(detail, 800));
        // The MCP Python server writes memories.jsonl during tool execution; the tool-call
        // notification above fires before that write, so refresh the UI from disk now.
        PetMemoryStore.NotifyExternalChange();
    }

    private void EmitTrace(HarnessTraceKind kind, string title, string detail)
    {
        emit?.Invoke(new HarnessTraceEvent(kind, title, detail));
    }

    private static string Compact(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", "").Trim();
        return s.Length > max ? s.Substring(0, max) + "…" : s;
    }

    private void ParseToolCall(string name, string argumentsJson)
    {
        if (string.IsNullOrEmpty(name)) return;
        JObject args = null;
        try { if (!string.IsNullOrEmpty(argumentsJson)) args = JObject.Parse(argumentsJson); } catch { }
        string n = name.ToLowerInvariant();
        // DSH prefixes MCP tools as `mcp__<serverName>__<toolName>` (e.g.
        // mcp__starry__set_emotion). Strip that prefix so both the MCP route and a future
        // native tool route land on the same handler.
        int sep = n.IndexOf("__");
        if (n.StartsWith("mcp__") && sep >= 0)
        {
            int last = n.LastIndexOf("__");
            if (last > sep) n = n.Substring(last + 2);
        }
        if (n == "set_emotion")
        {
            mood = PetJson.StrOrNull(args?["emotion"]) ?? PetJson.StrOrNull(args?["mood"]);
            float.TryParse(args?["intensity"]?.ToString(), out intensity);
            if (intensity <= 0f) intensity = 0.7f;
        }
        else if (n == "play_motion")
        {
            string motion = PetJson.StrOrNull(args?["name"]) ?? PetJson.StrOrNull(args?["motion"]);
            if (!string.IsNullOrEmpty(motion)) motions.Add(motion);
        }
        else if (n == "remember_memory" || n == "recall_memory" || n == "update_memory" ||
                 n == "forget_memory" || n == "pin_memory")
        {
            // The MCP Python server already writes/reads the structured store and returns the
            // real result to the model; this event only asks the settings UI to refresh its view.
            PetMemoryStore.NotifyExternalChange();
        }
    }

    /// <summary>Complete the turn: join text, strip mood tags, emit TurnDone + actions.</summary>
    private void FinishTurn()
    {
        if (!turnActive) return;
        turnActive = false;
        receiptSeen = false;
        bool proactive = turnProactive;
        turnProactive = false;

        string raw = string.Join("", assistantTexts);

        // Inline [mood:] fallback when no tool call provided one.
        if (string.IsNullOrEmpty(mood))
        {
            var m = MoodTag.Match(raw);
            if (m.Success)
            {
                mood = m.Groups[1].Value.ToLowerInvariant();
                if (m.Groups[3].Success) float.TryParse(m.Groups[3].Value, out intensity);
                if (intensity <= 0f) intensity = 0.7f;
            }
        }
        string clean = MoodTag.Replace(raw, "").Trim();

        PetMemoryStore.NotifyExternalChange();
        emit?.Invoke(new StatusChangedEvent(HarnessStatus.Idle));

        if (string.IsNullOrEmpty(clean))
        {
            // No assistant text at all: say why instead of leaving an empty "…" bubble on screen.
            string why = string.IsNullOrEmpty(turnEndError)
                ? "模型这一轮没有返回正文（可能被内容过滤或请求被取消）"
                : "回合在产出正文前失败：" + turnEndError;
            Debug.LogWarning("[DSH] empty turn: " + why);
            EmitTrace(HarnessTraceKind.Error, "没有正文", Compact(why, 600));
            emit?.Invoke(new BackendErrorEvent(why));
            return;
        }

        if (proactive)
        {
            // 主动搭话：独立事件。ChatController 把它转给「主动搭话」会话，不碰当前聊天。
            emit?.Invoke(new ProactiveTurnDoneEvent(clean, mood, intensity));
        }
        else
        {
            emit?.Invoke(new TurnDoneEvent(clean, mood, intensity));
        }
        foreach (var motion in motions)
            emit?.Invoke(new ActionRequestedEvent("play_motion", new Dictionary<string, string> { ["name"] = motion }));
    }

    public void Cancel()
    {
        if (!turnActive) return;
        turnActive = false;
        turnProactive = false;
        assistantTexts.Clear();
        emit?.Invoke(new StatusChangedEvent(HarnessStatus.Idle));
    }
}
