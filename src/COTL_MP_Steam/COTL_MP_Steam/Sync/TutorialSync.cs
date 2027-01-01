using System;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Lamb.UI;
using UnityEngine;
using src.UI.Overlays.TutorialOverlay;

namespace COTL_MP_Steam.Sync;

internal static class TutorialSync
{
	private sealed class Watched
	{
		public UIMenuBase Menu;

		public int Topic;

		public bool SeenOpen;
	}

	private const int UpgradeTree = -1;

	private static bool _applying;

	private static readonly List<Watched> HostOpen = new List<Watched>();

	private static readonly List<Watched> Mirrors = new List<Watched>();
	private static int? _pendingTopic;

	private static readonly Dictionary<int, float> HostClosedAt = new Dictionary<int, float>();

	private const float CatchUpSeconds = 60f;

	private static bool Replaying
	{
		get
		{
			if (RoutineReplay.Active == null)
			{
				return RitualSync.ReplayActive;
			}
			return true;
		}
	}

	private static bool ClientMirrors
	{
		get
		{
			if (!ConversationSync.Mirrored && RoutineReplay.Active == null)
			{
				return RitualSync.ReplayActive;
			}
			return true;
		}
	}

	public static void Register()
	{
		MpSession.Register(MsgId.TutorialOverlay, OnOverlay);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			HostOpen.Clear();
			_pendingTopic = null;
			HostClosedAt.Clear();
			Close(null);
		};
	}

	public static bool ClientSkipsReveal()
	{
		if (MpSession.IsClient && MpSession.Connected)
		{
			if (RoutineReplay.Active == null)
			{
				return RitualSync.ReplayActive;
			}
			return true;
		}
		return false;
	}

	public static void LocalShown(TutorialTopic topic, UITutorialOverlayController overlay)
	{
		Shown(overlay, (int)topic);
	}

	public static void TreeShown(UIUpgradeTreeMenuController tree)
	{
		Shown(tree, -1);
	}

	private static void Shown(UIMenuBase menu, int topic)
	{
		if (_applying || !MpSession.Connected || (UnityEngine.Object)(object)menu == null)
		{
			return;
		}
		if (MpSession.IsClient)
		{
			if (ClientMirrors)
			{
				if (Replaying && HostClosedAt.TryGetValue(topic, out var value) && Time.unscaledTime - value < 60f)
				{
					HostClosedAt.Remove(topic);
					menu.Hide(immediate: true);
					MpLog.Info(MpSession.PeerName + " already closed " + Describe(topic) + "; closed ours to catch up");
				}
				else
				{
					Mirrors.Add(new Watched
					{
						Menu = menu,
						Topic = topic
					});
				}
			}
		}
		else
		{
			HostOpen.Add(new Watched
			{
				Menu = menu,
				Topic = topic
			});
			if (topic != -1)
			{
				Send(open: true, topic);
				MpLog.Info($"tutorial {(TutorialTopic)topic} shown; told {MpSession.PeerName}");
			}
		}
	}

	private static void Send(bool open, int topic)
	{
		MpSession.Send(MsgId.TutorialOverlay, (NetWriter w) =>
		{
			w.WriteBool(open);
			w.WriteInt(topic);
		}, reliable: true);
	}

	private static void Tick()
	{
		if (_pendingTopic.HasValue && MpSession.IsClient && MpSession.Connected && CanDisplay())
		{
			int topic = _pendingTopic.Value;
			_pendingTopic = null;
			ShowWhenReady(topic);
		}
		for (int num = HostOpen.Count - 1; num >= 0; num--)
		{
			Watched watched = HostOpen[num];
			bool flag = (UnityEngine.Object)(object)watched.Menu != null;
			bool flag2 = flag && UIMenuBase.ActiveMenus.Contains(watched.Menu);
			if (flag2)
			{
				watched.SeenOpen = true;
			}
			if (!flag || (!flag2 && watched.SeenOpen))
			{
				HostOpen.RemoveAt(num);
				if (MpSession.IsHost && MpSession.Connected)
				{
					Send(open: false, watched.Topic);
				}
			}
		}
	}

	private static void OnOverlay(NetReader reader)
	{
		bool flag = reader.ReadBool();
		int topic = reader.ReadInt();
		if (!MpSession.IsClient || !MpSession.Connected)
		{
			return;
		}
		Mirrors.RemoveAll((Watched m) => (UnityEngine.Object)(object)m.Menu == null);
		if (!flag)
		{
			if (_pendingTopic == topic)
				_pendingTopic = null;
			HostClosedAt[topic] = Time.unscaledTime;
			if (Close(topic) > 0)
			{
				MpLog.Info(MpSession.PeerName + " closed " + Describe(topic) + "; closed ours");
			}
			return;
		}
		HostClosedAt.Remove(topic);
		if (!CanDisplay())
		{
			_pendingTopic = topic;
			return;
		}
		ShowWhenReady(topic);
	}

	private static bool CanDisplay() => !SaveHandoff.Receiving && !SceneSync.HasPending && !MMTools.MMTransition.IsPlaying &&
		Slots.InPlayableScene && Slots.Local != null && Slots.Local.state != null && MonoSingleton<UIManager>.Instance != null;

	private static void ShowWhenReady(int topic)
	{
		if (Replaying || Mirrors.Exists((Watched m) => m.Topic == topic))
		{
			return;
		}
		UIManager instance = MonoSingleton<UIManager>.Instance;
		if (instance == null)
		{
			return;
		}
		_applying = true;
		try
		{
			UITutorialOverlayController uITutorialOverlayController = instance.ShowTutorialOverlay((TutorialTopic)topic);
			if ((UnityEngine.Object)(object)uITutorialOverlayController != null)
			{
				Mirrors.Add(new Watched
				{
					Menu = uITutorialOverlayController,
					Topic = topic
				});
			}
			MpLog.Info("showing " + MpSession.PeerName + "'s " + Describe(topic));
		}
		catch (Exception ex)
		{
			MpLog.Warn("showing " + Describe(topic) + ": " + ex.Message);
		}
		finally
		{
			_applying = false;
		}
	}

	private static string Describe(int topic)
	{
		if (topic != -1)
		{
			return $"tutorial {(TutorialTopic)topic}";
		}
		return "upgrade tree";
	}

	private static int Close(int? topic)
	{
		int num = 0;
		for (int num2 = Mirrors.Count - 1; num2 >= 0; num2--)
		{
			Watched watched = Mirrors[num2];
			if (!topic.HasValue || watched.Topic == topic.Value)
			{
				Mirrors.RemoveAt(num2);
				if (!((UnityEngine.Object)(object)watched.Menu == null))
				{
					watched.Menu.Hide(immediate: true);
					num++;
				}
			}
		}
		return num;
	}
}
