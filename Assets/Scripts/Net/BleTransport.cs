using System;

namespace RWS.Net
{
    /// <summary>
    /// v2 transport: real Bluetooth LE, iPhone <-> Android. NOT IMPLEMENTED YET.
    ///
    /// Plan: both phones advertise AND scan (peripheral + central at once), then exchange the same JSON
    /// strings as WebSocketTransport over one GATT characteristic (write + notify). Unity has no built-in
    /// BLE, so this needs a small native plugin per platform (Swift/CoreBluetooth, Kotlin/BluetoothLeGatt)
    /// or a commercial plugin that supports both roles. Messages are tiny (~150 bytes), but BLE's default
    /// MTU is 20-185 bytes, so Send() should chunk and Poll() should reassemble.
    ///
    /// Because the game only talks to INetTransport, adding this does not change any gameplay code.
    /// </summary>
    public class BleTransport : INetTransport
    {
        public bool IsConnected => false;
        public event Action<string> Received;
        public event Action<bool> ConnectionChanged;

        public void Connect(string room, string playerId) { throw new NotImplementedException("BLE transport is v2."); }
        public void Send(string message) { }
        public void Poll() { }
        public void Disconnect() { }
    }
}
