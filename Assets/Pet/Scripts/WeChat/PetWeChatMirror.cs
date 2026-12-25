using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Mirrors WeChat (dsh-im / dsh-weixin) conversations into the pet's local chats.json so the
/// same transcripts can be read inside the pet's 对话 / 历史 cards.
///
/// The hidden IM host writes each DSH session as a multi-frame zstd stream at
///   {dsh-im-home}/sessions/{cwd-slug}/{sessionId}/session.v4.jsonl.zstd
/// and maps conversation keys ("p2p:&lt;userId&gt;") to session ids in
///   {dsh-im-home}/integrations/dsh-weixin/accounts/&lt;botId&gt;/state.json
/// We track which session belongs to WeChat, decode changed logs with the bundled zstd.exe
/// (off the main thread), extract real user turns + assistant text, and store them as a
/// read-only Conversation (source = "wechat") keyed by "wechat-&lt;sessionId&gt;".
/// </summary>
public class PetWeChatMirror : MonoBehaviour
{
    public static PetWeChatMirror Instance { get; private set; }

    /// <summary>Raised on the main thread when a mirrored conversation gains a new message.</summary>
    public event Action<Conversation, ChatMessage> OnIncoming;

    private class SessionData
    {
        public string sessionId;
        public string title;
        public List<ChatMessage> messages = new List<ChatMessage>();
        public long lastTimeMs;
    }

    // ---- parsing state (one Parse call owns its instance) -------------------
    private sealed class ParseState
    {
        public SessionData data;
        public ChatMessage assistant;
        public List<string> texts = new List<string>();
        public List<string> imageBlocks = new List<string>();
        public HashSet<string> seenFileCalls = new HashSet<string>();
        public readonly HashSet<string> seenCalls = new HashSet<string>();
        public readonly HashSet<string> seenUserIds = new HashSet<string>();
    }

    private PetConfig config;
    private ChatController chat;
    private bool active;
    private string imHome;
    private string zstdExe;
    private float nextScanAt;
    private Task<List<SessionData>> scanTask;
    // Path -> "length:lastWriteTicks". Only touched from the worker thread once a scan finishes.
    private readonly Dictionary<string, string> fileStamps = new Dictionary<string, string>();
    private readonly HashSet<string> warned = new HashSet<string>();

    void Awake()
    {
        Instance = this;
    }

    void OnDestroy()
    {
        active = false;
        if (Instance == this) Instance = null;
    }

    public void Bind(ChatController controller)
    {
        chat = controller;
    }

    /// <summary>Called on boot and by the settings toggle / 保存设置.</summary>
    public void ApplyConfig(PetConfig cfg)
    {
        config = cfg;
        bool on = cfg != null && cfg.BrainEnabled && cfg.wechat != null && cfg.wechat.enabled && cfg.wechat.mirrorHistory;
        if (!on)
        {
            active = false;
            return;
        }
        if (active) return;
        imHome = Path.Combine(Application.persistentDataPath, "dsh-im-home");
        zstdExe = Path.Combine(Application.streamingAssetsPath, "zstd", "zstd.exe");
        active = true;
        nextScanAt = 0f;
    }

    void Update()
    {
        if (!active) return;
        if (scanTask == null)
        {
            if (Time.unscaledTime < nextScanAt) return;
            if (string.IsNullOrEmpty(imHome) || !Directory.Exists(imHome)) { nextScanAt = Time.unscaledTime + 3f; return; }
            if (string.IsNullOrEmpty(zstdExe) || !File.Exists(zstdExe))
            {
                if (warned.Add("zstd")) Debug.LogWarning("[WeChatMirror] missing zstd.exe at " + zstdExe);
                nextScanAt = Time.unscaledTime + 10f;
                return;
            }
            string home = imHome;
            string exe = zstdExe;
            var stamps = fileStamps;
            scanTask = Task.Run(() => Scan(home, exe, stamps));
            return;
        }
        if (!scanTask.IsCompleted) return;

        var task = scanTask;
        scanTask = null;
        nextScanAt = Time.unscaledTime + 1.5f;
        if (!active)
        {
            // Feature was switched off mid-scan: drop the results and forget the stamps so
            // a later re-enable re-reads everything instead of skipping files already stamped.
            fileStamps.Clear();
            return;
        }
        List<SessionData> list = null;
        if (task.Status == TaskStatus.RanToCompletion) list = task.Result;
        else if (task.IsFaulted && warned.Add("scan"))
            Debug.LogWarning("[WeChatMirror] scan failed: " + task.Exception.GetBaseException().Message);
        if (list == null || list.Count == 0) return;
        ApplyResults(list);
    }

    // ---- worker thread: scan + decode --------------------------------------

    private static List<SessionData> Scan(string home, string zstdExe, Dictionary<string, string> stamps)
    {
        var results = new List<SessionData>();
        var sessionIds = CollectWeChatSessionIds(home);
        if (sessionIds.Count == 0) return results;

        string sessionsDir = Path.Combine(home, "sessions");
        if (!Directory.Exists(sessionsDir)) return results;

        try
        {
            foreach (var slugDir in Directory.GetDirectories(sessionsDir))
            {
                foreach (var sessDir in Directory.GetDirectories(slugDir))
                {
                    string file = Path.Combine(sessDir, "session.v4.jsonl.zstd");
                    if (!File.Exists(file)) continue;
                    string dirName = Path.GetFileName(sessDir);
                    string sid = MatchSessionId(dirName, sessionIds);
                    if (sid == null) continue;

                    FileInfo fi;
                    try { fi = new FileInfo(file); } catch { continue; }
                    string stamp = fi.Length + ":" + fi.LastWriteTimeUtc.Ticks;
                    string old;
                    if (stamps.TryGetValue(file, out old) && old == stamp) continue;

                    string text = Decode(zstdExe, file);
                    if (text == null) continue;    // transient (file being appended) - retry later
                    var data = Parse(text, sid);
                    stamps[file] = stamp;
                    if (data != null) results.Add(data);
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[WeChatMirror] scan error: " + e.Message);
        }
        return results;
    }

    /// <summary>Reads every dsh-weixin account state.json and collects its mapped session ids.</summary>
    private static HashSet<string> CollectWeChatSessionIds(string home)
    {
        var ids = new HashSet<string>();
        string integ = Path.Combine(home, "integrations");
        if (!Directory.Exists(integ)) return ids;
        try
        {
            foreach (var stateFile in Directory.GetFiles(integ, "state.json", SearchOption.AllDirectories))
            {
                // Only the dsh-weixin accounts; other channels keep their own state files too.
                if (stateFile.IndexOf("weixin", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    var o = JObject.Parse(File.ReadAllText(stateFile));
                    var sessions = o["sessions"] as JObject;
                    if (sessions == null) continue;
                    foreach (var prop in sessions.Properties())
                    {
                        string sid = prop.Value != null ? prop.Value.ToString() : null;
                        if (!string.IsNullOrEmpty(sid)) ids.Add(sid);
                    }
                }
                catch { }
            }
        }
        catch { }
        return ids;
    }

    private static string MatchSessionId(string dirName, HashSet<string> ids)
    {
        if (ids.Contains(dirName)) return dirName;
        if (dirName.StartsWith("session-", StringComparison.OrdinalIgnoreCase))
        {
            string bare = dirName.Substring("session-".Length);
            if (ids.Contains(bare)) return bare;
        }
        foreach (var id in ids)
        {
            if (dirName.EndsWith(id, StringComparison.OrdinalIgnoreCase)) return id;
        }
        return null;
    }

    private static string Decode(string zstdExe, string file)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = zstdExe,
                Arguments = "-d -c -q \"" + file + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return null;
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                    return null;
                }
                if (p.ExitCode != 0) return null;
                return outTask.GetAwaiter().GetResult();
            }
        }
        catch { return null; }
    }

    private static SessionData Parse(string text, string sid)
    {
        var st = new ParseState { data = new SessionData { sessionId = sid } };
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            JObject o;
            try { o = JObject.Parse(line); } catch { continue; }
            string type = PetJson.StrOrNull(o["type"]) ?? "";
            var d = o["data"] as JObject;
            long eventTime = 0;
            try { if (o["time"] != null) eventTime = o["time"].Value<long>(); } catch { }
            if (eventTime > st.data.lastTimeMs) st.data.lastTimeMs = eventTime;

            if (type == "user/message" && d != null)
            {
                var source = d["source"] as JObject;
                if (!IsHumanUser(source)) continue;
                string content = ExtractText(d["content"]);
                if (string.IsNullOrWhiteSpace(content)) continue;
                if (content.TrimStart().StartsWith("<system-reminder>", StringComparison.Ordinal)) continue;
                string id = PetJson.StrOrNull(d["id"]);
                if (!string.IsNullOrEmpty(id) && !st.seenUserIds.Add(id)) continue;
                FinalizeAssistant(st);
                st.data.messages.Add(new ChatMessage("user", content.Trim()) { ts = eventTime });
            }
            else if (type == "assistant/message" && d != null)
            {
                var msg = d["message"] as JObject;
                if (msg == null) continue;
                var blocks = msg["content"] as JArray;
                if (blocks == null)
                {
                    string flat = ExtractText(msg["content"]);
                    if (!string.IsNullOrWhiteSpace(flat))
                    {
                        EnsureAssistant(st, eventTime);
                        st.texts.Add(flat);
                    }
                    continue;
                }
                foreach (var tok in blocks)
                {
                    var b = tok as JObject;
                    if (b == null) continue;
                    string bt = PetJson.StrOrNull(b["type"]) ?? "";
                    if (bt == "reasoning")
                    {
                        string rt = PetJson.StrOrNull(b["text"]);
                        if (string.IsNullOrEmpty(rt)) continue;
                        EnsureAssistant(st, eventTime);
                        AddTrace(st, "Reasoning", "深度思考", Compact(rt, 2000));
                    }
                    else if (bt == "tool-call")
                    {
                        string name = PetJson.StrOrNull(b["name"]);
                        string args = PetJson.StrOrNull(b["arguments"]);
                        EnsureAssistant(st, eventTime);
                        RecordToolCall(st, name, args);
                    }
                    else if (bt == "text")
                    {
                        string tx = PetJson.StrOrNull(b["text"]);
                        if (string.IsNullOrWhiteSpace(tx)) continue;
                        EnsureAssistant(st, eventTime);
                        st.texts.Add(tx);
                    }
                }
            }
            else if (type == "tool/call" && d != null)
            {
                EnsureAssistant(st, eventTime);
                RecordToolCall(st, PetJson.StrOrNull(d["name"]), PetJson.StrOrNull(d["arguments"]));
            }
            else if (type == "tool/result" && d != null)
            {
                EnsureAssistant(st, eventTime);
                RecordToolResult(st, d);
            }
            else if (type == "turn/end")
            {
                FinalizeAssistant(st);
            }
            else if (type == "session/title" && d != null)
            {
                string t = PetJson.StrOrNull(d["title"]);
                if (!string.IsNullOrWhiteSpace(t)) st.data.title = t.Trim();
            }
        }
        FinalizeAssistant(st);

        if (st.data.messages.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(st.data.title))
        {
            var first = st.data.messages.FirstOrDefault(m => m.role == "user") ?? st.data.messages[0];
            string t = (first.content ?? "").Replace("\n", " ").Trim();
            st.data.title = t.Length > 20 ? t.Substring(0, 20) + "…" : (t.Length == 0 ? "微信对话" : t);
        }
        if (st.data.lastTimeMs <= 0) st.data.lastTimeMs = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        return st.data;
    }

    // ---- trace / image extraction -------------------------------------------

    /// <summary>
    /// Lazily adds the single assistant bubble of the current turn. One WeChat turn can span
    /// many DSH steps (reasoning + tool calls, then a final answer): all text blocks land in
    /// this one bubble and every process event becomes a collapsible trace entry, matching
    /// what the pet's own DSH chat stores in ChatMessage.trace.
    /// </summary>
    private static void EnsureAssistant(ParseState st, long ts)
    {
        if (st.assistant != null) return;
        st.assistant = new ChatMessage("assistant", "") { ts = ts };
        st.data.messages.Add(st.assistant);
    }

    private static void AddTrace(ParseState st, string kind, string title, string detail)
    {
        if (st.assistant == null) return;
        if (st.assistant.trace == null) st.assistant.trace = new List<ChatTraceEntry>();
        st.assistant.trace.Add(new ChatTraceEntry { kind = kind, title = title, detail = detail ?? "" });
    }

    private static void RecordToolCall(ParseState st, string name, string arguments)
    {
        if (string.IsNullOrEmpty(name)) return;
        string key = string.IsNullOrEmpty(arguments) ? name : name + "\u0001" + System.Text.RegularExpressions.Regex.Replace(arguments, @"\s+", "");
        if (!st.seenCalls.Add(key)) return;
        AddTrace(st, "ToolCall", "调用工具 · " + name, Compact(arguments ?? "", 600));

        if (string.Equals(name, "dsh_im_return_file", StringComparison.OrdinalIgnoreCase))
        {
            string path = null;
            try
            {
                var args = string.IsNullOrEmpty(arguments) ? null : JObject.Parse(arguments);
                if (args != null) path = PetJson.StrOrNull(args["path"]);
            }
            catch { }
            if (!string.IsNullOrEmpty(path) && st.seenFileCalls.Add(path)) AddReplyFile(st, path);
        }
    }

    /// <summary>
    /// dsh_im_return_file queues a file for the WeChat reply after the turn. Raster images are
    /// embedded as markdown image blocks so the pet's history shows the same picture that was
    /// sent to WeChat; other attachments (svg/pdf/...) get a compact paperclip line.
    /// </summary>
    private static void AddReplyFile(ParseState st, string path)
    {
        string name = "";
        try { name = Path.GetFileName(path) ?? ""; } catch { }
        if (string.IsNullOrEmpty(name)) name = "附件";
        string ext = "";
        try { ext = Path.GetExtension(path) ?? ""; } catch { }
        ext = ext.ToLowerInvariant();
        bool raster = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".gif" || ext == ".webp" || ext == ".bmp";
        bool exists = false;
        try { exists = File.Exists(path); } catch { }
        if (raster && exists) st.imageBlocks.Add("![" + name + "](<" + path + ">)");
        else st.imageBlocks.Add("📎 " + name);
    }

    private static void RecordToolResult(ParseState st, JObject data)
    {
        var msg = data["message"] as JObject;
        var blocks = msg?["content"] as JArray;
        var texts = new List<string>();
        if (blocks != null)
        {
            foreach (var tok in blocks)
            {
                var b = tok as JObject;
                string t = PetJson.StrOrNull(b?["text"]);
                if (!string.IsNullOrEmpty(t)) texts.Add(t);
            }
        }
        else
        {
            string flat = ExtractText(msg?["content"]);
            if (!string.IsNullOrEmpty(flat)) texts.Add(flat);
        }
        var err = data["error"] as JObject;
        bool failed = err != null || (msg?["isError"] != null && msg["isError"].Type == JTokenType.Boolean && (bool)msg["isError"]);
        string reason = PetJson.StrOrNull(err?["reason"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["code"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["name"]);
        if (string.IsNullOrEmpty(reason)) reason = PetJson.StrOrNull(err?["message"]);
        string detail = string.Join("\n", texts);
        if (!string.IsNullOrEmpty(reason)) detail = reason + (detail.Length > 0 ? " · " + detail : "");
        AddTrace(st, failed ? "Error" : "ToolResult",
            failed ? "工具执行失败" : "工具返回结果", Compact(detail, 800));
    }

    private static void FinalizeAssistant(ParseState st)
    {
        var a = st.assistant;
        st.assistant = null;
        if (a == null) return;
        var sb = new StringBuilder();
        for (int i = 0; i < st.texts.Count; i++)
        {
            if (st.texts[i] == null) continue;
            string part = st.texts[i].Trim();
            if (part.Length == 0) continue;
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(part);
        }
        foreach (var img in st.imageBlocks)
        {
            if (string.IsNullOrEmpty(img)) continue;
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(img);
        }
        a.content = sb.ToString().Trim();
        st.texts.Clear();
        st.imageBlocks.Clear();

        bool hasTrace = a.trace != null && a.trace.Count > 0;
        if (a.content.Length == 0 && !hasTrace) { st.data.messages.Remove(a); return; }
        // A turn that only ran tools and produced no final text still keeps its process card;
        // without this the bubble would render the live "◌ 正在思考…" placeholder forever.
        if (a.content.Length == 0) a.content = "（本轮没有文字回复）";
    }

    /// <summary>Safe JToken -> string: explicit (string) casts throw on objects/arrays.</summary>
    private static string Compact(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", "").Trim();
        return s.Length > max ? s.Substring(0, max) + "…" : s;
    }

    private static bool IsHumanUser(JObject source)
    {
        if (source == null) return true;
        // Runtime snapshots look like user messages but carry form=snapshot/catalog or a
        // context kind; only genuine typed turns should appear in the chat bubble list.
        if (source["form"] != null) return false;
        string kind = ((string)source["kind"] ?? "").ToLowerInvariant();
        if (kind.Length == 0 || kind == "user" || kind == "im" || kind == "channel" ||
            kind == "weixin" || kind == "wechat")
            return true;
        if (kind.Contains("context") || kind.Contains("catalog") || kind.Contains("skill") ||
            kind.Contains("snapshot") || kind.Contains("reminder") || kind.Contains("system"))
            return false;
        // Unknown external IM source: keep the message rather than silently dropping a turn.
        return true;
    }

    private static string ExtractText(JToken token)
    {
        if (token == null) return null;
        if (token.Type == JTokenType.String) return (string)token;
        var arr = token as JArray;
        if (arr == null) return null;
        var sb = new StringBuilder();
        foreach (var item in arr)
        {
            var jo = item as JObject;
            if (jo == null) continue;
            if ((string)jo["type"] == "text")
            {
                string t = (string)jo["text"];
                if (string.IsNullOrEmpty(t)) continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(t);
            }
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    // ---- main thread: persist + notify -------------------------------------

    private void ApplyResults(List<SessionData> list)
    {
        foreach (var data in list)
        {
            string cid = "wechat-" + data.sessionId;
            var existing = ChatStore.Find(cid);
            var conv = new Conversation
            {
                id = cid,
                title = data.title,
                source = "wechat",
                updatedAt = data.lastTimeMs,
                messages = data.messages
            };
            if (existing == null)
            {
                // First time this session is seen: backfill silently instead of spamming
                // notifications for old history.
                ChatStore.SaveMirror(conv);
                continue;
            }

            // 主动搭话消息推送到微信时只落在桌宠本地（微信 DSH 会话日志里没有它），
            // 重扫会话时按时间戳并回镜像结果，否则会被覆盖掉。
            var merged = MergeProactive(conv.messages, existing);
            long newestProactive = 0;
            for (int i = 0; i < merged.Count; i++)
            {
                var pm = merged[i];
                if (pm != null && pm.proactive && pm.ts > newestProactive) newestProactive = pm.ts;
            }
            conv.messages = merged;
            if (newestProactive > conv.updatedAt) conv.updatedAt = newestProactive;

            var oldMsgs = existing.messages ?? new List<ChatMessage>();
            bool same = existing.title == conv.title && SameTranscript(oldMsgs, conv.messages);
            if (same) continue;

            // Only ping for an actually new trailing message. Re-parsing old logs with a richer
            // schema (added traces / tool steps) inserts entries earlier in the list while the
            // final user/assistant bubble stays the same - that must not look like a new message.
            bool hadRealMessages = oldMsgs.Exists(m => m != null && !m.proactive);
            ChatMessage newLast = null;
            if (conv.messages.Count > 0 && hadRealMessages)
            {
                var b = conv.messages[conv.messages.Count - 1];
                if (oldMsgs.Count == 0)
                    newLast = null;                       // initial backfill stays silent
                else
                {
                    var a = oldMsgs[oldMsgs.Count - 1];
                    if (a == null || b == null || a.role != b.role || a.content != b.content)
                        newLast = b;
                }
            }

            ChatStore.SaveMirror(conv);
            if (chat != null) chat.RefreshMirrorConversation(conv);
            // A new inbound user message means the proactive question (if any) has been
            // answered; let the sidecar finish this turn, then drop the temporary guidance.
            if (newLast != null && newLast.role == "user")
            {
                var host = PetWeChatHost.Instance;
                if (host != null) host.ConsiderClearProactiveContext(newLast.ts);
            }
            if (newLast != null && OnIncoming != null)
                OnIncoming(conv, newLast);
        }
    }

    /// <summary>
    /// Merge the locally injected 主动搭话 messages kept on the existing conversation into a
    /// freshly parsed transcript, ordered by event time. Parsed messages are authoritative for
    /// everything that comes from the WeChat session log.
    /// </summary>
    private static List<ChatMessage> MergeProactive(List<ChatMessage> parsed, Conversation existing)
    {
        var result = parsed ?? new List<ChatMessage>();
        if (existing == null || existing.messages == null) return result;
        for (int e = 0; e < existing.messages.Count; e++)
        {
            var extra = existing.messages[e];
            if (extra == null || !extra.proactive) continue;
            int idx = result.Count;
            if (extra.ts > 0)
            {
                for (int i = 0; i < result.Count; i++)
                {
                    var m = result[i];
                    if (m != null && m.ts > 0 && m.ts > extra.ts) { idx = i; break; }
                }
            }
            result.Insert(idx, extra);
        }
        return result;
    }

    // ---- active WeChat conversation lookup (shared with 主动搭话) ----------------

    /// <summary>
    /// Session id of the currently bound owner p2p chat (state.json: sessions["p2p:..."]),
    /// read from dsh-im-home. Null when WeChat has never been bound.
    /// </summary>
    public static string ResolveOwnerSessionId()
    {
        try
        {
            string integ = Path.Combine(PetWeChatHost.DshImHome, "integrations", "dsh-weixin");
            if (!Directory.Exists(integ)) return null;
            string any = null;
            foreach (var stateFile in Directory.GetFiles(integ, "state.json", SearchOption.AllDirectories))
            {
                try
                {
                    var o = JObject.Parse(File.ReadAllText(stateFile));
                    var sessions = o["sessions"] as JObject;
                    if (sessions == null) continue;
                    foreach (var prop in sessions.Properties())
                    {
                        string sid = prop.Value != null ? prop.Value.ToString() : null;
                        if (string.IsNullOrEmpty(sid)) continue;
                        if (prop.Name.StartsWith("p2p:", StringComparison.OrdinalIgnoreCase)) return sid;
                        if (any == null) any = sid;
                    }
                }
                catch { }
            }
            return any;
        }
        catch { return null; }
    }

    /// <summary>
    /// The pet-side conversation that mirrors the user's current WeChat chat: the p2p session
    /// mapped in dsh-weixin's state.json when present, otherwise the most recently updated
    /// WeChat mirror conversation. When <paramref name="createIfMissing"/> is true and a session
    /// mapping exists, an empty placeholder is created so messages (主动搭话) have somewhere to
    /// land before the mirror's first scan - the next scan merges into it.
    /// </summary>
    public static Conversation ResolveActiveConversation(bool createIfMissing = false)
    {
        string sid = ResolveOwnerSessionId();
        if (!string.IsNullOrEmpty(sid))
        {
            string id = "wechat-" + sid;
            var conv = ChatStore.Find(id);
            if (conv == null && createIfMissing)
            {
                conv = new Conversation
                {
                    id = id,
                    title = "微信对话",
                    source = "wechat",
                    updatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                    messages = new List<ChatMessage>()
                };
                ChatStore.SaveMirror(conv);
            }
            if (conv != null) return conv;
        }
        var all = ChatStore.List();   // updatedAt 倒序
        for (int i = 0; i < all.Count; i++)
            if (all[i] != null && all[i].source == "wechat") return all[i];
        return null;
    }

    /// <summary>Structural equality of two mirrored transcripts, including trace cards.</summary>
    private static bool SameTranscript(List<ChatMessage> a, List<ChatMessage> b)
    {
        if (a == null || b == null) return a == b;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x == null || y == null) { if (x != y) return false; continue; }
            if (x.role != y.role || x.content != y.content) return false;
            int tx = x.trace != null ? x.trace.Count : 0;
            int ty = y.trace != null ? y.trace.Count : 0;
            if (tx != ty) return false;
            for (int j = 0; j < tx; j++)
            {
                var e1 = x.trace[j];
                var e2 = y.trace[j];
                if (e1 == null || e2 == null) { if (e1 != e2) return false; continue; }
                if (e1.kind != e2.kind || e1.title != e2.title || e1.detail != e2.detail) return false;
            }
        }
        return true;
    }
}
