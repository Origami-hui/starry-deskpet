using UnityEngine;
using System.Collections.Generic;
using System.Diagnostics;
using System.Collections;
using System.IO;

public class AvatarAnimatorController : MonoBehaviour
{
    [Header("State Values")]
    public Animator animator;
    public float SOUND_THRESHOLD = 0.02f;
    public List<string> allowedApps = new();
    // Shipped active idle playlist size; runtime uses the persisted list in MotionLibraryConfig.
    public int totalIdleAnimations = 18;
    public float IDLE_SWITCH_TIME = 12f, IDLE_TRANSITION_TIME = 3f;
    /// <summary>When off, the idle clip stays where the settings panel parked it.</summary>
    public bool autoIdleSwitch = true;
    public int DANCE_CLIP_COUNT = 5;

    [Header("Idle Playlist")]
    // Original clips of the Female "Idle" blend tree in m_Threshold order (0..18). Wired in the
    // scene so the runtime can pack the active playlist onto slots 0..N-1 with an override
    // controller: adding/removing a clip never needs an editor rebuild.
    public AnimationClip[] idleSlotClips;

    /// <summary>All unique idle clips present in the blend tree (available for the playlist).</summary>
    public static readonly string[] IdleSlotOrder =
    {
        "PET_IDLE", "PET_IDLE_UPDATE2_01", "PET_IDLE_UPDATE2_02", "PET_IDLE_UPDATE2_03",
        "PET_IDLE_UPDATE2_04", "PET_IDLE_2", "PET_IDLE_14", "PET_IDLE_4", "PET_IDLE_3",
        "PET_IDLE_5", "PET_IDLE_15", "PET_IDLE_13", "PET_IDLE_9", "PET_IDLE_12",
        "PET_IDLE_6", "PET_IDLE_10", "PET_IDLE_11", "PET_IDLE_7", "PET_IDLE_8"
    };

    /// <summary>Shipped playlist: every idle clip except PET_IDLE_4 (removed on request).</summary>
    public static readonly string[] DefaultIdleClips =
    {
        "PET_IDLE", "PET_IDLE_UPDATE2_01", "PET_IDLE_UPDATE2_02", "PET_IDLE_UPDATE2_03",
        "PET_IDLE_UPDATE2_04", "PET_IDLE_2", "PET_IDLE_14", "PET_IDLE_3", "PET_IDLE_5",
        "PET_IDLE_15", "PET_IDLE_13", "PET_IDLE_9", "PET_IDLE_12", "PET_IDLE_6",
        "PET_IDLE_10", "PET_IDLE_11", "PET_IDLE_7", "PET_IDLE_8"
    };

    public static bool IsKnownIdleClip(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        for (int i = 0; i < IdleSlotOrder.Length; i++)
            if (string.Equals(IdleSlotOrder[i], name, System.StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // ---- taskbar seated sit-loop playlist ------------------------------------------------
    // When PetTaskbarLay rolls the WindowSit blend tree onto the KAWAII seated action
    // (threshold 14), that single looping clip is swapped on the fly for clips from the
    // KAWAII "Sit_*_Loop" family, rotating on the same IDLE_SWITCH_TIME cadence as the idle
    // playlist. The clips ship as bundles in StreamingAssets/pet-animations (same source as
    // the mood bundles) and are bound over the blend-tree placeholder via the idle override
    // controller, so no scene wiring is required. Every rotated clip shares the same Hips-bone
    // seat anchor in PetTaskbarLay; only the clip changes.
    private const string SitLoopTemplateClipName = "@KA_Sit_Speak03_Loop_KA_Sit_Speak03_Loop";
    // The WindowSit blend tree has a second seated slot at threshold 15 whose placeholder is
    // the otherwise unused PET_SIT_07 clip (threshold 11 is never selected). Both seated
    // placeholders are overridden, and WindowSitIndex is animated between 14 and 15 so the
    // rotation cross-fades between the outgoing and incoming sit-loop clips instead of
    // snapping the clip on the single slot.
    private const string SitLoopTemplateClipNameB = "PET_SIT_07";
    public const int SitLoopThresholdA = 14;
    public const int SitLoopThresholdB = 15;
    private const string AnimationBundleSubfolder = "pet-animations";

    /// <summary>All sit-loop bundles shipped for the taskbar seated action (playlist pool).</summary>
    public static readonly string[] SitLoopOrder =
    {
        "@ka_sit_speak03_loop_ka_sit_speak03_loop",
        "@ka_sit_speak01_loop_ka_sit_speak01_loop",
        "@ka_sit_speak02_loop_ka_sit_speak02_loop",
        "@ka_sit_lookattoes_loop_ka_sit_lookattoes_loop",
        "@ka_sit_swinginglegs_loop_ka_sit_swinginglegs_loop",
        "@ka_sit_crosslegged_loop_ka_sit_crosslegged_loop",
        "@ka_sit_crosslegs_loop_ka_sit_crosslegs_loop",
        "@ka_sit_feellistless_loop_ka_sit_feellistless_loop",
        "@ka_sit_puthandbetweens_loop_ka_sit_puthandbetweens_loop",
        "@ka_sit_sorrow_loop_ka_sit_sorrow_loop",
        "@ka_sit_withbothlegsup_loop_ka_sit_withbothlegsup_loop",
        "@ka_idle10_sit_loop_ka_idle10_sit_loop",
        "@ka_idle46_sitfloor_loop_ka_idle46_sitfloor_loop",
        "@ka_idle53_seiza_loop1_ka_idle53_seiza_loop1",
        "@ka_idle53_seiza_loop2_ka_idle53_seiza_loop2",
        "@ka_sleep_sit-up_loop_ka_sleep_sit-up_loop"
    };

    /// <summary>Shipped sit-loop playlist: the KAWAII Sit_*_Loop family (all seated on a seat).</summary>
    public static readonly string[] DefaultSitLoopClips =
    {
        "@ka_sit_speak03_loop_ka_sit_speak03_loop",
        "@ka_sit_speak01_loop_ka_sit_speak01_loop",
        "@ka_sit_speak02_loop_ka_sit_speak02_loop",
        "@ka_sit_lookattoes_loop_ka_sit_lookattoes_loop",
        "@ka_sit_swinginglegs_loop_ka_sit_swinginglegs_loop",
        "@ka_sit_crosslegged_loop_ka_sit_crosslegged_loop",
        "@ka_sit_crosslegs_loop_ka_sit_crosslegs_loop",
        "@ka_sit_feellistless_loop_ka_sit_feellistless_loop",
        "@ka_sit_puthandbetweens_loop_ka_sit_puthandbetweens_loop",
        "@ka_sit_sorrow_loop_ka_sit_sorrow_loop",
        "@ka_sit_withbothlegsup_loop_ka_sit_withbothlegsup_loop"
    };

    public static bool IsKnownSitLoopClip(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        for (int i = 0; i < SitLoopOrder.Length; i++)
            if (string.Equals(SitLoopOrder[i], name, System.StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    [Header("Dancing")]
    public bool enableDancing = true;           
    public bool enableDanceSwitch = true;
    public float DANCE_SWITCH_TIME = 15f;
    public float DANCE_TRANSITION_TIME = 2f;       

    public bool BlockDraggingOverride = false;

    private static readonly int danceIndexParam = Animator.StringToHash("DanceIndex");
    private static readonly int isIdleParam = Animator.StringToHash("isIdle");
    private static readonly int isDraggingParam = Animator.StringToHash("isDragging");
    private static readonly int isDancingParam = Animator.StringToHash("isDancing");
    private static readonly int idleIndexParam = Animator.StringToHash("IdleIndex");
    private static readonly int windowSitIndexParam = Animator.StringToHash("WindowSitIndex");
    private static readonly int idleStateHash = Animator.StringToHash("Idle");

    // Dynamic idle playlist: config-backed names packed onto two adjacent blend-tree slots
    // (thresholds 0 / 1) through an override controller, so any random jump cross-fades
    // directly between the outgoing and incoming clip without sweeping the slots in between.
    private MotionLibraryConfig idleLibrary;
    private readonly List<string> activeIdleNames = new List<string>();
    private AnimatorOverrideController idleOverride;
    private RuntimeAnimatorController baseController;
    private bool idleSetupDone;
    // Shared random rotation for the idle playlist (random pick every IDLE_SWITCH_TIME).
    private readonly RandomClipRotator idleRotator = new RandomClipRotator();
    // Replacement clips currently bound to idle slots 0 / 1 (null = original placeholder).
    private AnimationClip idleSlotClipA, idleSlotClipB;
    private Coroutine idleTransitionCoroutine;
    private int idleCurrentSlot;   // 0 = IdleIndex 0 drives, 1 = IdleIndex 1 drives

    // Taskbar seated sit-loop playlist (shares the idle cadence and override object).
    private readonly List<string> activeSitLoopNames = new List<string>();
    private readonly Dictionary<string, AnimationClip> sitLoopClipCache =
        new Dictionary<string, AnimationClip>(System.StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AssetBundle> sitLoopBundles =
        new Dictionary<string, AssetBundle>(System.StringComparer.OrdinalIgnoreCase);
    private AnimationClip sitLoopTemplateClip, sitLoopTemplateClipB;
    // Replacement clips currently bound to the two seated placeholder slots (null = original).
    private AnimationClip sitLoopSlotClipA, sitLoopSlotClipB;
    private Coroutine sitLoopTransitionCoroutine;
    private bool sitLoopTransitioning;
    private int sitLoopCurrentSlot;   // 0 = threshold 14 drives, 1 = threshold 15 drives
    private readonly RandomClipRotator sitLoopRotator = new RandomClipRotator();
    private bool sitLoopActive;

    private AudioDanceDetector audioDetector;
    private bool soundActive;
    private Coroutine soundCheckCoroutine, danceTransitionCoroutine;
    private float lastSoundCheckTime, danceTimer;
    private int danceState;
    private float dragLockTimer;
    private bool mouseHeld;
    private bool externalDragging;
    public bool isDragging, isDancing, isIdle;

    [Header("Character Mode")]
    public bool enableHusbandoMode = false;
    private static readonly int isMaleParam = Animator.StringToHash("isMale");
    private static readonly int isFemaleParam = Animator.StringToHash("isFemale");


    void OnEnable()
    {
        animator ??= GetComponent<Animator>();
        Application.runInBackground = true;

        animator.SetFloat(isFemaleParam, enableHusbandoMode ? 0f : 1f);
        animator.SetFloat(isMaleParam, enableHusbandoMode ? 1f : 0f);

        audioDetector = GetComponent<AudioDanceDetector>();
        if (audioDetector != null) audioDetector.OnSoundStateChanged += OnSoundStateChanged;
    }

    void OnDisable() => CleanupAudioResources();
    void OnDestroy() { CleanupAudioResources(); CleanupSitLoopResources(); }
    void OnApplicationQuit() => CleanupAudioResources();

    IEnumerator CheckSoundContinuously()
    {
        var wait = new WaitForSeconds(2f);
        while (true) { CheckForSound(); yield return wait; }
    }

    void CheckForSound()
    {
        if (MenuActions.IsMovementBlocked() || !enableDancing)
        {
            if (isDancing) SetDancing(false);
            return;
        }
        if (!isDragging)
        {
            bool valid = soundActive;
            if (valid && !isDancing) StartDancing();
            else if (!valid && isDancing) SetDancing(false);
        }
    }

    void StartDancing()
    {
        isDancing = true;
        danceTimer = 0f;
        danceState = Random.Range(0, DANCE_CLIP_COUNT);
        animator.SetBool(isDancingParam, true);
        animator.SetFloat(danceIndexParam, danceState);
    }
    void SetDancing(bool value)
    {
        isDancing = value;
        animator.SetBool(isDancingParam, value);
        if (!value && danceTransitionCoroutine != null)
        {
            StopCoroutine(danceTransitionCoroutine);
            danceTransitionCoroutine = null;
        }
    }

    void OnSoundStateChanged(bool active)
    {
        soundActive = active;
    }

    void Update()
    {
        // P0 active-ragdoll drag suspends the Animator. Skip all state writes / idle rotation /
        // sound-dance probes while it owns the body, so re-enabling does not resume a stale drag.
        if (PetRagdollController.Active) return;
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null) return;
        animator.SetFloat(isFemaleParam, enableHusbandoMode ? 0f : 1f);
        animator.SetFloat(isMaleParam, enableHusbandoMode ? 1f : 0f);
        EnsureIdleSetup();
        UpdateIdleRotation();
        UpdateSitLoopRotation();

        // Audio-dance decision (driven by AudioDanceDetector switch + whitelist).
        CheckForSound();

        if (BlockDraggingOverride || MenuActions.IsMovementBlocked())
        {
            if (isDragging) SetDragging(false);
            if (isDancing) SetDancing(false);
            return;
        }
        // PetBodyDragHandle (via SetDraggingExternal) is the single authority on whether the
        // character is actually being carried. The old raw mouse-button probe also fired for
        // presses that never grabbed the pet (or kept isDragging alive for 0.3 s after release),
        // causing the carried pose to flash or stick in rare cases.
        if (Input.GetMouseButtonDown(0) && PetBodyDragHandle.IsDragActive)
        {
            SetDragging(true);
            mouseHeld = true;
            dragLockTimer = 0.30f;
            SetDancing(false);
        }
        if (Input.GetMouseButtonUp(0)) mouseHeld = false;
        if (dragLockTimer > 0f)
        {
            dragLockTimer -= Time.deltaTime;
            animator.SetBool(isDraggingParam, true);
        }
        else if (!mouseHeld && !externalDragging && isDragging) SetDragging(false);

        UpdateIdleStatus();

        if (isDancing && enableDanceSwitch)
        {
            danceTimer += Time.deltaTime;
            if (danceTimer > DANCE_SWITCH_TIME)
            {
                danceTimer = 0f;
                int nextDance = (danceState + 1) % DANCE_CLIP_COUNT;
                if (nextDance == 0) animator.SetFloat(danceIndexParam, 0);
                else
                {
                    if (danceTransitionCoroutine != null) StopCoroutine(danceTransitionCoroutine);
                    danceTransitionCoroutine = StartCoroutine(SmoothDanceTransition(nextDance));
                }
                danceState = nextDance;
            }
        }
    }
    /// <summary>
    /// Called by PetRagdollController.End once the Animator is re-enabled after a ragdoll drag:
    /// clears every carried/dance flag the drag may have left behind and hard-plays Idle so the
    /// character blends straight back into its normal idle state machine instead of resuming the
    /// old Drag pose.
    /// </summary>
    public void ReturnToIdleAfterRagdoll()
    {
        if (animator == null) animator = GetComponent<Animator>();
        externalDragging = false;
        mouseHeld = false;
        dragLockTimer = 0f;
        if (animator == null)
        {
            isDragging = false;
            isDancing = false;
            return;
        }
        isDragging = false;
        isDancing = false;
        danceTimer = 0f;
        animator.SetBool(isDraggingParam, false);
        animator.SetBool(isDancingParam, false);
        animator.SetFloat(danceIndexParam, 0f);
        // The ragdoll left the bones wherever the physics stopped; Idle overwrites them on the
        // next evaluation. Play (not CrossFade) is deterministic with the override controller.
        animator.Play(idleStateHash, 0, 0f);
        animator.SetBool(isIdleParam, true);
        isIdle = true;
    }

    void SetDragging(bool value)
    {
        isDragging = value;
        animator.SetBool(isDraggingParam, value);
        // Releasing the drag must clear the short mouse-press lock too, or the next frame's
        // dragLockTimer branch can re-arm isDragging for a frame after the pet was dropped.
        if (!value) dragLockTimer = 0f;
    }

    /// <summary>
    /// Drag state reported by the window move handle (the character is being carried with the
    /// mouse). The animator cannot detect it on its own any more: the full-canvas drag handle
    /// makes EventSystem report "pointer over UI" everywhere, which suppresses the click check.
    /// </summary>
    public void SetDraggingExternal(bool value)
    {
        // During a ragdoll drag (including the pre-physics prone rise) the ragdoll owns the pose
        // and the Animator is used only for its lay -> Idle stand-up blend. Forcing isDragging
        // false here prevents the normal Drag clip from overriding that blend with its tilted
        // carried pose, which previously left BuildRagdoll snapping the skeleton upright by ~60deg.
        if (PetRagdollController.Active || BlockDraggingOverride || MenuActions.IsMovementBlocked())
            value = false;
        externalDragging = value;
        if (isDragging != value) SetDragging(value);
    }

    void UpdateIdleStatus()
    {
        bool inIdle = animator.GetCurrentAnimatorStateInfo(0).IsName("Idle");
        if (isIdle != inIdle)
        {
            isIdle = inIdle;
            animator.SetBool(isIdleParam, isIdle);
        }
    }

    IEnumerator SmoothDanceTransition(int newDance)
    {
        float elapsed = 0f, start = animator.GetFloat(danceIndexParam);
        while (elapsed < DANCE_TRANSITION_TIME)
        {
            elapsed += Time.deltaTime;
            animator.SetFloat(danceIndexParam, Mathf.Lerp(start, newDance, elapsed / DANCE_TRANSITION_TIME));
            yield return null;
        }
        animator.SetFloat(danceIndexParam, newDance);
    }

    public bool IsInIdleState() => isIdle;

    /// <summary>Number of clips currently in the auto-rotated idle playlist.</summary>
    private int IdleCount
    {
        get { return activeIdleNames.Count > 0 ? activeIdleNames.Count : Mathf.Max(1, totalIdleAnimations); }
    }

    /// <summary>Bind the persisted idle playlist (null=fall back to PetConfig on first Update).</summary>
    public void SetIdleLibrary(MotionLibraryConfig lib)
    {
        idleLibrary = lib;
        if (idleSetupDone) RebuildIdlePlaylist();
    }

    private void EnsureIdleSetup()
    {
        if (idleSetupDone) return;
        if (animator == null) animator = GetComponent<Animator>();
        if (animator == null || animator.runtimeAnimatorController == null) return;
        if (idleLibrary == null)
        {
            try
            {
                var cfg = PetConfig.Load();
                if (cfg != null) idleLibrary = cfg.motionLibrary;
            }
            catch { }
        }
        idleSetupDone = true;
        RebuildIdlePlaylist();
    }

    private void RebuildIdlePlaylist()
    {
        string playingIdle = idleRotator.CurrentIndex >= 0 && idleRotator.CurrentIndex < activeIdleNames.Count
            ? activeIdleNames[idleRotator.CurrentIndex]
            : null;
        activeIdleNames.Clear();
        if (idleLibrary != null && idleLibrary.idleClips != null)
        {
            foreach (string raw in idleLibrary.idleClips)
            {
                string canonical = CanonicalIdleClip(raw);
                if (canonical != null && !activeIdleNames.Contains(canonical))
                    activeIdleNames.Add(canonical);
            }
        }
        // An emptied playlist still needs one pose to stand in; the config stays empty so the
        // user can pick clips again in the action library.
        if (activeIdleNames.Count == 0) activeIdleNames.Add("PET_IDLE");
        // Keep playing the same clip across a playlist edit when it is still listed;
        // otherwise start from a fresh random entry.
        int idleIndex = playingIdle != null ? activeIdleNames.IndexOf(playingIdle) : -1;
        if (idleIndex < 0) idleIndex = idleRotator.Reset(activeIdleNames.Count);
        else idleRotator.SetCurrent(idleIndex, activeIdleNames.Count);
        StopIdleTransition();
        idleCurrentSlot = 0;
        AnimationClip curIdle = FindIdleClip(activeIdleNames[idleIndex]);
        idleSlotClipA = curIdle;
        idleSlotClipB = curIdle;
        if (animator != null) animator.SetFloat(idleIndexParam, 0f);

        activeSitLoopNames.Clear();
        if (idleLibrary != null && idleLibrary.sitLoopClips != null)
        {
            foreach (string raw in idleLibrary.sitLoopClips)
            {
                // Shipped names are canonicalised; uploaded bundles keep their own stem so the
                // user can add sit-loop actions beyond the original whitelist.
                string canonical = CanonicalSitLoopClip(raw) ?? raw;
                if (!string.IsNullOrEmpty(canonical) && !activeSitLoopNames.Contains(canonical))
                    activeSitLoopNames.Add(canonical);
            }
        }
        sitLoopRotator.SyncCount(activeSitLoopNames.Count);
        if (sitLoopActive && !sitLoopTransitioning)
        {
            AnimationClip cur = ResolveActiveSitLoopClip();
            sitLoopSlotClipA = cur;
            sitLoopSlotClipB = cur;
        }

        ApplyIdleOverride();
    }

    private static string CanonicalSitLoopClip(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < SitLoopOrder.Length; i++)
            if (string.Equals(SitLoopOrder[i], name, System.StringComparison.OrdinalIgnoreCase))
                return SitLoopOrder[i];
        return null;
    }

    private static string CanonicalIdleClip(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < IdleSlotOrder.Length; i++)
            if (string.Equals(IdleSlotOrder[i], name, System.StringComparison.OrdinalIgnoreCase))
                return IdleSlotOrder[i];
        return null;
    }

    private AnimationClip FindIdleClip(string name)
    {
        if (string.IsNullOrEmpty(name) || idleSlotClips == null) return null;
        for (int i = 0; i < IdleSlotOrder.Length && i < idleSlotClips.Length; i++)
            if (string.Equals(IdleSlotOrder[i], name, System.StringComparison.OrdinalIgnoreCase))
                return idleSlotClips[i];
        return null;
    }

    /// <summary>
    /// Bind the active clips to idle blend-tree slots 0 and 1 (thresholds 0 / 1) through an
    /// AnimatorOverrideController. Slots 0 and 1 are the two cross-fade slots: one holds the
    /// outgoing clip and the other the incoming clip, and IdleIndex is animated between 0 and 1,
    /// so any random jump cross-fades directly instead of sweeping the slots in between. The
    /// remaining slots stay parked on the active clip. Existing clips are mutated in place so a
    /// running mood/dance override picks up edits when it restores this controller.
    /// </summary>
    private void ApplyIdleOverride()
    {
        if (animator == null) return;
        var cur = animator.runtimeAnimatorController;
        if (cur == null || idleSlotClips == null || idleSlotClips.Length == 0) return;

        if (baseController == null)
        {
            var existing = cur as AnimatorOverrideController;
            baseController = existing != null && !ReferenceEquals(existing, idleOverride)
                ? existing.runtimeAnimatorController
                : cur;
        }
        if (baseController == null) return;

        if (idleOverride == null) idleOverride = new AnimatorOverrideController(baseController);
        AnimationClip active = idleSlotClipA != null ? idleSlotClipA : idleSlotClipB;
        for (int i = 0; i < IdleSlotOrder.Length && i < idleSlotClips.Length; i++)
        {
            AnimationClip orig = idleSlotClips[i];
            if (orig == null) continue;
            AnimationClip repl;
            if (i == 0) repl = idleSlotClipA ?? active;
            else if (i == 1) repl = idleSlotClipB ?? active;
            else repl = active;
            if (repl == null) continue;
            try { idleOverride[orig] = repl; } catch { }
        }

        // Bind (or restore) the WindowSit seated placeholders to the active sit-loop clips.
        ApplySitLoopOverride();

        if (ReferenceEquals(cur, idleOverride)) return;
        if (!ReferenceEquals(cur, baseController))
        {
            // A mood/dance override is driving the rig right now. It captured this override
            // object on start, so the mutated mapping applies when it restores the controller.
            return;
        }

        var info = animator.GetCurrentAnimatorStateInfo(0);
        int stateHash = info.shortNameHash;
        float nt = info.normalizedTime;
        animator.runtimeAnimatorController = idleOverride;
        if (stateHash != 0) animator.Play(stateHash, 0, nt);
        animator.SetFloat(idleIndexParam, idleCurrentSlot);
    }

    /// <summary>
    /// Random auto-rotation for the idle playlist: once per IDLE_SWITCH_TIME a random clip other
    /// than the one playing is picked from the active list and cross-faded in.
    /// </summary>
    private void UpdateIdleRotation()
    {
        if (animator == null) return;
        int count = activeIdleNames.Count;
        if (count <= 0) return;
        int next;
        if (!idleRotator.Tick(Time.deltaTime, count, IDLE_SWITCH_TIME, autoIdleSwitch, out next)) return;
        StartIdleRandomBlend(next);
    }

    private void StartIdleRandomBlend(int playlistIndex)
    {
        if (animator == null || activeIdleNames.Count == 0) return;
        int idx = Mathf.Clamp(playlistIndex, 0, activeIdleNames.Count - 1);
        AnimationClip next = FindIdleClip(activeIdleNames[idx]);
        if (next == null) return;

        StopIdleTransition();
        // Reuse the silent slot; the other slot keeps playing the outgoing clip.
        int fromSlot = animator.GetFloat(idleIndexParam) >= 0.5f ? 1 : 0;
        int toSlot = 1 - fromSlot;
        if (toSlot == 0) idleSlotClipA = next;
        else idleSlotClipB = next;
        ApplyIdleOverride();
        idleTransitionCoroutine = StartCoroutine(SmoothIdleSlotBlend(fromSlot, toSlot));
    }

    private void StopIdleTransition()
    {
        if (idleTransitionCoroutine != null)
        {
            StopCoroutine(idleTransitionCoroutine);
            idleTransitionCoroutine = null;
        }
    }

    private IEnumerator SmoothIdleSlotBlend(int fromSlot, int toSlot)
    {
        float fromValue = fromSlot;
        float toValue = toSlot;
        float duration = Mathf.Max(0.05f, IDLE_TRANSITION_TIME);
        float elapsed = 0f;
        animator.SetFloat(idleIndexParam, fromValue);
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            animator.SetFloat(idleIndexParam, Mathf.Lerp(fromValue, toValue, t));
            yield return null;
        }
        animator.SetFloat(idleIndexParam, toValue);
        idleCurrentSlot = toSlot;
        idleTransitionCoroutine = null;
    }

    /// <summary>Jump straight to a random idle clip (settings panel debug).</summary>
    public void ForceNextIdle()
    {
        if (animator == null) return;
        int count = IdleCount;
        PlayIdle(RandomClipRotator.PickRandomIndex(count, idleRotator.CurrentIndex));
    }

    /// <summary>Jump straight to a specific idle clip (settings panel debug / preview).</summary>
    public void PlayIdle(int index)
    {
        if (animator == null) return;
        int count = IdleCount;
        if (count <= 0) return;
        index = ((index % count) + count) % count;
        StopIdleTransition();
        idleCurrentSlot = 0;
        AnimationClip clip = count == activeIdleNames.Count ? FindIdleClip(activeIdleNames[index]) : null;
        idleSlotClipA = clip;
        idleSlotClipB = clip;
        idleRotator.SetCurrent(index, count);
        ApplyIdleOverride();
        animator.SetFloat(idleIndexParam, 0f);
        animator.SetBool(isIdleParam, true);
        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Idle"))
            animator.Play(idleStateHash, 0, 0f);
    }

    /// <summary>Preview one idle clip from the action library (must be in the active playlist).</summary>
    public bool PlayIdleByName(string clipName)
    {
        if (animator == null || string.IsNullOrEmpty(clipName)) return false;
        int idx = -1;
        for (int i = 0; i < activeIdleNames.Count; i++)
            if (string.Equals(activeIdleNames[i], clipName, System.StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
        if (idx < 0) return false;
        PlayIdle(idx);
        return true;
    }

    // ---- taskbar seated sit-loop rotation ------------------------------------------------
    /// <summary>True while the taskbar lay plays the KAWAII seated action (clip rotation on).</summary>
    public bool SitLoopActive { get { return sitLoopActive; } }

    /// <summary>
    /// Called by PetTaskbarLay when the lay rolls onto the KAWAII seated action. Mirrors the idle
    /// playlist: pick a random clip, apply it over both seated blend-tree placeholders, then
    /// every IDLE_SWITCH_TIME pick another random clip and cross-fade to it by animating
    /// WindowSitIndex between the two seated slots (threshold 14 ↔ 15) over
    /// IDLE_TRANSITION_TIME. Leaving the lay only stops the rotation; the last clip stays mapped
    /// so the blend-out never pops.
    /// </summary>
    public void SetSitLoopActive(bool active)
    {
        StopSitLoopTransition();
        if (!active)
        {
            sitLoopActive = false;
            return;
        }
        EnsureIdleSetup();
        sitLoopActive = true;
        sitLoopRotator.Reset(activeSitLoopNames.Count);
        // Fresh seat always starts on slot A so the entry pose is the selected clip itself.
        sitLoopCurrentSlot = 0;
        AnimationClip cur = ResolveActiveSitLoopClip();
        sitLoopSlotClipA = cur;
        sitLoopSlotClipB = cur;
        ApplySitLoopOverride();
        SetWindowSitIndex(SitLoopThresholdA);
    }

    private void SetWindowSitIndex(float value)
    {
        if (animator != null) animator.SetFloat(windowSitIndexParam, value);
    }

    private AnimationClip ResolveActiveSitLoopClip()
    {
        int idx = sitLoopRotator.CurrentIndex;
        if (idx < 0 || idx >= activeSitLoopNames.Count) return null;
        return LoadSitLoopClip(activeSitLoopNames[idx]);
    }

    private void UpdateSitLoopRotation()
    {
        if (!sitLoopActive || sitLoopTransitioning) return;
        int next;
        if (!sitLoopRotator.Tick(Time.deltaTime, activeSitLoopNames.Count, IDLE_SWITCH_TIME, autoIdleSwitch, out next)) return;
        if (next < 0 || next >= activeSitLoopNames.Count) return;
        AnimationClip clip = LoadSitLoopClip(activeSitLoopNames[next]);
        if (clip == null) clip = sitLoopTemplateClip;   // missing bundle: fall back to the built-in pose
        if (clip == null) return;
        StartSitLoopBlend(clip);
    }

    /// <summary>
    /// Bind <paramref name="next"/> to the slot that is currently silent, keep the audible clip
    /// on its own slot, then cross-fade the blend-tree parameter toward the new slot.
    /// </summary>
    private void StartSitLoopBlend(AnimationClip next)
    {
        if (animator == null || next == null) return;
        int fromSlot = sitLoopCurrentSlot;
        int toSlot = 1 - fromSlot;
        if (toSlot == 0) sitLoopSlotClipA = next;
        else sitLoopSlotClipB = next;
        ApplySitLoopOverride();
        StopSitLoopTransition();
        sitLoopTransitionCoroutine = StartCoroutine(SmoothSitLoopTransition(fromSlot, toSlot));
    }

    private void StopSitLoopTransition()
    {
        if (sitLoopTransitionCoroutine != null)
        {
            StopCoroutine(sitLoopTransitionCoroutine);
            sitLoopTransitionCoroutine = null;
        }
        sitLoopTransitioning = false;
    }

    private IEnumerator SmoothSitLoopTransition(int fromSlot, int toSlot)
    {
        sitLoopTransitioning = true;
        float fromValue = SitLoopThresholdA + fromSlot;
        float toValue = SitLoopThresholdA + toSlot;
        float duration = Mathf.Max(0.05f, IDLE_TRANSITION_TIME);
        float elapsed = 0f;
        // Re-assert the start slot: the lay entry writes WindowSitIndex = 14.
        SetWindowSitIndex(fromValue);
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            SetWindowSitIndex(Mathf.Lerp(fromValue, toValue, t));
            yield return null;
        }
        SetWindowSitIndex(toValue);
        sitLoopCurrentSlot = toSlot;
        sitLoopTransitioning = false;
        sitLoopTransitionCoroutine = null;
    }

    /// <summary>Resolve one sit-loop clip from its bundle for previewing in the action library.</summary>
    public AnimationClip ResolveSitLoopClip(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return null;
        return LoadSitLoopClip(CanonicalSitLoopClip(stem) ?? stem);
    }

    /// <summary>
    /// Map the two WindowSit seated placeholders (thresholds 14 / 15) onto the clips currently
    /// assigned to those slots through the idle override controller. Unassigned slots fall back
    /// to their original placeholder so the seated action always has a valid pose.
    /// </summary>
    private void ApplySitLoopOverride()
    {
        if (idleOverride == null) return;
        var templateA = ResolveSitLoopTemplateClip(ref sitLoopTemplateClip, SitLoopTemplateClipName);
        var templateB = ResolveSitLoopTemplateClip(ref sitLoopTemplateClipB, SitLoopTemplateClipNameB);
        BindSitLoopSlot(templateA, sitLoopSlotClipA);
        BindSitLoopSlot(templateB, sitLoopSlotClipB);
    }

    private void BindSitLoopSlot(AnimationClip original, AnimationClip replacement)
    {
        if (original == null) return;
        AnimationClip repl = replacement != null && !ReferenceEquals(replacement, original)
            ? replacement
            : original;
        try
        {
            idleOverride[original] = repl;
        }
        catch (System.Exception e)
        {
            UnityEngine.Debug.LogWarning("[SitLoop] override failed: " + e.Message);
        }
    }

    private AnimationClip ResolveSitLoopTemplateClip(ref AnimationClip cache, string clipName)
    {
        if (cache != null) return cache;
        if (baseController == null) return null;
        var clips = baseController.animationClips;
        if (clips != null)
        {
            for (int i = 0; i < clips.Length; i++)
            {
                var c = clips[i];
                if (c != null && string.Equals(c.name, clipName, System.StringComparison.OrdinalIgnoreCase))
                {
                    cache = c;
                    break;
                }
            }
        }
        if (cache == null)
            UnityEngine.Debug.LogWarning("[SitLoop] placeholder clip not found in controller: " + clipName);
        return cache;
    }

    /// <summary>
    /// Drop the loaded sit-loop bundle for one stem so its .bundle file can be overwritten by
    /// the action library. The next Resolve/Load re-reads the fresh file from disk.
    /// </summary>
    public void ReleaseSitLoopBundle(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return;
        string key = CanonicalSitLoopClip(stem) ?? stem;
        sitLoopClipCache.Remove(key);
        if (!string.Equals(key, stem, System.StringComparison.OrdinalIgnoreCase))
            sitLoopClipCache.Remove(stem);
        AssetBundle ab;
        if (sitLoopBundles.TryGetValue(key, out ab))
        {
            try { if (ab != null) ab.Unload(true); } catch { }
            sitLoopBundles.Remove(key);
        }
        if (!string.Equals(key, stem, System.StringComparison.OrdinalIgnoreCase) &&
            sitLoopBundles.TryGetValue(stem, out ab))
        {
            try { if (ab != null) ab.Unload(true); } catch { }
            sitLoopBundles.Remove(stem);
        }
    }

    private AnimationClip LoadSitLoopClip(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return null;
        string key = CanonicalSitLoopClip(stem) ?? stem;
        if (sitLoopClipCache.TryGetValue(key, out var cached) && cached != null) return cached;
        string path = Path.Combine(
            Path.Combine(Application.streamingAssetsPath, AnimationBundleSubfolder), key + ".bundle");
        if (!File.Exists(path))
        {
            UnityEngine.Debug.LogWarning("[SitLoop] bundle missing: " + path);
            return null;
        }
        try
        {
            AssetBundle ab;
            if (!sitLoopBundles.TryGetValue(key, out ab) || ab == null)
            {
                ab = AssetBundle.LoadFromFile(path);
                if (ab == null) return null;
            }
            var clips = ab.LoadAllAssets<AnimationClip>();
            // Clip extracted -> drop the bundle container (Unload(false) keeps the clip asset).
            if (!sitLoopBundles.ContainsKey(key))
            {
                try { ab.Unload(false); } catch { }
            }
            if (clips == null || clips.Length == 0) return null;
            AnimationClip pick = null;
            for (int i = 0; i < clips.Length; i++)
                if (clips[i] != null && (pick == null || clips[i].length > pick.length)) pick = clips[i];
            if (pick != null) sitLoopClipCache[key] = pick;
            return pick;
        }
        catch (System.Exception e)
        {
            UnityEngine.Debug.LogWarning("[SitLoop] load failed " + stem + ": " + e.Message);
            return null;
        }
    }

    private void CleanupSitLoopResources()
    {
        StopSitLoopTransition();
        sitLoopCurrentSlot = 0;
        sitLoopSlotClipA = null;
        sitLoopSlotClipB = null;
        foreach (var kv in sitLoopBundles)
        {
            try { if (kv.Value != null) kv.Value.Unload(true); } catch { }
        }
        sitLoopBundles.Clear();
        sitLoopClipCache.Clear();
        sitLoopTemplateClip = null;
        sitLoopTemplateClipB = null;
    }

    void CleanupAudioResources()
    {
        if (soundCheckCoroutine != null) { StopCoroutine(soundCheckCoroutine); soundCheckCoroutine = null; }
        if (idleTransitionCoroutine != null) { StopCoroutine(idleTransitionCoroutine); idleTransitionCoroutine = null; }
        if (danceTransitionCoroutine != null) { StopCoroutine(danceTransitionCoroutine); danceTransitionCoroutine = null; }
        if (sitLoopTransitionCoroutine != null) { StopCoroutine(sitLoopTransitionCoroutine); sitLoopTransitionCoroutine = null; }
        sitLoopTransitioning = false;
        if (audioDetector != null) audioDetector.OnSoundStateChanged -= OnSoundStateChanged;
    }
}
