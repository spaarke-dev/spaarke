using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b1; coordinator decision 1, 2026-12-11): the ONE writer of <c>sprk_ipwizardrun</c>, the row of
/// one family wizard commit run and the commit's audit anchor (uac-r2 037b condition 1). It writes as the application
/// (<see cref="IGenericEntityService"/>); the IP roles hold Read only on the table, and the registry refuses every generic create,
/// update and delete of it (<c>RecordTableRules</c>, <c>CreatedOnlyByItsWriter</c>). Data-model doc: docs/data-model/sprk_ipwizardrun.md.
/// </summary>
/// <remarks>
/// <para><b>Binding (uac-r2 2026-12-11, run-binding).</b> A run row binds to (family, run id), never to a person. The run id is the
/// table's alternate key, so one id names one row in the environment. <see cref="StartAsync"/> on an id that already has a row answers
/// <see cref="IpWizardRunStartOutcome.Existing"/> only when the family, the basis right, the action and the validated inputs are the
/// row's own; anything else is <see cref="IpWizardRunStartOutcome.NotBindable"/>, one outcome with no reason, which the commit turns
/// into its generic refusal. The person is NOT compared: a completer (another user) reaches the same row, and the commit checks that
/// person fresh, as themselves, before it calls this writer (b2). Whether a run id is one the server knows (minted by the server, or
/// an engine run the server recorded) is the commit's check, made before the first write; this writer only refuses an empty id.</para>
/// <para><b>What the caller cannot set.</b> The requester (stamped as the creator person by the owner answer) and the completer are the server-resolved callers the commit passes; the inputs
/// hash is computed here from the inputs, never taken from a request. Status, counts and members change only through
/// <see cref="UpdateProgressAsync"/>, conditional on the row version read, so two completions never overwrite each other.</para>
/// <para><b>Owner.</b> The resolver answers for the row as a child of its family (<see cref="RecordOwnershipContext.ForChild"/>: the
/// basis right is a citation and the users are not parents), so a run of a walled family is owned by the Secure Record Owners team. A
/// refused owner writes nothing (<see cref="IpWizardRunStartOutcome.OwnerRefused"/>).</para>
/// <para><b>Logs.</b> Ids, counts and outcome codes only: never inputs, members, titles or numbers (NFR-04, ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: nothing holds a wizard run (<c>sprk_importbatch</c> is
/// onboarding's batch; the Decision Record is written only when the run is final). (2) Extension: a column on the family cannot hold
/// several runs over time, and the generic create refuses a writer-only table. (3) Cost of doing nothing: uac-r2's binding 037b
/// condition 1 (audit anchor, re-derivation from the row, re-drive) and the rules engine's linksPending cannot be met.</para>
/// </remarks>
internal sealed class IpWizardRunWriter
{
    internal const string Table = "sprk_ipwizardrun";
    internal const string IdColumn = "sprk_ipwizardrunid";
    internal const string NameColumn = "sprk_name";
    internal const string RunIdColumn = "sprk_runid";
    internal const string FamilyColumn = IpFamilyInvariant.StampColumn;
    internal const string BasisRightColumn = "sprk_basisrightid";
    internal const string ActionColumn = "sprk_action";
    /// <summary>The starter: the standard creator-person column, stamped by <see cref="RecordOwnerResolution.ApplyTo"/> (task 146 c1-r1).</summary>
    internal const string RequestedByColumn = RecordCreatorPerson.Column;
    internal const string CompletedByColumn = "sprk_completedbyid";
    internal const string InputsColumn = "sprk_inputs";
    internal const string InputsHashColumn = "sprk_inputshash";
    internal const string MembersColumn = "sprk_members";
    internal const string MemberCountColumn = "sprk_membercount";
    internal const string CreatedCountColumn = "sprk_createdcount";
    internal const string StatusColumn = "sprk_status";
    internal const string StatusReasonColumn = "sprk_statusreason";
    internal const string LinksPendingColumn = "sprk_linkspending";
    internal const string AttemptsColumn = "sprk_attempts";
    internal const string RedriveCountColumn = "sprk_redrivecount";
    internal const string CompletedOnColumn = "sprk_completedon";

    /// <summary>Every column this writer writes (besides the owner). The schema script's specification holds exactly these (Pester pin).</summary>
    internal static readonly IReadOnlyList<string> WrittenColumns =
    [
        RunIdColumn, FamilyColumn, BasisRightColumn, ActionColumn, RequestedByColumn, CompletedByColumn, InputsColumn, InputsHashColumn,
        MembersColumn, MemberCountColumn, CreatedCountColumn, StatusColumn, StatusReasonColumn, LinksPendingColumn, AttemptsColumn,
        RedriveCountColumn, CompletedOnColumn,
    ];

    /// <summary>The longest inputs or members JSON the memo columns hold.</summary>
    internal const int MaxJsonLength = 100_000;

    /// <summary>The most members one run holds (the wizard's own limit, <see cref="IpFamilyWizardService.MaxMembers"/>).</summary>
    internal const int MaxMembers = IpFamilyWizardService.MaxMembers;

    private const string SystemUserTable = "systemuser";
    private const string RightTable = IpFamilyInvariant.RightTable;
    private const string RightIdColumn = "sprk_iprightid";
    private const string VersionColumn = "versionnumber";

    private static readonly Regex ReasonCode = new("^[a-z0-9_.]{1,100}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] ReadColumns = [IdColumn, VersionColumn, .. WrittenColumns];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly TimeProvider _time;
    private readonly ILogger<IpWizardRunWriter> _logger;

    public IpWizardRunWriter(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, TimeProvider time, ILogger<IpWizardRunWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // =====================================================================================
    // Start: the row before the first member right
    // =====================================================================================

    /// <summary>The refusal code of an owner answer that is not a refusal but names no owning team (Unchanged, or Owned with no team).</summary>
    internal const string OwnerNotNamedCode = "record_owner_not_named";

    /// <summary>
    /// Writes the run's row (status Started), or finds the row the same run id already has. Returns
    /// <see cref="IpWizardRunStartOutcome.Created"/> with the new row, <see cref="IpWizardRunStartOutcome.Existing"/> when the id's
    /// row is bound to the same family, basis right, action and inputs (a retry or a completion), and
    /// <see cref="IpWizardRunStartOutcome.NotBindable"/> otherwise, with nothing written. Reads and writes as the application: call it
    /// only after the commit's caller checks.
    /// </summary>
    /// <exception cref="ArgumentException">The start is malformed, or <paramref name="inputs"/> is not the inputs <paramref name="run"/> was
    /// bound with (another hash).</exception>
    /// <remarks>Task 037b (b2b; uac-r2 b1+b2a pass 2, K4): THE start. It takes only a run the binding bound (<see cref="IpWizardBoundRun"/>,
    /// minted by <see cref="IpWizardRunBinding"/> after its gate) and the ONE factory's canonical inputs with their hash
    /// (<see cref="IpWizardRunInputs.InputsHash.Canonical.Of"/>), never a raw run id, action or JSON; the row's hash is therefore the bind's.
    /// The starter is the caller the gate resolved.</remarks>
    internal Task<IpWizardRunStartResult> StartAsync(
        IpWizardBoundRun run, IpWizardRunInputs.InputsHash.Canonical inputs, int memberCount, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(inputs);
        if (!string.Equals(inputs.Hash.Value, run.InputsHash.Value, StringComparison.Ordinal))
            throw new ArgumentException("The inputs are not the inputs the run was bound with.", nameof(inputs));
        return StartRowAsync(new IpWizardRunStart(run.RunId, run.FamilyId, run.BasisRightId, run.Action, run.CallerId, inputs.Json, memberCount), ct);
    }

    /// <summary>
    /// <see cref="StartAsync"/>'s body over its validated shape. Referenced only by this writer (pinned by <c>IpWizardRunBindingGuardTests</c>):
    /// no BFF code starts a run from a raw id, action or JSON. The writer's own tests drive it directly.
    /// </summary>
    /// <exception cref="ArgumentException">The start is malformed (an empty id, an unknown action, inputs that are not a JSON object).</exception>
    internal async Task<IpWizardRunStartResult> StartRowAsync(IpWizardRunStart start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        Validate(start);
        var hash = InputsHashOf(start.InputsJson);

        var existing = await FindAsync(start.RunId, ct).ConfigureAwait(false);
        if (existing is not null)
            return Bind(existing, start, hash);

        var row = new Entity(Table)
        {
            [NameColumn] = NameOf(start.RunId),
            [RunIdColumn] = start.RunId.ToString("D"),
            [FamilyColumn] = new EntityReference(IpFamilyInvariant.FamilyTable, start.FamilyId),
            [ActionColumn] = start.Action,
            [InputsColumn] = start.InputsJson,
            [InputsHashColumn] = hash,
            [MemberCountColumn] = start.MemberCount,
            [CreatedCountColumn] = 0,
            [StatusColumn] = new OptionSetValue((int)IpWizardRunStatus.Started),
            [LinksPendingColumn] = false,
            [AttemptsColumn] = 0,
            [RedriveCountColumn] = 0,
        };
        if (start.BasisRightId is { } basis)
        {
            // uac-r2 b1 review F4-1: the basis right must belong to the run's family. The resolver's citation entry for sprk_basisrightid
            // (RecordOwnershipResolver.CitationLookups) leaves it out of filing on that assumption. Read as the application; a right of
            // another family, or none, is the one NotBindable outcome, with nothing written.
            if (!await BasisBelongsToFamilyAsync(basis, start.FamilyId, ct).ConfigureAwait(false))
            {
                _logger.LogWarning("IP wizard run id not bindable | Run: {RunRef} | FamilyId: {FamilyId}", IpWizardRunTokenProtector.RunReference(start.RunId), start.FamilyId);
                return new IpWizardRunStartResult(IpWizardRunStartOutcome.NotBindable, null, null);
            }

            row[BasisRightColumn] = new EntityReference(RightTable, basis);
        }

        // The starter is RequestedBy: ApplyTo stamps it as sprk_createdbyperson (task 146 c1-r1); it decides nothing about the owner.
        var owner = await _ownership.ResolveOwnerAsync(
            RecordOwnershipContext.ForChild(row) with { RequestedBy = RecordRequester.Of(start.RequestedBy) }, ct).ConfigureAwait(false);
        // Only an answer that NAMES an owning team is written (main session 2026-12-11): a refusal, and any other non-Owned answer
        // (Unchanged, or Owned with no team), would leave the run row owned by the application user, so each is the same OwnerRefused
        // outcome (the commit's generic refusal) with nothing written.
        if (!owner.IsOwned)
        {
            var code = owner.IsRefused ? owner.RefusalCode : OwnerNotNamedCode;
            _logger.LogWarning("IP wizard run not started: no owner | Run: {RunRef} | FamilyId: {FamilyId} | Code: {RefusalCode}",
                IpWizardRunTokenProtector.RunReference(start.RunId), start.FamilyId, code);
            return new IpWizardRunStartResult(IpWizardRunStartOutcome.OwnerRefused, null, code);
        }
        owner.ApplyTo(row);

        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DataverseServiceClientImpl.IsAlternateKeyDuplicate(ex))
        {
            // Another request started the same run id first: bind to its row exactly as if it had been read above.
            var raced = await FindAsync(start.RunId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The wizard run's key was taken, but its row could not be read.", ex);
            return Bind(raced, start, hash);
        }

        var created = await FindAsync(start.RunId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The wizard run was written, but its row could not be read back.");
        _logger.LogInformation("IP wizard run started | Run: {RunRef} | FamilyId: {FamilyId} | Members: {MemberCount}",
            IpWizardRunTokenProtector.RunReference(start.RunId), start.FamilyId, start.MemberCount);
        return new IpWizardRunStartResult(IpWizardRunStartOutcome.Created, created, null);
    }

    /// <summary>Whether right <paramref name="basisId"/> is a right of family <paramref name="familyId"/> (its <c>sprk_familyid</c>), read as the application.</summary>
    private async Task<bool> BasisBelongsToFamilyAsync(Guid basisId, Guid familyId, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(RightIdColumn), TopCount = 1 };
        query.Criteria.AddCondition(RightIdColumn, ConditionOperator.Equal, basisId);
        query.Criteria.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, familyId);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];
        return rows.Count == 1 && rows[0].Id == basisId;
    }

    /// <summary>
    /// THE binding comparison of a run row (uac-r2 run-binding): the same family, basis right, action and inputs hash. Never the person: a
    /// completer reaches the same row. Shared with the commit's run-id rule (<see cref="IpWizardRunBinding"/>, task 037b b2a).
    /// </summary>
    internal static bool Matches(IpWizardRunRow row, Guid familyId, Guid? basisRightId, string action, string inputsHash)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.FamilyId == familyId
            && row.BasisRightId == basisRightId
            && string.Equals(row.Action, action, StringComparison.Ordinal)
            && string.Equals(row.InputsHash, inputsHash, StringComparison.Ordinal);
    }

    private IpWizardRunStartResult Bind(IpWizardRunRow existing, IpWizardRunStart start, string hash)
    {
        if (Matches(existing, start.FamilyId, start.BasisRightId, start.Action, hash))
            return new IpWizardRunStartResult(IpWizardRunStartOutcome.Existing, existing, null);

        // One outcome for another family, another basis, another action or changed inputs: the caller learns nothing about the row.
        _logger.LogWarning("IP wizard run id not bindable | Run: {RunRef} | FamilyId: {FamilyId}", IpWizardRunTokenProtector.RunReference(start.RunId), start.FamilyId);
        return new IpWizardRunStartResult(IpWizardRunStartOutcome.NotBindable, null, null);
    }

    // =====================================================================================
    // Read
    // =====================================================================================

    /// <summary>
    /// The row of <paramref name="runId"/>, or <c>null</c> when the run has none. Reads as the application: the caller decides who may
    /// see what (the commit checks the caller on the family first).
    /// </summary>
    internal async Task<IpWizardRunRow?> FindAsync(Guid runId, CancellationToken ct)
    {
        if (runId == Guid.Empty)
            return null;
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(ReadColumns), TopCount = 2 };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId.ToString("D"));
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];
        return rows.Count switch
        {
            0 => null,
            1 => RowOf(rows[0]),
            _ => throw new InvalidOperationException("Two wizard run rows hold one run id; the alternate key is missing."),
        };
    }

    /// <summary>
    /// Task 037b (K-b2b-1, uac-r2 b2b pass 1 K2): for the commit whose <see cref="UpdateProgressAsync"/> lost the row-version race. The
    /// writer re-reads the row; when <paramref name="progress"/> is Completing (that commit settled every member) and the row is Started or
    /// Failed (a faulted submit won the race), it writes that progress over the re-read row, so the run never stays Failed while every member
    /// exists; a Completing or Completed row, and a non-Completing progress, are left as they are. Returns the run's status afterwards, or
    /// <see cref="IpWizardRunStatus.Unknown"/> when the run has no row: the status only, never row content (uac-r2 b1 review K2). Pinned to
    /// the commit (<c>IpWizardRunBindingGuardTests</c>).
    /// </summary>
    internal async Task<IpWizardRunStatus> SettleAfterConflictAsync(Guid runId, IpWizardRunProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var stored = await FindAsync(runId, ct).ConfigureAwait(false);
            if (stored is null)
                return IpWizardRunStatus.Unknown;
            if (progress.Status != IpWizardRunStatus.Completing || stored.Status is not (IpWizardRunStatus.Started or IpWizardRunStatus.Failed))
                return stored.Status;
            try
            {
                await UpdateProgressAsync(stored, progress with { Attempts = Math.Max(progress.Attempts, stored.Attempts + 1), StatusReason = null }, ct)
                    .ConfigureAwait(false);
                return IpWizardRunStatus.Completing;
            }
            catch (DBConcurrencyException)
            {
                // Moved again under us: re-read and decide again.
            }
        }

        return (await FindAsync(runId, ct).ConfigureAwait(false))?.Status ?? IpWizardRunStatus.Unknown;
    }

    // =====================================================================================
    // Progress: members, counts, status and the completer
    // =====================================================================================

    /// <summary>
    /// Writes the run's progress onto the row as <paramref name="run"/> read it, conditional on its row version (nothing is written when
    /// the row changed since: <see cref="DBConcurrencyException"/>). A Completed run is final and never changes; a completer is set once
    /// and never replaced by another person.
    /// </summary>
    /// <returns>Task 037b b3b (uac-r2 b3b pass 1, F3 row provenance): the row as written, built here from this writer's own read of the row and
    /// the columns it wrote; its <see cref="IpWizardRunRow.RowVersion"/> is <c>null</c> (the version Dataverse gave the write is not read
    /// back), so it cannot be handed back to this method. Every other value (the requester, the family, the run key, the inputs) is the
    /// stored row's, never the caller's.</returns>
    /// <exception cref="ArgumentException">The progress is malformed.</exception>
    /// <exception cref="InvalidOperationException">The run is Completed.</exception>
    /// <exception cref="DBConcurrencyException">The row changed since <paramref name="run"/> was read.</exception>
    internal async Task<IpWizardRunRow> UpdateProgressAsync(IpWizardRunRow run, IpWizardRunProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(progress);
        if (string.IsNullOrEmpty(run.RowVersion))
            throw new ArgumentException("The run row was read without its row version.", nameof(run));

        // uac-r2 pass 2 (K1): decide from the writer's own read of the row, never from the row the caller passes (a forged or stale row
        // cannot reopen a Completed run or name another row). The caller's row version still guards the write: a row changed since it was
        // read is the same DBConcurrencyException as a conditional update that lost.
        var stored = await FindAsync(run.RunId, ct).ConfigureAwait(false);
        if (stored is null || stored.RowId != run.RowId)
            throw new InvalidOperationException("The wizard run's row could not be read back.");
        // K-b2b-1: a row another request moved on since it was read (Completed included) is the concurrency conflict, so the caller re-reads
        // the run's real state; a Completed row read as Completed is refused as final.
        if (!string.Equals(stored.RowVersion, run.RowVersion, StringComparison.Ordinal))
            throw new DBConcurrencyException("The wizard run's row changed since it was read.");
        if (stored.Status == IpWizardRunStatus.Completed)
            throw new InvalidOperationException("A completed wizard run is final.");
        if (progress.CompletedBy == Guid.Empty)
            throw new ArgumentException("The completer is empty.", nameof(progress));
        if (progress.Status == IpWizardRunStatus.Unknown || !Enum.IsDefined(progress.Status))
            throw new ArgumentException("The status is not a run status.", nameof(progress));
        if (progress.CreatedCount < 0 || progress.CreatedCount > stored.MemberCount)
            throw new ArgumentException("The created count is outside the run's members.", nameof(progress));
        if (progress.Attempts < stored.Attempts)
            throw new ArgumentException("The attempt count never goes down.", nameof(progress));
        if (progress.StatusReason is { } reason && !ReasonCode.IsMatch(reason))
            throw new ArgumentException("The status reason is not a reason code.", nameof(progress));
        if (progress.MembersJson is { } members)
            RequireJson(members, JsonValueKind.Array, "members");

        var fields = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue((int)progress.Status),
            [CreatedCountColumn] = progress.CreatedCount,
            [LinksPendingColumn] = progress.LinksPending,
            [AttemptsColumn] = progress.Attempts,
            [StatusReasonColumn] = (object?)progress.StatusReason ?? DBNull.Value,
        };
        if (progress.MembersJson is { } json)
            fields[MembersColumn] = json;
        // uac-r2 pass 2 (F4-a): the completer is stamped only when the run reaches Completed, and only when that person is not the starter.
        // uac-r2 b2c pass 1 (F4-1, ruling c; no new column): before Completed, sprk_completedbyid holds the PENDING completer, the first
        // non-starter a progress named (a person who completed a run another person started); it is the completer only once the run is
        // Completed (with sprk_completedon), when this writer stamps it. A later person never replaces it (a stalled Completing run retried by
        // a third person keeps the first). A Completed progress with no pending completer stamps the one it names, if not the starter; one
        // that names none (the b3 job, an older run, the engine path) stamps none: never a guess.
        // Pass 1 rulings, round 2 (K2): a Failed progress never records a completer (the completer of a run it fails is nobody's to name).
        var completer = stored.StoredCompleter
                        ?? (progress.Status != IpWizardRunStatus.Failed && progress.CompletedBy is { } by && by != stored.RequestedBy ? by : null);
        var writesCompleter = completer is not null && (stored.StoredCompleter is null || progress.Status == IpWizardRunStatus.Completed);
        if (writesCompleter)
            fields[CompletedByColumn] = new EntityReference(SystemUserTable, completer!.Value);
        DateTime? completedOn = progress.Status == IpWizardRunStatus.Completed ? _time.GetUtcNow().UtcDateTime : null;
        if (completedOn is { } on)
            fields[CompletedOnColumn] = on;

        await _entities.UpdateIfRowVersionMatchesAsync(Table, stored.RowId, stored.RowVersion!, fields, ct).ConfigureAwait(false);
        _logger.LogInformation("IP wizard run progress | Run: {RunRef} | Status: {Status} | Created: {CreatedCount}/{MemberCount}",
            IpWizardRunTokenProtector.RunReference(stored.RunId), progress.Status, progress.CreatedCount, stored.MemberCount);

        // The row as written: this writer's own read with exactly the columns above applied (the version is not read back).
        return stored with
        {
            Status = progress.Status,
            CreatedCount = progress.CreatedCount,
            LinksPending = progress.LinksPending,
            Attempts = progress.Attempts,
            StatusReason = progress.StatusReason,
            MembersJson = progress.MembersJson ?? stored.MembersJson,
            StoredCompleter = writesCompleter ? completer : stored.StoredCompleter,
            CompletedOn = completedOn ?? stored.CompletedOn,
            RowVersion = null,
        };
    }

    // =====================================================================================
    // Shapes
    // =====================================================================================

    /// <summary>The SHA-256 of the inputs as stored (lower-case hex). The commit stores canonical JSON, so equal inputs hash equal.</summary>
    internal static string InputsHashOf(string inputsJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(inputsJson)));

    /// <summary>The row's primary name: the run id only (no title, name or number, ADR-015).</summary>
    internal static string NameOf(Guid runId) => $"Wizard run {runId:D}";

    private static void Validate(IpWizardRunStart start)
    {
        if (start.RunId == Guid.Empty)
            throw new ArgumentException("The run id is empty.", nameof(start));
        if (start.FamilyId == Guid.Empty)
            throw new ArgumentException("The family is empty.", nameof(start));
        if (start.RequestedBy == Guid.Empty)
            throw new ArgumentException("The requesting user is empty.", nameof(start));
        if (start.BasisRightId == Guid.Empty)
            throw new ArgumentException("The basis right is empty; leave it unset when there is none.", nameof(start));
        if (!IpWizardActionMap.TryGet(start.Action, out _))
            throw new ArgumentException("The action is not a wizard action.", nameof(start));
        if (start.MemberCount < 1 || start.MemberCount > MaxMembers)
            throw new ArgumentException("The member count is outside 1 to the wizard's limit.", nameof(start));
        RequireJson(start.InputsJson, JsonValueKind.Object, "inputs");
    }

    private static void RequireJson(string json, JsonValueKind kind, string what)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxJsonLength)
            throw new ArgumentException($"The {what} are empty or longer than the column holds.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != kind)
                throw new ArgumentException($"The {what} are not a JSON {kind.ToString().ToLowerInvariant()}.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The {what} are not JSON.", ex);
        }
    }

    private static IpWizardRunRow RowOf(Entity e)
    {
        Guid? Ref(string column) => e.GetAttributeValue<EntityReference>(column)?.Id;
        var runText = e.GetAttributeValue<string>(RunIdColumn);
        var status = e.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        return new IpWizardRunRow(
            RowId: e.Id,
            RunId: Guid.TryParse(runText, out var runId) ? runId : Guid.Empty,
            FamilyId: Ref(FamilyColumn) ?? Guid.Empty,
            BasisRightId: Ref(BasisRightColumn),
            Action: e.GetAttributeValue<string>(ActionColumn) ?? string.Empty,
            RequestedBy: Ref(RequestedByColumn) ?? Guid.Empty,
            StoredCompleter: Ref(CompletedByColumn),
            InputsJson: e.GetAttributeValue<string>(InputsColumn) ?? string.Empty,
            InputsHash: e.GetAttributeValue<string>(InputsHashColumn) ?? string.Empty,
            MembersJson: e.GetAttributeValue<string>(MembersColumn),
            MemberCount: e.GetAttributeValue<int?>(MemberCountColumn) ?? 0,
            CreatedCount: e.GetAttributeValue<int?>(CreatedCountColumn) ?? 0,
            Status: status is { } s && Enum.IsDefined(typeof(IpWizardRunStatus), s) ? (IpWizardRunStatus)s : IpWizardRunStatus.Unknown,
            StatusReason: e.GetAttributeValue<string>(StatusReasonColumn),
            LinksPending: e.GetAttributeValue<bool?>(LinksPendingColumn) ?? false,
            Attempts: e.GetAttributeValue<int?>(AttemptsColumn) ?? 0,
            RedriveCount: e.GetAttributeValue<int?>(RedriveCountColumn) ?? 0,
            CompletedOn: e.GetAttributeValue<DateTime?>(CompletedOnColumn),
            RowVersion: e.RowVersion ?? e.GetAttributeValue<long?>(VersionColumn)?.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            RequestedByTable = e.GetAttributeValue<EntityReference>(RequestedByColumn)?.LogicalName,
        };
    }
}

/// <summary>
/// Task 037b (b1): a wizard run's status, the values of the <c>sprk_status</c> choice (Set-IpWizardRunSchema.ps1: 100000000 + the label's
/// index; the Pester suite pins the order). <see cref="Unknown"/> is never written: it marks a row whose value this build does not know.
/// </summary>
internal enum IpWizardRunStatus
{
    Unknown = 0,
    Started = 100000000,
    Completing = 100000001,
    Completed = 100000002,
    Failed = 100000003,
}

/// <summary>Task 037b (b1): what a commit starts a run with. Every value is the server's: the commit validated the inputs and resolved the caller.</summary>
/// <param name="RunId">A run id the server knows (minted by it, or an engine run it recorded): the commit's check.</param>
/// <param name="InputsJson">The validated inputs as canonical JSON (an object: ids, codes and dates only).</param>
internal sealed record IpWizardRunStart(
    Guid RunId, Guid FamilyId, Guid? BasisRightId, string Action, Guid RequestedBy, string InputsJson, int MemberCount);

/// <summary>Task 037b (b1): what <see cref="IpWizardRunWriter.StartAsync"/> did.</summary>
internal enum IpWizardRunStartOutcome
{
    /// <summary>The row was written (status Started).</summary>
    Created,

    /// <summary>The run id's row is bound to the same family, basis right, action and inputs: a retry or a completion.</summary>
    Existing,

    /// <summary>The run id's row is bound to something else: nothing written, no reason given (the commit's generic refusal).</summary>
    NotBindable,

    /// <summary>The resolver refused an owner: nothing written.</summary>
    OwnerRefused,
}

/// <summary>Task 037b (b1): <see cref="IpWizardRunWriter.StartAsync"/>'s answer; <paramref name="Run"/> is set for Created and Existing only.</summary>
internal sealed record IpWizardRunStartResult(IpWizardRunStartOutcome Outcome, IpWizardRunRow? Run, string? OwnerRefusalCode);

/// <summary>Task 037b (b1): a wizard run row as read (as the application).</summary>
/// <remarks><para><c>StoredCompleter</c> is <c>sprk_completedbyid</c> as stored (uac-r2 b2c pass 1, F4-1, ruling c): while <c>Status</c> is
/// not Completed, the PENDING completer (the first person other than the starter whose completion progress was recorded); once Completed, the
/// completer. Only <see cref="IpWizardRunWriter"/> reads it, to keep the pending completer and stamp it at Completed.</para>
/// <para><see cref="CompletedBy"/> is the completer every other reader sees (pass 1 rulings, round 2): the stored value only when the run is
/// Completed, otherwise <c>null</c>, so a pending completer is never shown as the completer (the b3 Decision Record names a completer only
/// from a Completed run).</para></remarks>
internal sealed record IpWizardRunRow(
    Guid RowId, Guid RunId, Guid FamilyId, Guid? BasisRightId, string Action, Guid RequestedBy, Guid? StoredCompleter, string InputsJson,
    string InputsHash, string? MembersJson, int MemberCount, int CreatedCount, IpWizardRunStatus Status, string? StatusReason,
    bool LinksPending, int Attempts, int RedriveCount, DateTime? CompletedOn, string? RowVersion)
{
    /// <summary>The run's completer, a person other than its starter: only once the run is Completed; <c>null</c> before then and when nobody
    /// else completed it (uac-r2 b2c pass 1 rulings, round 2: the column is read as the completer only at Completed).</summary>
    public Guid? CompletedBy => Status == IpWizardRunStatus.Completed ? StoredCompleter : null;

    /// <summary>The table the stored <see cref="RequestedBy"/> reference names (<c>systemuser</c> on a row this writer started); <c>null</c>
    /// when the row records no requester. Task 037b b3a: the run job's link writer stamps the requester only when it is a systemuser.</summary>
    public string? RequestedByTable { get; init; }
}

/// <summary>
/// Task 037b (b1): the progress of a run. <paramref name="MembersJson"/> (a JSON array; null keeps the stored list) holds per member its
/// index, member key, right id, status, refusal code and links-pending flag; <paramref name="CompletedBy"/> is the server-resolved user who
/// completed a run another user started: kept on the row as the pending completer by the first progress that names one (never a Failed
/// progress), stamped as the completer only when the run reaches Completed, never replaced (uac-r2 b2c pass 1, F4-1).
/// </summary>
internal sealed record IpWizardRunProgress(
    IpWizardRunStatus Status, int CreatedCount, string? MembersJson, bool LinksPending, int Attempts, string? StatusReason = null,
    Guid? CompletedBy = null);
