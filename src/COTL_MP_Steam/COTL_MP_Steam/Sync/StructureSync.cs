using System;
using System.Collections.Generic;
using COTL_MP_Steam.Api;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Core.Sync;
using COTL_MP_Steam.Net;
using COTL_MP_Steam.Session;
using Data.Serialization;
using MMTools;
using MessagePack;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class StructureSync
{
	private sealed class Scope : IDisposable
	{
		private readonly bool _previous;

		public Scope(bool previous)
		{
			_previous = previous;
		}

		public void Dispose()
		{
			Applying = _previous;
		}
	}

	private const float GhostInterval = 0.1f;

	private const float ProgressInterval = 0.25f;

	internal static bool Applying;

	// Save bytes describe a point in time. Keep later mutations ordered while
	// the guest is still in the menu or the destination scene is loading.
	private static readonly Queue<Action> Deferred = new();

	internal static void DiscardDeferred() => Deferred.Clear();

	private static bool WorldReady => !SaveHandoff.Receiving && !SceneSync.HasPending &&
		!MMTransition.IsPlaying && Slots.InPlayableScene && Slots.Local != null &&
		LocationManager.LocationManagers != null && LocationManager.LocationManagers.Count > 0;

	private static void ApplyWhenReady(Action apply)
	{
		if (Deferred.Count == 0 && WorldReady)
			apply();
		else if (Deferred.Count < 2048)
			Deferred.Enqueue(apply);
		else
			Diagnostics.Count("structure-backlog-full");
	}

	internal static int ForcedNextStructureId;

	// Keep locally generated berries, temporary objects and speculative builds
	// out of the host's ascending save ID space. Never re-key a registered brain.
	internal const int GuestIdStart = 1 << 30;
	private static int _nextGuestId = GuestIdStart;

	internal static int NextGuestId()
	{
		int id;
		do { id = _nextGuestId++; } while (StructureBrain.TryFindBrainByID(in id, out _));
		return id;
	}

	internal static Vector3? ForcedNextStructureOffset;

	internal static readonly StructureMatchRegistry Registry = new StructureMatchRegistry();

	private static float _nextGhost;

	private static float _nextProgress;

	private static bool _ghostShown;

	private static GameObject _remoteGhost;

	private static SpriteRenderer _remoteGhostSprite;

	private static int _placingDepth;

	private static readonly Dictionary<StructureBrain, float> DirtyBrains = new Dictionary<StructureBrain, float>();

	private const float LocalHitWindowSeconds = 3f;

	private static float _localHitAt = -100f;

	private static readonly Dictionary<int, float> RemovedIds = new Dictionary<int, float>();

	internal static IDisposable Suppress()
	{
		bool applying = Applying;
		Applying = true;
		return new Scope(applying);
	}

	internal static void ResetForSave()
	{
		DirtyBrains.Clear();
		Registry.Clear();
		RemovedIds.Clear();
		_lastRegistrySyncFrame = -1;
		ForcedNextStructureId = 0;
		ForcedNextStructureOffset = null;
		HideRemoteGhost();
	}

	public static void Register()
	{
		MpSession.Register(MsgId.StructurePlaced, OnPlaced);
		MpSession.Register(MsgId.BuildProgress, OnProgress);
		MpSession.Register(MsgId.StructureRemoved, OnRemoved);
		MpSession.Register(MsgId.PlacementGhost, OnGhost);
		MpSession.Register(MsgId.StructureRefused, OnRefused);
		MpSession.Register(MsgId.StructureSpawned, OnSpawned);
		MpSession.Register(MsgId.StructureBuildComplete, OnBuildComplete);
		MpSession.OnTick += Tick;
		MpSession.OnStopped += ResetForSave;
		MpSession.OnStopped += DiscardDeferred;
	}

	internal static NetVec3 ToNet(Vector3 v) => new NetVec3(v.x, v.y, v.z);

	internal static void SyncRegistry()
	{
		if (_lastRegistrySyncFrame == Time.frameCount)
		{
			return;
		}
		_lastRegistrySyncFrame = Time.frameCount;
		List<StructureBrain> allBrains = StructureBrain.AllBrains;
		if (allBrains == null)
		{
			return;
		}
		HashSet<int> alive = new HashSet<int>();
		foreach (StructureBrain brain in allBrains)
		{
			if (brain?.Data != null)
			{
				alive.Add(brain.Data.ID);
				Registry.Upsert(new StructureRecord(brain.Data.ID, (int)brain.Data.Type, ToNet(brain.Data.Position), IsSite(brain)));
			}
		}
		// Keep Registry fresh if count drifted
		if (Registry.Count > alive.Count + 32)
		{
			Registry.Clear();
			foreach (StructureBrain brain in allBrains)
			{
				if (brain?.Data != null)
				{
					Registry.Upsert(new StructureRecord(brain.Data.ID, (int)brain.Data.Type, ToNet(brain.Data.Position), IsSite(brain)));
				}
			}
		}
	}

	private static int ToWire(StructureBrain.TYPES type)
	{
		return ApiParity.ToWire(typeof(StructureBrain.TYPES).Name, (int)type);
	}

	private static StructureBrain.TYPES FromWire(int id)
	{
		return (StructureBrain.TYPES)ApiParity.FromWire(typeof(StructureBrain.TYPES).Name, id);
	}

	internal static bool IsSite(StructureBrain brain)
	{
		if (!(brain is Structures_BuildSite))
		{
			return brain is Structures_BuildSiteProject;
		}
		return true;
	}

	private static bool Finished(StructureBrain brain)
	{
		if (!(brain is Structures_BuildSite { ProgressFinished: not false }))
		{
			if (brain is Structures_BuildSiteProject structures_BuildSiteProject)
			{
				return structures_BuildSiteProject.ProgressFinished;
			}
			return false;
		}
		return true;
	}

	internal static StructureBrain FindBrain(int structureId, StructureBrain.TYPES type, Vector3 position, bool? site = null, float fallbackRadius = StructureMatchRegistry.DefaultFallbackRadius)
	{
		SyncRegistry();
		if (Registry.TryMatch(structureId, (int)type, ToNet(position), out StructureRecord matched, site, fallbackRadius))
		{
			int matchedId = matched.StructureId;
			if (StructureBrain.TryFindBrainByID(in matchedId, out var byMatched) && byMatched?.Data != null)
			{
				return byMatched;
			}
		}
		if (structureId > 0 && StructureBrain.TryFindBrainByID(in structureId, out var byId) && byId?.Data != null && byId.Data.Type == type && (!site.HasValue || IsSite(byId) == site.Value))
		{
			return byId;
		}
		StructureBrain result = null;
		float bestSq = fallbackRadius * fallbackRadius;
		foreach (StructureBrain allBrain in StructureBrain.AllBrains)
		{
			if (allBrain?.Data != null && allBrain.Data.Type == type && (!site.HasValue || IsSite(allBrain) == site.Value))
			{
				float sqrMagnitude = (allBrain.Data.Position - position).sqrMagnitude;
				if (sqrMagnitude < bestSq)
				{
					result = allBrain;
					bestSq = sqrMagnitude;
				}
			}
		}
		return result;
	}

	private static StructureBrain FindBrain(StructureBrain.TYPES type, Vector3 position, bool? site = null)
	{
		return FindBrain(0, type, position, site);
	}

	public static void LocalBuilt(PlacementRegion region, StructureBrain.TYPES type, Vector3 position, Vector2Int gridPosition, Vector2Int bounds)
	{
		if (!Applying && MpSession.Connected && !(region == null))
		{
			int direction = region.direction;
			int rotation = region.Rotation;
			int wireType = ToWire(type);
			StructureBrain placed = FindBrain(0, StructureBrain.TYPES.BUILD_SITE, position, site: true, 1.5f)
				?? FindBrain(0, StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT, position, site: true, 1.5f)
				?? FindBrain(0, type, position, null, 1.5f);
			int placedId = placed?.Data?.ID ?? 0;
			if (placed?.Data != null)
			{
				Registry.Upsert(new StructureRecord(placed.Data.ID, (int)placed.Data.Type, ToNet(placed.Data.Position), IsSite(placed)));
			}
			MpSession.Send(MsgId.StructurePlaced, (NetWriter w) =>
			{
				w.WriteInt(wireType);
				w.WriteVector3(position);
				w.WriteInt(gridPosition.x);
				w.WriteInt(gridPosition.y);
				w.WriteInt(bounds.x);
				w.WriteInt(bounds.y);
				w.WriteInt(direction);
				w.WriteInt(rotation);
				w.WriteInt(placedId);
			}, reliable: true);
			MpLog.Info($"placed {type} (id {placedId}) at {position}; told {MpSession.PeerName}");
		}
	}

	private static StructureBrain FindByGridOrNear(int structureId, StructureBrain.TYPES type, Vector2Int gridPos, Vector3 position, bool? site, float fallbackRadius, bool checkGrid = true)
	{
		if (structureId > 0 && StructureBrain.TryFindBrainByID(in structureId, out var byId) && byId?.Data != null && byId.Data.Type == type && (!site.HasValue || IsSite(byId) == site.Value))
		{
			return byId;
		}
		if (checkGrid && gridPos != new Vector2Int(-1, -1))
		{
			foreach (StructureBrain allBrain in StructureBrain.AllBrains)
			{
				if (allBrain?.Data != null && allBrain.Data.Type == type && (!site.HasValue || IsSite(allBrain) == site.Value) && !allBrain.Data.IgnoreGrid && !allBrain.Data.DoesNotOccupyGrid && allBrain.Data.GridTilePosition == gridPos && (allBrain.Data.Position - position).sqrMagnitude < 4f)
				{
					return allBrain;
				}
			}
		}
		return FindBrain(structureId, type, position, site, fallbackRadius);
	}

	private static void OnPlaced(NetReader reader)
	{
		StructureBrain.TYPES tYPES = FromWire(reader.ReadInt());
		Vector3 position = reader.ReadVector3();
		Vector2Int gridPosition = new Vector2Int(reader.ReadInt(), reader.ReadInt());
		Vector2Int bounds = new Vector2Int(reader.ReadInt(), reader.ReadInt());
		int direction = reader.ReadInt();
		int rotation = reader.ReadInt();
		int hostId = reader.Remaining >= 4 ? reader.ReadInt() : 0;
		if (SaveHandoff.Receiving || SceneSync.HasPending)
		{
			return;
		}
		PlacementRegion instance = PlacementRegion.Instance;
		if (instance == null)
		{
			MpLog.Warn($"{MpSession.PeerName} placed {tYPES} but there is no placement region here");
			return;
		}
		bool isHost = MpSession.IsHost;
		if (isHost && !StructuresData.CanAfford(tYPES))
		{
			int wireType = ToWire(tYPES);
			MpSession.Send(MsgId.StructureRefused, (NetWriter w) =>
			{
				w.WriteInt(wireType);
				w.WriteVector3(position);
			}, reliable: true);
			MpLog.Info($"{MpSession.PeerName} placed {tYPES} at {position} but the cult cannot afford it; refused");
			return;
		}
		int direction2 = instance.direction;
		int rotation2 = instance.Rotation;
		bool isPath = instance.isPath;
		using (Suppress())
		{
			try
			{
				instance.direction = direction;
				instance.Rotation = rotation;
				instance.isPath = StructureBrain.IsPath(tYPES);
				if (!isHost && hostId > 0 && !StructureBrain.TryFindBrainByID(in hostId, out _))
				{
					ForcedNextStructureId = hostId;
				}
				instance.Build(tYPES, position, gridPosition, bounds, !isHost, false);
				if (!isHost && hostId > 0)
				{
					SyncHostIdOnLocal(hostId, tYPES, position);
				}
				MpLog.Info(string.Format("{0} placed {1} at {2}{3}", MpSession.PeerName, tYPES, position, isHost ? ", cost taken from the cult's inventory" : ""));
			}
			catch (Exception ex)
			{
				MpLog.Warn($"placing {tYPES} for {MpSession.PeerName}: {ex.Message}");
			}
			finally
			{
				ForcedNextStructureId = 0;
				ForcedNextStructureOffset = null;
				instance.direction = direction2;
				instance.Rotation = rotation2;
				instance.isPath = isPath;
			}
		}
		if (isHost)
		{
			InventorySync.MarkDirty();
		}
	}

	private static void SyncHostIdOnLocal(int hostId, StructureBrain.TYPES builtOrTargetType, Vector3 position)
	{
		StructureBrain local = FindBrain(0, StructureBrain.TYPES.BUILD_SITE, position, site: true, 1.5f)
			?? FindBrain(0, StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT, position, site: true, 1.5f)
			?? FindBrain(0, builtOrTargetType, position, null, 1.5f);
		if (local?.Data != null)
		{
			Registry.Upsert(new StructureRecord(local.Data.ID, (int)local.Data.Type, ToNet(local.Data.Position), IsSite(local)));
			if (DataManager.Instance != null && DataManager.Instance.StructureID < hostId)
			{
				DataManager.Instance.StructureID = hostId;
			}
		}
	}

	public static void EnterPlacement()
	{
		_placingDepth++;
	}

	public static void ExitPlacement()
	{
		if (_placingDepth > 0)
		{
			_placingDepth--;
		}
	}

	/// <summary>
	/// BUG-05: Authoritative host broadcast when a Structures_BuildSite or Structures_BuildSiteProject
	/// finishes building (e.g. TEMPLE). Guarantees Guest removes the site and materializes the
	/// finished structure with Host's exact StructureID and data.
	/// </summary>
	public static void HostSiteBuilt(int siteId, Vector3 sitePos, Vector2Int gridPos, StructureBrain.TYPES finishedType, FollowerLocation location)
	{
		if (!MpSession.IsHost || !MpSession.Connected || Applying)
		{
			return;
		}
		StructureBrain finished = FindBrain(0, finishedType, sitePos, site: false, 2.5f);
		if (finished?.Data == null)
		{
			foreach (StructureBrain allBrain in StructureBrain.AllBrains)
			{
				if (allBrain?.Data != null && allBrain.Data.Type == finishedType && allBrain.Data.GridTilePosition == gridPos)
				{
					finished = allBrain;
					break;
				}
			}
		}
		if (finished?.Data == null)
		{
			MpLog.Warn($"host build site {siteId} finished {finishedType} at {sitePos}, but could not locate finished brain to sync");
			return;
		}
		StructuresData data = finished.Data;
		Registry.MarkRemoved(siteId, (int)StructureBrain.TYPES.BUILD_SITE, ToNet(sitePos), Time.unscaledTime);
		Registry.Upsert(new StructureRecord(data.ID, (int)data.Type, ToNet(data.Position), isSite: false));
		byte[] payload;
		try
		{
			payload = MessagePackSerializer.Serialize(data, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"packing completed {finishedType} for {MpSession.PeerName}: {ex.Message}");
			return;
		}
		int wireLocation = ApiParity.ToWire("FollowerLocation", (int)location);
		int wireType = ToWire(finishedType);
		int finishedId = data.ID;
		Vector3 worldPos = data.Position;
		Vector2Int finishedGrid = data.GridTilePosition;
		MpSession.Send(MsgId.StructureBuildComplete, (NetWriter w) =>
		{
			w.WriteInt(siteId);
			w.WriteVector3(sitePos);
			w.WriteInt(wireLocation);
			w.WriteInt(wireType);
			w.WriteInt(finishedId);
			w.WriteInt(finishedGrid.x);
			w.WriteInt(finishedGrid.y);
			w.WriteVector3(worldPos);
			w.WriteBytes(payload, 0, payload.Length);
		}, reliable: true);
		MpLog.Info($"build site {siteId} completed {finishedType} (id {finishedId}) at {worldPos}; told {MpSession.PeerName}");
	}

	private static void OnBuildComplete(NetReader reader)
	{
		int siteId = reader.ReadInt();
		Vector3 sitePos = reader.ReadVector3();
		FollowerLocation location = (FollowerLocation)ApiParity.FromWire("FollowerLocation", reader.ReadInt());
		StructureBrain.TYPES finishedType = FromWire(reader.ReadInt());
		int finishedId = reader.ReadInt();
		Vector2Int gridPos = new Vector2Int(reader.ReadInt(), reader.ReadInt());
		Vector3 worldPos = reader.ReadVector3();
		byte[] payload = reader.ReadBytes();
		if (!MpSession.IsClient || !MpSession.Connected || SaveHandoff.Receiving || SceneSync.HasPending)
		{
			return;
		}
		StructuresData builtData = null;
		if (payload != null && payload.Length > 0)
		{
			try
			{
				builtData = MessagePackSerializer.Deserialize<StructuresData>(payload, MPSerialization.options);
			}
			catch (Exception ex)
			{
				MpLog.Warn($"unpacking completed {finishedType} from host: {ex.Message}");
			}
		}
		using (Suppress())
		{
			try
			{
				// 1. Remove any matching unfinished build site (exact ID, exact grid tile, or tight 0.45u radius)
				StructureBrain site = FindByGridOrNear(siteId, StructureBrain.TYPES.BUILD_SITE, gridPos, sitePos, site: true, 0.45f)
					?? FindByGridOrNear(siteId, StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT, gridPos, sitePos, site: true, 0.45f);
				if (site != null)
				{
					RemoveBrain(site);
					Registry.MarkRemoved(site.Data?.ID ?? siteId, (int)(site.Data?.Type ?? StructureBrain.TYPES.BUILD_SITE), ToNet(sitePos), Time.unscaledTime);
				}

				// 2. Check if finished structure already exists on Guest (never match adjacent same-type buildings!)
				StructureBrain existing = FindByGridOrNear(finishedId, finishedType, gridPos, worldPos, site: false, 0.45f);
				if (existing?.Data != null)
				{
					Registry.Upsert(new StructureRecord(existing.Data.ID, (int)existing.Data.Type, ToNet(existing.Data.Position), isSite: false));
					StructureDataSync.TryApplyPendingFor(existing);
					MpLog.Info($"completed {finishedType} (id {existing.Data.ID}) already standing here");
					return;
				}

				// 3. Materialize the completed structure cleanly with Host's EXACT ID & Offset
				if (builtData == null)
				{
					builtData = StructuresData.GetInfoByType(finishedType, 0);
				}
				builtData.Location = location;
				builtData.Type = finishedType;
				builtData.Position = worldPos;
				builtData.GridTilePosition = gridPos;
				builtData.ID = finishedId;
				EnsureUniqueHostId(builtData, finishedType);

				if (LocationManager.LocationManagers.ContainsKey(location))
				{
					ForcedNextStructureId = builtData.ID;
					ForcedNextStructureOffset = builtData.Offset;
					try
					{
						StructureManager.BuildStructure(location, builtData, worldPos, builtData.Bounds, animateIn: true, (GameObject structureObj) =>
						{
							Structure component = structureObj != null ? structureObj.GetComponent<Structure>() : null;
							if (component != null)
							{
								component.UpdateGraphBounds(enableCollision: true);
							}
						});
					}
					finally
					{
						ForcedNextStructureId = 0;
						ForcedNextStructureOffset = null;
					}
				}
				else
				{
					StructureManager.AddStructure(location, builtData);
				}

				Registry.Upsert(new StructureRecord(builtData.ID, (int)builtData.Type, ToNet(builtData.Position), isSite: false));
				if (StructureBrain.TryFindBrainByID(in builtData.ID, out var spawnedBrain) && spawnedBrain != null)
				{
					StructureDataSync.TryApplyPendingFor(spawnedBrain);
				}
				MpLog.Info($"host finished building {finishedType} (id {builtData.ID}) at {worldPos}; materialized here");
			}
			catch (Exception ex)
			{
				MpLog.Warn($"completing host build {finishedType} at {worldPos}: {ex.Message}");
			}
		}
	}

	public static void LocalAdded(FollowerLocation location, StructuresData data, bool save = true)
	{
		if (!save || data == null)
		{
			return;
		}
		Registry.Upsert(new StructureRecord(data.ID, (int)data.Type, ToNet(data.Position), data.Type == StructureBrain.TYPES.BUILD_SITE || data.Type == StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT));
		if (!MpSession.IsHost || !MpSession.Connected || Applying || _placingDepth > 0 || MMTransition.IsPlaying)
		{
			return;
		}
		byte[] payload;
		try
		{
			payload = MessagePackSerializer.Serialize(data, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"packing {data.Type} for {MpSession.PeerName}: {ex.Message}");
			return;
		}
		int wireLocation = ApiParity.ToWire("FollowerLocation", (int)location);
		int wireType = ToWire(data.Type);
		int wireToBuild = ToWire(data.ToBuildType);
		StructureBrain.TYPES type = data.Type;
		Vector3 position = data.Position;
		MpSession.Send(MsgId.StructureSpawned, (NetWriter w) =>
		{
			w.WriteInt(wireLocation);
			w.WriteInt(wireType);
			w.WriteInt(wireToBuild);
			w.WriteBytes(payload, 0, payload.Length);
		}, reliable: true);
		MpLog.Info($"{type} (id {data.ID}) appeared at {position}; sending it to {MpSession.PeerName}");
	}

	private static void OnSpawned(NetReader reader)
	{
		FollowerLocation location = (FollowerLocation)ApiParity.FromWire("FollowerLocation", reader.ReadInt());
		StructureBrain.TYPES tYPES = FromWire(reader.ReadInt());
		StructureBrain.TYPES toBuildType = FromWire(reader.ReadInt());
		byte[] array = reader.ReadBytes();
		if (MpSession.IsClient)
			ApplyWhenReady(() => ApplySpawn(location, tYPES, toBuildType, array));
	}

	private static void ApplySpawn(FollowerLocation location, StructureBrain.TYPES tYPES, StructureBrain.TYPES toBuildType, byte[] array)
	{
		StructuresData structuresData;
		try
		{
			structuresData = MessagePackSerializer.Deserialize<StructuresData>(array, MPSerialization.options);
		}
		catch (Exception ex)
		{
			MpLog.Warn($"unpacking {tYPES} from {MpSession.PeerName}: {ex.Message}");
			return;
		}
		if (structuresData == null)
		{
			return;
		}
		structuresData.Location = location;
		structuresData.Type = tYPES;
		structuresData.ToBuildType = toBuildType;
		bool gridless = structuresData.IgnoreGrid || structuresData.DoesNotOccupyGrid;
		float radius = gridless ? 0.2f : 0.45f;
		StructureBrain existing = FindByGridOrNear(structuresData.ID, tYPES, structuresData.GridTilePosition, structuresData.Position, null, radius, checkGrid: !gridless);
		if (existing != null)
		{
			StructureDataSync.TryApplyPendingFor(existing);
			return;
		}
		EnsureUniqueHostId(structuresData, tYPES);
		using (Suppress())
		{
			try
			{
				if (LocationManager.LocationManagers.ContainsKey(location))
				{
					ForcedNextStructureId = structuresData.ID;
					ForcedNextStructureOffset = structuresData.Offset;
					try
					{
						StructureManager.BuildStructure(location, structuresData, structuresData.Position, structuresData.Bounds, animateIn: false);
					}
					finally
					{
						ForcedNextStructureId = 0;
						ForcedNextStructureOffset = null;
					}
				}
				else
				{
					StructureManager.AddStructure(location, structuresData);
				}
				Registry.Upsert(new StructureRecord(structuresData.ID, (int)structuresData.Type, ToNet(structuresData.Position), tYPES == StructureBrain.TYPES.BUILD_SITE || tYPES == StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT));
				if (StructureBrain.TryFindBrainByID(in structuresData.ID, out var created) && created != null)
				{
					StructureDataSync.TryApplyPendingFor(created);
				}
				MpLog.Info($"{tYPES} (id {structuresData.ID}) appeared at {structuresData.Position} on the host; built ours");
			}
			catch (Exception ex2)
			{
				MpLog.Warn($"building {MpSession.PeerName}'s {tYPES}: {ex2.Message}");
			}
		}
	}

	private static void EnsureUniqueHostId(StructuresData data, StructureBrain.TYPES type)
	{
		if (!StructureBrain.TryFindBrainByID(in data.ID, out var result) || result == null)
		{
			if (DataManager.Instance != null && DataManager.Instance.StructureID < data.ID)
			{
				DataManager.Instance.StructureID = data.ID;
			}
			return;
		}
		DataManager instance = DataManager.Instance;
		if (instance != null)
		{
			int iD = data.ID;
			data.ID = NextGuestId();
			MpLog.Info(string.Format("{0} arrived as id {1}, which {2} already holds here; filed it as {3}", type, iD, result.Data?.Type.ToString() ?? "something", data.ID));
		}
	}

	public static void LocalProgress(StructureBrain brain, float progress)
	{
		if (!Applying && MpSession.Connected && brain?.Data != null)
		{
			DirtyBrains[brain] = progress;
		}
	}

	private static void FlushProgress()
	{
		if (DirtyBrains.Count == 0)
		{
			return;
		}
		List<KeyValuePair<StructureBrain, float>> entries = new List<KeyValuePair<StructureBrain, float>>();
		foreach (KeyValuePair<StructureBrain, float> dirtyBrain in DirtyBrains)
		{
			if (dirtyBrain.Key?.Data != null)
			{
				entries.Add(dirtyBrain);
			}
		}
		DirtyBrains.Clear();
		if (entries.Count == 0)
		{
			return;
		}
		MpSession.Send(MsgId.BuildProgress, (NetWriter w) =>
		{
			w.WriteByte((byte)Mathf.Min(entries.Count, 255));
			for (int i = 0; i < entries.Count && i < 255; i++)
			{
				w.WriteInt(entries[i].Key.Data.ID);
				w.WriteInt(ToWire(entries[i].Key.Data.Type));
				w.WriteVector3(entries[i].Key.Data.Position);
				w.WriteFloat(entries[i].Value);
			}
		}, reliable: true);
	}

	private static void OnProgress(NetReader reader)
	{
		byte b = reader.ReadByte();
		if (SaveHandoff.Receiving || SceneSync.HasPending)
		{
			for (int k = 0; k < b; k++)
			{
				reader.ReadInt();
				reader.ReadInt();
				reader.ReadVector3();
				reader.ReadFloat();
			}
			return;
		}
		using (Suppress())
		{
			try
			{
				for (int i = 0; i < b; i++)
				{
					int id = reader.ReadInt();
					StructureBrain.TYPES type = FromWire(reader.ReadInt());
					Vector3 position = reader.ReadVector3();
					float num = reader.ReadFloat();
					StructureBrain structureBrain = FindBrain(id, type, position, site: true, 0.65f);
					if (structureBrain is Structures_BuildSite structures_BuildSite)
					{
						float applied = num;
						if (MpSession.IsClient && structures_BuildSite.Data != null)
						{
							float cap = Mathf.Max(0f, StructuresData.BuildDurationGameMinutes(structures_BuildSite.Data.ToBuildType) - 0.01f);
							if (applied >= cap)
							{
								applied = cap;
							}
						}
						if (applied > structures_BuildSite.BuildProgress)
						{
							structures_BuildSite.BuildProgress = applied;
						}
					}
					else if (structureBrain is Structures_BuildSiteProject structures_BuildSiteProject)
					{
						float applied = num;
						if (MpSession.IsClient && structures_BuildSiteProject.Data != null)
						{
							float cap = Mathf.Max(0f, StructuresData.BuildDurationGameMinutes(structures_BuildSiteProject.Data.ToBuildType) - 0.01f);
							if (applied >= cap)
							{
								applied = cap;
							}
						}
						if (applied > structures_BuildSiteProject.BuildProgress)
						{
							structures_BuildSiteProject.BuildProgress = applied;
						}
					}
				}
			}
			catch (Exception ex)
			{
				MpLog.Warn("applying build progress: " + ex.Message);
			}
		}
	}

	public static void LocalRemoved(StructureBrain brain)
	{
		if (Applying || !MpSession.Connected || brain?.Data == null)
		{
			return;
		}
		// Mature crops own temporary, unsaved berry structures. Their local
		// IDs differ between peers. Only FarmPlot may remove the crop.
		if (brain is Structures_BerryBush bush && bush.IsCrop && bush.CropID >= 0)
			return;
		int id = brain.Data.ID;
		StructureBrain.TYPES type = brain.Data.Type;
		Vector3 position = brain.Data.Position;
		bool site = IsSite(brain);
		double now = Time.unscaledTime;

		if (MMTransition.IsPlaying)
		{
			Registry.RemoveLocal(id);
			return;
		}
		if (Finished(brain))
		{
			Registry.MarkRemoved(id, (int)type, ToNet(position), now);
			MpLog.Info($"build site for {type} finished here; HostSiteBuilt sends StructureBuildComplete");
			return;
		}
		if (MpSession.IsClient && !RemovedByLocalPlayer())
		{
			Diagnostics.Count("removal-kept-local");
			return;
		}
		// BUG-13 + #29 fuzzer insight: Check exact StructureId first so a brand-new structure
		// built at the same coordinates as a recently removed same-type structure is never wrongly skipped!
		bool alreadyRemoved = (id > 0 && IsExactIdTombstoned(id, now))
			|| (id <= 0 && Registry.IsTombstoned(id, (int)type, ToNet(position), now, 0.75f));
		if (alreadyRemoved)
		{
			Diagnostics.Count("removal-deduped");
			return;
		}
		MarkIdTombstoned(id, now);
		Registry.MarkRemoved(id, (int)type, ToNet(position), now);
		int wireType = ToWire(type);
		MpSession.Send(MsgId.StructureRemoved, (NetWriter w) =>
		{
			w.WriteInt(id);
			w.WriteInt(wireType);
			w.WriteVector3(position);
			w.WriteBool(site);
		}, reliable: true);
		MpLog.Info(string.Format("removed {0}{1} (id {2}) at {3}; told {4}", site ? "build site for " : "", type, id, position, MpSession.PeerName));
	}

	public static void LocalPlayerHit(GameObject attacker)
	{
		PlayerFarming local = Slots.Local;
		if (!(local == null) && !(attacker == null) && !(attacker.GetComponentInParent<PlayerFarming>() != local))
		{
			_localHitAt = Time.unscaledTime;
		}
	}

	private static bool RemovedByLocalPlayer()
	{
		if (InteractSync.Replaying || RitualSync.Active)
		{
			return false;
		}
		if (InteractSync.InLocalInteraction || InteractLock.LocalBusy)
		{
			return true;
		}
		if (Time.unscaledTime - _localHitAt < 3f)
		{
			return true;
		}
		PlacementRegion instance = PlacementRegion.Instance;
		if (instance != null)
		{
			return instance.CurrentMode != PlacementRegion.Mode.None;
		}
		return false;
	}

	private static void OnRefused(NetReader reader)
	{
		StructureBrain.TYPES tYPES = FromWire(reader.ReadInt());
		Vector3 vector = reader.ReadVector3();
		if (!MpSession.IsClient)
		{
			return;
		}
		MpSession.Say($"not enough resources for {tYPES}");
		StructureBrain structureBrain = FindBrain(0, StructureBrain.TYPES.BUILD_SITE, vector, site: true, 2.5f)
			?? FindBrain(0, StructureBrain.TYPES.BUILDSITE_BUILDINGPROJECT, vector, site: true, 2.5f)
			?? FindBrain(0, tYPES, vector, null, 2.5f);
		if (structureBrain == null || structureBrain.Data == null)
		{
			MpLog.Info($"host refused {tYPES} at {vector}; nothing here to take back");
			return;
		}
		using (Suppress())
		{
			try
			{
				RemoveBrain(structureBrain);
				MpLog.Info($"host refused {tYPES} at {vector}; taken back");
			}
			catch (Exception ex)
			{
				MpLog.Warn($"taking back refused {tYPES}: {ex.Message}");
			}
		}
	}

	/// <summary>
	/// BUG-13: Cleanly release any active woodcutting/interaction highlight on a structure
	/// before destroying it so Interaction_Woodcutting never NREs or leaves the player stuck
	/// in 'actions/chop-wood'.
	/// </summary>
	private static void ReleaseInteractionsBeforeDestroy(Structure structure)
	{
		if (structure == null)
		{
			return;
		}
		try
		{
			Interaction[] interactions = structure.GetComponentsInChildren<Interaction>(includeInactive: true);
			if (interactions == null || interactions.Length == 0)
			{
				return;
			}
			foreach (Interaction ix in interactions)
			{
				if (ix == null)
				{
					continue;
				}
				if (ix is Interaction_Woodcutting wc && wc.activatingPlayers != null && wc.activatingPlayers.Count > 0)
				{
					List<PlayerFarming> copy = new List<PlayerFarming>(wc.activatingPlayers);
					foreach (PlayerFarming p in copy)
					{
						if (p != null)
						{
							try
							{
								wc.EndChopping(p);
							}
							catch
							{
							}
						}
					}
				}
				if (PlayerFarming.players == null)
				{
					continue;
				}
				foreach (PlayerFarming p in PlayerFarming.players)
				{
					if (p == null)
					{
						continue;
					}
					if (p.interactor != null && (p.interactor.CurrentInteraction == ix || p.interactor.PreviousInteraction == ix))
					{
						try
						{
							ix.EndIndicateHighlighted(p);
						}
						catch
						{
						}
						if (p.interactor.CurrentInteraction == ix)
						{
							p.interactor.CurrentInteraction = null;
						}
						if (p.interactor.PreviousInteraction == ix)
						{
							p.interactor.PreviousInteraction = null;
						}
						if (p == Slots.Local && p.state != null && p.state.CURRENT_STATE == StateMachine.State.CustomAnimation)
						{
							p.state.CURRENT_STATE = StateMachine.State.Idle;
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			MpLog.Warn("releasing structure interactions before destroy: " + ex.Message);
		}
	}

	internal static void RemoveBrain(StructureBrain brain)
	{
		Structure structure = null;
		foreach (Structure structure2 in Structure.Structures)
		{
			if (structure2 != null && structure2.Brain == brain)
			{
				structure = structure2;
				break;
			}
		}
		if (structure != null)
		{
			ReleaseInteractionsBeforeDestroy(structure);
			structure.RemoveStructure();
		}
		else
		{
			StructureManager.RemoveStructure(brain);
		}
		if (brain?.Data != null)
		{
			Registry.RemoveLocal(brain.Data.ID);
		}
	}

	private static int _lastRegistrySyncFrame = -1;

	private static bool IsExactIdTombstoned(int id, double now)
	{
		if (id <= 0)
		{
			return false;
		}
		if (RemovedIds.TryGetValue(id, out float expiresAt))
		{
			if (expiresAt > now)
			{
				return true;
			}
			RemovedIds.Remove(id);
		}
		return false;
	}

	private static void MarkIdTombstoned(int id, double now)
	{
		if (id > 0)
		{
			RemovedIds[id] = (float)(now + StructureMatchRegistry.DefaultTombstoneTtlSeconds);
		}
	}

	private static void OnRemoved(NetReader reader)
	{
		int hostId = reader.ReadInt();
		StructureBrain.TYPES tYPES = FromWire(reader.ReadInt());
		Vector3 vector = reader.ReadVector3();
		bool flag = reader.ReadBool();
		if (MpSession.IsClient)
			ApplyWhenReady(() => ApplyRemoval(hostId, tYPES, vector, flag));
		else if (MpSession.IsHost && !MMTransition.IsPlaying)
			ApplyRemoval(hostId, tYPES, vector, flag);
	}

	private static void ApplyRemoval(int hostId, StructureBrain.TYPES tYPES, Vector3 vector, bool flag)
	{
		double now = Time.unscaledTime;
		// #29 fuzzer insight: When hostId > 0, check exact ID tombstone first so a brand-new
		// structure placed on the same spot as an old tombstone is NOT wrongly skipped!
		bool tombstoned = hostId > 0
			? IsExactIdTombstoned(hostId, now)
			: Registry.IsTombstoned(hostId, (int)tYPES, ToNet(vector), now, 0.75f);
		if (tombstoned)
		{
			Diagnostics.Count("removal-tombstoned");
			return;
		}
		StructureBrain structureBrain = FindBrain(hostId, tYPES, vector, flag, 0.65f);
		if (structureBrain == null || structureBrain.Data == null)
		{
			MarkIdTombstoned(hostId, now);
			Registry.MarkRemoved(hostId, (int)tYPES, ToNet(vector), now);
			MpLog.Info(string.Format("{0} removed {1}{2} (id {3}) at {4}; nothing matching here", MpSession.PeerName, flag ? "the build site for " : "", tYPES, hostId, vector));
			return;
		}
		int iD = structureBrain.Data.ID;
		MarkIdTombstoned(hostId, now);
		Registry.MarkRemoved(hostId, (int)tYPES, ToNet(vector), now);
		if (iD != hostId)
		{
			MarkIdTombstoned(iD, now);
			Registry.MarkRemoved(iD, (int)tYPES, ToNet(structureBrain.Data.Position), now);
		}
		using (Suppress())
		{
			try
			{
				RemoveBrain(structureBrain);
				MpLog.Info($"{MpSession.PeerName} removed {tYPES} (id {iD})");
			}
			catch (Exception ex)
			{
				MpLog.Warn($"removing {tYPES} for {MpSession.PeerName}: {ex.Message}");
			}
		}
	}

	private static void Tick()
	{
		if (!MpSession.Connected)
		{
			return;
		}
		if (MpSession.IsClient && Deferred.Count > 0 && WorldReady)
		{
			for (int i = 0; i < 12 && Deferred.Count > 0; i++)
			{
				try { Deferred.Dequeue().Invoke(); }
				catch (Exception ex) { MpLog.Warn("applying queued structure change: " + ex.Message); }
			}
		}
		float unscaledTime = Time.unscaledTime;
		if (unscaledTime >= _nextProgress)
		{
			_nextProgress = unscaledTime + 0.25f;
			FlushProgress();
		}
		if (unscaledTime < _nextGhost)
		{
			return;
		}
		_nextGhost = unscaledTime + 0.1f;
		PlacementObject instance = PlacementObject.Instance;
		if (instance != null && instance.isActiveAndEnabled)
		{
			int type = ToWire(instance.StructureType);
			Vector3 position = instance.transform.position;
			_ghostShown = true;
			MpSession.Send(MsgId.PlacementGhost, (NetWriter w) =>
			{
				w.WriteBool(value: true);
				w.WriteInt(type);
				w.WriteVector3(position);
			}, reliable: false);
		}
		else if (_ghostShown)
		{
			_ghostShown = false;
			MpSession.Send(MsgId.PlacementGhost, (NetWriter w) =>
			{
				w.WriteBool(value: false);
				w.WriteInt(0);
				w.WriteVector3(Vector3.zero);
			}, reliable: true);
		}
	}

	private static void OnGhost(NetReader reader)
	{
		bool flag = reader.ReadBool();
		StructureBrain.TYPES type = FromWire(reader.ReadInt());
		Vector3 vector = reader.ReadVector3();
		if (!flag)
		{
			HideRemoteGhost();
			return;
		}
		if (_remoteGhost == null)
		{
			_remoteGhost = new GameObject("MP Placement Ghost");
			_remoteGhostSprite = _remoteGhost.AddComponent<SpriteRenderer>();
			_remoteGhostSprite.color = new Color(1f, 1f, 1f, 0.55f);
			_remoteGhostSprite.sortingOrder = 4000;
		}
		TypeAndPlacementObject byType = TypeAndPlacementObjects.GetByType(type);
		_remoteGhostSprite.sprite = byType?.IconImage;
		_remoteGhost.transform.position = new Vector3(vector.x, vector.y, vector.z - 0.5f);
	}

	private static void HideRemoteGhost()
	{
		if (!(_remoteGhost == null))
		{
			UnityEngine.Object.Destroy(_remoteGhost);
			_remoteGhost = null;
			_remoteGhostSprite = null;
		}
	}
}
