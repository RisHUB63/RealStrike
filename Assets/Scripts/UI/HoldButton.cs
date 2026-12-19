using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace RWS.UI
{
    /// <summary>
    /// A touch button that reacts the instant the finger goes DOWN (a normal Button waits for release, which
    /// feels laggy for a fire button) and reports whether it is still held. Shrinks slightly while pressed.
    /// Sliding the finger off the button releases it. While Locked (layout editing) it ignores touches.
    /// </summary>
    public class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        public bool Held { get; private set; }
        public bool Locked;
        public float PressScale = 0.9f;   // how much the button shrinks while pressed
        public event Action Down;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (Locked) return;
            Held = true;
            transform.localScale = new Vector3(PressScale, PressScale, 1f);
            Down?.Invoke();
        }

        public void OnPointerUp(PointerEventData eventData) { Release(); }
        public void OnPointerExit(PointerEventData eventData) { Release(); }
        void OnDisable() { Release(); }

        void Release()
        {
            Held = false;
            transform.localScale = Vector3.one;
        }
    }
}
