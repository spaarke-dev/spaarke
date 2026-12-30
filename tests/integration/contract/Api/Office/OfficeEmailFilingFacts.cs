// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `contract`
//   - Path:     `tests/integration/contract/Api/Office/**` (test infrastructure of the shared Office host)
//   - Justification: spaarkeai-word-add-in-r1 task 155b-1 — the Office email save reads C app-only and runs the create-time filing
//     decision (EmailDocumentFilingMirror.CreateFiling) for every save that identifies a C. The shared host (OfficeTestWebAppFactory,
//     OfficeVersionSaveTestWebAppFactory) must be able to ANSWER those reads, with the default answer being today's world (an unfiled
//     email C with no association status, Standard parents, a caller who may do everything), so no test that does not seed anything
//     changes. This is the one place that holds those answers.

using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// What the shared Office test host answers to the reads of an email's create-time filing decision (task 155b-1): C as an app-only
/// read sees it (<c>EmailDocumentFilingMirror.CurrentColumns</c>), the access walk's parent reads (<c>id IN (…)</c> per table), and the
/// caller-rights probe, per record. Every default is the host's behaviour before this existed: C is an unfiled email with no
/// association status (so it is not Resolved), every parent holds Standard, the caller holds every right.
/// </summary>
/// <remarks>
/// <para><b>Seeding API.</b> <see cref="SeedCommunication"/> (C: its status, the records it is filed to, its stored Access Permission),
/// <see cref="SeedParentAccess"/> (a parent record's Access Permission), <see cref="FaultParentRead"/> (a parent whose read throws),
/// <see cref="SetCallerRights"/> (the caller's rights on one record; <see langword="null"/> is "unknown"). Seed before the first
/// request. One instance belongs to a world (<c>OfficeVersionSaveWorld.EmailFiling</c>) or to a base host
/// (<c>OfficeTestWebAppFactory.EmailFiling</c>).</para>
/// </remarks>
public sealed class OfficeEmailFilingFacts
{
    internal const string CommunicationTable = "sprk_communication";
    internal const string AccessPermissionColumn = "sprk_accesspermission";
    private const int StandardAccess = 100000000;

    /// <summary>The rights a caller holds on a record nothing was set for: read, write and append-to (the host's answer before this).</summary>
    public static AccessRights DefaultCallerRights { get; } =
        DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess,WriteAccess,AppendToAccess");

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entity> _communications = new();
    private readonly Dictionary<(string Table, Guid Id), Entity> _parents = new();
    private readonly HashSet<(string Table, Guid Id)> _parentFaults = new();
    private readonly Dictionary<Guid, AccessRights?> _callerRights = new();

    /// <summary>
    /// Seeds C as an app-only read of it answers. Replaces any earlier seed of <paramref name="communicationId"/>.
    /// </summary>
    /// <param name="communicationId">C's id.</param>
    /// <param name="associationStatus">Its <c>sprk_associationstatus</c> option value (<c>AssociationStatusCodes</c>); <see langword="null"/>: none.</param>
    /// <param name="primary">The record it is filed to as its primary (its regarding lookup plus <c>sprk_regardingrecordid</c>); <see langword="null"/>: none.</param>
    /// <param name="alsoFiledTo">Its other records, each in the regarding lookup its table has (<c>RegardingFieldMap.All</c>).</param>
    /// <param name="accessPermission">Its stored <c>sprk_accesspermission</c>; <see langword="null"/>: none stored.</param>
    /// <param name="isEmail">Whether it is an email (the default); <see langword="false"/>: a communication of another type.</param>
    public void SeedCommunication(
        Guid communicationId,
        int? associationStatus = null,
        EntityReference? primary = null,
        IEnumerable<EntityReference>? alsoFiledTo = null,
        int? accessPermission = null,
        bool isEmail = true)
    {
        var row = EmptyCommunication(communicationId, isEmail);
        var records = new List<EntityReference>();
        if (primary is not null)
            records.Add(primary);
        records.AddRange(alsoFiledTo ?? []);
        foreach (var record in records)
        {
            var field = RegardingFieldMap.All.FirstOrDefault(f =>
                string.Equals(f.EntityLogicalName, record.LogicalName, StringComparison.OrdinalIgnoreCase));
            if (field.RegardingField is null)
                throw new ArgumentException($"{record.LogicalName} has no regarding lookup on a communication.", nameof(alsoFiledTo));

            row[field.RegardingField] = new EntityReference(record.LogicalName, record.Id);
        }

        if (primary is not null)
            row["sprk_regardingrecordid"] = primary.Id.ToString();
        if (associationStatus is { } status)
            row["sprk_associationstatus"] = new OptionSetValue(status);
        if (accessPermission is { } access)
            row[AccessPermissionColumn] = new OptionSetValue(access);

        lock (_gate)
            _communications[communicationId] = row;
    }

    /// <summary>Seeds the Access Permission a parent record holds when the access walk reads it (the default is Standard).</summary>
    public void SeedParentAccess(string entityLogicalName, Guid recordId, int? accessPermission)
    {
        var row = new Entity(entityLogicalName.ToLowerInvariant(), recordId);
        if (accessPermission is { } access)
            row[AccessPermissionColumn] = new OptionSetValue(access);

        lock (_gate)
            _parents[(entityLogicalName.ToLowerInvariant(), recordId)] = row;
    }

    /// <summary>Makes the access walk's read of one parent record throw (a Dataverse fault): its decision is not made.</summary>
    public void FaultParentRead(string entityLogicalName, Guid recordId)
    {
        lock (_gate)
            _parentFaults.Add((entityLogicalName.ToLowerInvariant(), recordId));
    }

    /// <summary>
    /// Sets the caller's rights on one record (its table is not part of the key: ids are unique). <see langword="null"/> is "the
    /// question was not answered" (<c>GetCallerRightsForRecordsOrUnknownAsync</c> answers null for it; the other probe reads answer
    /// <see cref="AccessRights.None"/>). A record nothing is set for gives <see cref="DefaultCallerRights"/>.
    /// </summary>
    public void SetCallerRights(Guid recordId, AccessRights? rights)
    {
        lock (_gate)
            _callerRights[recordId] = rights;
    }

    /// <summary>The caller's rights on <paramref name="recordId"/> as the probe doubles answer them (<see langword="null"/>: unknown).</summary>
    internal AccessRights? CallerRightsOf(Guid recordId)
    {
        lock (_gate)
            return _callerRights.TryGetValue(recordId, out var rights) ? rights : DefaultCallerRights;
    }

    /// <summary>The systemuser the probe double's own exchange (<c>GetCallerSystemUserIdAsync</c>) names when it succeeds.</summary>
    public static Guid CallerSystemUserId { get; } = Guid.Parse("16200000-0000-4000-8000-0000000000c1");

    /// <summary>
    /// Task 162 fix round 1 (item 11): the caller's token cannot be exchanged (<c>GetCallerSystemUserIdAsync</c> answers null, as the
    /// real probe does for a failed OBO exchange or WhoAmI). Off by default: the exchange succeeds.
    /// </summary>
    public bool CallerTokenExchangeFails { get; set; }

    /// <summary>
    /// Task 162 fix round 1 (C-2): called with each record id <c>GetCallerRightsForRecordsOrUnknownAsync</c> is asked about, before it
    /// answers; the double then honours a cancelled token, as the real probe rethrows the caller's own cancellation per record.
    /// </summary>
    public Action<Guid>? OnCallerRightsRead { get; set; }

    /// <summary>
    /// C as an app-only read answers it: the seeded row, else the default (an unfiled email, no status). A new object each call, so a
    /// caller that stages onto it changes nothing held here.
    /// </summary>
    internal Entity CommunicationRow(Guid communicationId)
    {
        lock (_gate)
        {
            return _communications.TryGetValue(communicationId, out var seeded)
                ? Copy(seeded)
                : EmptyCommunication(communicationId, isEmail: true);
        }
    }

    /// <summary>
    /// Whether <paramref name="query"/> is the access walk's parent read: one <c>{table}id IN (…)</c> condition over a table that is
    /// neither <c>sprk_document</c> (the world's own queries) nor <c>businessunit</c>.
    /// </summary>
    internal static bool IsParentQuery(QueryExpression query)
    {
        var table = query.EntityName.ToLowerInvariant();
        return table is not ("sprk_document" or "businessunit")
            && query.Criteria.Conditions.Count == 1
            && query.Criteria.Filters.Count == 0
            && string.Equals(query.Criteria.Conditions[0].AttributeName, table + "id", StringComparison.OrdinalIgnoreCase)
            && query.Criteria.Conditions[0].Operator == ConditionOperator.In;
    }

    /// <summary>
    /// The access walk's parent query (<c>{table}id IN (…)</c>, as <c>ParentLineageWalk</c> sends it) for a table other than
    /// <c>sprk_document</c>: one row per id (C through <paramref name="communication"/>; another table's seeded row, else a Standard row);
    /// <see langword="null"/> for any other query, which the world answers as it always did.
    /// </summary>
    internal EntityCollection? AnswerParentQuery(QueryExpression query, Func<Guid, Entity> communication)
    {
        var table = query.EntityName.ToLowerInvariant();
        if (!IsParentQuery(query))
            return null;

        var idCondition = query.Criteria.Conditions[0];

        var result = new EntityCollection();
        foreach (var id in idCondition.Values.SelectMany(v => v is IEnumerable<object> many ? many : [v]).OfType<Guid>())
        {
            lock (_gate)
            {
                if (_parentFaults.Contains((table, id)))
                    throw new InvalidOperationException($"Test: Dataverse could not read the {table} {id:D}.");
            }

            if (string.Equals(table, CommunicationTable, StringComparison.Ordinal))
            {
                result.Entities.Add(communication(id));
                continue;
            }

            lock (_gate)
            {
                result.Entities.Add(_parents.TryGetValue((table, id), out var seeded)
                    ? Copy(seeded)
                    : new Entity(table, id) { [AccessPermissionColumn] = new OptionSetValue(StandardAccess) });
            }
        }

        return result;
    }

    private static Entity EmptyCommunication(Guid communicationId, bool isEmail)
    {
        var row = new Entity(CommunicationTable, communicationId);
        row["sprk_communicationtype"] = new OptionSetValue(isEmail ? (int)CommunicationType.Email : (int)CommunicationType.SMS);
        return row;
    }

    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var attribute in source.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }
}
