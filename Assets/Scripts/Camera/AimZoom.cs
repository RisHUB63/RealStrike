using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace RWS.CameraIO
{
    /// <summary>
    /// Digital zoom for the camera feed while aiming. The feed is drawn by a shader that reads a "display transform"
    /// matrix; just before each draw this multiplies in a zoom about the centre of the screen, so the crosshair
    /// still points at exactly the same spot. (AR sessions give no real optical zoom.)
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class AimZoom : MonoBehaviour
    {
        public float Target = 1f;   // 1 = no zoom
        public float Speed = 12f;

        static readonly int DisplayTransformId = Shader.PropertyToID("_UnityDisplayTransform");

        Camera _cam;
        ARCameraBackground _background;
        float _zoom = 1f;
        Matrix4x4 _base, _applied;
        bool _haveApplied;

        void OnEnable()
        {
            _cam = GetComponent<Camera>();
            _background = GetComponent<ARCameraBackground>();
            Camera.onPreRender += HandlePreRender;
        }

        void OnDisable()
        {
            Camera.onPreRender -= HandlePreRender;
        }

        void Update()
        {
            _zoom = Mathf.Lerp(_zoom, Target, 1f - Mathf.Exp(-Speed * Time.unscaledDeltaTime));
            if (Mathf.Abs(_zoom - Target) < 0.002f) _zoom = Target;
        }

        void HandlePreRender(Camera c)
        {
            if (c != _cam || _background == null) return;
            Material mat = _background.material;
            if (mat == null || !mat.HasProperty(DisplayTransformId)) return;

            // AR Foundation rewrites the matrix only when a new camera frame arrives. If what is on the material is
            // not what we wrote last time, it is a fresh original; otherwise keep the original we remembered.
            Matrix4x4 current = mat.GetMatrix(DisplayTransformId);
            if (!_haveApplied || !Same(current, _applied)) _base = current;

            if (_zoom <= 1.001f)
            {
                if (_haveApplied) { mat.SetMatrix(DisplayTransformId, _base); _haveApplied = false; }
                return;
            }

            // texcoord = [u v 1 1] * M. Zoom in screen space first: u' = 0.5 + (u - 0.5) / zoom (same for v).
            float s = 1f / _zoom;
            float o = 0.5f * (1f - s);
            var z = Matrix4x4.identity;
            z.m00 = s; z.m11 = s;
            z.m20 = o; z.m21 = o;

            _applied = z * _base;
            mat.SetMatrix(DisplayTransformId, _applied);
            _haveApplied = true;
        }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++)
                if (!Mathf.Approximately(a[i], b[i])) return false;
            return true;
        }
    }
}
