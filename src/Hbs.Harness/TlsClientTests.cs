using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Game;
using Hbs.Core.Protocol;
using Hbs.Core.Stress;

namespace Hbs.Harness
{
    /// <summary>Private loopback transport checks. Certificates/keys stay in memory.</summary>
    internal static class TlsClientTests
    {
        internal static void Verify(Action<string, bool> check)
        {
            try { VerifyAsync(check).GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                Console.WriteLine("TLS test error: " + error);
                check("tls/suite-completed", false);
            }
        }

        private static async Task VerifyAsync(Action<string, bool> check)
        {
            using (X509Certificate2 valid = Certificate(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1)))
            using (X509Certificate2 expired = Certificate(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1)))
            using (X509Certificate2 future = Certificate(DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2)))
            {
                byte[] pin = Fingerprint(valid);
                check("tls/default-policy-requires-system-trust", !Policy(valid, SslPolicyErrors.RemoteCertificateChainErrors, null));
                check("tls/default-policy-accepts-system-validated", Policy(valid, SslPolicyErrors.None, null));
                check("tls/pin-allows-private-chain", Policy(valid, SslPolicyErrors.RemoteCertificateChainErrors, pin));
                check("tls/pin-does-not-bypass-name", !Policy(valid, SslPolicyErrors.RemoteCertificateNameMismatch, pin));
                check("tls/pin-rejects-expired", !Policy(expired, SslPolicyErrors.RemoteCertificateChainErrors, Fingerprint(expired)));
                check("tls/pin-rejects-not-yet-valid", !Policy(future, SslPolicyErrors.RemoteCertificateChainErrors, Fingerprint(future)));
                check("tls/pin-requires-certificate", !Policy(null, SslPolicyErrors.RemoteCertificateNotAvailable, pin));
                await RoundTrip(check, valid, false, null, null, true, "direct");
                await RoundTrip(check, valid, true, "localhost", Hex(pin), true, "pinned");
                await RoundTrip(check, valid, true, "localhost", null, false, "untrusted");
                await RoundTrip(check, valid, true, "localhost", new string('0', 64), false, "wrong-pin");
                await RoundTrip(check, valid, true, "different.invalid", Hex(pin), false, "wrong-name");
                await StalledHandshake(check, false);
                await StalledHandshake(check, true);
                await PeerEof(check, valid, false);
                await PeerEof(check, valid, true);
            }
            await FailedStressRecords(check);
            await CanceledStress(check, false);
            await CanceledStress(check, true);
            using (GameSession session = new GameSession())
            {
                GameSessionOptions invalid = GameSessionOptions.CreateDefault("127.0.0.1", 1, 0, "");
                invalid.UseTls = true;
                invalid.TlsCertificateSha256 = "invalid";
                Exception error = await Failure(session.ConnectAsync(invalid));
                check("tls/malformed-pin-rejected-before-connect", error is ArgumentException && session.State != SessionState.Connected);
            }
            using (GameSession session = new GameSession())
            {
                GameSessionOptions invalid = GameSessionOptions.CreateDefault("127.0.0.1", 1, 0, "");
                invalid.TlsServerName = "localhost";
                Exception error = await Failure(session.ConnectAsync(invalid));
                check("tls/direct-does-not-ignore-tls-settings", error is ArgumentException);
            }
            using (GameSession session = new GameSession())
            {
                session.Close();
                Exception error = await Failure(session.ConnectAsync(GameSessionOptions.CreateDefault("127.0.0.1", 1, 0, "")));
                check("tls/closed-session-cannot-connect", error is ObjectDisposedException);
            }
        }

        private static async Task RoundTrip(Action<string, bool> check, X509Certificate2 certificate,
            bool tls, string name, string pin, bool success, string label)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            bool frameMatched = false;
            Task server = Task.Run(async delegate
            {
                using (TcpClient peer = await listener.AcceptTcpClientAsync())
                {
                    Stream transport = peer.GetStream();
                    try
                    {
                        if (tls)
                        {
                            SslStream secure = new SslStream(transport, false);
                            transport = secure;
                            await secure.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                        }
                        byte[] header = new byte[7];
                        await ReadExactly(transport, header);
                        frameMatched = header[0] == 0x27 && header[1] == 0x7c // 10108
                            && header[2] == 0 && header[3] == 0 && header[4] == 0
                            && header[5] == 0 && header[6] == 1;
                        byte[] reply = FrameCodec.Encode(MessageIds.KeepAliveOk, new byte[0], 0);
                        await transport.WriteAsync(reply, 0, reply.Length);
                        // Keep the transport alive until the client explicitly closes.
                        await transport.ReadAsync(new byte[1], 0, 1);
                    }
                    catch (Exception) when (!success) { }
                    finally { transport.Dispose(); }
                }
            });
            try
            {
                using (GameSession session = new GameSession())
                {
                    GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", port, 0, "");
                    options.UseTls = tls;
                    options.TlsServerName = name;
                    options.TlsCertificateSha256 = pin;
                    options.TlsHandshakeTimeoutMs = 2000;
                    Exception failure = await Failure(session.ConnectAsync(options));
                    check("tls/" + label + "-connect", success ? failure == null : failure is AuthenticationException);
                    if (success && failure == null)
                    {
                        check("tls/" + label + "-actual-transport", session.IsTls == tls
                            && session.TransportDescription.StartsWith(tls ? "TLS 1.2" : "Direct TCP"));
                        session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
                        Frame reply = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 2000);
                        check("tls/" + label + "-framing-roundtrip", reply != null && reply.Payload.Length == 0 && frameMatched);
                    }
                    else
                        check("tls/" + label + "-fails-closed", session.State == SessionState.Closed && !session.IsTls && session.FramesSent == 0);
                }
                await Bounded(server, 4000);
            }
            finally { listener.Stop(); }
        }

        private static async Task StalledHandshake(Action<string, bool> check, bool close)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            TaskCompletionSource<bool> hello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task server = Task.Run(async delegate
            {
                using (TcpClient peer = await listener.AcceptTcpClientAsync())
                using (NetworkStream stream = peer.GetStream())
                {
                    byte[] buffer = new byte[4096];
                    while (await stream.ReadAsync(buffer, 0, buffer.Length) != 0) hello.TrySetResult(true);
                }
            });
            try
            {
                using (GameSession session = new GameSession())
                {
                    GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", port, 0, "");
                    options.UseTls = true;
                    options.TlsHandshakeTimeoutMs = close ? 5000 : 250;
                    Task connect = session.ConnectAsync(options);
                    if (close)
                    {
                        await Bounded(hello.Task, 2000);
                        session.Close();
                    }
                    Exception error = await Failure(Bounded(connect, 3000));
                    check(close ? "tls/close-aborts-pending-handshake" : "tls/handshake-timeout",
                        close ? error != null && error is not TimeoutException : error is TimeoutException);
                    check(close ? "tls/close-leaves-no-session" : "tls/timeout-leaves-no-session",
                        session.State == SessionState.Closed && !session.IsTls && session.FramesSent == 0);
                }
                await Bounded(server, 4000);
            }
            finally { listener.Stop(); }
        }

        private static async Task PeerEof(Action<string, bool> check, X509Certificate2 certificate, bool loginFailed)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            TaskCompletionSource<bool> closePeer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task server = Task.Run(async delegate
            {
                using (TcpClient peer = await listener.AcceptTcpClientAsync())
                using (SslStream transport = new SslStream(peer.GetStream(), false))
                {
                    await transport.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                    await closePeer.Task;
                }
            });
            try
            {
                using (GameSession session = new GameSession())
                {
                    GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", port, 0, "");
                    options.UseTls = true;
                    options.TlsServerName = "localhost";
                    options.TlsCertificateSha256 = Hex(Fingerprint(certificate));
                    await Bounded(session.ConnectAsync(options), 3000);
                    if (loginFailed)
                        typeof(GameSession).GetProperty("State").SetValue(session, SessionState.LoginFailed);
                    int closedEvents = 0;
                    session.StateChanged += delegate(SessionState oldState, SessionState newState)
                    {
                        if (newState == SessionState.Closed) Interlocked.Increment(ref closedEvents);
                    };
                    closePeer.TrySetResult(true);
                    SessionState expected = loginFailed ? SessionState.LoginFailed : SessionState.Closed;
                    for (int i = 0; i < 250 && (session.IsTls || session.State != expected); i++)
                        await Task.Delay(10);
                    check(loginFailed ? "tls/eof-preserves-login-failure" : "tls/eof-closes-session", session.State == expected);
                    check(loginFailed ? "tls/failed-login-eof-releases-transport" : "tls/eof-releases-transport",
                        !session.IsTls && session.TransportDescription == "Disconnected");
                    if (loginFailed) check("tls/eof-does-not-flash-closed-state", Volatile.Read(ref closedEvents) == 0);
                }
                await Bounded(server, 3000);
            }
            finally { closePeer.TrySetResult(true); listener.Stop(); }
        }

        private static async Task FailedStressRecords(Action<string, bool> check)
        {
            // Reserve an ephemeral loopback port, then close it so every
            // connection fails locally without contacting an HBS instance.
            TcpListener closed = new TcpListener(IPAddress.Loopback, 0);
            closed.Start();
            int port = ((IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();
            GameStressOptions options = GameStressOptions.CreateDefault("127.0.0.1", port);
            options.UseTls = true;
            options.Sessions = 6;
            options.RampPerSecond = 0;
            options.MaxConcurrent = 2;
            StressSummary summary = await GameStress.RunAsync(options, null, CancellationToken.None);
            check("tls/stress-connect-failure-one-record-per-attempt", summary.Counters.Attempted == 6
                && summary.Records.Count == summary.Counters.Attempted);
            check("tls/stress-connect-failure-counters", summary.Counters.Connected == 0
                && summary.Counters.TransportFailed == 6 && summary.Counters.Failed == 6);
        }

        private static async Task CanceledStress(Action<string, bool> check, bool ramp)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            TaskCompletionSource<bool> hello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task server = Task.Run(async delegate
            {
                using (TcpClient peer = await listener.AcceptTcpClientAsync())
                using (NetworkStream stream = peer.GetStream())
                {
                    byte[] bytes = new byte[4096];
                    while (await stream.ReadAsync(bytes, 0, bytes.Length) != 0) hello.TrySetResult(true);
                }
            });
            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    GameStressOptions options = GameStressOptions.CreateDefault("127.0.0.1", port);
                    options.UseTls = true;
                    options.TlsHandshakeTimeoutMs = 5000;
                    options.Sessions = 12;
                    options.RampPerSecond = ramp ? 1 : 0;
                    options.MaxConcurrent = 1;
                    Task<StressSummary> run = GameStress.RunAsync(options, null, cancel.Token);
                    await Bounded(hello.Task, 3000);
                    cancel.Cancel();
                    await Bounded(run, 2000);
                    StressSummary summary = await run;
                    check(ramp ? "tls/stress-cancel-ramp-skips-unstarted-sessions" : "tls/stress-cancel-queue-skips-unstarted-sessions",
                        summary.Counters.Attempted == 1 && summary.Records.Count == 1);
                    check(ramp ? "tls/stress-cancel-ramp-aborts-active-handshake" : "tls/stress-cancel-queue-aborts-active-handshake",
                        summary.Counters.Connected == 0 && summary.Counters.Failed == 1);
                }
                await Bounded(server, 3000);
            }
            finally { listener.Stop(); }
        }

        private static bool Policy(X509Certificate certificate, SslPolicyErrors errors, byte[] pin)
        {
            return (bool)typeof(GameSession).GetMethod("ValidateServerCertificate", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { certificate, errors, pin });
        }

        private static async Task<Exception> Failure(Task operation)
        {
            try { await operation; return null; }
            catch (Exception error) { return error; }
        }

        private static async Task Bounded(Task operation, int milliseconds)
        {
            if (await Task.WhenAny(operation, Task.Delay(milliseconds)) != operation)
                throw new TimeoutException("TLS test operation exceeded " + milliseconds + " ms");
            await operation;
        }

        private static async Task ReadExactly(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = await stream.ReadAsync(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static byte[] Fingerprint(X509Certificate2 certificate)
        {
            using (SHA256 hash = SHA256.Create()) return hash.ComputeHash(certificate.RawData);
        }

        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }

        private static X509Certificate2 Certificate(DateTimeOffset starts, DateTimeOffset ends)
        {
            using (RSA key = RSA.Create(2048))
            {
                CertificateRequest request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("localhost");
                names.AddIpAddress(IPAddress.Loopback);
                request.CertificateExtensions.Add(names.Build());
                using (X509Certificate2 created = request.CreateSelfSigned(starts, ends))
                    return new X509Certificate2(created.Export(X509ContentType.Pfx));
            }
        }
    }
}
