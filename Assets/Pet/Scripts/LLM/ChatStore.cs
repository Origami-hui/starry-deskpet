using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

[Serializable]
public class ChatTraceEntry
{
    /// <summary>HarnessTraceKind name: "Reasoning" | "ToolCall" | "ToolResult" | "Status" | "Error".</summary>
    public string kind;
    public string title;
    public string detail;
}

[Serializable]
public class ChatMessage
{
    public string role;     // "user" | "assistant" | "system"
    public string content;

    /// <summary>
    /// Event time (unix ms) of this message. Filled by the WeChat mirror (from the DSH session
    /// log) and by locally injected proactive messages, so transcripts that combine both can be
    /// merged in chronological order. 0 on legacy records.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long ts;

    /// <summary>
    /// True for a 「主动搭话」 message that was pushed into the current WeChat conversation (the
    /// WeChat session log has no record of it, so the mirror preserves these across rescans).
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool proactive;

    /// <summary>
    /// Process card entries (deep reasoning / MCP tool calls / tool results / errors) that
    /// happened while producing this assistant message. Persisted with the conversation so
    /// reopening a history conversation still shows its collapsible process block; null for
    /// messages without any trace so chats.json stays compact.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public List<ChatTraceEntry> trace;

    /// <summary>
    /// Local image attached to this user turn — display-only marker for the bubble. Never sent
    /// to the model inside message history (the image bytes go through options.ImagePath on the
    /// sending turn), and never persisted, so old chats and multi-turn history stay text-only.
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public string imagePath;

    public ChatMessage() { }

    public ChatMessage(string role, string content)
    {
        this.role = role;
        this.content = content;
    }
}

[Serializable]
public class Conversation
{
    public string id = "";
    public string title = "新对话";
    public List<ChatMessage> messages = new List<ChatMessage>();
    public long updatedAt = 0;
    /// <summary>
    /// "": local pet chat. "wechat": read-only mirror of a WeChat (dsh-im) session; 主动搭话
    /// 也并入当前微信会话，不再有独立的只读镜像会话。
    /// </summary>
    public string source = "";
    /// <summary>
    /// Context-compression bookkeeping. contextBaseMessageCount marks the first message that is
    /// still present in the agent's live session after the last compression, so compression does
    /// not run again on every turn. Visible messages are never removed.
    /// </summary>
    public long contextCompactedAt = 0;
    public int contextBaseMessageCount = 0;
    [JsonIgnore] public bool IsMirror { get { return source == "wechat"; } }
}

[Serializable]
public class ChatFile
{
    public List<Conversation> conversations = new List<Conversation>();
}

/// <summary>
/// Conversation persistence, ported from the Electron demo's chats.json
/// (list / load / save / delete with a monotonically growing file).
/// </summary>
public static class ChatStore
{
    /// <summary>
    /// Guards every load/save and the folder migration cutover. A folder change runs on a
    /// worker thread, so the lock is the only thing keeping saves and the move consistent.
    /// </summary>
    public static readonly object SyncRoot = new object();

    public static string FilePath
    {
        get { return PetChatArchive.FilePath; }
    }

    private static ChatFile LoadFile()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonConvert.DeserializeObject<ChatFile>(File.ReadAllText(FilePath));
                if (data != null)
                {
                    if (data.conversations == null) data.conversations = new List<Conversation>();
                    return data;
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ChatStore] load failed: " + e.Message);
        }
        return new ChatFile();
    }

    private static void SaveFile(ChatFile data)
    {
        // chats.json carries every turn's process card and can be >100KB; atomic replace keeps
        // a crash / force-kill mid-write from truncating the whole history.
        PetFileUtil.WriteAllTextAtomic(FilePath, JsonConvert.SerializeObject(data, Formatting.Indented), "ChatStore");
    }

    /// <summary>Conversations ordered by recency (newest first).</summary>
    public static List<Conversation> List()
    {
        lock (SyncRoot)
        {
            var data = LoadFile();
            return data.conversations.OrderByDescending(c => c.updatedAt).ToList();
        }
    }

    public static Conversation Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (SyncRoot)
        {
            return LoadFile().conversations.FirstOrDefault(c => c.id == id);
        }
    }

    public static void Save(Conversation conv)
    {
        if (conv == null) return;
        lock (SyncRoot)
        {
            if (string.IsNullOrEmpty(conv.id)) conv.id = NewId();
            conv.updatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();

            var data = LoadFile();
            int idx = data.conversations.FindIndex(c => c.id == conv.id);
            if (idx >= 0) data.conversations[idx] = conv;
            else data.conversations.Add(conv);
            SaveFile(data);
        }
    }

    /// <summary>
    /// Writes a mirrored remote conversation (e.g. WeChat) keeping the session's own
    /// <c>updatedAt</c> so it sorts by when the remote message actually happened instead of
    /// jumping to "now" on every refresh.
    /// </summary>
    public static void SaveMirror(Conversation conv)
    {
        if (conv == null || string.IsNullOrEmpty(conv.id)) return;
        lock (SyncRoot)
        {
            var data = LoadFile();
            int idx = data.conversations.FindIndex(c => c.id == conv.id);
            if (idx >= 0) data.conversations[idx] = conv;
            else data.conversations.Add(conv);
            SaveFile(data);
        }
    }

    public static void Delete(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        lock (SyncRoot)
        {
            var data = LoadFile();
            data.conversations.RemoveAll(c => c.id == id);
            SaveFile(data);
        }
    }

    /// <summary>
    /// Sets a conversation's title without touching <c>updatedAt</c>: the list is ordered by
    /// recency, and renaming an old chat should not teleport it to the top.
    /// </summary>
    public static void Rename(string id, string title)
    {
        if (string.IsNullOrEmpty(id)) return;
        lock (SyncRoot)
        {
            var data = LoadFile();
            var conv = data.conversations.Find(c => c.id == id);
            if (conv == null) return;
            conv.title = title;
            SaveFile(data);
        }
    }

    public static Conversation Create()
    {
        return new Conversation { id = NewId(), title = "新对话", updatedAt = 0 };
    }

    private static string NewId()
    {
        return DateTime.Now.ToString("yyyyMMddHHmmssfff");
    }

    /// <summary>Derive a short conversation title from the first user message.</summary>
    public static string DeriveTitle(Conversation conv)
    {
        var first = conv?.messages?.FirstOrDefault(m => m.role == "user");
        if (first == null || string.IsNullOrEmpty(first.content)) return "新对话";
        string t = first.content.Trim().Replace("\n", " ");
        return t.Length > 14 ? t.Substring(0, 14) + "…" : t;
    }
}
