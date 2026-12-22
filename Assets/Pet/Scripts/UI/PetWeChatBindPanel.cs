using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// In-pet WeChat binding popup: shows the provisioning QR code returned by the hidden IM host
/// (no browser involved), tracks scan/confirm/verify states, and lets the user refresh or cancel.
/// Lives on the settings card as a centered overlay (same scrim + pop transition as the DSH
/// config popup). All surfaces are built through PetUIFactory so the colour-key window stays
/// crisp; the QR texture itself is binarised opaque black/white and drawn 1:1 by a RawImage.
/// </summary>
public class PetWeChatBindPanel : MonoBehaviour
{
    private const float PanelW = 336f;
    private const float PanelH = 548f;
    private const float Inset = 14f;
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float QrBox = 232f;

    private RectTransform root;
    private RectTransform scrim;
    private PetPanelTransition transition;

    private Text statusText;
    private Text detailText;
    private RawImage qrImage;
    private Text qrPlaceholder;
    private RectTransform verifyRow;
    private InputField verifyField;
    private Button primaryBtn;
    private Text primaryLabel;
    private Button secondaryBtn;

    private PetWeChatHost host;
    private bool hostBound;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetUIFactory.Inset(parent, "WeChatBindScrim", 0f, 0f, 0f, 0f);
        PetUIFactory.MakeRaycastable(scrim.gameObject);
        var scrimBtn = scrim.gameObject.AddComponent<Button>();
        scrimBtn.transition = Selectable.Transition.None;
        scrimBtn.onClick.AddListener(Close);

        root = PetUIFactory.Panel(parent, "WeChatBindPanel", PetUIFactory.CardBg, 14, PetUIFactory.BorderColor);
        root.anchorMin = new Vector2(0.5f, 0.5f);
        root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = new Vector2(PanelW, PanelH);
        root.anchoredPosition = Vector2.zero;

        transition = root.gameObject.AddComponent<PetPanelTransition>();
        transition.openFrom = 0.92f;
        transition.openDuration = 0.13f;
        transition.closeDuration = 0.1f;
        transition.closeTo = 0.92f;

        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);

        // ---- title row ----
        var titleRow = PetUIFactory.Row(content, TitleH, 8f, false);
        PetUIFactory.AnchorTop(titleRow, 0f, TitleH);
        PetUIFactory.MakeRaycastable(titleRow.gameObject);
        var title = PetUIFactory.Label(titleRow, "微信远程聊天", 14, PetUIFactory.TextMain,
            TextAnchor.MiddleLeft, false, true);
        PetUIFactory.FlexibleWidth(title.gameObject);
        PetUIFactory.Height(title.gameObject, TitleH);
        PetUIFactory.CloseBtn(titleRow, Close, 26f);

        // ---- body (between title and footer) ----
        var body = PetUIFactory.Inset(content, "Body", 0f, TitleH + 6f, 0f, FooterH + 8f);

        statusText = PetUIFactory.Label(body, "正在准备…", 13, PetUIFactory.TextMain,
            TextAnchor.MiddleCenter, false, true);
        var sr = (RectTransform)statusText.transform;
        sr.anchorMin = new Vector2(0f, 1f);
        sr.anchorMax = new Vector2(1f, 1f);
        sr.pivot = new Vector2(0.5f, 1f);
        sr.offsetMin = new Vector2(0f, -24f);
        sr.offsetMax = new Vector2(0f, 0f);

        detailText = PetUIFactory.Label(body, "", 11, PetUIFactory.TextDim,
            TextAnchor.UpperCenter, true, false);
        detailText.horizontalOverflow = HorizontalWrapMode.Wrap;
        detailText.verticalOverflow = VerticalWrapMode.Truncate;
        var dr = (RectTransform)detailText.transform;
        dr.anchorMin = new Vector2(0f, 1f);
        dr.anchorMax = new Vector2(1f, 1f);
        dr.pivot = new Vector2(0.5f, 1f);
        dr.offsetMin = new Vector2(4f, -74f);
        dr.offsetMax = new Vector2(-4f, -28f);

        // ---- QR card ----
        var qrCard = PetUIFactory.Card(body, "QrCard", 14, Color.white, PetUIFactory.BorderColor);
        var qrt = qrCard;
        qrt.anchorMin = qrt.anchorMax = new Vector2(0.5f, 1f);
        qrt.pivot = new Vector2(0.5f, 1f);
        qrt.sizeDelta = new Vector2(QrBox + 20f, QrBox + 20f);
        qrt.anchoredPosition = new Vector2(0f, -82f);
        var qrImgGo = new GameObject("QrImage", typeof(RectTransform), typeof(RawImage));
        qrImgGo.transform.SetParent(qrCard, false);
        qrImage = qrImgGo.GetComponent<RawImage>();
        qrImage.color = Color.white;
        qrImage.raycastTarget = false;
        qrImage.uvRect = new Rect(0f, 0f, 1f, 1f);
        qrImage.enabled = false;
        PetUIFactory.Stretch((RectTransform)qrImgGo.transform, 10f, 10f, 10f, 10f);

        qrPlaceholder = PetUIFactory.Label(qrCard, "正在准备服务…", 12, PetUIFactory.TextDim,
            TextAnchor.MiddleCenter, true, false);
        PetUIFactory.Stretch((RectTransform)qrPlaceholder.transform, 22f, 22f, 22f, 22f);

        // ---- verification code row (only while the phone asks for a code) ----
        verifyRow = PetUIFactory.Row(body, 34f, 8f, false);
        verifyRow.anchorMin = new Vector2(0f, 1f);
        verifyRow.anchorMax = new Vector2(1f, 1f);
        verifyRow.pivot = new Vector2(0.5f, 1f);
        verifyRow.offsetMin = new Vector2(0f, -360f);
        verifyRow.offsetMax = new Vector2(0f, -326f);
        verifyField = PetUIFactory.Input(verifyRow, "手机上的 4-8 位数字验证码");
        verifyField.contentType = InputField.ContentType.IntegerNumber;
        verifyField.characterLimit = 8;
        PetUIFactory.FlexibleWidth(verifyField.gameObject);
        verifyField.onEndEdit.AddListener(_ =>
        {
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                SubmitVerify();
        });
        var verifyBtn = PetUIFactory.GhostBtn(verifyRow, "验证", SubmitVerify, 12);
        PetUIFactory.FixedWidth(verifyBtn.gameObject, 62f);
        verifyRow.gameObject.SetActive(false);

        // ---- footer ----
        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        primaryBtn = PetUIFactory.PrimaryBtn(footer, "刷新二维码", OnPrimary, 12);
        PetUIFactory.FixedWidth(primaryBtn.gameObject, 108f);
        primaryLabel = primaryBtn.GetComponentInChildren<Text>();
        secondaryBtn = PetUIFactory.GhostBtn(footer, "关闭", Close, 12);
        PetUIFactory.FixedWidth(secondaryBtn.gameObject, 68f);

        root.gameObject.SetActive(false);
    }

    void OnDestroy()
    {
        UnbindHost();
    }

    private void BindHost()
    {
        var h = PetWeChatHost.Instance;
        if (h == host && hostBound) return;
        UnbindHost();
        host = h;
        if (host != null)
        {
            host.Changed += Refresh;
            hostBound = true;
        }
    }

    private void UnbindHost()
    {
        if (host != null && hostBound) host.Changed -= Refresh;
        hostBound = false;
    }

    public void Open()
    {
        if (root == null) return;
        BindHost();
        FitToParent();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        if (host != null && host.Phase == WeChatHostPhase.Ready &&
            !host.BotConnected && !host.IsBound && !host.ProvisionActive && host.ProvisionStatus != "connected")
        {
            host.StartProvisioning();
        }
        Refresh();
    }

    private void OnPrimary()
    {
        var h = PetWeChatHost.Instance;
        if (h == null) return;
        if (h.Phase == WeChatHostPhase.Error)
        {
            h.RetryStart();
            return;
        }
        if (h.Phase == WeChatHostPhase.Ready)
            h.RefreshProvisioning();
    }

    private void SubmitVerify()
    {
        var h = PetWeChatHost.Instance;
        if (h == null || verifyField == null) return;
        string code = (verifyField.text ?? "").Trim();
        if (string.IsNullOrEmpty(code)) return;
        h.SubmitVerification(code);
        verifyField.DeactivateInputField();
        verifyField.text = "";
    }

    public void Close()
    {
        var h = PetWeChatHost.Instance;
        bool cancel = h != null && h.IsReady && h.ProvisionActive;
        // Hide first so the Bump from CancelProvisioning cannot re-arm auto-provisioning.
        HideNow();
        if (cancel) h.CancelProvisioning();
    }

    public void HideNow()
    {
        if (root == null) return;
        if (verifyField != null) verifyField.DeactivateInputField();
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    private void FitToParent()
    {
        var parent = root.parent as RectTransform;
        float w = PanelW, h = PanelH;
        if (parent != null && parent.rect.width > 1f && parent.rect.height > 1f)
        {
            w = Mathf.Min(PanelW, parent.rect.width - Inset * 2f);
            h = Mathf.Min(PanelH, parent.rect.height - Inset * 2f);
        }
        root.sizeDelta = new Vector2(Mathf.Max(240f, w), Mathf.Max(360f, h));
    }

    private void Refresh()
    {
        if (root == null) return;
        if (host == null || host != PetWeChatHost.Instance) BindHost();
        var h = host;

        // First-time binding: once the sidecar finishes starting while this panel is open,
        // fetch the QR automatically instead of sitting on "正在生成二维码…" forever.
        // Bound accounts are excluded: closing/re-enabling WeChat must never re-run QR bind.
        if (root.gameObject.activeSelf && h != null && h.Phase == WeChatHostPhase.Ready &&
            !h.BotConnected && !h.IsBound && !h.ProvisionActive &&
            string.IsNullOrEmpty(h.ProvisionStatus))
        {
            h.StartProvisioning();
        }

        if (h == null)
        {
            SetTexts("微信服务未就绪", "请重新打开设置后再试", PetUIFactory.Danger);
            ShowQr(null, "服务未就绪");
            SetVerify(false);
            SetPrimary(false, false, "刷新二维码");
            return;
        }

        Texture2D qr = null;
        string placeholder = "";
        bool verify = false;
        bool primaryVisible = true;
        bool primaryEnabled = true;
        string primaryText = "刷新二维码";

        switch (h.Phase)
        {
            case WeChatHostPhase.Disabled:
                SetTexts("未启用", "请在设置中开启「远程聊天（微信）」", PetUIFactory.TextDim);
                placeholder = "未启用";
                primaryVisible = false;
                break;

            case WeChatHostPhase.Preparing:
                SetTexts("正在准备微信服务…", string.IsNullOrEmpty(h.PrepareHint) ? "首次启用约需 1 分钟" : h.PrepareHint,
                    PetUIFactory.Accent);
                placeholder = "正在准备服务…";
                primaryEnabled = false;
                primaryText = "请稍候";
                break;

            case WeChatHostPhase.Starting:
                SetTexts("正在启动微信服务…", string.IsNullOrEmpty(h.PrepareHint) ? "约 15–30 秒" : h.PrepareHint,
                    PetUIFactory.Accent);
                placeholder = "正在启动服务…";
                primaryEnabled = false;
                primaryText = "请稍候";
                break;

            case WeChatHostPhase.Error:
                SetTexts("微信服务异常", string.IsNullOrEmpty(h.LastError) ? "请稍后点「重试启动」" : h.LastError,
                    PetUIFactory.Danger);
                placeholder = "服务未就绪";
                primaryVisible = true;
                primaryEnabled = true;
                primaryText = "重试启动";
                break;

            default: // Ready
                if (h.BotConnected || h.ProvisionStatus == "connected")
                {
                    SetTexts("已连接微信", "直接在微信里给我发消息就行；聊天记录会同步到本地「历史」。", PetUIFactory.Ok);
                    placeholder = "✓ 已连接";
                    primaryVisible = false;
                }
                else if (string.IsNullOrEmpty(h.ProvisionStatus) && h.IsBound)
                {
                    SetTexts("正在连接微信…", "已绑定微信账号，正在恢复连接，请稍候", PetUIFactory.Accent);
                    placeholder = "正在连接…";
                    primaryText = "重新绑定";
                }
                else
                {
                    string st = h.ProvisionStatus ?? "";
                    if (st == "pending")
                    {
                        if (h.QrTexture != null)
                        {
                            SetTexts("请用微信扫码绑定", "打开微信「扫一扫」扫描二维码（约 2 分钟内有效）", PetUIFactory.TextMain);
                            qr = h.QrTexture;
                        }
                        else
                        {
                            SetTexts("正在生成二维码…", "请稍候片刻", PetUIFactory.Accent);
                            placeholder = "正在生成二维码…";
                        }
                    }
                    else if (st == "scanned")
                    {
                        SetTexts("已扫码，请在手机上确认", "在微信里点击确认后会自动完成绑定", PetUIFactory.Accent);
                        qr = h.QrTexture;
                        placeholder = "已扫码…";
                    }
                    else if (st == "needs_verification")
                    {
                        SetTexts("需要输入验证码", string.IsNullOrEmpty(h.ProvisionError)
                            ? "请在微信中查看数字验证码，并输入到下方" : h.ProvisionError, PetUIFactory.Accent);
                        qr = h.QrTexture;
                        placeholder = "请输入验证码";
                        verify = true;
                    }
                    else if (st == "connecting")
                    {
                        SetTexts("正在连接微信…", "绑定成功，正在建立消息连接", PetUIFactory.Accent);
                        placeholder = "正在连接…";
                    }
                    else if (st == "expired")
                    {
                        SetTexts("二维码已过期", string.IsNullOrEmpty(h.ProvisionError)
                            ? "请点「刷新二维码」重新获取" : h.ProvisionError, PetUIFactory.Danger);
                        placeholder = "二维码已过期";
                    }
                    else if (st == "failed")
                    {
                        SetTexts("绑定失败", string.IsNullOrEmpty(h.ProvisionError)
                            ? "获取二维码失败，请点「刷新二维码」重试" : h.ProvisionError, PetUIFactory.Danger);
                        placeholder = "获取二维码失败";
                    }
                    else if (st == "cancelled")
                    {
                        SetTexts("已取消绑定", "点「刷新二维码」重新开始扫码绑定", PetUIFactory.TextDim);
                        placeholder = "已取消";
                    }
                    else
                    {
                        SetTexts("正在获取二维码…", "正在向微信申请绑定二维码，请稍候", PetUIFactory.Accent);
                        placeholder = "正在生成二维码…";
                    }
                }
                break;
        }

        ShowQr(qr, placeholder);
        SetVerify(verify);
        SetPrimary(primaryVisible, primaryEnabled, primaryText);
    }

    private void SetTexts(string status, string detail, Color statusColor)
    {
        if (statusText != null)
        {
            statusText.text = status ?? "";
            statusText.color = statusColor;
        }
        if (detailText != null) detailText.text = detail ?? "";
    }

    private void ShowQr(Texture2D tex, string placeholder)
    {
        bool has = tex != null;
        if (qrImage != null)
        {
            qrImage.enabled = has;
            qrImage.texture = has ? tex : null;
        }
        if (qrPlaceholder != null)
        {
            qrPlaceholder.gameObject.SetActive(!has);
            if (!has) qrPlaceholder.text = string.IsNullOrEmpty(placeholder) ? "请稍候…" : placeholder;
        }
    }

    private void SetVerify(bool visible)
    {
        if (verifyRow != null && verifyRow.gameObject.activeSelf != visible)
            verifyRow.gameObject.SetActive(visible);
        if (!visible && verifyField != null && verifyField.isFocused) verifyField.DeactivateInputField();
    }

    private void SetPrimary(bool visible, bool interactable, string label)
    {
        if (primaryBtn == null) return;
        if (primaryBtn.gameObject.activeSelf != visible) primaryBtn.gameObject.SetActive(visible);
        primaryBtn.interactable = interactable;
        if (primaryLabel != null) primaryLabel.text = label ?? "";
    }
}
