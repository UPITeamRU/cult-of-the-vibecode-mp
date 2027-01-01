using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Lamb.UI;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class InteractLock
{
	private const float MatchRadius = 1.5f;

	private const float FreeForSeconds = 0.3f;

	private const float MaxHeldSeconds = 12f;

	private const float RemoteStaleSeconds = 15f;

	private const float BlockedNoticeCooldown = 2.5f;

	private static readonly HashSet<string> Shared = new HashSet<string>
	{
		"Interaction_PlayerBuild",
		"Interaction_PlayerBuildProject",
		"Interaction_RepairStructure",
		"interaction_CollapsedBed",
		"Interaction_Extinguish",
		"Interaction_Chest",
		"Interaction_ChestBossRoom",
		"Interaction_WeaponSelectionPodium",
		"Interaction_WeaponItem",
		"Interaction_CurseItem",
		"Interaction_TarotCard",
		"Interaction_PickUpLoot",
		"Interaction_RedHeart",
		"Interaction_BlueHeart",
		"Interaction_BlackHeart",
		"Interaction_FireHeart",
		"Interaction_IceHeart",
		"Interaction_PermanentHeart",
		"Interaction_Woodcutting",
		"Interaction_WoodcuttingRubble",
		"Interaction_DigUpStump",
		"Interaction_Berries",
		"Interaction_Weed",
		"Interaction_PlayerClearRubble",
		"Interaction_Fishing",
		"FarmPlot",
		"Interaction_BaseDungeonDoor",
		"Interaction_NextFloor",
		"Interaction_LockedDoor",
		"Interaction_WolfDoor",
		"Interaction_DoctrineStone",
		"BuildingShrine",
		"BuildingShrinePassive",
		"Interaction_DiscipleCollectionShrine",
		"Interaction_RatauShrine"
	};

	private static string _localType;

	private static Vector3 _localPosition;

	private static bool _localBusy;

	private static float _freeSince = -1f;

	private static float _localSince;

	private static Interaction _localInteraction;

	private static string _remoteType;

	private static Vector3 _remotePosition;

	private static uint _remoteEpoch;

	private static int _remoteLocation;

	private static bool _remoteBusy;

	private static float _remoteSince;

	private static float _nextBlockedNotice;

	public static bool LocalBusy => _localBusy;

	public static void Register()
	{
		MpSession.Register(MsgId.InteractLock, OnLock);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_localBusy = false;
			_remoteBusy = false;
			_localInteraction = null;
		};
	}

	internal static void ForceRelease()
	{
		_remoteBusy = false;
		if (_localBusy)
		{
			Release();
		}
		else
		{
			_localInteraction = null;
		}
	}

	private static bool IsExempt(Interaction interaction)
	{
		if (interaction == null)
		{
			return true;
		}
		if (interaction.AutomaticallyInteract)
		{
			return true;
		}
		if (interaction is Interaction_SimpleConversation || interaction is Interaction_TempleAltar || interaction is Interaction_Fishing)
		{
			return true;
		}
		return Shared.Contains(interaction.GetType().Name);
	}

	public static bool BlockedByPeer(Interaction interaction)
	{
		if (!MpSession.Connected || !_remoteBusy || interaction == null || IsExempt(interaction))
		{
			return false;
		}
		if (_remoteEpoch != MpSession.RoomEpoch || _remoteLocation != (int)PlayerFarming.Location)
		{
			_remoteBusy = false;
			return false;
		}
		if (Time.unscaledTime - _remoteSince > 15f)
		{
			_remoteBusy = false;
			MpLog.Info(MpSession.PeerName + "'s hold on " + _remoteType + " went stale; ignoring it");
			return false;
		}
		string name = interaction.GetType().Name;
		if (name != _remoteType)
		{
			return false;
		}
		if ((interaction.transform.position - _remotePosition).sqrMagnitude > 2.25f)
		{
			return false;
		}
		if (Time.unscaledTime >= _nextBlockedNotice)
		{
			_nextBlockedNotice = Time.unscaledTime + BlockedNoticeCooldown;
			MpSession.Say("in use by " + MpSession.PeerName);
		}
		return true;
	}

	public static void LocalStarted(Interaction interaction, StateMachine state)
	{
		if (!MpSession.Connected || interaction == null || state == null || IsExempt(interaction))
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (!(local == null) && !(state.gameObject != local.gameObject))
		{
			string name = interaction.GetType().Name;
			_localType = name;
			_localPosition = interaction.transform.position;
			_localInteraction = interaction;
			_localSince = Time.unscaledTime;
			_localBusy = true;
			_freeSince = -1f;
			Send(busy: true);
		}
	}

	private static void Tick()
	{
		if (!_localBusy || !MpSession.Connected)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null)
		{
			Release();
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (_localInteraction == null || !_localInteraction.isActiveAndEnabled || unscaledTime - _localSince > 12f)
		{
			Release();
			return;
		}
		if (!IsFree(local))
		{
			_freeSince = -1f;
			return;
		}
		if (_freeSince < 0f)
		{
			_freeSince = unscaledTime;
		}
		if (unscaledTime - _freeSince >= 0.3f)
		{
			Release();
		}
	}

	private static bool IsFree(PlayerFarming local)
	{
		if (UIMenuBase.ActiveMenus.Count > 0)
		{
			return false;
		}
		if (MMConversation.isPlaying && !MMConversation.isBark)
		{
			return false;
		}
		if (local.GoToAndStopping)
		{
			return false;
		}
		StateMachine.State state = ((local.state != null) ? local.state.CURRENT_STATE : StateMachine.State.Idle);
		if (state != StateMachine.State.Idle && state != StateMachine.State.Moving && state != StateMachine.State.Dodging)
		{
			return state == StateMachine.State.Attacking;
		}
		return true;
	}

	private static void Release()
	{
		_localBusy = false;
		_localInteraction = null;
		Send(busy: false);
	}

	private static void Send(bool busy)
	{
		string type = _localType ?? "";
		Vector3 position = _localPosition;
		uint epoch = MpSession.RoomEpoch;
		int location = (int)PlayerFarming.Location;
		MpSession.Send(MsgId.InteractLock, (NetWriter w) =>
		{
			w.WriteBool(busy);
			w.WriteString(type);
			w.WriteVector3(position);
			w.WriteUInt(epoch);
			w.WriteInt(location);
		}, reliable: true);
	}

	private static void OnLock(NetReader reader)
	{
		bool remoteBusy = reader.ReadBool();
		string remoteType = reader.ReadString();
		Vector3 remotePosition = reader.ReadVector3();
		uint remoteEpoch = reader.Remaining >= 4 ? reader.ReadUInt() : MpSession.RoomEpoch;
		int remoteLocation = reader.Remaining >= 4 ? reader.ReadInt() : (int)PlayerFarming.Location;
		_remoteBusy = remoteBusy;
		_remoteType = remoteType;
		_remotePosition = remotePosition;
		_remoteEpoch = remoteEpoch;
		_remoteLocation = remoteLocation;
		_remoteSince = Time.unscaledTime;
	}
}
