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
    /// 每个内置工具的鼠标悬停说明（只给人看，不进模型的工具定义）。
    /// 用大白话讲清「干嘛的」和「关了会怎样」，禁用只是不让她用这个工具，不会卸载任何东西。
    /// </summary>
    private static readonly Dictionary<string, string> ToolHints = new Dictionary<string, string>
    {
        { "set_emotion",
            "干嘛的：让 Starry 按当下的心情自己换表情，开心、难过、惊讶这些。\n" +
            "关了会怎样：她不再主动去调换表情的开关，但说话时该有的表情、语气和动作照常，基本看不出差别。" },
        { "play_motion",
            "干嘛的：让 Starry 自己冒出几个小动作，比如跳舞、挥手、害羞。\n" +
            "关了会怎样：她不会主动做这四个动作了；你摸她、点她、贴任务栏时的动作都照常。" },
        { "remember_memory",
            "干嘛的：你说「记住……」或者提到喜好、习惯时，让她顺手记到小本本里，下次聊天还记得。\n" +
            "关了会怎样：她不会自己往小本本里添新内容了；你在设置里手动加记忆照样能用。" },
        { "recall_memory",
            "干嘛的：让她翻翻小本本，把以前记过、但不常提起的事找出来。\n" +
            "关了会怎样：她只记得每次聊天都会摆在眼前的几条要紧事，别的翻不到；设置里手动看记忆不受影响。" },
        { "update_memory",
            "干嘛的：你说的话跟以前记的不一样、或者事情变了，让她把旧记录改掉，别再记一条重复的。\n" +
            "关了会怎样：她改不了旧记录，碰到纠正只能新记一条（前提「记住」还开着）或者没反应；你手动改还是可以的。" },
        { "forget_memory",
            "干嘛的：你说「忘了吧」或者某件事不算数了，让她把那条记录划掉。\n" +
            "关了会怎样：她没法自己清理，得你去「长期记忆 → 管理」里点垃圾桶删。" },
        { "pin_memory",
            "干嘛的：把某条记忆钉在最显眼的地方，每次聊天都带着它；也能取消钉住。\n" +
            "关了会怎样：她不能自己钉或者取消钉，已经钉住的照旧生效，你手动管理也没问题。" },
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
        pythonField = PetUIFactory.FormInputRow(body, "Python 路径", "留空自动找（不装也能聊天）", y, 92f);
        pythonField.gameObject.AddComponent<PetHintHover>().Bind(
            "留空就行，Starry 会自己找电脑里的 Python。\n" +
            "它只用来跑桌宠自带的几个小工具（换表情、做动作、记事情）。没装 Python 也不影响聊天，只是这几个工具用不了；" +
            "如果装了多个 Python、或者自动找不到，就在这里填 python.exe 的完整路径。");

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
            "这些是 Starry 自己带的本领，不是你装的插件。\n" +
            "点右边的勾只是决定让不让她用，不会卸载任何东西；鼠标放到每一行上，能看到具体干嘛的、关了会怎样。");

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

    /// <summary>组装单行的 hover 说明：干嘛的 + 关了会怎样 + 现在的状态。</summary>
    private static string ToolHintFor(ToolRegistry.CatalogEntry entry, bool enabled)
    {
        string info;
        if (!ToolHints.TryGetValue(entry.Name, out info))
            info = "干嘛的：" + (string.IsNullOrEmpty(entry.Description) ? "桌宠自带的小工具" : entry.Description) +
                   "\n关了会怎样：Starry 就不会再用到它，桌宠其他功能不受影响。";
        return entry.Name + (entry.Builtin ? "（Starry 自带）" : "（扩展）") + "\n" + info +
               "\n现在：" + (enabled ? "开着，点一下关掉" : "关着，点一下打开");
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
