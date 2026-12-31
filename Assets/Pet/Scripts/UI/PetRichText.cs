using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// uGUI Text with clickable, underlined hyperlinks.
///
/// Unity's built-in Text understands &lt;color&gt; but neither &lt;u&gt; nor links. Underlines are
/// drawn by a sibling Graphic (<see cref="PetUnderlineGraphic"/>) using the white UI texture,
/// and clicks are hit-tested against the same TextGenerator character positions.
///
/// LinkSpan indices refer to the TextGenerator character list, which INCLUDES rich-text tag
/// characters. ChatMarkdown builds that mapping when a message is parsed.
/// </summary>
public class PetRichText : Text, IPointerClickHandler, IPointerEnterHandler,
                           IPointerExitHandler, IPointerMoveHandler
{
    public struct LinkSpan
    {
        public int start;      // inclusive, TextGenerator char index
        public int end;        // exclusive
        public string url;

        public LinkSpan(int s, int e, string u) { start = s; end = e; url = u; }
    }

    public static readonly Color32 UnderlineColor = new Color32(47, 111, 228, 255);

    private readonly List<LinkSpan> links = new List<LinkSpan>();
    private PetUnderlineGraphic underline;
    private bool underlinePending;
    private static readonly TextGenerator MeasureGenerator = new TextGenerator();

    public IReadOnlyList<LinkSpan> Links { get { return links; } }

    /// <summary>
    /// Unity's Text.preferredHeight uses a pixel-adjusted width and a nominal line height,
    /// which can be shorter than the real glyph metrics (CJK fallback fonts, lineSpacing > 1).
    /// Chat labels use verticalOverflow = Overflow, so the last line then spills below the
    /// rounded bubble plate. Measure the vertices exactly like OnPopulateMesh does and report
    /// at least the true rendered height, so the bubble's ContentSizeFitter grows to fit it.
    /// </summary>
    public override float preferredHeight
    {
        get
        {
            float nominal = base.preferredHeight;
            if (string.IsNullOrEmpty(text)) return nominal;
            float width = rectTransform.rect.size.x;
            if (width <= 0.5f) return nominal;

            var settings = GetGenerationSettings(new Vector2(width, 0f));
            if (!MeasureGenerator.Populate(text, settings)) return nominal;
            IList<UIVertex> verts = MeasureGenerator.verts;
            if (verts == null || verts.Count < 4) return nominal;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < verts.Count; i++)
            {
                float y = verts[i].position.y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            float rendered = (maxY - minY) / Mathf.Max(1f, pixelsPerUnit);
            return Mathf.Max(nominal, rendered + 2f);
        }
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        EnsureUnderline();
    }

    private void EnsureUnderline()
    {
        if (underline != null) return;
        var go = new GameObject("Underlines", typeof(RectTransform), typeof(CanvasRenderer));
        go.transform.SetParent(transform, false);
        go.transform.SetAsLastSibling();
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        underline = go.AddComponent<PetUnderlineGraphic>();
        underline.Bind(this);
    }

    public void SetLinks(List<LinkSpan> spans)
    {
        links.Clear();
        if (spans != null) links.AddRange(spans);
        // Route every underline dirty request through LateUpdate so no code path can ever
        // register a rebuild from inside Unity's graphic rebuild loop.
        if (underline != null) underlinePending = true;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        base.OnPopulateMesh(vh);
        // NEVER call underline.SetVerticesDirty() here. OnPopulateMesh runs inside Unity's
        // graphic rebuild loop; registering another Graphic for rebuild from inside that loop
        // logs "Trying to add ... for graphic rebuild while we are already inside a graphic
        // rebuild loop" every frame. A thousand chat labels doing that stalls the main thread
        // and triggers an AppHang. Defer to LateUpdate (outside the loop) instead.
        if (underline != null) underlinePending = true;
    }

    private void LateUpdate()
    {
        if (!underlinePending || underline == null) return;
        underlinePending = false;
        underline.SetVerticesDirty();
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (links.Count == 0 || eventData == null || eventData.button != PointerEventData.InputButton.Left)
            return;
        int k = LinkAt(eventData.position, eventData.pressEventCamera);
        if (k < 0) return;
        try { Application.OpenURL(links[k].url); }
        catch (Exception e) { Debug.LogWarning("[Chat] open link failed: " + e.Message); }
        // Launching a browser can clear the topmost bit; re-assert it once the new window exists.
        StartCoroutine(ReassertTopmost());
    }

    private static void ApplyTopmost()
    {
        var save = SaveLoadHandler.Instance;
        if (save != null && !save.data.isTopmost) return;
        var win = PetWindowBootstrap.Controller;
        if (win != null) win.isTopmost = true;
    }

    private IEnumerator ReassertTopmost()
    {
        yield return new WaitForSecondsRealtime(0.4f);
        ApplyTopmost();
        yield return new WaitForSecondsRealtime(1.2f);
        ApplyTopmost();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (eventData == null) return;
        PetCursor.ShowHand(LinkAt(eventData.position, eventData.pressEventCamera) >= 0);
    }

    public void OnPointerMove(PointerEventData eventData)
    {
        if (eventData == null) return;
        PetCursor.ShowHand(LinkAt(eventData.position, eventData.pressEventCamera) >= 0);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        PetCursor.ShowHand(false);
    }

    private void OnDisable()
    {
        PetCursor.ShowHand(false);
    }

    /// <summary>Index of the link under a screen point, or -1. Only visible glyph boxes count.</summary>
    private int LinkAt(Vector2 screenPoint, Camera eventCamera)
    {
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                rectTransform, screenPoint, eventCamera, out local))
            return -1;

        TextGenerator gen = cachedTextGenerator;
        if (gen == null) return -1;
        gen.PopulateWithErrors(text, GetGenerationSettings(rectTransform.rect.size), gameObject);

        int count = gen.characters.Count;
        float ppu = pixelsPerUnit;
        // Small tolerance so clicking the underline works, but empty bubble area never does.
        float padX = 2f / ppu;
        float padY = 3f / ppu;

        for (int k = 0; k < links.Count; k++)
        {
            LinkSpan span = links[k];
            if (string.IsNullOrEmpty(span.url)) continue;
            for (int c = Mathf.Max(0, span.start); c < Mathf.Min(span.end, count); c++)
            {
                UICharInfo ch = gen.characters[c];
                float x0 = ch.cursorPos.x / ppu;
                float x1 = x0 + ch.charWidth / ppu;
                for (int l = 0; l < gen.lines.Count; l++)
                {
                    UILineInfo line = gen.lines[l];
                    float top = line.topY / ppu;
                    float bottom = (line.topY - line.height) / ppu;
                    if (local.x < x0 - padX || local.x > x1 + padX) continue;
                    if (local.y < bottom - padY || local.y > top + padY) continue;
                    return k;
                }
            }
        }
        return -1;
    }
}
