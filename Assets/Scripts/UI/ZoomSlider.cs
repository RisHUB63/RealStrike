using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace RWS.UI
{
    /// <summary>Vertical touch slider: drag anywhere on the track; Value goes 0 (bottom) to 1 (top).</summary>
    public class ZoomSlider : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        public float Value { get; private set; }
        public event Action<float> Changed;
        public RectTransform Handle;

        RectTransform _rt;

        void Awake() { _rt = GetComponent<RectTransform>(); }

        public void SetValue(float v, bool notify)
        {
            Value = Mathf.Clamp01(v);
            if (Handle != null) Handle.anchorMin = Handle.anchorMax = new Vector2(0.5f, Value);
            if (notify) Changed?.Invoke(Value);
        }

        public void OnPointerDown(PointerEventData e) { Move(e); }
        public void OnDrag(PointerEventData e) { Move(e); }

        void Move(PointerEventData e)
        {
            if (_rt == null) _rt = GetComponent<RectTransform>();
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_rt, e.position, e.pressEventCamera, out Vector2 local)) return;
            Rect r = _rt.rect;
            SetValue((local.y - r.yMin) / Mathf.Max(1f, r.height), true);
        }
    }
}
