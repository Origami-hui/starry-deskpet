using System;
using System.Collections.Generic;
using System.Diagnostics;
using SFB;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The third main-menu card: 技能. Lists user + bundled SKILL.md skills, lets the user create,
/// edit, import (folder / zip), enable/disable, delete, change the skills folder, and "使用" a
/// skill (jump to the latest writable conversation with "/name " prefilled).
/// </summary>
public class PetSkillsPanel : MonoBehaviour
{
    private const float TitleH = 38f;
    private const float ToolbarH = 28f;
    private const float ListTop = TitleH + 10f + ToolbarH + 8f;   // 84
    private const float ListBottom = 28f;                        // path line below the list
    private const float CardPad = 10f;
    private const float DescLineH = 15f;
    private const float TextWidth = 286f;

    private RectTransform canvasRt;
    private RectTransform root;
    private PetPanelDrag drag;
    private RectTransform list;
    private ScrollRect scroll;
    private Text titleText;
    private Text pathLabel;
    private Text statusText;
    private PetConfig config;
    private ChatController chat;

    private string confirmDeleteName;
    private float confirmDeleteUntil;
    private string statusMessage;
    private float statusUntil;
    private bool subscribed;

    // ---- editor popup (built under the card so it is centered on it) -------
    private RectTransform editorScrim;
    private RectTransform editorRoot;
    private PetPanelTransition editorTransition;
    private InputField editorName;
    private InputField editorDesc;
    private InputField editorWhen;
    private InputField editorBody;
    private Text editorError;
    private Text editorTitle;
    private bool creatingNew;

    /// <summary>Raised when the user clicks 使用 on a skill.</summary>
    public Action<PetSkill> OnUseSkill;
    /// <summary>Raised when config changed (path / disabled list) and backends should be re-applied.</summary>
    public Action<PetConfig> OnConfigChanged;
    /// <summary>Toast hook for the HUD.</summary>
    public Action<string> OnNotify;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }
    public RectTransform Root { get { return root; } }
    public Vector2 RootPosition { get { return PetPanelChrome.RootPosition(root); } }

    public void Build(Transform canvas, PetConfig cfg, ChatController controller)
    {
        config = cfg;
        chat = controller;
        canvasRt = canvas as RectTransform;

        root = PetPanelChrome.CreateRoot(canvas, "SkillsPanel");
        drag = PetPanelChrome.AddDrag(root, canvasRt);
        var content = PetPanelChrome.AddTitle(root, "技能", () => Show(false), TitleH, out titleText);

        // Toolbar: 新建 | 导入 | 打开目录 | 更改路径
        var toolbar = PetUIFactory.Row(content, ToolbarH, 5f, false);
        PetUIFactory.AnchorTop(toolbar, TitleH + 10f, ToolbarH);
        var newBtn = PetUIFactory.GhostBtn(toolbar, "新建", OpenNewEditor, 11);
        PetUIFactory.FlexibleWidth(newBtn.gameObject, 1f);
        var importBtn = PetUIFactory.GhostBtn(toolbar, "导入", ImportSkill, 11);
        PetUIFactory.FlexibleWidth(importBtn.gameObject, 1f);
        var openBtn = PetUIFactory.GhostBtn(toolbar, "打开目录", OpenRootFolder, 11);
        PetUIFactory.FlexibleWidth(openBtn.gameObject, 1f);
        var pathBtn = PetUIFactory.GhostBtn(toolbar, "更改路径", ChangeRootFolder, 11);
        PetUIFactory.FlexibleWidth(pathBtn.gameObject, 1f);

        // Scroll list
        list = PetUIFactory.Scroll(content, out scroll);
        PetUIFactory.FillBetween((RectTransform)scroll.transform, ListTop, ListBottom);

        // Bottom path line (full path in hover tooltip)
        pathLabel = PetUIFactory.Label(content, "", 10, PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        pathLabel.verticalOverflow = VerticalWrapMode.Truncate;
        PetUIFactory.AnchorBottom((RectTransform)pathLabel.transform, 4f, 16f);
        pathLabel.raycastTarget = true;
        pathLabel.gameObject.AddComponent<PetHintHover>().Bind("");

        BuildEditor(content);

        if (!subscribed)
        {
            PetSkillStore.Changed += OnStoreChanged;
            subscribed = true;
        }
        root.gameObject.SetActive(false);
    }

    void OnDestroy()
    {
        if (subscribed) { PetSkillStore.Changed -= OnStoreChanged; subscribed = false; }
    }

    void Update()
    {
        if (confirmDeleteName != null && Time.unscaledTime > confirmDeleteUntil)
        {
            confirmDeleteName = null;
            RebuildList();
        }
        if (statusUntil > 0f && Time.unscaledTime > statusUntil)
        {
            statusUntil = 0f;
            statusMessage = null;
            RefreshPathLabel();
        }
    }

    /// <summary>Reconfigure after settings were applied elsewhere.</summary>
    public void SetConfig(PetConfig cfg)
    {
        config = cfg;
        PetSkillStore.Configure(cfg);
        if (IsVisible) RebuildList();
    }

    public void Show(bool visible)
    {
        if (root == null) return;
        if (!visible) CloseEditorNow();
        bool changed = PetPanelChrome.Show(root, visible, ShowNow);
        if (changed) { if (visible) PetAudio.PanelOpen(); else PetAudio.PanelClose(); }
    }

    public void HideWithoutLayout()
    {
        CloseEditorNow();
        PetPanelChrome.HideWithoutLayout(root);
    }

    public void ShiftByScreen(Vector2 deltaPixels)
    {
        PetPanelChrome.ShiftByScreen(root, drag, deltaPixels);
    }

    public bool ContainsScreenPoint(Vector2 screenPoint)
    {
        return PetPanelChrome.ContainsScreenPoint(root, screenPoint);
    }

    private void ShowNow()
    {
        if (root == null) return;
        var tr = root.GetComponent<PetPanelTransition>();
        if (root.gameObject.activeSelf && (tr == null || !tr.IsClosing)) return;
        root.gameObject.SetActive(true);
        Canvas.ForceUpdateCanvases();
        if (drag != null) drag.PlaceBesidePet();
        if (tr != null) tr.Open();
        else root.localScale = Vector3.one;
        RebuildList();
    }

    private void OnStoreChanged()
    {
        if (IsVisible) RebuildList();
    }

    public void Refresh()
    {
        if (config == null) config = PetConfig.Load();
        PetSkillStore.Configure(config);
        if (IsVisible) RebuildList();
    }

    // ---- list -------------------------------------------------------------

    private void RefreshPathLabel()
    {
        if (pathLabel == null) return;
        if (!string.IsNullOrEmpty(statusMessage))
        {
            pathLabel.text = statusMessage;
            pathLabel.color = PetUIFactory.Accent;
            return;
        }
        string rootDir = PetSkillStore.RootDir;
        pathLabel.text = "技能目录：" + ElidePath(rootDir);
        pathLabel.color = PetUIFactory.TextFaint;
        var hint = pathLabel.GetComponent<PetHintHover>();
        if (hint != null) hint.Bind(rootDir);
    }

    private void SetStatus(string msg, float seconds = 2.6f)
    {
        statusMessage = msg;
        statusUntil = Time.unscaledTime + seconds;
        RefreshPathLabel();
        if (OnNotify != null) OnNotify(msg);
    }

    private static string ElidePath(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        if (p.Length <= 46) return p;
        return p.Substring(0, 14) + "…" + p.Substring(p.Length - 28);
    }

    private void RebuildList()
    {
        if (list == null) return;
        for (int i = list.childCount - 1; i >= 0; i--)
            Destroy(list.GetChild(i).gameObject);
        RefreshPathLabel();

        var skills = PetSkillStore.List();
        if (skills.Count == 0)
        {
            var empty = PetUIFactory.Label(list,
                "还没有技能\n点上方「新建」创建一个，或用「导入」装一个技能包\n也可以直接对 Starry 说「把这个流程记成技能」",
                12, PetUIFactory.TextFaint, TextAnchor.UpperCenter, true);
            PetUIFactory.Height(empty.gameObject, 90f);
            return;
        }
        foreach (var sk in skills) BuildCard(sk);
    }

    private void BuildCard(PetSkill sk)
    {
        string desc = string.IsNullOrWhiteSpace(sk.Description) ? "（没有描述）" : sk.Description.Trim();
        int descLines = EstimateLines(desc, 11, TextWidth);
        bool hasError = !string.IsNullOrEmpty(sk.ParseError);
        float h = CardPad + 22f + descLines * DescLineH + (hasError ? 16f : 0f) + 26f + 6f;

        var card = PetUIFactory.Card(list, "SkillCard", 10,
            new Color(0.976f, 0.976f, 0.984f, 1f), PetUIFactory.BorderColor);
        PetUIFactory.Height(card.gameObject, h);

        // Title row: name + source tag
        var nameLabel = PetUIFactory.Label(card, sk.Name ?? "(未命名)", 12, PetUIFactory.TextMain,
            TextAnchor.UpperLeft, false, true);
        nameLabel.supportRichText = false;
        nameLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
        var nrt = (RectTransform)nameLabel.transform;
        nrt.anchorMin = new Vector2(0, 1); nrt.anchorMax = new Vector2(1, 1);
        nrt.pivot = new Vector2(0, 1);
        nrt.offsetMin = new Vector2(CardPad, -CardPad - 20f);
        nrt.offsetMax = new Vector2(-64f, -CardPad);

        string tag = sk.Disabled ? "已停用 · " + sk.SourceLabel : sk.SourceLabel;
        var tagLabel = PetUIFactory.Label(card, tag, 9, sk.Disabled ? PetUIFactory.TextFaint : PetUIFactory.Accent,
            TextAnchor.UpperRight, false);
        var trt = (RectTransform)tagLabel.transform;
        trt.anchorMin = new Vector2(1, 1); trt.anchorMax = new Vector2(1, 1);
        trt.pivot = new Vector2(1, 1);
        trt.sizeDelta = new Vector2(58f, 16f);
        trt.anchoredPosition = new Vector2(-CardPad, -CardPad - 2f);

        // Description
        float y = CardPad + 22f;
        var descLabel = PetUIFactory.Label(card, desc, 11,
            sk.Disabled ? PetUIFactory.TextFaint : PetUIFactory.TextDim, TextAnchor.UpperLeft, true);
        descLabel.supportRichText = false;
        descLabel.verticalOverflow = VerticalWrapMode.Truncate;
        var drt = (RectTransform)descLabel.transform;
        drt.anchorMin = new Vector2(0, 1); drt.anchorMax = new Vector2(1, 1);
        drt.pivot = new Vector2(0, 1);
        drt.offsetMin = new Vector2(CardPad, -y - descLines * DescLineH);
        drt.offsetMax = new Vector2(-CardPad, -y);
        y += descLines * DescLineH;

        if (hasError)
        {
            var errLabel = PetUIFactory.Label(card, sk.ParseError, 10, PetUIFactory.Danger,
                TextAnchor.UpperLeft, false);
            errLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            var ert = (RectTransform)errLabel.transform;
            ert.anchorMin = new Vector2(0, 1); ert.anchorMax = new Vector2(1, 1);
            ert.pivot = new Vector2(0, 1);
            ert.offsetMin = new Vector2(CardPad, -y - 15f);
            ert.offsetMax = new Vector2(-CardPad, -y);
            y += 16f;
        }

        // Actions: 使用 | 编辑 | 停用/启用 | 删除
        var actions = PetUIFactory.Row(card, 24f, 4f, false);
        PetUIFactory.AnchorBottom(actions, 6f, 24f);
        var useBtn = PetUIFactory.PrimaryBtn(actions, "使用", () =>
        {
            if (OnUseSkill != null) OnUseSkill(sk);
        }, 11);
        PetUIFactory.FlexibleWidth(useBtn.gameObject, 1.15f);

        string name = sk.Name;
        bool builtin = sk.IsBuiltin;
        if (!builtin)
        {
            var editBtn = PetUIFactory.GhostBtn(actions, "编辑", () => OpenEditEditor(name), 11);
            PetUIFactory.FlexibleWidth(editBtn.gameObject, 1f);
        }
        else
        {
            var info = PetUIFactory.GhostBtn(actions, "详情", () => OpenEditEditor(name), 11);
            PetUIFactory.FlexibleWidth(info.gameObject, 1f);
        }

        bool deleting = confirmDeleteName == name;
        var toggleBtn = PetUIFactory.GhostBtn(actions, sk.Disabled ? "启用" : "停用", () =>
        {
            string err;
            bool ok = PetSkillStore.SetDisabled(name, !sk.Disabled, out err);
            SetStatus(ok ? (sk.Disabled ? "已启用技能 " + name : "已停用技能 " + name) : (err ?? "操作失败"),
                ok ? 2f : 3f);
            RebuildList();
            NotifyConfigChanged();
        }, 11, sk.Disabled ? PetUIFactory.Ok : PetUIFactory.TextDim);
        PetUIFactory.FlexibleWidth(toggleBtn.gameObject, 1f);

        if (!builtin)
        {
            var delBtn = PetUIFactory.GhostBtn(actions, deleting ? "确认删除?" : "删除",
                () => DeleteSkill(name), 11, PetUIFactory.Danger);
            PetUIFactory.FlexibleWidth(delBtn.gameObject, deleting ? 1.3f : 1f);
        }
    }

    private static int EstimateLines(string text, int fontSize, float width)
    {
        if (string.IsNullOrEmpty(text)) return 1;
        float units = 0f;
        foreach (char c in text)
        {
            if (c == '\n') { units += width; continue; }
            if (c >= 0x2E80) units += 1f;
            else if (c == ' ') units += 0.3f;
            else units += 0.56f;
        }
        int lines = Mathf.Max(1, Mathf.CeilToInt(units * fontSize / width));
        return Mathf.Min(lines, 3);
    }

    // ---- actions ----------------------------------------------------------

    private void DeleteSkill(string name)
    {
        if (confirmDeleteName != name)
        {
            confirmDeleteName = name;
            confirmDeleteUntil = Time.unscaledTime + 3f;
            RebuildList();
            return;
        }
        confirmDeleteName = null;
        string err;
        bool ok = PetSkillStore.Delete(name, out err);
        SetStatus(ok ? "已删除技能 " + name : (err ?? "删除失败"), ok ? 2f : 3f);
        RebuildList();
        if (ok) NotifyConfigChanged();
    }

    private void OpenRootFolder()
    {
        try
        {
            PetSkillStore.EnsureRoot();
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + PetSkillStore.RootDir + "\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception e)
        {
            SetStatus("打开目录失败：" + e.Message, 3f);
        }
    }

    private void ImportSkill()
    {
        PetSkillStore.EnsureRoot();
        string picked = null;
        try
        {
            var files = StandaloneFileBrowser.OpenFilePanel("导入技能（.zip 技能包）", PetSkillStore.RootDir,
                new[] { new ExtensionFilter("技能压缩包 (*.zip)", "zip") }, false);
            if (files != null && files.Length > 0) picked = files[0];
        }
        catch (Exception e)
        {
            SetStatus("打开文件选择框失败：" + e.Message, 3f);
            return;
        }
        // Fall back to folder import when the user cancels? Offer folder pick via long path:
        if (string.IsNullOrEmpty(picked))
        {
            try
            {
                var dirs = StandaloneFileBrowser.OpenFolderPanel("选择包含 SKILL.md 的技能文件夹（取消则放弃）", PetSkillStore.RootDir, false);
                if (dirs != null && dirs.Length > 0) picked = dirs[0];
            }
            catch { }
        }
        if (string.IsNullOrEmpty(picked)) return;

        string err = null;
        bool ok;
        string summary;
        if (picked.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            List<string> names;
            ok = PetSkillStore.ImportZip(picked, true, out names, out err);
            summary = ok ? "已导入技能：" + string.Join("、", names) : null;
        }
        else
        {
            string name;
            ok = PetSkillStore.ImportFolder(picked, true, out name, out err);
            summary = ok ? "已导入技能：" + (name ?? "") : null;
        }
        SetStatus(ok ? summary : (err ?? "导入失败"), ok ? 2.6f : 3.2f);
        RebuildList();
        if (ok) NotifyConfigChanged();
    }

    private void ChangeRootFolder()
    {
        string newDir = null;
        try
        {
            var dirs = StandaloneFileBrowser.OpenFolderPanel("选择技能存放目录", PetSkillStore.RootDir, false);
            if (dirs != null && dirs.Length > 0) newDir = dirs[0];
        }
        catch (Exception e)
        {
            SetStatus("打开文件夹选择框失败：" + e.Message, 3f);
            return;
        }
        if (string.IsNullOrEmpty(newDir)) return;
        if (string.Equals(newDir.Replace('\\', '/').TrimEnd('/'),
                PetSkillStore.RootDir.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return;

        string err;
        int moved = PetSkillStore.MoveAllTo(newDir, out err);
        if (!string.IsNullOrEmpty(err))
        {
            SetStatus(err, 3.2f);
            return;
        }
        if (config == null) config = PetConfig.Load();
        if (config.skills == null) config.skills = new SkillsConfig();
        string def = PetSkillStore.DefaultRootDir;
        config.skills.rootDir = string.Equals(newDir.Replace('\\', '/').TrimEnd('/'),
            def.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ? "" : newDir;
        config.Save();
        PetSkillStore.Configure(config);
        SetStatus(moved > 0
            ? "技能目录已更改，并迁移了 " + moved + " 项"
            : "技能目录已更改", 2.8f);
        RebuildList();
        NotifyConfigChanged();
    }

    private void NotifyConfigChanged()
    {
        if (OnConfigChanged != null) OnConfigChanged(config);
    }

    // ---- editor popup -----------------------------------------------------

    private void BuildEditor(RectTransform parent)
    {
        editorScrim = PetPopupChrome.CreateScrim(parent, "SkillEditorScrim", CloseEditor);
        editorRoot = PetPopupChrome.CreateDialog(parent, "SkillEditor", 336f, 486f, out editorTransition, 0.92f);
        var ec = PetUIFactory.Inset(editorRoot, "Content", 14f, 0f, 14f, 14f);
        editorTitle = PetPopupChrome.CreateTitle(ec, 30f, "编辑技能", 14, CloseEditor);

        editorName = PetUIFactory.FormInputRow(ec, "名称", "kebab-case，如 weekly-report", 40f, 48f);
        editorName.characterLimit = 48;
        editorDesc = PetUIFactory.FormInputRow(ec, "描述", "一句话说明这个技能做什么", 78f, 48f);
        editorDesc.characterLimit = 500;
        editorWhen = PetUIFactory.FormInputRow(ec, "适用", "什么时候该用（可选）", 116f, 48f);
        editorWhen.characterLimit = 200;

        var bodyLabel = PetUIFactory.Label(ec, "正文（模型照着执行的步骤，支持 Markdown）", 11,
            PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
        var blrt = (RectTransform)bodyLabel.transform;
        blrt.anchorMin = new Vector2(0, 1); blrt.anchorMax = new Vector2(1, 1);
        blrt.pivot = new Vector2(0, 1);
        blrt.offsetMin = new Vector2(0, -172f);
        blrt.offsetMax = new Vector2(0, -154f);

        editorBody = PetUIFactory.InputArea(ec, "1. 先确认……\n2. 然后……", 12);
        editorBody.lineType = InputField.LineType.MultiLineNewline;
        var brt = (RectTransform)editorBody.transform;
        brt.anchorMin = new Vector2(0, 0); brt.anchorMax = new Vector2(1, 1);
        brt.offsetMin = new Vector2(0f, 42f);
        brt.offsetMax = new Vector2(0f, -176f);

        editorError = PetUIFactory.Label(ec, "", 10, PetUIFactory.Danger, TextAnchor.MiddleLeft, false);
        editorError.horizontalOverflow = HorizontalWrapMode.Overflow;
        PetUIFactory.AnchorBottom((RectTransform)editorError.transform, 36f, 14f);

        PetPopupChrome.CreateFooter(ec, 30f, SaveEditor, "保存");

        if (editorScrim != null) editorScrim.gameObject.SetActive(false);
        editorRoot.gameObject.SetActive(false);
    }

    private void OpenNewEditor()
    {
        creatingNew = true;
        ShowEditor(null);
    }

    private void OpenEditEditor(string name)
    {
        creatingNew = false;
        ShowEditor(PetSkillStore.Get(name));
    }

    private void ShowEditor(PetSkill skill)
    {
        if (editorRoot == null) return;
        if (editorTitle != null) editorTitle.text = creatingNew ? "新建技能" : (skill != null && skill.IsBuiltin ? "内置技能（只读）" : "编辑技能");
        editorName.text = skill != null ? skill.Name : "";
        editorDesc.text = skill != null ? skill.Description : "";
        editorWhen.text = skill != null ? skill.WhenToUse : "";
        editorBody.text = skill != null ? PetSkillStore.ReadBody(skill.Name, PetSkillStore.MaxBodyChars) : "";
        bool readOnly = skill != null && skill.IsBuiltin;
        editorName.interactable = !readOnly && !creatingNew ? true : !readOnly;
        editorDesc.interactable = !readOnly;
        editorWhen.interactable = !readOnly;
        editorBody.interactable = !readOnly;
        editorError.text = readOnly ? "内置技能只读，可停用，或新建一个自己的技能" : "";
        if (editorScrim != null) editorScrim.gameObject.SetActive(true);
        editorRoot.gameObject.SetActive(true);
        editorRoot.SetAsLastSibling();
        if (editorScrim != null) editorScrim.SetAsLastSibling();
        editorRoot.SetAsLastSibling();
        if (editorTransition != null) editorTransition.Open();
        else editorRoot.localScale = Vector3.one;
        editorRoot.sizeDelta = new Vector2(Mathf.Min(336f, Mathf.Max(240f, root.rect.width - 8f)), 486f);
        editorRoot.anchoredPosition = Vector2.zero;
    }

    private void CloseEditor()
    {
        if (editorRoot == null || !editorRoot.gameObject.activeSelf) return;
        if (editorScrim != null) editorScrim.gameObject.SetActive(false);
        if (editorTransition != null)
            editorTransition.Close(() => { if (editorRoot != null) editorRoot.gameObject.SetActive(false); });
        else editorRoot.gameObject.SetActive(false);
    }

    private void CloseEditorNow()
    {
        if (editorRoot == null) return;
        if (editorTransition != null) editorTransition.SnapOpen();
        editorRoot.gameObject.SetActive(false);
        if (editorScrim != null) editorScrim.gameObject.SetActive(false);
    }

    private void SaveEditor()
    {
        if (editorRoot == null) return;
        var existing = creatingNew ? null : PetSkillStore.Get(editorName.text.Trim());
        if (existing != null && existing.IsBuiltin)
        {
            editorError.text = "内置技能只读，可停用，或另建一个";
            return;
        }
        string err;
        if (creatingNew)
        {
            PetSkill created;
            bool ok = PetSkillStore.Create(editorName.text.Trim(), editorDesc.text, editorBody.text,
                editorWhen.text, out created, out err);
            if (!ok) { editorError.text = err ?? "创建失败"; return; }
            SetStatus("已创建技能 " + created.Name, 2.2f);
        }
        else
        {
            bool ok = PetSkillStore.Update(editorName.text.Trim(), editorName.text.Trim(), editorDesc.text,
                editorBody.text, editorWhen.text, out err);
            if (!ok) { editorError.text = err ?? "保存失败"; return; }
            SetStatus("已保存技能 " + editorName.text.Trim(), 2.2f);
        }
        CloseEditor();
        RebuildList();
        NotifyConfigChanged();
    }
}
