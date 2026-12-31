using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): <see cref="IpProcessingJobStore"/>, the one writer and reader of the IP rows in
/// <c>sprk_processingjob</c>, and the content of a change request (<see cref="IpFactsChange"/>).
/// </summary>
/// <remarks>The application's client is the module boundary: a strict mock over <see cref="IpJobRows"/>, so a write or read the store should not
/// make fails the test.</remarks>
public sealed class IpProcessingJobStoreTests
{
    private static readonly Guid Application = Guid.Parse("0b430000-0000-4000-8000-0000000000a1");
    private static readonly Guid RowId = Guid.Parse("0b430000-0000-4000-8000-0000000000e1");
    private static readonly Guid RightId = Guid.Parse("0b430000-0000-4000-8000-0000000000d1");
    private static readonly Guid Person = Guid.Parse("0b430000-0000-4000-8000-0000000000b1");
    private const ProcessingJobType FactsChanged = ProcessingJobType.IpFactsChanged;

    private readonly Mock<IGenericEntityService> _app = new(MockBehavior.Strict);
    private readonly IpJobRows _rows;

    public IpProcessingJobStoreTests() => _rows = new IpJobRows(_app, Application);

    private Task<IpJobRowAnswer> Create(Guid? id = null, ProcessingJobType type = FactsChanged, string content = "{}") =>
        IpProcessingJobStore.KeepBeforeChangeAsync(_app.Object, IpJobRows.Configuration, type, id ?? RowId, content, CancellationToken.None);

    private Task<IpJobRowAnswer> Read() => IpProcessingJobStore.ReadAsync(_app.Object, FactsChanged, RowId, CancellationToken.None);

    private static void IsTheRow(Entity row, string content)
    {
        row.LogicalName.Should().Be("sprk_processingjob");
        row.Id.Should().Be(RowId);
        // Exactly these columns: no initiator, creator person, idempotency key or lookup a reader of another job type selects by.
        row.Attributes.Keys.Should().BeEquivalentTo(["ownerid", "sprk_name", "sprk_jobtype", "sprk_status", "sprk_payload"]);
        row["ownerid"].Should().Be(new EntityReference("team", IpJobRows.Team), "the owner is part of the create");
        row["sprk_jobtype"].Should().Be(new OptionSetValue(10));
        row["sprk_status"].Should().Be(new OptionSetValue((int)ProcessingJobStatus.Pending));
        row["sprk_payload"].Should().Be(content);
        row["sprk_name"].Should().Be($"IP facts changed {RowId:D}", "the name holds the id only");
    }

    // ── The create ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARow_IsCreatedOnce_OwnedByTheTeamInTheCreate_WithNothingButItsOwnColumns()
    {
        (await Create(content: "{\"a\":1}")).Should().Be(new IpJobRowAnswer(IpJobRowOutcome.Created));

        var created = (Entity)_app.Invocations.Should().ContainSingle(i => i.Method.Name == nameof(IGenericEntityService.CreateAsync)).Subject.Arguments[0];
        IsTheRow(created, "{\"a\":1}");
        _app.Invocations.Should().NotContain(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal), "the owner is never set afterwards");
    }

    [Fact]
    public void TheCreateForATransaction_IsTheSameRow()
    {
        IsTheRow(IpProcessingJobStore.RowForTransaction(RowId, "{}", IpJobRows.Team).Target, "{}");
    }

    [Fact]
    public void TheCreateForATransaction_NeedsAnIdContentAndTheTeam()
    {
        FluentActions.Invoking(() => IpProcessingJobStore.RowForTransaction(Guid.Empty, "{}", IpJobRows.Team)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => IpProcessingJobStore.RowForTransaction(RowId, " ", IpJobRows.Team)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => IpProcessingJobStore.RowForTransaction(RowId, "{}", Guid.Empty)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0, 1, IpProcessingJobStore.NoOwnerTeam)]
    [InlineData(1, 0, IpProcessingJobStore.NoOwnerTeam)]
    [InlineData(2, 1, IpProcessingJobStore.SeveralOwnerTeams)]
    [InlineData(1, 2, IpProcessingJobStore.SeveralOwnerTeams)]
    public async Task NoOwnerTeamOrSeveral_IsRefused_AndNothingIsWritten(int units, int teams, string code)
    {
        _rows.Units.Clear();
        _rows.Units.AddRange(Enumerable.Range(0, units).Select(_ => Guid.NewGuid()));
        _rows.Teams.Clear();
        _rows.Teams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));

        (await Create()).Should().Be(new IpJobRowAnswer(IpJobRowOutcome.Refused, Code: code));

        _rows.Stored.Should().BeEmpty();
        _app.Invocations.Should().NotContain(i => i.Method.Name == nameof(IGenericEntityService.CreateAsync));
    }

    [Fact]
    public async Task AFaultingTeamRead_OrCreate_IsThrown_AndNothingIsStored()
    {
        _rows.TeamReadFault = new TimeoutException("x");
        await FluentActions.Awaiting(() => Create()).Should().ThrowAsync<TimeoutException>();

        _rows.TeamReadFault = null;
        _rows.CreateFault = new TimeoutException("y");
        await FluentActions.Awaiting(() => Create()).Should().ThrowAsync<TimeoutException>();
        _rows.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProcessingJobType.IntakeRun)]
    [InlineData(ProcessingJobType.RulesEvaluation)]
    [InlineData((ProcessingJobType)11)]
    public async Task AnotherJobType_IsNotAccepted_AndNothingIsRead(ProcessingJobType type)
    {
        await FluentActions.Awaiting(() => Create(type: type)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => IpProcessingJobStore.ReadAsync(_app.Object, type, RowId, CancellationToken.None))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        _app.Invocations.Should().BeEmpty();
    }

    // ── A row that is already there ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowAlreadyThere_ThatIsIntact_IsAnsweredWithItsStatusAndVersion_AndLeftAsItIs()
    {
        _rows.Seed(RowId, row => { row["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.InProgress); row["versionnumber"] = 9L; row["sprk_payload"] = "kept"; });

        (await Create(content: "new")).Should().Be(new IpJobRowAnswer(IpJobRowOutcome.Found, new IpJobRow(RowId, ProcessingJobStatus.InProgress, "9", "kept")));
        _rows.Stored[RowId]["sprk_payload"].Should().Be("kept");
    }

    public static TheoryData<string> NotOurs => new()
    {
        "another creator", "another modifier", "created on behalf", "modified on behalf", "no creator", "no modifier", "another job type",
        "no job type", "no status", "unknown status", "no version",
    };

    private void SeedNotOurs(string how) => _rows.Seed(RowId, row =>
    {
        var other = new EntityReference("systemuser", Guid.NewGuid());
        switch (how)
        {
            case "another creator": row["createdby"] = other; break;
            case "another modifier": row["modifiedby"] = other; break;
            case "created on behalf": row["createdonbehalfby"] = other; break;
            case "modified on behalf": row["modifiedonbehalfby"] = other; break;
            case "no creator": row.Attributes.Remove("createdby"); break;
            case "no modifier": row.Attributes.Remove("modifiedby"); break;
            case "another job type": row["sprk_jobtype"] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation); break;
            case "no job type": row.Attributes.Remove("sprk_jobtype"); break;
            case "no status": row.Attributes.Remove("sprk_status"); break;
            case "unknown status": row["sprk_status"] = new OptionSetValue(99); break;
            case "no version": row.Attributes.Remove("versionnumber"); break;
            default: throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }
    });

    [Theory]
    [MemberData(nameof(NotOurs))]
    public async Task ARowThatIsNotOurs_IsNotUsed_ByACreateOrARead(string how)
    {
        SeedNotOurs(how);

        var refused = new IpJobRowAnswer(IpJobRowOutcome.Refused, Code: IpProcessingJobStore.NotTrusted);
        (await Create()).Should().Be(refused);
        (await Read()).Should().Be(refused);
    }

    [Fact]
    public async Task ARead_OfNoRow_IsMissing()
    {
        (await Read()).Should().Be(new IpJobRowAnswer(IpJobRowOutcome.Missing));
    }

    // ── Whether a change landed, by its row ──────────────────────────────────────────────────────────────────────

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new();

    private Task<IpChangeLanding> Landed() =>
        IpProcessingJobStore.ChangeLandedAsync(_app.Object, RowId, RightId, _clock, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

    /// <summary>A change of a parent, a family or anything else, also once the follow-up has moved its row on.</summary>
    [Theory]
    [InlineData(IpFactsChangeKind.Parent, ProcessingJobStatus.Pending)]
    [InlineData(IpFactsChangeKind.Family, ProcessingJobStatus.Completed)]
    [InlineData(IpFactsChangeKind.FilingType, ProcessingJobStatus.Failed)]
    public async Task AChange_WhoseRowIsThere_Landed(IpFactsChangeKind kind, ProcessingJobStatus status)
    {
        _rows.Seed(RowId, row =>
        {
            row["sprk_payload"] = new IpFactsChange(RightId, [kind], Person).ToContent();
            row["sprk_status"] = new OptionSetValue((int)status);
        });

        (await Landed()).Should().Be(IpChangeLanding.Landed);
        _rows.Reads.Should().ContainSingle().Which.Id.Should().Be(RowId);
    }

    [Fact]
    public async Task AChange_WhoseRowIsNotThere_IsAbsent()
    {
        _rows.Seed(Guid.NewGuid(), row => row["sprk_payload"] = new IpFactsChange(RightId, [IpFactsChangeKind.Parent], Person).ToContent());

        (await Landed()).Should().Be(IpChangeLanding.Absent, "another change of the same right is not this one");
    }

    [Theory]
    [MemberData(nameof(NotOurs))]
    [InlineData("of another right")]
    [InlineData("without content")]
    public async Task AChange_WhoseRowCanNotBeUsed_IsNotKnown(string how)
    {
        if (how is "of another right" or "without content")
            _rows.Seed(RowId);
        else
            SeedNotOurs(how);
        if (how != "without content")
            _rows.Stored[RowId]["sprk_payload"] = new IpFactsChange(how == "of another right" ? Guid.NewGuid() : RightId, [IpFactsChangeKind.Parent], Person).ToContent();

        (await Landed()).Should().Be(IpChangeLanding.Unknown);
    }

    [Fact]
    public async Task AChange_WhoseRowCanNotBeRead_IsNotKnown_AndNothingIsThrown()
    {
        foreach (var fault in new Exception[] { new TimeoutException("down"), new OperationCanceledException(), IpJobRows.Fault(unchecked((int)0x80040265)) })
        {
            _rows.ReadAnswer = () => Task.FromException<Entity>(fault);

            (await Landed()).Should().Be(IpChangeLanding.Unknown);
        }
    }

    /// <summary>A read that never answers, and does not end with its token, is given up at the limit.</summary>
    [Fact]
    public async Task AChange_WhoseRowIsNotAnswered_IsNotKnown_AtTheLimit()
    {
        _rows.ReadAnswer = () => new TaskCompletionSource<Entity>().Task;

        var landed = Landed();
        _clock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        landed.IsCompleted.Should().BeFalse();
        _clock.Advance(TimeSpan.FromSeconds(1));

        (await landed.WaitAsync(TimeSpan.FromSeconds(30))).Should().Be(IpChangeLanding.Unknown);
    }

    [Fact]
    public async Task TwoCreatesOfOneId_AtTheSameTime_LeaveOneRow_AndTheOtherReadsIt()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Create())));

        answers.Count(a => a.Outcome == IpJobRowOutcome.Created).Should().Be(1);
        answers.Count(a => a.Outcome == IpJobRowOutcome.Found).Should().Be(7);
        _rows.Stored.Should().ContainSingle();
    }

    // ── The open rows and what the follow-up writes ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheOpenRows_AreListedOldestFirst_OverAllPages_AndSayWhichCanBeUsed()
    {
        static Guid Id(int n) => Guid.Parse($"0b430000-0000-4000-8000-0000000001{n:x2}");
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        _rows.PageSize = 2;
        foreach (var n in Enumerable.Range(0, 7))
            _rows.Seed(Id(n), row => row["createdon"] = day.AddHours(-n));
        _rows.Stored[Id(1)]["modifiedby"] = new EntityReference("systemuser", Person);
        _rows.Stored[Id(2)]["createdby"] = new EntityReference("systemuser", Person);
        _rows.Stored[Id(3)]["createdonbehalfby"] = new EntityReference("systemuser", Person);
        _rows.Stored[Id(5)]["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.Failed);
        _rows.Stored[Id(6)]["sprk_jobtype"] = new OptionSetValue(3);

        var open = await IpProcessingJobStore.OpenRowsAsync(_app.Object, FactsChanged, CancellationToken.None);

        open.Should().Equal(
            new IpOpenJobRow(Id(4), day.AddHours(-4), true, "{}"), new IpOpenJobRow(Id(3), day.AddHours(-3), false), new IpOpenJobRow(Id(2), day.AddHours(-2), false),
            new IpOpenJobRow(Id(1), day.AddHours(-1), false), new IpOpenJobRow(Id(0), day, true, "{}"));
    }

    [Fact]
    public async Task ARowThatMovesOn_GetsItsContentAndStatusOnly_OnTheVersionRead()
    {
        await Create();
        var read = (await Read()).Row!;

        var now = await IpProcessingJobStore.MoveOnAsync(_app.Object, FactsChanged, read, "{\"a\":2}", ProcessingJobStatus.Failed, CancellationToken.None);

        now.Should().Be(new IpJobRow(RowId, ProcessingJobStatus.Failed, "2", "{\"a\":2}"));
        _rows.Updates.Should().ContainSingle().Which.Fields.Keys.Should().BeEquivalentTo(["sprk_payload", "sprk_status"]);

        (await IpProcessingJobStore.MoveOnAsync(_app.Object, FactsChanged, read, "{}", ProcessingJobStatus.Pending, CancellationToken.None))
            .Should().BeNull("someone wrote the row after that read");
        _rows.Updates.Should().ContainSingle();
    }

    public static TheoryData<ProcessingJobStatus> NotOpen() => new(Enum.GetValues<ProcessingJobStatus>().Except([ProcessingJobStatus.Pending]));

    public static TheoryData<ProcessingJobStatus> OtherStatuses() =>
        new(Enum.GetValues<ProcessingJobStatus>().Append((ProcessingJobStatus)99)
            .Except([ProcessingJobStatus.Pending, ProcessingJobStatus.Completed, ProcessingJobStatus.Failed]));

    [Theory]
    [MemberData(nameof(NotOpen))]
    public async Task ARowThatIsNotOpen_DoesNotMoveOn_AndNothingIsAsked(ProcessingJobStatus stored)
    {
        await FluentActions.Awaiting(() => IpProcessingJobStore.MoveOnAsync(
                _app.Object, FactsChanged, new IpJobRow(RowId, stored, "1", "{}"), "{}", ProcessingJobStatus.Pending, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

        _app.Invocations.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(OtherStatuses))]
    public async Task ARow_MovesToPendingCompletedOrFailedOnly_AndNothingIsAsked(ProcessingJobStatus status)
    {
        await FluentActions.Awaiting(() => IpProcessingJobStore.MoveOnAsync(
                _app.Object, FactsChanged, new IpJobRow(RowId, ProcessingJobStatus.Pending, "1", "{}"), "{}", status, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

        _app.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Pending)]
    [InlineData(ProcessingJobStatus.Completed)]
    [InlineData(ProcessingJobStatus.Failed)]
    public async Task AnOpenRow_MovesToEachOfTheThree(ProcessingJobStatus status)
    {
        await Create();

        var now = await IpProcessingJobStore.MoveOnAsync(_app.Object, FactsChanged, (await Read()).Row!, "{}", status, CancellationToken.None);

        now!.Status.Should().Be(status);
    }

    // ── A version conflict ───────────────────────────────────────────────────────────────────────────────────────

    private static System.Data.DBConcurrencyException Conflict() => new("ConcurrencyVersionMismatch");

    private Task<IpJobRow?> Send(IpJobRow read, ProcessingJobStatus status) =>
        IpProcessingJobStore.MoveOnAsync(_app.Object, FactsChanged, read, "{\"a\":2}", status, CancellationToken.None);

    [Theory]
    [InlineData(ProcessingJobStatus.Pending)]
    [InlineData(ProcessingJobStatus.Completed)]
    [InlineData(ProcessingJobStatus.Failed)]
    public async Task AWriteThatLanded_AndReportsAVersionConflict_IsAnsweredAsStored(ProcessingJobStatus status)
    {
        await Create();
        var read = (await Read()).Row!;
        _rows.AfterUpdate = _ => Conflict();

        (await Send(read, status)).Should().Be(new IpJobRow(RowId, status, "2", "{\"a\":2}"));

        _rows.Updates.Should().ContainSingle("the write is not sent again");
    }

    [Theory]
    [InlineData("other content")]
    [InlineData("another status")]
    [InlineData("not ours")]
    public async Task AVersionConflict_OnARowThatDoesNotHoldWhatWasSent_IsAnsweredWithNone_AndTheRowIsLeft(string how)
    {
        await Create();
        var read = (await Read()).Row!;
        // The row as somebody stored it after that read: what is about to be sent, but for one thing.
        var row = _rows.Stored[RowId];
        row["sprk_payload"] = how == "other content" ? "{\"a\":3}" : "{\"a\":2}";
        row["sprk_status"] = new OptionSetValue((int)(how == "another status" ? ProcessingJobStatus.Failed : ProcessingJobStatus.Completed));
        row["versionnumber"] = 2L;
        if (how == "not ours")
            row["modifiedby"] = new EntityReference("systemuser", Person);
        var (content, status) = (row["sprk_payload"], row["sprk_status"]);

        (await Send(read, ProcessingJobStatus.Completed)).Should().BeNull();

        _rows.Updates.Should().BeEmpty();
        (row["sprk_payload"], row["sprk_status"], row["versionnumber"]).Should().Be((content, status, (object)2L));
    }

    [Fact]
    public async Task AVersionConflict_WhoseReadFaults_ThrowsThatFault()
    {
        await Create();
        var read = (await Read()).Row!;
        _rows.AfterUpdate = _ => Conflict();
        _rows.ReadAnswer = () => Task.FromException<Entity>(new TimeoutException("down"));

        await FluentActions.Awaiting(() => Send(read, ProcessingJobStatus.Completed)).Should().ThrowAsync<TimeoutException>();
    }

    // ── The content ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheContent_HoldsTheRightTheKindsThePersonAndTheReplacedDate_AndNothingElse()
    {
        var change = new IpFactsChange(RightId, [IpFactsChangeKind.Parent, IpFactsChangeKind.FilingType, IpFactsChangeKind.FilingDate, IpFactsChangeKind.EntryDate, IpFactsChangeKind.ActionDate, IpFactsChangeKind.Family], Person, new DateOnly(2026, 3, 14));

        var content = change.ToContent();

        content.Should().Be($$"""{"rightId":"{{RightId:D}}","kinds":["PARENT","FILING_TYPE","DATE","ENTRY_DATE","ACTION_DATE","FAMILY"],"personId":"{{Person:D}}","replacedDate":"2026-03-14"}""");
        IpFactsChange.TryRead(content, out var read).Should().BeTrue();
        read.Should().BeEquivalentTo(change);
    }

    [Fact]
    public void TheContent_CarriesThePlaceAndTheRefusedRights_ForTheFollowUp()
    {
        var change = new IpFactsChange(RightId, [IpFactsChangeKind.FilingDate], Person,
            Place: new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), Guid.NewGuid(), true, true), Refused: [new(Guid.NewGuid(), "a.code")], MoreRefused: true,
            LastPassOn: new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), NotCopied: [new(Guid.NewGuid(), "b.code")]);

        IpFactsChange.TryRead(change.ToContent(), out var read).Should().BeTrue();
        read.Should().BeEquivalentTo(change);
    }

    /// <summary>A row that was stored before the rights without the date were kept in it.</summary>
    [Fact]
    public void AnEarlierContent_WithoutTheRightsThatDoNotHaveTheDateYet_IsRead()
    {
        var after = Guid.NewGuid();
        var earlier = $$"""{"rightId":"{{RightId:D}}","kinds":["DATE"],"personId":"{{Person:D}}","replacedDate":"2026-03-14","place":{"startedOn":"2026-12-01T09:00:00+00:00","after":"{{after:D}}","notAllCopied":true},"refused":[{"rightId":"{{after:D}}","code":"a.code"}],"lastPassOn":"2026-11-30T09:00:00+00:00"}""";

        IpFactsChange.TryRead(earlier, out var read).Should().BeTrue();

        read.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.FilingDate], Person, new DateOnly(2026, 3, 14),
            new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), after, NotAllCopied: true), [new(after, "a.code")],
            LastPassOn: new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero)));
        read!.NotCopied.Should().BeNull();
        read.ToContent().Should().Be(earlier, "and stored again as it was");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("""{"rightId":"R","kinds":["DATE"]}""")] // no person
    [InlineData("""{"kinds":["DATE"],"personId":"P"}""")] // no right
    [InlineData("""{"rightId":"R","kinds":[],"personId":"P"}""")]
    [InlineData("""{"rightId":"R","kinds":null,"personId":"P"}""")]
    [InlineData("""{"rightId":"R","kinds":[0],"personId":"P"}""")]
    [InlineData("""{"rightId":"R","kinds":["NAME"],"personId":"P"}""")]
    [InlineData("""{"rightId":"R","kinds":["DATE","DATE"],"personId":"P"}""")]
    [InlineData("""{"rightId":"R","kinds":["PARENT"],"personId":"P","replacedDate":"2026-03-14"}""")] // a date of a change that is not one of the date
    [InlineData("""{"rightId":"R","kinds":["DATE"],"personId":"P","name":"x"}""")]
    [InlineData("""{"rightId":"R","kinds":["DATE"],"personId":"P","refused":[{"rightId":"R","code":""}]}""")]
    [InlineData("""{"rightId":"R","kinds":["DATE"],"personId":"P","refused":[null]}""")]
    [InlineData("""{"rightId":"R","kinds":["DATE"],"personId":"P","notCopied":[{"rightId":"R","code":""}]}""")]
    [InlineData("""{"rightId":"R","kinds":["DATE"],"personId":"P","notCopied":[null]}""")]
    public void AnyOtherContent_IsNotRead(string? content)
    {
        var text = content?.Replace("\"R\"", $"\"{RightId:D}\"", StringComparison.Ordinal).Replace("\"P\"", $"\"{Person:D}\"", StringComparison.Ordinal);

        IpFactsChange.TryRead(text, out var read).Should().BeFalse();
        read.Should().BeNull();
    }

    [Fact]
    public void AChangeWithoutARightAPersonOrAKind_IsNeverStored()
    {
        FluentActions.Invoking(() => new IpFactsChange(Guid.Empty, [IpFactsChangeKind.Parent], Person).ToContent()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => new IpFactsChange(RightId, [IpFactsChangeKind.Parent], Guid.Empty).ToContent()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => new IpFactsChange(RightId, [], Person).ToContent()).Should().Throw<InvalidOperationException>();
    }
}
