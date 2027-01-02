using System;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// The host alone runs GiveOfferingIE/UnlockSnowIE: these charge the inventory,
// pause simulation, replace follower tasks and grant decorations. Only mirror
// their presentation. Dialogue and camera release use the shared cutscene path.
[HarmonyPatch]
internal static class WoolhavenSync
{
	internal const byte CutsceneOp = 11;
	private enum Phase : byte { Offering, FirstSnow, End }
	private static uint _epoch;
	private static float _until;
	private static bool _snowShown;
	internal static int SnowEvents { get; private set; }
	internal static bool Presenting => _epoch == MpSession.RoomEpoch && Time.unscaledTime < _until &&
		PlayerFarming.Location == FollowerLocation.Base;

	internal static void Reset()
	{
		_until = 0;
		SnowEvents = 0;
	}

	private static void Start()
	{
		_epoch = MpSession.RoomEpoch;
		_until = Time.unscaledTime + 45f;
		_snowShown = false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_DLCShrine), "GiveOfferingIE")]
	private static void Begin(Interaction_DLCShrine __instance)
	{
		if (!MpSession.IsHost || !MpSession.Connected || __instance.IN_DUNGEON ||
			PlayerFarming.Location != FollowerLocation.Base || DataManager.Instance.YngyaOffering != 0) return;
		Start();
		CutsceneSync.OpenShared("Woolhaven first offering");
		Send(Phase.Offering);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Interaction_DLCShrine), "UnlockSnowIE")]
	private static void Committed()
	{
		if (!MpSession.IsHost || !MpSession.Connected || !Presenting) return;
		InventorySync.MarkDirty();
		ProgressSync.PushNow();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(WeatherSystemController), "SetWeather", new[] { typeof(WeatherSystemController.WeatherType),
		typeof(WeatherSystemController.WeatherStrength), typeof(float), typeof(bool), typeof(bool) })]
	private static void Snow(WeatherSystemController.WeatherType weatherType)
	{
		if (!MpSession.IsHost || !MpSession.Connected || !Presenting || DataManager.Instance.YngyaOffering != 1 ||
			_snowShown || weatherType != WeatherSystemController.WeatherType.Snowing) return;
		_snowShown = true;
		SnowEvents++;
		Send(Phase.FirstSnow);
	}

	internal static void HostEnd()
	{
		if (!MpSession.IsHost || !Presenting) return;
		_until = 0;
		Send(Phase.End);
	}

	private static void Send(Phase phase)
	{
		MpSession.Send(MsgId.Cutscene, w =>
		{
			w.WriteByte(CutsceneOp);
			w.WriteUInt(_epoch);
			w.WriteByte((byte)phase);
		}, reliable: true);
	}

	internal static void Receive(NetReader reader)
	{
		uint epoch = reader.ReadUInt();
		var phase = (Phase)reader.ReadByte();
		if (!MpSession.IsClient || !MpSession.Connected || epoch != MpSession.RoomEpoch ||
			PlayerFarming.Location != FollowerLocation.Base || DataManager.Instance == null) return;
		if (phase == Phase.End)
		{
			_until = 0;
			return;
		}
		if (!DataManager.Instance.MAJOR_DLC) return;
		if (phase == Phase.Offering)
		{
			Start();
			var shrine = Interaction_DLCShrine.Instance;
			var host = Slots.ForSlot(0);
			if (shrine == null || shrine.IN_DUNGEON || host == null || shrine.Offerings.Count == 0) return;
			var cost = shrine.Offerings[0];
			for (int i = 0; i < cost.quantity; i++)
				ResourceCustomTarget.Create(shrine.gameObject, host.transform.position, (InventoryItem.ITEM_TYPE)cost.type, null);
		}
		else if (phase == Phase.FirstSnow && Presenting && !_snowShown && WeatherSystemController.Instance != null)
		{
			_snowShown = true;
			SnowEvents++;
			WeatherSystemController.Instance.SetWeather(WeatherSystemController.WeatherType.Snowing,
				WeatherSystemController.WeatherStrength.Dusting, 0f);
			if (Features.On(Feature.Conversations) && TownCentre.Instance != null)
				GameManager.GetInstance().OnConversationNext(TownCentre.Instance.Centre.gameObject, 7f);
			AudioManager.Instance.PlayOneShot("event:/dlc/env/yngya_shrine/base_building_giveoffering_first_frost",
				Slots.Local != null ? Slots.Local.transform.position : Vector3.zero);
			MpLog.Info("Woolhaven first snow received");
		}
	}

	internal static void RefreshShrine()
	{
		var shrine = Interaction_DLCShrine.Instance;
		var data = DataManager.Instance;
		if (shrine == null || shrine.IN_DUNGEON || data == null || !data.MAJOR_DLC ||
			PlayerFarming.Location != FollowerLocation.Base) return;
		shrine.gameObject.SetActive(data.RevealedBaseYngyaShrine && !data.DisableYngyaShrine);
		if (shrine.isActiveAndEnabled)
			AccessTools.Method(typeof(Interaction_DLCShrine), "OnDLCsAuthenticated").Invoke(shrine, null);
	}
}
