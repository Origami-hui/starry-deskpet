using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Entry point for the in-game UI: builds the canvas, the top bar buttons,
/// the voice HUD, and owns the chat + settings panels.
/// </summary>
public class PetHUD : MonoBehaviour
{
    private PetConfig config;
    private ChatController chat;
    private VoiceHotkeyInput voice;
    private PetEmotionRouter emotionRouter;
    private EmotionMotionPlayer emotionMotionPlayer;
    private PetVoicePlayer voicePlayer;
    private PetWeChatHost weChatHost;
    private PetWeChatMirror weChatMirror;
    private PetSpeakUpAgent speakUpAgent;
    private PetChatPanel chatPanel;
    private PetHistoryPanel historyPanel;
    private PetSettingsPanel settingsPanel;
    private PetSkillsPanel skillsPanel;
    private PetWindowLayout layout;
    private PetWindowZoom zoom;
    private Text hudText;
    private RectTransform hudRoot;
    private RectTransform topBar;
    private CanvasGroup menuGroup;
    private Camera cam;
    private float menuAlpha;
    private bool menuPlaced;
    private bool menuClosing;
    // Head→hips distance in pixels, measured while placing the menu. Used as a ruler so the
    // gaps around the character scale with the model instead of being pixel constants.
    private float petRuler;
    private PetPanelTransition menuTransition;
    private float hudHideAt;
    private bool wasExpanded;
    private PetReachIK reach;
    private GameObject reachRig;
    private float reachCheckAt;
    private bool handTracking = true;

    // Panels follow the character while it is dragged. The pet moves through a logical
    // rectangle (the camera compensates), so the uGUI cards have to be shifted by hand.
    // The host window absorbs only PART of the travel: it follows the pet on X, but while a
    // card is open it covers the monitor vertically (see PetWindowLayout.DesiredHostRect), so
    // a vertical drag moves the pet INSIDE the canvas. Track the host position too so the
    // cards take exactly the pet delta the window did not already absorb.
    private Vector2 lastPetOrigin;
    private Vector2 lastHostPos;
    private Vector2 lastHostSize;
    private bool hasLastPetOrigin;

    private const float MenuBtnW = 60f;
    private const float MenuBtnH = 26f;
    private const float MenuGap = 6f;

    private int petMask;
    private Animator petAnimator;
    private GameObject petRigObject;
    private readonly System.Collections.Generic.List<Renderer> petRenderers = new System.Collections.Generic.List<Renderer>();

    // Pet hit-testing follows the humanoid skeleton: the scene's BoxCollider is roughly twice
    // the character's real size, so right-clicks on empty air would otherwise open the menu.
    private static readonly HumanBodyBones[][] Skeleton =
    {
        new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head },
        new[] { HumanBodyBones.Chest, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
        new[] { HumanBodyBones.Chest, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand },
        new[] { HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
        new[] { HumanBodyBones.Hips, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot },
    };

    // Limb radius as a fraction of the head→hips distance (torso is fatter than an arm).
    private static readonly float[] ChainRadius = { 0.32f, 0.20f, 0.20f, 0.21f, 0.21f };

    void Start()
    {
        config = PetConfig.Load();
        handTracking = config.interaction == null || config.interaction.handTracking;
        // Developer → 拖拽布娃娃 settings are process-wide statics; seed them from the saved
        // config before the first frame so a disabled ragdoll / custom tuning survives restarts.
        PetRagdollSettings.Apply(config.devRagdoll);
        PetAutoStart.RepairIfNeeded();
        PetAudio.Apply(config);
        PetAudio.Preload();

        chat = GetComponent<ChatController>();
        if (chat == null) chat = gameObject.AddComponent<ChatController>();

        // Remote chat over WeChat: hidden IM host sidecar + transcript mirror into chats.json.
        // Created before the panels so the settings card can bind to its Changed event.
        weChatHost = gameObject.AddComponent<PetWeChatHost>();
        weChatHost.Notice += msg => ShowHud(msg, 4.5f);
        weChatMirror = gameObject.AddComponent<PetWeChatMirror>();
        weChatMirror.Bind(chat);
        weChatMirror.OnIncoming += OnWeChatIncoming;

        // 主动搭话：桌宠进程内的掷骰引擎（不再依赖全局 DSH 客户端 / dsh-speak-up 插件）。
        // 它用桌宠自己内置的 DSH 运行时、以桌宠自己的会话发起主动回合。
        speakUpAgent = gameObject.AddComponent<PetSpeakUpAgent>();
        speakUpAgent.Bind(chat);
        speakUpAgent.OnReply += OnSpeakUpReply;

        // P0 presentation hooks: emotion Function Calling -> avatar, TTS + lip-sync.
        emotionRouter = gameObject.AddComponent<PetEmotionRouter>();
        // Mood-driven body motion: play a matching Humanoid bundle alongside the facial expression.
        emotionMotionPlayer = gameObject.AddComponent<EmotionMotionPlayer>();
        emotionMotionPlayer.Configure(
            config.interaction != null && config.interaction.emotionMotion,
            config.interaction != null ? config.interaction.emotionMotionMaxSeconds : 0f);
        emotionMotionPlayer.SetLibrary(config.motionLibrary);
        voicePlayer = gameObject.AddComponent<PetVoicePlayer>();
        voicePlayer.Configure(config);
        // Mood motion loops until the TTS voice finishes: let it follow the voice player's
        // speech timeline, and fall back to a fixed duration when TTS is off.
        emotionMotionPlayer.BindVoicePlayer(voicePlayer);
        chat.OnMood += (m, intensity) =>
        {
            voicePlayer.SetMood(m, intensity);   // P0: hand the turn's emotion to TTS prosody
            emotionRouter.ApplyMood(m, intensity);
            bool expectSpeech = voicePlayer != null && voicePlayer.enabled &&
                                !string.IsNullOrEmpty(voicePlayer.provider) && voicePlayer.provider != "off";
            emotionMotionPlayer.PlayMood(m, expectSpeech);
        };
        chat.OnSpokenText += text => voicePlayer.Speak(text);
        chat.OnBackendStatus += status =>
        {
            if (status == HarnessStatus.Error) ShowHud("AI模式配置连接异常，已尝试自动降级", 3f);
        };
        chat.OnBackendNotice += (title, message) =>
        {
            string text = string.IsNullOrEmpty(message) ? title : title + "：" + message;
            ShowHud(text, 4f);
            if (chatPanel != null) chatPanel.AppendTraceError(text);
        };
        voicePlayer.OnNotice += msg =>
        {
            ShowHud(msg, 4f);
            // The HUD toast is easy to miss; keep a durable, readable copy in the chat
            // process card so "填了没反应" always becomes a concrete reason.
            if (chatPanel != null) chatPanel.AppendTraceError(msg);
        };

        var canvas = PetUIFactory.CreateCanvas("PetUI");
        canvas.transform.SetParent(transform, false);

        layout = gameObject.AddComponent<PetWindowLayout>();
        cam = Camera.main;
        if (cam == null) cam = FindObjectOfType<Camera>();
        layout.Init(canvas, cam);

        petMask = LayerMask.GetMask("Model");
        if (petMask == 0) petMask = 1 << 10;

        // Transparent, topmost desktop window + the invisible drag handle. Done before any
        // panel exists so the handle stays behind every piece of UI.
        PetWindowBootstrap.Ensure(canvas.transform, cam);

        zoom = gameObject.AddComponent<PetWindowZoom>();
        zoom.Setup(config);

        BuildTopBar(canvas.transform);
        BuildHud(canvas.transform);

        chatPanel = new PetChatPanel();
        chatPanel.Build(canvas.transform, chat);

        // The history card needs the chat card's rect to park itself beside it, so it is built
        // after and handed back to the chat toolbar's 历史 button.
        historyPanel = new PetHistoryPanel();
        historyPanel.Build(canvas.transform, chat, chatPanel.Root);
        chatPanel.History = historyPanel;

        settingsPanel = gameObject.AddComponent<PetSettingsPanel>();
        settingsPanel.Build(canvas.transform, config, chat);
        settingsPanel.OnApplied += OnConfigApplied;
        settingsPanel.OnNotify += msg => ShowHud(msg, 2.2f);

        // 技能面板（主菜单第三个按钮）：查看/新建/导入/启停技能，点「使用」跳到最近可写会话并预填 /技能名。
        skillsPanel = gameObject.AddComponent<PetSkillsPanel>();
        skillsPanel.Build(canvas.transform, config, chat);
        skillsPanel.OnUseSkill = OnUseSkill;
        skillsPanel.OnConfigChanged = OnSkillsConfigChanged;
        skillsPanel.OnNotify = msg => ShowHud(msg, 2.2f);

        // On-demand DSH runtime: surface download completion/failure to the user even when the
        // settings/card is closed (e.g. the download was kicked off by enabling DSH).
        var dshRuntime = PetDshRuntimeInstaller.Instance;
        dshRuntime.Installed += () => ShowHud("DSH 运行时已就绪", 2.4f);
        dshRuntime.Failed += msg => ShowHud("DSH 运行时初始化失败：" + msg, 3.5f);
        if (dshRuntime.IsBusy) ShowHud("正在下载 DSH 运行时…", 2.4f);

        voice = gameObject.AddComponent<VoiceHotkeyInput>();
        voice.Setup(config, chat);
        voice.OnHudMessage += ShowHud;
        voice.ShouldDraftIntoInput = () => chatPanel != null && chatPanel.IsInputFocused;
        voice.OnDraftTranscript = text => chatPanel != null && chatPanel.AppendVoiceDraft(text);
        voice.OnTranscript += OnVoiceTranscript;
        // The settings card shows which engine answered the last clip; resolve lazily because
        // the card (and this lambda) are built before the voice component exists.
        settingsPanel.AsrStatusProvider = () => voice != null ? voice.LastStatusText : "";
        settingsPanel.AsrRetryProvider = done => voice.RetryCloud(done);

        // Start (or stay off) according to the saved config. Toggling in the settings card
        // applies immediately too; ApplyConfig is idempotent when nothing changed.
        if (weChatMirror != null) weChatMirror.ApplyConfig(config);
        if (weChatHost != null) weChatHost.ApplyConfig(config);

        // The edge-cling fine tune lives in pet-config.json but the scene component owns the
        // runtime pose, so hand it the saved value on every launch.
        var hide = FindObjectOfType<AvatarHideHandler>();
        if (hide != null) hide.ApplyAlign(config.edgeAlignOffsetPx);

        PetVisualTweaks.ApplyAll(config.shadingShift, config.Brightness);
        if (PetPerformance.Instance != null)
        {
            PetPerformance.Instance.SetPowerSave(config.PowerSave);
            PetPerformance.Instance.SetHideOnFullscreen(config.HideOnFullscreenApp);
        }

        // Restore both the saved size and the saved desktop position. The player otherwise
        // starts at the ProjectSettings default on the primary monitor every time.
        // NOT guarded by #if !UNITY_EDITOR: ConfigureHost must run in every build flavour,
        // otherwise the logical pet rectangle stays unconfigured and drag/zoom silently no-op.
        // (ConfigureHost itself branches on Application.isEditor for the native window step.)
        var windowCtrl = PetWindowBootstrap.Controller;
        if (windowCtrl == null) windowCtrl = FindObjectOfType<Kirurobo.UniWindowController>();
        PetWindowBootstrap.RestoreGeometry(windowCtrl, config);
        // Sign-in auto-start stays hidden in the tray; the tray menu's 显示桌宠 shows the pet.
        if (PetLaunchArgs.SilentStart)
        {
            PetVisibility.SetVisible(false);
            PetSplashHost.StopSilentGuard();
            Debug.Log("[PetHUD] silent start -> hidden in tray (visible=" + PetVisibility.IsVisible + ")");
        }

        var animCtrl = FindObjectOfType<AvatarAnimatorController>();
        if (animCtrl != null)
        {
            if (config.windowWidth > 0)
                animCtrl.IDLE_SWITCH_TIME = Mathf.Max(4f, animCtrl.IDLE_SWITCH_TIME);
            animCtrl.SetIdleLibrary(config.motionLibrary);
        }

        if (PetLaunchArgs.Has("-selftest-ui"))
        {
            StartCoroutine(SelfTestUi());
        }
        if (PetLaunchArgs.Has("-selftest-ragdoll"))
        {
            StartCoroutine(SelfTestRagdoll());
        }
        else
        {
            // Diagnostic only: opens the settings card so an external screenshot can check
            // that the window clip follows a card that is taller than the character.
            if (PetLaunchArgs.Has("-showpanel")) StartCoroutine(DiagShowPanel());
            // Diagnostic only: zooms the pet (the case where rounded corners used to look
            // like a block staircase) and then opens the card.
            if (PetLaunchArgs.Has("-zoompanel")) StartCoroutine(DiagZoomPanel());
        }
    }

    private IEnumerator DiagZoomPanel()
    {
        yield return new WaitForSeconds(2.5f);
        if (zoom != null) zoom.SetScale(1.7f);
        yield return new WaitForSeconds(0.4f);
        settingsPanel.Show(true);
        Debug.Log("[Diag] zoomed panel shown: pet=" + (layout != null ? layout.PetSize.ToString() : "?") +
                  " canvasScale=" + (layout != null && layout.canvas != null ? layout.canvas.scaleFactor.ToString("0.00") : "?") +
                  " density=" + PetUIFactory.Density.ToString("0.00"));
    }

    private IEnumerator DiagShowPanel()
    {
        yield return new WaitForSeconds(2.5f);
        settingsPanel.Show(true);
        Debug.Log("[Diag] settings panel shown for screenshot");
        yield return new WaitForSeconds(3f);
        Debug.Log("[Diag] panel still visible=" + settingsPanel.IsVisible +
                  " expanded=" + (layout != null && layout.IsExpanded));
    }

    /// <summary>
    /// P0 drag-ragdoll check: run with `StarryDeskPet.exe -selftest-ragdoll`. Grabs the chest
    /// through the same hit test the drag handle uses, drags the cursor target ~120 px sideways
    /// for 0.7 s, releases, then logs whether the Animator came back in Idle with no ragdoll
    /// components left behind.
    /// </summary>
    /// <summary>Airborne/dangle diagnostic: limb offsets from the hips in ruler units.</summary>
    private static string RagdollPoseDiag(Animator rig, string tag)
    {
        var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        var head = rig.GetBoneTransform(HumanBodyBones.Head);
        if (hips == null || head == null) return tag + "=null";
        float r = Mathf.Max(0.05f, Vector3.Distance(head.position, hips.position));
        Vector3 lf = rig.GetBoneTransform(HumanBodyBones.LeftFoot).position - hips.position;
        Vector3 rf = rig.GetBoneTransform(HumanBodyBones.RightFoot).position - hips.position;
        Vector3 lh = rig.GetBoneTransform(HumanBodyBones.LeftHand).position - hips.position;
        Vector3 rh = rig.GetBoneTransform(HumanBodyBones.RightHand).position - hips.position;
        var lfoot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
        var lknee = rig.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        return tag + " footL=(" + (lf.x / r).ToString("0.00") + "," + (lf.y / r).ToString("0.00") + ")" +
               " footR=(" + (rf.x / r).ToString("0.00") + "," + (rf.y / r).ToString("0.00") + ")" +
               " handL=(" + (lh.x / r).ToString("0.00") + "," + (lh.y / r).ToString("0.00") + ")" +
               " handR=(" + (rh.x / r).ToString("0.00") + "," + (rh.y / r).ToString("0.00") + ")" +
               " r=" + r.ToString("0.000") + " hipFoot=" + Vector3.Distance(hips.position, lfoot.position).ToString("0.000") +
               " kneeFoot=" + Vector3.Distance(lknee.position, lfoot.position).ToString("0.000") +
               " hipHead=" + Vector3.Distance(hips.position, head.position).ToString("0.000");
    }

    private IEnumerator SelfTestRagdoll()
    {
        yield return new WaitForSeconds(1.5f);
        Animator rigS = GetPetAnimator();
        Camera camS = Camera.main != null ? Camera.main : FindObjectOfType<Camera>();
        var layoutS = PetWindowLayout.Instance;
        Debug.Log("[SelfTestRagdoll] start rig=" + (rigS != null ? rigS.name : "null") +
                  " humanoid=" + (rigS != null && rigS.isHuman) + " cam=" + (camS != null) +
                  " enabled=" + PetRagdollSettings.Enabled + " layout=" + (layoutS != null));
        if (rigS == null || camS == null || layoutS == null || !rigS.isHuman)
        {
            Debug.LogWarning("[SelfTestRagdoll] skipped: missing rig/camera/layout");
            yield break;
        }
        // Deterministic standing baseline: the playlist contains seated/crouched clips, so
        // every run used to start from a random pose. Pick an idle clip whose legs are straight
        // and below the hips, so drag tests always start from a normal standing idle.
        var idleAcS = rigS.GetComponent<AvatarAnimatorController>();
        if (idleAcS != null)
        {
            // Drive the idle rotation quickly until a clip whose legs stand straight is on
            // screen, then freeze it. Some playlist clips are seated/crouched, which used to
            // make every test run start from a different (sometimes folded) pose.
            idleAcS.IDLE_SWITCH_TIME = 0.16f;
            idleAcS.IDLE_TRANSITION_TIME = 0.06f;
            idleAcS.autoIdleSwitch = true;
            string pickedIdle = "";
            for (int attempt = 0; attempt < 80; attempt++)
            {
                yield return new WaitForSeconds(0.22f);
                var hB = rigS.GetBoneTransform(HumanBodyBones.Hips);
                var lfB = rigS.GetBoneTransform(HumanBodyBones.LeftFoot);
                var rfB = rigS.GetBoneTransform(HumanBodyBones.RightFoot);
                var hdB = rigS.GetBoneTransform(HumanBodyBones.Head);
                if (hB == null || lfB == null || rfB == null || hdB == null) continue;
                float rr = Mathf.Max(0.05f, Vector3.Distance(hdB.position, hB.position));
                float belowL = (hB.position.y - lfB.position.y) / rr;
                float belowR = (hB.position.y - rfB.position.y) / rr;
                float upDot = Vector3.Dot((hdB.position - hB.position).normalized, Vector3.up);
                bool standing = belowL > 1.25f && belowR > 1.25f && upDot > 0.85f;
                if (standing)
                {
                    pickedIdle = "attempt" + attempt + " belowL=" + belowL.ToString("0.00") +
                                 " belowR=" + belowR.ToString("0.00") + " up=" + upDot.ToString("0.00");
                    break;
                }
            }
            idleAcS.autoIdleSwitch = false;
            Debug.Log("[SelfTestRagdoll] standing idle " + (pickedIdle.Length > 0 ? pickedIdle : "not found") +
                      " state=" + rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle"));
            yield return new WaitForSeconds(0.25f);
        }
        Transform chestS = rigS.GetBoneTransform(HumanBodyBones.Chest);
        if (chestS == null) chestS = rigS.GetBoneTransform(HumanBodyBones.Spine);
        if (chestS == null)
        {
            Debug.LogWarning("[SelfTestRagdoll] skipped: no chest bone");
            yield break;
        }
        Vector3 spS = camS.WorldToScreenPoint(chestS.position);
        Vector2 cursorS = new Vector2(spS.x, spS.y);
        PetBodyPart partS;
        Transform boneS;
        Vector3 worldS;
        bool hitS = PetHitTest.TryHitPart(camS, rigS, cursorS, out partS, out boneS, out worldS);
        Debug.Log("[SelfTestRagdoll] hit=" + hitS + " part=" + PetBodyPartUtil.AsciiName(partS) +
                  " bone=" + (boneS != null ? boneS.name : "null"));
        if (!hitS) yield break;

        var ctrlS = PetRagdollController.Ensure(rigS);
        string errS = "";
        bool beganS = ctrlS.Begin(rigS, camS, layoutS, partS, boneS, worldS, cursorS, out errS);
        Debug.Log("[SelfTestRagdoll] begin=" + beganS + " err=" + errS + " animatorEnabled=" + rigS.enabled);
        if (!beganS) yield break;

        Vector2 originS0 = layoutS.PetOrigin;
        Vector2 hostS0 = layoutS.HostPosition;
        var diagHips = rigS.GetBoneTransform(HumanBodyBones.Hips);
        var diagHead = rigS.GetBoneTransform(HumanBodyBones.Head);
        var diagLFoot = rigS.GetBoneTransform(HumanBodyBones.LeftFoot);
        var diagRFoot = rigS.GetBoneTransform(HumanBodyBones.RightFoot);
        var diagLHand = rigS.GetBoneTransform(HumanBodyBones.LeftHand);
        float minFootLY = 999f, maxFootLY = -999f, minHandLY = 999f, maxHandLY = -999f;
        float swingMinS = 999f, swingMaxS = -999f;
        Quaternion hipsRot0S = diagHips != null ? diagHips.rotation : Quaternion.identity;
        var diagChestS = rigS.GetBoneTransform(HumanBodyBones.Chest);
        var diagHeadS = rigS.GetBoneTransform(HumanBodyBones.Head);
        Vector3 torsoUp0S = diagChestS != null && diagHips != null
            ? (diagChestS.position - diagHips.position).normalized : Vector3.up;
        Quaternion chestRot0S = diagChestS != null ? diagChestS.rotation : Quaternion.identity;
        Quaternion headRot0S = diagHeadS != null ? diagHeadS.rotation : Quaternion.identity;
        float maxTorsoBendS = 0f, maxChestRotS = 0f, maxHeadRotS = 0f;
        float maxTiltS = 0f, maxAngVelS = 0f, maxLinVelS = 0f, maxTiltAtS = 0f;
        float maxHipsFromRootS = 0f, maxDesiredAngleS = 0f, maxGrabAccelS = 0f;
        float maxLookYawS = 0f, maxLookPitchS = 0f, maxKneeS = 0f, maxLeanS = 0f;
        string poseStartS = RagdollPoseDiag(rigS, "start");
        float tS = 0f, durS = 1.25f, worstErrS = 0f, maxWalkS = 0f;
        string poseGroundS = "", poseAirS = "";
        while (tS < durS)
        {
            tS += Time.deltaTime;
            Vector2 offS;
            if (tS < 0.7f)
                offS = new Vector2(120f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(tS / 0.7f)), 0f);
            else
                offS = new Vector2(120f, 90f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((tS - 0.7f) / 0.55f)));
            // Closed-loop cursor: the OS cursor moves by offS on the DESKTOP; its window-local
            // screen position therefore moves opposite to the host window travel.
            Vector2 hostDeltaS = layoutS.HostPosition - hostS0;
            Vector2 screenNow = cursorS + offS - new Vector2(hostDeltaS.x, -hostDeltaS.y);
            ctrlS.Tick(screenNow);
            worstErrS = Mathf.Max(worstErrS, ctrlS.LastGrabError);
            maxWalkS = Mathf.Max(maxWalkS, ctrlS.WalkBlend);
            if (tS < 0.68f && diagHips != null && diagHead != null && diagLFoot != null && diagRFoot != null)
            {
                float rrS = Mathf.Max(0.05f, Vector3.Distance(diagHead.position, diagHips.position));
                float spreadS = (diagLFoot.position.x - diagRFoot.position.x) / rrS;
                swingMinS = Mathf.Min(swingMinS, spreadS);
                swingMaxS = Mathf.Max(swingMaxS, spreadS);
            }
            if (poseGroundS.Length == 0 && tS >= 0.62f) poseGroundS = RagdollPoseDiag(rigS, "ground");
            if (poseAirS.Length == 0 && tS >= 1.18f) poseAirS = RagdollPoseDiag(rigS, "air");
            if (diagHips != null && diagLFoot != null)
            {
                float fyS = diagLFoot.position.y - diagHips.position.y;
                if (fyS < minFootLY) minFootLY = fyS;
                if (fyS > maxFootLY) maxFootLY = fyS;
            }
            if (diagHips != null && diagLHand != null)
            {
                float hyS = diagLHand.position.y - diagHips.position.y;
                if (hyS < minHandLY) minHandLY = hyS;
                if (hyS > maxHandLY) maxHandLY = hyS;
            }
            if (diagHips != null)
            {
                float tiltNowS = Quaternion.Angle(hipsRot0S, diagHips.rotation);
                if (tiltNowS > maxTiltS) { maxTiltS = tiltNowS; maxTiltAtS = tS; }
                var hrbS = diagHips.GetComponent<Rigidbody>();
                if (hrbS != null)
                {
                    maxAngVelS = Mathf.Max(maxAngVelS, hrbS.angularVelocity.magnitude);
                    maxLinVelS = Mathf.Max(maxLinVelS, hrbS.velocity.magnitude);
                }
            }
            if (diagHead != null && diagHips != null && diagChestS != null)
                maxTorsoBendS = Mathf.Max(maxTorsoBendS, Vector3.Angle(torsoUp0S, diagChestS.position - diagHips.position));
            if (diagChestS != null)
                maxChestRotS = Mathf.Max(maxChestRotS, Quaternion.Angle(chestRot0S, diagChestS.rotation));
            if (diagHeadS != null)
            {
                // Head transform carries the visual gaze turn between physics steps; measure
                // the physics pose from its Rigidbody so headRot reflects real torso lean only.
                var hrS = diagHeadS.GetComponent<Rigidbody>();
                Quaternion headNowS = hrS != null ? hrS.rotation : diagHeadS.rotation;
                maxHeadRotS = Mathf.Max(maxHeadRotS, Quaternion.Angle(headRot0S, headNowS));
            }
            maxHipsFromRootS = Mathf.Max(maxHipsFromRootS, ctrlS.HipsTiltFromRoot);
            maxDesiredAngleS = Mathf.Max(maxDesiredAngleS, ctrlS.DesiredHipsAngle);
            maxGrabAccelS = Mathf.Max(maxGrabAccelS, ctrlS.GrabSpringAccel);
            maxLookYawS = Mathf.Max(maxLookYawS, Mathf.Abs(ctrlS.LookYawDeg));
            maxLookPitchS = Mathf.Max(maxLookPitchS, Mathf.Abs(ctrlS.LookPitchDeg));
            maxKneeS = Mathf.Max(maxKneeS, ctrlS.KneeBendDeg);
            maxLeanS = Mathf.Max(maxLeanS, Mathf.Abs(ctrlS.LeanRollDeg));
            yield return null;
        }
        Debug.Log("[SelfTestRagdoll] pose " + poseStartS + " | " + poseGroundS + " | " + poseAirS +
                  " | footSpread " + swingMinS.ToString("0.00") + ".." + swingMaxS.ToString("0.00"));
        Vector2 originS1 = layoutS.PetOrigin;
        string statusS = PetRagdollController.LastStatus;
        Debug.Log("[SelfTestRagdoll] torsoS " + ctrlS.DiagnoseTorso());
        ctrlS.End();
        bool recoverStartS = ctrlS.Recovering;
        yield return new WaitForSecondsRealtime(Mathf.Max(0.1f, PetRagdollSettings.RecoverTime) + 0.15f);
        int leftoversS = rigS.GetComponentsInChildren<Rigidbody>(true).Length;
        bool idleS = rigS.enabled && rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle");
        var acS = rigS.GetComponent<AvatarAnimatorController>();
        Debug.Log("[SelfTestRagdoll] end animatorEnabled=" + rigS.enabled + " stateIdle=" + idleS +
                  " originDelta=" + (originS1 - originS0).ToString("0.0") +
                  " worstGrabError=" + worstErrS.ToString("0.000") + "m" +
                  " maxWalk=" + maxWalkS.ToString("0.00") +
                  " recoverStart=" + recoverStartS +
                  " recovering=" + ctrlS.Recovering +
                  " leftovers=" + leftoversS +
                  " controllerDragging=" + (acS != null && acS.isDragging) +
                  " maxTilt=" + maxTiltS.ToString("0.0") + "@" + maxTiltAtS.ToString("0.00") + "s" +
                  " maxAngVel=" + maxAngVelS.ToString("0.0") +
                  " maxLinVel=" + maxLinVelS.ToString("0.0") +
                  " torsoBend=" + maxTorsoBendS.ToString("0.0") +
                  " chestRot=" + maxChestRotS.ToString("0.0") +
                  " headRot=" + maxHeadRotS.ToString("0.0") +
                  " hipsFromRoot=" + maxHipsFromRootS.ToString("0.0") +
                  " desiredAngle=" + maxDesiredAngleS.ToString("0.0") +
                  " maxGrabAccel=" + maxGrabAccelS.ToString("0.0") +
                  " lookYaw=" + maxLookYawS.ToString("0.0") +
                  " lookPitch=" + maxLookPitchS.ToString("0.0") +
                  " kneeBend=" + maxKneeS.ToString("0.0") +
                  " lean=" + maxLeanS.ToString("0.0") +
                  " footLift=" + Mathf.Max(0f, maxFootLY - minFootLY).ToString("0.000") +
                  " handLift=" + Mathf.Max(0f, maxHandLY - minHandLY).ToString("0.000") +
                  " walkSpeed=" + ctrlS.WalkSpeedNorm.ToString("0.00") +
                  " gaitAmp=" + ctrlS.WalkAmpDeg.ToString("0.0") +
                  " thigh=" + ctrlS.ThighSwingMinDeg.ToString("0.0") + ".." + ctrlS.ThighSwingMaxDeg.ToString("0.0") +
                  " status=" + statusS);

        // Scenario 2: drag by the left hand horizontally (the thrash case).
        yield return new WaitForSeconds(0.5f);
        Transform handS = rigS.GetBoneTransform(HumanBodyBones.LeftHand);
        if (handS != null)
        {
            Vector3 hsp = camS.WorldToScreenPoint(handS.position);
            Vector2 hcur = new Vector2(hsp.x, hsp.y);
            PetBodyPart hpart; Transform hbone; Vector3 hworld;
            if (PetHitTest.TryHitPart(camS, rigS, hcur, out hpart, out hbone, out hworld))
            {
                string herr = "";
                bool hbegan = ctrlS.Begin(rigS, camS, layoutS, hpart, hbone, hworld, hcur, out herr);
                Debug.Log("[SelfTestRagdoll] handhit part=" + PetBodyPartUtil.AsciiName(hpart) + " bone=" +
                          (hbone != null ? hbone.name : "null") + " begin=" + hbegan + " err=" + herr);
                if (hbegan)
                {
                    Vector2 hhost0 = layoutS.HostPosition;
                    Debug.Log("[SelfTestRagdoll] handpose " + RagdollPoseDiag(rigS, "hstart"));
                    var hHips = rigS.GetBoneTransform(HumanBodyBones.Hips);
                    Quaternion hRot0 = hHips.rotation;
                    var hHeadT = rigS.GetBoneTransform(HumanBodyBones.Head);
                    var hChestT = rigS.GetBoneTransform(HumanBodyBones.Chest);
                    Vector3 hTorso0 = hChestT != null ? (hChestT.position - hHips.position).normalized : Vector3.up;
                    Quaternion hChest0 = hChestT != null ? hChestT.rotation : Quaternion.identity;
                    Quaternion hHead0 = hHeadT != null ? hHeadT.rotation : Quaternion.identity;
                    float hT = 0f, hDur = 0.75f, hWorst = 0f, hTilt = 0f, hAng = 0f, hLin = 0f;
                    float hTorsoBend = 0f, hChestRot = 0f, hHeadRot = 0f;
                    float hLookYaw = 0f, hLookPitch = 0f, hKnee = 0f;
                    while (hT < hDur)
                    {
                        hT += Time.deltaTime;
                        Vector2 hoff = new Vector2(100f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(hT / 0.6f)), 0f);
                        Vector2 hhostD = layoutS.HostPosition - hhost0;
                        Vector2 hscreen = hcur + hoff - new Vector2(hhostD.x, -hhostD.y);
                        ctrlS.Tick(hscreen);
                        hWorst = Mathf.Max(hWorst, ctrlS.LastGrabError);
                        if (hHips != null)
                        {
                            hTilt = Mathf.Max(hTilt, Quaternion.Angle(hRot0, hHips.rotation));
                            var hrb = hHips.GetComponent<Rigidbody>();
                            if (hrb != null)
                            {
                                hAng = Mathf.Max(hAng, hrb.angularVelocity.magnitude);
                                hLin = Mathf.Max(hLin, hrb.velocity.magnitude);
                            }
                        }
                        if (hChestT != null && hHips != null)
                            hTorsoBend = Mathf.Max(hTorsoBend, Vector3.Angle(hTorso0, hChestT.position - hHips.position));
                        if (hChestT != null)
                            hChestRot = Mathf.Max(hChestRot, Quaternion.Angle(hChest0, hChestT.rotation));
                        if (hHeadT != null)
                        {
                            var hhr = hHeadT.GetComponent<Rigidbody>();
                            Quaternion hNow = hhr != null ? hhr.rotation : hHeadT.rotation;
                            hHeadRot = Mathf.Max(hHeadRot, Quaternion.Angle(hHead0, hNow));
                        }
                        hLookYaw = Mathf.Max(hLookYaw, Mathf.Abs(ctrlS.LookYawDeg));
                        hLookPitch = Mathf.Max(hLookPitch, Mathf.Abs(ctrlS.LookPitchDeg));
                        hKnee = Mathf.Max(hKnee, ctrlS.KneeBendDeg);
                        yield return null;
                    }
                    string hpose = RagdollPoseDiag(rigS, "handend");
                    Debug.Log("[SelfTestRagdoll] torsoH " + ctrlS.DiagnoseTorso());
                    ctrlS.End();
                    bool hRecoverStart = ctrlS.Recovering;
                    yield return new WaitForSecondsRealtime(Mathf.Max(0.1f, PetRagdollSettings.RecoverTime) + 0.15f);
                    Debug.Log("[SelfTestRagdoll] hand err=" + hWorst.ToString("0.000") + "m tilt=" +
                              hTilt.ToString("0.0") + " maxAngVel=" + hAng.ToString("0.0") +
                              " maxLinVel=" + hLin.ToString("0.0") +
                              " torsoBend=" + hTorsoBend.ToString("0.0") +
                              " chestRot=" + hChestRot.ToString("0.0") +
                              " headRot=" + hHeadRot.ToString("0.0") +
                              " lookYaw=" + hLookYaw.ToString("0.0") +
                              " lookPitch=" + hLookPitch.ToString("0.0") +
                              " kneeBend=" + hKnee.ToString("0.0") + " pose=" + hpose +
                              " recoverStart=" + hRecoverStart + " recovering=" + ctrlS.Recovering +
                              " animatorEnabled=" + rigS.enabled + " stateIdle=" +
                              rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle") + " leftovers=" +
                              rigS.GetComponentsInChildren<Rigidbody>(true).Length);
                }
            }
        }
        // Scenario 3: drag by the left foot (foot/hand drags used to pitch the head back).
        yield return new WaitForSeconds(0.5f);
        Transform footS = rigS.GetBoneTransform(HumanBodyBones.LeftFoot);
        if (footS != null)
        {
            Vector3 fsp = camS.WorldToScreenPoint(footS.position);
            Vector2 fcur = new Vector2(fsp.x, fsp.y);
            PetBodyPart fpart; Transform fbone; Vector3 fworld;
            if (PetHitTest.TryHitPart(camS, rigS, fcur, out fpart, out fbone, out fworld))
            {
                string ferr = "";
                bool fbegan = ctrlS.Begin(rigS, camS, layoutS, fpart, fbone, fworld, fcur, out ferr);
                Debug.Log("[SelfTestRagdoll] foothit part=" + PetBodyPartUtil.AsciiName(fpart) + " bone=" +
                          (fbone != null ? fbone.name : "null") + " begin=" + fbegan + " err=" + ferr);
                if (fbegan)
                {
                    Vector2 fhost0 = layoutS.HostPosition;
                    Debug.Log("[SelfTestRagdoll] footpose " + RagdollPoseDiag(rigS, "fstart"));
                    var fHips = rigS.GetBoneTransform(HumanBodyBones.Hips);
                    var fHead = rigS.GetBoneTransform(HumanBodyBones.Head);
                    var fChest = rigS.GetBoneTransform(HumanBodyBones.Chest);
                    Quaternion fRot0 = fHips.rotation;
                    Vector3 fTorso0 = fChest != null ? (fChest.position - fHips.position).normalized : Vector3.up;
                    Quaternion fChest0 = fChest != null ? fChest.rotation : Quaternion.identity;
                    Quaternion fHead0 = fHead != null ? fHead.rotation : Quaternion.identity;
                    float fT = 0f, fDur = 1.1f, fWorst = 0f, fTilt = 0f, fAng = 0f, fLin = 0f;
                    float fTorsoBend = 0f, fChestRot = 0f, fHeadRot = 0f;
                    float fLookYaw = 0f, fLookPitch = 0f, fKneeBend = 0f, fKneeActual = 0f;
                    float fHipFlex = 0f, fKneeFlexSigned = 0f;
                    var fUpper = rigS.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                    var fLower = rigS.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                    Quaternion fLowerRel0 = fUpper != null && fLower != null
                        ? Quaternion.Inverse(fUpper.rotation) * fLower.rotation : Quaternion.identity;
                    while (fT < fDur)
                    {
                        fT += Time.deltaTime;
                        Vector2 foff;
                        if (fT < 0.6f)
                            foff = new Vector2(100f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fT / 0.6f)), 0f);
                        else
                            foff = new Vector2(100f, 110f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((fT - 0.6f) / 0.5f)));
                        Vector2 fhostD = layoutS.HostPosition - fhost0;
                        Vector2 fscreen = fcur + foff - new Vector2(fhostD.x, -fhostD.y);
                        ctrlS.Tick(fscreen);
                        fWorst = Mathf.Max(fWorst, ctrlS.LastGrabError);
                        if (fHips != null)
                        {
                            fTilt = Mathf.Max(fTilt, Quaternion.Angle(fRot0, fHips.rotation));
                            var frb = fHips.GetComponent<Rigidbody>();
                            if (frb != null)
                            {
                                fAng = Mathf.Max(fAng, frb.angularVelocity.magnitude);
                                fLin = Mathf.Max(fLin, frb.velocity.magnitude);
                            }
                        }
                        if (fChest != null && fHips != null)
                            fTorsoBend = Mathf.Max(fTorsoBend, Vector3.Angle(fTorso0, fChest.position - fHips.position));
                        if (fChest != null)
                            fChestRot = Mathf.Max(fChestRot, Quaternion.Angle(fChest0, fChest.rotation));
                        if (fHead != null)
                        {
                            var fhr = fHead.GetComponent<Rigidbody>();
                            Quaternion fNow = fhr != null ? fhr.rotation : fHead.rotation;
                            fHeadRot = Mathf.Max(fHeadRot, Quaternion.Angle(fHead0, fNow));
                        }
                        fLookYaw = Mathf.Max(fLookYaw, Mathf.Abs(ctrlS.LookYawDeg));
                        fLookPitch = Mathf.Max(fLookPitch, Mathf.Abs(ctrlS.LookPitchDeg));
                        fKneeBend = Mathf.Max(fKneeBend, ctrlS.KneeBendDeg);
                        fHipFlex = Mathf.Max(fHipFlex, ctrlS.LegHipFlexDeg);
                        fKneeFlexSigned = Mathf.Max(fKneeFlexSigned, ctrlS.LegKneeFlexDeg);
                        if (fUpper != null && fLower != null)
                        {
                            Quaternion rel = Quaternion.Inverse(fUpper.rotation) * fLower.rotation;
                            fKneeActual = Mathf.Max(fKneeActual, Quaternion.Angle(fLowerRel0, rel));
                        }
                        yield return null;
                    }
                    string fpose = RagdollPoseDiag(rigS, "footend");
                    Debug.Log("[SelfTestRagdoll] torsoF " + ctrlS.DiagnoseTorso());
                    Debug.Log("[SelfTestRagdoll] legF " + ctrlS.DiagnoseLeg(0));
                    Debug.Log("[SelfTestRagdoll] gazeF " + ctrlS.DiagnoseGaze());
                    ctrlS.End();
                    bool fRecoverStart = ctrlS.Recovering;
                    yield return new WaitForSecondsRealtime(Mathf.Max(0.1f, PetRagdollSettings.RecoverTime) + 0.15f);
                    Debug.Log("[SelfTestRagdoll] foot err=" + fWorst.ToString("0.000") + "m tilt=" +
                              fTilt.ToString("0.0") + " maxAngVel=" + fAng.ToString("0.0") +
                              " maxLinVel=" + fLin.ToString("0.0") +
                              " torsoBend=" + fTorsoBend.ToString("0.0") +
                              " chestRot=" + fChestRot.ToString("0.0") +
                              " headRot=" + fHeadRot.ToString("0.0") +
                              " lookYaw=" + fLookYaw.ToString("0.0") +
                              " lookPitch=" + fLookPitch.ToString("0.0") +
                              " kneeBend=" + fKneeBend.ToString("0.0") +
                              " kneeActual=" + fKneeActual.ToString("0.0") +
                              " hipFlex=" + fHipFlex.ToString("0.0") +
                              " kneeFlex=" + fKneeFlexSigned.ToString("0.0") + " pose=" + fpose +
                              " recoverStart=" + fRecoverStart + " recovering=" + ctrlS.Recovering +
                              " animatorEnabled=" + rigS.enabled + " stateIdle=" +
                              rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle") + " leftovers=" +
                              rigS.GetComponentsInChildren<Rigidbody>(true).Length);
                }
            }
        }
        // Scenario 4: lift by the LEFT HAND straight up. The grabbed point must stay under the
        // cursor (small grab error), the arm must swing overhead and the body must hang below
        // the held hand.
        yield return new WaitForSeconds(0.5f);
        Transform upHand = rigS.GetBoneTransform(HumanBodyBones.LeftHand);
        Transform upUa = rigS.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform upHips = rigS.GetBoneTransform(HumanBodyBones.Hips);
        if (upHand != null && upUa != null && upHips != null)
        {
            Vector3 usp = camS.WorldToScreenPoint(upHand.position);
            Vector2 ucur = new Vector2(usp.x, usp.y);
            PetBodyPart apart; Transform abone; Vector3 aworld;
            if (PetHitTest.TryHitPart(camS, rigS, ucur, out apart, out abone, out aworld))
            {
                string aerr = "";
                bool abegan = ctrlS.Begin(rigS, camS, layoutS, apart, abone, aworld, ucur, out aerr);
                Debug.Log("[SelfTestRagdoll] armhit part=" + PetBodyPartUtil.AsciiName(apart) + " bone=" +
                          (abone != null ? abone.name : "null") + " begin=" + abegan + " err=" + aerr);
                if (abegan)
                {
                    Vector2 ahost0 = layoutS.HostPosition;
                    float pxToWorld = 2f * camS.orthographicSize / Mathf.Max(1, camS.pixelHeight);
                    Vector3 camUpA = camS.transform.up;
                    Vector3 camRightA = camS.transform.right;
                    float baseElev = Vector3.Angle(upHand.position - upUa.position, camUpA);
                    // Horizontal hand offset from the shoulder on the screen (+ = screen right).
                    // A left arm raised on its own side must keep this offset on the same side as
                    // at rest (never crossing the shoulder line / the head to the other side).
                    float baseSideDx = Vector3.Dot(upHand.position - upUa.position, camRightA) / pxToWorld;
                    float minSideDx = baseSideDx;
                    float baseArmAng = Mathf.Atan2(Vector3.Dot(upHand.position - upUa.position, camRightA),
                        -Vector3.Dot(upHand.position - upUa.position, camUpA)) * Mathf.Rad2Deg;
                    float lastArmAng = baseArmAng;
                    float baseHang = Vector3.Dot(upHand.position - upHips.position, camUpA) / pxToWorld;
                    float aT = 0f, aDur = 1.2f, aWorstPx = 0f, aMaxAim = 0f, aMinElev = 999f, aHang = -999f;
                    float aTilt = 0f;
                    Quaternion aHips0 = upHips.rotation;
                    while (aT < aDur)
                    {
                        aT += Time.deltaTime;
                        Vector2 aoff;
                        if (aT < 0.75f)
                            aoff = new Vector2(0f, 150f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(aT / 0.65f)));
                        else
                            aoff = new Vector2(0f, 150f);
                        Vector2 ahostD = layoutS.HostPosition - ahost0;
                        Vector2 ascreen = ucur + aoff - new Vector2(ahostD.x, -ahostD.y);
                        ctrlS.Tick(ascreen);
                        aWorstPx = Mathf.Max(aWorstPx, ctrlS.LastGrabError / Mathf.Max(1e-6f, pxToWorld));
                        aMaxAim = Mathf.Max(aMaxAim, Mathf.Abs(ctrlS.ArmAimDeltaDeg));
                        aTilt = Mathf.Max(aTilt, Quaternion.Angle(aHips0, upHips.rotation));
                        float elev = Vector3.Angle(upHand.position - upUa.position, camUpA);
                        if (elev < aMinElev) aMinElev = elev;
                        float sideDx = Vector3.Dot(upHand.position - upUa.position, camRightA) / pxToWorld;
                        if (sideDx < minSideDx) minSideDx = sideDx;
                        lastArmAng = Mathf.Atan2(Vector3.Dot(upHand.position - upUa.position, camRightA),
                            -Vector3.Dot(upHand.position - upUa.position, camUpA)) * Mathf.Rad2Deg;
                        float hang = Vector3.Dot(upHand.position - upHips.position, camUpA) / pxToWorld;
                        if (hang > aHang) aHang = hang;
                        yield return null;
                    }
                    ctrlS.End();
                    yield return new WaitForSecondsRealtime(Mathf.Max(0.1f, PetRagdollSettings.RecoverTime) + 0.15f);
                    Debug.Log("[SelfTestRagdoll] armup worstGrabErr=" + aWorstPx.ToString("0.0") + "px" +
                              " maxAimDelta=" + aMaxAim.ToString("0.0") + "deg" +
                              " elev=" + baseElev.ToString("0.0") + "->" + aMinElev.ToString("0.0") + "deg" +
                              " handAboveHips=" + baseHang.ToString("0") + "->" + aHang.ToString("0") + "px" +
                              " armSideDx=" + baseSideDx.ToString("0") + "->min" + minSideDx.ToString("0") + "px" +
                              " armAbsAng=" + baseArmAng.ToString("0") + "->" + lastArmAng.ToString("0") + "deg" +
                              " hipTilt=" + aTilt.ToString("0.0") + "deg" +
                              " animatorEnabled=" + rigS.enabled + " stateIdle=" +
                              rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle") + " leftovers=" +
                              rigS.GetComponentsInChildren<Rigidbody>(true).Length);
                }
            }
        }
        // Scenario 5: fast shake drag (large per-frame cursor jumps, direction reversals). The
        // grabbed point must stay locked to the pointer and the controller must keep running
        // (no instability abort / frozen pose) at any cursor speed, then return to Idle.
        yield return new WaitForSeconds(0.4f);
        Transform shHand = rigS.GetBoneTransform(HumanBodyBones.LeftHand);
        if (shHand != null && upHips != null)
        {
            Vector3 ssp = camS.WorldToScreenPoint(shHand.position);
            Vector2 scurBase = new Vector2(ssp.x, ssp.y);
            PetBodyPart shPart; Transform shBone; Vector3 shWorld;
            if (PetHitTest.TryHitPart(camS, rigS, scurBase, out shPart, out shBone, out shWorld))
            {
                string shErr = "";
                bool shBegan = ctrlS.Begin(rigS, camS, layoutS, shPart, shBone, shWorld, scurBase, out shErr);
                if (shBegan)
                {
                    Vector2 shost0 = layoutS.HostPosition;
                    float spxToWorld = 2f * camS.orthographicSize / Mathf.Max(1, camS.pixelHeight);
                    float shT = 0f, shDur = 1.2f, shWorst = 0f, shMaxHipDx = 0f;
                    bool shAborted = false;
                    while (shT < shDur)
                    {
                        shT += Time.deltaTime;
                        Vector2 shOff = new Vector2(150f * Mathf.Sin(shT * 31f),
                                                    95f * Mathf.Sin(shT * 17f + 0.7f));
                        Vector2 shostD = layoutS.HostPosition - shost0;
                        Vector2 sscreen = scurBase + shOff - new Vector2(shostD.x, -shostD.y);
                        ctrlS.Tick(sscreen);
                        if (!ctrlS.IsActive) { shAborted = true; break; }
                        shWorst = Mathf.Max(shWorst, ctrlS.LastGrabError);
                        shMaxHipDx = Mathf.Max(shMaxHipDx,
                            Vector3.Distance(upHips.position, shHand.position) / Mathf.Max(1e-6f, spxToWorld));
                        yield return null;
                    }
                    if (ctrlS.IsActive) ctrlS.End();
                    yield return new WaitForSecondsRealtime(Mathf.Max(0.1f, PetRagdollSettings.RecoverTime) + 0.15f);
                    Debug.Log("[SelfTestRagdoll] shake worstGrabErr=" + (shWorst / Mathf.Max(1e-6f, spxToWorld)).ToString("0.0") + "px" +
                              " aborted=" + shAborted +
                              " maxHandHipDist=" + shMaxHipDx.ToString("0") + "px" +
                              " animatorEnabled=" + rigS.enabled + " stateIdle=" +
                              rigS.GetCurrentAnimatorStateInfo(0).IsName("Idle") + " leftovers=" +
                              rigS.GetComponentsInChildren<Rigidbody>(true).Length);
                }
            }
        }
        yield return new WaitForSeconds(0.2f);
        Application.Quit(0);
    }

    /// <summary>
    /// Headless-ish UI check: sends a message, screenshots the chat panel and the
    /// settings panel, then quits. Run with `StarryDeskPet.exe -selftest-ui`.
    /// </summary>
    private IEnumerator SelfTestUi()
    {
        // Logged before anything is overridden below: the window is meant to be alpha-transparent
        // and a DXGI flip-model swapchain silently turns that into opaque black.
        var realCam = cam != null ? cam : Camera.main;
        Debug.Log("[SelfTest] transparency: transparent=" +
                  (PetWindowBootstrap.Controller != null && PetWindowBootstrap.Controller.isTransparent) +
                  " alpha=" + (PetWindowBootstrap.Controller != null ? PetWindowBootstrap.Controller.alphaValue : -1f) +
                  " type=" + (PetWindowBootstrap.Controller != null ? PetWindowBootstrap.Controller.transparentType.ToString() : "?") +
                  " hitTest=" + (PetWindowBootstrap.Controller != null ? PetWindowBootstrap.Controller.hitTestType.ToString() : "?") +
                  " clearFlags=" + (realCam != null ? realCam.clearFlags.ToString() : "?") +
                  " bg=" + (realCam != null ? realCam.backgroundColor.ToString() : "?"));

        // Opaque background so the captured PNG is readable (the real window is transparent).
        // A mid-grey tone shows how the light panels read on top of a typical wallpaper.
        foreach (var cam in FindObjectsOfType<Camera>())
        {
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.46f, 0.45f, 0.52f, 1f);
        }

        yield return new WaitForSeconds(2f);

        var canvasRt = GetComponentInChildren<Canvas>();
        Debug.Log("[SelfTest] screen=" + Screen.width + "x" + Screen.height +
                  " canvasScale=" + (canvasRt != null ? canvasRt.scaleFactor.ToString("0.00") : "?") +
                  " canvasRect=" + (canvasRt != null ? canvasRt.GetComponent<RectTransform>().rect.size.ToString() : "?"));
        Debug.Log("[SelfTest] sfx clips: " + PetAudio.VerifyAll());
        PetAudio.Click();
        PetAudio.HeadPat();
        yield return null;
        Debug.Log("[SelfTest] sfx head-pat: " + PetAudio.Describe());
        PetAudio.DragStart();
        PetAudio.Click();
        yield return null;
        Debug.Log("[SelfTest] sfx play: " + PetAudio.Describe());
        // Read after the first shots: the pool only exists once something has played.
        Debug.Log("[SelfTest] audio: " + DescribeAudio());
        Debug.Log("[SelfTest] window: screen=" + Screen.width + "x" + Screen.height +
                  " dragHandle=" + PetWindowBootstrap.DragHandleReady +
                  " topmost=" + (PetWindowBootstrap.Controller != null && PetWindowBootstrap.Controller.isTopmost) +
                  " transparent=" + (PetWindowBootstrap.Controller != null && PetWindowBootstrap.Controller.isTransparent) +
                  " controller=" + (PetWindowBootstrap.Controller != null
                      ? PetWindowBootstrap.PathOf(PetWindowBootstrap.Controller.transform) : "none"));

        if (PetPerformance.Instance != null)
            Debug.Log("[SelfTest] perf: target=" + PetPerformance.Instance.TargetFps +
                      " measured=" + PetPerformance.Instance.AverageFps.ToString("0.0") + " fps" +
                      " aa=" + QualitySettings.antiAliasing +
                      " vsync=" + QualitySettings.vSyncCount);

        // A panel opening must not touch the OS window or the camera at all. Log the deltas so
        // a regression shows up as a number instead of a "maybe I saw a jump".
        var hostWin = PetWindowBootstrap.Controller;
        Vector2 hostPosBefore = hostWin != null ? hostWin.windowPosition : Vector2.zero;
        Vector2 hostSizeBefore = hostWin != null ? hostWin.windowSize : Vector2.zero;
        Vector3 camPosBeforePanel = cam != null ? cam.transform.position : Vector3.zero;
        float orthoBeforePanel = cam != null ? cam.orthographicSize : 0f;
        chatPanel.Show(true);
        yield return null;
        Debug.Log("[SelfTest] panel transition: hostPosDelta=" +
                  (hostWin != null ? (hostWin.windowPosition - hostPosBefore).ToString("0") : "?") +
                  " hostSizeDelta=" + (hostWin != null ? (hostWin.windowSize - hostSizeBefore).ToString("0") : "?") +
                  " camDelta=" + (cam != null ? (cam.transform.position - camPosBeforePanel).ToString("0.000") : "?") +
                  " orthoDelta=" + (cam != null ? (cam.orthographicSize - orthoBeforePanel).ToString("0.000") : "?") +
                  " (expect all zero)");
        // Never hit the real endpoint from the self test: it costs a request, needs a key and
        // can stall the run for 30s. The mock reply walks the same UI path.
        chat.offlineMode = true;
        chat.Send("你好呀，用一句话夸夸我");
        float waited = 0f;
        while (chat.IsStreaming && waited < 5f)
        {
            yield return null;
            waited += Time.deltaTime;
        }
        yield return new WaitForSeconds(1f);

        // Panel host: the window must now cover the monitor, the character must stay where it
        // was on screen, and the UI must keep its pixel size (a rescale here would blow the
        // panels up to twice their size).
        if (layout != null && PetWindowBootstrap.Controller != null)
        {
            Animator hostRig = GetPetAnimator();
            Vector3 petSp = cam != null && hostRig != null
                ? cam.WorldToScreenPoint(hostRig.transform.position) : Vector3.zero;
            Debug.Log("[SelfTest] panel host: expanded=" + layout.IsExpanded +
                      " windowSize=" + PetWindowBootstrap.Controller.windowSize +
                      " clientSize=" + PetWindowBootstrap.Controller.clientSize +
                      " screen=" + Screen.width + "x" + Screen.height +
                      " canvasScale=" + (canvasRt != null ? canvasRt.scaleFactor.ToString("0.00") : "?") +
                      " ortho=" + (cam != null ? cam.orthographicSize.ToString("0.000") : "?") +
                      " petScreen=" + petSp);
        }

        // Markdown rendering: this line only proves itself visually, so it is appended right
        // before the screenshot instead of relying on whatever the mock reply happens to say.
        chatPanel.DebugAppend("**加粗文字** 与 *斜体*、`行内代码`、~~删除线~~\n- 列表项一\n- 列表项二\n# 小标题", "assistant");
        yield return new WaitForSeconds(0.5f);

        string dir = Path.Combine(Application.dataPath, "..", "Shots");
        Directory.CreateDirectory(dir);
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "chat.png"));
        yield return new WaitForSeconds(1.2f);

        // History card: it must open BESIDE the chat card (not inside it) and must not cover the
        // character. The rect numbers make a placement regression legible without the shot.
        if (historyPanel != null)
        {
            historyPanel.Show(true);
            yield return new WaitForSeconds(0.7f);
            Debug.Log("[SelfTest] history: " + historyPanel.DumpRects());
            Debug.Log("[SelfTest] history row: " + historyPanel.DumpRowLayout());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "history.png"));
            yield return new WaitForSeconds(1.2f);

            // Icon-only buttons carry their label in a hover caption. The caption is a native
            // Windows tooltip (a separate top-level window), so ScreenCapture cannot see it -
            // this shot only proves the call does not throw; check it on a live desktop.
            historyPanel.DebugShowTooltip(0);
            yield return new WaitForSeconds(0.35f);
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "history_tip.png"));
            yield return new WaitForSeconds(1.0f);
            PetTooltip.Hide();

            // Rename row: the input box shares the row with 确定 / 取消, so it must not squeeze
            // the field down to a couple of characters.
            historyPanel.DebugStartRename(1);
            yield return new WaitForSeconds(0.6f);
            Debug.Log("[SelfTest] history rename row: " + historyPanel.DumpRowLayout());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "history_rename.png"));
            yield return new WaitForSeconds(1.2f);

            historyPanel.Show(false);
            yield return new WaitForSeconds(0.6f);
        }

        // Same order as the real menu button: hide the outgoing panel without letting it
        // shrink the host out from under the incoming panel's pending transition.
        chatPanel.HideWithoutLayout();
        settingsPanel.Show(true);
        yield return new WaitForSeconds(1f);
        Debug.Log("[SelfTest] settings layout: " + settingsPanel.DumpRects());
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "settings.png"));
        yield return new WaitForSeconds(1.2f);

        settingsPanel.ScrollToBottom();
        yield return new WaitForSeconds(0.6f);
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "settings_bottom.png"));
        yield return new WaitForSeconds(1.2f);

        // Close everything: the window must shrink back and the pet return to centre.
        settingsPanel.DebugNudge(new Vector2(5000f, 5000f));
        yield return new WaitForSeconds(0.4f);
        Debug.Log("[SelfTest] after nudge (should be clamped): " + settingsPanel.DumpRects());
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "dragged.png"));
        yield return new WaitForSeconds(0.8f);

        settingsPanel.Show(false);
        yield return new WaitForSeconds(0.9f);
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "collapsed.png"));
        yield return new WaitForSeconds(1.0f);

        // Regression: a click starts Show(true) on one panel and Show(false) on the other in
        // the same frame. The redundant hide must not cancel the pending host transition.
        settingsPanel.HideWithoutLayout();
        chatPanel.Show(true);
        yield return new WaitForSeconds(1.2f);
        Debug.Log("[SelfTest] click-chat: chat=" + chatPanel.IsVisible +
                  " settings=" + settingsPanel.IsVisible +
                  " expanded=" + (layout != null && layout.IsExpanded) +
                  " screen=" + Screen.width + "x" + Screen.height +
                  " ortho=" + (cam != null ? cam.orthographicSize.ToString("0.000") : "?"));
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "click_chat.png"));
        yield return null;   // CaptureScreenshot takes the shot at end of frame; let it see the panel.

        // Dragging with the card open: the press must start a real carry, the card must travel
        // with the character, and a right-click must dismiss it.
        if (layout != null)
        {
            Vector2 origin0 = layout.PetOrigin;
            Vector2 card0 = chatPanel.RootPosition;
            float scale = layout.canvas != null ? Mathf.Max(0.01f, layout.canvas.scaleFactor) : 1f;

            var dragHandle = FindObjectOfType<PetBodyDragHandle>();
            var ped = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
            {
                button = UnityEngine.EventSystems.PointerEventData.InputButton.Left
            };
            Animator rig2 = GetPetAnimator();
            Vector2 onPetPt = new Vector2(Screen.width * 0.5f, Screen.height * 0.45f);
            if (rig2 != null && cam != null)
            {
                Transform chest = rig2.GetBoneTransform(HumanBodyBones.Chest);
                if (chest != null)
                {
                    Vector3 sp = cam.WorldToScreenPoint(chest.position);
                    if (sp.z > 0f) onPetPt = sp;
                }
            }
            ped.position = onPetPt;
            if (dragHandle != null) dragHandle.OnBeginDrag(ped);
            Debug.Log("[SelfTest] drag with panel open: expanded=" + layout.IsExpanded +
                      " dragging=" + (dragHandle != null && dragHandle.IsDragging) + " (expect True/True)");

            layout.PetOrigin = origin0 + new Vector2(140f, 0f);   // as a real carry would
            yield return null;                                    // HUD.Update shifts the card
            Vector2 card1 = chatPanel.RootPosition;
            Debug.Log("[SelfTest] panel follow: card moved=" + (card1 - card0).ToString("0.0") +
                      " expect~(" + (140f / scale).ToString("0.0") + ",0)");

            layout.PetOrigin = origin0;              // restore while still "dragging"
            yield return null;                       // card follows back
            if (dragHandle != null) dragHandle.OnEndDrag(ped);

            HandleRightClick(new Vector2(4f, 4f));   // right-click off the card dismisses it
            yield return new WaitForSeconds(0.4f);
            Debug.Log("[SelfTest] right-click closes panel: chat=" + chatPanel.IsVisible + " (expect False)");
        }

        chatPanel.Show(false);
        yield return new WaitForSeconds(1.0f);

        // The contextual menu must appear right beside the character, not in a corner.
        ShowMenu();
        yield return new WaitForSeconds(0.5f);
        Debug.Log("[SelfTest] menu: " + DescribeMenu());
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "menu.png"));
        yield return new WaitForSeconds(1.0f);

        // Verify hit-testing: the chest must register, an empty corner must not.
        if (cam != null && GetPetAnimator() != null)
        {
            Vector2 onPet = new Vector2(Screen.width * 0.5f, Screen.height * 0.45f);
            Transform chest = GetPetAnimator().GetBoneTransform(HumanBodyBones.Chest);
            if (chest != null)
            {
                Vector3 cs = cam.WorldToScreenPoint(chest.position);
                if (cs.z > 0f) onPet = cs;
            }
            Vector2 offPet = new Vector2(5f, Screen.height - 5f);
            Debug.Log("[SelfTest] hit: chest=" + IsScreenPointOnPet(onPet) +
                      " corner=" + IsScreenPointOnPet(offPet) +
                      " chestPoint=(" + Mathf.RoundToInt(onPet.x) + "," + Mathf.RoundToInt(onPet.y) + ")");

            // Right-click is a toggle now: on the pet it closes the (open) menu, and a
            // second right-click brings it back.
            HandleRightClick(onPet);
            yield return new WaitForSeconds(0.3f);   // let the shrink animation finish
            Debug.Log("[SelfTest] toggle#1 visible=" + topBar.gameObject.activeSelf + " (expect False)");
            HandleRightClick(onPet);
            yield return new WaitForSeconds(0.1f);
            Debug.Log("[SelfTest] toggle#2 visible=" + topBar.gameObject.activeSelf + " (expect True)");
            HandleRightClick(offPet);
            yield return new WaitForSeconds(0.3f);
            Debug.Log("[SelfTest] right-click off pet visible=" + topBar.gameObject.activeSelf + " (expect False)");
        }

        // Head tracking: aim the virtual cursor at two corners and read back the applied angles.
        if (PetWindowBootstrap.Controller != null)
            Debug.Log("[SelfTest] window geom (before tracking): " +
                      PetWindowBootstrap.Controller.windowPosition + " client=" +
                      PetWindowBootstrap.Controller.clientSize + " screen=" + Screen.width + "x" + Screen.height +
                      " cursor=" + Kirurobo.UniWindowController.GetCursorPosition() +
                      " inputMouse=" + Input.mousePosition);

        // Zoom: the wheel resizes the window, and the model (orthographic camera) plus the UI
        // (canvas scaler) both have to follow that resize on their own.
        if (zoom != null && layout != null && layout.canvas != null)
        {
            Vector2 logical0 = layout.PetSize;
            float f0 = layout.canvas.scaleFactor;
            float ortho0 = cam != null ? cam.orthographicSize : 0f;
            zoom.SetScale(1.6f);
            yield return new WaitForSeconds(1.0f);
            Debug.Log("[SelfTest] zoom in: logical " + logical0 + " -> " + layout.PetSize +
                      " scaleFactor " + f0.ToString("0.00") + " -> " + layout.canvas.scaleFactor.ToString("0.00") +
                      " ortho " + ortho0.ToString("0.000") + " -> " + (cam != null ? cam.orthographicSize.ToString("0.000") : "?") +
                      " host=" + layout.HostSize + " zoomScale=" + zoom.Scale.ToString("0.00"));
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "zoom_in.png"));
            yield return new WaitForSeconds(0.8f);

            zoom.SetScale(1f);
            yield return new WaitForSeconds(1.0f);
            Debug.Log("[SelfTest] zoom out: logical " + layout.PetSize +
                      " scaleFactor=" + layout.canvas.scaleFactor.ToString("0.00") +
                      " host=" + layout.HostSize + " zoomScale=" + zoom.Scale.ToString("0.00"));
            yield return new WaitForSeconds(0.4f);
        }
        var tracking = FindObjectOfType<AvatarMouseTracking>();
        if (tracking != null)
        {
            // Freeze the idle pose so both shots differ only by the head turn.
            Animator aimRig = GetPetAnimator();
            float savedSpeed = aimRig != null ? aimRig.speed : 1f;
            if (aimRig != null)
            {
                aimRig.speed = 0f;
                // Pin the pose to the start of the current clip: a random frozen frame can land
                // on a turn-around in the idle loop and hide the face we are trying to verify.
                int stateHash = aimRig.GetCurrentAnimatorStateInfo(0).shortNameHash;
                if (stateHash != 0)
                {
                    aimRig.Play(stateHash, 0, 0.03f);
                    aimRig.Update(0f);
                }
            }

            tracking.useDebugMouse = true;
            tracking.debugMouse = new Vector2(Screen.width - 6f, Screen.height - 6f);
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] head tracking (pointer top-right): " + tracking.Describe());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "aim_right.png"));
            yield return new WaitForSeconds(1.0f);

            tracking.debugMouse = new Vector2(6f, 6f);
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] head tracking (pointer bottom-left): " + tracking.Describe());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "aim_left.png"));
            yield return new WaitForSeconds(1.0f);

            // Same x for both, so the only thing that changes is pitch. Aim beyond the window on
            // purpose: a real cursor sits anywhere on the desktop, and the debug cursor used to
            // be clamped to the window, which hid most of the vertical range.
            float midX = Screen.width * 0.5f;
            tracking.debugMouse = new Vector2(midX, Screen.height + 500f);
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] head tracking (pointer above): " + tracking.Describe());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "aim_up.png"));
            yield return new WaitForSeconds(1.0f);

            tracking.debugMouse = new Vector2(midX, -500f);
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] head tracking (pointer below): " + tracking.Describe());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "aim_down.png"));
            yield return new WaitForSeconds(1.0f);

            tracking.useDebugMouse = false;
            // End to end: whatever the real cursor is doing right now, the OS-read position and
            // the resulting angles have to agree with each other.
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] head tracking (real cursor): " + tracking.Describe());
            if (aimRig != null) aimRig.speed = savedSpeed;
        }

        // The baked model used to receive only two whitelisted components, so
        // UniversalBlendshapes was never injected and every expression call was a no-op.
        var petAnimator = GetPetAnimator();
        if (petAnimator != null)
        {
            var comps = petAnimator.gameObject.GetComponents<MonoBehaviour>();
            var names = new System.Text.StringBuilder();
            for (int i = 0; i < comps.Length; i++)
                if (comps[i] != null) names.Append(i == 0 ? "" : ", ").Append(comps[i].GetType().Name);
            Debug.Log("[SelfTest] model components(" + comps.Length + ")=" + names);
        }

        // Head-pat used to be silently absent on the baked model: its handler was not in the
        // injection whitelist, so clicking the head did nothing at all.
        var headPat = FindObjectOfType<AvatarHeadPatHandler>(true);
        if (headPat == null)
            Debug.LogError("[SelfTest] head-pat: AvatarHeadPatHandler NOT injected");
        else
            Debug.Log("[SelfTest] head-pat: handler=" + headPat.name +
                      " enabled=" + headPat.enableHeadPat +
                      " headHitScale=" + headPat.headHitScale.ToString("0.00") +
                      " touching=" + headPat.IsTouching);

        // Brightness slider must actually move the material colours. Sample one real model
        // material, sweep 0 -> 1, confirm the base colour changed, then restore the user value.
        {
            Material sample = null;
            string sampleProp = null;
            Renderer sampleR = null;
            var skinned = FindObjectsOfType<SkinnedMeshRenderer>(true);
            foreach (var smr in skinned)
            {
                if (smr == null || !smr.gameObject.activeInHierarchy) continue;
                if (smr.sharedMaterial == null) continue;
                foreach (var p in new[] { "_BaseColorFactor", "_Color", "_MainColor" })
                    if (smr.sharedMaterial.HasProperty(p)) { sample = smr.sharedMaterial; sampleProp = p; sampleR = smr; break; }
                if (sample != null) break;
            }
            if (sample == null)
                Debug.LogError("[SelfTest] brightness: no sample material found on the pet");
            else
            {
                float savedB = config.Brightness;
                PetVisualTweaks.ApplyBrightness(0f, config.shadingShift);
                Color dark = sample.GetColor(sampleProp);
                PetVisualTweaks.ApplyBrightness(1f, config.shadingShift);
                Color bright = sample.GetColor(sampleProp);
                float lumDark = dark.r + dark.g + dark.b;
                float lumBright = bright.r + bright.g + bright.b;
                Debug.Log("[SelfTest] brightness: " + sampleProp + " colour gain " +
                          lumDark.ToString("0.000") + " -> " + lumBright.ToString("0.000") +
                          " ratio=" + (lumDark > 0.01f ? (lumBright / lumDark).ToString("0.00") : "n/a") +
                          " default=" + savedB.ToString("0.00") + " (expect ratio ~1.42)" +
                          " mat=" + sample.name + " shader=" + sample.shader.name +
                          " on=" + (sampleR != null ? PetWindowBootstrap.PathOf(sampleR.transform) : "?") +
                          " tracked=" + PetVisualTweaks.IsTracked(sample));
                if (lumDark > 0.01f && lumBright < lumDark * 1.25f)
                    Debug.LogError("[SelfTest] brightness: slider has no visible effect");
                PetVisualTweaks.ApplyBrightness(savedB, config.shadingShift); // restore
            }
        }

        // There are two Vrm10Instance objects under "Model" in this scene; log which one the
        // running pet actually uses so nobody tunes the wrong copy in the editor.
        foreach (var v in FindObjectsOfType<UniVRM10.Vrm10Instance>(true))
        {
            var smrCount = v.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;
            Debug.Log("[SelfTest] vrm10 at=" + PetWindowBootstrap.PathOf(v.transform) +
                      " active=" + v.gameObject.activeInHierarchy +
                      " smr=" + smrCount +
                      " components=" + v.gameObject.GetComponents<MonoBehaviour>().Length);
        }

        var faces = FindObjectsOfType<UniversalBlendshapes>(true);
        Debug.Log("[SelfTest] UniversalBlendshapes instances=" + faces.Length);
        foreach (var f in faces) Debug.Log("[SelfTest]   " + f.Describe());

        var face = petAnimator != null ? petAnimator.GetComponent<UniversalBlendshapes>() : null;
        if (face == null)
        {
            Debug.LogError("[SelfTest] expressions: UniversalBlendshapes NOT on the pet model");
        }
        else
        {
            Debug.Log("[SelfTest] expressions (model): " + face.Describe());
            face.Joy = 1f;
            yield return new WaitForSeconds(0.5f);
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "face_joy.png"));

            // Numbers beat a 333px screenshot: read the weights the renderer actually ended up
            // with. Non-zero "happy" proves the whole chain (SetWeight -> runtime -> mesh) works.
            var smr = petAnimator.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (smr != null && smr.sharedMesh != null)
            {
                var weights = new System.Text.StringBuilder();
                for (int i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                    weights.Append(smr.sharedMesh.GetBlendShapeName(i))
                           .Append('=').Append(smr.GetBlendShapeWeight(i).ToString("0.0")).Append(' ');
                Debug.Log("[SelfTest] mesh weights (joy=1): " + weights);
            }

            yield return new WaitForSeconds(1f);
            face.Joy = 0f;
        }

        // Reach-out: a pointer near the body should lift an arm, a far corner should drop it.
        // Reach is intentionally suppressed while the pet lies on the taskbar, so stand it up
        // first; otherwise this check only measures the lay filter when the pet is parked low.
        var reachLay = FindObjectOfType<PetTaskbarLay>();
        bool reachLayWasEnabled = reachLay != null && reachLay.enable;
        if (reachLayWasEnabled)
        {
            reachLay.enable = false;
            yield return new WaitForSeconds(0.6f);
        }
        // AvatarTaskbarController flips isSitting whenever the compact host's bottom overlaps
        // the taskbar strip, which parks the controller in the (motionless) Sitting state.
        var reachSit = GetPetAnimator() != null ? GetPetAnimator().GetComponent<AvatarTaskbarController>() : null;
        bool reachSitWasEnabled = reachSit != null && reachSit.enabled;
        if (reachSitWasEnabled)
        {
            reachSit.enabled = false;
            var reachAnim = GetPetAnimator();
            if (reachAnim != null) reachAnim.SetBool("isSitting", false);
            yield return new WaitForSeconds(0.7f);
        }
        reachCheckAt = 0f;
        UpdateReachRig();
        if (reach != null)
        {
            Vector2 near = new Vector2(Screen.width * 0.5f, Screen.height * 0.45f);
            if (cam != null && GetPetAnimator() != null)
            {
                Transform chestBone = GetPetAnimator().GetBoneTransform(HumanBodyBones.Chest);
                if (chestBone != null)
                {
                    Vector3 cs = cam.WorldToScreenPoint(chestBone.position);
                    if (cs.z > 0f) near = new Vector2(cs.x + 40f, cs.y + 10f);
                }
            }

            reach.useDebugMouse = true;
            reach.debugMouse = near;
            yield return new WaitForSeconds(0.8f);
            Debug.Log("[SelfTest] reach near: " + reach.Describe());
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, "reach.png"));
            reach.debugMouse = new Vector2(8f, Screen.height - 8f);
            yield return new WaitForSeconds(1.0f);
            Debug.Log("[SelfTest] reach far: " + reach.Describe());
            reach.useDebugMouse = false;
            yield return new WaitForSeconds(0.6f);
        }
        if (reachLayWasEnabled) reachLay.enable = true;
        if (reachSitWasEnabled) reachSit.enabled = true;

        // Drag chain: begin-drag on the handle must flip the move handle, the click-through
        // hit test and the avatar's dragging state together. The handle now rejects presses
        // that are not on the character, so the probe has to feed it a real on-body point.
        var moveHandle = FindObjectOfType<PetBodyDragHandle>();
        var animCtrl = FindObjectOfType<AvatarAnimatorController>();
        if (moveHandle != null && animCtrl != null)
        {
            var evt = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
            {
                button = UnityEngine.EventSystems.PointerEventData.InputButton.Left
            };

            Animator bodyRig = GetPetAnimator();
            Vector2 onPet = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            if (bodyRig != null && cam != null)
            {
                Transform hips = bodyRig.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null)
                {
                    Vector3 sp = cam.WorldToScreenPoint(hips.position);
                    onPet = new Vector2(sp.x, sp.y);
                }
            }

            // The probe moves the real window, so put it back where it was: the position is
            // persisted, and a self test that leaves the pet off screen is worse than no test.
            Vector2 windowBefore = layout != null ? layout.PetOrigin
                : (PetWindowBootstrap.Controller != null
                    ? PetWindowBootstrap.Controller.windowPosition
                    : Vector2.zero);

            // Transparent area first: this is what the user must not be able to grab.
            evt.position = new Vector2(3f, 3f);
            moveHandle.OnBeginDrag(evt);
            Debug.Log("[SelfTest] drag off-pet: handle=" + moveHandle.IsDragging + " (expect False)");
            moveHandle.OnEndDrag(evt);

            evt.position = onPet;
            moveHandle.OnBeginDrag(evt);
            yield return new WaitForSeconds(0.25f);
            Debug.Log("[SelfTest] drag on: expanded=" + (layout != null && layout.IsExpanded) +
                      " handle=" + moveHandle.IsDragging +
                      " animator=" + animCtrl.isDragging +
                      " hitTest=" + (PetWindowBootstrap.Controller != null && PetWindowBootstrap.Controller.isHitTestEnabled) +
                      " point=" + onPet + " (expect True/True/False)" +
                      " sfx=" + PetAudio.Describe() +
                      " reach=" + (reach != null ? reach.Describe() : "none"));
            moveHandle.OnEndDrag(evt);
            yield return new WaitForSeconds(0.25f);
            Debug.Log("[SelfTest] drag off: handle=" + moveHandle.IsDragging +
                      " animator=" + animCtrl.isDragging +
                      " hitTest=" + (PetWindowBootstrap.Controller != null && PetWindowBootstrap.Controller.isHitTestEnabled) +
                      " (expect False/False/True)");

            if (layout != null) layout.PetOrigin = windowBefore;
            else if (PetWindowBootstrap.Controller != null)
                PetWindowBootstrap.Controller.windowPosition = windowBefore;
        }
        else
        {
            Debug.Log("[SelfTest] drag: moveHandle=" + (moveHandle != null) + " animator=" + (animCtrl != null));
        }

        // Raw window geometry, so the cursor mapping can be checked against ground truth
        // instead of inferred from angles.
        if (PetWindowBootstrap.Controller != null)
        {
            var wc = PetWindowBootstrap.Controller;
            Debug.Log("[SelfTest] window geom: windowPos=" + wc.windowPosition +
                      " windowSize=" + wc.windowSize +
                      " clientSize=" + wc.clientSize +
                      " screen=" + Screen.width + "x" + Screen.height +
                      " cursor=" + Kirurobo.UniWindowController.GetCursorPosition() +
                      " inputMouse=" + Input.mousePosition);
        }

        Debug.Log("[SelfTest] audio (late): " + DescribeAudio());
        Debug.Log("[SelfTest] UI screenshots written to " + dir);
        Application.Quit();
    }

    void Update()
    {
        // AI 思考 / 调用工具、正文尚未产出期间：循环随机播放动作库 thinking 分类的动作。
        if (emotionMotionPlayer != null && chat != null)
            emotionMotionPlayer.SetThinkingActive(chat.IsAwaitingAnswer);

        if (chatPanel != null) chatPanel.Tick();
        if (historyPanel != null) historyPanel.Tick();

        bool panelOpen = (chatPanel != null && chatPanel.IsVisible) ||
                         (settingsPanel != null && settingsPanel.IsVisible) ||
                         (skillsPanel != null && skillsPanel.IsVisible) ||
                         (historyPanel != null && historyPanel.IsVisible);

        // Panels own the host transition now: they call SetExpanded before making themselves
        // visible, and the callback fires only after the render surface has resized. While that
        // is in flight IsVisible is still false, so this fallback must not collapse the host.
        if (layout != null && !layout.IsTransitioning && panelOpen != wasExpanded)
        {
            wasExpanded = panelOpen;
            layout.SetExpanded(panelOpen);
        }
        if (layout != null) wasExpanded = layout.IsExpanded;

        // The panels occupy the left column; the right-click menu steps aside for them.
        UpdateMenu(panelOpen);
        UpdateReachRig();

        if (hudHideAt > 0f && Time.unscaledTime >= hudHideAt)
        {
            hudHideAt = 0f;
            if (hudRoot != null) hudRoot.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Runs after every Update so the drag handle has already written PetOrigin this frame:
    /// a one-frame lag between the character and its card reads as the card "detaching".
    /// </summary>
    void LateUpdate()
    {
        FollowPanelsWhileDragging();
        // Re-anchor every frame: the toast must stay under the character even if the pet is
        // carried (petOrigin changes) after the message was first shown.
        if (hudRoot != null && hudRoot.gameObject.activeSelf) PlaceHud();
    }

    /// <summary>
    /// Keeps the open cards glued to the character while it is carried.
    ///
    /// The host window follows the pet in X, but while a panel is open its rectangle covers
    /// the monitor vertically (DesiredHostRect pins top/bottom to the monitor so the card fits
    /// on screen near the display edges). A vertical drag therefore does NOT move the window -
    /// the character slides inside the canvas instead - so a card parked at a fixed canvas
    /// position stayed put on Y while following on X. Take the part of the pet's desktop
    /// travel the host did not already absorb and shift every visible card by it (canvas Y is
    /// up, pet/host coordinates are Y down).
    ///
    /// Runs in LateUpdate so the drag handle has already written PetOrigin this frame: a
    /// one-frame lag between the character and its card reads as the card "detaching".
    /// </summary>
    private void FollowPanelsWhileDragging()
    {
        if (layout == null) return;

        Vector2 origin = layout.PetOrigin;
        Vector2 hostPos = layout.HostPosition;
        Vector2 hostSize = layout.HostSize;
        if (!hasLastPetOrigin)
        {
            lastPetOrigin = origin;
            lastHostPos = hostPos;
            lastHostSize = hostSize;
            hasLastPetOrigin = true;
            return;
        }

        Vector2 petDelta = origin - lastPetOrigin;
        Vector2 hostDelta = hostPos - lastHostPos;
        bool moved = petDelta.sqrMagnitude >= 0.0001f;
        bool hostResized = (hostSize - lastHostSize).sqrMagnitude > 0.01f;
        lastPetOrigin = origin;
        lastHostPos = hostPos;
        lastHostSize = hostSize;

        // Mid host-transition (panel open/close/shrink) the window and the canvas change size
        // and origin, so the position difference is not travel on screen. Rebase instead of
        // shifting: a resize can never be a pure drag.
        if (layout.IsTransitioning || hostResized) return;

        if (moved && topBar != null && topBar.gameObject.activeSelf) menuPlaced = false;

        // Desktop travel not already carried by the window, converted to canvas space (Y up
        // pixels). ShiftByScreen divides by the canvas scale and re-clamps the card.
        Vector2 travelPx = new Vector2(petDelta.x - hostDelta.x, -(petDelta.y - hostDelta.y));
        if (travelPx.sqrMagnitude < 0.0001f) return;

        if (chatPanel != null && chatPanel.IsVisible) chatPanel.ShiftByScreen(travelPx);
        if (settingsPanel != null && settingsPanel.IsVisible) settingsPanel.ShiftByScreen(travelPx);
        if (skillsPanel != null && skillsPanel.IsVisible) skillsPanel.ShiftByScreen(travelPx);
        if (historyPanel != null && historyPanel.IsVisible) historyPanel.ShiftByScreen(travelPx);
    }

    /// <summary>
    /// The reach-out IK has to live on the model root (Animator IK is delivered to the
    /// Animator's GameObject) and the model can be swapped at runtime, so re-attach whenever
    /// the rig changes.
    /// </summary>
    private void UpdateReachRig()
    {
        // A swapped-in model must get its reach IK immediately, not at the next 1s poll.
        if (reach != null && (reachRig == null || reachRig != reach.gameObject)) reachCheckAt = 0f;
        if (Time.unscaledTime < reachCheckAt) return;
        reachCheckAt = Time.unscaledTime + 1f;

        Animator rig = GetPetAnimator();
        if (rig == null) return;
        if (reach != null && reach.gameObject == rig.gameObject)
        {
            reachRig = rig.gameObject;
            reach.enableReach = handTracking;
            return;
        }

        reach = rig.GetComponent<PetReachIK>();
        if (reach == null) reach = rig.gameObject.AddComponent<PetReachIK>();
        reachRig = rig.gameObject;
        reach.avatarAnimator = rig;
        reach.mainCam = cam;
        reach.enableReach = handTracking;
        reach.CacheRig();
        Debug.Log("[PetHUD] reach IK attached to '" + rig.name + "' human=" + rig.isHuman +
                  " components=" + rig.GetComponents<MonoBehaviour>().Length);
    }

    /// <summary>
    /// The 对话 / 设置 menu. Hidden by default; it pops up next to the character on
    /// right-click and follows the pet, so it never floats off in a corner.
    /// </summary>
    private void BuildTopBar(Transform canvas)
    {
        var bar = new GameObject("PetMenu", typeof(RectTransform), typeof(VerticalLayoutGroup));
        bar.transform.SetParent(canvas, false);
        topBar = (RectTransform)bar.transform;

        // Anchored at the canvas centre: a screen point maps straight onto anchoredPosition.
        topBar.anchorMin = new Vector2(0.5f, 0.5f);
        topBar.anchorMax = new Vector2(0.5f, 0.5f);
        topBar.pivot = new Vector2(0f, 0.5f);
        topBar.sizeDelta = new Vector2(MenuBtnW, MenuBtnH * 3f + MenuGap * 2f);

        var barLayout = bar.GetComponent<VerticalLayoutGroup>();        barLayout.spacing = MenuGap;
        barLayout.childControlHeight = true;
        barLayout.childControlWidth = true;
        barLayout.childForceExpandHeight = false;
        barLayout.childForceExpandWidth = true;
        barLayout.childAlignment = TextAnchor.MiddleCenter;

        menuGroup = bar.AddComponent<CanvasGroup>();
        menuTransition = bar.AddComponent<PetPanelTransition>();
        // The menu sits beside the head, i.e. outside the pet rectangle: without this the window
        // clip would crop it, and right-clicking would open a half-visible menu.
        bar.AddComponent<PetClipContributor>();

        var chatBtn = PetUIFactory.Btn(bar.transform, "对话", () =>
        {
            HideMenu();
            // Hide the other panel WITHOUT resizing the host: a Show(false) here would cancel
            // the EnterHost that chatPanel.Show(true) just started, leaving no panel on screen.
            settingsPanel.HideWithoutLayout();
            if (skillsPanel != null) skillsPanel.HideWithoutLayout();
            chatPanel.Show(true);
            chatPanel.FocusInput();
        }, 12, Color.white, PetUIFactory.TextMain, 13, PetUIFactory.BorderColor);
        PetUIFactory.AddShadow(chatBtn.targetGraphic, 0.16f, -2f);
        var chatLe = chatBtn.gameObject.AddComponent<LayoutElement>();
        chatLe.preferredHeight = MenuBtnH;
        chatLe.flexibleHeight = 0f;

        var skillsBtn = PetUIFactory.Btn(bar.transform, "技能", () =>
        {
            HideMenu();
            chatPanel.HideWithoutLayout();
            settingsPanel.HideWithoutLayout();
            if (skillsPanel != null) skillsPanel.Show(true);
        }, 12, Color.white, PetUIFactory.TextMain, 13, PetUIFactory.BorderColor);
        PetUIFactory.AddShadow(skillsBtn.targetGraphic, 0.16f, -2f);
        var skillsLe = skillsBtn.gameObject.AddComponent<LayoutElement>();
        skillsLe.preferredHeight = MenuBtnH;
        skillsLe.flexibleHeight = 0f;

        var settingsBtn = PetUIFactory.Btn(bar.transform, "设置", () =>
        {
            HideMenu();
            chatPanel.HideWithoutLayout();
            if (skillsPanel != null) skillsPanel.HideWithoutLayout();
            settingsPanel.Show(true);
        }, 12, Color.white, PetUIFactory.TextMain, 13, PetUIFactory.BorderColor);
        PetUIFactory.AddShadow(settingsBtn.targetGraphic, 0.16f, -2f);
        var setLe = settingsBtn.gameObject.AddComponent<LayoutElement>();
        setLe.preferredHeight = MenuBtnH;
        setLe.flexibleHeight = 0f;

        bar.SetActive(false);
    }

    // ---- right-click menu ---------------------------------------------------

    private void UpdateMenu(bool panelOpen)
    {
        if (topBar == null) return;

        if (panelOpen)
        {
            if (topBar.gameObject.activeSelf) HideMenu();
            // The same right-click gesture that opened the menu dismisses an open card.
            if (Input.GetMouseButtonDown(1)) HandleRightClick(Input.mousePosition);
            return;
        }

        bool open = topBar.gameObject.activeSelf;
        bool overBar = open && RectTransformUtility.RectangleContainsScreenPoint(topBar, Input.mousePosition, null);

        if (Input.GetMouseButtonDown(1))
        {
            if (!overBar) HandleRightClick(Input.mousePosition);
        }
        else if (Input.GetMouseButtonDown(0) && open && !overBar)
        {
            HideMenu();
        }

        if (topBar.gameObject.activeSelf)
        {
            menuAlpha = Mathf.MoveTowards(menuAlpha, 1f, Time.unscaledDeltaTime * 9f);
            if (menuGroup != null) menuGroup.alpha = menuAlpha;
            PositionMenu(false);
        }
    }

    /// <summary>
    /// Right-click behaviour: a toggle on the character (opens it, a second right-click
    /// closes it). Right-clicking anywhere else only dismisses the menu.
    /// </summary>
    private void HandleRightClick(Vector2 screenPoint)
    {
        if (topBar == null) return;

        // An open chat / settings card owns the right-click: clicking anywhere outside it
        // dismisses the card. Right-clicking inside the card (e.g. to paste) is left alone.
        if (IsAnyPanelVisible())
        {
            if (!IsScreenPointOverPanel(screenPoint)) CloseOpenPanels();
            return;
        }

        // A second right-click while the card is shrinking means "bring it back", not "close it
        // again" — the object is still active during the animation.
        if (menuClosing) { ShowMenu(); return; }
        if (topBar.gameObject.activeSelf &&
            RectTransformUtility.RectangleContainsScreenPoint(topBar, screenPoint, null)) return;

        bool open = topBar.gameObject.activeSelf;
        if (!open && IsScreenPointOnPet(screenPoint)) ShowMenu();
        else if (open) HideMenu();
    }

    private bool IsAnyPanelVisible()
    {
        return (chatPanel != null && chatPanel.IsVisible) ||
               (settingsPanel != null && settingsPanel.IsVisible) ||
               (skillsPanel != null && skillsPanel.IsVisible) ||
               (historyPanel != null && historyPanel.IsVisible);
    }

    private bool IsScreenPointOverPanel(Vector2 screenPoint)
    {
        if (chatPanel != null && chatPanel.ContainsScreenPoint(screenPoint)) return true;
        if (settingsPanel != null && settingsPanel.ContainsScreenPoint(screenPoint)) return true;
        if (skillsPanel != null && skillsPanel.ContainsScreenPoint(screenPoint)) return true;
        if (historyPanel != null && historyPanel.ContainsScreenPoint(screenPoint)) return true;
        return false;
    }

    /// <summary>
    /// True when this client-space point lands on something the pet actually paints: an open
    /// card or the menu bar. <see cref="PetClickThrough"/> uses it to decide whether the window
    /// should accept the click at all - see that class for why the plugin's own pixel probe
    /// cannot answer this on the DWM alpha path.
    /// </summary>
    public bool IsScreenPointInteractive(Vector2 screenPoint)
    {
        if (IsScreenPointOverPanel(screenPoint)) return true;
        if (topBar != null && topBar.gameObject.activeSelf &&
            RectTransformUtility.RectangleContainsScreenPoint(topBar, screenPoint, null)) return true;
        return false;
    }

    private void CloseOpenPanels()
    {
        if (chatPanel != null && chatPanel.IsVisible) chatPanel.Show(false);
        if (settingsPanel != null && settingsPanel.IsVisible) settingsPanel.Show(false);
        if (skillsPanel != null && skillsPanel.IsVisible) skillsPanel.Show(false);
        if (historyPanel != null && historyPanel.IsVisible) historyPanel.Show(false);
    }

    private void ShowMenu()
    {
        if (topBar == null) return;
        GetPetAnimator();   // model may have just loaded or been swapped
        if (petRenderers.Count == 0) RefreshPetRenderers();
        menuPlaced = false;
        menuClosing = false;
        menuAlpha = 0f;
        if (menuGroup != null) menuGroup.alpha = 0f;
        topBar.gameObject.SetActive(true);
        topBar.SetAsLastSibling();
        PositionMenu(true);
        if (menuTransition != null) menuTransition.Open();
        PetAudio.PanelOpen();
    }

    private void HideMenu()
    {
        if (topBar == null || !topBar.gameObject.activeSelf || menuClosing) return;
        PetAudio.PanelClose();
        menuClosing = true;
        if (menuTransition != null)
        {
            menuTransition.Close(() =>
            {
                if (!menuClosing) return;   // reopened while the shrink was playing
                menuClosing = false;
                menuPlaced = false;
                topBar.gameObject.SetActive(false);
            });
        }
        else
        {
            menuClosing = false;
            menuPlaced = false;
            topBar.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Screen-space anchor beside the pet's head. Two independent estimates are combined:
    /// the skeleton (accurate for the body) and the mesh bounds (which reach further because
    /// the bind pose is wider than the current posture), so the menu clears the silhouette.
    /// </summary>
    private bool TryGetPetAnchor(out float rightEdge, out float leftEdge, out float centerY)
    {
        rightEdge = leftEdge = centerY = 0f;
        if (cam == null) return false;

        Animator rig = GetPetAnimator();
        if (rig == null) return false;

        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        if (head == null) return false;

        Vector3 headSp = cam.WorldToScreenPoint(head.position);
        if (headSp.z <= 0f) return false;

        // Head→hips distance is a stable ruler for the body's on-screen size, so the offsets
        // below stay correct when the window (or the model) changes size.
        float ruler = HeadToHipsPixels(rig);
        if (ruler <= 2f) ruler = 90f;
        petRuler = ruler;

        // Shoulder half-width. Measuring the two upper-arm bones looks tempting but fails on
        // rigs whose arms rest in front of the body (this one does), so scale off the torso.
        float half = ruler * 0.42f;
        rightEdge = headSp.x + half;
        leftEdge = headSp.x - half;

        // Bind-pose bounds overshoot the silhouette by roughly a seventh on each side.
        if (TryGetPetBoundsScreen(out Rect b))
        {
            float trim = b.width * 0.18f;
            rightEdge = Mathf.Max(rightEdge, b.xMax - trim);
            leftEdge = Mathf.Min(leftEdge, b.xMin + trim);
        }

        // 菜单整组比头部再抬高一点（约多半个头高），和对话/设置面板一样偏上地贴着角色。
        centerY = headSp.y + ruler * 0.46f;
        return true;
    }

    private bool TryGetPetBoundsScreen(out Rect rect)
    {
        rect = new Rect();
        if (cam == null) return false;
        if (petRenderers.Count == 0) return false;

        Bounds bounds = default;
        bool any = false;
        foreach (var r in petRenderers)
        {
            if (r == null || !r.enabled) continue;
            if (!any) { bounds = r.bounds; any = true; }
            else bounds.Encapsulate(r.bounds);
        }
        if (!any) return false;

        Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);

        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? bounds.min.x : bounds.max.x,
                (i & 2) == 0 ? bounds.min.y : bounds.max.y,
                (i & 4) == 0 ? bounds.min.z : bounds.max.z);
            Vector3 sp = cam.WorldToScreenPoint(corner);
            if (sp.z <= 0f) continue;
            min = Vector2.Min(min, sp);
            max = Vector2.Max(max, sp);
        }

        if (max.x <= min.x || max.y <= min.y) return false;
        rect = new Rect(min.x, min.y, max.x - min.x, max.y - min.y);
        return true;
    }

    private void RefreshPetRenderers()
    {
        petRenderers.Clear();
        foreach (var r in FindObjectsOfType<Renderer>())
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (((1 << r.gameObject.layer) & petMask) == 0) continue;
            petRenderers.Add(r);
        }
    }

    /// <summary>
    /// The live humanoid rig of the visible pet. The cached reference used to be returned even
    /// after it had been disabled (switching back to the baked model only deactivates it, it is
    /// not destroyed), so after a model swap the HUD kept driving the hidden old avatar: the
    /// reach IK was never attached to the new model and every menu anchor stayed stale.
    /// </summary>
    private Animator GetPetAnimator()
    {
        if (petAnimator != null && petAnimator.isActiveAndEnabled && petAnimator.isHuman)
            return petAnimator;

        petAnimator = null;
        Animator fallback = null;
        foreach (var a in FindObjectsOfType<Animator>())
        {
            if (a == null || !a.isActiveAndEnabled || !a.isHuman) continue;
            if (((1 << a.gameObject.layer) & petMask) != 0)
            {
                petAnimator = a;
                break;
            }
            if (fallback == null) fallback = a;
        }
        if (petAnimator == null) petAnimator = fallback;

        var rigObject = petAnimator != null ? petAnimator.gameObject : null;
        if (petRigObject != rigObject)
        {
            petRigObject = rigObject;
            petRenderers.Clear(); // the menu/bounds anchor must re-scan the new model's renderers
        }
        return petAnimator;
    }

    /// <summary>Parks the menu just beside the pet's head, so it reads as part of the character.</summary>
    private void PositionMenu(bool snap)
    {
        if (topBar == null || !topBar.gameObject.activeSelf) return;

        float rightEdge, leftEdge, centerY;
        if (!TryGetPetAnchor(out rightEdge, out leftEdge, out centerY)) return;

        float w = topBar.sizeDelta.x;
        float h = topBar.sizeDelta.y;
        var canvasRt = (RectTransform)topBar.parent;
        float scale = layout != null && layout.canvas != null
            ? Mathf.Max(0.01f, layout.canvas.scaleFactor)
            : 1f;
        // The buttons used to sit ~6px off the head, which read as "stuck to" the character.
        // Park them a body-scaled step further out so they still read as the pet's own menu
        // without crowding the silhouette (26px on the default model, ~52px when zoomed in).
        // petRuler is in screen pixels; convert to canvas units to match the menu rect.
        float gap = (petRuler > 1f ? Mathf.Clamp(petRuler * 0.46f, 34f, 84f) : 44f) / scale;

        // Work in canvas space and clip against the part of the host that is actually on a
        // monitor. Screen.width is the host WINDOW width, which carries a 200px pad past the
        // pet even when that pad hangs off the screen edge, so a Screen.width check always
        // believed there was room on the right and parked the menu off-screen.
        Vector2 localRight, localLeft, localCenter;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, new Vector2(rightEdge, centerY), null, out localRight)) return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, new Vector2(leftEdge, centerY), null, out localLeft)) return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, new Vector2((rightEdge + leftEdge) * 0.5f, centerY), null, out localCenter)) return;

        Rect vis;
        if (layout == null || !layout.TryGetVisibleCanvasRect(out vis))
            vis = canvasRt.rect;
        float margin = 4f / scale;

        // Prefer the right; if the visible area there cannot fit the menu, open on the left.
        float x = localRight.x + gap;
        float maxRight = vis.xMax - margin;
        if (x + w > maxRight) x = localLeft.x - gap - w;
        float lo = vis.xMin + margin;
        float hi = Mathf.Max(lo, maxRight - w);
        x = Mathf.Clamp(x, lo, hi);

        float yLo = vis.yMin + h * 0.5f + margin;
        float yHi = vis.yMax - h * 0.5f - margin;
        float y = yHi >= yLo
            ? Mathf.Clamp(localCenter.y, yLo, yHi)
            : (vis.yMin + vis.yMax) * 0.5f;

        Vector2 local = new Vector2(x, y);

        if (snap || !menuPlaced)
        {
            topBar.anchoredPosition = local;
            menuPlaced = true;
        }
        else
        {
            // Soft follow: the idle animation gently sways the head.
            topBar.anchoredPosition = Vector2.Lerp(topBar.anchoredPosition, local, Time.unscaledDeltaTime * 14f);
        }
    }

    /// <summary>
    /// True when the point is on the character itself. Walks the humanoid skeleton and measures
    /// the distance to each bone segment, which matches the silhouette far better than the
    /// (over-sized) BoxCollider the model ships with.
    /// </summary>
    private bool IsScreenPointOnPet(Vector2 mouse)
    {
        return PetHitTest.IsOnPet(cam, GetPetAnimator(), mouse);
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        if (len2 < 0.0001f) return Vector2.Distance(p, a);
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return Vector2.Distance(p, a + ab * t);
    }

    private float HeadToHipsPixels(Animator rig)
    {
        if (cam == null || rig == null) return 0f;
        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        Transform hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        if (head == null || hips == null) return 0f;

        Vector3 a = cam.WorldToScreenPoint(head.position);
        Vector3 b = cam.WorldToScreenPoint(hips.position);
        if (a.z <= 0f || b.z <= 0f) return 0f;
        // Full 2D distance, not just the vertical drop: when the pet lies on the taskbar (or
        // any reclined pose) head and hips are nearly level, so |a.y - b.y| collapses and the
        // raised menu anchor drops back to the head. The body length is the same ruler in any
        // pose.
        return Vector2.Distance(a, b);
    }

    /// <summary>
    /// Lists every AudioSource in the scene (including inactive ones) so the self test can
    /// prove whether the app makes any noise on launch. "no AudioSource" means silence.
    /// </summary>
    public static string DescribeAudio()
    {
        var sources = FindObjectsOfType<AudioSource>(true);
        if (sources == null || sources.Length == 0) return "no AudioSource in scene";
        var sb = new System.Text.StringBuilder();
        foreach (var s in sources)
        {
            if (s == null) continue;
            sb.Append("[").Append(s.gameObject.name)
              .Append(" clip=").Append(s.clip != null ? s.clip.name : "null")
              .Append(" playing=").Append(s.isPlaying)
              .Append(" vol=").Append(s.volume.ToString("0.00"))
              .Append(" mute=").Append(s.mute).Append("] ");
        }
        return sb.Length == 0 ? "no AudioSource in scene" : sb.ToString();
    }

    /// <summary>Debug helper used by the self test.</summary>
    public string DescribeMenu()    {
        if (topBar == null) return "no menu";
        string anchor = "none";
        float right, left, cy;
        if (TryGetPetAnchor(out right, out left, out cy))
            anchor = "R=" + Mathf.RoundToInt(right) + " L=" + Mathf.RoundToInt(left) +
                     " cy=" + Mathf.RoundToInt(cy);
        Vector2 p = topBar.anchoredPosition;
        return "visible=" + topBar.gameObject.activeSelf +
               " anchored=(" + Mathf.RoundToInt(p.x) + "," + Mathf.RoundToInt(p.y) + ")" +
               " screen=" + Screen.width + "x" + Screen.height +
               " anchor[" + anchor + "]";
    }

    private const float HudW = 320f;
    private const float HudMinH = 36f;
    private const float HudPadX = 14f;
    private const float HudPadY = 8f;

    private void BuildHud(Transform canvas)
    {
        hudRoot = PetUIFactory.Panel(canvas, "VoiceHUD",
            new Color(1f, 1f, 1f, 0.97f), 18, PetUIFactory.BorderColor);
        // Centre-pivot in canvas-local space: PlaceHud() parks it against the character's
        // rectangle and re-parks it every frame so a carried pet drags its toast along.
        hudRoot.anchorMin = new Vector2(0.5f, 0.5f);
        hudRoot.anchorMax = new Vector2(0.5f, 0.5f);
        hudRoot.pivot = new Vector2(0.5f, 0.5f);
        hudRoot.sizeDelta = new Vector2(HudW, HudMinH);
        hudRoot.anchoredPosition = new Vector2(0f, 0f);

        // Wrap long messages inside the plate; ShowHud measures the wrapped height and grows
        // the plate instead of letting text spill out of it.
        hudText = PetUIFactory.Label(hudRoot, "", 13, PetUIFactory.TextMain,
            TextAnchor.MiddleCenter, true);
        hudText.horizontalOverflow = HorizontalWrapMode.Wrap;
        hudText.verticalOverflow = VerticalWrapMode.Overflow;
        PetUIFactory.Stretch((RectTransform)hudText.transform, HudPadX, HudPadY, HudPadX, HudPadY);
        hudRoot.gameObject.SetActive(false);
    }

    public void ShowHud(string message, float autoHideSeconds)
    {
        if (hudRoot == null) return;
        if (string.IsNullOrEmpty(message))
        {
            hudRoot.gameObject.SetActive(false);
            hudHideAt = 0f;
            return;
        }
        hudRoot.gameObject.SetActive(true);
        // Set the fixed width first so Text.preferredHeight measures against the real wrap width.
        hudRoot.sizeDelta = new Vector2(HudW, HudMinH);
        hudText.text = message;
        float textH = hudText.preferredHeight;
        float h = Mathf.Max(HudMinH, Mathf.Ceil(textH + HudPadY * 2f));
        hudRoot.sizeDelta = new Vector2(HudW, h);
        hudRoot.SetAsLastSibling();
        PlaceHud();
        hudHideAt = autoHideSeconds > 0f ? Time.unscaledTime + autoHideSeconds : 0f;
    }

    /// <summary>
    /// Park the toast against the character: just below its feet with the plate growing
    /// downward, or above its head (growing upward) when the bottom has no room. Called on
    /// show and every frame while visible, so the toast travels with the pet.
    /// </summary>
    private void PlaceHud()
    {
        if (hudRoot == null || !hudRoot.gameObject.activeSelf || layout == null) return;
        Rect pet;
        if (!layout.TryGetPetCanvasRect(out pet)) return;
        var parent = hudRoot.parent as RectTransform;
        if (parent == null) return;

        Vector2 area = parent.rect.size;
        float w = hudRoot.sizeDelta.x;
        float h = hudRoot.sizeDelta.y;
        const float gap = 14f;
        const float margin = 8f;
        float halfW = area.x * 0.5f;
        float halfH = area.y * 0.5f;
        float leftLimit = -halfW + margin;
        float rightLimit = halfW - margin;
        float bottomLimit = -halfH + margin;
        float topLimit = halfH - margin;
        // The host window pads 100 px below the pet; parked on/under the taskbar that pad hangs
        // off the monitor, so "does the toast fit below" has to be judged against the visible
        // monitor, not the window canvas - otherwise it is drawn where no one can see it and
        // never flips above the head.
        Rect visible;
        if (layout.TryGetVisibleCanvasRect(out visible))
        {
            leftLimit = Mathf.Max(leftLimit, visible.xMin + margin);
            rightLimit = Mathf.Min(rightLimit, visible.xMax - margin);
            bottomLimit = Mathf.Max(bottomLimit, visible.yMin + margin);
            topLimit = Mathf.Min(topLimit, visible.yMax - margin);
        }

        // Below the feet: top edge pinned under the pet, extra lines extend downward.
        float belowTop = pet.yMin - gap;
        float belowBottom = belowTop - h;
        // Above the head: bottom edge pinned over the pet, extra lines extend upward.
        float aboveBottom = pet.yMax + gap;
        float aboveTop = aboveBottom + h;

        float y;
        if (belowBottom >= bottomLimit)
        {
            y = belowTop - h * 0.5f;
        }
        else if (aboveTop <= topLimit)
        {
            y = aboveBottom + h * 0.5f;
        }
        else
        {
            // Neither side has room for the whole plate: use the roomier side and clamp it
            // inside the host canvas so the text stays readable.
            float yCenter = (belowTop - bottomLimit) >= (topLimit - aboveBottom)
                ? belowTop - h * 0.5f
                : aboveBottom + h * 0.5f;
            float lo = bottomLimit + h * 0.5f;
            float hi = topLimit - h * 0.5f;
            y = lo <= hi ? Mathf.Clamp(yCenter, lo, hi) : (bottomLimit + topLimit) * 0.5f;
        }
        float xMin = leftLimit + w * 0.5f;
        float xMax = rightLimit - w * 0.5f;
        float x = xMax >= xMin
            ? Mathf.Clamp(pet.center.x, xMin, xMax)
            : (leftLimit + rightLimit) * 0.5f;
        hudRoot.anchoredPosition = new Vector2(x, y);
    }

    private void OnVoiceTranscript(string text)
    {
        if (chatPanel == null) return;
        settingsPanel.HideWithoutLayout();
        if (skillsPanel != null) skillsPanel.HideWithoutLayout();
        chatPanel.Show(true);
    }

    /// <summary>技能面板点「使用」：跳到最近可写会话，打开对话面板并预填 /技能名 。</summary>
    private void OnUseSkill(PetSkill skill)
    {
        if (skill == null || chatPanel == null || chat == null) return;
        if (skillsPanel != null) skillsPanel.HideWithoutLayout();
        if (settingsPanel != null) settingsPanel.HideWithoutLayout();
        chat.OpenLatestWritableConversation();
        chatPanel.Show(true);
        chatPanel.BeginSkill(skill.Name);
        ShowHud("已选择技能 " + skill.Name + "，输入你的需求后回车发送", 2.6f);
    }

    /// <summary>技能面板改了配置（目录 / 启停）：落盘并重建后端（空闲时立即，流式中延后到新会话）。</summary>
    private void OnSkillsConfigChanged(PetConfig cfg)
    {
        if (cfg == null) return;
        config = cfg;
        cfg.Normalize();
        cfg.Save();
        if (chat != null && !chat.IsStreaming) chat.ApplyConfig(cfg);
    }

    /// <summary>
    /// Settings panel finished saving. The panel already applied the parts it owns (chat backend,
    /// audio, TTS player) before invoking this — repeating <see cref="ChatController.ApplyConfig"/>
    /// here shut down the DSH runtime that had just been started for the same save, so its pending
    /// `initialize` came back as "transport closed" and the chat showed 握手失败 / 运行时异常 /
    /// 后端不可用 right under a perfectly good reply.
    /// </summary>
    private void OnConfigApplied(PetConfig cfg)
    {
        config = cfg;
        PetVisualTweaks.ApplyAll(cfg.shadingShift, cfg.Brightness);
        if (PetPerformance.Instance != null)
        {
            PetPerformance.Instance.SetPowerSave(cfg.PowerSave);
            PetPerformance.Instance.SetHideOnFullscreen(cfg.HideOnFullscreenApp);
        }
        if (voice != null) voice.Setup(cfg, chat);
        // Re-configure the TTS player so a changed provider/voice/key takes effect without a
        // restart — the proactive-reply voice (设置 → 主动搭话语音回复) reuses this player.
        if (voicePlayer != null) voicePlayer.Configure(cfg);
        if (weChatMirror != null) weChatMirror.ApplyConfig(cfg);
        if (weChatHost != null) weChatHost.ApplyConfig(cfg);
        // 主动搭话设置在设置面板里直接改的是同一个 SpeakUpConfig 对象，
        // 引擎每轮都现读，所以这里不需要额外同步；只把面板的 config 交给引擎，
        // 保证「保存设置 → ApplyConfig」换掉 chat.config 之后仍然读得到。
        if (cfg != null && speakUpAgent != null && chat != null && chat.config != null)
        {
            if (cfg.speakUp == null) cfg.speakUp = new SpeakUpConfig();
            if (chat.config.speakUp == null) chat.config.speakUp = new SpeakUpConfig();
            if (!ReferenceEquals(chat.config.speakUp, cfg.speakUp))
                chat.config.speakUp = cfg.speakUp;
        }
        var hide = FindObjectOfType<AvatarHideHandler>();
        if (hide != null) hide.ApplyAlign(cfg.edgeAlignOffsetPx);
        // 手部追踪总开关（设置 → 其他）：立即作用到已挂好的伸手 IK，无需重启。
        handTracking = cfg == null || cfg.interaction == null || cfg.interaction.handTracking;
        if (reach != null) reach.enableReach = handTracking;
        // 开发者选项 → 拖拽布娃娃：保存设置时立即应用开关与参数（无需重启）。
        if (cfg != null) PetRagdollSettings.Apply(cfg.devRagdoll);
        if (skillsPanel != null) skillsPanel.SetConfig(cfg);
    }

    private void OnWeChatIncoming(Conversation conv, ChatMessage msg)
    {
        if (config == null || config.wechat == null || !config.wechat.notifyOnMessage) return;
        string text = msg != null ? (msg.content ?? "") : "";
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length > 24) text = text.Substring(0, 24) + "…";
        string prefix = msg != null && msg.role == "assistant" ? "微信回复：" : "微信消息：";
        ShowHud(prefix + text, 4.5f);
    }

    private void OnSpeakUpReply(string text)
    {
        if (config == null || !config.BrainEnabled) return;
        string shown = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (shown.Length > 24) shown = shown.Substring(0, 24) + "…";
        ShowHud("Starry 主动说：" + shown, 4.5f);
        SpeakSpeakUpReply(text ?? "");
    }

    /// <summary>
    /// Read the proactive reply out loud when the user enabled it in 设置 → 主动搭话语音回复.
    /// The full text is spoken (only the HUD toast above is shortened); PetVoicePlayer strips
    /// markdown images/links by itself. A proactive turn has no mood event, so the voice keeps
    /// whatever mood the last turn left behind — acceptable for a spontaneous aside.
    /// </summary>
    private void SpeakSpeakUpReply(string fullText)
    {
        if (config == null || config.interaction == null || !config.interaction.speakUpVoice) return;
        if (voicePlayer == null) return;
        if (!voicePlayer.enabled || string.IsNullOrEmpty(voicePlayer.provider) || voicePlayer.provider == "off") return;
        string clean = PetVoicePlayer.StripForSpeech(fullText ?? "");
        if (string.IsNullOrWhiteSpace(clean)) return;
        voicePlayer.Speak(clean);
    }
}
