using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

/// <summary>
/// Owns the hidden DSH SDK runtime subprocess: locate the runtime exe (downloaded on demand into
/// persistentDataPath/dsh-runtime, or a legacy bundled copy), pass credentials only via
/// environment variables, start with no window, supervise, and guarantee clean shutdown with no
/// orphan process. If the exe is missing, availability is false so the registry degrades to Local.
/// Launch contract (verified from python/sdk-runtime/README.md): the shipped exe is
/// deepseek-harness-sdk-runtime-windows-x64[.exe]; it requires a non-empty DSH_HOME and reads
/// DEEPSEEK_API_KEY from the environment. We drive it with `--profile sdk`.
/// </summary>
public class PetDshRuntime : IDisposable
{
    private Process process;
    private Stream stdin;
    private Stream stdout;
    private string exePath;
    private bool started;
    private IntPtr runtimeJob = IntPtr.Zero;
    private string pidFile;

    public bool IsRunning { get { return started && process != null && !process.HasExited; } }
    public Stream Stdin { get { return stdin; } }
    public Stream Stdout { get { return stdout; } }

    /// <summary>Where PetDshRuntimeInstaller unpacks the downloaded runtime.</summary>
    public static string InstalledDir
    {
        get { return Path.Combine(Application.persistentDataPath, "dsh-runtime"); }
    }

    /// <summary>
    /// Private temp root handed to every DSH runtime through TEMP/TMP. The DSH Windows sandbox
    /// runs the runtime at Low integrity and relies on a Low mandatory label on its temp root;
    /// when a session teardown revokes that grant it clears the label from the root, after which
    /// a Low-IL runtime can no longer mkdtemp in the shared %TEMP% and every child-process tool
    /// dies with EPERM. persistentDataPath lives under LocalLow, whose Low label is inherited,
    /// so this folder stays writable even after DSH drops its own explicit label.
    /// </summary>
    public static string EnsureTempDir()
    {
        try
        {
            string dir = Path.Combine(Application.persistentDataPath, "dsh-tmp");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] cannot create temp dir: " + e.Message);
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetNamedSecurityInfoW(string pObjectName, int objectType, int securityInfo,
        IntPtr psidOwner, IntPtr psidGroup, IntPtr pDacl, IntPtr pSacl);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSidToSidW(string stringSid, out IntPtr pSid);

    // ConvertStringSidToSidW allocates with LocalAlloc; LocalFree is exported by kernel32,
    // NOT advapi32. Declaring it against advapi32 threw EntryPointNotFoundException in the
    // finally block and aborted the whole WeChat sidecar startup.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int SE_FILE_OBJECT = 1;
    private const int SACL_SECURITY_INFORMATION = 0x00000008;

    /// <summary>
    /// Windows launches a process at the integrity level of its EXE file's mandatory label.
    /// Application.persistentDataPath lives under AppData\LocalLow, whose files inherit
    /// "Low Mandatory Level" (S-1-16-4096), so the downloaded DSH runtime EXE always starts
    /// Low even though the pet process itself is Medium (S-1-16-8192). Low integrity cannot
    /// write to Desktop, user Temp or $Recycle.Bin, so tool calls that clean caches or empty
    /// the recycle bin fail with access denied even under danger-full-access (that preset
    /// only lifts the DSH file sandbox, not Windows Mandatory Integrity Control).
    /// Reset the EXE's mandatory label to Medium before launch; idempotent and cheap.
    /// </summary>
    public static void EnsureMediumIntegrity(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        IntPtr sid;
        if (!ConvertStringSidToSidW("S-1-16-8192", out sid)) return;
        try
        {
            int rc = SetNamedSecurityInfoW(path, SE_FILE_OBJECT, SACL_SECURITY_INFORMATION,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sid);
            if (rc != 0)
                Debug.LogWarning("[DshRuntime] Medium integrity label failed for " +
                                 Path.GetFileName(path) + " err=" + rc);
            else
                Debug.Log("[DshRuntime] Medium integrity label set on " + Path.GetFileName(path));
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] Medium integrity label failed: " + e.Message);
        }
        finally
        {
            // Never let a cleanup failure escape into the caller's process-start path.
            try { LocalFree(sid); } catch { }
        }
    }

    /// <summary>Point a DSH child process's temp variables at the pet-managed Low-labeled folder.</summary>
    public static void ApplyTempEnv(ProcessStartInfo psi)
    {
        if (psi == null) return;
        string dir = EnsureTempDir();
        if (string.IsNullOrEmpty(dir)) return;
        psi.EnvironmentVariables["TEMP"] = dir;
        psi.EnvironmentVariables["TMP"] = dir;
    }

    /// <summary>
    /// Resolve the runtime directory: explicit config override first, then the on-demand
    /// downloaded copy, then a legacy StreamingAssets/dsh-runtime (dev builds or old packages).
    /// Returns the download target when nothing exists yet, so callers can log a useful path.
    /// </summary>
    public static string ResolveDir(string configured)
    {
        string installed = InstalledDir;
        string bundled = Path.Combine(Application.streamingAssetsPath, "dsh-runtime");
        if (!string.IsNullOrEmpty(configured) && FindRuntime(configured) != null) return configured;
        if (FindRuntime(installed) != null) return installed;
        if (FindRuntime(bundled) != null) return bundled;
        return string.IsNullOrEmpty(configured) ? installed : configured;
    }

    /// <summary>Locate the runtime exe. Returns null if not shipped/downloaded (=> graceful degrade).</summary>
    public static string FindRuntime(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
        string[] candidates =
        {
            "deepseek-harness-sdk-runtime-win-x64.exe",   // published wheel (0.2.3a3)
            "deepseek-harness-sdk-runtime-windows-x64.exe",
            "deepseek-harness-sdk-runtime-win-x64",
            "deepseek-harness-sdk-runtime-windows-x64",
            "dsh.exe",
            "dsh"
        };
        foreach (var name in candidates)
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        // Also check one level down (wheel layout: runtime/<platform>/).
        foreach (var sub in Directory.GetDirectories(dir))
        {
            foreach (var name in candidates)
            {
                string p = Path.Combine(sub, name);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    /// <summary>Environment variable carrying the third-party DSH provider's key into the runtime
    /// (never written into the profile patch / disk, same policy as DEEPSEEK_API_KEY).</summary>
    public const string DshProviderKeyEnv = "STARRY_DSH_API_KEY";

    /// <summary>DeepSeek keeps the runtime's built-in official adapter.</summary>
    public static bool IsOfficialProvider(string providerId)
    {
        return string.IsNullOrEmpty(providerId) || providerId == "deepseek";
    }

    /// <summary>Provider id sent in initialize.params.provider. Third-party presets are exposed
    /// through hand-declared llm-pi-ai routes named starry-&lt;preset&gt;.</summary>
    public static string ProviderRouteId(string providerId)
    {
        if (IsOfficialProvider(providerId)) return "deepseek-official";
        string id = (providerId ?? "custom").Trim().ToLowerInvariant();
        if (!LlmProviderConfig.IsKnown(id) || id == "deepseek") id = "custom";
        return "starry-" + id;
    }

    public bool Start(string dir, string homeDir, string apiKey, string permissionMode,
                      string personaPrompt = null, string toolsJson = null, string pythonOverride = null,
                      string skillsRoot = null, List<string> excludedSkills = null,
                      string providerId = "deepseek", string providerBaseUrl = null, string providerModel = null)
    {
        exePath = FindRuntime(dir);
        if (exePath == null)
        {
            Debug.LogWarning("[DshRuntime] runtime exe not found in '" + dir + "'; DSH backend unavailable.");
            return false;
        }
        // Self-heal existing installs copied under LocalLow: without this the runtime starts
        // Low integrity and its tools cannot touch Desktop / Temp / $Recycle.Bin.
        EnsureMediumIntegrity(exePath);
        if (!Directory.Exists(homeDir))
        {
            try { Directory.CreateDirectory(homeDir); }
            catch (Exception e) { Debug.LogWarning("[DshRuntime] cannot create DSH_HOME: " + e.Message); return false; }
        }

        // The persona can only reach the runtime through a profile patch overlay: `initialize`
        // has no system-prompt field (params are cwd/provider/model/approvalRequests), and the
        // runtime ships its own prefix "You are a coding agent powered by the {{model}} model."
        // Left alone, the pet answers "告诉我你的设定" by dumping env vars and config tables.
        string patchPath = WritePersonaPatch(homeDir, personaPrompt);
        // Same as the WeChat sidecar: pin the profile's sandbox policy in config, not only via
        // DSH_PERMISSION_MODE. Otherwise a resumed session falls back to workspace-write and
        // tool commands are confined to dsh-home (Temp writes / cache cleanup fail with access
        // denied even though the session log says danger-full-access).
        string permissionPatchPath = WritePermissionPatch(homeDir, permissionMode);

        // MCP tool bridge: mount a tiny stdio MCP server so the DSH agent can call set_emotion /
        // play_motion via function calling. Fully optional - if no Python interpreter is found
        // the DSH side simply has no extra tools (Local backend still has its own function calling).
        string mcpPatchPath = WriteMcpPatch(homeDir, toolsJson, pythonOverride);
        // Skills (SKILL.md folders): mount the user skill root into the runtime's skill-filesystem
        // plugin and sync the pet-side disabled list into tool-skill.excludedSkills.
        string skillsPatchPath = WriteSkillsPatch(homeDir, skillsRoot, excludedSkills);

        // Third-party provider route (llm-pi-ai). DeepSeek keeps the official adapter and needs
        // no patch; any other preset is registered as an OpenAI-compatible route here. The API
        // key travels via DshProviderKeyEnv, not the patch file.
        string llmPatchPath = null;
        if (!IsOfficialProvider(providerId))
        {
            llmPatchPath = WriteLlmPatch(homeDir, providerId, providerBaseUrl, providerModel);
            if (string.IsNullOrEmpty(llmPatchPath))
            {
                Debug.LogWarning("[DshRuntime] DSH provider '" + providerId + "' needs an endpoint and model; refusing to start.");
                return false;
            }
        }

        // --patch is repeatable; pass persona, permission, tool, skill and model-route patches together.
        string patches = "";
        if (!string.IsNullOrEmpty(patchPath)) patches += " --patch \"" + patchPath + "\"";
        if (!string.IsNullOrEmpty(permissionPatchPath)) patches += " --patch \"" + permissionPatchPath + "\"";
        if (!string.IsNullOrEmpty(mcpPatchPath)) patches += " --patch \"" + mcpPatchPath + "\"";
        if (!string.IsNullOrEmpty(skillsPatchPath)) patches += " --patch \"" + skillsPatchPath + "\"";
        if (!string.IsNullOrEmpty(llmPatchPath)) patches += " --patch \"" + llmPatchPath + "\"";

        pidFile = Path.Combine(homeDir, "dsh-sdk.pid");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--profile sdk" + patches,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = homeDir
            };
            psi.EnvironmentVariables["DSH_HOME"] = homeDir;
            psi.EnvironmentVariables["DEEPSEEK_API_KEY"] = apiKey ?? "";
            if (!string.IsNullOrEmpty(llmPatchPath))
            {
                // The pi-ai route always declares apiKeyEnv, so a keyless local gateway gets a
                // placeholder (most ignore Authorization) instead of "No API key for provider".
                psi.EnvironmentVariables[DshProviderKeyEnv] =
                    string.IsNullOrWhiteSpace(apiKey) ? "not-required" : apiKey;
            }
            // Full access + no approval (拍板 D8/D9). Permission preset also applied on resume.
            psi.EnvironmentVariables["DSH_PERMISSION_MODE"] = string.IsNullOrEmpty(permissionMode)
                ? "danger-full-access" : permissionMode;
            ApplyTempEnv(psi);

            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data) && !ContainsKey(e.Data))
                    Debug.Log("[DSH] " + e.Data);
            };
            process.Exited += (s, e) => { started = false; };
            PetProcessJob.ReapStalePid(pidFile);
            bool ok = process.Start();
            if (!ok) return false;
            runtimeJob = PetProcessJob.Attach(process);
            PetProcessJob.WritePidFile(pidFile, process);

            stdin = process.StandardInput.BaseStream;
            stdout = process.StandardOutput.BaseStream;
            process.BeginErrorReadLine();
            started = true;
            Debug.Log("[DshRuntime] started: " + Path.GetFileName(exePath) + " pid=" + process.Id);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] start failed: " + e.Message);
            Cleanup();
            return false;
        }
    }

    private static bool ContainsKey(string s)
    {
        return s != null && (s.IndexOf("sk-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             s.IndexOf("api_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             s.IndexOf("apikey", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>
    /// Generates a profile patch that registers a non-DeepSeek provider as a hand-declared
    /// llm-pi-ai route (OpenAI-compatible Chat Completions) so the pet's DSH brain can run on
    /// OpenAI / 豆包 / 千问 / any custom gateway. The key itself is NOT written here: the route
    /// references DshProviderKeyEnv, which Start() passes via the process environment.
    /// Returns null for DeepSeek (official adapter) or an incomplete route.
    /// </summary>
    internal static string WriteLlmPatch(string homeDir, string providerId, string baseUrl, string model)
    {
        if (IsOfficialProvider(providerId)) return null;
        try
        {
            string id = (providerId ?? "").Trim().ToLowerInvariant();
            if (!LlmProviderConfig.IsKnown(id) || id == "deepseek") id = "custom";
            string defUrl, defModel;
            LlmProviderConfig.Defaults(id, out defUrl, out defModel);
            string url = string.IsNullOrWhiteSpace(baseUrl) ? defUrl : baseUrl.Trim().TrimEnd('/');
            string mdl = string.IsNullOrWhiteSpace(model) ? defModel : model.Trim();
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(mdl))
            {
                Debug.LogWarning("[DshRuntime] DSH provider '" + id + "' needs both baseUrl and model.");
                return null;
            }
            string path = Path.Combine(homeDir, "starry-llm.patch.yml");
            string route = ProviderRouteId(id);
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
            sb.AppendLine("# Third-party model route for the DSH brain (llm-pi-ai, OpenAI Chat Completions).");
            sb.AppendLine("# The API key is passed via the STARRY_DSH_API_KEY process environment variable.");
            sb.AppendLine("- id: llm-pi-ai");
            sb.AppendLine("  config:");
            sb.AppendLine("    providers:");
            sb.Append("      ").Append(route).AppendLine(":");
            sb.Append("        displayName: ").AppendLine(YamlQuote(LlmProviderConfig.DisplayName(id)));
            sb.Append("        apiKeyEnv: ").AppendLine(DshProviderKeyEnv);
            sb.AppendLine("        api: openai-completions");
            sb.Append("        baseURL: ").AppendLine(YamlQuote(url));
            sb.AppendLine("        defaultInput: [text, image]");
            sb.AppendLine("        models:");
            sb.Append("          - id: ").AppendLine(YamlQuote(mdl));
            sb.Append("            name: ").AppendLine(YamlQuote(mdl));
            // Conservative budgets: a 128k window leaves room for compaction (headroom defaults
            // to 64k); 4k completion tokens keeps requests acceptable across vendors.
            sb.AppendLine("            contextWindow: 128000");
            sb.AppendLine("            maxTokens: 4096");
            File.WriteAllText(path, sb.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
            Debug.Log("[DshRuntime] third-party LLM route written: " + route + " -> " + url + " model=" + mdl);
            return path;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] LLM route patch skipped: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Writes the per-launch profile patch that carries the pet's persona into the DSH runtime.
    /// The patch is regenerated on every start (and therefore on every 保存设置), so editing it
    /// by hand is pointless. Returns null when there is no persona to apply.
    /// </summary>
    internal static string WritePersonaPatch(string homeDir, string persona)
    {
        if (string.IsNullOrEmpty(persona) || persona.Trim().Length == 0) return null;
        try
        {
            string path = Path.Combine(homeDir, "starry-persona.patch.yml");
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Starry Desk Pet on every launch — manual edits are overwritten.");
            sb.AppendLine("# Baseline profile says \"You are a coding agent powered by the {{model}} model.\",");
            sb.AppendLine("# which is why the pet sounded like a CLI tool. personaPrefix is the one supported");
            sb.AppendLine("# hook for replacing that sentence with the user's 性格设定 (systemPrompt).");
            sb.AppendLine("- id: system-prompt");
            sb.AppendLine("  config:");
            sb.Append("    personaPrefix: ").AppendLine(YamlQuote(persona.Trim()));
            // No BOM: the Cordis entry-list YAML parser chokes on one.
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }
        catch (Exception e)
        {
            // A missing persona is cosmetic; the backend must still boot.
            Debug.LogWarning("[DshRuntime] persona patch skipped: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Pins the sandbox policy and approval policy in the profile config layer, mirroring
    /// PetWeChatHost.WritePermissionPatch. The runtime env DSH_PERMISSION_MODE alone leaves
    /// the sandbox-policy plugin free to default back to workspace-write on resume, which
    /// confines spawned shells to dsh-home (can't write Temp or clean caches). Regenerated
    /// every launch like the other patches.
    /// </summary>
    internal static string WritePermissionPatch(string homeDir, string permissionMode)
    {
        try
        {
            string mode = string.IsNullOrWhiteSpace(permissionMode) ? "danger-full-access" : permissionMode.Trim();
            string path = Path.Combine(homeDir, "starry-permission.patch.yml");
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
            sb.AppendLine("- id: sandbox-policy");
            sb.AppendLine("  config:");
            sb.Append("    mode: ").AppendLine(mode);
            sb.AppendLine("    workspaceRoot: !!js process.cwd()");
            sb.AppendLine("- id: approval");
            sb.AppendLine("  config:");
            sb.AppendLine("    policy: never");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] permission patch skipped: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Generate the MCP patch that mounts pet_mcp_server.py as a stdio tool server for the DSH
    /// agent. Writes the tool catalog to DSH_HOME and quotes all paths. Returns null (no tools)
    /// when there is no Python interpreter or script - DSH degrades gracefully to no extra tools.
    /// </summary>
    private static string WriteMcpPatch(string homeDir, string toolsJson, string pythonOverride)
    {
        if (string.IsNullOrEmpty(toolsJson)) return null;

        string python = FindPython(pythonOverride);
        if (string.IsNullOrEmpty(python))
        {
            Debug.LogWarning("[DshRuntime] no Python found; DSH MCP tools not mounted (Local function calling still active).");
            return null;
        }

        string script = Path.Combine(Application.streamingAssetsPath, "pet-tools", "pet_mcp_server.py");
        if (!File.Exists(script))
        {
            Debug.LogWarning("[DshRuntime] pet_mcp_server.py missing at '" + script + "'; MCP tools not mounted.");
            return null;
        }

        try
        {
            // Tool catalog consumed by the MCP server's tools/list.
            string catalogPath = Path.Combine(homeDir, "pet-tools.json");
            File.WriteAllText(catalogPath, toolsJson, new UTF8Encoding(false));

            string patchPath = Path.Combine(homeDir, "starry-mcp.patch.yml");
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Starry Desk Pet on every launch - mounts the pet tool MCP server.");
            sb.AppendLine("- id: mcp-manager");
            sb.AppendLine("  config:");
            sb.AppendLine("    servers:");
            sb.AppendLine("      starry:");
            sb.AppendLine("        transport: stdio");
            sb.Append("        command: ").AppendLine(YamlQuote(NormalizePath(python)));
            sb.Append("        args:").AppendLine();
            sb.Append("          - ").AppendLine(YamlQuote(NormalizePath(script)));
            sb.Append("          - ").AppendLine(YamlQuote(NormalizePath(catalogPath)));
            // argv[2]: the single authoritative memory file (memories.jsonl).
            sb.Append("          - ").AppendLine(YamlQuote(NormalizePath(PetMemoryStore.FilePath)));
            // argv[3]: the user skill root (save_skill writes <root>/<name>/SKILL.md there).
            sb.Append("          - ").AppendLine(YamlQuote(NormalizePath(PetSkillStore.RootDir)));
            sb.AppendLine("        enabled: true");
            sb.AppendLine("        toolLoading: eager");
            File.WriteAllText(patchPath, sb.ToString(), new UTF8Encoding(false));
            Debug.Log("[DshRuntime] MCP tools patch written (python=" + python + ").");
            return patchPath;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] MCP patch skipped: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Skills patch: skill-filesystem.customSkillDirs is a whole-list replacement in a profile
    /// patch, so the sdk profile's built-in !!js expression (which resolves the preset's bundled
    /// skills) MUST be repeated verbatim. Appends the pet's skill root (and the bundled read-only
    /// skills root when it exists). When any skills are disabled, tool-skill.excludedSkills gets
    /// the list so DSH hides them too. Returns null when skills are disabled/empty.
    /// </summary>
    internal static string WriteSkillsPatch(string homeDir, string skillsRoot, List<string> excludedSkills)
    {
        if (string.IsNullOrEmpty(skillsRoot)) return null;
        try
        {
            string path = Path.Combine(homeDir, "starry-skills.patch.yml");
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Starry Desk Pet on every launch - manual edits are overwritten.");
            sb.AppendLine("- id: skill-filesystem");
            sb.AppendLine("  config:");
            sb.AppendLine("    customSkillDirs:");
            sb.AppendLine("      - !!js process.getBuiltinModule('node:path').join(process.getBuiltinModule('node:path').dirname(process.getBuiltinModule('node:module').createRequire(baseUrl).resolve('@deepseek-ai/dsh-agent-preset/package.json')), 'skills')");
            sb.Append("      - ").AppendLine(YamlQuote(NormalizePath(skillsRoot)));
            string bundled = PetSkillStore.BundledRootDir;
            if (!string.IsNullOrEmpty(bundled) && Directory.Exists(bundled) &&
                !string.Equals(NormalizePath(bundled), NormalizePath(skillsRoot), StringComparison.OrdinalIgnoreCase))
                sb.Append("      - ").AppendLine(YamlQuote(NormalizePath(bundled)));
            if (excludedSkills != null && excludedSkills.Count > 0)
            {
                sb.AppendLine("- id: tool-skill");
                sb.AppendLine("  config:");
                sb.AppendLine("    excludedSkills:");
                foreach (string name in excludedSkills)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    sb.Append("      - ").AppendLine(YamlQuote(name.Trim()));
                }
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] skills patch skipped: " + e.Message);
            return null;
        }
    }

    /// <summary>Forward slashes avoid YAML/Windows escaping surprises in the profile parser.</summary>
    private static string NormalizePath(string p)
    {
        return (p ?? "").Replace('\\', '/');
    }

    /// <summary>
    /// Find a usable Python interpreter. Order: explicit config override (set via env by the
    /// settings panel), `py` launcher, PATH `python`, common WorkBuddy/system locations.
    /// Returns an absolute path or null when none is available.
    /// </summary>
    private static string FindPython(string overridePath)
    {
        // Explicit override from settings (harness.pythonPath).
        if (!string.IsNullOrEmpty(overridePath) && File.Exists(overridePath)) return overridePath;

        // py launcher (Windows) - `py -3` resolves to any installed Python.
        try
        {
            var py = new ProcessStartInfo("py", "-3 -c \"import sys;print(sys.executable)\"")
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true
            };
            using (var p = Process.Start(py))
            {
                // ReadToEnd() has no timeout: a `py` App Execution Alias that opens the
                // Store (or a stalled Python) used to freeze the Unity main thread here,
                // making the 3s WaitForExit below unreachable.
                PetCrashLogger.Mark("DSH_FIND_PYTHON");
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(3000))
                {
                    try { p.Kill(); } catch { }
                    PetCrashLogger.Mark("IDLE");
                    return null;
                }
                string outp = "";
                try { outp = read.Wait(500) ? read.Result.Trim() : ""; } catch { }
                PetCrashLogger.Mark("IDLE");
                if (p.ExitCode == 0 && File.Exists(outp)) return outp;
            }
        }
        catch { }

        // python on PATH.
        foreach (var name in new[] { "python.exe", "python3.exe", "python" })
        {
            string found = FindOnPath(name);
            if (!string.IsNullOrEmpty(found)) return found;
        }
        return null;
    }

    private static string FindOnPath(string name)
    {
        try
        {
            string path = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(path)) return null;
            foreach (var dir in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string full = Path.Combine(dir.Trim(), name);
                if (File.Exists(full)) return full;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Quotes arbitrary user text as a YAML double-quoted scalar. Newlines become \n escapes so a
    /// multi-line persona stays one scalar; quotes/backslashes are escaped, control chars dropped.
    /// </summary>
    private static string YamlQuote(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': break;
                case '\t': sb.Append("\\t"); break;
                default:
                    sb.Append(c < 0x20 ? ' ' : c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Graceful shutdown: the bridge sends `shutdown` first; this waits then force-kills.</summary>
    public void Shutdown(Action sendShutdownFrame)
    {
        if (process == null) return;
        try
        {
            if (IsRunning && sendShutdownFrame != null) sendShutdownFrame();
            if (IsRunning && !process.WaitForExit(2500))
            {
                process.Kill();
                process.WaitForExit(2000);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DshRuntime] shutdown: " + e.Message);
            try { if (process != null && !process.HasExited) process.Kill(); } catch { }
        }
        started = false;
        Cleanup();
    }

    private void Cleanup()
    {
        try { stdin?.Close(); } catch { }
        try { stdout?.Close(); } catch { }
        stdin = null; stdout = null;
        PetProcessJob.Close(ref runtimeJob);
        PetProcessJob.DeletePidFile(pidFile);
        process = null;
    }

    public void Dispose() { Shutdown(null); }
}
