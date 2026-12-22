using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Mouth-speaking animation driven by the audio timeline (PRD F9 AC4/AC6).
/// Reuses the VRM viseme channels already unified in UniversalBlendshapes:
///   VRM0 presets A/I/U/E/O  ==  VRM1 expressions aa/ih/ou/ee/oh.
/// Approach A (包络驱动, P0): precompute an RMS envelope from the synthesized clip once, then each
/// frame map progress -> mouth open + vowel rotation. Only writes A/I/U/E/O; emotion shapes
/// (Joy/Sorrow/Angry/Fun) stay owned by PetEmotionRouter, so they compose without conflict.
/// Begin/Tick/End are aligned to AudioSource.time so the mouth stops exactly when audio ends.
/// If the avatar has no viseme channel, IsAvailable=false and audio plays without lip-sync.
/// </summary>
public class PetLipSyncDriver : MonoBehaviour
{
    private UniversalBlendshapes blendshapes;
    private AudioSource source;
    private float[] env;
    private float clipLength;
    private float lastVowelChange;
    private int vowelIndex;
    private bool active;
    private bool hadVisemes;

    private static readonly int[] VowelOrder = { 0, 3, 1, 4, 2 }; // A,E,I,O,U indices into A/I/U/E/O fields

    public bool IsActive { get { return active; } }
    public bool IsAvailable { get { return hadVisemes; } }

    void Awake()
    {
        source = GetComponent<AudioSource>();
        blendshapes = FindObjectOfType<UniversalBlendshapes>();
    }

    /// <summary>Rebind after a late VRM load. Returns true when a viseme channel exists.</summary>
    public bool Bind()
    {
        if (blendshapes == null) blendshapes = FindObjectOfType<UniversalBlendshapes>();
        // UniversalBlendshapes declares A/I/U/E/O; presence of the component means the channel is
        // wired (it maps to aa/ih/ou/ee/oh for VRM1, or A/I/U/E/O presets for VRM0).
        hadVisemes = blendshapes != null;
        return hadVisemes;
    }

    /// <summary>Start lip-sync on the exact audio timeline. Called by PetVoicePlayer when audio plays.</summary>
    public void Begin(AudioClip clip, AudioSource audioSource)
    {
        End(); // reset any previous state first
        source = audioSource ?? source;
        if (clip == null || source == null) return;
        if (!Bind()) { Debug.Log("[LipSync] avatar has no viseme channel; audio-only."); return; }

        clipLength = clip.length;
        BuildEnvelope(clip);
        active = true;
        vowelIndex = 0;
        lastVowelChange = -1f;
    }

    /// <summary>Precompute RMS envelope at ~50 fps from the clip samples (once, no per-frame reads).</summary>
    private void BuildEnvelope(AudioClip clip)
    {
        int total;
        try { total = clip.samples * clip.channels; } catch { total = 0; }
        if (total <= 0) { env = new float[1]; return; }

        float[] samples = new float[total];
        try { clip.GetData(samples, 0); } catch { samples = null; }
        if (samples == null) { env = new float[1]; return; }

        int frames = Mathf.Max(1, Mathf.CeilToInt(clip.frequency / 50f));
        int perFrame = Mathf.Max(1, total / frames);
        env = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            int start = f * perFrame;
            int end = Mathf.Min(start + perFrame, total);
            float sum = 0f;
            for (int i = start; i < end; i++) sum += samples[i] * samples[i];
            env[f] = Mathf.Sqrt(sum / Mathf.Max(1, end - start));
        }
        // Normalize to 0..1 for stable mouth amplitude across voices.
        float peak = 0f;
        for (int i = 0; i < env.Length; i++) if (env[i] > peak) peak = env[i];
        if (peak > 0f) for (int i = 0; i < env.Length; i++) env[i] /= peak;
    }

    /// <summary>Call every frame while active. Uses AudioSource.time for exact sync.</summary>
    public void Tick()
    {
        if (!active) return;
        if (source == null || !source.isPlaying || env == null)
        {
            End();
            return;
        }

        float t = source.time;
        if (t >= clipLength - 0.01f) { End(); return; }

        float p = clipLength > 0f ? Mathf.Clamp01(t / clipLength) : 0f;
        int idx = Mathf.Min(env.Length - 1, Mathf.FloorToInt(p * env.Length));
        float rms = env[idx];

        // Gate: below threshold = closed mouth. Amplitude scales with volume.
        const float gate = 0.12f;
        float open = rms <= gate ? 0f : Mathf.Lerp(0.15f, 1f, (rms - gate) / (1f - gate));

        // Rotate vowel on loud onsets, like syllables. Also rotate slowly during continuous speech.
        if (rms > gate && (lastVowelChange < 0f || t - lastVowelChange > 0.16f))
        {
            vowelIndex = (vowelIndex + 1) % VowelOrder.Length;
            lastVowelChange = t;
        }

        if (blendshapes == null) { End(); return; }
        // Only touch viseme channels; emotion channels are untouched and compose on top.
        blendshapes.A = blendshapes.I = blendshapes.U = blendshapes.E = blendshapes.O = 0f;
        if (open > 0f)
        {
            int v = VowelOrder[vowelIndex];
            float closed = open * 0.18f; // other vowels stay slightly parted for a natural look
            switch (v)
            {
                case 0: blendshapes.A = open; break;
                case 1: blendshapes.E = open; break;
                case 2: blendshapes.I = open; break;
                case 3: blendshapes.O = open; break;
                case 4: blendshapes.U = open; break;
            }
            // small residual on neighbours avoids a hard "one shape only" look
            blendshapes.A = Mathf.Max(blendshapes.A, closed);
        }
    }

    /// <summary>Reset all viseme channels to 0. Idempotent; safe on cancel / degrade / end.</summary>
    public void End()
    {
        active = false;
        if (blendshapes != null)
        {
            blendshapes.A = 0f;
            blendshapes.I = 0f;
            blendshapes.U = 0f;
            blendshapes.E = 0f;
            blendshapes.O = 0f;
        }
    }

    void OnDisable() { End(); }
}
