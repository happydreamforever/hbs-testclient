using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Game;
using Hbs.Core.Stress;
using Hbs.Core.WebApi;

namespace Hbs.Harness
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length == 0 || args[0] == "help" || args[0] == "--help" || args[0] == "-h")
            {
                PrintUsage();
                return 0;
            }
            try
            {
                switch (args[0])
                {
                    case "selftest":
                        return Selftest(args);
                    case "e2e":
                        return E2eAsync(args).GetAwaiter().GetResult();
                    case "server-contracts":
                        return ServerContractTests.Run(Arg(args, "--assembly", null));
                    case "login":
                        return LoginAsync(args).GetAwaiter().GetResult();
                    case "stress":
                        return StressAsync(args).GetAwaiter().GetResult();
                    case "webstress":
                        return WebStressAsync(args).GetAwaiter().GetResult();
                    case "http-login-load":
                        return HttpLoginLoadAsync(args).GetAwaiter().GetResult();
                    case "scenario":
                        return ScenarioCommand.RunAsync(args).GetAwaiter().GetResult();
                    case "scenario-example":
                        return ScenarioCommand.Example(args);
                    default:
                        Console.WriteLine("unknown command: " + args[0]);
                        PrintUsage();
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("error: " + ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine(@"HBS harness — verification and load tooling for the HBS test client
usage:
  Hbs.Harness selftest crypto|framing|json|roundtrip|scenarios|httpload|all
      Known-answer tests against src/Hbs.Harness/Vectors/vectors.json.
  Hbs.Harness e2e [--python PATH] [--quiet] [--keep-report]
      Spawns tools/mockserver.py (independent Python crypto), performs the
      full login FSM + WebAPI + probes, and asserts the mock's decrypted
      report matches byte-for-byte. This is the core proof.
  Hbs.Harness server-contracts --assembly PATH/TO/HBS.exe
      Checks client bytes against actual HBS decoders/writers without starting
      the game server or contacting a database.
  Hbs.Harness login --host H --port P [--user ID --token T] [--minor 125]
                    [--tls --tls-name NAME --tls-pin SHA256 --tls-timeout 10000]
      One diagnostic login against a server; prints burst ids and nonces.
  Hbs.Harness stress --host H --port P [-n 200] [--ramp 25] [--concurrency 50]
                     [--mode login|hold|keepalive] [--hold 10] [--ka 3000]
                     [--csv FILE] [--create-accounts] [--oversized] [--coalesced]
                     [--tls --tls-name NAME --tls-pin SHA256 --tls-timeout 10000]
      Game-socket load: N full login FSMs; Hung/429/crypto desyncs counted.
      Direct TCP is the default. TLS uses normal certificate/name checks unless
      an exact DER-certificate SHA256 pin is supplied; name checks still apply.
  Hbs.Harness webstress --url http://H:8088 [-n 50] [--workers 8]
                        [--endpoint login|register|players|player|alliances]
                        [--user NAME --pass PW] [--pace] [--csv FILE]
      WebAPI load; 429s from the 10/min/IP limiter are counted separately.
  Hbs.Harness http-login-load --url URL --accounts FILE [--stages 1,100,500,1000]
                              [--timeout 15] [--connect-timeout 20]
                              [--repeat-first] [--continue] [--output FILE]
      Open connections then burst existing HTTP accounts against a running server.
      Account CSV: username,password[,playerId[,passToken]]. The JSON report has
      aggregates only. A single generator cannot open one million connections.
  Hbs.Harness scenario --file scenario.json --accounts users.csv [--host H --port P]
                       [--concurrency 4 --ramp 4 --csv events.csv]
                       [--tls --tls-name NAME --tls-pin SHA256 --tls-timeout 10000]
      Run assigned message/delay/loop scenarios on distinct existing accounts.
      Ctrl+C stops all sessions. Failed/canceled runs return a nonzero exit code.
  Hbs.Harness scenario-example --out scenario.json
      Write a starter project without creating accounts or embedding tokens.
  Hbs.Harness help");
        }

        private static string Arg(string[] args, string name, string fallback)
        {
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == name)
                {
                    return args[i + 1];
                }
            }
            return fallback;
        }

        private static bool HasFlag(string[] args, string name)
        {
            foreach (string a in args)
            {
                if (a == name)
                {
                    return true;
                }
            }
            return false;
        }

        private static int IntArg(string[] args, string name, int fallback)
        {
            string value = Arg(args, name, null);
            int parsed;
            if (value != null && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static long LongArg(string[] args, string name, long fallback)
        {
            string value = Arg(args, name, null);
            long parsed;
            if (value != null && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        // ---------------------------------------------------------------- selftest

        private static int Selftest(string[] args)
        {
            string which = args.Length > 1 ? args[1] : "all";
            int failures = 0;
            if (which == "crypto" || which == "all")
            {
                failures += SelfTests.RunCrypto();
            }
            if (which == "framing" || which == "all")
            {
                failures += SelfTests.RunFraming();
            }
            if (which == "json" || which == "all")
            {
                failures += SelfTests.RunJson();
            }
            if (which == "roundtrip" || which == "all")
            {
                failures += SelfTests.RunRoundtrip();
            }
            if (which == "scenarios" || which == "all")
            {
                failures += SelfTests.RunScenarios();
            }
            if (which == "httpload" || which == "all")
            {
                failures += HttpLoginLoadTests.Run();
            }
            if (failures != 0)
            {
                Console.WriteLine("selftest: " + failures + " suite(s) failed");
            }
            return failures == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- e2e

        private static async Task<int> HttpLoginLoadAsync(string[] args)
        {
            string path = Arg(args, "--accounts", null);
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Provide --accounts CSV with existing HTTP accounts.");
            if (new FileInfo(path).Length > 64L * 1024 * 1024) throw new FormatException("Account CSV exceeds the file size limit.");
            var accounts = HttpLoginAccountCsv.Parse(File.ReadAllText(path));
            int timeout = IntArg(args, "--timeout", 15), connectTimeout = IntArg(args, "--connect-timeout", 20);
            if (timeout < 1 || timeout > 3600 || connectTimeout < 1 || connectTimeout > 3600)
                throw new ArgumentException("Timeouts must be between 1 and 3600 seconds.");
            var options = new HttpLoginBurstOptions
            {
                BaseUrl = Arg(args, "--url", "http://127.0.0.1:8088"),
                Stages = HttpLoginBurst.ParseStages(Arg(args, "--stages", "1,100,250,500,700,1000")),
                Accounts = accounts, RepeatOneAccount = HasFlag(args, "--repeat-first"),
                ResponseTimeoutMs = timeout * 1000, ConnectTimeoutMs = connectTimeout * 1000,
                ContinueAfterFailure = HasFlag(args, "--continue")
            };
            using (var cancellation = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler handler = delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; cancellation.Cancel(); };
                Console.CancelKeyPress += handler;
                try
                {
                    HttpLoginBurstReport report = await HttpLoginBurst.RunAsync(options, line => Console.WriteLine(line), stage =>
                        Console.WriteLine("stage=" + stage.Requested + " connected=" + stage.ConnectedBeforeBurst + " success=" + stage.Success
                            + " failed=" + (stage.Requested - stage.Success) + " p95_ms=" + (stage.P95Ms.HasValue ? stage.P95Ms.Value.ToString("0.0", CultureInfo.InvariantCulture) : "n/a")),
                        cancellation.Token);
                    string output = Arg(args, "--output", null);
                    if (!string.IsNullOrEmpty(output)) File.WriteAllText(output, report.ToJson() + Environment.NewLine);
                    Console.WriteLine(report.Stopped ? "stopped" : report.Passed ? "PASS" : "FAIL");
                    return report.Passed ? 0 : 1;
                }
                finally { Console.CancelKeyPress -= handler; }
            }
        }

        private static async Task<int> E2eAsync(string[] args)
        {
            string python = Arg(args, "--python", Environment.GetEnvironmentVariable("HBS_PYTHON") ?? "python3");
            bool quiet = HasFlag(args, "--quiet");
            bool keep = HasFlag(args, "--keep-report");
            return await E2e.RunAsync(python, quiet, keep);
        }

        // ---------------------------------------------------------------- login

        private static async Task<int> LoginAsync(string[] args)
        {
            string host = Arg(args, "--host", "127.0.0.1");
            int port = IntArg(args, "--port", 9339);
            long userId = LongArg(args, "--user", 0);
            string token = Arg(args, "--token", "");
            GameSessionOptions options = GameSessionOptions.CreateDefault(host, port, userId, token);
            options.MinorVersion = IntArg(args, "--minor", 125);
            ApplyTlsOptions(args, options);
            GameSession session = new GameSession();
            session.Log += delegate(string line)
            {
                Console.WriteLine("  " + line);
            };
            session.CryptoSyncFailed += delegate(string message)
            {
                Console.WriteLine("  !! " + message);
            };
            try
            {
                Console.WriteLine("login -> " + host + ":" + port + " userId=" + userId + " transport=" + (options.UseTls ? "TLS" : "direct TCP"));
                await session.ConnectAsync(options);
                Console.WriteLine("transport: " + session.TransportDescription);
                LoginResult result = await session.LoginAsync(options);
                Console.WriteLine("outcome: " + result.Outcome
                    + (result.Success ? " playerId=" + result.PlayerId : " code=" + result.ErrorCode + " " + (result.Reason ?? result.Error)));
                if (result.BurstIds != null)
                    Console.WriteLine("burst: " + string.Join(",", result.BurstIds.ToArray()));
                return result.Success ? 0 : 1;
            }
            finally { session.Close(); }
        }

        private static void ApplyTlsOptions(string[] args, GameSessionOptions options)
        {
            options.UseTls = HasFlag(args, "--tls");
            options.TlsServerName = Arg(args, "--tls-name", Arg(args, "--tls-server-name", null));
            options.TlsCertificateSha256 = Arg(args, "--tls-pin", Arg(args, "--tls-cert-sha256", null));
            options.TlsHandshakeTimeoutMs = IntArg(args, "--tls-timeout", 10000);
        }

        // ---------------------------------------------------------------- stress

        private static async Task<int> StressAsync(string[] args)
        {
            string host = Arg(args, "--host", "127.0.0.1");
            int port = IntArg(args, "--port", 9339);
            GameStressOptions options = GameStressOptions.CreateDefault(host, port);
            GameSessionOptions transport = GameSessionOptions.CreateDefault(host, port, 0, "");
            ApplyTlsOptions(args, transport);
            options.UseTls = transport.UseTls;
            options.TlsServerName = transport.TlsServerName;
            options.TlsCertificateSha256 = transport.TlsCertificateSha256;
            options.TlsHandshakeTimeoutMs = transport.TlsHandshakeTimeoutMs;
            options.Sessions = IntArg(args, "-n", IntArg(args, "--sessions", 50));
            options.RampPerSecond = IntArg(args, "--ramp", 25);
            options.MaxConcurrent = IntArg(args, "--concurrency", Math.Max(8, options.Sessions));
            string mode = Arg(args, "--mode", "login");
            if (mode == "hold")
            {
                options.Mode = GameStressMode.HoldOpen;
            }
            else if (mode == "keepalive")
            {
                options.Mode = GameStressMode.KeepAliveLoop;
            }
            options.HoldSeconds = IntArg(args, "--hold", 10);
            options.KeepAliveIntervalMs = IntArg(args, "--ka", 3000);
            options.UserId = LongArg(args, "--user", options.UserId);
            options.UserToken = Arg(args, "--token", options.UserToken);
            options.CreateAccountPerSession = HasFlag(args, "--create-accounts");
            options.OversizedProbe = HasFlag(args, "--oversized");
            options.CoalescedProbe = HasFlag(args, "--coalesced");
            options.CsvPath = Arg(args, "--csv", null);
            StressSummary summary = await GameStress.RunAsync(options, delegate(string line)
            {
                Console.WriteLine("[stress] " + line);
            }, CancellationToken.None);
            return summary.Counters.Succeeded > 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- webstress

        private static async Task<int> WebStressAsync(string[] args)
        {
            string url = Arg(args, "--url", "http://127.0.0.1:8088");
            WebStressOptions options = WebStressOptions.CreateDefault(url);
            options.Requests = IntArg(args, "-n", IntArg(args, "--requests", 50));
            options.Workers = IntArg(args, "--workers", 8);
            string endpoint = Arg(args, "--endpoint", "login");
            if (endpoint == "register")
            {
                options.Endpoint = WebStressEndpoint.Register;
            }
            else if (endpoint == "players")
            {
                options.Endpoint = WebStressEndpoint.Players;
            }
            else if (endpoint == "player")
            {
                options.Endpoint = WebStressEndpoint.Player;
            }
            else if (endpoint == "alliances")
            {
                options.Endpoint = WebStressEndpoint.Alliances;
            }
            options.ExistingUsername = Arg(args, "--user", null);
            options.ExistingPassword = Arg(args, "--pass", null);
            options.PaceUnderRateLimit = HasFlag(args, "--pace");
            options.CsvPath = Arg(args, "--csv", null);
            StressSummary summary = await WebStress.RunAsync(options, delegate(string line)
            {
                Console.WriteLine("[webstress] " + line);
            }, CancellationToken.None);
            return summary.Counters.Attempted > 0 ? 0 : 1;
        }
    }
}
