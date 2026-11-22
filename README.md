# HBS Test Client

Desktop test/load client for the **HBS** Boom Beach private server
(`../HBS_src/`): game socket on **direct TCP 9339** or optional **TLS 19339**,
with Supercell framing and NaCl crypto inside either transport. WebAPI uses
**HTTP 8088** (JSON; check the server configuration). Built to probe verified
server behavior and exercise game and WebAPI traffic.

```
HbsTestClient.sln
├── src/Hbs.Core          netstandard2.0, ZERO NuGet dependencies
│   ├── Crypto/           TweetNaCl port (19 files copied verbatim from the
│   │                     server, namespace swap only) + ServerKeys.cs
│   ├── Protocol/         FrameCodec, GameSession FSM, MessageField/Template
│   │                     + TemplateFactory (10100/10101/10108/14101/14102/
│   │                     14113/Custom), NonceCounter (+2 LE per frame)
│   ├── Game/             GameSession: full login FSM, waiter backlog,
│   │                     decrypt-phase parking, wire probes
│   ├── Stress/           GameStress + WebStress, counters, CSV exporter
│   ├── Scenarios/        nested message/delay/loop sequences, account pool, runner
│   ├── WebApi/           WebApiClient (HttpWebRequest) + MiniJson
│   ├── Binary/Text/      ByteWriter/ByteReader, HexDump
├── src/Hbs.TestClient    net48 WinForms UI (7 tabs; compiles on Linux,
│                         RUN it on Windows)
├── src/Hbs.Harness       net8.0 console: selftest / e2e / login /
│                         stress / webstress / scenario — the verification chain
├── tools/mockserver.py   stdlib-ONLY Python mock server with INDEPENDENT
│                         crypto (RFC 7748 bignum X25519, spec Salsa20/
│                         Poly1305, blake2b) + --api HTTP mode + --selftest
└── docs/                 windows-e2e.md — run everything against the real
                          server from a Windows box
```

## Verification chain

Each step only passes if the previous one already does:

1. **C# KATs** — `dotnet run --project src/Hbs.Harness -c Release -- selftest all`
   Known-answer tests from `src/Hbs.Harness/Vectors/vectors.json` against the
   server's own crypto code (crypto, framing, JSON, roundtrip incl. the
   MAC-15-bytes and PublicBox-never-fails quirks).
2. **Python KATs** — `python3 tools/mockserver.py --selftest`
   The same vectors through the independent Python implementation.
3. **E2E vs the mock** — `dotnet run --project src/Hbs.Harness -c Release -- e2e`
   Spawns the mock, does three full logins (fresh account / version-gated /
   IP-paired), keepalive + coalesced + oversized + valid fragmented-frame probes,
   WebAPI register/login/429, then asserts the mock's decrypted report
   matches byte-for-byte. Two independent implementations agree on the checked
   fields, decrypted bytes and nonces; the mock is not a substitute for HBS.
4. **Headless load vs the mock** — `stress` and `webstress` (below).
5. **Actual server codecs** — `Hbs.Harness server-contracts --assembly /path/to/HBS.exe`
   invokes the compiled HBS readers/writers/decoders without starting its
   listeners or database. Build that server assembly from the version under test.
6. **Real server** — see `docs/windows-e2e.md` (build the WinForms exe and
   run the harness against the live server from Windows).

## Harness (works on this Linux box)

```sh
H=/tmp/dotnet8/dotnet   # or any dotnet SDK 8

# one diagnostic login: outcome, burst ids, nonces
$H src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll login --host 127.0.0.1 --port 9339

# game-socket load: N full login FSMs, ramp 25/s
... stress --host 127.0.0.1 -n 200 --ramp 25 --concurrency 50 --csv s.csv
#   --mode hold|keepalive   fill the SAEA pool / keep sessions alive
#   --oversized --coalesced wire probes after login
#   --create-accounts       opt-in: UserID<=0 per session -> real accounts
#   (default creds are a FIXED id+token — no accounts are created)

# WebAPI load; 429s from targets that enforce a rate limit are counted separately
... webstress --url http://127.0.0.1:8088 -n 50 --workers 8 --pace
```

For incremental bursts of **valid, distinct HTTP login accounts**, the Linux
fixture in [HTTP_LOGIN_LOAD.md](docs/HTTP_LOGIN_LOAD.md) starts its own local
MongoDB and the actual HBS HTTP implementation. It also checks that each
response contains the expected account identity.

Exit code 0 = at least one success. `Hung` in the summary means TCP-accepted
but never answered — the server's SAEA pool (`MaxOnlinePlayers + 1`) is
exhausted. That is counted separately from transport failures.

## Mock server (no real server needed)

```sh
python3 tools/mockserver.py --selftest          # crypto KATs
python3 tools/mockserver.py --port 9339         # game protocol only
python3 tools/mockserver.py --api               # + WebAPI :8088 (429s on)
python3 tools/mockserver.py --api --report r.json
```

The mock implements the server's quirks on purpose: incomplete-frame tail
retention, +2-LE nonces, 20103 being boxed, verify_16's missing 16th MAC byte,
PublicBox routing to the encrypt direction, IP pairing, NewUser on
`UserID<=0`, and the 10/min/IP limiter.

## WinForms client (Windows)

Build on Windows with any .NET Framework 4.8 SDK/msbuild (or `dotnet build`
with .NET 8 SDK installed) and run `src/Hbs.TestClient/bin/Release/net48/Hbs.TestClient.exe`:

- **Connection** — Direct TCP/TLS selector, certificate settings, state-aware actions,
  masked token and live session/nonce/traffic status.
- **WebAPI** — register/login (seeds the IP-pairing cache), players,
  a 12-shot rate-limit probe.
- **Builder** — message templates, inline validation and resizable payload/frame
  preview; send auto-SecretBoxed, as raw bytes, or send-and-wait.
- **Stress** — grouped game/web controls, independent stop/restart, completed-run
  metrics and latency, detailed results and CSV file selection.
- **HTTP Login Load** — incremental simultaneous logins against a running HTTP
  server, using one account or a CSV of distinct existing accounts. Shows
  per-stage outcomes and exports redacted JSON; see [load guide](docs/HTTP_LOGIN_LOAD.md).
- **Scenarios** — editable message/delay/nested-loop blocks, distinct accounts,
  TCP/TLS, per-user Stop and detailed event CSV. See [scenario guide](docs/scenarios.md).
- **Quirks** — the server behaviour field guide (what each probe is for).

The window starts maximized. Builder, WebAPI and Stress use side-by-side
settings and output panes. Help and the activity log are collapsible so the
main panels keep more space. The log supports pause/resume, auto-scroll, copy
and clear with bounded batching during traffic bursts.

See [docs/tls.md](docs/tls.md) for TLS configuration and certificate validation,
[docs/ui.md](docs/ui.md) for UI behavior and Windows checks,
`docs/windows-e2e.md` for the full real-server E2E walkthrough and
`docs/usage.md` for the detailed manual (every harness flag, mock flag, tab,
CSV column and the troubleshooting table).
