using System.Diagnostics.CodeAnalysis;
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
    /// after it, its filing is Resolved with a governing record that owns content, that record has a container, and every Access
    /// Permission that applies is Standard (<see cref="LevelOfEmailAsync"/>; one that cannot be told is not). A record that answers
    /// secure gives its own container. None either when the record's filing cannot be verified (<see cref="IsUnverifiable"/>: a work
    /// assignment made from the email itself): the email's own walk answered ordinary, so the archive holds no secure content. Every
    /// other refusal, and a failed read of the communication or the record, propagates: it is never read as "use the archive".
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

        ContainerDecision decision;
        try
        {
            decision = await ResolveForRecordAsync(filed.Governing.LogicalName, filed.Governing.Id, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException refusal) when (IsUnverifiable(refusal))
        {
            _logger.LogInformation(
                "[DOCUMENT-CONTAINER] The filing of {Entity} {RecordId} cannot be verified: the files of email {CommunicationId}, filed to it, "
                + "stay in the email archive.",
                filed.Governing.LogicalName, filed.Governing.Id, communicationId);
            return null;
        }

        return ContainerOf(decision) is { } container
            && (decision.Outcome == ContainerDecisionOutcome.ResolvedSecure
                || await LevelOfEmailAsync(filed.Communication, ct).ConfigureAwait(false) == EmailLevel.Standard)
            ? container
            : null;
    }

    /// <summary>
    /// The resolver's verdict that a record's filing cannot be verified, and only the verdict: the same refusal after a failed read
    /// carries that failure (<see cref="Walk.ReadFault"/>) and is a fault.
    /// </summary>
    private static bool IsUnverifiable(SdapProblemException refusal) =>
        refusal is { StatusCode: 409, Code: AncestorUnverifiableCode, InnerException: null };

    /// <summary>The same refusal after a failed read: nothing was decided, so a caller asks again later and never treats it as final.</summary>
    internal static bool IsReadFault(SdapProblemException refusal) =>
        refusal is { Code: AncestorUnverifiableCode, InnerException: not null };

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
    /// The container a filed email's files may be in besides the archive, for the derivations. It does not depend on the setting, the
    /// date or the level, so switching the setting off strands no file. Which of the two a file belongs in is
    /// <see cref="PrimaryOfFiledEmailAsync"/>.
    /// </summary>
    /// <param name="communication">The communication's row (<see cref="FiledEmailColumns"/>), which the secure walk answered ordinary.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="null"/>: no such email. The record's own refusal (409) gives no container either: the archive the
    /// secure walk allowed stays the only answer. A fault propagates.</returns>
    private async Task<FiledEmailPlace?> PlaceOfFiledEmailAsync(Entity? communication, CancellationToken ct)
    {
        if (FiledEmailOf(communication) is not { } filed)
        {
            return null;
        }

        try
        {
            var decision = await ResolveForRecordAsync(filed.Governing.LogicalName, filed.Governing.Id, ct).ConfigureAwait(false);
            return new FiledEmailPlace(ContainerOf(decision), decision.Outcome == ContainerDecisionOutcome.ResolvedSecure, false, filed);
        }
        catch (SdapProblemException refusal) when (IsUnverifiable(refusal))
        {
            return new FiledEmailPlace(null, IsSecure: false, IsUnverifiable: true, filed);
        }
        catch (SdapProblemException refusal) when (refusal is { StatusCode: 409, InnerException: null })
        {
            return null;
        }
    }

    /// <summary>
    /// Where a filed email's file belongs, by one rule for every mover, in this order: a narrowed email or file in the archive, with
    /// the setting set or not; with the setting on and the email new enough, its record's container (the archive when the record's
    /// filing cannot be verified); else <paramref name="otherwise"/>, the answer before task 172.
    /// </summary>
    /// <param name="place">The email's place beside the archive.</param>
    /// <param name="archive">The archive.</param>
    /// <param name="otherwise">The answer before task 172.</param>
    /// <param name="documents">The file's document, and the child document that takes its answer: the level of each counts.</param>
    /// <param name="ct">Cancellation token.</param>
    private async Task<FiledEmailPrimary> PrimaryOfFiledEmailAsync(
        FiledEmailPlace place, string archive, string otherwise, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var level = await LevelOfDocumentsAsync(documents, ct).ConfigureAwait(false);
        if (level != EmailLevel.Narrowed)
        {
            var ofEmail = await LevelOfEmailAsync(place.Email.Communication, ct).ConfigureAwait(false);
            level = ofEmail > level ? ofEmail : level;
        }

        return level switch
        {
            EmailLevel.Narrowed => new FiledEmailPrimary(archive, IsSettled: true),
            EmailLevel.Unknown => new FiledEmailPrimary(null, IsSettled: false),
            _ when !place.Email.IsNewEnough => new FiledEmailPrimary(otherwise, IsSettled: false),
            _ when place.IsUnverifiable => new FiledEmailPrimary(archive, IsSettled: true),
            _ => new FiledEmailPrimary(place.Container ?? otherwise, IsSettled: place.Container is not null),
        };
    }

    /// <summary>
    /// The same for the file of an email whose filing is not confirmed (undone, or saved from Outlook to a record the user picked): only
    /// the way back. The document's own Access Permission, which follows its records, decides: stricter than Standard, the archive;
    /// else it stays. Asked only while the setting is set.
    /// </summary>
    private async Task<FiledEmailPrimary> PrimaryOfUnconfirmedEmailAsync(
        string archive, string otherwise, IReadOnlyList<Guid> documents, CancellationToken ct) =>
        await LevelOfDocumentsAsync(documents, ct).ConfigureAwait(false) switch
        {
            EmailLevel.Narrowed => new FiledEmailPrimary(archive, IsSettled: true),
            EmailLevel.Unknown => new FiledEmailPrimary(null, IsSettled: false),
            _ => new FiledEmailPrimary(otherwise, IsSettled: false),
        };

    /// <summary>
    /// <see cref="PrimaryOfFiledEmailAsync"/>'s answer. <paramref name="Container"/> is <see langword="null"/> when the level could not
    /// be told, so nothing is moved. <paramref name="IsSettled"/>: the filed-email rule itself chose it, so a file in another allowed
    /// container may be moved there (<see cref="DocumentContainerDerivation.MovesTo"/>).
    /// </summary>
    private readonly record struct FiledEmailPrimary(string? Container, bool IsSettled);

    private const string LevelNotKnown = "; its Access Permission could not be told, so which one it belongs in is not known";

    /// <summary>What applies to a filed email or its file, in the order in which one answer outranks another.</summary>
    private enum EmailLevel
    {
        /// <summary>Every level is Standard or empty.</summary>
        Standard,

        /// <summary>A read failed or a record is missing. The first write uses the archive; a mover moves nothing.</summary>
        Unknown,

        /// <summary>A stricter level, or a filing that names a record whose level nothing here can reach.</summary>
        Narrowed,
    }

    /// <summary>One filed email's container beside the archive. See <see cref="PlaceOfFiledEmailAsync"/>.</summary>
    /// <param name="Container">The governing record's container, or none.</param>
    /// <param name="IsSecure">The governing record answered secure (it became so after the communication's own walk).</param>
    /// <param name="IsUnverifiable">The governing record's filing cannot be verified.</param>
    /// <param name="Email">The email.</param>
    private sealed record FiledEmailPlace(string? Container, bool IsSecure, bool IsUnverifiable, FiledEmail Email);

    /// <summary>A communication that is an Email with a Resolved filing to a record that owns content.</summary>
    private sealed record FiledEmail(Entity Communication, EntityReference Governing, bool IsNewEnough, IReadOnlySet<Guid> Records);

    /// <summary>What <see cref="FiledEmailOf"/> and <see cref="LevelOfEmailAsync"/> need of a communication's row.</summary>
    private static readonly string[] FiledEmailColumns =
    [
        EmailDocumentClassifier.CommunicationTypeColumn, EmailDocumentFilingMirror.AssociationStatusColumn, CreatedOnColumn,
        RegardingRecordIdColumn, RegardingRecordTypeColumn, .. RegardingFieldMap.FilingRegardingFields,
    ];

    /// <summary>An Email only: EmailDocumentFilingMirror.IsEmail is true for a Message too, and a Message's files stay in the archive.</summary>
    private static bool IsAnEmail([NotNullWhen(true)] Entity? communication) =>
        communication?.GetAttributeValue<OptionSetValue>(EmailDocumentClassifier.CommunicationTypeColumn)?.Value == (int)CommunicationType.Email;

    private static bool IsUnconfirmedEmail(Entity? communication) =>
        IsAnEmail(communication) && !EmailDocumentFilingMirror.IsConfirmed(communication);

    private FiledEmail? FiledEmailOf(Entity? communication)
    {
        if (!IsAnEmail(communication)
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
    /// The Access Permission a filed email's document carries itself: a sent email's <c>.eml</c> that embeds a Restricted document has
    /// one, while the email does not. A stored value that is no known level is not ranked by guess: it cannot be told.
    /// </summary>
    private async Task<EmailLevel> LevelOfDocumentAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var rows = await LevelWalk().RowsAsync("sprk_document", [documentId], ct).ConfigureAwait(false);
            if (rows.Count != 1)
            {
                return EmailLevel.Unknown;
            }

            var stored = rows[0].GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            return InheritedAccessPermission.MostRestrictive([stored]) switch
            {
                null => EmailLevel.Unknown,
                InheritedAccessPermission.Standard => EmailLevel.Standard,
                _ => EmailLevel.Narrowed,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-CONTAINER] The Access Permission of email document {DocumentId} could not be told.", documentId);
            return EmailLevel.Unknown;
        }
    }

    /// <summary>The highest of <see cref="LevelOfDocumentAsync"/> over <paramref name="documents"/>.</summary>
    private async Task<EmailLevel> LevelOfDocumentsAsync(IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var level = EmailLevel.Standard;
        foreach (var id in documents)
        {
            var ofDocument = await LevelOfDocumentAsync(id, ct).ConfigureAwait(false);
            level = ofDocument > level ? ofDocument : level;
        }

        return level;
    }

    private static bool IsStricterThanStandard(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value is { } own && own != InheritedAccessPermission.Standard;

    private ParentLineageWalk LevelWalk() => new(
        _entityService,
        (_coreAncestors ?? throw new InvalidOperationException("No column probe is registered.")).ProbeColumnsAsync,
        [InheritedAccessPermission.Column, .. PairAndPartyColumns],
        LevelFiling);

    /// <summary>
    /// Whether a row's regarding pair names a record whose level the walk does not reach: an id that none of its lookups names (the
    /// secure walk follows such a pair, the level walk follows lookups only), one that is no id, or a type without an id. An id that a
    /// lookup names is complete without a type: the email sender writes none. An empty pair names nothing.
    /// </summary>
    internal static bool NamesARecordOnlyInItsPair(Entity row, Func<Guid, bool> aLookupNames) =>
        row.GetAttributeValue<string>(RegardingRecordIdColumn) is { } pair && !string.IsNullOrWhiteSpace(pair)
            ? !(Guid.TryParse(pair, out var named) && aLookupNames(named))
            : row.GetAttributeValue<EntityReference>(RegardingRecordTypeColumn) is not null;

    /// <summary>
    /// The Access Permission that applies to a filed email: its own, that of ANY record it is filed to, and that of any record above
    /// those (empty counts as Standard). A project's and a work assignment's own pair is read by
    /// <see cref="EffectiveRootFlags.ReadAncestryAsync"/>.
    /// </summary>
    private async Task<EmailLevel> LevelOfEmailAsync(Entity communication, CancellationToken ct)
    {
        var answer = EmailLevel.Standard;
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
            if (NamesARecordOnlyInItsPair(communication, id => filedTo.Any(record => record.Id == id)))
            {
                return EmailLevel.Narrowed;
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
                            return EmailLevel.Narrowed;
                        }

                        var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                        if (row.Id != communication.Id && LevelFiling.ContainsKey(row.LogicalName)
                            && NamesARecordOnlyInItsPair(row, id => parents.Any(parent => parent.Id == id)
                                || PairAndPartyColumns.Any(column => row.Contains(column) && row[column] is EntityReference named && named.Id == id)))
                        {
                            return EmailLevel.Narrowed;
                        }

                        next.AddRange(parents.Where(seen.Add));
                    }

                    // A project or work assignment can itself be filed under a record: the one walk that reads that filing.
                    var above = await EffectiveRootFlags
                        .ReadAncestryAsync(_entityService, _logger, table.Key, ids, ct, absentParentIsUnknown: true).ConfigureAwait(false);
                    if (above is not null)
                    {
                        var answers = ids.Select(id => above.GetValueOrDefault(id)).ToList();
                        if (answers.Any(a => a is { IsKnown: true } && FilingPermission.Rank(a.StrictestPermission?.Value) > 0))
                        {
                            return EmailLevel.Narrowed;
                        }

                        if (answers.Any(a => a is not { IsKnown: true }))
                        {
                            answer = EmailLevel.Unknown;
                        }
                    }
                }

                level = next;
            }

            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-CONTAINER] The Access Permission of email {CommunicationId} could not be told.", communication.Id);
            return EmailLevel.Unknown;
        }
    }

    /// <summary>
    /// Which lookups file a record under another, for the level: the one lineage map, the service request each table can name (the map
    /// leaves it out; the walk reads only columns a table has), and the service request's own links.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LevelFiling =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(
            ParentLineage.ChildFiling.Select(table => KeyValuePair.Create(
                table.Key,
                (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(table.Value, StringComparer.OrdinalIgnoreCase)
                {
                    ["sprk_regardingservicerequest"] = "sprk_servicerequest",
                })),
            StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_servicerequest"] = ChildAncestorLinks.For("sprk_servicerequest")!.FollowedLinks
                .ToDictionary(link => link.LinkColumn, link => link.Target, StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>The regarding pair and the lookups to a party it may repeat, of the tables <see cref="LevelFiling"/> covers.</summary>
    private static readonly IReadOnlyList<string> PairAndPartyColumns =
    [
        RegardingRecordIdColumn, RegardingRecordTypeColumn,
        .. LevelFiling.Keys.SelectMany(table => ChildAncestorLinks.For(table)?.PartyRegardingColumns ?? []).Distinct(StringComparer.Ordinal),
    ];

    private static string? ContainerOf(ContainerDecision decision) =>
        decision.Outcome is ContainerDecisionOutcome.ResolvedSecure or ContainerDecisionOutcome.ResolvedFallback
        && !string.IsNullOrWhiteSpace(decision.ContainerId)
            ? decision.ContainerId.Trim()
            : null;
}
