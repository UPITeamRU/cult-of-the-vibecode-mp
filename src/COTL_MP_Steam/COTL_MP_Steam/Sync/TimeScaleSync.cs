using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Lamb.UI;
using Map;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class TimeScaleSync
{
	private const float HoldSeconds = 0.25f;

	private const float HitStopGraceSeconds = 0.2f;

	private const float Epsilon = 0.001f;

	private static float _local = 1f;

	private static float _remote = 1f;

	private static float _applied = float.NaN;

	private static float _lastSent = 1f;

	private static float _candidate = 1f;

	private static float _candidateSince;

	private static float _zeroSince = -1f;

	public static bool SharedPause { get; private set; }

	public static bool PausedByPeer => _remote <= 0.001f;

	public static void Register()
	{
		MpSession.Register(MsgId.TimeScale, OnRemote);
		MpSession.OnLateTick += Tick;
		MpSession.OnStopped += Reset;
	}

	public static void SetSharedPause(bool on)
	{
		if (MpSession.Connected)
		{
			SharedPause = on;
			MpSession.Say(on ? "game paused for both players" : "game resumed");
		}
	}

	private static void Tick()
	{
		float unscaledTime = Time.unscaledTime;
		float timeScale = Time.timeScale;
		bool flag = timeScale <= 0.001f;
		if (flag)
		{
			if (_zeroSince < 0f)
			{
				_zeroSince = unscaledTime;
			}
		}
		else
		{
			_zeroSince = -1f;
		}
		bool flag2 = SharedPause || MapOpen() || EditorSync.PausesTime;
		if (float.IsNaN(_applied) || !Same(timeScale, _applied))
		{
			float local;
			if (flag)
			{
				local = (flag2 ? 0f : 1f);
			}
			else
			{
				local = timeScale;
			}
			_local = local;
		}
		if (flag2)
		{
			_local = 0f;
		}
		else if (_local <= 0.001f)
		{
			_local = 1f;
		}
		float num = Effective();
		if ((!flag || flag2 || !(_remote > 0.001f) || !(unscaledTime - _zeroSince < 0.2f)) && !Same(Time.timeScale, num))
		{
			Time.timeScale = num;
		}
		_applied = num;
		if (!Same(_local, _candidate))
		{
			_candidate = _local;
			_candidateSince = unscaledTime;
		}
		else if (!Same(_candidate, _lastSent) && MpSession.Connected && !(unscaledTime - _candidateSince < 0.25f))
		{
			_lastSent = _candidate;
			MpSession.Send(MsgId.TimeScale, (NetWriter w) =>
			{
				w.WriteFloat(_candidate);
			}, reliable: true);
		}
	}

	private static bool MapOpen()
	{
		MapManager instance = MapManager.Instance;
		if (instance == null)
		{
			return false;
		}
		UIAdventureMapOverlayController adventureMapInstance = instance._adventureMapInstance;
		if ((Object)(object)adventureMapInstance != null)
		{
			return adventureMapInstance.IsShowing;
		}
		return false;
	}

	private static float Effective()
	{
		float num = Mathf.Min(_local, _remote);
		if (num < 1f)
		{
			return num;
		}
		if (!MpSession.IsHost)
		{
			return _remote;
		}
		return _local;
	}

	private static void OnRemote(NetReader reader)
	{
		float num = Mathf.Max(0f, reader.ReadFloat());
		bool flag = _remote <= 0.001f;
		bool flag2 = num <= 0.001f;
		_remote = num;
		if (flag2 && !flag)
		{
			MpSession.Say(MpSession.PeerName + " paused the game");
		}
		else if (!flag2 & flag)
		{
			MpSession.Say(MpSession.PeerName + " resumed the game");
		}
		else if (!Same(num, 1f))
		{
			MpLog.Info($"{MpSession.PeerName} runs at {num:0.##}x");
		}
	}

	private static void Reset()
	{
		if (!float.IsNaN(_applied) && Time.timeScale <= 0.001f)
		{
			Time.timeScale = 1f;
		}
		SharedPause = false;
		_remote = 1f;
		_local = 1f;
		_applied = float.NaN;
		_lastSent = 1f;
		_candidate = 1f;
		_zeroSince = -1f;
	}

	private static bool Same(float a, float b)
	{
		return Mathf.Abs(a - b) < 0.001f;
	}
}
