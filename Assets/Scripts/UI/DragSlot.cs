using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace RWS.UI
{
    /// <summary>Lets a HUD button be picked up and dragged while the layout editor is open.</summary>
    public class DragSlot : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        public bool Editing;
        public Action Selected;
        public Action<Vector2> Dragged;   // screen position of the finger

        public void OnPointerDown(PointerEventData e) { if (Editing) Selected?.Invoke(); }
        public void OnDrag(PointerEventData e) { if (Editing) Dragged?.Invoke(e.position); }
    }
}
