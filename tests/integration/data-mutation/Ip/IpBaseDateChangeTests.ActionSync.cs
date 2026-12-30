using System.ServiceModel;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// B4 engine base-date sync (rules engine #4392 refuses a creating Action whose <c>sprk_basedate</c> is not the right's date for its code): when
/// the typed base-date change SETS the date the right's filing-type code names and the right has a creating Action (062's deterministic ids), the
/// Action's <c>sprk_basedate</c> is set to the same value, as the application, in ONE transaction with the right's version-conditional update; an
/// Action that fails 062's trust check refuses the whole change; anything else leaves the Action alone.
/// </summary>
/// <remarks>The transaction here is all-or-nothing as Dataverse's is: a version mismatch on the right's update (or a fault) applies none of its
/// requests. Requests sent in ANOTHER transaction are applied on their own, so a write of the Action outside the right's transaction shows.</remarks>
public sealed partial class IpBaseDateChangeTests
{
    private const bool Created = true, Confirmed = false;

    private static readonly Guid AppIdentity = Guid.Parse("0b400000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherRight = Guid.Parse("0b400000-0000-4000-8000-0000000000d9");
    private static readonly DateTime StoredActionDate = new(2026, 3, 14, 0, 0, 0, DateTimeKind.Unspecified);

    private readonly Dictionary<Guid, Entity> _actionRows = [];
    private readonly IpJobRows _jobs;

    /// <summary>The committed transactions that moved an Action; one that did not is the right's own write (<c>_writes</c>).</summary>
    private readonly List<IReadOnlyList<OrganizationRequest>> _committed = [];
    private readonly ListLogger _log = new();
    private Exception? _rightTransactionFault;
    private Action? _beforeTransaction;

    /// <summary>Thrown to the sender once the transaction is stored.</summary>
    private Exception? _faultAfterTheCommit;
    private const long ActionVersion = 3;

    private static Guid ActionId(IpCreatingTrigger trigger, string code = FilingCode) => IpCreatingActionWriter.ActionIdOf(RightId, trigger, code);

    /// <summary>A creating Action at <paramref name="trigger"/>'s id, written by the application for this right unless a shape says otherwise.</summary>
    private void AddAction(IpCreatingTrigger trigger, string shape = "ours", string code = FilingCode)
    {
        var row = new Entity("sprk_event", ActionId(trigger, code))
        {
            ["createdby"] = new EntityReference("systemuser", shape == "another_creator" ? Guid.NewGuid() : AppIdentity),
            ["createdonbehalfby"] = shape == "on_behalf_of_a_user" ? new EntityReference("systemuser", Guid.NewGuid()) : null,
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", shape == "another_right" ? OtherRight : RightId),
            ["sprk_eventtypecode"] = code,
            ["sprk_basedate"] = StoredActionDate,
            ["versionnumber"] = ActionVersion,
        };
        _actionRows[row.Id] = row;
    }

    private EntityCollection ActionsAt(QueryExpression query)
    {
        var asked = IpCreatingActionRaiseTests.EventIdsAsked(query).ToList();
        return new EntityCollection([.. _actionRows.Values.Where(row => asked.Contains(row.Id))]);
    }

    /// <summary>All-or-nothing: a transaction holding the right's update fails whole on a moved version or a configured fault.</summary>
    private Task Transaction(IReadOnlyList<OrganizationRequest> requests)
    {
        _beforeTransaction?.Invoke();
        var right = requests.OfType<UpdateRequest>().Where(r => r.Target.LogicalName == "sprk_ipright").ToList();
        if (right.Count > 0 && _rightTransactionFault is { } fault)
            throw fault;
        var events = requests.OfType<UpdateRequest>().Where(r => r.Target.LogicalName == "sprk_event").ToList();
        if (right.Any(r => r.Target.RowVersion != Convert.ToString(_caller.Rows[$"sprk_iprights({r.Target.Id:D})"]["versionnumber"], System.Globalization.CultureInfo.InvariantCulture))
            || events.Any(r => r.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches
                               && r.Target.RowVersion != Convert.ToString(_actionRows[r.Target.Id]["versionnumber"], System.Globalization.CultureInfo.InvariantCulture)))
        {
            throw new DataverseTransactionException("version moved", 0, false,
                new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) }));
        }

        foreach (var update in events)
        {
            foreach (var attribute in update.Target.Attributes)
                _actionRows[update.Target.Id][attribute.Key] = attribute.Value;
            _actionRows[update.Target.Id]["versionnumber"] = (long)_actionRows[update.Target.Id]["versionnumber"] + 1;
        }

        foreach (var below in right.Where(r => r.Target.Id != RightId))
            _caller.Rows[$"sprk_iprights({below.Target.Id:D})"]["sprk_filingdate"] = ((DateTime)below.Target["sprk_filingdate"]).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        _jobs.Commit(requests);
        if (events.Count > 0)
            _committed.Add(requests);
        else
            _writes.AddRange(right.Select(r => (r.Target.RowVersion, r.Target.Attributes.ToDictionary(a => a.Key, a => a.Value ?? DBNull.Value))));
        return _faultAfterTheCommit is { } lost ? Task.FromException(lost) : Task.CompletedTask;
    }

    private Task<IResult> ChangeLogged(string json) =>
        IpBaseDateChange.ApplyAsync(RightId, System.Text.Json.JsonDocument.Parse(json).RootElement.Clone(), _caller, _app.Object, IpJobRows.Configuration,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), _log, "trace-b4", CancellationToken.None);

    private IEnumerable<string> Warnings(string code) =>
        _log.Lines.Where(l => l.Level == LogLevel.Warning && l.Message.Contains(code, StringComparison.Ordinal)).Select(l => l.Message);

    private void ActionUntouched()
    {
        _committed.Should().BeEmpty("no transaction committed");
        foreach (var row in _actionRows.Values)
            row["sprk_basedate"].Should().Be(StoredActionDate);
    }

    // ── The matching date changed on a right with an Action: both rows, one transaction ────────────────────────────

    [Theory]
    [InlineData(Created, FilingCode, "sprk_filingdate")]
    [InlineData(Confirmed, FilingCode, "sprk_filingdate")]
    [InlineData(Confirmed, NpeCode, "sprk_nationalphaseentrydate")]
    public async Task SettingTheMatchingDate_OfARightWithACreatingAction_UpdatesBothRows_InOneTransaction(
        bool created, string code, string column)
    {
        var trigger = created ? IpCreatingTrigger.Created : IpCreatingTrigger.Confirmed;
        Code(code);
        AddAction(trigger, code: code);

        (await ChangeLogged($$"""{"{{column}}":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        var expected = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var requests = _committed.Should().ContainSingle("the right and the Action are one transaction").Subject;
        requests.Should().HaveCount(3, "another date has its change request row in the same transaction");
        _jobs.Single().Change.Kinds.Should().Equal(column == "sprk_filingdate" ? IpFactsChangeKind.FilingDate : IpFactsChangeKind.EntryDate);

        var right = requests[0].Should().BeOfType<UpdateRequest>().Subject;
        right.Target.LogicalName.Should().Be("sprk_ipright");
        right.Target.Id.Should().Be(RightId);
        right.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches, "the right's write stays conditional on the version read");
        right.Target.RowVersion.Should().Be("7");
        right.Target.Attributes.Keys.Should().BeEquivalentTo([column, IpKeyChangePerson.Column]);
        right.Target[IpKeyChangePerson.Column].Should().Be(new EntityReference("systemuser", ActingUser), "the right's own update names the checked caller");
        right.Target[column].Should().Be(expected);

        // uac-r2 constraints 1 and 2: the Action's base date is the value written to the right, and it is the ONLY column of the update.
        var action = requests[1].Should().BeOfType<UpdateRequest>().Subject;
        action.Target.LogicalName.Should().Be("sprk_event");
        action.Target.Id.Should().Be(ActionId(trigger, code), "the Action is addressed by 062's deterministic id");
        action.Target.Attributes.Keys.Should().BeEquivalentTo(["sprk_basedate"]);
        action.Target["sprk_basedate"].Should().Be(right.Target[column]);
        action.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches, "uac-r2: the Action's update is conditional on the version read");
        action.Target.RowVersion.Should().Be("3");
        action.Parameters.Keys.Should().BeEquivalentTo(["Target", "ConcurrencyBehavior"], "nothing else rides on the Action's update");

        _writes.Should().BeEmpty("the right is not written outside the transaction");
        _actionRows[ActionId(trigger, code)]["sprk_basedate"].Should().Be(expected);

        _log.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
        _log.Lines.Should().NotContain(l => l.Message.Contains("2026-04-01", StringComparison.Ordinal) || l.Message.Contains("2026-03-14", StringComparison.Ordinal),
            "ids and codes only, never a date");
    }

    [Theory]
    [InlineData(FilingCode, "sprk_filingdate")]
    [InlineData(NpeCode, "sprk_nationalphaseentrydate")]
    public async Task TheDateTheRightAlreadyHas_SentAgain_MovesAnActionThatRunsFromAnother_InOneTransaction(string code, string column)
    {
        Code(code);
        AddAction(IpCreatingTrigger.Created, code: code);
        StoredRight[column] = "2026-04-01";

        (await ChangeLogged($$"""{"{{column}}":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        var date = new DateTime(2026, 4, 1);
        var requests = _committed.Should().ContainSingle("the right, the Action and the change request are one transaction").Subject.OfType<UpdateRequest>().ToList();
        requests.Select(r => r.Target.Id).Should().Equal(RightId, ActionId(IpCreatingTrigger.Created, code));
        requests[0].Target[column].Should().Be(date);
        requests[1].Target["sprk_basedate"].Should().Be(date);
        _actionRows.Values.Should().ContainSingle().Which["sprk_basedate"].Should().Be(date);
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.ActionDate], ActingUser), "neither date of the right changed");
    }

    [Fact]
    public async Task SettingBothDates_CopiesOnlyTheMatchingOne_ToTheAction()
    {
        Code(NpeCode);
        AddAction(IpCreatingTrigger.Confirmed, code: NpeCode);

        (await ChangeLogged("""{"sprk_filingdate":"2026-02-02","sprk_nationalphaseentrydate":"2026-06-01"}""")).Should().BeOfType<NoContent>();

        var action = (UpdateRequest)_committed.Should().ContainSingle().Subject[1];
        action.Target["sprk_basedate"].Should().Be(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Unspecified));
        _jobs.Single().Change.Kinds.Should().Equal([IpFactsChangeKind.FilingDate, IpFactsChangeKind.EntryDate], "a moved Action has no kind of its own when a date changed");
    }

    [Fact]
    public async Task AForeignRowAtOneId_BesideTheApplicationsActionAtTheOther_IsLeftAlone_AndTheActionIsSynced()
    {
        AddAction(IpCreatingTrigger.Created, shape: "another_creator");
        AddAction(IpCreatingTrigger.Confirmed);

        (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        var requests = _committed.Should().ContainSingle().Subject;
        requests.OfType<UpdateRequest>().Where(r => r.Target.LogicalName == "sprk_event").Select(r => r.Target.Id)
            .Should().Equal(ActionId(IpCreatingTrigger.Confirmed));
        _actionRows[ActionId(IpCreatingTrigger.Created)]["sprk_basedate"].Should().Be(StoredActionDate);

        // uac-r2: the skipped foreign row is visible (its id only, not the synced Action's).
        Warnings(IpBaseDateChange.ActionUntrustedCode).Should().ContainSingle().Which.Should()
            .Contain(ActionId(IpCreatingTrigger.Created).ToString()).And.NotContain(ActionId(IpCreatingTrigger.Confirmed).ToString());
    }

    // ── An Action of another code than the filing type's: it keeps its own date ────────────────────────────────────────────────

    [Theory]
    [InlineData(FilingCode, NpeCode)]
    [InlineData(NpeCode, FilingCode)]
    public async Task AnActionOfAnEarlierFilingType_KeepsItsDate_WhateverDateIsSet(string held, string current)
    {
        Code(current);
        AddAction(IpCreatingTrigger.Created, code: held);

        (await ChangeLogged("""{"sprk_filingdate":"2026-02-02","sprk_nationalphaseentrydate":"2026-06-01"}""")).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle("the right alone");
        ActionUntouched();
        _log.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task OfTwoActions_OnlyTheOneOfTheCurrentCode_Follows()
    {
        Code(NpeCode);
        AddAction(IpCreatingTrigger.Created);
        AddAction(IpCreatingTrigger.Confirmed, code: NpeCode);

        (await ChangeLogged("""{"sprk_filingdate":"2026-02-02","sprk_nationalphaseentrydate":"2026-06-01"}""")).Should().BeOfType<NoContent>();

        _committed.Should().ContainSingle().Subject.OfType<UpdateRequest>().Where(r => r.Target.LogicalName == "sprk_event").Select(r => r.Target.Id)
            .Should().Equal(ActionId(IpCreatingTrigger.Confirmed, NpeCode));
        _actionRows[ActionId(IpCreatingTrigger.Created)]["sprk_basedate"].Should().Be(StoredActionDate);
    }

    // ── The Action changed since it was read: 409, neither row changes (uac-r2) ───────────────────────────────────────────────

    [Fact]
    public async Task AnActionChangedBetweenItsReadAndTheCommit_Is409ChangeConflict_AndNeitherRowChanges()
    {
        AddAction(IpCreatingTrigger.Confirmed);
        var row = _actionRows[ActionId(IpCreatingTrigger.Confirmed)];
        _beforeTransaction = () => row["versionnumber"] = ActionVersion + 1; // someone edits the Action after the read

        var problem = (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.ChangeConflict);
        _writes.Should().BeEmpty();
        ActionUntouched();
    }

    [Fact]
    public async Task AnActionWhoseRowVersionCannotBeRead_Is500CheckFailed_AndNothingIsWritten()
    {
        AddAction(IpCreatingTrigger.Confirmed);
        _actionRows[ActionId(IpCreatingTrigger.Confirmed)].Attributes.Remove("versionnumber");

        var problem = (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        _writes.Should().BeEmpty();
        _committed.Should().BeEmpty();
    }

    // ── The transaction fails: neither row changes ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("version_moved", StatusCodes.Status409Conflict, "ip_change_conflict")]
    [InlineData("fault", StatusCodes.Status500InternalServerError, "ip_save_not_confirmed")]
    public async Task ATransactionThatFails_ChangesNeitherRow(string failure, int status, string code)
    {
        AddAction(IpCreatingTrigger.Confirmed);
        if (failure == "version_moved")
        {
            // A stage change commits while this change is being checked: the right's version moves.
            _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync("caller-token", It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
                .Callback(() => StoredRight["versionnumber"] = Version + 1)
                .ReturnsAsync(new AccessRights?[] { AccessRights.Read | AccessRights.Write });
        }
        else
        {
            _rightTransactionFault = new DataverseTransactionException("transport", null, true, new TimeoutException());
            _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("transport"));
        }

        var result = await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""");

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        _writes.Should().BeEmpty();
        ActionUntouched();
    }

    // ── An untrusted Action: refused, nothing written ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Created, "another_creator")]
    [InlineData(Confirmed, "on_behalf_of_a_user")]
    [InlineData(Confirmed, "another_right")]
    public async Task ARowAtTheActionIdThatIsNotTheApplicationsActionForThisRight_RefusesTheChange_AndNothingIsWritten(bool created, string shape)
    {
        var trigger = created ? IpCreatingTrigger.Created : IpCreatingTrigger.Confirmed;
        AddAction(trigger, shape);

        var problem = (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty();
        ActionUntouched();
        Warnings(IpBaseDateChange.ActionUntrustedCode).Should().ContainSingle().Which.Should().Contain(ActionId(trigger).ToString());
    }

    // ── Nothing to update: the Action is untouched and nothing is logged ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("non_matching")]
    [InlineData("no_action")]
    [InlineData("none_code")]
    [InlineData("a_clear")]
    public async Task ANonMatchingDate_NoAction_TheNoneCode_OrAClear_LeavesTheActionAlone_AndLogsNoWarning(string state)
    {
        var body = """{"sprk_filingdate":"2026-04-01"}""";
        switch (state)
        {
            case "non_matching":
                AddAction(IpCreatingTrigger.Confirmed);
                body = """{"sprk_nationalphaseentrydate":"2026-06-01"}""";
                break;
            case "no_action":
                StoredRight["sprk_lifecycle"] = Planned;
                break;
            case "none_code":
                Code("NONE");
                AddAction(IpCreatingTrigger.Confirmed);
                break;
            default:
                AddAction(IpCreatingTrigger.Confirmed);
                body = """{"sprk_nationalphaseentrydate":null}""";
                break;
        }

        (await ChangeLogged(body)).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle("the right alone, as before");
        ActionUntouched();
        _log.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
        if (state == "no_action")
            CodeWasRead.Should().BeFalse("with no Action there is nothing to decide");
    }

    // ── An Action is there but its date cannot be decided: fail closed ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("null_code")]
    [InlineData("unknown_code")]
    [InlineData("code_read_fails")]
    public async Task WithAnAction_ACodeThatCannotBeDecided_Is500CheckFailed_AndNothingIsWritten(string state)
    {
        AddAction(IpCreatingTrigger.Confirmed);
        switch (state)
        {
            case "null_code":
                Code(null);
                break;
            case "unknown_code":
                Code("SOMETHING.ELSE");
                break;
            default:
                _caller.Faulted.Add($"sprk_ipfilingtype_refs({FilingType:D})");
                break;
        }

        var problem = (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty();
        ActionUntouched();
    }

    [Fact]
    public async Task WithAnAction_NoFilingType_Is400FilingTypeRequired_AndNothingIsWritten()
    {
        AddAction(IpCreatingTrigger.Confirmed);
        StoredRight["_sprk_filingtypeid_value"] = null;

        var problem = (await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.FilingTypeRequired);
        problem.ProblemDetails.Detail.Should().Be(
            "Set the filing type before changing a base date of a right whose creating Action has been raised. Nothing was changed.");
        _writes.Should().BeEmpty();
        ActionUntouched();
    }

    // ── The one update of an existing Action ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheActionUpdate_SetsTheBaseDateOnly_ConditionalOnTheVersionRead()
    {
        var id = ActionId(IpCreatingTrigger.Created);
        var date = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Unspecified);

        var update = IpCreatingActionWriter.BaseDateUpdate(id, date, "3");

        update.Target.LogicalName.Should().Be("sprk_event");
        update.Target.Id.Should().Be(id);
        update.Target.Attributes.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_basedate", date));
        update.Target.RelatedEntities.Should().BeEmpty();
        update.Target.KeyAttributes.Should().BeEmpty();
        update.Target.RowVersion.Should().Be("3");
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Parameters.Keys.Should().BeEquivalentTo(["Target", "ConcurrencyBehavior"]);
        FluentActions.Invoking(() => IpCreatingActionWriter.BaseDateUpdate(Guid.Empty, date, "3")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => IpCreatingActionWriter.BaseDateUpdate(id, date, " ")).Should().Throw<ArgumentException>();
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception)));
    }
}
