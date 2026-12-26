using System;
using System.Collections.Generic;
using System.Text;

/// <summary>
/// One skill in the pet's skills folder. Files are plain DSH-compatible SKILL.md documents:
/// YAML frontmatter (name / description / whenToUse / metadata) plus a markdown body.
/// </summary>
public class PetSkill
{
    public string Name = "";
    public string Description = "";
    public string WhenToUse = "";
    public string Version = "";
    public string Author = "";
    public string Source = "manual";      // manual | chat | imported | builtin
    public List<string> Tags = new List<string>();
    public string CreatedAt = "";
    public bool Disabled;
    public string BodyPath = "";          // absolute path of SKILL.md (or flat <name>.md)
    public string Dir = "";               // skill folder (empty for flat .md)
    public string ParseError = "";        // non-empty -> shown in the panel, excluded from models
    public bool IsBuiltin;                // true -> read-only bundled skill

    public bool IsValid { get { return string.IsNullOrEmpty(ParseError) && !string.IsNullOrEmpty(Name); } }
    /// <summary>Usable right now: valid, not disabled, and not shadowed.</summary>
    public bool IsActive { get { return IsValid && !Disabled; } }

    public string SourceLabel
    {
        get
        {
            if (IsBuiltin) return "内置";
            switch (Source)
            {
                case "chat": return "对话创建";
                case "imported": return "导入";
                case "builtin": return "内置";
                default: return "自建";
            }
        }
    }
}

/// <summary>Minimal YAML-frontmatter parser/writer for SKILL.md (no third-party YAML dependency).</summary>
public static class PetSkillFrontmatter
{
    /// <summary>Split a markdown document into frontmatter text and body. Returns false if none.</summary>
    public static bool Split(string raw, out string front, out string body)
    {
        front = "";
        body = raw ?? "";
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.TrimStart('\uFEFF');
        if (!s.StartsWith("---")) return false;
        int firstNl = s.IndexOf('\n');
        if (firstNl < 0) return false;
        if (s.Substring(0, firstNl).Trim() != "---") return false;
        int pos = firstNl + 1;
        while (pos <= s.Length)
        {
            int nl = s.IndexOf('\n', pos);
            string line = nl < 0 ? s.Substring(pos) : s.Substring(pos, nl - pos);
            if (line.Trim() == "---")
            {
                front = s.Substring(firstNl + 1, pos - firstNl - 1);
                body = nl < 0 ? "" : s.Substring(nl + 1).TrimStart('\r', '\n');
                return true;
            }
            if (nl < 0) break;
            pos = nl + 1;
        }
        return false;
    }

    public static string Serialize(PetSkill s, string body)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(Escape(s.Name));
        sb.Append("description: ").AppendLine(Escape(s.Description));
        if (!string.IsNullOrWhiteSpace(s.WhenToUse))
            sb.Append("whenToUse: ").AppendLine(Escape(s.WhenToUse));
        if (s.Tags != null && s.Tags.Count > 0)
        {
            sb.Append("tags:");
            foreach (string t in s.Tags) sb.Append(' ').Append(Escape(t));
            sb.AppendLine();
        }
        sb.AppendLine("metadata:");
        sb.Append("  version: ").AppendLine(Escape(string.IsNullOrEmpty(s.Version) ? "1.0" : s.Version));
        if (!string.IsNullOrWhiteSpace(s.Author))
            sb.Append("  author: ").AppendLine(Escape(s.Author));
        sb.Append("  source: ").AppendLine(Escape(string.IsNullOrEmpty(s.Source) ? "manual" : s.Source));
        if (!string.IsNullOrWhiteSpace(s.CreatedAt))
            sb.Append("  createdAt: ").AppendLine(Escape(s.CreatedAt));
        sb.Append("  disabled: ").AppendLine(s.Disabled ? "true" : "false");
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine((body ?? "").TrimEnd());
        return sb.ToString();
    }

    /// <summary>Parse frontmatter text into a skill. Supports key: value plus one nested metadata map.</summary>
    public static void Parse(string front, PetSkill skill)
    {
        if (string.IsNullOrEmpty(front)) return;
        bool inMeta = false;
        foreach (string rawLine in front.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith("#")) continue;
            bool indented = line.Length > 0 && (line[0] == ' ' || line[0] == '\t');
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line.Substring(0, colon).Trim();
            string val = line.Substring(colon + 1).Trim();
            if (!indented)
            {
                inMeta = key == "metadata";
                if (inMeta) continue;
                Apply(skill, key, Unquote(val), false);
            }
            else if (inMeta)
            {
                Apply(skill, key, Unquote(val), true);
            }
        }
    }

    private static void Apply(PetSkill s, string key, string val, bool meta)
    {
        switch (key.ToLowerInvariant())
        {
            case "name": s.Name = val.Trim(); break;
            case "description": s.Description = val.Trim(); break;
            case "whentouse": case "when_to_use": s.WhenToUse = val.Trim(); break;
            case "version": s.Version = val.Trim(); break;
            case "author": s.Author = val.Trim(); break;
            case "source": s.Source = string.IsNullOrWhiteSpace(val) ? s.Source : val.Trim(); break;
            case "createdat": case "created_at": s.CreatedAt = val.Trim(); break;
            case "disabled":
                s.Disabled = string.Equals(val.Trim(), "true", StringComparison.OrdinalIgnoreCase);
                break;
            case "tags":
                s.Tags = new List<string>();
                foreach (string t in val.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    s.Tags.Add(t.Trim());
                break;
        }
    }

    private static string Escape(string v)
    {
        v = (v ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (v.Length == 0) return "\"\"";
        bool needsQuote = v.StartsWith("-") || v.StartsWith("[") || v.StartsWith("{") || v.StartsWith("*") ||
                          v.StartsWith("&") || v.StartsWith("!") || v.StartsWith("|") || v.StartsWith(">") ||
                          v.StartsWith("%") || v.StartsWith("@") || v.StartsWith("`") || v.StartsWith("#") ||
                          v.IndexOf(": ", StringComparison.Ordinal) >= 0 || v.IndexOf(" #", StringComparison.Ordinal) >= 0 ||
                          v.EndsWith(":") || v.IndexOf('\t') >= 0;
        if (!needsQuote) return v;
        return "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static string Unquote(string v)
    {
        v = (v ?? "").Trim();
        if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"')
            return v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (v.Length >= 2 && v[0] == '\'' && v[v.Length - 1] == '\'')
            return v.Substring(1, v.Length - 2).Replace("''", "'");
        return v;
    }
}
