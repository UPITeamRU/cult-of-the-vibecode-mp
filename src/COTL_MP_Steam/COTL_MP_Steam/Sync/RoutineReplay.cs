using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using HarmonyLib;
using Lamb.UI;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class RoutineReplay
{
	internal const string SinOnboarding = "SinOnboarding";

	private static readonly MethodInfo TryOnboardSin = AccessTools.Method(typeof(Interaction_TempleAltar), "TryOnboardSin");

	private static PlayerFarming _actor;

	private static PlayerFarming _previousInstance;

	private static MonoBehaviour _owner;

	private static Coroutine _routine;

	private static bool _cameraFollowed;

	private static float _cameraSpeed;

	private static Quaternion _cameraRotation;

	public static string Active { get; private set; }

	public static bool HostActive { get; private set; }

	public static bool SkipsDoctrine
	{
		get
		{
			if (Active != null)
			{
				return MpSession.IsClient;
			}
			return false;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.RoutineReplay, OnReplay);
		MpSession.OnStopped += () =>
		{
			HostActive = false;
			Finish("the session ended");
		};
	}

	public static void HostStarted(string name)
	{
		if (!MpSession.IsHost || !MpSession.Connected)
		{
			return;
		}
		HostActive = true;
		Checkpoints.OwnerStarted();
		List<int> audience = new List<int>();
		if (Ritual.FollowerToAttendSermon != null)
		{
			foreach (FollowerBrain item in Ritual.FollowerToAttendSermon)
			{
				if (item?.Info != null)
				{
					audience.Add(item.Info.ID);
				}
			}
		}
		MpSession.Send(MsgId.RoutineReplay, (NetWriter w) =>
		{
			w.WriteString(name);
			w.WriteUShort((ushort)audience.Count);
			foreach (int item2 in audience)
			{
				w.WriteInt(item2);
			}
		}, reliable: true);
		MpLog.Info($"{name} started with {audience.Count} attending; told {MpSession.PeerName} to play it too");
	}

	private static void OnReplay(NetReader reader)
	{
		string text = reader.ReadString();
		ushort num = reader.ReadUShort();
		List<int> list = new List<int>(num);
		for (int i = 0; i < num; i++)
		{
			list.Add(reader.ReadInt());
		}
		if (MpSession.IsClient && MpSession.Connected)
		{
			if (Active != null)
			{
				Finish(text + " replaced it");
			}
			PlayerFarming remote = Slots.Remote;
			if (remote == null || remote.state == null)
			{
				MpLog.Info("no " + MpSession.PeerName + " here to play " + text + " with");
			}
			else if (text == "SinOnboarding")
			{
				StartSinOnboarding(remote, list);
			}
			else
			{
				MpLog.Warn(MpSession.PeerName + " started " + text + ", which this version cannot replay");
			}
		}
	}

	private static void StartSinOnboarding(PlayerFarming actor, List<int> audience)
	{
		Interaction_TempleAltar instance = Interaction_TempleAltar.Instance;
		if (instance == null || TryOnboardSin == null)
		{
			MpLog.Info("no altar here to replay SinOnboarding");
			return;
		}
		List<FollowerBrain> list = new List<FollowerBrain>();
		foreach (int item in audience)
		{
			FollowerBrain followerBrain = FollowerBrain.FindBrainByID(item);
			if (followerBrain != null)
			{
				list.Add(followerBrain);
			}
		}
		if (list.Count == 0)
		{
			MpLog.Info(string.Format("none of the {0} attendee(s) of {1} exist here", audience.Count, "SinOnboarding"));
			return;
		}
		Checkpoints.ReplayStarted();
		CameraFollowTarget cameraFollowTarget = GameManager.GetInstance()?.CamFollowTarget;
		if (cameraFollowTarget != null)
		{
			_cameraFollowed = cameraFollowTarget.enabled;
			_cameraSpeed = cameraFollowTarget.MoveSpeed;
			_cameraRotation = cameraFollowTarget.transform.rotation;
		}
		Ritual.FollowerToAttendSermon = list;
		DataManager.Instance.PleasureRevealed = false;
		Active = "SinOnboarding";
		_actor = actor;
		_previousInstance = PlayerFarming.Instance;
		PlayerFarming.Instance = actor;
		instance.playerFarming = actor;
		instance.state = actor.state;
		_owner = instance;
		Action action = () =>
		{
			_routine = null;
			Finish("the game skipped it here");
		};
		try
		{
			_routine = instance.StartCoroutine((IEnumerator)TryOnboardSin.Invoke(instance, new object[1] { action }));
			MpLog.Info(string.Format("playing {0}'s {1} with {2} attending", MpSession.PeerName, "SinOnboarding", list.Count));
		}
		catch (Exception ex)
		{
			MpLog.Warn("replaying SinOnboarding: " + ex.Message);
			Finish("it failed to start");
		}
	}

	public static bool SkipRitual()
	{
		if (MpSession.IsHost)
		{
			HostActive = false;
		}
		if (Active != "SinOnboarding")
		{
			return false;
		}
		Finish("reached the ritual; " + MpSession.PeerName + "'s ritual follows", forceCleanup: true);
		return true;
	}

	public static void Finish(string reason, bool forceCleanup = false)
	{
		if (Active != null)
		{
			string active = Active;
			Active = null;
			bool flag = _routine != null;
			if (flag && _owner != null)
			{
				_owner.StopCoroutine(_routine);
			}
			_routine = null;
			if ((flag || forceCleanup) && active == "SinOnboarding")
			{
				ClearSinOnboarding();
			}
			_owner = null;
			if (_actor != null && PlayerFarming.Instance == _actor && _previousInstance != null)
			{
				PlayerFarming.Instance = _previousInstance;
			}
			_actor = null;
			_previousInstance = null;
			UIManager instance = MonoSingleton<UIManager>.Instance;
			if (instance != null)
			{
				instance.ForceBlockMenus = false;
				instance.ForceBlockPause = false;
			}
			MpLog.Info(active + " replay over: " + reason);
		}
	}

	private static void ClearSinOnboarding()
	{
		try
		{
			SinOnboardingMenu sinOnboardingMenu = UnityEngine.Object.FindObjectOfType<SinOnboardingMenu>(true);
			if ((UnityEngine.Object)(object)sinOnboardingMenu != null && sinOnboardingMenu.Crown != null)
			{
				sinOnboardingMenu.Crown.gameObject.SetActive(value: false);
			}
			ChurchFollowerManager instance = ChurchFollowerManager.Instance;
			if (instance != null)
			{
				instance.DisableAllOverlays();
				if (instance.RedLightingVolume != null)
				{
					instance.RedLightingVolume.gameObject.SetActive(value: false);
				}
			}
			Interaction_TempleAltar instance2 = Interaction_TempleAltar.Instance;
			if (instance2 != null)
			{
				AudioManager.Instance?.StopLoop(instance2.SinLoop);
			}
			CameraFollowTarget cameraFollowTarget = GameManager.GetInstance()?.CamFollowTarget;
			if (cameraFollowTarget != null)
			{
				cameraFollowTarget.enabled = _cameraFollowed;
				cameraFollowTarget.MoveSpeed = _cameraSpeed;
				cameraFollowTarget.transform.rotation = _cameraRotation;
				cameraFollowTarget.SetOffset(Vector3.zero);
			}
			GameManager.GetInstance()?.OnConversationEnd();
		}
		catch (Exception ex)
		{
			MpLog.Warn("clearing SinOnboarding: " + ex.Message);
		}
	}
}
