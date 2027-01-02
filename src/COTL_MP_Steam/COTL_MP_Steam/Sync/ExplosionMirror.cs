using UnityEngine;

namespace COTL_MP_Steam.Sync;

// Both explosion factories reuse GameObjects. A mirror owns only one activation.
internal sealed class ExplosionMirror : MonoBehaviour
{
	private bool _marked;

	internal static void Bind(GameObject target, bool mirror)
	{
		ExplosionMirror marker = target.GetComponent<ExplosionMirror>();
		if (!mirror)
		{
			// Also handle reuse without a disable between factory calls.
			if (marker != null)
			{
				marker.Release();
			}
			return;
		}
		if (marker == null)
		{
			marker = target.AddComponent<ExplosionMirror>();
		}
		VisualSync.MarkMirrored(target);
		marker._marked = true;
	}

	private void OnDisable()
	{
		Release();
	}

	private void Release()
	{
		if (_marked)
		{
			_marked = false;
			VisualSync.UnmarkMirrored(gameObject);
		}
	}
}
