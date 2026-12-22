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
        scrim = PetUIFactory.Inset(parent, "DshConfigScrim", 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var scrimBtn = scrim.gameObject.AddComponent<Button>();
        scrimBtn.transition = Selectable.Transition.None;
        scrimBtn.onClick.AddListener(CommitAndClose);

        root = PetUIFactory.Panel(parent, "DshConfigEditor", PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = new Vector2(0.5f, 0.5f);
        root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = new Vector2(EditorW, EditorH);
        root.anchoredPosition = Vector2.zero;

        transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = 0.9f;
        transition.openDuration = 0.13f;
        transition.closeDuration = 0.1f;
        transition.closeTo = 0.9f;

        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);

        var titleRow = PetUIFactory.Row(content, TitleH, 8f, false, false);
        PetUIFactory.AnchorTop(titleRow, 0f, TitleH);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);
        var title = PetUIFactory.Label(titleRow, "DSH 大脑配置（DeepSeek）", 14, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(title.gameObject);
        PetUIFactory.Height(title.gameObject, TitleH);
        PetUIFactory.CloseBtn(titleRow, CommitAndClose, 26f);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 8f, 0f, FooterH + 6f);
        keyField = InputRow(body, "DSH API Key", "sk-...（DeepSeek 专用，独立保存）", 2f, true);
        PetSecretInput.Attach(keyField);
        modelField = InputRow(body, "DSH 模型", "deepseek-flash（支持看图）", RowH + 8f, false);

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
        pythonField = InputRow(body, "Python 路径", "留空自动检测（运行工具桥接）", y, false);

        y += RowH + 12f;
        var listLabel = PetUIFactory.Label(body, "已安装工具（点击切换启用）：", 10,
            PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        var llRt = (RectTransform)listLabel.transform;
        llRt.anchorMin = new Vector2(0f, 1f);
        llRt.anchorMax = new Vector2(1f, 1f);
        llRt.pivot = new Vector2(0.5f, 1f);
        llRt.offsetMin = new Vector2(0f, -y);
        llRt.offsetMax = new Vector2(0f, -(y - 16f));

        // Tools list container, filled on Open(). Fixed height ~4 rows.
        y += 18f;
        toolsList = PetUIFactory.Inset(body, "ToolsList", 0f, y, 0f, 0f);

        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var keep = PetUIFactory.PrimaryBtn(footer, "保持并关闭", CommitAndClose, 12);
        PetUIFactory.FixedWidth(keep.gameObject, 100f);

        scrim.gameObject.SetActive(false);
        root.gameObject.SetActive(false);
    }

    private InputField InputRow(Transform parent, string label, string placeholder, float top, bool password)
    {
        var row = PetUIFactory.Row(parent, RowH, 2f, false);
        PetUIFactory.AnchorTop(row, top, RowH);
        var lab = PetUIFactory.Label(row, label, 12, PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(lab.gameObject, 92f);
        var input = PetUIFactory.Input(row, placeholder, password);
        PetUIFactory.FlexibleWidth(input.gameObject);
        return input;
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
        if (runtimeLabel == null) return;
        var installer = PetDshRuntimeInstaller.Instance;
        string text = installer.StatusText();
        bool ready = installer.IsInstalled;
        bool busy = installer.IsBusy;
        bool failed = installer.Phase == DshRuntimeInstallPhase.Failed;
        string key = text + "|" + busy + "|" + ready + "|" + failed;
        if (key == lastRuntimeText) return;
        lastRuntimeText = key;

        runtimeLabel.text = text;
        runtimeLabel.color = ready ? PetUIFactory.Ok
            : (failed ? PetUIFactory.Danger : (busy ? PetUIFactory.Accent : PetUIFactory.TextFaint));
        if (runtimeBtnLabel != null)
            runtimeBtnLabel.text = ready ? "已安装" : (busy ? "…" : (failed ? "重试" : "下载并初始化"));
        if (runtimeBtn != null)
        {
            runtimeBtn.interactable = !busy && !ready;
            var cg = runtimeBtn.GetComponent<CanvasGroup>();
            if (cg == null) cg = runtimeBtn.gameObject.AddComponent<CanvasGroup>();
            cg.alpha = (!busy && !ready) ? 1f : 0.45f;
            if (failed && !string.IsNullOrEmpty(installer.Error))
            {
                var hint = runtimeBtn.GetComponent<PetHintHover>();
                if (hint == null) hint = runtimeBtn.gameObject.AddComponent<PetHintHover>();
                hint.Bind(installer.Error);
            }
        }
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

            string display = entry.Name + (entry.Builtin ? "" : " · 已安装");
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
            {
                btnText.color = currentlyOn ? PetEnabledGreen : PetUIFactory.TextFaint;
                var hint = btn.gameObject.AddComponent<PetHintHover>();
                hint.Bind(currentlyOn ? toolName + "：已启用，点击可禁用" : toolName + "：已停用，点击可启用");
            }
            PetUIFactory.FixedWidth(btn.gameObject, 36f);
        }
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
        var parent = root.parent as RectTransform;
        float w = EditorW, h = EditorH;
        if (parent != null && parent.rect.width > 1f && parent.rect.height > 1f)
        {
            w = Mathf.Min(EditorW, parent.rect.width - Inset * 2f);
            h = Mathf.Min(EditorH, parent.rect.height - Inset * 2f);
        }
        root.sizeDelta = new Vector2(Mathf.Max(230f, w), Mathf.Max(200f, h));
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
