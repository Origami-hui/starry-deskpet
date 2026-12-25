using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

/// <summary>
/// Owns the folder that stores the conversation archive (<c>chats.json</c>).
/// Empty <see cref="PetConfig.chatDir"/> = persistentDataPath/chats; a legacy chats.json
/// in the persistentDataPath root is moved into the resolved folder once on startup.
/// Changing the folder at runtime moves the archive in the background (see
/// <see cref="MoveArchive"/>, called from a worker task by the settings panel).
/// </summary>
public static class PetChatArchive
{
    public const string DefaultDirName = "chats";
    public const string FileName = "chats.json";

    private static string activeDir;

    public static string DefaultDir
    {
        get { return Path.Combine(Application.persistentDataPath, DefaultDirName); }
    }

    /// <summary>Configured folder; empty / relative values resolve under persistentDataPath.</summary>
    public static string ResolveDir(PetConfig cfg)
    {
        string custom = cfg != null ? cfg.chatDir : "";
        if (string.IsNullOrWhiteSpace(custom)) return DefaultDir;
        custom = custom.Trim();
        if (!Path.IsPathRooted(custom))
            custom = Path.Combine(Application.persistentDataPath, custom);
        try { return Path.GetFullPath(custom); }
        catch { return DefaultDir; }
    }

    /// <summary>
    /// Folder the store currently reads/writes. Set on startup by <see cref="Prepare"/> and
    /// switched atomically at the end of a directory change; the lazy fallback keeps early
    /// callers working even if no controller ran Prepare yet.
    /// </summary>
    public static string ActiveDir
    {
        get
        {
            string dir = activeDir;
            if (!string.IsNullOrEmpty(dir)) return dir;
            Prepare(PetConfig.Load());
            return activeDir;
        }
    }

    public static string FilePath
    {
        get { return Path.Combine(ActiveDir, FileName); }
    }

    /// <summary>
    /// Startup setup on the main thread: resolve the configured folder, move a legacy
    /// persistentDataPath/chats.json into it once, and make it the active store folder.
    /// Idempotent and safe to call on every launch.
    /// </summary>
    public static void Prepare(PetConfig cfg)
    {
        string dir = ResolveDir(cfg);
        try { Directory.CreateDirectory(dir); }
        catch (Exception e) { Debug.LogWarning("[ChatArchive] cannot create " + dir + ": " + e.Message); }

        string legacy = Path.Combine(Application.persistentDataPath, FileName);
        string target = Path.Combine(dir, FileName);
        if (!string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase) &&
            File.Exists(legacy) && !File.Exists(target))
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.Move(legacy, target);
                Debug.Log("[ChatArchive] moved legacy chats.json to " + dir);
            }
            catch (Exception e) { Debug.LogWarning("[ChatArchive] move legacy chats.json: " + e.Message); }
        }
        activeDir = dir;
    }

    public struct MoveResult
    {
        public bool ok;
        public int conversations;
        public bool merged;
        public string error;
    }

    /// <summary>
    /// Moves (or merges, when the target already holds an archive) chats.json from
    /// <paramref name="fromDir"/> to <paramref name="toDir"/> and switches the active store
    /// folder to the destination. Runs on a worker thread, so it never touches Unity UI
    /// objects; the ChatStore lock makes the cutover atomic with respect to saves.
    /// </summary>
    public static MoveResult MoveArchive(string fromDir, string toDir)
    {
        var result = new MoveResult();
        try
        {
            if (string.IsNullOrEmpty(toDir)) { result.error = "目标目录为空"; return result; }
            Directory.CreateDirectory(toDir);
            string src = Path.Combine(fromDir ?? "", FileName);
            string dst = Path.Combine(toDir, FileName);

            lock (ChatStore.SyncRoot)
            {
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                {
                    bool srcExists = File.Exists(src);
                    bool dstExists = File.Exists(dst);
                    if (srcExists && dstExists)
                    {
                        ChatFile source = ReadFile(src);
                        ChatFile target = ReadFile(dst);
                        var byId = new Dictionary<string, Conversation>();
                        foreach (var c in target.conversations) if (c != null && !string.IsNullOrEmpty(c.id)) byId[c.id] = c;
                        foreach (var c in source.conversations)
                        {
                            if (c == null || string.IsNullOrEmpty(c.id)) continue;
                            Conversation old;
                            if (!byId.TryGetValue(c.id, out old) || c.updatedAt >= old.updatedAt)
                                byId[c.id] = c;
                        }
                        target.conversations = byId.Values.OrderByDescending(c => c.updatedAt).ToList();
                        result.conversations = target.conversations.Count;
                        result.merged = true;
                        if (!PetFileUtil.WriteAllTextAtomic(dst, JsonConvert.SerializeObject(target, Formatting.Indented), "ChatArchive"))
                        {
                            result.error = "写入新目录失败";
                            return result;
                        }
                        TryDelete(src);
                    }
                    else if (srcExists)
                    {
                        result.conversations = ReadFile(src).conversations.Count;
                        MoveFile(src, dst);
                    }
                    else if (dstExists)
                    {
                        result.conversations = ReadFile(dst).conversations.Count;
                    }
                }
                else if (File.Exists(dst))
                {
                    result.conversations = ReadFile(dst).conversations.Count;
                }
                activeDir = toDir;
                result.ok = true;
            }
        }
        catch (Exception e)
        {
            result.error = e.Message;
        }
        return result;
    }

    private static ChatFile ReadFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var data = JsonConvert.DeserializeObject<ChatFile>(File.ReadAllText(path));
                if (data != null)
                {
                    if (data.conversations == null) data.conversations = new List<Conversation>();
                    return data;
                }
            }
        }
        catch { }
        return new ChatFile();
    }

    private static void MoveFile(string src, string dst)
    {
        string dir = Path.GetDirectoryName(dst);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        try { File.Move(src, dst); }
        catch (IOException)
        {
            // Different volume: File.Move can fail across drives on some runtimes.
            File.Copy(src, dst, true);
            TryDelete(src);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
