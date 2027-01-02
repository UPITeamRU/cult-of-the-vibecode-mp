using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using MMBiomeGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class Slots
{
	internal static bool AllowRemoval;

	/// <summary>Host is the lamb (index 0), guests are goats at the slots the host gave them (1..3).</summary>
	public static int LocalIndex => MpSession.IsClient ? (int)MpSession.LocalSlot : 0;

	/// <summary>First remote player's slot index (kept for the 2-player paths).</summary>
	public static int RemoteIndex => (!MpSession.IsClient) ? 1 : 0;

	public static PlayerFarming Local => Find(!MpSession.IsClient);

	public static PlayerFarming Remote => Find(MpSession.IsClient);

	/// <summary>All character slots that belong to other machines (puppets), in slot order.</summary>
	public static List<PlayerFarming> RemotePlayers()
	{
		List<PlayerFarming> result = new List<PlayerFarming>();
		List<PlayerFarming> players = PlayerFarming.players;
		if (!MpSession.Active || players == null)
		{
			return result;
		}
		PlayerFarming local = Local;
		for (int i = 0; i < players.Count; i++)
		{
			PlayerFarming p = players[i];
			if (p != null && p != local)
			{
				result.Add(p);
			}
		}
		return result;
	}

	/// <summary>Character in a given host-assigned slot (0 = host, 1..3 = guests), or null.</summary>
	public static PlayerFarming ForSlot(int slot)
	{
		List<PlayerFarming> players = PlayerFarming.players;
		if (players == null || slot < 0)
		{
			return null;
		}
		if (MpSession.IsClient)
		{
			// Guest: the network slot maps onto a local character index (own goat is always index 1).
			int localIndex = PartySync.Layout.LocalIndexFor(slot);
			if (localIndex < 0 || localIndex >= players.Count)
			{
				return null;
			}
			return players[localIndex];
		}
		for (int i = 0; i < players.Count; i++)
		{
			PlayerFarming p = players[i];
			if (p != null && p.playerID == slot)
			{
				return p;
			}
		}
		return null;
	}

	/// <summary>Host-assigned slot of a character (0 for the lamb/host, 1..3 for guests).</summary>
	public static int SlotOf(PlayerFarming player)
	{
		if (player == null)
		{
			return -1;
		}
		if (player == Local)
		{
			return LocalIndex;
		}
		if (MpSession.IsClient && PlayerFarming.players != null)
		{
			int index = PlayerFarming.players.IndexOf(player);
			return index >= 0 ? PartySync.Layout.NetworkSlotFor(index) : player.playerID;
		}
		return player.playerID;
	}

	public static bool InPlayableScene
	{
		get
		{
			if (PlayerFarming.Instance != null)
			{
				return CoopManager.Instance != null;
			}
			return false;
		}
	}

	private static PlayerFarming Find(bool lamb)
	{
		List<PlayerFarming> players = PlayerFarming.players;
		if (players == null)
		{
			return null;
		}
		for (int i = 0; i < players.Count; i++)
		{
			PlayerFarming playerFarming = players[i];
			if (playerFarming != null && playerFarming.isLamb == lamb)
			{
				return playerFarming;
			}
		}
		return null;
	}

	public static bool IsRemote(PlayerFarming player)
	{
		if (!MpSession.Active || player == null)
		{
			return false;
		}
		// With 2-4 players every character that is not our own is a puppet driven by a remote machine.
		PlayerFarming local = Local;
		if (local != null)
		{
			return local != player;
		}
		// Even before both players exist, role uniquely determines which character is remote.
		return player.isLamb == MpSession.IsClient;
	}

	public static bool IsRemoteGameObject(GameObject obj)
	{
		if (!MpSession.Active || obj == null)
		{
			return false;
		}
		PlayerFarming remote = Remote;
		if (remote != null)
		{
			return obj == remote.CameraBone || obj == remote.gameObject || obj.transform.IsChildOf(remote.transform);
		}
		PlayerFarming pf = obj.GetComponentInParent<PlayerFarming>(includeInactive: true);
		return pf != null && IsRemote(pf);
	}

	/// <summary>
	/// Immediately prunes the remote player's CameraBone/GameObject from CameraFollowTarget so the
	/// camera never zooms out to frame both players (fixes BUG-11).
	/// </summary>
	public static void PruneRemoteCameraTargets()
	{
		if (!MpSession.Active)
		{
			return;
		}
		PlayerFarming local = Local;
		PlayerFarming remote = Remote;
		if (local == null)
		{
			return;
		}
		CameraFollowTarget cam = GameManager.GetInstance()?.CamFollowTarget ?? CameraFollowTarget.Instance;
		if (cam == null || cam.targets == null)
		{
			return;
		}
		bool removedAny = false;
		bool hasLocal = false;
		GameObject localBone = local.CameraBone != null ? local.CameraBone : local.gameObject;
		for (int i = cam.targets.Count - 1; i >= 0; i--)
		{
			CameraFollowTarget.Target t = cam.targets[i];
			GameObject go = t?.gameObject;
			if (go == null)
			{
				continue;
			}
			if (go == localBone || go == local.gameObject)
			{
				hasLocal = true;
				continue;
			}
			bool isRem = (remote != null && (go == remote.CameraBone || go == remote.gameObject || go.transform.IsChildOf(remote.transform)))
				|| (remote == null && IsRemoteGameObject(go));
			if (isRem)
			{
				cam.targets.RemoveAt(i);
				removedAny = true;
			}
		}
		if (removedAny && !hasLocal && localBone != null)
		{
			cam.AddTarget(localBone, 1f);
		}
	}

	/// <summary>
	/// Clamps a world position strictly inside the current walkable dungeon island or Base ground bounds.
	/// </summary>
	public static Vector3 ClampToWalkableBounds(Vector3 pos, out bool clamped, float inset = 0.75f)
	{
		clamped = false;
		if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y))
		{
			clamped = true;
			pos = Vector3.zero;
		}

		// 1. Dungeon island collider + RoomBounds2D check
		if (GameManager.IsDungeon(PlayerFarming.Location) && BiomeGenerator.Instance != null)
		{
			Vector3 candidate = pos;
			RoomBounds2D roomBounds = DungeonSync.GetActiveRoomBounds();
			if (roomBounds != null && roomBounds.IsValid)
			{
				NetVec3 nv = new NetVec3(candidate.x, candidate.y, candidate.z);
				if (!roomBounds.Contains(nv, inset))
				{
					NetVec3 c = roomBounds.ClampInside(nv, inset);
					candidate = new Vector3(c.X, c.Y, candidate.z);
					clamped = true;
				}
			}

			try
			{
				if (!BiomeGenerator.PointWithinIsland(candidate, out Vector3 closest, checkForObstacles: false))
				{
					Vector3 inward = closest.sqrMagnitude > 1e-4f ? -closest.normalized * Mathf.Max(0.5f, inset) : Vector3.zero;
					Vector3 adjusted = new Vector3(closest.x + inward.x, closest.y + inward.y, candidate.z);
					if (BiomeGenerator.PointWithinIsland(adjusted, out Vector3 closest2, checkForObstacles: false))
					{
						candidate = adjusted;
					}
					else
					{
						candidate = new Vector3(closest2.x * 0.85f, closest2.y * 0.85f, candidate.z);
					}
					clamped = true;
				}
			}
			catch
			{
			}
			return candidate;
		}

		// 2. Base ground validation collider
		if (PlayerFarming.Location == FollowerLocation.Base && BiomeBaseManager.Instance != null && BiomeBaseManager.Instance.GroundValidationCollider != null)
		{
			try
			{
				Vector2 p2 = new Vector2(pos.x, pos.y);
				if (!BiomeBaseManager.Instance.IsPointValid(p2))
				{
					Vector2 closest = BiomeBaseManager.Instance.GetClosestValidPoint(p2);
					Vector2 toCenter = -closest;
					if (toCenter.sqrMagnitude > 1e-4f)
					{
						Vector2 nudged = closest + toCenter.normalized * 0.35f;
						if (BiomeBaseManager.Instance.IsPointValid(nudged))
						{
							closest = nudged;
						}
					}
					clamped = true;
					return new Vector3(closest.x, closest.y, pos.z);
				}
			}
			catch
			{
			}
		}

		return pos;
	}

	public static void EnsureRemoteSlot()
	{
		if (!InPlayableScene)
		{
			MpLog.Warn("no playable scene to spawn the remote player in");
			return;
		}
		CoopManager.Instance.temporaryDisableRemoval = true;
		CoopManager.CoopActive = true;
		if (MpSession.IsClient)
		{
			// A client keeps the host's lamb as its puppet (index 0); its own goat is spawned by the game
			// (LocationManager.PlacePlayer) once CoopActive is set, in slot 1.
			// Extra guests of the same party get local puppets at indices 2..3.
			foreach (KeyValuePair<int, int> pair in PartySync.Layout.LocalByNet)
			{
				int netSlot = pair.Key;
				int localIndex = pair.Value;
				if (netSlot == 0 || localIndex <= 1 || localIndex >= PartySlots.MaxSupportedPlayers)
				{
					continue;
				}
				if (ForSlot(netSlot) != null || (PlayerFarming.players != null && localIndex < PlayerFarming.players.Count && PlayerFarming.players[localIndex] != null))
				{
					continue;
				}
				CoopManager.Instance.SpawnCoopPlayer(localIndex, playEffects: false);
				MpLog.Info($"spawning remote guest puppet as local slot {localIndex} (net slot {netSlot})");
			}
			PruneRemoteCameraTargets();
			return;
		}
		int spawned = 0;
		foreach (RemotePeer peer in MpSession.Peers)
		{
			if (!peer.Joined || peer.Slot == 0)
			{
				continue;
			}
			if (ForSlot(peer.Slot) != null)
			{
				continue;
			}
			// Each connected guest gets its own puppet character in the slot the host assigned.
			CoopManager.Instance.SpawnCoopPlayer(peer.Slot, playEffects: false);
			spawned++;
			MpLog.Info("spawning a remote puppet as slot " + peer.Slot);
		}
		if (spawned == 0)
		{
			MpLog.Info("remote slot already present");
		}
		PruneRemoteCameraTargets();
	}

	public static void ReleaseRemoteSlot()
	{
		if (CoopManager.Instance == null || !CoopManager.CoopActive)
		{
			return;
		}
		AllowRemoval = true;
		try
		{
			CoopManager.Instance.temporaryDisableRemoval = false;
			CoopManager.RemovePlayerFromMenu();
			MpLog.Info("removed the remote player");
		}
		finally
		{
			AllowRemoval = false;
		}
	}
}
