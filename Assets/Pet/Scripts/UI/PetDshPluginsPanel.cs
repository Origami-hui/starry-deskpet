using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Phase 1 DSH plugin manager: lists the sdk profile's plugins (from a --dump-config run) and
/// bundles, toggles them by editing cordis.patch.yml / package.json, and restarts the runtime.
/// </summary>
public class PetDshPluginsPanel : MonoBehaviour
{
    private const float W = 400f;
    private const float H = 520f;
    private const float TitleH = 30f;
    private const float FooterH = 32f;
    private const float RowH = 25f;
    private const float Inset = 14f;

    private RectTransform root;
    private RectTransform scrim;
    private RectTransform list;
    private ScrollRect scroll;
    private PetPanelTransition transition;
    private Text pathLabel;
    private Text statusLabel;

    private PetConfig cfg;
    private Action onRestart;
    private Action<string> onNotify;
    private Task<string> dumpTask;
    private bool dirty;
    private string statusOverride;

    public bool IsVisible { get { return root != null && root.gameObject.activeSelf; } }

    public void Build(RectTransform parent)
    {
        scrim = PetPopupChrome.CreateScrim(parent, "DshPluginsScrim", Close);
        root = PetPopupChrome.CreateDialog(parent, "DshPluginsPanel", W, H, out transition, 0.92f);
        var content = PetUIFactory.Inset(root, "Content", Inset, 0f, Inset, Inset);
        PetPopupChrome.CreateTitle(content, TitleH, "插件管理（DSH 运行时）", 14, Close);

        pathLabel = PetUIFactory.Label(content, "", 10, PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        pathLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
        PetUIFactory.AnchorTop((RectTransform)pathLabel.transform, TitleH + 4f, 14f);
        pathLabel.raycastTarget = true;
        pathLabel.gameObject.AddComponent<PetHintHover>().Bind("");

        list = PetUIFactory.Scroll(content, out scroll);
        PetUIFactory.FillBetween((RectTransform)scroll.transform, TitleH + 22f, FooterH + 20f);
        PetUIFactory.VerticalScrollbar((Transform)scroll.transform, 4f, 1f, 2f);

        statusLabel = PetUIFactory.Label(content, "", 10, PetUIFactory.TextDim, TextAnchor.MiddleLeft, false);
        statusLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
        PetUIFactory.AnchorBottom((RectTransform)statusLabel.transform, FooterH + 4f, 14f);

        var footer = PetUIFactory.Row(content, FooterH, 8f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var refresh = PetUIFactory.GhostBtn(footer, "重新读取", OnRefresh, 12);
        PetUIFactory.FixedWidth(refresh.gameObject, 84f);
        var openDir = PetUIFactory.GhostBtn(footer, "打开目录", OnOpenDir, 12);
        PetUIFactory.FixedWidth(openDir.gameObject, 84f);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var restart = PetUIFactory.PrimaryBtn(footer, "重启运行时生效", OnRestartClick, 12);
        PetUIFactory.FixedWidth(restart.gameObject, 122f);

        scrim.gameObject.SetActive(false);
        root.gameObject.SetActive(false);
    }

    public void Open(PetConfig config, Action restart, Action<string> notify)
    {
        if (root == null) return;
        cfg = config;
        onRestart = restart;
        onNotify = notify;
        dirty = false;
        statusOverride = null;
        if (pathLabel != null)
        {
            string dir = PetDshPlugins.ProfileDir(cfg);
            pathLabel.text = "仅管理桌宠 DSH 的 sdk 配置：" + dir;
            var hint = pathLabel.GetComponent<PetHintHover>();
            if (hint != null) hint.Bind("只改 " + dir + " 下的 cordis.patch.yml / package.json，不碰全局 DSH 与微信配置");
        }
        Fit();
        if (scrim != null) scrim.gameObject.SetActive(true);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (transition != null) transition.Open();
        else root.localScale = Vector3.one;
        ClearList("正在读取插件列表…");
        StartDump();
    }

    public void Close()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        if (scrim != null) scrim.gameObject.SetActive(false);
        if (transition != null)
            transition.Close(() => { if (root != null) root.gameObject.SetActive(false); });
        else root.gameObject.SetActive(false);
    }

    public void HideNow()
    {
        if (root == null) return;
        if (transition != null) transition.SnapOpen();
        root.gameObject.SetActive(false);
        if (scrim != null) scrim.gameObject.SetActive(false);
    }

    private void Fit()
    {
        if (root == null) return;
        // Parent is the settings card (narrow); clamp to its size but keep the dialog usable.
        PetPopupChrome.FitToParent(root, W, H, 8f, 280f, 300f);
    }

    private void StartDump()
    {
        if (cfg == null) return;
        var snapshot = cfg;
        dumpTask = Task.Run(() => PetDshPlugins.RunDumpConfig(snapshot));
    }

    private void Update()
    {
        if (root == null || !root.gameObject.activeSelf) return;
        if (dumpTask != null && dumpTask.IsCompleted)
        {
            var t = dumpTask;
            dumpTask = null;
            string err = null;
            try { err = t.Result; } catch (Exception e) { err = e.Message; }
            if (!string.IsNullOrEmpty(err))
            {
                ClearList("读取失败：" + err);
                return;
            }
            Reload();
        }
    }

    private void OnRefresh()
    {
        statusOverride = null;
        ClearList("正在重新读取插件列表…");
        StartDump();
        RefreshStatus();
    }

    private void OnOpenDir()
    {
        try
        {
            string dir = PetDshPlugins.ProfileDir(cfg);
            if (System.IO.Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            else if (onNotify != null) onNotify("还没有 DSH 配置目录，先启动一次 DSH 运行时");
        }
        catch (Exception e)
        {
            if (onNotify != null) onNotify("打开目录失败：" + e.Message);
        }
    }

    private void OnRestartClick()
    {
        if (onRestart != null) onRestart();
        if (onNotify != null) onNotify("正在重启 DSH 运行时…");
        Close();
    }

    private void ClearList(string status)
    {
        statusOverride = status;
        RefreshStatus();
        if (list == null) return;
        for (int i = list.childCount - 1; i >= 0; i--)
            Destroy(list.GetChild(i).gameObject);
    }

    private void RefreshStatus()
    {
        if (statusLabel == null) return;
        if (!string.IsNullOrEmpty(statusOverride))
        {
            statusLabel.text = statusOverride;
            statusLabel.color = PetUIFactory.TextDim;
        }
        else if (dirty)
        {
            statusLabel.text = "已修改，点「重启运行时生效」后才会生效";
            statusLabel.color = PetUIFactory.Danger;
        }
        else
        {
            statusLabel.text = "启停通过 cordis.patch.yml 覆盖，重启运行时后生效";
            statusLabel.color = PetUIFactory.TextFaint;
        }
    }

    private void Reload()
    {
        if (list == null) return;
        for (int i = list.childCount - 1; i >= 0; i--)
            Destroy(list.GetChild(i).gameObject);
        statusOverride = null;
        RefreshStatus();

        string err;
        var plugins = PetDshPlugins.List(cfg, out err);
        if (!string.IsNullOrEmpty(err) && plugins.Count == 0)
        {
            statusOverride = err;
            RefreshStatus();
            return;
        }

        // ---- bundles ----
        AddSection("配置包（bundles）");
        foreach (string pkg in PetDshPlugins.Bundles(cfg))
        {
            string p = pkg;
            bool core = PetDshPlugins.IsCoreBundle(p);
            var row = AddRow(p, core ? "核心配置包，不可停用" : "点击右侧按钮停用该 bundle（重启后生效）");
            var btn = row.GetComponentInChildren<Button>();
            if (core)
            {
                if (btn != null) Destroy(btn.gameObject);
                var coreLab = PetUIFactory.Label(row, "核心", 9, PetUIFactory.TextFaint, TextAnchor.MiddleRight, false);
                PetUIFactory.FixedWidth(coreLab.gameObject, 32f);
            }
            else
            {
                // Bundles in package.json are enabled; toggle removes them (backup .bak kept).
                if (btn != null) Destroy(btn.gameObject);
                var off = PetUIFactory.GhostBtn(row, "○", () =>
                {
                    if (PetDshPlugins.IsCoreBundle(p)) return;
                    string e;
                    bool ok = PetDshPlugins.SetBundleEnabled(cfg, p, false, out e);
                    if (!ok) { statusOverride = e; RefreshStatus(); if (onNotify != null) onNotify(e ?? "操作失败"); return; }
                    dirty = true;
                    Reload();
                }, 15);
                SetBtnColor(off, PetUIFactory.Ok);
                PetUIFactory.FixedWidth(off.gameObject, 32f);
            }
        }

        // ---- plugins ----
        AddSection("插件（点击 ✓ / ○ 切换启停）");
        foreach (var e in plugins)
        {
            var entry = e;
            string tip = entry.Id + (string.IsNullOrEmpty(entry.Package) ? "" : "  ·  " + entry.Package) +
                         "\n当前：" + StateText(entry) +
                         (entry.Core ? "\n核心插件，停用会导致运行时无法工作，已锁定" : "\n点击右侧按钮" + (entry.Disabled ? "启用" : "停用") + "（重启运行时后生效）");
            var row = AddRow(entry.Id, tip);
            var btn = row.GetComponentInChildren<Button>();
            if (entry.Core)
            {
                if (btn != null) Destroy(btn.gameObject);
                var coreLab = PetUIFactory.Label(row, "核心", 9, PetUIFactory.TextFaint, TextAnchor.MiddleRight, false);
                PetUIFactory.FixedWidth(coreLab.gameObject, 32f);
            }
            else if (btn != null)
            {
                var t = btn.GetComponentInChildren<Text>();
                if (t != null)
                {
                    t.text = entry.Disabled ? "○" : "✓";
                    t.color = entry.Disabled ? PetUIFactory.TextFaint : PetUIFactory.Ok;
                }
                btn.onClick.AddListener(() =>
                {
                    string e;
                    bool ok = PetDshPlugins.SetDisabled(cfg, entry.Id, !entry.Disabled, out e);
                    if (!ok)
                    {
                        statusOverride = e;
                        if (onNotify != null) onNotify(e ?? "操作失败");
                        RefreshStatus();
                        return;
                    }
                    dirty = true;
                    Reload();
                });
            }
        }
        Canvas.ForceUpdateCanvases();
        if (scroll != null) scroll.verticalNormalizedPosition = 1f;
    }

    private static string StateText(DshPluginEntry e)
    {
        if (e.HasOverride) return e.OverrideDisabled ? "已停用（自定义覆盖）" : "已启用（自定义覆盖）";
        if (e.BaseDisabled) return "默认停用";
        if (e.BaseConditional) return "按运行环境自动决定";
        return "启用";
    }

    private void SetBtnColor(Button b, Color c)
    {
        var t = b != null ? b.GetComponentInChildren<Text>() : null;
        if (t != null) t.color = c;
    }

    private void AddSection(string title)
    {
        var lab = PetUIFactory.Label(list, title, 10, PetUIFactory.TextFaint, TextAnchor.LowerLeft, false);
        PetUIFactory.Height(lab.gameObject, 22f);
        lab.raycastTarget = false;
    }

    private RectTransform AddRow(string label, string hint)
    {
        var row = PetUIFactory.Row(list, RowH, 4f, false);
        PetUIFactory.Height(row.gameObject, RowH);
        var lab = PetUIFactory.Label(row, label, 11, PetUIFactory.TextMain, TextAnchor.MiddleLeft, false);
        lab.horizontalOverflow = HorizontalWrapMode.Overflow;
        PetUIFactory.FlexibleWidth(lab.gameObject);
        var btn = PetUIFactory.GhostBtn(row, "✓", () => { }, 15);
        PetUIFactory.FixedWidth(btn.gameObject, 32f);
        var hit = row.gameObject.AddComponent<Image>();
        hit.color = new Color(0f, 0f, 0f, 0f);
        hit.raycastTarget = true;
        row.gameObject.AddComponent<PetHintHover>().Bind(hint);
        return row;
    }
}
