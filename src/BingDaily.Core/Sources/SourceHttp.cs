namespace BingDaily.Core.Sources;

public static class SourceHttp
{
    /// <summary>
    /// The client to use for all sources. It must not keep cookies: Bing stores the market of one request in a cookie
    /// and then answers the global feed with that market's pictures.
    /// </summary>
    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        UseCookies = false,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        MaxConnectionsPerServer = 8,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };
}
