using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PageAgentPlugin.Services;

/// <summary>
/// 本地中继：page-agent 在页面里用 fetch 调模型接口，很多供应商（例如 opencode.ai）不开放 CORS，
/// 浏览器会直接拒绝请求并报 Network request failed。
/// 这里在 127.0.0.1 上起一个只服务本机的小代理，带上宽松的 CORS 头，把请求原样转发到 settings.ini 里的接口地址。
/// 只监听回环地址，不对外暴露；每次都重新读取 settings.ini，改配置后无需重启客户端。
/// </summary>
public sealed class LocalRelay : IDisposable
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly AgentSettingsStore _store;
    private readonly object _gate = new();

    /// <summary>
    /// 稳定的会话 ID：opencode 的 Go 网关要求 x-opencode-session，
    /// 用于路由优化与 prompt 缓存；浏览器 fetch 无法自带这个头，由中继补上。
    /// </summary>
    private readonly string _sessionId = Guid.NewGuid().ToString("n");

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _baseUrl = string.Empty;

    public LocalRelay(AgentSettingsStore store) => _store = store;

    /// <summary>中继根地址（形如 http://127.0.0.1:51234/），给前端当 OpenAI 兼容 baseURL 用。</summary>
    public string BaseUrl
    {
        get
        {
            EnsureStarted();
            return _baseUrl;
        }
    }

    private void EnsureStarted()
    {
        lock (_gate)
        {
            if (_listener is not null)
                return;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                int port = FreePort();
                foreach (string host in new[] { "127.0.0.1", "localhost" })
                {
                    var listener = new HttpListener();
                    listener.Prefixes.Add($"http://{host}:{port}/");
                    try
                    {
                        listener.Start();
                        _listener = listener;
                        _baseUrl = $"http://{host}:{port}/";
                        _cts = new CancellationTokenSource();
                        _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
                        return;
                    }
                    catch (HttpListenerException)
                    {
                        listener.Close();
                    }
                    catch (PlatformNotSupportedException)
                    {
                        listener.Close();
                    }
                }
            }
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (HttpListenerException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context), token);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var response = context.Response;
        WriteCors(context, response);

        if (context.Request.HttpMethod == "OPTIONS")
        {
            response.StatusCode = 204;
            response.Close();
            return;
        }

        try
        {
            string endpoint = (_store.Load().Endpoint ?? string.Empty).Trim().TrimEnd('/');
            if (endpoint.Length == 0)
            {
                await WriteErrorAsync(response, 400, "接口地址为空，请先在设置里填写");
                return;
            }

            string path = context.Request.Url?.PathAndQuery ?? "/";
            using var upstream = new HttpRequestMessage(HttpMethod.Post, endpoint + path);

            byte[] payload;
            using (var buffer = new MemoryStream())
            {
                await context.Request.InputStream.CopyToAsync(buffer);
                payload = buffer.ToArray();
            }

            var content = new ByteArrayContent(payload);
            foreach (string name in context.Request.Headers.AllKeys)
            {
                if (name is null || SkipHeader(name))
                    continue;

                string? value = context.Request.Headers[name];
                if (value is null)
                    continue;

                if (!content.Headers.TryAddWithoutValidation(name, value))
                    upstream.Headers.TryAddWithoutValidation(name, value);
            }
            upstream.Content = content;

            // Go 网关要求客户端自报身份与稳定会话 ID，浏览器侧受限于 forbidden headers 无法设置，统一在这里补
            upstream.Headers.TryAddWithoutValidation("User-Agent", "page-agent-cncnet/1.0");
            if (upstream.RequestUri is { Host: var host }
                && host.Contains("opencode.ai", StringComparison.OrdinalIgnoreCase))
            {
                upstream.Headers.TryAddWithoutValidation("x-opencode-session", _sessionId);
            }

            using var upstreamResponse = await Http.SendAsync(
                upstream, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);

            response.StatusCode = (int)upstreamResponse.StatusCode;
            string? contentType = upstreamResponse.Content.Headers.ContentType?.ToString();
            if (contentType is not null)
                response.ContentType = contentType;

            long? length = upstreamResponse.Content.Headers.ContentLength;
            if (length is long known)
                response.ContentLength64 = known;
            else
                response.SendChunked = true;

            await using var source = await upstreamResponse.Content.ReadAsStreamAsync();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await source.ReadAsync(chunk)) > 0)
            {
                await response.OutputStream.WriteAsync(chunk.AsMemory(0, read));
                await response.OutputStream.FlushAsync();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException)
        {
            await WriteErrorAsync(response, 502, "转发失败：" + ex.Message);
            return;
        }
        finally
        {
            response.Close();
        }
    }

    private static bool SkipHeader(string name) =>
        name.Equals("Host", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Origin", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Referer", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)
        || name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Expect", StringComparison.OrdinalIgnoreCase);

    private static void WriteCors(HttpListenerContext context, HttpListenerResponse response)
    {
        response.Headers["Access-Control-Allow-Origin"] = "*";
        response.Headers["Access-Control-Allow-Methods"] = "POST, GET, OPTIONS";
        // 回显预检声明的头，否则带自定义头的请求（会话 ID 等）会被浏览器拦下
        string? requested = context.Request.Headers["Access-Control-Request-Headers"];
        response.Headers["Access-Control-Allow-Headers"] = string.IsNullOrWhiteSpace(requested)
            ? "Authorization, Content-Type, X-Api-Key"
            : requested;
        response.Headers["Access-Control-Max-Age"] = "600";
    }

    private static async Task WriteErrorAsync(HttpListenerResponse response, int status, string message)
    {
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        byte[] body = Encoding.UTF8.GetBytes($"{{\"error\":{{\"message\":\"{message.Replace("\"", "'")}\"}}}}");
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _listener?.Close();
            _listener = null;
            _cts?.Dispose();
            _cts = null;
        }
    }
}
