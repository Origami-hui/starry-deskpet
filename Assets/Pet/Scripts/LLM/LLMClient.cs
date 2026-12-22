using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Streaming OpenAI-compatible chat client with function-calling support.
/// Uses UnityWebRequest with a download handler that parses SSE incrementally.
/// Emits text chunks via OnDelta; when the model emits tool_calls they are accumulated,
/// executed through ToolRegistry, fed back as `tool` messages, and the request loops until the
/// model produces a final answer (or the round cap is hit). Tool-generated presentation events
/// (mood / motion) surface through <see cref="OnHarnessEvent"/> for the backend to normalize.
/// </summary>
public class LLMClient : MonoBehaviour
{
    public LLMConfig config = LLMConfig.Default();

    public event Action<string> OnDelta;
    public event Action<string> OnError;
    public event Action OnDone;
    /// <summary>DeepSeek reasoning_content stream (deep thinking, not answer text).</summary>
    public event Action<string> OnReasoning;
    /// <summary>Built-in web tool event (server_tool_event) from the DeepSeek SSE stream.</summary>
    public event Action<string> OnToolEvent;
    /// <summary>Tool calls executed locally that produce presentation events (mood/motion).</summary>
    public event Action<HarnessEvent> OnHarnessEvent;

    private readonly List<JObject> history = new List<JObject>();
    private UnityWebRequest currentRequest;
    private bool busy;

    // --- function calling loop state ----------------------------------------------------
    private const int MaxToolRounds = 3;
    private int toolRound;
    private JArray pendingAssistantToolCalls;   // assistant message's tool_calls for this round
    private StringBuilder reply;                // accumulates text content of this round
    // Error body captured from the raw response, used to surface the real API reason.
    private readonly StringBuilder errorBody = new StringBuilder();

    public bool IsBusy => busy;

    public void SetHistory(List<JObject> messages)
    {
        history.Clear();
        if (messages != null) history.AddRange(messages);
    }

    public List<JObject> GetHistory()
    {
        return new List<JObject>(history);
    }

    public void ClearHistory()
    {
        history.Clear();
    }

    /// <summary>Send a user turn. Starts a fresh function-calling loop (toolRound = 0).</summary>
    public void Send(string userText, string imagePath = null)
    {
        if (busy) return;
        if (string.IsNullOrEmpty(config.apiKey))
        {
            OnError?.Invoke("missing_api_key");
            return;
        }
        if (string.IsNullOrEmpty(userText) && string.IsNullOrEmpty(imagePath)) return;

        // The user message is a content-block array only when an image is attached; plain text
        // stays a string so the wire format (and existing history) is unchanged for normal turns.
        JToken userContent = userText;
        if (!string.IsNullOrEmpty(imagePath))
        {
            string mime;
            string b64 = ImageAttachment.ToBase64(imagePath, out mime);
            if (b64 != null)
            {
                var blocks = new JArray();
                if (!string.IsNullOrEmpty(userText))
                    blocks.Add(new JObject { ["type"] = "text", ["text"] = userText });
                blocks.Add(new JObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JObject { ["url"] = "data:" + mime + ";base64," + b64 }
                });
                userContent = blocks;
            }
            else
                OnError?.Invoke("图片无法读取（支持 PNG/JPEG/GIF/WebP，≤16MB）");
        }

        // Fresh turn: reset loop state and append THIS turn's user message to our own history.
        // (ChatController already fed prior turns via SetHistory; the pending user message was
        // never in it. Keeping it here makes tool follow-up rounds self-contained.)
        toolRound = 0;
        history.Add(new JObject { ["role"] = "user", ["content"] = userContent });
        StartRequest();
    }

    /// <summary>Build and issue one /chat/completions request from the current history.</summary>
    private void StartRequest()
    {
        if (string.IsNullOrEmpty(config.apiKey)) { OnError?.Invoke("missing_api_key"); busy = false; return; }

        var messages = new JArray();
        messages.Add(new JObject { ["role"] = "system", ["content"] = config.systemPrompt });
        foreach (var h in history) messages.Add(h);

        var body = new JObject
        {
            ["model"] = config.model,
            ["messages"] = messages,
            ["stream"] = true
        };

        bool isDeepSeek = string.IsNullOrEmpty(config.provider) ||
                          config.provider.Equals("deepseek", StringComparison.OrdinalIgnoreCase);
        if (isDeepSeek)
        {
            body["thinking"] = new JObject
            {
                ["type"] = config.deepThinking ? "enabled" : "disabled"
            };
            if (config.deepThinking)
                body["reasoning_effort"] = "high";

            // DeepSeek built-in web tools (kept from the original client).
            if (config.webTools)
            {
                body["tools"] = new JArray
                {
                    new JObject { ["type"] = "deepseek_web_search" },
                    new JObject { ["type"] = "deepseek_read_url" }
                };
            }
        }
        else if (config.deepThinking)
        {
            body["reasoning_effort"] = "medium";
        }

        // Function-calling tools: merged with DeepSeek built-ins when both are active.
        // Sent on every round (the model must see the catalog each time it is asked to call).
        JArray fcTools = null;
        if (config.functionTools)
        {
            fcTools = ToolRegistry.ToOpenAITools();
            if (fcTools.Count > 0)
            {
                var existing = body["tools"] as JArray;
                if (existing == null)
                {
                    body["tools"] = fcTools;
                }
                else
                {
                    foreach (var t in fcTools) existing.Add(t);
                }
                // A function-calling model must not be forced into a reasoning-only response;
                // tool_choice=auto is explicit and widely supported.
                body["tool_choice"] = "auto";
            }
        }

        string url = config.baseUrl.TrimEnd('/') + "/chat/completions";
        pendingUrl = url;
        pendingBody = body.ToString();
        attempt = 0;
        partialReceived = false;
        errorBody.Clear();
        reply = new StringBuilder();
        pendingAssistantToolCalls = new JArray();
        busy = true;
        StartRequestRaw();
    }

    private string pendingUrl;
    private string pendingBody;
    private int attempt;
    private bool partialReceived;
    private const int MaxAttempts = 3;

    private void StartRequestRaw()
    {
        var req = new UnityWebRequest(pendingUrl, "POST")
        {
            uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(pendingBody)),
            downloadHandler = new StreamSseHandler(this)
        };
        req.SetRequestHeader("Content-Type", "application/json");
        req.SetRequestHeader("Authorization", "Bearer " + config.apiKey);
        currentRequest = req;
        StartCoroutine(SendRoutine(req));
    }

    private System.Collections.IEnumerator SendRoutine(UnityWebRequest req)
    {
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            string reason = string.IsNullOrEmpty(req.error)
                ? ("HTTP " + req.responseCode)
                : req.error;
            string detail = ErrorDetail(errorBody.ToString());
            if (!string.IsNullOrEmpty(detail)) reason += " · " + detail;

            if (attempt < MaxAttempts - 1 && !partialReceived && IsTransient(reason))
            {
                attempt++;
                req.Dispose();
                currentRequest = null;
                float delay = 1.2f * (attempt + 1);
                Debug.LogWarning("[LLMClient] transient failure (" + reason + "), retry " +
                                 attempt + "/" + (MaxAttempts - 1) + " in " + delay + "s");
                yield return new WaitForSeconds(delay);
                StartRequestRaw();
                yield break;
            }

            currentRequest = null;
            busy = false;
            req.Dispose();
            OnError?.Invoke(reason);
            yield break;
        }

        currentRequest = null;
        req.Dispose();
        // Do NOT clear busy / emit OnDone here: CompleteContent() decides whether this round
        // produced tool calls (=> another request) or a final answer (=> OnDone).
    }

    /// <summary>
    /// Called by the SSE handler once a round's stream completes. If the model asked for tools,
    /// execute them, append the tool messages to history, and start the next round. Otherwise the
    /// turn is finished: emit the accumulated text and OnDone.
    /// </summary>
    private void CompleteRound(string fullText)
    {
        bool hasTools = pendingAssistantToolCalls != null && pendingAssistantToolCalls.Count > 0;
        if (!hasTools)
        {
            string text = fullText ?? "";
            if (!string.IsNullOrEmpty(text)) history.Add(new JObject { ["role"] = "assistant", ["content"] = text });
            busy = false;
            OnDone?.Invoke();
            return;
        }

        // Guard against a model that keeps calling tools forever.
        toolRound++;
        if (toolRound > 6)
        {
            Debug.LogWarning("[LLMClient] tool round limit reached; finishing without follow-up.");
            busy = false;
            OnDone?.Invoke();
            return;
        }

        // Append the assistant's tool_calls message (required by OpenAI-compatible APIs).
        history.Add(new JObject
        {
            ["role"] = "assistant",
            ["content"] = fullText ?? "",
            ["tool_calls"] = pendingAssistantToolCalls
        });

        // Execute each call; feed results back as `tool` messages.
        foreach (var call in pendingAssistantToolCalls)
        {
            string id = (string)call["id"];
            string fnName = (string)call["function"]?["name"];
            JObject args = new JObject();
            try
            {
                string a = (string)call["function"]?["arguments"];
                if (!string.IsNullOrEmpty(a)) args = JObject.Parse(a);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LLMClient] bad tool args: " + e.Message);
            }

            OnToolEvent?.Invoke(fnName + " " + (args != null ? args.ToString(Formatting.None) : "{}"));

            string result;
            try { result = ToolRegistry.Execute(fnName, args, ev => OnHarnessEvent?.Invoke(ev)); }
            catch (Exception e) { result = "{\"ok\":false,\"error\":" + JsonConvert.ToString(e.Message) + "}"; }

            history.Add(new JObject
            {
                ["role"] = "tool",
                ["tool_call_id"] = id,
                ["content"] = result
            });
        }

        // Next round.
        StartRequest();
    }

    private static string ErrorDetail(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try
        {
            var j = JObject.Parse(raw);
            string m = (string)(j["error"]?["message"] ?? j["message"]);
            if (!string.IsNullOrEmpty(m)) return m.Length > 300 ? m.Substring(0, 300) : m;
        }
        catch { }
        string flat = raw.Replace("\r", "").Replace("\n", " ").Trim();
        return flat.Length > 300 ? flat.Substring(0, 300) : flat;
    }

    private static bool IsTransient(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return false;
        string r = reason.ToLowerInvariant();
        return r.Contains("ssl") || r.Contains("cannot resolve") || r.Contains("timeout")
               || r.Contains("connection reset") || r.Contains("unable to complete");
    }

    public void AppendAssistantToHistory(string content)
    {
        history.Add(new JObject { ["role"] = "assistant", ["content"] = content });
        if (history.Count > 60) history.RemoveAt(0);
    }

    public void Cancel()
    {
        if (currentRequest != null)
        {
            currentRequest.Abort();
            currentRequest = null;
        }
        busy = false;
    }

    /// <summary>Incremental SSE parser with tool_calls accumulation.</summary>
    private class StreamSseHandler : DownloadHandlerScript
    {
        private readonly LLMClient owner;
        private readonly StringBuilder buffer = new StringBuilder();
        // tool_calls are keyed by index; name/arguments arrive in fragments.
        private readonly Dictionary<int, JObject> toolCalls = new Dictionary<int, JObject>();

        public StreamSseHandler(LLMClient owner) : base(new byte[8192])
        {
            this.owner = owner;
        }

        protected override bool ReceiveData(byte[] data, int dataLength)
        {
            if (data == null || dataLength == 0) return true;
            if (owner.errorBody.Length < 4096)
                owner.errorBody.Append(Encoding.UTF8.GetString(data, 0, Math.Min(dataLength, 4096)));
            buffer.Append(Encoding.UTF8.GetString(data, 0, dataLength));

            int newline;
            while ((newline = IndexOfNewline(buffer)) >= 0)
            {
                string line = buffer.ToString(0, newline).TrimEnd('\r');
                buffer.Remove(0, newline + 1);

                if (!line.StartsWith("data:")) continue;
                string payload = line.Substring(5).Trim();
                if (string.IsNullOrEmpty(payload) || payload == "[DONE]") continue;

                try
                {
                    var json = JObject.Parse(payload);
                    var chunk = json["choices"]?[0];
                    var delta = chunk?["delta"];
                    if (delta == null) continue;

                    var deltaContent = delta["content"]?.ToString();
                    if (!string.IsNullOrEmpty(deltaContent))
                    {
                        owner.reply.Append(deltaContent);
                        owner.partialReceived = true;
                        owner.OnDelta?.Invoke(deltaContent);
                    }

                    var reasoning = delta["reasoning_content"]?.ToString();
                    if (!string.IsNullOrEmpty(reasoning)) owner.OnReasoning?.Invoke(reasoning);

                    var toolEvent = json["choices"]?[0]?["server_tool_event"];
                    if (toolEvent != null) owner.OnToolEvent?.Invoke(toolEvent.ToString(Formatting.None));

                    // Accumulate tool_calls fragments.
                    var calls = delta["tool_calls"] as JArray;
                    if (calls != null)
                    {
                        foreach (var tc in calls)
                        {
                            int idx = tc["index"] != null ? (int)tc["index"] : 0;
                            if (!toolCalls.ContainsKey(idx))
                            {
                                toolCalls[idx] = new JObject
                                {
                                    ["id"] = (string)tc["id"],
                                    ["type"] = "function",
                                    ["function"] = new JObject { ["name"] = "", ["arguments"] = "" }
                                };
                            }
                            var stored = toolCalls[idx];
                            if (tc["id"] != null) stored["id"] = (string)tc["id"];
                            var fn = tc["function"] as JObject;
                            if (fn != null)
                            {
                                var sfn = (JObject)stored["function"];
                                string nameFrag = (string)fn["name"];
                                if (!string.IsNullOrEmpty(nameFrag))
                                    sfn["name"] = (string)sfn["name"] + nameFrag;
                                string argFrag = (string)fn["arguments"];
                                if (!string.IsNullOrEmpty(argFrag))
                                    sfn["arguments"] = (string)sfn["arguments"] + argFrag;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[LLMClient] SSE parse: " + ex.Message);
                }
            }
            return true;
        }

        protected override void CompleteContent()
        {
            if (buffer.Length > 0)
            {
                string last = buffer.ToString().Trim();
                buffer.Clear();
                if (last.StartsWith("data:"))
                {
                    string payload = last.Substring(5).Trim();
                    if (payload != "[DONE]")
                    {
                        try
                        {
                            var delta = JObject.Parse(payload)["choices"]?[0]?["delta"];
                            var d = delta?["content"]?.ToString();
                            if (!string.IsNullOrEmpty(d)) { owner.reply.Append(d); owner.partialReceived = true; owner.OnDelta?.Invoke(d); }
                        }
                        catch { }
                    }
                }
            }

            // Transfer accumulated tool calls in index order.
            var arr = new JArray();
            foreach (var kv in new SortedDictionary<int, JObject>(toolCalls)) arr.Add(kv.Value);
            owner.pendingAssistantToolCalls = arr;
            toolCalls.Clear();

            owner.CompleteRound(owner.reply.ToString());
        }

        private static int IndexOfNewline(StringBuilder sb)
        {
            for (int i = 0; i < sb.Length; i++)
                if (sb[i] == '\n') return i;
            return -1;
        }
    }
}
