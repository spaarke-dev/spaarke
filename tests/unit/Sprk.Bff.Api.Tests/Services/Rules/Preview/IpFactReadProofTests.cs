using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Data;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary><see cref="IpFactReadProof"/>: one column or one table that is not proven, or not answered, ends the run, and no row was read before.</summary>
public class IpFactReadProofTests
{
    private static readonly Guid Me = Guid.Parse("a4143000-0000-4000-8000-000000000001");

    public static TheoryData<string, string> EveryColumn()
    {
        var data = new TheoryData<string, string>();
        foreach (var (table, columns) in IpFactReadList.ByTable)
        {
            foreach (var column in columns)
                data.Add(table, column);
        }

        return data;
    }

    public static TheoryData<string> EveryTable() => new(IpFactReadList.ByTable.Keys);

    // ── The proof is complete ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EverythingProven_Passes_ByAProfileOfTheUserOrOfATeam(bool throughTeam)
    {
        var world = new ProofWorld { GrantsComeThroughATeam = throughTeam };
        foreach (var (table, columns) in IpFactReadList.ByTable)
        {
            foreach (var column in columns)
            {
                world.Secured.Add((table, column));
                world.Granted.Add((table, column));
            }
        }

        await world.ProveAsync();

        world.HeldAsked.Should().Be(1, "one question for all tables");
        world.AdministratorAsked.Should().Be(0);
    }

    // ── One column ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryColumn))]
    public async Task OneSecuredColumnWithoutAProfile_EndsTheRun(string table, string column)
    {
        var world = new ProofWorld { IsAdministrator = true };
        world.Secured.Add((table, column));

        await ShouldEndAsync(world, IpFactReadProof.ColumnNotReadableCode, $"{table}.{column}");
        world.AdministratorAsked.Should().Be(0, "the role is not taken for a profile");
    }

    [Theory]
    [MemberData(nameof(EveryColumn))]
    public async Task OneColumnThatIsNotThere_OrNotToldWhetherSecured_EndsTheRun(string table, string column)
    {
        var missing = new ProofWorld();
        missing.Missing.Add((table, column));
        await ShouldEndAsync(missing, IpFactReadProof.ColumnNotFoundCode, $"{table}.{column}");

        var notTold = new ProofWorld();
        notTold.NotTold.Add((table, column));
        await ShouldEndAsync(notTold, IpFactReadProof.SecuredNotToldCode, $"{table}.{column}");
    }

    [Fact]
    public async Task AProfileForTheSameColumnOfAnotherTable_ProvesNothing()
    {
        var world = new ProofWorld();
        world.Secured.Add(("sprk_ipright", "sprk_familyid"));
        world.Granted.Add(("sprk_ipownership", "sprk_familyid"));

        await ShouldEndAsync(world, IpFactReadProof.ColumnNotReadableCode, "sprk_ipright.sprk_familyid");
    }

    // ── One table ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryTable))]
    public async Task OneTableBelowTheWholeOrganisation_EndsTheRun(string table)
    {
        HeldPrivilege?[] notWhole =
        [
            null,
            new(Guid.Empty, PrivilegeDepth.Basic, false, Guid.NewGuid()),
            new(Guid.Empty, PrivilegeDepth.Local, false, Guid.NewGuid()),
            new(Guid.Empty, PrivilegeDepth.Deep, false, Guid.NewGuid()),
            new(Guid.Empty, PrivilegeDepth.Global, true, Guid.NewGuid()),
            new(Guid.Empty, (PrivilegeDepth)9, false, Guid.NewGuid()),
        ];

        foreach (var held in notWhole)
        {
            var world = new ProofWorld { IsAdministrator = true };
            world.HeldOn[table] = held is null ? [] : [held];
            await ShouldEndAsync(world, IpFactReadProof.NotWholeTableCode, table);
        }
    }

    [Fact]
    public async Task ALineForTheWholeOrganisation_CountsBesideALimitedOne()
    {
        var world = new ProofWorld();
        world.HeldOn["sprk_ipright"] =
            [new(Guid.Empty, PrivilegeDepth.Basic, false, Guid.NewGuid()), new(Guid.Empty, PrivilegeDepth.Global, false, Guid.NewGuid())];

        await world.ProveAsync();
    }

    [Theory]
    [InlineData(PrivilegeDepth.Basic, false, false)]
    [InlineData(PrivilegeDepth.Local, false, false)]
    [InlineData(PrivilegeDepth.Deep, false, false)]
    [InlineData(PrivilegeDepth.Global, false, true)]
    [InlineData(PrivilegeDepth.Global, true, false)]
    [InlineData((PrivilegeDepth)9, false, false)]
    public void APrivilege_ReachesEveryRow_OnlyForTheWholeOrganisationWithoutAFilter(PrivilegeDepth depth, bool filtered, bool every) =>
        new HeldPrivilege(Guid.NewGuid(), depth, filtered, Guid.Empty).ReachesEveryRow.Should().Be(every);

    // ── No answer ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the own user is not known", "the run's own user")]
    [InlineData("the own user is empty", "the run's own user")]
    [InlineData("the own user fails", "the run's own user")]
    [InlineData("the profiles fail", "the secured columns of sprk_ipright")]
    [InlineData("the held privileges fail", "the run's own user")]
    [InlineData("the held privileges are null", "the run's own user")]
    public async Task AQuestionWithoutAnAnswer_EndsTheRun(string what, string named)
    {
        var world = new ProofWorld { Broken = what };
        world.Secured.Add(("sprk_ipright", "sprk_familyid"));
        world.Granted.Add(("sprk_ipright", "sprk_familyid"));

        await ShouldEndAsync(world, IpFactReadProof.NotAnsweredCode, named);
    }

    [Theory]
    [MemberData(nameof(EveryTable))]
    public async Task ATableWithoutAnAnswer_EndsTheRun(string table)
    {
        foreach (var what in new[] { "the columns fail", "the columns are null", "the privileges fail", "the privileges are null", "the privileges name no Read" })
            await ShouldEndAsync(new ProofWorld { Broken = what, BrokenTable = table }, IpFactReadProof.NotAnsweredCode, table);
    }

    [Fact]
    public async Task ATimeout_EndsTheRun_AndTheCallersOwnCancellationIsHandedOn()
    {
        await ShouldEndAsync(new ProofWorld { Broken = "a timeout" }, IpFactReadProof.NotAnsweredCode, "the run's own user");

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await ((Func<Task>)(() => new ProofWorld { Broken = "a timeout" }.ProveAsync(stopped.Token))).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Nothing is read before ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithTheSdksOwnSource_OnlyTheOwnUserAndTheProfilesAreRead()
    {
        var world = new ProofWorld();
        world.Secured.Add(("sprk_ipright", "sprk_familyid"));
        world.Granted.Add(("sprk_ipright", "sprk_familyid"));
        var read = new List<string>();
        world.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                read.Add(query.EntityName);
                return query.EntityName switch
                {
                    "systemuser" => new EntityCollection([new Entity("systemuser", Me)]),
                    "fieldpermission" => new EntityCollection([new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "sprk_ipright", ["attributelogicalname"] = "sprk_familyid" }]),
                    _ => throw new InvalidOperationException(query.EntityName),
                };
            });

        await IpFactReadProof.ProveAsync(world.Entities.Object, new SdkColumnReadPermissionSource(world.Entities.Object), CancellationToken.None);

        read.Should().Equal("systemuser", "fieldpermission");
    }

    private static async Task ShouldEndAsync(ProofWorld world, string code, string named)
    {
        var ended = (await ((Func<Task>)(() => world.ProveAsync())).Should().ThrowAsync<IpRunCannotStartException>()).Which;
        ended.Code.Should().Be(code);
        ended.Message.Should().Contain(named);
        world.Entities.Invocations.Select(i => i.Method.Name).Except(
            [nameof(IGenericEntityService.GetColumnMetadataAsync), nameof(IGenericEntityService.GetTablePrivilegesAsync), nameof(IGenericEntityService.GetHeldPrivilegesAsync)])
            .Should().BeEmpty("no row is read before the proof is complete");
    }

    /// <summary>An environment in which everything is proven, but for what a test changes. A read of rows is not set up, so it fails (strict).</summary>
    private sealed class ProofWorld : IColumnReadPermissionSource
    {
        private readonly Dictionary<string, Guid> _readPrivileges = IpFactReadList.ByTable.Keys.ToDictionary(table => table, _ => Guid.NewGuid());

        internal ProofWorld()
        {
            Entities.Setup(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) => Columns(table));
            Entities.Setup(e => e.GetTablePrivilegesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) => Privileges(table));
            Entities.Setup(e => e.GetHeldPrivilegesAsync(Me, It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, IReadOnlyCollection<string> names, CancellationToken _) => Held(names));
        }

        internal Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        internal HashSet<(string Table, string Column)> Secured { get; } = [];

        internal HashSet<(string Table, string Column)> Granted { get; } = [];

        internal HashSet<(string Table, string Column)> Missing { get; } = [];

        internal HashSet<(string Table, string Column)> NotTold { get; } = [];

        /// <summary>What the user holds on a table instead of Read for the whole organisation; each line gets the table's own privilege id.</summary>
        internal Dictionary<string, HeldPrivilege[]> HeldOn { get; } = [];

        internal bool GrantsComeThroughATeam { get; init; }

        internal bool IsAdministrator { get; init; }

        internal string? Broken { get; init; }

        internal string? BrokenTable { get; init; }

        internal int AdministratorAsked { get; private set; }

        internal int HeldAsked { get; private set; }

        internal Task ProveAsync(CancellationToken ct = default) => IpFactReadProof.ProveAsync(Entities.Object, this, ct);

        private bool Breaks(string what, string? table = null) => Broken == what && BrokenTable == table;

        private IReadOnlyDictionary<string, ColumnMetadata> Columns(string table)
        {
            if (Breaks("the columns fail", table))
                throw new TimeoutException();
            return Breaks("the columns are null", table)
                ? null!
                : IpFactReadList.ByTable[table].Where(c => !Missing.Contains((table, c)))
                    .ToDictionary(c => c, c => new ColumnMetadata(c, null, null, NotTold.Contains((table, c)) ? null : Secured.Contains((table, c)), null));
        }

        private IReadOnlyList<TablePrivilege> Privileges(string table)
        {
            if (Breaks("the privileges fail", table))
                throw new TimeoutException();
            if (Breaks("the privileges are null", table))
                return null!;
            var write = new TablePrivilege(Guid.NewGuid(), "prvWrite" + table, "Write");
            return Breaks("the privileges name no Read", table) ? [write] : [write, new(_readPrivileges[table], "prvRead" + table, "Read")];
        }

        private IReadOnlyList<HeldPrivilege> Held(IReadOnlyCollection<string> names)
        {
            HeldAsked++;
            if (Breaks("the held privileges fail"))
                throw new TimeoutException();
            return Breaks("the held privileges are null")
                ? null!
                : [.. _readPrivileges.Where(p => names.Contains("prvRead" + p.Key)).SelectMany(p =>
                    (HeldOn.GetValueOrDefault(p.Key) ?? [new(p.Value, PrivilegeDepth.Global, false, Guid.NewGuid())]).Select(line => line with { Id = p.Value }))];
        }

        public Task<Guid?> ReadOwnUserIdAsync(CancellationToken ct) => Broken switch
        {
            "the own user is not known" => Task.FromResult<Guid?>(null),
            "the own user is empty" => Task.FromResult<Guid?>(Guid.Empty),
            "the own user fails" => throw new TimeoutException(),
            "a timeout" => throw new TaskCanceledException(),
            _ => Task.FromResult<Guid?>(Me),
        };

        public Task<bool> HoldsSystemAdministratorAsync(Guid user, CancellationToken ct)
        {
            AdministratorAsked++;
            return Task.FromResult(IsAdministrator);
        }

        public Task<IReadOnlyCollection<string>> ColumnsGrantingReadAsync(
            Guid user, string table, IReadOnlyCollection<string> columns, bool throughTeam, CancellationToken ct)
        {
            if (Breaks("the profiles fail"))
                throw new TimeoutException();
            user.Should().Be(Me);
            return Task.FromResult<IReadOnlyCollection<string>>(
                throughTeam == GrantsComeThroughATeam ? columns.Where(c => Granted.Contains((table, c))).ToList() : []);
        }
    }
}
