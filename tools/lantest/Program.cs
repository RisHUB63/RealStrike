using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using RWS.Net;
using UnityEngine;

static class Program
{
    static int fails;
    static void Check(string what, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    class Player
    {
        public LanTransport T = new LanTransport();
        public NetBus Bus;
        public RosterMsg Roster; public bool Started; public string Error; public List<LookMsg> Looks = new List<LookMsg>();
        public Player(string host, string name)
        {
            T.Host = host; T.Name = name; Bus = new NetBus(T);
            Bus.RosterReceived += r => Roster = r; Bus.StartReceived += () => Started = true;
            Bus.ErrorReceived += e => Error = e.reason; Bus.LookReceived += l => Looks.Add(l);
        }
    }

    static void PollAll(List<Player> ps, int ms) { for (int t = 0; t < ms; t += 20) { foreach (var p in ps) p.T.Poll(); Thread.Sleep(20); } }

    static void Main()
    {
        // address + code
        var mine = LanAddress.Find(out string iface);
        Console.WriteLine($"this Mac's local address: {mine} ({iface})");
        Check("found a private local address", mine != null);
        string code = LanAddress.MakeCode(mine);
        Check($"code {code} decodes back to this address", LanAddress.TryHostFor(code, mine, out var back) && back.Equals(mine));
        var vivo = IPAddress.Parse("192.168.1.48");
        Check("a code made on 192.168.1.48 points a joiner on 192.168.1.47 to .48",
              LanAddress.TryHostFor(LanAddress.MakeCode(vivo), IPAddress.Parse("192.168.1.47"), out var h) && h.ToString() == "192.168.1.48");
        var hotspot = IPAddress.Parse("172.20.10.1");
        Check("iPhone hotspot host 172.20.10.1 is found from a joiner at 172.20.10.4",
              LanAddress.TryHostFor(LanAddress.MakeCode(hotspot), IPAddress.Parse("172.20.10.4"), out var h2) && h2.ToString() == "172.20.10.1");

        // iPhone on home Wi-Fi (192.168.1.9) AND sharing its hotspot: a hotspot player must still find it at 172.20.10.1
        var c2 = LanAddress.Candidates(LanAddress.MakeCode(IPAddress.Parse("192.168.1.9")), IPAddress.Parse("172.20.10.4"));
        Console.WriteLine("  candidates for a hotspot joiner: " + string.Join(", ", c2));
        Check("hotspot joiner also tries 172.20.10.1 (the hotspot phone)", c2.Exists(a => a.ToString() == "172.20.10.1"));
        Check("its first try is still the code's address", c2.Count > 0 && c2[0].ToString() == "172.20.10.9");
        var c3 = LanAddress.Candidates(LanAddress.MakeCode(mine), mine);
        Check("a joiner never tries its own address", !c3.Exists(a => a.Equals(mine)));

        // an unreachable address is reported as such (192.0.2.x is reserved: nothing answers)
        var lost = new LanTransport { Host = "192.168.1.250" }; lost.Connect("ABCD", "z");
        for (int i = 0; i < 400 && lost.Busy; i++) Thread.Sleep(20);
        Console.WriteLine("  unreachable test said: " + lost.LastError);
        Check("a dead address gives a clear reason", lost.LastError != null);

        // host a room and join it over the real network address (not just 127.0.0.1)
        var host = new LocalRoomHost();
        host.Start(code, LanAddress.Port);
        var all = new List<Player>();
        var admin = new Player("127.0.0.1", "Admin"); all.Add(admin); admin.T.Connect(code, "id0"); PollAll(all, 400);
        for (int i = 1; i < 5; i++) { var p = new Player(back.ToString(), "Pl" + i); all.Add(p); p.T.Connect(code, "id" + i); PollAll(all, 250); }
        PollAll(all, 400);
        Check("5 players in the room, numbered 1..5", admin.Roster != null && admin.Roster.players.Length == 5 && admin.Roster.players[4].n == 5);
        Check("admin is the host (P1)", admin.Roster.admin == "id0");
        Check("names arrive", admin.Roster.players[1].name == "Pl1");

        var sixth = new Player(back.ToString(), "Late"); var six = new List<Player> { sixth }; sixth.T.Connect(code, "id6"); PollAll(six, 800);
        Check("6th player refused: ROOM FULL", sixth.Error == "ROOM FULL");
        var wrong = new Player(back.ToString(), "X"); var wl = new List<Player> { wrong }; wrong.T.Connect("ZZZZ", "idx"); PollAll(wl, 800);
        Check("wrong code refused: NO SUCH ROOM", wrong.Error == "NO SUCH ROOM");

        all[2].Bus.Send(MsgType.Ready, new ReadyMsg { ready = true }); PollAll(all, 400);
        Check("ready flag reaches everyone through the roster", admin.Roster.players[2].ready);

        all[3].Bus.Send(MsgType.Start, new StartMsg()); PollAll(all, 400);
        Check("a non-admin cannot start", !admin.Started && !all[1].Started);

        // scan views must arrive in order (view 0 then 1), and not echo to the sender
        all[1].Bus.Send(MsgType.Look, new LookMsg { playerId = "id2", view = 0, torso = new float[27], legs = new float[0] });
        all[1].Bus.Send(MsgType.Look, new LookMsg { playerId = "id2", view = 1, torso = new float[27], legs = new float[0] });
        PollAll(all, 500);
        Check("looks forwarded to others in order", admin.Looks.Count == 2 && admin.Looks[0].view == 0 && admin.Looks[1].view == 1);
        Check("looks not echoed to the sender", all[1].Looks.Count == 0);

        admin.Bus.Send(MsgType.Start, new StartMsg()); PollAll(all, 400);
        bool everyone = true; foreach (var p in all) everyone &= p.Started;
        Check("admin start reaches every player, admin included", everyone && admin.Roster.started);

        Check("before the late joiner: roster says a round is on, about 5:00 left", admin.Roster.started && admin.Roster.roundLeft > 295f && admin.Roster.roundLeft <= 300f);

        // a player joining while the round is being played is told so (and how long is left), so they wait in the room
        all[4].T.Disconnect(); PollAll(all, 600);
        var late = new Player(back.ToString(), "Late2"); var lateL = new List<Player> { late }; late.T.Connect(code, "idLate"); PollAll(lateL, 800);
        Check("late joiner gets in the room", late.Roster != null && late.Error == null);
        Check("late joiner sees a round in progress with time left: " + (late.Roster != null ? late.Roster.roundLeft.ToString("0") + " s" : "?"),
              late.Roster != null && late.Roster.started && late.Roster.roundLeft > 290f);
        late.T.Disconnect(); PollAll(all, 400);
        Check("a player leaving updates the roster", admin.Roster.players.Length == 4);

        // ---- ready + synced flags travel separately
        all[1].Bus.Send(MsgType.Ready, new ReadyMsg { ready = true, synced = false }); PollAll(all, 400);
        var me1 = admin.Roster.players.First(pp => pp.id == "id1");
        Check("marked-ready and synced are two separate flags (ready=true, synced=false)", me1.ready && !me1.synced);
        all[1].Bus.Send(MsgType.Ready, new ReadyMsg { ready = true, synced = true }); PollAll(all, 400);
        Check("...then synced=true as well", admin.Roster.players.First(pp => pp.id == "id1").synced);

        // ---- the host removes a player
        int before = admin.Roster.players.Length;
        all[2].Bus.Send(MsgType.Kick, new KickMsg { id = "id3" }); PollAll(all, 400);
        Check("a non-host cannot kick anybody", admin.Roster.players.Length == before && all[3].T.IsConnected);
        admin.Bus.Send(MsgType.Kick, new KickMsg { id = "id3" }); PollAll(all, 600);
        Check("the host kicks a player: they are told KICKED", all[3].Error == "KICKED");
        Check("...and leave the roster", admin.Roster.players.Length == before - 1 && !admin.Roster.players.Any(pp => pp.id == "id3"));
        var back2 = new Player(back.ToString(), "Pl3"); var b2 = new List<Player> { back2 }; back2.T.Connect(code, "id3"); PollAll(b2, 800);
        Check("a kicked player cannot rejoin the room", back2.Error == "KICKED");
        admin.Bus.Send(MsgType.Kick, new KickMsg { id = "id0" }); PollAll(all, 300);
        Check("the host cannot kick themselves", admin.T.IsConnected);

        host.Stop(); PollAll(all, 800);
        bool gone = true; for (int i = 1; i < 4; i++) gone &= !all[i].T.IsConnected;
        Check("closing the room disconnects everyone", gone);

        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
