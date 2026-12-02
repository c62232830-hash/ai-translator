using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Translation.Smoke;

public sealed record RecordedRequest(string Method, string Path, string Query, Dictionary<string, string> Headers, string Body);

public sealed record FakeResponse(int Status, string Body, TimeSpan Delay = default);

/// <summary>Minimal HttpListener-based server returning responses produced by a handler, recording every request.</summary>
public sealed class FakeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<RecordedRequest, int, FakeResponse> _handler;
    private readonly CancellationTokenSource _cts = new();
    private int _count;

    public FakeServer(Func<RecordedRequest, int, FakeResponse> handler)
    {
        _handler = handler;
        Port = GetFreePort();
        BaseUrl = $"http://localhost:{Port}";
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    public int Port { get; }
    public string BaseUrl { get; }
    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();
    public int Count => Volatile.Read(ref _count);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        string body;
        using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            body = await reader.ReadToEndAsync();
        var headers = ctx.Request.Headers.AllKeys.Where(k => k is not null)
            .ToDictionary(k => k!, k => ctx.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase);
        var recorded = new RecordedRequest(ctx.Request.HttpMethod, ctx.Request.Url!.AbsolutePath, ctx.Request.Url!.Query, headers, body);
        Requests.Enqueue(recorded);
        var n = Interlocked.Increment(ref _count);

        var response = _handler(recorded, n);
        try
        {
            if (response.Delay > TimeSpan.Zero)
                await Task.Delay(response.Delay, _cts.Token);
            var bytes = Encoding.UTF8.GetBytes(response.Body);
            ctx.Response.StatusCode = response.Status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch
        {
            // Client went away (timeout tests) or server disposed.
        }
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
