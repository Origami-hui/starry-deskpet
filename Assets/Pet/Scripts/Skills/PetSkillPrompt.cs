using System.Collections.Generic;
using System.Text;

/// <summary>Prompt fragments for skills (local-API mode; DSH gets the same catalog natively).</summary>
public static class PetSkillPrompt
{
    public const int CatalogBudgetChars = 1500;

    public const string SaveSkillHint =
        "\n\n【技能】当用户说「把这个做法/流程记下来、做成技能、以后都这样做」，或你们共同总结出一套可复用的做事步骤时，" +
        "在征得用户同意后调用 save_skill，把名字（kebab-case）、描述和完整步骤写成技能；下次用户可以在消息任意位置用 /技能名 引用，或在技能面板直接调用。" +
        "用户消息里出现 /技能名（整条消息任意位置）时，表示这轮要按该技能执行：如果系统没有自动附带技能正文，先调用 use_skill(name) 读取正文再照做。";

    /// <summary>Compact &lt;available_skills&gt; catalog for the local-API persona.</summary>
    public static string CatalogBlock()
    {
        var skills = PetSkillStore.EnabledSkills();
        if (skills.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("\n\n【可用技能】用户可以在消息任意位置用 /技能名 引用下面的技能（也可以直接说出需求）：\n");
        int used = 0;
        foreach (var s in skills)
        {
            string line = "- " + s.Name + "：" + Clip((s.Description ?? "").Trim(), 80);
            if (!string.IsNullOrEmpty(s.WhenToUse)) line += "（适用：" + Clip(s.WhenToUse.Trim(), 60) + "）";
            if (used > 0 && used + line.Length + 1 > CatalogBudgetChars) { sb.Append("- …（还有更多，用 use_skill 查询）\n"); break; }
            sb.Append(line).Append('\n');
            used += line.Length + 1;
        }
        return sb.ToString();
    }

    /// <summary>Wrap a skill body the same way DSH's dsh-tool-skill does.</summary>
    public static string WrapSkillContent(PetSkill skill, string body)
    {
        if (skill == null) return "";
        var sb = new StringBuilder();
        sb.Append("<skill_content name=\"").Append(Esc(skill.Name)).Append("\">\n");
        sb.Append("# Skill: ").Append(skill.Name).Append('\n');
        if (!string.IsNullOrWhiteSpace(skill.Description))
            sb.Append(skill.Description.Trim()).Append('\n');
        if (!string.IsNullOrEmpty(skill.Dir))
            sb.Append("技能目录：").Append(skill.Dir.Replace('\\', '/')).Append('\n');
        sb.Append('\n').Append((body ?? "").Trim()).Append("\n</skill_content>");
        return sb.ToString();
    }

    /// <summary>Match a leading "/name" on a message. Returns false when the text isn't a skill call.</summary>
    public static bool TryParseSlashCommand(string text, out string name, out string rest)
    {
        name = null; rest = null;
        if (string.IsNullOrEmpty(text)) return false;
        string s = text.TrimStart();
        if (s.Length < 2 || s[0] != '/') return false;
        int i = 1;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '　') i++;
        name = s.Substring(1, i - 1).Trim();
        if (name.Length == 0) return false;
        // Only ascii kebab-ish tokens count as commands (don't eat "/ 路径" or Chinese slashes).
        foreach (char c in name)
            if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '-' && c != '_')
                return false;
        rest = i < s.Length ? s.Substring(i).Trim() : "";
        return true;
    }

    /// <summary>
    /// Every whitespace-delimited "/name" token anywhere in the message (inline skill references,
    /// matching the chat input's inline pills). Plain paths such as "/usr/bin" yield "usr" here;
    /// callers only act on names that exist in <see cref="PetSkillStore"/>.
    /// </summary>
    public static List<string> ExtractSkillTokens(string text)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(text)) return list;
        int n = text.Length;
        int i = 0;
        while (i < n)
        {
            if (text[i] != '/' || (i > 0 && !char.IsWhiteSpace(text[i - 1]))) { i++; continue; }
            int j = i + 1;
            while (j < n && IsNameChar(text[j])) j++;
            if (j > i + 1) list.Add(text.Substring(i + 1, j - i - 1));
            i = j > i ? j : i + 1;
        }
        return list;
    }

    private static bool IsNameChar(char c)
    {
        return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
    }

    private static string Clip(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Length > max ? s.Substring(0, max) + "…" : s;
    }

    private static string Esc(string s)
    {
        return (s ?? "").Replace("\"", "&quot;");
    }
}
