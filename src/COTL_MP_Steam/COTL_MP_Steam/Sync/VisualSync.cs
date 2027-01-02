using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using FMOD.Studio;
using HarmonyLib;
using MMRoomGeneration;
using Spine;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class VisualSync
{
	private sealed class SentMotion
	{
		public Vector3 Position;

		public float Angle;

		public float Speed;

		public float Multiplier;

		public float Acceleration;

		public float Deceleration;

		public float AngleIncrement;

		public float At;

		public Vector3 SeenPosition;

		public float SeenAt;
	}

	private static readonly HashSet<GameObject> Mirrored = new HashSet<GameObject>();

	private static readonly MirroredEffectPool MirrorPool = new MirroredEffectPool();

	private static readonly Dictionary<int, GameObject> Clones = new Dictionary<int, GameObject>();

	private static readonly Dictionary<Projectile, int> HostIds = new Dictionary<Projectile, int>();

	private static readonly Dictionary<(Type, string), GameObject> PrefabCache = new Dictionary<(Type, string), GameObject>();
	private static readonly Dictionary<Type, float> NextPrefabScan = new Dictionary<Type, float>();
	private static uint _prefabEpoch;

	private static readonly HashSet<string> Unresolved = new HashSet<string>();

	private static int _nextProjectileId;

	internal static bool Replaying;

	private static TrackEntry _lastTrack;

	private const float MoveCheckInterval = 0.1f;

	private const float AngleEpsilon = 1f;

	private const float ValueEpsilon = 0.05f;

	private const float DriftEpsilon = 0.3f;

	private const float SnapError = 0.5f;

	private const int MovesPerMessage = 30;

	private const float CarriedEpsilon = 0.5f;

	private static readonly Dictionary<Projectile, SentMotion> SentMotions = new Dictionary<Projectile, SentMotion>();

	private static readonly List<KeyValuePair<Projectile, int>> MovesDue = new List<KeyValuePair<Projectile, int>>();

	private static float _nextMoveCheck;

	private static readonly Dictionary<string, int> EnemyPrefabOwners = new Dictionary<string, int>();

	private static readonly HashSet<string> ForeignPrefabs = new HashSet<string>();

	private static uint _projMoveSeq;

	private static uint _lastProjMoveSeq;

	private static uint _lastProjMoveEpoch;

	public static void Register()
	{
		MpSession.Register(MsgId.CurseCast, (RemotePeer peer, NetReader reader) => OnCurseCast(peer, reader));
		MpSession.Register(MsgId.Swipe, OnSwipe);
		MpSession.Register(MsgId.PlayerTrack, (RemotePeer peer, NetReader reader) => OnPlayerTrack(peer, reader));
		MpSession.Register(MsgId.PlayerTrackRelayed, OnTrackRelayed);
		MpSession.Register(MsgId.ProjectileSpawn, OnProjectileSpawn);
		MpSession.Register(MsgId.ProjectileGone, OnProjectileGone);
		MpSession.Register(MsgId.ProjectileMove, OnProjectileMove);
		MpSession.OnTick += ShareProjectileMoves;
		MpSession.OnStopped += () =>
		{
			foreach (GameObject mirrored in Mirrored.ToList())
			{
				if (mirrored != null)
				{
					ReleaseMirroredObject(mirrored);
				}
			}
			Mirrored.Clear();
			MirrorPool.Reset();
			Clones.Clear();
			HostIds.Clear();
			SentMotions.Clear();
			PrefabCache.Clear();
			NextPrefabScan.Clear();
			Unresolved.Clear();
			EnemyPrefabOwners.Clear();
			ForeignPrefabs.Clear();
			_projMoveSeq = 0u;
			_lastProjMoveSeq = 0u;
			_lastProjMoveEpoch = 0u;
		};
	}

	internal static void SafeStopLoop(EventInstance instance)
	{
		if (AudioManager.Instance != null && instance.isValid())
		{
			AudioManager.Instance.StopLoop(instance);
		}
	}

	internal static void SafePlayOneShot(string soundPath, GameObject target)
	{
		if (AudioManager.Instance != null && target != null && target.activeInHierarchy && !string.IsNullOrWhiteSpace(soundPath))
		{
			AudioManager.Instance.PlayOneShot(soundPath.Trim(), target);
		}
	}

	internal static void SafePlayOneShot(string soundPath, Vector3 position)
	{
		if (AudioManager.Instance != null && !string.IsNullOrWhiteSpace(soundPath))
		{
			AudioManager.Instance.PlayOneShot(soundPath.Trim(), position);
		}
	}

	internal static void StopObjectAudioLoops(GameObject target)
	{
		if (target == null || AudioManager.Instance == null)
		{
			return;
		}
		Projectile[] projectiles = target.GetComponentsInChildren<Projectile>(includeInactive: true);
		for (int i = 0; i < projectiles.Length; i++)
		{
			if (projectiles[i] != null)
			{
				SafeStopLoop(projectiles[i].LoopedSound);
			}
		}
		Vortex[] vortices = target.GetComponentsInChildren<Vortex>(includeInactive: true);
		for (int i = 0; i < vortices.Length; i++)
		{
			if (vortices[i] != null)
			{
				SafeStopLoop(vortices[i].LoopInstance);
			}
		}
		Tentacle[] tentacles = target.GetComponentsInChildren<Tentacle>(includeInactive: true);
		for (int i = 0; i < tentacles.Length; i++)
		{
			if (tentacles[i] != null)
			{
				SafeStopLoop(tentacles[i].loop);
			}
		}
		Health[] healths = target.GetComponentsInChildren<Health>(includeInactive: true);
		for (int i = 0; i < healths.Length; i++)
		{
			Health h = healths[i];
			if (h != null)
			{
				SafeStopLoop(h.FreezeLoopInstance);
				SafeStopLoop(h.PoisonLoopInstance);
				SafeStopLoop(h.CharmLoopInstance);
				SafeStopLoop(h.IceLoopInstance);
				SafeStopLoop(h.ElectrifiedLoopInstance);
				SafeStopLoop(h.BurnLoopInstance);
			}
		}
	}

	private static bool IsRemotePlayerObject(GameObject obj)
	{
		if (obj == null || !MpSession.Connected)
		{
			return false;
		}
		PlayerFarming pf = obj.GetComponent<PlayerFarming>() ?? obj.GetComponentInParent<PlayerFarming>();
		return pf != null && Slots.IsRemote(pf);
	}

	private static bool IsRemoteOwnedEffect(Component effect)
	{
		if (effect == null || !MpSession.Connected)
		{
			return false;
		}
		if (effect is Projectile projectile)
		{
			if (projectile.Owner != null && IsRemotePlayerObject(projectile.Owner.gameObject))
			{
				return true;
			}
			return IsRemotePlayerObject(projectile.GetOwner());
		}
		if (effect is Tentacle tentacle)
		{
			return IsRemotePlayerObject(tentacle.GetOwner());
		}
		if (effect is MortarBomb mortarBomb)
		{
			return IsRemotePlayerObject(mortarBomb.GetOwner());
		}
		if (effect is MegaSlash megaSlash)
		{
			return IsRemotePlayerObject(megaSlash.GetOwner());
		}
		if (effect is BlastPush blastPush)
		{
			return IsRemotePlayerObject(blastPush.GetOwner());
		}
		if (effect is BarrierAbility barrier)
		{
			return IsRemotePlayerObject(barrier.GetOwner());
		}
		return false;
	}

	private static void CaptureProjectileFlagsIfNeeded(Projectile projectile)
	{
		if (projectile == null)
		{
			return;
		}
		int key = projectile.gameObject.GetInstanceID();
		MirrorPool.SaveOriginalFlagsIfNeeded(key, new ProjectilePoolSnapshot(
			projectile.IsProjectilesParent,
			projectile.Explosive,
			projectile.canParry,
			projectile.CanKnockBack,
			projectile.homeInOnTarget,
			projectile.temporaryHomeInOnTarget,
			projectile.angleNoiseAmplitude));
	}

	private static void ApplyMirroredEffect(Component effect)
	{
		if (effect == null)
		{
			return;
		}
		GameObject go = effect.gameObject;
		bool newlyMarked = Mirrored.Add(go);
		MirrorPool.Mark(go.GetInstanceID());
		MirroredEffectLease.Attach(go);
		if (effect is Projectile projectile)
		{
			CaptureProjectileFlagsIfNeeded(projectile);
			projectile.IsProjectilesParent = true;
			projectile.Explosive = false;
			projectile.canParry = false;
			projectile.CanKnockBack = false;
		}
		if (newlyMarked)
		{
			Diagnostics.Count("curse-effect-marked");
		}
	}

	internal static void ReleaseMirroredObject(GameObject target)
	{
		if (target == null)
		{
			return;
		}
		Mirrored.Remove(target);
		MirroredEffectLease.ClearActive(target);
		if (MirrorPool.TryRelease(target.GetInstanceID(), out ProjectilePoolSnapshot saved, out bool hasSaved) && hasSaved)
		{
			Projectile projectile = target.GetComponent<Projectile>();
			if (projectile != null)
			{
				projectile.IsProjectilesParent = saved.IsProjectilesParent;
				projectile.Explosive = saved.Explosive;
				projectile.canParry = saved.CanParry;
				projectile.CanKnockBack = saved.CanKnockBack;
				projectile.homeInOnTarget = saved.HomeInOnTarget;
				projectile.temporaryHomeInOnTarget = saved.TemporaryHomeInOnTarget;
				projectile.angleNoiseAmplitude = saved.AngleNoiseAmplitude;
			}
		}
	}

	public static void MarkIfMirroring(Component effect)
	{
		if (effect == null)
		{
			return;
		}
		if (MirrorPool.ShouldMarkOnAppear(IsRemoteOwnedEffect(effect)))
		{
			ApplyMirroredEffect(effect);
			return;
		}
		// Defensive reuse guard: if a pooled projectile was reactivated for a real owner
		// without passing through OnDisable, clear any stale mirrored state immediately.
		if (effect is Projectile && (Mirrored.Contains(effect.gameObject) || MirrorPool.IsMarked(effect.gameObject.GetInstanceID())))
		{
			ReleaseMirroredObject(effect.gameObject);
		}
	}

	public static void MarkMirrored(GameObject target)
	{
		if (target != null)
		{
			Mirrored.Add(target);
			MirrorPool.Mark(target.GetInstanceID());
		}
	}

	internal static void Silence(GameObject clone)
	{
		Collider2D[] componentsInChildren = clone.GetComponentsInChildren<Collider2D>(includeInactive: true);
		for (int i = 0; i < componentsInChildren.Length; i++)
		{
			componentsInChildren[i].enabled = false;
		}
		Rigidbody2D[] componentsInChildren2 = clone.GetComponentsInChildren<Rigidbody2D>(includeInactive: true);
		for (int i = 0; i < componentsInChildren2.Length; i++)
		{
			componentsInChildren2[i].simulated = false;
		}
	}

	public static void UnmarkMirrored(GameObject target)
	{
		if (target != null)
		{
			ReleaseMirroredObject(target);
		}
	}

	public static bool IsMirrored(GameObject attacker)
	{
		if (attacker == null)
		{
			return false;
		}
		if (Mirrored.Count > 0)
		{
			Transform transform = attacker.transform;
			int num = 0;
			while (num < 4 && transform != null)
			{
				if (Mirrored.Contains(transform.gameObject))
				{
					return true;
				}
				num++;
				transform = transform.parent;
			}
		}
		if (MpSession.Connected)
		{
			Projectile projectile = attacker.GetComponent<Projectile>();
			if (projectile != null && IsRemoteOwnedEffect(projectile))
			{
				ApplyMirroredEffect(projectile);
				return true;
			}
		}
		return false;
	}

	public static void LocalCast(PlayerSpells spells, EquipmentType curseType, bool smallScale)
	{
		if (!((Replaying || !MpSession.Connected || spells == null || spells.playerFarming != Slots.Local) | smallScale))
		{
			float angle = spells.AimAngle;
			Vector3 position = spells.transform.position;
			Vector3 aimOffset = spells.targetPosition;
			MpSession.Send(MsgId.CurseCast, (NetWriter w) =>
			{
				w.WriteInt((int)curseType);
				w.WriteFloat(angle);
				w.WriteVector3(position);
				w.WriteVector3(aimOffset);
			}, reliable: true);
		}
	}

	private static void OnCurseCast(RemotePeer peer, NetReader reader)
	{
		EquipmentType curseType = (EquipmentType)reader.ReadInt();
		float angle = reader.ReadFloat();
		reader.ReadVector3();
		Vector3 targetPosition = reader.ReadVector3();
		PlayerFarming remote = (peer != null && peer.Slot > 0) ? ResolveRemoteCharacter(peer.Slot) : Slots.Remote;
		if (remote == null || remote.playerSpells == null)
		{
			return;
		}
		bool previousReplaying = Replaying;
		Replaying = true;
		MirrorPool.EnterMirrorScope();
		try
		{
			remote.playerSpells.targetPosition = targetPosition;
			MirrorCast(remote, curseType, angle);
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring a curse: " + ex);
		}
		finally
		{
			MirrorPool.ExitMirrorScope();
			Replaying = previousReplaying;
		}
	}

	public static void EffectAppeared(Component effect)
	{
		if (effect != null && MirrorPool.ShouldMarkOnAppear(IsRemoteOwnedEffect(effect)))
		{
			ApplyMirroredEffect(effect);
		}
	}

	private static void MirrorCast(PlayerFarming remote, EquipmentType curseType, float angle)
	{
		PlayerSpells playerSpells = remote.playerSpells;
		CurseData curseData = EquipmentManager.GetCurseData(curseType);
		if (curseData == null)
		{
			MpLog.Info($"no curse data for {curseType}; not mirrored");
			return;
		}
		GameObject gameObject = remote.gameObject;
		playerSpells.AimTarget = null;
		playerSpells.AimAngle = angle;
		SafePlayOneShot(curseData.PerformActionSound, remote.transform.position);
		bool canUseKeyboard = remote.canUseKeyboard;
		remote.canUseKeyboard = false;
		try
		{
			switch (curseData.PrimaryEquipmentType)
			{
			case EquipmentType.Tentacles:
				playerSpells.Spell_Tentacle(0f, smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.EnemyBlast:
				playerSpells.Spell_EnemyBlast(smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.ProjectileAOE:
				playerSpells.Spell_ProjectileAOE(smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.MegaSlash:
				playerSpells.Spell_MegaSlash(smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.Fireball:
				playerSpells.Spell_Fireball(curseType, 0f, knockback: true, smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.Teleport:
				playerSpells.Spell_Teleport(curseType, smallScale: false, gameObject, 0f);
				break;
			case EquipmentType.Barrier:
				playerSpells.Spell_Barrier(curseType, smallScale: false, gameObject, 0f, angle);
				break;
			default:
				MpLog.Info($"curse kind {curseData.PrimaryEquipmentType} has no mirror");
				return;
			}
		}
		finally
		{
			remote.canUseKeyboard = canUseKeyboard;
		}
		PlayerPuppet.ForceState(remote, StateMachine.State.Casting);
		if (remote.simpleSpineAnimator != null && !string.IsNullOrEmpty(curseData.PerformActionAnimation))
		{
			remote.simpleSpineAnimator.ChangeStateAnimation(StateMachine.State.Casting, curseData.PerformActionAnimation);
		}
	}

	public static void LocalSwipe(PlayerWeapon weapon)
	{
		if (MpSession.Connected && weapon != null && Slots.IsRemote(weapon.playerFarming))
		{
			Diagnostics.Count("puppet-swing-real");
		}
		if (!Replaying && MpSession.Connected && !(weapon == null) && !(weapon.playerFarming != Slots.Local))
		{
			PlayerFarming playerFarming = weapon.playerFarming;
			int combo = weapon.CurrentCombo;
			float angle = ((playerFarming.state != null) ? playerFarming.state.facingAngle : 0f);
			MpSession.Send(MsgId.Swipe, (NetWriter w) =>
			{
				w.WriteInt(combo);
				w.WriteFloat(angle);
			}, reliable: true);
		}
	}

	private static void OnSwipe(NetReader reader)
	{
		int value = reader.ReadInt();
		float num = reader.ReadFloat();
		PlayerFarming remote = Slots.Remote;
		if (remote == null)
		{
			return;
		}
		try
		{
			PlayerWeapon.EquippedWeaponsInfo currentWeaponInfo = remote.CurrentWeaponInfo;
			List<PlayerWeapon.WeaponCombos> list = currentWeaponInfo?.WeaponData?.Combos;
			if (list == null || list.Count == 0)
			{
				return;
			}
			PlayerWeapon.WeaponCombos weaponCombos = list[Mathf.Clamp(value, 0, list.Count - 1)];
			SafePlayOneShot("event:/player/attack", remote.gameObject);
			SafePlayOneShot(currentWeaponInfo.WeaponData.PerformActionSound, remote.gameObject);
			if (weaponCombos.SwipeObject == null)
			{
				return;
			}
			Swipe component = UnityEngine.Object.Instantiate(weaponCombos.SwipeObject, remote.transform, worldPositionStays: true).GetComponent<Swipe>();
			if (!(component == null))
			{
				Mirrored.Add(component.gameObject);
				if (component.damageCollider != null)
				{
					component.damageCollider.enabled = false;
				}
				Vector3 position = remote.transform.position + new Vector3(Mathf.Cos(num * (MathF.PI / 180f)), Mathf.Sin(num * (MathF.PI / 180f)), 0f) * 0.5f;
				component.Init(position, num, (!(remote.health != null)) ? Health.Team.PlayerTeam : remote.health.team, remote.health, null, weaponCombos.RangeRadius, 0f);
				if (component.damageCollider != null)
				{
					component.damageCollider.enabled = false;
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring a swipe: " + ex.Message);
		}
	}

	public static void ShareLocalTrack(PlayerFarming local)
	{
		if (!MpSession.Connected || local == null || local.Spine == null || local.Spine.AnimationState == null)
		{
			return;
		}
		TrackEntry current = local.Spine.AnimationState.GetCurrent(0);
		string name = current?.Animation?.Name;
		if (!string.IsNullOrEmpty(name) && current != _lastTrack)
		{
			_lastTrack = current;
			bool loop = current.Loop;
			byte state = (byte)((local.state != null) ? local.state.CURRENT_STATE : StateMachine.State.Idle);
			byte senderSlot = (byte)(MpSession.IsClient ? MpSession.LocalSlot : 0);
			MpSession.Send(MsgId.PlayerTrack, (NetWriter w) =>
			{
				w.WriteByte(senderSlot);
				w.WriteString(name);
				w.WriteBool(loop);
				w.WriteByte(state);
			}, reliable: true);
		}
	}

	private static void OnPlayerTrack(RemotePeer peer, NetReader reader)
	{
		byte senderSlot = reader.ReadByte();
		string text = reader.ReadString();
		bool flag = reader.ReadBool();
		StateMachine.State state = (StateMachine.State)reader.ReadByte();
		if (MpSession.IsHost && senderSlot != 0)
		{
			// Fan a guest's animation track out to the other guests.
			MpSession.SendExcept(peer, MsgId.PlayerTrackRelayed, (NetWriter w) =>
			{
				w.WriteByte(senderSlot);
				w.WriteString(text);
				w.WriteBool(flag);
				w.WriteByte((byte)state);
			}, reliable: true);
		}
		PlayerFarming remote = ResolveRemoteCharacter(senderSlot);
		if (remote == null || remote.Spine == null || remote.Spine.AnimationState == null || remote.state == null)
		{
			return;
		}
		ApplyTrack(remote, text, flag, state);
	}

	private static PlayerFarming ResolveRemoteCharacter(byte senderSlot)
	{
		int localIndex = PartySync.Layout.LocalIndexFor(senderSlot);
		if (localIndex < 0 || PlayerFarming.players == null || localIndex >= PlayerFarming.players.Count)
		{
			return Slots.Remote;
		}
		PlayerFarming candidate = PlayerFarming.players[localIndex];
		if (candidate == null || candidate == Slots.Local)
		{
			return Slots.Remote;
		}
		return candidate;
	}

	private static void OnTrackRelayed(NetReader reader)
	{
		byte fromSlot = reader.ReadByte();
		string text = reader.ReadString();
		bool flag = reader.ReadBool();
		StateMachine.State state = (StateMachine.State)reader.ReadByte();
		if (!MpSession.IsClient || fromSlot == 0)
		{
			return;
		}
		PlayerFarming remote = ResolveRemoteCharacter(fromSlot);
		if (remote == null || remote.Spine == null || remote.Spine.AnimationState == null || remote.state == null)
		{
			return;
		}
		ApplyTrack(remote, text, flag, state);
	}

	private static void ApplyTrack(PlayerFarming remote, string text, bool flag, StateMachine.State state)
	{
		switch (state)
		{
		case StateMachine.State.Idle:
		case StateMachine.State.Moving:
		case StateMachine.State.Dodging:
			return;
		}
		if (remote.state.CURRENT_STATE != state)
		{
			PlayerPuppet.ForceState(remote, state);
		}
		if (remote.Spine.Skeleton?.Data?.FindAnimation(text) != null)
		{
			TrackEntry current = remote.Spine.AnimationState.GetCurrent(0);
			if (!(current?.Animation?.Name == text) || current.Loop != flag)
			{
				remote.Spine.AnimationState.SetAnimation(0, text, flag);
				PlayEmoteSound(remote, text);
			}
		}
	}

	public static void PlayEmoteSound(PlayerFarming remote, string animation)
	{
		if (!(AudioManager.Instance == null) && !(remote == null) && !string.IsNullOrEmpty(animation))
		{
			string text = null;
			if (animation.EndsWith("yeehaw-bleat"))
			{
				text = "event:/player/yeehaa";
			}
			else if (animation.Contains("bleat"))
			{
				text = (remote.isLamb ? "event:/player/speak_to_follower_noBookPage" : "event:/player/goat_player/goat_bleat");
			}
			if (text != null)
			{
				SafePlayOneShot(text, remote.gameObject);
			}
		}
	}

	public static void HostProjectileTick(Projectile projectile)
	{
		if (MpSession.IsHost && MpSession.Connected && !(projectile == null) && !HostIds.ContainsKey(projectile) && !Mirrored.Contains(projectile.gameObject) && !projectile.IsProjectilesParent && projectile.team == Health.Team.Team2)
		{
			int id = ++_nextProjectileId;
			HostIds[projectile] = id;
			string prefabName = CleanName(projectile.gameObject.name);
			int shooterId = 0;
			if (projectile.Owner != null)
			{
				EnemySync.TryGetId(projectile.Owner.gameObject, out shooterId);
			}
			Vector3 position = projectile.transform.position;
			float angle = projectile.Angle;
			float speed = projectile.Speed;
			float lifeTime = projectile.LifeTime;
			float scale = projectile.transform.localScale.x;
			uint roomEpoch = MpSession.RoomEpoch;
			MpSession.Send(MsgId.ProjectileSpawn, (NetWriter w) =>
			{
				w.WriteInt(id);
				w.WriteString(prefabName);
				w.WriteInt(shooterId);
				w.WriteVector3(position);
				w.WriteFloat(angle);
				w.WriteFloat(speed);
				w.WriteFloat(lifeTime);
				w.WriteFloat(scale);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
			SentMotions[projectile] = Record(projectile, new SentMotion());
		}
	}

	private static SentMotion Record(Projectile projectile, SentMotion motion)
	{
		motion.Position = projectile.transform.position;
		motion.Angle = projectile.Angle;
		motion.Speed = projectile.Speed;
		motion.Multiplier = projectile.SpeedMultiplier;
		motion.Acceleration = projectile.Acceleration;
		motion.Deceleration = projectile.Deceleration;
		motion.AngleIncrement = projectile.AngleIncrement;
		motion.At = Time.time;
		motion.SeenPosition = motion.Position;
		motion.SeenAt = motion.At;
		return motion;
	}

	private static void RecordCarried(Projectile projectile, SentMotion motion, Vector3 velocity)
	{
		Record(projectile, motion);
		motion.Angle = Mathf.Atan2(velocity.y, velocity.x) * 57.29578f;
		motion.Speed = new Vector2(velocity.x, velocity.y).magnitude;
		motion.Multiplier = 1f;
		motion.Acceleration = 0f;
		motion.Deceleration = 0f;
		motion.AngleIncrement = 0f;
	}

	private static bool Carried(Projectile projectile, SentMotion sent, out Vector3 velocity)
	{
		velocity = Vector3.zero;
		Transform parent = projectile.transform.parent;
		if (parent == null || parent.GetComponentInParent<Projectile>() == null)
		{
			return false;
		}
		float num = Time.time - sent.SeenAt;
		if (num <= 0f)
		{
			return false;
		}
		velocity = (projectile.transform.position - sent.SeenPosition) / num;
		velocity.z = 0f;
		Vector3 vector = Heading(projectile.Angle, projectile.Speed * projectile.SpeedMultiplier);
		return (velocity - vector).sqrMagnitude > 0.25f;
	}

	private static bool CarriedOffCourse(Vector3 velocity, SentMotion sent, Vector3 position)
	{
		float current = Mathf.Atan2(velocity.y, velocity.x) * 57.29578f;
		float magnitude = new Vector2(velocity.x, velocity.y).magnitude;
		if (magnitude > 0.05f && Mathf.Abs(Mathf.DeltaAngle(current, sent.Angle)) > 1f)
		{
			return true;
		}
		if (Differs(magnitude, sent.Speed))
		{
			return true;
		}
		Vector3 vector = sent.Position + Heading(sent.Angle, sent.Speed * sent.Multiplier * (Time.time - sent.At));
		return (position - vector).sqrMagnitude > 0.09f;
	}

	private static Vector3 Heading(float angle, float distance)
	{
		float f = angle * (MathF.PI / 180f);
		return new Vector3(Mathf.Cos(f), Mathf.Sin(f), 0f) * distance;
	}

	private static bool Differs(float a, float b)
	{
		return Mathf.Abs(a - b) > 0.05f;
	}

	private static bool MovedOffCourse(Projectile projectile, SentMotion sent)
	{
		if (Mathf.Abs(Mathf.DeltaAngle(projectile.Angle, sent.Angle)) > 1f)
		{
			return true;
		}
		if (Differs(projectile.Speed, sent.Speed) || Differs(projectile.SpeedMultiplier, sent.Multiplier))
		{
			return true;
		}
		if (Differs(projectile.Acceleration, sent.Acceleration) || Differs(projectile.Deceleration, sent.Deceleration))
		{
			return true;
		}
		if (Differs(projectile.AngleIncrement, sent.AngleIncrement))
		{
			return true;
		}
		Vector3 vector = sent.Position + Heading(sent.Angle, sent.Speed * sent.Multiplier * (Time.time - sent.At));
		return (projectile.transform.position - vector).sqrMagnitude > 0.09f;
	}

	private static void ShareProjectileMoves()
	{
		if (!MpSession.IsHost || !MpSession.Connected || HostIds.Count == 0 || Time.unscaledTime < _nextMoveCheck)
		{
			return;
		}
		_nextMoveCheck = Time.unscaledTime + 0.1f;
		MovesDue.Clear();
		foreach (KeyValuePair<Projectile, int> hostId in HostIds)
		{
			Projectile key = hostId.Key;
			if (key == null || !key.gameObject.activeInHierarchy || !SentMotions.TryGetValue(key, out var value))
			{
				continue;
			}
			Vector3 position = key.transform.position;
			if (Carried(key, value, out var velocity))
			{
				bool flag = CarriedOffCourse(velocity, value, position);
				value.SeenPosition = position;
				value.SeenAt = Time.time;
				if (flag)
				{
					RecordCarried(key, value, velocity);
					Diagnostics.Count("projmove-carried");
					MovesDue.Add(hostId);
				}
			}
			else
			{
				value.SeenPosition = position;
				value.SeenAt = Time.time;
				if (MovedOffCourse(key, value))
				{
					Record(key, value);
					MovesDue.Add(hostId);
				}
			}
		}
		for (int i = 0; i < MovesDue.Count; i += 30)
		{
			int first = i;
			int count = Mathf.Min(30, MovesDue.Count - first);
			uint seq = ++_projMoveSeq;
			uint roomEpoch = MpSession.RoomEpoch;
			Diagnostics.Count("projmove-sent", count);
			MpSession.Send(MsgId.ProjectileMove, (NetWriter w) =>
			{
				w.WriteUInt(seq);
				w.WriteUInt(roomEpoch);
				w.WriteUShort((ushort)count);
				for (int j = first; j < first + count; j++)
				{
					SentMotion sentMotion = SentMotions[MovesDue[j].Key];
					w.WriteInt(MovesDue[j].Value);
					w.WriteVector3(sentMotion.Position);
					w.WriteFloat(sentMotion.Angle);
					w.WriteFloat(sentMotion.Speed);
					w.WriteFloat(sentMotion.Multiplier);
					w.WriteFloat(sentMotion.Acceleration);
					w.WriteFloat(sentMotion.Deceleration);
					w.WriteFloat(sentMotion.AngleIncrement);
				}
			}, reliable: false);
		}
	}

	private static void OnProjectileMove(NetReader reader)
	{
		uint seq = reader.ReadUInt();
		uint roomEpoch = reader.ReadUInt();
		ushort num = reader.ReadUShort();
		if (!MpSession.IsClient)
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		if (_lastProjMoveEpoch != roomEpoch)
		{
			_lastProjMoveEpoch = roomEpoch;
			_lastProjMoveSeq = 0u;
		}
		if (_lastProjMoveSeq != 0u && !SnapshotSmoother.IsNewerSeq(seq, _lastProjMoveSeq))
		{
			return;
		}
		_lastProjMoveSeq = seq;
		float num2 = (float)Mathf.Max(0, MpSession.RoundTripMs) * 0.0005f;
		for (int i = 0; i < num; i++)
		{
			int key = reader.ReadInt();
			Vector3 vector = reader.ReadVector3();
			float angle = reader.ReadFloat();
			float num3 = reader.ReadFloat();
			float num4 = reader.ReadFloat();
			float acceleration = reader.ReadFloat();
			float deceleration = reader.ReadFloat();
			float angleIncrement = reader.ReadFloat();
			if (!Clones.TryGetValue(key, out var value) || value == null || !value.activeInHierarchy)
			{
				continue;
			}
			Projectile component = value.GetComponent<Projectile>();
			if (!(component == null))
			{
				component.Angle = angle;
				component.Speed = num3;
				component.SpeedMultiplier = num4;
				component.Acceleration = acceleration;
				component.Deceleration = deceleration;
				component.AngleIncrement = angleIncrement;
				Diagnostics.Count("projmove-shown");
				Vector3 vector2 = vector + Heading(angle, num3 * num4 * num2);
				if (!((value.transform.position - vector2).sqrMagnitude <= 0.25f))
				{
					value.transform.position = vector2;
					Diagnostics.Count("projmove-snapped");
				}
			}
		}
	}

	public static void ProjectileDisabled(Projectile projectile)
	{
		if (projectile == null)
		{
			return;
		}
		SafeStopLoop(projectile.LoopedSound);
		ReleaseMirroredObject(projectile.gameObject);
		if (MpSession.IsHost && HostIds.TryGetValue(projectile, out var id))
		{
			HostIds.Remove(projectile);
			SentMotions.Remove(projectile);
			if (MpSession.Connected)
			{
				MpSession.Send(MsgId.ProjectileGone, (NetWriter w) =>
				{
					w.WriteInt(id);
				}, reliable: true);
			}
		}
		else if (MpSession.IsClient)
		{
			foreach (int item in (from pair in Clones
				where pair.Value == projectile.gameObject
				select pair.Key).ToList())
			{
				Clones.Remove(item);
			}
		}
	}

	private static void OnProjectileSpawn(NetReader reader)
	{
		int key = reader.ReadInt();
		string text = reader.ReadString();
		int shooterId = reader.ReadInt();
		Vector3 position = reader.ReadVector3();
		float angle = reader.ReadFloat();
		float speed = reader.ReadFloat();
		float lifeTime = reader.ReadFloat();
		float num = reader.ReadFloat();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient)
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		GameObject gameObject = ResolvePrefab(text, shooterId, typeof(Projectile));
		if (gameObject == null)
		{
			if (Unresolved.Add(text))
			{
				MpLog.Info("no local prefab for projectile '" + text + "'; not mirrored");
			}
			return;
		}
		try
		{
			Transform parent = ((GenerateRoom.Instance != null) ? GenerateRoom.Instance.transform : null);
			GameObject gameObject2;
			MirrorPool.EnterMirrorScope();
			try
			{
				gameObject2 = ObjectPool.Spawn(gameObject, parent);
			}
			finally
			{
				MirrorPool.ExitMirrorScope();
			}
			Projectile component = gameObject2.GetComponent<Projectile>();
			if (component == null)
			{
				ReleaseMirroredObject(gameObject2);
				ObjectPool.Recycle(gameObject2);
				return;
			}
			CaptureProjectileFlagsIfNeeded(component);
			gameObject2.transform.position = position;
			gameObject2.transform.localScale = Vector3.one * ((num > 0f) ? num : 1f);
			component.Angle = angle;
			component.Speed = speed;
			component.LifeTime = lifeTime;
			component.team = Health.Team.Team2;
			component.Owner = null;
			component.Explosive = false;
			component.canParry = false;
			component.CanKnockBack = false;
			component.IsProjectilesParent = true;
			component.homeInOnTarget = false;
			component.temporaryHomeInOnTarget = false;
			component.angleNoiseAmplitude = 0f;
			Mirrored.Add(gameObject2);
			MirrorPool.Mark(gameObject2.GetInstanceID());
			MirroredEffectLease.Attach(gameObject2);
			Clones[key] = gameObject2;
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring projectile '" + text + "': " + ex.Message);
		}
	}

	private static void OnProjectileGone(NetReader reader)
	{
		int key = reader.ReadInt();
		if (Clones.TryGetValue(key, out var value))
		{
			Clones.Remove(key);
			if (value != null)
			{
				StopObjectAudioLoops(value);
				ReleaseMirroredObject(value);
				if (value.activeInHierarchy)
				{
					ObjectPool.Recycle(value);
				}
			}
		}
	}

	internal static GameObject ResolvePrefab(string prefabName, int shooterId, Type componentType)
	{
		if (string.IsNullOrEmpty(prefabName) || componentType == null) return null;
		if (_prefabEpoch != MpSession.RoomEpoch)
		{
			_prefabEpoch = MpSession.RoomEpoch;
			NextPrefabScan.Clear();
		}
		var key = (componentType, prefabName);
		if (PrefabCache.TryGetValue(key, out var cached) && cached != null) return cached;

		// A shooter often has the exact asset. Never reflect over every script
		// in the scene on the networking thread for a missing projectile.
		if (shooterId != 0 && EnemySync.TryGetUnit(shooterId, out var unit) && unit != null)
		{
			MonoBehaviour[] behaviours = unit.GetComponentsInChildren<MonoBehaviour>(includeInactive: true);
			for (int i = 0; i < behaviours.Length; i++)
			{
				if (behaviours[i] == null) continue;
				GameObject owned = FindPrefabField(behaviours[i], prefabName);
				if (owned != null && owned.GetComponent(componentType) != null)
					return PrefabCache[key] = owned;
			}
		}
		if (NextPrefabScan.TryGetValue(componentType, out float next) && Time.unscaledTime < next)
			return null;
		NextPrefabScan[componentType] = Time.unscaledTime + 0.5f;
		ObjectPool pool = ObjectPool.instance;
		if (pool != null && pool.pooledObjects != null)
		{
			foreach (GameObject go in pool.pooledObjects.Keys)
			{
				if (go != null && go.GetComponent(componentType) != null)
					PrefabCache[(componentType, CleanName(go.name))] = go;
			}
		}
		GameObject nestedFallback = null;
		foreach (var obj in Resources.FindObjectsOfTypeAll(componentType))
		{
			if (!(obj is Component component) || component == null) continue;
			GameObject candidate = component.gameObject;
			if (candidate == null || candidate.scene.IsValid()) continue;
			string clean = CleanName(candidate.name);
			if (candidate.transform.parent == null)
			{
				PrefabCache[(componentType, clean)] = candidate;
			}
			else if (nestedFallback == null && clean == prefabName)
			{
				nestedFallback = candidate;
			}
		}
		if (PrefabCache.TryGetValue(key, out cached) && cached != null) return cached;
		if (nestedFallback != null) return PrefabCache[key] = nestedFallback;
		return null;
	}

	internal static GameObject FindPrefabField(Component owner, string prefabName)
	{
		if (owner == null) return null;
		Type type = owner.GetType();
		while (type != null && type != typeof(MonoBehaviour))
		{
			FieldInfo[] fields = type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			foreach (FieldInfo fieldInfo in fields)
			{
				object value;
				try
				{
					value = fieldInfo.GetValue(owner);
				}
				catch (Exception)
				{
					continue;
				}
				GameObject gameObject = MatchPrefab(value, prefabName);
				if (gameObject != null)
				{
					return gameObject;
				}
				if (!(value is IEnumerable<object> enumerable))
				{
					continue;
				}
				try
				{
					foreach (object item in enumerable)
					{
						gameObject = MatchPrefab(item, prefabName);
						if (gameObject != null)
						{
							return gameObject;
						}
					}
				}
				catch (Exception)
				{
				}
			}
			type = type.BaseType;
		}
		return null;
	}

	private static GameObject MatchPrefab(object value, string prefabName)
	{
		// Unity's destroyed components compare equal to null, but ?. uses CLR null.
		GameObject gameObject = value as GameObject;
		if (value is Component component && component != null)
		{
			try
			{
				gameObject = component.gameObject;
			}
			catch (Exception)
			{
				return null;
			}
		}
		if (gameObject == null || gameObject.scene.IsValid())
		{
			return null;
		}
		string clean = CleanName(gameObject.name);
		if (clean != prefabName && clean != CleanName(prefabName))
		{
			return null;
		}
		return gameObject;
	}

	public static bool EnemyOwnsPrefab(string prefabName, out int ownerId)
	{
		ownerId = 0;
		if (EnemyPrefabOwners.TryGetValue(prefabName, out ownerId))
		{
			return true;
		}
		if (ForeignPrefabs.Contains(prefabName))
		{
			return false;
		}
		UnitObject[] array = UnityEngine.Object.FindObjectsOfType<UnitObject>(includeInactive: true);
		foreach (UnitObject unitObject in array)
		{
			if (!(unitObject == null) && EnemySync.IsEnemy(unitObject) && !(FindPrefabField(unitObject, prefabName) == null))
			{
				EnemySync.TryGetId(unitObject.gameObject, out ownerId);
				EnemyPrefabOwners[prefabName] = ownerId;
				return true;
			}
		}
		ForeignPrefabs.Add(prefabName);
		return false;
	}

	public static void ForgetPrefabOwners()
	{
		ForeignPrefabs.Clear();
	}

	public static void ReportUnresolved(string prefabName, string what)
	{
		if (Unresolved.Add(prefabName))
		{
			MpLog.Info("no local prefab for " + what + " '" + prefabName + "'; not mirrored");
		}
	}

	internal static string CleanName(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return string.Empty;
		}
		int num = name.IndexOf("(Clone)", StringComparison.Ordinal);
		if (num < 0)
		{
			return name.Trim();
		}
		return name.Substring(0, num).Trim();
	}
}
