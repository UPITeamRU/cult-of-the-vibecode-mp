using System.Collections.Generic;
using System.Linq;

namespace COTL_MP_Steam.Content;

internal sealed class ContentReport
{
	public readonly List<ContentRow> Rows = new List<ContentRow>();

	public int ItemsAffected;

	public int FilesMissing;

	public long BytesMissing;

	public readonly List<string> AffectedItems = new List<string>();

	public readonly List<string> RestartFolders = new List<string>();

	public bool RestartNeeded;

	public int WorldFiles;

	public long WorldBytes;

	public int InstallFiles;

	public readonly List<string> InstallOwners = new List<string>();

	public readonly List<string> InstallItems = new List<string>();

	public bool Downloading;

	public bool Finished;

	public int FilesExpected;

	public long BytesExpected;

	public int FilesReceived;

	public long BytesReceived;

	public int Incomplete;

	public bool NeedsInstall => InstallOwners.Count > 0;

	public string ByeDetail => string.Format("{0} item{1}, {2:0.#} MB", ItemsAffected, (ItemsAffected == 1) ? "" : "s", (float)(BytesMissing / 1024) / 1024f);

	public static ContentReport Build(List<ContentEntry> entries, IReadOnlyDictionary<ContentFile, string> missing)
	{
		ContentReport contentReport = new ContentReport();
		Dictionary<string, ContentRow> dictionary = new Dictionary<string, ContentRow>();
		List<ContentRow> list = new List<ContentRow>();
		HashSet<string> hashSet = new HashSet<string>();
		foreach (ContentEntry entry in entries)
		{
			HashSet<ContentRow> hashSet2 = new HashSet<ContentRow>();
			HashSet<ContentRow> hashSet3 = new HashSet<ContentRow>();
			bool flag = false;
			foreach (ContentFile file in entry.Files)
			{
				bool flag2 = ContentSync.IsWorldState(file.RelativePath);
				string key = (flag2 ? "\u0001world" : (entry.Category + "\u0001" + entry.Owner));
				if (!dictionary.TryGetValue(key, out var value))
				{
					value = (dictionary[key] = new ContentRow
					{
						Category = (flag2 ? "" : entry.Category),
						Owner = (flag2 ? "" : (entry.Owner ?? "")),
						IsWorld = flag2,
						Folder = (flag2 ? "Host's world (base, hub, progress)" : (string.IsNullOrEmpty(entry.Owner) ? entry.Category : (entry.Category + " (" + entry.Owner + ")")))
					});
					list.Add(value);
				}
				if (hashSet2.Add(value))
				{
					value.HostItems++;
				}
				if (entry.NeedsRestart)
				{
					value.NeedsRestart = true;
				}
				value.Files++;
				if (flag2)
				{
					value.Missing++;
					value.MissingBytes += file.Size;
					value.Pending.Add(file.RelativePath);
					value.PendingSizes[file.RelativePath] = file.Size;
					contentReport.WorldFiles++;
					contentReport.WorldBytes += file.Size;
				}
				else if (missing.ContainsKey(file))
				{
					value.Missing++;
					value.MissingBytes += file.Size;
					flag = true;
					if (hashSet3.Add(value))
					{
						value.MissingItems++;
						value.MissingNames.Add(entry.Name);
					}
					if (entry.Downloadable)
					{
						value.Pending.Add(file.RelativePath);
						value.PendingSizes[file.RelativePath] = file.Size;
						contentReport.FilesMissing++;
						contentReport.BytesMissing += file.Size;
					}
					else
					{
						contentReport.InstallFiles++;
					}
				}
			}
			if (!flag)
			{
				continue;
			}
			if (entry.Downloadable)
			{
				contentReport.ItemsAffected++;
				contentReport.AffectedItems.Add(entry.Category + "/" + entry.Name);
				if (entry.NeedsRestart)
				{
					contentReport.RestartNeeded = true;
					if (hashSet.Add(entry.Category))
					{
						contentReport.RestartFolders.Add(entry.Category);
					}
				}
			}
			else
			{
				if (!contentReport.InstallOwners.Contains(entry.Owner))
				{
					contentReport.InstallOwners.Add(entry.Owner);
				}
				contentReport.InstallItems.Add(entry.Category + "/" + entry.Name);
			}
		}
		foreach (ContentRow item in list)
		{
			item.Status = BaseStatus(item);
		}
		contentReport.Rows.AddRange(from pair in list.Select((ContentRow row, int index) => (row: row, index: index))
			orderby Rank(pair.row.Status), pair.index
			select pair.row);
		return contentReport;
	}

	private static ContentRowStatus BaseStatus(ContentRow row)
	{
		if (row.IsWorld)
		{
			return ContentRowStatus.World;
		}
		if (row.Missing == 0)
		{
			return ContentRowStatus.Match;
		}
		if (!row.IsBridge)
		{
			return ContentRowStatus.Download;
		}
		return ContentRowStatus.Install;
	}

	private static int Rank(ContentRowStatus status)
	{
		return status switch
		{
			ContentRowStatus.Install => 0, 
			ContentRowStatus.Download => 1, 
			ContentRowStatus.World => 2, 
			_ => 3, 
		};
	}

	public ContentRow RowFor(string relativePath)
	{
		foreach (ContentRow row in Rows)
		{
			if (row.Pending.Contains(relativePath))
			{
				return row;
			}
		}
		return null;
	}

	public void BeginDownload(int files, long bytes)
	{
		Downloading = true;
		Finished = false;
		FilesExpected = files;
		BytesExpected = bytes;
		FilesReceived = 0;
		BytesReceived = 0L;
		Incomplete = 0;
		foreach (ContentRow row in Rows)
		{
			row.Received = 0;
			row.ReceivedBytes = 0L;
			if (row.Pending.Count > 0)
			{
				row.Status = ContentRowStatus.Waiting;
			}
		}
	}

	public bool MarkReceived(string relativePath)
	{
		ContentRow contentRow = RowFor(relativePath);
		if (contentRow == null || !Downloading || Finished)
		{
			return false;
		}
		if (contentRow.Received < contentRow.Pending.Count)
		{
			contentRow.Received++;
		}
		if (contentRow.PendingSizes.TryGetValue(relativePath, out var value))
		{
			contentRow.ReceivedBytes += value;
		}
		FilesReceived++;
		contentRow.Status = ((contentRow.Received >= contentRow.Pending.Count) ? ContentRowStatus.Done : ContentRowStatus.Downloading);
		return true;
	}

	public void MarkInFlight(string relativePath)
	{
		ContentRow contentRow = RowFor(relativePath);
		if (contentRow != null && Downloading && !Finished && contentRow.Status == ContentRowStatus.Waiting)
		{
			contentRow.Status = ContentRowStatus.Downloading;
		}
	}

	public void Finish(long bytesReceived, int filesReceived, int incomplete)
	{
		if (!Downloading || Finished)
		{
			return;
		}
		Finished = true;
		BytesReceived = bytesReceived;
		FilesReceived = filesReceived;
		Incomplete = incomplete;
		foreach (ContentRow row in Rows)
		{
			if (row.Pending.Count != 0)
			{
				row.Status = ((row.Received >= row.Pending.Count) ? ContentRowStatus.Done : ContentRowStatus.Incomplete);
			}
		}
	}
}
