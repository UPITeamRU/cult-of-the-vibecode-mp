using System.Collections.Generic;
using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class RoomRandom
{
	private static readonly Dictionary<object, Random.State> Streams = new Dictionary<object, Random.State>();

	private static readonly Dictionary<object, Random.State> Borrowed = new Dictionary<object, Random.State>();

	private static readonly Queue<int> PendingSeeds = new Queue<int>();

	public static void RoomStarting(int seed)
	{
		if (MpSession.Active)
		{
			PendingSeeds.Enqueue(seed);
		}
	}

	public static void Enter(object routine)
	{
		if (routine == null || !MpSession.Active)
		{
			return;
		}
		if (!Streams.TryGetValue(routine, out var value))
		{
			if (PendingSeeds.Count == 0)
			{
				return;
			}
			int seed = PendingSeeds.Dequeue();
			Random.State state = Random.state;
			Random.InitState(seed);
			value = Random.state;
			Random.state = state;
			Streams[routine] = value;
		}
		Borrowed[routine] = Random.state;
		Random.state = value;
	}

	public static void Exit(object routine)
	{
		if (routine != null && Borrowed.TryGetValue(routine, out var value))
		{
			Streams[routine] = Random.state;
			Borrowed.Remove(routine);
			Random.state = value;
		}
	}

	public static void Finished(object routine)
	{
		if (routine != null)
		{
			Streams.Remove(routine);
			Borrowed.Remove(routine);
		}
	}

	public static void Reset()
	{
		Streams.Clear();
		Borrowed.Clear();
		PendingSeeds.Clear();
	}
}
