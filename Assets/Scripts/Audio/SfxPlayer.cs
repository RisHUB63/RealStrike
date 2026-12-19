using System;
using UnityEngine;

namespace RWS.Audio
{
    /// <summary>
    /// Sound effects generated in code at startup (no audio files needed): gunshot, hit tick, headshot ding,
    /// being hit, empty click, reload, kill and death. Also a short vibration when you are hit.
    /// Replace any clip with a real recording later by assigning it to the matching field.
    /// </summary>
    public class SfxPlayer : MonoBehaviour
    {
        const int Rate = 44100;

        AudioSource _src;
        AudioClip _shot, _hit, _headshot, _hurt, _dry, _reload, _kill, _death, _pickup, _click, _deny, _bolt;

        /// <summary>Master volume 0..1 (from the settings panel).</summary>
        public float Volume { get => _src != null ? _src.volume : 1f; set { if (_src != null) _src.volume = Mathf.Clamp01(value); } }
        /// <summary>Vibrate when you are hit (settings panel).</summary>
        public bool Vibration = true;
        readonly System.Random _rng = new System.Random(7);

        public static SfxPlayer Create()
        {
            var go = new GameObject("RWS_SFX");
            return go.AddComponent<SfxPlayer>().Init();
        }

        SfxPlayer Init()
        {
            _src = gameObject.AddComponent<AudioSource>();
            _src.playOnAwake = false;
            _src.spatialBlend = 0f;

            float lp = 0f;
            _shot = Make("shot", 0.42f, (t, i) =>
            {
                float n = Noise();
                lp += (n - lp) * 0.18f;                                                     // darker noise for the body
                float crack = (n - lp) * Mathf.Exp(-t * 180f) * 1.1f;                       // sharp attack
                float thump = Mathf.Sin(2f * Mathf.PI * (95f - 55f * t) * t) * Mathf.Exp(-t * 22f) * 1.0f;
                float body = lp * Mathf.Exp(-t * 16f) * 2.2f;
                float tail = lp * Mathf.Exp(-t * 6f) * 0.35f;                               // short echo
                return crack + thump + body + tail;
            });

            _hit = Make("hit", 0.09f, (t, i) =>
                Mathf.Sin(2f * Mathf.PI * 1300f * t) * Mathf.Exp(-t * 55f) * 0.7f + Noise() * Mathf.Exp(-t * 80f) * 0.2f);

            _headshot = Make("headshot", 0.45f, (t, i) =>
                (Mathf.Sin(2f * Mathf.PI * 1900f * t) + 0.7f * Mathf.Sin(2f * Mathf.PI * 2850f * t)) * Mathf.Exp(-t * 8f) * 0.45f +
                Noise() * Mathf.Exp(-t * 70f) * 0.25f);

            _hurt = Make("hurt", 0.28f, (t, i) =>
                Mathf.Sin(2f * Mathf.PI * 85f * t) * Mathf.Exp(-t * 14f) * 0.9f + Noise() * Mathf.Exp(-t * 40f) * 0.35f);

            _dry = Make("dry", 0.06f, (t, i) => Noise() * Mathf.Exp(-t * 90f) * 0.6f + Mathf.Sin(2f * Mathf.PI * 700f * t) * Mathf.Exp(-t * 120f) * 0.3f);

            _reload = Make("reload", 0.55f, (t, i) =>
            {
                float click1 = Noise() * Mathf.Exp(-t * 110f);
                float t2 = Mathf.Max(0f, t - 0.32f);
                float click2 = t > 0.32f ? Noise() * Mathf.Exp(-t2 * 90f) + Mathf.Sin(2f * Mathf.PI * 520f * t2) * Mathf.Exp(-t2 * 60f) * 0.5f : 0f;
                return (click1 + click2) * 0.6f;
            });

            _kill = Make("kill", 0.55f, (t, i) =>
            {
                float f = t < 0.15f ? 880f : (t < 0.30f ? 1175f : 1760f);
                return Mathf.Sin(2f * Mathf.PI * f * t) * Mathf.Exp(-(t % 0.15f) * 9f) * 0.5f;
            });

            _pickup = Make("pickup", 0.30f, (t, i) =>
            {
                float f = t < 0.12f ? 660f : 990f;
                return Mathf.Sin(2f * Mathf.PI * f * t) * Mathf.Exp(-(t % 0.12f) * 14f) * 0.5f;
            });

            // sniper bolt: pulled back (click-slide), pushed forward (heavier clack)
            _bolt = Make("bolt", 0.5f, (t, i) =>
            {
                float a = Noise() * Mathf.Exp(-t * 90f) * 0.6f + Mathf.Sin(2f * Mathf.PI * 900f * t) * Mathf.Exp(-t * 70f) * 0.25f;
                float t2 = Mathf.Max(0f, t - 0.26f);
                float b = t > 0.26f ? Noise() * Mathf.Exp(-t2 * 70f) * 0.8f + Mathf.Sin(2f * Mathf.PI * 420f * t2) * Mathf.Exp(-t2 * 45f) * 0.4f : 0f;
                return (a + b) * 0.7f;
            });

            _click = Make("click", 0.035f, (t, i) =>
                Mathf.Sin(2f * Mathf.PI * 2300f * t) * Mathf.Exp(-t * 160f) * 0.45f);

            // shot did not count (not a player / no phone): a short low double buzz, clearly not a gun sound
            _deny = Make("deny", 0.22f, (t, i) =>
            {
                float f = t < 0.1f ? 220f : 165f;
                float env = Mathf.Exp(-(t % 0.11f) * 22f) * (t % 0.11f < 0.09f ? 1f : 0f);
                return (Mathf.Sign(Mathf.Sin(2f * Mathf.PI * f * t)) * 0.18f + Mathf.Sin(2f * Mathf.PI * f * t) * 0.2f) * env;
            });

            _death = Make("death", 0.9f, (t, i) =>
                Mathf.Sin(2f * Mathf.PI * (330f - 260f * t) * t) * Mathf.Exp(-t * 3.5f) * 0.6f);

            return this;
        }

        public void Shot() => Play(_shot, 0.9f);
        public void Hit() => Play(_hit, 0.9f);
        public void Headshot() => Play(_headshot, 1f);
        public void Dry() => Play(_dry, 0.8f);
        public void Reload() => Play(_reload, 0.8f);
        public void Kill() => Play(_kill, 0.9f);
        public void Death() => Play(_death, 1f);
        public void Pickup() => Play(_pickup, 0.9f);
        public void Click() => Play(_click, 0.7f);
        public void Bolt() => Play(_bolt, 0.85f);
        public void Deny() => Play(_deny, 0.8f);

        /// <summary>You were hit: thud plus a short buzz (iPhone vibrates on Handheld.Vibrate).</summary>
        public void Hurt()
        {
            Play(_hurt, 1f);
#if UNITY_IOS || UNITY_ANDROID
            if (Vibration) Handheld.Vibrate();
#endif
        }

        void Play(AudioClip clip, float volume)
        {
            if (_src != null && clip != null) _src.PlayOneShot(clip, volume);
        }

        float Noise() => (float)(_rng.NextDouble() * 2.0 - 1.0);

        AudioClip Make(string name, float seconds, Func<float, int, float> sample)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            for (int i = 0; i < n; i++)
            {
                float v = sample(i / (float)Rate, i);
                data[i] = Mathf.Clamp(v, -1f, 1f);
            }
            var clip = AudioClip.Create("rws_" + name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
