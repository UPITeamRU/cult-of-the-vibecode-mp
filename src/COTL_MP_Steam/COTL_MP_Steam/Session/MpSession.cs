using System;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Content;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Sync;
using COTL_MP_Steam.UI;
using Lamb.UI;
using MMTools;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace COTL_MP_Steam.Session;

internal static class MpSession
{
	public const string HostScene = "Base Biome 1";

	public const int MaxGuests = COTL_MP_Steam.Core.Sync.PartySlots.MaxSupportedPlayers - 1;

	private const float PingInterval = 2f;

	private const float HelloTimeout = 15f;

	private static ITransport _transport;

	private static SteamLobby _lobby;

	private static readonly Dictionary<MsgId, Action<RemotePeer, NetReader>> Handlers = new Dictionary<MsgId, Action<RemotePeer, NetReader>>();

	private static readonly Stack<NetWriter> WriterPool = new Stack<NetWriter>();

	private static readonly List<RemotePeer> PeerList = new List<RemotePeer>();

	private static readonly List<CSteamID> Reinvite = new List<CSteamID>();

	private static float _nextPing;

	private static bool _inviteWhenReady;

	public static bool SuppressNextNotice;

	public static ByeReason PendingByeReason;

	public static uint RoomEpoch { get; private set; } = 1u;

	public static bool IsLocalLoopback => _transport != null && _transport.IsLocalLoopback;

	public static uint AdvanceRoomEpoch()
	{
		RoomEpoch = RoomEpoch == uint.MaxValue ? 1u : RoomEpoch + 1u;
		return RoomEpoch;
	}

	public static void SetRoomEpoch(uint epoch)
	{
		RoomEpoch = epoch == 0u ? 1u : epoch;
	}

	internal static NetWriter RentWriter()
	{
		NetWriter writer = WriterPool.Count > 0 ? WriterPool.Pop() : new NetWriter(1024);
		writer.Reset();
		return writer;
	}

	internal static void ReturnWriter(NetWriter writer)
	{
		if (writer != null && WriterPool.Count < 16)
		{
			writer.Reset();
			WriterPool.Push(writer);
		}
	}

	internal static void SetTransport(ITransport transport)
	{
		if (_transport != null)
		{
			_transport.OnPeerConnected -= OnTransportConnected;
			_transport.OnPeerDisconnected -= OnTransportDisconnected;
			_transport.OnPeerMessage -= Dispatch;
		}
		_transport = transport;
		if (_transport != null)
		{
			_transport.OnPeerConnected += OnTransportConnected;
			_transport.OnPeerDisconnected += OnTransportDisconnected;
			_transport.OnPeerMessage += Dispatch;
		}
	}

	internal static string LocalPersonaName()
	{
		if (IsLocalLoopback)
		{
			return LocalUdpTransport.LocalSyntheticName;
		}
		try
		{
			return SteamFriends.GetPersonaName();
		}
		catch
		{
			return "Player";
		}
	}

	public static Role Role { get; private set; }

	public static SessionState State { get; private set; }

	public static IReadOnlyList<RemotePeer> Peers => PeerList;

	public static byte LocalSlot { get; private set; }

	public static CSteamID Peer => Primary?.SteamId ?? CSteamID.Nil;

	public static string PeerName => Primary?.Name ?? "";

	public static int RoundTripMs => Primary?.RoundTripMs ?? (-1);

	public static int SteamPingMs => Primary?.SteamPingMs ?? (-1);

	public static int NetPingMs
	{
		get
		{
			if (SteamPingMs < 0)
			{
				return RoundTripMs;
			}
			return SteamPingMs;
		}
	}

	public static float ConnectedSince { get; private set; }

	public static RejectInfo LastReject { get; private set; }

	public static CSteamID LastLobby { get; private set; } = CSteamID.Nil;

	private static RemotePeer Primary
	{
		get
		{
			RemotePeer remotePeer = PeerList.Find((RemotePeer peer) => peer.Joined);
			if (remotePeer == null)
			{
				if (PeerList.Count <= 0)
				{
					return null;
				}
				remotePeer = PeerList[0];
			}
			return remotePeer;
		}
	}

	public static bool Active => State != SessionState.Idle;

	public static bool IsHost => Role == Role.Host;

	public static bool IsClient => Role == Role.Client;

	public static bool Connected => State == SessionState.Connected;

	public static bool HasLobby => LastLobby != CSteamID.Nil;

	public static bool CanInvite
	{
		get
		{
			if (IsHost && _lobby != null)
			{
				return _lobby.InLobby;
			}
			return false;
		}
	}

	public static bool HostAtBase => SceneManager.GetActiveScene().name == "Base Biome 1";

	public static bool CanRestart
	{
		get
		{
			if (IsHost && Connected && HostAtBase)
			{
				return Slots.InPlayableScene;
			}
			return false;
		}
	}

	public static event Action<RejectInfo> OnRejected;

	public static event Action OnTick;

	public static event Action OnLateTick;

	public static event Action OnStopped;

	public static event Action<RemotePeer> OnPeerLeft;

	public static RemotePeer FindPeer(CSteamID steamId)
	{
		return PeerList.Find((RemotePeer peer) => peer.SteamId == steamId);
	}

	public static void Init()
	{
		if (_transport != null)
		{
			return;
		}
		ITransport transport = LocalUdpTransport.IsEnabled ? (ITransport)new LocalUdpTransport() : new SteamTransport();
		SetTransport(transport);
		_lobby = new SteamLobby();
		if (!IsLocalLoopback)
		{
			_lobby.Init();
			RichPresence.Init();
			RichPresence.OnJoinLobby += OnJoinRequested;
		}
		_lobby.OnCreated += (CSteamID lobby) =>
		{
			RichPresence.Refresh(_lobby);
			if (Reinvite.Count > 0)
			{
				foreach (CSteamID item in Reinvite)
				{
					SteamMatchmaking.InviteUserToLobby(lobby, item);
					MpLog.Info($"session restarted; invited {item.m_SteamID} to the new lobby");
				}
				Reinvite.Clear();
			}
			else
			{
				Toasts.Show(Tone.Info, "i", Lang.Get("MP/Toast/LobbyCreated"), Lang.Get("MP/Toast/LobbyCreated/Detail"));
				if (_inviteWhenReady)
				{
					_inviteWhenReady = false;
					_lobby.Invite();
				}
			}
		};
		_lobby.OnMembersChanged += () =>
		{
			RichPresence.Refresh(_lobby);
		};
		_lobby.OnEnteredWithHost += (CSteamID host) =>
		{
			_transport.Connect(host);
		};
		_lobby.OnFailed += (string reason) =>
		{
			Stop(reason);
		};
		_lobby.OnJoinRequested += OnJoinRequested;
		Register(MsgId.Hello, OnHello);
		Register(MsgId.Welcome, (RemotePeer host, NetReader reader) =>
		{
			string text = reader.ReadString();
			if (text.Length > 0)
			{
				host.Name = text;
			}
			LocalSlot = reader.ReadByte();
			SetRoomEpoch(reader.ReadUInt());
			MpLog.Info($"{host.Name} gave us player slot {LocalSlot}");
			DlcParity.ReceiveHostOwnership(reader);
			Features.Read(reader, host.Name);
			BecomeConnected(host);
		});
		Register(MsgId.Reject, (NetReader reader) =>
		{
			RejectInfo rejectInfo = (LastReject = RejectInfo.Read(reader));
			try
			{
				OnRejected?.Invoke(rejectInfo);
			}
			catch (Exception ex)
			{
				MpLog.Error("while handling a reject: " + ex);
			}
			Stop("rejected: " + rejectInfo.Reason, hostGone: true);
		});
		Register(MsgId.Ping, (RemotePeer peer, NetReader reader) =>
		{
			float stamp = reader.ReadFloat();
			SendTo(peer, MsgId.Pong, (NetWriter w) =>
			{
				w.WriteFloat(stamp);
			}, reliable: false);
		});
		Register(MsgId.Pong, (RemotePeer peer, NetReader reader) =>
		{
			peer.RoundTripMs = Mathf.RoundToInt((Time.realtimeSinceStartup - reader.ReadFloat()) * 1000f);
		});
		Register(MsgId.Bye, (RemotePeer peer, NetReader reader) =>
		{
			ByeCode byeCode = (ByeCode)((reader.Remaining >= 1) ? reader.ReadByte() : 0);
			string text = ((reader.Remaining >= 2) ? reader.ReadString() : "");
			if (IsHost)
			{
				if (byeCode == ByeCode.RestartingForContent)
				{
					MpLog.Info(peer.Name + " is restarting the game (" + text + ")");
				}
				GuestGone(peer, (byeCode == ByeCode.RestartingForContent) ? "the guest is restarting the game" : "the guest left");
			}
			else if (IsClient && byeCode == ByeCode.HostToMenu)
			{
				Stop("the host returned to the main menu", hostGone: true);
			}
			else if (IsClient && byeCode == ByeCode.SessionRestart)
			{
				CSteamID steamId = peer.SteamId;
				CSteamID lastLobby = LastLobby;
				Stop("the host is restarting the session", hostGone: true);
				Rejoiner.Follow(steamId, lastLobby);
			}
			else
			{
				Stop("the host ended the session", hostGone: true);
			}
		});
		HandshakePanel.Register();
		FileTransfer.Register();
		ApiParity.Register();
		DlcParity.Register();
		ModdedSaves.Register();
		ContentSync.Register();
		SaveHandoff.Register();
		PlayerSync.Register();
		LookSync.Register();
		TimeScaleSync.Register();
		DayTimeSync.Register();
		Unstick.Register();
		SceneSync.Register();
		DungeonSync.Register();
		EnemySync.Register();
		HealthSync.Register();
		Presence.Register();
		InteractSync.Register();
		VisualSync.Register();
		ConversationSync.Register();
		PodiumSync.Register();
		MapSync.Register();
		InteractLock.Register();
		ChatBox.Register();
		PingSync.Register();
		TrinketSync.Register();
		StructureSync.Register();
		StructureStateSync.Register();
		StructureDataSync.Register();
		FarmSync.Register();
		RelicLessonSync.Register();
		FishingCatchSync.Register();
		PartySync.Register();
		FollowerSync.Register();
		FollowerRosterSync.Register();
		GuestMirror.Register();
		WeedSync.Register();
		ObjectiveSync.Register();
		SharedRewards.Register();
		FollowerLookSync.Register();
		BaseRoomSync.Register();
		HazardSync.Register();
		CutsceneSync.Register();
		OnboardingSync.Register();
		GoopDoorSync.Register();
		EffectSync.Register();
		Diagnostics.Register();
		CameraSync.Register();
		FollowerMoveSync.Register();
		AllySync.Register();
		FollowerCommandSync.Register();
		RitualSync.Register();
		InventorySync.Register();
		EditorSync.Register();
		SandboxSync.Register();
		MiniBossSync.Register();
		KnucklebonesSync.Register();
		ChoiceMenuSync.Register();
		ProgressSync.Register();
		CultSync.Register();
		SimPauseSync.Register();
		RoutineReplay.Register();
		TutorialSync.Register();
		Checkpoints.Register();
		FlightRecorder.Register();
		ContentSync.OnGuestReady += peer =>
		{
			if (IsHost && Connected && peer.Joined && !peer.WorldRequested)
			{
				peer.WorldRequested = true;
				MpLog.Info("guest has all content; sending the save");
				SaveHandoff.BeginSend(SceneManager.GetActiveScene().name, recipient: peer);
			}
		};
	}

	public static int PendingReliableBytes()
	{
		return _transport?.PendingReliableBytes() ?? int.MaxValue;
	}

	public static int PendingReliableBytes(RemotePeer peer)
	{
		return _transport?.PendingReliableBytes(peer.SteamId) ?? int.MaxValue;
	}

	public static bool LinkStatus(out SteamNetConnectionRealTimeStatus_t status)
	{
		RemotePeer primary = Primary;
		if (primary != null)
		{
			return LinkStatus(primary, out status);
		}
		status = default;
		return false;
	}

	public static bool LinkStatus(RemotePeer peer, out SteamNetConnectionRealTimeStatus_t status)
	{
		status = default;
		if (_transport != null)
		{
			return _transport.TryStatus(peer.SteamId, out status);
		}
		return false;
	}

	public static void Register(MsgId id, Action<NetReader> handler)
	{
		Handlers[id] = (RemotePeer _, NetReader reader) =>
		{
			handler(reader);
		};
	}

	public static void Register(MsgId id, Action<RemotePeer, NetReader> handler)
	{
		Handlers[id] = handler;
	}

	public static void Host(bool inviteWhenReady = false)
	{
		if (!Active)
		{
			if (!Slots.InPlayableScene)
			{
				Say(Lang.Get("MP/Notice/LoadSave"));
				return;
			}
			if (!HostAtBase)
			{
				Say(Lang.Get("MP/Notice/HostFromBase"));
				return;
			}
			Role = Role.Host;
			State = SessionState.Hosting;
			RoomEpoch = 1u;
			_inviteWhenReady = inviteWhenReady;
			_transport.MaxLinks = Math.Max(1, Math.Min(MaxGuests, Plugin.PartySize - 1));
			_transport.Listen();
			if (!IsLocalLoopback)
			{
				_lobby.Create();
			}
		}
	}

	public static void JoinLocal()
	{
		if (!Active && IsLocalLoopback)
		{
			Role = Role.Client;
			State = SessionState.Joining;
			RoomEpoch = 1u;
			LastReject = null;
			HandshakePanel.Hide();
			_transport.Connect(new CSteamID(LocalUdpTransport.HostSteamId));
		}
	}

	public static void RestartSession()
	{
		if (CanRestart)
		{
			List<CSteamID> collection = PeerList.FindAll((RemotePeer peer) => peer.Joined).ConvertAll((RemotePeer peer) => peer.SteamId);
			PendingByeReason = new ByeReason(ByeCode.SessionRestart, "");
			Stop("the host is restarting the session");
			Host();
			if (Active)
			{
				Reinvite.AddRange(collection);
			}
		}
	}

	public static void ApplySendRate()
	{
		_transport?.ApplySendRate();
	}

	public static void Invite()
	{
		_lobby.Invite();
	}

	public static void SetJoinable(bool joinable)
	{
		if (IsHost)
		{
			_lobby.SetJoinable(joinable);
		}
	}

	public static void JoinLobby(CSteamID lobby)
	{
		if (!Active)
		{
			Role = Role.Client;
			State = SessionState.Joining;
			LastReject = null;
			LastLobby = lobby;
			HandshakePanel.Hide();
			_lobby.Join(lobby);
		}
	}

	public static void Rejoin()
	{
		if (!Active && !(LastLobby == CSteamID.Nil))
		{
			OnJoinRequested(LastLobby);
		}
	}

	private static void OnJoinRequested(CSteamID lobby)
	{
		if (Active)
		{
			Say(Lang.Get("MP/Notice/AlreadyInSession"));
		}
		else if (Slots.InPlayableScene)
		{
			Say(Lang.Get("MP/Notice/ReturnToMenu"));
		}
		else
		{
			JoinLobby(lobby);
		}
	}

	private static void OnTransportConnected(CSteamID steamId)
	{
		RemotePeer remotePeer = FindPeer(steamId);
		if (remotePeer == null)
		{
			remotePeer = new RemotePeer
			{
				SteamId = steamId
			};
			PeerList.Add(remotePeer);
		}
		remotePeer.Name = SteamName(steamId) ?? (IsLocalLoopback ? (IsHost ? "LocalGuest" : "LocalHost") : steamId.m_SteamID.ToString());
		remotePeer.ConnectedSince = Time.realtimeSinceStartup;
		if (IsClient)
		{
			remotePeer.Joined = true;
			SendTo(remotePeer, MsgId.Hello, (NetWriter w) =>
			{
				w.WriteUShort(Protocol.Version);
				w.WriteString(Plugin.PluginVer);
				w.WriteString(Application.version);
				w.WriteString(LocalPersonaName());
				ModParity.Write(w);
				DlcParity.Write(w);
				ApiParity.WriteKeys(w);
			}, reliable: true);
		}
	}

	private static void OnTransportDisconnected(CSteamID steamId, string reason)
	{
		if (IsClient)
		{
			Stop(reason, hostGone: true);
			return;
		}
		RemotePeer remotePeer = FindPeer(steamId);
		if (remotePeer != null)
		{
			GuestGone(remotePeer, reason);
		}
	}

	private static void GuestGone(RemotePeer peer, string reason)
	{
		if (peer.Joined && !PeerList.Exists((RemotePeer other) => other != peer && other.Joined))
		{
			Stop(reason);
			return;
		}
		_transport.Close(peer.SteamId, reason);
		PeerList.Remove(peer);
		MpLog.Info(peer.Name + " left the session: " + reason);
		if (peer.Joined)
		{
			Toasts.Show(Tone.Warn, "−", Lang.Get("MP/Toast/PeerLeft", peer.Name));
			OnPeerLeft?.Invoke(peer);
			RichPresence.Refresh(_lobby);
		}
	}

	private static string SteamName(CSteamID steamId)
	{
		if (IsLocalLoopback)
		{
			return steamId.m_SteamID == LocalUdpTransport.HostSteamId ? "LocalHost" : "LocalGuest";
		}
		string friendPersonaName = SteamFriends.GetFriendPersonaName(steamId);
		if (!string.IsNullOrEmpty(friendPersonaName) && !(friendPersonaName == "[unknown]"))
		{
			return friendPersonaName;
		}
		return null;
	}

	private static void DropSilentLinks()
	{
		if (!IsHost)
		{
			return;
		}
		float now = Time.realtimeSinceStartup;
		foreach (RemotePeer item in PeerList.FindAll((RemotePeer p) => !p.Joined && now - p.ConnectedSince > 15f))
		{
			MpLog.Warn($"closing the link from {item.SteamId.m_SteamID}: no handshake within {15f:0}s");
			GuestGone(item, "no handshake");
		}
	}

	private static byte FreeSlot()
	{
		byte slot;
		int guests = Math.Max(1, Math.Min(MaxGuests, Plugin.PartySize - 1));
		for (slot = 1; slot <= guests; slot++)
		{
			if (!PeerList.Exists((RemotePeer peer) => peer.Slot == slot))
			{
				return slot;
			}
		}
		return 0;
	}

	private static void OnHello(RemotePeer peer, NetReader reader)
	{
		if (!IsHost || peer.Joined)
		{
			return;
		}
		ushort num = reader.ReadUShort();
		string text = reader.ReadString();
		string text2 = reader.ReadString();
		string text3 = reader.ReadString();
		bool flag = num == Protocol.Version;
		List<ModParity.ModEntry> guest = (flag ? ModParity.Read(reader) : new List<ModParity.ModEntry>());
		List<uint> guest2 = (flag ? DlcParity.Read(reader) : new List<uint>());
		List<string> guestKeys = (flag ? ApiParity.ReadKeys(reader) : new List<string>());
		string problem = null;
		RejectKind rejectKind = RejectKind.Unknown;
		List<string> list = new List<string>();
		if (!IsLocalLoopback && !_lobby.HasMember(peer.SteamId))
		{
			problem = "you are not in the host's lobby; join through an invite, Discord or the Join a friend list";
			rejectKind = RejectKind.Unknown;
		}
		else if (!flag || text != Plugin.PluginVer)
		{
			problem = string.Format("handshake mismatch, unable to connect: you run COTL MP Steam {0} (protocol {1}), the host runs {2} (protocol {3}); both players need the same version", text, num, Plugin.PluginVer, Protocol.Version);
			rejectKind = RejectKind.Version;
		}
		else if (text2 != Application.version)
		{
			problem = "game version mismatch: you run " + text2 + ", the host runs " + Application.version;
			rejectKind = RejectKind.Version;
		}
		else if (!HostAtBase || !Slots.InPlayableScene)
		{
			problem = "the host is away from their base; try again when they are back";
			rejectKind = RejectKind.HostAway;
		}
		if (problem == null)
		{
			string text4 = ModParity.Describe(ModParity.Diff(ModParity.Local(), guest));
			if (text4 != null)
			{
				if (Plugin.RequireSameMods.Value)
				{
					problem = "handshake mismatch, unable to connect: installed mods differ: " + text4;
					rejectKind = RejectKind.Mods;
				}
				else
				{
					MpLog.Warn("installed mods differ from " + text3 + "'s, connecting anyway (Handshake.RequireSameMods is off): " + text4);
				}
			}
		}
		if (problem == null)
		{
			string text5 = DlcParity.Compare(guest2);
			if (text5 != null)
			{
				MpLog.Info("DLC ownership differs from " + text3 + "'s (" + text5 + "); the guest will mirror ours for the session");
			}
		}
		if (problem == null)
		{
			list = ApiParity.MissingOnGuest(guestKeys);
			if (list.Count > 0)
			{
				problem = "missing content mods: " + ApiParity.DescribeMissing(list);
				rejectKind = RejectKind.ApiKeys;
			}
		}
		byte slot = FreeSlot();
		if (problem == null && slot == 0)
		{
			problem = "the session is full";
			rejectKind = RejectKind.Unknown;
		}
		if (problem != null)
		{
			RejectKind sentKind = rejectKind;
			List<string> sentKeys = ((rejectKind == RejectKind.ApiKeys) ? list : new List<string>());
			SendTo(peer, MsgId.Reject, (NetWriter w) =>
			{
				RejectInfo.Write(w, problem, sentKind, sentKeys);
			}, reliable: true);
			MpLog.Warn("rejected " + text3 + ": " + problem);
			_transport.Close(peer.SteamId, "rejected");
			PeerList.Remove(peer);
			Toasts.Show(Tone.Bad, "×", Lang.Get("MP/Toast/CouldNotJoin", text3, RejectInfo.PillText(rejectKind)), Lang.Get("MP/Toast/CouldNotJoin/Detail"));
			return;
		}
		peer.Name = SteamName(peer.SteamId) ?? text3;
		peer.Slot = slot;
		SendTo(peer, MsgId.Welcome, (NetWriter w) =>
		{
			w.WriteString(LocalPersonaName());
			w.WriteByte(slot);
			w.WriteUInt(RoomEpoch);
			DlcParity.Write(w);
			Features.Write(w);
		}, reliable: true);
		MpLog.Info($"{text3} joined as player slot {slot}");
		DlcParity.LogSessionDlc(DlcParity.Owned());
		peer.Joined = true;
		BecomeConnected(peer);
		PartySync.HostRegister(peer, slot);
		ApiParity.SendTable();
		Slots.EnsureRemoteSlot();
		ContentSync.HostSendManifest(peer);
	}

	private static void BecomeConnected(RemotePeer peer)
	{
		if (State != SessionState.Connected)
		{
			ConnectedSince = Time.realtimeSinceStartup;
		}
		State = SessionState.Connected;
		peer.ConnectedSince = Time.realtimeSinceStartup;
		_nextPing = 0f;
		Toasts.Show(Tone.Ok, "+", IsHost ? Lang.Get("MP/Toast/PeerJoined", peer.Name) : Lang.Get("MP/Toast/JoinedLobby", peer.Name));
		RichPresence.Refresh(_lobby);
		if (IsClient)
		{
			HandshakePanel.ShowJoining();
		}
	}

	private static bool _stopping;

	private static void Cleanup(Action action)
	{
		try { action(); }
		catch (Exception ex) { MpLog.Error($"session cleanup {action.Method.DeclaringType?.Name}.{action.Method.Name}: {ex}"); }
	}

	public static void Stop(string reason, bool hostGone = false)
	{
		if (_stopping) return;
		ByeReason bye = PendingByeReason;
		PendingByeReason = default;
		bool suppressNextNotice = SuppressNextNotice;
		SuppressNextNotice = false;
		if (!Active)
		{
			return;
		}
		MpLog.Info("session over: " + reason);
		if (IsHost && reason == "the host returned to the main menu" && bye.Code == ByeCode.Leave)
		{
			bye.Code = ByeCode.HostToMenu;
		}
		bool wasHost = IsHost;
		bool leaveWorld = IsClient && Slots.InPlayableScene;
		string peerName = PeerName;
		SessionEnd end = SessionEnd.Classify(reason, wasHost, peerName);
		_stopping = true;
		try
		{
			foreach (RemotePeer peer in PeerList.ToArray())
			{
				Cleanup(() => SendTo(peer, MsgId.Bye, w =>
				{
					w.WriteByte((byte)bye.Code);
					w.WriteString(bye.Detail ?? "");
				}, reliable: true));
			}
			Role = Role.None;
			State = SessionState.Idle;
			RoomEpoch = 1u;
			PeerList.Clear();
			LocalSlot = 0;
			ConnectedSince = 0f;
			_inviteWhenReady = false;
			Cleanup(Features.Reset);
			Cleanup(() => _transport.Close(reason));
			Cleanup(() => _lobby.Leave());

			// One failing module must never strand the remaining subscribers or the guest.
			Delegate[] stopped = OnStopped?.GetInvocationList();
			if (stopped != null)
				foreach (Action subscriber in stopped) Cleanup(subscriber);

			if (wasHost) Cleanup(Slots.ReleaseRemoteSlot);
			if (leaveWorld) Cleanup(LeaveHostWorld);
			Cleanup(() => RichPresence.Refresh(_lobby));
			SessionEnd.Present(end, peerName, suppressNextNotice);
		}
		finally { _stopping = false; }
	}

	private static void LeaveHostWorld()
	{
		MpLog.Info("leaving the host's world");
		CoopManager.CoopActive = false;
		SimulationManager.Pause();
		DeviceLightingManager.Reset();
		FollowerManager.Reset();
		StructureManager.Reset();
		UIDynamicNotificationCenter.Reset();
		TwitchManager.Abort();
		MMTransition.ForceShowIcon = true;
		SceneSync.Replaying = true;
		try
		{
			MMTransition.Play(MMTransition.TransitionType.ChangeSceneAutoResume, MMTransition.Effect.BlackFade, "Main Menu", 1f, "", () =>
			{
				DataManager.ResetData();
			});
		}
		finally
		{
			SceneSync.Replaying = false;
		}
	}

	public static void Send(MsgId id, Action<NetWriter> body, bool reliable)
	{
		Send(id, body, reliable, bulk: false);
	}

	public static void Send(MsgId id, Action<NetWriter> body, bool reliable, bool bulk)
	{
		SendExcept(null, id, body, reliable, bulk);
	}

	public static void SendExcept(RemotePeer except, MsgId id, Action<NetWriter> body, bool reliable, bool bulk = false)
	{
		if (_transport == null || Features.Blocks(id) || !PeerList.Exists((RemotePeer peer) => peer != except && peer.Joined))
		{
			return;
		}
		NetWriter writer = RentWriter();
		try
		{
			Write(writer, id, body);
			foreach (RemotePeer peer in PeerList)
			{
				if (peer != except && peer.Joined)
				{
					_transport.Send(peer.SteamId, writer, reliable, bulk);
				}
			}
		}
		finally
		{
			ReturnWriter(writer);
		}
	}

	public static void SendTo(RemotePeer peer, MsgId id, Action<NetWriter> body, bool reliable, bool bulk = false)
	{
		if (_transport != null && peer != null && _transport.IsConnected(peer.SteamId) && !Features.Blocks(id))
		{
			NetWriter writer = RentWriter();
			try
			{
				Write(writer, id, body);
				_transport.Send(peer.SteamId, writer, reliable, bulk);
			}
			finally
			{
				ReturnWriter(writer);
			}
		}
	}

	private static void Write(NetWriter writer, MsgId id, Action<NetWriter> body)
	{
		writer.Reset();
		writer.WriteByte((byte)id);
		body(writer);
	}

	private static void Dispatch(CSteamID sender, NetReader reader)
	{
		RemotePeer remotePeer = FindPeer(sender);
		if (remotePeer == null)
		{
			MpLog.Warn($"dropping a message from {sender.m_SteamID}, who is not in the session");
			return;
		}
		MsgId msgId = (MsgId)reader.ReadByte();
		if ((!IsHost || remotePeer.Joined || msgId == MsgId.Hello) && !Features.Blocks(msgId))
		{
			if (Handlers.TryGetValue(msgId, out var value))
			{
				if (!SceneSync.Defer(msgId, remotePeer, reader, value))
					value(remotePeer, reader);
			}
			else
			{
				MpLog.Warn($"no handler for message {msgId}");
			}
		}
	}

	public static void Tick()
	{
		_transport.Pump();
		if (!IsLocalLoopback)
		{
			_lobby.Tick();
			RichPresence.Tick();
		}
		if (Active)
		{
			OnTick?.Invoke();
		}
		DropSilentLinks();
		if (!Connected || !(Time.realtimeSinceStartup >= _nextPing))
		{
			return;
		}
		_nextPing = Time.realtimeSinceStartup + 2f;
		Send(MsgId.Ping, (NetWriter w) =>
		{
			w.WriteFloat(Time.realtimeSinceStartup);
		}, reliable: false);
		foreach (RemotePeer peer in PeerList)
		{
			peer.SteamPingMs = _transport.SteamPingMs(peer.SteamId);
		}
	}

	public static void LateTick()
	{
		if (Active)
		{
			OnLateTick?.Invoke();
		}
	}

	public static void Say(string text)
	{
		MpLog.Info(text);
		if (!string.IsNullOrEmpty(text))
		{
			Toasts.Show(Tone.Info, "i", char.ToUpperInvariant(text[0]) + text.Substring(1));
		}
	}
}
