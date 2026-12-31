using System.Data;
using System.Globalization;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): another filing date of a PCT application through the typed base-date change. Behind one setting, off by
/// default; on, the phase rights below it that the caller can read get the date, each on its own version, and the answer names those rights and says the
/// same two sentences every time.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private const string PctNotAvailableText = "The filing date of a PCT application or a European patent can't be changed right now, so nothing was changed. Ask your administrator.";
    private const string OthersFollowText = "Other rights, also ones you can't open, may follow this date later, and dates that depend on it are calculated again.";
    private const string TasksKeepText = "Open Tasks keep their old dates until then.";
    private const string Corrected = """{"sprk_filingdate":"2026-04-01"}""";

    private static readonly Guid NationalType = Guid.Parse("0b400000-0000-4000-8000-0000000000f1");
    private static readonly Guid RegionalType = Guid.Parse("0b400000-0000-4000-8000-0000000000f2");
    private static readonly Guid DirectType = Guid.Parse("0b400000-0000-4000-8000-0000000000f3");

    private readonly List<(Guid Id, Dictionary<string, object> Fields)> _phaseWrites = [];
    private readonly List<Guid> _listed = [];
    private Action<Guid>? _beforePhaseWrite;

    private static IConfiguration Setting(string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection([new("Ip:PctFilingDateCorrection:Enabled", value)]).Build();

    private static Guid Phase(int n) => Guid.Parse($"0b400000-0000-4000-8000-00000000{n:x4}");

    private static IpPctFilingDateCorrection.RightOutcome Row(Guid id, string outcome) => new(id, outcome);

    /// <summary>The right is a PCT application filed on 2026-03-14; the filing types of the rights below it.</summary>
    private void PctWorld()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_code"] = "WO-PAT-PCT";
        foreach (var (type, route) in new[] { (NationalType, 659490002L), (RegionalType, 659490004L), (DirectType, 659490000L) })
            _caller.Rows[$"sprk_ipfilingtype_refs({type:D})"] = new Dictionary<string, object?> { ["sprk_route"] = route };
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", It.Is<Guid>(id => id != RightId), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken token) =>
            {
                _beforePhaseWrite?.Invoke(id);
                token.ThrowIfCancellationRequested();
                var row = _caller.Rows[$"sprk_iprights({id:D})"];
                if (version != Convert.ToString(row["versionnumber"], CultureInfo.InvariantCulture))
                    throw new DBConcurrencyException("ConcurrencyVersionMismatch");
                _phaseWrites.Add((id, fields));
                row["sprk_filingdate"] = ((DateTime)fields["sprk_filingdate"]).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return Task.CompletedTask;
            });
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) => IpKeyFieldChangeTests.ListedAsApplication(query, RightId,
                _listed.Select(id => new Dictionary<string, object?>(_caller.Rows[$"sprk_iprights({id:D})"]) { ["sprk_iprightid"] = id.ToString("D") })));
        List();
    }

    private void List() => _caller.Rows["sprk_iprights"] = new Dictionary<string, object?>
    {
        ["value"] = _listed.Where(id => !_caller.Denied.Contains($"sprk_iprights({id:D})")).Select(id => new Dictionary<string, object?>
        {
            ["sprk_iprightid"] = id.ToString("D"),
            ["_sprk_filingtypeid_value"] = _caller.Rows[$"sprk_iprights({id:D})"]["_sprk_filingtypeid_value"],
        }).ToArray(),
    };

    private Dictionary<string, object?> Below(Guid id, string? date = "2026-03-14", Guid? type = null)
    {
        _listed.Add(id);
        var row = _caller.Rows[$"sprk_iprights({id:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_parentrightid_value"] = RightId.ToString("D"),
            ["_sprk_filingtypeid_value"] = (type ?? NationalType).ToString("D"),
            ["sprk_filingdate"] = date,
            ["versionnumber"] = 40L,
        };
        List();
        return row;
    }

    private Task<IResult> Correct(string json = Corrected, string? setting = "true", TimeProvider? clock = null) =>
        IpBaseDateChange.ApplyAsync(RightId, System.Text.Json.JsonDocument.Parse(json).RootElement.Clone(), _caller, _app.Object, Setting(setting),
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), _log, "trace-pct", CancellationToken.None, clock);

    private static IpPctFilingDateCorrection.CorrectionAnswer Saved(IResult result)
    {
        var answer = result.Should().BeOfType<Ok<IpPctFilingDateCorrection.CorrectionAnswer>>().Subject.Value!;
        answer.Notices.Select(n => n.Message).Should().Equal(OthersFollowText, TasksKeepText);
        return answer;
    }

    private static async Task<string> BytesOf(IResult result)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;
        await result.ExecuteAsync(http);
        return $"{http.Response.StatusCode}|{http.Response.ContentType}|{Encoding.UTF8.GetString(body.ToArray())}";
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("false", true)]
    [InlineData("yes", true)]
    public async Task PctCorrection_WithTheSettingOff_IsRefused_WithOrWithoutPhaseRights_AndNothingIsStored(string? setting, bool phaseRights)
    {
        PctWorld();
        if (phaseRights)
            Below(Phase(1));

        foreach (var body in new[] { Corrected, """{"sprk_filingdate":null}""", """{"sprk_filingdate":"2026-04-01","sprk_nationalphaseentrydate":"2026-06-01"}""" })
        {
            Problem(await Correct(body, setting), StatusCodes.Status503ServiceUnavailable, "ip_pct_filing_date_not_available")
                .ProblemDetails.Detail.Should().Be(PctNotAvailableText);
        }

        NothingStored();
        _phaseWrites.Should().BeEmpty();
        _caller.Reads.Should().NotContain(r => r.StartsWith("sprk_iprights?", StringComparison.Ordinal), "the refusal does not look below the application");
    }

    [Fact]
    public async Task PctCorrection_WithTheSettingOff_EverythingElseIsAsBefore()
    {
        PctWorld();
        (await Correct("""{"sprk_nationalphaseentrydate":"2026-06-01"}""", setting: null)).Should().BeOfType<NoContent>("the filing date is not named");
        (await Correct("""{"sprk_filingdate":"2026-03-14"}""", setting: null)).Should().BeOfType<NoContent>("the date stays");

        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_code"] = "US-PAT-UTIL";
        (await Correct(setting: null)).Should().BeOfType<NoContent>("another filing type");
        StoredRight["_sprk_filingtypeid_value"] = null;
        (await Correct("""{"sprk_filingdate":"2026-04-02"}""", setting: null)).Should().BeOfType<NoContent>("no filing type");
    }

    [Theory]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public async Task PctCorrection_AEuropeanPatent_IsBehindTheSameSetting_AndSavedWithItOn(string code)
    {
        PctWorld();
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_code"] = code;

        foreach (var body in new[] { Corrected, """{"sprk_filingdate":null}""", """{"sprk_filingdate":"2026-04-01","sprk_nationalphaseentrydate":"2026-06-01"}""" })
        {
            Problem(await Correct(body, setting: null), StatusCodes.Status503ServiceUnavailable, "ip_pct_filing_date_not_available")
                .ProblemDetails.Detail.Should().Be(PctNotAvailableText);
        }

        NothingStored();
        (await Correct("""{"sprk_filingdate":"2026-03-14"}""", setting: null)).Should().BeOfType<NoContent>("the date stays");
        _writes.Clear();

        Saved(await Correct(setting: "true")).Rights.Should().BeEmpty("the answer is the one of a PCT application, with or without rights below");
        Written()["sprk_filingdate"].Should().Be(new DateTime(2026, 4, 1));
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14), "the change is recorded as every other one");
        (await Correct("""{"sprk_nationalphaseentrydate":"2026-06-01"}""", setting: null)).Should().BeOfType<NoContent>("the filing date is not named");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task PctCorrection_AFilingTypeThatCannotBeRead_IsCheckFailed_AndNothingIsStored(string setting)
    {
        PctWorld();
        _caller.Denied.Add($"sprk_ipfilingtype_refs({FilingType:D})");
        Problem(await Correct(setting: setting), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Denied.Clear();
        _caller.Faulted.Add($"sprk_ipfilingtype_refs({FilingType:D})");
        Problem(await Correct(setting: setting), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingStored();
    }

    [Fact]
    public async Task PctCorrection_PhaseRightsOnTheReplacedDateOrNone_GetTheDate_InTheOrderOfTheirIds_WithThePersonAndTheirVersion()
    {
        PctWorld();
        Below(Phase(3), date: null, type: RegionalType);
        Below(Phase(1));
        Below(Phase(2), date: "2026-04-01");
        Below(Phase(4), type: DirectType);
        AddAction(IpCreatingTrigger.Created, code: NpeCode);

        var answer = Saved(await Correct());

        answer.Rights.Should().Equal(Row(Phase(1), "FOLLOWED"), Row(Phase(2), "FOLLOWED"), Row(Phase(3), "FOLLOWED"));
        _phaseWrites.Select(w => w.Id).Should().Equal(Phase(1), Phase(3));
        _phaseWrites.Should().AllSatisfy(w => w.Fields.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = new DateTime(2026, 4, 1),
            [IpKeyChangePerson.Column] = new EntityReference("systemuser", ActingUser),
        }, "the date and the person, nothing else"));
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));
        _actionRows.Values.Should().ContainSingle().Which["sprk_basedate"].Should().Be(StoredActionDate, "a phase right's Action runs from the entry date");
    }

    [Theory]
    [InlineData("2020-01-01")]
    [InlineData("2026-03-15")]
    public async Task PctCorrection_ARightWithAnotherDate_IsNeverOverwritten(string held)
    {
        PctWorld();
        Below(Phase(1), date: held);

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "OTHER_DATE"));
        _phaseWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task PctCorrection_AClearedDate_IsNotCopied()
    {
        PctWorld();
        StoredRight["sprk_lifecycle"] = Planned;
        Below(Phase(1));
        Below(Phase(2), date: null);

        Saved(await Correct("""{"sprk_filingdate":null}""")).Rights.Should().Equal(Row(Phase(1), "OTHER_DATE"), Row(Phase(2), "FOLLOWED"));
        _phaseWrites.Should().BeEmpty();
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("another_type")]
    [InlineData("closed_to_the_caller")]
    [InlineData("changed")]
    [InlineData("read_faults")]
    [InlineData("write_faults")]
    public async Task PctCorrection_EachRightIsReadAgain_AndWrittenOnlyAsItIsNow(string change)
    {
        PctWorld();
        var row = Below(Phase(1));
        Below(Phase(2));
        var path = $"sprk_iprights({Phase(1):D})";
        // After the list was read: the right's own transaction is the last thing before the copy.
        _beforeTransaction = () =>
        {
            switch (change)
            {
                case "moved":
                    row["_sprk_parentrightid_value"] = Guid.NewGuid().ToString("D");
                    break;
                case "another_type":
                    row["_sprk_filingtypeid_value"] = DirectType.ToString("D");
                    break;
                case "closed_to_the_caller":
                    _caller.Denied.Add(path);
                    break;
                case "read_faults":
                    _caller.Faulted.Add(path);
                    break;
            }
        };
        _beforePhaseWrite = id =>
        {
            if (id == Phase(1) && change == "changed")
                row["versionnumber"] = 41L;
            if (id == Phase(1) && change == "write_faults")
                throw new TimeoutException("down");
        };

        var rights = Saved(await Correct()).Rights;

        rights[^1].Should().Be(Row(Phase(2), "FOLLOWED"), "one right never stops the others");
        if (change is "changed" or "read_faults" or "write_faults")
            rights[0].Should().Be(Row(Phase(1), "NOT_YET"));
        else
            rights.Should().ContainSingle();
        _phaseWrites.Select(w => w.Id).Should().Equal(Phase(2));
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2026"), "ids and codes only");
    }

    [Fact]
    public async Task PctCorrection_PastTheMostRights_TheRestIsNotYet()
    {
        PctWorld();
        for (var n = 1; n <= IpPctFilingDateCorrection.MaxRightsPerRequest + 2; n++)
            Below(Phase(n));

        var rights = Saved(await Correct()).Rights;

        rights.Should().HaveCount(IpPctFilingDateCorrection.MaxRightsPerRequest + 2);
        rights.Take(IpPctFilingDateCorrection.MaxRightsPerRequest).Should().OnlyContain(r => r.Outcome == "FOLLOWED");
        rights.Skip(IpPctFilingDateCorrection.MaxRightsPerRequest).Should().OnlyContain(r => r.Outcome == "NOT_YET");
        _phaseWrites.Should().HaveCount(IpPctFilingDateCorrection.MaxRightsPerRequest);
    }

    [Fact]
    public async Task PctCorrection_PastTheTimeLimit_TheRightOnItsWayAndTheRestAreNotYet()
    {
        PctWorld();
        Below(Phase(1));
        Below(Phase(2));
        Below(Phase(3));
        var clock = new FakeTimeProvider();
        _beforePhaseWrite = id =>
        {
            if (id == Phase(2))
                clock.Advance(IpPctFilingDateCorrection.RequestTimeLimit);
        };

        Saved(await Correct(clock: clock)).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"), Row(Phase(2), "NOT_YET"), Row(Phase(3), "NOT_YET"));
        Written()["sprk_filingdate"].Should().Be(new DateTime(2026, 4, 1), "the date itself is saved");
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("next_page")]
    [InlineData("type")]
    [InlineData("list fault")]
    [InlineData("list next page")]
    [InlineData("no route")]
    [InlineData("unknown route")]
    public async Task PctCorrection_WhenTheRightsBelowCannotAllBeRead_NothingIsStored(string failure)
    {
        PctWorld();
        Below(Phase(1));
        if (failure == "fault")
            _caller.OnGet = path => path.StartsWith("sprk_iprights?", StringComparison.Ordinal) ? DataverseUserResponse.Fail(503, "x", "down") : null;
        else if (failure == "next_page")
            _caller.Rows["sprk_iprights"]["@odata.nextLink"] = "more";
        else if (failure is "no route" or "unknown route")
            _caller.Rows[$"sprk_ipfilingtype_refs({NationalType:D})"]["sprk_route"] = failure == "no route" ? null : 659490099L;
        else if (failure.StartsWith("list", StringComparison.Ordinal))
        {
            var list = _app.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()));
            if (failure == "list fault")
                list.ThrowsAsync(new TimeoutException("down"));
            else
                list.ReturnsAsync(new EntityCollection { MoreRecords = true });
        }
        else
            _caller.Denied.Add($"sprk_ipfilingtype_refs({NationalType:D})");

        Problem(await Correct(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingStored();
        _phaseWrites.Should().BeEmpty();
    }

    /// <summary>A right below the caller opens but whose filing type or parent their read does not hold takes the date all the same: both are the stored ones.</summary>
    [Theory]
    [InlineData("_sprk_filingtypeid_value")]
    [InlineData("_sprk_parentrightid_value")]
    [InlineData("sprk_filingdate")]
    public async Task PctCorrection_ARightBelow_WhoseColumnTheCallersReadDoesNotHold_FollowsByWhatIsStored(string column)
    {
        PctWorld();
        Below(Phase(1));
        _caller.MaskedOn.Add(($"sprk_iprights({Phase(1):D})", column));

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"));

        _phaseWrites.Should().ContainSingle().Which.Id.Should().Be(Phase(1));
    }

    /// <summary>What is stored could not be read, or is of another version than the caller's read: the right is left to the follow-up.</summary>
    [Theory]
    [InlineData("fault")]
    [InlineData("another version")]
    public async Task PctCorrection_ARightBelow_WhoseStoredRowIsNotTheOneTheCallerRead_IsNotYet(string what)
    {
        PctWorld();
        Below(Phase(1));
        _beforeTransaction = () =>
        {
            var read = _app.Setup(a => a.RetrieveAsync("sprk_ipright", Phase(1), It.IsAny<string[]>(), It.IsAny<CancellationToken>()));
            if (what == "fault")
                read.ThrowsAsync(new TimeoutException("down"));
            else
                read.ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                    row["versionnumber"] = 41L;
                    return row;
                });
        };

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "NOT_YET"));

        _phaseWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task PctCorrection_MoreRightsTheCallerCannotReadThanOneRequestTakes_AreNotInTheAnswer_AndTakeNoPlaceOfOneTheyCan()
    {
        PctWorld();
        for (var n = 1; n <= IpPctFilingDateCorrection.MaxRightsPerRequest + 2; n++)
        {
            Below(Phase(n));
            _caller.Denied.Add($"sprk_iprights({Phase(n):D})");
        }

        var readable = Phase(IpPctFilingDateCorrection.MaxRightsPerRequest + 3);
        Below(readable);

        Saved(await Correct()).Rights.Should().Equal(Row(readable, "FOLLOWED"));
        _phaseWrites.Select(w => w.Id).Should().Equal(readable);
    }

    [Fact]
    public async Task PctCorrection_TheAnswerIsByteEqual_WithAndWithoutPhaseRightsTheCallerCannotRead()
    {
        PctWorld();
        Below(Phase(2));
        Below(Phase(4), date: "2020-01-01");
        var without = await BytesOf(await Correct());

        // The same again, with rights the caller can't open beside them: one that would follow and one with another date.
        StoredRight["sprk_filingdate"] = "2026-03-14";
        _caller.Rows[$"sprk_iprights({Phase(2):D})"]["sprk_filingdate"] = "2026-03-14";
        _jobs.Stored.Clear();
        foreach (var (unreadable, date) in new[] { (Phase(1), "2026-03-14"), (Phase(3), "2019-01-01") })
        {
            Below(unreadable, date);
            _caller.Denied.Add($"sprk_iprights({unreadable:D})");
        }

        List();
        var with = await BytesOf(await Correct());

        with.Should().Be(without).And.StartWith("200|");
        _caller.Rows[$"sprk_iprights({Phase(1):D})"]["sprk_filingdate"].Should().Be("2026-03-14", "the follow-up copies it, not the request");
        _phaseWrites.Select(w => w.Id).Should().Equal(Phase(2), Phase(2));
    }

    [Fact]
    public async Task PctCorrection_ACrashBeforeTheFirstCopy_LeavesTheDateAndItsRow_ForTheFollowUp()
    {
        PctWorld();
        Below(Phase(1));
        _beforePhaseWrite = _ => throw new InvalidOperationException("gone");

        Saved(await Correct()).Rights.Should().ContainSingle().Which.Outcome.Should().Be("NOT_YET");

        Written().Should().ContainKey("sprk_filingdate");
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));
    }

    /// <summary>The date to copy is as old as the write that stored it: after a write that took too long the follow-up makes the copies.</summary>
    [Theory]
    [InlineData(-1, "FOLLOWED")]
    [InlineData(0, "NOT_YET")]
    public async Task PctCorrection_CopiesWithinTheTimeTheDateMayBeUsed_MeasuredFromBeforeItsWrite(int secondsPast, string outcome)
    {
        PctWorld();
        Below(Phase(1));
        _app.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _clock.Advance(IpInternationalFilingDateRule.MaxParentAge + TimeSpan.FromSeconds(secondsPast));
                return Transaction(requests);
            });

        Saved(await Correct(clock: _clock)).Rights.Should().Equal(Row(Phase(1), outcome));

        _phaseWrites.Should().HaveCount(secondsPast < 0 ? 1 : 0);
    }
}
