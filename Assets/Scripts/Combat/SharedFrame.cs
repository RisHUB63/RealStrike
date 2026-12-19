using UnityEngine;

namespace RWS.Combat
{
    /// <summary>
    /// A coordinate system both phones agree on. Each phone's AR tracking has its own arbitrary origin, so the two
    /// players hold their phones together, pointing the same way, and press SYNC: both phones then call Capture() at
    /// the same moment and treat "here, facing this way" as the origin and the forward direction.
    /// After that, positions from either phone can be compared directly (metres, y up).
    /// </summary>
    public class SharedFrame
    {
        public bool Synced { get; private set; }

        Vector3 _origin;
        Quaternion _inverseYaw = Quaternion.identity;

        /// <summary>
        /// The direction a phone is "facing" on the ground, as a flat vector. Held up to aim, that is where the camera points.
        /// Lying flat on a table the camera points at the table or the ceiling, so its forward has no usable direction (a 6 degree
        /// tilt of the table would pick a random one). There the phone is facing the way its TOP edge points: lift it to aim and the
        /// camera ends up looking that way. In between, the two are blended so the heading never jumps.
        /// </summary>
        public static Vector3 Heading(Quaternion rot)
        {
            Vector3 fwd = rot * Vector3.forward;
            Vector3 up = rot * Vector3.up;
            Vector3 fromFwd = Flat(fwd);
            Vector3 fromTop = Flat(up) * (fwd.y > 0f ? -1f : 1f);

            float flat = Mathf.InverseLerp(0.55f, 0.85f, Mathf.Abs(fwd.y));   // 0 = held up to aim, 1 = lying flat
            Vector3 a = fromFwd.sqrMagnitude > 1e-6f ? fromFwd.normalized : Vector3.zero;
            Vector3 b = fromTop.sqrMagnitude > 1e-6f ? fromTop.normalized : Vector3.zero;
            Vector3 h = Vector3.Lerp(a, b, flat);
            return h.sqrMagnitude > 1e-4f ? h.normalized : Vector3.forward;
        }

        /// <summary>Starts the shared frame at a position and heading (already averaged over a moment, so one noisy frame can't spoil it).</summary>
        public void Capture(Vector3 position, Vector3 heading)
        {
            _origin = position;
            float yaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;
            _inverseYaw = Quaternion.Euler(0f, -yaw, 0f);
            Synced = true;
        }

        public void Capture(Transform phone) { Capture(phone.position, Heading(phone.rotation)); }

        public Vector3 ToShared(Vector3 world) => _inverseYaw * (world - _origin);
        public Quaternion RotToShared(Quaternion worldRotation) => _inverseYaw * worldRotation;

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
    }
}
