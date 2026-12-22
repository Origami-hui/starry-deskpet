using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Exports one conversation as a Markdown file.
///
/// Deliberately a plain file in a plain folder (persistentDataPath/exports) instead of a save
/// dialog: the pet is a borderless overlay window, and a modal file picker on top of a layered
/// colour-key window is exactly the kind of thing that leaves an invisible dialog behind.
/// The Explorer window that opens with the file selected doubles as the confirmation.
/// </summary>
public static class ChatExport
{
    public static string Dir
    {
        get { return Path.Combine(Application.persistentDataPath, "exports"); }
    }

    /// <summary>Writes the conversation; returns the absolute path, or null on failure.</summary>
    public static string Export(Conversation conv)
    {
        if (conv == null) return null;
        try
        {
            Directory.CreateDirectory(Dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string path = Path.Combine(Dir, SafeName(conv.title) + "_" + stamp + ".md");
            File.WriteAllText(path, Build(conv), new UTF8Encoding(false));
            UnityEngine.Debug.Log("[ChatExport] wrote " + path);
            return path;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[ChatExport] export failed: " + e.Message);
            return null;
        }
    }

    /// <summary>Opens Explorer with the file selected. No-op outside Windows.</summary>
    public static void Reveal(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path.Replace('/', '\\') + "\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[ChatExport] reveal failed: " + e.Message);
        }
#endif
    }

    private static string Build(Conversation conv)
    {
        var sb = new StringBuilder();
        string title = string.IsNullOrEmpty(conv.title) ? "新对话" : conv.title;
        sb.Append("# ").Append(title).Append('\n').Append('\n');
        sb.Append("- 导出时间：").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n');
        sb.Append("- 消息数：").Append(conv.messages != null ? conv.messages.Count : 0).Append('\n');
        sb.Append("- 会话 ID：").Append(conv.id).Append('\n');
        if (conv.updatedAt > 0)
        {
            try
            {
                var when = DateTimeOffset.FromUnixTimeMilliseconds(conv.updatedAt).LocalDateTime;
                sb.Append("- 最后更新：").Append(when.ToString("yyyy-MM-dd HH:mm")).Append('\n');
            }
            catch (Exception) { /* out-of-range timestamp in a hand-edited file */ }
        }
        sb.Append('\n').Append("---").Append('\n').Append('\n');

        if (conv.messages == null || conv.messages.Count == 0)
        {
            sb.Append("_（这条对话还没有消息）_").Append('\n');
            return sb.ToString();
        }

        foreach (var m in conv.messages)
        {
            if (m == null) continue;
            string who = m.role == "user" ? "我" : (m.role == "assistant" ? "Starry" : "系统");
            sb.Append("**").Append(who).Append("**").Append('\n').Append('\n');
            sb.Append(m.content ?? "").Append('\n').Append('\n');
        }
        return sb.ToString();
    }

    private static string SafeName(string title)
    {
        if (string.IsNullOrEmpty(title)) return "对话";
        var sb = new StringBuilder();
        foreach (char c in title)
        {
            if (char.IsControl(c)) continue;
            // Anything Windows rejects in a file name becomes an underscore.
            sb.Append("\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
        }
        string s = sb.ToString().Trim().Trim('.');
        if (s.Length == 0) s = "对话";
        if (s.Length > 40) s = s.Substring(0, 40);
        return s;
    }
}
