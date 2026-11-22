# HTTP login load testing: implementation and file map

Date: 2026-11-22. The Windows desktop test targets a running HTTP server using
existing username/password accounts. A separate Linux fixture runs the actual
HBS HTTP implementation against a disposable MongoDB. The test is HTTP login
only; it does not measure game sessions or gameplay.

Paths and line numbers below are relative to the named repository and refer to
this version of the files. The accompanying issue copy is at
`/home/dev/codes/boom/workspace/issues/11.21/boom-net/HTTP_LOGIN_LOAD_UI.md`.

## hbs-testclient changes

Repository: `/home/dev/codes/boom/workspace/hbs-testclient`.

| File and line | Change |
| --- | --- |
| `src/Hbs.TestClient/MainForm.cs:33`, `:57`, `:63`, `:88`, `:205`, `:295` | Create the **HTTP Login Load** tab, refresh and stop it with the main window, and add tab help. |
| `src/Hbs.TestClient/Panels/HttpLoginLoadPanel.cs:58` | Build the target URL, stage, deadlines, account mode, Run/Stop and results controls. |
| `src/Hbs.TestClient/Panels/HttpLoginLoadPanel.cs:151` | Import existing account CSVs; switch between distinct CSV accounts and one repeated account. |
| `src/Hbs.TestClient/Panels/HttpLoginLoadPanel.cs:183` | Validate inputs and run the direct test in the background. |
| `src/Hbs.TestClient/Panels/HttpLoginLoadPanel.cs:249`, `:259`, `:267` | Display each stage, cancel in-flight work and export aggregate JSON without credentials. |
| `src/Hbs.TestClient/Hbs.TestClient.csproj:7` | Prefer a 64-bit process on 64-bit Windows for larger connection tests. |
| `src/Hbs.TestClient/Panels/WebApiPanel.cs:68`, `StressPanel.cs:144`, `QuirksPanel.cs:83` | Correct rate-probe, optional pacing and current rate-limit help text. |
| `src/Hbs.Core/Stress/HttpLoginBurst.cs:28` | Parse quoted `username,password[,playerId[,passToken]]` CSV rows and reject duplicate usernames. |
| `src/Hbs.Core/Stress/HttpLoginBurst.cs:145`, `:183`, `:204` | Define redacted aggregate reports, validate increasing stage sizes and run stages sequentially. |
| `src/Hbs.Core/Stress/HttpLoginBurst.cs:287`, `:361`, `:377`, `:414` | Pre-open TCP/TLS connections, check client memory headroom, send logins and enforce connection/response deadlines. |
| `src/Hbs.Core/Stress/HttpLoginBurst.cs:467`, `:535` | Parse HTTP responses including content-length and chunked bodies, with a size limit. |
| `src/Hbs.Harness/Program.cs:38`, `:174`, `:185` | Expose `http-login-load` for headless use and connect the direct engine regression suite to `selftest`. |
| `src/Hbs.Harness/HttpLoginLoadTests.cs:17` | Loopback tests cover CSV input, staged connections, chunked responses, bad credentials, wrong identity, timeouts, cancellation and redacted export. |
| `tools/http_login_load.py:68`, `:102`, `:212`, `:244` | Existing isolated fixture: resource preflight, staged login bursts, synthetic account seeding and process lifecycle. |
| `tools/http-load-host/Program.cs:9`, `HttpLoadHost.csproj:1` | HTTP-only host loads the compiled production HBS classes and refuses non-loopback fixture configuration. |
| `docs/HTTP_LOGIN_LOAD.md:1` | User instructions, CSV format, direct and isolated test behavior, limits and recorded results. |
| `docs/http-login-accounts.example.csv:1` | Placeholder CSV format; it does not contain real accounts. |
| `docs/http-login-load-results.json:1` | Sanitized historical and new direct-engine measurements. |
| `README.md:1`, `docs/ui.md:1`, `docs/usage.md:1` | Link and describe the added UI and test mode. |

## HBS_src server changes from the load investigation

Repository: `/home/dev/codes/boom/workspace/HBS_src`. Server commit `bde0b0e` was pushed to `feat/server-friends`.

| File and line | Change |
| --- | --- |
| `UCS.WebAPI/API.cs:193`, `:216`, `:493` | Read HTTP requests asynchronously with a 15-second read deadline; cap request size at 1 MiB and avoid repeated full-buffer copies while reading. |
| `UCS.WebAPI/AuthService.cs:15`, `:50` | Remove the former combined 10-per-IP-per-minute login/registration limiter. |
| `UCS.Helpers/RateLimiter.cs` | Deleted the unused limiter class. |
| `UCS.WebAPI/AuthService.cs:108` | Use the player-pair validity check and clear provisioning state only when it was pending. |
| `UCS.Database/GameStateStore.cs:259` | Validate normal inline BSON player pairs with a small MongoDB projection; legacy and chunked records use the existing full integrity path. |
| `UCS.Database/AuthMongoRepository.cs:29`, `:150`; `UCS.Database/AuthRepository.cs:15` | Carry the provisioning-pending flag through registration/login and avoid a redundant completion write for established accounts. |
| `UCS.Helpers/PendingLoginCache.cs:16`, `:38` | Periodically remove expired pending-login entries without deleting newer replacements. The cache is still IP-based. |
| `tests/MongoPersistence.Tests/Program.cs:155`, `:286`, `:390`; `ScalingChecks.cs:49` | Check repeated same-IP authentication, expired cache cleanup, invalid/legacy/chunked player state and established-login database operations. |
| `tests/smoke_dotnet.py:103`, `:241` | Exercise fragmented/oversized HTTP and repeated same-IP login/registration requests against an isolated full server. |
| `Login-Register-Help.md:1` | Mark the historical guide and describe the current lack of an application auth limiter. |

The old `WebApiAuthRequestsPerMinute` setting is no longer used. These changes
have not redesigned the IP-only HTTP-to-game login handoff.

## Direct Windows UI working logic

1. Enter the running server's HTTP/HTTPS base URL and increasing stage sizes.
   HTTPS uses the operating system's normal certificate and hostname checks.
2. Select one existing HTTP account to repeat, or import a CSV of distinct
   accounts. Game player IDs and game tokens alone are not HTTP passwords.
   The client never creates or deletes accounts in this mode.
3. Before each stage, the engine opens the requested number of TCP/TLS
   connections. It reports the number actually connected and then sends one
   `POST /api/login` on each connection. A separate connection deadline applies.
4. For every HTTP 200 response, it verifies the returned username, positive
   player ID and nonempty token; supplied expected IDs/tokens must also match.
   Other HTTP statuses, connection errors, wrong identities and response
   timeouts are counted separately. The per-request response deadline starts
   when its request is sent.
5. A stage passes only when all requested connections opened and every login
   succeeded before its deadline. Successful-response p50/p95/p99 and burst,
   connect and send durations are recorded. By default, the first failed stage
   stops the run; an option continues. Stop closes owned client connections.
6. Export writes aggregate JSON only. The imported account CSV itself contains
   plaintext passwords; keep it private. Successful logins affect last-login
   state and the existing pending IP pairing on the selected server.

A single generator uses one source IP and is limited by its ephemeral port
range and memory. Stages above 60,000 are refused, and a conservative client
memory preflight may mark smaller stages **not attempted**. A million
simultaneous connections require distributed generators and are not established
by this UI or by the local test results.

## Isolated fixture working logic

`tools/http_login_load.py` starts its own loopback-only `mongod` and HTTP-only
host, seeds synthetic users with 100,000-iteration PBKDF2 hashes and starting
player data, and tests the actual compiled HBS authentication code. It can use
one or distinct loopback source IPs, optionally test slow/incomplete requests,
checks memory/file-descriptor limits, saves JSON and stops only its own child
processes. It does not use the configured or live game database.

## Verification performed

- Release solution cross-build using .NET SDK 8.0.404: passed without warnings.
- `selftest all`, independent Python mock selftest and the existing mock E2E:
  passed; the direct login suite includes timeout and cancellation cases.
- WinForms interaction checks under a private Mono/Xvfb preview: passed for tab
  visibility, masked password, CSV mode controls, validation, a two-stage loopback
  run, redacted export and stopping an in-flight request. Native Windows/DPI
  rendering has not been verified here.
- A later scenario-suite rerun intermittently failed its existing peer-EOF
  classification assertion. The same failure was reproduced on the unchanged
  client revision (one of five runs); no scenario code was changed here.
- HBS MongoDB regression: 762 assertions passed. Full HBS startup/game
  handshake/HTTP auth smoke test passed with disposable MongoDB.
- Final direct engine against the real HBS HTTP code in a local fixture: 700 of
  700 passed; at 1,000, all connections opened, 815 passed and 185 timed out at
  a 15-second deadline. The .NET 8 Linux harness used the same shared engine as
  the net48 Windows UI. These are single shared-host samples, not production
  capacity claims; one million was not attempted.
