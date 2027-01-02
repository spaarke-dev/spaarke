using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk.BulkRecordWriterTests;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

/// <summary>
/// The passes and levels of <see cref="BulkRecordWriter"/> (data-onboarding task 037): a later pass fills columns that are empty on records of
/// its own batch and source, creates nothing and overwrites nothing; each pass and level has its own chunks; and a first pass over a table
/// that takes the Don't Monitor stamp says which trigger policy applies.
/// </summary>
/// <remarks>The Dataverse side is <see cref="FakeDataverse"/>: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class BulkRecordWriterPassTests
{
    private const string Matter = "sprk_matter";
    private const string Message = "sprk_communication";
    private const string Organization = "sprk_organization";
    private const string Flag = "sprk_dontmonitor";
    private const string Kind = "sprk_kind";
    private const string Firm = "sprk_billingfirm";
    private const string Firm2 = "sprk_assignedlawfirm1";
    private const string Note = "sprk_note";
    private const string Source = "legacy-test";

    private static readonly Guid Batch = Guid.Parse("0b000000-0000-0000-0000-000000000014"); // the batch of FakeDataverse
    private static readonly Guid FirmId = Guid.Parse("0f000000-0000-0000-0000-000000000037");
    private static readonly Guid Firm2Id = Guid.Parse("0f000000-0000-0000-0000-000000000038");
    private static readonly string[] BothColumns = [Firm, Firm2];

    // ── What a later pass sends ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ALaterPass_SendsTheDeferredColumnsAlone_OnTheVersionThatWasRead_AndTheEtagStays()
    {
        var fake = Dataverse();
        await WriteAsync(fake, First(Matter, New("A")));
        var etag = fake.StoredValue("A", LandingColumns.SourceEtag);
        fake.Calls.Clear();

        var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm, FirmRef()), (Firm2, Firm2Ref()))));

        result.Rows.Single().Should().BeEquivalentTo(new BulkWriteRowResult(0, "A", BulkWriteRowStatus.Updated, Id: fake.IdOf("A")));
        var sent = fake.Calls.Should().ContainSingle().Which.Requests.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        sent.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        sent.Target.RowVersion.Should().Be("1");
        sent.Target.Attributes.Keys.Should().BeEquivalentTo([Firm, Firm2], "no landing column, owner, creator or stamp goes with them");
        fake.StoredValue("A", LandingColumns.SourceEtag).Should().Be(etag).And.NotBeNull();
    }

    /// <summary>The column that is empty is filled, the one that holds the same value is not sent, and a row that lacks nothing sends nothing.</summary>
    [Fact]
    public async Task ALaterPass_SendsOnlyWhatIsEmptyInTheStoredRow()
    {
        var fake = Dataverse();
        fake.Existing("HALF", new Dictionary<string, object?> { [Firm] = FirmRef() });
        fake.Existing("FULL", new Dictionary<string, object?> { [Firm] = FirmRef(), [Firm2] = Firm2Ref() });
        var ledger = new InMemoryBulkWriteLedger();

        var result = await WriteAsync(
            fake, Later(Matter, Fill("HALF", (Firm, FirmRef()), (Firm2, Firm2Ref())), Fill("FULL", (Firm, FirmRef()), (Firm2, Firm2Ref()))), ledger: ledger);

        result.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Updated, null), (BulkWriteRowStatus.Skipped, BulkWriteCodes.NothingToWrite));
        result.Rows[1].Id.Should().Be(fake.IdOf("FULL"));
        fake.Calls.Single().Targets.Single().Attributes.Keys.Should().Equal(Firm2);
        (await ledger.ReadAsync(Batch, Matter, BulkWritePass.Later, 0, 0)).Should().ContainSingle().Which.Unwritten.Should().BeEmpty();
    }

    /// <summary>One column that holds another value refuses the whole row, so its empty column is not filled either.</summary>
    [Fact]
    public async Task ALaterPass_RefusesARowThatHoldsAnotherValue_AndOverwritesNothing()
    {
        var fake = Dataverse();
        var held = new EntityReference(Organization, Guid.NewGuid());
        fake.Existing("A", new Dictionary<string, object?> { [Firm] = held });
        var ledger = new InMemoryBulkWriteLedger();

        var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm, FirmRef()), (Firm2, Firm2Ref()))), ledger: ledger);

        result.Rows.Single().Should().BeEquivalentTo(new BulkWriteRowResult(
            0, "A", BulkWriteRowStatus.Rejected, Id: fake.IdOf("A"), Code: "onboarding.stored_value_differs", Column: Firm));
        fake.Calls.Should().BeEmpty();
        fake.StoredValue("A", Firm).Should().Be(held);
        (await ledger.ReadAsync(Batch, Matter, BulkWritePass.Later, 0, 0)).Should().BeEmpty("a person may put the record right");
    }

    public static TheoryData<string, string> Conflicts => new()
    {
        { "our write landed", BulkWriteCodes.NothingToWrite }, { "somebody filled it with our value", BulkWriteCodes.NothingToWrite },
        { "somebody filled it with another value", BulkWriteCodes.StoredValueDiffers }, { "somebody changed another column", BulkWriteCodes.ConcurrentEdit },
    };

    /// <summary>After a version conflict the record is read again, and what it holds by then decides.</summary>
    [Theory]
    [MemberData(nameof(Conflicts))]
    public async Task ALaterPass_AfterAConflict_ReadsTheRowAgain(string cause, string code)
    {
        var fake = Dataverse();
        fake.Existing("A");
        var reads = 0;
        if (cause == "our write landed")
            fake.ConflictAfterApply.Add("A");
        else
            fake.AfterKeyedRead = () =>
            {
                if (reads++ == 0)
                    fake.EditByUser(
                        "A", cause == "somebody changed another column" ? "sprk_other" : Firm2, cause == "somebody filled it with our value" ? Firm2Ref() : FirmRef());
            };

        var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref()))));

        result.Rows.Single().Code.Should().Be(code);
        result.Rows.Single().Status.Should().Be(code == BulkWriteCodes.NothingToWrite ? BulkWriteRowStatus.Skipped : BulkWriteRowStatus.Rejected);
        fake.Calls.Should().ContainSingle("the row is read again and never sent again");
        fake.KeyedReads.Should().HaveCount(2);
    }

    /// <summary>A later pass takes lookups by record id. Anything else refuses the whole call, the rows that are in order with it.</summary>
    [Theory]
    [InlineData("money")]
    [InlineData("text")]
    [InlineData("number")]
    [InlineData("date")]
    [InlineData("option")]
    [InlineData("alternate key")]
    [InlineData("id and alternate key")]
    [InlineData("empty id")]
    public async Task ALaterPass_WithAValueThatIsNotALookupById_RefusesTheCallBeforeAnyRead(string form)
    {
        var fake = Dataverse();
        fake.Existing("A");
        fake.Existing("B");
        object value = form switch
        {
            "money" => new Money(1),
            "text" => "n",
            "number" => 1,
            "date" => new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            "option" => new OptionSetValue(1),
            "alternate key" => new EntityReference(Organization, "sprk_sourceid", "F-1"),
            "id and alternate key" => new EntityReference(Organization, Firm2Id) { KeyAttributes = { ["sprk_sourceid"] = "F-1" } },
            _ => new EntityReference(Organization, Guid.Empty),
        };

        var write = () => WriteAsync(fake, Later(Matter, Fill("A", (Firm, FirmRef())), Fill("B", (Firm2, value))));

        await RefusesUnreadAsync(write, fake, "onboarding.deferred_value_not_a_lookup");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task ALaterPass_TakesAnEmptyValueAsNotSupplied(string? value)
    {
        var fake = Dataverse();
        fake.Existing("A");

        var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm, FirmRef()), (Firm2, value))));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated);
        fake.Calls.Single().Targets.Single().Attributes.Keys.Should().Equal(Firm);
    }

    /// <summary>The stored lookup is the same record when its table, in any letter case, and its id are the same.</summary>
    [Theory]
    [InlineData("SPRK_ORGANIZATION", "onboarding.nothing_to_write")]
    [InlineData("contact", "onboarding.stored_value_differs")]
    public async Task ALaterPass_ComparesALookupByTableAndId(string storedTable, string code)
    {
        var fake = Dataverse();
        fake.Existing("A", new Dictionary<string, object?> { [Firm] = new EntityReference(storedTable, FirmId) });

        var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm, FirmRef()))));

        result.Rows.Single().Code.Should().Be(code);
        fake.Calls.Should().BeEmpty();
    }

    // ── Which record a later pass may fill ───────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> Strangers => new()
    {
        { "no record", BulkWriteCodes.RowMissing, LandingColumns.SourceId },
        { "another batch", BulkWriteCodes.RowOwnedByOtherBatch, LandingColumns.ImportBatch },
        { "no batch", BulkWriteCodes.RowOwnedByOtherBatch, LandingColumns.ImportBatch },
        { "another source", BulkWriteCodes.RowOfOtherSource, LandingColumns.SourceSystem },
        { "masked " + LandingColumns.ImportBatch, BulkWriteCodes.StoredColumnUnread, LandingColumns.ImportBatch },
        { "masked " + LandingColumns.SourceId, BulkWriteCodes.StoredColumnUnread, LandingColumns.SourceId },
        { "masked " + LandingColumns.SourceSystem, BulkWriteCodes.StoredColumnUnread, LandingColumns.SourceSystem },
        { "masked " + LandingColumns.Source, BulkWriteCodes.StoredColumnUnread, LandingColumns.Source },
        { "masked " + Firm2, BulkWriteCodes.StoredColumnUnread, Firm2 },
        { "another origin", BulkWriteCodes.StoredOriginDiffers, LandingColumns.Source },
        { "two records", BulkWriteCodes.OperationUndecided, LandingColumns.SourceId },
    };

    [Theory]
    [MemberData(nameof(Strangers))]
    public async Task ALaterPass_FillsARecordOfThisBatchAndSourceOnly_AndSaysWhyNot(string cause, string code, string column)
    {
        var fake = Dataverse();
        if (cause is "another batch" or "no batch")
            fake.Existing("A", cause == "no batch" ? null : Guid.NewGuid());
        else if (cause == "another origin")
            fake.Existing("A", new Dictionary<string, object?> { [LandingColumns.Source] = new OptionSetValue(0) });
        else if (cause == "two records")
            fake.DuplicateStored("A");
        else if (cause != "no record")
            fake.Existing("A");
        if (cause == "another source")
            fake.StoredSystem["A"] = "another-system";
        if (cause.StartsWith("masked ", StringComparison.Ordinal))
        {
            var masked = cause["masked ".Length..];
            fake.Masked.Add(masked);
            foreach (var landing in new[] { LandingColumns.ImportBatch, LandingColumns.SourceSystem, LandingColumns.SourceId })
                fake.Columns[landing] = new ColumnMetadata(landing, "String", true, false, 100);
            fake.Columns[masked] = fake.Columns[masked] with { IsSecured = true };
        }

        foreach (var mode in Enum.GetValues<BulkWriteMode>())
        {
            var result = await WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref()))) with { Mode = mode });

            result.Rows.Single().Should().Match<BulkWriteRowResult>(
                r => r.Status == BulkWriteRowStatus.Rejected && r.Code == code && r.Column == column && !r.IsLasting, $"{cause}, {mode}");
        }

        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public void TheRefusalsOfALaterPass_HaveCodesOfTheirOwn() =>
        new[]
        {
            BulkWriteCodes.RowMissing, BulkWriteCodes.RowOwnedByOtherBatch, BulkWriteCodes.RowOfOtherSource, BulkWriteCodes.StoredColumnUnread,
            BulkWriteCodes.StoredValueDiffers, BulkWriteCodes.ConcurrentEdit, BulkWriteCodes.OperationUndecided, BulkWriteCodes.NothingToWrite,
            BulkWriteCodes.ColumnNotDeferred, BulkWriteCodes.DeferredColumnRefused, BulkWriteCodes.DeferredPolicyColumnRefused,
            BulkWriteCodes.DeferredValueNotALookup, BulkWriteCodes.StoredOriginDiffers,
            BulkWriteCodes.TriggerPolicyUnread, BulkWriteCodes.TriggerPolicyUnstated, BulkWriteCodes.TriggerPolicyContradicted,
            BulkWriteCodes.TriggerPolicyOnLaterPass, BulkWriteCodes.MatchUpdateRefused,
        }.Should().OnlyHaveUniqueItems();

    /// <summary>A row the first pass could not stamp is not there for the second pass, which does not create it; the first pass does, with the
    /// stamp.</summary>
    [Fact]
    public async Task ARowWhoseStampWasRefused_IsNotCreatedByTheLaterPass_AndTheFirstPassCreatesItWithTheStamp()
    {
        var fake = Dataverse();
        var policy = Policy(Matter);
        Approve(fake, policy);
        fake.RowFaults["C-1"] = new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004F502), Message = "refused" };
        var ledger = new InMemoryBulkWriteLedger();
        var first = First(Matter, New("C-1", (Kind, "CLOSED"))) with { TriggerPolicy = policy, NoTriggerPolicyApplies = false };
        (await WriteAsync(fake, first, ledger: ledger)).Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorFieldSecurityRefused);
        fake.Calls.Clear();

        var later = await WriteAsync(fake, Later(Matter, Fill("C-1", (Firm, FirmRef()))), ledger: ledger);

        later.Rows.Single().Code.Should().Be(BulkWriteCodes.RowMissing);
        fake.Calls.Should().BeEmpty();

        fake.RowFaults.Clear();
        (await WriteAsync(fake, first, ledger: ledger)).DontMonitorStampedCount.Should().Be(1);
        fake.StoredValue("C-1", Flag).Should().Be(true);
        (await WriteAsync(fake, Later(Matter, Fill("C-1", (Firm, FirmRef()))), ledger: ledger)).Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated);
        fake.StoredValue("C-1", Flag).Should().Be(true);
    }

    // ── Passes and levels in the ledger ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TwoPassesOfTwoLevels_SendEachChunkOnce()
    {
        var (fake, ledger) = (Dataverse(), new InMemoryBulkWriteLedger());
        BulkWriteRequest[] load =
        [
            First(Matter, New("A")), First(Matter, New("B")) with { Level = 1 },
            Later(Matter, Fill("A", (Firm2, Firm2Ref()))), Later(Matter, Fill("B", (Firm2, Firm2Ref()))) with { Level = 1 },
        ];
        foreach (var call in load)
            (await WriteAsync(fake, call, ledger: ledger)).Rows.Single().Code.Should().BeNull();

        fake.Calls.Should().HaveCount(4);
        foreach (var call in load)
            (await WriteAsync(fake, call, ledger: ledger)).Rows.Single().Code.Should().Be(BulkWriteCodes.LedgerCompleted);

        fake.Calls.Should().HaveCount(4);
        fake.WriteCounts.Should().BeEquivalentTo(new Dictionary<string, int> { ["A"] = 2, ["B"] = 2 });
        var hashes = new List<string>();
        foreach (var call in load)
            hashes.Add((await ledger.ReadAsync(Batch, Matter, call.Pass, call.Level, call.Round)).Should().ContainSingle().Which.ChunkHash);
        hashes.Should().OnlyHaveUniqueItems();
    }

    /// <summary>The chunk's hash holds the pass and the level themselves: the same row at another level is another chunk.</summary>
    [Fact]
    public async Task TheSameRow_HasAnotherChunkHash_AtAnotherLevel()
    {
        var hashes = new List<string>();
        foreach (var level in new[] { 0, 1 })
        {
            var ledger = new InMemoryBulkWriteLedger();
            await WriteAsync(Dataverse(), First(Matter, New("A")) with { Level = level }, ledger: ledger);
            hashes.Add((await ledger.ReadAsync(Batch, Matter, BulkWritePass.First, level, 0)).Single().ChunkHash);
        }

        hashes.Should().OnlyHaveUniqueItems();
    }

    /// <summary>A resumed load may put a row on another level: its chunk is new, its record is not.</summary>
    [Fact]
    public async Task ARowOnAnotherLevelThanBefore_IsNotWrittenTwice_InEitherPass()
    {
        var (fake, ledger) = (Dataverse(), new InMemoryBulkWriteLedger());
        await WriteAsync(fake, First(Matter, New("A"), New("B")), ledger: ledger);
        await WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref())), Fill("B", (Firm2, Firm2Ref()))), ledger: ledger);
        fake.Calls.Clear();

        var first = await WriteAsync(fake, First(Matter, New("B")) with { Level = 1 }, ledger: ledger);
        var later = await WriteAsync(fake, Later(Matter, Fill("B", (Firm2, Firm2Ref()))) with { Level = 1 }, ledger: ledger);

        fake.Calls.Should().BeEmpty("no request of either pass is sent");
        new[] { first, later }.Should().OnlyContain(r => r.Rows.Single().Code == BulkWriteCodes.NothingToWrite && r.Rows.Single().Id == fake.IdOf("B"));
        first.CreatedCount.Should().Be(0);
        first.UpdatedCount.Should().Be(0);
        (await ledger.ReadAsync(Batch, Matter, BulkWritePass.First, 1, 0)).Should().ContainSingle("the row is settled, so its chunk is");

        var left = () => WriteAsync(fake, First(Matter, New("A")), ledger: ledger);
        (await left.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(
            BulkWriteCodes.LedgerInputMismatch, "the chunk of the level the row left was recorded for other rows");
        fake.Calls.Should().BeEmpty();
    }

    /// <summary>The same etag says the source did not change; a row whose source did is written as before.</summary>
    [Fact]
    public async Task AFirstPass_SendsARowOfItsOwnBatchAgain_OnlyWhenItsSourceChanged()
    {
        var fake = Dataverse();
        await WriteAsync(fake, First(Matter, New("A"), New("B")));
        fake.Calls.Clear();

        var again = await WriteAsync(fake, First(Matter, New("A"), New("B", (Note, "new"))));

        again.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Skipped, BulkWriteCodes.NothingToWrite), (BulkWriteRowStatus.Updated, null));
        fake.Calls.Single().Keys.Should().Equal("B");
    }

    // ── Which columns ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("v")]
    [InlineData(null)] // an empty value too: the row still names the column
    public async Task ALaterPass_WithAColumnThatIsNotDeferred_RefusesTheCallBeforeAnyRead(string? value)
    {
        var fake = Dataverse();
        fake.Existing("A");

        var write = () => WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref())), Fill("B", ("sprk_name", value))));

        await RefusesUnreadAsync(write, fake, "onboarding.column_not_deferred");
    }

    public static TheoryData<string, string> ColumnsOfTheFirstPass()
    {
        var data = new TheoryData<string, string>
        {
            { "sprk_event", "sprk_regardingevent" }, { "sprk_event", "sprk_regardingcommunication" }, { "sprk_event", "sprk_regardingmatter" },
            { "sprk_event", "sprk_regardingcontact" }, { "sprk_event", "sprk_regardingrecordid" }, { "sprk_event", "sprk_regardingrecordtype" },
            { Message, "sprk_regardingevent" }, { Message, "sprk_regardingmatter" }, { Message, "sprk_regardingperson" },
            { "sprk_document", "sprk_parentdocument" }, { "sprk_document", "sprk_matter" }, { "sprk_document", "sprk_relatedmatter" },
            { "sprk_document", "sprk_currentversionid" }, { "sprk_document", "sprk_email" },
        };
        foreach (var column in new[]
        {
            LandingColumns.SourceId, LandingColumns.SourceEtag, LandingColumns.ImportBatch, LandingColumns.Source, "ownerid", "owningteam", "sprk_securitybu", "sprk_createdbycontact", RecordCreatorPersonColumn.LogicalName, Flag,
            "Sprk_Note", " sprk_note", "sprk_note@odata.bind", "",
        })
            data.Add(Matter, column);
        return data;
    }

    /// <summary>In both passes: a first call names the columns it leaves out, a later call those it fills.</summary>
    [Theory]
    [MemberData(nameof(ColumnsOfTheFirstPass))]
    public async Task ADeferredColumnThatTheFirstPassDecidesWith_RefusesTheCallBeforeAnyRead(string table, string column)
    {
        var fake = Dataverse(table);
        foreach (var request in new[] { First(table, New("A")), Later(table, Fill("A")) })
            await RefusesUnreadAsync(
                () => WriteAsync(fake, request with { DeferredColumns = [Firm, column] }), fake, "onboarding.deferred_column_refused");
    }

    /// <summary>The columns the shipped descriptors leave to the second pass and that do not file their row, and two ordinary ones.</summary>
    [Theory]
    [InlineData(Organization, "sprk_primarycontact1")]
    [InlineData(Organization, "sprk_primarycontact2")]
    [InlineData(Organization, "sprk_billingcontact")]
    [InlineData(Matter, Firm)]
    [InlineData("sprk_event", "sprk_assignedattorney1")]
    public void AColumnThatFilesNothing_MayWait(string table, string column) =>
        DeferredColumnRule.Refuses(table, column).Should().BeFalse();

    /// <summary>The server's resolvers follow these links from a row of each table a load can write. Every one is refused, so the rule's lists and
    /// theirs cannot part.</summary>
    [Fact]
    public void EveryLinkTheContainerAndTheSecureLineageFollow_IsRefused_OnEveryTableOfALoad()
    {
        var links = new List<(string Table, string Column)>();
        foreach (var table in RecordInvariants.Entries.Select(entry => entry.TableLogicalName).Distinct())
        {
            if (RecordContainerResolver.ChildAncestorLinks.For(table) is { } followed)
                links.AddRange(followed.FollowedLinks.Select(l => l.LinkColumn).Concat(followed.IntermediateColumns.Select(c => c.Column)).Select(c => (table, c)));
            if (SecureChildLineage.Children.TryGetValue(table, out var lineage))
                links.AddRange(lineage.LineageColumns.Select(c => (table, c)));
        }

        links.Select(l => l.Table).Distinct().Should().Contain(["sprk_event", Message, "sprk_document"]);
        links.Where(l => !DeferredColumnRule.Refuses(l.Table, l.Column)).Should().BeEmpty();
    }

    /// <summary>On an IP table nothing waits but the family's first filing right. The parent right files its row, so it does not wait either.</summary>
    [Fact]
    public void OnAnIpTable_OnlyTheFamilysFirstFilingRight_MayWait()
    {
        var allowed = IpSecondPassColumns.ByTable.Where(pair => !DeferredColumnRule.Refuses(pair.Key, pair.Value)).Select(pair => $"{pair.Key}.{pair.Value}");

        allowed.Should().Equal("sprk_ipfamily.sprk_firstfilingrightid");
        RecordInvariants.IpTablesClosedToLoads.Should().OnlyContain(table => DeferredColumnRule.Refuses(table, Note));
    }

    // ── What the trigger policy tests ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("dontMonitorWhen")]
    [InlineData("liveWhen")]
    public async Task ADeferredColumnThatThePolicyTests_RefusesTheFirstPassBeforeAnyRead(string rules)
    {
        var fake = Dataverse();
        var request = First(Matter, New("A")) with { TriggerPolicy = Policy(Matter, rules), NoTriggerPolicyApplies = false };

        await RefusesUnreadAsync(() => WriteAsync(fake, request with { DeferredColumns = [Firm, Kind] }), fake, "onboarding.deferred_policy_column_refused");

        (await WriteAsync(fake, request with { DeferredColumns = [Firm] })).CreatedCount.Should().Be(1);
    }

    /// <summary>A later pass is given no policy, so the batch's own says what it tests.</summary>
    [Theory]
    [InlineData("dontMonitorWhen")]
    [InlineData("liveWhen")]
    public async Task ADeferredColumnThatTheBatchsPolicyTests_RefusesTheLaterPass_WithNothingSent(string rules)
    {
        var fake = Dataverse();
        fake.Existing("A");
        Approve(fake, Policy(Matter, rules));

        var write = () => WriteAsync(fake, Later(Matter, Fill("A", (Kind, FirmRef()))) with { DeferredColumns = [Kind] });

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.DeferredPolicyColumnRefused);
        fake.Calls.Should().BeEmpty();
        (await WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref()))))).UpdatedCount.Should().Be(1);
    }

    /// <summary>A policy that cannot be told is not "no policy".</summary>
    [Theory]
    [InlineData("no text")]
    [InlineData("no hash")]
    [InlineData("another hash")]
    [InlineData("no policy text at all")]
    [InlineData("masked")]
    [InlineData("no such column")]
    public async Task ALaterPass_WhoseBatchPolicyCannotBeTold_IsRefused_WithNothingSent(string cause)
    {
        var fake = Dataverse();
        fake.Existing("A");
        if (cause is not ("masked" or "no such column"))
            Approve(fake, Policy(Matter));
        switch (cause)
        {
            case "no text": fake.BatchValues.Remove("sprk_triggerpolicy"); break;
            case "no hash": fake.BatchValues.Remove("sprk_triggerpolicyhash"); break;
            case "another hash": fake.BatchValues["sprk_triggerpolicyhash"] = new string('0', 64); break;
            case "no policy text at all": fake.BatchValues["sprk_triggerpolicy"] = "{"; break;
            case "masked": fake.BatchColumns["sprk_triggerpolicyhash"] = new("sprk_triggerpolicyhash", "String", true, IsSecured: true, 64); break;
            default: fake.BatchColumns.Remove("sprk_triggerpolicy"); break;
        }

        var write = () => WriteAsync(fake, Later(Matter, Fill("A", (Firm2, Firm2Ref()))));

        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be("onboarding.trigger_policy_unread");
        fake.Calls.Should().BeEmpty();
    }

    // ── What a request says about the trigger policy ─────────────────────────────────────────────────────────────

    public static TheoryData<string, bool, bool, bool, string?> PolicyStatements()
    {
        var data = new TheoryData<string, bool, bool, bool, string?>();
        foreach (var table in LandingColumns.MonitoringStampTables.Append("sprk_document"))
        {
            var isStamped = LandingColumns.MonitoringStampTables.Contains(table);
            data.Add(table, false, false, false, isStamped ? "onboarding.trigger_policy_unstated" : null);
            data.Add(table, false, true, false, null);
            data.Add(table, false, false, true, null);
            data.Add(table, false, true, true, "onboarding.trigger_policy_contradicted");
            data.Add(table, true, false, false, null);
            data.Add(table, true, true, false, "onboarding.trigger_policy_on_later_pass");
            data.Add(table, true, false, true, "onboarding.trigger_policy_on_later_pass");
            data.Add(table, true, true, true, "onboarding.trigger_policy_on_later_pass");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PolicyStatements))]
    public async Task APass_SaysWhichPolicyApplies_OrThatNoneDoes_AndALaterPassSaysNeither(
        string table, bool isLater, bool hasPolicy, bool saysNone, string? code)
    {
        var fake = Dataverse(table);
        fake.Existing("A");
        var request = (isLater ? Later(table, Fill("A", (Firm2, Firm2Ref()))) : First(table, New("B"))) with
        {
            TriggerPolicy = hasPolicy ? Policy(Matter) : null,
            NoTriggerPolicyApplies = saysNone,
        };
        var write = () => WriteAsync(fake, request);

        if (code is null)
        {
            (await write()).Rows.Single().Code.Should().BeNull();
            return;
        }

        await RefusesUnreadAsync(write, fake, code);
    }

    /// <summary>A first pass that leaves columns to a later one says which policy applies on any table, also one whose rows take no stamp: the
    /// later pass asks what the batch's policy tests.</summary>
    [Theory]
    [InlineData(Organization)]
    [InlineData("sprk_document")]
    public async Task AFirstPassThatNamesDeferredColumns_SaysWhichPolicyApplies_OnEveryTable(string table)
    {
        var fake = Dataverse(table);
        var request = First(table, New("A")) with { DeferredColumns = [Firm], NoTriggerPolicyApplies = false };

        await RefusesUnreadAsync(() => WriteAsync(fake, request), fake, "onboarding.trigger_policy_unstated");

        (await WriteAsync(fake, request with { NoTriggerPolicyApplies = true })).CreatedCount.Should().Be(1);
    }

    [Fact]
    public async Task APassOrALevelThatIsNone_IsNoRequest()
    {
        var fake = Dataverse();

        await ((Func<Task>)(() => WriteAsync(fake, First(Matter, New("A")) with { Pass = (BulkWritePass)7 }))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => WriteAsync(fake, First(Matter, New("A")) with { Level = -1 }))).Should().ThrowAsync<ArgumentException>();
        fake.Calls.Should().BeEmpty();
    }

    // ── The rules of the registry ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The record a deferred lookup names is judged by the same rules in both passes: the one rule refuses the same record, with the
    /// same code, whether the first or the later pass brings the lookup.</summary>
    [Fact]
    public async Task TheRecordADeferredLookupNames_IsJudgedByTheSameRules_InBothPasses()
    {
        const string table = FieldMappingFixture.Event, lookup = FieldMappingFixture.Attorney;
        var refused = Guid.NewGuid();
        var world = new FieldMappingFixture();
        var registry = new Admitting(world.Registry(table, new InvariantEntry(table, 1, new NamesRecord(lookup, refused))));
        var fake = Dataverse(table);
        fake.SetByDataverse["modifiedby"] = new EntityReference("systemuser", OwnerFixture.LoadingIdentity);
        BulkWriteRequest Of(BulkWriteRequest request) => request with { BatchId = FieldMappingFixture.Batch, LoadingIdentityId = OwnerFixture.LoadingIdentity };
        BulkWriteRow Numbered(string id, params (string, object?)[] values) => New(id, [("sprk_eventnumber", "L-" + id), .. values]) with
        {
            Owner = OwnerFixture.Team(OwnerFixture.OwnerTeam),
            MappedCreatorId = OwnerFixture.Creator,
        };
        EntityReference Person(Guid id) => new("contact", id);

        var first = await WriteAsync(fake, Of(First(table, Numbered("A"), Numbered("B", (lookup, Person(refused))), Numbered("C"))), registry);
        fake.Calls.Clear();
        var later = await WriteAsync(
            fake, Of(Later(table, Fill("A", (lookup, Person(refused))), Fill("C", (lookup, Person(Guid.NewGuid())))) with { DeferredColumns = [lookup] }), registry);

        first.Rows.Select(r => r.Code).Should().Equal(null, NamesRecord.Code, null);
        later.Rows.Select(r => (r.Code, r.Status)).Should().Equal(
            (NamesRecord.Code, BulkWriteRowStatus.Rejected), (null, BulkWriteRowStatus.Updated));
        fake.Calls.Should().ContainSingle();
        fake.WriteCounts.Should().BeEquivalentTo(new Dictionary<string, int> { ["A"] = 1, ["C"] = 2 });
    }

    /// <summary>A later pass writes the columns it was called for; a rule that wants another one written refuses the row.</summary>
    [Fact]
    public async Task ALaterPass_WritesNoColumnARuleDerives()
    {
        var fake = Dataverse();
        fake.Existing("A");

        var result = await WriteAsync(
            fake, Later(Matter, Fill("A", (Firm2, Firm2Ref()))), new Admitting(null) { Derived = new Dictionary<string, object?> { ["sprk_other"] = "derived" } });

        result.Rows.Single().Should().Match<BulkWriteRowResult>(r => r.Code == BulkWriteCodes.DerivationConflict && r.Column == "sprk_other");
        fake.Calls.Should().BeEmpty();
    }

    // ── Messages that were there before ──────────────────────────────────────────────────────────────────────────

    /// <summary>The writer updates by the source key of a record of its own batch. No request reaches another message, whatever pass, mode or
    /// column it takes, so a match of the file leaves a captured message as it was.</summary>
    [Fact]
    public async Task NoRequest_UpdatesAMessageThatThisBatchDidNotCreate()
    {
        var fake = Dataverse(Message);
        fake.Existing("CAPTURED", batch: null);
        fake.Existing("OTHER-BATCH", Guid.NewGuid());
        fake.Existing("OTHER-SOURCE");
        fake.StoredSystem["OTHER-SOURCE"] = "another-system";
        string[] stored = ["CAPTURED", "OTHER-BATCH", "OTHER-SOURCE"];
        foreach (var id in stored)
            fake.EditByUser(id, Note, null);
        var captured = fake.IdOf("CAPTURED");

        foreach (var mode in Enum.GetValues<BulkWriteMode>())
        {
            BulkWriteRow[] first = [.. stored.Select(id => New(id, (Note, "n"))), New("NEW-" + mode, ("sprk_communicationid", captured))];
            var results = new[]
            {
                await WriteAsync(fake, First(Message, first) with { Mode = mode }),
                await WriteAsync(fake, Later(Message, [.. stored.Select(id => Fill(id, (Firm2, Firm2Ref())))]) with { Mode = mode }),
            };

            results.SelectMany(r => r.Rows).Where(r => stored.Contains(r.SourceId)).Should().HaveCount(6).And.OnlyContain(r => r.Status == BulkWriteRowStatus.Rejected);
        }

        fake.Calls.Should().OnlyContain(c => c.Message == "CreateMultiple");
        fake.WriteCounts.Keys.Should().NotContain(stored);
        stored.Should().OnlyContain(id => fake.StoredValue(id, Note) == null && fake.StoredValue(id, Firm2) == null);
    }

    // ── What is logged ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoLogLine_NoRefusalAndNoResult_HoldsAValue()
    {
        const string secret = "Value-Of-The-File";
        var fake = Dataverse();
        fake.Existing("A", new Dictionary<string, object?> { [Firm] = new EntityReference(Organization, Guid.NewGuid()) { Name = secret + "-Stored" } });
        fake.Existing("B");
        fake.ConflictAfterApply.Add("B");
        var logger = new CapturingLogger();
        var said = new List<string>();
        var named = new EntityReference(Organization, FirmId) { Name = secret };

        said.AddRange((await WriteAsync(fake, Later(Matter, Fill("A", (Firm, named)), Fill("B", (Firm, named)), Fill("C", (Firm, named))), logger: logger))
            .Rows.Select(r => $"{r.Code} {r.Column} {r.Reason}"));
        foreach (var request in new[]
        {
            Later(Matter, Fill("A", (Firm, named))) with { DeferredColumns = [Firm, "ownerid"] },
            Later(Matter, Fill("A", ("sprk_name", secret))),
            Later(Matter, Fill("A", (Firm, secret))),
            First(Matter, New("D", (Note, secret))) with { NoTriggerPolicyApplies = false },
        })
            said.Add((await ((Func<Task>)(() => WriteAsync(fake, request, logger: logger))).Should().ThrowAsync<BulkWriteRefusedException>()).Which.ToString());

        said.Concat(logger.Text).Should().NotContain(line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
        logger.Text.Should().Contain(line => line.Contains(BulkWriteCodes.ColumnNotDeferred, StringComparison.Ordinal));
        said.Should().Contain(line => line.Contains($"'{Matter}.{Firm}' takes a lookup", StringComparison.Ordinal));
    }

    // ── Builders ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task RefusesUnreadAsync(Func<Task<BulkWriteResult>> write, FakeDataverse fake, string code)
    {
        (await write.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(code);
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
        (fake.BatchReads, fake.MetadataCalls).Should().Be((0, 0), "the call is refused before the first read");
    }

    private static FakeDataverse Dataverse(string table = Matter)
    {
        var fake = new FakeDataverse { EntityName = table };
        fake.Columns[Flag] = new ColumnMetadata(Flag, "Boolean", true, false, null);
        fake.Columns[Note] = new ColumnMetadata(Note, "String", true, false, 100);
        fake.Columns[Firm] = new ColumnMetadata(Firm, "Lookup", true, false, null, Targets: [Organization]);
        fake.Columns[Firm2] = new ColumnMetadata(Firm2, "Lookup", true, false, null, Targets: [Organization]);
        return fake;
    }

    /// <summary>The batch holds <paramref name="policy"/> as its approved one.</summary>
    private static void Approve(FakeDataverse fake, ImportTriggerPolicy policy)
    {
        fake.BatchValues["sprk_triggerpolicy"] = policy.ToCanonicalJson();
        fake.BatchValues["sprk_triggerpolicyhash"] = policy.Hash;
    }

    /// <summary>A policy whose one rule tests the kind of a row of <paramref name="table"/>.</summary>
    private static ImportTriggerPolicy Policy(string table, string rules = "dontMonitorWhen") => ImportTriggerPolicy.Parse(
        """{"schemaVersion":1,"default":"baseline","columns":{"TABLE":{"sprk_kind":"code"}},"tables":{"TABLE":{"RULES":[{"name":"closed","when":[{"code":"sprk_kind","in":["CLOSED"]}]}]}}}"""
            .Replace("TABLE", table, StringComparison.Ordinal).Replace("RULES", rules, StringComparison.Ordinal));

    private static EntityReference FirmRef() => new(Organization, FirmId);

    private static EntityReference Firm2Ref() => new(Organization, Firm2Id);

    private static BulkWriteRow New(string id, params (string Column, object? Value)[] values) =>
        Fill(id, [("sprk_name", "Name " + id), .. values]) with { Owner = new EntityReference("team", Guid.Parse("07000000-0000-0000-0000-000000000001")) };

    /// <summary>A row of a later pass: its key and the deferred columns, with no owner.</summary>
    private static BulkWriteRow Fill(string id, params (string Column, object? Value)[] values) =>
        new(id, values.ToDictionary(v => v.Column, v => v.Value));

    private static BulkWriteRequest First(string table, params BulkWriteRow[] rows) => new()
    {
        Table = table,
        Rows = rows,
        Mode = BulkWriteMode.Upsert,
        Pass = BulkWritePass.First,
        Level = 0,
        Round = 0,
        ChecksVersion = "checks-1",
        NoTriggerPolicyApplies = true,
        BatchId = Batch,
        SourceSystem = Source,
        SourceAsOf = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        IdentityProfile = "migration",
        ApproverSystemUserId = Guid.Parse("0a000000-0000-0000-0000-000000000001"),
        LoadingIdentityId = FakeDataverse.Loader,
        CorrelationId = "corr-037",
    };

    private static BulkWriteRequest Later(string table, params BulkWriteRow[] rows) =>
        First(table, rows) with { Pass = BulkWritePass.Later, NoTriggerPolicyApplies = false, DeferredColumns = BothColumns };

    private static Task<BulkWriteResult> WriteAsync(
        FakeDataverse fake, BulkWriteRequest request, IRecordInvariantRegistry? registry = null, IBulkWriteLedger? ledger = null, CapturingLogger? logger = null) =>
        new BulkRecordWriter(
            fake, registry ?? new Admitting(null), ledger ?? new InMemoryBulkWriteLedger(), Options.Create(new BulkWriterOptions()),
            logger is null ? NullLogger<BulkRecordWriter>.Instance : logger, fake.Clock).WriteAsync(request);

    /// <summary>Admits every table and passes the rows to <paramref name="inner"/>, or accepts them all.</summary>
    private sealed class Admitting(IRecordInvariantRegistry? inner) : IRecordInvariantRegistry
    {
        public IReadOnlyDictionary<string, object?>? Derived { get; init; }

        public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default) =>
            inner?.EvaluateAsync(tableLogicalName, rows, context, ct)
            ?? Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => InvariantRowDecision.Accept(Derived))]);
    }

    /// <summary>A rule about the record a lookup names.</summary>
    private sealed class NamesRecord(string lookup, Guid refused) : IRowCheck
    {
        public const string Code = "test.record_refused";

        public string Name => "names record";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            row.GetMergedValue(lookup) is EntityReference named && named.Id == refused ? CheckResult.Reject(Code, lookup, "Test.") : CheckResult.Accept;
    }
}
