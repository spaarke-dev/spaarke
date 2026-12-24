using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// Answers who owns each row a load is about to write (data-onboarding task 015 slice 4e-2), as the single create decides it. Reads
/// only: nothing is written, and no row id exists yet.
/// </summary>
/// <remarks>
/// <para><b>The decision is the create's.</b> The question becomes the item a create of that row would carry, and
/// <see cref="RecordCreationService.OwnerStepAsync"/>, the create's own owner step, decides over it. This class adds what comes before
/// (the pair's record type, the lookup it fills, the acting user) and the words of the answer.</para>
/// <para><b>What is never answered:</b> a person, an application user, or the Secure team's id. A row with a Secure owner is
/// <c>secure</c> on every table, a root included.</para>
/// <para><b>One answer</b> for a record that does not exist and one that cannot be read: <see cref="RecordOwnerRefusal.ParentUnresolved"/>,
/// with no parents listed.</para>
/// <para><b>One instance per call.</b> The questions are answered one after another over one <see cref="RecordOwnerLookupCache"/>,
/// which is not safe for concurrent use; the record types, acting users and answers already told are kept for the call and no
/// longer.</para>
/// <para><b>Placement and component justification (CLAUDE.md §10, §11).</b> In the BFF because the owner rule and the identities it reads
/// with are here and the import job may not reference them. Existing: the create's owner step. Extension: it decides for a create in
/// progress and answers one row. Cost of doing nothing: every imported row is refused, because no owner exists to bind.</para>
/// </remarks>
internal sealed class OwnerAnswersService
{
    /// <summary>The row would keep its creator, which a load cannot do.</summary>
    internal const string KeepsCreatorCode = "onboarding.owner_answers.keeps_creator";

    /// <summary>The acting user is not an enabled person of the customer's business units.</summary>
    internal const string ActingUserCode = "onboarding.owner_answers.acting_user_refused";

    /// <summary>The regarding pair names another record than the row's own lookup to that table.</summary>
    internal const string PairDisagreesCode = "onboarding.owner_answers.pair_disagrees";

    /// <summary>The regarding pair names a table the row has no lookup to.</summary>
    internal const string PairTableCode = "onboarding.owner_answers.pair_table_unsupported";

    /// <summary>Something this question reads could not be read. Ask it again.</summary>
    internal const string FaultCode = "onboarding.owner_answers.unavailable";

    private const string RecordTypeTable = "sprk_recordtype_ref";

    private readonly RecordCreationService _creation;
    private readonly IGenericEntityService _dataverse;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OwnerAnswersService> _logger;

    // For this call only (the service is scoped and answers one call).
    private readonly RecordOwnerLookupCache _ownerLookups = new();
    private readonly Dictionary<Guid, string?> _recordTypes = [];
    private readonly Dictionary<Guid, bool> _actingUsers = [];
    private readonly Dictionary<OwnerQuestion, Decided> _decided = [];

    public OwnerAnswersService(
        RecordCreationService creation, IGenericEntityService dataverse, IConfiguration configuration, ILogger<OwnerAnswersService> logger)
    {
        _creation = creation ?? throw new ArgumentNullException(nameof(creation));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>One answer per question, in the order asked. A fault refuses its own question only; cancellation propagates.</summary>
    internal async Task<IReadOnlyList<OwnerAnswerItem>> AnswerAsync(IReadOnlyList<AskedOwnerQuestion> asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var answers = new List<OwnerAnswerItem>(asked.Count);
        foreach (var (id, question) in asked)
        {
            if (!_decided.TryGetValue(question, out var decided))
            {
                decided = await DecideOrRefuseAsync(id, question, ct).ConfigureAwait(false);
                _decided[question] = decided;
            }

            answers.Add(new OwnerAnswerItem(id, decided.State, decided.TeamId, decided.Code, decided.Parents));
        }

        return answers;
    }

    private sealed record Decided(string State, Guid? TeamId, string? Code, IReadOnlyList<OwnerAnswerParent> Parents)
    {
        internal static Decided Refused(string code) => new(OwnerAnswersContract.RefusedState, null, code, []);
    }

    private async Task<Decided> DecideOrRefuseAsync(Guid id, OwnerQuestion question, CancellationToken ct)
    {
        try
        {
            return await DecideAsync(question, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Owner answers: question {QuestionId} on {Table} could not be decided ({Fault})", id, question.Table, ex.GetType().Name);
            return Decided.Refused(CodeOf(ex));
        }
    }

    private async Task<Decided> DecideAsync(OwnerQuestion question, CancellationToken ct)
    {
        if (question.ActingUserId is { } actingUser && !await MayActAsync(actingUser, ct).ConfigureAwait(false))
            return Decided.Refused(ActingUserCode);

        var lookups = question.Parents.Select(p => new DataverseWriteItemMapper.MappedLookup(p.Column, p.Table, string.Empty, p.Id)).ToList();
        string? pairTable = null;
        if (question.PairTypeId is { } typeId)
        {
            pairTable = await RecordTypeTableAsync(typeId, ct).ConfigureAwait(false);
            if (pairTable is null)
                return Decided.Refused(RecordOwnerRefusal.ParentUnresolved);

            if (PairLookupRefusal(question, pairTable, lookups) is { } pairRefusal)
                return Decided.Refused(pairRefusal);

            lookups.Add(new DataverseWriteItemMapper.MappedLookup(
                RecordColumnSets.RegardingPairTypeColumn, RecordTypeTable, OwnedChildWrite.RecordTypeEntitySet, typeId));
        }

        // The owner exception of a table keeps the CREATOR of a row filed under nothing. A load has no creator to keep: the person the
        // row is created for is asked about instead (design §2, owner decision B3).
        var rule = RecordTableRules.Find(question.Table)!;
        if (question.ActingUserId is not null)
            rule = rule with { OwnershipException = null };

        var item = ItemOf(question, lookups);
        var step = await _creation.OwnerStepAsync(
                question.Table, rule, item, callerObjectId: null, question.ActingUserId, requestedBy: null,
                RecordCreationService.NounOf(question.Table), ct, _ownerLookups)
            .ConfigureAwait(false);

        var owner = step.Owner ?? step.Refusal?.OwnerDecision;
        if (owner is { IsSecureOwner: true })
            return new Decided(OwnerAnswersContract.SecureState, null, null, ParentsAtTheEnd(question, pairTable, item, step.StampPlan));

        return step is { Refusal: null, Owner: { IsOwned: true, OwningTeamId: { } team } }
            ? new Decided(OwnerAnswersContract.OwnedState, team, null, ParentsAtTheEnd(question, pairTable, item, step.StampPlan))
            : Decided.Refused(CodeOf(step.Refusal));
    }

    /// <summary>The item a create of the row would carry. Nothing is bound from it, so a parent's entity set is not needed.</summary>
    private static DataverseWriteItemMapper.MappedItem ItemOf(OwnerQuestion question, List<DataverseWriteItemMapper.MappedLookup> lookups)
    {
        var body = question.PairRecordId is { } record
            ? new Dictionary<string, string> { [RecordColumnSets.RegardingPairIdColumn] = record.ToString("D") }
            : [];
        return new DataverseWriteItemMapper.MappedItem(JsonSerializer.Serialize(body), [.. body.Keys, .. lookups.Select(l => l.Column)])
        {
            Lookups = lookups,
        };
    }

    /// <summary>
    /// Fills the lookup the pair stands for when it is empty: one of the table's ownership lookups, or its lookup to a party, which owns
    /// nothing. A project has no lookup; its pair files it. Returns the refusal of a pair that fits no lookup, or names another record.
    /// </summary>
    private static string? PairLookupRefusal(
        OwnerQuestion question, string pairTable, List<DataverseWriteItemMapper.MappedLookup> lookups)
    {
        if (question.Table == "sprk_project")
            return null;

        var record = question.PairRecordId!.Value;
        var candidates = OwnershipLookups.ByTable[question.Table]
            .Concat(CoreAncestorTaxonomy.PartyRegardingColumns.TryGetValue(question.Table, out var parties) ? parties : [])
            .Where(l => l.Target == pairTable)
            .Select(l => l.Column)
            .ToList();
        if (candidates.Count == 0)
            return PairTableCode;

        var held = question.Parents.Where(p => candidates.Contains(p.Column)).ToList();
        if (held.Count > 0)
            return held.Any(p => p.Id == record) ? null : PairDisagreesCode;

        if (candidates is not [var column])
            return PairTableCode;

        lookups.Add(new DataverseWriteItemMapper.MappedLookup(column, pairTable, string.Empty, record));
        return null;
    }

    /// <summary>The ownership parents the row ends with, as <see cref="OwnerJudgment"/> reads them from it: the ownership lookups once the
    /// pair's lookup and the stamps are in, and the record a project's pair names.</summary>
    private static IReadOnlyList<OwnerAnswerParent> ParentsAtTheEnd(
        OwnerQuestion question, string? pairTable, DataverseWriteItemMapper.MappedItem item, IReadOnlyDictionary<string, object>? stampPlan)
    {
        var columns = OwnershipLookups.ByTable[question.Table].Select(l => l.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parents = RecordCreationService.AsTheRowEnds(OwnedChildWrite.LookupsOf(item), stampPlan)
            .Where(l => l.Value is not null && columns.Contains(l.Key))
            .Select(l => new OwnerAnswerParent(l.Value!.EntityLogicalName, l.Value.RecordId));
        if (question.Table == "sprk_project" && pairTable is not null)
            parents = parents.Append(new OwnerAnswerParent(pairTable, question.PairRecordId!.Value));

        return parents.Distinct().OrderBy(p => p.Table, StringComparer.Ordinal).ThenBy(p => p.Id).ToList();
    }

    /// <summary>The table a record type names, or null when there is no such record type or it names none.</summary>
    private async Task<string?> RecordTypeTableAsync(Guid typeId, CancellationToken ct)
    {
        if (_recordTypes.TryGetValue(typeId, out var known))
            return known;

        var query = new QueryExpression(RecordTypeTable)
        {
            ColumnSet = new ColumnSet(OwnedChildWrite.RecordTypeLogicalNameColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RecordTypeTable + "id", ConditionOperator.Equal, typeId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        var table = row?.GetAttributeValue<string>(OwnedChildWrite.RecordTypeLogicalNameColumn)?.Trim().ToLowerInvariant();
        return _recordTypes[typeId] = string.IsNullOrEmpty(table) ? null : table;
    }

    /// <summary>Whether the acting user is an enabled person in the customer's business-unit subtree: the same top business unit as the
    /// configured customer unit's, as <see cref="ConfiguredOwnerTeam"/> tells it for a team.</summary>
    private async Task<bool> MayActAsync(Guid systemUserId, CancellationToken ct)
    {
        if (_actingUsers.TryGetValue(systemUserId, out var known))
            return known;

        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet("businessunitid", "isdisabled", ApplicationUserCheck.ApplicationIdAttribute),
            TopCount = 1,
        };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, systemUserId);
        var user = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();

        var isEnabledPerson = user is not null
                              && user.GetAttributeValue<bool?>("isdisabled") == false
                              && !ApplicationUserCheck.NamesAnApplication(user);
        return _actingUsers[systemUserId] = isEnabledPerson
            && user!.GetAttributeValue<EntityReference>("businessunitid")?.Id is { } unit
            && await IsInCustomerUnitAsync(unit, ct).ConfigureAwait(false);
    }

    private async Task<bool> IsInCustomerUnitAsync(Guid businessUnitId, CancellationToken ct)
    {
        if (!Guid.TryParse(_configuration[ExternalAccessOptionsValidator.CustomerBusinessUnitKey], out var customerUnit) || customerUnit == Guid.Empty)
        {
            _logger.LogError("Owner answers: {Setting} is not set, so every acting user is refused", ExternalAccessOptionsValidator.CustomerBusinessUnitKey);
            return false;
        }

        var (customerTop, _) = await RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync(_dataverse, customerUnit, ct).ConfigureAwait(false);
        var (userTop, _) = await RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync(_dataverse, businessUnitId, ct).ConfigureAwait(false);
        return customerTop is not null && customerTop == userTop;
    }

    private static string CodeOf(RecordCreationRefusal? refusal) => refusal switch
    {
        null => FaultCode,
        { OwnerWouldKeepCreator: true } => KeepsCreatorCode,
        { Cause: CoreAncestorStampUnderivableException { IsPermanent: true, RefusalKind: not CoreAncestorRefusalKind.NotFound } } => refusal.Code,
        { Cause: { } cause } => CodeOf(cause),
        { Code: RecordOwnerRefusal.ParentUnresolved or RecordOwnerRefusal.ParentUndetermined or RecordOwnerRefusal.CommunicationFilingUnresolved } =>
            RecordOwnerRefusal.ParentUnresolved,
        _ => refusal.Code,
    };

    /// <summary>A denied read, and a record that is not there, are the one code of a parent that cannot be used; the rest is a fault.</summary>
    private static string CodeOf(Exception fault) =>
        fault is CoreAncestorStampUnderivableException { RefusalKind: CoreAncestorRefusalKind.NotFound }
        || SignalWriter.IsDataverseAccessDenied(fault)
        || DataverseServiceClientImpl.IsRecordNotFound(fault)
            ? RecordOwnerRefusal.ParentUnresolved
            : FaultCode;
}
