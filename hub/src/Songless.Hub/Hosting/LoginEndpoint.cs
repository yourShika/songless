using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;

namespace Songless.Hub.Hosting;

/// <summary><c>/v1/login</c>, the same on both ports (PROTOCOL.md section 4a).</summary>
internal static class LoginEndpoint
{
    public const int MaxBody = 4 * 1024;

    /// <summary>GET: yes, a password may be sent here. Nothing else is said.</summary>
    public static Task AskedAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    public static async Task SignInAsync(HttpContext context, HubEngine engine, HubDoor door, string source)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = MaxBody;
        // The internet port has only heard from a proxy that ended TLS. Here the hub sees for itself.
        if (door == HubDoor.Home && !context.Request.IsHttps && context.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
        {
            await RefuseAsync(context, 403, new ErrorData { Code = ErrorCodes.InsecureAddress, Message = "a password only goes over https" }).ConfigureAwait(false);
            return;
        }
        LoginRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<LoginRequest>(context.Request.Body, HubProtocol.Json, context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await RefuseAsync(context, 400, new ErrorData { Code = ErrorCodes.BadRequest, Message = "the body isn't valid JSON" }).ConfigureAwait(false);
            return;
        }
        catch (BadHttpRequestException e)
        {
            context.Response.StatusCode = e.StatusCode; // 413, or 408 for one that came too slowly
            return;
        }
        LoginOutcome outcome;
        try
        {
            outcome = await engine.LoginAsync(request, door, source, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // hung up while waiting
        }
        if (outcome.Response is { } response) await WriteAsync(context, 200, response).ConfigureAwait(false);
        else await RefuseAsync(context, outcome.Status, outcome.Error!).ConfigureAwait(false);
    }

    private static Task RefuseAsync(HttpContext context, int status, ErrorData error)
    {
        if (error.RetryAfterMs is { } wait)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait / 1000.0)).ToString(CultureInfo.InvariantCulture);
        return WriteAsync(context, status, new HttpError { Error = error });
    }

    private static Task WriteAsync<T>(HttpContext context, int status, T body)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(body, HubProtocol.Json, context.RequestAborted);
    }
}
