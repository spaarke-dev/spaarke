using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right on a phase route through the typed base-date change. It is the one recorded on the right's PCT
/// application; with none recorded, a day before the entry date. A person who can't open the parent changes no filing date, whatever the body
/// says. The parent is read as the caller; of one they opened without a date the application is asked whether one is stored (its mock is strict: any other
/// read of it throws).
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private const string FromPctText = "The filing date comes from the PCT application, which you can't open.";
    private static readonly Guid PctRight = Guid.Parse("0b400000-0000-4000-8000-0000000000c1");
    private static readonly Guid PctFilingType = Guid.Parse("0b400000-0000-4000-8000-0000000000c2");

    private static string PctPath => $"sprk_iprights({PctRight:D})";

    /// <summary>The right on a phase route (its Action runs from the entry date, 2025-01-10), under a PCT application with <paramref name="recorded"/>.</summary>
    private void PhaseWorld(string? recorded = "2023-06-01", string? stored = "2023-06-01", long route = 659490002, bool parent = true)
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_route"] = route;
        Code(NpeCode);
        StoredRight["sprk_filingdate"] = stored;
        StoredRight["sprk_nationalphaseentrydate"] = "2025-01-10";
        StoredRight["_sprk_parentrightid_value"] = parent ? PctRight.ToString("D") : null;
        _caller.Rows[PctPath] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = PctFilingType.ToString("D"),
            ["_sprk_officeid_value"] = null,
            ["sprk_filingdate"] = recorded,
            ["versionnumber"] = 3L,
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({PctFilingType:D})"] = new Dictionary<string, object?> { ["sprk_code"] = "WO-PAT-PCT" };
    }

    private void NothingWritten()
    {
        _writes.Should().BeEmpty();
        _committed.Should().BeEmpty();
    }

    private static string Text(ProblemHttpResult problem) => JsonSerializer.Serialize(problem.ProblemDetails);

    /// <summary>A parent the caller opens and whose filing type is not in their read is one they can't open while one is stored, or while that can't be said; it is a
    /// parent without a filing type, and no PCT application, only when none is stored.</summary>
    [Theory]
    [InlineData("stored")]
    [InlineData("fault")]
    [InlineData("none")]
    public async Task Phase_AParentWithoutAFilingTypeInTheCallersRead_GoesByWhetherOneIsStored(string what)
    {
        PhaseWorld();
        if (what == "none")
            _caller.Rows[PctPath]["_sprk_filingtypeid_value"] = null;
        else
            _caller.MaskedOn.Add((PctPath, "_sprk_filingtypeid_value"));
        if (what == "fault")
            _app.Setup(a => a.RetrieveAsync("sprk_ipright", PctRight, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));

        var result = await Change("""{"sprk_filingdate":"2023-06-02"}""");

        if (what == "none")
        {
            result.Should().BeOfType<NoContent>();
            return;
        }

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.ProblemDetails.Detail.Should().Be(FromPctText);
        Text(problem).Should().NotContain(PctFilingType.ToString("D")).And.NotContain("WO-PAT-PCT");
        NothingWritten();
    }

    [Theory]
    [InlineData(659490002)]
    [InlineData(659490004)]
    public async Task Phase_TheRecordedDate_IsAdmitted_AndAnotherOneOrAClear_IsRefused(long route)
    {
        PhaseWorld(stored: null, route: route);
        (await Change("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<NoContent>();
        Written()["sprk_filingdate"].Should().Be(new DateTime(2023, 6, 1, 0, 0, 0, DateTimeKind.Unspecified));
        Written()[IpKeyChangePerson.Column].Should().Be(new EntityReference("systemuser", ActingUser), "a change of the date names who made it");
        _writes.Clear();

        foreach (var body in new[] { """{"sprk_filingdate":"2023-06-02"}""", """{"sprk_filingdate":null}""", """{"sprk_filingdate":"2025-01-10"}""" })
        {
            var problem = Problem(await Change(body), StatusCodes.Status400BadRequest, "ip_filing_date_not_pct");
            problem.ProblemDetails.Detail.Should().Be("The filing date must be the filing date of the PCT application. Nothing was changed.");
            Text(problem).Should().NotContain("2023-06-01").And.NotContain(PctRight.ToString("D"), "a refusal holds neither the date nor the record");
        }

        NothingWritten();
    }

    [Theory]
    [InlineData("""{"sprk_filingdate":"2025-01-10"}""", "ip_filing_date_is_entry_date")]
    [InlineData("""{"sprk_filingdate":"2025-01-11"}""", "ip_filing_date_after_entry")]
    [InlineData("""{"sprk_filingdate":"2025-02-01","sprk_nationalphaseentrydate":"2025-02-01"}""", "ip_filing_date_is_entry_date")]
    [InlineData("""{"sprk_filingdate":"2025-01-10","sprk_nationalphaseentrydate":"2025-02-01"}""", null)]
    [InlineData("""{"sprk_filingdate":"2023-06-02"}""", null)]
    [InlineData("""{"sprk_filingdate":null}""", null)]
    public async Task Phase_WithNoneRecorded_ADateIsBeforeTheEntryDateAsItWillBe(string body, string? code)
    {
        foreach (var parent in new[] { true, false })
        {
            PhaseWorld(recorded: null, parent: parent);
            _writes.Clear();

            var result = await Change(body);

            if (code is null)
            {
                result.Should().BeOfType<NoContent>();
                Written().Should().ContainKey("sprk_filingdate");
            }
            else
            {
                Problem(result, StatusCodes.Status400BadRequest, code).ProblemDetails.Detail.Should().EndWith("Nothing was changed.").And.NotContain("2025");
                NothingWritten();
            }
        }
    }

    [Fact]
    public async Task Phase_AChangeOfTheEntryDateAlone_IsCheckedAgainstTheStoredFilingDate_UnlessThatIsTheRecordedOne()
    {
        PhaseWorld(recorded: null, stored: "2024-06-01");
        Problem(await Change("""{"sprk_nationalphaseentrydate":"2024-06-01"}"""), StatusCodes.Status400BadRequest, "ip_filing_date_is_entry_date");
        Problem(await Change("""{"sprk_nationalphaseentrydate":"2024-05-31"}"""), StatusCodes.Status400BadRequest, "ip_filing_date_after_entry");
        NothingWritten();
        (await Change("""{"sprk_nationalphaseentrydate":"2024-06-02"}""")).Should().BeOfType<NoContent>();

        // The stored date is not the recorded one: the entry date is checked against what is stored.
        PhaseWorld(recorded: "2023-06-01", stored: "2024-06-01");
        Problem(await Change("""{"sprk_nationalphaseentrydate":"2024-05-31"}"""), StatusCodes.Status400BadRequest, "ip_filing_date_after_entry");

        // It is the recorded one: never compared.
        _writes.Clear();
        PhaseWorld();
        (await Change("""{"sprk_nationalphaseentrydate":"2023-05-31"}""")).Should().BeOfType<NoContent>();
        Written().Should().NotContainKey("sprk_filingdate");
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("missing")]
    public async Task Phase_AParentTheCallerCantOpen_RefusesEveryBodyThatNamesTheFilingDate_WithTheSameAnswer(string how)
    {
        PhaseWorld();
        (how == "denied" ? _caller.Denied : _caller.Missing).Add(PctPath);

        var answers = new List<string>();
        foreach (var body in new[]
                 {
                     """{"sprk_filingdate":"2023-06-01"}""", // the recorded, stored one
                     """{"sprk_filingdate":"2023-06-02"}""",
                     """{"sprk_filingdate":"2025-01-10"}""",
                     """{"sprk_filingdate":null}""",
                     """{"sprk_filingdate":"2023-06-01","sprk_nationalphaseentrydate":"2025-02-01"}""",
                 })
        {
            var problem = Problem(await Change(body), StatusCodes.Status400BadRequest, "ip_filing_date_from_pct");
            problem.ProblemDetails.Detail.Should().Be(FromPctText, "the whole text");
            answers.Add(Text(problem));
        }

        answers.Distinct().Should().ContainSingle("the answer does not depend on the date");
        answers[0].Should().NotContain(PctRight.ToString("D")).And.NotContain("2023");
        NothingWritten();
        _caller.Reads.Count(r => r.StartsWith(PctPath, StringComparison.Ordinal)).Should().Be(5, "the parent is asked as the caller, once for each change");

        // The entry date is the right's own: it changes, checked against the stored filing date only.
        (await Change("""{"sprk_nationalphaseentrydate":"2025-02-01"}""")).Should().BeOfType<NoContent>();
        Problem(await Change("""{"sprk_nationalphaseentrydate":"2023-06-01"}"""), StatusCodes.Status400BadRequest, "ip_filing_date_is_entry_date");
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("route")]
    [InlineData("parent_type")]
    public async Task Phase_AFaultedRead_IsCheckFailed_NeverTheRefusal(string which)
    {
        PhaseWorld();
        _caller.Faulted.Add(which switch
        {
            "parent" => PctPath,
            "route" => $"sprk_ipfilingtype_refs({FilingType:D})",
            _ => $"sprk_ipfilingtype_refs({PctFilingType:D})",
        });

        foreach (var body in new[] { """{"sprk_filingdate":"2023-06-01"}""", """{"sprk_nationalphaseentrydate":"2025-02-01"}""" })
            Problem(await Change(body), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingWritten();
    }

    [Fact]
    public async Task Phase_TheCallersWrite_IsAskedBeforeTheParent()
    {
        PhaseWorld();
        _caller.Denied.Add(PctPath);
        Rights(Spaarke.Dataverse.AccessRights.Read);

        (await Change("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        _caller.Reads.Should().NotContain(r => r.StartsWith(PctPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Phase_TheActionThatRunsFromTheEntryDate_IsUntouchedByTheFilingDate()
    {
        PhaseWorld(stored: null);
        AddAction(IpCreatingTrigger.Created, code: NpeCode);

        (await Change("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<NoContent>();
        ActionUntouched();
        Written().Should().ContainKey("sprk_filingdate");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(659490012L)]
    [InlineData(1L)]
    [InlineData("a route")]
    public async Task ARightWhoseFilingTypeHasNoKnownRoute_IsCheckFailed_AndNothingIsWritten(object? route)
    {
        PhaseWorld();
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_route"] = route;

        foreach (var body in new[] { """{"sprk_filingdate":"2023-06-01"}""", """{"sprk_filingdate":"2024-06-01"}""", """{"sprk_nationalphaseentrydate":"2025-02-01"}""" })
        {
            Problem(await Change(body), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
                .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        }

        NothingWritten();
        _caller.Reads.Should().NotContain(r => r.StartsWith(PctPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARightWithNoFilingType_HasADateOfItsOwn()
    {
        PhaseWorld();
        StoredRight["_sprk_filingtypeid_value"] = null;

        (await Change("""{"sprk_filingdate":"2024-06-01"}""")).Should().BeOfType<NoContent>();
        Written().Should().ContainKey("sprk_filingdate");
    }

    // ── A parent whose filing date is not in the caller's read ────────────────────────────────────────────────────────

    /// <summary>The caller opens the parent, and its filing date is stored but not in their read: the answer of a parent they can't open, for every date.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AParentWithAStoredDateTheCallersReadDoesNotHold_IsTheRefusalOfAParentTheyCantOpen_NeverNoneRecorded(bool part)
    {
        foreach (var hidden in new[] { true, false })
        {
            if (part)
                PartWorld(stored: "2024-02-02");
            else
                PhaseWorld(stored: "2024-02-02");
            _caller.MaskedOn.Clear();
            _caller.Denied.Clear();
            if (hidden)
                _caller.MaskedOn.Add((PctPath, "sprk_filingdate"));
            else
                _caller.Denied.Add(PctPath);

            var answers = new List<string>();
            foreach (var body in new[] { """{"sprk_filingdate":"2023-06-01"}""", """{"sprk_filingdate":"2023-06-02"}""", """{"sprk_filingdate":null}""" })
                answers.Add(Text(Problem(await Change(body), StatusCodes.Status400BadRequest, part ? "ip_filing_date_from_european" : "ip_filing_date_from_pct")));

            answers.Distinct().Should().ContainSingle("the answer does not tell what is stored");
            answers[0].Should().NotContain("2023").And.NotContain("2024").And.NotContain(PctRight.ToString("D"));
            NothingWritten();
            AskedOfTheParentAsTheApplication(hidden ? 3 : 0); // never of a parent the caller could not open
        }
    }

    /// <summary>The caller is asked first; only a parent they opened without a date is asked of the application.</summary>
    [Fact]
    public async Task AParentWithNoDateAnywhere_IsNoneRecorded_AfterTheApplicationWasAskedOnce_AndOneOfAnotherTypeIsNotAsked()
    {
        PhaseWorld(recorded: null, stored: null);
        (await Change("""{"sprk_filingdate":"2024-06-01"}""")).Should().BeOfType<NoContent>();
        AskedOfTheParentAsTheApplication(1);
        _caller.Reads.FindLastIndex(r => r == IpKeyFieldChangeTests.ApplicationRead)
            .Should().BeGreaterThan(_caller.Reads.FindIndex(r => r.StartsWith(PctPath, StringComparison.Ordinal)));

        PhaseWorld(recorded: null, stored: null);
        _caller.Rows[$"sprk_ipfilingtype_refs({PctFilingType:D})"]["sprk_code"] = "US-PAT-UTIL";
        (await Change("""{"sprk_filingdate":"2024-06-01"}""")).Should().BeOfType<NoContent>();
        AskedOfTheParentAsTheApplication(0);
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("no row")]
    [InlineData("not a date")]
    public async Task AParentTheApplicationCannotRead_IsCheckFailed_AndNothingIsWritten(string what)
    {
        PhaseWorld(recorded: what == "not a date" ? "1 June" : "2023-06-01");
        _caller.MaskedOn.Add((PctPath, "sprk_filingdate"));
        if (what != "not a date")
        {
            _app.Setup(a => a.RetrieveAsync("sprk_ipright", PctRight, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(() => what == "fault" ? Task.FromException<Entity>(new TimeoutException("down")) : Task.FromResult<Entity>(null!));
        }

        Problem(await Change("""{"sprk_filingdate":"2023-06-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingWritten();
    }

    /// <summary>The application's reads of the parent since the last look: its filing date and version, and nothing else.</summary>
    private void AskedOfTheParentAsTheApplication(int times)
    {
        var asked = _app.Invocations.Where(i => i.Method.Name == nameof(Spaarke.Dataverse.IGenericEntityService.RetrieveAsync) && Equals(i.Arguments[1], PctRight)).ToList();
        asked.Should().HaveCount(times);
        asked.Should().NotContain(i => !((string[])i.Arguments[2]).SequenceEqual(new[] { "sprk_filingdate", "versionnumber" }));
        _app.Invocations.Clear();
    }

    [Theory]
    [InlineData(659490000L)]
    [InlineData(659490001L)]
    [InlineData(659490011L)]
    public async Task ARightOnAnotherRoute_IsUnchanged_AndItsParentIsNotRead(long? route)
    {
        PhaseWorld();
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_route"] = route;
        _caller.Denied.Add(PctPath);

        (await Change("""{"sprk_filingdate":"2025-01-10"}""")).Should().BeOfType<NoContent>();
        _caller.Reads.Should().NotContain(r => r.StartsWith(PctPath, StringComparison.Ordinal));
    }

    // ── A validation and a unitary patent ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The right is a part of a European patent with <paramref name="recorded"/>.</summary>
    private void PartWorld(string? recorded = "2023-06-01", string? stored = "2023-06-01", long route = 659490006, string parentCode = "EP-PAT-EPCT", bool parent = true)
    {
        PhaseWorld(recorded, stored, route, parent);
        Code(route == 659490005 ? "NONE" : FilingCode);
        _caller.Rows[$"sprk_ipfilingtype_refs({PctFilingType:D})"]["sprk_code"] = parentCode;
    }

    [Theory]
    [InlineData(659490005, "EP-PAT-APP")]
    [InlineData(659490006, "EP-PAT-EPCT")]
    [InlineData(659490006, "EP-PAT-DIV")]
    public async Task Part_TheEuropeanPatentsDate_IsAdmitted_AndAnotherOneOrAClear_IsRefused(long route, string parentCode)
    {
        PartWorld(stored: null, route: route, parentCode: parentCode);
        (await Change("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<NoContent>();
        Written()["sprk_filingdate"].Should().Be(new DateTime(2023, 6, 1, 0, 0, 0, DateTimeKind.Unspecified));
        _writes.Clear();

        foreach (var body in new[] { """{"sprk_filingdate":"2023-06-02"}""", """{"sprk_filingdate":null}""" })
        {
            var problem = Problem(await Change(body), StatusCodes.Status400BadRequest, "ip_filing_date_not_european");
            problem.ProblemDetails.Detail.Should().Be("The filing date must be the filing date of the European patent. Nothing was changed.");
            Text(problem).Should().NotContain("2023-06-01").And.NotContain(PctRight.ToString("D"));
        }

        NothingWritten();
    }

    [Theory]
    [InlineData(null, "EP-PAT-APP", true)]
    [InlineData("2023-06-01", "US-PAT-UTIL", true)] // not a European patent: what parent it may have is the classification's
    [InlineData("2023-06-01", "WO-PAT-PCT", true)]
    [InlineData("2023-06-01", "EP-PAT-APP", false)]
    public async Task Part_WithNoEuropeanDateRecorded_TakesAnyDate_NeverComparedWithAnEntryDate(string? recorded, string parentCode, bool parent)
    {
        foreach (var date in new[] { "2023-06-02", "2025-01-10", "2025-02-01" })
        {
            PartWorld(recorded, parentCode: parentCode, parent: parent);
            _writes.Clear();
            (await Change($$"""{"sprk_filingdate":"{{date}}"}""")).Should().BeOfType<NoContent>();
            Written().Should().ContainKey("sprk_filingdate");
        }
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("missing")]
    public async Task Part_AParentTheCallerCantOpen_RefusesEveryBodyThatNamesTheFilingDate_WithTheSameAnswer(string how)
    {
        PartWorld();
        (how == "denied" ? _caller.Denied : _caller.Missing).Add(PctPath);

        var answers = new List<string>();
        foreach (var body in new[] { """{"sprk_filingdate":"2023-06-01"}""", """{"sprk_filingdate":"2023-06-02"}""", """{"sprk_filingdate":null}""" })
        {
            var problem = Problem(await Change(body), StatusCodes.Status400BadRequest, "ip_filing_date_from_european");
            problem.ProblemDetails.Detail.Should().Be("The filing date comes from the European patent, which you can't open.", "the whole text");
            answers.Add(Text(problem));
        }

        answers.Distinct().Should().ContainSingle("the answer does not depend on the date");
        answers[0].Should().NotContain(PctRight.ToString("D")).And.NotContain("2023");
        NothingWritten();

        // The entry date alone says nothing about the filing date: the parent is not read for it.
        _caller.Reads.Clear();
        (await Change("""{"sprk_nationalphaseentrydate":"2023-06-01"}""")).Should().BeOfType<NoContent>();
        _caller.Reads.Should().NotContain(r => r.StartsWith(PctPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Part_AFaultedReadOfTheParent_IsCheckFailed_AndAParentReadTooLongAgo_IsNotUsed()
    {
        PartWorld(stored: null);
        _caller.Faulted.Add(PctPath);
        Problem(await Change("""{"sprk_filingdate":"2023-06-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Faulted.Clear();

        _caller.OnGet = path =>
        {
            if (path.StartsWith(PctPath, StringComparison.Ordinal))
                _clock.Advance(IpInternationalFilingDateRule.MaxParentAge);
            return null;
        };
        Problem(await Change("""{"sprk_filingdate":"2023-06-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingStored();
    }

    // ── The write's time limit ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The filing date of the right changes, so its change request rides in the transaction.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task Phase_TheChangeIsSentOnlyWithinTheTimeTheParentMayBeUsed_MeasuredFromBeforeItsRead(int secondsPast)
    {
        PhaseWorld(stored: null);
        _caller.OnGet = path =>
        {
            if (path.StartsWith(PctPath, StringComparison.Ordinal))
                _clock.Advance(IpInternationalFilingDateRule.MaxParentAge + TimeSpan.FromSeconds(secondsPast));
            return null;
        };

        var result = await Change("""{"sprk_filingdate":"2023-06-01"}""");

        if (secondsPast < 0)
        {
            result.Should().BeOfType<NoContent>();
            Written().Should().ContainKey("sprk_filingdate");
            return;
        }

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        _jobs.Reads.Should().BeEmpty("it was not sent");
        NothingStored();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Phase_AWriteThatMetItsOwnLimit_CouldNotBeConfirmed_AndIsNotSentAgain(bool transaction)
    {
        PhaseWorld(stored: transaction ? null : "2023-06-01");
        var sent = 0;
        Task NoAnswer(CancellationToken token)
        {
            sent++;
            _clock.Advance(Sprk.Bff.Api.Services.Dataverse.WriteTimeLimit.MaxCommitTime);
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        _app.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> _, CancellationToken token) => NoAnswer(token));
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string _, Dictionary<string, object> _, CancellationToken token) => NoAnswer(token));

        // The recorded date sent as it is stored asks for no change request: the right's update goes on its own.
        Problem(await Change("""{"sprk_filingdate":"2023-06-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().StartWith("The change could not be confirmed.");

        sent.Should().Be(1);
    }

    [Theory]
    [InlineData(659490000L, true)]
    [InlineData(659490002L, false)]
    public async Task ARightOnAnotherRoute_OrWithNoParent_HasNoLimit(long route, bool parent)
    {
        PhaseWorld(recorded: null, stored: null, route: route, parent: parent);
        _caller.OnGet = _ =>
        {
            _clock.Advance(TimeSpan.FromHours(1));
            return null;
        };

        (await Change("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<NoContent>();
    }
}
