using System.Reflection;
using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary><see cref="IpFactReadProof"/>: one column or one table that is not proven, or not answered, ends the run, and no row was read before.</summary>
public class IpFactReadProofTests
{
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

    // ── The proof is a type ─────────────────────────────────────────────────────────────────────

    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [Fact]
    public void OnlyProveAsync_MakesAProof()
    {
        var proof = typeof(IpFactReadProof);
        proof.IsSealed.Should().BeTrue();
        proof.GetConstructors(Declared).Where(c => !c.IsStatic).Should().ContainSingle().Which.IsPrivate.Should().BeTrue();
        proof.GetMethods(Declared).Select(m => m.Name).Should().NotContain("<Clone>$", "a record could be copied with another connection");
        proof.GetProperties(Declared).Should().OnlyContain(p => p.SetMethod == null);

        static bool Names(Type type, Type named) => type == named || type.GetGenericArguments().Any(a => Names(a, named));
        proof.Assembly.GetTypes().SelectMany(t => t.GetMethods(Declared)).Where(m => Names(m.ReturnType, proof))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").Should().BeEquivalentTo("IpFactReadProof.ProveAsync", "IpFactReadProof.ProveWithAsync");
    }

    [Fact]
    public void WhatReadsForARun_TakesTheProof_AndNoConnection()
    {
        foreach (var reader in new[] { typeof(IpFactPageReader), typeof(IpFactReferenceTables), typeof(IpSecureTeam), typeof(RulesEventPageReader) })
        {
            var open = reader.GetMethods(Declared).Cast<MethodBase>().Concat(reader.GetConstructors(Declared)).Where(m => !m.IsPrivate)
                .Select(m => m.GetParameters().Select(p => p.ParameterType).ToList()).ToList();

            open.Should().ContainSingle(types => types.Contains(typeof(IpFactReadProof)), reader.Name);
            open.SelectMany(types => types).Should().NotContain(typeof(IGenericEntityService), reader.Name);
        }
    }

    [Fact]
    public async Task TheProof_HoldsTheConnectionItWasMadeFor_ForReadsOnly()
    {
        var world = new InMemoryEntityWorld { PageSize = 1 };
        world.Add("team", Guid.NewGuid());
        world.Add("team", Guid.NewGuid());

        var proof = await IpFactProofWorld.OverAsync(world.Entities);

        world.Questions.Should().BeEmpty("no row is read for the proof");
        (await proof.Entities.RetrieveMultipleAsync(new QueryExpression("team"))).Entities.Should().HaveCount(2, "a query is read to its end");
        world.Questions.Select(q => q.Page).Should().Equal(1, 2);
        await proof.Entities.Invoking(e => e.DeleteAsync("team", Guid.NewGuid())).Should().ThrowAsync<NotSupportedException>();
    }

    // ── The proof is complete ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EverythingProven_Passes_ByAProfileOfTheUserOrOfATeam(bool throughTeam)
    {
        var world = new IpFactProofWorld { GrantsComeThroughATeam = throughTeam };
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
        var world = new IpFactProofWorld { IsAdministrator = true };
        world.Secured.Add((table, column));

        await ShouldEndAsync(world, IpFactReadProof.ColumnNotReadableCode, $"{table}.{column}");
        world.AdministratorAsked.Should().Be(0, "the role is not taken for a profile");
    }

    [Theory]
    [MemberData(nameof(EveryColumn))]
    public async Task OneColumnThatIsNotThere_OrNotToldWhetherSecured_EndsTheRun(string table, string column)
    {
        var missing = new IpFactProofWorld();
        missing.Missing.Add((table, column));
        await ShouldEndAsync(missing, IpFactReadProof.ColumnNotFoundCode, $"{table}.{column}");

        var notTold = new IpFactProofWorld();
        notTold.NotTold.Add((table, column));
        await ShouldEndAsync(notTold, IpFactReadProof.SecuredNotToldCode, $"{table}.{column}");
    }

    [Fact]
    public async Task AProfileForTheSameColumnOfAnotherTable_ProvesNothing()
    {
        var world = new IpFactProofWorld();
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
            var world = new IpFactProofWorld { IsAdministrator = true };
            world.HeldOn[table] = held is null ? [] : [held];
            await ShouldEndAsync(world, IpFactReadProof.NotWholeTableCode, table);
        }
    }

    [Fact]
    public async Task ALineForTheWholeOrganisation_CountsBesideALimitedOne()
    {
        var world = new IpFactProofWorld();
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
        var world = new IpFactProofWorld { Broken = what };
        world.Secured.Add(("sprk_ipright", "sprk_familyid"));
        world.Granted.Add(("sprk_ipright", "sprk_familyid"));

        await ShouldEndAsync(world, IpFactReadProof.NotAnsweredCode, named);
    }

    [Theory]
    [MemberData(nameof(EveryTable))]
    public async Task ATableWithoutAnAnswer_EndsTheRun(string table)
    {
        foreach (var what in new[] { "the columns fail", "the columns are null", "the privileges fail", "the privileges are null", "the privileges name no Read" })
            await ShouldEndAsync(new IpFactProofWorld { Broken = what, BrokenTable = table }, IpFactReadProof.NotAnsweredCode, table);
    }

    [Fact]
    public async Task ATimeout_EndsTheRun_AndTheCallersOwnCancellationIsHandedOn()
    {
        await ShouldEndAsync(new IpFactProofWorld { Broken = "a timeout" }, IpFactReadProof.NotAnsweredCode, "the run's own user");

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await ((Func<Task>)(() => new IpFactProofWorld { Broken = "a timeout" }.ProveAsync(stopped.Token))).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Nothing is read before ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARunsOwnProof_AsksItsOwnConnection_ForTheOwnUserAndTheProfilesOnly()
    {
        var world = new IpFactProofWorld();
        world.Secured.Add(("sprk_ipright", "sprk_familyid"));
        world.Granted.Add(("sprk_ipright", "sprk_familyid"));
        var read = new List<string>();
        world.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                read.Add(query.EntityName);
                return query.EntityName switch
                {
                    "systemuser" => new EntityCollection([new Entity("systemuser", IpFactProofWorld.Me)]),
                    "fieldpermission" => new EntityCollection([new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "sprk_ipright", ["attributelogicalname"] = "sprk_familyid" }]),
                    _ => throw new InvalidOperationException(query.EntityName),
                };
            });

        await IpFactReadProof.ProveAsync(world.Entities.Object, CancellationToken.None);

        read.Should().Equal("systemuser", "fieldpermission");
    }

    private static async Task ShouldEndAsync(IpFactProofWorld world, string code, string named)
    {
        var ended = (await ((Func<Task>)(() => world.ProveAsync())).Should().ThrowAsync<IpRunCannotStartException>()).Which;
        ended.Code.Should().Be(code);
        ended.Message.Should().Contain(named);
        world.Entities.Invocations.Select(i => i.Method.Name).Except(
            [nameof(IGenericEntityService.GetColumnMetadataAsync), nameof(IGenericEntityService.GetTablePrivilegesAsync), nameof(IGenericEntityService.GetHeldPrivilegesAsync)])
            .Should().BeEmpty("no row is read before the proof is complete");
    }
}
