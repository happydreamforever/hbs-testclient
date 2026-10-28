#!/usr/bin/env python3
"""HBS mock server — game TCP (9339) + WebAPI HTTP (8088), Python stdlib only.

An INDEPENDENT reimplementation of the HBS server's wire behaviour, written
against the published specs (RFC 7748, NaCl secretbox, blake2b) plus the
protocol facts observed in UCS_* sources. It shares zero code with the C#
server (or the C# test client), so when `Hbs.Harness e2e` logs in against this
mock and both sides agree on every decrypted byte and nonce, that agreement is
real evidence the protocol understanding is correct — not a shared bug.

Quirks faithfully reproduced (the things a test client exists to probe):
  - login: 10100 -> 20100, 10101 PublicBox -> 20104/20103 PublicBox
  - version gate: MajorVersion.MinorVersion != 30.125 -> 20103 ErrorCode 8
  - UserID <= 0 or empty token -> a NEW account is created (real behaviour!)
  - web-login IP pairing: /api/login from an IP overrides the game's cached
    UserID on the next 10101 from the same IP (pending cache, 120 s TTL)
  - post-login burst ids, in server send order (Authentication.LogUser)
  - post-login SecretBox with key = CLIENT public key, nonces +2 LE per frame
    (client->server SNonce, server->client RNonce), consumed for UNKNOWN ids
    and coalesced frames too
  - coalesced frames in one TCP write are decoded and answered per frame
  - incomplete frame tails, including 1-6 header bytes, are retained until
    completed by later reads (Device.Process / Token.KeepTail)
  - SAEA pool exhaustion: --pool N accepts connection N+1 but never answers
    (the client sees "Hung"); 0 = unlimited (the real server's pool is
    MaxOnlinePlayers + 1 = 201)
  - 14102 ExecuteCommands is parsed and REPORTED but never answered outside
    battle (the server replies 24117 only for count==0 && IN_BATTLE &&
    subtick%60!=0); 10108 -> 20108; 14101 -> 24101; 14113 -> 24113

Usage:
  python3 tools/mockserver.py [--port 9339] [--api] [--api-port 8088]
                              [--pool N] [--keep-partial] [--report out.json]
                              [--force-429] [--quiet]
  python3 tools/mockserver.py --selftest [--vectors src/Hbs.Harness/Vectors/vectors.json]

The game server always runs unless --selftest. --api additionally starts the
WebAPI listener. --report writes a JSON record of every session (decrypted
login fields, per-frame decrypted hex, nonce traces) — `Hbs.Harness e2e`
asserts on this report.
"""

import argparse
import asyncio
import json
import os
import random
import re
import signal
import string
import sys
import threading
import time
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hbscrypto as hc  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VECTORS_PATH = os.path.join(REPO, "src", "Hbs.Harness", "Vectors", "vectors.json")

# Server keypair (UCS.Core.Crypto.Key). The mock must talk TO the real server's
# identity: clients PublicBox their 10101 to this public key.
SERVER_PRIVATE_KEY = bytes([
    24, 145, 212, 1, 250, 219, 81, 210, 93, 58, 145, 116, 212, 114, 169, 246,
    145, 164, 91, 151, 66, 133, 212, 119, 41, 196, 92, 101, 56, 7, 13, 133])
SERVER_PUBLIC_KEY = bytes([
    114, 241, 164, 164, 196, 142, 68, 218, 12, 66, 49, 15, 128, 14, 150, 98,
    78, 109, 198, 166, 65, 169, 212, 28, 59, 80, 57, 216, 223, 173, 194, 126])

SERVER_VERSION = "30.125"

# Post-login burst ids in Authentication.LogUser order.
LOGIN_BURST = [24411, 24101, 24311, 24351, 24352, 24377, 20171, 24130, 24166, 24353]

ID_SESSION_REQUEST = 10100
ID_AUTHENTICATION = 10101
ID_KEEP_ALIVE = 10108
ID_GO_HOME = 14101
ID_EXECUTE_COMMANDS = 14102
ID_VISIT_HOME = 14113
ID_HANDSHAKE_OK = 20100
ID_AUTH_FAILED = 20103
ID_AUTH_OK = 20104
ID_KEEP_ALIVE_OK = 20108
ID_OWN_HOME_DATA = 24101
ID_VISITED_HOME_DATA = 24113
ID_CAN_PROCEED = 24117


def log(msg):
    print(msg, flush=True)


# ------------------------------------------------------------------ binary I/O
# Mirrors UCS.Helpers.List.Writer / UCS.Helpers.Binary.Reader semantics.


def w_str(value):
    if value is None:
        return b"\xff\xff\xff\xff"
    raw = value.encode("utf-8")
    return len(raw).to_bytes(4, "big") + raw


def w_int(v):
    return int(v).to_bytes(4, "big", signed=True)


def w_long(v):
    return int(v).to_bytes(8, "big", signed=True)


def w_byte(v):
    return bytes([v & 0xFF])


class Rd:
    def __init__(self, buf):
        self.buf = buf
        self.pos = 0

    def _take(self, n):
        if self.pos + n > len(self.buf):
            raise ValueError("reader past end")
        out = self.buf[self.pos:self.pos + n]
        self.pos += n
        return out

    def int32(self):
        return int.from_bytes(self._take(4), "big", signed=True)

    def int64(self):
        return int.from_bytes(self._take(8), "big", signed=True)

    def byte(self):
        return self._take(1)[0]

    def boolean(self):
        value = self.byte()
        if value not in (0, 1):
            raise ValueError("boolean byte must be 0 or 1 (got %d)" % value)
        return value == 1

    def string(self):
        n = self.int32()
        if n == -1:
            return None
        if n < -1 or n > len(self.buf) - self.pos:
            raise ValueError("bad string length %d" % n)
        return self._take(n).decode("utf-8", "replace")


def frame_bytes(msg_id, payload, version=0):
    if len(payload) >= (1 << 24):
        raise ValueError("frame too large")
    head = msg_id.to_bytes(2, "big") + len(payload).to_bytes(3, "big") + version.to_bytes(2, "big")
    return head + payload


def decode_frames(buf, offset, count):
    """Returns (frames, consumed). Stops at the first incomplete frame."""
    frames = []
    pos = offset
    end = offset + count
    while end - pos >= 7:
        msg_id = int.from_bytes(buf[pos:pos + 2], "big")
        length = int.from_bytes(buf[pos + 2:pos + 5], "big")
        version = int.from_bytes(buf[pos + 5:pos + 7], "big")
        if end - pos - 7 < length:
            break
        frames.append((msg_id, bytes(buf[pos + 7:pos + 7 + length]), version))
        pos += 7 + length
    return frames, pos - offset


# ------------------------------------------------------------------ session

class GameSession:
    def __init__(self, server, reader, writer, ip, index):
        self.server = server
        self.reader = reader
        self.writer = writer
        self.ip = ip
        self.index = index
        self.phase = "pre"          # pre | login_sent | logged
        self.client_pk = None
        self.snonce = None          # recv counter (client -> server)
        self.rnonce = None          # send counter (server -> client)
        self.buffer = bytearray()
        self.record = {
            "index": index,
            "peer": ip,
            "connected_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
            "outcome": "open",
            "frames_in": [],
            "frames_out": [],
            "recv_nonce_trace": [],   # SNonce after increment, one per decrypt
            "send_nonce_trace": [],   # RNonce after increment, one per encrypt
            "login": None,
            "login_wire": None,
            "account_created": False,
            "ip_pairing_used": False,
            "crypto_failures": 0,
        }

    # ---- sending

    async def send_plain(self, msg_id, payload, version=0):
        self.writer.write(frame_bytes(msg_id, payload, version))
        await self.writer.drain()
        self.record["frames_out"].append({"id": msg_id, "len": len(payload), "boxed": False})

    async def send_boxed(self, msg_id, payload, version=0):
        self.rnonce = hc.le_increment(self.rnonce)
        self.record["send_nonce_trace"].append(self.rnonce.hex())
        wire = hc.secretbox(payload, self.rnonce, self.client_pk)
        self.writer.write(frame_bytes(msg_id, wire, version))
        await self.writer.drain()
        self.record["frames_out"].append({"id": msg_id, "len": len(payload), "boxed": True})

    # ---- frame handling

    async def handle_frame(self, msg_id, payload, version):
        rec_in = {"id": msg_id, "len": len(payload), "version": version}
        if self.phase != "logged":
            rec_in["phase"] = self.phase
            self.record["frames_in"].append(rec_in)
            await self.handle_prelogin(msg_id, payload, version)
            return

        # Logged phase: EVERY frame consumes the recv nonce exactly once —
        # known or unknown id, payload or not. This is the desync trap.
        # Exception: a re-10101 on a logged socket hits Authentication's own
        # Decrypt override, which never touches SNonce.
        if msg_id == ID_AUTHENTICATION:
            rec_in["note"] = "re-auth ignored (Authentication.Decrypt override, nonce untouched)"
            self.record["frames_in"].append(rec_in)
            return
        self.snonce = hc.le_increment(self.snonce)
        self.record["recv_nonce_trace"].append(self.snonce.hex())
        # 15-byte MAC verify, exactly like the server's verify_16 transcription
        plain = hc.server_secretbox_open(payload, self.snonce, self.client_pk)
        if plain is None:
            self.record["crypto_failures"] += 1
            rec_in["crypto_failure"] = True
            self.record["frames_in"].append(rec_in)
            raise ConnectionError("secretbox open failed (nonce desync?)")
        rec_in["decrypted_hex"] = plain.hex()
        self.record["frames_in"].append(rec_in)
        await self.handle_logged(msg_id, plain)

    async def handle_prelogin(self, msg_id, payload, version):
        if msg_id == ID_SESSION_REQUEST:
            # HandshakeSuccess: AddInt(24) + NonceKey (24 zero bytes).
            await self.send_plain(ID_HANDSHAKE_OK, w_int(24) + b"\x00" * 24)
        elif msg_id == ID_AUTHENTICATION:
            await self.handle_authentication(payload)
        elif msg_id == ID_KEEP_ALIVE:
            # State < LOGGED: plaintext empty KeepAliveOk.
            await self.send_plain(ID_KEEP_ALIVE_OK, b"")
        else:
            rec = self.record["frames_in"][-1]
            rec["note"] = "ignored (pre-login)"

    async def handle_authentication(self, payload):
        if len(payload) < 32:
            raise ConnectionError("10101 too short")
        client_pk = payload[:32]
        auth_nonce = hc.blake2b24(client_pk, SERVER_PUBLIC_KEY)
        # The server's PublicBox.Decrypt never verifies the login MAC (it
        # routes to the encrypt direction and xor-rolls); mirror that.
        plain = hc.server_publicbox_open(payload[32:], auth_nonce, SERVER_PRIVATE_KEY, client_pk)
        if plain is None or len(plain) < 48:
            raise ConnectionError("10101 PublicBox open failed")
        self.client_pk = client_pk
        self.snonce = plain[24:48]
        fields = self.parse_login_fields(plain[48:])
        self.record["login_wire"] = dict(fields)
        self.record["login"] = fields
        self.record["frames_in"][-1]["decrypted_hex"] = plain.hex()
        self.phase = "logged"
        self.rnonce = auth_nonce  # = Device.Keys.RNonce (blake2b24(clientPK, serverPK))

        if "%d.%d" % (fields["major_version"], fields["minor_version"]) != SERVER_VERSION:
            await self.send_auth_failed(error_code=8)
            self.record["outcome"] = "version_rejected"
            return

        # IP pairing: a completed /api/login from this IP wins over whatever
        # UserID the client has cached.
        paired = self.server.take_pending_login(self.ip)
        if paired is not None:
            fields["user_id"], fields["user_token"] = paired
            self.record["ip_pairing_used"] = True

        if fields["user_id"] <= 0 or fields["user_token"] == "":
            # The real server CREATES AN ACCOUNT here.
            fields["user_id"] = self.server.next_player_id()
            fields["user_token"] = "".join(random.choice(string.ascii_uppercase) for _ in range(20))
            self.record["account_created"] = True

        await self.send_auth_ok(fields)
        for burst_id in LOGIN_BURST:
            await self.send_boxed(burst_id, burst_payload(burst_id))

    def parse_login_fields(self, buf):
        r = Rd(buf)
        fields = {
            "user_id": r.int64(),
            "user_token": r.string(),
            "major_version": r.int32(),
            "content_version": r.int32(),
            "minor_version": r.int32(),
            "master_hash": r.string(),
            "udid": r.string(),
            "open_udid": r.string(),
            "device_model": r.string(),
            "mac_address": r.string(),       # unused, but still occupies the wire
            "region": r.string(),
            "advertising_guid": r.string(),
            "os_version": r.string(),
            "android_device_id": r.string(),  # likewise unused by Authentication.Decode
        }
        fields["remaining_bytes"] = len(buf) - r.pos
        return fields

    def auth_box(self, payload):
        # 20104/20103 wrap: RNonce(24) | clientPK(32) | body, boxed with
        # nonce blake2b24(SNonce, clientPK, serverPK).
        nonce = hc.blake2b24(self.snonce, self.client_pk, SERVER_PUBLIC_KEY)
        return hc.box(self.rnonce + self.client_pk + payload, nonce,
                      SERVER_PRIVATE_KEY, self.client_pk)

    async def send_auth_ok(self, fields):
        body = (
            w_long(fields["user_id"]) + w_long(fields["user_id"])
            + w_str(fields["user_token"]) + w_str("") + w_str(None)
            + w_int(fields["major_version"]) + w_int(fields["minor_version"])
            + w_int(fields["content_version"])
            + w_str("prod") + w_str("") + w_str("30HB") + w_str("") + w_str("")
            + w_byte(0) + w_str("") + w_int(0))
        wire = self.auth_box(body)
        self.writer.write(frame_bytes(ID_AUTH_OK, wire, 1))
        await self.writer.drain()
        self.record["frames_out"].append({"id": ID_AUTH_OK, "len": len(body), "boxed": True})

    async def send_auth_failed(self, error_code):
        body = (w_int(error_code) + w_str(None) + w_str(None)
                + w_str("") + w_str("") + w_str("") + w_int(0))
        wire = self.auth_box(body)
        self.writer.write(frame_bytes(ID_AUTH_FAILED, wire, 2))
        await self.writer.drain()
        self.record["frames_out"].append({"id": ID_AUTH_FAILED, "len": len(body), "boxed": True})

    async def handle_logged(self, msg_id, plain):
        if msg_id == ID_KEEP_ALIVE:
            await self.send_boxed(ID_KEEP_ALIVE_OK, b"")
        elif msg_id == ID_GO_HOME:
            await self.send_boxed(ID_OWN_HOME_DATA, own_home_payload())
        elif msg_id == ID_EXECUTE_COMMANDS:
            r = Rd(plain)
            subtick = r.int32()
            checksum = r.int32()
            seed = r.int32()
            try:
                battle_ended = r.boolean()
            except ValueError as error:
                # HBS catches a Decode failure per message, leaving the session
                # alive after consuming that frame's receive nonce.
                self.record["frames_in"][-1]["decode_error"] = str(error)
                return
            count = r.int32()
            commands_hex = plain[r.pos:].hex()
            rec = self.record["frames_in"][-1]
            rec["execute_commands"] = {
                "subtick": subtick, "checksum": checksum, "seed": seed,
                "battle_ended": battle_ended,
                "count": count, "commands_hex": commands_hex}
            # The real server replies 24117 only when count==0 && IN_BATTLE &&
            # subtick%60 != 0. The mock is never in battle -> never replies.
        elif msg_id == ID_VISIT_HOME:
            r = Rd(plain)
            player_id = r.int64()
            tile_index = r.int32()
            rec = self.record["frames_in"][-1]
            rec["visit_home"] = {"player_id": player_id, "tile_index": tile_index}
            body = w_long(player_id) + w_int(tile_index) + w_str("") + w_int(0)
            await self.send_boxed(ID_VISITED_HOME_DATA, body)
        elif msg_id == ID_AUTHENTICATION:
            pass  # re-auth on a logged socket: ignored, nonce already consumed
        else:
            self.record["frames_in"][-1]["note"] = "unknown id (nonce consumed)"

    # ---- main loop

    async def run(self):
        try:
            while True:
                data = await self.reader.read(65536)
                if not data:
                    break
                self.buffer.extend(data)
                # Mirror Token/Device.Process: decode every complete frame.
                frames, consumed = decode_frames(self.buffer, 0, len(self.buffer))
                del self.buffer[:consumed]
                for msg_id, payload, version in frames:
                    await self.handle_frame(msg_id, payload, version)
                # Only complete frames were removed. Keep every partial tail,
                # even after another complete frame, just like Token.KeepTail.
        except (ConnectionError, ValueError, OSError) as ex:
            if self.record["outcome"] == "open":
                self.record["outcome"] = "error: %s" % ex
        finally:
            if self.record["outcome"] == "open":
                self.record["outcome"] = "closed"
            self.record["closed_at"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
            self.server.state.session_ended(self.record)


def burst_payload(msg_id):
    """Small, shape-plausible bodies for the post-login burst."""
    if msg_id == ID_OWN_HOME_DATA:
        return own_home_payload()
    if msg_id == 24352:            # Intel: count + capacity
        return w_int(250) + w_int(1000)
    if msg_id == 20171:            # MaintenanceInbound: seconds
        return w_int(259200)
    if msg_id == 24351:            # MegabaseEventInfo
        return w_int(0) + w_int(0) + w_int(0)
    return w_int(0)                # 24411, 24311, 24130, 24166, 24353


def own_home_payload():
    """Minimal OwnHomeData-shaped body (the harness does not parse bases)."""
    return (w_int(0) + w_long(0) + w_str("") + w_str("")
            + w_int(-1) + w_int(0) + w_int(int(time.time())) + w_int(0) + w_int(0)
            + w_str(None) + w_str(None))


# ------------------------------------------------------------------ game server

class GameServer:
    def __init__(self, opts, state):
        self.opts = opts
        self.state = state

    async def handle(self, reader, writer):
        peer = writer.get_extra_info("peername")
        ip = peer[0] if peer else "?"
        self.state.live += 1
        index = self.state.next_index
        self.state.next_index += 1
        try:
            if self.opts.pool and self.state.live > self.opts.pool:
                # SAEA pool exhausted: the socket is accepted and then ignored.
                session = GameSession(self, reader, writer, ip, index)
                session.record["outcome"] = "pool_hung"
                session.record["frames_in"].append({"note": "accepted but never answered (pool exhausted)"})
                try:
                    await asyncio.wait_for(reader.read(), timeout=30)
                except (asyncio.TimeoutError, ConnectionError, OSError):
                    pass
                session.record["closed_at"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
                self.state.sessions.append(session.record)
                self.state.flush_report()
                return
            session = GameSession(self, reader, writer, ip, index)
            self.state.current[index] = session
            await session.run()
        finally:
            self.state.live -= 1
            self.state.current.pop(index, None)
            try:
                writer.close()
            except Exception:
                pass

    # helpers used by sessions
    def take_pending_login(self, ip):
        return self.state.take_pending_login(ip)

    def next_player_id(self):
        with self.state.lock:
            self.state.next_player_id += 1
            pid = self.state.next_player_id
            return pid

    @property
    def keep_partial(self):
        return self.opts.keep_partial


class ServerState:
    def __init__(self, opts):
        self.opts = opts
        self.sessions = []
        self.current = {}
        self.live = 0
        self.next_index = 1
        self.next_player_id = 100000
        self.pending = {}          # ip -> (expires, (userId, token))
        self.lock = threading.Lock()
        self.accounts = {}         # username -> {password, playerId, passToken}
        self.usernames_by_id = {}
        self.force_429 = opts.force_429

    # ---- IP pairing (PendingLoginCache): 120 s validity, consumed once
    def record_login(self, ip, player_id, token):
        with self.lock:
            self.pending[ip] = (time.time() + 120, (player_id, token))

    def take_pending_login(self, ip):
        with self.lock:
            entry = self.pending.pop(ip, None)
        if entry is None or entry[0] < time.time():
            return None
        return entry[1]

    # ---- accounts (WebAPI)
    def register(self, username, password):
        with self.lock:
            if username in self.accounts:
                return None, "username_taken"
            self.next_player_id += 1
            player_id = self.next_player_id
            token = "".join(random.choice(string.ascii_uppercase) for _ in range(20))
            self.accounts[username] = {"password": password, "playerId": player_id, "passToken": token}
            self.usernames_by_id[player_id] = username
            return self.accounts[username], None

    def login(self, username, password):
        with self.lock:
            acc = self.accounts.get(username)
            if acc is None or acc["password"] != password:
                return None, "invalid_credentials"
            return acc, None

    # ---- report
    def session_ended(self, record):
        self.sessions.append(record)
        self.flush_report()

    def flush_report(self):
        path = self.opts.report
        if not path:
            return
        doc = {
            "generated_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
            "sessions": self.sessions,
        }
        tmp = path + ".tmp"
        with open(tmp, "w") as f:
            json.dump(doc, f, indent=2)
            f.write("\n")
        os.replace(tmp, path)


# ------------------------------------------------------------------ WebAPI

USERNAME_RE = re.compile(r"^[A-Za-z0-9_.-]{3,32}$")


class RateLimiter:
    """10 requests / 60 s / IP — mirrors the server's limiter."""

    def __init__(self, max_requests=10, window=60.0):
        self.max = max_requests
        self.window = window
        self.hits = {}
        self.lock = threading.Lock()

    def allow(self, key):
        now = time.time()
        with self.lock:
            q = self.hits.setdefault(key, deque())
            while q and q[0] <= now - self.window:
                q.popleft()
            if len(q) >= self.max:
                return False
            q.append(now)
            return True


def make_api_handler(state):
    limiter = RateLimiter()

    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"   # keep-alive: fewer socket churn resets

        def log_message(self, fmt, *args):
            pass

        def _json(self, status, obj):
            body = json.dumps(obj).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def _body_raw(self):
            length = int(self.headers.get("Content-Length") or 0)
            return self.rfile.read(length) if length else b""

        def _parse_json(self, raw):
            try:
                doc = json.loads(raw.decode("utf-8"))
                if not isinstance(doc, dict):
                    return None
                return doc
            except (ValueError, UnicodeDecodeError):
                return None

        def do_GET(self):
            url = urlparse(self.path)
            query = {k: v[0] for k, v in parse_qs(url.query).items()}
            segments = [s for s in url.path.split("/") if s]
            if len(segments) >= 2 and segments[0].lower() == "api":
                route = segments[1].lower()
                if route == "players":
                    page = max(1, int(query.get("page", "1") or 1))
                    size = min(200, max(1, int(query.get("pageSize", "50") or 50)))
                    with state.lock:
                        players = [
                            {"playerId": acc["playerId"], "username": name}
                            for name, acc in sorted(state.accounts.items(), key=lambda kv: kv[1]["playerId"])
                        ]
                    total = len(players)
                    chunk = players[(page - 1) * size:page * size]
                    self._json(200, {"page": page, "pageSize": size, "total": total, "players": chunk})
                    return
                if route == "player" and len(segments) >= 3 and segments[2].isdigit():
                    pid = int(segments[2])
                    with state.lock:
                        name = state.usernames_by_id.get(pid)
                    if name is None:
                        self._json(404, {"error": "not_found"})
                        return
                    self._json(200, {
                        "playerId": pid, "username": name, "playerName": name,
                        "stats": {"hqLevel": 1, "exp": 0, "victoryPoint": 0,
                                  "accountBanned": False, "accountBanReason": "", "isAdmin": False}})
                    return
                if route == "alliances":
                    page = max(1, int(query.get("page", "1") or 1))
                    size = min(200, max(1, int(query.get("pageSize", "50") or 50)))
                    self._json(200, {"page": page, "pageSize": size, "total": 0, "alliances": []})
                    return
            self._json(404, {"error": "not_found"})

        def do_POST(self):
            url = urlparse(self.path)
            segments = [s for s in url.path.split("/") if s]
            ip = self.client_address[0]
            if len(segments) >= 2 and segments[0].lower() == "api" and segments[1].lower() in ("register", "login"):
                route = segments[1].lower()
                # Always drain the body first — responding 429 with unread body
                # bytes poisons the next request on this keep-alive connection.
                body_raw = self._body_raw()
                if state.force_429 or not limiter.allow(ip):
                    self._json(429, {"error": "rate_limited"})
                    return
                doc = self._parse_json(body_raw)
                if doc is None:
                    self._json(400, {"error": "malformed_json"})
                    return
                username = str(doc.get("username") or "")
                password = str(doc.get("password") or "")
                if not USERNAME_RE.match(username):
                    self._json(400, {"error": "invalid_username"})
                    return
                if not (6 <= len(password) <= 128):
                    self._json(400, {"error": "invalid_password"})
                    return
                if route == "register":
                    acc, err = state.register(username, password)
                else:
                    acc, err = state.login(username, password)
                if err:
                    self._json(409 if err == "username_taken" else 401, {"error": err})
                    return
                state.record_login(ip, acc["playerId"], acc["passToken"])
                self._json(200, {"playerId": acc["playerId"], "passToken": acc["passToken"], "username": username})
                return
            self._json(404, {"error": "not_found"})

    return Handler


# ------------------------------------------------------------------ selftest

def selftest(vectors_path):
    with open(vectors_path) as f:
        vectors = json.load(f)
    failures = []

    for t in vectors["x25519"]:
        got = hc.x25519(bytes.fromhex(t["scalar"]), bytes.fromhex(t["u"])).hex()
        if got != t["expected"]:
            failures.append("x25519/%s" % t["name"])

    s = vectors["secretbox"]
    key = bytes.fromhex(s["key"])
    nonce = bytes.fromhex(s["nonce"])
    plain = bytes.fromhex(s["plaintext"])
    boxed = hc.secretbox(plain, nonce, key)
    if boxed.hex() != s["boxed"]:
        failures.append("secretbox/encrypt")
    opened = hc.secretbox_open(boxed, nonce, key)
    if opened != plain:
        failures.append("secretbox/open")
    tampered = bytearray(boxed)
    tampered[len(tampered) // 2] ^= 0x40
    if hc.secretbox_open(bytes(tampered), nonce, key) is not None:
        failures.append("secretbox/tamper")

    # server quirks: 15-byte MAC verify, and the no-verify PublicBox open
    last_mac_flipped = bytearray(boxed)
    last_mac_flipped[15] ^= 0x01
    if hc.server_secretbox_open(bytes(last_mac_flipped), nonce, key) is None:
        failures.append("quirk/verify15-accepts-last-byte")
    first_mac_flipped = bytearray(boxed)
    first_mac_flipped[0] ^= 0x01
    if hc.server_secretbox_open(bytes(first_mac_flipped), nonce, key) is not None:
        failures.append("quirk/verify15-rejects-earlier-bytes")
    sk_a, pk_a = hc.generate_keypair()
    sk_b, pk_b = hc.generate_keypair()
    boxed_ab = hc.box(plain, nonce, sk_a, pk_b)
    if hc.server_publicbox_open(boxed_ab, nonce, sk_b, pk_a) != plain:
        failures.append("quirk/publicbox-roundtrip")
    garbage_in = bytearray(boxed_ab)
    garbage_in[20] ^= 0x01
    garbage_out = hc.server_publicbox_open(bytes(garbage_in), nonce, sk_b, pk_a)
    if garbage_out is None or garbage_out == plain:
        failures.append("quirk/publicbox-never-verifies")

    for t in vectors["blake2b24"]:
        got = hc.blake2b24(bytes.fromhex(t["message"])).hex()
        if got != t["digest"]:
            failures.append("blake2b24/%d" % len(bytes.fromhex(t["message"])))

    # composition: box / box_open round trip with generated keys
    a_sk, a_pk = hc.generate_keypair()
    b_sk, b_pk = hc.generate_keypair()
    msg = b"mock selftest round trip"
    if hc.box_open(hc.box(msg, b"\x01" * 24, a_sk, b_pk), b"\x01" * 24, b_sk, a_pk) != msg:
        failures.append("box/roundtrip")

    # server keypair sanity: x25519(SERVER_PRIVATE_KEY, 9) must equal the
    # server public key, otherwise this identity could not receive 10101s.
    if hc.x25519(SERVER_PRIVATE_KEY, (9).to_bytes(32, "little")) != SERVER_PUBLIC_KEY:
        failures.append("server-keypair/derivation")

    # The fourth 14102 header field is a strict boolean, not an opaque byte.
    if Rd(b"\x00").boolean() is not False or Rd(b"\x01").boolean() is not True:
        failures.append("payload/execute-bool")
    for invalid in (2, 127, 255):
        try:
            Rd(bytes([invalid])).boolean()
            failures.append("payload/execute-invalid-bool-%d" % invalid)
        except ValueError:
            pass

    # Include both ignored strings so no positional shift can hide behind an
    # empty/default value. Full wire round trips are asserted by E2e.cs too.
    login_strings = ["token-A", "hash-B", "udid-C", "open-D", "device-E",
                     "mac-F", "region-G", "ad-H", "os-I", "android-J"]
    login_payload = (w_long(1234567890123) + w_str(login_strings[0])
                     + w_int(30) + w_int(17) + w_int(125)
                     + b"".join(w_str(value) for value in login_strings[1:]))
    parsed = GameSession.parse_login_fields(None, login_payload)
    names = ["user_token", "master_hash", "udid", "open_udid", "device_model",
             "mac_address", "region", "advertising_guid", "os_version", "android_device_id"]
    if ([parsed[name] for name in names] != login_strings
            or parsed["remaining_bytes"] != 0 or parsed["user_id"] != 1234567890123
            or parsed["content_version"] != 17):
        failures.append("payload/all-auth-fields")

    # Drive the actual receive loop with deterministic chunks. Real TCP writes
    # may coalesce, so an end-to-end two-write probe alone cannot prove that a
    # 1-6 byte header tail survives after a preceding complete frame.
    class ChunkReader:
        def __init__(self, chunks):
            self.chunks = list(chunks)

        async def read(self, size):
            return self.chunks.pop(0) if self.chunks else b""

    class ProbeServer:
        keep_partial = False  # Even the old flag must not enable tail loss.

        def __init__(self):
            self.state = self

        def session_ended(self, record):
            pass

    class FrameProbe(GameSession):
        async def handle_frame(self, msg_id, payload, version):
            self.seen.append((msg_id, payload, version))

    first = frame_bytes(ID_KEEP_ALIVE, b"first", 1)
    second = frame_bytes(ID_GO_HOME, b"\x01", 2)
    for split in range(1, 7):
        probe = FrameProbe(ProbeServer(), ChunkReader([first + second[:split], second[split:]]),
                           None, "isolated", split)
        probe.seen = []
        asyncio.run(probe.run())
        if probe.seen != [(ID_KEEP_ALIVE, b"first", 1), (ID_GO_HOME, b"\x01", 2)]:
            failures.append("framing/retain-%d-byte-header-tail" % split)

    if failures:
        print("FAIL: " + ", ".join(failures))
        return 1
    print("mockserver selftest: PASS (%d x25519, secretbox, %d blake2b24, box roundtrip, server keypair, payload layouts, partial-frame retention)"
          % (len(vectors["x25519"]), len(vectors["blake2b24"])))
    return 0


# ------------------------------------------------------------------ main

async def amain(opts, state):
    loop = asyncio.get_running_loop()
    game = GameServer(opts, state)
    game_server = await asyncio.start_server(game.handle, opts.bind, opts.port)
    log("mock game server listening on %s:%d" % (opts.bind, opts.port))
    log("pool=%s keep_partial=%s report=%s" % (opts.pool or "unlimited", opts.keep_partial, opts.report or "-"))

    api_thread = None
    if opts.api:
        httpd = ThreadingHTTPServer((opts.bind, opts.api_port), make_api_handler(state))
        httpd.request_queue_size = 128   # stock backlog of 5 drops SYNs under load
        api_thread = threading.Thread(target=httpd.serve_forever, daemon=True)
        api_thread.start()
        log("mock webapi listening on http://%s:%d" % (opts.bind, opts.api_port))

    stop = loop.create_future()
    for sig in (signal.SIGINT, signal.SIGTERM):
        try:
            loop.add_signal_handler(sig, stop.set_result, None)
        except NotImplementedError:
            pass
    await stop
    log("shutting down")
    game_server.close()
    state.flush_report()
    return 0


def main():
    parser = argparse.ArgumentParser(description="HBS mock server (game TCP + WebAPI HTTP)")
    parser.add_argument("--bind", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=9339)
    parser.add_argument("--api", action="store_true", help="also run the WebAPI HTTP server")
    parser.add_argument("--api-port", type=int, default=8088)
    parser.add_argument("--pool", type=int, default=0, help="accept only N sessions with answers (Hung beyond); 0 = unlimited")
    parser.add_argument("--keep-partial", action="store_true", default=True,
                        help="compatibility flag; incomplete frame tails are always retained")
    parser.add_argument("--report", default=None, help="write per-session JSON report to this path")
    parser.add_argument("--force-429", action="store_true", help="every /api/register and /api/login returns 429")
    parser.add_argument("--selftest", action="store_true", help="run crypto KATs against vectors.json and exit")
    parser.add_argument("--vectors", default=VECTORS_PATH)
    parser.add_argument("--quiet", action="store_true")
    opts = parser.parse_args()

    if opts.selftest:
        sys.exit(selftest(opts.vectors))

    if hc.x25519(SERVER_PRIVATE_KEY, (9).to_bytes(32, "little")) != SERVER_PUBLIC_KEY:
        log("warning: server keypair does not satisfy pub = x25519(priv, 9)")

    state = ServerState(opts)
    try:
        sys.exit(asyncio.run(amain(opts, state)))
    except KeyboardInterrupt:
        state.flush_report()
        sys.exit(0)


if __name__ == "__main__":
    main()
