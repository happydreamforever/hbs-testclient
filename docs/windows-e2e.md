# Real-server E2E from Windows

The full verification chain runs on Linux (steps 1–4 in the README — all
against the mock). This is step 5: point everything at the **live HBS
server**. Do this from the Windows box the server normally sees.

## 0. What you need

- This repo copied to the Windows machine (or a shared drive).
- .NET 8 SDK (for the harness) — only needed for the console parts.
- The server's host, game port (default **9339**) and API port (**8088**).
- Server source checked out (`HBS_src`) if you want to cross-check anything
  on the Quirks tab live.

## 1. Build

```bat
dotnet build HbsTestClient.sln -c Release
```

Outputs:

- `src\Hbs.TestClient\bin\Release\net48\Hbs.TestClient.exe` — the UI
- `src\Hbs.Harness\bin\Release\net8.0\Hbs.Harness.dll` — the console tool

(Sanity: `Hbs.Harness.dll selftest all` must print all suites PASS before
touching the real server.)

## 2. First contact — console

```bat
dotnet src\Hbs.Harness\bin\Release\net8.0\Hbs.Harness.dll login --host SERVER --user 0 --token ""
```

…i.e. the `login` command with `--user 0 --token ""` **creates one real
account** and prints the burst ids. Expect:

```
outcome: LoggedIn playerId=...
burst: 24411,24101,24311,24351,24352,20171,24130,24166,24353
```

Version-gate check (should be rejected with code 8, boxed):

```
... login --host SERVER --minor 124
```

Expected: `code=8` / `AuthFailed`.

## 3. Load — console

**Read this first:** the server creates a REAL account whenever
`UserID <= 0` or the token is empty. The stress defaults use a fixed
positive id + token (`--user 100000 --token hbs-stress` by default), so a
plain run creates nothing. Only pass `--create-accounts` when you actually
want one account per session.

```bat
:: 200 logins, ramped, per-session CSV — no accounts created
dotnet ...dll stress --host SERVER -n 200 --ramp 25 --concurrency 50 --csv game.csv

:: fill the SAEA pool: 50 held sockets -> expect HUNG once pool is gone
dotnet ...dll stress --host SERVER -n 60 --mode hold --hold 60 --csv pool.csv

:: WebAPI: 50 requests, 429s counted separately; --pace paces to the limit
dotnet ...dll webstress --url http://SERVER:8088 -n 50 --workers 8 --csv web.csv
```

What to look for in the summaries:

| counter | meaning |
|---|---|
| `LoggedIn` | full FSM including the post-login burst |
| `Hung` | TCP accepted, never answered → SAEA pool exhausted (NOT a crash) |
| `CryptoFailed` | nonce desync — must stay 0 (coalesced probe exercises it) |
| `RateLimited` | 429s from the 10/min/IP limiter (web only) |

## 4. The UI

1. `Hbs.TestClient.exe` → **Connection** tab: host/port → Connect → Login.
   The Burst/Nonces/Counters rows should mirror the console output above.
2. **WebAPI** tab: register + login once — this seeds the server's
   IP-pairing cache — then Connection → Login again: you are now paired to
   the WebAPI account regardless of the credentials in the boxes (quirk 11).
3. **Builder** tab: pick 14113 (visit home), send, watch the reply in the
   log; try "Send as raw bytes" with a trailer to see the drain-point
   discard eat it.
4. **Stress** tab: same runs as §3 with live counters; leave
   "Create an account per session" UNCHECKED unless you mean it.

## 5. Pass criteria

- `login`: `LoggedIn` + the 9-message burst in the documented order.
- `--minor 124`: `AuthFailed`, code 8.
- `stress` login mode: `LoggedIn == N`, `CryptoFailed == 0`,
  `Hung` rises to the pool deficit in hold mode.
- `webstress`: `RateLimited` counted, no transport errors (a 429 storm is
  fine, resets are not).
- The WinForms client stays usable through all of the above.

## 6. Clean-up

Sessions closed by the tools themselves. Held sockets die with the process.
Account creation (opt-in) can't be undone by the tool — that is a server
database matter.
