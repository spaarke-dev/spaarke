using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Xunit;
using FakeDataverse = Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk.BulkRecordWriterTests.FakeDataverse;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

/// <summary>
/// The Don't Monitor stamp of <see cref="BulkRecordWriter"/> (data-onboarding task 044): a row its batch creates on one of four tables is
/// created with the stamp when the batch's trigger policy says so; no update, no existing record and no other table takes it; no caller
/// supplies it; and the count holds confirmed rows only, for the whole request.
/// </summary>
/// <remarks>The Dataverse side is <see cref="FakeDataverse"/>: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class BulkRecordWriterDontMonitorTests
{
    private const string Flag = "sprk_dontmonitor";
    private const string Matter = "sprk_matter";
    private const string Kind = "sprk_kind";
    private const int FieldSecurityOnCreate = unchecked((int)0x8004F502);

    private static readonly Guid BatchId = Guid.Parse("0b000000-0000-0000-0000-000000000014"); // the batch of FakeDataverse
    private static readonly DateTimeOffset AsOf = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    public static TheoryData<string> StampTables => new(LandingColumns.MonitoringStampTables);

    // ── What is stamped, and by which message ─────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(StampTables))]
    public async Task ARowThePolicyStamps_IsCreatedWithTheStamp_AndNoOther(string table)
    {
        var (fake, registry) = (Dataverse(table), new Admitting());

        var result = await WriteAsync(fake, Request(table, Policy(table), Closed("C-1"), Open("O-1"), Closed("C-2")), registry);

        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created);
        fake.StoredValue("C-1", Flag).Should().Be(true);
        fake.StoredValue("C-2", Flag).Should().Be(true);
        fake.Calls.SelectMany(c => c.Targets).Single(t => (string)t[LandingColumns.SourceId] == "O-1").Attributes.Should().NotContainKey(Flag);
        result.Rows.Where(r => r.IsDontMonitorStamped).Select(r => r.SourceId).Should().Equal("C-1", "C-2");
        result.DontMonitorStampedCount.Should().Be(2);
        registry.Rows.Should().HaveCount(3).And.OnlyContain(r => !r.Row.Attributes.ContainsKey(Flag));
    }

    [Fact]
    public async Task WithoutAPolicy_OrWithoutARuleForTheTable_NothingIsStamped()
    {
        foreach (var policy in new[] { null, Policy("sprk_event") })
        {
            var fake = Dataverse();

            var result = await WriteAsync(fake, Request(Matter, policy, Closed("C-1")));

            result.CreatedCount.Should().Be(1);
            result.DontMonitorStampedCount.Should().Be(0);
            Sent(fake).Should().OnlyContain(t => !t.Attributes.ContainsKey(Flag));
        }
    }

    /// <summary>Every send of a stamped row is a create, which Dataverse refuses when the record exists: in bulk, and row by row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStampedRow_IsSentOnlyByACreate(bool rowByRow)
    {
        var fake = Dataverse(bulkUnsupported: rowByRow);

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1"), Closed("C-2")));

        result.DontMonitorStampedCount.Should().Be(2);
        fake.Calls.Should().OnlyContain(c => c.Message == "CreateMultiple" || c.Requests.All(r => r is CreateRequest));
        fake.Calls.Any(c => c.Requests.Count > 0).Should().Be(rowByRow);
        Sent(fake).Should().OnlyContain(t => Equals(t[Flag], true) && t.Id == Guid.Empty && t.KeyAttributes.Count == 0);
    }

    [Theory]
    [MemberData(nameof(FactValues))]
    public async Task AFact_IsReadFromTheValueThatIsWritten(object value, string code)
    {
        var fake = Dataverse();

        await WriteAsync(fake, Request(Matter, Policy(code: code), Row("C-1", (Kind, value))));

        fake.StoredValue("C-1", Flag).Should().Be(true);
    }

    public static TheoryData<object, string> FactValues => new()
    {
        { " CLOSED ", "CLOSED" },
        { new OptionSetValue(100000002), "100000002" },
        { true, "true" },
        { 7, "7" },
        { 7.50m, "7.5" },
    };

    [Fact]
    public async Task ADateFact_IsTheDayOfTheValue()
    {
        var policy = ImportTriggerPolicy.Parse(
            """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_closed":"date"}},"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"r","when":[{"date":"sprk_closed","onOrAfter":"2026-01-01"}]}]}}}""");
        var fake = Dataverse();

        var result = await WriteAsync(fake, Request(Matter, policy,
            Row("C-1", ("sprk_closed", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))), Row("C-2", ("sprk_closed", new DateTime(2025, 12, 31, 23, 0, 0, DateTimeKind.Utc))), Row("C-3")));

        result.Rows.Select(r => r.IsDontMonitorStamped).Should().Equal(true, false, false);
    }

    [Fact]
    public async Task TheTableName_InOtherLetters_FindsItsRule()
    {
        var fake = Dataverse("SPRK_Matter");

        var result = await WriteAsync(fake, Request("SPRK_Matter", Policy(), Closed("C-1")));

        result.DontMonitorStampedCount.Should().Be(1);
    }

    // ── A record that is already there ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUpdate_NeverCarriesTheStamp()
    {
        var fake = Dataverse();
        fake.Existing("O-1");
        fake.Existing("C-1");

        var open = await WriteAsync(fake, Request(Matter, Policy(), Open("O-1")));
        var laterPass = await WriteAsync(fake, Request(Matter, policy: null, Closed("C-1")));

        open.UpdatedCount.Should().Be(1);
        laterPass.UpdatedCount.Should().Be(1);
        Sent(fake).Should().HaveCount(2).And.OnlyContain(t => !t.Attributes.ContainsKey(Flag));
    }

    [Theory]
    [InlineData("without the stamp")]
    [InlineData("stamp set to no")]
    [InlineData("column not readable")]
    public async Task ARecordOfThisBatch_NotKnownToCarryTheStamp_IsNotTouchedAndIsListed(string state)
    {
        var fake = Dataverse();
        if (state == "column not readable")
        {
            fake.Columns[Flag] = new ColumnMetadata(Flag, "Boolean", true, true, null);
        }

        fake.Existing("C-1", new Dictionary<string, object?>
        {
            [LandingColumns.SourceEtag] = await EtagOf(Closed("C-1")),
            [Flag] = state switch { "without the stamp" => null, "stamp set to no" => false, _ => true },
        });
        var ledger = new InMemoryBulkWriteLedger();

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1")), ledger: ledger);

        var row = result.Rows.Should().ContainSingle().Which;
        row.Status.Should().Be(BulkWriteRowStatus.Rejected);
        row.Code.Should().Be(BulkWriteCodes.DontMonitorStoredStateDiffers).And.Be("dont-monitor-stored-state-differs");
        row.Id.Should().Be(fake.IdOf("C-1"));
        row.IsLasting.Should().BeFalse();
        result.DontMonitorStampedCount.Should().Be(0);
        fake.Calls.Should().BeEmpty();
        (await ledger.ReadAsync(BatchId, Matter)).Should().BeEmpty("a person looks at the record, then the row is looked at again");
    }

    [Fact]
    public async Task ARecordOfThisBatch_WithTheStampButOtherSourceValues_CountsAndIsListed()
    {
        var fake = Dataverse();
        fake.Existing("C-1", new Dictionary<string, object?> { [LandingColumns.SourceEtag] = "other", [Flag] = true });

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1")));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorStoredStateDiffers);
        result.DontMonitorStampedCount.Should().Be(1);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARecordOfAnotherBatch_StaysAsItIs()
    {
        var fake = Dataverse();
        fake.Existing("C-1", Guid.NewGuid());

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1")));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.RowOwnedByOtherBatch);
        result.DontMonitorStampedCount.Should().Be(0);
        fake.Calls.Should().BeEmpty();
    }

    /// <summary>The record appears between the keyed read and the create: the create fails, the record is read, and it is not touched.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecordThatAppearsBeforeTheCreate_IsNotTouchedAndIsListed(bool rowByRow)
    {
        var fake = Dataverse(bulkUnsupported: rowByRow);
        fake.AfterKeyedRead = () =>
        {
            fake.AfterKeyedRead = null;
            fake.Existing("C-1");
        };

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1")));

        var row = result.Rows.Should().ContainSingle().Which;
        row.Status.Should().Be(BulkWriteRowStatus.Failed);
        row.Code.Should().Be(BulkWriteCodes.DontMonitorStoredStateDiffers);
        fake.StoredValue("C-1", Flag).Should().BeNull();
        fake.WriteCounts.Should().BeEmpty();
        result.DontMonitorStampedCount.Should().Be(0);
    }

    [Fact]
    public async Task ALostAnswer_IsReadBack_AndCountsOnceWithoutASecondSend()
    {
        var fake = Dataverse(lostAnswerOnCall: 1);

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1"), Open("O-1")));

        result.CreatedCount.Should().Be(2);
        result.DontMonitorStampedCount.Should().Be(1);
        fake.Calls.Should().ContainSingle();
    }

    /// <summary>The process ends after the create and before the ledger entry: the next run reads the record back and sends nothing.</summary>
    [Fact]
    public async Task ARestartBeforeTheLedgerEntry_ReadsTheRecordBack_AndSendsNothing()
    {
        var fake = Dataverse();
        var request = Request(Matter, Policy(), Closed("C-1"), Closed("C-2"));
        await WriteAsync(fake, request);
        fake.Calls.Clear();

        var ledger = new InMemoryBulkWriteLedger();
        var again = await WriteAsync(fake, request, ledger: ledger);

        fake.Calls.Should().BeEmpty();
        again.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created && r.IsDontMonitorStamped);
        again.DontMonitorStampedCount.Should().Be(2);
        (await ledger.ReadAsync(BatchId, Matter)).Single().DontMonitorStamped.Should().Be(2);
    }

    // ── The count ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AResumedRun_HoldsTheWholeCount_AndCountsNoChunkTwice()
    {
        var fake = Dataverse();
        var ledger = new InMemoryBulkWriteLedger();
        BulkWriteRow[] rows = [.. Enumerable.Range(0, 250).Select(i => i % 5 == 0 ? Closed($"R-{i:D4}") : Open($"R-{i:D4}"))];
        var request = Request(Matter, Policy(), chunkSize: 100, rows);
        using var stop = new CancellationTokenSource();
        fake.StopOnCall = 2;
        fake.Stop = stop.Cancel;
        await ((Func<Task>)(() => WriteAsync(fake, request, ledger: ledger, ct: stop.Token))).Should().ThrowAsync<OperationCanceledException>();
        fake.StopOnCall = null;

        var resumed = await WriteAsync(fake, request, ledger: ledger);
        var repeated = await WriteAsync(fake, request, ledger: ledger);

        resumed.DontMonitorStampedCount.Should().Be(50);
        resumed.BatchCreatedCount.Should().Be(250);
        repeated.DontMonitorStampedCount.Should().Be(50);
        repeated.BatchCreatedCount.Should().Be(250);
        fake.WriteCounts.Values.Should().OnlyContain(n => n == 1);
    }

    [Fact]
    public async Task ARowThatIsNotCreated_IsNotCounted()
    {
        var fake = Dataverse();
        fake.Poison.Add("C-2");

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1"), Closed("C-2")));

        result.DontMonitorStampedCount.Should().Be(1);
        result.Rows[1].IsDontMonitorStamped.Should().BeFalse();
    }

    [Fact]
    public async Task TheResult_StatesThePolicy_AndALedgerOfAnotherPolicyIsRefused()
    {
        var fake = Dataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var policy = Policy();

        var result = await WriteAsync(fake, Request(Matter, policy, Closed("C-1")), ledger: ledger);
        fake.Calls.Clear();
        var changed = () => WriteAsync(fake, Request(Matter, Policy(code: "OTHER"), Closed("C-1")), ledger: ledger);

        result.TriggerPolicyHash.Should().Be(policy.Hash);
        (await changed.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        fake.Calls.Should().BeEmpty();
        (await WriteAsync(Dataverse(), Request(Matter, null, Closed("C-1")))).TriggerPolicyHash.Should().BeNull();
    }

    // ── A refusal by field security ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFieldSecurityRefusal_FailsTheRow_AndItIsNeverSentWithoutTheStamp(bool rowByRow)
    {
        var fake = Dataverse(bulkUnsupported: rowByRow);
        fake.RowFaults["C-2"] = new OrganizationServiceFault { ErrorCode = FieldSecurityOnCreate, Message = "refused" };
        var ledger = new InMemoryBulkWriteLedger();
        var request = Request(Matter, Policy(), Closed("C-1"), Closed("C-2"), Open("O-3"));

        var result = await WriteAsync(fake, request, ledger: ledger);

        var refused = result.Rows[1];
        refused.Status.Should().Be(BulkWriteRowStatus.Failed);
        refused.Code.Should().Be(BulkWriteCodes.DontMonitorFieldSecurityRefused).And.Be("dont-monitor-field-security-refused");
        refused.IsLasting.Should().BeFalse();
        result.DontMonitorStampedCount.Should().Be(1);
        Sent(fake).Where(t => (string)t[LandingColumns.SourceId] == "C-2").Should().NotBeEmpty().And.OnlyContain(t => Equals(t[Flag], true));
        (await ledger.ReadAsync(BatchId, Matter)).Should().BeEmpty("the row is sent again, with the stamp, once the permission is there");

        fake.RowFaults.Clear();
        (await WriteAsync(fake, request, ledger: ledger)).DontMonitorStampedCount.Should().Be(2);
        fake.StoredValue("C-2", Flag).Should().Be(true);
    }

    [Fact]
    public async Task AFieldSecurityRefusal_OfARowWithoutTheStamp_KeepsItsOwnCode()
    {
        var fake = Dataverse();
        fake.RowFaults["O-1"] = new OrganizationServiceFault { ErrorCode = FieldSecurityOnCreate, Message = "refused" };

        var result = await WriteAsync(fake, Request(Matter, Policy(), Open("O-1")));

        result.Rows.Single().Code.Should().Be(BulkFaultCodes.RowFaulted);
    }

    // ── Refusals before any send ─────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, object?> SuppliedForms => new()
    {
        { "sprk_dontmonitor", true }, { "sprk_dontmonitor", false }, { "sprk_dontmonitor", null }, { "sprk_dontmonitor", "" },
        { "Sprk_DontMonitor", true }, { "SPRK_DONTMONITOR", "no" }, { " sprk_dontmonitor ", true }, { "sprk_dontmonitor@odata.bind", true },
    };

    [Theory]
    [MemberData(nameof(SuppliedForms))]
    public async Task ACallerWhoNamesTheColumn_GetsTheRowRejected(string key, object? value)
    {
        foreach (var policy in new[] { null, Policy() })
        {
            var fake = Dataverse();

            var result = await WriteAsync(fake, Request(Matter, policy, Row("C-1", (key, value)), Open("O-1")));

            result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Rejected);
            result.Rows[0].Code.Should().Be(BulkWriteCodes.DontMonitorWriterOwned).And.Be("dont-monitor-writer-owned");
            result.Rows[0].IsLasting.Should().BeTrue();
            Sent(fake).Should().ContainSingle(t => (string)t[LandingColumns.SourceId] == "O-1");
        }
    }

    [Fact]
    public async Task ACallerWhoNamesTheColumn_OnATableThatNeverTakesTheStamp_GetsTheRowRejectedToo()
    {
        var fake = Dataverse("sprk_memo");

        var result = await WriteAsync(fake, Request("sprk_memo", null, Row("C-1", (Flag, true))));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorWriterOwned);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ADerivedValueForTheColumn_IsRejected()
    {
        var fake = Dataverse();
        var registry = new Admitting { Derived = new Dictionary<string, object?> { ["Sprk_DontMonitor"] = true } };

        var result = await WriteAsync(fake, Request(Matter, Policy(), Closed("C-1")), registry);

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorWriterOwned);
        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_memo")]
    [InlineData("sprk_billingevent")]
    [InlineData("sprk_invoice")]
    public async Task APolicyThatStampsAnotherTable_RefusesTheWholeRequest(string table)
    {
        var fake = Dataverse(table);

        var write = () => WriteAsync(fake, Request(table, Policy(table), Open("O-1")));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code
            .Should().Be(BulkWriteCodes.DontMonitorTableRefused).And.Be("dont-monitor-table-refused");
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SPRK_KIND")]
    [InlineData("sprk_kind@odata.bind")]
    public async Task AFactUnderANameThePolicyDoesNotKnow_RefusesTheRequestBeforeAnySend(string key)
    {
        var fake = Dataverse();

        var write = () => WriteAsync(fake, Request(Matter, Policy(), Open("O-1"), Row("C-1", (key, "CLOSED"))));

        (await write.Should().ThrowAsync<TriggerPolicyException>()).Which.Errors
            .Should().ContainSingle(e => e.Code == TriggerPolicyValidator.UnknownFactCode);
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
    }

    [Fact]
    public async Task AFactThatHoldsNoCode_RefusesTheRequestBeforeAnySend()
    {
        var fake = Dataverse();

        var write = () => WriteAsync(fake, Request(Matter, Policy(), Row("C-1", (Kind, new EntityReference("sprk_mattertype_ref")))));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARuleThatTestsALookup_RefusesTheRequestBeforeAnySend()
    {
        var fake = Dataverse();
        var type = Guid.Parse("0C000000-0000-0000-0000-00000000000A");

        var write = () => WriteAsync(fake, Request(Matter, Policy(code: type.ToString("D")),
            Row("C-1", (Kind, new EntityReference("sprk_mattertype_ref", type)))));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ALookupThatNoStampRuleTests_RefusesNothing()
    {
        var policy = ImportTriggerPolicy.Parse(
            """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_kind":"code","sprk_type":"code"}},"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"closed","when":[{"code":"sprk_kind","in":["CLOSED"]}]}]}}}""");
        var fake = Dataverse();

        var result = await WriteAsync(fake, Request(Matter, policy,
            Row("C-1", (Kind, "CLOSED"), ("sprk_type", new EntityReference("sprk_mattertype_ref", Guid.Parse("0C000000-0000-0000-0000-00000000000A"))))));

        result.DontMonitorStampedCount.Should().Be(1);
    }

    // ── Codes on a lookup ────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> LookupCases => new(ReferenceCodeCase.All.Keys);

    /// <summary>The cases that validation and the baseline pass judge too.</summary>
    [Theory]
    [MemberData(nameof(LookupCases))]
    public async Task ACodeOnALookup_IsJudgedByTheTextOfItsRow(string name)
    {
        var lookup = ReferenceCodeCase.All[name];
        var (types, id) = lookup.Arrange();
        var fake = Dataverse(types: types);

        var write = () => WriteAsync(fake, Request(Matter, lookup.PolicyOf("dontMonitorWhen"), Row("C-1", (ReferenceCodeCase.Column, TypeOf(id)))));

        if (lookup.Holds is { } holds)
        {
            (await write()).Rows.Single().IsDontMonitorStamped.Should().Be(holds);
            Sent(fake).Should().ContainSingle();
            return;
        }

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
    }

    /// <summary>One row that cannot be judged refuses the request, also when it comes last and its record is there already.</summary>
    [Fact]
    public async Task OneRowWhoseLookupHasNoText_RefusesTheWholeRequest()
    {
        var types = new ReferenceTable();
        var (patent, blank) = (types.Add("Patent"), types.Add(" "));
        var fake = Dataverse(types: types);
        fake.Existing("Z-1");

        var write = () => WriteAsync(fake, Request(Matter, ReferenceCodeCase.Policy("dontMonitorWhen", "in"), chunkSize: 100,
            [.. Enumerable.Range(0, 150).Select(i => Row($"R-{i:D4}", (ReferenceCodeCase.Column, TypeOf(patent)))),
             Row("Z-1", (ReferenceCodeCase.Column, TypeOf(blank)))]));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task TheTextsAreReadOnceForTheRequest_ForItsOwnIds_InPages()
    {
        var types = new ReferenceTable { RowsPerPage = 400 };
        var ids = Enumerable.Range(0, 600).Select(i => types.Add(i == 599 ? "Patent" : $"Type {i}")).ToArray();
        types.Add("Nobody's");
        var fake = Dataverse(types: types);

        var result = await WriteAsync(fake, Request(Matter, ReferenceCodeCase.Policy("dontMonitorWhen", "in"), chunkSize: 100,
            [.. Enumerable.Range(0, 1200).Select(i => Row($"R-{i:D4}", (ReferenceCodeCase.Column, TypeOf(ids[i % 600]))))]));

        result.DontMonitorStampedCount.Should().Be(2);
        types.Asked.Should().HaveCount(3, "500 ids in two pages and 100 in one");
        types.Asked.SelectMany(asked => asked).Distinct().Should().BeEquivalentTo(ids.Cast<object>());
    }

    [Fact]
    public async Task ARecordThatIsThereAlready_IsNotStampedByARuleOnALookup()
    {
        var types = new ReferenceTable();
        var patent = types.Add("Patent");
        var fake = Dataverse(types: types);
        fake.Existing("C-1");

        var result = await WriteAsync(fake, Request(Matter, ReferenceCodeCase.Policy("dontMonitorWhen", "in"), Row("C-1", (ReferenceCodeCase.Column, TypeOf(patent)))));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorStoredStateDiffers);
        result.DontMonitorStampedCount.Should().Be(0);
        fake.Calls.Should().BeEmpty();
    }

    /// <summary>A lookup that only a live rule tests decides nothing here, so its text is neither read nor needed.</summary>
    [Fact]
    public async Task ALookupThatOnlyALiveRuleTests_IsNotRead()
    {
        var types = new ReferenceTable();
        var fake = Dataverse(types: types);

        var result = await WriteAsync(fake, Request(Matter, ReferenceCodeCase.Policy("liveWhen", "in"), Row("C-1", (ReferenceCodeCase.Column, TypeOf(Guid.NewGuid())))));

        result.CreatedCount.Should().Be(1);
        types.Queries.Should().BeEmpty();
    }

    [Theory]
    [InlineData("a text")]
    [InlineData("an id")]
    [InlineData("a lookup without an id")]
    public async Task AValueThatIsNoLookup_InALookupOfThePolicy_RefusesTheRequest(string what)
    {
        var types = new ReferenceTable();
        var patent = types.Add("Patent");
        var fake = Dataverse(types: types);
        object value = what switch { "a text" => "Patent", "an id" => patent, _ => new EntityReference(ReferenceTable.Name) };

        var write = () => WriteAsync(fake, Request(Matter, ReferenceCodeCase.Policy("dontMonitorWhen", "in"), Row("C-1", (ReferenceCodeCase.Column, value))));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
        fake.Calls.Should().BeEmpty();
    }

    /// <summary><c>statusIn</c> is a test of the status column, so a lookup there is refused alike.</summary>
    [Theory]
    [InlineData("dontMonitorWhen", true)]
    [InlineData("liveWhen", false)]
    public async Task AStatusThatIsALookup_RefusesTheRequest_WhenAStampRuleTestsIt(string rules, bool refused)
    {
        var policy = ImportTriggerPolicy.Parse(
            """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_kind":"status"}},"tables":{"sprk_matter":{"RULES":[{"name":"r","when":[{"statusIn":["1"]}]}]}}}"""
                .Replace("RULES", rules, StringComparison.Ordinal));
        var fake = Dataverse();

        var write = () => WriteAsync(fake, Request(Matter, policy, Row("C-1", (Kind, TypeOf(Guid.NewGuid())))));

        if (refused)
        {
            (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DontMonitorFactUnreadable);
            fake.Calls.Should().BeEmpty();
            return;
        }

        (await write()).CreatedCount.Should().Be(1);
    }

    private static EntityReference? TypeOf(Guid? id) => id is { } type ? new EntityReference(ReferenceTable.Name, type) : null;

    // ── Builders ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static FakeDataverse Dataverse(
        string table = Matter, bool bulkUnsupported = false, int? lostAnswerOnCall = null, ReferenceTable? types = null)
    {
        var fake = new FakeDataverse { EntityName = table, Types = types, BulkUnsupported = bulkUnsupported, UnknownOutcomeAfterApplyOnCall = lostAnswerOnCall };
        fake.Columns[Flag] = new ColumnMetadata(Flag, "Boolean", true, false, null);
        return fake;
    }

    /// <summary>A policy whose one rule stamps a row of <paramref name="table"/> with the kind <paramref name="code"/>.</summary>
    private static ImportTriggerPolicy Policy(string table = Matter, string code = "CLOSED") => ImportTriggerPolicy.Parse(
        """{"schemaVersion":1,"default":"baseline","columns":{"TABLE":{"sprk_kind":"code"}},"tables":{"TABLE":{"dontMonitorWhen":[{"name":"closed","when":[{"code":"sprk_kind","in":["CODE"]}]}]}}}"""
            .Replace("TABLE", table, StringComparison.Ordinal).Replace("CODE", code, StringComparison.Ordinal));

    private static BulkWriteRow Closed(string id) => Row(id, (Kind, "CLOSED"));

    private static BulkWriteRow Open(string id) => Row(id, (Kind, "OPEN"));

    private static BulkWriteRow Row(string id, params (string Column, object? Value)[] values) =>
        new(id, values.Append(("sprk_name", "Name " + id)).ToDictionary(v => v.Item1, v => v.Item2))
        {
            Owner = new EntityReference("team", Guid.Parse("07000000-0000-0000-0000-000000000001")),
        };

    private static BulkWriteRequest Request(string table, ImportTriggerPolicy? policy, params BulkWriteRow[] rows) =>
        Request(table, policy, chunkSize: 500, rows);

    private static BulkWriteRequest Request(string table, ImportTriggerPolicy? policy, int chunkSize, params BulkWriteRow[] rows) => new()
    {
        Table = table,
        Rows = rows,
        Mode = BulkWriteMode.Upsert,
        Pass = BulkWritePass.First,
        Level = 0,
        Round = 0,
        ChecksVersion = "checks-1",
        BatchId = BatchId,
        SourceSystem = "legacy-test",
        SourceAsOf = AsOf,
        IdentityProfile = "migration",
        ApproverSystemUserId = Guid.Parse("0a000000-0000-0000-0000-000000000001"),
        LoadingIdentityId = FakeDataverse.Loader,
        TriggerPolicy = policy,
        NoTriggerPolicyApplies = policy is null,
        CorrelationId = "corr-044",
        Options = new BulkWriterOptions { ChunkSize = chunkSize },
    };

    private static Task<BulkWriteResult> WriteAsync(
        FakeDataverse fake, BulkWriteRequest request, Admitting? registry = null, IBulkWriteLedger? ledger = null, CancellationToken ct = default) =>
        new BulkRecordWriter(
            fake, registry ?? new Admitting(), ledger ?? new InMemoryBulkWriteLedger(), Options.Create(new BulkWriterOptions()),
            NullLogger<BulkRecordWriter>.Instance, fake.Clock).WriteAsync(request, ct);

    /// <summary>The etag the writer stamps on the record it creates for <paramref name="row"/>.</summary>
    private static async Task<object?> EtagOf(BulkWriteRow row)
    {
        var fake = Dataverse();
        await WriteAsync(fake, Request(Matter, Policy(), row));
        return fake.StoredValue(row.SourceId!, LandingColumns.SourceEtag);
    }

    private static IEnumerable<Entity> Sent(FakeDataverse fake) => fake.Calls.SelectMany(c => c.Targets);

    /// <summary>Admits every table, accepts every row, and keeps what it was shown.</summary>
    private sealed class Admitting : IRecordInvariantRegistry
    {
        public List<InvariantRow> Rows { get; } = [];

        public IReadOnlyDictionary<string, object?>? Derived { get; init; }

        public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default)
        {
            Rows.AddRange(rows);
            return Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => InvariantRowDecision.Accept(Derived))]);
        }
    }
}
