using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411e, owner decision 2026-12-14 ("never orphan a task") and uac-r2's conditions: when no slot assignee of a
/// missed Task is ELIGIBLE (none, or every one refused for good), the notice goes to the Assigned Paralegal 1 of the Task's source Action's
/// record, through the same delivery gates (the access check on the TASK), under the same row id of (Task, due date, recipient). An
/// assignee dropped by a fault never triggers it. Must-fire and must-not-fire.
/// </summary>
public sealed class MissFallbackTests
{
    private static readonly DateTimeOffset Now = MissSweepServiceTests.NewYorkFiveAfterMidnight;
    private static readonly DateOnly Due = new(2027, 3, 1);

    /// <summary>E-3: the miss's first attempt (the first run, <see cref="Now"/>, 2027-03-02 in New York), and the first run that is final after it.</summary>
    private static readonly DateOnly FirstAttempt = new(2027, 3, 2);
    private static readonly DateTimeOffset TwoDaysAfterTheFirstAttempt = Now.AddDays(2);

    private readonly MissWorld _world = new() { Paralegal = MissWorld.ParalegalContact };

    [Fact(DisplayName = "411e (must fire): no assignee: the paralegal is told about the Task only, checked on the Task, counted; the Task is marked")]
    public async Task NoAssignee_TellsTheParalegal()
    {
        var task = _world.AddTask(Due);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Marked.Should().Be(1);
        run.Counts.Should().Equal(new Dictionary<string, int> { [MissNotifier.NoAssigneeCode] = 1, [MissNotifier.FallbackCode] = 1 });
        _world.Outbox.Select(o => o.Id).Should().Equal(RowOf(task.Id, MissWorld.UserP));
        _world.AccessAsked.Should().Equal([(MissWorld.UserP, "sprk_event", task.Id)], "the paralegal's check is asked on the TASK, not the matter");
        _world.RoleReads.Should().Equal([("sprk_event", MissWorld.SourceAction), ("sprk_matter", MissWorld.Matter)]);
        using var json = JsonDocument.Parse(_world.Outbox[0].GetAttributeValue<string>("sprk_envelope"));
        json.RootElement.GetProperty("regardingRecordType").GetString().Should().Be("sprk_event");
        json.RootElement.GetProperty("regardingRecordId").GetString().Should().Be(task.Id.ToString("D"), "the envelope still names only the Task");
        _world.Journal.Should().Equal("lookup", "external", "access", "outbox", "ping", "mark");
    }

    [Fact(DisplayName = "411e (must fire): every assignee refused by the access check: the paralegal is told")]
    public async Task ARefusedAssignee_FallsBackToTheParalegal()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.AccessRefused] = 1, [MissNotifier.FallbackCode] = 1 });
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserP);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411e (must fire): an assignee flagged external is refused for good: the paralegal is told")]
    public async Task AnExternalAssignee_FallsBackToTheParalegal()
    {
        _world.Assign(_world.AddTask(Due), MissWorld.ContactA);
        _world.ExternalUsers.Add(MissWorld.UserA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.RecipientExternal] = 1, [MissNotifier.FallbackCode] = 1 });
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "411e (must not fire): an eligible assignee is told; no fallback, no role read")]
    public async Task AnEligibleAssignee_NoFallback()
    {
        _world.Assign(_world.AddTask(Due), MissWorld.ContactA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().BeEmpty();
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserA);
    }

    [Fact(DisplayName = "411e (must not fire): an assignee dropped by a fault (check not made) is retried, never replaced by the paralegal")]
    public async Task ATransientDrop_IsRetried_NotFallenBack()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.NoticeRetryCode] = 1 });
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "411e (must not fire): on the final delivery a fault-dropped assignee is a counted drop and still no fallback")]
    public async Task ATransientDrop_OnTheFinalDelivery_NoFallback()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;

        _world.FirstAttemptOn(task.Id, Due, FirstAttempt);

        var run = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.AccessUnverified] = 1 });
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411e (must fire): a paralegal without Read on the Task is dropped, coded and counted; the Task is marked")]
    public async Task AParalegalWithoutRead_IsDropped()
    {
        var task = _world.AddTask(Due);
        _world.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [NotifyHandler.Codes.AccessRefused] = 1,
            [MissNotifier.FallbackIneligibleCode] = 1,
        });
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411e (must fire): a paralegal flagged external is skipped before the access check, coded and counted")]
    public async Task AnExternalParalegal_IsSkipped()
    {
        _world.AddTask(Due);
        _world.ExternalUsers.Add(MissWorld.UserP);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [NotifyHandler.Codes.RecipientExternal] = 1,
            [MissNotifier.FallbackIneligibleCode] = 1,
        });
        _world.AccessAsked.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411e (must fire): no paralegal on the matter is a coded, counted drop")]
    public async Task NoParalegal_IsACountedDrop()
    {
        _world.Paralegal = null;
        _world.AddTask(Due);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [MissNotifier.FallbackUnresolvedCode] = 1,
        });
        run.Marked.Should().Be(1);
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411e (must fire): a verified Task whose link to its source Action is not the engine's has no fallback, and no role is read")]
    public async Task ATaskNotLinkedByTheEngine_HasNoFallback()
    {
        var task = _world.AddTask(Due);
        task[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.Parse("41100000-0000-4000-8000-0000000a0bad"));
        task.Sealed(); // this path's own check refuses the link, not the seal

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [MissNotifier.FallbackUnresolvedCode] = 1,
            // Task 411c-2: nor is a TaskMissed Action recorded for it (not the engine's link).
            [TaskMissedCodes.StampMismatch] = 1,
        });
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "405h (must fire): a Task whose source Action was deleted (Dataverse empties the link) is not verified: no miss notice, no fallback, no mark; a person is shown it once, and its assignee is told that it could not be verified")]
    public async Task ATaskWhoseSourceActionWasDeleted_IsShownToAPerson()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        task[EngineEventColumns.SourceAction] = null;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissDecision.TaskUnprovenCode] = 1 });
        _world.Runs.Runs.Should().ContainSingle();
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Select(o => o.Id).Should().Equal(NotifyHandler.OutboxRowIdFor(MissNotifier.UnverifiedKeyOf(task.Id), MissWorld.UserA));
        _world.MissedActions.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "411e (must fire): a fallback read fault is retried before the final delivery, then a coded drop on it")]
    public async Task AFallbackReadFault_IsRetried_ThenDropped()
    {
        var task = _world.AddTask(Due);
        _world.FailRoleRead = true;

        var first = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        first.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.NoticeRetryCode] = 1 });
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);

        var final = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-2", CancellationToken.None);

        final.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [MissNotifier.FallbackUnreadableCode] = 1,
        });
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411e (must fire): a paralegal who is also a refused assignee is not asked twice: a coded fallback drop")]
    public async Task AParalegalWhoIsARefusedAssignee_IsNotAskedTwice()
    {
        _world.Assign(_world.AddTask(Due), MissWorld.ParalegalContact);
        _world.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [NotifyHandler.Codes.AccessRefused] = 1,
            [MissNotifier.FallbackCode] = 1,
            [MissNotifier.FallbackIneligibleCode] = 1,
        });
        _world.AccessAsked.Should().ContainSingle();
    }

    [Fact(DisplayName = "411e (must fire): a later run that finds the paralegal as an eligible assignee does not notify that person twice")]
    public async Task ALaterRun_DoesNotDoubleUp()
    {
        var task = _world.AddTask(Due);
        _world.ChangeBeforeWrite = task.Id;

        var first = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);
        first.Counts.Should().ContainKey(MissSweepService.WriteConflictCode);
        _world.Outbox.Select(o => o.Id).Should().Equal(RowOf(task.Id, MissWorld.UserP));

        _world.Assign(_world.Rows[task.Id], MissWorld.ParalegalContact);
        var second = await _world.Sweep(Now.AddMinutes(15)).RunAsync("corr-2", CancellationToken.None);

        second.Marked.Should().Be(1);
        _world.Outbox.Should().ContainSingle("the row id of (Task, due date, recipient) is the same for an assignee and the fallback");
        _world.Pings.Should().ContainSingle();
    }

    [Fact(DisplayName = "411e: the fallback role is the notice-group fallback's role, Assigned Paralegal 1 in 421's closed map")]
    public void TheFallbackRole_IsTheNoticeGroupFallbacksRole()
    {
        MissNotifier.FallbackRole.Should().Be(NoticeGroups.FallbackRole);
        TaskAssigneeRoles.ColumnByRole[MissNotifier.FallbackRole].Should().Be("sprk_assignedparalegal1");
    }

    // ── uac-r2 411e F2: a paralegal dropped by a FAULT on the final delivery is fallback_unreadable, never fallback_ineligible ────────────────

    [Fact(DisplayName = "411e F2 (must fire): a paralegal whose access check cannot be made, on the final delivery, is fallback_unreadable")]
    public async Task AParalegalAccessFault_OnTheFinalDelivery_IsUnreadable()
    {
        var task = _world.AddTask(Due);
        _world.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Unverified;

        _world.FirstAttemptOn(task.Id, Due, FirstAttempt);

        var run = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [NotifyHandler.Codes.AccessUnverified] = 1,
            [MissNotifier.FallbackUnreadableCode] = 1,
        });
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411e F2 (must fire): a paralegal whose outbox write fails, on the final delivery, is fallback_unreadable")]
    public async Task AParalegalOutboxFault_OnTheFinalDelivery_IsUnreadable()
    {
        var task = _world.AddTask(Due);
        _world.OutboxFaults.Add(MissWorld.UserP);

        _world.FirstAttemptOn(task.Id, Due, FirstAttempt);

        var run = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [NotifyHandler.Codes.OutboxWriteFailed] = 1,
            [MissNotifier.FallbackUnreadableCode] = 1,
        });
        _world.Pings.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    // ── uac-r2 411e ruling (b): an identity-read fault on the miss path is a fault, not a settled "external" ────────────────────────────────

    [Fact(DisplayName = "411e (b) (must fire): an assignee whose external read throws is retried before the final delivery: the Task stays open, no fallback")]
    public async Task AnIdentityFault_IsRetried_NotFallenBack()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.ExternalReadFaults.Add(MissWorld.UserA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.NoticeRetryCode] = 1 });
        _world.Journal.Should().NotContain("access", "the skip stays before the access check");
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "411e (b) (must fire): on the final delivery an identity fault is a non-settled drop (fail closed) and still no fallback")]
    public async Task AnIdentityFault_OnTheFinalDelivery_IsANonSettledDrop()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.ExternalReadFaults.Add(MissWorld.UserA);

        _world.FirstAttemptOn(task.Id, Due, FirstAttempt);

        var run = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.RecipientExternalUnverified] = 1 });
        MissNotifier.IsSettledRefusal(NotifyHandler.Codes.RecipientExternalUnverified).Should().BeFalse();
        _world.Journal.Should().NotContain("access");
        _world.RoleReads.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411e (b) (must fire): a paralegal whose external read throws, on the final delivery, is fallback_unreadable")]
    public async Task AParalegalIdentityFault_OnTheFinalDelivery_IsUnreadable()
    {
        var task = _world.AddTask(Due);
        _world.ExternalReadFaults.Add(MissWorld.UserP);

        _world.FirstAttemptOn(task.Id, Due, FirstAttempt);

        var run = await _world.Sweep(TwoDaysAfterTheFirstAttempt).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [NotifyHandler.Codes.RecipientExternalUnverified] = 1,
            [MissNotifier.FallbackUnreadableCode] = 1,
        });
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411e (b) (must not fire): an assignee the read answers external is still a settled refusal: the paralegal is told")]
    public async Task AnAnsweredExternal_IsStillSettled()
    {
        _world.Assign(_world.AddTask(Due), MissWorld.ContactA);
        _world.ExternalUsers.Add(MissWorld.UserA);

        var run = await _world.Sweep(Now.AddDays(1)).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.RecipientExternal] = 1, [MissNotifier.FallbackCode] = 1 });
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserP);
    }

    // ── uac-r2 411e F3: the sweep reads every column the K3 link check needs ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "411e F3: the sweep's query reads every column of the engine-Task origin check (the source Action, the intent key)")]
    public void TheQuery_ReadsTheOriginColumns() =>
        MissQuery.Columns.Should().Contain(EngineTaskOrigin.TaskColumns, "a dropped column would make every fallback fallback_unresolved");

    private static Guid RowOf(Guid task, Guid user) => NotifyHandler.OutboxRowIdFor(MissNotifier.IntentKeyOf(task, Due), user);
}
