namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Reflection;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public class TelemetryDeepTests
{
    [TestMethod]
    public async Task ParallelDispatches_KeepRequestTelemetrySeparate()
    {
        string sourceName = "parallel-test-" + Guid.NewGuid().ToString("N");
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        var measurements = new System.Collections.Concurrent.ConcurrentBag<(string Name, long Value)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            measurements.Add((instrument.Name, value)));
        meterListener.Start();

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new System.Collections.Concurrent.ConcurrentDictionary<string, (RequestTelemetry? Before, RequestTelemetry? After)>();
        int enteredCount = 0;
        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        settings.PreRequestHandler = async request =>
        {
            var before = RequestTelemetry.Current;
            if (Interlocked.Increment(ref enteredCount) == 2)
                entered.TrySetResult(true);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            observed[request.RequestId] = (before, RequestTelemetry.Current);
            return new S3ServerResponse { StatusCode = request.RawPath == "/" ? 200 : 418 };
        };
        var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var first = (S3Request)await server.ReceiveGetRequestAsync("/");
        var second = (S3Request)await server.ReceiveGetRequestAsync("/parallel-bucket");
        var firstTelemetry = first.Telemetry;
        var secondTelemetry = second.Telemetry;
        var firstTask = dispatcher.DispatchAsync(first);
        var secondTask = dispatcher.DispatchAsync(second);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(2);
        }
        finally
        {
            release.TrySetResult(true);
        }

        using var firstResponse = await firstTask;
        using var secondResponse = await secondTask;
        firstTelemetry.Should().NotBeNull().And.NotBeSameAs(secondTelemetry);
        observed[first.RequestId].Before.Should().BeSameAs(firstTelemetry);
        observed[first.RequestId].After.Should().BeSameAs(firstTelemetry);
        observed[second.RequestId].Before.Should().BeSameAs(secondTelemetry);
        observed[second.RequestId].After.Should().BeSameAs(secondTelemetry);
        var requests = activities.Where(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal)).ToArray();
        requests.Should().HaveCount(2);
        requests.Single(activity => Equals(activity.GetTagItem(S3ServerTelemetryNames.AttributeRequestId), first.RequestId))
            .GetTagItem(S3ServerTelemetryNames.AttributeHttpStatusCode).Should().Be(200);
        requests.Single(activity => Equals(activity.GetTagItem(S3ServerTelemetryNames.AttributeRequestId), second.RequestId))
            .GetTagItem(S3ServerTelemetryNames.AttributeHttpStatusCode).Should().Be(418);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(0);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.Requests).Sum(item => item.Value).Should().Be(2);
    }

    [TestMethod]
    public async Task DuplicateConcurrentDispatch_CompletesTelemetryOnce()
    {
        string sourceName = "duplicate-dispatch-" + Guid.NewGuid().ToString("N");
        var measurements = new System.Collections.Concurrent.ConcurrentBag<(string Name, long Value)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            measurements.Add((instrument.Name, value)));
        meterListener.Start();

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = async _ =>
            {
                entered.TrySetResult(true);
                await release.Task;
                return new S3ServerResponse { StatusCode = 204 };
            }
        };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        using var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var request = (S3Request)await server.ReceiveGetRequestAsync("/");

        Task<S3ServerResponse> firstDispatch = dispatcher.DispatchAsync(request);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(request));
        release.TrySetResult(true);

        using S3ServerResponse response = await firstDispatch;
        response.StatusCode.Should().Be(204);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(0);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.Requests).Sum(item => item.Value).Should().Be(1);
    }

    [TestMethod]
    public async Task DetachedWork_CannotReuseTelemetryAfterCompletion()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var childStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? detachedWork = null;
        TelemetryStage? lateStage = null;
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = _ =>
            {
                detachedWork = Task.Run(async () =>
                {
                    childStarted.TrySetResult(true);
                    await release.Task;
                    lateStage = RequestTelemetry.StartCurrentStage("detached-stage");
                });
                return Task.FromResult<S3ServerResponse?>(new S3ServerResponse { StatusCode = 200 });
            }
        };

        using var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var request = (S3Request)await server.ReceiveGetRequestAsync("/");
        using S3ServerResponse response = await dispatcher.DispatchAsync(request);
        await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        request.Telemetry.Should().BeNull();
        release.TrySetResult(true);
        await detachedWork!.WaitAsync(TimeSpan.FromSeconds(10));
        lateStage.Should().BeNull();
    }

    [TestMethod]
    public async Task AbandonedRequest_CompletesActiveTelemetry()
    {
        string sourceName = "abandoned-request-" + Guid.NewGuid().ToString("N");
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        var measurements = new System.Collections.Concurrent.ConcurrentBag<(string Name, long Value)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            measurements.Add((instrument.Name, value)));
        meterListener.Start();

        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        using var server = new SharpS3Server(settings);
        var request = (S3Request)await server.ReceiveGetRequestAsync("/");
        request.Dispose();

        measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(0);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.Requests).Sum(item => item.Value).Should().Be(1);
        activities.Single(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal))
            .GetTagItem(S3ServerTelemetryNames.AttributeHttpStatusCode).Should().Be(499);
    }

    [TestMethod]
    public async Task CancelledDispatch_RecordsClientCancellationOutcome()
    {
        string sourceName = "cancelled-dispatch-" + Guid.NewGuid().ToString("N");
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        var measurements = new System.Collections.Concurrent.ConcurrentBag<(string Name, long Value)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            measurements.Add((instrument.Name, value)));
        meterListener.Start();

        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = async _ =>
            {
                entered.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
                return null;
            }
        };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        using var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var request = (S3Request)await server.ReceiveGetRequestAsync("/");

        Task<S3ServerResponse> dispatch = dispatcher.DispatchAsync(request, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => dispatch);

        measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(0);
        activities.Single(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal))
            .GetTagItem(S3ServerTelemetryNames.AttributeHttpStatusCode).Should().Be(499);
    }

    [TestMethod]
    public async Task AllConfiguredHooks_RecordStageAndCallbackTelemetry()
    {
        string sourceName = "hook-stages-" + Guid.NewGuid().ToString("N");
        var stages = new System.Collections.Concurrent.ConcurrentBag<string>();
        var callbacks = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (instrument.Name != S3ServerTelemetryNames.CallbackInvocations) return;
            foreach (var tag in tags)
            {
                if (tag.Key == S3ServerTelemetryNames.AttributeCallback)
                    callbacks.Add(tag.Value?.ToString()!);
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            if (instrument.Name != S3ServerTelemetryNames.StageDuration) return;
            foreach (var tag in tags)
            {
                if (tag.Key == S3ServerTelemetryNames.AttributeStage)
                    stages.Add(tag.Value?.ToString()!);
            }
        });
        meterListener.Start();

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = _ => Task.FromResult<S3ServerResponse?>(null),
            AuthenticatedRequestHandler = _ => Task.FromResult<S3ServerResponse?>(null),
            PostRequestHandler = (_, _) => Task.CompletedTask
        };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        using var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var request = (S3Request)await server.ReceiveGetRequestAsync("/");
        using S3ServerResponse response = await dispatcher.DispatchAsync(request);

        response.StatusCode.Should().Be(200);
        stages.Should().Contain(S3ServerTelemetryNames.StagePreRequestHandler);
        stages.Should().Contain(S3ServerTelemetryNames.StageAuthenticatedRequestHandler);
        stages.Should().Contain(S3ServerTelemetryNames.StagePostRequestHandler);
        callbacks.Should().Contain(S3ServerTelemetryNames.StagePreRequestHandler);
        callbacks.Should().Contain(S3ServerTelemetryNames.StageAuthenticatedRequestHandler);
        callbacks.Should().Contain(S3ServerTelemetryNames.StagePostRequestHandler);
    }

    [TestMethod]
    public async Task DispatchWithoutTelemetry_DoesNotCompleteInheritedRequestTelemetry()
    {
        string sourceName = "nested-test-" + Guid.NewGuid().ToString("N");
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(listener);

        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.Telemetry.ActivitySourceName = sourceName;
        var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        RequestTelemetry? parentBefore = null;
        RequestTelemetry? parentAfter = null;
        RequestTelemetry? childTelemetry = null;
        int completedBeforeParent = -1;
        settings.PreRequestHandler = async request =>
        {
            if (request.RawPath != "/")
            {
                childTelemetry = RequestTelemetry.Current;
                return new S3ServerResponse { StatusCode = 418 };
            }

            parentBefore = RequestTelemetry.Current;
            var child = new S3Request("GET", "/nested-bucket", new Dictionary<string, string>(),
                new Dictionary<string, string[]>(), Stream.Null, settings);
            using var childResponse = await Task.Run(() => dispatcher.DispatchAsync(child));
            childResponse.StatusCode.Should().Be(418);
            parentAfter = RequestTelemetry.Current;
            completedBeforeParent = activities.Count(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal));
            return new S3ServerResponse { StatusCode = 202 };
        };

        var parent = (S3Request)await server.ReceiveGetRequestAsync("/");
        var expectedTelemetry = parent.Telemetry;
        using var response = await dispatcher.DispatchAsync(parent);
        response.StatusCode.Should().Be(202);
        expectedTelemetry.Should().NotBeNull();
        parentBefore.Should().BeSameAs(expectedTelemetry);
        parentAfter.Should().BeSameAs(expectedTelemetry);
        childTelemetry.Should().BeNull();
        completedBeforeParent.Should().Be(0);
        var requestActivity = activities.Single(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal));
        requestActivity.GetTagItem(S3ServerTelemetryNames.AttributeHttpStatusCode).Should().Be(202);
    }

    [TestMethod]
    public async Task ReceiveAndDispatch_CompleteTelemetryForSuccessAndFailures()
    {
        string sourceName = "telemetry-test-" + Guid.NewGuid().ToString("N");
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        var measurements = new System.Collections.Concurrent.ConcurrentBag<(string Name, long Value)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == sourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            measurements.Add((instrument.Name, value)));
        meterListener.Start();

        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.Telemetry.ActivitySourceName = sourceName;
        settings.Telemetry.MeterName = sourceName;
        var server = new SharpS3Server(settings);
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);

        using (var outer = new Activity("host").Start())
        {
            var request = await server.ReceiveGetRequestAsync("/");
            using var response = await dispatcher.DispatchAsync(request);
            response.StatusCode.Should().Be(200);
        }

        var missing = await server.ReceiveGetRequestAsync("/missing-bucket");
        await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(missing));

        var unsupported = await server.ReceivePutRequestAsync("/missing-bucket/object", Stream.Null,
            headers: new Dictionary<string, string[]> { ["x-amz-server-side-encryption"] = new[] { "AES256" } });
        await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(unsupported));

        var authSettings = new SharpS3Settings();
        authSettings.Telemetry.ActivitySourceName = sourceName;
        authSettings.Telemetry.MeterName = sourceName;
        var authServer = new SharpS3Server(authSettings);
        await Assert.ThrowsExactlyAsync<S3Exception>(() => authServer.ReceiveGetRequestAsync("/"));

        var requests = activities.Where(activity => activity.DisplayName.StartsWith("S3 ", StringComparison.Ordinal)).ToArray();
        requests.Should().HaveCount(4);
        requests.Select(activity => activity.GetTagItem("http.response.status_code")).Should().BeEquivalentTo(new object[] { 200, 404, 501, 403 });
        var success = requests.Single(activity => Equals(activity.GetTagItem("http.response.status_code"), 200));
        success.GetTagItem(S3ServerTelemetryNames.AttributeHandler).Should().Be(S3ServerTelemetryNames.HandlerCallback);
        activities.Should().Contain(activity => activity.DisplayName.StartsWith("callback ", StringComparison.Ordinal)
            && activity.ParentSpanId == success.SpanId);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.RequestsActive).Sum(item => item.Value).Should().Be(0);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.Requests).Sum(item => item.Value).Should().Be(4);
        measurements.Where(item => item.Name == S3ServerTelemetryNames.SignatureValidations).Sum(item => item.Value).Should().Be(1);
    }

    [TestMethod]
    public void RequestTelemetry_RecordPutCleanupFailure_WithAndWithoutActivity()
    {
        var settings = new SharpS3Settings();
        var telemetrySettings = new S3ServerTelemetrySettings
        {
            EnableTraces = true,
            EnableMetrics = true
        };

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == telemetrySettings.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using var telemetry = new S3ServerTelemetry(telemetrySettings, () => settings, () => true);

        // 1. With active activity
        var reqWithActivity = telemetry.BeginRequest();
        reqWithActivity.Should().NotBeNull();
        reqWithActivity!.RecordPutCleanupFailure(new InvalidOperationException("cleanup failed"));
        reqWithActivity.Complete(200);

        // 2. Without activity
        var reqNoActivity = new RequestTelemetry(telemetry, startActivity: false);
        reqNoActivity.RecordPutCleanupFailure(new InvalidOperationException("cleanup without activity"));
        reqNoActivity.Complete(200);

        // 3. Null exception is no-op
        reqNoActivity.RecordPutCleanupFailure(null);
    }

    [TestMethod]
    public void RequestTelemetry_StartActivityThrows_HandledGracefully()
    {
        var settings = new SharpS3Settings();
        string customSource = "ThrowingSource_" + Guid.NewGuid().ToString("N");
        var telemetrySettings = new S3ServerTelemetrySettings
        {
            ActivitySourceName = customSource,
            EnableTraces = true
        };

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == customSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => throw new InvalidOperationException("listener failed")
        };
        ActivitySource.AddActivityListener(listener);

        using var telemetry = new S3ServerTelemetry(telemetrySettings, () => settings, () => true);
        var req = telemetry.BeginRequest();
        req.Should().NotBeNull();
        req!.Complete(200);
    }

    [TestMethod]
    public void S3ServerTelemetry_ObservableGauges_And_Callbacks()
    {
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instr, l) =>
        {
            if (instr.Meter.Name == "S3Server" || instr.Meter.Name == "SharpS3")
            {
                l.EnableMeasurementEvents(instr);
            }
        };
        listener.SetMeasurementEventCallback<int>((instr, measurement, tags, state) => { });
        listener.SetMeasurementEventCallback<long>((instr, measurement, tags, state) => { });
        listener.Start();

        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);

        // Trigger recording of all observable instruments
        listener.RecordObservableInstruments();

        // Test with settings.OperationLimits == null
        settings.OperationLimits = null!;
        listener.RecordObservableInstruments();

        // Test with throwing settings callback
        using var telemetryThrows = new S3ServerTelemetry(
            new S3ServerTelemetrySettings(),
            () => throw new InvalidOperationException("boom"),
            () => throw new InvalidOperationException("boom")
        );
        listener.RecordObservableInstruments();

        // Test with null callbacks
        using var telemetryNull = new S3ServerTelemetry(
            new S3ServerTelemetrySettings(),
            null!,
            null!
        );
        listener.RecordObservableInstruments();

        _ = S3ServerTelemetry.LibraryVersion;
        _ = telemetry.Settings;
        _ = telemetry.Source;
        _ = telemetry.Meter;
        telemetry.RecordObjectSize("Put", -1);
    }

    [TestMethod]
    public void S3ServerTelemetry_ThrowingListeners_Hit_Catch_Blocks()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);

        using var throwingListener = new MeterListener();
        throwingListener.InstrumentPublished = (instr, l) =>
        {
            if (instr.Meter.Name == "S3Server" || instr.Meter.Name == "SharpS3")
            {
                l.EnableMeasurementEvents(instr);
            }
        };
        throwingListener.SetMeasurementEventCallback<double>((_, _, _, _) => throw new InvalidOperationException("listener boom"));
        throwingListener.SetMeasurementEventCallback<long>((_, _, _, _) => throw new InvalidOperationException("listener boom"));
        throwingListener.SetMeasurementEventCallback<int>((_, _, _, _) => throw new InvalidOperationException("listener boom"));
        throwingListener.Start();

        telemetry.RecordRequest("GetObject", "Success", "handler", "NoSuchKey", 0.1);
        telemetry.AddActive(1);
        telemetry.RecordStage("parse", "Success", 0.01);
        telemetry.RecordCallback("GetBucket", "Success", "NoSuchKey", 0.02);
        telemetry.RecordCallback("GetBucket", "Success", null!, 0.02);
        telemetry.RecordCallback(null!, null!, "", -0.5);
        telemetry.RecordSignature("V4", "Success", 0.005);
        telemetry.RecordError("NoSuchKey", "internal");
        telemetry.RecordObjectSize("PutObject", 1024);
        telemetry.RecordLifecycle("Started");
    }

    [TestMethod]
    public void RequestTelemetry_Describe_MarkError_And_Complete_Paths()
    {
        using var actListener = new ActivityListener
        {
            ShouldListenTo = s => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(actListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instr, l) => l.EnableMeasurementEvents(instr);
        meterListener.Start();

        var settings = new SharpS3Settings();
        using var serverTelemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings { IncludeBucketNames = true, IncludeObjectKeys = true }, () => settings, () => true);
        var reqTel = serverTelemetry.BeginRequest()!;
        reqTel.Should().NotBeNull();

        // 1. StartCallback
        using var cbStage = reqTel.StartCallback("GetBucket");
        cbStage.Should().NotBeNull();

        // 2. Describe with activity
        var req = new S3Request(
            "GET",
            "/bucket/key?uploadId=u123",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null
        );
        req.RequestType = S3RequestType.ObjectRead;
        req.Bucket = "my-bucket";
        req.Key = "my-key";
        req.UploadId = "u123";
        req.PartNumber = 1;
        req.SignatureVersion = S3SignatureVersion.Unknown;

        reqTel.Describe(req);
        reqTel.Describe(null!); // Null safety check

        // 3. MarkResponseError
        reqTel.MarkResponseError(ErrorCode.NotModified); // Should return early without recording
        reqTel.MarkResponseError(ErrorCode.NoSuchKey);

        // 4. MarkException
        var ex = new Exception("simulated error");
        reqTel.MarkException(ex, S3ServerTelemetryNames.StageInternal);

        // 5. Complete with 500 error
        reqTel.Complete(500);

        // 6. Complete idempotency (second complete is ignored)
        reqTel.Complete(500);

        // 7. SignatureVersionOf variations
        RequestTelemetry.SignatureVersionOf(null).Should().Be(S3ServerTelemetryNames.SignatureVersionNone);

        var rV4 = new S3Request("GET", "/", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        rV4.SignatureVersion = S3SignatureVersion.Version4;
        RequestTelemetry.SignatureVersionOf(rV4).Should().Be(S3ServerTelemetryNames.SignatureVersion4);

        var rUnknown = new S3Request("GET", "/", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        rUnknown.SignatureVersion = S3SignatureVersion.Unknown;
        RequestTelemetry.SignatureVersionOf(rUnknown).Should().Be(S3ServerTelemetryNames.SignatureVersionNone);

        var rUnk = new S3Request("GET", "/", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        rUnk.SignatureVersion = S3SignatureVersion.Unknown;
        RequestTelemetry.SignatureVersionOf(rUnk).Should().Be(S3ServerTelemetryNames.SignatureVersionNone);
    }

    [TestMethod]
    public void S3ServerTelemetry_Disposed_NullMeter_And_ElapsedSeconds_Branches()
    {
        // 1. ElapsedSeconds future and past timestamps
        long now = Stopwatch.GetTimestamp();
        S3ServerTelemetry.ElapsedSeconds(now + 100_000_000).Should().Be(0);
        S3ServerTelemetry.ElapsedSeconds(now - 1000).Should().BeGreaterThan(0);

        // 2. Disabled telemetry (all null instruments)
        var disabledSettings = new S3ServerTelemetrySettings { Enable = false };
        var serverSettings = new SharpS3Settings();
        var telemetry = new S3ServerTelemetry(disabledSettings, () => serverSettings, () => true);

        telemetry.Meter.Should().BeNull();
        telemetry.Source.Should().BeNull();

        // Null meter guard branches
        telemetry.RecordRequest("GetObject", "Success", "Handler", "NoSuchKey", 0.1);
        telemetry.RecordStage("stage", "Success", 0.01);
        telemetry.RecordCallback("cb", "Success", "err", 0.02);
        telemetry.RecordSignature("V4", "Success", 0.005);
        telemetry.RecordError("err", "stage");
        telemetry.RecordObjectSize("Put", 1024);
        telemetry.RecordLifecycle("Started");
        telemetry.AddActive(1).Should().BeFalse();

        // BeginRequest with disabled telemetry returns null
        telemetry.BeginRequest().Should().BeNull();

        // Dispose when instruments are null
        telemetry.Dispose();

        // Double dispose covers if (_Disposed) return;
        telemetry.Dispose();

        // BeginRequest when disposed covers if (_Disposed) return null;
        telemetry.BeginRequest().Should().BeNull();

        // 3. Traces-only telemetry
        using var actListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "TracesOnlySource",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(actListener);

        var tracesOnlySettings = new S3ServerTelemetrySettings
        {
            ActivitySourceName = "TracesOnlySource",
            EnableMetrics = false,
            EnableTraces = true
        };
        var tracesOnlyTelemetry = new S3ServerTelemetry(tracesOnlySettings, () => serverSettings, () => true);
        var reqFromTraces = tracesOnlyTelemetry.BeginRequest();
        reqFromTraces.Should().NotBeNull();
        reqFromTraces!.Complete(200);
        tracesOnlyTelemetry.Dispose();

        // 4. Metrics-only telemetry
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instr, l) =>
        {
            if (instr.Meter.Name == "MetricsOnlyMeter")
            {
                l.EnableMeasurementEvents(instr);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, _, _) => { });
        meterListener.SetMeasurementEventCallback<double>((_, _, _, _) => { });
        meterListener.Start();

        var metricsOnlySettings = new S3ServerTelemetrySettings
        {
            MeterName = "MetricsOnlyMeter",
            EnableMetrics = true,
            EnableTraces = false
        };
        var metricsOnlyTelemetry = new S3ServerTelemetry(metricsOnlySettings, () => serverSettings, () => true);
        var reqFromMetrics = metricsOnlyTelemetry.BeginRequest();
        reqFromMetrics.Should().NotBeNull();
        reqFromMetrics!.Complete(200);
        metricsOnlyTelemetry.Dispose();
    }

    [TestMethod]
    public void S3ServerTelemetry_ResolveLibraryVersion_AllBranches()
    {
        // Default assembly
        S3ServerTelemetry.ResolveLibraryVersion().Should().NotBeNullOrEmpty();
        S3ServerTelemetry.ResolveLibraryVersion(null).Should().NotBeNullOrEmpty();

        // Assembly with version fallback (infoVersion is null)
        var asmWithVersion = new MockVersionAssembly(null, new Version(3, 4, 5));
        S3ServerTelemetry.ResolveLibraryVersion(asmWithVersion).Should().Be("3.4.5");

        // Assembly with no version at all (infoVersion and version are null) -> returns "unknown"
        var asmUnknown = new MockVersionAssembly(null, null);
        S3ServerTelemetry.ResolveLibraryVersion(asmUnknown).Should().Be("unknown");

        // Assembly with informational version containing '+'
        var asmWithPlus = new MockVersionAssembly("1.2.3+build456", null);
        S3ServerTelemetry.ResolveLibraryVersion(asmWithPlus).Should().Be("1.2.3");

        // Assembly with informational version without '+'
        var asmWithoutPlus = new MockVersionAssembly("2.0.1", null);
        S3ServerTelemetry.ResolveLibraryVersion(asmWithoutPlus).Should().Be("2.0.1");

        // Assembly that throws on GetCustomAttributes -> returns "unknown"
        var asmThrowing = new ThrowingVersionAssembly();
        S3ServerTelemetry.ResolveLibraryVersion(asmThrowing).Should().Be("unknown");

        // Assembly where GetName() returns null -> returns "unknown" (covers line 450 null branch)
        var asmNullName = new MockVersionAssembly(null, null, nullAssemblyName: true);
        S3ServerTelemetry.ResolveLibraryVersion(asmNullName).Should().Be("unknown");
    }

    [TestMethod]
    public void S3ServerTelemetry_Constructor_NullSettings_UsesDefault()
    {
        using var telemetry = new S3ServerTelemetry(null!, () => new SharpS3Settings(), () => true);
        telemetry.Settings.Should().NotBeNull();
        telemetry.Settings.Enable.Should().BeTrue();
    }

    [TestMethod]
    public void RequestTelemetry_UncoveredBranches_And_CatchBlocks()
    {
        // 0. Lines 79-82: Constructor catch block when startActivity is true but telemetry.Source is null
        var tracesDisabledSettings = new S3ServerTelemetrySettings { EnableTraces = false, EnableMetrics = true };
        using var tracesDisabledTelemetry = new S3ServerTelemetry(tracesDisabledSettings, () => new SharpS3Settings(), () => true);
        var reqThrowingConstructor = new RequestTelemetry(tracesDisabledTelemetry, startActivity: true);
        reqThrowingConstructor.Activity.Should().BeNull();

        // 1. Lines 103-105 & 115-118: StartStage & StartCallback catch blocks
        var uninit = (RequestTelemetry)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RequestTelemetry));
        uninit.StartStage("test-stage").Should().BeNull();
        uninit.StartCallback("test-callback").Should().BeNull();

        // 2. Line 129: Describe early return when _Activity == null
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instr, l) =>
        {
            if (instr.Meter.Name == "RequestTelemetryBranchMeter") l.EnableMeasurementEvents(instr);
        };
        meterListener.Start();

        var metricsOnlySettings = new S3ServerTelemetrySettings
        {
            MeterName = "RequestTelemetryBranchMeter",
            EnableTraces = false,
            EnableMetrics = true
        };
        using var metricsOnlyTelemetry = new S3ServerTelemetry(metricsOnlySettings, () => new SharpS3Settings(), () => true);
        var reqWithoutActivity = metricsOnlyTelemetry.BeginRequest()!;
        reqWithoutActivity.Should().NotBeNull();
        reqWithoutActivity.Activity.Should().BeNull();
        reqWithoutActivity.Telemetry.Should().BeSameAs(metricsOnlyTelemetry);

        var s3Req = new S3Request("GET", "/test-bucket/test-key", null, null, Stream.Null);
        s3Req.RequestType = S3RequestType.ObjectRead;
        reqWithoutActivity.Describe(s3Req);
        reqWithoutActivity.Operation.Should().Be(S3RequestType.ObjectRead.ToString());

        // 3. Lines 150-152: Describe catch block (throws on _Telemetry.Settings because _Telemetry is null)
        var uninitForDescribe = (RequestTelemetry)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RequestTelemetry));
        typeof(RequestTelemetry).GetField("_Activity", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(uninitForDescribe, new Activity("test-describe-activity"));
        Action actDescribe = () => uninitForDescribe.Describe(s3Req);
        actDescribe.Should().NotThrow();

        // 4. Line 177: MarkException early return when e == null
        reqWithoutActivity.MarkException(null!, S3ServerTelemetryNames.StageParse);

        // 5. Line 184 & Lines 197-199: RecordObjectSize
        reqWithoutActivity.RecordObjectSize(4096);
        reqWithoutActivity.RecordObjectSize(-100);
        uninit.RecordObjectSize(1024); // Safe catch when _Telemetry is null (hits lines 197-199)

        // 6. Lines 234-235: Complete catch block
        var uninitForComplete = (RequestTelemetry)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RequestTelemetry));
        Action actComplete = () => uninitForComplete.Complete(500);
        actComplete.Should().NotThrow();

        // 7. StartCurrentCallback (detached and attached)
        RequestTelemetry.StartCurrentCallback("DetachedCallback").Should().BeNull();
        RequestTelemetry.Current = reqWithoutActivity;
        using (var cbStage = RequestTelemetry.StartCurrentCallback("AttachedCallback"))
        {
            cbStage.Should().NotBeNull();
        }
        RequestTelemetry.Current = null;

        // 8. Properties and client error Complete path
        reqWithoutActivity.Handler = S3ServerTelemetryNames.HandlerCallback;
        reqWithoutActivity.Handler.Should().Be(S3ServerTelemetryNames.HandlerCallback);
        reqWithoutActivity.SignatureOutcome = "valid";
        reqWithoutActivity.SignatureOutcome.Should().Be("valid");
        reqWithoutActivity.Complete(404);

        // 9. Server error Complete path without exception
        var req500 = metricsOnlyTelemetry.BeginRequest()!;
        req500.Complete(500);

        // 10. Completed telemetry refuses new stages, and a live stage remains idempotently disposable.
        reqWithoutActivity.StartStage("completed-stage").Should().BeNull();
        var doubleDisposeRequest = metricsOnlyTelemetry.BeginRequest()!;
        using (var doubleDisposeStage = doubleDisposeRequest.StartStage("double-dispose-stage"))
        {
            doubleDisposeStage.Should().NotBeNull();
            doubleDisposeStage!.Dispose();
            doubleDisposeStage.Dispose(); // second call
        }
        doubleDisposeRequest.Complete(200);

        // 11. RequestTelemetry MarkResponseError with unexpected exception and InternalError (hits line 179)
        var reqInternalErr = metricsOnlyTelemetry.BeginRequest()!;
        reqInternalErr.MarkException(new InvalidOperationException("unexpected error"), S3ServerTelemetryNames.StageParse);
        reqInternalErr.MarkResponseError(ErrorCode.InternalError);
        var errField = typeof(RequestTelemetry).GetField("_ErrorType", BindingFlags.NonPublic | BindingFlags.Instance)!;
        errField.GetValue(reqInternalErr).Should().Be("System.InvalidOperationException");
    }

    private sealed class MockVersionAssembly : Assembly
    {
        private readonly string? _infoVersion;
        private readonly Version? _version;
        private readonly bool _nullAssemblyName;

        public MockVersionAssembly(string? infoVersion, Version? version, bool nullAssemblyName = false)
        {
            _infoVersion = infoVersion;
            _version = version;
            _nullAssemblyName = nullAssemblyName;
        }

        public override object[] GetCustomAttributes(Type attributeType, bool inherit)
        {
            if (attributeType == typeof(AssemblyInformationalVersionAttribute) && _infoVersion != null)
            {
                return new Attribute[] { new AssemblyInformationalVersionAttribute(_infoVersion) };
            }
            return Array.Empty<Attribute>();
        }

        public override AssemblyName GetName()
        {
            if (_nullAssemblyName) return null!;
            return new AssemblyName("MockAssembly") { Version = _version };
        }
    }

    private sealed class ThrowingVersionAssembly : Assembly
    {
        public override object[] GetCustomAttributes(Type attributeType, bool inherit)
        {
            throw new InvalidOperationException("Failed to get attributes");
        }
    }

    [TestMethod]
    public async Task RequestTelemetry_Current_FlowsToPreAndPostHandlers()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("telemetry-bucket", null);
        RequestTelemetry? observedInPre = null;
        RequestTelemetry? observedInPost = null;

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = req =>
            {
                observedInPre = RequestTelemetry.Current;
                return Task.FromResult<S3ServerResponse?>(null);
            },
            PostRequestHandler = (req, resp) =>
            {
                observedInPost = RequestTelemetry.Current;
                return Task.CompletedTask;
            }
        };

        var dispatcher = new S3RequestDispatcher(memBackend, settings);
        var req = new S3Request("GET", "/telemetry-bucket", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, settings);

        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var rt = new RequestTelemetry(telemetry, startActivity: false);
        req.Telemetry = rt;

        using var response = await dispatcher.DispatchAsync(req);
        response.StatusCode.Should().Be(200);

        observedInPre.Should().BeSameAs(rt);
        observedInPost.Should().BeSameAs(rt);
    }

    [TestMethod]
    public async Task RequestTelemetry_Current_HandlesReceiveRequestFailureGracefully()
    {
        var server = new SharpS3Server(new SharpS3Settings
        {
            EnableSignatures = true
        });

        // Request with missing auth should fail validation
        Func<Task> act = async () => await server.ReceiveGetRequestAsync("/some-bucket");
        await act.Should().ThrowAsync<S3Exception>();

        // Ensure ambient context remains clean when caller has not set ambient telemetry
        RequestTelemetry.Current.Should().BeNull();
    }


    #region Relocated-Telemetry-Test

    [TestMethod]
    public void RequestTelemetry_FlowsAcrossAsyncContext()
    {
        var telemetry = (RequestTelemetry)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RequestTelemetry));

        RequestTelemetry.Current = telemetry;
        RequestTelemetry.Current.Should().NotBeNull();
        RequestTelemetry.Current.Should().BeSameAs(telemetry);

        Task.Run(() =>
        {
            RequestTelemetry.Current.Should().NotBeNull();
            RequestTelemetry.Current.Should().BeSameAs(telemetry);
        }).Wait();

        RequestTelemetry.Current = null;
        RequestTelemetry.Current.Should().BeNull();
    }

    #endregion
}

