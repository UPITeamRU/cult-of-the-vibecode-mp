using System;
using System.Collections.Generic;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using MMTools;
using Spine.Unity;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class ConversationSync
{
	private const float MatchRadius = 4f;

	private const int MaxCatchUpPresses = 2;

	private const float CloseTimeout = 3f;

	private const float PeerEchoSeconds = 10f;

	private static int _playCallDepth;

	private static float _convoStartedAt = -100f;

	private static SkeletonAnimation[] _cachedSceneSkeletons;

	private static readonly Dictionary<long, GameObject> SkeletonPosCache = new Dictionary<long, GameObject>();

	public static bool InPlayCall => _playCallDepth > 0;

	public static void EnterPlayCall()
	{
		_playCallDepth++;
		_convoStartedAt = Time.unscaledTime;
	}

	public static void ExitPlayCall()
	{
		if (_playCallDepth > 0)
		{
			_playCallDepth--;
		}
	}

	internal static void ResetLocalState()
	{
		FinishClose();
	}

	private static string _peerOpening;

	private static float _peerOpeningAt = -100f;

	private static string _peerEndedOpening;

	private static float _peerEndedAt = -100f;

	private static int _peerEndedPosition;

	internal static bool Replaying;

	private static bool _wasTalking;

	private static bool _shared;

	private static bool _endingFromPeer;

	private static bool _startedLocally;

	private static float _startedLocallyAt;

	private const float TieSeconds = 3f;

	private static bool _startedByPeer;

	private static bool _loggedDriving;

	private static bool _mirroredElsewhere;

	private static int _wantedPosition = -1;

	private static bool _closeWanted;

	private static float _pendingUntil;

	private static int _interactFrame = -1;

	private static GameObject _anchor;

	private const byte SpeakerNone = 0;

	private const byte SpeakerEnemy = 1;

	private const byte SpeakerPlayer = 2;

	private const byte SpeakerPosition = 3;

	private const float SkeletonRadius = 1.5f;

	private static float _nextAnswerNotice;

	public static bool Drives
	{
		get
		{
			if (!_startedLocally)
			{
				if (!_startedByPeer)
				{
					return MpSession.IsHost;
				}
				return false;
			}
			return true;
		}
	}

	public static bool Enabled => MpSession.Connected && Features.On(Feature.Conversations);

	public static bool Mirrored
	{
		get
		{
			if (_startedByPeer)
			{
				return Enabled;
			}
			return false;
		}
	}

	private static bool SameOpening(List<ConversationEntry> entries)
	{
		ConversationObject cURRENT_CONVERSATION = MMConversation.CURRENT_CONVERSATION;
		if (cURRENT_CONVERSATION?.Entries == null || cURRENT_CONVERSATION.Entries.Count == 0)
		{
			return false;
		}
		if (cURRENT_CONVERSATION.Entries.Count == entries.Count)
		{
			return cURRENT_CONVERSATION.Entries[0].TermToSpeak == entries[0].TermToSpeak;
		}
		return false;
	}

	public static bool CameraElsewhere(GameObject speaker)
	{
		if (Mirrored)
		{
			if (!_mirroredElsewhere)
			{
				return !CameraScope.NearLocal(speaker);
			}
			return true;
		}
		return false;
	}

	public static void Register()
	{
		MpSession.Register(MsgId.ConversationPlay, OnPlay);
		MpSession.Register(MsgId.ConversationStart, OnStart);
		MpSession.Register(MsgId.ConversationEnd, OnEnd);
		MpSession.Register(MsgId.ConversationNext, OnNext);
		MpSession.Register(MsgId.ConversationAnswer, OnAnswer);
		MMConversation.OnConversationEnd += LocalEnded;
		MpSession.OnTick += Tick;
		MpSession.OnStopped += () =>
		{
			_shared = false;
			_startedLocally = false;
			_startedByPeer = false;
			ClearPending();
			if (_anchor != null)
			{
				UnityEngine.Object.Destroy(_anchor);
			}
			_anchor = null;
		};
	}

	public static void BeforeInteract()
	{
		_wasTalking = MMConversation.isPlaying;
		_interactFrame = Time.frameCount;
	}

	public static void LocalPlayed(ConversationObject conversation, bool callOnEnd, bool setPlayerInactive, bool setPlayerIdle, bool translate, bool showLetterBox, bool snapLetterBox, bool showControlPrompt)
	{
		if (!Enabled || Replaying || InteractSync.Replaying || conversation == null || conversation.Entries == null || conversation.Entries.Count == 0)
		{
			return;
		}
		if (RoutineReplay.Active != null)
		{
			FollowPeerPages();
		}
		else
		{
			if (EchoesPeer(conversation.Entries[0].TermToSpeak))
			{
				return;
			}
			_shared = true;
			_startedLocally = true;
			_startedLocallyAt = Time.unscaledTime;
			_startedByPeer = false;
			_loggedDriving = false;
			_mirroredElsewhere = false;
			List<ConversationEntry> entries = conversation.Entries;
			List<MMTools.Response> responses = conversation.Responses;
			byte flags = 0;
			if (callOnEnd)
			{
				flags |= 1;
			}
			if (setPlayerInactive)
			{
				flags |= 2;
			}
			if (setPlayerIdle)
			{
				flags |= 4;
			}
			if (translate)
			{
				flags |= 8;
			}
			if (showLetterBox)
			{
				flags |= 16;
			}
			if (snapLetterBox)
			{
				flags |= 32;
			}
			if (showControlPrompt)
			{
				flags |= 64;
			}
			if (CutsceneSync.SharedOpen)
			{
				flags |= 128;
			}
			MpSession.Send(MsgId.ConversationPlay, (NetWriter w) =>
			{
				w.WriteByte(flags);
				w.WriteUShort((ushort)entries.Count);
				foreach (ConversationEntry item in entries)
				{
					WriteEntry(w, item);
				}
				int num = ((responses != null) ? responses.Count : 0);
				w.WriteUShort((ushort)num);
				for (int i = 0; i < num; i++)
				{
					w.WriteString(responses[i].text ?? "");
					w.WriteString(responses[i].Term ?? "");
				}
			}, reliable: true);
			MpLog.Info($"sharing a {entries.Count} line conversation with {MpSession.PeerName}");
		}
	}

	private static bool EchoesPeer(string opening)
	{
		float unscaledTime = Time.unscaledTime;
		if (opening == null || opening != _peerOpening || unscaledTime - _peerOpeningAt > 10f)
		{
			return false;
		}
		FollowPeerPages();
		if (opening == _peerEndedOpening && unscaledTime - _peerEndedAt <= 10f)
		{
			_wantedPosition = Mathf.Max(_wantedPosition, _peerEndedPosition);
			_closeWanted = true;
			_pendingUntil = unscaledTime + 3f;
			MpLog.Info(MpSession.PeerName + " already closed this conversation; closing ours");
		}
		else
		{
			MpLog.Info($"{MpSession.PeerName} opened this conversation {unscaledTime - _peerOpeningAt:0.0}s ago; following their pages");
		}
		return true;
	}

	private static void FollowPeerPages()
	{
		_shared = true;
		_startedByPeer = true;
		_startedLocally = false;
		_loggedDriving = false;
		_mirroredElsewhere = false;
	}

	private static void WriteEntry(NetWriter w, ConversationEntry entry)
	{
		w.WriteString(entry.CharacterName ?? "");
		w.WriteString(entry.TermToSpeak ?? "");
		w.WriteString(entry.DisplayText ?? "");
		w.WriteString(entry.Animation ?? "");
		w.WriteString(entry.DefaultAnimation ?? "");
		w.WriteString(entry.soundPath ?? "");
		w.WriteBool(entry.SpeakerIsPlayer);
		byte value = 0;
		int id = 0;
		Vector3 value2 = Vector3.zero;
		GameObject speaker = entry.Speaker;
		if (speaker != null)
		{
			value2 = speaker.transform.position;
			value = (byte)((speaker.GetComponentInParent<PlayerFarming>() != null) ? 2 : (FindEnemyId(speaker, out id) ? 1 : 3));
		}
		w.WriteByte(value);
		w.WriteInt(id);
		w.WriteVector3(value2);
		w.WriteVector3(entry.Offset);
		w.WriteBool(entry.SetZoom);
		w.WriteFloat(entry.Zoom);
		w.WriteBool(entry.LoopAnimation);
	}

	private static bool FindEnemyId(GameObject speaker, out int id)
	{
		if (EnemySync.TryGetId(speaker, out id))
		{
			return true;
		}
		UnitObject componentInParent = speaker.GetComponentInParent<UnitObject>();
		if (componentInParent != null)
		{
			return EnemySync.TryGetId(componentInParent.gameObject, out id);
		}
		return false;
	}

	private static void OnPlay(NetReader reader)
	{
		byte b = reader.ReadByte();
		ushort num = reader.ReadUShort();
		_cachedSceneSkeletons = null;
		SkeletonPosCache.Clear();
		List<ConversationEntry> list = new List<ConversationEntry>(num);
		try
		{
			for (int i = 0; i < num; i++)
			{
				list.Add(ReadEntry(reader));
			}
		}
		finally
		{
			_cachedSceneSkeletons = null;
			SkeletonPosCache.Clear();
		}
		ushort num2 = reader.ReadUShort();
		List<MMTools.Response> list2 = null;
		if (num2 > 0)
		{
			list2 = new List<MMTools.Response>(num2);
			for (int j = 0; j < num2; j++)
			{
				string text = reader.ReadString();
				string term = reader.ReadString();
				list2.Add(new MMTools.Response(text, null, term));
			}
		}
		if (!Enabled || list.Count == 0)
		{
			return;
		}
		_peerOpening = list[0].TermToSpeak;
		_peerOpeningAt = Time.unscaledTime;
		if (RoutineReplay.Active != null && MMConversation.isPlaying)
		{
			FollowPeerPages();
			MpLog.Info("playing " + RoutineReplay.Active + " here; our copy of the conversation follows " + MpSession.PeerName + "'s pages");
			return;
		}
		bool flag = (b & 0x80) != 0;
		if (!flag)
		{
			// Peer is talking to a private NPC/follower elsewhere in Base/Hub (SharedOpen == false).
			// NEVER hijack Guest's camera/HUD or set Guest InActive!
			MpLog.Info(MpSession.PeerName + " is talking to something of their own; keeping our camera and screen");
			return;
		}
		if (MMConversation.isPlaying)
		{
			if (SameOpening(list))
			{
				_startedLocally = false;
				_startedByPeer = true;
				_loggedDriving = false;
				_mirroredElsewhere = false;
				MpLog.Info(MpSession.PeerName + " started the same conversation; following their pages");
				return;
			}
			// Back-to-back conversation (Conv 2 arrived while Conv 1 was closing or still mirrored):
			// close the stale mirrored conversation immediately so Conv 2 is NEVER dropped!
			if (_closeWanted || _startedByPeer)
			{
				Replaying = true;
				_endingFromPeer = true;
				try
				{
					if (MMConversation.mmConversation != null)
					{
						MMConversation.mmConversation.CloseImmediately();
					}
					MMConversation.ClearConversation();
					FinishClose();
				}
				finally
				{
					Replaying = false;
					_endingFromPeer = false;
				}
			}
			else
			{
				MpLog.Info(MpSession.PeerName + " started a conversation but one is already open here (ours started " + (_startedLocally ? "here" : "elsewhere") + ", theirs opens with '" + list[0].TermToSpeak + "')");
				return;
			}
		}
		_shared = true;
		_startedByPeer = true;
		_startedLocally = false;
		_loggedDriving = false;
		_mirroredElsewhere = false;
		Replaying = true;
		try
		{
			bool callOnEnd = (b & 1) != 0;
			MMConversation.Play(new ConversationObject(list, list2, null), callOnEnd, (b & 2) != 0, (b & 4) != 0, (b & 8) != 0, (b & 0x10) != 0, (b & 0x20) != 0, (b & 0x40) != 0);
			MpLog.Info($"following {MpSession.PeerName}'s {list.Count} line conversation");
		}
		catch (Exception ex)
		{
			MpLog.Warn("following a conversation: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	private static ConversationEntry ReadEntry(NetReader reader)
	{
		string text = reader.ReadString();
		string termToSpeak = reader.ReadString();
		string displayText = reader.ReadString();
		string animation = reader.ReadString();
		string defaultAnimation = reader.ReadString();
		string soundPath = reader.ReadString();
		bool speakerIsPlayer = reader.ReadBool();
		byte kind = reader.ReadByte();
		int id = reader.ReadInt();
		Vector3 position = reader.ReadVector3();
		Vector3 offset = reader.ReadVector3();
		bool setZoom = reader.ReadBool();
		float zoom = reader.ReadFloat();
		bool loopAnimation = reader.ReadBool();
		GameObject gameObject = ResolveSpeaker(kind, id, position);
		ConversationEntry conversationEntry = new ConversationEntry(gameObject, termToSpeak, animation, soundPath)
		{
			CharacterName = (string.IsNullOrEmpty(text) ? "-" : text),
			DisplayText = displayText,
			SpeakerIsPlayer = speakerIsPlayer,
			Offset = offset,
			SetZoom = setZoom,
			Zoom = zoom,
			LoopAnimation = loopAnimation,
			DefaultAnimation = defaultAnimation
		};
		if (gameObject != null)
		{
			conversationEntry.SkeletonData = gameObject.GetComponentInChildren<SkeletonAnimation>();
		}
		return conversationEntry;
	}

	private static GameObject ResolveSpeaker(byte kind, int id, Vector3 position)
	{
		switch (kind)
		{
		case 2:
			if (!(Slots.Remote != null))
			{
				return null;
			}
			return Slots.Remote.gameObject;
		case 1:
		{
			GameObject gameObject;
			if (!EnemySync.TryGetUnit(id, out var unit))
			{
				gameObject = NearbySkeleton(position);
				if ((object)gameObject == null)
				{
					return Anchor(position);
				}
			}
			else
			{
				gameObject = unit.gameObject;
			}
			return gameObject;
		}
		case 3:
			return NearbySkeleton(position) ?? Anchor(position);
		default:
			return null;
		}
	}

	private static GameObject NearbySkeleton(Vector3 position)
	{
		long key = ((long)Mathf.RoundToInt(position.x * 4f) << 32) ^ (uint)Mathf.RoundToInt(position.y * 4f);
		if (SkeletonPosCache.TryGetValue(key, out GameObject cached))
		{
			return cached;
		}
		SkeletonAnimation[] array = _cachedSceneSkeletons ?? (_cachedSceneSkeletons = UnityEngine.Object.FindObjectsOfType<SkeletonAnimation>());
		SkeletonAnimation skeletonAnimation = null;
		float num = 2.25f;
		for (int i = 0; i < array.Length; i++)
		{
			SkeletonAnimation skeletonAnimation2 = array[i];
			if (skeletonAnimation2 == null) continue;
			float sqrMagnitude = (skeletonAnimation2.transform.position - position).sqrMagnitude;
			if (sqrMagnitude < num)
			{
				skeletonAnimation = skeletonAnimation2;
				num = sqrMagnitude;
			}
		}
		GameObject result = null;
		if (skeletonAnimation != null)
		{
			Transform parent = skeletonAnimation.transform.parent;
			result = (parent != null) ? parent.gameObject : skeletonAnimation.gameObject;
		}
		SkeletonPosCache[key] = result;
		return result;
	}

	private static GameObject Anchor(Vector3 position)
	{
		if (_anchor == null)
		{
			_anchor = new GameObject("MP Conversation Speaker");
		}
		_anchor.transform.position = position;
		return _anchor;
	}

	public static void AfterInteract(Interaction interaction, StateMachine state)
	{
		if (!Enabled || Replaying || InteractSync.Replaying || interaction == null || interaction is interaction_FollowerInteraction || !CutsceneSync.ReplayInteractions || _wasTalking || !MMConversation.isPlaying)
		{
			return;
		}
		PlayerFarming local = Slots.Local;
		if (!(local == null) && !(state == null) && !(state.gameObject != local.gameObject))
		{
			_shared = true;
			_startedLocally = true;
			_startedByPeer = false;
			_loggedDriving = false;
			string typeName = interaction.GetType().Name;
			Vector3 position = interaction.transform.position;
			MpSession.Send(MsgId.ConversationStart, (NetWriter w) =>
			{
				w.WriteString(typeName);
				w.WriteVector3(position);
			}, reliable: true);
			MpLog.Info("sharing conversation from " + typeName);
		}
	}

	private static void OnStart(NetReader reader)
	{
		string text = reader.ReadString();
		Vector3 vector = reader.ReadVector3();
		if (!Enabled || MMConversation.isPlaying)
		{
			return;
		}
		if (MpSession.IsClient && InteractSync.IsGuestRefused(text))
		{
			MpLog.Info(text + " runs on the host only; its camera and boss come through the mirrors");
			return;
		}
		PlayerFarming local = Slots.Local;
		if (local == null || local.state == null)
		{
			return;
		}
		Interaction interaction = null;
		float num = 16f;
		Interaction[] array = UnityEngine.Object.FindObjectsOfType<Interaction>();
		foreach (Interaction interaction2 in array)
		{
			if (!(interaction2.GetType().Name != text) && interaction2.isActiveAndEnabled)
			{
				float sqrMagnitude = (interaction2.transform.position - vector).sqrMagnitude;
				if (!(sqrMagnitude >= num))
				{
					interaction = interaction2;
					num = sqrMagnitude;
				}
			}
		}
		if (interaction == null)
		{
			MpLog.Info($"no {text} near {vector} to open the conversation from");
			return;
		}
		_shared = true;
		_startedByPeer = true;
		_startedLocally = false;
		_loggedDriving = false;
		_mirroredElsewhere = false;
		Replaying = true;
		try
		{
			interaction.OnInteract(local.state);
		}
		catch (Exception ex)
		{
			MpLog.Warn("opening a shared conversation: " + ex.Message);
		}
		finally
		{
			Replaying = false;
		}
	}

	public static void LocalAdvanced()
	{
		if (Enabled && !Replaying && (Drives || (Mirrored && !_mirroredElsewhere)) && MMConversation.isPlaying && !MMConversation.isBark)
		{
			int position = MMConversation.Position;
			if (!_loggedDriving)
			{
				_loggedDriving = true;
				MpLog.Info(Drives ? ("driving the conversation for " + MpSession.PeerName) : ("turning the pages of " + MpSession.PeerName + "'s conversation"));
			}
			MpSession.Send(MsgId.ConversationNext, (NetWriter w) =>
			{
				w.WriteInt(position);
			}, reliable: true);
		}
	}

	private static void OnNext(NetReader reader)
	{
		int b = reader.ReadInt();
		if (!Enabled)
		{
			return;
		}
		MMConversation mmConversation = MMConversation.mmConversation;
		if (MMConversation.isPlaying && !MMConversation.isBark && !(mmConversation == null))
		{
			if (!_loggedDriving)
			{
				_loggedDriving = true;
				MpLog.Info(MpSession.PeerName + " turns the pages; following them");
			}
			_wantedPosition = Mathf.Max(_wantedPosition, b);
			CatchUp();
		}
	}

	private static void ClearPending()
	{
		_wantedPosition = -1;
		_closeWanted = false;
		_pendingUntil = 0f;
	}

	private static void FinishClose()
	{
		ClearPending();
		_shared = false;
		_startedLocally = false;
		_startedByPeer = false;
		_loggedDriving = false;
		_mirroredElsewhere = false;
	}

	private static void Tick()
	{
		// Safety net: if MMConversation.Play hid SpeechBubble or CanvasGroup waiting for camera to settle
		// and it stayed invisible past 0.85s, force-reveal it so P2 never stares at an empty screen.
		if (MpSession.Active && MMConversation.isPlaying && !MMConversation.isBark)
		{
			MMConversation conv = MMConversation.mmConversation;
			if (conv != null && conv.SpeechBubble != null && Time.unscaledTime - _convoStartedAt > 0.85f)
			{
				CanvasGroup convGroup = conv.GetComponent<CanvasGroup>();
				bool hiddenBubble = !conv.SpeechBubble.gameObject.activeSelf;
				bool hiddenCanvas = convGroup != null && convGroup.alpha < 0.05f;
				if (hiddenBubble || hiddenCanvas)
				{
					_convoStartedAt = Time.unscaledTime;
					try
					{
						conv.SpeechBubble.gameObject.SetActive(value: true);
						if (convGroup != null)
						{
							convGroup.alpha = 1f;
						}
						if (MMConversation.Position < 0)
						{
							conv.ShowNextLine(playVOandAnim: true);
						}
					}
					catch (Exception ex)
					{
						MpLog.Warn("force-revealing stalled SpeechBubble: " + ex.Message);
					}
				}
			}
		}
		if (_wantedPosition >= 0 || _closeWanted)
		{
			if (!MMConversation.isPlaying || MMConversation.isBark)
			{
				ClearPending();
			}
			else
			{
				CatchUp();
			}
		}
	}

	private static string Pages(int count)
	{
		if (count != 1)
		{
			return "pages";
		}
		return "page";
	}

	private static bool WheelOpen(MMConversation conversation)
	{
		if (conversation.DialogueWheel != null)
		{
			return conversation.DialogueWheel.gameObject.activeSelf;
		}
		return false;
	}

	private static int Press(MMConversation conversation, int wanted)
	{
		if (conversation.SpeechBubble == null || !conversation.SpeechBubble.gameObject.activeSelf)
		{
			return 0;
		}
		int num = 0;
		for (int i = 0; i < MaxCatchUpPresses; i++)
		{
			if (!MMConversation.isPlaying)
			{
				break;
			}
			if (MMConversation.Position >= wanted)
			{
				break;
			}
			if (WheelOpen(conversation))
			{
				break;
			}
			int position = MMConversation.Position;
			bool wasShown = conversation.TextPlayer != null && conversation.TextPlayer.textAnimator != null && conversation.TextPlayer.textAnimator.allLettersShown;
			conversation.HandleNextClicked();
			bool nowShown = conversation.TextPlayer != null && conversation.TextPlayer.textAnimator != null && conversation.TextPlayer.textAnimator.allLettersShown;
			if (MMConversation.Position > position && MMConversation.isPlaying)
			{
				num++;
			}
			else if (MMConversation.Position == position && wasShown == nowShown)
			{
				// HandleNextClicked was a no-op (e.g. transition/bubble animating) — stop spinning this frame!
				break;
			}
		}
		return num;
	}

	private static void CatchUp()
	{
		MMConversation mmConversation = MMConversation.mmConversation;
		if (mmConversation == null)
		{
			return;
		}
		int wantedPosition = _wantedPosition;
		bool closeWanted = _closeWanted;
		float pendingUntil = _pendingUntil;
		Replaying = true;
		_endingFromPeer = true;
		try
		{
			int num = Press(mmConversation, wantedPosition);
			if (closeWanted)
			{
				if (!MMConversation.isPlaying)
				{
					FinishClose();
					if (num > 0)
					{
						MpLog.Info($"caught up {num} {Pages(num)} and closed with {MpSession.PeerName}");
					}
					return;
				}
				if (Drives)
				{
					mmConversation.Close();
					FinishClose();
					return;
				}
				bool flag = Time.unscaledTime > pendingUntil;
				if ((!WheelOpen(mmConversation) || flag) && (MMConversation.Position >= wantedPosition || flag))
				{
					int num2 = wantedPosition - MMConversation.Position;
					mmConversation.Close();
					FinishClose();
					if (num2 > 0)
					{
						MpLog.Info($"closing the conversation {num2} {Pages(num2)} behind {MpSession.PeerName}");
					}
				}
			}
			else if (MMConversation.Position >= wantedPosition)
			{
				_wantedPosition = -1;
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("following the conversation: " + ex.Message);
		}
		finally
		{
			Replaying = false;
			_endingFromPeer = false;
		}
	}

	public static bool AllowAnswer(int answer)
	{
		if (!Enabled || Replaying)
		{
			return true;
		}
		if (!Drives)
		{
			if (!Mirrored || _mirroredElsewhere)
			{
				return true;
			}
			if (Time.unscaledTime >= _nextAnswerNotice)
			{
				_nextAnswerNotice = Time.unscaledTime + 3f;
				MpSession.Say(MpSession.PeerName + " chooses the answer");
			}
			return false;
		}
		MpSession.Send(MsgId.ConversationAnswer, (NetWriter w) =>
		{
			w.WriteInt(answer);
		}, reliable: true);
		return true;
	}

	private static void OnAnswer(NetReader reader)
	{
		int num = reader.ReadInt();
		if (!Enabled || Drives)
		{
			return;
		}
		MMConversation mmConversation = MMConversation.mmConversation;
		if (!MMConversation.isPlaying || MMConversation.isBark || mmConversation == null)
		{
			return;
		}
		Replaying = true;
		_endingFromPeer = true;
		try
		{
			ConversationObject cURRENT_CONVERSATION = MMConversation.CURRENT_CONVERSATION;
			if (cURRENT_CONVERSATION != null && cURRENT_CONVERSATION.Entries != null && cURRENT_CONVERSATION.Entries.Count > 0)
			{
				_wantedPosition = cURRENT_CONVERSATION.Entries.Count - 1;
				Press(mmConversation, _wantedPosition);
			}
			mmConversation.OnGiveAnswer(num);
			MpLog.Info($"{MpSession.PeerName} answered {num}; following");
		}
		catch (Exception ex)
		{
			MpLog.Warn("following the conversation answer: " + ex.Message);
		}
		finally
		{
			Replaying = false;
			_endingFromPeer = false;
			FinishClose();
		}
	}

	public static void ClosedWithoutEvent()
	{
		LocalEnded(setPlayerToIdle: true, showHud: true);
	}

	private static void LocalEnded(bool setPlayerToIdle, bool showHud)
	{
		int position = MMConversation.Position;
		_startedLocally = false;
		_startedByPeer = false;
		_loggedDriving = false;
		_mirroredElsewhere = false;
		ClearPending();
		if (!_shared)
		{
			return;
		}
		_shared = false;
		if (!_endingFromPeer && Enabled)
		{
			MpSession.Send(MsgId.ConversationEnd, (NetWriter w) =>
			{
				w.WriteInt(position);
			}, reliable: true);
		}
	}

	private static void OnEnd(NetReader reader)
	{
		int num = reader.ReadInt();
		if (!Enabled)
		{
			return;
		}
		_peerEndedOpening = _peerOpening;
		_peerEndedAt = Time.unscaledTime;
		_peerEndedPosition = num;
		if (MMConversation.isPlaying && !(MMConversation.mmConversation == null) && !MMConversation.isBark)
		{
			_wantedPosition = Mathf.Max(_wantedPosition, num);
			_closeWanted = true;
			_pendingUntil = Time.unscaledTime + 3f;
			CatchUp();
		}
	}
}
