using System;
using UnityEngine;

/// <summary>
/// Small UI-only scale animation for a panel.
///
/// It deliberately touches nothing but the panel's RectTransform.localScale: no Win32 window,
/// no orthographic camera, no canvas scale factor. That is what keeps the "open a panel" path
/// free of the one-frame teleport the old host-window switch used to cause.
///
/// Open uses a gentle ease-out-back (a few percent overshoot), close uses an ease-in curve so
/// the card tucks itself away. Both run on unscaled time so they stay smooth even when the game
/// time scale changes.
/// </summary>
public class PetPanelTransition : MonoBehaviour
{
    [Tooltip("Seconds for the pop-in animation.")]
    public float openDuration = 0.24f;
    [Tooltip("Seconds for the shrink-away animation.")]
    public float closeDuration = 0.17f;
    [Tooltip("Scale the card starts from when opening.")]
    public float openFrom = 0.72f;
    [Tooltip("Scale the card reaches before it is hidden.")]
    public float closeTo = 0.02f;

    private RectTransform rect;
    private enum Phase { Idle, Opening, Closing }
    private Phase phase;
    private float t;
    private float closeFrom;
    private Action onClosed;

    public bool IsClosing { get { return phase == Phase.Closing; } }
    public bool IsAnimating { get { return phase != Phase.Idle; } }

    void Awake()
    {
        rect = transform as RectTransform;
    }

    /// <summary>Show the object and pop it in. Reverses an in-flight close instead of stacking.</summary>
    public void Open()
    {
        if (rect == null) rect = transform as RectTransform;
        if (rect == null) return;

        onClosed = null;
        phase = Phase.Opening;
        t = 0f;
        gameObject.SetActive(true);
        ApplyOpen(0f);
    }

    /// <summary>Shrink away, then hide and run the callback (used to collapse the layout state).</summary>
    public void Close(Action callback)
    {
        if (rect == null) rect = transform as RectTransform;
        if (rect == null) return;

        if (phase == Phase.Closing)
        {
            // A second close request only replaces the callback; it must not restart the shrink.
            onClosed = callback;
            return;
        }

        closeFrom = Mathf.Max(closeTo, rect.localScale.x);
        onClosed = callback;
        phase = Phase.Closing;
        t = 0f;
        ApplyClose(0f);
    }

    /// <summary>Immediate full-size state for code paths that must bypass the animation.</summary>
    public void SnapOpen()
    {
        if (rect == null) rect = transform as RectTransform;
        phase = Phase.Idle;
        onClosed = null;
        if (rect != null) rect.localScale = Vector3.one;
    }

    void Update()
    {
        if (phase == Phase.Idle || rect == null) return;

        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f) return;

        bool opening = phase == Phase.Opening;
        t += dt / Mathf.Max(0.01f, opening ? openDuration : closeDuration);

        if (t >= 1f)
        {
            if (opening)
            {
                rect.localScale = Vector3.one;
                phase = Phase.Idle;
            }
            else
            {
                rect.localScale = new Vector3(closeTo, closeTo, 1f);
                phase = Phase.Idle;
                var cb = onClosed;
                onClosed = null;
                if (cb != null) cb();
            }
            return;
        }

        if (opening) ApplyOpen(t);
        else ApplyClose(t);
    }

    void OnDisable()
    {
        // External SetActive(false) (e.g. swapping panels) wins over the animation. Drop the
        // pending callback so it cannot collapse a layout that was re-opened in the meantime.
        phase = Phase.Idle;
        onClosed = null;
    }

    private void ApplyOpen(float u)
    {
        float s = Mathf.Lerp(openFrom, 1f, EaseOutBack(u));
        rect.localScale = new Vector3(s, s, 1f);
    }

    private void ApplyClose(float u)
    {
        float eased = u * u * (3f - 2f * u);
        float s = Mathf.Lerp(closeFrom, closeTo, eased);
        rect.localScale = new Vector3(s, s, 1f);
    }

    private static float EaseOutBack(float u)
    {
        const float c1 = 1.15f;
        const float c3 = c1 + 1f;
        float v = u - 1f;
        return 1f + c3 * v * v * v + c1 * v * v;
    }
}
