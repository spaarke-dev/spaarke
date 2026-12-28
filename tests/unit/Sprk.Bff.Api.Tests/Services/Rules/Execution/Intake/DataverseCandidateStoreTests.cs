using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: what the candidate store reads, refuses and replaces. The create, through the real record creation service, is in
/// <c>RecordCreationServicePipelineSeamTests.CandidateStore</c>.
/// </summary>
public sealed class DataverseCandidateStoreTests
{
    private const string OtherCode = "US.PAT.OA.FINAL.MAILED";

    private readonly CandidateWorld _world = new();

    private static DocketCandidate Corrected(DocketCandidate candidate, string code, Guid? action = null) => candidate with
    {
        Resolution = new CandidateResolution(code, ResolutionMethod.Code),
        State = CandidateState.Corrected,
        Original = candidate with { Plan = null },
        DispositionedBy = Cand.Person,
        ActionEventId = action,
    };

    // ── Trust on read ──────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyDictionary<string, (string Reason, bool Reseal, Action<Entity> Change)> Differences =
        new Dictionary<string, (string, bool, Action<Entity>)>
        {
            ["type"] = (CandidateRow.NotCandidate, true, r => r["sprk_eventtypecode"] = "SYS.HELD_FIELD_CHANGE"),
            ["origin"] = (CandidateRow.OtherOrigin, true, r => r["sprk_source"] = new OptionSetValue(1)),
            ["rule stamp"] = (CandidateRow.OtherOrigin, true, r => r["sprk_rulekey"] = "US-PAT-OA"),
            ["source Action"] = (CandidateRow.OtherOrigin, true, r => r["sprk_sourceaction"] = new EntityReference("sprk_event", Guid.NewGuid())),
            ["created by a person"] = (EngineRowSeal.NotAppCreated, true, r => r["createdby"] = new EntityReference("systemuser", Cand.Person)),
            ["created for a person"] = (EngineRowSeal.NotAppCreated, true, r => r["createdonbehalfby"] = new EntityReference("systemuser", Cand.Person)),
            ["creator person"] = (EngineRowSeal.NotAppCreated, true, r => r[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Cand.Person)),
            ["no seal"] = (EngineRowSeal.SealMissing, false, r => r.Attributes.Remove("sprk_engineseal")),
            ["another seal"] = (EngineRowSeal.SealMismatch, false, r => r["sprk_engineseal"] = "v1:sha256:" + new string('0', 64)),
            ["right"] = (EngineRowSeal.SealMismatch, false, r => r["sprk_engineright"] = r["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight)),
            ["filed under another right"] = (CandidateRow.RightMismatch, true, r => r["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight)),
            ["key"] = (CandidateRow.PayloadMismatch, true, r => r["sprk_intentkey"] = Cand.Candidate(Cand.Signal(code: OtherCode)).Key.ToClaimKey()),
            ["payload of another candidate"] = (CandidateRow.PayloadMismatch, false, r => r["sprk_candidatepayload"] = CandidatePayload.SerializeStored(Cand.Candidate())),
            ["payload with another right"] = (CandidateRow.PayloadMismatch, false,
                r => r["sprk_candidatepayload"] = CandidatePayload.SerializeStored(Cand.Candidate(Cand.Signal(right: Cand.OtherRight), r.Id))),
            ["payload with another first key"] = (CandidateRow.PayloadMismatch, false,
                r => r["sprk_candidatepayload"] = CandidatePayload.SerializeStored(Cand.Candidate(Cand.Signal(code: OtherCode), r.Id))),
            ["payload whose original is another candidate"] = (CandidateRow.PayloadMismatch, false,
                r => r["sprk_candidatepayload"] = CandidatePayload.SerializeStored(Corrected(Cand.Candidate(), OtherCode) with { Id = r.Id })),
            ["payload that is no candidate"] = (CandidateRow.PayloadInvalid, false, r => r["sprk_candidatepayload"] = "{}"),
            ["payload without a version"] = (CandidateRow.PayloadInvalid, false, r => r["sprk_candidatepayload"] = CandidatePayload.Serialize(Cand.Candidate(id: r.Id))),
        };

    public static TheoryData<string> EachDifference() => new(Differences.Keys);

    /// <summary>Rows of someone else: they are not selected, so they hold nothing and nothing is said about them.</summary>
    private static readonly string[] MadeByOthers = ["created by a person", "created for a person"];

    [Theory(DisplayName = "500b must-fire: a row with one difference is no candidate for a read, a replace, a key or the queue, and nothing is written")]
    [MemberData(nameof(EachDifference))]
    public async Task ARowWithOneDifference_IsRefused(string difference)
    {
        var (reason, reseal, change) = Differences[difference];
        var candidate = _world.Seed(Cand.Candidate(), change, reseal);
        var stored = _world.Rows.Single();
        CandidateRow.Check(stored, CandidateWorld.App).Reason.Should().Be(reason);
        var store = _world.Store();

        (await store.FindAsync(candidate.Id, default)).Should().BeNull();
        (await store.ReplaceAsync(candidate with { Band = ConfidenceBand.Red }, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.NotFound);
        var others = MadeByOthers.Contains(difference);
        var page = await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);
        (page.Items.Count, page.LeftOut).Should().Be((0, !others));
        if (others)
        {
            (await store.FindByKeyAsync(candidate.Key, default)).Should().BeNull();
        }
        else
        {
            await FluentActions.Awaiting(() => store.FindByKeyAsync(candidate.Key, default)).Should().ThrowAsync<CandidateUnavailableException>();
            await FluentActions.Awaiting(() => store.CreateAsync(Cand.Candidate(), default)).Should().ThrowAsync<CandidateUnavailableException>();
        }

        _world.Updates.Should().BeEmpty();
    }

    public static TheoryData<string> EachKeyDifference() => new(
        [.. Differences.Keys.Except(MadeByOthers), "type and key", "key emptied", "payload emptied", "finished marker emptied", "finished marker No"]);

    private static void Change(Entity row, string difference)
    {
        switch (difference)
        {
            case "type and key":
                row["sprk_eventtypecode"] = "US.PAT.OA.RESPOND";
                row["sprk_intentkey"] = "another key";
                break;
            case "key emptied": row.Attributes.Remove("sprk_intentkey"); break;
            case "payload emptied": row.Attributes.Remove("sprk_candidatepayload"); break;
            case "finished marker emptied": row.Attributes.Remove("sprk_candidatefinished"); break;
            case "finished marker No": row["sprk_candidatefinished"] = false; break;
            default:
                Differences[difference].Change(row);
                if (Differences[difference].Reseal)
                    row["sprk_engineseal"] = EngineRowSeal.Seal(VerifiedEngineRow.ValuesOf(row, null)!);
                break;
        }
    }

    [Theory(DisplayName = "500b must-fire: a corrected and confirmed candidate whose row cannot be used never frees a key: for that right a lookup and a create are unavailable, by either key, and other rights and the queue go on")]
    [MemberData(nameof(EachKeyDifference))]
    public async Task AFinishedRowThatIsRefused_FreesNoKey(string difference)
    {
        var elsewhere = Guid.NewGuid();
        var other = _world.Seed(Cand.Candidate(Cand.Signal(right: elsewhere)));
        var first = Cand.Candidate();
        var corrected = Corrected(first, OtherCode, Guid.NewGuid());
        _world.Seed(corrected, r => Change(r, difference));
        var log = new Admin.CapturingLogger<DataverseCandidateStore>();
        var store = _world.Store(logger: log);

        foreach (var signal in new[] { Cand.Signal(), Cand.Signal(code: OtherCode), Cand.Signal(code: "US.PAT.NOA.MAILED") })
        {
            var asked = Cand.Candidate(signal);
            await FluentActions.Awaiting(() => store.FindByKeyAsync(asked.Key, default)).Should().ThrowAsync<CandidateUnavailableException>();
            await FluentActions.Awaiting(() => store.CreateAsync(asked, default)).Should().ThrowAsync<CandidateUnavailableException>();
        }

        (await store.FindByKeyAsync(other.Key, default))!.Id.Should().Be(other.Id);
        (await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default)).Items.Should().ContainSingle().Which.Id.Should().Be(other.Id);

        var row = _world.Rows.Single(r => r.Id == first.Id);
        var reason = CandidateRow.Check(row, CandidateWorld.App).Reason!;
        log.Entries.Should().Contain(e => e.Event == RulesExecutionEvents.EngineSealRefused && e.Message.Contains(first.Id.ToString()) && e.Message.Contains(reason));
        log.Entries.Should().NotContain(e => e.Message.Contains(OtherCode) || e.Message.Contains("SYS.HELD_FIELD_CHANGE"), "an id and a code, no text of the row");
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a row that was made for a person is selected, because its creator person column can be set later, and is refused")]
    public async Task ARowWithACreatorPerson_IsSelected()
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Change(candidate.Id, r => r[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Cand.Person));

        await FluentActions.Awaiting(() => _world.Store().FindByKeyAsync(candidate.Key, default)).Should().ThrowAsync<CandidateUnavailableException>();
        (await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default)).LeftOut.Should().BeTrue();
    }

    [Fact(DisplayName = "500b must-fire: rows other people made with a candidate's type and key are not read, whatever their number")]
    public async Task RowsOfOthers_AreNotRead()
    {
        var candidate = _world.Seed(Cand.Candidate());
        for (var i = 0; i < 2 * DataverseCandidateStore.ScanPageSize; i++)
        {
            var column = i % 2 == 0 ? "createdby" : "createdonbehalfby";
            _world.Seed(Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(-i))), r => r[column] = new EntityReference("systemuser", Cand.Person));
        }

        var store = _world.Store();
        (await store.FindByKeyAsync(candidate.Key, default))!.Id.Should().Be(candidate.Id);
        var page = await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);
        (page.Items.Single().Id, page.LeftOut).Should().Be((candidate.Id, false));
        _world.RowsAnswered.Should().Be(2, "one row for each read");
    }

    [Fact(DisplayName = "500b must-fire: every candidate of the right is compared, finished ones too, past the first page")]
    public async Task EveryCandidateOfTheRight_IsCompared()
    {
        var all = new List<DocketCandidate>();
        for (var i = 0; i < 2 * DataverseCandidateStore.ScanPageSize + 5; i++)
        {
            all.Add(_world.Seed(Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(-i))) with
            {
                State = i % 2 == 0 ? CandidateState.Dismissed : CandidateState.Confirmed,
                ActionEventId = i % 2 == 0 ? null : Guid.NewGuid(),
            }));
        }

        var last = all.MaxBy(c => c.Id)!;
        (await _world.Store().FindByKeyAsync(last.Key, default))!.Id.Should().Be(last.Id);
        _world.Queries.Should().Be(3);
        (await _world.Store().CreateAsync(Cand.Candidate(Cand.Signal(officeDate: last.OfficeDate)), default)).Should().BeEquivalentTo(new CandidateStoreResult(CandidateStoreOutcome.KeyHeld, last));
    }

    [Fact(DisplayName = "500b: a row as it was stored is read, by its id and by its key")]
    public async Task ARowAsStored_IsRead()
    {
        var candidate = _world.Seed(Cand.Candidate(Cand.Signal(facts: [Cand.Fact("responsePeriodDays", "90")])));
        var store = _world.Store();

        (await store.FindAsync(candidate.Id, default)).Should().BeEquivalentTo(candidate);
        (await store.FindByKeyAsync(candidate.Key, default)).Should().BeEquivalentTo(candidate);
        (await store.FindByKeyAsync(candidate.Key with { ActionTypeCode = candidate.Key.ActionTypeCode.ToLowerInvariant() }, default))!.Id.Should().Be(candidate.Id);
        (await store.FindByKeyAsync(candidate.Key with { ActionTypeCode = OtherCode }, default)).Should().BeNull();
        (await store.FindAsync(Guid.NewGuid(), default)).Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: a payload that cannot be used leaves the right's keys open, so a lookup by key is unavailable")]
    [InlineData("payload of another candidate")]
    [InlineData("payload that is no candidate")]
    public async Task AnUnusablePayload_MakesTheKeyLookupUnavailable(string difference)
    {
        var candidate = _world.Seed(Cand.Candidate(), Differences[difference].Change);
        await FluentActions.Awaiting(() => _world.Store().FindByKeyAsync(candidate.Key, default)).Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Fact(DisplayName = "500b must-fire: a row that comes without its payload is never read as an empty one: the store is unavailable")]
    public async Task ARowWithoutItsPayload_IsUnavailable()
    {
        var candidate = _world.Seed(Cand.Candidate(), r => r.Attributes.Remove("sprk_candidatepayload"));
        var store = _world.Store();

        foreach (var call in ReadsOf(store, candidate))
            await FluentActions.Awaiting(call).Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Fact(DisplayName = "500b must-fire: one open row that lost its payload is left out of the queue and told as left out; the other candidates stay")]
    public async Task OneOpenRowWithoutItsPayload_IsLeftOutOfTheQueue()
    {
        var stays = _world.Seed(Cand.Candidate());
        _world.Seed(Cand.Candidate(Cand.Signal(right: Guid.NewGuid())), r => r.Attributes.Remove("sprk_candidatepayload"));

        var page = await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);

        (page.Items.Single().Id, page.LeftOut).Should().Be((stays.Id, true));
    }

    [Theory(DisplayName = "500b must-not-fire: an ordinary event that a person gave a candidate's type is no candidate: alone and beside one, the queue is whole")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOrdinaryEventOfTheType_ChangesNothing(bool besideACandidate)
    {
        var candidate = besideACandidate ? _world.Seed(Cand.Candidate()) : null;
        var ordinary = CandidateWorld.RowOf(Guid.NewGuid(), new Dictionary<string, object?> { ["sprk_eventname"] = "Call the client", ["sprk_eventtypecode"] = DocketCandidate.TypeCode });
        _world.Put(ordinary);
        var store = _world.Store();

        var page = await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);
        var (refused, open) = await store.SurveyAsync(default);

        page.Items.Select(c => c.Id).Should().Equal(candidate is null ? [] : [candidate.Id]);
        page.LeftOut.Should().BeFalse();
        refused.Should().BeEmpty();
        open.Should().Equal(candidate is null ? [] : [candidate.Id]);
        _world.RowsAnswered.Should().BeGreaterThan(besideACandidate ? 2 : 1, "both reads met the ordinary event");
    }

    [Theory(DisplayName = "500b must-fire: one thing of a candidate is enough for a row to count as one")]
    [InlineData("sprk_engineseal")]
    [InlineData("sprk_intentkey")]
    [InlineData("sprk_candidatepayload")]
    public async Task ARowWithOneThingOfACandidate_IsToldAsLeftOut(string keeps)
    {
        _world.Seed(Cand.Candidate());
        var other = _world.Seed(Cand.Candidate(Cand.Signal(right: Guid.NewGuid())), row =>
        {
            foreach (var column in new[] { "sprk_engineseal", "sprk_intentkey", "sprk_candidatepayload" }.Where(c => c != keeps))
                row.Attributes.Remove(column);
        });

        var store = _world.Store();
        (await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default)).LeftOut.Should().BeTrue();
        (await store.SurveyAsync(default)).Refused.Should().ContainKey(other.Id);
    }

    [Fact(DisplayName = "500b must-fire: the state, person and band columns changed by hand change nothing")]
    public async Task ColumnsChangedByHand_AreNotFollowed()
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Change(candidate.Id, r =>
        {
            r["sprk_confirmationstate"] = new OptionSetValue((int)CandidateState.Confirmed);
            r["sprk_confidenceband"] = new OptionSetValue(100000000);
            r["sprk_candidateid"] = Guid.NewGuid().ToString();
        });
        var store = _world.Store();

        (await store.FindAsync(candidate.Id, default)).Should().BeEquivalentTo(candidate);
        (await store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default)).Items.Should().ContainSingle().Which.State.Should().Be(CandidateState.Pending);
    }

    [Fact(DisplayName = "500b: the engine's own check refuses a candidate as not an engine row and names its kind")]
    public void TheEnginesCheck_NamesACandidate()
    {
        _world.Seed(Cand.Candidate());
        var row = _world.Rows.Single();

        var verdict = EngineRowSeal.Verify(row, CandidateWorld.App);
        (verdict.Verified, verdict.Reason, verdict.Kind).Should().Be((null, EngineRowSeal.NotEngine, EngineRowSeal.DocketCandidateKind));

        row["sprk_eventtypecode"] = "US.PAT.OA.RESPOND";
        EngineRowSeal.Verify(row, CandidateWorld.App).Kind.Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: the kind is named only for a row whose stamps are a candidate's: not for one that was changed, one of a person, or an engine Task given the type")]
    [MemberData(nameof(EachDifference))]
    [InlineData("a retyped Task without its rule stamps")]
    [InlineData("a key of another kind")]
    public void TheKind_IsNamedForACandidateOnly(string difference)
    {
        var changesThePayloadOnly = difference.StartsWith("payload", StringComparison.Ordinal);
        _world.Seed(Cand.Candidate(), r =>
        {
            if (Differences.TryGetValue(difference, out var known))
                known.Change(r);
            else if (difference == "a key of another kind")
                r["sprk_intentkey"] = "cand-action:" + Guid.NewGuid().ToString("N");
            else
                r["sprk_engineseal"] = "v1:sha256:" + new string('1', 64); // the seal is the Task's own, over the stamps it had
        }, reseal: Differences.TryGetValue(difference, out var d) ? d.Reseal : difference == "a key of another kind");

        var verdict = EngineRowSeal.Verify(_world.Rows.Single(), CandidateWorld.App);
        verdict.Reason.Should().Be(EngineRowSeal.NotEngine, "the name changes no answer");
        // A payload is not a stamp: the seal check does not read it.
        verdict.Kind.Should().Be(changesThePayloadOnly || difference == "key" ? EngineRowSeal.DocketCandidateKind : null);
    }

    // ── The finished marker ────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string?, bool> Markers() => new()
    {
        { "Pending", null, false }, { "Confirmed", null, false }, { "Corrected", null, false },
        { "Confirmed", "recorded", true }, { "Corrected", "recorded", true }, { "Dismissed", null, true },
    };

    [Theory(DisplayName = "500b must-fire: the finished marker is set in the update that stores the finished payload and in no other; confirmed without its Action is not finished")]
    [MemberData(nameof(Markers))]
    public async Task TheFinishedMarker_FollowsThePayload(string state, string? action, bool finished)
    {
        var candidate = _world.Seed(Cand.Candidate());
        var next = candidate with { State = Enum.Parse<CandidateState>(state), ActionEventId = action is null ? null : Guid.NewGuid() };

        (await _world.Store().ReplaceAsync(next, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);

        var fields = _world.Updates.Should().ContainSingle().Subject.Fields;
        (fields.TryGetValue("sprk_candidatefinished", out var says) ? says : null).Should().Be(finished ? true : null);
        (await _world.Store().FindAsync(candidate.Id, default))!.IsFinished.Should().Be(finished);
        (await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default)).Items.Should().HaveCount(finished ? 0 : 1);
    }

    [Fact(DisplayName = "500b must-fire: a finished candidate is never made unfinished")]
    public async Task AFinishedCandidate_StaysFinished()
    {
        var candidate = _world.Seed(Cand.Candidate() with { State = CandidateState.Dismissed });
        await FluentActions.Awaiting(() => _world.Store().ReplaceAsync(candidate with { State = CandidateState.Pending }, 1, default)).Should().ThrowAsync<ArgumentException>();
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a finished candidate is not created, so a new row always says not finished")]
    public async Task AFinishedCandidate_IsNotCreated()
    {
        await FluentActions.Awaiting(() => _world.Store().CreateAsync(Cand.Candidate() with { State = CandidateState.Dismissed }, default)).Should().ThrowAsync<ArgumentException>()
            .WithMessage("A new candidate is not finished.*");
        _world.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: the list of open candidates does not read finished rows, and reads a row whose marker is empty")]
    public async Task TheOpenList_ReadsNoFinishedRow()
    {
        var open = _world.Seed(Cand.Candidate(), r => r.Attributes.Remove("sprk_candidatefinished"));
        for (var i = 1; i < 6; i++)
            _world.Seed(Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(-i))) with { State = CandidateState.Dismissed });

        var page = await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);

        (page.Items.Single().Id, page.LeftOut, _world.RowsAnswered).Should().Be((open.Id, false, 1));
        (await _world.Store().FindByKeyAsync(open.Key, default))!.Id.Should().Be(open.Id, "an empty marker says not finished");
    }

    [Theory(DisplayName = "500b must-fire: a marker that is not what the payload says is a refused row: a wrong Yes and a wrong No")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AWrongMarker_IsRefused(bool finished, bool marker)
    {
        var candidate = _world.Seed(Cand.Candidate() with { State = finished ? CandidateState.Dismissed : CandidateState.Pending }, r => r["sprk_candidatefinished"] = marker);

        CandidateRow.Check(_world.Rows.Single(), CandidateWorld.App).Reason.Should().Be(CandidateRow.FinishedMismatch);
        (await _world.Store().FindAsync(candidate.Id, default)).Should().BeNull();
        await FluentActions.Awaiting(() => _world.Store().FindByKeyAsync(candidate.Key, default)).Should().ThrowAsync<CandidateUnavailableException>();
    }

    // ── The column security ────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Unsecured() => new(
        ["not secured", "not stated", "no such column", "metadata unreadable", "only the payload is secured", "only the finished marker is secured", "no finished column"]);

    [Theory(DisplayName = "500b must-fire: while the payload and the finished column are not both known to be secured, nothing is read and nothing is stored")]
    [MemberData(nameof(Unsecured))]
    public async Task WithoutASecuredPayloadColumn_TheStoreIsUnavailable(string how)
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Metadata = how switch
        {
            "not secured" => () => CandidateWorld.Column(false),
            "not stated" => () => CandidateWorld.Column(null),
            "no such column" => () => new Dictionary<string, ColumnMetadata>(),
            "only the payload is secured" => () => CandidateWorld.Columns(true, false),
            "only the finished marker is secured" => () => CandidateWorld.Columns(false, true),
            "no finished column" => () => CandidateWorld.Columns(true, true).Where(c => c.Key != "sprk_candidatefinished").ToDictionary(),
            _ => () => throw new InvalidOperationException("down"),
        };
        var store = _world.Store();

        Func<Task>[] writes = [() => store.CreateAsync(candidate, default), () => store.ReplaceAsync(candidate, 1, default)];
        foreach (var call in ReadsOf(store, candidate).Concat(writes))
            await FluentActions.Awaiting(call).Should().ThrowAsync<CandidateUnavailableException>();
        _world.Queries.Should().Be(0);
        _world.Updates.Should().BeEmpty();
        _world.Lease.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b: a column that does not exist yet is a warning; one that exists and is not secured is an error, whatever the other one is")]
    [InlineData(null, null, LogLevel.Warning)]
    [InlineData(true, null, LogLevel.Warning)]
    [InlineData(null, false, LogLevel.Error)]
    [InlineData(false, null, LogLevel.Error)]
    [InlineData(true, false, LogLevel.Error)]
    public async Task AnUnavailableColumn_IsLoggedByWhatIsWrong(bool? payload, bool? finished, LogLevel level)
    {
        _world.Metadata = () => CandidateWorld.Columns(payload ?? true, finished ?? true)
            .Where(c => (c.Key == "sprk_candidatepayload" ? payload : finished) is not null).ToDictionary();
        var log = new ListLogger<DataverseCandidateStore>();

        await FluentActions.Awaiting(() => _world.Store(logger: log).FindAsync(Guid.NewGuid(), default)).Should().ThrowAsync<CandidateUnavailableException>();

        log.Lines.Should().ContainSingle().Which.Should().StartWith(level + " ");
    }

    private static Func<Task>[] ReadsOf(DataverseCandidateStore store, DocketCandidate candidate) =>
    [
        () => store.FindAsync(candidate.Id, default),
        () => store.FindByKeyAsync(candidate.Key, default),
        () => store.QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default),
    ];

    // ── The replace ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500b must-fire: a replace writes the payload, the state, the band and, for a finished one, the marker, on the version it read, and takes no lease")]
    public async Task AReplace_WritesItsColumns_OnTheVersionRead()
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Change(candidate.Id, _ => { });
        var next = candidate with { State = CandidateState.Dismissed, Band = ConfidenceBand.Red, DispositionedBy = Cand.Person };

        var result = await _world.Store().ReplaceAsync(next, 1, default);

        result.Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        result.Candidate.Should().BeEquivalentTo(next with { Version = 2 });
        var (id, version, fields) = _world.Updates.Should().ContainSingle().Subject;
        (id, version).Should().Be((candidate.Id, "2"));
        fields.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_candidatepayload"] = CandidatePayload.SerializeStored(next with { Version = 2 }),
            ["sprk_confirmationstate"] = new OptionSetValue((int)CandidateState.Dismissed),
            ["sprk_confidenceband"] = new OptionSetValue((int)ConfidenceBand.Red),
            ["sprk_candidatefinished"] = true,
        });
        (await _world.Store().FindAsync(candidate.Id, default)).Should().BeEquivalentTo(next with { Version = 2 }, "the row is still accepted after its replace");
        _world.Lease.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a replace on another version, of a row changed since the read, or of a deleted one writes nothing")]
    public async Task AReplaceThatIsNotCurrent_WritesNothing()
    {
        var candidate = _world.Seed(Cand.Candidate());
        var store = _world.Store();

        var stale = await store.ReplaceAsync(candidate, 7, default);
        (stale.Outcome, stale.Candidate!.Version).Should().Be((CandidateStoreOutcome.Conflict, 1));

        _world.BeforeUpdate = () => _world.Change(candidate.Id, _ => { });
        (await store.ReplaceAsync(candidate, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Conflict);

        _world.BeforeUpdate = () => _world.Remove(candidate.Id);
        (await store.ReplaceAsync(candidate, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.NotFound);
        (await store.ReplaceAsync(candidate, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.NotFound);
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a replace keeps the row's id, right and first key, and a row read without its version is not replaced")]
    public async Task AReplace_KeepsWhatTheRowIsAbout()
    {
        var candidate = _world.Seed(Cand.Candidate());
        var stored = _world.Rows.Single();
        var replacer = new CandidateRowReplacer(_world.Mock.Object, _world.Register);
        stored["versionnumber"] = 1L;
        var row = CandidateRow.Check(stored, CandidateWorld.App).Row!;

        foreach (var other in new[]
                 {
                     candidate with { Id = Guid.NewGuid() }, candidate with { RightId = Cand.OtherRight },
                     candidate with { OfficeDate = candidate.OfficeDate.AddDays(1) },
                 })
        {
            await FluentActions.Awaiting(() => replacer.ReplaceAsync(row, other, default)).Should().ThrowAsync<ArgumentException>();
        }

        stored.Attributes.Remove("versionnumber");
        CandidateRow.Check(stored, CandidateWorld.App).Should().Be(new CandidateRowVerdict(null, CandidateRow.VersionMissing));
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a payload that does not fit its column is not stored")]
    public async Task APayloadThatDoesNotFit_IsNotStored()
    {
        var candidate = _world.Seed(Cand.Candidate());
        var large = candidate with { Facts = [Cand.Fact("text", new string('x', CandidatePayload.MaxLength))] };

        await FluentActions.Awaiting(() => _world.Store().ReplaceAsync(large, 1, default)).Should().ThrowAsync<ArgumentException>();
        _world.Updates.Should().BeEmpty();
    }

    // ── A corrected key ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500b: a corrected candidate is found by its corrected key and by its first key, which its row keeps")]
    public async Task ACorrectedCandidate_IsFoundByBothKeys()
    {
        var candidate = _world.Seed(Cand.Candidate());
        var corrected = Corrected(candidate, OtherCode);
        var store = _world.Store();

        (await store.ReplaceAsync(corrected, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);

        (await store.FindByKeyAsync(candidate.Key, default))!.Id.Should().Be(candidate.Id);
        (await store.FindByKeyAsync(corrected.Key, default))!.Id.Should().Be(candidate.Id);
        _world.Rows.Single()["sprk_intentkey"].Should().Be(candidate.Key.ToClaimKey());
        _world.Lease.Asked.Should().Equal($"rules-candidate-right:{Cand.Right:D}");
    }

    [Fact(DisplayName = "500b must-fire: a correction to a key another candidate holds, as it stands or from before its own correction, writes nothing")]
    public async Task ACorrectionToAHeldKey_IsAConflict()
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Seed(Corrected(Cand.Candidate(Cand.Signal(code: OtherCode)), "US.PAT.NOA.MAILED"));

        foreach (var held in new[] { OtherCode, "US.PAT.NOA.MAILED" })
            (await _world.Store().ReplaceAsync(Corrected(candidate, held), 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Conflict, held);
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: two corrections to one key at once: one is stored, in every round")]
    public async Task TwoCorrectionsToOneKey_StoreOne()
    {
        var key = Cand.Candidate(Cand.Signal(code: OtherCode)).Key;
        static async Task<CandidateStoreOutcome?> Correct(CandidateWorld world, DocketCandidate candidate, CandidateKey key)
        {
            try
            {
                return (await world.Store().ReplaceAsync(Corrected(candidate, OtherCode) with { OfficeDate = key.OfficeDate }, 1, default)).Outcome;
            }
            catch (CandidateUnavailableException)
            {
                return null; // the lease was held elsewhere
            }
        }

        for (var round = 0; round < 20; round++)
        {
            // Fresh rows each round, and each read waits a moment for the other caller's: without the lease both would have read before either writes.
            var world = new CandidateWorld();
            var one = world.Seed(Cand.Candidate());
            var other = world.Seed(Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(1))));
            var reads = 0;
            var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            world.AfterRead = () =>
            {
                if (Interlocked.Increment(ref reads) == 4) // two callers, each with a read by id and a read of the right
                    both.TrySetResult();
                return Task.WhenAny(both.Task, Task.Delay(TimeSpan.FromMilliseconds(30)));
            };

            var outcomes = await Task.WhenAll(Task.Run(() => Correct(world, one, key)), Task.Run(() => Correct(world, other, key)));

            outcomes.Count(o => o == CandidateStoreOutcome.Replaced).Should().Be(1, "round {0}", round);
            world.Rows.Select(r => CandidatePayload.TryParseStored((string)r["sprk_candidatepayload"])!.Key).Count(k => k == key).Should().Be(1);
        }
    }

    [Theory(DisplayName = "500b must-fire: without the right's lease, or once it is lost, a key is not changed")]
    [InlineData("refused")]
    [InlineData("lost")]
    [InlineData("failed")]
    public async Task WithoutTheLease_AKeyIsNotChanged(string how)
    {
        var candidate = _world.Seed(Cand.Candidate());
        (_world.Lease.Refuses, _world.Lease.Loses, _world.Lease.Fails) = (how == "refused", how == "lost", how == "failed");
        var store = _world.Store();

        await FluentActions.Awaiting(() => store.ReplaceAsync(Corrected(candidate, OtherCode), 1, default)).Should().ThrowAsync<CandidateUnavailableException>();
        await FluentActions.Awaiting(() => store.CreateAsync(Cand.Candidate(Cand.Signal(code: OtherCode)), default)).Should().ThrowAsync<CandidateUnavailableException>();
        _world.Updates.Should().BeEmpty();

        (await store.ReplaceAsync(candidate with { Band = ConfidenceBand.Red }, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced, "no key changes");
    }

    // ── The queue ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A spread of candidates over states, bands, owners, rights and days, with equal days among them.</summary>
    private IReadOnlyList<DocketCandidate> SeedAQueue(InMemoryCandidateStore reference, int count)
    {
        var all = new List<DocketCandidate>();
        for (var i = 0; i < count; i++)
        {
            var right = i % 3 == 0 ? Cand.OtherRight : Cand.Right;
            var candidate = Cand.Candidate(Cand.Signal(right: right, officeDate: Cand.OfficeDate.AddDays(-i))) with
            {
                Sources = [new CandidateSource(i % 5 < 2 ? CandidateChannel.OfficeFeed : CandidateChannel.Email, "m-" + i, new DateOnly(2026, 12, 1 + (i % 5)))],
                Band = i % 2 == 0 ? ConfidenceBand.Red : ConfidenceBand.Yellow,
                OwnerId = i % 4 == 0 ? Cand.Reviewer : null,
            };
            candidate = (i % 7) switch
            {
                1 => candidate with { State = CandidateState.Dismissed },
                2 => candidate with { State = CandidateState.Confirmed },
                3 => candidate with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() },
                4 => Corrected(candidate, OtherCode),
                5 => Corrected(candidate, OtherCode, Guid.NewGuid()),
                _ => candidate,
            };
            all.Add(_world.Seed(candidate));
            reference.Put(candidate);
        }

        return all;
    }

    public static TheoryData<string> Queries() => new(["open", "corrected", "owner", "band", "yellow band", "office", "age", "all together"]);

    [Theory(DisplayName = "500b must-fire: the queue answers as the contract's reference store does: same rows, order and end, at any page size")]
    [MemberData(nameof(Queries))]
    public async Task TheQueue_AnswersTheContract(string which)
    {
        var reference = new InMemoryCandidateStore();
        SeedAQueue(reference, 90);
        reference.OfficeByRight[Cand.Right] = _world.OfficeOf[Cand.Right] = "US";
        reference.OfficeByRight[Cand.OtherRight] = _world.OfficeOf[Cand.OtherRight] = "EP";
        var open = new CandidateQuery(CandidateQueryScope.Open, 1);
        var asked = which switch
        {
            "open" => open,
            "corrected" => open with { Scope = CandidateQueryScope.Corrected },
            "owner" => open with { OwnerId = Cand.Reviewer },
            "band" => open with { Band = ConfidenceBand.Red },
            "yellow band" => open with { Band = ConfidenceBand.Yellow },
            "office" => open with { OfficeCode = "EP" },
            "age" => open with { ReceivedOnOrBefore = new DateOnly(2026, 12, 3) },
            _ => open with { OwnerId = Cand.Reviewer, Band = ConfidenceBand.Red, OfficeCode = "US", ReceivedOnOrBefore = new DateOnly(2026, 12, 4) },
        };

        foreach (var size in new[] { 1, 4, 50, 200 })
        {
            var expected = await WalkAsync(reference, asked with { PageSize = size });
            expected.Should().NotBeEmpty();
            (await WalkAsync(_world.Store(), asked with { PageSize = size })).Should().Equal(expected, $"{which}, {size} a page");
        }
    }

    [Fact(DisplayName = "500b must-fire: the red filter finds a candidate from an office feed that is stored yellow, and the yellow one does not; must-not-fire: one from mail is found by its stored band")]
    public async Task ABandFilter_TakesAFeedCandidateAsRed()
    {
        var feed = _world.Seed(Cand.Candidate());
        var mail = _world.Seed(Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email, officeDate: Cand.OfficeDate.AddDays(-1))));
        var redMail = _world.Seed(Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email, trust: SignalMapTrust.Red, officeDate: Cand.OfficeDate.AddDays(-2))));
        (feed.Band, mail.Band, redMail.Band).Should().Be((ConfidenceBand.Yellow, ConfidenceBand.Yellow, ConfidenceBand.Red));
        async Task<IEnumerable<Guid>> FoundAsync(ConfidenceBand band) =>
            (await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10, Band: band), default)).Items.Select(c => c.Id);

        (await FoundAsync(ConfidenceBand.Red)).Should().BeEquivalentTo([feed.Id, redMail.Id]);
        (await FoundAsync(ConfidenceBand.Yellow)).Should().Equal(mail.Id);
    }

    [Fact(DisplayName = "500b must-fire: the band column of a candidate from an office feed holds the shown band, at the create and at a replace; must-not-fire: one from mail keeps its stored band")]
    public async Task TheBandColumn_HoldsTheShownBand()
    {
        var feed = _world.Seed(Cand.Candidate());
        var mail = _world.Seed(Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email, officeDate: Cand.OfficeDate.AddDays(-1))));
        (feed.Band, mail.Band).Should().Be((ConfidenceBand.Yellow, ConfidenceBand.Yellow));

        CandidateEventCreator.BodyOf(feed)["sprk_confidenceband"].Should().Be((int)ConfidenceBand.Red);
        CandidateEventCreator.BodyOf(mail)["sprk_confidenceband"].Should().Be((int)ConfidenceBand.Yellow);

        (await _world.Store().ReplaceAsync(feed, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        (await _world.Store().ReplaceAsync(mail, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        _world.Updates.Select(u => ((OptionSetValue)u.Fields["sprk_confidenceband"]).Value).Should().Equal((int)ConfidenceBand.Red, (int)ConfidenceBand.Yellow);
        (await _world.Store().FindAsync(feed.Id, default))!.Band.Should().Be(ConfidenceBand.Yellow, "the payload keeps the stored band");
    }

    /// <summary>The ids of every page, in order. A page that says more follow holds a row, and no row comes twice.</summary>
    private static async Task<List<Guid>> WalkAsync(ICandidateStore store, CandidateQuery query)
    {
        var ids = new List<Guid>();
        while (true)
        {
            var page = await store.QueryAsync(query, default);
            page.Items.Count.Should().BeLessThanOrEqualTo(query.PageSize);
            ids.AddRange(page.Items.Select(c => c.Id));
            ids.Should().OnlyHaveUniqueItems();
            if (query.After is not null)
                page.Items.Should().NotBeEmpty("the page before it said that more follow");
            if (!page.HasMore)
                return ids;
            page.Items.Should().NotBeEmpty();
            query = query with { After = CandidatePosition.Of(page.Items[^1]) };
        }
    }

    [Fact(DisplayName = "500b must-fire: a queue read goes on past the first Dataverse page")]
    public async Task TheQueue_ReadsEveryPage()
    {
        var count = DataverseCandidateStore.ScanPageSize + 5;
        for (var i = 0; i < count; i++)
            _world.Seed(Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(-i))));

        (await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, count), default)).Items.Should().HaveCount(count);
        _world.Queries.Should().Be(2);
    }

    [Fact(DisplayName = "500b must-fire: with more open candidates than one queue page may read, the queue answers from those it read and says that it is not complete; another scope is unavailable")]
    public async Task TheQueue_IsBounded()
    {
        var candidate = _world.Seed(Cand.Candidate(), r => r["versionnumber"] = 1L);
        var row = _world.Rows.Single();
        var reads = 0;
        _world.Mock.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                reads++;
                return new EntityCollection([.. Enumerable.Repeat(row, DataverseCandidateStore.ScanPageSize)]) { MoreRecords = true, PagingCookie = "c" };
            });

        var page = await _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Open, 10), default);

        (page.Items.Single().Id, page.LeftOut).Should().Be((candidate.Id, true));
        reads.Should().Be(DataverseCandidateStore.MaxScanned / DataverseCandidateStore.ScanPageSize);
        await FluentActions.Awaiting(() => _world.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Corrected, 10), default)).Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Theory(DisplayName = "500b must-fire: a refused row is told as left out, whatever the query asks for; must-not-fire: a queue without one")]
    [MemberData(nameof(Queries))]
    public async Task ARefusedRow_IsToldAsLeftOut(string which)
    {
        _world.OfficeOf[Cand.Right] = "US";
        var candidate = _world.Seed(Cand.Candidate());
        var open = new CandidateQuery(CandidateQueryScope.Open, 10);
        var asked = which switch
        {
            "corrected" => open with { Scope = CandidateQueryScope.Corrected },
            "owner" => open with { OwnerId = Cand.Reviewer },
            "band" => open with { Band = ConfidenceBand.Red },
            "office" => open with { OfficeCode = "US" },
            "age" => open with { ReceivedOnOrBefore = new DateOnly(2020, 1, 1) },
            "all together" => open with { OwnerId = Cand.Reviewer, After = new CandidatePosition(DateOnly.MaxValue, Guid.Empty), OfficeCode = "US" },
            _ => open,
        };
        (await _world.Store().QueryAsync(asked, default)).LeftOut.Should().BeFalse();

        _world.Change(candidate.Id, r => r["sprk_eventtypecode"] = "US.PAT.OA.RESPOND");
        (await _world.Store().QueryAsync(asked, default)).LeftOut.Should().BeTrue("a retyped row still has a candidate's key and payload");

        _world.Change(candidate.Id, r => r.Attributes.Remove("sprk_engineright"));
        (await _world.Store().QueryAsync(asked, default)).LeftOut.Should().BeTrue("a row without its right has no office, and stays in the read");
    }

    [Fact(DisplayName = "500b: the application's own user is needed to accept a row")]
    public async Task WithoutTheApplicationsUser_TheStoreIsUnavailable()
    {
        var candidate = _world.Seed(Cand.Candidate());
        _world.Identity = Guid.Empty;
        await FluentActions.Awaiting(() => _world.Store().FindAsync(candidate.Id, default)).Should().ThrowAsync<CandidateUnavailableException>();
    }
}
