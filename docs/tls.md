# Game transport: direct TCP and TLS

The game connection has an explicit transport choice. Direct TCP is the
default. Selecting TLS completes a TLS 1.2 handshake before sending the HBS
session request or login. A failed TLS connection closes the socket; it never
retries using direct TCP. The HBS frame header, login box, SecretBox messages
and nonce order are identical in both modes.

For an HBS server configured with both listeners, the usual ports are 9339
for direct TCP and 19339 for TLS. The CLI uses the port you specify; `--tls`
does not change `--port`. The server must actually have its TLS listener
enabled. Client settings cannot enable TLS on a server's direct TCP listener.

## Desktop client

1. Open **Connection**, choose **Direct TCP** or **TLS**, then enter the host
   and port. Switching transports changes the usual default port between 9339
   and 19339; a custom port stays unchanged.
2. For TLS, open **TLS settings**. Leave the fingerprint empty for normal
   system trust, or enter the intended private certificate's SHA256 pin. Set
   the certificate server name when it differs from the connection host.
3. Select **Connect**, then **Log in**. Session details report the actual
   negotiated transport. Builder uses this same connection and transport.
4. Game **Stress** has its own transport selector and TLS settings. Its
   settings are independent of the interactive Connection tab. WebAPI follows
   the HTTP/HTTPS scheme in its own URL.

The server setup is documented in `HBS_src/docs/MONGODB_TLS_NET48.md` on
`feat/mongodb-only-persistence`: `BOOM_GAME_TLS_PFX` enables its additional
TLS listener. Both repositories must be updated; selecting TLS in this app
cannot add TLS support to an older server.

## Certificate validation

Without a pin, TLS requires the platform's normal certificate chain and name
validation. `TlsServerName` supplies the expected certificate name and SNI;
it defaults to the connection host. For example, connect to an IP address
while setting the name to a DNS name present in the certificate's SAN.

For a private or self-signed certificate, an optional pin is the SHA256 hash
of the **entire DER certificate**, not its public key and not its SHA1
thumbprint. A matching pin replaces issuer/chain trust validation. It still
requires a matching server name and a leaf certificate whose validity period
includes the current UTC time. An incorrect pin, name mismatch, expired
certificate or not-yet-valid certificate rejects the connection. There is no
accept-any certificate option. Updating the server certificate requires
updating the pin even if its public key is unchanged.

Obtain the fingerprint from the intended server certificate through a trusted
channel. For a local PEM certificate:

```sh
openssl x509 -in server.crt -outform DER | openssl dgst -sha256
```

Use the resulting 64 hexadecimal digits. Colons, hyphens and whitespace are
also accepted in a pin. A malformed pin fails before opening the socket.

TLS settings provided in direct mode are rejected rather than silently
ignored. HTTP/HTTPS for the WebAPI is configured independently by its URL;
the game transport selector does not affect WebAPI requests.

## Console commands

After `dotnet build HbsTestClient.sln -c Release`, run the .NET 8 harness:

```sh
# Direct game TCP.
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll login \
  --host GAME_HOST --port 9339 --user PLAYER_ID --token PLAYER_TOKEN

# TLS with normal platform trust and a certificate matching GAME_HOST.
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll login \
  --host GAME_HOST --port 19339 --tls --user PLAYER_ID --token PLAYER_TOKEN

# Private TLS certificate: connect locally, verify the localhost name and pin.
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll login \
  --host 127.0.0.1 --port 19339 --tls --tls-name localhost \
  --tls-pin CERTIFICATE_SHA256 --tls-timeout 10000 \
  --user PLAYER_ID --token PLAYER_TOKEN

# The same transport options apply to game stress sessions.
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll stress \
  --host GAME_HOST --port 19339 --tls --tls-name CERTIFICATE_DNS_NAME \
  --tls-pin CERTIFICATE_SHA256 -n 12 --concurrency 4 --ramp 4 \
  --mode keepalive --hold 10 --user PLAYER_ID --token PLAYER_TOKEN
```

Replace the placeholders with existing test credentials. Existing account
creation behavior is unchanged: a nonpositive player ID or empty token can
create a new account on HBS. On PowerShell, put each command on one line or
replace the shell's continuation backslashes with PowerShell backticks.

`--tls-name` also accepts the alias `--tls-server-name`; `--tls-pin` accepts
`--tls-cert-sha256`. The TLS handshake timeout defaults to 10,000 ms. TCP
connection and HBS protocol handshake timeouts remain separate.

## Library options and lifecycle

Both `GameSessionOptions` and `GameStressOptions` expose:

| Property | Default | Meaning |
|---|---|---|
| `UseTls` | `false` | Explicit TLS versus direct TCP. |
| `TlsServerName` | `null` | Expected certificate/SNI name; null uses `Host`. |
| `TlsCertificateSha256` | `null` | Optional full DER certificate SHA256 pin. |
| `TlsHandshakeTimeoutMs` | `10000` through `CreateDefault` | Bound on TLS authentication after TCP connects. |

Call `ConnectAsync` before `LoginAsync`. A session becomes `Connected` only
after its selected transport is ready. `IsTls` and `TransportDescription`
report the negotiated transport; a choice in the UI alone does not prove a
TLS handshake succeeded. `Close` aborts setup as well as active connections.
Peer EOF also releases the transport and resets its TLS status, while keeping
an already recorded `LoginFailed` state. Create a fresh `GameSession` for
each connection attempt.

The core targets netstandard2.0, the GUI targets net48 and the console harness
targets .NET 8. The operating system/runtime must provide TLS 1.2 and its
certificate validation support. Game `BytesIn` and `BytesOut` count HBS bytes
inside the transport, excluding TLS record and handshake overhead. Stress
`ConnectMs` includes TCP connection and, when selected, TLS authentication.
Stopping a stress run closes active sessions, including pending TLS
handshakes, and cancels queued/ramping sessions before they are attempted.
Each attempted connection contributes one session record, including failures.

## Local verification

```sh
dotnet src/Hbs.Harness/bin/Release/net8.0/Hbs.Harness.dll selftest roundtrip
```

The roundtrip suite includes TLS policy checks for normal trust, certificate
pin/name matching and expired/not-yet-valid leaf certificates. Private
loopback listeners exercise direct and pinned TLS frame roundtrips, rejection
of untrusted certificates/wrong pins/wrong names, a bounded stalled handshake,
and closing a session while its handshake is pending. Certificates and private
keys for these checks are generated in memory. They do not install platform
trust or contact an external server. The normally trusted positive policy is
checked with the runtime's successful validation result; the local TLS
roundtrip uses an explicit pin. Additional loopback/closed-port checks verify
EOF cleanup, preserved login-failure state, one record per failed stress
connection, and cancellation of both queued and ramping stress sessions.

The same suite checks stress cancellation during pending TLS setup, one
result row per attempted session, transport release on EOF, and closing at
each authentication state. Authentication reply waiters register before the
request is written, so an immediate boxed 20103 followed by EOF preserves the
server's failure code. Closed sessions cannot become usable again through a
queued authentication continuation.

These transport checks supplement the existing frame, crypto, auth ordering,
mock-server end-to-end and actual HBS decoder contract checks. A mock-only
result does not establish that the target server has a TLS listener enabled
or that its live certificate and account configuration are correct.
