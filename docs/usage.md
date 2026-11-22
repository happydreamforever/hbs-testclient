# Usage Guide

Detailed manual for everything in this repo. For the short version see the
README; for the Windows real-server walkthrough see `windows-e2e.md`; for
*why* the tool works the way it does, open the **Quirks** tab of the WinForms
client — it documents every server behaviour this tool exploits.

---
## 1. What's in the box

| Piece | What it is | Where it runs |
|---|---|---|
| `src/Hbs.Core` | protocol library: crypto (server's own TweetNaCl code), login FSM, stress engines, WebAPI client, MiniJson | anywhere (netstandard2.0, zero NuGet) |
| `src/Hbs.Harness` | console tool: `selftest`, `e2e`, `login`, `stress`, `webstress` | Linux (this box, `/tmp/dotnet8/dotnet`) and Windows (.NET 8) |
| `src/Hbs.TestClient` | WinForms GUI with 7 tabs | Windows (net48 exe; only *compiles* on Linux) |
| `tools/mockserver.py` | stand-in server with **independent** Python crypto | anywhere with Python 3, stdlib only |

---
## 2. Building

### Linux (harness + mock; the GUI compiles but can't run)

```sh
/tmp/dotnet8/dotnet build HbsTestClient.sln -c Release
```

Outputs:

- `src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll`
- `src/Hbs.TestClient/bin/Release/net48/Hbs.TestClient.exe` (compile check only)

### Windows (GUI + harness)

```bat
dotnet build HbsTestClient.sln -c Release
```

Same paths. Run the exe directly; run the harness with
`dotnet src\Hbs.Harness\bin\Release\net8.0\Hbs.Harness.dll <command> …`.

---
## 3. The verification chain (run in this order)

Each step only means something if the previous one passed.

```sh
H=/tmp/dotnet8/dotnet
DLL=src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll

# 1. C# known-answer tests (vectors.json: x25519, secretbox, publicbox,
#    blake2b24, framing encode/decode, MiniJson, plus the quirk KATs —
#    MAC's last byte unchecked, PublicBox-never-fails)
$H $DLL selftest all

# 2. The SAME vectors through the independent Python implementation
python3 tools/mockserver.py --selftest

# 3. The core proof: spawns the mock, performs 3 full logins + all probes +
#    WebAPI traffic, then asserts the mock's decrypted report matches
#    byte-for-byte — two independent implementations agreeing on every
#    decrypted byte and nonce
$H $DLL e2e

# 4. Load vs the mock (start it with both servers first)
python3 tools/mockserver.py --api &
$H $DLL stress --host 127.0.0.1 -n 12
$H $DLL webstress --url http://127.0.0.1:8088 -n 25
kill %1
```

Expected:

```
selftest crypto: PASS
selftest framing: PASS
selftest json: PASS
selftest roundtrip: PASS
```
```
mockserver selftest: PASS (3 x25519, secretbox, 4 blake2b24, box roundtrip, server keypair)
```
```
e2e: PASS — C# client and Python mock agree on every decrypted byte and nonce
```

`selftest` also accepts a single suite: `selftest crypto|framing|json|roundtrip`.

`e2e` flags: `--python PATH` (interpreter, default `python3`/`$HBS_PYTHON`),
`--quiet` (only failures), `--keep-report` (leave the mock's JSON report on
disk instead of deleting it). Exit 0 = all assertions passed.

To compare with the actual compiled HBS implementation as well as the mock:

```sh
$H $DLL server-contracts --assembly /path/to/HBS.exe
```

This loads the supplied server assembly and calls its real readers, writers
and message decoders without starting HBS listeners or contacting MongoDB.
Keep the server's dependency DLLs beside its assembly. The check covers the
six built-in request schemas, integer/string/boolean/VInt encodings, selected
actual server reply encoders and fragmented receive handling. Custom messages
and arbitrary battle command bodies still require their specific schemas.

---
## 4. Harness reference

### 4.1 `login` — one diagnostic login

```sh
$H $DLL login --host 127.0.0.1 --port 9339 [--user ID] [--token T] [--minor 125]
```

| flag | default | meaning |
|---|---|---|
| `--host` / `--port` | 127.0.0.1 / 9339 | game socket |
| `--user` / `--token` | `0` / `""` | **credentials. `UserID <= 0` or empty token makes the server CREATE a real account** |
| `--minor` | `125` | version gate; anything else is rejected with 20103 code 8 |

Output: the login outcome (`LoggedIn playerId=…` / `AuthFailed code=…`),
the observed post-login burst IDs and any crypto sync warnings. Login
requires decrypted OwnHomeData (24101); other event messages continue
asynchronously, including sabotage cost 24377 and optional Trader 24111. Exit 0 iff `LoggedIn`.

Useful forms:

```sh
$H $DLL login --host SRV                       # fresh account (creates one!)
$H $DLL login --host SRV --user 100000 --token whatever   # any token works for a positive id
$H $DLL login --host SRV --minor 124           # must fail with code 8
```

### 4.2 `stress` — game-socket load

```sh
$H $DLL stress --host SRV [-n 200] [--ramp 25] [--concurrency 50]
               [--mode login|hold|keepalive] [--hold 10] [--ka 3000]
               [--user 100000 --token hbs-stress] [--csv s.csv]
               [--oversized] [--coalesced] [--create-accounts]
```

| flag | default | meaning |
|---|---|---|
| `-n` / `--sessions` | 50 | number of full login FSMs |
| `--ramp` | 25 | new sessions per second (0 = all at once) |
| `--concurrency` | sessions | semaphore cap on in-flight sessions |
| `--mode login` | | connect → login → record → disconnect |
| `--mode hold` | | login and hold the socket for `--hold` seconds (pool filling) |
| `--mode keepalive` | | login, then 10108 every `--ka` ms until `--hold` elapses |
| `--hold` | 10 | duration of hold/keepalive, **seconds** |
| `--user` / `--token` | 100000 / hbs-stress | fixed creds by default → **no accounts created** |
| `--create-accounts` | off | give each session `UserID = -1000000-i`, empty token → one real account per session. **Opt-in on purpose.** |
| `--oversized` | off | after login, one 10108 with a 2100-byte payload (crosses the server's 2048-byte SAEA buffer) |
| `--coalesced` | off | after login, two 10108 frames in ONE TCP write (nonce desync detector — both must be answered, recv nonce must advance twice) |
| `--csv` | none | per-session CSV (§7) |

Exit 0 iff at least one session succeeded.

**Reading the summary:**

```
attempted=12 connected=12 loggedIn=12 authFailed=0 transportFailed=0
timedOut=0 hung=0 cryptoFailed=0 rateLimited=0 bytesIn=… bytesOut=…
sessions/sec=… elapsed=…s
latency: min=… avg=… p50=… p95=… max=… count=…
```

| counter | healthy value | what it means when it rises |
|---|---|---|
| `loggedIn` | == attempted | full FSM including decrypted OwnHomeData |
| `authFailed` | 0 (with a real id) | version gate / server policy — check `--csv` detail column |
| `hung` | 0 | **TCP accepted but never answered 10100 → the server's SAEA pool (MaxOnlinePlayers+1) is exhausted.** Expected in hold mode once the pool is gone; this is the pool-size oracle |
| `cryptoFailed` | **always 0** | nonce desync — a nonzero value here is a real protocol bug |
| `timedOut` / `transportFailed` | 0 | refusals/timeouts, distinct from `hung` |

### 4.3 `webstress` — WebAPI load

```sh
$H $DLL webstress --url http://SRV:8088 [-n 50] [--workers 8]
                  [--endpoint login|register|players|player|alliances]
                  [--user NAME --pass PW] [--pace] [--csv w.csv]
```

| flag | default | meaning |
|---|---|---|
| `-n` / `--requests` | 50 | total requests |
| `--workers` | 8 | concurrent workers (ConnectionLimit is raised to match, so net48's per-host limit of 2 doesn't falsify latency) |
| `--endpoint login` | | POST /api/login with `--user/--pass` (if omitted: random `stress…` users) |
| `--endpoint register` | | POST /api/register with generated users (creates real accounts) |
| `--endpoint players` / `player` / `alliances` | | GET directory queries |
| `--pace` | off | once 429s start, pace to the 10/min/IP limit instead of hammering |
| `--csv` | none | per-request CSV (§7) |

`rateLimited` counts 429s **separately from failures** — with the server's
10/min/IP limiter, `attempted=25 rateLimited=15` means 10 ok + 15 rejected
and is a *clean* run. Exit 0 iff at least one request was attempted.

### 4.4 The three wire probes (any mode)

| probe | what is sent | what a healthy server does |
|---|---|---|
| `--oversized` | 10108 with a 2100-byte payload | accumulates TCP segments across its 2048-byte SAEA buffer and answers one 20108 |
| `--coalesced` | two complete 10108 frames in a single TCP write | answers **two** 20108s; recv nonce advances +2 twice (any desync → `cryptoFailed`) |
| valid fragmentation (e2e) | one valid encrypted 10108 split across two writes | retains the partial header/payload and answers once the frame is complete; TCP may coalesce the writes |

---
## 5. Mock server reference

```sh
python3 tools/mockserver.py [flags]
```

| flag | default | meaning |
|---|---|---|
| `--bind` / `--port` | 127.0.0.1 / 9339 | game socket |
| `--api` | off | also run the WebAPI server |
| `--api-port` | 8088 | WebAPI port |
| `--pool N` | 0 (unlimited) | answer only the first N sessions; accept but never answer beyond → reproduces **Hung** exactly |
| `--keep-partial` | on | compatibility flag; incomplete tails are always retained, matching current HBS |
| `--report FILE` | none | per-session JSON report (what `e2e` asserts against) |
| `--force-429` | off | every /api/register + /api/login returns 429 (limiter testing without waiting a minute) |
| `--selftest` | | run the Python crypto KATs against vectors.json and exit |
| `--vectors` | in-repo | path to vectors.json |
| `--quiet` | | suppress per-frame logging |

The mock implements the server's verified quirks **on purpose** — partial-frame
tail retention, +2-LE nonces, boxed 20103, `verify_16`'s unchecked 16th MAC
byte, PublicBox routing to the encrypt direction, IP pairing, NewUser on
`UserID<=0`, the 10/min/IP limiter. It exists so the C# client can be proven
against an independent implementation before touching the real server.

Example — demonstrate pool exhaustion without a real server:

```sh
python3 tools/mockserver.py --pool 5 &
$H $DLL stress -n 10 --mode hold --hold 15      # expect hung=5 loggedIn=5
```

---
## 6. WinForms client, tab by tab

### Connection
Fields: Host / Port / **UserID / UserToken / Minor version** (same rules as
§4.1 — `UserID 0` + empty token creates an account). Choose **Direct TCP**
or **TLS**; **TLS settings** provides the certificate name and optional SHA256
pin. Defaults switch between 9339 and 19339; custom ports are preserved.
See [TLS guide](tls.md) for certificate validation and CLI TLS flags. Buttons:

- **Connect** — opens the selected transport, including TLS
  negotiation when selected. It does not send 10100 yet.
- **Log in** — sends the 10100 handshake and 10101 authentication. Pressing
  Log in while disconnected connects first. Login result shows the outcome,
  player ID and duration; Login burst shows the post-login message IDs.
- **Send keepalive** — one 10108, waits for 20108, reports.
- **Visit home** — visits the logged-in player's home, waits
  for 24113 and reports the decrypted size.
- **Disconnect** — shuts the session down.

The Nonces row live-updates SNonce/RNonce prefixes and the crypto-failure
count (**must stay 0**); Counters shows frames/bytes both ways.
Only valid actions are enabled. Connection actions cannot overlap, and token
display is masked until **Show token** is selected.

### WebAPI
Base URL, username, password, then:

- **Register account** — POST /api/register; the returned playerId/passToken are kept,
  and the log reminds you the next *game* login from this IP will be paired
  to that account (IP pairing).
- **Log in** — POST /api/login; also seeds the pairing cache.
- **List players** — GET /api/players page 1.
- **Run 12-login probe** — 12 quick logins; the log says how many hit the 429
  wall (expect ≥2: the limit is 10/min/IP).

Each response shows HTTP status, duration and JSON in the response history.
Use **Copy** or **Clear** above it. Password display is masked by default.

### Builder
Pick a template (10100 / 10101 / 10108 / 14101 / 14102 / 14113 / Custom),
edit any field (the Commands field takes one `<id>,<hexbody>` per line), ID
and Version are editable too. The preview on the right re-encodes on every
keystroke and shows payload/frame sizes plus a bounded hex preview. Choose
payload or plaintext frame bytes with the preview selector. Encode
errors appear inline instead of a hex dump. Sending:

- **Send message** — the session's normal send path:
  plaintext before login, SecretBoxed after. This is the "well-behaved" send.
- **Authenticate** — shown for message 10101 on a fresh TCP session. The
  preview contains inner login fields only; this action uses `LoginAsync` to
  perform the handshake and add the required key/nonce/PublicBox wrapper.
  Normal session/authentication sends are disabled after login; reconnect first.
- **Send raw frame** — the complete encoded plaintext frame, untouched, one
  write. This is an explicit malformed-packet probe: raw authentication fields
  are unwrapped, and garbage trailers can poison the stream until reconnect.
- **Send & wait 3 s** — same as Send, then reports the first
  common reply (20100/20101/20103/20104/20108/20171/24101/24113/24130/24166/
  24311/24351/24352/24353/24411) with its decrypted size.
- **Reset fields** — restore the template defaults.

Everything the session receives is logged to the shared log at the bottom.
Invalid ID/version/field edits appear inline and disable sending until fixed.
Each send captures the current encoded bytes before starting network work.

### Stress
Two sub-tabs mirror §4.2/§4.3 with grouped settings, CSV file selection and
separate **Run** / **Stop** controls. Each transport has its own cancellation
source, so stopping a game run does not stop a web run, and later runs work.
In-flight work may finish its current step before stopping.

Run state and elapsed time update while running. Attempted, succeeded,
failures, p95 latency and detailed summaries are **completed-run results**;
the core engines do not publish live totals. Invalid inputs appear inline.
Settings on the left scroll independently from the result area on the right;
the divider adjusts their widths. Game stress has its own Direct TCP/TLS
selector and certificate settings. WebAPI transport follows its HTTP/HTTPS URL.

### Scenarios

Use the Scenarios tab for custom message sequences across distinct accounts.
Its Designer supports typed messages, expected replies, delays and nested
loops. Run assigns accounts to scenarios, selects TCP/TLS, concurrency and
ramp, and displays per-user progress. Stop selected user and Stop all cancel
owned sessions. JSON stores definitions; CSV imports account assignments and
exports detailed events. See [the complete scenario guide](scenarios.md).

### Shared activity log

The log starts collapsed; use **Show log / Hide log** to change its visibility.
**Pause/Resume**, **Auto-scroll**,
**Copy** and **Clear** control the display; Ctrl+L clears it. Logging is batched
through a bounded queue so a traffic burst does not post a UI event per line.
The toolbar shows queued and dropped display lines. Pausing does not pause
network traffic; sufficiently long pauses or bursts can drop log lines.
Completed summaries and CSV results come from the test engines, independently
of the display log. See [UI guide](ui.md) for the Windows interaction checklist.

### Quirks
The 16-entry field guide of verified server behaviours (framing, login
crypto, crypto oddities, account/pairing, WebAPI) and what each probe is
for. If a result anywhere in this tool surprises you, start there.

---
## 7. CSV format

Both stress tools write RFC-4180 CSV (CRLF, quoted where needed):

```
index,kind,outcome,connect_ms,request_ms,total_ms,bytes_in,bytes_out,status,detail
7,game:LoginOnly,LoggedIn,3.412,118.902,122.401,462,257,0,playerId=100013
12,web:login,RateLimited,0,44.71,44.71,69,0,429,429
```

- `connect_ms` — TCP connection plus TLS handshake when enabled; `request_ms` — the login/request round-trip;
  `total_ms` — the whole session.
- `outcome` — `LoggedIn`, `AuthFailed`, `Hung`, `TimedOut`, `ConnectFailed`,
  `Exception` (game) / `Ok`, `RateLimited`, `TransportError`, `Http<status>`
  (web).
- `status` — HTTP status for web rows, 0 for game rows.
- `detail` — playerId, error code + reason, or the exception message.

`.gitignore` already excludes `stress-*.csv` in the repo root.

---
## 8. Troubleshooting

| symptom | diagnosis |
|---|---|
| `hung` in stress, connections succeed | TCP was accepted but the handshake stayed silent. Check server pool/admission, queues and blocked work; lower offered load while diagnosing. This result alone cannot identify the bottleneck. |
| `cryptoFailed > 0` | nonce desync. Reproduce with `--coalesced`, then `e2e` to see which side diverges (the mock's report shows the expected nonces) |
| everything logs in with any password | that's the server: tokens aren't validated for positive ids (Quirks 13). Only /api/login checks passwords |
| stress created hundreds of accounts | someone passed `--user 0`/`--create-accounts`. Defaults are safe; accounts must be cleaned server-side |
| all requests 429 after a minute of testing | the 10/min/IP limiter — expected. Use `--pace`, `--force-429` on the mock, or wait out the window |
| `20103 code=8` | version gate: send `--minor 125` (or fix the Minor version box) |
| Builder preview says ENCODE ERROR | a field doesn't parse (int/bool/hex). The error names the offending value; Commands fields want `<id>,<hexbody>` per line |
| e2e fails after a mock change | regenerate expectations: read the mock's `--report` JSON (keep it with `--keep-report`) — `e2e` prints the exact key that disagreed |

## 9. Actual HBS codec comparison, 2026-10-28

Compared with `HBS_src` branch `feat/mongodb-only-persistence`, commit
`4103112a749b1dbbe698299625d052ef4d817b1a`. The server source was unchanged.

The comparison corrected several assumptions that mock-only tests missed:

- `14102` carries a strict boolean `BattleEnded`, followed by the command count.
- `10101` requires its special key/nonce/PublicBox envelope. Builder now uses
  `LoginAsync` for Authenticate; generic `SendFrame(10101, ...)` rejects misuse.
- `20104` and boxed `20103` prefix `RNonce(24) + clientPK(32)`, then the body.
  The auth-failure decoder also reads the final `RemainingTime` integer.
- The mock now reads all 14 login fields, including the two unused strings,
  and tests distinct Unicode values so field shifts cannot hide behind blanks.
- Current HBS retains partial headers and payloads. The mock and valid
  fragmentation checks now follow `Token.KeepTail`; garbage is not discarded.
- Invalid frame sizes/IDs/versions are rejected before consuming a send nonce.
  Login observers see an authenticated session before sending replies, and
  burst collection waits for the received home-frame callback to finish.

The Release build and C#/Python/mock checks pass. The optional
`server-contracts` command passes **625 assertions against the actual HBS
assembly**. An isolated exact net48 HBS process running under Mono 6.12 with
its own MongoDB passed **20 end-to-end assertions**: version rejection, fresh
and existing login, encrypted keepalive, fragmented handshake, `14102` with an
independent READY notification, GoHome, VisitHome and WebAPI registration/login.
All listeners and data belonged to private test fixtures.
The actual WinForms client also passed **64 checks against that real HBS**
under Mono/Xvfb, including Builder authentication, shared-session action
ordering and zero MAC failures. These are protocol/interaction checks;
native Windows rendering and DPI still require Windows verification.

Coverage includes framing, valid scalar encodings, login crypto and the six
built-in request schemas. `Custom` bodies and individual battle-command bodies
need their own server decoder schemas. Home/base/replay responses are decrypted
and delivered as raw payload bytes; their complete gameplay structures are not
decoded by this test client. The server reader is also more permissive about
some truncated inputs; the test client's bounds checks intentionally reject them.
