using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 2026-12-11): <see cref="EngineEventRegardingLock"/> on its own. On a stored origin
/// of 1 (System) or 5 (Engine) the right, family and type of a <c>sprk_event</c> are refused on update; any other origin passes; the
/// origin is read app-only from the stored row, and a fault, a missing row, an unreadable value or no reader refuses (fail closed).
/// Task 405ag, an Action deadlines were made from, is in <c>EngineEventRegardingLockTests.Deadlines.cs</c>. The path tests are <c>EngineEventRegardingLockPathTests</c>.
/// </summary>
public partial class EngineEventRegardingLockTests
{
    private const string Event = "sprk_event";
    private static readonly Guid Row = Guid.Parse("e408b000-0000-4000-8000-000000000001");

    private readonly Mock<IGenericEntityService> _app = new();

    /// <summary>Task 405ag: what the lock reads beside the row.</summary>
    private readonly ActionLockReads _stored = new();

    private object? _origin;
    private string? _seal;
    private bool _missing;
    private Exception? _fault;
    private int _reads;

    public EngineEventRegardingLockTests()
    {
        _stored.On(_app);
        _app.Setup(a => a.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => _stored.Events.Count == 0 && q.EntityName == Event && q.ColumnSet.Columns.Contains(EngineEventColumns.Source)),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                query.ColumnSet.Columns.Should().Equal(
                    EngineEventColumns.Source, EngineEventColumns.EngineSeal, "sprk_regardingipright", "sprk_regardingipfamily", "sprk_eventtypecode",
                    "sprk_eventtype_ref", "createdby", "createdonbehalfby", "versionnumber");
                query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "sprk_eventid" && c.Values.Contains(Row));
                _reads++;
                if (_fault is not null)
                    throw _fault;
                if (_missing)
                    return Task.FromResult(new EntityCollection());
                var row = new Entity(Event, Row);
                if (_origin is not null)
                    row[EngineEventColumns.Source] = _origin;
                if (_seal is not null)
                    row[EngineEventColumns.EngineSeal] = _seal;
                return Task.FromResult(new EntityCollection(new List<Entity> { row }));
            });
    }

    /// <summary>An update that gives each column a value the empty row does not hold.</summary>
    private static IEnumerable<KeyValuePair<string, object?>> Writes(params string[] columns) =>
        columns.Select(c => KeyValuePair.Create(c, (object?)"/sprk_things(e408b000-0000-4000-8000-0000000000ff)"));

    private Task<Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution?> Ask(params string[] columns) =>
        EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, Row, Writes(columns), null, NullLogger.Instance, CancellationToken.None);

    /// <summary>Every locked column, in every key form a writer sends.</summary>
    public static TheoryData<string> LockedKeys() => new()
    {
        "sprk_regardingipright", "sprk_regardingipright@odata.bind", "sprk_RegardingIpRight@odata.bind", "_sprk_regardingipright_value",
        "sprk_regardingipfamily", "sprk_regardingipfamily@odata.bind", "sprk_RegardingIpFamily@odata.bind",
        "sprk_eventtypecode", "SPRK_EVENTTYPECODE", " sprk_eventtypecode ",
        "sprk_eventtype_ref", "sprk_EventType_Ref@odata.bind", "_sprk_eventtype_ref_value",
    };

    [Theory(DisplayName = "408b must fire: origin 1 or 5 refuses each locked column in every key form")]
    [MemberData(nameof(LockedKeys))]
    public async Task ALockedOrigin_RefusesEveryLockedKey(string key)
    {
        foreach (var origin in new[] { 1, 5 })
        {
            _origin = new OptionSetValue(origin);
            var refusal = await Ask("sprk_description", key);
            refusal.Should().NotBeNull($"{key} on origin {origin}");
            refusal!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
            refusal.Reason.Should().Contain("set when it is created and cannot be changed");
        }
    }

    [Theory(DisplayName = "408b must not fire: a person's event (origin 0, no origin, Workflow, External, Migration) is re-filed and re-typed")]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(null)]
    public async Task AnyOtherOrigin_Passes(int? origin)
    {
        _origin = origin is { } value ? new OptionSetValue(value) : null;

        (await Ask("sprk_regardingipright@odata.bind", "sprk_regardingipfamily", "sprk_eventtypecode", "sprk_eventtype_ref@odata.bind"))
            .Should().BeNull();
        _reads.Should().Be(1);
    }

    [Fact(DisplayName = "408b: an update naming no locked column, or another table, reads nothing")]
    public async Task NoLockedColumn_OrAnotherTable_ReadsNothing()
    {
        _origin = new OptionSetValue(5);

        (await Ask("sprk_description", "sprk_regardingmatter@odata.bind", "sprk_eventtypecodename", "sprk_regardingiprightlink")).Should().BeNull();
        (await EngineEventRegardingLock.RefuseUpdateAsync(
            _app.Object, "sprk_todo", Row, Writes("sprk_eventtypecode"), null, NullLogger.Instance, CancellationToken.None)).Should().BeNull();
        EngineEventRegardingLock.Triggers(" SPRK_EVENT ", ["sprk_eventtype_ref"]).Should().BeTrue();
        _reads.Should().Be(0);
    }

    [Fact(DisplayName = "408b fail closed: a read fault, an unreadable origin or no reader refuses with check_unavailable")]
    public async Task AnUnreadableOrigin_Refuses()
    {
        _fault = new TimeoutException("Test: Dataverse unavailable.");
        (await Ask("sprk_eventtypecode"))!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);

        _fault = null;
        _origin = 5; // an int, not a choice value
        (await Ask("sprk_eventtypecode"))!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);

        (await EngineEventRegardingLock.RefuseUpdateAsync(null, Event, Row, Writes("sprk_eventtypecode"), null, NullLogger.Instance, CancellationToken.None))!
            .RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        (await EngineEventRegardingLock.RefuseUpdateAsync(null, Event, Row, Writes("sprk_description"), null, NullLogger.Instance, CancellationToken.None))
            .Should().BeNull("no reader is needed for an update naming no locked column");
    }

    [Fact(DisplayName = "408b F1-a: a missing row refuses with not_found (not retryable), never check_unavailable, and is not the lock's code")]
    public async Task AMissingRow_RefusesWithNotFound()
    {
        _missing = true;

        var refusal = await Ask("sprk_eventtypecode");

        refusal!.RefusalCode.Should().Be(EngineEventRegardingLock.NotFound);
        refusal.RefusalCode.Should().NotBe(EngineEventRegardingLock.CheckUnavailable).And.NotBe(EngineEventRegardingLock.LockedReasonCode);
        _reads.Should().Be(1);
    }

    [Fact(DisplayName = "408b: the caller's cancellation propagates, never a refusal")]
    public async Task Cancellation_Propagates()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        _fault = new OperationCanceledException(cancelled.Token);

        var ask = () => EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, Row, Writes("sprk_eventtypecode"), null, NullLogger.Instance, cancelled.Token);

        await ask.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Task 405h: the base date of an engine row, and a row that has a seal ──

    [Theory(DisplayName = "405h must fire: the base date of an engine row, by its origin or its seal, is refused with its own code in every key form, 409; its other columns are not")]
    [InlineData(5, null)]
    [InlineData(5, "v1:sha256:x")]
    [InlineData(0, "v1:sha256:x")]
    [InlineData(null, "not a valid seal")]
    public async Task TheBaseDateOfAnEngineRow_IsRefused(int? origin, string? seal)
    {
        _origin = origin is { } value ? new OptionSetValue(value) : null;
        _seal = seal;

        foreach (var key in new[] { "sprk_basedate", "SPRK_BaseDate", " sprk_basedate " })
        {
            var refusal = await Ask("sprk_description", key);
            refusal.Should().NotBeNull(key);
            (refusal!.RefusalCode, refusal.Reason).Should().Be(("record_update.regarding_locked.base_date", EngineEventRegardingLock.BaseDateReason));
        }

        (await Ask("sprk_basedate", "sprk_eventtypecode"))!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode, "the lock's own code comes first");
        (await Ask("sprk_description", "sprk_duedate", "sprk_basedatetime")).Should().BeNull();
        Status(ProblemDetailsHelper.RecordOwnerRefused(EngineEventRegardingLock.BaseDateReasonCode, "x", "event"))
            .Should().Be((StatusCodes.Status409Conflict, EngineEventRegardingLock.BaseDateReasonCode, "Event base date is fixed"));
    }

    [Theory(DisplayName = "405h must not fire: the base date of a person's, System, Workflow, External or Migration row, or of another table, is changed")]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task TheBaseDateOfAnotherRow_IsNotRefused(int? origin)
    {
        _origin = origin is { } value ? new OptionSetValue(value) : null;

        (await Ask("sprk_basedate")).Should().BeNull();
        (await EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, "sprk_ipright", Row, Writes("sprk_basedate"), null, NullLogger.Instance, CancellationToken.None)).Should().BeNull();
        _reads.Should().Be(1);
    }

    [Fact(DisplayName = "405h must fire: a row that has a seal is locked whatever its origin says")]
    public async Task ARowWithASeal_IsLocked()
    {
        _seal = "v1:sha256:x";
        foreach (var origin in new int?[] { null, 0, 4 })
        {
            _origin = origin is { } value ? new OptionSetValue(value) : null;
            (await Ask("sprk_regardingipright@odata.bind"))!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        }
    }

    [Fact(DisplayName = "405h fail closed: a base date whose row cannot be read is refused with check_unavailable; a missing row is not found")]
    public async Task TheBaseDateOfAnUnreadableRow_IsRefused()
    {
        _fault = new TimeoutException("Test: Dataverse unavailable.");
        (await Ask("sprk_basedate"))!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        (await EngineEventRegardingLock.RefuseUpdateAsync(null, Event, Row, Writes("sprk_basedate"), null, NullLogger.Instance, CancellationToken.None))!
            .RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);

        _fault = null;
        _missing = true;
        (await Ask("sprk_basedate"))!.RefusalCode.Should().Be(EngineEventRegardingLock.NotFound);
    }

    [Fact(DisplayName = "408b: the shape-only refusal (work-product persister) refuses a locked column of an event whatever its origin, and nothing else")]
    public void TheShapeOnlyRefusal()
    {
        EngineEventRegardingLock.RefuseLockedColumns(Event, ["sprk_regardingipright"])!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        EngineEventRegardingLock.RefuseLockedColumns(Event, ["sprk_EventType_Ref@odata.bind"]).Should().NotBeNull();
        EngineEventRegardingLock.RefuseLockedColumns(Event, ["sprk_description"]).Should().BeNull();
        EngineEventRegardingLock.RefuseLockedColumns("sprk_matter", ["sprk_eventtypecode"]).Should().BeNull();
    }

    [Fact(DisplayName = "408b: the HTTP answer is 409 for the lock and 503 for an unreadable origin, with the code as reasonCode and the lock's own title")]
    public void TheHttpAnswer()
    {
        Status(ProblemDetailsHelper.RecordOwnerRefused(EngineEventRegardingLock.LockedReasonCode, "x", "event"))
            .Should().Be((StatusCodes.Status409Conflict, EngineEventRegardingLock.LockedReasonCode, "Event right and type are fixed"));
        Status(ProblemDetailsHelper.RecordOwnerRefused(EngineEventRegardingLock.CheckUnavailable, "x", "event"))
            .Should().Be((StatusCodes.Status503ServiceUnavailable, EngineEventRegardingLock.CheckUnavailable, "Event lock check unavailable"));
        Status(ProblemDetailsHelper.RecordOwnerRefused(EngineEventRegardingLock.HasDeadlinesReasonCode, "x", "event"))
            .Should().Be((StatusCodes.Status409Conflict, EngineEventRegardingLock.HasDeadlinesReasonCode, "Action right and type are fixed"));
    }

    [Fact(DisplayName = "#1821: an Action with deadlines is answered in the lock's own sentence; every other refusal says what was not saved, and why")]
    public void TheHttpAnswersDetail()
    {
        static string? Detail(string code, string? reason) => ProblemDetailsHelper.RecordOwnerRefused(code, reason, "event")
            .Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject.ProblemDetails.Detail;

        Detail(EngineEventRegardingLock.HasDeadlinesReasonCode, "It has deadlines").Should().Be("It has deadlines.");
        Detail(EngineEventRegardingLock.LockedReasonCode, "it is locked").Should().Be("The event was not saved: it is locked.");
        Detail(EngineEventRegardingLock.LockedReasonCode, null).Should().Be("The event was not saved: no owner could be resolved.");
    }

    [Fact(DisplayName = "408b: the codes are stable, and the unavailable code extends the lock code")]
    public void TheCodes()
    {
        EngineEventRegardingLock.LockedReasonCode.Should().Be("record_update.regarding_locked");
        EngineEventRegardingLock.CheckUnavailable.Should().StartWith(EngineEventRegardingLock.LockedReasonCode);
        EngineEventRegardingLock.NotFound.Should().Be("record_update.regarding_locked.not_found");
        EngineEventRegardingLock.HasDeadlinesReasonCode.Should().Be("record_update.regarding_locked.has_deadlines");
        EngineEventRegardingLock.LockedColumns.Should().BeEquivalentTo(
            "sprk_regardingipright", "sprk_regardingipfamily", "sprk_eventtypecode", "sprk_eventtype_ref");
    }

    private static (int Status, object? Code, string? Title) Status(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        return (problem.StatusCode, problem.ProblemDetails.Extensions["reasonCode"], problem.ProblemDetails.Title);
    }
}
