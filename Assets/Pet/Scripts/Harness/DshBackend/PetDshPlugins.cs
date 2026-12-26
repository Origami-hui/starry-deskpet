using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

/// <summary>
/// DSH plugin management (Phase 1: view + enable/disable, no npm/pnpm).
/// Reads the sdk profile: package.json bundles, cordis.patch.yml overrides, and the composed
/// plugin list dumped by `runtime --profile sdk --dump-config`. Writes overrides back to
/// cordis.patch.yml (backup .bak first). Changes take effect after the DSH runtime restarts.
/// Only the pet's own profile (dsh-home/profiles/sdk) is touched.
/// </summary>
public class DshPluginEntry
{
    public string Id = "";
    public string Package = "";
    public bool BaseDisabled;        // from dump-config
    public bool BaseConditional;     // dump has a !!js disabled expression
    public bool HasOverride;
    public bool OverrideDisabled;
    public bool Disabled;            // effective for display
    public bool Core;                // protected: cannot be disabled
    public bool Builtin;             // shipped with the runtime (@deepseek-ai/* package)
}

public static class PetDshPlugins
{
    public const string DumpFileName = "dsh-config-dump.yml";

    // Core plumbing: disabling these breaks the runtime itself (model, sessions, tools loop,
    // storage, permissions). Everything else (tool-*, skill*, *-manager, mcp-manager, ...) is fair game.
    private static readonly HashSet<string> CoreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "plugin-manager", "plugin-package-inventory-deepseek",
        "llm", "session", "session-log-deepseek", "session-persistence-jsonl", "session-data-persisted",
        "session-projection", "session-query-sqlite", "session-title", "session-title-llm",
        "typert", "typert-loader", "typert-gateway",
        "agent", "agent-default-model", "agent-preset-registry", "agent-instructions",
        "storage", "storage-json", "storage-domain", "subprocess", "sandbox", "sandbox-policy",
        "approval", "permission", "authorization", "credentials", "jobs", "timer",
        "working-directory", "settings", "config-editor", "shell-env", "attachment-local",
        "remote-access", "deepseek-auth", "deepseek-account", "session-projection-cache",
        "llm-pi-ai", "llm-retry", "mcp-manager", "upstream-skills"
    };

    private const string CoreBundles = "@deepseek-ai/dsh-base,@deepseek-ai/dsh-sdk-app";

    public static string HomeDir(PetConfig cfg)
    {
        string configured = cfg != null && cfg.harness != null ? cfg.harness.dshHomeDir : null;
        return string.IsNullOrEmpty(configured)
            ? Path.Combine(Application.persistentDataPath, "dsh-home")
            : configured;
    }

    public static string ProfileDir(PetConfig cfg)
    {
        return Path.Combine(HomeDir(cfg), "profiles", "sdk");
    }

    public static string PatchPath(PetConfig cfg)
    {
        return Path.Combine(ProfileDir(cfg), "cordis.patch.yml");
    }

    public static string DumpCachePath(PetConfig cfg)
    {
        return Path.Combine(HomeDir(cfg), DumpFileName);
    }

    public static string PackageJsonPath(PetConfig cfg)
    {
        return Path.Combine(ProfileDir(cfg), "package.json");
    }

    public static bool IsCore(string id)
    {
        return CoreIds.Contains(id ?? "");
    }

    /// <summary>
    /// Built-in plugin: its package ships with the bundled core bundles (@deepseek-ai/*).
    /// Anything else (npm-installed plugins like dsh-speak-up, or local `link:` packages such
    /// as @local/process-monitor) is an extra plugin the user added to this profile.
    /// </summary>
    public static bool IsBuiltinPackage(string pkg)
    {
        return !string.IsNullOrEmpty(pkg) && pkg.StartsWith("@deepseek-ai/", StringComparison.OrdinalIgnoreCase);
    }

    // ---- dump-config (run on a worker thread; never call on the Unity main thread) ----

    /// <summary>
    /// Run `runtime --profile sdk --dump-config`, cache stdout to dsh-home/dsh-config-dump.yml.
    /// Returns null on success or a short error message. Safe to call from a background thread.
    /// </summary>
    public static string RunDumpConfig(PetConfig cfg)
    {
        try
        {
            string dir = PetDshRuntime.ResolveDir(cfg != null && cfg.harness != null ? cfg.harness.dshRuntimeDir : null);
            string exe = PetDshRuntime.FindRuntime(dir);
            if (string.IsNullOrEmpty(exe)) return "还没有安装 DSH 运行时";
            string home = HomeDir(cfg);
            if (!Directory.Exists(home)) Directory.CreateDirectory(home);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--profile sdk --dump-config",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = home
            };
            psi.EnvironmentVariables["DSH_HOME"] = home;
            psi.EnvironmentVariables["DEEPSEEK_API_KEY"] = "dump-config";
            PetDshRuntime.ApplyTempEnv(psi);
            using (var p = new Process { StartInfo = psi })
            {
                var sb = new StringBuilder();
                var err = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null && err.Length < 600) err.AppendLine(e.Data); };
                if (!p.Start()) return "无法启动 DSH 运行时";
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(20000))
                {
                    try { p.Kill(); } catch { }
                    return "读取插件列表超时";
                }
                p.WaitForExit(500);
                string text = sb.ToString();
                if (text.Length < 20)
                    return "读取插件列表失败：" + FirstLine(err.ToString(), "无输出");
                PetFileUtil.WriteAllTextAtomic(DumpCachePath(cfg), text, "Plugins");
                return null;
            }
        }
        catch (Exception e)
        {
            return "读取插件列表失败：" + e.Message;
        }
    }

    private static string FirstLine(string s, string fallback)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        string line = s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(line) ? fallback : line.Trim();
    }

    // ---- parsing ------------------------------------------------------------

    /// <summary>Read the cached dump + cordis.patch.yml overrides into a flat plugin list.</summary>
    public static List<DshPluginEntry> List(PetConfig cfg, out string error)
    {
        error = null;
        var list = new List<DshPluginEntry>();
        string cache = DumpCachePath(cfg);
        if (!File.Exists(cache))
        {
            error = "尚未读取插件列表，请点「重新读取」";
            return list;
        }
        Dictionary<string, bool> overrides;
        string patchErr;
        ReadPatch(cfg, out overrides, out patchErr);
        if (!string.IsNullOrEmpty(patchErr)) error = patchErr;

        var byId = new Dictionary<string, DshPluginEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            DshPluginEntry cur = null;
            foreach (string raw in File.ReadAllLines(cache, Encoding.UTF8))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("#")) continue;
                if (line.StartsWith("- id:"))
                {
                    string id = line.Substring(5).Trim().Trim('"', '\'');
                    if (id.Length == 0) { cur = null; continue; }
                    cur = new DshPluginEntry { Id = id, Core = IsCore(id) };
                    if (!byId.ContainsKey(id)) { byId[id] = cur; list.Add(cur); }
                    else cur = byId[id];
                    continue;
                }
                if (cur == null) continue;
                if (!raw.StartsWith(" ") && !raw.StartsWith("\t")) continue;
                string t = line.Trim();
                if (t.StartsWith("name:"))
                {
                    cur.Package = t.Substring(5).Trim().Trim('"', '\'');
                }
                else if (t.StartsWith("disabled:"))
                {
                    string v = t.Substring(9).Trim();
                    if (v.StartsWith("!!js"))
                    {
                        cur.BaseConditional = true;
                        cur.BaseDisabled = false;
                    }
                    else
                    {
                        cur.BaseDisabled = string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
        }
        catch (Exception e)
        {
            error = "解析插件列表失败：" + e.Message;
        }

        foreach (var e in list)
        {
            bool ov;
            e.HasOverride = overrides.TryGetValue(e.Id, out ov);
            e.OverrideDisabled = ov;
            e.Disabled = e.HasOverride ? e.OverrideDisabled : e.BaseDisabled;
            e.Builtin = IsBuiltinPackage(e.Package);
        }
        return list;
    }

    /// <summary>Parse cordis.patch.yml: header comments, id->disabled overrides, opaque blocks kept verbatim.</summary>
    private static void ReadPatch(PetConfig cfg, out Dictionary<string, bool> overrides,
                                  out string error)
    {
        overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        error = null;
        PatchDoc.Document doc;
        error = PatchDoc.Parse(PatchPath(cfg), out doc);
        if (doc != null)
            foreach (var kv in doc.overrides) overrides[kv.Key] = kv.Value;
    }

    /// <summary>Write (or replace) a disabled override for one plugin id. Backup written to .bak.</summary>
    public static bool SetDisabled(PetConfig cfg, string id, bool disabled, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(id)) { error = "插件 id 为空"; return false; }
        if (disabled && IsCore(id)) { error = "核心插件不能停用"; return false; }
        try
        {
            string path = PatchPath(cfg);
            PatchDoc.Document doc;
            string err = PatchDoc.Parse(path, out doc);
            if (!string.IsNullOrEmpty(err) && doc == null)
            {
                error = err;
                return false;
            }
            doc = doc ?? new PatchDoc.Document();
            // If the base plugin is already enabled, a `disabled: false` override is redundant;
            // drop it to keep the patch minimal (unless the dump says it is conditionally disabled).
            if (!disabled)
            {
                bool baseDisabled = false, conditional = false;
                var raw = List(cfg, out err);
                var entry = raw.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (entry != null) { baseDisabled = entry.BaseDisabled; conditional = entry.BaseConditional; }
                if (!baseDisabled && !conditional) doc.overrides.Remove(id);
                else doc.overrides[id] = false;
            }
            else
            {
                doc.overrides[id] = true;
            }
            doc.Save(path);
            return true;
        }
        catch (Exception e)
        {
            error = "写入 cordis.patch.yml 失败：" + e.Message;
            return false;
        }
    }

    /// <summary>Bundles listed in profiles/sdk/package.json `dsh.profile.bundles` (in order).</summary>
    public static List<string> Bundles(PetConfig cfg)
    {
        var result = new List<string>();
        try
        {
            string p = PackageJsonPath(cfg);
            if (!File.Exists(p)) return result;
            var jo = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
            var arr = jo["dsh"]?["profile"]?["bundles"] as Newtonsoft.Json.Linq.JArray;
            if (arr != null) foreach (var t in arr) result.Add(t.ToString());
        }
        catch { }
        return result;
    }

    public static bool IsCoreBundle(string pkg)
    {
        return CoreBundles.Split(',').Any(b => string.Equals(b.Trim(), pkg, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Enable/disable a non-core bundle by editing package.json's dsh.profile.bundles.</summary>
    public static bool SetBundleEnabled(PetConfig cfg, string pkg, bool enabled, out string error)
    {
        error = null;
        if (IsCoreBundle(pkg)) { error = "核心配置包不能停用"; return false; }
        try
        {
            string p = PackageJsonPath(cfg);
            if (!File.Exists(p)) { error = "找不到 package.json"; return false; }
            var jo = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
            var profile = jo["dsh"]?["profile"] as Newtonsoft.Json.Linq.JObject;
            if (profile == null) { error = "package.json 缺少 dsh.profile"; return false; }
            var arr = profile["bundles"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
            bool has = arr.Any(t => string.Equals(t.ToString(), pkg, StringComparison.OrdinalIgnoreCase));
            if (enabled && !has) arr.Add(pkg);
            else if (!enabled && has)
            {
                foreach (var t in arr.Where(t => string.Equals(t.ToString(), pkg, StringComparison.OrdinalIgnoreCase)).ToList())
                    t.Remove();
            }
            profile["bundles"] = arr;
            try { if (File.Exists(p)) File.Copy(p, p + ".bak", true); } catch { }
            PetFileUtil.WriteAllTextAtomic(p, jo.ToString(Newtonsoft.Json.Formatting.Indented), "Plugins");
            return true;
        }
        catch (Exception e)
        {
            error = "写入 package.json 失败：" + e.Message;
            return false;
        }
    }
}

/// <summary>
/// Conservative text-level editor for cordis.patch.yml: preserves comment header and any
/// blocks it does not understand, and rewrites simple `- id: X` / `disabled: bool` overrides.
/// </summary>
public static class PatchDoc
{
    public class Document
    {
        public string Header = "";
        public Dictionary<string, bool> overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public string Opaque = "";

        public void Save(string path)
        {
            try { if (File.Exists(path)) File.Copy(path, path + ".bak", true); } catch { }
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(Header)) sb.Append(Header.TrimEnd('\n')).Append('\n');
            int n = 0;
            foreach (var kv in overrides)
            {
                sb.Append("- id: ").Append(kv.Key).Append('\n');
                sb.Append("  disabled: ").Append(kv.Value ? "true" : "false").Append('\n');
                n++;
            }
            if (!string.IsNullOrEmpty(Opaque)) sb.Append(Opaque.TrimEnd('\n')).Append('\n');
            if (n == 0 && string.IsNullOrEmpty(Opaque)) sb.Append("[]\n");
            PetFileUtil.WriteAllTextAtomic(path, sb.ToString(), "Plugins");
        }
    }

    public static string Parse(string path, out Document doc)
    {
        doc = new Document();
        try
        {
            if (!File.Exists(path)) return null;
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            var header = new StringBuilder();
            var opaque = new StringBuilder();
            bool seenEntry = false;
            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i].TrimEnd('\r');
                string trim = line.Trim();
                if (!seenEntry && (trim.StartsWith("#") || trim.Length == 0 || trim == "[]"))
                {
                    if (trim.StartsWith("#")) header.Append(line).Append('\n');
                    i++;
                    continue;
                }
                if (line.StartsWith("- ") || line.StartsWith("-id") || trim.StartsWith("- id"))
                {
                    seenEntry = true;
                    int start = i;
                    i++;
                    while (i < lines.Length && (lines[i].StartsWith(" ") || lines[i].StartsWith("\t") || lines[i].Trim().Length == 0))
                        i++;
                    var block = new List<string>();
                    for (int k = start; k < i; k++) block.Add(lines[k].TrimEnd('\r'));
                    // Only simple id + disabled blocks are managed; everything else is opaque.
                    if (block.Count >= 1 && Regex.IsMatch(block[0], @"^-\s+id:\s*[A-Za-z0-9_\-.@/]+$"))
                    {
                        string id = block[0].Substring(block[0].IndexOf(':') + 1).Trim();
                        bool simple = true, hasDisabled = false, disabled = false;
                        for (int k = 1; k < block.Count; k++)
                        {
                            string bt = block[k].Trim();
                            if (bt.Length == 0) continue;
                            if (bt.StartsWith("disabled:"))
                            {
                                string v = bt.Substring(9).Trim().Trim('"', '\'');
                                if (v == "true" || v == "false")
                                {
                                    hasDisabled = true;
                                    disabled = v == "true";
                                    continue;
                                }
                            }
                            simple = false;
                            break;
                        }
                        if (simple && hasDisabled)
                        {
                            doc.overrides[id] = disabled;
                            continue;
                        }
                    }
                    foreach (string b in block) opaque.Append(b).Append('\n');
                    continue;
                }
                // Any other unexpected content is preserved verbatim.
                opaque.Append(line).Append('\n');
                i++;
            }
            doc.Header = header.ToString();
            // Drop trailing blank lines from opaque.
            doc.Opaque = opaque.ToString().TrimEnd('\n');
            if (doc.Opaque == "[]") doc.Opaque = "";
            return null;
        }
        catch (Exception e)
        {
            doc = null;
            return "读取 cordis.patch.yml 失败：" + e.Message;
        }
    }
}
