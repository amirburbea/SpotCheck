using System.Net;
using Microsoft.Extensions.Primitives;

namespace SpotCheck.Brain;

/// <summary>
/// Debug-only reverse proxy forwarding non-API/non-WebSocket requests to the local Angular dev server
/// (http://localhost:47832) so the Brain hosts a single unified origin for WebSocket, REST API, and WebUI.
/// Falls back cleanly to static wwwroot files if ng serve is not running.
/// </summary>
public sealed class AngularDevProxyMiddleware(
    RequestDelegate next,
    IHttpClientFactory httpClientFactory)
{
    public const string HttpClientName = "AngularDevProxy";
    private const string DevServerOrigin = "http://localhost:47832";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.WebSockets.IsWebSocketRequest ||
            !HttpMethods.IsGet(context.Request.Method) ||
            context.Request.Path.StartsWithSegments("/ws") ||
            context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/health"))
        {
            await next(context).ConfigureAwait(false);
            return;
        }
        string path = context.Request.Path.Value ?? "/";
        try
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            using HttpRequestMessage req = new(HttpMethod.Get, $"{DevServerOrigin}{path}{context.Request.QueryString}");
            foreach ((string key, StringValues values) in context.Request.Headers)
            {
                if (!string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase))
                {
                    req.Headers.TryAddWithoutValidation(key, (IEnumerable<string?>)values);
                }
            }
            using HttpResponseMessage resp = await client.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                context.RequestAborted).ConfigureAwait(false);
            if (resp.StatusCode != HttpStatusCode.NotFound)
            {
                context.Response.StatusCode = (int)resp.StatusCode;
                foreach ((string key, IEnumerable<string> values) in resp.Headers.Concat(resp.Content.Headers))
                {
                    if (!string.Equals(key, "transfer-encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.Headers[key] = new StringValues([.. values]);
                    }
                }
                await resp.Content.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }
        catch (HttpRequestException)
        {
            // Fall back to static wwwroot files if ng serve is not running.
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await next(context).ConfigureAwait(false);
    }
}
