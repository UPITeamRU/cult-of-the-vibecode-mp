using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMBiomeGeneration;
using MMRoomGeneration;
using MMTools;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.SceneManagement;

namespace COTL_MP_Steam.Sync;

internal static class EnemySync
{
	private sealed class Part
	{
		public string Path;

		public GameObject Object;

		public SkeletonAnimation Spine;

		public string LastAnimation;

		public bool LastActive;

		public bool LastLoop;

		public bool Known;

		public Vector3 LastPosition;

		public bool PositionKnown;
	}

	private sealed class Entry
	{
		public int Id;

		public int LocalKey;

		public uint RoomEpoch;

		public bool Bound;

		public string CleanName;

		public Vector3 InitialSpawnPos;

		public UnitObject Unit;

		public SkeletonAnimation Spine;

		public MeshRenderer Renderer;

		public Part[] Parts;

		public Dictionary<string, Part> PartByPath;

		public string LastAnimation;

		public SnapshotSmoother Smoother;

		public bool HasTarget;

		public double RegisteredAt;

		public bool Orphaned;

		public bool Died;

		public bool Boss;
	}

	private sealed class PendingSpawn
	{
		public int Id;

		public uint RoomEpoch;

		public string PrefabName;

		public Vector3 InitialSpawnPos;

		public Vector3 LivePosition;

		public bool IsBoss;

		public float Due;

		public bool DuringBossFight;

		public int RetryCount;
	}

	private sealed class PendingHostGone
	{
		public int Id;

		public uint RoomEpoch;

		public UnitObject Unit;

		public float Due;
	}

	private sealed class PendingPartUpdate
	{
		public string Path;

		public bool Active;

		public string Anim;

		public bool Loop;
	}

	private sealed class FutureSpawn
	{
		public int Id;

		public uint RoomEpoch;

		public string PrefabName;

		public Vector3 InitialSpawnPos;

		public bool IsBoss;
	}

	private sealed class FutureModifier
	{
		public int Id;

		public uint RoomEpoch;

		public byte Modifier;
	}

	private const float SnapshotInterval = 1f / 60f;

	private const float FollowSharpness = 16f;

	private const float SnapDistance = 5f;

	private const float MaxLeadSeconds = 0.06f;

	private const float MaxSpeed = 22f;

	private const double OrphanSeconds = 4.0;

	private const float MaxMatchRadius = 8f;

	private const float SpawnGraceSeconds = 1.5f;

	private const float DynamicSpawnGraceSeconds = 0.25f;

	private const float BossFightGraceSeconds = 0.25f;

	private const float HostGoneDeferSeconds = 0.35f;

	private const int MaxSpawnRetries = 10;

	private const int MaxBossPartDepth = 4;

	private const int MaxBossParts = 96;

	private const float PartMoveInterval = 0.1f;

	private static readonly EnemyMatchRegistry Registry = new EnemyMatchRegistry();

	private static readonly Dictionary<int, Entry> ById = new Dictionary<int, Entry>();

	private static readonly Dictionary<UnitObject, Entry> ByUnit = new Dictionary<UnitObject, Entry>();

	private static readonly Dictionary<int, Entry> ByLocalKey = new Dictionary<int, Entry>();

	private static readonly HashSet<UnitObject> Puppets = new HashSet<UnitObject>();

	private static readonly List<Entry> Scratch = new List<Entry>();

	private static readonly List<UnitObject> DeferredEnables = new List<UnitObject>();

	private static readonly List<PendingSpawn> PendingSpawns = new List<PendingSpawn>();

	private static readonly List<FutureSpawn> FutureSpawns = new List<FutureSpawn>();

	private static readonly Dictionary<int, byte> PendingModifiers = new Dictionary<int, byte>();

	private static readonly List<FutureModifier> FutureModifiers = new List<FutureModifier>();

	private static readonly Dictionary<int, (string anim, bool loop)> PendingAnimations = new Dictionary<int, (string anim, bool loop)>();

	private static readonly Dictionary<int, List<PendingPartUpdate>> PendingParts = new Dictionary<int, List<PendingPartUpdate>>();

	private static readonly List<UnitObject> HostPendingEnables = new List<UnitObject>();

	private static readonly Dictionary<int, PendingHostGone> HostPendingGones = new Dictionary<int, PendingHostGone>();

	private static Dictionary<string, IResourceLocation> _addressableEnemyIndex;

	private static float _roomEnteredAt = -100f;

	private static readonly List<AsyncOperationHandle<GameObject>> BossPrefabHandles = new List<AsyncOperationHandle<GameObject>>();

	private static readonly HashSet<object> LoadedPrefabKeys = new HashSet<object>();

	private static readonly Dictionary<string, GameObject> EnemyPrefabs = new Dictionary<string, GameObject>();

	private static readonly HashSet<string> UnresolvedPrefabs = new HashSet<string>();

	private static readonly Part[] NoParts = new Part[0];

	private static uint _syncedEpoch = 1u;

	private static uint _snapshotSeq;

	private static float _nextSnapshot;

	private static float _nextPartMove;

	private static float _nextRoomAudit;

	private static float _nextEnemyResyncReq;

	private static readonly RoomRosterCoverage Coverage = new();
	private static float _nextEmptyRoster;

	private static bool _transitioningRoom;

	private static float _transitioningSince;

	private static bool _hidingOrphan;

	private static int _spawningForNetId;

	private static Vector3 _spawningInitialPos;

	public static void Register()
	{
		MpSession.Register(MsgId.EnemySnapshot, OnSnapshot);
		MpSession.Register(MsgId.EnemyAnimation, OnAnimation);
		MpSession.Register(MsgId.EnemyParts, OnParts);
		MpSession.Register(MsgId.EnemyPartMove, OnPartMove);
		MpSession.Register(MsgId.EnemyDied, OnDied);
		MpSession.Register(MsgId.EnemyModifier, OnModifier);
		MpSession.Register(MsgId.EnemySpawn, OnSpawn);
		MpSession.Register(MsgId.EnemyGone, OnGone);
		MpSession.OnTick += ProcessSpawns;
		MpSession.OnTick += Tick;
		MpSession.OnLateTick += FlushHostEnables;
		MpSession.OnStopped += Clear;
		Health.OnDieAny += OnAnyHealthDied;
		BiomeGenerator.OnBiomeLeftRoom += OnRoomLeaving;
		BiomeGenerator.OnBiomeChangeRoom += OnRoomEntered;
		SceneManager.sceneUnloaded += OnSceneUnloaded;
		SceneManager.activeSceneChanged += OnActiveSceneChanged;
		FlightRecorder.GetEnemyTelemetry = GetTelemetry;
	}

	private static void Clear()
	{
		_transitioningRoom = false;
		_transitioningSince = 0f;
		_hidingOrphan = false;
		_spawningForNetId = 0;
		_snapshotSeq = 0u;
		Coverage.Reset();
		_nextEmptyRoster = 0f;
		_nextEnemyResyncReq = 0f;
		_syncedEpoch = 1u;
		Registry.Clear();
		ById.Clear();
		ByUnit.Clear();
		ByLocalKey.Clear();
		Puppets.Clear();
		DeferredEnables.Clear();
		PendingSpawns.Clear();
		FutureSpawns.Clear();
		PendingModifiers.Clear();
		FutureModifiers.Clear();
		PendingAnimations.Clear();
		PendingParts.Clear();
		HostPendingEnables.Clear();
		HostPendingGones.Clear();
		UnresolvedPrefabs.Clear();
		ReleaseBossPrefabs();
	}

	private static void OnRoomLeaving()
	{
		if (!MpSession.Active)
		{
			return;
		}
		_transitioningRoom = true;
		_transitioningSince = Time.unscaledTime;
		DeferredEnables.Clear();
		HostPendingEnables.Clear();
		HostPendingGones.Clear();
		if (MpSession.IsHost)
		{
			ResetForRoomEpoch(MpSession.RoomEpoch, clearFutureSpawns: false);
			return;
		}
		uint currentEpoch = MpSession.RoomEpoch;
		if (currentEpoch != _syncedEpoch)
		{
			ResetForRoomEpoch(currentEpoch, clearFutureSpawns: false);
		}
		else
		{
			// Host spawns for this epoch may already have arrived during the fade.
			// Preserve Registry host records and PendingSpawns; only clear stale local bindings.
			ClearLocalEntriesOnly();
		}
	}

	private static void ClearLocalEntriesOnly()
	{
		Registry.ClearLocalRecordsOnly();
		Coverage.Reset();
		ById.Clear();
		ByUnit.Clear();
		ByLocalKey.Clear();
		Puppets.Clear();
	}

	private static void OnRoomEntered()
	{
		_transitioningRoom = false;
		_transitioningSince = 0f;
		_roomEnteredAt = Time.unscaledTime;
		if (!MpSession.Active)
		{
			DeferredEnables.Clear();
			return;
		}
		EnsureEpoch();
		ReplayFutureForEpoch(_syncedEpoch);
		FlushDeferredEnables();
		if (MpSession.IsHost)
		{
			FlushHostEnables();
			AuditRoomEnemies();
		}
		else if (MpSession.IsClient && Registry.ReconcileAll(MaxMatchRadius) > 0)
		{
			SyncBindingsFromRegistry();
		}
	}

	private static void FlushDeferredEnables()
	{
		if (DeferredEnables.Count == 0 || _transitioningRoom || DungeonSync.IsGuestTransitioning)
		{
			return;
		}
		List<UnitObject> batch = new List<UnitObject>(DeferredEnables);
		DeferredEnables.Clear();
		for (int i = 0; i < batch.Count; i++)
		{
			UnitObject unit = batch[i];
			if (unit != null && unit.gameObject.activeInHierarchy && IsEnemy(unit))
			{
				OnEnemyEnabled(unit);
			}
		}
	}

	private static void OnSceneUnloaded(Scene _)
	{
		// Additive scene unloads can happen after the new room has spawned.
		// Only the network epoch / biome exit owns the room registry.
		if (MpSession.Active)
			EnsureEpoch();
	}

	private static void OnActiveSceneChanged(Scene _, Scene __)
	{
		_transitioningRoom = false;
		_transitioningSince = 0f;
		if (MpSession.Active)
		{
			EnsureEpoch();
			ReplayFutureForEpoch(_syncedEpoch);
			FlushDeferredEnables();
		}
	}

	private static void EnsureEpoch()
	{
		uint currentEpoch = MpSession.RoomEpoch;
		if (currentEpoch != _syncedEpoch)
		{
			ResetForRoomEpoch(currentEpoch, clearFutureSpawns: false);
		}
	}

	private static void ResetForRoomEpoch(uint newEpoch, bool clearFutureSpawns)
	{
		_syncedEpoch = newEpoch;
		Coverage.Reset();
		_nextEmptyRoster = 0f;
		_nextEnemyResyncReq = 0f;
		Registry.AdvanceEpoch(newEpoch);
		ById.Clear();
		ByUnit.Clear();
		ByLocalKey.Clear();
		Puppets.Clear();
		PendingSpawns.Clear();
		PendingModifiers.Clear();
		PendingAnimations.Clear();
		PendingParts.Clear();
		HostPendingEnables.Clear();
		HostPendingGones.Clear();
		if (clearFutureSpawns)
		{
			FutureSpawns.Clear();
			FutureModifiers.Clear();
		}
		else
		{
			ReplayFutureForEpoch(newEpoch);
		}
	}

	private static void ReplayFutureForEpoch(uint epoch)
	{
		if (!MpSession.IsClient)
		{
			FutureSpawns.Clear();
			FutureModifiers.Clear();
			return;
		}
		for (int i = FutureModifiers.Count - 1; i >= 0; i--)
		{
			FutureModifier fm = FutureModifiers[i];
			if (fm.RoomEpoch < epoch)
			{
				FutureModifiers.RemoveAt(i);
			}
			else if (fm.RoomEpoch == epoch)
			{
				FutureModifiers.RemoveAt(i);
				ApplyOrQueueModifier(fm.Id, fm.Modifier);
			}
		}
		List<FutureSpawn> due = null;
		for (int i = FutureSpawns.Count - 1; i >= 0; i--)
		{
			FutureSpawn fs = FutureSpawns[i];
			if (fs.RoomEpoch < epoch)
			{
				FutureSpawns.RemoveAt(i);
			}
			else if (fs.RoomEpoch == epoch)
			{
				FutureSpawns.RemoveAt(i);
				(due ?? (due = new List<FutureSpawn>())).Add(fs);
			}
		}
		if (due != null)
		{
			for (int i = due.Count - 1; i >= 0; i--)
			{
				FutureSpawn fs = due[i];
				AcceptHostSpawn(fs.Id, fs.RoomEpoch, fs.PrefabName, fs.InitialSpawnPos, fs.IsBoss);
			}
		}
	}

	private static (int enemies, int bosses, int orphans) GetTelemetry()
	{
		int enemies = 0;
		int bosses = 0;
		foreach (Entry entry in ByUnit.Values)
		{
			if (entry == null || entry.Unit == null || entry.Died || entry.Orphaned || !entry.Bound)
			{
				continue;
			}
			if (!entry.Unit.gameObject.activeInHierarchy)
			{
				continue;
			}
			if (entry.Unit.health != null && entry.Unit.health.HP <= 0f)
			{
				continue;
			}
			enemies++;
			if (entry.Boss)
			{
				bosses++;
			}
		}
		return (enemies, bosses, Registry.CountHiddenOrphans());
	}

	private static NetVec3 ToNetVec3(Vector3 v) => new NetVec3(v.x, v.y, v.z);

	private static Vector3 FromNetVec3(NetVec3 v) => new Vector3(v.X, v.Y, v.Z);

	private static bool IsRoomOrSceneTransitioning(UnitObject unit)
	{
		if (_transitioningRoom || MMTransition.IsPlaying)
		{
			return true;
		}
		if (unit != null && !unit.gameObject.scene.isLoaded)
		{
			return true;
		}
		GenerateRoom gr = GenerateRoom.Instance;
		if (gr != null && !gr.gameObject.activeInHierarchy)
		{
			return true;
		}
		return false;
	}

	private static bool DetectIsBoss(UnitObject unit)
	{
		if (unit == null)
		{
			return false;
		}
		if (unit is EnemyDeathCatBoss || unit.gameObject.CompareTag("Boss"))
		{
			return true;
		}
		if (unit.GetComponent<FirstMiniBossIntro>() != null ||
			unit.GetComponentInChildren<FirstMiniBossIntro>(includeInactive: true) != null ||
			unit.GetComponent<BossIntro>() != null ||
			unit.GetComponentInChildren<BossIntro>(includeInactive: true) != null)
		{
			return true;
		}
		MiniBossController mbc = unit.GetComponentInParent<MiniBossController>();
		if (mbc != null)
		{
			if (unit.health != null && mbc.EnemiesToTrack != null && mbc.EnemiesToTrack.Contains(unit.health))
			{
				return true;
			}
			if (mbc.BossIntro != null && (mbc.BossIntro.gameObject == unit.gameObject || unit.transform.IsChildOf(mbc.BossIntro.transform)))
			{
				return true;
			}
		}
		if (unit.health != null && UIBossHUD.Instance != null && UIBossHUD.Instance.boss == unit.health)
		{
			return true;
		}
		return false;
	}

	private static SnapshotSmoother CreateSmoother(uint roomEpoch, Vector3 initialPosition)
	{
		SnapshotSmoother smoother = new SnapshotSmoother(
			snapDistance: SnapDistance,
			followSharpness: FollowSharpness,
			maxLeadSeconds: MaxLeadSeconds,
			maxSpeed: MaxSpeed);
		smoother.ResetForRoom(roomEpoch, ToNetVec3(initialPosition));
		return smoother;
	}

	private static void StopEnemyCoroutines(UnitObject unit)
	{
		if (unit == null)
		{
			return;
		}
		unit.StopAllCoroutines();
		EnemySpawningEnemies[] spawners = unit.GetComponentsInChildren<EnemySpawningEnemies>(includeInactive: true);
		for (int i = 0; i < spawners.Length; i++)
		{
			if (spawners[i] != null)
			{
				spawners[i].StopAllCoroutines();
			}
		}
	}

	public static bool IsPuppet(UnitObject unit)
	{
		if (unit != null)
		{
			return Puppets.Contains(unit);
		}
		return false;
	}

	public static bool IsBossPuppet(UnitObject unit)
	{
		if (unit != null && Puppets.Contains(unit) && ByUnit.TryGetValue(unit, out var value))
		{
			return value.Boss;
		}
		return false;
	}

	public static bool TryGetId(GameObject target, out int id)
	{
		id = 0;
		if (target == null)
		{
			return false;
		}
		UnitObject component = target.GetComponent<UnitObject>();
		if (component == null || !ByUnit.TryGetValue(component, out var value))
		{
			return false;
		}
		if (!value.Bound && MpSession.IsClient && Registry.ReconcileAll(MaxMatchRadius) > 0)
		{
			SyncBindingsFromRegistry();
		}
		if (!value.Bound)
		{
			return false;
		}
		id = value.Id;
		return true;
	}

	public static bool TryGetUnit(int id, out UnitObject unit)
	{
		unit = null;
		if (!ById.TryGetValue(id, out var value) || value.Unit == null)
		{
			return false;
		}
		unit = value.Unit;
		return true;
	}

	public static bool IsEnemy(UnitObject unit)
	{
		if (unit != null && unit.health != null && unit.health.team == Health.Team.Team2)
		{
			return !unit.health.isPlayer;
		}
		return false;
	}

	/// <summary>
	/// Called in UnitObject and subclass OnEnable Prefixes so EnemySync.IsPuppet is ALREADY true
	/// before subclass override OnEnable() subscribes Spine events, enables damage colliders,
	/// or calls StartCoroutine (e.g. EnemyBat, EnemySummonerLightning, EnemyScuttleSwiper).
	/// </summary>
	public static void MarkGuestPuppetEarly(UnitObject unit)
	{
		if (!MpSession.Active || !MpSession.IsClient || unit == null || AllySync.IsSpawningPuppet || AllySync.IsPuppet(unit))
		{
			return;
		}
		Health health = (unit.health != null) ? unit.health : unit.GetComponent<Health>();
		if (health == null || health.team != Health.Team.Team2 || health.isPlayer)
		{
			return;
		}
		if (Puppets.Add(unit))
		{
			unit.UsePathing = false;
			DisablePuppetDamageColliders(unit);
		}
		else
		{
			unit.UsePathing = false;
		}
	}

	internal static void DisablePuppetDamageColliders(UnitObject unit)
	{
		if (unit == null)
		{
			return;
		}
		ColliderEvents[] colliders = unit.GetComponentsInChildren<ColliderEvents>(includeInactive: true);
		for (int i = 0; i < colliders.Length; i++)
		{
			ColliderEvents ce = colliders[i];
			if (ce != null && ce.gameObject != unit.gameObject && ce.gameObject.activeSelf)
			{
				ce.SetActive(active: false);
			}
		}
	}

	private static void OnAnyHealthDied(Health victim)
	{
		if (!MpSession.IsHost || !MpSession.Connected || victim == null || victim.isPlayer)
		{
			return;
		}
		UnitObject unit = victim.GetComponent<UnitObject>();
		if (unit != null && ByUnit.ContainsKey(unit))
		{
			HostEnemyDied(unit);
		}
	}

	/// <summary>
	/// Called on Host when Guest confirms RoomAck for an epoch: re-sends active spawns, animations,
	/// and part states so Guest never misses enemies that enabled before/during the fade.
	/// </summary>
	public static void ResendActiveSpawnsForEpoch(uint epoch)
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		EnsureEpoch();
		if (epoch != _syncedEpoch)
		{
			return;
		}
		MiniBossSync.Resend();
		FlushHostEnables();
		AuditRoomEnemies();
		foreach (Entry entry in ById.Values)
		{
			if (entry == null || entry.Unit == null || entry.Died || entry.RoomEpoch != epoch)
			{
				continue;
			}
			if (!entry.Unit.gameObject.activeInHierarchy)
			{
				continue;
			}
			int id = entry.Id;
			string cleanName = entry.CleanName;
			Vector3 pos = entry.Unit.transform.position;
			bool isBoss = entry.Boss;
			MpSession.Send(MsgId.EnemySpawn, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteUInt(epoch);
				w.WriteString(cleanName);
				w.WriteVector3(pos);
				w.WriteBool(isBoss);
			}, reliable: true);
			if (!string.IsNullOrEmpty(entry.LastAnimation))
			{
				string anim = entry.LastAnimation;
				TrackEntry cur = entry.Spine?.AnimationState?.GetCurrent(0);
				bool loop = cur?.Loop ?? true;
				MpSession.Send(MsgId.EnemyAnimation, (NetWriter w) =>
				{
					w.WriteInt(id);
					w.WriteString(anim);
					w.WriteBool(loop);
					w.WriteUInt(epoch);
				}, reliable: true);
			}
			if (entry.Parts != null && entry.Parts.Length > 0)
			{
				for (int i = 0; i < entry.Parts.Length; i++)
				{
					entry.Parts[i].Known = false;
				}
				ShareParts(entry);
			}
		}
	}

	private static bool IsHeldByEnemySpawner(GameObject go)
	{
		if (go == null || EnemySpawner.EnemySpawners == null)
		{
			return false;
		}
		for (int i = 0; i < EnemySpawner.EnemySpawners.Count; i++)
		{
			EnemySpawner sp = EnemySpawner.EnemySpawners[i];
			if (sp != null && sp.g == go)
			{
				return true;
			}
		}
		return false;
	}

	private static void FlushHostEnables()
	{
		if (!MpSession.IsHost || !MpSession.Active || HostPendingEnables.Count == 0)
		{
			HostPendingEnables.Clear();
			return;
		}
		if (_transitioningRoom)
		{
			for (int i = 0; i < HostPendingEnables.Count; i++)
			{
				UnitObject u = HostPendingEnables[i];
				if (u != null && !DeferredEnables.Contains(u))
				{
					DeferredEnables.Add(u);
				}
			}
			HostPendingEnables.Clear();
			return;
		}
		EnsureEpoch();
		List<UnitObject> batch = new List<UnitObject>(HostPendingEnables);
		HostPendingEnables.Clear();
		for (int i = 0; i < batch.Count; i++)
		{
			UnitObject unit = batch[i];
			if (unit == null || !unit.gameObject.activeInHierarchy || !IsEnemy(unit))
			{
				continue;
			}
			if (unit.health != null && unit.health.HP <= 0f)
			{
				continue;
			}
			if (!unit.gameObject.scene.isLoaded || IsHeldByEnemySpawner(unit.gameObject))
			{
				continue;
			}
			if (ByUnit.ContainsKey(unit))
			{
				continue;
			}
			RegisterHostEntryNow(unit);
		}
	}

	/// <summary>
	/// Recover active enemies missed during the fade or asynchronous scene activation.
	/// </summary>
	private static void AuditRoomEnemies()
	{
		if (!MpSession.Connected || _transitioningRoom || DungeonSync.IsGuestTransitioning)
		{
			return;
		}
		List<Health> team2 = Health.team2;
		if (team2 == null || team2.Count == 0)
		{
			return;
		}
		EnsureEpoch();
		for (int i = 0; i < team2.Count; i++)
		{
			Health h = team2[i];
			if (h == null || h.HP <= 0f || h.isPlayer || !h.gameObject.activeInHierarchy || !h.gameObject.scene.isLoaded)
			{
				continue;
			}
			UnitObject unit = h.GetComponent<UnitObject>();
			if (unit == null || !IsEnemy(unit) || ByUnit.ContainsKey(unit) || IsHeldByEnemySpawner(unit.gameObject))
			{
				continue;
			}
			if (MpSession.IsHost)
				RegisterHostEntryNow(unit);
			else if (MpSession.IsClient)
				OnEnemyEnabled(unit);
		}
	}

	private static void RequestHostResyncThrottled()
	{
		if (!MpSession.IsClient || !MpSession.Connected || _transitioningRoom)
		{
			return;
		}
		float now = Time.unscaledTime;
		if (now < _nextEnemyResyncReq)
		{
			return;
		}
		_nextEnemyResyncReq = now + 1.5f;
		DungeonSync.RequestEnemyResync();
	}

	private static void FlushHostPendingGones()
	{
		if (!MpSession.IsHost || HostPendingGones.Count == 0)
		{
			return;
		}
		float now = Time.unscaledTime;
		List<int> done = null;
		foreach (KeyValuePair<int, PendingHostGone> kv in HostPendingGones)
		{
			PendingHostGone pg = kv.Value;
			if (pg.Unit != null && pg.Unit.gameObject.activeInHierarchy)
			{
				(done ?? (done = new List<int>())).Add(kv.Key);
				continue;
			}
			if (pg.Unit != null && IsHeldByEnemySpawner(pg.Unit.gameObject))
			{
				continue;
			}
			if (pg.Unit == null || now >= pg.Due)
			{
				(done ?? (done = new List<int>())).Add(kv.Key);
				if (ById.TryGetValue(pg.Id, out Entry entry))
				{
					bool suppress = entry.Died || pg.RoomEpoch != MpSession.RoomEpoch || IsRoomOrSceneTransitioning(pg.Unit);
					Registry.MarkGone(pg.Id);
					Forget(entry);
					if (MpSession.Connected && !suppress)
					{
						int id = pg.Id;
						uint epoch = pg.RoomEpoch;
						MpSession.Send(MsgId.EnemyGone, (NetWriter w) =>
						{
							w.WriteInt(id);
							w.WriteUInt(epoch);
						}, reliable: true);
					}
				}
			}
		}
		if (done != null)
		{
			for (int i = 0; i < done.Count; i++)
			{
				HostPendingGones.Remove(done[i]);
			}
		}
	}

	private static void RegisterHostEntryNow(UnitObject unit)
	{
		string slot = MiniBossSync.SlotKey(unit);
		if (slot != null && !MiniBossSync.Ready(slot))
			return;
		Vector3 position = unit.transform.position;
		string cleanName = slot ?? EnemyMatchRegistry.NormalizePrefabName(unit.gameObject.name);
		int localKey = unit.GetInstanceID();
		bool isBoss = slot != null || DetectIsBoss(unit);
		double now = Time.unscaledTimeAsDouble;
		uint roomEpoch = _syncedEpoch;

		int id = Registry.RegisterHostEnemy(localKey, cleanName, ToNetVec3(position), isBoss, now);
		Entry hostEntry = new Entry
		{
			Id = id,
			LocalKey = localKey,
			RoomEpoch = roomEpoch,
			Bound = true,
			CleanName = cleanName,
			InitialSpawnPos = position,
			Unit = unit,
			Spine = FindSpine(unit),
			Parts = BuildParts(unit, full: isBoss),
			RegisteredAt = now,
			Boss = isBoss
		};
		ById[id] = hostEntry;
		ByUnit[unit] = hostEntry;
		ByLocalKey[localKey] = hostEntry;

		if (MpSession.Connected)
		{
			byte modifier = ((unit.modifier != null) ? ((byte)unit.modifier.Modifier) : byte.MaxValue);
			MpSession.Send(MsgId.EnemyModifier, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteByte(modifier);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
			MpSession.Send(MsgId.EnemySpawn, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteUInt(roomEpoch);
				w.WriteString(cleanName);
				w.WriteVector3(position);
				w.WriteBool(isBoss);
			}, reliable: true);
		}
	}

	public static void OnEnemyEnabled(UnitObject unit)
	{
		if (!MpSession.Active || AllySync.IsSpawningPuppet || AllySync.IsPuppet(unit) || !IsEnemy(unit))
		{
			return;
		}
		if ((_transitioningRoom || (MpSession.IsClient && DungeonSync.IsGuestTransitioning)) && _spawningForNetId == 0)
		{
			if (MpSession.IsClient)
			{
				Puppets.Add(unit);
				StopEnemyCoroutines(unit);
				unit.UsePathing = false;
			}
			if (!DeferredEnables.Contains(unit))
			{
				DeferredEnables.Add(unit);
			}
			return;
		}
		EnsureEpoch();
		if (ByUnit.TryGetValue(unit, out Entry previous) && previous.Died)
			Forget(previous);
		if (ByUnit.TryGetValue(unit, out Entry existing))
		{
			if (MpSession.IsClient)
			{
				Puppets.Add(unit);
				StopEnemyCoroutines(unit);
				unit.UsePathing = false;
				EnsurePuppetVisibleAndClean(unit, null);
			}
			else if (existing.Bound)
			{
				HostPendingGones.Remove(existing.Id);
			}
			existing.Orphaned = false;
			return;
		}

		if (MpSession.IsHost)
		{
			if (!HostPendingEnables.Contains(unit))
			{
				HostPendingEnables.Add(unit);
			}
			return;
		}

		string slot = MiniBossSync.SlotKey(unit);
		if (slot != null && !MiniBossSync.Ready(slot))
		{
			// Keep the native intro in control of its transforms and Spine
			// animation. A host snapshot must not interrupt its completion event.
			Puppets.Add(unit);
			unit.UsePathing = false;
			return;
		}
		Vector3 position = unit.transform.position;
		string cleanName = slot ?? EnemyMatchRegistry.NormalizePrefabName(unit.gameObject.name);
		int localKey = unit.GetInstanceID();
		bool isBoss = slot != null || DetectIsBoss(unit);
		double now = Time.unscaledTimeAsDouble;
		uint roomEpoch = _syncedEpoch;

		Puppets.Add(unit);
		StopEnemyCoroutines(unit);
		unit.UsePathing = false;
		EnsurePuppetVisibleAndClean(unit, null);

		Vector3 matchPos = (_spawningForNetId != 0) ? _spawningInitialPos : position;
		Entry entry = new Entry
		{
			Id = 0,
			LocalKey = localKey,
			RoomEpoch = roomEpoch,
			Bound = false,
			CleanName = cleanName,
			InitialSpawnPos = matchPos,
			Unit = unit,
			Spine = FindSpine(unit),
			Parts = BuildParts(unit, full: isBoss),
			Smoother = CreateSmoother(roomEpoch, position),
			RegisteredAt = now,
			Boss = isBoss
		};
		ByUnit[unit] = entry;
		ByLocalKey[localKey] = entry;

		if (isBoss)
		{
			MakeHittable(unit);
			LoadBossPrefabs(unit);
		}

		Registry.RegisterGuestLocalEnemy(localKey, cleanName, ToNetVec3(matchPos), isBoss, now, MaxMatchRadius, _spawningForNetId);
		SyncBindingsFromRegistry();
	}

	private static void SyncBindingsFromRegistry()
	{
		if (!MpSession.IsClient)
		{
			return;
		}
		foreach (KeyValuePair<int, Entry> pair in ByLocalKey)
		{
			Entry entry = pair.Value;
			if (entry == null || entry.Unit == null)
			{
				continue;
			}
			if (!Registry.TryGetNetId(entry.LocalKey, out int netId))
			{
				continue;
			}
			if (entry.Bound && entry.Id == netId)
			{
				continue;
			}
			BindGuestEntry(entry, netId);
		}
	}

	private static void BindGuestEntry(Entry entry, int netId)
	{
		if (entry.Bound && ById.TryGetValue(entry.Id, out Entry prev) && prev == entry)
		{
			ById.Remove(entry.Id);
		}
		entry.Id = netId;
		entry.Bound = true;
		ById[netId] = entry;

		if (Registry.TryGetHostRecord(netId, out HostEnemyRecord hostRec) && hostRec.IsBoss && !entry.Boss)
		{
			PromoteToBoss(entry);
		}

		if (entry.Orphaned)
		{
			entry.Orphaned = false;
			if (!entry.Unit.gameObject.activeSelf)
			{
				entry.Unit.gameObject.SetActive(value: true);
			}
		}

		for (int i = PendingSpawns.Count - 1; i >= 0; i--)
		{
			if (PendingSpawns[i].Id == netId)
			{
				PendingSpawns.RemoveAt(i);
			}
		}

		if (PendingModifiers.TryGetValue(netId, out byte mod))
		{
			PendingModifiers.Remove(netId);
			if (mod != byte.MaxValue)
			{
				ApplyModifierSafe(entry.Unit, (EnemyModifier.ModifierType)mod);
			}
		}

		EnsurePuppetVisibleAndClean(entry.Unit, null);

		if (PendingAnimations.TryGetValue(netId, out var pendingAnim))
		{
			PendingAnimations.Remove(netId);
			ApplyAnimationToEntry(entry, pendingAnim.anim, pendingAnim.loop);
		}

		if (PendingParts.TryGetValue(netId, out List<PendingPartUpdate> pendingPartList))
		{
			PendingParts.Remove(netId);
			for (int i = 0; i < pendingPartList.Count; i++)
			{
				PendingPartUpdate u = pendingPartList[i];
				ApplyPartUpdate(entry, u.Path, u.Active, u.Anim, u.Loop);
			}
		}
	}

	private static void EnsurePuppetVisibleAndClean(UnitObject unit, GameObject prefab)
	{
		if (unit == null)
		{
			return;
		}
		if (!unit.enabled)
		{
			unit.enabled = true;
		}
		if (unit.transform.localScale.sqrMagnitude < 0.001f)
		{
			unit.transform.localScale = (prefab != null && prefab.transform.localScale.sqrMagnitude > 0.001f)
				? prefab.transform.localScale
				: Vector3.one;
		}
		SkeletonAnimation[] spines = unit.GetComponentsInChildren<SkeletonAnimation>(includeInactive: true);
		for (int i = 0; i < spines.Length; i++)
		{
			SkeletonAnimation sa = spines[i];
			if (sa == null)
			{
				continue;
			}
			sa.ForceVisible = true;
			if (sa.transform != unit.transform)
			{
				if (sa.transform.localScale.sqrMagnitude < 0.001f)
				{
					sa.transform.localScale = Vector3.one;
				}
				if (Mathf.Abs(sa.transform.localPosition.z) > 2f)
				{
					sa.transform.localPosition = Vector3.zero;
				}
			}
			MeshRenderer mr = sa.GetComponent<MeshRenderer>();
			if (mr != null && !mr.enabled)
			{
				mr.enabled = true;
			}
			if (sa.skeleton != null && sa.skeleton.A < 0.05f)
			{
				sa.skeleton.A = 1f;
			}
		}
		if (unit.health != null)
		{
			if (!unit.health.enabled)
			{
				unit.health.enabled = true;
			}
			unit.health.invincible = false;
			unit.health.untouchable = false;
			if (unit.health.HP <= 0f && unit.health.totalHP > 0f)
			{
				unit.health.HP = unit.health.totalHP;
			}
			if (unit.health.CircleCollider2D != null && !unit.health.CircleCollider2D.enabled)
			{
				unit.health.CircleCollider2D.enabled = true;
			}
		}
		Collider2D[] colliders = unit.GetComponents<Collider2D>();
		for (int i = 0; i < colliders.Length; i++)
		{
			if (colliders[i] != null && !colliders[i].isTrigger && !colliders[i].enabled)
			{
				colliders[i].enabled = true;
			}
		}
		DisablePuppetDamageColliders(unit);
	}

	private static void OnSpawn(NetReader reader)
	{
		int id = reader.ReadInt();
		uint roomEpoch = reader.ReadUInt();
		string prefabName = EnemyMatchRegistry.NormalizePrefabName(reader.ReadString());
		Vector3 initialSpawnPos = reader.ReadVector3();
		bool isBoss = reader.ReadBool();
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch < _syncedEpoch)
		{
			return;
		}
		if (roomEpoch != 0u && roomEpoch > _syncedEpoch)
		{
			if (MpSession.RoomEpoch >= roomEpoch)
			{
				ResetForRoomEpoch(MpSession.RoomEpoch, clearFutureSpawns: false);
			}
			else
			{
				for (int i = 0; i < FutureSpawns.Count; i++)
				{
					if (FutureSpawns[i].Id == id && FutureSpawns[i].RoomEpoch == roomEpoch)
					{
						return;
					}
				}
				FutureSpawns.Add(new FutureSpawn
				{
					Id = id,
					RoomEpoch = roomEpoch,
					PrefabName = prefabName,
					InitialSpawnPos = initialSpawnPos,
					IsBoss = isBoss
				});
				return;
			}
		}
		AcceptHostSpawn(id, roomEpoch, prefabName, initialSpawnPos, isBoss);
	}

	private static void AcceptHostSpawn(int id, uint roomEpoch, string prefabName, Vector3 initialSpawnPos, bool isBoss)
	{
		double now = Time.unscaledTimeAsDouble;
		if (!Registry.OnHostEnemySpawn(id, roomEpoch, prefabName, ToNetVec3(initialSpawnPos), isBoss, now))
		{
			return;
		}
		Registry.ReconcileAll(MaxMatchRadius);
		SyncBindingsFromRegistry();

		if (ById.TryGetValue(id, out Entry bound) && bound.Unit != null)
		{
			return;
		}

		// Slot identities are provided by the encounter, never by ObjectPool.
		// Keep the host record until the local intro enables that Health.
		if (MiniBossProgress.IsSlot(prefabName))
			return;

		for (int i = 0; i < PendingSpawns.Count; i++)
		{
			if (PendingSpawns[i].Id == id)
			{
				if (isBoss)
				{
					PendingSpawns[i].IsBoss = true;
				}
				return;
			}
		}

		bool bossFight = !isBoss && BossFightUnderway();
		bool settledInRoom = !_transitioningRoom && !DungeonSync.IsGuestTransitioning && (Time.unscaledTime - _roomEnteredAt > 1.5f);
		float grace = bossFight ? BossFightGraceSeconds : (settledInRoom ? DynamicSpawnGraceSeconds : SpawnGraceSeconds);
		PendingSpawns.Add(new PendingSpawn
		{
			Id = id,
			RoomEpoch = roomEpoch,
			PrefabName = prefabName,
			InitialSpawnPos = initialSpawnPos,
			LivePosition = initialSpawnPos,
			IsBoss = isBoss,
			Due = Time.unscaledTime + grace,
			DuringBossFight = bossFight,
			RetryCount = 0
		});
	}

	private static bool BossFightUnderway()
	{
		if (Registry.CountActiveBosses() > 0)
		{
			return true;
		}
		foreach (Entry value in ByUnit.Values)
		{
			if (value.Boss && !value.Died && value.Unit != null && value.Unit.gameObject.activeInHierarchy)
			{
				return true;
			}
		}
		return false;
	}

	private static void FollowPending(int id, uint roomEpoch, Vector3 livePosition)
	{
		if (!Registry.TryGetHostRecord(id, out HostEnemyRecord record) || record.IsDead || record.IsGone)
			return;
		for (int i = 0; i < PendingSpawns.Count; i++)
		{
			if (PendingSpawns[i].Id == id)
			{
				// NEVER overwrite InitialSpawnPos; only update LivePosition for SpawnPuppet fallback.
				PendingSpawns[i].LivePosition = livePosition;
				return;
			}
		}
		// The original may have been destroyed, pooled, or cleared on scene exit.
		// A live snapshot is enough to retry even when the spawn was already seen.
		AcceptHostSpawn(id, roomEpoch, record.CleanPrefabName, FromNetVec3(record.InitialSpawnPos), record.IsBoss);
	}

	private static void ProcessSpawns()
	{
		if (PendingSpawns.Count == 0 || !MpSession.IsClient || _transitioningRoom || DungeonSync.IsGuestTransitioning || MMTransition.IsPlaying)
		{
			return;
		}
		EnsureEpoch();
		FlushDeferredEnables();
		if (Registry.ReconcileAll(MaxMatchRadius) > 0)
		{
			SyncBindingsFromRegistry();
		}
		for (int num = PendingSpawns.Count - 1; num >= 0; num--)
		{
			if (num >= PendingSpawns.Count)
			{
				continue;
			}
			PendingSpawn pendingSpawn = PendingSpawns[num];
			if (pendingSpawn.RoomEpoch != 0u && pendingSpawn.RoomEpoch != _syncedEpoch)
			{
				PendingSpawns.Remove(pendingSpawn);
				continue;
			}
			if (ById.TryGetValue(pendingSpawn.Id, out var existing) && existing.Unit != null)
			{
				PendingSpawns.Remove(pendingSpawn);
				continue;
			}
			if (Time.unscaledTime < pendingSpawn.Due)
			{
				continue;
			}
			if (Registry.TryGetHostRecord(pendingSpawn.Id, out HostEnemyRecord rec) && (rec.IsDead || rec.IsGone))
			{
				PendingSpawns.Remove(pendingSpawn);
				continue;
			}
			if (SpawnPuppet(pendingSpawn))
			{
				// BindGuestEntry inside SpawnPuppet may already have removed this entry from PendingSpawns;
				// remove by reference instead of index to prevent ArgumentOutOfRangeException or dropping a sibling!
				PendingSpawns.Remove(pendingSpawn);
			}
			else if (++pendingSpawn.RetryCount >= MaxSpawnRetries)
			{
				PendingSpawns.Remove(pendingSpawn);
			}
			else
			{
				pendingSpawn.Due = Time.unscaledTime + 1f;
			}
		}
	}

	private static Transform ResolveSpawnParent(GameObject prefab, bool isBoss)
	{
		bool hasBossIntro = isBoss ||
			prefab.GetComponent<FirstMiniBossIntro>() != null ||
			prefab.GetComponentInChildren<FirstMiniBossIntro>(includeInactive: true) != null ||
			prefab.GetComponent<BossIntro>() != null ||
			prefab.GetComponentInChildren<BossIntro>(includeInactive: true) != null;

		if (hasBossIntro)
		{
			if (MiniBossController.Instance != null && MiniBossController.Instance.gameObject.activeInHierarchy)
			{
				return MiniBossController.Instance.transform;
			}
			MiniBossManager manager = UnityEngine.Object.FindObjectOfType<MiniBossManager>();
			if (manager != null && manager.CurrentMiniBoss != null)
			{
				return manager.CurrentMiniBoss.transform;
			}
			MiniBossController controller = UnityEngine.Object.FindObjectOfType<MiniBossController>();
			if (controller != null)
			{
				return controller.transform;
			}
		}
		return (GenerateRoom.Instance != null) ? GenerateRoom.Instance.transform : null;
	}

	private static bool SpawnPuppet(PendingSpawn pending)
	{
		GameObject prefab = ResolveEnemyPrefab(pending.PrefabName);
		if (prefab == null)
		{
			if (UnresolvedPrefabs.Add(pending.PrefabName))
			{
				MpLog.Info("no local prefab for enemy '" + pending.PrefabName + "'; will retry mirroring the host's spawn");
			}
			return false;
		}
		try
		{
			Transform parent = ResolveSpawnParent(prefab, pending.IsBoss);
			GameObject spawned;
			_spawningForNetId = pending.Id;
			_spawningInitialPos = pending.InitialSpawnPos;
			try
			{
				spawned = ObjectPool.Spawn(prefab, parent, pending.LivePosition, Quaternion.identity);
			}
			finally
			{
				_spawningForNetId = 0;
			}
			if (spawned == null)
			{
				return false;
			}
			spawned.transform.position = pending.LivePosition;
			UnitObject component = spawned.GetComponent<UnitObject>();
			if (component == null)
			{
				VisualSync.StopObjectAudioLoops(spawned);
				ObjectPool.Recycle(spawned);
				return true;
			}
			EnsurePuppetVisibleAndClean(component, prefab);
			if (!ByUnit.TryGetValue(component, out var entry))
			{
				_spawningForNetId = pending.Id;
				_spawningInitialPos = pending.InitialSpawnPos;
				try
				{
					OnEnemyEnabled(component);
				}
				finally
				{
					_spawningForNetId = 0;
				}
			}
			if (ByUnit.TryGetValue(component, out entry))
			{
				if (!entry.Bound)
				{
					Forget(entry);
					VisualSync.StopObjectAudioLoops(spawned);
					ObjectPool.Recycle(spawned);
					return false;
				}
				if (entry.Id != pending.Id)
					return false;
				if (pending.IsBoss && !entry.Boss)
				{
					PromoteToBoss(entry);
				}
				entry.Smoother?.ResetForRoom(_syncedEpoch, ToNetVec3(pending.LivePosition));
			}
			else
			{
				ObjectPool.Recycle(spawned);
				return false;
			}
			if (pending.DuringBossFight)
			{
				Diagnostics.Count("summon-fast");
			}
			MpLog.Info($"mirrored the host's spawned enemy '{pending.PrefabName}' at {pending.LivePosition}" + (pending.DuringBossFight ? " after the boss-fight grace" : ""));
			return true;
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring enemy '" + pending.PrefabName + "': " + ex.Message);
			return false;
		}
	}

	private static void EnsureAddressableEnemyIndex()
	{
		if (_addressableEnemyIndex != null)
		{
			return;
		}
		_addressableEnemyIndex = new Dictionary<string, IResourceLocation>(StringComparer.OrdinalIgnoreCase);
		try
		{
			foreach (var locator in Addressables.ResourceLocators)
			{
				if (locator == null)
				{
					continue;
				}
				foreach (object key in locator.Keys)
				{
					if (!(key is string path))
					{
						continue;
					}
					if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					bool underEnemies = path.IndexOf("Prefabs/Enemies/", StringComparison.OrdinalIgnoreCase) >= 0;
					if (!underEnemies && path.IndexOf("Enemy", StringComparison.OrdinalIgnoreCase) < 0)
					{
						continue;
					}
					if (!locator.Locate(path, typeof(GameObject), out IList<IResourceLocation> locs) || locs == null || locs.Count == 0)
					{
						continue;
					}
					string fileName = System.IO.Path.GetFileNameWithoutExtension(path);
					string norm = EnemyMatchRegistry.NormalizePrefabName(fileName);
					if (string.IsNullOrEmpty(norm))
					{
						continue;
					}
					if (!_addressableEnemyIndex.ContainsKey(norm) || underEnemies)
					{
						_addressableEnemyIndex[norm] = locs[0];
					}
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("indexing addressable enemy prefabs: " + ex.Message);
		}
	}

	private static GameObject TryLoadAddressableRef(AssetReferenceGameObject assetRef, string targetNorm)
	{
		if (assetRef == null || !assetRef.RuntimeKeyIsValid() || !LoadedPrefabKeys.Add(assetRef.RuntimeKey))
		{
			return null;
		}
		try
		{
			AsyncOperationHandle<GameObject> handle = Addressables.LoadAssetAsync<GameObject>(assetRef.RuntimeKey);
			handle.WaitForCompletion();
			BossPrefabHandles.Add(handle);
			if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
			{
				string clean = EnemyMatchRegistry.NormalizePrefabName(handle.Result.name);
				if (!string.IsNullOrEmpty(clean))
				{
					EnemyPrefabs[clean] = handle.Result;
					if (string.Equals(clean, targetNorm, StringComparison.Ordinal))
					{
						return handle.Result;
					}
				}
			}
		}
		catch (Exception)
		{
		}
		return null;
	}

	private static GameObject ResolveEnemyPrefab(string rawName)
	{
		string prefabName = EnemyMatchRegistry.NormalizePrefabName(rawName);
		if (string.IsNullOrEmpty(prefabName))
		{
			return null;
		}
		GameObject found = ResolveEnemyPrefabExact(prefabName);
		if (found != null)
		{
			return found;
		}
		// Final fallback: strip " - Spawned" / " - Scout Spawn" suffix if exact variant asset is absent.
		int dash = prefabName.IndexOf(" - ", StringComparison.Ordinal);
		if (dash > 0)
		{
			string baseName = prefabName.Substring(0, dash).Trim();
			found = ResolveEnemyPrefabExact(baseName);
			if (found != null)
			{
				EnemyPrefabs[prefabName] = found;
				return found;
			}
		}
		return null;
	}

	private static GameObject ResolveEnemyPrefabExact(string prefabName)
	{
		if (string.IsNullOrEmpty(prefabName))
		{
			return null;
		}
		if (EnemyPrefabs.TryGetValue(prefabName, out var cached) && cached != null)
		{
			return cached;
		}
		for (int i = 0; i < BossPrefabHandles.Count; i++)
		{
			AsyncOperationHandle<GameObject> handle = BossPrefabHandles[i];
			if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
			{
				string clean = EnemyMatchRegistry.NormalizePrefabName(handle.Result.name);
				EnemyPrefabs[clean] = handle.Result;
				if (clean == prefabName)
				{
					return handle.Result;
				}
			}
		}
		ObjectPool pool = ObjectPool.instance;
		if (pool != null)
		{
			if (pool.pooledObjects != null)
			{
				foreach (GameObject key in pool.pooledObjects.Keys)
				{
					if (key != null && key.GetComponent<UnitObject>() != null)
					{
						string clean = EnemyMatchRegistry.NormalizePrefabName(key.name);
						EnemyPrefabs[clean] = key;
						if (clean == prefabName)
						{
							return key;
						}
					}
				}
			}
			if (pool.loadedAddressables != null)
			{
				foreach (AsyncOperationHandle<GameObject> handle in pool.loadedAddressables.Values)
				{
					if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null && handle.Result.GetComponent<UnitObject>() != null)
					{
						string clean = EnemyMatchRegistry.NormalizePrefabName(handle.Result.name);
						EnemyPrefabs[clean] = handle.Result;
						if (clean == prefabName)
						{
							return handle.Result;
						}
					}
				}
			}
			if (pool.loadedFromResources != null)
			{
				foreach (GameObject go in pool.loadedFromResources.Values)
				{
					if (go != null && go.GetComponent<UnitObject>() != null)
					{
						string clean = EnemyMatchRegistry.NormalizePrefabName(go.name);
						EnemyPrefabs[clean] = go;
						if (clean == prefabName)
						{
							return go;
						}
					}
				}
			}
		}
		EnemySpawningEnemies[] spawners = UnityEngine.Object.FindObjectsOfType<EnemySpawningEnemies>(includeInactive: true);
		for (int i = 0; i < spawners.Length; i++)
		{
			EnemySpawningEnemies spawner = spawners[i];
			if (spawner == null)
			{
				continue;
			}
			if (spawner.loadedAddressableAssets != null)
			{
				for (int j = 0; j < spawner.loadedAddressableAssets.Count; j++)
				{
					AsyncOperationHandle<GameObject> handle = spawner.loadedAddressableAssets[j];
					if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
					{
						string clean = EnemyMatchRegistry.NormalizePrefabName(handle.Result.name);
						EnemyPrefabs[clean] = handle.Result;
						if (clean == prefabName)
						{
							return handle.Result;
						}
					}
				}
			}
			GameObject loaded = TryLoadAddressableRef(spawner.EnemyPrefab, prefabName);
			if (loaded != null)
			{
				return loaded;
			}
		}
		UnitObject[] array = Resources.FindObjectsOfTypeAll<UnitObject>();
		GameObject nestedFallback = null;
		foreach (UnitObject unitObject in array)
		{
			if (unitObject == null || unitObject.gameObject.scene.IsValid())
			{
				continue;
			}
			if (EnemyMatchRegistry.NormalizePrefabName(unitObject.gameObject.name) != prefabName)
			{
				continue;
			}
			if (unitObject.transform.parent == null)
			{
				EnemyPrefabs[prefabName] = unitObject.gameObject;
				return unitObject.gameObject;
			}
			if (nestedFallback == null)
			{
				nestedFallback = unitObject.gameObject;
			}
		}
		EnsureAddressableEnemyIndex();
		if (_addressableEnemyIndex != null && _addressableEnemyIndex.TryGetValue(prefabName, out IResourceLocation loc) && loc != null)
		{
			try
			{
				AsyncOperationHandle<GameObject> handle = Addressables.LoadAssetAsync<GameObject>(loc);
				handle.WaitForCompletion();
				BossPrefabHandles.Add(handle);
				if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
				{
					EnemyPrefabs[prefabName] = handle.Result;
					return handle.Result;
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn($"loading addressable enemy prefab '{prefabName}': {ex.Message}");
			}
		}
		if (nestedFallback != null)
		{
			EnemyPrefabs[prefabName] = nestedFallback;
			return nestedFallback;
		}
		return null;
	}

	public static void OnEnemyDisabled(UnitObject unit)
	{
		if (unit == null || AllySync.IsPuppet(unit))
		{
			return;
		}
		if (_hidingOrphan)
		{
			return;
		}
		HostPendingEnables.Remove(unit);
		DeferredEnables.Remove(unit);
		if (!ByUnit.TryGetValue(unit, out var value))
		{
			Puppets.Remove(unit);
			return;
		}
		VisualSync.StopObjectAudioLoops(unit.gameObject);
		// ObjectPool.Recycle reparents before OnDisable. A pooled object must
		// never be reactivated by an old snapshot while still in the free list.
		bool recycled = ObjectPool.instance != null && unit.transform.parent == ObjectPool.instance.transform &&
			!ObjectPool.IsSpawned(unit.gameObject);
		if (MpSession.IsClient)
		{
			if (value.Orphaned && !recycled)
			{
				return;
			}
			if (!recycled && value.Bound && !value.Died && !IsRoomOrSceneTransitioning(unit) &&
				Registry.TryGetHostRecord(value.Id, out HostEnemyRecord hostRec) &&
				!hostRec.IsDead && !hostRec.IsGone)
			{
				return;
			}
			Forget(value);
			return;
		}
		// Rule A: EnemyStealth / MiniBossController / Snowman disable the UnitObject component while the
		// GameObject stays active & alive. Keep tracking it — NEVER send EnemyGone!
		if (unit.gameObject.activeInHierarchy && (unit.health == null || unit.health.HP > 0f) && !value.Died)
		{
			return;
		}
		if (!value.Died && unit.health != null && unit.health.HP <= 0f && !IsRoomOrSceneTransitioning(unit))
			HostEnemyDied(unit);
		bool suppressGone = value.Died || value.RoomEpoch != MpSession.RoomEpoch || IsRoomOrSceneTransitioning(unit);
		if (suppressGone)
		{
			HostPendingGones.Remove(value.Id);
			Registry.MarkGone(value.Id);
			Forget(value);
			return;
		}
		// Rule B: Defer EnemyGone briefly so same-frame EnemySpawner/EnemyRounds toggles or brief burrows
		// never destroy Guest's living mirror.
		HostPendingGones[value.Id] = new PendingHostGone
		{
			Id = value.Id,
			RoomEpoch = value.RoomEpoch,
			Unit = unit,
			Due = Time.unscaledTime + HostGoneDeferSeconds
		};
	}

	private static void Forget(Entry entry)
	{
		if (!ReferenceEquals(entry.Unit, null) && ByUnit.TryGetValue(entry.Unit, out var current) && current == entry)
		{
			ByUnit.Remove(entry.Unit);
			Puppets.Remove(entry.Unit);
		}
		if (entry.LocalKey != 0 && ByLocalKey.TryGetValue(entry.LocalKey, out Entry byLocal) && byLocal == entry)
		{
			Registry.RemoveLocal(entry.LocalKey);
			ByLocalKey.Remove(entry.LocalKey);
		}
		if (entry.Bound && ById.TryGetValue(entry.Id, out var value) && value == entry)
		{
			ById.Remove(entry.Id);
		}
	}

	private static void OnGone(NetReader reader)
	{
		int key = reader.ReadInt();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			if (roomEpoch > _syncedEpoch)
			{
				for (int i = FutureSpawns.Count - 1; i >= 0; i--)
				{
					if (FutureSpawns[i].Id == key && FutureSpawns[i].RoomEpoch == roomEpoch)
					{
						FutureSpawns.RemoveAt(i);
					}
				}
			}
			return;
		}
		Registry.MarkGone(key);
		for (int i = PendingSpawns.Count - 1; i >= 0; i--)
		{
			if (PendingSpawns[i].Id == key)
			{
				PendingSpawns.RemoveAt(i);
			}
		}
		if (!ById.TryGetValue(key, out var value))
		{
			return;
		}
		Forget(value);
		if (value.Unit == null)
		{
			return;
		}
		GameObject gameObject = value.Unit.gameObject;
		MpLog.Info("host removed enemy '" + VisualSync.CleanName(gameObject.name) + "' without a death; recycling our mirror");
		VisualSync.StopObjectAudioLoops(gameObject);
		DropHealthBar(value.Unit);
		try
		{
			if (gameObject.activeInHierarchy)
			{
				if (ObjectPool.IsSpawned(gameObject))
				{
					ObjectPool.Recycle(gameObject);
				}
				else
				{
					gameObject.SetActive(value: false);
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("recycling enemy mirror '" + gameObject.name + "': " + ex.Message);
			gameObject.SetActive(value: false);
		}
	}

	public static void HostEnemyDied(UnitObject unit)
	{
		if (!MpSession.IsHost || !MpSession.Connected || !ByUnit.TryGetValue(unit, out var value))
		{
			return;
		}
		if (value.Died)
		{
			Diagnostics.Count("death-resent");
			return;
		}
		value.Died = true;
		if (MiniBossProgress.IsSlot(value.CleanName))
			MiniBossSync.Died(unit.health);
		HostPendingGones.Remove(value.Id);
		Registry.MarkDead(value.Id);
		int id = value.Id;
		uint roomEpoch = value.RoomEpoch;
		Vector3 position = unit.transform.position;
		MpSession.Send(MsgId.EnemyDied, (NetWriter w) =>
		{
			w.WriteInt(id);
			w.WriteVector3(position);
			w.WriteUInt(roomEpoch);
		}, reliable: true);
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		if (_transitioningRoom)
		{
			if (!MMTransition.IsPlaying && _transitioningSince > 0f && Time.unscaledTime - _transitioningSince > 1.5f)
			{
				_transitioningRoom = false;
				_transitioningSince = 0f;
				EnsureEpoch();
				ReplayFutureForEpoch(_syncedEpoch);
				FlushDeferredEnables();
			}
			else
			{
				return;
			}
		}
		EnsureEpoch();
		if (MpSession.IsClient)
		{
			if (DungeonSync.IsGuestTransitioning || MMTransition.IsPlaying)
				return;
			FlushDeferredEnables();
			if (Time.unscaledTime >= _nextRoomAudit)
			{
				_nextRoomAudit = Time.unscaledTime + 0.5f;
				AuditRoomEnemies();
			}
			if (Registry.ReconcileAll(MaxMatchRadius) > 0)
			{
				SyncBindingsFromRegistry();
			}
			double localNow = Time.unscaledTimeAsDouble;
			float dt = Time.unscaledDeltaTime;
			Scratch.Clear();
			Scratch.AddRange(ByUnit.Values);
			foreach (Entry item in Scratch)
			{
				if (item.Unit == null)
				{
					Forget(item);
					continue;
				}
				if (item.Died)
					continue;
				if (!item.Bound || !item.HasTarget)
				{
					bool completed = DungeonSync.IsCurrentRoomCompleted();
					if (!item.Orphaned && !completed && localNow - item.RegisteredAt > 1.5)
					{
						RequestHostResyncThrottled();
					}
					// Elapsed time alone is not proof of a duplicate. Require a
					// complete live roster already represented by other puppets.
					if (!item.Bound && !item.Orphaned && !item.Boss && !DetectIsBoss(item.Unit) &&
						(completed || (Coverage.Confirmed(item.RegisteredAt, localNow) && PendingSpawns.Count == 0 &&
							!MMConversation.isPlaying && !LetterBox.IsPlaying)) &&
						Registry.ShouldHideOrphan(item.LocalKey, localNow, OrphanSeconds))
					{
						item.Orphaned = true;
						Diagnostics.Count("enemy-confirmed-extra");
						StopEnemyCoroutines(item.Unit);
						VisualSync.StopObjectAudioLoops(item.Unit.gameObject);
						_hidingOrphan = true;
						try
						{
							item.Unit.gameObject.SetActive(value: false);
						}
						finally
						{
							_hidingOrphan = false;
						}
					}
					continue;
				}
				if (item.Orphaned)
				{
					item.Orphaned = false;
					if (!item.Unit.gameObject.activeSelf)
					{
						item.Unit.gameObject.SetActive(value: true);
					}
				}
				if (item.Smoother == null)
				{
					continue;
				}
				NetVec3 smoothed = item.Smoother.Step(localNow, dt);
				Vector3 pos = FromNetVec3(smoothed);
				Transform transform = item.Unit.transform;
				transform.position = pos;
				if (item.Unit.rb != null)
				{
					item.Unit.rb.position = pos;
				}
			}
			return;
		}
		FlushHostPendingGones();
		if (Time.unscaledTime >= _nextRoomAudit)
		{
			_nextRoomAudit = Time.unscaledTime + 0.5f;
			AuditRoomEnemies();
		}
		if (Time.unscaledTime < _nextSnapshot)
		{
			return;
		}
		_nextSnapshot = Time.unscaledTime + SnapshotInterval;
		bool flag = Time.unscaledTime >= _nextPartMove;
		List<Entry> live = new List<Entry>();
		foreach (Entry value in ById.Values)
		{
			if (!value.Died && value.Unit != null && value.Unit.gameObject.activeInHierarchy)
			{
				live.Add(value);
				ShareAnimation(value);
				ShareParts(value);
				if (flag)
				{
					SharePartMoves(value);
				}
			}
		}
		if (live.Count == 0)
		{
			if (!LocationManager.IsDungeonActive() || MMTransition.IsPlaying || MMConversation.isPlaying ||
				LetterBox.IsPlaying || HostPendingEnables.Count != 0 || HostPendingGones.Count != 0 ||
				DeferredEnables.Count != 0 || Time.unscaledTime < _nextEmptyRoster)
				return;
			_nextEmptyRoster = Time.unscaledTime + 0.25f;
		}
		uint seq = ++_snapshotSeq;
		uint roomEpoch = _syncedEpoch;
		double senderTime = Time.unscaledTimeAsDouble;
		// Unreliable UDP payloads cannot exceed 1150 bytes. Each enemy uses 26.
		// A count of zero is an explicit host roster, not a lost snapshot.
		for (int start = 0; start < Math.Max(1, live.Count); start += 40)
		{
			int count = Math.Min(40, live.Count - start);
			MpSession.Send(MsgId.EnemySnapshot, w =>
			{
				w.WriteUInt(seq);
				w.WriteUInt(roomEpoch);
				w.WriteDouble(senderTime);
				w.WriteBool(count == live.Count);
				w.WriteUShort((ushort)count);
				for (int i = start; i < start + count; i++)
				{
					Entry entry = live[i];
					UnitObject unit = entry.Unit;
					w.WriteInt(entry.Id);
					w.WriteVector3(unit.transform.position);
					w.WriteFloat(unit.state != null ? unit.state.facingAngle : 0f);
					w.WriteByte((byte)(unit.state != null ? unit.state.CURRENT_STATE : StateMachine.State.Idle));
					w.WriteFloat(unit.health != null ? unit.health.HP : 0f);
					w.WriteBool(BodyVisible(entry));
				}
			}, reliable: false);
		}
		if (flag)
		{
			_nextPartMove = Time.unscaledTime + PartMoveInterval;
		}
	}

	internal static int VisibleBodies()
	{
		int count = 0;
		foreach (var entry in ById.Values)
			if (!entry.Died && entry.Unit != null && entry.Unit.gameObject.activeInHierarchy && BodyVisible(entry))
				count++;
		return count;
	}

	// Disposable two-client test only. Exercise recovery through normal snapshots.
	internal static int SimulateGuestBodyLoss(bool recycle)
	{
		foreach (var entry in ById.Values)
		{
			if (entry.Died || entry.Boss || entry.Unit == null || entry.Unit.health == null ||
				entry.Unit.health.HP <= 0 || !BodyVisible(entry))
				continue;
			int id = entry.Id;
			if (recycle)
				ObjectPool.Recycle(entry.Unit.gameObject);
			else
			{
				entry.Renderer.enabled = false;
				entry.Spine.skeleton.A = 0f;
			}
			return id;
		}
		return 0;
	}

	private static bool BodyVisible(Entry entry)
	{
		SkeletonAnimation spine = entry.Spine;
		if (spine == null || !spine.gameObject.activeInHierarchy || spine.skeleton == null || spine.skeleton.A < 0.05f)
			return false;
		if (entry.Renderer == null)
			entry.Renderer = spine.GetComponent<MeshRenderer>();
		Vector3 scale = spine.transform.lossyScale;
		return entry.Renderer != null && entry.Renderer.enabled && Mathf.Abs(scale.x * scale.y) > 0.0001f;
	}

	private static void RestoreVisibleBody(Entry entry)
	{
		if (entry.Spine == null)
			entry.Spine = FindSpine(entry.Unit);
		SkeletonAnimation spine = entry.Spine;
		if (spine == null || BodyVisible(entry))
			return;
		// AI routines that normally reveal the body are disabled on guests.
		// Restore only the host-visible body, never arbitrary boss parts or health.
		Transform root = entry.Unit.transform;
		if (!spine.transform.IsChildOf(root) && spine.transform != root)
			return;
		for (Transform node = spine.transform; node != null; node = node.parent)
		{
			if (!node.gameObject.activeSelf)
				node.gameObject.SetActive(true);
			Vector3 scale = node.localScale;
			if (Mathf.Abs(scale.x * scale.y) < 0.0001f)
				node.localScale = Vector3.one;
			if (node == root)
				break;
		}
		spine.ForceVisible = true;
		if (spine.skeleton == null)
			spine.Initialize(false);
		if (spine.skeleton != null && spine.skeleton.A < 0.05f)
			spine.skeleton.A = 1f;
		if (entry.Renderer == null)
			entry.Renderer = spine.GetComponent<MeshRenderer>();
		if (entry.Renderer != null)
			entry.Renderer.enabled = true;
		Diagnostics.Count("enemy-body-restored");
	}

	private static SkeletonAnimation FindSpine(UnitObject unit)
	{
		MonoBehaviour[] components = unit.GetComponents<MonoBehaviour>();
		foreach (MonoBehaviour monoBehaviour in components)
		{
			if (monoBehaviour == null)
			{
				continue;
			}
			for (Type type = monoBehaviour.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
			{
				FieldInfo field = type.GetField("Spine", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (!(field == null) && typeof(SkeletonAnimation).IsAssignableFrom(field.FieldType))
				{
					SkeletonAnimation skeletonAnimation;
					try
					{
						skeletonAnimation = field.GetValue(monoBehaviour) as SkeletonAnimation;
					}
					catch (Exception)
					{
						continue;
					}
					if (skeletonAnimation != null)
					{
						return skeletonAnimation;
					}
				}
			}
		}
		return unit.GetComponentInChildren<SkeletonAnimation>(includeInactive: true);
	}

	internal static void TrackEncounterActor(Health health)
	{
		var unit = health.GetComponent<UnitObject>();
		if (unit == null || _transitioningRoom || !IsEnemy(unit))
			return;
		if (!ByUnit.ContainsKey(unit))
		{
			if (MpSession.IsHost)
				RegisterHostEntryNow(unit);
			else
				OnEnemyEnabled(unit);
		}
		MarkBoss(health);
	}

	private static bool ForceKillHealth(Health health, Vector3 attackLocation)
	{
		bool previous = HealthSync.Bypass;
		HealthSync.Bypass = true;
		try
		{
			// A normal hit can be rejected in the last replicated guard, charmed buffer,
			// or inactive/burrowed state. Use the native ForceKill path with BreakBlocking.
			health.enabled = true;
			health.invincible = false;
			health.untouchable = false;
			if (health.IsCharmedBuffer)
			{
				health.ClearCharm();
			}
			if (health.state != null && health.state.CURRENT_STATE == StateMachine.State.InActive)
			{
				health.state.CURRENT_STATE = StateMachine.State.Idle;
			}
			health.DealDamage(Mathf.Max(99999f, health.CurrentHP), health.gameObject, attackLocation,
				BreakBlocking: true, Health.AttackTypes.Melee, dealDamageImmediately: true, Health.AttackFlags.ForceKill);
			return health == null || health.CurrentHP <= 0f;
		}
		finally
		{
			HealthSync.Bypass = previous;
		}
	}

	internal static bool ApplyBossDeath(Health health)
	{
		if (health.CurrentHP <= 0f)
			return true;
		if (!health.gameObject.activeInHierarchy)
			return false;
		var unit = health.GetComponent<UnitObject>();
		Entry entry = null;
		if (unit != null && ByUnit.TryGetValue(unit, out entry))
		{
			if (entry.Died)
				return true;
			entry.Died = true;
			VisualSync.StopObjectAudioLoops(unit.gameObject);
		}
		try
		{
			return ForceKillHealth(health, health.transform.position);
		}
		finally
		{
			if (entry != null && health != null && health.CurrentHP > 0f)
				entry.Died = false;
		}
	}

	public static void MarkBoss(Health boss)
	{
		if (boss == null)
		{
			return;
		}
		UnitObject component = boss.GetComponent<UnitObject>();
		if (!(component == null) && ByUnit.TryGetValue(component, out var value) && !value.Boss)
		{
			PromoteToBoss(value);
		}
	}

	private static void PromoteToBoss(Entry value)
	{
		if (value == null || value.Unit == null || value.Boss)
		{
			return;
		}
		value.Boss = true;
		if (Registry.TryGetLocalRecord(value.LocalKey, out LocalEnemyRecord localRec))
		{
			localRec.IsBoss = true;
		}
		if (value.Bound && Registry.TryGetHostRecord(value.Id, out HostEnemyRecord hostRec))
		{
			hostRec.IsBoss = true;
		}
		Diagnostics.Count("boss-marked");
		UnitObject component = value.Unit;
		value.Parts = BuildParts(component, full: true);
		value.PartByPath = null;
		if (MpSession.IsClient)
		{
			MakeHittable(component);
			LoadBossPrefabs(component);
		}
		int num = component.GetComponentsInChildren<Transform>(includeInactive: true).Length - 1;
		string text = ((value.Parts.Length >= MaxBossParts) ? ", part cap reached" : "");
		MpLog.Info($"mirroring every piece of boss '{VisualSync.CleanName(component.gameObject.name)}': {value.Parts.Length} of {num} child objects (depth {MaxBossPartDepth}{text})");
	}

	private static void WakeDeathCatEyes(EnemyDeathCatBoss deathCat)
	{
		GameObject enemyDeathCatEyesManager = deathCat.enemyDeathCatEyesManager;
		if (enemyDeathCatEyesManager == null || enemyDeathCatEyesManager.activeSelf)
		{
			return;
		}
		enemyDeathCatEyesManager.SetActive(value: true);
		List<EnemyDeathCatEye> list = enemyDeathCatEyesManager.GetComponent<EnemyDeathCatEyesManager>()?.Eyes;
		if (list != null)
		{
			foreach (EnemyDeathCatEye item in list)
			{
				if (item != null)
				{
					item.enabled = true;
				}
			}
		}
		MpLog.Info($"woke Narinder's eyes ({list?.Count ?? 0}), which his skipped Start would have done");
	}

	private static void LoadBossPrefabs(UnitObject unit)
	{
		int num = 0;
		int num2 = 0;
		MonoBehaviour[] components = unit.GetComponentsInChildren<MonoBehaviour>(includeInactive: true);
		foreach (MonoBehaviour monoBehaviour in components)
		{
			if (monoBehaviour == null)
			{
				continue;
			}
			Type type = monoBehaviour.GetType();
			while (type != null && type != typeof(MonoBehaviour))
			{
				FieldInfo[] fields = type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				foreach (FieldInfo fieldInfo in fields)
				{
					if (!typeof(AssetReferenceGameObject).IsAssignableFrom(fieldInfo.FieldType) && !typeof(IEnumerable).IsAssignableFrom(fieldInfo.FieldType))
					{
						continue;
					}
					object value;
					try
					{
						value = fieldInfo.GetValue(monoBehaviour);
					}
					catch (Exception)
					{
						continue;
					}
					foreach (AssetReferenceGameObject item2 in PrefabReferences(value))
					{
						if (!LoadedPrefabKeys.Add(item2.RuntimeKey))
						{
							continue;
						}
						try
						{
							AsyncOperationHandle<GameObject> item = Addressables.LoadAssetAsync<GameObject>(item2.RuntimeKey);
							item.WaitForCompletion();
							BossPrefabHandles.Add(item);
							if (item.Status == AsyncOperationStatus.Succeeded && item.Result != null)
							{
								EnemyPrefabs[VisualSync.CleanName(item.Result.name)] = item.Result;
								num++;
							}
							else
							{
								num2++;
							}
						}
						catch (Exception)
						{
							num2++;
						}
					}
				}
				type = type.BaseType;
			}
		}
		if (num + num2 > 0)
		{
			MpLog.Info($"loaded {num} prefabs that boss '{VisualSync.CleanName(unit.gameObject.name)}' loads for itself" + ((num2 > 0) ? $"; {num2} failed" : ""));
		}
	}

	private static IEnumerable<AssetReferenceGameObject> PrefabReferences(object value)
	{
		if (value is AssetReferenceGameObject assetReferenceGameObject)
		{
			if (assetReferenceGameObject.RuntimeKeyIsValid())
			{
				yield return assetReferenceGameObject;
			}
		}
		else
		{
			if (value is string || !(value is IEnumerable enumerable))
			{
				yield break;
			}
			foreach (object item in enumerable)
			{
				if (item is AssetReferenceGameObject assetReferenceGameObject2 && assetReferenceGameObject2.RuntimeKeyIsValid())
				{
					yield return assetReferenceGameObject2;
				}
			}
		}
	}

	private static void ReleaseBossPrefabs()
	{
		foreach (AsyncOperationHandle<GameObject> bossPrefabHandle in BossPrefabHandles)
		{
			if (bossPrefabHandle.IsValid())
			{
				Addressables.Release(bossPrefabHandle);
			}
		}
		BossPrefabHandles.Clear();
		LoadedPrefabKeys.Clear();
	}

	private static void MakeHittable(UnitObject unit)
	{
		if (unit.health != null && !unit.health.enabled)
		{
			unit.health.enabled = true;
			MpLog.Info("enabled the health of boss '" + VisualSync.CleanName(unit.gameObject.name) + "', which its skipped Start would have done");
		}
		if (unit is EnemyDeathCatBoss deathCat)
		{
			WakeDeathCatEyes(deathCat);
		}
		if (unit.health != null)
		{
			unit.health.invincible = false;
		}
		Collider2D[] components = unit.GetComponents<Collider2D>();
		foreach (Collider2D collider2D in components)
		{
			if (collider2D != null && !collider2D.isTrigger)
			{
				collider2D.enabled = true;
			}
		}
		if (unit.health != null && unit.health.CircleCollider2D != null)
		{
			unit.health.CircleCollider2D.enabled = true;
		}
	}

	private static int DepthOf(Transform root, Transform node)
	{
		int num = 0;
		Transform parent = node.parent;
		while (parent != null && parent != root)
		{
			num++;
			parent = parent.parent;
		}
		return num;
	}

	private static Part[] BuildParts(UnitObject unit, bool full)
	{
		SkeletonAnimation[] componentsInChildren = unit.GetComponentsInChildren<SkeletonAnimation>(includeInactive: true);
		if (!full && componentsInChildren.Length == 0)
		{
			return NoParts;
		}
		HashSet<Transform> hashSet = new HashSet<Transform>();
		SkeletonAnimation[] array = componentsInChildren;
		foreach (SkeletonAnimation skeletonAnimation in array)
		{
			if (!(skeletonAnimation == null))
			{
				Transform transform = skeletonAnimation.transform;
				while (transform != null && transform != unit.transform && hashSet.Add(transform))
				{
					transform = transform.parent;
				}
			}
		}
		Transform[] componentsInChildren2;
		if (full)
		{
			componentsInChildren2 = unit.GetComponentsInChildren<Transform>(includeInactive: true);
			foreach (Transform transform2 in componentsInChildren2)
			{
				if (!(transform2 == null) && !(transform2 == unit.transform))
				{
					if (hashSet.Count >= MaxBossParts)
					{
						break;
					}
					if (DepthOf(unit.transform, transform2) < MaxBossPartDepth)
					{
						hashSet.Add(transform2);
					}
				}
			}
		}
		if (hashSet.Count == 0)
		{
			return NoParts;
		}
		List<Part> list = new List<Part>();
		componentsInChildren2 = unit.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform3 in componentsInChildren2)
		{
			if (!(transform3 == null) && hashSet.Contains(transform3))
			{
				list.Add(new Part
				{
					Path = PathOf(unit.transform, transform3),
					Object = transform3.gameObject,
					Spine = transform3.GetComponent<SkeletonAnimation>()
				});
			}
		}
		if (list.Count != 0)
		{
			return list.ToArray();
		}
		return NoParts;
	}

	public static bool TryGetOwnedHealth(Health victim, out int id, out string path)
	{
		id = 0;
		path = null;
		if (victim == null)
		{
			return false;
		}
		Transform transform = victim.transform;
		Transform parent = transform.parent;
		while (parent != null)
		{
			UnitObject component = parent.GetComponent<UnitObject>();
			if (!(component == null) && ByUnit.TryGetValue(component, out var value))
			{
				if (!value.Bound && MpSession.IsClient && Registry.ReconcileAll(MaxMatchRadius) > 0)
				{
					SyncBindingsFromRegistry();
				}
				if (!value.Bound)
				{
					return false;
				}
				id = value.Id;
				path = PathOf(parent, transform);
				return true;
			}
			parent = parent.parent;
		}
		return false;
	}

	public static Health FindOwnedHealth(int id, string path)
	{
		if (string.IsNullOrEmpty(path) || !ById.TryGetValue(id, out var value) || value.Unit == null)
		{
			return null;
		}
		Transform transform = value.Unit.transform.Find(path);
		if (!(transform != null))
		{
			return null;
		}
		return transform.GetComponent<Health>();
	}

	private static string PathOf(Transform root, Transform node)
	{
		string text = node.name;
		Transform parent = node.parent;
		while (parent != null && parent != root)
		{
			text = parent.name + "/" + text;
			parent = parent.parent;
		}
		return text;
	}

	private static string AnimationOf(SkeletonAnimation spine, out bool loop)
	{
		loop = false;
		if (spine == null || spine.AnimationState == null)
		{
			return string.Empty;
		}
		TrackEntry current = spine.AnimationState.GetCurrent(0);
		if (current == null || current.Animation == null)
		{
			return string.Empty;
		}
		loop = current.Loop;
		return current.Animation.Name;
	}

	private static void ShareParts(Entry entry)
	{
		Part[] parts = entry.Parts;
		if (parts == null || parts.Length == 0)
		{
			return;
		}
		List<Part> changed = null;
		Part[] array = parts;
		foreach (Part part in array)
		{
			if (!(part.Object == null))
			{
				bool activeSelf = part.Object.activeSelf;
				string text = AnimationOf(part.Spine, out var loop);
				if (!part.Known || activeSelf != part.LastActive || !(text == part.LastAnimation) || loop != part.LastLoop)
				{
					part.Known = true;
					part.LastActive = activeSelf;
					part.LastAnimation = text;
					part.LastLoop = loop;
					(changed ?? (changed = new List<Part>())).Add(part);
				}
			}
		}
		if (changed == null)
		{
			return;
		}
		int id = entry.Id;
		uint roomEpoch = entry.RoomEpoch;
		Diagnostics.Count("part-sent");
		MpSession.Send(MsgId.EnemyParts, (NetWriter w) =>
		{
			w.WriteInt(id);
			w.WriteUInt(roomEpoch);
			w.WriteByte((byte)Mathf.Min(changed.Count, 255));
			for (int j = 0; j < changed.Count && j < 255; j++)
			{
				Part part2 = changed[j];
				w.WriteString(part2.Path);
				w.WriteBool(part2.LastActive);
				w.WriteString(part2.LastAnimation);
				w.WriteBool(part2.LastLoop);
			}
		}, reliable: true);
	}

	private static void SharePartMoves(Entry entry)
	{
		if (!entry.Boss || entry.Parts == null || entry.Parts.Length == 0)
		{
			return;
		}
		List<Part> moved = null;
		Part[] parts = entry.Parts;
		foreach (Part part in parts)
		{
			if (!(part.Object == null) && part.Object.activeInHierarchy)
			{
				Vector3 localPosition = part.Object.transform.localPosition;
				if (!part.PositionKnown || !((localPosition - part.LastPosition).sqrMagnitude < 0.0004f))
				{
					part.PositionKnown = true;
					part.LastPosition = localPosition;
					(moved ?? (moved = new List<Part>())).Add(part);
				}
			}
		}
		if (moved == null)
		{
			return;
		}
		int id = entry.Id;
		uint roomEpoch = entry.RoomEpoch;
		Diagnostics.Count("move-sent");
		MpSession.Send(MsgId.EnemyPartMove, (NetWriter w) =>
		{
			w.WriteInt(id);
			w.WriteUInt(roomEpoch);
			w.WriteByte((byte)Mathf.Min(moved.Count, 255));
			for (int j = 0; j < moved.Count && j < 255; j++)
			{
				w.WriteString(moved[j].Path);
				w.WriteVector3(moved[j].LastPosition);
			}
		}, reliable: false);
	}

	private static void OnPartMove(NetReader reader)
	{
		int key = reader.ReadInt();
		uint roomEpoch = reader.ReadUInt();
		byte b = reader.ReadByte();
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			return;
		}
		for (int i = 0; i < b; i++)
		{
			string path = reader.ReadString();
			Vector3 localPosition = reader.ReadVector3();
			if (ById.TryGetValue(key, out var value))
			{
				Part part = FindPart(value, path);
				if (part != null && !(part.Object == null))
				{
					Diagnostics.Count("move-shown");
					part.Object.transform.localPosition = localPosition;
				}
			}
		}
	}

	private static Part FindPart(Entry entry, string path)
	{
		if (entry.PartByPath == null)
		{
			entry.PartByPath = new Dictionary<string, Part>();
			if (entry.Parts != null)
			{
				Part[] parts = entry.Parts;
				foreach (Part part in parts)
				{
					entry.PartByPath[part.Path] = part;
				}
			}
		}
		if (!entry.PartByPath.TryGetValue(path, out var value))
		{
			return null;
		}
		return value;
	}

	private static void OnParts(NetReader reader)
	{
		int key = reader.ReadInt();
		uint roomEpoch = reader.ReadUInt();
		byte b = reader.ReadByte();
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			return;
		}
		for (int i = 0; i < b; i++)
		{
			string path = reader.ReadString();
			bool flag = reader.ReadBool();
			string text = reader.ReadString();
			bool loop = reader.ReadBool();
			if (!ById.TryGetValue(key, out var value))
			{
				if (!PendingParts.TryGetValue(key, out List<PendingPartUpdate> list))
				{
					list = (PendingParts[key] = new List<PendingPartUpdate>());
				}
				list.Add(new PendingPartUpdate
				{
					Path = path,
					Active = flag,
					Anim = text,
					Loop = loop
				});
				continue;
			}
			ApplyPartUpdate(value, path, flag, text, loop);
		}
	}

	private static void ApplyPartUpdate(Entry value, string path, bool flag, string text, bool loop)
	{
		Part part = FindPart(value, path);
		if (part == null || part.Object == null)
		{
			Diagnostics.Count("part-nomatch");
			return;
		}
		Diagnostics.Count("part-shown");
		if (part.Object.activeSelf != flag)
		{
			part.Object.SetActive(flag);
		}
		if (part.Spine == null || part.Spine.AnimationState == null)
		{
			return;
		}
		if (string.IsNullOrEmpty(text))
		{
			if (!string.IsNullOrEmpty(part.LastAnimation))
			{
				part.Spine.AnimationState.SetEmptyAnimation(0, 0.1f);
			}
		}
		else if (text != part.LastAnimation && part.Spine.Skeleton?.Data?.FindAnimation(text) != null)
		{
			part.Spine.AnimationState.SetAnimation(0, text, loop);
		}
		part.LastAnimation = text;
	}

	private static void ShareAnimation(Entry entry)
	{
		if (entry.Spine == null || entry.Spine.AnimationState == null)
		{
			return;
		}
		TrackEntry current = entry.Spine.AnimationState.GetCurrent(0);
		if (current == null || current.Animation == null)
		{
			return;
		}
		string name = current.Animation.Name;
		if (!(name == entry.LastAnimation))
		{
			entry.LastAnimation = name;
			int id = entry.Id;
			uint roomEpoch = entry.RoomEpoch;
			bool loop = current.Loop;
			MpSession.Send(MsgId.EnemyAnimation, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteString(name);
				w.WriteBool(loop);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
		}
	}

	private static void OnSnapshot(NetReader reader)
	{
		uint seq = reader.ReadUInt();
		uint roomEpoch = reader.ReadUInt();
		double senderTime = reader.ReadDouble();
		bool covered = reader.ReadBool();
		ushort num = reader.ReadUShort();
		if (!MpSession.IsClient || _transitioningRoom || DungeonSync.IsGuestTransitioning || MMTransition.IsPlaying)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			return;
		}
		double localNow = Time.unscaledTimeAsDouble;
		for (int i = 0; i < num; i++)
		{
			int netId = reader.ReadInt();
			Vector3 vector = new Vector3(reader.ReadFloat(), reader.ReadFloat(), reader.ReadFloat());
			float facingAngle = reader.ReadFloat();
			StateMachine.State state = (StateMachine.State)reader.ReadByte();
			float hp = reader.ReadFloat();
			bool visible = reader.ReadBool();

			if (!Registry.UpdateHostSnapshotPos(netId, roomEpoch, ToNetVec3(vector)))
			{
				covered = false;
				if (!Registry.TryGetHostRecord(netId, out _))
					RequestHostResyncThrottled();
				continue;
			}

			if (!ById.TryGetValue(netId, out var value) || value.Unit == null)
			{
				covered = false;
				if (value != null)
					Forget(value);
				FollowPending(netId, roomEpoch, vector);
				continue;
			}
			if (value.Smoother == null)
			{
				value.Smoother = CreateSmoother(_syncedEpoch, vector);
			}
			int snapsBefore = value.Smoother.SnapCount;
			SnapshotSample sample = new SnapshotSample(seq, roomEpoch, senderTime, ToNetVec3(vector), NetVec2.Zero, facingAngle, facingAngle, (byte)state);
			if (!value.Smoother.Apply(sample, localNow))
			{
				covered = false;
				continue;
			}
			if (!value.HasTarget || value.Smoother.SnapCount != snapsBefore)
			{
				Vector3 snapped = FromNetVec3(value.Smoother.CurrentPosition);
				value.Unit.transform.position = snapped;
				if (value.Unit.rb != null)
				{
					value.Unit.rb.position = snapped;
				}
			}
			value.HasTarget = true;
			if (!value.Died && hp > 0f && !value.Unit.gameObject.activeSelf && !_transitioningRoom)
			{
				value.Orphaned = false;
				value.Unit.gameObject.SetActive(value: true);
				EnsurePuppetVisibleAndClean(value.Unit, null);
			}
			else if (value.Orphaned)
			{
				value.Orphaned = false;
				if (!value.Unit.gameObject.activeSelf)
				{
					value.Unit.gameObject.SetActive(value: true);
				}
			}
			if (visible && hp > 0f)
				RestoreVisibleBody(value);
			if (!value.Unit.gameObject.activeInHierarchy || (visible && !BodyVisible(value)))
				covered = false;
			if (value.Unit.state != null)
			{
				value.Unit.state.facingAngle = facingAngle;
				if (value.Unit.state.CURRENT_STATE != state)
				{
					value.Unit.state.CURRENT_STATE = state;
				}
			}
			if (value.Unit.health != null && hp > 0f && !Mathf.Approximately(value.Unit.health.HP, hp))
			{
				bool damaged = value.Unit.health.HP > hp;
				value.Unit.health.HP = hp;
				if (damaged)
				{
					ShowHitFeedback(value.Unit, vector);
				}
				CutsceneSync.PuppetHealthChanged(value.Unit);
			}
		}
		Coverage.Observe(seq, localNow, covered, num == 0);
	}

	private static void OnAnimation(NetReader reader)
	{
		int key = reader.ReadInt();
		string text = reader.ReadString();
		bool flag = reader.ReadBool();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			return;
		}
		if (!ById.TryGetValue(key, out var value))
		{
			PendingAnimations[key] = (text, flag);
			return;
		}
		ApplyAnimationToEntry(value, text, flag);
	}

	private static void ApplyAnimationToEntry(Entry value, string text, bool flag)
	{
		if (value == null || value.Spine == null || value.Spine.AnimationState == null || value.Spine.Skeleton?.Data?.FindAnimation(text) == null)
		{
			return;
		}
		TrackEntry current = value.Spine.AnimationState.GetCurrent(0);
		if (current != null && current.Animation != null && current.Animation.Name == text)
		{
			if (current.Loop != flag)
			{
				current.Loop = flag;
			}
			Diagnostics.Count("enemyanim-repeat");
		}
		else
		{
			value.Spine.AnimationState.SetAnimation(0, text, flag);
		}
	}

	private static void OnDied(NetReader reader)
	{
		int key = reader.ReadInt();
		Vector3 attackLocation = reader.ReadVector3();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch != _syncedEpoch)
		{
			if (roomEpoch > _syncedEpoch)
			{
				for (int i = FutureSpawns.Count - 1; i >= 0; i--)
				{
					if (FutureSpawns[i].Id == key && FutureSpawns[i].RoomEpoch == roomEpoch)
					{
						FutureSpawns.RemoveAt(i);
					}
				}
			}
			return;
		}
		bool encounterSlot = Registry.TryGetHostRecord(key, out var record) && MiniBossProgress.IsSlot(record.CleanPrefabName);
		Registry.MarkDead(key);
		// MiniBossSync replays this death by slot once the intro has subscribed
		// the local manager, even when EnemyDied preceded the local registration.
		if (encounterSlot)
			return;
		for (int i = PendingSpawns.Count - 1; i >= 0; i--)
		{
			if (PendingSpawns[i].Id == key)
			{
				PendingSpawns.RemoveAt(i);
			}
		}
		if (!ById.TryGetValue(key, out var value) || value.Unit == null)
		{
			return;
		}
		Health health = value.Unit.health;
		if (health == null)
		{
			return;
		}
		if (value.Died || health.CurrentHP <= 0f)
		{
			Diagnostics.Count("death-repeat");
			return;
		}
		value.Died = true;
		VisualSync.StopObjectAudioLoops(value.Unit.gameObject);
		if (!value.Unit.gameObject.activeInHierarchy)
		{
			DropHealthBar(value.Unit);
			Forget(value);
			return;
		}
		try
		{
			ForceKillHealth(health, attackLocation);
		}
		finally
		{
			if (health != null && health.CurrentHP > 0f)
			{
				value.Died = false;
			}
		}
	}

	private static void OnModifier(NetReader reader)
	{
		int key = reader.ReadInt();
		byte b = reader.ReadByte();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient || b == byte.MaxValue)
		{
			return;
		}
		EnsureEpoch();
		if (roomEpoch != 0u && roomEpoch < _syncedEpoch)
		{
			return;
		}
		if (roomEpoch != 0u && roomEpoch > _syncedEpoch)
		{
			if (MpSession.RoomEpoch >= roomEpoch)
			{
				ResetForRoomEpoch(MpSession.RoomEpoch, clearFutureSpawns: false);
			}
			else
			{
				FutureModifiers.Add(new FutureModifier
				{
					Id = key,
					RoomEpoch = roomEpoch,
					Modifier = b
				});
				return;
			}
		}
		ApplyOrQueueModifier(key, b);
	}

	private static void ApplyModifierSafe(UnitObject unit, EnemyModifier.ModifierType modifierType)
	{
		if (unit == null)
		{
			return;
		}
		if (unit.modifier != null)
		{
			if (unit.modifier.Modifier == modifierType)
			{
				return;
			}
			float previousHp = (unit.health != null) ? unit.health.HP : 0f;
			float previousTotalHp = (unit.health != null) ? unit.health.totalHP : 0f;
			if (unit.modifierIcon != null)
			{
				unit.RemoveModifier();
			}
			else
			{
				if (unit.health != null && unit.modifier.HealthMultiplier > 0f)
				{
					unit.health.totalHP /= unit.modifier.HealthMultiplier;
				}
				unit.modifier = null;
			}
			if (unit.health != null && previousTotalHp > 0f)
			{
				unit.health.HP = Mathf.Clamp(previousHp, 0f, unit.health.totalHP);
			}
		}
		unit.ForceSetModifier(modifierType);
	}

	private static void ApplyOrQueueModifier(int netId, byte modifier)
	{
		if (modifier == byte.MaxValue)
		{
			return;
		}
		if (ById.TryGetValue(netId, out var value) && value.Unit != null)
		{
			ApplyModifierSafe(value.Unit, (EnemyModifier.ModifierType)modifier);
		}
		else
		{
			PendingModifiers[netId] = modifier;
		}
	}

	public static void ShowHitFeedback(UnitObject unit, Vector3 location)
	{
		if (unit == null || !unit.gameObject.activeInHierarchy)
		{
			return;
		}
		GameObject attacker = ((Slots.Local != null) ? Slots.Local.gameObject : unit.gameObject);
		ShowHPBar component = unit.GetComponent<ShowHPBar>();
		if (component != null)
		{
			try
			{
				component.OnHit(attacker, location, Health.AttackTypes.Melee, FromBehind: false);
			}
			catch (Exception ex)
			{
				MpLog.Warn("showing an enemy health bar: " + ex.Message);
			}
		}
		FlashOnHit(unit);
	}

	private static void DropHealthBar(UnitObject unit)
	{
		if (unit == null)
		{
			return;
		}
		ShowHPBar[] componentsInChildren = unit.GetComponentsInChildren<ShowHPBar>(includeInactive: true);
		foreach (ShowHPBar showHPBar in componentsInChildren)
		{
			if (!(showHPBar == null) && !(showHPBar.hpBar == null))
			{
				try
				{
					showHPBar.DestroyHPBar();
				}
				catch (Exception ex)
				{
					MpLog.Warn("clearing an enemy health bar: " + ex.Message);
				}
			}
		}
	}

	private static void FlashOnHit(UnitObject unit)
	{
		if (unit == null || !unit.gameObject.activeInHierarchy)
		{
			return;
		}
		try
		{
			SimpleSpineFlash[] componentsInChildren = unit.GetComponentsInChildren<SimpleSpineFlash>();
			if (componentsInChildren.Length != 0)
			{
				SimpleSpineFlash[] array = componentsInChildren;
				for (int i = 0; i < array.Length; i++)
				{
					if (array[i] != null && array[i].gameObject.activeInHierarchy)
					{
						array[i].FlashFillRed();
					}
				}
			}
			else
			{
				SimpleSpineAnimator anim = unit.GetComponentInChildren<SimpleSpineAnimator>();
				if (anim != null && anim.gameObject.activeInHierarchy)
				{
					anim.FlashFillRed();
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("flashing an enemy on hit: " + ex.Message);
		}
	}
}
