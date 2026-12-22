using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sound effects for the pet, ported from the reference project (Mate Engine).
///
/// The reference wires clips into <c>AudioSource</c> components by hand in the scene:
/// two sources on the avatar for drag start / drop, plus a whole menu rig with open /
/// close / button / toggle / slider / dropdown categories. None of that survived the
/// port - this scene has a single AudioListener and no sources - so the same set of
/// clips is driven from one small pool here instead.
///
/// Clips live under <c>Assets/Pet/Resources/Audio</c> (moved there from
/// <c>Assets/Pet/Audio</c> so the player can load them by name at runtime). The pool is
/// tiny and each source gets its own pitch, because a shared source would change the
/// pitch of a sound that is already playing.
/// </summary>
public static class PetAudio
{
    private const string Root = "Audio/";

    // ---- clip table (mirrors the reference project's assignments) ----------
    private const string CLIP_DRAG = Root + "ME_02/PET/Drag_v2";
    private const string CLIP_PLACE = Root + "ME_02/PET/Place_v2";

    private static readonly string[] ClipButton =
    {
        Root + "ME_02/UI/BUTTON_BRIGHT", Root + "ME_02/UI/BUTTON_BRIGHT_2",
    };

    private static readonly string[] ClipButtonAlt =
    {
        Root + "ME_02/UI/BUTTON_BASS",
    };

    private static readonly string[] ClipUiClick =
    {
        Root + "ButtonClick_01", Root + "ButtonClick_02", Root + "ButtonClick_03",
    };

    private const string CLIP_MENU_OPEN = Root + "MENU_OPEN";
    private const string CLIP_MENU_CLOSE = Root + "MENU_CLOSE";
    private const string CLIP_SUCCESS = Root + "ME_02/UI/BUTTON_SUCCESS";
    private const string CLIP_BUBBLE_ON = Root + "Bubble_On";
    private const string CLIP_BUBBLE_OFF = Root + "Bubble_Off";

    // ---- public knobs -----------------------------------------------------
    /// <summary>Master switch, mirrored from <see cref="PetConfig.sfxEnabled"/>.</summary>
    public static bool Enabled = true;
    /// <summary>0..1, mirrored from <see cref="PetConfig.sfxVolume"/>.</summary>
    public static float Master = 0.7f;


    // ---- state ------------------------------------------------------------
    private static GameObject host;
    private static AudioSource[] pool;
    private static int nextSource;
    private static readonly Dictionary<string, AudioClip> cache = new Dictionary<string, AudioClip>();
    private static readonly HashSet<string> missing = new HashSet<string>();
    private static float lastDragEnd = -99f;

    // Diagnostic state kept as primitives: building a formatted string on every SFX was pure GC
    // churn (the string is only read by Describe, never per frame).
    private static string lastPlayedName;
    private static float lastPlayedVolume, lastPlayedPitch;
    public static string LastPlayed
    {
        get
        {
            return string.IsNullOrEmpty(lastPlayedName) ? null :
                lastPlayedName + " vol=" + lastPlayedVolume.ToString("0.00") +
                " pitch=" + lastPlayedPitch.ToString("0.00");
        }
    }
    public static int LoadedCount { get { return cache.Count; } }

    /// <summary>Applies the persisted audio settings (called once the config is loaded).</summary>
    public static void Apply(PetConfig cfg)
    {
        if (cfg == null) return;
        Enabled = cfg.sfxEnabled;
        Master = Mathf.Clamp01(cfg.sfxVolume);
    }

    // ---- one-shots --------------------------------------------------------

    /// <summary>Plain UI click (buttons, icons). Quiet, slightly randomised.</summary>
    public static void Click()
    {
        Play(Pick(ClipButton), 0.45f, 0.97f, 1.03f);
    }

    /// <summary>Toggle / switch, a rounder tone than a normal button.</summary>
    public static void Toggle()
    {
        Play(Pick(ClipButtonAlt), 0.40f, 0.97f, 1.04f);
    }

    /// <summary>Confirmation after a save / successful action.</summary>
    public static void Success()
    {
        Play(CLIP_SUCCESS, 0.45f, 1f, 1f);
    }

    public static void PanelOpen()
    {
        Play(CLIP_MENU_OPEN, 0.35f, 0.98f, 1.02f);
    }

    public static void PanelClose()
    {
        Play(CLIP_MENU_CLOSE, 0.32f, 0.98f, 1.02f);
    }

    public static void Bubble(bool on)
    {
        Play(on ? CLIP_BUBBLE_ON : CLIP_BUBBLE_OFF, 0.3f, 1f, 1f);
    }

    /// <summary>
    /// Start of a window drag. The reference uses a -40%..+20% pitch window so repeated
    /// grabs do not sound like a stuck sample.
    /// </summary>
    public static void DragStart()
    {
        Play(CLIP_DRAG, 0.55f, 0.60f, 1.20f);
    }

    /// <summary>Drop / release. Suppressed when it lands right after a start (a flick).</summary>
    public static void DragEnd()
    {
        if (Time.unscaledTime - lastDragEnd < 0.12f) return;
        lastDragEnd = Time.unscaledTime;
        Play(CLIP_PLACE, 0.6f, 0.60f, 1.20f);
    }

    /// <summary>
    /// Head pat / body click. The reference played a voiced reaction clip here; the pet
    /// now keeps only non-vocal sound effects, so this interaction stays silent (the
    /// animated head-pat reaction is unchanged). Kept as a no-op for existing callers.
    /// </summary>
    public static void HeadPat()
    {
    }

    /// <summary>Fallback family used when the ME_02 set is missing.</summary>
    public static void GenericClick()
    {
        Play(Pick(ClipUiClick), 0.4f, 0.97f, 1.03f);
    }

    // ---- core -------------------------------------------------------------

    public static bool Play(string path, float volume, float pitchMin, float pitchMax)
    {
        if (!Enabled || Master <= 0.001f || string.IsNullOrEmpty(path)) return false;

        AudioClip clip = Load(path);
        if (clip == null) return false;

        EnsureHost();
        AudioSource src = Take();
        if (src == null) return false;

        src.clip = clip;
        src.pitch = pitchMin >= pitchMax ? pitchMin : Random.Range(pitchMin, pitchMax);
        src.volume = Mathf.Clamp01(volume * Master);
        src.Play();

        lastPlayedName = Short(path);
        lastPlayedVolume = src.volume;
        lastPlayedPitch = src.pitch;
        return true;
    }

    private static AudioClip Load(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        AudioClip clip;
        if (cache.TryGetValue(path, out clip)) return clip;
        if (missing.Contains(path)) return null;

        clip = Resources.Load<AudioClip>(path);
        if (clip == null)
        {
            missing.Add(path);
            Debug.LogWarning("[PetAudio] missing clip: Assets/Pet/Resources/" + path);
            return null;
        }
        cache[path] = clip;
        return clip;
    }

    private static string Pick(string[] paths)
    {
        if (paths == null || paths.Length == 0) return null;
        return paths[Random.Range(0, paths.Length)];
    }

    private static void EnsureHost()
    {
        if (host != null) return;

        host = new GameObject("PetAudio");
        // Edit-mode probes (PetAudioCheck) also reach this path; DontDestroyOnLoad is
        // play-mode only and would throw there.
        if (Application.isPlaying) Object.DontDestroyOnLoad(host);

        pool = new AudioSource[4];
        for (int i = 0; i < pool.Length; i++)
        {
            var src = host.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f;          // 2D: the pet is always "here"
            src.volume = 1f;
            src.priority = 64;
            src.ignoreListenerPause = true;
            pool[i] = src;
        }
    }

    /// <summary>Reuses a free source, otherwise steals the oldest one round-robin.</summary>
    private static AudioSource Take()
    {
        if (pool == null || pool.Length == 0) return null;
        for (int i = 0; i < pool.Length; i++)
        {
            int idx = (nextSource + i) % pool.Length;
            if (!pool[idx].isPlaying)
            {
                nextSource = (idx + 1) % pool.Length;
                return pool[idx];
            }
        }
        AudioSource stolen = pool[nextSource];
        nextSource = (nextSource + 1) % pool.Length;
        return stolen;
    }

    private static string Short(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash >= 0 ? path.Substring(slash + 1) : path;
    }

    /// <summary>
    /// Loads the clips used by the common interactions up front so the first drag or
    /// head-pat does not hitch on a Resources lookup.
    /// </summary>
    public static void Preload()
    {
        Load(CLIP_DRAG);
        Load(CLIP_PLACE);
        Load(CLIP_MENU_OPEN);
        Load(CLIP_MENU_CLOSE);
        Load(CLIP_SUCCESS);
        for (int i = 0; i < ClipButton.Length; i++) Load(ClipButton[i]);
        for (int i = 0; i < ClipButtonAlt.Length; i++) Load(ClipButtonAlt[i]);
    }

    /// <summary>Self-test readback: what is loaded, what is missing, and the last shot fired.</summary>
    public static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("enabled=").Append(Enabled)
          .Append(" master=").Append(Master.ToString("0.00"))
          .Append(" loaded=").Append(cache.Count)
          .Append(" missing=").Append(missing.Count)
          .Append(" sources=").Append(pool != null ? pool.Length : 0)
          .Append(" last=").Append(string.IsNullOrEmpty(LastPlayed) ? "none" : LastPlayed);
        if (missing.Count > 0)
        {
            sb.Append(" [");
            foreach (var m in missing) sb.Append(Short(m)).Append(' ');
            sb.Append(']');
        }
        return sb.ToString();
    }

    private static List<string> AllPaths()
    {
        var list = new List<string>
        {
            CLIP_DRAG, CLIP_PLACE, CLIP_MENU_OPEN, CLIP_MENU_CLOSE,
            CLIP_SUCCESS, CLIP_BUBBLE_ON, CLIP_BUBBLE_OFF,
        };
        list.AddRange(ClipButton);
        list.AddRange(ClipButtonAlt);
        list.AddRange(ClipUiClick);
        return list;
    }

    /// <summary>
    /// Self-test helper: resolves every clip the interactions can ask for, so a wrong
    /// Resources path shows up as a number in the log instead of a silent pet.
    /// </summary>
    public static string VerifyAll()
    {
        var paths = AllPaths();
        int ok = 0;
        var bad = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            if (Load(paths[i]) != null) ok++;
            else bad.Add(Short(paths[i]));
        }
        string text = "clips=" + ok + "/" + paths.Count;
        if (bad.Count > 0) text += " missing=" + string.Join(",", bad.ToArray());
        return text;
    }
}
