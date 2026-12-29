using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using System.Collections.Generic;

/// <summary>
/// Runtime uGUI builder. Everything is created in code so the pet UI needs no
/// prefabs, sprites or TMP font assets (uses an OS font for CJK).
///
/// Visual language: light "frosted card" surfaces on a white panel, hairline
/// borders, one violet accent, soft two-layer shadows, 9-sliced rounded corners
/// generated at runtime.
/// </summary>
public static class PetUIFactory
{
    // ---- palette (light) ---------------------------------------------------
    public static readonly Color PanelBg = new Color(0.988f, 0.988f, 0.992f, 0.985f);
    public static readonly Color CardBg = new Color(1f, 1f, 1f, 1f);
    public static readonly Color FieldBg = new Color(1f, 1f, 1f, 1f);
    public static readonly Color FieldBorder = new Color(0.067f, 0.067f, 0.102f, 0.16f);
    public static readonly Color RowBg = new Color(0.945f, 0.945f, 0.957f, 1f);
    public static readonly Color Accent = new Color(0.431f, 0.337f, 0.973f, 1f);
    public static readonly Color AccentSoft = new Color(0.431f, 0.337f, 0.973f, 0.13f);
    public static readonly Color Danger = new Color(0.898f, 0.263f, 0.302f, 1f);
    public static readonly Color DangerSoft = new Color(0.898f, 0.263f, 0.302f, 0.11f);
    public static readonly Color Ok = new Color(0.090f, 0.651f, 0.451f, 1f);
    public static readonly Color TextMain = new Color(0.114f, 0.114f, 0.149f, 1f);
    public static readonly Color TextDim = new Color(0.443f, 0.443f, 0.502f, 1f);
    public static readonly Color TextFaint = new Color(0.655f, 0.655f, 0.702f, 1f);
    public static readonly Color HairlineColor = new Color(0.067f, 0.067f, 0.102f, 0.105f);
    public static readonly Color BorderColor = new Color(0.067f, 0.067f, 0.102f, 0.10f);
    public static readonly Color KnobOff = new Color(0.067f, 0.067f, 0.102f, 0.17f);

    // ---- metrics -----------------------------------------------------------
    /// <summary>
    /// Global UI enlargement applied on top of the pet-size-derived canvas scale. Every UI
    /// metric in this file (panel, rows, radii, font sizes) is in canvas units, so boosting
    /// canvas.scaleFactor by this factor scales text, cards and controls by the SAME ratio
    /// instead of stretching them independently.
    /// </summary>
    public const float UIScaleBoost = 1.18f;

    public const float PanelWidth = 356f;
    // Safety ceiling only: the card actually sizes to its content. The old 472 clipped the
    // settings footer buttons in half because the rows alone already needed more than that.
    public const float PanelMaxHeight = 760f;
    public const float PanelMargin = 8f;
    public const float RowH = 32f;
    public const float Pad = 16f;

    private static Font _font;

    public static Font UIFont
    {
        get
        {
            if (_font == null)
            {
                _font = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Segoe UI", "Arial" }, 16);
                if (_font == null) _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }
            return _font;
        }
    }

    // ---- sprite generation -------------------------------------------------
    private static readonly Dictionary<string, Sprite> _roundCache = new Dictionary<string, Sprite>();
    private static readonly Dictionary<string, Sprite> _frameCache = new Dictionary<string, Sprite>();
    private static readonly Dictionary<string, Sprite> _bubbleCache = new Dictionary<string, Sprite>();

    /// <summary>
    /// Device pixels per canvas unit (== canvas.scaleFactor). The 9-slice corners are generated
    /// at exactly this density so they are drawn 1 texture texel -> 1 screen pixel.
    ///
    /// Why this matters: a sliced corner is rendered at (radius * scaleFactor) screen pixels but
    /// a texture generated at 1x only carries `radius` texels, so it is magnified and, with
    /// Point filtering (mandatory here, see NewTex), every texel becomes a visible square - the
    /// staircase the user sees on card corners and switch pills, worst when the pet is zoomed
    /// (scaleFactor grows with the pet size).
    /// </summary>
    private static float density = 1f;
    public static float Density { get { return density; } }

    private struct SpriteUser
    {
        public Image image;
        public int radius;
        public int thickness;
        public bool frame;
        public int bubble;               // 0 = round plate, 1 = user bubble, 2 = assistant bubble
    }

    private static readonly List<SpriteUser> spriteUsers = new List<SpriteUser>();

    /// <summary>
    /// Re-generate every rounded sprite when the canvas resolution changes (pet zoom), because
    /// the texel/pixel ratio is what makes the corners crisp. 10% tolerance: a rebuild inside a
    /// zoom animation every frame would hitch, and a 10% mismatch is invisible.
    /// </summary>
    public static void SetDensity(float d)
    {
        if (d < 0.3f || float.IsNaN(d)) return;
        d = Mathf.Clamp(d, 0.5f, 3f);
        // A 10% tolerance used to leave the corner textures up to 10% off the real canvas
        // scale, so 9-slice corners were minified/magnified by Point sampling (= jagged edges).
        // 3% keeps the rebuild cheap during a zoom animation while staying effectively 1:1.
        if (spriteUsers.Count > 0 && Mathf.Abs(d - density) / density < 0.03f) return;
        density = d;
        _roundCache.Clear();
        _frameCache.Clear();
        _bubbleCache.Clear();
        // Icons are rasterised at fontSize * density too, so they must be regenerated with the
        // plates - otherwise the vector glyphs would be resampled (and go soft) on zoom.
        PetIcons.SetDensity();
        for (int i = spriteUsers.Count - 1; i >= 0; i--)
        {
            var u = spriteUsers[i];
            if (u.image == null) { spriteUsers.RemoveAt(i); continue; }
            if (u.bubble != 0) u.image.sprite = BubbleSprite(u.radius, u.bubble == 1);
            else u.image.sprite = u.frame ? RoundFrame(u.radius, u.thickness) : Round(u.radius);
        }
    }

    /// <summary>Assigns a rounded sprite and remembers the image so a density change can refresh it.</summary>
    private static void UseSprite(Image img, int radius, bool frame, int thickness = 1)
    {
        if (img == null) return;
        img.sprite = frame ? RoundFrame(radius, thickness) : Round(radius);
        img.type = Image.Type.Sliced;
        if (spriteUsers.Count < 4096)
            spriteUsers.Add(new SpriteUser { image = img, radius = radius, thickness = thickness, frame = frame });
    }

    /// <summary>Assigns a chat-bubble sprite with one square corner (1=user, 2=assistant).</summary>
    private static void UseBubbleSprite(Image img, int radius, bool userSide)
    {
        if (img == null) return;
        img.sprite = BubbleSprite(radius, userSide);
        img.type = Image.Type.Sliced;
        if (spriteUsers.Count < 4096)
            spriteUsers.Add(new SpriteUser { image = img, radius = radius, bubble = userSide ? 1 : 2 });
    }

    /// <summary>
    /// 9-sliced bubble: three rounded corners and one square corner — bottom-right for the
    /// user, bottom-left for the assistant. The square corner is a radius-0 corner in the
    /// same area-sampled texture, so it stays crisp at every zoom/density.
    /// </summary>
    public static Sprite BubbleSprite(int radius, bool userSide)
    {
        radius = Mathf.Clamp(radius, 1, 64);
        bool hardEdge = PetWindowBootstrap.OwnsTransparency;
        float rPx = radius * density;
        int size = Mathf.Max(6, Mathf.RoundToInt((radius * 2f + 4f) * density));
        float border = Mathf.Clamp(rPx, 1f, size * 0.5f);
        string key = size + ":" + Mathf.RoundToInt(border * 100f) + ":" +
                     (hardEdge ? 1 : 0) + ":" + (userSide ? "u" : "a");
        Sprite cached;
        if (_bubbleCache.TryGetValue(key, out cached) && cached != null) return cached;

        var tex = NewTex(size, "bubble" + key);
        var pixels = new Color32[size * size];
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float a = BubbleCoverage4(x, y, half, rPx, userSide);
                if (hardEdge) a = OrderedDither(a, x, y);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        var sprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f),
            100f * density, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        sprite.name = tex.name;
        _bubbleCache[key] = sprite;
        return sprite;
    }

    /// <summary>9-sliced rounded-rect sprite with the given corner radius (cached).</summary>
    public static Sprite Round(int radius)
    {
        radius = Mathf.Clamp(radius, 1, 64);
        bool hardEdge = PetWindowBootstrap.OwnsTransparency;
        float rPx = radius * density;                    // corner radius in TEXTURE texels
        int size = Mathf.Max(6, Mathf.RoundToInt((radius * 2f + 4f) * density));
        // The 9-slice border is a FLOAT: uGUI maps exactly `border` texels onto `radius`
        // canvas units (= rPx screen pixels). Rounding it to an int used to minify/magnify
        // the corner by up to half a texel, and with Point filtering that shows up as an
        // uneven, jagged arc. Keeping it exact makes texel:pixel exactly 1:1.
        float border = Mathf.Clamp(rPx, 1f, size * 0.5f);
        string cacheKey = size + ":" + Mathf.RoundToInt(border * 100f) + ":" + (hardEdge ? 1 : 0);
        Sprite cached;
        if (_roundCache.TryGetValue(cacheKey, out cached) && cached != null) return cached;

        // In the colour-key window there is no alpha channel: every non-key pixel is composited
        // fully opaque. A sprite's antialiased edge (alpha 1..254) therefore blends with the
        // (3,0,3) key colour and lands on screen as a dark grey fringe - the black outline seen
        // around every rounded button. So the edge must stay BINARY (pure white or fully
        // transparent, which the key then removes).
        //
        // The old code binarised a one-texel distance band with a single 0.5 threshold, which
        // quantises a circular arc into a hard 1px staircase. Two changes make it read smooth:
        //   1) compute the true covered AREA of each device pixel with 4x4 sub-samples;
        //   2) convert that coverage into a stable ordered (Bayer 8x8) dot pattern instead of
        //      a single threshold. The eye integrates the pattern as an antialiased arc while
        //      every pixel is still fully opaque or fully keyed - no dark rim, no blend.
        // canvas.pixelPerfect (set in CreateCanvas) phase-locks the pattern to screen pixels.

        var tex = NewTex(size, "round" + cacheKey);
        var pixels = new Color32[size * size];
        float half = size * 0.5f;
        float inner = half - rPx;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float a = RoundCoverage4(x, y, half, inner, rPx);
                if (hardEdge) a = OrderedDither(a, x, y);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        // pixelsPerUnit = 100 * density: 9-slice borders are expressed in canvas units as
        // borderTexels / (ppu / canvas.referencePixelsPerUnit), so this keeps the radius at
        // `radius` units while the texture carries `radius * density` texels.
        var sprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f),
            100f * density, 0, SpriteMeshType.FullRect, new Vector4(border, border, border, border));
        sprite.name = tex.name;
        _roundCache[cacheKey] = sprite;
        return sprite;
    }

    /// <summary>
    /// 9-sliced <em>outline</em> of a rounded rect: transparent inside, a crisp
    /// 1px ring on the boundary. Used for card / field borders so they stay sharp
    /// at any size instead of being smeared by an inner image.
    /// </summary>
    public static Sprite RoundFrame(int radius, int thickness = 1)
    {
        bool hardEdge = PetWindowBootstrap.OwnsTransparency;
        float outsetPx = (radius + thickness) * density;
        float ringPx = Mathf.Max(1f, thickness * density);
        int size = Mathf.Max(6, Mathf.RoundToInt((radius + thickness) * 2f * density) + 4);
        float border = Mathf.Clamp(outsetPx, 1f, size * 0.5f);
        string key = size + ":" + Mathf.RoundToInt(border * 100f) + ":" +
                     Mathf.RoundToInt(ringPx * 100f) + ":" + (hardEdge ? 1 : 0);
        Sprite cached;
        if (_frameCache.TryGetValue(key, out cached) && cached != null) return cached;

        var tex = NewTex(size, "frame" + key);
        var pixels = new Color32[size * size];
        float half = size * 0.5f;
        float inner = half - outsetPx;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // Area-sampled ring coverage keeps the 1px hairline's arc geometrically exact.
                // Unlike the filled corner this one stays hard-thresholded: dithering a ring
                // only 1-2 texels wide would break it into a dotted line.
                float a = RingCoverage4(x, y, half, inner, outsetPx, ringPx);
                if (hardEdge) a = a >= 0.5f ? 1f : 0f;
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        var sprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f),
            100f * density, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        sprite.name = tex.name;
        _frameCache[key] = sprite;
        return sprite;
    }

    /// <summary>Distance from a point to the rounded-rect corner centre, 0 inside the body.</summary>
    private static float CornerDist(float px, float py, float half, float inner)
    {
        float dx = Mathf.Max(0f, Mathf.Abs(px - half) - inner);
        float dy = Mathf.Max(0f, Mathf.Abs(py - half) - inner);
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Fraction of one texel covered by the filled rounded rect (4x4 area sampling).</summary>
    private static float RoundCoverage4(int x, int y, float half, float inner, float radius)
    {
        const int n = 4;
        const float step = 1f / n;
        float hits = 0f;
        for (int sy = 0; sy < n; sy++)
        {
            float py = y + (sy + 0.5f) * step;
            for (int sx = 0; sx < n; sx++)
            {
                float px = x + (sx + 0.5f) * step;
                if (CornerDist(px, py, half, inner) <= radius) hits += 1f;
            }
        }
        return hits / (n * n);
    }

    /// <summary>
    /// Fraction of one texel covered by a bubble with one square corner. Texture y grows upward,
    /// so bottom-right is x≥half,y&lt;half (user) and bottom-left is x&lt;half,y&lt;half (pet).
    /// </summary>
    private static float BubbleCoverage4(int x, int y, float half, float radius, bool userSide)
    {
        const int n = 4;
        const float step = 1f / n;
        float hits = 0f;
        for (int sy = 0; sy < n; sy++)
        {
            float py = y + (sy + 0.5f) * step;
            for (int sx = 0; sx < n; sx++)
            {
                float px = x + (sx + 0.5f) * step;
                bool right = px >= half;
                bool top = py >= half;
                bool square = userSide ? (right && !top) : (!right && !top);
                float r = square ? 0f : radius;
                float inner = half - r;
                float dx = Mathf.Max(0f, Mathf.Abs(px - half) - inner);
                float dy = Mathf.Max(0f, Mathf.Abs(py - half) - inner);
                if (Mathf.Sqrt(dx * dx + dy * dy) <= r) hits += 1f;
            }
        }
        return hits / (n * n);
    }

    /// <summary>Fraction of one texel covered by the rounded outline ring.</summary>
    private static float RingCoverage4(int x, int y, float half, float inner, float outset, float ring)
    {
        const int n = 4;
        const float step = 1f / n;
        float hits = 0f;
        for (int sy = 0; sy < n; sy++)
        {
            float py = y + (sy + 0.5f) * step;
            for (int sx = 0; sx < n; sx++)
            {
                float px = x + (sx + 0.5f) * step;
                float d = outset - CornerDist(px, py, half, inner);   // >0 inside the shape
                if (d >= 0f && d <= ring) hits += 1f;
            }
        }
        return hits / (n * n);
    }

    // Ordered 8x8 Bayer thresholds. Turning coverage into THIS fixed dot pattern keeps the
    // edge binary (required by the colour key) while the eye sees a continuous grey ramp.
    // 64 levels instead of 16 matter for tiny radii: the toggle knob is only ~9 texels across,
    // where a 4x4 pattern reads as chunky speckles rather than a smooth circle. A stable
    // pattern also avoids the shimmering a random dither would add while dragging.
    private static readonly int[] Bayer8 =
    {
         0, 32,  8, 40,  2, 34, 10, 42,
        48, 16, 56, 24, 50, 18, 58, 26,
        12, 44,  4, 36, 14, 46,  6, 38,
        60, 28, 52, 20, 62, 30, 54, 22,
         3, 35, 11, 43,  1, 33,  9, 41,
        51, 19, 59, 27, 49, 17, 57, 25,
        15, 47,  7, 39, 13, 45,  5, 37,
        63, 31, 55, 23, 61, 29, 53, 21
    };

    private static float OrderedDither(float coverage, int x, int y)
    {
        float threshold = (Bayer8[(y & 7) * 8 + (x & 7)] + 0.5f) / 64f;
        return coverage > threshold ? 1f : 0f;
    }

    private static Texture2D NewTex(int size, string name)
    {
        // Point, not Bilinear, in the colour-key window: even with a binarised sprite, bilinear
        // sampling would interpolate a transparent and an opaque texel into a half-transparent
        // one when the 9-slice is stretched, reintroducing the dark fringe along rounded corners.
        return new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = PetWindowBootstrap.OwnsTransparency ? FilterMode.Point : FilterMode.Bilinear,
            name = name
        };
    }

    /// <summary>
    /// Colour-key windows have no per-pixel alpha: a translucent colour blends with the (3,0,3)
    /// key and lands as a dark, unkeyed tint. Flatten it onto white so it keeps its intended
    /// lightness as a fully opaque pixel. The alpha path keeps the original translucent colour.
    /// </summary>
    public static Color KeyFlat(Color c)
    {
        if (!PetWindowBootstrap.OwnsTransparency || c.a >= 1f) return c;
        float a = c.a;
        return new Color(c.r * a + (1f - a), c.g * a + (1f - a), c.b * a + (1f - a), 1f);
    }

    private static Image RoundedGraphic(GameObject go, int radius, Color color)
    {
        var img = go.GetComponent<Image>();
        if (img == null) img = go.AddComponent<Image>();
        UseSprite(img, radius, false);
        img.color = KeyFlat(color);
        return img;
    }

    /// <summary>Adds a 1px rounded border as a child on top of the background.</summary>
    private static void AddBorder(RectTransform parent, int radius, Color color, int thickness = 1)
    {
        if (PetWindowBootstrap.OwnsTransparency && color.a < 1f)
        {
            // No alpha in a colour-key window: a 10%-opacity dark hairline would composite as
            // solid near-black. Flatten it onto white so it stays a hairline.
            float a = color.a;
            color = new Color(color.r * a + (1f - a), color.g * a + (1f - a),
                              color.b * a + (1f - a), 1f);
        }
        var go = new GameObject("Border", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        go.transform.SetAsFirstSibling();
        var img = go.GetComponent<Image>();
        UseSprite(img, radius, true, thickness);
        img.color = color;
        img.raycastTarget = false;
        // Never let a layout group treat the decorative ring as a content child.
        go.AddComponent<LayoutElement>().ignoreLayout = true;
        Stretch((RectTransform)go.transform, 0f, 0f, 0f, 0f);
    }

    /// <summary>Two stacked shadows give a softer falloff than a single one.</summary>
    public static void AddShadow(Graphic graphic, float alpha = 0.14f, float y = -4f, float spread = 0f)
    {
        // A colour-keyed window has no per-pixel alpha: DWM discards it and composites every
        // non-key pixel as fully opaque. A translucent near-black shadow therefore lands on the
        // backbuffer as a solid (5,2,9) strip - the hard black underline seen under every button.
        // In that mode build the shadow from opaque light greys instead; they read as a soft
        // drop shadow and survive the key composite unchanged. The plugin's alpha path keeps the
        // original translucent shadow.
        bool opaqueWindow = PetWindowBootstrap.OwnsTransparency;
        // Colour-key has no alpha: the "shadow" can only be a solid grey copy of the whole
        // shape, offset a few pixels, which reads as a hard grey slab under EVERY plate,
        // knob, handle and button. Flat UI is wanted here - emit nothing in that mode.
        // The alpha path keeps the real translucent shadow.
        if (opaqueWindow) return;
        var near = graphic.gameObject.AddComponent<Shadow>();
        near.effectColor = opaqueWindow
            ? new Color(0.86f, 0.86f, 0.88f, 1f)
            : new Color(0.08f, 0.07f, 0.14f, alpha);
        near.effectDistance = new Vector2(spread, y);
        near.useGraphicAlpha = !opaqueWindow;

        var far = graphic.gameObject.AddComponent<Shadow>();
        far.effectColor = opaqueWindow
            ? new Color(0.93f, 0.93f, 0.95f, 1f)
            : new Color(0.08f, 0.07f, 0.14f, alpha * 0.55f);
        far.effectDistance = new Vector2(spread, y - 5f);
        far.useGraphicAlpha = !opaqueWindow;
    }

    private static float Luminance(Color c) { return 0.299f * c.r + 0.587f * c.g + 0.114f * c.b; }

    private static Color HoverOf(Color c)
    {
        bool darkSurface = Luminance(c) < 0.5f;
        return Color.Lerp(c, darkSurface ? Color.white : Color.black, darkSurface ? 0.13f : 0.06f);
    }

    private static Color PressOf(Color c)
    {
        bool darkSurface = Luminance(c) < 0.5f;
        return Color.Lerp(c, darkSurface ? Color.white : Color.black, darkSurface ? 0.04f : 0.13f);
    }

    // ---- canvas ------------------------------------------------------------
    public static Canvas CreateCanvas(string name, int sortOrder = 100)
    {
        var go = new GameObject(name);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortOrder;
        // Snap uGUI vertices to the device pixel grid. Without it a Text glyph lands on a
        // fractional pixel and the dynamic-font atlas (bilinear) is resampled twice - the
        // blurry grey Chinese text - and Point-filtered corner textures sample a shifted
        // texel, making the rounded edges uneven. Also phase-locks the Bayer dither pattern.
        canvas.pixelPerfect = true;

        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(380f, 540f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        // Match HEIGHT: growing the window sideways (to park a panel next to the pet)
        // must not rescale the UI, otherwise the layout shifts every time a panel opens.
        scaler.matchWidthOrHeight = 1f;

        go.AddComponent<GraphicRaycaster>();

        if (Object.FindObjectOfType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }
        return canvas;
    }

    // ---- containers --------------------------------------------------------
    /// <summary>Rounded surface with a hairline border and a soft drop shadow.</summary>
    public static RectTransform Panel(Transform parent, string name, Color? bg = null, int radius = 18, Color? border = null)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var img = RoundedGraphic(go, radius, bg ?? PanelBg);
        AddShadow(img);
        if (border.HasValue) AddBorder((RectTransform)go.transform, radius, border.Value);
        return (RectTransform)go.transform;
    }

    /// <summary>Inner card / grouped block (subtle border, no shadow).</summary>
    public static RectTransform Card(Transform parent, string name, int radius = 12,
        Color? bg = null, Color? border = null)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var img = RoundedGraphic(go, radius, bg ?? CardBg);
        img.raycastTarget = false;
        if (border.HasValue) AddBorder((RectTransform)go.transform, radius, border.Value);
        return (RectTransform)go.transform;
    }

    /// <summary>
    /// Chat bubble plate: rounded on three corners, square on the tail corner (user: bottom-right,
    /// assistant: bottom-left). No border/shadow — the bubble colour itself carries the tone.
    /// </summary>
    public static RectTransform Bubble(Transform parent, string name, Color bg, bool userSide, int radius = 12)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        UseBubbleSprite(img, radius, userSide);
        img.color = KeyFlat(bg);
        img.raycastTarget = false;
        return (RectTransform)go.transform;
    }

    public static Image Hairline(Transform parent, float height = 1f)
    {
        var go = new GameObject("Hairline", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.color = KeyFlat(HairlineColor);
        img.raycastTarget = false;
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(0f, height);
        return img;
    }

    // ---- text --------------------------------------------------------------
    public static Text Label(Transform parent, string text, int size = 13,
        Color? color = null, TextAnchor anchor = TextAnchor.UpperLeft, bool wrap = true, bool bold = false)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        var t = go.GetComponent<Text>();
        t.font = UIFont;
        t.fontSize = size;
        t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        t.text = text;
        t.color = color ?? TextMain;
        t.alignment = anchor;
        t.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.supportRichText = true;
        t.raycastTarget = false;
        return t;
    }

    /// <summary>
    /// Rich chat label: same look as <see cref="Label"/> but supports clickable underlined links.
    /// </summary>
    public static PetRichText RichLabel(Transform parent, string text, int size = 13,
        Color? color = null, TextAnchor anchor = TextAnchor.UpperLeft, bool wrap = true)
    {
        var go = new GameObject("RichText", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<PetRichText>();
        t.font = UIFont;
        t.fontSize = size;
        t.text = text;
        t.color = color ?? TextMain;
        t.alignment = anchor;
        t.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.supportRichText = true;
        // Links are hit-tested by the label itself.
        t.raycastTarget = true;
        return t;
    }

    /// <summary>
    /// Shows the OS hand pointer while hovered over any clickable widget. Every panel button
    /// goes through the factories here, so attaching the cursor hook once at creation covers
    /// all of them (including dynamically rebuilt rows and dropdown options).
    /// </summary>
    public static void HandCursor(GameObject go)
    {
        if (go == null) return;
        var hover = go.GetComponent<PetCursorHover>();
        if (hover == null) hover = go.AddComponent<PetCursorHover>();
        hover.kind = PetCursor.Kind.Hand;
    }

    public static Button Btn(Transform parent, string label, UnityAction onClick,
        int fontSize = 13, Color? bg = null, Color? textColor = null, int radius = 9, Color? border = null)
    {
        var baseColor = bg ?? RowBg;
        var go = new GameObject("Btn_" + label, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = RoundedGraphic(go, radius, Color.white);   // tinted by the ColorBlock below

        var btn = go.AddComponent<Button>();
        HandCursor(go);
        btn.targetGraphic = img;
        var colors = btn.colors;
        colors.normalColor = baseColor;
        colors.highlightedColor = HoverOf(baseColor);
        colors.pressedColor = PressOf(baseColor);
        colors.selectedColor = colors.normalColor;
        colors.disabledColor = new Color(baseColor.r, baseColor.g, baseColor.b, baseColor.a * 0.4f);
        colors.colorMultiplier = 1f;
        colors.fadeDuration = 0.07f;
        btn.colors = colors;
        // Registered before the caller's handler so the click is audible immediately, even
        // when the handler closes the panel (the audio host is DontDestroyOnLoad).
        btn.onClick.AddListener(PetAudio.Click);
        if (onClick != null) btn.onClick.AddListener(onClick);
        if (border.HasValue) AddBorder((RectTransform)go.transform, radius, border.Value);

        var text = Label(go.transform, label, fontSize, textColor ?? TextMain, TextAnchor.MiddleCenter, false);
        Stretch((RectTransform)text.transform, 9f, 2f, 9f, 2f);
        return btn;
    }

    /// <summary>Filled accent button (primary action).</summary>
    public static Button PrimaryBtn(Transform parent, string label, UnityAction onClick, int fontSize = 13)
    {
        return Btn(parent, label, onClick, fontSize, Accent, Color.white);
    }

    /// <summary>Outlined "secondary" button: white fill with a hairline border.</summary>
    public static Button GhostBtn(Transform parent, string label, UnityAction onClick,
        int fontSize = 12, Color? textColor = null, int radius = 9)
    {
        return Btn(parent, label, onClick, fontSize, Color.white, textColor ?? TextMain, radius, BorderColor);
    }

    /// <summary>
    /// Square, borderless icon button (the panel close "×"). No plate at rest - just the
    /// glyph - with a faint grey wash on hover/press so it still feels clickable.
    /// The background Image stays alpha 0: uGUI hit-tests the rect, not the pixels.
    /// </summary>
    public static Button IconBtn(Transform parent, string glyph, UnityAction onClick, float size = 28f)
    {
        return IconButtonCore(parent, glyph, null, onClick, size);
    }

    /// <summary>Same skin as <see cref="IconBtn"/>, but with a vector glyph instead of a character.</summary>
    public static Button CloseBtn(Transform parent, UnityAction onClick, float size = 28f)
    {
        return IconButtonCore(parent, null, PetGlyph.Close, onClick, size);
    }

    private static Button IconButtonCore(Transform parent, string glyph, PetGlyph? vector,
                                         UnityAction onClick, float size)
    {
        string name = vector.HasValue ? "IconBtn_" + vector.Value : "IconBtn_" + glyph;
        int radius = Mathf.RoundToInt(size * 0.34f);
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = RoundedGraphic(go, radius, Color.white);   // tinted by the ColorBlock

        var btn = go.AddComponent<Button>();
        HandCursor(go);
        btn.targetGraphic = img;
        var colors = btn.colors;
        colors.normalColor = new Color(1f, 1f, 1f, 0f);
        colors.highlightedColor = new Color(0.30f, 0.30f, 0.36f, 0.09f);
        colors.pressedColor = new Color(0.30f, 0.30f, 0.36f, 0.16f);
        colors.selectedColor = colors.normalColor;
        colors.disabledColor = colors.normalColor;
        colors.colorMultiplier = 1f;
        colors.fadeDuration = 0.1f;
        btn.colors = colors;
        btn.onClick.AddListener(PetAudio.Click);
        if (onClick != null) btn.onClick.AddListener(onClick);

        if (vector.HasValue)
        {
            // Kept well inside the (invisible) plate so the wash still frames the glyph, and so
            // every antialiased edge pixel blends against the opaque card behind the button.
            PetIcons.Add(go.transform, vector.Value, TextDim, Mathf.Round(size * 0.52f));
        }
        else
        {
            var text = Label(go.transform, glyph, 17, TextDim, TextAnchor.MiddleCenter, false);
            Stretch((RectTransform)text.transform, 0f, 0f, 0f, 0f);
        }

        // One LayoutElement only: FixedWidth already creates it, and a second copy would
        // fight over the row's min/preferred sizes.
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.minWidth = size;
        le.preferredWidth = size;
        le.flexibleWidth = 0f;
        le.minHeight = size;
        le.preferredHeight = size;
        le.flexibleHeight = 0f;
        ((RectTransform)go.transform).sizeDelta = new Vector2(size, size);
        return btn;
    }

    /// <summary>
    /// Icon-only action button (fixed square) whose caption appears on hover. Used where a
    /// word would eat the whole row — history entries, destructive actions, the send key.
    /// The glyph is a vector path rasterised by <see cref="PetIcons"/>; it is sized relative to
    /// the plate so the same call reads correctly at 24px (history rows) and 32px (toolbar).
    /// </summary>
    public static PetIconButton IconAction(Transform parent, PetGlyph glyph, string hint, UnityAction onClick,
        float size = 28f, Color? color = null, Color? bg = null, bool danger = false, string armedHint = null,
        float width = 0f)
    {
        // Destructive actions keep a white plate and a red glyph: a permanently pink button
        // shouts louder than the three quiet ones beside it.
        Color fg = color ?? (danger ? Danger : (bg.HasValue ? Color.white : TextDim));
        Color plate = bg ?? Color.white;
        Color? border = danger ? new Color(Danger.r, Danger.g, Danger.b, 0.22f)
                               : (bg.HasValue ? (Color?)null : BorderColor);

        // width > size turns the square into a pill (the send key): the radius has to follow the
        // short side, otherwise the 9-slice keeps square-ish corners on a wide plate.
        bool pill = width > size + 0.5f;
        float w = pill ? width : size;
        int radius = pill ? Mathf.RoundToInt(size * 0.5f) : Mathf.RoundToInt(size * 0.32f);

        var btn = Btn(parent, "", onClick, 10, plate, fg, radius, border);
        btn.name = "IconBtn_" + glyph;

        var icon = PetIcons.Add(btn.transform, glyph, fg, Mathf.Round(Mathf.Clamp(size * 0.66f, 12f, 21f)));

        var le = btn.gameObject.GetComponent<LayoutElement>();
        if (le == null) le = btn.gameObject.AddComponent<LayoutElement>();
        le.minWidth = w;
        le.preferredWidth = w;
        le.flexibleWidth = 0f;
        le.minHeight = size;
        le.preferredHeight = size;
        le.flexibleHeight = 0f;
        ((RectTransform)btn.transform).sizeDelta = new Vector2(w, size);

        var ctl = btn.gameObject.AddComponent<PetIconButton>();
        ctl.Bind(btn, icon, btn.GetComponentInChildren<Text>(), glyph, fg, hint, armedHint,
                 false, Danger);
        return ctl;
    }

    /// <summary>Icon + caption button (toolbar): glyph on the left, text left-aligned after it.</summary>
    public static PetIconButton IconTextAction(Transform parent, PetGlyph glyph, string text, string hint,
        UnityAction onClick, float width = 80f, bool danger = false)
    {
        Color fg = danger ? Danger : TextMain;
        var btn = Btn(parent, "", onClick, 12, danger ? DangerSoft : Color.white, fg, 9,
                      danger ? new Color(Danger.r, Danger.g, Danger.b, 0.18f) : BorderColor);
        btn.name = "IconText_" + glyph;

        var label = btn.GetComponentInChildren<Text>();
        if (label != null)
        {
            label.text = text;
            label.alignment = TextAnchor.MiddleLeft;
            PetUIFactory.Stretch((RectTransform)label.transform, 30f, 2f, 8f, 2f);
        }

        var icon = PetIcons.Add(btn.transform, glyph, danger ? Danger : TextDim, 16f);
        var irt = (RectTransform)icon.transform;
        irt.anchorMin = irt.anchorMax = new Vector2(0f, 0.5f);
        irt.anchoredPosition = new Vector2(17f, 0f);

        FixedWidth(btn.gameObject, width);

        var ctl = btn.gameObject.AddComponent<PetIconButton>();
        ctl.Bind(btn, icon, label, glyph, danger ? Danger : TextDim, hint, null, true, Danger);
        return ctl;
    }

    /// <summary>
    /// Wraps <paramref name="child"/> in a fixed-height row so a parent layout
    /// group with childControlHeight cannot stretch it vertically.
    /// </summary>
    public static RectTransform KeepHeight(Transform parent, float height, float width)
    {
        var wrap = Row(parent, height, 0f, false, false);
        FixedWidth(wrap.gameObject, width);
        return wrap;
    }

    public static InputField Input(Transform parent, string placeholder, bool password = false)
    {
        var go = new GameObject("Input", typeof(RectTransform), typeof(Image), typeof(InputField));
        go.transform.SetParent(parent, false);
        var fieldBg = RoundedGraphic(go, 10, FieldBg);

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(go.transform, false);
        var text = textGo.GetComponent<Text>();
        text.font = UIFont;
        text.fontSize = 13;
        text.color = TextMain;
        text.alignment = TextAnchor.MiddleLeft;
        text.supportRichText = false;
        text.raycastTarget = false;
        Stretch((RectTransform)textGo.transform, 11f, 3f, 11f, 3f);

        var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(Text));
        phGo.transform.SetParent(go.transform, false);
        var ph = phGo.GetComponent<Text>();
        ph.font = UIFont;
        ph.fontSize = 13;
        ph.color = TextFaint;
        ph.alignment = TextAnchor.MiddleLeft;
        ph.text = placeholder;
        ph.raycastTarget = false;
        Stretch((RectTransform)phGo.transform, 11f, 3f, 11f, 3f);

        // Border ring (turns violet on focus via the InputField's ColorBlock).
        var ringGo = new GameObject("Ring", typeof(RectTransform), typeof(Image));
        ringGo.transform.SetParent(go.transform, false);
        var ring = ringGo.GetComponent<Image>();
        UseSprite(ring, 10, true, 1);
        ring.color = KeyFlat(FieldBorder);
        ring.raycastTarget = false;
        Stretch((RectTransform)ringGo.transform, 0f, 0f, 0f, 0f);

        var field = go.GetComponent<InputField>();
        field.targetGraphic = ring;
        field.textComponent = text;
        field.placeholder = ph;
        field.lineType = InputField.LineType.SingleLine;
        if (password)
        {
            field.contentType = InputField.ContentType.Password;
            field.asteriskChar = '•';
        }
        var colors = field.colors;
        colors.normalColor = KeyFlat(FieldBorder);
        colors.highlightedColor = KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.26f));
        colors.pressedColor = Accent;
        colors.selectedColor = Accent;
        colors.fadeDuration = 0.08f;
        field.colors = colors;
        return field;
    }

    /// <summary>
    /// Label + single-line input row for the form-like config popups. The row is anchored at
    /// <paramref name="top"/> inside a parent that lays children out manually (the editor
    /// popups). Previously both API and DSH popups carried their own identical copy.
    /// </summary>
    public static InputField FormInputRow(Transform parent, string label, string placeholder,
                                          float top, float labelWidth, bool password = false,
                                          float rowHeight = RowH, int fontSize = 12)
    {
        var row = Row(parent, rowHeight, 2f, false);
        AnchorTop(row, top, rowHeight);
        var lab = Label(row, label, fontSize, TextMain, TextAnchor.MiddleLeft, false);
        FixedWidth(lab.gameObject, labelWidth);
        var input = Input(row, placeholder, password);
        FlexibleWidth(input.gameObject);
        return input;
    }

    /// <summary>
    /// Multi-line text box for prose (the personality prompt). Same skin as <see cref="Input"/>
    /// but wraps, top-aligns and scrolls vertically instead of being a single clipped line.
    /// </summary>
    public static InputField InputArea(Transform parent, string placeholder, int fontSize = 12)
    {
        var go = new GameObject("InputArea", typeof(RectTransform), typeof(Image), typeof(InputField));
        go.transform.SetParent(parent, false);
        RoundedGraphic(go, 10, FieldBg);

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(go.transform, false);
        var text = textGo.GetComponent<Text>();
        text.font = UIFont;
        text.fontSize = fontSize;
        text.color = TextMain;
        text.alignment = TextAnchor.UpperLeft;
        text.supportRichText = false;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        Stretch((RectTransform)textGo.transform, 10f, 7f, 10f, 7f);

        var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(Text));
        phGo.transform.SetParent(go.transform, false);
        var ph = phGo.GetComponent<Text>();
        ph.font = UIFont;
        ph.fontSize = fontSize;
        ph.color = TextFaint;
        ph.alignment = TextAnchor.UpperLeft;
        ph.text = placeholder;
        ph.raycastTarget = false;
        ph.horizontalOverflow = HorizontalWrapMode.Wrap;
        ph.verticalOverflow = VerticalWrapMode.Truncate;
        Stretch((RectTransform)phGo.transform, 10f, 7f, 10f, 7f);

        var ringGo = new GameObject("Ring", typeof(RectTransform), typeof(Image));
        ringGo.transform.SetParent(go.transform, false);
        var ring = ringGo.GetComponent<Image>();
        UseSprite(ring, 10, true, 1);
        ring.color = KeyFlat(FieldBorder);
        ring.raycastTarget = false;
        Stretch((RectTransform)ringGo.transform, 0f, 0f, 0f, 0f);

        var field = go.GetComponent<InputField>();
        field.targetGraphic = ring;
        field.textComponent = text;
        field.placeholder = ph;
        field.lineType = InputField.LineType.MultiLineNewline;
        field.text = "";
        var colors = field.colors;
        colors.normalColor = KeyFlat(FieldBorder);
        colors.highlightedColor = KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.26f));
        colors.pressedColor = Accent;
        colors.selectedColor = Accent;
        colors.fadeDuration = 0.08f;
        field.colors = colors;
        return field;
    }

    /// <summary>iOS-style pill switch. <paramref name="caption"/> shows 开 / 关。</summary>
    public static PetToggle Toggle(Transform parent, bool on, System.Action<bool> onChanged, float height = 24f)
    {
        var go = new GameObject("Toggle", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);

        var track = RoundedGraphic(go, 12, on ? Accent : KeyFlat(KnobOff));
        var trackRt = (RectTransform)go.transform;
        trackRt.sizeDelta = new Vector2(42f, height);
        FixedWidth(go, 42f);
        Height(go, height);

        var knobGo = new GameObject("Knob", typeof(RectTransform), typeof(Image));
        knobGo.transform.SetParent(go.transform, false);
        var knobImg = knobGo.GetComponent<Image>();
        UseSprite(knobImg, 8, false);
        knobImg.color = Color.white;
        knobImg.raycastTarget = false;
        AddShadow(knobImg, 0.18f, -1f);
        var knobRt = (RectTransform)knobGo.transform;
        knobRt.anchorMin = new Vector2(0f, 0.5f);
        knobRt.anchorMax = new Vector2(0f, 0.5f);
        knobRt.pivot = new Vector2(0f, 0.5f);
        knobRt.sizeDelta = new Vector2(height - 6f, height - 6f);

        var btn = go.GetComponent<Button>();
        HandCursor(go);
        btn.targetGraphic = track;

        var toggle = go.AddComponent<PetToggle>();
        toggle.track = track;
        toggle.knob = knobRt;
        toggle.onChanged = onChanged;
        toggle.Set(on, false);
        btn.onClick.AddListener(PetAudio.Toggle);
        btn.onClick.AddListener(() => toggle.Set(!toggle.isOn, true));
        return toggle;
    }

    public static Slider Slider(Transform parent, float min, float max, float value, UnityAction<float> onChange)
    {
        var go = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
        go.transform.SetParent(parent, false);

        var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
        bgGo.transform.SetParent(go.transform, false);
        var bgImg = RoundedGraphic(bgGo, 4, new Color(0.067f, 0.067f, 0.102f, 0.11f));
        bgImg.raycastTarget = false;
        var bgRt = (RectTransform)bgGo.transform;
        bgRt.anchorMin = new Vector2(0f, 0.35f);
        bgRt.anchorMax = new Vector2(1f, 0.65f);
        bgRt.offsetMin = Vector2.zero;
        bgRt.offsetMax = Vector2.zero;

        var fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(go.transform, false);
        var fillAreaRt = (RectTransform)fillArea.transform;
        fillAreaRt.anchorMin = new Vector2(0f, 0.35f);
        fillAreaRt.anchorMax = new Vector2(1f, 0.65f);
        fillAreaRt.offsetMin = new Vector2(5f, 0f);
        fillAreaRt.offsetMax = new Vector2(-5f, 0f);

        var fillGo = new GameObject("Fill", typeof(RectTransform));
        fillGo.transform.SetParent(fillArea.transform, false);
        var fillImg = RoundedGraphic(fillGo, 4, Accent);
        fillImg.raycastTarget = false;
        var fillRt = (RectTransform)fillGo.transform;
        fillRt.anchorMin = Vector2.zero;
        fillRt.anchorMax = new Vector2(0f, 1f);
        fillRt.sizeDelta = new Vector2(10f, 0f);

        var handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(go.transform, false);
        var handleAreaRt = (RectTransform)handleArea.transform;
        // Slider drives the handle's vertical anchors to 0..1, so the handle is as tall as
        // this container (plus its own sizeDelta.y). Stretching the container over the whole
        // row made a 40px-tall thumb that overlapped the slider above/below; keep the container
        // a slim band centred in the row so the thumb stays a compact pill.
        handleAreaRt.anchorMin = new Vector2(0f, 0.5f);
        handleAreaRt.anchorMax = new Vector2(1f, 0.5f);
        handleAreaRt.offsetMin = new Vector2(7f, -7f);
        handleAreaRt.offsetMax = new Vector2(-7f, 7f);

        var handleGo = new GameObject("Handle", typeof(RectTransform));
        handleGo.transform.SetParent(handleArea.transform, false);
        var handleImg = RoundedGraphic(handleGo, 5, Color.white);
        AddShadow(handleImg, 0.22f, -2f);
        var handleRt = (RectTransform)handleGo.transform;
        handleRt.anchorMin = new Vector2(0f, 0.5f);
        handleRt.anchorMax = new Vector2(0f, 0.5f);
        handleRt.sizeDelta = new Vector2(14f, 0f);

        var slider = go.GetComponent<Slider>();
        slider.fillRect = fillRt;
        slider.handleRect = handleRt;
        slider.targetGraphic = handleImg;
        slider.minValue = min;
        slider.maxValue = max;
        slider.value = value;
        if (onChange != null) slider.onValueChanged.AddListener(onChange);
        return slider;
    }

    /// <summary>Vertical scroll view with a thin rounded scrollbar. Returns the content rect.</summary>
    public static RectTransform Scroll(Transform parent, out ScrollRect scrollRect)
    {
        var go = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
        go.transform.SetParent(parent, false);

        var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
        viewport.transform.SetParent(go.transform, false);
        var vpImg = viewport.GetComponent<Image>();
        vpImg.color = new Color(1f, 1f, 1f, 0.004f);
        viewport.GetComponent<Mask>().showMaskGraphic = false;
        // Full width: the thin scrollbar overlays the right edge instead of narrowing
        // the content, so rows stay flush with the card's padding.
        Stretch((RectTransform)viewport.transform, 0f, 0f, 0f, 0f);

        var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        content.transform.SetParent(viewport.transform, false);
        var contentRt = (RectTransform)content.transform;
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.offsetMin = new Vector2(0f, 0f);
        contentRt.offsetMax = new Vector2(0f, 0f);

        var layout = content.GetComponent<VerticalLayoutGroup>();
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.spacing = 9f;
        layout.padding = new RectOffset(0, 0, 8, 8);

        var fitter = content.GetComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // --- scrollbar ---
        var sbGo = new GameObject("Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
        sbGo.transform.SetParent(go.transform, false);
        var sbTrack = RoundedGraphic(sbGo, 3, new Color(0.067f, 0.067f, 0.102f, 0.05f));
        var sbRt = (RectTransform)sbGo.transform;
        sbRt.anchorMin = new Vector2(1f, 0f);
        sbRt.anchorMax = new Vector2(1f, 1f);
        sbRt.pivot = new Vector2(1f, 0.5f);
        sbRt.sizeDelta = new Vector2(5f, 0f);
        // Nudged into the card's right padding so it never sits on top of a control.
        sbRt.anchoredPosition = new Vector2(9f, 0f);

        var slideArea = new GameObject("Sliding Area", typeof(RectTransform));
        slideArea.transform.SetParent(sbGo.transform, false);
        Stretch((RectTransform)slideArea.transform, 0f, 0f, 0f, 0f);

        var handleGo = new GameObject("Handle", typeof(RectTransform));
        handleGo.transform.SetParent(slideArea.transform, false);
        var handleImg = RoundedGraphic(handleGo, 3, new Color(0.067f, 0.067f, 0.102f, 0.24f));
        var handleRt = (RectTransform)handleGo.transform;
        handleRt.anchorMin = Vector2.zero;
        handleRt.anchorMax = Vector2.one;
        handleRt.offsetMin = Vector2.zero;
        handleRt.offsetMax = Vector2.zero;

        var sb = sbGo.GetComponent<Scrollbar>();
        sb.handleRect = handleRt;
        sb.targetGraphic = handleImg;
        sb.direction = Scrollbar.Direction.BottomToTop;

        // Hover feedback: the bar thickens slightly and the OS cursor becomes a hand pointer.
        var sbHover = sbGo.AddComponent<PetScrollbarHover>();
        sbHover.Setup(sbRt, sbTrack, handleImg, 5f, 9f,
            KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.11f)),
            KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.46f)));

        scrollRect = go.GetComponent<ScrollRect>();
        scrollRect.viewport = (RectTransform)viewport.transform;
        scrollRect.content = contentRt;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.scrollSensitivity = 84f;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.verticalScrollbar = sb;
        scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        scrollRect.verticalScrollbarSpacing = 2f;
        return contentRt;
    }

    /// <summary>
    /// A thin vertical scrollbar in the same style as <see cref="Scroll"/>'s bar, for an
    /// embedded scroll view (e.g. the height-capped process card). It is anchored to the right
    /// edge of <paramref name="parent"/>; add it AFTER the viewport as a sibling so it draws on
    /// top of the content, then assign it to the ScrollRect's verticalScrollbar.
    /// </summary>
    public static Scrollbar VerticalScrollbar(Transform parent, float width = 4f,
                                               float rightInset = 2f, float verticalInset = 0f)
    {
        var sbGo = new GameObject("Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
        sbGo.transform.SetParent(parent, false);
        var sbTrack = RoundedGraphic(sbGo, 3, new Color(0.067f, 0.067f, 0.102f, 0.05f));
        var sbRt = (RectTransform)sbGo.transform;
        sbRt.anchorMin = new Vector2(1f, 0f);
        sbRt.anchorMax = new Vector2(1f, 1f);
        sbRt.pivot = new Vector2(1f, 0.5f);
        sbRt.sizeDelta = new Vector2(width, -2f * verticalInset);
        sbRt.anchoredPosition = new Vector2(-rightInset, 0f);

        var slideArea = new GameObject("Sliding Area", typeof(RectTransform));
        slideArea.transform.SetParent(sbGo.transform, false);
        Stretch((RectTransform)slideArea.transform, 0f, 0f, 0f, 0f);

        var handleGo = new GameObject("Handle", typeof(RectTransform));
        handleGo.transform.SetParent(slideArea.transform, false);
        var handleImg = RoundedGraphic(handleGo, 3, new Color(0.067f, 0.067f, 0.102f, 0.24f));
        var handleRt = (RectTransform)handleGo.transform;
        handleRt.anchorMin = Vector2.zero;
        handleRt.anchorMax = Vector2.one;
        handleRt.offsetMin = Vector2.zero;
        handleRt.offsetMax = Vector2.zero;

        var sb = sbGo.GetComponent<Scrollbar>();
        sb.handleRect = handleRt;
        sb.targetGraphic = handleImg;
        sb.direction = Scrollbar.Direction.BottomToTop;

        var hover = sbGo.AddComponent<PetScrollbarHover>();
        hover.Setup(sbRt, sbTrack, handleImg, width, width + 3f,
            KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.11f)),
            KeyFlat(new Color(0.067f, 0.067f, 0.102f, 0.46f)));
        return sb;
    }

    // ---- layout helpers ----------------------------------------------------
    public static LayoutElement Height(GameObject go, float height, float preferedWidth = -1f)
    {
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        if (preferedWidth > 0f) le.preferredWidth = preferedWidth;
        return le;
    }

    /// <summary>Blank vertical gap inside a layout group.</summary>
    public static LayoutElement Space(Transform parent, float height)
    {
        var go = new GameObject("Space", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return Height(go, height);
    }

    /// <summary>Horizontal row helper (children laid out left to right).</summary>
    public static RectTransform Row(Transform parent, float height, float spacing = 6f,
        bool expandWidth = true, bool expandHeight = true, TextAnchor align = TextAnchor.MiddleLeft)
    {
        var go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(parent, false);
        var layout = go.GetComponent<HorizontalLayoutGroup>();
        // The row owns its height (explicit anchor or LayoutElement), and it must also
        // size its children's height - buttons / inputs are created with the default
        // 100x100 rect, so without height control they render far taller than the row.
        layout.childControlHeight = expandHeight;
        layout.childForceExpandHeight = expandHeight;
        layout.childControlWidth = true;
        layout.childForceExpandWidth = expandWidth;
        layout.childAlignment = align;
        layout.spacing = spacing;
        Height(go, height);
        return (RectTransform)go.transform;
    }

    /// <summary>Makes a row/rect receive pointer events even without visible graphics.</summary>
    public static void MakeRaycastable(GameObject go)
    {
        var img = go.GetComponent<Image>();
        if (img == null) img = go.AddComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0f);
        img.raycastTarget = true;
    }

    public static void FlexibleWidth(GameObject go, float flexible = 1f)
    {
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.flexibleWidth = flexible;
    }

    public static void FixedWidth(GameObject go, float width)
    {
        var le = go.GetComponent<LayoutElement>();
        if (le == null) le = go.AddComponent<LayoutElement>();
        le.preferredWidth = width;
        le.minWidth = width;
        le.flexibleWidth = 0f;
    }

    public static void Stretch(RectTransform rt, float left, float top, float right, float bottom)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    /// <summary>Anchors a rect to the top edge with a fixed height.</summary>
    public static void AnchorTop(RectTransform rt, float top, float height, float pad = 0f)
    {
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.sizeDelta = new Vector2(-pad * 2f, height);
        rt.anchoredPosition = new Vector2(0f, -top);
    }

    /// <summary>Anchors a rect to the bottom edge with a fixed height.</summary>
    public static void AnchorBottom(RectTransform rt, float bottom, float height, float pad = 0f)
    {
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(1f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.sizeDelta = new Vector2(-pad * 2f, height);
        rt.anchoredPosition = new Vector2(0f, bottom);
    }

    /// <summary>Stretches a rect between a top offset and a bottom offset.</summary>
    public static void FillBetween(RectTransform rt, float top, float bottom, float pad = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(pad, bottom);
        rt.offsetMax = new Vector2(-pad, -top);
    }

    /// <summary>Full-canvas inset container.</summary>
    public static RectTransform Inset(RectTransform parent, string name, float left, float top, float right, float bottom)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        Stretch(rt, left, top, right, bottom);
        return rt;
    }
}

/// <summary>Pill switch built on a Button: violet when on, grey when off.</summary>
public class PetToggle : MonoBehaviour
{
    public Image track;
    public RectTransform knob;
    public bool isOn = true;
    public System.Action<bool> onChanged;

    public void Set(bool on, bool notify)
    {
        isOn = on;
        if (track != null) track.color = on ? PetUIFactory.Accent : PetUIFactory.KeyFlat(PetUIFactory.KnobOff);
        if (knob != null)
        {
            // Anchor the knob to the matching edge so it never depends on the track's
            // resolved width - layout groups can resize the track after construction.
            var anchor = new Vector2(on ? 1f : 0f, 0.5f);
            knob.anchorMin = anchor;
            knob.anchorMax = anchor;
            knob.pivot = anchor;
            knob.anchoredPosition = new Vector2(on ? -3f : 3f, 0f);
        }
        if (notify && onChanged != null) onChanged(on);
    }

    /// <summary>Lock / grey out the switch (e.g. a capability its parent brain is disabled).</summary>
    public void SetInteractable(bool on)
    {
        var btn = GetComponent<Button>();
        if (btn != null) btn.interactable = on;
        var cg = GetComponent<CanvasGroup>();
        if (cg == null) cg = gameObject.AddComponent<CanvasGroup>();
        cg.alpha = on ? 1f : 0.42f;
    }
}
