using System;
using UnityEngine;
using RWS.Pose;

namespace RWS.Combat
{
    /// <summary>Health, armor and ammo for one player. Plain C# so it can also model the solo-test dummy.</summary>
    public class PlayerState
    {
        public const float MaxHealth = 500f;
        public const float RegenCapFraction = 0.8f;   // health regenerates up to 80% of max (400)
        public const float RegenInterval = 10f;       // seconds without being hit between each regeneration step
        public const float RegenAmount = 25f;         // health restored per step (5% of max)
        public const float MaxArmor = 200f;   // every life starts with full armour (not shown on screen)
        public const float ArmorAbsorb = 0.45f; // armor soaks this share of torso damage

        public float Health { get; private set; } = MaxHealth;
        public float Armor { get; private set; } = MaxArmor;
        public int Mag { get; private set; }
        public int Reserve { get; private set; }
        public bool IsAlive => Health > 0f;
        public WeaponDefinition Weapon { get; private set; }

        public event Action Changed;
        public event Action Regenerated;   // raised after a regeneration step (so the opponent's phone can be told)

        float _sinceHit;

        /// <summary>Call every frame. After 10 s without taking damage, restores health every 10 s until 80% of max.</summary>
        public void Tick(float deltaTime)
        {
            if (!IsAlive) return;
            float cap = MaxHealth * RegenCapFraction;
            if (Health >= cap) { _sinceHit = 0f; return; }   // nothing to restore; the wait starts again after the next hit

            _sinceHit += deltaTime;
            if (_sinceHit < RegenInterval) return;

            _sinceHit -= RegenInterval;
            Health = Mathf.Min(cap, Health + RegenAmount);
            Changed?.Invoke();
            Regenerated?.Invoke();
        }
        public event Action Died;

        public PlayerState(WeaponDefinition weapon)
        {
            Equip(weapon);
        }

        readonly System.Collections.Generic.List<int> _owned = new System.Collections.Generic.List<int> { 0, 1 };

        public bool Owns(int weaponId) => _owned.Contains(weaponId);

        /// <summary>The two weapons picked for this match; starts with the first.</summary>
        public void SetLoadout(int first, int second)
        {
            _owned.Clear();
            _owned.Add(first);
            if (second != first) _owned.Add(second);
            Equip(WeaponRegistry.Get(first));
        }

        /// <summary>The next weapon you own after the current one (wraps around).</summary>
        public WeaponDefinition NextOwned()
        {
            int i = _owned.IndexOf(Weapon.id);
            if (i < 0) return WeaponRegistry.Get(_owned[0]);
            return WeaponRegistry.Get(_owned[(i + 1) % _owned.Count]);
        }

        /// <summary>Picks up a weapon: a new one is added with full ammo (returns true); one you own gives a magazine of ammo.</summary>
        public bool GiveWeapon(WeaponDefinition w)
        {
            if (!_owned.Contains(w.id))
            {
                _owned.Add(w.id);
                _stash[w.id] = new[] { w.magSize, w.startReserve };
                Changed?.Invoke();
                return true;
            }
            if (w.id == Weapon.id) Reserve += w.magSize;
            else if (_stash.TryGetValue(w.id, out var ammo)) ammo[1] += w.magSize;
            else _stash[w.id] = new[] { w.magSize, w.startReserve + w.magSize };
            Changed?.Invoke();
            return false;
        }

        readonly System.Collections.Generic.Dictionary<int, int[]> _stash = new System.Collections.Generic.Dictionary<int, int[]>();

        /// <summary>Switch weapon but keep each weapon's own magazine and reserve (no free refill by swapping).</summary>
        public void Swap(WeaponDefinition w)
        {
            if (w == null || w == Weapon || !IsAlive) return;
            _stash[Weapon.id] = new[] { Mag, Reserve };
            Weapon = w;
            if (_stash.TryGetValue(w.id, out var ammo)) { Mag = ammo[0]; Reserve = ammo[1]; }
            else { Mag = w.magSize; Reserve = w.startReserve; }
            Changed?.Invoke();
        }

        public void Equip(WeaponDefinition w)
        {
            _stash.Clear();
            Weapon = w;
            Mag = w.magSize;
            Reserve = w.startReserve;
            Changed?.Invoke();
        }

        /// <summary>Testing switch: unlimited rounds, no reloading.</summary>
        public static bool InfiniteAmmo = false;
        /// <summary>The magazine empties and must be reloaded, but reloading never runs out (no reserve to manage).</summary>
        public static bool InfiniteReserve = true;

        public bool TryFire()
        {
            if (!IsAlive || Mag <= 0) return false;
            if (InfiniteAmmo) return true;   // testing: never runs out
            Mag--;
            Changed?.Invoke();
            return true;
        }

        public void Reload()
        {
            if (!IsAlive) return;
            int need = Weapon.magSize - Mag;
            int take = InfiniteReserve ? need : Mathf.Min(need, Reserve);
            Mag += take;
            if (!InfiniteReserve) Reserve -= take;
            Changed?.Invoke();
        }

        /// <summary>Applies already-computed raw damage. Returns damage that reached health.</summary>
        public float ApplyDamage(float raw, BodyZone zone)
        {
            if (!IsAlive || raw <= 0f) return 0f;

            // armour first: it takes the whole hit until it is used up; only what is left over reaches health
            float toHealth = raw;
            if (Armor > 0f)
            {
                float soaked = Mathf.Min(Armor, raw);
                Armor -= soaked;
                toHealth = raw - soaked;
            }

            _sinceHit = 0f; // being hit restarts the regeneration wait
            bool wasAlive = IsAlive;
            Health = Mathf.Max(0f, Health - toHealth);
            Changed?.Invoke();
            if (wasAlive && !IsAlive) Died?.Invoke();
            return toHealth;
        }

        public void AddHealth(float amount) { if (!IsAlive) return; Health = Mathf.Min(MaxHealth, Health + amount); Changed?.Invoke(); }
        public void AddArmor(float amount) { if (!IsAlive) return; Armor = Mathf.Min(MaxArmor, Armor + amount); Changed?.Invoke(); }
        public void AddAmmo(int amount) { Reserve += amount; Changed?.Invoke(); }

        public void Respawn()
        {
            _sinceHit = 0f;
            Health = MaxHealth;
            Armor = MaxArmor;
            Equip(Weapon);
        }

        /// <summary>Used to mirror the opponent's numbers received over the network.</summary>
        public void SetRemote(float health, float armor)
        {
            Health = health;
            Armor = armor;
            Changed?.Invoke();
        }
    }
}
