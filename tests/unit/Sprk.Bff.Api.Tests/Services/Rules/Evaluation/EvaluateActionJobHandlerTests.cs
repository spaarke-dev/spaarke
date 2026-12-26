using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>spaarke-rules-engine-r1 task 401: the rules.evaluate job and its run record, over the real committed release and golden facts.</summary>
public class EvaluateActionJobHandlerTests
{
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EvaluateActionPayload PayloadFor(string fixture = "patent-us-continuation", string? passKey = null, string? asOf = null) =>
        new(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(fixture), null, passKey, asOf);

    [Fact]
    public async Task Run_for_an_action_with_no_matching_rule_is_Completed_with_the_plan_hash()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Rows.Runs.Should().ContainSingle().Subject;
        row.GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.Completed);
        row.GetAttributeValue<OptionSetValue>(RunRecorder.JobTypeColumn).Value.Should().Be((int)ProcessingJobType.RulesEvaluation);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Completed);
        state.PlanHash.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
        state.PlanStored.Should().BeTrue();
        state.Plan.Should().NotBeNull();
        state.ReleaseId.Should().NotBeNullOrEmpty();
        state.ReleaseContentHash.Should().NotBeNullOrEmpty();
        state.SettingsVersion.Should().Be(EvaluateActionJobHandler.UnversionedSettings);
        state.EngineVersion.Should().NotBeNullOrEmpty();
        state.FactSource.Should().Be(nameof(FactSource.Fixture));
        state.Execution!.State.Should().Be(EvaluateActionJobHandler.NothingToExecute);
        rig.Executor.Requests.Should().BeEmpty("a plan with no intent has nothing to execute");
    }

    [Fact]
    public async Task Stored_plan_hash_and_canonical_json_match_PlanJson_of_the_same_plan()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull("the committed release plans at least one intent for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = PayloadFor(found.Value.Fixture);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        var request = rig.Executor.Requests.Should().ContainSingle().Subject;
        request.Caller!.Kind.Should().Be(FactCallerKind.BackgroundSystem);
        request.RunId.Should().Be(EvaluationRig.RunId(payload));
        request.Plan.Intents.Should().NotBeEmpty();
        var state = rig.StoredState(request.RunId);
        state.PlanHash.Should().Be(PlanJson.Hash(request.Plan));
        state.Plan!.Value.GetRawText().Should().Be(System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(request.Plan)));
        request.ReleaseId.Should().Be(state.ReleaseId);
        request.CorrelationId.Should().Be("corr-401");
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
    }

    [Fact]
    public async Task Retry_of_a_completed_run_makes_no_second_record_and_no_second_hand_off()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = PayloadFor(found.Value.Fixture);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        var creates = rig.Rows.Creates;
        var before = rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn);
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Runs.Should().ContainSingle();
        rig.Rows.Creates.Should().Be(creates);
        rig.Executor.Requests.Should().ContainSingle("a completed run is not evaluated or executed again");
        rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(before);
    }

    [Fact(DisplayName = "uac-r2 pre-master route pass: a background evaluate run never carries the interactive preview's caller_scoped_facts diagnostic")]
    public async Task A_background_run_has_no_caller_scoped_notice()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Diagnostics.Any(d => d.Kind == PlanDiagnosticKind.MissingFact));
        found.Should().NotBeNull();
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = PayloadFor(found.Value.Fixture);

        await rig.RunAsync(payload);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Diagnostics.Should().NotBeNullOrEmpty("the run has its own diagnostics, so the assertion is not over an empty list");
        state.Diagnostics.Should().NotContain(d => d.Kind == Sprk.Bff.Api.Services.Rules.Interactive.InteractiveCodes.CallerScopedFactsKind);
        System.Text.Json.JsonSerializer.Serialize(state).Should().NotContain(Sprk.Bff.Api.Services.Rules.Interactive.InteractiveCodes.CallerScopedFacts);
    }

    [Fact]
    public async Task Missing_facts_complete_with_diagnostics_stored_and_no_exception()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Diagnostics.Any(d => d.Kind == PlanDiagnosticKind.MissingFact));
        found.Should().NotBeNull("a fixture with null facts and a real trigger plans a missing-fact diagnostic");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = PayloadFor(found.Value.Fixture);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        state.Diagnostics.Should().Contain(d => d.Kind == nameof(PlanDiagnosticKind.MissingFact) && d.Severity == RunDiagnosticSeverity.Review);
        state.Diagnostics!.First(d => d.Kind == nameof(PlanDiagnosticKind.MissingFact)).MissingFacts.Should().NotBeEmpty();
        state.PlanHash.Should().NotBeNull();
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task Payload_and_stored_columns_carry_ids_only_never_fact_values()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();
        var job = rig.JobFor(payload);

        var serialized = job.Payload!.RootElement.GetRawText();
        using var parsed = JsonDocument.Parse(serialized);
        parsed.RootElement.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo("actionEventId", "rightId", "familyId", "passKey", "asOfDate");
        var factDocument = RulesFactTestSupport.Document("patent-us-continuation").GetRawText();
        foreach (var value in FactStrings(RulesFactTestSupport.Document("patent-us-continuation")).Where(v => v.Length > 5 && v != payload.RightId.ToString()))
        {
            serialized.Should().NotContain(value);
        }

        factDocument.Should().NotBeEmpty();
        (await rig.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        var stored = rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.PayloadColumn);
        using var storedPayload = JsonDocument.Parse(stored);
        storedPayload.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("actionEventId", "rightId", "familyId", "passKey");
    }

    [Fact]
    public async Task Facts_that_cannot_be_read_complete_with_a_facts_unavailable_diagnostic_and_no_plan()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Facts = new StubFactResolver(_ => FactResolution.NotFound);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        state.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.FactsUnavailableKind);
        state.PlanHash.Should().BeNull();
        state.Plan.Should().BeNull();
    }

    [Fact]
    public async Task Facts_are_read_as_the_background_caller_with_the_action_id()
    {
        var rig = await EvaluationRig.CreateAsync();
        var stub = new StubFactResolver(_ => FactResolution.NotFound);
        rig.Facts = stub;
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);

        await rig.RunAsync(PayloadFor());

        var request = stub.Requests.Should().ContainSingle().Subject;
        request.Caller.Kind.Should().Be(FactCallerKind.BackgroundSystem);
        request.ActionId.Should().Be(EvaluationRig.ActionId.ToString("D"));
    }

    [Fact]
    public async Task Evaluation_receives_the_release_catalog()
    {
        var rig = await EvaluationRig.CreateAsync();
        var load = await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        load.Index!.Content.Catalog.Should().NotBeNull("the catalog is what the handler passes as EvaluationContext.Catalog");
        // The source is the guard: a handler that drops Catalog makes the evaluator skip the milestone overlay silently.
        var source = File.ReadAllText(FindFile("Services/Rules/Evaluation/EvaluateActionJobHandler.cs"));
        source.Should().Contain("Catalog = content.Catalog");
    }

    [Fact]
    public async Task Action_that_does_not_exist_is_poisoned_and_writes_no_run()
    {
        var rig = await EvaluationRig.CreateAsync();

        var outcome = await rig.RunAsync(PayloadFor());

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Rows.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task Action_without_a_type_or_date_fails_the_run_terminally()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, null, null);
        var payload = PayloadFor();

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("rules.action.incomplete");
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.Failed);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"actionEventId\":\"00000000-0000-0000-0000-000000000000\",\"rightId\":\"a0000000-0000-4000-8000-000000000401\"}")]
    [InlineData("{\"actionEventId\":\"a0000000-0000-4000-8000-000000000401\",\"rightId\":\"a0000000-0000-4000-8000-000000000402\",\"passKey\":\"bad key!\"}")]
    [InlineData("{\"actionEventId\":\"a0000000-0000-4000-8000-000000000401\",\"rightId\":\"a0000000-0000-4000-8000-000000000402\",\"asOfDate\":\"12/09/2026\"}")]
    [InlineData("[1,2]")]
    public async Task Unreadable_payload_is_poisoned(string payload)
    {
        var rig = await EvaluationRig.CreateAsync();
        var job = EvaluationRig.Job(PayloadFor());
        job.Payload = JsonDocument.Parse(payload);

        var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Rows.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task No_applied_release_is_retried_then_failed_on_the_final_delivery()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();
        var runId = EvaluationRig.RunId(payload);

        (await rig.RunAsync(payload, deliveryCount: 1)).Status.Should().Be(JobStatus.Failed);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.InProgress);
        rig.StoredState(runId).ErrorCode.Should().Be("rules.release.none");
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.InProgress);

        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Failed);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.Failed);
        rig.Rows.Runs.Should().ContainSingle();
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.Failed);
    }

    [Theory]
    [MemberData(nameof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases.Kinds), MemberType = typeof(Spaarke.Rules.Tests.Bundles.UnknownMarkerCases))]
    public async Task A_release_with_a_marker_runs_no_evaluation_and_the_run_names_the_code(string kind)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Store.ReplaceStored(Store.RulesReleaseFiles.WithMarker(kind).Release);
        rig.Rows.AddAction(EvaluationRig.ActionId, "US.PAT.OA.NONFINAL.MAILED", BaseDate);
        var payload = PayloadFor();

        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Failed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("rules.release.unknown_marker");
        state.PlanStored.Should().BeFalse();
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_run_is_taken_up_again_on_the_same_row_and_completes()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();
        await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount);
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.Failed);

        (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Runs.Should().ContainSingle();
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Completed);
        state.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Retry_keeps_the_as_of_and_instant_of_the_first_delivery()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = PayloadFor();
        await rig.RunAsync(payload);
        var first = rig.StoredState(EvaluationRig.RunId(payload));

        rig.Time.Advance(TimeSpan.FromDays(3));
        (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        await rig.RunAsync(payload, deliveryCount: 2);

        var second = rig.StoredState(EvaluationRig.RunId(payload));
        second.AsOf.Should().Be(first.AsOf);
        second.EvaluatedAt.Should().Be(first.EvaluatedAt);
    }

    [Fact]
    public async Task Owner_refusal_writes_no_run_and_retries_the_delivery()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no owner");
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);

        var outcome = await rig.RunAsync(PayloadFor());

        outcome.Status.Should().Be(JobStatus.Failed);
        rig.Rows.Runs.Should().BeEmpty();
        rig.Rows.Creates.Should().Be(0);
    }

    [Fact]
    public async Task Run_is_owned_over_its_action_through_the_resolver_and_records_no_person()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        RecordOwnershipContext? asked = null;
        rig.Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback((RecordOwnershipContext c, CancellationToken _) => asked = c)
            .ReturnsAsync(RecordOwnerResolution.Owned(EvaluationRig.TeamId));

        await rig.RunAsync(PayloadFor());

        var row = rig.Rows.Runs.Single();
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(EvaluationRig.TeamId);
        row.Contains("sprk_initiatedby").Should().BeFalse("no person started a rules run");
        asked!.TargetEntityLogicalName.Should().Be(RunRecorder.ActionEntity);
        asked.TargetRecordId.Should().Be(EvaluationRig.ActionId);
        asked.RequestedBy.Should().BeNull("no person started the chain");
    }

    [Fact]
    public async Task Run_of_an_unfiled_action_keeps_the_creator_and_is_still_written()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.OwnerAnswer = RecordOwnerResolution.Unchanged("unfiled");
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);

        (await rig.RunAsync(PayloadFor())).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Runs.Single().Contains("ownerid").Should().BeFalse();
    }

    [Fact]
    public async Task Executor_failure_fails_the_delivery_and_keeps_the_plan_on_the_run()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        rig.Executor.Throws = new InvalidOperationException("secret fact text 12345");
        var payload = PayloadFor(found.Value.Fixture);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().NotContain("secret");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed));
        state.PlanHash.Should().NotBeNull();
        state.Status.Should().Be(RulesRunStatus.InProgress);
    }

    [Fact]
    public async Task Null_executor_records_NotExecuted_and_keeps_the_plan()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var provider = new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service)).AddSingleton(rig.Recorder).AddSingleton(rig.Store.Store).AddSingleton(rig.Facts)
            .AddSingleton<IPlanExecutor, NullPlanExecutor>().BuildServiceProvider();
        var payload = PayloadFor(found.Value.Fixture);

        var outcome = await rig.Handler(provider).ProcessAsync(rig.JobFor(payload), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Execution.Should().Be(new RunExecution(nameof(PlanExecutionState.NotExecuted), NullPlanExecutor.NoExecutorCode));
        state.PlanStored.Should().BeTrue();
    }

    [Fact]
    public void Handler_construction_resolves_nothing_heavy()
    {
        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        var handler = new EvaluateActionJobHandler(provider.Object, TimeProvider.System, NullLogger<EvaluateActionJobHandler>.Instance);

        handler.JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        provider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Fact_resolver_that_cannot_be_built_fails_the_run_not_the_handler_construction()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var provider = new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service)).AddSingleton(rig.Recorder).AddSingleton(rig.Store.Store)
            .AddSingleton<IFactResolver>(_ => throw new InvalidOperationException("not Development"))
            .BuildServiceProvider();
        var payload = PayloadFor();

        var outcome = await rig.Handler(provider).ProcessAsync(rig.JobFor(payload), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be("rules.facts.not_configured");
    }

    [Fact]
    public void Job_is_keyed_on_the_run_and_a_given_pass_gives_another_run()
    {
        var a = EvaluateActionJobHandler.CreateJob(PayloadFor(), "c");
        var again = EvaluateActionJobHandler.CreateJob(PayloadFor(), "c");
        var other = EvaluateActionJobHandler.CreateJob(PayloadFor(passKey: "recalc-2"), "c");

        a.IdempotencyKey.Should().Be(again.IdempotencyKey).And.NotBe(other.IdempotencyKey);
        a.IdempotencyKey.Length.Should().BeLessThanOrEqualTo(64);
        a.JobType.Should().Be("rules.evaluate");
    }

    private static IEnumerable<string> FactStrings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => FactStrings(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(FactStrings),
        _ => [],
    };

    private static string FindFile(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "server", "api", "Sprk.Bff.Api", relative);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(relative);
    }
}
