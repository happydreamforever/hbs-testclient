# Desktop UI guide

The desktop client uses native .NET Framework 4.8 WinForms controls. It keeps
the five existing tabs and their usage notes, with a shared light palette,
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

- **Connection:** set the endpoint and credentials, then Connect TCP or Log in.
  Log in performs the handshake/authentication and connects first if needed.
  Status includes login outcome, duration, burst IDs, nonces and traffic.
  Keepalive and Visit home become available after login. Tokens are masked.
- **WebAPI:** endpoint/account fields stay together; actions show their running
  state and HTTP result. The response history has Copy and Clear controls.
  Passwords are masked until explicitly revealed.
- **Builder:** choose a template, edit the fields and select a payload or
  plaintext-frame preview. Invalid values appear inline. Reset restores the
  selected template's defaults. Sends use an encoded snapshot of the values
  displayed at the click, so later edits cannot alter an in-flight message.
- **Stress:** configure Game socket and WebAPI independently. Settings scroll,
  and the divider adjusts space for results. Each run has its own Stop state
  and can be restarted. Elapsed time updates during a run; metrics and latency
  appear when the engine returns its summary. CSV Browse selects an optional
  output path without starting a test; leave it empty to skip CSV export.
- **Quirks:** the existing protocol reference remains available.

The shared log has a draggable divider, Pause/Resume, Auto-scroll, Copy and
Clear. Ctrl+L clears it. Background logs enter a queue capped at 2,000 lines;
individual diagnostics and retained text are bounded too. The UI drains
batches every 250 ms. Queue overflow drops display lines and increments the
visible dropped count. Pausing affects display only. Test summaries/CSV do
not rely on the log and remain the source of result totals.

Actions read controls on the UI thread and move blocking network work to
workers. Busy controls prevent overlapping actions within a panel. Closing
stops refreshes and requests session/load-test shutdown; late UI updates are
guarded against disposal. Stop remains cooperative: an in-flight connection
or HTTP request can take until its existing timeout to finish.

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
2. Connect to the local mock, log in, send a keepalive and visit home. Disconnect
   and reconnect. Check button availability and the displayed player/burst IDs.
3. Enter invalid ports and IDs. Edit Builder ID/version to incomplete text,
   change a field, Reset, switch preview type and send. Errors must stay inline.
4. Exercise WebAPI requests and the 12-login probe against the mock. Check
   password reveal, response Copy/Clear and HTTP 429 reporting.
5. Run a small game and web test, stop just one, then restart it. Check elapsed
   state, completed totals, p95 and CSV. Try invalid numeric settings first.
6. Resize/pause/resume/clear the log during a mock test. Overflow must show a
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
| Harness `selftest all` | All four suites passed, including the receive-order regression. |
| Python mock `--selftest` | Independent crypto checks passed. |
| Harness `e2e --quiet` | Passed; decrypted bytes, nonce progression, HTTP and protocol probes agree. |
| Actual WinForms under private Mono 6.12 + Xvfb | 54 checks passed, including real UI button requests to an isolated loopback mock. |
| Native Windows rendering and DPI | Requires the Windows interaction checklist above. |

The GUI checks exercised login with the initial home burst and zero MAC
failures, keepalive, visiting home, Builder send-and-wait, WebAPI register/login,
input validation, template rebuilding, normal/minimum window layouts,
independent Stop/restart and shutdown. The Stop/restart checks used controlled
runner tasks; they do not measure live-server load capacity. All mock traffic
was local, and the owned mock processes were stopped afterward.
