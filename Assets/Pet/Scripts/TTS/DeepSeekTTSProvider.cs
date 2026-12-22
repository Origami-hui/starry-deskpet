using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// C# direct client for DeepSeek speech synthesis: POST {baseUrl}/v1/tools/tts with the pet's
/// existing API key. Request body verified from text-to-speech-deepseek/src/request.ts:
///   { text, voice_id, format:"pcm", filter_markdown:false }
/// Response is raw 24 kHz 16-bit mono PCM (pcm-s16le), not WAV. No retry (每字符计费).
/// </summary>
public class DeepSeekTTSProvider : ITTSProvider
{
    private readonly string apiKey;
    private readonly string baseUrl;
    private readonly string voice;

    private string lastError = "";
    public string Id { get { return "deepseek"; } }
    public bool IsConfigured { get { return !string.IsNullOrEmpty(apiKey); } }
    public bool AppliesStyle { get { return false; } }   // PetVoicePlayer adds a small pitch shift
    public string LastError { get { return lastError; } }

    public DeepSeekTTSProvider(string apiKey, string baseUrl, string voice = "stella")
    {
        this.apiKey = apiKey;
        this.baseUrl = string.IsNullOrEmpty(baseUrl) ? "https://api.deepseek.com" : baseUrl;
        this.voice = string.IsNullOrEmpty(voice) ? "stella" : voice;
    }

    // DeepSeek TTS only exposes voice_id + text (no speed/emotion controls), so mood is ignored.
    public async Task<AudioClip> Synthesize(string text, CancellationToken ct, string mood = null, float intensity = 0f)
    {
        lastError = "";
        if (!IsConfigured) { lastError = "未填 API Key（设置 → 语音输出）"; return null; }
        if (string.IsNullOrEmpty(text)) return null;

        string url = baseUrl.TrimEnd('/') + "/v1/tools/tts";
        var body = new JObject
        {
            ["text"] = text,
            ["voice_id"] = voice,
            ["format"] = "pcm",
            ["filter_markdown"] = false
        };
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(body.ToString(Formatting.None));

        using (var req = new UnityWebRequest(url, "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(payload);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.SetRequestHeader("Authorization", "Bearer " + apiKey);
            req.timeout = 30;

            var op = req.SendWebRequest();
            while (!op.isDone)
            {
                if (ct.IsCancellationRequested) { req.Abort(); return null; }
                // UnityWebRequest must be pumped on the main thread; async await resumes there.
                await Task.Yield();
            }

#if UNITY_2020_1_OR_NEWER
            if (req.result != UnityWebRequest.Result.Success)
#else
            if (req.isNetworkError || req.isHttpError)
#endif
            {
                string errBody = req.downloadHandler != null ? req.downloadHandler.text : "";
                if (errBody != null && errBody.Length > 200) errBody = errBody.Substring(0, 200);
                lastError = "HTTP " + req.responseCode + " " + req.error +
                            (string.IsNullOrEmpty(errBody) ? "" : " · " + errBody);
                Debug.LogWarning("[DeepSeekTTS] failed: " + lastError);
                return null;
            }

            byte[] pcm = req.downloadHandler.data;
            return TTSAudioUtil.PcmToClip("tts_deepseek", pcm, 24000);
        }
    }
}
