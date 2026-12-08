// -----------------------------------------------------------------------------
// IExternalAccessSwitchDataverseReader.cs
//
// P2-C (H11b) — the READ-ONLY Dataverse seam of the external-access switch write:
//   - whether the environment holds any business record (ExternalAccessSwitches.BusinessRecordTables, $top=1 each);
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

    /// <summary>Every table was read and none holds a row.</summary>
    public sealed record None : BusinessRecordProbeOutcome;

    /// <summary>These entity sets hold at least one row (names only).</summary>
    public sealed record Present(IReadOnlyList<string> EntitySets) : BusinessRecordProbeOutcome;

    /// <summary>A read failed: the caller treats the stamp as EXISTING (never as fresh).</summary>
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
    /// <summary>Reads each of <see cref="ExternalAccessSwitches.BusinessRecordTables"/> with <c>$top=1</c>.</summary>
    Task<BusinessRecordProbeOutcome> ProbeBusinessRecordsAsync(string environmentUrl, string tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Finds every table carrying each of <see cref="ExternalAccessSwitches.AccessMarkerColumns"/> and reads each
    /// column's IsSecured (strongly consistent, as the script does).
    /// </summary>
    Task<AccessMarkerFieldSecurityReadOutcome> ReadAccessMarkerFieldSecurityAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken);
}
