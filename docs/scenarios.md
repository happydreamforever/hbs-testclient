# Multi-user message scenarios

Scenarios run custom message sequences for distinct existing HBS accounts.
Each account logs in through the normal game handshake, executes its assigned
scenario in order, and disconnects. Accounts run concurrently with a selected
concurrency limit and login ramp. The interactive Connection/Builder session
and Stress runs remain separate from scenario-owned sessions.

## Build and open

```powershell
git pull --ff-only origin master
dotnet build HbsTestClient.sln -c Release
.\src\Hbs.TestClient\bin\Release\net48\Hbs.TestClient.exe
```

Open **Scenarios**. The Designer and Run views keep the block editor and user
results in large work areas. No server update is required for scenario
execution; TLS requires the server's TLS listener to be enabled.

## Blocks and message fields

A project contains multiple named scenarios. A scenario is an ordered list of
blocks. Loops contain their own ordered child blocks and can be nested.

| Block | Behavior |
| --- | --- |
| Send | Encodes typed fields using the selected message template and sends through the user's logged-in game session. An optional expected reply ID adds a bounded response wait. |
| Delay | Waits for the specified milliseconds; Stop interrupts it. |
| Loop | Repeats its child blocks by count or duration. A named loop with a count of one also groups related messages. |

For a Send block, choose a built-in template or Custom, edit its ID/version
and field values, then set the expected reply and timeout when needed. An
expected reply ID of zero means send without waiting. The Send timeout bounds
both a stalled write and the response wait. Authentication and
SessionRequest belong to connection setup and cannot be ordinary Send blocks.

Timed loops finish their current iteration before checking whether another
iteration may start. Stop interrupts an in-flight wait or delay. When a duration
is positive, it takes precedence over the repeat count.

The editor supports adding, duplicating, deleting and reordering blocks.
Select a loop to add child blocks. Load/Save persists the scenario project as
JSON. Account credentials are kept out of the project JSON.

Field values support these variables:

| Variable | Value |
| --- | --- |
| `${playerId}` | The assigned and verified logged-in player ID. |
| `${userIndex}` | The account's one-based position in the selected run. |
| `${iteration}` | The current loop's one-based iteration; the innermost loop supplies the value when loops are nested. |

Unknown variables and invalid field ranges fail validation. Variables supply
field values; they do not compute game state. Building IDs, ticks, checksums
and command bodies still need values appropriate to each player and action.
The 14102 Commands field uses the existing `commandId,hexBody` format.

## Accounts and transport

Import account CSV or enter account rows in the Run view. Select the accounts
to run and assign a scenario to each one. For example:

```csv
playerId,token
100001,REPLACE_WITH_FIRST_TOKEN
100002,REPLACE_WITH_SECOND_TOKEN
100003,REPLACE_WITH_THIRD_TOKEN
```

An optional third `scenario` column assigns different named scenarios. Desktop
imports append accounts and reject IDs already listed. Remove unwanted rows
before importing the same IDs again. If loading another project leaves an
assignment unknown, choose a valid scenario before running.
CSV quoting supports commas and quotes inside values. Use existing positive
player IDs with nonempty tokens; duplicate selected IDs are rejected before
connecting. Running scenarios does not automatically create accounts.

HBS closes the older connection when the same account logs in again. Avoid
using an account already connected in the game, Builder or another test run.
The runner checks the returned login player ID against its assigned account:
server HTTP/IP pairing can override submitted game credentials, so an identity
mismatch stops that user's run before any scenario message is sent.

Choose Direct TCP or TLS, the host/port, concurrency and login ramp. A ramp of
zero starts users without pacing, subject to the concurrency limit. TLS uses
the same certificate-name and optional SHA256 pin policy as the Connection
and Stress panels. See [TLS setup](tls.md). Settings are captured when starting;
edits cannot change an active run.

## Run and inspect results

**Run** starts the enabled accounts. **Stop selected user** cancels that
account while other accounts continue. **Stop all** cancels the whole run.
Closing the application also cancels its owned sessions. Queued users and
pending connection setup, response waits and delays honor cancellation.

The user grid shows the current scenario/block and progress. Completed
results retain each user's outcome, message/step/loop counts, timeouts,
crypto failures and elapsed time. Optional event CSV records step outcomes
and latency while the run executes. Credentials are never event CSV columns.
The activity log and live grid coalesce display updates; event CSV is the
source for detailed per-step records.

A response timeout or message failure stops the affected user. Other users
continue. Commands are not automatically retried: a missing response cannot
establish that a state-changing action was not applied.

Reply waits register before sending and ignore earlier backlog frames.
Each user's scenario has one ordered message queue, with no background
keepalive competing for its expected replies. Matching is by message ID:
the HBS protocol does not provide a general request-correlation ID for every
message, so an unrelated new push with the same ID cannot always be
semantically distinguished from a reply.

## Console runner

Generate the example project, then run it with an existing account CSV:

```powershell
dotnet src\Hbs.Harness\bin\Release\net8.0\Hbs.Harness.dll scenario-example --out scenario.json
dotnet src\Hbs.Harness\bin\Release\net8.0\Hbs.Harness.dll scenario --file scenario.json --accounts users.csv --host 127.0.0.1 --port 9339 --concurrency 3 --ramp 3 --csv scenario-events.csv
```

For TLS, select the TLS port and add `--tls`, with `--tls-name` and `--tls-pin`
when required. Ctrl+C cancels the run. The CLI reports a failing exit code
when users fail, so it can be used in automated checks.

## JSON format and limits

The editor writes version 1 project JSON. For example, a small heartbeat
scenario can be written as:

```json
{
  "version": 1,
  "scenarios": [{
    "name": "Heartbeat",
    "steps": [{
      "name": "Repeat heartbeat", "kind": "Loop", "repeatCount": 20,
      "children": [
        {"name": "Keepalive", "kind": "Send", "messageId": 10108,
         "version": 1, "expectedReplyId": 20108, "timeoutMs": 3000,
         "fields": []},
        {"name": "Pause", "kind": "Delay", "delayMs": 1000}
      ]
    }]
  }]
}
```

Send fields use `name`, `type` and `textValue`, for example
`{"name":"PlayerID","type":"Int64","textValue":"${playerId}"}`.
A timed Loop uses `durationMs`; its repeat count is ignored. Scenario names
and assignments match exactly, including case.

Validation bounds project JSON/CSV input to 8,388,608 characters, project
nodes to 4,096, scenario definitions to 128, nested loops to eight levels and
selected accounts to 10,000. Encoded payload plus encryption tag is limited
to 1 MiB. The default runtime action budget is 100,000 per user, configurable
up to 1,000,000. Actions include loop entries, sends and delays; completed
step counts include sends and delays, while loop iterations have their own
counter. Timed loops also obey the runtime action budget. These bounds do not
establish the target server's capacity.

## Implementation and validation

The scenario engine lives in `src/Hbs.Core/Scenarios`; the desktop editor and
runner live in `ScenariosPanel`. The console command and scenario self-tests
live in `src/Hbs.Harness`. The engine reuses the existing `MessageTemplate`
encoder and `GameSession` login, framing, crypto and TCP/TLS transports.

Verified on 2026-10-28:

| Check | Result |
| --- | --- |
| Release solution build with .NET SDK 8.0.426 | Zero warnings and errors. |
| Harness `selftest all` | All five suites passed; the scenario suite passed 98 assertions using private TCP/TLS peers. |
| Independent Python crypto checks and mock E2E | Passed. |
| Actual HBS readers/writers/decoders | 625 contract assertions passed. |
| WinForms layout/editor/input/progress/shutdown | 77 checks passed under private Mono 6.12 + Xvfb. |
| Actual HBS net48/Mono with disposable MongoDB | Three distinct existing accounts completed different assigned scenarios over TCP and TLS; 14 checks passed, including nested counts, identities and zero crypto failures. |
| Actual CLI runs | Both TCP and TLS scenario commands passed against that HBS instance. |
| Actual WinForms runs | 91 checks passed per transport, including nested loops, per-user/all Stop, restart, CSV and closing during an active run. |

The isolated suite covers stale-backlog exclusion, exclusive reply ownership,
reply timeout/failure isolation, identity mismatches, nested/timed loops,
strict JSON/CSV validation, snapshots, cancellation of queued/ramping users,
per-user cancellation and action budgets. A peer that stops reading 512 KiB
messages confirms the 250 ms per-Send deadline closes that user's transport,
records one timeout and lets another user complete.

The GUI checks include masked token editing and a 201-user synthetic progress
burst that exercises coalescing, the 200-user UI-tick budget, fairness and old
run callback rejection. This synthetic display check is separate from the
three-account functional server tests.

All live test traffic used private loopback listeners and a disposable MongoDB.
Owned HBS and MongoDB processes exited with code 0; the fixture's read-only
legacy Saves were unchanged. No production data or machine trust store was
modified. Native Windows rendering/DPI remains part of the [Windows UI
checklist](ui.md).
