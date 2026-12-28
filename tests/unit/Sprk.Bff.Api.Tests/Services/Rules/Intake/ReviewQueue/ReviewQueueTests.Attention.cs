using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

// Task 500b: the cases a docketing administrator has to look at.
public sealed partial class ReviewQueueTests
{
    private CandidateCase Case(string kind = CandidateCaseKind.Deleted, Guid? candidate = null, Guid? right = null, string? reason = null)
    {
        var one = new CandidateCase(candidate ?? Guid.NewGuid(), kind, reason, right ?? Cand.Right);
        _store.RegisterCases.Add(one);
        return one;
    }

    private Task<AttentionPage?> AttentionAsync(int pageSize = 25, string? continuation = null, string person = "oid-a") =>
        Service().AttentionAsync(pageSize, continuation, Person(person), CancellationToken.None);

    [Fact(DisplayName = "500b must-fire: every kind of case of a readable right is listed with its id, kind, reason code and right, and nothing else")]
    public async Task Attention_ListsEveryKind()
    {
        CandidateCase[] cases =
        [
            Case(), Case(CandidateCaseKind.RowRefused, reason: "seal_mismatch"), Case(CandidateCaseKind.ReviewerCannotRead), Case(CandidateCaseKind.EventNotTold),
        ];
        var stopped = Cand.Candidate() with { State = CandidateState.Confirmed, StopReason = "right_closed" };
        _store.Put(stopped);

        var page = await AttentionAsync();

        page!.Cases.Should().BeEquivalentTo([.. cases, new CandidateCase(stopped.Id, "confirmationStopped", "right_closed", stopped.RightId)]);
        (page.NotAllShown, page.Continuation).Should().Be((false, null));
        JsonDocument.Parse(JsonSerializer.Serialize(page.Cases[0], JsonSerializerOptions.Web)).RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("candidateId", "kind", "reason", "rightId");
    }

    [Theory(DisplayName = "500b must-fire: a case of a right the caller cannot read, or that nobody answered for, is only said to be there")]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public async Task Attention_OfAnotherRight_IsOneFlag(bool faults, int hidden)
    {
        var shown = Case();
        for (var i = 0; i < hidden; i++)
            Case(right: Cand.OtherRight);
        if (faults)
            _access.FaultedRights.Add(Cand.OtherRight);
        else
            _access.Walled.Add(Cand.OtherRight);

        var page = await AttentionAsync();

        JsonSerializer.Serialize(page, JsonSerializerOptions.Web).Should()
            .Be(JsonSerializer.Serialize(new AttentionPage([shown], null, true), JsonSerializerOptions.Web), "the answer does not depend on how many there are");
    }

    [Theory(DisplayName = "500b: the flag is set when the store left something out, and is not set otherwise")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Attention_SaysWhatTheStoreSays(bool leftOut)
    {
        _store.CasesLeftOut = leftOut;

        (await AttentionAsync()).Should().BeEquivalentTo(new AttentionPage([], null, leftOut));
    }

    [Fact(DisplayName = "500b must-fire: the pages hold every case once, a candidate's cases together, by candidate, with the same flag on each")]
    public async Task Attention_IsPagedByCandidate()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            Case(CandidateCaseKind.ReviewerCannotRead, id);
            Case(CandidateCaseKind.EventNotTold, id);
        }

        Case(right: Cand.OtherRight);
        _access.Walled.Add(Cand.OtherRight);
        var pages = new List<AttentionPage>();
        string? continuation = null;
        do
        {
            pages.Add((await AttentionAsync(2, continuation))!);
            continuation = pages[^1].Continuation;
        }
        while (continuation is not null && pages.Count < 10);

        pages.Select(p => p.Cases.Count).Should().Equal(4, 4, 2);
        pages.Should().OnlyContain(p => p.NotAllShown);
        pages.SelectMany(p => p.Cases).Select(c => (c.CandidateId, c.Kind)).Should()
            .Equal(ids.Order().SelectMany(id => new[] { (id, CandidateCaseKind.EventNotTold), (id, CandidateCaseKind.ReviewerCannotRead) }));
    }

    [Fact(DisplayName = "500b must-fire: a continuation of the attention list belongs to its caller and to this list")]
    public async Task Attention_ContinuationIsBound()
    {
        Case();
        Case();
        var own = (await AttentionAsync(1))!.Continuation!;

        (await AttentionAsync(1, own, "oid-b")).Should().BeNull();
        (await Service().LabelledExamplesAsync(1, own, Person(), CancellationToken.None)).Should().BeNull();
        (await ListAsync(Filter(1, own))).Should().BeNull();
        (await AttentionAsync(1, own))!.Cases.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: when no read check answers the list is unavailable, never empty")]
    public async Task Attention_WithoutAnyAnswer_IsUnavailable()
    {
        Case();
        _access.Faults = true;

        await FluentActions.Awaiting(() => AttentionAsync()).Should().ThrowAsync<CandidateUnavailableException>();
    }
}
