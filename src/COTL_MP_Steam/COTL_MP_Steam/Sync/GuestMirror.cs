using System;
using System.Reflection;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class GuestMirror
{
	private const byte Died = 0;

	private const byte Left = 1;

	private const byte StrikeFollower = 0;

	private const byte StrikeStructure = 1;

	private const byte StrikeBrain = 2;

	private const byte StrikeNearPlayer = 3;

	private const float WeatherRetrySeconds = 20f;

	private static int _simDepth;

	private static int _hostLocation = -1;

	private static bool _loggedActive;

	private static bool _hostDecidingStrike;

	private static int _hostWeather = -1;

	private static float _weatherAppliedAt;

	private static readonly FieldInfo StrikesThisBlizzard = AccessTools.Field(typeof(SeasonsManager), "lightningStrikesThisBlizzard");

	private static bool _loggedBaseSimActive;

	public static bool Active
	{
		get
		{
			bool flag = MpSession.IsClient && MpSession.Connected && Features.On(Feature.GuestMirror) && Synced((int)PlayerFarming.Location) && Synced(_hostLocation);
			if (flag && !_loggedActive)
			{
				_loggedActive = true;
				MpLog.Info("mirroring " + MpSession.PeerName + "'s base simulation; this side stops rolling its own");
			}
			return flag;
		}
	}

	/// <summary>
	/// BUG-04: True whenever connected as Guest with GuestMirror enabled — even while in Dungeons!
	/// Prevents Guest's local TimeManager.Simulate / Base simulation from ticking orphaned BuildSites,
	/// weeds, rubble, or follower tasks off-screen while Host runs the authoritative base simulation.
	/// </summary>
	public static bool BaseSimulationSuppressed
	{
		get
		{
			bool flag = MpSession.IsClient && MpSession.Connected && Features.On(Feature.GuestMirror);
			if (flag != _loggedBaseSimActive)
			{
				_loggedBaseSimActive = flag;
				if (flag)
				{
					MpLog.Info("host owns base simulation for the entire session (including during crusades)");
				}
			}
			return flag;
		}
	}

	public static bool SimulationDecides
	{
		get
		{
			if (_simDepth > 0)
			{
				return BaseSimulationSuppressed;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.FollowerRemoved, OnFollowerRemoved);
		MpSession.Register(MsgId.LightningStrike, OnLightningStrike);
		MpSession.OnStopped += () =>
		{
			_simDepth = 0;
			_hostLocation = -1;
			_loggedActive = false;
			_loggedBaseSimActive = false;
			_hostDecidingStrike = false;
			_hostWeather = -1;
		};
	}

	public static void EnterSimulation()
	{
		_simDepth++;
	}

	public static void ExitSimulation()
	{
		if (_simDepth > 0)
		{
			_simDepth--;
		}
	}

	public static void HostLocationIs(int location)
	{
		_hostLocation = location;
	}

	public static bool Mirrored(FollowerBrain brain)
	{
		if (brain?.Info != null)
		{
			return FollowerMoveSync.IsPuppetId(brain.Info.ID);
		}
		return false;
	}

	public static bool Skip(string what)
	{
		if (!BaseSimulationSuppressed)
		{
			return false;
		}
		Diagnostics.Count("mirror-" + what);
		return true;
	}

	public static bool SkipInSimulation(string what)
	{
		if (!SimulationDecides)
		{
			return false;
		}
		Diagnostics.Count("mirror-" + what);
		return true;
	}

	public static bool SkipForMirrored(FollowerBrain brain, string what, bool onlyInSimulation)
	{
		if (onlyInSimulation)
		{
			if (!SimulationDecides)
			{
				return false;
			}
		}
		else if (!Active || !Mirrored(brain))
		{
			return false;
		}
		Diagnostics.Count("mirror-" + what);
		return true;
	}

	private static bool Synced(int location)
	{
		FollowerLocation loc = (FollowerLocation)location;
		return loc == FollowerLocation.Base || loc == FollowerLocation.Church || loc == FollowerLocation.DoorRoom || loc == FollowerLocation.DLC_ShrineRoom;
	}

	public static void HostFollowerDied(int id)
	{
		SendRemoved(id, 0);
	}

	public static void HostFollowerLeft(int id)
	{
		SendRemoved(id, 1);
	}

	private static void SendRemoved(int id, byte kind)
	{
		if (MpSession.IsHost && MpSession.Connected)
		{
			MpSession.Send(MsgId.FollowerRemoved, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteByte(kind);
			}, reliable: true);
		}
	}

	private static void OnFollowerRemoved(NetReader reader)
	{
		int num = reader.ReadInt();
		byte b = reader.ReadByte();
		if (MpSession.IsClient && BaseSimulationSuppressed)
		{
			if (RitualSync.Active)
			{
				MpLog.Info(string.Format("follower {0} {1} on {2}'s side during a ritual; the ritual here handles it", num, (b == 0) ? "died" : "left", MpSession.PeerName));
			}
			else
			{
				FollowerRosterSync.RemoveNow(num, (b == 0) ? "died" : "left the cult");
			}
		}
	}

	public static void HostDecidingStrike(bool deciding)
	{
		_hostDecidingStrike = deciding && MpSession.IsHost && MpSession.Connected;
	}

	public static bool GuestSkipsLightning()
	{
		if (!Skip("lightning"))
		{
			return false;
		}
		try
		{
			if (StrikesThisBlizzard != null)
			{
				StrikesThisBlizzard.SetValue(null, (int)StrikesThisBlizzard.GetValue(null) + 1);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("counting a skipped lightning strike: " + ex.Message);
		}
		return true;
	}

	public static void HostStrikeOnFollower(Follower follower)
	{
		if (_hostDecidingStrike && follower?.Brain?.Info != null)
		{
			SendStrike(0, follower.Brain.Info.ID);
		}
	}

	public static void HostStrikeOnStructure(Structure structure)
	{
		if (_hostDecidingStrike && structure?.Brain?.Data != null)
		{
			SendStrike(1, structure.Brain.Data.ID);
		}
	}

	public static void HostStrikeOnBrain(StructureBrain brain)
	{
		if (_hostDecidingStrike && brain?.Data != null)
		{
			SendStrike(2, brain.Data.ID);
		}
	}

	public static void HostStrikeNearPlayer()
	{
		if (_hostDecidingStrike)
		{
			SendStrike(3, -1);
		}
	}

	private static void SendStrike(byte kind, int id)
	{
		MpSession.Send(MsgId.LightningStrike, (NetWriter w) =>
		{
			w.WriteByte(kind);
			w.WriteInt(id);
		}, reliable: true);
		MpLog.Info($"lightning {StrikeName(kind)} {id}; told {MpSession.PeerName}");
	}

	private static string StrikeName(byte kind)
	{
		return kind switch
		{
			2 => "hit structure", 
			1 => "aimed at structure", 
			0 => "aimed at follower", 
			_ => "near a player", 
		};
	}

	private static void OnLightningStrike(NetReader reader)
	{
		byte b = reader.ReadByte();
		int ID = reader.ReadInt();
		if (!MpSession.IsClient || !Active)
		{
			return;
		}
		WeatherSystemController instance = WeatherSystemController.Instance;
		try
		{
			switch (b)
			{
			case 0:
			{
				Follower follower = FollowerManager.FindFollowerByID(ID);
				if (!(follower == null))
				{
					if (HUD_Manager.Instance != null)
					{
						HUD_Manager.Instance.SetLightningTarget(new SeasonsManager.LightningTarget(follower));
					}
					follower.LightningStrikeIncoming();
				}
				break;
			}
			case 1:
			{
				Structure structure = FindStructure(ID);
				if (!(structure == null))
				{
					if (HUD_Manager.Instance != null)
					{
						HUD_Manager.Instance.SetLightningTarget(new SeasonsManager.LightningTarget(structure.Brain.Data.Position));
					}
					structure.gameObject.AddComponent<Interaction_LightningStructure>().Configure(structure, structure.GetComponent<Interaction>());
				}
				break;
			}
			case 2:
			{
				if (instance != null && StructureBrain.TryFindBrainByID(in ID, out var result))
				{
					instance.TriggerLightningStrike(result);
				}
				break;
			}
			default:
				if (instance != null && PlayerFarming.Instance != null)
				{
					instance.TriggerLightningStrike();
				}
				break;
			}
			MpLog.Info($"lightning from {MpSession.PeerName}: {StrikeName(b)} {ID}");
		}
		catch (Exception ex)
		{
			MpLog.Warn($"replaying {MpSession.PeerName}'s lightning ({StrikeName(b)} {ID}): {ex.Message}");
		}
	}

	private static Structure FindStructure(int id)
	{
		foreach (Structure structure in Structure.Structures)
		{
			if (structure != null && structure.Brain?.Data != null && structure.Brain.Data.ID == id)
			{
				return structure;
			}
		}
		return null;
	}

	public static void HostWeatherIs(byte type, sbyte strength)
	{
		if (!Active)
		{
			return;
		}
		WeatherSystemController instance = WeatherSystemController.Instance;
		if (instance == null)
		{
			return;
		}
		int num = WeatherWire.PackKey(type, strength);
		int current = WeatherWire.PackKey((byte)instance.CurrentWeatherType, (sbyte)instance.CurrentWeatherStrength);
		if (current == num)
		{
			_hostWeather = num;
		}
		else if (num != _hostWeather || !(Time.unscaledTime - _weatherAppliedAt < 20f))
		{
			_hostWeather = num;
			_weatherAppliedAt = Time.unscaledTime;
			try
			{
				instance.SetWeather((WeatherSystemController.WeatherType)type, (WeatherSystemController.WeatherStrength)strength, 16f, updateLighting: true, allowNone: true);
				MpLog.Info($"weather follows {MpSession.PeerName}: {(WeatherSystemController.WeatherType)type} {(WeatherSystemController.WeatherStrength)strength}");
			}
			catch (Exception ex)
			{
				MpLog.Warn("following the host's weather: " + ex.Message);
			}
		}
	}
}
