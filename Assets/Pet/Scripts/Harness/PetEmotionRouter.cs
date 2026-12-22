using System.Collections;
using UnityEngine;

/// <summary>
/// Consumes normalized mood events (Function Calling primary, inline-tag / keyword fallback in
/// the bridge) and drives the avatar: VRM expressions via UniversalBlendshapes + Animator triggers.
/// mood ∈ {happy, sad, surprised, thinking, angry, neutral}; intensity 0..1 scales expression
/// magnitude. Backend-agnostic - it never knows which harness produced the mood (Tech Design §4.4).
/// </summary>
public class PetEmotionRouter : MonoBehaviour
{
    [Header("Expression hold")]
    public float expressionHold = 2.6f;

    private UniversalBlendshapes blendshapes;
    private Animator animator;
    private Coroutine holdRoutine;

    void Awake()
    {
        blendshapes = FindObjectOfType<UniversalBlendshapes>();
        animator = FindObjectOfType<Animator>();
    }

    /// <summary>
    /// Late binding: the VRM model may load a few frames after this component, and a later
    /// model swap deactivates (or destroys) the rig these references were cached from. A cached
    /// component on a deactivated baked model is still non-null, so it must be checked for being
    /// active before being reused - otherwise every mood lands on the hidden old avatar.
    /// </summary>
    public void Bind()
    {
        if (blendshapes == null || !blendshapes.isActiveAndEnabled)
            blendshapes = FindObjectOfType<UniversalBlendshapes>();
        if (animator == null || !animator.isActiveAndEnabled || !animator.isHuman)
        {
            animator = null;
            var receiver = FindObjectOfType<AvatarAnimatorReceiver>();
            if (receiver != null && receiver.avatarAnimator != null &&
                receiver.avatarAnimator.isActiveAndEnabled && receiver.avatarAnimator.isHuman)
                animator = receiver.avatarAnimator;
            if (animator == null) animator = FindObjectOfType<Animator>();
        }
    }

    public void ApplyMood(string mood, float intensity)
    {
        Bind();
        if (string.IsNullOrEmpty(mood)) return;
        intensity = Mathf.Clamp01(intensity <= 0f ? 0.7f : intensity);
        float w = Mathf.Lerp(0.45f, 1f, intensity); // map intensity to expression weight

        // Reset all emotion channels first so moods don't stack across turns.
        if (blendshapes != null)
        {
            blendshapes.Joy = 0f;
            blendshapes.Sorrow = 0f;
            blendshapes.Angry = 0f;
            blendshapes.Fun = 0f;
            switch (mood.ToLowerInvariant())
            {
                case "happy": case "joy": case "开心": blendshapes.Joy = w; break;
                case "sad": case "sorrow": case "难过": blendshapes.Sorrow = w; break;
                case "angry": case "生气": blendshapes.Angry = w; break;
                case "surprised": case "fun": case "惊讶": blendshapes.Fun = w; break;
                case "thinking": blendshapes.Joy = 0.16f * w; break; // subtle pensive hint
                default: break; // neutral: leave all zero
            }
        }

        if (animator != null)
        {
            string trigger = null;
            switch (mood.ToLowerInvariant())
            {
                case "happy": case "joy": case "开心": trigger = "Happy"; break;
                case "sad": case "sorrow": case "难过": trigger = "Cry"; break;
                case "angry": case "生气": trigger = "Angry"; break;
                case "surprised": case "fun": case "惊讶": trigger = "Fear"; break;
            }
            if (!string.IsNullOrEmpty(trigger))
            {
                try { animator.SetTrigger(trigger); } catch { }
            }
        }

        if (holdRoutine != null) StopCoroutine(holdRoutine);
        holdRoutine = StartCoroutine(HoldThenReset(expressionHold));
    }

    private IEnumerator HoldThenReset(float seconds)
    {
        yield return new WaitForSeconds(seconds);
        if (blendshapes != null)
        {
            blendshapes.Joy = 0f;
            blendshapes.Sorrow = 0f;
            blendshapes.Angry = 0f;
            blendshapes.Fun = 0f;
        }
        holdRoutine = null;
    }

    /// <summary>Keyword heuristic fallback for backends with no mood tool support.</summary>
    public static string GuessMood(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.IndexOf("哈哈") >= 0 || text.IndexOf("开心") >= 0 || text.IndexOf("高兴") >= 0 ||
            text.IndexOf("😊") >= 0 || text.IndexOf("❤") >= 0) return "happy";
        if (text.IndexOf("难过") >= 0 || text.IndexOf("伤心") >= 0 || text.IndexOf("呜") >= 0 ||
            text.IndexOf("😢") >= 0) return "sad";
        if (text.IndexOf("惊讶") >= 0 || text.IndexOf("哇") >= 0 || text.IndexOf("！") >= 0) return "surprised";
        if (text.IndexOf("哼") >= 0 || text.IndexOf("生气") >= 0) return "angry";
        if (text.IndexOf("？") >= 0 || text.IndexOf("嗯") >= 0 || text.IndexOf("让我想") >= 0) return "thinking";
        return null;
    }

    void OnDestroy()
    {
        if (holdRoutine != null) StopCoroutine(holdRoutine);
    }
}
