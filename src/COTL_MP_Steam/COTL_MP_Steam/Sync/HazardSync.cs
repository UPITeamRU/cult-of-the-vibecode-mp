using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMRoomGeneration;
using MMTools;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class HazardSync
{
	private const float MaxDistance = 60f;

	private const float CloneLifetime = 12f;

	private static readonly HashSet<SimpleSpineDeactivateAfterPlay> Reported = new HashSet<SimpleSpineDeactivateAfterPlay>();

	public static void Register()
	{
		MpSession.Register(MsgId.HazardPlay, OnPlay);
		MpSession.OnStopped += Clear;
	}

	private static void Clear()
	{
		Reported.Clear();
	}

	public static void LocalPlaying(SimpleSpineDeactivateAfterPlay telegraph)
	{
		if (telegraph == null || !MpSession.Connected || MpSession.IsClient || !Reported.Add(telegraph))
		{
			return;
		}
		Transform transform = telegraph.transform;
		string name = VisualSync.CleanName(telegraph.gameObject.name);
		if (VisualSync.EnemyOwnsPrefab(name, out var owner))
		{
			Diagnostics.Count("spike-sent");
			Vector3 position = transform.position;
			float rotation = transform.rotation.eulerAngles.z;
			float scale = transform.lossyScale.x;
			uint roomEpoch = MpSession.RoomEpoch;
			MpSession.Send(MsgId.HazardPlay, (NetWriter w) =>
			{
				w.WriteString(name);
				w.WriteInt(owner);
				w.WriteFloat(position.x);
				w.WriteFloat(position.y);
				w.WriteFloat(position.z);
				w.WriteFloat(rotation);
				w.WriteFloat(scale);
				w.WriteUInt(roomEpoch);
			}, reliable: true);
		}
	}

	public static void LocalStopped(SimpleSpineDeactivateAfterPlay telegraph)
	{
		if (telegraph != null)
		{
			Reported.Remove(telegraph);
		}
	}

	private static void OnPlay(NetReader reader)
	{
		string prefabName = reader.ReadString();
		int shooterId = reader.ReadInt();
		Vector3 vector = new Vector3(reader.ReadFloat(), reader.ReadFloat(), reader.ReadFloat());
		float z = reader.ReadFloat();
		float num = reader.ReadFloat();
		uint roomEpoch = ((reader.Remaining >= 4) ? reader.ReadUInt() : 0u);
		if (!MpSession.IsClient || MMTransition.IsPlaying)
		{
			return;
		}
		if (roomEpoch != 0u && MpSession.RoomEpoch != 0u && roomEpoch != MpSession.RoomEpoch)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local != null && (local.transform.position - vector).sqrMagnitude > 3600f)
		{
			return;
		}
		GameObject gameObject = VisualSync.ResolvePrefab(prefabName, shooterId, typeof(SimpleSpineDeactivateAfterPlay));
		if (gameObject == null)
		{
			Diagnostics.Count("spike-noprefab");
			return;
		}
		Diagnostics.Count("spike-shown");
		Transform parent = ((GenerateRoom.Instance != null) ? GenerateRoom.Instance.transform : null);
		GameObject gameObject2 = Object.Instantiate(gameObject, vector, Quaternion.Euler(0f, 0f, z), parent);
		if (gameObject2 == null)
		{
			return;
		}
		if (!Mathf.Approximately(num, 0f) && !Mathf.Approximately(num, 1f))
		{
			gameObject2.transform.localScale = gameObject2.transform.localScale * num;
		}
		VisualSync.Silence(gameObject2);
		VisualSync.StopObjectAudioLoops(gameObject2);
		gameObject2.SetActive(value: true);
		Object.Destroy(gameObject2, 12f);
	}
}
