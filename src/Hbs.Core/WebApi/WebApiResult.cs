using System.Collections.Generic;

namespace Hbs.Core.WebApi
{
    /// <summary>One WebAPI response: status, body, elapsed ms, parsed JSON when applicable.</summary>
    public class WebApiResult
    {
        public int Status { get; set; }

        public string Body { get; set; }

        public double ElapsedMs { get; set; }

        public string Error { get; set; }

        public Dictionary<string, object> Json { get; set; }

        public bool Ok
        {
            get { return Status >= 200 && Status < 300; }
        }

        /// <summary>Rate limit (10/min/IP) — steady state under stress, counted separately.</summary>
        public bool RateLimited
        {
            get { return Status == 429; }
        }

        public string JsonString(string key, string fallback = null)
        {
            return Json == null ? fallback : MiniJson.GetString(Json, key, fallback);
        }

        public long JsonLong(string key, long fallback = 0)
        {
            return Json == null ? fallback : MiniJson.GetLong(Json, key, fallback);
        }

        public override string ToString()
        {
            if (Error != null)
            {
                return "ERROR: " + Error;
            }
            return (int)Status + " in " + ElapsedMs.ToString("0") + " ms: " + (Body == null ? "" : Body.Length > 400 ? Body.Substring(0, 400) + "…" : Body);
        }
    }
}
