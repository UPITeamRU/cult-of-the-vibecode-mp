using System;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Patches;
using COTL_MP_Steam.Sync;
using COTL_MP_Steam.UI;
using Data.ReadWrite.Conversion;
using Data.Serialization;
using MMTools;
using MessagePack;
using src.UINavigator;

namespace COTL_MP_Steam.Session;

internal static class SaveHandoff
{
	private const int ChunkBytes = 196608;

	private const int MaxPendingBytes = 786432;

	internal sealed class World
	{
		internal uint Epoch;
		internal string Scene;
		internal bool Resync;
		internal byte[] Payload;
		internal byte[] Meta;
		internal NetReader Mods;
		internal Action<NetWriter> WriteMods;
		internal readonly List<RemotePeer> Recipients = new();
	}

	private static World _outgoing;
	private static readonly Queue<World> Joins = new();
	private static World _queued;
	private static World _incoming;
	private static int _session;
	private static int _sentBytes;
	private static int _chunksSent;
	private static int _receivedBytes;
	private static int _chunksReceived;

	public static bool Sending => _outgoing != null;

	public static bool Receiving => _incoming != null;

	public static float Progress { get; private set; }

	public static long IncomingBytes { get; private set; }

	public static long ReceivedBytes => _receivedBytes;

	public static event Action OnWorldReceived;

	public static void Register()
	{
		MpSession.Register(MsgId.SaveBegin, OnSaveBegin);
		MpSession.Register(MsgId.SaveChunk, OnSaveChunk);
		MpSession.Register(MsgId.SaveEnd, OnSaveEnd);
		MpSession.OnTick += PumpSend;
		MpSession.OnStopped += Reset;
	}

	private static void Reset()
	{
		_session++;
		_outgoing = _queued = _incoming = null;
		Joins.Clear();
		_sentBytes = _chunksSent = _receivedBytes = _chunksReceived = 0;
		Progress = 0f;
		IncomingBytes = 0L;
	}

	internal static bool ApplyResync(World world)
	{
		if (!MpSession.IsClient) return false;
		if (TryApply(world)) return true;
		MpSession.Stop("the host's refreshed save could not be read", hostGone: true);
		return false;
	}

	public static void BeginSend(string sceneName, bool resync = false, RemotePeer recipient = null)
	{
		if (!MpSession.IsHost || !MpSession.Connected) return;
		World world;
		try
		{
			world = new World
			{
				Epoch = MpSession.RoomEpoch,
				Scene = sceneName,
				Resync = resync,
				Payload = MessagePackSerializer.Serialize(DataManager.Instance, MPSerialization.options),
				Meta = MessagePackSerializer.Serialize(DataManager.Instance.MetaData, MPSerialization.options),
				WriteMods = ModdedSaves.Capture()
			};
		}
		catch (Exception ex)
		{
			MpLog.Error("could not serialise the save: " + ex);
			MpSession.Stop("save could not be serialised");
			return;
		}

		// Freeze recipients at SaveBegin. A later join must never see another guest's
		// initial load or receive the tail of an already active bulk stream.
		if (recipient != null) world.Recipients.Add(recipient);
		else foreach (RemotePeer peer in MpSession.Peers)
			if (peer.Joined) world.Recipients.Add(peer);

		if (Sending)
		{
			if (resync) _queued = world;
			else Joins.Enqueue(world);
			return;
		}
		StartSend(world);
		PumpSend();
	}

	private static void Send(MsgId id, Action<NetWriter> write)
	{
		foreach (RemotePeer peer in _outgoing.Recipients)
			if (MpSession.FindPeer(peer.SteamId) == peer)
				MpSession.SendTo(peer, id, write, reliable: true, bulk: true);
	}

	private static void StartSend(World world)
	{
		_outgoing = world;
		_sentBytes = _chunksSent = 0;
		Send(MsgId.SaveBegin, w =>
		{
			w.WriteInt(world.Payload.Length);
			w.WriteString(world.Scene);
			w.WriteBool(world.Resync);
			w.WriteUInt(world.Epoch);
		});
		Send(MsgId.ModSaves, world.WriteMods);
		world.WriteMods = null;
		MpLog.Info($"sending the save: {world.Payload.Length} bytes to {MpSession.PeerName} (epoch {world.Epoch})");
	}

	private static void PumpSend()
	{
		if (!Sending || !MpSession.Connected)
		{
			return;
		}
		int num = 4;
		while (num-- > 0 && _sentBytes < _outgoing.Payload.Length)
		{
			if (MpSession.PendingReliableBytes() > MaxPendingBytes)
			{
				return;
			}
			int offset = _sentBytes;
			int count = Math.Min(ChunkBytes, _outgoing.Payload.Length - offset);
			int index = _chunksSent;
			Send(MsgId.SaveChunk, (NetWriter w) =>
			{
				w.WriteInt(index);
				w.WriteInt(offset);
				w.WriteBytes(_outgoing.Payload, offset, count);
			});
			_sentBytes += count;
			_chunksSent++;
			Progress = (float)_sentBytes / (float)_outgoing.Payload.Length;
		}
		if (_sentBytes >= _outgoing.Payload.Length)
		{
			byte[] meta = _outgoing.Meta;
			Send(MsgId.SaveEnd, (NetWriter w) =>
			{
				w.WriteBytes(meta, 0, meta.Length);
			});
			MpLog.Info($"save sent in {_chunksSent} chunks");
			_outgoing = null;
			if (Joins.Count > 0) StartSend(Joins.Dequeue());
			else if (_queued != null)
			{
				StartSend(_queued);
				_queued = null;
			}
		}
	}

	private static void OnSaveBegin(NetReader reader)
	{
		if (MpSession.IsClient)
		{
			int num = reader.ReadInt();
			string scene = reader.ReadString();
			bool resync = reader.ReadBool();
			uint epoch = reader.ReadUInt();
			if (Receiving || epoch == 0)
			{
				MpSession.Stop("invalid save stream");
				return;
			}
			if (num <= 0 || num > 268435456)
			{
				MpSession.Stop("save size is not plausible: " + num);
				return;
			}
			StructureSync.DiscardDeferred();
			_incoming = new World { Scene = scene, Epoch = epoch, Resync = resync, Payload = new byte[num] };
			_receivedBytes = _chunksReceived = 0;
			Progress = 0f;
			IncomingBytes = num;
			MpSession.Say($"receiving the host's world ({num / 1024} KB)");
		}
	}

	internal static void OnModSaves(NetReader reader)
	{
		if (MpSession.IsClient && Receiving)
			_incoming.Mods = reader.CopyRemaining();
	}

	private static void OnSaveChunk(NetReader reader)
	{
		if (Receiving)
		{
			int index = reader.ReadInt();
			int num = reader.ReadInt();
			byte[] array = reader.ReadBytes();
			if (index != _chunksReceived || num != _receivedBytes || array.Length == 0 || array.Length > _incoming.Payload.Length - num)
			{
				MpSession.Stop("save chunk out of range");
				return;
			}
			Buffer.BlockCopy(array, 0, _incoming.Payload, num, array.Length);
			_chunksReceived++;
			_receivedBytes += array.Length;
			Progress = (float)_receivedBytes / (float)_incoming.Payload.Length;
		}
	}

	private static void OnSaveEnd(NetReader reader)
	{
		if (!Receiving)
		{
			return;
		}
		byte[] meta = reader.ReadBytes();
		if (_receivedBytes != _incoming.Payload.Length)
		{
			MpSession.Stop($"save incomplete: {_receivedBytes} of {_incoming.Payload.Length} bytes");
			return;
		}
		World world = _incoming;
		world.Meta = meta;
		_incoming = null;
		if (world.Resync)
		{
			MpLog.Info($"refreshed save received ({world.Payload.Length} bytes, epoch {world.Epoch})");
			SceneSync.ReceiveWorld(world);
		}
		else
		{
			MpLog.Info($"save received ({world.Payload.Length} bytes); entering {world.Scene}");
			HandshakePanel.ShowLoading();
			EnterHostWorld(world);
		}
	}

	private static void EnterHostWorld(World world)
	{
		int session = _session;
		MonoSingleton<UINavigatorNew>.Instance?.Clear();
		AudioManager.Instance?.StopCurrentMusic();
		CoopManager.CoopActive = true;
		SceneSync.Replaying = true;
		try
		{
			MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, world.Scene, 3f, "", () =>
			{
				if (session != _session || !MpSession.IsClient) return;
				AudioManager.Instance?.StopCurrentMusic();
				if (!TryApply(world))
				{
					MpSession.Stop("the host's save could not be read");
				}
				else
				{
					UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
					if (instance != null)
					{
						instance.LockInput = (instance.LockNavigation = false);
					}
					HandshakePanel.Hide();
				}
			});
		}
		finally
		{
			SceneSync.Replaying = false;
		}
	}

	private static bool TryApply(World world)
	{
		try { return Apply(world); }
		catch (Exception ex)
		{
			MpLog.Error("could not install the host's world: " + ex);
			return false;
		}
	}

	private static bool Apply(World world)
	{
		byte[] payload = world.Payload;
		byte[] meta = world.Meta;
		DataManager dataManager;
		try
		{
			dataManager = MessagePackSerializer.Deserialize<DataManager>(payload, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Error("could not deserialise the host's save: " + ex);
			return false;
		}
		if (ApiParity.HasMaps)
		{
			int num = SaveRemap.Apply(dataManager, ApiParity.Maps);
			MpLog.Info($"remapped {num} COTL_API ids in the host's save");
		}
		bool wasPaused = SimulationManager.IsPaused;
		SimPauseSync.SetPausedLocal(paused: true);
		try
		{
			MenuPatches.PruneStaleMenus(clearForceBlock: true);
			FollowerLocation prevLoc = PlayerFarming.Location;
			FollowerLocation prevLast = PlayerFarming.LastLocation;
			try
			{
				StructureManager.Reset();
			}
			catch (Exception exResetStruct)
			{
				MpLog.Warn("resetting structures before save apply: " + exResetStruct.Message);
			}
			try
			{
				FollowerManager.Reset();
			}
			catch (Exception exResetFollower)
			{
				MpLog.Warn("resetting followers before save apply: " + exResetFollower.Message);
			}
			PlayerFarming.Location = prevLoc;
			PlayerFarming.LastLocation = prevLast;
			StructureSync.ResetForSave();
			StructureDataSync.ResetForSave();
			StructureStateSync.ResetForSave();
			FarmSync.ResetForSave();
			FollowerMoveSync.ResetForSave();
			FollowerSync.ResetForSave();
			FollowerRosterSync.ResetForSave();

			DataManager.Instance = dataManager;
			if (dataManager.Followers != null && dataManager.Followers.Count > 1)
			{
				dataManager.Followers.Sort((FollowerInfo a, FollowerInfo b) => a.ID.CompareTo(b.ID));
			}
			dataManager.Objectives?.RemoveAll((ObjectivesData x) => x == null);
			dataManager.CompletedObjectives?.RemoveAll((ObjectivesData x) => x == null);
			dataManager.FailedObjectives?.RemoveAll((ObjectivesData x) => x == null);
			dataManager.CompletedObjectivesHistory?.RemoveAll((ObjectivesDataFinalized x) => x == null);
			dataManager.FailedObjectivesHistory?.RemoveAll((ObjectivesDataFinalized x) => x == null);
			COTLDataConversion.ConvertObjectiveIDs(dataManager);
			COTLDataConversion.UpgradeTierMismatchFix(dataManager);
			MetaData metaData = MetaData.Default(dataManager);
			if (meta != null && meta.Length != 0)
			{
				try
				{
					metaData = MessagePackSerializer.Deserialize<MetaData>(meta, MPSerialization.options);
				}
				catch (Exception ex2)
				{
					MpLog.Warn("meta data unreadable, using defaults: " + ex2.Message);
				}
			}
			dataManager.MetaData = metaData;
			DifficultyManager.ForceDifficulty(dataManager.MetaData.Difficulty);
			dataManager.DisableSaving = true;
			SaveAndLoad.Loaded = true;
			if (world.Mods != null)
			{
				try { ModdedSaves.Apply(world.Mods); }
				catch (Exception ex) { MpLog.Warn("invalid modded save data: " + ex.Message); }
			}
			SaveAndLoad.OnLoadComplete?.Invoke();
			MpLog.Info("now visiting " + (string.IsNullOrWhiteSpace(dataManager.CultName) ? MpSession.PeerName + "'s cult" : dataManager.CultName));
			try
			{
				OnWorldReceived?.Invoke();
			}
			catch (Exception ex3)
			{
				MpLog.Warn("after the host's world landed: " + ex3.Message);
			}
			return true;
		}
		finally
		{
			if (!wasPaused)
			{
				SimPauseSync.SetPausedLocal(paused: false);
			}
		}
	}
}
