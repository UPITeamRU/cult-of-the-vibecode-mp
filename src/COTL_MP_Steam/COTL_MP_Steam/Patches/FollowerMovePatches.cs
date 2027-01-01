using System;
using System.Runtime.CompilerServices;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Spine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class FollowerMovePatches
{
	private sealed class FollowerHolder
	{
		public Follower Value;
	}

	private static readonly ConditionalWeakTable<SimpleSpineAnimator, FollowerHolder> AnimatorOwners = new ConditionalWeakTable<SimpleSpineAnimator, FollowerHolder>();

	private static bool IsPuppetAnimator(SimpleSpineAnimator animator)
	{
		if (animator == null)
		{
			return false;
		}
		if (!AnimatorOwners.TryGetValue(animator, out FollowerHolder holder))
		{
			holder = new FollowerHolder
			{
				Value = animator.GetComponentInParent<Follower>()
			};
			AnimatorOwners.Add(animator, holder);
		}
		return holder.Value != null && FollowerMoveSync.IsPuppet(holder.Value) && !FollowerCommandSync.IsLocalTarget(holder.Value);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "UpdateMovement")]
	private static bool PuppetFollowersDoNotWalk(Follower __instance)
	{
		if (__instance == null || !FollowerMoveSync.IsPuppet(__instance))
		{
			return true;
		}
		return FollowerMoveSync.DrivesLocalPath(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "SetBodyAnimation")]
	private static bool PuppetFollowersKeepHostAnimation(Follower __instance, string animName, ref float __result)
	{
		if (__instance == null || !FollowerMoveSync.IsPuppet(__instance) || FollowerCommandSync.IsLocalTarget(__instance))
		{
			return true;
		}
		// Return actual Spine clip duration instead of 0f so WaitForSeconds(SetBodyAnimation(...)) in rituals doesn't collapse to 0s!
		__result = (!string.IsNullOrEmpty(animName) && __instance.Spine?.Skeleton?.Data != null)
			? (__instance.Spine.Skeleton.Data.FindAnimation(animName)?.Duration ?? 0f)
			: 0f;
		return false;
	}

	/// <summary>
	/// BUG-14: Block queued Track-1 body animations on Guest puppet followers unconditionally
	/// (FollowerMoveSync writes directly to Spine.AnimationState; removing the inverted Replaying bypass
	/// eliminates the 4,113x Track-0 contention storm).
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "AddBodyAnimation")]
	private static bool PuppetFollowersKeepHostQueuedAnimation(Follower __instance)
	{
		if (__instance == null || FollowerCommandSync.IsLocalTarget(__instance))
		{
			return true;
		}
		return !FollowerMoveSync.IsPuppet(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "SetFaceAnimation")]
	private static bool PuppetFollowersKeepHostFace(Follower __instance)
	{
		if (__instance == null || !FollowerMoveSync.IsPuppet(__instance) || FollowerCommandSync.IsLocalTarget(__instance))
		{
			return true;
		}
		Diagnostics.Count("followerface-blocked");
		return false;
	}

	/// <summary>
	/// BUG-14: Block Spine.AnimationState.Start -> SetEmotionAnimation from overwriting Track 0
	/// whenever FollowerMoveSync writes Track 1 on mirrored Guest followers.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "SetEmotionAnimation", new Type[] { })]
	private static bool PuppetFollowersKeepHostEmotion(Follower __instance)
	{
		if (__instance == null || FollowerCommandSync.IsLocalTarget(__instance))
		{
			return true;
		}
		return !FollowerMoveSync.IsPuppet(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Follower), "SetEmotionAnimation", new Type[] { typeof(TrackEntry) })]
	private static bool PuppetFollowersKeepHostEmotionOnTrack(Follower __instance)
	{
		if (__instance == null || FollowerCommandSync.IsLocalTarget(__instance))
		{
			return true;
		}
		return !FollowerMoveSync.IsPuppet(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "Dir", MethodType.Setter)]
	private static bool PuppetFollowerAnimatorNoDirOverwrite(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "ChangeStateAnimation")]
	private static bool PuppetFollowerAnimatorNoChangeState(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "ResetAnimationsToDefaults")]
	private static bool PuppetFollowerAnimatorNoResetDefaults(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	/// <summary>
	/// BUG-14: Follower.Init sets SimpleAnimator.AnimationTrack = 1.
	/// Blocking SimpleSpineAnimator writes ONLY on puppet followers eliminates all 8,835+
	/// Track-1 animation contention frames while never touching players or enemies.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "UpdateAnimFromState")]
	private static bool PuppetFollowerAnimatorNoStateOverwrite(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "Update")]
	private static bool PuppetFollowerAnimatorNoUpdateOverwrite(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "Animate", new Type[] { typeof(string), typeof(int), typeof(bool) })]
	private static bool PuppetFollowerAnimatorNoAnimate3(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "Animate", new Type[] { typeof(string), typeof(int), typeof(bool), typeof(float) })]
	private static bool PuppetFollowerAnimatorNoAnimate4(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(SimpleSpineAnimator), "AddAnimate", new Type[] { typeof(string), typeof(int), typeof(bool), typeof(float) })]
	private static bool PuppetFollowerAnimatorNoAddAnimate(SimpleSpineAnimator __instance)
	{
		return !IsPuppetAnimator(__instance);
	}
}
