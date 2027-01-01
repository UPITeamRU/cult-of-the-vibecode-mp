using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace COTL_MP_Steam.UI;

internal sealed class HoverRelay : MonoBehaviour, IPointerEnterHandler, IEventSystemHandler, IPointerExitHandler
{
	public Action<bool> Changed;

	public void OnPointerEnter(PointerEventData eventData)
	{
		Changed?.Invoke(obj: true);
	}

	public void OnPointerExit(PointerEventData eventData)
	{
		Changed?.Invoke(obj: false);
	}

	private void OnDisable()
	{
		Changed?.Invoke(obj: false);
	}
}
