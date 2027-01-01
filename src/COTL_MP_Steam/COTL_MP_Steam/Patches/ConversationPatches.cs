using System;
using System.Collections;
using System.Reflection;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.Sync;
using HarmonyLib;
using MMTools;
using src.UINavigator;

namespace COTL_MP_Steam.Patches;

[HarmonyPatch]
internal static class ConversationPatches
{
	private static readonly FieldInfo CallsEnd = AccessTools.Field(typeof(MMConversation), "CallOnConversationEnd");

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMConversation), "Play")]
	private static void BeforePlay()
	{
		ConversationSync.EnterPlayCall();
		if (MpSession.Active)
		{
			MenuPatches.PruneStaleMenus(clearForceBlock: !RitualSync.Active);
			if (Slots.Local != null && MonoSingleton<UINavigatorNew>.Instance != null)
			{
				MonoSingleton<UINavigatorNew>.Instance.AllowInputOnlyFromPlayer = Slots.Local;
			}
		}
	}

	[HarmonyFinalizer]
	[HarmonyPatch(typeof(MMConversation), "Play")]
	private static void FinishPlay()
	{
		ConversationSync.ExitPlayCall();
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MMConversation), "Play")]
	private static void Played(ConversationObject ConversationObject, bool CallOnConversationEnd, bool SetPlayerInactiveOnStart, bool SetPlayerIdleOnComplete, bool Translate, bool ShowLetterBox, bool SnapLetterBox, bool showControlPrompt)
	{
		ConversationSync.LocalPlayed(ConversationObject, CallOnConversationEnd, SetPlayerInactiveOnStart, SetPlayerIdleOnComplete, Translate, ShowLetterBox, SnapLetterBox, showControlPrompt);
	}

	/// <summary>
	/// Guards MMConversation.WaitForCameraToStop so if the conversation closes while the camera is
	/// still moving, the callback is NOT invoked onto a closed conversation (prevents zombie empty SpeechBubble),
	/// activates SpeechBubble before callback calls ShowNextLine(true) so TextAnimatorPlayer can start its
	/// typewriter coroutine cleanly, and caps camera wait to 0.75s so a moving camera never leaves P2 stuck.
	/// </summary>
	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMConversation), "WaitForCameraToStop")]
	private static bool SafeWaitForCameraToStop(Action callback, ref IEnumerator __result)
	{
		if (!MpSession.Active)
		{
			return true;
		}
		__result = BoundedCameraWait(callback);
		return false;
	}

	private static IEnumerator BoundedCameraWait(Action callback)
	{
		float deadline = UnityEngine.Time.unscaledTime + 0.75f;
		while (MMConversation.isPlaying && GameManager.GetInstance() != null && GameManager.GetInstance().CamFollowTarget != null && GameManager.GetInstance().CamFollowTarget.IsMoving && UnityEngine.Time.unscaledTime < deadline)
		{
			yield return null;
		}
		if (MMConversation.isPlaying)
		{
			if (MMConversation.mmConversation != null && MMConversation.mmConversation.SpeechBubble != null)
			{
				MMConversation.mmConversation.SpeechBubble.gameObject.SetActive(value: true);
			}
			callback?.Invoke();
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMConversation), "Update")]
	private static void EnsureConversationCanReceiveInput()
	{
		if (!MpSession.Active || !MMConversation.isPlaying || MMConversation.isBark)
		{
			return;
		}
		// Never let a stale destroyed menu entry or leftover GameManager.InMenu freeze dialogue input.
		if (Lamb.UI.UIMenuBase.ActiveMenus != null && Lamb.UI.UIMenuBase.ActiveMenus.Count > 0)
		{
			MenuPatches.PruneStaleMenus(clearForceBlock: false);
		}
		if ((Lamb.UI.UIMenuBase.ActiveMenus == null || Lamb.UI.UIMenuBase.ActiveMenus.Count == 0) && GameManager.InMenu)
		{
			GameManager.InMenu = false;
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MMConversation), "HandleNextClicked")]
	private static void Advanced()
	{
		ConversationSync.LocalAdvanced();
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMConversation), "DoClose")]
	private static void BeforeClose(bool _isBark, out bool __state)
	{
		__state = !_isBark && !MMConversation.isBark && MMConversation.isPlaying && CallsEnd != null && !(bool)CallsEnd.GetValue(null);
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(MMConversation), "DoClose")]
	private static void AfterClose(bool __state)
	{
		if (__state)
		{
			ConversationSync.ClosedWithoutEvent();
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(MMConversation), "OnGiveAnswer")]
	private static bool Answered(int Answer)
	{
		return ConversationSync.AllowAnswer(Answer);
	}
}
