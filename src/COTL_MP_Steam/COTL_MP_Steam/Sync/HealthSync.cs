using System.Text;
using System.Collections.Generic;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using FMOD.Studio;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class HealthSync
{
	private struct Hearts
	{
		public float HP;

		public float Total;

		public float Blue;

		public float Black;

		public float Fire;

		public float Ice;

		public float Spirit;

		public float TotalSpirit;

		public static Hearts Of(Health health)
		{
			return new Hearts
			{
				HP = health.HP,
				Total = health.totalHP,
				Blue = health.BlueHearts,
				Black = health.BlackHearts,
				Fire = health.FireHearts,
				Ice = health.IceHearts,
				Spirit = health.SpiritHearts,
				TotalSpirit = health.TotalSpiritHearts
			};
		}

		public Hearts Minus(Hearts other)
		{
			return new Hearts
			{
				HP = HP - other.HP,
				Total = Total - other.Total,
				Blue = Blue - other.Blue,
				Black = Black - other.Black,
				Fire = Fire - other.Fire,
				Ice = Ice - other.Ice,
				Spirit = Spirit - other.Spirit,
				TotalSpirit = TotalSpirit - other.TotalSpirit
			};
		}

		public Hearts Plus(Hearts other)
		{
			return new Hearts
			{
				HP = HP + other.HP,
				Total = Total + other.Total,
				Blue = Blue + other.Blue,
				Black = Black + other.Black,
				Fire = Fire + other.Fire,
				Ice = Ice + other.Ice,
				Spirit = Spirit + other.Spirit,
				TotalSpirit = TotalSpirit + other.TotalSpirit
			};
		}

		public void Write(NetWriter w)
		{
			w.WriteFloat(HP);
			w.WriteFloat(Total);
			w.WriteFloat(Blue);
			w.WriteFloat(Black);
			w.WriteFloat(Fire);
			w.WriteFloat(Ice);
			w.WriteFloat(Spirit);
			w.WriteFloat(TotalSpirit);
		}

		public static Hearts Read(NetReader r)
		{
			return new Hearts
			{
				HP = r.ReadFloat(),
				Total = r.ReadFloat(),
				Blue = r.ReadFloat(),
				Black = r.ReadFloat(),
				Fire = r.ReadFloat(),
				Ice = r.ReadFloat(),
				Spirit = r.ReadFloat(),
				TotalSpirit = r.ReadFloat()
			};
		}

		public float TotalCurrent()
		{
			return HP + Blue + Black + Fire + Ice + Spirit;
		}

		public bool Any()
		{
			if (!(Mathf.Abs(HP) > 0.01f) && !(Mathf.Abs(Total) > 0.01f) && !(Mathf.Abs(Blue) > 0.01f) && !(Mathf.Abs(Black) > 0.01f) && !(Mathf.Abs(Fire) > 0.01f) && !(Mathf.Abs(Ice) > 0.01f) && !(Mathf.Abs(Spirit) > 0.01f))
			{
				return Mathf.Abs(TotalSpirit) > 0.01f;
			}
			return true;
		}

		public string FormatNonZeroDeltas()
		{
			StringBuilder sb = new StringBuilder();
			AppendDelta(sb, "hp", HP);
			AppendDelta(sb, "max", Total);
			AppendDelta(sb, "blue", Blue);
			AppendDelta(sb, "black", Black);
			AppendDelta(sb, "fire", Fire);
			AppendDelta(sb, "ice", Ice);
			AppendDelta(sb, "spirit", Spirit);
			AppendDelta(sb, "spirit max", TotalSpirit);
			return sb.ToString();
		}

		private static void AppendDelta(StringBuilder sb, string label, float value)
		{
			if (Mathf.Abs(value) <= 0.01f)
			{
				return;
			}
			if (sb.Length > 0)
			{
				sb.Append(", ");
			}
			sb.Append(label);
			sb.Append(' ');
			sb.Append(value.ToString("+0.#;-0.#;0"));
		}
	}

	private const float HealthInterval = 0.05f;

	private const float HoldHostSeconds = 0.75f;

	private const float Epsilon = 0.01f;

	internal static bool Bypass;

	internal static bool Replaying;

	private static float _nextHealth;

	private static float _nextHearts;

	private static float _holdHostUntil;

	private static float _rebaselineUntil;

	private const float RebaselineSeconds = 1f;

	private static Hearts _hostView;

	private static bool _hostViewValid;

	private static Hearts _baseline;

	private static bool _baselineValid;

	private static bool _wiped;

	private static int _wipedSlot = -1;

	private static bool _applyingRequest;

	private static readonly ReviveStateMachine ReviveFsm = new ReviveStateMachine(2);

	private static uint _healthSeq;

	private const float DownedAnimationDelay = 1f;

	private const float ReviveShieldSeconds = 2.5f;

	public static void Register()
	{
		MpSession.Register(MsgId.DamageRequest, OnDamageRequest);
		MpSession.Register(MsgId.PlayerHealth, OnPlayerHealth);
		MpSession.Register(MsgId.PlayerHearts, OnPlayerHearts);
		MpSession.Register(MsgId.KnockedOut, OnKnockedOut);
		MpSession.Register(MsgId.Revived, OnRevived);
		MpSession.Register(MsgId.ReviveRequest, OnReviveRequest);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_hostViewValid = false;
			_baselineValid = false;
			_holdHostUntil = 0f;
			_rebaselineUntil = 0f;
			_wiped = false;
			_wipedSlot = -1;
			_healthSeq = 0u;
			ReviveFsm.Reset();
		};
		FlightRecorder.GetReviveGenerations = () => new int[2]
		{
			(int)ReviveFsm.GetSlot(0).ReviveGen,
			(int)ReviveFsm.GetSlot(1).ReviveGen
		};
	}

	public static bool GuestForwardsDamage(Health victim, float damage, GameObject attacker, Vector3 location, bool breakBlocking, Health.AttackTypes type, Health.AttackFlags flags)
	{
		if (!MpSession.IsClient || !MpSession.Connected || Bypass || victim == null)
		{
			return false;
		}
		if (damage <= 0f)
		{
			return true;
		}
		if (VisualSync.IsMirrored(attacker))
		{
			return true;
		}
		string path = null;
		byte kind;
		int id;
		int id2;
		if (victim.isPlayer)
		{
			PlayerFarming component = victim.GetComponent<PlayerFarming>();
			int num = ((component != null) ? PlayerFarming.players.IndexOf(component) : (-1));
			if (num < 0)
			{
				return false;
			}
			kind = 0;
			id = num;
		}
		else if (EnemySync.TryGetId(victim.gameObject, out id2))
		{
			kind = 1;
			id = id2;
			EnemySync.ShowHitFeedback(victim.GetComponent<UnitObject>(), location);
		}
		else
		{
			if (!EnemySync.TryGetOwnedHealth(victim, out var id3, out var path2))
			{
				// Never let Guest kill an unbound Team2 enemy locally before its Host EnemySpawn binds!
				if (victim.team == Health.Team.Team2 && !victim.isPlayer && victim.GetComponent<UnitObject>() != null)
				{
					EnemySync.ShowHitFeedback(victim.GetComponent<UnitObject>(), location);
					return true;
				}
				return false;
			}
			kind = 2;
			id = id3;
			path = path2;
			Diagnostics.Count("childhit-sent");
		}
		byte attackerSlot = byte.MaxValue;
		PlayerFarming playerFarming = ((attacker != null) ? attacker.GetComponent<PlayerFarming>() : null);
		if (playerFarming != null)
		{
			int num2 = PlayerFarming.players.IndexOf(playerFarming);
			if (num2 >= 0)
			{
				attackerSlot = (byte)num2;
			}
		}
		MpSession.Send(MsgId.DamageRequest, (NetWriter w) =>
		{
			w.WriteByte(kind);
			w.WriteInt(id);
			w.WriteFloat(damage);
			w.WriteByte(attackerSlot);
			w.WriteVector3(location);
			w.WriteBool(breakBlocking);
			w.WriteByte((byte)type);
			w.WriteInt((int)flags);
			w.WriteString(path ?? string.Empty);
			w.WriteUInt(MpSession.RoomEpoch);
		}, reliable: true);
		return true;
	}

	private static void OnDamageRequest(NetReader reader)
	{
		byte b = reader.ReadByte();
		int num = reader.ReadInt();
		float damage = reader.ReadFloat();
		byte b2 = reader.ReadByte();
		Vector3 attackLocation = reader.ReadVector3();
		bool breakBlocking = reader.ReadBool();
		Health.AttackTypes attackType = (Health.AttackTypes)reader.ReadByte();
		Health.AttackFlags attackFlags = (Health.AttackFlags)reader.ReadInt();
		string path = reader.ReadString();
		uint epoch = reader.ReadUInt();
		if (!MpSession.IsHost || (b != 0 && epoch != MpSession.RoomEpoch))
		{
			return;
		}
		Health health = null;
		if (b == 0 && num >= 0 && num < PlayerFarming.players.Count)
		{
			health = PlayerFarming.players[num].health;
		}
		else
		{
			switch (b)
			{
			case 1:
				health = FindEnemy(num);
				break;
			case 2:
				health = EnemySync.FindOwnedHealth(num, path);
				Diagnostics.Count((health != null) ? "childhit-applied" : "childhit-lost");
				break;
			}
		}
		if (health == null)
		{
			return;
		}
		if (!health.isPlayer && health.CurrentHP <= 0f)
		{
			Diagnostics.Count("damage-dead");
			return;
		}
		GameObject attacker;
		if (b2 < PlayerFarming.players.Count)
		{
			attacker = PlayerFarming.players[b2].gameObject;
		}
		else
		{
			attacker = ((Slots.Remote != null) ? Slots.Remote.gameObject : health.gameObject);
		}
		if (!health.isPlayer)
		{
			Diagnostics.Count((b2 == Slots.LocalIndex) ? "dmgreq-from-host-swing" : "dmgreq-from-guest-swing");
		}
		_applyingRequest = true;
		try
		{
			health.DealDamage(damage, attacker, attackLocation, breakBlocking, attackType, dealDamageImmediately: false, attackFlags);
		}
		finally
		{
			_applyingRequest = false;
		}
	}

	public static void CountHit(Health victim, GameObject attacker)
	{
		if (MpSession.IsHost && MpSession.Connected && !_applyingRequest && !(victim == null) && !victim.isPlayer && !(attacker == null))
		{
			PlayerFarming remote = Slots.Remote;
			if (remote != null && attacker.GetComponentInParent<PlayerFarming>() == remote)
			{
				Diagnostics.Count("puppet-direct-hit");
			}
		}
	}

	private static Health FindEnemy(int id)
	{
		if (EnemySync.TryGetUnit(id, out var unit) && unit != null && unit.health != null)
		{
			return unit.health;
		}
		foreach (Health item in Health.team2)
		{
			if (!(item == null) && EnemySync.TryGetId(item.gameObject, out var id2) && id2 == id)
			{
				return item;
			}
		}
		return null;
	}

	private static void Tick()
	{
		if (MpSession.Connected)
		{
			if (MpSession.IsHost)
			{
				HostBroadcast();
				return;
			}
			GuestReportHearts();
			ReleaseIfHealedAfterWipe();
		}
	}

	private static void HostBroadcast()
	{
		if (Time.unscaledTime < _nextHealth)
		{
			return;
		}
		_nextHealth = Time.unscaledTime + 0.05f;
		int count = PlayerFarming.players.Count;
		if (count == 0)
		{
			return;
		}
		bool inDungeon = LocationManager.LocationIsDungeon(PlayerFarming.Location);
		for (int i = 0; i < count && i < 2; i++)
		{
			PlayerFarming pf = PlayerFarming.players[i];
			if (pf != null && ReviveFsm.GetSlot(i).State == SlotHealthState.Alive &&
				(pf.IsKnockedOut || (inDungeon && pf.health != null && pf.health.CurrentHP <= 0f)))
			{
				ReviveFsm.HostTryKnockOut(i, 0f);
			}
		}
		uint seq = ++_healthSeq;
		uint roomEpoch = MpSession.RoomEpoch;
		MpSession.Send(MsgId.PlayerHealth, (NetWriter w) =>
		{
			w.WriteUInt(seq);
			w.WriteUInt(roomEpoch);
			w.WriteByte((byte)count);
			for (int j = 0; j < count; j++)
			{
				HealthPlayer health = PlayerFarming.players[j].health;
				if (health != null)
				{
					Hearts.Of(health).Write(w);
				}
				else
				{
					default(Hearts).Write(w);
				}
			}
		}, reliable: false);
	}

	private static void GuestReportHearts()
	{
		if (!(Time.unscaledTime < _nextHearts))
		{
			_nextHearts = Time.unscaledTime + 0.05f;
			PlayerFarming local = Slots.Local;
			if (!(local == null) && !(local.health == null))
			{
				ReportHearts(local.health);
			}
		}
	}

	private static bool ReportHearts(Health health)
	{
		Hearts hostView = Hearts.Of(health);
		int localSlot = Slots.LocalIndex;
		bool rebaselining = Time.unscaledTime < _rebaselineUntil ||
			(localSlot >= 0 && localSlot < 2 && !ReviveFsm.GuestShouldEchoHeartDelta(localSlot, Time.unscaledTimeAsDouble));
		if (!_hostViewValid || rebaselining)
		{
			_hostView = hostView;
			_hostViewValid = true;
			return false;
		}
		Hearts delta = hostView.Minus(_hostView);
		if (!delta.Any())
		{
			return false;
		}
		string summary = delta.FormatNonZeroDeltas();
		if (string.IsNullOrEmpty(summary))
		{
			return false;
		}
		_hostView = hostView;
		_holdHostUntil = Time.unscaledTime + 0.75f;
		MpSession.Send(MsgId.PlayerHearts, (NetWriter w) =>
		{
			delta.Write(w);
		}, reliable: true);
		MpLog.Info("reporting local heart changes to the host (" + summary + ")");
		return true;
	}

	public static void MarkLocalBaseline()
	{
		PlayerFarming local = Slots.Local;
		if (MpSession.IsClient && !(local == null) && !(local.health == null))
		{
			_baseline = Hearts.Of(local.health);
			_baselineValid = true;
		}
	}

	public static void AbsorbLocalChange()
	{
		PlayerFarming local = Slots.Local;
		if (_baselineValid && MpSession.IsClient && !(local == null) && !(local.health == null))
		{
			_baselineValid = false;
			Hearts other = Hearts.Of(local.health).Minus(_baseline);
			if (other.Any() && _hostViewValid)
			{
				_hostView = _hostView.Plus(other);
			}
		}
	}

	private static void OnPlayerHearts(NetReader reader)
	{
		Hearts hearts = Hearts.Read(reader);
		if (!MpSession.IsHost)
		{
			return;
		}
		PlayerFarming remote = Slots.Remote;
		if (remote == null || remote.health == null)
		{
			return;
		}
		HealthPlayer health = remote.health;
		Bypass = true;
		try
		{
			if (Mathf.Abs(hearts.Total) > 0.01f)
			{
				health.totalHP = Mathf.Max(0f, health.totalHP + hearts.Total);
			}
			if (Mathf.Abs(hearts.HP) > 0.01f)
			{
				health.HP = Mathf.Max(0f, health.HP + hearts.HP);
			}
			if (Mathf.Abs(hearts.Blue) > 0.01f)
			{
				health.BlueHearts = Mathf.Max(0f, health.BlueHearts + hearts.Blue);
			}
			if (Mathf.Abs(hearts.Black) > 0.01f)
			{
				health.BlackHearts = Mathf.Max(0f, health.BlackHearts + hearts.Black);
			}
			if (Mathf.Abs(hearts.Fire) > 0.01f)
			{
				health.FireHearts = Mathf.Max(0f, health.FireHearts + hearts.Fire);
			}
			if (Mathf.Abs(hearts.Ice) > 0.01f)
			{
				health.IceHearts = Mathf.Max(0f, health.IceHearts + hearts.Ice);
			}
			float spiritHearts = health.SpiritHearts;
			bool flag = Mathf.Abs(hearts.Spirit) > 0.01f;
			if (Mathf.Abs(hearts.TotalSpirit) > 0.01f)
			{
				health.TotalSpiritHearts = Mathf.Max(0f, health.TotalSpiritHearts + hearts.TotalSpirit);
				flag = true;
			}
			if (flag)
			{
				health.SpiritHearts = Mathf.Max(0f, spiritHearts + hearts.Spirit);
			}
		}
		finally
		{
			Bypass = false;
		}
	}

	private static void OnPlayerHealth(NetReader reader)
	{
		uint seq = reader.ReadUInt();
		uint roomEpoch = reader.ReadUInt();
		byte b = reader.ReadByte();
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		for (int i = 0; i < b; i++)
		{
			Hearts hostView = Hearts.Read(reader);
			if (!MpSession.IsClient || i >= PlayerFarming.players.Count)
			{
				continue;
			}
			if (i < 2 && !ReviveFsm.GuestApplyHealthSnapshot(i, hostView.TotalCurrent(), seq))
			{
				continue;
			}
			PlayerFarming playerFarming = PlayerFarming.players[i];
			HealthPlayer health = playerFarming.health;
			if (health == null)
			{
				continue;
			}
			if (playerFarming == Slots.Local)
			{
				bool rebaselining = Time.unscaledTime < _rebaselineUntil ||
					(i < 2 && !ReviveFsm.GuestShouldEchoHeartDelta(i, Time.unscaledTimeAsDouble));
				if (rebaselining)
				{
					_hostView = hostView;
					_hostViewValid = true;
				}
				else
				{
					if (Time.unscaledTime < _holdHostUntil || ReportHearts(health))
					{
						continue;
					}
					_hostView = hostView;
					_hostViewValid = true;
				}
			}
			Bypass = true;
			try
			{
				if (!Mathf.Approximately(health.totalHP, hostView.Total))
				{
					health.totalHP = hostView.Total;
				}
				if (!Mathf.Approximately(health.HP, hostView.HP))
				{
					health.HP = hostView.HP;
				}
				if (!Mathf.Approximately(health.BlueHearts, hostView.Blue))
				{
					health.BlueHearts = hostView.Blue;
				}
				if (!Mathf.Approximately(health.BlackHearts, hostView.Black))
				{
					health.BlackHearts = hostView.Black;
				}
				if (!Mathf.Approximately(health.FireHearts, hostView.Fire))
				{
					health.FireHearts = hostView.Fire;
				}
				if (!Mathf.Approximately(health.IceHearts, hostView.Ice))
				{
					health.IceHearts = hostView.Ice;
				}
				if (!Mathf.Approximately(health.TotalSpiritHearts, hostView.TotalSpirit))
				{
					health.TotalSpiritHearts = hostView.TotalSpirit;
				}
				if (!Mathf.Approximately(health.SpiritHearts, hostView.Spirit))
				{
					health.SpiritHearts = hostView.Spirit;
				}
			}
			finally
			{
				Bypass = false;
			}
		}
	}

	public static void HostKnockedOut(PlayerFarming player)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Replaying || player == null)
		{
			return;
		}
		int slot = PlayerFarming.players.IndexOf(player);
		if (slot < 0)
		{
			return;
		}
		if (slot < 2 && !ReviveFsm.HostTryKnockOut(slot, (player.health != null) ? player.health.CurrentHP : 0f))
		{
			return;
		}
		CleanupPlayerAudio(player);
		MpSession.Send(MsgId.KnockedOut, (NetWriter w) =>
		{
			w.WriteByte((byte)slot);
		}, reliable: true);
	}

	public static void HostRevived(PlayerFarming player, float wakeUpHealth)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Replaying || player == null)
		{
			return;
		}
		int slot = PlayerFarming.players.IndexOf(player);
		if (slot < 0)
		{
			return;
		}
		uint healthSeq = ++_healthSeq;
		uint reviveGen = 0u;
		if (slot < 2 && !ReviveFsm.HostTryRevive(slot, wakeUpHealth, healthSeq, Time.unscaledTimeAsDouble, out reviveGen))
		{
			Diagnostics.Count("revive-deduped");
			return;
		}
		MpSession.Send(MsgId.Revived, (NetWriter w) =>
		{
			w.WriteByte((byte)slot);
			w.WriteFloat(wakeUpHealth);
			w.WriteUInt(reviveGen);
			w.WriteUInt(healthSeq);
		}, reliable: true);
		RecordRevive("revive_sent", slot, reviveGen);
		WakeFully(player);
	}

	private static void RecordRevive(string name, int slot, uint generation)
	{
		if (FlightRecorder.Enabled)
			FlightRecorder.RecordEvent(name, new Dictionary<string, object> { ["slot"] = slot, ["gen"] = generation });
	}

	private static void WakeFully(PlayerFarming player)
	{
		FinishWake(player, preserveActiveIFrames: true);
		PlayerPuppet.Relock(player);
		GameManager instance = GameManager.GetInstance();
		if (instance == null)
		{
			return;
		}
		instance.WaitForSeconds(1.1f, () =>
		{
			if (!(player == null) && !player.IsKnockedOut)
			{
				FinishWake(player, preserveActiveIFrames: false);
				PlayerPuppet.Relock(player);
			}
		});
	}

	private static void OnKnockedOut(NetReader reader)
	{
		byte b = reader.ReadByte();
		if (!MpSession.IsClient || b >= PlayerFarming.players.Count)
		{
			return;
		}
		if (b < 2 && !ReviveFsm.GuestApplyKnockOut(b))
		{
			return;
		}
		PlayerFarming playerFarming = PlayerFarming.players[b];
		CleanupPlayerAudio(playerFarming);
		Replaying = true;
		try
		{
			if (playerFarming.state != null)
			{
				playerFarming.state.LockStateChanges = false;
			}
			CoopManager.KnockOutPlayer(playerFarming);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static void OnRevived(NetReader reader)
	{
		byte b = reader.ReadByte();
		float num = reader.ReadFloat();
		uint reviveGen = reader.ReadUInt();
		uint healthSeq = reader.ReadUInt();
		if (!MpSession.IsClient || b >= PlayerFarming.players.Count)
		{
			return;
		}
		if (b < 2 && !ReviveFsm.GuestApplyRevive(b, num, reviveGen, healthSeq, Time.unscaledTimeAsDouble))
		{
			Diagnostics.Count("revive-deduped");
			RecordRevive("revive_deduped", b, reviveGen);
			return;
		}
		RecordRevive("revive_recv", b, reviveGen);
		PlayerFarming playerFarming = PlayerFarming.players[b];
		if (playerFarming == Slots.Local)
		{
			_rebaselineUntil = Time.unscaledTime + 1f;
			MpLog.Info($"revived by {MpSession.PeerName} with {num} hp (gen {reviveGen}); that heal is the host's, not reported back");
		}
		Replaying = true;
		try
		{
			ClearPartyWipe();
			CleanupPlayerAudio(playerFarming);
			if (playerFarming.state != null)
			{
				playerFarming.state.LockStateChanges = false;
			}
			CoopManager.WakeKnockedOutPlayer(playerFarming, num);
			WakeFully(playerFarming);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static void FinishWake(PlayerFarming player, bool preserveActiveIFrames)
	{
		if (player == null)
		{
			return;
		}
		player.IsKnockedOut = false;
		Interaction_CoopRevive component = player.GetComponent<Interaction_CoopRevive>();
		if (component != null)
		{
			component.enabled = false;
		}
		CleanupPlayerAudio(player);
		if (player.health != null)
		{
			bool dodging = player.state != null && player.state.CURRENT_STATE == StateMachine.State.Dodging;
			if (player.health.untouchable)
			{
				player.health.untouchable = false;
				if (!dodging)
				{
					player.health.invincible = false;
					if (preserveActiveIFrames && player.playerController != null)
					{
						player.playerController.MakeInvincible(0.5f);
					}
				}
			}
			else if (!preserveActiveIFrames && !dodging)
			{
				player.health.invincible = false;
			}
			player.health.enabled = true;
		}
		player.playerController?.ResetSpecificMovementAnimations();
		if (!(player.state == null))
		{
			player.state.LockStateChanges = false;
			if (player.state.CURRENT_STATE == StateMachine.State.CustomAnimation)
			{
				player.state.CURRENT_STATE = StateMachine.State.Idle;
			}
		}
	}

	private static void CleanupPlayerAudio(PlayerFarming player)
	{
		if (player == null || AudioManager.Instance == null)
		{
			return;
		}
		if (player.playerWeapon != null)
		{
			VisualSync.SafeStopLoop(player.playerWeapon.HeavyAttackSound);
			VisualSync.SafeStopLoop(player.playerWeapon.loopedSound);
			VisualSync.SafeStopLoop(player.playerWeapon.chargingLoopSound);
		}
		if (player.health != null)
		{
			VisualSync.SafeStopLoop(player.health.FreezeLoopInstance);
			VisualSync.SafeStopLoop(player.health.PoisonLoopInstance);
			VisualSync.SafeStopLoop(player.health.CharmLoopInstance);
			VisualSync.SafeStopLoop(player.health.IceLoopInstance);
			VisualSync.SafeStopLoop(player.health.ElectrifiedLoopInstance);
			VisualSync.SafeStopLoop(player.health.BurnLoopInstance);
		}
	}

	public static void GuestPartyWipe(int slot)
	{
		if (!MpSession.IsClient)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || local.state == null)
		{
			return;
		}
		_wiped = true;
		_wipedSlot = slot;
		ReviveFsm.EnterPartyWipe();
		ApplyWipe(local, slot);
		GameManager instance = GameManager.GetInstance();
		if (instance != null)
		{
			instance.WaitForSeconds(1.2f, () =>
			{
				if (_wiped && Slots.Local == local)
				{
					ApplyWipe(local, slot);
				}
			});
		}
		MpLog.Info("both players are down; the run is over here too");
	}

	private static void ApplyWipe(PlayerFarming local, int slot)
	{
		PlayerFarming.SetStateForAllPlayers(StateMachine.State.InActive);
		StateMachine state = local.state;
		if (state == null)
		{
			return;
		}
		state.LockStateChanges = false;
		if (PlayerFarming.players.IndexOf(local) == slot)
		{
			if (local.health != null)
			{
				local.health.invincible = true;
				local.health.untouchable = true;
			}
			local.GetComponent<Interactor>()?.HideIndicator();
			state.CURRENT_STATE = StateMachine.State.GameOver;
		}
		else
		{
			state.CURRENT_STATE = StateMachine.State.InActive;
		}
		state.LockStateChanges = true;
		ShowGameOver(slot);
	}

	private static void ShowGameOver(int slot)
	{
		PlayerFarming playerFarming = ((slot >= 0 && slot < PlayerFarming.players.Count) ? PlayerFarming.players[slot] : null);
		if (playerFarming != null && playerFarming.Spine != null && playerFarming.BW_Material != null)
		{
			playerFarming.Spine.CustomMaterialOverride.Clear();
			playerFarming.Spine.CustomMaterialOverride.Add(playerFarming.originalMaterial, playerFarming.BW_Material);
		}
		if (HUD_Manager.Instance != null)
		{
			HUD_Manager.Instance.ShowBW(1f, 0f, 1f);
		}
	}

	public static void ClearPartyWipe()
	{
		if (!_wiped)
		{
			return;
		}
		_wiped = false;
		ReviveFsm.ClearPartyWipe();
		PlayerFarming playerFarming = ((_wipedSlot >= 0 && _wipedSlot < PlayerFarming.players.Count) ? PlayerFarming.players[_wipedSlot] : null);
		if (playerFarming != null && playerFarming.Spine != null)
		{
			playerFarming.Spine.CustomMaterialOverride.Clear();
		}
		if (HUD_Manager.Instance != null)
		{
			HUD_Manager.Instance.ShowBW(0.5f, 1f, 0f);
		}
		PlayerFarming local = Slots.Local;
		if (!(local == null) && !(local.state == null))
		{
			local.state.LockStateChanges = false;
			if (local.state.CURRENT_STATE == StateMachine.State.GameOver || local.state.CURRENT_STATE == StateMachine.State.InActive)
			{
				local.state.CURRENT_STATE = StateMachine.State.Idle;
			}
			if (local.health != null)
			{
				local.health.invincible = false;
				local.health.untouchable = false;
			}
			MpLog.Info("the run resumed after the wipe");
		}
	}

	private static void ReleaseIfHealedAfterWipe()
	{
		if (_wiped)
		{
			PlayerFarming local = Slots.Local;
			if (!(local == null) && !(local.health == null) && !(local.health.CurrentHP <= 0f))
			{
				ClearPartyWipe();
			}
		}
	}

	public static bool GuestRequestsRevive(PlayerFarming downed)
	{
		if (!MpSession.IsClient || !MpSession.Connected || Replaying)
		{
			return false;
		}
		int slot = PlayerFarming.players.IndexOf(downed);
		if (slot < 0)
		{
			return false;
		}
		PlayerFarming local = Slots.Local;
		if (local != null && local.playerController != null)
		{
			local.playerController.MakeInvincible(2.5f);
		}
		MpSession.Send(MsgId.ReviveRequest, (NetWriter w) =>
		{
			w.WriteByte((byte)slot);
		}, reliable: true);
		return true;
	}

	private static void OnReviveRequest(NetReader reader)
	{
		byte b = reader.ReadByte();
		if (!MpSession.IsHost || b >= PlayerFarming.players.Count)
		{
			return;
		}
		PlayerFarming playerFarming = PlayerFarming.players[b];
		PlayerFarming remote = Slots.Remote;
		if (!(remote == null) && !(remote.state == null))
		{
			Interaction_CoopRevive component = playerFarming.GetComponent<Interaction_CoopRevive>();
			if (!(component == null) && component.enabled)
			{
				component.OnInteract(remote.state);
			}
		}
	}
}
