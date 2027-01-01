using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class SimPauseSync
{
	private const float ResendSeconds = 10f;

	private const float DebounceSeconds = 0.3f;

	private static bool _applying;

	private static bool _followed;

	private static bool _sent;

	private static bool _sentPaused;

	private static float _nextResend;

	private static float _nextChangeSend;

	public static void Register()
	{
		MpSession.Register(MsgId.SimPause, OnPause);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_sent = false;
			if (_followed)
			{
				_followed = false;
				if (SimulationManager.IsPaused)
				{
					Apply(paused: false);
				}
			}
		};
	}

	public static bool Allow()
	{
		if (!_applying && MpSession.IsClient)
		{
			return !MpSession.Connected;
		}
		return true;
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		bool paused = SimulationManager.IsPaused;
		float unscaledTime = Time.unscaledTime;
		if (_sent && paused == _sentPaused && unscaledTime < _nextResend)
		{
			return;
		}
		if (_sent && paused != _sentPaused && unscaledTime < _nextChangeSend)
		{
			return;
		}
		_sent = true;
		_sentPaused = paused;
		_nextResend = unscaledTime + ResendSeconds;
		_nextChangeSend = unscaledTime + DebounceSeconds;
		MpSession.Send(MsgId.SimPause, (NetWriter w) =>
		{
			w.WriteBool(paused);
		}, reliable: true);
	}

	private static void OnPause(NetReader reader)
	{
		bool flag = reader.ReadBool();
		if (MpSession.IsClient && MpSession.Connected)
		{
			_followed = true;
			if (SimulationManager.IsPaused != flag)
			{
				Apply(flag);
				Diagnostics.Count(flag ? "simpause-on" : "simpause-off");
			}
		}
	}

	internal static void SetPausedLocal(bool paused)
	{
		Apply(paused);
	}

	private static void Apply(bool paused)
	{
		_applying = true;
		try
		{
			if (paused)
			{
				SimulationManager.Pause();
			}
			else
			{
				SimulationManager.UnPause();
			}
		}
		finally
		{
			_applying = false;
		}
	}
}
