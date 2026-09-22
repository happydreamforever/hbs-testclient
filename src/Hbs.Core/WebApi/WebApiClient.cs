using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace Hbs.Core.WebApi
{
    /// <summary>
    /// Thin HttpWebRequest client for the server's WebAPI (HTTP, JSON, no NuGet).
    /// Error statuses (400/401/404/409/429/500) are returned as results with their
    /// JSON bodies, never as exceptions.
    /// </summary>
    public sealed class WebApiClient
    {
        private readonly WebApiOptions _options;

        public WebApiClient(WebApiOptions options)
        {
            _options = options ?? WebApiOptions.CreateDefault(null);
        }

        public string BaseUrl
        {
            get { return _options.BaseUrl; }
        }

        /// <summary>Registers a player: POST /api/register {"username","password"}.</summary>
        public Task<WebApiResult> RegisterAsync(string username, string password)
        {
            return PostJsonAsync("/api/register", BodyFor(username, password));
        }

        /// <summary>Logs in: POST /api/login {"username","password"}.</summary>
        public Task<WebApiResult> LoginAsync(string username, string password)
        {
            return PostJsonAsync("/api/login", BodyFor(username, password));
        }

        /// <summary>GET /api/players?page=&amp;pageSize= (server clamps 1..200).</summary>
        public Task<WebApiResult> PlayersAsync(int page, int pageSize)
        {
            return GetAsync("/api/players?page=" + page + "&pageSize=" + pageSize);
        }

        /// <summary>GET /api/player/&lt;id&gt;.</summary>
        public Task<WebApiResult> PlayerAsync(long playerId)
        {
            return GetAsync("/api/player/" + playerId);
        }

        /// <summary>GET /api/alliances.</summary>
        public Task<WebApiResult> AlliancesAsync(int page, int pageSize)
        {
            return GetAsync("/api/alliances?page=" + page + "&pageSize=" + pageSize);
        }

        public Task<WebApiResult> PostJsonAsync(string path, string jsonBody)
        {
            return SendAsync("POST", path, jsonBody);
        }

        public Task<WebApiResult> GetAsync(string path)
        {
            return SendAsync("GET", path, null);
        }

        public WebApiResult Login(string username, string password)
        {
            return LoginAsync(username, password).GetAwaiter().GetResult();
        }

        public WebApiResult Register(string username, string password)
        {
            return RegisterAsync(username, password).GetAwaiter().GetResult();
        }

        private static string BodyFor(string username, string password)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["username"] = username == null ? "" : username;
            body["password"] = password == null ? "" : password;
            return MiniJson.Serialize(body);
        }

        private async Task<WebApiResult> SendAsync(string method, string path, string jsonBody)
        {
            WebApiResult result = new WebApiResult();
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                Uri uri = new Uri(_options.BaseUrl + path);
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = method;
                request.Timeout = _options.TimeoutMs;
                request.ReadWriteTimeout = _options.TimeoutMs;
                request.ContentType = "application/json";
                request.Accept = "application/json";
                request.AllowAutoRedirect = false;
                if (jsonBody != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                    request.ContentLength = bytes.Length;
                    using (Stream stream = request.GetRequestStream())
                    {
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
                else
                {
                    request.ContentLength = 0;
                }
                using (HttpWebResponse response = (HttpWebResponse)await request.GetResponseAsync())
                {
                    result.Status = (int)response.StatusCode;
                    result.Body = await ReadBodyAsync(response);
                }
            }
            catch (WebException we)
            {
                HttpWebResponse errorResponse = we.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    using (errorResponse)
                    {
                        result.Status = (int)errorResponse.StatusCode;
                        result.Body = await ReadBodyAsync(errorResponse);
                    }
                }
                else
                {
                    result.Error = we.Status + ": " + we.Message;
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + ": " + ex.Message;
            }
            result.ElapsedMs = clock.ElapsedMilliseconds;
            if (result.Error == null && !string.IsNullOrEmpty(result.Body))
            {
                try
                {
                    object parsed = MiniJson.Parse(result.Body);
                    result.Json = parsed as Dictionary<string, object>;
                }
                catch (FormatException)
                {
                    // non-JSON body (HTML fallback page) — leave Json null
                }
            }
            return result;
        }

        private static async Task<string> ReadBodyAsync(HttpWebResponse response)
        {
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                return await reader.ReadToEndAsync();
            }
        }
    }
}
