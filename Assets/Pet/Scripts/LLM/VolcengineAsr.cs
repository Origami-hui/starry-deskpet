using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// 火山引擎「流式语音识别 2.0」(seed-asr-realtime-2.0) over WebSocket — the cloud replacement
/// for the bundled whisper-base CLI, which is noticeably wrong on Chinese push-to-talk clips.
///
/// One WebSocket carrying plain-JSON Realtime events, authenticated with an API Key:
///   session.create -> session.created -> N x input_audio_buffer.append (base64 PCM)
///   -> session.close -> final text in conversation.item.input_audio_transcription.completed
///
/// The legacy 一句话识别 path (v2/asr, binary framing, AppID + Access Token) was removed on
/// purpose: it is a different product with different credentials, and keeping both only made
/// the settings panel ask for keys the user did not have.
/// Blocking on purpose: the caller runs it inside Task.Run, so the UI thread never stalls on TLS.
/// </summary>
public static class VolcengineAsr
{
    /// <summary>流式语音识别 2.0 (豆包 realtime) — plain JSON frames, API-Key auth.</summary>
    public const string RealtimeUrl = "wss://openspeech.bytedance.com/api/v3/speech-to-text/realtime";
    public const string RealtimeModel = "seed-asr-realtime-2.0";

    public sealed class Result
    {
        public string Text = "";
        /// <summary>Human-readable reason when no text came back.</summary>
        public string Error = "";
        /// <summary>Server said "audio is silent / no speech" — retrying elsewhere is pointless.</summary>
        public bool Silent;
        public bool HasText { get { return !string.IsNullOrEmpty(Text); } }
    }

    /// <summary>
    /// Streams the clip we already recorded to 流式语音识别 2.0 and returns the final transcript.
    /// </summary>
    public static Result RecognizeRealtime(short[] pcm, int sampleRate, string apiKey, int timeoutSeconds)
    {
        var result = new Result();
        if (string.IsNullOrEmpty(apiKey))
        {
            result.Error = "缺少火山 API Key（控制台 → 语音技术 → API Key 管理）";
            return result;
        }
        if (pcm == null || pcm.Length < sampleRate / 10)
        {
            result.Error = "录到的声音太短";
            return result;
        }

        try
        {
            using (var ws = new ClientWebSocket())
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(12, timeoutSeconds))))
            {
                ws.Options.SetRequestHeader("X-Api-Key", apiKey);
                ws.ConnectAsync(new Uri(RealtimeUrl), cts.Token).GetAwaiter().GetResult();

                SendText(ws, SessionCreateJson(sampleRate), cts.Token);
                if (!WaitSessionCreated(ws, cts, result)) return result;

                // 100 ms per append, paced slightly: the server runs a live VAD over the stream.
                int chunk = Math.Max(1, sampleRate / 10);
                for (int off = 0; off < pcm.Length; off += chunk)
                {
                    int n = Math.Min(chunk, pcm.Length - off);
                    var bytes = new byte[n * 2];
                    Buffer.BlockCopy(pcm, off * 2, bytes, 0, n * 2);
                    SendText(ws, AppendJson(bytes), cts.Token);
                    Thread.Sleep(20);
                }
                SendText(ws, CloseJson(), cts.Token);
                DrainRealtime(ws, cts, result);
            }
        }
        catch (OperationCanceledException)
        {
            result.Error = "火山流式识别超时（网络不通或被限流）";
        }
        catch (WebSocketException e)
        {
            result.Error = Explain("连接火山流式识别失败", e.Message);
        }
        catch (Exception e)
        {
            result.Error = Explain("火山流式识别异常", e.Message);
        }

        if (!result.HasText && string.IsNullOrEmpty(result.Error))
            result.Error = "火山没有返回识别结果（超时或没检测到语音）";
        return result;
    }

    private static string SessionCreateJson(int rate)
    {
        var body = new JObject
        {
            ["type"] = "session.create",
            ["event_id"] = NewEventId(),
            ["session"] = new JObject
            {
                ["type"] = "transcription",
                ["audio"] = new JObject
                {
                    ["input"] = new JObject
                    {
                        ["format"] = new JObject { ["type"] = "pcm", ["rate"] = rate },
                        // delay=high is the most accurate of the three gears.
                        ["transcription"] = new JObject
                        {
                            ["model"] = RealtimeModel,
                            ["delay"] = "high"
                        },
                        ["turn_detection"] = new JObject
                        {
                            ["type"] = "server_vad",
                            ["silence_duration_ms"] = 800
                        }
                    }
                }
            }
        };
        return body.ToString(Formatting.None);
    }

    private static string AppendJson(byte[] pcm16)
    {
        var body = new JObject
        {
            ["type"] = "input_audio_buffer.append",
            ["event_id"] = NewEventId(),
            ["audio"] = Convert.ToBase64String(pcm16)
        };
        return body.ToString(Formatting.None);
    }

    private static string CloseJson()
    {
        var body = new JObject { ["type"] = "session.close", ["event_id"] = NewEventId() };
        return body.ToString(Formatting.None);
    }

    private static string NewEventId()
    {
        return "evt_" + Guid.NewGuid().ToString("N");
    }

    private static bool WaitSessionCreated(ClientWebSocket ws, CancellationTokenSource cts, Result result)
    {
        while (true)
        {
            string msg = ReceiveText(ws, cts);
            if (msg == null)
            {
                if (string.IsNullOrEmpty(result.Error)) result.Error = "火山关闭了连接";
                return false;
            }
            JObject o;
            try { o = JObject.Parse(msg); }
            catch { continue; }

            string type = Str(o["type"]);
            if (type == "session.created") return true;
            if (type == "error" || type == "session.failed")
            {
                result.Error = Explain("火山流式识别错误", Str((o["error"] as JObject)?["message"]));
                return false;
            }
        }
    }

    /// <summary>Collects the final transcripts; partials are kept as a fallback only.</summary>
    private static void DrainRealtime(ClientWebSocket ws, CancellationTokenSource cts, Result result)
    {
        var sb = new StringBuilder();
        string partial = "";
        while (true)
        {
            string msg = ReceiveText(ws, cts);
            if (msg == null) break;

            JObject o;
            try { o = JObject.Parse(msg); }
            catch { continue; }

            string type = Str(o["type"]);
            if (type == "conversation.item.input_audio_transcription.completed")
            {
                string t = Str(o["transcript"]);
                if (!string.IsNullOrEmpty(t)) sb.Append(t);
            }
            else if (type == "conversation.item.input_audio_transcription.partial")
            {
                partial = Str(o["partial_transcript"]);
            }
            else if (type == "session.closed")
            {
                break;
            }
            else if (type == "error" || type == "session.failed")
            {
                if (string.IsNullOrEmpty(result.Error))
                    result.Error = Explain("火山流式识别错误", Str((o["error"] as JObject)?["message"]));
                break;
            }
        }

        if (sb.Length > 0) result.Text = sb.ToString();
        else if (!string.IsNullOrEmpty(partial)) result.Text = partial;
    }

    private static void SendText(ClientWebSocket ws, string json, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct)
          .GetAwaiter().GetResult();
    }

    private static string ReceiveText(ClientWebSocket ws, CancellationTokenSource main)
    {
        var buffer = new byte[16 * 1024];
        using (var ms = new MemoryStream())
        {
            while (true)
            {
                if (main.IsCancellationRequested) return null;
                var seg = new ArraySegment<byte>(buffer, 0, buffer.Length);
                WebSocketReceiveResult r;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(main.Token))
                {
                    readCts.CancelAfter(TimeSpan.FromSeconds(15));
                    try { r = ws.ReceiveAsync(seg, readCts.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { return null; }
                    catch (WebSocketException) { return null; }
                }
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
                if (r.EndOfMessage) break;
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    // ---------------------------------------------------------------- helpers

    private static string Str(JToken token)
    {
        return token == null || token.Type == JTokenType.Null ? "" : token.ToString();
    }

    /// <summary>Turns Volcano's numeric codes into an actionable sentence for the chat panel.</summary>
    public static string Translate(int code, string message)
    {
        string why;
        switch (code)
        {
            case 1001: why = "请求参数不合法"; break;
            case 1002: why = "凭据无效或无权访问识别服务（API Key 是否属于已开通识别服务的应用？）"; break;
            case 1003: why = "访问超频（QPS 超限）"; break;
            case 1004: why = "访问量超额（试用额度用完？）"; break;
            case 1005: why = "服务繁忙，稍后再试"; break;
            case 1010: why = "音频过长"; break;
            case 1011: why = "音频过大"; break;
            case 1012: why = "音频格式无效"; break;
            case 1013: why = "没听到声音（麦克风静音或太小声）"; break;
            case 1020:
            case 1021: why = "识别超时"; break;
            case 1022: why = "识别过程出错"; break;
            case 45000010:
                why = "这份 API Key 没有流式语音识别 2.0 的授权（控制台 → 语音技术 → 开通管理）";
                break;
            case 45000000: why = "鉴权头不完整"; break;
            default: why = "识别失败"; break;
        }
        if (!string.IsNullOrEmpty(message)) why += "（" + message + "）";
        return why;
    }

    private static string Explain(string head, string detail)
    {
        if (!string.IsNullOrEmpty(detail))
        {
            // Mono's ClientWebSocket collapses a rejected handshake into "Unable to connect",
            // which reads like a network fault even when the cause is a stale API Key.
            if (detail.IndexOf("Unable to connect", StringComparison.OrdinalIgnoreCase) >= 0)
                return head + "：握手被拒（API Key 是否有效、流式语音识别 2.0 是否已开通）";
            if (detail.IndexOf("Invalid X-Api-Key", StringComparison.OrdinalIgnoreCase) >= 0)
                return head + "：API Key 无效（控制台 → API Key 管理 重新复制一个）";
            // Grant first: the gateway's 401 body also carries "401", and telling the user to
            // re-check their key would send them in circles when the service is just not open.
            if (detail.IndexOf("45000010", StringComparison.Ordinal) >= 0 ||
                detail.IndexOf("load grant", StringComparison.OrdinalIgnoreCase) >= 0)
                return head + "：这份 API Key 没有流式语音识别 2.0 的授权（控制台 → 开通管理）";
            if (detail.IndexOf("resourceId", StringComparison.OrdinalIgnoreCase) >= 0)
                return head + "：资源版本不匹配（" + detail.Trim('"', '{', '}') + "）";
            if (detail.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                detail.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
                return head + "：鉴权失败（检查 API Key）";
            if (detail.Length > 160) detail = detail.Substring(0, 160);
        }
        return string.IsNullOrEmpty(detail) ? head : head + "：" + detail;
    }
}
