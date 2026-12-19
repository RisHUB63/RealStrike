#if RWS_MEDIAPIPE
// Compiled only after the MediaPipe Unity Plugin is imported (the editor script MediaPipeDefineSetter adds
// the RWS_MEDIAPIPE define automatically). Written against plugin v0.16.3.

using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace RWS.Pose
{
    /// <summary>
    /// Real body-pose detection for iOS + Android using MediaPipe's PoseLandmarker in LIVE_STREAM mode.
    ///
    /// Flow: GameBootstrap grabs a camera frame and calls Submit(). MediaPipe runs inference on its own
    /// native thread and calls OnResult when done. Each result is stored with the time of the frame it was
    /// computed from, in a short history. GetAt(t) returns the result closest to t, so a shot is judged on
    /// the frame the player saw when pressing FIRE, not on a frame that arrived later.
    /// </summary>
    public sealed class MediaPipePoseProvider : IPoseProvider, IDisposable
    {
        struct Entry
        {
            public float Time;
            public List<PosePerson> People;
            public int Seq;            // increases with every result
            public SourceFrame Frame;  // the exact picture these people were found in
            public bool HasFrame;
            public float LatencyMs;    // from handing the frame in to the answer coming back
        }

        /// <summary>The camera picture a result was computed from (still in the grabber's ring buffer when the result arrives).</summary>
        public struct SourceFrame
        {
            public NativeArray<byte> Pixels;
            public int Width, Height;
            public Vector4 Region;     // where it sits in the full camera image (0..1); (0,0,1,1) for a whole frame
            public long SubmitTicks;
        }

        readonly Dictionary<long, SourceFrame> _frames = new Dictionary<long, SourceFrame>();
        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        int _seq;

        const int HistorySize = 16;
        const float MaxStaleSeconds = 0.5f;   // ignore results older than this: the person has moved on
        const float MinSubmitInterval = 0.066f; // ~15 detections per second

        readonly object _lock = new object();
        readonly Entry[] _history = new Entry[HistorySize];
        readonly List<PosePerson> _none = new List<PosePerson>(0);
        readonly float _t0;
        int _write;
        int _count;
        float _lastSubmit = -1f;
        long _lastTimestampMs = -1;
        Mediapipe.Tasks.Vision.PoseLandmarker.PoseLandmarker _landmarker;

        // frames sent as a zoomed crop: timestamp -> where the crop sits in the full image (x, y, width, height, 0..1)
        readonly Dictionary<long, Vector4> _regions = new Dictionary<long, Vector4>();

        public float ImageAspect { get; private set; } = 9f / 16f;

        /// <summary>1 = normal rate; larger values slow detection down (the game raises it when the frame rate drops).</summary>
        public float Throttle = 1f;

        /// <summary>True when enough time has passed that a new frame would be accepted by Submit.</summary>
        public bool Due => _landmarker != null && (_lastSubmit < 0f || Time.realtimeSinceStartup - _lastSubmit >= MinSubmitInterval * Throttle);

        /// <param name="modelBytes">Contents of pose_landmarker_lite.task (imported as a .bytes TextAsset).</param>
        const int MaskWidth = 96;   // the person mask is kept small: enough to tell person from background

        public MediaPipePoseProvider(byte[] modelBytes, int numPoses = 2, float minConfidence = 0.5f)
        {
            _t0 = Time.realtimeSinceStartup;

            var baseOptions = new Mediapipe.Tasks.Core.BaseOptions(
                Mediapipe.Tasks.Core.BaseOptions.Delegate.CPU,
                modelAssetBuffer: modelBytes);

            var options = new Mediapipe.Tasks.Vision.PoseLandmarker.PoseLandmarkerOptions(
                baseOptions,
                runningMode: Mediapipe.Tasks.Vision.Core.RunningMode.LIVE_STREAM,
                numPoses: numPoses,
                minPoseDetectionConfidence: minConfidence,
                minPosePresenceConfidence: minConfidence,
                minTrackingConfidence: minConfidence,
                outputSegmentationMasks: true,   // which pixels are the person: lets clothes be read without the background
                resultCallback: OnResult);

            _landmarker = Mediapipe.Tasks.Vision.PoseLandmarker.PoseLandmarker.CreateFromOptions(options);
        }

        /// <summary>
        /// Send one camera frame (RGBA, top-down rows) for detection. Returns immediately.
        /// Frames arriving faster than ~15/s are skipped. Call from the main thread.
        /// </summary>
        public bool Submit(NativeArray<byte> rgba, int width, int height) => Submit(rgba, width, height, null);

        /// <summary>
        /// Send a zoomed crop (while scoped). region = where the crop sits in the full camera image; results are mapped back to
        /// full-image coordinates, so everything else (hit zones, distance) works as if the whole frame had been analysed.
        /// A far-away person who is a few pixels tall in the whole frame fills the crop, so the body is still found.
        /// </summary>
        public bool SubmitRegion(NativeArray<byte> rgba, int width, int height, Vector4 region) => Submit(rgba, width, height, region);

        bool Submit(NativeArray<byte> rgba, int width, int height, Vector4? region)
        {
            if (_landmarker == null) return false;
            float now = Time.realtimeSinceStartup;
            if (_lastSubmit >= 0f && now - _lastSubmit < MinSubmitInterval * Throttle) return false;
            _lastSubmit = now;
            if (!region.HasValue) ImageAspect = (float)height / width;   // a crop is square: keep the full image's shape

            long ts = (long)((now - _t0) * 1000f);
            if (ts <= _lastTimestampMs) ts = _lastTimestampMs + 1; // MediaPipe needs strictly increasing timestamps
            _lastTimestampMs = ts;
            if (region.HasValue) lock (_lock) { _regions[ts] = region.Value; if (_regions.Count > 32) _regions.Clear(); }
            lock (_lock)
            {
                _frames[ts] = new SourceFrame
                {
                    Pixels = rgba, Width = width, Height = height,
                    Region = region ?? new Vector4(0f, 0f, 1f, 1f), SubmitTicks = Clock.ElapsedTicks
                };
                if (_frames.Count > 32) _frames.Clear();
            }

            using (var image = new Mediapipe.Image(Mediapipe.ImageFormat.Types.Format.Srgba, width, height, width * 4, rgba))
            {
                _landmarker.DetectAsync(image, ts);
            }
            return true;
        }

        // Runs on a MediaPipe thread. Copy everything out: the plugin reuses/disposes its result objects.
        void OnResult(Mediapipe.Tasks.Vision.PoseLandmarker.PoseLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            var people = new List<PosePerson>(2);
            Vector4 r = new Vector4(0f, 0f, 1f, 1f);
            lock (_lock) { if (_regions.TryGetValue(timestampMs, out var found)) { r = found; _regions.Remove(timestampMs); } }
            if (result.poseLandmarks != null)
            {
                for (int i = 0; i < result.poseLandmarks.Count; i++)
                {
                    var lms = result.poseLandmarks[i].landmarks;
                    if (lms == null) continue;

                    var person = new PosePerson { TrackId = i };
                    int n = Math.Min(lms.Count, Idx.Count);
                    for (int j = 0; j < n; j++)
                    {
                        var l = lms[j];
                        person.Points[j] = new Landmark(new Vector2(r.x + l.x * r.z, r.y + l.y * r.w), Visibility(l.visibility));
                    }
                    if (result.segmentationMasks != null && i < result.segmentationMasks.Count)
                        CopyMask(result.segmentationMasks[i], person, r);
                    people.Add(person);
                }
            }
            if (result.segmentationMasks != null)
                foreach (var m in result.segmentationMasks) try { m?.Dispose(); } catch (Exception) { }

            float time = _t0 + timestampMs / 1000f;
            lock (_lock)
            {
                bool has = _frames.TryGetValue(timestampMs, out var src);
                if (has) _frames.Remove(timestampMs);
                float lat = has ? (float)((Clock.ElapsedTicks - src.SubmitTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency) : -1f;
                _history[_write] = new Entry { Time = time, People = people, Seq = ++_seq, Frame = src, HasFrame = has, LatencyMs = lat };
                _write = (_write + 1) % HistorySize;
                if (_count < HistorySize) _count++;
            }
        }

        /// <summary>Copies a downscaled person mask (float confidence per pixel) into the person.</summary>
        static unsafe void CopyMask(Mediapipe.Image mask, PosePerson person, Vector4 region)
        {
            try
            {
                if (mask == null) return;
                if (mask.UsesGpu() && !mask.ConvertToCpu()) return;
                int w = mask.Width(), h = mask.Height(), step = mask.Step();
                if (w <= 0 || h <= 0) return;
                int mw = Math.Min(MaskWidth, w), mh = Math.Max(1, (int)Math.Round(mw * (double)h / w));
                var bytes = new byte[mw * mh];
                using (var lck = new Mediapipe.PixelWriteLock(mask))
                {
                    byte* basePtr = (byte*)lck.Pixels();
                    if (basePtr == null) return;
                    for (int y = 0; y < mh; y++)
                    {
                        float* row = (float*)(basePtr + (long)(y * h / mh) * step);
                        for (int x = 0; x < mw; x++)
                        {
                            float c = row[x * w / mw];
                            bytes[y * mw + x] = (byte)(c >= 0.5f ? 255 : 0);
                        }
                    }
                }
                person.Mask = bytes; person.MaskW = mw; person.MaskH = mh; person.MaskRegion = region;
            }
            catch (Exception) { /* no mask for this frame: the colours are read without it */ }
        }

        // The model reports visibility as a probability (0..1). If a build ever returns raw logits, squash them.
        static float Visibility(float? v)
        {
            if (!v.HasValue) return 0f;
            float x = v.Value;
            if (x < 0f || x > 1f) x = 1f / (1f + Mathf.Exp(-x));
            return x;
        }

        /// <summary>
        /// The newest result not seen yet (seq = the last one taken), with the exact picture it was found in. Main thread.
        /// Lets the game read clothes from the very same frame the body points came from, right as each result arrives.
        /// </summary>
        public bool TryTakeNewest(ref int seq, out IReadOnlyList<PosePerson> people, out SourceFrame frame, out float latencyMs)
        {
            people = null; frame = default; latencyMs = -1f;
            lock (_lock)
            {
                int best = -1;
                for (int i = 0; i < _count; i++) if (_history[i].Seq > seq && (best < 0 || _history[i].Seq > _history[best].Seq)) best = i;
                if (best < 0) return false;
                seq = _history[best].Seq;
                if (!_history[best].HasFrame) return false;
                people = _history[best].People;
                frame = _history[best].Frame;
                latencyMs = _history[best].LatencyMs;
                return true;
            }
        }

        /// <summary>When the last frame was accepted (its result will carry this time).</summary>
        public float LastSubmitTime => _lastSubmit;

        /// <summary>The result for one particular frame, or null if it has not arrived yet.</summary>
        public IReadOnlyList<PosePerson> GetExact(float time, float tolerance = 0.012f)
        {
            lock (_lock)
            {
                for (int i = 0; i < _count; i++)
                    if (Mathf.Abs(_history[i].Time - time) <= tolerance) return _history[i].People;
            }
            return null;
        }

        public IReadOnlyList<PosePerson> GetAt(float time)
        {
            lock (_lock)
            {
                int bestIdx = -1;
                float bestDiff = float.MaxValue;
                for (int i = 0; i < _count; i++)
                {
                    float diff = Mathf.Abs(_history[i].Time - time);
                    if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
                }
                if (bestIdx < 0 || bestDiff > MaxStaleSeconds) return _none;
                return _history[bestIdx].People;
            }
        }

        public void Dispose()
        {
            try { _landmarker?.Close(); } catch (Exception) { }
            _landmarker = null;
        }
    }
}
#endif
