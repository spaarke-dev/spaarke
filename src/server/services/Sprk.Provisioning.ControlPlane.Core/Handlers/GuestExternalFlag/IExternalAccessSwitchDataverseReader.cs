// -----------------------------------------------------------------------------
// IExternalAccessSwitchDataverseReader.cs
//
// P2-C (H11b) — the READ-ONLY Dataverse seam of the external-access switch write:
//   - whether the environment holds any business record: every table the metadata finds carrying sprk_accesspermission
//     (ExternalAccessSwitches.BusinessRecordTables is the must-include sanity set), $top=1 each;
//   - the IsSecured state of every access-marker column on every table that carries it.
// Nothing here writes. Outcomes are closed unions; a failed read is a value, never "none" or "secured" (fail closed).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>Result of probing the environment for business records.</summary>
public abstract record BusinessRecordProbeOutcome
{
    private BusinessRecordProbeOutcome()
    {
    }

    /// <summary>Every discovered table was read and none holds a row.</summary>
    public sealed record None(IReadOnlyList<string> EntitySetsRead) : BusinessRecordProbeOutcome;

    /// <summary>These entity sets hold at least one row (names only).</summary>
    public sealed record Present(IReadOnlyList<string> EntitySets) : BusinessRecordProbeOutcome;

    /// <summary>
    /// The reads succeeded but freshness cannot be proven (the discovery found no table carrying
    /// <c>sprk_accesspermission</c>, or missed one of the sanity set): the caller treats the stamp as EXISTING.
    /// </summary>
    public sealed record NotProven(string Reason) : BusinessRecordProbeOutcome;

    /// <summary>A read failed (a throttle, a server error, a timeout): never "fresh"; the caller refuses Resumable.</summary>
    public sealed record Failure(string Diagnostic) : BusinessRecordProbeOutcome;
}

/// <summary>Result of reading the access-marker columns' field security.</summary>
public abstract record AccessMarkerFieldSecurityReadOutcome
{
    private AccessMarkerFieldSecurityReadOutcome()
    {
    }

    /// <summary>Every access-marker column found in the environment's metadata, with its IsSecured.</summary>
    public sealed record Read(IReadOnlyList<AccessMarkerColumnState> Columns) : AccessMarkerFieldSecurityReadOutcome;

    /// <summary>A read failed: the caller treats the state as unverifiable (never as secured).</summary>
    public sealed record Failure(string Diagnostic) : AccessMarkerFieldSecurityReadOutcome;
}

/// <summary>The customer environment's reads H11b makes before it writes any external-access switch. Read-only.</summary>
public interface IExternalAccessSwitchDataverseReader
{
    /// <summary>
    /// Finds every table carrying <c>sprk_accesspermission</c> (entity set and primary key from the same metadata call)
    /// and reads each with <c>$top=1</c>; <see cref="ExternalAccessSwitches.BusinessRecordTables"/> must all be among them.
    /// </summary>
    Task<BusinessRecordProbeOutcome> ProbeBusinessRecordsAsync(string environmentUrl, string tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Finds every table carrying each of <see cref="ExternalAccessSwitches.AccessMarkerColumns"/> and reads each
    /// column's IsSecured (strongly consistent, as the script does).
    /// </summary>
    Task<AccessMarkerFieldSecurityReadOutcome> ReadAccessMarkerFieldSecurityAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken);
}
