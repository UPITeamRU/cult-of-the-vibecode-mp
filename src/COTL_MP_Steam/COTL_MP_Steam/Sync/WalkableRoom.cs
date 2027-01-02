using System.Collections.Generic;
using COTL_MP_Steam.Core.Math;
using COTL_MP_Steam.Session;
using MMRoomGeneration;
using UnityEngine;

namespace COTL_MP_Steam.Sync;

// Use the generator's floor itself. Its children can be rocks, pits and door triggers.
internal static class WalkableRoom
{
	private static Collider2D _floor;
	private static FollowerLocation _location;
	private static uint _epoch;
	private static uint _shape;
	private static Matrix4x4 _matrix;
	private static RoomBounds2D _bounds;
	private static float _retryAt;

	internal static void Reset()
	{
		_floor = null;
		_bounds = null;
		_retryAt = 0;
	}

	internal static RoomBounds2D Current()
	{
		FollowerLocation location = PlayerFarming.Location;
		bool changed = location != _location || MpSession.RoomEpoch != _epoch;
		if (!changed && _floor == null && Time.unscaledTime < _retryAt) return null;
		if (changed || _floor == null || !_floor.isActiveAndEnabled || GameManager.IsDungeon(location))
		{
			_location = location;
			_epoch = MpSession.RoomEpoch;
			Collider2D floor = FindFloor(location);
			if (_floor != floor || changed) _bounds = null;
			_floor = floor;
			if (_floor == null || !_floor.isActiveAndEnabled)
			{
				_floor = null;
				_retryAt = Time.unscaledTime + 0.25f;
				return null;
			}
		}

		// At Pilgrim's Passage the Island polygon is the solid water boundary.
		// Its single concave path has an open mouth, not an enclosed floor.
		if (location == FollowerLocation.HubShore) return null;
		uint shape = _floor.GetShapeHash();
		Matrix4x4 matrix = _floor.transform.localToWorldMatrix;
		if (_bounds != null && _matrix == matrix && _shape == shape) return _bounds;
		_matrix = matrix;
		_shape = shape;
		_bounds = ReadPaths(_floor);
		return _bounds;
	}

	internal static bool? ShoreContains(Vector2 point)
	{
		if (_location != FollowerLocation.HubShore || _floor == null || !_floor.isActiveAndEnabled)
			return null;
		return _floor.bounds.Contains(new Vector3(point.x, point.y, _floor.bounds.center.z)) && !_floor.OverlapPoint(point);
	}

	private static Collider2D FindFloor(FollowerLocation location)
	{
		if (GameManager.IsDungeon(location))
		{
			GenerateRoom room = GenerateRoom.Instance;
			return room != null ? room.RoomTransform : null;
		}
		BiomeBaseManager manager = BiomeBaseManager.Instance;
		if (manager != null)
		{
			if (location == FollowerLocation.Base) return manager.GroundValidationCollider;
			if (location == FollowerLocation.DoorRoom && manager.DoorRoom != null) return manager.DoorRoom.RoomTransform;
			if (location == FollowerLocation.DLC_ShrineRoom && manager.DLC_ShrineRoom != null) return manager.DLC_ShrineRoom.RoomTransform;
		}

		// Interior and shore scenes have no standard generator. Ignore unrelated colliders.
		if (!LocationManager.LocationManagers.TryGetValue(location, out LocationManager lm) || lm == null)
			return null;
		GameObject root = location == FollowerLocation.Church && manager != null ? manager.Church : lm.gameObject;
		if (root == null) return null;
		int island = LayerMask.NameToLayer("Island");
		Collider2D best = null;
		float area = 0f;
		foreach (Collider2D c in root.GetComponentsInChildren<Collider2D>())
		{
			if (c.gameObject.layer != island || !c.isActiveAndEnabled || c.isTrigger ||
				!(c is CompositeCollider2D || c is PolygonCollider2D)) continue;
			Vector3 size = c.bounds.size;
			if (size.x * size.y <= area) continue;
			best = c;
			area = size.x * size.y;
		}
		return best;
	}

	private static RoomBounds2D ReadPaths(Collider2D floor)
	{
		var paths = new List<NetVec2[]>();
		CompositeCollider2D composite = floor as CompositeCollider2D;
		PolygonCollider2D polygon = floor as PolygonCollider2D;
		int count = composite != null ? composite.pathCount : polygon.pathCount;
		for (int i = 0; i < count; i++)
		{
			Vector2[] points;
			if (composite != null)
			{
				points = new Vector2[composite.GetPathPointCount(i)];
				composite.GetPath(i, points);
			}
			else points = polygon.GetPath(i);
			if (points.Length < 3) continue;
			var path = new NetVec2[points.Length];
			for (int j = 0; j < points.Length; j++)
			{
				Vector3 world = _matrix.MultiplyPoint3x4(points[j] + floor.offset);
				path[j] = new NetVec2(world.x, world.y);
			}
			paths.Add(path);
		}
		return paths.Count == 0 ? null : RoomBounds2D.FromPaths(paths);
	}
}
