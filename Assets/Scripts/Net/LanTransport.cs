using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace RWS.Net
{
    /// <summary>
    /// Connection to the room hosted on the admin's phone (LocalRoomHost), over the local Wi-Fi or the admin's hotspot.
    /// One JSON envelope per line over TCP. The admin's own phone connects to itself (127.0.0.1) the same way.
    /// </summary>
    public class LanTransport : INetTransport
    {
        public string Host = "127.0.0.1";
        public int Port = LanAddress.Port;
        public string Name = "";
        public const int ConnectTimeoutMs = 5000;

        TcpClient _client;
        Stream _stream;
        readonly object _writeLock = new object();
        readonly ConcurrentQueue<string> _inbox = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _outbox = new ConcurrentQueue<string>();
        readonly AutoResetEvent _outReady = new AutoResetEvent(false);
        volatile bool _connected;
        bool _reported;
        int _generation;

        public bool IsConnected => _connected;
        /// <summary>True while a connection attempt is still running (not yet connected or failed).</summary>
        public volatile bool Busy;
        /// <summary>Why the last attempt failed, in plain words (shown on screen).</summary>
        public volatile string LastError;
        public event Action<string> Received;
        public event Action<bool> ConnectionChanged;

        public void Connect(string room, string playerId)
        {
            Disconnect();
            int gen = ++_generation;
            Busy = true;
            LastError = null;
            string host = Host, name = Name;
            int port = Port;
            new Thread(() => Run(gen, host, port, room, playerId, name)) { IsBackground = true, Name = "RWS lan client" }.Start();
        }

        void Run(int gen, string host, int port, string room, string playerId, string name)
        {
            TcpClient c = null;
            try
            {
                c = new TcpClient { NoDelay = true };
                var ar = c.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(ConnectTimeoutMs)) throw new TimeoutException("no answer from " + host);
                c.EndConnect(ar);
                if (gen != _generation) { c.Close(); return; }   // a newer connect replaced this one
                _client = c;
                _stream = c.GetStream();
                _connected = true;
                Busy = false;

                var join = new JoinMsg { room = room, id = playerId, name = name };
                Write(JsonUtility.ToJson(new Envelope { type = MsgType.Join, payload = JsonUtility.ToJson(join) }));

                // one sender, so messages arrive in the order they were sent (a player's scan views must stay in order)
                new Thread(() =>
                {
                    while (gen == _generation && _connected)
                    {
                        _outReady.WaitOne(250);
                        while (gen == _generation && _outbox.TryDequeue(out var m)) Write(m);
                    }
                }) { IsBackground = true, Name = "RWS lan sender" }.Start();

                var reader = new StreamReader(_stream, new UTF8Encoding(false));
                string line;
                while (gen == _generation && (line = reader.ReadLine()) != null) _inbox.Enqueue(line);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[RWS] LAN connection to " + host + ": " + e.Message);
                if (gen == _generation)
                    LastError = e is TimeoutException ? "no answer from " + host
                              : e is SocketException se && se.SocketErrorCode == SocketError.ConnectionRefused ? host + " refused (no room open there)"
                              : (e is SocketException se2 && (se2.SocketErrorCode == SocketError.HostUnreachable || se2.SocketErrorCode == SocketError.NetworkUnreachable))
                                || e.Message.Contains("(113)") || e.Message.Contains("(101)") || e.Message.IndexOf("no route", StringComparison.OrdinalIgnoreCase) >= 0
                                ? host + " cannot be reached on this network"
                              : e.Message;
            }
            finally
            {
                if (gen == _generation) { _connected = false; Busy = false; }
                try { c?.Close(); } catch (Exception) { }
            }
        }

        public void Send(string message)
        {
            if (!_connected || _stream == null) return;
            _outbox.Enqueue(message);   // the sender thread writes it: never block the game on the network
            _outReady.Set();
        }

        void Write(string message)
        {
            var bytes = Encoding.UTF8.GetBytes(message + "\n");
            try { lock (_writeLock) _stream?.Write(bytes, 0, bytes.Length); }
            catch (Exception) { _connected = false; }
        }

        public void Poll()
        {
            while (_inbox.TryDequeue(out var msg)) Received?.Invoke(msg);
            if (_reported != _connected)
            {
                _reported = _connected;
                ConnectionChanged?.Invoke(_connected);
            }
        }

        public void Disconnect()
        {
            _generation++;
            _connected = false;
            while (_outbox.TryDequeue(out _)) { }
            try { _client?.Close(); } catch (Exception) { }
            _client = null;
            _stream = null;
        }
    }
}
