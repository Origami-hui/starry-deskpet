using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Popup for DSH-brain-only credentials and model. Deliberately separate from the chat LLM
/// settings: the DSH runtime only talks to DeepSeek, so changing the chat provider must never
/// overwrite (or be overwritten by) the brain's key. Mirrors <see cref="PetPromptEditor"/>'s
/// scrim + scale transition so it behaves the same on the transparent pet window.
/// </summary>
public class PetDshConfigEditor : MonoBehaviour
{
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float RowH = 34f;
    private const float EditorW = 360f;
    private const float EditorH = 512f;
    private const float Inset = 14f;
    private static readonly Color PetEnabledGreen = new Color(0.20f, 0.72f, 0.36f, 1f);

    /// <summary>
    /// 每个桌宠内置工具的用途与禁用影响（只给人看的 hover 说明，不进模型的工具定义）。
    /// 禁用只是不再把该工具提供给模型，不会卸载任何东西；这里把「禁用了会怎样」写清楚，
    /// 免得再把内置工具当成外部装的插件。
    /// </summary>
    private static readonly Dictionary<string, string> ToolHints = new Dictionary<string, string>
    {
        { "set_emotion",
            "用途：情绪明显时让模型设置桌宠的表情与情绪强度，驱动 VRM 表情、动作和语音语气。\n" +
            "禁用影响：从工具列表与性格提示里移除；但回复里的 [mood:情绪|强度] 标记仍然生效，表情与情绪系统照常工作。" },
        { "play_motion",
            "用途：让模型主动播放 dance / happy / shy / wave 四个身体动作。\n" +
            "禁用影响：模型不能再主动触发这 4 个动作；桌宠自己的互动、贴栏坐姿、动作库轮播不受影响。" },
        { "remember_memory",
            "用途：用户说「记住」或透露稳定偏好/个人信息时，把一条事实写进长期记忆（跨会话保留）。\n" +
            "禁用影响：模型不能自主记新事，也不再显示记住工具提示；设置里的长期记忆手动添加仍可用。" },
        { "recall_memory",
            "用途：按需检索长期记忆里较早或不重要的条目，返回 id 供更新 / 遗忘 / 置顶。\n" +
            "禁用影响：模型只能看到每轮自动注入的常驻核心记忆，翻不到其他历史记忆；手动管理面板不受影响。" },
        { "update_memory",
            "用途：用户纠正旧说法、事实过期或要补标签时，修正一条已有记忆，而不是重复追加。\n" +
            "禁用影响：模型不能修改已有记忆，遇到纠正只能新增（若记住工具仍开）或忽略；手动面板仍可编辑。" },
        { "forget_memory",
            "用途：用户说忘掉或不再成立时，把一条记忆归档（不再注入与检索，历史仍可追溯）。\n" +
            "禁用影响：模型不能清理记忆，需要到「长期记忆 → 管理」手动点垃圾桶删除。" },
        { "pin_memory",
            "用途：把一条记忆加入或移出常驻核心，常驻条目每轮自动注入提示词。\n" +
            "禁用影响：模型不能调整常驻记忆；现有常驻条目照常注入，手动管理仍可用。" },
    };

    private RectTransform root;
    private RectTransform scrim;
    private InputField keyField;
    private InputField modelField;
    private InputField pythonField;
    private Button toolsToggleBtn;
    private Text toolsToggleLabel;
    private RectTransform toolsList;
    private Text runtimeLabel;
    private Button runtimeBtn;
    private Text runtimeBtnLabel;
    private bool toolsEnabled;
    private PetPanelTransition transition;
    private string lastRuntimeText;

    /// <summary>Called with (apiKey, model) when the popup is kept.</summary>
    public Action<string, string> OnCommit;
    /// <summary>Called when tool settings change: (enabled, pythonPath, toolStates).</summary>
    public Action<bool, string, List<ToolRegistry.ToolState>> OnToolsCommit;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetPopupChrome.CreateScrim(parent, "DshConfigScrim", CommitAndClose);
        root = PetPopupChrome.CreateDialog(parent, "DshConfigEditor", EditorW, EditorH, out transition);
        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);
        PetPopupChrome.CreateTitle(content, TitleH, "DSH 大脑配置（DeepSeek）", 14, CommitAndClose);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 8f, 0f, FooterH + 6f);
        keyField = PetUIFactory.FormInputRow(body, "DSH API Key", "sk-...（DeepSeek 专用，独立保存）", 2f, 92f, true);
        PetSecretInput.Attach(keyField);
        modelField = PetUIFactory.FormInputRow(body, "DSH 模型", "deepseek-flash（支持看图）", RowH + 8f, 92f);

        // ---- runtime on-demand install row ------------------------------------------------
        // The 149 MB runtime is not shipped any more: first time DSH is enabled it is downloaded
        // from the pinned official PyPI wheel into persistentDataPath/dsh-runtime.
        var runtimeRow = PetUIFactory.Row(body, RowH, 4f, false);
        PetUIFactory.AnchorTop(runtimeRow, RowH * 2f + 16f, RowH);
        var runtimeLab = PetUIFactory.Label(runtimeRow, "运行时", 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(runtimeLab.gameObject, 92f);
        runtimeLabel = PetUIFactory.Label(runtimeRow, "", 11, PetUIFactory.TextFaint,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(runtimeLabel.gameObject);
        runtimeBtn = PetUIFactory.GhostBtn(runtimeRow, "下载并初始化", OnRuntimeButton, 11);
        runtimeBtnLabel = runtimeBtn.GetComponentInChildren<Text>();
        PetUIFactory.FixedWidth(runtimeBtn.gameObject, 96f);

        // ---- tool management (function calling / MCP) -----------------------------------
        float y = RowH * 3f + 22f;
        var toolsToggleRow = PetUIFactory.Row(body, RowH, 4f, false);
        PetUIFactory.AnchorTop(toolsToggleRow, y, RowH);
        var toolsToggleLab = PetUIFactory.Label(toolsToggleRow, "表情/动作工具", 12,
            PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(toolsToggleLab.gameObject, 100f);
        toolsToggleBtn = PetUIFactory.GhostBtn(toolsToggleRow, "已启用", ToggleTools, 11);
        toolsToggleBtn.GetComponentInChildren<Text>().color = PetUIFactory.TextMain;
        toolsToggleLabel = toolsToggleBtn.GetComponentInChildren<Text>();
        PetUIFactory.FixedWidth(toolsToggleBtn.gameObject, 70f);

        y += RowH + 4f;
        pythonField = PetUIFactory.FormInputRow(body, "Python 路径", "留空自动检测（运行工具桥接）", y, 92f);

        y += RowH + 12f;
        var listLabel = PetUIFactory.Label(body, "桌宠内置工具（点击切换启用）：", 10,
            PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        var llRt = (RectTransform)listLabel.transform;
        llRt.anchorMin = new Vector2(0f, 1f);
        llRt.anchorMax = new Vector2(1f, 1f);
        llRt.pivot = new Vector2(0.5f, 1f);
        llRt.offsetMin = new Vector2(0f, -y);
        llRt.offsetMax = new Vector2(0f, -(y - 16f));
        listLabel.raycastTarget = true;
        listLabel.gameObject.AddComponent<PetHintHover>().Bind(
            "这些是桌宠自带的内置工具，不是额外安装的插件。\n" +
            "禁用只是不再把该工具提供给大脑调用，不会卸载或改动桌宠本身；悬停每一行可看具体用途和禁用影响。");

        // Tools list container, filled on Open(). Fixed height ~4 rows.
        y += 18f;
        toolsList = PetUIFactory.Inset(body, "ToolsList", 0f, y, 0f, 0f);

        PetPopupChrome.CreateFooter(content, FooterH, CommitAndClose);

        scrim.gameObject.SetActive(false);
        root.gameObject.SetActive(false);
    }

    /// <summary>Open the editor. Tool state comes from config; ToolRegistry must be configured first.</summary>
    public void Open(string apiKey, string model, bool toolsOn, string pythonPath)
    {
        if (root == null) return;
        keyField.text = apiKey ?? "";
        modelField.text = model ?? "";
        toolsEnabled = toolsOn;
        if (pythonField != null) pythonField.text = pythonPath ?? "";
        RefreshToolsToggle();
        RefreshToolsList();
        lastRuntimeText = null;
        RefreshRuntimeRow();
        FitToParent();
        // Opening the DSH config means the user wants DSH: kick off the one-time download if the
        // runtime has never been installed (no-op when already installed / busy / failed).
        PetDshRuntimeInstaller.Instance.EnsureInstalled();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        keyField.Select();
        keyField.ActivateInputField();
    }

    private void ToggleTools()
    {
        toolsEnabled = !toolsEnabled;
        RefreshToolsToggle();
    }

    void Update()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        RefreshRuntimeRow();
    }

    private void OnRuntimeButton()
    {
        var installer = PetDshRuntimeInstaller.Instance;
        if (installer.IsBusy) return;
        if (installer.IsInstalled)
        {
            RefreshRuntimeRow();
            return;
        }
        installer.EnsureInstalled(true);
        lastRuntimeText = null;
        RefreshRuntimeRow();
    }

    private void RefreshRuntimeRow()
    {
        lastRuntimeText = PetDshRuntimeRowUi.Refresh(runtimeLabel, runtimeBtn, runtimeBtnLabel,
            true, "", "", "下载并初始化", true, lastRuntimeText);
    }

    private void RefreshToolsToggle()
    {
        if (toolsToggleLabel == null) return;
        toolsToggleLabel.text = toolsEnabled ? "已启用" : "已停用";
        toolsToggleLabel.color = toolsEnabled ? PetUIFactory.TextMain : PetUIFactory.TextFaint;
        if (toolsList != null) toolsList.gameObject.SetActive(toolsEnabled);
    }

    /// <summary>Rebuild the tool rows from ToolRegistry.Catalog(). Each row's button toggles one tool.</summary>
    private void RefreshToolsList()
    {
        if (toolsList == null) return;
        for (int i = toolsList.childCount - 1; i >= 0; i--)
            Destroy(toolsList.GetChild(i).gameObject);

        var catalog = ToolRegistry.Catalog();
        float y = 0f;
        foreach (var entry in catalog)
        {
            var row = PetUIFactory.Row(toolsList, 26f, 4f, false);
            PetUIFactory.AnchorTop(row, y, 26f);
            y += 28f;

            string display = entry.Name + (entry.Builtin ? "" : " · 扩展");
            var lab = PetUIFactory.Label(row, display, 11, PetUIFactory.TextMain,
                TextAnchor.MiddleLeft, false, false);
            PetUIFactory.FlexibleWidth(lab.gameObject);

            string toolName = entry.Name;
            bool currentlyOn = entry.Enabled;
            // 状态用勾表示（绿＝已启用，灰圈＝已停用），点击切换；不再用「启用/停用」文字
            // ——那样既像状态又像动作，容易歧义。
            var btn = PetUIFactory.GhostBtn(row, currentlyOn ? "✓" : "○",
                () => ToggleOneTool(toolName), 15);
            var btnText = btn.GetComponentInChildren<Text>();
            if (btnText != null)
                btnText.color = currentlyOn ? PetEnabledGreen : PetUIFactory.TextFaint;
            PetUIFactory.FixedWidth(btn.gameObject, 36f);

            // 整行可 hover：标签默认不接收射线，补一层全透明 Image 让鼠标放在行内任何位置都能出提示。
            var hit = row.gameObject.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;
            var hint = row.gameObject.AddComponent<PetHintHover>();
            hint.Bind(ToolHintFor(entry, currentlyOn));
        }
    }

    /// <summary>组装单行的 hover 说明：用途 + 禁用影响 + 当前状态。</summary>
    private static string ToolHintFor(ToolRegistry.CatalogEntry entry, bool enabled)
    {
        string info;
        if (!ToolHints.TryGetValue(entry.Name, out info))
            info = "用途：" + (string.IsNullOrEmpty(entry.Description) ? "桌宠扩展工具" : entry.Description) +
                   "\n禁用影响：从提供给模型的工具列表里移除，不再参与本轮对话；桌宠自身功能不受影响。";
        return entry.Name + (entry.Builtin ? "（桌宠内置）" : "（扩展工具）") + "\n" + info +
               "\n当前：" + (enabled ? "已启用" : "已停用") + "，点击可" + (enabled ? "禁用" : "启用");
    }

    private void ToggleOneTool(string name)
    {
        var entry = ToolRegistry.Catalog().Find(e => e.Name == name);
        if (entry == null) return;
        ToolRegistry.SetEnabled(name, !entry.Enabled);
        RefreshToolsList();
    }

    public void HideNow()
    {
        if (root == null) return;
        keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (pythonField != null) pythonField.DeactivateInputField();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    private void FitToParent()
    {
        PetPopupChrome.FitToParent(root, EditorW, EditorH, Inset, 230f, 200f);
    }

    private void CommitAndClose()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        string key = keyField.text != null ? keyField.text.Trim() : "";
        string model = modelField.text != null ? modelField.text.Trim() : "";
        string python = pythonField != null && pythonField.text != null ? pythonField.text.Trim() : "";
        keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (pythonField != null) pythonField.DeactivateInputField();
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (OnCommit != null) OnCommit(key, model);
        if (OnToolsCommit != null) OnToolsCommit(toolsEnabled, python, ToolRegistry.ExportStates());
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else
            root.gameObject.SetActive(false);
    }

    void OnDisable()
    {
        if (keyField != null) keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (pythonField != null) pythonField.DeactivateInputField();
    }
}
