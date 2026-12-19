using System.Collections.Generic;
using UnityEngine;
using RWS.Pose;

namespace RWS.Combat
{
    /// <summary>Another player's phone position in the shared frame (null Pos: not heard from recently).</summary>
    public struct PlayerPos
    {
        public string Id;
        public int Number;
        public Vector3? Pos;
    }

    /// <summary>
    /// "Which player is this?" For every other player we know where their phone is in the shared frame (sent over the network).
    /// Each one is projected into the shooter's camera image, exactly like a 3D point on screen, using the camera pose AT THE TIME
    /// OF THE FRAME that was analysed (not the pose now: the phone may have turned since). Camera and location are checked together:
    ///   Check        a detected PHONE must be close to a player's projected spot, with a size that fits that player's distance.
    ///   CheckPerson  for far people, whose phone is too small to detect: the person's BODY must line up with a player's projected
    ///                spot, at a distance that fits how big the person looks.
    /// Anything that fits no player is an NPC.
    /// </summary>
    public static class PhoneMatcher
    {
        const float PhoneLengthM = 0.15f;       // typical phone, long edge
        const float ShoulderWidthM = 0.40f;
        const float SideBase = 0.10f;           // image widths: tolerance for sync heading error and tracking drift
        const float SideDistanceM = 0.6f;       // metres of position error (turned into image widths at that player's distance)
        const float VerticalTol = 0.28f;        // image heights: the phone is in the hands, heights vary a lot
        const float MinSizeRatio = 0.3f, MaxSizeRatio = 3.5f;
        const float MinDistRatio = 0.6f, MaxDistRatio = 1.7f;   // projected distance vs the distance the person's size suggests

        static bool Project(Vector3 camPos, Quaternion camInv, Vector3 target, float tanH, float aspect,
                            out float u, out float v, out float dist, out Vector3 local)
        {
            local = camInv * (target - camPos);   // that player's phone, in my camera's axes
            dist = local.z;
            u = v = 0f;
            if (dist < 0.3f) return false;
            u = 0.5f + 0.5f * local.x / (dist * tanH);
            v = 0.5f - 0.5f * local.y / (dist * tanH) / aspect;   // image y points down
            return true;
        }

        /// <returns>null if the phone belongs to a player (playerId says whom); otherwise the reason, with the numbers behind it.</returns>
        public static string Check(PhoneBox box, SharedFrame frame, bool haveCam, Vector3 camPosWorld, Quaternion camRotWorld,
                                   IReadOnlyList<PlayerPos> others, float horizontalFovDeg, float imageAspect, out string playerId)
        {
            playerId = null;
            if (frame == null || !frame.Synced) return "TAP SYNC FIRST";
            if (!haveCam) return "NO CAMERA POSE";

            Vector3 camPos = frame.ToShared(camPosWorld);
            Quaternion camInv = Quaternion.Inverse(frame.RotToShared(camRotWorld));
            float tanH = Mathf.Tan(horizontalFovDeg * 0.5f * Mathf.Deg2Rad);

            string bestPassId = null;
            float bestPassDx = float.MaxValue;
            string closestNums = null;
            float closestDx = float.MaxValue;
            bool anySignal = false;

            for (int i = 0; others != null && i < others.Count; i++)
            {
                var o = others[i];
                if (!o.Pos.HasValue) continue;
                anySignal = true;

                if (!Project(camPos, camInv, o.Pos.Value, tanH, imageAspect, out float u, out float v, out float dist, out Vector3 local))
                {
                    if (closestNums == null) closestNums = " | P" + o.Number + " is not in front of you (z " + local.z.ToString("0.0") + ")";
                    continue;
                }

                float sideTol = Mathf.Min(SideBase + SideDistanceM / (2f * dist * tanH), 0.4f);
                float dx = Mathf.Abs(box.Center.x - u);
                float dy = Mathf.Abs(box.Center.y - v);

                float expected = PhoneLengthM / (2f * dist * tanH);              // phone length as a fraction of the image width
                float seen = 2f * Mathf.Max(box.Half.x, box.Half.y * imageAspect);
                float ratio = expected > 1e-5f ? seen / expected : 0f;

                bool pass = dx <= sideTol && dy <= VerticalTol && ratio >= MinSizeRatio && ratio <= MaxSizeRatio;
                if (pass && dx < bestPassDx) { bestPassDx = dx; bestPassId = o.Id; }

                if (dx < closestDx)
                {
                    closestDx = dx;
                    closestNums = " | closest P" + o.Number + ": phone at " + box.Center.x.ToString("0.00") + "," + box.Center.y.ToString("0.00")
                                  + "  expected " + u.ToString("0.00") + "," + v.ToString("0.00")
                                  + "  off " + dx.ToString("0.00") + " (max " + sideTol.ToString("0.00") + ")"
                                  + "  size x" + ratio.ToString("0.0") + "  dist " + dist.ToString("0.0") + "m";
                }
            }

            if (bestPassId != null) { playerId = bestPassId; return null; }
            if (!anySignal) return "NO PLAYER SIGNAL";
            return "NPC PHONE" + (closestNums ?? "");
        }

        /// <summary>
        /// Self-calibration: how far to the side is a held phone from where the coordinates say its player is? Returns true only
        /// when exactly ONE player could be that phone (within +-40 degrees of its bearing, 1 to 60 m away), so a stray phone cannot
        /// teach the wrong correction. errDeg > 0: the phone is really further right than the coordinates say.
        /// </summary>
        public static bool Observe(PhoneBox box, SharedFrame frame, Vector3 camPosWorld, Quaternion camRotWorld,
                                   IReadOnlyList<PlayerPos> others, float horizontalFovDeg, float imageAspect, out string playerId, out float errDeg)
        {
            playerId = null; errDeg = 0f;
            if (frame == null || !frame.Synced) return false;

            Vector3 camPos = frame.ToShared(camPosWorld);
            Quaternion camInv = Quaternion.Inverse(frame.RotToShared(camRotWorld));
            float tanH = Mathf.Tan(horizontalFovDeg * 0.5f * Mathf.Deg2Rad);
            float seen = Mathf.Atan((box.Center.x - 0.5f) * 2f * tanH) * Mathf.Rad2Deg;   // where the phone really is, left/right of my aim

            int near = 0;
            for (int i = 0; others != null && i < others.Count; i++)
            {
                var o = others[i];
                if (!o.Pos.HasValue) continue;
                if (!Project(camPos, camInv, o.Pos.Value, tanH, imageAspect, out float u, out float v, out float dist, out Vector3 local)) continue;
                if (dist < 1f || dist > 60f) continue;
                float expected = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                float err = seen - expected;
                if (Mathf.Abs(err) > 40f) continue;
                near++;
                playerId = o.Id; errDeg = err;
            }
            return near == 1;
        }

        /// <summary>The far-range version: no phone is visible, so match the person's body against the players' locations.</summary>
        public static string CheckPerson(PosePerson person, SharedFrame frame, bool haveCam, Vector3 camPosWorld, Quaternion camRotWorld,
                                         IReadOnlyList<PlayerPos> others, float horizontalFovDeg, float imageAspect, out string playerId)
        {
            playerId = null;
            if (frame == null || !frame.Synced) return "TAP SYNC FIRST";
            if (!haveCam) return "NO CAMERA POSE";
            if (person == null || person.Points[Idx.LeftShoulder].Visibility < 0.3f || person.Points[Idx.RightShoulder].Visibility < 0.3f)
                return "NO PHONE";

            Vector2 ls = person.Points[Idx.LeftShoulder].Pos, rs = person.Points[Idx.RightShoulder].Pos;
            float uc = (ls.x + rs.x) * 0.5f;
            float sw = Mathf.Abs(ls.x - rs.x);
            if (sw < 0.004f) return "NO PHONE";

            Vector3 camPos = frame.ToShared(camPosWorld);
            Quaternion camInv = Quaternion.Inverse(frame.RotToShared(camRotWorld));
            float tanH = Mathf.Tan(horizontalFovDeg * 0.5f * Mathf.Deg2Rad);
            float seenDist = ShoulderWidthM / (2f * tanH * sw);     // how far away the person's size says they are

            string bestId = null;
            float bestDx = float.MaxValue;
            string closestNums = null;
            float closestDx = float.MaxValue;
            bool anySignal = false;

            for (int i = 0; others != null && i < others.Count; i++)
            {
                var o = others[i];
                if (!o.Pos.HasValue) continue;
                anySignal = true;
                if (!Project(camPos, camInv, o.Pos.Value, tanH, imageAspect, out float u, out float v, out float dist, out Vector3 local)) continue;

                float tol = sw * 0.8f + 0.03f + SideDistanceM / (2f * dist * tanH);   // body half-width, plus position error
                float dx = Mathf.Abs(uc - u);
                float ratio = dist / seenDist;

                if (dx <= tol && ratio >= MinDistRatio && ratio <= MaxDistRatio && dx < bestDx) { bestDx = dx; bestId = o.Id; }
                if (dx < closestDx)
                {
                    closestDx = dx;
                    closestNums = " | closest P" + o.Number + ": body at " + uc.ToString("0.00") + "  expected " + u.ToString("0.00")
                                  + "  off " + dx.ToString("0.00") + " (max " + tol.ToString("0.00") + ")"
                                  + "  dist " + dist.ToString("0.0") + "m vs seen " + seenDist.ToString("0.0") + "m";
                }
            }

            if (bestId != null) { playerId = bestId; return null; }
            if (!anySignal) return "NO PLAYER SIGNAL";
            return "NPC PERSON" + (closestNums ?? "");
        }
    }
}
