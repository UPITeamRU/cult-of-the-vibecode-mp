using UnityEngine;

namespace COTL_MP_Steam.Sync;

internal static class CameraScope
{
	private const float NearRadius = 14f;

	public static bool NearLocal(Vector3 position)
	{
		if (LocationManager.LocationIsDungeon(PlayerFarming.Location))
		{
			return true;
		}
		PlayerFarming local = Slots.Local;
		if (local == null)
		{
			return true;
		}
		Vector3 vector = ((local.CameraBone != null) ? local.CameraBone.transform.position : local.transform.position);
		float num = position.x - vector.x;
		float num2 = position.y - vector.y;
		return num * num + num2 * num2 <= 196f;
	}

	public static bool NearLocal(GameObject target)
	{
		if (!(target == null))
		{
			return NearLocal(target.transform.position);
		}
		return true;
	}
}
