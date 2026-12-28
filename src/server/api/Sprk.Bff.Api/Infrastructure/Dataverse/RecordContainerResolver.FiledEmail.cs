using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.Dataverse;

// word-add-in-r1 task 172, slice 1: where a FILED email's files belong when nothing above it is secure. Its own file by reason to
// change (CLAUDE.md §11.5); the secure walk, which always runs first, is unchanged in RecordContainerResolver.cs.
public sealed partial class RecordContainerResolver
{
    private const string CreatedOnColumn = "createdon";

    /// <summary><c>Communication:FiledEmailContainerSince</c>; <see langword="null"/> = off.</summary>
    private readonly DateTime? _filedEmailContainerSince;

    /// <summary>The column probe of the Access Permission walk. Without it no level can be told, so no email is preferred.</summary>
    private readonly CoreAncestorResolver? _coreAncestors;

    /// <summary>
    /// The container of the record an email is filed to, for the FIRST write of its files; <see langword="null"/> = the shared email
    /// archive. The caller has already asked the secure walk about the communication, and it answered ordinary.
    /// </summary>
    /// <remarks>
    /// Given only when <c>Communication:FiledEmailContainerSince</c> is set, the communication is an Email (not a Message) created on or
    /// after it, its filing is Resolved with a governing record that owns content, that record has a container, and no Access
    /// Permission but Standard applies (<see cref="IsNarrowedAsync"/>). A record that answers secure gives its own container. A
    /// failed read of the communication or the record propagates: it is never read as "use the archive".
    /// </remarks>
    internal async Task<string?> PreferredContainerOfFiledEmailAsync(Guid communicationId, CancellationToken ct = default)
    {
        if (_filedEmailContainerSince is null)
        {
            return null;
        }

        var filed = FiledEmailOf(
            await _entityService.RetrieveAsync(CommunicationEntity, communicationId, FiledEmailColumns, ct).ConfigureAwait(false));
        if (filed is null || !filed.IsNewEnough)
        {
            return null;
        }

        var decision = await ResolveForRecordAsync(filed.Governing.LogicalName, filed.Governing.Id, ct).ConfigureAwait(false);
        return ContainerOf(decision) is { } container
            && (decision.Outcome == ContainerDecisionOutcome.ResolvedSecure
                || !await IsNarrowedAsync(filed.Communication, ct).ConfigureAwait(false))
            ? container
            : null;
    }

    /// <summary>
    /// Whether <paramref name="driveId"/> is where Spaarke itself stores this email's files now: the archive, or the container of the
    /// record it is filed to when that is its primary one. An Office add of attachments may then join its <c>.eml</c> there, whatever
    /// record was picked. A narrowed email's primary is the archive, so nothing more of it goes to the record's container.
    /// <see langword="false"/> when a record above it is secure, or anything is undecided.
    /// </summary>
    internal async Task<bool> IsWhereSpaarkeStoresTheEmailAsync(Guid communicationId, string driveId, CancellationToken ct = default)
    {
        var derived = await DeriveCommunicationContainersAsync(communicationId, ct).ConfigureAwait(false);
        return derived is { Decided: true, IsSecure: false }
            && derived.Allows(driveId)
            && (IsSameContainerId(derived.PrimaryContainer, driveId) || IsSameContainerId(_archiveContainerId, driveId));
    }

    /// <summary>
    /// The containers a filed email's files may be in besides the archive, for the derivations. <see cref="FiledEmailPlace.Container"/>
    /// does not depend on the setting, the date or the level, so switching the setting off strands no file. Only the primary
    /// (<see cref="FiledEmailPlace.IsPreferred"/>) does, and it is told only when <paramref name="withPrimary"/> asks.
    /// </summary>
    /// <param name="communication">The communication's row (<see cref="FiledEmailColumns"/>), which the secure walk answered ordinary.</param>
    /// <param name="withPrimary">Whether the caller uses the primary container (a move does; a pointer check does not).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="null"/>: no such email. The record's own refusal (409) gives none either: the archive the secure walk
    /// allowed stays the only answer. Any other fault propagates.</returns>
    private async Task<FiledEmailPlace?> PlaceOfFiledEmailAsync(Entity? communication, bool withPrimary, CancellationToken ct)
    {
        if (FiledEmailOf(communication) is not { } filed)
        {
            return null;
        }

        ContainerDecision decision;
        try
        {
            decision = await ResolveForRecordAsync(filed.Governing.LogicalName, filed.Governing.Id, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException refusal) when (refusal.StatusCode == 409)
        {
            return null;
        }

        var container = ContainerOf(decision);
        var isSecure = decision.Outcome == ContainerDecisionOutcome.ResolvedSecure;
        return new FiledEmailPlace(
            container,
            isSecure,
            IsPreferred: withPrimary && container is not null && !isSecure && filed.IsNewEnough
                && !await IsNarrowedAsync(filed.Communication, ct).ConfigureAwait(false),
            filed.Records);
    }

    /// <summary>One filed email's container beside the archive. See <see cref="PlaceOfFiledEmailAsync"/>.</summary>
    /// <param name="Container">The governing record's container, or none.</param>
    /// <param name="IsSecure">The governing record answered secure (it became so after the communication's own walk).</param>
    /// <param name="IsPreferred">A new file of the email goes there, not to the archive.</param>
    /// <param name="Records">Every record the communication is filed to.</param>
    private sealed record FiledEmailPlace(string? Container, bool IsSecure, bool IsPreferred, IReadOnlySet<Guid> Records);

    /// <summary>A communication that is an Email with a Resolved filing to a record that owns content.</summary>
    private sealed record FiledEmail(Entity Communication, EntityReference Governing, bool IsNewEnough, IReadOnlySet<Guid> Records);

    /// <summary>What <see cref="FiledEmailOf"/> and <see cref="IsNarrowedAsync"/> need of a communication's row.</summary>
    private static readonly string[] FiledEmailColumns =
    [
        EmailDocumentClassifier.CommunicationTypeColumn, EmailDocumentFilingMirror.AssociationStatusColumn, CreatedOnColumn,
        RegardingRecordIdColumn, .. RegardingFieldMap.FilingRegardingFields,
    ];

    private FiledEmail? FiledEmailOf(Entity? communication)
    {
        // An Email only: EmailDocumentFilingMirror.IsEmail is true for a Message too, and a Message's files stay in the archive.
        if (communication?.GetAttributeValue<OptionSetValue>(EmailDocumentClassifier.CommunicationTypeColumn)?.Value != (int)CommunicationType.Email
            || !EmailDocumentFilingMirror.IsConfirmed(communication)
            || EmailDocumentFilingMap.GoverningOf(communication, RegardingFieldMap.All) is not { } governing
            || ChildAncestorLinks.KindOf(governing.LogicalName)
                is not (ChildAncestorLinks.RecordKind.Root or ChildAncestorLinks.RecordKind.Intermediate))
        {
            return null;
        }

        return new FiledEmail(
            communication,
            governing,
            IsNewEnough: _filedEmailContainerSince is { } since
                && communication.GetAttributeValue<DateTime?>(CreatedOnColumn) is { } created
                && created >= since,
            RegardingFieldMap.FilingRegardingFields
                .Select(column => communication.GetAttributeValue<EntityReference>(column)?.Id ?? Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToHashSet());
    }

    /// <summary>
    /// Whether a filed email's document carries an Access Permission of its own other than Standard: a sent email's <c>.eml</c> that
    /// embeds a Restricted document does, while the email itself does not. What cannot be told counts as narrowed.
    /// </summary>
    private async Task<bool> IsDocumentNarrowedAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var rows = await LevelWalk().RowsAsync("sprk_document", [documentId], ct).ConfigureAwait(false);
            return rows.Count != 1 || IsStricterThanStandard(rows[0]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-CONTAINER] The Access Permission of email document {DocumentId} could not be told: it belongs in the email archive.",
                documentId);
            return true;
        }
    }

    private static bool IsStricterThanStandard(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value is { } own && own != InheritedAccessPermission.Standard;

    private ParentLineageWalk LevelWalk() => new(
        _entityService,
        (_coreAncestors ?? throw new InvalidOperationException("No column probe is registered.")).ProbeColumnsAsync,
        [InheritedAccessPermission.Column, .. PairAndPartyColumns],
        LevelFiling);

    /// <summary>
    /// Whether a row above the email names, in its regarding pair, a record that none of its lookups names. The secure walk follows
    /// such a pair; the level walk follows lookups only, so that record's level is not known. A project's and a work assignment's
    /// pair is read by <see cref="EffectiveRootFlags.ReadAncestryAsync"/> instead.
    /// </summary>
    private static bool NamesARecordOnlyInItsPair(Entity row, IReadOnlyList<(string Table, Guid Id)> parents) =>
        LevelFiling.ContainsKey(row.LogicalName)
        && row.GetAttributeValue<string>(RegardingRecordIdColumn) is { } pair && !string.IsNullOrWhiteSpace(pair)
        && !(Guid.TryParse(pair, out var named)
             && (parents.Any(parent => parent.Id == named)
                 || PairAndPartyColumns.Any(column => row.Contains(column) && row[column] is EntityReference party && party.Id == named)));

    /// <summary>
    /// Whether an Access Permission other than Standard applies to a filed email: its own, that of ANY record it is filed to, or that
    /// of any record above those (empty counts as Standard). What cannot be told counts as narrowed: the files go to the archive.
    /// </summary>
    private async Task<bool> IsNarrowedAsync(Entity communication, CancellationToken ct)
    {
        try
        {
            var walk = LevelWalk();
            (string Table, Guid Id) self = (CommunicationEntity, communication.Id);
            var seen = new HashSet<(string Table, Guid Id)> { self };

            // The walk's own map leaves out some records an email can be filed to (a service request); every one of them is asked.
            var filedTo = RegardingFieldMap.FilingRegardingFields
                .Select(column => communication.GetAttributeValue<EntityReference>(column))
                .Where(record => record is not null && record.Id != Guid.Empty)
                .Select(record => (Table: record!.LogicalName.ToLowerInvariant(), record.Id))
                .ToList();
            var pair = communication.GetAttributeValue<string>(RegardingRecordIdColumn);
            if (!string.IsNullOrWhiteSpace(pair) && !(Guid.TryParse(pair, out var named) && filedTo.Any(record => record.Id == named)))
            {
                throw new InvalidOperationException("Its regarding pair names a record that none of its lookups names.");
            }

            var level = filedTo
                .Where(record => ChildAncestorLinks.KindOf(record.Table) != ChildAncestorLinks.RecordKind.Party && seen.Add(record))
                .Prepend(self)
                .ToList();
            for (var depth = 0; level.Count > 0; depth++)
            {
                if (depth > ParentLineageWalk.MaxDepth)
                {
                    throw new InvalidOperationException("Its filing is deeper than the walk follows.");
                }

                var next = new List<(string Table, Guid Id)>();
                foreach (var table in level.GroupBy(record => record.Table, record => record.Id, StringComparer.Ordinal))
                {
                    var ids = table.ToList();
                    var rows = await walk.RowsAsync(table.Key, ids, ct).ConfigureAwait(false);
                    if (rows.Count != ids.Count)
                    {
                        throw new InvalidOperationException($"A {table.Key} it is filed under does not exist.");
                    }

                    foreach (var row in rows)
                    {
                        if (IsStricterThanStandard(row))
                        {
                            return true;
                        }

                        var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                        if (row.Id != communication.Id && NamesARecordOnlyInItsPair(row, parents))
                        {
                            throw new InvalidOperationException($"The regarding pair of a {table.Key} it is filed under names a record that none of its lookups names.");
                        }

                        next.AddRange(parents.Where(seen.Add));
                    }

                    // A project or work assignment can itself be filed under a record: the one walk that reads that filing.
                    var above = await EffectiveRootFlags
                        .ReadAncestryAsync(_entityService, _logger, table.Key, ids, ct, absentParentIsUnknown: true).ConfigureAwait(false);
                    if (above is not null
                        && ids.Any(id => above.GetValueOrDefault(id) is not { IsKnown: true } answer
                            || FilingPermission.Rank(answer.StrictestPermission?.Value) > 0))
                    {
                        return true;
                    }
                }

                level = next;
            }

            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-CONTAINER] The Access Permission of email {CommunicationId} could not be told: its files belong in the email archive.",
                communication.Id);
            return true;
        }
    }

    /// <summary>Which lookups file a record under another, for the level: the one lineage map and the service request's own links.</summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LevelFiling =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(ParentLineage.ChildFiling, StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_servicerequest"] = ChildAncestorLinks.For("sprk_servicerequest")!.FollowedLinks
                .ToDictionary(link => link.LinkColumn, link => link.Target, StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>The regarding pair's id and the lookups to a party it may repeat, of the tables <see cref="LevelFiling"/> covers.</summary>
    private static readonly IReadOnlyList<string> PairAndPartyColumns =
    [
        RegardingRecordIdColumn,
        .. LevelFiling.Keys.SelectMany(table => ChildAncestorLinks.For(table)?.PartyRegardingColumns ?? []).Distinct(StringComparer.Ordinal),
    ];

    private static string? ContainerOf(ContainerDecision decision) =>
        decision.Outcome is ContainerDecisionOutcome.ResolvedSecure or ContainerDecisionOutcome.ResolvedFallback
        && !string.IsNullOrWhiteSpace(decision.ContainerId)
            ? decision.ContainerId.Trim()
            : null;
}
