using COTL_MP_Steam.Session;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class Presence
{
	private static bool _forcedIndicators;

	private static bool _previousIndicators;
	private static float _nextRefresh;

	public static void Register()
	{
		MpSession.OnTick += Tick;
		MpSession.OnStopped += Restore;
	}

	private static void Tick()
	{
		if (!MpSession.Connected || Time.unscaledTime < _nextRefresh)
		{
			return;
		}
		_nextRefresh = Time.unscaledTime + 0.25f;
		if (!_forcedIndicators && SettingsManager.Settings != null)
		{
			_previousIndicators = SettingsManager.Settings.Accessibility.CoopVisualIndicators;
			SettingsManager.Settings.Accessibility.CoopVisualIndicators = true;
			_forcedIndicators = true;
		}
		foreach (PlayerFarming player in PlayerFarming.players)
		{
			if (!(player == null))
			{
				NameTag nameTag = player.GetComponent<NameTag>() ?? player.gameObject.AddComponent<NameTag>();
				int slot = Slots.SlotOf(player);
				string name = PartySync.NameFor(slot);
				nameTag.SetIdentity(player, slot, string.IsNullOrWhiteSpace(name) ? "Player" : name);
			}
		}
	}

	public static void FadeRemoteIndicator(PlayerFarming player)
	{
		if (MpSession.Active && Slots.IsRemote(player))
		{
			Fade(player.CoopIndicatorLamb);
			Fade(player.CoopIndicatorGoat);
		}
	}

	private static void Fade(GameObject indicator)
	{
		if (!(indicator == null) && !(indicator.GetComponent<FaintMarker>() != null))
		{
			indicator.AddComponent<FaintMarker>();
		}
	}

	private static void Unfade(GameObject indicator)
	{
		FaintMarker faintMarker = ((indicator != null) ? indicator.GetComponent<FaintMarker>() : null);
		if (faintMarker != null)
		{
			Object.Destroy(faintMarker);
		}
	}

	private static void Restore()
	{
		_nextRefresh = 0f;
		if (_forcedIndicators && SettingsManager.Settings != null)
		{
			SettingsManager.Settings.Accessibility.CoopVisualIndicators = _previousIndicators;
		}
		_forcedIndicators = false;
		foreach (PlayerFarming player in PlayerFarming.players)
		{
			if (!(player == null))
			{
				NameTag component = player.GetComponent<NameTag>();
				if (component != null)
				{
					Object.Destroy(component);
				}
				Unfade(player.CoopIndicatorLamb);
				Unfade(player.CoopIndicatorGoat);
			}
		}
	}
}
