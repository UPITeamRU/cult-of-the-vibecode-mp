using System.Collections.Generic;
using src.UINavigator;

namespace COTL_MP_Steam.UI;

internal static class InputLock
{
	private static readonly HashSet<object> Owners = new HashSet<object>();

	private static UINavigatorNew _locked;

	public static bool Held => Owners.Count > 0;

	public static void Hold(object owner)
	{
		if (owner != null && Owners.Add(owner))
		{
			Reassert();
		}
	}

	public static void Release(object owner)
	{
		if (owner != null && Owners.Remove(owner) && Owners.Count <= 0)
		{
			if (_locked != null)
			{
				_locked.LockInput = false;
			}
			_locked = null;
		}
	}

	public static void Reassert()
	{
		if (Owners.Count == 0)
		{
			return;
		}
		UINavigatorNew instance = MonoSingleton<UINavigatorNew>.Instance;
		if (!(instance == null))
		{
			if (!instance.LockInput)
			{
				instance.LockInput = true;
			}
			_locked = instance;
		}
	}
}
