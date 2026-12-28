using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Single media owner: consumes final text from ChatController, synthesizes via the configured
/// ITTSProvider, plays the clip, and drives PetLipSyncDriver on the exact audio timeline.
/// On synthesis failure it surfaces a readable notice and starts NO lip-sync (PRD F9 AC3/AC4).
///
/// Speech lifecycle (HasSpeechInFlight) is exposed so EmotionMotionPlayer can loop a mood motion
/// for exactly as long as the avatar is talking — including the async TTS synthesis window.
/// </summary>
public class PetVoicePlayer : MonoBehaviour
{
    public bool enabled = true;
    public string provider = "deepseek";       // volcengine | deepseek | local-voxd | off
    public string localBaseUrl = "http://127.0.0.1:8765";
    public string deepseekVoice = "stella";
    private string ttsApiKey;   // empty => reuse main chat key
    private string ttsBaseUrl;  // empty => reuse main baseUrl
    private string localVoice;
    private string cloudAppId, cloudAccessKey, cloudVoice, cloudBaseUrl;
    // P0 expressiveness settings (TTSConfig).
    private bool emotionStyle = true;
    private int emotionStrength = 2;
    private int speechRateStep;

    // P0: latest mood from set_emotion, consumed by the next Speak() so one turn's emotion does
    // not bleed into the next reply when the model stays neutral.
    private string currentMood = "neutral";
    private float currentIntensity;

    private static readonly Regex RxImage = new Regex(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex RxLink = new Regex(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex RxUrl = new Regex(@"(?:https?://|ftp://|www\.)[A-Za-z0-9\-._~:/?#\[\]@!$&'()*+,;=%]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxEmail = new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex RxEmptyBrackets = new Regex(@"\(\s*\)|（\s*）|\[\s*\]|【\s*】", RegexOptions.Compiled);
    private static readonly Regex RxSpaces = new Regex(@"[ \t\r\n]+", RegexOptions.Compiled);

    private AudioSource source;
    private ITTSProvider tts;
    private PetLipSyncDriver lips;
    private CancellationTokenSource cts;
    private PetConfig config;

    // Speech lifecycle, main-thread only. A speech is "in flight" from Speak() acceptance until
    // playback ends, synthesis fails or the turn is cancelled. Audio "started" is set only after
    // AudioSource.Play() actually fires, so the synthesis delay is not mistaken for silence.
    private bool speechInFlight;
    private bool speechAudioStarted;
    public bool HasSpeechInFlight { get { return speechInFlight; } }
    public bool IsSpeakingAudio { get { return speechAudioStarted && source != null && source.isPlaying; } }

    public Action<string> OnNotice; // e.g. "合成失败，已改文字"

    void Awake()
    {
        source = GetComponent<AudioSource>();
        if (source == null) source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        lips = GetComponent<PetLipSyncDriver>();
        if (lips == null) lips = gameObject.AddComponent<PetLipSyncDriver>();
    }

    public void Configure(PetConfig cfg)
    {
        config = cfg;
        if (cfg == null) return;
        provider = string.IsNullOrEmpty(cfg.tts.provider) ? "deepseek" : cfg.tts.provider;
        // The settings panel exposes only 输出方式 (provider); a stale tts.enabled=false in an
        // older config used to silence speech with no UI way to re-enable it. Provider is the
        // single authoritative switch: "off" disables speech, anything else enables it.
        enabled = provider != "off";
        localBaseUrl = string.IsNullOrEmpty(cfg.tts.localBaseUrl) ? "http://127.0.0.1:8765" : cfg.tts.localBaseUrl;
        deepseekVoice = string.IsNullOrEmpty(cfg.tts.voice) ? "stella" : cfg.tts.voice;
        ttsApiKey = cfg.tts.apiKey;
        ttsBaseUrl = cfg.tts.baseUrl;
        localVoice = cfg.tts.localVoice;
        cloudAppId = cfg.tts.cloudAppId;
        cloudAccessKey = cfg.tts.cloudAccessKey;
        cloudVoice = cfg.tts.cloudVoice;
        cloudBaseUrl = cfg.tts.cloudBaseUrl;
        emotionStyle = cfg.tts.emotionStyle;
        emotionStrength = Mathf.Clamp(cfg.tts.emotionStrength <= 0 ? 2 : cfg.tts.emotionStrength, 1, 3);
        speechRateStep = Mathf.Clamp(cfg.tts.speechRateStep, -1, 1);
        BuildProvider();
    }

    /// <summary>Called from ChatController.OnMood before OnSpokenText of the same turn.</summary>
    public void SetMood(string mood, float intensity)
    {
        currentMood = TTSStyle.NormalizeMood(mood);
        currentIntensity = Mathf.Clamp01(intensity);
    }

    private void BuildProvider()
    {
        if (provider == "volcengine")
            tts = new VolcengineTTSProvider(cloudAppId, cloudAccessKey, cloudVoice, cloudBaseUrl,
                emotionStyle, emotionStrength, speechRateStep);
        else if (provider == "deepseek")
        {
            // Independent TTS key/url when set; otherwise reuse the main chat credentials.
            string key = string.IsNullOrEmpty(ttsApiKey) ? (config != null ? config.apiKey : "") : ttsApiKey;
            string url = string.IsNullOrEmpty(ttsBaseUrl) ? (config != null ? config.baseUrl : "") : ttsBaseUrl;
            tts = new DeepSeekTTSProvider(key, url, deepseekVoice);
        }
        else if (provider == "local-voxd")
            tts = new LocalVoxdTTSProvider(localBaseUrl, localVoice);
        else
            tts = null; // off
    }

    /// <summary>Called on every completed turn with the clean reply text.</summary>
    public void Speak(string text)
    {
        // No speech will happen: clear flags so a waiting mood motion falls back to its timer.
        if (!enabled || provider == "off" || string.IsNullOrEmpty(text))
        {
            speechInFlight = false;
            speechAudioStarted = false;
            Debug.Log("[Voice] disabled (enabled=" + enabled + " provider=" + provider + ")");
            return;
        }
        // Provider may be built lazily if Configure was not called yet.
        if (tts == null) BuildProvider();
        if (tts == null)
        {
            speechInFlight = false;
            speechAudioStarted = false;
            return;
        }
        Cancel();

        cts = new CancellationTokenSource();
        var token = cts.Token;
        string toSpeak = StripForSpeech(text);
        if (string.IsNullOrWhiteSpace(toSpeak))
        {
            speechInFlight = false;
            speechAudioStarted = false;
            return;
        }

        // Consume the mood that belongs to this turn; the next reply without set_emotion is neutral.
        string mood = currentMood;
        float intensity = currentIntensity;
        currentMood = "neutral";
        currentIntensity = 0f;
        // Most models never call set_emotion, so fall back to reading the emotion off the reply
        // text itself (punctuation / interjections / emoji) before giving up on prosody.
        string moodSource = "explicit";
        if (mood == "neutral")
        {
            string inferred = TTSStyle.InferMood(toSpeak, out float inferredIntensity);
            if (inferred != "neutral")
            {
                mood = inferred;
                intensity = inferredIntensity;
                moodSource = "text";
            }
        }
        // Providers without native style parameters (DeepSeek TTS) still get a small pitch shift
        // at playback time so happy/sad replies do not sound identical.
        float playbackPitch = 1f;
        if (emotionStyle && mood != "neutral" && (tts == null || !tts.AppliesStyle))
            playbackPitch = TTSStyle.ClassicPitchRatio(mood, 3);
        Debug.Log("[Voice] speak mood=" + mood + " intensity=" + intensity.ToString("0.00") +
                  " source=" + moodSource + " provider=" + provider + " chars=" + toSpeak.Length +
                  " playbackPitch=" + playbackPitch.ToString("0.000"));

        // Mark the turn as speaking BEFORE async synthesis starts so the motion player keeps
        // looping even while the audio is still being generated.
        speechInFlight = true;
        speechAudioStarted = false;
        _ = SpeakAsync(toSpeak, token, mood, intensity, playbackPitch);
    }

    /// <summary>
    /// Strip markdown noise and anything that must never be read aloud: raw URLs, markdown
    /// links/images and e-mail addresses. Link labels stay (when they are readable text).
    /// </summary>
    public static string StripForSpeech(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        s = RxImage.Replace(s, "");                       // ![alt](url) -> drop entirely
        s = RxLink.Replace(s, "$1");                      // [label](url) -> label (url removed below)
        s = RxUrl.Replace(s, "");                         // bare http(s)://, ftp://, www.
        s = RxEmail.Replace(s, "");                       // e-mail addresses
        s = s.Replace("*", "").Replace("`", "").Replace("#", "").Replace("~", "")
             .Replace(">", "").Replace("_", " ");
        s = RxEmptyBrackets.Replace(s, "");               // () / （） / [] left behind by removed URLs
        s = RxSpaces.Replace(s, " ");
        return s.Trim();
    }

    private async Task SpeakAsync(string text, CancellationToken token, string mood, float intensity, float playbackPitch)
    {
        AudioClip clip;
        string reason = "";
        try { clip = await tts.Synthesize(text, token, mood, intensity); }
        catch (Exception e)
        {
            reason = "请求异常：" + e.Message;
            Debug.LogWarning("[Voice] synth exception: " + e.Message);
            clip = null;
        }

        if (token.IsCancellationRequested)
        {
            speechInFlight = false;
            speechAudioStarted = false;
            return;
        }
        if (clip == null)
        {
            speechInFlight = false;
            speechAudioStarted = false;
            if (string.IsNullOrEmpty(reason)) reason = tts != null ? tts.LastError : "";
            if (string.IsNullOrEmpty(reason)) reason = "未知原因";
            string notice = "语音合成失败：" + reason + "（已改文字）";
            Debug.LogWarning("[Voice] " + notice);
            OnNotice?.Invoke(notice);
            // No playback, no lip-sync. Bubble text is already displayed by the chat panel.
            lips?.End();
            return;
        }

        source.clip = clip;
        source.pitch = Mathf.Clamp(playbackPitch, 0.85f, 1.18f);
        source.Play();
        speechAudioStarted = true;
        // Lip-sync follows the audio timeline exactly.
        if (lips != null) lips.Begin(clip, source);
    }

    void Update()
    {
        if (lips != null && lips.IsActive) lips.Tick();
        // Exact end of playback: release the speech flags so a looping mood motion stops with
        // the voice. AudioSource.Play() may lag behind Speak() during synthesis, so only check
        // once speechAudioStarted has been set.
        if (speechAudioStarted && source != null && !source.isPlaying)
        {
            speechAudioStarted = false;
            speechInFlight = false;
            if (source != null) source.pitch = 1f;
            if (lips != null) lips.End();
        }
    }

    public void Cancel()
    {
        if (cts != null) { cts.Cancel(); cts.Dispose(); cts = null; }
        if (source != null)
        {
            if (source.isPlaying) source.Stop();
            source.pitch = 1f;
        }
        if (lips != null && lips.IsActive) lips.End();
        speechInFlight = false;
        speechAudioStarted = false;
    }

    void OnDestroy() { Cancel(); }
}
