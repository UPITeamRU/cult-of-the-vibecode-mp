using System.Collections.Generic;
using BepInEx.Configuration;
using COTL_MP_Steam.Net;

namespace COTL_MP_Steam.Session;

internal static class Features
{
	private const string Section = "SyncSwitches";

	private static readonly (Feature feature, string key, string label, string whenOff)[] Switches = new (Feature, string, string, string)[8]
	{
		(Feature.FollowerMovement, "FollowerMovement", "follower movement", "the guest's followers walk and animate on their own; follower data still syncs every 2 s"),
		(Feature.FollowerLooks, "FollowerLooks", "follower looks", "the guest sees its own follower outfits instead of the host's CultTweaker looks"),
		(Feature.EffectsAndHazards, "EffectsAndHazards", "effects and hazards", "the guest does not see the host's bombs, traps, telegraphs, beams or camera shake; damage is still the host's"),
		(Feature.BossParts, "BossParts", "boss parts", "the extra parts of multi-part bosses are not mirrored to the guest"),
		(Feature.Allies, "Allies", "allies", "neither player sees the allies the other one summons"),
		(Feature.Conversations, "Conversations", "conversations", "each player only sees their own dialogue and is not pulled into the other's"),
		(Feature.GuestMirror, "GuestSimulationMirror", "guest simulation mirror", "the guest's base runs its own follower tasks and random events again instead of mirroring the host's"),
		(Feature.StructureData, "StructureData", "structure contents", "the guest's buildings keep their own contents, fuel, queues, occupants and upgrade levels until the next save transfer")
	};

	private static readonly Dictionary<MsgId, Feature> Owners = new Dictionary<MsgId, Feature>
	{
		[MsgId.FollowerMove] = Feature.FollowerMovement,
		[MsgId.BaseWeeds] = Feature.GuestMirror,
		[MsgId.FollowerAnim] = Feature.FollowerMovement,
		[MsgId.FollowerLook] = Feature.FollowerLooks,
		[MsgId.BombPlay] = Feature.EffectsAndHazards,
		[MsgId.EffectPlay] = Feature.EffectsAndHazards,
		[MsgId.BeamPlay] = Feature.EffectsAndHazards,
		[MsgId.HazardPlay] = Feature.EffectsAndHazards,
		[MsgId.CameraShake] = Feature.EffectsAndHazards,
		[MsgId.EnemyParts] = Feature.BossParts,
		[MsgId.EnemyPartMove] = Feature.BossParts,
		[MsgId.AllySpawn] = Feature.Allies,
		[MsgId.AllySnapshot] = Feature.Allies,
		[MsgId.AllyAnim] = Feature.Allies,
		[MsgId.AllyGone] = Feature.Allies,
		[MsgId.ConversationPlay] = Feature.Conversations,
		[MsgId.ConversationStart] = Feature.Conversations,
		[MsgId.ConversationNext] = Feature.Conversations,
		[MsgId.ConversationAnswer] = Feature.Conversations,
		[MsgId.ConversationEnd] = Feature.Conversations,
		[MsgId.StructureData] = Feature.StructureData
	};

	private static readonly Dictionary<Feature, ConfigEntry<bool>> Entries = new Dictionary<Feature, ConfigEntry<bool>>();

	private static ConfigEntry<bool> _sharedRewardsEntry;

	private static uint _off;

	public static bool SharedRewards { get; private set; }

	public static ConfigEntry<bool> SharedRewardsEntry => _sharedRewardsEntry;

	public static int Count => Switches.Length;

	public static IEnumerable<(Feature feature, string key)> All()
	{
		(Feature feature, string key, string label, string whenOff)[] switches = Switches;
		for (int i = 0; i < switches.Length; i++)
		{
			var (item, item2, _, _) = switches[i];
			yield return (feature: item, key: item2);
		}
	}

	public static ConfigEntry<bool> Entry(Feature feature)
	{
		if (!Entries.TryGetValue(feature, out var value))
		{
			return null;
		}
		return value;
	}

	public static int OffInConfig()
	{
		int num = 0;
		foreach (KeyValuePair<Feature, ConfigEntry<bool>> entry in Entries)
		{
			if (!entry.Value.Value)
			{
				num++;
			}
		}
		return num;
	}

	public static int OffThisSession()
	{
		int num = 0;
		(Feature, string, string, string)[] switches = Switches;
		for (int i = 0; i < switches.Length; i++)
		{
			if (!On(switches[i].Item1))
			{
				num++;
			}
		}
		return num;
	}

	public static void Bind(ConfigFile config)
	{
		(Feature, string, string, string)[] switches = Switches;
		for (int i = 0; i < switches.Length; i++)
		{
			var (key, key2, _, text) = switches[i];
			Entries[key] = config.Bind("SyncSwitches", key2, defaultValue: true, "Leave on unless this sync misbehaves. The host's setting applies to both players for the whole session. When off, " + text + ".");
		}
		_sharedRewardsEntry = config.Bind("Rewards", "SharedRewards", defaultValue: false, "The host's setting applies to both players for the whole session. Off: each player gets their own dungeon rewards. On: both players see the same podiums, a podium one player uses is gone for the other, and at the tarot table the host picks first and the other card goes to the guest.");
	}

	public static bool On(Feature feature)
	{
		return (_off & Bit(feature)) == 0;
	}

	public static bool Blocks(MsgId id)
	{
		if (_off != 0 && Owners.TryGetValue(id, out var value))
		{
			return !On(value);
		}
		return false;
	}

	public static void Write(NetWriter writer)
	{
		_off = 0u;
		foreach (KeyValuePair<Feature, ConfigEntry<bool>> entry in Entries)
		{
			if (!entry.Value.Value)
			{
				_off |= Bit(entry.Key);
			}
		}
		writer.WriteUInt(_off);
		if (_off != 0)
		{
			MpLog.Warn("sync switched off for this session: " + Describe());
		}
		SharedRewards = _sharedRewardsEntry != null && _sharedRewardsEntry.Value;
		writer.WriteBool(SharedRewards);
		MpLog.Info("dungeon rewards are " + (SharedRewards ? "shared" : "per player") + " this session");
	}

	public static void Read(NetReader reader, string hostName)
	{
		_off = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (_off != 0)
		{
			MpLog.Warn(hostName + " switched off for this session: " + Describe());
		}
		SharedRewards = reader.Remaining >= 1 && reader.ReadBool();
		MpLog.Info("dungeon rewards are " + (SharedRewards ? "shared" : "per player") + " this session (" + hostName + "'s setting)");
	}

	public static void Reset()
	{
		_off = 0u;
		SharedRewards = false;
	}

	private static uint Bit(Feature feature)
	{
		return (uint)(1 << (int)feature);
	}

	private static string Describe()
	{
		List<string> list = new List<string>();
		(Feature, string, string, string)[] switches = Switches;
		for (int i = 0; i < switches.Length; i++)
		{
			var (feature, _, item, _) = switches[i];
			if (!On(feature))
			{
				list.Add(item);
			}
		}
		return string.Join(", ", list);
	}
}
