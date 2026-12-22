using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Splits an assistant reply into renderable blocks: rich text (with clickable link ranges),
/// images and Mermaid flowcharts.
///
/// The text side reuses MarkdownText.ToRichText so bold/italic/code rendering does not change;
/// this class only adds the "visible character index -> URL" map that PetRichText needs for the
/// underline and click, and pulls media out of the message so the bubble can show real content
/// instead of a wall of markdown syntax.
/// </summary>
public static class ChatMarkdown
{
    public enum BlockKind { Text, Image, Mermaid }

    public class Block
    {
        public BlockKind Kind;
        public string Rich;                              // Text only
        public string Plain;                             // Text only, visible characters
        public List<PetRichText.LinkSpan> Links = new List<PetRichText.LinkSpan>();
        public string Url;                               // Image only
        public string Alt;                               // Image only
        public string Code;                              // Mermaid only
    }

    // Media is matched before inline formatting, so URLs inside a fenced diagram cannot be
    // mistaken for standalone images.
    private static readonly Regex Media = new Regex(
        "```mermaid[ \\t]*\\r?\\n(?<mermaid>[\\s\\S]*?)```" +
        "|!\\[(?<alt>[^\\]]*)\\]\\((?:<(?<img>[^>]+)>|(?<plainimg>[^)\\s]+)(?:\\s+\"[^\"]*\")?)\\)" +
        "|<img[^>]*src=[\"'](?<htmlimg>[^\"']+)[\"'][^>]*>" +
        "|(?<bare>https?://[^\\s)]+\\.(?:png|jpe?g|gif|webp)(?:\\?[^\\s)]*)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Link = new Regex(
        "\\[([^\\]]+?)\\]\\(([^)]+?)\\)", RegexOptions.Compiled);

    private static readonly Regex BareUrl = new Regex(
        @"(?<![\w@])https?://[^\s\]\)\""'<>]+", RegexOptions.Compiled);

    private static readonly Regex Tag = new Regex("<[^>]*>", RegexOptions.Compiled);

    public static List<Block> Parse(string source)
    {
        var result = new List<Block>();
        if (string.IsNullOrEmpty(source)) return result;

        string s = source.Replace("\r\n", "\n").Replace('\r', '\n');
        int cursor = 0;
        foreach (Match m in Media.Matches(s))
        {
            if (m.Index > cursor) AddBlock(result, BuildText(s.Substring(cursor, m.Index - cursor)));

            if (m.Groups["mermaid"].Success)
                result.Add(new Block { Kind = BlockKind.Mermaid, Code = m.Groups["mermaid"].Value.Trim() });
            else
            {
                string url = m.Groups["img"].Success ? m.Groups["img"].Value
                           : m.Groups["plainimg"].Success ? m.Groups["plainimg"].Value
                           : m.Groups["htmlimg"].Success ? m.Groups["htmlimg"].Value
                           : m.Groups["bare"].Value;
                result.Add(new Block
                {
                    Kind = BlockKind.Image,
                    Url = url,
                    Alt = m.Groups["alt"].Success ? m.Groups["alt"].Value : ""
                });
            }
            cursor = m.Index + m.Length;
        }
        if (cursor < s.Length) AddBlock(result, BuildText(s.Substring(cursor)));
        return result;
    }

    /// <summary>Text-only view used while a reply is still streaming (media renders on completion).</summary>
    public static void ParseTextOnly(string source, out string rich, out List<PetRichText.LinkSpan> links)
    {
        rich = "";
        links = new List<PetRichText.LinkSpan>();
        var blocks = Parse(source);
        var sb = new StringBuilder();
        // Link spans index TextGenerator characters, which include rich-text tag characters.
        // Offsets therefore have to advance by the RICH string length, not the visible length.
        int offset = 0;
        foreach (Block b in blocks)
        {
            if (b.Kind != BlockKind.Text) continue;
            sb.Append(b.Rich);
            foreach (var l in b.Links)
                links.Add(new PetRichText.LinkSpan(l.start + offset, l.end + offset, l.url));
            offset += b.Rich != null ? b.Rich.Length : 0;
        }
        rich = sb.ToString();
    }

    /// <summary>
    /// Links in a plain (unescaped, unformatted) string — used for user bubbles, which are shown
    /// verbatim but should still allow clicking a URL.
    /// </summary>
    public static List<PetRichText.LinkSpan> LinksInPlain(string raw)
    {
        var result = new List<PetRichText.LinkSpan>();
        if (string.IsNullOrEmpty(raw)) return result;

        // User bubbles render MarkdownText.EscapeOnly(raw); spans must index that escaped string
        // because TextGenerator counts entity characters such as "&amp;".
        string s = MarkdownText.EscapeOnly(raw);
        int from = 0;
        foreach (Match m in Link.Matches(s))
        {
            string title = m.Groups[1].Value;
            string url = CleanUrl(m.Groups[2].Value);
            if (string.IsNullOrEmpty(url)) continue;
            int idx = s.IndexOf(title, from, StringComparison.Ordinal);
            if (idx < 0) continue;
            result.Add(new PetRichText.LinkSpan(idx, idx + title.Length, url));
            from = idx + title.Length;
        }
        foreach (Match m in BareUrl.Matches(s))
        {
            string url = CleanUrl(m.Value);
            int idx = s.IndexOf(m.Value, 0, StringComparison.Ordinal);
            if (idx < 0 || Overlaps(result, idx, idx + m.Value.Length)) continue;
            result.Add(new PetRichText.LinkSpan(idx, idx + m.Value.Length, url));
        }
        return result;
    }

    private static void AddBlock(List<Block> list, Block block)
    {
        if (block == null) return;
        // Drop empty text between two consecutive media blocks.
        if (block.Kind == BlockKind.Text && string.IsNullOrEmpty(block.Plain)) return;
        list.Add(block);
    }

    private static Block BuildText(string raw)
    {
        string rich = MarkdownText.ToRichText(raw);
        string plain = Visible(rich);
        var block = new Block { Kind = BlockKind.Text, Rich = rich, Plain = plain };

        // TextGenerator counts rich-text tag characters in its character list, so link spans
        // must point into `rich`, not into the visible-only `plain` string.
        int from = 0;
        foreach (Match m in Link.Matches(raw))
        {
            string title = m.Groups[1].Value;
            string url = CleanUrl(m.Groups[2].Value);
            if (string.IsNullOrEmpty(url)) continue;
            string needle = MarkdownText.EscapeOnly(title);
            int idx = rich.IndexOf(needle, from, StringComparison.Ordinal);
            if (idx < 0) { needle = title; idx = rich.IndexOf(needle, from, StringComparison.Ordinal); }
            if (idx < 0) continue;
            block.Links.Add(new PetRichText.LinkSpan(idx, idx + needle.Length, url));
            from = idx + needle.Length;
        }

        // Bare URLs are links too, but never double-underline a URL already used as link text.
        foreach (Match m in BareUrl.Matches(raw))
        {
            string url = CleanUrl(m.Value);
            string needle = m.Value;
            int idx = rich.IndexOf(needle, 0, StringComparison.Ordinal);
            if (idx < 0)
            {
                needle = MarkdownText.EscapeOnly(m.Value);
                idx = rich.IndexOf(needle, 0, StringComparison.Ordinal);
            }
            if (idx < 0 || Overlaps(block.Links, idx, idx + needle.Length)) continue;
            block.Links.Add(new PetRichText.LinkSpan(idx, idx + needle.Length, url));
        }
        return block;
    }

    private static bool Overlaps(List<PetRichText.LinkSpan> links, int start, int end)
    {
        foreach (var l in links)
            if (start < l.end && end > l.start) return true;
        return false;
    }

    private static string CleanUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        url = url.Trim().Trim('<', '>');
        // Trailing sentence punctuation is not part of the URL.
        while (url.Length > 0 && (url[url.Length - 1] == '.' || url[url.Length - 1] == ',' ||
               url[url.Length - 1] == ';' || url[url.Length - 1] == '!' || url[url.Length - 1] == '?'))
            url = url.Substring(0, url.Length - 1);
        return url;
    }

    /// <summary>The characters uGUI Text will actually draw (tags removed, entities decoded).</summary>
    private static string Visible(string rich)
    {
        string s = Tag.Replace(rich, "");
        s = s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'");
        return s.Replace("&amp;", "&");   // last: do not re-decode entities produced above
    }
}
