using System;
using System.Collections.Generic;
using COTL_MP_Steam.Sync;
using I2.Loc;
using MMBiomeGeneration;

namespace COTL_MP_Steam.Session;

internal static class LocationText
{
	private static readonly Dictionary<FollowerLocation, string> DungeonTerms = new Dictionary<FollowerLocation, string>
	{
		[FollowerLocation.Dungeon1_1] = "Dungeon1_1",
		[FollowerLocation.Dungeon1_2] = "Dungeon1_2",
		[FollowerLocation.Dungeon1_3] = "Dungeon1_3",
		[FollowerLocation.Dungeon1_4] = "Dungeon1_4",
		[FollowerLocation.Dungeon1_5] = "Dungeon1_5",
		[FollowerLocation.Dungeon1_6] = "Dungeon1_6",
		[FollowerLocation.Boss_1] = "Temple1",
		[FollowerLocation.Boss_2] = "Temple2",
		[FollowerLocation.Boss_3] = "Temple3",
		[FollowerLocation.Boss_4] = "Temple4",
		[FollowerLocation.Boss_5] = "Temple5",
		[FollowerLocation.Boss_Wolf] = "Dungeon1_5",
		[FollowerLocation.Boss_Yngya] = "YngyaShrine",
		[FollowerLocation.Endless] = "Temple5"
	};

	private static readonly Dictionary<FollowerLocation, string> HubTerms = new Dictionary<FollowerLocation, string>
	{
		[FollowerLocation.HubShore] = "Location1",
		[FollowerLocation.HubShore_Lighthouse] = "Location1",
		[FollowerLocation.Hub1] = "Location1",
		[FollowerLocation.Hub1_Main] = "Location1",
		[FollowerLocation.Hub1_2] = "Location1",
		[FollowerLocation.Hub1_3] = "Location1",
		[FollowerLocation.Hub1_Swamp] = "Location1",
		[FollowerLocation.Hub1_Berries] = "Location1",
		[FollowerLocation.Hub1_Forest] = "Location1",
		[FollowerLocation.Hub1_Sozo] = "Location2",
		[FollowerLocation.Sozo] = "Location2",
		[FollowerLocation.Sozo_Cave] = "Location2",
		[FollowerLocation.Dungeon_Decoration_Shop1] = "Location3",
		[FollowerLocation.Dungeon_Decoration_Shop1_Inside] = "Location3",
		[FollowerLocation.Dungeon_Location_3] = "Location3",
		[FollowerLocation.Dungeon_Location_4] = "Location4",
		[FollowerLocation.Hub1_RatauOutside] = "RatauHouse",
		[FollowerLocation.Hub1_RatauInside] = "RatauHouse",
		[FollowerLocation.LambTown] = "LambTown",
		[FollowerLocation.HorseTown] = "LambTown",
		[FollowerLocation.DLC_ShrineRoom] = "LambTown",
		[FollowerLocation.Blacksmith_Inside] = "LambTown",
		[FollowerLocation.Yngya_Room] = "LambTown",
		[FollowerLocation.TarotShop_Inside] = "LambTown",
		[FollowerLocation.DecorationShop_Inside] = "LambTown",
		[FollowerLocation.Flockade_Inside] = "LambTown",
		[FollowerLocation.Dead_Whale_Inside] = "LambTown",
		[FollowerLocation.Graveyard_Location] = "Graveyard"
	};

	private static readonly Dictionary<string, string> Fallbacks = new Dictionary<string, string>
	{
		["Dungeon1_1"] = "Darkwood",
		["Dungeon1_2"] = "Anura",
		["Dungeon1_3"] = "Anchordeep",
		["Dungeon1_4"] = "Silk Cradle",
		["Dungeon1_5"] = "Ewefall",
		["Dungeon1_6"] = "The Rot",
		["Temple1"] = "Darkwood Temple",
		["Temple2"] = "Anura Temple",
		["Temple3"] = "Anchordeep Temple",
		["Temple4"] = "Silk Cradle Temple",
		["Temple5"] = "The Gateway",
		["Location1"] = "Pilgrim's Passage",
		["Location2"] = "Spore Grotto",
		["Location3"] = "Smuggler's Sanctuary",
		["Location4"] = "Midas's Cave",
		["RatauHouse"] = "Lonely Shack",
		["LambTown"] = "Woolhaven",
		["Graveyard"] = "Graveyard",
		["YngyaShrine"] = "Yngya's Shrine"
	};

	public static string Current()
	{
		if (!Slots.InPlayableScene)
		{
			return null;
		}
		if (LookSync.Available)
		{
			string text = TweakerLocationBridge.Current();
			if (text != null)
			{
				return text;
			}
		}
		FollowerLocation location = PlayerFarming.Location;
		if ((uint)(location - -1) <= 3u || location == FollowerLocation.DoorRoom || location == FollowerLocation.DLC_DoorRoom)
		{
			return BaseText();
		}
		if (HubTerms.TryGetValue(location, out var value))
		{
			return Name(value);
		}
		if (DungeonTerms.TryGetValue(location, out var value2))
		{
			return Name(value2);
		}
		if (location.ToString().StartsWith("Dungeon") || location.ToString().StartsWith("Boss") || location == FollowerLocation.Missionary || location == FollowerLocation.Demon || location == FollowerLocation.IntroDungeon || location == FollowerLocation.LeftInTheDungeon || location.ToString().StartsWith("BountyRoom") || location.ToString().StartsWith("NextBiomeUnlock"))
		{
			return "Dungeon";
		}
		if (!Enum.IsDefined(typeof(FollowerLocation), location) && BiomeGenerator.Instance != null)
		{
			return "Dungeon";
		}
		return "Hub";
	}

	private static string BaseText()
	{
		int valueOrDefault = (DataManager.Instance?.Followers?.Count).GetValueOrDefault();
		return string.Format("Base · {0} {1}", valueOrDefault, (valueOrDefault == 1) ? "follower" : "followers");
	}

	private static string Name(string term)
	{
		string translation = LocalizationManager.GetTranslation("NAMES/Places/" + term);
		if (!string.IsNullOrWhiteSpace(translation))
		{
			return translation.Trim();
		}
		if (!Fallbacks.TryGetValue(term, out var value))
		{
			return term;
		}
		return value;
	}
}
