using System.Text.Json;
using FluentAssertions;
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
            var expected = code == "EP-PAT-UP" ? null : NationalPhaseEntryTypes.Contains(code) ? Npe : Filing;
            (value.ValueKind == JsonValueKind.Null ? null : value.GetString()).Should().Be(expected, code);
        }

        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).ValueKind == JsonValueKind.Null).Should().Be(1);
        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString() == Npe).Should().Be(6);
        rows.Count(r => r.GetProperty(IpCreatingActionRaiser.CreatingActionCodeColumn).GetString() == Filing).Should().Be(43);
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

    private static IpRightRaiseFacts RightWith(DateOnly? filing = null, DateOnly? npe = null, bool migrated = false) =>
        new(Right, Guid.NewGuid(), Guid.NewGuid(), filing, npe, migrated);

    [Fact]
    public void ACreate_WithTheCodesBaseDate_RaisesCreated_OnThatDate()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Filing, before: null)
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Created, Day, IpCreatingActionRaiser.RaiseCode));
        IpCreatingActionRaiser.Decide(RightWith(filing: Day.AddYears(-1), npe: Day), Npe, before: null)
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Created, Day, IpCreatingActionRaiser.RaiseCode),
                "a national phase entry's base date is its entry date, never its filing date");
    }

    [Fact]
    public void APlannedRight_WithOnlyATargetDate_RaisesNothing()
    {
        // sprk_targetfilingdate is not even read: a Planned right has neither base date.
        var decision = IpCreatingActionRaiser.Decide(RightWith(), Filing, before: null);

        decision.Raises.Should().BeFalse();
        decision.Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Npe, before: null).Code
            .Should().Be(IpCreatingActionRaiser.NoBaseDateCode, "an entry type raises on its entry date only, not on the filing date");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyCode_RaisesNothing(string? code)
    {
        var decision = IpCreatingActionRaiser.Decide(RightWith(filing: Day), code, before: null);

        decision.Raises.Should().BeFalse();
        decision.Code.Should().Be(IpCreatingActionRaiser.NoCodeCode);
    }

    [Fact]
    public void AnUnknownCode_RaisesNothing()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), "ASSET.GRANT.RECORDED", before: null).Code
            .Should().Be(IpCreatingActionRaiser.UnknownCodeCode);
    }

    [Fact]
    public void AMigratedRow_RaisesNothing()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day, migrated: true), Filing, before: null).Code
            .Should().Be(IpCreatingActionRaiser.MigratedCode);
        IpCreatingActionRaiser.Decide(RightWith(filing: Day, migrated: true), Filing, new IpBaseDatesBefore(null, null)).Code
            .Should().Be(IpCreatingActionRaiser.MigratedCode);
    }

    [Fact]
    public void AnUpdate_ThatSetsTheBaseDateForTheFirstTime_RaisesConfirmed()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Filing, new IpBaseDatesBefore(null, null))
            .Should().Be(new IpRaiseDecision(IpCreatingTrigger.Confirmed, Day, IpCreatingActionRaiser.RaiseCode));
        IpCreatingActionRaiser.Decide(RightWith(filing: Day, npe: Day), Npe, new IpBaseDatesBefore(Day, null)).Trigger
            .Should().Be(IpCreatingTrigger.Confirmed, "the entry date is the one that went from empty to set");
    }

    [Fact]
    public void AnUpdate_OfABaseDateThatWasAlreadySet_RaisesNothing()
    {
        IpCreatingActionRaiser.Decide(RightWith(filing: Day), Filing, new IpBaseDatesBefore(Day.AddDays(-3), null)).Code
            .Should().Be(IpCreatingActionRaiser.NotFirstSetCode);
        IpCreatingActionRaiser.Decide(RightWith(), Filing, new IpBaseDatesBefore(Day, null)).Code
            .Should().Be(IpCreatingActionRaiser.NoBaseDateCode, "a cleared date raises nothing");
    }

    // =====================================================================================
    // The Action's id and the pre-write read
    // =====================================================================================

    [Fact]
    public void TheActionId_IsDerivedFromTheRightAndTheTrigger()
    {
        var created = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created);

        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created).Should().Be(created, "every delivery names the same row");
        IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed).Should().NotBe(created);
        IpCreatingActionWriter.ActionIdOf(Guid.Parse("06200000-0000-4000-8000-0000000000a2"), IpCreatingTrigger.Created).Should().NotBe(created);
        created.ToString("D")[14].Should().Be('8', "a version 8 (RFC 9562) name-based id");
    }

    [Fact]
    public void TheBeforeRead_AsksForTheBaseDates_OfARightOnly_AndParsesTheWebApiDates()
    {
        IpCreatingActionRaiser.BeforeSelect("sprk_ipright").Should().Be(",sprk_filingdate,sprk_nationalphaseentrydate");
        IpCreatingActionRaiser.BeforeSelect("sprk_todo").Should().BeEmpty();

        using var doc = JsonDocument.Parse("""{"sprk_filingdate":"2026-03-14","sprk_nationalphaseentrydate":null}""");
        IpCreatingActionRaiser.BeforeOf(doc.RootElement).Should().Be(new IpBaseDatesBefore(Day, null));
        IpCreatingActionRaiser.BeforeOf(null).Should().Be(new IpBaseDatesBefore(null, null));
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
