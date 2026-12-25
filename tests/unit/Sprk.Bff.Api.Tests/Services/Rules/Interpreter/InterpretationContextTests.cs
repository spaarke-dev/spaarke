using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.SignalMap;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interpreter;

/// <summary>Task 508: the closed candidate list from the signal map's scope (task 115) and the prior from the projected timeline (task 114).</summary>
public class InterpretationContextTests
{
    private static readonly LocalDate AsOf = new(2026, 6, 1);

    private static SignalMapEntry Entry(
        string id, string code, string office = "US", ContentIpType ipType = ContentIpType.Patent, string[]? filingTypes = null, LocalDate? from = null, LocalDate? to = null) =>
        new(id, "SRC", SignalMapKind.IfwDocumentCode, SignalMapPrecedence.StructuredCode, SignalMapMatchMode.Exact, id,
            new ContentScope([office], [ipType], filingTypes ?? []), new ContentEffective(from ?? new LocalDate(2000, 1, 1), to), code,
            SignalMapBaseDate.MailDate, null, [], SignalMapTrust.Yellow, [], null, []);

    private static readonly SignalMapDocument Map = new("US-PAT", null, ContentAssurance.MigratedDraft, [],
    [
        Entry("E1", "US.B"),
        Entry("E2", "US.A"),
        Entry("E3", "US.A"), // The same Action type twice is one candidate.
        Entry("E4", "EP.A", office: "EP"),
        Entry("E5", "TM.A", ipType: ContentIpType.Trademark),
        Entry("E6", "US.RETIRED", to: new LocalDate(2020, 1, 1)),
        Entry("E7", "US.FUTURE", from: new LocalDate(2030, 1, 1)),
        Entry("E8", "US.PCT", filingTypes: ["PCT-NP"]),
        Entry("E9", "ANY.A", office: "ANY"),
        Entry("E10", "US.NOT.IN.CATALOG"),
    ]);

    private static readonly CatalogSet Catalog = CatalogSet.Create(
    [
        new("US-PAT.json", new CatalogDocument("US-PAT", null, ContentAssurance.MigratedDraft, [],
            Map.Entries.Select(e => e.ActionTypeCode).Distinct().Where(c => c != "US.NOT.IN.CATALOG")
                .Select(c => new CatalogActionType(c, c, CatalogActionKind.Office, new ContentScope(["US"], [], []), null, [], [])).ToList(), [], null)),
    ]).Value!;

    private static IEnumerable<string> Codes(SignalResolution resolution, string? filingType = null) =>
        InterpretationContext.Candidates([Map], Catalog, resolution, "us", ContentIpType.Patent, filingType, AsOf).Select(c => c.Code);

    [Fact]
    public void AnUnresolvedSignal_OffersTheActionTypesInForceForTheRight_AndNeverTheWholeCatalog() =>
        Codes(SignalResolution.Unresolved([])).Should().Equal("ANY.A", "US.A", "US.B");

    [Fact]
    public void AnEntryThatListsFilingTypes_IsOfferedOnlyToARightOfThatFilingType()
    {
        Codes(SignalResolution.Unresolved([]), "PCT-NP").Should().Contain("US.PCT");
        Codes(SignalResolution.Unresolved([]), "OTHER").Should().NotContain("US.PCT");
    }

    [Theory]
    [InlineData("us", ContentIpType.Patent, null)]
    [InlineData("US", ContentIpType.Patent, "PCT-NP")]
    [InlineData("US", ContentIpType.Trademark, null)]
    [InlineData("EP", ContentIpType.Patent, "OTHER")]
    [InlineData("JP", ContentIpType.Design, " ")]
    public void TheCandidates_AreWhatTheResolverItselfWouldAcceptForTheRight(string office, ContentIpType ipType, string? filingType)
    {
        var resolver = new SignalMapResolver([Map]);
        resolver.BuildDiagnostics.Should().BeEmpty();

        // Each entry's own value, put to the real resolver.
        var accepted = Map.Entries
            .Where(e => resolver.Resolve(new SignalInput(office, AsOf, IpType: ipType, FilingTypeCode: filingType, Code: e.Id)).IsResolved)
            .Select(e => e.ActionTypeCode)
            .Where(c => Catalog.FindActionType(c) is not null)
            .Distinct();

        InterpretationContext.Candidates([Map], Catalog, SignalResolution.Unresolved([]), office, ipType, filingType, AsOf)
            .Select(c => c.Code).Should().BeEquivalentTo(accepted);
    }

    [Fact]
    public void AnAmbiguousSignal_OffersOnlyTheTiedEntries_IncludingTheOneReturned() =>
        Codes(new SignalResolution(Map.Entries[0], SignalConfidence.Exact, SignalMapTrust.Red, true, ["E8"], [])).Should().Equal("US.B", "US.PCT");

    [Fact]
    public void AResolvedSignal_OffersNothing() =>
        Codes(new SignalResolution(Map.Entries[0], SignalConfidence.Exact, SignalMapTrust.Yellow, false, [], [])).Should().BeEmpty();

    private static readonly PlanRuleReference Rule = new() { RuleKey = "R", Version = 1, ContentHash = "h" };

    private static ProjectedItem Item(ProjectedTriggerOrigin origin, string code) => new()
    {
        Kind = ProjectedItemKind.Task,
        Rule = Rule,
        MemberKey = "m",
        Date = AsOf,
        DateBasis = ProjectedDateBasis.Estimated,
        Trigger = new ProjectedTrigger { Origin = origin, ActionTypeCode = code },
        Step = 1,
        Trace = new DerivationTrace { Rule = Rule, EffectiveDate = AsOf, Steps = [], Facts = [], Authorities = [] },
    };

    private static NextStep Step(string? code) => new() { Kind = NextStepKind.ClosesBlock, BlockId = "b", Rule = Rule, ActionTypeCode = code };

    private static TimelineProjection Projection(ProjectedItem[]? items = null, NextStep[]? steps = null, ProjectionDiagnostic[]? diagnostics = null) => new()
    {
        AsOf = AsOf,
        HorizonEnd = AsOf.PlusYears(10),
        MaxSteps = 5,
        StepsTaken = 1,
        StepLimitReached = false,
        EngineVersion = "1",
        CalendarVersions = [],
        Items = items ?? [],
        NextSteps = steps ?? [],
        Diagnostics = diagnostics ?? [],
    };

    [Fact]
    public void TheExpectedCodes_AreTheNextSteps_TheTriggersToCome_AndTheOverdueExpectations()
    {
        var projection = Projection(
            [Item(ProjectedTriggerOrigin.ExpectedAction, "EXPECTED"), Item(ProjectedTriggerOrigin.PreviousPeriod, "PERIOD"), Item(ProjectedTriggerOrigin.RecordedAction, "RECORDED")],
            [Step("STEP"), Step("EXPECTED"), Step(null)],
            [
                new ProjectionDiagnostic { Kind = ProjectionDiagnosticKind.ExpectedDateElapsed, Message = "m", ActionTypeCode = "OVERDUE" },
                new ProjectionDiagnostic { Kind = ProjectionDiagnosticKind.MissingFact, Message = "m", ActionTypeCode = "UNKNOWN" },
            ]);

        var right = InterpretationContext.Right("US", ContentIpType.Patent, [], projection);

        right.ExpectedNextCodes.Should().Equal("EXPECTED", "OVERDUE", "PERIOD", "STEP");
        right.HasProjectedPlan.Should().BeTrue();
        right.IpType.Should().Be("PATENT");
    }

    [Fact]
    public void AnOverdueExpectation_IsAPlan_EvenWhenNothingElseIsProjected()
    {
        var overdue = new ProjectionDiagnostic { Kind = ProjectionDiagnosticKind.ExpectedDateElapsed, Message = "m", ActionTypeCode = "OVERDUE" };

        var right = InterpretationContext.Right("US", ContentIpType.Patent, [], Projection(diagnostics: [overdue]));

        right.ExpectedNextCodes.Should().Equal("OVERDUE");
        right.HasProjectedPlan.Should().BeTrue();
    }

    [Fact]
    public void NoProjection_OrAnEmptyOne_IsNoPlan()
    {
        InterpretationContext.Right("US", ContentIpType.Patent, [], null).HasProjectedPlan.Should().BeFalse();
        InterpretationContext.Right("US", ContentIpType.Patent, [], Projection()).HasProjectedPlan.Should().BeFalse();
        InterpretationContext.Right("US", ContentIpType.Patent, [], Projection(steps: [Step("STEP")])).HasProjectedPlan.Should().BeTrue();
    }
}
