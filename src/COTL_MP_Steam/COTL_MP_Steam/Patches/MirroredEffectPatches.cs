using System;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using UnityEngine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class MirroredEffectPatches
{
	private readonly struct EffectEntry
	{
		public readonly string TypeName;

		public readonly string MethodName;

		public readonly Type[] ParamTypes;

		public EffectEntry(string typeName, string methodName, Type[] paramTypes)
		{
			TypeName = typeName;
			MethodName = methodName;
			ParamTypes = paramTypes;
		}
	}

	private static readonly EffectEntry[] Entries = new EffectEntry[14]
	{
		new EffectEntry("Projectile", "OnEnable", Type.EmptyTypes),
		new EffectEntry("Projectile", "Start", Type.EmptyTypes),
		new EffectEntry("Projectile", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("Tentacle", "OnEnable", Type.EmptyTypes),
		new EffectEntry("Tentacle", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("MortarBomb", "OnEnable", Type.EmptyTypes),
		new EffectEntry("MortarBomb", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("MegaSlash", "OnEnable", Type.EmptyTypes),
		new EffectEntry("MegaSlash", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("BlastPush", "Start", Type.EmptyTypes),
		new EffectEntry("BlastPush", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("BarrierAbility", "Setup", new Type[5]
		{
			typeof(GameObject),
			typeof(float),
			typeof(float),
			typeof(float),
			typeof(float)
		}),
		new EffectEntry("BarrierAbility", "SetOwner", new Type[1] { typeof(GameObject) }),
		new EffectEntry("Vortex", "Start", Type.EmptyTypes)
	};

	private static IEnumerable<MethodBase> TargetMethods()
	{
		HashSet<MethodBase> seen = new HashSet<MethodBase>();
		for (int i = 0; i < Entries.Length; i++)
		{
			EffectEntry entry = Entries[i];
			Type type = AccessTools.TypeByName(entry.TypeName);
			if (!(type == null) && typeof(Component).IsAssignableFrom(type))
			{
				MethodInfo methodInfo = AccessTools.Method(type, entry.MethodName, entry.ParamTypes);
				if (methodInfo != null && seen.Add(methodInfo))
				{
					yield return methodInfo;
				}
			}
		}
	}

	[HarmonyPrefix]
	private static void MirroredEffectAppearing(Component __instance)
	{
		VisualSync.MarkIfMirroring(__instance);
	}

	[HarmonyPostfix]
	private static void MirroredEffectAppeared(Component __instance)
	{
		VisualSync.EffectAppeared(__instance);
	}
}
