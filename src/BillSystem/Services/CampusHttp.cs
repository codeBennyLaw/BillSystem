using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using BillSystem.Models;

namespace BillSystem.Services;

/// <summary>
/// 统一 HTTP 客户端工厂与共享 JSON 反序列化配置。
/// 校园网接口直连禁用系统代理并使用连接池生命周期限制；外网请求（GitHub 更新检查）则跟随系统代理。
/// </summary>
internal static class CampusHttp
{
    private const string CampusReferer = "http://202.192.240.231/recharge.html";
    private const string BrowserUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>校园网电费/充值接口客户端：直连不走代理，复用连接池并定期轮换以防陈旧连接。</summary>
    public static HttpClient CreateCampusClient(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(3),
        };

        var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUa);
        http.DefaultRequestHeaders.Referrer = new Uri(CampusReferer);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return http;
    }

    /// <summary>公网请求客户端（GitHub Release 检查与安装包下载）：跟随系统代理设置。</summary>
    public static HttpClient CreateExternalClient(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseProxy = true,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };

        var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"BillSystem/{AppVersion.Current}");
        return http;
    }
}