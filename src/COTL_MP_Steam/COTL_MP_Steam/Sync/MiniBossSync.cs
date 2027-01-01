using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class MiniBossSync
{
	private static MiniBossManager _manager;
	private static MiniBossProgress _host = new();
	private static float[] _hostMaxHp;
	private static uint _sentEpoch, _dead;
	private static bool _sawFollower, _allowPlay;
	private static int _sentFlags = -1;
	private static float _nextAudit;

	public static void Register()
	{
		MpSession.Register(MsgId.MiniBoss, OnMiniBoss);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_manager = null;
			_host = new();
			_hostMaxHp = null;
			ResetLocal();
		};
		Health.OnDieAny += Died;
	}

	private static void ResetLocal()
	{
		_dead = 0;
		_sawFollower = _allowPlay = false;
		_sentFlags = -1;
		_nextAudit = 0f;
	}

	public static void Chose(MiniBossManager manager)
	{
		if (!MpSession.Connected || manager == null || manager.CurrentMiniBoss == null)
			return;
		if (_manager != manager)
		{
			ResetLocal();
			_manager = manager;
		}
	}

	// Play subscribes H_OnDie to the selected Health objects. Delay that
	// subscription until we know the host's choice. Never swap mid-intro.
	internal static bool BeforePlay(MiniBossManager manager)
	{
		if (!MpSession.Connected)
			return true;
		Chose(manager);
		return !manager.introPlayed && (MpSession.IsHost || _allowPlay);
	}

	private static bool Fighting => _manager.introPlayed && !_manager.forceEnemiesPos;

	internal static Interaction_FollowerSpawn RewardFollower =>
		_manager != null && _manager.isActiveAndEnabled && _manager.Completed && _manager.Follower != null
			? _manager.Follower.GetComponent<Interaction_FollowerSpawn>() : null;

	// A room-owned boss must never go through the generic prefab fallback.
	// Its Health is tied to the local intro, camera, death counter and reward.
	internal static string SlotKey(UnitObject unit)
	{
		var controller = unit.GetComponentInParent<MiniBossController>(true);
		var health = unit.health != null ? unit.health : unit.GetComponent<Health>();
		if (controller == null && _manager != null)
			controller = _manager.CurrentMiniBoss;
		if (controller == null || health == null || controller.EnemiesToTrack == null)
			return null;
		int index = controller.EnemiesToTrack.IndexOf(health);
		if (index < 0 || controller.GetComponentInParent<MiniBossManager>(true) == null)
			return null;
		return MiniBossProgress.SlotKey(controller.name, index);
	}

	internal static bool Ready(string slotKey) =>
		_manager != null && _manager.isActiveAndEnabled && _manager.CurrentMiniBoss != null &&
		Fighting && (!MpSession.IsClient || _host.Matches(MpSession.RoomEpoch, _manager.CurrentMiniBoss.name)) &&
		MatchesSlot(_manager.CurrentMiniBoss, slotKey);

	private static bool MatchesSlot(MiniBossController controller, string key)
	{
		for (int i = 0; i < controller.EnemiesToTrack.Count; i++)
			if (MiniBossProgress.SlotKey(controller.name, i) == key)
				return true;
		return false;
	}

	internal static void Died(Health victim)
	{
		if (!MpSession.Connected || !MpSession.IsHost || _manager == null || !_manager.isActiveAndEnabled ||
			_manager.CurrentMiniBoss == null || victim == null)
			return;
		int i = _manager.CurrentMiniBoss.EnemiesToTrack.IndexOf(victim);
		if ((uint)i >= 32)
			return;
		if ((_dead & (1u << i)) == 0)
		{
			_dead |= 1u << i;
			_sentFlags = -1;
		}
	}

	internal static void Resend()
	{
		_sentFlags = -1;
	}

	private static void Publish(MiniBossController boss)
	{
		if (_manager.Follower != null)
			_sawFollower = true;
		bool recruited = _sawFollower && _manager.Follower == null;
		int flags = (_manager.introPlayed ? 1 : 0) | (Fighting ? 2 : 0) | (recruited ? 4 : 0);
		int count = boss.EnemiesToTrack.Count;
		// The manager may see a death before the unit has even registered.
		if (count > 0 && count < 32 && _manager.DeathCount >= count && !boss.hasCustomPostDeathLogic)
		{
			uint all = (1u << count) - 1;
			if (_dead != all)
			{
				_dead = all;
				_sentFlags = -1;
			}
		}
		uint epoch = MpSession.RoomEpoch;
		if (_sentEpoch == epoch && flags == _sentFlags)
			return;
		_sentEpoch = epoch;
		_sentFlags = flags;
		string name = boss.name;
		MpSession.Send(MsgId.MiniBoss, w =>
		{
			w.WriteString(name);
			w.WriteUInt(epoch);
			w.WriteByte((byte)flags);
			w.WriteUInt(_dead);
			int slots = Mathf.Min(count, 32);
			w.WriteByte((byte)slots);
			for (int i = 0; i < slots; i++)
			{
				Health h = boss.EnemiesToTrack[i];
				w.WriteFloat(h == null ? 0f : h.totalHP);
			}
		}, reliable: true);
		MpLog.Info($"miniboss '{name}' room {epoch}, phase {flags}, deaths {_dead}");
	}

	private static void OnMiniBoss(NetReader reader)
	{
		if (!MpSession.IsClient)
			return;
		string name = reader.ReadString();
		uint epoch = reader.ReadUInt();
		byte flags = reader.ReadByte();
		uint dead = reader.ReadUInt();
		int slots = reader.ReadByte();
		if (slots > 32 || reader.Remaining != slots * 4 ||
			!_host.Observe(MpSession.RoomEpoch, epoch, name, (flags & 1) != 0, (flags & 2) != 0, dead, (flags & 4) != 0))
			return;
		_hostMaxHp = new float[slots];
		for (int i = 0; i < slots; i++)
			_hostMaxHp[i] = reader.ReadFloat();
		MpLog.Info($"host miniboss '{name}' room {epoch}, phase {flags}, deaths {dead}");
	}

	private static void Tick()
	{
		if (!MpSession.Connected || _manager == null || !_manager.isActiveAndEnabled ||
			_manager.CurrentMiniBoss == null || MMTransition.IsPlaying || DungeonSync.IsGuestTransitioning)
			return;
		if (MpSession.IsHost)
			Publish(_manager.CurrentMiniBoss);
		else
		{
			if (_host.Epoch != MpSession.RoomEpoch || _host.Name == null)
				return;
			if (_manager.CurrentMiniBoss.name != _host.Name && !SelectHostBoss())
				return;
			if (!_manager.introPlayed && _host.Started)
			{
				_allowPlay = true;
				try { _manager.Play(); }
				finally { _allowPlay = false; }
			}
			if (_host.Fighting && !Fighting && _manager.CurrentMiniBoss.BossIntro is FirstMiniBossIntro first &&
				!MMConversation.isPlaying)
			{
				// A remote dialogue can end without the local UnityEvent.
				first.ConversationComplete();
				first.WaitingForAnimationToComplete = false;
			}
		}
		if (!Fighting)
			return;
		var boss = _manager.CurrentMiniBoss;
		if (Time.unscaledTime >= _nextAudit)
		{
			_nextAudit = Time.unscaledTime + 0.5f;
			foreach (var h in boss.EnemiesToTrack)
				if (h != null && h.HP > 0f && h.gameObject.activeInHierarchy)
					EnemySync.TrackEncounterActor(h);
		}
		if (!MpSession.IsClient)
			return;
		if (_hostMaxHp != null)
		{
			for (int i = 0; i < _hostMaxHp.Length && i < boss.EnemiesToTrack.Count; i++)
			{
				var actor = boss.EnemiesToTrack[i];
				float max = _hostMaxHp[i];
				if (actor != null && max > 0 && !float.IsInfinity(max) && actor.totalHP != max)
				{
					actor.totalHP = max;
					CutsceneSync.PuppetHealthChanged(actor.GetComponent<UnitObject>());
				}
			}
			_hostMaxHp = null;
		}
		for (int i = 0; i < boss.EnemiesToTrack.Count; i++)
		{
			if (!_host.NeedsDeath(i))
				continue;
			var h = boss.EnemiesToTrack[i];
			if (h == null || EnemySync.ApplyBossDeath(h))
				_host.Applied(i);
		}
		if (_host.Recruited && _manager.Follower != null && _manager.Completed)
		{
			var follower = RewardFollower;
			if (follower != null && !follower.Activated)
			{
				// Let WaitForFollowerToBeRecruited continue exactly once. The
				// host already created the recruit, so never run ConvertFollower.
				Object.Destroy(_manager.Follower);
				_manager.Follower = null;
				DataManager.Instance.FirstFollowerSpawnInteraction = false;
			}
		}
	}

	private static bool SelectHostBoss()
	{
		if (_manager.introPlayed)
			return false;
		var chosen = _manager.BossEncounters.Find(item => item != null && item.name == _host.Name);
		if (chosen == null)
		{
			// Layer 2 can remove the witness from this list without removing
			// its scene object. Keep the search within this room's manager.
			if (Time.unscaledTime < _nextAudit)
				return false;
			_nextAudit = Time.unscaledTime + 1f;
			foreach (var item in _manager.GetComponentsInChildren<MiniBossController>(true))
				if (item != null && item.name == _host.Name)
				{
					chosen = item;
					break;
				}
			if (chosen == null)
			{
				Diagnostics.Count("miniboss-missing-controller");
				return false;
			}
		}
		var old = _manager.CurrentMiniBoss;
		_manager.CurrentMiniBoss = chosen;
		VisualSync.StopObjectAudioLoops(old.gameObject);
		old.gameObject.SetActive(false);
		chosen.gameObject.SetActive(true);
		chosen.transform.position = Vector3.zero;
		DataManager.Instance.PreviousMiniBoss = chosen.name + (GameManager.Layer2 ? "_P2" : "");
		var encountered = DungeonSandboxManager.Instance?.EncounteredMiniBosses;
		if (encountered != null)
		{
			encountered.Remove(old.name);
			if (!encountered.Contains(chosen.name))
				encountered.Add(chosen.name);
		}
		MpLog.Info($"selected host miniboss '{chosen.name}' before intro, local choice was '{old.name}'");
		return true;
	}
}
