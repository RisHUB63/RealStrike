using System;
using UnityEngine;

namespace RWS.Net
{
    /// <summary>
    /// The ONLY thing the game knows about networking. Game code never touches sockets or Bluetooth.
    /// v1: WebSocketTransport (Wi-Fi / internet through the relay server in /server).
    /// v2: BleTransport (real Bluetooth LE) as a drop-in replacement.
    /// </summary>
    public interface INetTransport
    {
        bool IsConnected { get; }
        event Action<string> Received;      // raw message string, raised on the main thread from Poll()
        event Action<bool> ConnectionChanged;

        void Connect(string room, string playerId);
        void Send(string message);
        void Poll();                        // call every frame from the main thread
        void Disconnect();
    }

    /// <summary>Typed layer on top of a transport: wraps/unwraps Envelope JSON.</summary>
    public class NetBus
    {
        readonly INetTransport _t;

        public event Action<Hello> HelloReceived;
        public event Action<HitClaim> HitClaimReceived;
        public event Action<HitResult> HitResultReceived;
        public event Action<StateSync> StateReceived;
        public event Action<SyncMsg> SyncReceived;
        public event Action<RosterMsg> RosterReceived;
        public event Action<PosePing> PosReceived;
        public event Action<LookMsg> LookReceived;
        public event Action StartReceived;
        public event Action<ErrorMsg> ErrorReceived;

        public bool IsConnected => _t != null && _t.IsConnected;

        public NetBus(INetTransport transport)
        {
            _t = transport;
            if (_t != null) _t.Received += OnRaw;
        }

        public void Send<T>(string type, T message)
        {
            if (_t == null) return;
            var env = new Envelope { type = type, payload = JsonUtility.ToJson(message) };
            _t.Send(JsonUtility.ToJson(env));
        }

        void OnRaw(string raw)
        {
            Envelope env;
            try { env = JsonUtility.FromJson<Envelope>(raw); }
            catch (Exception) { return; }
            if (env == null || string.IsNullOrEmpty(env.type)) return;

            try
            {
                switch (env.type)
                {
                    case MsgType.Hello: HelloReceived?.Invoke(JsonUtility.FromJson<Hello>(env.payload)); break;
                    case MsgType.HitClaim: HitClaimReceived?.Invoke(JsonUtility.FromJson<HitClaim>(env.payload)); break;
                    case MsgType.HitResult: HitResultReceived?.Invoke(JsonUtility.FromJson<HitResult>(env.payload)); break;
                    case MsgType.State: StateReceived?.Invoke(JsonUtility.FromJson<StateSync>(env.payload)); break;
                    case MsgType.Sync: SyncReceived?.Invoke(JsonUtility.FromJson<SyncMsg>(env.payload)); break;
                    case MsgType.Roster: RosterReceived?.Invoke(JsonUtility.FromJson<RosterMsg>(env.payload)); break;
                    case MsgType.Pos: PosReceived?.Invoke(JsonUtility.FromJson<PosePing>(env.payload)); break;
                    case MsgType.Look: LookReceived?.Invoke(JsonUtility.FromJson<LookMsg>(env.payload)); break;
                    case MsgType.Start: StartReceived?.Invoke(); break;
                    case MsgType.Error: ErrorReceived?.Invoke(JsonUtility.FromJson<ErrorMsg>(env.payload)); break;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[RWS] Bad message ignored: " + e.Message);
            }
        }
    }
}
