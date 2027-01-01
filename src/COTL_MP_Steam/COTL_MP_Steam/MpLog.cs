namespace COTL_MP_Steam;

internal static class MpLog
{
	public static void Info(string message)
	{
		Plugin.Log?.LogInfo("[MP] " + message);
	}

	public static void Warn(string message)
	{
		Plugin.Log?.LogWarning("[MP] " + message);
	}

	public static void Error(string message)
	{
		Plugin.Log?.LogError("[MP] " + message);
	}
}
