using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Tasks 408b-1 and 405n together, from one evaluation through a person's close to the next: the close is the real <see cref="ClosureService"/> with
/// production's right source (<see cref="ClosureRight.Over"/>), over the closure rig. The two worlds share one table of <c>sprk_event</c> rows, the same row
/// objects under one application id, so what one step writes is what the next one reads.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string InstructionMember = "period:1/instruction";

    [Fact(DisplayName = "405n with 408b-1 must-fire (uac-r2 2026-12-23): with the renewal switch off, an engine renewal's due Task is closed as Completed by the real close, and the evaluation of the completion Action that close recorded gives no member of the period, instruction, due or grace, a second Task")]
    public async Task WhileTheSwitchIsOff_TheDueTasksRealClose_LeadsToNoSecondTask()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: false, release: WithInstructionAndGrace());
        var close = new RenewalClosureTestRig(enabled: false) { RenewalRow = null };
        var events = path.Rig.Rows;
        events.Identity = App;
        close.Rig.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _world.Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => events.Service.RetrieveAsync(table, id, columns, ct));

        // The grant is evaluated: the period gets its three Tasks.
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        var made = PeriodTasks();
        made.Select(MemberOf).Should().BeEquivalentTo([InstructionMember, DueMember, GraceMember], "the test's premise: this rule gives the period all three");
        var due = made.Single(r => MemberOf(r) == DueMember);
        Share();

        // A person closes the due Task as Completed.
        path.Rig.Time.SetUtcNow(new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero));
        var release = ClosureRelease.From((await path.Rig.Store.Store.LoadCurrentAsync(
            EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!.Content);
        var closed = await close.Rig.Service(release: release, creator: _world).CloseAsync(
            due.Id, new TaskCloseRequest(nameof(ContentCompletionOutcome.Completed), Right, new DateOnly(2027, 1, 15)), close.Rig.Caller(), bulk: false, "corr-405n", CancellationToken.None);

        closed.Value.Should().NotBeNull($"the close is answered {closed.Refusal?.ErrorCode}");
        closed.Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        Choice(due, EventStateColumns.StatusCode).Should().Be(EventStatusCode.Completed);
        (close.WriterAsked, _world.Renewals).Should().Be((0, 0), "the switch is off: IP is not told");
        var completion = _world.Rows.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == CompletionActionKey.For(Right, FeePaid, 1));
        completion.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(EvaluationRig.ActionId);
        Share();

        // The evaluation that close asked for.
        var job = close.Rig.Submitted.Should().ContainSingle().Subject;
        RenewalReleaseTestData.PayloadOf(job).ActionEventId.Should().Be(completion.Id);
        (await path.DeliverAsync(1, job)).Outcome.Status.Should().Be(JobStatus.Completed);

        var planned = path.Executed!.Intents.OfType<CreateTaskIntent>().Where(i => i.MemberKey.StartsWith("period:", StringComparison.Ordinal)).ToList();
        planned.Select(i => i.MemberKey).Should().BeEquivalentTo([InstructionMember, DueMember, GraceMember], "the test's premise: the same period is planned again");
        PeriodTasks().Should().BeEquivalentTo(made, o => o.WithoutStrictOrdering().Using<Entity>(c => c.Subject.Should().BeSameAs(c.Expectation)).WhenTypeIs<Entity>());
        Choice(due, EventStateColumns.StatusCode).Should().Be(EventStatusCode.Completed);
        foreach (var intent in planned)
        {
            var task = made.Single(r => MemberOf(r) == intent.MemberKey);
            intent.IntentId.Should().NotBe(task.GetAttributeValue<string>(EngineEventColumns.IntentKey), "another Action plans it, so its own claim is free");
            path.State.Execution!.Intents!.Single(i => i.IntentId == intent.IntentId).Should().Match<IntentOutcome>(i =>
                i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task.Id);
        }

        List<Entity> PeriodTasks() => _world.Rows.Values.Where(r => MemberOf(r) is InstructionMember or DueMember or GraceMember || MemberOf(r)?.StartsWith("period:2/", StringComparison.Ordinal) == true).ToList();

        // One table: every engine row the world holds is the closure rig's and the evaluation's row too, and the grant Action is the closure rig's.
        void Share()
        {
            foreach (var row in _world.Rows.Values.Where(r => !events.Rows.ContainsKey(r.Id)))
            {
                AsRead(row, path.Rig.Time.GetUtcNow().UtcDateTime);
                events.Rows[row.Id] = close.Rig.Rows[row.Id] = row;
                events.Versions[row.Id] = 1;
            }

            close.Rig.Rows[EvaluationRig.ActionId] = events.Rows[EvaluationRig.ActionId];
        }
    }

    /// <summary>A created row as Dataverse gives it back: its dates as dates, when it was created, and its version.</summary>
    private static void AsRead(Entity row, DateTime createdOn)
    {
        foreach (var (column, value) in row.Attributes.ToList())
        {
            if (value is string text && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                row[column] = date;
        }

        row[ClosureService.CreatedOnColumn] = createdOn;
        row["versionnumber"] = 1L;
        row.RowVersion = "1";
    }

    /// <summary>
    /// The committed release with an instruction Task and a grace Task on the fee's two rules, the grant's and the one after a payment. All three Tasks have
    /// one type, the only one the committed catalog has for the fee, so only the member tells them apart.
    /// </summary>
    private static (byte[] Bundle, byte[] Manifest) WithInstructionAndGrace() => RulesReleaseFiles.WithRules([RuleKey, RuleKey + "-NEXT"], rule =>
    {
        var cycle = rule["cycle"]!;
        cycle["grace"]!["asTier"] = true;
        cycle["instructionTaskType"] = "PAT.MAINT.FEE";
        cycle["instructionLead"] = "P1M";
        cycle["instructionCloseMode"] = "quick";
    });
}
