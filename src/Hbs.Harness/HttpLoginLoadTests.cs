using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.Stress;
using Hbs.Core.WebApi;

namespace Hbs.Harness
{
    /// <summary>Exercises real TCP requests against an owned, deterministic loopback server.</summary>
    internal static class HttpLoginLoadTests
    {
        private static int _failures;
        private static void Check(string name, bool condition)
        {
            if (!condition) { _failures++; Console.WriteLine("  FAIL " + name); }
        }

        public static int Run()
        {
            _failures = 0;
            try { RunAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { _failures++; Console.WriteLine("  FAIL unexpected " + ex.GetType().Name + ": " + ex.Message); }
            Console.WriteLine("http-login-load: " + (_failures == 0 ? "PASS" : _failures + " failure(s)"));
            return _failures == 0 ? 0 : 1;
        }

        private static async Task RunAsync()
        {
            var parsed = HttpLoginAccountCsv.Parse("username,password,playerId,passToken\r\nalpha,\"secret,\"\"pass\"\"\",101,token-a\r\nbravo,password2,,\r\n");
            Check("csv/quoted-password", parsed.Count == 2 && parsed[0].Password == "secret,\"pass\"" && parsed[0].ExpectedPlayerId == 101);
            Check("csv/optional-fields", parsed[1].ExpectedPlayerId == null && parsed[1].ExpectedPassToken == null);
            Check("csv/duplicate-rejected", Throws(() => HttpLoginAccountCsv.Parse("alpha,one\nALPHA,two\n")));
            Check("stages/increasing", HttpLoginBurst.ParseStages("1, 20,100").SequenceEqual(new[] { 1, 20, 100 }));
            Check("stages/invalid-rejected", Throws(() => HttpLoginBurst.ParseStages("1,20,20")) && Throws(() => HttpLoginBurst.ParseStages("1000000")));

            var accounts = new List<HttpLoginAccount>
            {
                Account("alpha", 101, "token-a"), Account("bravo", 102), Account("charlie", 103),
                Account("delta", 104), Account("extra1", 105), Account("extra2", 106)
            };
            using (var server = new MockServer(4, false))
            {
                var options = new HttpLoginBurstOptions { BaseUrl = server.Url, Stages = new[] { 4, 6 }, Accounts = accounts,
                    ConnectTimeoutMs = 3000, ResponseTimeoutMs = 200 };
                var stages = new List<HttpLoginBurstStage>();
                HttpLoginBurstReport report = await HttpLoginBurst.RunAsync(options, null, stages.Add, CancellationToken.None);
                await server.Finished;
                HttpLoginBurstStage stage = report.Stages[0];
                Check("burst/preconnected", stage.ConnectedBeforeBurst == 4 && stage.Requested == 4);
                Check("burst/outcomes", Value(stage, "success") == 1 && Value(stage, "http_401") == 1
                    && Value(stage, "wrong_identity") == 1 && Value(stage, "timeout") == 1);
                Check("burst/stop-on-failure", report.Stages.Count == 1 && stages.Count == 1 && !report.Passed);
                string json = report.ToJson();
                Check("burst/redacted-export", !json.Contains("test-password") && !json.Contains("token-a") && !json.Contains("alpha"));
            }
            using (var server = new MockServer(3, false, allSuccess: true))
            {
                var options = new HttpLoginBurstOptions { BaseUrl = server.Url, Stages = new[] { 1, 2 }, Accounts = accounts,
                    ConnectTimeoutMs = 3000, ResponseTimeoutMs = 3000 };
                HttpLoginBurstReport report = await HttpLoginBurst.RunAsync(options, null, null, CancellationToken.None);
                await server.Finished;
                Check("burst/incremental-pass", report.Passed && report.Stages.Count == 2 && report.Stages[1].Success == 2);
                Check("burst/latency", report.Stages[1].P50Ms.HasValue && report.Stages[1].P95Ms.HasValue);
            }
            using (var server = new MockServer(1, true))
            using (var cancellation = new CancellationTokenSource())
            {
                var options = new HttpLoginBurstOptions { BaseUrl = server.Url, Stages = new[] { 1 }, Accounts = accounts,
                    RepeatOneAccount = true, ConnectTimeoutMs = 3000, ResponseTimeoutMs = 10000 };
                cancellation.CancelAfter(250);
                Stopwatch clock = Stopwatch.StartNew();
                HttpLoginBurstReport report = await HttpLoginBurst.RunAsync(options, null, null, cancellation.Token);
                Check("burst/cancellation", report.Stopped && !report.Passed && clock.Elapsed < TimeSpan.FromSeconds(3));
            }
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(); int unused = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var offline = new HttpLoginBurstOptions { BaseUrl = "http://127.0.0.1:" + unused, Stages = new[] { 1 }, Accounts = accounts,
                RepeatOneAccount = true, ConnectTimeoutMs = 1000, ResponseTimeoutMs = 1000 };
            HttpLoginBurstReport unavailable = await HttpLoginBurst.RunAsync(offline, null, null, CancellationToken.None);
            Check("burst/connect-failure", !unavailable.Passed && unavailable.Stages[0].ConnectedBeforeBurst == 0
                && (Value(unavailable.Stages[0], "connect_error") + Value(unavailable.Stages[0], "connect_timeout") == 1));
        }

        private static int Value(HttpLoginBurstStage stage, string key) { int n; return stage.Outcomes.TryGetValue(key, out n) ? n : 0; }
        private static HttpLoginAccount Account(string name, long id, string token = null)
        { return new HttpLoginAccount { Username = name, Password = "test-password", ExpectedPlayerId = id, ExpectedPassToken = token }; }
        private static bool Throws(Action action) { try { action(); return false; } catch (FormatException) { return true; } catch (ArgumentException) { return true; } }

        private sealed class MockServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly bool _hang, _allSuccess;
            public string Url { get; }
            public Task Finished { get; }
            public MockServer(int expectedConnections, bool hang, bool allSuccess = false)
            {
                _hang = hang; _allSuccess = allSuccess;
                _listener = new TcpListener(IPAddress.Loopback, 0); _listener.Start(128);
                Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
                Finished = ServeAsync(expectedConnections);
            }
            private async Task ServeAsync(int count)
            {
                var sessions = new List<Task>();
                try
                {
                    for (int i = 0; i < count; i++) sessions.Add(HandleAsync(await _listener.AcceptTcpClientAsync()));
                    await Task.WhenAll(sessions);
                }
                catch (ObjectDisposedException) { }
                catch (SocketException) when (_stop.IsCancellationRequested) { }
            }
            private async Task HandleAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        NetworkStream stream = client.GetStream();
                        string request = await ReadRequestAsync(stream, _stop.Token);
                        int split = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        var data = MiniJson.ParseObject(request.Substring(split + 4));
                        string username = MiniJson.GetString(data, "username");
                        if (_hang) { await Task.Delay(Timeout.Infinite, _stop.Token); return; }
                        if (!_allSuccess && username == "delta") await Task.Delay(500, _stop.Token);
                        int status = !_allSuccess && username == "bravo" ? 401 : 200;
                        long id = username == "alpha" ? 101 : username == "bravo" ? 102 : 999;
                        if (_allSuccess && username == "bravo") id = 102;
                        string body = status == 401 ? "{}" : MiniJson.Serialize(new Dictionary<string, object> { ["playerId"] = id, ["username"] = username, ["passToken"] = username == "alpha" ? "token-a" : "token-other" });
                        byte[] payload = Encoding.UTF8.GetBytes(body);
                        bool chunked = username == "alpha";
                        string headers = "HTTP/1.1 " + status + " OK\r\nConnection: close\r\n" +
                            (chunked ? "Transfer-Encoding: chunked\r\n\r\n" : "Content-Length: " + payload.Length + "\r\n\r\n");
                        byte[] first = Encoding.ASCII.GetBytes(headers + (chunked ? payload.Length.ToString("X") + "\r\n" : ""));
                        await stream.WriteAsync(first, 0, first.Length, _stop.Token);
                        await stream.WriteAsync(payload, 0, payload.Length, _stop.Token);
                        if (chunked)
                        {
                            byte[] last = Encoding.ASCII.GetBytes("\r\n0\r\nX-Test: ok\r\n\r\n");
                            await stream.WriteAsync(last, 0, last.Length, _stop.Token);
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException || ex is SocketException) { }
                }
            }
            private static async Task<string> ReadRequestAsync(Stream stream, CancellationToken cancellation)
            {
                var bytes = new List<byte>(); byte[] buffer = new byte[512]; int header = -1, length = 0;
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellation);
                    if (read == 0) throw new IOException("client disconnected");
                    bytes.AddRange(buffer.Take(read));
                    string current = Encoding.UTF8.GetString(bytes.ToArray());
                    if (header < 0)
                    {
                        header = current.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (header >= 0)
                        {
                            string line = current.Substring(0, header).Split(new[] { "\r\n" }, StringSplitOptions.None)
                                .First(value => value.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                            length = int.Parse(line.Substring(line.IndexOf(':') + 1).Trim());
                        }
                    }
                    if (header >= 0 && bytes.Count >= header + 4 + length) return current;
                }
            }
            public void Dispose() { _stop.Cancel(); _listener.Stop(); _stop.Dispose(); }
        }
    }
}
