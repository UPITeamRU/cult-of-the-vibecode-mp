using System;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMRoomGeneration;
using MMTools;
using Spine;
using Spine.Unity;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class AllySync
{
	private sealed class Owned
	{
		public int Id;

		public uint RoomEpoch;

		public UnitObject Unit;

		public SkeletonAnimation Spine;

		public string LastAnimation;
	}

	private sealed class Puppet
	{
		public int Id;

		public uint RoomEpoch;

		public UnitObject Unit;

		public SkeletonAnimation Spine;

		public SnapshotSmoother Smoother;

		public bool HasTarget;

		public Health.Team OriginalTeam;

		public bool OriginalTeamSaved;

		public bool OriginalUsePathing;

		public bool OriginalInvincible;

		public bool OriginalUntouchable;

		public bool Restored;
	}

	private const float SnapshotInterval = 0.05f;

	private const float FollowSharpness = 14f;

	private const float SnapDistance = 5f;

	private static readonly Dictionary<UnitObject, Owned> OwnedByUnit = new Dictionary<UnitObject, Owned>();

	private static readonly Dictionary<int, Puppet> PuppetsById = new Dictionary<int, Puppet>();

	private static readonly HashSet<UnitObject> PuppetUnits = new HashSet<UnitObject>();

	private static readonly Dictionary<string, GameObject> Prefabs = new Dictionary<string, GameObject>();

	private static readonly HashSet<string> Unresolved = new HashSet<string>();

	private static int _spawningDepth;

	private static int _nextId;

	private static uint _snapshotSeq;

	private static float _nextSnapshot;

	internal static bool IsSpawningPuppet => _spawningDepth > 0;

	internal static void MarkPuppetEarly(UnitObject unit)
	{
		if (!IsSpawningPuppet || unit == null)
		{
			return;
		}
		if (PuppetUnits.Add(unit))
		{
			unit.UsePathing = false;
			EnemySync.DisablePuppetDamageColliders(unit);
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.AllySpawn, OnSpawn);
		MpSession.Register(MsgId.AllySnapshot, OnSnapshot);
		MpSession.Register(MsgId.AllyAnim, OnAnim);
		MpSession.Register(MsgId.AllyGone, OnGone);
		MpSession.OnTick += Tick;
		MpSession.OnLateTick += LateTick;
		MpSession.OnStopped += Clear;
	}

	private static void Clear()
	{
		OwnedByUnit.Clear();
		foreach (Puppet value in PuppetsById.Values)
		{
			if (value.Unit != null)
			{
				VisualSync.StopObjectAudioLoops(value.Unit.gameObject);
				VisualSync.UnmarkMirrored(value.Unit.gameObject);
				RestorePuppetState(value, forActiveRecycle: false);
			}
		}
		PuppetsById.Clear();
		PuppetUnits.Clear();
		_spawningDepth = 0;
		_snapshotSeq = 0u;
	}

	private static void RestorePuppetState(Puppet puppet, bool forActiveRecycle)
	{
		if (puppet == null || puppet.Restored || puppet.Unit == null)
		{
			return;
		}
		puppet.Restored = true;
		puppet.Unit.UsePathing = puppet.OriginalUsePathing;
		Health health = puppet.Unit.health;
		if (health == null)
		{
			return;
		}
		health.invincible = puppet.OriginalInvincible;
		health.untouchable = puppet.OriginalUntouchable;
		if (!puppet.OriginalTeamSaved || health.team == puppet.OriginalTeam)
		{
			return;
		}
		if (forActiveRecycle && puppet.Unit.gameObject.activeInHierarchy)
		{
			// Restore team right before ObjectPool.Recycle deactivates the object so Health.OnDisable
			// removes it from the restored team list and leaves the pooled prefab clean.
			Health.AddToTeam(health, puppet.OriginalTeam);
		}
		else
		{
			// Already disabling/inactive: detach from current team list without re-adding to Health.team2.
			health.RemoveFromTeam();
			health.team = puppet.OriginalTeam;
		}
	}

	public static bool IsPuppet(UnitObject unit)
	{
		if (unit != null)
		{
			return PuppetUnits.Contains(unit);
		}
		return false;
	}

	private static bool IsAlly(UnitObject unit)
	{
		if (unit == null || unit.health == null)
		{
			return false;
		}
		if (unit.health.team != Health.Team.PlayerTeam || unit.health.isPlayer)
		{
			return false;
		}
		return unit.GetComponent<PlayerFarming>() == null;
	}

	public static void OnUnitEnabled(UnitObject unit)
	{
		if (_spawningDepth <= 0 && MpSession.Connected && IsAlly(unit) && !PuppetUnits.Contains(unit) && !OwnedByUnit.ContainsKey(unit))
		{
			int id = ((MpSession.IsHost ? 1 : 2) << 24) | (++_nextId & 0xFFFFFF);
			uint roomEpoch = MpSession.RoomEpoch;
			OwnedByUnit[unit] = new Owned
			{
				Id = id,
				RoomEpoch = roomEpoch,
				Unit = unit,
				Spine = unit.GetComponentInChildren<SkeletonAnimation>(includeInactive: true)
			};
			string prefabName = Clean(unit.gameObject.name);
			Vector3 position = unit.transform.position;
			float scale = unit.transform.localScale.x;
			MpSession.Send(MsgId.AllySpawn, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteString(prefabName);
				w.WriteVector3(position);
				w.WriteFloat(scale);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
			MpLog.Info("summoned ally '" + prefabName + "'; told " + MpSession.PeerName);
		}
	}

	public static void OnUnitDisabled(UnitObject unit)
	{
		if (unit == null)
		{
			return;
		}
		if (OwnedByUnit.TryGetValue(unit, out var owned))
		{
			OwnedByUnit.Remove(unit);
			bool transitioning = MMTransition.IsPlaying || !unit.gameObject.scene.isLoaded;
			if (MpSession.Connected && !transitioning)
			{
				MpSession.Send(MsgId.AllyGone, (NetWriter w) =>
				{
					w.WriteInt(owned.Id);
				}, reliable: true);
			}
		}
		else
		{
			if (!PuppetUnits.Remove(unit))
			{
				return;
			}
			VisualSync.StopObjectAudioLoops(unit.gameObject);
			VisualSync.UnmarkMirrored(unit.gameObject);
			List<int> list = new List<int>();
			foreach (KeyValuePair<int, Puppet> item in PuppetsById)
			{
				if (item.Value.Unit == unit)
				{
					RestorePuppetState(item.Value, forActiveRecycle: false);
					list.Add(item.Key);
				}
			}
			foreach (int item2 in list)
			{
				PuppetsById.Remove(item2);
			}
		}
	}

	private static void Tick()
	{
		if (!MpSession.Connected || OwnedByUnit.Count == 0 || Time.unscaledTime < _nextSnapshot)
		{
			return;
		}
		_nextSnapshot = Time.unscaledTime + 0.05f;
		List<Owned> live = new List<Owned>();
		foreach (Owned value in OwnedByUnit.Values)
		{
			if (value.Unit != null && value.Unit.isActiveAndEnabled)
			{
				live.Add(value);
			}
		}
		if (live.Count == 0)
		{
			return;
		}
		uint seq = ++_snapshotSeq;
		uint roomEpoch = MpSession.RoomEpoch;
		double senderTime = Time.unscaledTimeAsDouble;
		MpSession.Send(MsgId.AllySnapshot, (NetWriter w) =>
		{
			w.WriteUInt(seq);
			w.WriteUInt(roomEpoch);
			w.WriteDouble(senderTime);
			w.WriteUShort((ushort)live.Count);
			foreach (Owned item in live)
			{
				Vector3 position = item.Unit.transform.position;
				w.WriteInt(item.Id);
				w.WriteVector3(position);
				w.WriteFloat((item.Unit.state != null) ? item.Unit.state.facingAngle : 0f);
				w.WriteByte((byte)((item.Unit.state != null) ? item.Unit.state.CURRENT_STATE : StateMachine.State.Idle));
			}
		}, reliable: false);
		foreach (Owned item2 in live)
		{
			TrackEntry trackEntry = ((item2.Spine != null && item2.Spine.AnimationState != null) ? item2.Spine.AnimationState.GetCurrent(0) : null);
			string name = trackEntry?.Animation?.Name;
			if (!string.IsNullOrEmpty(name) && !(name == item2.LastAnimation))
			{
				item2.LastAnimation = name;
				int id = item2.Id;
				bool loop = trackEntry.Loop;
				MpSession.Send(MsgId.AllyAnim, (NetWriter w) =>
				{
					w.WriteInt(id);
					w.WriteString(name);
					w.WriteBool(loop);
				}, reliable: true);
			}
		}
	}

	private static void OnSpawn(NetReader reader)
	{
		int num = reader.ReadInt();
		string text = reader.ReadString();
		Vector3 vector = reader.ReadVector3();
		float num2 = reader.ReadFloat();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.Connected || PuppetsById.ContainsKey(num))
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		GameObject gameObject = Resolve(text);
		if (gameObject == null)
		{
			if (Unresolved.Add(text))
			{
				MpLog.Info("no local prefab for ally '" + text + "'; " + MpSession.PeerName + "'s summon is not mirrored");
			}
			return;
		}
		try
		{
			Transform parent = ((GenerateRoom.Instance != null) ? GenerateRoom.Instance.transform : null);
			UnitObject prefabUnit = gameObject.GetComponent<UnitObject>();
			Health prefabHealth = gameObject.GetComponent<Health>();
			bool origUsePathing = prefabUnit == null || prefabUnit.UsePathing;
			bool origInvincible = prefabHealth != null && prefabHealth.invincible;
			bool origUntouchable = prefabHealth != null && prefabHealth.untouchable;
			GameObject gameObject2;
			_spawningDepth++;
			try
			{
				gameObject2 = ObjectPool.Spawn(gameObject, parent, vector, Quaternion.identity);
			}
			finally
			{
				_spawningDepth--;
			}
			gameObject2.transform.position = vector;
			if (num2 > 0f)
			{
				gameObject2.transform.localScale = Vector3.one * num2;
			}
			UnitObject component = gameObject2.GetComponent<UnitObject>();
			if (component == null)
			{
				UnitObject[] childUnits = gameObject2.GetComponentsInChildren<UnitObject>(includeInactive: true);
				for (int i = 0; i < childUnits.Length; i++)
				{
					PuppetUnits.Remove(childUnits[i]);
				}
				VisualSync.StopObjectAudioLoops(gameObject2);
				ObjectPool.Recycle(gameObject2);
				return;
			}
			PuppetUnits.Add(component);
			component.StopAllCoroutines();
			component.UsePathing = false;
			EnemySync.DisablePuppetDamageColliders(component);
			Health.Team origTeam = Health.Team.PlayerTeam;
			bool origTeamSaved = false;
			if (component.health != null)
			{
				origTeam = (prefabHealth != null) ? prefabHealth.team : component.health.team;
				origTeamSaved = true;
				if (component.health.team != Health.Team.PlayerTeam)
				{
					Health.AddToTeam(component.health, Health.Team.PlayerTeam);
				}
				component.health.invincible = true;
				component.health.untouchable = true;
			}
			VisualSync.MarkMirrored(gameObject2);
			uint activeEpoch = ((roomEpoch != 0u) ? roomEpoch : MpSession.RoomEpoch);
			SnapshotSmoother smoother = new SnapshotSmoother(snapDistance: SnapDistance, followSharpness: FollowSharpness, maxLeadSeconds: 0.05f, maxSpeed: 20f);
			smoother.ResetForRoom(activeEpoch, new NetVec3(vector.x, vector.y, vector.z));
			PuppetsById[num] = new Puppet
			{
				Id = num,
				RoomEpoch = activeEpoch,
				Unit = component,
				Spine = component.GetComponentInChildren<SkeletonAnimation>(includeInactive: true),
				Smoother = smoother,
				OriginalTeam = origTeam,
				OriginalTeamSaved = origTeamSaved,
				OriginalUsePathing = origUsePathing,
				OriginalInvincible = origInvincible,
				OriginalUntouchable = origUntouchable
			};
			MpLog.Info("mirrored " + MpSession.PeerName + "'s ally '" + text + "'");
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring ally '" + text + "': " + ex.Message);
		}
	}

	private static void OnSnapshot(NetReader reader)
	{
		uint seq = reader.ReadUInt();
		uint roomEpoch = reader.ReadUInt();
		double senderTime = reader.ReadDouble();
		ushort num = reader.ReadUShort();
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		double localNow = Time.unscaledTimeAsDouble;
		for (int i = 0; i < num; i++)
		{
			int key = reader.ReadInt();
			Vector3 vector = reader.ReadVector3();
			float facingAngle = reader.ReadFloat();
			StateMachine.State state = (StateMachine.State)reader.ReadByte();
			if (!PuppetsById.TryGetValue(key, out var value) || value.Unit == null || value.Smoother == null)
			{
				continue;
			}
			int snapsBefore = value.Smoother.SnapCount;
			SnapshotSample sample = new SnapshotSample(seq, roomEpoch, senderTime, new NetVec3(vector.x, vector.y, vector.z), NetVec2.Zero, facingAngle, facingAngle, (byte)state);
			if (!value.Smoother.Apply(sample, localNow))
			{
				continue;
			}
			if (!value.HasTarget || value.Smoother.SnapCount != snapsBefore)
			{
				NetVec3 snapped = value.Smoother.CurrentPosition;
				Vector3 pos = new Vector3(snapped.X, snapped.Y, snapped.Z);
				value.Unit.transform.position = pos;
				if (value.Unit.rb != null)
				{
					value.Unit.rb.position = pos;
				}
			}
			value.HasTarget = true;
			if (value.Unit.state != null)
			{
				value.Unit.state.facingAngle = facingAngle;
				if (value.Unit.state.CURRENT_STATE != state)
				{
					value.Unit.state.CURRENT_STATE = state;
				}
			}
		}
	}

	private static void OnAnim(NetReader reader)
	{
		int key = reader.ReadInt();
		string animationName = reader.ReadString();
		bool loop = reader.ReadBool();
		if (PuppetsById.TryGetValue(key, out var value) && !(value.Spine == null) && value.Spine.AnimationState != null && value.Spine.Skeleton?.Data?.FindAnimation(animationName) != null)
		{
			value.Spine.AnimationState.SetAnimation(0, animationName, loop);
		}
	}

	private static void OnGone(NetReader reader)
	{
		int key = reader.ReadInt();
		if (!PuppetsById.TryGetValue(key, out var value))
		{
			return;
		}
		PuppetsById.Remove(key);
		if (!(value.Unit == null))
		{
			PuppetUnits.Remove(value.Unit);
			VisualSync.StopObjectAudioLoops(value.Unit.gameObject);
			VisualSync.UnmarkMirrored(value.Unit.gameObject);
			bool active = value.Unit.gameObject.activeInHierarchy;
			RestorePuppetState(value, forActiveRecycle: active);
			if (active)
			{
				ObjectPool.Recycle(value.Unit.gameObject);
			}
		}
	}

	private static void LateTick()
	{
		if (PuppetsById.Count == 0)
		{
			return;
		}
		double localNow = Time.unscaledTimeAsDouble;
		float dt = Time.unscaledDeltaTime;
		foreach (Puppet value in PuppetsById.Values)
		{
			if (!(value.Unit == null) && value.HasTarget && value.Smoother != null)
			{
				NetVec3 next = value.Smoother.Step(localNow, dt);
				Vector3 vector = new Vector3(next.X, next.Y, next.Z);
				value.Unit.transform.position = vector;
				if (value.Unit.rb != null)
				{
					value.Unit.rb.position = vector;
				}
			}
		}
	}

	private static GameObject Resolve(string prefabName)
	{
		string norm = EnemyMatchRegistry.NormalizePrefabName(prefabName);
		if (string.IsNullOrEmpty(norm))
		{
			return null;
		}
		if (Prefabs.TryGetValue(norm, out var value) && value != null)
		{
			return value;
		}
		ObjectPool pool = ObjectPool.instance;
		if (pool != null && pool.pooledObjects != null)
		{
			foreach (GameObject key in pool.pooledObjects.Keys)
			{
				if (key != null && key.GetComponent<UnitObject>() != null && EnemyMatchRegistry.NormalizePrefabName(key.name) == norm)
				{
					Prefabs[norm] = key;
					return key;
				}
			}
		}
		UnitObject[] array = Resources.FindObjectsOfTypeAll<UnitObject>();
		GameObject nestedFallback = null;
		foreach (UnitObject unitObject in array)
		{
			if (unitObject == null || unitObject.gameObject.scene.IsValid() || EnemyMatchRegistry.NormalizePrefabName(unitObject.gameObject.name) != norm)
			{
				continue;
			}
			if (unitObject.transform.parent == null)
			{
				Prefabs[norm] = unitObject.gameObject;
				return unitObject.gameObject;
			}
			if (nestedFallback == null)
			{
				nestedFallback = unitObject.gameObject;
			}
		}
		if (nestedFallback != null)
		{
			Prefabs[norm] = nestedFallback;
			return nestedFallback;
		}
		return null;
	}

	private static string Clean(string name) => EnemyMatchRegistry.NormalizePrefabName(name);
}
