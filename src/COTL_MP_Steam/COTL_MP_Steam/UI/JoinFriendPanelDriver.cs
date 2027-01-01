using UnityEngine;

namespace COTL_MP_Steam.UI;

internal sealed class JoinFriendPanelDriver : MonoBehaviour
{
	private void Update()
	{
		JoinFriendPanel.Tick();
	}
}
