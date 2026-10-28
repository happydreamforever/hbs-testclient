using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Core.Scenarios
{
    /// <summary>Runs one ordered scenario per existing account, with bounded parallel workers.</summary>
    public static class ScenarioRunner
    {
        public static async Task<ScenarioRunResult> RunAsync(ScenarioProject project, IList<ScenarioAccount> accounts,
            ScenarioRunOptions options, Action<ScenarioRunEvent> progress, CancellationToken cancellationToken)
        {
            if (accounts == null) throw new ArgumentNullException("accounts");
            // Own a frozen definition/credential/options snapshot. UI edits and
            // external mutable callers cannot alter an in-flight run.
            project = ScenarioCodec.Deserialize(ScenarioCodec.Serialize(project));
            List<ScenarioAccount> frozenAccounts = accounts.Select(a => a == null ? null : new ScenarioAccount {
                PlayerId = a.PlayerId, Token = a.Token, ScenarioName = a.ScenarioName }).ToList();
            ScenarioRunOptions frozen = CopyOptions(options ?? new ScenarioRunOptions());
            ScenarioCodec.Validate(project, frozenAccounts);
            ValidateOptions(frozen);
            HashSet<string> selectedNames = new HashSet<string>(frozenAccounts.Select(a => a.ScenarioName), StringComparer.Ordinal);
            foreach (ScenarioDefinition scenario in project.Scenarios.Where(s => selectedNames.Contains(s.Name)))
                if (ScenarioCodec.MinimumActions(scenario.Steps) > frozen.MaxStepsPerUser)
                    throw new FormatException("Scenario '" + scenario.Name + "' exceeds MaxStepsPerUser before networking.");

            Stopwatch clock = Stopwatch.StartNew();
            ScenarioUserResult[] users = new ScenarioUserResult[frozenAccounts.Count];
            Dictionary<string, ScenarioDefinition> definitions = project.Scenarios.ToDictionary(s => s.Name, StringComparer.Ordinal);
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (EventSink sink = new EventSink(frozen.CsvPath, progress, stop))
            {
                for (int i = 0; i < frozenAccounts.Count; i++) sink.Emit(new ScenarioRunEvent {
                    UserIndex = i, PlayerId = frozenAccounts[i].PlayerId, ScenarioName = frozenAccounts[i].ScenarioName,
                    State = "Queued", Detail = "Waiting for a worker" });
                int next = -1;
                int workers = Math.Min(frozen.MaxConcurrent, frozenAccounts.Count);
                Task[] tasks = new Task[workers];
                for (int worker = 0; worker < workers; worker++)
                {
                    tasks[worker] = Task.Run(async delegate
                    {
                        while (true)
                        {
                            int index = Interlocked.Increment(ref next);
                            if (index >= frozenAccounts.Count) return;
                            ScenarioAccount account = frozenAccounts[index];
                            users[index] = await RunUser(index, account, definitions[account.ScenarioName], frozen, clock, sink, stop.Token).ConfigureAwait(false);
                        }
                    });
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                if (sink.Failure != null) throw new IOException("Scenario event CSV could not be written; all sessions were stopped.", sink.Failure);
            }
            return new ScenarioRunResult { Users = users.ToList(), ElapsedMs = clock.Elapsed.TotalMilliseconds,
                Canceled = cancellationToken.IsCancellationRequested };
        }

        private static async Task<ScenarioUserResult> RunUser(int index, ScenarioAccount account, ScenarioDefinition scenario,
            ScenarioRunOptions options, Stopwatch runClock, EventSink sink, CancellationToken runToken)
        {
            ScenarioUserResult result = new ScenarioUserResult { PlayerId = account.PlayerId, ScenarioName = account.ScenarioName };
            Stopwatch clock = Stopwatch.StartNew();
            CancellationToken userToken;
            options.UserCancellationTokens.TryGetValue(account.PlayerId, out userToken);
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(runToken, userToken))
            {
                UserRun context = new UserRun { Index = index, Account = account, Result = result, Options = options,
                    Clock = clock, Sink = sink, Token = stop.Token };
                try
                {
                    context.Token.ThrowIfCancellationRequested();
                    long due = options.RampPerSecond > 0 ? (long)index * 1000 / options.RampPerSecond : 0;
                    long remaining = due - runClock.ElapsedMilliseconds;
                    if (remaining > 0) await Task.Delay((int)remaining, context.Token).ConfigureAwait(false);
                    using (GameSession session = new GameSession())
                    using (CancellationTokenRegistration cancel = context.Token.Register(session.Close))
                    {
                        context.Session = session;
                        // This callback runs under the receive gate. Only close
                        // the session here; progress/CSV run outside core IO locks.
                        session.CryptoSyncFailed += delegate { session.Close(); };
                        GameSessionOptions connection = GameSessionOptions.CreateDefault(options.Host, options.Port, account.PlayerId, account.Token);
                        connection.UseTls = options.UseTls;
                        connection.TlsServerName = options.TlsServerName;
                        connection.TlsCertificateSha256 = options.TlsCertificateSha256;
                        connection.TlsHandshakeTimeoutMs = options.TlsHandshakeTimeoutMs;
                        connection.ConnectTimeoutMs = options.ConnectTimeoutMs;
                        connection.HandshakeTimeoutMs = options.HandshakeTimeoutMs;
                        connection.BurstTimeoutMs = options.BurstTimeoutMs;
                        context.Emit("Connecting", "", "Opening " + (options.UseTls ? "TLS" : "direct TCP"));
                        await session.ConnectAsync(connection).ConfigureAwait(false);
                        context.Emit("LoggingIn", "", session.TransportDescription);
                        LoginResult login = await session.LoginAsync(connection).ConfigureAwait(false);
                        context.Token.ThrowIfCancellationRequested();
                        if (!login.Success) throw new InvalidOperationException("Login failed: " + login.Outcome
                            + (login.ErrorCode == 0 ? "" : " code=" + login.ErrorCode) + " " + (login.Error ?? login.Reason ?? ""));
                        if (login.PlayerId != account.PlayerId)
                            throw new InvalidOperationException("IdentityMismatch: expected player " + account.PlayerId + ", server authenticated " + login.PlayerId + ".");
                        context.CheckSession();
                        context.Emit("Ready", "", "Authenticated assigned player");
                        await context.Execute(scenario.Steps, "", 1).ConfigureAwait(false);
                        context.CheckSession();
                        result.Outcome = "Completed";
                    }
                }
                catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
                { result.Outcome = "Canceled"; result.Error = "Stopped"; }
                catch (Exception error)
                {
                    if (context.Token.IsCancellationRequested) { result.Outcome = "Canceled"; result.Error = "Stopped"; }
                    else { result.Outcome = "Failed"; result.Error = Limit(error.GetType().Name + ": " + error.Message, 2048).Replace(account.Token, "[redacted]"); }
                }
                finally
                {
                    if (context.Session != null)
                    {
                        result.CryptoFailures = context.Session.CryptoFailures;
                        context.Session.Close();
                    }
                    result.ElapsedMs = clock.Elapsed.TotalMilliseconds;
                    context.Emit(result.Outcome ?? "Failed", context.CurrentStepPath, result.Error ?? "Scenario completed", context.CurrentMessageId);
                }
            }
            return result;
        }

        private sealed class UserRun
        {
            internal int Index;
            internal ScenarioAccount Account;
            internal ScenarioUserResult Result;
            internal ScenarioRunOptions Options;
            internal Stopwatch Clock;
            internal EventSink Sink;
            internal CancellationToken Token;
            internal GameSession Session;
            internal string CurrentStepPath = "";
            internal int CurrentMessageId;
            private long _executed;

            internal void CheckSession()
            {
                Token.ThrowIfCancellationRequested();
                if (Session.CryptoFailures != 0) throw new InvalidOperationException("CryptoFailure: receive nonces or encrypted payload are invalid.");
                if (Session.State != SessionState.Logged) throw new IOException("Game connection closed during the scenario.");
            }

            internal async Task Execute(IList<ScenarioStep> steps, string prefix, int iteration)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    ScenarioStep step = steps[i];
                    string path = prefix + (i + 1).ToString(CultureInfo.InvariantCulture) + ":" + step.Name;
                    CurrentStepPath = path;
                    CurrentMessageId = step.Kind == ScenarioStepKind.Send ? step.MessageId : 0;
                    CheckSession();
                    if (++_executed > Options.MaxStepsPerUser) throw new InvalidOperationException("MaxStepsPerUser action budget exhausted.");
                    if (step.Kind == ScenarioStepKind.Loop)
                    {
                        Stopwatch loop = Stopwatch.StartNew();
                        for (int repeat = 1; ; repeat++)
                        {
                            await Execute(step.Children, path + "[" + repeat + "]/", repeat).ConfigureAwait(false);
                            Result.LoopsCompleted++;
                            Emit("LoopCompleted", path, "Iteration " + repeat);
                            if (step.DurationMs > 0 ? loop.ElapsedMilliseconds >= step.DurationMs : repeat >= step.RepeatCount) break;
                        }
                    }
                    else if (step.Kind == ScenarioStepKind.Delay)
                    {
                        await Task.Delay(step.DelayMs, Token).ConfigureAwait(false);
                        CheckSession(); Result.StepsCompleted++;
                        Emit("StepCompleted", path, "Delay " + step.DelayMs + " ms");
                    }
                    else
                    {
                        byte[] payload = ScenarioCodec.EncodePayload(step, Account.PlayerId, Index, iteration);
                        Emit("Sending", path, "Sending message", step.MessageId);
                        Stopwatch latency = Stopwatch.StartNew();
                        long before = Session.FramesSent;
                        Frame reply = null;
                        Exception sendFailure = null;
                        int deadlineExpired = 0;
                        // A synchronous Stream.Write can block before a reply
                        // waiter reaches its timer. Closing this owned session
                        // bounds both write and reply phases of a scenario Send.
                        using (CancellationTokenSource deadline = new CancellationTokenSource())
                        using (CancellationTokenRegistration expired = deadline.Token.Register(delegate
                        {
                            Interlocked.Exchange(ref deadlineExpired, 1);
                            Session.Close();
                        }))
                        {
                            deadline.CancelAfter(step.TimeoutMs);
                            try
                            {
                                if (step.ExpectedReplyId > 0)
                                    reply = await Session.SendAndWaitAsync(step.MessageId, payload, step.Version,
                                        step.ExpectedReplyId, step.TimeoutMs, Token).ConfigureAwait(false);
                                else { Token.ThrowIfCancellationRequested(); Session.SendFrame(step.MessageId, payload, step.Version); }
                            }
                            catch (Exception error) { sendFailure = error; }
                            finally { Result.MessagesSent += Math.Max(0, Session.FramesSent - before); }
                        }
                        Token.ThrowIfCancellationRequested();
                        if (Volatile.Read(ref deadlineExpired) != 0)
                        {
                            Result.Timeouts++;
                            throw new TimeoutException("Message " + step.MessageId + " exceeded its " + step.TimeoutMs + " ms send/reply deadline; stopped this user.", sendFailure);
                        }
                        if (sendFailure != null) ExceptionDispatchInfo.Capture(sendFailure).Throw();
                        CheckSession();
                        if (step.ExpectedReplyId > 0 && reply == null)
                        {
                            if (latency.ElapsedMilliseconds < step.TimeoutMs)
                            {
                                Session.Close();
                                throw new IOException("Connection closed while awaiting reply " + step.ExpectedReplyId + ".");
                            }
                            Result.Timeouts++;
                            Session.Close();
                            throw new TimeoutException("Expected fresh reply " + step.ExpectedReplyId + " within " + step.TimeoutMs + " ms; stopped this user.");
                        }
                        Result.StepsCompleted++;
                        Emit("StepCompleted", path, step.ExpectedReplyId == 0 ? "Sent" : "Received fresh reply",
                            step.MessageId, reply == null ? 0 : reply.Id, latency.Elapsed.TotalMilliseconds);
                    }
                }
            }

            internal void Emit(string state, string path, string detail, int message = 0, int reply = 0, double latency = 0)
            {
                Sink.Emit(new ScenarioRunEvent { UserIndex = Index, PlayerId = Account.PlayerId, ScenarioName = Account.ScenarioName,
                    StepPath = path, State = state, Detail = Limit(detail, 2048), MessageId = message, ReplyId = reply,
                    MessagesSent = Result.MessagesSent, StepsCompleted = Result.StepsCompleted, LoopsCompleted = Result.LoopsCompleted,
                    Timeouts = Result.Timeouts, LatencyMs = latency, ElapsedMs = Clock.Elapsed.TotalMilliseconds });
            }
        }

        private static void ValidateOptions(ScenarioRunOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.Host) || options.Port < 1 || options.Port > ushort.MaxValue)
                throw new ArgumentException("A host and port 1..65535 are required.");
            if (options.MaxConcurrent < 1 || options.MaxConcurrent > ScenarioCodec.MaxAccounts || options.RampPerSecond < 0 || options.RampPerSecond > 100000)
                throw new ArgumentException("Concurrency requires 1..10000 and ramp requires 0..100000 users/second.");
            if (options.MaxStepsPerUser < 1 || options.MaxStepsPerUser > ScenarioCodec.MaxExpandedSteps)
                throw new ArgumentException("MaxStepsPerUser requires 1..1000000.");
            foreach (int timeout in new[] { options.ConnectTimeoutMs, options.HandshakeTimeoutMs, options.BurstTimeoutMs, options.TlsHandshakeTimeoutMs })
                if (timeout < 1 || timeout > 600000) throw new ArgumentException("Connection/login timeouts require 1..600000 ms.");
            if (!options.UseTls && (!string.IsNullOrWhiteSpace(options.TlsServerName) || !string.IsNullOrWhiteSpace(options.TlsCertificateSha256)))
                throw new ArgumentException("TLS certificate settings require TLS transport.");
            if (!string.IsNullOrWhiteSpace(options.TlsCertificateSha256))
            {
                string pin = new string(options.TlsCertificateSha256.Where(c => !char.IsWhiteSpace(c) && c != ':' && c != '-').ToArray());
                if (pin.Length != 64 || pin.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("TLS pin must contain 64 hexadecimal digits.");
            }
        }

        private static ScenarioRunOptions CopyOptions(ScenarioRunOptions source)
        {
            return new ScenarioRunOptions { Host = source.Host, Port = source.Port, UseTls = source.UseTls,
                TlsServerName = source.TlsServerName, TlsCertificateSha256 = source.TlsCertificateSha256,
                TlsHandshakeTimeoutMs = source.TlsHandshakeTimeoutMs, MaxConcurrent = source.MaxConcurrent,
                RampPerSecond = source.RampPerSecond, ConnectTimeoutMs = source.ConnectTimeoutMs,
                HandshakeTimeoutMs = source.HandshakeTimeoutMs, BurstTimeoutMs = source.BurstTimeoutMs,
                MaxStepsPerUser = source.MaxStepsPerUser, CsvPath = source.CsvPath,
                UserCancellationTokens = source.UserCancellationTokens == null ? new Dictionary<long, CancellationToken>()
                    : new Dictionary<long, CancellationToken>(source.UserCancellationTokens) };
        }

        private static string Limit(string value, int length)
        { return value == null ? "" : value.Length <= length ? value : value.Substring(0, length); }

        private sealed class EventSink : IDisposable
        {
            private readonly object _gate = new object();
            private readonly StreamWriter _writer;
            private readonly Action<ScenarioRunEvent> _progress;
            private readonly CancellationTokenSource _stop;
            internal Exception Failure;
            private int _rows;

            internal EventSink(string path, Action<ScenarioRunEvent> progress, CancellationTokenSource stop)
            {
                _progress = progress; _stop = stop;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    string absolute = Path.GetFullPath(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(absolute));
                    _writer = new StreamWriter(absolute, false, new UTF8Encoding(false));
                    _writer.WriteLine("user_index,player_id,scenario,step_path,state,detail,message_id,reply_id,messages_sent,steps_completed,loops_completed,timeouts,latency_ms,elapsed_ms");
                    _writer.Flush();
                }
            }

            internal void Emit(ScenarioRunEvent value)
            {
                bool failed = false;
                lock (_gate)
                {
                    if (_writer != null && Failure == null)
                    {
                        try
                        {
                            _writer.WriteLine(string.Join(",", new[] {
                                value.UserIndex.ToString(CultureInfo.InvariantCulture), value.PlayerId.ToString(CultureInfo.InvariantCulture),
                                Escape(value.ScenarioName), Escape(value.StepPath), Escape(value.State), Escape(value.Detail),
                                value.MessageId.ToString(CultureInfo.InvariantCulture), value.ReplyId.ToString(CultureInfo.InvariantCulture),
                                value.MessagesSent.ToString(CultureInfo.InvariantCulture), value.StepsCompleted.ToString(CultureInfo.InvariantCulture),
                                value.LoopsCompleted.ToString(CultureInfo.InvariantCulture), value.Timeouts.ToString(CultureInfo.InvariantCulture),
                                value.LatencyMs.ToString("0.###", CultureInfo.InvariantCulture), value.ElapsedMs.ToString("0.###", CultureInfo.InvariantCulture) }));
                            if (++_rows % 64 == 0 || value.State == "Completed" || value.State == "Failed" || value.State == "Canceled") _writer.Flush();
                        }
                        catch (Exception error) { Failure = error; failed = true; }
                    }
                }
                if (failed) _stop.Cancel();
                if (_progress != null) { try { _progress(value); } catch (Exception) { /* An observer cannot corrupt session ordering. */ } }
            }

            private static string Escape(string text)
            { return "\"" + (text ?? "").Replace("\"", "\"\"") + "\""; }
            public void Dispose() { if (_writer != null) _writer.Dispose(); }
        }
    }
}
