namespace COTL_MP_Steam.UI;

internal enum HandshakeState
{
	VersionMismatch,
	ModMismatch,
	MissingContentMods,
	InstallMod,
	DownloadsRequired,
	Downloading,
	DownloadIncomplete,
	RestartRequired,
	JoiningManifest,
	JoiningContent,
	JoiningSave,
	JoiningLoad,
	Ended
}
