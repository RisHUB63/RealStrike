using System.Collections.Generic;
using UnityEngine;

namespace RWS.Pose
{
    /// <summary>A phone seen in the camera view. Center and half-size are normalized image space (0..1, y down).</summary>
    public struct PhoneBox
    {
        public Vector2 Center;
        public Vector2 Half;
        public float Score;
        public float Age;   // seconds between this sighting and the shot (0 = same frame)
    }

    /// <summary>Anything that can tell us where phones are in the camera view (a real detector on device).</summary>
    public interface IPhoneProvider
    {
        /// <summary>Phones seen in the frame closest to the given time (empty if none, or the data is stale).</summary>
        IReadOnlyList<PhoneBox> GetAt(float time);
    }

    /// <summary>
    /// "Is this person holding a phone?" A person counts as holding one when a detected phone is close to their hands.
    /// Distances are measured in aspect-corrected space and in units of the person's shoulder width, so it works at any range.
    /// </summary>
    public static class PhoneHolderCheck
    {
        const float MinVis = 0.3f;        // hands holding a phone are often partly hidden by it
        const float HandReach = 0.7f;     // phone box edge to hand, in shoulder widths
        const float AgeSlack = 0.8f;      // extra reach per second of sighting age, in shoulder widths (people and phones move)
        const float ArmReach = 1.6f;      // fallback when no hand is visible: phone centre to elbow / shoulder middle

        /// <summary>
        /// Like Holds, but with several people in view the phone must be nearer to THIS person's hands than to anyone else's:
        /// a phone held between two people standing side by side belongs to whoever is really holding it.
        /// </summary>
        public static bool HoldsOwn(IReadOnlyList<PosePerson> people, PosePerson p, IReadOnlyList<PhoneBox> phones, float aspect, out PhoneBox holding)
        {
            if (!Holds(p, phones, aspect, out holding)) return false;
            if (people == null || people.Count < 2) return true;
            float mine = HandDistance(p, holding, aspect);
            for (int i = 0; i < people.Count; i++)
            {
                var o = people[i];
                if (ReferenceEquals(o, p)) continue;
                if (HandDistance(o, holding, aspect) < mine * 0.85f) return false;   // clearly someone else's hand
            }
            return true;
        }

        /// <summary>Distance from a person's nearest visible hand point to a phone box (image units; large if no hand).</summary>
        static float HandDistance(PosePerson p, PhoneBox ph, float aspect)
        {
            if (p == null) return float.MaxValue;
            Vector2 c = new Vector2(ph.Center.x, ph.Center.y * aspect);
            Vector2 half = new Vector2(ph.Half.x, ph.Half.y * aspect);
            float best = float.MaxValue;
            int[] hands = { 15, 16, 17, 18, 19, 20, 21, 22 };
            foreach (int h in hands)
            {
                if (p.Points[h].Visibility < MinVis) continue;
                best = Mathf.Min(best, DistToBox(new Vector2(p.Points[h].Pos.x, p.Points[h].Pos.y * aspect), c, half));
            }
            return best;
        }

        public static bool Holds(PosePerson p, IReadOnlyList<PhoneBox> phones, float aspect, out PhoneBox holding)
        {
            holding = default;
            if (p == null || phones == null || phones.Count == 0) return false;

            Vector2 P(int i) => new Vector2(p.Points[i].Pos.x, p.Points[i].Pos.y * aspect);
            bool V(int i) => p.Points[i].Visibility >= MinVis;

            float scale;
            if (V(Idx.LeftShoulder) && V(Idx.RightShoulder)) scale = Vector2.Distance(P(Idx.LeftShoulder), P(Idx.RightShoulder));
            else if (V(Idx.LeftEar) && V(Idx.RightEar)) scale = Vector2.Distance(P(Idx.LeftEar), P(Idx.RightEar)) * 2.7f;
            else return false;
            if (scale < 0.005f) return false;

            // MediaPipe pose: 15/16 wrists, 17/18 pinkies, 19/20 index fingers, 21/22 thumbs
            int[] hands = { 15, 16, 17, 18, 19, 20, 21, 22 };
            int[] arms = { Idx.LeftElbow, Idx.RightElbow };

            for (int k = 0; k < phones.Count; k++)
            {
                var ph = phones[k];
                Vector2 c = new Vector2(ph.Center.x, ph.Center.y * aspect);
                Vector2 half = new Vector2(ph.Half.x, ph.Half.y * aspect);

                float slack = AgeSlack * ph.Age;
                bool anyHand = false;
                for (int i = 0; i < hands.Length; i++)
                {
                    int h = hands[i];
                    if (!V(h)) continue;
                    anyHand = true;
                    if (DistToBox(P(h), c, half) <= (HandReach + slack) * scale) { holding = ph; return true; }
                }
                if (anyHand) continue;

                // no hand visible (covered by the phone or out of frame): accept a phone near the elbows or upper chest
                for (int i = 0; i < arms.Length; i++)
                    if (V(arms[i]) && Vector2.Distance(P(arms[i]), c) <= (ArmReach + slack) * scale) { holding = ph; return true; }
                if (V(Idx.LeftShoulder) && V(Idx.RightShoulder) &&
                    Vector2.Distance((P(Idx.LeftShoulder) + P(Idx.RightShoulder)) * 0.5f, c) <= (ArmReach + slack) * scale) { holding = ph; return true; }
            }
            return false;
        }

        static float DistToBox(Vector2 p, Vector2 c, Vector2 half)
        {
            float dx = Mathf.Max(Mathf.Abs(p.x - c.x) - half.x, 0f);
            float dy = Mathf.Max(Mathf.Abs(p.y - c.y) - half.y, 0f);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
