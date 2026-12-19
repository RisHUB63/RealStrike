using System.Collections.Generic;
using UnityEngine;

namespace RWS.Pose
{
    public struct ZoneHit
    {
        public bool Hit;
        public BodyZone Zone;
        public float DistanceM;
        public PosePerson Person;   // who was hit
    }

    /// <summary>
    /// Decides which body zone (if any) the crosshair is on.
    ///
    /// Rules:
    ///  - A zone only exists if its landmarks are visible (visibility >= MinVis). Legs behind a table
    ///    or wall are simply not there, so they can't be hit. Cover works with no line-of-sight code.
    ///  - Priority when zones overlap: Head > Torso > Arm/Leg.
    ///  - All geometry is done in aspect-corrected space (y scaled by image height/width) so circles stay circles.
    ///  - "assist" widens every zone slightly (fraction of shoulder width) because aiming with a phone is shaky.
    /// </summary>
    public static class PoseHitTester
    {
        public const float MinVis = 0.5f;
        const float RealShoulderWidthM = 0.40f; // used to estimate distance from apparent size

        public static ZoneHit Test(IReadOnlyList<PosePerson> people, Vector2 aim, float aspect,
                                   float horizontalFovDeg = 65f, float assist = 0.2f)
        {
            ZoneHit best = default;
            if (people == null) return best;

            // 1. someone EXACTLY under the crosshair (no aim assist). If two overlap, the nearer one is in front: that one.
            float bestDist = float.MaxValue;
            for (int i = 0; i < people.Count; i++)
            {
                ZoneHit h = TestPerson(people[i], aim, aspect, horizontalFovDeg, 0f);
                h.Person = people[i];
                if (h.Hit && h.DistanceM < bestDist) { best = h; bestDist = h.DistanceM; }
            }
            if (best.Hit || assist <= 0f) return best;

            // 2. nobody exactly: aim assist may help, but only toward the person nearest the crosshair ON SCREEN
            //    (people side by side are at the same distance; "nearest to the camera" would pick the wrong neighbour)
            float bestOff = float.MaxValue;
            Vector2 a = new Vector2(aim.x, aim.y * aspect);
            for (int i = 0; i < people.Count; i++)
            {
                ZoneHit h = TestPerson(people[i], aim, aspect, horizontalFovDeg, assist);
                if (!h.Hit) continue;
                h.Person = people[i];
                float off = OffsetFromBody(people[i], a, aspect);
                if (off < bestOff) { best = h; bestOff = off; }
            }
            return best;
        }

        /// <summary>How far the aim point is from a person's body line (head to hips), in image units.</summary>
        static float OffsetFromBody(PosePerson p, Vector2 a, float aspect)
        {
            Vector2 P(int i) => new Vector2(p.Points[i].Pos.x, p.Points[i].Pos.y * aspect);
            bool V(int i) => p.Points[i].Visibility >= MinVis;
            Vector2 top = V(Idx.Nose) ? P(Idx.Nose) : (P(Idx.LeftShoulder) + P(Idx.RightShoulder)) * 0.5f;
            Vector2 bottom = V(Idx.LeftHip) && V(Idx.RightHip) ? (P(Idx.LeftHip) + P(Idx.RightHip)) * 0.5f : (P(Idx.LeftShoulder) + P(Idx.RightShoulder)) * 0.5f;
            Vector2 ab = bottom - top;
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(a - top, ab) / ab.sqrMagnitude) : 0f;
            return Vector2.Distance(a, top + ab * t);
        }

        public static ZoneHit TestPerson(PosePerson p, Vector2 aim, float aspect, float horizontalFovDeg, float assist)
        {
            ZoneHit miss = default;
            Vector2 a = new Vector2(aim.x, aim.y * aspect);

            Vector2 P(int i) => new Vector2(p.Points[i].Pos.x, p.Points[i].Pos.y * aspect);
            bool V(int i) => p.Points[i].Visibility >= MinVis;

            // --- body scale: shoulder width, or estimated from ears if shoulders are hidden (peeking over cover)
            bool shoulders = V(Idx.LeftShoulder) && V(Idx.RightShoulder);
            float scale;
            if (shoulders) scale = Vector2.Distance(P(Idx.LeftShoulder), P(Idx.RightShoulder));
            else if (V(Idx.LeftEar) && V(Idx.RightEar)) scale = Vector2.Distance(P(Idx.LeftEar), P(Idx.RightEar)) * 2.7f;
            else return miss;
            if (scale < 0.005f) return miss;

            float margin = assist * scale;
            float distance = RealShoulderWidthM / (2f * Mathf.Tan(horizontalFovDeg * 0.5f * Mathf.Deg2Rad) * scale);

            ZoneHit Make(BodyZone z) => new ZoneHit { Hit = true, Zone = z, DistanceM = distance };

            // --- HEAD
            Vector2 headSum = Vector2.zero;
            int headCount = 0;
            int[] headIdx = { Idx.Nose, Idx.LeftEye, Idx.RightEye, Idx.LeftEar, Idx.RightEar };
            for (int i = 0; i < headIdx.Length; i++)
            {
                if (!V(headIdx[i])) continue;
                headSum += P(headIdx[i]);
                headCount++;
            }
            if (headCount > 0)
            {
                Vector2 center = headSum / headCount;
                if (Vector2.Distance(a, center) <= scale * 0.3f + margin) return Make(BodyZone.Head);
            }

            // --- TORSO
            if (shoulders)
            {
                Vector2 ls = P(Idx.LeftShoulder), rs = P(Idx.RightShoulder);
                bool hips = V(Idx.LeftHip) && V(Idx.RightHip);
                Vector2 lh, rh;
                if (hips)
                {
                    lh = P(Idx.LeftHip);
                    rh = P(Idx.RightHip);
                }
                else
                {
                    // Hips hidden (behind a table/wall): only a short upper-chest area exists.
                    Vector2 down = new Vector2(-(rs - ls).y, (rs - ls).x);
                    if (down.y < 0f) down = -down;
                    down = down.normalized * scale * 0.8f;
                    lh = ls + down;
                    rh = rs + down;
                }

                if (DistToQuad(a, ls, rs, rh, lh) <= margin)
                {
                    Vector2 sm = (ls + rs) * 0.5f, hm = (lh + rh) * 0.5f;
                    Vector2 axis = hm - sm;
                    float t = axis.sqrMagnitude > 1e-8f ? Vector2.Dot(a - sm, axis) / axis.sqrMagnitude : 0f;
                    return Make(hips && t > 0.5f ? BodyZone.LowerTorso : BodyZone.UpperTorso);
                }
            }

            // --- LIMBS (thin capsules between joints; both joints must be visible)
            float thick = scale * 0.12f + margin * 0.5f;
            if (LimbHit(a, thick, V, P, Idx.LeftShoulder, Idx.LeftElbow) ||
                LimbHit(a, thick, V, P, Idx.LeftElbow, Idx.LeftWrist) ||
                LimbHit(a, thick, V, P, Idx.RightShoulder, Idx.RightElbow) ||
                LimbHit(a, thick, V, P, Idx.RightElbow, Idx.RightWrist))
                return Make(BodyZone.Arm);

            if (LimbHit(a, thick, V, P, Idx.LeftHip, Idx.LeftKnee) ||
                LimbHit(a, thick, V, P, Idx.LeftKnee, Idx.LeftAnkle) ||
                LimbHit(a, thick, V, P, Idx.RightHip, Idx.RightKnee) ||
                LimbHit(a, thick, V, P, Idx.RightKnee, Idx.RightAnkle))
                return Make(BodyZone.Leg);

            return miss;
        }

        static bool LimbHit(Vector2 a, float thickness, System.Func<int, bool> v, System.Func<int, Vector2> pos, int i, int j)
        {
            if (!v(i) || !v(j)) return false;
            return DistToSegment(a, pos(i), pos(j)) <= thickness;
        }

        static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float len2 = ab.sqrMagnitude;
            if (len2 < 1e-10f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>0 if p is inside the convex quad (any winding), else distance to its nearest edge.</summary>
        static float DistToQuad(Vector2 p, Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3)
        {
            Vector2[] q = { q0, q1, q2, q3 };
            bool pos = false, neg = false;
            float best = float.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 a = q[i], b = q[(i + 1) % 4];
                Vector2 e = b - a, d = p - a;
                float cross = e.x * d.y - e.y * d.x;
                if (cross > 0f) pos = true;
                else if (cross < 0f) neg = true;
                best = Mathf.Min(best, DistToSegment(p, a, b));
            }
            return (pos && neg) ? best : 0f;
        }
    }
}
