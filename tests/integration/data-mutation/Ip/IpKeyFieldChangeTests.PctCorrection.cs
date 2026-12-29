using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): a filing type change that gives another filing date to a right that is a PCT application before or
/// after it is behind the same setting as the correction on the base-date route.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private Task<IResult> ChangePct(object body, bool on) =>
        IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object,
            new ConfigurationBuilder().AddInMemoryCollection([new("Ip:PctFilingDateCorrection:Enabled", on ? "true" : null)]).Build(),
            NullLogger.Instance, "trace-pct", CancellationToken.None, AnyParentMove());

    /// <summary>The right becomes a PCT application, or stops being one, with another filing date in the same change.</summary>
    private Dictionary<string, object?> PctChange(bool becomes)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        if (becomes)
            return Body(Type(PctType), Parent(null), Filed("2024-06-01"));

        StoredRightRow["_sprk_filingtypeid_value"] = PctType.ToString("D");
        StoredRightRow["_sprk_parentrightid_value"] = null;
        return Body(Type(PhaseType), Parent(PctTwo));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PctCorrection_WithTheSettingOff_ARightThatIsOneBeforeOrAfter_GetsNoOtherDate_AndHasNoRow(bool becomes)
    {
        var body = PctChange(becomes);

        Refused(await ChangePct(body, on: false), "ip_pct_filing_date_not_available", StatusCodes.Status503ServiceUnavailable)
            .ProblemDetails.Detail.Should().Be("The filing date of a PCT application or a European patent can't be changed right now, so nothing was changed. Ask your administrator.");
        _jobs.Stored.Should().BeEmpty();

        // The filing type alone, the date staying, is as before.
        if (becomes)
        {
            (await ChangePct(Body(Type(PctType), Parent(null), Filed("2023-06-01")), on: false)).Should().BeOfType<NoContent>();
            _jobs.Single().Change.Kinds.Should().NotContain(IpFactsChangeKind.FilingDate);
        }
    }

    [Theory]
    [InlineData("EP-PAT-APP", true)]
    [InlineData("EP-PAT-EPCT", false)]
    [InlineData("EP-PAT-DIV", true)]
    public async Task PctCorrection_AEuropeanPatentBeforeOrAfter_IsBehindTheSameSetting_AndSavedWithItOn(string code, bool becomes)
    {
        async Task<IResult> Apply(bool on)
        {
            var body = PctChange(becomes);
            _caller.Rows[TypeRow(PctType)]["sprk_code"] = code;
            if (!becomes)
            {
                body = Body(Type(FilingType), Parent(null), Filed("2024-06-01"));
            }

            return await ChangePct(body, on);
        }

        Refused(await Apply(on: false), "ip_pct_filing_date_not_available", StatusCodes.Status503ServiceUnavailable)
            .ProblemDetails.Detail.Should().Be("The filing date of a PCT application or a European patent can't be changed right now, so nothing was changed. Ask your administrator.");
        _jobs.Stored.Should().BeEmpty();

        var saved = await Apply(on: true);
        if (becomes)
        {
            saved.Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value!.Notices.Select(n => n.Message).Should().Equal(
                "Other rights, also ones you can't open, may follow this date later, and dates that depend on it are calculated again.",
                "Open Tasks keep their old dates until then.");
            _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2023, 6, 1), "the follow-up copies the date");
        }
        else
        {
            saved.Should().BeOfType<NoContent>("the right gives its date to no other");
        }

        WrittenFilingDate().Should().Be("2024-06-01");
    }

    /// <summary>The type after the change takes the date from its PCT application and gives it to its own validations: the setting holds for it too.</summary>
    [Fact]
    public async Task PctCorrection_ARightThatBecomesAPhaseRightThatIsAEuropeanPatent_IsBehindTheSetting_AndAnswersWithTheTwoSentences()
    {
        PhaseWorld(onPhase: false, PctOne, "2024-06-01");
        _caller.Rows[TypeRow(PhaseType)]["sprk_code"] = "EP-PAT-EPCT";
        _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490004;

        Refused(await ChangePct(Body(Type(PhaseType)), on: false), "ip_pct_filing_date_not_available", StatusCodes.Status503ServiceUnavailable);
        _jobs.Stored.Should().BeEmpty();

        (await ChangePct(Body(Type(PhaseType)), on: true)).Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value!
            .Notices.Select(n => n.Code).Should().Equal("ip_filing_date.others_follow", "ip_filing_date.tasks_keep_dates");
        WrittenFilingDate().Should().Be("2023-06-01");
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2024, 6, 1));
    }

    [Fact]
    public async Task PctCorrection_WithTheSettingOn_ARightThatBecomesOne_IsSavedWithItsRow_AndTheAnswerHasTheTwoSentences()
    {
        var saved = (await ChangePct(PctChange(becomes: true), on: true)).Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value!;

        saved.Notices.Select(n => n.Message).Should().Equal(
            "Other rights, also ones you can't open, may follow this date later, and dates that depend on it are calculated again.",
            "Open Tasks keep their old dates until then.");
        WrittenFilingDate().Should().Be("2024-06-01");
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2023, 6, 1));
    }

    [Fact]
    public async Task PctCorrection_WithTheSettingOn_ARightThatStopsBeingOne_IsSaved()
    {
        (await ChangePct(PctChange(becomes: false), on: true)).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-07-01");
    }
}
