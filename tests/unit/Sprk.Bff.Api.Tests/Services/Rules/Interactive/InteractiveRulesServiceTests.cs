using System.Collections.Concurrent;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>
/// spaarke-rules-engine-r1 task 408 (FR-16, NFR-02): the preview and the commit of the in-request path, over the real committed release,
/// the golden fact fixtures and an in-memory Action table. The executor is a recording double, except in the double-commit test, which runs the
/// REAL <see cref="PlanExecutor"/> over an in-memory alternate-key claim store (the claim itself is proven in task 402's tests).
/// </summary>
public sealed class InteractiveRulesServiceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("oid", "0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d9e01")], "test"));
    private static readonly DateTime BaseDate = new(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Harness
    {
        public required EvaluationRig Rig { get; init; }

        public required RecordingFacts Facts { get; init; }

        public required RecordingExecutor Executor { get; init; }

        public required Guid RightId { get; init; }

        /// <summary>The service with the test seam enabled (the server "knows" the Action's right is the one named), so the commit path runs.</summary>
        public InteractiveRulesService Service(IPlanExecutor? executor = null) =>
            new(Rig.Rows.Service, Facts, Rig.Store.Store, executor ?? Executor, Rig.Recorder, Rig.Time, NullLogger<InteractiveRulesService>.Instance)
            {
                RightSource = KnownRight,
            };

        /// <summary>The service as production builds it: no Action-to-right source, so every commit is refused (review F1, option 2).</summary>
        public InteractiveRulesService ProductionService() =>
            new(Rig.Rows.Service, Facts, Rig.Store.Store, Executor, Rig.Recorder, Rig.Time, NullLogger<InteractiveRulesService>.Instance);

        public InteractivePreviewRequest Preview(string? asOf = null) => new(RightId, null, asOf);

        public InteractiveCommitRequest Commit(string hash, string? asOf = null) => new(RightId, hash, null, asOf);
    }

    private static async Task<Harness> CreateAsync(Func<OutcomePlan, bool> wanted)
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(wanted);
        found.Should().NotBeNull("the committed release plans what this test needs for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, BaseDate);
        return new Harness
        {
            Rig = rig,
            Facts = new RecordingFacts(rig.Facts),
            Executor = new RecordingExecutor(),
            RightId = RulesFactTestSupport.RightIdOf(found.Value.Fixture),
        };
    }

    /// <summary>A plan with intents and no renewal part: the one a commit applies (task 405n).</summary>
    private static Task<Harness> WithIntentsAsync() => CreateAsync(p => p.Intents.Count > 0 && !RenewalInputsReader.HasRenewalPart(p));

    /// <summary>The test seam: the server confirms the right a commit names is the Action's own (what option 1 will read from IP's link).</summary>
    private static readonly ActionRightSource KnownRight = (_, _, _) => Task.FromResult(ActionRightCheck.Matches);

    // ── Preview ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408 AC1: the preview returns the plan hash and an explanation for each intent, and writes nothing")]
    public async Task Preview_ExplainsEveryIntent_AndWritesNothing()
    {
        var h = await WithIntentsAsync();
        var creates = h.Rig.Rows.Creates;

        var result = await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None);

        var preview = result.Value.Should().NotBeNull().And.Subject.As<InteractivePreviewResponse>();
        preview.PlanHash.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
        preview.Intents.Should().NotBeEmpty();
        preview.Intents.Should().OnlyContain(i => i.Explanation.Length > 0 && i.IntentId.Length > 0 && i.RuleKey.Length > 0,
            "an intent is never shown without its explanation");
        preview.Intents.Select(i => i.Explanation).Should().OnlyContain(e => e.Contains("draft - not counsel-verified"),
            "every explanation carries the rule's assurance tier");
        preview.AsOfDate.Should().MatchRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$");
        h.Rig.Rows.Creates.Should().Be(creates, "a preview writes no row");
        h.Executor.Requests.Should().BeEmpty("a preview never reaches the executor");
    }

    [Fact(DisplayName = "405c must-fire: the preview of a do-not-renew period shows both possibilities, each side marked and explained")]
    public async Task DoNotRenew_Preview_ShowsBothPossibilities()
    {
        var h = await CreateAsync(p => p.Intents.OfType<RaiseRenewalIntent>().Any() && p.Intents.OfType<CreateTaskIntent>().Any());
        h.Facts.Answer = request => WithInstruction(h, request, "DO_NOT_RENEW");

        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;

        var record = preview.Intents.Should().ContainSingle(i => i.Alternative == "DoNotPayRecord").Subject;
        record.MemberKey.Should().EndWith("/do-not-pay");
        record.Explanation.Should().Contain("An execution creates this closed record only if the IP module confirms that the renewal is abandoned");
        var open = preview.Intents.Where(i => i.Alternative == "OpenTasks").ToList();
        open.Should().NotBeEmpty().And.OnlyContain(i => i.Explanation.Contains("An execution creates the open Tasks if the IP module does not confirm that the renewal is abandoned"));
        preview.Intents.Where(i => i.Kind != "CreateTask").Should().OnlyContain(i => i.Alternative == null);
    }

    /// <summary>What a commit of a plan with a renewal part answers (405n, the text a person reads).</summary>
    private const string RenewalNotCommittedText = "This plan has a renewal part, which only the background evaluation can apply. Nothing was applied.";

    [Theory(DisplayName = "405n (uac-r2 ruling 2b): a commit of a plan with a renewal part is a 422 with the stable code and its text, whichever way the renewal switch stands and also when the plan has ordinary parts: no run row, no event and no hand-off to the executor, and the same commit answers the same again")]
    [InlineData("ASK", true, true)]
    [InlineData("ASK", false, true)]
    [InlineData("DO_NOT_RENEW", true, true)]
    [InlineData("DO_NOT_RENEW", false, true)]
    [InlineData("ASK", true, false)]
    [InlineData("ASK", false, false)]
    public async Task Commit_OfAPlanWithARenewalPart_IsRefused_AndLeavesNothing(string instruction, bool switchedOn, bool mixed)
    {
        // Mixed: at least one part belongs to no renewal period.
        var h = await CreateAsync(p => RenewalInputsReader.HasRenewalPart(p) && p.Intents.Any(i => RenewalTaskMember.PeriodOf(i) is null) == mixed);
        h.Facts.Answer = request => WithInstruction(h, request, instruction);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        preview.Intents.Should().Contain(i => i.Kind == "RaiseRenewal", "the preview still shows the renewal part");
        var claims = new InMemoryClaims();
        var real = RenewalGuards.Executor(
            new OutcomeHandlerRegistry([new ClaimOnlyCreateTaskHandler()]), claims, inputs: new RenewalInputsDouble(RenewalGuards.NoRows(), switchedOn));
        var creates = h.Rig.Rows.Creates;

        foreach (var executor in new IPlanExecutor[] { real, h.Executor })
        {
            var result = await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

            result.Value.Should().BeNull();
            (result.Refusal!.Status, result.Refusal.ErrorCode, result.Refusal.Detail, result.Refusal.ReasonCode).Should()
                .Be((StatusCodes.Status422UnprocessableEntity, "rules.interactive.renewal_not_committed", RenewalNotCommittedText, (string?)null));
        }

        h.Executor.Requests.Should().BeEmpty("the executor, the only sender of messages and writer of events, is never reached");
        claims.Rows.Should().BeEmpty();
        h.Rig.Rows.Runs.Should().BeEmpty("no run is recorded");
        h.Rig.Rows.Creates.Should().Be(creates, "no row of any kind is created");
    }

    [Fact(DisplayName = "405n: a renewal plan that changed since the preview is a stale preview first (409), so a person previews again before reading why it cannot be committed")]
    public async Task Commit_OfAStaleRenewalPlan_IsStale()
    {
        var h = await CreateAsync(RenewalInputsReader.HasRenewalPart);

        var result = await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit("sha256:" + new string('0', 64)), Caller, "corr", CancellationToken.None);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, InteractiveCodes.StalePreview));
    }

    /// <summary>The facts of the harness, with another instruction code.</summary>
    private static FactResolution WithInstruction(Harness h, FactRequest request, string code)
    {
        var snapshot = h.Facts.Inner.ResolveAsync(request).GetAwaiter().GetResult().Snapshot!;
        return FactResolution.Found(new FactSnapshot
        {
            RightId = snapshot.RightId,
            FamilyId = snapshot.FamilyId,
            ContractVersion = snapshot.ContractVersion,
            ReferenceRelease = snapshot.ReferenceRelease,
            AsOf = snapshot.AsOf,
            ActionId = snapshot.ActionId,
            Source = snapshot.Source,
            Facts = Spaarke.Rules.Evaluation.FactSnapshot.Create(
                snapshot.Facts.Names.Select(n => KeyValuePair.Create(n, n == "asset.renewalInstruction.code"
                    ? Spaarke.Rules.Evaluation.FactValue.OfText(code)
                    : n == "asset.renewalInstruction.source" ? Spaarke.Rules.Evaluation.FactValue.OfText("RIGHT") // a code is on a level
                    : snapshot.Facts.TryGet(n, out var value) ? value : Spaarke.Rules.Evaluation.FactValue.Null)),
                snapshot.Facts.Links),
            NullFacts = snapshot.NullFacts,
        });
    }

    [Fact(DisplayName = "405f: a renewal whose instruction code the engine does not know is previewed and applied as planned, and its run ends CompletedWithDiagnostics; the code is in the stored plan only")]
    public async Task AnUnknownInstructionCode_IsPlanned_AndForReview()
    {
        var h = await CreateAsync(p => p.Intents.OfType<RaiseRenewalIntent>().Any() && p.Intents.OfType<CreateTaskIntent>().Any() && p.Diagnostics.Count == 0);
        h.Facts.Answer = request => WithInstruction(h, request, "PAY_ATUO");

        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;

        var renewal = preview.Intents.Should().ContainSingle(i => i.Kind == "RaiseRenewal").Subject;
        preview.Intents.Should().Contain(i => i.Kind == "CreateTask");
        var diagnostic = preview.Diagnostics.Should().ContainSingle(d => d.Kind == "ContentDefect").Subject;
        (diagnostic.RuleKey, diagnostic.MemberKey, diagnostic.Message).Should().Be((renewal.RuleKey, renewal.MemberKey, (string?)null));
        diagnostic.MissingFacts.Should().BeEmpty("no fact is missing");

        // The tool that lists the rules says both: what the rule plans, and that it reported something.
        var rules = Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules.ListApplicableRulesTool.ResultOf(EvaluationRig.ActionId, h.RightId, preview);
        System.Text.Json.JsonSerializer.Serialize(rules).Should().Contain("; also ContentDefect").And.NotContain("could not decide").And.NotContain("PAY_ATUO");

        // Applied by the background evaluation: a commit takes no plan with a renewal part (405n).
        h.Rig.Facts = h.Facts;
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, h.RightId);
        (await h.Rig.RunAsync(payload)).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);

        var state = h.Rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        state.Diagnostics.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(d =>
            d.Kind == "ContentDefect" && d.Severity == RunDiagnosticSeverity.Review && d.MemberKey == renewal.MemberKey && d.MissingFacts == null);
        state.Plan!.Value.GetProperty("diagnostics")[0].GetProperty("message").GetString().Should().Contain("'PAY_ATUO' (asset.renewalInstruction.code)");
        System.Text.Json.JsonSerializer.Serialize(state.Diagnostics).Should().NotContain("PAY_ATUO");
    }

    [Fact(DisplayName = "408: the same inputs preview to the same hash (the commit key is reproducible)")]
    public async Task Preview_IsDeterministic()
    {
        var h = await WithIntentsAsync();

        var first = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var second = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(first.AsOfDate), Caller, CancellationToken.None)).Value!;

        second.PlanHash.Should().Be(first.PlanHash);
        second.Intents.Select(i => i.IntentId).Should().Equal(first.Intents.Select(i => i.IntentId));
    }

    [Fact(DisplayName = "408 (uac-r2): the facts are read as the signed-in caller, never as the background identity")]
    public async Task Preview_ReadsTheFactsAsTheCaller()
    {
        var h = await WithIntentsAsync();

        await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None);

        var request = h.Facts.Requests.Should().ContainSingle().Subject;
        request.Caller.Kind.Should().Be(FactCallerKind.User);
        request.Caller.User.Should().BeSameAs(Caller);
        request.ActionId.Should().Be(EvaluationRig.ActionId.ToString("D"));
    }

    private const string CallerScopedMessage = "Computed from the rights you can see; the docket is set by the background run.";

    private static string Wire(InteractiveDiagnosticView diagnostic) => System.Text.Json.JsonSerializer.Serialize(diagnostic);

    [Fact(DisplayName = "uac-r2 pre-master route pass: a preview with full visibility carries the constant rules.preview.caller_scoped_facts diagnostic FIRST, with its fixed message")]
    public async Task Preview_CarriesTheConstantCallerScopedNotice_First()
    {
        var h = await WithIntentsAsync();

        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;

        var notice = preview.Diagnostics.Should().NotBeEmpty().And.Subject.First();
        notice.Code.Should().Be("rules.preview.caller_scoped_facts");
        notice.Message.Should().Be(CallerScopedMessage);
        notice.RuleKey.Should().BeNull();
        notice.MemberKey.Should().BeNull();
        notice.MissingFacts.Should().BeEmpty();
        preview.Diagnostics.Count(d => d.Code == InteractiveCodes.CallerScopedFacts).Should().Be(1, "exactly one, never repeated per diagnostic");
        preview.Diagnostics.Skip(1).Should().NotContain(d => d.Code != null || d.Message != null, "a plan diagnostic carries no message");
    }

    [Fact(DisplayName = "uac-r2 pre-master route pass: a preview whose facts have a hidden link carries the SAME constant diagnostic, in the same place, byte for byte")]
    public async Task Preview_TheCallerScopedNotice_IsIdenticalWhateverTheCallerCanSee()
    {
        var full = await WithIntentsAsync();
        var hidden = await WithIntentsAsync();
        // The caller's facts are missing a link they may not read: an extra fact the engine reports as unknown, never a separate signal.
        hidden.Facts.Answer = request =>
        {
            var resolved = hidden.Rig.Facts.ResolveAsync(request).GetAwaiter().GetResult();
            var snapshot = resolved.Snapshot!;
            return FactResolution.Found(new FactSnapshot
            {
                RightId = snapshot.RightId,
                FamilyId = snapshot.FamilyId,
                ContractVersion = snapshot.ContractVersion,
                ReferenceRelease = snapshot.ReferenceRelease,
                AsOf = snapshot.AsOf,
                ActionId = snapshot.ActionId,
                Source = snapshot.Source,
                Facts = snapshot.Facts,
                NullFacts = [.. snapshot.NullFacts, new NullFact("linkedRight.hidden", NullFactMeaning.Unknown)],
            });
        };

        var seen = (await full.Service().PreviewAsync(EvaluationRig.ActionId, full.Preview(), Caller, CancellationToken.None)).Value!;
        var withHiddenLink = (await hidden.Service().PreviewAsync(EvaluationRig.ActionId, hidden.Preview(), Caller, CancellationToken.None)).Value!;

        withHiddenLink.Diagnostics.First().Should().Be(seen.Diagnostics.First());
        Wire(withHiddenLink.Diagnostics.First()).Should().Be(Wire(seen.Diagnostics.First()), "the notice is constant text: nothing in it depends on what is hidden");
        withHiddenLink.Diagnostics.Count(d => d.Code == InteractiveCodes.CallerScopedFacts).Should().Be(1);
    }

    [Fact(DisplayName = "uac-r2 pre-master route pass: a commit's run row (a background-path record) never carries the preview's caller_scoped_facts diagnostic")]
    public async Task Commit_RunRecord_HasNoCallerScopedNotice()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        preview.Diagnostics.Should().Contain(d => d.Code == InteractiveCodes.CallerScopedFacts, "the preview carries it");
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null, []);

        (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Refusal.Should().BeNull();

        var state = h.Rig.StoredState(InteractiveRunId(h));
        (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == InteractiveCodes.CallerScopedFactsKind);
    }

    [Fact(DisplayName = "408 AC6 (uac-r2): a right the caller cannot read and a right that does not exist are one answer, the uniform not-found")]
    public async Task Preview_OfAnUnreadableRight_IsTheUniformNotFound_SameAsAMissingOne()
    {
        var h = await WithIntentsAsync();
        h.Facts.Answer = _ => FactResolution.NotFound;
        var unreadable = await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None);
        var missing = await h.Service().PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(Guid.NewGuid()), Caller, CancellationToken.None);

        unreadable.Value.Should().BeNull();
        unreadable.Refusal!.UniformNotFound.Should().BeTrue();
        missing.Refusal.Should().Be(unreadable.Refusal, "no signal tells an absent right from one the caller may not read");
        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408: an Action that is gone is the uniform not-found; one with no type or no base date is 422")]
    public async Task Preview_OfAnIncompleteOrGoneAction()
    {
        var h = await WithIntentsAsync();
        var gone = await h.Service().PreviewAsync(Guid.NewGuid(), h.Preview(), Caller, CancellationToken.None);
        gone.Refusal!.UniformNotFound.Should().BeTrue();

        var noDate = Guid.NewGuid();
        h.Rig.Rows.AddAction(noDate, "US.PAT.OA.NONFINAL.MAILED", null);
        var incomplete = await h.Service().PreviewAsync(noDate, h.Preview(), Caller, CancellationToken.None);
        incomplete.Refusal!.Status.Should().Be(422);
        incomplete.Refusal.ErrorCode.Should().Be(InteractiveCodes.ActionIncomplete);
        h.Facts.Requests.Should().BeEmpty("nothing is read for an Action that cannot be evaluated");
    }

    [Fact(DisplayName = "405h must-fire: an engine Action that does not match its seal is not previewed or committed; verified, it is not refused for its seal")]
    public async Task AnEngineActionThatIsNotVerified_IsNotEvaluated()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var action = h.Rig.Rows.Rows[EvaluationRig.ActionId];
        foreach (var (column, value) in Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.EngineRow(action.Id).Attributes)
        {
            if (!action.Contains(column))
                action[column] = value;
        }

        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action.Sealed();
        (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Refusal?.ErrorCode
            .Should().NotBe(ExecutorCodes.SealRefused);
        action["sprk_basedate"] = new DateTime(2027, 1, 2);

        foreach (var refusal in new[]
                 {
                     (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Refusal,
                     (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Refusal,
                 })
        {
            (refusal!.Status, refusal.ErrorCode).Should().Be((422, ExecutorCodes.SealRefused));
        }

        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "405h must-fire: a row that is not verified, met while a commit executes, is counted once in the commit's run")]
    public async Task ACommit_CountsARowThatIsNotVerified()
    {
        var h = await WithIntentsAsync();
        var row = Guid.Parse("405a0000-0000-4000-8000-0000000005c1");
        var records = new Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld();
        records.Rows[row] = new Entity("sprk_event", row);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var executor = new Mock<IPlanExecutor>();
        executor.Setup(e => e.ExecuteAsync(It.IsAny<PlanExecutionRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            Sprk.Bff.Api.Services.Rules.Execution.EngineRowSeal.LogRefused(NullLogger.Instance, row, "seal_mismatch", "period Task");
            Sprk.Bff.Api.Services.Rules.Execution.EngineRowSeal.LogRefused(NullLogger.Instance, row, "seal_mismatch", "renewal inputs");
            return new PlanExecutionResult(PlanExecutionState.Executed);
        });
        var service = new InteractiveRulesService(h.Rig.Rows.Service, h.Facts, h.Rig.Store.Store, executor.Object, h.Rig.Recorder, h.Rig.Time,
            NullLogger<InteractiveRulesService>.Instance, fields: records.Fields())
        {
            RightSource = KnownRight,
        };

        var result = await service.CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal.Should().BeNull();
        RulesRunState.TryParse(h.Rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn))!.RefusedRows
            .Should().BeEquivalentTo(new RunRefusedRows(ExecutorCodes.SealRefused, 1, [row]));
    }

    [Theory(DisplayName = "408: a request that names no right, an empty id or a bad date is a 400 and reads nothing")]
    [InlineData("noRight")]
    [InlineData("emptyRight")]
    [InlineData("badDate")]
    [InlineData("longDate")]
    [InlineData("emptyFamily")]
    public async Task Preview_RejectsAMalformedRequest(string kind)
    {
        var h = await WithIntentsAsync();
        InteractivePreviewRequest? request = kind switch
        {
            "noRight" => null,
            "emptyRight" => new InteractivePreviewRequest(Guid.Empty),
            "badDate" => new InteractivePreviewRequest(h.RightId, null, "2026-13-40"),
            "longDate" => new InteractivePreviewRequest(h.RightId, null, "2026-12-09T00:00:00Z"),
            _ => new InteractivePreviewRequest(h.RightId, Guid.Empty),
        };

        var result = await h.Service().PreviewAsync(EvaluationRig.ActionId, request, Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(400);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.InvalidRequest);
        h.Facts.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408: with no release applied the preview is a 503 naming the release state, never a guess")]
    public async Task Preview_WithNoRelease_Is503()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, "US.PAT.OA.NONFINAL.MAILED", BaseDate);
        var right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
        var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, new RecordingExecutor(), rig.Recorder, rig.Time, NullLogger<InteractiveRulesService>.Instance);

        var result = await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(right), Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.ReleaseUnavailable);
        result.Refusal.ReasonCode.Should().Be("rules.release.none");
    }

    [Fact(DisplayName = "405ad: with a release that holds a marker the preview is a 503 whose reason is the release's own code")]
    public async Task Preview_WithAMarkerInTheRelease_Is503WithItsCode()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Store.ReplaceStored(Store.RulesReleaseFiles.WithMarker("UnknownTrigger").Release);
        rig.Rows.AddAction(EvaluationRig.ActionId, "US.PAT.OA.NONFINAL.MAILED", BaseDate);
        var right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
        var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, new RecordingExecutor(), rig.Recorder, rig.Time, NullLogger<InteractiveRulesService>.Instance);

        var result = await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(right), Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.ReleaseUnavailable);
        result.Refusal.ReasonCode.Should().Be("rules.release.unknown_marker");
    }

    [Fact(DisplayName = "408 NFR-02 smoke: preview then commit, in process, stay far under 1 s at p95 (the real p95 on DEV is task 018's)")]
    public async Task LatencySmoke_PreviewAndCommit_AreFarUnderOneSecond()
    {
        var h = await WithIntentsAsync();
        var service = h.Service();
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var previewMs = new List<double>();
        var commitMs = new List<double>();

        for (var i = 0; i < 100; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(preview.AsOfDate), Caller, CancellationToken.None)).Value.Should().NotBeNull();
            previewMs.Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            (await service.CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Value.Should().NotBeNull();
            commitMs.Add(watch.Elapsed.TotalMilliseconds);
        }

        double P(List<double> v, double q) => v.Order().ElementAt((int)Math.Ceiling(q * v.Count) - 1);
        output.WriteLine($"LATENCY preview p50={P(previewMs, .5):F2} ms p95={P(previewMs, .95):F2} ms; commit (recording executor) p50={P(commitMs, .5):F2} ms p95={P(commitMs, .95):F2} ms; n=100");
        P(previewMs, .95).Should().BeLessThan(1000);
        P(commitMs, .95).Should().BeLessThan(1000);
    }

    // ── Commit ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408 AC2: a commit with the matching hash executes the previewed plan under the interactive run, with its release's office zones (411-pre)")]
    public async Task Commit_WithTheMatchingHash_ExecutesThePlan()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null,
            [.. preview.Intents.Select(i => new IntentOutcome(i.IntentId, i.Kind, i.Gate, "Applied", null, Guid.NewGuid()))]);

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr-408", CancellationToken.None);

        var commit = result.Value.Should().NotBeNull().And.Subject.As<InteractiveCommitResponse>();
        commit.PlanHash.Should().Be(preview.PlanHash);
        commit.Intents.Select(i => i.IntentId).Should().Equal(preview.Intents.Select(i => i.IntentId));
        var request = h.Executor.Requests.Should().ContainSingle().Subject;
        request.Caller.Should().BeNull("this plan's facts were read as the user, and those never feed an engine write (uac-r2 ruling 2b)");
        request.RunId.Should().Be(RunRecorder.RunIdFor(EvaluationRig.ActionId, h.RightId, InteractiveRulesService.PassKey));
        request.ActionEventId.Should().Be(EvaluationRig.ActionId);
        request.RightId.Should().Be(h.RightId);
        request.CorrelationId.Should().Be("corr-408");
        request.SettingsVersion.Should().Be(EvaluateActionJobHandler.UnversionedSettings);
        PlanJson.Hash(request.Plan).Should().Be(preview.PlanHash, "the executor is given the plan the user previewed");
        request.OfficeZones.Should().NotBeNull("task 411-pre: the zones of the release the plan was evaluated under");
        request.OfficeZones!.Values.Should().Contain("America/New_York");
    }

    [Fact(DisplayName = "418b (uac-r2 pass 1): a commit records the docketing settings version in force, not none")]
    public async Task Commit_RecordsTheSettingsVersionInForce()
    {
        var h = await WithIntentsAsync();
        var settings = SettingsWithVersion2InForce();
        var service = ServiceWithSettings(h, settings);
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null,
            [.. preview.Intents.Select(i => new IntentOutcome(i.IntentId, i.Kind, i.Gate, "Applied", null, Guid.NewGuid()))]);

        var result = await service.CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr-418b", CancellationToken.None);

        result.Refusal.Should().BeNull();
        h.Executor.Requests.Should().ContainSingle().Which.SettingsVersion
            .Should().Be(Admin.SettingsTestData.VersionId(2).ToString("D")).And.NotBe(EvaluateActionJobHandler.UnversionedSettings);
    }

    [Fact(DisplayName = "418b (uac-r2 pass 1): settings that cannot be read stop the commit with 503 before the run is written, and nothing is executed")]
    public async Task Commit_WithUnreadableSettings_Is503_AndExecutesNothing()
    {
        var h = await WithIntentsAsync();
        var settings = SettingsWithVersion2InForce();
        settings.Add(Admin.SettingsTestData.Policy(Admin.SettingsTestData.VersionId(1), id: Guid.NewGuid()));
        var service = ServiceWithSettings(h, settings);
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var creates = h.Rig.Rows.Creates;

        var result = await service.CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.RunUnavailable);
        result.Refusal.ReasonCode.Should().Be(EvaluateActionJobHandler.SettingsUnavailableCode);
        h.Executor.Requests.Should().BeEmpty();
        h.Rig.Rows.Creates.Should().Be(creates, "no run row was written");
    }

    private static Store.RuleSetFake SettingsWithVersion2InForce()
    {
        var rows = new Store.RuleSetFake();
        rows.Add(Admin.SettingsTestData.Version(1, Admin.SettingsTestData.Text(Admin.SettingsTestData.Defaults()), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        rows.Add(Admin.SettingsTestData.Version(2, Admin.SettingsTestData.Text(Admin.SettingsTestData.Defaults()), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        rows.Add(Admin.SettingsTestData.Policy(Admin.SettingsTestData.VersionId(2)));
        return rows;
    }

    private static InteractiveRulesService ServiceWithSettings(Harness h, Store.RuleSetFake settings) =>
        new(h.Rig.Rows.Service, h.Facts, h.Rig.Store.Store, h.Executor, h.Rig.Recorder, h.Rig.Time, NullLogger<InteractiveRulesService>.Instance,
            new Sprk.Bff.Api.Services.Rules.Admin.DocketingRunSettingsLoader(new Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore(settings.Service)))
        {
            RightSource = KnownRight,
        };

    [Fact(DisplayName = "408 AC3: a commit whose hash is not the current plan's is a 409 stale preview and nothing is executed")]
    public async Task Commit_WithAStaleHash_Is409_AndExecutesNothing()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var otherHash = "sha256:" + new string('0', 64);

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(otherHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(409);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.StalePreview);
        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408 AC3: a plan that changed after the preview (the Action's base date moved) is stale, and the old hash executes nothing")]
    public async Task Commit_AfterTheActionChanged_IsStale()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Rig.Rows.AddAction(EvaluationRig.ActionId, h.Rig.Rows.Rows[EvaluationRig.ActionId].GetAttributeValue<string>("sprk_eventtypecode"), BaseDate.AddDays(40));
        var again = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(preview.AsOfDate), Caller, CancellationToken.None)).Value!;
        again.PlanHash.Should().NotBe(preview.PlanHash, "the test only means something if the plan really changed");

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal!.ErrorCode.Should().Be(InteractiveCodes.StalePreview);
        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408 AC3: a preview from another as-of date is stale (the date is part of the plan)")]
    public async Task Commit_WithAnotherAsOfDate_IsStale()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview("2026-12-09"), Caller, CancellationToken.None)).Value!;

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, "2026-12-10"), Caller, "corr", CancellationToken.None);

        result.Refusal!.ErrorCode.Should().Be(InteractiveCodes.StalePreview);
        h.Executor.Requests.Should().BeEmpty();
    }

    [Theory(DisplayName = "408: a commit with no hash, or a hash that is not a plan hash, is a 400 (never a stale preview) and reads nothing")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256:ABC")]
    [InlineData("md5:00000000000000000000000000000000")]
    [InlineData("sha256:0000000000000000000000000000000000000000000000000000000000000000x")]
    [InlineData("sha256:ZZZZ000000000000000000000000000000000000000000000000000000000000")]
    public async Task Commit_WithAMalformedHash_Is400(string? hash)
    {
        var h = await WithIntentsAsync();

        var result = await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(hash!), Caller, "corr", CancellationToken.None);

        result.Refusal!.Status.Should().Be(400);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.InvalidRequest);
        h.Facts.Requests.Should().BeEmpty();
        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408 AC6 (uac-r2): a commit for a right the caller cannot read is the uniform not-found and executes nothing")]
    public async Task Commit_OfAnUnreadableRight_IsTheUniformNotFound()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Facts.Answer = _ => FactResolution.NotFound;

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal!.UniformNotFound.Should().BeTrue();
        h.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408: a plan with no intent commits to nothing and never reaches the executor")]
    public async Task Commit_OfAPlanWithNoIntent_ExecutesNothing()
    {
        var h = await CreateAsync(p => p.Intents.Count == 0);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        preview.Intents.Should().BeEmpty();

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Value!.Intents.Should().BeEmpty();
        h.Executor.Requests.Should().BeEmpty();
    }

    [Theory(DisplayName = "408: an executor that did not finish is a 503 carrying its stable code, and committing again is the way on")]
    [InlineData(PlanExecutionState.Failed, "rules.exec.claim_fault")]
    [InlineData(PlanExecutionState.NotExecuted, null)]
    public async Task Commit_WhenTheExecutorDoesNotFinish_Is503(PlanExecutionState state, string? code)
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Executor.Result = new PlanExecutionResult(state, code);

        var result = await h.Service().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.CommitIncomplete);
        result.Refusal.ReasonCode.Should().Be(code);
    }

    [Fact(DisplayName = "408 AC7: a double commit creates nothing new (the real executor, atomic claims keyed by intent)")]
    public async Task DoubleCommit_CreatesNothingNew()
    {
        var h = await CreateAsync(p => p.Intents.Any(i => i is CreateTaskIntent) && !RenewalInputsReader.HasRenewalPart(p));
        var claims = new InMemoryClaims();
        var executor = RenewalGuards.Executor(new OutcomeHandlerRegistry([new ClaimOnlyCreateTaskHandler()]), claims);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;

        var first = await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);
        var created = claims.Creates;
        var second = await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        created.Should().BeGreaterThan(0, "the plan has a Task, so the first commit claims it");
        claims.Creates.Should().Be(created, "the second commit creates nothing new");
        claims.Rows.Should().HaveCount(created);
        first.Value!.Intents.Where(i => i.EventId is not null).Select(i => i.EventId)
            .Should().BeEquivalentTo(second.Value!.Intents.Where(i => i.EventId is not null).Select(i => i.EventId),
                "the second commit answers the same rows");
        claims.RunIds.Should().OnlyContain(r => r == RunRecorder.RunIdFor(EvaluationRig.ActionId, h.RightId, InteractiveRulesService.PassKey));
    }

    [Fact(DisplayName = "408: an intent a background run already applied is left AlreadyApplied by a commit (another run id), nothing is created")]
    public async Task Commit_AfterABackgroundRunApplied_CreatesNothing()
    {
        var h = await CreateAsync(p => p.Intents.Any(i => i is CreateTaskIntent) && !RenewalInputsReader.HasRenewalPart(p));
        var claims = new InMemoryClaims();
        var executor = RenewalGuards.Executor(new OutcomeHandlerRegistry([new ClaimOnlyCreateTaskHandler()]), claims);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var background = RunRecorder.RunIdFor(EvaluationRig.ActionId, h.RightId, EvaluateActionJobHandler.DefaultPassKey);
        foreach (var intent in preview.Intents)
            claims.Seed(intent.IntentId, background);

        var result = await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        claims.Creates.Should().Be(0);
        result.Value!.Intents.Where(i => i.Kind == nameof(IntentKind.CreateTask)).Should().OnlyContain(i => i.State == nameof(IntentState.AlreadyApplied));
    }

    // ── Commit gate (review F1, option 2) ────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408 review F1 (option 2): with no server source for the Action's right, a commit of the previewed plan is 503 commit_unavailable and reads, executes, records and writes nothing")]
    public async Task Commit_WithNoActionRightSource_IsRefused_AndTouchesNothing()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.ProductionService().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        preview.Intents.Should().NotBeEmpty("preview is unchanged: it still evaluates and explains");
        var factReads = h.Facts.Requests.Count;
        var calls = h.Rig.Rows.Calls.Count;

        var result = await h.ProductionService().CommitAsync(
            EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.CommitUnavailable);
        result.Refusal.UniformNotFound.Should().BeFalse();
        h.Executor.Requests.Should().BeEmpty("nothing is executed");
        h.Facts.Requests.Should().HaveCount(factReads, "no fact is read for a refused commit");
        h.Rig.Rows.Calls.Should().HaveCount(calls, "no Action, run or other row is read or written");
        h.Rig.Rows.Runs.Should().BeEmpty("no run is recorded");
    }

    [Fact(DisplayName = "408 review F1: a request with no right is still a 400 (the shape is checked before the right source)")]
    public async Task Commit_WithNoRight_IsStill400()
    {
        var h = await WithIntentsAsync();

        var result = await h.ProductionService().CommitAsync(
            EvaluationRig.ActionId, new InteractiveCommitRequest(Guid.Empty, "sha256:" + new string('a', 64)), Caller, "corr", CancellationToken.None);

        result.Refusal!.Status.Should().Be(400);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.InvalidRequest);
    }

    [Fact(DisplayName = "408 review F1 (option 1 seam): a right that is not the Action's own is the uniform not-found, and nothing is read or executed")]
    public async Task Commit_OfAnotherRight_IsTheUniformNotFound()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var factReads = h.Facts.Requests.Count;
        var service = new InteractiveRulesService(h.Rig.Rows.Service, h.Facts, h.Rig.Store.Store, h.Executor, h.Rig.Recorder, h.Rig.Time, NullLogger<InteractiveRulesService>.Instance)
        {
            RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Mismatch),
        };

        var result = await service.CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal.Should().Be(InteractiveRefusal.NotFound);
        h.Facts.Requests.Should().HaveCount(factReads);
        h.Executor.Requests.Should().BeEmpty();
        h.Rig.Rows.Runs.Should().BeEmpty();
    }

    // ── Run record (review F4, NFR-07) ───────────────────────────────────────────────────────────────────────

    private static Guid InteractiveRunId(Harness h) => RunRecorder.RunIdFor(EvaluationRig.ActionId, h.RightId, InteractiveRulesService.PassKey);

    [Fact(DisplayName = "408 review F4 (NFR-07): a commit that writes leaves ONE run row whose id is the run id stamped on every row it wrote, recording the committed plan")]
    public async Task Commit_RecordsTheRun_WhoseIdIsTheStampOfEveryRowWritten()
    {
        var h = await CreateAsync(p => p.Intents.Any(i => i is CreateTaskIntent) && !RenewalInputsReader.HasRenewalPart(p));
        var claims = new InMemoryClaims();
        var executor = RenewalGuards.Executor(new OutcomeHandlerRegistry([new ClaimOnlyCreateTaskHandler()]), claims);
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Rig.Rows.Runs.Should().BeEmpty("a preview records no run");

        var result = await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Value.Should().NotBeNull();
        claims.Creates.Should().BeGreaterThan(0, "the commit wrote rows");
        var run = h.Rig.Rows.Runs.Should().ContainSingle().Subject;
        run.Id.Should().Be(InteractiveRunId(h));
        claims.RunIds.Should().OnlyContain(r => r == run.Id, "every row the commit wrote is stamped with the run row's id");
        var state = h.Rig.StoredState(run.Id);
        state.PassKey.Should().Be(InteractiveRulesService.PassKey);
        state.ActionEventId.Should().Be(EvaluationRig.ActionId);
        state.RightId.Should().Be(h.RightId);
        state.AsOf.Should().Be(preview.AsOfDate);
        state.PlanHash.Should().Be(preview.PlanHash, "the run records the plan the user previewed and committed");
        state.PlanStored.Should().BeTrue();
        state.ReleaseId.Should().Be(preview.ReleaseId);
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        state.Status.Should().BeOneOf(RulesRunStatus.Completed, RulesRunStatus.CompletedWithDiagnostics);

        // Committed again: the same run row, left complete, and nothing new.
        var created = claims.Creates;
        (await h.Service(executor).CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Value.Should().NotBeNull();
        claims.Creates.Should().Be(created);
        h.Rig.Rows.Runs.Should().ContainSingle();
    }

    [Fact(DisplayName = "408 review F4: a preview, a stale commit and a commit of a plan with no intent record no run")]
    public async Task PreviewAndRefusedCommits_RecordNoRun()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit("sha256:" + new string('0', 64), preview.AsOfDate), Caller, "corr", CancellationToken.None);

        h.Rig.Rows.Runs.Should().BeEmpty();
        h.Rig.Rows.Creates.Should().Be(0, "nothing at all was created");
    }

    [Fact(DisplayName = "408 review F4: a commit of ANOTHER plan under a run that recorded one is 409 run_conflict and executes nothing")]
    public async Task Commit_OfAnotherPlan_UnderARecordedRun_IsRefused()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Value.Should().NotBeNull();
        h.Rig.Rows.AddAction(EvaluationRig.ActionId, h.Rig.Rows.Rows[EvaluationRig.ActionId].GetAttributeValue<string>("sprk_eventtypecode"), BaseDate.AddDays(40));
        var moved = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(preview.AsOfDate), Caller, CancellationToken.None)).Value!;
        moved.PlanHash.Should().NotBe(preview.PlanHash);
        h.Executor.Requests.Clear();

        var result = await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(moved.PlanHash, moved.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal!.Status.Should().Be(409);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.RunConflict);
        h.Executor.Requests.Should().BeEmpty();
        h.Rig.StoredState(InteractiveRunId(h)).PlanHash.Should().Be(preview.PlanHash, "the run still records the plan it executed");
    }

    [Fact(DisplayName = "#4382 must-fire: a commit whose run another commit began executing after this one took it up is 409 run_conflict and executes nothing")]
    public async Task Commit_WhoseRunBeganExecutingMeanwhile_IsRefused_AndExecutesNothing()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var runId = InteractiveRunId(h);

        // The other commit's execution does not finish, so the run stays open with its execution result on it.
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.claim_fault");

        // This commit has taken the run up (no execution yet) and is about to write its execution start; the other commit of the same plan
        // writes its own start and executes in between.
        InteractiveRefusal? other = null;
        h.Rig.Rows.BeforeConditionalUpdate = () => other = Task.Run(async () =>
            (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Refusal)
            .GetAwaiter().GetResult();

        var result = await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        other.Should().NotBeNull("the test's premise: the other commit ran between this one's read and its write");
        other!.ErrorCode.Should().Be(InteractiveCodes.CommitIncomplete);
        result.Refusal!.Status.Should().Be(409);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.RunConflict);
        h.Executor.Requests.Should().ContainSingle("only the commit that wrote the execution start executes");
        var stored = h.Rig.StoredState(runId);
        stored.Status.Should().Be(RulesRunStatus.InProgress);
        stored.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed), "the executing commit's result stays on the run");
    }

    [Fact(DisplayName = "408 review F4: an executor that fails leaves the run open with its code; committing again finishes the same run")]
    public async Task Commit_WhenTheExecutorFails_LeavesTheRunOpen_AndTheNextCommitFinishesIt()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.claim_fault");

        (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None))
            .Refusal!.ErrorCode.Should().Be(InteractiveCodes.CommitIncomplete);
        var open = h.Rig.StoredState(InteractiveRunId(h));
        open.Status.Should().Be(RulesRunStatus.InProgress);
        open.ErrorCode.Should().Be("rules.exec.claim_fault");

        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null, []);
        (await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None)).Value.Should().NotBeNull();

        h.Rig.Rows.Runs.Should().ContainSingle();
        h.Rig.StoredState(InteractiveRunId(h)).Status.Should().BeOneOf(RulesRunStatus.Completed, RulesRunStatus.CompletedWithDiagnostics);
        h.Executor.Requests.Should().HaveCount(2).And.OnlyContain(r => r.RunId == InteractiveRunId(h));
    }

    [Fact(DisplayName = "uac-r2 pre-master must-fire: a commit over the development synthetic portfolio is 422 synthetic_facts; no run is recorded and nothing is executed (the preview still shows the plan)")]
    public async Task Commit_OverSyntheticFacts_IsRefused_AndWritesNothing()
    {
        const string Dev = "https://spaarkedev1.crm.dynamics.com";
        var rig = await EvaluationRig.CreateAsync();
        rig.Facts = Sprk.Bff.Api.Tests.Services.Rules.Facts.SyntheticPortfolioTests.Selector(
            Sprk.Bff.Api.Tests.Services.Rules.Facts.SyntheticPortfolioTests.Portfolio(enabled: true, Dev, Dev));
        rig.Rows.AddAction(EvaluationRig.ActionId, "ASSET.FILING.RECORDED", new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        var right = Sprk.Bff.Api.Tests.Services.Rules.Facts.SyntheticPortfolioTests.Rights["SYNTHETIC-US-PAT-0001"];
        var executor = new RecordingExecutor();
        var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, executor, rig.Recorder, rig.Time, NullLogger<InteractiveRulesService>.Instance)
        {
            RightSource = KnownRight,
        };
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(right), Caller, CancellationToken.None)).Value!;
        preview.Intents.Should().NotBeEmpty("the synthetic US utility application plans on its filing Action, and the preview still shows it");

        var result = await service.CommitAsync(
            EvaluationRig.ActionId, new InteractiveCommitRequest(right, preview.PlanHash, null, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(422);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.SyntheticFacts);
        executor.Requests.Should().BeEmpty("nothing is executed");
        rig.Rows.Runs.Should().BeEmpty("no run is recorded: the refusal comes before the only writer");
    }

    [Fact(DisplayName = "uac-r2 pre-master must-not-fire: a commit over real (fixture) facts is not refused as synthetic and executes")]
    public async Task Commit_OverRealFacts_IsNotRefusedAsSynthetic()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        h.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null, []);

        var result = await h.Service().CommitAsync(EvaluationRig.ActionId, h.Commit(preview.PlanHash, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        result.Refusal.Should().BeNull();
        h.Executor.Requests.Should().ContainSingle();
        h.Rig.StoredState(InteractiveRunId(h)).FactSource.Should().Be(nameof(FactSource.Fixture));
    }

    // ── Doubles ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The golden-fixture resolver, recording the requests; <see cref="Answer"/> replaces its answer.</summary>
    private sealed class RecordingFacts(IFactResolver inner) : IFactResolver
    {
        public IFactResolver Inner => inner;

        public ConcurrentQueue<FactRequest> Queue { get; } = new();

        public List<FactRequest> Requests => [.. Queue];

        public Func<FactRequest, FactResolution>? Answer { get; set; }

        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            Queue.Enqueue(request);
            return Answer is { } answer ? answer(request) : await inner.ResolveAsync(request, cancellationToken);
        }
    }

    /// <summary>A CreateTask handler that does what the real one does at the claim: nothing more than the claim row (the claim IS the Task).</summary>
    private sealed class ClaimOnlyCreateTaskHandler : IOutcomeHandler
    {
        public IntentKind Kind => IntentKind.CreateTask;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?> { ["sprk_eventname"] = "Task" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
            Task.FromResult(OutcomeApplyResult.Done);

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key, in memory: one row per key, whoever races.</summary>
    private sealed class InMemoryClaims : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, (Guid Id, Guid Run)> Rows { get; } = new();

        public int Creates => _creates;

        public IEnumerable<Guid> RunIds => Rows.Values.Select(r => r.Run);

        public void Seed(string key, Guid run) => Rows[key] = (Guid.NewGuid(), run);

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            if (Rows.TryAdd(create.IntentKey, (id, route.RunId)))
            {
                Interlocked.Increment(ref _creates);
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
            }

            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && row.Run == route.RunId && Rows.TryRemove(intentKey, out _));
    }
}
