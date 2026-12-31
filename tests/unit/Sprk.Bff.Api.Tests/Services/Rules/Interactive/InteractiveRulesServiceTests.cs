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
using EvaluationAction = Spaarke.Rules.Evaluation.EvaluationAction;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>
/// spaarke-rules-engine-r1 task 408 (FR-16, NFR-02): the preview and the draft of the in-request path, over the real committed release,
/// the golden fact fixtures and an in-memory Action table.
/// </summary>
public sealed class InteractiveRulesServiceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("oid", "0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d9e01")], "test"));
    private static readonly DateTime BaseDate = new(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Harness
    {
        public required EvaluationRig Rig { get; init; }

        public required RecordingFacts Facts { get; init; }

        public required Guid RightId { get; init; }

        public InteractiveRulesService Service() => new(Rig.Rows.Service, Facts, Rig.Store.Store, Rig.Time, NullLogger<InteractiveRulesService>.Instance, events: new CallerDocket().Reader());

        public InteractivePreviewRequest Preview(string? asOf = null) => new(RightId, null, asOf);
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
            RightId = RulesFactTestSupport.RightIdOf(found.Value.Fixture),
        };
    }

    /// <summary>A plan with intents and no renewal part.</summary>
    private static Task<Harness> WithIntentsAsync() => CreateAsync(p => p.Intents.Count > 0 && !RenewalInputsReader.HasRenewalPart(p));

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
        h.Rig.Rows.Runs.Should().BeEmpty("nor a run");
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

        // Applied by the background evaluation.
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

    [Fact(DisplayName = "408: the same inputs preview to the same hash (the hash is reproducible)")]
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

    [Fact(DisplayName = "405h must-fire: an engine Action that does not match its seal is not previewed; verified, it is not refused for its seal")]
    public async Task AnEngineActionThatIsNotVerified_IsNotEvaluated()
    {
        var h = await WithIntentsAsync();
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

        var refusal = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Refusal;

        (refusal!.Status, refusal.ErrorCode).Should().Be((422, ExecutorCodes.SealRefused));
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
        var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, rig.Time, NullLogger<InteractiveRulesService>.Instance);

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
        var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, rig.Time, NullLogger<InteractiveRulesService>.Instance);

        var result = await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(right), Caller, CancellationToken.None);

        result.Refusal!.Status.Should().Be(503);
        result.Refusal.ErrorCode.Should().Be(InteractiveCodes.ReleaseUnavailable);
        result.Refusal.ReasonCode.Should().Be("rules.release.unknown_marker");
    }

    [Fact(DisplayName = "408 NFR-02 smoke: a preview, in process, stays far under 1 s at p95 (the real p95 on DEV is task 018's)")]
    public async Task LatencySmoke_Preview_IsFarUnderOneSecond()
    {
        var h = await WithIntentsAsync();
        var service = h.Service();
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var previewMs = new List<double>();

        for (var i = 0; i < 100; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            (await service.PreviewAsync(EvaluationRig.ActionId, h.Preview(preview.AsOfDate), Caller, CancellationToken.None)).Value.Should().NotBeNull();
            previewMs.Add(watch.Elapsed.TotalMilliseconds);
        }

        double P(List<double> v, double q) => v.Order().ElementAt((int)Math.Ceiling(q * v.Count) - 1);
        output.WriteLine($"LATENCY preview p50={P(previewMs, .5):F2} ms p95={P(previewMs, .95):F2} ms; n=100");
        P(previewMs, .95).Should().BeLessThan(1000);
    }

    // ── Draft (task 408b-2) ──────────────────────────────────────────────────────────────────────────────────

    private static readonly DateOnly BaseDay = DateOnly.FromDateTime(BaseDate);

    private static EvaluationAction Drafted(Harness h, Guid id) => new()
    {
        ActionId = id.ToString("D"),
        TypeCode = h.Rig.Rows.Rows[EvaluationRig.ActionId].GetAttributeValue<string>("sprk_eventtypecode"),
        BaseDate = NodaTime.LocalDate.FromDateOnly(BaseDay),
    };

    [Fact(DisplayName = "408b-2: the draft of an Action that is not recorded is the plan its preview shows once it is: same hash, the facts read as the caller, no read of the Action and nothing written")]
    public async Task Draft_IsThePreviewsPlan()
    {
        var h = await WithIntentsAsync();
        var preview = (await h.Service().PreviewAsync(EvaluationRig.ActionId, h.Preview(), Caller, CancellationToken.None)).Value!;
        var action = Drafted(h, EvaluationRig.ActionId);
        h.Rig.Rows.Rows.Remove(EvaluationRig.ActionId, out _);
        var calls = h.Rig.Rows.Calls.Count;
        h.Facts.Queue.Clear();

        var draft = (await h.Service().DraftAsync(action, h.RightId, Caller, CancellationToken.None)).Value!;

        PlanJson.Hash(draft.Plan).Should().Be(preview.PlanHash);
        draft.Catalog.Should().NotBeNull();
        var request = h.Facts.Requests.Should().ContainSingle().Subject;
        (request.Caller.Kind, request.Caller.User, request.ActionId, request.RightId).Should().Be((FactCallerKind.User, Caller, EvaluationRig.ActionId.ToString("D"), h.RightId));
        h.Rig.Rows.Calls.Should().HaveCount(calls, "neither the Action nor a run is read or written");
    }

    [Fact(DisplayName = "408b-2: the ids of a draft's Tasks are those of the Action id it is made for, and its blocks are that Action's")]
    public async Task Draft_IsOfTheGivenActionId()
    {
        var h = await CreateAsync(p => p.Intents.OfType<CreateTaskIntent>().Any());
        var id = Guid.NewGuid();

        var one = (await h.Service().DraftAsync(Drafted(h, id), h.RightId, Caller, CancellationToken.None)).Value!.Plan;
        var other = (await h.Service().DraftAsync(Drafted(h, Guid.NewGuid()), h.RightId, Caller, CancellationToken.None)).Value!.Plan;

        one.Source.ActionId.Should().Be(id.ToString("D"));
        one.Intents.Select(i => i.IntentId).Should().NotBeEmpty().And.NotIntersectWith(other.Intents.Select(i => i.IntentId));
        var task = one.Intents.OfType<CreateTaskIntent>().First();
        task.BlockId.Should().Be(Spaarke.Rules.Evaluation.BlockKeys.BlockId(id.ToString("D"), task.Rule.RuleKey, task.Rule.Version));
    }

    [Fact(DisplayName = "408b-2: a draft on a right the person cannot read is the uniform not-found, and with no release it is a 503; an Action with no id is a programming fault")]
    public async Task Draft_ThatCannotBeMade_IsRefused()
    {
        var h = await WithIntentsAsync();
        var action = Drafted(h, Guid.NewGuid());
        h.Facts.Answer = _ => FactResolution.NotFound;

        (await h.Service().DraftAsync(action, h.RightId, Caller, CancellationToken.None)).Refusal.Should().Be(InteractiveRefusal.NotFound);

        var empty = await EvaluationRig.CreateAsync(importRelease: false);
        var service = new InteractiveRulesService(empty.Rows.Service, empty.Facts, empty.Store.Store, empty.Time, NullLogger<InteractiveRulesService>.Instance);
        var refusal = (await service.DraftAsync(action, h.RightId, Caller, CancellationToken.None)).Refusal!;
        (refusal.Status, refusal.ErrorCode).Should().Be((503, InteractiveCodes.ReleaseUnavailable));

        var none = new EvaluationAction { ActionId = Guid.Empty.ToString("D"), TypeCode = action.TypeCode, BaseDate = action.BaseDate };
        await FluentActions.Awaiting(() => service.DraftAsync(none, h.RightId, Caller, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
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
}
