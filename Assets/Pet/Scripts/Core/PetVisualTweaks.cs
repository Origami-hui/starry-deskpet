using System.Collections.Generic;
using UnityEngine;

/// <summary>Small visual tweaks exposed by the settings panel.</summary>
public static class PetVisualTweaks
{
    private static readonly string[] ShadingShiftProps =
    {
        "_ShadingShiftFactor",   // MToon10 (VRM1)
        "_ShadeShift"            // some MToon variants
    };

    // Base-colour properties across MToon / MToon10 / Standard. Only colour channels are
    // touched; alpha is left alone so the transparent window's hit-testing stays intact.
    private static readonly string[] BaseColorProps =
    {
        "_BaseColorFactor",      // MToon10 / glTF
        "_Color",                // MToon0 / Standard
        "_MainColor"             // some toon shaders
    };

    // The user-facing brightness slider is 0..1 and maps onto a colour gain:
    //   0.85x (dim) .. 1.15x (bright), with 50% = 1.00x, i.e. "leave the model exactly as authored".
    //
    // Neutral MUST be the default. The pet model is a Tripo export whose texture already contains
    // the final baked colours (glTF marks it KHR_materials_unlit), and most of its surface is
    // pastel/white. Any gain above 1 multiplies the sampled texture, clips those near-white areas
    // and washes the whole character out to a flat white silhouette - which is exactly the
    // "everything went pale/bright" look this slider used to produce.
    //
    // A multiplicative gain is used instead of an HSV value lift on purpose: VRM/MToon materials
    // are texture-driven and their _Color / _BaseColorFactor is often pure white, so lifting HSV
    // value does nothing (already clamped at 1).
    private const float MinColorGain = 0.85f;
    private const float MaxColorGain = 1.15f;
    public const float DefaultBrightness = 0.5f;

    // Original base colours, keyed by material instance, so repeated calls never stack the
    // brightening. Materials are runtime objects, so keys are compared by reference.
    private static readonly Dictionary<Material, Color[]> BaseColors = new Dictionary<Material, Color[]>();

    // Model renderers are scanned once and reused. The old version called
    // FindObjectsOfType<Renderer> on every slider tick, which allocated an array and walked
    // every object in the scene for each frame of the drag.
    private static readonly List<Renderer> CachedRenderers = new List<Renderer>();
    private static readonly List<Material> CachedMaterials = new List<Material>();
    private static readonly HashSet<Material> SeenMaterials = new HashSet<Material>();
    private static bool cacheValid;

    // Only the pet's own hierarchy is touched. The very first version walked every Renderer
    // in the scene (menu sprites, backdrop quads, particles), so the whole window got
    // brightened along with the character.
    private static Transform targetRoot;
    private static bool loggedNoTarget;

    /// <summary>Point the brightness tweak at the active pet model root.</summary>
    public static void SetTarget(Transform root)
    {
        targetRoot = root;
        cacheValid = false;
        loggedNoTarget = false;
    }

    // Remember the last applied settings so a newly loaded model can be brightened without
    // the model loader having to know about PetConfig.
    private static float lastBrightness = DefaultBrightness;
    private static float lastShade;

    /// <summary>Re-apply the last brightness to freshly loaded model materials.</summary>
    public static void Reapply()
    {
        cacheValid = false; // a model swap replaced the renderers and their materials
        ApplyAll(lastShade, lastBrightness);
    }

    /// <summary>Current colour gain for the given slider value (exposed for self-test logging).</summary>
    public static float GainFor(float brightness)
    {
        return Mathf.Lerp(MinColorGain, MaxColorGain, Mathf.Clamp01(brightness));
    }

    /// <summary>Whether this material is one of the pet materials the tweak currently owns.</summary>
    public static bool IsTracked(Material mat)
    {
        return mat != null && SeenMaterials.Contains(mat);
    }

    /// <summary>
    /// Brightens every model renderer's material by a user-controlled amount (0..1), idempotently.
    /// Safe to call while dragging the slider and after each model load: colours are always
    /// derived from the captured originals, never from the already-brightened value.
    /// baseShade is the legacy config.shadingShift the lift is added on top of.
    /// </summary>
    public static void ApplyBrightness(float brightness, float baseShade = 0f)
    {
        float b = Mathf.Clamp01(brightness);
        lastBrightness = b;
        lastShade = baseShade;
        float gain = GainFor(b);
        // The shading boundary is only touched when the legacy config actually sets a value.
        // Writing our "default" 0 over the model's own authored value (-0.09 for this VRM)
        // silently changed the character's look, so neutral must mean "hands off".
        bool touchShade = Mathf.Abs(baseShade) > 0.001f;
        float shadeTarget = Mathf.Clamp(baseShade, -1f, 1f);

        EnsureCache();

        for (int i = 0; i < CachedMaterials.Count; i++)
        {
            var mat = CachedMaterials[i];
            if (mat == null) continue;

            // Shading boundary: absolute value each call keeps it idempotent while the
            // slider is dragged (no stacking across frames).
            if (touchShade)
            {
                for (int p = 0; p < ShadingShiftProps.Length; p++)
                    if (mat.HasProperty(ShadingShiftProps[p]))
                        mat.SetFloat(ShadingShiftProps[p], shadeTarget);
            }

            int propCount = 0;
            for (int p = 0; p < BaseColorProps.Length; p++)
                if (mat.HasProperty(BaseColorProps[p])) propCount++;
            if (propCount == 0) continue;

            Color[] originals;
            if (!BaseColors.TryGetValue(mat, out originals) || originals == null || originals.Length != BaseColorProps.Length)
            {
                originals = new Color[BaseColorProps.Length];
                for (int p = 0; p < BaseColorProps.Length; p++)
                    originals[p] = mat.HasProperty(BaseColorProps[p]) ? mat.GetColor(BaseColorProps[p]) : Color.clear;
                BaseColors[mat] = originals;
            }

            for (int p = 0; p < BaseColorProps.Length; p++)
            {
                if (!mat.HasProperty(BaseColorProps[p])) continue;
                Color c = originals[p];
                // Normalise the origin to the sane [0,1] range first. Material clones made by
                // the VRM loader inherit whatever tint the source had, so a tint that was
                // already brightened (1.45x) used to be treated as "original" and multiplied
                // again on the next load: 1.45 -> 2.10 -> 3.05. That exponential drift is what
                // blew white/pastel models out to a flat white silhouette after a few restarts.
                // Clamping the base to 1 also makes the operation self-healing and idempotent.
                float br = Mathf.Min(c.r, 1f);
                float bg = Mathf.Min(c.g, 1f);
                float bb = Mathf.Min(c.b, 1f);
                Color lit = new Color(br * gain, bg * gain, bb * gain, c.a);
                mat.SetColor(BaseColorProps[p], lit);
            }
        }

        // Drop entries whose materials have been destroyed (e.g. swapped-out VRM models).
        if (BaseColors.Count > 0)
        {
            List<Material> stale = null;
            foreach (var kv in BaseColors)
            {
                if (kv.Key == null)
                {
                    if (stale == null) stale = new List<Material>();
                    stale.Add(kv.Key);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++) BaseColors.Remove(stale[i]);
                cacheValid = false;
            }
        }
    }

    /// <summary>
    /// Collects the pet's own renderers once per model. UI, particles, trails and line
    /// renderers are skipped: they are not part of the character and brightening them used
    /// to wash out the menu sprites and button text along with the model.
    /// </summary>
    private static void EnsureCache()
    {
        if (cacheValid && CachedMaterials.Count > 0)
        {
            bool alive = true;
            for (int i = 0; i < CachedMaterials.Count; i++)
            {
                if (CachedMaterials[i] == null) { alive = false; break; }
            }
            if (alive) return;
        }

        CachedRenderers.Clear();
        CachedMaterials.Clear();
        SeenMaterials.Clear();

        if (targetRoot == null)
        {
            cacheValid = true;
            if (!loggedNoTarget)
            {
                loggedNoTarget = true;
                Debug.Log("[Visual] no pet model target yet; brightness deferred until load");
            }
            return;
        }

        var all = targetRoot.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < all.Length; i++)
        {
            var r = all[i];
            if (r == null || !IsModelRenderer(r)) continue;
            CachedRenderers.Add(r);

            // sharedMaterials avoids instantiating a per-renderer copy of every material,
            // which used to leak a cloned material set per call.
            var mats = r.sharedMaterials;
            for (int m = 0; m < mats.Length; m++)
            {
                var mat = mats[m];
                if (mat == null) continue;
                if (SeenMaterials.Add(mat)) CachedMaterials.Add(mat);
            }
        }

        cacheValid = true;
        Debug.Log("[Visual] model renderers=" + CachedRenderers.Count + " materials=" + CachedMaterials.Count);
        RepairJunkShadeColors();
        for (int i = 0; i < CachedMaterials.Count; i++)
        {
            var m = CachedMaterials[i];
            if (m == null) continue;
            Debug.Log("[Visual] mat=" + m.name + " shader=" + m.shader.name +
                      " color=" + (m.HasProperty("_Color") ? m.GetColor("_Color").ToString() : "-") +
                      " shadeShift=" + (m.HasProperty("_ShadingShiftFactor") ? m.GetFloat("_ShadingShiftFactor").ToString("0.00") : "-") +
                      " toony=" + (m.HasProperty("_ShadingToonyFactor") ? m.GetFloat("_ShadingToonyFactor").ToString("0.00") : "-") +
                      " giEq=" + (m.HasProperty("_GIEqualizationFactor") ? m.GetFloat("_GIEqualizationFactor").ToString("0.00") : "-") +
                      " lightAtt=" + (m.HasProperty("_LightColorAttenuationFactor") ? m.GetFloat("_LightColorAttenuationFactor").ToString("0.00") : "-") +
                      " emis=" + (m.HasProperty("_EmissiveColor") ? m.GetColor("_EmissiveColor").ToString() : "-"));
        }
    }

    private static readonly string[] ShadeColorProps =
    {
        "_ShadeColorFactor",     // MToon10
        "_ShadeColor"            // MToon0
    };

    /// <summary>
    /// Keeps the model's authored warm/orange shade colour.
    ///
    /// The Tripo export uses shadeColorFactor = [1.0, 0.10, 0.10] with a toony terminator. This
    /// used to be flattened to neutral grey (0.90) while chasing a "washed out" bug, but that
    /// bug was actually DWM compositing the window additively (alpha == 0). With the colour-key
    /// window the authored shade is correct and gives the character its warm orange rim, so it
    /// is restored. Only a pathological pure-white base with a fully saturated shade is still
    /// treated as junk, and even then it is softened to a warm orange instead of grey.
    /// </summary>
    private static void RepairJunkShadeColors()
    {
        const float junkChroma = 0.92f;
        Color warmOrange = new Color(1.00f, 0.42f, 0.28f, 1f);

        for (int i = 0; i < CachedMaterials.Count; i++)
        {
            var mat = CachedMaterials[i];
            if (mat == null) continue;

            for (int p = 0; p < ShadeColorProps.Length; p++)
            {
                if (!mat.HasProperty(ShadeColorProps[p])) continue;
                Color shade = mat.GetColor(ShadeColorProps[p]);
                float chroma = Mathf.Max(shade.r, Mathf.Max(shade.g, shade.b)) -
                               Mathf.Min(shade.r, Mathf.Min(shade.g, shade.b));
                // [1,0.1,0.1] is chroma 0.9 - deliberately below the threshold so the authored
                // orange shade survives. Only a near-primary shade with zero green/blue is fixed.
                if (chroma < junkChroma) continue;

                mat.SetColor(ShadeColorProps[p], warmOrange);
                Debug.Log("[Visual] softened extreme shade colour on " + mat.name + " " + ShadeColorProps[p] +
                          " " + shade.ToString("0.00") + " -> " + warmOrange.ToString("0.00"));
            }
        }
    }

    private static bool IsModelRenderer(Renderer r)    {
        if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) return false;
        if (r.GetComponentInParent<Canvas>(true) != null) return false;
        return true;
    }

    /// <summary>Combined entry point used at startup, after settings changes and slider drags.</summary>
    public static void ApplyAll(float shadingShift, float brightness)
    {
        ApplyBrightness(brightness, shadingShift);
    }

    /// <summary>Legacy entry point: applies the default slider value on top of shadingShift.</summary>
    public static void ApplyAll(float shadingShift)
    {
        ApplyAll(shadingShift, DefaultBrightness);
    }
}
