using System;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMRoomGeneration;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class EffectSync
{
	private struct Waiting
	{
		public byte Kind;

		public GameObject Source;

		public Vector3 EnabledAt;

		public float A;

		public float B;
	}

	private const float MaxDistance = 70f;

	private const float VisualLifetime = 14f;

	internal const byte BombMortar = 0;

	internal const byte BombKnockable = 1;

	internal const byte BombKnockableTimed = 2;

	internal const byte BombGrenade = 3;

	internal const byte BombEnemy = 4;

	internal const byte EffectTrapSpikes = 0;

	internal const byte EffectRockFall = 1;

	internal const byte EffectLava = 2;

	internal const byte EffectExplosion = 3;

	internal const byte EffectRingExplosion = 4;

	private const float MovedDistance = 0.5f;

	private static readonly List<Waiting> WaitingForFrameEnd = new List<Waiting>();

	public static void Register()
	{
		MpSession.Register(MsgId.BombPlay, OnBomb);
		MpSession.Register(MsgId.EffectPlay, OnEffect);
		MpSession.Register(MsgId.BeamPlay, OnBeam);
		MpSession.OnLateTick += SendWaiting;
		MpSession.OnStopped += WaitingForFrameEnd.Clear;
	}

	public static void LocalOwnedEffectAtFrameEnd(byte kind, GameObject source, float a, float b)
	{
		if (MpSession.IsHost && MpSession.Connected && !(source == null))
		{
			WaitingForFrameEnd.Add(new Waiting
			{
				Kind = kind,
				Source = source,
				EnabledAt = source.transform.position,
				A = a,
				B = b
			});
		}
	}

	private static void SendWaiting()
	{
		if (WaitingForFrameEnd.Count == 0)
		{
			return;
		}
		foreach (Waiting item in WaitingForFrameEnd)
		{
			if (!(item.Source == null) && item.Source.activeInHierarchy)
			{
				Vector3 position = item.Source.transform.position;
				if ((position - item.EnabledAt).sqrMagnitude > 0.25f)
				{
					Diagnostics.Count("effect-moved-after-enable");
				}
				LocalOwnedEffect(item.Kind, item.Source, position, item.A, item.B);
			}
		}
		WaitingForFrameEnd.Clear();
	}

	private static Transform RoomParent()
	{
		if (!(GenerateRoom.Instance != null))
		{
			return null;
		}
		return GenerateRoom.Instance.transform;
	}

	private static bool TooFar(Vector3 position)
	{
		PlayerFarming local = Slots.Local;
		if (local != null)
		{
			return (local.transform.position - position).sqrMagnitude > 4900f;
		}
		return false;
	}

	public static void LocalBomb(byte kind, Component bomb, Health.Team team, Vector3 target, float a, float b, float c, float d)
	{
		if (MpSession.IsHost && MpSession.Connected && !(bomb == null) && team == Health.Team.Team2)
		{
			string name = VisualSync.CleanName(bomb.gameObject.name);
			Vector3 spawn = bomb.transform.position;
			uint roomEpoch = MpSession.RoomEpoch;
			Diagnostics.Count("bomb-sent");
			MpSession.Send(MsgId.BombPlay, (NetWriter w) =>
			{
				w.WriteByte(kind);
				w.WriteString(name);
				w.WriteVector3(spawn);
				w.WriteVector3(target);
				w.WriteFloat(a);
				w.WriteFloat(b);
				w.WriteFloat(c);
				w.WriteFloat(d);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
		}
	}

	private static void OnBomb(NetReader reader)
	{
		byte b = reader.ReadByte();
		string text = reader.ReadString();
		Vector3 position = reader.ReadVector3();
		Vector3 position2 = reader.ReadVector3();
		float num = reader.ReadFloat();
		float num2 = reader.ReadFloat();
		float speed = reader.ReadFloat();
		float grav = reader.ReadFloat();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient || MMTransition.IsPlaying || TooFar(position))
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		Type bombType = b switch
		{
			0 => typeof(MortarBomb),
			1 or 2 => typeof(KnockableMortarBomb),
			3 => typeof(GrenadeBullet),
			4 => typeof(EnemyBomb),
			_ => null
		};
		GameObject gameObject = VisualSync.ResolvePrefab(text, 0, bombType);
		if (gameObject == null)
		{
			Diagnostics.Count("bomb-noprefab");
			VisualSync.ReportUnresolved(text, "bomb");
			return;
		}
		Diagnostics.Count("bomb-shown");
		try
		{
			GameObject gameObject2 = UnityEngine.Object.Instantiate(gameObject, position, Quaternion.identity, RoomParent());
			gameObject2.transform.position = position;
			VisualSync.MarkMirrored(gameObject2);
			gameObject2.SetActive(value: true);
			switch (b)
			{
			case 0:
			{
				MortarBomb component4 = gameObject2.GetComponent<MortarBomb>();
				if (!(component4 == null))
				{
					gameObject2.transform.position = position2;
					component4.Play(position, num, Health.Team.Team2);
					return;
				}
				break;
			}
			case 1:
			case 2:
			{
				KnockableMortarBomb component2 = gameObject2.GetComponent<KnockableMortarBomb>();
				if (!(component2 == null))
				{
					gameObject2.transform.position = position2;
					if (b == 2)
					{
						component2.Play(position, num, num2);
					}
					else
					{
						component2.Play(position, num);
					}
					return;
				}
				break;
			}
			case 3:
			{
				GrenadeBullet component3 = gameObject2.GetComponent<GrenadeBullet>();
				if (!(component3 == null))
				{
					component3.Play(num, num2, speed, grav);
					return;
				}
				break;
			}
			case 4:
			{
				EnemyBomb component = gameObject2.GetComponent<EnemyBomb>();
				if (!(component == null))
				{
					gameObject2.transform.position = position2;
					component.Play(position, num);
					return;
				}
				break;
			}
			}
			VisualSync.StopObjectAudioLoops(gameObject2);
			VisualSync.UnmarkMirrored(gameObject2);
			UnityEngine.Object.Destroy(gameObject2);
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring bomb " + text + ": " + ex.Message);
		}
	}

	public static void LocalEffect(byte kind, string prefabName, Vector3 position, float rotation, float scale, float a, float b)
	{
		if (MpSession.IsHost && MpSession.Connected)
		{
			uint roomEpoch = MpSession.RoomEpoch;
			Diagnostics.Count("effect-sent");
			MpSession.Send(MsgId.EffectPlay, (NetWriter w) =>
			{
				w.WriteByte(kind);
				w.WriteString(prefabName ?? string.Empty);
				w.WriteVector3(position);
				w.WriteFloat(rotation);
				w.WriteFloat(scale);
				w.WriteFloat(a);
				w.WriteFloat(b);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
		}
	}

	public static void LocalOwnedEffect(byte kind, GameObject source, Vector3 position, float a, float b)
	{
		if (MpSession.IsHost && MpSession.Connected && !(source == null))
		{
			string prefabName = VisualSync.CleanName(source.name);
			if (VisualSync.EnemyOwnsPrefab(prefabName, out var _))
			{
				Transform transform = source.transform;
				LocalEffect(kind, prefabName, position, transform.rotation.eulerAngles.z, transform.lossyScale.x, a, b);
			}
		}
	}

	private static void OnEffect(NetReader reader)
	{
		byte b = reader.ReadByte();
		string text = reader.ReadString();
		Vector3 position = reader.ReadVector3();
		float z = reader.ReadFloat();
		float num = reader.ReadFloat();
		float num2 = reader.ReadFloat();
		float num3 = reader.ReadFloat();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient || MMTransition.IsPlaying || TooFar(position))
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		try
		{
			switch (b)
			{
			case 3:
				Diagnostics.Count("effect-shown");
				Explosion.CreateExplosion(position, Health.Team.Team2, null, num2, -1f, -1f, false, 1f, (Health.AttackFlags)0, num3 > 0.5f, false, true);
				return;
			case 4:
				Diagnostics.Count("effect-shown");
				LightningRingExplosion.CreateExplosion(position, Health.Team.Team2, null, num2, -1f, -1f, false, 1f, (Health.AttackFlags)0, false, num3);
				return;
			}
			Type effectType = b switch
			{
				0 => typeof(TrapSpikesSpawnOthers),
				1 => typeof(TrapRockFall),
				2 => typeof(TrapLava),
				_ => null
			};
			GameObject gameObject = VisualSync.ResolvePrefab(text, 0, effectType);
			if (gameObject == null && b == 2)
				gameObject = VisualSync.ResolvePrefab(text, 0, typeof(TrapLavaTimed));
			if (gameObject == null)
			{
				Diagnostics.Count("effect-noprefab");
				VisualSync.ReportUnresolved(text, "effect");
				return;
			}
			Diagnostics.Count("effect-shown");
			GameObject gameObject2 = UnityEngine.Object.Instantiate(gameObject, position, Quaternion.Euler(0f, 0f, z), RoomParent());
			gameObject2.transform.position = position;
			if (!Mathf.Approximately(num, 0f) && !Mathf.Approximately(num, 1f))
			{
				gameObject2.transform.localScale = gameObject2.transform.localScale * num;
			}
			VisualSync.MarkMirrored(gameObject2);
			VisualSync.Silence(gameObject2);
			gameObject2.SetActive(value: true);
			if (b == 1)
			{
				TrapRockFall component = gameObject2.GetComponent<TrapRockFall>();
				if (component != null)
				{
					component.Drop(num2 > 0.5f);
				}
			}
			UnityEngine.Object.Destroy(gameObject2, (b == 2 && num2 > 0f) ? (num2 + 2f) : 14f);
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring effect " + text + ": " + ex.Message);
		}
	}

	public static void LocalBeam(Vector3[] positions, bool simplified, float width, float duration, Health.Team team, float signpostDuration, float signpostWidth, bool fire)
	{
		if (!MpSession.IsHost || !MpSession.Connected || positions == null || positions.Length == 0 || team != Health.Team.Team2 || positions.Length > 255)
		{
			return;
		}
		Diagnostics.Count("beam-sent");
		Vector3[] copy = (Vector3[])positions.Clone();
		uint roomEpoch = MpSession.RoomEpoch;
		MpSession.Send(MsgId.BeamPlay, (NetWriter w) =>
		{
			w.WriteByte((byte)copy.Length);
			Vector3[] array = copy;
			foreach (Vector3 value in array)
			{
				w.WriteVector3(value);
			}
			w.WriteBool(simplified);
			w.WriteFloat(width);
			w.WriteFloat(duration);
			w.WriteFloat(signpostDuration);
			w.WriteFloat(signpostWidth);
			w.WriteBool(fire);
			w.WriteUInt(roomEpoch);
		}, reliable: true);
	}

	private static void OnBeam(NetReader reader)
	{
		byte b = reader.ReadByte();
		Vector3[] array = new Vector3[b];
		for (int i = 0; i < b; i++)
		{
			array[i] = reader.ReadVector3();
		}
		bool simplifiedPolygon = reader.ReadBool();
		float width = reader.ReadFloat();
		float duration = reader.ReadFloat();
		float signpostDuration = reader.ReadFloat();
		float signpostWidth = reader.ReadFloat();
		bool flag = reader.ReadBool();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient || MMTransition.IsPlaying || b == 0 || TooFar(array[0]))
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		try
		{
			Diagnostics.Count("beam-shown");
			if (flag)
			{
				ArrowLightningBeam.CreateBeamFire(array, simplifiedPolygon, width, duration, Health.Team.Team2, RoomParent(), disableCollision: true, startWidthAtZero: false, null, signpostDuration, signpostWidth);
			}
			else
			{
				ArrowLightningBeam.CreateBeam(array, simplifiedPolygon, width, duration, Health.Team.Team2, RoomParent(), disableCollision: true, startWidthAtZero: false, null, signpostDuration, signpostWidth);
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring a beam: " + ex.Message);
		}
	}

	public static void GuestNeutersExplosion(GameObject explosion, Health.Team team)
	{
		if (explosion == null)
		{
			return;
		}
		bool mirror = MpSession.IsClient && team == Health.Team.Team2;
		ExplosionMirror.Bind(explosion, mirror);
		if (mirror)
		{
			Diagnostics.Count("blast-tamed");
		}
	}
}
