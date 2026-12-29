using System.Net;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>Task 035: the person-answers route is asked, and nothing but its answer names a person. The tries of a call are
/// <see cref="OwnerAnswersClientTests"/>': both clients share them.</summary>
public sealed class PersonAnswersClientTests
{
    private static readonly Guid Batch = Guid.Parse("03500000-0000-4000-8000-000000000004");

    private readonly PersonAnswersRoute _route = new();
    private readonly TestLogs _logs = new();

    private Task<IReadOnlyDictionary<PersonQuestion, PersonAnswer>> AskAsync(
        IReadOnlyCollection<PersonQuestion> questions, OwnerAnswerUse use = OwnerAnswerUse.Write) =>
        _route.Client(_logs).AskAsync(Batch, questions, use, CancellationToken.None);

    [Fact]
    public async Task AskAsync_PostsEachDistinctQuestionOnceWithTheJobsToken()
    {
        var (contact, user, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _route.Resolved("able@example.test", contact, user);
        _route.Resolved("P-1", other);
        var (able, key) = (PersonQuestion.User("able@example.test"), PersonQuestion.Contact("P-1"));

        var answers = await AskAsync([able, key, PersonQuestion.User("able@example.test")]);

        answers.Should().Equal(new Dictionary<PersonQuestion, PersonAnswer>
        {
            [able] = new(PersonAnswerState.Resolved, contact, user),
            [key] = new(PersonAnswerState.Resolved, other),
        });
        var call = _route.Calls.Should().ContainSingle().Subject;
        (call.Address, call.Authorization).Should().Be(($"https://bff.example.test/api/onboarding/batches/{Batch:D}/person-answers", "Bearer synthetic-token"));
        call.Request.Entries.Select(entry => (entry.Upn, entry.SourceKey)).Should().Equal(("able@example.test", null), (null, "P-1"));
    }

    [Fact]
    public async Task AskAsync_MoreThanOneCallHolds_AsksInParts()
    {
        var answers = await AskAsync([.. Enumerable.Range(0, 450).Select(n => PersonQuestion.Contact($"P-{n}"))]);

        _route.Calls.Select(call => call.Request.Entries.Count).Should().Equal(200, 200, 50);
        answers.Should().HaveCount(450);
        answers.Values.Should().OnlyContain(answer => answer.Code == "contact-not-found");
    }

    [Fact]
    public async Task AskAsync_FailedPart_IsUndecidedAfterItsTries()
    {
        for (var i = 0; i < 4; i++)
        {
            _route.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);
        }

        var question = PersonQuestion.User("able@example.test");

        (await AskAsync([question]))[question].Should().Be(PersonAnswer.Undecided);

        _route.Calls.Should().HaveCount(4);
        _logs.Lines.Should().Contain("Person answers: the call failed (503) after 4 attempt(s).")
            .And.Contain("Person answers: 1 question(s), 1 undecided.");
    }

    [Fact]
    public async Task AskAsync_AnswersOfAStagedBatch_CountForThePreviewOnly()
    {
        _route.BatchStatus = OwnerAnswersContract.StagedStatus;
        var question = PersonQuestion.Contact("P-1");

        (await AskAsync([question]))[question].Should().Be(PersonAnswer.Undecided);
        (await AskAsync([question], OwnerAnswerUse.Preview))[question].Code.Should().Be("contact-not-found");
    }

    [Theory]
    [InlineData(" able@example.test", null, "upn")]
    [InlineData("able\u0001@example.test", null, "upn")]
    [InlineData(null, "P/1", "sourceKey")]
    public async Task AskAsync_QuestionTheRouteWouldRefuse_ThrowsBeforeTheFirstCall(string? upn, string? key, string member)
    {
        var wrong = upn is null ? PersonQuestion.Contact(key!) : PersonQuestion.User(upn);
        var questions = Enumerable.Range(0, 200).Select(n => PersonQuestion.Contact($"P-{n}")).Append(wrong).ToList();

        var thrown = await FluentActions.Awaiting(() => AskAsync(questions)).Should().ThrowAsync<ArgumentException>();

        thrown.Which.Message.Should().Contain($"'{member}'").And.NotContain("able").And.NotContain("P/1");
        _route.Calls.Should().BeEmpty();
    }

    [Fact]
    public void PrintedQuestion_DoesNotNameThePerson()
    {
        (PersonQuestion.User("able@example.test").ToString(), PersonQuestion.Contact("P-1").ToString()).Should().Be(("by user name", "by source key"));
    }
}
