using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace RWS.CameraIO
{
    /// <summary>One downscaled RGBA32 camera frame. Pixel rows run TOP to BOTTOM (what MediaPipe expects).</summary>
    public readonly struct CameraFrame
    {
        public readonly NativeArray<byte> Pixels;
        public readonly int Width;
        public readonly int Height;

        public CameraFrame(NativeArray<byte> pixels, int width, int height)
        {
            Pixels = pixels;
            Width = width;
            Height = height;
        }
    }

    /// <summary>
    /// Copies the latest AR camera image into small native buffers for pose detection.
    ///
    /// - Downscales to ~480 px wide: pose detection does not need full resolution and it keeps the phone cool.
    /// - Uses a ring of buffers. MediaPipe reads a submitted frame asynchronously, so a buffer must not be
    ///   overwritten while it is still being processed. With the pose provider throttled to one frame per
    ///   ~66 ms, a buffer is reused only after about 4 x 66 ms, far longer than one inference takes.
    /// - Transformation.None keeps the sensor's top-down row order; no flip is needed for MediaPipe.
    ///
    /// The app is landscape-only, so the CPU image lines up with the screen.
    /// </summary>
    public class CameraFrameGrabber : System.IDisposable
    {
        const int RingSize = 4;

        readonly ARCameraManager _camera;
        readonly int _targetWidth;
        readonly NativeArray<byte>[] _ring = new NativeArray<byte>[RingSize];
        readonly NativeArray<byte>[] _regionRing = new NativeArray<byte>[6];
        int _regionNext;
        int _next;
        int _w, _h;

        public CameraFrameGrabber(ARCameraManager camera, int targetWidth = 480)
        {
            _camera = camera;
            _targetWidth = targetWidth;
        }

        /// <summary>
        /// Horizontal field of view of the camera IMAGE in degrees, read from the phone's lens data (focal length in pixels).
        /// Camera.fieldOfView must NOT be used: AR Foundation sets the projection matrix directly, so that value stays at its
        /// default (60 degrees vertical = about 103 degrees horizontal), which is far wider than a phone camera.
        /// </summary>
        public float HorizontalFovDeg
        {
            get
            {
                if (_camera != null && _camera.TryGetIntrinsics(out var k) && k.focalLength.x > 1f && k.resolution.x > 0)
                {
                    float deg = 2f * Mathf.Atan(k.resolution.x / (2f * k.focalLength.x)) * Mathf.Rad2Deg;
                    if (deg > 35f && deg < 120f) return deg;
                }

                // fallback: the AR projection matrix (horizontal extent of the displayed view)
                var cam = _camera != null ? _camera.GetComponent<Camera>() : null;
                if (cam != null)
                {
                    float m00 = cam.projectionMatrix.m00;
                    if (m00 > 0.3f)
                    {
                        float deg = 2f * Mathf.Atan(1f / m00) * Mathf.Rad2Deg;
                        if (deg > 35f && deg < 120f) return deg;
                    }
                }
                return 65f;
            }
        }

        NativeArray<byte> _scanSrc;
        readonly NativeArray<byte>[] _scanRot = new NativeArray<byte>[2];
        int _scanNext;

        /// <summary>
        /// For scanning with the phone held upright (portrait): a sharper frame (width px on the long side), turned 90 degrees
        /// so the person stands upright in it. The camera's image itself stays sideways when the phone turns; the body
        /// detector needs people upright. clockwise picks the turn (which one is right depends on the phone).
        /// </summary>
        public bool TryGrabUpright(int width, bool clockwise, out CameraFrame frame)
        {
            frame = default;
            if (_camera == null || !_camera.TryAcquireLatestCpuImage(out XRCpuImage image)) return false;
            int w, h;
            using (image)
            {
                w = Mathf.Min(width, image.width);
                h = Mathf.Max(1, Mathf.RoundToInt(w * (float)image.height / image.width));
                var conv = new XRCpuImage.ConversionParams(image, TextureFormat.RGBA32)
                {
                    outputDimensions = new Vector2Int(w, h),
                    transformation = XRCpuImage.Transformation.None
                };
                int size = image.GetConvertedDataSize(conv);
                if (!_scanSrc.IsCreated || _scanSrc.Length != size)
                {
                    if (_scanSrc.IsCreated) _scanSrc.Dispose();
                    _scanSrc = new NativeArray<byte>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                    for (int i = 0; i < 2; i++)
                    {
                        if (_scanRot[i].IsCreated) _scanRot[i].Dispose();
                        _scanRot[i] = new NativeArray<byte>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                    }
                }
                image.Convert(conv, _scanSrc);
            }

            var dstBytes = _scanRot[_scanNext];
            _scanNext = (_scanNext + 1) % 2;
            var src = _scanSrc.Reinterpret<int>(1);
            var dst = dstBytes.Reinterpret<int>(1);
            // one RGBA pixel = one int; new size is h x w
            if (clockwise)
            {
                for (int y = 0; y < h; y++)
                {
                    int row = y * w, col = h - 1 - y;
                    for (int x = 0; x < w; x++) dst[x * h + col] = src[row + x];
                }
            }
            else
            {
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++) dst[(w - 1 - x) * h + y] = src[row + x];
                }
            }
            frame = new CameraFrame(dstBytes, h, w);
            return true;
        }

        public bool TryGrab(out CameraFrame frame)
        {
            frame = default;
            if (_camera == null || !_camera.TryAcquireLatestCpuImage(out XRCpuImage image)) return false;

            using (image)
            {
                int w = _targetWidth;
                int h = Mathf.Max(1, Mathf.RoundToInt(w * (float)image.height / image.width));

                var conv = new XRCpuImage.ConversionParams(image, TextureFormat.RGBA32)
                {
                    outputDimensions = new Vector2Int(w, h),
                    transformation = XRCpuImage.Transformation.None
                };

                int size = image.GetConvertedDataSize(conv);
                if (w != _w || h != _h || !_ring[0].IsCreated || _ring[0].Length != size)
                {
                    FreeRing();
                    for (int i = 0; i < RingSize; i++)
                        _ring[i] = new NativeArray<byte>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                    _w = w;
                    _h = h;
                }

                var buffer = _ring[_next];
                _next = (_next + 1) % RingSize;
                image.Convert(conv, buffer);
                frame = new CameraFrame(buffer, w, h);
            }
            return true;
        }

        /// <summary>
        /// Converts only a square region of the camera's FULL-resolution image (centre cx,cy normalized; side as a fraction of the
        /// image width) to outSize x outSize RGBA. A phone in someone's hands is far sharper here than in the small whole-frame image.
        /// region = (x0, y0, width, height), all normalized to the full image.
        /// </summary>
        public bool TryGrabRegion(float cx, float cy, float sideOfWidth, int outSize, out CameraFrame frame, out Vector4 region)
        {
            frame = default;
            region = default;
            if (_camera == null || !_camera.TryAcquireLatestCpuImage(out XRCpuImage image)) return false;

            using (image)
            {
                int shortSide = Mathf.Min(image.width, image.height);
                int side = Mathf.Clamp(Mathf.RoundToInt(sideOfWidth * image.width), Mathf.Min(160, shortSide), shortSide);
                int x0 = Mathf.Clamp(Mathf.RoundToInt(cx * image.width - side * 0.5f), 0, image.width - side);
                int y0 = Mathf.Clamp(Mathf.RoundToInt(cy * image.height - side * 0.5f), 0, image.height - side);

                // never ask for more pixels than the region has: Android (ARCore) rejects up-scaling in the conversion
                int outDim = Mathf.Min(outSize, side);
                var conv = new XRCpuImage.ConversionParams(image, TextureFormat.RGBA32)
                {
                    inputRect = new RectInt(x0, y0, side, side),
                    outputDimensions = new Vector2Int(outDim, outDim),
                    transformation = XRCpuImage.Transformation.None
                };

                int size = image.GetConvertedDataSize(conv);
                int i = _regionNext;
                _regionNext = (_regionNext + 1) % _regionRing.Length;
                if (!_regionRing[i].IsCreated || _regionRing[i].Length != size)
                {
                    if (_regionRing[i].IsCreated) _regionRing[i].Dispose();
                    _regionRing[i] = new NativeArray<byte>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                }
                image.Convert(conv, _regionRing[i]);
                frame = new CameraFrame(_regionRing[i], outDim, outDim);
                region = new Vector4(x0 / (float)image.width, y0 / (float)image.height, side / (float)image.width, side / (float)image.height);
            }
            return true;
        }

        void FreeRing()
        {
            for (int i = 0; i < RingSize; i++)
            {
                if (_ring[i].IsCreated) _ring[i].Dispose();
            }
        }

        public void Dispose()
        {
            FreeRing();
            if (_scanSrc.IsCreated) _scanSrc.Dispose();
            for (int i = 0; i < 2; i++) if (_scanRot[i].IsCreated) _scanRot[i].Dispose();
            for (int i = 0; i < _regionRing.Length; i++)
                if (_regionRing[i].IsCreated) _regionRing[i].Dispose();
        }
    }
}
