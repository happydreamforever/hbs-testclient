using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.WebApi;

namespace Hbs.Core.Stress
{
    /// <summary>Credentials for an existing HTTP account. Never include these in reports.</summary>
    public sealed class HttpLoginAccount
    {
        public string Username { get; set; }
        public string Password { get; set; }
        public long? ExpectedPlayerId { get; set; }
        public string ExpectedPassToken { get; set; }
    }

    /// <summary>Imports username,password[,playerId[,passToken]] with optional header and CSV quoting.</summary>
    public static class HttpLoginAccountCsv
    {
        public const int MaxAccounts = 60000;
        private const int MaxCharacters = 16 * 1024 * 1024;

        public static List<HttpLoginAccount> Parse(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            if (text.Length > MaxCharacters) throw new FormatException("Account CSV exceeds 16 MiB characters.");
            List<List<string>> rows = ReadRows(text.TrimStart('\uFEFF'));
            var accounts = new List<HttpLoginAccount>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool first = true;
            foreach (List<string> row in rows)
            {
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                if (first && row[0].Trim().Equals("username", StringComparison.OrdinalIgnoreCase))
                {
                    if (row.Count < 2 || row.Count > 4 || !row[1].Trim().Equals("password", StringComparison.OrdinalIgnoreCase)
                        || (row.Count >= 3 && !row[2].Trim().Equals("playerId", StringComparison.OrdinalIgnoreCase))
                        || (row.Count == 4 && !row[3].Trim().Equals("passToken", StringComparison.OrdinalIgnoreCase)))
                        throw new FormatException("CSV header must be username,password[,playerId[,passToken]].");
                    first = false;
                    continue;
                }
                first = false;
                if (row.Count < 2 || row.Count > 4) throw new FormatException("Each CSV row needs username,password[,playerId[,passToken]].");
                string username = row[0].Trim();
                string password = row[1];
                if (username.Length < 3 || username.Length > 32 || !names.Add(username))
                    throw new FormatException("Usernames must be 3–32 characters and unique in the CSV.");
                if (string.IsNullOrEmpty(password) || password.Length > 128)
                    throw new FormatException("Each CSV account needs a nonempty password of at most 128 characters.");
                long parsed;
                long? playerId = null;
                if (row.Count >= 3 && !string.IsNullOrWhiteSpace(row[2]))
                {
                    if (!long.TryParse(row[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed <= 0)
                        throw new FormatException("Expected player IDs must be positive integers.");
                    playerId = parsed;
                }
                string token = row.Count == 4 && !string.IsNullOrEmpty(row[3]) ? row[3] : null;
                if (token != null && token.Length > 4096) throw new FormatException("Expected tokens cannot exceed 4096 characters.");
                accounts.Add(new HttpLoginAccount { Username = username, Password = password, ExpectedPlayerId = playerId, ExpectedPassToken = token });
                if (accounts.Count > MaxAccounts) throw new FormatException("At most 60,000 account rows are supported per generator.");
            }
            if (accounts.Count == 0) throw new FormatException("Account CSV is empty.");
            return accounts;
        }

        private static List<List<string>> ReadRows(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false, closed = false;
            for (int i = 0; i <= text.Length; i++)
            {
                char c = i == text.Length ? '\n' : text[i];
                if (quoted)
                {
                    if (i == text.Length) throw new FormatException("Unterminated CSV quote.");
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else { quoted = false; closed = true; }
                    }
                    else field.Append(c);
                }
                else if (c == ',' || c == '\r' || c == '\n')
                {
                    row.Add(field.ToString()); field.Clear(); closed = false;
                    if (c != ',')
                    {
                        rows.Add(row); row = new List<string>();
                        if (rows.Count > MaxAccounts + 2) throw new FormatException("Account CSV exceeds the row budget.");
                        if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    }
                }
                else if (c == '"' && field.Length == 0 && !closed) quoted = true;
                else
                {
                    if (closed || c == '"') throw new FormatException("Unexpected characters or quote in CSV field.");
                    field.Append(c);
                }
            }
            return rows;
        }
    }

    public sealed class HttpLoginBurstOptions
    {
        public string BaseUrl { get; set; }
        public IList<int> Stages { get; set; }
        public IList<HttpLoginAccount> Accounts { get; set; }
        public bool RepeatOneAccount { get; set; }
        public int ConnectTimeoutMs { get; set; } = 20000;
        public int ResponseTimeoutMs { get; set; } = 15000;
        public bool ContinueAfterFailure { get; set; }
    }

    public sealed class HttpLoginBurstStage
    {
        public int Requested { get; internal set; }
        public int ConnectedBeforeBurst { get; internal set; }
        public double ConnectSeconds { get; internal set; }
        public double SendSeconds { get; internal set; }
        public double WallSeconds { get; internal set; }
        public Dictionary<string, int> Outcomes { get; internal set; }
        public double? P50Ms { get; internal set; }
        public double? P95Ms { get; internal set; }
        public double? P99Ms { get; internal set; }
        public string NotAttempted { get; internal set; }
        public int Success { get { int count; return Outcomes != null && Outcomes.TryGetValue("success", out count) ? count : 0; } }
        public bool Passed { get { return ConnectedBeforeBurst == Requested && Success == Requested; } }
    }

    public sealed class HttpLoginBurstReport
    {
        public string Target { get; internal set; }
        public bool RepeatOneAccount { get; internal set; }
        public int ResponseTimeoutMs { get; internal set; }
        public int ExpectedStageCount { get; internal set; }
        public bool Stopped { get; internal set; }
        public List<HttpLoginBurstStage> Stages { get; } = new List<HttpLoginBurstStage>();
        public bool Passed { get { return !Stopped && Stages.Count == ExpectedStageCount && Stages.Count > 0 && Stages.All(stage => stage.Passed); } }

        /// <summary>Aggregate results only: never exports usernames, passwords, tokens, or response bodies.</summary>
        public string ToJson()
        {
            var stages = new List<object>();
            foreach (HttpLoginBurstStage stage in Stages)
            {
                var outcomes = new Dictionary<string, object>();
                foreach (var outcome in stage.Outcomes) outcomes.Add(outcome.Key, outcome.Value);
                stages.Add(new Dictionary<string, object>
                {
                    ["requested"] = stage.Requested, ["connected_before_burst"] = stage.ConnectedBeforeBurst,
                    ["connect_seconds"] = stage.ConnectSeconds, ["send_seconds"] = stage.SendSeconds,
                    ["wall_seconds"] = stage.WallSeconds, ["outcomes"] = outcomes,
                    ["success_p50_ms"] = stage.P50Ms, ["success_p95_ms"] = stage.P95Ms, ["success_p99_ms"] = stage.P99Ms,
                    ["not_attempted"] = stage.NotAttempted, ["passed"] = stage.Passed
                });
            }
            return MiniJson.Serialize(new Dictionary<string, object>
            {
                ["type"] = "direct_http_login_burst", ["target"] = Target,
                ["account_mode"] = RepeatOneAccount ? "single_reused" : "distinct",
                ["response_deadline_ms"] = ResponseTimeoutMs, ["stages"] = stages,
                ["expected_stage_count"] = ExpectedStageCount, ["stopped"] = Stopped, ["passed"] = Passed
            });
        }
    }

    /// <summary>Pre-opens TCP/TLS connections and then sends an HTTP login burst to a running server.</summary>
    public static class HttpLoginBurst
    {
        public const int MaximumStage = 60000; // One source IP has at most 65,535 TCP source ports.
        private const int MaxResponseBytes = 1024 * 1024;

        public static IList<int> ParseStages(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Enter a comma-separated list of stage sizes.");
            var result = new List<int>();
            int previous = 0;
            foreach (string item in text.Split(','))
            {
                int count;
                if (!int.TryParse(item.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out count)
                    || count < 1 || count > MaximumStage || count <= previous)
                    throw new ArgumentException("Stages must increase and contain whole numbers from 1 to 60,000 per generator.");
                result.Add(count); previous = count;
            }
            return result;
        }

        public static async Task<HttpLoginBurstReport> RunAsync(HttpLoginBurstOptions options,
            Action<string> progress, Action<HttpLoginBurstStage> stageCompleted, CancellationToken cancellation)
        {
            Uri target = Validate(options);
            if (progress == null) progress = delegate { };
            if (stageCompleted == null) stageCompleted = delegate { };
            var report = new HttpLoginBurstReport { Target = target.GetLeftPart(UriPartial.Path).TrimEnd('/'),
                RepeatOneAccount = options.RepeatOneAccount, ResponseTimeoutMs = options.ResponseTimeoutMs,
                ExpectedStageCount = options.Stages.Count };
            try
            {
                foreach (int count in options.Stages)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string capacityError = LocalCapacityError(count);
                    HttpLoginBurstStage result;
                    if (capacityError != null)
                    {
                        progress("Stage not attempted: " + capacityError);
                        result = new HttpLoginBurstStage { Requested = count, NotAttempted = capacityError,
                            Outcomes = new Dictionary<string, int> { ["not_attempted"] = count } };
                    }
                    else
                    {
                        progress("Opening " + count.ToString("N0") + " connections.");
                        result = await RunStageAsync(target, count, options, progress, cancellation).ConfigureAwait(false);
                    }
                    report.Stages.Add(result);
                    stageCompleted(result);
                    if (capacityError != null || (!result.Passed && !options.ContinueAfterFailure)) break;
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { report.Stopped = true; }
            return report;
        }

        private static Uri Validate(HttpLoginBurstOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");
            Uri target = ParseTarget(options.BaseUrl);
            if (options.Stages == null || options.Stages.Count == 0) throw new ArgumentException("At least one stage is required.");
            int previous = 0;
            foreach (int stage in options.Stages)
            {
                if (stage <= previous || stage > MaximumStage) throw new ArgumentException("Stages must increase and be at most 60,000 per generator.");
                previous = stage;
            }
            if (options.ConnectTimeoutMs < 1 || options.ResponseTimeoutMs < 1)
                throw new ArgumentException("Connection and response timeouts must be positive.");
            if (options.Accounts == null || options.Accounts.Count == 0) throw new ArgumentException("Provide an existing account or an accounts CSV.");
            if (!options.RepeatOneAccount && options.Accounts.Count < previous)
                throw new ArgumentException("The CSV needs at least " + previous.ToString("N0") + " distinct accounts for the largest stage.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HttpLoginAccount account in options.Accounts)
            {
                if (account == null || string.IsNullOrWhiteSpace(account.Username) || string.IsNullOrEmpty(account.Password))
                    throw new ArgumentException("Every selected account needs a username and password.");
                if (!options.RepeatOneAccount && !names.Add(account.Username)) throw new ArgumentException("CSV usernames must be unique.");
            }
            return target;
        }

        public static Uri ParseTarget(string baseUrl)
        {
            Uri target;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out target)
                || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrEmpty(target.Host) || !string.IsNullOrEmpty(target.UserInfo)
                || !string.IsNullOrEmpty(target.Query) || !string.IsNullOrEmpty(target.Fragment))
                throw new ArgumentException("Enter an HTTP or HTTPS base URL without credentials, query, or fragment.");
            return target;
        }

        private sealed class Connection : IDisposable
        {
            internal TcpClient Client;
            internal Stream Stream;
            internal string Error;
            public void Dispose() { if (Stream != null) Stream.Dispose(); if (Client != null) Client.Close(); }
        }
        private sealed class Outcome { internal string Name; internal double? ElapsedMs; }
        private sealed class Response { internal int Status; internal byte[] Body; }

        private static async Task<HttpLoginBurstStage> RunStageAsync(Uri target, int count, HttpLoginBurstOptions options,
            Action<string> progress, CancellationToken cancellation)
        {
            var connections = new Connection[count];
            var connectTasks = new Task<Connection>[count];
            var connectClock = Stopwatch.StartNew();
            bool connectedTasksCompleted = false;
            try
            {
                for (int i = 0; i < count; i++) connectTasks[i] = ConnectAsync(target, options.ConnectTimeoutMs, cancellation);
                connections = await Task.WhenAll(connectTasks).ConfigureAwait(false);
                connectedTasksCompleted = true;
                connectClock.Stop();
                cancellation.ThrowIfCancellationRequested();
                int connected = connections.Count(c => c.Stream != null);
                progress("Connected " + connected.ToString("N0") + " / " + count.ToString("N0") + "; sending login burst.");
                var sendClock = Stopwatch.StartNew();
                var tasks = new Task<Outcome>[count];
                for (int i = 0; i < count; i++)
                {
                    Connection connection = connections[i];
                    if (connection.Stream == null) tasks[i] = Task.FromResult(new Outcome { Name = connection.Error });
                    else tasks[i] = LoginAsync(target, connection, options.Accounts[options.RepeatOneAccount ? 0 : i], options.ResponseTimeoutMs, cancellation);
                }
                double sendSeconds = sendClock.Elapsed.TotalSeconds;
                Outcome[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
                sendClock.Stop();
                cancellation.ThrowIfCancellationRequested();
                var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
                var successes = new List<double>();
                foreach (Outcome outcome in results)
                {
                    int old; outcomes.TryGetValue(outcome.Name, out old); outcomes[outcome.Name] = old + 1;
                    if (outcome.Name == "success" && outcome.ElapsedMs.HasValue) successes.Add(outcome.ElapsedMs.Value);
                }
                successes.Sort();
                return new HttpLoginBurstStage
                {
                    Requested = count, ConnectedBeforeBurst = connected, ConnectSeconds = Math.Round(connectClock.Elapsed.TotalSeconds, 3),
                    SendSeconds = Math.Round(sendSeconds, 3), WallSeconds = Math.Round(sendClock.Elapsed.TotalSeconds, 3), Outcomes = outcomes,
                    P50Ms = Percentile(successes, .50), P95Ms = Percentile(successes, .95), P99Ms = Percentile(successes, .99)
                };
            }
            finally
            {
                if (connectedTasksCompleted)
                {
                    foreach (Connection connection in connections) if (connection != null) connection.Dispose();
                }
                else
                {
                    // If cancellation interrupted WhenAll, completed connections must still be closed.
                    foreach (Task<Connection> task in connectTasks)
                        if (task != null && task.Status == TaskStatus.RanToCompletion && task.Result != null) task.Result.Dispose();
                }
            }
        }

        private static double? Percentile(List<double> sorted, double fraction)
        {
            return sorted.Count == 0 ? (double?)null : Math.Round(sorted[(int)((sorted.Count - 1) * fraction)], 1);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MemoryStatus
        {
            internal uint Length, MemoryLoad;
            internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
                TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        private static string LocalCapacityError(int connections)
        {
            // Conservative client-side guard, not a measurement of server capacity.
            ulong estimatedBytes = (ulong)connections * 128UL * 1024UL;
            if (!Environment.Is64BitProcess && estimatedBytes > 512UL * 1024UL * 1024UL)
                return "estimated connection memory exceeds 512 MiB in a 32-bit client; use a 64-bit generator.";
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                if (GlobalMemoryStatusEx(ref status) && estimatedBytes > status.AvailablePhysical / 2)
                    return "estimated connection memory " + (estimatedBytes / (1024UL * 1024UL)) +
                        " MiB exceeds half of available client memory " + (status.AvailablePhysical / (1024UL * 1024UL)) + " MiB.";
            }
            return null;
        }

        private static async Task<Connection> ConnectAsync(Uri target, int timeoutMs, CancellationToken cancellation)
        {
            var client = new TcpClient { NoDelay = true };
            var clock = Stopwatch.StartNew();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(timeoutMs);
                using (deadline.Token.Register(() => client.Close()))
                {
                    try
                    {
                        await client.ConnectAsync(target.DnsSafeHost, target.Port).ConfigureAwait(false);
                        Stream stream = client.GetStream();
                        if (target.Scheme == Uri.UriSchemeHttps)
                        {
                            var tls = new SslStream(stream, false);
                            await tls.AuthenticateAsClientAsync(target.DnsSafeHost).ConfigureAwait(false);
                            stream = tls;
                        }
                        deadline.Token.ThrowIfCancellationRequested();
                        if (clock.Elapsed.TotalMilliseconds > timeoutMs)
                        {
                            client.Close();
                            return new Connection { Error = "connect_timeout" };
                        }
                        return new Connection { Client = client, Stream = stream };
                    }
                    catch (Exception ex)
                    {
                        client.Close();
                        if (cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation);
                        return new Connection { Error = deadline.IsCancellationRequested || clock.Elapsed.TotalMilliseconds > timeoutMs ? "connect_timeout" : ex is AuthenticationException ? "tls_error" : "connect_error" };
                    }
                }
            }
        }

        private static async Task<Outcome> LoginAsync(Uri target, Connection connection, HttpLoginAccount account,
            int timeoutMs, CancellationToken cancellation)
        {
            var clock = Stopwatch.StartNew();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(timeoutMs);
                using (deadline.Token.Register(() => connection.Client.Close()))
                {
                    try
                    {
                        string body = MiniJson.Serialize(new Dictionary<string, object> { ["username"] = account.Username, ["password"] = account.Password });
                        byte[] payload = Encoding.UTF8.GetBytes(body);
                        string basePath = target.AbsolutePath.TrimEnd('/');
                        string headers = "POST " + basePath + "/api/login HTTP/1.1\r\nHost: " + target.Authority +
                            "\r\nContent-Type: application/json\r\nAccept: application/json\r\nConnection: close\r\nContent-Length: " + payload.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n";
                        byte[] prefix = Encoding.ASCII.GetBytes(headers);
                        byte[] request = new byte[prefix.Length + payload.Length];
                        Buffer.BlockCopy(prefix, 0, request, 0, prefix.Length);
                        Buffer.BlockCopy(payload, 0, request, prefix.Length, payload.Length);
                        await connection.Stream.WriteAsync(request, 0, request.Length, deadline.Token).ConfigureAwait(false);
                        await connection.Stream.FlushAsync(deadline.Token).ConfigureAwait(false);
                        Response response = await ReadResponseAsync(connection.Stream, deadline.Token).ConfigureAwait(false);
                        string outcome = "http_" + response.Status.ToString(CultureInfo.InvariantCulture);
                        if (response.Status == 200)
                        {
                            Dictionary<string, object> data = MiniJson.ParseObject(Encoding.UTF8.GetString(response.Body));
                            object playerIdValue, usernameValue, tokenValue;
                            data.TryGetValue("playerId", out playerIdValue);
                            long id = playerIdValue is long ? (long)playerIdValue : 0;
                            data.TryGetValue("username", out usernameValue);
                            data.TryGetValue("passToken", out tokenValue);
                            string username = usernameValue as string;
                            string token = tokenValue as string;
                            outcome = id > 0 && !string.IsNullOrEmpty(token)
                                && string.Equals(username, account.Username, StringComparison.OrdinalIgnoreCase)
                                && (!account.ExpectedPlayerId.HasValue || account.ExpectedPlayerId.Value == id)
                                && (account.ExpectedPassToken == null || string.Equals(account.ExpectedPassToken, token, StringComparison.Ordinal))
                                ? "success" : "wrong_identity";
                        }
                        if (deadline.IsCancellationRequested || clock.Elapsed.TotalMilliseconds > timeoutMs) outcome = "timeout";
                        return new Outcome { Name = outcome, ElapsedMs = clock.Elapsed.TotalMilliseconds };
                    }
                    catch (Exception ex)
                    {
                        if (cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation);
                        string outcome = deadline.IsCancellationRequested || clock.Elapsed.TotalMilliseconds > timeoutMs ? "timeout" : ex is FormatException ? "invalid_response" : "read_error";
                        return new Outcome { Name = outcome, ElapsedMs = clock.Elapsed.TotalMilliseconds };
                    }
                }
            }
        }

        private static async Task<Response> ReadResponseAsync(Stream stream, CancellationToken cancellation)
        {
            var buffer = new byte[4096];
            using (var data = new MemoryStream())
            {
                int headerEnd = -1, length = -1, status = 0;
                bool chunked = false;
                while (data.Length <= MaxResponseBytes)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false);
                    if (read > 0) data.Write(buffer, 0, read);
                    byte[] bytes = data.GetBuffer();
                    int used = (int)data.Length;
                    if (headerEnd < 0)
                    {
                        headerEnd = Find(bytes, 0, used, new byte[] { 13, 10, 13, 10 });
                        if (headerEnd >= 0)
                        {
                            string[] lines = Encoding.ASCII.GetString(bytes, 0, headerEnd).Split(new[] { "\r\n" }, StringSplitOptions.None);
                            string[] first = lines[0].Split(' ');
                            if (first.Length < 2 || !first[0].StartsWith("HTTP/1.", StringComparison.Ordinal) || !int.TryParse(first[1], out status))
                                throw new FormatException("Invalid HTTP status line.");
                            foreach (string line in lines.Skip(1))
                            {
                                int colon = line.IndexOf(':');
                                if (colon < 1) throw new FormatException("Invalid HTTP header.");
                                string name = line.Substring(0, colon).Trim();
                                string value = line.Substring(colon + 1).Trim();
                                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                                {
                                    int parsed;
                                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed < 0 || parsed > MaxResponseBytes || (length >= 0 && length != parsed))
                                        throw new FormatException("Invalid response length.");
                                    length = parsed;
                                }
                                if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                                    chunked = value.Split(',').Any(part => part.Trim().Equals("chunked", StringComparison.OrdinalIgnoreCase));
                            }
                            if (chunked && length >= 0) throw new FormatException("Ambiguous response framing.");
                        }
                        else if (used > 65536 || read == 0) throw new FormatException("Incomplete HTTP headers.");
                    }
                    if (headerEnd >= 0)
                    {
                        int bodyStart = headerEnd + 4;
                        int available = used - bodyStart;
                        if (chunked)
                        {
                            byte[] decoded;
                            if (TryDecodeChunked(bytes, bodyStart, used, out decoded)) return new Response { Status = status, Body = decoded };
                        }
                        else if (length >= 0 && available >= length)
                        {
                            var body = new byte[length]; Buffer.BlockCopy(bytes, bodyStart, body, 0, length);
                            return new Response { Status = status, Body = body };
                        }
                        else if (read == 0 && length < 0)
                        {
                            var body = new byte[available]; Buffer.BlockCopy(bytes, bodyStart, body, 0, available);
                            return new Response { Status = status, Body = body };
                        }
                    }
                    if (read == 0) throw new FormatException("Incomplete HTTP response.");
                }
                throw new FormatException("HTTP response exceeded the size limit.");
            }
        }

        private static bool TryDecodeChunked(byte[] bytes, int position, int end, out byte[] body)
        {
            body = null;
            using (var decoded = new MemoryStream())
            {
                while (true)
                {
                    int line = Find(bytes, position, end, new byte[] { 13, 10 });
                    if (line < 0) return false;
                    string sizeText = Encoding.ASCII.GetString(bytes, position, line - position).Split(';')[0].Trim();
                    int size;
                    if (!int.TryParse(sizeText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out size)
                        || size < 0 || size > MaxResponseBytes || decoded.Length + size > MaxResponseBytes)
                        throw new FormatException("Invalid HTTP chunk length.");
                    position = line + 2;
                    if (size == 0)
                    {
                        // The last chunk is followed by zero or more trailer headers and a blank line.
                        while (true)
                        {
                            int trailer = Find(bytes, position, end, new byte[] { 13, 10 });
                            if (trailer < 0) return false;
                            if (trailer == position) { body = decoded.ToArray(); return true; }
                            position = trailer + 2;
                        }
                    }
                    if (end - position < size + 2) return false;
                    decoded.Write(bytes, position, size); position += size;
                    if (bytes[position] != 13 || bytes[position + 1] != 10) throw new FormatException("Invalid HTTP chunk terminator.");
                    position += 2;
                }
            }
        }

        private static int Find(byte[] data, int start, int end, byte[] pattern)
        {
            for (int i = start; i <= end - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return i;
            }
            return -1;
        }
    }
}
