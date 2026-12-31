using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression;

/// <summary>
/// GitHub #3933 (ADR-002, "one server-side owner per invariant"): <c>sprk_event</c>'s status triple and due date had four update
/// writers, so a rule of the documented owner was skipped on the other routes. The External SPA event PATCH set Completed without
/// the completion date or the Completed event log that <c>POST /api/v1/events/{id}/complete</c> writes, and moved a due date without
/// the reschedule stamps the internal reschedule writes. It now builds those columns with the one owner
/// (<see cref="EventStateColumns"/>) and runs the completion's side effects (<c>EventsCapability.CompletionDateForCallerAsync</c>,
/// <c>LogCompletionAsync</c>).
/// </summary>
/// <remarks>
/// Driven through the REAL route, filters and handler on <see cref="ExternalTodoScopeTestFixture"/> (doubles at module boundaries only:
/// the principal, the data service's virtual reads and writes, the access probe, and the event-log seam
/// <see cref="ExternalTodoScopeTestFixture.Events"/>). Before the fix the "Completed" and "due date" tests fail: the payload carries
/// neither the completion date nor the reschedule stamps, and no event log is written. The negative and authorization cases pin that
/// the side effects never run where the write does not (G5: no read of the event's fields, no write, no log before the edit right).
/// The other #3933 routes are byte-identical by design: the complete core and the due-date/assignee write (pinned by
/// <c>EventDateOnlyTests</c> and <c>ExternalEventFormsContractTests.EventDueAssigneeWrite_BuildPatchJson_IsByteIdentical_ToItsPre014cOutput</c>),
/// and the communication apply and undo (pinned by <c>EventStatusDeprecationTests</c>); the guard
/// <c>Spaarke.ArchTests.EventStateWriteOwnerGuardTests</c> holds every route on the owner.
/// </remarks>
[Trait("category", "external-access")]
public sealed class Issue3933_EventStateOneOwnerTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private static readonly Guid Matter = Guid.Parse("a0140000-0000-4000-8000-0000393300e2");
    private static readonly Guid Event = Guid.Parse("a0140000-0000-4000-8000-000039330e01");
    private static readonly Guid ContactId = Guid.Parse("a0140000-0000-4000-8000-0000393300c1");

    private readonly ExternalTodoScopeTestFixture _fixture;

    public Issue3933_EventStateOneOwnerTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
    }

    private static CallerPrincipal Contact(ExternalAccessLevel level) => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = ContactId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = ExternalAccessLevels.ToAccessRights(level) },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private void EventWithStatus(int status)
    {
        var parents = new[] { new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, Matter) };
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(null, ContactId, parents, InvoiceLinks: Array.Empty<Guid>());
        _fixture.Data.EventsById[Event] = new ExternalEventDto
        {
            SprkEventid = Event.ToString(),
            SprkName = "Hearing",
            SprkStatus = status,
            EventTypeId = EventTypeRef.Task.ToString(),
            EventTypeName = "Task",
            Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
            InvoiceLinks = Array.Empty<Guid>(),
            DeleteTarget = new ExternalDataService.DeleteTarget(null, null, parents, false, Array.Empty<Guid>()),
        };
    }

    private async Task<HttpResponseMessage> PatchAsync(object body)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return await client.PatchAsync($"/api/v1/external/events/{Event}", JsonContent.Create(body));
    }

    private void CompletionLogsWritten(Times times) =>
        _fixture.Events.Verify(e => e.CreateEventLogAsync(
                Event, EventLogAction.Completed, It.Is<string?>(d => d != null && d.EndsWith("to Completed", StringComparison.Ordinal)),
                It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            times);

    [Theory]
    [InlineData(EventStatusCode.Open)]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Cancelled)]
    public async Task Patch_MovingAnEventToCompleted_WritesTheCompletionDate_AndTheCompletedEventLog(int current)
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(current);
        var before = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime);

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Should().ContainSingle().Subject.Payload;
        payload[EventStateColumns.StatusCode].Should().Be(EventStatusCode.Completed);
        payload[EventStateColumns.StateCode].Should().Be(EventStatusCode.GetStateCode(EventStatusCode.Completed));
        var completed = DateOnly.ParseExact((string)payload[EventStateColumns.CompletedDate]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        completed.Should().BeOnOrAfter(before.AddDays(-1)).And.BeOnOrBefore(before.AddDays(2),
            "the caller's local date (or the UTC date when their zone is unknown), as the complete core writes it");
        payload.Keys.Should().BeSubsetOf(ExternalDataService.EventUpdateColumns);
        CompletionLogsWritten(Times.Once());
        _fixture.Data.EventStatusReads.Should().Be(1, "the transition is judged on the current status, the status column alone");
        _fixture.Data.EventByIdReads.Should().Be(0, "no rule of the full read applies to a completion alone");
    }

    [Fact]
    public async Task Patch_CompletedOnAnEventAlreadyCompleted_KeepsItsCompletionDate_AndWritesNoLog()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Completed);

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var payload = _fixture.Data.EventUpdates.Should().ContainSingle().Subject.Payload;
        payload.Should().NotContainKey(EventStateColumns.CompletedDate, "no transition: the original completion date stands");
        CompletionLogsWritten(Times.Never());
    }

    [Fact]
    public async Task Patch_AnotherStatus_WritesNoCompletionDate_ReadsNothing_AndWritesNoLog()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.OnHold });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _fixture.Data.EventUpdates.Single().Payload.Should().NotContainKey(EventStateColumns.CompletedDate);
        _fixture.Data.EventByIdReads.Should().Be(0, "only a move to Completed reads the current status");
        _fixture.Data.EventStatusReads.Should().Be(0);
        CompletionLogsWritten(Times.Never());
    }

    [Fact]
    public async Task Patch_ADueDate_WritesTheRescheduleStamps_ByTheCallersContact()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);
        var before = TimeProvider.System.GetUtcNow();

        using var response = await PatchAsync(new { sprk_duedate = "2026-12-01" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = TimeProvider.System.GetUtcNow();
        var payload = _fixture.Data.EventUpdates.Should().ContainSingle().Subject.Payload;
        payload[EventStateColumns.DueDate].Should().Be("2026-12-01");
        payload[EventStateColumns.RescheduledByBind].Should().Be($"/contacts({ContactId:D})");
        var stamped = DateTimeOffset.ParseExact((string)payload[EventStateColumns.RescheduledDate]!, "yyyy-MM-ddTHH:mm:ssZ",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        stamped.Should().BeOnOrAfter(before.AddSeconds(-1)).And.BeOnOrBefore(after);
        payload.Keys.Should().BeSubsetOf(ExternalDataService.EventUpdateColumns);
    }

    [Fact]
    public async Task Patch_CompletedByAViewOnlyCaller_Is403_AndReadsWritesAndLogsNothing()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.ViewOnly);
        EventWithStatus(EventStatusCode.Open);

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed, sprk_duedate = "2026-12-01" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the edit right is unchanged and still fails closed");
        _fixture.Data.EventByIdReads.Should().Be(0, "G5: nothing of the event's own fields is read before the edit right");
        _fixture.Data.EventStatusReads.Should().Be(0, "G5: nor its status");
        _fixture.Data.EventUpdates.Should().BeEmpty();
        CompletionLogsWritten(Times.Never());
    }

    [Fact]
    public async Task Patch_Completed_WhenTheCurrentStatusCannotBeRead_Is503_AndWritesAndLogsNothing()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);
        _fixture.Data.EventStatusFault = true;

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _fixture.Data.EventUpdates.Should().BeEmpty();
        CompletionLogsWritten(Times.Never());
    }

    [Fact]
    public async Task Patch_Completed_WhenTheListRulesCouldNotBeDecided_StillCompletes_AsBeforeTheFix()
    {
        // Review F2: a completion alone does not run the lists' read (paging, multi-root, visibility, invoice chain), so a rule
        // that cannot be decided there does not turn the PATCH that answered 204 before #3933 into a 503.
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);
        _fixture.Data.EventByIdTruncated = true;

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _fixture.Data.EventUpdates.Single().Payload.Should().ContainKey(EventStateColumns.CompletedDate);
        CompletionLogsWritten(Times.Once());
    }

    [Fact]
    public async Task Patch_Completed_WhenTheRowIsGoneBeforeTheStatusRead_IsTheUniform404_AndWritesNothing()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);
        _fixture.Data.EventsById.Remove(Event);

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _fixture.Data.EventUpdates.Should().BeEmpty();
        CompletionLogsWritten(Times.Never());
    }

    [Fact]
    public async Task Patch_CompletedWithADueDateClear_JudgesTheTransitionOnTheFullRead()
    {
        // The due-date rule already needs the full read; the status comes from it (ONE read of the row), and that read's
        // undecided rule stays the 503 it was before #3933.
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        EventWithStatus(EventStatusCode.Open);
        _fixture.Data.EventByIdTruncated = true;

        using var response = await PatchAsync(new { sprk_status = EventStatusCode.Completed, sprk_duedate = (string?)null });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _fixture.Data.EventByIdReads.Should().Be(1);
        _fixture.Data.EventStatusReads.Should().Be(0);
        _fixture.Data.EventUpdates.Should().BeEmpty();
        CompletionLogsWritten(Times.Never());
    }

    // ── The owner's rules (pure) ──

    [Fact]
    public void Owner_ACompletionDateWithAnotherStatus_IsRefused()
    {
        var act = () => EventStateColumns.Status(EventStatusCode.Open, new DateOnly(2026, 12, 1));

        act.Should().Throw<ArgumentOutOfRangeException>("a completion date is written only with a move to Completed");
    }

    [Fact]
    public void Owner_AStatusOutsideTheLiveSet_IsRefused_AndAReassignNamesNoStatecode()
    {
        var act = () => EventStateColumns.Status(42);
        act.Should().Throw<ArgumentOutOfRangeException>();

        var body = new Dictionary<string, object?>();
        EventStateColumns.AddReassignedStatus(body);
        body.Should().BeEquivalentTo(new Dictionary<string, object?> { [EventStateColumns.StatusCode] = EventStatusCode.Reassigned });
    }

    [Fact]
    public void Owner_AnEventOpenedAgain_IsOpen_WithNoCompletionDate_AndTheNewDueDate()
    {
        var body = new Dictionary<string, object?>();
        EventStateColumns.AddOpenedAgain(body, new DateOnly(2026, 12, 9), new DateTimeOffset(2026, 12, 9, 10, 0, 5, TimeSpan.FromHours(-5)));

        body.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [EventStateColumns.StatusCode] = EventStatusCode.Open,
            [EventStateColumns.StateCode] = EventStatusCode.StateActive,
            [EventStateColumns.CompletedDate] = null,
            [EventStateColumns.DueDate] = "2026-12-09",
            [EventStateColumns.RescheduledDate] = "2026-12-09T15:00:05Z",
            [EventStateColumns.RescheduledByBind] = null,
        });
    }

    [Fact]
    public void Owner_ClearingTheDueDate_StillStampsTheReschedule_AndAnEmptyContactIsLeftOut()
    {
        var body = new Dictionary<string, object?>();
        EventStateColumns.AddDueDate(body, null, Guid.Empty, new DateTimeOffset(2026, 12, 9, 10, 0, 5, TimeSpan.FromHours(-5)));

        body.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [EventStateColumns.DueDate] = null,
            [EventStateColumns.RescheduledDate] = "2026-12-09T15:00:05Z",
        });
    }
}
