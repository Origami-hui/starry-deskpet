using UnityEngine;

/// <summary>
/// Mouse-wheel zoom.
///
/// Zoom used to resize the OS window, which dragged the swapchain, the camera and the canvas
/// through a frame of mismatch. It now changes only the logical pet rectangle: the camera
/// scale and the canvas pixel scale follow it in the same frame, while the real window stays a
/// constant full-desktop host. Bottom-centre is the anchor, so the character's feet stay put.
/// </summary>
public class PetWindowZoom : MonoBehaviour
{
    [Tooltip("Size multiplier applied per wheel notch.")]
    public float stepPerNotch = 1.08f;
    public float minScale = 0.5f;
    public float maxScale = 2.5f;
    [Tooltip("How long after the last notch the size is written to disk.")]
    public float saveDelay = 0.25f;

    private PetConfig config;
    private float scale = 1f;
    private bool dirty;
    private float dirtyAt;
    // FindObjectOfType every frame was the only scene-wide search in the zoom path; cache the
    // controller (re-looked up only if it is destroyed / not yet created).
    private AvatarAnimatorController avatarAnimator;

    public float Scale { get { return scale; } }

    public void Setup(PetConfig cfg)
    {
        config = cfg;
    }

    private void Update()
    {
        // A panel is a pure uGUI overlay now, but keep zoom disabled while one is open so the
        // conversation surface does not change size under the user's pointer.
        if (PetWindowLayout.Instance != null && PetWindowLayout.Instance.IsExpanded)
        {
            FlushSave();
            return;
        }

        if (avatarAnimator == null) avatarAnimator = FindObjectOfType<AvatarAnimatorController>();
        if (avatarAnimator != null && avatarAnimator.isDragging) { FlushSave(); return; }

        float scroll = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) > 0.01f) ZoomBy(scroll);

        FlushSave();
    }

    /// <summary>Multiply the size, e.g. ZoomBy(1) for one notch up.</summary>
    public void ZoomBy(float notches)
    {
        SetScale(scale * Mathf.Pow(stepPerNotch, notches));
    }

    public void SetScale(float target)
    {
        var layout = PetWindowLayout.Instance;
        if (layout == null) return;

        Vector2 baseSize = layout.PetBaseSize;
        float next = Mathf.Clamp(target, minScale, maxScale);
        Vector2 newSize = new Vector2(baseSize.x * next, baseSize.y * next);

        Rect monitor = NearestMonitor(layout.PetOrigin + layout.PetSize * 0.5f);
        float maxW = Mathf.Max(220f, monitor.width - 8f);
        float maxH = Mathf.Max(260f, monitor.height - 8f);
        if (newSize.x > maxW || newSize.y > maxH)
        {
            float shrink = Mathf.Min(maxW / newSize.x, maxH / newSize.y);
            newSize *= shrink;
            next = newSize.y / baseSize.y;
        }

        if ((newSize - layout.PetSize).sqrMagnitude < 0.25f) return;

        Vector2 footCentre = layout.PetOrigin + new Vector2(layout.PetSize.x * 0.5f, 0f);
        Vector2 origin = new Vector2(footCentre.x - newSize.x * 0.5f, layout.PetOrigin.y);
        layout.SetPetRect(origin, newSize);
        scale = next;

        if (config != null)
        {
            config.windowWidth = Mathf.RoundToInt(newSize.x);
            config.windowHeight = Mathf.RoundToInt(newSize.y);
            config.windowX = Mathf.RoundToInt(origin.x);
            config.windowY = Mathf.RoundToInt(origin.y);
            dirty = true;
            dirtyAt = Time.unscaledTime;
        }

        Debug.Log("[PetWindowZoom] scale=" + scale.ToString("0.000") +
                  " logical=" + newSize + " at " + origin);
    }

    private static Rect NearestMonitor(Vector2 point)
    {
        var rects = PetMonitorInfo.Win32Rects();
        if (rects.Count == 0)
            return new Rect(0f, 0f, Mathf.Max(1f, Display.main.systemWidth),
                            Mathf.Max(1f, Display.main.systemHeight));
        Rect best = rects[0];
        float bestDist = float.PositiveInfinity;
        foreach (var r in rects)
        {
            float dx = Mathf.Max(Mathf.Max(r.xMin - point.x, 0f), point.x - r.xMax);
            float dy = Mathf.Max(Mathf.Max(r.yMin - point.y, 0f), point.y - r.yMax);
            if (dx * dx + dy * dy < bestDist) { bestDist = dx * dx + dy * dy; best = r; }
        }
        return best;
    }

    private void FlushSave()
    {
        if (!dirty || config == null) return;
        if (Time.unscaledTime - dirtyAt < saveDelay) return;
        dirty = false;
        config.Save();
    }

    private void OnApplicationQuit()
    {
        if (dirty && config != null) { dirty = false; config.Save(); }
    }

    private void OnDisable()
    {
        if (dirty && config != null) { dirty = false; config.Save(); }
    }
}
