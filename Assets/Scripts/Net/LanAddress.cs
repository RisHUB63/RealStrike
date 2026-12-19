using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UnityEngine;

namespace RWS.Net
{
    /// <summary>
    /// The phone's address on the local network: its Wi-Fi address, or the address of the hotspot it is sharing.
    /// Mobile data (cellular) addresses are skipped: other phones cannot reach those.
    ///
    /// Also turns that address into the room code and back. A home Wi-Fi or a phone hotspot gives every device an address
    /// that differs only in the last number (192.168.1.<b>23</b>), so the code only has to carry that last number: a joiner
    /// takes the first three numbers from its own address. 4 characters from 32 letters/digits = 20 bits:
    /// 8 bits for the last number + 12 random bits, so two rooms on the same Wi-Fi still get different codes.
    /// </summary>
    public static class LanAddress
    {
        public const string CodeChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // no 0/O or 1/I mix-ups
        public const int Port = 47800;

        // cellular, VPN and loopback interfaces on Android and iOS
        static readonly string[] Skip = { "rmnet", "pdp_ip", "ccmni", "lo", "tun", "utun", "ipsec", "dummy", "p2p", "ppp", "clat", "v4-", "llw", "awdl", "anpi" };

        /// <summary>Best local address, or null when the phone is on mobile data only (no Wi-Fi and no hotspot).</summary>
        public static IPAddress Find(out string interfaceName)
        {
            interfaceName = null;
            var found = new List<(string name, IPAddress addr)>();
#if UNITY_ANDROID && !UNITY_EDITOR
            try { found.AddRange(AndroidInterfaces()); } catch (Exception e) { Debug.LogWarning("[RWS] Android interfaces: " + e.Message); }
#endif
            if (found.Count == 0)
            {
                try
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                            found.Add((ni.Name, ua.Address));
                }
                catch (Exception e) { Debug.LogWarning("[RWS] Network interfaces: " + e.Message); }
            }

            IPAddress best = null;
            int bestScore = -1;
            foreach (var (rawName, addr) in found)
            {
                if (addr == null || addr.AddressFamily != AddressFamily.InterNetwork) continue;
                string name = (rawName ?? "").ToLowerInvariant();
                bool skip = false;
                foreach (var s in Skip) if (name.StartsWith(s)) { skip = true; break; }
                if (skip || !IsPrivate(addr.GetAddressBytes())) continue;

                // Wi-Fi first, then a shared hotspot, then anything else private
                int score = name.StartsWith("wlan") || name == "en0" ? 3
                          : name.StartsWith("ap") || name.StartsWith("swlan") || name.StartsWith("softap") || name.StartsWith("bridge") ? 2
                          : 1;
                if (score > bestScore) { best = addr; bestScore = score; interfaceName = rawName; }
            }
            return best;
        }

        static bool IsPrivate(byte[] b) =>
            b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);

#if UNITY_ANDROID && !UNITY_EDITOR
        /// <summary>Android's own list of interfaces (more reliable on phones than .NET's).</summary>
        static List<(string, IPAddress)> AndroidInterfaces()
        {
            var list = new List<(string, IPAddress)>();
            using (var cls = new AndroidJavaClass("java.net.NetworkInterface"))
            using (var all = cls.CallStatic<AndroidJavaObject>("getNetworkInterfaces"))
            {
                if (all == null) return list;
                while (all.Call<bool>("hasMoreElements"))
                {
                    using (var ni = all.Call<AndroidJavaObject>("nextElement"))
                    {
                        if (!ni.Call<bool>("isUp")) continue;
                        string name = ni.Call<string>("getName");
                        using (var addrs = ni.Call<AndroidJavaObject>("getInetAddresses"))
                            while (addrs.Call<bool>("hasMoreElements"))
                                using (var a = addrs.Call<AndroidJavaObject>("nextElement"))
                                {
                                    string host = a.Call<string>("getHostAddress");
                                    if (IPAddress.TryParse(host, out var ip)) list.Add((name, ip));
                                }
                    }
                }
            }
            return list;
        }
#endif

        /// <summary>
        /// iOS blocks local-network traffic in BOTH directions until the app has asked "find and connect to devices on your
        /// local network" and the player allowed it. Talking only to itself (127.0.0.1) never triggers that question, so a
        /// hosting iPhone would silently refuse the other phones. A few tiny UDP packets to neighbours on this network make
        /// iOS ask straight away. Harmless on Android.
        /// </summary>
        public static void AskLocalNetworkPermission(IPAddress mine)
        {
            if (mine == null) return;
            try
            {
                using (var u = new UdpClient(AddressFamily.InterNetwork))
                {
                    var b = mine.GetAddressBytes();
                    byte[] ping = { 0x52, 0x53 };   // "RS"
                    foreach (byte last in new byte[] { 1, 2, 254 })
                    {
                        if (last == b[3]) continue;
                        var nb = (byte[])b.Clone();
                        nb[3] = last;
                        try { u.Send(ping, ping.Length, new IPEndPoint(new IPAddress(nb), Port + 1)); } catch (Exception) { }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[RWS] local network probe: " + e.Message); }
        }

        /// <summary>
        /// Where to look for the room, best first: the address the code points to, then this network's gateway, then ".1".
        /// On a phone hotspot the gateway IS the host phone, so this also finds a host whose code was made from its Wi-Fi
        /// address (a phone can be on Wi-Fi and share a hotspot at the same time).
        /// </summary>
        public static List<IPAddress> Candidates(string code, IPAddress mine)
        {
            var list = new List<IPAddress>();
            void Add(IPAddress a)
            {
                if (a == null || a.Equals(mine) || a.AddressFamily != AddressFamily.InterNetwork) return;
                foreach (var x in list) if (x.Equals(a)) return;
                list.Add(a);
            }
            if (TryHostFor(code, mine, out var fromCode)) Add(fromCode);
            Add(Gateway(mine));
            if (mine != null) { var b = mine.GetAddressBytes(); b[3] = 1; Add(new IPAddress(b)); }
            return list;
        }

        /// <summary>The default gateway on the same network as this address, if the phone tells us.</summary>
        static IPAddress Gateway(IPAddress mine)
        {
            if (mine == null) return null;
            var m = mine.GetAddressBytes();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    foreach (var g in ni.GetIPProperties().GatewayAddresses)
                    {
                        var a = g.Address;
                        if (a == null || a.AddressFamily != AddressFamily.InterNetwork) continue;
                        var b = a.GetAddressBytes();
                        if (b[0] == m[0] && b[1] == m[1] && b[2] == m[2] && !(b[0] == 0)) return a;
                    }
            }
            catch (Exception) { }
            return null;
        }

        // ---------------------------------------------------------------- room code <-> address

        /// <summary>A 4-character code that carries the last number of the host's address plus 12 random bits.</summary>
        public static string MakeCode(IPAddress host)
        {
            int last = host.GetAddressBytes()[3];
            int v = (last << 12) | UnityEngine.Random.Range(0, 4096);
            var c = new char[4];
            for (int i = 0; i < 4; i++) c[i] = CodeChars[(v >> (15 - 5 * i)) & 31];
            return new string(c);
        }

        /// <summary>The host's address for a code, using this phone's own network for the first three numbers.</summary>
        public static bool TryHostFor(string code, IPAddress mine, out IPAddress host)
        {
            host = null;
            if (mine == null || code == null || code.Length != 4) return false;
            int v = 0;
            foreach (char ch in code.ToUpperInvariant())
            {
                int k = CodeChars.IndexOf(ch);
                if (k < 0) return false;
                v = (v << 5) | k;
            }
            var b = mine.GetAddressBytes();
            b[3] = (byte)((v >> 12) & 255);
            host = new IPAddress(b);
            return true;
        }
    }
}
