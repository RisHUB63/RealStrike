using System.Collections.Generic;
using UnityEngine;

namespace RWS.Pose
{
    /// <summary>
    /// Fake "person" that strolls left and right across the view. Lets you test shooting, hit zones,
    /// damage and the HUD in the Unity editor or on a phone without real pose detection.
    /// Toggle HideLegs to simulate the target standing behind a table/wall.
    /// </summary>
    public class MockPoseProvider : IPoseProvider
    {
        public float ImageAspect { get; private set; }
        public bool HideLegs;
        public bool HideBody; // simulates full cover: nobody detected

        readonly List<PosePerson> _list = new List<PosePerson>(1);

        public MockPoseProvider(float imageAspect = 9f / 16f)
        {
            ImageAspect = imageAspect;
        }

        public IReadOnlyList<PosePerson> GetAt(float time)
        {
            _list.Clear();
            if (HideBody) return _list;

            float cx = 0.5f + Mathf.Sin(time * 0.6f) * 0.25f; // sways around the crosshair
            float s = 0.16f;                                 // shoulder width, ~ medium distance
            var p = new PosePerson { TrackId = 1 };

            Set(p, Idx.Nose, cx, 0.30f);
            Set(p, Idx.LeftEye, cx - 0.01f, 0.285f);
            Set(p, Idx.RightEye, cx + 0.01f, 0.285f);
            Set(p, Idx.LeftEar, cx - 0.03f, 0.30f);
            Set(p, Idx.RightEar, cx + 0.03f, 0.30f);

            Set(p, Idx.LeftShoulder, cx - s / 2, 0.42f);
            Set(p, Idx.RightShoulder, cx + s / 2, 0.42f);
            Set(p, Idx.LeftElbow, cx - s * 0.7f, 0.56f);
            Set(p, Idx.RightElbow, cx + s * 0.7f, 0.56f);
            Set(p, Idx.LeftWrist, cx - s * 0.7f, 0.70f);
            Set(p, Idx.RightWrist, cx + s * 0.7f, 0.70f);

            Set(p, Idx.LeftHip, cx - s * 0.3f, 0.72f);
            Set(p, Idx.RightHip, cx + s * 0.3f, 0.72f);

            float legVis = HideLegs ? 0.1f : 0.95f;
            Set(p, Idx.LeftKnee, cx - s * 0.3f, 0.90f, legVis);
            Set(p, Idx.RightKnee, cx + s * 0.3f, 0.90f, legVis);
            Set(p, Idx.LeftAnkle, cx - s * 0.3f, 1.05f, legVis);
            Set(p, Idx.RightAnkle, cx + s * 0.3f, 1.05f, legVis);

            if (HideLegs)
            {
                // Table edge hides everything below the chest as well.
                Set(p, Idx.LeftHip, cx - s * 0.3f, 0.72f, 0.1f);
                Set(p, Idx.RightHip, cx + s * 0.3f, 0.72f, 0.1f);
                Set(p, Idx.LeftElbow, cx - s * 0.7f, 0.56f, 0.1f);
                Set(p, Idx.RightElbow, cx + s * 0.7f, 0.56f, 0.1f);
                Set(p, Idx.LeftWrist, cx - s * 0.7f, 0.70f, 0.1f);
                Set(p, Idx.RightWrist, cx + s * 0.7f, 0.70f, 0.1f);
            }

            _list.Add(p);
            return _list;
        }

        static void Set(PosePerson p, int idx, float x, float y, float vis = 0.95f)
        {
            p.Points[idx] = new Landmark(new Vector2(x, y), vis);
        }
    }
}
