using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Harness
{
    /// <summary>Boundaries and reply layouts traced directly from the HBS source.</summary>
    internal static class ProtocolBoundaryTests
    {
        internal static void VerifyFraming(Action<string, bool> check)
        {
            byte[] empty = new byte[0];
            List<Frame> frames;
            int consumed;
            byte[] limits = FrameCodec.Encode(ushort.MaxValue, empty, ushort.MaxValue);
            check("frame/u16-boundaries", FrameCodec.TryDecode(limits, 0, limits.Length, out frames, out consumed)
                && frames.Count == 1 && frames[0].Id == ushort.MaxValue && frames[0].Version == ushort.MaxValue
                && frames[0].Payload.Length == 0 && consumed == FrameCodec.HeaderLength);

            // A maximum u24 length is legal, but its incomplete body is retained
            // without allocating the missing 16 MiB from an untrusted header.
            byte[] maximumHeader = { 0, 1, 255, 255, 255, 0, 1 };
            check("frame/max-u24-incomplete", !FrameCodec.TryDecode(maximumHeader, 0, maximumHeader.Length, out frames, out consumed)
                && frames.Count == 0 && consumed == 0);
            byte[] padded = new byte[limits.Length + 2];
            Array.Copy(limits, 0, padded, 1, limits.Length);
            check("frame/decode-nonzero-offset", FrameCodec.TryDecode(padded, 1, limits.Length, out frames, out consumed)
                && frames.Count == 1 && consumed == limits.Length && frames[0].Id == ushort.MaxValue);
            check("frame/decode-empty-end", !FrameCodec.TryDecode(padded, padded.Length, 0, out frames, out consumed)
                && consumed == 0 && frames.Count == 0);

            Throws<ArgumentNullException>(check, "frame/null-frame", () => FrameCodec.Encode((Frame)null));
            Throws<ArgumentOutOfRangeException>(check, "frame/negative-id", () => FrameCodec.Encode(-1, empty, 0));
            Throws<ArgumentOutOfRangeException>(check, "frame/id-overflow", () => FrameCodec.Encode(65536, empty, 0));
            Throws<ArgumentOutOfRangeException>(check, "frame/negative-version", () => FrameCodec.Encode(1, empty, -1));
            Throws<ArgumentOutOfRangeException>(check, "frame/version-overflow", () => FrameCodec.Encode(1, empty, 65536));
            Throws<ArgumentOutOfRangeException>(check, "frame/payload-overflow", () => FrameCodec.Encode(1, new byte[FrameCodec.MaxPayloadLength + 1], 0));
            Throws<ArgumentNullException>(check, "frame/null-buffer", () => Decode(null, 0, 0));
            Throws<ArgumentOutOfRangeException>(check, "frame/negative-offset", () => Decode(padded, -1, 0));
            Throws<ArgumentOutOfRangeException>(check, "frame/offset-past-end", () => Decode(padded, padded.Length + 1, 0));
            Throws<ArgumentOutOfRangeException>(check, "frame/negative-count", () => Decode(padded, 0, -1));
            Throws<ArgumentOutOfRangeException>(check, "frame/count-past-end", () => Decode(padded, 1, padded.Length));
            Throws<ArgumentOutOfRangeException>(check, "frame/count-overflow", () => Decode(padded, 1, int.MaxValue));
            Throws<ArgumentOutOfRangeException>(check, "frame/offset-overflow", () => Decode(padded, int.MaxValue, 1));

            // This used to overflow position + count, bypass the availability
            // check and attempt an enormous allocation instead of a bounded read.
            ByteReader reader = new ByteReader(new byte[] { 1, 2 });
            reader.ReadByte();
            Throws<EndOfStreamException>(check, "reader/read-size-overflow", () => reader.ReadBytes(int.MaxValue));
            check("reader/failed-read-keeps-offset", reader.Position == 1 && reader.ReadByte() == 2);

            using (GameSession session = new GameSession())
            {
                byte[] initial = new byte[24];
                initial[0] = 12;
                SetField(session, "_state", SessionState.Logged);
                SetField(session, "_snonce", new NonceCounter(initial));
                SetField(session, "_clientPublicKey", Enumerable.Range(1, 32).Select(n => (byte)n).ToArray());
                string nonce = session.SNonceHex;
                Throws<InvalidOperationException>(check, "session/auth-requires-login-fsm", () => session.SendFrame(10101, empty, 1));
                Throws<InvalidOperationException>(check, "session/session-request-requires-fresh-session", () => session.SendFrame(10100, empty, 1));
                Throws<ArgumentOutOfRangeException>(check, "session/reject-id-before-nonce", () => session.SendFrame(-1, empty, 1));
                Throws<ArgumentOutOfRangeException>(check, "session/reject-version-before-nonce", () => session.SendFrame(10108, empty, 65536));
                // Plaintext fits u24, but its 16-byte SecretBox tag does not.
                Throws<ArgumentOutOfRangeException>(check, "session/reject-tag-overflow-before-nonce", () => session.SendFrame(10108, new byte[FrameCodec.MaxPayloadLength], 1));
                Throws<ArgumentOutOfRangeException>(check, "session/coalesced-second-invalid-before-nonce",
                    () => session.SendCoalesced(new Frame(10108, empty, 1), new Frame(-1, empty, 1)));
                Throws<ArgumentNullException>(check, "session/reject-null-trailer-before-nonce",
                    () => session.SendFrameWithTrailer(10108, empty, 1, null));
                Throws<ArgumentOutOfRangeException>(check, "session/reject-zero-split-before-nonce",
                    () => session.SendFragmentedFrame(new Frame(10108, empty, 1), 0));
                Throws<ArgumentOutOfRangeException>(check, "session/reject-whole-frame-split-before-nonce",
                    () => session.SendFragmentedFrame(new Frame(10108, empty, 1), FrameCodec.HeaderLength + 16));
                Throws<ArgumentOutOfRangeException>(check, "session/reject-overflow-split-before-nonce",
                    () => session.SendFragmentedFrame(new Frame(10108, empty, 1), int.MaxValue));
                check("session/invalid-send-preserves-nonce", session.SNonceHex == nonce && session.FramesSent == 0 && session.BytesOut == 0);
            }
        }

        internal static void VerifyAuthReplies(Action<string, bool> check)
        {
            byte[] clientKey = Enumerable.Range(1, 32).Select(n => (byte)n).ToArray();
            byte[] initialNonce = Enumerable.Range(160, 24).Select(n => (byte)n).ToArray();
            using (GameSession session = new GameSession())
            {
                SetField(session, "_clientPublicKey", clientKey);
                List<string> logs = new List<string>();
                session.Log += logs.Add;
                LoginResult result = new LoginResult();
                // UCS.Packets.Messages.Server/Authentication_OK.cs:29-45,54:
                // RNonce + Device.Keys.PublicKey + the two IDs and server token.
                byte[] fixture = AuthOkFixture(initialNonce, clientKey);
                Invoke(session, "ParseAuthOk", fixture, result);
                check("auth-ok/client-key-prefix", !logs.Any(line => line.Contains("differs")));
                check("auth-ok/nonce-offset", session.RNonceHex == new NonceCounter(initialNonce).ToString());
                check("auth-ok/body-offset", result.PlayerId == 4295067322L && session.PlayerId == result.PlayerId && result.ServerToken == "server-token-é");

                logs.Clear();
                Invoke(session, "ParseAuthOk", AuthOkFixture(initialNonce, ServerKeys.PublicKey), new LoginResult());
                check("auth-ok/wrong-echo-warns", logs.Count(line => line.Contains("embedded session key differs")) == 1);
                Throws<InvalidDataException>(check, "auth-ok/short-prefix-rejected", () => Invoke(session, "ParseAuthOk", new byte[55], new LoginResult()));
            }

            // UCS.Packets.Messages.Server/Authentication_Failed.cs:39-45,58:
            // the same 56-byte prefix, then ALL six fields, including RemainingTime.
            ByteWriter failed = Prefix(initialNonce, clientKey);
            failed.AddInt(10);
            failed.AddString("fingerprint");
            failed.AddString(null);
            failed.AddString("https://content.example/é");
            failed.AddString("https://update.example/");
            failed.AddString("Maintenance 中");
            failed.AddInt(86400);
            byte[] failureFixture = failed.ToArray();
            LoginResult denied = new LoginResult();
            Invoke(null, "ParseAuthFailed", failureFixture, denied);
            check("auth-failed/body-offset", denied.ErrorCode == 10 && denied.Reason == "Maintenance 中");
            check("auth-failed/urls", denied.ContentUrl == "https://content.example/é" && denied.UpdateUrl == "https://update.example/");
            check("auth-failed/remaining-time", denied.RemainingTime == 86400);
            Throws<InvalidDataException>(check, "auth-failed/short-prefix-rejected", () => Invoke(null, "ParseAuthFailed", new byte[55], new LoginResult()));
            Throws<EndOfStreamException>(check, "auth-failed/truncated-time-rejected",
                () => Invoke(null, "ParseAuthFailed", failureFixture.Take(failureFixture.Length - 1).ToArray(), new LoginResult()));

            using (GameSession incomplete = new GameSession())
            {
                SetField(incomplete, "_clientPublicKey", clientKey);
                SetField(incomplete, "_state", SessionState.LoginSent);
                LoginResult result = new LoginResult();
                Throws<EndOfStreamException>(check, "auth-ok/truncated-body-rejected",
                    () => Invoke(incomplete, "ParseAuthOk", AuthOkFixture(initialNonce, clientKey).Take(56 + 16 + 2).ToArray(), result));
                check("auth-ok/truncated-body-not-published", incomplete.State == SessionState.LoginSent
                    && incomplete.RNonceHex == null && incomplete.PlayerId == 0 && result.PlayerId == 0);
            }
            VerifyAuthCallbackSend(check, clientKey, initialNonce);
        }

        private static void VerifyAuthCallbackSend(Action<string, bool> check, byte[] clientKey, byte[] initialRNonce)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using (TcpClient sender = new TcpClient())
                {
                    sender.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                    using (TcpClient receiver = listener.AcceptTcpClient())
                    using (GameSession session = new GameSession())
                    {
                        receiver.ReceiveTimeout = 3000;
                        byte[] initialSNonce = new byte[24];
                        initialSNonce[0] = 40;
                        SetField(session, "_state", SessionState.LoginSent);
                        SetField(session, "_stream", sender.GetStream());
                        SetField(session, "_clientPublicKey", clientKey);
                        SetField(session, "_snonce", new NonceCounter(initialSNonce));
                        SetField(session, "_decryptPhase", true);
                        NonceCounter receivedNonce = new NonceCounter(initialRNonce);
                        receivedNonce.Increment();
                        Invoke(session, "DispatchFrame", new Frame(24101,
                            GameCrypto.SecretBoxEncrypt(new byte[] { 1 }, receivedNonce.ToArray(), clientKey), 1));

                        LoginResult result = new LoginResult();
                        bool callbackLogged = false, callbackMetadata = false;
                        byte[] replyBody = { 0xA5, 0x5A };
                        session.FrameReceived += frame =>
                        {
                            callbackLogged = session.State == SessionState.Logged;
                            callbackMetadata = session.PlayerId == 4295067322L && result.PlayerId == session.PlayerId && result.ServerToken == "server-token-é";
                            session.SendFrame(10108, replyBody, 1);
                        };
                        Invoke(session, "ParseAuthOk", AuthOkFixture(initialRNonce, clientKey), result);
                        check("auth-ok/callback-sees-logged-state", callbackLogged && callbackMetadata);

                        NetworkStream stream = receiver.GetStream();
                        byte[] header = ReadExact(stream, FrameCodec.HeaderLength);
                        int bodyLength = (header[2] << 16) | (header[3] << 8) | header[4];
                        if (bodyLength > 1024) throw new InvalidDataException("Unexpected callback test frame length.");
                        byte[] body = ReadExact(stream, bodyLength);
                        NonceCounter sentNonce = new NonceCounter(initialSNonce);
                        sentNonce.Increment();
                        byte[] plain = bodyLength >= 16 ? GameCrypto.SecretBoxDecrypt(body, sentNonce.ToArray(), clientKey) : null;
                        check("auth-ok/callback-send-is-secretboxed", ((header[0] << 8) | header[1]) == 10108
                            && bodyLength == replyBody.Length + 16 && plain != null && plain.SequenceEqual(replyBody));
                        check("auth-ok/callback-send-counts-one-frame", session.FramesSent == 1
                            && session.BytesOut == FrameCodec.HeaderLength + replyBody.Length + 16 && session.SNonceHex == sentNonce.ToString());
                    }
                }
            }
            finally { listener.Stop(); }
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] bytes = new byte[count];
            int read = 0;
            while (read < bytes.Length)
            {
                int next = stream.Read(bytes, read, bytes.Length - read);
                if (next == 0) throw new EndOfStreamException("Callback test socket closed before its frame completed.");
                read += next;
            }
            return bytes;
        }

        private static ByteWriter Prefix(byte[] nonce, byte[] clientKey)
        {
            ByteWriter writer = new ByteWriter();
            writer.AddBytes(nonce);
            writer.AddBytes(clientKey);
            return writer;
        }

        private static byte[] AuthOkFixture(byte[] nonce, byte[] clientKey)
        {
            ByteWriter writer = Prefix(nonce, clientKey);
            writer.AddLong(4295067322L);
            writer.AddLong(4295067322L);
            writer.AddString("server-token-é");
            writer.AddString("");
            writer.AddString(null);
            writer.AddInt(30);
            writer.AddInt(125);
            writer.AddInt(1);
            writer.AddString("prod");
            writer.AddString("");
            writer.AddString("30HB");
            writer.AddString("");
            writer.AddString("");
            writer.AddByte(0);
            writer.AddString("");
            writer.AddInt(0);
            return writer.ToArray();
        }

        private static void Decode(byte[] buffer, int offset, int count)
        {
            List<Frame> frames;
            int consumed;
            FrameCodec.TryDecode(buffer, offset, count, out frames, out consumed);
        }

        private static void SetField(object owner, string name, object value)
        {
            owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);
        }

        private static void Invoke(object owner, string name, params object[] arguments)
        {
            try
            {
                typeof(GameSession).GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic).Invoke(owner, arguments);
            }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
        }

        private static void Throws<T>(Action<string, bool> check, string name, Action action) where T : Exception
        {
            bool expected = false;
            try { action(); }
            catch (T) { expected = true; }
            catch (Exception ex) { Console.WriteLine("  " + name + " raised " + ex.GetType().Name + " instead of " + typeof(T).Name); }
            check(name, expected);
        }
    }
}
