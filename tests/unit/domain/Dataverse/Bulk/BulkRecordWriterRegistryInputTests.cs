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

    /// <summary>What the mapping came to is there for the counts of a report. The writer fills from the derived values alone.</summary>
    [Fact]
    public async Task AFillWithoutDerivedValues_WritesNothing()
    {
        var world = WithAnAttorney();
        var fill = (await world.Decide(NewUnderTheMatter(Event))).Fill!;
        fill.Fill.Should().Contain(ClientName, "Acme", "the case holds a value that could be written");
        var fake = Dataverse();

        var result = await WriteAsync(fake, Admitting.Saying(InvariantRowDecision.Accept() with { Fill = fill }), Under(Row));

        result.Rows.Should().ContainSingle(row => row.Status == BulkWriteRowStatus.Created);
        var sent = fake.Calls.Single().Targets.Single();
        sent.Attributes.Keys.Should().NotContain(fill.Fill.Keys);
    }

    [Fact]
    public async Task ARow_IsJudgedWithTheSourcesOwnColumns_AndWhatTheCallerAndTheWriterKnow()
    {
        var fake = Dataverse();
        fake.Existing("SRC-STORED", FieldMappingFixture.Batch);
        var registry = Admitting.Everything();
        (string, object?)[] columns =
            [("sprk_description", "d"), ("sprk_blank", " "), ("sprk_flag", false), (LandingColumns.SourceEtag, "caller-etag")];

        await WriteAsync(fake, registry, Under(Row, columns), Under("SRC-STORED", columns));

        var (created, updated) = (registry.Judged(Row), registry.Judged("SRC-STORED"));
        foreach (var row in new[] { created, updated })
        {
            row.SuppliedColumns.Should().BeEquivalentTo(["sprk_regardingmatter", "sprk_eventnumber", "sprk_description", "sprk_flag"]);
            row.MappedCreatorId.Should().Be(OwnerFixture.Creator);
        }

        created.CreatedByBatchId.Should().BeNull("there is no record yet");
        updated.CreatedByBatchId.Should().Be(FieldMappingFixture.Batch, "its record carries this batch's id, this source and the origin of a load, and the loading identity created it");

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

        var again = await WriteAsync(fake, Admitting.Over(WithAnAttorney()), Under(Row, ("sprk_description", "new in the source")));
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

        without.Should().Be(("91694343024c538d18178e7a3562292540d602bf016226998777d2486e7e3da7", "da8aef544c07710ecd9421b54222b0acede3b3df9eeb9d4d6c027dac437200ea"));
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

    /// <summary>A refusal is recorded for the input it judged. The corrected row is changed input: the call is refused, and the old
    /// refusal is not reported again for it. The same input is still answered from the ledger.</summary>
    [Fact]
    public async Task ARecordedRefusal_IsNotReplayedForACorrectedRow()
    {
        var fake = Dataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var corrected = Bare(Row, ("sprk_eventnumber", "LEGACY-1"));
        var judged = Bare(Row, ("sprk_eventnumber", "LEGACY-1"), ("ownerid", null));
        Task<BulkWriteResult> Load(BulkWriteRow row) => WriteAsync(fake, Admitting.Over(WithAnAttorney()), r => r, ledger, ChunkSize, row);

        (await Load(judged)).Rows[0].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        (await Load(judged)).Rows[0].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        var act = () => Load(corrected);

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        fake.Calls.Should().BeEmpty();
        (await WriteAsync(fake, Admitting.Over(WithAnAttorney()), corrected)).Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
    }

    // ── Which refusals are recorded ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Why the row under the matter is refused, by which code, and what puts it right. The second row names no record.</summary>
    public static TheoryData<string, string> CausesThatPass() => new()
    {
        { "the field-mapping rules could not be read", FieldMappingFromFilingParentCheck.UndecidedCode },
        { "the matter is Secure", FieldMappingFromFilingParentCheck.SourceSecureCode },
        { "who owns the row was not answered", OwnerCheck.UndecidedCode },
        { "no owner was given", OwnerCheck.RefusedCode },
        { "a rule failed", RecordInvariantRegistry.FaultCode },
    };

    /// <summary>One ledger, every registered rule. The chunk is not recorded; once the cause is gone the refused row is created, and the row
    /// that was written the first time is found by its key, holds what the source gives and is not sent again.</summary>
    [Theory]
    [MemberData(nameof(CausesThatPass))]
    public async Task ARefusalThatPasses_IsNotRecorded_AndTheRowIsCreatedOnceItsCauseIsGone(string cause, string code)
    {
        const string free = "SRC-FREE";
        var (fake, ledger, world, healed) = (Dataverse(), new InMemoryBulkWriteLedger(), new MappingWorld(), false);
        world.Facts.Answer = question => healed || !question.Parents.Any() ? OwnerFixture.Answer(question) : cause switch
        {
            "who owns the row was not answered" => OwnerAnswer.Undecided,
            "no owner was given" => OwnerAnswer.Refused("test.no_owner", OwnerFixture.ParentsAtTheEnd(question, null, null)),
            _ => OwnerFixture.Answer(question),
        };
        if (cause == "the field-mapping rules could not be read")
            world.Faults.Add(MappingWorld.RuleRows);
        if (cause == "the matter is Secure")
            world.Facts.Parent["sprk_issecure"] = true;
        var failing = new InvariantEntry(Event, 1, new FailingUnderAMatter(() => cause == "a rule failed" && !healed));
        var registry = Admitting.Over(world.Facts, failing);
        BulkWriteRow[] rows = [Under(Row), Bare(free, ("sprk_eventnumber", "LEGACY-FREE"))];
        Task<BulkWriteResult> Load() => WriteAsync(fake, registry, r => r, ledger, ChunkSize, rows);

        var first = await Load();

        first.Rows.Select(r => (r.Status, r.Code, r.IsLasting)).Should().Equal(
            (BulkWriteRowStatus.Rejected, code, false), (BulkWriteRowStatus.Created, null, false));
        first.Metrics.ChunksIncomplete.Should().Be(1);
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Should().BeEmpty(cause);
        var record = fake.IdOf(free);

        healed = true;
        world.Heal();
        world.Facts.Parent["sprk_issecure"] = false;
        var second = await Load();

        second.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Created, null), (BulkWriteRowStatus.Skipped, BulkWriteCodes.NothingToWrite));
        fake.StoredValue(Row, ClientName).Should().Be("Acme");
        fake.IdOf(free).Should().Be(record);
        fake.Calls.Should().OnlyContain(c => c.Message == "CreateMultiple");
        fake.WriteCounts.Should().BeEquivalentTo(new Dictionary<string, int> { [Row] = 1, [free] = 1 });
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Should().ContainSingle().Which.Unwritten.Should().BeEmpty();

        (await Load()).Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.LedgerCompleted);
        registry.Contexts.Should().HaveCount(2, "the third load is answered from the ledger");
    }

    /// <summary>Who a row was created for, and who loads, are not columns of the source: a corrected call is judged, not refused as changed
    /// input.</summary>
    [Theory]
    [InlineData("the creator is mapped", OwnerCheck.RefusedCode)]
    [InlineData("the loading identity is stated", UnchangedSinceLoadCheck.UndecidedCode)]
    [InlineData("the loading identity is the one that loaded", UnchangedSinceLoadCheck.ChangedCode)]
    public async Task ARefusalForWhatTheCallDidNotState_IsNotRecorded_AndTheCorrectedCallLoadsTheRow(string correction, string code)
    {
        var (fake, ledger, isCreator) = (Dataverse(), new InMemoryBulkWriteLedger(), correction == "the creator is mapped");
        var row = Bare(Row, ("sprk_eventnumber", "LEGACY-1"));
        if (!isCreator)
            await WriteAsync(fake, Admitting.Over(WithAnAttorney()), r => r, ledger, ChunkSize, row);
        Task<BulkWriteResult> Load(bool corrected) => WriteAsync(fake, Admitting.Over(WithAnAttorney()),
            r => (corrected || isCreator ? r : r with { LoadingIdentityId = correction.EndsWith("stated", StringComparison.Ordinal) ? null : Guid.NewGuid() }) with { Round = 1 },
            ledger, ChunkSize,
            corrected || !isCreator ? row : row with { MappedCreatorId = null });

        (await Load(corrected: false)).Rows[0].Should().Match<BulkWriteRowResult>(r => !r.IsLasting && (isCreator
            ? r.Status == BulkWriteRowStatus.Rejected && r.Code == code && r.RefusalCode == null
            : r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.WrittenRowRefused && r.RefusalCode == code));
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event, BulkWritePass.First, 0, 1)).Should().BeEmpty();

        (await Load(corrected: true)).Rows[0].Should().Match<BulkWriteRowResult>(
            r => isCreator ? r.Status == BulkWriteRowStatus.Created : r.Code == BulkWriteCodes.NothingToWrite);
    }

    /// <summary>The source row alone causes it, so it is recorded with its chunk and reported again without a rule being asked.</summary>
    [Fact]
    public async Task ALastingRefusal_IsRecorded_AndReplayedWithoutARegistryCall()
    {
        var (fake, ledger) = (Dataverse(), new InMemoryBulkWriteLedger());
        BulkWriteRow[] rows = [Bare(Row, ("sprk_eventnumber", " ")), Under("SRC-GOOD")];

        var first = await WriteAsync(fake, Admitting.Over(WithAnAttorney()), r => r, ledger, ChunkSize, rows);
        var asked = Admitting.Over(WithAnAttorney());
        var again = await WriteAsync(fake, asked, r => r, ledger, ChunkSize, rows);

        first.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created);
        foreach (var refused in new[] { first.Rows[0], again.Rows[0] })
            (refused.Status, refused.Code, refused.IsLasting).Should().Be((BulkWriteRowStatus.Rejected, RecordNumberCheck.NumberRequiredCode, true));
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Should().ContainSingle().Which.Unwritten.Should().ContainSingle();
        again.Rows[1].Code.Should().Be(BulkWriteCodes.LedgerCompleted);
        asked.Contexts.Should().BeEmpty();
        fake.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task AChunkWithALastingRefusalAndOneThatPasses_IsNotRecorded()
    {
        var (fake, ledger, world) = (Dataverse(), new InMemoryBulkWriteLedger(), new MappingWorld());
        world.Faults.Add(MappingWorld.RuleRows);
        BulkWriteRow[] rows = [Bare("SRC-NO-NUMBER", ("sprk_eventnumber", " ")), Under(Row)];

        var first = await WriteAsync(fake, Admitting.Over(world.Facts), r => r, ledger, ChunkSize, rows);
        first.Rows.Select(r => r.IsLasting).Should().Equal(true, false);
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Should().BeEmpty();
        world.Heal();

        var second = await WriteAsync(fake, Admitting.Over(world.Facts), r => r, ledger, ChunkSize, rows);

        second.Rows.Select(r => r.Code).Should().Equal(RecordNumberCheck.NumberRequiredCode, null);
        second.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created);
        (await ledger.ReadAsync(FieldMappingFixture.Batch, Event)).Should().ContainSingle();
    }

    // ── The batch that created the row loads it again before its release ──────────────────────────────────────────────

    [Fact]
    public async Task TheWholeSequence_ALaterLoadOfTheBatch_FillsThePersonTheParentGainedSince_OnTheVersionThatWasJudged()
    {
        var (fake, ledger) = (Dataverse(), new InMemoryBulkWriteLedger());
        var world = WithAnAttorney();
        world.Parent[Attorney] = null;
        (await WriteAsync(fake, Admitting.Over(world), r => r, ledger, ChunkSize, Under(Row))).Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
        fake.StoredValue(Row, Attorney).Should().BeNull("the parent names nobody");
        world.Parent[Attorney] = Ref("contact", PersonId);
        var registry = Admitting.Over(world);

        var again = await WriteAsync(fake, registry, r => r with { Round = 1 }, ledger, ChunkSize, Under(Row));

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
        var ledger = new InMemoryBulkWriteLedger();
        var world = WithAnAttorney();
        world.Parent[Attorney] = null;
        await WriteAsync(fake, Admitting.Over(world), r => r, ledger, ChunkSize, Under(Row));
        world.Parent[Attorney] = Ref("contact", PersonId);
        var held = condition == "it names a person already" ? Ref("contact", FirmId) : null;
        if (held is not null)
            fake.EditByUser(Row, Attorney, held);
        if (condition == "somebody changed it")
            fake.EditByUser(Row, "modifiedby", Ref("systemuser", PersonId));
        if (condition == "somebody changed it between the read and the send")
            fake.AfterKeyedRead = () => fake.EditByUser(Row, "sprk_description", "by hand");
        Func<Guid?, Guid?>? creator = condition switch
        {
            "which batch created the row is not stated" => _ => null,
            "another batch created it" => _ => Guid.NewGuid(),
            _ => null,
        };

        var again = await WriteAsync(fake, Admitting.Over(world, creator),
            r => (condition == "who loads is not stated" ? r with { LoadingIdentityId = null } : r) with { Round = 1 }, ledger, ChunkSize, Under(Row));

        fake.StoredValue(Row, Attorney).Should().Be(held);
        (again.Rows[0].Code, again.Rows[0].RefusalCode).Should().Be(condition switch
        {
            "who loads is not stated" => (BulkWriteCodes.WrittenRowRefused, UnchangedSinceLoadCheck.UndecidedCode),
            "somebody changed it" => (BulkWriteCodes.WrittenRowRefused, UnchangedSinceLoadCheck.ChangedCode),
            "somebody changed it between the read and the send" => (BulkWriteCodes.ConcurrentEdit, null),
            _ => (BulkWriteCodes.NothingToWrite, null),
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
        var registry = Admitting.Over(WithAnAttorney());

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
        first.Rows.Take(2).Select(r => r.Code).Should().Equal(BulkWriteCodes.NothingToWrite, BulkWriteCodes.ParentInSameCall);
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
                Pass = BulkWritePass.First,
                Level = 0,
                Round = 0,
                ChecksVersion = "checks-1",
                NoTriggerPolicyApplies = true,
                BatchId = FieldMappingFixture.Batch,
                SourceSystem = Source,
                SourceAsOf = AsOf,
                IdentityProfile = "migration",
                ApproverSystemUserId = Guid.Parse("0a000000-0000-0000-0000-000000000001"),
                LoadingIdentityId = OwnerFixture.LoadingIdentity,
                Options = new BulkWriterOptions { ChunkSize = chunkSize },
            }));

    /// <summary>Admits every table and records what the writer hands in. It passes the rows to the registry of a world, or accepts them
    /// all; and it can say in the writer's place which batch created a stored row.</summary>
    private sealed class Admitting(IRecordInvariantRegistry? inner, Func<Guid?, Guid?>? createdBy) : IRecordInvariantRegistry
    {
        public static Admitting Over(FieldMappingFixture world, Func<Guid?, Guid?>? createdBy = null) => new(world.Registry(Event), createdBy);

        public static Admitting Over(FieldMappingFixture world, InvariantEntry extra) => new(world.Registry(Event, extra), null);

        public static Admitting Everything() => new(null, null);

        /// <summary>Gives every row this decision.</summary>
        public static Admitting Saying(InvariantRowDecision decision) => new(null, null) { Decision = decision };

        private InvariantRowDecision Decision { get; init; } = InvariantRowDecision.Accept();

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
                ? Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(_ => Decision)])
                : inner.EvaluateAsync(tableLogicalName,
                    [.. rows.Select(r => createdBy is null || r.Operation.StoredRow is null ? r : r with { CreatedByBatchId = createdBy(r.CreatedByBatchId) })], context, ct);
        }
    }

    /// <summary>A rule that fails on a row filed under a matter while it is told to.</summary>
    private sealed class FailingUnderAMatter(Func<bool> fails) : IRowCheck
    {
        public string Name => "fails";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            fails() && row.GetMergedValue(MatterLookup(Event)) is not null ? throw new InvalidOperationException("Test.") : CheckResult.Accept;
    }
}
