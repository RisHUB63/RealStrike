using System;

namespace RWS.Net
{
    // All messages are plain [Serializable] classes sent as JSON (Unity's JsonUtility).

    [Serializable]
    public class Envelope
    {
        public string type;
        public string payload;
    }

    [Serializable]
    public class Hello
    {
        public string playerId;
    }

    /// <summary>Shooter says: "I hit you in this zone, at this range, with this weapon."</summary>
    [Serializable]
    public class HitClaim
    {
        public string shooterId;
        public string targetId;
        public int zone;         // RWS.Pose.BodyZone
        public float distance;   // metres, estimated by the shooter
        public int weaponId;
    }

    /// <summary>Victim's phone is the authority: it validates the claim, applies damage and answers.</summary>
    [Serializable]
    public class HitResult
    {
        public string shooterId;
        public string targetId;
        public bool accepted;
        public int zone;
        public float damage;      // health damage actually applied
        public bool critical;
        public float targetHealth;
        public float targetArmor;
        public bool killed;
    }

    /// <summary>Periodic/event state broadcast so each HUD can show the opponent's bars.</summary>
    [Serializable]
    public class StateSync
    {
        public string playerId;
        public float health;
        public float armor;
    }

    /// <summary>"Sync now": whoever presses SYNC sends it; both phones then capture the shared frame.</summary>
    [Serializable]
    public class SyncMsg
    {
        public string playerId;
        public float delay = 3f;   // seconds from receiving it to capturing, so everybody can get their phones together
    }

    /// <summary>Sent by the server to everybody whenever someone joins or leaves: who is here, their unique numbers, who is admin.</summary>
    [Serializable]
    public class RosterEntry
    {
        public string id;
        public int n;      // unique player number, P1, P2, ...
        public string name;
        public bool ready;   // the player marked themselves ready
        public bool synced;  // that player's phone holds every scan of the room
    }

    [Serializable]
    public class RosterMsg
    {
        public string admin;            // id of the admin (the lowest number present)
        public bool started;            // a round is being played right now (newcomers wait for the next one)
        public float roundLeft;         // seconds left in that round
        public RosterEntry[] players;
    }

    /// <summary>A phone's position in the shared frame, sent about ten times a second.</summary>
    [Serializable]
    public class PosePing
    {
        public string playerId;
        public float x, y, z;
        public float yaw;   // which way this phone's camera points, degrees in the shared frame
    }

    /// <summary>One scanned view (front or back) of a player's clothing colours. view 0 starts a fresh set for that player.</summary>
    [Serializable]
    public class LookMsg
    {
        public string playerId;   // whose look this is (the player who was scanned)
        public int view;          // 0 = first view (replaces any old look), 1 = next view, ...
        public float[] torso;     // chest
        public float[] belly;     // stomach (empty if not seen)
        public float[] legs;      // empty if the legs were not visible
        public float[] head;      // hair / cap / hood (empty if not seen)
        public string scannedBy;  // name of the player whose phone took the scan
    }

    /// <summary>Lobby: I have (not) scanned every other player. The server keeps it and puts it in the roster.</summary>
    [Serializable]
    public class ReadyMsg { public bool ready; public bool synced; }

    /// <summary>The host removes a player from the room.</summary>
    [Serializable]
    public class KickMsg { public string id; }

    /// <summary>Lobby: the admin starts the match (the server sends it to everyone).</summary>
    [Serializable]
    public class StartMsg { public int unused; }

    /// <summary>The server refused to let us in (ROOM TAKEN, NO SUCH ROOM, ROOM FULL, BAD CODE).</summary>
    [Serializable]
    public class ErrorMsg { public string reason; }

    /// <summary>My own scan, kept on my phone so I don't need scanning again in the next match (for 12 hours).</summary>
    [Serializable]
    public class SavedLook
    {
        public int version;        // scan format; a different format is never reused
        public long savedAtUtc;    // DateTime ticks (UTC)
        public string scannedBy;
        public LookMsg[] views;
    }

    /// <summary>First message to the room host: who is joining which room.</summary>
    [Serializable]
    public class JoinMsg
    {
        public string room;
        public string id;
        public string name;
    }

    public static class MsgType
    {
        public const string Hello = "hello";
        public const string HitClaim = "hit_claim";
        public const string HitResult = "hit_result";
        public const string State = "state";
        public const string Sync = "sync";
        public const string Roster = "roster";
        public const string Pos = "pos";
        public const string Look = "look";
        public const string Ready = "ready";
        public const string Start = "start";
        public const string Error = "error";
        public const string Join = "join";
        public const string Kick = "kick";
    }
}
