using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Volcano / 豆包声音复刻 — called directly from Unity so no voxd subprocess is needed.
///
/// There are TWO credential systems on the same host, and they are NOT interchangeable:
///
///   A) 语音技术控制台: numeric AppID + Access Token  -> classic HTTP API
///      POST https://openspeech.bytedance.com/api/v1/tts
///      Body: {"app":{"appid":app,"token":token,"cluster":"volcano_mega"},
///             "user":{"uid":...},
///             "audio":{"voice_type":"S_xxx","encoding":"pcm","rate":24000},
///             "request":{"reqid":...,"text":...,"operation":"query"}}
///      Reply: {"code":3000,"message":"Success","data":"<base64 pcm>"} (single JSON, not NDJSON)
///      cluster: volcano_mega = 声音复刻2.0, volcano_icl / volcano_icl_concurr = 复刻1.0.
///      Sending these on /api/v3 fails with 45000010 "requested grant not found in SaaS storage".
///
///   B) 新版 API Key (no AppID) -> streaming v3 endpoint
///      POST https://openspeech.bytedance.com/api/v3/tts/unidirectional
///      Headers: X-Api-Key, X-Api-Resource-Id: seed-icl-2.0
///      Reply:  NDJSON; each "data" is a base64 WAV chunk (streaming RIFF size 0xFFFFFFFF).
///
/// Route by shape: a numeric AppID means (A); otherwise the value in the Access Key box is
/// treated as a new-style API Key and (B) is used. Verified 2026-12-13 against the real
/// service: numeric AppID + Access Token on (A) returns code=3000 and playable audio.
/// </summary>
public class VolcengineTTSProvider : ITTSProvider
{
    private const string V1Url = "https://openspeech.bytedance.com/api/v1/tts";
    private const string V3Url = "https://openspeech.bytedance.com/api/v3/tts/unidirectional";
    private const string ResourceId = "seed-icl-2.0";
    private const int SampleRate = 24000;
    private const string Uid = "starry-desk-pet";

    // 复刻2.0 first (what the surfcore cloud pack uses), then 1.0 clusters.
    private static readonly string[] ClassicClusters = { "volcano_mega", "volcano_icl", "volcano_icl_concurr" };

    private readonly string appId;
    private readonly string accessKey;
    private readonly string voice;
    private readonly string overrideUrl;
    // P0 expressiveness knobs (from TTSConfig): emotion style on/off, strength 1..3, rate step -1..1.
    private readonly bool useEmotion;
    private readonly int emotionStrength;
    private readonly int speechRateStep;
    private string lastError = "";

    public string Id { get { return "volcengine"; } }
    public string LastError { get { return lastError; } }
    public bool AppliesStyle { get { return true; } }    // emotion/pitch/rate are sent to the engine
    public bool IsConfigured
    {
        get { return !string.IsNullOrEmpty(voice) && !string.IsNullOrEmpty(accessKey); }
    }

    public VolcengineTTSProvider(string appId, string accessKey, string voice, string baseUrl = "",
        bool useEmotion = true, int emotionStrength = 2, int speechRateStep = 0)
    {
        this.appId = (appId ?? "").Trim();
        this.accessKey = (accessKey ?? "").Trim();
        this.voice = (voice ?? "").Trim();
        this.overrideUrl = (baseUrl ?? "").Trim();
        this.useEmotion = useEmotion;
        this.emotionStrength = Mathf.Clamp(emotionStrength, 1, 3);
        this.speechRateStep = Mathf.Clamp(speechRateStep, -1, 1);
    }

    public async Task<AudioClip> Synthesize(string text, CancellationToken ct, string mood = null, float intensity = 0f)
    {
        lastError = "";
        if (!IsConfigured)
        {
            lastError = "云端凭据不全：需要 AppID / Access Key / 音色 ID（三项都要填）";
            return null;
        }
        if (string.IsNullOrEmpty(text)) return null;
        if (voice.IndexOf("S_", StringComparison.Ordinal) != 0)
        {
            lastError = "音色 ID 应以 S_ 开头（复刻音色），当前为「" + voice + "」";
            return null;
        }

        // P0: turn the turn's emotion into a natural-language acting note + a small rate shift.
        string m = TTSStyle.NormalizeMood(mood);
        string instruction = useEmotion ? TTSStyle.BuildInstruction(m, intensity, emotionStrength) : "";
        int rate = TTSStyle.SpeechRate(m, speechRateStep, useEmotion ? emotionStrength : 2);
        bool expressive = useEmotion && m != "neutral";

        if (IsNumeric(appId))
        {
            // (A) classic API: AppID + Access Token.
            byte[] pcm = await RequestClassic(text, m, intensity, rate, ct);
            if (pcm == null && !ct.IsCancellationRequested && LooksLikeGuid(accessKey) &&
                LooksLikeAuthFailure(lastError))
            {
                // The "Access Token" box actually holds a new-console API Key (uuid). Auth
                // failures are free, so retry once on (B) instead of dead-ending the user.
                Debug.Log("[VolcengineTTS] classic auth failed; retrying as API Key on v3.");
                byte[] alt = await RequestV3(accessKey, text, instruction, rate, m, intensity, expressive, ct);
                if (alt == null && expressive && !ct.IsCancellationRequested)
                    alt = await RequestV3(accessKey, text, instruction, rate, m, intensity, false, ct);
                if (alt != null)
                {
                    byte[] altPcm = ExtractPcm(alt, ref lastError);
                    if (altPcm != null) return TTSAudioUtil.PcmToClip("tts_volcengine", altPcm, SampleRate);
                }
                return null;
            }
            if (pcm == null) return null;
            return TTSAudioUtil.PcmToClip("tts_volcengine", pcm, SampleRate);
        }

        // (B) new-console API Key mode.
        byte[] raw = await RequestV3(accessKey, text, instruction, rate, m, intensity, expressive, ct);
        // A voice that rejects the emotion fields must still speak: retry plain once.
        if (raw == null && expressive && !ct.IsCancellationRequested)
        {
            Debug.Log("[VolcengineTTS] expressive request failed; retrying without emotion fields.");
            raw = await RequestV3(accessKey, text, instruction, rate, m, intensity, false, ct);
        }
        if (raw == null) return null;
        byte[] p = ExtractPcm(raw, ref lastError);
        if (p == null || p.Length < 2) return null;
        return TTSAudioUtil.PcmToClip("tts_volcengine", p, SampleRate);
    }

    // ---------------------------------------------------------------- A) classic

    /// <summary>Returns raw PCM (24k/mono/16bit) or null; walks the cluster list.</summary>
    private async Task<byte[]> RequestClassic(string text, string mood, float intensity, int rate, CancellationToken ct)
    {
        string url = string.IsNullOrEmpty(overrideUrl) || overrideUrl.IndexOf("http", StringComparison.OrdinalIgnoreCase) != 0
            ? V1Url
            : overrideUrl;
        if (url.IndexOf("/v3/", StringComparison.Ordinal) >= 0) url = V1Url; // stale config guard

        string firstError = "";
        foreach (string cluster in ClassicClusters)
        {
            if (ct.IsCancellationRequested) return null;
            string err = "";
            byte[] pcm = await ClassicOnce(url, cluster, text, mood, intensity, rate, true, ct, e => err = e);
            // Some voices/clusters reject the emotion fields; retry plain so speech never breaks.
            if (pcm == null && !ct.IsCancellationRequested && !LooksLikeAuthFailure(err) && !IsNumericNeed(err))
            {
                string err2 = "";
                pcm = await ClassicOnce(url, cluster, text, mood, intensity, rate, false, ct, e => err2 = e);
                if (pcm == null) err = err2;
            }
            if (pcm != null) return pcm;
            if (string.IsNullOrEmpty(firstError)) firstError = err;
            lastError = err;
            // Only a cluster/engine problem is worth trying the next cluster; auth and
            // parameter errors are identical for all of them.
            if (IsNumericNeed(err)) break;
        }
        if (!string.IsNullOrEmpty(firstError)) lastError = firstError;
        return null;
    }

    private static bool IsNumericNeed(string err)
    {
        // Codes that are not "this cluster does not host the voice".
        if (string.IsNullOrEmpty(err)) return false;
        return err.Contains("3001") || err.Contains("3003") || err.Contains("3050") ||
               err.Contains("鉴权") || err.Contains("凭据");
    }

    private async Task<byte[]> ClassicOnce(string url, string cluster, string text, string mood, float intensity,
        int rate, bool withEmotion, CancellationToken ct, Action<string> setError)
    {
        var audio = new JObject
        {
            ["voice_type"] = voice,
            ["encoding"] = "pcm",
            ["rate"] = SampleRate,
            ["speed_ratio"] = Math.Round(TTSStyle.ClassicSpeedRatio(rate), 3)
        };
        if (withEmotion && useEmotion)
        {
            string norm = TTSStyle.NormalizeMood(mood);
            if (norm != "neutral")
            {
                // Pitch/volume carry audible emotion even on cloned voices that ignore "emotion".
                audio["pitch_ratio"] = Math.Round(TTSStyle.ClassicPitchRatio(norm, emotionStrength), 3);
                audio["volume_ratio"] = Math.Round(TTSStyle.ClassicVolumeRatio(norm, emotionStrength), 3);
                string emo = TTSStyle.ClassicEmotion(norm);
                if (!string.IsNullOrEmpty(emo))
                {
                    audio["emotion"] = emo;
                    audio["emotion_scale"] = TTSStyle.ClassicEmotionScale(intensity, emotionStrength);
                }
                Debug.Log("[VolcengineTTS] style mood=" + norm + " pitch=" + audio["pitch_ratio"] +
                          " speed=" + audio["speed_ratio"] + " volume=" + audio["volume_ratio"] +
                          " emotion=" + (string)audio["emotion"] + " scale=" + audio["emotion_scale"]);
            }
        }
        else if (useEmotion && !withEmotion)
        {
            // Retry path: keep the pitch/volume prosody but drop the emotion code (some voices
            // reject the code while still supporting pitch_ratio).
            string norm = TTSStyle.NormalizeMood(mood);
            if (norm != "neutral")
            {
                audio["pitch_ratio"] = Math.Round(TTSStyle.ClassicPitchRatio(norm, emotionStrength), 3);
                audio["volume_ratio"] = Math.Round(TTSStyle.ClassicVolumeRatio(norm, emotionStrength), 3);
                Debug.Log("[VolcengineTTS] style retry without emotion code mood=" + norm);
            }
        }
        var body = new JObject
        {
            ["app"] = new JObject { ["appid"] = appId, ["token"] = accessKey, ["cluster"] = cluster },
            ["user"] = new JObject { ["uid"] = Uid },
            ["audio"] = audio,
            ["request"] = new JObject
            {
                ["reqid"] = Guid.NewGuid().ToString(),
                ["text"] = text,
                ["operation"] = "query"
            }
        };
        byte[] payload = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));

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
                string detail = req.downloadHandler != null ? req.downloadHandler.text : "";
                setError(Format("火山 HTTP " + req.responseCode + " " + req.error, detail));
                return null;
            }

            string raw = req.downloadHandler != null ? req.downloadHandler.text : "";
            if (string.IsNullOrEmpty(raw))
            {
                setError("火山返回空响应");
                return null;
            }
            JObject obj;
            try { obj = JObject.Parse(raw); }
            catch
            {
                setError(Format("火山返回非 JSON", raw));
                return null;
            }
            int code = (int?)obj["code"] ?? -1;
            if (code != 3000)
            {
                setError("火山 " + code + "：" + ((string)obj["message"] ?? "") + Explain(raw));
                return null;
            }
            string data = (string)obj["data"];
            if (string.IsNullOrEmpty(data))
            {
                setError("火山 3000 但没有音频数据（音色 ID 是否已在该 AppID 下训练完成？）");
                return null;
            }
            try { return Convert.FromBase64String(data); }
            catch { setError("火山音频 base64 解码失败"); return null; }
        }
    }

    // ---------------------------------------------------------------- B) v3 stream

    private async Task<byte[]> RequestV3(string key, string text, string instruction, int rate,
        string mood, float intensity, bool withEmotion, CancellationToken ct)
    {
        string url = string.IsNullOrEmpty(overrideUrl) || overrideUrl.IndexOf("http", StringComparison.OrdinalIgnoreCase) != 0
            ? V3Url
            : overrideUrl;
        if (url.IndexOf("/v1/", StringComparison.Ordinal) >= 0) url = V3Url;

        var audioParams = new JObject { ["format"] = "wav", ["sample_rate"] = SampleRate };
        if (rate != 0) audioParams["speech_rate"] = rate;
        if (withEmotion)
        {
            // Best-effort: some 2.0 timbres accept emotion codes and silently ignore them otherwise.
            string norm = TTSStyle.NormalizeMood(mood);
            string emo = TTSStyle.ClassicEmotion(norm);
            if (!string.IsNullOrEmpty(emo))
            {
                audioParams["emotion"] = emo;
                audioParams["emotion_scale"] = TTSStyle.ClassicEmotionScale(intensity, emotionStrength);
            }
        }
        var reqParams = new JObject
        {
            ["text"] = text,
            ["speaker"] = voice,
            ["audio_params"] = audioParams
        };
        // V3 puts voice instructions under req_params.additions, which must be a JSON STRING.
        // (Earlier code sent context_texts directly under req_params, so the server ignored it.)
        var additions = new JObject();
        if (!string.IsNullOrEmpty(instruction))
            additions["context_texts"] = new JArray(instruction);
        if (withEmotion)
        {
            int pitch = TTSStyle.PostProcessPitch(mood, emotionStrength);
            if (pitch != 0)
                additions["post_process"] = new JObject { ["pitch"] = pitch };
        }
        if (additions.HasValues)
            reqParams["additions"] = additions.ToString(Formatting.None);

        var body = new JObject
        {
            ["user"] = new JObject { ["uid"] = Uid },
            ["req_params"] = reqParams
        };
        byte[] payload = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));

        using (var req = new UnityWebRequest(url, "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(payload);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.SetRequestHeader("X-Api-Resource-Id", ResourceId);
            req.SetRequestHeader("X-Api-Request-Id", Guid.NewGuid().ToString());
            req.SetRequestHeader("X-Api-Key", key);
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
                string detail = req.downloadHandler != null ? req.downloadHandler.text : "";
                lastError = Format("火山 HTTP " + req.responseCode + " " + req.error, detail);
                return null;
            }
            byte[] data = req.downloadHandler.data;
            if (data == null || data.Length == 0)
            {
                lastError = "火山返回空响应";
                return null;
            }
            lastError = "";
            return data;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static string Format(string head, string detail)
    {
        if (!string.IsNullOrEmpty(detail) && detail.Length > 300) detail = detail.Substring(0, 300);
        return head + (string.IsNullOrEmpty(detail) ? "" : " · " + detail) + Explain(detail);
    }

    private static bool IsNumeric(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s) if (!char.IsDigit(c)) return false;
        return true;
    }

    private static bool LooksLikeGuid(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length != 36) return false;
        foreach (char c in s)
        {
            if (c == '-') continue;
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    /// <summary>Turn Volcano's numeric codes into an actionable sentence for the chat panel.</summary>
    private static string Explain(string detail)
    {
        if (string.IsNullOrEmpty(detail)) return "";
        if (detail.IndexOf("Invalid X-Api-Key", StringComparison.OrdinalIgnoreCase) >= 0)
            return "（这串值是新版 API Key，请把它填在 Access Key 栏、AppID 栏留空）";
        if (detail.Contains("not granted"))
            return "（该 Key 没有开通/绑定对应语音资源：控制台开通「声音复刻 2.0」，并确认 Key 已绑定应用）";
        if (detail.Contains("3001"))
            return "（AppID 与 Access Token 不匹配，或这对凭据未在任何控制台开通语音合成）";
        if (detail.Contains("3031"))
            return "（该音色不在这个集群：复刻 2.0 用 volcano_mega，复刻 1.0 用 volcano_icl）";
        if (detail.Contains("3050") || detail.Contains("45000010") || detail.Contains("load grant"))
            return "（鉴权不匹配：数字 AppID 配 Access Token；新版 API Key 则 AppID 留空）";
        if (detail.Contains("45000001"))
            return "（请求参数不合法：音色 ID 必须是 S_ 开头的复刻音色）";
        return "";
    }

    private static bool LooksLikeAuthFailure(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return false;
        string r = reason.ToLowerInvariant();
        return r.Contains("401") || r.Contains("403") || r.Contains("3001") ||
               r.Contains("unauthorized") || r.Contains("鉴权") || r.Contains("grant");
    }

    /// <summary>Concatenate base64 WAV chunks and strip the streaming RIFF header (v3 mode).</summary>
    private static byte[] ExtractPcm(byte[] raw, ref string error)
    {
        var chunks = new List<byte[]>();
        foreach (string line in Encoding.UTF8.GetString(raw).Split('\n'))
        {
            string s = line.Trim();
            if (s.Length == 0) continue;
            JObject obj;
            try { obj = JObject.Parse(s); }
            catch { continue; }
            int? code = (int?)obj["code"];
            if (code.HasValue && code.Value != 0 && code.Value != 20000000)
            {
                error = "火山返回 " + code.Value + "：" + (string)obj["message"] + Explain(s);
                return null;
            }
            string data = (string)obj["data"];
            if (string.IsNullOrEmpty(data)) continue;
            try { chunks.Add(Convert.FromBase64String(data)); }
            catch { /* partial/invalid chunk: ignore, same as voxd */ }
        }

        using (var ms = new System.IO.MemoryStream())
        {
            foreach (var c in chunks) ms.Write(c, 0, c.Length);
            byte[] blob = ms.ToArray();
            if (blob.Length == 0)
            {
                error = "云端返回里没有音频数据（检查音色 ID 是否为 S_ 开头的复刻音色）";
                return null;
            }
            int idx = -1;
            for (int i = 0; i + 4 <= blob.Length; i++)
            {
                if (blob[i] == 'd' && blob[i + 1] == 'a' && blob[i + 2] == 't' && blob[i + 3] == 'a')
                { idx = i; break; }
            }
            int start = idx >= 0 ? idx + 8 : 44;  // skip "data" + 4-byte size
            if (start >= blob.Length)
            {
                error = "云端音频数据过短";
                return null;
            }
            int len = (blob.Length - start) / 2 * 2;
            var pcm = new byte[len];
            Array.Copy(blob, start, pcm, 0, len);
            return pcm;
        }
    }
}
