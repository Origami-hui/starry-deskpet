using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Inline plugin manager (Phase 1) embedded in the DSH config panel: lists the sdk profile's
/// extra (installed) bundles and plugins, toggles them via cordis.patch.yml / package.json.
/// No separate popup, no npm/pnpm, and never touches the global DSH profile or WeChat config.
/// </summary>
public class PetDshPluginsPanel : MonoBehaviour
{
    private const float FooterH = 32f;
    private const float RowH = 25f;

    public RectTransform View;
    private RectTransform list;
    private ScrollRect scroll;
    private Text headerLabel;
    private Text toggleBuiltinText;
    private Text statusLabel;

    private bool showBuiltin;
    private PetConfig cfg;
    private Action onRestart;
    private Action<string> onNotify;
    private Task<string> dumpTask;
    private bool dirty;
    private string statusOverride;

    public void BuildInline(RectTransform parent)
    {
        View = PetUIFactory.Inset(parent, "PluginsInline", 0f, 0f, 0f, 0f);
        var content = PetUIFactory.Inset(View, "Content", 2f, 0f, 2f, 0f);

        // Short one-line caption + "show built-in" toggle; full path is in the hover hint.
        var headerRow = PetUIFactory.Row(content, 20f, 6f, true);
        PetUIFactory.AnchorTop(headerRow, 0f, 20f);
        headerLabel = PetUIFactory.Label(headerRow, "仅显示额外安装 / 新建", 10,
            PetUIFactory.TextFaint, TextAnchor.MiddleLeft, false);
        PetUIFactory.FlexibleWidth(headerLabel.gameObject);
        headerLabel.raycastTarget = true;
        headerLabel.gameObject.AddComponent<PetHintHover>().Bind("");
        var toggleBuiltin = PetUIFactory.GhostBtn(headerRow, "显示内置", OnToggleBuiltin, 10);
        PetUIFactory.FixedWidth(toggleBuiltin.gameObject, 72f);
        toggleBuiltinText = toggleBuiltin.GetComponentInChildren<Text>();

        list = PetUIFactory.Scroll(content, out scroll);
        PetUIFactory.FillBetween((RectTransform)scroll.transform, 22f, FooterH + 18f);
        var listLayout = list.GetComponent<VerticalLayoutGroup>();
        if (listLayout != null)
        {
            var pad = listLayout.padding;
            pad.right = 18; // keep the ✓ / ○ column clear of the scrollbar and card edge
            listLayout.padding = pad;
        }

        statusLabel = PetUIFactory.Label(content, "", 10, PetUIFactory.TextDim,
            TextAnchor.MiddleLeft, true);
        PetUIFactory.AnchorBottom((RectTransform)statusLabel.transform, FooterH + 2f, 14f);

        var footer = PetUIFactory.Row(content, FooterH, 6f, false);
        PetUIFactory.AnchorBottom(footer, 0f, FooterH);
        var refresh = PetUIFactory.GhostBtn(footer, "重新读取", OnRefresh, 11);
        PetUIFactory.FixedWidth(refresh.gameObject, 68f);
        var openDir = PetUIFactory.GhostBtn(footer, "打开目录", OnOpenDir, 11);
        PetUIFactory.FixedWidth(openDir.gameObject, 68f);
        var spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(footer, false);
        PetUIFactory.FlexibleWidth(spacer, 1f);
        var restart = PetUIFactory.PrimaryBtn(footer, "重启运行时生效", OnRestartClick, 11);
        PetUIFactory.FixedWidth(restart.gameObject, 112f);

        View.gameObject.SetActive(false);
    }

    public void Open(PetConfig config, Action restart, Action<string> notify)
    {
        if (View == null) return;
        cfg = config;
        onRestart = restart;
        onNotify = notify;
        dirty = false;
        statusOverride = null;
        string dir = PetDshPlugins.ProfileDir(cfg);
        var hint = headerLabel != null ? headerLabel.GetComponent<PetHintHover>() : null;
        if (hint != null)
            hint.Bind("只改 " + dir + " 下的 cordis.patch.yml / package.json，不碰全局 DSH 与微信配置；" +
                      "内置插件（@deepseek-ai/*）默认隐藏");
        UpdateHeader(0);
        View.gameObject.SetActive(true);
        ClearList("正在读取插件列表…");
        StartDump();
    }

    public void Hide()
    {
        dumpTask = null;
        if (View != null) View.gameObject.SetActive(false);
    }

    private void StartDump()
    {
        if (cfg == null) return;
        var snapshot = cfg;
        dumpTask = Task.Run(() => PetDshPlugins.RunDumpConfig(snapshot));
    }

    private void Update()
    {
        if (View == null || !View.gameObject.activeSelf) return;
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
        ClearList("正在重新读取…");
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
        Hide();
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
            statusLabel.text = statusOverride;
        else if (dirty)
            statusLabel.text = "已修改，重启运行时生效";
        else
            statusLabel.text = "改动需重启运行时生效";
        statusLabel.color = dirty ? PetUIFactory.Danger : PetUIFactory.TextFaint;
    }

    private void OnToggleBuiltin()
    {
        showBuiltin = !showBuiltin;
        if (cfg != null && View != null && View.gameObject.activeSelf) Reload();
        else UpdateHeader(0);
    }

    private void UpdateHeader(int builtinCount)
    {
        if (headerLabel != null)
            headerLabel.text = showBuiltin
                ? "显示全部（含内置 " + builtinCount + "）"
                : "仅显示额外安装 / 新建";
        if (toggleBuiltinText != null) toggleBuiltinText.text = showBuiltin ? "隐藏内置" : "显示内置";
    }

    private void Reload()
    {
        if (list == null) return;
        for (int i = list.childCount - 1; i >= 0; i--)
            Destroy(list.GetChild(i).gameObject);
        statusOverride = null;
        RefreshStatus();

        string err;
        var all = PetDshPlugins.List(cfg, out err);
        if (!string.IsNullOrEmpty(err) && all.Count == 0)
        {
            statusOverride = err;
            RefreshStatus();
            return;
        }
        int builtinCount = all.Count(x => x.Builtin);
        var plugins = showBuiltin ? all : all.Where(x => !x.Builtin).ToList();
        UpdateHeader(builtinCount);

        var bundles = PetDshPlugins.Bundles(cfg)
            .Where(b => showBuiltin || !PetDshPlugins.IsCoreBundle(b)).ToList();
        AddSection("配置包（bundles）");
        if (bundles.Count == 0)
            AddPlaceholder("暂无额外安装的配置包（如 dsh-speak-up / 本地 link 包）");
        foreach (string pkg in bundles)
        {
            string p = pkg;
            bool core = PetDshPlugins.IsCoreBundle(p);
            var row = AddRow(p, core ? "核心配置包，不可停用" : "点击停用该 bundle（重启后生效）");
            var btn = row.GetComponentInChildren<Button>();
            if (btn != null) Destroy(btn.gameObject);
            if (core)
            {
                var coreLab = PetUIFactory.Label(row, "核心", 9, PetUIFactory.TextFaint,
                    TextAnchor.MiddleRight, false);
                PetUIFactory.FixedWidth(coreLab.gameObject, 32f);
            }
            else
            {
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

        AddSection("插件（点击 ✓ / ○ 切换启停）");
        if (plugins.Count == 0)
            AddPlaceholder("暂无额外安装或新建的插件（如 dsh-speak-up）；「显示内置」可查看自带的 " +
                           builtinCount + " 个官方插件");
        foreach (var e in plugins)
        {
            var entry = e;
            string tip = entry.Id + (string.IsNullOrEmpty(entry.Package) ? "" : "  ·  " + entry.Package) +
                         "\n当前：" + StateText(entry) +
                         (entry.Core ? "\n核心插件，不可停用" :
                          "\n点击右侧按钮" + (entry.Disabled ? "启用" : "停用") + "（重启后生效）");
            var row = AddRow(entry.Id, tip);
            var btn = row.GetComponentInChildren<Button>();
            if (entry.Core)
            {
                if (btn != null) Destroy(btn.gameObject);
                var coreLab = PetUIFactory.Label(row, "核心", 9, PetUIFactory.TextFaint,
                    TextAnchor.MiddleRight, false);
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
                    string err2;
                    bool ok = PetDshPlugins.SetDisabled(cfg, entry.Id, !entry.Disabled, out err2);
                    if (!ok)
                    {
                        statusOverride = err2;
                        if (onNotify != null) onNotify(err2 ?? "操作失败");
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
        if (e.HasOverride) return e.OverrideDisabled ? "已停用（自定义）" : "已启用（自定义）";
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
        PetUIFactory.Height(lab.gameObject, 20f);
        lab.raycastTarget = false;
    }

    private void AddPlaceholder(string text)
    {
        var lab = PetUIFactory.Label(list, text, 10, PetUIFactory.TextFaint, TextAnchor.UpperLeft, true);
        PetUIFactory.Height(lab.gameObject, 34f);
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
