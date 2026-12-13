using System.Net;
using Microsoft.AspNetCore.Http.Features;

namespace verpixeld.Orchestrator;

/// <summary>Passes a request on to a wall and its answer back, streams included.</summary>
public sealed class WallForwarder(WallProcesses processes)
{
    private static readonly HttpMessageInvoker Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    });

    // Connection headers belong to one hop; the length of a chunked answer is not known here. The secret is
    // between us and the wall, nobody outside may bring one.
    private static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer", "Host", WallProcess.SecretHeader };

    /// <param name="wall">Null when there is no such wall.</param>
    /// <param name="target">Path and query as the wall should see them.</param>
    public async Task SendAsync(HttpContext context, Wall? wall, string target)
    {
        var cancel = context.RequestAborted;
        var port = wall == null ? null : processes.PortOf(wall.Id);
        if (port == null)
        {
            context.Response.StatusCode = wall == null ? 404 : 503;
            await context.Response.WriteAsJsonAsync(new { success = false, error = wall == null ? "No such wall." : "This wall is starting." }, cancel);
            return;
        }

        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), $"http://127.0.0.1:{port}{target}");
        if (context.Request.ContentLength != 0 && context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            request.Content = new StreamContent(context.Request.Body);
        foreach (var (key, value) in context.Request.Headers)
            if (!HopHeaders.Contains(key) && !request.Headers.TryAddWithoutValidation(key, value.ToArray()))
                request.Content?.Headers.TryAddWithoutValidation(key, value.ToArray());

        try
        {
            using var answer = await Client.SendAsync(request, cancel);
            context.Response.StatusCode = (int)answer.StatusCode;
            foreach (var (key, value) in answer.Headers.Concat(answer.Content.Headers))
                if (!HopHeaders.Contains(key))
                    context.Response.Headers[key] = value.ToArray();

            // Streams (preview, events) have to arrive piece by piece.
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await using var body = await answer.Content.ReadAsStreamAsync(cancel);
            var buffer = new byte[32 * 1024];
            int n;
            while ((n = await body.ReadAsync(buffer, cancel)) > 0)
            {
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, n), cancel);
                await context.Response.Body.FlushAsync(cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // the browser closed the connection
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            if (context.Response.HasStarted) context.Abort();
            else
            {
                context.Response.Clear();
                context.Response.StatusCode = 502;
                await context.Response.WriteAsJsonAsync(new { success = false, error = "This wall does not answer." }, CancellationToken.None);
            }
        }
    }
}
