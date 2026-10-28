using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Harness
{
    /// <summary>Coordinated local auth/close races; no HBS process or account writes.</summary>
    internal static class AuthCloseTests
    {
        internal static void Verify(Action<string, bool> check)
        {
            try { VerifyAsync(check).GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                Console.WriteLine("Auth close test error: " + error);
                check("auth-close/suite-completed", false);
            }
        }

        private static async Task VerifyAsync(Action<string, bool> check)
        {
            using (GameSession closed = new GameSession())
            {
                byte[] key = Enumerable.Range(1, 32).Select(n => (byte)n).ToArray();
                Field(closed, "_clientPublicKey").SetValue(closed, key);
                closed.Close();
                bool rejected = false;
                try { Invoke(closed, "ParseAuthOk", AuthBody(key, false), new LoginResult()); }
                catch (ObjectDisposedException) { rejected = true; }
                check("auth-close/queued-success-cannot-resurrect-closed", rejected
                    && closed.State == SessionState.Closed && !closed.IsUsable && closed.PlayerId == 0);
            }
            await RoundTrip(check, SessionState.SessionOk, false, false, false);
            await RoundTrip(check, SessionState.LoginSent, false, false, false);
            await RoundTrip(check, SessionState.Logged, false, false, false);
            await RoundTrip(check, SessionState.LoginFailed, true, false, false);
            await RoundTrip(check, null, false, true, false);
            await RoundTrip(check, null, true, false, true);
        }

        private static async Task RoundTrip(Action<string, bool> check, SessionState? closeState,
            bool denied, bool closeBeforeSuccess, bool immediateFailureEof)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using (GameSession session = new GameSession())
            {
                int triggered = 0, resurrected = 0, sawClosed = 0;
                TaskCompletionSource<bool> authWritten = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ManualResetEventSlim failureEof = new ManualResetEventSlim())
                {
                session.StateChanged += delegate(SessionState previous, SessionState next)
                {
                    if (next == SessionState.Closed) Interlocked.Exchange(ref sawClosed, 1);
                    else if (Volatile.Read(ref sawClosed) != 0) Interlocked.Exchange(ref resurrected, 1);
                    if (closeState == next) { Interlocked.Exchange(ref triggered, 1); session.Close(); }
                };
                session.Log += delegate(string line)
                {
                    if (immediateFailureEof && line.StartsWith("-> ") && line.EndsWith("B raw"))
                    {
                        authWritten.TrySetResult(true);
                        if (!failureEof.Wait(3000)) throw new TimeoutException("Failure EOF was not observed while auth send was paused.");
                    }
                    if (closeBeforeSuccess && line.StartsWith("<- burst ids:"))
                    { Interlocked.Exchange(ref triggered, 1); session.Close(); }
                };
                Task server = Task.Run(async delegate
                {
                    using (TcpClient peer = await listener.AcceptTcpClientAsync())
                    using (NetworkStream stream = peer.GetStream())
                    {
                        try
                        {
                            Frame request = await ReadFrame(stream);
                            if (request.Id != MessageIds.SessionRequest) throw new InvalidDataException("Expected 10100.");
                            ByteWriter handshake = new ByteWriter();
                            handshake.AddInt(24); handshake.AddBytes(new byte[24]);
                            byte[] wire = FrameCodec.Encode(MessageIds.HandshakeSuccess, handshake.ToArray(), 0);
                            await stream.WriteAsync(wire, 0, wire.Length);
                            Frame login = await ReadFrame(stream);
                            if (login.Id != MessageIds.Authentication) throw new InvalidDataException("Expected 10101.");
                            if (immediateFailureEof) await Bounded(authWritten.Task, 3000);
                            else if (!await WaitForAuthWaiter(session)) return;
                            byte[] clientKey = login.Payload.Take(32).ToArray();
                            byte[] opened = GameCrypto.PublicBoxDecrypt(login.Payload.Skip(32).ToArray(),
                                GameCrypto.LoginNonce(clientKey, ServerKeys.PublicKey), ServerKeys.PrivateKey, clientKey);
                            byte[] snonce = opened.Skip(24).Take(24).ToArray();
                            byte[] reply = GameCrypto.PublicBoxEncrypt(AuthBody(clientKey, denied),
                                GameCrypto.AuthReplyNonce(snonce, clientKey, ServerKeys.PublicKey), ServerKeys.PrivateKey, clientKey);
                            byte[] auth = FrameCodec.Encode(denied ? MessageIds.AuthenticationFailed : MessageIds.AuthenticationOk, reply, 0);
                            if (immediateFailureEof)
                            {
                                // Prevent the login continuation from publishing a
                                // state until the receive pump has observed EOF.
                                lock (Field(session, "_connectionLock").GetValue(session))
                                {
                                    stream.Write(auth, 0, auth.Length);
                                    peer.Close();
                                    if (!SpinWait.SpinUntil(() => (int)Field(session, "_disposed").GetValue(session) != 0, 2000))
                                        throw new TimeoutException("Receive pump did not observe immediate failure EOF.");
                                }
                                failureEof.Set();
                                return;
                            }
                            if (!denied)
                            {
                                NonceCounter nonce = new NonceCounter(new byte[24]);
                                nonce.Increment();
                                byte[] home = FrameCodec.Encode(MessageIds.OwnHomeData,
                                    GameCrypto.SecretBoxEncrypt(new byte[] { 1 }, nonce.ToArray(), clientKey), 0);
                                auth = auth.Concat(home).ToArray();
                            }
                            await stream.WriteAsync(auth, 0, auth.Length);
                            await stream.ReadAsync(new byte[1], 0, 1);
                        }
                        catch (IOException) when ((int)Field(session, "_disposed").GetValue(session) != 0) { }
                        catch (ObjectDisposedException) when ((int)Field(session, "_disposed").GetValue(session) != 0) { }
                    }
                });
                try
                {
                    GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", port, 100123, "fixture");
                    options.HandshakeTimeoutMs = options.BurstTimeoutMs = 1000;
                    await session.ConnectAsync(options);
                    Task<LoginResult> login = session.LoginAsync(options);
                    await Bounded(login, 4000);
                    LoginResult result = await login;
                    if (immediateFailureEof)
                        for (int i = 0; i < 200 && session.State != SessionState.Closed; i++) await Task.Delay(1);
                    string label = immediateFailureEof ? "received-failure-with-immediate-eof" :
                        closeBeforeSuccess ? "close-before-success-return" : "reentrant-" + closeState;
                    check("auth-close/" + label + "-outcome", denied
                        ? result.Outcome == LoginOutcome.AuthFailed && result.ErrorCode == 8
                        : result.Outcome == LoginOutcome.TransportFailed);
                    check("auth-close/" + label + "-stays-closed", session.State == SessionState.Closed
                        && !session.IsUsable && !session.IsTls && session.TransportDescription == "Disconnected"
                        && Volatile.Read(ref resurrected) == 0);
                    if (!immediateFailureEof) check("auth-close/" + label + "-triggered", Volatile.Read(ref triggered) == 1);
                    session.Close();
                    await Bounded(server, 4000);
                }
                finally { failureEof.Set(); session.Close(); listener.Stop(); }
                }
            }
        }

        private static byte[] AuthBody(byte[] key, bool denied)
        {
            ByteWriter body = new ByteWriter();
            body.AddBytes(new byte[24]); body.AddBytes(key);
            if (denied)
            {
                body.AddInt(8);
                for (int i = 0; i < 5; i++) body.AddString(string.Empty);
                body.AddInt(0);
            }
            else { body.AddLong(100123); body.AddLong(100123); body.AddString("fixture-token"); }
            return body.ToArray();
        }

        private static async Task<bool> WaitForAuthWaiter(GameSession session)
        {
            for (int i = 0; i < 1000; i++)
            {
                if (HasAuthWaiter(session)) return true;
                if (session.State == SessionState.Closed) return false;
                await Task.Delay(1);
            }
            throw new TimeoutException("Auth reply waiter was not registered.");
        }

        private static bool HasAuthWaiter(GameSession session)
        {
            lock (Field(session, "_waiterLock").GetValue(session))
            {
                IDictionary waiters = (IDictionary)Field(session, "_waiters").GetValue(session);
                return waiters.Contains(MessageIds.AuthenticationFailed) && waiters.Contains(MessageIds.AuthenticationOk);
            }
        }

        private static async Task<Frame> ReadFrame(Stream stream)
        {
            byte[] header = new byte[FrameCodec.HeaderLength];
            await ReadExact(stream, header);
            int length = (header[2] << 16) | (header[3] << 8) | header[4];
            if (length > 8192) throw new InvalidDataException("Unexpected auth fixture frame size.");
            byte[] payload = new byte[length];
            await ReadExact(stream, payload);
            return new Frame((header[0] << 8) | header[1], payload, (header[5] << 8) | header[6]);
        }

        private static async Task ReadExact(Stream stream, byte[] bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                int read = await stream.ReadAsync(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static async Task Bounded(Task operation, int milliseconds)
        {
            if (await Task.WhenAny(operation, Task.Delay(milliseconds)) != operation)
                throw new TimeoutException("Auth close fixture exceeded " + milliseconds + " ms.");
            await operation;
        }

        private static FieldInfo Field(object instance, string name)
        { return instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance); }

        private static void Invoke(object instance, string name, params object[] arguments)
        {
            try { instance.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(instance, arguments); }
            catch (TargetInvocationException error) { throw error.InnerException ?? error; }
        }
    }
}
