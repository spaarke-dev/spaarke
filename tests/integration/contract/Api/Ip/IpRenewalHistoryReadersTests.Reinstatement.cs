using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b (fact contract 1.9.0): after a reinstatement the fact document, W3 and the engine's own check of its facts
/// against the rows (<see cref="RenewalInputsReader.RecordAsync"/>) still count the same stored rows alike.
/// </summary>
public sealed partial class IpRenewalHistoryReadersTests
{
    /// <summary>Whether the engine finds the document's facts and the right's rows to agree: it records a plan's inputs only then.</summary>
    private static async Task<bool> AgreesAsync(IpFactsScenario scenario, JsonElement document)
    {
        var reader = new RenewalInputsReader(scenario.World.Entities.Object, new ServiceCollection().BuildServiceProvider(), TimeProvider.System,
            RenewalGuards.Switch(true), NullLogger<RenewalInputsReader>.Instance);
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = Guid.NewGuid().ToString("D"), ActionTypeCode = "ASSET.GRANT.RECORDED" },
            AsOf = new LocalDate(2026, 12, 13),
            EngineVersion = "test",
            CalendarVersions = [],
            Intents = [],
            Diagnostics = [],
        };
        return await reader.RecordAsync(plan, RenewalReleaseTestData.Holding("ANY", 1).Content!, "sha256:" + new string('1', 64),
            IpFactMapper.Map(document, Now, null, FactSource.Ip), "ASSET.GRANT.RECORDED", new LocalDate(2026, 1, 1), Right, CancellationToken.None) is not null;
    }

    /// <summary>Period 3 is paid; period 4 is open, or a block of 4 and 5 is.</summary>
    [Theory]
    [InlineData(null, false, 4, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(4, false, null, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(3, false, 4, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(4, true, 4, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(5, true, null, IpRenewalPeriodRules.WrittenCode)]
    public async Task TheDocument_W3_AndTheEnginesCheck_CountTheSameOpenPeriod_WithAndWithoutAReinstatement(int? lapsedPeriod, bool block, int? open, string next)
    {
        var scenario = Scenario();
        Store(scenario, IpRenewalHistoryCases.Row(Right, 3, IpFactCodes.OutcomePaid));
        var row = IpRenewalHistoryCases.Row(Right, 4);
        Store(scenario, block ? IpRenewalHistoryCases.With(row, "sprk_periodscovered", 2) : row);
        if (lapsedPeriod is not null)
            IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, lapsedPeriod)));

        var doc = await DocumentAsync(scenario);
        var renewal = doc.GetProperty("renewal");

        (Number(renewal, "lastRecordedPeriod"), Number(renewal, "lastPaidPeriod"), Number(renewal, "openPeriodNumber")).Should().Be((3, 3, open));
        renewal.TryGetProperty("reinstatement", out _).Should().Be(lapsedPeriod is not null);
        (await W3Async(scenario, 6)).Should().Be(next);
        (await AgreesAsync(scenario, doc)).Should().BeTrue();
    }

    /// <summary>
    /// Contract 1.10.0: the document and the engine count the last Not payable period alike, by the same judge, through the last period a row covers and with the
    /// rows a reinstatement left behind. The other renewal facts keep their meaning, and W3 takes the period after it.
    /// </summary>
    [Theory]
    [InlineData("none", null, null)]
    [InlineData("one period", null, 4)]
    [InlineData("a block of 4 and 5", null, 5)]
    [InlineData("a block of 4 and 5", 5, 5)]
    [InlineData("two, the higher one first", null, 5)]
    [InlineData("of a design item", null, null)]
    [InlineData("by a person", null, null)]
    public async Task TheDocument_W3_AndTheEnginesCheck_CountTheSameLastNotPayablePeriod(string rows, int? lapsedPeriod, int? expected)
    {
        const long notPayable = IpFactCodes.OutcomeNotPayable;
        var scenario = Scenario();
        Store(scenario, IpRenewalHistoryCases.Row(Right, 3, IpFactCodes.OutcomePaid));
        switch (rows)
        {
            case "one period": Store(scenario, IpRenewalHistoryCases.Row(Right, 4, notPayable)); break;
            case "a block of 4 and 5": Store(scenario, IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(Right, 4, notPayable), "sprk_periodscovered", 2)); break;
            case "two, the higher one first":
                Store(scenario, IpRenewalHistoryCases.Row(Right, 5, notPayable));
                Store(scenario, IpRenewalHistoryCases.Row(Right, 4, notPayable));
                break;
            case "of a design item": Store(scenario, IpRenewalHistoryCases.Row(Right, 4, notPayable, item: IpRenewalHistoryCases.Item)); break;
            case "by a person": Store(scenario, IpRenewalHistoryCases.Row(Right, 4, notPayable, creator: IpRenewalHistoryCases.Person)); break;
        }

        if (lapsedPeriod is not null)
            IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, lapsedPeriod)));

        var doc = await DocumentAsync(scenario);
        var renewal = doc.GetProperty("renewal");

        renewal.TryGetProperty("lastNotPayablePeriod", out _).Should().Be(expected is not null, "it is left out when there is none");
        if (expected is not null)
            Number(renewal, "lastNotPayablePeriod").Should().Be(expected);
        (Number(renewal, "lastRecordedPeriod"), Number(renewal, "lastPaidPeriod"), Number(renewal, "openPeriodNumber")).Should().Be((3, 3, null));
        (await W3Async(scenario, 6)).Should().Be(IpRenewalPeriodRules.WrittenCode);
        // The engine reads its own application's rows alone, so a person's row is a matter of the document.
        if (rows is not ("by a person" or "of a design item"))
            (await AgreesAsync(scenario, doc)).Should().BeTrue();
    }

    [Fact]
    public async Task ANotPayablePeriod_ThatTakesAnotherOutcome_LeavesTheFact_AndTheEngineSeesTheChange()
    {
        var scenario = Scenario();
        Store(scenario, IpRenewalHistoryCases.Row(Right, 4, IpFactCodes.OutcomeNotPayable));
        var row = Store(scenario, IpRenewalHistoryCases.Row(Right, 5, IpFactCodes.OutcomeNotPayable));
        var before = await DocumentAsync(scenario);
        Number(before.GetProperty("renewal"), "lastNotPayablePeriod").Should().Be(5);

        scenario.World.Row(row.LogicalName, row.Id)["sprk_outcome"] = InMemoryEntityWorld.Opt(IpFactCodes.OutcomePaid);

        (await AgreesAsync(scenario, before)).Should().BeFalse("the control: a row that changed since is seen");
        var after = await DocumentAsync(scenario);
        (Number(after.GetProperty("renewal"), "lastNotPayablePeriod"), Number(after.GetProperty("renewal"), "lastPaidPeriod")).Should().Be((4, 5));
        (await AgreesAsync(scenario, after)).Should().BeTrue();
    }

    /// <summary>Period 5 lapsed and its row was never given an outcome; period 6 was paid. The right then lapsed and was reinstated a second time.</summary>
    [Theory]
    [InlineData(5, null, true, 5, null, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(null, 5, true, 5, null, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(5, null, false, null, 5, IpRenewalPeriodRules.PeriodNotOpenCode)]
    public async Task ASkippedPeriod_StaysSkippedAfterTheNextReinstatement(int? first, int? second, bool firstIsTrusted, int? limit, int? open, string seven)
    {
        var scenario = Scenario();
        Store(scenario, IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(Right, 5), "sprk_pipeline", InMemoryEntityWorld.Opt(IpRenewalDecisionRules.PipelineLapsed)));
        Store(scenario, IpRenewalHistoryCases.Row(Right, 6, IpFactCodes.OutcomePaid));
        var older = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, first, "2026-11-01", "1"), "2026-11-02");
        IpReinstatementSamples.Store(scenario.World, firstIsTrusted ? older : IpReinstatementSamples.ChangedForAPerson(older));
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, second, "2026-12-01", "2"), "2026-12-02"));

        var doc = await DocumentAsync(scenario);

        var renewal = doc.GetProperty("renewal");
        var reinstatement = renewal.GetProperty("reinstatement");
        reinstatement.GetProperty("reinstatedOn").GetString().Should().Be("2026-12-01");
        (Number(reinstatement, "lapsedPeriod"), Number(reinstatement, "skippedThroughPeriod"), Number(renewal, "openPeriodNumber")).Should().Be((second, limit, open));
        (await W3Async(scenario, 7)).Should().Be(seven);
        (await AgreesAsync(scenario, doc)).Should().BeTrue();
        var warnings = _factLog.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        if (firstIsTrusted)
            warnings.Should().BeEmpty();
        else
            warnings.Should().ContainSingle().Which.Should().Contain(older.Id.ToString("D")).And.Contain(IpReinstatementRecord.ChangedCode);
    }

    [Fact]
    public async Task ADocumentReadBeforeTheReinstatement_AgreesWithItsOwnFacts_AndARowPaidSinceDoesNot()
    {
        var scenario = Scenario();
        var row = Store(scenario, IpRenewalHistoryCases.Row(Right, 4));
        var before = await DocumentAsync(scenario);
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4)));
        var after = await DocumentAsync(scenario);

        (await AgreesAsync(scenario, before)).Should().BeTrue("the skip limit comes from the facts, not from a new read");
        (await AgreesAsync(scenario, after)).Should().BeTrue();

        scenario.World.Row(row.LogicalName, row.Id)["sprk_outcome"] = InMemoryEntityWorld.Opt(IpFactCodes.OutcomePaid);
        (await AgreesAsync(scenario, after)).Should().BeFalse("the control: a row that changed since is seen");
    }

    [Fact]
    public async Task AReinstatementThatIsNotTrusted_IsNoFact_AndW3RefusesFinally()
    {
        var scenario = Scenario();
        Store(scenario, IpRenewalHistoryCases.Row(Right, 4));
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4, "2026-11-01", "1"), "2026-11-02"));
        IpReinstatementSamples.Store(scenario.World,
            IpReinstatementSamples.ChangedForAPerson(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4, "2026-12-01", "2"), "2026-12-02")));

        var doc = await DocumentAsync(scenario);

        Unavailable(doc).Should().Equal("renewal.reinstatement");
        doc.GetProperty("renewal").TryGetProperty("reinstatement", out _).Should().BeFalse("nor the older one");
        Number(doc.GetProperty("renewal"), "openPeriodNumber").Should().Be(4);
        _factLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message
            .Should().Contain(Right.ToString("D")).And.Contain(IpReinstatementRecord.ChangedCode);
        (await W3Async(scenario, 5)).Should().Be(IpRenewalPeriodRules.ReinstatementNotTrustedCode);
        (await AgreesAsync(scenario, doc)).Should().BeTrue();
    }

    /// <summary>One right's reinstatement record was changed last by an identity that cannot be looked up now, so only that right's answer is Unavailable.</summary>
    private static void CannotBeCheckedNow(IpFactsScenario scenario, Guid right)
    {
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, 4));
        record["modifiedby"] = new EntityReference("systemuser", Guid.NewGuid());
        IpReinstatementSamples.Store(scenario.World, record);
    }

    /// <summary>Every read of the source, for a right with a parent; each caller may read both.</summary>
    private async Task<object> ReadAsync(IpFactsScenario scenario, string by)
    {
        var probe = scenario.Insider();
        probe.AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprights", Parent, Spaarke.Dataverse.AccessRights.Read);
        var (source, _) = IpFactHarness.SourceFor(scenario, _ => probe, _factLog);
        return by switch
        {
            "the background run" => await source.ReadAsync(Right, Now, FactCaller.ForBackgroundRun()),
            "a user" => await source.ReadAsync(Right, Now, IpFactHarness.UserCaller()),
            "the route" => await source.ReadAfterAccessCheckAsync(Right, Now, IpFactHarness.RouteContext(Right), CancellationToken.None),
            "a batch" => await source.ReadManyAsync([Right], Now, IpFactHarness.UserCaller()),
            _ => throw new ArgumentOutOfRangeException(nameof(by), by, null),
        };
    }

    /// <summary>"Cannot be read now" is a failed read for every caller, of the right and of its parent alike, as a renewal row's creator that cannot be read is. The cause alone says which of
    /// the two it was: the engine tries again after this one whichever way its renewal switch stands (task 405d).</summary>
    [Theory]
    [InlineData("the background run", false)]
    [InlineData("the background run", true)]
    [InlineData("a user", false)]
    [InlineData("a user", true)]
    [InlineData("the route", false)]
    [InlineData("the route", true)]
    [InlineData("a batch", false)]
    [InlineData("a batch", true)]
    public async Task AReinstatementThatCannotBeReadNow_FailsTheRead_AsItsNeighboursDo(string by, bool ofTheParent)
    {
        IpFactsScenario WithParent()
        {
            var scenario = Scenario();
            scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-15");
            scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
            return scenario;
        }

        var judged = ofTheParent ? Parent : Right;
        var neighbour = WithParent();
        Store(neighbour, IpRenewalHistoryCases.Row(judged, 4, creator: IpRenewalHistoryCases.Person));
        neighbour.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);
        var expected = (await FluentActions.Awaiting(() => ReadAsync(neighbour, by)).Should().ThrowAsync<Exception>()).Which;
        IpReinstatementUnreadException.IsCauseOf(expected).Should().BeFalse();
        _factLog.Entries.Clear();

        var scenario = WithParent();
        CannotBeCheckedNow(scenario, judged);

        var fault = (await FluentActions.Awaiting(() => ReadAsync(scenario, by)).Should().ThrowAsync<Exception>()).Which;
        fault.GetType().Should().Be(expected.GetType());
        IpReinstatementUnreadException.IsCauseOf(fault).Should().BeTrue();
        _factLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should()
            .Contain(judged.ToString("D")).And.Contain(IpRenewalPeriodRules.ReinstatementUnavailableCode);
    }

    [Fact]
    public async Task ACancelledReadOfTheReinstatement_StaysACancellation()
    {
        var scenario = Scenario();
        using var cancelled = new CancellationTokenSource();
        var source = new IpFactSource(scenario.World.Entities.Object, scenario.Insider(),
            new IpWizardRunWriter(scenario.World.Entities.Object, new TestInfrastructure.RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
            IpReinstatementSamples.Reader(scenario.World.Entities.Object, ct =>
            {
                cancelled.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Guid.Empty);
            }), _factLog);

        await FluentActions.Awaiting(() => source.ReadAsync(Right, Now, FactCaller.ForBackgroundRun(), cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
        _factLog.Entries.Should().BeEmpty();
    }

    /// <summary>A parent's reinstatement that is not trusted is no failed read: the right's document is given.</summary>
    [Fact]
    public async Task AParentsReinstatementThatIsNotTrusted_LeavesTheDocument()
    {
        var scenario = Scenario();
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-15");
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.ChangedForAPerson(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Parent, 4))));

        var doc = await DocumentAsync(scenario);

        Unavailable(doc).Should().BeEmpty("the fact is the right's own; the parent's last paid facts do not depend on it");
        doc.GetProperty("parent").TryGetProperty("lastPaidPeriod", out _).Should().BeTrue();
        _factLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain(Parent.ToString("D"));
    }

    [Fact]
    public async Task ABatch_WithOneReinstatedRight_SkipsForThatRightAlone_AndAnswersAsTheSingleRead()
    {
        var scenario = new IpFactsScenario();
        IpRenewalHistoryCases.StoreUsers(scenario.World);
        foreach (var right in new[] { Right, IpRenewalHistoryCases.OtherRight })
            Store(scenario, IpRenewalHistoryCases.Row(right, 4));
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4)));
        var (source, _) = IpFactHarness.SourceFor(scenario, s => s.Insider());

        var batch = await source.ReadManyAsync([Right, IpRenewalHistoryCases.OtherRight], Now, IpFactHarness.UserCaller());

        batch.Should().HaveCount(2);
        foreach (var item in batch)
        {
            var renewal = item.Document.GetProperty("renewal");
            var reinstated = item.RightId == Right;
            renewal.TryGetProperty("reinstatement", out _).Should().Be(reinstated);
            Number(renewal, "openPeriodNumber").Should().Be(reinstated ? null : 4);
            renewal.GetRawText().Should().Be((await source.ReadAsync(item.RightId, Now, FactCaller.ForBackgroundRun())).Document!.Value.GetProperty("renewal").GetRawText());
        }
    }
}
