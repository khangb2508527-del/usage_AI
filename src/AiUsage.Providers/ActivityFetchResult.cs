using AiUsage.Core;

namespace AiUsage.Providers;

/// <summary>
/// Outcome of one <c>GET /activity</c> attempt. Either <see cref="Body"/> holds the
/// payload, or <see cref="FailureReason"/> explains why history is unavailable
/// (missing management key, or the key was rejected with 401/403). Keeping this as a
/// value instead of an exception lets callers record coverage and log the attempt
/// without turning "cannot see history" into a crash or a silent zero.
/// </summary>
public sealed class ActivityFetchResult
{
    /// <summary>Raw JSON body when the call succeeded.</summary>
    public string? Body { get; set; }

    /// <summary>True when a management/provisioning key is configured.</summary>
    public bool HasManagementKey { get; set; }

    /// <summary>True when reading history requires a management/provisioning key.</summary>
    public bool NeedsManagementKey { get; set; }

    /// <summary>Sanitized, user-facing explanation when <see cref="Ok"/> is false.</summary>
    public string? FailureReason { get; set; }

    /// <summary>Stable machine code: <c>missing_management_key</c>, <c>activity_forbidden</c>, ...</summary>
    public string? ErrorCode { get; set; }

    /// <summary>HTTP status when the provider answered with an error.</summary>
    public int? HttpStatus { get; set; }

    public bool Ok => Body != null;
}
