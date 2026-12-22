using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Turns the light Markdown that chat models emit into the tag subset uGUI's Text renders
/// (b, i, color, size).
///
/// Why this exists: <see cref="UnityEngine.UI.Text.supportRichText"/> was already on, but it
/// only understands tags. A model writing **hello** produced literal asterisks, because
/// Markdown is not a tag language. Everything is escaped first and the tags are inserted
/// afterwards, so a model that emits "&lt;b&gt;" shows the characters instead of silently
/// turning bold.
/// </summary>
public static class MarkdownText
{
    // Order matters: three stars before two, two before one.
    private static readonly Regex TripleStar = new Regex(@"\*\*\*(.+?)\*\*\*", RegexOptions.Singleline);
    private static readonly Regex DoubleStar = new Regex(@"\*\*(.+?)\*\*", RegexOptions.Singleline);
    private static readonly Regex SingleStar = new Regex(@"(?<![\*\w])\*([^\*\n]+?)\*(?!\*)");
    private static readonly Regex Underscore = new Regex(@"(?<![\w_])__([^_\n]+?)__(?![\w_])");
    private static readonly Regex Strike = new Regex(@"~~(.+?)~~", RegexOptions.Singleline);
    private static readonly Regex InlineCode = new Regex(@"`([^`\n]+?)`");
    private static readonly Regex Link = new Regex(@"\[([^\]]+?)\]\(([^\)]+?)\)");
    private static readonly Regex Heading = new Regex(@"^[ \t]{0,3}#{1,6}[ \t]+(.*)$", RegexOptions.Multiline);
    private static readonly Regex Bullet = new Regex(@"^([ \t]*)[-*+][ \t]+", RegexOptions.Multiline);

    /// <summary>Convert Markdown to uGUI rich text.</summary>
    public static string ToRichText(string source)
    {
        if (string.IsNullOrEmpty(source)) return "";

        string s = Normalize(source);
        s = Escape(s);                      // nothing below can be read as a tag by accident
        s = ConvertFences(s);

        s = TripleStar.Replace(s, "<b><i>$1</i></b>");
        s = DoubleStar.Replace(s, "<b>$1</b>");
        s = Underscore.Replace(s, "<b>$1</b>");
        s = Strike.Replace(s, "<i>$1</i>");
        s = SingleStar.Replace(s, "<i>$1</i>");
        s = InlineCode.Replace(s, "<color=#6D4AE0>$1</color>");
        s = Link.Replace(s, "<color=#2F6FE4>$1</color>");

        s = Heading.Replace(s, "<b>$1</b>");
        s = Bullet.Replace(s, "$1• ");
        return s;
    }

    /// <summary>Plain text for user input: escaped, never interpreted as formatting.</summary>
    public static string EscapeOnly(string source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        return Escape(Normalize(source));
    }

    /// <summary>Strip the tags again (for logs, titles and clipboard).</summary>
    public static string ToPlain(string rich)
    {
        if (string.IsNullOrEmpty(rich)) return "";
        return Regex.Replace(rich, "<[^>]*>", "");
    }

    private static string Normalize(string s)
    {
        return s.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>
    /// Escapes the three characters that uGUI would treat as markup. Entities have to be
    /// escaped first, otherwise the ampersand introduced by the other two would be doubled.
    /// </summary>
    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length + 16);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '&') sb.Append("&amp;");
            else if (c == '<') sb.Append("&lt;");
            else if (c == '>') sb.Append("&gt;");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Fenced code blocks become a coloured block; an unterminated fence runs to the end.</summary>
    private static string ConvertFences(string s)
    {
        int idx = s.IndexOf("```", System.StringComparison.Ordinal);
        if (idx < 0) return s;

        var sb = new StringBuilder(s.Length + 32);
        int cursor = 0;
        while (idx >= 0)
        {
            sb.Append(s, cursor, idx - cursor);

            int bodyStart = idx + 3;
            // Skip an optional language hint on the same line.
            int lineEnd = s.IndexOf('\n', bodyStart);
            if (lineEnd < 0) { sb.Append(s, bodyStart, s.Length - bodyStart); return sb.ToString(); }
            string lang = s.Substring(bodyStart, lineEnd - bodyStart).Trim();
            if (lang.Length > 0 && lang.IndexOf(' ') < 0 && lang.IndexOf('`') < 0) bodyStart = lineEnd + 1;
            else bodyStart = lineEnd;

            int close = s.IndexOf("```", bodyStart, System.StringComparison.Ordinal);
            string body = close < 0 ? s.Substring(bodyStart) : s.Substring(bodyStart, close - bodyStart);
            sb.Append("<color=#5B4BB8>").Append(body.TrimEnd('\n')).Append("</color>");

            if (close < 0) return sb.ToString();
            cursor = close + 3;
            idx = s.IndexOf("```", cursor, System.StringComparison.Ordinal);
        }
        sb.Append(s, cursor, s.Length - cursor);
        return sb.ToString();
    }
}
