using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using Lamb.UI;
using MMBiomeGeneration;
using MMRoomGeneration;
using MMTools;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace COTL_MP_Steam.Sync;

/// <summary>
/// Toggleable 10 Hz + immediate-event JSONL flight recorder matching tools/flight_diff.py schema.
/// OFF by default; enabled via [Diagnostics] FlightRecorder = true or --mp-flight-recorder[=dir].
/// </summary>
internal static class FlightRecorder
{
	private const float SampleInterval = 0.1f;
	private const float FlushInterval = 1.0f;

	private static bool _cliEnabled;
	private static string _cliDir;
	private static StreamWriter _writer;
	private static string _activePath;
	private static int _seq;
	private static float _nextSample;
	private static float _nextFlush;
	private static bool _failed;

	// Optional hooks populated by Wave 2B sync modules for richer telemetry without coupling.
	public static Func<int[]> GetReviveGenerations { get; set; }
	public static Func<(int enemies, int bosses, int orphans)> GetEnemyTelemetry { get; set; }
	public static Func<(Vector3 target, Vector2 velocity)> GetRemotePuppetTelemetry { get; set; }
	public static Func<string> GetTransitionPhase { get; set; }
	public static Func<RoomBounds2D> GetActiveRoomBounds { get; set; }

	static FlightRecorder()
	{
		ParseCommandLine();
	}

	private static void ParseCommandLine()
	{
		try
		{
			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length; i++)
			{
				string a = args[i] ?? string.Empty;
				if (a.Equals("--mp-flight-recorder", StringComparison.OrdinalIgnoreCase))
				{
					_cliEnabled = true;
				}
				else if (a.StartsWith("--mp-flight-recorder=", StringComparison.OrdinalIgnoreCase))
				{
					_cliEnabled = true;
					_cliDir = a.Substring("--mp-flight-recorder=".Length).Trim().Trim('"');
				}
			}
		}
		catch
		{
		}
	}

	public static bool Enabled =>
		!_failed && (_cliEnabled || (Plugin.FlightRecorderEnabled != null && Plugin.FlightRecorderEnabled.Value));

	public static void Register()
	{
		MpSession.OnStopped += Shutdown;
	}

	public static void Tick()
	{
		if (!Enabled || !MpSession.Connected)
			return;

		float now = Time.realtimeSinceStartup;
		if (now >= _nextSample)
		{
			_nextSample = now + SampleInterval;
			WriteRecord(null, null);
		}
		if (_writer != null && now >= _nextFlush)
		{
			_nextFlush = now + FlushInterval;
			try
			{
				_writer.Flush();
			}
			catch (Exception ex)
			{
				Fail("flush", ex);
			}
		}
	}

	public static void RecordEvent(string ev, Dictionary<string, object> detail = null)
	{
		if (!Enabled || !MpSession.Active)
			return;
		WriteRecord(ev, detail);
	}

	public static string BuildStateJson(string ev = null, Dictionary<string, object> detail = null)
	{
		var obj = BuildRecordObject(ev, detail, incrementSeq: false);
		return JsonConvert.SerializeObject(obj, Formatting.None);
	}

	public static void Shutdown()
	{
		if (_writer == null)
			return;
		try
		{
			_writer.Flush();
			_writer.Dispose();
		}
		catch
		{
		}
		finally
		{
			_writer = null;
			_activePath = null;
		}
	}

	private static void EnsureOpen()
	{
		if (_writer != null || _failed)
			return;
		try
		{
			string dir = !string.IsNullOrWhiteSpace(_cliDir)
				? _cliDir
				: Path.Combine(BepInEx.Paths.BepInExRootPath, "flight_logs");
			Directory.CreateDirectory(dir);
			string role = MpSession.IsHost ? "host" : (MpSession.IsClient ? "guest" : "idle");
			string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
			_activePath = Path.Combine(dir, $"flight_{role}_{stamp}.jsonl");
			_writer = new StreamWriter(new FileStream(_activePath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false), 65536);
			_seq = 0;
			_nextFlush = Time.realtimeSinceStartup + FlushInterval;
			MpLog.Info($"[FlightRecorder] recording JSONL trace to {_activePath}");
		}
		catch (Exception ex)
		{
			Fail("open", ex);
		}
	}

	private static void WriteRecord(string ev, Dictionary<string, object> detail)
	{
		EnsureOpen();
		if (_writer == null)
			return;
		try
		{
			var obj = BuildRecordObject(ev, detail, incrementSeq: true);
			_writer.WriteLine(JsonConvert.SerializeObject(obj, Formatting.None));
	if (!string.IsNullOrEmpty(ev))
				_writer.Flush();
		}
		catch (Exception ex)
		{
			Fail("write", ex);
		}
	}

	private static Dictionary<string, object> BuildRecordObject(string ev, Dictionary<string, object> detail, bool incrementSeq)
	{
		int seq = incrementSeq ? ++_seq : _seq;
		string role = MpSession.IsHost ? "host" : (MpSession.IsClient ? "guest" : "idle");
		string scene = SceneManager.GetActiveScene().name ?? "";
		string loc = PlayerFarming.Location.ToString();

		int rx = 0, ry = 0;
		BiomeGenerator bg = BiomeGenerator.Instance;
		if (bg != null)
		{
			rx = bg.CurrentX;
			ry = bg.CurrentY;
		}

		PlayerFarming local = Slots.Local;
		PlayerFarming remote = Slots.Remote;
		Vector3 lpos = local != null ? local.transform.position : Vector3.zero;
		Vector3 rpos = remote != null ? remote.transform.position : Vector3.zero;

		Vector3 ptgt = rpos;
		Vector2 pvel = Vector2.zero;
		if (GetRemotePuppetTelemetry != null)
		{
			try
			{
				(ptgt, pvel) = GetRemotePuppetTelemetry();
			}
			catch
			{
			}
		}

		// Between ChangeRoom/SceneChange and PlacePlayer the old transform and new collider belong to
		// different rooms. Record an unknown result until they describe the same space.
		bool awaitingPlacement = DungeonSync.IsHostTransitioning || DungeonSync.IsGuestTransitioning || BaseRoomSync.Placing || MMTransition.IsPlaying || SceneSync.HasPending;
		RoomBounds2D bounds = awaitingPlacement ? null : TryComputeBounds();
		float[] boundsArr = bounds != null && bounds.IsValid
			? new float[] { Round3(bounds.MinX), Round3(bounds.MinY), Round3(bounds.MaxX), Round3(bounds.MaxY) }
			: null;
		bool? inBounds = awaitingPlacement ? null : true;
		if (local != null && bounds != null && bounds.IsValid)
		{
			inBounds = bounds.Contains(new NetVec2(lpos.x, lpos.y), 0f);
		}
		else if (!awaitingPlacement && local != null && PlayerFarming.Location == FollowerLocation.HubShore)
		{
			inBounds = WalkableRoom.ShoreContains(lpos);
		}

		string lstate = local?.state != null ? local.state.CURRENT_STATE.ToString() : "None";
		string rstate = remote?.state != null ? remote.state.CURRENT_STATE.ToString() : "None";
		float lhp = local?.health != null ? local.health.CurrentHP : 0f;
		float rhp = remote?.health != null ? remote.health.CurrentHP : 0f;
		bool[] ko = new bool[]
		{
			PlayerFarming.players.Count > 0 && PlayerFarming.players[0] != null && PlayerFarming.players[0].IsKnockedOut,
			PlayerFarming.players.Count > 1 && PlayerFarming.players[1] != null && PlayerFarming.players[1].IsKnockedOut
		};

		int[] revGen = GetReviveGenerations != null ? SafeCall(GetReviveGenerations, new int[] { 0, 0 }) : new int[] { 0, 0 };
		(int enemies, int bosses, int orphans) enemyStats = GetEnemyTelemetry != null ? SafeCall(GetEnemyTelemetry, (0, 0, 0)) : CountFallbackEnemies();
		string trans = GetTransitionPhase != null
			? SafeCall(GetTransitionPhase, MMTransition.IsPlaying ? "transitioning" : "idle")
			: (MMTransition.IsPlaying ? "transitioning" : "idle");

		int pendingRel = MpSession.PendingReliableBytes();
		if (pendingRel == int.MaxValue) pendingRel = 0;

		var rec = new Dictionary<string, object>(28)
		{
			["ok"] = true,
			["connected"] = MpSession.Connected,
			["points"] = DataManager.Instance?.AbilityPoints ?? -1,
			["stones"] = DataManager.Instance?.CompletedDoctrineStones ?? -1,
			["pieces"] = DataManager.Instance?.DoctrineCurrentCount ?? -1,
			["last_upgrade"] = DataManager.Instance?.MostRecentTreeUpgrade.ToString(),
			["last_unlocked"] = DataManager.Instance?.UnlockedUpgrades?.Contains(DataManager.Instance.MostRecentTreeUpgrade) == true,
			["playable"] = Slots.InPlayableScene,
			["main_local"] = local != null && PlayerFarming.Instance == local,
			["local_lamb"] = local != null ? (bool?)local.isLamb : null,
			["remote_lamb"] = remote != null ? (bool?)remote.isLamb : null,
			["isolated"] = MpSession.IsLocalLoopback && Patches.DevSandboxPatches.HasIsolatedStorage,
			["v"] = 1,
			["seq"] = seq,
			["t"] = Math.Round((double)Time.realtimeSinceStartup, 4),
			["role"] = role,
			["scene"] = scene,
			["loc"] = loc,
			["rx"] = rx,
			["ry"] = ry,
			["epoch"] = MpSession.RoomEpoch,
			["trans"] = trans,
			["lpos"] = new float[] { Round3(lpos.x), Round3(lpos.y), Round3(lpos.z) },
			["rpos"] = new float[] { Round3(rpos.x), Round3(rpos.y), Round3(rpos.z) },
			["ptgt"] = new float[] { Round3(ptgt.x), Round3(ptgt.y), Round3(ptgt.z) },
			["pvel"] = new float[] { Round3(pvel.x), Round3(pvel.y) },
			["bounds"] = boundsArr,
			["in_bounds"] = inBounds,
			["lstate"] = lstate,
			["rstate"] = rstate,
			["lhp"] = Round3(lhp),
			["rhp"] = Round3(rhp),
			["ko"] = ko,
			["rev_gen"] = revGen,
			["enemies"] = enemyStats.enemies,
			["visible_enemies"] = EnemySync.VisibleBodies(),
			["bosses"] = enemyStats.bosses,
			["orphans"] = enemyStats.orphans,
			["rtt"] = MpSession.NetPingMs,
			["pending_rel"] = pendingRel,
			["coop"] = CoopManager.CoopActive,
			["players"] = PlayerFarming.playersCount
		};

		if (MpSession.IsLocalLoopback)
		{
			// Both sandbox processes share the OS clock (Mono Stopwatch is process-relative). Packet arrival is a
			// poor clock reference when the proxy adds jitter or a scene stalls a frame.
			rec["loopback_utc"] = DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond;
			rec["slot"] = MpSession.LocalSlot;
			rec["world_map"] = UIMenuBase.ActiveMenus?.Exists(menu => menu is UIWorldMapMenuController && menu != null && !menu.IsHiding) == true;
			rec["state_locked"] = local?.state != null && local.state.LockStateChanges;
			rec["visible"] = local != null && local.Spine != null && local.Spine.GetComponent<MeshRenderer>()?.enabled == true;
			rec["time_scale"] = Time.timeScale;
			var positions = new float[PartySlots.MaxSupportedPlayers][];
			int visibleSlots = 0, taggedSlots = 0;
			for (int i = 0; i < positions.Length; i++)
			{
				PlayerFarming player = Slots.ForSlot(i);
				if (player == null || !player.gameObject.activeInHierarchy) continue;
				Vector3 pos = player.transform.position;
				positions[i] = new[] { Round3(pos.x), Round3(pos.y) };
				if (player.Spine != null && player.Spine.gameObject.activeInHierarchy &&
					player.Spine.GetComponent<MeshRenderer>()?.enabled == true) visibleSlots |= 1 << i;
				if (player.GetComponent<NameTag>()?.MatchesSlot(i) == true) taggedSlots |= 1 << i;
			}
			rec["party_pos"] = positions;
			rec["party_visible"] = visibleSlots;
			rec["party_tagged"] = taggedSlots;
			rec["arrival_wait"] = PartyArrival.Waiting;
		}

		if (!string.IsNullOrEmpty(ev))
			rec["ev"] = ev;
		if (detail != null && detail.Count > 0)
			rec["detail"] = detail;

		return rec;
	}

	private static RoomBounds2D TryComputeBounds() => SafeCall(GetActiveRoomBounds, null);

	private static (int enemies, int bosses, int orphans) CountFallbackEnemies()
	{
		int enemies = 0;
		int bosses = 0;
		try
		{
			foreach (Health h in Health.team2)
			{
				if (h != null && !h.isPlayer && h.gameObject.activeInHierarchy && h.HP > 0f)
				{
					enemies++;
					if (UIBossHUD.Instance != null && UIBossHUD.Instance.boss == h)
						bosses++;
				}
			}
		}
		catch
		{
		}
		return (enemies, bosses, 0);
	}

	private static T SafeCall<T>(Func<T> fn, T fallback)
	{
		try { return fn(); }
		catch { return fallback; }
	}

	private static float Round3(float v) => (float)Math.Round(v, 3);

	private static void Fail(string op, Exception ex)
	{
		_failed = true;
		MpLog.Warn($"[FlightRecorder] disabled after {op} failure: {ex.Message}");
		Shutdown();
	}
}
