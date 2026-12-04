namespace SharpS3.Storage;

using System;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Shared Object Lock validation rules. Storage providers must apply these rules atomically
/// with the corresponding version mutations and durably persist their lock state.
/// </summary>
public static class ObjectLockPolicy
{
    /// <summary>Validates and copies a bucket Object Lock configuration.</summary>
    public static ObjectLockConfiguration CopyConfiguration(ObjectLockConfiguration configuration)
    {
        if (configuration == null || configuration.ObjectLockEnabled != "Enabled")
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Object Lock must be Enabled."));
        var source = configuration.Rule?.DefaultRetention;
        if (source?.DefaultEventHold != null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Default event hold is not supported."));
        if (configuration.Rule != null && (source == null ||
            (source.Mode != RetentionModeEnum.Governance && source.Mode != RetentionModeEnum.Compliance) ||
            (source.Days.HasValue == source.Years.HasValue) ||
            (source.Days.HasValue && (source.Days <= 0 || source.Days > 36500)) ||
            (source.Years.HasValue && (source.Years <= 0 || source.Years > 100))))
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "A valid default retention mode and one positive duration are required."));
        return new ObjectLockConfiguration
        {
            ObjectLockEnabled = configuration.ObjectLockEnabled,
            Rule = configuration.Rule == null ? null : new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = source!.Mode,
                    Days = source.Days,
                    Years = source.Years
                }
            }
        };
    }

    /// <summary>Validates and copies a legal hold.</summary>
    public static LegalHold CopyLegalHold(LegalHold hold)
    {
        string? status = hold?.Status;
        if (status != "ON" && status != "OFF")
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Legal hold status must be ON or OFF."));
        return new LegalHold(status);
    }

    /// <summary>Validates and copies a future retention policy.</summary>
    public static Retention CopyRetention(Retention retention)
    {
        if (retention == null)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Retention is required."));
        var snapshot = new Retention(retention.Mode, retention.RetainUntilDate)
        {
            EventHold = retention.EventHold,
            EventHoldDuration = retention.EventHoldDuration
        };
        if (snapshot.EventHold != null || snapshot.EventHoldDuration != null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Event hold is not supported."));
        bool invalidMode = snapshot.Mode != RetentionModeEnum.Governance &&
            snapshot.Mode != RetentionModeEnum.Compliance;
        DateTime retainUntil = snapshot.RetainUntilDate ?? DateTime.MinValue;
        if (invalidMode || retainUntil <= DateTime.UtcNow)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "A retention mode and future retain-until date are required."));
        return snapshot;
    }

    /// <summary>Rejects shortening or weakening active retention.</summary>
    public static void ValidateRetentionChange(Retention? current, Retention replacement)
    {
        replacement = CopyRetention(replacement);
        if (current?.RetainUntilDate is DateTime currentUntil && currentUntil > DateTime.UtcNow &&
            (replacement.RetainUntilDate!.Value < currentUntil ||
             (current.Mode == RetentionModeEnum.Compliance && replacement.Mode != RetentionModeEnum.Compliance)))
            throw new S3Exception(new Error(ErrorCode.AccessDenied, "Active retention cannot be shortened or weakened."));
    }

    /// <summary>Resolves the lock settings for a new object version.</summary>
    public static (LegalHold? Hold, Retention? Retention) ResolveNewVersion(
        ObjectLockConfiguration? configuration, DateTime lastModified, LegalHold? hold, Retention? retention)
    {
        if ((hold != null || retention != null) && configuration == null)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Object Lock is not enabled for this bucket."));
        LegalHold? resultHold = hold == null ? null : CopyLegalHold(hold);
        Retention? resultRetention = retention == null ? null : CopyRetention(retention);
        if (resultRetention == null && configuration != null &&
            CopyConfiguration(configuration).Rule?.DefaultRetention is { } rule)
        {
            DateTime until = rule.Days.HasValue
                ? lastModified.AddDays(rule.Days.Value)
                : lastModified.AddYears(rule.Years!.Value);
            resultRetention = new Retention(rule.Mode, until);
        }
        return (resultHold, resultRetention);
    }

    /// <summary>Rejects deletion of a version protected by an active hold or retention.</summary>
    public static void EnsureCanDelete(LegalHold? hold, Retention? retention)
    {
        if (hold?.Status == "ON" || retention?.RetainUntilDate > DateTime.UtcNow)
            throw new S3Exception(new Error(ErrorCode.AccessDenied, "The object version is protected by Object Lock."));
    }
}
