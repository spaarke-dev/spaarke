using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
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

    private readonly DocumentFiling _filing;
    private readonly UsableRights _usable;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<DocketingAccess> _logger;

    public DocketingAccess(DocumentFiling filing, UsableRights usable, IGenericEntityService entities, ILogger<DocketingAccess> logger)
    {
        _filing = filing ?? throw new ArgumentNullException(nameof(filing));
        _usable = usable ?? throw new ArgumentNullException(nameof(usable));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The rights that may be used for the document. To be asked before anything the document names is looked up. Throws when it cannot be told how
    /// the document is filed.
    /// </summary>
    internal async Task<UsableRights> OfDocumentAsync(Guid documentId, CancellationToken ct)
    {
        switch (await _filing(documentId, ct).ConfigureAwait(false))
        {
            case IntakeFilingAnswer.Yes { Level: var level }:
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

    private static bool IsAsStrict(int? right, int document) =>
        !InheritedAccessPermission.RanksAsRestricted(right)
        && (document == InheritedAccessPermission.Standard || (document == InheritedAccessPermission.Limited && right == InheritedAccessPermission.Limited));
}
