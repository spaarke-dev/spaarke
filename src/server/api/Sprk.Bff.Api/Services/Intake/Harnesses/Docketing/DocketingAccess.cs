using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>How a document is filed now (<see cref="IntakeFilingQuestion.AskDocumentAsync"/>).</summary>
internal delegate Task<IntakeFilingAnswer> DocumentFiling(Guid documentId, CancellationToken ct);

/// <summary>
/// spaarke-rules-engine-r1 task 511: which IP rights the harness may use for a document. Both steps ask it, and nothing is kept between them.
/// A right that may not be used is treated as not found.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="IntakeFilingQuestion"/> answers for the document and
/// <see cref="UsableRights"/> for the rights; nothing compares the two. (2) Extension: neither knows the other's record. (3) Cost of doing
/// nothing: the two steps would each have a copy of the comparison and could answer differently.</remarks>
internal sealed class DocketingAccess
{
    private const string RightTable = "sprk_ipright";

    /// <summary>What decides whether a right may be used, of the right and its parents and of their families. An owner that is not read is none of it:
    /// a row without one is never ordinary.</summary>
    private static readonly (string Table, string[] Columns)[] Protection =
    [
        (RightTable, [IpRightParents.SecureColumn, InheritedAccessPermission.Column, .. IpRightParents.FilingLookups.Select(l => l.Column)]),
        ("sprk_ipfamily", [IpRightParents.SecureColumn, InheritedAccessPermission.Column]),
    ];

    private readonly DocumentFiling _filing;
    private readonly UsableRights _usable;
    private readonly ProtectionIsReadable _protectionIsReadable;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<DocketingAccess> _logger;

    public DocketingAccess(
        DocumentFiling filing, UsableRights usable, ProtectionIsReadable protectionIsReadable, IGenericEntityService entities, ILogger<DocketingAccess> logger)
    {
        _filing = filing ?? throw new ArgumentNullException(nameof(filing));
        _usable = usable ?? throw new ArgumentNullException(nameof(usable));
        _protectionIsReadable = protectionIsReadable ?? throw new ArgumentNullException(nameof(protectionIsReadable));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The day (UTC) the document was filed here, not the day it was received; null only when there is no such document. Any other fault
    /// throws, and so does a row without the date.</summary>
    internal async Task<DateOnly?> FiledOnAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var row = await _entities.RetrieveAsync("sprk_document", documentId, ["createdon"], ct).ConfigureAwait(false);
            return row?.GetAttributeValue<DateTime?>("createdon") is { } created
                ? DateOnly.FromDateTime(created)
                : throw new InvalidOperationException($"The created date of document {documentId:D} could not be read.");
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// The rights that may be used for the document. To be asked before anything the document names is looked up. Throws when it cannot be told how
    /// the document is filed, or whether what protects rights and families can be read: a column that is not readable comes back empty, like one without a value.
    /// </summary>
    internal async Task<UsableRights> OfDocumentAsync(Guid documentId, CancellationToken ct)
    {
        switch (await _filing(documentId, ct).ConfigureAwait(false))
        {
            case IntakeFilingAnswer.Yes { Level: var level }:
                if (!await _protectionIsReadable(ct).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("It cannot be told whether what protects IP rights and families is readable.");
                }

                return (rightIds, token) => UsableAsync(level, rightIds, token);
            case IntakeFilingAnswer.No no:
                if (no.RecordToRepair is not null)
                {
                    _logger.LogWarning("Docketing: the filing of document {DocumentId} has to be repaired", documentId);
                }

                return (_, _) => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
            default:
                throw new InvalidOperationException($"How document {documentId:D} is filed cannot be told.");
        }
    }

    /// <summary>The right's own stored level counts, not one it takes from a record above it: that is the level its readers have. A right that was
    /// deactivated after the match step is not found either.</summary>
    private async Task<IReadOnlySet<Guid>> UsableAsync(int documentLevel, IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        if (rightIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var usable = await _usable(rightIds, ct).ConfigureAwait(false);
        var asked = rightIds.Where(usable.Contains).Distinct().ToList();
        if (asked.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(InheritedAccessPermission.Column), TopCount = asked.Count };
        query.Criteria.AddCondition(RightTable + "id", ConditionOperator.In, [.. asked.Cast<object>()]);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return rows.Where(row => IsAsStrict(row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value, documentLevel))
            .Select(row => row.Id).Where(asked.Contains).ToHashSet();
    }

    /// <summary><see cref="AreReadableAsync"/> for <see cref="Protection"/>.</summary>
    internal static Task<bool> ProtectionIsReadableAsync(IGenericEntityService entities, ILogger logger, CancellationToken ct) =>
        AreReadableAsync(entities, Protection, logger, ct);

    /// <summary>Whether an empty value of each of the columns means that nothing is set: the column is there, and it is not field-secured or the
    /// application is proven to read it.</summary>
    internal static async Task<bool> AreReadableAsync(
        IGenericEntityService entities, IReadOnlyList<(string Table, string[] Columns)> asked, ILogger logger, CancellationToken ct)
    {
        foreach (var (table, columns) in asked)
        {
            var known = await entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            if (!columns.All(known.ContainsKey))
                return false;
            string[] toProve = [.. columns.Where(column => known[column].IsSecured is not false)];
            if (toProve.Length > 0
                && !await new SecuredColumnReadProof(new SdkColumnReadPermissionSource(entities), table, toProve, logger).IsProvenAsync(ct).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    private static bool IsAsStrict(int? right, int document) =>
        !InheritedAccessPermission.RanksAsRestricted(right)
        && (document == InheritedAccessPermission.Standard || (document == InheritedAccessPermission.Limited && right == InheritedAccessPermission.Limited));
}
