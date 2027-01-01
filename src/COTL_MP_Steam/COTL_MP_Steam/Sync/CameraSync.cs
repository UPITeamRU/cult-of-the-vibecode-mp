using System;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;

namespace COTL_MP_Steam.Sync;

internal static class CameraSync
{
	private static bool _replaying;

	public static void Register()
	{
		MpSession.Register(MsgId.CameraShake, OnShake);
	}

	public static void LocalShake(float intensityMin, float intensityMax, float duration, bool stackShakes)
	{
		if (!_replaying && MpSession.IsHost && MpSession.Connected && !(duration <= 0f) && !(duration > 30f))
		{
			Diagnostics.Count("shake-sent");
			MpSession.Send(MsgId.CameraShake, (NetWriter w) =>
			{
				w.WriteFloat(intensityMin);
				w.WriteFloat(intensityMax);
				w.WriteFloat(duration);
				w.WriteBool(stackShakes);
			}, reliable: true);
		}
	}

	private static void OnShake(NetReader reader)
	{
		float intensityMin = reader.ReadFloat();
		float intensityMax = reader.ReadFloat();
		float duration = reader.ReadFloat();
		bool stackShakes = reader.ReadBool();
		if (!MpSession.IsClient || CameraManager.instance == null)
		{
			return;
		}
		Diagnostics.Count("shake-shown");
		_replaying = true;
		try
		{
			CameraManager.instance.ShakeCameraForDuration(intensityMin, intensityMax, duration, stackShakes);
		}
		catch (Exception ex)
		{
			MpLog.Warn("mirroring a camera shake: " + ex.Message);
		}
		finally
		{
			_replaying = false;
		}
	}
}
