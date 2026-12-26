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
    private const float EditorH = 532f;
    private const float Inset = 14f;
    private static readonly Color PetEnabledGreen = new Color(0.20f, 0.72f, 0.36f, 1f);

    /// <summary>
    /// 内置工具的鼠标悬停说明（只给人看，不进模型的工具定义）。
    /// 统一用「用途 / 停用后」两段说明，措辞平实、客观，不堆实现术语。
    /// </summary>
    private static readonly Dictionary<string, string> ToolHints = new Dictionary<string, string>
    {
        { "set_emotion",
            "用途：让模型在回复时设置桌宠的表情与情绪强度。\n" +
            "停用后：不再通过工具调整表情；回复中的情绪标记仍生效，表情和动作基本不受影响。" },
        { "play_motion",
            "用途：让模型主动播放跳舞、开心、害羞、挥手四个动作。\n" +
            "停用后：模型不再主动触发这四个动作，互动和贴栏动作不受影响。" },
        { "remember_memory",
            "用途：把用户明确要求记住的信息或稳定偏好写入长期记忆。\n" +
            "停用后：对话中不会自动新增记忆；仍可在「长期记忆」面板手动添加。" },
        { "recall_memory",
            "用途：按需查找长期记忆中的历史条目。\n" +
            "停用后：模型只能看到每次对话自动带入的常用记忆，其他条目需在「长期记忆」面板查看。" },
        { "update_memory",
            "用途：修改或补充已有的长期记忆，避免重复记录。\n" +
            "停用后：模型无法修改已有记忆，只能新增记录（若「记住」仍启用）或忽略变更；面板中仍可手动编辑。" },
        { "forget_memory",
            "用途：将不再有效的长期记忆归档，不再参与对话。\n" +
            "停用后：模型无法清理记忆，需在「长期记忆」面板手动删除。" },
        { "pin_memory",
            "用途：将记忆设为常用或取消常用，常用记忆每次对话都会带入。\n" +
            "停用后：模型无法调整常用记忆，已设为常用的条目仍生效；面板中仍可手动管理。" },
        { "save_skill",
            "用途：把用户认可的一套做法保存成技能（SKILL.md，放到技能目录），之后可用 /技能名 调用。\n" +
            "停用后：对话里不会自动创建技能；仍可在「技能」面板新建或导入。" },
        { "use_skill",
            "用途：本地模型读取某个已保存技能的完整步骤（DSH 模式用自带 skill 工具）。\n" +
            "停用后：不影响 /技能名 的自动展开，只是模型不能主动按名字翻阅其他技能。" },
        { "create_calendar_event",
            "用途：「记待办」技能用它生成 .ics 日程并打开系统默认日历应用（Windows 日历 / Outlook）。\n" +
            "停用后：无法在对话里创建日历待办，其他功能不受影响。" },
    };

    private RectTransform root;
    private RectTransform scrim;
    private InputField keyField;
    private InputField modelField;
    private InputField pythonField;
    private Button toolsToggleBtn;
    private Text toolsToggleLabel;
    private RectTransform toolsList;
    private ScrollRect toolsScroll;
    private RectTransform configView;
    private RectTransform pluginsHost;
    private RectTransform mainFooter;
    private Button tabConfigBtn;
    private Button tabPluginsBtn;
    private Text tabConfigLabel;
    private Text tabPluginsLabel;
    private bool pluginsTab;
    private PetDshPluginsPanel pluginsPanel;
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
    /// <summary>Restart the DSH runtime now (used by the plugin manager after toggling plugins).</summary>
    public Action OnRestartDsh;
    /// <summary>Config used by the plugin manager (dshHomeDir etc.); set by the settings panel.</summary>
    public PetConfig OwnerConfig;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetPopupChrome.CreateScrim(parent, "DshConfigScrim", CommitAndClose);
        root = PetPopupChrome.CreateDialog(parent, "DshConfigEditor", EditorW, EditorH, out transition);
        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);
        PetPopupChrome.CreateTitle(content, TitleH, "AI模式配置（DSH / DeepSeek）", 14, CommitAndClose);

        var tabRow = PetUIFactory.Row(content, 24f, 6f, false);
        PetUIFactory.AnchorTop(tabRow, TitleH + 2f, 24f);
        tabConfigBtn = PetUIFactory.GhostBtn(tabRow, "配置与工具", () => SwitchTab(false), 11);
        PetUIFactory.FixedWidth(tabConfigBtn.gameObject, 94f);
        tabConfigLabel = tabConfigBtn.GetComponentInChildren<Text>();
        tabPluginsBtn = PetUIFactory.GhostBtn(tabRow, "插件管理", () => SwitchTab(true), 11);
        PetUIFactory.FixedWidth(tabPluginsBtn.gameObject, 94f);
        tabPluginsLabel = tabPluginsBtn.GetComponentInChildren<Text>();
        var tabSpacer = new GameObject("TabSpacer", typeof(RectTransform));
        tabSpacer.transform.SetParent(tabRow, false);
        PetUIFactory.FlexibleWidth(tabSpacer, 1f);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 30f, 0f, FooterH + 6f);
        configView = PetUIFactory.Inset(body, "ConfigView", 0f, 0f, 0f, 0f);
        pluginsHost = PetUIFactory.Inset(body, "PluginsHost", 0f, 0f, 0f, 0f);
        pluginsHost.gameObject.SetActive(false);

        keyField = PetUIFactory.FormInputRow(configView, "DSH API Key", "sk-...（DeepSeek 专用，独立保存）", 2f, 92f, true);
        PetSecretInput.Attach(keyField);
        modelField = PetUIFactory.FormInputRow(configView, "DSH 模型", "deepseek-flash（支持看图）", RowH + 8f, 92f);

        // ---- runtime on-demand install row ------------------------------------------------
        // The 149 MB runtime is not shipped any more: first time DSH is enabled it is downloaded
        // from the pinned official PyPI wheel into persistentDataPath/dsh-runtime.
        var runtimeRow = PetUIFactory.Row(configView, RowH, 4f, false);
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
        var toolsToggleRow = PetUIFactory.Row(configView, RowH, 4f, false);
        PetUIFactory.AnchorTop(toolsToggleRow, y, RowH);
        var toolsToggleLab = PetUIFactory.Label(toolsToggleRow, "表情/动作工具", 12,
            PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(toolsToggleLab.gameObject, 100f);
        toolsToggleBtn = PetUIFactory.GhostBtn(toolsToggleRow, "已启用", ToggleTools, 11);
        toolsToggleBtn.GetComponentInChildren<Text>().color = PetUIFactory.TextMain;
        toolsToggleLabel = toolsToggleBtn.GetComponentInChildren<Text>();
        PetUIFactory.FixedWidth(toolsToggleBtn.gameObject, 70f);
        var toolsSpacer = new GameObject("Spacer", typeof(RectTransform));
        toolsSpacer.transform.SetParent(toolsToggleRow, false);
        PetUIFactory.FlexibleWidth(toolsSpacer, 1f);

        y += RowH + 4f;
        pythonField = PetUIFactory.FormInputRow(configView, "Python 路径", "留空自动检测", y, 92f);
        pythonField.gameObject.AddComponent<PetHintHover>().Bind(
            "用于运行桌宠自带工具的服务程序。留空时自动查找电脑中的 Python；" +
            "未安装 Python 不影响对话，但这几个工具不可用。自动查找失败时，可填写 python.exe 的完整路径。");

        y += RowH + 12f;
        var listLabel = PetUIFactory.Label(configView, "桌宠内置工具（点击切换启用）：", 10,
            PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        var llRt = (RectTransform)listLabel.transform;
        llRt.anchorMin = new Vector2(0f, 1f);
        llRt.anchorMax = new Vector2(1f, 1f);
        llRt.pivot = new Vector2(0.5f, 1f);
        llRt.offsetMin = new Vector2(0f, -y);
        llRt.offsetMax = new Vector2(0f, -(y - 16f));
        listLabel.raycastTarget = true;
        listLabel.gameObject.AddComponent<PetHintHover>().Bind(
            "这些是桌宠自带的功能，不是外部安装的插件。勾选只决定模型能否调用，不会卸载或改动文件；" +
            "悬停每一行可查看用途和停用后的影响。");

        // Tools list: scrollable (10 built-in tools no longer fit a fixed-height list).
        y += 16f;
        toolsList = PetUIFactory.Scroll(configView, out toolsScroll);
        PetUIFactory.FillBetween((RectTransform)toolsScroll.transform, y, 0f);

        mainFooter = PetPopupChrome.CreateFooter(content, FooterH, CommitAndClose);

        // Plugin manager lives inline in this same panel (a tab, not a third-level popup).
        pluginsPanel = gameObject.AddComponent<PetDshPluginsPanel>();
        pluginsPanel.BuildInline(pluginsHost);

        scrim.gameObject.SetActive(false);
        root.gameObject.SetActive(false);
    }

    private void SwitchTab(bool plugins)
    {
        pluginsTab = plugins;
        if (configView != null) configView.gameObject.SetActive(!plugins);
        if (pluginsHost != null) pluginsHost.gameObject.SetActive(plugins);
        if (mainFooter != null) mainFooter.gameObject.SetActive(!plugins);
        if (tabConfigLabel != null) tabConfigLabel.color = !plugins ? PetUIFactory.Accent : PetUIFactory.TextDim;
        if (tabPluginsLabel != null) tabPluginsLabel.color = plugins ? PetUIFactory.Accent : PetUIFactory.TextDim;
        if (pluginsPanel != null)
        {
            if (plugins)
            {
                var cfg = OwnerConfig != null ? OwnerConfig : PetConfig.Load();
                pluginsPanel.Open(cfg, () =>
                {
                    if (OnRestartDsh != null) OnRestartDsh();
                    CommitAndClose();
                }, maybe => Debug.Log("[DshPlugins] " + maybe));
            }
            else pluginsPanel.Hide();
        }
    }

    /// <summary>Open the editor. Tool state comes from config; ToolRegistry must be configured first.</summary>
    public void Open(string apiKey, string model, bool toolsOn, string pythonPath)
    {
        if (root == null) return;
        SwitchTab(false);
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
        foreach (var entry in catalog)
        {
            var row = PetUIFactory.Row(toolsList, 26f, 4f, false);
            PetUIFactory.Height(row.gameObject, 26f);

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
        if (toolsScroll != null) toolsScroll.verticalNormalizedPosition = 1f;
    }

    /// <summary>组装单行的 hover 说明：干嘛的 + 关了会怎样 + 现在的状态。</summary>
    private static string ToolHintFor(ToolRegistry.CatalogEntry entry, bool enabled)
    {
        string info;
        if (!ToolHints.TryGetValue(entry.Name, out info))
            info = "用途：" + (string.IsNullOrEmpty(entry.Description) ? "桌宠内置工具" : entry.Description) +
                   "\n停用后：模型不再调用此工具，桌宠其他功能不受影响。";
        return entry.Name + (entry.Builtin ? "（桌宠内置）" : "（扩展）") + "\n" + info +
               "\n当前：" + (enabled ? "已启用，点击停用" : "已停用，点击启用");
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
        if (pluginsPanel != null) pluginsPanel.Hide();
        if (keyField != null) keyField.DeactivateInputField();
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
