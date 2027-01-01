using System;
using System.Runtime.CompilerServices;
using COTL_API.CustomSkins;
using CustomSpineLoader;
using CustomSpineLoader.SpineLoaderHelper;

namespace COTL_MP_Steam.Sync;

internal static class TweakerBridge
{
	private static int _mirroredSlot = -1;

	private static int _seatBefore = int.MinValue;

	private const int NoSeat = int.MinValue;

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void LocalLook(out string spineKey, out string fleece)
	{
		int localIndex = Slots.LocalIndex;
		spineKey = PlayerSpineLoader.ActiveSpineKey(localIndex) ?? "";
		int fleeceIndex = PlayerSpineLoader.GetFleeceIndex(localIndex);
		fleece = ((fleeceIndex >= 0 && fleeceIndex < PlayerSpineLoader.FleeceRotation.Count) ? PlayerSpineLoader.FleeceRotation[fleeceIndex] : "");
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void ApplyRemote(string spineKey, string fleece)
	{
		if (Slots.Remote == null)
		{
			return;
		}
		if (string.IsNullOrEmpty(spineKey))
		{
			ApplyFleece(Slots.RemoteIndex, fleece);
			return;
		}
		PlayerSpineLoader.EnsureLoaded(spineKey, (Action)(() =>
		{
			PlayerFarming remote = Slots.Remote;
			if (!(remote == null))
			{
				int remoteIndex = Slots.RemoteIndex;
				if (SwapSpine(remote, remoteIndex, spineKey))
				{
					MpLog.Info($"applied peer's spine '{spineKey}' to slot {remoteIndex}");
				}
				else
				{
					MpLog.Info("peer's spine '" + spineKey + "' is not installed here; showing the vanilla look");
				}
				ApplyFleece(remoteIndex, fleece);
			}
		}), false);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static bool SwapSpine(PlayerFarming player, int slot, string spineKey)
	{
		if (PlayerSpineLoader.ActiveSpineKey(slot) != spineKey)
		{
			bool flag = !CoopManager.CoopActive || slot != 1;
			PlayerFarming instance = PlayerFarming.Instance;
			if (flag)
			{
				PlayerFarming.Instance = player;
			}
			try
			{
				CustomSkinManager.ChangeSelectedPlayerSpine(spineKey, slot);
			}
			finally
			{
				if (flag)
				{
					PlayerFarming.Instance = instance;
				}
			}
			if (PlayerSpineLoader.ActiveSpineKey(slot) != spineKey)
			{
				return false;
			}
			PlayerPuppet.Relock(player);
		}
		player.SetSkin();
		return true;
	}

	private static void ApplyFleece(int slot, string fleece)
	{
		if (CustomSpineLoader.Plugin.TransmogOn(slot))
		{
			int num = (string.IsNullOrEmpty(fleece) ? (-1) : PlayerSpineLoader.FleeceRotation.IndexOf(fleece));
			if (num < 0 && !string.IsNullOrEmpty(fleece))
			{
				MpLog.Info("peer's fleece '" + fleece + "' is not installed here; showing the vanilla fleece");
			}
			RememberSeat(slot);
			SetSeatIndex(slot, num);
			if (num >= 0)
			{
				PlayerSpineLoader.ApplyFleece(slot, num, false);
			}
		}
	}

	private static void RememberSeat(int slot)
	{
		if (_mirroredSlot != slot)
		{
			StopMirroringFleece();
			_mirroredSlot = slot;
			_seatBefore = SeatIndex(slot);
		}
	}

	private static int SeatIndex(int slot)
	{
		int[] fleeceIndexes = PlayerSpineLoader.FleeceIndexes;
		if (fleeceIndexes == null || slot < 0 || slot >= fleeceIndexes.Length)
		{
			return int.MinValue;
		}
		return fleeceIndexes[slot];
	}

	private static void SetSeatIndex(int slot, int index)
	{
		int[] fleeceIndexes = PlayerSpineLoader.FleeceIndexes;
		if (fleeceIndexes != null && slot >= 0 && slot < fleeceIndexes.Length)
		{
			fleeceIndexes[slot] = index;
		}
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public static void StopMirroringFleece()
	{
		if (_mirroredSlot >= 0)
		{
			if (_seatBefore != int.MinValue)
			{
				SetSeatIndex(_mirroredSlot, _seatBefore);
			}
			_mirroredSlot = -1;
			_seatBefore = int.MinValue;
		}
	}
}
