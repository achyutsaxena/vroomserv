namespace Vroomserv.Server.Web;

public record ErrorBody(string Message, string? Code = null);

/// <summary>An error with a plain sentence for the user.</summary>
public class ApiException(int status, string message, string? code = null, object? body = null) : Exception(message)
{
    public int Status { get; } = status;
    public object Body { get; } = body ?? new ErrorBody(message, code);

    public static ApiException BadRequest(string message) => new(400, message);
    public static ApiException NotFound(string message) => new(404, message);
    public static ApiException Forbidden(string message, string? code = null) => new(403, message, code);
    public static ApiException Conflict(string message, string? code = null) => new(409, message, code);
    public static ApiException HelperOff() => new(503, "Vroom Helper is not connected.", "helperOff");
}

public class ErrorMiddleware(RequestDelegate next, ILogger<ErrorMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ApiException e) when (!context.Response.HasStarted)
        {
            await Write(context, e.Status, e.Body);
        }
        catch (BadHttpRequestException e) when (!context.Response.HasStarted)
        {
            await Write(context, e.StatusCode, new ErrorBody("The request was not understood."));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser went away.
        }
        catch (Exception e) when (!context.Response.HasStarted)
        {
            log.LogError(e, "Request {Method} {Path} failed", context.Request.Method, context.Request.Path);
            await Write(context, 500, new ErrorBody("Something went wrong on the server."));
        }
    }

    private static Task Write(HttpContext context, int status, object body)
    {
        context.Response.Clear();
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(body, body.GetType());
    }
}

/// <summary>Refuses changing requests (and hub connections) that another web site started.</summary>
public class OriginMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var changes = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) ||
            HttpMethods.IsOptions(request.Method)) || request.Path.StartsWithSegments("/hubs");
        var origin = request.Headers.Origin.ToString();
        if (changes && origin.Length > 0 &&
            !(Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
              string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = 403;
            return context.Response.WriteAsJsonAsync(new ErrorBody("This request came from another site."));
        }
        return next(context);
    }
}
