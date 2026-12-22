using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lightweight audio-dance trigger with an explicit on/off switch and a
/// user-maintained whitelist of "sound-producing" application names.
///
/// P2: provides the full config + decision pipeline with a Unity AudioSource
/// peak fallback (works when the pet itself plays music).
/// P5: a Windows WASAPI session probe can be plugged into ProbeSystemApps()
/// without touching the rest of the logic.
/// </summary>
public class AudioDanceDetector : MonoBehaviour
{
    [System.Serializable]
    public class Settings
    {
        public bool enableAudioDance = false;
        public float soundThreshold = 0.02f;
        public float checkInterval = 2f;
        public List<string> allowedAudioApps = new List<string>();
    }

    public Settings settings = new Settings();

    public System.Action<bool> OnSoundStateChanged;

    private AudioSource monitorSource;
    private float[] sampleBuffer;
    private bool lastSoundState;
    private float nextCheck;

    public void BindAudioSource(AudioSource source)
    {
        monitorSource = source;
    }

    public void SetEnabled(bool value)
    {
        settings.enableAudioDance = value;
        if (!value) SetSoundState(false);
    }

    public void AddAllowedApp(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        appName = appName.Trim();
        if (!settings.allowedAudioApps.Contains(appName))
            settings.allowedAudioApps.Add(appName);
    }

    public void RemoveAllowedApp(string appName)
    {
        settings.allowedAudioApps.Remove(appName);
    }

    void Update()
    {
        if (!settings.enableAudioDance)
        {
            SetSoundState(false);
            return;
        }
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + settings.checkInterval;

        bool sound = false;

        // P2: local AudioSource peak (pet's own music / voice).
        if (monitorSource != null && monitorSource.isPlaying)
        {
            if (sampleBuffer == null || sampleBuffer.Length == 0)
                sampleBuffer = new float[1024];
            monitorSource.GetSpectrumData(sampleBuffer, 0, FFTWindow.BlackmanHarris);
            float peak = 0f;
            for (int i = 0; i < sampleBuffer.Length; i++)
                if (sampleBuffer[i] > peak) peak = sampleBuffer[i];
            sound = peak > settings.soundThreshold;
        }

        // P5 hook: real system audio-session probe for allowed apps.
        if (!sound) sound = ProbeSystemApps();

        SetSoundState(sound);
    }

    /// <summary>
    /// Placeholder for the Windows audio-session probe. Returns false until
    /// the WASAPI/NAudio module is enabled in P5.
    /// </summary>
    protected virtual bool ProbeSystemApps()
    {
        return false;
    }

    private void SetSoundState(bool value)
    {
        if (value == lastSoundState) return;
        lastSoundState = value;
        OnSoundStateChanged?.Invoke(value);
    }
}
