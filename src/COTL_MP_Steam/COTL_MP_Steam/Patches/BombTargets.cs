using System.Collections.Generic;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

internal static class BombTargets
{
	private const float Radius = 2.5f;

	private const float Seconds = 10f;

	private static readonly List<KeyValuePair<Vector3, float>> Recent = new List<KeyValuePair<Vector3, float>>();

	public static void Remember(Vector3 target)
	{
		if (MpSession.IsHost && MpSession.Connected)
		{
			Prune();
			Recent.Add(new KeyValuePair<Vector3, float>(target, Time.unscaledTime + 10f));
		}
	}

	public static bool Claims(Vector3 position)
	{
		Prune();
		foreach (KeyValuePair<Vector3, float> item in Recent)
		{
			if ((item.Key - position).sqrMagnitude <= 6.25f)
			{
				return true;
			}
		}
		return false;
	}

	private static void Prune()
	{
		float unscaledTime = Time.unscaledTime;
		for (int num = Recent.Count - 1; num >= 0; num--)
		{
			if (Recent[num].Value < unscaledTime)
			{
				Recent.RemoveAt(num);
			}
		}
	}
}
