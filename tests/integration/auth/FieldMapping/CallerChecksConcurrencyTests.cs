using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 049 (NFR-02 Part A; UAC-r2's conditions, 2026-11-05): the caller checks of the
/// app-only write path (<see cref="CallerWriteAuthorization.CheckCallerMayCreateAsync"/>) ask the table's privileges, the
/// field-secured columns and AppendTo on every record named TOGETHER, at most
/// <see cref="CallerWriteAuthorization.MaxRecordsAskedAtOnce"/> records at once, and still answer exactly as when they were
/// asked one by one: the first refusal, failure or fault in that order answers — never the first to finish — and every
/// check has returned before anything is answered.
/// </summary>
/// <remarks>
/// The caller's Dataverse is a scripted <see cref="IDataverseUserClient"/> (the documented mock boundary) whose answers can
/// be held, so a check that is FIRST in order can be made to finish LAST; nothing here is timed (#4699). Part C's
/// <see cref="CallerMetadataReadMemo"/> is pinned at the end: table metadata is read once per create, access never.
/// </remarks>
public partial class CallerChecksConcurrencyTests
{
    private const string Table = "sprk_event";
    private static readonly Guid Me = Guid.Parse("49000000-0000-4000-8000-0000000000aa");
    private static readonly Guid PairType = Guid.Parse("49000000-0000-4000-8000-0000000000b1");
    private static readonly Guid PairRecord = Guid.Parse("49000000-0000-4000-8000-0000000000b2");

    private readonly ScriptedCaller _caller = new();

    // ── AC2: concurrency, and its bound ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AppendTo_OnFourRecords_IsAskedConcurrently_InOneDelay_NotFour()
    {
        var lookups = Contacts(4, appendable: true);

        var (outcome, waves) = await InWavesAsync(
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None), 4);

        outcome.Succeeded.Should().BeTrue();
        _caller.MaxInFlight.Should().Be(4, "the four records are asked at once");
        waves.Should().ContainSingle("one wave, not four (sequentially each record waited for the one before)")
            .Which.Should().HaveCount(4).And.OnlyContain(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AppendTo_OnEightRecords_AsksAtMostFourAtOnce()
    {
        var lookups = Contacts(8, appendable: true);

        var (outcome, waves) = await InWavesAsync(
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None), 4, 4);

        outcome.Succeeded.Should().BeTrue();
        CallerWriteAuthorization.MaxRecordsAskedAtOnce.Should().Be(4);
        _caller.MaxInFlight.Should().Be(4, "UAC-r2: a create naming many records does not flood Dataverse");
        waves.Select(w => w.Count).Should().Equal(new[] { 4, 4 }, "eight records at four at a time are two waves");
        _caller.Asked.Count(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)).Should().Be(8);
    }

    [Fact]
    public async Task TheWholeCheck_TakesItsLongestChain_NotTheSumOfItsReads()
    {
        // Sequentially: metadata, privileges, columns and three records = six reads (6 x 300 ms). Together: the longest
        // chain, metadata then privileges (2 x 300 ms).
        // Measured in waves of reads, not on the wall clock (#2067: a loaded runner took 1.24 s for the 0.6 s chain).
        var item = Item(Contacts(3, appendable: true));

        var (outcome, waves) = await InWavesAsync(
            () => CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None), 5, 1);

        outcome.Succeeded.Should().BeTrue();
        waves.Should().HaveCount(2, "the longest chain is two reads deep, not the six reads one after another");
        waves[0].Should().HaveCount(5, "the metadata, the columns and the three records are asked at once");
        waves[0].Count(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)).Should().Be(3);
        waves[1].Should().ContainSingle(p => p.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal),
            "only the privileges wait, on the metadata that names them");
    }

    // ── AC1 / NFR-07: the same refusal answers as before, whichever check finishes first ───────────────────────────

    [Fact]
    public async Task TwoRecordsRefused_TheFirstInOrderAnswers_EvenWhenItFinishesLast()
    {
        var lookups = Contacts(2, appendable: false);

        var outcome = await AnsweringLastAsync(About(lookups[0]), others: 2,
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None));

        ShouldBeTheUniformNotFound(outcome, lookups[0].Column);
    }

    [Fact]
    public async Task ARecordRefused_BeforeARecordWhoseCheckFaults_TheRefusalAnswers()
    {
        var lookups = Contacts(2, appendable: false);
        _caller.ThrowOn = path => path.Contains(lookups[1].RecordId.ToString("D"), StringComparison.Ordinal)
            ? new InvalidOperationException("the second record's check faulted")
            : null;

        var outcome = await AnsweringLastAsync(About(lookups[0]), others: 1,
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None));

        ShouldBeTheUniformNotFound(outcome, lookups[0].Column);
    }

    [Fact]
    public async Task ARecordWhoseCheckFaults_BeforeARecordRefused_TheFaultPropagates_FailClosed()
    {
        var lookups = Contacts(2, appendable: false);
        _caller.ThrowOn = path => path.Contains(lookups[0].RecordId.ToString("D"), StringComparison.Ordinal)
            ? new InvalidOperationException("the first record's check faulted")
            : null;

        var act = () => AnsweringLastAsync(About(lookups[0]), others: 2,
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("the first record's check faulted");
    }

    [Fact]
    public async Task AnUnknownRecord_AndADeniedOne_GetTheSameAnswer()
    {
        var denied = Contacts(1, appendable: false);
        var unknown = Contacts(1, appendable: false, exists: false);

        var deniedOutcome = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, denied, CancellationToken.None);
        var unknownOutcome = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, unknown, CancellationToken.None);

        unknownOutcome.Should().BeEquivalentTo(deniedOutcome);
        ShouldBeTheUniformNotFound(unknownOutcome, unknown[0].Column);
    }

    [Fact]
    public async Task EveryCheckHasReturned_BeforeTheAnswer_EvenWhenTheFirstRefusesAtOnce()
    {
        var lookups = new[] { Contacts(1, appendable: false)[0], Contacts(1, appendable: true)[0] };

        // Also checks that nothing was answered while the second check was held.
        var outcome = await AnsweringLastAsync(About(lookups[1]), others: 2,
            () => CallerWriteAuthorization.CheckCallerMayAppendToAsync(_caller, Me, lookups, CancellationToken.None));

        ShouldBeTheUniformNotFound(outcome, lookups[0].Column);
        _caller.InFlight.Should().Be(0, "UAC-r2: nothing answers (and so nothing is written) before every check has returned");
    }

    [Fact]
    public async Task NoCreatePrivilege_WithASecuredColumnAndARefusedRecord_TheCreatePrivilegeAnswers()
    {
        _caller.Held.Remove($"prvCreate{Table}");
        _caller.Secured.Add("sprk_description");
        var item = Item(Contacts(1, appendable: false), "sprk_description");

        // The privilege chain is two reads: its second one is answered last.
        var outcome = await AnsweringLastAsync(
            path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal), others: 4,
            () => CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None));

        outcome.Denied.Should().Be($"You do not have permission to create records in '{Table}' (prvCreate{Table}).");
        outcome.RefusedColumn.Should().BeNull();
    }

    [Fact]
    public async Task TheTableMetadataUnreadable_WithARefusedRecord_TheFailureAnswers()
    {
        _caller.MetadataFailure = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "unavailable");
        var item = Item(Contacts(1, appendable: false));

        var outcome = await AnsweringLastAsync(AboutTheTable, others: 2,
            () => CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None));

        outcome.ClientFailure.Should().BeSameAs(_caller.MetadataFailure);
        outcome.Denied.Should().BeNull();
    }

    [Fact]
    public async Task ASecuredColumn_WithARefusedRecord_TheSecuredColumnAnswers()
    {
        _caller.Secured.Add("sprk_description");
        var item = Item(Contacts(1, appendable: false), "sprk_description");

        var outcome = await AnsweringLastAsync(AboutTheTable, others: 2,
            () => CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None));

        outcome.Denied.Should().Be("Column 'sprk_description' is field-secured and cannot be set on a record the application creates for you.");
    }

    [Fact]
    public async Task APairTypeTheCallerCannotRead_WithARefusedRecord_ThePairAnswers()
    {
        var contact = Contacts(1, appendable: false)[0];
        var typeLookup = new DataverseWriteItemMapper.MappedLookup(
            SecureRootInheritance.PairTypeColumn, "sprk_recordtype_ref", "sprk_recordtype_refs", PairType);
        var item = new DataverseWriteItemMapper.MappedItem(
            JsonSerializer.Serialize(new Dictionary<string, object> { [SecureRootInheritance.PairIdColumn] = PairRecord.ToString("D") }),
            [SecureRootInheritance.PairIdColumn, SecureRootInheritance.PairTypeColumn, contact.Column])
        {
            Lookups = [typeLookup, contact],
        };

        var outcome = await CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None);

        outcome.Denied.Should().Be("You do not have permission to file this record under the record type it names.");
        outcome.RefusedColumn.Should().Be(SecureRootInheritance.PairIdColumn);
    }

    [Fact]
    public async Task APairIdThatIsNotARecordId_WithARefusedRecord_TheInvalidPairAnswers()
    {
        var contact = Contacts(1, appendable: false)[0];
        var item = new DataverseWriteItemMapper.MappedItem(
            JsonSerializer.Serialize(new Dictionary<string, object> { [SecureRootInheritance.PairIdColumn] = 5 }),
            [SecureRootInheritance.PairIdColumn, contact.Column])
        {
            Lookups = [contact],
        };

        var outcome = await CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, item, null, CancellationToken.None);

        outcome.Invalid.Should().Be($"'{SecureRootInheritance.PairIdColumn}' must hold the id of the record this row is filed under.");
        outcome.Denied.Should().BeNull();
    }

    [Fact]
    public async Task ARecordWhoseCheckFaults_WithNoCreatePrivilege_TheRefusalAnswers_NotTheFault()
    {
        _caller.Held.Remove($"prvCreate{Table}");
        var lookups = Contacts(1, appendable: true);
        _caller.ThrowOn = path => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
            ? new InvalidOperationException("a record check faulted")
            : null;

        var outcome = await AnsweringLastAsync(AboutTheTable, others: 1,
            () => CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, Table, Item(lookups), null, CancellationToken.None));

        outcome.Denied.Should().StartWith($"You do not have permission to create records in '{Table}'");
    }

    [Fact]
    public async Task TheTableMetadataReadFaults_WithARefusedRecord_TheFaultPropagates_FailClosed()
    {
        _caller.ThrowOn = path => path.Contains("$select=LogicalName,Privileges", StringComparison.Ordinal)
            ? new InvalidOperationException("the metadata read faulted")
            : null;

        var act = () => CallerWriteAuthorization.CheckCallerMayCreateAsync(
            _caller, Me, Table, Item(Contacts(1, appendable: false)), null, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("the metadata read faulted");
    }

    // ── Part C: one create reads a table's metadata once, and still asks every access question ────────────────────

    [Fact]
    public async Task TheMemo_AnswersARepeatedMetadataRead_FromTheFirstAnswer()
    {
        var memo = new CallerMetadataReadMemo(_caller);
        const string path = "EntityDefinitions(LogicalName='sprk_event')?$select=LogicalName,Privileges";

        var first = await memo.GetAsync(path, CancellationToken.None);
        var second = await memo.GetAsync(path, CancellationToken.None);

        _caller.Asked.Count(p => p == path).Should().Be(1);
        second.IsSuccess.Should().BeTrue();
        second.Body!.Value.GetRawText().Should().Be(first.Body!.Value.GetRawText());
    }

    [Fact]
    public async Task TheMemo_NeverKeepsAnAccessAnswer_OrAFailure()
    {
        var memo = new CallerMetadataReadMemo(_caller);
        var record = Contacts(1, appendable: true)[0];
        _caller.MetadataFailure = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "unavailable");

        for (var i = 0; i < 2; i++)
        {
            await CallerWriteAuthorization.RightsOnAsync(memo, Me, record.RelatedEntitySet, record.RecordId, CancellationToken.None);
            await memo.GetAsync("EntityDefinitions(LogicalName='sprk_event')?$select=LogicalName,Privileges", CancellationToken.None);
        }

        _caller.Asked.Count(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)).Should().Be(2, "ADR-009: no access answer is kept");
        _caller.Asked.Count(p => p.Contains("$select=LogicalName,Privileges", StringComparison.Ordinal)).Should().Be(2, "a failure is asked again");
    }

    [Fact]
    public async Task TheMemo_ForgetsEverything_OnAWrite()
    {
        var memo = new CallerMetadataReadMemo(_caller);
        const string path = "EntityDefinitions(LogicalName='sprk_event')?$select=LogicalName,Privileges";

        await memo.GetAsync(path, CancellationToken.None);
        await memo.PatchAsync("sprk_events(00000000-0000-0000-0000-000000000001)", "{}", CancellationToken.None);
        await memo.GetAsync(path, CancellationToken.None);

        _caller.Asked.Count(p => p == path).Should().Be(2);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs <paramref name="check"/> with every read held until released, one wave at a time: wave N is the reads asked once
    /// every read of wave N-1 had answered, so the number of waves is the depth of the check's longest chain of reads, and a
    /// wave's size is how many reads were asked at once. It waits for each wave to hold <paramref name="waveSizes"/> reads (a
    /// read never leaves a wave before it is released, so the count only grows), never on a clock, so the machine's load cannot
    /// change the answer (#2067). A read beyond the waves named is never released and the check does not answer.
    /// </summary>
    private async Task<(T Result, IReadOnlyList<IReadOnlyList<string>> Waves)> InWavesAsync<T>(
        Func<Task<T>> check, params int[] waveSizes)
    {
        _caller.HoldReads = true;
        var answer = check();
        var waves = new List<IReadOnlyList<string>>();
        foreach (var size in waveSizes)
        {
            await Until(() => _caller.WaitingInWave >= size || answer.IsCompleted, $"wave {waves.Count + 1} to hold {size} read(s)");
            waves.Add(_caller.ReleaseWave());
        }

        await Until(() => answer.IsCompleted, "the check to answer after the last wave");
        _caller.WaitingInWave.Should().Be(0, "no read was asked after the last wave named");
        return (await answer, waves);
    }

    /// <summary>
    /// Runs <paramref name="check"/> with the reads <paramref name="last"/> names held until <paramref name="others"/> other
    /// reads have ended, so what they decide is known last. Nothing may be answered before that.
    /// </summary>
    private async Task<T> AnsweringLastAsync<T>(Func<string, bool> last, int others, Func<Task<T>> check)
    {
        _caller.AnsweredLast = last;
        var answer = check();
        await Until(() => _caller.Ended >= others, $"{others} other read(s) to end");
        await Task.Delay(100); // time for a too early answer to complete; too short a time can only miss one, never fail
        answer.IsCompleted.Should().BeFalse("nothing is answered while a check is still running");
        _caller.AnswerTheLast();
        return await answer;
    }

    private static Func<string, bool> About(DataverseWriteItemMapper.MappedLookup lookup) =>
        path => path.Contains(lookup.RecordId.ToString("D"), StringComparison.Ordinal);

    /// <summary>The definition reads of the table being created (its privileges' names, its columns).</summary>
    private static bool AboutTheTable(string path) =>
        path.StartsWith($"EntityDefinitions(LogicalName='{Table}')", StringComparison.Ordinal);

    /// <summary>Waits for <paramref name="condition"/>; the limit only stops a test that would otherwise hang.</summary>
    private static async Task Until(Func<bool> condition, string what)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            limit.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5), $"waiting for {what}");
            await Task.Delay(5);
        }
    }

    private DataverseWriteItemMapper.MappedLookup[] Contacts(int count, bool appendable, bool exists = true)
    {
        var lookups = new DataverseWriteItemMapper.MappedLookup[count];
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            if (exists)
                _caller.Existing.Add(id);
            if (appendable)
                _caller.Appendable.Add(id);
            lookups[i] = new DataverseWriteItemMapper.MappedLookup($"sprk_contact{i + 1}", "contact", "contacts", id);
        }

        return lookups;
    }

    private static DataverseWriteItemMapper.MappedItem Item(
        IReadOnlyList<DataverseWriteItemMapper.MappedLookup> lookups, params string[] columns) =>
        new("{}", [.. columns, .. lookups.Select(l => l.Column)]) { Lookups = [.. lookups] };

    private static void ShouldBeTheUniformNotFound(OwnedChildWrite.Outcome outcome, string column)
    {
        outcome.Denied.Should().Be("You do not have permission to file this record under the contact it names.");
        outcome.ParentUnavailable.Should().BeTrue();
        outcome.RefusedColumn.Should().Be(column);
    }

    /// <summary>
    /// The caller's Dataverse, scripted and thread-safe: table metadata and held privileges for <see cref="Table"/>,
    /// field-secured columns, contacts that exist and that the caller may append to. Reads can be held (in waves, or
    /// some of them until the others have ended) and made to throw; the most reads in flight at once is recorded.
    /// </summary>
    private sealed partial class ScriptedCaller : IDataverseUserClient
    {
        private int _inFlight;
        private int _maxInFlight;

        /// <summary>The table being created (<see cref="Table"/> unless a test says): its metadata and attributes are answered.</summary>
        public string TableName { get; set; } = Table;

        /// <summary>The tables a lookup may name, whose metadata is answered (user-owned, with an AppendTo privilege).</summary>
        public HashSet<string> RelatedTables { get; } = new(StringComparer.Ordinal) { "contact" };

        public HashSet<string> Held { get; } = new(StringComparer.OrdinalIgnoreCase) { $"prvCreate{Table}", $"prvAppend{Table}" };

        public HashSet<string> Secured { get; } = new(StringComparer.Ordinal);

        public ConcurrentBag<Guid> Existing { get; } = [];

        public ConcurrentBag<Guid> Appendable { get; } = [];

        private readonly TaskCompletionSource _answerTheLast = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _ended;

        /// <summary>The reads held until <see cref="AnswerTheLast"/> (see <see cref="AnsweringLastAsync{T}"/>).</summary>
        public Func<string, bool>? AnsweredLast { get; set; }

        /// <summary>How many reads have been answered or have thrown.</summary>
        public int Ended => Volatile.Read(ref _ended);

        public void AnswerTheLast() => _answerTheLast.SetResult();

        private readonly object _waveLock = new();
        private readonly List<string> _held = [];
        private TaskCompletionSource _wave = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Every read waits until the test releases the wave it arrived in (see <see cref="InWavesAsync{T}"/>).</summary>
        public bool HoldReads { get; set; }

        /// <summary>The reads waiting in the current wave.</summary>
        public int WaitingInWave
        {
            get
            {
                lock (_waveLock)
                    return _held.Count;
            }
        }

        /// <summary>Lets every read of the current wave go on, and returns their paths; later reads wait in a new wave.</summary>
        public IReadOnlyList<string> ReleaseWave()
        {
            TaskCompletionSource wave;
            List<string> released;
            lock (_waveLock)
            {
                wave = _wave;
                released = [.. _held];
                _held.Clear();
                _wave = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            wave.SetResult();
            return released;
        }

        public DataverseUserResponse? MetadataFailure { get; set; }

        public Func<string, Exception?>? ThrowOn { get; set; }

        public ConcurrentQueue<string> Asked { get; } = new();

        public int InFlight => Volatile.Read(ref _inFlight);

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
        private static partial Regex RecordId();

        [GeneratedRegex(@"LogicalName eq '(?<c>[a-z0-9_]+)'")]
        private static partial Regex AttributeNamed();

        public async Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(relativePath);
            Asked.Enqueue(path);
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
            {
            }

            try
            {
                var record = RecordOf(path);
                if (HoldReads)
                {
                    TaskCompletionSource wave;
                    lock (_waveLock)
                    {
                        wave = _wave;
                        _held.Add(path);
                    }

                    await wave.Task.WaitAsync(cancellationToken);
                }

                if (AnsweredLast?.Invoke(path) == true)
                    await _answerTheLast.Task.WaitAsync(cancellationToken);
                if (ThrowOn?.Invoke(path) is { } fault)
                    throw fault;
                return Answer(path, record);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
                Interlocked.Increment(ref _ended);
            }
        }

        /// <summary>The record a read is about (the first id after the caller's own), or <see cref="Guid.Empty"/>.</summary>
        private static Guid RecordOf(string path) =>
            RecordId().Matches(path).Select(m => Guid.Parse(m.Value)).FirstOrDefault(id => id != Me);

        private DataverseUserResponse Answer(string path, Guid record)
        {
            if (path.StartsWith($"EntityDefinitions(LogicalName='{TableName}')?$select=LogicalName,Privileges", StringComparison.Ordinal))
            {
                return MetadataFailure ?? Ok(new
                {
                    LogicalName = TableName,
                    Privileges = new[]
                    {
                        new { PrivilegeType = "Create", Name = $"prvCreate{TableName}" },
                        new { PrivilegeType = "Append", Name = $"prvAppend{TableName}" },
                    },
                });
            }

            if (path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal))
                return Ok(new { RolePrivileges = Held.Select(name => new { PrivilegeName = name, Depth = "Global" }).ToArray() });

            if (path.StartsWith($"EntityDefinitions(LogicalName='{TableName}')/Attributes", StringComparison.Ordinal))
            {
                return Ok(new
                {
                    value = AttributeNamed().Matches(path)
                        .Select(m => new { LogicalName = m.Groups["c"].Value, IsSecured = Secured.Contains(m.Groups["c"].Value) })
                        .ToArray(),
                });
            }

            if (path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
            {
                return !Existing.Contains(record)
                    ? DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not found")
                    : Ok(new { AccessRights = Appendable.Contains(record) ? "ReadAccess, AppendToAccess" : "ReadAccess" });
            }

            if (RelatedTables.FirstOrDefault(t => path.StartsWith($"EntityDefinitions(LogicalName='{t}')", StringComparison.Ordinal)) is { } related)
            {
                return Ok(new
                {
                    LogicalName = related,
                    OwnershipType = "UserOwned",
                    PrimaryIdAttribute = $"{related}id",
                    Privileges = new[] { new { PrivilegeType = "AppendTo", Name = $"prvAppendTo{related}" } },
                });
            }

            // Anything else (a record type's catalog row, among others) is not the caller's to read.
            return DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not found");
        }

        private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the checks never write");

        public Task<DataverseUserResponse> PostAsync(
            string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the checks never write");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, body: null));

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the checks never write");
    }
}
