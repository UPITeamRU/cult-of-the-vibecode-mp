using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class DayTimeSync
{
	private const float Interval = 1f;

	private const float SmoothTolerance = 0.75f;

	private const float HardSnapTolerance = 6f;

	private const float DayLength = 1200f;

	private const float PhaseLength = 240f;

	private const float WrapWindow = 30f;

	private static float _next;

	private static float _nextReport;

	public static void Register()
	{
		MpSession.Register(MsgId.DayTime, OnTime);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_next = 0f;
			_nextReport = 0f;
		};
	}

	private static void Tick()
	{
		if (!MpSession.IsHost || !MpSession.Connected || Time.unscaledTime < _next)
		{
			return;
		}
		_next = Time.unscaledTime + Interval;
		DataManager instance = DataManager.Instance;
		if (instance != null)
		{
			float time = instance.CurrentGameTime;
			int day = instance.CurrentDayIndex;
			byte phase = (byte)instance.CurrentPhaseIndex;
			int location = (int)PlayerFarming.Location;
			WeatherSystemController instance2 = WeatherSystemController.Instance;
			byte weatherType = (byte)((instance2 != null) ? ((byte)instance2.CurrentWeatherType) : 0);
			// WeatherStrength.Dusting is -1; transmit as signed byte so it never turns into 255 on the guest.
			byte weatherStrength = (instance2 != null) ? WeatherWire.EncodeStrength((int)instance2.CurrentWeatherStrength) : (byte)0;
			bool hasWeather = instance2 != null;
			MpSession.Send(MsgId.DayTime, (NetWriter w) =>
			{
				w.WriteFloat(time);
				w.WriteInt(day);
				w.WriteByte(phase);
				w.WriteInt(location);
				w.WriteBool(hasWeather);
				w.WriteByte(weatherType);
				w.WriteByte(weatherStrength);
			}, reliable: false);
		}
	}

	private static void OnTime(NetReader reader)
	{
		float num = reader.ReadFloat();
		int num2 = reader.ReadInt();
		int num3 = reader.ReadByte();
		int location = reader.ReadInt();
		bool flag = reader.ReadBool();
		byte type = reader.ReadByte();
		sbyte strength = WeatherWire.DecodeStrength(reader.ReadByte());
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		GuestMirror.HostLocationIs(location);
		if (flag)
		{
			GuestMirror.HostWeatherIs(type, strength);
		}
		DataManager instance = DataManager.Instance;
		if (instance == null)
		{
			return;
		}
		int num4 = num2 - instance.CurrentDayIndex;
		if (num4 == 1 && instance.CurrentGameTime < 1200f)
		{
			instance.CurrentGameTime = 1200f + num;
			MpLog.Info($"the host started day {num2}; letting this clock run into it");
		}
		else
		{
			if (num4 == -1 && num >= 1170f)
			{
				return;
			}
			if (num4 != 0)
			{
				MpLog.Info($"day {instance.CurrentDayIndex} (phase {instance.CurrentPhaseIndex}) here but {num2} (phase {num3}) on the host; following the host");
				instance.CurrentDayIndex = num2;
				instance.CurrentGameTime = num;
				instance.CurrentPhaseIndex = num3;
				return;
			}
			float num5 = num - instance.CurrentGameTime;
			float absDrift = Mathf.Abs(num5);
			if (absDrift > HardSnapTolerance)
			{
				instance.CurrentGameTime = num;
				if (Time.unscaledTime >= _nextReport)
				{
					_nextReport = Time.unscaledTime + 30f;
					MpLog.Info(string.Format("the clock here was {0:0.#} {1} the host's; matched it", absDrift, (num5 > 0f) ? "behind" : "ahead of"));
				}
			}
			else if (absDrift > SmoothTolerance)
			{
				// BUG-19: Gently converge small drift each tick so Guest clock stays tightly locked without jarring jumps
				instance.CurrentGameTime = Mathf.Lerp(instance.CurrentGameTime, num, 0.5f);
			}
			int num6 = Mathf.Clamp((int)(instance.CurrentGameTime / 240f), 0, 4);
			if (instance.CurrentPhaseIndex > num6 && instance.CurrentPhaseIndex > num3)
			{
				MpLog.Info($"phase {instance.CurrentPhaseIndex} here was ahead of the clock; took the host's phase {num3}");
				instance.CurrentPhaseIndex = num3;
			}
		}
	}
}
