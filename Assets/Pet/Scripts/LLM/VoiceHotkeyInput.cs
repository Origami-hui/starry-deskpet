using System;
using UnityEngine;

/// <summary>
/// Hold-to-talk voice input. The hotkey is rebindable from the settings panel; transcripts are
/// pushed to the chat controller.
///
/// Two rules make an always-on global hotkey safe to live next to real typing:
///
/// 1. The hotkey only counts when it is pressed *alone* and stays alone. Shift+A is a capital
///    letter, Ctrl+C is a copy — those must never open the microphone. The key is therefore
///    armed into a short pending window first (see <see cref="ArmDelaySeconds"/>) and the
///    matching microphone only opens once that window passes with no other key involved.
///    A shift *tap* (the Chinese IME's 中英文 switch) is shorter than the window and is
///    dropped too.
/// 2. If another key shows up mid-utterance, the clip is thrown away instead of transcribed —
///    "hold to talk" plus typing is a shortcut, not speech.
///
/// Key state comes from <see cref="GlobalKeys"/> rather than UnityEngine.Input, because the
/// pet window is a click-through overlay that the user is nearly never focused on; Input only
/// sees keys while the window is active, which is why the hotkey used to need the pet clicked
/// first.
/// </summary>
public class VoiceHotkeyInput : MonoBehaviour
{
    public PetConfig config;
    public ChatController chat;

    /// <summary>(message, autoHideSeconds) — 0 means keep until cleared.</summary>
    public event Action<string, float> OnHudMessage;
    public event Action<string> OnTranscript;

    /// <summary>
    /// True when the chat panel is open and its input field currently has keyboard focus.
    /// Sampled at the moment the hotkey is pressed, so ASR latency or a focus flicker during
    /// recognition cannot change which routing the user asked for.
    /// </summary>
    public Func<bool> ShouldDraftIntoInput;

    /// <summary>
    /// One-shot consumer for a transcript captured while the chat input was focused.
    /// Returns true if the text was placed in the input (caller must NOT auto-send).
    /// </summary>
    public Func<string, bool> OnDraftTranscript;

    /// <summary>
    /// How long the hotkey has to stay alone before the microphone opens. Long enough to
    /// swallow a Shift tap (IME switch) and an ordinary Shift+key chord, short enough that
    /// "press and speak" still starts before the first syllable.
    /// </summary>
    private const float ArmDelaySeconds = 0.15f;

    private const int BusyTimeoutMs = 90000;

    private enum Phase { Idle, Arming, Recording }

    private VoiceTranscriber transcriber;
    private Phase phase;
    private int phaseSince;      // Environment.TickCount at the start of Arming / Recording
    private bool hotkeyWasDown;
    private bool busy;
    private int busySince;
    // Snapshot of ShouldDraftIntoInput at hotkey press; consumed once by HandleTranscript.
    private bool draftIntoInput;

    public bool IsRecording { get { return phase == Phase.Recording; } }

    /// <summary>One-line summary of the last attempt, shown in the settings panel.</summary>
    public string LastStatusText
    {
        get
        {
            if (transcriber == null || !transcriber.HasTrace) return "";
            var t = transcriber.LastTrace;
            string engine = t.Cloud ? "火山" : (t.Local ? "本地" : "失败");
            string s = engine + " " + (t.Ms / 1000f).ToString("0.00") + "s";
            if (!string.IsNullOrEmpty(t.Text)) s += " · " + t.Text.Length + " 字";
            if (t.Local && !string.IsNullOrEmpty(t.CloudError))
            {
                int cut = t.CloudError.IndexOf("（");
                string why = cut > 4 ? t.CloudError.Substring(0, cut) : t.CloudError;
                if (why.Length > 26) why = why.Substring(0, 26) + "…";
                s += " · 云端未用：" + why;
            }
            if (t.Failed && !string.IsNullOrEmpty(t.Error))
            {
                if (t.Error.Length > 30) s += " · " + t.Error.Substring(0, 30) + "…";
                else s += " · " + t.Error;
            }
            return s;
        }
    }

    /// <summary>Full transcript of the last attempt (for the panel's detail row).</summary>
    public string LastText
    {
        get { return transcriber != null && transcriber.HasTrace ? transcriber.LastTrace.Text : ""; }
    }

    public void Setup(PetConfig cfg, ChatController c)
    {
        config = cfg;
        chat = c;
    }

    void Awake()
    {
        transcriber = GetComponent<VoiceTranscriber>();
        if (transcriber == null) transcriber = gameObject.AddComponent<VoiceTranscriber>();
        transcriber.OnTranscript += HandleTranscript;
        transcriber.OnError += HandleError;
        transcriber.OnTrace += HandleTrace;
    }

    void OnDestroy()
    {
        if (transcriber == null) return;
        transcriber.OnTranscript -= HandleTranscript;
        transcriber.OnError -= HandleError;
        transcriber.OnTrace -= HandleTrace;
    }

    /// <summary>
    /// Show which engine actually answered. A cloud failure used to be announced at most once
    /// per session, so after the first clip the local whisper could be doing all the work with
    /// nothing on screen saying so — exactly the "is it even using the cloud?" doubt.
    /// </summary>
    private void HandleTrace(AsrTrace t)
    {
        if (t.Failed)
        {
            UnityEngine.Debug.LogWarning("[ASR] attempt failed: " + t.Error);
            return;
        }
        string engine = t.Cloud ? "火山" : "本地";
        string msg = engine + "识别 " + (t.Ms / 1000f).ToString("0.00") + "s";
        if (t.Local && !string.IsNullOrEmpty(t.CloudError))
            msg += "（云端未用，详见设置 → 上次识别）";
        OnHudMessage?.Invoke(msg, t.Local && !string.IsNullOrEmpty(t.CloudError) ? 4.5f : 1.8f);
    }

    void Start()
    {
        // Diagnostic switch: transcribe a WAV file once and quit, so the cloud path can be
        // verified inside the player (Mono's TLS stack differs from the editor/batch build).
        string wav = PetLaunchArgs.Value("-selftest-asr");
        if (!string.IsNullOrEmpty(wav)) StartCoroutine(SelfTestAsr(wav));
    }

    private System.Collections.IEnumerator SelfTestAsr(string path)
    {
        yield return new WaitForSeconds(1.2f);
        short[] pcm = null;
        try
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            int n = (bytes.Length - 44) / 2;
            pcm = new short[n];
            Buffer.BlockCopy(bytes, 44, pcm, 0, n * 2);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogError("[SelfTest] asr: cannot read " + path + " · " + e.Message);
            Application.Quit();
            yield break;
        }

        var asr = new AsrConfig();
        if (config != null && config.asr != null) asr = config.asr;
        UnityEngine.Debug.Log("[SelfTest] asr: provider=" + asr.provider +
                              " apiKey=" + (string.IsNullOrEmpty(asr.apiKey) ? "<empty>" : "set"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = VolcengineAsr.RecognizeRealtime(pcm, 16000, asr.apiKey, 20);
        sw.Stop();
        UnityEngine.Debug.Log("[SelfTest] asr path=realtime-2.0" +
                              " ms=" + sw.ElapsedMilliseconds +
                              " text=<" + result.Text + "> error=<" + result.Error + ">");
        Application.Quit();
    }

    void Update()
    {
        if (config == null) return;

        // A recogniser that never calls back (missing key, hung whisper) must not leave the
        // hotkey dead for the rest of the session.
        if (busy && Elapsed(busySince) > BusyTimeoutMs)
        {
            busy = false;
            draftIntoInput = false;
            UnityEngine.Debug.LogWarning("[ASR] transcription timed out, hotkey released");
        }

        // Rebound / disabled / transcribing / the settings card is capturing a new key:
        // drop whatever was in flight and stay out of the way.
        if (!config.enableVoice || busy || PetSettingsPanel.CapturingHotkey)
        {
            if (phase == Phase.Recording) Abort();
            phase = Phase.Idle;
            hotkeyWasDown = false;
            // `busy` means transcription is still in flight: KEEP the focus snapshot taken when
            // the hotkey went down, or HandleTranscript would always see false and auto-send.
            // HandleTranscript / HandleError / the busy timeout clear it once ASR finishes.
            if (!busy) draftIntoInput = false;
            return;
        }

        KeyCode key = config.Hotkey;
        int vk = GlobalKeys.ToVirtualKey(key);

        bool down, pressed;
        if (vk != 0)
        {
            GlobalKeys.Read(vk, out down, out pressed);
        }
        else
        {
            // A KeyCode with no Windows virtual key (rare): fall back to the focused path
            // rather than dropping the feature silently.
            down = Input.GetKey(key);
            pressed = Input.GetKeyDown(key);
        }

        bool freshPress = pressed || (down && !hotkeyWasDown);
        hotkeyWasDown = down;

        switch (phase)
        {
            case Phase.Idle:
                // Arm only on a clean press: if another key was already down (A then Shift,
                // Ctrl then Shift…) this is a chord, not "start talking".
                if (down && freshPress && !OtherInput(vk, key))
                {
                    phase = Phase.Arming;
                    phaseSince = Environment.TickCount;
                    draftIntoInput = ShouldDraftIntoInput != null && ShouldDraftIntoInput();
                    UnityEngine.Debug.Log("[VoiceRoute] hotkey pressed -> draft=" + draftIntoInput);
                }
                break;

            case Phase.Arming:
                if (!down)
                {
                    phase = Phase.Idle;                     // tap, not a hold
                }
                else if (OtherInput(vk, key))
                {
                    phase = Phase.Idle;                     // hotkey + key → a chord
                }
                else if (Elapsed(phaseSince) >= (int)(ArmDelaySeconds * 1000f))
                {
                    if (Begin())
                    {
                        phase = Phase.Recording;
                        phaseSince = Environment.TickCount;
                    }
                    else
                    {
                        phase = Phase.Idle;
                    }
                }
                break;

            case Phase.Recording:
                if (OtherInput(vk, key))
                {
                    Abort();                                // typing while holding → discard
                }
                else if (!down)
                {
                    End();
                }
                break;
        }
    }

    /// <summary>
    /// "Some other key is involved right now" — held, or pressed and released since the last
    /// frame. Costs one sweep of the keyboard only while the hotkey is down, so idle frames
    /// still read a single key.
    /// </summary>
    private static bool OtherInput(int vk, KeyCode key)
    {
        if (vk != 0) return GlobalKeys.AnyOtherInput(vk);

        foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
        {
            if (k == KeyCode.None || k == key) continue;
            if (Input.GetKey(k)) return true;
        }
        return false;
    }

    private static int Elapsed(int since)
    {
        // unchecked subtraction: TickCount wraps every ~24.9 days and the interval is always
        // far shorter than that.
        return unchecked(Environment.TickCount - since);
    }

    private bool Begin()
    {
        if (Microphone.devices == null || Microphone.devices.Length == 0)
        {
            OnHudMessage?.Invoke("没有找到麦克风", 3f);
            return false;
        }
        var lc = config.ToLLMConfig();
        transcriber.SetConfig(lc);
        transcriber.StartRecording();
        if (!transcriber.IsRecording)
        {
            // StartRecording reports the failure through OnError; without this check the
            // state machine would sit in Recording with no capture and swallow the release.
            return false;
        }
        UnityEngine.Debug.Log("[ASR] listen: provider=" + lc.asrProvider +
                              " apiKey=" + (string.IsNullOrEmpty(lc.asrApiKey) ? "<empty>" : "set") +
                              " device=" + transcriber.ActiveDevice);
        OnHudMessage?.Invoke("正在聆听… 松开 " + KeyLabel(config.Hotkey) + " 结束", 0f);
        return true;
    }

    private void End()
    {
        phase = Phase.Idle;
        if (!transcriber.IsRecording)
        {
            draftIntoInput = false;
            OnHudMessage?.Invoke("", 0.05f);   // nothing was captured: no recogniser call
            return;
        }
        busy = true;
        busySince = Environment.TickCount;
        OnHudMessage?.Invoke("识别中…", 0f);
        transcriber.StopRecordingAndTranscribe();
    }

    /// <summary>Hotkey turned out to be part of a chord: release the mic, keep the audio out.</summary>
    private void Abort()
    {
        phase = Phase.Idle;
        draftIntoInput = false;
        UnityEngine.Debug.Log("[ASR] cancelled (another key was pressed while the hotkey was held)");
        transcriber.CancelRecording();
        OnHudMessage?.Invoke("已取消（按住 " + KeyLabel(config.Hotkey) + " 时不要按其他键）", 2.2f);
    }

    private void HandleTranscript(string text)
    {
        busy = false;
        bool draft = draftIntoInput;
        draftIntoInput = false;
        OnHudMessage?.Invoke("", 0.05f);
        if (string.IsNullOrEmpty(text)) return;
        // 语音输入正落在只读会话（主动搭话记录 / 微信镜像）上时先切回最近的可写会话，
        // 这样聊天面板一打开就是目标会话，不会先弹"只读"再报错。
        if (chat != null) chat.EnsureWritableConversation();

        // 按下热键时焦点在聊天输入框：把识别全文放进输入框让用户编辑，不自动发送，也不消费
        // "切到 Agent 模式" 之类的本地口令。若面板已关闭导致填入失败，退回原来的自动发送。
        bool drafted = draft && OnDraftTranscript != null && OnDraftTranscript(text);
        UnityEngine.Debug.Log("[VoiceRoute] transcript draft=" + draft +
                              " chars=" + text.Length + " -> " + (drafted ? "input" : "send"));
        if (drafted) return;

        OnTranscript?.Invoke(text);

        // Local mode-switch keywords: handled without a model call, never sent as a message (F6 AC2).
        string t = text.Replace(" ", "").Replace("，", "").Replace("。", "");
        bool wantAgent = ContainsAny(t, "切到agent", "切换agent", "agent模式", "智能体模式", "工具模式");
        bool wantChat = ContainsAny(t, "切到聊天", "切换聊天", "聊天模式", "普通模式");
        if ((wantAgent || wantChat) && chat != null)
        {
            var target = wantAgent ? InteractionMode.Agent : InteractionMode.Chat;
            bool supported = wantChat || (chat.ActiveCapabilities & HarnessCapability.AgentTools) != 0;
            if (supported)
            {
                if (chat.Mode == target)
                {
                    OnHudMessage?.Invoke(wantAgent ? "已经是 Agent 模式" : "已经是聊天模式", 2.5f);
                    return;
                }
                chat.SetMode(target);
                OnHudMessage?.Invoke(wantAgent ? "已切换到 Agent 模式" : "已切换到聊天模式", 3f);
            }
            else
            {
                OnHudMessage?.Invoke("当前后端不支持 Agent 模式，已保持聊天模式", 3.5f);
            }
            return; // consumed locally, not sent to the model
        }

        if (chat != null) chat.Send(text);
    }

    private static bool ContainsAny(string text, params string[] keys)
    {
        foreach (var k in keys)
            if (text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>
    /// Re-runs the last recorded clip through 火山 only, and reports the text. Used by the
    /// settings panel's 重测 button: identical audio, so a difference against what the bubble
    /// shows means whisper produced the bubble, not the cloud.
    /// </summary>
    public void RetryCloud(Action<string> done)
    {
        if (done == null) return;
        if (config == null) { done("配置未就绪"); return; }
        if (transcriber == null || !transcriber.HasTrace) { done("先按住语音热键说一句"); return; }
        StartCoroutine(RetryCloudRoutine(done));
    }

    private System.Collections.IEnumerator RetryCloudRoutine(Action<string> done)
    {
        string wav = System.IO.Path.Combine(VoiceTranscriber.LogDir, "last_asr.wav");
        if (!System.IO.File.Exists(wav))
        {
            done("找不到上一句录音（voice-logs/last_asr.wav）");
            yield break;
        }

        short[] pcm;
        try
        {
            byte[] bytes = System.IO.File.ReadAllBytes(wav);
            int n = Math.Max(0, (bytes.Length - 44) / 2);
            pcm = new short[n];
            if (n > 0) Buffer.BlockCopy(bytes, 44, pcm, 0, n * 2);
        }
        catch (Exception e)
        {
            done("读录音失败：" + e.Message);
            yield break;
        }
        if (pcm.Length < 1600)
        {
            done("上一句录音太短");
            yield break;
        }

        var asr = config.asr ?? new AsrConfig();
        UnityEngine.Debug.Log("[ASR] retry-cloud path=realtime-2.0 audio=" +
                              (pcm.Length / 16000f).ToString("0.00") + "s apiKey=" +
                              (string.IsNullOrEmpty(asr.apiKey) ? "<empty>" : "set"));

        var task = System.Threading.Tasks.Task.Run(() =>
            VolcengineAsr.RecognizeRealtime(pcm, 16000, asr.apiKey, 20));
        while (!task.IsCompleted) yield return null;

        if (task.Exception != null)
        {
            done("云端重测出错：" + task.Exception.GetBaseException().Message);
            yield break;
        }

        var res = task.Result;
        string line = res.HasText ? res.Text : "ERROR " + res.Error;
        UnityEngine.Debug.Log("[ASR] retry-cloud result: " + line);
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(VoiceTranscriber.LogDir, "retry-cloud.txt"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
        }
        catch { }

        done(res.HasText ? "云端：" + res.Text : "云端失败：" + Shorten(res.Error));
    }

    private void HandleError(string error)
    {
        busy = false;
        draftIntoInput = false;
        UnityEngine.Debug.LogWarning("[VoiceHotkeyInput] " + error);
        // Internal codes, not something to show verbatim next to a friendly pet.
        if (error == "no_microphone") { OnHudMessage?.Invoke("没有找到麦克风", 3f); return; }
        if (error == "empty_recording") { OnHudMessage?.Invoke("", 0.05f); return; }
        OnHudMessage?.Invoke("识别失败：" + Shorten(error), 5f);
    }

    /// <summary>
    /// The raw server text ("（load grant...）") is noise in a one-line HUD toast: keep the
    /// actionable half and leave the rest in the log.
    /// </summary>
    private static string Shorten(string message)
    {
        string brief = string.IsNullOrEmpty(message) ? "没听清" : message;
        int paren = brief.IndexOf("（");
        if (paren > 2) brief = brief.Substring(0, paren);
        return brief;
    }

    private static string KeyLabel(KeyCode key)
    {
        switch (key)
        {
            case KeyCode.LeftControl: return "左 Ctrl";
            case KeyCode.RightControl: return "右 Ctrl";
            case KeyCode.LeftAlt: return "左 Alt";
            case KeyCode.RightAlt: return "右 Alt";
            case KeyCode.LeftShift: return "左 Shift";
            case KeyCode.RightShift: return "右 Shift";
            case KeyCode.Space: return "空格";
            default: return key.ToString();
        }
    }
}
