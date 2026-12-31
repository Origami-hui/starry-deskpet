using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

/// <summary>
/// Plays a body motion on the avatar in reaction to a normalized mood, using the exact same
/// mechanism as the shipping dance player / DevClipPlayer: an AnimatorOverrideController swaps
/// the "CUSTOM_DANCE" placeholder clip and sets the "isCustomDancing" bool. The state machine
/// loops that clip, so the motion keeps playing until we explicitly restore the controller.
///
/// Stop condition: when TTS is available the motion loops for the whole speech — from the mood
/// event (just before Speak) until the synthesized audio finishes playing. When TTS is off, or
/// no speech actually starts, it falls back to the original fixed duration (clip length, or
/// maxSeconds when set) so the pose never sticks forever.
///
/// Bundles live under StreamingAssets/pet-animations/ so they ship with a built player and are
/// loaded with AssetBundle.LoadFromFile. Bundles are cached after first load.
///
/// Coordination: while the user is manually debugging a clip (DevClipPlayer.IsPlaying) or the
/// shipping dance player is active (AvatarDanceHandler.IsPlaying), mood motions are skipped so we
/// never fight over the shared override slot. Mood motions preempt each other (latest mood wins).
/// </summary>
public class EmotionMotionPlayer : MonoBehaviour
{
    private const string PlaceholderName = "CUSTOM_DANCE";
    private const string DanceParam = "isCustomDancing";
    private const string BundleSubfolder = "pet-animations";
    private const float MinVisibleSeconds = 0.45f;
    // Swapping runtimeAnimatorController resets the Animator to the controller's default state
    // ("Intro" on startup, the greeting animation). Jumping directly to the target state after
    // the swap keeps the pose stable and prevents the greeting from replaying on a mood motion.
    private static readonly int IdleStateHash = Animator.StringToHash("Idle");
    private static readonly int DanceStateHash = Animator.StringToHash("Custom Dance");
    // Base-action flags/states that own the pose: a chat mood motion must not replace them.
    private static readonly int IsWindowSitHash = Animator.StringToHash("isWindowSit");
    private static readonly int IsDraggingHash = Animator.StringToHash("isDragging");
    private static readonly int IsDancingHash = Animator.StringToHash("isDancing");
    private static readonly int IsSleepingHash = Animator.StringToHash("IsSleeping");

    [Header("Behaviour")]
    [Tooltip("Master switch, mirrored from PetConfig.emotionMotion.")]
    public bool enabledMotion = true;
    [Tooltip("Fallback duration when there is no TTS speech. 0 = use the clip length. Ignored while the avatar is speaking.")]
    public float maxSeconds = 0f;
    [Tooltip("Safety timeout waiting for Speak() to start after a mood event (covers async TTS synthesis).")]
    public float voiceStartGraceSeconds = 15f;

    // Shipped mood → bundle mapping. Used to seed PetConfig.motionLibrary on first launch and as
    // a safety net for tools that construct this component before a config was loaded. The live
    // catalogue is the persisted MotionLibraryConfig (editable in 开发者选项 → 动作库).
    private static readonly Dictionary<string, string[]> DefaultMotions =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "happy",     new[] { "@ka_idle28_laugh_ka_idle28_laugh", "@ka_idle36_yay_ka_idle36_yay", "@ka_idle66_jumpforjoy_ka_idle66_jumpforjoy" } },
            { "joy",       new[] { "@ka_idle28_laugh_ka_idle28_laugh", "@ka_idle36_yay_ka_idle36_yay" } },
            { "sad",       new[] { "@ka_idle38_cry_ka_idle38_cry", "@ka_idle67_feeldown_ka_idle67_feeldown" } },
            { "sorrow",    new[] { "@ka_idle38_cry_ka_idle38_cry", "@ka_idle67_feeldown_ka_idle67_feeldown" } },
            { "angry",     new[] { "@ka_idle27_angry_ka_idle27_angry", "@ka_idle42_taunt_ka_idle42_taunt" } },
            { "surprised", new[] { "@ka_idle29_surprised_ka_idle29_surprised" } },
            { "fun",       new[] { "@ka_idle29_surprised_ka_idle29_surprised" } },
            { "thinking",  new[] { "@ka_idle08_comeupwithanidea_ka_idle08_comeupwithanidea", "@ka_idle04_lookatfeet_ka_idle04_lookatfeet" } },
            { "neutral",   new[] { "@ka_idle01_breathing_ka_idle01_breathing", "@ka_idle16_wavehands_ka_idle16_wavehands", "@ka_idle44_greetingbow_ka_idle44_greetingbow" } },
        };

    /// <summary>Independent copy of the shipped mapping, used by PetConfig's one-off migration.</summary>
    public static Dictionary<string, string[]> DefaultMoods()
    {
        var copy = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in DefaultMotions) copy[kv.Key] = (string[])kv.Value.Clone();
        return copy;
    }

    private readonly Dictionary<string, AnimationClip> clipCache =
        new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
    // One loaded AssetBundle per stem: a bundle overwritten by the action library can release
    // exactly the handle that points at that file instead of unloading every loaded clip.
    private readonly Dictionary<string, AssetBundle> bundleByStem =
        new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);

    private Animator animator;
    private RuntimeAnimatorController controllerBeforePlay;
    private AnimatorOverrideController overrideController;
    private AnimationClip placeholderClip;
    private Coroutine stopRoutine;
    private bool playing;
    private bool followVoice;
    private PetVoicePlayer voicePlayer;
    private float motionStartedAt;
    private MotionLibraryConfig library;
    private string playingStem;

    // 思考动作循环：AI 正在思考 / 调用工具、还没有产出回答时，随机循环播放动作库
    // 「thinking」分类里的动作。由 PetHUD 根据 ChatController.IsAwaitingAnswer 驱动。
    private bool thinkingWanted;
    private bool thinkingPlaying;
    private string thinkingLastStem;
    private float thinkingClipEndsAt;
    private float thinkingRetryAt;

    /// <summary>True while a mood or debug bundle is driving the avatar's override slot.</summary>
    public bool IsPlaying { get { return playing; } }

    /// <summary>Configure from persisted settings. Call once after creation / on settings change.</summary>
    public void Configure(bool enabled, float maxSeconds)
    {
        this.enabledMotion = enabled;
        this.maxSeconds = Mathf.Max(0f, maxSeconds);
        if (!enabled && playing) StopMotion();
    }

    /// <summary>Bind the TTS player whose speech timeline drives the motion duration.</summary>
    public void BindVoicePlayer(PetVoicePlayer player)
    {
        voicePlayer = player;
    }

    /// <summary>Use the persisted, user-editable mood → bundle catalogue.</summary>
    public void SetLibrary(MotionLibraryConfig lib)
    {
        library = lib;
    }

    /// <summary>Drop cached clips (called after a bundle is uploaded/overwritten by the dev panel).</summary>
    public void ClearClipCache()
    {
        if (playing) StopMotion();
        foreach (var kv in bundleByStem)
        {
            try { if (kv.Value != null) kv.Value.Unload(true); } catch { }
        }
        bundleByStem.Clear();
        clipCache.Clear();
    }

    /// <summary>
    /// Release the loaded bundle for one stem so its .bundle file can be overwritten on disk.
    /// Stops playback first when the playing clip is the one from this stem.
    /// </summary>
    public void ReleaseBundle(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return;
        if (playing && string.Equals(playingStem, stem, StringComparison.OrdinalIgnoreCase))
            StopMotion();
        clipCache.Remove(stem);
        AssetBundle ab;
        if (bundleByStem.TryGetValue(stem, out ab))
        {
            try { if (ab != null) ab.Unload(true); } catch { }
            bundleByStem.Remove(stem);
        }
    }

    /// <summary>Stop the current motion if it is the clip previewed from <paramref name="stem"/>.</summary>
    public void StopIfPlayingStem(string stem)
    {
        if (!playing || string.IsNullOrEmpty(stem)) return;
        if (string.Equals(playingStem, stem, StringComparison.OrdinalIgnoreCase))
            StopMotion();
    }

    /// <summary>
    /// 进入/退出「等待回答」阶段（AI 思考、调用工具、尚未产出正文）。
    /// 为 true 时循环随机播放动作库 thinking 分类的动作；答案开始产出或回合结束即停止。
    /// </summary>
    public void SetThinkingActive(bool active)
    {
        if (thinkingWanted == active) return;
        thinkingWanted = active;
        if (!active)
        {
            EndThinkingMotion();
            return;
        }
        thinkingRetryAt = 0f;
    }

    private string[] CandidatesFor(string mood)
    {
        if (string.IsNullOrEmpty(mood)) return null;
        string key = mood.ToLowerInvariant();
        if (library != null && library.moods != null && library.moods.Count > 0)
        {
            var entry = library.Find(key);
            if (entry == null)
            {
                // joy/sorrow/fun are internal aliases of the three canonical moods.
                string canonical = key == "joy" ? "happy" : key == "sorrow" ? "sad" : key == "fun" ? "surprised" : key;
                entry = library.Find(canonical);
            }
            if (entry != null)
                return entry.bundles != null ? entry.bundles.ToArray() : new string[0];
            return null; // a known-but-empty list is an intentional "no motion for this mood"
        }
        string[] fallback;
        return DefaultMotions.TryGetValue(key, out fallback) ? fallback : null;
    }

    /// <summary>Developer entry point: play one bundle by name for a fixed clip length.</summary>
    public bool PlayBundle(string stem, out string message)
    {
        message = "";
        if (string.IsNullOrEmpty(stem)) { message = "未选择动作 bundle"; return false; }
        var clip = GetClip(stem);
        if (clip == null) { message = "找不到或无法加载：" + stem + ".bundle"; return false; }
        return PlayClipInternal(clip, stem, out message, stem);
    }

    /// <summary>
    /// Developer preview for an already resolved clip (e.g. the sit-loop playlist clips
    /// serialized in StreamingAssets bundles): plays it through the CUSTOM_DANCE slot once.
    /// </summary>
    public bool PlayClip(AnimationClip clip, string label, out string message)
    {
        return PlayClip(clip, label, out message, null);
    }

    public bool PlayClip(AnimationClip clip, string label, out string message, string stem)
    {
        message = "";
        if (clip == null) { message = "未选择动作"; return false; }
        return PlayClipInternal(clip, string.IsNullOrEmpty(label) ? clip.name : label, out message, stem);
    }

    private bool PlayClipInternal(AnimationClip clip, string label, out string message, string stem = null)
    {
        message = "";
        try
        {
            var dev = DevClipPlayer.Instance;
            if (dev != null && dev.IsPlaying) dev.Stop(out _);
        }
        catch { }
        if (playing) StopMotion();

        followVoice = false;
        StartMotion(clip, 0f, true, stem);
        if (!playing) { message = "无法接管 Animator（控制器没有 CUSTOM_DANCE 占位）"; return false; }
        message = "正在播放：" + label + " · " + clip.length.ToString("0.0") + "s";
        return true;
    }

    /// <summary>
    /// Farewell entry point: play one bundle for exactly one clip length (no voice loop), report
    /// how long that is, and leave the stop routine to restore the normal pose if the app does
    /// not exit first.
    /// </summary>
    public bool PlayOnce(string stem, out float seconds, float crossFadeSeconds = 0f)
    {
        seconds = 0f;
        if (string.IsNullOrEmpty(stem)) return false;
        var clip = GetClip(stem);
        if (clip == null) return false;

        try
        {
            var dev = DevClipPlayer.Instance;
            if (dev != null && dev.IsPlaying) dev.Stop(out _);
        }
        catch { }
        try
        {
            var dance = FindObjectOfType<CustomDancePlayer.AvatarDanceHandler>();
            if (dance != null && dance.IsPlaying) dance.StopPlay();
        }
        catch { }
        if (playing) StopMotion();

        followVoice = false;
        StartMotion(clip, crossFadeSeconds);
        if (!playing) return false;
        // Hold the pose: the exit sequence quits the app when the clip finishes, so the normal
        // auto-restore must not run first or it flashes one frame of the default Idle pose.
        if (stopRoutine != null) { StopCoroutine(stopRoutine); stopRoutine = null; }
        seconds = Mathf.Max(MinVisibleSeconds, clip.length);
        return true;
    }

    /// <summary>Main entry: called on every mood event from the chat controller.</summary>
    /// <param name="expectSpeech">True when TTS is enabled, so the motion loops until the voice ends.</param>
    public void PlayMood(string mood, bool expectSpeech = true)
    {
        if (!enabledMotion || string.IsNullOrEmpty(mood)) return;
        // Answer in place while a base action (lying on the taskbar, window sitting, drag,
        // dance, sleep) is active: the expression and speech still play, only the body motion
        // is skipped so replying never stands the pet up / cancels what it was doing.
        if (BaseActionOwnsPose()) return;
        var candidates = CandidatesFor(mood);
        if (candidates == null || candidates.Length == 0) return;

        // Do not steal the override slot from manual debugging or the shipping dance player.
        try
        {
            var dev = DevClipPlayer.Instance;
            if (dev != null && dev.IsPlaying) return;
            var dance = FindObjectOfType<CustomDancePlayer.AvatarDanceHandler>();
            if (dance != null && dance.IsPlaying) return;
        }
        catch { }

        // Try every configured candidate, then the shipped defaults for this mood. A stale
        // or renamed bundle in the user's library must not silently cancel the whole mood.
        AnimationClip clip = null;
        string pick = null;
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = UnityEngine.Random.Range(0, candidates.Length);
        for (int k = 0; k < candidates.Length; k++)
        {
            string stem = candidates[(start + k) % candidates.Length];
            if (string.IsNullOrEmpty(stem) || !tried.Add(stem)) continue;
            var found = GetClip(stem);
            if (found != null) { clip = found; pick = stem; break; }
            Debug.LogWarning("[EmotionMotion] bundle/clip not found for mood '" + mood + "': " + stem);
        }
        if (clip == null && DefaultMotions.TryGetValue(mood.ToLowerInvariant(), out var fallbacks))
        {
            foreach (var stem in fallbacks)
            {
                if (string.IsNullOrEmpty(stem) || !tried.Add(stem)) continue;
                var found = GetClip(stem);
                if (found != null) { clip = found; pick = stem; break; }
            }
        }
        if (clip == null)
        {
            Debug.LogWarning("[EmotionMotion] no playable clip for mood '" + mood + "'");
            return;
        }

        // Latest mood wins: tear down any previous motion first.
        if (playing) StopMotion();
        followVoice = expectSpeech;
        StartMotion(clip, 0f, true, pick);
        if (playing) Debug.Log("[EmotionMotion] mood=" + mood + " -> " + pick +
                               " (" + clip.length.ToString("0.0") + "s) followVoice=" + followVoice);
    }

    private AnimationClip GetClip(string bundleStem)
    {
        if (clipCache.TryGetValue(bundleStem, out var cached) && cached != null) return cached;

        string dir = Path.Combine(Application.streamingAssetsPath, BundleSubfolder);
        string path = Path.Combine(dir, bundleStem + ".bundle");
        if (!File.Exists(path))
        {
            // Built-in controller clips (e.g. the original BETA_PET_WINDOW_LAY in the lay list)
            // have no .bundle file; preview them by their native AnimationClip.
            var native = FindBuiltInClip(bundleStem);
            if (native != null) clipCache[bundleStem] = native;
            return native;
        }

        try
        {
            AssetBundle ab;
            if (!bundleByStem.TryGetValue(bundleStem, out ab) || ab == null)
            {
                ab = AssetBundle.LoadFromFile(path);
                if (ab == null) return null;
            }
            var clips = ab.LoadAllAssets<AnimationClip>();
            // Extract the clip, then release the bundle's compressed data/file handle right away.
            // Unload(false) keeps the loaded AnimationClip alive (the cache holds the only
            // reference we need) while the bundle container itself stops occupying memory and
            // no longer locks the .bundle file.
            if (!bundleByStem.ContainsKey(bundleStem))
            {
                try { ab.Unload(false); } catch { }
            }
            if (clips == null || clips.Length == 0) return null;
            var clip = clips.OrderByDescending(c => c.length).First();
            clipCache[bundleStem] = clip;
            return clip;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[EmotionMotion] load failed " + bundleStem + ": " + e.Message);
            return null;
        }
    }

    private static AnimationClip FindBuiltInClip(string clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return null;
        var rig = FindDanceAnimator();
        if (rig == null) return null;
        RuntimeAnimatorController ctrl = rig.runtimeAnimatorController;
        var aoc = ctrl as AnimatorOverrideController;
        while (aoc != null)
        {
            ctrl = aoc.runtimeAnimatorController;
            aoc = ctrl as AnimatorOverrideController;
        }
        if (ctrl == null) return null;
        var all = ctrl.animationClips;
        if (all == null) return null;
        foreach (var c in all)
            if (c != null && string.Equals(c.name, clipName, StringComparison.OrdinalIgnoreCase)) return c;
        return null;
    }

    private void StartMotion(AnimationClip clip, float crossFadeSeconds = 0f, bool autoStop = true,
        string stem = null)
    {
        var target = FindDanceAnimator();
        if (target == null) return;
        animator = target;
        motionStartedAt = Time.unscaledTime;
        thinkingPlaying = false;

        try
        {
            controllerBeforePlay = animator.runtimeAnimatorController;
            RuntimeAnimatorController baseCtrl = controllerBeforePlay;
            var existing = baseCtrl as AnimatorOverrideController;
            if (existing != null) baseCtrl = existing.runtimeAnimatorController;

            overrideController = new AnimatorOverrideController(baseCtrl);
            placeholderClip = FindPlaceholder(baseCtrl);
            if (placeholderClip == null)
            {
                // No CUSTOM_DANCE slot in this controller: nothing we can safely override.
                overrideController = null;
                controllerBeforePlay = null;
                animator = null;
                return;
            }

            overrideController[PlaceholderName] = clip;
            animator.runtimeAnimatorController = overrideController;
            if (HasBoolParam(DanceParam)) animator.SetBool(DanceParam, true);
            // Controller swap resets the Animator to its default Idle state; jump into the dance
            // state (cross-fading when the caller asks for a soft transition, e.g. the farewell).
            JumpBaseLayerTo(DanceStateHash, crossFadeSeconds);

            playing = true;
            playingStem = stem;
            if (!autoStop) return;
            float fallback = clip.length;
            if (maxSeconds > 0f) fallback = Mathf.Min(fallback, maxSeconds);
            fallback = Mathf.Max(MinVisibleSeconds, fallback);
            stopRoutine = StartCoroutine(StopWhenVoiceEnds(fallback));
        }
        catch (Exception e)
        {
            Debug.LogWarning("[EmotionMotion] start failed: " + e.Message);
            playing = false;
            playingStem = null;
            animator = null;
            overrideController = null;
            controllerBeforePlay = null;
        }
    }

    private IEnumerator StopWhenVoiceEnds(float fallbackSeconds)
    {
        if (!followVoice || voicePlayer == null)
        {
            // TTS off / no voice player: keep the original fixed-duration behaviour.
            yield return new WaitForSecondsRealtime(fallbackSeconds);
        }
        else
        {
            // The mood event fires immediately before Speak() in the same turn, but synthesis is
            // async. Wait for the turn to be accepted (grace = safety net), then loop the motion
            // for exactly as long as the avatar is talking.
            float waited = 0f;
            while (!voicePlayer.HasSpeechInFlight && waited < voiceStartGraceSeconds)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            if (voicePlayer.HasSpeechInFlight)
            {
                while (voicePlayer.HasSpeechInFlight)
                    yield return null;
            }
            else
            {
                // Speech never started (e.g. empty reply): fall back to a fixed duration.
                yield return new WaitForSecondsRealtime(fallbackSeconds);
            }
        }

        // Avoid a one-frame flicker when speech is very short or synthesis fails instantly.
        float elapsed = Time.unscaledTime - motionStartedAt;
        if (elapsed < MinVisibleSeconds)
            yield return new WaitForSecondsRealtime(MinVisibleSeconds - elapsed);

        stopRoutine = null;
        StopMotion();
    }

    /// <summary>
    /// True while a non-chat action owns the character: the taskbar lay, a window sit, an
    /// ongoing drag, audio/custom dance or sleep. In those poses the base layer must keep its
    /// clip; switching to "Custom Dance" for a mood would visibly stand the pet up.
    /// The mood player's own Custom Dance playback is excluded (playing flag) so a newer mood
    /// can still replace the previous one.
    /// </summary>
    private bool BaseActionOwnsPose()
    {
        if (PetTaskbarLay.Active) return true;
        var rig = animator != null ? animator : FindDanceAnimator();
        if (rig == null) return false;
        try
        {
            if (GetBoolParam(rig, IsWindowSitHash) || GetBoolParam(rig, IsDraggingHash) ||
                GetBoolParam(rig, IsDancingHash) || GetBoolParam(rig, IsSleepingHash))
                return true;
            if (!playing)
            {
                var st = rig.GetCurrentAnimatorStateInfo(0);
                if (st.IsName("WindowSit") || st.IsName("Sleeping") || st.IsName("Big Screen") ||
                    st.IsName("Sitting") || st.IsName("Dance") || st.IsName("Wait For Dance"))
                    return true;
            }
        }
        catch { }
        return false;
    }

    // ---- thinking loop -------------------------------------------------------------

    private CustomDancePlayer.AvatarDanceHandler danceHandler;

    void Update()
    {
        UpdateThinkingMotion();
    }

    private void UpdateThinkingMotion()
    {
        if (!thinkingWanted)
        {
            if (thinkingPlaying) EndThinkingMotion();
            return;
        }
        if (!enabledMotion)
        {
            if (thinkingPlaying) EndThinkingMotion();
            return;
        }

        float now = Time.unscaledTime;
        if (!thinkingPlaying)
        {
            // A mood / library preview / anything else owns the override slot: wait for it.
            if (playing) return;
            if (now < thinkingRetryAt) return;
            if (BaseActionOwnsPose() || ExternalMotionActive())
            {
                thinkingRetryAt = now + 0.25f;
                return;
            }
            if (!StartThinkingClip()) thinkingRetryAt = now + 0.75f;
            return;
        }

        if (BaseActionOwnsPose() || ExternalMotionActive())
        {
            EndThinkingMotion();
            thinkingRetryAt = Time.unscaledTime + 0.25f;
            return;
        }
        if (now >= thinkingClipEndsAt && !StartThinkingClip())
            thinkingRetryAt = now + 0.75f;
    }

    private void EndThinkingMotion()
    {
        // Only stop a clip the thinking loop itself started. PlayMood shares the same override
        // slot (playing == true), so an unconditional StopMotion here kills the reply's mood
        // motion on the next frame after TurnDoneEvent clears awaitingAnswer.
        if (thinkingPlaying) StopMotion();
        thinkingPlaying = false;
    }

    private bool ExternalMotionActive()
    {
        try
        {
            var dev = DevClipPlayer.Instance;
            if (dev != null && dev.IsPlaying) return true;
            if (danceHandler == null) danceHandler = FindObjectOfType<CustomDancePlayer.AvatarDanceHandler>();
            if (danceHandler != null && danceHandler.IsPlaying) return true;
        }
        catch { }
        return false;
    }

    private string[] ThinkingCandidates()
    {
        var list = CandidatesFor("thinking");
        if (list != null) return list;   // a deliberately emptied list stays silent
        string[] fallback;
        return DefaultMotions.TryGetValue("thinking", out fallback) ? fallback : null;
    }

    private bool StartThinkingClip()
    {
        var candidates = ThinkingCandidates();
        if (candidates == null || candidates.Length == 0) return false;
        int count = candidates.Length;
        int start = UnityEngine.Random.Range(0, count);
        if (count > 1 && string.Equals(candidates[start], thinkingLastStem, StringComparison.OrdinalIgnoreCase))
            start = (start + 1) % count;
        for (int k = 0; k < count; k++)
        {
            int i = (start + k) % count;
            string stem = candidates[i];
            if (count > 1 && string.Equals(stem, thinkingLastStem, StringComparison.OrdinalIgnoreCase))
                continue;
            var clip = GetClip(stem);
            if (clip == null) continue;
            if (playing) StopMotion();
            followVoice = false;
            StartMotion(clip, 0f, false, stem);
            if (!playing) continue;
            thinkingPlaying = true;
            thinkingLastStem = stem;
            thinkingClipEndsAt = Time.unscaledTime + Mathf.Max(MinVisibleSeconds, clip.length);
            Debug.Log("[EmotionMotion] thinking loop -> " + stem + " (" + clip.length.ToString("0.0") + "s)");
            return true;
        }
        return false;
    }

    private static bool GetBoolParam(Animator rig, int hash)
    {
        if (rig == null) return false;
        var ps = rig.parameters;
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].nameHash == hash && ps[i].type == AnimatorControllerParameterType.Bool)
                return rig.GetBool(hash);
        return false;
    }

    /// <summary>Stop the current mood motion and restore the pet's normal controller/state.</summary>
    public void StopMotion()
    {
        StopMotionInternal(true);
    }

    /// <summary>
    /// Drop a chat motion when a base action (e.g. the taskbar lay) takes the rig over.
    /// Unlike <see cref="StopMotion"/> the base layer is not sent to Idle: the caller drives
    /// the pose itself right after, so the pet folds down instead of flashing a standing pose.
    /// </summary>
    public void CancelForBasePose()
    {
        StopMotionInternal(false);
    }

    private void StopMotionInternal(bool restoreIdle)
    {
        if (stopRoutine != null) { StopCoroutine(stopRoutine); stopRoutine = null; }
        if (!playing && animator == null) return;
        try
        {
            if (animator != null && HasBoolParam(DanceParam)) animator.SetBool(DanceParam, false);
            if (animator != null && overrideController != null && placeholderClip != null)
                overrideController[PlaceholderName] = placeholderClip;
            if (animator != null && controllerBeforePlay != null)
            {
                animator.runtimeAnimatorController = controllerBeforePlay;
                // Restoring the controller also resets to Idle; keep it there explicitly.
                if (restoreIdle) JumpBaseLayerTo(IdleStateHash);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[EmotionMotion] stop failed: " + e.Message);
        }
        finally
        {
            playing = false;
            playingStem = null;
            thinkingPlaying = false;
            overrideController = null;
            placeholderClip = null;
            animator = null;
            controllerBeforePlay = null;
        }
    }

    /// <summary>
    /// After runtimeAnimatorController is swapped Unity resets every layer to its default state
    /// (Base and Locomotion now default to "Idle"). Force the Base layer to the wanted state and
    /// put Locomotion back on Idle so walk input still responds immediately. A positive
    /// <paramref name="crossFadeSeconds"/> blends from the previous pose instead of hard-cutting.
    /// </summary>
    private void JumpBaseLayerTo(int stateHash, float crossFadeSeconds = 0f)
    {
        if (animator == null) return;
        try
        {
            const int baseLayer = 0;
            if (animator.HasState(baseLayer, stateHash))
            {
                if (crossFadeSeconds > 0f)
                    animator.CrossFadeInFixedTime(stateHash, crossFadeSeconds, baseLayer, 0f);
                else
                    animator.Play(stateHash, baseLayer, 0f);
            }

            int loco = animator.GetLayerIndex("Locomotion Layer");
            if (loco >= 0 && loco != baseLayer && animator.HasState(loco, IdleStateHash))
            {
                if (crossFadeSeconds > 0f)
                    animator.CrossFadeInFixedTime(IdleStateHash, crossFadeSeconds, loco, 0f);
                else
                    animator.Play(IdleStateHash, loco, 0f);
            }
        }
        catch { }
    }

    private static Animator FindDanceAnimator()
    {
        var all = FindObjectsOfType<Animator>(true);
        foreach (var a in all)
        {
            if (a == null || a.runtimeAnimatorController == null) continue;
            if (FindPlaceholder(a.runtimeAnimatorController) != null) return a;
        }
        return null;
    }

    private static AnimationClip FindPlaceholder(RuntimeAnimatorController ctrl)
    {
        // Unwrap override controllers (the idle rotation installs one) so the check does not rely
        // on `new AnimatorOverrideController(ctrl)` accepting another override controller.
        while (ctrl is AnimatorOverrideController aoc)
            ctrl = aoc.runtimeAnimatorController;
        if (ctrl == null) return null;
        try
        {
            var clips = ctrl.animationClips;
            if (clips == null) return null;
            for (int i = 0; i < clips.Length; i++)
                if (clips[i] != null && clips[i].name == PlaceholderName) return clips[i];
            return null;
        }
        catch { return null; }
    }

    private bool HasBoolParam(string name)
    {
        if (animator == null) return false;
        foreach (var p in animator.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && p.name == name) return true;
        return false;
    }

    void OnDestroy()
    {
        StopMotion();
        foreach (var kv in bundleByStem)
        {
            try { if (kv.Value != null) kv.Value.Unload(true); } catch { }
        }
        bundleByStem.Clear();
        clipCache.Clear();
    }
}
