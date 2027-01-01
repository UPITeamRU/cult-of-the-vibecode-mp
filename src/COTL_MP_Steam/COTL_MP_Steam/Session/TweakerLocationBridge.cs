using System.Runtime.CompilerServices;
using CustomSpineLoader.APIHelper;
using CustomSpineLoader.MapEditor;
using HarmonyLib;
using MMBiomeGeneration;

namespace COTL_MP_Steam.Session;

internal static class TweakerLocationBridge
{
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static string Current()
	{
		if (DungeonMapPlayback.Active)
		{
			string text = AccessTools.Field(typeof(DungeonMapPlayback), "_mapName")?.GetValue(null) as string;
			if (!string.IsNullOrEmpty(text))
			{
				return text;
			}
		}
		if (LevelPlayback.Active)
		{
			string text2 = LevelPlayback.CurrentLevel?.LevelName;
			if (!string.IsNullOrEmpty(text2))
			{
				return text2;
			}
		}
		string text3 = CustomDungeonName(PlayerFarming.Location) ?? ((BiomeGenerator.Instance != null) ? CustomDungeonName(BiomeGenerator.Instance.DungeonLocation) : null);
		if (text3 != null)
		{
			return text3;
		}
		if (HubSession.Active && !string.IsNullOrEmpty(HubSession.HubName))
		{
			return HubSession.HubName;
		}
		return null;
	}

	private static string CustomDungeonName(FollowerLocation location)
	{
		if (!CustomDungeonManager.CustomDungeonList.TryGetValue(location, out var value))
		{
			return null;
		}
		string text = ((value != null) ? value.DungeonName : null);
		if (!string.IsNullOrWhiteSpace(text))
		{
			return text.Trim();
		}
		return null;
	}
}
