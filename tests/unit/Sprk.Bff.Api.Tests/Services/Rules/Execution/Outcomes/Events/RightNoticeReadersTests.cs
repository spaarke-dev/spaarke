using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.RightNoticeSamples;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: the readers that look a Task's rule or member up in a release, or ask which period, group or held item it is, and could
/// act on a notice on a right. Each leaves it alone. Recalculation, undo, the miss sweep and the close have their own tests; the list of every reader is in
/// the project's note on this task.
/// </summary>
public sealed class RightNoticeReadersTests
{
    private static readonly DateOnly Due = new(2027, 3, 11);

    [Fact(DisplayName = "405d: the reminder sweep finds no rule for a notice, so it queues no reminder; that is counted, never a fault")]
    public async Task Reminders_NoneForANotice()
    {
        var world = new ReminderWorld();
        world.SetReminders(("P7D", ParametersDelivery.InApp, "assignedAttorney1"));
        var notice = world.AddTask(Due).AsNotice(Open);
        world.Base.Assign(notice, MissWorld.ContactA);

        var run = await world.SweepAsync(new DateTimeOffset(2027, 3, 4, 17, 0, 0, TimeSpan.Zero));

        run.Counts.Should().Contain(ReminderPlanner.RuleUnresolvedCode, 1);
        (run.Queued, run.Failed).Should().Be((0, 0));
        world.Told.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d: a notice is confirmed from the start, so a person's confirmation of it answers that and writes nothing")]
    public async Task Confirm_WritesNothing()
    {
        var rig = new ClosureTestRig { NoticeKinds = Kinds };
        rig.Rows[ClosureTestRig.HeldItem] = ClosureTestRig.RenewalTask(ClosureTestRig.HeldItem).AsNotice(Open);

        var result = await rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), rig.Caller(), CancellationToken.None);

        result.Value!.Repeated.Should().BeTrue();
        rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: a notice is no held date change: accepting it is refused and nothing is written")]
    public async Task Accept_RefusesANotice()
    {
        var world = new RecalculationWorld();
        var plan = RecalculationWorld.Plan(RecalculationWorld.Release1,
            RecalculationWorld.TaskIntent("m1", 1, new NodaTime.LocalDate(2027, 3, 1), new NodaTime.LocalDate(2027, 6, 1)),
            RecalculationWorld.TaskIntent("m2", 1, new NodaTime.LocalDate(2027, 3, 1), new NodaTime.LocalDate(2027, 6, 1)));
        await world.EvaluateAsync(plan, Guid.Parse("405d0000-0000-4000-8000-00000000a11c"), RecalculationWorld.Release1);
        var target = world.TaskOf("m1").Id;
        var notice = world.Rows[world.TaskOf("m2").Id].AsNotice(Open);

        var result = await world.Accept().AcceptAsync(notice.Id, target, RecalculationWorld.Person, notice.RowVersion, CancellationToken.None);

        result.Outcome.ToString().Should().Be("Refused");
        world.Updates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d: a notice is no Task of a renewal period, whatever its subject, so nothing that reads a period's Tasks takes it for one")]
    [InlineData("3")]
    [InlineData("period-3")]
    [InlineData("3.due")]
    public void Periods_NeverANotice(string subject)
    {
        var member = Member(Open, subject);

        RenewalTaskMember.TaskPeriodOf(member).Should().BeNull();
        RenewalTaskMember.DueOrGracePeriodOf(member).Should().BeNull();
        RenewalTaskMember.ClaimPeriodOf(member).Should().BeNull();
    }
}
