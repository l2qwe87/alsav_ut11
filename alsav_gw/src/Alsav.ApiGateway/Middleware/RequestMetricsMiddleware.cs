using System.Diagnostics;
using System.Globalization;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Routing;

namespace Alsav.ApiGateway.Middleware;

public sealed class RequestMetricsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly GatewayMetrics _metrics;

    public RequestMetricsMiddleware(RequestDelegate next, GatewayMetrics metrics)
    {
        _next = next;
        _metrics = metrics;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            var tags = new Dictionary<string, object?>
            {
                ["http.request.method"] = context.Request.Method,
                ["http.response.status_code"] = context.Response.StatusCode.ToString(CultureInfo.InvariantCulture),
                ["http.route"] = GetRoute(context),
                ["client_id"] = ApiKeyValidationMiddleware.GetClientIdLabel(context),
                ["api_key_id"] = ApiKeyValidationMiddleware.GetApiKeyIdLabel(context)
            }.ToArray();

            _metrics.Requests.Add(1, tags);
            _metrics.RequestDuration.Record(stopwatch.Elapsed.TotalSeconds, tags);
        }
    }

    private static string GetRoute(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint endpoint
            ? endpoint.RoutePattern.RawText ?? endpoint.DisplayName ?? "unmatched"
            : "unmatched";
}
