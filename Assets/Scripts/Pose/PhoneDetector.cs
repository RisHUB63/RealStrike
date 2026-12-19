#if RWS_MEDIAPIPE
using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace RWS.Pose
{
    /// <summary>
    /// Finds phones in the camera view with MediaPipe's ObjectDetector (EfficientDet-Lite2, COCO classes "cell phone" / "remote").
    ///
    /// A phone is small and the detector shrinks every image to a fixed size, so on a whole frame a phone a few metres away is
    /// only a handful of pixels. Every other detection therefore runs on a CROP around the aimed-at person's hands and upper body,
    /// cut straight from the camera's full-resolution image (CameraFrameGrabber.TryGrabRegion). Crop results are mapped back to
    /// whole-frame coordinates. Results are kept for about a second, so one missed frame does not drop the phone (see GetAt).
    /// </summary>
    public sealed class PhoneDetector : IPhoneProvider, IDisposable
    {
        struct Entry
        {
            public float Time;
            public List<PhoneBox> Boxes;
        }

        struct Info   // where the submitted image sits inside the whole camera frame (normalized), and its pixel size
        {
            public float NX0, NY0, NW, NH;
            public int W, H;
        }

        const int HistorySize = 24;
        const float KeepSeconds = 1.0f;          // how far back a sighting still counts
        const float FutureSeconds = 0.25f;       // results newer than the shot (shots are judged on a slightly older frame)
        const float MinSubmitInterval = 0.12f;   // ~8 detections per second, alternating whole frame and crop

        readonly object _lock = new object();
        readonly Entry[] _history = new Entry[HistorySize];
        readonly Dictionary<long, Info> _pending = new Dictionary<long, Info>();
        readonly float _t0;
        int _write, _count;
        float _lastSubmit = -1f;
        long _lastTimestampMs = -1;
        bool _nextIsCrop;
        Mediapipe.Tasks.Vision.ObjectDetector.ObjectDetector _detector;

        /// <summary>1 = normal rate; larger values slow detection down (the game raises it when the frame rate drops).</summary>
        public float Throttle = 1f;

        /// <summary>True when a new image would be accepted.</summary>
        public bool Due => _detector != null && (_lastSubmit < 0f || Time.realtimeSinceStartup - _lastSubmit >= MinSubmitInterval * Throttle);

        /// <summary>True when the next detection should run on a zoomed crop (if there is a person to zoom on).</summary>
        public bool WantsCrop => _nextIsCrop;

        public PhoneDetector(byte[] modelBytes, float minScore = 0.12f)
        {
            _t0 = Time.realtimeSinceStartup;

            var baseOptions = new Mediapipe.Tasks.Core.BaseOptions(
                Mediapipe.Tasks.Core.BaseOptions.Delegate.CPU,
                modelAssetBuffer: modelBytes);

            // "remote" is included because phones seen from the back are often labelled that way. A false phone still has to be
            // next to a person's hands to count (PhoneHolderCheck), so the extra recall is cheap.
            var options = new Mediapipe.Tasks.Vision.ObjectDetector.ObjectDetectorOptions(
                baseOptions,
                runningMode: Mediapipe.Tasks.Vision.Core.RunningMode.LIVE_STREAM,
                maxResults: 8,
                scoreThreshold: minScore,
                categoryAllowList: new List<string> { "cell phone", "remote" },
                resultCallback: OnResult);

            _detector = Mediapipe.Tasks.Vision.ObjectDetector.ObjectDetector.CreateFromOptions(options);
        }

        /// <summary>Detect on a whole camera frame.</summary>
        public bool SubmitFull(NativeArray<byte> rgba, int width, int height)
            => Send(rgba, width, height, new Info { NX0 = 0f, NY0 = 0f, NW = 1f, NH = 1f, W = width, H = height });

        /// <summary>Detect on a region of the camera image. region = (x0, y0, width, height), normalized to the whole image.</summary>
        public bool SubmitRegion(NativeArray<byte> rgba, int size, Vector4 region)
            => Send(rgba, size, size, new Info { NX0 = region.x, NY0 = region.y, NW = region.z, NH = region.w, W = size, H = size });

        bool Send(NativeArray<byte> rgba, int width, int height, Info info)
        {
            if (_detector == null) return false;
            float now = Time.realtimeSinceStartup;
            if (_lastSubmit >= 0f && now - _lastSubmit < MinSubmitInterval * Throttle) return false;
            _lastSubmit = now;
            _nextIsCrop = !_nextIsCrop;

            long ts = (long)((now - _t0) * 1000f);
            if (ts <= _lastTimestampMs) ts = _lastTimestampMs + 1;   // MediaPipe needs strictly increasing timestamps
            _lastTimestampMs = ts;

            lock (_lock)
            {
                if (_pending.Count > 48) _pending.Clear();   // results that never arrived
                _pending[ts] = info;
            }

            using (var image = new Mediapipe.Image(Mediapipe.ImageFormat.Types.Format.Srgba, width, height, width * 4, rgba))
                _detector.DetectAsync(image, ts);
            return true;
        }

        // Runs on a MediaPipe thread: copy everything out.
        void OnResult(Mediapipe.Tasks.Components.Containers.DetectionResult result, Mediapipe.Image image, long timestampMs)
        {
            Info info;
            lock (_lock)
            {
                if (!_pending.TryGetValue(timestampMs, out info)) return;
                _pending.Remove(timestampMs);
            }

            var boxes = new List<PhoneBox>(2);
            if (result.detections != null)
            {
                for (int i = 0; i < result.detections.Count; i++)
                {
                    var d = result.detections[i];
                    if (d.categories == null || d.categories.Count == 0) continue;
                    var r = d.boundingBox;   // pixels, inside the submitted image
                    float cx = (r.left + r.right) * 0.5f / info.W;
                    float cy = (r.top + r.bottom) * 0.5f / info.H;
                    boxes.Add(new PhoneBox
                    {
                        Center = new Vector2(info.NX0 + cx * info.NW, info.NY0 + cy * info.NH),
                        Half = new Vector2((r.right - r.left) * 0.5f / info.W * info.NW, (r.bottom - r.top) * 0.5f / info.H * info.NH),
                        Score = d.categories[0].score
                    });
                }
            }

            float time = _t0 + timestampMs / 1000f;
            lock (_lock)
            {
                _history[_write] = new Entry { Time = time, Boxes = boxes };
                _write = (_write + 1) % HistorySize;
                if (_count < HistorySize) _count++;
            }
        }

        /// <summary>
        /// All phones seen in the last second (and a moment after), each tagged with its Age in seconds. Near-duplicates are merged,
        /// keeping the freshest. The age lets the hold check allow more slack for older sightings.
        /// </summary>
        public IReadOnlyList<PhoneBox> GetAt(float time)
        {
            var list = new List<PhoneBox>(4);
            lock (_lock)
            {
                for (int i = 0; i < _count; i++)
                {
                    float dt = time - _history[i].Time;        // positive: the sighting is older than the shot
                    if (dt > KeepSeconds || dt < -FutureSeconds) continue;
                    float age = Mathf.Abs(dt);

                    var boxes = _history[i].Boxes;
                    for (int b = 0; b < boxes.Count; b++)
                    {
                        var box = boxes[b];
                        box.Age = age;

                        bool merged = false;
                        for (int k = 0; k < list.Count; k++)
                        {
                            var o = list[k];
                            float reach = Mathf.Max(o.Half.x, box.Half.x) * 1.5f;
                            if (Mathf.Abs(o.Center.x - box.Center.x) < reach && Mathf.Abs(o.Center.y - box.Center.y) < reach * 1.5f)
                            {
                                if (box.Age < o.Age) list[k] = box;
                                merged = true;
                                break;
                            }
                        }
                        if (!merged) list.Add(box);
                    }
                }
            }
            return list;
        }

        public void Dispose()
        {
            try { _detector?.Close(); } catch (Exception) { }
            _detector = null;
        }
    }
}
#endif
