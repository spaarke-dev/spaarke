// ebilling-r1 task 201 (design notes/201-finance-alerts.md D1-D7; ontology-r1 conditions 1-7 and C1-C3): a matter's open spend, budget and
// utilization alerts read AS THE CALLER through SignalReadService.ReadAsync, narrowed to the core record and the finance policies
// (SignalReadNarrowing). The real reader (MatterFinanceAlertReader), the real SignalReadService and the real FinanceSignalPolicies (with the
// real PolicyVersionValidator) run over the route tests' fake Dataverse world, which applies the narrowing's conditions as Dataverse does.
using System.Security.Claims;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    private const string SpendBody = """{"type":"Threshold","subject":"sprk_matter","threshold":{"field":"sprk_totalspendtodate","operator":">=","value":1000}}""";
    private const string BudgetBody = """{"type":"Threshold","subject":"sprk_matter","threshold":{"field":"sprk_totalbudget","operator":">=","value":1}}""";

    /// <summary>An enabled, active Ontology policy with an in-force current version (task 201's finance definition reads these, app-only).</summary>
    private static Guid EnabledPolicy(World world, int ruleType, string body, string template, int severity, DateTime? inForceTo = null)
    {
        var versionId = Guid.NewGuid();
        var policy = new Entity("sprk_policy", Guid.NewGuid())
        {
            ["sprk_policycode"] = "FIN-" + versionId.ToString("N")[..6],
            ["sprk_shortname"] = "Finance rule",
            ["sprk_worktype"] = new OptionSetValue(100000001),
            ["sprk_severity"] = new OptionSetValue(severity),
            ["sprk_lane"] = new OptionSetValue(Decide),
            ["sprk_enabled"] = true,
            ["statecode"] = new OptionSetValue(0),
            ["sprk_currentversion"] = new EntityReference("sprk_policyversion", versionId),
        };
        var version = new Entity("sprk_policyversion", versionId)
        {
            ["sprk_ruletype"] = new OptionSetValue(ruleType),
            ["sprk_rulebody"] = body,
            ["sprk_messagetemplate"] = template,
        };
        if (inForceTo is { } end) version["sprk_inforceto"] = end;
        world.AppRows.Add(policy);
        world.AppRows.Add(version);
        return policy.Id;
    }

    private static Guid SpendPolicy(World world, int severity = Critical) =>
        EnabledPolicy(world, (int)RuleType.Threshold, SpendBody, "Spend to date is {{sprk_totalspendtodate}}.", severity);

    private Task<MatterFinanceAlerts> ReadAlertsAsync(World world, Guid? actingAs, Guid matterId, ClaimsPrincipal? principal = null)
    {
        _factory.World = world;
        world.ActingAs = actingAs;
        using var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IMatterFinanceAlertReader>()
            .ReadAsync(matterId, principal ?? Signed(actingAs ?? Guid.NewGuid()), CancellationToken.None);
    }

    private static int SignalFetches(World world) => world.Requests.Count(r => r.StartsWith("sprk_signals?fetchXml=", StringComparison.Ordinal));

    // ---------------------------------------------------------------------------------------------------------------
    // must fire
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Task201_AVisibleOpenFinanceThresholdSignalOnTheMatter_IsListed_WithTypeSeverityDateAndSentence()
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        var spend = SpendPolicy(world, Critical);
        var budget = EnabledPolicy(world, (int)RuleType.Threshold, BudgetBody, "Budget is {{sprk_totalbudget}}.", Warning);
        world.Signal(Decide, core: (MatterType, matter), policy: budget, firstDetected: "2026-10-12T08:00:00Z", sentence: "Budget is 0.");
        world.Signal(Decide, core: (MatterType, matter), policy: spend, firstDetected: "2026-10-03T09:30:00Z",
            sentence: "Spend to date is 1,250.00.");

        var read = await ReadAlertsAsync(world, Alice, matter);

        read.Outcome.Should().Be(MatterFinanceAlertOutcome.Ok);
        read.Alerts.Select(a => (a.SignalType, a.Severity, a.GeneratedAt, a.Message)).Should().Equal(
            [
                ("Spend", "Critical", new DateTime(2026, 10, 3, 9, 30, 0, DateTimeKind.Utc), "Spend to date is 1,250.00."),
                ("Budget", "Warning", new DateTime(2026, 10, 12, 8, 0, 0, DateTimeKind.Utc), "Budget is 0."),
            ],
            "Critical first (ontology-r1 C2: severity from the read's rank key), each typed by its policy's compared column");
        read.Alerts.Should().OnlyContain(a => a.GeneratedAt.Kind == DateTimeKind.Utc);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // must not fire
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Task201_AnotherMatter_ANonFinancePolicy_ASecureHiddenSignal_AClosedAndASuppressedSignal_AreNotListed()
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        var otherMatter = world.Matter([Alice]);
        var spend = SpendPolicy(world);
        var existence = EnabledPolicy(world, (int)RuleType.Existence, """{"type":"Existence","subject":"sprk_matter"}""", "A rule.", Critical);
        var shown = world.Signal(Decide, core: (MatterType, matter), policy: spend);

        world.Signal(Decide, core: (MatterType, otherMatter), policy: spend);                                   // another matter
        world.Signal(Decide, core: (MatterType, matter), policy: existence);                                    // not a finance policy
        world.Signal(Decide, core: (MatterType, matter));                                                       // an ordinary rule
        var secure = world.Signal(Decide, core: (MatterType, matter), policy: spend);                           // the secure rule (D-123):
        world.SignalReaders[secure] = [Bob];                                                                    //   Dataverse trims it
        var secureMatter = world.Matter([Bob]);
        world.Signal(Decide, core: (MatterType, secureMatter), policy: spend);                                  // a matter the caller cannot read
        world.Signal(Decide, core: (MatterType, matter), policy: spend, sets: ["closedToday", "closedEarlier"], // closed
            resolvedOn: world.Now.AddHours(-1));
        world.Signal(Decide, core: (MatterType, matter), policy: spend, sets: ["suppressed"],                   // suppressed
            suppressedUntil: world.Now.AddDays(3));

        var read = await ReadAlertsAsync(world, Alice, matter);

        read.Outcome.Should().Be(MatterFinanceAlertOutcome.Ok);
        read.Alerts.Should().ContainSingle("only the visible, open finance Signal on THIS matter");
        var extras = new Dictionary<Guid, WorklistItemExtras>();
        var lanes = await WithServiceAsync(world, Alice, s => s.ReadAsync(WorklistSet.Lanes, Signed(Alice), CancellationToken.None, extras,
            new SignalReadNarrowing(CoreRecord: new SignalCoreNarrowing(MatterType, matter), PolicyIds: [spend])));
        RowsOf(lanes).Select(r => r.SignalId).Should().Equal(shown);
        extras.Single().Value.PolicyId.Should().Be(spend, "ontology-r1 C2: the Signal's policy travels in the extras, not on the row");
    }

    [Fact]
    public async Task Task201_ASignalTheCallerCannotSee_GivesTheSameAnswerAsNoSignal()
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        var spend = SpendPolicy(world);
        world.Signal(Decide, core: (MatterType, matter), policy: spend);

        var bob = await ReadAlertsAsync(world, Bob, matter);
        var none = await ReadAlertsAsync(new World(), Bob, matter);

        bob.Outcome.Should().Be(MatterFinanceAlertOutcome.Ok);
        bob.Alerts.Should().BeEmpty("Bob cannot read the matter: hidden is answered as none, with no count");
        none.Outcome.Should().Be(bob.Outcome);
        none.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task Task201_NoUser_IsNoUser_AndNothingIsRead()
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        world.Signal(Decide, core: (MatterType, matter), policy: SpendPolicy(world));
        var appCalls = world.AppCalls;

        var noPrincipal = await ReadAlertsAsync(world, Alice, matter, principal: new ClaimsPrincipal(new ClaimsIdentity()));

        noPrincipal.Should().Be(MatterFinanceAlerts.NoUser);
        world.Requests.Should().BeEmpty("no caller read is made without a signed-in caller");
        world.AppCalls.Should().Be(appCalls, "and no app-only read: never an app-only fallback (ontology-r1 condition 6)");
    }

    [Fact]
    public async Task Task201_C1_ACallerWhoCannotBeResolved_WithNoFinancePolicies_IsNoUser_NeverNone()
    {
        var world = new World();
        var matter = world.Matter([Alice]);

        var unresolved = await ReadAlertsAsync(world, actingAs: null, matter, principal: Signed(Alice));

        unresolved.Outcome.Should().Be(MatterFinanceAlertOutcome.NoUser, "the empty-policy answer comes only after the caller step (C1)");
        SignalFetches(world).Should().Be(0);
    }

    [Fact]
    public async Task Task201_NoFinancePolicy_IsOkWithNone_AndNoSignalIsRead()
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        world.Signal(Decide, core: (MatterType, matter));

        var read = await ReadAlertsAsync(world, Alice, matter);

        read.Outcome.Should().Be(MatterFinanceAlertOutcome.Ok);
        read.Alerts.Should().BeEmpty();
        SignalFetches(world).Should().Be(0, "an empty policy list is \"nothing\", never \"no policy filter\" (condition 2)");
    }

    [Theory]
    [InlineData("signals")]
    [InlineData("policy versions")]
    public async Task Task201_AFault_IsNotAvailable_NeverNone(string fault)
    {
        var world = new World();
        var matter = world.Matter([Alice]);
        world.Signal(Decide, core: (MatterType, matter), policy: SpendPolicy(world));
        if (fault == "signals") world.FaultSignalSet = "decide";
        else world.FaultAppOnlyTables.Add("sprk_policyversion");

        var read = await ReadAlertsAsync(world, Alice, matter);

        read.Should().Be(MatterFinanceAlerts.NotAvailable);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // the narrowing's text
    // ---------------------------------------------------------------------------------------------------------------

    private const string GoldenFetch = "<fetch><entity name='sprk_signal'><attribute name='sprk_signalid' /><attribute name='sprk_corerecordid' />"
        + "<filter type='or'><condition attribute='sprk_lane' operator='eq' value='1' /><condition attribute='sprk_lane' operator='eq' value='2' /></filter>"
        + "<filter><condition attribute='statecode' operator='eq' value='0' /></filter>"
        + "<order attribute='sprk_signalid' /></entity></fetch>";

    [Fact]
    public void Task201_NarrowedToSignal_AndNarrowedToSignals_AreByteForByteAsBefore()
    {
        var id = Guid.Parse("12345678-0000-4000-8000-000000000201");
        var other = Guid.Parse("12345678-0000-4000-8000-000000000202");
        const string Head = "<fetch><entity name=\"sprk_signal\"><attribute name=\"sprk_signalid\" /><attribute name=\"sprk_corerecordid\" /><filter type=\"and\">";
        const string Tail = "<filter type=\"or\"><condition attribute=\"sprk_lane\" operator=\"eq\" value=\"1\" /><condition attribute=\"sprk_lane\" operator=\"eq\" value=\"2\" /></filter>"
            + "<filter><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter></filter><order attribute=\"sprk_signalid\" /></entity></fetch>";

        SignalReadService.NarrowedToSignal(GoldenFetch, id).Should().Be(
            Head + "<condition attribute=\"sprk_signalid\" operator=\"eq\" value=\"12345678-0000-4000-8000-000000000201\" />" + Tail);
        SignalReadService.NarrowedToSignals(GoldenFetch, [id, other]).Should().Be(
            Head + "<condition attribute=\"sprk_signalid\" operator=\"in\"><value>12345678-0000-4000-8000-000000000201</value>"
            + "<value>12345678-0000-4000-8000-000000000202</value></condition>" + Tail);
        SignalReadService.NarrowedBy(GoldenFetch, new SignalReadNarrowing(SignalId: id))
            .Should().Be(SignalReadService.NarrowedToSignal(GoldenFetch, id), "a one-Work-Item narrowing is task 222's text exactly");
    }

    [Fact]
    public void Task201_C3_TheCoreAndPolicyConditions_SitInOneAndWithTheConfigurationsFilters()
    {
        var coreType = Guid.Parse("ABCDEF01-0000-4000-8000-000000000201");
        var coreId = Guid.Parse("FEDCBA98-0000-4000-8000-000000000201");
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();

        var entity = XDocument.Parse(SignalReadService.NarrowedBy(GoldenFetch,
            new SignalReadNarrowing(CoreRecord: new SignalCoreNarrowing(coreType, coreId), PolicyIds: [p1, p2]))).Root!.Element("entity")!;

        var top = entity.Elements("filter").Should().ContainSingle("the narrowing and the configuration's filters are ONE filter").Subject;
        ((string?)top.Attribute("type")).Should().Be("and", "a top-level OR can never widen past the narrowing");
        var conditions = top.Elements("condition").ToList();
        conditions.Select(c => ((string?)c.Attribute("attribute"), (string?)c.Attribute("operator"), (string?)c.Attribute("value"))).Should().Equal(
            ("sprk_corerecordtype", "eq", coreType.ToString("D")),
            ("sprk_corerecordid", "eq", "fedcba98-0000-4000-8000-000000000201"),
            ("sprk_policy", "in", null));
        conditions[2].Elements("value").Select(v => v.Value).Should().Equal(p1.ToString("D"), p2.ToString("D"));
        top.Elements("filter").Select(f => (string?)f.Attribute("type")).Should().Equal("or", null);
        entity.Elements("order").Should().ContainSingle();
        entity.Elements("attribute").Should().HaveCount(2);
    }
}
