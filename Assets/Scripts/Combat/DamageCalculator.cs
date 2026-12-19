using UnityEngine;
using RWS.Pose;

namespace RWS.Combat
{
    /// <summary>
    /// Damage = weapon base damage x zone multiplier x distance falloff.
    /// Starting numbers, expect to tune them in real playtests.
    /// </summary>
    public static class DamageCalculator
    {
        public static float ZoneMultiplier(BodyZone zone)
        {
            switch (zone)
            {
                case BodyZone.Head: return 2.0f;        // headshot: double
                case BodyZone.UpperTorso: return 1.0f;  // chest: the weapon's damage
                case BodyZone.LowerTorso: return 1.0f;  // stomach counts as the body too
                case BodyZone.Arm: return 0.75f;
                case BodyZone.Leg: return 0.5f;         // leg shot: half
                default: return 1f;
            }
        }

        public static bool IsCritical(BodyZone zone) => zone == BodyZone.Head;

        /// <summary>1.0 inside effective range, fading to minFalloff at max range, 0 beyond it.</summary>
        public static float DistanceFalloff(WeaponDefinition w, float distanceM)
        {
            if (distanceM > w.maxRange) return 0f;
            if (distanceM <= w.effectiveRange) return 1f;
            float t = Mathf.InverseLerp(w.effectiveRange, w.maxRange, distanceM);
            return Mathf.Lerp(1f, w.minFalloff, t);
        }

        /// <summary>Raw damage before armor.</summary>
        public static float Compute(WeaponDefinition w, BodyZone zone, float distanceM)
        {
            return w.baseDamage * ZoneMultiplier(zone) * DistanceFalloff(w, distanceM);
        }
    }
}
