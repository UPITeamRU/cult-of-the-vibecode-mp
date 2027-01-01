using System;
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

	private static byte[] _outgoing;

	private static byte[] _outgoingMeta;

	private static int _sentBytes;

	private static int _chunksSent;

	private static string _outgoingScene;

	private static byte[] _incoming;

	private static int _receivedBytes;

	private static string _incomingScene;

	private static bool _outgoingResync;

	private static bool _incomingResync;

	private static byte[] _pendingResyncPayload;

	private static byte[] _pendingResyncMeta;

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
		_outgoing = null;
		_outgoingMeta = null;
		_incoming = null;
		_pendingResyncPayload = null;
		_pendingResyncMeta = null;
		Progress = 0f;
		IncomingBytes = 0L;
	}

	internal static bool ApplyPendingResync()
	{
		byte[] payload = _pendingResyncPayload;
		byte[] meta = _pendingResyncMeta;
		_pendingResyncPayload = null;
		_pendingResyncMeta = null;
		if (payload == null)
		{
			return false;
		}
		if (!Apply(payload, meta))
		{
			MpSession.Stop("the host's refreshed save could not be read", hostGone: true);
			return false;
		}
		return true;
	}

	public static void BeginSend(string sceneName, bool resync = false)
	{
		if (MpSession.IsHost && MpSession.Connected && !Sending)
		{
			_outgoingResync = resync;
			try
			{
				_outgoing = MessagePackSerializer.Serialize(DataManager.Instance, MPSerialization.options);
				_outgoingMeta = MessagePackSerializer.Serialize(DataManager.Instance.MetaData, MPSerialization.options);
			}
			catch (Exception ex)
			{
				MpLog.Error("could not serialise the save: " + ex);
				MpSession.Stop("save could not be serialised");
				return;
			}
			_sentBytes = 0;
			_chunksSent = 0;
			_outgoingScene = sceneName;
			ModdedSaves.Send();
			int total = _outgoing.Length;
			bool isResync = resync;
			MpSession.Send(MsgId.SaveBegin, (NetWriter w) =>
			{
				w.WriteInt(total);
				w.WriteString(sceneName);
				w.WriteBool(isResync);
			}, reliable: true, bulk: true);
			MpLog.Info($"sending the save: {total} bytes to {MpSession.PeerName}");
			// Push initial chunks immediately before Host starts unloading the current scene.
			PumpSend();
		}
	}

	private static void PumpSend()
	{
		if (!Sending || !MpSession.Connected)
		{
			return;
		}
		int num = 4;
		while (num-- > 0 && _sentBytes < _outgoing.Length)
		{
			if (MpSession.PendingReliableBytes() > 786432)
			{
				return;
			}
			int offset = _sentBytes;
			int count = Math.Min(196608, _outgoing.Length - offset);
			int index = _chunksSent;
			MpSession.Send(MsgId.SaveChunk, (NetWriter w) =>
			{
				w.WriteInt(index);
				w.WriteInt(offset);
				w.WriteBytes(_outgoing, offset, count);
			}, reliable: true, bulk: true);
			_sentBytes += count;
			_chunksSent++;
			Progress = (float)_sentBytes / (float)_outgoing.Length;
		}
		if (_sentBytes >= _outgoing.Length)
		{
			byte[] meta = _outgoingMeta;
			MpSession.Send(MsgId.SaveEnd, (NetWriter w) =>
			{
				w.WriteBytes(meta, 0, meta.Length);
			}, reliable: true, bulk: true);
			MpLog.Info($"save sent in {_chunksSent} chunks");
			_outgoing = null;
			_outgoingMeta = null;
		}
	}

	private static void OnSaveBegin(NetReader reader)
	{
		if (MpSession.IsClient)
		{
			int num = reader.ReadInt();
			_incomingScene = reader.ReadString();
			_incomingResync = reader.ReadBool();
			if (num <= 0 || num > 268435456)
			{
				MpSession.Stop("save size is not plausible: " + num);
				return;
			}
			StructureSync.DiscardDeferred();
			_incoming = new byte[num];
			_receivedBytes = 0;
			Progress = 0f;
			IncomingBytes = num;
			MpSession.Say($"receiving the host's world ({num / 1024} KB)");
		}
	}

	private static void OnSaveChunk(NetReader reader)
	{
		if (Receiving)
		{
			reader.ReadInt();
			int num = reader.ReadInt();
			byte[] array = reader.ReadBytes();
			if (num < 0 || num + array.Length > _incoming.Length)
			{
				MpSession.Stop("save chunk out of range");
				return;
			}
			Buffer.BlockCopy(array, 0, _incoming, num, array.Length);
			_receivedBytes += array.Length;
			Progress = (float)_receivedBytes / (float)_incoming.Length;
		}
	}

	private static void OnSaveEnd(NetReader reader)
	{
		if (!Receiving)
		{
			return;
		}
		byte[] meta = reader.ReadBytes();
		if (_receivedBytes != _incoming.Length)
		{
			MpSession.Stop($"save incomplete: {_receivedBytes} of {_incoming.Length} bytes");
			return;
		}
		byte[] incoming = _incoming;
		string incomingScene = _incomingScene;
		_incoming = null;
		if (_incomingResync)
		{
			MpLog.Info($"refreshed save received ({incoming.Length} bytes)");
			if (SceneSync.HasPending)
			{
				// Apply inside MMTransition.Play's black-fade callback so the visible old scene doesn't freeze first.
				_pendingResyncPayload = incoming;
				_pendingResyncMeta = meta;
				SceneSync.RunPending();
			}
			else if (!Apply(incoming, meta))
			{
				MpSession.Stop("the host's refreshed save could not be read", hostGone: true);
			}
		}
		else
		{
			MpLog.Info($"save received ({incoming.Length} bytes); entering {incomingScene}");
			HandshakePanel.ShowLoading();
			EnterHostWorld(incoming, meta, incomingScene);
		}
	}

	private static void EnterHostWorld(byte[] payload, byte[] meta, string scene)
	{
		MonoSingleton<UINavigatorNew>.Instance?.Clear();
		AudioManager.Instance?.StopCurrentMusic();
		CoopManager.CoopActive = true;
		SceneSync.Replaying = true;
		try
		{
			MMTransition.Play(MMTransition.TransitionType.ChangeRoomWaitToResume, MMTransition.Effect.BlackFade, scene, 3f, "", () =>
			{
				AudioManager.Instance?.StopCurrentMusic();
				if (!Apply(payload, meta))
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

	private static bool Apply(byte[] payload, byte[] meta)
	{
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
