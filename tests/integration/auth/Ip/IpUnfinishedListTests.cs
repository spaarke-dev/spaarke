using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): <see cref="IpUnfinishedList"/>, the administrators' list of what stays unfinished on IP rights. What each
/// source gives; that a right the caller can't read is in the answer as one general mark only; and that a source that could not be read, or has more than its
/// limit, is said.
/// </summary>
/// <remarks>The application's client is a strict mock over an in-memory world that answers reads only, so any write fails the test. The caller's client answers
/// the one read of rights, for the rights the caller may read.</remarks>
public sealed class IpUnfinishedListTests
{
    private const string RightTable = "sprk_ipright";
    private static readonly Guid App = InMemoryEntityWorld.ApplicationIdentity;
    private static readonly Guid PctType = Guid.Parse("0b450000-0000-4000-8000-0000000000f0");
    private static readonly Guid NationalType = Guid.Parse("0b450000-0000-4000-8000-0000000000f1");
    private static readonly Guid RegionalType = Guid.Parse("0b450000-0000-4000-8000-0000000000f2");
    private static readonly Guid DirectType = Guid.Parse("0b450000-0000-4000-8000-0000000000f3");
    private static readonly Guid NoActionType = Guid.Parse("0b450000-0000-4000-8000-0000000000f4");
    private static readonly Guid UncodedType = Guid.Parse("0b450000-0000-4000-8000-0000000000f5");
    private static readonly Guid ValidationType = Guid.Parse("0b450000-0000-4000-8000-0000000000f6");
    private static readonly Guid UnitaryType = Guid.Parse("0b450000-0000-4000-8000-0000000000f7");
    private static readonly Guid EuropeanType = Guid.Parse("0b450000-0000-4000-8000-0000000000f8");
    private static readonly Guid PriorityLink = Guid.Parse("0b450000-0000-4000-8000-0000000000e0");
    private static readonly Guid ProvisionalLink = Guid.Parse("0b450000-0000-4000-8000-0000000000e1");
    private static readonly Guid ContinuationLink = Guid.Parse("0b450000-0000-4000-8000-0000000000e2");
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Old = new(2026, 3, 14);
    private static readonly DateOnly New = new(2026, 4, 1);

    private static readonly string[] ChangeKinds = [IpUnfinishedList.ChangeOpen, IpUnfinishedList.ChangeNotUsable, IpUnfinishedList.EngineRefused];
    private static readonly string[] MistakeKinds = [IpUnfinishedList.MistakeNotTrusted, IpUnfinishedList.SettlementNotTrusted, IpUnfinishedList.AnswersDiffer];

    private readonly InMemoryEntityWorld _world = new();
    private readonly CallerOfRights _caller = new();
    private readonly IpRenewalDecisionWriterTests.CallerDouble _access = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpUnfinishedListTests> _log = new();
    private IpDeletedActionMark? _deletedMark;

    public IpUnfinishedListTests()
    {
        _access.OnRenewals.On(_world.Entities);
        Type(PctType, "WO-PAT-PCT", 659490000, IpBaseDateMap.FilingCode);
        Type(NationalType, "US-PAT-NP", 659490002, IpBaseDateMap.NationalPhaseEntryCode);
        Type(RegionalType, "EP-PAT-RP", 659490004, IpBaseDateMap.NationalPhaseEntryCode);
        Type(DirectType, "US-PAT-DIR", 659490000, IpBaseDateMap.FilingCode);
        Type(NoActionType, "XX-NONE", 659490000, IpBaseDateMap.NoActionSentinel);
        Type(ValidationType, "XX-PAT-VAL", 659490006, IpBaseDateMap.FilingCode);
        Type(UnitaryType, "EP-PAT-UP", 659490005, IpBaseDateMap.NoActionSentinel);
        Type(EuropeanType, "EP-PAT-APP", 659490000, IpBaseDateMap.FilingCode);
        _world.Add("sprk_iplinktype_ref", PriorityLink, ("sprk_code", "PRIORITY"));
        _world.Add("sprk_iplinktype_ref", ProvisionalLink, ("sprk_code", "US_PROVISIONAL_BENEFIT"));
        _world.Add("sprk_iplinktype_ref", ContinuationLink, ("sprk_code", "CONTINUATION"));
    }

    // ── The world ────────────────────────────────────────────────────────────────────────────────────────────────

    private static Guid N(int n) => Guid.Parse($"0b450001-0000-4000-8000-{n:x12}");

    private void Type(Guid id, string code, int route, string? creating) => _world.Add("sprk_ipfilingtype_ref", id,
        ("sprk_code", code), ("sprk_route", new OptionSetValue(route)), ("sprk_creatingactioncode", creating));

    /// <summary>A right that the caller can read, unless <paramref name="hidden"/>.</summary>
    private Guid RightAt(Guid id, Guid? type = null, Guid? parent = null, DateOnly? date = null, bool hidden = false, DateTime? modified = null)
    {
        _world.Add(RightTable, id,
            ("sprk_filingtypeid", type is { } t ? new EntityReference("sprk_ipfilingtype_ref", t) : null),
            ("sprk_parentrightid", parent is { } p ? new EntityReference(RightTable, p) : null),
            ("sprk_filingdate", date?.ToDateTime(TimeOnly.MinValue)),
            ("sprk_lifecycle", new OptionSetValue(659490001)),
            ("modifiedon", modified ?? Now.AddMinutes(-1)));
        if (!hidden)
            _caller.Readable[id] = NameOf(id);
        return id;
    }

    private static string NameOf(Guid id) => "Right " + id.ToString("D")[^4..];

    /// <summary>A change request, by default two hours old, of a date that was <see cref="Old"/>.</summary>
    private Entity Change(int n, Guid right, TimeSpan? age = null, Action<Entity>? change = null, ProcessingJobStatus status = ProcessingJobStatus.Pending,
        DateOnly? replaced = null, IReadOnlyList<IpRefusedRight>? refused = null, bool? more = null, params IpFactsChangeKind[] kinds)
    {
        IpFactsChangeKind[] what = kinds.Length == 0 ? [IpFactsChangeKind.FilingDate] : kinds;
        var content = new IpFactsChange(right, what, Person,
            what.Contains(IpFactsChangeKind.FilingDate) && status == ProcessingJobStatus.Pending ? replaced ?? Old : null, Refused: refused, MoreRefused: more);
        var by = new EntityReference("systemuser", App);
        var row = _world.Add("sprk_processingjob", N(0x10000 + n),
            ("sprk_jobtype", new OptionSetValue((int)ProcessingJobType.IpFactsChanged)), ("sprk_status", new OptionSetValue((int)status)),
            ("sprk_payload", content.ToContent()), ("createdby", by), ("modifiedby", by), ("createdon", Now - (age ?? TimeSpan.FromHours(2))), ("versionnumber", 1L));
        change?.Invoke(row);
        return row;
    }

    private void Action(Guid right, string code, Guid? createdBy = null, IpCreatingTrigger trigger = IpCreatingTrigger.Created) =>
        _world.Add("sprk_event", IpCreatingActionWriter.ActionIdOf(right, trigger, code),
            ("sprk_eventtypecode", code), ("sprk_regardingipright", new EntityReference(RightTable, right)),
            ("createdby", new EntityReference("systemuser", createdBy ?? App)));

    private Entity Renewal(Guid right, DateTime? decidedOn = null) => _world.Add("sprk_iprenewal", RenewalOf(right),
        ("createdon", RowCreatedAt), ("sprk_rightid", new EntityReference(RightTable, right)), ("sprk_periodnumber", 4),
        ("sprk_outcome", new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel)), ("sprk_decidedon", decidedOn ?? ClosedAt),
        ("sprk_duedate", InMemoryEntityWorld.Day("2026-06-01")));

    /// <summary>A renewal period of <paramref name="right"/> that was not paid, or with <paramref name="outcome"/>.</summary>
    private Entity NotPaid(Guid right, long outcome = IpFactCodes.OutcomeNotPaid)
    {
        var row = Renewal(right);
        row["sprk_outcome"] = new OptionSetValue((int)outcome);
        return row;
    }

    private Entity Store(Entity record) => IpReinstatementSamples.Store(_world, record);

    private static Entity ChangedForAPerson(Entity record)
    {
        record["modifiedonbehalfby"] = new EntityReference("systemuser", OtherPerson);
        return record;
    }

    /// <summary>A right that states <paramref name="stated"/> about priority: "No priority claimed", unless the test says otherwise.</summary>
    private Guid Stating(Guid id, Guid? type = null, Guid? parent = null, long? stated = 100000001, bool hidden = false)
    {
        RightAt(id, type, parent, hidden: hidden);
        if (stated is { } value)
            _world.Row(RightTable, id)["sprk_priorityclaim"] = new OptionSetValue((int)value);
        return id;
    }

    /// <summary>A link from <paramref name="from"/> to <paramref name="to"/>, or to a right outside the portfolio.</summary>
    private void Linked(int n, Guid from, Guid? to, Guid? type = null, bool claimed = true) => _world.Add("sprk_iprightlink", N(0x20000 + n),
        ("sprk_fromrightid", new EntityReference(RightTable, from)), ("sprk_torightid", to is { } end ? new EntityReference(RightTable, end) : null),
        ("sprk_linktypeid", new EntityReference("sprk_iplinktype_ref", type ?? PriorityLink)), ("sprk_claimed", claimed));

    private Task<IResult> CallAsync() => IpUnfinishedList.ReadAsync(
        _world.Entities.Object, MistakeReader(_world.Entities.Object), _caller,
        IpUnfinishedList.RenewalRightsOf(Person, _access, _world.Entities.Object, _log), new FakeTimeProvider(new DateTimeOffset(Now)), _log, "trace", CancellationToken.None, _deletedMark);

    private async Task<IpUnfinishedList.Answer> ReadAsync() =>
        (await CallAsync()).Should().BeOfType<Ok<IpUnfinishedList.Answer>>().Subject.Value!;

    private static IpUnfinishedList.Entry Entry(string kind, Guid right, string? code = null, DateTime? since = null) =>
        new(kind, new IpUnfinishedList.EntryRight(right, NameOf(right)), code, since);

    /// <summary>The list has exactly <paramref name="entries"/>, all of it was read, and nobody else's right is among them.</summary>
    private static void Exactly(IpUnfinishedList.Answer answer, params IpUnfinishedList.Entry[] entries)
    {
        answer.Entries.Should().BeEquivalentTo(entries);
        (answer.OthersExist, answer.NotComplete).Should().Be((false, false));
        answer.NotRead.Should().BeEmpty();
    }

    // ── The sources ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NothingUnfinished_IsAnEmptyList_ThatWasReadCompletely()
    {
        Exactly(await ReadAsync());
        _caller.Reads.Should().ContainSingle("the caller's read is made whatever was found");
    }

    [Fact]
    public async Task AChangeRequest_IsListed_WhenItIsOpenForAnHour_AndNotBefore()
    {
        var old = RightAt(N(1), PctType, date: New);
        var young = RightAt(N(2), PctType, date: New);
        Change(1, old, TimeSpan.FromHours(1));
        Change(2, young, TimeSpan.FromMinutes(59));
        Change(3, RightAt(N(3), PctType, date: New), status: ProcessingJobStatus.Completed);
        Change(4, old, TimeSpan.FromHours(5));

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, old, since: Now.AddHours(-5)));
    }

    /// <summary>An open request that only the setting of the filing date's copy holds back has that code. One that something else holds back too, or whose pass is
    /// under way, has none.</summary>
    [Theory]
    [InlineData("the setting", "ip_date_copy.setting_off")]
    [InlineData("the setting, in the middle of a pass", null)]
    [InlineData("another reason", null)]
    [InlineData("nothing said", null)]
    public async Task AnOpenRequestThatWaitsForTheSetting_SaysSo(string what, string? code)
    {
        var right = RightAt(N(1), PctType, date: New);
        IpRefusedRight[]? notCopied = what == "nothing said" ? null
            : [new(N(2), what == "another reason" ? IpPctFilingDateCorrection.NotReadCode : IpPctFilingDateCorrection.SettingOffCode)];
        var pass = new DateTimeOffset(Now.AddHours(-1));
        var content = new IpFactsChange(right, [IpFactsChangeKind.FilingDate], Person, Old, NotCopied: notCopied,
            Place: what.EndsWith("pass", StringComparison.Ordinal) ? new IpFactsPlace(pass, NotAllCopied: true) : null,
            LastPassOn: what.EndsWith("pass", StringComparison.Ordinal) ? null : pass);
        Change(1, right, change: row => row["sprk_payload"] = content.ToContent());

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, right, code, Now.AddHours(-2)));
    }

    /// <summary>A change that did not happen: the right holds what it held.</summary>
    [Fact]
    public async Task AChangeThatDidNotHappen_GivesNoEntry()
    {
        Change(1, RightAt(N(1), PctType, date: Old));
        Change(2, RightAt(N(2), DirectType, date: Old), refused: [new(N(2), "x")], kinds: [IpFactsChangeKind.FilingType, IpFactsChangeKind.FilingDate]);
        Exactly(await ReadAsync());

        // The controls: the same request, on a right that was changed; another parent alone, stored with its request; and an entry date, which is changed with its request.
        var changed = RightAt(N(4), PctType, date: New);
        Change(4, changed);
        var moved = RightAt(N(5), DirectType, modified: Now.AddHours(-1));
        Change(5, moved, kinds: IpFactsChangeKind.Parent);
        var entered = RightAt(N(6), NationalType, date: Old, modified: Now.AddHours(-3));
        Change(6, entered, kinds: [IpFactsChangeKind.FilingDate, IpFactsChangeKind.EntryDate]);
        var since = Now.AddHours(-2);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, changed, since: since), Entry(IpUnfinishedList.ChangeOpen, moved, since: since),
            Entry(IpUnfinishedList.ChangeOpen, entered, since: since));
    }

    /// <summary>A parent change that was put back: its first request is of a change that did not happen, and its second, stored after the right was put back, is listed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSecondRequestOfAParentChangeThatWasPutBack_IsListed(bool withADate)
    {
        var right = RightAt(N(1), ValidationType, date: Old, modified: Now.AddHours(-2).AddSeconds(-5));
        IpFactsChangeKind[] kinds = withADate ? [IpFactsChangeKind.Parent, IpFactsChangeKind.FilingDate] : [IpFactsChangeKind.Parent];
        if (withADate)
            Change(1, right, TimeSpan.FromHours(3), replaced: Old, kinds: kinds);
        Change(2, right, TimeSpan.FromHours(2), replaced: New, kinds: kinds);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, right, since: Now.AddHours(-2)));
    }

    public static TheoryData<string> WaysARowCannotBeUsed => new(["changed", "closed", "created", "content", "status", "on behalf"]);

    [Theory]
    [MemberData(nameof(WaysARowCannotBeUsed))]
    public async Task ChangeRequestsThatCannotBeUsed_AreOneEntryWithoutARight(string how)
    {
        var person = new EntityReference("systemuser", OtherPerson);
        for (var n = 1; n <= 2; n++)
        {
            Change(n, RightAt(N(n), PctType, date: New), change: row =>
            {
                switch (how)
                {
                    case "changed": row["modifiedby"] = person; break;
                    case "closed": (row["modifiedby"], row["sprk_status"]) = (person, new OptionSetValue((int)ProcessingJobStatus.Completed)); break;
                    case "created": row["createdby"] = person; break;
                    case "content": row["sprk_payload"] = "{}"; break;
                    case "status": row["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.Cancelled); break;
                    default: row["modifiedonbehalfby"] = person; break;
                }
            });
        }

        Exactly(await ReadAsync(), new IpUnfinishedList.Entry(IpUnfinishedList.ChangeNotUsable, null, IpProcessingJobStore.NotTrusted, null));
    }

    [Fact]
    public async Task APhaseRight_IsListed_WhenItDoesNotHoldTheDateOfItsPctApplication()
    {
        var pct = RightAt(N(1), PctType, date: New);
        RightAt(N(2), NationalType, pct, New);
        var other = RightAt(N(3), NationalType, pct, Old);
        var none = RightAt(N(4), RegionalType, pct);
        RightAt(N(5), DirectType, pct, Old);
        var undated = RightAt(N(6), PctType);
        RightAt(N(7), NationalType, undated, Old);
        RightAt(N(8), NationalType, RightAt(N(9), DirectType, date: New), Old);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.OtherFilingDate, other, IpUnfinishedList.OtherDateCode),
            Entry(IpUnfinishedList.OtherFilingDate, none, IpUnfinishedList.NoDateCode));
    }

    [Theory]
    [InlineData("EP-PAT-APP", 659490000)]
    [InlineData("EP-PAT-EPCT", 659490004)]
    [InlineData("EP-PAT-DIV", 659490000)]
    public async Task APartOfAEuropeanPatent_IsListed_WhenItDoesNotHoldTheDateOfThatPatent(string code, int route)
    {
        Type(EuropeanType, code, route, null);
        var patent = RightAt(N(1), EuropeanType, date: New);
        RightAt(N(2), ValidationType, patent, New);
        var other = RightAt(N(3), ValidationType, patent, Old);
        var none = RightAt(N(4), UnitaryType, patent);
        RightAt(N(5), DirectType, patent, Old);
        RightAt(N(6), NationalType, patent, Old);
        RightAt(N(7), ValidationType, RightAt(N(8), EuropeanType), Old);
        RightAt(N(9), ValidationType, RightAt(N(10), PctType, date: New), Old);
        RightAt(N(11), UnitaryType, RightAt(N(12), DirectType, date: New), Old);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.OtherFilingDate, other, IpUnfinishedList.OtherDateCode),
            Entry(IpUnfinishedList.OtherFilingDate, none, IpUnfinishedList.NoDateCode));
    }

    /// <summary>The European patent holds another date than its PCT application, and a validation another one than the patent: each is compared with the right
    /// directly above it.</summary>
    [Fact]
    public async Task EachLevel_IsComparedWithTheRightDirectlyAbove()
    {
        Type(EuropeanType, "EP-PAT-EPCT", 659490004, IpBaseDateMap.NationalPhaseEntryCode);
        var patent = RightAt(N(2), EuropeanType, RightAt(N(1), PctType, date: New), Old);
        RightAt(N(3), ValidationType, patent, Old);
        var part = RightAt(N(4), ValidationType, patent, New);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.OtherFilingDate, patent, IpUnfinishedList.OtherDateCode),
            Entry(IpUnfinishedList.OtherFilingDate, part, IpUnfinishedList.OtherDateCode));
    }

    [Fact]
    public async Task ARightTheEngineRefused_IsListed_FromOpenAndFromFailedRequests()
    {
        var pct = RightAt(N(1), PctType, date: New);
        var (young, failed) = (RightAt(N(2), DirectType), RightAt(N(3), DirectType));
        Change(1, pct, TimeSpan.FromMinutes(10), refused: [new(young, "engine.a")]);
        Change(2, pct, TimeSpan.FromDays(3), status: ProcessingJobStatus.Failed, refused: [new(failed, "engine.b")]);
        Change(3, pct, TimeSpan.FromDays(1), status: ProcessingJobStatus.Failed, refused: [new(failed, "engine.b")]);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.EngineRefused, young, "engine.a", Now.AddMinutes(-10)),
            Entry(IpUnfinishedList.EngineRefused, failed, "engine.b", Now.AddDays(-3)));

        Change(4, pct, TimeSpan.FromDays(1), status: ProcessingJobStatus.Failed, refused: [new(failed, "engine.b")], more: true);
        (await ReadAsync()).NotComplete.Should().BeTrue("a request that has more refused rights than it holds says so");
    }

    [Fact]
    public async Task StatementsAndSettlementsThatAreNotTrusted_AndAnswersThatDiffer_AreListedWithTheReadersCodes()
    {
        var rights = Enumerable.Range(1, 5).Select(n => RightAt(N(n), DirectType)).ToList();
        // 1: a trusted statement in force is not unfinished. 2: one that is not trusted.
        Renewal(rights[0]);
        Store(Record(Mistake(rights[0])));
        Renewal(rights[1]);
        ChangedForAPerson(Store(Record(Mistake(rights[1]))));
        // 3: its action code was changed too, so only its facts say what it is.
        Renewal(rights[2]);
        ChangedForAPerson(Store(Record(Mistake(rights[2]))))["sprk_actioncode"] = "ip-renewal-pay";
        // 4: a true outcome whose statement is not there. 5: two answers of one moment that do not agree.
        var answered = ClosedAt.AddHours(1);
        Renewal(rights[3], answered);
        Store(Record(TrueOutcome(Mistake(rights[3]), toWrite: answered)));
        Renewal(rights[4], answered);
        Store(Record(Mistake(rights[4])));
        Store(Record(TrueOutcome(Mistake(rights[4]), toWrite: answered)));
        Store(Record(TrueOutcome(Mistake(rights[4]), outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: answered)));

        Exactly(await ReadAsync(),
            Entry(IpUnfinishedList.MistakeNotTrusted, rights[1], IpPeriodCloseRecords.ChangedCode, InMemoryEntityWorld.Day("2026-12-21")),
            Entry(IpUnfinishedList.MistakeNotTrusted, rights[2], IpPeriodCloseRecords.OtherActionCode, InMemoryEntityWorld.Day("2026-12-21")),
            Entry(IpUnfinishedList.SettlementNotTrusted, rights[3], IpClosedByMistakeReader.StatementNotFoundCode, answered),
            Entry(IpUnfinishedList.AnswersDiffer, rights[4], IpClosedByMistakeReader.AnswersDifferCode));
    }

    [Fact]
    public async Task TheActionOfAnEarlierFilingType_IsListed_WithTheCodesOfTheFilingTypeChange()
    {
        RightAt(N(1), DirectType);
        Action(N(1), IpBaseDateMap.FilingCode);
        var changed = RightAt(N(2), NationalType);
        Action(changed, IpBaseDateMap.FilingCode);
        var noneNeeded = RightAt(N(3), NoActionType);
        Action(noneNeeded, IpBaseDateMap.NationalPhaseEntryCode);
        // A person's row at an Action's id is not the application's Action.
        RightAt(N(4), NationalType);
        Action(N(4), IpBaseDateMap.FilingCode, createdBy: OtherPerson);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.FilingTypeAction, changed, IpKeyFieldChange.KeyChangeNotice.ActionLeftCode),
            Entry(IpUnfinishedList.FilingTypeAction, noneNeeded, IpKeyFieldChange.KeyChangeNotice.ActionLeftCode));

        // The other case is counted apart, once a mark of a deleted Action says so.
        _deletedMark = (_, action, _) => Task.FromResult(action == IpCreatingActionWriter.ActionIdOf(changed, IpCreatingTrigger.Confirmed, IpBaseDateMap.NationalPhaseEntryCode));
        (await ReadAsync()).Entries.Where(e => e.Right!.Id == changed).Select(e => e.Code).Should().BeEquivalentTo(
            IpKeyFieldChange.KeyChangeNotice.ActionLeftCode, IpKeyFieldChange.KeyChangeNotice.ActionDeletedEarlierCode);
    }

    [Fact]
    public async Task ARightThatWasDeleted_IsNotSaidToBeOneTheCallerCannotOpen()
    {
        Change(1, N(1));
        Change(2, RightAt(N(2), PctType, date: New), refused: [new(N(3), "x")]);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, N(2), since: Now.AddHours(-2)));
    }

    // ── Statements about priority ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("PRIORITY", true)]
    [InlineData("US_PROVISIONAL_BENEFIT", true)]
    [InlineData("PRIORITY", false)]
    public async Task ARightThatStatesNoPriority_IsListed_WhenAClaimedLinkOfItClaimsPriority(string linkType, bool withAFilingType)
    {
        IpFactCodes.PriorityClaim(IpUnfinishedList.NoPriorityClaimedOption).Should().Be(IpFactCodes.PriorityNotClaimed);
        var right = Stating(N(1), withAFilingType ? DirectType : null);
        Linked(1, right, RightAt(N(2), DirectType), linkType == "PRIORITY" ? PriorityLink : ProvisionalLink);

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.PriorityStatement, right));
        IpUnfinishedList.Kinds.Should().EndWith([IpUnfinishedList.PriorityStatement, IpUnfinishedList.NotPaidNotClosed]);
    }

    [Theory]
    [InlineData("priority is claimed")]
    [InlineData("nothing is stated")]
    [InlineData("the link is not claimed")]
    [InlineData("another link type")]
    [InlineData("a link into the right")]
    [InlineData("no link")]
    public async Task AStatementThatNoClaimedPriorityLinkContradicts_IsNotListed(string what)
    {
        var other = RightAt(N(2), DirectType);
        var right = Stating(N(1), DirectType, stated: what switch { "priority is claimed" => 100000000, "nothing is stated" => null, _ => 100000001 });
        switch (what)
        {
            case "the link is not claimed": Linked(1, right, other, claimed: false); break;
            case "another link type": Linked(1, right, other, ContinuationLink); break;
            case "a link into the right": Linked(1, other, right); break;
            case "no link": break;
            default: Linked(1, right, other); break;
        }

        Exactly(await ReadAsync());
    }

    /// <summary>The list and the fact <c>priorityClaim</c> say the same of each right: whether its own statement is the one that is used.</summary>
    [Fact]
    public async Task OnlyARightThatAnswersForItself_IsListed_AsTheFactSays()
    {
        var unknownRoute = Guid.Parse("0b450000-0000-4000-8000-0000000000f9");
        var noRoute = Guid.Parse("0b450000-0000-4000-8000-0000000000fa");
        Type(unknownRoute, "XX-NEW", 659490099, IpBaseDateMap.FilingCode);
        _world.Add("sprk_ipfilingtype_ref", noRoute, ("sprk_code", "XX-BARE"), ("sprk_creatingactioncode", IpBaseDateMap.FilingCode));
        var (pct, patent) = (Stating(N(1), PctType), Stating(N(2), EuropeanType));
        Guid[] rights =
        [
            pct, patent, Stating(N(3), NationalType, pct), Stating(N(4), RegionalType, pct), Stating(N(5), ValidationType, patent), Stating(N(6), UnitaryType, patent),
            Stating(N(7), DirectType, pct), Stating(N(8)), Stating(N(9), parent: pct), Stating(N(10), unknownRoute, pct), Stating(N(11), noRoute, pct),
            // These name no right above them.
            Stating(N(12), NationalType), Stating(N(13), ValidationType),
        ];
        foreach (var (right, n) in rights.Select((r, n) => (r, n)))
            Linked(n, right, null);

        var facts = rights.ToDictionary(id => id, id => IpFactRows.RightOf(_world.Row(RightTable, id)));
        var types = _world.IdsOf("sprk_ipfilingtype_ref").ToDictionary(id => id, id => IpFactRows.FilingTypeOf(_world.Row("sprk_ipfilingtype_ref", id)));
        var own = rights.Where(id => IpFactAssembly.PriorityClaimRight(facts[id], facts, types) == id).ToList();

        own.Should().Equal(N(1), N(2), N(7), N(8), N(9), N(10), N(11));
        Exactly(await ReadAsync(), [.. own.Select(id => Entry(IpUnfinishedList.PriorityStatement, id))]);
    }

    /// <summary>The entry needs the right and the other end of its link. Without one of them the answer is the one for a world without the link.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AStatementAboutPriority_WhoseRightOrOtherEndTheCallerCannotRead_LeavesTheAnswerAsItIs(bool endHidden, bool rightHidden)
    {
        var right = Stating(N(1), DirectType, hidden: rightHidden);
        var end = RightAt(N(2), DirectType, hidden: endHidden);
        var without = JsonSerializer.Serialize(await ReadAsync());
        Linked(1, right, end);

        var answer = await ReadAsync();
        Exactly(answer);
        JsonSerializer.Serialize(answer).Should().Be(without);

        // The control: a caller who can read both.
        (_caller.Readable[right], _caller.Readable[end]) = (NameOf(right), NameOf(end));
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.PriorityStatement, right));
    }

    /// <summary>The mark is about the other kinds only, whether or not an entry about priority is shown.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheGeneralMark_IsStillSet_WhenAnotherKindHasAnEntryThatIsNotShown(bool priorityHidden)
    {
        var right = Stating(N(1), DirectType);
        Linked(1, right, RightAt(N(2), DirectType, hidden: priorityHidden));
        Change(1, RightAt(N(3), PctType, date: New, hidden: true));

        var answer = await ReadAsync();

        answer.OthersExist.Should().BeTrue();
        answer.Entries.Should().Equal(priorityHidden ? [] : [Entry(IpUnfinishedList.PriorityStatement, right)]);

        _world.RemoveWhere("sprk_processingjob", _ => true);
        (await ReadAsync()).OthersExist.Should().BeFalse();
    }

    [Fact]
    public async Task ARightWithSeveralLinks_IsOneEntry_WhenTheCallerCanReadOneOfTheirEnds()
    {
        var right = Stating(N(1), DirectType);
        Linked(1, right, RightAt(N(2), DirectType, hidden: true));
        Linked(2, right, RightAt(N(3), DirectType, hidden: true), ProvisionalLink);
        Exactly(await ReadAsync());

        Linked(3, right, RightAt(N(4), DirectType));
        Linked(4, right, RightAt(N(5), DirectType));
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.PriorityStatement, right));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALinkToARightOutsideThePortfolio_NeedsOnlyTheRightItself(bool hidden)
    {
        var right = Stating(N(1), DirectType, hidden: hidden);
        Linked(1, right, null);

        Exactly(await ReadAsync(), hidden ? [] : [Entry(IpUnfinishedList.PriorityStatement, right)]);
    }

    /// <summary>A named end that is not there is never "outside the portfolio", also when it can't be read which rights are gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALinkWhoseOtherEndWasDeleted_GivesNoEntry(bool whatIsGoneCanBeRead)
    {
        var right = Stating(N(1), DirectType);
        Linked(1, right, N(2));
        var asked = 0;
        _world.QueryFault = query =>
        {
            if (query.EntityName != RightTable || !query.ColumnSet.Columns.SequenceEqual(["sprk_iprightid"]))
                return;
            asked++;
            if (!whatIsGoneCanBeRead)
                throw new TimeoutException();
        };
        Exactly(await ReadAsync());
        asked.Should().Be(1);

        // The control: another link of it, to a right that is there.
        Linked(2, right, RightAt(N(3), DirectType));
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.PriorityStatement, right));
    }

    /// <summary>Without one of the two link types the list would only be shorter, so the kind is said as not read.</summary>
    [Theory]
    [InlineData("PRIORITY")]
    [InlineData("US_PROVISIONAL_BENEFIT")]
    public async Task WhenALinkTypeThatClaimsPriorityIsNotThere_TheKindIsSaidAsNotRead(string missing)
    {
        var right = Stating(N(1), DirectType);
        Linked(1, right, null, missing == "PRIORITY" ? ProvisionalLink : PriorityLink);
        _world.RemoveWhere("sprk_iplinktype_ref", t => t.GetAttributeValue<string>("sprk_code") == missing);

        var answer = await ReadAsync();

        answer.NotRead.Should().Equal(IpUnfinishedList.PriorityStatement);
        (answer.Entries.Count, answer.OthersExist, answer.NotComplete).Should().Be((0, false, false));
    }

    [Theory]
    [InlineData("sprk_iprightlink")]
    [InlineData("sprk_iplinktype_ref")]
    public async Task WhenTheLinksOrTheirTypesAreNotAnswered_TheKindIsSaidAsNotRead(string table)
    {
        Linked(1, Stating(N(1), DirectType), null);
        _world.AnswerFault = (query, answer) => query.EntityName == table ? null : answer;

        var answer = await ReadAsync();

        answer.NotRead.Should().Equal(IpUnfinishedList.PriorityStatement);
        answer.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ClaimedPriorityLinks_AreReadPageByPage_AndMoreThanTheLastPageIsSaid()
    {
        _world.PageSize = 2;
        var rights = Enumerable.Range(0, 2 * IpUnfinishedList.MaxPriorityLinkPages).Select(n => Stating(N(0x100 + n), DirectType)).ToList();
        foreach (var (right, n) in rights.Select((r, n) => (r, n)))
            Linked(n, right, null);
        IpUnfinishedList.Entry[] all = [.. rights.Select(r => Entry(IpUnfinishedList.PriorityStatement, r))];
        Exactly(await ReadAsync(), all);

        Linked(0x100, Stating(N(0x200), DirectType), null);
        var answer = await ReadAsync();
        (answer.NotComplete, answer.OthersExist, answer.NotRead.Count).Should().Be((true, false, 0));
        answer.Entries.Should().BeEquivalentTo(all);
    }

    /// <summary>The limit of a kind counts every entry; only <c>notComplete</c> says so.</summary>
    [Fact]
    public async Task MoreStatementsAboutPriorityThanTheLimit_ThatTheCallerCannotSee_SetOnlyNotComplete()
    {
        var end = RightAt(N(1), DirectType, hidden: true);
        for (var n = 0; n <= IpUnfinishedList.MaxEntriesPerKind; n++)
            Linked(n, Stating(N(0x100 + n), DirectType), end);

        var answer = await ReadAsync();

        (answer.NotComplete, answer.OthersExist, answer.Entries.Count, answer.NotRead.Count).Should().Be((true, false, 0, 0));
    }

    /// <summary>One line with the number of rights found, whoever may see them, and no id.</summary>
    [Fact]
    public async Task TheLog_SaysHowManyStatementsAboutPriorityWereFound_AndNamesNone()
    {
        string[] Lines() => [.. _log.Entries.Select(l => l.Message).Where(m => m.Contains("statement about priority", StringComparison.Ordinal))];
        await ReadAsync();
        Lines().Should().ContainSingle().Which.Should().Contain(" 0 right(s)");
        _log.Entries.Clear();

        var (shown, hidden, end) = (Stating(N(1), DirectType), Stating(N(2), DirectType, hidden: true), RightAt(N(3), DirectType, hidden: true));
        Linked(1, shown, null);
        Linked(2, shown, end);
        Linked(3, hidden, end);
        await ReadAsync();

        Lines().Should().ContainSingle().Which.Should().Contain(" 2 right(s)");
        foreach (var id in new[] { shown, hidden, end })
            _log.Entries.Should().NotContain(l => l.Message.Contains(id.ToString("D"), StringComparison.Ordinal));
    }

    // ── Renewal periods that were not paid ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The right is listed as long as it is not closed, also when it states no lifecycle.</summary>
    [Fact]
    public async Task ARightWithAPeriodThatWasNotPaid_IsListed_UntilItIsClosed()
    {
        var (right, noLifecycle) = (RightAt(N(1), DirectType), RightAt(N(2), DirectType));
        _world.Row(RightTable, noLifecycle).Attributes.Remove("sprk_lifecycle");
        NotPaid(right);
        NotPaid(noLifecycle);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.NotPaidNotClosed, right), Entry(IpUnfinishedList.NotPaidNotClosed, noLifecycle));

        _world.Row(RightTable, right)["sprk_lifecycle"] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.NotPaidNotClosed, noLifecycle));
    }

    [Theory]
    [InlineData(IpFactCodes.OutcomePaid)]
    [InlineData(IpFactCodes.OutcomeAbandoned)]
    [InlineData(IpFactCodes.OutcomeCancelled)]
    [InlineData(IpFactCodes.OutcomeOnHold)]
    [InlineData(100000007)]
    public async Task APeriodWithAnotherOutcome_IsNotListed(long outcome)
    {
        NotPaid(RightAt(N(1), DirectType), outcome);

        Exactly(await ReadAsync());
    }

    /// <summary>The right was reinstated after period 4: that period is behind it. After period 3 it is not.</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(3, true)]
    public async Task APeriodThatAReinstatementLeftBehind_IsNotListed(int lapsedPeriod, bool listed)
    {
        var right = RightAt(N(1), DirectType);
        NotPaid(right);
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, lapsedPeriod)));

        Exactly(await ReadAsync(), listed ? [Entry(IpUnfinishedList.NotPaidNotClosed, right)] : []);
    }

    /// <summary>A reinstatement says which of the right's own periods it left behind, and nothing of a design item's: that period stays an entry.</summary>
    [Fact]
    public async Task APeriodOfADesignItem_StaysListedAfterAReinstatement()
    {
        var right = RightAt(N(1), DirectType);
        NotPaid(right)["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", N(77));
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, 4)));

        Exactly(await ReadAsync(), Entry(IpUnfinishedList.NotPaidNotClosed, right));
    }

    [Fact]
    public async Task WhenAReinstatementCannotBeChecked_TheKindIsSaidAsNotRead()
    {
        var right = RightAt(N(1), DirectType);
        NotPaid(right);
        IpReinstatementSamples.StoreUndecidable(_world, IpReinstatementSamples.Facts(right, 4), lookupFault: true);

        var answer = await ReadAsync();

        answer.NotRead.Should().Equal(IpUnfinishedList.NotPaidNotClosed);
        answer.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the table")]
    [InlineData("an answer about the table")]
    [InlineData("a row")]
    [InlineData("an answer about a row")]
    [InlineData("a field-secured column")]
    [InlineData("an answer about the columns")]
    public async Task APeriodThatWasNotPaid_IsListed_OnlyWithTheCallersRightsOnTheRenewalRows_AndElseAsForARightTheyCannotRead(string what)
    {
        var right = RightAt(N(1), DirectType, hidden: true);
        var row = NotPaid(right);
        var hidden = JsonSerializer.Serialize(await ReadAsync());
        _caller.Readable[right] = NameOf(right);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.NotPaidNotClosed, right));

        _access.OnRenewals.Without(what, row.Id);
        var answer = await ReadAsync();

        (answer.Entries.Count, answer.OthersExist, answer.NotRead.Count, answer.NotComplete).Should().Be((0, true, 0, false));
        JsonSerializer.Serialize(answer).Should().Be(hidden);
    }

    [Fact]
    public async Task MorePeriodsThatWereNotPaidThanAreLookedAt_IsSaid()
    {
        for (var n = 0; n < IpUnfinishedList.MaxNotPaidPeriods; n++)
            NotPaid(RightAt(N(0x1000 + n), DirectType, hidden: true));
        (await ReadAsync()).NotComplete.Should().Be(IpUnfinishedList.MaxNotPaidPeriods > IpUnfinishedList.MaxEntriesPerKind);

        foreach (var n in Enumerable.Range(0, IpUnfinishedList.MaxNotPaidPeriods))
            _world.Row("sprk_iprenewal", RenewalOf(N(0x1000 + n)))["sprk_rightid"] = new EntityReference(RightTable, N(0x1000));
        (await ReadAsync()).NotComplete.Should().BeFalse("the limit itself is complete, and the periods of one right are one entry");

        NotPaid(RightAt(N(1), DirectType));
        (await ReadAsync()).NotComplete.Should().BeTrue();
    }

    // ── What the caller sees ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One entry of every kind for rights the caller can't read.</summary>
    private void HiddenEntriesOfEveryKind()
    {
        var pct = RightAt(N(0x51), PctType, date: New, hidden: true);
        Change(51, pct, TimeSpan.FromDays(9), refused: [new(RightAt(N(0x52), DirectType, hidden: true), "engine.hidden")]);
        RightAt(N(0x53), NationalType, pct, Old, hidden: true);
        Renewal(RightAt(N(0x54), DirectType, hidden: true));
        ChangedForAPerson(Store(Record(Mistake(N(0x54)))));
        Action(RightAt(N(0x55), NationalType, hidden: true), IpBaseDateMap.FilingCode);
        Linked(0x56, Stating(N(0x56), DirectType, hidden: true), null);
        NotPaid(RightAt(N(0x57), DirectType, hidden: true));
    }

    [Fact]
    public async Task RightsTheCallerCannotRead_AreOneGeneralMark_TheSameForOneAndForMany()
    {
        var shown = RightAt(N(1), PctType, date: New);
        Change(1, shown);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.ChangeOpen, shown, since: Now.AddHours(-2)));

        Change(2, RightAt(N(0x50), PctType, date: New, hidden: true), TimeSpan.FromHours(4));
        var one = await ReadAsync();
        HiddenEntriesOfEveryKind();
        var many = await ReadAsync();

        one.OthersExist.Should().BeTrue();
        one.Entries.Should().Equal(Entry(IpUnfinishedList.ChangeOpen, shown, since: Now.AddHours(-2)));
        var text = JsonSerializer.Serialize(many);
        text.Should().Be(JsonSerializer.Serialize(one), "neither a number nor a kind of them is told");
        foreach (var hidden in new[] { 0x50, 0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57 }.Select(N))
            text.Should().NotContain(hidden.ToString("D")).And.NotContain(NameOf(hidden));
    }

    /// <summary>The entry compares two rights, so it needs both. Without the right above, the answer is the one for a right the caller can't read.</summary>
    [Theory]
    [InlineData(IpUnfinishedList.OtherDateCode, false)]
    [InlineData(IpUnfinishedList.NoDateCode, false)]
    [InlineData(IpUnfinishedList.OtherDateCode, true)]
    [InlineData(IpUnfinishedList.NoDateCode, true)]
    public async Task ARightWithAnotherDate_IsListed_OnlyWhenTheCallerCanReadTheRightAboveToo(string code, bool european)
    {
        var pct = RightAt(N(1), european ? EuropeanType : PctType, date: New, hidden: true);
        var right = RightAt(N(2), european ? ValidationType : NationalType, pct, code == IpUnfinishedList.OtherDateCode ? Old : null, hidden: true);
        var neither = JsonSerializer.Serialize(await ReadAsync());

        _caller.Readable[right] = NameOf(right);
        var answer = await ReadAsync();
        (answer.Entries.Count, answer.OthersExist, answer.NotRead.Count, answer.NotComplete).Should().Be((0, true, 0, false));
        JsonSerializer.Serialize(answer).Should().Be(neither);

        _caller.Readable.Remove(right);
        _caller.Readable[pct] = NameOf(pct);
        JsonSerializer.Serialize(await ReadAsync()).Should().Be(neither);

        // The control: a caller who can read both.
        _caller.Readable[right] = NameOf(right);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.OtherFilingDate, right, code));
        _caller.Reads.Should().HaveCount(4, "both rights are in one read");
    }

    /// <summary>The refusal is about the named right; its time is that of the changed right's request.</summary>
    [Fact]
    public async Task TheTimeOfARefusal_IsGiven_OnlyFromRequestsOfRightsTheCallerCanRead()
    {
        var hidden = RightAt(N(1), PctType, date: New, hidden: true);
        var right = RightAt(N(2), DirectType);
        Change(1, hidden, TimeSpan.FromMinutes(50), refused: [new(right, "engine.a")]);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.EngineRefused, right, "engine.a"));

        Change(2, RightAt(N(3), PctType, date: New), TimeSpan.FromMinutes(20), refused: [new(right, "engine.a")]);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.EngineRefused, right, "engine.a", Now.AddMinutes(-20)));

        // The controls: a request of the refused right itself, and the changed right made readable.
        Change(3, right, TimeSpan.FromMinutes(30), refused: [new(right, "engine.a")]);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.EngineRefused, right, "engine.a", Now.AddMinutes(-30)));
        _caller.Readable[hidden] = NameOf(hidden);
        Exactly(await ReadAsync(), Entry(IpUnfinishedList.EngineRefused, right, "engine.a", Now.AddMinutes(-50)));
    }

    /// <summary>A statement or a true outcome whose record, or whose renewal row, names another right as well needs that right too.</summary>
    [Theory]
    [InlineData(IpUnfinishedList.MistakeNotTrusted, "record")]
    [InlineData(IpUnfinishedList.MistakeNotTrusted, "row")]
    [InlineData(IpUnfinishedList.SettlementNotTrusted, "row")]
    [InlineData(IpUnfinishedList.AnswersDiffer, "row")]
    public async Task AStatementThatNamesAnotherRightToo_IsListed_OnlyWhenTheCallerCanReadThatRight(string kind, string names)
    {
        var (right, other) = (RightAt(N(1), DirectType), RightAt(N(2), DirectType, hidden: true));
        var answered = ClosedAt.AddHours(1);
        var row = Renewal(right, kind == IpUnfinishedList.MistakeNotTrusted ? null : answered);
        switch (kind)
        {
            case IpUnfinishedList.MistakeNotTrusted:
                var record = ChangedForAPerson(Store(Record(Mistake(right))));
                if (names == "record")
                    record["sprk_regardingipright"] = new EntityReference(RightTable, other);
                break;
            case IpUnfinishedList.SettlementNotTrusted:
                Store(Record(TrueOutcome(Mistake(right), toWrite: answered)));
                break;
            default:
                Store(Record(Mistake(right)));
                Store(Record(TrueOutcome(Mistake(right), toWrite: answered)));
                Store(Record(TrueOutcome(Mistake(right), outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: answered)));
                break;
        }

        if (names == "row")
            row["sprk_rightid"] = new EntityReference(RightTable, other);

        var answer = await ReadAsync();
        (answer.Entries.Count, answer.OthersExist, answer.NotRead.Count, answer.NotComplete).Should().Be((0, true, 0, false));

        _caller.Readable[other] = NameOf(other);
        answer = await ReadAsync();
        (answer.OthersExist, answer.Entries.Should().ContainSingle().Subject).Should().BeEquivalentTo((false, new { Kind = kind, Right = new { Id = right } }));

        // A right that is not there asks nothing of the caller.
        _caller.Readable.Remove(other);
        _world.RemoveWhere(RightTable, r => r.Id == other);
        (await ReadAsync()).OthersExist.Should().BeFalse();
        (await ReadAsync()).Entries.Should().ContainSingle().Which.Kind.Should().Be(kind);
    }

    // ── The caller's rights on the renewal rows ──────────────────────────────────────────────────────────────────

    /// <summary>One entry of <paramref name="kind"/> about <paramref name="right"/>, and its renewal row.</summary>
    private Entity AnEntryOf(string kind, Guid right)
    {
        var answered = ClosedAt.AddHours(1);
        var row = Renewal(right, kind == IpUnfinishedList.MistakeNotTrusted ? null : answered);
        if (kind == IpUnfinishedList.MistakeNotTrusted)
        {
            ChangedForAPerson(Store(Record(Mistake(right))));
            return row;
        }

        Store(Record(TrueOutcome(Mistake(right), toWrite: answered)));
        if (kind == IpUnfinishedList.AnswersDiffer)
        {
            Store(Record(Mistake(right)));
            Store(Record(TrueOutcome(Mistake(right), outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: answered)));
        }

        return row;
    }

    public static TheoryData<string, string> EachMistakeKindWithout()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in MistakeKinds)
        {
            foreach (var what in new[] { "the table", "an answer about the table", "a row", "an answer about a row", "a field-secured column", "an answer about the columns" })
                data.Add(kind, what);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachMistakeKindWithout))]
    public async Task AMistake_IsListed_OnlyWithTheCallersRightsOnTheRenewalRows_AndElseAsForARightTheyCannotRead(string kind, string what)
    {
        var other = RightAt(N(1), PctType, date: New);
        Change(1, other);
        var right = RightAt(N(2), DirectType, hidden: true);
        var row = AnEntryOf(kind, right);
        var hidden = JsonSerializer.Serialize(await ReadAsync());
        _caller.Readable[right] = NameOf(right);
        var all = await ReadAsync();
        (all.Entries.Select(e => e.Kind).Should().Equal(IpUnfinishedList.ChangeOpen, kind).And.Subject.Count(), all.OthersExist).Should().Be((2, false));

        _access.OnRenewals.Without(what, row.Id);
        var answer = await ReadAsync();

        answer.Entries.Should().ContainSingle().Which.Kind.Should().Be(IpUnfinishedList.ChangeOpen, "the other kinds do not ask for the renewal rows");
        (answer.OthersExist, answer.NotRead.Count, answer.NotComplete).Should().Be((true, 0, false));
        JsonSerializer.Serialize(answer).Should().Be(hidden);
    }

    /// <summary>What is said of a statement comes from another right too: the rights on the rows of that one are needed as well.</summary>
    [Fact]
    public async Task AMistakeThatNamesAnotherRightToo_NeedsTheRightsOnTheRenewalRowsOfBoth()
    {
        var (right, other) = (RightAt(N(1), DirectType), RightAt(N(2), DirectType));
        Renewal(right);
        var rowOfOther = Renewal(other);
        ChangedForAPerson(Store(Record(Mistake(right))))["sprk_regardingipright"] = new EntityReference(RightTable, other);
        (await ReadAsync()).Entries.Should().ContainSingle().Which.Right!.Id.Should().Be(right);

        _access.OnRenewals.Rows[rowOfOther.Id] = AccessRights.None;
        var answer = await ReadAsync();

        (answer.Entries.Count, answer.OthersExist, answer.NotRead.Count).Should().Be((0, true, 0));
    }

    [Fact]
    public async Task TheRenewalRows_AreAskedAboutAsTheCaller_OnceForEachRight_AndOnlyForWhatCouldBeShown()
    {
        Change(1, RightAt(N(1), PctType, date: New));
        await ReadAsync();
        _access.OnRenewals.Asked.Should().BeEmpty("nothing was found that comes from a renewal row");

        // Two statements about two periods of one right, one about another right, and one about a right the caller can't read.
        var (right, other, hidden) = (RightAt(N(2), DirectType), RightAt(N(3), DirectType), RightAt(N(4), DirectType, hidden: true));
        var first = AnEntryOf(IpUnfinishedList.MistakeNotTrusted, right);
        ChangedForAPerson(Store(Record(Mistake(right, period: 5))))["sprk_actioncode"] = "ip-renewal-pay";
        var second = AnEntryOf(IpUnfinishedList.SettlementNotTrusted, other);
        AnEntryOf(IpUnfinishedList.MistakeNotTrusted, hidden);

        var answer = await ReadAsync();

        answer.Entries.Where(e => e.Kind != IpUnfinishedList.ChangeOpen).Select(e => e.Right!.Id).Should().BeEquivalentTo([right, right, other]);
        _access.OnRenewals.Asked[0].Should().Be((Person, RenewalRowRights.Privilege));
        _access.OnRenewals.Asked.Skip(1).Should().BeEquivalentTo([(Person, first.Id.ToString("D")), (Person, second.Id.ToString("D"))]);
    }

    /// <summary>The rows can't be read for the question: the kinds are not read, as for every source, and nothing is said of what was found.</summary>
    [Fact]
    public async Task WhenTheRowsOfARightCannotBeReadForTheQuestion_TheKindsAreSaidAsNotRead_AndTheOthersAreShown()
    {
        var (right, other) = (RightAt(N(1), DirectType), RightAt(N(2), DirectType));
        AnEntryOf(IpUnfinishedList.MistakeNotTrusted, right);
        AnEntryOf(IpUnfinishedList.SettlementNotTrusted, other);
        var questions = 0;
        _world.QueryFault = query =>
        {
            if (RenewalRowRights.IsWhichRows(query) && ++questions == 1)
                throw new TimeoutException("the fault's own text");
        };

        var answer = await ReadAsync();

        questions.Should().Be(2);
        answer.NotRead.Should().Equal(MistakeKinds);
        answer.Entries.Should().ContainSingle().Which.Right!.Id.Should().Be(other, "the rows of the other right were read");
        answer.OthersExist.Should().BeFalse();
        _log.Entries.Should().NotContain(l => l.Message.Contains("the fault's own text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACallerWhoMayReadNoRightAtAll_GetsTheGeneralMarkOnly()
    {
        HiddenEntriesOfEveryKind();
        _caller.Failure = StatusCodes.Status403Forbidden;

        var answer = await ReadAsync();
        (answer.Entries.Count, answer.OthersExist, answer.NotRead.Count, answer.NotComplete).Should().Be((0, true, 0, false));
    }

    /// <summary>A failure of the caller's own read is the same answer whether there is something hidden or nothing at all.</summary>
    [Theory]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    [InlineData(StatusCodes.Status429TooManyRequests)]
    [InlineData(0)]
    public async Task WhenTheCallersReadFails_TheAnswerSaysNothingAboutWhatExists(int status)
    {
        _caller.Failure = status;
        var empty = (await CallAsync()).Should().BeOfType<ProblemHttpResult>().Subject;
        HiddenEntriesOfEveryKind();
        var hidden = (await CallAsync()).Should().BeOfType<ProblemHttpResult>().Subject;

        JsonSerializer.Serialize(hidden.ProblemDetails).Should().Be(JsonSerializer.Serialize(empty.ProblemDetails));
        (hidden.StatusCode, hidden.ProblemDetails.Detail, hidden.ProblemDetails.Extensions["errorCode"]).Should().Be(
            (StatusCodes.Status500InternalServerError, IpUnfinishedList.NotReadDetail, IpErrorCodes.CheckFailed));
    }

    [Fact]
    public async Task TheLog_NamesNoRight()
    {
        HiddenEntriesOfEveryKind();
        Change(60, N(0x51), change: row => row["sprk_payload"] = "{}");
        await ReadAsync();

        _log.Entries.Should().NotBeEmpty();
        _log.Entries.Should().NotContain(l => l.Message.Contains("Right 0", StringComparison.Ordinal));
    }

    // ── Said, never shown as empty ───────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string[]> Sources => new()
    {
        { "sprk_processingjob", ChangeKinds },
        { "sprk_decisionrecord", [.. MistakeKinds, IpUnfinishedList.NotPaidNotClosed] },
        { "sprk_event", [IpUnfinishedList.FilingTypeAction] },
        { "sprk_ipfilingtype_ref", [IpUnfinishedList.OtherFilingDate, IpUnfinishedList.FilingTypeAction, IpUnfinishedList.PriorityStatement] },
        { "sprk_iprenewal", [.. MistakeKinds, IpUnfinishedList.NotPaidNotClosed] },
        { "sprk_iprightlink", [IpUnfinishedList.PriorityStatement] },
        { "sprk_iplinktype_ref", [IpUnfinishedList.PriorityStatement] },
    };

    /// <summary>A source that can't be read is named by its kinds; what the others found is still shown.</summary>
    [Theory]
    [MemberData(nameof(Sources))]
    public async Task ASourceThatCannotBeRead_IsSaid_AndTheOthersAreShown(string table, string[] kinds)
    {
        var pct = RightAt(N(1), PctType, date: New);
        Change(1, pct);
        RightAt(N(2), NationalType, pct, Old);
        Renewal(RightAt(N(3), DirectType));
        ChangedForAPerson(Store(Record(Mistake(N(3)))));
        Action(RightAt(N(4), NationalType, pct, New), IpBaseDateMap.FilingCode);
        Linked(1, Stating(N(5), DirectType), null);
        NotPaid(RightAt(N(6), DirectType));
        string[] all =
        [
            IpUnfinishedList.ChangeOpen, IpUnfinishedList.OtherFilingDate, IpUnfinishedList.MistakeNotTrusted, IpUnfinishedList.FilingTypeAction,
            IpUnfinishedList.PriorityStatement, IpUnfinishedList.NotPaidNotClosed,
        ];
        (await ReadAsync()).Entries.Select(e => e.Kind).Should().Equal(all);

        _world.QueryFault = query =>
        {
            if (query.EntityName == table)
                throw new TimeoutException("the fault's own text");
        };
        var answer = await ReadAsync();

        answer.NotRead.Should().BeEquivalentTo(kinds);
        answer.Entries.Select(e => e.Kind).Should().Equal(all.Except(kinds));
        _log.Entries.Should().NotContain(l => l.Message.Contains("the fault's own text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenOnlyTheRecordsWithAChangedActionCodeCannotBeLookedFor_ThatIsSaid_AndTheOthersAreShown()
    {
        Renewal(RightAt(N(1), DirectType));
        ChangedForAPerson(Store(Record(Mistake(N(1)))));
        _world.QueryFault = query =>
        {
            if (query.EntityName == "sprk_decisionrecord" && query.Criteria.Filters.Count == 3)
                throw new TimeoutException();
        };

        var answer = await ReadAsync();

        answer.Entries.Should().ContainSingle().Which.Kind.Should().Be(IpUnfinishedList.MistakeNotTrusted);
        answer.NotRead.Should().BeEquivalentTo(MistakeKinds);
    }

    /// <summary>A filing type without a known creating code can't say which Action is an earlier type's.</summary>
    [Fact]
    public async Task ARightWhoseFilingTypeHasNoKnownCreatingCode_IsSaidAsNotRead_AndNotListed()
    {
        Type(UncodedType, "XX-OLD", 659490000, null);
        (await ReadAsync()).NotRead.Should().BeEmpty("no right with an Action has that type");

        Action(RightAt(N(1), UncodedType), IpBaseDateMap.FilingCode);
        var answer = await ReadAsync();

        answer.NotRead.Should().Equal(IpUnfinishedList.FilingTypeAction);
        answer.Entries.Should().BeEmpty();
    }

    /// <summary>A source with more than its limit says so, whoever may read the rights that are left out.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoreEntriesThanTheLimitOfAKind_IsSaid(bool hidden)
    {
        var pct = RightAt(N(1), PctType, date: New);
        for (var n = 0; n < IpUnfinishedList.MaxEntriesPerKind; n++)
            RightAt(N(0x100 + n), NationalType, pct, Old, hidden);
        (await ReadAsync()).NotComplete.Should().BeFalse("the limit itself is complete");

        RightAt(N(0x1000), NationalType, pct, Old, hidden);
        var answer = await ReadAsync();

        (answer.NotComplete, answer.OthersExist, answer.Entries.Count).Should().Be((true, hidden, hidden ? 0 : IpUnfinishedList.MaxEntriesPerKind));
    }

    [Fact]
    public async Task MoreChangeRequestsOrPhaseRightsThanAreLookedAt_IsSaid()
    {
        var pct = RightAt(N(1), PctType, date: New);
        for (var n = 0; n <= IpUnfinishedList.MaxChangeRequests; n++)
            Change(n, pct, TimeSpan.FromMinutes(5));
        (await ReadAsync()).NotComplete.Should().BeTrue();

        _world.RemoveWhere("sprk_processingjob", _ => true);
        _world.PageSize = 2;
        for (var n = 0; n < 2 * IpUnfinishedList.MaxComparedRightPages; n++)
            RightAt(N(0x100 + n), NationalType, pct, New);
        Exactly(await ReadAsync());
        RightAt(N(0x200), NationalType, pct, Old);
        (await ReadAsync()).NotComplete.Should().BeTrue("the right past the last page was not compared");
    }

    /// <summary>The caller's own client: answers the read of rights by id, for the rights in <see cref="Readable"/>, with their names.</summary>
    private sealed class CallerOfRights : IDataverseUserClient
    {
        public Dictionary<Guid, string> Readable { get; } = [];

        public int? Failure { get; set; }

        public List<string> Reads { get; } = [];

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            relativePath.Should().StartWith("sprk_iprights?$select=sprk_iprightid,sprk_name&$filter=sprk_iprightid eq ");
            if (Failure is { } status)
                return Task.FromResult(new DataverseUserResponse { StatusCode = status, IsSuccess = false, ErrorCode = "the caller's own code" });
            var asked = relativePath.Split("$filter=")[1].Split(" or ").Select(c => Guid.Parse(c.Split(" eq ")[1])).ToList();
            asked.Count.Should().BeLessThanOrEqualTo(IpUnfinishedList.RightsPerCallerRead);
            return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
            {
                value = asked.Where(Readable.ContainsKey).Select(id => new { sprk_iprightid = id, sprk_name = Readable[id] }),
            })));
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
