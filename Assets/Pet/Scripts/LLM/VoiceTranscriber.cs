using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>One recognition attempt, reported to the UI and written to voice-logs/.</summary>
public struct AsrTrace
{
    /// <summary>"cloud" | "local" | "" (nothing recognised).</summary>
    public string Source;
    public int Ms;
    public string Text;
    public string Error;
    /// <summary>Cloud-side reason when the cloud was tried but produced nothing.</summary>
    public string CloudError;
    public float AudioSeconds;
    public float Peak;
    public string Cluster;
    /// <summary>Path of the saved clip (empty when saving failed).</summary>
    public string Clip;

    public bool Cloud { get { return Source == "cloud"; } }
    public bool Local { get { return Source == "local"; } }
    public bool Failed { get { return string.IsNullOrEmpty(Source); } }
}

/// <summary>
/// Microphone capture + transcription.
///
/// The clip is sent to 火山 流式语音识别 2.0 when an API Key is configured (far more accurate on
/// Chinese than the bundled whisper-base), and falls back to the local whisper CLI whenever the
/// cloud call fails, so push-to-talk keeps working offline / without a subscription.
///
/// Every attempt reports an <see cref="AsrTrace"/> so the HUD / settings panel can say which
/// engine actually produced the text — a silent fallback used to leave the user thinking the
/// cloud recogniser was active while whisper quietly did the work.
/// </summary>
public class VoiceTranscriber : MonoBehaviour
{
    public LLMConfig config;
    public event Action<string> OnTranscript;
    public event Action<string> OnError;
    public event Action OnRecordingStarted;
    public event Action OnRecordingStopped;
    /// <summary>Fires after every attempt (cloud, local, or nothing) — the debugging hook.</summary>
    public event Action<AsrTrace> OnTrace;

    public AsrTrace LastTrace { get; private set; }
    public bool HasTrace { get; private set; }

    private AudioClip recording;
    private string lastDevice;
    private bool isRecording;
    public int maxSeconds = 60;

    public bool IsRecording => isRecording;

    public void SetConfig(LLMConfig cfg)
    {
        config = cfg;
    }

    /// <summary>Device actually opened last time (falls back to the system default).</summary>
    public string ActiveDevice { get { return lastDevice; } }

    private static string PickDevice(string wanted)
    {
        var devices = Microphone.devices;
        if (devices == null || devices.Length == 0) return null;
        if (!string.IsNullOrEmpty(wanted))
        {
            foreach (var d in devices)
                if (string.Equals(d, wanted, StringComparison.OrdinalIgnoreCase)) return d;
        }
        return devices[0];
    }

    public void StartRecording()
    {
        if (isRecording) return;
        string device = PickDevice(config != null ? config.micDevice : null);
        if (string.IsNullOrEmpty(device))
        {
            OnError?.Invoke("no_microphone");
            return;
        }
        lastDevice = device;
        recording = Microphone.Start(device, false, maxSeconds, config != null ? config.sampleRate : 16000);
        isRecording = true;
        OnRecordingStarted?.Invoke();
    }

    /// <summary>
    /// Drops the clip without transcribing. Used when the hotkey turns out to have been part
    /// of a key combination (Shift+letter is a capital, not "start talking"): the microphone
    /// is released immediately and nothing is sent to the recogniser, so a stray hotkey press
    /// never produces a bubble.
    /// </summary>
    public void CancelRecording()
    {
        if (!isRecording) return;
        isRecording = false;
        try
        {
            if (!string.IsNullOrEmpty(lastDevice)) Microphone.End(lastDevice);
        }
        catch (System.Exception e)
        {
            UnityEngine.Debug.LogWarning("[VoiceTranscriber] cancel: " + e.Message);
        }
        recording = null;
        OnRecordingStopped?.Invoke();
    }

    public async void StopRecordingAndTranscribe()
    {
        if (!isRecording) return;
        isRecording = false;
        int pos = Microphone.GetPosition(lastDevice);
        Microphone.End(lastDevice);
        OnRecordingStopped?.Invoke();

        if (recording == null || pos <= 0)
        {
            OnError?.Invoke("empty_recording");
            return;
        }

        float[] samples = new float[pos * recording.channels];
        recording.GetData(samples, 0);

        int targetRate = config != null ? config.sampleRate : 16000;
        short[] pcm = Resample(samples, recording.frequency, recording.channels, targetRate);

        // Trim leading/trailing silence: the recogniser spends its acoustic model on the
        // room tone otherwise, and stray noise before the first word pulls the hypothesis
        // towards unrelated characters.
        int start, end;
        float peak;
        TrimSilence(pcm, targetRate, out start, out end, out peak);
        if (start > 0 || end < pcm.Length)
        {
            var trimmed = new short[end - start];
            Array.Copy(pcm, start, trimmed, 0, trimmed.Length);
            pcm = trimmed;
        }

        float seconds = pcm.Length / (float)targetRate;
        var trace = new AsrTrace
        {
            AudioSeconds = seconds,
            Peak = peak,
            Cluster = VolcengineAsr.RealtimeModel
        };

        string text = null;
        string cloudError = null;
        bool silent = false;

        var cfg = config;
        // 流式语音识别 2.0 is the only cloud path: it authenticates with an API Key and reads
        // the clip we already recorded. No key (or provider=whisper) means offline-only.
        bool cloudWanted = cfg != null && cfg.asrProvider != "whisper" && !string.IsNullOrEmpty(cfg.asrApiKey);

        var sw = Stopwatch.StartNew();
        if (cloudWanted)
        {
            var res = await Task.Run(() => VolcengineAsr.RecognizeRealtime(pcm, targetRate,
                cfg.asrApiKey, 20));
            sw.Stop();
            trace.Ms = (int)sw.ElapsedMilliseconds;

            if (res.HasText)
            {
                text = res.Text;
                trace.Source = "cloud";
                UnityEngine.Debug.Log("[ASR] src=cloud path=realtime-2.0" +
                    " audio=" + seconds.ToString("0.00") + "s peak=" + peak.ToString("0.00") +
                    " ms=" + trace.Ms + " chars=" + text.Length + " text=" + text);
            }
            else
            {
                cloudError = res.Error;
                silent = res.Silent;
                UnityEngine.Debug.LogWarning("[ASR] src=cloud-failed path=realtime-2.0" +
                    " audio=" + seconds.ToString("0.00") + "s peak=" + peak.ToString("0.00") +
                    " ms=" + trace.Ms + " error=" + (res.Error ?? ""));
            }
        }
        else
        {
            UnityEngine.Debug.Log("[ASR] cloud skipped (provider=" +
                (cfg != null ? cfg.asrProvider : "<null>") + " apiKey=" +
                ((cfg != null && !string.IsNullOrEmpty(cfg.asrApiKey)) ? "set" : "empty") + ")");
        }

        // Cloud said "silence" — running whisper on the same clip would just guess.
        if (string.IsNullOrEmpty(text) && !silent)
        {
            sw.Restart();
            string local = await Task.Run(() => Transcribe(pcm, targetRate));
            sw.Stop();
            if (!string.IsNullOrEmpty(local))
            {
                text = local;
                trace.Source = "local";
                trace.Ms = (int)sw.ElapsedMilliseconds;
                UnityEngine.Debug.Log("[ASR] src=local audio=" + seconds.ToString("0.00") + "s peak=" +
                    peak.ToString("0.00") + " ms=" + trace.Ms + " chars=" + text.Length + " text=" + text);
            }
            else
            {
                UnityEngine.Debug.LogWarning("[ASR] src=local-failed audio=" + seconds.ToString("0.00") + "s");
            }
        }

        trace.Text = text ?? "";
        trace.CloudError = cloudError ?? "";
        trace.Error = text == null ? (string.IsNullOrEmpty(cloudError) ? "没听清，再说一遍？" : cloudError) : "";
        if (silent && text == null) trace.Error = string.IsNullOrEmpty(cloudError) ? "没听到声音" : cloudError;
        trace.Clip = SaveClip(pcm, targetRate, trace);
        LastTrace = trace;
        HasTrace = true;

        // Report after the transcript so the toast order stays: bubble first, engine badge on top.
        if (string.IsNullOrEmpty(text)) OnError?.Invoke(trace.Error);
        else OnTranscript?.Invoke(text);
        OnTrace?.Invoke(trace);
    }

    // ---------------------------------------------------------------- audio

    /// <summary>
    /// Nearest-neighbour resampling (the old code) aliased 48 kHz mic input down to 16 kHz —
    /// it literally dropped two of every three samples, which loses consonants and made even
    /// the cloud recogniser guess. Averaging over the source window is a cheap box filter and
    /// keeps the speech band intact.
    /// </summary>
    private static short[] Resample(float[] samples, int srcRate, int channels, int targetRate)
    {
        if (srcRate <= 0) srcRate = targetRate;
        if (channels <= 0) channels = 1;
        int srcFrames = samples.Length / channels;
        if (srcFrames <= 0) return new short[0];

        int outLen = (int)Math.Round(srcFrames * (double)targetRate / srcRate);
        if (outLen < 1) outLen = 1;
        var pcm = new short[outLen];
        double ratio = srcRate / (double)targetRate;

        for (int i = 0; i < outLen; i++)
        {
            int s0 = (int)(i * ratio);
            int s1 = (int)((i + 1) * ratio);
            if (s1 <= s0) s1 = s0 + 1;
            if (s0 >= srcFrames) s0 = srcFrames - 1;
            if (s1 > srcFrames) s1 = srcFrames;

            float acc = 0f;
            int n = 0;
            for (int s = s0; s < s1; s++)
            {
                // Average the channels: a stereo headset can have speech only on one side,
                // and picking a fixed channel made the clip silent for those users.
                float mix = 0f;
                for (int c = 0; c < channels; c++) mix += samples[s * channels + c];
                acc += mix / channels;
                n++;
            }
            float v = n > 0 ? acc / n : 0f;
            pcm[i] = (short)(Mathf.Clamp(v, -1f, 1f) * short.MaxValue);
        }
        return pcm;
    }

    /// <summary>Finds the speech window (20 ms RMS windows) and the clip's peak level.</summary>
    private static void TrimSilence(short[] pcm, int rate, out int start, out int end, out float peak)
    {
        start = 0;
        end = pcm.Length;
        peak = 0f;
        if (pcm == null || pcm.Length == 0 || rate <= 0) return;

        for (int i = 0; i < pcm.Length; i++)
        {
            float a = Mathf.Abs(pcm[i]) / 32768f;
            if (a > peak) peak = a;
        }

        int win = Mathf.Max(1, rate / 50);          // 20 ms
        if (pcm.Length < win * 4) return;
        float threshold = Mathf.Max(0.004f, peak * 0.06f);

        for (int i = 0; i + win <= pcm.Length; i += win)
        {
            if (WindowRms(pcm, i, win) >= threshold)
            {
                start = Mathf.Max(0, i - win);       // keep 20 ms of lead-in
                break;
            }
        }
        for (int i = pcm.Length - win; i >= 0; i -= win)
        {
            if (WindowRms(pcm, i, win) >= threshold)
            {
                end = Mathf.Min(pcm.Length, i + win * 3); // keep 60 ms of tail
                break;
            }
        }
        // Never trim below a quarter second: a short syllable surrounded by silence would
        // otherwise be cut to nothing and reported as "no speech".
        if (end - start < rate / 4 || end <= start) { start = 0; end = pcm.Length; }
    }

    private static float WindowRms(short[] pcm, int offset, int count)
    {
        double sum = 0;
        int n = Mathf.Min(count, pcm.Length - offset);
        for (int i = 0; i < n; i++)
        {
            double v = pcm[offset + i] / 32768.0;
            sum += v * v;
        }
        return n > 0 ? (float)Math.Sqrt(sum / n) : 0f;
    }

    // ---------------------------------------------------------------- diagnostics

    /// <summary>Persists the exact clip that was sent plus a JSON meta line, for comparison.</summary>
    private static string SaveClip(short[] pcm, int rate, AsrTrace trace)
    {
        try
        {
            string dir = LogDir;
            Directory.CreateDirectory(dir);
            string wav = Path.Combine(dir, "last_asr.wav");
            WriteWav(wav, pcm, rate);

            var row = new JObject
            {
                ["at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["source"] = trace.Source,
                ["cluster"] = trace.Cluster,
                ["audioSeconds"] = Math.Round(trace.AudioSeconds, 2),
                ["peak"] = Math.Round(trace.Peak, 3),
                ["ms"] = trace.Ms,
                ["text"] = trace.Text,
                ["error"] = trace.Error,
                ["cloudError"] = trace.CloudError
            };
            string meta = Path.Combine(dir, "last_asr.json");
            File.WriteAllText(meta, row.ToString(Formatting.Indented));

            // Append-only history so a run of bad transcripts can be reviewed after the fact.
            // Cap the file: this is a debugging aid, not a log server.
            string history = Path.Combine(dir, "asr-history.jsonl");
            try
            {
                var info = new FileInfo(history);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    string[] lines = File.ReadAllLines(history);
                    int keep = Mathf.Max(1, lines.Length / 2);
                    var tail = new string[keep];
                    Array.Copy(lines, lines.Length - keep, tail, 0, keep);
                    File.WriteAllLines(history, tail, Encoding.UTF8);
                }
            }
            catch { }
            File.AppendAllText(history, row.ToString(Formatting.None) + Environment.NewLine, Encoding.UTF8);
            return wav;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[ASR] cannot save clip: " + e.Message);
            return "";
        }
    }

    /// <summary>Debug output folder shown in the settings panel ("打开日志").</summary>
    public static string LogDir
    {
        get { return Path.Combine(Application.persistentDataPath, "voice-logs"); }
    }

    /// <summary>Bundled offline fallback: whisper.cpp over a temp 16k WAV.</summary>
    private string Transcribe(short[] pcm, int sampleRate)
    {
        try
        {
            string root = Application.streamingAssetsPath;
            string cli = Path.Combine(root, config != null ? config.whisperCliFile : "voice/whisper/Release/whisper-cli.exe");
            string model = Path.Combine(root, config != null ? config.whisperModelFile : "voice/models/ggml-base-q5_1.bin");
            if (!File.Exists(cli)) return null;
            if (!File.Exists(model)) return null;

            string lang = config != null ? config.whisperLanguage : "zh";
            string promptArg = (!string.IsNullOrEmpty(lang) && lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                ? " --prompt \"以下是普通话的句子，请用简体中文输出。\""
                : "";

            string tmp = Path.Combine(root, "voice", "tmp");
            Directory.CreateDirectory(tmp);
            string wav = Path.Combine(tmp, "voice-" + DateTime.Now.Ticks + ".wav");
            WriteWav(wav, pcm, sampleRate);

            var psi = new ProcessStartInfo
            {
                FileName = cli,
                WorkingDirectory = Path.GetDirectoryName(cli),
                // whisper writes Traditional Chinese by default even with -l zh, which reads as
                // "wrong" in a Simplified UI. A Simplified-sample prompt pins the output script.
                // Beam search (-bs/-bo) costs ~15% speed and measurably reduces character errors.
                Arguments = string.Format("-m \"{0}\" -f \"{1}\" -l {2} -nt -np -ng -t {3} -bs 5 -bo 5{4}",
                    model, wav, lang, Threads(), promptArg),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            string output;
            using (var proc = Process.Start(psi))
            {
                if (proc == null) return null;
                output = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(120000))
                {
                    try { proc.Kill(); } catch { }
                    return null;
                }
            }

            try { File.Delete(wav); } catch { }

            // Strip whisper's timestamp prefixes, keep the text.
            var lines = output.Split('\n');
            var sb = new System.Text.StringBuilder();
            foreach (var line in lines)
            {
                string t = line.Trim();
                int bracket = t.IndexOf(']');
                if (t.StartsWith("[") && bracket > 0) t = t.Substring(bracket + 1).Trim();
                if (!string.IsNullOrEmpty(t)) sb.Append(t);
            }
            return Normalize(sb.ToString());
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[VoiceTranscriber] " + ex.Message);
            return null;
        }
    }

    private static int Threads()
    {
        int n = SystemInfo.processorCount / 2;
        // whisper.cpp already defaults to 4; going past 6 on a desktop just fights the pet's
        // own render thread, and the clip is short enough that extra threads barely help.
        return Mathf.Clamp(n, 2, 6);
    }

    /// <summary>
    /// whisper emits ASCII punctuation and stray spaces between Chinese characters ("今天天气
    /// 怎么样?"). Both read as sloppy next to Simplified UI text, so normalise them when the
    /// transcript is actually Chinese — leaving pure-English transcripts untouched.
    /// </summary>
    private static string Normalize(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        bool cjk = false;
        foreach (char c in s)
        {
            if (c >= 0x4E00 && c <= 0x9FFF) { cjk = true; break; }
        }
        if (!cjk) return s;

        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == ' ')
            {
                // Drop spaces that only serve to separate two Chinese characters.
                bool leftCjk = sb.Length > 0 && sb[sb.Length - 1] >= 0x4E00 && sb[sb.Length - 1] <= 0x9FFF;
                bool rightCjk = i + 1 < s.Length && s[i + 1] >= 0x4E00 && s[i + 1] <= 0x9FFF;
                if (leftCjk || rightCjk) continue;
                sb.Append(c);
                continue;
            }
            bool digitNear = (i > 0 && char.IsDigit(s[i - 1])) || (i + 1 < s.Length && char.IsDigit(s[i + 1]));
            switch (c)
            {
                case '?': sb.Append('？'); break;
                case '!': sb.Append('！'); break;
                case ';': sb.Append('；'); break;
                case ':': sb.Append('：'); break;
                case ',': sb.Append(digitNear ? ',' : '，'); break;
                case '.': sb.Append(digitNear ? '.' : '。'); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString().Trim();
    }

    private static void WriteWav(string path, short[] pcm, int sampleRate)
    {
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            int dataLen = pcm.Length * 2;
            bw.Write(EncodingASCII("RIFF")); bw.Write(36 + dataLen);
            bw.Write(EncodingASCII("WAVE"));
            bw.Write(EncodingASCII("fmt ")); bw.Write(16);
            bw.Write((short)1);            // PCM
            bw.Write((short)1);            // mono
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);            // block align
            bw.Write((short)16);           // bits per sample
            bw.Write(EncodingASCII("data")); bw.Write(dataLen);
            for (int i = 0; i < pcm.Length; i++) bw.Write(pcm[i]);
        }
    }

    private static byte[] EncodingASCII(string s)
    {
        var b = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
        return b;
    }
}
