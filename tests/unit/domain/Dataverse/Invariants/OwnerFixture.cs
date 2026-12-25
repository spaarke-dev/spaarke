using System.Collections.Concurrent;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// What the owner rules (data-onboarding task 015 slice 4e) need of a row that goes through every entry of
/// <see cref="RecordInvariants.Entries"/>: a loading identity, a team that owns it, the BFF's answer that says so, and a stored row as
/// a load left it.
/// </summary>
internal static class OwnerFixture
{
    public static readonly Guid LoadingIdentity = Guid.Parse("e1000000-0000-0000-0000-00000000000e");

    public static readonly Guid OwnerTeam = Guid.Parse("e2000000-0000-0000-0000-00000000000e");

    public static readonly Guid Creator = Guid.Parse("e3000000-0000-0000-0000-00000000000e");

    /// <summary>The row version every fixture reads a parent at.</summary>
    public const string ParentVersion = "7001";

    /// <summary>A context whose rows are written by <see cref="LoadingIdentity"/>.</summary>
    public static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-owner")
    {
        LoadingIdentityId = LoadingIdentity,
    };

    public static EntityReference Team(Guid id) => new("team", id);

    /// <summary>The two owner facts: <see cref="Answer"/>, and <see cref="OwnerTeam"/> is in scope; and no active field-mapping profile
    /// for any table, so that a test of another row maps nothing.</summary>
    /// <param name="types">Record type ids and the tables they name.</param>
    /// <param name="intermediates">The stamps the records a row is filed under give.</param>
    /// <param name="plans">The field-mapping rules; by default there are none.</param>
    /// <param name="answer">The owner's answer; by default <see cref="Answer"/>.</param>
    public static IReferenceFactLoader[] Loaders(
        IReadOnlyDictionary<Guid, string>? types = null,
        IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>? intermediates = null,
        Func<MappingPlanKey, MappingPlan>? plans = null,
        Func<OwnerQuestion, OwnerAnswer>? answer = null) =>
    [
        new FactLoader<OwnerQuestion, OwnerAnswer>(
            OwnerAnswer.Fact, answer ?? (question => Answer(question, types, intermediates))),
        new FactLoader<Guid, OwnerTeamScope>(
            OwnerScopeCheck.TeamScope, team => team == OwnerTeam ? OwnerTeamScope.InScope : OwnerTeamScope.Undetermined),
        new FactLoader<MappingPlanKey, MappingPlan>(MappingPlan.Fact, plans ?? (_ => MappingPlan.NoProfile)),
    ];

    /// <summary>The answer the BFF gives when every record is ordinary: <see cref="OwnerTeam"/>, decided over the parents the row ends
    /// with (a pair's record and what an intermediate gives are filled first), or a refusal when nothing says whose the row is: no
    /// parent that decides it, no core record in the pair and no acting user. A contact is the customer's.</summary>
    public static OwnerAnswer Answer(
        OwnerQuestion question,
        IReadOnlyDictionary<Guid, string>? types = null,
        IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>? intermediates = null)
    {
        var parents = ParentsAtTheEnd(question, types, intermediates);
        var hasSource = question.Table == RecordOwnershipResolver.ContactEntity
                        || question.ActingUserId is not null
                        || question.Parents.Any(p => !RecordOwnershipResolver.IsSecureOnlyParent(question.Table, p.Column))
                        || (question.PairTypeId is { } type && types is not null && types.TryGetValue(type, out var named)
                            && CoreAncestorTaxonomy.IsCoreRecordEntity(named));
        return hasSource ? OwnerAnswer.Owned(OwnerTeam, parents) : OwnerAnswer.Refused(RecordOwnerRefusal.NoOwnerSource, parents);
    }

    /// <summary>The row's stored row as a load left it and the writer reads it back: changed last by <see cref="LoadingIdentity"/>,
    /// owned by <see cref="OwnerTeam"/>, explicitly not Secure, its filing read, a message's thread read too, its creator mapped. A
    /// Create is returned as it is.</summary>
    public static InvariantRow AsLoaded(InvariantRow row)
    {
        if (row.Operation.StoredRow is not { } held)
            return row;

        var stored = new Entity(held.LogicalName, held.Id) { RowVersion = held.RowVersion };
        foreach (var (column, value) in held.Attributes)
            stored[column] = value;
        stored["modifiedby"] = new EntityReference("systemuser", LoadingIdentity);
        stored["modifiedonbehalfby"] = null;
        stored["ownerid"] = Team(OwnerTeam);
        if (RecordColumnSets.R1SecureRootTables.Contains(held.LogicalName))
            stored["sprk_issecure"] = false;
        string[] thread = held.LogicalName == RecordThreadFiling.CommunicationTable ? ["sprk_communicationthread"] : [];
        foreach (var column in FilingColumns(held.LogicalName).Concat(thread).Where(c => !stored.Contains(c)))
            stored[column] = null;

        return row with
        {
            MappedCreatorId = Creator,
            Operation = row.Operation.Read is { } read
                ? InvariantOperation.Update(stored, read)
                : InvariantOperation.Update(stored),
        };
    }

    /// <summary>A value of the kind the column holds: a reference by id for an ownership lookup, else a text.</summary>
    public static object ValueFor(string table, string column) =>
        OwnershipLookups.ByTable.TryGetValue(table, out var lookups) && lookups.FirstOrDefault(l => l.Column == column) is { Target: { } target }
            ? new EntityReference(target, Guid.Parse("e4000000-0000-0000-0000-00000000000e"))
            : "value";

    /// <summary>The table's ownership lookups and, where it has one, its regarding pair.</summary>
    public static IEnumerable<string> FilingColumns(string table) =>
        OwnershipLookups.ByTable[table].Select(l => l.Column).Concat(RecordColumnSets.R1RegardingPairTables.Contains(table)
            ? [RecordColumnSets.RegardingPairTypeColumn, RecordColumnSets.RegardingPairIdColumn]
            : []);

    /// <summary>The ownership parents a row with this question ends with.</summary>
    public static IReadOnlyList<(string Table, Guid Id)> ParentsAtTheEnd(
        OwnerQuestion question,
        IReadOnlyDictionary<Guid, string>? types,
        IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>? intermediates)
    {
        var targets = OwnershipLookups.ByTable[question.Table].Select(l => l.Target).ToHashSet();
        var parents = question.Parents.Select(p => (p.Table, p.Id)).ToList();

        void Fill(string table, Guid id)
        {
            if (targets.Contains(table) && parents.All(p => p.Table != table))
                parents.Add((table, id));
        }

        if (question.PairTypeId is { } type && types is not null && types.TryGetValue(type, out var named))
            Fill(named, question.PairRecordId!.Value);
        foreach (var (table, id) in question.Parents.Select(p => (p.Table, p.Id)))
        {
            if (intermediates is not null
                && intermediates.TryGetValue(new IntermediateRowKey(table, id), out var row)
                && row.Kind == CoreAncestorRowKind.Derived)
            {
                foreach (var stamp in row.Stamps)
                    Fill(stamp.EntityType, stamp.RecordId);
            }
        }

        return parents;
    }

    /// <summary>A loader that answers every key with <paramref name="answer"/> and records what was asked. Test classes that run at the
    /// same time share one (<see cref="RecordNumberFixture.Registry"/>), so the record takes several writers.</summary>
    internal sealed class FactLoader<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, Func<TKey, TValue> answer)
        : ReferenceFactLoader<TKey, TValue>
        where TKey : notnull
    {
        private readonly ConcurrentQueue<TKey> _asked = [];

        public IReadOnlyCollection<TKey> Asked => _asked;

        public override ReferenceFactKind<TKey, TValue> Kind => kind;

        protected override Task<IReadOnlyDictionary<TKey, TValue>> LoadAsync(
            IReadOnlyCollection<TKey> keys, InvariantWriteContext context, CancellationToken ct)
        {
            foreach (var key in keys)
                _asked.Enqueue(key);
            return Task.FromResult<IReadOnlyDictionary<TKey, TValue>>(keys.ToDictionary(k => k, answer, kind.KeyComparer));
        }
    }
}
