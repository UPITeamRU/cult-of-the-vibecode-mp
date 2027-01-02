using UnityEngine;

namespace COTL_MP_Steam.Sync;

// Pooled visual effects (Projectiles, BarrierAbility, Tentacle, etc.) can be recycled
// on both host and guest. A lease owns a single activation and restores pooled state on disable.
internal sealed class MirroredEffectLease : MonoBehaviour
{
	private bool _active;

	internal static void Attach(GameObject target)
	{
		if (target == null)
		{
			return;
		}
		MirroredEffectLease lease = target.GetComponent<MirroredEffectLease>();
		if (lease == null)
		{
			lease = target.AddComponent<MirroredEffectLease>();
		}
		lease._active = true;
	}

	internal static void ClearActive(GameObject target)
	{
		if (target == null)
		{
			return;
		}
		MirroredEffectLease lease = target.GetComponent<MirroredEffectLease>();
		if (lease != null)
		{
			lease._active = false;
		}
	}

	private void OnDisable()
	{
		Release();
	}

	private void OnDestroy()
	{
		Release();
	}

	private void Release()
	{
		if (_active)
		{
			_active = false;
			VisualSync.ReleaseMirroredObject(gameObject);
		}
	}
}
