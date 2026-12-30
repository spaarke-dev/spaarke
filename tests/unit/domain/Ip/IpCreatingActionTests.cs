using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; rules-engine-r1 Q4 answer and uac-r2 rulings, notes/task-062-notes.md): the pure parts of a right's
/// creating Action. The filing type's code column and its seed (every row, the owner's list), the firm-edit refusal of that column, when a
/// right raises (<see cref="IpCreatingActionRaiser.Decide"/>), the Action's deterministic id and the pre-write date read. Domain-logic tests
/// (ADR-038): no mocks, no I/O beyond reading the seed file.
/// </summary>
public class IpCreatingActionTests
{
    private const string Filing = IpCreatingActionRaiser.FilingCode;
    private const string Npe = IpCreatingActionRaiser.NationalPhaseEntryCode;
    private static readonly Guid Right = Guid.Parse("06200000-0000-4000-8000-0000000000a1");
    private static readonly DateOnly Day = new(2026, 3, 14);

    // =====================================================================================
    // The code column: seed and firm edits
    // =====================================================================================

    private static readonly string[] NationalPhaseEntryTypes =
        ["US-PAT-NS", "XX-PAT-NP", "XX-UM-NP", "EP-PAT-EPCT", "XX-PAT-REGPCT", "XX-UM-REGPCT"];

    [Fact]
    public void TheSeed_CarriesTheCreatingActionCode_OnEveryRow_AsTheRulesEngineConfirmed()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SeedFolder(), "sprk_ipfilingtype_ref.json")));
        doc.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetString())
            .Should().Contain(IpCreatingActionRaiser.CreatingActionCodeColumn);

        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
        rows.Should().HaveCount(50);
        foreach (var row in rows)
        {
            var code = row.GetProperty("sprk_code").GetString()!;
            row.TryGetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn, out var value).Should().BeTrue($"{code} names the column");
            // EP-PAT-UP carries the explicit NONE sentinel; a null or empty code fails closed, so no row may be left null.
            var expected = code == "EP-PAT-UP" ? IpCreatingActionRaiser.NoActionSentinel : NationalPhaseEntryTypes.Contains(code) ? Npe : Filing;
            (value.ValueKind == JsonValueKind.Null ? null : value.GetString()).Should().Be(expected, code);
        }

        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).ValueKind == JsonValueKind.Null).Should().Be(0);
        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString() == IpCreatingActionRaiser.NoActionSentinel).Should().Be(1);
        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString() == Npe).Should().Be(6);
        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString() == Filing).Should().Be(43);
    }

    /// <summary>
    /// The copy of a corrected PCT filing date (<see cref="IpPctFilingDateCorrection"/>) writes the filing date of a right on a phase route and leaves its
    /// creating Action alone. That holds only while such an Action runs from another date. A type that breaks it: the copy must move the Action too, or answer
    /// <see cref="IpDateCopyOutcome.NotYet"/>.
    /// </summary>
    [Fact]
    public void TheSeed_NoTypeOnAPhaseRoute_HasACreatingActionThatRunsFromTheFilingDate()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SeedFolder(), "sprk_ipfilingtype_ref.json")));

        var phase = doc.RootElement.GetProperty("rows").EnumerateArray()
            .Where(r => IpInternationalFilingDate.IsPhaseRoute(r.GetProperty("sprk_route").GetInt64()))
            .ToDictionary(r => r.GetProperty("sprk_code").GetString()!,
                r => IpCreatingActionRaiser.BaseDateColumnOf(r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString()));

        phase.Keys.Should().BeEquivalentTo(NationalPhaseEntryTypes);
        phase.Values.Should().OnlyContain(column => column == IpBaseDateMap.NationalPhaseEntryDateColumn);
        IpCreatingActionRaiser.BaseDateColumnOf(Filing).Should().Be(IpBaseDateMap.FilingDateColumn, "the other code would be found");
    }

    /// <summary>The filing date rule of a validation and a unitary patent (<see cref="IpInternationalFilingDate"/>) goes by the route. It holds for these two
    /// types only, and their parent is one of the types the rule takes the date from.</summary>
    [Fact]
    public void TheSeed_TheTwoRoutesOfAEuropeanPatentsParts_HoldTheUnitaryPatentAndTheValidation_BelowTheRulesOwnParentTypes()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SeedFolder(), "sprk_ipfilingtype_ref.json")));

        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
        var parts = rows.Where(r => IpInternationalFilingDate.OriginOf(r.GetProperty("sprk_route").GetInt64()) == IpFilingDateOrigin.EuropeanPatent).ToList();

        parts.Select(r => (r.GetProperty("sprk_code").GetString(), r.GetProperty("sprk_route").GetInt64()))
            .Should().BeEquivalentTo([("EP-PAT-UP", IpInternationalFilingDate.UnitaryRoute), ("XX-PAT-VAL", IpInternationalFilingDate.ValidationRoute)]);
        foreach (var part in parts)
        {
            part.GetProperty("sprk_allowedparentcodes").GetString()!
                .Split(',').Should().BeEquivalentTo(IpInternationalFilingDate.EuropeanPatentCodes);
        }

        rows.Select(r => r.GetProperty("sprk_code").GetString()).Should().Contain(IpInternationalFilingDate.EuropeanPatentCodes);
    }

    [Theory]
    [InlineData("""{"sprk_creatingactioncode":"ASSET.FILING.RECORDED"}""")]
    [InlineData("""{"sprk_creatingactioncode":null}""")]
    [InlineData("""{"sprk_firmnameoverride":"Mine","sprk_creatingactioncode":""}""")]
    [InlineData("""{" SPRK_CreatingActionCode ":"X"}""")]
    public void AFirm_CannotChangeTheCreatingActionCode(string json)
    {
        using var doc = JsonDocument.Parse(json);

        var (change, refusal) = IpAdminService.ParseFilingTypeChange(doc.RootElement);

        change.Should().BeNull();
        refusal!.Code.Should().Be(IpErrorCodes.ReferenceRowProtected, "the code is Spaarke reference data (FR-04)");
        IpAdminService.FirmColumns.Should().NotContain(IpCreatingActionRaiser.CreatingActionCodeColumn);
    }

    // =====================================================================================
    // When a right raises
    // =====================================================================================

    /// <summary>A right in an active stage (Pending) by default; <c>lifecycle: null</c> is a right created with no stage.</summary>
    private const long Pending = Spaarke.Dataverse.Ip.Registration.IpFilingTypeReader.PlannedLifecycle + 1;

    private static IpRightRaiseFacts RightWith(DateOnly? filing = null, DateOnly? npe = null, long? lifecycle = Pending) =>
        new(Right, Guid.NewGuid(), Guid.NewGuid(), filing, npe, lifecycle);

    [Fact]
    public void ACreate_OfARightInPlanned_OrWithNoLifecycle_DecidesNothing_ButAConfirmStillRaises()
    {
        var planned = RightWith(filing: Day, lifecycle: Spaarke.Dataverse.Ip.Registration.IpFilingTypeReader.PlannedLifecycle);
        var none = RightWith(filing: Day, lifecycle: null);

        IpCreatingActionRaiser.Decide(planned, Filing, IpCreatingTrigger.Created).Should().Be(new IpRaiseDecision(null, null, IpCreatingActionRaiser.PlannedCode));
        IpCreatingActionRaiser.Decide(none, Filing, IpCreatingTrigger.Created).Should().Be(new IpRaiseDecision(null, null, IpCreatingActionRaiser.NoLifecycleCode));
        IpCreatingActionRaiser.Decide(planned, Filing, IpCreatingTrigger.Confirmed).Raises.Should().BeTrue();
        IpCreatingActionRaiser.Decide(none, Filing, IpCreatingTrigger.Confirmed).Raises.Should().BeTrue();
    }

    [Fact]
    public void ACreate_WithTheCodesBaseDate_RaisesCreated_OnThatDate()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Filing, IpCreatingTrigger.Created)
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Created, Day, IpCreatingActionRaiser.RaiseCode));
        IpCreatingActionRaiser.Decide(RightWith(filing: Day.AddYears(-1), npe: Day), Npe, IpCreatingTrigger.Created)
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Created, Day, IpCreatingActionRaiser.RaiseCode),
                "a national phase entry's base date is its entry date, never its filing date");
    }

    [Fact]
    public void APlannedRight_WithOnlyATargetDate_RaisesNothing()
    {
        // sprk_targetfilingdate is not even read: a Planned right has neither base date.
        var decision = IpCreatingActionRaiser.Decide(RightWith(), Filing, IpCreatingTrigger.Created);

        decision.Raises.Should().BeFalse();
        decision.Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Npe, IpCreatingTrigger.Created).Code
            .Should().Be(IpCreatingActionRaiser.NoBaseDateCode, "an entry type raises on its entry date only, not on the filing date");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyCode_RaisesNothing(string? code)
    {
        var decision = IpCreatingActionRaiser.Decide(RightWith(filing: Day), code, IpCreatingTrigger.Created);

        decision.Raises.Should().BeFalse();
        decision.Code.Should().Be(IpCreatingActionRaiser.NoCodeCode);
    }

    [Theory]
    [InlineData("NONE")]
    [InlineData("  NONE ")]
    public void TheNoneCode_DecidesNoAction_ForEitherTrigger(string code)
    {
        // NONE is the explicit "this filing type creates no Action" (EP-PAT-UP), even when the right has both dates.
        var right = RightWith(filing: Day, npe: Day);

        IpCreatingActionRaiser.Decide(right, code, IpCreatingTrigger.Created).Should().Be(new IpRaiseDecision(null, null, IpCreatingActionRaiser.NoActionCode));
        IpCreatingActionRaiser.Decide(right, code, IpCreatingTrigger.Confirmed).Should().Be(new IpRaiseDecision(null, null, IpCreatingActionRaiser.NoActionCode));
        IpCreatingActionRaiser.BaseDateColumnOf(code).Should().BeNull("NONE names no date");
    }

    [Fact]
    public void ANullOrEmptyCode_IsNotTheNoneExemption()
    {
        IpCreatingActionRaiser.NoActionCode.Should().NotBe(IpCreatingActionRaiser.NoCodeCode);
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), null, IpCreatingTrigger.Confirmed).Code.Should().Be(IpCreatingActionRaiser.NoCodeCode);
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), "none", IpCreatingTrigger.Confirmed).Code
            .Should().Be(IpCreatingActionRaiser.UnknownCodeCode, "the sentinel is case sensitive, like the two catalog codes");
    }

    [Fact]
    public void ACreate_OfAClosedRight_DecidesNothing_ButAConfirmStillDecidesByItsDate()
    {
        var closed = RightWith(filing: Day, lifecycle: Spaarke.Dataverse.Ip.IpStatus.ClosedLifecycle);

        IpCreatingActionRaiser.Decide(closed, Filing, IpCreatingTrigger.Created).Should().Be(new IpRaiseDecision(null, null, IpCreatingActionRaiser.ClosedCode));
        IpCreatingActionRaiser.Decide(closed, Filing, IpCreatingTrigger.Confirmed).Raises.Should().BeTrue("the Closed rule is for CREATED only");
    }

    [Fact]
    public void AnUnknownCode_RaisesNothing()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), "ASSET.GRANT.RECORDED", IpCreatingTrigger.Created).Code
            .Should().Be(IpCreatingActionRaiser.UnknownCodeCode);
    }

    [Fact]
    public void AMoveOutOfPlanned_WithTheCodesBaseDate_RaisesConfirmed_AndWithoutItNothing()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Filing, IpCreatingTrigger.Confirmed)
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Confirmed, Day, IpCreatingActionRaiser.RaiseCode));
        IpCreatingActionRaiser.Decide(RightWith(), Filing, IpCreatingTrigger.Confirmed).Code
            .Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
    }

    // =====================================================================================
    // The Action's id
    // =====================================================================================

    [Fact]
    public void TheActionId_IsDerivedFromTheRight_TheTriggerAndTheCode()
    {
        var created = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, Filing);

        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, Filing).Should().Be(created, "every delivery names the same row");
        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, Filing).Should().NotBe(created);
        IpCreatingActionWriter.ActionIdOf(Guid.Parse("06200000-0000-4000-8000-0000000000a2"), IpCreatingTrigger.Created, Filing).Should().NotBe(created);
        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, Npe).Should().NotBe(created, "the code is part of the id");
        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, $" {Filing} ").Should().Be(created);
        created.ToString("D")[14].Should().Be('8', "a version 8 (RFC 9562) name-based id");
    }

    [Theory]
    [InlineData("NONE")]
    [InlineData("ASSET.GRANT.RECORDED")]
    [InlineData(" ")]
    public void ACodeThatWritesNoAction_HasNoId(string code) =>
        FluentActions.Invoking(() => IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, code)).Should().Throw<ArgumentException>();

    [Fact]
    public void ARight_HasFourActionIds_AndTheyAreItsOwn()
    {
        var other = Guid.Parse("06200000-0000-4000-8000-0000000000a2");
        var ids = IpCreatingActionWriter.ActionIdsOf(Right);

        ids.Select(a => (a.Trigger, a.Code)).Should().BeEquivalentTo(new[]
        {
            (IpCreatingTrigger.Created, Filing), (IpCreatingTrigger.Confirmed, Filing), (IpCreatingTrigger.Created, Npe), (IpCreatingTrigger.Confirmed, Npe),
        });
        ids.Select(a => a.Id).Should().OnlyHaveUniqueItems();
        ids.Should().OnlyContain(a => a.Id == IpCreatingActionWriter.ActionIdOf(Right, a.Trigger, a.Code)
                                      && IpCreatingActionWriter.IsActionOfRight(a.Id, Right) && !IpCreatingActionWriter.IsActionOfRight(a.Id, other));
        IpCreatingActionWriter.IsActionOfRight(ids[0].Id, Guid.Empty).Should().BeFalse();
    }

    private static string SeedFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "scripts", "seed-data", "reference");
            if (Directory.Exists(folder))
                return folder;
        }

        throw new DirectoryNotFoundException("scripts/seed-data/reference not found above " + AppContext.BaseDirectory);
    }
}
