using BepInEx.Bootstrap;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class LookSync
{
	private const string TweakerGuid = "InfernoDragon0.cotl.CustomSpineLoader";

	private const float CheckInterval = 1f;

	private static float _nextCheck;

	private static string _lastSent;

	public static bool Available => Chainloader.PluginInfos.ContainsKey("InfernoDragon0.cotl.CustomSpineLoader");

	public static void Register()
	{
		MpSession.Register(MsgId.Look, OnLook);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_lastSent = null;
			if (Available)
			{
				TweakerBridge.StopMirroringFleece();
			}
		};
	}

	private static void Tick()
	{
		if (!Available || !MpSession.Connected || Slots.Local == null || Time.unscaledTime < _nextCheck)
		{
			return;
		}
		_nextCheck = Time.unscaledTime + 1f;
		TweakerBridge.LocalLook(out var spineKey, out var fleece);
		string text = spineKey + "|" + fleece;
		if (!(text == _lastSent))
		{
			_lastSent = text;
			MpSession.Send(MsgId.Look, (NetWriter w) =>
			{
				w.WriteString(spineKey);
				w.WriteString(fleece);
			}, reliable: true);
			MpLog.Info("sent look: spine '" + spineKey + "', fleece '" + fleece + "'");
		}
	}

	private static void OnLook(NetReader reader)
	{
		string spineKey = reader.ReadString();
		string fleece = reader.ReadString();
		if (!Available)
		{
			MpLog.Info("peer uses a custom look but CultTweaker is not installed here");
		}
		else
		{
			TweakerBridge.ApplyRemote(spineKey, fleece);
		}
	}
}
