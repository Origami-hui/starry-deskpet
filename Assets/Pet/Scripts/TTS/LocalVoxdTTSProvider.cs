using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Configurable local TTS provider (the "留口子支持本地 tts 配置" requirement, D6).
/// POST {baseUrl}/v1/speak/file -> wav bytes. Mirrors surfcore voice-tts.js patterns:
///  - content-addressed cache key sha1(baseUrl + cacheVersion + text + voice + style)
///  - duration read from wav header (logged)
///  - cache cap (400 files / 150 MB) with mtime eviction
///  - readable failures (no fake success)
/// </summary>
public class LocalVoxdTTSProvider : ITTSProvider
{
    private readonly string baseUrl;
    private readonly string voice;
    private readonly string style;
    private readonly string cacheDir;
    private const int CacheVersion = 1;
    private const int MaxFiles = 400;
    private const long MaxBytes = 150L * 1024 * 1024;

    private string lastError = "";
    public string Id { get { return "local-voxd"; } }
    public bool IsConfigured { get { return !string.IsNullOrEmpty(baseUrl); } }
    public bool AppliesStyle { get { return true; } }    // mood becomes the voxd style/instruction
    public string LastError { get { return lastError; } }

    public LocalVoxdTTSProvider(string baseUrl, string voice = "", string style = "")
    {
        this.baseUrl = string.IsNullOrEmpty(baseUrl) ? "http://127.0.0.1:8765" : baseUrl.TrimEnd('/');
        this.voice = voice ?? "";
        this.style = style ?? "";
        cacheDir = Path.Combine(Application.persistentDataPath, "tts-cache");
        try { if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir); } catch { }
    }

    private string CacheKey(string text, string effectiveStyle)
    {
        string raw = baseUrl + "|" + CacheVersion + "|" + text + "|" + voice + "|" + effectiveStyle;
        using (var sha = SHA1.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            var sb = new StringBuilder();
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    public async Task<AudioClip> Synthesize(string text, CancellationToken ct, string mood = null, float intensity = 0f)
    {
        lastError = "";
        if (string.IsNullOrEmpty(text)) return null;
        // Mood becomes a style hint for voxd when no explicit style was configured.
        string instruction = TTSStyle.NormalizeMood(mood) == "neutral"
            ? "" : TTSStyle.BuildInstruction(mood, intensity, 2);
        string effectiveStyle = string.IsNullOrEmpty(style)
            ? instruction
            : (string.IsNullOrEmpty(instruction) ? style : style + "；" + instruction);
        string key = CacheKey(text, effectiveStyle);
        string path = Path.Combine(cacheDir, key + ".wav");

        byte[] wav = null;
        bool fromCache = false;
        if (File.Exists(path))
        {
            try { wav = File.ReadAllBytes(path); fromCache = true; } catch { }
        }

        if (wav == null)
        {
            wav = await RequestWav(text, effectiveStyle, ct);
            if (wav == null) return null;
            try { File.WriteAllBytes(path, wav); EvictIfNeeded(); } catch { }
        }

        var clip = TTSAudioUtil.WavToClip("tts_local", wav);
        if (clip == null)
        {
            lastError = "本地服务返回的不是有效 PCM wav";
            Debug.LogWarning("[VoxdTTS] " + lastError + "; falling back to text.");
            return null;
        }
        int durationMs = Mathf.RoundToInt(clip.length / Mathf.Max(1f, clip.frequency) * 1000f);
        Debug.Log("[VoxdTTS] " + (fromCache ? "cache hit" : "synthesized") + " duration=" + durationMs + "ms");
        return clip;
    }

    private async Task<byte[]> RequestWav(string text, string effectiveStyle, CancellationToken ct)
    {
        string url = baseUrl + "/v1/speak/file";
        var body = new JObject
        {
            ["text"] = text,
            ["format"] = "wav",
            ["sr"] = 24000,
            ["cache"] = true
        };
        if (!string.IsNullOrEmpty(voice)) body["voice"] = voice;
        if (!string.IsNullOrEmpty(effectiveStyle)) body["style"] = effectiveStyle;
        byte[] payload = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));

        try
        {
            using (var req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(payload);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 30;
                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    if (ct.IsCancellationRequested) { req.Abort(); return null; }
                    await Task.Yield();
                }
#if UNITY_2020_1_OR_NEWER
                if (req.result != UnityWebRequest.Result.Success)
#else
                if (req.isNetworkError || req.isHttpError)
#endif
                {
                    lastError = "服务不可达 " + baseUrl + "：" + req.error +
                                "（本地 TTS 需要先启动 voxd 或 surfcore 语音包）";
                    Debug.LogWarning("[VoxdTTS] " + lastError + " (已改文字)");
                    return null;
                }
                return req.downloadHandler.data;
            }
        }
        catch (Exception e)
        {
            lastError = "请求异常：" + e.Message;
            Debug.LogWarning("[VoxdTTS] " + lastError + " (已改文字)");
            return null;
        }
    }

    private void EvictIfNeeded()
    {
        try
        {
            var files = new DirectoryInfo(cacheDir).GetFiles("*.wav");
            long total = files.Sum(f => f.Length);
            if (files.Length <= MaxFiles && total <= MaxBytes) return;
            int count = files.Length;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                try { f.Delete(); } catch { }
                total -= f.Length;
                count--;
                if (count <= MaxFiles && total <= MaxBytes) break;
            }
        }
        catch (Exception e) { Debug.LogWarning("[VoxdTTS] evict: " + e.Message); }
    }
}
