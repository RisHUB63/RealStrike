using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using RWS.CameraIO;

namespace RWS.Pose
{
    /// <summary>One view of a player (front or back): colour make-up of their top and, if seen, their trousers.</summary>
    public class LookView
    {
        public float[] Torso;  // chest: shoulders to mid-torso
        public float[] Belly;  // stomach: mid-torso to hips (null if not seen)
        public float[] Legs;   // null if the legs were not visible
        public float[] Head;   // hair / cap / hood above the shoulders (bare skin left out); null if not seen
    }

    /// <summary>
    /// "Who is this?" by clothing colour. The body points from the pose detector say where the top (shoulders to hips) and the
    /// trousers (hips to knees) are; we read the colours inside and turn them into a small colour histogram.
    ///
    /// The histogram counts hue (12 colour bins, each split into pale and strong) plus 3 grey bins (black, grey, white) for
    /// colourless pixels. Brightness is ignored for coloured pixels, so the same shirt in brighter or dimmer light still matches.
    /// Two histograms are compared with the Bhattacharyya coefficient: 1 = identical colours, 0 = nothing in common.
    /// </summary>
    public static class Appearance
    {
        public const int HueBins = 16;
        public const int Greys = 4;   // black, dark grey, light grey, white
        public const int Bins = HueBins * 2 + Greys;
        const int Grid = 14;   // 14 x 14 sample points per region

        /// <summary>
        /// Same, for a zoomed crop of the camera image: region = where the crop sits in the full image (x, y, w, h, 0..1).
        /// The body points (full-image coordinates) are moved into the crop first.
        /// </summary>
        public static bool TryCompute(PosePerson p, CameraFrame crop, Vector4 region, out LookView view)
        {
            view = null;
            if (p == null || region.z <= 0f || region.w <= 0f) return false;
            var q = new PosePerson { TrackId = p.TrackId, Mask = p.Mask, MaskW = p.MaskW, MaskH = p.MaskH };
            var m = p.MaskRegion;
            q.MaskRegion = new Vector4((m.x - region.x) / region.z, (m.y - region.y) / region.w, m.z / region.z, m.w / region.w);
            for (int i = 0; i < Idx.Count; i++)
            {
                var l = p.Points[i];
                q.Points[i] = new Landmark(new Vector2((l.Pos.x - region.x) / region.z, (l.Pos.y - region.y) / region.w), l.Visibility);
            }
            return TryCompute(q, crop, crop.Height / (float)Mathf.Max(1, crop.Width), out view);
        }

        // colour balance for the frame being read: multiply R, G, B so the frame's average colour becomes neutral grey
        static float _gr = 1f, _gg = 1f, _gb = 1f;

        /// <summary>
        /// "Grey world" colour balance: a scene averages out to grey, so scaling R, G, B to make the frame's average grey removes
        /// most of the difference between two phones' cameras, auto-exposure and indoor/outdoor light. 256 pixel reads, so it is
        /// simply done for every reading (frame buffers are reused, so "same buffer" does not mean "same picture").
        /// </summary>
        static void BalanceFor(CameraFrame f)
        {
            double r = 0, g = 0, b = 0; int n = 0;
            var px = f.Pixels;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int k = (((y * 2 + 1) * f.Height / 32) * f.Width + (x * 2 + 1) * f.Width / 32) * 4;
                    r += px[k]; g += px[k + 1]; b += px[k + 2]; n++;
                }
            if (n == 0) { _gr = _gg = _gb = 1f; return; }
            double grey = (r + g + b) / (3.0 * n);
            _gr = Mathf.Clamp((float)(grey / Mathf.Max(1f, (float)(r / n))), 0.7f, 1.45f);
            _gg = Mathf.Clamp((float)(grey / Mathf.Max(1f, (float)(g / n))), 0.7f, 1.45f);
            _gb = Mathf.Clamp((float)(grey / Mathf.Max(1f, (float)(b / n))), 0.7f, 1.45f);
        }

        /// <summary>Reads the clothing colours of one person in a camera frame. False if the top is not clearly in view.</summary>
        public static bool TryCompute(PosePerson p, CameraFrame f, float imageAspect, out LookView view)
        {
            view = null;
            if (f.Pixels.IsCreated && f.Width > 0) BalanceFor(f);
            if (p == null || !f.Pixels.IsCreated || f.Width <= 0) return false;

            var ls = p.Points[Idx.LeftShoulder]; var rs = p.Points[Idx.RightShoulder];
            if (ls.Visibility < 0.4f || rs.Visibility < 0.4f) return false;
            float sw = Mathf.Abs(ls.Pos.x - rs.Pos.x);
            if (sw < 0.03f) return false;   // too small (far away or side-on): not enough pixels to trust

            var lh = p.Points[Idx.LeftHip]; var rh = p.Points[Idx.RightHip];
            Vector2 lhp = lh.Pos, rhp = rh.Pos;
            if (lh.Visibility < 0.3f || rh.Visibility < 0.3f)
            {
                // hips hidden: a torso is about 1.4 shoulder-widths tall (converted from width units to height units)
                Vector2 down = new Vector2(0f, 1.4f * sw / Mathf.Max(0.1f, imageAspect));
                lhp = ls.Pos + down; rhp = rs.Pos + down;
            }

            // the top in two parts (chest, stomach): a striped or two-tone top is told apart from a plain one
            var torso = new float[Bins];
            if (Sample(f, p, ls.Pos, rs.Pos, lhp, rhp, 0.22f, 0.78f, 0.10f, 0.50f, torso) < 24) return false;
            var belly = new float[Bins];
            if (Sample(f, p, ls.Pos, rs.Pos, lhp, rhp, 0.22f, 0.78f, 0.50f, 0.90f, belly) < 24) belly = null;

            float[] legs = null;
            var lk = p.Points[Idx.LeftKnee]; var rk = p.Points[Idx.RightKnee];
            if (lh.Visibility >= 0.3f && rh.Visibility >= 0.3f && lk.Visibility >= 0.4f && rk.Visibility >= 0.4f)
            {
                legs = new float[Bins];
                if (Sample(f, p, lhp, rhp, lk.Pos, rk.Pos, 0.15f, 0.85f, 0.15f, 0.85f, legs) < 24) legs = null;
            }

            // head: the box above the shoulders. The skin rule drops the face, so what is left is hair, a cap or a hood:
            // it works from the front, the sides and the back, and is not a face "fingerprint"
            float[] head = new float[Bins];
            {
                Vector2 m = (ls.Pos + rs.Pos) * 0.5f;
                float up = sw / Mathf.Max(0.1f, imageAspect);   // one shoulder-width, in picture-height units
                Vector2 tl = new Vector2(m.x - 0.32f * sw, m.y - 1.15f * up), tr = new Vector2(m.x + 0.32f * sw, m.y - 1.15f * up);
                Vector2 bl = new Vector2(m.x - 0.32f * sw, m.y - 0.25f * up), br = new Vector2(m.x + 0.32f * sw, m.y - 0.25f * up);
                if (Sample(f, p, tl, tr, bl, br, 0f, 1f, 0f, 1f, head) < 15) head = null;
            }

            view = new LookView { Torso = torso, Belly = belly, Legs = legs, Head = head };
            return true;
        }

        // scratch space for one region's pixels (main thread only)
        static readonly float[] _r = new float[Grid * Grid], _g = new float[Grid * Grid], _b = new float[Grid * Grid];
        static readonly bool[] _skin = new bool[Grid * Grid];

        /// <summary>
        /// Samples a four-cornered region (top edge a-b, bottom edge c-d) into a normalised histogram, reading only pixels that
        /// belong to the person (their mask) and leaving out bare skin (arms, legs). If almost nothing is left, the mask or the skin
        /// rule is not trusted for this region (a missing mask, or a top that is itself skin-coloured) and everything is used.
        /// </summary>
        static int Sample(CameraFrame f, PosePerson who, Vector2 a, Vector2 b, Vector2 c, Vector2 d, float s0, float s1, float t0, float t1, float[] hist)
        {
            var px = f.Pixels;
            int total = 0, inside = 0;
            // pass 1: the grid points, and which of them the mask says are the person
            for (int pass = 0; pass < 2; pass++)
            {
                bool useMask = pass == 0;
                int n = 0, skin = 0;
                for (int i = 0; i < Grid; i++)
                {
                    float s = Mathf.Lerp(s0, s1, (i + 0.5f) / Grid);
                    Vector2 top = Vector2.Lerp(a, b, s), bottom = Vector2.Lerp(c, d, s);
                    for (int j = 0; j < Grid; j++)
                    {
                        float t = Mathf.Lerp(t0, t1, (j + 0.5f) / Grid);
                        Vector2 q = Vector2.Lerp(top, bottom, t);
                        int x = Mathf.RoundToInt(q.x * (f.Width - 1)), y = Mathf.RoundToInt(q.y * (f.Height - 1));
                        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) continue;
                        if (pass == 0) total++;
                        if (useMask && !who.IsPerson(q)) continue;
                        int k = (y * f.Width + x) * 4;
                        float r = Mathf.Min(1f, px[k] * _gr / 255f), g = Mathf.Min(1f, px[k + 1] * _gg / 255f), bl = Mathf.Min(1f, px[k + 2] * _gb / 255f);
                        _r[n] = r; _g[n] = g; _b[n] = bl;
                        _skin[n] = IsSkin((byte)(r * 255f), (byte)(g * 255f), (byte)(bl * 255f));
                        if (_skin[n]) skin++;
                        n++;
                    }
                }
                if (pass == 0) inside = n;
                // the mask kept too little (it missed this person): read the region without it
                if (pass == 0 && who != null && who.Mask != null && inside < total * 0.3f) continue;

                bool dropSkin = n > 0 && skin < n * 0.5f;   // mostly skin = the clothes are skin-coloured: keep them
                int kept = 0;
                for (int i = 0; i < n; i++)
                {
                    if (dropSkin && _skin[i]) continue;
                    Add(hist, _r[i], _g[i], _b[i]);
                    kept++;
                }
                Normalise(hist);
                return kept;
            }
            return 0;
        }

        /// <summary>A classic RGB skin-tone test (works across light and dark skin in daylight).</summary>
        static bool IsSkin(byte r, byte g, byte b)
        {
            int max = Mathf.Max(r, Mathf.Max(g, b)), min = Mathf.Min(r, Mathf.Min(g, b));
            return r > 95 && g > 40 && b > 20 && max - min > 15 && Mathf.Abs(r - g) > 15 && r > g && r > b;
        }

        static void Add(float[] hist, float r, float g, float b)
        {
            Color.RGBToHSV(new Color(r, g, b), out float h, out float s, out float v);
            int grey = HueBins * 2;
            if (v < 0.16f) { hist[grey] += 1f; return; }                                 // black
            if (s < 0.22f) { hist[grey + (v < 0.42f ? 1 : v < 0.72f ? 2 : 3)] += 1f; return; }   // dark grey / light grey / white

            float hb = h * HueBins;
            int i0 = Mathf.FloorToInt(hb) % HueBins;
            float frac = hb - Mathf.Floor(hb);
            int i1 = (i0 + 1) % HueBins;
            int lvl = s < 0.5f ? 0 : HueBins;                                             // pale or strong
            // split between the two nearest hue bins, so a colour on a bin edge does not flip between bins
            hist[lvl + i0] += 1f - frac;
            hist[lvl + i1] += frac;
        }

        public static void Normalise(float[] hist)
        {
            float sum = 0f;
            for (int i = 0; i < hist.Length; i++) sum += hist[i];
            if (sum <= 0f) return;
            for (int i = 0; i < hist.Length; i++) hist[i] /= sum;
        }

        /// <summary>Bhattacharyya coefficient: 1 = same colours, 0 = nothing in common.</summary>
        public static float Compare(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return 0f;
            float s = 0f;
            for (int i = 0; i < a.Length; i++) s += Mathf.Sqrt(a[i] * b[i]);
            return Mathf.Clamp01(s);
        }

        /// <summary>
        /// How alike one sighting is to one registered view. Chest, stomach and trousers each count when both sides saw them;
        /// the weakest part also pulls the score down, so "same top, different trousers" is not a match.
        /// </summary>
        public static float Compare(LookView seen, LookView registered)
        {
            if (seen == null || registered == null) return 0f;
            float sum = 0f, w = 0f, worst = 1f;
            void Part(float[] a, float[] b, float weight)
            {
                if (a == null || b == null) return;
                float c = Compare(a, b);
                sum += c * weight; w += weight; worst = Mathf.Min(worst, c);
            }
            Part(seen.Torso, registered.Torso, 0.40f);
            Part(seen.Belly, registered.Belly, 0.20f);
            Part(seen.Legs, registered.Legs, 0.25f);
            Part(seen.Head, registered.Head, 0.15f);
            if (w <= 0f) return 0f;
            float mean = sum / w;
            return Mathf.Lerp(mean, worst, 0.35f);
        }

        /// <summary>Best match against all of a player's registered views (front, back).</summary>
        public static float Compare(LookView seen, IReadOnlyList<LookView> registered)
        {
            float best = 0f;
            for (int i = 0; registered != null && i < registered.Count; i++) best = Mathf.Max(best, Compare(seen, registered[i]));
            return best;
        }

        /// <summary>Averages several sightings into one steady view (scan takes a few frames).</summary>
        public static LookView Average(List<LookView> samples)
        {
            if (samples == null || samples.Count == 0) return null;
            var torso = new float[Bins];
            var belly = new float[Bins];
            var legs = new float[Bins];
            var head = new float[Bins];
            int bellyCount = 0, legCount = 0, headCount = 0;
            foreach (var v in samples)
            {
                for (int i = 0; i < Bins; i++) torso[i] += v.Torso[i];
                if (v.Belly != null) { for (int i = 0; i < Bins; i++) belly[i] += v.Belly[i]; bellyCount++; }
                if (v.Legs != null) { for (int i = 0; i < Bins; i++) legs[i] += v.Legs[i]; legCount++; }
                if (v.Head != null) { for (int i = 0; i < Bins; i++) head[i] += v.Head[i]; headCount++; }
            }
            Normalise(torso);
            if (bellyCount * 2 >= samples.Count) Normalise(belly); else belly = null;
            if (legCount * 2 >= samples.Count) Normalise(legs); else legs = null;   // seen in at least half the frames
            if (headCount * 2 >= samples.Count) Normalise(head); else head = null;
            return new LookView { Torso = torso, Belly = belly, Legs = legs, Head = head };
        }
    }
}
