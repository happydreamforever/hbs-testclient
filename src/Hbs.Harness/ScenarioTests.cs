using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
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
using Hbs.Core.Game;
using Hbs.Core.Protocol;
using Hbs.Core.Scenarios;
using Microsoft.VisualBasic.FileIO;
using FieldType = Hbs.Core.Protocol.FieldType;

namespace Hbs.Harness
{
    /// <summary>Bounded, private loopback scenario/response regressions; no real accounts or HBS database.</summary>
    internal static class ScenarioTests
    {
        private static int _checks;
        internal static int Run()
        {
            _checks = 0;
            try
            {
                CodecChecks();
                VerifyAsync().GetAwaiter().GetResult();
                Console.WriteLine("selftest scenarios: PASS (" + _checks + " assertions; private TCP/TLS peers)");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("selftest scenarios: FAIL after " + _checks + " assertions: " + error);
                return 1;
            }
        }

        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            _checks++;
        }
        private static void Reject(Action action, string name)
        {
            try { action(); }
            catch (Exception error) when (error is ArgumentException || error is FormatException || error is OverflowException)
            { Check(true, name); return; }
            throw new InvalidOperationException(name + " was accepted");
        }
        private static ScenarioStep Send(int id = 10108, int reply = 20108, string name = "Ping")
        { return new ScenarioStep { Name = name, Kind = ScenarioStepKind.Send, MessageId = id, ExpectedReplyId = reply, TimeoutMs = 500 }; }
        private static ScenarioStep Delay(int milliseconds)
        { return new ScenarioStep { Name = "Pause", Kind = ScenarioStepKind.Delay, DelayMs = milliseconds }; }
        private static ScenarioStep Loop(int count, params ScenarioStep[] children)
        { return new ScenarioStep { Name = "Repeat", Kind = ScenarioStepKind.Loop, RepeatCount = count, Children = children.ToList() }; }
        private static ScenarioProject Project(string name, params ScenarioStep[] steps)
        { return new ScenarioProject { Scenarios = new List<ScenarioDefinition> { new ScenarioDefinition { Name = name, Steps = steps.ToList() } } }; }
        private static ScenarioAccount Account(long id, string scenario)
        { return new ScenarioAccount { PlayerId = id, Token = "fixture-" + id, ScenarioName = scenario }; }
        private static List<ScenarioAccount> Accounts(string scenario, params long[] ids)
        { return ids.Select(id => Account(id, scenario)).ToList(); }
        private static ScenarioProject Copy(ScenarioProject project)
        { return ScenarioCodec.Deserialize(ScenarioCodec.Serialize(project)); }

        private static void CodecChecks()
        {
            ScenarioProject example = ScenarioCodec.CreateExample();
            string json = ScenarioCodec.Serialize(example);
            Check(ScenarioCodec.Serialize(ScenarioCodec.Deserialize(json)) == json, "example JSON roundtrip preserves nested definitions");
            ScenarioStep variables = Send(15500, 25500, "海岛 variables");
            variables.Fields.Add(new MessageField("player", FieldType.Int64, "${playerId}"));
            variables.Fields.Add(new MessageField("index", FieldType.Int32, "${userIndex}"));
            variables.Fields.Add(new MessageField("iteration", FieldType.Int32, "${iteration}"));
            variables.Fields.Add(new MessageField("label", FieldType.String, "海岛-${playerId}/${userIndex}/${iteration}"));
            long playerId = 9007199254740993;
            ByteReader reader = new ByteReader(ScenarioCodec.EncodePayload(variables, playerId, 2, 7));
            Check(reader.ReadInt64() == playerId && reader.ReadInt32() == 3 && reader.ReadInt32() == 7,
                "variables preserve signed64 player IDs and independent user/iteration values");
            Check(reader.ReadString() == "海岛-9007199254740993/3/7" && reader.EndOfStream, "variables expand inside UTF8 string fields");
            ByteReader firstIndex = new ByteReader(ScenarioCodec.EncodePayload(variables, playerId, 0, 1)); firstIndex.ReadInt64();
            ByteReader secondIndex = new ByteReader(ScenarioCodec.EncodePayload(variables, playerId, 1, 1)); secondIndex.ReadInt64();
            Check(firstIndex.ReadInt32() == 1 && secondIndex.ReadInt32() == 2, "userIndex macro is one-based while account positions are zero-based");
            Check(variables.Fields[0].TextValue == "${playerId}", "encoding does not mutate shared variable templates");
            List<ScenarioAccount> quoted = ScenarioCodec.ImportAccounts("\uFEFFplayerId,token,scenario\r\n100001,\"tok,en\"\"x\",\"A, B\"\r\n100002,second,\r\n", "Default");
            Check(quoted.Count == 2 && quoted[0].Token == "tok,en\"x" && quoted[0].ScenarioName == "A, B", "CSV reads BOM, quoting and escaped quotes");
            Check(quoted[1].ScenarioName == "Default", "CSV empty assignment uses selected default scenario");
            Reject(() => ScenarioCodec.ImportAccounts("playerId,token\n100001,a\n100001,b", "Default"), "duplicate CSV player IDs");
            Reject(() => ScenarioCodec.ImportAccounts("playerId,token\n0,a", "Default"), "CSV cannot create accounts");
            Reject(() => ScenarioCodec.ImportAccounts("playerId,token\n100001,", "Default"), "CSV requires tokens");
            Reject(() => ScenarioCodec.ImportAccounts("playerId,token\n100001,\"unterminated", "Default"), "CSV rejects unterminated quoting");
            ScenarioProject simple = Project("Simple", Send());
            Reject(() => ScenarioCodec.Validate(simple, Accounts("missing", 100001)), "preflight rejects unknown assignments");
            Reject(() => ScenarioCodec.Validate(simple, Accounts("Simple", 100001, 100001)), "preflight rejects shared account identity");
            foreach (int setup in new[] { 10100, 10101 })
                Reject(() => ScenarioCodec.Validate(Project("Bad", Send(setup, 0))), "setup messages cannot be Send blocks");
            ScenarioProject invalid = Copy(simple); invalid.Scenarios[0].Steps[0].Version = 65536;
            Reject(() => ScenarioCodec.Validate(invalid), "message version range");
            invalid = Copy(simple); invalid.Scenarios[0].Steps[0].TimeoutMs = 0;
            Reject(() => ScenarioCodec.Validate(invalid), "reply timeout range");
            invalid = Project("Bad", Delay(-1));
            Reject(() => ScenarioCodec.Validate(invalid), "negative delay");
            invalid = Project("Bad", Loop(0, Send()));
            Reject(() => ScenarioCodec.Validate(invalid), "zero-count loop without duration");
            ScenarioStep cycle = Loop(1, Send()); cycle.Children.Add(cycle);
            Reject(() => ScenarioCodec.Validate(Project("Bad", cycle)), "cyclic loop graph");
            ScenarioStep deep = Send();
            for (int i = 0; i < ScenarioCodec.MaxDepth + 2; i++) deep = Loop(1, deep);
            Reject(() => ScenarioCodec.Validate(Project("Bad", deep)), "excessive nesting");
            foreach (var item in new[] { Tuple.Create(FieldType.RawByte, "256"), Tuple.Create(FieldType.UInt16, "-1"),
                Tuple.Create(FieldType.UInt24, "16777216"), Tuple.Create(FieldType.Int32, "2147483648") })
            {
                ScenarioStep badField = Send(); badField.Fields.Add(new MessageField("bad", item.Item1, item.Item2));
                Reject(() => ScenarioCodec.Validate(Project("Bad", badField)), "strict numeric encoding " + item.Item1);
            }
            ScenarioStep unknown = Send(); unknown.Fields.Add(new MessageField("bad", FieldType.String, "${token}"));
            Reject(() => ScenarioCodec.Validate(Project("Bad", unknown)), "unknown variable does not expose account token");
            ScenarioStep narrow = Send(); narrow.Fields.Add(new MessageField("player", FieldType.Int32, "${playerId}"));
            Reject(() => ScenarioCodec.Validate(Project("Bad", narrow), Accounts("Bad", playerId)), "account-specific variable overflow before sockets");
            Reject(() => ScenarioCodec.Deserialize("{\"version\":1.5,\"scenarios\":[]}"), "JSON integer schema");
            Reject(() => ScenarioCodec.Deserialize("{\"version\":2,\"scenarios\":[]}"), "unsupported JSON project version");
        }

        private static async Task VerifyAsync()
        {
            await FreshReplies();
            await AssignedRuns(false);
            await AssignedRuns(true);
            await FailureIsolation();
            await CancellationAndBudget();
            await BlockedPeerDeadline();
            Check(await ScenarioCommand.RunAsync(new[] { "scenario", "--unknown", "value" }) == 2, "CLI rejects unknown options without sockets");
            Check(await ScenarioCommand.RunAsync(new[] { "scenario", "--file", "one", "--file", "two" }) == 2, "CLI rejects duplicate options");
            string examplePath = Path.Combine(Path.GetTempPath(), "hbs-scenario-example-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Check(ScenarioCommand.Example(new[] { "scenario-example", "--out", examplePath }) == 0, "CLI writes a reusable example project");
                ScenarioCodec.Validate(ScenarioCodec.Deserialize(File.ReadAllText(examplePath)));
                Check(!File.ReadAllText(examplePath).Contains("fixture-"), "CLI example embeds no account credentials");
            }
            finally { if (File.Exists(examplePath)) File.Delete(examplePath); }
        }

        private static async Task FreshReplies()
        {
            TaskCompletionSource<bool> heldRequest = Signal(), release = Signal();
            using (PeerServer server = new PeerServer(false))
            using (GameSession session = new GameSession())
            {
                server.OnRequest = async (peer, frame) =>
                {
                    if (frame.Id == 15501) { heldRequest.TrySetResult(true); await release.Task; }
                    if (frame.Id == 15503 || frame.Id == 15505) return;
                    if (frame.Id == 15507) { peer.Close(); return; }
                    await peer.Reply(frame.Id + 10000, new[] { (byte)(frame.Id - 15500 + 0xb0) });
                };
                await Login(session, server, 100101);
                Peer peer = await server.PeerFor(100101);
                TaskCompletionSource<bool> staleSeen = Signal();
                session.FrameReceived += frame => { if (frame.Id == 25500 && frame.Payload.SequenceEqual(new byte[] { 0xa0 })) staleSeen.TrySetResult(true); };
                await peer.Reply(25500, new byte[] { 0xa0 });
                await Bounded(staleSeen.Task);
                Frame fresh = await session.SendAndWaitAsync(15500, new byte[0], 1, 25500, 1000, CancellationToken.None);
                Check(fresh != null && fresh.Payload.SequenceEqual(new byte[] { 0xb0 }), "fresh request ignores preexisting same-ID backlog");
                Frame stale = await session.WaitFrameAsync(25500, 20);
                Check(stale != null && stale.Payload.SequenceEqual(new byte[] { 0xa0 }), "fresh response leaves legacy stale backlog untouched");
                Check(await session.WaitFrameAsync(25500, 20) == null, "fresh response is not duplicated into legacy backlog");
                Task<Frame> active = session.SendAndWaitAsync(15501, new byte[0], 1, 25501, 1000, CancellationToken.None);
                await Bounded(heldRequest.Task);
                Check(await Failure(session.SendAndWaitAsync(15502, new byte[0], 1, 25502, 500, CancellationToken.None)) is InvalidOperationException,
                    "overlapping fresh requests are rejected");
                Check(await Failure(session.WaitFrameAsync(25501, 20)) is InvalidOperationException, "legacy waiter cannot share a fresh reply");
                release.TrySetResult(true);
                Check(await active != null, "first fresh request survives a rejected overlap");
                Task<Frame> legacy = session.WaitFrameAsync(25502, 50);
                Check(await Failure(session.SendAndWaitAsync(15502, new byte[0], 1, 25502, 500, CancellationToken.None)) is InvalidOperationException,
                    "fresh request cannot steal an existing legacy waiter");
                await legacy;
                Check(!peer.Requests.Any(frame => frame.Id == 15502), "rejected waits do not send a game frame");
                Check(await session.SendAndWaitAsync(15503, new byte[0], 1, 25503, 40, CancellationToken.None) == null, "fresh timeout returns null");
                Check(await session.SendAndWaitAsync(15504, new byte[0], 1, 25504, 500, CancellationToken.None) != null, "timeout removes fresh registration for next request");
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    Task<Frame> waiting = session.SendAndWaitAsync(15505, new byte[0], 1, 25505, 5000, cancel.Token);
                    await Until(() => peer.Requests.Any(frame => frame.Id == 15505));
                    cancel.Cancel();
                    Check(await Failure(waiting) is OperationCanceledException, "fresh cancellation throws OperationCanceledException");
                }
                Check(await session.SendAndWaitAsync(15506, new byte[0], 1, 25506, 500, CancellationToken.None) != null, "cancellation removes fresh registration");
                Check(await session.SendAndWaitAsync(15507, new byte[0], 1, 25507, 1000, CancellationToken.None) == null, "peer EOF releases fresh waiter");
                await Until(() => session.State == SessionState.Closed);
                Check(session.CryptoFailures == 0, "fresh scheduling preserves encrypted nonce order");
                server.AssertHealthy();
            }
        }

        private static async Task AssignedRuns(bool tls)
        {
            using (PeerServer server = new PeerServer(tls))
            {
                string name = "Walk, \"海岛\"";
                ScenarioStep echo = Send(15520, 25520, "Iteration");
                echo.Fields.Add(new MessageField("iteration", FieldType.Int32, "${iteration}"));
                ScenarioProject project = Project(name, Loop(2, Send(), Loop(2, echo, Delay(1))), Send(14101, 24101, "Home"));
                project.Scenarios.Add(new ScenarioDefinition { Name = "Short", Steps = new List<ScenarioStep> { Send(), Delay(1) } });
                List<ScenarioAccount> accounts = new List<ScenarioAccount> { Account(100201, name), Account(100202, "Short"), Account(100203, name) };
                List<ScenarioRunEvent> events = new List<ScenarioRunEvent>();
                HashSet<long> activeUsers = new HashSet<long>();
                int maximumActiveUsers = 0;
                string csv = Path.Combine(Path.GetTempPath(), "hbs-scenario-" + Guid.NewGuid().ToString("N") + ".csv");
                try
                {
                    ScenarioRunOptions options = Options(server); options.MaxConcurrent = 2; options.CsvPath = csv;
                    ScenarioRunResult result = await ScenarioRunner.RunAsync(project, accounts, options, item =>
                    {
                        lock (events)
                        {
                            events.Add(item);
                            if (item.State == "Connecting") activeUsers.Add(item.PlayerId);
                            if (item.State == "Completed" || item.State == "Failed" || item.State == "Canceled") activeUsers.Remove(item.PlayerId);
                            maximumActiveUsers = Math.Max(maximumActiveUsers, activeUsers.Count);
                        }
                    }, CancellationToken.None);
                    Check(result.Users.Count == 3 && result.Users.All(user => user.Outcome == "Completed"), (tls ? "TLS" : "TCP") + " assigned users complete independently");
                    Check(result.Users.All(user => user.CryptoFailures == 0) && maximumActiveUsers > 0 && maximumActiveUsers <= 2 && activeUsers.Count == 0, "scenario concurrency and crypto remain bounded");
                    foreach (long id in new long[] { 100201, 100203 })
                    {
                        Peer peer = await server.PeerFor(id);
                        Check(peer.Requests.Select(frame => frame.Id).SequenceEqual(new[] { 10108, 15520, 15520, 10108, 15520, 15520, 14101 }), "nested execution follows user-defined message order");
                        Check(peer.Requests.Where(frame => frame.Id == 15520).Select(frame => new ByteReader(frame.Payload).ReadInt32()).SequenceEqual(new[] { 1, 2, 1, 2 }), "nested iteration variables reset inside each outer iteration");
                        ScenarioUserResult user = result.Users.Single(item => item.PlayerId == id);
                        Check(user.MessagesSent == 7 && user.StepsCompleted == 11 && user.LoopsCompleted == 6, "nested result counts match actual leaves and iterations");
                    }
                    Check((await server.PeerFor(100202)).Requests.Count == 1, "account scenario assignment selects its own step list");
                    Check(result.Users.Sum(user => user.StepsCompleted) == events.Count(item => item.State == "StepCompleted"), "each completed leaf has exactly one progress event");
                    Check(result.Users.Sum(user => user.LoopsCompleted) == events.Count(item => item.State == "LoopCompleted"), "loop counters agree with completed iteration events");
                    string file = File.ReadAllText(csv);
                    List<string[]> rows = Csv(csv);
                    Check(rows.Count == events.Count + 1 && rows.All(row => row.Length == rows[0].Length), "CSV contains one well-formed row per progress event");
                    Check(!accounts.Any(account => file.Contains(account.Token)), "CSV never exports account tokens");
                    await Until(() => server.Active == 0);
                    server.AssertHealthy();
                }
                finally { if (File.Exists(csv)) File.Delete(csv); }

                ScenarioStep timed = Loop(0, Send(), Delay(25)); timed.DurationMs = 120;
                ScenarioRunResult duration = await ScenarioRunner.RunAsync(Project("Timed", timed), Accounts("Timed", 100204), Options(server), null, CancellationToken.None);
                ScenarioUserResult timedUser = duration.Users.Single();
                Check(timedUser.Outcome == "Completed" && timedUser.LoopsCompleted > 0 && timedUser.MessagesSent >= timedUser.LoopsCompleted, "duration loops execute completed iterations");
                Check(duration.ElapsedMs >= 80 && duration.ElapsedMs < 2000, "duration loop completes within a bounded wall-clock interval");
            }
        }

        private static async Task FailureIsolation()
        {
            using (PeerServer server = new PeerServer(false))
            {
                server.OnRequest = async (peer, frame) =>
                {
                    if (peer.PlayerId == 100301)
                    {
                        await Task.Delay(200, server.Stop);
                        await peer.Reply(25530, new byte[] { 1 });
                    }
                    else await peer.DefaultReply(frame);
                };
                ScenarioStep timeout = Send(15530, 25530, "Late reply"); timeout.TimeoutMs = 40;
                ScenarioProject project = Project("Late", timeout, Send(15531, 25531, "Must not run"));
                project.Scenarios.Add(new ScenarioDefinition { Name = "Healthy", Steps = new List<ScenarioStep> { Loop(2, Send()) } });
                List<ScenarioAccount> accounts = new List<ScenarioAccount> { Account(100301, "Late"), Account(100302, "Healthy") };
                ScenarioRunResult result = await ScenarioRunner.RunAsync(project, accounts, Options(server), null, CancellationToken.None);
                ScenarioUserResult failed = result.Users.Single(user => user.PlayerId == 100301);
                Check(failed.Outcome == "Failed" && failed.Timeouts == 1 && failed.MessagesSent == 1, "reply timeout fails only its assigned user");
                Check(result.Users.Single(user => user.PlayerId == 100302).Outcome == "Completed", "a failed user does not terminate another scenario");
                await Task.Delay(250);
                Check((await server.PeerFor(100301)).Requests.Count == 1, "delayed old reply cannot advance a later step after timeout");
                await Until(() => server.Active == 0);
                Check(server.Active == 0, "failed and successful users both close owned sockets");
            }
            using (PeerServer eof = new PeerServer(false))
            {
                eof.OnRequest = (peer, frame) => { peer.Close(); return Task.CompletedTask; };
                ScenarioRunResult result = await ScenarioRunner.RunAsync(Project("EOF", Send()), Accounts("EOF", 100304), Options(eof), null, CancellationToken.None);
                Check(result.Users.Single().Outcome == "Failed" && result.Users.Single().MessagesSent == 1 && result.Users.Single().Timeouts == 0,
                    "peer EOF fails a pending scenario reply without misclassifying it as timeout");
            }
            using (PeerServer mismatch = new PeerServer(false) { ReturnWrongIdentity = true })
            {
                ScenarioRunResult result = await ScenarioRunner.RunAsync(Project("Identity", Send()), Accounts("Identity", 100303), Options(mismatch), null, CancellationToken.None);
                Check(result.Users.Single().Outcome == "Failed" && (await mismatch.PeerFor(100303)).Requests.Count == 0, "login identity mismatch prevents every scenario message");
            }
        }

        private static async Task CancellationAndBudget()
        {
            using (PeerServer server = new PeerServer(false))
            using (CancellationTokenSource canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                ScenarioRunResult result = await ScenarioRunner.RunAsync(Project("Stop", Send()), Accounts("Stop", 100401, 100402), Options(server), null, canceled.Token);
                Check(result.Users.Count == 2 && result.Users.All(user => user.Outcome == "Canceled") && result.Canceled, "Stop before start records every canceled account");
                Check(server.Accepted == 0, "Stop before start creates no sockets");
            }
            foreach (int ramp in new[] { 0, 1 })
            {
                using (PeerServer server = new PeerServer(false))
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    TaskCompletionSource<bool> ready = Signal();
                    ScenarioRunOptions options = Options(server); options.MaxConcurrent = 1; options.RampPerSecond = ramp;
                    Task<ScenarioRunResult> run = ScenarioRunner.RunAsync(Project("Stop", Send(), Delay(10000), Send()), Accounts("Stop", 100411, 100412, 100413), options,
                        item => { if (item.State == "StepCompleted") ready.TrySetResult(true); }, cancel.Token);
                    await Bounded(ready.Task); cancel.Cancel();
                    ScenarioRunResult result = await Bounded(run);
                    Check(result.Users.Count == 3 && result.Users.All(user => user.Outcome == "Canceled" && user.Timeouts == 0), "Stop cancels active and queued/ramped users without counting timeouts");
                    Check(server.Accepted == 1, "Stop does not launch queued accounts after cancellation");
                    await Until(() => server.Active == 0);
                    Check(server.Active == 0, "Stop interrupts active delay and closes the session");
                }
            }
            using (PeerServer server = new PeerServer(false))
            using (CancellationTokenSource selected = new CancellationTokenSource())
            {
                TaskCompletionSource<bool> ready = Signal();
                ScenarioRunOptions options = Options(server); options.UserCancellationTokens[100421] = selected.Token;
                TaskCompletionSource<bool> requestSeen = Signal();
                server.OnRequest = async (peer, frame) =>
                {
                    if (peer.PlayerId == 100421) requestSeen.TrySetResult(true);
                    else await peer.DefaultReply(frame);
                };
                ScenarioStep longWait = Send(15560, 25560, "Wait for reply"); longWait.TimeoutMs = 10000;
                ScenarioProject project = Project("Long", longWait);
                project.Scenarios.Add(new ScenarioDefinition { Name = "Short", Steps = new List<ScenarioStep> { Loop(2, Send(), Delay(20)) } });
                Task<ScenarioRunResult> run = ScenarioRunner.RunAsync(project, new List<ScenarioAccount> { Account(100421, "Long"), Account(100422, "Short") }, options,
                    item => { if (item.PlayerId == 100421 && item.State == "Ready") ready.TrySetResult(true); }, CancellationToken.None);
                await Bounded(ready.Task); await Bounded(requestSeen.Task); selected.Cancel();
                ScenarioRunResult result = await Bounded(run);
                Check(result.Users.Single(user => user.PlayerId == 100421).Outcome == "Canceled" && result.Users.Single(user => user.PlayerId == 100421).Timeouts == 0
                    && result.Users.Single(user => user.PlayerId == 100422).Outcome == "Completed",
                    "Stop selected interrupts a pending reply without timing out another account");
            }
            using (PeerServer server = new PeerServer(false))
            {
                ScenarioRunOptions options = Options(server); options.MaxStepsPerUser = 5;
                Exception rejected = await Failure(ScenarioRunner.RunAsync(Project("Budget", Loop(100, Send())), Accounts("Budget", 100431), options, null, CancellationToken.None));
                Check(rejected is FormatException && server.Accepted == 0, "known over-budget scenarios are rejected before sockets");
                ScenarioStep timed = Loop(0, Send()); timed.DurationMs = 5000;
                ScenarioRunResult result = await ScenarioRunner.RunAsync(Project("Budget", timed), Accounts("Budget", 100431), options, null, CancellationToken.None);
                Check(result.Users.Single().Outcome == "Failed" && result.Users.Single().MessagesSent > 0 && result.Users.Single().MessagesSent <= 5
                    && result.Users.Single().Error.Contains("budget"), "runtime execution budget bounds looping traffic");
            }
        }

        private static async Task BlockedPeerDeadline()
        {
            using (PeerServer server = new PeerServer(false) { PauseAfterLoginPlayerId = 100441 })
            {
                ScenarioStep large = Send(15540, 0, "Large fire-and-forget"); large.TimeoutMs = 250;
                string bytes = new string('a', 262144);
                for (int i = 0; i < 4; i++) large.Fields.Add(new MessageField("block" + i, FieldType.ByteArrayHex, bytes));
                ScenarioProject project = Project("Blocked", Loop(20, large));
                project.Scenarios.Add(new ScenarioDefinition { Name = "Healthy", Steps = new List<ScenarioStep> { Loop(2, Send(), Delay(10)) } });
                Stopwatch clock = Stopwatch.StartNew();
                ScenarioRunResult result = await Bounded(ScenarioRunner.RunAsync(project,
                    new List<ScenarioAccount> { Account(100441, "Blocked"), Account(100442, "Healthy") }, Options(server), null, CancellationToken.None));
                ScenarioUserResult blocked = result.Users.Single(user => user.PlayerId == 100441);
                Check(blocked.Outcome == "Failed" && blocked.Timeouts == 1 && blocked.MessagesSent > 0 && blocked.MessagesSent < 20,
                    "full Send deadline bounds a peer that stops reading without double-counting timeout");
                Check(clock.ElapsedMilliseconds < 4000 && result.Users.Single(user => user.PlayerId == 100442).Outcome == "Completed",
                    "blocked writes stop only their user while another account completes");
                Check((await server.PeerFor(100441)).Requests.Count == 0, "blocked-peer fixture did not read scenario payloads");
            }
        }

        private static ScenarioRunOptions Options(PeerServer server)
        {
            return new ScenarioRunOptions { Host = "127.0.0.1", Port = server.Port, MaxConcurrent = 3, RampPerSecond = 0,
                UseTls = server.Tls, TlsServerName = server.Tls ? "localhost" : null, TlsCertificateSha256 = server.Tls ? server.Pin : null,
                ConnectTimeoutMs = 1000, HandshakeTimeoutMs = 1000, BurstTimeoutMs = 1000, TlsHandshakeTimeoutMs = 1000 };
        }
        private static async Task Login(GameSession session, PeerServer server, long id)
        {
            GameSessionOptions options = GameSessionOptions.CreateDefault("127.0.0.1", server.Port, id, "fixture-" + id);
            await session.ConnectAsync(options);
            Check((await session.LoginAsync(options)).Success, "private peer login completes");
        }
        private static TaskCompletionSource<bool> Signal()
        { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
        private static async Task<Exception> Failure(Task task)
        { try { await task; return null; } catch (Exception error) { return error; } }
        private static async Task Bounded(Task task)
        { if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException("Scenario test exceeded five seconds."); await task; }
        private static async Task<T> Bounded<T>(Task<T> task) { await Bounded((Task)task); return await task; }
        private static async Task Until(Func<bool> condition)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 3000) await Task.Delay(5);
            if (!condition()) throw new TimeoutException("Scenario test condition did not complete.");
        }
        private static List<string[]> Csv(string path)
        {
            List<string[]> rows = new List<string[]>();
            using (TextFieldParser parser = new TextFieldParser(path))
            {
                parser.TextFieldType = Microsoft.VisualBasic.FileIO.FieldType.Delimited;
                parser.SetDelimiters(","); parser.HasFieldsEnclosedInQuotes = true;
                while (!parser.EndOfData) rows.Add(parser.ReadFields());
            }
            return rows;
        }

        private sealed class PeerServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly List<Peer> _peers = new List<Peer>();
            private readonly List<Task> _tasks = new List<Task>();
            private readonly List<Exception> _errors = new List<Exception>();
            private readonly X509Certificate2 _certificate;
            private readonly Task _accept;
            private int _active, _maximum, _accepted;
            public bool Tls { get; private set; }
            public string Pin { get; private set; }
            public int Port { get { return ((IPEndPoint)_listener.LocalEndpoint).Port; } }
            public int Active { get { return Volatile.Read(ref _active); } }
            public int MaximumActive { get { return Volatile.Read(ref _maximum); } }
            public int Accepted { get { return Volatile.Read(ref _accepted); } }
            public CancellationToken Stop { get { return _stop.Token; } }
            public bool ReturnWrongIdentity { get; set; }
            public long PauseAfterLoginPlayerId { get; set; }
            public Func<Peer, Frame, Task> OnRequest { get; set; }
            public PeerServer(bool tls)
            {
                Tls = tls;
                if (tls)
                {
                    using (RSA key = RSA.Create(2048))
                    {
                        CertificateRequest request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                        SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder(); names.AddDnsName("localhost"); request.CertificateExtensions.Add(names.Build());
                        using (X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1)))
                            _certificate = new X509Certificate2(certificate.Export(X509ContentType.Pfx));
                    }
                    using (SHA256 sha = SHA256.Create()) Pin = BitConverter.ToString(sha.ComputeHash(_certificate.RawData)).Replace("-", "");
                }
                _listener.Start();
                _accept = Task.Run(Accept);
            }
            private async Task Accept()
            {
                try
                {
                    while (!Stop.IsCancellationRequested)
                    {
                        TcpClient socket = await _listener.AcceptTcpClientAsync(Stop);
                        Interlocked.Increment(ref _accepted);
                        Peer peer = new Peer(this, socket);
                        lock (_peers) _peers.Add(peer);
                        Task task = Task.Run(() => Serve(peer)); lock (_tasks) _tasks.Add(task);
                    }
                }
                catch (OperationCanceledException) { }
                catch (SocketException) when (Stop.IsCancellationRequested) { }
                catch (ObjectDisposedException) when (Stop.IsCancellationRequested) { }
            }
            private async Task Serve(Peer peer)
            {
                int count = Interlocked.Increment(ref _active);
                int seen;
                do { seen = _maximum; if (count <= seen) break; } while (Interlocked.CompareExchange(ref _maximum, count, seen) != seen);
                try { await peer.Serve(_certificate); }
                catch (Exception error) when (error is IOException || error is ObjectDisposedException || error is OperationCanceledException) { }
                catch (Exception error) { lock (_errors) _errors.Add(error); }
                finally { peer.Close(); Interlocked.Decrement(ref _active); }
            }
            public async Task<Peer> PeerFor(long id)
            {
                Peer peer = null;
                await Until(() => { lock (_peers) peer = _peers.FirstOrDefault(item => item.PlayerId == id); return peer != null; });
                return peer;
            }
            public void AssertHealthy()
            { lock (_errors) if (_errors.Count > 0) throw new AggregateException(_errors); }
            public void Dispose()
            {
                _stop.Cancel(); _listener.Stop();
                lock (_peers) foreach (Peer peer in _peers) peer.Close();
                try { _accept.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                Task[] tasks; lock (_tasks) tasks = _tasks.ToArray();
                if (!Task.WhenAll(tasks).Wait(3000)) throw new TimeoutException("Private scenario peer did not stop.");
                _certificate?.Dispose(); _stop.Dispose();
            }
            public async Task Respond(Peer peer, Frame frame)
            { if (OnRequest != null) await OnRequest(peer, frame); else await peer.DefaultReply(frame); }
        }

        private sealed class Peer
        {
            private readonly PeerServer _owner;
            private readonly TcpClient _client;
            private readonly SemaphoreSlim _send = new SemaphoreSlim(1);
            private readonly List<Frame> _requests = new List<Frame>();
            private Stream _stream;
            private byte[] _key;
            private NonceCounter _incoming, _outgoing = new NonceCounter();
            public long PlayerId { get; private set; }
            public List<Frame> Requests { get { lock (_requests) return _requests.ToList(); } }
            public Peer(PeerServer owner, TcpClient client) { _owner = owner; _client = client; }
            public async Task Serve(X509Certificate2 certificate)
            {
                _stream = _client.GetStream();
                if (_owner.Tls)
                {
                    SslStream secure = new SslStream(_stream, false); _stream = secure;
                    await secure.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                }
                Frame first = await ReadFrame(_stream, _owner.Stop);
                if (first.Id != 10100) throw new InvalidDataException("Expected session request.");
                ByteWriter handshake = new ByteWriter(); handshake.AddInt(24); handshake.AddBytes(new byte[24]);
                await Write(FrameCodec.Encode(20100, handshake.ToArray(), 0));
                Frame auth = await ReadFrame(_stream, _owner.Stop);
                if (auth.Id != 10101) throw new InvalidDataException("Expected authentication.");
                _key = auth.Payload.Take(32).ToArray();
                byte[] inner = GameCrypto.PublicBoxDecrypt(auth.Payload.Skip(32).ToArray(), GameCrypto.LoginNonce(_key, ServerKeys.PublicKey), ServerKeys.PrivateKey, _key);
                _incoming = new NonceCounter(inner.Skip(24).Take(24).ToArray());
                ByteReader credentials = new ByteReader(inner, 48);
                PlayerId = credentials.ReadInt64(); string token = credentials.ReadString();
                long replyId = _owner.ReturnWrongIdentity ? PlayerId + 1 : PlayerId;
                ByteWriter body = new ByteWriter(); body.AddBytes(new byte[24]); body.AddBytes(_key); body.AddLong(replyId); body.AddLong(replyId); body.AddString(token);
                byte[] boxed = GameCrypto.PublicBoxEncrypt(body.ToArray(), GameCrypto.AuthReplyNonce(_incoming.ToArray(), _key, ServerKeys.PublicKey), ServerKeys.PrivateKey, _key);
                await Write(FrameCodec.Encode(20104, boxed, 0));
                await Reply(24101, new byte[] { 1 });
                if (PlayerId == _owner.PauseAfterLoginPlayerId)
                {
                    _client.ReceiveBufferSize = 4096;
                    await Task.Delay(Timeout.Infinite, _owner.Stop);
                }
                while (!_owner.Stop.IsCancellationRequested)
                {
                    Frame encrypted = await ReadFrame(_stream, _owner.Stop);
                    _incoming.Increment();
                    byte[] plain = GameCrypto.SecretBoxDecrypt(encrypted.Payload, _incoming.ToArray(), _key);
                    if (plain == null) throw new CryptographicException("Scenario client sent wrong nonce/ciphertext.");
                    Frame frame = new Frame(encrypted.Id, plain, encrypted.Version);
                    lock (_requests) _requests.Add(frame);
                    await _owner.Respond(this, frame);
                }
            }
            public Task DefaultReply(Frame frame)
            { return Reply(frame.Id == 14101 ? 24101 : frame.Id + 10000, frame.Payload); }
            public async Task Reply(int id, byte[] payload)
            {
                await _send.WaitAsync(_owner.Stop);
                try
                {
                    _outgoing.Increment();
                    byte[] packet = FrameCodec.Encode(id, GameCrypto.SecretBoxEncrypt(payload, _outgoing.ToArray(), _key), 0);
                    await _stream.WriteAsync(packet, _owner.Stop);
                }
                finally { _send.Release(); }
            }
            private Task Write(byte[] bytes) { return _stream.WriteAsync(bytes, _owner.Stop).AsTask(); }
            public void Close() { _client.Close(); _stream?.Dispose(); }
        }
        private static async Task<Frame> ReadFrame(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[7]; await stream.ReadExactlyAsync(header, token);
            int size = (header[2] << 16) | (header[3] << 8) | header[4];
            if (size > 1024 * 1024) throw new InvalidDataException("Scenario fixture frame exceeds 1 MiB.");
            byte[] payload = new byte[size]; await stream.ReadExactlyAsync(payload, token);
            return new Frame((header[0] << 8) | header[1], payload, (header[5] << 8) | header[6]);
        }
    }
}
