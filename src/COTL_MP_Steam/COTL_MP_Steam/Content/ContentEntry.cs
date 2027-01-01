using System.Collections.Generic;
using System.Linq;

namespace COTL_MP_Steam.Content;

internal sealed class ContentEntry
{
	public string Category;

	public string Name;

	public string Owner = "";

	public bool Optional;

	public bool NeedsRestart;

	public List<ContentFile> Files = new List<ContentFile>();

	public bool Downloadable => string.IsNullOrEmpty(Owner);

	public long Size => Files.Sum((ContentFile f) => f.Size);
}
