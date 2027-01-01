using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace COTL_MP_Steam.UI;

internal static class SteamAvatars
{
	private const float RetrySeconds = 2f;

	private static readonly Dictionary<ulong, Texture2D> Cache = new Dictionary<ulong, Texture2D>();

	private static readonly Dictionary<ulong, float> NextTry = new Dictionary<ulong, float>();

	private static Callback<AvatarImageLoaded_t> _loaded;

	public static void Init()
	{
		if (_loaded == null)
		{
			_loaded = Callback<AvatarImageLoaded_t>.Create((AvatarImageLoaded_t result) =>
			{
				Build(result.m_steamID, result.m_iImage);
			});
		}
	}

	public static Texture2D Get(CSteamID id)
	{
		if (id == CSteamID.Nil)
		{
			return null;
		}
		if (Cache.TryGetValue(id.m_SteamID, out var value) && value != null)
		{
			return value;
		}
		if (NextTry.TryGetValue(id.m_SteamID, out var value2) && Time.unscaledTime < value2)
		{
			return null;
		}
		NextTry[id.m_SteamID] = Time.unscaledTime + 2f;
		int mediumFriendAvatar = SteamFriends.GetMediumFriendAvatar(id);
		if (mediumFriendAvatar > 0)
		{
			return Build(id, mediumFriendAvatar);
		}
		if (mediumFriendAvatar == 0)
		{
			SteamFriends.RequestUserInformation(id, bRequireNameOnly: false);
		}
		return null;
	}

	private static Texture2D Build(CSteamID id, int handle)
	{
		if (handle <= 0)
		{
			return null;
		}
		if (!SteamUtils.GetImageSize(handle, out var pnWidth, out var pnHeight) || pnWidth == 0 || pnHeight == 0)
		{
			return null;
		}
		int num = (int)(pnWidth * pnHeight * 4);
		byte[] array = new byte[num];
		if (!SteamUtils.GetImageRGBA(handle, array, num))
		{
			return null;
		}
		byte[] array2 = new byte[num];
		int num2 = (int)(pnWidth * 4);
		for (int i = 0; i < pnHeight; i++)
		{
			Buffer.BlockCopy(array, i * num2, array2, ((int)(pnHeight - 1) - i) * num2, num2);
		}
		Texture2D texture2D = new Texture2D((int)pnWidth, (int)pnHeight, TextureFormat.RGBA32, mipChain: false)
		{
			filterMode = FilterMode.Bilinear,
			wrapMode = TextureWrapMode.Clamp,
			hideFlags = HideFlags.HideAndDontSave
		};
		texture2D.LoadRawTextureData(array2);
		texture2D.Apply(updateMipmaps: false, makeNoLongerReadable: true);
		Cache[id.m_SteamID] = texture2D;
		return texture2D;
	}
}
