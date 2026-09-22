namespace Hbs.Core.WebApi
{
    public class WebApiOptions
    {
        public string BaseUrl { get; set; }

        public int TimeoutMs { get; set; }

        public static WebApiOptions CreateDefault(string baseUrl)
        {
            return new WebApiOptions
            {
                BaseUrl = baseUrl == null ? "http://127.0.0.1:8088" : baseUrl.TrimEnd('/'),
                TimeoutMs = 10000
            };
        }
    }
}
