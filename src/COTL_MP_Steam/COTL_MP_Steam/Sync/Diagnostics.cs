using System.Collections.Generic;
using System.Text;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class Diagnostics
{
	private const float ReportInterval = 60f;

	private static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();

	private static float _nextReport;

	private static int _reported;

	public static void Register()
	{
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			Report("session over");
			Counts.Clear();
			_reported = 0;
		};
	}

	public static int Overrides(PlayerFarming player)
	{
		if (!(player != null) || !(player.Spine != null) || player.Spine.CustomMaterialOverride == null)
		{
			return -1;
		}
		return player.Spine.CustomMaterialOverride.Count;
	}

	public static void Count(string what, int by = 1)
	{
		Counts.TryGetValue(what, out var value);
		Counts[what] = value + by;
	}

	private static void Tick()
	{
		if (MpSession.Connected && !(Time.unscaledTime < _nextReport))
		{
			_nextReport = Time.unscaledTime + 60f;
			Report("so far");
		}
	}

	private static void Report(string when)
	{
		int num = 0;
		foreach (KeyValuePair<string, int> count in Counts)
		{
			num += count.Value;
		}
		if (num == 0 || num == _reported)
		{
			return;
		}
		_reported = num;
		List<string> list = new List<string>(Counts.Keys);
		list.Sort();
		StringBuilder stringBuilder = new StringBuilder();
		foreach (string item in list)
		{
			if (stringBuilder.Length > 0)
			{
				stringBuilder.Append(", ");
			}
			stringBuilder.Append(item).Append(' ').Append(Counts[item]);
		}
		MpLog.Info($"[boss report, {when}] {stringBuilder}");
	}
}
