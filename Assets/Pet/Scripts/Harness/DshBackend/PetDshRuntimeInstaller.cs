using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>Lifecycle of the on-demand DSH runtime installation.</summary>
public enum DshRuntimeInstallPhase
{
    NotInstalled,
    Downloading,
    Verifying,
    Extracting,
    Installed,
    Failed
}

/// <summary>
/// On-demand installer for the DSH (DeepSeek Harness) SDK runtime.
///
/// The player no longer ships the ~149 MB runtime executable. Instead, the first time the user
/// enables the DSH brain (or the runtime is otherwise missing), this component downloads the
/// pinned official PyPI wheel (deepseek-harness-runtime-bin 0.2.3a3, win_amd64, ~85 MB),
/// verifies its SHA-256, and extracts the runtime payload into
/// {persistentDataPath}/dsh-runtime. That directory is resolved by PetDshRuntime.ResolveDir()
/// and validated by a small installed.json marker so a failed/partial download never gets
/// mistaken for a working runtime.
///
/// Download / hashing / extraction all run off the Unity main thread (UnityWebRequest +
/// Task.Run), because the built player has a hang watchdog that treats a >2 s main-thread stall
/// as a hang. The UI polls Phase / Progress and listens to Installed / Failed for toasts.
/// </summary>
public class PetDshRuntimeInstaller : MonoBehaviour
{
    public const string RuntimeVersion = "0.2.3a3";

    // Immutable files.pythonhosted.org URL for the exact release (pinned + hash verified below).
    public const string WheelUrl =
        "https://files.pythonhosted.org/packages/43/ea/e05ed607d6a5691f316667dc8b146d483beb609b8190bc6b9bfc1182fc5a/deepseek_harness_runtime_bin-0.2.3a3-py3-none-win_amd64.whl";
    public const string WheelSha256 = "34808da45bcb777d6b2110ece225d074f0a0d8312a89e5740306ae4a2cfa9991";
    public const long WheelSizeBytes = 89288861L;

    private const string RuntimeEntryPrefix = "deepseek_harness_runtime/runtime/";
    private const string LicenseTag = ".dist-info/licenses/";
    private const float StallTimeoutSeconds = 45f;

    private static PetDshRuntimeInstaller instance;
    // Cached result of DiskInstalled(): the settings row and the config popup poll IsInstalled
    // every frame / every 0.15 s, which used to re-read and parse installed.json from disk each
    // time. Refreshed on Awake, on manual/auto EnsureInstalled when not yet installed, and after
    // a successful install. External changes are still picked up by EnsureInstalled.
    private bool installed;

    /// <summary>True after the lazy singleton has been created (safe to unsubscribe on destroy).</summary>
    public static bool hasInstance { get { return instance != null; } }

    /// <summary>Lazily creates the persistent installer service.</summary>
    public static PetDshRuntimeInstaller Instance
    {
        get
        {
            if (instance == null)
            {
                var go = new GameObject("PetDshRuntimeInstaller");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<PetDshRuntimeInstaller>();
            }
            return instance;
        }
    }

    public DshRuntimeInstallPhase Phase { get; private set; }
    public float Progress { get; private set; }
    public string Detail { get; private set; }
    public string Error { get; private set; }
    public bool IsBusy
    {
        get
        {
            return Phase == DshRuntimeInstallPhase.Downloading ||
                   Phase == DshRuntimeInstallPhase.Verifying ||
                   Phase == DshRuntimeInstallPhase.Extracting;
        }
    }
    public bool IsInstalled { get { return installed; } }

    public string InstallDir { get { return PetDshRuntime.InstalledDir; } }

    /// <summary>Raised on the main thread whenever Phase changes.</summary>
    public event Action Changed;
    /// <summary>Raised on the main thread after the runtime has been fully installed.</summary>
    public event Action Installed;
    /// <summary>Raised on the main thread with a user-readable message when installation fails.</summary>
    public event Action<string> Failed;

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }
        instance = this;
        DontDestroyOnLoad(gameObject);
        Detail = "";
        Error = "";
        installed = DiskInstalled();
        Phase = installed ? DshRuntimeInstallPhase.Installed : DshRuntimeInstallPhase.NotInstalled;
    }

    /// <summary>
    /// Start the one-time download/extract if the runtime is not installed yet.
    /// Automatic callers (manual = false) do not retry a failed attempt in a loop; the user can
    /// press the retry button (manual = true which bypasses the failure guard).
    /// </summary>
    public void EnsureInstalled(bool manual = false)
    {
        if (IsBusy) return;
        // EnsureInstalled is only called on explicit actions (open config / enable DSH / backend
        // init), so a disk check here is cheap and keeps external changes (manual delete or copy
        // of dsh-runtime) in sync; the per-frame IsInstalled poll stays fully cached.
        installed = DiskInstalled();
        if (installed)
        {
            if (Phase != DshRuntimeInstallPhase.Installed) SetPhase(DshRuntimeInstallPhase.Installed);
            return;
        }
        if (!manual && Phase == DshRuntimeInstallPhase.Failed) return;
        StartCoroutine(InstallRoutine());
    }

    /// <summary>Short one-line status for the settings card / popup row.</summary>
    public string StatusText()
    {
        switch (Phase)
        {
            case DshRuntimeInstallPhase.Downloading:
                return "下载中 " + Mathf.RoundToInt(Mathf.Clamp01(Progress) * 100f) + "%";
            case DshRuntimeInstallPhase.Verifying:
                return "校验文件中…";
            case DshRuntimeInstallPhase.Extracting:
                return "解压初始化中…";
            case DshRuntimeInstallPhase.Installed:
                return "已就绪 v" + RuntimeVersion;
            case DshRuntimeInstallPhase.Failed:
                return "下载失败";
            default:
                return "未安装 · 约 85 MB";
        }
    }

    private static bool DiskInstalled()
    {
        try
        {
            string dir = PetDshRuntime.InstalledDir;
            if (PetDshRuntime.FindRuntime(dir) == null) return false;
            string marker = Path.Combine(dir, "installed.json");
            if (!File.Exists(marker)) return false;
            var jo = JObject.Parse(File.ReadAllText(marker));
            return jo["version"] != null && jo["version"].ToString() == RuntimeVersion;
        }
        catch
        {
            return false;
        }
    }

    private void SetPhase(DshRuntimeInstallPhase phase, string detail = null)
    {
        Phase = phase;
        if (detail != null) Detail = detail;
        if (Changed != null) Changed();
    }

    private void FailWith(string message)
    {
        Error = message;
        Phase = DshRuntimeInstallPhase.Failed;
        Progress = 0f;
        Detail = "";
        Debug.LogWarning("[DshInstaller] " + message);
        if (Changed != null) Changed();
        if (Failed != null) Failed(message);
    }

    private IEnumerator InstallRoutine()
    {
        Error = "";
        Progress = 0f;
        Detail = "";
        string part = Path.Combine(Application.temporaryCachePath, "dsh-runtime-" + RuntimeVersion + ".whl.part");
        string tmpDir = Path.Combine(Application.persistentDataPath, "dsh-runtime.tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        bool success = false;

        // Every failure path leaves the coroutine via `yield break`; the finally below removes
        // the partial download and any half-extracted temp dir instead of expecting each branch
        // to remember the cleanup itself.
        try
        {
            try { Directory.CreateDirectory(Application.temporaryCachePath); } catch { }
            try { Directory.CreateDirectory(Application.persistentDataPath); } catch { }
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            try
            {
                foreach (var stale in Directory.GetDirectories(Application.persistentDataPath, "dsh-runtime.tmp-*"))
                {
                    try { Directory.Delete(stale, true); } catch { }
                }
            }
            catch { }
            Debug.Log("[DshInstaller] downloading runtime " + RuntimeVersion + " from " + WheelUrl);
            SetPhase(DshRuntimeInstallPhase.Downloading, "准备下载…");

            // ---- 1) download the wheel to a temp file (streamed, never fully in memory) -------------
            using (var req = UnityWebRequest.Get(WheelUrl))
            {
                req.downloadHandler = new DownloadHandlerFile(part);
                req.timeout = 0; // large file; stall detection below guards against a dead connection
                var op = req.SendWebRequest();
                float lastProgress = -1f;
                float lastChangeAt = Time.realtimeSinceStartup;
                while (!op.isDone)
                {
                    float p = req.downloadProgress;
                    if (p > lastProgress + 0.0005f || lastProgress < 0f)
                    {
                        lastProgress = p;
                        lastChangeAt = Time.realtimeSinceStartup;
                    }
                    Progress = Mathf.Clamp01(p);
                    double gotMb = req.downloadedBytes / 1048576.0;
                    Detail = string.Format("{0:F1} / {1:F1} MB", gotMb, WheelSizeBytes / 1048576.0);
                    if (Time.realtimeSinceStartup - lastChangeAt > StallTimeoutSeconds)
                    {
                        req.Abort();
                        Debug.LogWarning("[DshInstaller] download stalled; aborting");
                        FailWith("下载超时（长时间没有进度），请检查网络后重试");
                        yield break;
                    }
                    yield return null;
                }

                if (req.result != UnityWebRequest.Result.Success)
                {
                    string why = string.IsNullOrEmpty(req.error) ? ("HTTP " + req.responseCode) : req.error;
                    Debug.LogWarning("[DshInstaller] download failed: " + why);
                    FailWith("下载失败：" + why);
                    yield break;
                }
            }

            // ---- 2) verify size + SHA-256 off the main thread -------------------------------------
            SetPhase(DshRuntimeInstallPhase.Verifying, "校验文件…");
            string hash = null;
            string hashError = null;
            long fileSize = 0;
            try { fileSize = new FileInfo(part).Length; } catch { }
            var hashTask = Task.Run(() =>
            {
                try
                {
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(part))
                    {
                        var bytes = sha.ComputeHash(fs);
                        var sb = new StringBuilder(bytes.Length * 2);
                        foreach (byte b in bytes) sb.Append(b.ToString("x2"));
                        hash = sb.ToString();
                    }
                }
                catch (Exception e) { hashError = e.Message; }
            });
            while (!hashTask.IsCompleted) yield return null;
            if (hashError != null)
            {
                FailWith("校验下载文件失败：" + hashError);
                yield break;
            }
            if (fileSize != WheelSizeBytes || !string.Equals(hash, WheelSha256, StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning("[DshInstaller] hash/size mismatch: size=" + fileSize + " sha256=" + hash);
                FailWith("运行时文件校验失败，请重试下载");
                yield break;
            }

            // ---- 3) extract runtime payload + licenses off the main thread -------------------------
            SetPhase(DshRuntimeInstallPhase.Extracting, "解压初始化…");
            Exception extractError = null;
            var extractTask = Task.Run(() =>
            {
                try { ExtractWheel(part, tmpDir); }
                catch (Exception e) { extractError = e; }
            });
            while (!extractTask.IsCompleted) yield return null;
            if (extractError != null)
            {
                Debug.LogWarning("[DshInstaller] extract failed: " + extractError);
                FailWith("解压运行时失败：" + extractError.Message);
                yield break;
            }
            if (PetDshRuntime.FindRuntime(tmpDir) == null)
            {
                FailWith("解压后未找到运行时主程序");
                yield break;
            }

            // ---- 4) swap the new payload into place and write the version marker -------------------
            try
            {
                string target = InstallDir;
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(tmpDir, target);
                string runtimeExe = PetDshRuntime.FindRuntime(target);
                if (runtimeExe != null) PetDshRuntime.EnsureMediumIntegrity(runtimeExe);
                var marker = new JObject
                {
                    ["version"] = RuntimeVersion,
                    ["sha256"] = WheelSha256,
                    ["source"] = WheelUrl,
                    ["installedAt"] = DateTime.Now.ToString("o")
                };
                File.WriteAllText(Path.Combine(target, "installed.json"), marker.ToString(Formatting.Indented), new UTF8Encoding(false));
                success = true;
                installed = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[DshInstaller] install swap failed: " + e);
                FailWith("写入运行时失败：" + e.Message);
                yield break;
            }

            // The wheel cache is only needed during extraction; free the ~85 MB temp file.
            try { if (File.Exists(part)) File.Delete(part); } catch { }

            Progress = 1f;
            Detail = "";
            Phase = DshRuntimeInstallPhase.Installed;
            Debug.Log("[DshInstaller] runtime installed at " + InstallDir + " (v" + RuntimeVersion + ")");
            if (Changed != null) Changed();
            if (Installed != null) Installed();
        }
        finally
        {
            if (!success)
            {
                PetFileUtil.DeleteQuietly(part);
                PetFileUtil.DeleteQuietly(tmpDir);
            }
        }
    }

    /// <summary>
    /// Extracts only the runtime payload (deepseek_harness_runtime/runtime/*) and the license
    /// files from the wheel. Runs on a worker thread; uses only System.IO APIs.
    /// </summary>
    private static void ExtractWheel(string wheelPath, string tempDir)
    {
        string rootFull = Path.GetFullPath(tempDir);
        Directory.CreateDirectory(tempDir);
        using (var fs = new FileStream(wheelPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
        {
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith("/", StringComparison.Ordinal)) continue;
                string rel = null;
                if (name.StartsWith(RuntimeEntryPrefix, StringComparison.Ordinal))
                {
                    rel = name.Substring(RuntimeEntryPrefix.Length);
                }
                else
                {
                    int li = name.IndexOf(LicenseTag, StringComparison.Ordinal);
                    if (li >= 0) rel = "licenses/" + name.Substring(li + LicenseTag.Length);
                }
                if (string.IsNullOrEmpty(rel)) continue;

                string full = Path.GetFullPath(Path.Combine(tempDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                // Guard against zip-slip entries.
                if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                string parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(full, true);
            }
        }
    }
}
