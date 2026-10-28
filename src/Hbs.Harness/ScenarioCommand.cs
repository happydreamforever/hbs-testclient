using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Scenarios;

namespace Hbs.Harness
{
    internal static class ScenarioCommand
    {
        internal static async Task<int> RunAsync(string[] args)
        {
            Dictionary<string, string> values;
            try
            {
                values = Parse(args, new[] { "--file", "--accounts", "--host", "--port", "--tls-name", "--tls-pin", "--tls-timeout", "--concurrency", "--ramp", "--csv" }, new[] { "--tls", "--help" });
                if (values.ContainsKey("--help")) { Usage(); return 0; }
                string path = Required(values, "--file");
                string accountsPath = Required(values, "--accounts");
                ScenarioProject project = ScenarioCodec.Deserialize(File.ReadAllText(path));
                ScenarioCodec.Validate(project);
                List<ScenarioAccount> accounts = ScenarioCodec.ImportAccounts(File.ReadAllText(accountsPath), project.Scenarios[0].Name);
                ScenarioCodec.Validate(project, accounts);
                bool tls = values.ContainsKey("--tls");
                ScenarioRunOptions options = ScenarioRunOptions.CreateDefault(Value(values, "--host", "127.0.0.1"), Number(values, "--port", tls ? 19339 : 9339, 1, 65535));
                options.UseTls = tls;
                options.TlsServerName = Value(values, "--tls-name", null);
                options.TlsCertificateSha256 = Value(values, "--tls-pin", null);
                options.TlsHandshakeTimeoutMs = Number(values, "--tls-timeout", options.TlsHandshakeTimeoutMs, 1, int.MaxValue);
                options.MaxConcurrent = Number(values, "--concurrency", options.MaxConcurrent, 1, int.MaxValue);
                options.RampPerSecond = Number(values, "--ramp", options.RampPerSecond, 0, int.MaxValue);
                options.CsvPath = Value(values, "--csv", null);
                if (!tls && (options.TlsServerName != null || options.TlsCertificateSha256 != null || values.ContainsKey("--tls-timeout")))
                    throw new ArgumentException("TLS settings require --tls.");
                if (string.IsNullOrWhiteSpace(options.Host)) throw new ArgumentException("--host must not be empty.");
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    ConsoleCancelEventHandler stop = delegate(object sender, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        cancellation.Cancel();
                    };
                    Console.CancelKeyPress += stop;
                    try
                    {
                        Console.WriteLine("scenario: users=" + accounts.Count + " transport=" + (tls ? "TLS" : "direct TCP")
                            + " target=" + options.Host + ":" + options.Port + " concurrency=" + options.MaxConcurrent
                            + " ramp=" + options.RampPerSecond + "/s; Ctrl+C stops all owned sessions.");
                        long observed = 0;
                        ScenarioRunResult result = await ScenarioRunner.RunAsync(project, accounts, options, delegate(ScenarioRunEvent progress)
                        {
                            long index = Interlocked.Increment(ref observed);
                            bool terminal = progress.State == "Completed" || progress.State == "Failed" || progress.State == "Canceled";
                            // Keep console output bounded for large projects; the
                            // optional CSV retains the full engine event stream.
                            if (terminal || index <= 60 || index % 1000 == 0)
                                Console.WriteLine("[scenario] player=" + progress.PlayerId + " scenario=" + progress.ScenarioName
                                    + " state=" + progress.State + " path=" + progress.StepPath
                                    + " sent=" + progress.MessagesSent + " steps=" + progress.StepsCompleted
                                    + " loops=" + progress.LoopsCompleted + " timeouts=" + progress.Timeouts);
                        }, cancellation.Token);
                        Console.WriteLine(result);
                        foreach (ScenarioUserResult user in result.Users.Where(user => user.Outcome != "Completed"))
                            Console.WriteLine("player=" + user.PlayerId + " scenario=" + user.ScenarioName + " " + user.Outcome
                                + (string.IsNullOrEmpty(user.Error) ? string.Empty : ": " + user.Error));
                        if (!string.IsNullOrEmpty(options.CsvPath)) Console.WriteLine("CSV: " + Path.GetFullPath(options.CsvPath));
                        if (result.Canceled || result.Users.Any(user => user.Outcome == "Canceled")) return 130;
                        if (result.Users.Any(user => user.Outcome == "Failed") || result.Users.Count != accounts.Count) return 1;
                        return result.Users.Count > 0 && result.Users.All(user => user.Outcome == "Completed") ? 0 : 1;
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        Console.WriteLine("Scenario run canceled.");
                        return 130;
                    }
                    finally { Console.CancelKeyPress -= stop; }
                }
            }
            catch (ArgumentException error) { Console.Error.WriteLine("scenario: " + error.Message); return 2; }
            catch (FormatException error) { Console.Error.WriteLine("scenario: " + error.Message); return 2; }
        }

        internal static int Example(string[] args)
        {
            Dictionary<string, string> values = Parse(args, new[] { "--out" }, new[] { "--help" });
            if (values.ContainsKey("--help")) { Console.WriteLine("scenario-example --out scenario.json"); return 0; }
            string path = Required(values, "--out");
            File.WriteAllText(path, ScenarioCodec.Serialize(ScenarioCodec.CreateExample()), new UTF8Encoding(false));
            Console.WriteLine("Wrote " + Path.GetFullPath(path));
            Console.WriteLine("Use existing, distinct player IDs and tokens in CSV; this command does not create accounts.");
            return 0;
        }

        private static Dictionary<string, string> Parse(string[] args, string[] valued, string[] flags)
        {
            Dictionary<string, string> parsed = new Dictionary<string, string>(StringComparer.Ordinal);
            HashSet<string> valueNames = new HashSet<string>(valued, StringComparer.Ordinal);
            HashSet<string> flagNames = new HashSet<string>(flags, StringComparer.Ordinal);
            for (int i = 1; i < args.Length; i++)
            {
                string name = args[i];
                if (parsed.ContainsKey(name)) throw new ArgumentException("Duplicate option " + name);
                if (flagNames.Contains(name)) parsed.Add(name, "true");
                else if (valueNames.Contains(name))
                {
                    if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("Missing value for " + name);
                    parsed.Add(name, args[i]);
                }
                else throw new ArgumentException("Unknown option " + name);
            }
            return parsed;
        }
        private static string Value(IDictionary<string, string> values, string name, string fallback)
        { string value; return values.TryGetValue(name, out value) ? value : fallback; }
        private static string Required(IDictionary<string, string> values, string name)
        {
            string value = Value(values, name, null);
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Required option " + name);
            return value;
        }
        private static int Number(IDictionary<string, string> values, string name, int fallback, int minimum, int maximum)
        {
            string text = Value(values, name, null);
            if (text == null) return fallback;
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < minimum || value > maximum)
                throw new ArgumentException(name + " must be " + minimum + ".." + maximum);
            return value;
        }
        private static void Usage()
        {
            Console.WriteLine("scenario --file scenario.json --accounts users.csv [--host HOST --port PORT]");
            Console.WriteLine("         [--tls --tls-name NAME --tls-pin SHA256 --tls-timeout MS]");
            Console.WriteLine("         [--concurrency N --ramp USERS_PER_SECOND --csv events.csv]");
            Console.WriteLine("Distinct existing accounts only. --ramp 0 starts immediately; Ctrl+C stops all sessions.");
            Console.WriteLine("Loop duration belongs in each JSON step's DurationMs field. Direct TCP defaults to 9339; TLS defaults to 19339.");
        }
    }
}
