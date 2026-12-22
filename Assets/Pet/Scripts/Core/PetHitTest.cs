using UnityEngine;

/// <summary>
/// Decides whether a screen point is actually on the character.
///
/// The window has to keep its whole rectangle raycastable (that is how a left-drag reaches us at
/// all), so "the pointer is over the window" is not the same as "the pointer is on the pet".
/// Testing against the humanoid skeleton gives an honest silhouette: the scene's BoxCollider is
/// roughly twice the character's real size, and a rectangle around the bounds would include a
/// lot of empty air beside the hair and between the legs.
/// </summary>
public static class PetHitTest
{
    private static readonly HumanBodyBones[][] Skeleton =
    {
        new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head },
        new[] { HumanBodyBones.Chest, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
        new[] { HumanBodyBones.Chest, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand },
        new[] { HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
        new[] { HumanBodyBones.Hips, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot },
    };

    // Limb radius as a fraction of the head→hips distance (the torso is fatter than an arm).
    private static readonly float[] ChainRadius = { 0.32f, 0.20f, 0.20f, 0.21f, 0.21f };

    public static bool IsOnPet(Camera cam, Animator rig, Vector2 screenPoint)
    {
        if (cam == null || rig == null) return false;

        float ruler = HeadToHipsPixels(cam, rig);
        if (ruler <= 2f) ruler = 90f;

        for (int c = 0; c < Skeleton.Length; c++)
        {
            var chain = Skeleton[c];
            float reach = ruler * ChainRadius[c];

            for (int i = 0; i < chain.Length - 1; i++)
            {
                Transform a = rig.GetBoneTransform(chain[i]);
                Transform b = rig.GetBoneTransform(chain[i + 1]);
                if (a == null || b == null) continue;

                Vector3 sa = cam.WorldToScreenPoint(a.position);
                Vector3 sb = cam.WorldToScreenPoint(b.position);
                if (sa.z <= 0f || sb.z <= 0f) continue;

                if (DistanceToSegment(screenPoint, sa, sb) <= reach) return true;
            }
        }
        return false;
    }

    public static float HeadToHipsPixels(Camera cam, Animator rig)
    {
        if (cam == null || rig == null) return 0f;
        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        Transform hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        if (head == null || hips == null) return 0f;

        Vector3 a = cam.WorldToScreenPoint(head.position);
        Vector3 b = cam.WorldToScreenPoint(hips.position);
        return Vector2.Distance(new Vector2(a.x, a.y), new Vector2(b.x, b.y));
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        if (len2 < 0.0001f) return Vector2.Distance(p, a);
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return Vector2.Distance(p, a + ab * t);
    }
}
