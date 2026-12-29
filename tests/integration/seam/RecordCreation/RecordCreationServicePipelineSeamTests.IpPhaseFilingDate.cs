using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right created on a phase route (<see cref="IpInternationalFilingDateRule.CreateRule"/>), through the
/// REAL service and the REAL right rules: the date recorded on its PCT application, set by the create when the request gives none. A wizard's
/// member is the same create.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid IpPhaseType = Guid.Parse("a0260000-0000-4000-8000-0000000000a1");
    private static readonly Guid IpPctType = Guid.Parse("a0260000-0000-4000-8000-0000000000a2");
    private static readonly Guid IpPctApplication = Guid.Parse("a0260000-0000-4000-8000-0000000000a3");

    /// <summary>The active-create world, with a phase filing type (its Action runs from the entry date) and a PCT application filed on <paramref name="recorded"/>.</summary>
    private void PhaseCreateWorld(string? recorded = "2023-06-01")
    {
        ActiveCreateWorld();
        _scripted.Held.Add("prvAppendTosprk_ipright");
        _world.WithRecord(IpFamilyInvariant.RightTable, IpPctApplication, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
        _scripted.RowValues[IpPhaseType] = new Dictionary<string, object?>(_scripted.RowValues[IpFilingTypeNpe])
        {
            ["sprk_code"] = "TT-PAT-NP",
            ["sprk_route"] = 659490002,
            ["sprk_parentrule"] = 659490001,
        };
        _scripted.RowValues[IpPctType] = new Dictionary<string, object?>(_scripted.RowValues[IpFilingType]) { ["sprk_code"] = "WO-PAT-PCT" };
        _scripted.RowValues[IpPctApplication] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = IpPctType.ToString("D"),
            ["_sprk_officeid_value"] = IpOffice.ToString("D"),
            ["sprk_filingdate"] = recorded,
        };
        ParentAsStored(recorded);
    }

    /// <summary>The parent's filing date as the application reads it; the caller's read of it is the scripted row.</summary>
    private void ParentAsStored(string? date) =>
        _readBack.Setup(e => e.RetrieveAsync(IpFamilyInvariant.RightTable, IpPctApplication,
                It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_filingdate", "versionnumber" })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var row = new Entity(IpFamilyInvariant.RightTable, IpPctApplication) { ["versionnumber"] = 3L };
                if (date is not null)
                    row["sprk_filingdate"] = DateTime.ParseExact(date, "yyyy-MM-dd", null);
                return row;
            });

    private static (string, object?) UnderThePct => ("sprk_ParentRightId_bind", $"/sprk_iprights({IpPctApplication:D})");

    private Task<Sprk.Bff.Api.Services.RecordCreation.RecordCreationOutcome> CreatePhaseRight(Guid? stage, params (string, object?)[] more) =>
        Service().CreateAsync(ActiveRightRequest(stage, IpPhaseType, IpExistingFamily, null, more), AsCaller(), CancellationToken.None);

    private string? CreatedFilingDate() => Text(_creates.Single(c => c.Table == IpFamilyInvariant.RightTable).Fields, "sprk_filingdate");

    [Theory]
    [InlineData("active", null)]
    [InlineData("active", "")]
    [InlineData("active", "2023-06-01")]
    [InlineData("planned", null)]
    [InlineData("no_stage", null)]
    public async Task APhaseRight_IsCreatedWithTheRecordedFilingDate(string start, string? given)
    {
        PhaseCreateWorld();
        Guid? stage = start switch { "active" => IpStageFiled, "planned" => IpStageDraftPlanned, _ => null };
        (string, object?)[] more = given is null ? [UnderThePct, EntryDate] : [UnderThePct, EntryDate, ("sprk_filingdate", given)];

        var outcome = await CreatePhaseRight(stage, more);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        CreatedFilingDate().Should().Be("2023-06-01");
    }

    [Theory]
    [InlineData("2023-06-01", "2023-06-02", "ip_filing_date_not_pct", "The filing date must be the filing date of the PCT application. Nothing was created.")]
    [InlineData("2023-06-01", "2024-09-01", "ip_filing_date_not_pct", "The filing date must be the filing date of the PCT application. Nothing was created.")]
    [InlineData(null, "2024-09-01", "ip_filing_date_is_entry_date",
        "The filing date is the same day as the national-phase entry date. Give the filing date of the PCT application. Nothing was created.")]
    [InlineData(null, "2024-09-02", "ip_filing_date_after_entry",
        "The filing date is after the national-phase entry date. Give the filing date of the PCT application. Nothing was created.")]
    public async Task APhaseRight_WithAnotherDate_IsRefused_AndNothingIsWritten(string? recorded, string given, string code, string detail)
    {
        PhaseCreateWorld(recorded);

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", given));

        outcome.Refusal!.Code.Should().Be(code);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Detail.Should().Be(detail);
        JsonSerializer.Serialize(problem).Should().NotContain("2023-06-01").And.NotContain(IpPctApplication.ToString("D"));
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task APhaseRight_WithNoneRecorded_IsCreatedWithItsOwnEarlierDate_OrWithout()
    {
        PhaseCreateWorld(recorded: null);

        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", "2024-08-31"))).Succeeded.Should().BeTrue();
        CreatedFilingDate().Should().Be("2024-08-31");
        _creates.Clear();
        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate)).Succeeded.Should().BeTrue();
        CreatedFilingDate().Should().BeNull();
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("invisible")]
    public async Task APhaseRight_UnderAParentTheCallerCantOpen_KeepsTheEarlierRefusal_WhateverTheDate(string how)
    {
        var answers = new List<string?>();
        foreach (var given in new[] { "2023-06-01", "2023-06-02" })
        {
            PhaseCreateWorld();
            (how == "unreadable" ? _scripted.UnreadableRows : _scripted.InvisibleRows).Add(IpPctApplication);

            var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", given));

            outcome.Refusal.Should().NotBeNull();
            outcome.Refusal!.Code.Should().NotStartWith("ip_filing_date");
            var problem = Problem(outcome, IpFamilyInvariant.RightTable);
            answers.Add($"{problem.Status} {outcome.Refusal.Code} {problem.Detail}");
        }

        answers.Distinct().Should().ContainSingle("the answer does not depend on the date");
        _creates.Should().BeEmpty();
        _logger.Entries.Should().NotContain(e => e.Message.Contains(IpInternationalFilingDateRule.RuleCode, StringComparison.Ordinal), "an earlier check refused it");
    }

    [Fact]
    public async Task APhaseRight_WhoseRouteReadFaults_Is500CheckFailed_AndNothingIsWritten()
    {
        PhaseCreateWorld();
        _user.ThrowOn = p => p.EndsWith($"sprk_ipfilingtype_refs({IpPhaseType:D})?$select=sprk_route", StringComparison.Ordinal)
            ? new TimeoutException("down at 10.0.0.7")
            : null;

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(StatusCodes.Status500InternalServerError);
        _creates.Should().BeEmpty();
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(IpInternationalFilingDateRule.RuleCode, StringComparison.Ordinal))
            .Which.Message.Should().Contain(IpInternationalFilingDateRule.ReadFaultCode).And.NotContain("10.0.0.7");
    }

    /// <summary>The caller opens the parent, and its filing date is stored but not in their read: the check could not be completed, and nothing says why.</summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "2023-06-01")]
    [InlineData(false, "2024-08-31")]
    [InlineData(true, null)]
    [InlineData(true, "2024-08-31")]
    public async Task UnderAParentWithAStoredDateTheCallersReadDoesNotHold_IsCheckFailed_AndNothingIsWritten(bool part, string? given)
    {
        if (part)
            PartCreateWorld(recorded: null);
        else
            PhaseCreateWorld(recorded: null);
        ParentAsStored("2023-06-01");

        (string, object?)[] more = given is null ? [UnderThePct, EntryDate] : [UnderThePct, EntryDate, ("sprk_filingdate", given)];
        var outcome = await CreatePhaseRight(IpStageDraftPlanned, more);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        JsonSerializer.Serialize(problem).Should().NotContain("2023-06-01").And.NotContain(IpPctApplication.ToString("D"));
        _logger.Entries.Should().NotContain(e => e.Message.Contains("2023-06-01", StringComparison.Ordinal));
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task UnderAParentTheApplicationCannotRead_IsCheckFailed_AndNothingIsWritten()
    {
        PhaseCreateWorld(recorded: null);
        _readBack.Setup(e => e.RetrieveAsync(IpFamilyInvariant.RightTable, IpPctApplication, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        (await CreatePhaseRight(IpStageDraftPlanned, UnderThePct, EntryDate)).Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(659490012)]
    public async Task ARightWhoseFilingTypeHasNoKnownRoute_IsCheckFailed_AndNothingIsWritten(int? route)
    {
        PhaseCreateWorld();
        _scripted.RowValues[IpPhaseType]["sprk_route"] = route;

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", "2024-08-31"));

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(StatusCodes.Status500InternalServerError);
        _creates.Should().BeEmpty();
    }

    /// <summary>A right with no filing type, and one with an ordinary national type, are created under either parent with the person's own date.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ARightWithNoFilingType_OrAnOrdinaryOne_UnderAPctApplicationOrAEuropeanPatent_KeepsTheDateGiven(bool ordinary, bool european)
    {
        if (european)
            PartCreateWorld();
        else
            PhaseCreateWorld();
        _scripted.RowValues[IpPhaseType]["sprk_route"] = 659490000;

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageDraftPlanned, ordinary ? IpPhaseType : null, IpExistingFamily, null, UnderThePct, ("sprk_filingdate", "2024-09-01")),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        CreatedFilingDate().Should().Be("2024-09-01", "the parent's is 2023-06-01, and the right's own is allowed");
    }

    [Fact]
    public async Task AnOrdinaryRight_UnderAPctApplication_KeepsItsOwnFilingDate()
    {
        PhaseCreateWorld();
        _scripted.RowValues[IpPhaseType]["sprk_route"] = 659490000;

        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", "2024-09-01"))).Succeeded.Should().BeTrue();
        CreatedFilingDate().Should().Be("2024-09-01");
        _creates.Clear();
        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate)).Succeeded.Should().BeTrue();
        CreatedFilingDate().Should().BeNull();
    }

    // ── A validation and a unitary patent ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The phase type as a part of a European patent, and the PCT application as that patent. A validation's Action runs from the filing date.</summary>
    private void PartCreateWorld(string? recorded = "2023-06-01", long route = 659490006, string? parentCode = "EP-PAT-EPCT")
    {
        PhaseCreateWorld(recorded);
        _scripted.RowValues[IpPhaseType]["sprk_route"] = route;
        _scripted.RowValues[IpPhaseType][IpCreatingActionRaiser.CreatingActionCodeColumn] =
            route == 659490005 ? IpCreatingActionRaiser.NoActionSentinel : IpCreatingActionRaiser.FilingCode;
        _scripted.RowValues[IpPctType]["sprk_code"] = parentCode;
    }

    /// <summary>An active validation gives no date and needs one: the one taken from the European patent is the one it needs.</summary>
    [Theory]
    [InlineData(659490005, "active", null)]
    [InlineData(659490006, "active", null)]
    [InlineData(659490006, "active", "")]
    [InlineData(659490006, "active", "2023-06-01")]
    [InlineData(659490006, "planned", null)]
    [InlineData(659490005, "no_stage", null)]
    public async Task APartOfAEuropeanPatent_IsCreatedWithThePatentsFilingDate(long route, string start, string? given)
    {
        PartCreateWorld(route: route);
        Guid? stage = start switch { "active" => IpStageFiled, "planned" => IpStageDraftPlanned, _ => null };
        (string, object?)[] more = given is null ? [UnderThePct] : [UnderThePct, ("sprk_filingdate", given)];

        var outcome = await CreatePhaseRight(stage, more);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        CreatedFilingDate().Should().Be("2023-06-01");
    }

    [Theory]
    [InlineData("2023-06-02")]
    [InlineData("2024-09-01")]
    public async Task APartOfAEuropeanPatent_WithAnotherDate_IsRefused_AndNothingIsWritten(string given)
    {
        PartCreateWorld();

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, ("sprk_filingdate", given));

        outcome.Refusal!.Code.Should().Be("ip_filing_date_not_european");
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Detail.Should().Be("The filing date must be the filing date of the European patent. Nothing was created.");
        JsonSerializer.Serialize(problem).Should().NotContain("2023-06-01").And.NotContain(IpPctApplication.ToString("D"));
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "EP-PAT-APP")]
    [InlineData("2023-06-01", "US-PAT-UTIL")]
    public async Task APartWithNoEuropeanFilingDateRecorded_KeepsTheDateGiven_AndAnActiveOneNeedsIt(string? recorded, string parentCode)
    {
        PartCreateWorld(recorded, parentCode: parentCode);

        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate, ("sprk_filingdate", "2024-09-01"))).Succeeded.Should().BeTrue("there is no comparison with an entry date");
        CreatedFilingDate().Should().Be("2024-09-01");
        _creates.Clear();

        (await CreatePhaseRight(IpStageFiled, UnderThePct)).Refusal!.Code.Should().Be(IpErrorCodes.BaseDateRequired);
        (await CreatePhaseRight(IpStageDraftPlanned, UnderThePct)).Succeeded.Should().BeTrue();
        CreatedFilingDate().Should().BeNull();
    }

    [Fact]
    public async Task APartOfAEuropeanPatent_UnderAParentTheCallerCantOpen_KeepsTheEarlierRefusal_WhateverTheDate()
    {
        var answers = new List<string?>();
        foreach (var given in new[] { "2023-06-01", "2023-06-02" })
        {
            foreach (var how in new[] { "unreadable", "invisible" })
            {
                PartCreateWorld();
                _scripted.UnreadableRows.Clear();
                _scripted.InvisibleRows.Clear();
                (how == "unreadable" ? _scripted.UnreadableRows : _scripted.InvisibleRows).Add(IpPctApplication);

                var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, ("sprk_filingdate", given));

                outcome.Refusal!.Code.Should().NotStartWith("ip_filing_date");
                var problem = Problem(outcome, IpFamilyInvariant.RightTable);
                answers.Add($"{problem.Status} {outcome.Refusal.Code} {problem.Detail}");
            }
        }

        answers.Distinct().Should().ContainSingle("the answer depends neither on the date nor on whether the parent is there");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task AWizardMember_OfAValidation_GetsThePatentsFilingDate()
    {
        PartCreateWorld();
        _scripted.RowValues[IpStagePlanned] = _scripted.RowValues[IpStageDraftPlanned];

        var result = await MemberWriter().CreateAsync(
            WizardBound(), WizardMember() with { FilingTypeId = IpPhaseType, ParentRightId = IpPctApplication }, WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, result.RefusalCode);
        CreatedFilingDate().Should().Be("2023-06-01");
    }

    [Fact]
    public async Task AWizardMember_OfANationalPhase_GetsTheRecordedFilingDate()
    {
        PhaseCreateWorld();
        _scripted.RowValues[IpStagePlanned] = _scripted.RowValues[IpStageDraftPlanned];
        var writer = MemberWriter();

        var result = await writer.CreateAsync(
            WizardBound(), WizardMember() with { FilingTypeId = IpPhaseType, ParentRightId = IpPctApplication }, WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, result.RefusalCode);
        CreatedFilingDate().Should().Be("2023-06-01");
    }
}
