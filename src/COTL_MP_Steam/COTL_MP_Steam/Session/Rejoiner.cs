using COTL_MP_Steam.Sync;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMTools;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace COTL_MP_Steam.Session;

internal static class Rejoiner
{
	private const float Seconds = 60f;

	private const float Every = 1f;

	private const string MainMenu = "Main Menu";

	private static CSteamID _host = CSteamID.Nil;

	private static CSteamID _old = CSteamID.Nil;

	private static CSteamID _lastAttemptedLobby = CSteamID.Nil;

	private static float _lastAttemptAt = -100f;

	private static float _until;

	private static float _next;

	private static bool _hookedStop;

	private static void EnsureStopHook()
	{
		if (_hookedStop)
		{
			return;
		}
		_hookedStop = true;
		MpSession.OnStopped += () =>
		{
			// BUG-14 / BUG-19: Reset stale static PlayerFarming.Location when returning to Main Menu
			// so FollowerRosterSync never attempts Base spawning on Main Menu during rejoin.
			if (!Slots.InPlayableScene || SceneManager.GetActiveScene().name == MainMenu)
			{
				PlayerFarming.Location = FollowerLocation.None;
			}
		};
	}

	public static void Follow(CSteamID host, CSteamID old)
	{
		EnsureStopHook();
		if (!(host == CSteamID.Nil))
		{
			// Reset stale location immediately when host restarts session
			PlayerFarming.Location = FollowerLocation.None;
			_host = host;
			_old = old;
			_lastAttemptedLobby = CSteamID.Nil;
			_lastAttemptAt = -100f;
			_until = Time.realtimeSinceStartup + 60f;
			_next = Time.realtimeSinceStartup + 1.5f;
			MpLog.Info($"following {host.m_SteamID} into their next lobby");
		}
	}

	public static void Tick()
	{
		EnsureStopHook();
		if (_until <= 0f)
		{
			return;
		}
		float realtimeSinceStartup = Time.realtimeSinceStartup;
		if (MpSession.Active)
		{
			_until = 0f;
			_lastAttemptedLobby = CSteamID.Nil;
		}
		else if (realtimeSinceStartup > _until)
		{
			_until = 0f;
			string friendPersonaName = SteamFriends.GetFriendPersonaName(_host);
			MpLog.Info("gave up following the host into a new lobby");
			Toasts.Show(Tone.Warn, "!", Lang.Get("MP/Toast/RejoinFailed", Ui.Escape(friendPersonaName)), Lang.Get("MP/Toast/RejoinFailed/Detail"));
		}
		else
		{
			if (realtimeSinceStartup < _next)
			{
				return;
			}
			_next = realtimeSinceStartup + 1f;
			if (!Slots.InPlayableScene && !(SceneManager.GetActiveScene().name != "Main Menu") && UIMenuBase.ActiveMenus.Count != 0 && !MMTransition.IsPlaying)
			{
				PlayerFarming.Location = FollowerLocation.None;
				CSteamID cSteamID = FriendLobbies.FindLobby(_host);
				if (!(cSteamID == CSteamID.Nil) && cSteamID.IsValid() && !(cSteamID == _old))
				{
					// BUG-19: Deduplicate auto-rejoin attempts so we never collide with Host's Steam invite
					// and trigger spurious "Already in a session" toast spam.
					if (cSteamID == _lastAttemptedLobby && realtimeSinceStartup - _lastAttemptAt < 10f)
					{
						return;
					}
					_lastAttemptedLobby = cSteamID;
					_lastAttemptAt = realtimeSinceStartup;
					_until = 0f;
					MpLog.Info($"rejoining {_host.m_SteamID} in lobby {cSteamID.m_SteamID}");
					MpSession.JoinLobby(cSteamID);
				}
			}
		}
	}
}
