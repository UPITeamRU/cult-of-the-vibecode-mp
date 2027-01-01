using System;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;

namespace COTL_MP_Steam.Sync;

internal static class GoopDoorSync
{
	internal static bool Replaying;

	public static void Register()
	{
		MpSession.Register(MsgId.GoopDoor, OnGate);
	}

	public static void LocalBlocked(string loc)
	{
		if (!Replaying && MpSession.IsHost && MpSession.Connected)
		{
			Send(locked: true, loc);
			MpLog.Info("the goop door went up here ('" + loc + "'); " + MpSession.PeerName + " follows");
		}
	}

	public static void LocalUnblocked()
	{
		if (!Replaying && MpSession.Connected)
		{
			Send(locked: false, "");
			MpLog.Info("the goop door came down here; telling " + MpSession.PeerName);
		}
	}

	private static void Send(bool locked, string loc)
	{
		bool teleporter = DataManager.Instance != null && DataManager.Instance.UnlockBaseTeleporter;
		MpSession.Send(MsgId.GoopDoor, (NetWriter w) =>
		{
			w.WriteBool(locked);
			w.WriteString(loc ?? "");
			w.WriteBool(teleporter);
		}, reliable: true);
	}

	private static void OnGate(NetReader reader)
	{
		bool flag = reader.ReadBool();
		string text = reader.ReadString();
		bool flag2 = reader.ReadBool();
		if (!MpSession.Connected || DataManager.Instance == null || (flag && !MpSession.IsClient))
		{
			return;
		}
		Replaying = true;
		try
		{
			if (flag)
			{
				BaseGoopDoor.BlockGoopDoor(text);
				MpLog.Info(MpSession.PeerName + "'s goop door is up ('" + text + "'); matching it");
				return;
			}
			BaseGoopDoor.UnblockGoopDoor();
			if (flag2)
			{
				DataManager.Instance.UnlockBaseTeleporter = true;
			}
			MpLog.Info(MpSession.PeerName + " cleared what was holding the goop door; opening ours");
		}
		catch (Exception ex)
		{
			MpLog.Warn("matching the goop door: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	public static void Diagnose()
	{
		DataManager instance = DataManager.Instance;
		if (instance != null)
		{
			MpLog.Info("goop door gates at load: " + $"locked={instance.BaseGoopDoorLocked} loc='{instance.BaseGoopDoorLoc}' " + $"onboardingFinished={instance.OnboardingFinished} inTutorial={instance.InTutorial} " + $"firstIndoctrinate={instance.Tutorial_First_Indoctoring} " + $"recruitsWaiting={instance.Followers_Recruit.Count} killedBosses={instance.KilledBosses.Count} " + $"teleporter={instance.UnlockBaseTeleporter} building={instance.AllowBuilding} " + string.Format("declareDoctrine={0} ", ObjectiveManager.GroupExists("Objectives/GroupTitles/DeclareDoctrine")) + string.Format("temple={0} ", ObjectiveManager.GroupExists("Objectives/GroupTitles/Temple")) + string.Format("goToDungeon={0} ", ObjectiveManager.GroupExists("Objectives/GroupTitles/GoToDungeon")) + string.Format("bonesAndRitual={0} ", ObjectiveManager.GroupExists("Objectives/GroupTitles/BonesAndRitual")) + $"objectives={instance.Objectives.Count}");
		}
	}

	public static void ForceOpen()
	{
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		Replaying = true;
		try
		{
			int count = BaseGoopDoor.doorUpContributors.Count;
			BaseGoopDoor.doorUpContributors.Clear();
			BaseGoopDoor.LockDoor = false;
			instance.BaseGoopDoorLocked = false;
			instance.BaseGoopDoorLoc = "";
			instance.UnlockBaseTeleporter = true;
			if (instance.OnboardingFinished)
			{
				instance.AllowBuilding = true;
			}
			BaseGoopDoor.DoorDown();
			MpLog.Info($"forced the goop door down ({count} stale holder(s)), unlocked the teleporter and building");
		}
		catch (Exception ex)
		{
			MpLog.Warn("opening the goop door: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
		if (MpSession.Connected)
		{
			Send(locked: false, "");
		}
	}
}
