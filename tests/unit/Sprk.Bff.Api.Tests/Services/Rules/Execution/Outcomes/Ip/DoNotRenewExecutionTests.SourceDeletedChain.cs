using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405h (uac-r2, 2026-12-23), the two periods after a paid one, step by step and each from what the step before it stored: the real evaluation job, the
/// real <see cref="ClosureService"/> with production's right source and IP's real outcome entry, and the real completion intake. One table of
/// <c>sprk_event</c> rows, one of closure records and one of renewal rows, under one application id.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string ThirdDueMember = "period:3/due";

    /// <summary>
    /// Runs the two periods after paid period 1 from <paramref name="completion"/>, its completion Action as a create stored it, and the job that create
    /// submitted. Period 2 is paid by a person who closes its Task (<paramref name="closedByAPerson"/>), or by another channel, and is raised by IP either way.
    /// Gives what each step answered. With <paramref name="mistake"/> (task 405an) the raise of the other channel never came: a person states that period 2 was closed by
    /// mistake and then records that it was paid, each through the real correction intake.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> TheTwoPeriodsAfterAsync(
        Entity completion, JobContract submitted, bool closedByAPerson, bool mistake = false)
    {
        var test = new DoNotRenewExecutionTests();
        var world = test._world;
        var steps = new List<string>();
        var path = await JobPath.CreateAsync(test, doNotRenew: false, realInputs: true);
        await test.RaiseOnlyAsync(Ordinary(Plan(await ContentAsync())));
        test.Finish("paid");
        path.ChangeFacts = (_, facts) => PaidUpTo(1, facts);

        var events = path.Rig.Rows;
        events.Identity = App;
        world.Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => events.Service.RetrieveAsync(table, id, columns, ct));
        completion[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App);
        completion["versionnumber"] = 1L;
        events.Rows[completion.Id] = completion;
        events.Versions[completion.Id] = 1;

        var options = Options.Create(new IpRenewalsOptions { Enabled = true });
        var close = CloseRig(world, path, options);
        close.Rows[completion.Id] = completion;
        var content = (await path.Rig.Store.Store.LoadCurrentAsync(
            EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!.Content;
        path.Rig.Time.SetUtcNow(new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero));

        // Period 1's completion Action plans period 2.
        await EvaluateAsync("period 1", submitted);

        // Period 2 is paid: by the person who closes its Task, or by another channel.
        if (closedByAPerson)
        {
            await CloseAsync(SecondDueMember);
        }
        else
        {
            var renewal = world.RenewalOf(2);
            renewal[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
            renewal["sprk_paidon"] = new DateTime(2027, 1, 15);
        }

        // IP raises it.
        var actions = new CompletionActionEnqueuer(close.Dataverse.Object, world, close.Jobs.Object,
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), TrustedRightTestSupport.Over(close.Dataverse.Object),
            new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(close.Dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance)
        {
            ReleaseSource = (_, _) => Task.FromResult(new ReleaseContentRead(ReleaseContentState.Found, content)),
        };
        var intake = new IpRenewalCompletionIntake(close.Dataverse.Object, close.Writer(), actions, MistakeRecords.None(), RightNoticeSamples.EndsOnly(close.Dataverse.Object, close.Writer()), options, NullLogger<IpRenewalCompletionIntake>.Instance);
        if (mistake)
        {
            await CorrectPeriodTwoAsync();
        }
        else
        {
            var raised = await intake.RaiseAsync(
                new IpRenewalCompletion("1.6.0", IpRenewalRowId.RowIdOf(Right, null, 2), Right, null, 2, IpRenewalOutcomeKind.Completed, "PAID", new LocalDate(2027, 1, 15),
                    "USER", null, Instant.FromUtc(2027, 1, 20, 12, 0)), "corr-405h", CancellationToken.None);
            steps.Add($"raise period 2: {raised.Code ?? raised.State.ToString()}");
        }

        steps.Add($"{SecondDueMember} is {StatusOf(SecondDueMember)}");
        Share();

        // Its one completion Action plans period 3, whose Task a person closes.
        path.ChangeFacts = (_, facts) => PaidUpTo(2, facts);
        await EvaluateAsync("period 2", close.Submitted.Single());
        await CloseAsync(ThirdDueMember);
        steps.Add($"{ThirdDueMember} is {StatusOf(ThirdDueMember)}");
        steps.Add($"completion Actions of period 3: {world.Rows.Values.Count(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == CompletionActionKey.For(Right, FeePaid, 3))}");
        return steps;

        async Task CorrectPeriodTwoAsync()
        {
            close.Dataverse.Setup(d => d.RetrieveAsync("sprk_ipright", Right, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Entity("sprk_ipright", Right));
            var renewal = world.RenewalOf(2);
            renewal[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);
            renewal[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2027, 1, 18, 14, 30, 0, DateTimeKind.Utc);
            var records = new MistakeRecords(() => [renewal]);
            var notices = RightNoticeSamples.EndsOnly(close.Dataverse.Object, close.Writer());
            var correction = new IpRenewalCorrectionIntake(close.Dataverse.Object, records.Statements(), notices, actions,
                new IpRenewalCompletionIntake(close.Dataverse.Object, close.Writer(), actions, records.Statements(), notices, options, NullLogger<IpRenewalCompletionIntake>.Instance),
                options, path.Rig.Time, NullLogger<IpRenewalCorrectionIntake>.Instance);

            var statement = records.State(renewal, createdOn: "2027-01-19");
            var raise = new IpClosedByMistakeRaise("1.9.0", statement.RenewalId, Right, null, 2, statement.RecordId, StatementId: null, OutcomeCode: null,
                new DateOnly(2027, 1, 31), new DateOnly(2027, 7, 31), new DateTimeOffset(2027, 1, 19, 9, 0, 0, TimeSpan.Zero));
            var stated = await correction.RaiseAsync(raise, "corr-405an", CancellationToken.None);
            steps.Add($"state the mistake: {stated.Code ?? stated.State.ToString()}");

            var answer = records.Settle(renewal, statement, IpRenewalDecisionKey.OutcomePaid, at: "2027-01-20T10:00:00Z");
            var settled = await correction.RaiseAsync(
                raise with { DecisionRecordId = answer, StatementId = statement.RecordId, OutcomeCode = IpRenewalDecisionKey.OutcomePaid }, "corr-405an", CancellationToken.None);
            steps.Add($"record the true outcome: {settled.Code ?? settled.State.ToString()}, an Action: {settled.ActionEventId is not null}");
        }

        async Task EvaluateAsync(string whose, JobContract job)
        {
            var outcome = (await path.DeliverAsync(1, job)).Outcome;
            steps.Add($"evaluate {whose}: {outcome.ErrorMessage ?? outcome.Status.ToString()}");
            Share();
        }

        async Task CloseAsync(string member)
        {
            var task = world.Rows.Values.Single(r => MemberOf(r) == member);
            var closed = await close.Service(release: ClosureRelease.From(content), creator: world).CloseAsync(
                task.Id, new TaskCloseRequest(nameof(ContentCompletionOutcome.Completed), Right, new DateOnly(2027, 1, 20)), close.Caller(), bulk: false, "corr-405h", CancellationToken.None);
            steps.Add($"close {member}: {closed.Refusal?.ErrorCode ?? closed.Value!.Completion}");
            Share();
        }

        string StatusOf(string member) =>
            Choice(world.Rows.Values.Single(r => MemberOf(r) == member), EventStateColumns.StatusCode) is { } status && status == EventStatusCode.Completed ? "completed" : "not completed";

        // One table: every engine row the world holds is the closure rig's and the evaluation's row too.
        void Share()
        {
            foreach (var row in world.Rows.Values.Where(r => !events.Rows.ContainsKey(r.Id)))
            {
                AsRead(row, path.Rig.Time.GetUtcNow().UtcDateTime);
                events.Rows[row.Id] = close.Rows[row.Id] = row;
                events.Versions[row.Id] = 1;
            }
        }
    }

    /// <summary>The closure rig over the world's application id and IP's rows there; W5 asks the real confirmation, over the rig's Tasks and closure records.</summary>
    private static ClosureTestRig CloseRig(World world, JobPath path, IOptions<IpRenewalsOptions> options)
    {
        var close = new ClosureTestRig { OtherTables = q => world.Entities.Object.RetrieveMultipleAsync(q, CancellationToken.None).GetAwaiter().GetResult() };
        close.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        close.Dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == RunRecorder.RunEntity), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                row["createdby"] = row["modifiedby"] = new EntityReference("systemuser", App);
                row.RowVersion = "1";
                close.ConfirmRuns.Add(row.Id, row);
                return row.Id;
            });
        close.Register = services => services.AddSingleton(options).AddSingleton<TimeProvider>(path.Rig.Time).AddSingleton(_ => MistakeRecords.None()).AddSingleton(_ => new IpRenewalDecisionWriter(
            world.Entities.Object, new ProcessLocalScheduledJobLease(),
            new EngineRenewalTaskConfirmation(close.Dataverse.Object, close.Runs(), options, NullLogger<EngineRenewalTaskConfirmation>.Instance),
            _ => throw new InvalidOperationException("the outcome entry reads no decision record"),
            (_, _) => throw new InvalidOperationException("the outcome entry writes no decision record"),
            Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, path.Rig.Time, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance));
        return close;
    }

    private static void PaidUpTo(int period, Dictionary<string, FactValue> facts)
    {
        PeriodOneIsPaid(facts);
        facts["asset.renewal.lastRecordedPeriod"] = facts["asset.renewal.lastPaidPeriod"] = FactValue.OfInteger(period);
    }
}
