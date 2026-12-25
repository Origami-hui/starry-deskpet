using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Owns the directory where the pet writes generated files (images / SVG / exported docs / ...).
/// Kept separate from memory/ so long-term memory stays a clean, single-purpose folder.
///
/// The model learns the location through <see cref="Hint"/>, which is appended to both the
/// local and the WeChat persona. Path references in existing data are rewritten by
/// <see cref="MigrateLegacy"/>; that routine is idempotent and safe to run on every launch.
/// </summary>
public static class PetOutputPaths
{
    public const string LegacyDirName = "memory";
    public const string DefaultDirName = "output";

    // Files that belong to the long-term-memory store (or its legacy leftovers) and must
    // never be moved into the output folder. Only memories.jsonl is actively used now.
    private static readonly string[] MemoryFiles =
    {
        "memories.jsonl", "MEMORY.md", "MEMORY.md.sig", ".memory.lock"
    };

    public static string DefaultDir
    {
        get { return Path.Combine(Application.persistentDataPath, DefaultDirName); }
    }

    /// <summary>Empty config value => default dir; relative paths resolve under persistentDataPath.</summary>
    public static string ResolveDir(PetConfig cfg)
    {
        string custom = cfg != null ? cfg.outputDir : "";
        if (string.IsNullOrWhiteSpace(custom)) return DefaultDir;
        custom = custom.Trim();
        if (!Path.IsPathRooted(custom))
            custom = Path.Combine(Application.persistentDataPath, custom);
        try { return Path.GetFullPath(custom); }
        catch { return DefaultDir; }
    }

    public static void Ensure(string dir)
    {
        try { if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir); }
        catch (Exception e) { Debug.LogWarning("[Output] cannot create " + dir + ": " + e.Message); }
    }

    /// <summary>Persona hint telling the model where to save generated files.</summary>
    public static string Hint(PetConfig cfg)
    {
        string dir = ResolveDir(cfg);
        Ensure(dir);
        return "\n\n【文件产出目录】你生成或保存的文件（图片、SVG、文档、导出数据等）统一写到 " + dir +
               "；在回复里引用时用该目录下的完整路径。memory 目录只保存长期记忆，不要把产出文件写进去。";
    }

    /// <summary>
    /// Move generated files out of memory/ into the configured output dir and rewrite all path
    /// references (chats.json and memories.jsonl, the single memory file). Idempotent.
    /// Returns the number of files moved.
    /// </summary>
    public static int MigrateLegacy(PetConfig cfg)
    {
        string legacy = Path.Combine(Application.persistentDataPath, LegacyDirName);
        string target = ResolveDir(cfg);
        if (!Directory.Exists(legacy) ||
            string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase))
            return 0;

        var moved = new List<string>();
        try
        {
            foreach (string file in Directory.GetFiles(legacy))
            {
                string name = Path.GetFileName(file);
                if (Array.IndexOf(MemoryFiles, name) >= 0) continue;
                Ensure(target);
                string dest = Path.Combine(target, name);
                if (string.Equals(file, dest, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(file, dest);
                    moved.Add(name);
                }
                catch (Exception e) { Debug.LogWarning("[Output] move " + name + ": " + e.Message); }
            }
        }
        catch (Exception e) { Debug.LogWarning("[Output] scan memory dir: " + e.Message); }
        if (moved.Count == 0) return 0;

        string relativeTarget = string.Equals(target, DefaultDir, StringComparison.OrdinalIgnoreCase)
            ? DefaultDirName : target.Replace('\\', '/');

        foreach (string name in moved)
        {
            Rewrite(ChatStore.FilePath, legacy, name, target, relativeTarget);
            Rewrite(Path.Combine(legacy, "memories.jsonl"), legacy, name, target, relativeTarget);
        }

        Debug.Log("[Output] migrated " + moved.Count + " generated file(s) from memory/ to " + target);
        return moved.Count;
    }

    private static void Rewrite(string path, string legacyDir, string name, string targetDir, string relativeTarget)
    {
        if (!File.Exists(path)) return;
        try
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            string next = ReplacePath(text, legacyDir, name, targetDir, relativeTarget);
            if (!string.Equals(text, next, StringComparison.Ordinal)) WriteTextPreserveBom(path, next);
        }
        catch (Exception e) { Debug.LogWarning("[Output] rewrite " + path + ": " + e.Message); }
    }

    private static string ReplacePath(string text, string legacyDir, string name, string targetDir, string relativeTarget)
    {
        text = text.Replace(legacyDir.Replace('\\', '/') + "/" + name, targetDir.Replace('\\', '/') + "/" + name);
        text = text.Replace(legacyDir.TrimEnd('\\') + "\\" + name, targetDir.TrimEnd('\\') + "\\" + name);
        text = text.Replace(LegacyDirName + "/" + name, relativeTarget + "/" + name);
        text = text.Replace(LegacyDirName + "\\" + name, relativeTarget.Replace('/', '\\') + "\\" + name);
        return text;
    }

    private static void WriteTextPreserveBom(string path, string text)
    {
        byte[] bom = new byte[0];
        try
        {
            byte[] old = File.ReadAllBytes(path);
            if (old.Length >= 3 && old[0] == 0xEF && old[1] == 0xBB && old[2] == 0xBF)
                bom = new byte[] { 0xEF, 0xBB, 0xBF };
        }
        catch { }
        byte[] payload = new UTF8Encoding(false).GetBytes(text);
        byte[] all = new byte[bom.Length + payload.Length];
        Array.Copy(bom, 0, all, 0, bom.Length);
        Array.Copy(payload, 0, all, bom.Length, payload.Length);
        File.WriteAllBytes(path, all);
    }


    // ---- folder changes (background migration) ---------------------------------

    public struct DirMigrationResult
    {
        public int moved;
        public int skipped;
        public int failed;
        public string error;
    }

    /// <summary>True when one path equals the other or one is nested inside the other.</summary>
    public static bool PathsOverlap(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        string na, nb;
        try
        {
            na = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            nb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch { return false; }
        if (string.Equals(na, nb, StringComparison.OrdinalIgnoreCase)) return true;
        string sep = Path.DirectorySeparatorChar.ToString();
        return na.StartsWith(nb + sep, StringComparison.OrdinalIgnoreCase) ||
               nb.StartsWith(na + sep, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Refuses to bulk-move well-known personal/system folders: the output folder is chosen
    /// freely, and moving an entire Desktop / Documents / drive root would destroy unrelated data.
    /// </summary>
    public static bool IsSafeMigrationSource(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string d;
        try { d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return false; }

        string root = Path.GetPathRoot(d);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(d, root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase)) return false;

        string persistent = Path.GetFullPath(Application.persistentDataPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(d, persistent, StringComparison.OrdinalIgnoreCase)) return false;

        var specials = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        foreach (string s in specials)
        {
            if (string.IsNullOrEmpty(s)) continue;
            string ns = Path.GetFullPath(s).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(d, ns, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// Moves every generated file under <paramref name="fromDir"/> into
    /// <paramref name="toDir"/>, preserving relative paths. Runs on a worker thread: pure
    /// file I/O, no Unity API / UI. Existing destination files are skipped, never overwritten.
    /// </summary>
    public static DirMigrationResult MoveDirectoryFiles(string fromDir, string toDir)
    {
        var r = new DirMigrationResult();
        try
        {
            if (string.IsNullOrWhiteSpace(fromDir) || string.IsNullOrWhiteSpace(toDir))
            {
                r.error = "目录为空";
                return r;
            }
            string from = Path.GetFullPath(fromDir);
            string to = Path.GetFullPath(toDir);
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return r;
            if (PathsOverlap(from, to))
            {
                r.error = "新旧目录不能相互包含";
                return r;
            }
            // Caller (settings panel) checks IsSafeMigrationSource on the main thread first;
            // this worker stays pure file I/O and never touches Unity APIs.
            if (!Directory.Exists(from)) return r;
            Ensure(to);

            string prefix = from.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string src in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = src.Substring(prefix.Length);
                string dst = Path.Combine(to, rel);
                if (File.Exists(dst)) { r.skipped++; continue; }
                try
                {
                    string parent = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    try { File.Move(src, dst); }
                    catch (IOException)
                    {
                        File.Copy(src, dst, false);
                        File.Delete(src);
                    }
                    r.moved++;
                }
                catch
                {
                    r.failed++;
                }
            }

            // Drop subfolders emptied by the move; keep the original root folder itself.
            try
            {
                var dirs = new List<string>(Directory.GetDirectories(from, "*", SearchOption.AllDirectories));
                dirs.Sort((x, y) => y.Length.CompareTo(x.Length));
                foreach (string d in dirs)
                {
                    try
                    {
                        if (Directory.GetFiles(d).Length == 0 && Directory.GetDirectories(d).Length == 0)
                            Directory.Delete(d, false);
                    }
                    catch { }
                }
            }
            catch { }
        }
        catch (Exception e)
        {
            r.error = e.Message;
        }
        return r;
    }
}
