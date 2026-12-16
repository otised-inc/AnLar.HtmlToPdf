using System.Diagnostics;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>
    /// Writes one line per PDF request naming the calling system, so migration progress can be
    /// followed. Request content is never logged: documents can contain personal data.
    /// </summary>
    public sealed class RequestLoggingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<RequestLoggingMiddleware> _logger;

        public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            // Captured now because the exception path can clear the endpoint.
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            if (route == null)
            {
                await _next(context);
                return;
            }

            var started = Stopwatch.GetTimestamp();
            bool completed = false;
            try
            {
                await _next(context);
                completed = true;
            }
            finally
            {
                _logger.LogInformation(
                    "PDF request {Route} client={Client} status={Status} durationMs={DurationMs} requestBytes={RequestBytes} responseBytes={ResponseBytes}",
                    route,
                    context.User.Identity?.Name ?? "anonymous",
                    completed ? context.Response.StatusCode : "failed",
                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    context.Request.ContentLength,
                    context.Response.ContentLength);
            }
        }
    }
}
