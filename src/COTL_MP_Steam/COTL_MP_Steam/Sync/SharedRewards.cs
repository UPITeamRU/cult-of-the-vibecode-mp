using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using HarmonyLib;
using MMBiomeGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class SharedRewards
{
	private struct Content
	{
		public byte Type;

		public int Equip;

		public int Relic;

		public int Level;

		public bool Same(Content other)
		{
			if (Type == other.Type && Equip == other.Equip && Relic == other.Relic)
			{
				return Level == other.Level;
			}
			return false;
		}

		public override string ToString()
		{
			if (Type != 3)
			{
				return $"{(Interaction_WeaponSelectionPodium.Types)Type} {(EquipmentType)Equip} level {Level}";
			}
			return $"relic {(RelicType)Relic}";
		}
	}

	private struct Spot
	{
		public int Floor;

		public int X;

		public int Y;

		public Vector3 Position;

		public bool Here
		{
			get
			{
				(int, int, int) tuple = CurrentRoom();
				if (Floor == tuple.Item1 && X == tuple.Item2)
				{
					return Y == tuple.Item3;
				}
				return false;
			}
		}
	}

	private struct Outcome
	{
		public Spot Spot;

		public bool Relic;

		public int Picked;

		public byte Tier;

		public int Seed;
	}

	private const float MatchRadius = 0.5f;

	private const float ReserveSeconds = 5f;

	private const float ClaimTimeoutSeconds = 3f;

	private const float OutcomeWaitSeconds = 4.5f;

	private static readonly List<Outcome> Outcomes = new List<Outcome>();

	private static readonly Dictionary<Interaction_Chest, UnityEngine.Random.State> PayoutStreams = new Dictionary<Interaction_Chest, UnityEngine.Random.State>();

	private static float? _forcedRoll;

	private static bool _revealBypass;

	private static bool _hostHadRelic;

	private static readonly MethodInfo RandomValue = AccessTools.PropertyGetter(typeof(UnityEngine.Random), "value");

	private static MethodInfo _revealClosure;

	private static bool _revealClosureSearched;

	private static readonly List<(Spot spot, Content content)> Pending = new List<(Spot, Content)>();

	private static readonly Dictionary<Interaction_WeaponSelectionPodium, Content> LastSent = new Dictionary<Interaction_WeaponSelectionPodium, Content>();

	private static readonly HashSet<string> Closed = new HashSet<string>();

	private static readonly Dictionary<string, float> Reserved = new Dictionary<string, float>();

	private static string _claiming;

	private static float _claimedAt;

	private static bool _bypass;

	private static bool _applying;

	private static List<Interaction_WeaponSelectionPodium> _openBefore;

	public static bool On
	{
		get
		{
			if (MpSession.Connected)
			{
				return Features.SharedRewards;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.PodiumContent, OnContent);
		MpSession.Register(MsgId.PodiumClaim, OnClaim);
		MpSession.Register(MsgId.PodiumResult, OnResult);
		MpSession.Register(MsgId.PodiumClosed, OnClosed);
		MpSession.Register(MsgId.TarotGift, OnTarotGift);
		MpSession.Register(MsgId.RewardOutcome, OnOutcome);
		MpSession.OnStopped += () =>
		{
			Outcomes.Clear();
			PayoutStreams.Clear();
			_forcedRoll = null;
			Pending.Clear();
			LastSent.Clear();
			Closed.Clear();
			Reserved.Clear();
			_claiming = null;
			_bypass = false;
			_applying = false;
			_openBefore = null;
		};
	}

	private static bool Twin(Interaction_WeaponSelectionPodium podium)
	{
		if (!(podium.CoopPodium != null) && !podium.isCoopPodium)
		{
			return podium.initialDungeonEnter;
		}
		return true;
	}

	private static bool Open(Interaction_WeaponSelectionPodium podium)
	{
		if (podium != null && !podium.activated && podium.enabled)
		{
			return podium.Interactable;
		}
		return false;
	}

	private static (int floor, int x, int y) CurrentRoom()
	{
		BiomeRoom biomeRoom = ((BiomeGenerator.Instance != null) ? BiomeGenerator.Instance.CurrentRoom : null);
		return (floor: GameManager.CurrentDungeonFloor, x: biomeRoom?.x ?? 0, y: biomeRoom?.y ?? 0);
	}

	private static Spot SpotOf(Vector3 position)
	{
		(int, int, int) tuple = CurrentRoom();
		return new Spot
		{
			Floor = tuple.Item1,
			X = tuple.Item2,
			Y = tuple.Item3,
			Position = position
		};
	}

	private static string Key(Spot spot)
	{
		return $"{spot.Floor}:{spot.X},{spot.Y}:{Mathf.RoundToInt(spot.Position.x * 4f)},{Mathf.RoundToInt(spot.Position.y * 4f)}";
	}

	private static void WriteSpot(NetWriter writer, Spot spot)
	{
		writer.WriteInt(spot.Floor);
		writer.WriteInt(spot.X);
		writer.WriteInt(spot.Y);
		writer.WriteVector3(spot.Position);
	}

	private static Spot ReadSpot(NetReader reader)
	{
		return new Spot
		{
			Floor = reader.ReadInt(),
			X = reader.ReadInt(),
			Y = reader.ReadInt(),
			Position = reader.ReadVector3()
		};
	}

	private static Interaction_WeaponSelectionPodium Find(Vector3 position)
	{
		Interaction_WeaponSelectionPodium result = null;
		float num = 0.25f;
		foreach (Interaction_WeaponSelectionPodium podium in Interaction_WeaponSelectionPodium.Podiums)
		{
			if (!(podium == null) && !Twin(podium))
			{
				float sqrMagnitude = (podium.transform.position - position).sqrMagnitude;
				if (!(sqrMagnitude >= num))
				{
					result = podium;
					num = sqrMagnitude;
				}
			}
		}
		return result;
	}

	private static bool IsClosed(string key)
	{
		if (!Closed.Contains(key))
		{
			if (Reserved.TryGetValue(key, out var value))
			{
				return Time.unscaledTime - value < 5f;
			}
			return false;
		}
		return true;
	}

	private static Content ContentOf(Interaction_WeaponSelectionPodium podium)
	{
		return new Content
		{
			Type = (byte)podium.Type,
			Equip = (int)podium.TypeOfWeapon,
			Relic = (int)podium.TypeOfRelic,
			Level = podium.WeaponLevel
		};
	}

	public static void PodiumReady(Interaction_WeaponSelectionPodium podium)
	{
		if (!On || _applying || podium == null || Twin(podium))
		{
			return;
		}
		if (MpSession.IsHost)
		{
			HostSendContent(podium);
			return;
		}
		Vector3 position = podium.transform.position;
		foreach (var (spot, content) in Pending)
		{
			if (spot.Here && !((spot.Position - position).sqrMagnitude >= 0.25f))
			{
				Apply(podium, content);
				break;
			}
		}
	}

	private static void HostSendContent(Interaction_WeaponSelectionPodium podium)
	{
		Content content = ContentOf(podium);
		if (LastSent.TryGetValue(podium, out var value) && value.Same(content))
		{
			return;
		}
		if (LastSent.Count > 32)
		{
			List<Interaction_WeaponSelectionPodium> list = new List<Interaction_WeaponSelectionPodium>();
			foreach (KeyValuePair<Interaction_WeaponSelectionPodium, Content> item in LastSent)
			{
				if (item.Key == null)
				{
					list.Add(item.Key);
				}
			}
			foreach (Interaction_WeaponSelectionPodium item2 in list)
			{
				LastSent.Remove(item2);
			}
		}
		LastSent[podium] = content;
		Spot spot = SpotOf(podium.transform.position);
		MpSession.Send(MsgId.PodiumContent, (NetWriter w) =>
		{
			WriteSpot(w, spot);
			w.WriteByte(content.Type);
			w.WriteInt(content.Equip);
			w.WriteInt(content.Relic);
			w.WriteInt(content.Level);
		}, reliable: true);
		MpLog.Info($"podium at {spot.Position} offers {content}; told {MpSession.PeerName}");
	}

	private static void OnContent(NetReader reader)
	{
		Spot spot = ReadSpot(reader);
		Content content = new Content
		{
			Type = reader.ReadByte(),
			Equip = reader.ReadInt(),
			Relic = reader.ReadInt(),
			Level = reader.ReadInt()
		};
		if (!MpSession.IsClient || !On)
		{
			return;
		}
		Pending.RemoveAll(((Spot spot, Content content) entry) => !entry.spot.Here || (entry.spot.Position - spot.Position).sqrMagnitude < 0.25f);
		if (spot.Here)
		{
			Pending.Add((spot, content));
			Interaction_WeaponSelectionPodium interaction_WeaponSelectionPodium = Find(spot.Position);
			if (!(interaction_WeaponSelectionPodium == null) && (interaction_WeaponSelectionPodium.TypeOfWeapon != EquipmentType.None || interaction_WeaponSelectionPodium.TypeOfRelic != RelicType.None))
			{
				Apply(interaction_WeaponSelectionPodium, content);
			}
		}
	}

	private static void Apply(Interaction_WeaponSelectionPodium podium, Content content)
	{
		if (podium.activated || podium.WeaponTaken || ContentOf(podium).Same(content))
		{
			return;
		}
		_applying = true;
		try
		{
			Interaction_WeaponSelectionPodium.Types type = (Interaction_WeaponSelectionPodium.Types)content.Type;
			if (type == Interaction_WeaponSelectionPodium.Types.Relic)
			{
				RelicType relic = (RelicType)content.Relic;
				podium.ForceSetRelic(relic);
				podium.TypeOfRelic = relic;
				podium.TypeOfWeapon = EquipmentType.None;
				string text = relic.ToString();
				if (podium.ps_relicsBlessed != null)
				{
					podium.ps_relicsBlessed.SetActive(text.Contains("Blessed"));
				}
				if (podium.ps_relicsDammed != null)
				{
					podium.ps_relicsDammed.SetActive(text.Contains("Dammed"));
				}
			}
			else
			{
				podium.Type = type;
				podium.TypeOfRelic = RelicType.None;
				podium.TypeOfWeapon = (EquipmentType)content.Equip;
				podium.IconSpriteRenderer.material = ((type == Interaction_WeaponSelectionPodium.Types.Curse) ? podium.CurseMaterial : podium.WeaponMaterial);
			}
			podium.WeaponLevel = content.Level;
			podium.IconSpriteRenderer.sprite = podium.GetIcon();
			podium.CheckWeaponLevel();
			MpLog.Info($"podium at {podium.transform.position} now offers {MpSession.PeerName}'s {content}");
		}
		catch (Exception ex)
		{
			MpLog.Warn($"showing {MpSession.PeerName}'s podium ({content}): {ex.Message}");
		}
		finally
		{
			_applying = false;
		}
	}

	public static bool GuestMayResummon(Interaction_WeaponSelectionPodium podium)
	{
		if (!On || !MpSession.IsClient || podium == null || Twin(podium) || PodiumSync.Replaying)
		{
			return true;
		}
		// BUG-09: Allow Guest to reroll shared podiums by forwarding reroll request to Host!
		PodiumSync.GuestRequestReroll(podium);
		return false;
	}

	public static bool BeforeInteract(Interaction interaction, StateMachine state)
	{
		_openBefore = null;
		if (!On || interaction == null)
		{
			return true;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || state == null || state.gameObject != local.gameObject)
		{
			return true;
		}
		// BUG-09: Both Host and Guest can initiate Interaction_Tarot in SharedRewards mode!
		// InteractLock prevents simultaneous opening; whichever player opens first gifts the other card via TarotGift.
		if (!(interaction is Interaction_WeaponSelectionPodium interaction_WeaponSelectionPodium) || Twin(interaction_WeaponSelectionPodium))
		{
			return true;
		}
		if (_bypass)
		{
			_openBefore = OpenPodiums();
			return true;
		}
		Spot spot = SpotOf(interaction_WeaponSelectionPodium.transform.position);
		string text = Key(spot);
		if (IsClosed(text))
		{
			MpSession.Say("that podium is already taken");
			return false;
		}
		if (MpSession.IsHost)
		{
			_openBefore = OpenPodiums();
			return true;
		}
		if (_claiming == text && Time.unscaledTime - _claimedAt < 3f)
		{
			return false;
		}
		_claiming = text;
		_claimedAt = Time.unscaledTime;
		MpSession.Send(MsgId.PodiumClaim, (NetWriter w) =>
		{
			WriteSpot(w, spot);
		}, reliable: true);
		MpLog.Info($"asked {MpSession.PeerName} for the podium at {spot.Position}");
		return false;
	}

	private static List<Interaction_WeaponSelectionPodium> OpenPodiums()
	{
		List<Interaction_WeaponSelectionPodium> list = new List<Interaction_WeaponSelectionPodium>();
		foreach (Interaction_WeaponSelectionPodium podium in Interaction_WeaponSelectionPodium.Podiums)
		{
			if (Open(podium) && !Twin(podium))
			{
				list.Add(podium);
			}
		}
		return list;
	}

	public static void AfterInteract(bool ran)
	{
		List<Interaction_WeaponSelectionPodium> openBefore = _openBefore;
		_openBefore = null;
		if (!ran || openBefore == null || !On)
		{
			return;
		}
		List<Vector3> closed = new List<Vector3>();
		foreach (Interaction_WeaponSelectionPodium item in openBefore)
		{
			if (!(item == null) && !Open(item))
			{
				Spot spot = SpotOf(item.transform.position);
				Closed.Add(Key(spot));
				closed.Add(spot.Position);
			}
		}
		if (closed.Count == 0)
		{
			return;
		}
		(int floor, int x, int y) room = CurrentRoom();
		MpSession.Send(MsgId.PodiumClosed, (NetWriter w) =>
		{
			w.WriteInt(room.floor);
			w.WriteInt(room.x);
			w.WriteInt(room.y);
			w.WriteByte((byte)Mathf.Min(closed.Count, 255));
			for (int i = 0; i < closed.Count && i < 255; i++)
			{
				w.WriteVector3(closed[i]);
			}
		}, reliable: true);
		MpLog.Info($"took a shared podium; {closed.Count} podium(s) closed for {MpSession.PeerName}");
	}

	private static void OnClaim(NetReader reader)
	{
		Spot spot = ReadSpot(reader);
		if (MpSession.IsHost && On)
		{
			Interaction_WeaponSelectionPodium interaction_WeaponSelectionPodium = (spot.Here ? Find(spot.Position) : null);
			string key = Key(spot);
			bool granted = interaction_WeaponSelectionPodium != null && Open(interaction_WeaponSelectionPodium) && !IsClosed(key);
			if (granted)
			{
				Reserved[key] = Time.unscaledTime;
			}
			MpSession.Send(MsgId.PodiumResult, (NetWriter w) =>
			{
				WriteSpot(w, spot);
				w.WriteBool(granted);
			}, reliable: true);
			MpLog.Info(string.Format("{0} asked for the podium at {1}: {2}", MpSession.PeerName, spot.Position, granted ? "granted" : "already taken"));
		}
	}

	private static void OnResult(NetReader reader)
	{
		Spot spot = ReadSpot(reader);
		bool flag = reader.ReadBool();
		if (!MpSession.IsClient || !On)
		{
			return;
		}
		_claiming = null;
		Interaction_WeaponSelectionPodium interaction_WeaponSelectionPodium = (spot.Here ? Find(spot.Position) : null);
		PlayerFarming local = Slots.Local;
		if (!flag || interaction_WeaponSelectionPodium == null || local == null || local.state == null)
		{
			MpSession.Say(MpSession.PeerName + " took that podium first");
			MpLog.Info($"the podium at {spot.Position} went to {MpSession.PeerName}");
			return;
		}
		_bypass = true;
		try
		{
			interaction_WeaponSelectionPodium.OnInteract(local.state);
		}
		catch (Exception ex)
		{
			MpLog.Warn("taking the granted podium: " + ex.Message);
		}
		finally
		{
			_bypass = false;
		}
	}

	private static void OnClosed(NetReader reader)
	{
		int num = reader.ReadInt();
		int num2 = reader.ReadInt();
		int num3 = reader.ReadInt();
		byte b = reader.ReadByte();
		List<Vector3> list = new List<Vector3>(b);
		for (int i = 0; i < b; i++)
		{
			list.Add(reader.ReadVector3());
		}
		if (!On)
		{
			return;
		}
		(int, int, int) tuple = CurrentRoom();
		if (num != tuple.Item1 || num2 != tuple.Item2 || num3 != tuple.Item3)
		{
			return;
		}
		int num4 = 0;
		foreach (Vector3 item in list)
		{
			string text = Key(SpotOf(item));
			Closed.Add(text);
			Reserved.Remove(text);
			Interaction_WeaponSelectionPodium interaction_WeaponSelectionPodium = Find(item);
			if (!(interaction_WeaponSelectionPodium == null) && !interaction_WeaponSelectionPodium.activated)
			{
				PodiumSync.MarkTaken(interaction_WeaponSelectionPodium);
				num4++;
			}
		}
		MpLog.Info($"{MpSession.PeerName} took a shared podium; {num4} closed here");
	}

	public static MethodInfo RevealClosure()
	{
		if (_revealClosureSearched)
		{
			return _revealClosure;
		}
		_revealClosureSearched = true;
		MethodInfo[] methods = typeof(Interaction_Chest).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
		foreach (MethodInfo methodInfo in methods)
		{
			if (!methodInfo.Name.StartsWith("<Reveal>"))
			{
				continue;
			}
			try
			{
				foreach (CodeInstruction originalInstruction in PatchProcessor.GetOriginalInstructions(methodInfo))
				{
					if (originalInstruction.Calls(RandomValue))
					{
						_revealClosure = methodInfo;
						return methodInfo;
					}
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn("reading " + methodInfo.Name + ": " + ex.Message);
			}
		}
		MpLog.Warn("could not find the chest reveal's relic roll; shared rewards keep each side's own chest payout");
		return null;
	}

	public static float RelicRoll()
	{
		if (!_forcedRoll.HasValue)
		{
			return UnityEngine.Random.value;
		}
		float value = _forcedRoll.Value;
		_forcedRoll = null;
		return value;
	}

	private static bool WeaponRoom(Interaction_Chest chest)
	{
		BiomeGenerator instance = BiomeGenerator.Instance;
		if (!chest.BlockWeapons && instance != null && instance.CurrentRoom != null && instance.CurrentRoom.HasWeapon)
		{
			return !instance.OnboardingDungeon5;
		}
		return false;
	}

	private static int FindOutcome(Interaction_Chest chest)
	{
		Vector3 position = chest.transform.position;
		for (int i = 0; i < Outcomes.Count; i++)
		{
			Outcome outcome = Outcomes[i];
			if (outcome.Spot.Here && (outcome.Spot.Position - position).sqrMagnitude < 0.25f)
			{
				return i;
			}
		}
		return -1;
	}

	public static bool GuestReveal(Interaction_Chest chest)
	{
		if (!On || !MpSession.IsClient || _revealBypass || chest == null || chest.givenReward || WeaponRoom(chest))
		{
			return true;
		}
		if (RevealClosure() == null || FindOutcome(chest) >= 0 || NetRunner.Instance == null)
		{
			return true;
		}
		NetRunner.Instance.StartCoroutine(RevealWhenTold(chest));
		return false;
	}

	private static IEnumerator RevealWhenTold(Interaction_Chest chest)
	{
		float deadline = Time.unscaledTime + 2f;
		while (chest != null && FindOutcome(chest) < 0 && Time.unscaledTime < deadline)
		{
			yield return null;
		}
		if (chest == null)
		{
			yield break;
		}
		if (FindOutcome(chest) < 0)
		{
			MpLog.Warn($"no chest payout from {MpSession.PeerName} within {2f}s; rolling here");
		}
		_revealBypass = true;
		try
		{
			chest.Reveal();
		}
		finally
		{
			_revealBypass = false;
		}
	}

	public static void BeforePayout(Interaction_Chest chest)
	{
		if (!On || chest == null)
		{
			return;
		}
		BiomeGenerator instance = BiomeGenerator.Instance;
		if (MpSession.IsHost)
		{
			_hostHadRelic = instance != null && instance.HasSpawnedRelic;
			return;
		}
		int num = FindOutcome(chest);
		if (num >= 0)
		{
			Outcome outcome = Outcomes[num];
			Outcomes.RemoveAt(num);
			chest.pickedReward = (RewardsItem.ChestRewards)outcome.Picked;
			if (outcome.Relic && instance != null)
			{
				instance.HasSpawnedRelic = false;
			}
			_forcedRoll = (outcome.Relic ? (-1f) : 2f);
			SetTier(chest, (Interaction_Chest.ChestType)outcome.Tier);
			StartStream(chest, outcome.Seed);
			MpLog.Info(string.Format("chest payout follows {0}: {1}, payout seed {2}", MpSession.PeerName, outcome.Relic ? "relic podium" : $"{chest.TypeOfChest} chest", outcome.Seed));
		}
	}

	private static void SetTier(Interaction_Chest chest, Interaction_Chest.ChestType tier)
	{
		if (tier == Interaction_Chest.ChestType.None || chest.TypeOfChest == tier)
		{
			return;
		}
		MpLog.Info($"chest tier {chest.TypeOfChest} here, {tier} for {MpSession.PeerName}; using {tier}");
		chest.TypeOfChest = tier;
		try
		{
			if (chest.Spine != null)
			{
				chest.Spine.skeleton.SetSkin(tier.ToString());
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn($"chest skin {tier}: {ex.Message}");
		}
	}

	private static void StartStream(Interaction_Chest chest, int seed)
	{
		if (PayoutStreams.Count > 16)
		{
			List<Interaction_Chest> list = new List<Interaction_Chest>();
			foreach (KeyValuePair<Interaction_Chest, UnityEngine.Random.State> payoutStream in PayoutStreams)
			{
				if (payoutStream.Key == null)
				{
					list.Add(payoutStream.Key);
				}
			}
			foreach (Interaction_Chest item in list)
			{
				PayoutStreams.Remove(item);
			}
		}
		UnityEngine.Random.State state = UnityEngine.Random.state;
		UnityEngine.Random.InitState(seed);
		PayoutStreams[chest] = UnityEngine.Random.state;
		UnityEngine.Random.state = state;
	}

	public static object EnterPayoutStream(Interaction_Chest chest)
	{
		if (chest == null || !PayoutStreams.TryGetValue(chest, out var value))
		{
			return null;
		}
		UnityEngine.Random.State state = UnityEngine.Random.state;
		UnityEngine.Random.state = value;
		return state;
	}

	public static void ExitPayoutStream(Interaction_Chest chest, object outside, bool finished)
	{
		if (!(outside is UnityEngine.Random.State state))
		{
			return;
		}
		if (chest != null)
		{
			if (finished)
			{
				PayoutStreams.Remove(chest);
			}
			else
			{
				PayoutStreams[chest] = UnityEngine.Random.state;
			}
		}
		UnityEngine.Random.state = state;
	}

	public static void RewardSelected(Interaction_Chest chest)
	{
		if (On && !(chest == null) && PayoutStreams.ContainsKey(chest))
		{
			MpLog.Info($"chest at {chest.transform.position} rolled {chest.pickedReward} ({chest.Reward}), {chest.TypeOfChest}, on the shared payout stream");
		}
	}

	public static void AfterPayout(Interaction_Chest chest)
	{
		_forcedRoll = null;
		if (On && MpSession.IsHost && !(chest == null) && !WeaponRoom(chest))
		{
			BiomeGenerator instance = BiomeGenerator.Instance;
			bool relic = !_hostHadRelic && instance != null && instance.HasSpawnedRelic;
			int picked = (int)chest.pickedReward;
			byte tier = (byte)chest.TypeOfChest;
			int seed = UnityEngine.Random.Range(1, int.MaxValue);
			StartStream(chest, seed);
			Spot spot = SpotOf(chest.transform.position);
			MpSession.Send(MsgId.RewardOutcome, (NetWriter w) =>
			{
				WriteSpot(w, spot);
				w.WriteBool(relic);
				w.WriteInt(picked);
				w.WriteByte(tier);
				w.WriteInt(seed);
			}, reliable: true);
			MpLog.Info(string.Format("chest payout here: {0}, payout seed {1}; told {2}", relic ? "relic podium" : $"{chest.TypeOfChest} chest", seed, MpSession.PeerName));
		}
	}

	private static void OnOutcome(NetReader reader)
	{
		Spot spot = ReadSpot(reader);
		bool relic = reader.ReadBool();
		int picked = reader.ReadInt();
		byte tier = reader.ReadByte();
		int seed = reader.ReadInt();
		if (MpSession.IsClient && On)
		{
			Outcomes.RemoveAll((Outcome entry) => !entry.Spot.Here);
			if (spot.Here)
			{
				Outcomes.Add(new Outcome
				{
					Spot = spot,
					Relic = relic,
					Picked = picked,
					Tier = tier,
					Seed = seed
				});
			}
		}
	}

	public static void HostGaveTarot(TarotCards.TarotCard card, PlayerFarming receiver)
	{
		LocalGaveTarot(card, receiver);
	}

	public static void LocalGaveTarot(TarotCards.TarotCard card, PlayerFarming receiver)
	{
		if (On && MpSession.Connected && card != null && !(receiver == null) && Slots.IsRemote(receiver))
		{
			int type = (int)card.CardType;
			int upgrade = card.UpgradeIndex;
			MpSession.Send(MsgId.TarotGift, (NetWriter w) =>
			{
				w.WriteInt(type);
				w.WriteInt(upgrade);
			}, reliable: true);
			MpLog.Info($"tarot: the other card ({card.CardType}) goes to {MpSession.PeerName}");
		}
	}

	private static void OnTarotGift(NetReader reader)
	{
		TarotCards.Card card = (TarotCards.Card)reader.ReadInt();
		int num = reader.ReadInt();
		if (!MpSession.Connected || !On)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null)
		{
			return;
		}
		Interaction_Tarot[] array = UnityEngine.Object.FindObjectsOfType<Interaction_Tarot>();
		foreach (Interaction_Tarot interaction_Tarot in array)
		{
			if (!(interaction_Tarot == null))
			{
				interaction_Tarot.Activated = true;
				interaction_Tarot.Interactable = false;
			}
		}
		TarotCards.TarotCard tarotCard = new TarotCards.TarotCard(card, num);
		try
		{
			TrinketManager.AddTrinket(tarotCard, local);
			Toasts.Show(Tone.Neutral, "★", Lang.Get("MP/Toast/Tarot", MpSession.PeerName, card));
			MpLog.Info($"tarot from {MpSession.PeerName}: {card} (upgrade {num})");
		}
		catch (Exception ex)
		{
			MpLog.Warn($"adding {MpSession.PeerName}'s tarot card {card}: {ex.Message}");
			return;
		}
		try
		{
			UITrinketCards.Play(tarotCard, null);
		}
		catch (Exception ex2)
		{
			MpLog.Warn($"showing the tarot card {card}: {ex2.Message}");
		}
	}
}
