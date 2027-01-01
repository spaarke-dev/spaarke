using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>An in-memory candidate store with the contract the adapter must keep: an atomic key claim and a conditional, versioned replace.</summary>
internal sealed class InMemoryCandidateStore : ICandidateStore
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, DocketCandidate> _rows = new();
    private readonly Dictionary<string, Guid> _claims = new(StringComparer.Ordinal);

    /// <summary>Runs after a read by key answered "none" and before the create: lets a test make another channel win the race.</summary>
    public Action<InMemoryCandidateStore>? BeforeCreate { get; set; }

    /// <summary>Runs before each replace: lets a test change the stored row under the caller (a stale version).</summary>
    public Action<InMemoryCandidateStore>? BeforeReplace { get; set; }

    public int Creates { get; private set; }

    public int Replaces { get; private set; }

    /// <summary>Runs once, after the next read by id has its row: lets a test change the row after a route's check.</summary>
    public Action<InMemoryCandidateStore>? AfterNextFind { get; set; }

    /// <summary>The rows handed out by queries, all pages together.</summary>
    public int RowsReturned { get; private set; }

    public IReadOnlyList<DocketCandidate> All
    {
        get
        {
            lock (_lock)
            {
                return _rows.Values.ToList();
            }
        }
    }

    public Task<DocketCandidate?> FindAsync(Guid id, CancellationToken ct)
    {
        DocketCandidate? found;
        lock (_lock)
        {
            found = _rows.GetValueOrDefault(id);
        }

        var then = AfterNextFind;
        AfterNextFind = null;
        then?.Invoke(this);
        return Task.FromResult(found);
    }

    public Task<DocketCandidate?> FindByKeyAsync(CandidateKey key, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(_rows.Values.FirstOrDefault(c => c.Key == key || c.Original?.Key == key));
        }
    }

    public Task<CandidateStoreResult> CreateAsync(DocketCandidate candidate, CancellationToken ct)
    {
        BeforeCreate?.Invoke(this);
        lock (_lock)
        {
            var claim = candidate.Key.ToClaimKey();
            if (_claims.TryGetValue(claim, out var holder))
                return Task.FromResult(new CandidateStoreResult(CandidateStoreOutcome.KeyHeld, _rows[holder]));

            var stored = candidate with { Version = 1 };
            _rows[stored.Id] = stored;
            _claims[claim] = stored.Id;
            Creates++;
            return Task.FromResult(new CandidateStoreResult(CandidateStoreOutcome.Created, stored));
        }
    }

    public Task<CandidateStoreResult> ReplaceAsync(DocketCandidate candidate, int expectedVersion, CancellationToken ct)
    {
        BeforeReplace?.Invoke(this);
        lock (_lock)
        {
            if (!_rows.TryGetValue(candidate.Id, out var current))
                return Task.FromResult(new CandidateStoreResult(CandidateStoreOutcome.NotFound, null));
            if (current.Version != expectedVersion)
                return Task.FromResult(new CandidateStoreResult(CandidateStoreOutcome.Conflict, current));

            var stored = candidate with { Version = current.Version + 1 };
            _rows[stored.Id] = stored;
            Replaces++;
            return Task.FromResult(new CandidateStoreResult(CandidateStoreOutcome.Replaced, stored));
        }
    }

    /// <summary>The office each right is filed at: what a real store resolves from the right for the office filter.</summary>
    public Dictionary<Guid, string> OfficeByRight { get; } = new();

    /// <summary>What the store says about rows it could not answer with.</summary>
    public bool LeftOut { get; set; }

    /// <summary>Every query asked, in order.</summary>
    public List<CandidateQuery> Queries { get; } = [];

    /// <summary>Oldest first (earliest source, then id), starting after the query's position.</summary>
    public Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct)
    {
        lock (_lock)
        {
            Queries.Add(query);
            var matching = _rows.Values
                .Where(c => query.Scope == CandidateQueryScope.Corrected ? c.State == CandidateState.Corrected
                    : query.Scope == CandidateQueryScope.Finishing ? c.IsFinishing
                    : c.State == CandidateState.Pending || (c.State != CandidateState.Dismissed && c.ActionEventId is null))
                .Where(c => query.OwnerId is not { } owner || c.OwnerId == owner)
                .Where(c => query.Band is not { } band || c.ShownBand == band)
                .Where(c => query.OfficeCode is not { } office || OfficeByRight.GetValueOrDefault(c.RightId) == office)
                .Where(c => query.ReceivedOnOrBefore is not { } day || CandidatePosition.Of(c).ReceivedOn <= day)
                .Where(c => query.After is not { } after || Follows(CandidatePosition.Of(c), after))
                .OrderBy(c => CandidatePosition.Of(c).ReceivedOn)
                .ThenBy(c => c.Id)
                .ToList();
            var items = matching.Take(query.PageSize).ToList();
            RowsReturned += items.Count;
            return Task.FromResult(new CandidatePage(items, matching.Count > items.Count, LeftOut));
        }
    }

    /// <summary>What the register knows; the stopped confirmations come from the rows, as in the real store.</summary>
    public List<CandidateCase> RegisterCases { get; } = [];

    /// <summary>Whether the store says that it left cases out.</summary>
    public bool CasesLeftOut { get; set; }

    public Task<CandidateCases> CasesAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            var stopped = _rows.Values.Where(c => c is { IsFinishing: true, StopReason: not null })
                .Select(c => new CandidateCase(c.Id, CandidateCaseKind.ConfirmationStopped, c.StopReason, c.RightId));
            return Task.FromResult(new CandidateCases([.. RegisterCases, .. stopped], CasesLeftOut));
        }
    }

    private static bool Follows(CandidatePosition row, CandidatePosition after) =>
        row.ReceivedOn > after.ReceivedOn || (row.ReceivedOn == after.ReceivedOn && row.Id.CompareTo(after.Id) > 0);

    /// <summary>Seeds a row without the claim path (as another writer would have).</summary>
    public void Put(DocketCandidate candidate)
    {
        lock (_lock)
        {
            _rows[candidate.Id] = candidate;
            _claims[candidate.Key.ToClaimKey()] = candidate.Id;
        }
    }

    /// <summary>Changes the stored row (bumping its version), as a concurrent disposition would.</summary>
    public void Mutate(Guid id, Func<DocketCandidate, DocketCandidate> change)
    {
        lock (_lock)
        {
            var current = _rows[id];
            _rows[id] = change(current) with { Version = current.Version + 1 };
        }
    }
}

/// <summary>Who can read which right: every right is readable except the walled ones, and only the listed users read for reassignment.</summary>
internal sealed class FakeCandidateAccess : ICandidateAccess
{
    public HashSet<Guid> Walled { get; } = new();

    public HashSet<Guid> ReadableUsers { get; } = new();

    public bool Faults { get; set; }

    /// <summary>The rights whose caller check throws.</summary>
    public HashSet<Guid> FaultedRights { get; } = new();

    public List<(Guid RightId, ClaimsPrincipal Caller)> CallerChecks { get; } = new();

    /// <summary>How many rights each question about many rights named.</summary>
    public List<int> ManyAsked { get; } = new();

    /// <summary>The rights the caller may not create an event under.</summary>
    public HashSet<Guid> NotRecordable { get; } = new();

    /// <summary>The rights the recording check was asked about.</summary>
    public List<Guid> RecordChecks { get; } = new();

    /// <summary>The Actions already there that the caller can read, oldest first.</summary>
    public Dictionary<CandidateKey, Guid[]> Actions { get; } = new();

    /// <summary>How often the Actions already there were looked for.</summary>
    public int ActionLooks { get; private set; }

    /// <summary>Whether the look for an Action that is already there throws.</summary>
    public bool ActionReadFaults { get; set; }

    public Task<bool> CanCallerReadAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct)
    {
        CallerChecks.Add((rightId, caller));
        if (Faults || FaultedRights.Contains(rightId))
            throw new CandidateUnavailableException("faulted");
        return Task.FromResult(!Walled.Contains(rightId));
    }

    public Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadManyAsync(IReadOnlyCollection<Guid> rightIds, ClaimsPrincipal caller, CancellationToken ct)
    {
        ManyAsked.Add(rightIds.Count);
        CallerChecks.AddRange(rightIds.Select(id => (id, caller)));
        if (Faults)
            throw new CandidateUnavailableException("faulted");
        return Task.FromResult<IReadOnlyDictionary<Guid, bool?>>(rightIds.ToDictionary(id => id, id => FaultedRights.Contains(id) ? null : (bool?)!Walled.Contains(id)));
    }

    /// <summary>The Tasks the caller cannot read.</summary>
    public HashSet<Guid> WalledTasks { get; } = new();

    /// <summary>The Tasks whose read check is not answered.</summary>
    public HashSet<Guid> UnansweredTasks { get; } = new();

    /// <summary>The Tasks asked about.</summary>
    public List<Guid> TaskChecks { get; } = new();

    public Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadTasksAsync(IReadOnlyCollection<Guid> taskIds, ClaimsPrincipal caller, CancellationToken ct)
    {
        TaskChecks.AddRange(taskIds);
        return Task.FromResult<IReadOnlyDictionary<Guid, bool?>>(taskIds.ToDictionary(id => id, id => UnansweredTasks.Contains(id) ? null : (bool?)!WalledTasks.Contains(id)));
    }

    public Task<bool> CanCallerRecordAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct)
    {
        RecordChecks.Add(rightId);
        return Task.FromResult(!NotRecordable.Contains(rightId));
    }

    public Task<IReadOnlyList<Guid>> FindReadableActionsAsync(CandidateKey key, ClaimsPrincipal caller, CancellationToken ct)
    {
        ActionLooks++;
        return ActionReadFaults
            ? throw new CandidateUnavailableException("faulted")
            : Task.FromResult<IReadOnlyList<Guid>>(Actions.GetValueOrDefault(key) ?? []);
    }

    /// <summary>Whether the check of a named user throws.</summary>
    public bool UserCheckFaults { get; set; }

    /// <summary>The named users asked about.</summary>
    public List<Guid> UserChecks { get; } = new();

    public Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct)
    {
        UserChecks.Add(userId);
        return UserCheckFaults
            ? throw new CandidateUnavailableException("faulted")
            : Task.FromResult(!Walled.Contains(rightId) && ReadableUsers.Contains(userId));
    }
}

/// <summary>A recorder with the claim the adapter must keep: the candidate id holds one Action, a second call finds it.</summary>
internal sealed class FakeActionRecorder : ICandidateActionRecorder
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, Guid> _claims = new();

    /// <summary>How many calls reached the recorder.</summary>
    public int Calls { get; private set; }

    /// <summary>The candidates whose Action was actually recorded (one entry per claim), as recorded.</summary>
    public List<DocketCandidate> Recorded { get; } = new();

    /// <summary>When set, every call answers this instead of recording.</summary>
    public CandidateRecordResult? Force { get; set; }

    /// <summary>What the look at the right answers; null: it takes an Action.</summary>
    public string? RightRefusal { get; set; }

    public Task<string?> RightRefusalAsync(DocketCandidate candidate, CancellationToken ct) => Task.FromResult(RightRefusal);

    /// <summary>What the look at the Action and its owner answers; null: Tasks can be left out.</summary>
    public string? ChoiceRefusal { get; set; }

    /// <summary>The candidates that look was asked about.</summary>
    public List<DocketCandidate> ChoiceLooks { get; } = new();

    public Task<string?> ChoiceRefusalAsync(DocketCandidate next, Guid person, CancellationToken ct)
    {
        ChoiceLooks.Add(next);
        return Task.FromResult(ChoiceRefusal);
    }

    public async Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        await Task.Yield(); // let a concurrent confirm interleave
        lock (_lock)
        {
            Calls++;
            if (Force is { } forced)
                return forced;
            if (_claims.TryGetValue(candidate.Id, out var held))
                return new CandidateRecordResult(CandidateRecordState.AlreadyRecorded, held);

            var action = Guid.NewGuid();
            _claims[candidate.Id] = action;
            Recorded.Add(candidate);
            return new CandidateRecordResult(CandidateRecordState.Recorded, action);
        }
    }
}

/// <summary>The check of the Tasks to leave out as every environment has it: off, and without a service behind it.</summary>
internal static class ClosedDoor
{
    internal static TaskChoiceDoor New() =>
        new(new ServiceCollection().BuildServiceProvider(),
            NullLogger<TaskChoiceDoor>.Instance);
}

/// <summary>Builders for signals and candidates.</summary>
internal static class Cand
{
    internal static readonly Guid Right = Guid.Parse("50000000-0000-4000-8000-000000000001");
    internal static readonly Guid OtherRight = Guid.Parse("50000000-0000-4000-8000-000000000002");
    internal static readonly Guid Person = Guid.Parse("50000000-0000-4000-8000-0000000000a1");
    internal static readonly Guid Reviewer = Guid.Parse("50000000-0000-4000-8000-0000000000a2");
    internal const string Code = "US.PAT.OA.NONFINAL.MAILED";
    internal static readonly DateOnly OfficeDate = new(2026, 12, 1);

    internal static ClaimsPrincipal User(string name = "user-a") => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "test"));

    internal static CandidateSignal Signal(
        CandidateChannel channel = CandidateChannel.OfficeFeed,
        string signalRef = "feed-1",
        ResolutionMethod method = ResolutionMethod.Code,
        SignalMapTrust? trust = SignalMapTrust.Green,
        Guid? right = null,
        string code = Code,
        DateOnly? officeDate = null,
        double? confidence = null,
        double? threshold = null,
        RightMatch match = RightMatch.Exact,
        IReadOnlyList<ExtractedFact>? facts = null,
        IReadOnlyList<string>? failedChecks = null,
        ProposedPlan? plan = null) => new()
        {
            Source = new CandidateSource(channel, signalRef, new DateOnly(2026, 12, 2)),
            RightId = right ?? Right,
            RightMatch = match,
            Resolution = new CandidateResolution(code, method, confidence),
            OfficeDate = officeDate ?? OfficeDate,
            Trust = trust,
            AiHighThreshold = threshold,
            Facts = facts ?? [],
            FailedChecks = failedChecks ?? [],
            Plan = plan,
        };

    internal static DocketCandidate Candidate(CandidateSignal? signal = null, Guid? id = null)
    {
        signal ??= Signal();
        return CandidateDeduper.NewCandidate(id ?? Guid.NewGuid(), signal, CandidateGate.Decide(signal)) with { Version = 1 };
    }

    internal static ExtractedFact Fact(string name, string value, int start = 0) =>
        new(name, value, new GroundingSpan("doc-1", start, value.Length));
}
