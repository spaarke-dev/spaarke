using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary><see cref="IpFactReadList"/>: exactly the columns the readers of an IP right ask for and find rows by.</summary>
public class IpFactReadListTests
{
    private static readonly Guid Parent = Guid.Parse("a4144000-0000-4000-8000-000000000001");
    private static readonly Guid RunId = Guid.Parse("a4144000-0000-4000-8000-000000000002");
    private static readonly Guid Reason = Guid.Parse("a4144000-0000-4000-8000-000000000003");
    private static readonly Guid BffApplication = Guid.Parse("a4144000-0000-4000-8000-000000000004");
    private static readonly Guid BffUser = Guid.Parse("a4144000-0000-4000-8000-000000000005");
    private static readonly Guid Unit = Guid.Parse("a4144000-0000-4000-8000-000000000006");
    private static readonly Guid Team = Guid.Parse("a4144000-0000-4000-8000-000000000007");

    [Fact]
    public async Task TheList_IsExactlyWhatTheReadersAskFor()
    {
        var scenario = Scenario();
        var world = scenario.World;
        var asked = new HashSet<string>(StringComparer.Ordinal);
        void Ask(string table, IEnumerable<string> columns) => asked.UnionWith(columns.Where(c => c != table + "id").Select(c => $"{table}.{c}"));
        world.QueryFault = query =>
        {
            query.ColumnSet.AllColumns.Should().BeFalse();
            query.LinkEntities.Should().BeEmpty("a link would read a table this test does not see");
            Ask(query.EntityName, query.ColumnSet.Columns.Concat(ConditionsOf(query.Criteria)));
        };

        // The facts of a right, as the background system reads them.
        var source = IpFactHarness.SourceFor(scenario, s => s.Insider(), bffApplicationIds: new HashSet<Guid> { BffApplication }).Source;
        (await source.ReadAsync(IpFactsScenario.Open, Instant.FromUtc(2026, 12, 13, 9, 0), FactCaller.ForBackgroundRun())).Status.Should().Be(IpFactReadStatus.Found);

        // Whether a right is ordinary: the right itself, and what is above it.
        var right = new QueryExpression(IpRightParents.RightTable) { ColumnSet = new ColumnSet([.. OrdinaryIpRightChain.Columns]) };
        right.Criteria.AddCondition("sprk_iprightid", ConditionOperator.Equal, IpFactsScenario.Open);
        var row = (await world.Entities.Object.RetrieveMultipleAsync(right, CancellationToken.None)).Entities.Single();
        await IpRightParents.ReadAsync(world.Entities.Object, [row], CancellationToken.None);

        // The Secure Record owner team.
        await IpSecureTeam.FindAsync(world.Entities.Object, new IpSecureTeamStatement.Team(Unit, "Unit", Team, "Team"), CancellationToken.None);

        // A user is read by id.
        foreach (var byId in world.Entities.Invocations.Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync)))
            Ask((string)byId.Arguments[0], (string[])byId.Arguments[2]);

        // The BFF reads more of a wizard run than a document needs.
        var runColumns = new[] { IpWizardRunWriter.RunIdColumn, IpWizardRunWriter.FamilyColumn, IpWizardRunWriter.StatusColumn }.Select(c => $"{IpWizardRunWriter.Table}.{c}").ToList();
        asked.Should().Contain(runColumns);
        asked.RemoveWhere(a => a.StartsWith(IpWizardRunWriter.Table + ".", StringComparison.Ordinal) && !runColumns.Contains(a));

        IpFactReadList.ByTable.SelectMany(t => t.Value.Select(c => $"{t.Key}.{c}")).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(asked);
    }

    [Fact]
    public void TheColumnsOfAWizardRun_AreTheBffWriters()
    {
        IpWizardRunColumns.Table.Should().Be(IpWizardRunWriter.Table);
        IpWizardRunColumns.RunIdColumn.Should().Be(IpWizardRunWriter.RunIdColumn);
        IpWizardRunColumns.FamilyColumn.Should().Be(IpWizardRunWriter.FamilyColumn);
        IpWizardRunColumns.StatusColumn.Should().Be(IpWizardRunWriter.StatusColumn);
    }

    private static IEnumerable<string> ConditionsOf(FilterExpression filter) =>
        filter.Conditions.Select(c => c.AttributeName).Concat(filter.Filters.SelectMany(ConditionsOf));

    /// <summary>A right with something of everything, so that every reader has a reason to ask.</summary>
    private static IpFactsScenario Scenario()
    {
        var scenario = new IpFactsScenario();
        var w = scenario.World;
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2026-07-15");
        var open = w.Row("sprk_ipright", IpFactsScenario.Open);
        open["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        open["sprk_filingbatchid"] = RunId.ToString("D");
        open["sprk_closedreasonid"] = InMemoryEntityWorld.Ref("sprk_ipclosedreason_ref", Reason);
        w.Add("sprk_ipclosedreason_ref", Reason, ("sprk_code", "LAPSED"));
        w.Add("sprk_ipwizardrun", Guid.NewGuid(), ("sprk_runid", RunId.ToString("D")), ("sprk_status", InMemoryEntityWorld.Opt(100000001)),
            ("sprk_regardingipfamily", InMemoryEntityWorld.Ref("sprk_ipfamily", IpFactsScenario.FamilyId)));

        // A renewal row of a person, and a reinstatement the BFF changed last: both make a user's kind part of the answer.
        IpRenewalHistoryCases.StoreUsers(w);
        var renewal = IpRenewalHistoryCases.Row(IpFactsScenario.Open, 1, IpFactCodes.OutcomePaid, creator: IpRenewalHistoryCases.Person, id: Guid.NewGuid());
        w.Add(renewal.LogicalName, renewal.Id, renewal.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        w.Add("systemuser", BffUser, ("applicationid", BffApplication));
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(IpFactsScenario.Open, 2));
        record["modifiedby"] = new EntityReference("systemuser", BffUser);
        IpReinstatementSamples.Store(w, record);

        w.Add("businessunit", Unit, ("name", "Unit"));
        w.Add("team", Team, ("name", "Team"), ("businessunitid", new EntityReference("businessunit", Unit)), ("teamtype", new OptionSetValue(0)), ("isdefault", false));
        return scenario;
    }
}
