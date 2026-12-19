using System.Collections.Generic;
using UnityEngine;

namespace RWS.Combat
{
    [CreateAssetMenu(menuName = "RWS/Weapon")]
    public class WeaponDefinition : ScriptableObject
    {
        public int id;
        public string displayName = "Rifle";
        public float baseDamage = 25f;       // torso damage at effective range
        public float fireInterval = 0.14f;   // seconds between shots (tapping or holding both cap here)
        public float reloadTime = 1.5f;      // seconds to reload
        public int magSize = 30;
        public int startReserve = 90;
        public float effectiveRange = 25f;   // metres of full damage
        public float maxRange = 60f;         // beyond this a shot can't hit
        [Range(0f, 1f)] public float minFalloff = 0.5f; // damage multiplier at maxRange
        public string tagline = "";          // one line under the name in the loadout screen
        public string kind = "RIFLE";        // HANDGUN, ASSAULT RIFLE, SHOTGUN, SNIPER (shown in the loadout)
        public float scopeMax = 1.25f;       // AIM zoom: the most it can zoom (1.25 = iron sights only)
        public bool scopeAdjustable;         // true: a slider sets the zoom from 1x up to scopeMax

        /// <summary>Every gun fires this many times faster than the intervals in the table below (1.5 = a third less time between shots).</summary>
        public const float FireRateBoost = 1.5f;

        public static WeaponDefinition Make(int id, string name, float dmg, float interval, int mag, int reserve,
                                            float effRange, float maxRange, float minFalloff, float reload = 1.5f)
        {
            var w = CreateInstance<WeaponDefinition>();
            w.id = id; w.displayName = name; w.baseDamage = dmg; w.fireInterval = interval / FireRateBoost;
            w.magSize = mag; w.startReserve = reserve; w.effectiveRange = effRange;
            w.maxRange = maxRange; w.minFalloff = minFalloff; w.reloadTime = reload;
            return w;
        }

        public WeaponDefinition WithTag(string text) { tagline = text; return this; }

        public WeaponDefinition WithScope(string kindName, float max, bool adjustable)
        {
            kind = kindName; scopeMax = max; scopeAdjustable = adjustable;
            return this;
        }

        /// <summary>One line for the loadout screen, e.g. "80 dmg   30 rounds   scope up to 3x".</summary>
        public string Summary()
        {
            string scope = scopeAdjustable ? "   scope up to " + scopeMax.ToString("0.#") + "x"
                         : scopeMax > 1.3f ? "   " + scopeMax.ToString("0.#") + "x scope" : "";
            return baseDamage.ToString("0") + " dmg   " + magSize + " rounds" + scope;
        }
    }

    /// <summary>
    /// The arsenal. Damage is per bullet to the chest: a headshot does double, a leg shot half. No damage drop-off with
    /// distance: a weapon does its full damage anywhere inside its range. IDs are sent over the network, so every phone
    /// must have the same list.
    /// </summary>
    public static class WeaponRegistry
    {
        static readonly Dictionary<int, WeaponDefinition> _byId = new Dictionary<int, WeaponDefinition>();
        public const int Count = 7;

        public static WeaponDefinition Rifle => Get(2);
        public static WeaponDefinition Pistol => Get(0);

        public static WeaponDefinition Get(int id)
        {
            if (_byId.Count == 0)
            {
                // interval = time between shots; for the snipers it is the bolt being worked after each shot (1.5 s).
        // reload = time to change the whole magazine.
        //                                    id  name           dmg   interval mag reserve eff   max  falloff reload
                _byId[0] = WeaponDefinition.Make(0, "Viper P12",    20f, 0.25f, 12, 0, 40f,  40f, 1f, 3f).WithTag("Light, quick sidearm").WithScope("HANDGUN", 1.25f, false);
                _byId[1] = WeaponDefinition.Make(1, "Hornet P15",   20f, 0.22f, 15, 0, 40f,  40f, 1f, 4f).WithTag("High-capacity sidearm").WithScope("HANDGUN", 1.25f, false);
                _byId[2] = WeaponDefinition.Make(2, "Falcon AR30",  80f, 0.15f, 30, 0, 80f,  80f, 1f, 5f).WithTag("Balanced automatic, adjustable zoom scope").WithScope("ASSAULT RIFLE", 3f, true);
                _byId[3] = WeaponDefinition.Make(3, "Titan AR40",   80f, 0.13f, 40, 0, 80f,  80f, 1f, 5f).WithTag("Heavy automatic, big magazine").WithScope("ASSAULT RIFLE", 1.5f, false);
                _byId[4] = WeaponDefinition.Make(4, "Breaker SG12", 75f, 0.9f,  12, 0, 25f,  25f, 1f, 6f).WithTag("Close-range pump shotgun").WithScope("SHOTGUN", 1.25f, false);
                _byId[5] = WeaponDefinition.Make(5, "Reaper SR8",  150f, 1.5f,   8, 0, 150f, 150f, 1f, 6f).WithTag("Bolt-action sniper, 6× zoom").WithScope("SNIPER", 6f, true);
                _byId[6] = WeaponDefinition.Make(6, "Ghost SR10",  100f, 1.5f,  10, 0, 150f, 150f, 1f, 6f).WithTag("Fast bolt-action sniper, 5× zoom").WithScope("SNIPER", 5f, true);
            }
            return _byId.TryGetValue(id, out var w) ? w : _byId[2];
        }
    }
}
