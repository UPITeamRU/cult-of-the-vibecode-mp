using System;
using System.Collections.Generic;

namespace COTL_MP_Steam.Core.Math;

public readonly struct NetVec2 : IEquatable<NetVec2>
{
    public static readonly NetVec2 Zero = new NetVec2(0f, 0f);

    public readonly float X;
    public readonly float Y;

    public NetVec2(float x, float y)
    {
        X = x;
        Y = y;
    }

    public float SqrMagnitude => X * X + Y * Y;
    public float Magnitude => MathF.Sqrt(SqrMagnitude);

    public NetVec2 Normalized
    {
        get
        {
            float m = Magnitude;
            return m > 1e-6f ? new NetVec2(X / m, Y / m) : Zero;
        }
    }

    public static float SqrDistance(NetVec2 a, NetVec2 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public static float Distance(NetVec2 a, NetVec2 b) => MathF.Sqrt(SqrDistance(a, b));

    public static float Dot(NetVec2 a, NetVec2 b) => a.X * b.X + a.Y * b.Y;

    public static NetVec2 Lerp(NetVec2 a, NetVec2 b, float t)
    {
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        return new NetVec2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    public static NetVec2 operator +(NetVec2 a, NetVec2 b) => new NetVec2(a.X + b.X, a.Y + b.Y);
    public static NetVec2 operator -(NetVec2 a, NetVec2 b) => new NetVec2(a.X - b.X, a.Y - b.Y);
    public static NetVec2 operator -(NetVec2 a) => new NetVec2(-a.X, -a.Y);
    public static NetVec2 operator *(NetVec2 a, float s) => new NetVec2(a.X * s, a.Y * s);
    public static NetVec2 operator *(float s, NetVec2 a) => new NetVec2(a.X * s, a.Y * s);
    public static NetVec2 operator /(NetVec2 a, float s) => new NetVec2(a.X / s, a.Y / s);

    public bool Equals(NetVec2 other) => X.Equals(other.X) && Y.Equals(other.Y);
    public override bool Equals(object obj) => obj is NetVec2 other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public override string ToString() => $"({X:F2}, {Y:F2})";
}

public readonly struct NetVec3 : IEquatable<NetVec3>
{
    public static readonly NetVec3 Zero = new NetVec3(0f, 0f, 0f);

    public readonly float X;
    public readonly float Y;
    public readonly float Z;

    public NetVec3(float x, float y, float z = 0f)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public NetVec2 XY => new NetVec2(X, Y);
    public float SqrMagnitude => X * X + Y * Y + Z * Z;
    public float Magnitude => MathF.Sqrt(SqrMagnitude);

    public static float SqrDistance(NetVec3 a, NetVec3 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    public static float Distance(NetVec3 a, NetVec3 b) => MathF.Sqrt(SqrDistance(a, b));

    public static float SqrDistance2D(NetVec3 a, NetVec3 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public static float Distance2D(NetVec3 a, NetVec3 b) => MathF.Sqrt(SqrDistance2D(a, b));

    public static NetVec3 Lerp(NetVec3 a, NetVec3 b, float t)
    {
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        return new NetVec3(
            a.X + (b.X - a.X) * t,
            a.Y + (b.Y - a.Y) * t,
            a.Z + (b.Z - a.Z) * t);
    }

    public static NetVec3 operator +(NetVec3 a, NetVec3 b) => new NetVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static NetVec3 operator -(NetVec3 a, NetVec3 b) => new NetVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static NetVec3 operator *(NetVec3 a, float s) => new NetVec3(a.X * s, a.Y * s, a.Z * s);
    public static NetVec3 operator /(NetVec3 a, float s) => new NetVec3(a.X / s, a.Y / s, a.Z / s);

    public bool Equals(NetVec3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    public override bool Equals(object obj) => obj is NetVec3 other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => $"({X:F2}, {Y:F2}, {Z:F2})";
}

public readonly struct RoomCoord : IEquatable<RoomCoord>
{
    public readonly int X;
    public readonly int Y;

    public RoomCoord(int x, int y)
    {
        X = x;
        Y = y;
    }

    public static bool operator ==(RoomCoord a, RoomCoord b) => a.X == b.X && a.Y == b.Y;
    public static bool operator !=(RoomCoord a, RoomCoord b) => !(a == b);

    public bool Equals(RoomCoord other) => X == other.X && Y == other.Y;
    public override bool Equals(object obj) => obj is RoomCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public override string ToString() => $"{X},{Y}";
}

public enum EntryDirection : byte
{
    None = 0,
    North = 1,
    East = 2,
    South = 3,
    West = 4,
    Center = 5
}

public static class EntryDirectionExtensions
{
    /// <summary>
    /// Unit vector pointing INTO the room from the specified door side.
    /// E.g., entering through the North door walks South (0, -1).
    /// </summary>
    public static NetVec2 InwardVector(this EntryDirection dir) => dir switch
    {
        EntryDirection.North => new NetVec2(0f, -1f),
        EntryDirection.South => new NetVec2(0f, 1f),
        EntryDirection.East => new NetVec2(-1f, 0f),
        EntryDirection.West => new NetVec2(1f, 0f),
        _ => NetVec2.Zero
    };

    /// <summary>
    /// Perpendicular lateral unit vector along the doorway threshold.
    /// </summary>
    public static NetVec2 LateralVector(this EntryDirection dir) => dir switch
    {
        EntryDirection.North => new NetVec2(1f, 0f),
        EntryDirection.South => new NetVec2(1f, 0f),
        EntryDirection.East => new NetVec2(0f, 1f),
        EntryDirection.West => new NetVec2(0f, 1f),
        _ => new NetVec2(1f, 0f)
    };
}

/// <summary>
/// 2D navigable room bounds supporting both fast AABB and optional convex/concave polygon outlines
/// (mirroring Cult of the Lamb's GenerateRoom.RoomTransform CompositeCollider2D).
/// </summary>
public sealed class RoomBounds2D
{
    public float MinX { get; }
    public float MinY { get; }
    public float MaxX { get; }
    public float MaxY { get; }
    public IReadOnlyList<NetVec2> Polygon { get; }
    private readonly IReadOnlyList<NetVec2>[] _paths;

    public float Width => MaxX - MinX;
    public float Height => MaxY - MinY;
    public bool IsValid => MaxX > MinX && MaxY > MinY;
    public NetVec2 Center { get; }

    public RoomBounds2D(float minX, float minY, float maxX, float maxY, IReadOnlyList<NetVec2> polygon = null)
    {
        MinX = System.Math.Min(minX, maxX);
        MaxX = System.Math.Max(minX, maxX);
        MinY = System.Math.Min(minY, maxY);
        MaxY = System.Math.Max(minY, maxY);

        if (polygon != null && polygon.Count >= 3)
        {
            var copy = new NetVec2[polygon.Count];
            float sx = 0f, sy = 0f;
            float pMinX = float.MaxValue, pMinY = float.MaxValue;
            float pMaxX = float.MinValue, pMaxY = float.MinValue;
            for (int i = 0; i < polygon.Count; i++)
            {
                copy[i] = polygon[i];
                sx += copy[i].X;
                sy += copy[i].Y;
                if (copy[i].X < pMinX) pMinX = copy[i].X;
                if (copy[i].Y < pMinY) pMinY = copy[i].Y;
                if (copy[i].X > pMaxX) pMaxX = copy[i].X;
                if (copy[i].Y > pMaxY) pMaxY = copy[i].Y;
            }
            Polygon = copy;
            _paths = new IReadOnlyList<NetVec2>[] { copy };
            MinX = pMinX;
            MinY = pMinY;
            MaxX = pMaxX;
            MaxY = pMaxY;
            NetVec2 avg = new NetVec2(sx / copy.Length, sy / copy.Length);
            Center = PointInPolygon(avg, copy)
                ? avg
                : new NetVec2(0.5f * (MinX + MaxX), 0.5f * (MinY + MaxY));
        }
        else
        {
            Polygon = null;
            Center = new NetVec2(0.5f * (MinX + MaxX), 0.5f * (MinY + MaxY));
        }
    }

    public static RoomBounds2D FromPolygon(IReadOnlyList<NetVec2> polygon)
    {
        if (polygon == null || polygon.Count < 3)
            throw new ArgumentException("Polygon requires at least 3 vertices.", nameof(polygon));
        return new RoomBounds2D(0f, 0f, 0f, 0f, polygon);
    }

    // Unity composites may have islands and nested holes, in arbitrary winding order.
    public static RoomBounds2D FromPaths(IReadOnlyList<NetVec2[]> paths)
    {
        if (paths == null || paths.Count == 0)
            throw new ArgumentException("At least one path is required.", nameof(paths));
        return paths.Count == 1 ? FromPolygon(paths[0]) : new RoomBounds2D(paths);
    }

    private RoomBounds2D(IReadOnlyList<NetVec2[]> paths)
    {
        _paths = new IReadOnlyList<NetVec2>[paths.Count];
        MinX = MinY = float.MaxValue;
        MaxX = MaxY = float.MinValue;
        for (int i = 0; i < paths.Count; i++)
        {
            var path = FromPolygon(paths[i]);
            _paths[i] = path.Polygon;
            MinX = MathF.Min(MinX, path.MinX);
            MinY = MathF.Min(MinY, path.MinY);
            MaxX = MathF.Max(MaxX, path.MaxX);
            MaxY = MathF.Max(MaxY, path.MaxY);
        }
        Polygon = _paths[0];
        Center = new NetVec2((MinX + MaxX) / 2, (MinY + MaxY) / 2);
    }

    private bool InsidePaths(NetVec2 p)
    {
        bool inside = false;
        foreach (var path in _paths) inside ^= PointInPolygon(p, path);
        return inside;
    }

    private float EdgeDistance(NetVec2 p)
    {
        float distance = float.MaxValue;
        foreach (var path in _paths) distance = MathF.Min(distance, DistanceToPolygonEdges(p, path));
        return distance;
    }

    public bool Contains(NetVec3 pos, float inset = 0f) => Contains(pos.XY, inset);

    public bool Contains(NetVec2 pos, float inset = 0f)
    {
        if (!IsValid) return false;
        if (float.IsNaN(pos.X) || float.IsNaN(pos.Y) || float.IsInfinity(pos.X) || float.IsInfinity(pos.Y))
            return false;

        float effInset = System.Math.Max(0f, inset);
        if (Polygon == null)
        {
            float ix = System.Math.Min(effInset, Width * 0.49f);
            float iy = System.Math.Min(effInset, Height * 0.49f);
            return pos.X >= MinX + ix - 1e-4f && pos.X <= MaxX - ix + 1e-4f
                && pos.Y >= MinY + iy - 1e-4f && pos.Y <= MaxY - iy + 1e-4f;
        }

        if (pos.X < MinX || pos.X > MaxX || pos.Y < MinY || pos.Y > MaxY || !InsidePaths(pos))
            return false;

        if (effInset <= 0f)
            return true;

        float edgeDist = EdgeDistance(pos);
        return edgeDist >= effInset - 1e-4f;
    }

    public NetVec3 ClampInside(NetVec3 pos, float inset = 0f)
    {
        NetVec2 clamped = ClampInside(pos.XY, inset);
        return new NetVec3(clamped.X, clamped.Y, pos.Z);
    }

    public NetVec2 ClampInside(NetVec2 pos, float inset = 0f)
    {
        if (!IsValid) return pos;
        if (float.IsNaN(pos.X) || float.IsNaN(pos.Y) || float.IsInfinity(pos.X) || float.IsInfinity(pos.Y))
            pos = Center;

        float effInset = System.Math.Max(0f, inset);
        if (Polygon == null)
        {
            float ix = System.Math.Min(effInset, Width * 0.49f);
            float iy = System.Math.Min(effInset, Height * 0.49f);
            float cx = Clamp(pos.X, MinX + ix, MaxX - ix);
            float cy = Clamp(pos.Y, MinY + iy, MaxY - iy);
            return new NetVec2(cx, cy);
        }

        if (Contains(pos, effInset))
            return pos;

        // Search around the nearest boundary first. A ray to the world origin or the
        // polygon average can cross an unrelated arm of a U-shaped room or a central pit.
        NetVec2 closestEdge = default;
        float best = float.MaxValue;
        foreach (var path in _paths)
        {
            var edge = ClosestPointOnPolygon(pos, path);
            float d = NetVec2.SqrDistance(edge, pos);
            if (d < best) { best = d; closestEdge = edge; }
        }
        NetVec2 anchor = InsidePaths(pos) ? pos : closestEdge;
        float radius = effInset + 0.02f;
        NetVec2 nearest = default;
        best = float.MaxValue;
        for (int ring = 0; ring < 2; ring++)
        {
            for (int i = 0; i < 16; i++)
            {
                float angle = i * (MathF.PI / 8f);
                var candidate = closestEdge + new NetVec2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                float d = NetVec2.SqrDistance(candidate, pos);
                if (d < best && Contains(candidate, effInset)) { nearest = candidate; best = d; }
            }
            if (best < float.MaxValue) return nearest;
            radius *= 1.5f;
        }

        // Binary-search / march along line from anchor to Center to find closest valid interior point.
        NetVec2 safeInterior = FindSafeInteriorPoint(effInset);
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 16; i++)
        {
            float mid = 0.5f * (lo + hi);
            NetVec2 probe = NetVec2.Lerp(anchor, safeInterior, mid);
            if (Contains(probe, effInset))
                hi = mid;
            else
                lo = mid;
        }

        NetVec2 resolved = NetVec2.Lerp(anchor, safeInterior, hi);
        return Contains(resolved, effInset) ? resolved : safeInterior;
    }

    private NetVec2 FindSafeInteriorPoint(float inset)
    {
        if (Contains(Center, inset))
            return Center;

        // Grid search inside AABB for deepest interior point (handles L-shaped / concave rooms).
        NetVec2 best = Center;
        float bestDepth = InsidePaths(Center) ? EdgeDistance(Center) : -1f;
        const int steps = 8;
        for (int ix = 1; ix < steps; ix++)
        {
            float x = MinX + Width * (ix / (float)steps);
            for (int iy = 1; iy < steps; iy++)
            {
                float y = MinY + Height * (iy / (float)steps);
                var p = new NetVec2(x, y);
                if (!InsidePaths(p))
                    continue;
                float d = EdgeDistance(p);
                if (d > bestDepth)
                {
                    bestDepth = d;
                    best = p;
                }
            }
        }
        return best;
    }

    private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);

    private static bool PointInPolygon(NetVec2 p, IReadOnlyList<NetVec2> poly)
    {
        bool inside = false;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            NetVec2 a = poly[i];
            NetVec2 b = poly[j];
            bool intersect = ((a.Y > p.Y) != (b.Y > p.Y))
                && (p.X < (b.X - a.X) * (p.Y - a.Y) / ((b.Y - a.Y) + 1e-12f) + a.X);
            if (intersect) inside = !inside;
        }
        return inside;
    }

    private static float DistanceToPolygonEdges(NetVec2 p, IReadOnlyList<NetVec2> poly)
    {
        float bestSq = float.MaxValue;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            NetVec2 c = ClosestPointOnSegment(p, poly[j], poly[i]);
            float dSq = NetVec2.SqrDistance(p, c);
            if (dSq < bestSq) bestSq = dSq;
        }
        return MathF.Sqrt(bestSq);
    }

    private static NetVec2 ClosestPointOnPolygon(NetVec2 p, IReadOnlyList<NetVec2> poly)
    {
        float bestSq = float.MaxValue;
        NetVec2 best = poly[0];
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            NetVec2 c = ClosestPointOnSegment(p, poly[j], poly[i]);
            float dSq = NetVec2.SqrDistance(p, c);
            if (dSq < bestSq)
            {
                bestSq = dSq;
                best = c;
            }
        }
        return best;
    }

    private static NetVec2 ClosestPointOnSegment(NetVec2 p, NetVec2 a, NetVec2 b)
    {
        NetVec2 ab = b - a;
        float lenSq = ab.SqrMagnitude;
        if (lenSq < 1e-8f) return a;
        float t = Clamp(NetVec2.Dot(p - a, ab) / lenSq, 0f, 1f);
        return a + ab * t;
    }
}
