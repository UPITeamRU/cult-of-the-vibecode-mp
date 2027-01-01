using System;
using System.Collections;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Sync;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMTools;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace COTL_MP_Steam.Session;

internal sealed class NetRunner : MonoBehaviour
{
	private bool _initialised;

	public static NetRunner Instance { get; private set; }

	private static bool SteamReady
	{
		get
		{
			if (SteamManager.s_instance != null)
			{
				return SteamManager.s_instance.m_bInitialized;
			}
			return false;
		}
	}

	private void Awake()
	{
		if (LocalUdpTransport.IsEnabled)
		{
			// The game's settings can override the launcher flags and pause the unfocused window.
			if (DevBridge.Enabled)
			{
				Screen.SetResolution(960, 540, FullScreenMode.Windowed);
				QualitySettings.vSyncCount = 0;
				Application.targetFrameRate = 60;
			}
			Application.runInBackground = true;
		}
		Instance = this;
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
	}

	private void Update()
	{
		if (!SteamReady && !LocalUdpTransport.IsEnabled)
		{
			return;
		}
		if (!_initialised)
		{
			_initialised = true;
			MpSession.Init();
			DevBridge.Start();
			if (!LocalUdpTransport.IsEnabled && SteamLobby.TryReadLaunchLobby(out var lobby))
			{
				MpLog.Info($"launch argument asks to join lobby {lobby.m_SteamID}");
				MpSession.JoinLobby(lobby);
			}
		}
		MpSession.Tick();
		FlightRecorder.Tick();
		DevBridge.Update();
		UiPreview.Update();
		ChatBox.Update();
		MultiplayerHub.Tick();
		Rejoiner.Tick();
		PlayersOverlay.Update();
		PingSync.Update();
		Badge.Update();
		Toasts.Update();
		ChoiceMenuSync.Update();
	}

	private void LateUpdate()
	{
		if (_initialised)
		{
			MpSession.LateTick();
		}
	}

	private void OnApplicationQuit()
	{
		if (MpSession.Active)
		{
			MpSession.Stop(MpSession.IsHost ? "the host closed the game" : "left the game");
		}
		FlightRecorder.Shutdown();
		DevBridge.Shutdown();
		if (!LocalUdpTransport.IsEnabled)
		{
			RichPresence.Shutdown();
		}
	}

	public void WhenMenuReady(Action show)
	{
		StartCoroutine(MenuReady(show));
	}

	private static IEnumerator MenuReady(Action show)
	{
		float deadline = Time.realtimeSinceStartup + 20f;
		while (Time.realtimeSinceStartup < deadline && (!(SceneManager.GetActiveScene().name == "Main Menu") || !(MonoSingleton<UIManager>.Instance != null) || UIMenuBase.ActiveMenus.Count <= 0 || MMTransition.IsPlaying))
		{
			yield return null;
		}
		yield return new WaitForSecondsRealtime(0.5f);
		show();
	}
}
