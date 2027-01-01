using HarmonyLib;
using Lamb.UI.PauseMenu;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace COTL_MP_Steam.UI;

[HarmonyPatch(typeof(UIPauseMenuController))]
internal static class PauseMenuPatches
{
	private sealed class Entry : MonoBehaviour
	{
		public TextMeshProUGUI Text;

		private string _shown;

		private void Update()
		{
			if (!(Text == null))
			{
				string text = Label();
				if (!(text == _shown))
				{
					_shown = text;
					Text.text = text;
				}
			}
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch("Start")]
	private static void AddMultiplayerEntry(UIPauseMenuController __instance)
	{
		MMButton coopButton = __instance._coopButton;
		if (coopButton == null)
		{
			return;
		}
		GameObject gameObject = Object.Instantiate(coopButton.gameObject, coopButton.transform.parent);
		gameObject.name = "MP Multiplayer";
		gameObject.transform.SetSiblingIndex(coopButton.transform.GetSiblingIndex() + 1);
		MMButton component = gameObject.GetComponent<MMButton>();
		component.onClick = new Button.ButtonClickedEvent();
		component.OnSelected = null;
		component.OnDeselected = null;
		component.Interactable = true;
		component.onClick.AddListener(() =>
		{
			MultiplayerHub.Show(__instance.CanvasGroup, () =>
			{
				if ((Object)(object)__instance != null && ((Component)(object)__instance).gameObject.activeInHierarchy && !__instance.IsHiding)
				{
					__instance.Hide(immediate: true);
				}
			});
		});
		Entry entry = gameObject.AddComponent<Entry>();
		entry.Text = gameObject.GetComponentInChildren<TextMeshProUGUI>(includeInactive: true);
		if (entry.Text != null)
		{
			entry.Text.richText = true;
			entry.Text.text = Label();
		}
	}

	private static string Label()
	{
		return Lang.Get("MP/Menu/Multiplayer") + "  <size=70%>" + Ui.Colour(Roster.MenuHint(), Palette.Muted) + "</size>";
	}
}
