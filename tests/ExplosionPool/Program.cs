// dotnet run --project tests/ExplosionPool
// Exercise the real marker with a minimal pool and registry, without loading Unity.
using COTL_MP_Steam.Sync;
using UnityEngine;

var blast = new GameObject();
var other = new GameObject();
ExplosionMirror.Bind(blast, false);
Check(blast.Marker == null, "local-only blast allocated a marker");
ExplosionMirror.Bind(other, true);
for (int i = 0; i < 100; ++i)
{
    ExplosionMirror.Bind(blast, true);
    Check(VisualSync.Marked.Contains(blast), "mirror can deal damage");
    if (i % 2 == 0)
    {
        blast.Disable();
        Check(!VisualSync.Marked.Contains(blast), "pool retained a mirror");
    }
    ExplosionMirror.Bind(blast, false);
    Check(VisualSync.Marked.SetEquals([other]), "reuse changed the wrong marks");
}
VisualSync.MarkMirrored(blast);
blast.Disable();
Check(VisualSync.Marked.Contains(blast), "idle marker removed an unrelated mark");
Console.WriteLine("PASS: 100 pooled explosion cycles");

static void Check(bool ok, string error)
{
    if (!ok) throw new InvalidOperationException(error);
}

namespace UnityEngine
{
    internal class MonoBehaviour { public GameObject gameObject; }
    internal sealed class GameObject
    {
        public MonoBehaviour Marker;
        public T GetComponent<T>() where T : MonoBehaviour => Marker as T;
        public T AddComponent<T>() where T : MonoBehaviour, new()
        {
            if (Marker != null) throw new InvalidOperationException("duplicate marker");
            var component = new T { gameObject = this };
            Marker = component;
            return component;
        }
        public void Disable() => Marker.GetType().GetMethod("OnDisable",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(Marker, null);
    }
}

namespace COTL_MP_Steam.Sync
{
    internal static class VisualSync
    {
        public static readonly HashSet<GameObject> Marked = new();
        public static void MarkMirrored(GameObject obj) => Marked.Add(obj);
        public static void UnmarkMirrored(GameObject obj) => Marked.Remove(obj);
    }
}
