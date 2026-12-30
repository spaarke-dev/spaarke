using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpReinstatementSamples;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: the one reader of a right's lasting reinstatement (<see cref="IpReinstatementReader"/>): which records it
/// finds, which one is the latest, and what it answers when that one is not trusted or cannot be read. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpReinstatementReaderTests
{
    private static readonly Guid Right = Guid.Parse("a064e000-0000-4000-8000-0000000000d1");
    private static readonly Guid Other = Guid.Parse("a064e000-0000-4000-8000-0000000000d2");
    private static readonly Guid Bff = Guid.Parse("a064e000-0000-4000-8000-0000000000a2");
    private static readonly Guid BffApplication = Guid.Parse("a064e000-0000-4000-8000-0000000000c1");

    private readonly List<Entity> _records = [];
    private readonly List<string> _queried = [];
    private readonly Mock<ILogger<IpReinstatementReader>> _log = new();
    private int _writerLookups;
    private Func<CancellationToken, Task<Guid>>? _writer;
    private Func<QueryExpression, EntityCollection?>? _answer;

    private IpReinstatementReader NewReader()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                _queried.Add(query.EntityName);
                if (_answer is not null)
                    return _answer(query)!;
                return Answer(query);
            });
        return new IpReinstatementReader(entities.Object, ct =>
        {
            _writerLookups++;
            return _writer is null ? Task.FromResult(Writer) : _writer(ct);
        }, new HashSet<Guid> { BffApplication }, _log.Object);
    }

    /// <summary>Every line the reader itself logged: its level, its text and the exception handed to the log.</summary>
    private List<(LogLevel Level, string Text, object? Exception)> Lines() =>
        _log.Invocations.Select(i => ((LogLevel)i.Arguments[0], i.Arguments[2].ToString()!, (object?)i.Arguments[3])).ToList();

    private EntityCollection Answer(QueryExpression query) => QueriedColumns.Of(query, query.EntityName == "systemuser"
        ? new EntityCollection([new Entity("systemuser", Bff)])
        : new EntityCollection(_records.Where(r => InMemoryEntityWorld.Matches(r, query.Criteria)).ToList()));

    private async Task<IpLastingReinstatement> ReadAsync(CancellationToken ct = default)
    {
        var reader = NewReader();
        return (await reader.ReadAsync([Right], reader.NewIdentities(), IpReinstatementReader.EveryRecord, ct))[Right];
    }

    private static void ShouldBeNotTrusted(IpLastingReinstatement answer, Guid recordId, string code)
    {
        var notTrusted = answer.Should().BeOfType<IpLastingReinstatement.NotTrusted>().Subject;
        (notTrusted.RecordId, notTrusted.Code).Should().Be((recordId, code));
    }

    private Entity Add(int? lapsedPeriod, string reinstatedOn, string createdOn, string version)
    {
        var record = Record(Facts(Right, lapsedPeriod, reinstatedOn, version), createdOn);
        _records.Add(record);
        return record;
    }

    private static Entity ChangedByTheBff(Entity record)
    {
        record["modifiedby"] = new EntityReference("systemuser", Bff);
        return record;
    }

    [Fact]
    public async Task ARightWithoutARecord_HasNone()
    {
        _records.Add(Record(Facts(Other, 5)));

        (await ReadAsync()).Should().Be(new IpLastingReinstatement.None());
    }

    [Fact]
    public async Task OnlyTheWritersOwnReinstatementRecords_AreFound()
    {
        Add(5, "2026-12-01", "2026-12-02", "1")["createdby"] = new EntityReference("systemuser", Person);
        Add(5, "2026-12-01", "2026-12-02", "2")["createdonbehalfby"] = new EntityReference("systemuser", Person);

        (await ReadAsync()).Should().Be(new IpLastingReinstatement.None());
    }

    /// <summary>The query selects by nothing that can be changed afterwards: the right, who created the record, and on behalf of nobody.</summary>
    [Fact]
    public async Task TheQuery_AsksForTheRightsRecordsOfTheWriter_AndForNothingElse()
    {
        QueryExpression? sent = null;
        _answer = query => Answer(sent = query);
        var reader = NewReader();

        await reader.ReadAsync([Right, Other], reader.NewIdentities(), IpReinstatementReader.EveryRecord, default);

        sent!.EntityName.Should().Be("sprk_decisionrecord");
        (sent.TopCount, sent.LinkEntities.Count, sent.Criteria.Filters.Count, sent.Criteria.FilterOperator).Should().Be((null, 0, 0, LogicalOperator.And));
        sent.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator, string.Join(",", c.Values))).Should().Equal(
            ("sprk_regardingipright", ConditionOperator.In, $"{Right},{Other}"),
            ("createdby", ConditionOperator.Equal, $"{Writer}"),
            ("createdonbehalfby", ConditionOperator.Null, ""));
    }

    /// <summary>A latest record whose action code was changed is still a reinstatement, also when its facts can no longer be read, and no older one takes its place.</summary>
    [Theory]
    [InlineData("the snapshot as written", true)]
    [InlineData("the snapshot as written", false)]
    [InlineData("a snapshot without one of its facts", true)]
    [InlineData("a snapshot that is no longer JSON", true)]
    public async Task ALatestRecordWithAnotherActionCode_IsNotTrusted_AndTheOlderOneIsNotUsed(string snapshot, bool besideAnOlderOne)
    {
        if (besideAnOlderOne)
            Add(4, "2026-12-01", "2026-12-02", "1");
        var latest = Add(9, "2026-12-05", "2026-12-06", "2");
        latest["sprk_actioncode"] = "ip-close-abandoned";
        var written = (string)latest["sprk_factsnapshot"];
        latest["sprk_factsnapshot"] = snapshot switch
        {
            "a snapshot without one of its facts" => written.Replace("\"rowVersion\"", "\"other\""),
            "a snapshot that is no longer JSON" => written[..(written.IndexOf("reinstatedOn", StringComparison.Ordinal) + 20)],
            _ => written,
        };
        (IpReinstatementFacts.Parse((string)latest["sprk_factsnapshot"]) is null).Should().Be(snapshot != "the snapshot as written", "the test's premise");

        ShouldBeNotTrusted(await ReadAsync(), latest.Id, IpReinstatementRecord.OtherActionCode);
    }

    /// <summary>The right's other decisions are not reinstatements, whatever is wrong with them: a close, and a standing renewal decision.</summary>
    [Theory]
    [InlineData(false, "nothing")]
    [InlineData(true, "nothing")]
    [InlineData(false, "changed for a person")]
    [InlineData(true, "changed for a person")]
    [InlineData(false, "the last changer cannot be checked")]
    [InlineData(true, "the last changer cannot be checked")]
    [InlineData(true, "no facts that can be read")]
    public async Task TheRightsOtherDecisions_HaveNoEffect(bool reinstated, string wrong)
    {
        var latest = reinstated ? Add(4, "2026-12-01", "2026-12-02", "1") : null;
        foreach (var other in new[]
                 {
                     OtherDecision(Right, "ip-close-abandoned", new { rightId = Right, closedReason = "ABANDONED", stage = "CLOSED" }),
                     OtherDecision(Right, "ip-renewal-do-not-renew", new { renewalId = Other, rightId = Right, periodNumber = 5, standingDecision = "ABANDON", dueDate = "2026-12-20" }),
                 })
        {
            if (wrong == "changed for a person")
                ChangedForAPerson(other);
            if (wrong == "the last changer cannot be checked")
                ChangedByTheBff(other);
            if (wrong == "no facts that can be read")
                other["sprk_factsnapshot"] = "not json";
            _records.Add(other);
        }

        _answer = query => query.EntityName == "systemuser" ? throw new TimeoutException("scripted") : Answer(query);

        var answer = await ReadAsync();

        if (latest is null)
            answer.Should().Be(new IpLastingReinstatement.None());
        else
            answer.Should().BeOfType<IpLastingReinstatement.Found>().Which.Should().Match<IpLastingReinstatement.Found>(f => f.RecordId == latest.Id && f.OlderNotTrusted.Count == 0);
        _queried.Should().Equal("sprk_decisionrecord");
    }

    /// <summary>A person's text in another decision may name the fact, quoted or not: that decision stays another decision, whatever is wrong with it.</summary>
    [Theory]
    [InlineData("See reinstatedOn in the earlier record.")]
    [InlineData("The record says \"reinstatedOn\": \"2026-12-01\".")]
    public async Task AnotherDecisionWhoseTextNamesTheFact_HasNoEffect(string text)
    {
        var latest = Add(4, "2026-12-01", "2026-12-02", "1");
        _records.Add(ChangedForAPerson(OtherDecision(Right, "ip-close-abandoned", new { rightId = Right, closedReason = "ABANDONED", comment = text })));

        (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>().Which.Should().Match<IpLastingReinstatement.Found>(
            f => f.RecordId == latest.Id && f.OlderNotTrusted.Count == 0);
    }

    /// <summary>Two reinstatements of one date: the record created last counts, although its id sorts first.</summary>
    [Fact]
    public async Task OfTwoReinstatementsOfOneDate_TheOneCreatedLastCounts_NotTheOneWithTheHigherId()
    {
        var byId = new[] { "1", "2" }.OrderBy(version => Record(Facts(Right, 5, version: version)).Id).ToArray();
        var last = Add(9, "2026-12-10", "2026-12-12", byId[0]);
        var first = Add(4, "2026-12-10", "2026-12-11", byId[1]);
        last.Id.CompareTo(first.Id).Should().BeNegative("the test's premise");

        for (var order = 0; order < 2; order++, _records.Reverse())
        {
            var found = (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>().Subject;
            (found.RecordId, found.Facts.Answers.LapsedPeriod).Should().Be((last.Id, 9));
        }
    }

    /// <summary>The latest date of the office's decision; with the same date, the record created last. The order of the rows says nothing.</summary>
    [Theory]
    [InlineData("2026-12-01", "2026-12-20", "2026-12-10", "2026-12-11")] // the later decision was recorded first
    [InlineData("2026-12-10", "2026-12-11", "2026-12-10", "2026-12-12")] // the same date
    public async Task TheLaterOfTwoReinstatements_Counts(string earlierOn, string earlierCreated, string laterOn, string laterCreated)
    {
        Add(4, earlierOn, earlierCreated, "1");
        var later = Add(9, laterOn, laterCreated, "2");

        for (var order = 0; order < 2; order++, _records.Reverse())
        {
            var found = (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>().Subject;
            (found.RecordId, found.Facts, found.SkippedThroughPeriod).Should().Be((later.Id, Facts(Right, 9, laterOn, "2"), 9));
            found.OlderNotTrusted.Should().BeEmpty();
        }
    }

    /// <summary>Older than the trusted record of 2026-12-05, created 2026-12-06: only with an earlier or the same date AND created earlier.</summary>
    [Theory]
    [InlineData("2026-12-10", "2026-12-11")] // later by both
    [InlineData("2026-12-01", "2026-12-11")] // its own date says earlier, which proves nothing
    [InlineData("2026-12-10", "2026-12-01")] // it says later
    [InlineData("2026-12-01", "2026-12-06")] // created at the same time: not created earlier
    [InlineData("2026-12-05", "2026-12-06")] // the same by both
    public async Task ALatestRecordThatIsNotTrusted_IsTheAnswer_NotTheOlderOne(string on, string created)
    {
        Add(4, "2026-12-05", "2026-12-06", "1");
        var latest = ChangedForAPerson(Add(9, on, created, "2"));

        ShouldBeNotTrusted(await ReadAsync(), latest.Id, IpReinstatementRecord.ChangedCode);
    }

    [Fact]
    public async Task ARecordWhoseFactsCannotBeRead_CannotBePlaced_SoItIsNeverOlder()
    {
        Add(4, "2026-12-05", "2026-12-06", "1");
        var unreadable = Add(9, "2026-12-01", "2026-12-02", "2");
        unreadable["sprk_factsnapshot"] = "not json";

        ShouldBeNotTrusted(await ReadAsync(), unreadable.Id, IpReinstatementRecord.UnreadableFactsCode);
    }

    /// <summary>The answer names the record its code is about: of several that are not trusted, the one created last, in any order of the rows.</summary>
    [Fact]
    public async Task OfSeveralRecordsThatAreNotTrusted_TheOneCreatedLast_IsNamed_WithItsOwnCode()
    {
        ChangedForAPerson(Add(4, "2026-12-20", "2026-12-21", "1"));
        var last = Add(9, "2026-12-01", "2026-12-22", "2");
        last["sprk_factsnapshot"] = "not json";
        ChangedForAPerson(Add(5, "2026-12-10", "2026-12-11", "3"));

        for (var order = 0; order < 2; order++, _records.Reverse())
            ShouldBeNotTrusted(await ReadAsync(), last.Id, IpReinstatementRecord.UnreadableFactsCode);
    }

    /// <summary>Every record that was judged is listed, trusted or not, newest created first, in any order of the rows and from the one query.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)] // the older one is not trusted
    [InlineData(true, false)] // the latest is not trusted
    [InlineData(false, false)]
    public async Task EveryReinstatementRecordOfTheRight_IsListed_NewestCreatedFirst(bool olderIsTrusted, bool latestIsTrusted)
    {
        // The latest by the office's decision was recorded first when both are trusted: the list goes by the time of creation.
        var bothTrusted = olderIsTrusted && latestIsTrusted;
        var older = Add(4, "2026-12-01", bothTrusted ? "2026-12-20" : "2026-12-02", "1");
        var latest = Add(9, "2026-12-05", "2026-12-06", "2");
        _records.Add(OtherDecision(Right, "ip-close-abandoned", new { rightId = Right, closedReason = "ABANDONED", stage = "CLOSED" }));
        if (!olderIsTrusted)
            ChangedForAPerson(older);
        if (!latestIsTrusted)
            ChangedForAPerson(latest);
        (Guid, string?) olderListed = (older.Id, olderIsTrusted ? null : IpReinstatementRecord.ChangedCode);
        (Guid, string?) latestListed = (latest.Id, latestIsTrusted ? null : IpReinstatementRecord.ChangedCode);

        for (var order = 0; order < 2; order++, _records.Reverse())
        {
            _queried.Clear();
            var answer = await ReadAsync();

            (answer is IpLastingReinstatement.Found).Should().Be(latestIsTrusted);
            answer.Records.Should().Equal(bothTrusted ? [olderListed, latestListed] : [latestListed, olderListed]);
            _queried.Should().Equal("sprk_decisionrecord");
        }
    }

    [Fact]
    public async Task ARecordThatIsGone_IsNotListed_AndTheOtherIs()
    {
        var older = Add(4, "2026-12-01", "2026-12-02", "1");
        var latest = Add(9, "2026-12-05", "2026-12-06", "2");
        (await ReadAsync()).Records.Should().Equal((latest.Id, null), (older.Id, null));

        _records.Remove(latest);
        (await ReadAsync()).Records.Should().Equal((older.Id, null));

        _records.Remove(older);
        (await ReadAsync()).Records.Should().BeEmpty();
    }

    [Fact]
    public async Task EachRightOfABatch_ListsItsOwnRecordsOnly()
    {
        var own = Add(4, "2026-12-01", "2026-12-02", "1");
        var others = ChangedForAPerson(Record(Facts(Other, 7)));
        _records.Add(others);
        var third = Guid.Parse("a064e000-0000-4000-8000-0000000000d3");
        var reader = NewReader();

        var answers = await reader.ReadAsync([Right, Other, third], reader.NewIdentities(), IpReinstatementReader.EveryRecord, default);

        answers[Right].Records.Should().Equal((own.Id, null));
        answers[Other].Records.Should().Equal((others.Id, IpReinstatementRecord.ChangedCode));
        answers[third].Records.Should().BeEmpty();
    }

    /// <summary>"Every record" says which records are checked, never that one is trusted: a record that fails the check gets the answer it always gets.</summary>
    [Fact]
    public async Task EveryRecord_ChecksEachRightsRecords_AndTrustsNoneMore()
    {
        var changed = ChangedForAPerson(Add(4, "2026-12-01", "2026-12-02", "1"));
        var others = Record(Facts(Other, 7));
        _records.Add(others);
        var reader = NewReader();

        var answers = await reader.ReadAsync([Right, Other], reader.NewIdentities(), IpReinstatementReader.EveryRecord, default);

        answers.Keys.Should().BeEquivalentTo([Right, Other]);
        ShouldBeNotTrusted(answers[Right], changed.Id, IpReinstatementRecord.ChangedCode);
        answers[Other].Should().BeOfType<IpLastingReinstatement.Found>().Which.RecordId.Should().Be(others.Id);
    }

    /// <summary>The choice is made by name: it allows exactly the rights it is given, and none at all is refused, not taken for "every record".</summary>
    [Fact]
    public async Task EveryRecord_AllowsWhatItIsGiven_AndNoChoiceIsRefused()
    {
        (await IpReinstatementReader.EveryRecord(new Dictionary<Guid, IReadOnlyList<Guid>> { [Right] = [], [Other] = [Person] })).Should().Equal(Right, Other);

        var reader = NewReader();
        await reader.Awaiting(r => r.ReadAsync([Right], r.NewIdentities(), null!, default)).Should().ThrowAsync<ArgumentNullException>().WithParameterName("mayCheck");
        _queried.Should().BeEmpty();
    }

    /// <summary>The caller's own answer: it is given each right's records, and a right it leaves out has no answer and none of its records is checked.</summary>
    [Fact]
    public async Task ARightTheCallersAnswerLeavesOut_HasNoAnswer_AndIsNotChecked()
    {
        var own = Add(4, "2026-12-01", "2026-12-02", "1");
        var others = ChangedByTheBff(Record(Facts(Other, 7)));
        _records.Add(others);
        var reader = NewReader();
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>? asked = null;

        var answers = await reader.ReadAsync([Right, Other], reader.NewIdentities(), recordsOf =>
        {
            asked = recordsOf;
            return Task.FromResult<IReadOnlyList<Guid>>([Right]);
        }, default);

        asked!.ToDictionary(a => a.Key, a => a.Value.Single()).Should().BeEquivalentTo(new Dictionary<Guid, Guid> { [Right] = own.Id, [Other] = others.Id });
        answers.Keys.Should().Equal(Right);
        _queried.Should().Equal(["sprk_decisionrecord"], "who last changed the other right's record is not looked up");
    }

    [Theory]
    [InlineData("2026-12-01")]
    [InlineData("2026-12-05")] // the same date, and created earlier
    public async Task AnOlderRecordThatIsNotTrusted_DoesNotStandInTheWayOfTheLatest(string on)
    {
        ChangedForAPerson(Add(4, on, "2026-12-02", "1"));
        var latest = Add(9, "2026-12-05", "2026-12-06", "2");

        var found = (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>().Subject;
        found.RecordId.Should().Be(latest.Id);
        found.OlderNotTrusted.Should().Equal((_records[0].Id, IpReinstatementRecord.ChangedCode));
    }

    /// <summary>A period that one reinstatement skipped stays skipped: the limit is the highest of all the trusted records.</summary>
    [Theory]
    [InlineData(5, null, true, 5)]    // the second found none: it takes nothing away
    [InlineData(5, 7, true, 7)]
    [InlineData(7, 5, true, 7)]
    [InlineData(null, null, true, null)]
    [InlineData(null, 5, true, 5)]
    [InlineData(9, 7, false, 7)]      // an older record that is not trusted adds nothing
    [InlineData(9, null, false, null)]
    public async Task TheSkipLimit_IsTheHighestLapsedPeriodOfTheTrustedRecords(int? older, int? latest, bool olderIsTrusted, int? limit)
    {
        var first = Add(older, "2026-12-01", "2026-12-02", "1");
        if (!olderIsTrusted)
            ChangedForAPerson(first);
        var second = Add(latest, "2026-12-05", "2026-12-06", "2");

        var found = (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>().Subject;

        (found.RecordId, found.Facts.Answers.LapsedPeriod, found.SkippedThroughPeriod).Should().Be((second.Id, latest, limit));
    }

    [Theory]
    [InlineData("the writer's identity fails")]
    [InlineData("the writer has no identity")]
    [InlineData("the records fail")]
    [InlineData("no answer")]
    [InlineData("a full page")]
    [InlineData("the last changer cannot be checked")]
    public async Task WhatCannotBeReadNow_IsUnavailable_NeverNone(string what)
    {
        Add(9, "2026-12-05", "2026-12-06", "2");
        switch (what)
        {
            case "the writer's identity fails": _writer = _ => throw new TimeoutException("scripted"); break;
            case "the writer has no identity": _writer = _ => Task.FromResult(Guid.Empty); break;
            case "the records fail": _answer = _ => throw new TimeoutException("scripted"); break;
            case "no answer": _answer = _ => null; break;
            case "a full page": _answer = q => new EntityCollection(Answer(q).Entities) { MoreRecords = true }; break;
            default:
                // An older record, too: which one counts then depends on it.
                ChangedByTheBff(Add(4, "2026-12-01", "2026-12-02", "1"));
                _answer = q => q.EntityName == "systemuser" ? throw new TimeoutException("scripted") : Answer(q);
                break;
        }

        var answer = await ReadAsync();

        answer.Should().Be(new IpLastingReinstatement.Unavailable());
        FluentActions.Invoking(() => answer.SkippedThroughPeriod).Should().Throw<InvalidOperationException>("not read is not none");
        FluentActions.Invoking(() => answer.Records).Should().Throw<InvalidOperationException>("not read is not none");
    }

    /// <summary>Each cause of a failed read is one Error with a code of its own, whatever the number of rights; no exception's text, and no second Error for a right.</summary>
    [Theory]
    [InlineData("the writer's identity fails", "ip_reinstate_read.writer_unknown", "none")]
    [InlineData("the writer has no identity", "ip_reinstate_read.writer_unknown", "none")]
    [InlineData("the records fail", "ip_reinstate_read.query_failed", "TimeoutException")]
    [InlineData("the records time out", "ip_reinstate_read.query_failed", "TaskCanceledException")]
    [InlineData("no answer", "ip_reinstate_read.query_failed", "none")]
    [InlineData("a full page", "ip_reinstate_read.page_full", "none")]
    public async Task TheCauseOfAFailedRead_IsLoggedOnce(string what, string code, string exceptionType)
    {
        const string secret = "a value that must not be logged";
        switch (what)
        {
            case "the writer's identity fails": _writer = _ => throw new TimeoutException(secret); break;
            case "the writer has no identity": _writer = _ => Task.FromResult(Guid.Empty); break;
            case "the records fail": _answer = _ => throw new TimeoutException(secret, new InvalidOperationException(secret)); break;
            case "the records time out": _answer = _ => throw new TaskCanceledException(secret); break;
            case "no answer": _answer = _ => null; break;
            default: _answer = _ => new EntityCollection { MoreRecords = true }; break;
        }

        foreach (var rights in new[] { new[] { Right }, new[] { Right, Other } })
        {
            _log.Invocations.Clear();
            var reader = NewReader();

            var answers = await reader.ReadAsync(rights, reader.NewIdentities(), IpReinstatementReader.EveryRecord, default);
            foreach (var (right, answer) in answers)
                IpReinstatementReader.LogNotUsed(_log.Object, right, answer);

            answers.Values.Should().HaveCount(rights.Length).And.AllBeEquivalentTo(new IpLastingReinstatement.Unavailable(), o => o.Excluding(u => u.SkippedThroughPeriod).Excluding(u => u.Records));
            Lines().Where(l => l.Level == LogLevel.Error).Should().ContainSingle().Which.Text.Should().Be(
                $"[IP-REINSTATE] records not read | RightIds: {string.Join(", ", rights)} | Code: {code} | ExceptionType: {exceptionType}");
            Lines().Should().OnlyContain(l => !l.Text.Contains(secret) && l.Exception == null);
            Lines().Count(l => l.Level == LogLevel.Warning).Should().Be(rights.Length, "each right's own line stays");
        }
    }

    [Fact]
    public async Task AReadThatAnswers_LogsNothing()
    {
        Add(5, "2026-12-01", "2026-12-02", "1");

        (await ReadAsync()).Should().BeOfType<IpLastingReinstatement.Found>();

        Lines().Should().BeEmpty();
    }

    /// <summary>A record that cannot be checked because no BFF identity has a user in the environment is logged with a code of its own; a look-up that
    /// failed is not, because a retry may answer it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoBffIdentity_IsLoggedWithItsOwnCode_AndAFailedLookUpIsNot(bool looked)
    {
        ChangedByTheBff(Add(5, "2026-12-01", "2026-12-02", "1"));
        _answer = query => query.EntityName != "systemuser" ? Answer(query) : looked ? new EntityCollection() : throw new TimeoutException();

        var answer = await ReadAsync();
        var logger = new Mock<ILogger>();
        IpReinstatementReader.LogNotUsed(logger.Object, Right, answer);

        answer.Should().Be(new IpLastingReinstatement.Unavailable(looked ? "application_decision_record.no_bff_identity" : null));
        var lines = logger.Invocations.Select(i => (Level: (LogLevel)i.Arguments[0], Text: i.Arguments[2].ToString()!)).ToList();
        lines.Where(l => l.Level == LogLevel.Error).Select(l => l.Text).Should().BeEquivalentTo(
            looked ? new[] { $"[IP-REINSTATE] record not checked | RightId: {Right} | Code: application_decision_record.no_bff_identity" } : []);
        lines.Should().ContainSingle(l => l.Level == LogLevel.Warning && l.Text.EndsWith("Code: ip_renewal.reinstatement_unavailable"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancelledRead_IsRethrown_AndLogsNothing(bool whileTheWriterIsLookedUp)
    {
        using var source = new CancellationTokenSource();
        OperationCanceledException Cancelled()
        {
            source.Cancel();
            return new OperationCanceledException(source.Token);
        }

        if (whileTheWriterIsLookedUp)
            _writer = _ => throw Cancelled();
        else
            _answer = _ => throw Cancelled();

        await FluentActions.Awaiting(() => ReadAsync(source.Token)).Should().ThrowAsync<OperationCanceledException>();

        Lines().Should().BeEmpty();
    }

    [Fact]
    public async Task ABatch_ReadsTheRecordsOnce_AndLooksEachIdentityUpOnce()
    {
        ChangedByTheBff(Add(4, "2026-12-01", "2026-12-02", "1"));
        ChangedByTheBff(Add(5, "2026-12-05", "2026-12-06", "2"));
        _records.Add(ChangedByTheBff(Record(Facts(Other, 7))));
        var reader = NewReader();
        var identities = reader.NewIdentities();

        var both = await reader.ReadAsync([Right, Other, Right], identities, IpReinstatementReader.EveryRecord, default);
        both.ToDictionary(a => a.Key, a => a.Value.SkippedThroughPeriod).Should().BeEquivalentTo(new Dictionary<Guid, int?> { [Right] = 5, [Other] = 7 });
        _queried.Should().Equal("sprk_decisionrecord", "systemuser");

        await reader.ReadAsync([Right], identities, IpReinstatementReader.EveryRecord, default);
        _queried.Should().Equal("sprk_decisionrecord", "systemuser", "sprk_decisionrecord");
        _writerLookups.Should().Be(1);
    }
}
