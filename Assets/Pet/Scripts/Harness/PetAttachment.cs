using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;

/// <summary>What kind of file the user attached to a chat turn.</summary>
public enum PetAttachmentKind
{
    Unsupported,
    Image,
    Document
}

/// <summary>
/// Attachment classification + text extraction for the chat composer.
/// Images keep flowing through <see cref="ImageAttachment"/> as image content blocks (the
/// model sees them visually). Documents are reduced to plain text here and injected into the
/// turn's text so both the local API backend and the DSH runtime can read them without any
/// extra native dependency:
///   - plain text family (txt/md/csv/json/xml/log/code ...): BOM / UTF-8 / GBK decode
///   - PDF: object + content-stream parser with ToUnicode CMap decoding (FlateDecode)
///   - XLSX/XLSM, DOCX, PPTX: unzip OOXML parts and flatten cells / paragraphs / slide runs
/// </summary>
public static class PetAttachment
{
    /// <summary>Same raw-file ceiling as images (16 MiB keeps JSON/base64 in a safe range).</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;

    /// <summary>Extracted text cap per attachment. ~60k chars is roughly 30k-60k tokens.</summary>
    public const int MaxExtractedChars = 60000;

    private const long MaxPlainTextBytes = 4L * 1024 * 1024;

    private static readonly HashSet<string> PlainTextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "text", "md", "markdown", "csv", "tsv", "json", "jsonl", "xml", "yaml", "yml",
        "log", "ini", "cfg", "conf", "toml", "properties", "html", "htm", "css", "scss", "less",
        "js", "jsx", "ts", "tsx", "py", "java", "kt", "c", "h", "cpp", "hpp", "cc", "cs", "go",
        "rs", "rb", "php", "sql", "sh", "bat", "cmd", "ps1", "vue", "srt", "lrc", "tex"
    };

    public static string DisplayName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try { return Path.GetFileName(path); } catch { return path; }
    }

    public static string Extension(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try { return (Path.GetExtension(path) ?? "").TrimStart('.').ToLowerInvariant(); }
        catch { return ""; }
    }

    /// <summary>Classify by content first (images use magic bytes), then by extension.</summary>
    public static PetAttachmentKind Classify(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return PetAttachmentKind.Unsupported;
        if (ImageAttachment.DetectMime(path) != null) return PetAttachmentKind.Image;
        string ext = Extension(path);
        if (ext == "pdf" || PlainTextExts.Contains(ext) ||
            ext == "xlsx" || ext == "xlsm" || ext == "docx" || ext == "pptx")
            return PetAttachmentKind.Document;
        return PetAttachmentKind.Unsupported;
    }

    public static bool IsSupported(string path)
    {
        return Classify(path) != PetAttachmentKind.Unsupported;
    }

    public static string TypeLabel(string path)
    {
        if (Classify(path) == PetAttachmentKind.Image) return "图片";
        switch (Extension(path))
        {
            case "pdf": return "PDF";
            case "xlsx":
            case "xlsm": return "Excel";
            case "docx": return "Word";
            case "pptx": return "PPT";
            case "csv":
            case "tsv": return "表格文本";
            case "md":
            case "markdown": return "Markdown";
            case "txt":
            case "text": return "文本";
            case "json": return "JSON";
            case "xml": return "XML";
            default: return Extension(path).ToUpperInvariant();
        }
    }

    /// <summary>Short tile caption shown on the pending-attachment chip (PDF / XLS / DOC / ...).</summary>
    public static string TileLabel(string path)
    {
        if (Classify(path) == PetAttachmentKind.Image) return "";
        switch (Extension(path))
        {
            case "xlsx":
            case "xlsm": return "XLS";
            case "docx": return "DOC";
            case "pptx": return "PPT";
            default:
                string ext = Extension(path).ToUpperInvariant();
                return ext.Length > 4 ? ext.Substring(0, 4) : ext;
        }
    }

    public static string UnsupportedMessage()
    {
        return "不支持的附件类型（支持图片、PDF、TXT/MD/CSV/JSON 等文本、DOCX、XLSX、PPTX，≤16MB）";
    }

    /// <summary>
    /// Read and flatten a document attachment into plain text. Returns false with a short
    /// user-facing reason when the file cannot be read (empty, too large, scanned PDF, ...).
    /// </summary>
    public static bool TryExtractDocument(string path, out string text, out string error)
    {
        text = null;
        error = null;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            error = "附件文件不存在或已被移动";
            return false;
        }
        FileInfo info;
        try { info = new FileInfo(path); }
        catch (Exception e)
        {
            error = "附件无法读取：" + e.Message;
            return false;
        }
        if (info.Length <= 0) { error = "附件是空文件"; return false; }
        if (info.Length > MaxFileBytes) { error = "附件过大（上限 16MB）"; return false; }

        string ext = Extension(path);
        try
        {
            if (ext == "pdf") text = ExtractPdf(path);
            else if (ext == "xlsx" || ext == "xlsm") text = ExtractXlsx(path);
            else if (ext == "docx") text = ExtractDocx(path);
            else if (ext == "pptx") text = ExtractPptx(path);
            else if (PlainTextExts.Contains(ext)) text = ReadPlainText(path);
            else if (ext == "xls" || ext == "doc" || ext == "ppt")
            {
                error = "暂不支持旧版 Office 格式（." + ext + "），请另存为 .xlsx / .docx / .pptx 或 PDF 后再上传";
                return false;
            }
            else
            {
                error = UnsupportedMessage();
                return false;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PetAttachment] extract " + path + " failed: " + e.Message);
            error = "附件解析失败：" + e.Message;
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            error = ext == "pdf"
                ? "没有从 PDF 里读到文字（可能是扫描件/纯图片 PDF）"
                : "没有从附件里读到可用文字";
            return false;
        }
        text = CapText(text.Trim(), MaxExtractedChars);
        return true;
    }

    /// <summary>Wrap extracted text as a clearly delimited reference block for the model.</summary>
    public static string FormatForModel(string path, string extracted)
    {
        var sb = new StringBuilder();
        sb.Append("【用户上传的附件：").Append(DisplayName(path)).Append("（").Append(TypeLabel(path)).Append("）】\n");
        sb.Append((extracted ?? "").Trim());
        sb.Append("\n【附件结束】");
        return sb.ToString();
    }

    private static string CapText(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
        int cut = max;
        int nl = s.LastIndexOf('\n', cut - 1, Math.Min(cut, 2000));
        if (nl > max - 2000 && nl > max / 2) cut = nl;
        return s.Substring(0, cut).TrimEnd() + "\n…（附件内容过长，已截断，仅保留前 " + cut + " 字）";
    }

    // =====================================================================
    // Plain text
    // =====================================================================

    private static string ReadPlainText(string path)
    {
        byte[] buf;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            int want = (int)Math.Min(fs.Length, MaxPlainTextBytes);
            buf = new byte[want];
            int read = 0;
            while (read < want)
            {
                int n = fs.Read(buf, read, want - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < buf.Length) Array.Resize(ref buf, read);
        }
        if (buf.Length == 0) return "";

        Encoding enc = null;
        int start = 0;
        if (buf.Length >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) { enc = new UTF8Encoding(false, false); start = 3; }
        else if (buf.Length >= 2 && buf[0] == 0xFF && buf[1] == 0xFE) { enc = Encoding.Unicode; start = 2; }
        else if (buf.Length >= 2 && buf[0] == 0xFE && buf[1] == 0xFF) { enc = Encoding.BigEndianUnicode; start = 2; }

        string text;
        if (enc != null)
        {
            text = enc.GetString(buf, start, buf.Length - start);
        }
        else
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            text = null;
            // A truncated 4MB read can end mid-UTF-8 sequence; trim up to 3 tail bytes.
            for (int cut = 0; cut <= 3 && buf.Length - cut > 0; cut++)
            {
                try { text = strictUtf8.GetString(buf, 0, buf.Length - cut); break; }
                catch (DecoderFallbackException) { }
                catch (ArgumentException) { }
            }
            if (text == null)
            {
                try { text = Encoding.GetEncoding(936).GetString(buf); }
                catch { text = Encoding.Default.GetString(buf); }
            }
        }
        return CleanText(text);
    }

    private static string CleanText(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\n' || c == '\t') { sb.Append(c); continue; }
            if (c == '\uFEFF' || c == '\uFFFD') continue;
            if (c < 0x20 || c == 0x7F) continue;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    // =====================================================================
    // OOXML (xlsx / docx / pptx) shared zip helpers
    // =====================================================================

    private static ZipArchive OpenZip(string path)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            return new ZipArchive(fs, ZipArchiveMode.Read, false);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    private static ZipArchiveEntry FindEntry(ZipArchive zip, string fullName)
    {
        string want = fullName.Replace('\\', '/').TrimStart('/');
        var e = zip.GetEntry(want);
        if (e != null) return e;
        foreach (var x in zip.Entries)
        {
            if (string.Equals(x.FullName.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase))
                return x;
        }
        return null;
    }

    private static XDocument LoadZipXml(ZipArchive zip, string fullName)
    {
        var e = FindEntry(zip, fullName);
        if (e == null) return null;
        using (var s = e.Open())
        using (var reader = XmlReader.Create(s, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        }))
            return XDocument.Load(reader);
    }

    private static bool Is(XElement e, string local)
    {
        return e != null && e.Name.LocalName == local;
    }

    private static string ConcatTextRuns(IEnumerable<XElement> nodes, string localName)
    {
        var sb = new StringBuilder();
        foreach (var n in nodes)
            if (n.Name.LocalName == localName) sb.Append(n.Value);
        return sb.ToString();
    }

    // =====================================================================
    // XLSX / XLSM
    // =====================================================================

    private static string ExtractXlsx(string path)
    {
        using (var zip = OpenZip(path))
        {
            // Shared strings table.
            var shared = new List<string>();
            var sstDoc = LoadZipXml(zip, "xl/sharedStrings.xml");
            if (sstDoc != null && sstDoc.Root != null)
            {
                foreach (var si in sstDoc.Root.Elements().Where(e => Is(e, "si")))
                {
                    // Runs <r><t> + plain <t>; skip phonetic <rPh>.
                    var sb = new StringBuilder();
                    foreach (var t in si.Descendants().Where(e => Is(e, "t")))
                    {
                        if (t.Parent != null && t.Parent.Name.LocalName == "rPh") continue;
                        sb.Append(t.Value);
                    }
                    shared.Add(sb.ToString());
                }
            }

            var sheets = XlsxSheetList(zip);
            var output = new StringBuilder();
            int budget = MaxExtractedChars + 4000;
            foreach (var sheet in sheets)
            {
                if (output.Length >= budget) break;
                var doc = LoadZipXml(zip, sheet.Value);
                if (doc == null || doc.Root == null) continue;
                var sb = new StringBuilder();
                var sheetData = doc.Root.Elements().FirstOrDefault(e => Is(e, "sheetData"));
                if (sheetData != null)
                {
                    foreach (var row in sheetData.Elements().Where(e => Is(e, "row")))
                    {
                        var line = new StringBuilder();
                        int colCursor = 0;
                        foreach (var c in row.Elements().Where(e => Is(e, "c")))
                        {
                            string cellRef = (string)c.Attribute("r");
                            int idx = XlsxColumnIndex(cellRef);
                            if (idx < 0) idx = colCursor;
                            if (idx < colCursor) idx = colCursor;
                            // Adjacent cells need one tab between them; skipped columns add
                            // extra tabs so table columns stay aligned (no leading tabs).
                            if (line.Length > 0)
                            {
                                int gap = Mathf.Min(idx - colCursor + 1, 80);
                                if (gap < 1) gap = 1;
                                line.Append('\t', gap);
                            }
                            string val = XlsxCellText(c, shared);
                            if (!string.IsNullOrEmpty(val))
                            {
                                val = val.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                                line.Append(val);
                            }
                            colCursor = idx + 1;
                            if (line.Length > budget) break;
                        }
                        string rowText = line.ToString().TrimEnd('\t', ' ');
                        if (rowText.Length > 0) sb.Append(rowText).Append('\n');
                        if (sb.Length > budget) break;
                    }
                }
                if (sb.Length > 0)
                {
                    output.Append("【工作表：").Append(sheet.Key).Append("】\n");
                    output.Append(sb.ToString().TrimEnd()).Append("\n\n");
                }
            }
            return CleanText(output.ToString()).Replace("\n\n", "\n\n");
        }
    }

    private static List<KeyValuePair<string, string>> XlsxSheetList(ZipArchive zip)
    {
        var list = new List<KeyValuePair<string, string>>();
        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        var relDoc = LoadZipXml(zip, "xl/_rels/workbook.xml.rels");
        if (relDoc != null && relDoc.Root != null)
        {
            foreach (var r in relDoc.Root.Elements())
            {
                string id = (string)r.Attribute("Id");
                string target = (string)r.Attribute("Target");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target)) rels[id] = target;
            }
        }
        var wb = LoadZipXml(zip, "xl/workbook.xml");
        if (wb != null && wb.Root != null)
        {
            foreach (var sh in wb.Descendants().Where(e => Is(e, "sheet")))
            {
                string name = (string)sh.Attribute("name") ?? ("Sheet" + (list.Count + 1));
                var idAttr = sh.Attributes().FirstOrDefault(a => a.Name.LocalName == "id");
                string target = null;
                if (idAttr != null && rels.ContainsKey(idAttr.Value)) target = rels[idAttr.Value];
                if (string.IsNullOrEmpty(target)) continue;
                target = target.Replace('\\', '/').TrimStart('/');
                if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) target = "xl/" + target;
                list.Add(new KeyValuePair<string, string>(name, target));
            }
        }
        if (list.Count == 0)
        {
            var rx = new Regex(@"^xl/worksheets/sheet\d+\.xml$", RegexOptions.IgnoreCase);
            foreach (var e in zip.Entries.Where(x => rx.IsMatch(x.FullName)).OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
                list.Add(new KeyValuePair<string, string>(
                    Path.GetFileNameWithoutExtension(e.FullName), e.FullName));
        }
        return list;
    }

    private static int XlsxColumnIndex(string cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return -1;
        int col = 0, letters = 0;
        foreach (char ch in cellRef)
        {
            char u = char.ToUpperInvariant(ch);
            if (u >= 'A' && u <= 'Z')
            {
                col = col * 26 + (u - 'A' + 1);
                letters++;
                if (letters > 4) break;
            }
            else break;
        }
        return letters > 0 ? col - 1 : -1;
    }

    private static string XlsxCellText(XElement c, List<string> shared)
    {
        string t = (string)c.Attribute("t") ?? "";
        if (t == "inlineStr")
        {
            var sb = new StringBuilder();
            foreach (var x in c.Descendants().Where(e => Is(e, "t"))) sb.Append(x.Value);
            return sb.ToString();
        }
        string raw = "";
        foreach (var child in c.Elements())
        {
            if (Is(child, "v")) { raw = child.Value; break; }
        }
        if (t == "s")
        {
            int idx;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx) &&
                idx >= 0 && idx < shared.Count)
                return shared[idx];
            return "";
        }
        if (t == "b") return raw == "1" ? "TRUE" : (raw == "0" ? "FALSE" : raw);
        return raw;
    }

    // =====================================================================
    // DOCX
    // =====================================================================

    private static string ExtractDocx(string path)
    {
        using (var zip = OpenZip(path))
        {
            var doc = LoadZipXml(zip, "word/document.xml");
            if (doc == null || doc.Root == null) return "";
            var body = doc.Root.Elements().FirstOrDefault(e => Is(e, "body"));
            if (body == null) return "";
            var sb = new StringBuilder();
            int budget = MaxExtractedChars + 4000;
            foreach (var block in body.Elements())
            {
                if (sb.Length > budget) break;
                if (Is(block, "p"))
                {
                    string line = DocxParagraphText(block);
                    if (!string.IsNullOrWhiteSpace(line)) sb.Append(line.Trim()).Append('\n');
                }
                else if (Is(block, "tbl"))
                {
                    foreach (var tr in block.Elements().Where(e => Is(e, "tr")))
                    {
                        var cells = new List<string>();
                        foreach (var tc in tr.Elements().Where(e => Is(e, "tc")))
                        {
                            var parts = new List<string>();
                            foreach (var p in tc.Descendants().Where(e => Is(e, "p")))
                            {
                                string t = DocxParagraphText(p).Trim();
                                if (t.Length > 0) parts.Add(t);
                            }
                            cells.Add(string.Join(" ", parts));
                        }
                        string row = string.Join("\t", cells).TrimEnd('\t');
                        if (row.Length > 0) sb.Append(row).Append('\n');
                        if (sb.Length > budget) break;
                    }
                    sb.Append('\n');
                }
            }
            return sb.ToString();
        }
    }

    private static string DocxParagraphText(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var n in p.Descendants())
        {
            if (n.Name.LocalName == "t") sb.Append(n.Value);
            else if (n.Name.LocalName == "tab") sb.Append('\t');
            else if (n.Name.LocalName == "br" || n.Name.LocalName == "cr") sb.Append('\n');
        }
        return sb.ToString();
    }

    // =====================================================================
    // PPTX
    // =====================================================================

    private static string ExtractPptx(string path)
    {
        using (var zip = OpenZip(path))
        {
            var rx = new Regex(@"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
            var slides = new List<KeyValuePair<int, ZipArchiveEntry>>();
            foreach (var e in zip.Entries)
            {
                var m = rx.Match(e.FullName);
                int idx;
                if (m.Success && int.TryParse(m.Groups[1].Value, out idx))
                    slides.Add(new KeyValuePair<int, ZipArchiveEntry>(idx, e));
            }
            slides.Sort((a, b) => a.Key.CompareTo(b.Key));
            var sb = new StringBuilder();
            int budget = MaxExtractedChars + 4000;
            foreach (var s in slides)
            {
                if (sb.Length > budget) break;
                XDocument doc;
                using (var st = s.Value.Open())
                using (var reader = XmlReader.Create(st, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true
                }))
                    doc = XDocument.Load(reader);
                if (doc.Root == null) continue;
                var texts = new List<string>();
                foreach (var p in doc.Descendants().Where(e => Is(e, "p")))
                {
                    var line = new StringBuilder();
                    foreach (var n in p.Descendants())
                    {
                        if (n.Name.LocalName == "t") line.Append(n.Value);
                        else if (n.Name.LocalName == "br") line.Append(' ');
                    }
                    string t = line.ToString().Trim();
                    if (t.Length > 0) texts.Add(t);
                }
                if (texts.Count == 0) continue;
                sb.Append("【第 ").Append(s.Key).Append(" 页】\n");
                sb.Append(string.Join("\n", texts)).Append("\n\n");
            }
            return sb.ToString();
        }
    }

    // =====================================================================
    // PDF
    // =====================================================================

    private class PdfObject
    {
        public string Dict = "";
        public bool HasStream;
        public string StreamRaw = "";
        public byte[] Decoded;
        public bool DecodedTried;
    }

    private class PdfFont
    {
        // key = (byteLength << 16) | codeValue
        public readonly Dictionary<int, string> Map = new Dictionary<int, string>();
        public bool TwoByte;
        public bool SawCodeSpace;
    }

    private static string BytesToLatin1(byte[] data)
    {
        if (data == null || data.Length == 0) return "";
        var chars = new char[data.Length];
        for (int i = 0; i < data.Length; i++) chars[i] = (char)data[i];
        return new string(chars);
    }

    private static byte[] Latin1ToBytes(string s)
    {
        if (string.IsNullOrEmpty(s)) return new byte[0];
        var b = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)(s[i] & 0xFF);
        return b;
    }

    private static byte[] Inflate(byte[] data)
    {
        if (data == null || data.Length == 0) return new byte[0];
        int offset = 0;
        if (data.Length >= 2 && (data[0] & 0x0F) == 8)
        {
            offset = 2;
            if ((data[1] & 0x20) != 0) offset += 4;
        }
        byte[] result = TryDeflate(data, offset);
        if (result == null && offset > 0) result = TryDeflate(data, 0);
        return result ?? new byte[0];
    }

    private static byte[] TryDeflate(byte[] data, int offset)
    {
        if (offset >= data.Length) return new byte[0];
        try
        {
            using (var input = new MemoryStream(data, offset, data.Length - offset, false))
            using (var ds = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buf = new byte[8192];
                try
                {
                    int n;
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0) output.Write(buf, 0, n);
                }
                catch
                {
                    // Partial stream from a truncated/zlib-wrapped source: keep what we got.
                }
                return output.ToArray();
            }
        }
        catch
        {
            return null;
        }
    }

    private static int ParseDirectInt(string dict, string key)
    {
        // Match the whole token: a bare /Length 14 followed by "0 R" is an indirect ref, not 14.
        // (A negative lookahead after \d+ can backtrack to a shorter digit and misfire on 14.)
        var m = Regex.Match(dict, @"/" + key + @"\s+(\d+)(\s+\d+\s+R\b)?");
        int v;
        if (m.Success && !m.Groups[2].Success &&
            int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            return v;
        return -1;
    }

    private static int ParseRef(string dict, string key)
    {
        if (string.IsNullOrEmpty(dict)) return -1;
        var m = Regex.Match(dict, @"/" + key + @"\s+(\d+)\s+\d+\s+R\b");
        int v;
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            return v;
        return -1;
    }

    /// <summary>Inner content of an inline &lt;&lt; ... &gt;&gt; dict that follows /key.</summary>
    private static string InlineDictAfter(string dict, string key)
    {
        if (string.IsNullOrEmpty(dict)) return null;
        var m = Regex.Match(dict, @"/" + key + @"\s*<<");
        if (!m.Success) return null;
        int open = dict.IndexOf("<<", m.Index, StringComparison.Ordinal);
        if (open < 0) return null;
        int i = open + 2, depth = 1;
        while (i < dict.Length - 1 && depth > 0)
        {
            if (dict[i] == '<' && dict[i + 1] == '<') { depth++; i += 2; }
            else if (dict[i] == '>' && dict[i + 1] == '>') { depth--; if (depth == 0) break; i += 2; }
            else i++;
        }
        if (depth != 0) return null;
        return dict.Substring(open + 2, i - (open + 2));
    }

    private class PdfFile
    {
        public readonly Dictionary<int, PdfObject> Objects = new Dictionary<int, PdfObject>();

        public PdfObject Get(int num)
        {
            PdfObject o;
            return Objects.TryGetValue(num, out o) ? o : null;
        }

        public string DictOf(int num)
        {
            var o = Get(num);
            return o != null ? o.Dict : null;
        }

        public byte[] StreamOf(int num)
        {
            var o = Get(num);
            if (o == null || !o.HasStream) return null;
            if (o.DecodedTried) return o.Decoded;
            o.DecodedTried = true;
            byte[] raw = Latin1ToBytes(o.StreamRaw);
            if (Regex.IsMatch(o.Dict, @"/Filter\s*(?:\[\s*)?/FlateDecode\b"))
                raw = Inflate(raw);
            o.Decoded = raw;
            return raw;
        }

        public string TextOf(int num)
        {
            byte[] b = StreamOf(num);
            return b == null ? "" : BytesToLatin1(b);
        }
    }

    private static string ExtractPdf(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        string raw = BytesToLatin1(data);
        if (raw.IndexOf("%PDF-", 0, StringComparison.Ordinal) < 0 && raw.IndexOf("%PDF-", StringComparison.Ordinal) < 0)
            throw new Exception("不是有效的 PDF 文件");

        var pdf = new PdfFile();
        ParsePdfObjects(raw, pdf);
        ExpandObjectStreams(pdf);

        var pages = CollectPdfPages(pdf);
        if (pages.Count == 0) return "";

        var result = new StringBuilder();
        int budget = MaxExtractedChars + 4000;
        int pageNo = 0;
        foreach (int pageNum in pages)
        {
            pageNo++;
            string dict = pdf.DictOf(pageNum) ?? "";
            string pageText = ExtractPdfPage(pdf, dict);
            if (string.IsNullOrWhiteSpace(pageText)) continue;
            pageText = TidyPdfText(pageText);
            if (pageText.Length == 0) continue;
            result.Append("【第 ").Append(pageNo).Append(" 页】\n").Append(pageText).Append("\n\n");
            if (result.Length > budget) break;
        }
        return result.ToString();
    }

    private static void ParsePdfObjects(string raw, PdfFile pdf)
    {
        var objRx = new Regex(@"(?<!\d)(\d+)\s+(\d+)\s+obj\b");
        var streamRx = new Regex(@"stream(\r\n|\n|\r)");
        int search = 0;
        while (search < raw.Length)
        {
            var m = objRx.Match(raw, search);
            if (!m.Success) break;
            int num;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out num))
            {
                search = m.Index + m.Length;
                continue;
            }
            int start = m.Index + m.Length;
            int endObj = raw.IndexOf("endobj", start, StringComparison.Ordinal);
            if (endObj < 0) endObj = raw.Length;
            var sk = streamRx.Match(raw, start);
            var obj = new PdfObject();
            if (sk.Success && sk.Index < endObj)
            {
                string dict = raw.Substring(start, sk.Index - start);
                int dataStart = sk.Index + sk.Length;
                int dataEnd;
                int directLen = ParseDirectInt(dict, "Length");
                if (directLen >= 0 && dataStart + directLen <= raw.Length)
                    dataEnd = dataStart + directLen;
                else
                {
                    dataEnd = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                    if (dataEnd < 0) dataEnd = endObj;
                    while (dataEnd > dataStart && (raw[dataEnd - 1] == '\n' || raw[dataEnd - 1] == '\r')) dataEnd--;
                }
                obj.Dict = dict;
                obj.HasStream = true;
                obj.StreamRaw = dataEnd > dataStart ? raw.Substring(dataStart, dataEnd - dataStart) : "";
                pdf.Objects[num] = obj;

                int endStreamIdx = raw.IndexOf("endstream", dataEnd, StringComparison.Ordinal);
                int nextEndObj = endStreamIdx >= 0
                    ? raw.IndexOf("endobj", endStreamIdx, StringComparison.Ordinal)
                    : -1;
                search = nextEndObj >= 0 ? nextEndObj + 6
                    : (endStreamIdx >= 0 ? endStreamIdx + 9 : Math.Max(dataEnd, start + 1));
            }
            else
            {
                obj.Dict = raw.Substring(start, Math.Max(0, endObj - start));
                pdf.Objects[num] = obj;
                search = Math.Min(raw.Length, endObj + 6);
            }
        }
    }

    private static void ExpandObjectStreams(PdfFile pdf)
    {
        var keys = new List<int>(pdf.Objects.Keys);
        foreach (int key in keys)
        {
            var obj = pdf.Get(key);
            if (obj == null || !obj.HasStream) continue;
            if (!Regex.IsMatch(obj.Dict, @"/Type\s*/ObjStm\b")) continue;
            int n = ParseDirectInt(obj.Dict, "N");
            int first = ParseDirectInt(obj.Dict, "First");
            if (n <= 0 || first < 0) continue;
            byte[] dec = pdf.StreamOf(key);
            if (dec == null || dec.Length == 0) continue;
            string s = BytesToLatin1(dec);
            if (first > s.Length) continue;
            string header = s.Substring(0, first);
            var nums = Regex.Matches(header, @"\d+");
            if (nums.Count < n * 2) continue;
            var pairs = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < n; i++)
            {
                int onum, off;
                if (!int.TryParse(nums[i * 2].Value, out onum)) continue;
                if (!int.TryParse(nums[i * 2 + 1].Value, out off)) continue;
                pairs.Add(new KeyValuePair<int, int>(onum, off));
            }
            for (int i = 0; i < pairs.Count; i++)
            {
                int bodyStart = first + pairs[i].Value;
                int bodyEnd = i + 1 < pairs.Count ? first + pairs[i + 1].Value : s.Length;
                if (bodyStart < 0 || bodyStart >= s.Length) continue;
                bodyEnd = Math.Min(bodyEnd, s.Length);
                if (bodyEnd <= bodyStart) continue;
                if (!pdf.Objects.ContainsKey(pairs[i].Key))
                {
                    var inner = new PdfObject { Dict = s.Substring(bodyStart, bodyEnd - bodyStart) };
                    pdf.Objects[pairs[i].Key] = inner;
                }
            }
        }
    }

    private static List<int> CollectPdfPages(PdfFile pdf)
    {
        var pages = new List<int>();
        int catalog = -1;
        foreach (var kv in pdf.Objects)
        {
            if (Regex.IsMatch(kv.Value.Dict, @"/Type\s*/Catalog\b")) { catalog = kv.Key; break; }
        }
        if (catalog > 0)
        {
            int root = ParseRef(pdf.DictOf(catalog), "Pages");
            if (root > 0) CollectPageTree(pdf, root, pages, 0);
        }
        if (pages.Count == 0)
        {
            var found = new List<int>();
            foreach (var kv in pdf.Objects)
                if (Regex.IsMatch(kv.Value.Dict, @"/Type\s*/Page\b") &&
                    !Regex.IsMatch(kv.Value.Dict, @"/Type\s*/Pages\b"))
                    found.Add(kv.Key);
            found.Sort();
            pages.AddRange(found);
        }
        return pages;
    }

    private static void CollectPageTree(PdfFile pdf, int num, List<int> pages, int depth)
    {
        if (depth > 32 || pages.Count > 5000) return;
        string dict = pdf.DictOf(num);
        if (dict == null) return;
        if (Regex.IsMatch(dict, @"/Type\s*/Pages\b"))
        {
            int kidsIdx = dict.IndexOf("/Kids", StringComparison.Ordinal);
            if (kidsIdx >= 0)
            {
                int lb = dict.IndexOf('[', kidsIdx);
                int rb = lb >= 0 ? dict.IndexOf(']', lb) : -1;
                if (lb >= 0 && rb > lb)
                {
                    string arr = dict.Substring(lb, rb - lb + 1);
                    foreach (Match m in Regex.Matches(arr, @"(\d+)\s+\d+\s+R\b"))
                    {
                        int kid;
                        if (int.TryParse(m.Groups[1].Value, out kid))
                            CollectPageTree(pdf, kid, pages, depth + 1);
                    }
                }
            }
            return;
        }
        if (Regex.IsMatch(dict, @"/Type\s*/Page\b")) pages.Add(num);
    }

    private static string ExtractPdfPage(PdfFile pdf, string pageDict)
    {
        var fonts = PageFonts(pdf, pageDict);
        var content = new StringBuilder();

        // /Contents can be one stream or an array of streams.
        int cIdx = pageDict.IndexOf("/Contents", StringComparison.Ordinal);
        if (cIdx >= 0)
        {
            int after = cIdx + "/Contents".Length;
            while (after < pageDict.Length && char.IsWhiteSpace(pageDict[after])) after++;
            if (after < pageDict.Length && pageDict[after] == '[')
            {
                int rb = pageDict.IndexOf(']', after);
                string arr = rb > after ? pageDict.Substring(after, rb - after + 1) : "";
                foreach (Match m in Regex.Matches(arr, @"(\d+)\s+\d+\s+R\b"))
                {
                    int cn;
                    if (int.TryParse(m.Groups[1].Value, out cn))
                    {
                        string t = pdf.TextOf(cn);
                        if (!string.IsNullOrEmpty(t)) { content.Append(t).Append('\n'); }
                    }
                }
            }
            else
            {
                var m = Regex.Match(pageDict.Substring(after), @"^(\d+)\s+\d+\s+R\b");
                int cn;
                if (m.Success && int.TryParse(m.Groups[1].Value, out cn))
                {
                    string t = pdf.TextOf(cn);
                    if (!string.IsNullOrEmpty(t)) content.Append(t);
                }
            }
        }
        if (content.Length == 0) return "";
        return ExtractPdfTextFromContent(content.ToString(), fonts);
    }

    private static Dictionary<string, PdfFont> PageFonts(PdfFile pdf, string pageDict)
    {
        var fonts = new Dictionary<string, PdfFont>(StringComparer.Ordinal);
        string resources = null;
        string dict = pageDict;
        int guard = 0;
        while (dict != null && guard++ < 24)
        {
            int refNum = ParseRef(dict, "Resources");
            if (refNum > 0) { resources = pdf.DictOf(refNum); break; }
            string inline = InlineDictAfter(dict, "Resources");
            if (inline != null) { resources = inline; break; }
            int parent = ParseRef(dict, "Parent");
            dict = parent > 0 ? pdf.DictOf(parent) : null;
        }
        if (string.IsNullOrEmpty(resources)) return fonts;

        string fontDict = null;
        int fontRef = ParseRef(resources, "Font");
        if (fontRef > 0) fontDict = pdf.DictOf(fontRef);
        if (fontDict == null)
        {
            // /Font must not match /FontDescriptor or similar keys.
            var fm = Regex.Match(resources, @"/Font\s*<<");
            if (fm.Success) fontDict = InlineDictAfter(resources, "Font");
        }
        if (string.IsNullOrEmpty(fontDict)) return fonts;

        foreach (Match m in Regex.Matches(fontDict, @"/([^\s/<>{}\[\]()%]+)\s+(\d+)\s+\d+\s+R\b"))
        {
            string name = m.Groups[1].Value;
            int num;
            if (!int.TryParse(m.Groups[2].Value, out num)) continue;
            if (!fonts.ContainsKey(name)) fonts[name] = BuildPdfFont(pdf, num);
        }
        return fonts;
    }

    private static PdfFont BuildPdfFont(PdfFile pdf, int num)
    {
        var font = new PdfFont();
        string dict = pdf.DictOf(num);
        if (string.IsNullOrEmpty(dict)) return font;
        bool type0 = Regex.IsMatch(dict, @"/Subtype\s*/Type0\b");
        int tu = ParseRef(dict, "ToUnicode");
        string cmap = null;
        if (tu > 0) cmap = pdf.TextOf(tu);
        if (string.IsNullOrEmpty(cmap))
        {
            // Rare: inline ToUnicode stream inside the font dictionary is not supported.
        }
        else
        {
            ParseCMap(cmap, font);
        }
        if (type0 && !font.SawCodeSpace) font.TwoByte = true;
        return font;
    }

    private static void ParseCMap(string cmap, PdfFont font)
    {
        var cs = Regex.Match(cmap, @"begincodespacerange(.*?)endcodespacerange", RegexOptions.Singleline);
        if (cs.Success)
        {
            int maxLen = 0;
            foreach (Match m in Regex.Matches(cs.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
            {
                if (m.Groups[1].Value.Length > maxLen) maxLen = m.Groups[1].Value.Length;
            }
            if (maxLen > 0)
            {
                font.SawCodeSpace = true;
                font.TwoByte = maxLen >= 4;
            }
        }

        foreach (Match block in Regex.Matches(cmap, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
        {
            foreach (Match m in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
            {
                string src = m.Groups[1].Value;
                int byteLen = src.Length / 2;
                if (byteLen <= 0 || byteLen > 4) continue;
                int code = HexToInt(src);
                string dst = DecodeUtf16Hex(m.Groups[2].Value);
                if (string.IsNullOrEmpty(dst)) continue;
                font.Map[(byteLen << 16) | code] = dst;
                if (byteLen >= 2) font.TwoByte = true;
            }
        }

        foreach (Match block in Regex.Matches(cmap, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline))
        {
            string body = block.Groups[1].Value;
            var rx = new Regex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:<([0-9A-Fa-f]+)>|\[([^\]]*)\])");
            foreach (Match m in rx.Matches(body))
            {
                string loHex = m.Groups[1].Value;
                string hiHex = m.Groups[2].Value;
                int byteLen = loHex.Length / 2;
                if (byteLen <= 0 || byteLen > 4) continue;
                if (byteLen >= 2) font.TwoByte = true;
                int lo = HexToInt(loHex);
                int hi = HexToInt(hiHex);
                if (hi < lo) continue;
                int span = Math.Min(hi - lo + 1, 65536);
                if (m.Groups[3].Success)
                {
                    string dstHex = m.Groups[3].Value;
                    int[] units = HexToUtf16Units(dstHex);
                    if (units.Length == 0) continue;
                    for (int i = 0; i < span && font.Map.Count < 70000; i++)
                    {
                        string val = UnitsToString(units, i);
                        if (!string.IsNullOrEmpty(val))
                            font.Map[(byteLen << 16) | (lo + i)] = val;
                    }
                }
                else
                {
                    var arr = Regex.Matches(m.Groups[4].Value, @"<([0-9A-Fa-f]+)>");
                    for (int i = 0; i < arr.Count && i < span && font.Map.Count < 70000; i++)
                    {
                        string val = DecodeUtf16Hex(arr[i].Groups[1].Value);
                        if (!string.IsNullOrEmpty(val))
                            font.Map[(byteLen << 16) | (lo + i)] = val;
                    }
                }
            }
        }
    }

    private static int HexToInt(string hex)
    {
        int v = 0;
        foreach (char c in hex)
        {
            int d;
            if (c >= '0' && c <= '9') d = c - '0';
            else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
            else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
            else continue;
            v = (v << 4) | d;
        }
        return v;
    }

    private static byte[] HexToBytes(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return new byte[0];
        if ((hex.Length & 1) == 1) hex = hex + "0";
        var b = new byte[hex.Length / 2];
        for (int i = 0; i < b.Length; i++)
            b[i] = (byte)((HexToInt(hex[i * 2].ToString()) << 4) | HexToInt(hex[i * 2 + 1].ToString()));
        return b;
    }

    private static string DecodeUtf16Hex(string hex)
    {
        byte[] b = HexToBytes(hex);
        if (b.Length == 0) return "";
        if ((b.Length & 1) == 1) { Array.Resize(ref b, b.Length + 1); }
        var chars = new char[b.Length / 2];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = (char)((b[i * 2] << 8) | b[i * 2 + 1]);
        return new string(chars);
    }

    private static int[] HexToUtf16Units(string hex)
    {
        byte[] b = HexToBytes(hex);
        if (b.Length == 0) return new int[0];
        if ((b.Length & 1) == 1) Array.Resize(ref b, b.Length + 1);
        var units = new int[b.Length / 2];
        for (int i = 0; i < units.Length; i++)
            units[i] = (b[i * 2] << 8) | b[i * 2 + 1];
        return units;
    }

    private static string UnitsToString(int[] units, int delta)
    {
        if (units == null || units.Length == 0) return "";
        var chars = new char[units.Length];
        for (int i = 0; i < units.Length; i++)
        {
            int v = units[i] + (i == units.Length - 1 ? delta : 0);
            chars[i] = (char)(v & 0xFFFF);
        }
        return new string(chars);
    }

    private static string PdfFontDecode(PdfFont font, byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return "";
        var sb = new StringBuilder(bytes.Length);
        if (font != null && font.Map.Count > 0)
        {
            int i = 0;
            int step = font.TwoByte ? 2 : 1;
            while (i + step <= bytes.Length)
            {
                int code = step == 2 ? ((bytes[i] << 8) | bytes[i + 1]) : bytes[i];
                string s;
                if (font.Map.TryGetValue((step << 16) | code, out s))
                    sb.Append(s);
                else if (step == 1)
                    sb.Append(FallbackPdfChar(code));
                i += step;
            }
            return sb.ToString();
        }
        if (font != null && font.TwoByte) return ""; // CID without ToUnicode cannot be mapped
        for (int i = 0; i < bytes.Length; i++) sb.Append(FallbackPdfChar(bytes[i]));
        return sb.ToString();
    }

    private static char FallbackPdfChar(int b)
    {
        b &= 0xFF;
        if (b >= 32 && b <= 126) return (char)b;
        switch (b)
        {
            case 0x80: return '€';
            case 0x82: return '‚';
            case 0x83: return 'ƒ';
            case 0x84: return '„';
            case 0x85: return '…';
            case 0x86: return '†';
            case 0x87: return '‡';
            case 0x88: return 'ˆ';
            case 0x89: return '‰';
            case 0x8A: return 'Š';
            case 0x8B: return '‹';
            case 0x8C: return 'Œ';
            case 0x8E: return 'Ž';
            case 0x91: return '‘';
            case 0x92: return '’';
            case 0x93: return '“';
            case 0x94: return '”';
            case 0x95: return '•';
            case 0x96: return '–';
            case 0x97: return '—';
            case 0x99: return '™';
            case 0x9A: return 'š';
            case 0x9B: return '›';
            case 0x9C: return 'œ';
            case 0x9E: return 'ž';
            case 0x9F: return 'Ÿ';
        }
        if (b >= 160) return (char)b;
        return ' ';
    }

    private class PdfTextState
    {
        public PdfFont Font;
        public readonly StringBuilder Out = new StringBuilder();
        public bool HasTmY;
        public double LastTmY;
        public bool TextThisBlock;

        public void Append(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            Out.Append(s);
            TextThisBlock = true;
        }

        public void NewLine()
        {
            if (Out.Length > 0 && Out[Out.Length - 1] != '\n') Out.Append('\n');
        }

        public void Space()
        {
            if (Out.Length == 0) return;
            char c = Out[Out.Length - 1];
            if (c != ' ' && c != '\n' && c != '\t') Out.Append(' ');
        }
    }

    private static bool IsPdfDelim(char c)
    {
        return c == '(' || c == ')' || c == '<' || c == '>' || c == '[' || c == ']' ||
               c == '{' || c == '}' || c == '/' || c == '%';
    }

    private static bool IsPdfWs(char c)
    {
        return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\f' || c == '\0';
    }

    private static string ExtractPdfTextFromContent(string content, Dictionary<string, PdfFont> fonts)
    {
        var st = new PdfTextState();
        var operands = new List<object>();
        int i = 0, len = content.Length;
        while (i < len)
        {
            char ch = content[i];
            if (IsPdfWs(ch)) { i++; continue; }
            if (ch == '%')
            {
                while (i < len && content[i] != '\n' && content[i] != '\r') i++;
                continue;
            }
            if (ch == '(')
            {
                operands.Add(ReadPdfLiteral(content, ref i));
                continue;
            }
            if (ch == '<')
            {
                if (i + 1 < len && content[i + 1] == '<')
                {
                    // Inline dictionary inside content (BDC properties / marked content): skip.
                    int depth = 1; i += 2;
                    while (i < len - 1 && depth > 0)
                    {
                        if (content[i] == '<' && content[i + 1] == '<') { depth++; i += 2; }
                        else if (content[i] == '>' && content[i + 1] == '>') { depth--; i += 2; }
                        else i++;
                    }
                    continue;
                }
                operands.Add(ReadPdfHex(content, ref i));
                continue;
            }
            if (ch == '[')
            {
                i++;
                operands.Add(null); // array marker
                continue;
            }
            if (ch == ']')
            {
                i++;
                int start = operands.LastIndexOf(null);
                var list = new List<object>();
                if (start >= 0)
                {
                    for (int k = start + 1; k < operands.Count; k++) list.Add(operands[k]);
                    operands.RemoveRange(start, operands.Count - start);
                }
                operands.Add(list);
                continue;
            }
            if (ch == '/')
            {
                i++;
                int start = i;
                while (i < len && !IsPdfWs(content[i]) && !IsPdfDelim(content[i])) i++;
                operands.Add(content.Substring(start, i - start));
                continue;
            }
            if (ch == '+' || ch == '-' || ch == '.' || (ch >= '0' && ch <= '9'))
            {
                int start = i;
                i++;
                while (i < len && !IsPdfWs(content[i]) && !IsPdfDelim(content[i])) i++;
                string tok = content.Substring(start, i - start);
                double d;
                if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    operands.Add(d);
                continue;
            }
            // Operator token.
            {
                int start = i;
                while (i < len && !IsPdfWs(content[i]) && !IsPdfDelim(content[i])) i++;
                if (i == start) { i++; continue; }
                string op = content.Substring(start, i - start);
                ApplyPdfOperator(op, operands, st, fonts);
                operands.Clear();
            }
        }
        return st.Out.ToString();
    }

    private static byte[] ReadPdfLiteral(string s, ref int i)
    {
        int len = s.Length;
        i++; // '('
        int depth = 1;
        var bytes = new List<byte>();
        while (i < len && depth > 0)
        {
            char ch = s[i++];
            if (ch == '\\')
            {
                if (i >= len) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '\r':
                        if (i < len && s[i] == '\n') i++;
                        break;
                    case '\n':
                        break;
                    default:
                        if (e >= '0' && e <= '7')
                        {
                            int val = e - '0';
                            for (int k = 0; k < 2 && i < len && s[i] >= '0' && s[i] <= '7'; k++)
                                val = val * 8 + (s[i++] - '0');
                            bytes.Add((byte)(val & 0xFF));
                        }
                        else bytes.Add((byte)(e & 0xFF));
                        break;
                }
            }
            else if (ch == '(')
            {
                depth++;
                bytes.Add((byte)'(');
            }
            else if (ch == ')')
            {
                depth--;
                if (depth > 0) bytes.Add((byte)')');
            }
            else bytes.Add((byte)(ch & 0xFF));
        }
        return bytes.ToArray();
    }

    private static byte[] ReadPdfHex(string s, ref int i)
    {
        int len = s.Length;
        i++; // '<'
        int hi = -1;
        var bytes = new List<byte>();
        while (i < len)
        {
            char c = s[i++];
            if (c == '>') break;
            if (IsPdfWs(c)) continue;
            int d;
            if (c >= '0' && c <= '9') d = c - '0';
            else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
            else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
            else continue;
            if (hi < 0) hi = d;
            else { bytes.Add((byte)((hi << 4) | d)); hi = -1; }
        }
        if (hi >= 0) bytes.Add((byte)(hi << 4));
        return bytes.ToArray();
    }

    private static double AsDouble(object o)
    {
        if (o is double) return (double)o;
        if (o is int) return (int)o;
        return double.NaN;
    }

    private static string AsName(object o)
    {
        return o as string;
    }

    private static void ApplyPdfOperator(string op, List<object> operands, PdfTextState st,
                                         Dictionary<string, PdfFont> fonts)
    {
        switch (op)
        {
            case "Tf":
                if (operands.Count >= 2)
                {
                    string name = AsName(operands[operands.Count - 2]);
                    PdfFont f;
                    if (name != null && fonts.TryGetValue(name, out f)) st.Font = f;
                    else st.Font = null;
                }
                break;

            case "Tj":
                ShowLastString(operands, st);
                break;

            case "TJ":
                {
                    if (operands.Count == 0) break;
                    var arr = operands[operands.Count - 1] as List<object>;
                    if (arr == null) break;
                    foreach (var item in arr)
                    {
                        var bs = item as byte[];
                        if (bs != null)
                        {
                            st.Append(PdfFontDecode(st.Font, bs));
                        }
                        else
                        {
                            double d = AsDouble(item);
                            if (!double.IsNaN(d) && d <= -180) st.Space();
                        }
                    }
                }
                break;

            case "'":
            case "\"":
                st.NewLine();
                ShowLastString(operands, st);
                break;

            case "T*":
                st.NewLine();
                break;

            case "Td":
            case "TD":
                {
                    if (operands.Count < 2) break;
                    double tx = AsDouble(operands[operands.Count - 2]);
                    double ty = AsDouble(operands[operands.Count - 1]);
                    if (double.IsNaN(tx)) tx = 0;
                    if (double.IsNaN(ty)) ty = 0;
                    // Only vertical movement starts a new line. Horizontal Td/TD moves are how
                    // many PDFs position every glyph (especially CJK), so treating tx as a
                    // space would pepper the extracted text with gaps between characters.
                    if (Math.Abs(ty) >= 4.0) st.NewLine();
                }
                break;

            case "Tm":
                {
                    if (operands.Count < 6) break;
                    double e = AsDouble(operands[operands.Count - 2]);
                    double f = AsDouble(operands[operands.Count - 1]);
                    if (!double.IsNaN(f))
                    {
                        if (st.HasTmY && Math.Abs(f - st.LastTmY) >= 4.0) st.NewLine();
                        else if (st.HasTmY && Math.Abs(f - st.LastTmY) < 4.0 && !double.IsNaN(e)) { /* same line */ }
                        st.LastTmY = f;
                        st.HasTmY = true;
                    }
                }
                break;

            case "BT":
                st.TextThisBlock = false;
                break;

            case "ET":
                if (st.TextThisBlock)
                {
                    st.NewLine();
                    st.TextThisBlock = false;
                }
                break;
        }
    }

    private static void ShowLastString(List<object> operands, PdfTextState st)
    {
        for (int k = operands.Count - 1; k >= 0; k--)
        {
            var bs = operands[k] as byte[];
            if (bs != null)
            {
                st.Append(PdfFontDecode(st.Font, bs));
                return;
            }
        }
    }

    private static string TidyPdfText(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = s.Split('\n');
        var sb = new StringBuilder();
        int blank = 0;
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                blank++;
                if (blank <= 1 && sb.Length > 0) sb.Append('\n');
                continue;
            }
            blank = 0;
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
            sb.Append(line).Append('\n');
        }
        return sb.ToString().Trim();
    }
}
