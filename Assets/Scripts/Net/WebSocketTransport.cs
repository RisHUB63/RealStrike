using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace RWS.Net
{
    /// <summary>
    /// v1 transport: WebSocket to the tiny relay server in /server (Wi-Fi or internet).
    /// Works the same on iOS, Android and in the editor, so an iPhone can play an Android phone.
    /// baseUrl example: ws://192.168.1.20:8080
    /// </summary>
    public class WebSocketTransport : INetTransport
    {
        readonly string _baseUrl;
        ClientWebSocket _ws;
        CancellationTokenSource _cts;
        readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        readonly ConcurrentQueue<string> _inbox = new ConcurrentQueue<string>();
        volatile bool _connected;
        bool _reported;

        public bool IsConnected => _connected;
        public event Action<string> Received;
        public event Action<bool> ConnectionChanged;

        public WebSocketTransport(string baseUrl)
        {
            _baseUrl = baseUrl.TrimEnd('/');
        }

        /// <summary>Extra query text added to the join address, e.g. "&amp;name=Sam&amp;create=1".</summary>
        public string ExtraQuery = "";

        public async void Connect(string room, string playerId)
        {
            Disconnect();
            _cts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            try
            {
                var uri = new Uri($"{_baseUrl}/?room={Uri.EscapeDataString(room)}&id={Uri.EscapeDataString(playerId)}{ExtraQuery}");
                await _ws.ConnectAsync(uri, _cts.Token);
                _connected = true;
                _ = ReceiveLoop(_ws, _cts.Token);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[RWS] WebSocket connect failed: " + e.Message);
                _connected = false;
            }
        }

        async Task ReceiveLoop(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[4096];
            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    using (var ms = new MemoryStream())
                    {
                        WebSocketReceiveResult r;
                        do
                        {
                            r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                            if (r.MessageType == WebSocketMessageType.Close) { _connected = false; return; }
                            ms.Write(buffer, 0, r.Count);
                        } while (!r.EndOfMessage);

                        _inbox.Enqueue(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }
            catch (Exception) { /* closed or cancelled */ }
            _connected = false;
        }

        public void Send(string message)
        {
            if (!_connected || _ws == null) return;
            _ = SendAsync(message);
        }

        async Task SendAsync(string message)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            await _sendLock.WaitAsync();
            try
            {
                if (_ws != null && _ws.State == WebSocketState.Open)
                    await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token);
            }
            catch (Exception) { _connected = false; }
            finally { _sendLock.Release(); }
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
            _connected = false;
            try { _cts?.Cancel(); } catch (Exception) { }
            try { _ws?.Dispose(); } catch (Exception) { }
            _ws = null;
        }
    }
}
