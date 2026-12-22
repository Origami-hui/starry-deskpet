using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// TTS is a pluggable capability, independent of the harness backend (Tech Design §1.1 / §11.7).
/// Adding a new TTS implementation = one class + a config value, no UI or chat changes (PRD F9 AC5).
/// </summary>
public interface ITTSProvider
{
    string Id { get; }
    bool IsConfigured { get; }
    /// <summary>Human-readable reason for the last failed Synthesize (empty on success).
    /// Lets the caller show a real error instead of silently falling back to text.</summary>
    string LastError { get; }
    /// <summary>True when the provider bakes mood (pitch / rate / emotion) into the synthesized
    /// audio itself. False lets PetVoicePlayer add a small playback pitch shift as a fallback so
    /// even providers without style parameters (DeepSeek TTS) sound less flat.</summary>
    bool AppliesStyle { get; }
    /// <summary>Synthesize text to a ready-to-play clip. Return null on failure so the caller falls
    /// back to a text bubble and never pretends audio was played.
    /// mood / intensity carry the turn's emotion (set_emotion tool) so providers can colour
    /// prosody; providers without emotion support simply ignore them.</summary>
    Task<AudioClip> Synthesize(string text, CancellationToken ct, string mood = null, float intensity = 0f);
}

/// <summary>
/// Maps the conversation mood (set_emotion: happy/sad/angry/surprised/thinking/neutral) plus
/// intensity onto TTS prosody hints. Shared by every provider so the character sounds the same
/// whichever engine is selected.
/// </summary>
public static class TTSStyle
{
    public static string NormalizeMood(string mood)
    {
        if (string.IsNullOrEmpty(mood)) return "neutral";
        switch (mood.Trim().ToLowerInvariant())
        {
            case "happy": case "joy": case "开心": return "happy";
            case "sad": case "sorrow": case "难过": return "sad";
            case "angry": case "生气": return "angry";
            case "surprised": case "surprise": case "fun": case "惊讶": return "surprised";
            case "thinking": case "思考": return "thinking";
            default: return "neutral";
        }
    }

    /// <summary>
    /// Fallback emotion source: infer a mood from the reply text itself when the model neither
    /// called set_emotion nor emitted a [mood:] tag. Works for every backend and every TTS engine,
    /// so replies still get some prosody colour instead of always reading flat "neutral".
    /// Returns "neutral" when the text has no clear signal.
    /// </summary>
    public static string InferMood(string text, out float intensity)
    {
        intensity = 0f;
        if (string.IsNullOrEmpty(text)) return "neutral";
        string s = text.ToLowerInvariant();

        int happy = Hits(s, "哈哈", "嘿嘿", "嘻嘻", "好耶", "太棒", "开心", "高兴", "喜欢", "爱你",
            "可爱", "美滋滋", "超赞", "真棒", "好棒", "幸福", "好巧", "笑死", "逗", "耶", "呀",
            "😊", "😄", "😁", "🥳", "🥰", "❤", "💕", "✨");
        int sad = Hits(s, "呜呜", "难过", "伤心", "委屈", "对不起", "抱歉", "遗憾", "唉", "好累",
            "想哭", "哭了", "心疼", "孤单", "失落", "舍不得", "😢", "😭", "🥺");
        int angry = Hits(s, "哼", "生气", "气死", "讨厌", "烦死", "过分", "可恶", "不理你", "欺负",
            "愤怒", "气鼓鼓", "😠", "😡", "💢");
        int surprised = Hits(s, "哇", "天哪", "天呐", "居然", "竟然", "真的吗", "不会吧", "没想到",
            "惊", "吓", "咦", "欸", "啊？", "啊?", "真的假的", "😲", "😮", "😱");
        int thinking = Hits(s, "嗯", "唔", "让我想想", "想想", "也许", "可能", "大概", "说不定",
            "我猜", "似乎", "好像", "沉思", "思考", "🤔");

        // Punctuation carries tone too: "!" lifts energy, "~" is playful, "……" is hesitation.
        int excl = 0, tilde = 0, dots = 0;
        foreach (char c in s)
        {
            if (c == '!' || c == '！') excl++;
            else if (c == '~' || c == '～') tilde++;
            else if (c == '…') dots++;
        }
        dots += CountSubstring(s, "...");
        if (excl > 0)
        {
            happy += Mathf.Min(2, excl);
            if (surprised > 0) surprised += Mathf.Min(1, excl);
        }
        if (tilde > 0) happy += 1;
        if (dots >= 2) thinking += 2;
        else if (dots == 1) thinking += 1;

        string best = "neutral";
        int score = 0;
        if (happy > score) { best = "happy"; score = happy; }
        if (sad > score) { best = "sad"; score = sad; }
        if (angry > score) { best = "angry"; score = angry; }
        if (surprised > score) { best = "surprised"; score = surprised; }
        if (thinking > score) { best = "thinking"; score = thinking; }
        if (score < 2) return "neutral";

        intensity = Mathf.Clamp(0.48f + score * 0.07f + excl * 0.04f, 0.45f, 0.86f);
        return best;
    }

    private static int Hits(string s, params string[] words)
    {
        int total = 0;
        foreach (string w in words)
        {
            if (string.IsNullOrEmpty(w)) continue;
            total += CountSubstring(s, w);
        }
        return total;
    }

    private static int CountSubstring(string s, string w)
    {
        int n = 0, i = 0;
        while ((i = s.IndexOf(w, i, StringComparison.Ordinal)) >= 0)
        {
            n++;
            i += w.Length;
            if (n > 8) break;
        }
        return n;
    }

    /// <summary>Natural-language acting note for Volcengine v3 context_texts / local voxd style.</summary>
    public static string BuildInstruction(string mood, float intensity, int strength)
    {
        string m = NormalizeMood(mood);
        intensity = Mathf.Clamp01(intensity);
        string s;
        switch (m)
        {
            case "happy":
                s = "用超级开心、雀跃、忍不住笑出来的少女语气说，语调轻快有跳跃感，尾音上扬，像在跟好朋友分享喜讯";
                break;
            case "sad":
                s = "用委屈巴巴、低落、带点撒娇鼻音的少女语气说，语速慢一些，声音轻轻的，像在求安慰";
                break;
            case "angry":
                s = "用气鼓鼓、娇嗔的少女语气说，像在撒娇式生气，带点小鼻音，不要真的凶狠";
                break;
            case "surprised":
                s = "用又惊又喜、瞪大眼睛的少女语气说，起音明显上扬，带着不可思议的感叹";
                break;
            case "thinking":
                s = "用若有所思、带点迟疑的少女语气说，像正在歪头认真想事情，偶尔轻轻拖长音";
                break;
            default:
                s = "用自然亲切、灵动活泼的少女语气说，像和喜欢的人撒娇聊天一样有说有笑，语气有起伏、有重音，" +
                    "句尾带点俏皮的上扬，不要像念稿子或播音腔";
                break;
        }
        if (m != "neutral" && intensity >= 0.75f) s += "，情绪更饱满、更有表演感，把情绪充分表达出来";
        else if (m != "neutral" && intensity > 0f && intensity < 0.4f) s += "，语气自然一点，不要太夸张";
        if (strength <= 1) s += "，整体轻柔一些";
        else if (strength >= 3) s += "，情绪更外放、更夸张活泼一些";
        return s;
    }

    /// <summary>Volcengine classic v1 audio.emotion; empty when the mood has no matching value.</summary>
    public static string ClassicEmotion(string mood)
    {
        switch (NormalizeMood(mood))
        {
            case "happy": return "happy";
            case "sad": return "sad";
            case "angry": return "angry";
            case "surprised": return "surprise";
            default: return "";
        }
    }

    /// <summary>Volcengine classic v1 audio.emotion_scale (1..5).</summary>
    public static int ClassicEmotionScale(float intensity, int strength)
    {
        int scale = strength <= 1 ? 2 : (strength >= 3 ? 5 : 4);
        if (intensity > 0f && intensity < 0.4f) scale -= 1;
        else if (intensity >= 0.8f) scale += 1;
        return Mathf.Clamp(scale, 1, 5);
    }

    /// <summary>Volcengine v3 audio_params.speech_rate (-50..100) from the user's step + mood.</summary>
    public static int SpeechRate(string mood, int rateStep, int strength)
    {
        float rate = Mathf.Clamp(rateStep, -1, 1) * 6f;
        switch (NormalizeMood(mood))
        {
            case "happy": rate += 7f; break;
            case "surprised": rate += 8f; break;
            case "angry": rate += 5f; break;
            case "sad": rate -= 9f; break;
            case "thinking": rate -= 5f; break;
        }
        if (strength >= 3) rate *= 1.35f;
        else if (strength <= 1) rate *= 0.7f;
        return Mathf.Clamp(Mathf.RoundToInt(rate), -35, 45);
    }

    /// <summary>Classic v1 speed_ratio equivalent of v3 speech_rate (100 => 2x, -50 => 0.5x).</summary>
    public static float ClassicSpeedRatio(int speechRate)
    {
        return Mathf.Clamp(1f + speechRate / 100f, 0.55f, 1.5f);
    }

    /// <summary>Classic v1 audio.pitch_ratio per mood; a small, safe lift/drop that stays natural.</summary>
    public static float ClassicPitchRatio(string mood, int strength)
    {
        float delta;
        switch (NormalizeMood(mood))
        {
            case "happy": delta = 0.06f; break;
            case "surprised": delta = 0.085f; break;
            case "angry": delta = 0.035f; break;
            case "sad": delta = -0.05f; break;
            case "thinking": delta = -0.02f; break;
            default: return 1f;
        }
        float scale = strength <= 1 ? 0.55f : (strength >= 3 ? 1.45f : 1f);
        return Mathf.Clamp(1f + delta * scale, 0.85f, 1.18f);
    }

    /// <summary>Classic v1 audio.volume_ratio per mood; sad/thinking get quieter, excited get louder.</summary>
    public static float ClassicVolumeRatio(string mood, int strength)
    {
        float v;
        switch (NormalizeMood(mood))
        {
            case "happy": v = 1.04f; break;
            case "surprised": v = 1.06f; break;
            case "angry": v = 1.07f; break;
            case "sad": v = 0.90f; break;
            case "thinking": v = 0.94f; break;
            default: return 1f;
        }
        float scale = strength <= 1 ? 0.5f : (strength >= 3 ? 1.3f : 1f);
        return Mathf.Clamp(1f + (v - 1f) * scale, 0.8f, 1.15f);
    }

    /// <summary>Volcengine v3 req_params.additions.post_process.pitch (-12..12), best-effort
    /// prosody shaping that works on 2.0 and clone 2.0 voices even when context_texts is ignored.</summary>
    public static int PostProcessPitch(string mood, int strength)
    {
        float p;
        switch (NormalizeMood(mood))
        {
            case "happy": p = 2.2f; break;
            case "surprised": p = 3.2f; break;
            case "angry": p = 1.4f; break;
            case "sad": p = -2.2f; break;
            case "thinking": p = -1.0f; break;
            default: return 0;
        }
        float scale = strength <= 1 ? 0.55f : (strength >= 3 ? 1.4f : 1f);
        return Mathf.Clamp(Mathf.RoundToInt(p * scale), -8, 8);
    }
}

/// <summary>Shared helpers: raw 16-bit mono PCM -> AudioClip, WAV bytes -> AudioClip, cache paths.</summary>
public static class TTSAudioUtil
{
    /// <summary>Convert little-endian 16-bit mono PCM bytes into an AudioClip.</summary>
    public static AudioClip PcmToClip(string name, byte[] pcm, int sampleRate)
    {
        if (pcm == null || pcm.Length < 2) return null;
        int samples = pcm.Length / 2;
        float[] data = new float[samples];
        for (int i = 0; i < samples; i++)
        {
            short s = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
            data[i] = s / 32768f;
        }
        var clip = AudioClip.Create(name, samples, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    /// <summary>Load WAV bytes (PCM 16-bit) into an AudioClip by parsing the RIFF header.</summary>
    public static AudioClip WavToClip(string name, byte[] wav)
    {
        if (wav == null || wav.Length < 44) return null;
        try
        {
            if (wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F') return null;
            int channels = wav[22] | (wav[23] << 8);
            int sampleRate = wav[24] | (wav[25] << 8) | (wav[26] << 16) | (wav[27] << 24);
            int bits = wav[34] | (wav[35] << 8);
            // Locate 'data' chunk (usually at 36, but metadata can shift it).
            int dataPos = -1;
            for (int i = 36; i < wav.Length - 8; i++)
            {
                if (wav[i] == 'd' && wav[i + 1] == 'a' && wav[i + 2] == 't' && wav[i + 3] == 'a')
                {
                    int len = wav[i + 4] | (wav[i + 5] << 8) | (wav[i + 6] << 16) | (wav[i + 7] << 24);
                    dataPos = i + 8;
                    if (len > 0 && dataPos + len <= wav.Length)
                    {
                        byte[] pcm = new byte[len];
                        System.Array.Copy(wav, dataPos, pcm, 0, len);
                        if (bits == 16 && channels == 1) return PcmToClip(name, pcm, sampleRate);
                        // Stereo 16-bit: fold to mono.
                        if (bits == 16 && channels == 2)
                        {
                            int frames = len / 4;
                            float[] mono = new float[frames];
                            for (int f = 0; f < frames; f++)
                            {
                                short l = (short)(pcm[f * 4] | (pcm[f * 4 + 1] << 8));
                                short r = (short)(pcm[f * 4 + 2] | (pcm[f * 4 + 3] << 8));
                                mono[f] = (l + r) / 65536f;
                            }
                            var clip = AudioClip.Create(name, frames, 1, sampleRate, false);
                            clip.SetData(mono, 0);
                            return clip;
                        }
                    }
                    break;
                }
            }
            return null;
        }
        catch { return null; }
    }
}
