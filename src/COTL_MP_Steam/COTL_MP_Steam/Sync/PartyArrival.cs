using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// Observe accepted post-placement snapshots. No new packets or simulation pause.
internal static class PartyArrival
{
	private static ArrivalWindow _window = new ArrivalWindow();
	private static int _seconds, _missing;
	internal static string Status { get; private set; } = "";
	internal static bool Waiting => _window.Waiting && MpSession.Connected &&
		_window.Epoch == MpSession.RoomEpoch && Time.realtimeSinceStartup < _window.Deadline;

	internal static void Reset()
	{
		_window = new ArrivalWindow();
		Status = "";
	}

	internal static int Members()
	{
		int mask = 1;
		if (MpSession.IsHost)
		{
			foreach (var peer in MpSession.Peers)
				if (peer.Joined) mask |= 1 << peer.Slot;
		}
		else
		{
			foreach (var entry in PartySync.Layout.LocalByNet) mask |= 1 << entry.Key;
		}
		return mask;
	}

	internal static void Observe(uint epoch, int slot, byte state)
	{
		if (state != (byte)StateMachine.State.InActive) _window.Observe(epoch, slot);
	}

	internal static void Tick(PlayerFarming local)
	{
		float now = Time.realtimeSinceStartup;
		uint epoch = MpSession.RoomEpoch;
		if (_window.Epoch != epoch)
		{
			_window.Begin(epoch, now);
			_seconds = -1;
		}
		if (!_window.Waiting) return;
		int expected = Members();
		if (local.state != null) Observe(epoch, Slots.LocalIndex, (byte)local.state.CURRENT_STATE);
		_window.Update(expected, now);
		int missing = expected & ~_window.Seen;
		if (!_window.Waiting)
		{
			Status = "";
			if (missing != 0) MpLog.Warn($"party arrival timeout epoch={epoch} missingMask={missing}");
			else
			{
				MpLog.Info($"party arrived epoch={epoch} mask={expected}");
				if (MpSession.IsClient && Slots.LocalIndex >= 2 && NetRunner.Instance != null &&
					GameManager.IsDungeon(PlayerFarming.Location))
					NetRunner.Instance.StartCoroutine(DungeonSync.SeparateStackedGuest(local, epoch));
			}
			return;
		}
		int seconds = Mathf.CeilToInt(_window.Deadline - now);
		if (_seconds == seconds && _missing == missing) return;
		_seconds = seconds;
		_missing = missing;
		int total = 0, ready = 0;
		for (int bits = expected; bits != 0; bits &= bits - 1) total++;
		for (int bits = expected & _window.Seen; bits != 0; bits &= bits - 1) ready++;
		Status = $"\nSync {ready}/{total} · {seconds}s";
	}
}
