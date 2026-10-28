using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Crypto.TweetNaCl;
using Hbs.Core.Game;
using Hbs.Core.Protocol;
using Hbs.Core.Text;
using Hbs.Core.WebApi;

namespace Hbs.Harness
{
    /// <summary>
    /// Known-answer tests. `crypto` validates the C# crypto (a verbatim copy of
    /// the server's TweetNaCl transcription) against Vectors/vectors.json — the
    /// same file `mockserver.py --selftest` validates the independent Python
    /// implementation against. Agreement of both on the same vectors, plus the
    /// C#↔Python e2e login, is the evidence chain.
    /// </summary>
    public static class SelfTests
    {
        private static List<string> _failures;

        private static void Check(string name, bool condition)
        {
            if (!condition)
            {
                _failures.Add(name);
                Console.WriteLine("  FAIL " + name);
            }
        }

        private static void CheckHex(string name, byte[] actual, string expectedHex)
        {
            Check(name, actual != null && HexDump.ToHex(actual) == expectedHex.ToLowerInvariant());
        }

        public static string FindVectorsPath()
        {
            string repoRoot = MockProcess.FindRepoRoot();
            return Path.Combine(repoRoot, "src", "Hbs.Harness", "Vectors", "vectors.json");
        }

        private static Dictionary<string, object> LoadVectors()
        {
            string path = FindVectorsPath();
            string text = File.ReadAllText(path);
            return MiniJson.ParseObject(text);
        }

        private static List<object> VectorList(Dictionary<string, object> doc, string key)
        {
            object value;
            doc.TryGetValue(key, out value);
            return (List<object>)value;
        }

        // ------------------------------------------------------------------ crypto

        public static int RunCrypto()
        {
            _failures = new List<string>();
            Dictionary<string, object> vectors = LoadVectors();
            List<object> x25519 = VectorList(vectors, "x25519");

            foreach (object item in x25519)
            {
                Dictionary<string, object> t = (Dictionary<string, object>)item;
                string name = MiniJson.GetString((Dictionary<string, object>)item, "name");
                byte[] scalar = HexDump.FromHex(MiniJson.GetString(t, "scalar"));
                byte[] u = HexDump.FromHex(MiniJson.GetString(t, "u"));
                byte[] expected = HexDump.FromHex(MiniJson.GetString(t, "expected"));
                byte[] q = new byte[32];
                curve25519.crypto_scalarmult(q, scalar, u);
                CheckHex("x25519/" + name, q, HexDump.ToHex(expected));
            }

            // §6.1 composition: public-from-private, raw shared via scalarmult,
            // and beforenm symmetry (the RFC's K is the RAW scalarmult output;
            // SharedKey is hsalsa20(K) and must agree both ways).
            Dictionary<string, object> rfc61 = (Dictionary<string, object>)x25519[x25519.Count - 1];
            byte[] aliceSk = HexDump.FromHex(MiniJson.GetString(rfc61, "scalar"));
            byte[] bobSk = HexDump.FromHex(MiniJson.GetString(rfc61, "bob_private"));
            byte[] alicePub = HexDump.FromHex(MiniJson.GetString(rfc61, "alice_public"));
            byte[] bobPub = HexDump.FromHex(MiniJson.GetString(rfc61, "u"));
            byte[] shared = HexDump.FromHex(MiniJson.GetString(rfc61, "expected"));
            CheckHex("x25519/6.1 pub(alice)", GameCrypto.PublicKeyFromPrivate(aliceSk), HexDump.ToHex(alicePub));
            CheckHex("x25519/6.1 pub(bob)", GameCrypto.PublicKeyFromPrivate(bobSk), HexDump.ToHex(bobPub));
            byte[] rawShared = new byte[32];
            curve25519.crypto_scalarmult(rawShared, aliceSk, bobPub);
            CheckHex("x25519/6.1 raw shared", rawShared, HexDump.ToHex(shared));
            CheckHex("x25519/6.1 beforenm(a,b)", GameCrypto.SharedKey(aliceSk, bobPub), HexDump.ToHex(GameCrypto.SharedKey(bobSk, alicePub)));

            // secretbox: the authoritative libsodium vector (wire form MAC||ct).
            Dictionary<string, object> sb = (Dictionary<string, object>)vectors["secretbox"];
            byte[] key = HexDump.FromHex(MiniJson.GetString(sb, "key"));
            byte[] nonce = HexDump.FromHex(MiniJson.GetString(sb, "nonce"));
            byte[] plain = HexDump.FromHex(MiniJson.GetString(sb, "plaintext"));
            byte[] boxed = HexDump.FromHex(MiniJson.GetString(sb, "boxed"));
            CheckHex("secretbox/encrypt", GameCrypto.SecretBoxEncrypt(plain, nonce, key), HexDump.ToHex(boxed));
            CheckHex("secretbox/decrypt", GameCrypto.SecretBoxDecrypt(boxed, nonce, key), HexDump.ToHex(plain));
            byte[] tampered = (byte[])boxed.Clone();
            tampered[tampered.Length / 2] ^= 0x40;
            Check("secretbox/tamper-rejected", GameCrypto.SecretBoxDecrypt(tampered, nonce, key) == null);

            foreach (object item in VectorList(vectors, "blake2b24"))
            {
                Dictionary<string, object> t = (Dictionary<string, object>)item;
                byte[] message = HexDump.FromHex(MiniJson.GetString(t, "message"));
                string digest = MiniJson.GetString(t, "digest");
                CheckHex("blake2b24/" + message.Length + "B", GameCrypto.Blake2B24(message), digest);
            }

            // server identity sanity: pub = base(sk), NonceKey = 24 zeros
            CheckHex("server-keys/pub-from-private", GameCrypto.PublicKeyFromPrivate(ServerKeys.PrivateKey), HexDump.ToHex(ServerKeys.PublicKey));
            bool zeroNonce = true;
            foreach (byte b in ServerKeys.NonceKey)
            {
                zeroNonce &= b == 0;
            }
            Check("server-keys/noncekey-zeros", ServerKeys.NonceKey.Length == 24 && zeroNonce);

            Report("crypto");
            return _failures.Count == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ framing

        public static int RunFraming()
        {
            _failures = new List<string>();

            // header layout: u16 id | u24 len | u16 version, all big-endian
            byte[] wire = FrameCodec.Encode(0x0102, new byte[] { 0xAA, 0xBB, 0xCC }, 0x0304);
            Check("frame/total-length", wire.Length == 10);
            Check("frame/id-be", wire[0] == 0x01 && wire[1] == 0x02);
            Check("frame/len-u24-be", wire[2] == 0x00 && wire[3] == 0x00 && wire[4] == 0x03);
            Check("frame/version-be", wire[5] == 0x03 && wire[6] == 0x04);

            // two frames coalesced in one buffer decode together
            byte[] two = FrameCodec.EncodeAll(new List<Frame>
            {
                new Frame(10108, new byte[] { 1 }, 1),
                new Frame(10108, new byte[] { }, 1)
            });
            List<Frame> frames;
            int consumed;
            Check("frame/coalesced-decode", FrameCodec.TryDecode(two, 0, two.Length, out frames, out consumed));
            Check("frame/coalesced-count", frames != null && frames.Count == 2);
            Check("frame/coalesced-consumed", consumed == two.Length);
            Check("frame/coalesced-payloads", frames[0].Payload.Length == 1 && frames[1].Payload.Length == 0);

            // a partial second frame is NOT consumed (stays buffered)
            byte[] truncated = new byte[two.Length - 1];
            Array.Copy(two, truncated, truncated.Length);
            Check("frame/partial-reported", FrameCodec.TryDecode(truncated, 0, truncated.Length, out frames, out consumed));
            Check("frame/partial-count", frames.Count == 1);
            Check("frame/partial-consumed", consumed == 8);

            // less than a header: nothing decoded, nothing consumed
            Check("!frame/header-incomplete", !FrameCodec.TryDecode(new byte[] { 1, 2, 3 }, 0, 3, out frames, out consumed) && frames.Count == 0 && consumed == 0);

            // ByteWriter/ByteReader mirror the server's Reader/Writer
            ByteWriter w = new ByteWriter();
            w.AddInt(0x01020304);
            w.AddUInt24(0x0A0B0C);
            w.AddLong(-2L);
            w.AddString(null);
            w.AddString("");
            w.AddString("héllo");
            byte[] blob = w.ToArray();
            Check("writer/len-u24", blob[4] == 0x0A && blob[5] == 0x0B && blob[6] == 0x0C);
            Check("writer/string-null-is-minus-one", blob[15] == 0xFF && blob[16] == 0xFF && blob[17] == 0xFF && blob[18] == 0xFF);

            ByteReader r = new ByteReader(blob);
            Check("reader/int-be", r.ReadInt32() == 0x01020304);
            Check("reader/int24", r.ReadInt24() == 0x0A0B0C);
            Check("reader/long-be", r.ReadInt64() == -2L);
            Check("reader/string-null", r.ReadString() == null);
            Check("reader/string-empty", r.ReadString() == "");
            Check("reader/string-utf8", r.ReadString() == "héllo");

            // strict booleans, like the server's Reader.ReadBoolean
            Check("reader/bool-false", new ByteReader(new byte[] { 0 }).ReadBoolean() == false);
            Check("reader/bool-true", new ByteReader(new byte[] { 1 }).ReadBoolean() == true);
            bool threw = false;
            try
            {
                new ByteReader(new byte[] { 2 }).ReadBoolean();
            }
            catch (FormatException)
            {
                threw = true;
            }
            Check("reader/bool-strict", threw);

            // nonce ripple: +2 little-endian per step, with byte carry
            byte[] nonceBytes = new byte[24];
            nonceBytes[0] = 0xFE;
            nonceBytes[1] = 0x00;
            nonceBytes[2] = 0x01;
            NonceCounter nonce = new NonceCounter(nonceBytes);
            nonce.Increment(2);
            byte[] after = nonce.ToArray();
            Check("nonce/ripple-carry", after[0] == 0x00 && after[1] == 0x01 && after[2] == 0x01);

            ProtocolBoundaryTests.VerifyFraming(Check);

            Report("framing");
            return _failures.Count == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ json

        public static int RunJson()
        {
            _failures = new List<string>();
            Dictionary<string, object> doc = MiniJson.ParseObject(
                "{\"a\":1,\"b\":\"x\\u0041y\",\"c\":[1,2,{\"d\":true}],\"e\":null,\"f\":-3.5,\"g\":\"esc\\n\\\"\\\\\"}");
            Check("json/long", MiniJson.GetLong(doc, "a") == 1);
            Check("json/escaped-u", MiniJson.GetString(doc, "b") == "xAy");
            Check("json/escapes", MiniJson.GetString(doc, "g") == "esc\n\"\\");
            Check("json/null", doc.ContainsKey("e") && doc["e"] == null);
            List<object> c = (List<object>)doc["c"];
            Check("json/nested", c.Count == 3 && (bool)((Dictionary<string, object>)c[2])["d"]);
            Check("json/double", doc["f"] is double && Math.Abs((double)doc["f"] + 3.5) < 1e-9);
            Check("json/fallback-long", MiniJson.GetLong(doc, "missing", 7) == 7);
            Check("json/fallback-string", MiniJson.GetString(doc, "missing", "fb") == "fb");

            Dictionary<string, object> round = new Dictionary<string, object>();
            round["n"] = 42L;
            round["s"] = "quote\"slash/";
            round["list"] = new List<object> { 1L, "two", null, true };
            string serialized = MiniJson.Serialize(round);
            Dictionary<string, object> back = MiniJson.ParseObject(serialized);
            Check("json/roundtrip", MiniJson.GetLong(back, "n") == 42
                && MiniJson.GetString(back, "s") == "quote\"slash/"
                && ((List<object>)back["list"]).Count == 4);

            bool bad = false;
            try
            {
                MiniJson.Parse("{\"a\":}");
            }
            catch (FormatException)
            {
                bad = true;
            }
            Check("json/malformed-rejected", bad);

            Report("json");
            return _failures.Count == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ roundtrip (C#-internal)

        public static int RunRoundtrip()
        {
            _failures = new List<string>();

            GameCrypto.KeyPair pair = GameCrypto.GenerateKeyPair(delegate(byte[] buf)
            {
                RandomNumberGenerator.Fill(buf);
                return buf;
            });
            Check("roundtrip/keypair-lengths", pair.PublicKey.Length == 32 && pair.PrivateKey.Length == 32);

            byte[] nonce = new byte[24];
            RandomNumberGenerator.Fill(nonce);
            byte[] message = Encoding.UTF8.GetBytes("roundtrip message é中");
            byte[] boxed = GameCrypto.PublicBoxEncrypt(message, nonce, pair.PrivateKey, pair.PublicKey);
            CheckHex("roundtrip/publicbox", GameCrypto.PublicBoxDecrypt(boxed, nonce, pair.PrivateKey, pair.PublicKey), HexDump.ToHex(message));

            // Documented server quirk: PublicBox.Decrypt routes crypto_box_afternm
            // to crypto_secretbox (the ENCRYPT direction), so it never verifies a
            // MAC and never fails — a tampered box decrypts to deterministic
            // garbage, exactly like the real server's login path.
            byte[] flipped = (byte[])boxed.Clone();
            flipped[20] ^= 0x01;
            byte[] garbage = null;
            bool publicBoxThrew = false;
            try
            {
                garbage = GameCrypto.PublicBoxDecrypt(flipped, nonce, pair.PrivateKey, pair.PublicKey);
            }
            catch (Exception)
            {
                publicBoxThrew = true;
            }
            Check("roundtrip/publicbox-tamper-never-verifies", !publicBoxThrew && garbage != null
                && HexDump.ToHex(garbage) != HexDump.ToHex(message));

            byte[] boxed2 = GameCrypto.SecretBoxEncrypt(message, nonce, pair.PublicKey);
            CheckHex("roundtrip/secretbox", GameCrypto.SecretBoxDecrypt(boxed2, nonce, pair.PublicKey), HexDump.ToHex(message));
            Check("roundtrip/secretbox-wrong-key", GameCrypto.SecretBoxDecrypt(boxed2, nonce, pair.PrivateKey) == null);

            // Second server quirk: the MAC is checked with a crypto_verify_16
            // transcription that compares only 15 bytes — the LAST tag byte is
            // never tested. Flipping MAC[15] decrypts fine; any other byte rejects.
            byte[] lastTagFlipped = (byte[])boxed2.Clone();
            lastTagFlipped[15] ^= 0x01;
            CheckHex("roundtrip/secretbox-last-tag-unchecked",
                GameCrypto.SecretBoxDecrypt(lastTagFlipped, nonce, pair.PublicKey), HexDump.ToHex(message));
            byte[] firstTagFlipped = (byte[])boxed2.Clone();
            firstTagFlipped[0] ^= 0x01;
            Check("roundtrip/secretbox-first-tag-checked",
                GameCrypto.SecretBoxDecrypt(firstTagFlipped, nonce, pair.PublicKey) == null);

            // template -> frame -> decode roundtrip
            MessageTemplate template = TemplateFactory.CreateSessionRequest();
            byte[] framed = template.EncodeFrame();
            List<Frame> frames;
            int consumed;
            FrameCodec.TryDecode(framed, 0, framed.Length, out frames, out consumed);
            Check("roundtrip/template-frame-id", frames.Count == 1 && frames[0].Id == 10100);
            CheckHex("roundtrip/template-frame-payload", frames[0].Payload, HexDump.ToHex(template.EncodePayload()));

            // fixed keys reproduce the exact login wire the mock decrypts
            byte[] fixedPriv = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                fixedPriv[i] = (byte)(i + 1);
            }
            byte[] fixedPub = GameCrypto.PublicKeyFromPrivate(fixedPriv);
            byte[] serverPub = ServerKeys.PublicKey;
            byte[] loginPlain = new byte[24];
            byte[] loginNonce = GameCrypto.LoginNonce(fixedPub, serverPub);
            byte[] loginBox = GameCrypto.PublicBoxEncrypt(loginPlain, loginNonce, fixedPriv, serverPub);
            CheckHex("roundtrip/login-box-opens",
                GameCrypto.PublicBoxDecrypt(loginBox, GameCrypto.LoginNonce(fixedPub, serverPub), ServerKeys.PrivateKey, fixedPub),
                HexDump.ToHex(loginPlain));

            Check("roundtrip/auth-burst-receive-order", GameSessionOrderingTests.Verify());

            ProtocolBoundaryTests.VerifyAuthReplies(Check);

            AuthCloseTests.Verify(Check);

            TlsClientTests.Verify(Check);

            Report("roundtrip");
            return _failures.Count == 0 ? 0 : 1;
        }

        public static int RunScenarios() { return ScenarioTests.Run(); }

        private static void Report(string name)
        {
            if (_failures.Count == 0)
            {
                Console.WriteLine("selftest " + name + ": PASS");
            }
            else
            {
                Console.WriteLine("selftest " + name + ": FAIL (" + _failures.Count + ")");
            }
        }
    }
}
