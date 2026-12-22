using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Draws the link underlines in a separate UI graphic.
///
/// Drawing them into Text's mesh does not work reliably: Text uses the font atlas as its
/// texture, so extra quads inherit glyph UVs and are usually transparent. A plain Graphic
/// uses the default white UI texture, which makes the underline visible on every platform.
/// The child is stretched over its parent Text and rebuilds from the same TextGenerator.
/// </summary>
public class PetUnderlineGraphic : MaskableGraphic
{
    private PetRichText owner;

    public void Bind(PetRichText text)
    {
        owner = text;
        color = Color.white;           // vertex colours carry the actual underline colour
        raycastTarget = false;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (owner == null) return;

        TextGenerator gen = owner.cachedTextGenerator;
        if (gen == null || gen.characterCountVisible <= 0) return;

        // Text may have rebuilt for layout only; populate with the exact settings used for
        // rendering so character positions always match what is on screen.
        gen.PopulateWithErrors(owner.text, owner.GetGenerationSettings(owner.rectTransform.rect.size), owner.gameObject);

        // Link spans index the full character list (rich-text tags included).
        int count = gen.characters.Count;
        if (count <= 0 || gen.lines.Count <= 0) return;

        float ppu = owner.pixelsPerUnit;
        foreach (PetRichText.LinkSpan span in owner.Links)
        {
            if (string.IsNullOrEmpty(span.url)) continue;
            int from = Mathf.Max(0, span.start);
            int to = Mathf.Min(span.end, count);

            int c = from;
            while (c < to)
            {
                int line = LineOf(gen, c, count);
                if (line < 0) { c++; continue; }

                int last = c;
                float x0 = CharLeft(gen, last, ppu);
                float x1 = CharRight(gen, last, ppu);
                while (last + 1 < to && LineOf(gen, last + 1, count) == line &&
                       CharLeft(gen, last + 1, ppu) - x1 < 1.5f / ppu)
                {
                    last++;
                    x1 = CharRight(gen, last, ppu);
                }

                UILineInfo li = gen.lines[line];
                float bottom = (li.topY - li.height + 2.4f) / ppu;
                float top = bottom + 1.1f / ppu;
                if (x1 > x0) AddQuad(vh, x0, bottom, x1, top);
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

    private static float CharLeft(TextGenerator gen, int c, float ppu)
    {
        return gen.characters[c].cursorPos.x / ppu;
    }

    private static float CharRight(TextGenerator gen, int c, float ppu)
    {
        UICharInfo ch = gen.characters[c];
        return (ch.cursorPos.x + ch.charWidth) / ppu;
    }

    private static void AddQuad(VertexHelper vh, float x0, float y0, float x1, float y1)
    {
        int first = vh.currentVertCount;
        UIVertex v = UIVertex.simpleVert;
        v.color = PetRichText.UnderlineColor;
        v.position = new Vector3(x0, y0, 0f); vh.AddVert(v);
        v.position = new Vector3(x1, y0, 0f); vh.AddVert(v);
        v.position = new Vector3(x1, y1, 0f); vh.AddVert(v);
        v.position = new Vector3(x0, y1, 0f); vh.AddVert(v);
        vh.AddTriangle(first, first + 1, first + 2);
        vh.AddTriangle(first, first + 2, first + 3);
    }
}
