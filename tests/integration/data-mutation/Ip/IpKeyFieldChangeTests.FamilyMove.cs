using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: another family of a right is the application's write, in one transaction with its change request and inside the ONE reparent, the way of another
/// parent. First over a reparent double, then over the real resolver and the real step after a re-file, on one in-memory Dataverse.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string FirstFilingText =
        "This IP right is the first filing right of the family it is in, so nothing was changed. Another first filing right has to be chosen for that family first. Ask your administrator.";

    private static readonly Guid ThirdFamily = Guid.Parse("a0210000-0000-4000-8000-0000000000da");

    private static Dictionary<string, object?> ToFamily(Guid? id = null) => Body(("sprk_familyid", (id ?? OtherFamily).ToString("D")));

    /// <summary>Nothing was written or requested, and the step after a move did not run.</summary>
    private void NothingMoved()
    {
        NothingSaved();
        EventRestamps().Should().BeEmpty();
        AfterRefileIds().Should().NotContain(RightId);
    }

    // ── One write of the application ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FamilyMove_IsOneTransaction_WithTheStamp_ThePerson_AndARequestThatNamesNoFamily()
    {
        (await Move(ToFamily(), AnyParentMove())).Should().BeOfType<NoContent>();

        var written = WrittenByTheApplication();
        written.Attributes.Keys.Should().BeEquivalentTo(["sprk_familyid", "sprk_regardingipfamily", .. IpIdentity.DerivedColumns, IpKeyChangePerson.Column]);
        foreach (var column in new[] { "sprk_familyid", "sprk_regardingipfamily" })
            written[column].Should().Be(new EntityReference("sprk_ipfamily", OtherFamily));
        _parentMoves.Should().ContainSingle().Which.AttachColumns.Should().BeEquivalentTo(IpIdentity.DerivedColumns);
        _transactions.Single().Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(UpdateRequest), typeof(CreateRequest));
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.Family], Caller));
        ((string)_jobs.Stored.Values.Single()["sprk_payload"]).Should().NotContain(Family.ToString("D")).And.NotContain(OtherFamily.ToString("D"));
        AfterRefileIds().Should().Contain(RightId);
        _restampedBeforeTheStep.Should().Equal([OtherFamily], "the rows filed under the right are re-stamped before the step after a re-file");
    }

    /// <summary>The columns this route decides may be field-secured; no other may. The change asks about the ones it doesn't decide only.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("sprk_identitynumbernorm")]
    public async Task FamilyMove_WithItsColumnsSecured_IsSaved_AndWithAnotherOneIsDenied(string? another)
    {
        _caller.Secured.UnionWith(["sprk_familyid", "sprk_regardingipfamily", "sprk_filingtypeid", "sprk_parentrightid", "sprk_filingdate", IpKeyChangePerson.Column]);
        if (another is not null)
            _caller.Secured.Add(another);

        var result = await Move(ToFamily(), AnyParentMove());

        if (another is not null)
        {
            Denied(result);
            NothingMoved();
            return;
        }

        result.Should().BeOfType<NoContent>();
        WrittenByTheApplication();
        ScriptedCaller.ColumnsAsked(_caller.Reads.Should().ContainSingle(r => r.Contains(")/Attributes?", StringComparison.Ordinal)).Subject)
            .Should().BeEquivalentTo(IpIdentity.DerivedColumns);
    }

    /// <summary>A closed right moves as an open one does.</summary>
    [Fact]
    public async Task FamilyMove_OfAClosedRight_IsSaved_AndKeepsItsStatus()
    {
        StoredNonRoutineClose();

        (await Move(ToFamily(), AnyParentMove())).Should().BeOfType<NoContent>();

        WrittenByTheApplication().Attributes.Keys.Should().NotContain(["sprk_stageid", "sprk_lifecycle", "sprk_closedreasonid", "sprk_parentrightid"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task FamilyMove_WhoseRequestCannotBeMade_IsNotMade(int teams)
    {
        _jobs.Teams.Clear();
        _jobs.Teams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.ChangeNotAvailable);

        _parentMoves.Should().BeEmpty();
        NothingMoved();
    }

    // ── What the person needs for it ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The one refusal: its bytes are the ones of a parent change that is refused.</summary>
    private async Task<string> TheOneDenial()
    {
        var (parent, type) = (StoredRightRow.GetValueOrDefault("_sprk_parentrightid_value"), StoredRightRow["_sprk_filingtypeid_value"]);
        PhaseWorld(onPhase: false, parent: null, filingDate: "2024-06-01");
        _caller.NoAppendTo.Add(PctOne);
        var result = await Move(Body(Parent(PctOne)), AnyParentMove());
        Denied(result);
        _caller.NoAppendTo.Clear();
        _caller.Reads.Clear();
        (StoredRightRow["_sprk_parentrightid_value"], StoredRightRow["_sprk_filingtypeid_value"]) = (parent, type);
        return JsonSerializer.Serialize(((ProblemHttpResult)result).ProblemDetails);
    }

    /// <summary>Every right the move needs is asked as the person in one step, of an ordinary and of a secure family alike, and each one that is missing has the same
    /// answer. The family is a first filing's too: that is told to nobody who may not make the move.</summary>
    [Theory]
    [InlineData("read on the right", false)]
    [InlineData("write on the right", false)]
    [InlineData("append on the right", false)]
    [InlineData("the earlier family can't be opened", false)]
    [InlineData("the earlier family can't be opened", true)]
    [InlineData("the earlier family isn't there", false)]
    [InlineData("the earlier family isn't there", true)]
    [InlineData("the new family can't be opened", false)]
    [InlineData("the new family can't be opened", true)]
    [InlineData("the new family isn't there", false)]
    [InlineData("append to the new family", false)]
    [InlineData("append to the new family", true)]
    public async Task FamilyMove_WithoutARightItNeeds_HasOneAnswer_SecureOrNot_AndNothingIsWritten(string lacks, bool secure)
    {
        var expected = await TheOneDenial();
        _firstFiling = new EntityReference("sprk_ipright", RightId);
        var target = secure ? OrdinaryFamily : SecureFamily;
        var move = RealMove(PctOne, secureParents: [], secureFamily: secure);
        MayLeaveSecure(true);
        var permitted = _caller.OnGet;
        var asked = 0;
        switch (lacks)
        {
            case "the earlier family can't be opened": _caller.Denied.Add(FamilyRow(Family)); break;
            case "the earlier family isn't there": _caller.Missing.Add(FamilyRow(Family)); break;
            case "the new family can't be opened": _caller.Denied.Add(FamilyRow(target)); break;
            case "the new family isn't there": _caller.Missing.Add(FamilyRow(target)); break;
            case "append to the new family":
                _caller.OnGet = path => AsksRightsOn(path, target) ? Rights("ReadAccess, WriteAccess, AppendAccess") : permitted!(path);
                break;
            default:
                var held = new[] { "ReadAccess", "WriteAccess", "AppendAccess", "AppendToAccess" }.Where(r => !lacks.StartsWith(r[..^6], StringComparison.OrdinalIgnoreCase));
                // The first question is the earlier one of every key-field change.
                _caller.OnGet = path => AsksRightsOn(path, RightId) && ++asked == 2 ? Rights(string.Join(", ", held)) : permitted!(path);
                break;
        }

        var result = await Move(ToFamily(target), move);

        Denied(result);
        JsonSerializer.Serialize(((ProblemHttpResult)result).ProblemDetails).Should().Be(expected);
        _firstFilingReads.Should().Be(0);
        (FamilyNow(), StampNow()).Should().Be((Family, (Guid?)null));
        _rows.OwnerWrites.Should().NotContain(w => w.Id == RightId);
        NothingMoved();

        static DataverseUserResponse Rights(string held) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = held }));
    }

    /// <summary>A question without an answer is not a missing right: 503, the same for each, and nothing is written.</summary>
    [Theory]
    [InlineData("the right", 503)]
    [InlineData("the earlier family", 503)]
    [InlineData("the earlier family", 0)]
    [InlineData("the earlier family", -1)]
    [InlineData("the new family", 429)]
    [InlineData("append to the new family", 503)]
    [InlineData("append to the new family", -1)]
    [InlineData("the columns", 500)]
    public async Task FamilyMove_AQuestionWithoutAnAnswer_Is503_AndNothingIsWritten(string which, int status)
    {
        var (asked, scripted) = (0, false);
        _caller.OnGet = path =>
        {
            if (!(which switch
            {
                "the right" => AsksRightsOn(path, RightId) && ++asked == 2,
                "the earlier family" => path == $"{FamilyRow(Family)}?$select=sprk_ipfamilyid",
                "the new family" => path == $"{FamilyRow(OtherFamily)}?$select=sprk_ipfamilyid",
                "append to the new family" => AsksRightsOn(path, OtherFamily),
                _ => path.Contains(")/Attributes?", StringComparison.Ordinal),
            }))
                return null;
            scripted = true;
            return status == -1 ? throw new TimeoutException("down") : DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted.");
        };

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode)
            .ProblemDetails.Detail.Should().Be("Dataverse could not be reached, so nothing was changed. Try again in a few minutes.");

        scripted.Should().BeTrue();
        _parentMoves.Should().BeEmpty();
        NothingMoved();
    }

    // ── The first filing right of the family ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FamilyMove_OfTheFirstFilingRightOfItsFamily_IsRefused_WithItsOwnText_AndNothingIsWritten()
    {
        _firstFiling = new EntityReference("sprk_ipright", RightId);

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status409Conflict, "ip_first_filing_of_family").ProblemDetails.Detail.Should().Be(FirstFilingText);

        _parentMoves.Should().BeEmpty();
        NothingMoved();
        _moveLog.Messages.Should().ContainSingle(m => m.Contains("ip_first_filing_of_family", StringComparison.Ordinal)).Which.Should().Contain(RightId.ToString("D"))
            .And.NotContain(Family.ToString("D"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FamilyMove_OfAFamilyWhoseFirstFilingIsAnotherRightOrNone_IsSaved(bool another)
    {
        _firstFiling = another ? new EntityReference("sprk_ipright", PctOne) : null;

        (await Move(ToFamily(), AnyParentMove())).Should().BeOfType<NoContent>();

        _firstFilingReads.Should().Be(1);
        WrittenByTheApplication();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FamilyMove_WhoseFamilyIsNotReadByTheApplication_IsCheckFailed_AndNothingIsWritten(bool fault)
    {
        (_familyReadFault, _familyIsRead) = (fault ? new TimeoutException("down") : null, false);

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");

        _parentMoves.Should().BeEmpty();
        NothingMoved();
    }

    /// <summary>The transaction holds the family the right leaves: one update of it, on the version of the same read as its first filing right, that writes this back as
    /// read. It writes nothing else on it, and nothing on the new family.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FamilyMove_HoldsTheFamilyItLeaves_ToTheVersionReadWithItsFirstFilingRight(bool another)
    {
        _firstFiling = another ? new EntityReference("sprk_ipright", PctOne) : null;

        (await Move(ToFamily(), AnyParentMove())).Should().BeOfType<NoContent>();

        _firstFilingReads.Should().Be(1, "the version is the one of the read that shows the first filing right");
        var held = _transactions.Should().ContainSingle().Subject.OfType<UpdateRequest>().Should().ContainSingle(u => u.Target.LogicalName == "sprk_ipfamily").Subject;
        held.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        (held.Target.Id, held.Target.RowVersion).Should().Be((Family, "81"));
        held.Target.Attributes.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object?>("sprk_firstfilingrightid", _firstFiling));
    }

    /// <summary>The family the right leaves changed after it was read: its first filing right was chosen, or another right left it. The move is a conflict, and nothing is
    /// half done.</summary>
    [Theory]
    [InlineData("the right was chosen")]
    [InlineData("the family changed")]
    public async Task FamilyMove_WhoseEarlierFamilyChangedSinceItWasRead_IsAConflict_AndNothingIsWritten(string what)
    {
        var move = AnyParentMove(before: () =>
        {
            _familyVersion++;
            if (what == "the right was chosen")
                _firstFiling = new EntityReference("sprk_ipright", RightId);
            return Task.CompletedTask;
        });

        Problem(await Move(ToFamily(), move), StatusCodes.Status409Conflict, "ip_change_conflict").ProblemDetails.Detail.Should().Contain("othing was changed");

        _jobs.Reads.Should().ContainSingle("the change request says that nothing was stored");
        _firstFilingReads.Should().Be(1);
        NothingMoved();
    }

    [Fact]
    public async Task FamilyMove_WhoseEarlierFamilyShowsNoVersion_IsCheckFailed_AndNothingIsWritten()
    {
        _familyVersion = null;

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _parentMoves.Should().BeEmpty();
        NothingMoved();
    }

    /// <summary>Two rights leave one family at the same moment, both checked on the same version of it: one is moved, the other is a conflict of which nothing is stored. The
    /// outcome of neither is unknown.</summary>
    [Fact]
    public async Task FamilyMove_TwoOutOfOneFamilyAtTheSameMoment_OneIsSaved_AndTheOtherIsAConflict()
    {
        var otherRight = Guid.Parse("a0210000-0000-4000-8000-0000000000db");
        _caller.Rows[$"sprk_iprights({otherRight:D})"] = new Dictionary<string, object?>(StoredRightRow);
        IResult? other = null;
        var move = AnyParentMove(before: async () => other = await IpKeyFieldChange.ApplyAsync("sprk_ipright", otherRight, JsonSerializer.SerializeToElement(ToFamily()), _caller,
            _appOnly.Object, IpJobRows.Configuration, _moveLog, "trace-other", CancellationToken.None, FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam)).Move, clock: _clock));

        var result = await Move(ToFamily(), move);

        other.Should().BeOfType<NoContent>();
        Problem(result, StatusCodes.Status409Conflict, "ip_change_conflict").ProblemDetails.Detail.Should().Be(
            "The record changed while this change was being checked, so nothing was changed. Reload it and try again.");
        _firstFilingReads.Should().Be(2);
        _transactions.Should().ContainSingle().Which.OfType<UpdateRequest>().Select(u => u.Target.Id).Should().Equal(otherRight, Family);
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(otherRight, [IpFactsChangeKind.Family], Caller));
        AfterRefileIds().Should().Contain(otherRight).And.NotContain(RightId);
        EventRestamps().Should().BeEmpty("the rows filed under the right that stayed are not re-stamped");
    }

    /// <summary>A conflict on the family the right leaves whose transaction was stored by an earlier send of the same one is a saved move.</summary>
    [Fact]
    public async Task FamilyMove_AConflictOnTheEarlierFamily_WithItsChangeRequestThere_IsSaved()
    {
        _afterCommit = () => new DataverseTransactionException("Scripted.", 1, false, IpJobRows.Fault(unchecked((int)0x80060882)));

        (await Move(ToFamily(), AnyParentMove())).Should().BeOfType<NoContent>();

        WrittenByTheApplication();
        _jobs.Reads.Should().ContainSingle();
    }

    /// <summary>The same conflict whose change request is not there, or can't be read.</summary>
    [Theory]
    [InlineData(true, StatusCodes.Status409Conflict, "ip_change_conflict")]
    [InlineData(false, StatusCodes.Status503ServiceUnavailable, "ip_save_not_confirmed")]
    public async Task FamilyMove_AConflictOnTheEarlierFamily_WithoutItsChangeRequest_IsAnsweredByWhatIsKnown(bool read, int status, string code)
    {
        _caller.OnPatch = () => throw new DataverseTransactionException("Scripted.", 1, false, IpJobRows.Fault(unchecked((int)0x80060882)));
        if (!read)
            _jobs.ReadAnswer = () => Task.FromException<Entity>(new TimeoutException("down"));

        Problem(await Move(ToFamily(), AnyParentMove()), status, code);

        _transactions.Should().BeEmpty();
        AfterRefileIds().Should().BeEmpty();
    }

    // ── The write itself ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FamilyMove_OfARightWhoseFamilyThePersonsReadDoesNotShow_IsCheckFailed_AndNothingIsWritten()
    {
        _caller.Masked.Add("_sprk_familyid_value");

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("The record could not be checked, so nothing was changed. Ask your administrator to check the record.");

        NothingMoved();
    }

    [Theory]
    [InlineData("the right changed", StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)]
    [InlineData("the number is taken", StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate)]
    [InlineData("refused", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("too late", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    public async Task FamilyMove_WhoseWriteIsRefused_HasTheAnswerOfItsOutcome_AndNothingFollows(string what, int status, string code)
    {
        _caller.OnPatch = what switch
        {
            "the right changed" => () => StoredRightRow["versionnumber"] = Version + 1,
            "the number is taken" => () => throw new DataverseTransactionException("scripted", 0, false,
                new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060892) }, "scripted")),
            "refused" => () => throw new DataverseTransactionException("scripted", 0, false, null),
            _ => null,
        };
        var move = AnyParentMove(before: () =>
        {
            if (what == "too late")
                _clock.Advance(IpInternationalFilingDateRule.MaxParentAge);
            return Task.CompletedTask;
        });

        Problem(await Move(ToFamily(), move), status, code).ProblemDetails.Detail.Should().ContainEquivalentOf("nothing was changed.");

        _parentMoves.Should().ContainSingle();
        NothingMoved();
    }

    /// <summary>A write without an answer may be saved or not, and the answer is the same. The rows filed under the right follow the family the right has: they are re-stamped
    /// where it was saved, and keep theirs where it was not. The step after a re-file does not run.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FamilyMove_WithoutAnAnswerToItsWrite_SaysThatItMayBeSaved_AndReStampsByTheRightAsItIs(bool saved)
    {
        if (!saved)
            _stamps.Row("sprk_ipright", RightId, [("sprk_familyid", "sprk_ipfamily", Family), ("sprk_regardingipfamily", "sprk_ipfamily", Family)]);
        _caller.PatchAnswer = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        Problem(await Move(ToFamily(), AnyParentMove()), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(OutcomeUnknown);

        _stamps.Lookup("sprk_event", EventUnderTheRight, "sprk_regardingipfamily").Should().Be(saved ? OtherFamily : Family);
        AfterRefileIds().Should().BeEmpty();
    }

    // ── The owner was not settled ──────────────────────────────────────────────────────────────────────────────────

    private Task<IResult> FamilyMoveLeaving(Guid? familyNow, Action? meanwhile = null) => Move(ToFamily(), AnyParentMove(after: () =>
    {
        StoredRightRow["_sprk_familyid_value"] = familyNow?.ToString("D");
        StoredRightRow["versionnumber"] = Version + 2;
        meanwhile?.Invoke();
        throw new RecordOwnerUnsettledException("sprk_ipright", RightId, "Test: the owner kept changing.");
    }));

    [Theory]
    [InlineData("kept", true)]
    [InlineData("a third family", true)]
    [InlineData("put back", false)]
    public async Task FamilyMove_WhoseOwnerIsNotSettled_RecordsASecondRequest_AndRunsTheStepUnlessTheRightIsBack(string what, bool runs)
    {
        Unsettled(await FamilyMoveLeaving(what switch { "kept" => OtherFamily, "a third family" => ThirdFamily, _ => Family }));

        _transactions.Should().ContainSingle("nothing is written again");
        Requests().Should().HaveCount(2).And.AllSatisfy(r => r.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.Family], Caller)));
        AfterRefileIds().Contains(RightId).Should().Be(runs);
    }

    [Fact]
    public async Task FamilyMove_WhoseSecondRequestIsNotRecorded_NamesTheAdministrator_AndLogsAnError()
    {
        _jobs.CreateFault = new TimeoutException("down");

        Unsettled(await FamilyMoveLeaving(OtherFamily), "Please ask your administrator to check this IP right.");

        _moveLog.Entries.Should().ContainSingle(e => e.Message.Contains("ip_key_change.second_request_not_recorded", StringComparison.Ordinal)).Which.Level.Should().Be(LogLevel.Error);
        _moveLog.Messages.Should().NotContain(m => m.Contains(Family.ToString("D")) || m.Contains(OtherFamily.ToString("D")), "a log names the right and the codes");
    }

    [Theory]
    [InlineData("put back", "the right", true)]
    [InlineData("a third family", "the right", true)]
    [InlineData("not read", "the right", true)]
    [InlineData("put back", "a fault", true)]
    [InlineData("put back", "another right", false)]
    [InlineData("put back", "none", false)]
    [InlineData("kept", "the right", false)]
    public async Task FamilyMove_WhoseOwnerIsNotSettled_NamesTheAdministrator_WhenTheNewFamilyNamesARightThatIsNotInIt(string now, string named, bool administrator)
    {
        var leaving = FamilyMoveLeaving(now switch { "kept" => OtherFamily, "a third family" => ThirdFamily, _ => Family }, () =>
        {
            // Chosen while the right was in the new family.
            _newFamilysFirstFiling = named switch
            {
                "the right" => new EntityReference("sprk_ipright", RightId),
                "another right" => new EntityReference("sprk_ipright", PctOne),
                _ => null,
            };
            _newFamilyFault = named == "a fault" ? new TimeoutException("down") : null;
            if (now == "not read")
                StoredRightRow["sprk_filingdate"] = "not a date";
        });

        Unsettled(await leaving, administrator ? ["Please ask your administrator to check this IP right."] : []);

        _newFamilyReads.Should().Be(now == "kept" ? 0 : 1);
        _transactions.Should().ContainSingle("nothing is written again");
        var logged = _moveLog.Entries.Where(e => e.Message.Contains("ip_key_change.first_filing_to_check", StringComparison.Ordinal)).ToList();
        logged.Count(e => e.Level == LogLevel.Error).Should().Be(administrator ? 1 : 0);
        _moveLog.Messages.Should().NotContain(m => m.Contains(OtherFamily.ToString("D")), "a log names the right and the codes");
    }

    // ── The real resolver and the real step after a re-file, on one Dataverse ──────────────────────────────────────

    private Guid? FamilyNow() => _rows.ValueOf<EntityReference>("sprk_ipright", RightId, "sprk_familyid")?.Id;

    private Guid? StampNow() => _rows.ValueOf<EntityReference>("sprk_ipright", RightId, "sprk_regardingipfamily")?.Id;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FamilyMove_BetweenOrdinaryAndSecureFamilies_SettlesTheOwnerInTheSameRequest(bool from, bool to)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [], secureFamily: from);
        MayLeaveSecure(true);
        var target = to ? SecureFamily : OrdinaryFamily;

        (await Move(ToFamily(target), move)).Should().BeOfType<NoContent>();

        (FamilyNow(), StampNow(), ParentNow()).Should().Be((target, target, PctOne));
        var owner = DataversePrincipalRef.Team(to ? SecureTeam : IpTeam);
        Owner().Should().Be(owner);
        Owner("sprk_iprightlink", Below).Should().Be(owner, "what is filed under the right follows in the step after a re-file");
        _transactions.Should().ContainSingle();
        _jobs.Single().Change.Kinds.Should().Equal(IpFactsChangeKind.Family);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FamilyMove_OutOfASecureFamily_WithoutThePermissionToLeaveIt_HasTheOneAnswer(bool toASecureOne)
    {
        var expected = await TheOneDenial();
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [], secureFamily: true);

        var result = await Move(ToFamily(toASecureOne ? SecureFamily : OrdinaryFamily), move);

        Denied(result);
        JsonSerializer.Serialize(((ProblemHttpResult)result).ProblemDetails).Should().Be(expected);
        FamilyNow().Should().Be(Family);
        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        NothingMoved();
    }

    [Fact]
    public async Task FamilyMove_WhoseOwnerCanNotBeAssigned_PutsTheFamilyAndItsStampBack_AndLeavesThePerson()
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: []);
        _rows.Set("sprk_ipright", RightId, "sprk_regardingipfamily", new EntityReference("sprk_ipfamily", Family));
        _rows.RefusingOwnerWritesOf(RightId);

        Unsettled(await Move(ToFamily(SecureFamily), move));

        (FamilyNow(), StampNow(), ParentNow()).Should().Be((Family, Family, PctOne));
        _rows.ValueOf<string>("sprk_ipright", RightId, IpIdentity.DiscriminatorColumn).Should().BeNull("what the change wrote beside it is put back too");
        _rows.ValueOf<EntityReference>("sprk_ipright", RightId, IpKeyChangePerson.Column).Should().Be(new EntityReference("systemuser", Caller));
        Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
        Requests().Should().HaveCount(2).And.AllSatisfy(r => r.Kinds.Should().Equal(IpFactsChangeKind.Family));
    }

    /// <summary>A first filing right that is chosen between the move and the put-back is found, whether the person is still there or not: the look comes after the
    /// put-back has ended. The family the right is back in names what it named.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FamilyMove_ThatIsPutBack_FindsTheFirstFilingRightThatWasChosenInBetween(bool personLeaves)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: []);
        _firstFiling = new EntityReference("sprk_ipright", PctOne);
        _rows.RefusingOwnerWritesOf(RightId);
        using var request = new CancellationTokenSource();
        var stored = _committed!;
        _committed = requests =>
        {
            stored(requests);
            FamilyNow().Should().Be(SecureFamily);
            _newFamilysFirstFiling = new EntityReference("sprk_ipright", RightId);
            if (personLeaves)
                request.Cancel();
        };
        Guid? familyAtTheLook = null;
        _onNewFamilyRead = () => familyAtTheLook = FamilyNow();

        Unsettled(await Move(ToFamily(SecureFamily), move, request.Token), "Please ask your administrator to check this IP right.");

        familyAtTheLook.Should().Be(Family, "the put-back has ended");
        _newFamilyReads.Should().Be(1);
        _moveLog.Entries.Should().ContainSingle(e => e.Message.Contains("ip_key_change.first_filing_to_check", StringComparison.Ordinal)).Which.Level.Should().Be(LogLevel.Error);
        _transactions.Should().ContainSingle().Which.OfType<UpdateRequest>().Single(u => u.Target.Id == Family).Target["sprk_firstfilingrightid"]
            .Should().Be(new EntityReference("sprk_ipright", PctOne), "the family the right leaves keeps its first filing right");
    }
}
