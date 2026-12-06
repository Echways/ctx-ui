using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using CtxUi.Gateway;

namespace CtxUi.Server;

internal static class Telemetry
{
    internal static void AddCtxUiTelemetry(this WebApplicationBuilder builder)
    {
        var metricsEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"];
        if (string.IsNullOrWhiteSpace(metricsEndpoint) &&
            string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            return;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("ctx-ui"))
            .WithMetrics(metrics => metrics
                .AddMeter(GatewayMetrics.MeterName, "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel",
                    "Microsoft.AspNetCore.RateLimiting", "System.Runtime")
                .AddView("ctxui.gateway.request.duration", new ExplicitBucketHistogramConfiguration
                {
                    Boundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60]
                })
                .AddView("ctxui.gateway.request.body.size", BodySizeBuckets())
                .AddView("ctxui.gateway.response.body.size", BodySizeBuckets())
                .AddOtlpExporter(options =>
                {
                    if (!string.IsNullOrWhiteSpace(metricsEndpoint))
                        options.Endpoint = new Uri(metricsEndpoint, UriKind.Absolute);
                }));
    }

    private static ExplicitBucketHistogramConfiguration BodySizeBuckets() => new()
    {
        Boundaries = [0, 256, 1_024, 4_096, 16_384, 65_536, 262_144, 1_048_576, 4_194_304, 16_777_216]
    };
}
