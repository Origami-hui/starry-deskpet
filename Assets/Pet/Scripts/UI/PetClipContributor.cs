using UnityEngine;

/// <summary>
/// Marks a uGUI root as "must stay inside the clipped window region".
///
/// The pet lives in a full-desktop host whose visible area is clipped with SetWindowRgn, so any
/// canvas element laid out outside the pet rectangle (a chat card taller than the character, the
/// right-click menu beside the head, the voice HUD at the bottom) would be cut off by the clip
/// even though uGUI placed it correctly. Every such root registers here and
/// <see cref="PetWindowLayout"/> folds its real on-screen rectangle into the region, so the clip
/// follows the UI instead of the UI being cropped to a guess.
/// </summary>
public class PetClipContributor : MonoBehaviour
{
    [Tooltip("Rectangle to report. Defaults to this object's own RectTransform.")]
    public RectTransform target;

    private RectTransform Resolved
    {
        get { return target != null ? target : transform as RectTransform; }
    }

    void OnEnable()
    {
        PetWindowLayout.RegisterClip(Resolved);
    }

    void OnDisable()
    {
        PetWindowLayout.UnregisterClip(Resolved);
    }
}
