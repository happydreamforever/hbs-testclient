using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Protocol;

namespace Hbs.Core.Game
{
    /// <summary>
    /// One async TCP game session against the HBS server.
    ///
    /// Login FSM: connect → 10100 (plaintext) → 20100 → X25519 keypair →
    /// 10101 = clientPK(32) ‖ PublicBox(24 zeros ‖ SNonce(24) ‖ login fields) →
    /// 20104 (boxed with blake2b-24(SNonce ‖ clientPK ‖ serverPK)) → SecretBox phase.
    ///
    /// Post-login every frame is SecretBox(key = client public key) and BOTH nonce
    /// counters advance +2 little-endian once per frame — including unknown ids and
    /// coalesced frames. Miss one frame and the session corrupts; that failure is
    /// reported through CryptoSyncFailed, never as a plain transport error.
    /// </summary>
    public sealed class GameSession : IDisposable
    {
        private const int ReadChunkSize = 8192;

        private static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        private TcpClient _client;
        private Stream _stream;
        private readonly object _connectionLock = new object();
        private int _connectStarted;
        private readonly object _ioLock = new object();
        private readonly object _accumLock = new object();
        private readonly List<byte> _accum = new List<byte>(4096);
        private readonly Dictionary<int, List<TaskCompletionSource<Frame>>> _waiters =
            new Dictionary<int, List<TaskCompletionSource<Frame>>>();
        // Frames that arrived before anyone waited for them (localhost makes
        // this race constant); keyed by frame id, bounded, drained on wait.
        private readonly Dictionary<int, List<Frame>> _backlog = new Dictionary<int, List<Frame>>();
        private readonly object _waiterLock = new object();
        // Scenario requests have an exclusive fresh-only reply consumer. Legacy
        // waiters retain their existing backlog/broadcast behavior separately.
        private FreshRequest _freshRequest;
        private sealed class FreshRequest
        {
            internal int ReplyId;
            internal TaskCompletionSource<Frame> Completion = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        // Post-auth frames that arrived before 20104's RNonce was parsed.
        private readonly List<Frame> _pendingPostAuth = new List<Frame>();
        // One receive gate covers RNonce publication, parked-frame draining,
        // live decryption and callbacks so none can overtake wire order.
        private readonly object _pendingLock = new object();
        private volatile bool _decryptPhase;
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();
        private int _disposed;
        private volatile SessionState _state;
        private long _bytesIn;
        private long _bytesOut;

        private byte[] _clientPublicKey;
        private byte[] _clientPrivateKey;
        private NonceCounter _snonce;
        private NonceCounter _rnonce;

        // --- observability ---
        public event Action<string> Log;

        public event Action<SessionState, SessionState> StateChanged;

        /// <summary>Frames in arrival order; payload is plaintext once Logged.</summary>
        public event Action<Frame> FrameReceived;

        /// <summary>SecretBox MAC failure — session nonces are now suspect.</summary>
        public event Action<string> CryptoSyncFailed;

        public SessionState State
        {
            get { return _state; }
            private set
            {
                SessionState old = _state;
                if (old == value)
                {
                    return;
                }
                _state = value;
                Action<SessionState, SessionState> h = StateChanged;
                if (h != null)
                {
                    h(old, value);
                }
            }
        }

        /// <summary>Injectable RNG for deterministic tests; null = crypto RNG.</summary>
        public Random RandomSource { get; set; }

        public long FramesReceived { get; private set; }

        public long FramesSent { get; private set; }

        public long BytesIn
        {
            get { return Interlocked.Read(ref _bytesIn); }
        }

        public long BytesOut
        {
            get { return Interlocked.Read(ref _bytesOut); }
        }

        public long CryptoFailures { get; private set; }

        public long PlayerId { get; private set; }

        public byte[] ClientPublicKey
        {
            get { return _clientPublicKey; }
        }

        public string SNonceHex
        {
            get { return _snonce == null ? null : _snonce.ToString(); }
        }

        public string RNonceHex
        {
            get { return _rnonce == null ? null : _rnonce.ToString(); }
        }

        public bool IsUsable
        {
            get { return _state == SessionState.Connected || _state == SessionState.SessionOk || _state == SessionState.Logged; }
        }

        /// <summary>True only after a successful TLS handshake on the live transport.</summary>
        public bool IsTls { get; private set; }

        public string TransportDescription { get; private set; } = "Not connected";

        // ------------------------------------------------------------------ connect

        public async Task ConnectAsync(GameSessionOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");
            if (string.IsNullOrWhiteSpace(options.Host)) throw new ArgumentException("A game host is required.");
            if (options.Port < 1 || options.Port > 65535) throw new ArgumentOutOfRangeException("options.Port");
            if (!options.UseTls && (!string.IsNullOrWhiteSpace(options.TlsServerName)
                || !string.IsNullOrWhiteSpace(options.TlsCertificateSha256)))
                throw new ArgumentException("TLS settings require UseTls=true; direct TCP does not apply certificate settings.");
            byte[] expectedPin = ParseCertificatePin(options.TlsCertificateSha256);
            string serverName = string.IsNullOrWhiteSpace(options.TlsServerName) ? options.Host : options.TlsServerName.Trim();
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException("GameSession");
            if (Interlocked.CompareExchange(ref _connectStarted, 1, 0) != 0)
                throw new InvalidOperationException("Create a new GameSession for each connection attempt.");
            try
            {
                TcpClient client;
                lock (_connectionLock)
                {
                    ThrowIfClosed();
                    _client = client = new TcpClient { NoDelay = true };
                    TransportDescription = options.UseTls ? "TLS handshake pending" : "TCP connecting";
                    PublishOpenState(SessionState.Connecting);
                }
                await WaitForConnectPhase(client.ConnectAsync(options.Host, options.Port),
                    options.ConnectTimeoutMs, "TCP connection").ConfigureAwait(false);

                Stream transport;
                lock (_connectionLock)
                {
                    ThrowIfClosed();
                    transport = client.GetStream();
                    if (options.UseTls)
                    {
                        transport = new SslStream(transport, false, delegate(object sender, X509Certificate certificate,
                            X509Chain chain, SslPolicyErrors errors)
                        {
                            return ValidateServerCertificate(certificate, errors, expectedPin);
                        });
                    }
                    _stream = transport;
                }
                if (options.UseTls)
                {
                    SslStream secure = (SslStream)transport;
                    // TLS 1.2 is supported by the net48/Mono client and the HBS
                    // optional TLS listener. No plaintext retry is attempted.
                    await WaitForConnectPhase(secure.AuthenticateAsClientAsync(serverName,
                        new X509CertificateCollection(), SslProtocols.Tls12, true),
                        options.TlsHandshakeTimeoutMs, "TLS handshake").ConfigureAwait(false);
                    lock (_connectionLock)
                    {
                        ThrowIfClosed();
                        IsTls = true;
                        TransportDescription = "TLS 1.2 - " + serverName
                            + (expectedPin == null ? " (system trust)" : " (SHA256 pin + name)");
                    }
                }
                else
                {
                    lock (_connectionLock) { ThrowIfClosed(); TransportDescription = "Direct TCP"; }
                }
                lock (_connectionLock)
                {
                    ThrowIfClosed();
                    PublishOpenState(SessionState.Connected);
                }
                // Never acquire the receive gate while holding the connection
                // gate: frame callbacks may close their session in the opposite
                // order. The same pump serves either selected transport.
                Task pump = ReceiveLoop();
                Volatile.Write(ref _pumpTask, pump);
            }
            catch
            {
                Close();
                throw;
            }
        }

        private void ThrowIfClosed()
        {
            if (Volatile.Read(ref _disposed) != 0 || _disposeCts.IsCancellationRequested)
                throw new ObjectDisposedException("GameSession");
        }

        private void PublishOpenState(SessionState state)
        {
            lock (_connectionLock)
            {
                ThrowIfClosed();
                State = state;
                // Observers may call Close synchronously from StateChanged.
                ThrowIfClosed();
            }
        }

        private void PublishLoginFailure()
        {
            lock (_connectionLock)
            {
                // A received 20103 remains a useful terminal result after peer
                // EOF, but must not replace an already closed session's state.
                if (Volatile.Read(ref _disposed) == 0 && !_disposeCts.IsCancellationRequested)
                    State = SessionState.LoginFailed;
            }
        }

        private async Task WaitForConnectPhase(Task operation, int timeoutMs, string phase)
        {
            Task delay = Task.Delay(Math.Max(1, timeoutMs), _disposeCts.Token);
            Task completed = await Task.WhenAny(operation, delay).ConfigureAwait(false);
            if (completed != operation)
            {
                // Closing the transport aborts pending connect/auth IO. Observe
                // its eventual exception rather than abandoning a faulted Task.
                _ = operation.ContinueWith(task => { var ignored = task.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                ThrowIfClosed();
                throw new TimeoutException(phase + " timed out after " + Math.Max(1, timeoutMs) + " ms.");
            }
            await operation.ConfigureAwait(false);
            ThrowIfClosed();
        }

        private static byte[] ParseCertificatePin(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            StringBuilder normalized = new StringBuilder();
            foreach (char character in text)
                if (!char.IsWhiteSpace(character) && character != ':' && character != '-') normalized.Append(character);
            if (normalized.Length != 64) throw new ArgumentException("TLS certificate SHA256 must contain exactly 64 hexadecimal digits.");
            byte[] pin = new byte[32];
            for (int i = 0; i < pin.Length; i++)
            {
                byte value;
                if (!byte.TryParse(normalized.ToString(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out value))
                    throw new ArgumentException("TLS certificate SHA256 contains a non-hexadecimal character.");
                pin[i] = value;
            }
            return pin;
        }

        private static bool ValidateServerCertificate(X509Certificate certificate, SslPolicyErrors errors, byte[] expectedPin)
        {
            if (certificate == null || (errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
            if (expectedPin == null) return errors == SslPolicyErrors.None;
            if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
            byte[] actual;
            byte[] encoded = certificate.GetRawCertData();
            using (X509Certificate2 leaf = new X509Certificate2(encoded))
            {
                DateTime now = DateTime.UtcNow;
                if (now < leaf.NotBefore.ToUniversalTime() || now > leaf.NotAfter.ToUniversalTime()) return false;
            }
            using (SHA256 hash = SHA256.Create()) actual = hash.ComputeHash(encoded);
            int mismatch = actual.Length ^ expectedPin.Length;
            for (int i = 0; i < actual.Length && i < expectedPin.Length; i++) mismatch |= actual[i] ^ expectedPin[i];
            return mismatch == 0;
        }

        private Task _pumpTask;

        // ------------------------------------------------------------------ login

        public async Task<LoginResult> LoginAsync(GameSessionOptions options)
        {
            Stopwatch clock = Stopwatch.StartNew();
            LoginResult result = new LoginResult();
            try
            {
                if (!options.SkipSessionRequest)
                {
                    SendFrame(MessageIds.SessionRequest, EncodeSessionRequest(options), 1);
                    LogLine("-> 10100 SessionRequest");
                    Frame handshake = await WaitFrameAsync(MessageIds.HandshakeSuccess, options.HandshakeTimeoutMs);
                    if (handshake == null)
                    {
                        if (FramesReceived == 0)
                        {
                            // Connected + accepted but silent = the SAEA pool exhaustion signature.
                            result = LoginResult.Fail(LoginOutcome.Hung, "Connected, but the server never answered 10100 within " + options.HandshakeTimeoutMs + " ms (SAEA pool exhaustion?)");
                        }
                        else
                        {
                            result = LoginResult.Fail(LoginOutcome.SessionFailed, "No 20100 within " + options.HandshakeTimeoutMs + " ms despite " + FramesReceived + " frame(s)");
                        }
                        return result;
                    }
                    PublishOpenState(SessionState.SessionOk);
                    ParseHandshakeSuccess(handshake.Payload);
                    LogLine("<- 20100 HandshakeSuccess");
                }

                // --- keypair + session nonce ---
                GameCrypto.KeyPair pair;
                if (options.FixedPrivateKey != null)
                {
                    pair = new GameCrypto.KeyPair
                    {
                        PrivateKey = (byte[])options.FixedPrivateKey.Clone(),
                        PublicKey = GameCrypto.PublicKeyFromPrivate(options.FixedPrivateKey)
                    };
                }
                else
                {
                    pair = GameCrypto.GenerateKeyPair(FillRandom);
                }
                _clientPrivateKey = pair.PrivateKey;
                _clientPublicKey = pair.PublicKey;
                byte[] snonce = options.FixedSNonce != null ? (byte[])options.FixedSNonce.Clone() : FillRandom(new byte[24]);
                _snonce = new NonceCounter(snonce);
                _rnonce = null; // set for real by SetRNonce with the value carried in 20104

                // --- 10101: clientPK(32) ‖ PublicBox(24 zeros ‖ SNonce ‖ login fields) ---
                byte[] loginPlain = EncodeLoginFields(options);
                ByteWriter padded = new ByteWriter(48 + loginPlain.Length);
                padded.AddBytes(new byte[24]);
                padded.AddBytes(snonce);
                padded.AddBytes(loginPlain);
                byte[] replyNonce = GameCrypto.LoginNonce(_clientPublicKey, ServerKeys.PublicKey);
                byte[] boxed = GameCrypto.PublicBoxEncrypt(padded.ToArray(), replyNonce, _clientPrivateKey, ServerKeys.PublicKey);
                ByteWriter payload = new ByteWriter(32 + boxed.Length);
                payload.AddBytes(_clientPublicKey);
                payload.AddBytes(boxed);
                byte[] authReplyNonce = GameCrypto.AuthReplyNonce(snonce, _clientPublicKey, ServerKeys.PublicKey);
                PublishOpenState(SessionState.LoginSent);
                // Register before writing: a valid terminal 20103 can be
                // followed immediately by EOF, which closes pending waiters.
                Task<Frame> authReply = WaitAnyFrameAsync(
                    new[] { MessageIds.AuthenticationOk, MessageIds.AuthenticationFailed }, options.HandshakeTimeoutMs);
                // Authentication has a dedicated PublicBox envelope, not the
                // ordinary SendFrame SecretBox/plaintext policy.
                SendRaw(FrameCodec.Encode(MessageIds.Authentication, payload.ToArray(), 1));
                FramesSent++;
                LogLine("-> 10101 Authentication (clientPK=" + HexShort(_clientPublicKey) + ", SNonce=" + HexShort(snonce) + ")");

                // --- 20104 / 20103 (PublicBoxed with blake2b-24(SNonce ‖ clientPK ‖ serverPK),
                //     per the server's Authentication_OK.Encrypt — NOT the 10101 login nonce) ---
                Frame reply = await authReply;
                if (reply == null)
                {
                    return LoginResult.Fail(LoginOutcome.TimedOut, "No 20104/20103 within " + options.HandshakeTimeoutMs + " ms");
                }
                double handshakeMs = clock.ElapsedMilliseconds;
                byte[] replyPlain = UnboxServerReply(reply, authReplyNonce);
                if (reply.Id == MessageIds.AuthenticationFailed)
                {
                    PublishLoginFailure();
                    result.Outcome = LoginOutcome.AuthFailed;
                    ParseAuthFailed(replyPlain, result);
                    LogLine("<- 20103 AuthenticationFailed code=" + result.ErrorCode + (result.Reason != null ? " reason=" + result.Reason : ""));
                    result.HandshakeMs = handshakeMs;
                    result.TotalMs = clock.ElapsedMilliseconds;
                    return result;
                }
                // --- post-login burst ---
                // Subscribe the collector BEFORE ParseAuthOk: frames trailing
                // 20104 in the same segment are decrypted and dispatched during
                // ParseAuthOk (SetRNonce drains them), so they must be observed.
                List<int> burst = new List<int> { MessageIds.AuthenticationOk };
                result.BurstIds = burst;
                Action<Frame> collector = delegate(Frame f)
                {
                    lock (burst)
                    {
                        burst.Add(f.Id);
                    }
                };
                FrameReceived += collector;
                Frame ownHome;
                try
                {
                    ParseAuthOk(replyPlain, result);
                    LogLine("<- 20104 AuthenticationOK playerId=" + result.PlayerId + " RNonce=" + _rnonce);
                    ownHome = await WaitFrameAsync(MessageIds.OwnHomeData, options.WaitForBurst ? options.BurstTimeoutMs : 0);
                }
                finally
                {
                    // Waiters complete before observers run. Do not remove the
                    // collector until the receive gate finishes that callback,
                    // or a successful 24101 wait can omit 24101 from BurstIds.
                    lock (_pendingLock) { FrameReceived -= collector; }
                }
                if (ownHome == null)
                {
                    LogLine(options.WaitForBurst
                        ? "burst incomplete: no 24101 within " + options.BurstTimeoutMs + " ms (login itself still succeeded)"
                        : "burst wait skipped by request");
                }
                lock (burst)
                {
                    LogLine("<- burst ids: " + string.Join(",", burst.ToArray()));
                }
                lock (_connectionLock)
                {
                    // A queued auth/burst continuation must not report success
                    // after Stop, Close or peer EOF has released its transport.
                    ThrowIfClosed();
                    result.HandshakeMs = handshakeMs;
                    result.TotalMs = clock.ElapsedMilliseconds;
                    return result;
                }
            }
            catch (TimeoutException tex)
            {
                result = LoginResult.Fail(LoginOutcome.TimedOut, tex.Message);
            }
            catch (IOException ioe)
            {
                result = LoginResult.Fail(LoginOutcome.TransportFailed, ioe.Message);
            }
            catch (SocketException se)
            {
                result = LoginResult.Fail(LoginOutcome.TransportFailed, se.Message);
            }
            catch (ObjectDisposedException ode)
            {
                result = LoginResult.Fail(LoginOutcome.TransportFailed, ode.Message);
            }
            catch (Exception ex)
            {
                result = LoginResult.Fail(LoginOutcome.SessionFailed, ex.GetType().Name + ": " + ex.Message);
            }
            result.TotalMs = clock.ElapsedMilliseconds;
            return result;
        }

        private static Action<byte[]> FillBy(Random random)
        {
            return delegate(byte[] buf)
            {
                random.NextBytes(buf);
            };
        }

        private static Action<byte[]> FillBy(RandomNumberGenerator rng)
        {
            return delegate(byte[] buf)
            {
                rng.GetBytes(buf);
            };
        }

        private byte[] FillRandom(byte[] buffer)
        {
            if (RandomSource != null)
            {
                RandomSource.NextBytes(buffer);
            }
            else
            {
                Rng.GetBytes(buffer);
            }
            return buffer;
        }

        private byte[] UnboxServerReply(Frame reply, byte[] replyNonce)
        {
            // 20104/20103 are PublicBoxed once Authentication was processed (state >= LOGIN).
            // If the server ever answers before that, the frame is plaintext — fall back.
            try
            {
                return GameCrypto.PublicBoxDecrypt(reply.Payload, replyNonce, ServerKeys.PrivateKey, _clientPublicKey);
            }
            catch (Exception)
            {
                LogLine("! " + reply.Id + " was not boxed (plaintext reply) — accepting raw");
                return reply.Payload;
            }
        }

        private static void ParseHandshakeSuccess(byte[] payload)
        {
            // i32 24 + 24 bytes (the server's NonceKey, all zeros today).
            if (payload.Length < 28)
            {
                throw new InvalidDataException("20100 payload too short: " + payload.Length);
            }
        }

        private void ParseAuthOk(byte[] plain, LoginResult result)
        {
            // RNonce(24) ‖ clientPK/session key(32) ‖ payload.
            // Authentication_OK.Encrypt prefixes Device.Keys.PublicKey, not Key.PublicKey.
            if (plain.Length < 56)
            {
                throw new InvalidDataException("20104 plaintext too short: " + plain.Length);
            }
            byte[] serverRNonce = new byte[24];
            Array.Copy(plain, 0, serverRNonce, 0, 24);
            byte[] echoedPk = new byte[32];
            Array.Copy(plain, 24, echoedPk, 0, 32);
            if (!BytesEqual(echoedPk, _clientPublicKey))
            {
                LogLine("! 20104 embedded session key differs from the client public key — flag this");
            }
            ByteReader r = new ByteReader(plain, 56);
            long id1 = r.ReadInt64();
            r.ReadInt64();
            string serverToken = r.ReadString();
            // Validate/read the reply before publishing a usable session. Draining
            // parked frames invokes FrameReceived, whose consumers can immediately
            // send: their reply must already use the post-login SecretBox phase.
            lock (_connectionLock)
            {
                ThrowIfClosed();
                result.PlayerId = id1;
                result.ServerToken = serverToken;
                PlayerId = id1;
                PublishOpenState(SessionState.Logged);
            }
            SetRNonce(serverRNonce);
        }

        private static void ParseAuthFailed(byte[] plain, LoginResult result)
        {
            // RNonce(24) ‖ clientPK/session key(32), then the 20103 body — same as 20104.
            if (plain.Length < 56)
            {
                throw new InvalidDataException("20103 plaintext too short: " + plain.Length);
            }
            ByteReader r = new ByteReader(plain, 56);
            result.ErrorCode = r.ReadInt32();
            r.ReadString();       // ResourceFingerprintData
            r.ReadString();       // null
            result.ContentUrl = r.ReadString();
            result.UpdateUrl = r.ReadString();
            result.Reason = r.ReadString();
            result.RemainingTime = r.ReadInt32();
        }

        internal static byte[] EncodeSessionRequest(GameSessionOptions o)
        {
            ByteWriter w = new ByteWriter(48);
            w.AddInt(o.Protocol);
            w.AddInt(o.KeyVersion);
            w.AddInt(o.MajorVersion);
            w.AddInt(o.SessionUnknown);
            w.AddInt(o.MinorVersion);
            w.AddString(o.FingerprintSha);
            w.AddInt(o.DeviceSo);
            w.AddInt(o.Store);
            return w.ToArray();
        }

        /// <summary>Exactly the field order Authentication.Decode reads inside the boxed payload.</summary>
        internal static byte[] EncodeLoginFields(GameSessionOptions o)
        {
            ByteWriter w = new ByteWriter(160);
            w.AddLong(o.UserID);
            w.AddString(o.UserToken);
            w.AddInt(o.MajorVersion);
            w.AddInt(o.ContentVersion);
            w.AddInt(o.MinorVersion);
            w.AddString(o.MasterHash);
            w.AddString(o.UDID);
            w.AddString(o.OpenUDID);
            w.AddString(o.DeviceModel);
            w.AddString(o.MacAddress);
            w.AddString(o.Region);
            w.AddString(o.AdvertisingGUID);
            w.AddString(o.OSVersion);
            w.AddString(o.AndroidDeviceID);
            return w.ToArray();
        }

        // ------------------------------------------------------------------ receive pump

        private async Task ReceiveLoop()
        {
            byte[] chunk = new byte[ReadChunkSize];
            try
            {
                while (!_disposeCts.IsCancellationRequested)
                {
                    int read = await _stream.ReadAsync(chunk, 0, chunk.Length);
                    if (read <= 0)
                    {
                        LogLine("server closed the connection (0-byte read)");
                        break;
                    }
                    Interlocked.Add(ref _bytesIn, read);
                    List<Frame> frames;
                    int consumed;
                    byte[] buffer;
                    lock (_accumLock)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            _accum.Add(chunk[i]);
                        }
                        buffer = _accum.ToArray();
                    }
                    int offset = 0;
                    while (FrameCodec.TryDecode(buffer, offset, buffer.Length - offset, out frames, out consumed))
                    {
                        for (int i = 0; i < frames.Count; i++)
                        {
                            DispatchFrame(frames[i]);
                        }
                        offset += consumed;
                    }
                    lock (_accumLock)
                    {
                        _accum.Clear();
                        for (int i = offset; i < buffer.Length; i++)
                        {
                            _accum.Add(buffer[i]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_disposeCts.IsCancellationRequested)
                {
                    LogLine("receive loop died: " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            CloseWaiters();
            CloseTransport(true);
        }

        private void DispatchFrame(Frame frame)
        {
            FramesReceived++;
            if (!_decryptPhase)
            {
                LogLine("<- " + frame.Id + " (" + frame.Payload.Length + "B, plaintext phase)");
                if (frame.Id == MessageIds.AuthenticationOk || frame.Id == MessageIds.AuthenticationFailed)
                {
                    // The stock server flips the device to LOGGED inside the
                    // Authentication_OK constructor — every frame AFTER the
                    // auth reply on the wire is SecretBoxed, even when it
                    // arrives in the same TCP segment before LoginAsync has
                    // parsed the RNonce out of 20104.
                    _decryptPhase = true;
                }
                CompleteWaiters(frame);
                return;
            }
            lock (_pendingLock)
            {
                if (_rnonce == null)
                {
                    // Auth reply seen but the RNonce not parsed yet — park in
                    // arrival order; SetRNonce drains us once it is known.
                    _pendingPostAuth.Add(frame);
                    return;
                }
                DecryptAndDispatch(frame);
            }
        }

        private void DecryptAndDispatch(Frame frame)
        {
            // One RNonce advance per received frame — including unknown ids.
            _rnonce.Increment();
            byte[] plain = GameCrypto.SecretBoxDecrypt(frame.Payload, _rnonce.ToArray(), _clientPublicKey);
            if (plain == null)
            {
                CryptoFailures++;
                string message = "SecretBox MAC failed on frame id=" + frame.Id + " len=" + frame.Payload.Length
                    + " (RNonce after increment=" + _rnonce + ") — nonces desynced?";
                Action<string> crypto = CryptoSyncFailed;
                if (crypto != null)
                {
                    crypto(message);
                }
                LogLine("! " + message);
                return;
            }
            Frame decrypted = new Frame(frame.Id, plain, frame.Version);
            LogLine("<- " + frame.Id + " (" + plain.Length + "B decrypted)");
            bool waited = CompleteWaiters(decrypted);
            Action<Frame> received = FrameReceived;
            if (received != null)
            {
                received(decrypted);
            }
            if (!waited)
            {
                LogLine("   (no waiter; nonce consumed)");
            }
        }

        /// <summary>Called by ParseAuthOk once 20104's carried RNonce is known;
        /// decrypts and dispatches everything that piled up behind it.</summary>
        private void SetRNonce(byte[] serverRNonce)
        {
            lock (_pendingLock)
            {
                // Publish and drain under the same gate used by live receive.
                // Publishing first without the gate lets a later wire frame
                // consume a parked frame's nonce before the drain reaches it.
                _rnonce = new NonceCounter(serverRNonce);
                foreach (Frame frame in _pendingPostAuth)
                {
                    DecryptAndDispatch(frame);
                }
                _pendingPostAuth.Clear();
            }
        }

        // ------------------------------------------------------------------ send

        public void SendFrame(int id, byte[] payload, int version)
        {
            if (id == MessageIds.Authentication)
                throw new InvalidOperationException("Use LoginAsync to send the PublicBox authentication handshake.");
            if (id == MessageIds.SessionRequest && _state == SessionState.Logged)
                throw new InvalidOperationException("Start a new game session before sending a SessionRequest after login.");
            if (_state == SessionState.Logged)
            {
                byte[] wire;
                lock (_ioLock)
                {
                    ValidateSendFrame(id, payload, version, true);
                    _snonce.Increment();
                    byte[] inner = GameCrypto.SecretBoxEncrypt(payload, _snonce.ToArray(), _clientPublicKey);
                    wire = FrameCodec.Encode(id, inner, version);
                    WriteWireLocked(wire);
                }
                FramesSent++;
                LogLine("-> " + id + " (" + payload.Length + "B payload, SecretBox)");
            }
            else
            {
                lock (_ioLock)
                {
                    ValidateSendFrame(id, payload, version, false);
                    WriteWireLocked(FrameCodec.Encode(id, payload, version));
                }
                FramesSent++;
                LogLine("-> " + id + " (" + payload.Length + "B payload, plaintext)");
            }
        }

        /// <summary>Malformed-stream probe: appends a raw trailer to a SecretBoxed
        /// frame. Arbitrary bytes are retained by current HBS and can poison the
        /// next header. Use SendFragmentedFrame for a valid split frame instead.
        /// One write does not guarantee a single TCP segment.</summary>
        public void SendFrameWithTrailer(int id, byte[] payload, int version, byte[] trailer)
        {
            byte[] wire;
            lock (_ioLock)
            {
                if (trailer == null) throw new ArgumentNullException("trailer");
                ValidateSendFrame(id, payload, version, true);
                _snonce.Increment();
                byte[] inner = GameCrypto.SecretBoxEncrypt(payload, _snonce.ToArray(), _clientPublicKey);
                byte[] frameWire = FrameCodec.Encode(id, inner, version);
                wire = new byte[frameWire.Length + trailer.Length];
                Array.Copy(frameWire, 0, wire, 0, frameWire.Length);
                Array.Copy(trailer, 0, wire, frameWire.Length, trailer.Length);
                WriteWireLocked(wire);
            }
            FramesSent++;
            LogLine("-> " + id + " + " + trailer.Length + "B trailer in one write");
        }

        /// <summary>Two frames in one TCP write — the coalescing probe.</summary>
        public void SendCoalesced(Frame a, Frame b)
        {
            byte[] both;
            lock (_ioLock)
            {
                if (a == null) throw new ArgumentNullException("a");
                if (b == null) throw new ArgumentNullException("b");
                bool encrypted = _state == SessionState.Logged;
                ValidateSendFrame(a.Id, a.Payload, a.Version, encrypted);
                ValidateSendFrame(b.Id, b.Payload, b.Version, encrypted);
                byte[] wireA = FrameCodec.Encode(ApplySendCrypto(a));
                byte[] wireB = FrameCodec.Encode(ApplySendCrypto(b));
                both = new byte[wireA.Length + wireB.Length];
                Array.Copy(wireA, 0, both, 0, wireA.Length);
                Array.Copy(wireB, 0, both, wireA.Length, wireB.Length);
                WriteWireLocked(both);
            }
            FramesSent += 2;
            LogLine("-> " + a.Id + " + " + b.Id + " coalesced in one write");
        }

        /// <summary>Sends one valid encoded frame using two ordered TCP writes.
        /// TCP may coalesce the writes at the receiver; this does not guarantee
        /// a particular segmentation. The frame consumes one nonce, not two.</summary>
        public void SendFragmentedFrame(Frame frame, int firstWriteBytes)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            lock (_ioLock)
            {
                bool encrypted = _state == SessionState.Logged;
                ValidateSendFrame(frame.Id, frame.Payload, frame.Version, encrypted);
                int wireLength = FrameCodec.HeaderLength + frame.Payload.Length + (encrypted ? 16 : 0);
                if (firstWriteBytes <= 0 || firstWriteBytes >= wireLength)
                    throw new ArgumentOutOfRangeException("firstWriteBytes", "Split must leave bytes in both writes.");
                byte[] wire = FrameCodec.Encode(ApplySendCrypto(frame));
                WriteWireLocked(wire, 0, firstWriteBytes);
                WriteWireLocked(wire, firstWriteBytes, wire.Length - firstWriteBytes);
            }
            FramesSent++;
            LogLine("-> " + frame.Id + " split after " + firstWriteBytes + "B across two writes");
        }

        private Frame ApplySendCrypto(Frame frame)
        {
            if (_state != SessionState.Logged)
            {
                return frame;
            }
            _snonce.Increment();
            byte[] inner = GameCrypto.SecretBoxEncrypt(frame.Payload, _snonce.ToArray(), _clientPublicKey);
            return new Frame(frame.Id, inner, frame.Version);
        }

        /// <summary>Sends raw wire bytes without framing or nonce changes. Use
        /// to finish a deliberately split frame; current HBS retains its tail.</summary>
        public void SendRaw(byte[] bytes)
        {
            lock (_ioLock)
            {
                WriteWireLocked(bytes);
            }
            LogLine("-> " + bytes.Length + "B raw");
        }

        private static void ValidateSendFrame(int id, byte[] payload, int version, bool encrypted)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            int overhead = encrypted ? 16 : 0;
            if (payload.Length > FrameCodec.MaxPayloadLength - overhead)
                throw new ArgumentOutOfRangeException("payload", "Payload plus encryption tag exceeds the 24-bit frame length.");
            FrameCodec.ValidateHeader(id, payload.Length + overhead, version);
        }

        /// <summary>Caller must hold _ioLock.</summary>
        private void WriteWireLocked(byte[] wire)
        {
            WriteWireLocked(wire, 0, wire.Length);
        }

        /// <summary>Caller must hold _ioLock; used by the split-frame probe.</summary>
        private void WriteWireLocked(byte[] wire, int offset, int count)
        {
            if (_stream == null)
            {
                throw new InvalidOperationException("Not connected.");
            }
            _stream.Write(wire, offset, count);
            _stream.Flush();
            Interlocked.Add(ref _bytesOut, count);
        }

        // ------------------------------------------------------------------ waiters

        /// <summary>Registers an exclusive fresh reply waiter before writing.
        /// Ignores the legacy backlog; returns null on timeout/close, throws on
        /// cancellation. Only one such request may be active on this session.
        /// Same-ID late/unsolicited replies have no protocol correlation ID;
        /// callers should close the session after timeout before another request.</summary>
        public async Task<Frame> SendAndWaitAsync(int id, byte[] payload, int version,
            int expectedReplyId, int timeoutMs, CancellationToken cancellationToken)
        {
            if (expectedReplyId < 1 || expectedReplyId > ushort.MaxValue) throw new ArgumentOutOfRangeException("expectedReplyId");
            if (timeoutMs < 1) throw new ArgumentOutOfRangeException("timeoutMs");
            ValidateSendFrame(id, payload, version, _state == SessionState.Logged);
            cancellationToken.ThrowIfCancellationRequested();
            FreshRequest request = new FreshRequest { ReplyId = expectedReplyId };
            lock (_waiterLock)
            {
                ThrowIfClosed();
                if (_freshRequest != null) throw new InvalidOperationException("This session already has a request awaiting a fresh reply.");
                if (_waiters.ContainsKey(expectedReplyId))
                    throw new InvalidOperationException("A legacy waiter already owns this reply ID.");
                _freshRequest = request;
            }
            using (CancellationTokenRegistration canceled = cancellationToken.Register(delegate
            {
                RemoveFreshRequest(request);
                request.Completion.TrySetCanceled();
            }))
            using (CancellationTokenRegistration closed = _disposeCts.Token.Register(delegate
            {
                RemoveFreshRequest(request);
                request.Completion.TrySetResult(null);
            }))
            using (CancellationTokenSource timeout = new CancellationTokenSource())
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfClosed();
                    SendFrame(id, payload, version);
                    Task done = await Task.WhenAny(request.Completion.Task, Task.Delay(timeoutMs, timeout.Token)).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    return done == request.Completion.Task ? await request.Completion.Task.ConfigureAwait(false) : null;
                }
                finally { timeout.Cancel(); RemoveFreshRequest(request); }
            }
        }

        private void RemoveFreshRequest(FreshRequest request)
        {
            lock (_waiterLock)
            {
                if (ReferenceEquals(_freshRequest, request)) _freshRequest = null;
            }
        }

        /// <summary>Resolves with the next frame of this id, or null on timeout/close.</summary>
        public async Task<Frame> WaitFrameAsync(int id, int timeoutMs)
        {
            TaskCompletionSource<Frame> tcs = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
            RegisterWaiter(id, tcs);
            try
            {
                Task done = await Task.WhenAny(tcs.Task, Task.Delay(Math.Max(0, timeoutMs)));
                if (done != tcs.Task)
                {
                    return null;
                }
                return await tcs.Task;
            }
            finally
            {
                UnregisterWaiter(id, tcs);
            }
        }

        public async Task<Frame> WaitAnyFrameAsync(int[] ids, int timeoutMs)
        {
            List<TaskCompletionSource<Frame>> sources = new List<TaskCompletionSource<Frame>>();
            List<Task<Frame>> tasks = new List<Task<Frame>>();
            try
            {
                foreach (int id in ids)
                {
                    TaskCompletionSource<Frame> tcs = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
                    sources.Add(tcs);
                    tasks.Add(tcs.Task);
                    RegisterWaiter(id, tcs);
                }
                Task delay = Task.Delay(Math.Max(0, timeoutMs));
                Task[] all = new Task[tasks.Count + 1];
                for (int i = 0; i < tasks.Count; i++)
                {
                    all[i] = tasks[i];
                }
                all[tasks.Count] = delay;
                Task done = await Task.WhenAny(all);
                if (done == delay)
                {
                    return null;
                }
                for (int i = 0; i < tasks.Count; i++)
                {
                    if (tasks[i].IsCompleted && tasks[i].Result != null)
                    {
                        return tasks[i].Result;
                    }
                }
                return null;
            }
            finally
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    UnregisterWaiter(ids[i], sources[i]);
                    sources[i].TrySetResult(null); // release losing waiters
                }
            }
        }

        private void RegisterWaiter(int id, TaskCompletionSource<Frame> tcs)
        {
            lock (_waiterLock)
            {
                if (_freshRequest != null && _freshRequest.ReplyId == id)
                    throw new InvalidOperationException("A fresh request already owns this reply ID.");
                List<Frame> queued;
                if (_backlog.TryGetValue(id, out queued) && queued.Count > 0)
                {
                    // The frame already arrived (dispatch raced the wait).
                    Frame first = queued[0];
                    queued.RemoveAt(0);
                    tcs.TrySetResult(first);
                    return;
                }
                List<TaskCompletionSource<Frame>> list;
                if (!_waiters.TryGetValue(id, out list))
                {
                    list = new List<TaskCompletionSource<Frame>>();
                    _waiters[id] = list;
                }
                list.Add(tcs);
            }
        }

        private void UnregisterWaiter(int id, TaskCompletionSource<Frame> tcs)
        {
            lock (_waiterLock)
            {
                List<TaskCompletionSource<Frame>> list;
                if (_waiters.TryGetValue(id, out list))
                {
                    list.Remove(tcs);
                    if (list.Count == 0)
                    {
                        _waiters.Remove(id);
                    }
                }
            }
        }

        private bool CompleteWaiters(Frame frame)
        {
            TaskCompletionSource<Frame>[] toComplete;
            lock (_waiterLock)
            {
                if (_freshRequest != null && _freshRequest.ReplyId == frame.Id)
                {
                    FreshRequest request = _freshRequest;
                    _freshRequest = null;
                    request.Completion.TrySetResult(frame);
                    return true;
                }
                List<TaskCompletionSource<Frame>> list;
                if (!_waiters.TryGetValue(frame.Id, out list))
                {
                    // Nobody waiting yet — park it for the next WaitFrameAsync
                    // of this id instead of dropping it on the floor.
                    List<Frame> queued;
                    if (!_backlog.TryGetValue(frame.Id, out queued))
                    {
                        queued = new List<Frame>();
                        _backlog[frame.Id] = queued;
                    }
                    if (queued.Count < 64)
                    {
                        queued.Add(frame);
                    }
                    return false;
                }
                toComplete = list.ToArray();
                _waiters.Remove(frame.Id);
            }
            for (int i = 0; i < toComplete.Length; i++)
            {
                toComplete[i].TrySetResult(frame);
            }
            return true;
        }

        private void CloseWaiters()
        {
            List<TaskCompletionSource<Frame>> all = new List<TaskCompletionSource<Frame>>();
            // Keep receive -> waiter lock order; callbacks under the receive
            // gate may complete waiters while a connection is closing.
            lock (_pendingLock)
            {
                _pendingPostAuth.Clear();
            }
            lock (_waiterLock)
            {
                if (_freshRequest != null)
                {
                    all.Add(_freshRequest.Completion);
                    _freshRequest = null;
                }
                foreach (KeyValuePair<int, List<TaskCompletionSource<Frame>>> kv in _waiters)
                {
                    all.AddRange(kv.Value);
                }
                _waiters.Clear();
                _backlog.Clear();
            }
            for (int i = 0; i < all.Count; i++)
            {
                all[i].TrySetResult(null);
            }
        }

        // ------------------------------------------------------------------ lifecycle

        public void Close()
        {
            CloseTransport(false);
        }

        private void CloseTransport(bool preserveLoginFailure)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                if (!preserveLoginFailure) State = SessionState.Closed;
                return; // transport cleanup is idempotent
            }
            _disposeCts.Cancel();
            Stream stream;
            TcpClient client;
            lock (_connectionLock)
            {
                stream = _stream;
                client = _client;
                _stream = null;
                _client = null;
                IsTls = false;
                TransportDescription = "Disconnected";
            }
            try
            {
                // Abort socket IO before disposing SslStream so Close also
                // interrupts an in-progress handshake or blocked read/write.
                if (client != null)
                {
                    client.Close();
                }
            }
            catch (Exception)
            {
            }
            try
            {
                if (stream != null)
                {
                    stream.Close();
                }
            }
            catch (Exception)
            {
            }
            if (!preserveLoginFailure || _state != SessionState.LoginFailed)
                State = SessionState.Closed;
        }

        public void Dispose()
        {
            Close();
        }

        // ------------------------------------------------------------------ helpers

        private void LogLine(string line)
        {
            Action<string> h = Log;
            if (h != null)
            {
                h(line);
            }
        }

        internal static string HexShort(byte[] bytes)
        {
            string hex = NonceCounter.ToHex(bytes);
            return hex.Length <= 16 ? hex : hex.Substring(0, 16) + "…";
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }
    }
}
