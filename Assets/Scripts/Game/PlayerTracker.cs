using System;
using System.Collections.Generic;
using UnityEngine;
using RWS.Pose;

namespace RWS.Game
{
    /// <summary>
    /// Who is who, worked out continuously and ready before anyone fires.
    ///
    /// Every body-detector result (about 15 a second) is matched to the people seen a moment ago by where their shoulders
    /// are, so each person on screen keeps a "track". For each track, the clothes are read from the very frame the body
    /// was found in and compared with every scanned player; the scores are averaged over the last frames, so one blurry or
    /// shadowy frame cannot decide (or spoil) an identification. A shot then only looks up the answer: no extra latency.
    /// </summary>
    public sealed class PlayerTracker
    {
        public sealed class Track
        {
            public int Id;
            public PosePerson Person;          // the latest detection of this person
            public Vector2 Center;             // middle of the shoulders (image 0..1)
            public float LastSeen;
            public int Frames;                 // how many readings went into the scores
            public readonly Dictionary<string, float> Score = new Dictionary<string, float>();
            public LookView LastLook;
            public bool SeenNow;               // found in the latest result
            public string AssignedId;          // the player this person is, when names are shared out (null = nobody)
            public float AssignedScore;
            public float AssignedMargin;       // lead over the best alternative that is still free

            /// <summary>Best and second-best averaged scores.</summary>
            public void Best(out string id, out float best, out float second)
            {
                id = null; best = 0f; second = 0f;
                foreach (var kv in Score)
                {
                    if (kv.Value > best) { second = best; best = kv.Value; id = kv.Key; }
                    else if (kv.Value > second) second = kv.Value;
                }
            }
        }

        const float MatchDistance = 0.15f;   // upper limit for following a person from one result to the next
        const float FollowScale = 0.7f;      // ...and at most this many shoulder-widths (people side by side are ~1 apart)
        const float ForgetAfter = 0.7f;      // seconds unseen before a track is dropped
        const float Smoothing = 0.35f;       // weight of the newest reading in the running average

        readonly List<Track> _tracks = new List<Track>();
        readonly List<Track> _used = new List<Track>();
        int _nextId = 1;

        public IReadOnlyList<Track> Tracks => _tracks;

        public void Clear() { _tracks.Clear(); }

        /// <summary>
        /// Feeds one detector result. look(person) reads clothes from the exact frame; score(look, into) fills one score per
        /// scanned player (0..1).
        /// </summary>
        public void Update(float now, IReadOnlyList<PosePerson> people, Func<PosePerson, LookView> look, Action<LookView, Dictionary<string, float>> score)
        {
            _used.Clear();
            foreach (var tr in _tracks) tr.SeenNow = false;
            if (people != null)
            {
                // nearest pairs first over everyone at once, so two people standing side by side cannot swap names:
                // each person is followed only to a track within ~0.7 shoulder-widths of where they were
                var pairs = new List<(float d, int p, Track t)>();
                var centers = new Vector2[people.Count];
                var limit = new float[people.Count];
                var ok = new bool[people.Count];
                for (int i = 0; i < people.Count; i++)
                {
                    ok[i] = Shoulders(people[i], out centers[i], out float sw);
                    if (!ok[i]) continue;
                    limit[i] = Mathf.Min(MatchDistance, Mathf.Max(0.03f, FollowScale * sw));
                    foreach (var tr in _tracks)
                    {
                        float d = Vector2.Distance(tr.Center, centers[i]);
                        if (d < limit[i]) pairs.Add((d, i, tr));
                    }
                }
                pairs.Sort((x, y) => x.d.CompareTo(y.d));
                var taken = new bool[people.Count];
                var match = new Track[people.Count];
                foreach (var (d, i, tr) in pairs)
                {
                    if (taken[i] || _used.Contains(tr)) continue;
                    taken[i] = true; match[i] = tr; _used.Add(tr);
                }

                var fresh = new Dictionary<string, float>();
                for (int i = 0; i < people.Count; i++)
                {
                    if (!ok[i]) continue;
                    var t = match[i];
                    if (t == null) { t = new Track { Id = _nextId++ }; _tracks.Add(t); _used.Add(t); }
                    var p = people[i];
                    t.Person = p; t.Center = centers[i]; t.LastSeen = now; t.SeenNow = true;

                    var v = look(p);
                    if (v == null) continue;
                    t.LastLook = v;
                    fresh.Clear();
                    score(v, fresh);
                    float k = t.Frames == 0 ? 1f : Smoothing;
                    foreach (var kv in fresh)
                        t.Score[kv.Key] = t.Score.TryGetValue(kv.Key, out float old) ? Mathf.Lerp(old, kv.Value, k) : kv.Value;
                    t.Frames++;
                }
            }
            _tracks.RemoveAll(tr => now - tr.LastSeen > ForgetAfter);
        }

        /// <summary>
        /// Shares the names out: each player can be only ONE of the people in view. Picks the combination with the highest
        /// total score (people in view x players is tiny, so every combination is tried). A person whose best match is a
        /// player that clearly fits someone else better gets nobody, instead of a second copy of that name.
        /// allowed(id) says which players can be in play (alive, scanned).
        /// </summary>
        public void AssignNames(Func<string, bool> allowed, float minScore)
        {
            var live = new List<Track>();
            foreach (var t in _tracks) { t.AssignedId = null; t.AssignedScore = 0f; t.AssignedMargin = 0f; if (t.SeenNow && t.Frames > 0) live.Add(t); }
            if (live.Count == 0) return;
            var ids = new List<string>();
            foreach (var t in live) foreach (var kv in t.Score) if (!ids.Contains(kv.Key) && allowed(kv.Key)) ids.Add(kv.Key);
            if (ids.Count == 0) return;

            var best = new int[live.Count];
            var cur = new int[live.Count];
            float bestSum = -1f;
            var usedId = new bool[ids.Count];
            void Search(int ti, float sum)
            {
                if (ti == live.Count) { if (sum > bestSum) { bestSum = sum; Array.Copy(cur, best, cur.Length); } return; }
                cur[ti] = -1; Search(ti + 1, sum);   // this person is nobody
                for (int k = 0; k < ids.Count; k++)
                {
                    if (usedId[k] || !live[ti].Score.TryGetValue(ids[k], out float sc) || sc < minScore) continue;
                    usedId[k] = true; cur[ti] = k; Search(ti + 1, sum + sc); usedId[k] = false;
                }
            }
            Search(0, 0f);

            for (int ti = 0; ti < live.Count; ti++)
            {
                if (best[ti] < 0) continue;
                var t = live[ti];
                string id = ids[best[ti]];
                t.AssignedId = id;
                t.AssignedScore = t.Score[id];
                // lead over the best other player who is NOT taken by someone else
                float alt = 0f;
                foreach (var kv in t.Score)
                {
                    if (kv.Key == id || !allowed(kv.Key)) continue;
                    bool takenElsewhere = false;
                    for (int o = 0; o < live.Count; o++) if (o != ti && best[o] >= 0 && ids[best[o]] == kv.Key) takenElsewhere = true;
                    if (!takenElsewhere) alt = Mathf.Max(alt, kv.Value);
                }
                t.AssignedMargin = t.AssignedScore - alt;
            }
        }

        /// <summary>The track for a detected person: the same detection, or the nearest one in the last result.</summary>
        public Track Find(PosePerson p)
        {
            if (p == null) return null;
            foreach (var t in _tracks) if (ReferenceEquals(t.Person, p)) return t;
            if (!Shoulders(p, out Vector2 c, out float sw)) return null;
            Track best = null; float bestD = Mathf.Min(MatchDistance, Mathf.Max(0.03f, FollowScale * sw));
            foreach (var t in _tracks)
            {
                float d = Vector2.Distance(t.Center, c);
                if (d < bestD) { bestD = d; best = t; }
            }
            return best;
        }

        static bool Shoulders(PosePerson p, out Vector2 c, out float width)
        {
            c = default; width = 0f;
            if (p == null) return false;
            var ls = p.Points[Idx.LeftShoulder]; var rs = p.Points[Idx.RightShoulder];
            if (ls.Visibility < 0.3f || rs.Visibility < 0.3f) return false;
            c = (ls.Pos + rs.Pos) * 0.5f;
            width = Vector2.Distance(ls.Pos, rs.Pos);
            return true;
        }
    }
}
