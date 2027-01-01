using System.Collections.Generic;

namespace COTL_MP_Steam.Content;

internal sealed class ContentRow
{
	public const string WorldLabel = "Host's world (base, hub, progress)";

	public string Folder;

	public string Category;

	public string Owner = "";

	public bool IsWorld;

	public bool NeedsRestart;

	public int HostItems;

	public int Files;

	public int Missing;

	public long MissingBytes;

	public int MissingItems;

	public int Received;

	public long ReceivedBytes;

	public ContentRowStatus Status;

	public readonly List<string> MissingNames = new List<string>();

	internal readonly HashSet<string> Pending = new HashSet<string>();

	internal readonly Dictionary<string, long> PendingSizes = new Dictionary<string, long>();

	public bool IsBridge => !string.IsNullOrEmpty(Owner);

	public string Loads
	{
		get
		{
			if (!NeedsRestart)
			{
				return "live";
			}
			return "restart";
		}
	}

	public bool Complete => Received >= Missing;
}
