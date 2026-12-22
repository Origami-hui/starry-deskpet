using System;
using System.IO;
using UnityEngine;

/// <summary>
/// Shared helper for turning a local image file into the two wire formats used in this project:
///  - DSH content block: {"type":"image","data":base64,"mimeType":"image/png"}  (verified against
///    the bundled runtime 0.2.3a3 — it stores the bytes as an attachment and deepseek-flash reads it)
///  - DeepSeek chat completions: {"type":"image_url","image_url":{"url":"data:image/png;base64,..."}}
///
/// The runtime/API detect the real format from file content, but P/Invokers still need a mime
/// string, so a sniff of the magic bytes is more reliable than trusting the extension.
/// </summary>
public static class ImageAttachment
{
    /// <summary>Max raw file size. DSH caps cumulative base64 at 20 MiB; leave headroom for JSON.</summary>
    public const long MaxBytes = 16L * 1024L * 1024L;

    /// <summary>Returns a canonical mime type from the file's magic bytes, or null if unsupported.</summary>
    public static string DetectMime(string path)
    {
        try
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var head = new byte[12];
                int n = fs.Read(head, 0, head.Length);
                if (n >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
                    return "image/png";
                if (n >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
                    return "image/jpeg";
                if (n >= 6 && head[0] == (byte)'G' && head[1] == (byte)'I' && head[2] == (byte)'F')
                    return "image/gif";
                if (n >= 12 && head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' &&
                    head[8] == (byte)'W' && head[9] == (byte)'E' && head[10] == (byte)'B' && head[11] == (byte)'P')
                    return "image/webp";
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ImageAttachment] read " + path + ": " + e.Message);
            return null;
        }
        return null;
    }

    /// <summary>True when the path looks like an image the model can read.</summary>
    public static bool IsSupportedImage(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        return DetectMime(path) != null;
    }

    /// <summary>Load + base64 encode. Returns null and logs on failure (too big / unreadable / bad mime).</summary>
    public static string ToBase64(string path, out string mime)
    {
        mime = null;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Debug.LogWarning("[ImageAttachment] file not found: " + path);
            return null;
        }
        var info = new FileInfo(path);
        if (info.Length > MaxBytes)
        {
            Debug.LogWarning("[ImageAttachment] image too large: " + info.Length + " bytes");
            return null;
        }
        mime = DetectMime(path);
        if (mime == null)
        {
            Debug.LogWarning("[ImageAttachment] unsupported image format: " + path);
            return null;
        }
        try
        {
            return Convert.ToBase64String(File.ReadAllBytes(path));
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ImageAttachment] encode failed: " + e.Message);
            return null;
        }
    }

    /// <summary>Short display name for the chat bubble / status line.</summary>
    public static string DisplayName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try { return Path.GetFileName(path); } catch { return path; }
    }
}
