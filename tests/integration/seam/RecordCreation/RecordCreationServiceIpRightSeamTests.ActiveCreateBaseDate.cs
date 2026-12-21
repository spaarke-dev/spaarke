using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1, dateless active create (owner decision 2026-12-17; uac-r2): a right created straight into an ACTIVE stage (neither
/// Planned nor Closed) needs the base date its filing type's creating Action code names, through the REAL service and the REAL right rules
/// (<see cref="IpBaseDateRule.CreateRule"/>, the decision and words the stage change's rule uses). Every create path that makes a right runs
/// this pipeline: the child-record create (the Create IP Right wizard's), the one-member-family create (a right naming no family), the chat
/// create tool, and the family wizard's member create (always Planned).
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid IpStageDraftPlanned = Guid.Parse("a0230000-0000-4000-8000-0000000000b1");
    private static readonly Guid IpFilingTypeNpe = Guid.Parse("a0210000-0000-4000-8000-0000000000e5");

    /// <summary>The IP world, with the active (Filed, Pending), Planned and Closed stages, and the filing type's creating Action code.</summary>
    private void ActiveCreateWorld(string? filingCode = IpCreatingActionRaiser.FilingCode)
    {
        IpWorld();
        ClosedStageAndReasons();
        _scripted.RowValues[IpStageFiled] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "FILED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490001,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
        _scripted.RowValues[IpStageDraftPlanned] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "DRAFT",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490000,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
        _scripted.RowValues[IpFilingType][IpCreatingActionRaiser.CreatingActionCodeColumn] = filingCode;

        // A national-phase entry filing type: the same classification as the test filing type, its code naming the entry date.
        _scripted.RowValues[IpFilingTypeNpe] = new Dictionary<string, object?>(_scripted.RowValues[IpFilingType])
        {
            [IpCreatingActionRaiser.CreatingActionCodeColumn] = IpCreatingActionRaiser.NationalPhaseEntryCode,
        };
    }

    /// <summary>A right at <paramref name="stage"/> (none: no stage), naming no family (the one-member-family path) unless one is given.</summary>
    private static RecordCreationRequest ActiveRightRequest(
        Guid? stage, Guid? filingType, Guid? family = null, Guid? reason = null, params (string Column, object? Value)[] more)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_applicationnumber"] = "EP 23 123 456.7",
            ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
        };
        if (filingType is { } type)
            body["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({type:D})";
        if (stage is { } s)
            body["sprk_StageId_bind"] = $"/sprk_ipstage_refs({s:D})";
        if (reason is { } r)
            body["sprk_ClosedReasonId_bind"] = $"/sprk_ipclosedreason_refs({r:D})";
        if (family is { } f)
            body["sprk_FamilyId_bind"] = $"/sprk_ipfamilies({f:D})";
        foreach (var (column, value) in more)
            body[column] = value;
        return WebApiRequest(IpFamilyInvariant.RightTable, body);
    }

    private static readonly (string, object?) FilingDate = (IpCreatingActionRaiser.FilingDateColumn, "2024-03-01");
    private static readonly (string, object?) EntryDate = (IpCreatingActionRaiser.NationalPhaseEntryDateColumn, "2024-09-01");

    /// <summary>Nothing of the right was written, and any one-member family the create made was removed again.</summary>
    private void NothingLeftWritten()
    {
        _creates.Should().NotContain(c => c.Table == IpFamilyInvariant.RightTable, "the refusal answers before the right's one write");
        _creates.Where(c => c.Table == IpFamilyInvariant.FamilyTable).Select(c => c.Id)
            .Should().BeSubsetOf(_deletedFamilies, "no one-member family is left behind");
    }

    // ── Refused: an active create without its matching date ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("one_member_family")]
    [InlineData("named_family")]
    public async Task AnActiveCreate_WithoutTheFilingDate_Is400BaseDateRequired_NamingIt_AndNothingIsWritten(string path)
    {
        ActiveCreateWorld();
        var family = path == "named_family" ? IpExistingFamily : (Guid?)null;

        var outcome = await Service().CreateAsync(ActiveRightRequest(IpStageFiled, IpFilingType, family), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(IpErrorCodes.BaseDateRequired);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Detail.Should().Be("Set the filing date before creating the right in an active stage. Nothing was created.");
        problem.Detail.Should().Be(IpBaseDateRule.BaseDateRequiredDetail(IpCreatingActionRaiser.FilingDateColumn, IpBaseDateRule.Occasion.ActiveCreate),
            "the one helper words it");
        NothingLeftWritten();
        if (path == "named_family")
            _creates.Should().BeEmpty("a right naming its family makes nothing else");
    }

    [Fact]
    public async Task AnActiveNationalPhaseCreate_NeedsTheEntryDate_NotTheFilingDate()
    {
        ActiveCreateWorld();

        var withFilingDateOnly = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingTypeNpe, IpExistingFamily, null, FilingDate), AsCaller(), CancellationToken.None);

        withFilingDateOnly.Refusal!.Code.Should().Be(IpErrorCodes.BaseDateRequired, "the filing date does not count for a national-phase entry");
        Problem(withFilingDateOnly, IpFamilyInvariant.RightTable).Detail
            .Should().Be("Set the national-phase entry date before creating the right in an active stage. Nothing was created.");
        _creates.Should().BeEmpty();

        var withEntryDate = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingTypeNpe, IpExistingFamily, null, EntryDate), AsCaller(), CancellationToken.None);

        withEntryDate.Succeeded.Should().BeTrue(withEntryDate.Refusal?.Detail);
    }

    [Fact]
    public async Task AnActiveCreate_WithAFilingCode_AndOnlyTheEntryDate_IsRefused_NamingTheFilingDate()
    {
        ActiveCreateWorld();

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, EntryDate), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.BaseDateRequired);
        Problem(outcome, IpFamilyInvariant.RightTable).Detail.Should().StartWith("Set the filing date ");
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("one_member_family")]
    [InlineData("named_family")]
    public async Task AnActiveCreate_WithNoFilingType_Is400FilingTypeRequired_AndNothingIsWritten(string path)
    {
        ActiveCreateWorld();
        var family = path == "named_family" ? IpExistingFamily : (Guid?)null;

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, filingType: null, family, null, FilingDate), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(IpErrorCodes.FilingTypeRequired);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Detail.Should().Be("Set the filing type before creating the right in an active stage. Nothing was created.");
        NothingLeftWritten();
    }

    [Theory]
    [InlineData(null, IpCreatingActionRaiser.NoCodeCode)]
    [InlineData("", IpCreatingActionRaiser.NoCodeCode)]
    [InlineData("   ", IpCreatingActionRaiser.NoCodeCode)]
    [InlineData("SOMETHING.ELSE", IpCreatingActionRaiser.UnknownCodeCode)]
    [InlineData("asset.filing.recorded", IpCreatingActionRaiser.UnknownCodeCode)]
    public async Task AnActiveCreate_WhoseFilingTypeCodeIsNullEmptyOrUnknown_Is500CheckFailed_EvenWithADate_AndLogsTheWarningCode(
        string? code, string logCode)
    {
        ActiveCreateWorld(filingCode: code);

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, FilingDate, EntryDate), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        outcome.Refusal.Kind.Should().Be(RecordCreationRefusalKind.Undecided);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        problem.Detail.Should().Be("A check could not be completed, so nothing was created.");
        _creates.Should().BeEmpty();
        var warning = _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("IpActiveCreateBaseDate", StringComparison.Ordinal)).Subject;
        warning.Message.Should().Contain(logCode).And.Contain(IpErrorCodes.CheckFailed);
        if (!string.IsNullOrWhiteSpace(code))
            warning.Message.Should().NotContain(code, "codes of the log's own, never the filing type's text");
    }

    [Theory]
    [InlineData("one_member_family")]
    [InlineData("named_family")]
    public async Task AnActiveCreate_WhoseFilingTypeCodeReadFaults_Is500CheckFailed_NothingIsWritten_AndLogsTheReadFaultCode(string path)
    {
        // uac-r2 pass 1 F3: the rule's own read of the code (the classification check reads the same row, without this column) throws.
        ActiveCreateWorld();
        _user.ThrowOn = p => p.Contains("sprk_ipfilingtype_refs(", StringComparison.Ordinal)
                             && p.Contains(IpCreatingActionRaiser.CreatingActionCodeColumn, StringComparison.Ordinal)
            ? new TimeoutException("filing type read timed out at 10.0.0.7")
            : null;
        var family = path == "named_family" ? IpExistingFamily : (Guid?)null;

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingType, family, null, FilingDate), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        outcome.Refusal.Kind.Should().Be(RecordCreationRefusalKind.Undecided);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        problem.Detail.Should().Be("A check could not be completed, so nothing was created.");
        NothingLeftWritten();
        var warning = _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("IpActiveCreateBaseDate", StringComparison.Ordinal)).Subject;
        warning.Message.Should().Contain(IpBaseDateRule.ReadFaultCode).And.Be(warning.Message.Replace("10.0.0.7", string.Empty, StringComparison.Ordinal),
            "codes only, never the fault's text");
        IpBaseDateRule.ReadFaultCode.Should().Be("ip_base_date.read_fault");
    }

    [Fact]
    public async Task AnActiveCreate_WhoseFilingTypeAnswersWithoutTheCodeColumn_Is500CheckFailed_NeverEmptyOrNone()
    {
        // The reader's answer for a row the caller may not read: the row exists, with no columns (OwnedChildWrite.CallerDisplayRecords).
        var stage = new Microsoft.Xrm.Sdk.Entity("sprk_ipstage_ref", IpStageFiled)
        {
            ["sprk_code"] = "FILED",
            ["sprk_iptype"] = "659490000",
            ["sprk_lifecycle"] = "659490001",
            ["sprk_st27state"] = "659490000",
            ["sprk_st27stage"] = "659490000",
        };
        var row = new IpRuleRow(IpFamilyInvariant.RightTable, new Dictionary<string, object?>
        {
            [IpClassificationRules.StageColumn] = IpStageFiled,
            [IpIdentity.FilingTypeColumn] = IpFilingType,
            [IpIdentity.IpTypeColumn] = Patent,
            [IpCreatingActionRaiser.FilingDateColumn] = "2024-03-01",
        });

        var result = await IpBaseDateRule.CheckCreateAsync(row,
            (table, id, _, _) => Task.FromResult<Microsoft.Xrm.Sdk.Entity?>(table == IpIdentity.FilingTypeTable ? new Microsoft.Xrm.Sdk.Entity(table, id) : stage),
            CancellationToken.None);

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        result.Refusal.IsUndecided.Should().BeTrue("a missing column is a malformed answer, never the exemption");
    }

    // ── Allowed ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("one_member_family")]
    [InlineData("named_family")]
    public async Task AnActiveCreate_WithTheMatchingFilingDate_IsCreated_Active_AndTheCreatedRaiseDecidesToRaise(string path)
    {
        ActiveCreateWorld();
        var family = path == "named_family" ? IpExistingFamily : (Guid?)null;

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingType, family, null, FilingDate), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var (_, rightId, fields) = _creates.Single(c => c.Table == IpFamilyInvariant.RightTable);
        Text(fields, "sprk_lifecycle").Should().Be("659490001");
        Text(fields, IpCreatingActionRaiser.FilingDateColumn).Should().Be("2024-03-01");
        _deletedFamilies.Should().BeEmpty();

        // As before: the create hook's CREATED decision on the right as written raises its creating Action on the filing date.
        var decision = IpCreatingActionRaiser.Decide(
            new IpRightRaiseFacts(rightId, null, IpFilingType, new DateOnly(2024, 3, 1), null, 659490001),
            IpCreatingActionRaiser.FilingCode, IpCreatingTrigger.Created);
        decision.Raises.Should().BeTrue();
        decision.Code.Should().Be(IpCreatingActionRaiser.RaiseCode);
    }

    [Fact]
    public async Task AnActiveCreate_OfAFilingTypeWithTheNoneCode_IsCreated_WithNoDate()
    {
        ActiveCreateWorld(filingCode: IpCreatingActionRaiser.NoActionSentinel);

        var outcome = await Service().CreateAsync(ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle(c => c.Table == IpFamilyInvariant.RightTable);
    }

    [Theory]
    [InlineData("planned")]
    [InlineData("closed")]
    [InlineData("no_stage")]
    public async Task APlannedClosedOrStagelessCreate_WithNoDate_IsCreatedAsBefore_EvenWithNoFilingType_OrABrokenCode(string start)
    {
        // A code the rule would refuse, and no filing type at all: neither is asked for outside an active stage.
        ActiveCreateWorld(filingCode: null);
        var (stage, reason) = start switch
        {
            "planned" => ((Guid?)IpStageDraftPlanned, (Guid?)null),
            "closed" => (IpStageClosed, IpReasonExpired),
            _ => ((Guid?)null, (Guid?)null),
        };

        var withType = await Service().CreateAsync(ActiveRightRequest(stage, IpFilingType, IpExistingFamily, reason), AsCaller(), CancellationToken.None);
        var withoutType = await Service().CreateAsync(ActiveRightRequest(stage, null, IpExistingFamily, reason), AsCaller(), CancellationToken.None);

        withType.Succeeded.Should().BeTrue(withType.Refusal?.Detail);
        withoutType.Succeeded.Should().BeTrue(withoutType.Refusal?.Detail);
        _creates.Count(c => c.Table == IpFamilyInvariant.RightTable).Should().Be(2);
    }
}
