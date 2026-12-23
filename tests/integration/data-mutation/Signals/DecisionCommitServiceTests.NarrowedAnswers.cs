using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Domain.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// #4478: what the commit answers, over the REAL <see cref="DecisionCommitService"/> and its serialized ledger, through REST and the MCP
/// tool. A caller who is not a resolved internal systemuser is given the statuses and codes, and the entity and id of a record its own token
/// wrote; every other record is unnamed and every detail is one fixed text, on every exit, the first time and on a repeat. An internal
/// systemuser's answer is unchanged (its bytes are pinned by <c>SignalRoutesContractBaselineTests</c>).
/// </summary>
public sealed partial class DecisionCommitServiceTests
{
    private const string AnswerMarker = "ZQX4478";

    /// <summary>Nothing the application wrote in <see cref="PathBReview"/>: its ids and its tables, and the marker text.</summary>
    private static readonly string[] NeverInANarrowedAnswer =
    [
        AnswerMarker, RevisionId.ToString("D"), TodoId.ToString("D"), ServiceRequestId.ToString("D"), CommunicationId.ToString("D"),
        "sprk_budgetrevision", "sprk_todo", "sprk_servicerequest", "sprk_communication", "writer",
    ];

    /// <summary>One commit's whole answer on one surface.</summary>
    private static async Task<(int Status, string Body)> AnswerAsync(string surface, Rig rig, DecisionReview review, HttpContext? http = null)
    {
        http ??= Http();
        http.TraceIdentifier = "trace-4478";
        if (surface == "mcp")
        {
            var result = await CompleteTool(rig, review, http);
            return (result.IsError == true ? 1 : 0, JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
        }

        var rest = await DecisionCommitEndpoints.CommitDecisionAsync(Primary, review, http, CapabilityOver(rig), CancellationToken.None);
        using var body = new MemoryStream();
        var response = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(), Response = { Body = body } };
        await rest.ExecuteAsync(response);
        return (response.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    /// <summary>The result (REST 200, or the tool's structured content) or the failure's own members, whichever the body carries.</summary>
    private static JsonNode Facts(string surface, string body)
    {
        var root = JsonNode.Parse(body)!;
        if (surface == "rest") return root;
        var content = root["structuredContent"]!;
        return content["partial"] ?? content;
    }

    /// <summary>The existing contract marks a repeat (<c>replayed</c>, a stored failure's 409, the tool's one fixed sentence); everything else
    /// must be equal, byte for byte.</summary>
    private static string WithoutTheRepeatMark(string body) =>
        System.Text.RegularExpressions.Regex.Replace(
            body, """\x22replayed":(true|false)|"status":\d+|"type":"https?:[^"]*\x22|"text":"Decision (already )?recorded[^"]*\x22""", "-");

    public static TheoryData<string, string> NarrowedOnBothSurfaces
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var caller in CallerDouble.Narrowed)
            {
                data.Add(caller, "rest");
                data.Add(caller, "mcp");
            }

            return data;
        }
    }

    private static void AssertNarrowed(string body)
    {
        foreach (var never in NeverInANarrowedAnswer)
            body.Should().NotContainEquivalentOf(never);
    }

    [Theory(DisplayName = "4478: a recorded decision names only what the narrowed caller wrote, first and repeated")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_Recorded_ANarrowedCaller_IsGivenOnlyItsOwnWrites_FirstAndRepeated(string caller, string surface)
    {
        var rig = new Rig { Reader = new(caller) };
        var review = PathBReview();

        var first = await AnswerAsync(surface, rig, review);
        rig.Reader.Lookups.Should().Be(1);
        var again = await AnswerAsync(surface, rig, review);

        rig.Records.Should().ContainSingle();
        Count(rig, "execute:revise-budget").Should().Be(1, "the second answer is the repeat's");
        AssertNarrowed(first.Body);
        AssertNarrowed(again.Body);
        WithoutTheRepeatMark(again.Body).Should().Be(WithoutTheRepeatMark(first.Body));

        var facts = Facts(surface, first.Body);
        facts["decisionRecordId"]!.GetValue<Guid>().Should().Be(RecordId);
        facts["steps"]!.AsArray().Select(s => (s!["code"]!.GetValue<string>(), s["status"]!.GetValue<string>(), s["written"]!.AsArray().Count))
            .Should().Equal(("revise-budget", "Done", 2), ("add-todo", "Done", 1), ("send-budget-inquiry", "Done", 2));
        facts["steps"]![0]!["written"]!.ToJsonString().Should().Be($$"""[{},{"entity":"sprk_budget","id":"{{Budget:D}}"}]""", "the amount is the caller's own write");
        facts["followOns"]!.ToJsonString().Should().Be("[{}]");
    }

    [Theory(DisplayName = "4478: a recorded decision with no next step still names only what the narrowed caller wrote")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_RecordedWithNoNextStep_ANarrowedCaller_IsGivenOnlyItsOwnWrites(string caller, string surface)
    {
        // No follow-on and no text: the step's written records are all there is to narrow.
        var rig = new Rig { Reader = new(caller) };

        var body = (await AnswerAsync(surface, rig, PathBReview(inquiry: false, todo: false))).Body;

        rig.Records.Should().ContainSingle();
        AssertNarrowed(body);
        var facts = Facts(surface, body);
        facts["decisionRecordId"]!.GetValue<Guid>().Should().Be(RecordId);
        facts["followOns"]!.AsArray().Should().BeEmpty();
        facts["steps"]!.AsArray().Should().ContainSingle()
            .Which!["written"]!.ToJsonString().Should().Be($$"""[{},{"entity":"sprk_budget","id":"{{Budget:D}}"}]""");
    }

    [Theory(DisplayName = "4478 must-not-fire: an internal caller is given every record, and no writer mark")]
    [InlineData("rest")]
    [InlineData("mcp")]
    public async Task Answer_Recorded_AnInternalCaller_IsGivenEveryRecord(string surface)
    {
        var rig = new Rig();
        var review = PathBReview();

        var first = await AnswerAsync(surface, rig, review);
        rig.Reader.Lookups.Should().Be(1, "asked once for the whole operation");
        var again = await AnswerAsync(surface, rig, review);

        first.Body.Should().NotContainEquivalentOf("writer").And.NotContain(DecisionCommitAnswer.WithheldDetail);
        WithoutTheRepeatMark(again.Body).Should().Be(WithoutTheRepeatMark(first.Body));
        var facts = Facts(surface, first.Body);
        facts["steps"]!.AsArray().SelectMany(s => s!["written"]!.AsArray()).Select(w => w!.ToJsonString()).Should().Equal(
            Named("sprk_budgetrevision", RevisionId), Named("sprk_budget", Budget),
            Named("sprk_todo", TodoId), Named("sprk_servicerequest", ServiceRequestId), Named("sprk_communication", CommunicationId));
        facts["followOns"]!.ToJsonString().Should().Be($"[{Named("sprk_todo", TodoId)}]");

        static string Named(string entity, Guid id) => $$"""{"entity":"{{entity}}","id":"{{id:D}}"}""";
    }

    /// <summary>The last step fails after the others landed: the text is a route core's, and the row it may have written is named.</summary>
    private static Rig InquiryFailsAfterTheOthersLanded(string caller = "internal")
    {
        var rig = new Rig { Reader = new(caller) };
        rig.Executors["send-budget-inquiry"].Result = DecisionActionOutcome.Failed(
            "send-budget-inquiry", DecisionActionReasons.WriteFailed, $"{AnswerMarker} said the core about {ServiceRequestId:D}", possiblyWritten: [LandedServiceRequest])
            with
        { Warning = $"{AnswerMarker} is not a code" };
        return rig;
    }

    [Theory(DisplayName = "4478: a failure after writes landed says how many, names only the caller's own, and carries the fixed text")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_Failed_ANarrowedCaller_IsGivenTheStepsWithoutTheirText_FirstAndRepeated(string caller, string surface)
    {
        var rig = InquiryFailsAfterTheOthersLanded(caller);
        var review = PathBReview();

        var first = await AnswerAsync(surface, rig, review);
        var again = await AnswerAsync(surface, rig, review);

        AssertNarrowed(first.Body);
        AssertNarrowed(again.Body);
        WithoutTheRepeatMark(again.Body).Should().Be(WithoutTheRepeatMark(first.Body));
        first.Body.Should().Contain(DecisionActionReasons.WriteFailed);
        var facts = Facts(surface, first.Body);
        facts["failedStep"]!.GetValue<int>().Should().Be(4);
        facts["landed"]!.ToJsonString().Should().Be($$"""[{},{"entity":"sprk_budget","id":"{{Budget:D}}"},{}]""");
        facts["possiblyLanded"]!.ToJsonString().Should().Be("[{}]");
        if (surface == "rest")
        {
            facts["detail"]!.GetValue<string>().Should().Be(DecisionCommitAnswer.WithheldDetail);
            facts["steps"]!.AsArray().Select(s => s!["detail"]?.GetValue<string>()).Where(d => d is not null)
                .Should().NotBeEmpty().And.OnlyContain(d => d == DecisionCommitAnswer.WithheldDetail);
        }
    }

    [Theory(DisplayName = "4478 must-not-fire: an internal caller still reads the failure's text and its records")]
    [InlineData("rest")]
    [InlineData("mcp")]
    public async Task Answer_Failed_AnInternalCaller_IsUnchanged(string surface)
    {
        var body = (await AnswerAsync(surface, InquiryFailsAfterTheOthersLanded(), PathBReview())).Body;

        var facts = Facts(surface, body);
        facts["landed"]!.AsArray().Select(l => l!["id"]!.GetValue<Guid>()).Should().Equal(RevisionId, Budget, TodoId);
        facts["possiblyLanded"]!.AsArray().Single()!["id"]!.GetValue<Guid>().Should().Be(ServiceRequestId);
        if (surface == "rest") facts["detail"]!.GetValue<string>().Should().Contain($"{AnswerMarker} said the core");
    }

    [Theory(DisplayName = "4478: a refusal keeps its reason code and status and carries the fixed text")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_Refused_ANarrowedCaller_IsGivenTheCodeAndTheFixedText(string caller, string surface)
    {
        var inner = await RefusedAsync("internal");
        var body = await RefusedAsync(caller);

        AssertNarrowed(body.Body);
        body.Status.Should().Be(inner.Status);
        body.Body.Should().Contain(DecisionActionReasons.InvalidState);
        if (surface == "rest")
        {
            inner.Body.Should().Contain(AnswerMarker, "an internal caller reads why");
            JsonNode.Parse(body.Body)!["detail"]!.GetValue<string>().Should().Be(DecisionCommitAnswer.WithheldDetail);
        }

        Task<(int Status, string Body)> RefusedAsync(string who)
        {
            var rig = new Rig { Reader = new(who) };
            rig.Executors["revise-budget"].Refusal = DecisionActionOutcome.Refused(
                "revise-budget", DecisionActionReasons.InvalidState, $"{AnswerMarker}: revision {RevisionId:D} is pending");
            return AnswerAsync(surface, rig, PathBReview());
        }
    }

    [Theory(DisplayName = "4478: an item another user holds is held by \"Another user\", with no name and no time")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_HeldByAnother_ANarrowedCaller_IsGivenNoNameAndNoTime(string caller, string surface)
    {
        var body = (await HeldAsync(caller)).Body;

        AssertNarrowed(body);
        body.Should().Contain(DecisionCommitReasons.ReviewUnfinished).And.NotContain("UTC").And.NotContain("2026-10-11");
        if (surface == "rest")
        {
            JsonNode.Parse(body)!["detail"]!.GetValue<string>()
                .Should().Be("Another user started a decision on this item that is unfinished. Ask them to finish it first. Nothing was done.");
            (await HeldAsync("internal")).Body.Should().Contain($"{AnswerMarker} Author started a decision on this item on 2026-10-11 12:00 UTC");
        }

        async Task<(int Status, string Body)> HeldAsync(string who)
        {
            var rig = new Rig { Reader = new(who) };
            rig.Executors["send-budget-inquiry"].Result = InquiryFailed(DecisionSendFailure.NotSent);
            await rig.CommitAsync(PathBReview(), http: SignedInAs(CallerOid, $"{AnswerMarker} Author"));
            return await AnswerAsync(surface, rig, PathBReview(), SignedInAs(Guid.Parse("c0430000-0000-4000-8000-00000000c478"), "Someone Else"));
        }

        static HttpContext SignedInAs(Guid oid, string name)
        {
            var http = Http();
            http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new("tid", Tenant), new("oid", oid.ToString("D")), new("name", name)], "test"));
            return http;
        }
    }

    [Theory(DisplayName = "4478: a record whose writer the executor did not state is not named (the default)")]
    [MemberData(nameof(NarrowedOnBothSurfaces))]
    public async Task Answer_ARecordWithNoStatedWriter_IsNotNamed(string caller, string surface)
    {
        // What a new executor produces when its author does not think about the writer: the ref as constructed.
        var rig = new Rig { Reader = new(caller) };
        rig.Executors["add-todo"].Result = DecisionActionOutcome.Done("add-todo", new DecisionRecordRef("sprk_todo", TodoId));

        var body = (await AnswerAsync(surface, rig, PathBReview())).Body;

        AssertNarrowed(body);
        Facts(surface, body)["steps"]!.AsArray().Single(s => s!["code"]!.GetValue<string>() == "add-todo")!["written"]!.ToJsonString().Should().Be("[{}]");
    }

    [Fact(DisplayName = "4478: the ledger holds the full outcome with its writers, so the reader of a repeat decides what it says")]
    public async Task Ledger_CarriesTheWriters_AndTheNarrowingIsNotStored()
    {
        var external = new Rig { Reader = new("external") };
        var review = PathBReview();
        await external.CommitAsync(review);

        var stored = (await StoredAsync(external, review)).ToJsonString();
        stored.Should().Contain(RevisionId.ToString("D")).And.Contain(TodoId.ToString("D"));
        JsonNode.Parse(stored)!["outcome"]!["steps"]!.AsArray().SelectMany(s => s!["written"]!.AsArray())
            .Select(w => (DecisionRefWriter)w!["writer"]!.GetValue<int>())
            .Should().Equal(DecisionRefWriter.Application, DecisionRefWriter.Caller, DecisionRefWriter.Application, DecisionRefWriter.Application, DecisionRefWriter.Application);
        JsonNode.Parse(stored)!["outcome"]!["followOns"]!.AsArray().Single()!["writer"]!.GetValue<int>().Should().Be((int)DecisionRefWriter.Application);
    }

    public static TheoryData<string, string, bool> FailedLookupsOnBothSurfaces
    {
        get
        {
            var data = new TheoryData<string, string, bool>();
            foreach (var caller in CallerDouble.Faults)
                foreach (var surface in new[] { "rest", "mcp" })
                    foreach (var stepFails in new[] { false, true })
                        data.Add(caller, surface, stepFails);
            return data;
        }
    }

    [Theory(DisplayName = "4478: a caller lookup that fails after the writes narrows this answer only: the full outcome is stored, and a repeat once it answers internal is the full first answer")]
    [MemberData(nameof(FailedLookupsOnBothSurfaces))]
    public async Task Answer_TheLookupFailsAfterTheWrites_ThenAnswersInternal_TheRepeatIsTheFullFirstAnswer(string caller, string surface, bool stepFails)
    {
        var review = PathBReview();
        var full = await AnswerAsync(surface, NewRig("internal"), review);
        var rig = NewRig(caller);
        var writesAtTheLookup = -1;
        rig.Reader.OnLookup = () => writesAtTheLookup = rig.Writes.Count();

        var first = await AnswerAsync(surface, rig, review);
        var writes = rig.Writes.ToList();

        writesAtTheLookup.Should().Be(writes.Count).And.BePositive("the lookup failed after every write");
        first.Status.Should().Be(full.Status, "what happened is still answered");
        AssertNarrowed(first.Body);
        var stored = (await StoredAsync(rig, review)).ToJsonString();
        foreach (var id in new[] { RevisionId, Budget, TodoId, ServiceRequestId })
            stored.Should().Contain(id.ToString("D"));
        stored.Should().NotContain(DecisionCommitAnswer.WithheldDetail);
        if (stepFails) stored.Should().Contain(AnswerMarker, "the step's own text is stored");

        rig.Reader.Caller = "internal";
        var again = await AnswerAsync(surface, rig, review);

        WithoutTheRepeatMark(again.Body).Should().Be(WithoutTheRepeatMark(full.Body));
        rig.Writes.Should().Equal(writes, "a repeat writes nothing");

        Rig NewRig(string who) => stepFails ? InquiryFailsAfterTheOthersLanded(who) : new Rig { Reader = new(who) };
    }

    [Fact(DisplayName = "4478: an outcome stored without a writer mark is answered with no record named")]
    public async Task Ledger_AnEntryWithNoWriterMark_NamesNoRecord()
    {
        var rig = new Rig { Reader = new("external") };
        var review = PathBReview();
        await rig.CommitAsync(review);
        var older = JsonNode.Parse(System.Text.RegularExpressions.Regex.Replace((await StoredAsync(rig, review)).ToJsonString(), ""","writer":\d""", ""))!;
        older.ToJsonString().Should().NotContain("writer").And.Contain(Budget.ToString("D"));
        await rig.Ledger.SetAsync(Tenant, DecisionCommitService.LedgerResource, $"{CallerOid:D}:{review.ReviewId:D}", DecisionCommitService.LedgerVersion, older);

        var again = await rig.CommitAsync(review);

        again.Replayed.Should().BeTrue();
        again.Steps.SelectMany(s => s.Written).Concat(again.FollowOns).Should().HaveCount(6).And.OnlyContain(r => r == DecisionCommitRef.Withheld);
    }

    [Fact(DisplayName = "4478: the plan's unfinished review carries the failure as the commit answered it")]
    public async Task Unfinished_ForANarrowedCaller_CarriesTheNarrowedFailure()
    {
        var rig = new Rig { Reader = new("external") };
        rig.Executors["send-budget-inquiry"].Result = InquiryFailed(DecisionSendFailure.NotSent);
        await rig.CommitAsync(PathBReview());

        var unfinished = await rig.Service().ReadUnfinishedAsync(Http(), Primary, CancellationToken.None);

        var failure = JsonSerializer.Serialize(unfinished!.Failure, RestWire);
        AssertNarrowed(failure);
        unfinished.Failure.Detail.Should().Be(DecisionCommitAnswer.WithheldDetail);
        unfinished.Failure.Landed.Should().HaveCount(4).And.Contain(new DecisionCommitRef("sprk_budget", Budget));
        unfinished.Failure.Resumable.Should().BeTrue();
    }

    [Fact(DisplayName = "4478: a narrowed caller's resume still reuses the landed service request")]
    public async Task Resume_ForANarrowedCaller_ReusesWhatLanded()
    {
        var rig = new Rig { Reader = new("external") };
        rig.Executors["send-budget-inquiry"].Result = InquiryFailed(DecisionSendFailure.NotSent);
        var review = PathBReview();
        await rig.CommitAsync(review);

        rig.Executors["send-budget-inquiry"].Result = null;
        var retried = await rig.CommitAsync(review with { Retry = true });

        retried.Status.Should().Be(DecisionCommitStatus.Recorded);
        rig.Executors["send-budget-inquiry"].Requests[1].Landed.Should().Equal(LandedServiceRequest);
    }

    [Fact(DisplayName = "4478: an answer with nothing to narrow asks nothing about the caller, and one whose lookup is cancelled is narrowed")]
    public async Task Answer_AsksLazily_AndACancelledLookupIsNarrowed()
    {
        var asked = 0;
        var bare = new DecisionCommitResult { Status = DecisionCommitStatus.NotFound, Warnings = ["share_sync_failed"] };
        await DecisionCommitAnswer.ForCallerAsync(bare, new(() => { asked++; return Task.FromResult(true); }));
        asked.Should().Be(0);

        var answered = await DecisionCommitAnswer.ForCallerAsync(
            bare with { Detail = AnswerMarker, Warnings = ["share_sync_failed", $"{AnswerMarker} text"] },
            new(() => Task.FromCanceled<bool>(new CancellationToken(canceled: true))));

        answered.Detail.Should().Be(DecisionCommitAnswer.WithheldDetail);
        answered.Warnings.Should().Equal("share_sync_failed", DecisionCommitAnswer.WithheldWarning);
    }

    [Theory(DisplayName = "4478: a result with only one member to narrow is narrowed, whichever member it is")]
    [InlineData("Detail")]
    [InlineData("Landed")]
    [InlineData("PossiblyLanded")]
    [InlineData("FollowOns")]
    [InlineData("Steps.Detail")]
    [InlineData("Steps.Written")]
    [InlineData("Steps.PossiblyWritten")]
    [InlineData("Steps.Warning")]
    [InlineData("Signals.Warning")]
    [InlineData("Warnings")]
    public async Task Answer_WithOnlyOneMemberToNarrow_IsNarrowed(string member)
    {
        DecisionCommitRef[] named = [new("sprk_todo", TodoId) { Writer = DecisionRefWriter.Application }];
        DecisionCommitRef[] withheld = [DecisionCommitRef.Withheld];
        var text = $"{AnswerMarker} text";
        var asked = 0;

        var answered = await DecisionCommitAnswer.ForCallerAsync(
            With(named, text, text), new(() => { asked++; return Task.FromResult(true); }));

        asked.Should().Be(1);
        answered.Should().BeEquivalentTo(
            With(withheld, DecisionCommitAnswer.WithheldDetail, DecisionCommitAnswer.WithheldWarning), o => o.WithStrictOrdering());

        // The same result twice: as the commit built it, and as a narrowed caller reads it. Only the named member is set.
        DecisionCommitResult With(DecisionCommitRef[] refs, string detail, string warning)
        {
            var bare = new DecisionCommitResult { Status = DecisionCommitStatus.Failed };
            var step = new DecisionCommitStep("action:add-todo", "add-todo", 3, "Failed", [], [], null, null);
            return member switch
            {
                "Detail" => bare with { Detail = detail },
                "Landed" => bare with { Landed = refs },
                "PossiblyLanded" => bare with { PossiblyLanded = refs },
                "FollowOns" => bare with { FollowOns = refs },
                "Steps.Detail" => bare with { Steps = [step with { Detail = detail }] },
                "Steps.Written" => bare with { Steps = [step with { Written = refs }] },
                "Steps.PossiblyWritten" => bare with { Steps = [step with { PossiblyWritten = refs }] },
                "Steps.Warning" => bare with { Steps = [step with { Warning = warning }] },
                "Signals.Warning" => bare with { Signals = [new(Primary, "Unchanged", warning)] },
                "Warnings" => bare with { Warnings = [warning] },
                _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
            };
        }
    }

    private static async Task<JsonNode> StoredAsync(Rig rig, DecisionReview review) =>
        (await rig.Ledger.GetAsync<JsonNode>(
            Tenant, DecisionCommitService.LedgerResource, $"{CallerOid:D}:{review.ReviewId:D}", DecisionCommitService.LedgerVersion))!;
}
