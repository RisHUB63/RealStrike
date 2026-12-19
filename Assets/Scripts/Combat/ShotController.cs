using System;
using UnityEngine;
using RWS.Net;
using RWS.Pose;

namespace RWS.Combat
{
    /// <summary>
    /// Fire button -> look at who was in the view at that moment -> test the crosshair against body zones
    /// -> raise a HitClaim for the victim's phone to validate.
    /// </summary>
    /// <summary>Returns null if the held phone belongs to another player (playerId says whom), else why it is an NPC phone.</summary>
    public delegate string PhoneCheckFn(PosePerson person, PhoneBox box, float time, out string playerId);

    /// <summary>Far range: no phone is visible, so decide from the person's body and the players' locations instead.</summary>
    public delegate string PersonCheckFn(PosePerson person, float time, out string playerId);

    public class ShotController
    {
        public IPoseProvider Pose;
        public PlayerState Self;
        public string SelfId;
        public string TargetId = "";          // set once the opponent is known
        public float HorizontalFovDeg = 65f;  // camera FOV; ARCameraManager can supply the real value
        public float LatencyCompensation = 0.08f; // seconds: judge the shot on the frame the player saw
        public float Assist = 0.2f;           // zone widening, fraction of shoulder width
        public Vector2 Crosshair = new Vector2(0.5f, 0.5f);

        public event Action Fired;                 // every successful trigger pull (sound/recoil)
        public event Action DryFired;              // pulled with an empty magazine
        public event Action<HitClaim> Claim;       // crosshair was on a body zone
        public event Action<string> Rejected;      // crosshair was on a person who is not holding a phone

        // --- "only a person holding a phone can be hit": when a phone detector exists, the person under the crosshair
        // must have a detected phone near their hands.
        public IPhoneProvider Phones;

        /// <summary>Online: decides which player (if any) a held phone belongs to.</summary>
        public PhoneCheckFn PhoneCheck;
        public PersonCheckFn PersonCheck;
        public float FarMatchMinM = 5f;   // beyond this a phone is too small to detect reliably: camera + location decide

        public event Action ReloadStarted;

        float _nextShotTime;
        float _reloadEnd, _reloadDuration;
        WeaponDefinition _reloadWeapon;

        public bool Reloading { get; private set; }
        /// <summary>
        /// Slow weapons (the snipers) work the bolt after every shot: 0..1 while that is happening, negative otherwise.
        /// </summary>
        public float BoltProgress
        {
            get
            {
                if (Self == null || Reloading) return -1f;
                float interval = Self.Weapon.fireInterval;
                if (interval < 1f || Time.time >= _nextShotTime) return -1f;
                return Mathf.Clamp01(1f - (_nextShotTime - Time.time) / interval);
            }
        }

        public float ReloadProgress => Reloading && _reloadDuration > 0f ? Mathf.Clamp01(1f - (_reloadEnd - Time.time) / _reloadDuration) : 0f;

        /// <summary>Begins a reload if one makes sense (magazine not full and reserve ammo left).</summary>
        public bool StartReload()
        {
            if (Self == null || !Self.IsAlive || Reloading) return false;
            if (Self.Mag >= Self.Weapon.magSize || (Self.Reserve <= 0 && !PlayerState.InfiniteReserve)) return false;
            Reloading = true;
            _reloadWeapon = Self.Weapon;
            _reloadDuration = Self.Weapon.reloadTime;
            _reloadEnd = Time.time + _reloadDuration;
            ReloadStarted?.Invoke();
            return true;
        }

        public void CancelReload() { Reloading = false; }

        /// <summary>Call every frame: finishes reloads and reloads automatically when the magazine is empty.</summary>
        public void Tick()
        {
            if (Self == null) return;
            if (Reloading)
            {
                if (!Self.IsAlive || Self.Weapon != _reloadWeapon) { Reloading = false; return; }
                if (Time.time >= _reloadEnd) { Self.Reload(); Reloading = false; }
                return;
            }
            if (Self.IsAlive && Self.Mag <= 0 && (Self.Reserve > 0 || PlayerState.InfiniteReserve)) StartReload();
        }

        public bool Fire()
        {
            if (Self == null || !Self.IsAlive || Reloading) return false;
            if (Time.time < _nextShotTime) return false;
            if (Self.Mag <= 0 && (Self.Reserve > 0 || PlayerState.InfiniteReserve)) { StartReload(); return false; }

            var weapon = Self.Weapon;
            if (!Self.TryFire())
            {
                DryFired?.Invoke();
                return false;
            }

            _nextShotTime = Time.time + weapon.fireInterval;
            Fired?.Invoke();
            if (Self.Mag <= 0) StartReload();

            float t = Time.realtimeSinceStartup - LatencyCompensation;
            var people = Pose?.GetAt(t);
            float aspect = Pose != null ? Pose.ImageAspect : 0.5625f;
            ZoneHit hit;
            var owners = new System.Collections.Generic.Dictionary<PosePerson, string>();

            if (Phones != null)
            {
                var phones = Phones.GetAt(t);
                var holders = new System.Collections.Generic.List<PosePerson>(2);
                string npcReason = null;
                if (people != null)
                    for (int i = 0; i < people.Count; i++)
                    {
                        // 1. is this a scanned player? (already worked out continuously: an instant lookup)
                        string owner = null;
                        string why = PhoneCheck != null ? PhoneCheck(people[i], default, t, out owner) : null;
                        if (why != null) { if (npcReason == null) npcReason = why; continue; }   // not a player: an NPC
                        // 2. a valid player must also be holding their phone
                        if (!PhoneHolderCheck.HoldsOwn(people, people[i], phones, aspect, out PhoneBox held)) { npcReason = "NO PHONE"; continue; }
                        holders.Add(people[i]);
                        if (owner != null) owners[people[i]] = owner;
                    }

                // only people holding a phone can be hit
                hit = PoseHitTester.Test(holders, Crosshair, aspect, HorizontalFovDeg, Assist);
                if (!hit.Hit)
                {
                    var anyone = PoseHitTester.Test(people, Crosshair, aspect, HorizontalFovDeg, Assist);
                    if (!anyone.Hit || anyone.DistanceM > weapon.maxRange) return true;

                    // far away the phone is too small to see: camera and location decide together
                    if (PersonCheck != null && anyone.DistanceM >= FarMatchMinM)
                    {
                        string who = null;
                        string farWhy = PersonCheck(anyone.Person, t, out who);
                        if (farWhy == null) { hit = anyone; owners[anyone.Person] = who; }
                        else { Rejected?.Invoke(farWhy); return true; }
                    }
                    else
                    {
                        Rejected?.Invoke(npcReason ?? "NO PHONE");
                        return true;
                    }
                }
            }
            else
            {
                hit = PoseHitTester.Test(people, Crosshair, aspect, HorizontalFovDeg, Assist);
            }

            if (hit.Hit && hit.DistanceM <= weapon.maxRange)
            {
                Claim?.Invoke(new HitClaim
                {
                    shooterId = SelfId,
                    targetId = hit.Person != null && owners.TryGetValue(hit.Person, out string matched) ? matched : TargetId,
                    zone = (int)hit.Zone,
                    distance = hit.DistanceM,
                    weaponId = weapon.id
                });
            }
            return true;
        }
    }
}
