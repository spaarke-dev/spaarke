// -----------------------------------------------------------------------------
// ExternalAccessSwitchStep.cs
//
// P2-C (H11b) — the external-access switch write, run by H11b after a clean Model 1 flag pass (design decision 1: the
// flag step writes the switches, not H4b — H4b runs before H6 and has no Dataverse client, so it cannot prove a stamp
// fresh). Checked IN THIS ORDER; nothing is written unless every check holds:
//   1. the flag pass is clean (the caller runs this step only then; a Model 2 skip never reaches it);
//   2. freshness, probed on EVERY pass (never cached): intake has no `provisionedOn` AND no business record in any table
//      the metadata discovery finds carrying sprk_accesspermission (ExternalAccessSwitches.BusinessRecordTables is the
//      must-include sanity set). A discovery that finds nothing or misses a sanity table is "not fresh"; a read that got
//      no answer is the Resumable refusal external-flag-freshness-read-failed (never "fresh", never a gate);
//   3. the access-marker columns are field-secured on every table that carries them (uac-r2 condition; READ-ONLY, the
//      IsSecured check of Set-AccessMarkerFieldSecurity.ps1 -Verify), on BOTH paths, fresh or not. Unsecured, unverifiable
//      or unreadable → the named manual gate h11b-access-marker-field-security-unverified (no write);
//   4. not fresh → the owner-go re-check (no write): any of the three switches off on either slot → the named manual gate
//      h11b-external-access-switches-owner-go; all three on → complete, except that when this run flagged a user external
//      §7.7 step 8 must be on too, on both slots (#3943). Whether step 8 is on is always recorded.
// Fresh: the three switches are merged to "true" through H4b's IAppServiceSettingsWriter (production + staging; no PUT
// when a slot already holds them, so a re-run is a no-op) and read back through IAppServiceSettingsReader. A read-back
// that is not "true" on both slots is a Resumable refusal, never success.
//
// Diagnostics, logs and evidence carry setting NAMES and counts only — never a value — and no personal data.
// The §7.7 step 8 setting (ExternalAccessSwitches.Step8Setting) is never written here (only read at the owner-go re-check).
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>Where the stamp's BFF settings and Dataverse environment are, for one switch pass.</summary>
/// <param name="EnvironmentUrl">The Dataverse environment (H5).</param>
/// <param name="TenantId">The stamp's directory (the Worker signs in there).</param>
/// <param name="SubscriptionId">The customer's subscription (intake).</param>
/// <param name="ResourceGroupName">The stamp's resource group (H2a).</param>
/// <param name="AppServiceName">The stamp's BFF App Service (H2a).</param>
public sealed record ExternalAccessSwitchTarget(
    string EnvironmentUrl,
    string TenantId,
    string SubscriptionId,
    string ResourceGroupName,
    string AppServiceName);

/// <summary>Outcome of one switch pass.</summary>
public abstract record ExternalAccessSwitchOutcome
{
    private ExternalAccessSwitchOutcome()
    {
    }

    /// <summary>
    /// Proven fresh and field-secured: the three switches read back "true" on both slots. <paramref name="SlotsWritten"/>
    /// empty = they already did (nothing was written).
    /// </summary>
    public sealed record Written(IReadOnlyList<string> SlotsWritten, object Evidence) : ExternalAccessSwitchOutcome;

    /// <summary>
    /// Not proven fresh, field security verified, and a person has already turned on the three switches (and §7.7 step 8
    /// when this run flagged a user): nothing to do, nothing written.
    /// </summary>
    public sealed record OwnerGoComplete(object Evidence) : ExternalAccessSwitchOutcome;

    /// <summary>Stop at the named manual gate <paramref name="GateId"/>; nothing was written.</summary>
    public sealed record Gate(string GateId, object Evidence) : ExternalAccessSwitchOutcome;

    /// <summary>A Resumable refusal (<paramref name="RejectionCode"/>).</summary>
    public sealed record Refused(string RejectionCode, string Diagnostic) : ExternalAccessSwitchOutcome;
}

/// <summary>The external-access switch write (see the file header for the order of checks).</summary>
public sealed class ExternalAccessSwitchStep
{
    /// <summary>Intake key set on a run against a provisioned stamp (as in H0/H2a/H4/H4b).</summary>
    public const string ProvisionedOnParameterKey = "provisionedOn";

    private readonly IExternalAccessSwitchDataverseReader _dataverse;
    private readonly IAppServiceSettingsWriter _writer;
    private readonly IAppServiceSettingsReader _reader;
    private readonly ILogger _logger;

    /// <summary>Constructs the step over its three seams.</summary>
    public ExternalAccessSwitchStep(
        IExternalAccessSwitchDataverseReader dataverse,
        IAppServiceSettingsWriter writer,
        IAppServiceSettingsReader reader,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(logger);
        _dataverse = dataverse;
        _writer = writer;
        _reader = reader;
        _logger = logger;
    }

    /// <summary>
    /// Runs checks 2–3, then the write and read-back (fresh) or the owner-go re-check (not fresh). The caller has already
    /// established check 1. <paramref name="flaggedThisRun"/>: H11b wrote a new <c>sprk_isexternal = true</c> in this run
    /// (this pass or an earlier pass of the same run) — on a stamp not proven fresh that requires §7.7 step 8 too.
    /// </summary>
    public async Task<ExternalAccessSwitchOutcome> RunAsync(
        ProvisioningRun run, ExternalAccessSwitchTarget target, bool flaggedThisRun, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(target);

        // (2) Proven fresh: no provisionedOn AND no business record, probed on EVERY pass (a stamp that gained records while
        // waiting at a gate is existing). Anything unclear is "existing"; a read that got no answer is a Resumable refusal.
        string? notFresh = null;
        IReadOnlyList<string> recordSets = [];
        IReadOnlyList<string> tablesRead = [];
        if (run.Parameters.NonSecret.TryGetValue(ProvisionedOnParameterKey, out var provisionedOn)
            && !string.IsNullOrWhiteSpace(provisionedOn))
        {
            notFresh = "intake provisionedOn is set (a run against a provisioned stamp)";
        }
        else
        {
            switch (await _dataverse.ProbeBusinessRecordsAsync(target.EnvironmentUrl, target.TenantId, cancellationToken)
                        .ConfigureAwait(false))
            {
                case BusinessRecordProbeOutcome.None none:
                    tablesRead = none.EntitySetsRead;
                    break;
                case BusinessRecordProbeOutcome.Present present:
                    notFresh = "the environment holds business records";
                    recordSets = present.EntitySets;
                    break;
                case BusinessRecordProbeOutcome.NotProven notProven:
                    notFresh = $"freshness cannot be proven, so the stamp is treated as existing: {notProven.Reason}";
                    break;
                case BusinessRecordProbeOutcome.Failure failure:
                    return new ExternalAccessSwitchOutcome.Refused(GuestExternalFlagRejectionCodes.FreshnessReadFailed,
                        $"The business-record (freshness) probe could not read the environment: {failure.Diagnostic} Nothing " +
                        "was written. Resume probes again (the stamp is never treated as fresh on a failed read).");
                default:
                    throw new System.Diagnostics.UnreachableException("BusinessRecordProbeOutcome union changed — update H11b.");
            }
        }

        // (3) uac-r2 condition: access-marker field security verified first (read-only), on EVERY path — fresh or not —
        // before any switch is written and before the owner-go re-check can complete.
        var fieldSecurity = await CheckFieldSecurityAsync(target, cancellationToken).ConfigureAwait(false);
        if (fieldSecurity.Gate is { } fieldSecurityGate)
        {
            return fieldSecurityGate;
        }
        var securedColumns = fieldSecurity.SecuredColumns;
        if (notFresh is not null)
        {
            return await OwnerGoAsync(target, notFresh, recordSets, securedColumns, flaggedThisRun, cancellationToken)
                .ConfigureAwait(false);
        }

        // (4) Write the three switches (merge; no PUT when a slot already holds them).
        var settings = ExternalAccessSwitches.WrittenByL2.ToDictionary(n => n, _ => ExternalAccessSwitches.OnValue, StringComparer.Ordinal);
        var write = await _writer.MergeAsync(
            new AppServiceSettingsWriteRequest(target.SubscriptionId, target.ResourceGroupName, target.AppServiceName, settings),
            cancellationToken).ConfigureAwait(false);
        if (write is AppServiceSettingsWriteResult.Failure writeFailure)
        {
            return new ExternalAccessSwitchOutcome.Refused(GuestExternalFlagRejectionCodes.SwitchWriteFailed,
                $"Writing the external-access switches ({string.Join(", ", ExternalAccessSwitches.WrittenByL2)}) failed: " +
                $"{writeFailure.Diagnostic} Resume re-checks and re-merges (a slot that already holds them is not written).");
        }
        var slotsWritten = ((AppServiceSettingsWriteResult.Success)write).SlotsWritten;

        // (5) Read back: each switch "true" on both slots, else a refusal (never success).
        var readBack = await ReadAsync(target, ExternalAccessSwitches.WrittenByL2, cancellationToken).ConfigureAwait(false);
        if (readBack is AppServiceSettingsReadResult.Failure readFailure)
        {
            return new ExternalAccessSwitchOutcome.Refused(GuestExternalFlagRejectionCodes.SwitchReadBackMismatch,
                $"The external-access switches were merged but the read-back failed: {readFailure.Diagnostic}");
        }
        var mismatched = NotOnBothSlots(((AppServiceSettingsReadResult.Read)readBack).Slots, ExternalAccessSwitches.WrittenByL2,
            v => string.Equals(v, ExternalAccessSwitches.OnValue, StringComparison.Ordinal));
        if (mismatched.Count > 0)
        {
            return new ExternalAccessSwitchOutcome.Refused(GuestExternalFlagRejectionCodes.SwitchReadBackMismatch,
                $"{mismatched.Count} external-access switch(es) do not read back as on, on both slots: " +
                $"{string.Join(", ", mismatched)}. Resume re-merges and reads back again.");
        }

        _logger.LogInformation(
            "H11b external-access switches on: names={Names} slotsWritten={SlotsWritten} securedColumns={SecuredColumns}",
            string.Join(",", ExternalAccessSwitches.WrittenByL2), string.Join(",", slotsWritten), securedColumns);
        return new ExternalAccessSwitchOutcome.Written(slotsWritten, new
        {
            outcome = slotsWritten.Count == 0 ? "already-on" : "written",
            switches = ExternalAccessSwitches.WrittenByL2,
            slotsWritten,
            readBack = "on, both slots",
            accessMarkerColumnsSecured = securedColumns,
            freshness = "proven fresh: no provisionedOn and no business record",
            businessRecordTablesRead = tablesRead,
        });
    }

    /// <summary>The field-security check: the secured column count, or the gate to stop at (nothing written).</summary>
    private async Task<(int SecuredColumns, ExternalAccessSwitchOutcome.Gate? Gate)> CheckFieldSecurityAsync(
        ExternalAccessSwitchTarget target, CancellationToken cancellationToken)
    {
        AccessMarkerFieldSecurityVerdict verdict = await _dataverse
            .ReadAccessMarkerFieldSecurityAsync(target.EnvironmentUrl, target.TenantId, cancellationToken).ConfigureAwait(false) switch
        {
            AccessMarkerFieldSecurityReadOutcome.Read read => AccessMarkerFieldSecurityRules.Evaluate(read.Columns),
            AccessMarkerFieldSecurityReadOutcome.Failure failure => new AccessMarkerFieldSecurityVerdict.Unverifiable(
                $"the field-security state could not be read: {failure.Diagnostic}"),
            _ => new AccessMarkerFieldSecurityVerdict.Unverifiable("unknown read outcome"),
        };
        switch (verdict)
        {
            case AccessMarkerFieldSecurityVerdict.Unsecured unsecured:
                _logger.LogWarning("H11b switch write held: {Count} access-marker column(s) not field-secured", unsecured.Columns.Count);
                return (0, new ExternalAccessSwitchOutcome.Gate(GuestExternalFlagGates.AccessMarkerFieldSecurity, new
                {
                    state = "unsecured",
                    unsecuredColumns = unsecured.Columns,
                    unsecuredCount = unsecured.Columns.Count,
                    switchesWritten = 0,
                    remedy = ExternalAccessSwitches.FieldSecurityRemedy,
                }));
            case AccessMarkerFieldSecurityVerdict.Unverifiable unverifiable:
                _logger.LogWarning("H11b switch write held: access-marker field security unverifiable");
                return (0, new ExternalAccessSwitchOutcome.Gate(GuestExternalFlagGates.AccessMarkerFieldSecurity, new
                {
                    state = "unverifiable",
                    reason = unverifiable.Reason,
                    switchesWritten = 0,
                    remedy = ExternalAccessSwitches.FieldSecurityRemedy,
                }));
        }
        return (((AccessMarkerFieldSecurityVerdict.Verified)verdict).Columns, null);
    }

    /// <summary>
    /// The owner-go re-check of a stamp that is not proven fresh (field security already verified). Writes nothing:
    ///   - any of the three switches off (on either slot) → the owner-go gate;
    ///   - all three on, and no new flag in this run → complete; whether step 8 is on is recorded, not required (§7.7 step 8:
    ///     a stamp with no newly flagged user may leave it off until #3861);
    ///   - all three on, and this run flagged a user → step 8 must be on, on both slots, else the owner-go gate (a later flag
    ///     on an existing stamp: the newly flagged user may keep a secure-container role while step 8 is off, #3943).
    /// </summary>
    private async Task<ExternalAccessSwitchOutcome> OwnerGoAsync(
        ExternalAccessSwitchTarget target, string notFresh, IReadOnlyList<string> recordSets, int securedColumns,
        bool flaggedThisRun, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(target, ExternalAccessSwitches.OwnerGoSettings, cancellationToken).ConfigureAwait(false);
        if (read is AppServiceSettingsReadResult.Failure readFailure)
        {
            return new ExternalAccessSwitchOutcome.Refused(GuestExternalFlagRejectionCodes.SwitchSettingsReadFailed,
                $"The stamp is not proven fresh ({notFresh}) and its external-access settings could not be read: " +
                $"{readFailure.Diagnostic} Nothing was written.");
        }
        var slots = ((AppServiceSettingsReadResult.Read)read).Slots;
        var switchesOwed = NotOnBothSlots(slots, ExternalAccessSwitches.WrittenByL2, ExternalAccessSwitches.IsOn);
        var step8On = NotOnBothSlots(slots, [ExternalAccessSwitches.Step8Setting], ExternalAccessSwitches.IsOn).Count == 0;
        var step8Required = flaggedThisRun;
        IReadOnlyList<string> owed = step8Required && !step8On
            ? [.. switchesOwed, ExternalAccessSwitches.Step8Setting]
            : switchesOwed;
        if (owed.Count == 0)
        {
            _logger.LogInformation(
                "H11b: stamp not proven fresh; the three switches are on (step 8 on={Step8On}, required={Step8Required}). Nothing written.",
                step8On, step8Required);
            return new ExternalAccessSwitchOutcome.OwnerGoComplete(new
            {
                outcome = "owner-go-complete",
                notFresh,
                businessRecordTables = recordSets,
                settingsOn = ExternalAccessSwitches.WrittenByL2,
                step8Setting = ExternalAccessSwitches.Step8Setting,
                step8On,
                step8Required,
                step8Reason = step8Required
                    ? "this run flagged a user external on a stamp that is not proven fresh (#3943): step 8 is required on"
                    : "no user was newly flagged in this run: §7.7 step 8 lets the stamp leave it off until #3861",
                accessMarkerColumnsSecured = securedColumns,
                switchesWritten = 0,
            });
        }

        _logger.LogWarning(
            "H11b switch write held at the owner-go gate: stamp not proven fresh; settingsOwed={Owed} count={Count} step8Required={Step8Required}",
            string.Join(",", owed), owed.Count, step8Required);
        return new ExternalAccessSwitchOutcome.Gate(GuestExternalFlagGates.SwitchesOwnerGo, new
        {
            notFresh,
            businessRecordTables = recordSets,
            settingsOwed = owed,
            settingsOwedCount = owed.Count,
            step8Required,
            step8Reason = step8Required
                ? "this run flagged a user external on a stamp that is not proven fresh: §7.7 step 8 must be on (a later flag on " +
                  "an existing stamp; #3943 known limit)"
                : "no user was newly flagged in this run: step 8 is not required for this gate (§7.7 step 8, until #3861)",
            accessMarkerColumnsSecured = securedColumns,
            switchesWritten = 0,
            remedy = ExternalAccessSwitches.OwnerGoRemedy,
        });
    }

    private Task<AppServiceSettingsReadResult> ReadAsync(
        ExternalAccessSwitchTarget target, IReadOnlyList<string> names, CancellationToken cancellationToken)
        => _reader.ReadAsync(
            new AppServiceSettingsReadRequest(target.SubscriptionId, target.ResourceGroupName, target.AppServiceName, names),
            cancellationToken);

    /// <summary>The names that are not accepted on BOTH slots (a slot missing from the read counts as not accepted).</summary>
    internal static IReadOnlyList<string> NotOnBothSlots(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> slots,
        IReadOnlyList<string> names,
        Func<string?, bool> accepted)
    {
        string[] required = [ArmAppServiceSettingsWriter.ProductionSlotName, ArmAppServiceSettingsWriter.StagingSlotName];
        return names.Where(name => required.Any(slot =>
                !slots.TryGetValue(slot, out var values) || !accepted(values.TryGetValue(name, out var v) ? v : null)))
            .ToList();
    }
}
