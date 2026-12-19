using System.Collections.Generic;
using UnityEngine;

namespace RWS.Pose
{
    public enum BodyZone
    {
        Head = 0,
        UpperTorso = 1,
        LowerTorso = 2,
        Arm = 3,
        Leg = 4
    }

    /// <summary>One body landmark. Pos is normalized image space (0..1, y down).</summary>
    public struct Landmark
    {
        public Vector2 Pos;
        public float Visibility; // 0..1, how sure the model is that this point is visible (not hidden by cover)

        public Landmark(Vector2 pos, float visibility)
        {
            Pos = pos;
            Visibility = visibility;
        }
    }

    /// <summary>MediaPipe Pose landmark indices (33-point model).</summary>
    public static class Idx
    {
        public const int Nose = 0;
        public const int LeftEye = 2;
        public const int RightEye = 5;
        public const int LeftEar = 7;
        public const int RightEar = 8;
        public const int LeftShoulder = 11;
        public const int RightShoulder = 12;
        public const int LeftElbow = 13;
        public const int RightElbow = 14;
        public const int LeftWrist = 15;
        public const int RightWrist = 16;
        public const int LeftHip = 23;
        public const int RightHip = 24;
        public const int LeftKnee = 25;
        public const int RightKnee = 26;
        public const int LeftAnkle = 27;
        public const int RightAnkle = 28;
        public const int Count = 33;
    }

    public class PosePerson
    {
        public Landmark[] Points = new Landmark[Idx.Count];
        public int TrackId;

        // which pixels are this person (from the body detector), small copy: 1 = person, 0 = background.
        // MaskRegion = where the mask sits in the image's 0..1 coordinates (the whole frame, or a zoomed crop of it).
        public byte[] Mask;
        public int MaskW, MaskH;
        public Vector4 MaskRegion = new Vector4(0f, 0f, 1f, 1f);

        /// <summary>Is the point (image 0..1 coordinates) part of this person? True when there is no mask.</summary>
        public bool IsPerson(Vector2 p)
        {
            if (Mask == null || MaskW <= 0 || MaskRegion.z <= 0f || MaskRegion.w <= 0f) return true;
            float u = (p.x - MaskRegion.x) / MaskRegion.z, v = (p.y - MaskRegion.y) / MaskRegion.w;
            if (u < 0f || v < 0f || u >= 1f || v >= 1f) return false;
            int x = (int)(u * MaskW), y = (int)(v * MaskH);
            return Mask[y * MaskW + x] >= 128;
        }
    }

    /// <summary>
    /// Anything that can tell us where people are in the camera view.
    /// Real device: MediaPipePoseProvider. Editor/solo testing: MockPoseProvider.
    /// </summary>
    public interface IPoseProvider
    {
        /// <summary>Image height / width (e.g. 0.5625 for a 16:9 landscape image).</summary>
        float ImageAspect { get; }

        /// <summary>
        /// People detected at (or nearest before) a time on the Time.realtimeSinceStartup clock.
        /// Used to compensate detection latency: a shot is judged on the frame the player saw when tapping.
        /// </summary>
        IReadOnlyList<PosePerson> GetAt(float time);
    }
}
