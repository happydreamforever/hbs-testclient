using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Hbs.Core.WebApi;

namespace Hbs.Core.Stress
{
    public enum WebStressEndpoint
    {
        Login,
        /// <summary>Creates a real account per request. Opt-in by choosing this endpoint.</summary>
        Register,
        Players,
        Player,
        Alliances
    }

    public class WebStressOptions
    {
        public string BaseUrl { get; set; }

        public int Requests { get; set; }

        public int Workers { get; set; }

        public WebStressEndpoint Endpoint { get; set; }

        public int TimeoutMs { get; set; }

        /// <summary>Existing account for Login mode; every request 401s (still exercising auth + limiter) when empty.</summary>
        public string ExistingUsername { get; set; }

        public string ExistingPassword { get; set; }

        public string UsernamePrefix { get; set; }

        public string Password { get; set; }

        /// <summary>Send at ~9 requests/min to stay under the 10/min/IP limiter instead of hammering it.</summary>
        public bool PaceUnderRateLimit { get; set; }

        public string CsvPath { get; set; }

        public static WebStressOptions CreateDefault(string baseUrl)
        {
            return new WebStressOptions
            {
                BaseUrl = baseUrl,
                Requests = 50,
                Workers = 8,
                Endpoint = WebStressEndpoint.Login,
                TimeoutMs = 10000,
                UsernamePrefix = "stress",
                Password = "stresspass1",
                CsvPath = null
            };
        }
    }

    /// <summary>
    /// WebAPI stress. On net48 HttpWebRequest limits each service point to 2
    /// connections, which would falsify latency — ConnectionLimit is raised to the
    /// worker count first. 429 is steady state once the 10/min/IP limiter trips and
    /// is counted separately from failures.
    /// </summary>
    public static class WebStress
    {
        public static async Task<StressSummary> RunAsync(WebStressOptions o, Action<string> log, CancellationToken ct)
        {
            if (log == null)
            {
                log = delegate { };
            }
            if (o.Workers <= 0)
            {
                o.Workers = 8;
            }
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, o.Workers);
            Uri baseUri = new Uri(o.BaseUrl);
            ServicePoint point = ServicePointManager.FindServicePoint(baseUri);
            point.ConnectionLimit = Math.Max(o.Workers, 8);
            log("web stress: " + o.Requests + " requests x " + o.Workers + " workers -> " + o.BaseUrl + " endpoint=" + o.Endpoint
                + (o.PaceUnderRateLimit ? " [paced under 10/min/IP]" : "")
                + (o.Endpoint == WebStressEndpoint.Register ? " [WARN: each request creates a real account]" : ""));
            WebApiClient client = new WebApiClient(WebApiOptions.CreateDefault(o.BaseUrl));
            StressSummary summary = new StressSummary();
            SemaphoreSlim gate = new SemaphoreSlim(o.Workers);
            List<Task> tasks = new List<Task>(o.Requests);
            Stopwatch clock = Stopwatch.StartNew();
            long requestIndex = -1;
            for (int i = 0; i < o.Requests; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                int index = i;
                tasks.Add(Task.Run(async delegate
                {
                    long myIndex = Interlocked.Increment(ref requestIndex) - 1;
                    if (o.PaceUnderRateLimit)
                    {
                        // 10/min/IP window: keep each request ~6.4s apart to stay under.
                        await Task.Delay((int)(myIndex * 6400 % int.MaxValue)).ContinueWith(delegate { });
                        if (ct.IsCancellationRequested)
                        {
                            return;
                        }
                    }
                    await gate.WaitAsync(ct).ContinueWith(delegate { });
                    try
                    {
                        await RunOne(index, o, client, summary, ct);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }
            try
            {
                await Task.WhenAll(tasks.ToArray());
            }
            catch (Exception)
            {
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
            log("web stress done:\n" + summary);
            return summary;
        }

        private static async Task RunOne(int index, WebStressOptions o, WebApiClient client, StressSummary summary, CancellationToken ct)
        {
            StressCounters counters = summary.Counters;
            Interlocked.Increment(ref counters.Attempted);
            SessionRecord record = new SessionRecord();
            record.Index = index;
            record.Kind = "web:" + o.Endpoint;
            WebApiResult result;
            string username;
            switch (o.Endpoint)
            {
                case WebStressEndpoint.Register:
                    username = UniqueName(o, index);
                    result = await client.RegisterAsync(username, o.Password);
                    break;
                case WebStressEndpoint.Login:
                    username = string.IsNullOrEmpty(o.ExistingUsername) ? UniqueName(o, index) : o.ExistingUsername;
                    result = await client.LoginAsync(username, string.IsNullOrEmpty(o.ExistingUsername) ? o.Password : o.ExistingPassword);
                    break;
                case WebStressEndpoint.Players:
                    result = await client.PlayersAsync(1, 50);
                    break;
                case WebStressEndpoint.Player:
                    result = await client.PlayerAsync(1);
                    break;
                default:
                    result = await client.AlliancesAsync(1, 50);
                    break;
            }
            record.RequestMs = result.ElapsedMs;
            record.TotalMs = result.ElapsedMs;
            record.Status = result.Status;
            record.Detail = result.Error ?? (result.Body != null && result.Body.Length > 120 ? result.Body.Substring(0, 120) : result.Body);
            counters.AddLatency(result.ElapsedMs);
            counters.AddStatus(result.Status);
            Interlocked.Add(ref counters.BytesIn, result.Body == null ? 0 : result.Body.Length);
            if (result.Error != null)
            {
                record.Outcome = "TransportError";
                Interlocked.Increment(ref counters.TransportFailed);
                Interlocked.Increment(ref counters.Failed);
            }
            else if (result.RateLimited)
            {
                record.Outcome = "RateLimited";
                Interlocked.Increment(ref counters.RateLimited);
                Interlocked.Increment(ref counters.Failed);
            }
            else if (result.Ok)
            {
                record.Outcome = "Ok";
                Interlocked.Increment(ref counters.Succeeded);
            }
            else
            {
                record.Outcome = "Http" + result.Status;
                Interlocked.Increment(ref counters.Failed);
            }
            lock (summary.Records)
            {
                summary.Records.Add(record);
            }
        }

        private static string UniqueName(WebStressOptions o, int index)
        {
            // Usernames must match ^[A-Za-z0-9_.-]{3,32}$ server-side.
            string name = o.UsernamePrefix + "-" + DateTime.UtcNow.ToString("HHmmss") + "-" + index.ToString("x");
            return name.Length > 32 ? name.Substring(0, 32) : name;
        }
    }
}
