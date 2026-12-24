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
        }, new HashSet<Guid> { BffApplication });
    }

    private EntityCollection Answer(QueryExpression query) => QueriedColumns.Of(query, query.EntityName == "systemuser"
        ? new EntityCollection([new Entity("systemuser", Bff)])
        : new EntityCollection(_records.Where(r => InMemoryEntityWorld.Matches(r, query.Criteria)).ToList()));

    private async Task<IpLastingReinstatement> ReadAsync(CancellationToken ct = default)
    {
        var reader = NewReader();
        return (await reader.ReadAsync([Right], reader.NewIdentities(), ct))[Right];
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
        Add(5, "2026-12-01", "2026-12-02", "3")["sprk_actioncode"] = "ip-close-abandoned";

        (await ReadAsync()).Should().Be(new IpLastingReinstatement.None());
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

    [Theory]
    [InlineData("2026-12-10", "2026-12-11")] // later by both
    [InlineData("2026-12-01", "2026-12-11")] // its own date says earlier, which proves nothing
    [InlineData("2026-12-10", "2026-12-01")] // it says later
    public async Task ALatestRecordThatIsNotTrusted_IsTheAnswer_NotTheOlderOne(string on, string created)
    {
        Add(4, "2026-12-05", "2026-12-06", "1");
        ChangedForAPerson(Add(9, on, created, "2"));

        (await ReadAsync()).Should().Be(new IpLastingReinstatement.NotTrusted(IpReinstatementRecord.ChangedCode));
    }

    [Fact]
    public async Task ARecordWhoseFactsCannotBeRead_CannotBePlaced_SoItIsNeverOlder()
    {
        Add(4, "2026-12-05", "2026-12-06", "1");
        Add(9, "2026-12-01", "2026-12-02", "2")["sprk_factsnapshot"] = "not json";

        (await ReadAsync()).Should().Be(new IpLastingReinstatement.NotTrusted(IpReinstatementRecord.UnreadableFactsCode));
    }

    [Fact]
    public async Task AnOlderRecordThatIsNotTrusted_DoesNotStandInTheWayOfTheLatest()
    {
        ChangedForAPerson(Add(4, "2026-12-01", "2026-12-02", "1"));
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

    [Fact]
    public async Task ACancelledRead_IsRethrown()
    {
        using var source = new CancellationTokenSource();
        _answer = _ =>
        {
            source.Cancel();
            throw new OperationCanceledException(source.Token);
        };

        await FluentActions.Awaiting(() => ReadAsync(source.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ABatch_ReadsTheRecordsOnce_AndLooksEachIdentityUpOnce()
    {
        ChangedByTheBff(Add(4, "2026-12-01", "2026-12-02", "1"));
        ChangedByTheBff(Add(5, "2026-12-05", "2026-12-06", "2"));
        _records.Add(ChangedByTheBff(Record(Facts(Other, 7))));
        var reader = NewReader();
        var identities = reader.NewIdentities();

        var both = await reader.ReadAsync([Right, Other, Right], identities, default);
        both.ToDictionary(a => a.Key, a => a.Value.SkippedThroughPeriod).Should().BeEquivalentTo(new Dictionary<Guid, int?> { [Right] = 5, [Other] = 7 });
        _queried.Should().Equal("sprk_decisionrecord", "systemuser");

        await reader.ReadAsync([Right], identities, default);
        _queried.Should().Equal("sprk_decisionrecord", "systemuser", "sprk_decisionrecord");
        _writerLookups.Should().Be(1);
    }
}
