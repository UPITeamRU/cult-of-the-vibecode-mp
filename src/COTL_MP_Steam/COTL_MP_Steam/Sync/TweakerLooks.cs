using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CustomSpineLoader.Api;

namespace COTL_MP_Steam.Sync;

internal static class TweakerLooks
{
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static IReadOnlyList<int> Ids()
	{
		return CultTweakerApi.FollowerLookIds();
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static string Look(int followerId)
	{
		return CultTweakerApi.FollowerLook(followerId);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static bool Apply(int followerId, string look)
	{
		return CultTweakerApi.ApplyFollowerLook(followerId, look);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void Mirror(bool on)
	{
		CultTweakerApi.MirrorFollowerLooks(on);
	}
}
