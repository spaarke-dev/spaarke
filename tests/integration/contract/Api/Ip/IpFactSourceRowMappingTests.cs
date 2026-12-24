using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061: the Dataverse-row-to-document mapping of <see cref="IpFactSource"/>, which the builder tests do not cover (they
/// feed the builder rows directly). The rows come from <see cref="InMemoryEntityWorld"/> with the real column names, so a mistyped column on a
/// type-specific table (trademark classes, design items, renewals, closed reasons, numbers, planning) fails here. Read as the background run, so
/// the access rules (their own tests) are out of the way.
/// </summary>
/// <remarks>Scope (one justification line): the stated read path from stored rows to the contract document, and the engine's reader reading it.</remarks>
public class IpFactSourceRowMappingTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);

    [Fact]
    public async Task StoredRows_AreMappedIntoTheContractDocument_AndTheEnginesReaderReadsIt()
    {
        var scenario = new IpFactsScenario();
        var w = scenario.World;
        var closed = Guid.Parse("a0610000-0000-4000-8000-0000000000c5");
        w.Add("sprk_ipclosedreason_ref", closed, ("sprk_code", "NON_PROVISIONAL_FILED"), ("sprk_continuedinlaterfilings", true),
            ("sprk_st27state", InMemoryEntityWorld.Opt(659490001)), ("sprk_contentversion", "ip-ref-test.2"));
        var right = w.Row("sprk_ipright", IpFactsScenario.Open);
        right["sprk_closedreasonid"] = InMemoryEntityWorld.Ref("sprk_ipclosedreason_ref", closed);
        right["sprk_lifecycle"] = InMemoryEntityWorld.Opt(659490003);
        right["sprk_applicationnumbernorm"] = "18200001";
        right["sprk_identitynumbernorm"] = "18200001";
        right["sprk_claimscount"] = 20;
        right["sprk_allowancedate"] = InMemoryEntityWorld.Day("2026-11-01");
        right["sprk_nationalphaseentrydate"] = InMemoryEntityWorld.Day("2026-07-20");
        right["sprk_entitysize"] = InMemoryEntityWorld.Opt(100000001);
        right["sprk_renewalinstruction"] = InMemoryEntityWorld.Opt(659490002);
        right["sprk_renewalscope"] = InMemoryEntityWorld.Opt(659490001); // Monitor only (task 064h)
        w.Add("sprk_iptrademarkclass", Guid.NewGuid(), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_niceclass", 9),
            ("sprk_niceedition", "12-2026"), ("sprk_filingbasis", InMemoryEntityWorld.Opt(100000000)), ("sprk_status", InMemoryEntityWorld.Opt(100000000)),
            ("sprk_firstusedate", InMemoryEntityWorld.Day("2024-06-01")));
        w.Add("sprk_ipdesignitem", Guid.NewGuid(), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_itemnumber", 1),
            ("sprk_locarnoclass", "02-02"), ("sprk_status", InMemoryEntityWorld.Opt(100000000)));
        // Task 063 (uac-r2 063a AGREE follow-up 1): a W3 row, at its W3 id (only those count).
        w.Add("sprk_iprenewal", IpRenewalRowId.RowIdOf(IpFactsScenario.Open, null, 3),
            ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_periodnumber", 3),
            ("sprk_outcome", InMemoryEntityWorld.Opt(100000000)), ("sprk_paidon", InMemoryEntityWorld.Day("2026-10-05")),
            ("createdby", InMemoryEntityWorld.Ref("systemuser", InMemoryEntityWorld.ApplicationIdentity)));
        var source = new IpFactSource(w.Entities.Object, new CallerRecordAccessProbeDouble(),
            new IpWizardRunWriter(w.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
            IpReinstatementSamples.Reader(w.Entities.Object), NullLogger<IpFactSource>.Instance);

        var result = await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());

        result.Status.Should().Be(IpFactReadStatus.Found);
        var doc = result.Document!.Value;
        doc.GetProperty("status").GetProperty("closedReasonCode").GetString().Should().Be("NON_PROVISIONAL_FILED");
        doc.GetProperty("status").GetProperty("closedReasonContinued").GetBoolean().Should().BeTrue();
        doc.GetProperty("status").GetProperty("lifecycle").GetString().Should().Be("CLOSED");
        doc.GetProperty("numbers").GetProperty("applicationNormalised").GetString().Should().Be("18200001");
        doc.GetProperty("claimsCount").GetInt32().Should().Be(20);
        doc.GetProperty("entitySize").GetString().Should().Be("SMALL");
        doc.GetProperty("dates").GetProperty("allowance").GetString().Should().Be("2026-11-01");
        doc.GetProperty("dates").GetProperty("nationalPhaseEntry").GetString().Should().Be("2026-07-20");
        var tmClass = doc.GetProperty("classes").EnumerateArray().Single();
        tmClass.GetProperty("niceClass").GetInt32().Should().Be(9);
        tmClass.GetProperty("filingBasisCode").GetString().Should().Be("US-1A");
        tmClass.GetProperty("firstUseDate").GetString().Should().Be("2024-06-01");
        doc.GetProperty("designItems").EnumerateArray().Single().GetProperty("locarnoClass").GetString().Should().Be("02-02");
        doc.GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(3);
        doc.GetProperty("renewal").GetProperty("lastPaidOn").GetString().Should().Be("2026-10-05");
        doc.GetProperty("renewalInstruction").GetProperty("code").GetString().Should().Be("DO_NOT_RENEW");
        doc.GetProperty("renewalInstruction").GetProperty("source").GetString().Should().Be("RIGHT");
        doc.GetProperty("renewalScope").GetProperty("code").GetString().Should().Be("MONITOR_ONLY");
        doc.GetProperty("renewalScope").GetProperty("source").GetString().Should().Be("RIGHT");
        doc.GetProperty("referenceRelease").GetString().Should().Contain("ip-ref-test.1").And.Contain("ip-ref-test.2");
        IpFactDocument.Read(doc).RightId.Should().Be(IpFactsScenario.Open);
    }

    [Fact]
    public async Task RenewalScope_OfTheFamily_IsReadFromItsRow_WhenTheRightSetsNone()
    {
        // Task 064h: the family's sprk_renewalscope is selected and mapped (an unmapped column would read as the Engine-managed default).
        var scenario = new IpFactsScenario();
        var w = scenario.World;
        w.Row("sprk_ipfamily", IpFactsScenario.FamilyId)["sprk_renewalscope"] = InMemoryEntityWorld.Opt(659490002); // Off
        var source = new IpFactSource(w.Entities.Object, new CallerRecordAccessProbeDouble(),
            new IpWizardRunWriter(w.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
            IpReinstatementSamples.Reader(w.Entities.Object), NullLogger<IpFactSource>.Instance);

        var result = await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());

        var scope = result.Document!.Value.GetProperty("renewalScope");
        scope.GetProperty("code").GetString().Should().Be("OFF");
        scope.GetProperty("source").GetString().Should().Be("FAMILY");

        w.Row("sprk_ipright", IpFactsScenario.Open)["sprk_renewalscope"] = InMemoryEntityWorld.Opt(659490000);
        var again = (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Document!.Value.GetProperty("renewalScope");
        again.GetProperty("code").GetString().Should().Be("ENGINE_MANAGED", "the right wins");
        again.GetProperty("source").GetString().Should().Be("RIGHT");
    }

    [Fact]
    public async Task RenewalRows_MapTheirIdCreatorOnBehalfOfDesignItemAndPeriodsCovered_IntoTheRenewalHistory()
    {
        // Task 063 (uac-r2 pass 1 F2): the fact source selects the row id and the columns the history is judged by. A W3 row of period 3 paid as a
        // block of 2 records through 4; a row a person created (period 30) and a design item's row (period 20) change nothing. Each column,
        // unmapped, moves a number below or makes the history unreadable.
        var scenario = new IpFactsScenario();
        var w = scenario.World;
        var me = InMemoryEntityWorld.ApplicationIdentity;
        var person = Guid.Parse("a0630000-0000-4000-8000-0000000000d1");
        var right = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open);
        w.Add("sprk_iprenewal", IpRenewalRowId.RowIdOf(IpFactsScenario.Open, null, 3), ("sprk_rightid", right),
            ("sprk_periodnumber", 3), ("sprk_periodscovered", 2), ("sprk_outcome", InMemoryEntityWorld.Opt(100000000)),
            ("sprk_paidon", InMemoryEntityWorld.Day("2026-10-05")), ("createdby", InMemoryEntityWorld.Ref("systemuser", me)));
        var item = Guid.NewGuid();
        w.Add("sprk_iprenewal", IpRenewalRowId.RowIdOf(IpFactsScenario.Open, item, 20), ("sprk_rightid", right), ("sprk_periodnumber", 20),
            ("sprk_designitemid", InMemoryEntityWorld.Ref("sprk_ipdesignitem", item)), ("sprk_outcome", InMemoryEntityWorld.Opt(100000000)),
            ("createdby", InMemoryEntityWorld.Ref("systemuser", me)));
        w.Add("systemuser", person);
        w.Add("sprk_iprenewal", Guid.NewGuid(), ("sprk_rightid", right), ("sprk_periodnumber", 30),
            ("createdby", InMemoryEntityWorld.Ref("systemuser", person)));
        var source = new IpFactSource(w.Entities.Object, new CallerRecordAccessProbeDouble(),
            new IpWizardRunWriter(w.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
            IpReinstatementSamples.Reader(w.Entities.Object), NullLogger<IpFactSource>.Instance);

        var doc = (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Document!.Value;

        var renewal = doc.GetProperty("renewal");
        renewal.GetProperty("lastRecordedPeriod").GetInt32().Should().Be(4, "period 3, through sprk_periodscovered 2");
        renewal.GetProperty("lastPaidPeriod").GetInt32().Should().Be(4);
        renewal.GetProperty("openPeriodNumber").ValueKind.Should().Be(JsonValueKind.Null, "the person's row at period 30 is not an open period");

        // The same row on a person's behalf: createdonbehalfby is mapped too.
        w.Row("sprk_iprenewal", IpRenewalRowId.RowIdOf(IpFactsScenario.Open, null, 3))["createdonbehalfby"] = InMemoryEntityWorld.Ref("systemuser", person);
        (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Document!.Value.TryGetProperty("renewal", out _).Should().BeFalse();
    }

    [Fact]
    public async Task APendingDocument_IsReadByTheEnginesReader_AndSaysItsLinksAreUnavailable()
    {
        var scenario = new IpFactsScenario();
        var runId = Guid.Parse("a0610000-0000-4000-8000-0000000000c9");
        scenario.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_filingbatchid"] = runId.ToString("D");
        scenario.World.Add("sprk_ipwizardrun", Guid.NewGuid(), ("sprk_runid", runId.ToString("D")), ("sprk_status", InMemoryEntityWorld.Opt(100000000)),
            ("sprk_linkspending", true), ("sprk_regardingipfamily", InMemoryEntityWorld.Ref("sprk_ipfamily", IpFactsScenario.FamilyId)));
        var source = new IpFactSource(scenario.World.Entities.Object, new CallerRecordAccessProbeDouble(),
            new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
            IpReinstatementSamples.Reader(scenario.World.Entities.Object), NullLogger<IpFactSource>.Instance);

        var doc = (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Document!.Value;

        doc.GetProperty("linksPending").GetBoolean().Should().BeTrue();
        IpFactDocument.Read(doc).RightId.Should().Be(IpFactsScenario.Open);
        doc.ValueKind.Should().Be(JsonValueKind.Object);
    }
}
