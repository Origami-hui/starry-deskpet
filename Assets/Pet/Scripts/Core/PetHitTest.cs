using UnityEngine;

/// <summary>
/// Decides whether a screen point is actually on the character and, for the drag ragdoll,
/// which body region was grabbed.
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

    // The Q-style head is much wider than the short neck→head bone segment. The head-pat
    // handler uses 0.62 of the head→hips ruler around the head bone; keep the grab zone a bit
    // tighter (0.50) so ears/face are grabbable without swallowing the shoulders.
    private const float HeadHitRadius = 0.50f;

    public static bool IsOnPet(Camera cam, Animator rig, Vector2 screenPoint)
    {
        PetBodyPart part;
        Transform bone;
        Vector3 world;
        return TryHitPart(cam, rig, screenPoint, out part, out bone, out world);
    }

    /// <summary>
    /// Screen-space hit test that also reports which region/bone was grabbed and the approximate
    /// world-space hit point (used to place the ragdoll grab spring and to pick the lead limb).
    /// </summary>
    public static bool TryHitPart(Camera cam, Animator rig, Vector2 screenPoint,
        out PetBodyPart part, out Transform bone, out Vector3 worldPoint)
    {
        part = PetBodyPart.None;
        bone = null;
        worldPoint = Vector3.zero;
        if (cam == null || rig == null) return false;

        float ruler = HeadToHipsPixels(cam, rig);
        if (ruler <= 2f) ruler = 90f;

        float bestScore = float.MaxValue;
        Transform bestBone = null;
        PetBodyPart bestPart = PetBodyPart.None;
        Vector3 bestWorld = Vector3.zero;

        // Head sphere: covers the big Q-style skull outside the short neck→head segment.
        Transform head = rig.GetBoneTransform(HumanBodyBones.Head);
        if (head != null)
        {
            Vector3 hs = cam.WorldToScreenPoint(head.position);
            if (hs.z > 0f)
            {
                float d = Vector2.Distance(screenPoint, new Vector2(hs.x, hs.y));
                float reach = ruler * HeadHitRadius;
                if (d <= reach)
                {
                    bestScore = d / Mathf.Max(1f, reach);
                    bestPart = PetBodyPart.Head;
                    bestBone = head;
                    bestWorld = WorldUnderCursor(cam, screenPoint, hs.z);
                }
            }
        }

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

                float t;
                float dist = DistanceToSegment(screenPoint, sa, sb, out t);
                if (dist > reach) continue;
                float score = dist / Mathf.Max(1f, reach);
                if (score >= bestScore) continue;

                PetBodyPart p;
                Transform hitBone;
                ResolvePart(c, i, t, rig, out p, out hitBone);
                if (hitBone == null) continue;

                Vector3 approx = Vector3.Lerp(a.position, b.position, t);
                float depth = cam.WorldToScreenPoint(approx).z;
                if (depth <= 0f) continue;

                bestScore = score;
                bestBone = hitBone;
                bestPart = p;
                bestWorld = WorldUnderCursor(cam, screenPoint, depth);
            }
        }

        if (bestBone == null) return false;
        part = bestPart;
        bone = bestBone;
        worldPoint = bestWorld;
        return true;
    }

    private static Vector3 WorldUnderCursor(Camera cam, Vector2 screenPoint, float depth)
    {
        return cam.ScreenToWorldPoint(new Vector3(screenPoint.x, screenPoint.y, depth));
    }

    private static void ResolvePart(int chain, int seg, float t, Animator rig,
        out PetBodyPart part, out Transform bone)
    {
        part = PetBodyPart.None;
        bone = null;
        switch (chain)
        {
            case 0: // Hips → Spine → Chest → Neck → Head
                if (seg == 0)
                {
                    part = PetBodyPart.Waist;
                    bone = rig.GetBoneTransform(HumanBodyBones.Hips);
                }
                else if (seg == 1)
                {
                    part = PetBodyPart.Chest;
                    bone = rig.GetBoneTransform(HumanBodyBones.Spine) ?? rig.GetBoneTransform(HumanBodyBones.Chest);
                }
                else if (seg == 2)
                {
                    part = PetBodyPart.Chest;
                    bone = rig.GetBoneTransform(HumanBodyBones.Chest) ?? rig.GetBoneTransform(HumanBodyBones.Spine);
                }
                else
                {
                    part = PetBodyPart.Head;
                    bone = rig.GetBoneTransform(HumanBodyBones.Head);
                }
                return;

            case 1: // left arm
            case 2: // right arm
            {
                bool left = chain == 1;
                var upper = rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
                var lower = rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                var hand = rig.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                if (seg == 0)
                {
                    part = left ? PetBodyPart.LeftArm : PetBodyPart.RightArm;
                    bone = upper;
                }
                else if (seg == 1)
                {
                    part = left ? PetBodyPart.LeftArm : PetBodyPart.RightArm;
                    bone = t < 0.5f ? upper : lower;
                }
                else
                {
                    if (t >= 0.5f)
                    {
                        part = left ? PetBodyPart.LeftHand : PetBodyPart.RightHand;
                        bone = hand ?? lower;
                    }
                    else
                    {
                        part = left ? PetBodyPart.LeftArm : PetBodyPart.RightArm;
                        bone = lower ?? upper;
                    }
                }
                return;
            }

            case 3: // left leg
            case 4: // right leg
            {
                bool left = chain == 3;
                var upper = rig.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
                var lower = rig.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
                var foot = rig.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
                if (seg == 0)
                {
                    part = left ? PetBodyPart.LeftLeg : PetBodyPart.RightLeg;
                    bone = upper;
                }
                else if (seg == 1)
                {
                    part = left ? PetBodyPart.LeftLeg : PetBodyPart.RightLeg;
                    bone = t < 0.5f ? upper : lower;
                }
                else
                {
                    if (t >= 0.5f)
                    {
                        part = left ? PetBodyPart.LeftFoot : PetBodyPart.RightFoot;
                        bone = foot ?? lower;
                    }
                    else
                    {
                        part = left ? PetBodyPart.LeftLeg : PetBodyPart.RightLeg;
                        bone = lower ?? upper;
                    }
                }
                return;
            }
        }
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

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        if (len2 < 0.0001f) { t = 0f; return Vector2.Distance(p, a); }
        t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return Vector2.Distance(p, a + ab * t);
    }
}
