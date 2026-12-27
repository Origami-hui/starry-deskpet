using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Character range [start, end) of one inline "/skill-name" token in the shown text.</summary>
public struct PetSkillSpan
{
    public int start;
    public int end;
}

/// <summary>Pill geometry for a single line slice of a skill token, in the Text's local pixels.</summary>
public struct PetSkillPillBox
{
    public float x0, x1, y0, y1;   // painted rounded background (includes horizontal padding)
    public float gx0, gx1;         // unpadded token span, used to colour the token glyphs
    public float radius;
}

/// <summary>
/// Inline "/skill" token support for the chat InputField.
///
/// A skill reference is NOT a separate widget/column any more: it is ordinary text in the
/// InputField, so it can sit anywhere in the sentence and is edited/deleted like any other
/// character. To keep the familiar violet pill look:
///   - the InputField's own Text is made transparent (it still does layout, caret, selection, IME);
///   - <see cref="PetSkillPillGraphic"/> paints a rounded violet background behind each token;
///   - <see cref="PetSkillGlyphGraphic"/> redraws the same TextGenerator glyph quads, colouring
///     token glyphs violet and everything else in the normal text colour.
/// Geometry comes from the live TextGenerator, so wrapping and line splits always match the caret.
/// </summary>
public static class PetSkillInline
{
    private const int MaxNameLen = 48;
    private const float PadX = 4.5f;
    private const float PadY = 1.2f;

    public static bool IsNameChar(char c)
    {
        return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
    }

    /// <summary>
    /// Finds whitespace-delimited "/name" tokens whose name is an enabled skill. Only tokens
    /// that actually match a skill are returned, so plain paths like "/usr/bin" stay unstyled.
    /// </summary>
    public static void FindSpans(string text, List<PetSkillSpan> outSpans)
    {
        outSpans.Clear();
        if (string.IsNullOrEmpty(text) || text.IndexOf('/') < 0) return;
        List<PetSkill> skills = null;
        int n = text.Length;
        int i = 0;
        while (i < n)
        {
            if (text[i] != '/' || (i > 0 && !char.IsWhiteSpace(text[i - 1]))) { i++; continue; }
            int j = i + 1;
            while (j < n && IsNameChar(text[j])) j++;
            int len = j - i - 1;
            if (len > 0 && len <= MaxNameLen)
            {
                if (skills == null) skills = PetSkillStore.EnabledSkills();
                string name = text.Substring(i + 1, len);
                if (HasSkill(skills, name))
                    outSpans.Add(new PetSkillSpan { start = i, end = j });
            }
            i = j > i ? j : i + 1;
        }
    }

    private static bool HasSkill(List<PetSkill> skills, string name)
    {
        for (int i = 0; i < skills.Count; i++)
        {
            PetSkill sk = skills[i];
            if (sk != null && string.Equals(sk.Name, name, System.StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static void Populate(Text source, out TextGenerator gen)
    {
        gen = source.cachedTextGenerator;
        if (gen == null) return;
        gen.PopulateWithErrors(source.text, source.GetGenerationSettings(source.rectTransform.rect.size), source.gameObject);
    }

    /// <summary>Converts character spans to per-line pill boxes using the Text's live layout.</summary>
    public static void BuildBoxes(Text source, IList<PetSkillSpan> spans, List<PetSkillPillBox> outBoxes)
    {
        outBoxes.Clear();
        if (source == null || spans == null || spans.Count == 0) return;
        TextGenerator gen;
        Populate(source, out gen);
        if (gen == null) return;
        int count = gen.characters.Count;
        if (count <= 0 || gen.lines.Count == 0) return;
        float ppu = source.pixelsPerUnit;
        if (ppu <= 0.0001f) ppu = 1f;
        for (int s = 0; s < spans.Count; s++)
        {
            int from = Mathf.Clamp(spans[s].start, 0, count);
            int to = Mathf.Clamp(spans[s].end, 0, count);
            int c = from;
            while (c < to)
            {
                int line = LineOf(gen, c, count);
                if (line < 0) { c++; continue; }
                int last = c;
                while (last + 1 < to && LineOf(gen, last + 1, count) == line) last++;
                UICharInfo first = gen.characters[c];
                UICharInfo end = gen.characters[last];
                float x0 = first.cursorPos.x / ppu;
                float x1 = (end.cursorPos.x + end.charWidth) / ppu;
                if (x1 <= x0) { c = last + 1; continue; }
                UILineInfo li = gen.lines[line];
                float topY = li.topY / ppu;
                float bottomY = (li.topY - li.height) / ppu;
                float padY = Mathf.Min(PadY, Mathf.Max(0f, (topY - bottomY - 8f) * 0.5f));
                var box = new PetSkillPillBox
                {
                    x0 = x0 - PadX,
                    x1 = x1 + PadX,
                    gx0 = x0 - 0.5f,
                    gx1 = x1 + 0.5f,
                    y0 = bottomY + padY,
                    y1 = topY - padY,
                };
                box.radius = Mathf.Min(5.5f, (box.y1 - box.y0) * 0.45f);
                outBoxes.Add(box);
                c = last + 1;
            }
        }
    }

    private static int LineOf(TextGenerator gen, int c, int count)
    {
        for (int i = 0; i < gen.lines.Count; i++)
        {
            int start = gen.lines[i].startCharIdx;
            int end = i + 1 < gen.lines.Count ? gen.lines[i + 1].startCharIdx : count;
            if (c >= start && c < end) return i;
        }
        return -1;
    }
}

/// <summary>
/// Rounded violet background behind inline skill tokens. Lives under the transparent Text so it
/// shares the exact local coordinate space of the generated glyphs.
/// </summary>
public class PetSkillPillGraphic : MaskableGraphic
{
    public Text source;

    private readonly List<PetSkillSpan> spans = new List<PetSkillSpan>();
    private readonly List<PetSkillPillBox> boxes = new List<PetSkillPillBox>();

    public void SetSpans(List<PetSkillSpan> list)
    {
        spans.Clear();
        if (list != null) spans.AddRange(list);
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (source == null || spans.Count == 0) return;
        PetSkillInline.BuildBoxes(source, spans, boxes);
        if (boxes.Count == 0) return;
        Color fill = PetUIFactory.AccentSoft;
        for (int i = 0; i < boxes.Count; i++)
        {
            PetSkillPillBox b = boxes[i];
            AddRoundedRect(vh, b.x0, b.y0, b.x1, b.y1, b.radius, fill);
        }
    }

    private const int CornerSegments = 4;

    private static void AddRoundedRect(VertexHelper vh, float x0, float y0, float x1, float y1,
                                       float radius, Color color)
    {
        float w = x1 - x0, h = y1 - y0;
        if (w <= 0.01f || h <= 0.01f) return;
        float r = Mathf.Clamp(radius, 0f, Mathf.Min(w, h) * 0.5f);

        UIVertex v = UIVertex.simpleVert;
        v.color = color;
        v.uv0 = Vector2.zero;
        v.position = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, 0f);
        int center = vh.currentVertCount;
        vh.AddVert(v);

        if (r <= 0.05f)
        {
            int q = vh.currentVertCount;
            v.position = new Vector3(x0, y0, 0f); vh.AddVert(v);
            v.position = new Vector3(x1, y0, 0f); vh.AddVert(v);
            v.position = new Vector3(x1, y1, 0f); vh.AddVert(v);
            v.position = new Vector3(x0, y1, 0f); vh.AddVert(v);
            vh.AddTriangle(center, q, q + 1);
            vh.AddTriangle(center, q + 1, q + 2);
            vh.AddTriangle(center, q + 2, q + 3);
            vh.AddTriangle(center, q + 3, q);
            return;
        }

        // Outline counter-clockwise: bottom-right arc, top-right, top-left, bottom-left.
        var pts = new Vector2[(CornerSegments + 1) + 3 * CornerSegments];
        int n = 0;
        AddArc(pts, ref n, x1 - r, y0 + r, -90f, 0f, r, true);
        AddArc(pts, ref n, x1 - r, y1 - r, 0f, 90f, r, false);
        AddArc(pts, ref n, x0 + r, y1 - r, 90f, 180f, r, false);
        AddArc(pts, ref n, x0 + r, y0 + r, 180f, 270f, r, false);

        int first = vh.currentVertCount;
        for (int i = 0; i < n; i++)
        {
            v.position = new Vector3(pts[i].x, pts[i].y, 0f);
            vh.AddVert(v);
        }
        for (int i = 0; i < n; i++)
            vh.AddTriangle(center, first + i, first + (i + 1) % n);
    }

    private static void AddArc(Vector2[] pts, ref int n, float cx, float cy, float a0, float a1,
                               float r, bool includeStart)
    {
        for (int k = includeStart ? 0 : 1; k <= CornerSegments; k++)
        {
            float a = Mathf.Deg2Rad * Mathf.Lerp(a0, a1, k / (float)CornerSegments);
            pts[n++] = new Vector2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
        }
    }
}

/// <summary>
/// Re-draws the InputField's visible text from its cached TextGenerator using the font atlas,
/// so inline skill tokens can be violet while ordinary text stays in TextMain.
/// </summary>
public class PetSkillGlyphGraphic : MaskableGraphic
{
    public Text source;

    private readonly List<PetSkillSpan> spans = new List<PetSkillSpan>();
    private readonly List<PetSkillPillBox> boxes = new List<PetSkillPillBox>();
    private readonly UIVertex[] quad = new UIVertex[4];

    public override Texture mainTexture
    {
        get { return source != null && source.mainTexture != null ? source.mainTexture : base.mainTexture; }
    }

    public void SetSpans(List<PetSkillSpan> list)
    {
        spans.Clear();
        if (list != null) spans.AddRange(list);
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (source == null) return;
        TextGenerator gen;
        PetSkillInline.Populate(source, out gen);
        if (gen == null) return;
        IList<UIVertex> verts = gen.verts;
        int vertCount = verts.Count;
        if (vertCount < 4) return;

        float unitsPerPixel = 1f / source.pixelsPerUnit;
        Vector2 roundingOffset = new Vector2(verts[0].position.x, verts[0].position.y) * unitsPerPixel;
        roundingOffset = source.PixelAdjustPoint(roundingOffset) - roundingOffset;

        boxes.Clear();
        if (spans.Count > 0) PetSkillInline.BuildBoxes(source, spans, boxes);

        Color32 normal = PetUIFactory.TextMain;
        Color32 token = PetUIFactory.Accent;
        int quads = vertCount / 4;
        for (int q = 0; q < quads; q++)
        {
            int b = q * 4;
            float cx = 0f, cy = 0f;
            for (int k = 0; k < 4; k++)
            {
                UIVertex v = verts[b + k];
                Vector3 p = v.position * unitsPerPixel;
                cx += p.x;
                cy += p.y;
                v.position = new Vector3(p.x + roundingOffset.x, p.y + roundingOffset.y, 0f);
                quad[k] = v;
            }
            cx = cx * 0.25f + roundingOffset.x;
            cy = cy * 0.25f + roundingOffset.y;
            Color32 col = InAnyBox(cx, cy) ? token : normal;
            for (int k = 0; k < 4; k++) quad[k].color = col;
            vh.AddUIVertexQuad(quad);
        }
    }

    private bool InAnyBox(float x, float y)
    {
        for (int i = 0; i < boxes.Count; i++)
        {
            PetSkillPillBox b = boxes[i];
            if (x >= b.gx0 && x <= b.gx1 && y >= b.y0 && y <= b.y1) return true;
        }
        return false;
    }
}

/// <summary>
/// Attached to the chat InputField: hides the default text mesh and keeps the pill + glyph
/// overlays in sync with the field's displayed text (visible slice, width, font atlas rebuilds).
/// All SetVerticesDirty calls happen in LateUpdate, never inside a graphic rebuild loop.
/// </summary>
public class PetSkillInlineRenderer : MonoBehaviour
{
    private InputField field;
    private Text source;
    private PetSkillPillGraphic pills;
    private PetSkillGlyphGraphic glyphs;
    private Transform caretTf;
    private string lastText;
    private float lastWidth = -1f;
    private bool dirty = true;
    private readonly List<PetSkillSpan> spans = new List<PetSkillSpan>();

    public void Bind(InputField input)
    {
        field = input;
        source = input != null ? input.textComponent : null;
        if (source == null) return;

        // Text keeps computing layout / caret / selection / IME, but its own mesh is invisible;
        // every visible glyph is drawn by the overlay below with per-token colours.
        Color c = source.color;
        source.color = new Color(c.r, c.g, c.b, 0f);
        input.customCaretColor = true;
        input.caretColor = PetUIFactory.TextMain;

        pills = CreateOverlay<PetSkillPillGraphic>("SkillPills");
        if (pills != null) pills.source = source;
        glyphs = CreateOverlay<PetSkillGlyphGraphic>("SkillGlyphs");
        if (glyphs != null) glyphs.source = source;

        Font.textureRebuilt += OnFontTextureRebuilt;
        dirty = true;
    }

    private T CreateOverlay<T>(string name) where T : MaskableGraphic
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(source.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.localScale = Vector3.one;
        var g = go.AddComponent<T>();
        g.raycastTarget = false;
        g.color = Color.white;
        return g;
    }

    private void OnFontTextureRebuilt(Font font)
    {
        // Dynamic font atlas grows/reshuffles when new glyphs appear: redraw the copied UVs.
        dirty = true;
    }

    private void OnEnable()
    {
        dirty = true;
    }

    private void OnDestroy()
    {
        Font.textureRebuilt -= OnFontTextureRebuilt;
    }

    private void LateUpdate()
    {
        if (source != null)
        {
            string text = source.text ?? "";
            float width = source.rectTransform.rect.width;
            if (dirty || text != lastText || Mathf.Abs(width - lastWidth) >= 0.25f)
            {
                dirty = false;
                lastText = text;
                lastWidth = width;
                PetSkillInline.FindSpans(text, spans);
                if (pills != null) pills.SetSpans(spans);
                if (glyphs != null) glyphs.SetSpans(spans);
            }
        }
        KeepCaretOnTop();
    }

    /// <summary>
    /// InputField inserts its caret/selection renderer as the first sibling, which puts it
    /// behind our pill backgrounds. Move it above the overlays once it appears.
    /// </summary>
    private void KeepCaretOnTop()
    {
        if (field == null || source == null) return;
        if (caretTf == null)
        {
            // Created lazily by InputField on first focus, named "<input name> Input Caret".
            caretTf = field.transform.Find(field.name + " Input Caret");
            if (caretTf == null) return;
        }
        if (caretTf.parent != field.transform)
        {
            caretTf = null;
            return;
        }
        if (caretTf.GetSiblingIndex() < source.transform.GetSiblingIndex())
            caretTf.SetAsLastSibling();
    }
}
