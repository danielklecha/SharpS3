namespace SharpS3
{
    using System;
    using SharpS3.Models;
#if NETCOREAPP || NET6_0_OR_GREATER
    using System.Diagnostics;
    using System.Threading;
    using SharpS3.Exceptions;
    using SharpS3.Protocol;

    /// <summary>
    /// Telemetry state for one S3 request: the request span, timing, and the outcome details recorded when it completes.
    /// Exists only when a collector observes the S3Server meter or activity source; every call site uses null-conditional access.
    /// Flows with the request through an AsyncLocal so the response and serialization code can attribute stages to it.
    /// All methods are best-effort and never throw.  Not intended to be shared across requests.
    /// </summary>
    internal sealed class RequestTelemetry
    {
        #region Internal-Members

        internal static RequestTelemetry? Current
        {
            get { return _Current.Value; }
            set { _Current.Value = value; }
        }

        internal S3ServerTelemetry Telemetry
        {
            get { return _Telemetry; }
        }

        internal Activity? Activity
        {
            get { return _Activity; }
        }

        internal bool IsCompleted
        {
            get { return Volatile.Read(ref _Completed) != 0; }
        }

        internal object SynchronizationRoot
        {
            get { return _StateLock; }
        }

        internal string Operation
        {
            get { return _Operation; }
        }

        internal string Handler
        {
            get
            {
                lock (_StateLock)
                    return _Handler;
            }
            set
            {
                lock (_StateLock)
                    _Handler = value;
            }
        }

        internal string? SignatureOutcome
        {
            get
            {
                lock (_StateLock)
                    return _SignatureOutcome;
            }
            set
            {
                lock (_StateLock)
                    _SignatureOutcome = value;
            }
        }

        internal string SignatureVersion
        {
            get
            {
                lock (_StateLock)
                    return _SignatureVersion;
            }
            private set
            {
                lock (_StateLock)
                    _SignatureVersion = value;
            }
        }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<RequestTelemetry?> _Current = new AsyncLocal<RequestTelemetry?>();

        private readonly S3ServerTelemetry _Telemetry;
        private readonly long _StartTimestamp;
        private readonly bool _ActiveCounted;
        private readonly object _StateLock = new object();
        private Activity? _Activity = null;
        private string _Operation = S3RequestType.Unknown.ToString();
        private string _Handler = S3ServerTelemetryNames.HandlerRejected;
        private string? _SignatureOutcome = null;
        private string _SignatureVersion = S3ServerTelemetryNames.SignatureVersionNone;
        private string? _ErrorType = null;
        private string? _ErrorStage = null;
        private Exception? _Exception = null;
        private int _Completed = 0;

        #endregion

        #region Constructors-and-Factories

        internal RequestTelemetry(S3ServerTelemetry telemetry, bool startActivity)
        {
            _Telemetry = telemetry;
            _StartTimestamp = Stopwatch.GetTimestamp();
            _ActiveCounted = telemetry.AddActive(1);

            if (startActivity)
            {
                try
                {
                    ActivityKind kind = Activity.Current == null ? ActivityKind.Server : ActivityKind.Internal;
                    _Activity = telemetry.Source?.StartActivity(S3ServerTelemetryNames.RequestSpanPrefix + _Operation, kind);
                }
                catch (Exception)
                {
                    _Activity = null;
                }
            }
        }

        #endregion

        #region Internal-Methods

        internal static TelemetryStage? StartCurrentStage(string stage)
        {
            RequestTelemetry? current = _Current.Value;
            if (current == null || Volatile.Read(ref current._Completed) != 0) return null;
            return current.StartStage(stage);
        }

        internal static TelemetryStage? StartCurrentCallback(string callback)
        {
            RequestTelemetry? current = _Current.Value;
            if (current == null || Volatile.Read(ref current._Completed) != 0) return null;
            return current.StartCallback(callback);
        }

        internal static IDisposable Push(RequestTelemetry? current)
        {
            RequestTelemetry? previous = _Current.Value;
            _Current.Value = current;
            return new AmbientScope(previous);
        }

        internal TelemetryStage? StartStage(string stage)
        {
            try
            {
                lock (_StateLock)
                {
                    if (_Completed != 0) return null;
                    return new TelemetryStage(this, stage, S3ServerTelemetryNames.StageSpanPrefix + stage, null);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal TelemetryStage? StartCallback(string callback)
        {
            return StartCallback(callback, S3ServerTelemetryNames.StageCallback);
        }

        internal TelemetryStage? StartCallback(string callback, string stage)
        {
            try
            {
                lock (_StateLock)
                {
                    if (_Completed != 0) return null;
                    return new TelemetryStage(this, stage, S3ServerTelemetryNames.CallbackSpanPrefix + callback, callback);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal void Describe(S3Request? req)
        {
            try
            {
                if (req == null) return;

                _Operation = req.RequestType.ToString();
                SignatureVersion = SignatureVersionOf(req);

                if (_Activity == null) return;

                S3ServerTelemetrySettings settings = _Telemetry.Settings;
                _Activity.DisplayName = S3ServerTelemetryNames.RequestSpanPrefix + _Operation;
                _Activity.SetTag(S3ServerTelemetryNames.AttributeOperation, _Operation);
                _Activity.SetTag(S3ServerTelemetryNames.AttributeRequestStyle, req.RequestStyle.ToString());
                _Activity.SetTag(S3ServerTelemetryNames.AttributeRequestId, req.RequestId);
                _Activity.SetTag(S3ServerTelemetryNames.AttributeSignatureVersion, SignatureVersion);

                if (settings.IncludeBucketNames && !String.IsNullOrEmpty(req.Bucket))
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeBucket, req.Bucket);

                if (settings.IncludeObjectKeys && !String.IsNullOrEmpty(req.Key))
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeKey, req.Key);

                if (!String.IsNullOrEmpty(req.UploadId))
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeUploadId, req.UploadId);

                if (req.PartNumber > 0)
                    _Activity.SetTag(S3ServerTelemetryNames.AttributePartNumber, req.PartNumber);
            }
            catch (Exception)
            {
            }
        }

        internal void MarkSignatureOutcome(string? outcome)
        {
            if (Volatile.Read(ref _Completed) != 0) return;
            SignatureOutcome = outcome;
        }

        internal void MarkError(string? errorType, string? stage)
        {
            if (Volatile.Read(ref _Completed) != 0) return;

            lock (_StateLock)
            {
                if (!String.IsNullOrEmpty(errorType)) _ErrorType = errorType;
                if (_ErrorStage == null && !String.IsNullOrEmpty(stage)) _ErrorStage = stage;
            }
        }

        internal void MarkResponseError(ErrorCode code)
        {
            if (Volatile.Read(ref _Completed) != 0) return;
            if (code == ErrorCode.NotModified) return;

            lock (_StateLock)
            {
                // An unexpected exception is more diagnostic than the InternalError code it is answered with.
                if (code == ErrorCode.InternalError && _Exception != null && !(_Exception is S3Exception))
                    return;
                _ErrorType = code.ToString();
            }
        }

        internal void MarkException(Exception? e, string? stage)
        {
            if (e == null || Volatile.Read(ref _Completed) != 0) return;

            lock (_StateLock)
            {
                if (_Exception == null) _Exception = e;
                string? errorType = S3ServerTelemetry.ErrorTypeOf(e);
                if (!String.IsNullOrEmpty(errorType)) _ErrorType = errorType;
                if (_ErrorStage == null && !String.IsNullOrEmpty(stage)) _ErrorStage = stage;
            }
        }

        internal void RecordObjectSize(long bytes)
        {
            if (bytes < 0) return;

            try
            {
                lock (_StateLock)
                {
                    if (_Completed != 0) return;
                    _Telemetry.RecordObjectSize(_Operation, bytes);
                }
            }
            catch (Exception)
            {
            }
        }

        internal void RecordPutCleanupFailure(Exception? ex)
        {
            if (ex == null) return;

            try
            {
                lock (_StateLock)
                {
                    if (_Completed != 0) return;
                    _Telemetry.RecordError(S3ServerTelemetry.ErrorTypeOf(ex)!, S3ServerTelemetryNames.StageCallback);

                    if (_Activity != null)
                    {
                        ActivityTagsCollection tags = new ActivityTagsCollection();
                        tags.Add("exception.type", ex.GetType().FullName);
                        tags.Add("exception.message", ex.Message);
                        if (ex.StackTrace != null) tags.Add("exception.stacktrace", ex.StackTrace);
                        _Activity.AddEvent(new ActivityEvent(S3ServerTelemetryNames.EventPutCleanupFailed, tags: tags));
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        internal void RecordDeleteMultipleResult(DeleteResult? result)
        {
            if (result == null) return;

            try
            {
                lock (_StateLock)
                {
                    if (_Completed != 0) return;

                    int deletedCount = result.DeletedObjects != null ? result.DeletedObjects.Count : 0;
                    int errorCount = result.Errors != null ? result.Errors.Count : 0;

                    if (_Activity != null)
                    {
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeDeleteMultipleDeletedCount, deletedCount);
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeDeleteMultipleErrorCount, errorCount);

                        if (errorCount > 0)
                        {
                            _Activity.AddEvent(new ActivityEvent(S3ServerTelemetryNames.EventDeleteMultiplePartialFailure));
                        }
                    }

                    if (errorCount > 0)
                    {
                        _Telemetry.RecordError("DeleteMultiplePartialFailure", S3ServerTelemetryNames.StageCallback);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        internal void Complete(int statusCode)
        {
            try
            {
                lock (_StateLock)
                {
                    if (Interlocked.Exchange(ref _Completed, 1) != 0) return;
                }
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                double seconds = S3ServerTelemetry.ElapsedSeconds(_StartTimestamp);

                string outcome;
                if (statusCode >= 500) outcome = S3ServerTelemetryNames.OutcomeServerError;
                else if (statusCode >= 400) outcome = S3ServerTelemetryNames.OutcomeClientError;
                else outcome = S3ServerTelemetryNames.OutcomeSuccess;

                bool failed = statusCode >= 400;
                string handler;
                string? errorType;
                string? errorStage;
                string? signatureOutcome;
                Exception? exception;
                lock (_StateLock)
                {
                    handler = _Handler;
                    errorType = failed ? _ErrorType ?? statusCode.ToString() : null;
                    errorStage = _ErrorStage;
                    signatureOutcome = _SignatureOutcome;
                    exception = _Exception;
                }

                if (failed)
                    _Telemetry.RecordError(errorType!, errorStage ?? S3ServerTelemetryNames.StageInternal);
                _Telemetry.RecordRequest(_Operation, outcome, handler, errorType, seconds);

                if (_Activity != null)
                {
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeHttpStatusCode, statusCode);
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeHandler, handler);
                    _Activity.SetTag(S3ServerTelemetryNames.AttributeOutcome, outcome);
                    if (signatureOutcome != null)
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeSignatureOutcome, signatureOutcome);

                    if (failed)
                    {
                        _Activity.SetTag(S3ServerTelemetryNames.AttributeErrorType, errorType);
                        if (errorStage != null) _Activity.SetTag(S3ServerTelemetryNames.AttributeStage, errorStage);
                    }

                    if (statusCode >= 500)
                    {
                        if (exception != null) TelemetryStage.AddExceptionEvent(_Activity, exception);
                        _Activity.SetStatus(ActivityStatusCode.Error, errorType);
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                if (_ActiveCounted) _Telemetry.AddActive(-1);

                try
                {
                    _Activity?.Stop();
                }
                catch (Exception)
                {
                }
            }
        }

        internal void Complete(Exception e)
        {
            if (e is OperationCanceledException)
                Complete(499);
            else
                Complete(e is S3Exception s3Exception ? s3Exception.HttpStatusCode : 500);
        }

        internal static string SignatureVersionOf(S3Request? req)
        {
            if (req == null) return S3ServerTelemetryNames.SignatureVersionNone;
            if (req.SignatureVersion == S3SignatureVersion.Version4) return S3ServerTelemetryNames.SignatureVersion4;
            return S3ServerTelemetryNames.SignatureVersionNone;
        }

        #endregion

        private sealed class AmbientScope : IDisposable
        {
            private RequestTelemetry? _Previous;

            internal AmbientScope(RequestTelemetry? previous)
            {
                _Previous = previous;
            }

            public void Dispose()
            {
                RequestTelemetry? previous = Interlocked.Exchange(ref _Previous, null);
                RequestTelemetry.Current = previous;
            }
        }
    }
#else
    using System.Threading;

    /// <summary>
    /// Fallback no-op implementation of request telemetry for target frameworks without System.Diagnostics.Metrics support.
    /// </summary>
    internal sealed class RequestTelemetry
    {
        private static readonly AsyncLocal<RequestTelemetry?> _Current = new AsyncLocal<RequestTelemetry?>();

        /// <summary>
        /// Gets or sets the ambient request telemetry instance.
        /// </summary>
        internal static RequestTelemetry? Current
        {
            get => _Current.Value;
            set => _Current.Value = value;
        }

        /// <summary>
        /// Gets the server telemetry manager.
        /// </summary>
        internal S3ServerTelemetry Telemetry { get; }

        /// <summary>
        /// Gets the current operation name.
        /// </summary>
        internal string Operation => string.Empty;

        /// <summary>
        /// Gets or sets the handler name processing the request.
        /// </summary>
        internal string Handler { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the signature validation outcome.
        /// </summary>
        internal string? SignatureOutcome { get; set; }

        internal RequestTelemetry(S3ServerTelemetry telemetry)
        {
            Telemetry = telemetry;
        }

        internal static IDisposable Push(RequestTelemetry? current)
        {
            RequestTelemetry? previous = _Current.Value;
            _Current.Value = current;
            return new AmbientScope(previous);
        }
        internal static TelemetryStage? StartCurrentStage(string stage) => null;
        internal static TelemetryStage? StartCurrentCallback(string callback) => null;
        internal TelemetryStage? StartStage(string stage) => null;
        internal TelemetryStage? StartCallback(string callback) => null;
        internal TelemetryStage? StartCallback(string callback, string stage) => null;
        internal void Describe(S3Request req) { }
        internal void SetOperation(string operation) { }
        internal void SetRequestMetadata(S3Request req) { }
        internal void SetPreRequestHandler() { }
        internal void SetAuthenticatedRequestHandler() { }
        internal void SetCallbackHandler(string callback) { }
        internal void SetDefaultRequestHandler() { }
        internal void SetPostRequestHandler() { }
        internal void MarkSignatureOutcome(string outcome)
        {
            SignatureOutcome = outcome;
        }

        internal void MarkError(string errorType, string stage) { }
        internal void MarkException(Exception e, string stage) { }
        internal void RecordObjectSize(long bytes) { }
        internal void RecordPutCleanupFailure(Exception? ex) { }
        internal void RecordDeleteMultipleResult(DeleteResult? result) { }
        internal void Complete(int statusCode) { }
        internal void Complete(Exception e) { }
        internal static string SignatureVersionOf(S3Request req) => S3ServerTelemetryNames.SignatureVersionNone;

        private sealed class AmbientScope : IDisposable
        {
            private RequestTelemetry? _Previous;

            internal AmbientScope(RequestTelemetry? previous)
            {
                _Previous = previous;
            }

            public void Dispose()
            {
                RequestTelemetry? previous = Interlocked.Exchange(ref _Previous, null);
                RequestTelemetry.Current = previous;
            }
        }
    }
#endif
}
