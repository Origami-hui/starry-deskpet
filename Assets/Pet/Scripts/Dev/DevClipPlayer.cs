using System;
using System.IO;
using System.Linq;
using UnityEngine;
using CustomDancePlayer;   // AvatarDanceHandler — stopped before we take over the controller

/// <summary>
/// Developer-only runtime clip player for the settings panel.
///
/// Loads an AssetBundle that contains an already-imported AnimationClip and plays it on the
/// avatar by swapping the "CUSTOM_DANCE" placeholder clip of a cloned AnimatorOverrideController
/// and flipping "isCustomDancing" — the exact mechanism the shipping dance player uses, so a
/// Humanoid-authored clip retargets onto the pet correctly. Stopping swaps the placeholder back
/// and lowers the flag, returning the pet to its normal state machine.
///
/// WHY ASSETBUNDLE AND NOT RAW .FBX: Unity's FBX importer is Editor-only. A built player has no
/// way to turn an arbitrary .fbx/.anim on disk into a Humanoid AnimationClip (AnimationClip.SetCurve
/// is Legacy-only at runtime, and Humanoid muscle data has no public construction API). An
/// AssetBundle carries the clip Unity already imported in the Editor, preserving its Avatar and
/// retargeting. So the artist workflow is: import FBX in Unity as Humanoid (Copy From Other Avatar
/// -> the pet's avatar) -> pack the clip into a .bundle -> pick that .bundle here.
/// </summary>
public class DevClipPlayer : MonoBehaviour
{
    private const string PlaceholderName = "CUSTOM_DANCE";
    private const string DanceParam = "isCustomDancing";
    // Assigning runtimeAnimatorController resets the Animator to the controller's default state
    // "Intro" (the entrance animation). After each swap we jump to the intended state directly
    // so the intro is never replayed when a dev clip starts or stops.
    private static readonly int IdleStateHash = Animator.StringToHash("Idle");
    private static readonly int DanceStateHash = Animator.StringToHash("Custom Dance");

    public static DevClipPlayer Instance { get; private set; }

    private Animator animator;
    private RuntimeAnimatorController controllerBeforePlay;
    private AnimatorOverrideController overrideController;
    private AnimationClip placeholderClip;
    private AssetBundle bundle;
    private AnimationClip loadedClip;
    private string loadedPath;
    private bool playing;

    public bool IsPlaying { get { return playing; } }
    public bool HasClip { get { return loadedClip != null; } }
    public string ClipName { get { return loadedClip != null ? loadedClip.name : ""; } }
    public string LoadedPath { get { return loadedPath; } }

    /// <summary>Raised whenever play/stop/load changes state, so the panel can refresh its labels.</summary>
    public event Action StateChanged;

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    void OnDestroy() { Cleanup(); }
    void OnApplicationQuit() { Cleanup(); }

    /// <summary>
    /// Load the first AnimationClip from an AssetBundle. Does not start playback.
    /// Accepts .bundle (and .unity3d / .assetbundle — all the same Unity container).
    /// </summary>
    public bool Load(string path, out string message)
    {
        message = "";
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            message = "文件不存在";
            return false;
        }

        if (playing) Stop(out _);
        UnloadClip();

        try
        {
            bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null)
            {
                message = "无法加载为 AssetBundle（请选择 Unity 导出的 .bundle 文件）";
                return false;
            }

            var clips = bundle.LoadAllAssets<AnimationClip>();
            if (clips == null || clips.Length == 0)
            {
                message = "AssetBundle 里没有 AnimationClip";
                bundle.Unload(true);
                bundle = null;
                return false;
            }

            // Prefer the longest clip when a bundle carries several takes; the first is usually
            // the intended dance but a longer one is a better default than an idle snippet.
            loadedClip = clips.OrderByDescending(c => c.length).First();
            loadedPath = path;

            string warn = loadedClip.legacy
                ? "（Legacy 格式，可能无法在桌宠骨架上播放）"
                : "";
            message = "已载入动作：" + loadedClip.name + " · " + loadedClip.length.ToString("0.0") + "s" + warn;
            Raise();
            return true;
        }
        catch (Exception e)
        {
            message = "加载失败：" + e.Message;
            if (bundle != null) { try { bundle.Unload(true); } catch { } bundle = null; }
            return false;
        }
    }

    /// <summary>
    /// Release the dev-preview clip when it is the bundle at <paramref name="fullPath"/> so the
    /// action library can overwrite that file (LoadFromFile keeps the bundle locked).
    /// </summary>
    public void ReleaseBundleAt(string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(loadedPath)) return;
        try
        {
            if (!string.Equals(Path.GetFullPath(loadedPath), Path.GetFullPath(fullPath),
                    StringComparison.OrdinalIgnoreCase))
                return;
        }
        catch { return; }
        if (playing) Stop(out _);
        UnloadClip();
        Raise();
    }

    /// <summary>Start playing the loaded clip on the avatar.</summary>
    public bool Play(out string message)
    {
        message = "";
        if (loadedClip == null)
        {
            message = "请先选择一个动作文件";
            return false;
        }

        var target = FindDanceAnimator();
        if (target == null)
        {
            message = "没有找到带舞蹈层的桌宠 Animator";
            return false;
        }

        // The shipping dance player may hold its own override controller on the same animator;
        // stop it first so the two do not fight over runtimeAnimatorController.
        try
        {
            var dance = FindObjectOfType<AvatarDanceHandler>();
            if (dance != null && dance.IsPlaying) dance.StopPlay();
        }
        catch { }

        animator = target;
        try
        {
            controllerBeforePlay = animator.runtimeAnimatorController;

            // Resolve the base controller: if a previous override controller is installed, use
            // the controller it wraps so the CUSTOM_DANCE slot is found in the original clips.
            RuntimeAnimatorController baseCtrl = controllerBeforePlay;
            var existing = baseCtrl as AnimatorOverrideController;
            if (existing != null) baseCtrl = existing.runtimeAnimatorController;

            overrideController = new AnimatorOverrideController(baseCtrl);
            placeholderClip = FindPlaceholder(baseCtrl);
            if (placeholderClip == null)
            {
                message = "当前控制器里没有 " + PlaceholderName + " 占位动画，无法接管";
                overrideController = null;
                controllerBeforePlay = null;
                return false;
            }

            overrideController[PlaceholderName] = loadedClip;
            animator.runtimeAnimatorController = overrideController;

            if (HasBoolParam(DanceParam))
                animator.SetBool(DanceParam, true);
            else
                UnityEngine.Debug.LogWarning("[DevClipPlayer] controller has no '" + DanceParam + "' bool; clip was swapped in but the Dance layer may not react.");

            // Controller swap reset the Animator to "Intro"; jump straight into the dance state.
            JumpBaseLayerTo(DanceStateHash);

            playing = true;
            message = "正在播放：" + loadedClip.name;
            Raise();
            return true;
        }
        catch (Exception e)
        {
            message = "播放失败：" + e.Message;
            playing = false;
            Raise();
            return false;
        }
    }

    /// <summary>Stop playback and restore the pet to its normal state machine.</summary>
    public void Stop(out string message)
    {
        message = "";
        if (!playing && animator == null) return;

        try
        {
            if (animator != null && HasBoolParam(DanceParam))
                animator.SetBool(DanceParam, false);

            if (animator != null && overrideController != null && placeholderClip != null)
                overrideController[PlaceholderName] = placeholderClip;

            if (animator != null && controllerBeforePlay != null)
            {
                animator.runtimeAnimatorController = controllerBeforePlay;
                // Restoring the controller also resets to "Intro"; go straight to Idle instead.
                JumpBaseLayerTo(IdleStateHash);
            }
        }
        catch (Exception e)
        {
            message = "停止时出错：" + e.Message;
        }
        finally
        {
            playing = false;
            overrideController = null;
            placeholderClip = null;
            animator = null;
            controllerBeforePlay = null;
            message = string.IsNullOrEmpty(message) ? "已停止，桌宠恢复正常状态" : message;
            Raise();
        }
    }

    /// <summary>Load + play in one step (used when the user just picked a file).</summary>
    public bool LoadAndPlay(string path, out string message)
    {
        if (!Load(path, out message)) return false;
        return Play(out message);
    }

    private void UnloadClip()
    {
        loadedClip = null;
        loadedPath = null;
        if (bundle != null)
        {
            try { bundle.Unload(true); } catch { }
            bundle = null;
        }
    }

    private void Cleanup()
    {
        if (playing) Stop(out _);
        UnloadClip();
    }

    private void Raise()
    {
        try { if (StateChanged != null) StateChanged(); } catch { }
    }

    /// <summary>
    /// After runtimeAnimatorController is swapped Unity resets every layer to its default state
    /// (Base and Locomotion both default to "Intro"). Force Base to the target state and reset
    /// Locomotion to Idle so the entrance animation is skipped.
    /// </summary>
    private void JumpBaseLayerTo(int stateHash)
    {
        if (animator == null) return;
        try
        {
            const int baseLayer = 0;
            if (animator.HasState(baseLayer, stateHash))
                animator.Play(stateHash, baseLayer, 0f);

            int loco = animator.GetLayerIndex("Locomotion Layer");
            if (loco >= 0 && loco != baseLayer && animator.HasState(loco, IdleStateHash))
                animator.Play(IdleStateHash, loco, 0f);
        }
        catch { }
    }

    /// <summary>Find the animator whose controller exposes the CUSTOM_DANCE placeholder.</summary>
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
        if (ctrl == null) return null;
        try
        {
            var probe = new AnimatorOverrideController(ctrl);
            return probe.animationClips.FirstOrDefault(c => c != null && c.name == PlaceholderName);
        }
        catch { return null; }
    }

    private bool HasBoolParam(string name)
    {
        if (animator == null) return false;
        var ps = animator.parameters;
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].type == AnimatorControllerParameterType.Bool && ps[i].name == name)
                return true;
        return false;
    }
}
