using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// File-backed store for the pet's skills. Default root: persistentDataPath/skills
/// (C:\Users\...\AppData\LocalLow\DefaultCompany\Starry Desk Pet\skills), overridable in
/// config.skills.rootDir. Bundled read-only skills live in StreamingAssets/skills.
/// One skill = one folder containing SKILL.md (DSH-compatible format), scanned one level deep.
/// </summary>
public static class PetSkillStore
{
    public const int MaxBodyChars = 32000;
    public const int MaxDescriptionChars = 500;
    public static readonly Regex NamePattern = new Regex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled);

    private static string configuredRoot;
    private static bool configured;

    /// <summary>Raised after the store changed from code (create/update/toggle/delete/import/path).</summary>
    public static event Action Changed;

    public static void Configure(PetConfig cfg)
    {
        configuredRoot = cfg != null && cfg.skills != null ? (cfg.skills.rootDir ?? "").Trim() : "";
        configured = true;
    }

    public static string DefaultRootDir
    {
        get { return Path.Combine(Application.persistentDataPath, "skills"); }
    }

    public static string BundledRootDir
    {
        get { return Path.Combine(Application.streamingAssetsPath, "skills"); }
    }

    /// <summary>Active skill root. Empty/whitespace config => persistentDataPath/skills.</summary>
    public static string RootDir
    {
        get
        {
            string custom = configured ? configuredRoot : (PetConfig.Load().skills.rootDir ?? "").Trim();
            if (string.IsNullOrEmpty(custom)) return DefaultRootDir;
            try
            {
                if (File.Exists(custom)) return DefaultRootDir; // points at a file: fall back
            }
            catch { }
            return custom;
        }
    }

    public static bool IsCustomRoot
    {
        get
        {
            return !string.Equals(Path.GetFullPath(RootDir).TrimEnd('\\', '/'),
                Path.GetFullPath(DefaultRootDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static int MaxBody
    {
        get
        {
            var cfg = PetConfig.Load();
            int v = cfg.skills != null ? cfg.skills.maxBodyChars : 8000;
            return Mathf.Clamp(v <= 0 ? 8000 : v, 1000, MaxBodyChars);
        }
    }

    public static bool EnsureRoot()
    {
        try
        {
            string dir = RootDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Skills] cannot create root: " + e.Message);
            return false;
        }
    }

    public static string SkillDir(string name)
    {
        return Path.Combine(RootDir, name);
    }

    public static string SkillFile(string name)
    {
        return Path.Combine(RootDir, name, "SKILL.md");
    }

    // ---- scanning -----------------------------------------------------------

    private static string DisabledFile
    {
        get { return Path.Combine(RootDir, ".bundled-disabled.json"); }
    }

    private static HashSet<string> LoadBundledDisabled()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(DisabledFile)) return set;
            foreach (string line in File.ReadAllLines(DisabledFile, Encoding.UTF8))
            {
                string s = line.Trim();
                if (s.Length > 0) set.Add(s);
            }
        }
        catch { }
        return set;
    }

    private static void SaveBundledDisabled(HashSet<string> set)
    {
        try
        {
            EnsureRoot();
            var list = set == null ? new List<string>() : set.OrderBy(x => x).ToList();
            PetFileUtil.WriteAllTextAtomic(DisabledFile, string.Join("\n", list) + (list.Count > 0 ? "\n" : ""), "Skills");
        }
        catch (Exception e) { Debug.LogWarning("[Skills] cannot save disabled list: " + e.Message); }
    }

    /// <summary>All skills: user root first, then bundled ones not shadowed by name.</summary>
    public static List<PetSkill> List()
    {
        var result = new List<PetSkill>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ScanRoot(RootDir, false, result, seen, null);
        ScanRoot(BundledRootDir, true, result, seen, LoadBundledDisabled());
        return result;
    }

    private static void ScanRoot(string root, bool builtin, List<PetSkill> result,
                                 HashSet<string> seen, HashSet<string> bundledDisabled)
    {
        if (string.IsNullOrEmpty(root)) return;
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string dir in Directory.GetDirectories(root))
            {
                // Skip hidden/internal folders (e.g. our own .disabled bookkeeping) and .git.
                string leaf = Path.GetFileName(dir);
                if (leaf.StartsWith(".") || leaf == "node_modules") continue;
                string md = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(md)) continue;
                var skill = LoadSkillFile(md, builtin, leaf, dir);
                if (builtin && bundledDisabled != null && bundledDisabled.Contains(skill.Name)) skill.Disabled = true;
                if (!seen.Add(skill.Name)) continue;
                result.Add(skill);
            }
            foreach (string file in Directory.GetFiles(root, "*.md"))
            {
                string leaf = Path.GetFileNameWithoutExtension(file);
                if (leaf.StartsWith(".")) continue;
                var skill = LoadSkillFile(file, builtin, leaf, "");
                if (builtin && bundledDisabled != null && bundledDisabled.Contains(skill.Name)) skill.Disabled = true;
                if (!seen.Add(skill.Name)) continue;
                result.Add(skill);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Skills] scan failed for '" + root + "': " + e.Message);
        }
    }

    private static PetSkill LoadSkillFile(string mdPath, bool builtin, string folderName, string dir)
    {
        var skill = new PetSkill { BodyPath = mdPath, Dir = dir, IsBuiltin = builtin };
        try
        {
            string raw = File.ReadAllText(mdPath, Encoding.UTF8);
            string front, body;
            if (!PetSkillFrontmatter.Split(raw, out front, out body))
            {
                skill.Name = folderName;
                skill.ParseError = "缺少 --- frontmatter（需要 name 和 description）";
                return skill;
            }
            PetSkillFrontmatter.Parse(front, skill);
            if (string.IsNullOrWhiteSpace(skill.Name)) skill.Name = folderName;
            if (!NamePattern.IsMatch(skill.Name ?? ""))
                skill.ParseError = "name 必须是小写字母/数字/连字符（kebab-case）";
            else if (string.IsNullOrWhiteSpace(skill.Description))
                skill.ParseError = "缺少 description";
            if (string.IsNullOrEmpty(skill.CreatedAt))
            {
                try { skill.CreatedAt = File.GetLastWriteTime(mdPath).ToString("yyyy-MM-dd"); } catch { }
            }
        }
        catch (Exception e)
        {
            skill.Name = folderName;
            skill.ParseError = "读取失败：" + e.Message;
        }
        return skill;
    }

    public static PetSkill Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        return List().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Read a skill's markdown body, truncated to maxChars with a notice when clipped.</summary>
    public static string ReadBody(string name, int maxChars)
    {
        var skill = Get(name);
        if (skill == null || string.IsNullOrEmpty(skill.BodyPath) || !File.Exists(skill.BodyPath)) return "";
        try
        {
            string raw = File.ReadAllText(skill.BodyPath, Encoding.UTF8);
            string front, body;
            if (PetSkillFrontmatter.Split(raw, out front, out body)) raw = body;
            else raw = raw.Trim();
            if (maxChars > 0 && raw.Length > maxChars)
                raw = raw.Substring(0, maxChars) + "\n…（正文过长已截断）";
            return raw.Trim();
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Skills] read body failed: " + e.Message);
            return "";
        }
    }

    public static string ReadBody(PetSkill skill, int maxChars)
    {
        return skill == null ? "" : ReadBody(skill.Name, maxChars);
    }

    public static List<string> DisabledNames()
    {
        var list = new List<string>();
        foreach (var s in List())
            if (s.Disabled && !string.IsNullOrEmpty(s.Name)) list.Add(s.Name);
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<PetSkill> EnabledSkills()
    {
        return List().Where(s => s.IsActive).ToList();
    }

    // ---- mutations ----------------------------------------------------------

    public static bool ValidateName(string name, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(name)) { error = "技能名不能为空"; return false; }
        if (name.Length > 48) { error = "技能名太长（最多 48 个字符）"; return false; }
        if (!NamePattern.IsMatch(name)) { error = "技能名只能用小写字母、数字和连字符，例如 weekly-report"; return false; }
        return true;
    }

    /// <summary>Create a new user skill (fails if the folder already exists).</summary>
    public static bool Create(string name, string description, string body, string whenToUse,
                              out PetSkill created, out string error, string source = "manual")
    {
        created = null;
        if (!ValidateName(name, out error)) return false;
        string dir = SkillDir(name);
        if (Directory.Exists(dir) || File.Exists(Path.Combine(RootDir, name + ".md")))
        {
            error = "已有同名技能「" + name + "」";
            return false;
        }
        if (string.IsNullOrWhiteSpace(description)) { error = "描述不能为空"; return false; }
        if (!EnsureRoot()) { error = "无法创建技能目录"; return false; }
        var skill = new PetSkill
        {
            Name = name.Trim(), Description = Clip(description.Trim(), MaxDescriptionChars),
            WhenToUse = (whenToUse ?? "").Trim(), Version = "1.0", Author = "user",
            Source = string.IsNullOrEmpty(source) ? "manual" : source,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd"), Disabled = false,
            Dir = dir, BodyPath = Path.Combine(dir, "SKILL.md")
        };
        try
        {
            Directory.CreateDirectory(dir);
            string md = PetSkillFrontmatter.Serialize(skill, ClipBody(body));
            PetFileUtil.WriteAllTextAtomic(skill.BodyPath, md, "Skills");
        }
        catch (Exception e)
        {
            error = "写入失败：" + e.Message;
            return false;
        }
        created = skill;
        Changed?.Invoke();
        return true;
    }

    public static bool Update(string name, string newName, string description, string body,
                              string whenToUse, out string error)
    {
        error = null;
        var skill = Get(name);
        if (skill == null) { error = "找不到技能「" + name + "」"; return false; }
        if (skill.IsBuiltin) { error = "内置技能不能直接编辑，可以停用或另建一个"; return false; }
        string target = string.IsNullOrWhiteSpace(newName) ? skill.Name : newName.Trim();
        if (!ValidateName(target, out error)) return false;
        if (string.IsNullOrWhiteSpace(description)) { error = "描述不能为空"; return false; }

        bool rename = !string.Equals(target, skill.Name, StringComparison.OrdinalIgnoreCase);
        if (rename && List().Any(s => string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase)))
        {
            error = "已有同名技能「" + target + "」";
            return false;
        }
        var updated = new PetSkill
        {
            Name = target, Description = Clip(description.Trim(), MaxDescriptionChars),
            WhenToUse = (whenToUse ?? "").Trim(),
            Version = string.IsNullOrEmpty(skill.Version) ? "1.0" : skill.Version,
            Author = skill.Author, Source = string.IsNullOrEmpty(skill.Source) ? "manual" : skill.Source,
            Tags = new List<string>(skill.Tags ?? new List<string>()),
            CreatedAt = skill.CreatedAt, Disabled = skill.Disabled,
            Dir = SkillDir(target), BodyPath = Path.Combine(SkillDir(target), "SKILL.md")
        };
        try
        {
            string oldDir = skill.Dir;
            if (rename)
            {
                EnsureRoot();
                if (!string.IsNullOrEmpty(oldDir) && Directory.Exists(oldDir))
                    Directory.Move(oldDir, updated.Dir);
                else
                    Directory.CreateDirectory(updated.Dir);
            }
            else
            {
                Directory.CreateDirectory(updated.Dir);
            }
            PetFileUtil.WriteAllTextAtomic(updated.BodyPath, PetSkillFrontmatter.Serialize(updated, ClipBody(body)), "Skills");
        }
        catch (Exception e)
        {
            error = "保存失败：" + e.Message;
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    public static bool SetDisabled(string name, bool disabled, out string error)
    {
        error = null;
        var skill = Get(name);
        if (skill == null) { error = "找不到技能「" + name + "」"; return false; }
        if (skill.IsBuiltin)
        {
            var set = LoadBundledDisabled();
            if (disabled) set.Add(skill.Name); else set.Remove(skill.Name);
            SaveBundledDisabled(set);
            Changed?.Invoke();
            return true;
        }
        try
        {
            string raw = File.Exists(skill.BodyPath) ? File.ReadAllText(skill.BodyPath, Encoding.UTF8) : "";
            string front, body;
            if (!PetSkillFrontmatter.Split(raw, out front, out body)) { error = "文件格式异常，无法修改"; return false; }
            skill.Disabled = disabled;
            PetFileUtil.WriteAllTextAtomic(skill.BodyPath, PetSkillFrontmatter.Serialize(skill, body), "Skills");
        }
        catch (Exception e)
        {
            error = "保存失败：" + e.Message;
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    public static bool Delete(string name, out string error)
    {
        error = null;
        var skill = Get(name);
        if (skill == null) { error = "找不到技能「" + name + "」"; return false; }
        if (skill.IsBuiltin) { error = "内置技能不能删除，可以停用"; return false; }
        try
        {
            if (!string.IsNullOrEmpty(skill.Dir) && Directory.Exists(skill.Dir))
                Directory.Delete(skill.Dir, true);
            else if (File.Exists(skill.BodyPath))
                File.Delete(skill.BodyPath);
        }
        catch (Exception e)
        {
            error = "删除失败：" + e.Message;
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>save_skill tool path (local backend or MCP bridge semantics).</summary>
    public static bool SaveFromTool(string name, string description, string instructions,
                                    string whenToUse, bool overwrite, out PetSkill skill, out string error)
    {
        error = null;
        skill = null;
        string n = (name ?? "").Trim();
        if (n == null) n = "";
        n = n.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        if (!ValidateName(n, out error)) return false;
        if (string.IsNullOrWhiteSpace(description)) { error = "description 不能为空"; return false; }
        if (string.IsNullOrWhiteSpace(instructions)) { error = "instructions 正文不能为空"; return false; }
        if (string.IsNullOrWhiteSpace(instructions)) { error = "instructions 不能为空"; return false; }

        var existing = Get(n);
        if (existing != null)
        {
            if (existing.IsBuiltin) { error = "同名内置技能已存在，请换一个名字"; return false; }
            if (!overwrite) { error = "已存在同名技能「" + n + "」，如需覆盖请带 overwrite=true 再试一次"; return false; }
            string updErr;
            if (!Update(n, n, description.Trim(), instructions, whenToUse, out updErr))
            {
                error = updErr; return false;
            }
            skill = Get(n);
            return true;
        }
        return Create(n, description.Trim(), instructions, whenToUse, out skill, out error, "chat");
    }

    // ---- import / export ----------------------------------------------------

    public static bool ImportFolder(string srcFolder, bool overwrite, out string name, out string error)
    {
        name = null;
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(srcFolder) || !Directory.Exists(srcFolder))
            {
                error = "找不到文件夹：" + srcFolder; return false;
            }
            string md = Path.Combine(srcFolder, "SKILL.md");
            if (!File.Exists(md))
            {
                // Maybe the user picked a folder full of skill folders? Import the first-level ones.
                var subs = Directory.GetDirectories(srcFolder).Where(d => File.Exists(Path.Combine(d, "SKILL.md"))).ToList();
                if (subs.Count == 0)
                {
                    var flat = Directory.GetFiles(srcFolder, "*.md").FirstOrDefault(f => !Path.GetFileName(f).StartsWith("SKILL", StringComparison.OrdinalIgnoreCase));
                    if (flat == null) { error = "该文件夹里没有 SKILL.md"; return false; }
                    md = flat;
                }
                else
                {
                    string first = null, err = null;
                    bool allOk = true;
                    foreach (string sub in subs)
                    {
                        string n; string e;
                        if (ImportSingle(sub, overwrite, out n, out e)) { if (first == null) first = n; }
                        else { allOk = false; err = e; }
                    }
                    name = first;
                    if (!allOk && first == null) { error = err ?? "导入失败"; return false; }
                    if (!allOk) error = err;
                    return true;
                }
            }
            var parsed = LoadSkillFile(md, false, Path.GetFileName(srcFolder.TrimEnd('\\', '/')), srcFolder);
            if (!parsed.IsValid)
            {
                error = parsed.ParseError;
                return false;
            }
            return ImportSingle(srcFolder, overwrite, out name, out error);
        }
        catch (Exception e)
        {
            error = "导入失败：" + e.Message;
            return false;
        }
    }

    private static bool ImportSingle(string srcDir, bool overwrite, out string name, out string error)
    {
        name = null; error = null;
        string md = Path.Combine(srcDir, "SKILL.md");
        if (!File.Exists(md))
        {
            // Flat markdown skill.
            md = Directory.GetFiles(srcDir, "*.md").FirstOrDefault();
            if (md == null) { error = "没有找到 SKILL.md"; return false; }
            var flat = LoadSkillFile(md, false, Path.GetFileNameWithoutExtension(md), "");
            if (!flat.IsValid) { error = flat.ParseError; return false; }
            return ImportFile(flat, md, overwrite, out name, out error);
        }
        var parsed = LoadSkillFile(md, false, Path.GetFileName(srcDir.TrimEnd('\\', '/')), srcDir);
        if (!parsed.IsValid) { error = parsed.ParseError; return false; }
        return ImportFile(parsed, md, overwrite, out name, out error);
    }

    private static bool ImportFile(PetSkill parsed, string sourceMd, bool overwrite, out string name, out string error)
    {
        name = parsed.Name;
        error = null;
        if (Get(parsed.Name) != null && !overwrite)
        {
            error = "已有同名技能「" + parsed.Name + "」，未覆盖";
            return false;
        }
        if (Get(parsed.Name) != null && Get(parsed.Name).IsBuiltin)
        {
            error = "与内置技能「" + parsed.Name + "」同名，未导入";
            return false;
        }
        try
        {
            EnsureRoot();
            string destDir = SkillDir(parsed.Name);
            string srcDir = parsed.Dir;
            if (Directory.Exists(destDir))
            {
                if (!overwrite) { error = "已有同名技能「" + parsed.Name + "」"; return false; }
                Directory.Delete(destDir, true);
            }
            if (!string.IsNullOrEmpty(srcDir) && Directory.Exists(srcDir) &&
                !string.Equals(Path.GetFullPath(srcDir).TrimEnd('\\', '/'), Path.GetFullPath(destDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                CopyDirectory(srcDir, destDir, new[] { ".git", "node_modules" });
            }
            else
            {
                Directory.CreateDirectory(destDir);
                File.Copy(sourceMd, Path.Combine(destDir, "SKILL.md"), true);
            }
            // Imported skills are tagged as imported when they don't declare a source.
            string targetMd = Path.Combine(destDir, "SKILL.md");
            if (File.Exists(targetMd))
            {
                string raw = File.ReadAllText(targetMd, Encoding.UTF8);
                string front, body;
                if (PetSkillFrontmatter.Split(raw, out front, out body))
                {
                    var again = new PetSkill { IsBuiltin = false };
                    PetSkillFrontmatter.Parse(front, again);
                    if (string.IsNullOrWhiteSpace(again.Source) || again.Source == "manual")
                    {
                        again.Source = "imported";
                        again.Name = parsed.Name;
                        again.Description = string.IsNullOrWhiteSpace(again.Description) ? parsed.Description : again.Description;
                        again.WhenToUse = string.IsNullOrWhiteSpace(again.WhenToUse) ? parsed.WhenToUse : again.WhenToUse;
                        again.Disabled = false;
                        PetFileUtil.WriteAllTextAtomic(targetMd, PetSkillFrontmatter.Serialize(again, body), "Skills");
                    }
                }
            }
        }
        catch (Exception e)
        {
            error = "导入失败：" + e.Message;
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    public static bool ImportZip(string zipPath, bool overwrite, out List<string> imported, out string error)
    {
        imported = new List<string>();
        error = null;
        string temp = Path.Combine(Path.GetTempPath(), "starry-skill-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) { error = "找不到文件：" + zipPath; return false; }
            Directory.CreateDirectory(temp);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    string rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;
                    string full = Path.GetFullPath(Path.Combine(temp, rel));
                    string rootFull = Path.GetFullPath(temp);
                    if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    entry.ExtractToFile(full, true);
                }
            }
            var mds = Directory.GetFiles(temp, "SKILL.md", SearchOption.AllDirectories);
            if (mds.Length == 0)
            {
                // Allow flat .md skills in the zip root.
                var rootMds = Directory.GetFiles(temp, "*.md", SearchOption.TopDirectoryOnly);
                foreach (string f in rootMds)
                {
                    var flat = LoadSkillFile(f, false, Path.GetFileNameWithoutExtension(f), "");
                    string fn = null, fe = null;
                    if (flat.IsValid && ImportFile(flat, f, overwrite, out fn, out fe)) imported.Add(fn);
                    else if (!flat.IsValid) error = flat.ParseError;
                    else if (string.IsNullOrEmpty(error)) error = fe;
                }
                if (imported.Count == 0 && string.IsNullOrEmpty(error)) error = "压缩包里没有 SKILL.md";
                return imported.Count > 0;
            }
            foreach (string md in mds)
            {
                string dir = Path.GetDirectoryName(md);
                string n, e;
                if (ImportSingle(dir, overwrite, out n, out e)) imported.Add(n);
                else if (string.IsNullOrEmpty(error)) error = e;
            }
            return imported.Count > 0;
        }
        catch (Exception e)
        {
            error = "解压失败：" + e.Message;
            return false;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    public static bool Export(string name, string destPath, out string error)
    {
        error = null;
        var skill = Get(name);
        if (skill == null) { error = "找不到技能"; return false; }
        try
        {
            if (!string.IsNullOrEmpty(skill.Dir) && Directory.Exists(skill.Dir))
                CopyDirectory(skill.Dir, destPath, new string[0]);
            else
                File.Copy(skill.BodyPath, destPath, true);
            return true;
        }
        catch (Exception e)
        {
            error = "导出失败：" + e.Message;
            return false;
        }
    }

    /// <summary>Simple folder copy (used for import/export/move).</summary>
    public static void CopyDirectory(string src, string dst, string[] skipNames)
    {
        Directory.CreateDirectory(dst);
        foreach (string file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), true);
        foreach (string dir in Directory.GetDirectories(src))
        {
            string leaf = Path.GetFileName(dir);
            if (skipNames != null && skipNames.Any(s => string.Equals(s, leaf, StringComparison.OrdinalIgnoreCase))) continue;
            CopyDirectory(dir, Path.Combine(dst, leaf), skipNames);
        }
    }

    /// <summary>Move user skills from the old root to a new one (optional on path change).</summary>
    public static int MoveAllTo(string newRoot, out string error)
    {
        error = null;
        int moved = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(newRoot)) { error = "新路径为空"; return 0; }
            Directory.CreateDirectory(newRoot);
            string old = RootDir;
            if (string.Equals(Path.GetFullPath(old).TrimEnd('\\', '/'), Path.GetFullPath(newRoot).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return 0;
            if (!Directory.Exists(old)) return 0;
            foreach (string dir in Directory.GetDirectories(old))
            {
                string leaf = Path.GetFileName(dir);
                if (leaf.StartsWith(".")) continue;
                string dest = Path.Combine(newRoot, leaf);
                if (Directory.Exists(dest)) continue;
                try { Directory.Move(dir, dest); moved++; }
                catch { CopyDirectory(dir, dest, new[] { ".git" }); try { Directory.Delete(dir, true); } catch { } moved++; }
            }
            foreach (string file in Directory.GetFiles(old, "*.md"))
            {
                string dest = Path.Combine(newRoot, Path.GetFileName(file));
                if (!File.Exists(dest)) { try { File.Move(file, dest); moved++; } catch { } }
            }
        }
        catch (Exception e)
        {
            error = "迁移失败：" + e.Message;
        }
        return moved;
    }

    // ---- change detection ---------------------------------------------------

    /// <summary>Cheap fingerprint of all skill files + disabled overrides (for backend rebuild logic).</summary>
    public static long Revision
    {
        get
        {
            long h = 1469598103934665603L;
            AccumulateFiles(RootDir, ref h);
            AccumulateFiles(BundledRootDir, ref h);
            return h;
        }
    }

    private static void AccumulateFiles(string root, ref long h)
    {
        try
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            h = Mix(h, root.ToLowerInvariant());
            if (File.Exists(DisabledFile))
            {
                var fi = new FileInfo(DisabledFile);
                h = Mix(h, fi.LastWriteTimeUtc.Ticks ^ fi.Length);
            }
            var files = Directory.GetFiles(root, "*.md", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    h = Mix(h, f.ToLowerInvariant());
                    h = Mix(h, fi.LastWriteTimeUtc.Ticks ^ fi.Length);
                }
                catch { }
            }
        }
        catch { }
    }

    private static long Mix(long h, string s)
    {
        unchecked
        {
            if (s != null)
            {
                foreach (char c in s)
                {
                    h ^= (long)c;
                    h *= 1099511628211L;
                }
            }
            return h;
        }
    }

    private static long Mix(long h, long v)
    {
        unchecked
        {
            h ^= v;
            h *= 1099511628211L;
            return h;
        }
    }

    public static void NotifyExternalChange()
    {
        Changed?.Invoke();
    }

    private static string Clip(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > max ? s.Substring(0, max) : s;
    }

    private static string ClipBody(string body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        body = body.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (body.Length > MaxBodyChars) body = body.Substring(0, MaxBodyChars) + "\n\n（已超过长度上限，后续内容被截断）";
        return body;
    }
}
