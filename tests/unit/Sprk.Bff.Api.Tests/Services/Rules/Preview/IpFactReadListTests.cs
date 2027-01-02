using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Contract.Api.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary><see cref="IpFactReadList"/>: exactly the columns the readers of an IP right ask for and find rows by.</summary>
public class IpFactReadListTests
{
    private static readonly Guid Reason = Guid.Parse("a4144000-0000-4000-8000-000000000003");
    private static readonly Guid BffApplication = Guid.Parse("a4144000-0000-4000-8000-000000000004");
    private static readonly Guid BffUser = Guid.Parse("a4144000-0000-4000-8000-000000000005");
    private static readonly Guid Unit = Guid.Parse("a4144000-0000-4000-8000-000000000006");
    private static readonly Guid Team = Guid.Parse("a4144000-0000-4000-8000-000000000007");

    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);

    [Fact]
    public async Task TheList_IsExactlyWhatTheReadersOfARunAskFor()
    {
        var world = Scenario().World;
        var asked = Listen(world);

        var proof = await IpFactProofWorld.OverAsync(world.Entities);
        asked.Should().BeEmpty("no row is read for the proof");
        var team = await IpSecureTeam.FindAsync(proof, new IpSecureTeamStatement.Team(Unit, "Unit", Team, "Team"), CancellationToken.None);
        var reader = new IpFactPageReader(proof, InMemoryEntityWorld.ApplicationIdentity,
            IpReinstatementSamples.Reader(proof.Entities, bffApplicationIds: new HashSet<Guid> { BffApplication }),
            await IpFactReferenceTables.LoadAsync(proof, CancellationToken.None), _ => Task.FromResult(team), NullLogger<IpFactPageReader>.Instance);
        var page = await reader.ReadAsync([IpFactsScenario.Open, IpFactsScenario.ReadableTarget], Now, CancellationToken.None);
        var toStore = await reader.StillOrdinaryAsync(page, CancellationToken.None);
        var events = new RulesEventPageReader(proof, InMemoryEntityWorld.ApplicationIdentity, new IpSecureTeamStatement.Team(Unit, "Unit", Team, "Team"));
        AddEvent(world);
        (await events.ReadAsync(page, CancellationToken.None)).Rows.Should().ContainSingle();
        AskById(world, asked);

        // Every reader had something to read, so none left a column out because it had no reason to ask.
        toStore.Items.Should().HaveCount(2).And.Equal(page.Items);
        world.Questions.GroupBy(q => q.Table).Where(q => q.All(one => one.Rows.Count == 0)).Should().BeEmpty();
        TheList().Should().OnlyHaveUniqueItems().And.BeEquivalentTo(asked);
    }

    /// <summary>The BFF's readers of the same facts, which the documents are held equal to.</summary>
    [Fact]
    public async Task TheList_IsExactlyWhatTheBffsReadersAskFor()
    {
        var scenario = Scenario();
        var world = scenario.World;
        var asked = Listen(world);

        // The facts of a right, as the background system reads them.
        var source = IpFactHarness.SourceFor(scenario, s => s.Insider(), bffApplicationIds: new HashSet<Guid> { BffApplication }).Source;
        (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Status.Should().Be(IpFactReadStatus.Found);

        // Whether a right is ordinary: the right itself, and what is above it.
        var right = new QueryExpression(IpRightParents.RightTable) { ColumnSet = new ColumnSet([.. OrdinaryIpRightChain.Columns]) };
        right.Criteria.AddCondition("sprk_iprightid", ConditionOperator.Equal, IpFactsScenario.Open);
        var row = (await world.Entities.Object.RetrieveMultipleAsync(right, CancellationToken.None)).Entities.Single();
        await IpRightParents.ReadAsync(world.Entities.Object, [row], CancellationToken.None);

        // The Secure Record owner team.
        await IpSecureTeam.FindAsync(await IpFactProofWorld.OverAsync(world.Entities), new IpSecureTeamStatement.Team(Unit, "Unit", Team, "Team"), CancellationToken.None);
        AskById(world, asked);

        // The BFF reads more of a wizard run than a document needs.
        var runColumns = new[] { IpWizardRunWriter.RunIdColumn, IpWizardRunWriter.FamilyColumn, IpWizardRunWriter.StatusColumn }.Select(c => $"{IpWizardRunWriter.Table}.{c}").ToList();
        asked.Should().Contain(runColumns);
        asked.RemoveWhere(a => a.StartsWith(IpWizardRunWriter.Table + ".", StringComparison.Ordinal) && !runColumns.Contains(a));

        // The BFF reads Actions and Tasks with more columns, and its readers of them are not run here.
        TheList().Where(c => !c.StartsWith(RulesEventColumns.Table + ".", StringComparison.Ordinal) && !c.StartsWith(RulesEventColumns.TypeTable + ".", StringComparison.Ordinal))
            .Should().BeEquivalentTo(asked);
    }

    /// <summary>An empty one means "made for nobody", so a run that may not read it does not start (<see cref="IpFactReadProofTests"/>).</summary>
    [Fact]
    public void TheList_HoldsWhomARowWasMadeFor_AndItsAccessPermission() =>
        IpFactReadList.ByTable["sprk_event"].Should().Contain(["sprk_createdbyperson", "sprk_accesspermission"]);

    /// <summary>An ordinary Action about the open right, with a type.</summary>
    private static void AddEvent(InMemoryEntityWorld world)
    {
        var type = Guid.NewGuid();
        world.Add("sprk_eventtype_ref", type, ("sprk_eventtypecode", "ACTION"), ("sprk_catalogkind", InMemoryEntityWorld.Opt(100000000)));
        world.Add("sprk_event", Guid.NewGuid(), ("sprk_regardingipright", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_eventtypecode", "ACTION"),
            ("sprk_eventtype_ref", InMemoryEntityWorld.Ref("sprk_eventtype_ref", type)), ("owninguser", InMemoryEntityWorld.Ref("systemuser", BffUser)), ("versionnumber", 1L));
    }

    private static IEnumerable<string> TheList() => IpFactReadList.ByTable.SelectMany(t => t.Value.Select(c => $"{t.Key}.{c}"));

    /// <summary>Every column that is asked for or found by from now on ("table.column"), but for the row's own id.</summary>
    private static HashSet<string> Listen(InMemoryEntityWorld world)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        world.QueryFault = query =>
        {
            query.ColumnSet.AllColumns.Should().BeFalse();
            query.LinkEntities.Should().BeEmpty("a link would read a table this test does not see");
            Ask(asked, query.EntityName, query.ColumnSet.Columns.Concat(ConditionsOf(query.Criteria)).Concat(query.Orders.Select(o => o.AttributeName)));
        };
        return asked;
    }

    /// <summary>Adds what was read by id: a user is.</summary>
    private static void AskById(InMemoryEntityWorld world, HashSet<string> asked)
    {
        foreach (var byId in world.Entities.Invocations.Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync)))
            Ask(asked, (string)byId.Arguments[0], (string[])byId.Arguments[2]);
    }

    private static void Ask(HashSet<string> asked, string table, IEnumerable<string> columns) =>
        asked.UnionWith(columns.Where(c => c != table + "id").Select(c => $"{table}.{c}"));

    private static IEnumerable<string> ConditionsOf(FilterExpression filter) =>
        filter.Conditions.Select(c => c.AttributeName).Concat(filter.Filters.SelectMany(ConditionsOf));

    /// <summary>A right with something of everything, so that every reader has a reason to ask: a parent, a child, links, the parent of a filing date, a first filing right, a run, renewals
    /// of which a person made one, and a reinstatement. All of it is ordinary.</summary>
    private static IpFactsScenario Scenario()
    {
        var scenario = IpFactAssemblyTests.FullScenario(100000001);
        var w = scenario.World;
        w.Row("sprk_ipright", IpFactsScenario.Open)["sprk_closedreasonid"] = InMemoryEntityWorld.Ref("sprk_ipclosedreason_ref", Reason);
        w.Add("sprk_ipclosedreason_ref", Reason, ("sprk_code", "LAPSED"));

        // The BFF changed the reinstatement last, so a user's kind is part of the answer.
        w.Add("systemuser", BffUser, ("applicationid", BffApplication));
        w.Row(IpReinstatementRecord.Table, w.IdsOf(IpReinstatementRecord.Table).Single())["modifiedby"] = new EntityReference("systemuser", BffUser);

        w.Add("businessunit", Unit, ("name", "Unit"));
        w.Add("team", Team, ("name", "Team"), ("businessunitid", new EntityReference("businessunit", Unit)), ("teamtype", new OptionSetValue(0)), ("isdefault", false));
        IpFactPageReaderTests.MakeOrdinary(w);
        return scenario;
    }
}
