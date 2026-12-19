// Relay for rooms of players. A player joins with
//   ws://host:8080/?room=CODE&id=PLAYER&name=NAME&create=1|0
// and every message is forwarded to the other players in the same room.
//
// Rooms are identified by a 4-character code (letters and digits). create=1 makes a new room (refused if that code is
// already in use, so the app picks another); create=0 joins an existing room (refused if there is no such room).
//
// On top of forwarding, the server is the one place that knows WHO is in the room, so it:
//   - gives every player a unique number (P1, P2, ...) in join order; numbers are never reused within a room session
//   - makes the lowest-numbered player present the ADMIN
//   - keeps each player's name and "ready" flag (has scanned every other player) and whether the match has started
//   - tells everybody the roster ({admin, started, players:[{id, n, name, ready}]}) whenever any of that changes
//   - only accepts "start" (and the old "sync") from the admin; "start" goes to everyone, the admin included
//
//   cd server && npm install && npm start
//
const http = require("http");
const { WebSocketServer } = require("ws");

const PORT = process.env.PORT || 8080;
const MAX_PER_IP = 10;            // connections from one address (several phones can share a home router)
const MAX_MSGS_PER_SEC = 60;      // per player; the game sends about 10-20
const HEARTBEAT_MS = 15000;       // drop phones that vanished without closing (lost signal, app killed)
const MAX_PER_ROOM = 5;   // free for all: at most 5 players
const CODE_RE = /^[A-Z0-9]{4}$/;
const rooms = new Map(); // code -> { counter, started, members: Map<ws, {id, n, name, ready}> }

// one HTTP server: GET /health answers "ok" (for the host's health checks); everything else is the WebSocket game
const server = http.createServer((req, res) => {
  if (req.url === "/health") { res.writeHead(200, { "content-type": "text/plain" }); res.end("ok"); return; }
  res.writeHead(404); res.end();
});
const wss = new WebSocketServer({ server, maxPayload: 8192 });
const perIp = new Map();

setInterval(() => {
  for (const ws of wss.clients) {
    if (ws.isAlive === false) { ws.terminate(); continue; }
    ws.isAlive = false;
    try { ws.ping(); } catch (e) { /* ignore */ }
  }
}, HEARTBEAT_MS);

function envelope(type, obj) {
  return JSON.stringify({ type, payload: JSON.stringify(obj) });
}

function rosterMessage(r) {
  const players = [...r.members.values()].sort((a, b) => a.n - b.n)
    .map((m) => ({ id: m.id, n: m.n, name: m.name, ready: m.ready }));
  const admin = players.length ? players[0].id : "";
  return envelope("roster", { admin, started: r.started, players });
}

function sendAll(r, msg) {
  for (const peer of r.members.keys()) if (peer.readyState === peer.OPEN) peer.send(msg);
}

function adminOf(r) {
  let best = null;
  for (const m of r.members.values()) if (!best || m.n < best.n) best = m;
  return best;
}

function refuse(ws, reason) {
  try { ws.send(envelope("error", { reason })); } catch (e) { /* ignore */ }
  ws.close(1008, reason);
}

wss.on("connection", (ws, req) => {
  // behind a proxy (Caddy) the real address is in x-forwarded-for
  const ip = String(req.headers["x-forwarded-for"] || req.socket.remoteAddress || "?").split(",")[0].trim();
  if ((perIp.get(ip) || 0) >= MAX_PER_IP) return refuse(ws, "TOO MANY CONNECTIONS");
  perIp.set(ip, (perIp.get(ip) || 0) + 1);
  ws.on("close", () => { const n = (perIp.get(ip) || 1) - 1; if (n <= 0) perIp.delete(ip); else perIp.set(ip, n); });
  ws.isAlive = true;
  ws.on("pong", () => { ws.isAlive = true; });
  let windowStart = Date.now(), inWindow = 0;

  const url = new URL(req.url, "http://localhost");
  const room = (url.searchParams.get("room") || "").toUpperCase();
  const id = (url.searchParams.get("id") || "?").slice(0, 32);
  const name = (url.searchParams.get("name") || "").replace(/[^\w .-]/g, "").trim().slice(0, 12);
  const create = url.searchParams.get("create") === "1";

  if (!CODE_RE.test(room)) return refuse(ws, "BAD CODE");
  const existing = rooms.get(room);
  if (create && existing && existing.members.size > 0) return refuse(ws, "ROOM TAKEN");
  if (!create && (!existing || existing.members.size === 0)) return refuse(ws, "NO SUCH ROOM");

  if (!rooms.has(room)) rooms.set(room, { counter: 0, started: false, members: new Map() });
  const r = rooms.get(room);
  if (r.members.size >= MAX_PER_ROOM) return refuse(ws, "ROOM FULL");

  const me = { id, n: ++r.counter, name: name || "", ready: false };
  if (!me.name) me.name = "Player" + me.n;
  r.members.set(ws, me);
  console.log(`[+] P${me.n} ${me.name} (${id}) joined ${room} (${r.members.size} in room)`);
  sendAll(r, rosterMessage(r));

  ws.on("message", (data, isBinary) => {
    if (isBinary || data.length > 4096) return;
    const now = Date.now();
    if (now - windowStart >= 1000) { windowStart = now; inWindow = 0; }
    if (++inWindow > MAX_MSGS_PER_SEC) return;   // flooding: drop the extra messages
    const text = data.toString();

    let env = null;
    try { env = JSON.parse(text); } catch (e) { /* not JSON: forward as is */ }

    if (env && env.type === "ready") {
      let ready = false;
      try { ready = !!JSON.parse(env.payload).ready; } catch (e) { /* ignore */ }
      if (me.ready !== ready) { me.ready = ready; sendAll(r, rosterMessage(r)); }
      return;
    }

    if (env && (env.type === "start" || env.type === "sync")) {
      const admin = adminOf(r);
      if (!admin || admin.id !== me.id) {
        console.log(`[!] P${me.n} sent ${env.type} but is not the admin: dropped`);
        return;
      }
      if (env.type === "start") {
        r.started = true;
        console.log(`[>] ${room} started by P${me.n} (${r.members.size} players)`);
        sendAll(r, envelope("start", {}));
        sendAll(r, rosterMessage(r));
        return;
      }
    }

    for (const peer of r.members.keys()) {
      if (peer !== ws && peer.readyState === peer.OPEN) peer.send(text);
    }
  });

  ws.on("close", () => {
    r.members.delete(ws);
    console.log(`[-] P${me.n} ${me.name} left ${room} (${r.members.size} in room)`);
    if (r.members.size === 0) rooms.delete(room);
    else sendAll(r, rosterMessage(r));
  });
});

server.listen(PORT, () => console.log(`Relay listening on ws://0.0.0.0:${PORT}  (health: http://0.0.0.0:${PORT}/health)`));
