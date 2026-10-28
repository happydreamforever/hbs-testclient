using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Hbs.Core.Binary;
using Hbs.Core.Crypto;
using Hbs.Core.Game;
using Hbs.Core.Protocol;
using Hbs.Core.Text;
using Hbs.Core.WebApi;

namespace Hbs.Harness
{
    /// <summary>
    /// The e2e proof: spawn the Python mock (independent crypto, shares no code
    /// with the C# side), then
    ///   1. a UserID=0 game login expecting a NEW ACCOUNT (the server quirk;
    ///      done first so no pending IP pairing can override it),
    ///   2. a version-gate login (minor != 125) expecting 20103 code 8,
    ///   3. register/login over the WebAPI (pairing recorded, unique name),
    ///   4. full game login with a FIXED SNonce — IP pairing overrides UserID —
    ///      then keepalive, coalesced keepalives, oversized (2100B) keepalive,
    ///      valid fragmented frame, 14102 ExecuteCommands, 14113 VisitHome,
    /// then stop the mock, read its report and assert every decrypted field,
    /// every nonce value and the reply sequence match what the C# side sent.
    /// </summary>
    public static class E2e
    {
        private static List<string> _failures;

        private static void Check(string name, bool condition, string detail = null)
        {
            if (condition)
            {
                Console.WriteLine("  ok   " + name);
            }
            else
            {
                _failures.Add(name);
                Console.WriteLine("  FAIL " + name + (detail == null ? "" : " — " + detail));
            }
        }

        private static int PickFreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static byte[] LeIncrement(byte[] nonce, int times)
        {
            byte[] copy = (byte[])nonce.Clone();
            for (int t = 0; t < times; t++)
            {
                int carry = 1;
                for (int i = 0; i < copy.Length && carry != 0; i++)
                {
                    carry += copy[i];
                    copy[i] = (byte)carry;
                    carry >>= 8;
                }
            }
            return copy;
        }

        private static GameSessionOptions PairedLoginOptions(int port)
        {
            // Every string is distinct, including the two fields HBS ignores.
            // Non-ASCII values also exercise UTF-8 byte lengths on the wire.
            GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", port, 0, "wire-user-token");
            options.ContentVersion = 17;
            options.MasterHash = "master-hash-\u03bb";
            options.UDID = "udid-\u4e2d";
            options.OpenUDID = "open-udid-\u03b4";
            options.DeviceModel = "device-model-\u0416";
            options.MacAddress = "AA:BB:CC:DD:EE:71";
            options.Region = "region-\u65e5";
            options.AdvertisingGUID = "advertising-guid-73";
            options.OSVersion = "os-version-74";
            options.AndroidDeviceID = "android-device-\u2728";
            return options;
        }

        public static async Task<int> RunAsync(string pythonExe, bool quiet, bool keepReport)
        {
            _failures = new List<string>();
            string repoRoot = MockProcess.FindRepoRoot();
            int gamePort = PickFreePort();
            int apiPort = PickFreePort();
            string reportPath = Path.Combine(Path.GetTempPath(), "hbs-e2e-" + DateTime.UtcNow.Ticks + ".json");
            MockProcess mock = null;
            try
            {
                mock = MockProcess.Start(pythonExe, repoRoot, gamePort, apiPort, reportPath, quiet);
                Task listening = Task.WhenAll(mock.GameListening, mock.ApiListening);
                Task done = await Task.WhenAny(listening, Task.Delay(15000));
                if (done != listening)
                {
                    Console.WriteLine("e2e: mock did not start listening in time");
                    return 1;
                }
                int code = await RunChecksAsync(mock, gamePort, apiPort, quiet);
                if (code != 0)
                {
                    return code;
                }
                await Task.Delay(500); // let the mock flush its report

                mock.Stop();
                code = VerifyReport(reportPath);
                if (!keepReport)
                {
                    try
                    {
                        File.Delete(reportPath);
                    }
                    catch (IOException)
                    {
                    }
                }
                return code;
            }
            finally
            {
                if (mock != null)
                {
                    mock.Dispose();
                }
            }
        }

        private static async Task<int> RunChecksAsync(MockProcess mock, int gamePort, int apiPort, bool quiet)
        {
            // ---- account-creation quirk FIRST: no WebAPI traffic yet, so no
            // pending IP pairing exists and UserID<=0 must create a NEW account.
            // (After a /api login from this IP, pairing would override UserID=0.)
            Console.WriteLine("[e2e] account creation quirk");
            GameSessionOptions fresh = GameSessionOptions.CreateDefault("127.0.0.1", gamePort, 0, "");
            GameSession freshSession = new GameSession();
            await freshSession.ConnectAsync(fresh);
            LoginResult freshResult = await freshSession.LoginAsync(fresh);
            Check("game/new-account LoggedIn", freshResult.Outcome == LoginOutcome.LoggedIn, OutcomeDetail(freshResult));
            Check("game/new-account new id", freshResult.Success && freshResult.PlayerId > 0, "id=" + freshResult.PlayerId);
            freshSession.Close();

            // ---- version gate: minor version != 125 must be rejected with code 8.
            // The version check runs BEFORE IP pairing, so this consumes nothing.
            Console.WriteLine("[e2e] version gate");
            GameSessionOptions stale = GameSessionOptions.CreateDefault("127.0.0.1", gamePort, 0, "");
            stale.MinorVersion = 124;
            GameSession staleSession = new GameSession();
            await staleSession.ConnectAsync(stale);
            LoginResult staleResult = await staleSession.LoginAsync(stale);
            Check("game/old-version AuthFailed", staleResult.Outcome == LoginOutcome.AuthFailed, OutcomeDetail(staleResult));
            Check("game/old-version code 8", staleResult.ErrorCode == 8);
            staleSession.Close();

            // ---- WebAPI (register + login record the pending IP pairing)
            Console.WriteLine("[e2e] WebAPI");
            WebApiClient api = new WebApiClient(WebApiOptions.CreateDefault("http://127.0.0.1:" + apiPort));
            string username = "e2e-" + DateTime.UtcNow.ToString("HHmmss");
            WebApiResult registered = await api.RegisterAsync(username, "e2epass1");
            Check("webapi/register 200", registered.Ok && registered.RateLimited == false, registered.Body);
            long webPlayerId = registered.Json == null ? 0 : MiniJson.GetLong(registered.Json, "playerId");
            string webToken = registered.Json == null ? null : MiniJson.GetString(registered.Json, "passToken");
            Check("webapi/register playerId>0", webPlayerId > 0);
            Check("webapi/register token", !string.IsNullOrEmpty(webToken));
            Check("webapi/new id differs from created account", webPlayerId != freshResult.PlayerId,
                "web=" + webPlayerId + " fresh=" + freshResult.PlayerId);

            WebApiResult login = await api.LoginAsync(username, "e2epass1");
            Check("webapi/login 200", login.Ok && MiniJson.GetLong(login.Json, "playerId") == webPlayerId, login.Body);
            WebApiResult badPassword = await api.LoginAsync(username, "wrongpass");
            Check("webapi/wrong-password 401", badPassword.Status == 401, badPassword.Body);
            WebApiResult badName = await api.RegisterAsync("ab", "e2epass1");
            Check("webapi/short-username 400", badName.Status == 400 && MiniJson.GetString(badName.Json, "error") == "invalid_username", badName.Body);
            WebApiResult players = await api.PlayersAsync(1, 50);
            Check("webapi/players 200", players.Ok, players.Body);

            // ---- paired game login with fixed SNonce
            Console.WriteLine("[e2e] game login (IP pairing)");
            byte[] fixedSNonce = new byte[24];
            for (int i = 0; i < 24; i++)
            {
                fixedSNonce[i] = (byte)(0x30 + i);
            }
            GameSessionOptions options = PairedLoginOptions(gamePort);
            options.FixedSNonce = fixedSNonce;
            options.FixedPrivateKey = ClientPrivateKey();
            options.WaitForBurst = true;
            long cryptoFailures = 0;
            List<Frame> received24113 = new List<Frame>();

            GameSession session = new GameSession();
            session.CryptoSyncFailed += delegate { cryptoFailures++; };
            session.FrameReceived += delegate(Frame f)
            {
                if (f.Id == MessageIds.VisitedHomeData)
                {
                    lock (received24113)
                    {
                        received24113.Add(f);
                    }
                }
            };
            await session.ConnectAsync(options);
            LoginResult loginResult = await session.LoginAsync(options);
            Check("game/login LoggedIn", loginResult.Outcome == LoginOutcome.LoggedIn, OutcomeDetail(loginResult));
            Check("game/login paired playerId", loginResult.PlayerId == webPlayerId,
                "got " + loginResult.PlayerId + " want " + webPlayerId);
            Check("game/burst contains 24101", loginResult.BurstIds != null && loginResult.BurstIds.Contains(MessageIds.OwnHomeData),
                loginResult.BurstIds == null ? "-" : string.Join(",", loginResult.BurstIds.ToArray()));

            // ---- keepalive
            session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
            Frame ok1 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Check("game/keepalive -> 20108", ok1 != null);

            // ---- coalesced probes
            session.SendCoalesced(
                new Frame(MessageIds.KeepAlive, new byte[0], 1),
                new Frame(MessageIds.KeepAlive, new byte[0], 1));
            Frame ok2 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Frame ok3 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Check("game/coalesced -> two 20108", ok2 != null && ok3 != null);

            // ---- oversized probe (crosses the server's 2048-byte buffer)
            session.SendFrame(MessageIds.KeepAlive, new byte[2100], 1);
            Frame ok4 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 5000);
            Check("game/oversized-2100 -> 20108", ok4 != null);

            // ---- valid frame split after three header bytes. The server must
            // retain this prefix and consume its nonce only once when complete.
            session.SendFragmentedFrame(new Frame(MessageIds.KeepAlive, new byte[0], 1), 3);
            Frame ok5 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Check("game/valid frame fragmented at byte 3 -> one 20108", ok5 != null);
            session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
            Frame ok6 = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Check("game/post-fragment keepalive -> 20108", ok6 != null);
            Check("game/no crypto failures", cryptoFailures == 0 && session.CryptoFailures == 0);

            // ---- 14102 ExecuteCommands (mock reports, never replies outside battle)
            ByteWriter commands = new ByteWriter();
            commands.AddInt(1);                       // subtick
            commands.AddInt(2);                       // checksum
            commands.AddInt(3);                       // seed
            commands.AddBool(true);                   // BattleEnded, strict 0/1 byte
            commands.AddInt(1);                       // count
            commands.AddInt(0);                       // command id 0
            commands.AddBytes(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
            session.SendFrame(MessageIds.ExecuteCommands, commands.ToArray(), 1);
            await Task.Delay(300);

            // ---- 14113 VisitHome -> 24113
            ByteWriter visit = new ByteWriter();
            visit.AddLong(webPlayerId);
            visit.AddInt(7);
            session.SendFrame(MessageIds.VisitHome, visit.ToArray(), 1);
            Frame visited = null;
            for (int i = 0; i < 40; i++)
            {
                lock (received24113)
                {
                    if (received24113.Count > 0)
                    {
                        visited = received24113[0];
                    }
                }
                if (visited != null)
                {
                    break;
                }
                await Task.Delay(100);
            }
            Check("game/14113 -> 24113", visited != null);

            session.Close();

            Check("game/no crypto failures overall", session.CryptoFailures == 0);
            return _failures.Count == 0 ? 0 : 1;
        }

        private static string OutcomeDetail(LoginResult result)
        {
            if (result == null)
            {
                return "null";
            }
            return result.Outcome + " code=" + result.ErrorCode + " err=" + (result.Error ?? result.Reason ?? "-");
        }

        // ------------------------------------------------------------------ report

        private static int VerifyReport(string reportPath)
        {
            Console.WriteLine("[e2e] mock report");
            Check("report/exists", File.Exists(reportPath), reportPath);
            if (!File.Exists(reportPath))
            {
                return 1;
            }
            Dictionary<string, object> doc = MiniJson.ParseObject(File.ReadAllText(reportPath));
            List<object> sessions = (List<object>)doc["sessions"];
            Check("report/3 sessions", sessions.Count == 3, "count=" + sessions.Count);
            if (sessions.Count < 3)
            {
                return 1;
            }

            Dictionary<string, object> fresh = (Dictionary<string, object>)sessions[0];
            Dictionary<string, object> stale = (Dictionary<string, object>)sessions[1];
            Dictionary<string, object> paired = (Dictionary<string, object>)sessions[2];

            VerifyPairedSession(paired);
            VerifyStaleSession(stale);
            VerifyFreshSession(fresh);

            if (_failures.Count == 0)
            {
                Console.WriteLine("e2e: PASS — C# client and Python mock agree on every decrypted byte and nonce");
                return 0;
            }
            Console.WriteLine("e2e: FAIL (" + _failures.Count + " checks)");
            return 1;
        }

        private static void VerifyPairedSession(Dictionary<string, object> session)
        {
            List<object> framesOut = (List<object>)session["frames_out"];
            List<int> outIds = framesOut.Select(f => (int)MiniJson.GetLong((Dictionary<string, object>)f, "id")).ToList();
            List<int> expectedOut = new List<int> { 20100, 20104, 24411, 24101, 24311, 24351, 24352, 24377, 20171, 24130, 24166, 24353,
                20108, 20108, 20108, 20108, 20108, 20108, 24113 };
            Check("report/paired reply sequence", IdsMatch(outIds, expectedOut), string.Join(",", outIds.ToArray()));

            List<object> framesIn = (List<object>)session["frames_in"];
            List<int> inIds = framesIn.Select(f => (int)MiniJson.GetLong((Dictionary<string, object>)f, "id")).ToList();
            List<int> expectedIn = new List<int> { 10100, 10101, 10108, 10108, 10108, 10108, 10108, 10108, 14102, 14113 };
            Check("report/paired request sequence", IdsMatch(inIds, expectedIn), string.Join(",", inIds.ToArray()));

            Check("report/paired outcome closed", MiniJson.GetString(session, "outcome") == "closed", MiniJson.GetString(session, "outcome"));
            Check("report/paired pairing used", Equals(session["ip_pairing_used"], true));
            Check("report/paired no account created", !Equals(session["account_created"], true));

            // the 10101 decryption: 24 zeros | SNonce | login fields
            Dictionary<string, object> authFrame = framesIn.Select(f => (Dictionary<string, object>)f)
                .First(f => MiniJson.GetLong(f, "id") == 10101);
            byte[] decrypted = HexDump.FromHex(MiniJson.GetString(authFrame, "decrypted_hex"));
            Check("report/10101 decrypted length >= 48", decrypted != null && decrypted.Length >= 48);
            if (decrypted != null && decrypted.Length >= 48)
            {
                bool zeros = true;
                for (int i = 0; i < 24; i++)
                {
                    zeros &= decrypted[i] == 0;
                }
                Check("report/10101 leading 24 zeros", zeros);
                byte[] sentSNonce = new byte[24];
                Array.Copy(decrypted, 24, sentSNonce, 0, 24);
                byte[] expectedSNonce = new byte[24];
                for (int i = 0; i < 24; i++)
                {
                    expectedSNonce[i] = (byte)(0x30 + i);
                }
                Check("report/10101 fixed SNonce arrived intact", HexDump.ToHex(sentSNonce) == HexDump.ToHex(expectedSNonce),
                    HexDump.ToHex(sentSNonce));

                ByteReader fields = new ByteReader(decrypted, 48);
                long sentUserId = fields.ReadInt64();
                string sentToken = fields.ReadString();
                int major = fields.ReadInt32();
                int content = fields.ReadInt32();
                int minor = fields.ReadInt32();
                GameSessionOptions expected = PairedLoginOptions(1);
                Check("report/10101 numeric and token fields", sentUserId == expected.UserID && sentToken == expected.UserToken
                    && major == expected.MajorVersion && content == expected.ContentVersion && minor == expected.MinorVersion,
                    "uid=" + sentUserId + " v=" + major + "." + minor);
                string[] names = { "master_hash", "udid", "open_udid", "device_model", "mac_address", "region", "advertising_guid", "os_version", "android_device_id" };
                string[] values = { expected.MasterHash, expected.UDID, expected.OpenUDID, expected.DeviceModel,
                    expected.MacAddress, expected.Region, expected.AdvertisingGUID, expected.OSVersion, expected.AndroidDeviceID };
                Dictionary<string, object> parsed = (Dictionary<string, object>)session["login_wire"];
                for (int i = 0; i < names.Length; i++)
                {
                    string sent = fields.ReadString();
                    Check("report/10101 wire " + names[i], sent == values[i], sent);
                    Check("report/10101 mock " + names[i], MiniJson.GetString(parsed, names[i]) == values[i],
                        MiniJson.GetString(parsed, names[i]));
                }
                Check("report/10101 all fields consumed", fields.Remaining == 0
                    && MiniJson.GetLong(parsed, "remaining_bytes") == 0);
                Check("report/10101 mock numeric fields", MiniJson.GetLong(parsed, "major_version") == expected.MajorVersion
                    && MiniJson.GetLong(parsed, "minor_version") == expected.MinorVersion
                    && MiniJson.GetLong(parsed, "content_version") == expected.ContentVersion
                    && MiniJson.GetLong(parsed, "user_id") == expected.UserID);
                Check("report/10101 mock wire token", MiniJson.GetString(parsed, "user_token") == expected.UserToken);
            }

            // nonce traces: first value = initial + 2, chain of +2 steps
            // (LeIncrement's second arg counts +1 additions; one protocol step is 2)
            List<object> recvTrace = (List<object>)session["recv_nonce_trace"];
            Check("report/recv trace count == 8", recvTrace.Count == 8, "count=" + recvTrace.Count);
            byte[] expectedFirstRecv = LeIncrement(ExpectedInitialSNonce(), 2);
            Check("report/recv trace[0] = SNonce+2", recvTrace.Count > 0 && (string)recvTrace[0] == HexDump.ToHex(expectedFirstRecv));
            CheckChain(recvTrace, "recv");

            byte[] authRNonce = GameCrypto.Blake2B24(ClientPublicKey(), ServerKeys.PublicKey);
            List<object> sendTrace = (List<object>)session["send_nonce_trace"];
            int expectedSendCount = MessageIds.LoginBurst.Length + 6 + 1; // burst + 6x20108 + 24113
            Check("report/send trace count", sendTrace.Count == expectedSendCount, "count=" + sendTrace.Count);
            Check("report/send trace[0] = authRNonce+2",
                sendTrace.Count > 0 && (string)sendTrace[0] == HexDump.ToHex(LeIncrement(authRNonce, 2)),
                sendTrace.Count > 0 ? (string)sendTrace[0] : "-");
            CheckChain(sendTrace, "send");

            // execute_commands report
            Dictionary<string, object> execFrame = framesIn.Select(f => (Dictionary<string, object>)f)
                .First(f => MiniJson.GetLong(f, "id") == 14102);
            Dictionary<string, object> exec = (Dictionary<string, object>)execFrame["execute_commands"];
            Check("report/14102 subtick/checksum/seed", MiniJson.GetLong(exec, "subtick") == 1
                && MiniJson.GetLong(exec, "checksum") == 2 && MiniJson.GetLong(exec, "seed") == 3);
            Check("report/14102 count", MiniJson.GetLong(exec, "count") == 1);
            Check("report/14102 BattleEnded", Equals(exec["battle_ended"], true));
            Check("report/14102 commands hex", MiniJson.GetString(exec, "commands_hex") == "00000000deadbeef",
                MiniJson.GetString(exec, "commands_hex"));

            // visit_home report
            Dictionary<string, object> visitFrame = framesIn.Select(f => (Dictionary<string, object>)f)
                .First(f => MiniJson.GetLong(f, "id") == 14113);
            Dictionary<string, object> visit = (Dictionary<string, object>)visitFrame["visit_home"];
            long visitedPlayer = MiniJson.GetLong(visit, "player_id");
            Check("report/14113 parsed", visitedPlayer > 0 && MiniJson.GetLong(visit, "tile_index") == 7, "player=" + visitedPlayer);

            // the visited player must be the paired web account
            Dictionary<string, object> loginFields = (Dictionary<string, object>)session["login"];
            Check("report/paired login playerid", loginFields != null && MiniJson.GetLong(loginFields, "user_id") == visitedPlayer);
            Check("report/paired crypto failures 0", MiniJson.GetLong(session, "crypto_failures") == 0);
        }

        private static void VerifyStaleSession(Dictionary<string, object> session)
        {
            List<object> framesOut = (List<object>)session["frames_out"];
            List<int> outIds = framesOut.Select(f => (int)MiniJson.GetLong((Dictionary<string, object>)f, "id")).ToList();
            Check("report/stale 20103 sent", outIds.Contains(20103), string.Join(",", outIds.ToArray()));
            Check("report/stale outcome version_rejected", MiniJson.GetString(session, "outcome") == "version_rejected",
                MiniJson.GetString(session, "outcome"));
        }

        private static void VerifyFreshSession(Dictionary<string, object> session)
        {
            Check("report/fresh account_created", Equals(session["account_created"], true));
            Check("report/fresh no pairing", !Equals(session["ip_pairing_used"], true));
            Dictionary<string, object> loginFields = (Dictionary<string, object>)session["login"];
            long createdId = MiniJson.GetLong(loginFields, "user_id");
            Check("report/fresh created id >= 100000", createdId >= 100000, "id=" + createdId);
            Check("report/fresh token generated", !string.IsNullOrEmpty(MiniJson.GetString(loginFields, "user_token")));
        }

        private static bool IdsMatch(List<int> actual, List<int> expected)
        {
            if (actual.Count != expected.Count)
            {
                return false;
            }
            for (int i = 0; i < actual.Count; i++)
            {
                if (actual[i] != expected[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static void CheckChain(List<object> trace, string label)
        {
            for (int i = 1; i < trace.Count; i++)
            {
                byte[] prev = HexDump.FromHex((string)trace[i - 1]);
                byte[] cur = HexDump.FromHex((string)trace[i]);
                byte[] expected = LeIncrement(prev, 2);
                if (HexDump.ToHex(cur) != HexDump.ToHex(expected))
                {
                    Check(label + " nonce chain +" + (2 * i), false, "at " + i + ": " + trace[i]);
                    return;
                }
            }
            Check(label + " nonce chain steps by 2 LE", true);
        }

        private static byte[] _fixedSNonce;

        private static byte[] ExpectedInitialSNonce()
        {
            if (_fixedSNonce == null)
            {
                _fixedSNonce = new byte[24];
                for (int i = 0; i < 24; i++)
                {
                    _fixedSNonce[i] = (byte)(0x30 + i);
                }
            }
            return _fixedSNonce;
        }

        private static byte[] _clientPublicKey;

        /// <summary>The deterministic client key the e2e session pins via
        /// GameSessionOptions.FixedPrivateKey.</summary>
        private static byte[] ClientPrivateKey()
        {
            byte[] privateKey = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                privateKey[i] = (byte)(i + 1);
            }
            return privateKey;
        }

        private static byte[] ClientPublicKey()
        {
            if (_clientPublicKey == null)
            {
                _clientPublicKey = GameCrypto.PublicKeyFromPrivate(ClientPrivateKey());
            }
            return _clientPublicKey;
        }
    }
}
