using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Core.Stress
{
    public enum GameStressMode
    {
        /// <summary>Login, record the outcome, disconnect.</summary>
        LoginOnly,
        /// <summary>Login and hold the socket open for HoldSeconds (pool-filling).</summary>
        HoldOpen,
        /// <summary>Login and send 10108 every KeepAliveIntervalMs until HoldSeconds elapse.</summary>
        KeepAliveLoop
    }

    public class GameStressOptions
    {
        public string Host { get; set; }

        public int Port { get; set; }

        public bool UseTls { get; set; }

        public string TlsServerName { get; set; }

        public string TlsCertificateSha256 { get; set; }

        public int TlsHandshakeTimeoutMs { get; set; }

        public int Sessions { get; set; }

        /// <summary>New sessions per second at start (0 = all at once).</summary>
        public int RampPerSecond { get; set; }

        public int MaxConcurrent { get; set; }

        public GameStressMode Mode { get; set; }

        public int HoldSeconds { get; set; }

        public int KeepAliveIntervalMs { get; set; }

        public long UserId { get; set; }

        public string UserToken { get; set; }

        /// <summary>Give every session a distinct (negative) UserID — the server CREATES an account per session. Opt-in.</summary>
        public bool CreateAccountPerSession { get; set; }

        /// <summary>Wait for the post-login burst before counting a session as logged in.</summary>
        public bool WaitForBurst { get; set; }

        /// <summary>Probe: after login send a 10108 with a >2042-byte payload (server SAEA buffer is 2048).</summary>
        public bool OversizedProbe { get; set; }

        /// <summary>Probe: two 10108 frames in ONE TCP write — nonce desync detector.</summary>
        public bool CoalescedProbe { get; set; }

        public string CsvPath { get; set; }

        public static GameStressOptions CreateDefault(string host, int port)
        {
            return new GameStressOptions
            {
                Host = host,
                Port = port,
                UseTls = false,
                TlsHandshakeTimeoutMs = 10000,
                Sessions = 50,
                RampPerSecond = 25,
                MaxConcurrent = 50,
                Mode = GameStressMode.LoginOnly,
                HoldSeconds = 10,
                KeepAliveIntervalMs = 3000,
                // Fixed positive creds: the server creates a real account for
                // ANY UserID <= 0 or empty token, so the default must not trip
                // NewUser. Override with --user/--token or opt into per-session
                // account creation with --create-accounts.
                UserId = 100000,
                UserToken = "hbs-stress",
                WaitForBurst = true,
                CsvPath = null
            };
        }
    }

    public class StressSummary
    {
        public StressCounters Counters = new StressCounters();

        public List<SessionRecord> Records = new List<SessionRecord>();

        public double ElapsedSeconds;

        public string CsvPath;

        public override string ToString()
        {
            LatencyStats lat = Counters.Latencies();
            string line = Counters.ToString();
            if (Counters.Attempted > 0 && ElapsedSeconds > 0)
            {
                line += "\nsessions/sec=" + (Counters.Attempted / ElapsedSeconds).ToString("0.##")
                    + " elapsed=" + ElapsedSeconds.ToString("0.0") + "s";
            }
            line += "\nlatency: " + lat;
            if (!string.IsNullOrEmpty(CsvPath))
            {
                line += "\ncsv: " + CsvPath;
            }
            if (Counters.StatusCounts().Count > 0)
            {
                line += "\nhttp: " + string.Join(" ", Counters.StatusCounts().OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value).ToArray());
            }
            return line;
        }
    }

    /// <summary>
    /// Game-socket stress: N concurrent full login FSMs with ramp + semaphore, plus the
    /// oversized/coalesced wire probes. Hung (accepted but no 20100) is counted separately
    /// from transport errors because it means the server's SAEA pool (MaxOnlinePlayers+1)
    /// is exhausted — the connection is dead but healthy from TCP's point of view.
    /// </summary>
    public static class GameStress
    {
        public static async Task<StressSummary> RunAsync(GameStressOptions o, Action<string> log, CancellationToken ct)
        {
            if (log == null)
            {
                log = delegate { };
            }
            if (o.MaxConcurrent <= 0)
            {
                o.MaxConcurrent = 50;
            }
            StressSummary summary = new StressSummary();
            SemaphoreSlim gate = new SemaphoreSlim(o.MaxConcurrent);
            List<Task> tasks = new List<Task>(o.Sessions);
            Stopwatch clock = Stopwatch.StartNew();
            log("game stress: " + o.Sessions + " sessions, transport=" + (o.UseTls ? "TLS" : "direct TCP") + ", mode=" + o.Mode + ", ramp=" + o.RampPerSecond + "/s, maxConcurrent=" + o.MaxConcurrent
                + (o.CreateAccountPerSession ? " [WARN: each session creates a real account (UserID<=0)]" : "")
                + (o.OversizedProbe ? " [oversized probe]" : "")
                + (o.CoalescedProbe ? " [coalesced probe]" : ""));
            for (int i = 0; i < o.Sessions; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                int index = i;
                int startupDelayMs = o.RampPerSecond > 0 ? (int)((long)i * 1000 / o.RampPerSecond) : 0;
                tasks.Add(Task.Run(async delegate
                {
                    try
                    {
                        if (startupDelayMs > 0)
                        {
                            await Task.Delay(startupDelayMs, ct);
                        }
                        await gate.WaitAsync(ct);
                        try
                        {
                            if (!ct.IsCancellationRequested)
                            {
                                await RunOne(index, o, summary, log, ct);
                            }
                        }
                        finally
                        {
                            // Only a successful wait owns a permit.
                            gate.Release();
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // Queued/ramping sessions were never attempted.
                    }
                }));
            }
            try
            {
                await Task.WhenAll(tasks.ToArray());
            }
            catch (Exception)
            {
                // per-session failures are already recorded
            }
            summary.ElapsedSeconds = clock.ElapsedMilliseconds / 1000.0;
            if (!string.IsNullOrEmpty(o.CsvPath))
            {
                lock (summary.Records)
                {
                    CsvExporter.WriteSessions(o.CsvPath, summary.Records);
                }
                summary.CsvPath = o.CsvPath;
                log("csv written: " + o.CsvPath);
            }
            log("game stress done:\n" + summary);
            return summary;
        }

        private static async Task RunOne(int index, GameStressOptions o, StressSummary summary, Action<string> log, CancellationToken ct)
        {
            StressCounters counters = summary.Counters;
            Interlocked.Increment(ref counters.Attempted);
            SessionRecord record = new SessionRecord();
            record.Index = index;
            record.Kind = "game:" + o.Mode;
            Stopwatch total = Stopwatch.StartNew();
            GameSessionOptions options = GameSessionOptions.CreateDefault(o.Host, o.Port, o.UserId, o.UserToken);
            options.UseTls = o.UseTls;
            options.TlsServerName = o.TlsServerName;
            options.TlsCertificateSha256 = o.TlsCertificateSha256;
            options.TlsHandshakeTimeoutMs = o.TlsHandshakeTimeoutMs;
            options.WaitForBurst = o.WaitForBurst;
            if (o.CreateAccountPerSession)
            {
                // Server creates a real account whenever UserID <= 0.
                options.UserID = -1000000 - index;
                options.UserToken = "";
            }
            GameSession session = new GameSession();
            // Stop also aborts TCP/TLS setup, rather than waiting for its
            // timeout while queued sessions have already been canceled.
            CancellationTokenRegistration cancellation = ct.Register(session.Close);
            long loginStart = 0;
            try
            {
                session.CryptoSyncFailed += delegate(string message)
                {
                    log("[" + index + "] " + message);
                    Interlocked.Increment(ref counters.CryptoFailed);
                };
                double connectMs = 0;
                Stopwatch connectClock = Stopwatch.StartNew();
                try
                {
                    await session.ConnectAsync(options);
                    connectMs = connectClock.ElapsedMilliseconds;
                    record.ConnectMs = connectMs;
                    Interlocked.Increment(ref counters.Connected);
                }
                catch (Exception cex)
                {
                    record.Outcome = "ConnectFailed";
                    record.Detail = cex.Message;
                    record.TotalMs = total.ElapsedMilliseconds;
                    Interlocked.Increment(ref counters.TransportFailed);
                    Interlocked.Increment(ref counters.Failed);
                    return;
                }
                loginStart = Environment.TickCount;
                LoginResult login = await session.LoginAsync(options);
                record.RequestMs = Environment.TickCount - loginStart;
                counters.AddLatency(record.RequestMs);
                switch (login.Outcome)
                {
                    case LoginOutcome.LoggedIn:
                        record.Outcome = "LoggedIn";
                        record.Detail = "playerId=" + login.PlayerId;
                        Interlocked.Increment(ref counters.LoggedIn);
                        Interlocked.Increment(ref counters.Succeeded);
                        break;
                    case LoginOutcome.AuthFailed:
                        record.Outcome = "AuthFailed";
                        record.Detail = "code=" + login.ErrorCode + (string.IsNullOrEmpty(login.Reason) ? "" : " reason=" + login.Reason);
                        Interlocked.Increment(ref counters.AuthFailed);
                        Interlocked.Increment(ref counters.Failed);
                        break;
                    case LoginOutcome.Hung:
                        record.Outcome = "Hung";
                        record.Detail = login.Error;
                        Interlocked.Increment(ref counters.Hung);
                        Interlocked.Increment(ref counters.Failed);
                        break;
                    case LoginOutcome.TimedOut:
                        record.Outcome = "TimedOut";
                        record.Detail = login.Error;
                        Interlocked.Increment(ref counters.TimedOut);
                        Interlocked.Increment(ref counters.Failed);
                        break;
                    default:
                        record.Outcome = login.Outcome.ToString();
                        record.Detail = login.Error;
                        Interlocked.Increment(ref counters.TransportFailed);
                        Interlocked.Increment(ref counters.Failed);
                        break;
                }

                if (login.Success)
                {
                    await RunMode(index, o, session, counters, ct);
                }
            }
            catch (Exception ex)
            {
                record.Outcome = "Exception";
                record.Detail = ex.GetType().Name + ": " + ex.Message;
                Interlocked.Increment(ref counters.Failed);
            }
            finally
            {
                cancellation.Dispose();
                session.Close();
                record.BytesIn = session.BytesIn;
                record.BytesOut = session.BytesOut;
                record.TotalMs = total.ElapsedMilliseconds;
                Interlocked.Add(ref counters.BytesIn, session.BytesIn);
                Interlocked.Add(ref counters.BytesOut, session.BytesOut);
                lock (summary.Records)
                {
                    summary.Records.Add(record);
                }
            }
        }

        private static async Task RunMode(int index, GameStressOptions o, GameSession session, StressCounters counters, CancellationToken ct)
        {
            Stopwatch held = Stopwatch.StartNew();
            if (o.Mode == GameStressMode.LoginOnly)
            {
                if (o.CoalescedProbe)
                {
                    await CoalescedProbe(index, session, counters);
                }
                if (o.OversizedProbe)
                {
                    await OversizedProbe(index, session, counters);
                }
                return;
            }
            DateTime until = DateTime.UtcNow.AddSeconds(o.HoldSeconds);
            if (o.CoalescedProbe)
            {
                await CoalescedProbe(index, session, counters);
            }
            if (o.OversizedProbe)
            {
                await OversizedProbe(index, session, counters);
            }
            while (DateTime.UtcNow < until && !ct.IsCancellationRequested && session.State == SessionState.Logged)
            {
                if (o.Mode == GameStressMode.HoldOpen)
                {
                    await Task.Delay(250);
                    continue;
                }
                // KeepAliveLoop
                try
                {
                    session.SendFrame(MessageIds.KeepAlive, new byte[0], 1);
                    Frame ok = await session.WaitFrameAsync(MessageIds.KeepAliveOk, o.KeepAliveIntervalMs);
                    if (ok == null)
                    {
                        Interlocked.Increment(ref counters.Failed);
                        return;
                    }
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref counters.Failed);
                    return;
                }
                int remaining = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                await Task.Delay(Math.Max(50, Math.Min(o.KeepAliveIntervalMs, remaining)));
            }
            Interlocked.Add(ref counters.BytesOut, 0);
            GC.KeepAlive(held);
        }

        /// <summary>Two KeepAlives in one write: the server must answer twice and the
        /// receive nonce must advance twice — the classic desync detector.</summary>
        private static async Task CoalescedProbe(int index, GameSession session, StressCounters counters)
        {
            session.SendCoalesced(
                new Frame(MessageIds.KeepAlive, new byte[0], 1),
                new Frame(MessageIds.KeepAlive, new byte[0], 1));
            Frame first = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            Frame second = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 4000);
            bool both = first != null && second != null && session.CryptoFailures == 0;
            if (!both)
            {
                Interlocked.Increment(ref counters.Failed);
            }
        }

        /// <summary>2100-byte KeepAlive payload: crosses the server's 2048-byte SAEA buffer;
        /// the server must accumulate segments and still answer.</summary>
        private static async Task OversizedProbe(int index, GameSession session, StressCounters counters)
        {
            session.SendFrame(MessageIds.KeepAlive, new byte[2100], 1);
            Frame ok = await session.WaitFrameAsync(MessageIds.KeepAliveOk, 5000);
            if (ok == null)
            {
                Interlocked.Increment(ref counters.Failed);
            }
        }
    }
}
