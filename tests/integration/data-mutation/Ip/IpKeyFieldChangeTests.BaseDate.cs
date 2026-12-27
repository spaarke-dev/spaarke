using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 B4 (owner rule 2026-12-17: an active right has its filing type's base date): a key-field change that gives an ACTIVE right
/// (stored lifecycle neither Planned nor Closed) another filing type runs the base-date rule against the NEW type's creating-Action code, read as
/// the caller, with the right's stored dates (the key-field body carries no date: the user sets it first through the base-date route). A missing
/// matching date is 400 <c>ip_base_date_required</c>; a null, empty or unknown code is 500 <c>ip_check_failed</c>; <c>NONE</c> needs no date. A
/// Planned right, and a change that keeps the filing type, are not checked. Nothing is written on a refusal.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private static readonly Guid NewFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000b4");

    private Dictionary<string, object?> StoredRightRow => _caller.Rows[$"sprk_iprights({RightId:D})"];

    /// <summary>The right active (stage Filed, lifecycle Pending) with the given dates; the new filing type with the given code.</summary>
    private void ActiveRightMovingTo(string? newCode, string? filingDate = "2026-03-14", string? entryDate = null, long lifecycle = 659490001)
    {
        StoredRightRow["_sprk_stageid_value"] = Stage.ToString("D");
        StoredRightRow["sprk_lifecycle"] = lifecycle;
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = lifecycle; // the stored status agrees with its stage
        StoredRightRow["sprk_filingdate"] = filingDate;
        StoredRightRow["sprk_nationalphaseentrydate"] = entryDate;
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = "ASSET.FILING.RECORDED";
        _caller.Rows[$"sprk_ipfilingtype_refs({NewFilingType:D})"] = FilingTypeRow("TEST-PAT-NPE", requiredFacts: null);
        _caller.Rows[$"sprk_ipfilingtype_refs({NewFilingType:D})"]["sprk_creatingactioncode"] = newCode;
    }

    private bool NewCodeWasRead => _caller.Reads.Any(r => r.StartsWith($"sprk_ipfilingtype_refs({NewFilingType:D})?$select=sprk_creatingactioncode", StringComparison.Ordinal));

    private Task<IResult> ToNewFilingType() => Change(new { sprk_filingtypeid = NewFilingType.ToString("D") });

    [Fact]
    public async Task BaseDate_ANewFilingType_OnAnActiveRight_WithoutTheNewTypesDate_Is400BaseDateRequired_AndSendsNoPatch()
    {
        ActiveRightMovingTo("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", filingDate: "2026-03-14", entryDate: null);

        var problem = Problem(await ToNewFilingType(), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Be(
            "Set the national-phase entry date before changing the filing type of a right in an active stage. Nothing was changed.");
        _caller.Patches.Should().BeEmpty();
        NewCodeWasRead.Should().BeTrue("the NEW type's code is read, as the caller");
    }

    [Fact]
    public async Task BaseDate_ANewFilingType_OnAnInForceRight_NeedingTheFilingDate_IsRefusedWhenOnlyTheEntryDateIsSet()
    {
        ActiveRightMovingTo("ASSET.FILING.RECORDED", filingDate: null, entryDate: "2026-05-01", lifecycle: 659490002);

        Problem(await ToNewFilingType(), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired)
            .ProblemDetails.Detail.Should().StartWith("Set the filing date before changing the filing type");
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_ANewFilingType_OnAnActiveRight_WithTheNewTypesDate_IsWritten()
    {
        ActiveRightMovingTo("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", filingDate: "2026-03-14", entryDate: "2026-05-01");

        (await ToNewFilingType()).Should().BeOfType<NoContent>();
        _caller.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_ANewFilingType_WithTheNoneCode_IsWritten_WithNoDate()
    {
        ActiveRightMovingTo("NONE", filingDate: null, entryDate: null);

        (await ToNewFilingType()).Should().BeOfType<NoContent>();
        _caller.Patches.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SOMETHING.ELSE")]
    public async Task BaseDate_ANewFilingType_WhoseCodeIsNullEmptyOrUnknown_Is500CheckFailed_EvenWithBothDates(string? code)
    {
        ActiveRightMovingTo(code, filingDate: "2026-03-14", entryDate: "2026-05-01");

        Problem(await ToNewFilingType(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData(659490000L)] // Planned
    [InlineData(659490003L)] // Closed
    public async Task BaseDate_ANewFilingType_OnAPlannedOrClosedRight_IsNotChecked(long lifecycle)
    {
        ActiveRightMovingTo("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", filingDate: null, entryDate: null, lifecycle: lifecycle);

        var result = await ToNewFilingType();

        // A stored Closed status without a closed reason may be refused by the status rule; never by the base-date rule.
        if (lifecycle == 659490000L)
            result.Should().BeOfType<NoContent>();
        else if (result is ProblemHttpResult problem)
            problem.ProblemDetails.Extensions["errorCode"].Should().NotBe(IpErrorCodes.BaseDateRequired);
        NewCodeWasRead.Should().BeFalse();
    }

    [Fact]
    public async Task BaseDate_AnActiveRight_ChangingAnotherKeyField_OrNamingItsOwnFilingType_RunsNoBaseDateCheck()
    {
        ActiveRightMovingTo("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", filingDate: null, entryDate: null);

        (await Change(new { sprk_applicationnumber = "EP 23 123 456.7", sprk_filingtypeid = FilingType.ToString("D") })).Should().BeOfType<NoContent>();
        _caller.Reads.Should().NotContain(r => r.Contains("$select=sprk_creatingactioncode", StringComparison.Ordinal));
    }
}
