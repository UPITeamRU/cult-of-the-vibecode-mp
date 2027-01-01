using System;
using COTL_MP_Steam.Session;
using COTL_MP_Steam.UI;
using MMTools;
using UnityEngine;
using src.UINavigator;

namespace COTL_MP_Steam.Sync;

internal static class Unstick
{
	private const int BleatAction = 58;

	private const float HoldSeconds = 1.5f;

	private const float Cooldown = 3f;

	private static float _heldSince = -1f;

	private static float _lastFreed = -100f;

	public static void Register()
	{
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_heldSince = -1f;
		};
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || local.rewiredPlayer == null || ChatBox.Typing)
		{
			_heldSince = -1f;
			return;
		}
		bool button;
		try
		{
			button = local.rewiredPlayer.GetButton(BleatAction);
		}
		catch (Exception)
		{
			return;
		}
		if (!button)
		{
			_heldSince = -1f;
		}
		else if (_heldSince < 0f)
		{
			_heldSince = Time.unscaledTime;
		}
		else if (!(Time.unscaledTime - _heldSince < HoldSeconds))
		{
			_heldSince = -1f;
			if (!(Time.unscaledTime - _lastFreed < Cooldown))
			{
				_lastFreed = Time.unscaledTime;
				Free(local, LooksStuck(local));
			}
		}
	}

	private static bool LooksStuck(PlayerFarming local)
	{
		if (local.GoToAndStopping || LetterBox.IsPlaying || MMConversation.isPlaying)
		{
			return true;
		}
		if (MpSession.IsClient && MapSync.MapOpen)
		{
			return true;
		}
		UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
		if (instance != null && (instance.LockInput || instance.LockNavigation))
		{
			return true;
		}
		StateMachine.State state = ((local.state != null) ? local.state.CURRENT_STATE : StateMachine.State.Idle);
		if (state != StateMachine.State.Idle && state != StateMachine.State.Moving && state != StateMachine.State.Dodging)
		{
			return state != StateMachine.State.Attacking;
		}
		return false;
	}

	private static void Free(PlayerFarming local, bool stuck)
	{
		string text = ((local.state != null) ? local.state.CURRENT_STATE.ToString() : "?");
		Step("closing active follower interaction", () =>
		{
			if (FollowerCommandSync.HasActiveLocalInteraction)
			{
				FollowerCommandSync.ForceAbortLocalInteraction("unstick");
			}
			InteractLock.ForceRelease();
		});
		Step("ending the walk order", () =>
		{
			if (local.GoToAndStopping)
			{
				local.EndGoToAndStop();
			}
		});
		Step("closing the conversation", () =>
		{
			if (MMConversation.isPlaying && !MMConversation.isBark && !(MMConversation.mmConversation == null))
			{
				MMConversation.mmConversation.CloseImmediately();
				MMConversation.ClearConversation();
			}
		});
		Step("ending the cutscene", () =>
		{
			GameManager.GetInstance()?.OnConversationEnd();
		});
		Step("hiding the letterbox", () =>
		{
			LetterBox.Hide();
		});
		Step("clamping inside walkable bounds", () =>
		{
			Vector3 safe = Slots.ClampToWalkableBounds(local.transform.position, out bool clamped);
			if (clamped)
			{
				local.transform.position = safe;
				if (local.unitObject != null && local.unitObject.rb != null)
				{
					local.unitObject.rb.position = safe;
				}
			}
		});
		Step("resetting the camera", ResetCamera);
		Step("unlocking the menus", () =>
		{
			UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
			if (instance != null)
			{
				instance.AllowInputOnlyFromPlayer = null;
				instance.LockInput = (instance.LockNavigation = false);
			}
			BiomeConstants.Instance?.DepthOfFieldTween(0.15f, 8.7f, 26f, 0f, 0f);
			ChurchFollowerManager.Instance?.DisableAllOverlays();
		});
		Step("standing you up", () =>
		{
			PlayerFarming.SetCollidersActive(collidersActive: true);
			if (stuck && local.state != null)
			{
				local.state.LockStateChanges = false;
				local.state.CURRENT_STATE = StateMachine.State.Idle;
			}
		});
		Step("closing the adventure map", MapSync.ForceClose);
		Step("reopening the doors", ReopenDoors);
		Diagnostics.Count("unstuck");
		MpLog.Info("unstuck by holding bleat; was " + text + (stuck ? "" : ", which did not look stuck; cleared the screen anyway"));
		MpSession.Say("unstuck");
	}

	private static void ReopenDoors()
	{
		int num = 0;
		GoopDoorSync.ForceOpen();
		EnterBuilding[] array = UnityEngine.Object.FindObjectsOfType<EnterBuilding>(includeInactive: true);
		foreach (EnterBuilding enterBuilding in array)
		{
			if (!(enterBuilding == null) && enterBuilding._triggered)
			{
				enterBuilding._triggered = false;
				enterBuilding.placedPlayer = false;
				num++;
			}
		}
		foreach (PlayerFarming player in PlayerFarming.players)
		{
			if (!(player?.state == null))
			{
				StateMachine.State cURRENT_STATE = player.state.CURRENT_STATE;
				if (cURRENT_STATE == StateMachine.State.Idle_CarryingBody || cURRENT_STATE == StateMachine.State.Moving_CarryingBody || cURRENT_STATE == StateMachine.State.ChargingSnowball)
				{
					player.DropDeadFollower();
					player.state.CURRENT_STATE = StateMachine.State.Idle;
					num++;
				}
			}
		}
		foreach (Interaction_Ranchable ranchable in Interaction_Ranchable.Ranchables)
		{
			if (!(ranchable == null))
			{
				Interaction_Ranchable.State currentState = ranchable.CurrentState;
				if (currentState == Interaction_Ranchable.State.Leashed || currentState == Interaction_Ranchable.State.Riding)
				{
					ranchable.CurrentState = Interaction_Ranchable.State.Default;
					num++;
				}
			}
		}
		if (num > 0)
		{
			MpLog.Info($"reopened {num} door(s) and cleared what was holding them");
		}
	}

	private static void ResetCamera()
	{
		GameManager instance = GameManager.GetInstance();
		if (instance == null)
		{
			return;
		}
		CameraFollowTarget cameraFollowTarget = ((instance.CamFollowTarget != null) ? instance.CamFollowTarget : CameraFollowTarget.Instance);
		if (cameraFollowTarget != null)
		{
			cameraFollowTarget.enabled = true;
			cameraFollowTarget.SnappyMovement = false;
			cameraFollowTarget.DisablePlayerLook = false;
			cameraFollowTarget.ResetTargetCamera(0.25f);
			cameraFollowTarget.ClearAllTargets();
			cameraFollowTarget.SetOffset(Vector3.zero);
		}
		PlayerFarming local = Slots.Local;
		if (local != null && cameraFollowTarget != null)
		{
			cameraFollowTarget.AddTarget(local.CameraBone != null ? local.CameraBone : local.gameObject, 1f);
		}
		else
		{
			instance.AddPlayerToCamera();
		}
		Slots.PruneRemoteCameraTargets();
		instance.CameraSetOffset(Vector3.zero);
	}

	private static void Step(string what, Action action)
	{
		try
		{
			action();
		}
		catch (Exception ex)
		{
			MpLog.Warn("unstuck, " + what + ": " + ex.Message);
		}
	}
}
