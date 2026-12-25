using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;
using FakeDataverse = Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk.BulkRecordWriterTests.FakeDataverse;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

/// <summary>
/// What <see cref="BulkRecordWriter"/> states to the invariant registry about a row and a call (data-onboarding task 015 slice 4d-4),
/// and what follows from it: which columns are the source's, who writes, for whom, whether the batch is released, and on which version
/// an update is sent. The mapping cases run every registered rule (<see cref="FieldMappingFixture"/>); the table is admitted by the
/// test, because no table is open to loads yet.
/// </summary>
/// <remarks>The Dataverse side is <see cref="FakeDataverse"/>: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class BulkRecordWriterRegistryInputTests
{
    private const string Source = "legacy-test";
    private const string Row = "SRC-1";
    private const string ClientName = "sprk_clientname";
    private const string EventParent = "sprk_regardingevent";
    private static readonly DateTimeOffset AsOf = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    // ── What the source supplied ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ABlankColumnOfTheFile_IsFilledFromTheParent_AndASuppliedOneNever()
    {
        var world = WithAnAttorney();
        var fake = Dataverse();

        var first = await WriteAsync(fake, Admitting.Over(world),
            Under("SRC-ABSENT"), Under("SRC-BLANK", (ClientName, " ")), Under("SRC-NULL", (ClientName, null)), Under("SRC-THEIRS", (ClientName, "Theirs")));

        first.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created);
        foreach (var filled in new[] { "SRC-ABSENT", "SRC-BLANK", "SRC-NULL" })
            fake.StoredValue(filled, ClientName).Should().Be("Acme", filled);
        fake.StoredValue("SRC-THEIRS", ClientName).Should().Be("Theirs");

        world.Rules.Add(Copy(ClientName, "sprk_other"));
        var again = await WriteAsync(fake, Admitting.Over(world), Under("SRC-BLANK", ("sprk_other", "")), Under("SRC-THEIRS", ("sprk_other", "Theirs")));

        again.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Updated);
        fake.StoredValue("SRC-BLANK", "sprk_other").Should().Be("Acme");
        fake.StoredValue("SRC-THEIRS", "sprk_other").Should().Be("Theirs");
    }

    /// <summary>The whole way once: the facts are read from Dataverse, every rule judges the row, and the value is in what is sent.</summary>
    [Fact]
    public async Task TheParentsValue_ReadByTheLoaders_IsInTheRowThatIsSent()
    {
        var (fake, world) = (Dataverse(), new MappingWorld());

        var result = await WriteAsync(fake, Admitting.Over(world.Facts), Under(Row), Under("SRC-THEIRS", (ClientName, "Theirs")));

        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created);
        var sent = fake.Calls.Single().Targets.ToDictionary(t => (string)t[LandingColumns.SourceId]);
        sent[Row][ClientName].Should().Be("Acme");
        sent[Row][Attorney].Should().Be(Ref("contact", PersonId));
        sent["SRC-THEIRS"][ClientName].Should().Be("Theirs");
        world.ReadsOf(Matter).Should().Be(1);
    }

    [Fact]
    public async Task ARow_IsJudgedWithTheSourcesOwnColumns_AndWhatTheCallerAndTheWriterKnow()
    {
        var fake = Dataverse();
        fake.Existing("SRC-STORED", FieldMappingFixture.Batch);
        var registry = Admitting.Everything();
        (string, object?)[] columns =
            [("sprk_description", "d"), ("sprk_blank", " "), ("sprk_flag", false), (LandingColumns.Source, new OptionSetValue(0))];

        await WriteAsync(fake, registry, Under(Row, columns), Under("SRC-STORED", columns));

        var (created, updated) = (registry.Judged(Row), registry.Judged("SRC-STORED"));
        foreach (var row in new[] { created, updated })
        {
            row.SuppliedColumns.Should().BeEquivalentTo(["sprk_regardingmatter", "sprk_eventnumber", "sprk_description", "sprk_flag"]);
            row.MappedCreatorId.Should().Be(OwnerFixture.Creator);
            row.CreatedByBatchId.Should().BeNull("the ledger names no record a batch created");
        }

        created.Row.Contains("ownerid").Should().BeTrue("the seam bound it");
        created.ConditionalRowVersion.Should().BeNull();
        updated.ConditionalRowVersion.Should().Be("1").And.Be(updated.Operation.StoredRow!.RowVersion);
        registry.Contexts.Should().OnlyContain(c => c.LoadingIdentityId == OwnerFixture.LoadingIdentity && c.BatchReleased == false);
    }

    [Fact]
    public async Task WhatTheCallerDoesNotSay_IsNotStated()
    {
        var registry = Admitting.Everything();

        await WriteAsync(Dataverse(), registry, r => r with { LoadingIdentityId = null }, Under(Row) with { MappedCreatorId = null });

        registry.Judged(Row).MappedCreatorId.Should().BeNull();
        registry.Contexts.Single().LoadingIdentityId.Should().BeNull();
    }

    [Fact]
    public async Task TheOwnerOfARow_IsBoundOnACreate_NeverSentOnAnUpdate_AndNeverTheSourcesColumn()
    {
        var fake = Dataverse();
        var registry = Admitting.Over(WithAnAttorney());

        var first = await WriteAsync(fake, registry, Under(Row));

        first.Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
        ((EntityReference)fake.StoredValue(Row, "ownerid")!).Id.Should().Be(OwnerFixture.OwnerTeam);
        registry.Judged(Row).SuppliedColumns.Should().NotContain("ownerid");

        var again = await WriteAsync(fake, Admitting.Over(WithAnAttorney()), Under(Row));
        again.Rows[0].Status.Should().Be(BulkWriteRowStatus.Updated);
        fake.Calls[^1].Targets.Should().OnlyContain(t => !t.Contains("ownerid"));
    }

    /// <summary>The owner is an input of its own: a column of the source that names it is refused, whatever it holds.</summary>
    [Theory]
    [InlineData("ownerid", true)]
    [InlineData("ownerid", false)]
    [InlineData("OwnerId", true)]
    [InlineData(" ownerid ", true)]
    [InlineData(" OWNERID", false)]
    [InlineData("ownerid@odata.bind", true)]
    [InlineData("_ownerid_value", false)]
    public async Task ASourceColumnThatNamesTheOwner_IsDeclared_AndRefusesTheRow_OnACreateAndOnAnUpdate(string column, bool holdsAValue)
    {
        var fake = Dataverse();
        fake.Existing("SRC-STORED", FieldMappingFixture.Batch);
        fake.EditByUser("SRC-STORED", "modifiedby", Ref("systemuser", OwnerFixture.LoadingIdentity)); // the load wrote it last
        var registry = Admitting.Over(WithAnAttorney());
        (string, object?) named = (column, holdsAValue ? OwnerFixture.Team(OwnerFixture.OwnerTeam) : null);

        var result = await WriteAsync(fake, registry, Under(Row, named), Under("SRC-STORED", named), Under("SRC-OTHER"));

        result.Rows.Take(2).Should().OnlyContain(r =>
            r.Status == BulkWriteRowStatus.Rejected && r.Code == ServerOwnedColumnRule.BlockedColumnCode
            && r.Column == "ownerid");
        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Created);
        registry.Judged(Row).SuppliedColumns.Should().Contain("ownerid");
        registry.Judged("SRC-STORED").SuppliedColumns.Should().Contain("ownerid");
        registry.Judged("SRC-STORED").Row.Attributes.Keys.Should().NotContain(column);
        fake.WriteCounts.Keys.Should().Equal("SRC-OTHER");
    }

    [Fact]
    public async Task ASourceColumnThatNamesTheOwner_IsNotTheRowsOwner()
    {
        var registry = Admitting.Everything();

        var result = await WriteAsync(Dataverse(), registry,
            Bare(Row, ("ownerid", OwnerFixture.Team(OwnerFixture.OwnerTeam))) with { Owner = null });

        result.Rows[0].Code.Should().Be(BulkWriteCodes.OwnerUnbound);
        registry.Rows.Should().BeEmpty();
    }

    // ── What a recorded chunk was recorded for ────────────────────────────────────────────────────────────────────────

    /// <summary>The hashes are fixed: the etag is over the columns and the owner as <c>ownerid</c>, the chunk's over that etag. A row with
    /// no mapped creator and no owner column adds nothing else, so a chunk recorded for such rows is still the same input.</summary>
    [Fact]
    public async Task ARowWithoutAMappedCreator_KeepsItsHashes_AndACreatorChangesTheChunksOnly()
    {
        var row = Bare(Row, ("sprk_name", "n"));

        var without = await RecordedAsync(row with { MappedCreatorId = null });
        var with = await RecordedAsync(row);
        var another = await RecordedAsync(row with { MappedCreatorId = Guid.NewGuid() });

        without.Should().Be(("91694343024c538d18178e7a3562292540d602bf016226998777d2486e7e3da7", "7824c0fd4397a29b4a61084087c0c44daece6539796215206cd6a8d45af38915"));
        new[] { with.Etag, another.Etag }.Should().OnlyContain(etag => etag == without.Etag);
        new[] { without.Chunk, with.Chunk, another.Chunk }.Should().OnlyHaveUniqueItems();

        static async Task<(string Etag, string Chunk)> RecordedAsync(BulkWriteRow row)
        {
            var fake = Dataverse();
            var ledger = new InMemoryBulkWriteLedger();
            await WriteAsync(fake, Admitting.Everything(), r => r, ledger, ChunkSize, row);
            return ((string)fake.StoredValue(Row, LandingColumns.SourceEtag)!, (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Single().ChunkHash);
        }
    }

    public static TheoryData<string> Corrections() => new() { "the creator is mapped", "the source's owner column is taken out" };

    /// <summary>A refusal is recorded for the input it judged. The corrected row is changed input: the call is refused, and the old
    /// refusal is not reported again for it. The same input is still answered from the ledger.</summary>
    [Theory]
    [MemberData(nameof(Corrections))]
    public async Task ARecordedRefusal_IsNotReplayedForACorrectedRow(string correction)
    {
        var fake = Dataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var corrected = Bare(Row, ("sprk_eventnumber", "LEGACY-1"));
        var (judged, code) = correction == "the creator is mapped"
            ? (corrected with { MappedCreatorId = null }, OwnerCheck.NoSourceCode)
            : (Bare(Row, ("sprk_eventnumber", "LEGACY-1"), ("ownerid", null)), ServerOwnedColumnRule.BlockedColumnCode);
        Task<BulkWriteResult> Load(BulkWriteRow row) => WriteAsync(fake, Admitting.Over(WithAnAttorney()), r => r, ledger, ChunkSize, row);

        (await Load(judged)).Rows[0].Code.Should().Be(code);
        (await Load(judged)).Rows[0].Code.Should().Be(code);
        var act = () => Load(corrected);

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        fake.Calls.Should().BeEmpty();
        (await WriteAsync(fake, Admitting.Over(WithAnAttorney()), corrected)).Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
    }

    // ── The batch that created the row loads it again before its release ──────────────────────────────────────────────

    [Fact]
    public async Task TheWholeSequence_ALaterLoadOfTheBatch_FillsThePersonTheParentGainedSince_OnTheVersionThatWasJudged()
    {
        var fake = Dataverse();
        var world = WithAnAttorney();
        world.Parent[Attorney] = null;
        (await WriteAsync(fake, Admitting.Over(world), Under(Row))).Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
        fake.StoredValue(Row, Attorney).Should().BeNull("the parent names nobody");
        world.Parent[Attorney] = Ref("contact", PersonId);
        var registry = Admitting.Over(world, createdBy: FieldMappingFixture.Batch);

        var again = await WriteAsync(fake, registry, Under(Row));

        again.Rows[0].Status.Should().Be(BulkWriteRowStatus.Updated);
        ((EntityReference)fake.StoredValue(Row, Attorney)!).Id.Should().Be(PersonId);
        var sent = fake.Calls[^1].Requests.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        sent.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        sent.Target.RowVersion.Should().Be(registry.Judged(Row).ConditionalRowVersion).And.Be("1");
    }

    public static TheoryData<string> RefillConditions() => new()
    {
        "which batch created the row is not stated", "another batch created it", "it names a person already", "who loads is not stated",
        "somebody changed it", "somebody changed it between the read and the send",
    };

    [Theory]
    [MemberData(nameof(RefillConditions))]
    public async Task WhenOneConditionFails_TheParentsPersonIsNotWritten(string condition)
    {
        var fake = Dataverse();
        var world = WithAnAttorney();
        world.Parent[Attorney] = null;
        await WriteAsync(fake, Admitting.Over(world), Under(Row));
        world.Parent[Attorney] = Ref("contact", PersonId);
        var held = condition == "it names a person already" ? Ref("contact", FirmId) : null;
        if (held is not null)
            fake.EditByUser(Row, Attorney, held);
        if (condition == "somebody changed it")
            fake.EditByUser(Row, "modifiedby", Ref("systemuser", PersonId));
        if (condition == "somebody changed it between the read and the send")
            fake.AfterKeyedRead = () => fake.EditByUser(Row, "sprk_description", "by hand");
        Guid? creator = condition switch
        {
            "which batch created the row is not stated" => null,
            "another batch created it" => Guid.NewGuid(),
            _ => FieldMappingFixture.Batch,
        };

        var again = await WriteAsync(fake, Admitting.Over(world, creator),
            r => condition == "who loads is not stated" ? r with { LoadingIdentityId = null } : r, Under(Row));

        fake.StoredValue(Row, Attorney).Should().Be(held);
        again.Rows[0].Code.Should().Be(condition switch
        {
            "who loads is not stated" => UnchangedSinceLoadCheck.UndecidedCode,
            "somebody changed it" => UnchangedSinceLoadCheck.ChangedCode,
            "somebody changed it between the read and the send" => BulkWriteCodes.ConcurrentEdit,
            _ => null,
        });
    }

    [Theory]
    [InlineData(ImportBatchStatus.Loaded)]
    [InlineData(ImportBatchStatus.Released)]
    [InlineData(null)]
    public async Task ABatchThatIsNotLoading_OrWhoseStatusIsNotKnown_RefillsNothing(ImportBatchStatus? status)
    {
        var fake = Dataverse(status: status);
        fake.Existing(Row, FieldMappingFixture.Batch);
        var registry = Admitting.Over(WithAnAttorney(), createdBy: FieldMappingFixture.Batch);

        var act = () => WriteAsync(fake, registry, Under(Row));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.ImportBatchNotLoading);
        registry.Contexts.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
    }

    /// <summary>A row of a chunk the ledger holds complete is written once, whatever became of it since.</summary>
    [Fact]
    public async Task ACreatedRowThatIsGone_IsNotCreatedAgain_WhenItsChunkIsRecorded()
    {
        var fake = Dataverse();
        var ledger = new InMemoryBulkWriteLedger();
        await WriteAsync(fake, Admitting.Everything(), r => r, ledger, ChunkSize, Under(Row));
        fake.DeleteByUser(Row);

        var again = await WriteAsync(fake, Admitting.Everything(), r => r, ledger, ChunkSize, Under(Row));

        again.Rows[0].Should().Match<BulkWriteRowResult>(r => r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.LedgerCompleted);
        fake.WriteCounts[Row].Should().Be(1);
    }

    // ── A parent in the same call ─────────────────────────────────────────────────────────────────────────────────────

    private const int ChunkSize = 100;

    /// <summary>Rows between A and C in the order of the chunks, so the parent and its children are in the chunks a test wants.</summary>
    private static IEnumerable<BulkWriteRow> Between(int count) => Enumerable.Range(0, count).Select(i => Bare($"B-{i:D3}"));

    public static TheoryData<string, string, string, int> SelfLookups() => new()
    {
        { Event, EventParent, "A-PARENT", 0 }, { Event, EventParent, "A-PARENT", ChunkSize - 1 }, { Event, EventParent, "Z-PARENT", ChunkSize - 2 },
        { Event, RecordColumnSets.RegardingPairIdColumn, "Z-PARENT", ChunkSize - 2 },
        { Document, "sprk_parentdocument", "A-PARENT", 0 }, { Document, "sprk_canonicaldocument", "Z-PARENT", ChunkSize - 2 },
    };

    /// <summary>The parent is in the children's chunk, in an earlier one, or in a later one.</summary>
    [Theory]
    [MemberData(nameof(SelfLookups))]
    public async Task ARowFiledUnderARowOfTheSameCall_IsRefused_WhicheverChunkHoldsThatRow(string table, string column, string parent, int between)
    {
        var fake = Dataverse(table);
        foreach (var stored in new[] { parent, "C-STORED" })
            fake.Existing(stored, FieldMappingFixture.Batch);
        object ToTheParent() => column == RecordColumnSets.RegardingPairIdColumn ? fake.IdOf(parent).ToString() : Ref(table, fake.IdOf(parent));
        fake.EditByUser("C-STORED", column, ToTheParent());
        var registry = Admitting.Everything();
        var ledger = new InMemoryBulkWriteLedger();

        var result = await WriteAsync(fake, registry, r => r with { Table = table }, ledger, ChunkSize,
            [Bare("C-NEW", (column, ToTheParent())), Bare("C-STORED"), Bare(parent), .. Between(between)]);

        result.Rows.Take(2).Should().OnlyContain(r =>
            r.Status == BulkWriteRowStatus.Rejected && r.Code == "onboarding.parent_in_same_call" && r.Column == column);
        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Updated);
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().HaveCount(1 + between).And.NotContain(["C-NEW", "C-STORED"]);
        fake.WriteCounts.Keys.Should().NotContain(["C-NEW", "C-STORED"]);
        (await ledger.ReadAsync(FieldMappingFixture.Batch, table)).Should().HaveCount(between == 0 ? 0 : 1, "the refusal is about this call, not the row");
    }

    [Fact]
    public async Task AParentThatIsNewInTheCall_IsFoundByTheIdOrTheLandingKeyTheSourceGivesIt()
    {
        var id = Guid.NewGuid();
        EntityReference Key(string system, string source) => new(Event)
        {
            KeyAttributes = { [LandingColumns.SourceSystem] = system, [LandingColumns.SourceId] = source },
        };

        var result = await WriteAsync(Dataverse(), Admitting.Everything(),
            Bare("SRC-P", ("sprk_eventid", id)), Bare("SRC-ID", (EventParent, Ref(Event, id))), Bare("SRC-KEY", (EventParent, Key(Source, "src-p"))),
            Bare("SRC-OTHER", (EventParent, Key("another", "SRC-P"))), Bare("SRC-NOT-HERE", (EventParent, Key(Source, "SRC-X"))));

        result.Rows.Select(r => r.Code).Should().Equal(
            null, BulkWriteCodes.ParentInSameCall, BulkWriteCodes.ParentInSameCall, null, null);
    }

    [Fact]
    public async Task AParentOfAnEarlierCall_OrOfAChunkAlreadyRecorded_IsAccepted()
    {
        var fake = Dataverse();
        await WriteAsync(fake, Admitting.Everything(), Bare("SRC-A"));
        var child = Bare("SRC-B", (EventParent, Ref(Event, fake.IdOf("SRC-A"))));

        (await WriteAsync(fake, Admitting.Everything(), child)).Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);

        var ledger = new InMemoryBulkWriteLedger();
        BulkWriteRow[] both = [Bare("SRC-A"), child with { SourceId = "SRC-C" }, .. Between(ChunkSize - 1).Select(r => r with { SourceId = "SRC-A" + r.SourceId })];
        var first = await WriteAsync(fake, Admitting.Everything(), r => r, ledger, ChunkSize, both);
        first.Rows.Take(2).Select(r => r.Code).Should().Equal(null, BulkWriteCodes.ParentInSameCall);
        var again = await WriteAsync(fake, Admitting.Everything(), r => r, ledger, ChunkSize, both);
        again.Rows.Take(2).Select(r => r.Code).Should().Equal(BulkWriteCodes.LedgerCompleted, null);
        again.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created);
    }

    // ── Builders ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The table, whose rows Dataverse marks as changed last by the loading identity.</summary>
    private static FakeDataverse Dataverse(string table = Event, ImportBatchStatus? status = ImportBatchStatus.Loading) => new()
    {
        EntityName = table,
        ImportBatchStatus = (int?)status,
        SetByDataverse = { ["modifiedby"] = Ref("systemuser", OwnerFixture.LoadingIdentity) },
    };

    /// <summary>An event of the file with a legacy number, filed under the matter, with the owner that was answered for it.</summary>
    private static BulkWriteRow Under(string sourceId, params (string Column, object? Value)[] columns) =>
        Bare(sourceId, [(MatterLookup(Event), Ref(Matter, MatterId)), ("sprk_eventnumber", "LEGACY-" + sourceId), .. columns]);

    private static BulkWriteRow Bare(string sourceId, params (string Column, object? Value)[] columns) =>
        new(sourceId, new Dictionary<string, object?>(columns.Select(c => KeyValuePair.Create(c.Column, c.Value))))
        {
            Owner = OwnerFixture.Team(OwnerFixture.OwnerTeam),
            MappedCreatorId = OwnerFixture.Creator,
        };

    private static Task<BulkWriteResult> WriteAsync(FakeDataverse fake, Admitting registry, params BulkWriteRow[] rows) =>
        WriteAsync(fake, registry, r => r, rows);

    private static Task<BulkWriteResult> WriteAsync(
        FakeDataverse fake, Admitting registry, Func<BulkWriteRequest, BulkWriteRequest> change, params BulkWriteRow[] rows) =>
        WriteAsync(fake, registry, change, new InMemoryBulkWriteLedger(), ChunkSize, rows);

    private static Task<BulkWriteResult> WriteAsync(
        FakeDataverse fake, Admitting registry, Func<BulkWriteRequest, BulkWriteRequest> change, IBulkWriteLedger ledger, int chunkSize,
        params BulkWriteRow[] rows) =>
        new BulkRecordWriter(fake, registry, ledger, Options.Create(new BulkWriterOptions()), NullLogger<BulkRecordWriter>.Instance, fake.Clock)
            .WriteAsync(change(new BulkWriteRequest
            {
                Table = Event,
                Rows = rows,
                Mode = BulkWriteMode.Upsert,
                BatchId = FieldMappingFixture.Batch,
                SourceSystem = Source,
                SourceAsOf = AsOf,
                IdentityProfile = "migration",
                ApproverSystemUserId = Guid.Parse("0a000000-0000-0000-0000-000000000001"),
                LoadingIdentityId = OwnerFixture.LoadingIdentity,
                Options = new BulkWriterOptions { ChunkSize = chunkSize },
            }));

    /// <summary>Admits every table and records what the writer hands in. It passes the rows to the registry of a world, or accepts them
    /// all; and it says which batch created a stored row, which the writer states only from a record of its creates.</summary>
    private sealed class Admitting(IRecordInvariantRegistry? inner, Guid? createdBy) : IRecordInvariantRegistry
    {
        public static Admitting Over(FieldMappingFixture world, Guid? createdBy = null) => new(world.Registry(Event), createdBy);

        public static Admitting Everything() => new(null, null);

        public List<InvariantRow> Rows { get; } = [];

        public List<InvariantWriteContext> Contexts { get; } = [];

        public InvariantRow Judged(string sourceId) => Rows.Single(r => (string)r.Row[LandingColumns.SourceId] == sourceId);

        public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default)
        {
            Rows.AddRange(rows);
            Contexts.Add(context);
            return inner is null
                ? Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => InvariantRowDecision.Accept())])
                : inner.EvaluateAsync(tableLogicalName,
                    [.. rows.Select(r => createdBy is null || r.Operation.StoredRow is null ? r : r with { CreatedByBatchId = createdBy })], context, ct);
        }
    }
}
