using System.Collections.Generic;
using UnityEngine;
using RWS.Net;
using RWS.Pose;

namespace RWS.Combat
{
    /// <summary>
    /// Runs on the VICTIM's phone. The shooter only claims a hit; the victim decides.
    /// Catches impossible claims (dead target, out of range, firing faster than the weapon allows).
    /// It can't prove the shooter really had the crosshair on you; that needs an opponent marker (see README, next steps).
    /// </summary>
    public class HitValidator
    {
        readonly Dictionary<string, float> _lastClaimTime = new Dictionary<string, float>();
        const float RateTolerance = 0.6f;   // allow network jitter: claims may be this fraction of fireInterval apart
        const float RangeTolerance = 1.15f; // distance is estimated, so allow some error

        public HitResult Process(HitClaim c, PlayerState victim)
        {
            var result = new HitResult
            {
                shooterId = c.shooterId,
                targetId = c.targetId,
                zone = c.zone,
                targetHealth = victim.Health,
                targetArmor = victim.Armor
            };

            var weapon = WeaponRegistry.Get(c.weaponId);
            float now = Time.realtimeSinceStartup;

            bool ok = victim.IsAlive
                      && c.zone >= 0 && c.zone <= (int)BodyZone.Leg
                      && c.distance >= 0f && c.distance <= weapon.maxRange * RangeTolerance;

            if (ok && _lastClaimTime.TryGetValue(c.shooterId, out float last))
                ok = (now - last) >= weapon.fireInterval * RateTolerance;

            if (!ok)
            {
                result.accepted = false;
                return result;
            }

            _lastClaimTime[c.shooterId] = now;

            var zone = (BodyZone)c.zone;
            float raw = DamageCalculator.Compute(weapon, zone, Mathf.Min(c.distance, weapon.maxRange));
            float dealt = victim.ApplyDamage(raw, zone);

            result.accepted = true;
            result.damage = raw;   // the shot's damage (armour may soak part of it before health)
            result.critical = DamageCalculator.IsCritical(zone);
            result.targetHealth = victim.Health;
            result.targetArmor = victim.Armor;
            result.killed = !victim.IsAlive;
            return result;
        }
    }
}
