using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Vector glyph identifiers (paths live in <see cref="PetIcons"/>).</summary>
public enum PetGlyph
{
    Send = 0,
    Trash = 1,
    Pencil = 2,
    Download = 3,
    Plus = 4,
    List = 5,
    Close = 6,
    Image = 7,      // Material Icons "image" (24px path), filled
    Eye = 8,        // reveal a masked credential field
    EyeOff = 9,     // hide it again
    Paperclip = 10  // Material Icons "attach_file" (paperclip), filled
}

/// <summary>
/// Vector icons authored as SVG path data and rasterised at runtime, one texture per
/// (glyph, tint, pixel size), cached.
///
/// Replaces the old hand-drawn 16x16 binary bitmaps, which read as chunky pixel grids next to
/// the text. Every glyph here is a real outline path in a 24x24 view box, so the same shape
/// stays crisp at any zoom - the texture is generated at exactly the device pixel size
/// (fontSize * canvas.scaleFactor), which keeps one texel on one screen pixel no matter how
/// large the pet is.
///
/// Rendering: 4x4 supersampled coverage per pixel, with a distance-to-outline early-out so
/// only the pixels that actually straddle an edge pay for subsampling. Coverage becomes the
/// alpha channel, the tint becomes the RGB. That is what turns a hard 1px staircase into a
/// smooth arc.
///
/// Why antialiased alpha is safe here (it was not, for the rounded plates): a glyph is always
/// drawn on top of an opaque button plate / card, so a 40%-covered edge pixel blends against
/// WHITE, exactly like the UI text beside it. The colour-key window only mangles pixels that
/// blend towards the (3,0,3) key colour, which happens along the panel silhouette - never
/// under an icon.
///
/// Paths are plain SVG <c>d</c> strings (M/L/H/V/C/S/Q/T/A/Z, absolute and relative), so a
/// glyph copied out of iconfont.cn can be dropped in unchanged via <see cref="Define"/>.
/// </summary>
public static class PetIcons
{
    /// <summary>Drawn size in canvas units (the view box is 24, so ink is ~2/3 of this).</summary>
    public const float Size = 20f;

    private const float ViewBox = 24f;
    private const float Stroke = 2.2f;    // 24-unit space; a 20-unit glyph draws it at 1.8px

    private struct Def
    {
        public string path;
        public float stroke;              // 0 => filled path (non-zero winding)
        public Def(string d, float w) { path = d; stroke = w; }
    }

    // Line-icon geometry, 24x24 view box, ink kept inside 2.6..21.4 so the round caps of a
    // 2-unit stroke never clip against the texture edge.
    private static readonly Dictionary<PetGlyph, Def> Defs = new Dictionary<PetGlyph, Def>
    {
        // Paper plane: body + the fold line that makes it read as paper rather than a triangle.
        [PetGlyph.Send] = new Def(
            "M21.2 3.4 L3.2 10.2 L10.4 13.4 L13.6 20.6 Z M21.2 3.4 L13.6 13.4", Stroke),

        // Trash: lid, handle, tapered-in body, two ribs.
        [PetGlyph.Trash] = new Def(
            "M3.6 6.4 H20.4 M9 6.4 V4.2 H15 V6.4 M5.8 6.4 V19.8 H18.2 V6.4 " +
            "M10.2 9.8 V16.6 M13.8 9.8 V16.6", Stroke),

        // Pencil: rotated rectangle, tapered tip, ferrule band parallel to the eraser end.
        [PetGlyph.Pencil] = new Def(
            "M16.6 3.4 L20.6 7.4 L8.6 19.4 L3.4 20.6 L4.6 15.4 Z M13.8 6.2 L17.8 10.2", Stroke),

        // Download: shaft, arrow head, tray.
        [PetGlyph.Download] = new Def(
            "M12 3.6 V15.4 M7.2 10.8 L12 15.6 L16.8 10.8 M4.6 20.2 H19.4", Stroke),

        [PetGlyph.Plus] = new Def("M12 4.4 V19.6 M4.4 12 H19.6", Stroke),

        [PetGlyph.List] = new Def("M4.2 6.8 H19.8 M4.2 12 H19.8 M4.2 17.2 H19.8", Stroke),

        [PetGlyph.Close] = new Def("M6.4 6.4 L17.6 17.6 M17.6 6.4 L6.4 17.6", Stroke),

        // Image / attach: Material Design "image" outline, kept inside the 24x24 view box.
        [PetGlyph.Image] = new Def(
            "M21 19V5c0-1.1-.9-2-2-2H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2z" +
            "M8.5 13.5l2.5 3.01L14.5 12l4.5 6H5l3.5-4.5z", 0f),

        // Eye / eye-with-slash: stroked paths in the same 24x24 view box as the other line icons.
        // Used by the masked credential rows to reveal/hide their value without changing text.
        [PetGlyph.Eye] = new Def(
            "M2.6 12 C5.8 6.8 9.0 4.8 12 4.8 C15 4.8 18.2 6.8 21.4 12 " +
            "C18.2 17.2 15 19.2 12 19.2 C9.0 19.2 5.8 17.2 2.6 12 Z " +
            "M12 9.2 C13.6 9.2 14.8 10.5 14.8 12 C14.8 13.5 13.6 14.8 12 14.8 " +
            "C10.4 14.8 9.2 13.5 9.2 12 C9.2 10.5 10.4 9.2 12 9.2 Z", Stroke),

        // Paperclip (Material Design "attach_file"), used by the composer's upload-attachment key.
        [PetGlyph.Paperclip] = new Def(
            "M16.5 6v11.5c0 2.21-1.79 4-4 4s-4-1.79-4-4V5c0-1.38 1.12-2.5 2.5-2.5s2.5 1.12 2.5 2.5v10.5" +
            "c0 .55-.45 1-1 1s-1-.45-1-1V6H10v9.5c0 1.38 1.12 2.5 2.5 2.5s2.5-1.12 2.5-2.5V5c0-2.21-1.79-4-4-4" +
            "S7 2.79 7 5v12.5c0 3.04 2.46 5.5 5.5 5.5s5.5-2.46 5.5-5.5V6h-1.5z", 0f),

        [PetGlyph.EyeOff] = new Def(
            "M4.2 8.0 C3.3 9.1 2.8 10.4 2.6 12 C5.8 17.2 9.0 19.2 12 19.2 " +
            "C13.3 19.2 14.6 18.8 15.8 18.1 M18.2 15.8 C19.3 14.8 20.4 13.5 21.4 12 " +
            "C18.2 6.8 15 4.8 12 4.8 C10.8 4.8 9.6 5.1 8.5 5.6 M9.4 9.4 " +
            "C10.1 9.1 11.0 9.2 11.7 9.4 M3.8 3.8 L20.2 20.2", Stroke)
    };

    private struct LiveIcon
    {
        public Image image;
        public PetGlyph glyph;
        public Color tint;
        public float size;
    }

    private static readonly Dictionary<PetGlyph, List<Vector2[]>> Geo =
        new Dictionary<PetGlyph, List<Vector2[]>>();
    private static readonly Dictionary<string, Sprite> Cache = new Dictionary<string, Sprite>();
    private static readonly List<LiveIcon> Live = new List<LiveIcon>();

    /// <summary>
    /// Register or replace a glyph from raw SVG path data (24x24 view box), e.g. the <c>d</c>
    /// attribute of an iconfont.cn download. Pass <paramref name="strokeWidth"/> 0 for a filled
    /// (non-zero winding) path.
    /// </summary>
    public static void Define(PetGlyph glyph, string svgPath, float strokeWidth = Stroke)
    {
        Defs[glyph] = new Def(svgPath, strokeWidth);
        Geo.Remove(glyph);
        Cache.Clear();
    }

    /// <summary>
    /// Rebuild every live icon after the canvas scale changed (pet zoom). Same 1:1
    /// texel-per-pixel contract as the rounded plates - see <see cref="PetUIFactory.Density"/>.
    /// </summary>
    public static void SetDensity()
    {
        Cache.Clear();
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var l = Live[i];
            if (l.image == null) { Live.RemoveAt(i); continue; }
            l.image.sprite = Get(l.glyph, l.tint, l.size);
            l.image.color = Color.white;
        }
    }

    /// <summary>Sprite tinted to <paramref name="tint"/>, rasterised for <paramref name="size"/> units.</summary>
    public static Sprite Get(PetGlyph glyph, Color tint, float size = Size)
    {
        Color32 c = tint;
        float density = Mathf.Clamp(PetUIFactory.Density, 0.5f, 3f);
        int px = Mathf.Clamp(Mathf.RoundToInt(size * density), 10, 192);
        string key = (int)glyph + ":" + c.r + "," + c.g + "," + c.b + ":" + px;
        Sprite cached;
        if (Cache.TryGetValue(key, out cached) && cached != null) return cached;

        Def def;
        if (!Defs.TryGetValue(glyph, out def)) def = Defs[PetGlyph.List];
        List<Vector2[]> shapes = Shapes(glyph);

        var tex = new Texture2D(px, px, TextureFormat.RGBA32, false);
        tex.name = "pet-icon-" + glyph;
        // Bilinear (not Point): the texture is generated AT the display size, so sampling stays
        // ~1:1; bilinear only softens the rare sub-pixel shift instead of punching it out into
        // hard texel squares.
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.anisoLevel = 0;

        float scale = px / ViewBox;
        float half = def.stroke * 0.5f;
        bool filled = def.stroke <= 0f;
        float margin = 0.75f / scale;          // distance (viewBox units) covered by one pixel
        var buf = new Color32[px * px];
        var clear = new Color32(0, 0, 0, 0);

        for (int ty = 0; ty < px; ty++)
        {
            for (int tx = 0; tx < px; tx++)
            {
                float cxv = (tx + 0.5f) / scale;
                float cyv = (px - ty - 0.5f) / scale;    // texture is bottom-up, SVG is top-down
                float d = EdgeDist(shapes, cxv, cyv);

                float cov;
                if (filled ? d > margin : Mathf.Abs(d - half) > margin)
                {
                    cov = filled
                        ? (Winding(shapes, cxv, cyv) != 0 ? 1f : 0f)
                        : (d <= half ? 1f : 0f);
                }
                else
                {
                    int hits = 0;
                    for (int sy = 0; sy < 4; sy++)
                    {
                        float vy = (px - ty - (sy + 0.5f) * 0.25f) / scale;
                        for (int sx = 0; sx < 4; sx++)
                        {
                            float vx = (tx + (sx + 0.5f) * 0.25f) / scale;
                            float sd = EdgeDist(shapes, vx, vy);
                            bool ink = filled ? Winding(shapes, vx, vy) != 0 : sd <= half;
                            if (ink) hits++;
                        }
                    }
                    cov = hits / 16f;
                }

                buf[ty * px + tx] = cov <= 0f
                    ? clear
                    : new Color32(c.r, c.g, c.b, (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(cov)));
            }
        }
        tex.SetPixels32(buf);
        tex.Apply(false, true);

        var sprite = Sprite.Create(tex, new Rect(0f, 0f, px, px), new Vector2(0.5f, 0.5f),
                                   100f * density, 0, SpriteMeshType.FullRect);
        sprite.name = tex.name;
        Cache[key] = sprite;
        return sprite;
    }

    /// <summary>Adds a centred, non-raycasting icon Image of <paramref name="size"/> units.</summary>
    public static Image Add(Transform parent, PetGlyph glyph, Color tint, float size = Size)
    {
        var go = new GameObject("Icon_" + glyph, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.sprite = Get(glyph, tint, size);
        img.color = Color.white;                     // colour is baked into the sprite
        img.raycastTarget = false;
        img.preserveAspect = true;
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(size, size);
        rt.anchoredPosition = Vector2.zero;
        if (Live.Count < 512) Live.Add(new LiveIcon { image = img, glyph = glyph, tint = tint, size = size });
        return img;
    }

    public static void Set(Image img, PetGlyph glyph, Color tint)
    {
        if (img == null) return;
        float size = ((RectTransform)img.transform).sizeDelta.x;
        if (size <= 0f) size = Size;
        img.sprite = Get(glyph, tint, size);
        img.color = Color.white;
        for (int i = 0; i < Live.Count; i++)
        {
            if (Live[i].image != img) continue;
            Live[i] = new LiveIcon { image = img, glyph = glyph, tint = tint, size = size };
            return;
        }
        if (Live.Count < 512) Live.Add(new LiveIcon { image = img, glyph = glyph, tint = tint, size = size });
    }

    // ---- geometry ----------------------------------------------------------

    private static List<Vector2[]> Shapes(PetGlyph glyph)
    {
        List<Vector2[]> shapes;
        if (Geo.TryGetValue(glyph, out shapes)) return shapes;
        Def def;
        if (!Defs.TryGetValue(glyph, out def)) def = Defs[PetGlyph.List];
        shapes = ParsePath(def.path);
        Geo[glyph] = shapes;
        return shapes;
    }

    /// <summary>Squared distance from a point to the nearest outline segment.</summary>
    private static float EdgeDist(List<Vector2[]> shapes, float x, float y)
    {
        float best = float.MaxValue;
        var p = new Vector2(x, y);
        for (int s = 0; s < shapes.Count; s++)
        {
            Vector2[] pts = shapes[s];
            if (pts.Length == 1)
            {
                float d0 = (pts[0] - p).sqrMagnitude;
                if (d0 < best) best = d0;
                continue;
            }
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[(i + 1) % pts.Length];
                Vector2 ab = b - a;
                float len = ab.sqrMagnitude;
                float t = len <= 1e-9f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / len);
                float dd = (a + ab * t - p).sqrMagnitude;
                if (dd < best) best = dd;
            }
        }
        return best >= float.MaxValue ? float.MaxValue : Mathf.Sqrt(best);
    }

    /// <summary>Non-zero winding test for filled glyphs.</summary>
    private static int Winding(List<Vector2[]> shapes, float x, float y)
    {
        int w = 0;
        for (int s = 0; s < shapes.Count; s++)
        {
            Vector2[] pts = shapes[s];
            if (pts.Length < 2) continue;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[(i + 1) % pts.Length];
                if (a.y <= y)
                {
                    if (b.y > y)
                    {
                        float cross = (b.x - a.x) * (y - a.y) - (x - a.x) * (b.y - a.y);
                        if (cross > 0f) w++;
                    }
                }
                else if (b.y <= y)
                {
                    float cross = (b.x - a.x) * (y - a.y) - (x - a.x) * (b.y - a.y);
                    if (cross < 0f) w--;
                }
            }
        }
        return w;
    }

    // ---- SVG path parsing --------------------------------------------------

    /// <summary>Splits an SVG <c>d</c> string into flattened polylines (one per subpath).</summary>
    private static List<Vector2[]> ParsePath(string d)
    {
        var shapes = new List<Vector2[]>();
        var cur = new List<Vector2>();
        int i = 0;
        int n = d.Length;
        char cmd = ' ';
        char lastUpper = ' ';
        Vector2 p = Vector2.zero, start = Vector2.zero, ctrl = Vector2.zero;

        while (true)
        {
            Skip(d, ref i);
            if (i >= n) break;

            if (IsCommand(d[i]))
            {
                cmd = d[i];
                i++;
                if (cmd == 'Z' || cmd == 'z')
                {
                    if (cur.Count > 1)
                    {
                        if ((cur[cur.Count - 1] - start).sqrMagnitude > 1e-6f) cur.Add(start);
                        shapes.Add(cur.ToArray());
                    }
                    cur.Clear();
                    p = start;
                    lastUpper = 'Z';
                    continue;
                }
            }
            else if (cmd == 'M' || cmd == 'm')
            {
                cmd = cmd == 'M' ? 'L' : 'l';   // implicit lineto for the pairs after a moveto
            }

            char u = char.ToUpperInvariant(cmd);
            bool rel = char.IsLower(cmd);
            Vector2 origin = p;

            switch (u)
            {
                case 'M':
                {
                    Vector2 m = ReadPt(d, ref i);
                    p = rel ? origin + m : m;
                    start = p;
                    if (cur.Count > 1) shapes.Add(cur.ToArray());
                    cur.Clear();
                    cur.Add(p);
                    cmd = rel ? 'l' : 'L';
                    break;
                }
                case 'L':
                {
                    Vector2 m = ReadPt(d, ref i);
                    p = rel ? origin + m : m;
                    cur.Add(p);
                    break;
                }
                case 'H':
                {
                    float x = ReadNum(d, ref i);
                    p = new Vector2(rel ? origin.x + x : x, origin.y);
                    cur.Add(p);
                    break;
                }
                case 'V':
                {
                    float y = ReadNum(d, ref i);
                    p = new Vector2(origin.x, rel ? origin.y + y : y);
                    cur.Add(p);
                    break;
                }
                case 'C':
                {
                    Vector2 c1 = ReadPt(d, ref i), c2 = ReadPt(d, ref i), e = ReadPt(d, ref i);
                    if (rel) { c1 += origin; c2 += origin; e += origin; }
                    FlattenCubic(cur, origin, c1, c2, e);
                    ctrl = c2;
                    p = e;
                    break;
                }
                case 'S':
                {
                    Vector2 c2 = ReadPt(d, ref i), e = ReadPt(d, ref i);
                    if (rel) { c2 += origin; e += origin; }
                    Vector2 c1 = (lastUpper == 'C' || lastUpper == 'S') ? origin * 2f - ctrl : origin;
                    FlattenCubic(cur, origin, c1, c2, e);
                    ctrl = c2;
                    p = e;
                    break;
                }
                case 'Q':
                {
                    Vector2 qc = ReadPt(d, ref i), e = ReadPt(d, ref i);
                    if (rel) { qc += origin; e += origin; }
                    FlattenQuad(cur, origin, qc, e);
                    ctrl = qc;
                    p = e;
                    break;
                }
                case 'T':
                {
                    Vector2 e = ReadPt(d, ref i);
                    if (rel) e += origin;
                    Vector2 qc = (lastUpper == 'Q' || lastUpper == 'T') ? origin * 2f - ctrl : origin;
                    FlattenQuad(cur, origin, qc, e);
                    ctrl = qc;
                    p = e;
                    break;
                }
                case 'A':
                {
                    float rx = ReadNum(d, ref i), ry = ReadNum(d, ref i), rot = ReadNum(d, ref i);
                    bool large = ReadFlag(d, ref i), sweep = ReadFlag(d, ref i);
                    Vector2 e = ReadPt(d, ref i);
                    if (rel) e += origin;
                    ArcTo(cur, origin, rx, ry, rot, large, sweep, e);
                    p = e;
                    break;
                }
                default:
                    i++;          // unknown command: skip the letter so we cannot spin
                    break;
            }
            lastUpper = u;
        }

        if (cur.Count > 1) shapes.Add(cur.ToArray());
        return shapes;
    }

    private static bool IsCommand(char c)
    {
        switch (c)
        {
            case 'M': case 'm': case 'L': case 'l': case 'H': case 'h': case 'V': case 'v':
            case 'C': case 'c': case 'S': case 's': case 'Q': case 'q': case 'T': case 't':
            case 'A': case 'a': case 'Z': case 'z':
                return true;
        }
        return false;
    }

    private static void Skip(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (c == ' ' || c == ',' || c == '\n' || c == '\r' || c == '\t') i++;
            else break;
        }
    }

    private static float ReadNum(string s, ref int i)
    {
        Skip(s, ref i);
        int from = i;
        if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        if (i < s.Length && s[i] == '.')
        {
            i++;
            while (i < s.Length && char.IsDigit(s[i])) i++;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            int save = i;
            i++;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            if (i < s.Length && char.IsDigit(s[i]))
            {
                while (i < s.Length && char.IsDigit(s[i])) i++;
            }
            else i = save;
        }
        if (i == from) { i++; return 0f; }        // garbage: consume one char and stay safe
        float v;
        float.TryParse(s.Substring(from, i - from), NumberStyles.Float,
                       CultureInfo.InvariantCulture, out v);
        return v;
    }

    private static Vector2 ReadPt(string s, ref int i)
    {
        float x = ReadNum(s, ref i);
        float y = ReadNum(s, ref i);
        return new Vector2(x, y);
    }

    private static bool ReadFlag(string s, ref int i)
    {
        return ReadNum(s, ref i) > 0.5f;
    }

    private static void FlattenCubic(List<Vector2> dst, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        const int steps = 18;
        for (int k = 1; k <= steps; k++)
        {
            float t = k / (float)steps, it = 1f - t;
            dst.Add(it * it * it * p0 + 3f * it * it * t * p1 + 3f * it * t * t * p2 + t * t * t * p3);
        }
    }

    private static void FlattenQuad(List<Vector2> dst, Vector2 p0, Vector2 p1, Vector2 p2)
    {
        const int steps = 14;
        for (int k = 1; k <= steps; k++)
        {
            float t = k / (float)steps, it = 1f - t;
            dst.Add(it * it * p0 + 2f * it * t * p1 + t * t * p2);
        }
    }

    /// <summary>SVG elliptical arc (endpoint parameterisation) as a polyline.</summary>
    private static void ArcTo(List<Vector2> dst, Vector2 p0, float rx, float ry, float rotDeg,
                              bool largeArc, bool sweep, Vector2 p1)
    {
        if (rx <= 0f || ry <= 0f || (p0 - p1).sqrMagnitude < 1e-9f)
        {
            dst.Add(p1);
            return;
        }
        rx = Mathf.Abs(rx);
        ry = Mathf.Abs(ry);
        float phi = rotDeg * Mathf.Deg2Rad;
        float cosP = Mathf.Cos(phi), sinP = Mathf.Sin(phi);
        float dx2 = (p0.x - p1.x) * 0.5f, dy2 = (p0.y - p1.y) * 0.5f;
        float x1 = cosP * dx2 + sinP * dy2;
        float y1 = -sinP * dx2 + cosP * dy2;

        float lambda = (x1 * x1) / (rx * rx) + (y1 * y1) / (ry * ry);
        if (lambda > 1f)
        {
            float sq = Mathf.Sqrt(lambda);
            rx *= sq;
            ry *= sq;
        }

        float num = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
        float den = rx * rx * y1 * y1 + ry * ry * x1 * x1;
        float co = (largeArc == sweep ? -1f : 1f) * Mathf.Sqrt(Mathf.Max(0f, num / den));
        float cxp = co * rx * y1 / ry;
        float cyp = -co * ry * x1 / rx;
        float cx = cosP * cxp - sinP * cyp + (p0.x + p1.x) * 0.5f;
        float cy = sinP * cxp + cosP * cyp + (p0.y + p1.y) * 0.5f;

        float ux = (x1 - cxp) / rx, uy = (y1 - cyp) / ry;
        float vx = (-x1 - cxp) / rx, vy = (-y1 - cyp) / ry;
        float t1 = Mathf.Atan2(uy, ux);
        float dt = Mathf.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
        if (!sweep && dt > 0f) dt -= Mathf.PI * 2f;
        else if (sweep && dt < 0f) dt += Mathf.PI * 2f;

        int segs = Mathf.Max(6, Mathf.CeilToInt(Mathf.Abs(dt) / (Mathf.PI / 12f)));
        for (int k = 1; k <= segs; k++)
        {
            float t = t1 + dt * k / segs;
            float ct = Mathf.Cos(t), st = Mathf.Sin(t);
            dst.Add(new Vector2(cx + rx * ct * cosP - ry * st * sinP,
                                cy + rx * ct * sinP + ry * st * cosP));
        }
    }
}
