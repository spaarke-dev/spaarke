using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the first filing date of a PCT application or a European patent while the setting for a correction is off. It is saved with its change
/// request, in one transaction, on the version on which the right held none; nothing is read or written below the right. A stored date stays as it is.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private const string FirstDate = """{"sprk_filingdate":"2026-04-01"}""";
    private static readonly Guid FirstOffice = Guid.Parse("0b400000-0000-4000-8000-0000000000e4");
    private static readonly Guid FiledStage = Guid.Parse("0b400000-0000-4000-8000-0000000000e5");

    /// <summary>A Planned right of the type <paramref name="code"/> without a filing date.</summary>
    private void PlannedWithoutADate(string code)
    {
        PctWorld();
        var type = _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow(code, requiredFacts: null);
        type["sprk_route"] = code == "EP-PAT-EPCT" ? 659490004 : 659490000;
        type["sprk_creatingactioncode"] = code == "EP-PAT-EPCT" ? NpeCode : FilingCode;
        StoredRight["sprk_filingdate"] = null;
        StoredRight["sprk_lifecycle"] = Planned;
        StoredRight["_sprk_officeid_value"] = FirstOffice.ToString("D");
        StoredRight["sprk_iptype"] = 100000000L;
        _caller.Rows[$"sprk_countryregion_refs({FirstOffice:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        if (code != "EP-PAT-EPCT")
            return;

        // This one takes its date from its PCT application, which has it.
        type["sprk_parentrule"] = 659490001;
        StoredRight["_sprk_parentrightid_value"] = PctRight.ToString("D");
        _caller.Rows[PctPath] = new Dictionary<string, object?> { ["_sprk_filingtypeid_value"] = PctFilingType.ToString("D"), ["sprk_filingdate"] = "2026-04-01" };
        _caller.Rows[$"sprk_ipfilingtype_refs({PctFilingType:D})"] = new Dictionary<string, object?> { ["sprk_code"] = "WO-PAT-PCT" };
    }

    /// <summary>The right as the saved write left it, for the next request.</summary>
    private void Reload()
    {
        StoredRight["sprk_filingdate"] = ((DateTime)Written()["sprk_filingdate"]).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        StoredRight["versionnumber"] = Version + 1;
    }

    private Task<IResult> LeavePlanned()
    {
        foreach (var (stage, code, lifecycle) in new[] { (Stage, "DRAFT", Planned), (FiledStage, "FILED", Pending) })
        {
            _caller.Rows[$"sprk_ipstage_refs({stage:D})"] = new Dictionary<string, object?>
            {
                ["sprk_code"] = code,
                ["sprk_iptype"] = 100000000L,
                ["sprk_lifecycle"] = lifecycle,
                ["sprk_st27state"] = 659490000L,
                ["sprk_st27stage"] = 659490000L,
            };
        }

        // The stage change asks the gate's question about the right.
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync("caller-token", "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        return IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(new { sprk_stageid = FiledStage.ToString("D") }), _caller, _app.Object,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), _log, "trace-stage", CancellationToken.None);
    }

    [Theory]
    [InlineData("WO-PAT-PCT")]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public async Task FirstDate_WithTheSettingOff_IsSavedWithItsRow_AndTheRightLeavesPlanned(string code)
    {
        PlannedWithoutADate(code);
        if (code != "EP-PAT-EPCT")
            Problem(await LeavePlanned(), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        (await Correct(FirstDate, setting: null)).Should().BeOfType<NoContent>();

        Written().Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = new DateTime(2026, 4, 1),
            [IpKeyChangePerson.Column] = new EntityReference("systemuser", ActingUser),
        });
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.FilingDate], ActingUser), "nothing was replaced");
        _jobs.Order.Should().BeEmpty("the row is never created on its own");

        Reload();
        _writes.Clear();
        (await LeavePlanned()).Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle().Which.Version.Should().Be("8");
    }

    [Theory]
    [InlineData("WO-PAT-PCT")]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public async Task FirstDate_OnceItIsThere_IsNeitherReplacedNorCleared_WithTheSettingOff(string code)
    {
        PlannedWithoutADate(code);
        (await Correct(FirstDate, setting: null)).Should().BeOfType<NoContent>();
        Reload();
        _writes.Clear();
        _jobs.Stored.Clear();

        foreach (var body in new[] { """{"sprk_filingdate":"2026-04-02"}""", """{"sprk_filingdate":null}""" })
        {
            Problem(await Correct(body, setting: null), StatusCodes.Status503ServiceUnavailable, "ip_pct_filing_date_not_available")
                .ProblemDetails.Detail.Should().Be(PctNotAvailableText);
        }

        NothingStored();
        (await Correct(FirstDate, setting: null)).Should().BeOfType<NoContent>("the date stays");
        _jobs.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task FirstDate_WhenSomebodyElseSavedOneInBetween_Is409_AndNothingIsWritten()
    {
        PlannedWithoutADate("WO-PAT-PCT");
        _beforeTransaction = () =>
        {
            StoredRight["sprk_filingdate"] = "2026-02-02";
            StoredRight["versionnumber"] = Version + 1;
        };

        Problem(await Correct(FirstDate, setting: null), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        NothingStored();
        StoredRight["sprk_filingdate"].Should().Be("2026-02-02");
    }

    [Theory]
    [InlineData("the create fails", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("no owner team", StatusCodes.Status503ServiceUnavailable, IpErrorCodes.ChangeNotAvailable)]
    [InlineData("the team can't be read", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    public async Task FirstDate_WithoutItsRow_IsNotSaved(string why, int status, string code)
    {
        PlannedWithoutADate("EP-PAT-APP");
        var sent = new List<IReadOnlyList<OrganizationRequest>>();
        _app.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                sent.Add(requests);
                var row = requests.ToList().FindIndex(r => r is CreateRequest);
                return row < 0 ? Transaction(requests)
                    : Task.FromException(new DataverseTransactionException("the create failed", row, false, new TimeoutException("down")));
            });
        if (why == "no owner team")
            _jobs.Teams.Clear();
        else if (why == "the team can't be read")
            _jobs.TeamReadFault = new TimeoutException("down");

        Problem(await Correct(FirstDate, setting: null), status, code);

        NothingStored();
        if (why == "the create fails")
            sent.Should().ContainSingle().Subject.Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        else
            sent.Should().BeEmpty();
    }

    /// <summary>The answer, every read and write in their order, and the log are the same whatever is below the right.</summary>
    [Fact]
    public async Task FirstDate_WithTheSettingOff_AnswersAndWorksTheSame_WithAndWithoutRightsBelow()
    {
        PlannedWithoutADate("WO-PAT-PCT");
        async Task<(string Answer, List<string> Reads, List<string> Application, List<string> Log)> Once()
        {
            _caller.Reads.Clear();
            _app.Invocations.Clear();
            _log.Lines.Clear();
            _writes.Clear();
            _jobs.Stored.Clear();
            var answer = await BytesOf(await Correct(FirstDate, setting: null));
            var rowId = _jobs.Single().Id.ToString("D");
            return (answer, [.. _caller.Reads],
                [.. _app.Invocations.Select(i => i.Method.Name + " " + (i.Arguments[0] switch
                {
                    QueryExpression q => q.EntityName,
                    IReadOnlyList<OrganizationRequest> r => string.Join(",", r.Select(x => x.RequestName)),
                    string s => s,
                    _ => "",
                }))],
                [.. _log.Lines.Select(l => $"{l.Level} {l.Message.Replace(rowId, "row", StringComparison.Ordinal)}")]);
        }

        var without = await Once();
        without.Answer.Should().StartWith("204|").And.EndWith("|");
        without.Log.Should().ContainSingle().Which.Should().StartWith("Information");

        Below(Phase(1), date: null);
        Below(Phase(2), date: "2020-01-01");
        Below(Phase(3), date: null);
        _caller.Denied.Add($"sprk_iprights({Phase(3):D})");
        var with = await Once();

        with.Answer.Should().Be(without.Answer);
        with.Reads.Should().Equal(without.Reads).And.NotContain(r => r.StartsWith("sprk_iprights?", StringComparison.Ordinal));
        with.Application.Should().Equal(without.Application);
        with.Log.Should().Equal(without.Log);
        _phaseWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task FirstDate_WithTheSettingOn_IsCopiedAndAnsweredAsAnyCorrection()
    {
        PlannedWithoutADate("WO-PAT-PCT");
        Below(Phase(1), date: null);
        Below(Phase(2), date: "2020-01-01");

        Saved(await Correct(FirstDate)).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"), Row(Phase(2), "OTHER_DATE"));

        _phaseWrites.Select(w => w.Id).Should().Equal(Phase(1));
        _jobs.Single().Change.ReplacedDate.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public async Task FirstDate_WhenTheStoredDateCannotBeRead_IsNotTakenForAFirstOne(string? setting)
    {
        PlannedWithoutADate("WO-PAT-PCT");
        StoredRight["sprk_filingdate"] = "no date";

        Problem(await Correct(FirstDate, setting), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingStored();
    }
}
