using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using SFB;

/// <summary>
/// Developer popup for the emotion → body-motion catalogue.
///
/// Shows every mood key the router understands and the bundles bound to it, plays any bundle on
/// demand, imports new .bundle files into StreamingAssets/pet-animations, and removes rows from
/// the catalogue. The catalogue itself lives in PetConfig.motionLibrary, so edits survive restarts
/// and are shared with the live emotion router (EmotionMotionPlayer).
///
/// Deleting a row intentionally leaves the .bundle file on disk: the same file can be re-added,
/// or attached to another mood, without re-importing it.
/// </summary>
public class PetMotionLibraryEditor : MonoBehaviour
{
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float RowH = 32f;
    private const float Inset = 14f;
    private const float EditorW = 392f;

    // List geometry. Rows are placed with explicit anchors instead of a layout group: the old
    // HorizontalLayoutGroup collapsed the name to one glyph and clustered the buttons in the
    // middle of the card. Fixed geometry keeps the name wide and the buttons flush right.
    private const float ListTop = 98f;          // below mood / action / hint rows
    private const float ListRowStride = 30f;
    private const float ListRowH = 26f;
    private const int ListMaxRows = 6;          // taller lists scroll inside the viewport
    private const float BottomZone = 76f;       // reuse row (40..70) + status (6..36)
    // Minimum card height that still leaves room for one list row above the bottom zone.
    private const float MinRootH = ListTop + BottomZone + 30f + TitleH + 8f + FooterH + 6f + Inset;

    // The keys EmotionMotionPlayer accepts (six canonical + three internal aliases) plus the
    // special "idle" category that edits the auto-rotated idle playlist and the "sitloop"
    // category that edits the taskbar seated sit-loop playlist in the same panel.
    private static readonly string[] Moods =
    {
        "happy", "joy", "sad", "sorrow", "angry", "surprised", "fun", "thinking", "neutral", "idle", "sitloop"
    };

    private static readonly string[] MoodNames =
    {
        "开心", "喜悦", "难过", "悲伤", "生气", "惊讶", "惊喜", "思考", "平静", "闲置动作", "贴栏坐姿"
    };

    private const int IdleCategoryIndex = 9;
    private const int SitLoopCategoryIndex = 10;
    private bool IsIdleCategory { get { return moodIndex == IdleCategoryIndex; } }
    private bool IsSitLoopCategory { get { return moodIndex == SitLoopCategoryIndex; } }

    private RectTransform root;
    private RectTransform scrim;
    private Text moodLabel;                     // text on the dropdown trigger
    private readonly List<Text> moodOptionTexts = new List<Text>();
    private GameObject moodPopup;
    private RectTransform popupRt;
    private GameObject popupCatcher;
    private RectTransform moodTriggerRt;
    private Text countLabel;
    private Button addBtn;
    private Text hintLabel;
    private RectTransform listRoot;             // ScrollRect root
    private RectTransform listContent;          // scroll content (manual anchored rows)
    private RectTransform reuseRow;
    private Text statusLabel;
    private Text reuseLabel;
    private Button reuseAddBtn;
    private ScrollRect listScroll;
    private PetPanelTransition transition;
    private float desiredRootH = 360f;

    private PetConfig config;
    private MotionLibraryConfig library;
    private int moodIndex;
    private int reuseIndex;
    private readonly List<string> unassigned = new List<string>();

    /// <summary>Optional toast callback (the settings card supplies its own Notify).</summary>
    public Action<string> OnNotify;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetPopupChrome.CreateScrim(parent, "MotionLibraryScrim", Close);
        root = PetPopupChrome.CreateDialog(parent, "MotionLibraryEditor", EditorW, 360f, out transition);
        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);

        // ---- title ---------------------------------------------------------
        PetPopupChrome.CreateTitle(content, TitleH, "动作库", 14, Close);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 8f, 0f, FooterH + 6f);

        // ---- mood dropdown -------------------------------------------------
        var moodRow = PetUIFactory.Row(body, RowH, 6f, false);
        PetUIFactory.AnchorTop(moodRow, 0f, RowH);
        var moodCap = PetUIFactory.Label(moodRow, "动作分类", 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(moodCap.gameObject, 66f);
        var moodBtn = Sized(PetUIFactory.GhostBtn(moodRow, "happy", ToggleMoodPopup, 12), 28f);
        moodLabel = moodBtn.GetComponentInChildren<Text>();
        PetUIFactory.FlexibleWidth(moodBtn.gameObject);
        moodTriggerRt = (RectTransform)moodBtn.transform;

        // ---- actions header ------------------------------------------------
        var actionRow = PetUIFactory.Row(body, RowH - 2f, 6f, false);
        PetUIFactory.AnchorTop(actionRow, RowH + 4f, RowH - 2f);
        countLabel = PetUIFactory.Label(actionRow, "动作 0 个", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(countLabel.gameObject);
        var stopBtn = Sized(PetUIFactory.GhostBtn(actionRow, "停止", StopPlayback, 11), 28f);
        PetUIFactory.FixedWidth(stopBtn.gameObject, 46f);
        addBtn = Sized(PetUIFactory.GhostBtn(actionRow, "添加 bundle…", AddBundle, 11), 28f);
        PetUIFactory.FixedWidth(addBtn.gameObject, 108f);

        hintLabel = PetUIFactory.Label(body,
            "点「播放」试播当前分类的动作；删除仅从列表移除，不删除 .bundle 文件。",
            10, PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        PetUIFactory.AnchorTop((RectTransform)hintLabel.transform, 70f, 24f);

        // ---- scrollable action list (manual rows, no layout group) ----------
        var scroll = PetUIFactory.Scroll(body, out listScroll);
        listRoot = (RectTransform)listScroll.transform;
        listContent = scroll;
        var vlg = listContent.GetComponent<VerticalLayoutGroup>();
        if (vlg != null) vlg.enabled = false;
        var csf = listContent.GetComponent<ContentSizeFitter>();
        if (csf != null) csf.enabled = false;
        PetUIFactory.AnchorTop(listRoot, ListTop, ListRowStride + 10f);

        // ---- reuse row -----------------------------------------------------
        reuseRow = PetUIFactory.Row(body, RowH - 2f, 6f, false);
        PetUIFactory.AnchorBottom(reuseRow, 40f, RowH - 2f);
        reuseLabel = PetUIFactory.Label(reuseRow, "可加入：", 10, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        reuseLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        reuseLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.FlexibleWidth(reuseLabel.gameObject);
        var cycleReuse = Sized(PetUIFactory.GhostBtn(reuseRow, "换一个", CycleReuse, 10), 26f);
        PetUIFactory.FixedWidth(cycleReuse.gameObject, 52f);
        reuseAddBtn = Sized(PetUIFactory.GhostBtn(reuseRow, "加入", AddReuse, 10), 26f);
        PetUIFactory.FixedWidth(reuseAddBtn.gameObject, 44f);

        statusLabel = PetUIFactory.Label(body, "", 10, PetUIFactory.TextDim,
            TextAnchor.MiddleLeft, true);
        statusLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        statusLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.AnchorBottom((RectTransform)statusLabel.transform, 6f, 30f);

        // ---- footer --------------------------------------------------------
        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer.gameObject, 1f);
        var done = Sized(PetUIFactory.PrimaryBtn(footer, "完成", Close, 12), 26f);
        PetUIFactory.FixedWidth(done.gameObject, 88f);

        BuildMoodDropdown(root);

        root.gameObject.SetActive(false);
    }

    /// <summary>
    /// Dropdown = trigger button, a transparent click-catcher over the card, and a popup card
    /// listing all nine moods. Built after the footer so both overlays draw on top.
    /// </summary>
    private void BuildMoodDropdown(RectTransform host)
    {
        popupCatcher = new GameObject("MoodPopupCatcher", typeof(RectTransform), typeof(Image), typeof(Button));
        popupCatcher.transform.SetParent(host, false);
        var catcherRt = (RectTransform)popupCatcher.transform;
        PetUIFactory.Stretch(catcherRt, 0f, 0f, 0f, 0f);
        var catcherImg = popupCatcher.GetComponent<Image>();
        catcherImg.color = new Color(0f, 0f, 0f, 0.002f);
        catcherImg.raycastTarget = true;
        var catcherBtn = popupCatcher.GetComponent<Button>();
        catcherBtn.transition = Selectable.Transition.None;
        catcherBtn.onClick.AddListener(CloseMoodPopup);
        popupCatcher.SetActive(false);

        popupRt = PetUIFactory.Card(host, "MoodPopup", 10, PetUIFactory.CardBg, PetUIFactory.BorderColor);
        moodPopup = popupRt.gameObject;
        popupRt.anchorMin = new Vector2(0f, 1f);
        popupRt.anchorMax = new Vector2(0f, 1f);
        popupRt.pivot = new Vector2(0f, 1f);
        popupRt.sizeDelta = new Vector2(224f, Moods.Length * 24f + 12f);
        popupRt.anchoredPosition = Vector2.zero; // positioned on open via AlignMoodPopup

        moodOptionTexts.Clear();
        for (int i = 0; i < Moods.Length; i++)
        {
            int idx = i;
            var opt = Sized(PetUIFactory.GhostBtn(popupRt,
                CategoryLabel(i), () => SelectMood(idx), 11), 22f);
            PetUIFactory.AnchorTop((RectTransform)opt.transform, 6f + i * 24f, 22f, 6f);
            moodOptionTexts.Add(opt.GetComponentInChildren<Text>());
        }
        moodPopup.SetActive(false);
    }

    /// <summary>
    /// Line the popup up with the mood trigger: same left edge and width so the list reads as a
    /// true continuation of the box, dropped just below it. Uses world corners converted into the
    /// card's local space, which stays correct regardless of nested layout groups / canvas scale.
    /// </summary>
    private void AlignMoodPopup()
    {
        if (popupRt == null || moodTriggerRt == null || root == null) return;
        Canvas.ForceUpdateCanvases();

        var corners = new Vector3[4];
        moodTriggerRt.GetWorldCorners(corners);   // 0=BL 1=TL 2=TR 3=BR
        float leftLocal = root.InverseTransformPoint(corners[0]).x;
        float rightLocal = root.InverseTransformPoint(corners[3]).x;
        float bottomLocal = root.InverseTransformPoint(corners[0]).y;

        float width = Mathf.Max(180f, rightLocal - leftLocal);
        popupRt.sizeDelta = new Vector2(width, popupRt.sizeDelta.y);
        // anchor/pivot are (0,1) = card's top-left; root pivot is (0.5,0.5), so subtract
        // the card's half-extents from the desired local position to get anchoredPosition.
        float anchorTopLocal = root.rect.height * 0.5f;
        float anchorLeftLocal = -root.rect.width * 0.5f;
        popupRt.anchoredPosition = new Vector2(
            leftLocal - anchorLeftLocal,
            (bottomLocal - 4f) - anchorTopLocal);
    }

    /// <summary>Open the popup against the live PetConfig object (changes are saved immediately).</summary>
    public void Open(PetConfig cfg)
    {
        if (root == null) return;
        config = cfg;
        if (config == null) config = PetConfig.Load();
        library = config.motionLibrary;
        if (library == null)
        {
            library = new MotionLibraryConfig();
            config.motionLibrary = library;
        }
        if (library.idleClips == null) library.idleClips = new List<string>();
        if (library.idleSeedVersion < 1)
        {
            library.idleSeedVersion = 1;
            library.idleClips.Clear();
            library.idleClips.AddRange(AvatarAnimatorController.DefaultIdleClips);
        }
        if (library.sitLoopClips == null) library.sitLoopClips = new List<string>();
        if (library.sitLoopSeedVersion < 1)
        {
            library.sitLoopSeedVersion = 1;
            library.sitLoopClips.Clear();
            library.sitLoopClips.AddRange(AvatarAnimatorController.DefaultSitLoopClips);
        }
        moodIndex = 0;
        reuseIndex = 0;
        CloseMoodPopup();
        RefreshAll();
        SetStatus("已就绪", false);
        ApplyFit();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
    }

    private void RefreshAll()
    {
        RefreshMood();
        RefreshCategoryControls();
        RefreshList();
        RefreshReuse();
    }

    private void RefreshCategoryControls()
    {
        // Idle clips are hard-wired to blend-tree slots, so arbitrary bundles cannot be added
        // there. Sit-loop clips are loaded from bundles by name, so uploading works for them.
        if (addBtn != null)
        {
            addBtn.gameObject.SetActive(!IsIdleCategory);
            var addText = addBtn.GetComponentInChildren<Text>();
            if (addText != null) addText.text = AddButtonLabel;
        }
        if (hintLabel != null) hintLabel.text = HintText;
    }

    private static string CategoryLabel(int index)
    {
        if (index < 0 || index >= Moods.Length) return "";
        return Moods[index] + " · " + MoodNames[index];
    }

    private string CurrentCategory { get { return MoodNames[moodIndex]; } }

    // ---- shared wording ---------------------------------------------------
    // Every category manages the same kind of thing: a list of motion clips bound to it.
    // The wording therefore stays identical across 情绪 / 闲置 / 坐姿; only the category name
    // is interpolated. The single exception is the idle category, whose clips are hard-wired
    // to blend-tree slots and therefore cannot take an arbitrary imported bundle.

    /// <summary>"动作 3 个" — the count line, same shape for every category.</summary>
    private static string CountLabel(int count)
    {
        return "动作 " + count + " 个";
    }

    /// <summary>The button that imports a new .bundle into the current category.</summary>
    private static string AddButtonLabel
    {
        get { return "添加 bundle…"; }
    }

    /// <summary>The one-line help under the header.</summary>
    private string HintText
    {
        get
        {
            if (IsIdleCategory)
                return "点「播放」试播当前分类的动作；删除仅从列表移除，可用下方「加入」重新启用。";
            return "点「播放」试播当前分类的动作；删除仅从列表移除，不删除 .bundle 文件，可用下方「加入」重新启用。";
        }
    }

    /// <summary>The bottom "add an existing bundle" row label.</summary>
    private string ReuseLabelText
    {
        get
        {
            if (unassigned.Count > 0)
                return "可加入 " + unassigned.Count + "：" + FriendlyName(unassigned[reuseIndex]);
            return "可加入：无（全部已绑定）";
        }
    }

    /// <summary>Status line after a bundle was added to / removed from the current category.</summary>
    private string AddedStatus(string name)
    {
        return "已加入「" + CurrentCategory + "」" + name;
    }

    private string RemovedStatus(string name)
    {
        return "已从「" + CurrentCategory + "」移除 " + name;
    }

    private void RefreshMood()
    {
        if (moodLabel != null)
            moodLabel.text = CategoryLabel(moodIndex) + "  ▾";
        for (int i = 0; i < moodOptionTexts.Count; i++)
            if (moodOptionTexts[i] != null)
                moodOptionTexts[i].color = i == moodIndex ? PetUIFactory.Accent : PetUIFactory.TextMain;
    }

    private string CurrentMood { get { return Moods[moodIndex]; } }

    private MoodMotionEntry CurrentEntry
    {
        get { return library == null ? null : library.Find(CurrentMood); }
    }

    private void ToggleMoodPopup()
    {
        if (moodPopup == null) return;
        bool open = !moodPopup.activeSelf;
        if (popupCatcher != null) popupCatcher.SetActive(open);
        moodPopup.SetActive(open);
        if (open) { AlignMoodPopup(); RefreshMood(); }
    }

    private void CloseMoodPopup()
    {
        if (moodPopup != null) moodPopup.SetActive(false);
        if (popupCatcher != null) popupCatcher.SetActive(false);
    }

    private void SelectMood(int index)
    {
        if (index < 0 || index >= Moods.Length) return;
        moodIndex = index;
        reuseIndex = 0;
        CloseMoodPopup();
        RefreshAll();
        SetStatus("已切到：" + CategoryLabel(moodIndex), false);
    }

    /// <summary>Rebuild the rows from the persisted catalogue (bundles or idle playlist).</summary>
    private void RefreshList()
    {
        if (listContent == null) return;
        for (int i = listContent.childCount - 1; i >= 0; i--)
            Destroy(listContent.GetChild(i).gameObject);

        if (IsIdleCategory)
        {
            var idle = library != null ? library.idleClips : null;
            int idleCount = idle != null ? idle.Count : 0;
            if (countLabel != null) countLabel.text = CountLabel(idleCount);
            LayoutList(idleCount);
            for (int i = 0; i < idleCount; i++)
            {
                string clip = idle[i];
                CreateRow(i, FriendlyName(clip),
                    () => PlayIdleClip(clip), () => RemoveIdleClip(clip));
            }
        }
        else if (IsSitLoopCategory)
        {
            var sit = library != null ? library.sitLoopClips : null;
            int sitCount = sit != null ? sit.Count : 0;
            if (countLabel != null) countLabel.text = CountLabel(sitCount);
            LayoutList(sitCount);
            for (int i = 0; i < sitCount; i++)
            {
                string clip = sit[i];
                CreateRow(i, FriendlyName(clip),
                    () => PlaySitLoopClip(clip), () => RemoveSitLoopClip(clip));
            }
        }
        else
        {
            var entry = CurrentEntry;
            int count = entry != null && entry.bundles != null ? entry.bundles.Count : 0;
            if (countLabel != null) countLabel.text = CountLabel(count);
            LayoutList(count);
            for (int i = 0; i < count; i++)
            {
                string stem = entry.bundles[i];
                CreateRow(i, FriendlyName(stem),
                    () => Play(stem), () => Remove(stem));
            }
        }

        Canvas.ForceUpdateCanvases();
        if (listScroll != null) listScroll.verticalNormalizedPosition = 1f;
    }

    private void LayoutList(int count)
    {
        // Size the card to its content (capped) instead of leaving a tall empty scroll area.
        // FitToParent must honour this height: clamping back to the fixed 360f design height
        // made the list viewport overlap the reuse / status rows when many actions were listed.
        int visible = Mathf.Max(1, Mathf.Min(count, ListMaxRows));
        float listH = visible * ListRowStride + 10f;
        float bodyH = ListTop + listH + BottomZone;
        desiredRootH = bodyH + TitleH + 8f + FooterH + 6f + Inset;
        ApplyFit();

        // If the parent window is too small, cap the viewport to the space actually available
        // above the bottom zone so the rows never bleed into the reuse / status rows.
        float actualBodyH = Mathf.Max(0f, root.rect.height - Inset - TitleH - 8f - FooterH - 6f);
        float viewH = Mathf.Clamp(listH, 0f, Mathf.Max(0f, actualBodyH - ListTop - BottomZone));
        PetUIFactory.AnchorTop(listRoot, ListTop, viewH);
        listContent.sizeDelta = new Vector2(0f, Mathf.Max(count * ListRowStride + 8f, viewH));
        Canvas.ForceUpdateCanvases();
    }

    private void CreateRow(int i, string title, UnityEngine.Events.UnityAction onPlay,
        UnityEngine.Events.UnityAction onRemove)
    {
        var rowGo = new GameObject("MotionRow", typeof(RectTransform));
        rowGo.transform.SetParent(listContent, false);
        var row = (RectTransform)rowGo.transform;
        PetUIFactory.AnchorTop(row, 4f + i * ListRowStride, ListRowH, 6f);

        // Name occupies everything except the two right-aligned buttons.
        var label = PetUIFactory.Label(row, title, 11, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        var labelRt = (RectTransform)label.transform;
        labelRt.anchorMin = Vector2.zero;
        labelRt.anchorMax = Vector2.one;
        labelRt.offsetMin = new Vector2(8f, 2f);
        labelRt.offsetMax = new Vector2(-100f, -2f);
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 8;
        label.resizeTextMaxSize = 11;

        var play = Sized(PetUIFactory.GhostBtn(row, "播放", onPlay, 10), 24f);
        AnchorRight(play.transform, 52f, 46f, 24f);

        var del = Sized(PetUIFactory.GhostBtn(row, "删除", onRemove, 10), 24f);
        var delText = del.GetComponentInChildren<Text>();
        if (delText != null) delText.color = PetUIFactory.Danger;
        AnchorRight(del.transform, 2f, 46f, 24f);
    }

    private static void AnchorRight(Transform t, float fromRight, float width, float height)
    {
        var rt = (RectTransform)t;
        rt.anchorMin = new Vector2(1f, 0.5f);
        rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot = new Vector2(1f, 0.5f);
        rt.anchoredPosition = new Vector2(-fromRight, 0f);
        rt.sizeDelta = new Vector2(width, height);
    }

    private void Play(string stem)
    {
        var player = FindObjectOfType<EmotionMotionPlayer>();
        if (player == null) { SetStatus("动作播放组件未就绪"); return; }
        string msg;
        bool ok = player.PlayBundle(stem, out msg);
        SetStatus(msg, !ok);
    }

    /// <summary>"正在播放：xxx" — same wording for every category.</summary>
    private string PlayingStatus(string name)
    {
        return "正在播放：" + name;
    }

    private void PlayIdleClip(string clipName)
    {
        var ctrl = FindObjectOfType<AvatarAnimatorController>();
        if (ctrl == null) { SetStatus("动作播放组件未就绪"); return; }
        bool ok = ctrl.PlayIdleByName(clipName);
        SetStatus(ok ? PlayingStatus(FriendlyName(clipName)) : "该动作当前不在轮播清单里", !ok);
    }

    private void RemoveIdleClip(string clipName)
    {
        if (library == null) return;
        if (library.idleClips == null) library.idleClips = new List<string>();
        if (!library.idleClips.Remove(clipName)) return;
        Persist();
        RefreshAll();
        SetStatus(RemovedStatus(FriendlyName(clipName)), false);
    }

    private void PlaySitLoopClip(string clipName)
    {
        var ctrl = FindObjectOfType<AvatarAnimatorController>();
        if (ctrl == null) { SetStatus("动作播放组件未就绪"); return; }
        var clip = ctrl.ResolveSitLoopClip(clipName);
        if (clip == null) { SetStatus("找不到动作：" + FriendlyName(clipName)); return; }
        var player = FindObjectOfType<EmotionMotionPlayer>();
        if (player == null) { SetStatus("动作播放组件未就绪"); return; }
        string msg;
        bool ok = player.PlayClip(clip, FriendlyName(clipName), out msg, clipName);
        SetStatus(ok ? PlayingStatus(FriendlyName(clipName)) + " · " + clip.length.ToString("0.0") + "s" : msg, !ok);
    }

    private void RemoveSitLoopClip(string clipName)
    {
        if (library == null) return;
        if (library.sitLoopClips == null) library.sitLoopClips = new List<string>();
        if (!library.sitLoopClips.Remove(clipName)) return;
        Persist();
        RefreshAll();
        SetStatus(RemovedStatus(FriendlyName(clipName)), false);
    }

    private void StopPlayback()
    {
        var player = FindObjectOfType<EmotionMotionPlayer>();
        if (player == null) { SetStatus("动作播放组件未就绪"); return; }
        player.StopMotion();
        SetStatus("已停止播放", false);
    }

    /// <summary>Upload one or more .bundle files, then bind them to the selected mood.</summary>
    private void AddBundle()
    {
        if (IsIdleCategory)
        {
            SetStatus("闲置动作使用固定槽位，请在下方「加入」中选择已有动作");
            return;
        }
        var filters = new[]
        {
            new ExtensionFilter("Unity AssetBundle", "bundle", "unity3d", "assetbundle"),
            new ExtensionFilter("所有文件", "*")
        };
        string[] paths = StandaloneFileBrowser.OpenFilePanel(
            "选择动作 bundle（加入 " + CurrentCategory + "）", "", filters, true);
        if (paths == null || paths.Length == 0) return;
        StartCoroutine(AddBundleRoutine(paths));
    }

    private sealed class ImportItem
    {
        public string src;
        public string fullSrc;
        public string fullDest;
        public string stem;
        public bool needsCopy;
    }

    private IEnumerator AddBundleRoutine(string[] paths)
    {
        string dir = LibraryDir();
        var plan = new List<ImportItem>();
        int skipped = 0;
        try
        {
            Directory.CreateDirectory(dir);
            foreach (string src in paths)
            {
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) continue;
                string name = Path.GetFileName(src);
                string stem = Path.GetFileNameWithoutExtension(name);
                if (string.IsNullOrEmpty(stem)) continue;
                // The runtime loader always looks for <stem>.bundle, so normalise any accepted
                // Unity container extension (.unity3d/.assetbundle) to .bundle on import.
                string destName = stem + ".bundle";

                // Only validate fresh uploads; a file already inside the library is known-good.
                string fullSrc = Path.GetFullPath(src);
                string fullDest = Path.GetFullPath(Path.Combine(dir, destName));
                if (!string.Equals(fullSrc, fullDest, StringComparison.OrdinalIgnoreCase) &&
                    !ValidateBundle(src))
                {
                    skipped++;
                    continue;
                }
                plan.Add(new ImportItem
                {
                    src = src,
                    fullSrc = fullSrc,
                    fullDest = fullDest,
                    stem = stem,
                    needsCopy = !string.Equals(fullSrc, fullDest, StringComparison.OrdinalIgnoreCase)
                });
            }
        }
        catch (Exception e)
        {
            SetStatus("导入失败：" + e.Message);
            yield break;
        }

        if (plan.Count == 0 && skipped == 0) { SetStatus("没有选中有用的 bundle"); yield break; }

        // A bundle loaded via AssetBundle.LoadFromFile keeps the .bundle locked on Windows.
        // Release every handle that may point at a file we are about to overwrite before
        // copying (including the currently playing clip, the sit-loop cache and the dev player).
        bool anyCopy = false;
        for (int i = 0; i < plan.Count; i++) if (plan[i].needsCopy) { anyCopy = true; break; }
        if (anyCopy)
        {
            var player = FindObjectOfType<EmotionMotionPlayer>();
            var controllers = FindObjectsOfType<AvatarAnimatorController>();
            var dev = DevClipPlayer.Instance;
            for (int i = 0; i < plan.Count; i++)
            {
                var item = plan[i];
                if (!item.needsCopy) continue;
                if (controllers != null)
                {
                    for (int c = 0; c < controllers.Length; c++)
                    {
                        if (controllers[c] == null) continue;
                        if (player != null) player.StopIfPlayingStem(item.stem);
                        controllers[c].ReleaseSitLoopBundle(item.stem);
                    }
                }
                if (player != null) player.ReleaseBundle(item.stem);
                if (dev != null) dev.ReleaseBundleAt(item.fullDest);
            }
            // Give Unity a frame to finish unloading the bundles before the file copy.
            yield return null;
        }

        int added = 0;
        var failed = new List<string>();
        for (int i = 0; i < plan.Count; i++)
        {
            var item = plan[i];
            bool fileReady = !item.needsCopy;
            if (item.needsCopy)
            {
                for (int attempt = 0; attempt < 6 && !fileReady; attempt++)
                {
                    try
                    {
                        File.Copy(item.fullSrc, item.fullDest, true);
                        fileReady = true;
                        break;
                    }
                    catch (Exception e)
                    {
                        if (attempt == 5)
                        {
                            Debug.LogWarning("[MotionLibrary] overwrite failed " + item.fullDest + ": " + e.Message);
                            break;
                        }
                    }
                    yield return new WaitForSecondsRealtime(0.08f);
                }
            }
            if (!fileReady)
            {
                failed.Add(item.stem);
                continue;
            }

            if (IsSitLoopCategory)
            {
                if (library.sitLoopClips == null) library.sitLoopClips = new List<string>();
                if (!library.sitLoopClips.Contains(item.stem))
                {
                    library.sitLoopClips.Add(item.stem);
                    added++;
                }
                else skipped++;
            }
            else
            {
                var entry = library.Ensure(CurrentMood);
                if (entry.bundles == null) entry.bundles = new List<string>();
                if (!entry.bundles.Contains(item.stem))
                {
                    entry.bundles.Add(item.stem);
                    added++;
                }
                else skipped++;
            }
        }

        if (added == 0 && skipped == 0 && failed.Count == 0) { SetStatus("没有选中有用的 bundle"); yield break; }
        Persist();
        RefreshAll();
        string msg = "已加入 " + added + " 个动作" + (skipped > 0 ? "，跳过 " + skipped + " 个" : "");
        if (failed.Count > 0)
        {
            msg += (added > 0 ? "；" : "") + failed.Count + " 个覆盖失败（文件被占用：" + string.Join("、", failed) + "）";
            SetStatus(msg, true);
        }
        else SetStatus(msg, added > 0);
    }

    private bool ValidateBundle(string path)
    {
        AssetBundle ab = null;
        try
        {
            ab = AssetBundle.LoadFromFile(path);
            if (ab == null) return false;
            var clips = ab.LoadAllAssets<AnimationClip>();
            return clips != null && clips.Length > 0;
        }
        catch { return false; }
        finally
        {
            if (ab != null)
            {
                try { ab.Unload(true); } catch { }
            }
        }
    }

    private void Remove(string stem)
    {
        var entry = CurrentEntry;
        if (entry == null || entry.bundles == null) return;
        entry.bundles.Remove(stem);
        Persist();
        RefreshAll();
        SetStatus(RemovedStatus(FriendlyName(stem)) + "（文件保留）", false);
    }

    /// <summary>Add a bundle that already ships in StreamingAssets, without copying anything.</summary>
    private void AddReuse()
    {
        if (unassigned.Count == 0 || reuseIndex >= unassigned.Count) return;
        string stem = unassigned[reuseIndex];
        if (IsIdleCategory)
        {
            if (library == null) return;
            if (library.idleClips == null) library.idleClips = new List<string>();
            if (!library.idleClips.Contains(stem)) library.idleClips.Add(stem);
            Persist();
            reuseIndex = 0;
            RefreshAll();
            SetStatus(AddedStatus(FriendlyName(stem)), false);
            return;
        }
        if (IsSitLoopCategory)
        {
            if (library == null) return;
            if (library.sitLoopClips == null) library.sitLoopClips = new List<string>();
            if (!library.sitLoopClips.Contains(stem)) library.sitLoopClips.Add(stem);
            Persist();
            reuseIndex = 0;
            RefreshAll();
            SetStatus(AddedStatus(FriendlyName(stem)), false);
            return;
        }
        var entry = library.Ensure(CurrentMood);
        if (entry.bundles == null) entry.bundles = new List<string>();
        entry.bundles.Add(stem);
        Persist();
        reuseIndex = 0;
        RefreshAll();
        SetStatus(AddedStatus(FriendlyName(stem)), false);
    }

    private void CycleReuse()
    {
        if (unassigned.Count == 0) return;
        reuseIndex = (reuseIndex + 1) % unassigned.Count;
        RefreshReuse();
    }

    private void RefreshReuse()
    {
        unassigned.Clear();
        if (IsIdleCategory)
        {
            var active = library != null ? library.idleClips : null;
            for (int i = 0; i < AvatarAnimatorController.IdleSlotOrder.Length; i++)
            {
                string name = AvatarAnimatorController.IdleSlotOrder[i];
                if (active == null || !active.Contains(name)) unassigned.Add(name);
            }
        }
        else if (IsSitLoopCategory)
        {
            var active = library != null ? library.sitLoopClips : null;
            // Curated seated clips first, then any other imported bundle that can be previewed.
            for (int i = 0; i < AvatarAnimatorController.SitLoopOrder.Length; i++)
            {
                string name = AvatarAnimatorController.SitLoopOrder[i];
                if (active == null || !active.Contains(name)) unassigned.Add(name);
            }
            string dir = LibraryDir();
            if (Directory.Exists(dir))
            {
                foreach (string path in Directory.GetFiles(dir, "*.bundle"))
                {
                    string stem = Path.GetFileNameWithoutExtension(path);
                    if (!unassigned.Contains(stem) && (active == null || !active.Contains(stem)))
                        unassigned.Add(stem);
                }
            }
        }
        else
        {
            string dir = LibraryDir();
            if (Directory.Exists(dir))
            {
                foreach (string path in Directory.GetFiles(dir, "*.bundle"))
                {
                    string stem = Path.GetFileNameWithoutExtension(path);
                    bool used = false;
                    if (library != null && library.moods != null)
                    {
                        foreach (var e in library.moods)
                        {
                            if (e == null || e.bundles == null) continue;
                            if (e.bundles.Contains(stem)) { used = true; break; }
                        }
                    }
                    if (!used) unassigned.Add(stem);
                }
            }
        }
        if (!IsIdleCategory && !IsSitLoopCategory) unassigned.Sort(StringComparer.OrdinalIgnoreCase);
        if (reuseIndex >= unassigned.Count) reuseIndex = 0;

        if (reuseLabel != null)
        {
            Canvas.ForceUpdateCanvases();
            reuseLabel.text = Ellipsize(reuseLabel, ReuseLabelText);
        }
        if (reuseAddBtn != null) reuseAddBtn.interactable = unassigned.Count > 0;
    }

    private static string LibraryDir()
    {
        return Path.Combine(Application.streamingAssetsPath, "pet-animations");
    }

    private void Persist()
    {
        if (config == null) return;
        config.motionLibrary = library;
        config.Save();
        // Only hand over the edited catalogue: clearing the clip cache here used to stop the
        // action that was playing every time any list entry was added/removed. Bundles are
        // released selectively by AddBundleRoutine right before a file is overwritten.
        var player = FindObjectOfType<EmotionMotionPlayer>();
        if (player != null) player.SetLibrary(library);
        var controllers = FindObjectsOfType<AvatarAnimatorController>();
        if (controllers != null)
            foreach (var c in controllers)
                if (c != null) c.SetIdleLibrary(library);
    }

    private static string FriendlyName(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return "";
        if (string.Equals(stem, "BETA_PET_WINDOW_LAY", StringComparison.OrdinalIgnoreCase))
            return "原版趴下 (BETA_PET_WINDOW_LAY)";
        string s = stem.TrimStart('@');
        // Converter output repeats the take name: ka_idle28_laugh_ka_idle28_laugh.
        int n = (s.Length - 1) / 2;
        if (s.Length % 2 == 1 && n > 8 && s[n] == '_' &&
            string.CompareOrdinal(s, 0, s, n + 1, n) == 0)
            return s.Substring(0, n);
        return s;
    }

    private static Button Sized(Button btn, float height)
    {
        PetUIFactory.Height(btn.gameObject, height);
        return btn;
    }

    private void SetStatus(string msg, bool notify = true)
    {
        if (statusLabel != null)
        {
            Canvas.ForceUpdateCanvases();
            statusLabel.text = Ellipsize(statusLabel, msg ?? "");
        }
        if (notify && OnNotify != null) OnNotify(msg);
    }

    /// <summary>Keep single-line status / reuse labels inside their row instead of crossing buttons.</summary>
    private static string Ellipsize(Text label, string full)
    {
        if (string.IsNullOrEmpty(full)) return "";
        float width = label.rectTransform.rect.width;
        if (width < 8f) return full;
        width -= 1f;
        var gen = label.cachedTextGeneratorForLayout;
        if (gen == null) return full;
        var settings = label.GetGenerationSettings(Vector2.zero);
        float ppu = Mathf.Max(0.01f, label.pixelsPerUnit);
        if (gen.GetPreferredWidth(full, settings) / ppu <= width) return full;
        const string tail = "…";
        if (gen.GetPreferredWidth(tail, settings) / ppu > width) return "";
        int lo = 0, hi = full.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (gen.GetPreferredWidth(full.Substring(0, mid) + tail, settings) / ppu <= width) lo = mid;
            else hi = mid - 1;
        }
        return full.Substring(0, lo) + tail;
    }

    private void ApplyFit()
    {
        PetPopupChrome.FitToParent(root, EditorW, desiredRootH, Inset, 250f, MinRootH);
    }

    public void Close()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        CloseMoodPopup();
        if (listScroll != null) listScroll.verticalNormalizedPosition = 1f;
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else root.gameObject.SetActive(false);
    }

    void OnDisable()
    {
        if (scrim != null && scrim.gameObject.activeSelf) scrim.gameObject.SetActive(false);
    }
}
