# Desktop UI guide

The desktop client uses native .NET Framework 4.8 WinForms controls. Its seven
tabs include usage notes and share a light palette,
grouped forms and dark text/hex output. No UI framework or runtime package
was added. The receive path also serializes the login-to-encrypted-message
transition, fixing an initial-burst nonce race exposed by the GUI checks.
Wire formats and nonce stepping remain unchanged.

During login, the server can send encrypted home/event messages before the
login continuation has parsed the receive nonce from the authentication reply.
Those messages are parked. Previously a newly arriving message could overtake
the parked messages while they were being drained, consuming the wrong nonce
and reporting MAC failures. Publication, draining and live receive now use
one ordering gate. The roundtrip selftest includes a coordinated three-frame
regression that reproduced two MAC failures on the previous implementation.

## Using the dashboard

The window starts maximized within the available desktop area. Builder and
WebAPI place settings on the left and output on the right. Stress uses an
adjustable divider between settings and results. Only the settings
column scrolls when necessary. Each tab has a short summary and a **Help**
button to expand its longer instructions.

- **Connection:** choose **Direct TCP** or **TLS**, set the endpoint and
  credentials, then Connect or Log in. **TLS settings** accepts an expected
  certificate name and optional SHA256 certificate pin; see [TLS guide](tls.md).
  Switching transports changes the default port between 9339 and 19339 while
  preserving custom ports.
  Log in performs the handshake/authentication and connects first if needed.
  Status includes login outcome, duration, burst IDs, nonces and traffic.
  Keepalive and Visit home become available after login. Tokens are masked.
  Session details scroll within their card on short windows or when Help/log
  take more vertical space; the connection fields remain accessible.
- **WebAPI:** endpoint/account fields stay together; actions show their running
  state and HTTP result. The response history has Copy and Clear controls.
  Passwords are masked until explicitly revealed.
- **Builder:** choose a template, edit the fields and select a payload or
  plaintext-frame preview. Invalid values appear inline. Reset restores the
  selected template's defaults. Sends use an encoded snapshot of the values
  displayed at the click, so later edits cannot alter an in-flight message.
  For 10101 the preview contains inner fields; **Authenticate** performs the
  complete handshake and boxed login on a fresh TCP connection. Session/login
  controls share one busy state with the Connection tab. Raw send remains an
  explicit unwrapped-packet probe.
- **Stress:** configure Game socket and WebAPI independently. Settings scroll,
  and the divider adjusts space for results. Each run has its own Stop state
  and can be restarted. Elapsed time updates during a run; metrics and latency
  appear when the engine returns its summary. CSV Browse selects an optional
  output path without starting a test; leave it empty to skip CSV export.
- **HTTP Login Load:** target a running HTTP server with staged, concurrent
  logins. Repeat one existing account or import distinct credentials from CSV;
  see the [load guide](HTTP_LOGIN_LOAD.md) for the CSV format and limits. Stage
  results update as they finish; Stop closes in-flight connections and Export
  writes aggregate JSON without credentials. The action sends real logins and
  can replace pending game-login pairing for the test client's source IP.
- **Scenarios:** design message/delay/loop blocks, assign distinct accounts and
  execute concurrent TCP/TLS sessions. Designer and Run have separate large
  work areas. See [scenario guide](scenarios.md) for editing and cancellation.
- **Quirks:** the existing protocol reference remains available.

The shared log starts collapsed; **Show log** expands it and **Hide log**
returns that space to the main panel. It has Pause/Resume, Auto-scroll, Copy
and Clear. Ctrl+L clears it. Background logs enter a queue capped at 2,000 lines;
individual diagnostics and retained text are bounded too. The UI drains
batches every 250 ms. Queue overflow drops display lines and increments the
visible dropped count. Pausing affects display only. Test summaries/CSV do
not rely on the log and remain the source of result totals.

Actions read controls on the UI thread and move blocking network work to
workers. Busy controls prevent overlapping actions within a panel. Closing
stops refreshes and requests session/load-test shutdown; late UI updates are
guarded against disposal. Game Stop closes active sessions, including pending
TLS handshakes. Web Stop remains cooperative with in-flight HTTP timeouts.

## Build and run on Windows

```powershell
git pull --ff-only origin master
dotnet build HbsTestClient.sln -c Release
.\src\Hbs.TestClient\bin\Release\net48\Hbs.TestClient.exe
```

Use a Windows .NET 8 SDK for the solution build and the .NET Framework 4.8
runtime for the desktop executable. Linux can cross-compile this project;
the Windows control renderer and DPI behavior need Windows verification.

## Interaction checklist

1. Open each tab at the minimum window size, then maximize. Check scrolling,
   splitters, tab order and readable controls at 100%, 125% and 150% DPI.
2. Connect directly to the local mock or HBS, log in, send a keepalive and
   visit home. Repeat against a TLS-enabled HBS using its certificate name
   and pin or system trust. Confirm a wrong name/pin fails without fallback.
   Disconnect and reconnect; check button availability and displayed player IDs.
3. Enter invalid ports and IDs. Edit Builder ID/version to incomplete text,
   change a field, Reset, switch preview type and send. Errors must stay inline.
4. Exercise WebAPI requests and the 12-login probe against the mock. Check
   password reveal, response Copy/Clear and HTTP 429 reporting.
5. Run a small game and web test, stop just one, then restart it. Check elapsed
   state, completed totals, p95 and CSV. Try invalid numeric settings first.
6. Show/hide/pause/resume/clear the log during a mock test. Overflow must show a
   dropped-line count while completed engine results remain available.
7. Close during a pending connect, HTTP request or stress run; no late UI update
   should crash the application.

The existing crypto, framing, JSON and loopback mock E2E checks validate that
the protocol behavior still agrees with the independent Python mock. They do
not establish capacity of a live game server or replace the Windows checks.

## Verification of this update

Checked on 2026-10-28:

| Check | Result |
| --- | --- |
| Release solution cross-build with .NET SDK 8.0.426 | Passed, zero warnings and errors. |
| Harness `selftest all` | All five suites passed, including 98 scenario assertions, TLS policy, auth ordering and cancellation. |
| Python mock `--selftest` | Independent crypto and payload checks passed. |
| Harness `e2e --quiet` | Passed; decrypted bytes, nonce progression, HTTP and protocol probes agree. |
| Actual compiled HBS readers, writers and decoders | 625 contract assertions passed without starting listeners or a database. |
| WinForms under private Mono 6.12 + Xvfb | 77 layout, scenario editor, selector, certificate dialog, validation, progress and shutdown checks passed. |
| Actual HBS net48/Mono + disposable MongoDB, both game transports | Three distinct users completed different assigned scenarios with zero crypto failures. |
| Actual WinForms actions against that HBS | 91 direct-mode and 91 TLS-mode checks passed, with zero crypto failures. |
| Native Windows rendering and DPI | Requires the Windows interaction checklist above. |

The UI checks include maximum/minimum window sizes, larger result panes,
log visibility, invalid pins and closing during a real stalled TLS handshake.
Synthetic runner tasks exercise independent Stop/restart and completed result
rendering; they do not measure server capacity. Test certificates stay private
to the fixtures and are never installed into the machine trust store.

The real-server scenario UI runs exercised distinct account assignments,
encrypted login, Keepalive, Visit home and GoHome in nested loops, event CSV,
Stop selected user, Stop all, restart and application shutdown during a run.
Both transports used the final built scenario engine and UI. Isolated HBS and
MongoDB processes exited cleanly; read-only legacy Saves remained unchanged.
See [scenario verification](scenarios.md#implementation-and-validation).
