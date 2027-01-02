using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using Spine;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class EnemyPatches
{
	private static bool IsPuppetCollider(ColliderEvents colliderEvents)
	{
		if (!MpSession.Connected || colliderEvents == null)
		{
			return false;
		}
		UnitObject unit = colliderEvents.GetComponentInParent<UnitObject>();
		return unit != null && (EnemySync.IsPuppet(unit) || AllySync.IsPuppet(unit));
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "Awake")]
	private static void SuppressGuestModifierRoll(UnitObject __instance, out bool __state)
	{
		__state = false;
		if (__instance == null || !__instance.CanHaveModifier || __instance.GetComponent<PlayerFarming>() != null)
		{
			return;
		}
		if ((MpSession.IsClient && MpSession.Connected) || AllySync.IsSpawningPuppet)
		{
			__state = true;
			__instance.CanHaveModifier = false;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "Awake")]
	private static void RestoreCanHaveModifier(UnitObject __instance, bool __state)
	{
		if (__state && __instance != null)
		{
			__instance.CanHaveModifier = true;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MiniBossController), "Awake")]
	private static void SuppressGuestMiniBossModifierRoll(MiniBossController __instance, out bool __state)
	{
		__state = false;
		if (__instance != null && __instance.cycleModifiers && MpSession.IsClient && MpSession.Connected)
		{
			__state = true;
			__instance.cycleModifiers = false;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MiniBossController), "Awake")]
	private static void RestoreMiniBossCycleModifiers(MiniBossController __instance, bool __state)
	{
		if (__state && __instance != null)
		{
			__instance.cycleModifiers = true;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(DoubleMinibossController), "Awake")]
	private static void SuppressGuestDoubleMiniBossModifierRoll(DoubleMinibossController __instance, out bool __state)
	{
		__state = false;
		if (__instance != null && __instance.cycleModifiers && MpSession.IsClient && MpSession.Connected)
		{
			__state = true;
			__instance.cycleModifiers = false;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(DoubleMinibossController), "Awake")]
	private static void RestoreDoubleMiniBossCycleModifiers(DoubleMinibossController __instance, bool __state)
	{
		if (__state && __instance != null)
		{
			__instance.cycleModifiers = true;
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "OnEnable")]
	private static void MarkPuppetEarly(UnitObject __instance)
	{
		if (__instance == null)
		{
			return;
		}
		if (AllySync.IsSpawningPuppet)
		{
			AllySync.MarkPuppetEarly(__instance);
			return;
		}
		EnemySync.MarkGuestPuppetEarly(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnEnable")]
	private static void Registered(UnitObject __instance)
	{
		EnemySync.OnEnemyEnabled(__instance);
		AllySync.OnUnitEnabled(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnDisable")]
	private static void Unregistered(UnitObject __instance)
	{
		if (__instance == null)
		{
			return;
		}
		EnemySync.OnEnemyDisabled(__instance);
		AllySync.OnUnitDisabled(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "OnHit")]
	private static bool SuppressPuppetBaseOnHit(UnitObject __instance)
	{
		if (__instance == null)
		{
			return true;
		}
		return !EnemySync.IsPuppet(__instance) && !AllySync.IsPuppet(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(UnitObject), "OnDie")]
	private static bool SuppressPuppetBaseOnDie(UnitObject __instance)
	{
		if (__instance == null)
		{
			return true;
		}
		if (!EnemySync.IsPuppet(__instance) && !AllySync.IsPuppet(__instance))
		{
			return true;
		}
		__instance.dead = true;
		return false;
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(UnitObject), "OnDie")]
	private static void Died(UnitObject __instance)
	{
		EnemySync.HostEnemyDied(__instance);
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ColliderEvents), "SetActive")]
	private static bool SuppressPuppetColliderActivate(ColliderEvents __instance, bool active)
	{
		if (!active || !IsPuppetCollider(__instance))
		{
			return true;
		}
		UnitObject unit = __instance.GetComponentInParent<UnitObject>();
		if (unit != null && __instance.gameObject != unit.gameObject && __instance.gameObject.activeSelf)
		{
			__instance.gameObject.SetActive(false);
		}
		return false;
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ColliderEvents), "OnTriggerEnter2D")]
	private static bool SuppressPuppetTriggerEnter(ColliderEvents __instance) => !IsPuppetCollider(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ColliderEvents), "OnTriggerStay2D")]
	private static bool SuppressPuppetTriggerStay(ColliderEvents __instance) => !IsPuppetCollider(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ColliderEvents), "OnCollisionEnter2D")]
	private static bool SuppressPuppetCollisionEnter(ColliderEvents __instance) => !IsPuppetCollider(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(ColliderEvents), "OnCollisionStay2D")]
	private static bool SuppressPuppetCollisionStay(ColliderEvents __instance) => !IsPuppetCollider(__instance);

	[HarmonyPrefix]
	[HarmonyPatch(typeof(Spine.AnimationState), "add_Event")]
	private static bool SuppressPuppetSpineEvents(Spine.AnimationState.TrackEntryEventDelegate value)
	{
		if (!MpSession.Connected || value == null)
		{
			return true;
		}
		if (value.Target is UnitObject unit && (EnemySync.IsPuppet(unit) || AllySync.IsPuppet(unit)))
		{
			return false;
		}
		return true;
	}
}
