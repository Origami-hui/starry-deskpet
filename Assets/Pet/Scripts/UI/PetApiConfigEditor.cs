using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 对话 API 配置弹窗：服务商 / 模型 / API Key / 接口地址。这套配置只对「大脑 = 无（对话 API）」
/// 生效——local 后端用它们直连大模型；DSH 大脑用独立的 dshApiKey / dshModel，不在这里。
/// 由「大脑」行的「配置」按钮在对话 API 模式下打开，避免和 AI 能力设置里的全局开关混淆。
/// 行为与 <see cref="PetDshConfigEditor"/> 一致（scrim + 缩放过渡 + 保持并关闭）。
/// </summary>
public class PetApiConfigEditor : MonoBehaviour
{
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float RowH = 34f;
    private const float EditorW = 380f;
    private const float EditorH = 320f;
    private const float Inset = 14f;

    private RectTransform root;
    private RectTransform scrim;
    private PetPanelTransition transition;
    private PetConfig config;

    private InputField modelField;
    private InputField keyField;
    private InputField baseUrlField;
    private Text providerLabel;
    private Button providerTriggerBtn;
    private RectTransform providerTriggerRt;
    private GameObject providerPopupCatcher;
    private RectTransform providerPopupRt;
    private readonly List<Button> providerOptions = new List<Button>();
    private readonly List<Text> providerOptionLabels = new List<Text>();

    public Action OnCommit;
    public Action<string> OnNotify;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetUIFactory.Inset(parent, "ApiConfigScrim", 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var scrimBtn = scrim.gameObject.AddComponent<Button>();
        scrimBtn.transition = Selectable.Transition.None;
        scrimBtn.onClick.AddListener(CommitAndClose);

        root = PetUIFactory.Panel(parent, "ApiConfigEditor", PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = root.anchorMax = new Vector2(0.5f, 0.5f);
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
        var title = PetUIFactory.Label(titleRow, "对话 API 配置（「大脑 = 无」时生效）", 13,
            PetUIFactory.TextMain, TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(title.gameObject);
        PetUIFactory.Height(title.gameObject, TitleH);
        PetUIFactory.CloseBtn(titleRow, CommitAndClose, 26f);

        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 8f, 0f, FooterH + 6f);

        // 服务商下拉：和原来设置卡片里的下拉同款外观，当前项打勾。
        var providerRow = PetUIFactory.Row(body, RowH, 4f, false);
        PetUIFactory.AnchorTop(providerRow, 0f, RowH);
        var plab = PetUIFactory.Label(providerRow, "服务商", 12, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(plab.gameObject, 72f);
        providerTriggerBtn = PetUIFactory.GhostBtn(providerRow, "", OpenProviderPopup, 11);
        providerTriggerRt = providerTriggerBtn.GetComponent<RectTransform>();
        PetUIFactory.FlexibleWidth(providerTriggerBtn.gameObject, 1f);
        providerLabel = PetUIFactory.Label(providerTriggerBtn.transform, "DeepSeek", 11,
            PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.Stretch((RectTransform)providerLabel.transform, 10f, 2f, 20f, 2f);
        var chevron = PetUIFactory.Label(providerTriggerBtn.transform, "▾", 11,
            PetUIFactory.TextDim, TextAnchor.MiddleCenter, false);
        var chevronRt = (RectTransform)chevron.transform;
        chevronRt.anchorMin = new Vector2(1f, 0f);
        chevronRt.anchorMax = new Vector2(1f, 1f);
        chevronRt.pivot = new Vector2(1f, 0.5f);
        chevronRt.sizeDelta = new Vector2(16f, 0f);
        chevronRt.anchoredPosition = new Vector2(-3f, 0f);

        modelField = InputRow(body, "对话模型", "deepseek-flash", RowH + 6f, false);
        keyField = InputRow(body, "对话 API Key", "sk-...", RowH * 2f + 12f, true);
        PetSecretInput.Attach(keyField);
        baseUrlField = InputRow(body, "接口地址", "https://api.deepseek.com", RowH * 3f + 18f, false);

        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var keep = PetUIFactory.PrimaryBtn(footer, "保持并关闭", CommitAndClose, 12);
        PetUIFactory.FixedWidth(keep.gameObject, 100f);

        // 下拉挂在卡片根上、最后创建，保证盖在其它行之上且不被裁剪。
        BuildProviderDropdown(root);
        root.gameObject.SetActive(false);
        scrim.gameObject.SetActive(false);
    }

    private InputField InputRow(Transform parent, string label, string placeholder, float top, bool password)
    {
        var row = PetUIFactory.Row(parent, RowH, 2f, false);
        PetUIFactory.AnchorTop(row, top, RowH);
        var lab = PetUIFactory.Label(row, label, 12, PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        PetUIFactory.FixedWidth(lab.gameObject, 72f);
        var input = PetUIFactory.Input(row, placeholder, password);
        PetUIFactory.FlexibleWidth(input.gameObject);
        return input;
    }

    private void BuildProviderDropdown(RectTransform host)
    {
        string[] ids = LlmProviderConfig.Ids;
        var catcher = new GameObject("ApiProviderPopupCatcher", typeof(RectTransform), typeof(Image), typeof(Button));
        catcher.transform.SetParent(host, false);
        var cr = (RectTransform)catcher.transform;
        PetUIFactory.Stretch(cr, 0f, 0f, 0f, 0f);
        var img = catcher.GetComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0.002f);
        img.raycastTarget = true;
        var btn = catcher.GetComponent<Button>();
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(CloseProviderPopup);
        catcher.SetActive(false);
        providerPopupCatcher = catcher;

        providerPopupRt = PetUIFactory.Card(host, "ApiProviderPopup", 10, PetUIFactory.CardBg, PetUIFactory.BorderColor);
        providerPopupRt.anchorMin = new Vector2(0f, 1f);
        providerPopupRt.anchorMax = new Vector2(0f, 1f);
        providerPopupRt.pivot = new Vector2(0f, 1f);
        providerPopupRt.sizeDelta = new Vector2(220f, ids.Length * 26f + 10f);
        providerPopupRt.anchoredPosition = Vector2.zero;
        providerOptions.Clear();
        providerOptionLabels.Clear();
        for (int i = 0; i < ids.Length; i++)
        {
            int idx = i;
            var opt = PetUIFactory.GhostBtn(providerPopupRt, "", () => SelectProvider(idx), 11);
            var optRt = (RectTransform)opt.transform;
            PetUIFactory.AnchorTop(optRt, 5f + i * 26f, 24f, 5f);
            var optText = opt.GetComponentInChildren<Text>();
            optText.alignment = TextAnchor.MiddleLeft;
            PetUIFactory.Stretch((RectTransform)optText.transform, 10f, 2f, 8f, 2f);
            providerOptions.Add(opt);
            providerOptionLabels.Add(optText);
        }
        providerPopupRt.gameObject.SetActive(false);
    }

    private void OpenProviderPopup()
    {
        if (providerPopupRt == null || providerPopupCatcher == null || providerTriggerRt == null) return;
        Canvas.ForceUpdateCanvases();
        var corners = new Vector3[4];
        providerTriggerRt.GetWorldCorners(corners);
        RectTransform parent = (RectTransform)providerPopupRt.parent;
        Vector3 local = parent.InverseTransformPoint(corners[0]);
        Vector2 anchorRef = new Vector2(
            Mathf.Lerp(parent.rect.xMin, parent.rect.xMax, providerPopupRt.anchorMin.x),
            Mathf.Lerp(parent.rect.yMin, parent.rect.yMax, providerPopupRt.anchorMin.y));
        float width = Mathf.Max(140f, providerTriggerRt.rect.width);
        providerPopupRt.sizeDelta = new Vector2(width, providerPopupRt.sizeDelta.y);
        providerPopupRt.anchoredPosition = new Vector2(local.x - anchorRef.x, local.y - anchorRef.y - 4f);
        RefreshProviderOptions();
        providerPopupCatcher.SetActive(true);
        providerPopupRt.gameObject.SetActive(true);
        providerPopupRt.SetAsLastSibling();
    }

    private void RefreshProviderOptions()
    {
        string[] ids = LlmProviderConfig.Ids;
        string current = config != null ? config.llmProvider : "deepseek";
        for (int i = 0; i < providerOptions.Count && i < ids.Length; i++)
        {
            bool selected = ids[i] == current;
            var btn = providerOptions[i];
            var colors = btn.colors;
            colors.normalColor = selected ? new Color(0.90f, 0.95f, 1f, 1f) : Color.white;
            colors.highlightedColor = selected ? colors.normalColor : new Color(0.95f, 0.96f, 0.98f, 1f);
            btn.colors = colors;
            providerOptionLabels[i].text = selected
                ? "✓  " + LlmProviderConfig.DisplayName(ids[i])
                : "     " + LlmProviderConfig.DisplayName(ids[i]);
            providerOptionLabels[i].color = selected ? PetUIFactory.Accent : PetUIFactory.TextMain;
        }
    }

    private void CloseProviderPopup()
    {
        if (providerPopupCatcher != null) providerPopupCatcher.SetActive(false);
        if (providerPopupRt != null) providerPopupRt.gameObject.SetActive(false);
    }

    private void SelectProvider(int index)
    {
        string[] ids = LlmProviderConfig.Ids;
        if (config == null || index < 0 || index >= ids.Length) return;
        string id = ids[index];
        CloseProviderPopup();
        if (id == config.llmProvider) return;
        // 先把当前输入写回当前服务商，切换时不丢失用户刚改的内容。
        SaveActiveFields();
        config.llmProvider = id;
        if (config.providers == null) config.providers = new Dictionary<string, LlmProviderConfig>();
        if (!config.providers.ContainsKey(id))
        {
            string url, mdl;
            LlmProviderConfig.Defaults(id, out url, out mdl);
            config.providers[id] = new LlmProviderConfig { apiKey = "", baseUrl = url, model = mdl };
        }
        FillFromConfig();
        Notify("已切换服务商：" + LlmProviderConfig.DisplayName(id) + "（各自配置独立保存）");
    }

    public void Open(PetConfig cfg)
    {
        if (root == null || cfg == null) return;
        config = cfg;
        CloseProviderPopup();
        FillFromConfig();
        FitToParent();
        scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
    }

    private void FillFromConfig()
    {
        if (config == null) return;
        var ap = config.ActiveProviderConfig;
        if (providerLabel != null) providerLabel.text = LlmProviderConfig.DisplayName(config.llmProvider);
        if (modelField != null) modelField.text = ap.model ?? "";
        if (keyField != null) keyField.text = ap.apiKey ?? "";
        if (baseUrlField != null) baseUrlField.text = ap.baseUrl ?? "";
    }

    /// <summary>把三个输入行写回当前 provider 槽位，并把顶层字段镜像给它（旧读取点的兜底）。</summary>
    private void SaveActiveFields()
    {
        if (config == null || keyField == null || modelField == null || baseUrlField == null) return;
        if (config.providers == null) config.providers = new Dictionary<string, LlmProviderConfig>();
        config.providers[config.llmProvider] = new LlmProviderConfig
        {
            apiKey = keyField.text.Trim(),
            model = modelField.text.Trim(),
            baseUrl = string.IsNullOrWhiteSpace(baseUrlField.text) ? "" : baseUrlField.text.Trim()
        };
        var ap = config.ActiveProviderConfig;
        config.apiKey = ap.apiKey;
        config.model = string.IsNullOrEmpty(ap.model) ? "deepseek-flash" : ap.model;
        config.baseUrl = string.IsNullOrEmpty(ap.baseUrl) ? "https://api.deepseek.com" : ap.baseUrl;
    }

    private void CommitAndClose()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        SaveActiveFields();
        if (config != null) config.Save();
        if (keyField != null) keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (baseUrlField != null) baseUrlField.DeactivateInputField();
        CloseProviderPopup();
        scrim.gameObject.SetActive(false);
        if (OnCommit != null) OnCommit();
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else
            root.gameObject.SetActive(false);
    }

    public void HideNow()
    {
        if (root == null) return;
        CloseProviderPopup();
        if (keyField != null) keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (baseUrlField != null) baseUrlField.DeactivateInputField();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        scrim.gameObject.SetActive(false);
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
        root.sizeDelta = new Vector2(Mathf.Max(260f, w), Mathf.Max(220f, h));
    }

    private void Notify(string message)
    {
        if (OnNotify != null) OnNotify(message);
        else Debug.Log("[ApiConfig] " + message);
    }

    void OnDisable()
    {
        if (keyField != null) keyField.DeactivateInputField();
        if (modelField != null) modelField.DeactivateInputField();
        if (baseUrlField != null) baseUrlField.DeactivateInputField();
    }
}
