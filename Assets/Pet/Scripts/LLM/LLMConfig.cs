using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// LLM / speech configuration, persisted alongside the pet settings.
/// Mirrors the old Electron demo's config.json (DeepSeek chat + tools).
/// </summary>
[Serializable]
public class LLMConfig
{
    public string apiKey = "";
    public string baseUrl = "https://api.deepseek.com";
    public string model = "deepseek-flash";
    /// <summary>Provider id (deepseek/openai/doubao/qwen/custom). Only DeepSeek understands the
    /// thinking.type / reasoning_effort / deepseek_* tools fields below.</summary>
    public string provider = "deepseek";
    public string systemPrompt =
        "你是 Starry，一个住在用户桌面上的 Q 版少女桌宠。说话简短、可爱、口语化，每次回复控制在两三句话以内。";

    [Header("Tools")]
    public bool webTools = true;
    /// <summary>Expose ToolRegistry tools (set_emotion / play_motion / installed) as OpenAI
    /// function-calling tools and run the multi-round call loop. Works with any provider that
    /// supports standard tool_calls (DeepSeek, OpenAI, 豆包方舟, 千问, most custom endpoints).</summary>
    public bool functionTools = true;

    /// <summary>DeepSeek thinking mode. true => thinking.type=enabled + reasoning_effort=high;
    /// false => thinking.type=disabled. Mirrors PetConfig.deepThinking.</summary>
    public bool deepThinking = true;

    [Header("Speech")]
    public bool enableSpeechRecognition = false;
    public int sampleRate = 16000;
    // Empty => first device. Set from the settings panel: a laptop's array mic or a virtual
    // cable sitting at index 0 is a common reason for "recognition is inaccurate".
    public string micDevice = "";
    public string whisperLanguage = "zh";
    // 5-bit quantised base model: same model family as the fp16 original, ~60 MB instead of
    // 148 MB, and indistinguishable for short push-to-talk clips.
    public string whisperModelFile = "voice/models/ggml-base-q5_1.bin";
    public string whisperCliFile = "voice/whisper/whisper-cli.exe";

    // Cloud recognition (火山 流式语音识别 2.0, API Key). Filled by PetConfig.ToLLMConfig();
    // "whisper" forces the bundled offline CLI instead. Cloud failures fall back to whisper.
    public string asrProvider = "volcengine";
    public string asrApiKey = "";

    public static LLMConfig Default()
    {
        return new LLMConfig();
    }
}
