using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class ProgressSync
{
	private const float Interval = 2f;

	private const float FullSeconds = 60f;

	private static readonly HashSet<string> Named = new HashSet<string>
	{
		"FirstDoctrineStone", "InitialDoctrineStone", "ShowFirstDoctrineStone", "DoctrineTargetCount",
		"FishCaught", "FishCaughtTotal", "UnlockedCoopRelics", "UnlockedCoopRelicsAndTarots",
		"CurrentUpgradeTreeTier", "DLCCurrentUpgradeTreeTier", "MostRecentTreeUpgrade", "ShrineLevel",
		"CurrentPlayerUpgradeTreeTier", "WeaponAbilityPoints", "DLCUpgradeTreeSnowIncrement",
		"UnlockedUpgrades", "DoctrineUnlockedUpgrades", "UpgradeCoolDowns", "CultFaith", "StaticFaith", "PreviousSermonDayIndex", "PreviousSinSermonDayIndex", "HasPerformedRitual", "HasOnboardedCultLevel", "PleasureEnabled",
		"PleasureRevealed", "PleasureDoctrineEnabled", "PleasureDoctrineOnboarded", "OnboardedPleasure", "OnboardedFollowerPleasure", "HasPerformedPleasureRitual", "HasBuiltPleasureShrine", "ChemachOnboardedSin", "pleasurePointsRedeemed", "pleasurePointsRedeemedFollowerSpoken",
		"pleasurePointsRedeemedTempleFollowerSpoken", "RevealedTutorialTopics",
		"UnlockedStructures", "RevealedStructures", "FollowerSkinsUnlocked", "UnlockedClothing", "ClothingAssigned", "UnlockedFleeces", "PlayerFoundTrinkets", "PlayerFoundRelics",
		"LambTownLevel", "LandResourcesGiven", "RatooFishing_FISH_LOBSTER", "RatooFishing_FISH_CRAB", "RatooFishing_FISH_SQUID", "RatooFishing_FISH_OCTOPUS",
		"CultTraits", "CanReadMinds", "HistoryOfStructures", "SpaceOutDoctrineStones", "ForceDoctrineStones",
		"YngyaOffering", "YngyaRotOfferingsReceived", "RevealedBaseYngyaShrine", "DisableYngyaShrine",
		"WinterDoctrineEnabled", "WinterDoctrineAvailable", "OnboardedCrystalDoctrine",
		"WeaponPool", "CursePool", "PLAYER_HEARTS_LEVEL",
		"TempleLevel", "TempleBorder", "TempleUnlockedBorder5", "TempleUnlockedBorder6",
		"DiscipleAbilityPoints", "DiscipleXP", "DiscipleLevel", "MostRecentPlayerTreeUpgrade"
	};

	private static readonly HashSet<string> Quiet = new HashSet<string> { "CultFaith", "StaticFaith" };

	private static Dictionary<string, FieldInfo> _fields;

	private static readonly Dictionary<string, ulong> LastHash = new Dictionary<string, ulong>();

	private static float _next;

	private static float _nextFull;

	internal static void PushSoon()
	{
		_next = 0f;
	}

	internal static void PushNow()
	{
		_next = 0f;
		Tick();
	}

	internal static void RefreshUpgrades()
	{
		LastHash.Remove("UnlockedUpgrades");
		LastHash.Remove("UnlockedStructures");
		LastHash.Remove("DoctrineUnlockedUpgrades");
		LastHash.Remove("CultTraits");
		LastHash.Remove("CanReadMinds");
		LastHash.Remove("UnlockedFleeces");
		PushSoon();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.Progress, OnProgress);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			LastHash.Clear();
			_nextFull = 0f;
		};
	}

	private static Dictionary<string, FieldInfo> Fields()
	{
		if (_fields != null)
		{
			return _fields;
		}
		_fields = new Dictionary<string, FieldInfo>();
		FieldInfo[] fields = typeof(DataManager).GetFields(BindingFlags.Instance | BindingFlags.Public);
		foreach (FieldInfo fieldInfo in fields)
		{
			string name = fieldInfo.Name;
			bool flag = name.StartsWith("Last") && (name.EndsWith("Declared") || name.StartsWith("LastRanchRitual"));
			if ((Named.Contains(name) || name.StartsWith("Doctrine_")) | flag)
			{
				_fields[name] = fieldInfo;
			}
		}
		return _fields;
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime < _next)
		{
			return;
		}
		_next = unscaledTime + 2f;
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		bool flag = unscaledTime >= _nextFull;
		if (flag)
		{
			_nextFull = unscaledTime + 60f;
		}
		List<KeyValuePair<string, byte[]>> changed = new List<KeyValuePair<string, byte[]>>();
		foreach (KeyValuePair<string, FieldInfo> item in Fields())
		{
			byte[] array;
			try
			{
				array = MessagePackSerializer.Serialize(item.Value.FieldType, item.Value.GetValue(instance), MPSerialization.options);
			}
			catch
			{
				continue;
			}
			ulong num = Hash(array);
			if (flag || !LastHash.TryGetValue(item.Key, out var value) || value != num)
			{
				LastHash[item.Key] = num;
				changed.Add(new KeyValuePair<string, byte[]>(item.Key, array));
			}
		}
		if (changed.Count == 0)
		{
			return;
		}
		MpSession.Send(MsgId.Progress, (NetWriter w) =>
		{
			w.WriteUShort((ushort)changed.Count);
			foreach (KeyValuePair<string, byte[]> item2 in changed)
			{
				w.WriteString(item2.Key);
				w.WriteBytes(item2.Value, 0, item2.Value.Length);
			}
		}, reliable: true);
	}

	private static void OnProgress(NetReader reader)
	{
		ushort num = reader.ReadUShort();
		List<KeyValuePair<string, byte[]>> list = new List<KeyValuePair<string, byte[]>>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(new KeyValuePair<string, byte[]>(reader.ReadString(), reader.ReadBytes()));
		}
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		Dictionary<string, FieldInfo> dictionary = Fields();
		List<string> list2 = new List<string>();
		HashSet<UpgradeSystem.Type> prevUpgrades = null;
		if (instance.UnlockedUpgrades != null)
		{
			prevUpgrades = new HashSet<UpgradeSystem.Type>(instance.UnlockedUpgrades);
		}
		foreach (KeyValuePair<string, byte[]> item in list)
		{
			if (!dictionary.TryGetValue(item.Key, out var value))
			{
				continue;
			}
			try
			{
				if (Hash(MessagePackSerializer.Serialize(value.FieldType, value.GetValue(instance), MPSerialization.options)) != Hash(item.Value))
				{
					value.SetValue(instance, MessagePackSerializer.Deserialize(value.FieldType, item.Value, MPSerialization.options));
					if (!Quiet.Contains(item.Key))
					{
						list2.Add(item.Key);
					}
					if (item.Key == "UnlockedUpgrades" && instance.UnlockedUpgrades != null && prevUpgrades != null)
					{
						bool anyNew = false;
						foreach (UpgradeSystem.Type t in instance.UnlockedUpgrades)
						{
							if (prevUpgrades.Add(t))
							{
								anyNew = true;
								try { UpgradeSystem.OnAbilityUnlocked?.Invoke(t); } catch { }
							}
						}
						if (anyNew)
						{
							try { UpgradeSystem.OnBuildingUnlocked?.Invoke(); } catch { }
						}
					}
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn("reading the host's " + item.Key + ": " + ex.Message);
			}
		}
		if (list2.Contains("YngyaOffering") || list2.Contains("RevealedBaseYngyaShrine") || list2.Contains("DisableYngyaShrine"))
			WoolhavenSync.RefreshShrine();
		if (list2.Count > 0)
		{
			MpLog.Info("progress from the host: " + string.Join(", ", list2.ToArray()));
		}
	}

	private static ulong Hash(byte[] bytes)
	{
		ulong num = 14695981039346656037uL;
		foreach (byte b in bytes)
		{
			num = (num ^ b) * 1099511628211L;
		}
		return num;
	}
}
