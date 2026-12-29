using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right whose parent or filing type changes. On a phase route it is the one recorded on the PCT
/// application, set in the same write; a filing type that enters or leaves the phase routes with none recorded asks the change to name it; a
/// person who can't open the stored parent changes neither. The parents are read as the caller; of one they opened without a date the application is asked
/// whether one is stored (its mock is strict).
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string FromPctText = "The filing date comes from the PCT application, which you can't open.";
    private const string FromParentHasActionText =
        "The right has an Action that runs from the filing date, so a change that brings another filing date can't be saved here. Nothing was changed.";

    private static readonly Guid PhaseType = Guid.Parse("a0260000-0000-4000-8000-0000000000c1");
    private static readonly Guid PctType = Guid.Parse("a0260000-0000-4000-8000-0000000000c2");
    private static readonly Guid PctOne = Guid.Parse("a0260000-0000-4000-8000-0000000000d1");
    private static readonly Guid PctTwo = Guid.Parse("a0260000-0000-4000-8000-0000000000d2");
    private const string FilingActionCode = "ASSET.FILING.RECORDED", EntryActionCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    private static string RightRow(Guid id) => $"sprk_iprights({id:D})";

    private static string TypeRow(Guid id) => $"sprk_ipfilingtype_refs({id:D})";

    /// <summary>Two PCT applications (recorded 2023-06-01 and 2023-07-01), a phase filing type, an ordinary one, and the right on one of the two.</summary>
    private void PhaseWorld(bool onPhase, Guid? parent, string? filingDate, bool active = false, string? entryDate = "2025-01-10")
    {
        _caller.Rows[TypeRow(PhaseType)] = FilingTypeRow("TT-PAT-NP", requiredFacts: null);
        _caller.Rows[TypeRow(PhaseType)]["sprk_parentrule"] = 659490001;
        _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490002;
        _caller.Rows[TypeRow(PhaseType)]["sprk_creatingactioncode"] = EntryActionCode;
        _caller.Rows[TypeRow(FilingType)]["sprk_parentrule"] = 659490001;
        _caller.Rows[TypeRow(FilingType)]["sprk_route"] = 659490000;
        _caller.Rows[TypeRow(FilingType)]["sprk_creatingactioncode"] = FilingActionCode;
        _caller.Rows[TypeRow(PctType)] = FilingTypeRow("WO-PAT-PCT", requiredFacts: null);
        foreach (var (pct, date) in new[] { (PctOne, "2023-06-01"), (PctTwo, "2023-07-01") })
        {
            _caller.Rows[RightRow(pct)] = new Dictionary<string, object?>
            {
                ["_sprk_filingtypeid_value"] = PctType.ToString("D"),
                ["_sprk_officeid_value"] = Office.ToString("D"),
                ["sprk_filingdate"] = date,
                ["versionnumber"] = 3L,
            };
        }

        var lifecycle = active ? 659490001 : 659490000;
        StoredRightRow["_sprk_stageid_value"] = Stage.ToString("D");
        StoredRightRow["sprk_lifecycle"] = lifecycle;
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = lifecycle;
        StoredRightRow["_sprk_filingtypeid_value"] = (onPhase ? PhaseType : FilingType).ToString("D");
        StoredRightRow["_sprk_parentrightid_value"] = parent?.ToString("D");
        StoredRightRow["sprk_filingdate"] = filingDate;
        StoredRightRow["sprk_nationalphaseentrydate"] = entryDate;
        ActionsHeld();
    }

    /// <summary>Rows at the right's creating Action ids, by trigger and stored code (at the filing code's id when that is no known one).</summary>
    private void ActionsHeld(params (IpCreatingTrigger Trigger, string? Code)[] held) =>
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var asked = IpCreatingActionRaiseTests.EventIdsAsked(query).ToList();
                return new EntityCollection([.. held.Select(h => new Entity("sprk_event", IpCreatingActionWriter.ActionIdOf(
                    RightId, h.Trigger, h.Code == EntryActionCode ? EntryActionCode : FilingActionCode)) { ["sprk_eventtypecode"] = h.Code })
                    .Where(row => asked.Contains(row.Id))]);
            });

    private static Dictionary<string, object?> Body(params (string Column, object? Value)[] fields) => fields.ToDictionary(f => f.Column, f => f.Value);

    private static (string, object?) Type(Guid id) => ("sprk_filingtypeid", id.ToString("D"));

    private static (string, object?) Parent(Guid? id) => ("sprk_parentrightid", id?.ToString("D"));

    private static (string, object?) Filed(string? date) => ("sprk_filingdate", date);

    /// <summary>The one write's filing date: its text, <c>"null"</c> for a clear, or <c>"kept"</c> when the write does not name it. A write that names it is the
    /// application's, one that does not is the caller's own.</summary>
    private string WrittenFilingDate()
    {
        if (_transactions.Count > 0)
        {
            var right = WrittenByTheApplication();
            right.Attributes.Should().ContainKey("sprk_filingdate", "a change without another date is the caller's own write");
            return right["sprk_filingdate"] is DateTime day ? day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "null";
        }

        var (_, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        version.Should().Be(Version);
        using var written = JsonDocument.Parse(json);
        written.RootElement.TryGetProperty("sprk_filingdate", out _).Should().BeFalse("the caller writes no filing date here");
        return "kept";
    }

    private ProblemHttpResult Refused(IResult result, string code, int status = StatusCodes.Status400BadRequest)
    {
        var problem = Problem(result, status, code);
        NothingWritten();
        var all = JsonSerializer.Serialize(problem.ProblemDetails);
        foreach (var held in new[] { "2023-", PctOne.ToString("D"), PctTwo.ToString("D") })
            all.Should().NotContain(held, "a refusal holds neither the date nor the record");
        return problem;
    }

    // ── The recorded date is set in the same write ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase_AnotherParent_SetsItsRecordedDate_InTheSameWrite(bool active)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01", active);

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-07-01");
        WrittenByTheApplication()["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", PctTwo));
    }

    [Fact]
    public async Task Phase_AFilingTypeThatEntersAPhaseRoute_SetsTheRecordedDate_WithoutBeingAsked()
    {
        PhaseWorld(onPhase: false, PctOne, "2025-01-10", active: true);

        (await Change(Body(Type(PhaseType)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-06-01");
    }

    [Fact]
    public async Task Phase_TheRecordedDateNamedOrStored_IsKept_AndAnotherOrAClearIsRefused()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        Refused(await Change(Body(Parent(PctTwo), Filed("2023-06-01"))), "ip_filing_date_not_pct")
            .ProblemDetails.Detail.Should().Be("The filing date must be the filing date of the PCT application. Nothing was changed.");
        Refused(await Change(Body(Parent(PctTwo), Filed(null))), "ip_filing_date_not_pct");

        (await Change(Body(Parent(PctTwo), Filed("2023-07-01")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-07-01");

        ForgetWrites();
        PhaseWorld(onPhase: false, PctOne, "2023-06-01");
        (await Change(Body(Type(PhaseType)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept", "it is the recorded one already");
    }

    // ── Into and out of the phase routes with none recorded ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Phase_AFilingTypeThatEntersOrLeaves_WithNoneRecorded_NamesTheFilingDate(bool leaves, bool active)
    {
        PhaseWorld(onPhase: leaves, leaves ? PctOne : null, "2023-06-01", active);
        var next = Type(leaves ? FilingType : PhaseType);

        Refused(await Change(Body(next)), "ip_filing_date_required_with_type")
            .ProblemDetails.Detail.Should().Be("Give the filing date for the new filing type.");

        (await Change(Body(next, Filed("2024-03-01")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2024-03-01");

        ForgetWrites();
        (await Change(Body(next, Filed("2023-06-01")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept", "the person says the stored date is right");

        ForgetWrites();
        var cleared = await Change(Body(next, Filed(null)));
        if (leaves && active)
        {
            Refused(cleared, IpErrorCodes.BaseDateRequired).ProblemDetails.Detail.Should().StartWith("Set the filing date before changing the filing type");
        }
        else
        {
            cleared.Should().BeOfType<NoContent>();
            WrittenFilingDate().Should().Be("null");
        }
    }

    [Theory]
    [InlineData("2025-01-10", "ip_filing_date_is_entry_date")]
    [InlineData("2025-01-11", "ip_filing_date_after_entry")]
    public async Task Phase_TheNamedDate_WithNoneRecorded_IsBeforeTheEntryDate(string named, string code)
    {
        PhaseWorld(onPhase: false, parent: null, "2025-01-10");
        Refused(await Change(Body(Type(PhaseType), Filed(named))), code);

        // The stored date is judged the same way when the change removes the recorded one.
        PhaseWorld(onPhase: true, PctOne, named);
        Refused(await Change(Body(Parent(null))), code);
        (await Change(Body(Parent(null), Filed("2025-01-09")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2025-01-09");
    }

    [Fact]
    public async Task Phase_AMoveWithNoStoredFilingDate_IsNotAskedForOne()
    {
        PhaseWorld(onPhase: true, PctOne, filingDate: null);
        (await Change(Body(Type(FilingType)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept");
    }

    // ── A person who can't open the stored parent ───────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("denied")]
    [InlineData("missing")]
    public async Task Phase_AStoredParentTheCallerCantOpen_RefusesAnotherParentOrType_WithTheSameAnswer_BeforeTheOtherChecks(string how)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        (how == "denied" ? _caller.Denied : _caller.Missing).Add(RightRow(PctOne));

        var answers = new List<string>();
        foreach (var body in new[]
                 {
                     Body(Parent(PctTwo)), Body(Parent(null)), Body(Type(FilingType)),
                     Body(Type(FilingType), Filed("2023-06-01")), Body(Type(FilingType), Filed("2023-06-02")), Body(Type(FilingType), Filed(null)),
                     Body(Type(MissingFilingType)), // another check would refuse this one
                 })
        {
            var problem = Refused(await Change(body), "ip_filing_date_from_pct");
            problem.ProblemDetails.Detail.Should().Be(FromPctText, "the whole text");
            answers.Add(JsonSerializer.Serialize(problem.ProblemDetails));
        }

        answers.Distinct().Should().ContainSingle();

        // A change that gives neither another value runs none of this.
        _caller.Reads.Clear();
        (await Change(Body(("sprk_register", "X"), Parent(PctOne), Type(PhaseType)))).Should().BeOfType<ProblemHttpResult>()
            .Which.ProblemDetails.Extensions["errorCode"].Should().NotBe("ip_filing_date_from_pct", "the classification reads the parent on every change, as before");
    }

    [Fact]
    public async Task Phase_AStoredParentTheCallerCantOpen_OfAnOrdinaryRight_MayBeReplaced_AndKeepsTheClassificationsRefusalOnAPhaseRoute()
    {
        PhaseWorld(onPhase: false, PctOne, "2024-06-01");
        _caller.Denied.Add(RightRow(PctOne));
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", PctOne, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_ipright", PctOne));

        var entering = (await Change(Body(Type(PhaseType), Filed("2023-06-01")))).Should().BeOfType<ProblemHttpResult>().Subject;
        entering.ProblemDetails.Extensions["errorCode"].Should().NotBe("ip_filing_date_from_pct", "the classification reads the parent first");
        _caller.Patches.Should().BeEmpty();

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept");
    }

    [Theory]
    [InlineData("stored_parent")]
    [InlineData("stored_type")]
    [InlineData("parent_type")]
    public async Task Phase_AFaultedRead_IsCheckFailed_NeverTheRefusal(string which)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.Faulted.Add(which switch
        {
            "stored_parent" => RightRow(PctOne),
            "stored_type" => TypeRow(PhaseType),
            _ => TypeRow(PctType),
        });

        Refused(await Change(Body(Type(FilingType), Filed("2023-06-01"))), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
    }

    /// <summary>A named filing type with no known route: what its right's filing date comes from is not known, before and after the change.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData(659490012L, true)]
    [InlineData(659490012L, false)]
    public async Task AFilingTypeWithNoKnownRoute_IsCheckFailed_AndNothingIsWritten(long? route, bool stored)
    {
        PhaseWorld(onPhase: !stored, PctOne, "2023-06-01");
        _caller.Rows[TypeRow(FilingType)]["sprk_route"] = route;

        foreach (var body in new[] { Body(Type(stored ? PhaseType : FilingType)), Body(Type(stored ? PhaseType : FilingType), Filed("2024-01-01")) })
            Refused(await Change(body), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
    }

    // ── A parent whose filing date is not in the caller's read ──────────────────────────────────────────────────────────

    /// <summary>The stored parent or the new one, opened by the caller, holds a filing date that is not in their read: the answer of a parent they can't open.</summary>
    [Theory]
    [InlineData("the stored parent", false)]
    [InlineData("the new parent", false)]
    [InlineData("the new type's parent", false)]
    [InlineData("the stored parent", true)]
    [InlineData("the new parent", true)]
    [InlineData("the new type's parent", true)]
    public async Task AParentWithAStoredDateTheCallersReadDoesNotHold_IsTheRefusalOfAParentTheyCantOpen_NeverNoneRecorded(string which, bool part)
    {
        var entering = which == "the new type's parent";
        PhaseWorld(onPhase: !entering, PctOne, "2024-02-02");
        if (part)
        {
            _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490006;
            _caller.Rows[TypeRow(PctType)]["sprk_code"] = "EP-PAT-APP";
        }

        _caller.MaskedOn.Add((RightRow(which == "the new parent" ? PctTwo : PctOne), "sprk_filingdate"));
        var change = entering ? Type(PhaseType) : Parent(PctTwo);

        var answers = new List<string>();
        foreach (var body in new[] { Body(change), Body(change, Filed("2023-06-01")), Body(change, Filed("2023-07-01")), Body(change, Filed("2022-01-01")) })
        {
            var problem = Refused(await Change(body), part ? "ip_filing_date_from_european" : "ip_filing_date_from_pct");
            problem.ProblemDetails.Detail.Should().Be(part ? "The filing date comes from the European patent, which you can't open." : FromPctText, "the whole text");
            answers.Add(JsonSerializer.Serialize(problem.ProblemDetails));
        }

        answers.Distinct().Should().ContainSingle("the answer does not tell what is stored");
    }

    [Theory]
    [InlineData("the stored parent")]
    [InlineData("the new parent")]
    public async Task AParentTheApplicationCannotRead_IsCheckFailed_AndNothingIsWritten(string which)
    {
        var parent = which == "the stored parent" ? PctOne : PctTwo;
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.MaskedOn.Add((RightRow(parent), "sprk_filingdate"));
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", parent, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        Refused(await Change(Body(Parent(PctTwo))), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
    }

    /// <summary>A right with no filing type may be created under a PCT application or a European patent with a date of its own. The type it gets later decides:
    /// the date is kept when it is the parent's, replaced when the change names none, and another one is refused.</summary>
    [Theory]
    [InlineData(false, "2023-06-01", null, "kept")]
    [InlineData(false, "2024-02-02", null, "2023-06-01")]
    [InlineData(false, null, null, "2023-06-01")]
    [InlineData(false, "2024-02-02", "2024-02-02", "ip_filing_date_not_pct")]
    [InlineData(true, "2023-06-01", null, "kept")]
    [InlineData(true, "2024-02-02", null, "2023-06-01")]
    [InlineData(true, "2024-02-02", "2024-02-02", "ip_filing_date_not_european")]
    public async Task ARightWithNoFilingType_ThatGetsOneThatTakesTheParentsDate_IsComparedOrGetsIt(bool part, string? stored, string? named, string expected)
    {
        PhaseWorld(onPhase: false, PctOne, stored);
        StoredRightRow["_sprk_filingtypeid_value"] = null;
        if (part)
        {
            _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490006;
            _caller.Rows[TypeRow(PctType)]["sprk_code"] = "EP-PAT-APP";
        }

        var result = await Change(named is null ? Body(Type(PhaseType)) : Body(Type(PhaseType), Filed(named)));

        if (expected.StartsWith("ip_", StringComparison.Ordinal))
        {
            Refused(result, expected);
            return;
        }

        result.Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be(expected);
    }

    // ── The body ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheFilingDate_IsTakenOnlyBesideAFilingTypeOrParentChange()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");

        foreach (var body in new[]
                 {
                     Body(Filed("2023-06-01")),
                     Body(Filed("2023-06-01"), ("sprk_register", "X")),
                     Body(Type(FilingType), Filed("01/06/2023")),
                     Body(Type(FilingType), Filed("1752-12-31")),
                     Body(Type(FilingType), Filed("2023-06-01"), ("SPRK_FILINGDATE", null)),
                     Body(Type(FilingType), ("sprk_nationalphaseentrydate", "2025-01-10")),
                 })
        {
            Problem(await Change(body), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        }

        _caller.Reads.Should().BeEmpty("decided on the shape");

        // Beside the type or parent the right already holds: nothing it goes with changes.
        Problem(await Change(Body(Type(PhaseType), Parent(PctOne), Filed("2023-06-02"))), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AnotherParentOfAnActiveOrdinaryRight_MayNameTheFilingDate_ButNotClearIt()
    {
        PhaseWorld(onPhase: false, PctOne, "2024-06-01", active: true);

        Refused(await Change(Body(Parent(PctTwo), Filed(null))), IpErrorCodes.BaseDateRequired)
            .ProblemDetails.Detail.Should().Be("The filing date is required while the right is in an active stage, so it cannot be cleared. Nothing was changed.");
        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept", "an ordinary right's filing date is its own");
        ForgetWrites();
        (await Change(Body(Parent(PctTwo), Filed("2024-06-02")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2024-06-02");
    }

    // ── The creating Action ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IpCreatingTrigger.Created, FilingActionCode, true)]
    [InlineData(IpCreatingTrigger.Confirmed, FilingActionCode, true)]
    [InlineData(IpCreatingTrigger.Confirmed, "SOMETHING.ELSE", true)]
    [InlineData(IpCreatingTrigger.Created, null, true)]
    [InlineData(IpCreatingTrigger.Created, EntryActionCode, false)]
    internal async Task AnActionThatRunsFromTheFilingDate_RefusesAnotherOneHere(IpCreatingTrigger trigger, string? code, bool refused)
    {
        PhaseWorld(onPhase: false, PctOne, "2024-06-01", active: true);
        ActionsHeld((trigger, code));

        var result = await Change(Body(Parent(PctTwo), Filed("2024-06-02")));

        if (refused)
        {
            Refused(result, "ip_filing_date_has_action").ProblemDetails.Detail.Should().Be(
                "The right has an Action that runs from the filing date. Change the filing date on its own, in a separate change. Nothing was changed.");
            // With the filing date changed first, on its own route, the parent follows.
            StoredRightRow["sprk_filingdate"] = "2024-06-02";
            (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
            WrittenFilingDate().Should().Be("kept");
        }
        else
        {
            result.Should().BeOfType<NoContent>();
            WrittenFilingDate().Should().Be("2024-06-02");
        }
    }

    [Theory]
    [InlineData(FilingActionCode, false)] // left behind: its date is its own
    [InlineData(EntryActionCode, false)]
    [InlineData("SOMETHING.ELSE", true)]
    [InlineData(null, true)]
    public async Task ATypeOfAnotherCreatingCode_MayMoveTheFilingDate_UnlessTheActionsOwnCodeSaysNothing(string? code, bool refused)
    {
        PhaseWorld(onPhase: false, PctOne, "2025-01-10", active: true);
        ActionsHeld((IpCreatingTrigger.Created, code));

        var result = await Change(Body(Type(PhaseType)));

        if (refused)
        {
            Refused(result, "ip_filing_date_has_action");
            return;
        }

        result.Should().NotBeOfType<ProblemHttpResult>();
        WrittenFilingDate().Should().Be("2023-06-01");
    }

    [Fact]
    public async Task TheActionsRead_ThatFaults_IsCheckFailed()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        Refused(await Change(Body(Parent(PctTwo))), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
    }

    // ── A validation and a unitary patent ─────────────────────────────────────────────────────────────────────────────

    /// <summary><see cref="PhaseWorld"/> with the phase type as a validation (its Action runs from the filing date) and the two parents as European patents.</summary>
    private void PartWorld(bool isPart, Guid? parent, string? filingDate, bool active = false, long route = 659490006)
    {
        PhaseWorld(isPart, parent, filingDate, active);
        _caller.Rows[TypeRow(PhaseType)]["sprk_code"] = "TT-PAT-VAL";
        _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = route;
        _caller.Rows[TypeRow(PhaseType)]["sprk_creatingactioncode"] = FilingActionCode;
        _caller.Rows[TypeRow(PctType)]["sprk_code"] = "EP-PAT-APP";
    }

    [Theory]
    [InlineData(659490005)]
    [InlineData(659490006)]
    public async Task Part_AnotherParentOrType_SetsTheEuropeanPatentsDate_InTheSameWrite_AndAnotherOneIsRefused(long route)
    {
        PartWorld(isPart: true, PctOne, "2023-06-01", route: route);
        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-07-01");

        ForgetWrites();
        PartWorld(isPart: false, PctOne, "2025-01-10", route: route);
        (await Change(Body(Type(PhaseType)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-06-01");

        ForgetWrites();
        PartWorld(isPart: true, PctOne, "2023-06-01", route: route);
        foreach (var named in new[] { "2023-06-01", null })
        {
            Refused(await Change(Body(Parent(PctTwo), Filed(named))), "ip_filing_date_not_european")
                .ProblemDetails.Detail.Should().Be("The filing date must be the filing date of the European patent. Nothing was changed.");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Part_AFilingTypeThatEntersOrLeaves_WithNoneRecorded_NamesTheFilingDate_NeverComparedWithAnEntryDate(bool leaves)
    {
        PartWorld(isPart: leaves, leaves ? PctOne : null, "2023-06-01");
        var next = Type(leaves ? FilingType : PhaseType);

        Refused(await Change(Body(next)), "ip_filing_date_required_with_type");
        (await Change(Body(next, Filed("2025-02-01")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2025-02-01");
    }

    /// <summary>From a phase route to a validation: the date comes from another kind of parent, so it is asked for as on a move into or out of the routes.</summary>
    [Fact]
    public async Task Part_AFilingTypeThatWasOnAPhaseRoute_NamesTheFilingDate_WhenNoEuropeanDateIsRecorded()
    {
        PartWorld(isPart: true, parent: null, "2023-06-01");
        _caller.Rows[TypeRow(FilingType)]["sprk_route"] = 659490002;

        Refused(await Change(Body(Type(FilingType))), "ip_filing_date_required_with_type");
        (await Change(Body(Type(FilingType), Filed("2023-06-01")))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept");
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("missing")]
    public async Task Part_AStoredParentTheCallerCantOpen_RefusesAnotherParentOrType_WithTheSameAnswer(string how)
    {
        PartWorld(isPart: true, PctOne, "2023-06-01");
        (how == "denied" ? _caller.Denied : _caller.Missing).Add(RightRow(PctOne));

        var answers = new List<string>();
        foreach (var body in new[] { Body(Parent(PctTwo)), Body(Parent(null)), Body(Type(FilingType)), Body(Type(FilingType), Filed("2023-06-02")), Body(Type(MissingFilingType)) })
        {
            var problem = Refused(await Change(body), "ip_filing_date_from_european");
            problem.ProblemDetails.Detail.Should().Be("The filing date comes from the European patent, which you can't open.", "the whole text");
            answers.Add(JsonSerializer.Serialize(problem.ProblemDetails));
        }

        answers.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Part_WithAnActionThatRunsFromTheFilingDate_AnotherParentWithAnotherDate_IsRefusedHere()
    {
        PartWorld(isPart: true, PctOne, "2023-06-01", active: true);
        ActionsHeld((IpCreatingTrigger.Created, FilingActionCode));
        Refused(await Change(Body(Parent(PctTwo))), "ip_filing_date_has_action").ProblemDetails.Detail.Should().Be(FromParentHasActionText);

        _caller.Rows[RightRow(PctTwo)]["sprk_filingdate"] = "2023-06-01";
        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("kept", "the two European patents have the same date");
    }

    /// <summary>Which text a filing type change gets is decided by where the date comes from before the change, not after it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Part_WithAnActionThatRunsFromTheFilingDate_AFilingTypeThatEntersOrLeaves_GetsTheTextOfTheTypeBefore(bool leaves)
    {
        PartWorld(isPart: leaves, PctOne, leaves ? "2023-06-01" : "2024-02-01", active: true);
        ActionsHeld((IpCreatingTrigger.Created, FilingActionCode));

        var result = await Change(leaves ? Body(Type(FilingType), Filed("2024-02-01")) : Body(Type(PhaseType)));

        Refused(result, "ip_filing_date_has_action").ProblemDetails.Detail.Should().Be(leaves
            ? FromParentHasActionText
            : "The right has an Action that runs from the filing date. Change the filing date on its own, in a separate change. Nothing was changed.");
    }

    // ── The write's time limit ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>From before the first parent is read to the write, for every change of the parent or the filing type.</summary>
    [Theory]
    [InlineData("parent", -1)]
    [InlineData("parent", 0)]
    [InlineData("type", -1)]
    [InlineData("type", 0)]
    [InlineData("another route", 0)]
    public async Task Phase_TheChangeIsSentOnlyWithinTheTimeTheParentsMayBeUsed(string change, int secondsPast)
    {
        PhaseWorld(onPhase: change != "type", PctOne, change == "type" ? "2024-06-01" : "2023-06-01");
        var first = true;
        _caller.OnGet = path =>
        {
            if (first && path.StartsWith($"sprk_ipfilingtype_refs({(change == "type" ? FilingType : PhaseType):D})?$select=sprk_route", StringComparison.Ordinal))
            {
                first = false;
                _clock.Advance(IpInternationalFilingDateRule.MaxParentAge / 2);
            }

            return null;
        };
        var rest = (IpInternationalFilingDateRule.MaxParentAge / 2) + TimeSpan.FromSeconds(secondsPast);
        if (change == "another route")
        {
            _jobs.BeforeCreate = _ => _clock.Advance(rest);
        }
        else
        {
            var before = _caller.OnGet;
            _caller.OnGet = path =>
            {
                if (path.Contains(")/Attributes?", StringComparison.Ordinal)) // the last question before the application's write
                    _clock.Advance(rest);
                return before(path);
            };
        }

        var result = await Change(change switch
        {
            "parent" => Body(Parent(PctTwo)),
            "type" => Body(Type(PhaseType)),
            _ => Body(Type(FilingType), Filed("2023-06-01")),
        });

        first.Should().BeFalse();
        if (secondsPast < 0)
        {
            result.Should().BeOfType<NoContent>();
            (_caller.Patches.Count + _transactions.Count).Should().Be(1);
            return;
        }

        Refused(result, IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        _jobs.Stored.Should().HaveCount(change == "another route" ? 1 : 0, "the row of the caller's own write is stored before it; the follow-up closes it by its own rule");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Phase_AWriteThatMetItsOwnLimit_IsNotConfirmed_AndIsNotSentAgain(bool raises)
    {
        PhaseWorld(onPhase: !raises, PctOne, "2023-06-01", active: raises);
        var sent = 0;
        _caller.OnSend = token =>
        {
            sent++;
            _clock.Advance(Sprk.Bff.Api.Services.Dataverse.WriteTimeLimit.MaxCommitTime);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        };

        var result = await Change(raises ? Body(Type(PhaseType)) : Body(Parent(PctTwo)));

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.ProblemDetails.Detail.Should().StartWith("The change could not be confirmed.");
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.SaveNotConfirmed);
        sent.Should().Be(1);
    }

    [Fact]
    public async Task Phase_AChangeOfAnotherField_HasNoLimit()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.OnGet = _ =>
        {
            _clock.Advance(TimeSpan.FromHours(1));
            return null;
        };
        var sentWith = new CancellationToken(true);
        _caller.OnSend = token =>
        {
            sentWith = token;
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        };

        (await Change(new { sprk_applicationnumber = "EP 23 123 456.7" })).Should().BeOfType<NoContent>();

        sentWith.CanBeCanceled.Should().BeFalse();
    }
}
