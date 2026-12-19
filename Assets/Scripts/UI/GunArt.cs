using System.Collections.Generic;
using UnityEngine;

namespace RWS.UI
{
    /// <summary>Gun pictures (Resources/Guns/gun_ID.png, pointing right, transparent background), loaded once and cached.</summary>
    public static class GunArt
    {
        static readonly Dictionary<int, Sprite> _cache = new Dictionary<int, Sprite>();

        public static Sprite Get(int weaponId)
        {
            if (_cache.TryGetValue(weaponId, out var s)) return s;
            var tex = Resources.Load<Texture2D>("Guns/gun_" + weaponId);
            s = tex != null ? Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f) : null;
            _cache[weaponId] = s;
            return s;
        }
    }
}
