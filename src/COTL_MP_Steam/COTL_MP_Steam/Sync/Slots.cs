using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using MMBiomeGeneration;
using MMTools;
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
	public static List<PlayerFarming> RemotePlayers(List<PlayerFarming> buffer = null)
	{
		List<PlayerFarming> result = buffer ?? new List<PlayerFarming>(PartySlots.MaxSupportedPlayers - 1);
		result.Clear();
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
		foreach (PlayerFarming remote in PlayerFarming.players)
		{
			if (remote != null && remote.CameraBone == obj) return IsRemote(remote);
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
			if (IsRemoteGameObject(go))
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

		RoomBounds2D bounds = WalkableRoom.Current();
		if (bounds == null || !bounds.IsValid) return pos;
		NetVec3 safe = bounds.ClampInside(new NetVec3(pos.x, pos.y, pos.z), inset);
		clamped |= safe.X != pos.x || safe.Y != pos.y;
		return new Vector3(safe.X, safe.Y, pos.z);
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
			// SpawnCoopPlayer starts WaitTillPlayersRady. Wait here instead, so that
			// another tick cannot enqueue a duplicate spawn while a cutscene blocks it.
			PlayerFarming main = PlayerFarming.Instance;
			if (PlayerFarming.playersCount < 2 || main.state == null || main.GoToAndStopping ||
				main.state.CURRENT_STATE == StateMachine.State.InActive || LetterBox.IsPlaying ||
				MMConversation.isPlaying || MMTransition.IsPlaying) return;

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
			// Vanilla's menu path only removes the first goat.
			for (int i = PlayerFarming.players.Count - 1; i >= 2; i--)
			{
				PlayerFarming extra = PlayerFarming.players[i];
				if (extra != null) CoopManager.Instance.RemoveCoopPlayer(extra, instant: true, withDelay: false);
			}
			CoopManager.RemovePlayerFromMenu();
			MpLog.Info("removed the remote player");
		}
		finally
		{
			AllowRemoval = false;
		}
	}
}
