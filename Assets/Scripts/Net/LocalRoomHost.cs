using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace RWS.Net
{
    /// <summary>
    /// The room, hosted on the ADMIN's phone (no server needed). Players on the same Wi-Fi, or on the admin's hotspot,
    /// connect straight to it. It follows the same rules the old relay server did:
    ///   - every player gets a unique number (P1, P2, ...) in join order; the admin (who hosts) is always P1
    ///   - at most 5 players (free for all)
    ///   - it keeps each player's name and "ready" flag and whether the match started, and sends everyone the roster
    ///   - only the admin can start the match; every other message is passed to the other players
    /// Messages are one JSON envelope per line over TCP.
    /// </summary>
    public sealed class LocalRoomHost : IDisposable
    {
        public const int MaxPlayers = 5;
        public const float RoundSeconds = 300f;   // one round lasts 5 minutes

        sealed class Member
        {
            public string Id, Name;
            public int N;
            public bool Ready, Synced;
            public TcpClient Client;
            public Stream Stream;
            public readonly object WriteLock = new object();
        }

        readonly object _lock = new object();
        readonly List<Member> _members = new List<Member>();
        TcpListener _listener;
        Thread _acceptThread;
        volatile bool _running;
        string _code;
        int _counter;
        bool _started;
        readonly HashSet<string> _kicked = new HashSet<string>();   // removed by the host: they cannot come back to this room
        readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        double _roundEndsAt = -1;   // seconds on _clock; a round is on while the clock is before this

        /// <summary>Seconds left in the round being played, or 0 between rounds.</summary>
        float RoundLeft => _roundEndsAt < 0 ? 0f : (float)Math.Max(0, _roundEndsAt - _clock.Elapsed.TotalSeconds);

        public bool Running => _running;
        public int Port { get; private set; }

        public void Start(string code, int port)
        {
            Stop();
            _code = code;
            _counter = 0;
            _started = false;
            _listener = new TcpListener(IPAddress.Any, port);
            // a room closed a moment ago can leave the port briefly "in use": allow reusing it straight away
            try { _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); } catch (Exception) { }
            _listener.Start();
            Port = port;
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "RWS room host" };
            _acceptThread.Start();
        }

        void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var c = _listener.AcceptTcpClient();
                    c.NoDelay = true;
                    new Thread(() => ClientLoop(c)) { IsBackground = true, Name = "RWS room client" }.Start();
                }
                catch (Exception) { if (!_running) return; Thread.Sleep(50); }
            }
        }

        void ClientLoop(TcpClient client)
        {
            Member me = null;
            try
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, new UTF8Encoding(false));

                // first line: who is joining, and which room
                string first = reader.ReadLine();
                var env = first != null ? JsonUtility.FromJson<Envelope>(first) : null;
                if (env == null || env.type != MsgType.Join) { client.Close(); return; }
                var join = JsonUtility.FromJson<JoinMsg>(env.payload);

                lock (_lock)
                {
                    string refuse = join == null || !string.Equals(join.room, _code, StringComparison.OrdinalIgnoreCase) ? "NO SUCH ROOM"
                                  : _kicked.Contains(Clip(join.id, 32)) ? "KICKED"
                                  : _members.Count >= MaxPlayers ? "ROOM FULL" : null;
                    if (refuse != null)
                    {
                        WriteLine(stream, null, Wrap(MsgType.Error, JsonUtility.ToJson(new ErrorMsg { reason = refuse })));
                        client.Close();
                        return;
                    }
                    me = new Member { Id = Clip(join.id, 32), N = ++_counter, Client = client, Stream = stream };
                    me.Name = CleanName(join.name);
                    if (me.Name.Length == 0) me.Name = "Player" + me.N;
                    _members.Add(me);
                }
                Debug.Log($"[RWS] host: P{me.N} {me.Name} joined {_code}");
                BroadcastRoster();

                string line;
                while (_running && (line = reader.ReadLine()) != null)
                {
                    if (line.Length > 8192) continue;
                    Envelope e;
                    try { e = JsonUtility.FromJson<Envelope>(line); } catch (Exception) { continue; }
                    if (e == null) continue;

                    if (e.type == MsgType.Ready)
                    {
                        bool ready = false, synced = false;
                        try { var rm = JsonUtility.FromJson<ReadyMsg>(e.payload); ready = rm.ready; synced = rm.synced; } catch (Exception) { }
                        bool changed;
                        lock (_lock) { changed = me.Ready != ready || me.Synced != synced; me.Ready = ready; me.Synced = synced; }
                        if (changed) BroadcastRoster();
                        continue;
                    }
                    if (e.type == MsgType.Kick)
                    {
                        if (!IsAdmin(me)) continue;   // only the host removes players
                        string kid = null;
                        try { kid = JsonUtility.FromJson<KickMsg>(e.payload).id; } catch (Exception) { }
                        Member target = null;
                        lock (_lock) foreach (var m in _members) if (m.Id == kid && m != me) target = m;
                        if (target != null)
                        {
                            lock (_lock) _kicked.Add(target.Id);
                            WriteLine(target.Stream, target, Wrap(MsgType.Error, JsonUtility.ToJson(new ErrorMsg { reason = "KICKED" })));
                            try { target.Client.Close(); } catch (Exception) { }
                        }
                        continue;
                    }
                    if (e.type == MsgType.Start || e.type == MsgType.Sync)
                    {
                        if (!IsAdmin(me)) continue;   // only the admin
                        if (e.type == MsgType.Start)
                        {
                            lock (_lock) { _started = true; _roundEndsAt = _clock.Elapsed.TotalSeconds + RoundSeconds; }
                            SendAll(Wrap(MsgType.Start, "{}"), null);
                            BroadcastRoster();
                            continue;
                        }
                    }
                    SendAll(line, me);   // everything else goes to the other players
                }
            }
            catch (Exception) { /* the phone left or the connection broke */ }
            finally
            {
                if (me != null)
                {
                    lock (_lock) _members.Remove(me);
                    Debug.Log($"[RWS] host: P{me.N} {me.Name} left");
                    if (_running) BroadcastRoster();
                }
                try { client.Close(); } catch (Exception) { }
            }
        }

        bool IsAdmin(Member m)
        {
            lock (_lock)
            {
                foreach (var o in _members) if (o.N < m.N) return false;
                return true;
            }
        }

        void BroadcastRoster()
        {
            string msg;
            lock (_lock)
            {
                var sorted = new List<Member>(_members);
                sorted.Sort((a, b) => a.N.CompareTo(b.N));
                var r = new RosterMsg
                {
                    admin = sorted.Count > 0 ? sorted[0].Id : "",
                    started = _started && RoundLeft > 0f,   // between rounds a newcomer can be scanned and join the next one
                    roundLeft = RoundLeft,
                    players = new RosterEntry[sorted.Count]
                };
                for (int i = 0; i < sorted.Count; i++)
                    r.players[i] = new RosterEntry { id = sorted[i].Id, n = sorted[i].N, name = sorted[i].Name, ready = sorted[i].Ready, synced = sorted[i].Synced };
                msg = Wrap(MsgType.Roster, JsonUtility.ToJson(r));
            }
            SendAll(msg, null);
        }

        void SendAll(string line, Member except)
        {
            List<Member> targets;
            lock (_lock) targets = new List<Member>(_members);
            foreach (var m in targets) if (m != except) WriteLine(m.Stream, m, line);
        }

        static void WriteLine(Stream s, Member m, string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            try
            {
                if (m != null) lock (m.WriteLock) s.Write(bytes, 0, bytes.Length);
                else s.Write(bytes, 0, bytes.Length);
            }
            catch (Exception) { /* that phone is gone; its own loop cleans up */ }
        }

        static string Wrap(string type, string payload) => JsonUtility.ToJson(new Envelope { type = type, payload = payload });
        static string Clip(string s, int n) => string.IsNullOrEmpty(s) ? "?" : (s.Length > n ? s.Substring(0, n) : s);

        static string CleanName(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "").Trim())
                if (char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_' || ch == '.') sb.Append(ch);
            return sb.Length > 12 ? sb.ToString(0, 12) : sb.ToString();
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch (Exception) { }
            _listener = null;
            List<Member> all;
            lock (_lock) { all = new List<Member>(_members); _members.Clear(); }
            foreach (var m in all) try { m.Client.Close(); } catch (Exception) { }
        }

        public void Dispose() => Stop();
    }
}
