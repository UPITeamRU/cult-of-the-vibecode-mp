using UnityEngine;

namespace COTL_MP_Steam.UI;

internal sealed class HandshakePanelDriver : MonoBehaviour
{
	private void Update()
	{
		HandshakePanel.Tick();
	}
}
