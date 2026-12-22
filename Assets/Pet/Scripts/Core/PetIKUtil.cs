using UnityEngine;

/// <summary>
/// Shared hand-IK cleanup. HandHolder and PetReachIK both have to release both arms when
/// their target becomes invalid; keeping the six weight writes in one place stops one of
/// them from forgetting a hint and leaving a frozen arm behind.
/// </summary>
public static class PetIKUtil
{
    public static void ClearHandIKWeights(Animator animator)
    {
        if (animator == null) return;
        animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f);
        animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
        animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, 0f);
        animator.SetIKPositionWeight(AvatarIKGoal.RightHand, 0f);
        animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);
        animator.SetIKHintPositionWeight(AvatarIKHint.RightElbow, 0f);
    }
}
