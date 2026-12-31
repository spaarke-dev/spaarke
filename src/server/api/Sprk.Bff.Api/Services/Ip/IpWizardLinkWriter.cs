using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3a (uac-r2 b3a ruling 1): THE fixed-body, app-only writer of a family wizard run's priority links
/// (<c>sprk_iprightlink</c>), the one member of the run job's pinned writer family. A completed run raises no creating Action or rules trigger in R1
/// (wizard members are Planned, with no base date), so no creating-Action writer joins it here; the Action comes from task 062 when the right gets
/// its filing or entry date (owner decision 2026-12-15). Its only caller is
/// the run-completion job (<see cref="IpWizardRunCompletionJobHandler"/>), pinned by <c>IpWizardRunJobWriterGuardTests</c>.
/// </summary>
/// <remarks>
/// <para><b>Every id from the run row (ruling 1a).</b> The writer takes the run row as the run writer read it and the member right ids the job
/// chose. It writes links only FROM a right of this run (one application read of the family's rights under the run key: a right that is not
/// one is a coded drop) and only TO the targets the row records: the basis right for a Paris filing (the composition's one claim), otherwise
/// the carried claims of the row's canonical inputs (<see cref="IpWizardRunInputs.Read"/>; ruling 2), never anything from job input. Every link
/// is of type PRIORITY (the one link type it resolves, by code, as reference data), claimed, and filed under the run's family.</para>
/// <para><b>Fixed body.</b> Name, from-right, to-right or outside office, number (with the BFF's normalised number) and date, link type,
/// claimed, family stamp, and the owner the resolver answers (ruling 1d: <see cref="RecordOwnershipContext.ForChild"/>, the same question as a
/// caller-made link, so a Secure family's link is the Secure owners'). No access, landing or writer-only column. The link rules' pure core
/// (<see cref="IpLinks.Shape"/>: a target that is complete and is not the from-right) runs on the row as written; a refusal is a coded drop.</para>
/// <para><b>Idempotent per run key (ruling 1c).</b> Each link's id is derived from (run, from-right, target), and a create with an id that is
/// taken fails (a create never overwrites). On any failed create the writer reads the row at that id as the application: a row the BFF's own
/// identity created (<c>createdby</c> = <see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>, the 407b D3 rule) with this link's
/// from-right, type and target is done; any other row is the coded, counted drop <see cref="IdTakenCode"/>, left untouched and never read into
/// an answer; no row at all is the create's own fault, thrown for the job's retry.</para>
/// <para><b>Carried targets (ruling 2a, 2b).</b> A carried target right that no longer exists is skipped (<see cref="TargetGoneCode"/>), never
/// re-resolved; an outside filing is written as the committer's composition recorded it, with no lookup.</para>
/// <para><b>Logs (ruling 1e).</b> Run reference, ids, counts and codes only; never an outside number or a title.</para>
/// <para><b>Who the link was made for (owner-approved column; uac-r2 ruling).</b> Every link records the run's requester in
/// <c>sprk_createdbyperson</c>: <see cref="RecordOwnershipContext.RequestedBy"/> is the requester of the run row the job re-read
/// (<see cref="RequesterOf"/>), never the job message, the BFF identity or the completer, and <see cref="RecordOwnerResolution.ApplyTo"/>
/// stamps it (<c>sprk_iprightlink</c> is a stamped child table). A row with no requester, or one that is not a systemuser, is refused
/// before anything is written (<see cref="NoRequesterCode"/>). The column is provenance only (uac-r2 condition c,
/// <see cref="RecordCreatorPerson.ProvenanceOnlyTables"/>): nothing reads it for access.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreationService</c> (the caller's link create, with the IP link
/// rules) and its system principal. (2) Extension: the job has no caller, and a new <c>RecordCreationPrincipal.ForSystem()</c> caller is not
/// allowed while #4107 is open (system creates skip some caller-path refusals); uac-r2 ruled a fixed-body writer pinned to the job instead.
/// (3) Cost of doing nothing: a Completing run's priority links are never written, so its members stay links-pending and the rules engine
/// never evaluates them (uac-r2 037b condition 2; rules engine links window, option a).</para>
/// </remarks>
internal sealed class IpWizardLinkWriter
{
    // A literal (= IpLinks.LinkTable, pinned by IpWizardRunCompletionJobTests): the create censuses read the table from the source text.
    internal const string Table = "sprk_iprightlink";
    internal const string IdColumn = "sprk_iprightlinkid";
    internal const string NameColumn = "sprk_name";
    internal const string ClaimedColumn = "sprk_claimed";
    internal const string FamilyColumn = IpFamilyInvariant.StampColumn;
    internal const string CreatedByColumn = "createdby";

    /// <summary>The link's primary name: fixed text (no title, number or name, ADR-015).</summary>
    internal const string LinkName = "Priority claim (family wizard)";

    /// <summary>The row at a link's id is not this writer's link (another identity created it, or another link holds it): left untouched.</summary>
    internal const string IdTakenCode = "ip_wizard_link.id_taken";

    /// <summary>A carried target right no longer exists: the claim is skipped, never re-resolved.</summary>
    internal const string TargetGoneCode = "ip_wizard_link.target_gone";

    /// <summary>The right is not a right of this run (its family and run key): nothing is written from it.</summary>
    internal const string NotARunMemberCode = "ip_wizard_link.not_a_run_member";

    /// <summary>The link the row records is not a complete link (<see cref="IpLinks.Shape"/>): nothing written.</summary>
    internal const string ShapeRefusedCode = "ip_wizard_link.shape_refused";

    /// <summary>A Paris run with no basis right: nothing to claim.</summary>
    internal const string NoBasisCode = "ip_wizard_link.no_basis";

    /// <summary>The run's inputs predate version 2 and record no carried claims: none is written (coded, not guessed; ruling 2).</summary>
    internal const string CarriedNotRecordedCode = "ip_wizard_link.carried_not_recorded";

    /// <summary>The run row records no requester, or one that is not a single systemuser: no link is written (the job refuses the run).</summary>
    internal const string NoRequesterCode = "ip_wizard_link.no_requester";

    private const string RightTable = IpFamilyInvariant.RightTable;
    private const string RightIdColumn = "sprk_iprightid";
    private const string FilingBatchColumn = "sprk_filingbatchid";
    private const string LinkTypeIdColumn = "sprk_iplinktype_refid";

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorAfterWriteRestamp _restamp;
    private readonly ILogger<IpWizardLinkWriter> _logger;

    /// <param name="restamp">#4948: the shared step after each create.</param>
    public IpWizardLinkWriter(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, CoreAncestorAfterWriteRestamp restamp,
        ILogger<IpWizardLinkWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Writes the priority links of the run's members <paramref name="memberRightIds"/>: per member, the run's recorded claims. Returns what was
    /// written, what was already written, and the coded drops. Throws on a fault (a read, an owner, a create whose id holds no row), for the
    /// job's retry; what it already wrote stays, and the retry finds it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The run is not Completing, its inputs are not the row's (hash), or it records no requester
    /// (<see cref="NoRequesterCode"/>).</exception>
    internal async Task<IpWizardLinkWriteResult> WriteAsync(IpWizardRunRow run, IReadOnlyList<Guid> memberRightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(memberRightIds);
        if (run.Status != IpWizardRunStatus.Completing)
            throw new InvalidOperationException("Only a Completing run's links are written.");
        var requester = RequesterOf(run)
                        ?? throw new InvalidOperationException($"The run records no requester ({NoRequesterCode}); no link is written.");
        if (!string.Equals(IpWizardRunWriter.InputsHashOf(run.InputsJson), run.InputsHash, StringComparison.Ordinal))
            throw new InvalidOperationException("The run's inputs are not the inputs its hash names.");
        if (!IpWizardActionMap.TryGet(run.Action, out var action))
            throw new InvalidOperationException("The run's action is not a wizard action.");
        var inputs = IpWizardRunInputs.Read(run.InputsJson)
                     ?? throw new InvalidOperationException("The run's inputs could not be read.");

        var written = 0;
        var already = 0;
        var dropped = new List<IpWizardLinkDrop>();

        // The run's own rights (family and run key), as the application: a member id that is not one is never linked from.
        var runRights = await RunRightIdsAsync(run, ct).ConfigureAwait(false);
        var members = new List<Guid>();
        foreach (var id in memberRightIds.Distinct())
        {
            if (runRights.Contains(id))
                members.Add(id);
            else
                dropped.Add(new IpWizardLinkDrop(id, NotARunMemberCode));
        }

        // The targets the row records: the basis right (Paris), or the carried claims (every other action).
        var targets = new List<IpWizardRunInputs.RecordedClaim>();
        if (action.PriorityToBasis)
        {
            if (run.BasisRightId is { } basis)
                targets.Add(new IpWizardRunInputs.RecordedClaim(basis, null, null, null));
            else
                dropped.AddRange(members.Select(m => new IpWizardLinkDrop(m, NoBasisCode)));
        }
        else if (inputs.Carried is { } carried)
        {
            targets.AddRange(carried);
        }
        else
        {
            dropped.AddRange(members.Select(m => new IpWizardLinkDrop(m, CarriedNotRecordedCode)));
        }

        if (members.Count > 0 && targets.Count > 0)
        {
            var linkType = await PriorityLinkTypeAsync(ct).ConfigureAwait(false);
            var existing = await ExistingRightsAsync(targets.Select(t => t.ToRightId).OfType<Guid>().Distinct().ToList(), ct).ConfigureAwait(false);
            var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            foreach (var from in members)
            {
                foreach (var target in targets)
                {
                    if (target.ToRightId is { } to && !existing.Contains(to))
                    {
                        dropped.Add(new IpWizardLinkDrop(from, TargetGoneCode));
                        continue;
                    }

                    var outcome = await WriteOneAsync(run, requester, from, target, linkType, me, ct).ConfigureAwait(false);
                    switch (outcome)
                    {
                        case null:
                            written++;
                            break;
                        case AlreadyWritten:
                            already++;
                            break;
                        default:
                            dropped.Add(new IpWizardLinkDrop(from, outcome));
                            break;
                    }
                }
            }
        }

        _logger.LogInformation("[IP-WIZARD] run links | Run: {RunRef} | Members: {Members} | Written: {Written} | Already: {Already} | Dropped: {Dropped} | Codes: {Codes}",
            IpWizardRunTokenProtector.RunReference(run.RunId), members.Count, written, already, dropped.Count,
            string.Join(",", dropped.Select(d => d.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
        return new IpWizardLinkWriteResult(written, already, dropped);
    }

    private const string AlreadyWritten = "already";

    /// <summary>
    /// The person the run's links are made for: the run row's requester (<c>sprk_createdbyperson</c> on the run), only when it is one systemuser
    /// id; <c>null</c> otherwise (<see cref="NoRequesterCode"/>). Never a fallback: not the BFF identity, not the completer.
    /// </summary>
    internal static Guid? RequesterOf(IpWizardRunRow run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.RequestedBy != Guid.Empty && string.Equals(run.RequestedByTable, RecordCreatorPerson.TargetEntity, StringComparison.Ordinal)
            ? run.RequestedBy
            : null;
    }

    /// <summary>One link: <c>null</c> when written, <see cref="AlreadyWritten"/> when this writer's row is there, otherwise a drop code.</summary>
    private async Task<string?> WriteOneAsync(
        IpWizardRunRow run, Guid requester, Guid from, IpWizardRunInputs.RecordedClaim target, Guid linkType, Guid me, CancellationToken ct)
    {
        var date = DateOf(target.OutsideDate);
        var norm = target.ToRightId is null ? IpNumberNormalizer.Normalise(target.OutsideNumber) : null;
        if (IpLinks.Shape(new IpLinkRow(from, target.ToRightId, linkType, target.ToRightId is null ? target.OutsideOfficeId : null,
                target.ToRightId is null ? target.OutsideNumber : null, target.ToRightId is null ? date : null)) is not null)
        {
            return ShapeRefusedCode;
        }

        var id = LinkIdOf(run.RunId, from, target);
        var row = new Entity(Table, id)
        {
            [NameColumn] = LinkName,
            [IpLinks.FromRightColumn] = new EntityReference(RightTable, from),
            [IpLinks.LinkTypeColumn] = new EntityReference(IpLinks.LinkTypeTable, linkType),
            [ClaimedColumn] = true,
            [FamilyColumn] = new EntityReference(IpFamilyInvariant.FamilyTable, run.FamilyId),
        };
        if (target.ToRightId is { } to)
        {
            row[IpLinks.ToRightColumn] = new EntityReference(RightTable, to);
        }
        else
        {
            row[IpLinks.OutsideOfficeColumn] = new EntityReference(IpFilingTypeReader.OfficeTable, target.OutsideOfficeId!.Value);
            row[IpLinks.OutsideNumberColumn] = target.OutsideNumber!;
            row[IpLinks.OutsideNumberNormColumn] = norm!;
            row[IpLinks.OutsideDateColumn] = date!.Value;
        }

        // Ruling 1d (D-11): the owner the resolver answers for the link as a child of its rows, as for a caller-made link. RequestedBy is the
        // run's requester (from the row): ApplyTo stamps it as sprk_createdbyperson (provenance only); it decides nothing about the owner.
        var owner = await _ownership.ResolveOwnerAsync(
            RecordOwnershipContext.ForChild(row) with { RequestedBy = RecordRequester.Of(requester) }, ct).ConfigureAwait(false);
        if (!owner.IsOwned)
            throw new RecordOwnerUnresolvedException(Table, owner);
        owner.ApplyTo(row);

        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create never overwrites: an id that is taken fails. Judge the row at the id (407b D3), as the application.
            var held = await HolderAsync(id, ct).ConfigureAwait(false);
            if (held is null)
                throw;
            var ours = held.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id == me && me != Guid.Empty
                       && held.GetAttributeValue<EntityReference>(IpLinks.FromRightColumn)?.Id == from
                       && held.GetAttributeValue<EntityReference>(IpLinks.LinkTypeColumn)?.Id == linkType
                       && held.GetAttributeValue<EntityReference>(IpLinks.ToRightColumn)?.Id == target.ToRightId
                       && (target.ToRightId is not null
                           || (held.GetAttributeValue<EntityReference>(IpLinks.OutsideOfficeColumn)?.Id == target.OutsideOfficeId
                               && string.Equals(held.GetAttributeValue<string>(IpLinks.OutsideNumberNormColumn), norm, StringComparison.Ordinal)));
            if (ours)
                return AlreadyWritten;
            _logger.LogWarning("[IP-WIZARD] run link id taken by another row; left untouched | Run: {RunRef} | Code: {Code}",
                IpWizardRunTokenProtector.RunReference(run.RunId), IdTakenCode);
            return IdTakenCode;
        }

        // #4948: a row created directly runs the same after-create step: the link carries the family its from-right is in now, also when the
        // right was moved after the run was read. Per link: two reads, and one write and one read more when the stamp differs.
        await _restamp.RestampAfterCreateAsync(Table, id, row.Attributes.Keys.ToArray(), _logger, "[IP-WIZARD] run link").ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// The link's id: derived from (run, from-right, target), so every delivery of the run job names the same row (version 8, RFC 9562).
    /// A target is a right (its id) or an outside filing (office, normalised number, date).
    /// </summary>
    internal static Guid LinkIdOf(Guid runId, Guid fromRightId, IpWizardRunInputs.RecordedClaim target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var key = target.ToRightId is { } to
            ? $"r:{to:D}"
            : $"o:{target.OutsideOfficeId:D}|{IpNumberNormalizer.Normalise(target.OutsideNumber)}|{DateOf(target.OutsideDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"ip-wizard-run-link|{runId:D}|{fromRightId:D}|{key}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    private static DateTime? DateOf(string? text) =>
        text is { Length: >= 10 } && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified)
            : null;

    private async Task<HashSet<Guid>> RunRightIdsAsync(IpWizardRunRow run, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(RightIdColumn), TopCount = IpWizardRunWriter.MaxMembers + 1 };
        query.Criteria.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, run.FamilyId);
        query.Criteria.AddCondition(FilingBatchColumn, ConditionOperator.Equal, run.RunId.ToString("D"));
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                   ?? throw new InvalidOperationException("The run's rights could not be read.");
        if (rows.Count > IpWizardRunWriter.MaxMembers)
            throw new InvalidOperationException("The run holds more rights than its members.");
        return rows.Select(r => r.Id).ToHashSet();
    }

    private async Task<Guid> PriorityLinkTypeAsync(CancellationToken ct)
    {
        var query = new QueryExpression(IpLinks.LinkTypeTable) { ColumnSet = new ColumnSet(LinkTypeIdColumn), TopCount = 2 };
        query.Criteria.AddCondition(IpLinks.LinkTypeCodeColumn, ConditionOperator.Equal, IpFamilyWizardService.PriorityLinkType);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities;
        return rows is { Count: 1 } ? rows[0].Id : throw new InvalidOperationException("The PRIORITY link type could not be read as one row.");
    }

    private async Task<HashSet<Guid>> ExistingRightsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];
        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(RightIdColumn) };
        query.Criteria.AddCondition(RightIdColumn, ConditionOperator.In, ids.Cast<object>().ToArray());
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                   ?? throw new InvalidOperationException("The carried targets could not be read.");
        return rows.Select(r => r.Id).ToHashSet();
    }

    private async Task<Entity?> HolderAsync(Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(CreatedByColumn, IpLinks.FromRightColumn, IpLinks.ToRightColumn, IpLinks.LinkTypeColumn,
                IpLinks.OutsideOfficeColumn, IpLinks.OutsideNumberNormColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, id);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
    }
}

/// <summary>Task 037b b3a: one link the run's link writer did not write, and why (a code; never content).</summary>
internal sealed record IpWizardLinkDrop(Guid MemberRightId, string Code);

/// <summary>Task 037b b3a: what <see cref="IpWizardLinkWriter.WriteAsync"/> did: links written now, links found already written by it, and the coded drops.</summary>
internal sealed record IpWizardLinkWriteResult(int Written, int AlreadyWritten, IReadOnlyList<IpWizardLinkDrop> Dropped);
