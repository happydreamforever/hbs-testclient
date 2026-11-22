# HTTP login load tests

The desktop **HTTP Login Load** tab sends requests directly to a running
server, using existing HTTP accounts. The separate Linux fixture below starts
an isolated copy of HBS and a disposable MongoDB with synthetic accounts.

## Test a running server from the Windows UI

1. Open **HTTP Login Load** and enter the HTTP or HTTPS base URL, for example
   `http://server:8088`. HTTPS uses normal Windows certificate and hostname
   validation.
2. Choose **One existing account (repeated)** and enter its username/password,
   or choose **Distinct accounts from CSV** and import a file such as
   [http-login-accounts.example.csv](http-login-accounts.example.csv).
   The example contains placeholders; replace them with existing credentials.
   CSV rows are `username,password[,playerId[,passToken]]`, with an optional
   header. If given, the player ID and token must match the login response.
3. Enter increasing stage sizes and response/connect deadlines, then click
   **Run login test**. The default stages are `1,100,250,500,700,1000`.
   **Stop** cancels in-flight connections; completed stages remain exportable.
4. Each row shows requested connections, connections established before the
   burst, successful logins, failures, successful-response p95 and burst time.
   The details show outcome counts and connection/send times. **Export JSON**
   writes aggregate results without account names, passwords, tokens or bodies.

CSV mode requires at least as many distinct accounts as the largest stage.
Repeated-account mode measures concurrent requests for one account, not
distinct users. These must be HTTP username/password accounts; game player IDs
and game tokens alone cannot replace the HTTP password. The CSV contains plaintext credentials: keep it private and
use HTTPS when the target provides it. Each successful request updates the
running server's login state and may replace its pending IP-based game login;
use test accounts and a suitable test server. This mode does not create users
and does not test the subsequent game login or gameplay.

One generator uses one source IP and is limited by its ephemeral TCP ports,
memory and operating-system limits; the UI caps a stage at 60,000 and may
refuse an unsafe memory estimate. An unattempted stage is not a server failure.
One million simultaneous connections require multiple load generators and a
suitably sized deployment. The 15-second deadline applies to each complete
response after sending; connection establishment has a separate deadline.

The same engine is also available headlessly after building the solution:

```sh
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll http-login-load \
  --url http://server:8088 --accounts accounts.csv \
  --stages 1,100,250,500,700,1000 --timeout 15 --output results.json
```

Use `--repeat-first` to reuse the CSV's first account and `--continue` to try
later stages after a failure. The CLI returns nonzero if a requested stage did
not pass. It does not create accounts or print credentials.

### Direct engine verification

On 2026-11-22, the shared direct-login engine ran from the .NET 8 harness on
Linux against the actual HBS HTTP code and a disposable local MongoDB, using
distinct synthetic accounts from one IP. At a 15-second deadline, stages
through 700 passed; at 1,000, all connections opened, 815 logins succeeded and
185 timed out. The UI uses the same shared engine on .NET Framework 4.8, but
this shared-host Linux run is not a measurement of a Windows machine or a
remote deployment. Details are saved in [the results](http-login-load-results.json).

## Isolated Linux fixture

`tools/http_login_load.py` measures concurrent requests against the actual HBS
HTTP API and Mongo-backed authentication implementation. It starts its own
loopback-only `mongod` and HTTP-only host in a temporary directory. It seeds
synthetic accounts with the normal 100,000-iteration PBKDF2 password hashes and
copies the server's starting avatar and home data into its private database.
It checks the player ID, username, and token in each successful response.
The fixture stops only its own child processes and never uses the configured
game database.

The test needs Linux (the loopback source addresses use `127/8`), Python 3,
`mongod`, `mongosh`, and a .NET Core 3.1 SDK/runtime. Build HBS and the small
HTTP-only host first; for example, with the SDK on `PATH`:

```sh
cd ../HBS_src
dotnet restore HBS.csproj
dotnet build HBS.csproj -c Release --no-restore -o /tmp/hbs-http-bench-bin
cd ../hbs-testclient
dotnet build tools/http-load-host/HttpLoadHost.csproj -c Release
python3 tools/http_login_load.py \
  --server-bin /tmp/hbs-http-bench-bin \
  --stages 1,10,50,100,250,500,700,1000,10000,100000,1000000 \
  --timeout 15 --slow-connections 100 --probe-read-deadline \
  --output /tmp/hbs-http-login-results.json
```

Pass `--dotnet /path/to/dotnet` if the runtime is not on `PATH`, and
`--server-root /path/to/HBS_src` if the projects are not sibling directories.
The runner defaults to the server's checked-in log level 1; `--log-level 0`
can be used for a separate no-logging comparison. It creates only the accounts
needed for each stage, checks local file-descriptor and memory headroom before
larger stages, and stops at the first failed or unattempted stage by default.
An unsuccessful or unattempted stage makes the command exit nonzero.

Each stage first opens the specified number of connections, then sends one
valid login per connection as a burst. Each request has a distinct synthetic
account. By default, requests also have distinct source IPs; pass
`--shared-source-ip` to send all logins from the same source IP. The shared-IP
mode is limited by the local ephemeral port range. The reported
`connected_before_burst` field and status counts show what actually happened;
the response deadline is measured separately for each request.
Latency percentiles cover successful responses only. The optional slow-client
probe holds incomplete requests open while making a valid login; the deadline
probe checks that an incomplete request is eventually closed.

The fixture tests HTTP login only. It does not run the full game listener or
simulate gameplay, an external reverse proxy, real WAN latency, multiple HBS
instances, or the HTTP-to-game IP-pairing handoff. The client, HBS HTTP code,
and MongoDB share the test host's resources. Passing a smaller stage is not
evidence that one million concurrent logins will pass. A million-connection
claim requires a suitably sized, isolated, distributed load generator and
server deployment, plus explicit latency and success criteria.

## Retest with the rate limiter removed: 2026-11-22

These separate runs used the same six-CPU shared host, .NET Core 3.1.32,
MongoDB 8.0.34, log level 1, 100,000-iteration password hashes, and 15-second
response deadline as the earlier comparison. The single-IP run uses a distinct
account per login, but one source IP for every request across all stages.
All connections were open before each burst. The p95 figures cover only
successful responses.

| Concurrent logins | Distinct IPs: success | Distinct IPs: p95 | Same IP: success | Same IP: p95 |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 1 / 1 | 0.46 s | 1 / 1 | 0.34 s |
| 100 | 100 / 100 | 2.18 s | 100 / 100 | 2.56 s |
| 250 | 250 / 250 | 4.13 s | 250 / 250 | 4.09 s |
| 500 | 500 / 500 | 8.49 s | 500 / 500 | 7.56 s |
| 700 | 700 / 700 | 10.69 s | 700 / 700 | 11.98 s |
| 1,000 | 906 / 1,000 | 14.14 s | 931 / 1,000 | 14.22 s |

At 1,000, the remaining requests timed out: 94 for distinct IPs and 69 for
one IP. No request received HTTP 429. These are single shared-host samples,
not guaranteed production limits. The previous improved-server run used
distinct IPs and had 897 successes at 1,000; that workload had not triggered
the old per-IP limit, so removing it does not establish a throughput gain.

The one-million stage was not attempted: the local safety preflight estimated
125,000 MiB of connection memory with approximately 7,990 MiB available. This
is a conservative estimate, not a measurement of one million connections.
See [the measurements](http-login-load-results.json) for per-stage results.

### Diagnostic follow-up

Two additional single-stage 1,000-login tests used a 30-second client deadline.
In the first, 989 logins succeeded and 11 connections closed without a full
response. During the burst, sampled process CPU use averaged approximately
3.82 cores for HBS, 0.18 cores for MongoDB, and 0.03 cores for the generator.
This is process CPU use, not a measurement of total host utilization.

In the second test, 975 logins succeeded, with the last response at 18.75 s;
25 connections closed at about 18.55 s. The synthetic server log also contained
25 `WebAPI request failed: The operation was canceled` entries.
The HTTP request reader has its own 15-second cancellation deadline. The log
and code point to that read deadline as the immediate cause of those closures;
they do not establish the exact reason each read was delayed.

A separate, warmed-up measurement called the production password verifier 50
times. It consumed 3.60 CPU seconds, or roughly 72 ms per check on this host.
At that measured cost, 1,000 checks alone would require approximately 72 CPU
seconds; the actual cost varies with hardware and contention. This workload
uses 100,000 PBKDF2 iterations per login. The original 15-second test's failures
were client timeouts; the 30-second diagnostic was a separate run and does
not prove how each original timed-out request would have ended.

## Recorded result: 2026-11-21

The following are individual runs on a shared Linux host with six available
CPUs, .NET Core 3.1.32, MongoDB 8.0.34, log level 1, and a 15-second per-request
deadline. Both versions used the same fixture. Counts are successful responses
with the correct account identity / requested connections; the latency column
is the improved server's p95 among successful responses.

| Simultaneous HTTP logins | Original server | Improved server | Improved p95 |
| ---: | ---: | ---: | ---: |
| 1 | 1 / 1 | 1 / 1 | 0.41 s |
| 100 | 100 / 100 | 100 / 100 | 2.37 s |
| 250 | 250 / 250 | 250 / 250 | 3.72 s |
| 500 | 500 / 500 | 500 / 500 | 7.83 s |
| 700 | 649 / 700 | 700 / 700 | 10.80 s |
| 1,000 | Not attempted after the 700-user failure | 897 / 1,000 | 14.01 s |

The original server timed out 51 requests at 700; the improved server timed
out 103 at 1,000. These are single shared-host samples, not a guaranteed
production capacity. With 100 incomplete requests held open, a separate normal
login timed out at three seconds on the original server and completed in
0.38 seconds on the improved server. The improved server closed an incomplete
request after approximately 15 seconds.

The one-million-connection stage was **not attempted**. The local preflight
estimated 125,000 MiB for the connections against about 8,149 MiB available,
and refused the stage. This estimate is a conservative local safety check,
not a measured million-user result. The full sanitized measurements are in
[http-login-load-results.json](http-login-load-results.json).

The current server has no application rate limit on HTTP login or registration.
The historical results above used an earlier version that did have a limit;
the fixture used distinct IPs to keep that limit from affecting the comparison.
This HTTP test does not validate the existing IP-only HTTP-to-game login pairing;
simultaneous users sharing an IP can still be paired incorrectly and that
handoff requires a separate protocol/client fix.
