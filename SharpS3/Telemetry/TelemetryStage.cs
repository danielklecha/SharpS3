namespace SharpS3
{
    using System;
#if NETCOREAPP || NET6_0_OR_GREATER
    using System.Diagnostics;
    using SharpS3.Exceptions;

    /// <summary>
    /// Times one request pipeline stage or application callback, owns its child span, and records the stage (and callback)
    /// metrics when disposed.  Call Fail from an exception filter so the failure is captured before the scope is disposed.
    /// Best-effort: never throws.  Not thread-safe; use from the flow that started it.
    /// </summary>
    internal sealed class TelemetryStage : IDisposable
    {
        #region Private-Members

        private readonly RequestTelemetry _Request;
        private readonly string _Stage;
        private readonly string? _Callback;
        private readonly long _StartTimestamp;
        private readonly Activity? _Activity = null;
        private Exception? _Exception = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        internal TelemetryStage(RequestTelemetry request, string stage, string spanName, string? callback)
        {
            _Request = request;
            _Stage = stage;
            _Callback = callback;
            _StartTimestamp = Stopwatch.GetTimestamp();

            ActivitySource? source = request.Telemetry.Source;
            if (source != null && request.Activity != null)
            {
                // A caller's ambient span may be a parent of the request, rather than a child of it.
                Activity? current = Activity.Current;
                while (current != null && current != request.Activity)
                    current = current.Parent;
                if (current != null)
                    _Activity = source.StartActivity(spanName, ActivityKind.Internal);
                else
                    _Activity = source.StartActivity(spanName, ActivityKind.Internal, request.Activity.Context);

                if (_Activity != null)
                {
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeStage, stage);
                    if (callback != null)
                    {
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeCallback, callback);
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeOperation, request.Operation);
                    }
                }
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Record a failure for the stage.  Always returns false so it can be used as an exception filter.
        /// </summary>
        /// <param name="stage">Stage scope, may be null.</param>
        /// <param name="e">Exception.</param>
        /// <returns>False.</returns>
        internal static bool Fail(TelemetryStage? stage, Exception? e)
        {
            try
            {
                if (stage != null && e != null && stage._Exception == null)
                {
                    stage._Exception = e;

                    stage._Request.MarkException(e, stage._Stage);
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        internal static void AddExceptionEvent(Activity? activity, Exception? e)
        {
            if (activity == null || e == null) return;

            try
            {
                ActivityTagsCollection tags = new ActivityTagsCollection();
                tags.Add("exception.type", e.GetType().FullName);
                tags.Add("exception.message", e.Message);
                tags.Add("exception.stacktrace", e.ToString());
                activity.AddEvent(new ActivityEvent("exception", default(DateTimeOffset), tags));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Stop the span and record the stage metrics.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed)
                return;
            _Disposed = true;

            try
            {
                double seconds = S3ServerTelemetry.ElapsedSeconds(_StartTimestamp);
                bool failed = _Exception != null;
                S3ServerTelemetry telemetry = _Request.Telemetry;

                lock (_Request.SynchronizationRoot)
                {
                    if (!_Request.IsCompleted)
                    {
                        telemetry.RecordStage(_Stage, failed ? S3ServerTelemetryNames.OutcomeError : S3ServerTelemetryNames.OutcomeSuccess, seconds);
                        if (_Stage == S3ServerTelemetryNames.StageSignatureValidation)
                            telemetry.RecordSignature(_Request.SignatureVersion,
                                _Request.SignatureOutcome ?? (failed ? S3ServerTelemetryNames.OutcomeError : S3ServerTelemetryNames.OutcomeValid),
                                seconds);

                        if (_Callback != null)
                        {
                            string? errorType = failed ? S3ServerTelemetry.ErrorTypeOf(_Exception!) : null;
                            string outcome = S3ServerTelemetryNames.OutcomeSuccess;
                            if (failed) outcome = (_Exception is S3Exception) ? S3ServerTelemetryNames.OutcomeS3Error : S3ServerTelemetryNames.OutcomeException;
                            telemetry.RecordCallback(_Callback, outcome, errorType, seconds);
                        }
                    }
                }

                if (_Activity != null)
                {
                    if (failed)
                    {
                        string? errorType = S3ServerTelemetry.ErrorTypeOf(_Exception);
                        bool serverFault = !(_Exception is S3Exception s3e) || s3e.HttpStatusCode >= 500;
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeErrorType, errorType);

                        if (serverFault)
                        {
                            AddExceptionEvent(_Activity, _Exception);
                            _Activity.SetStatus(ActivityStatusCode.Error, errorType);
                        }
                    }

                    _Activity.Stop();
                }
            }
            catch (Exception)
            {
            }
            GC.SuppressFinalize(this);
        }

        #endregion
    }
#else
    internal sealed class TelemetryStage : IDisposable
    {
        internal TelemetryStage(RequestTelemetry request, string stage, string spanName, string? callback) { }
        internal static bool Fail(TelemetryStage? stage, Exception? e) => false;
        internal static void AddExceptionEvent(object? activity, Exception? e) { }
        /// <inheritdoc />
        public void Dispose() { }
    }
#endif
}
