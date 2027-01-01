using COTL_MP_Steam.Session;
using HarmonyLib;
using Lamb.UI.MainMenu;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

[HarmonyPatch(typeof(MainMenu))]
internal static class MainMenuPatches
{
	[HarmonyPostfix]
	[HarmonyPatch("Start")]
	private static void AddJoinButton(MainMenu __instance)
	{
		Button playButton = __instance._playButton;
		if (playButton == null)
		{
			return;
		}
		GameObject gameObject = Object.Instantiate(playButton.gameObject, playButton.transform.parent);
		gameObject.name = "MP Join Multiplayer";
		gameObject.transform.SetSiblingIndex(playButton.transform.GetSiblingIndex() + 1);
		Button component = gameObject.GetComponent<Button>();
		component.onClick = new Button.ButtonClickedEvent();
		component.onClick.AddListener(() =>
		{
			if (MpSession.Active)
			{
				MpSession.Say(Lang.Get("MP/Notice/AlreadyJoining"));
			}
			else
			{
				JoinFriendPanel.Show();
			}
		});
		if (component is MMButton mMButton)
		{
			mMButton.OnSelected = null;
			mMButton.OnDeselected = null;
		}
		TextMeshProUGUI componentInChildren = gameObject.GetComponentInChildren<TextMeshProUGUI>(includeInactive: true);
		if (componentInChildren != null)
		{
			componentInChildren.text = Lang.Get("MP/Menu/JoinMultiplayer");
		}
		Text componentInChildren2 = gameObject.GetComponentInChildren<Text>(includeInactive: true);
		if (componentInChildren2 != null)
		{
			componentInChildren2.text = Lang.Get("MP/Menu/JoinMultiplayer");
		}
	}
}
