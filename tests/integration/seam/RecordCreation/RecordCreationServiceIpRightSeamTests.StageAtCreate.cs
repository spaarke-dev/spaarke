using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): a new IP right may name the stage it starts in while <c>sprk_stageid</c> is under field
/// security, because the right's create rules decide the stage; every other secured column is refused as before; and a right created at Approved to
/// file carries the approver and date a move there stamps. A PARTIAL of the pipeline seam fixture: the REAL service, rules and caller checks.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid IpStageApproved = Guid.Parse("a0230000-0000-4000-8000-0000000000b2");
    private static readonly Guid IpStageOfADesign = Guid.Parse("a0230000-0000-4000-8000-0000000000b3");
    private static readonly Guid OtherApprover = Guid.Parse("a0230000-0000-4000-8000-0000000000c1");
    private static readonly Guid ContactApprover = Guid.Parse("a0230000-0000-4000-8000-0000000000c2");

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The active-create world with the stage column reported secured, the Approved to file stage (Planned) and a design's Planned stage.</summary>
    private void SecuredStageWorld()
    {
        ActiveCreateWorld();
        _scripted.SecuredColumns.Add("sprk_stageid");
        _scripted.Held.Add("prvAppendToUser");
        (_scripted.BusinessUnitOf[Caller], _scripted.BusinessUnitOf[OtherApprover]) = (Directory.ChildBu, Directory.ChildBu);
        _scripted.Depths["prvAppendToUser"] = "Local";
        _scripted.RowValues[IpStageApproved] = new Dictionary<string, object?>(_scripted.RowValues[IpStageDraftPlanned])
        {
            ["sprk_code"] = IpStatusRules.ApprovedToFileStageCode,
        };
        _scripted.RowValues[IpStageOfADesign] = new Dictionary<string, object?>(_scripted.RowValues[IpStageDraftPlanned]) { ["sprk_iptype"] = 659490002L };
    }

    private Task<RecordCreationOutcome> CreateRight(Guid stage, Guid? family, params (string Column, object? Value)[] more) =>
        Service().CreateAsync(ActiveRightRequest(stage, IpFilingType, family, null, more), AsCaller(), CancellationToken.None);

    private Dictionary<string, object?> TheRight() => _creates.Should().ContainSingle(c => c.Table == IpFamilyInvariant.RightTable).Subject.Fields;

    private void RefusedByCode(RecordCreationOutcome outcome, string code, int status)
    {
        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(code);
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(status);
        NothingLeftWritten();
    }

    // ── The stage of a new right, while its column is secured ───────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecuredStage_APlannedStage_IsCreated(bool namesItsFamily)
    {
        SecuredStageWorld();

        var outcome = await CreateRight(IpStageDraftPlanned, namesItsFamily ? IpExistingFamily : null);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), "sprk_StageId@odata.bind").Should().Be($"/sprk_ipstage_refs({IpStageDraftPlanned:D})");
        Text(TheRight(), "sprk_lifecycle").Should().Be("659490000");
    }

    [Fact]
    public async Task ASecuredStage_AnActiveStageWithItsDate_IsCreated()
    {
        SecuredStageWorld();

        var outcome = await CreateRight(IpStageFiled, IpExistingFamily, FilingDate);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), "sprk_lifecycle").Should().Be("659490001");
    }

    [Fact]
    public async Task SecuredBaseDates_ARightWithBothDates_IsCreatedWithThem()
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_filingdate", "sprk_nationalphaseentrydate"]);

        var outcome = await CreateRight(IpStageFiled, IpExistingFamily, FilingDate, EntryDate);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), "sprk_filingdate").Should().Be((string)FilingDate.Item2!);
        Text(TheRight(), "sprk_nationalphaseentrydate").Should().Be((string)EntryDate.Item2!);
    }

    /// <summary>A right is created in the family it names, or in the one the create makes for it, while the two columns are secured.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecuredFamily_ARight_IsCreatedWithItsFamilyAndTheStamp(bool namesItsFamily)
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_familyid", "sprk_regardingipfamily"]);

        var outcome = await CreateRight(IpStageDraftPlanned, namesItsFamily ? IpExistingFamily : null);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var family = Text(TheRight(), "sprk_FamilyId@odata.bind");
        family.Should().StartWith("/sprk_ipfamilies(");
        if (namesItsFamily)
            family.Should().Be($"/sprk_ipfamilies({IpExistingFamily:D})");
        Text(TheRight(), "sprk_RegardingIPFamily@odata.bind").Should().Be(family);
    }

    [Fact]
    public async Task SecuredBaseDates_AnotherSecuredColumnOfTheRight_IsStillRefused_NamingItAlone()
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_filingdate", "sprk_nationalphaseentrydate", "sprk_applicationnumber"]);

        var outcome = await CreateRight(IpStageFiled, IpExistingFamily, FilingDate);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.DeniedCode);
        outcome.Refusal.Detail.Should().Contain("sprk_applicationnumber").And.NotContain("sprk_filingdate");
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("prvCreatesprk_ipright")]
    [InlineData("prvAppendsprk_ipright")]
    [InlineData("prvAppendTosprk_ipstage_ref")]
    public async Task SecuredBaseDates_ACallerWithoutOneOfTheRights_IsRefused_AndNothingIsWritten(string missing)
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_filingdate", "sprk_nationalphaseentrydate"]);
        _scripted.Held.Remove(missing);

        var outcome = await CreateRight(IpStageFiled, IpExistingFamily, FilingDate);

        outcome.Refusal.Should().NotBeNull();
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().BeOneOf(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound);
        _creates.Should().BeEmpty();
    }

    /// <summary>The filing date of a right that takes it from its parent is the parent's, whatever stage the right starts in.</summary>
    [Theory]
    [InlineData("pct", "planned", IpErrorCodes.FilingDateNotPct)]
    [InlineData("pct", "no_stage", IpErrorCodes.FilingDateNotPct)]
    [InlineData("european", "planned", IpErrorCodes.FilingDateNotEuropean)]
    [InlineData("european", "no_stage", IpErrorCodes.FilingDateNotEuropean)]
    // A right is never created closed: that refusal comes first. The date rule itself does not read the stage (IpInternationalFilingDateTests).
    [InlineData("pct", "closed", IpErrorCodes.CloseWithoutReason)]
    [InlineData("european", "closed", IpErrorCodes.CloseWithoutReason)]
    public async Task SecuredBaseDates_AnotherDateThanTheParents_IsRefusedInEveryStage_AndNothingIsWritten(string parent, string start, string code)
    {
        if (parent == "pct")
            PhaseCreateWorld();
        else
            PartCreateWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_stageid", "sprk_filingdate", "sprk_nationalphaseentrydate"]);
        Guid? stage = start switch { "planned" => IpStageDraftPlanned, "closed" => IpStageClosed, _ => null };

        var outcome = await CreatePhaseRight(stage, UnderThePct, EntryDate, ("sprk_filingdate", "2023-06-02"));

        outcome.Refusal!.Code.Should().Be(code);
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecuredStage_AnActiveStageWithoutItsDate_IsBaseDateRequired_AndNothingIsWritten()
    {
        SecuredStageWorld();

        RefusedByCode(await CreateRight(IpStageFiled, null), IpErrorCodes.BaseDateRequired, StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task ASecuredStage_AClosingStage_IsCloseWithoutReason_AndNothingIsWritten()
    {
        SecuredStageWorld();

        RefusedByCode(await CreateRight(IpStageClosed, null), IpErrorCodes.CloseWithoutReason, StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task ASecuredStage_AStageOfAnotherIpType_IsRefusedByItsCode_AndNothingIsWritten()
    {
        SecuredStageWorld();

        RefusedByCode(await CreateRight(IpStageOfADesign, null), IpErrorCodes.StageIpTypeMismatch, StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task ASecuredStage_ACallerWithoutAppendToOnTheStage_IsRefused_AndNothingIsWritten()
    {
        SecuredStageWorld();
        _scripted.Held.Remove("prvAppendTosprk_ipstage_ref");

        var outcome = await CreateRight(IpStageDraftPlanned, IpExistingFamily);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.NotFoundOrDenied);
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_lifecycle", 659490001)]
    [InlineData("sprk_ClosedReasonId_bind", "/sprk_ipclosedreason_refs(a0230000-0000-4000-8000-0000000000a3)")]
    public async Task ASecuredStage_TheOtherStatusColumnsSentByTheCaller_AreStillRefused(string column, object value)
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.UnionWith(["sprk_lifecycle", "sprk_closedreasonid"]);

        var outcome = await CreateRight(IpStageDraftPlanned, null, (column, value));

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Kind.Should().BeOneOf(RecordCreationRefusalKind.BlockedColumn, RecordCreationRefusalKind.Forbidden);
        NothingLeftWritten();
    }

    [Fact]
    public async Task ASecuredStage_AnotherSecuredColumnOfTheRight_IsStillRefused_NamingItAlone()
    {
        SecuredStageWorld();
        _scripted.SecuredColumns.Add("sprk_applicationnumber");

        var outcome = await CreateRight(IpStageDraftPlanned, IpExistingFamily);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.DeniedCode);
        outcome.Refusal.Detail.Should().Contain("sprk_applicationnumber").And.NotContain("sprk_stageid");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecuredStage_AFamilyWizardMember_IsCreatedPlanned()
    {
        WizardMemberWorld();
        _scripted.SecuredColumns.Add("sprk_stageid");
        var writer = MemberWriter();

        await writer.CreateAsync(WizardBound(), WizardMember(), WizardCaller(), "seam-trace", CancellationToken.None);

        var outcome = writer.Outcomes.Should().ContainSingle().Subject;
        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), "sprk_StageId@odata.bind").Should().Be($"/sprk_ipstage_refs({IpStagePlanned:D})");
        TheRight().Should().NotContainKeys("sprk_ApprovedByUserId@odata.bind", "sprk_approvedtofileon");
    }

    // ── A right created at Approved to file carries the approval a move there stamps ────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreatedApprovedToFile_NamingNoApproval_IsStampedWithTheActingUserAndToday(bool namesItsFamily)
    {
        SecuredStageWorld();

        var outcome = await CreateRight(IpStageApproved, namesItsFamily ? IpExistingFamily : null);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), "sprk_ApprovedByUserId@odata.bind").Should().Be($"/systemusers({Caller:D})");
        Text(TheRight(), "sprk_approvedtofileon").Should().Be(Today);
        TheRight().Should().NotContainKey("sprk_ApprovedByContactId@odata.bind");
    }

    [Theory]
    [InlineData("user")]
    [InlineData("contact")]
    public async Task CreatedApprovedToFile_NamingAnApproverAndADate_KeepsBoth(string kind)
    {
        SecuredStageWorld();
        var approver = kind == "user"
            ? ("sprk_ApprovedByUserId_bind", $"/systemusers({OtherApprover:D})")
            : ("sprk_ApprovedByContactId_bind", $"/contacts({ContactApprover:D})");

        var outcome = await CreateRight(IpStageApproved, IpExistingFamily, approver, ("sprk_approvedtofileon", "2026-12-01"));

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(TheRight(), approver.Item1.Replace("_bind", "@odata.bind", StringComparison.Ordinal)).Should().Be(approver.Item2);
        TheRight().Keys.Count(k => k.StartsWith("sprk_ApprovedBy", StringComparison.OrdinalIgnoreCase)).Should().Be(1, "at most one approver");
        Text(TheRight(), "sprk_approvedtofileon").Should().Be("2026-12-01");
    }

    [Fact]
    public async Task CreatedApprovedToFile_NamingTwoApprovers_IsRefusedAsTheStageChangeRefusesThem_AndNothingIsWritten()
    {
        SecuredStageWorld();

        var outcome = await CreateRight(IpStageApproved, null,
            ("sprk_ApprovedByUserId_bind", $"/systemusers({OtherApprover:D})"), ("sprk_ApprovedByContactId_bind", $"/contacts({ContactApprover:D})"));

        RefusedByCode(outcome, IpErrorCodes.KeyChangeInvalid, StatusCodes.Status400BadRequest);
        Problem(outcome, IpFamilyInvariant.RightTable).Detail.Should().Be("At most one of the approving user and contact may be named. Nothing was created.");
    }

    [Fact]
    public async Task CreatedApprovedToFile_ByACallerWithoutAppendToOnTheirOwnUserRow_IsRefused_AndNothingIsWritten()
    {
        SecuredStageWorld();
        _scripted.Held.Remove("prvAppendToUser");

        var outcome = await CreateRight(IpStageApproved, null);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.NotFoundOrDenied, "the stamped approver is asked as the caller, as on the stage change");
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(StatusCodes.Status404NotFound);
        NothingLeftWritten();

        (await CreateRight(IpStageDraftPlanned, IpExistingFamily)).Succeeded.Should().BeTrue("no other stage names an approver");
    }

    [Fact]
    public async Task CreatedAtAnotherPlannedStage_NoApprovalIsStamped()
    {
        SecuredStageWorld();

        (await CreateRight(IpStageDraftPlanned, IpExistingFamily)).Succeeded.Should().BeTrue();

        TheRight().Should().NotContainKeys("sprk_ApprovedByUserId@odata.bind", "sprk_ApprovedByContactId@odata.bind", "sprk_approvedtofileon");
    }

    [Fact]
    public async Task CreatedApprovedToFile_AsTheSystem_IsRefused_AndNothingIsWritten()
    {
        SecuredStageWorld();
        var request = await MappedRequest(IpFamilyInvariant.RightTable, new
        {
            sprk_name = "Widget",
            sprk_iptype = Patent,
            sprk_stageid = Lookup("sprk_ipstage_ref", IpStageApproved),
        });

        var outcome = await Service().CreateAsync(request,
            RecordCreationPrincipal.ForSystem(Sprk.Bff.Api.Services.Dataverse.RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.SystemPrincipalUnsupportedCode);
        _createAttempts.Should().BeEmpty();
    }
}
