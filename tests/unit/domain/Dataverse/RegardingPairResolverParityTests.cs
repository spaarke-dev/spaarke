using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// #3396 (task 069 review): the report job's first look at a row (<see cref="DanglingRegardingPairReportJob.Classify"/>) agrees
/// with what the REAL <see cref="RecordContainerResolver"/> does with that row — not with a restatement of its rules. For every
/// walked table and every column the walk compares the pair with, and every typed party column, the same row is handed to the
/// resolver (with Dataverse doubled: any row it reads exists, not secure, filed under nothing) and to the job.
/// </summary>
/// <remarks>
/// <para><b>The baseline</b> is the same row with no pair. A pair that names the typed record (or the party) must leave the
/// resolver's answer exactly as the baseline (rule 3: it adds nothing), and the job must skip it. A pair naming another record
/// must make the resolver refuse: ambiguous (rule 4), or, where the baseline is already refused because that link is HELD, the
/// same refusal (the walk refuses before it reads the pair) — and the job must flag it <c>typedDisagrees</c>.</para>
/// </remarks>
public sealed class RegardingPairResolverParityTests
{
    private static readonly Guid RecordId = Guid.Parse("33960000-0000-4000-8000-0000000000d1");
    private static readonly Guid BusinessUnitId = Guid.Parse("33960000-0000-4000-8000-0000000000d2");
    private static readonly Guid TypedId = Guid.Parse("33960000-0000-4000-8000-0000000000d3");
    private static readonly Guid OtherId = Guid.Parse("33960000-0000-4000-8000-0000000000d4");
    private static readonly Guid MatterTypeRef = Guid.Parse("33960000-0000-4000-8000-0000000000d5");

    /// <summary>spaarke-ip-module-r1 task 032c: the family every right in this harness names (FR-09).</summary>
    private static readonly Guid FamilyOfEveryRight = Guid.Parse("33960000-0000-4000-8000-0000000000d6");
    private const string BusinessUnitContainer = "b!parity-business-unit-container-000";

    private static readonly IReadOnlyList<RecordContainerResolver.RegardingPairTable> Tables =
        RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables;

    public static TheoryData<string, string> ComparedColumns()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in Tables)
        {
            foreach (var (column, _) in table.ComparedLinks)
            {
                data.Add(table.Table, column);
            }
        }

        return data;
    }

    public static TheoryData<string, string> PartyColumns()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in Tables)
        {
            foreach (var column in table.PartyColumns)
            {
                data.Add(table.Table, column);
            }
        }

        return data;
    }

    [Fact]
    public void TheTheoriesCoverEveryWalkedColumn()
    {
        ComparedColumns().Count().Should().Be(Tables.Sum(t => t.ComparedLinks.Length)).And.BeGreaterThan(50);
        PartyColumns().Count().Should().Be(Tables.Sum(t => t.PartyColumns.Length)).And.BeGreaterThan(10);
    }

    [Fact]
    public async Task NonVacuity_EveryRootLinkReachesThePair_SoRule4IsExercised()
    {
        var rootLinks = Tables.SelectMany(t => t.ComparedLinks
                .Where(l => RecordContainerResolver.ChildAncestorLinks.KindOf(l.Target) == RecordContainerResolver.ChildAncestorLinks.RecordKind.Root)
                .Select(l => (Table: t, l.Column, l.Target)))
            .ToList();
        rootLinks.Should().HaveCountGreaterThan(20);

        foreach (var (table, column, target) in rootLinks)
        {
            (await RefusalOf(table.Table, Row(table, (column, target), pair: OtherId)))!.Code
                .Should().Be(RecordContainerResolver.AncestorAmbiguousCode, $"{table.Table}.{column}");
        }
    }

    [Theory]
    [MemberData(nameof(ComparedColumns))]
    public async Task ATypedLinkAndAPairNamingAnother_TheResolverRefuses_AndTheJobFlagsTypedDisagrees(string tableName, string column)
    {
        var table = Tables.Single(t => t.Table == tableName);
        var target = table.ComparedLinks.First(l => l.Column == column).Target;

        var baseline = await RefusalOf(tableName, Row(table, (column, target), pair: null));
        var row = Row(table, (column, target), pair: OtherId);
        var refusal = await RefusalOf(tableName, row);

        refusal.Should().NotBeNull($"{tableName}.{column} set and the pair naming another record is a row the walk cannot follow");
        if (baseline is null)
        {
            // spaarke-ip-module-r1 task 032c (option 1a): a link to an ordinary IP family resolves like a matter link, so it
            // takes this branch too.
            refusal!.Code.Should().Be(RecordContainerResolver.AncestorAmbiguousCode, $"{tableName}.{column}: rule 4");
        }
        else
        {
            // A HELD link: the walk refuses the row before it reads the pair, so the pair changes nothing.
            baseline.Code.Should().Be(RecordContainerResolver.AncestorUnverifiableCode, $"{tableName}.{column}");
            refusal!.Code.Should().Be(baseline.Code, $"{tableName}.{column}");
        }

        var finding = DanglingRegardingPairReportJob.Classify(row, table);
        finding.Should().NotBeNull($"{tableName}.{column}");
        finding!.TypedDisagrees.Should().BeTrue($"{tableName}.{column}");
        finding.PairId.Should().Be(OtherId);
    }

    [Theory]
    [MemberData(nameof(ComparedColumns))]
    public async Task ATypedLinkAndAPairNamingIt_TheResolverAnswersAsWithoutThePair_AndTheJobSkipsIt(string tableName, string column)
    {
        var table = Tables.Single(t => t.Table == tableName);
        var target = table.ComparedLinks.First(l => l.Column == column).Target;

        var baseline = await RefusalOf(tableName, Row(table, (column, target), pair: null));
        var row = Row(table, (column, target), pair: TypedId);
        var refusal = await RefusalOf(tableName, row);

        refusal?.Code.Should().Be(baseline?.Code, $"{tableName}.{column}: rule 3, the pair names the typed record and adds nothing");
        if (baseline is null)
        {
            refusal.Should().BeNull($"{tableName}.{column}");
        }

        DanglingRegardingPairReportJob.Classify(row, table).Should().BeNull($"{tableName}.{column}");
    }

    [Theory]
    [MemberData(nameof(PartyColumns))]
    public async Task APartyAndAPairNamingIt_TheResolverDoesNotRefuse_AndTheJobSkipsIt(string tableName, string column)
    {
        var table = Tables.Single(t => t.Table == tableName);

        var row = Row(table, (column, "contact"), pair: TypedId);
        var refusal = await RefusalOf(tableName, row);

        refusal.Should().BeNull($"{tableName}.{column}: rule 3, the pair names the row's own party, which adds nothing");
        DanglingRegardingPairReportJob.Classify(row, table).Should().BeNull($"{tableName}.{column}");
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The record under resolution: its one link set to <see cref="TypedId"/>, and the pair (id, and matter type) when given.</summary>
    private static Entity Row(RecordContainerResolver.RegardingPairTable table, (string Column, string Target) link, Guid? pair)
    {
        var row = new Entity(table.Table, RecordId)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId),
            ["sprk_issecure"] = false,
            [link.Column] = new EntityReference(link.Target, TypedId),
        };

        if (link.Target == "sprk_ipright")
        {
            // spaarke-ip-module-r1 task 032c: a row on a right carries the right's family as its (fresh) stamp, as the restamper
            // writes it; the right itself names that family (Project).
            row["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", FamilyOfEveryRight);
        }

        if (pair is { } id)
        {
            row[RecordContainerResolver.RegardingRecordIdColumn] = id.ToString();
            if (table.HasPairTypeColumn)
            {
                row[RecordContainerResolver.RegardingRecordTypeColumn] = new EntityReference("sprk_recordtype_ref", MatterTypeRef);
            }
        }

        return row;
    }

    /// <summary>The resolver's refusal of <paramref name="row"/>, or <see langword="null"/> when it resolves.</summary>
    private static async Task<SdapProblemException?> RefusalOf(string table, Entity row)
    {
        try
        {
            await Resolver(row).ResolveForRecordAsync(table, RecordId);
            return null;
        }
        catch (SdapProblemException refusal)
        {
            return refusal;
        }
    }

    /// <summary>
    /// The REAL resolver over doubled Dataverse: the record is <paramref name="record"/> (only the requested columns, as
    /// Dataverse returns); any other row it reads exists, is not secure, carries no container and is filed under nothing; the
    /// business unit has a container; the pair's type row names <c>sprk_matter</c>.
    /// </summary>
    private static RecordContainerResolver Resolver(Entity record)
    {
        var service = new Mock<IGenericEntityService>(MockBehavior.Strict);
        service
            .Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, Guid id, string[] columns, CancellationToken _) => Task.FromResult(Project(entity, id, columns, record)));

        var securable = new HashSet<string>(["sprk_project", "sprk_matter", "sprk_workassignment"], StringComparer.Ordinal);
        var known = new HashSet<string>(
            Tables[0].ClassifiedTypes.Select(t => t.Type).Concat(Tables.Select(t => t.Table)).Concat(["businessunit", "sprk_recordtype_ref"]),
            StringComparer.Ordinal);
        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, CancellationToken _) => Task.FromResult(TestEntityCatalog.Classify(entity, securable, known)));
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlySet<string>>(securable));
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlySet<string>>(securable));

        return new RecordContainerResolver(registry.Object, service.Object, NullLogger<RecordContainerResolver>.Instance);
    }

    private static Entity Project(string entity, Guid id, string[]? columns, Entity record)
    {
        Entity row;
        if (entity == record.LogicalName && id == record.Id)
        {
            row = record;
        }
        else if (entity == "businessunit")
        {
            row = new Entity(entity, id) { ["sprk_containerid"] = BusinessUnitContainer };
        }
        else if (entity == "sprk_recordtype_ref")
        {
            row = new Entity(entity, id) { ["sprk_recordlogicalname"] = "sprk_matter" };
        }
        else if (entity == "sprk_ipright")
        {
            // spaarke-ip-module-r1 task 032c: every right names exactly one family (FR-09); the resolver refuses one that names none.
            row = new Entity(entity, id)
            {
                ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId),
                ["sprk_issecure"] = false,
                ["sprk_familyid"] = new EntityReference("sprk_ipfamily", FamilyOfEveryRight),
                ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", FamilyOfEveryRight),
            };
        }
        else
        {
            row = new Entity(entity, id)
            {
                ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId),
                ["sprk_issecure"] = false,
            };
        }

        if (columns is null)
        {
            return row;
        }

        var projected = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Where(row.Contains))
        {
            projected[column] = row[column];
        }

        return projected;
    }
}
