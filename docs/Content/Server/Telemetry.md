# Telemetry & Observability

SharpS3 emits traces via `ActivitySource` and metrics via `Meter`. Both are named `S3Server` by default.
They are enabled by default, but a host must subscribe and export them. Configure
`SharpS3Settings.Telemetry` before constructing `SharpS3Server`; source and meter names can be changed
with `ActivitySourceName` and `MeterName`.

The request span covers parsing, authentication, and dispatch, including rejected requests. Dispatch
completes the span when a response is created, not when the host finishes streaming the response body.
Hosts must pass a successfully received request to `S3RequestDispatcher.DispatchAsync` to complete its
telemetry. A request cannot be dispatched concurrently; an overlapping dispatch or dispatch after
abandonment throws `InvalidOperationException`. Sequential dispatch reuse is supported for manually
constructed requests, but only the original receive lifecycle carries telemetry. Dispose the request
instead when a parsed request is abandoned before dispatch so its active count and span are completed.
Object keys are omitted from spans by default; enabling them can expose sensitive names.

Metrics include `s3server.requests`, `s3server.requests.active`, `s3server.request.duration`,
`s3server.stage.duration`, `s3server.signature.validations`, `s3server.signature.duration`, and
`s3server.errors`. Duration histograms use seconds. See `S3ServerTelemetryNames` for the complete
list and attributes.

Configured pre-request, authenticated-request, operation, and post-request hooks produce stage and
callback telemetry. Ambient request telemetry is restored after receive/dispatch scopes and completed
requests cannot be reused by detached work.

Dispose the `ISharpS3Server` when its host shuts down. This releases the owned `Meter` and
`ActivitySource`. For example, register it as a DI singleton so the container disposes it, or use a
`using` scope for explicitly managed instances.

## Console export in ASP.NET Core

Reference `OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Exporter.Console`, then register:

```csharp
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using SharpS3;

builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(settings.Telemetry.ActivitySourceName)
        .SetSampler(new AlwaysOnSampler())
        .AddConsoleExporter())
    .WithMetrics(metrics => metrics
        .AddMeter(settings.Telemetry.MeterName)
        .AddConsoleExporter());
```

Metrics are exported periodically. Other exporters can send telemetry to a collector or monitoring system.
This example samples every request, even when its parent is not sampled; choose an appropriate sampler
for production.
SharpS3's opt-in diagnostic messages are separate from tracing and metrics: configure
`SharpS3Settings.Logging` and provide `SharpS3Settings.Logger` to receive them.
