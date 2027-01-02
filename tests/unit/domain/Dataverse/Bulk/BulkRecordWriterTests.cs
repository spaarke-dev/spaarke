using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

/// <summary>
/// Domain tests for <see cref="BulkRecordWriter"/> (spaarke-data-onboarding-r1 task 014, FR-14; registry contract rev. 4.1):
/// admit the table through the registry, read every chunk by key and classify each row as Create or Update(storedRow), validate
/// through the invariant registry, then write over the task 013 primitives (Create: <c>CreateMultiple</c>; Update:
/// <c>ExecuteMultiple</c> of row-version-checked <c>UpdateRequest</c>s), with the DOP gate, Retry-After, split-and-retry, the
/// ledger and the landing stamps. Plus the affinity-cookie switch on <see cref="DataverseServiceClientImpl"/>.
///
/// <para>The Dataverse side is a hand-written fake <see cref="IGenericEntityService"/> that models a table with the landing
/// alternate key, row versions and the batch lookup (a create of an existing key faults as a duplicate key, an update with a stale
/// row version faults as a version mismatch) and injects rollbacks, row faults, throttles, an unsupported message, lost replies, a
/// failing keyed read, an edit between the keyed read and the send, and a mid-run stop. No <c>ServiceClient</c> mock (ADR-038
/// B2). Time is a <see cref="FakeTimeProvider"/>; no test sleeps.</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class BulkRecordWriterTests
{
    private const string Table = "sprk_matter";
    private const string SourceSystem = "legacy-test";
    private const string Secret = "COLVALUE-SECRET";

    private static readonly Guid BatchId = Guid.Parse("0b000000-0000-0000-0000-000000000014");
    private static readonly Guid OtherBatchId = Guid.Parse("0b000000-0000-0000-0000-0000000000ff");
    private static readonly Guid Approver = Guid.Parse("0a000000-0000-0000-0000-000000000001");
    private static readonly Guid OwnerTeam = Guid.Parse("07000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset AsOf = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------------------------------------------------------------------
    // Chunking, landing stamps, the two builders
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_1200Rows_ReadsEachChunkByKeyThenCreatesNewRowsAndUpdatesThisBatchsRow()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00007");
        var writer = NewWriter(fake);

        var result = await writer.WriteAsync(Request(Rows(1200)));

        fake.KeyedReads.Should().HaveCount(3, "one mandatory keyed read per chunk, before the registry");
        fake.Calls.Select(c => (c.Message, c.Targets.Count)).Should().Equal(
            ("CreateMultiple", 499), ("ExecuteMultiple", 1), ("CreateMultiple", 500), ("CreateMultiple", 200));
        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created || r.Status == BulkWriteRowStatus.Updated);
        result.UpdatedCount.Should().Be(1);
        result.CreatedCount.Should().Be(1199);
        result.Metrics.KeyedReads.Should().Be(3);

        foreach (var entity in fake.Calls.SelectMany(c => c.Targets))
        {
            entity[LandingColumns.SourceSystem].Should().Be(SourceSystem);
            ((string)entity[LandingColumns.SourceId]).Should().StartWith("SRC-");
            ((string)entity[LandingColumns.SourceEtag]).Should().MatchRegex("^[0-9a-f]{64}$");
            entity[LandingColumns.SourceAsOf].Should().Be(AsOf.UtcDateTime);
            if ((string)entity[LandingColumns.SourceId] == "SRC-00007")
            {
                entity.Contains(LandingColumns.Source).Should().BeFalse("an update never writes the origin");
                entity.Contains(LandingColumns.ImportBatch).Should().BeFalse("only a create puts the batch's id on a record");
            }
            else
            {
                entity[LandingColumns.ImportBatch].Should().BeEquivalentTo(new EntityReference(LandingColumns.ImportBatchTable, BatchId));
                entity[LandingColumns.Source].Should().BeEquivalentTo(new OptionSetValue(LandingColumns.SourceMigrationValue));
            }
        }
    }

    [Fact]
    public async Task WriteAsync_CreateTarget_BindsTheOwnerItWasHanded_UpdateTargetNeverCarriesAnOwner()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001");
        var otherTeam = new EntityReference("team", Guid.Parse("07000000-0000-0000-0000-0000000000aa"));
        var rows = Rows(2);
        rows[1] = rows[1] with { Owner = otherTeam };

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        var create = fake.Calls.Single(c => c.Message == "CreateMultiple").Targets.Single();
        create["ownerid"].Should().BeEquivalentTo(new EntityReference("team", OwnerTeam), "the seam binds the owner as given");
        var update = (UpdateRequest)fake.Calls.Single(c => c.Message == "ExecuteMultiple").Requests.Single();
        update.Target.Contains("ownerid").Should().BeFalse("a load never re-owns an existing record (contract §2.7)");
        update.Target.Id.Should().Be(fake.IdOf("SRC-00001"));
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().Be("1");
        result.Rows.Select(r => r.Status).Should().Equal(BulkWriteRowStatus.Created, BulkWriteRowStatus.Updated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_CreateRowWithoutAnOwnerBind_RejectedOwnerUnboundAndNeverSentOrEvaluated(bool emptyId)
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake);
        var unbound = new Dictionary<string, object?> { ["sprk_name"] = "x" };
        var owner = emptyId ? new EntityReference("team", Guid.Empty) : null;
        var rows = Rows(2).Append(new BulkWriteRow("SRC-UNOWNED", unbound) { Owner = owner }).ToList();

        var result = await NewWriter(fake, registry).WriteAsync(Request(rows));

        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[2].Code.Should().Be(BulkWriteCodes.OwnerUnbound);
        result.Rows[2].Column.Should().Be("ownerid");
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain("SRC-UNOWNED");
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().NotContain("SRC-UNOWNED");
        result.CreatedCount.Should().Be(2);
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("account")]
    [InlineData("systemuser")]
    public async Task WriteAsync_CreateRowOwnedByAnythingButATeam_RejectedOwnerUnboundAndNeverSentOrEvaluated(string ownerTable)
    {
        // uac-r2 review round 1 item 4: a real id of another table. A load writes no row a person owns.
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake);
        var notATeam = new EntityReference(ownerTable, Guid.Parse("0c000000-0000-0000-0000-000000000001"));
        var rows = Rows(1).Append(new BulkWriteRow("SRC-NOTATEAM", Values("x")) { Owner = notATeam }).ToList();

        var result = await NewWriter(fake, registry).WriteAsync(Request(rows));

        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[1].Code.Should().Be(BulkWriteCodes.OwnerUnbound);
        result.Rows[1].Column.Should().Be("ownerid");
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain("SRC-NOTATEAM");
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().NotContain("SRC-NOTATEAM");
        result.CreatedCount.Should().Be(1);
    }

    [Fact]
    public async Task WriteAsync_RegistryMutatesTheOwnerOnItsTarget_SendStillCarriesTheCapturedOwner()
    {
        // uac-r2 review round 1 item 2. Chosen behaviour: the send binds the owner captured at classification, so the stub's
        // mutation of ITS copy changes nothing. Rejecting instead would need the writer to diff every object it handed out; the
        // registry has no owner channel (a derived ownerid is refused), so a mutation is not a decision and is simply not read.
        var fake = new FakeDataverse();
        var hijack = Guid.Parse("0d000000-0000-0000-0000-0000000000bb");
        var registry = new FakeRegistry(fake)
        {
            OnEvaluate = row =>
            {
                if (row.Row.Contains("ownerid") && row.Row["ownerid"] is EntityReference owner)
                {
                    owner.Id = hijack;
                    owner.LogicalName = "systemuser";
                }
            },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(3)));

        result.CreatedCount.Should().Be(3);
        registry.Rows.Should().HaveCount(3).And.OnlyContain(r => ((EntityReference)r.Row["ownerid"]).Id == hijack, "the stub did mutate its copy");
        var sent = fake.Calls.SelectMany(c => c.Targets).ToList();
        sent.Should().HaveCount(3);
        sent.Select(e => (EntityReference)e["ownerid"]).Should().OnlyContain(o => o.Id == OwnerTeam && o.LogicalName == "team",
            "nothing is sent under the owner the registry wrote onto its copy");
        sent.Should().OnlyContain(e => registry.Rows.All(r => !ReferenceEquals(r.Row["ownerid"], e["ownerid"])),
            "every build binds a new reference");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_RegistryMutatesALookupAndAChoiceInPlace_SendStillCarriesTheOriginalValues(bool update)
    {
        // uac-r2 round 2 (A): every build deep-copies the payload, so what is sent shares no object with what the registry saw.
        var fake = new FakeDataverse();
        if (update)
        {
            fake.Existing("SRC-00000");
        }

        var matter = Guid.Parse("0f000000-0000-0000-0000-000000000001");
        var hijack = Guid.Parse("0f000000-0000-0000-0000-0000000000cc");
        var values = Values("x");
        values["sprk_matter"] = new EntityReference("sprk_matter", matter);
        values["sprk_status"] = new OptionSetValue(1);
        values["sprk_fee"] = new Money(10m);
        values["sprk_tags"] = new OptionSetValueCollection { new OptionSetValue(7) };
        var registry = new FakeRegistry(fake)
        {
            OnEvaluate = row =>
            {
                ((EntityReference)row.Row["sprk_matter"]).Id = hijack;
                ((EntityReference)row.Row["sprk_matter"]).LogicalName = "sprk_project";
                ((OptionSetValue)row.Row["sprk_status"]).Value = 99;
                ((Money)row.Row["sprk_fee"]).Value = 99m;
                ((OptionSetValueCollection)row.Row["sprk_tags"])[0].Value = 99;
            },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request([Owned("SRC-00000", values)]));

        result.Rows.Single().Status.Should().Be(update ? BulkWriteRowStatus.Updated : BulkWriteRowStatus.Created);
        ((EntityReference)registry.Rows.Single().Row["sprk_matter"]).Id.Should().Be(hijack, "the stub did mutate its copy");
        var sent = fake.Calls.SelectMany(c => c.Targets).Single();
        ((EntityReference)sent["sprk_matter"]).Should().BeEquivalentTo(new EntityReference("sprk_matter", matter));
        ((OptionSetValue)sent["sprk_status"]).Value.Should().Be(1);
        ((Money)sent["sprk_fee"]).Value.Should().Be(10m);
        ((OptionSetValueCollection)sent["sprk_tags"]).Single().Value.Should().Be(7);
        foreach (var column in new[] { "sprk_matter", "sprk_status", "sprk_fee", "sprk_tags" })
        {
            ReferenceEquals(sent[column], registry.Rows.Single().Row[column]).Should().BeFalse($"{column} is a copy, not the registry's object");
            ReferenceEquals(sent[column], values[column]).Should().BeFalse($"{column} is a copy, not the caller's object");
        }
    }

    [Fact]
    public async Task WriteAsync_RegistryDerivesAValueOfAnUnsupportedType_RowRejectedNeverSent()
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { ["sprk_parties"] = new EntityCollection() } };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.ValueUnsupported);
        result.Rows.Single().Column.Should().Be("sprk_parties");
        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("owningbusinessunit", false)]
    [InlineData("owningbusinessunit", true)]
    [InlineData("OwningBusinessUnit", false)]
    [InlineData("OwningBusinessUnit", true)]
    [InlineData("owningteam", false)]
    [InlineData("owningteam", true)]
    [InlineData("OWNINGTEAM", false)]
    [InlineData("OWNINGTEAM", true)]
    [InlineData("owninguser", false)]
    [InlineData("owninguser", true)]
    [InlineData("OwningUser", false)]
    [InlineData("OwningUser", true)]
    [InlineData("sprk_securitybu", false)]
    [InlineData("sprk_securitybu", true)]
    [InlineData("Sprk_SecurityBU", false)]
    [InlineData("Sprk_SecurityBU", true)]
    public async Task WriteAsync_CallerNamesAnOwnershipColumn_RowRejectedNeverEvaluatedOrSent(string column, bool update)
    {
        // uac-r2 review round 1 item 1: rejected, not silently stripped, on a Create and on an Update.
        var fake = new FakeDataverse();
        if (update)
        {
            fake.Existing("SRC-BU");
        }

        var registry = new FakeRegistry(fake);
        var values = Values("x");
        values[column] = new EntityReference("businessunit", Guid.Parse("0e000000-0000-0000-0000-000000000001"));
        var rows = Rows(1).Append(Owned("SRC-BU", values)).ToList();

        var result = await NewWriter(fake, registry).WriteAsync(Request(rows));

        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[1].Code.Should().Be(BulkWriteCodes.OwnershipColumnRefused);
        result.Rows[1].Column.Should().Be(column);
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain("SRC-BU");
        var ownership = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "owningbusinessunit", "owningteam", "owninguser", "sprk_securitybu" };
        fake.Calls.SelectMany(c => c.Targets).Should().OnlyContain(e => e.Attributes.Keys.All(k => !ownership.Contains(k)));
        fake.WriteCounts.Should().NotContainKey("SRC-BU");
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().NotContain("SRC-BU");
        result.CreatedCount.Should().Be(1, "the other row is still written");
    }

    [Fact]
    public async Task WriteAsync_CallerNamesAnOwnershipColumnWithANullValue_StillRejected()
    {
        var fake = new FakeDataverse();
        var values = Values("x");
        values["owningbusinessunit"] = null;

        var result = await NewWriter(fake).WriteAsync(Request([Owned("SRC-NULLBU", values)]));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.OwnershipColumnRefused, "naming the column at all is a mapping error");
        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("owningbusinessunit", false)]
    [InlineData("owningbusinessunit", true)]
    [InlineData("OwningBusinessUnit", false)]
    [InlineData("OwningBusinessUnit", true)]
    [InlineData("owningteam", false)]
    [InlineData("owningteam", true)]
    [InlineData("OwningTeam", false)]
    [InlineData("OwningTeam", true)]
    [InlineData("owninguser", false)]
    [InlineData("owninguser", true)]
    [InlineData("OWNINGUSER", false)]
    [InlineData("OWNINGUSER", true)]
    [InlineData("sprk_securitybu", false)]
    [InlineData("sprk_securitybu", true)]
    [InlineData("SPRK_SECURITYBU", false)]
    [InlineData("SPRK_SECURITYBU", true)]
    public async Task WriteAsync_RegistryDerivesAnOwnershipColumn_RowRejectedNeverSent(string column, bool update)
    {
        var fake = new FakeDataverse();
        if (update)
        {
            fake.Existing("SRC-00000");
        }

        var registry = new FakeRegistry(fake)
        {
            Derive = new Dictionary<string, object?> { [column] = new EntityReference("businessunit", Guid.Parse("0e000000-0000-0000-0000-000000000002")) },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows.Single().Code.Should().Be(BulkWriteCodes.OwnershipColumnRefused);
        result.Rows.Single().Column.Should().Be(column);
        registry.Rows.Single().Operation.Kind.Should().Be(update ? InvariantOperationKind.Update : InvariantOperationKind.Create);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_UpdateOfAnUnownedPayload_IsStillSentWithoutAnOwner()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-1");

        var result = await NewWriter(fake).WriteAsync(Request([new BulkWriteRow("SRC-1", new Dictionary<string, object?> { ["sprk_name"] = "n" })]));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated, "the Update builder needs no owner: it never sets one");
    }

    [Fact]
    public async Task WriteAsync_NullAndBlankCallerValues_AreOmittedFromCreateAndUpdatePayloads()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-2", new Dictionary<string, object?> { ["sprk_description"] = "stored text" });
        var values = new Dictionary<string, object?>
        {
            ["sprk_name"] = "n",
            ["sprk_description"] = null,
            ["sprk_note"] = "   ",
            ["sprk_reference"] = null,
        };

        await NewWriter(fake).WriteAsync(Request([Owned("SRC-1", values), Owned("SRC-2", values)]));

        var sent = fake.Calls.SelectMany(c => c.Targets).ToList();
        sent.Should().HaveCount(2);
        sent.Should().OnlyContain(e => !e.Contains("sprk_description") && !e.Contains("sprk_note") && !e.Contains("sprk_reference"),
            "FR-02: a null is 'not supplied', so it is omitted, never sent as a clear");
        fake.StoredValue("SRC-2", "sprk_description").Should().Be("stored text", "an Update never clears a stored value");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WriteAsync_RegistryDerivesANullOrBlank_IsOmittedFromCreateAndUpdatePayloads(string? blank)
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001");
        var registry = new FakeRegistry(fake)
        {
            Derive = new Dictionary<string, object?> { ["sprk_derivedblank"] = blank, ["sprk_derived"] = "value" },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(2)));

        result.Rows.Select(r => r.Status).Should().Equal(BulkWriteRowStatus.Created, BulkWriteRowStatus.Updated);
        var sent = fake.Calls.SelectMany(c => c.Targets).ToList();
        sent.Should().HaveCount(2).And.OnlyContain(
            e => !e.Contains("sprk_derivedblank") && (string)e["sprk_derived"] == "value",
            "FR-02: a load never clears a stored value, whoever proposes the blank");
    }

    [Fact]
    public async Task WriteAsync_TableWithoutSourceColumn_DoesNotStampSource()
    {
        var fake = new FakeDataverse();
        fake.Columns.Remove(LandingColumns.Source);

        await NewWriter(fake).WriteAsync(Request(Rows(3)));

        fake.Calls.SelectMany(c => c.Targets).Should().OnlyContain(e => !e.Contains(LandingColumns.Source));
    }

    [Fact]
    public async Task WriteAsync_SourceColumnWithoutMigrationOption_RefusedBeforeAnySend()
    {
        var fake = new FakeDataverse();
        fake.Columns[LandingColumns.Source] = SourceColumn(0, 1, 2, 3);

        var act = () => NewWriter(fake).WriteAsync(Request(Rows(3)));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.SourceOptionMissing);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_ImportBatchRowMissing_RefusedBeforeAnySendAndNothingRecorded()
    {
        var fake = new FakeDataverse { ImportBatchExists = false };
        var ledger = new InMemoryBulkWriteLedger();

        var act = () => NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(3)));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.ImportBatchMissing);
        fake.Calls.Should().BeEmpty();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty("a missing batch row must not poison the ledger");
    }

    // 036c item (i): rows land only on a Loading batch.
    [Theory]
    [InlineData(null)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Draft)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Staged)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Validated)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Approved)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Loaded)]
    [InlineData((int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Failed)]
    public async Task WriteAsync_ImportBatchNotLoading_RefusedBeforeAnySendAndNothingRecorded(int? status)
    {
        var fake = new FakeDataverse { ImportBatchStatus = status };
        var ledger = new InMemoryBulkWriteLedger();

        var act = () => NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(3)));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.ImportBatchNotLoading);
        fake.Calls.Should().BeEmpty();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_ImportBatchLoading_IsWritten()
    {
        var fake = new FakeDataverse { ImportBatchStatus = (int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Loading };

        await NewWriter(fake).WriteAsync(Request(Rows(3)));

        fake.Calls.Should().NotBeEmpty("a Loading batch admits its rows");
    }

    [Fact]
    public async Task WriteAsync_DefaultSourceAsOf_RefusedBeforeAnyIo()
    {
        var fake = new FakeDataverse();

        var act = () => NewWriter(fake).WriteAsync(Request(Rows(2)) with { SourceAsOf = default });

        (await act.Should().ThrowAsync<ArgumentException>()).WithMessage("*SourceAsOf*");
        fake.Calls.Should().BeEmpty();
        fake.MetadataCalls.Should().Be(0);
        fake.KeyedReads.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Keyed read, landing-key ownership, optimistic concurrency (contract §2.1 rev. 4, §2.7)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_RegistrySeesEachRowsOperation_CreateOrUpdateWithTheStoredRow()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001");
        var registry = new FakeRegistry(fake);

        await NewWriter(fake, registry).WriteAsync(Request(Rows(3)));

        registry.Rows.Select(r => r.Operation.Kind).Should().Equal(
            InvariantOperationKind.Create, InvariantOperationKind.Update, InvariantOperationKind.Create);
        var update = registry.Rows[1];
        update.Operation.StoredRow!.Id.Should().Be(fake.IdOf("SRC-00001"));
        update.Row.Contains("ownerid").Should().BeFalse();
        registry.Rows[0].Row["ownerid"].Should().BeEquivalentTo(new EntityReference("team", OwnerTeam));
    }

    [Fact]
    public async Task WriteAsync_NoSecuredColumn_AnAbsentStoredColumnIsKnownEmpty_AndNoGrantIsRead()
    {
        var fake = new FakeDataverse { PermissionReadFails = true };
        fake.Existing("SRC-00000");
        var registry = new FakeRegistry(fake);

        await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        registry.Rows.Single().Operation.ReadStored("sprk_description").State.Should().Be(StoredValueState.KnownEmpty);
    }

    [Theory]
    [InlineData(true, null, StoredValueState.Unread)]
    [InlineData(null, null, StoredValueState.Unread)] // the metadata does not say whether it is secured
    [InlineData(true, "other table", StoredValueState.Unread)]
    [InlineData(true, "own", StoredValueState.KnownEmpty)]
    [InlineData(true, "team", StoredValueState.KnownEmpty)]
    [InlineData(false, null, StoredValueState.KnownEmpty)]
    public async Task WriteAsync_AnAbsentSecuredColumn_IsKnownEmptyOnlyWhenAProfileGrantsRead(
        bool? secured, string? grant, StoredValueState expected)
    {
        var fake = new FakeDataverse { SecuredGrant = grant };
        fake.Columns["sprk_pair"] = new("sprk_pair", "String", true, secured, 100);
        fake.Existing("SRC-00000");
        var registry = new FakeRegistry(fake);

        await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        var operation = registry.Rows.Single().Operation;
        operation.ReadStored("sprk_pair").State.Should().Be(expected);
        operation.ReadStored("sprk_name").State.Should().Be(StoredValueState.KnownEmpty, "an unsecured column was read");
    }

    [Fact]
    public async Task WriteAsync_TheGrantsCannotBeRead_RefusedBeforeAnySendAndNothingRecorded()
    {
        var fake = new FakeDataverse { PermissionReadFails = true };
        fake.Columns["sprk_pair"] = new("sprk_pair", "String", true, true, 100);
        var ledger = new Mock<IBulkWriteLedger>();
        ledger.Setup(l => l.ReadAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<BulkWritePass>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        ledger.Setup(l => l.ReadCreatedAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var act = () => NewWriter(fake, ledger: ledger.Object).WriteAsync(Request(Rows(1)));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.SecuredColumnReadUnknown);
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
        ledger.Verify(
            l => l.MarkStartedAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<BulkWritePass>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, BulkWriteRowStatus.Rejected)]
    [InlineData("own", BulkWriteRowStatus.Updated)]
    public async Task WriteAsync_RegistryDerivesASecuredColumnOnUpdate_NeverOverAValueItCannotSee(string? grant, BulkWriteRowStatus expected)
    {
        var fake = new FakeDataverse { SecuredGrant = grant };
        fake.Columns["sprk_pair"] = new("sprk_pair", "String", true, true, 100);
        fake.Existing("SRC-00000");
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { ["sprk_pair"] = "derived" } };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Status.Should().Be(expected);
        fake.Calls.Should().HaveCount(expected == BulkWriteRowStatus.Updated ? 1 : 0);
    }

    [Fact]
    public async Task WriteAsync_StoredRowOfAnotherBatch_RejectedAndNeverOverwritten()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001", batch: OtherBatchId);
        fake.Existing("SRC-00002", batch: null);

        var result = await NewWriter(fake).WriteAsync(Request(Rows(3)));

        result.Rows[1].Code.Should().Be(BulkWriteCodes.RowOwnedByOtherBatch);
        result.Rows[2].Code.Should().Be(BulkWriteCodes.RowOwnedByOtherBatch, "a row no batch wrote is not this batch's either");
        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Rejected);
        fake.Calls.SelectMany(c => c.Keys).Should().Equal("SRC-00000");
        fake.WriteCounts.Should().NotContainKey("SRC-00001").And.NotContainKey("SRC-00002");
    }

    /// <summary>The owner is handed to the writer and the stored row belongs to another load: neither is a value of the source row.</summary>
    [Fact]
    public async Task WriteAsync_RefusalOfTheWritersOwnThatTheSourceRowDoesNotCause_IsNotRecordedAndTheRowIsLoadedOncePutRight()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001", batch: OtherBatchId);
        var ledger = new InMemoryBulkWriteLedger();
        var rows = Rows(3);

        var first = await NewWriter(fake, ledger: ledger).WriteAsync(Request([rows[0] with { Owner = null }, rows[1], rows[2]]));

        first.Rows.Select(r => (r.Code, r.IsLasting)).Should().Equal(
            (BulkWriteCodes.OwnerUnbound, false), (BulkWriteCodes.RowOwnedByOtherBatch, false), (null, false));
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();

        fake.DeleteByUser("SRC-00001");
        var second = await NewWriter(fake, ledger: ledger).WriteAsync(Request(rows));

        second.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Created, null), (BulkWriteRowStatus.Created, null), (BulkWriteRowStatus.Skipped, BulkWriteCodes.NothingToWrite));
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    [Fact]
    public async Task WriteAsync_RowRefusedForItsOwnKeyOrColumnsBeforeItIsInAChunk_IsRefusedForGood()
    {
        var result = await NewWriter(new FakeDataverse()).WriteAsync(Request(
        [
            Owned(" ", Values("n")),
            Owned("SRC-A", new Dictionary<string, object?> { ["owningteam"] = OwnerTeam }),
            Owned("SRC-B", new Dictionary<string, object?> { ["sprk_name"] = new object() }),
        ]));

        result.Rows.Select(r => (r.Code, r.IsLasting)).Should().Equal(
            (BulkWriteCodes.SourceIdInvalid, true), (BulkWriteCodes.OwnershipColumnRefused, true), (BulkWriteCodes.ValueUnsupported, true));
    }

    [Fact]
    public async Task WriteAsync_StoredRowChangesAfterTheKeyedRead_RejectedConcurrentEditNothingWrittenAndRereadNextRun()
    {
        // uac-r2's required seed (contract §2.7): the stored row changes between the keyed read and the send.
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001", new Dictionary<string, object?> { ["sprk_name"] = "user's edit" });
        fake.AfterKeyedRead = () => fake.EditByUser("SRC-00001", "sprk_name", "user's later edit");
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(3));

        var first = await writer.WriteAsync(request);

        first.Rows[1].Status.Should().Be(BulkWriteRowStatus.Rejected);
        first.Rows[1].Code.Should().Be(BulkWriteCodes.ConcurrentEdit);
        fake.WriteCounts.Should().NotContainKey("SRC-00001", "nothing is written on a version conflict");
        fake.StoredValue("SRC-00001", "sprk_name").Should().Be("user's later edit");
        fake.Calls.Count(c => c.Message == "ExecuteMultiple").Should().Be(1, "a conflict is never retried blindly");
        first.Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty("the chunk is read again by the next run, not replayed");

        fake.AfterKeyedRead = null;
        var second = await writer.WriteAsync(request);

        second.Rows[1].Status.Should().Be(BulkWriteRowStatus.Updated, "the next run reads the fresh row version");
        second.Rows[0].Code.Should().Be(BulkWriteCodes.NothingToWrite, "the row the first run created holds what the source gives");
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    [Fact]
    public async Task WriteAsync_KeyedReadFails_EveryRowUndecidedNothingSentChunkNotRecorded()
    {
        var fake = new FakeDataverse { KeyedReadFailures = 1 };
        var registry = new FakeRegistry(fake);
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, registry, ledger);

        var first = await writer.WriteAsync(Request(Rows(3)));
        var second = await writer.WriteAsync(Request(Rows(3)));

        first.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Rejected && r.Code == BulkWriteCodes.OperationUndecided);
        first.Metrics.ChunksIncomplete.Should().Be(1);
        registry.EvaluateCalls.Should().HaveCount(1, "an undecided row never reaches the registry; only the second run's rows do");
        second.CreatedCount.Should().Be(3);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    [Fact]
    public async Task WriteAsync_TwoStoredRowsHoldOneKey_RowUndecided()
    {
        var fake = new FakeDataverse();
        fake.DuplicateStored("SRC-00001");

        var result = await NewWriter(fake).WriteAsync(Request(Rows(2)));

        result.Rows[1].Code.Should().Be(BulkWriteCodes.OperationUndecided);
        result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Ledger and resume
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_StoppedAfterChunk2Of5AndRestarted_SendsChunks3To5OnceWithNoGapsOrDuplicates()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(500), chunkSize: 100);
        using var stop = new CancellationTokenSource();
        fake.StopOnCall = 3;
        fake.Stop = stop.Cancel;

        var killed = () => writer.WriteAsync(request, stop.Token);
        await killed.Should().ThrowAsync<OperationCanceledException>();

        fake.StopOnCall = null;
        var firstRunKeys = fake.Calls.Take(2).SelectMany(c => c.Keys).ToList();
        fake.Calls.Clear();

        var result = await writer.WriteAsync(request);

        fake.Calls.Should().HaveCount(3, "chunks 3-5 are sent once each");
        fake.Calls.SelectMany(c => c.Keys).Should().NotIntersectWith(firstRunKeys, "chunks 1-2 are not resent");
        fake.WriteCounts.Keys.Should().BeEquivalentTo(request.Rows.Select(r => r.SourceId));
        fake.WriteCounts.Values.Should().OnlyContain(n => n == 1);
        result.Rows.Count(r => r.Code == BulkWriteCodes.LedgerCompleted).Should().Be(200);
        result.CreatedCount.Should().Be(300);
    }

    [Fact]
    public async Task WriteAsync_EveryChunkCompleteInLedger_SendsNoRequestAndChangesNothing()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(1200));
        await writer.WriteAsync(request);
        fake.Calls.Clear();
        fake.KeyedReads.Clear();
        fake.MetadataCalls = 0;

        var rerun = await writer.WriteAsync(request);

        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
        fake.MetadataCalls.Should().Be(0);
        rerun.ChangedCount.Should().Be(0);
        rerun.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.LedgerCompleted);
        rerun.Metrics.ChunksSkippedFromLedger.Should().Be(3);
    }

    [Fact]
    public async Task WriteAsync_LedgerChunkHashDiffers_FailsWithLedgerInputMismatchAndSendsNothing()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        await ledger.RecordAsync(new BulkWriteLedgerEntry(BatchId, Table, BulkWritePass.First, 0, 0, "c000000", new string('0', 64), "checks-1", 100, 100, 0, []) { DontMonitorStamped = 0 });

        var act = () => NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(300), chunkSize: 100));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        fake.Calls.Should().BeEmpty();
        fake.MetadataCalls.Should().Be(0);
    }

    [Fact]
    public async Task WriteAsync_ChangedRowContentForARecordedChunk_FailsWithLedgerInputMismatch()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        await writer.WriteAsync(Request(Rows(100), chunkSize: 100));
        fake.Calls.Clear();
        var changed = Rows(100).Select((r, i) => i == 5 ? r with { Attributes = Values("changed") } : r).ToList();

        var act = () => writer.WriteAsync(Request(changed, chunkSize: 100));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_ResumedRun_ReadsTheRemainingChunksByKeyAndCreatesThem()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        using var stop = new CancellationTokenSource();
        fake.StopOnCall = 2;
        fake.Stop = stop.Cancel;
        var request = Request(Rows(300), mode: BulkWriteMode.Create, chunkSize: 100);
        await ((Func<Task>)(() => writer.WriteAsync(request, stop.Token))).Should().ThrowAsync<OperationCanceledException>();
        fake.StopOnCall = null;
        fake.Calls.Clear();

        var rerun = await writer.WriteAsync(request);

        fake.Calls.Should().HaveCount(2).And.OnlyContain(c => c.Message == "CreateMultiple");
        rerun.CreatedCount.Should().Be(200);
        fake.WriteCounts.Values.Should().OnlyContain(n => n == 1);
    }

    [Fact]
    public async Task WriteAsync_RunStoppedAfterItsCreateLandedButBeforeItWasRecorded_RerunUpdatesByVersionAndDuplicatesNothing()
    {
        var fake = new FakeDataverse();
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        using var stop = new CancellationTokenSource();
        fake.StopOnCall = 1;
        fake.Stop = stop.Cancel;
        var request = Request(Rows(100), mode: BulkWriteMode.Create, chunkSize: 100);
        await ((Func<Task>)(() => writer.WriteAsync(request, stop.Token))).Should().ThrowAsync<OperationCanceledException>();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty("the stop came before any chunk was recorded");
        foreach (var row in request.Rows)
        {
            fake.Existing(row.SourceId!); // the stopped create had reached Dataverse
        }

        fake.StopOnCall = null;
        fake.Calls.Clear();

        var rerun = await writer.WriteAsync(request);

        fake.Calls.Should().ContainSingle().Which.Message.Should().Be("ExecuteMultiple");
        fake.Calls.Single().Requests.Should().OnlyContain(r => r is UpdateRequest);
        rerun.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Updated, "the landed rows are matched by key, not created again");
    }

    [Fact]
    public async Task WriteAsync_RerunOverRecordedChunks_ReportsTheirFailedAndRejectedRowsAgainByName()
    {
        var fake = new FakeDataverse();
        fake.Poison.Add("SRC-00050");
        var registry = new FakeRegistry(fake) { RejectSourceIds = { "SRC-00060" } };
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, registry, ledger);
        var request = Request(Rows(200), chunkSize: 100);
        await writer.WriteAsync(request);
        fake.Calls.Clear();

        var rerun = await writer.WriteAsync(request);

        fake.Calls.Should().BeEmpty();
        rerun.Rows[50].Should().BeEquivalentTo(new BulkWriteRowResult(
            50, "SRC-00050", BulkWriteRowStatus.Failed, Code: BulkFaultCodes.RowFaulted, ErrorCode: FakeDataverse.PoisonErrorCode));
        rerun.Rows[60].Should().BeEquivalentTo(new BulkWriteRowResult(
            60, "SRC-00060", BulkWriteRowStatus.Rejected, Code: FakeRegistry.RejectCode, Column: "sprk_name")
        { IsLasting = true });
        rerun.Rows.Where(r => r.InputIndex is not 50 and not 60)
            .Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.LedgerCompleted);
        rerun.FailedCount.Should().Be(1);
        rerun.RejectedCount.Should().Be(1);
    }

    [Theory]
    [InlineData(-2147204783)] // SQL timeout
    [InlineData(-2147204784)] // generic SQL error (a deadlock)
    [InlineData(-2147220969)] // ObjectDoesNotExist (a lookup target, the batch row included)
    [InlineData(-2147015902)] // service protection, row level
    [InlineData(unchecked((int)0x80040220))] // PrivilegeDenied
    [InlineData(unchecked((int)0x80040265))] // IsvAborted (a plug-in)
    [InlineData(unchecked((int)0x8004431A))] // PicklistValueOutOfRange (an option not deployed yet)
    [InlineData(unchecked((int)0x80040216))] // UnExpected
    [InlineData(0x0BADC0DE)] // a code Dataverse does not document
    [InlineData(0)] // a fault without a code
    public async Task WriteAsync_ChunkWithARowFaultOutsideTheRowsData_IsNotRecordedAndTheCorrectedRerunRetriesIt(int errorCode)
    {
        var fake = new FakeDataverse();
        fake.TransientFaults["SRC-00002"] = errorCode;
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(40));

        var first = await writer.WriteAsync(request);

        first.Rows[2].Status.Should().Be(BulkWriteRowStatus.Failed);
        first.Rows[2].ErrorCode.Should().Be(errorCode);
        first.Metrics.ChunksIncomplete.Should().Be(1);
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty("only a fault of the row's own data is replayed as Failed from the ledger");

        var second = await writer.WriteAsync(request);

        second.Rows[2].Status.Should().Be(BulkWriteRowStatus.Created, "the re-run retries the row instead of replaying Failed");
        second.Rows.Where(r => r.InputIndex != 2).Should().OnlyContain(r => r.Code == BulkWriteCodes.NothingToWrite && r.Id != null);
        fake.WriteCounts.Values.Should().OnlyContain(writes => writes == 1);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle().Which.Unwritten.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_AMissingPrivilege_IsSentAgainOnEveryRerunUntilItIsGranted()
    {
        const int privilegeDenied = unchecked((int)0x80040220);
        var fake = new FakeDataverse();
        fake.RowFaults["SRC-00002"] = new OrganizationServiceFault { ErrorCode = privilegeDenied };
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(40));
        await writer.WriteAsync(request);
        fake.Calls.Clear();

        var stillDenied = await writer.WriteAsync(request);

        fake.Calls.Should().Contain(c => c.Keys.Contains("SRC-00002"), "the row is judged again, not replayed");
        stillDenied.Rows[2].ErrorCode.Should().Be(privilegeDenied);
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();

        fake.RowFaults.Clear();
        var granted = await writer.WriteAsync(request);

        granted.Rows[2].Status.Should().Be(BulkWriteRowStatus.Created);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle().Which.Unwritten.Should().BeEmpty();
    }

    /// <summary>The closed list of faults that lie in the row's own data (Microsoft Learn, "Web service error codes").</summary>
    public static TheoryData<int> RowDataErrorCodes => new()
    {
        unchecked((int)0x80040200), // RequiredFieldMissing
        unchecked((int)0x80040239), // InvalidDateTime
        unchecked((int)0x80040278), // InvalidCharactersInField
        unchecked((int)0x80040317), // MoneySizeExceeded
        unchecked((int)0x8004432F), // IntegerValueOutOfRange
        unchecked((int)0x80044330), // DecimalValueOutOfRange
        unchecked((int)0x80044331), // StringLengthTooLong
        unchecked((int)0x80073001), // CrmSQLCharLengthTooLong
    };

    [Theory]
    [MemberData(nameof(RowDataErrorCodes))]
    public async Task WriteAsync_AFaultOfTheRowsOwnData_IsRecordedAndReplayedWithoutAResend(int errorCode)
    {
        var fake = new FakeDataverse();
        fake.RowFaults["SRC-00002"] = new OrganizationServiceFault { ErrorCode = errorCode };

        await AssertRecordedAndReplayed(fake, errorCode);
    }

    [Fact]
    public async Task WriteAsync_AFaultOfTheRowsOwnDataUnderAGenericOne_IsRecordedAndReplayedWithoutAResend()
    {
        const int stringLengthTooLong = unchecked((int)0x80044331);
        var fake = new FakeDataverse();
        fake.RowFaults["SRC-00002"] = new OrganizationServiceFault
        {
            ErrorCode = unchecked((int)0x80040216), // UnExpected
            InnerFault = new OrganizationServiceFault { ErrorCode = stringLengthTooLong },
        };

        await AssertRecordedAndReplayed(fake, stringLengthTooLong);
    }

    [Fact]
    public async Task WriteAsync_AMissingPrivilegeUnderAFaultOfTheRowsOwnData_IsNotRecorded()
    {
        const int privilegeDenied = unchecked((int)0x80040220);
        var fake = new FakeDataverse();
        fake.RowFaults["SRC-00002"] = new OrganizationServiceFault
        {
            ErrorCode = unchecked((int)0x80044331), // StringLengthTooLong
            InnerFault = new OrganizationServiceFault { ErrorCode = privilegeDenied },
        };
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(40)));

        result.Rows[2].ErrorCode.Should().Be(privilegeDenied);
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
    }

    [Fact]
    public void IsConfirmed_ARowFaultWithNoErrorCode_IsNotFinal()
    {
        BulkRecordWriter.IsConfirmed(new BulkWriteRowResult(0, "SRC-00000", BulkWriteRowStatus.Failed, Code: BulkFaultCodes.RowFaulted))
            .Should().BeFalse();
    }

    [Fact]
    public void RowDataErrorCodes_AreTheClosedListAndNothingElse()
    {
        DataverseServiceClientImpl.RowDataErrorCodes.Should().BeEquivalentTo(RowDataErrorCodes.Select(row => (int)row[0]),
            "a new code needs its Learn entry and a case above");
    }

    private static async Task AssertRecordedAndReplayed(FakeDataverse fake, int errorCode)
    {
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(40));
        await writer.WriteAsync(request);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle().Which.Unwritten
            .Should().Equal(new BulkWriteLedgerRow("SRC-00002", BulkWriteRowStatus.Failed, BulkFaultCodes.RowFaulted, null, errorCode));
        fake.Calls.Clear();

        var rerun = await writer.WriteAsync(request);

        fake.Calls.Should().BeEmpty();
        rerun.Rows[2].Status.Should().Be(BulkWriteRowStatus.Failed);
        rerun.Rows[2].ErrorCode.Should().Be(errorCode);
    }

    [Fact]
    public async Task WriteAsync_ASiblingChunkFaults_AConfirmedChunkIsStillRecordedAndTheFaultIsSurfaced()
    {
        var fake = new FakeDataverse { Gated = true, Hint = 2, FaultOnKey = "SRC-00250" };
        var ledger = new CancellationHonouringLedger();
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var write = NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(300), chunkSize: 100));

        (await fake.NextArrival(safety.Token)).Release.SetResult();
        var pair = await fake.NextArrivals(2, safety.Token);
        var healthy = pair.Single(a => !a.Keys.Contains("SRC-00250"));
        var faulting = pair.Single(a => a.Keys.Contains("SRC-00250"));

        faulting.Release.SetResult();
        await WhenCancelled(healthy.Token).WaitAsync(safety.Token);
        healthy.Release.SetResult();

        await ((Func<Task>)(() => write)).Should().ThrowAsync<InvalidOperationException>().WithMessage("fault on*");
        (await ledger.ReadAsync(BatchId, Table)).Select(e => e.ChunkId).Should().BeEquivalentTo(["c000000", "c000001"],
            "Dataverse confirmed chunk 2 before the run failed");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Failure handling and unknown outcomes (review F2)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_OneBadRowIn500_SplitsToExecuteMultipleNamesTheRowAndLoadsTheOther499()
    {
        var fake = new FakeDataverse();
        fake.Poison.Add("SRC-00321");
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(500)));

        var bad = result.Rows.Single(r => r.Status == BulkWriteRowStatus.Failed);
        bad.SourceId.Should().Be("SRC-00321");
        bad.Code.Should().Be(BulkFaultCodes.RowFaulted);
        bad.ErrorCode.Should().Be(FakeDataverse.PoisonErrorCode);
        result.CreatedCount.Should().Be(499);
        fake.WriteCounts.Should().HaveCount(499).And.NotContainKey("SRC-00321");

        var executeMultiple = fake.Calls.Where(c => c.Message == "ExecuteMultiple").ToList();
        executeMultiple.Should().ContainSingle().Which.Keys.Should().Contain("SRC-00321").And.HaveCountLessThanOrEqualTo(25);
        executeMultiple.Single().Requests.Should().OnlyContain(r => r.Parameters.Keys.All(k => !k.Contains("Bypass", StringComparison.OrdinalIgnoreCase)));
        result.Metrics.FailedRequests.Should().BeGreaterThan(0);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle("a fault of the row's own data is a confirmed outcome").Which.Unwritten
            .Should().Equal(new BulkWriteLedgerRow("SRC-00321", BulkWriteRowStatus.Failed, BulkFaultCodes.RowFaulted, null, FakeDataverse.PoisonErrorCode));
    }

    [Fact]
    public async Task WriteAsync_TableWithoutBulkMessage_FallsBackToExecuteMultipleAndRecordsIt()
    {
        var fake = new FakeDataverse { BulkUnsupported = true };

        var result = await NewWriter(fake).WriteAsync(Request(Rows(250), chunkSize: 100));

        result.CreatedCount.Should().Be(250);
        result.Metrics.FellBackToExecuteMultiple.Should().BeTrue();
        fake.Calls.Count(c => c.Message == "CreateMultiple").Should().Be(1, "after the first refusal the table goes straight to ExecuteMultiple");
        fake.Calls.Count(c => c.Message == "ExecuteMultiple").Should().Be(3);
    }

    [Fact]
    public async Task WriteAsync_CreateWhoseReplyIsLost_IsResolvedByAKeyedReadAndNeverCreatedTwice()
    {
        var fake = new FakeDataverse { UnknownOutcomeAfterApplyOnCall = 1 };

        var result = await NewWriter(fake).WriteAsync(Request(Rows(100), mode: BulkWriteMode.Create, chunkSize: 100));

        fake.Calls.Should().ContainSingle().Which.Message.Should().Be("CreateMultiple");
        fake.KeyedReads.Should().HaveCount(2, "the chunk's read, then the reconciliation read");
        fake.WriteCounts.Should().HaveCount(100).And.OnlyContain(kv => kv.Value == 1);
        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created && r.Id != null,
            "the stored rows carry this batch's key, so the lost create is reported written");
    }

    [Fact]
    public async Task WriteAsync_CreateAppliedReplyLostRetryHitsDuplicateKey_RowReportedWrittenNotFailed()
    {
        // Review F2, finding 1: the first attempt was applied, its reply lost; the retry (here inside the call, as an SDK retry
        // would be) is refused on the duplicate key. That is an unknown outcome, never a rollback.
        var fake = new FakeDataverse { DuplicateKeyAfterApplyOnCall = 1 };
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(30)));

        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Created);
        result.FailedCount.Should().Be(0);
        fake.WriteCounts.Values.Should().OnlyContain(n => n == 1);
        fake.Calls.Should().ContainSingle("the rows found by key are not sent again");
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle().Which.Unwritten.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_AnotherBatchCreatesTheKeyBetweenTheReadAndTheSend_RowRejectedNotClaimed()
    {
        var fake = new FakeDataverse();
        fake.AfterKeyedRead = () => fake.Existing("SRC-00001", batch: OtherBatchId);

        var result = await NewWriter(fake).WriteAsync(Request(Rows(3)));

        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[1].Code.Should().Be(BulkWriteCodes.RowOwnedByOtherBatch);
        result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Created);
        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Created);
        fake.StoredBatch("SRC-00001").Should().Be(OtherBatchId);
    }

    [Fact]
    public async Task WriteAsync_RowLevelDuplicateKeyInExecuteMultiple_IsResolvedByKey()
    {
        var fake = new FakeDataverse { BulkUnsupported = true };
        fake.AfterKeyedRead = () => fake.Existing("SRC-00001");

        var result = await NewWriter(fake).WriteAsync(Request(Rows(3)));

        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created, "this batch's row holds the key: written");
        result.CreatedCount.Should().Be(3);
    }

    [Fact]
    public async Task WriteAsync_OneRowCollidesOnAnotherKey_TheOthersAreCreatedAndTheRowIsNamed()
    {
        // A key other than the landing key (a contact's external object id, a record id): the keyed read finds no row of the request.
        var fake = new FakeDataverse();
        fake.OtherKeyTaken.Add("SRC-00007");
        var ledger = new InMemoryBulkWriteLedger();

        var first = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(500), chunkSize: 500));

        first.CreatedCount.Should().Be(499);
        var bad = first.Rows.Single(r => r.Status != BulkWriteRowStatus.Created);
        bad.SourceId.Should().Be("SRC-00007");
        bad.Status.Should().Be(BulkWriteRowStatus.Failed);
        bad.ErrorCode.Should().Be(FakeDataverse.DuplicateKeyErrorCode);
        fake.WriteCounts.Should().HaveCount(499).And.OnlyContain(kv => kv.Value == 1);
        fake.Calls.Select(c => c.Message).Should().Equal("CreateMultiple", "CreateMultiple", "ExecuteMultiple");
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty("the key can be freed without changing the row, so the chunk is judged again");

        fake.OtherKeyTaken.Clear();
        var second = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(500), chunkSize: 500));

        second.FailedCount.Should().Be(0);
        second.Rows.Single(r => r.SourceId == "SRC-00007").Status.Should().Be(BulkWriteRowStatus.Created);
        fake.StoredBatch("SRC-00007").Should().Be(BatchId);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    [Fact]
    public async Task WriteAsync_SecondCreateHasAnUnknownOutcomeWithoutADuplicate_IsNotSentRowByRow()
    {
        var fake = new FakeDataverse { UnknownOutcomesWithoutApply = 2 };
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(3)));

        result.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Failed && r.Code == BulkFaultCodes.OutcomeUnknown);
        fake.Calls.Select(c => c.Message).Should().Equal("CreateMultiple", "CreateMultiple");
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Source key and validation (never sent)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData('/')]
    [InlineData('#')]
    [InlineData('<')]
    [InlineData('>')]
    [InlineData('*')]
    [InlineData('%')]
    [InlineData('&')]
    [InlineData(':')]
    [InlineData('\\')]
    [InlineData('?')]
    [InlineData('+')]
    public async Task WriteAsync_SourceIdWithReservedCharacter_RejectedAndNeverSent(char reserved)
    {
        var fake = new FakeDataverse();
        var badId = $"PCT{reserved}US2020";
        var rows = Rows(3).Append(Owned(badId, Values("x"))).ToList();

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        var bad = result.Rows[3];
        bad.Status.Should().Be(BulkWriteRowStatus.Rejected);
        bad.Code.Should().Be(BulkWriteCodes.SourceIdReservedCharacter);
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain(badId);
        fake.KeyedReads.SelectMany(k => k).Should().NotContain(badId);
        result.CreatedCount.Should().Be(3);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WriteAsync_RowWithoutSourceId_RejectedAsInvalid(string? sourceId)
    {
        var fake = new FakeDataverse();
        var rows = Rows(2).Append(Owned(sourceId, Values("x"))).ToList();

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[2].Code.Should().Be(BulkWriteCodes.SourceIdInvalid);
        fake.Calls.SelectMany(c => c.Targets).Should().HaveCount(2);
    }

    [Fact]
    public async Task WriteAsync_SourceIdLongerThan100_RejectedAsInvalid()
    {
        var fake = new FakeDataverse();
        var rows = new[] { Owned(new string('a', 101), Values("x")), Owned(new string('b', 100), Values("y")) };

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        result.Rows[0].Code.Should().Be(BulkWriteCodes.SourceIdInvalid);
        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created);
    }

    [Theory]
    [InlineData(" SRC-1")]
    [InlineData("SRC-1 ")]
    [InlineData("SRC-1\t")]
    public async Task WriteAsync_SourceIdWithLeadingOrTrailingWhitespace_RejectedAsInvalid(string sourceId)
    {
        var fake = new FakeDataverse();
        var rows = new[] { Owned(sourceId, Values("x")), Owned("SRC-1", Values("y")) };

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows[0].Code.Should().Be(BulkWriteCodes.SourceIdInvalid);
        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created, "the trimmed spelling is not a duplicate of a refused row");
    }

    [Fact]
    public async Task WriteAsync_KeysThatDifferOnlyInAccentsOrCase_AreOneKey()
    {
        var fake = new FakeDataverse();
        var rows = new[] { Owned("CAFÉ-1", Values("first")), Owned("cafe-1", Values("last")) };

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Skipped);
        result.Rows[0].Code.Should().Be(BulkWriteCodes.DuplicateKey);
        result.Rows[1].Status.Should().Be(BulkWriteRowStatus.Created);
        fake.Calls.SelectMany(c => c.Keys).Should().Equal("cafe-1");
    }

    [Theory]
    [InlineData("legacy/ipms", BulkWriteCodes.SourceSystemReservedCharacter)]
    [InlineData("legacy#ipms", BulkWriteCodes.SourceSystemReservedCharacter)]
    [InlineData("", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("a123456789a123456789a123456789a123456789a123456789x", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("Legacy-IPMS", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("legacy_ipms", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("legacy ipms", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("legacy.ipms", BulkWriteCodes.SourceSystemInvalid)]
    [InlineData("café", BulkWriteCodes.SourceSystemInvalid)]
    public async Task WriteAsync_InvalidSourceSystem_RefusedBeforeAnyIo(string sourceSystem, string code)
    {
        var fake = new FakeDataverse();

        var act = () => NewWriter(fake).WriteAsync(Request(Rows(2)) with { SourceSystem = sourceSystem });

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(code);
        fake.Calls.Should().BeEmpty();
        fake.MetadataCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("legacy-ipms-acme")]
    [InlineData("a")]
    [InlineData("0-9")]
    public void SourceKey_ValidSourceSystemCodes_AreAccepted(string sourceSystem) =>
        SourceKey.ValidateSourceSystem(sourceSystem).Should().BeNull();

    // ---------------------------------------------------------------------------------------------------------------------------
    // The origin column (sprk_source): never a caller's or the registry's, stamped on create only, compared on update
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(LandingColumns.Source, 4, false, true)]
    [InlineData(LandingColumns.Source, 4, true, true)]
    [InlineData(LandingColumns.Source, 0, false, true)]
    [InlineData(LandingColumns.Source, null, false, true)]
    [InlineData(LandingColumns.Source, null, true, true)]
    [InlineData(LandingColumns.Source, "", false, true)]
    [InlineData(LandingColumns.Source, "   ", true, true)]
    [InlineData("Sprk_Source", 4, false, true)]
    [InlineData(" sprk_source ", 4, false, true)]
    [InlineData(LandingColumns.Source, 4, false, false)]
    [InlineData(LandingColumns.Source, null, true, false)]
    public async Task WriteAsync_CallerNamesTheOriginColumn_OnlyThatRowIsRefused(string column, object? value, bool update, bool stamped)
    {
        var fake = new FakeDataverse();
        if (!stamped)
        {
            fake.Columns.Remove(LandingColumns.Source);
        }

        if (update)
        {
            fake.Existing("SRC-ORIGIN");
        }

        var registry = new FakeRegistry(fake);
        var values = Values("x");
        values[column] = value is int option ? new OptionSetValue(option) : value;
        var rows = Rows(1).Append(Owned("SRC-ORIGIN", values)).Append(Owned("SRC-OTHER", Values("y"))).ToList();

        var result = await NewWriter(fake, registry).WriteAsync(Request(rows));

        result.Rows.Select(r => r.Status).Should().Equal(
            BulkWriteRowStatus.Created, BulkWriteRowStatus.Rejected, BulkWriteRowStatus.Created);
        var refused = result.Rows[1];
        refused.Code.Should().Be(BulkWriteCodes.OriginColumnRefused);
        refused.Column.Should().Be(column);
        refused.SourceId.Should().Be("SRC-ORIGIN");
        refused.IsLasting.Should().BeTrue();
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().NotContain("SRC-ORIGIN");
        fake.WriteCounts.Should().NotContainKey("SRC-ORIGIN");
    }

    [Theory]
    [InlineData(LandingColumns.Source, 4, false)]
    [InlineData(LandingColumns.Source, 4, true)]
    [InlineData(LandingColumns.Source, null, false)]
    [InlineData(LandingColumns.Source, null, true)]
    [InlineData("SPRK_SOURCE", 0, false)]
    public async Task WriteAsync_RegistryDerivesTheOriginColumn_RowRejectedNeverSent(string column, int? value, bool update)
    {
        var fake = new FakeDataverse();
        if (update)
        {
            fake.Existing("SRC-00000");
        }

        var registry = new FakeRegistry(fake)
        {
            Derive = new Dictionary<string, object?> { [column] = value is { } option ? new OptionSetValue(option) : null },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Rejected);
        result.Rows.Single().Code.Should().Be(BulkWriteCodes.OriginColumnRefused);
        result.Rows.Single().Column.Should().Be(column);
        result.Rows.Single().IsLasting.Should().BeFalse("the registry, not the source row, is the cause");
        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_StoredOriginIsTheWritersOwn_UpdatedWithoutTheOriginColumn_CreateStillStamps(bool bulkUnsupported)
    {
        var fake = new FakeDataverse { BulkUnsupported = bulkUnsupported };
        fake.Existing("SRC-00001");

        var result = await NewWriter(fake).WriteAsync(Request(Rows(2)));

        result.Rows.Select(r => r.Status).Should().Equal(BulkWriteRowStatus.Created, BulkWriteRowStatus.Updated);
        var requests = fake.Calls.SelectMany(c => c.Requests).ToList();
        requests.OfType<UpdateRequest>().Single().Target.Contains(LandingColumns.Source).Should().BeFalse();
        var creates = fake.Calls.SelectMany(c => c.Targets).Where(t => (string)t[LandingColumns.SourceId] == "SRC-00000").ToList();
        creates.Should().NotBeEmpty().And.OnlyContain(
            t => ((OptionSetValue)t[LandingColumns.Source]).Value == LandingColumns.SourceMigrationValue);
        ((OptionSetValue)fake.StoredValue("SRC-00001", LandingColumns.Source)!).Value.Should().Be(LandingColumns.SourceMigrationValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(null)] // an empty stored origin: refused, never filled in
    public async Task WriteAsync_StoredOriginIsNotTheWritersOwn_NothingOfTheRowIsWritten(int? stored)
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00001", OriginOf(stored));
        var registry = new FakeRegistry(fake)
        {
            Derive = new Dictionary<string, object?> { ["sprk_lookup"] = new EntityReference("contact", Guid.NewGuid()) },
        };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(3)));

        result.Rows.Select(r => r.Status).Should().Equal(
            BulkWriteRowStatus.Created, BulkWriteRowStatus.Rejected, BulkWriteRowStatus.Created);
        var refused = result.Rows[1];
        refused.Code.Should().Be(BulkWriteCodes.StoredOriginDiffers);
        refused.Column.Should().Be(LandingColumns.Source);
        refused.SourceId.Should().Be("SRC-00001");
        refused.IsLasting.Should().BeFalse("the cause is the stored record, not the source row");
        registry.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().NotContain("SRC-00001");
        fake.WriteCounts.Should().NotContainKey("SRC-00001");
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain("SRC-00001");
        fake.StoredValue("SRC-00001", "sprk_name").Should().BeNull();
        fake.StoredValue("SRC-00001", "sprk_lookup").Should().BeNull();
        (fake.StoredValue("SRC-00001", LandingColumns.Source) as OptionSetValue)?.Value.Should().Be(stored);
    }

    [Fact]
    public async Task WriteAsync_RefusalForTheStoredOrigin_IsNotRecorded_AndTheRowIsUpdatedOnceTheOriginIsRight()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", OriginOf(0));
        var ledger = new InMemoryBulkWriteLedger();
        var request = Request(Rows(1));

        var first = await NewWriter(fake, ledger: ledger).WriteAsync(request);

        first.Rows.Single().Code.Should().Be(BulkWriteCodes.StoredOriginDiffers);
        first.Rows.Single().IsLasting.Should().BeFalse();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
        fake.Calls.Should().BeEmpty();

        fake.EditByUser("SRC-00000", LandingColumns.Source, new OptionSetValue(LandingColumns.SourceMigrationValue));
        var again = await NewWriter(fake, ledger: ledger).WriteAsync(request);

        again.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated);
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    [Theory]
    [InlineData(null, BulkWriteCodes.DerivationConflict)] // not read: not taken as empty
    [InlineData("other table", BulkWriteCodes.DerivationConflict)]
    [InlineData("own", BulkWriteCodes.StoredOriginDiffers)] // read and empty
    [InlineData("team", BulkWriteCodes.StoredOriginDiffers)]
    public async Task WriteAsync_AbsentSecuredOrigin_IsEmptyOnlyWhenAProfileGrantsRead(string? grant, string code)
    {
        var fake = new FakeDataverse { SecuredGrant = grant };
        fake.Columns[LandingColumns.Source] = SourceColumn(0, 1, 2, 3, 4) with { IsSecured = true };
        fake.Existing("SRC-00000", OriginOf(null)); // Dataverse returns no attribute for empty and for unreadable alike
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(1)));

        var refused = result.Rows.Single();
        refused.Status.Should().Be(BulkWriteRowStatus.Rejected);
        refused.Code.Should().Be(code);
        refused.Column.Should().Be(LandingColumns.Source);
        refused.IsLasting.Should().BeFalse();
        fake.Calls.Should().BeEmpty();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_TableWithoutTheOriginColumn_UpdatesAsBefore()
    {
        var fake = new FakeDataverse();
        fake.Columns.Remove(LandingColumns.Source);
        fake.Existing("SRC-00000", OriginOf(null));

        var result = await NewWriter(fake).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated);
        fake.Calls.Single().Targets.Single().Contains(LandingColumns.Source).Should().BeFalse();
    }

    [Fact]
    public async Task WriteAsync_OriginChangedAfterTheKeyedRead_ConflictsAndIsComparedAgainByTheNextRun()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000");
        fake.AfterKeyedRead = () => fake.EditByUser("SRC-00000", LandingColumns.Source, new OptionSetValue(0));
        var request = Request(Rows(1));

        var first = await NewWriter(fake).WriteAsync(request);
        fake.AfterKeyedRead = null;
        var second = await NewWriter(fake).WriteAsync(request);

        first.Rows.Single().Code.Should().Be(BulkWriteCodes.ConcurrentEdit);
        second.Rows.Single().Code.Should().Be(BulkWriteCodes.StoredOriginDiffers);
        fake.WriteCounts.Should().NotContainKey("SRC-00000");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public async Task WriteAsync_AmbiguousCreateFindsARowWithAnotherOrNoOrigin_ReadAgainIsComparedAndNotReportedCreated(
        int? stored, bool rowByRow)
    {
        var fake = new FakeDataverse { BulkUnsupported = rowByRow };
        fake.AfterKeyedRead = () =>
        {
            // A row of this batch takes the key between the keyed read and the create.
            fake.AfterKeyedRead = null;
            fake.Existing("SRC-00000", OriginOf(stored));
        };

        var result = await NewWriter(fake).WriteAsync(Request(Rows(1)));

        fake.KeyedReads.Should().HaveCount(2, "the ambiguous create is resolved by reading again");
        var refused = result.Rows.Single();
        refused.Status.Should().Be(BulkWriteRowStatus.Rejected);
        refused.Code.Should().Be(BulkWriteCodes.StoredOriginDiffers);
        refused.IsLasting.Should().BeFalse();
        fake.WriteCounts.Should().NotContainKey("SRC-00000");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_AmbiguousCreateFindsARowWhoseOriginIsNotRead_OutcomeUnknownAndNotRecorded(bool rowByRow)
    {
        var fake = new FakeDataverse { BulkUnsupported = rowByRow, SecuredGrant = null };
        fake.Columns[LandingColumns.Source] = SourceColumn(0, 1, 2, 3, 4) with { IsSecured = true };
        fake.AfterKeyedRead = () =>
        {
            fake.AfterKeyedRead = null;
            fake.Existing("SRC-00000", OriginOf(null));
        };
        var ledger = new InMemoryBulkWriteLedger();

        var result = await NewWriter(fake, ledger: ledger).WriteAsync(Request(Rows(1)));

        fake.KeyedReads.Should().HaveCount(2, "the ambiguous create is resolved by reading again");
        var unknown = result.Rows.Single();
        unknown.Status.Should().Be(BulkWriteRowStatus.Failed, "a rejection would say that nothing was written");
        unknown.Code.Should().Be(BulkFaultCodes.OutcomeUnknown);
        unknown.Column.Should().Be(LandingColumns.Source);
        unknown.Reason.Should().NotBeNullOrEmpty();
        (await ledger.ReadAsync(BatchId, Table)).Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_CallerValuesForWriterColumns_AreReplaced()
    {
        var fake = new FakeDataverse();
        var row = Owned("SRC-1", new Dictionary<string, object?>
        {
            ["sprk_name"] = "n",
            [LandingColumns.ImportBatch] = new EntityReference(LandingColumns.ImportBatchTable, OtherBatchId),
            [LandingColumns.SourceSystem] = "caller-system",
            [LandingColumns.SourceEtag] = "caller-etag",
        });

        await NewWriter(fake).WriteAsync(Request([row]));

        var sent = fake.Calls.Single().Targets.Single();
        sent[LandingColumns.ImportBatch].Should().BeEquivalentTo(new EntityReference(LandingColumns.ImportBatchTable, BatchId));
        sent[LandingColumns.SourceSystem].Should().Be(SourceSystem);
        ((OptionSetValue)sent[LandingColumns.Source]).Value.Should().Be(LandingColumns.SourceMigrationValue);
        sent[LandingColumns.SourceEtag].Should().NotBe("caller-etag");
    }

    [Fact]
    public async Task WriteAsync_TwoRowsWithTheSameKey_SendsTheLastAndSkipsTheEarlier()
    {
        var fake = new FakeDataverse();
        var rows = new[]
        {
            Owned("SRC-A", Values("first")),
            Owned("SRC-B", Values("other")),
            Owned("src-a", Values("last")),
        };

        var result = await NewWriter(fake).WriteAsync(Request(rows));

        result.Rows[0].Status.Should().Be(BulkWriteRowStatus.Skipped);
        result.Rows[0].Code.Should().Be(BulkWriteCodes.DuplicateKey);
        result.Rows[2].Status.Should().Be(BulkWriteRowStatus.Created);
        var sent = fake.Calls.SelectMany(c => c.Targets).ToList();
        sent.Should().HaveCount(2);
        sent.Should().ContainSingle(e => (string)e["sprk_name"] == "last");
    }

    [Fact]
    public async Task WriteAsync_SameInputTwice_GivesTheSameEtagsAndChunkHashes()
    {
        var first = new FakeDataverse();
        var second = new FakeDataverse();
        var firstLedger = new InMemoryBulkWriteLedger();
        var secondLedger = new InMemoryBulkWriteLedger();

        await NewWriter(first, ledger: firstLedger).WriteAsync(Request(Rows(250), chunkSize: 100));
        await NewWriter(second, ledger: secondLedger).WriteAsync(Request(Rows(250).AsEnumerable().Reverse().ToList(), chunkSize: 100));

        (await secondLedger.ReadAsync(BatchId, Table)).Select(e => e.ChunkHash)
            .Should().Equal((await firstLedger.ReadAsync(BatchId, Table)).Select(e => e.ChunkHash), "chunks are cut over key-sorted rows");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Invariant registry and table admission
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_RegistryRejectsARow_RowRejectedWithTheRegistryReasonAndNeverSent()
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake) { RejectSourceIds = { "SRC-00002" } };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(5)));

        var rejected = result.Rows[2];
        rejected.Status.Should().Be(BulkWriteRowStatus.Rejected);
        rejected.Code.Should().Be(FakeRegistry.RejectCode);
        rejected.Column.Should().Be("sprk_name");
        rejected.Reason.Should().Contain(Secret);
        fake.Calls.SelectMany(c => c.Keys).Should().NotContain("SRC-00002").And.HaveCount(4);
    }

    [Theory]
    [InlineData(RecordTableAdmission.Unregistered, BulkWriteCodes.TableUnregistered)]
    [InlineData(RecordTableAdmission.NotARecordTable, BulkWriteCodes.TableNotARecordTable)]
    [InlineData(RecordTableAdmission.GenericCreateRefused, BulkWriteCodes.TableGenericCreateRefused)]
    [InlineData(RecordTableAdmission.RulesIncomplete, BulkWriteCodes.TableRulesIncomplete)]
    public async Task WriteAsync_TableTheRegistryDoesNotAdmit_FailsBeforeAnyIo(RecordTableAdmission admission, string code)
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake) { Admission = admission };
        var ledger = new Mock<IBulkWriteLedger>(MockBehavior.Strict);

        var act = () => NewWriter(fake, registry, ledger.Object).WriteAsync(Request(Rows(3)));

        (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(code);
        fake.Calls.Should().BeEmpty();
        fake.KeyedReads.Should().BeEmpty();
        fake.MetadataCalls.Should().Be(0);
        registry.EvaluateCalls.Should().BeEmpty();
    }

    [Fact]
    public void AdmissionRefusal_EveryAnswerButAdmitted_RefusesWithItsOwnCode()
    {
        var answers = Enum.GetValues<RecordTableAdmission>();

        BulkRecordWriter.AdmissionRefusal(RecordTableAdmission.Admitted).Should().BeNull();
        answers.Where(a => a != RecordTableAdmission.Admitted).Select(BulkRecordWriter.AdmissionRefusal)
            .Should().HaveCount(answers.Length - 1).And.NotContainNulls().And.OnlyHaveUniqueItems();
        BulkRecordWriter.AdmissionRefusal((RecordTableAdmission)999).Should().NotBeNull("an unknown answer never admits a table");
    }

    [Fact]
    public async Task WriteAsync_ThreeChunks_EveryRowValidatedBeforeTheFirstSend()
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake);

        await NewWriter(fake, registry).WriteAsync(Request(Rows(1200)));

        registry.EvaluateCalls.Should().HaveCount(3).And.OnlyContain(sendsBefore => sendsBefore == 0);
        registry.Contexts.Select(c => c.Principal).Should().AllBeOfType<InvariantPrincipal.Migration>()
            .Which.Should().OnlyContain(m => m.BatchId == BatchId && m.BatchApproverSystemUserId == Approver && m.IdentityProfile == "migration");
    }

    [Fact]
    public async Task WriteAsync_RegistryDerivesAValue_FillsOnlyAnUnsuppliedColumn()
    {
        var fake = new FakeDataverse();
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { ["sprk_owner_derived"] = "team-1" } };
        var conflicting = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { ["sprk_name"] = "overwrite" } };

        var filled = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));
        var refused = await NewWriter(fake, conflicting).WriteAsync(Request([Owned("SRC-99999", Values("x"))]));

        filled.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Created);
        fake.Calls.First().Targets.Single()["sprk_owner_derived"].Should().Be("team-1");
        refused.Rows.Single().Code.Should().Be(BulkWriteCodes.DerivationConflict);
        fake.Calls.Should().HaveCount(1);
    }

    [Theory]
    [InlineData("sprk_description")] // the stored row holds it (FR-02 judged against the stored row, contract §2.1)
    [InlineData("ownerid")]          // never derived: the owner is the caller's (Create) or untouched (Update)
    public async Task WriteAsync_RegistryDerivesAStoredOrOwnerColumnOnUpdate_RowRefused(string column)
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { ["sprk_description"] = "stored" });
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { [column] = new EntityReference("team", OwnerTeam) } };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DerivationConflict);
        result.Rows.Single().Column.Should().Be(column);
        fake.Calls.Should().BeEmpty();
    }

    private const string AccessPermission = "sprk_accesspermission";
    private const int Standard = 100000000;
    private const int Limited = 100000001;

    /// <summary>The registry's raise for an Update row: the stored level replaced by a stricter one (contract row 7).</summary>
    private static IReadOnlyDictionary<string, object?> RaiseOf(InvariantRow row, string column = AccessPermission) =>
        new Dictionary<string, object?>
        {
            [column] = RaisedAccessPermission.Of(row.Operation, Limited) ?? throw new InvalidOperationException("Not a raise."),
        };

    [Fact]
    public async Task WriteAsync_RaisedAccessPermission_ReplacesTheStoredLevel_ConditionalOnTheJudgedVersion()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { [AccessPermission] = new OptionSetValue(Standard) });
        fake.EditByUser("SRC-00000", "sprk_name", "edited before the read"); // version 2: not a default
        var registry = new FakeRegistry(fake) { DeriveFor = row => RaiseOf(row) };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Updated);
        var sent = fake.Calls.Single().Targets.Single();
        sent.RowVersion.Should().Be("2");
        sent[AccessPermission].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(Limited);
        ((OptionSetValue)fake.StoredValue("SRC-00000", AccessPermission)!).Value.Should().Be(Limited);
    }

    [Fact]
    public async Task WriteAsync_RaisedAccessPermission_RowChangedAfterTheRead_NothingWritten()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { [AccessPermission] = new OptionSetValue(Standard) });
        fake.AfterKeyedRead = () => fake.EditByUser("SRC-00000", AccessPermission, new OptionSetValue(100000002)); // a person restricts it
        var registry = new FakeRegistry(fake) { DeriveFor = row => RaiseOf(row) };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.ConcurrentEdit);
        fake.WriteCounts.Should().NotContainKey("SRC-00000");
        ((OptionSetValue)fake.StoredValue("SRC-00000", AccessPermission)!).Value.Should().Be(100000002, "the person's level stays");
    }

    [Theory]
    [InlineData("sprk_name")]        // the file supplies it
    [InlineData("sprk_description")] // not the Access Permission column
    public async Task WriteAsync_RaisedAccessPermission_OnAnyOtherColumn_RowRefused(string column)
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { [AccessPermission] = new OptionSetValue(Standard) });
        var registry = new FakeRegistry(fake) { DeriveFor = row => RaiseOf(row, column) };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DerivationConflict);
        result.Rows.Single().Column.Should().Be(column);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_RaisedAccessPermission_WhenTheFileSuppliesALevel_RowRefused()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { [AccessPermission] = new OptionSetValue(Standard) });
        var registry = new FakeRegistry(fake) { DeriveFor = row => RaiseOf(row) };
        var supplied = new Dictionary<string, object?>(Values("x")) { [AccessPermission] = new OptionSetValue(Standard) };

        var result = await NewWriter(fake, registry).WriteAsync(Request([Owned("SRC-00000", supplied)]));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DerivationConflict);
        result.Rows.Single().Column.Should().Be(AccessPermission);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_RaisedAccessPermission_ForARowBeingCreated_RowRefused()
    {
        var fake = new FakeDataverse();
        var elsewhere = new Entity(Table, Guid.NewGuid()) { RowVersion = "1", [AccessPermission] = new OptionSetValue(Standard) };
        var raise = RaisedAccessPermission.Of(InvariantOperation.Update(elsewhere, StoredColumns.All), Limited)!;
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { [AccessPermission] = raise } };

        var result = await NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        result.Rows.Single().Code.Should().Be(BulkWriteCodes.DerivationConflict);
        fake.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_RaisedAccessPermission_JudgedOnAnotherVersion_FailsBeforeAnySend()
    {
        var fake = new FakeDataverse();
        fake.Existing("SRC-00000", new Dictionary<string, object?> { [AccessPermission] = new OptionSetValue(Standard) });
        var older = new Entity(Table, Guid.NewGuid()) { RowVersion = "77", [AccessPermission] = new OptionSetValue(Standard) };
        var raise = RaisedAccessPermission.Of(InvariantOperation.Update(older, StoredColumns.All), Limited)!;
        var registry = new FakeRegistry(fake) { Derive = new Dictionary<string, object?> { [AccessPermission] = raise } };

        var write = () => NewWriter(fake, registry).WriteAsync(Request(Rows(1)));

        await write.Should().ThrowAsync<InvalidOperationException>();
        fake.Calls.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Concurrency and throttling
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_DopHintFourThenTwoAfterTheRefreshInterval_InFlightNeverExceedsTheCurrentHint()
    {
        var clock = new FakeTimeProvider(AsOf);
        var fake = new FakeDataverse { Gated = true, Hint = 4 };
        fake.Poison.UnionWith(["SRC-00350", "SRC-00450", "SRC-00550", "SRC-00650"]); // chunks 4-7: their splits run after the refresh
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var write = NewWriter(fake, clock: clock).WriteAsync(Request(Rows(1200), chunkSize: 100));

        var first = await fake.NextArrival(safety.Token);
        first.InFlightAtStart.Should().Be(1, "until a hint arrives the writer sends one request");
        first.Release.SetResult();

        var underFour = await fake.NextArrivals(4, safety.Token);
        underFour.Max(a => a.InFlightAtStart).Should().BeLessThanOrEqualTo(4);

        fake.Hint = 2;
        underFour[0].Release.SetResult();
        underFour[1].Release.SetResult();
        var beforeRefresh = await fake.NextArrivals(2, safety.Token);
        beforeRefresh.Max(a => a.InFlightAtStart).Should().BeLessThanOrEqualTo(4, "the hint is re-read only after the interval");

        clock.Advance(TimeSpan.FromMinutes(5));
        foreach (var call in underFour.Skip(2).Concat(beforeRefresh))
        {
            call.Release.SetResult();
        }

        var afterRefresh = new List<Arrival>();
        while (true)
        {
            var arrival = fake.NextArrival(safety.Token);
            if (await Task.WhenAny(write, arrival) == write)
            {
                break;
            }

            afterRefresh.Add(await arrival);
            afterRefresh[^1].Release.SetResult();
        }

        var result = await write;
        afterRefresh.Should().HaveCountGreaterThan(5, "split follow-ups are requests too").And.OnlyContain(a => a.InFlightAtStart <= 2);
        result.CreatedCount.Should().Be(1196);
        result.FailedCount.Should().Be(4);
        result.Metrics.InitialDopHint.Should().Be(4);
        result.Metrics.FinalDopCap.Should().Be(2);
    }

    [Fact]
    public async Task WriteAsync_ThrottledWithRetryAfter2s_ResendsAfterTheWaitAndCountsIt()
    {
        var clock = new PacedClock(AsOf);
        var fake = new FakeDataverse { Clock = clock };
        fake.Throttles.Enqueue(TimeSpan.FromSeconds(2));

        var result = await clock.RunAsync(NewWriter(fake, clock: clock).WriteAsync(Request(Rows(10))));

        fake.Calls.Should().HaveCount(2);
        (fake.Calls[1].At - fake.Calls[0].At).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2));
        clock.Waits.Should().Equal(TimeSpan.FromSeconds(2));
        result.Metrics.ThrottleCount.Should().Be(1);
        result.Metrics.RetryAfterTotal.Should().Be(TimeSpan.FromSeconds(2));
        result.CreatedCount.Should().Be(10);
    }

    [Fact]
    public async Task WriteAsync_StillThrottledAfterTheLastRetry_ChunkNotRecordedAndResentNextRun()
    {
        var fake = new FakeDataverse();
        fake.Throttles.Enqueue(TimeSpan.FromSeconds(1));
        var ledger = new InMemoryBulkWriteLedger();
        var writer = NewWriter(fake, ledger: ledger);
        var request = Request(Rows(10)) with { Options = new BulkWriterOptions { MaxThrottleRetries = 0 } };

        var first = await writer.WriteAsync(request);
        var second = await writer.WriteAsync(request);

        first.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Failed && r.Code == BulkFaultCodes.Throttled);
        first.Metrics.ChunksIncomplete.Should().Be(1);
        second.CreatedCount.Should().Be(10, "an unconfirmed chunk is resent on the next run");
        (await ledger.ReadAsync(BatchId, Table)).Should().ContainSingle();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Options, DI and the affinity cookie
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(50, true)]
    [InlineData(1001, true)]
    [InlineData(100, false)]
    [InlineData(1000, false)]
    public void AddBulkRecordWriter_ChunkSizeOutOfRange_FailsValidationAtStart(int chunkSize, bool fails)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:BulkWriter:ChunkSize"] = chunkSize.ToString() })
            .Build();
        var services = new ServiceCollection();
        services.AddBulkRecordWriter(configuration);
        using var provider = services.BuildServiceProvider();

        var validateAtStart = () => provider.GetRequiredService<IStartupValidator>().Validate();

        if (fails)
        {
            validateAtStart.Should().Throw<OptionsValidationException>().WithMessage("*ChunkSize*");
        }
        else
        {
            validateAtStart.Should().NotThrow();
        }
    }

    [Fact]
    public void DataverseServiceClientImpl_AffinityCookieKey_AbsentKeepsItOnAndFalseTurnsItOffForThatInstanceOnly()
    {
        var bff = NewClient(new Dictionary<string, string?>());
        var bulk = NewClient(new Dictionary<string, string?> { [DataverseServiceClientImpl.EnableAffinityCookieConfigKey] = "false" });

        bff.EnableAffinityCookie.Should().BeTrue();
        bulk.EnableAffinityCookie.Should().BeFalse();
    }

    [Fact]
    public void DataverseServiceClientImpl_AffinityCookieKeyNotABoolean_FailsAtConstruction()
    {
        var act = () => NewClient(new Dictionary<string, string?> { [DataverseServiceClientImpl.EnableAffinityCookieConfigKey] = "off" });

        act.Should().Throw<InvalidOperationException>().WithMessage("*EnableAffinityCookie*");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("0", 0)]
    [InlineData(" 3 ", 3)]
    public void DataverseServiceClientImpl_MaxRetryCountKey_AbsentLeavesTheSdkDefaultOtherwiseThatCount(string? raw, int? expected)
    {
        var settings = raw is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?> { [DataverseServiceClientImpl.MaxRetryCountConfigKey] = raw };

        NewClient(settings).MaxRetryCount.Should().Be(expected);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("two")]
    [InlineData("1.5")]
    public void DataverseServiceClientImpl_MaxRetryCountKeyNotACount_FailsAtConstruction(string raw)
    {
        var act = () => NewClient(new Dictionary<string, string?> { [DataverseServiceClientImpl.MaxRetryCountConfigKey] = raw });

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxRetryCount*");
    }

    [Theory]
    [InlineData(true, null, null, null)]
    [InlineData(false, null, false, null)]
    [InlineData(true, 0, null, 0)]
    [InlineData(false, 0, false, 0)]
    public void DataverseServiceClientImpl_ApplyClientSettings_ChangesOnlyWhatWasConfigured(
        bool enableAffinityCookie, int? maxRetryCount, bool? expectedAffinity, int? expectedRetries)
    {
        bool? affinity = null;
        int? retries = null;

        DataverseServiceClientImpl.ApplyClientSettings(enableAffinityCookie, maxRetryCount, on => affinity = on, count => retries = count);

        affinity.Should().Be(expectedAffinity);
        retries.Should().Be(expectedRetries);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Logs (NFR-07)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_AnyPath_NoLogLineCarriesAColumnValueSourceIdOrFaultText()
    {
        var fake = new FakeDataverse();
        fake.Poison.Add("SRC-00004");
        fake.Throttles.Enqueue(TimeSpan.Zero);
        var registry = new FakeRegistry(fake) { RejectSourceIds = { "SRC-00002" } };
        var logger = new CapturingLogger();
        var clock = new PacedClock(AsOf);

        var result = await clock.RunAsync(
            NewWriter(fake, registry, clock: clock, logger: logger).WriteAsync(Request(Rows(40))));

        result.FailedCount.Should().Be(1, "the poison row reached the fault path");
        result.RejectedCount.Should().Be(1, "the registry reason reached the result");
        logger.Text.Should().NotBeEmpty();
        logger.Text.Should().OnlyContain(line => !line.Contains(Secret) && !line.Contains("SRC-") && !line.Contains(FakeDataverse.PoisonMessage));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Builders
    // ---------------------------------------------------------------------------------------------------------------------------

    private static BulkRecordWriter NewWriter(
        FakeDataverse fake,
        IRecordInvariantRegistry? registry = null,
        IBulkWriteLedger? ledger = null,
        TimeProvider? clock = null,
        ILogger<BulkRecordWriter>? logger = null) =>
        new(
            fake,
            registry ?? new FakeRegistry(fake),
            ledger ?? new InMemoryBulkWriteLedger(),
            Options.Create(new BulkWriterOptions()),
            logger ?? NullLogger<BulkRecordWriter>.Instance,
            clock ?? fake.Clock);

    private static BulkWriteRequest Request(
        IReadOnlyList<BulkWriteRow> rows, BulkWriteMode mode = BulkWriteMode.Upsert, int chunkSize = 500) =>
        new()
        {
            Table = Table,
            Rows = rows,
            Mode = mode,
            Pass = BulkWritePass.First,
            Level = 0,
            Round = 0,
            ChecksVersion = "checks-1",
            NoTriggerPolicyApplies = true,
            BatchId = BatchId,
            SourceSystem = SourceSystem,
            SourceAsOf = AsOf,
            IdentityProfile = "migration",
            ApproverSystemUserId = Approver,
            LoadingIdentityId = FakeDataverse.Loader,
            CorrelationId = "corr-014",
            Options = new BulkWriterOptions { ChunkSize = chunkSize },
        };

    private static List<BulkWriteRow> Rows(int count) =>
        Enumerable.Range(0, count).Select(i => Owned($"SRC-{i:D5}", Values($"{Secret}-{i}"))).ToList();

    /// <summary>A row with the owner the (task 015) batch owner route would hand the writer.</summary>
    private static BulkWriteRow Owned(string? sourceId, IReadOnlyDictionary<string, object?> values) =>
        new(sourceId, values) { Owner = new EntityReference("team", OwnerTeam) };

    private static Dictionary<string, object?> Values(string name) => new() { ["sprk_name"] = name };

    /// <summary>The stored values of a row holding <paramref name="option"/> as its origin; null: no origin.</summary>
    private static Dictionary<string, object?> OriginOf(int? option) =>
        new() { [LandingColumns.Source] = option is { } value ? new OptionSetValue(value) : null };

    private static ColumnMetadata SourceColumn(params int[] options) =>
        new(LandingColumns.Source, "Picklist", true, false, null, OptionValues: options);

    private static DataverseServiceClientImpl NewClient(Dictionary<string, string?> extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://example.crm.dynamics.com",
            ["Graph:ManagedIdentity:Enabled"] = "true",
        };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new DataverseServiceClientImpl(
            configuration, NullLogger<DataverseServiceClientImpl>.Instance, managedIdentityCredential: new Mock<TokenCredential>().Object);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Fakes
    // ---------------------------------------------------------------------------------------------------------------------------

    internal sealed record SentCall(string Message, IReadOnlyList<Entity> Targets, IReadOnlyList<OrganizationRequest> Requests, DateTimeOffset At)
    {
        public IReadOnlyList<string> Keys => Targets.Select(t => (string)t[LandingColumns.SourceId]).ToList();
    }

    internal sealed record Arrival(TaskCompletionSource Release, int InFlightAtStart, IReadOnlyList<string> Keys, CancellationToken Token);

    /// <summary>
    /// A table with the landing alternate key, row versions and the batch lookup. CreateMultiple of an existing key faults as a
    /// duplicate key (mapped as the primitives map it: outcome unknown); an <c>UpdateRequest</c> whose row version is stale faults
    /// as a version mismatch. Injects: a poison row (bulk rollback; a row fault of its own data in ExecuteMultiple), one-shot
    /// row faults, lasting row faults mapped as the primitives map them, throttles, an unsupported bulk message, a lost reply (applied, then unknown), an applied-then-duplicate-key reply, a
    /// failing keyed read, an action between the keyed read and the send, a stop (kill) on a given call, and a gate that holds
    /// each send until released.
    /// </summary>
    internal sealed class FakeDataverse : IGenericEntityService
    {
        public const int PoisonErrorCode = unchecked((int)0x80044331); // StringLengthTooLong: a fault of the row's own data
        public const int DuplicateKeyErrorCode = -2147088238;
        public const string PoisonMessage = "Fault text quoting COLVALUE-SECRET";

        /// <summary>The identity the writer's calls run as: Dataverse names it as the creator of every row they create.</summary>
        public static readonly Guid Loader = Invariants.OwnerFixture.LoadingIdentity;

        private readonly object _sync = new();
        private readonly Dictionary<string, List<Stored>> _rows = new(SourceKey.Comparer);
        private readonly Dictionary<string, List<Stored>> _deleted = new(SourceKey.Comparer);
        private readonly Channel<Arrival> _arrivals = Channel.CreateUnbounded<Arrival>();
        private int _inFlight;
        private int _callNumber;

        private sealed class Stored
        {
            public Guid Id { get; init; }
            public long Version { get; set; } = 1;
            public Guid? Batch { get; set; }
            public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);
        }

        /// <summary>The table the rows are of.</summary>
        public string EntityName { get; init; } = Table;

        /// <summary>A reference table that a lookup of the rows points to.</summary>
        public ReferenceTable? Types { get; init; }

        /// <summary>What Dataverse itself puts on a row with every write.</summary>
        public Dictionary<string, object?> SetByDataverse { get; } = new(StringComparer.Ordinal);

        public List<SentCall> Calls { get; } = [];
        public List<IReadOnlyList<string>> KeyedReads { get; } = [];
        public ConcurrentDictionary<string, int> WriteCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Poison { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TransientFaults { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The fault Dataverse answers a row with, each time it is sent.</summary>
        public Dictionary<string, OrganizationServiceFault> RowFaults { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Queue<TimeSpan> Throttles { get; } = new();
        public Dictionary<string, ColumnMetadata> Columns { get; } = new(StringComparer.Ordinal)
        {
            ["sprk_name"] = new("sprk_name", "String", true, false, 200),
            [LandingColumns.Source] = SourceColumn(0, 1, 2, 3, 4),
        };

        public TimeProvider Clock { get; init; } = new FakeTimeProvider(AsOf);
        private int _hint;
        public int? Hint { get => Volatile.Read(ref _hint) is > 0 and var h ? h : null; set => Volatile.Write(ref _hint, value ?? 0); }
        public bool Gated { get; init; }
        public bool BulkUnsupported { get; init; }
        public bool ImportBatchExists { get; init; } = true;
        public int? ImportBatchStatus { get; init; } = (int)Spaarke.Dataverse.Onboarding.ImportBatchStatus.Loading;
        public int KeyedReadFailures { get; set; }
        public int? UnknownOutcomeAfterApplyOnCall { get; init; }
        public int? DuplicateKeyAfterApplyOnCall { get; init; }

        /// <summary>Rows whose create meets a duplicate on a key other than the landing key.</summary>
        public HashSet<string> OtherKeyTaken { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>How many bulk requests answer "outcome unknown" with nothing written.</summary>
        public int UnknownOutcomesWithoutApply { get; set; }

        /// <summary>A create is confirmed, and the answer names no record.</summary>
        public bool AnswersWithoutIds { get; set; }
        public int? StopOnCall { get; set; }
        public string? FaultOnKey { get; init; }
        public Action? Stop { get; set; }
        public Action? AfterKeyedRead { get; set; }
        public int MetadataCalls { get; set; }

        /// <summary>Whose field security profile grants Read on every asked column of the table: "own", "team", "other table" (a
        /// grant on a same-named column elsewhere) or null (nobody's).</summary>
        public string? SecuredGrant { get; init; }
        public bool PermissionReadFails { get; init; }

        /// <summary>Columns this identity cannot read: they come back absent, and a query by one finds nothing.</summary>
        public HashSet<string> Masked { get; } = new(StringComparer.Ordinal);

        /// <summary>Rows whose next update lands and is answered with a version conflict all the same.</summary>
        public HashSet<string> ConflictAfterApply { get; } = new(StringComparer.Ordinal);

        /// <summary>The source system a stored row holds, when it is not spelled as the query asks for it.</summary>
        public Dictionary<string, string> StoredSystem { get; } = new(SourceKey.Comparer);

        /// <summary>What the import batch row holds besides its status, and the metadata of its trigger policy columns.</summary>
        public Dictionary<string, object?> BatchValues { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ColumnMetadata> BatchColumns { get; } = new(StringComparer.Ordinal)
        {
            ["sprk_triggerpolicy"] = new("sprk_triggerpolicy", "Memo", true, false, null),
            ["sprk_triggerpolicyhash"] = new("sprk_triggerpolicyhash", "String", true, false, 64),
        };
        public int BatchReads { get; private set; }

        /// <summary>A stored row holding <paramref name="sourceId"/>, written by this test's batch.</summary>
        /// <remarks>Like every row the writer creates, it holds the Migration origin and the <see cref="Loader"/> as its creator, unless
        /// <paramref name="values"/> says otherwise (null: the row holds none).</remarks>
        public void Existing(string sourceId, IReadOnlyDictionary<string, object?>? values = null) => Store(sourceId, values, BatchId);

        /// <summary>A stored row holding <paramref name="sourceId"/>, written by <paramref name="batch"/> (null: by no batch).</summary>
        public void Existing(string sourceId, Guid? batch) => Store(sourceId, null, batch);

        private void Store(string sourceId, IReadOnlyDictionary<string, object?>? values, Guid? batch)
        {
            lock (_sync)
            {
                var stored = new Stored { Id = Guid.NewGuid(), Batch = batch };
                stored.Values[LandingColumns.Source] = new OptionSetValue(LandingColumns.SourceMigrationValue);
                stored.Values["createdby"] = new EntityReference("systemuser", Loader);
                foreach (var (name, value) in values ?? new Dictionary<string, object?>())
                {
                    stored.Values[name] = value;
                    if (value is null && name is (LandingColumns.Source or "createdby"))
                    {
                        stored.Values.Remove(name); // Dataverse returns no attribute for an empty column
                    }
                }

                _rows[sourceId] = [stored];
            }
        }

        public void DuplicateStored(string sourceId)
        {
            lock (_sync)
            {
                _rows[sourceId] = [Landed(), Landed()];
            }

            Stored Landed() => new()
            {
                Id = Guid.NewGuid(),
                Batch = BatchId,
                Values =
                {
                    [LandingColumns.Source] = new OptionSetValue(LandingColumns.SourceMigrationValue),
                    ["createdby"] = new EntityReference("systemuser", Loader),
                },
            };
        }

        /// <summary>Someone else edits the stored row: its value and its row version change.</summary>
        public void EditByUser(string sourceId, string column, object? value)
        {
            lock (_sync)
            {
                var stored = _rows[sourceId].Single();
                stored.Values[column] = value;
                stored.Version++;
            }
        }

        /// <summary>Someone deletes the stored row.</summary>
        public void DeleteByUser(string sourceId)
        {
            lock (_sync)
            {
                _rows.Remove(sourceId, out var deleted).Should().BeTrue();
                _deleted[sourceId] = deleted!;
            }
        }

        /// <summary>Someone brings the deleted row back, as it was.</summary>
        public void RestoreByUser(string sourceId)
        {
            lock (_sync)
            {
                _rows[sourceId] = _deleted[sourceId];
            }
        }

        public Guid IdOf(string sourceId)
        {
            lock (_sync)
            {
                return _rows[sourceId].Single().Id;
            }
        }

        public object? StoredValue(string sourceId, string column)
        {
            lock (_sync)
            {
                return _rows[sourceId].Single().Values.GetValueOrDefault(column);
            }
        }

        public Guid? StoredBatch(string sourceId)
        {
            lock (_sync)
            {
                return _rows[sourceId].Single().Batch;
            }
        }

        public async Task<Arrival> NextArrival(CancellationToken ct) => await _arrivals.Reader.ReadAsync(ct);

        public async Task<List<Arrival>> NextArrivals(int count, CancellationToken ct)
        {
            var arrivals = new List<Arrival>();
            for (var i = 0; i < count; i++)
            {
                arrivals.Add(await NextArrival(ct));
            }

            return arrivals;
        }

        public Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
        {
            if (query.EntityName == LandingColumns.ImportBatchTable)
            {
                BatchReads++;
                var batches = new EntityCollection();
                if (ImportBatchExists)
                {
                    var batch = new Entity(LandingColumns.ImportBatchTable, BatchId);
                    if (ImportBatchStatus is { } status)
                    {
                        batch[Spaarke.Dataverse.Onboarding.ImportBatchStore.StatusColumn] = new OptionSetValue(status);
                    }

                    foreach (var (name, value) in BatchValues.Where(v => query.ColumnSet.Columns.Contains(v.Key)))
                    {
                        batch[name] = value;
                    }

                    batches.Entities.Add(batch);
                }

                return Task.FromResult(batches);
            }

            if (query.EntityName is "systemuser" or "fieldpermission")
            {
                return Task.FromResult(PermissionRows(query));
            }

            if (Types is not null && query.EntityName == ReferenceTable.Name)
            {
                return Task.FromResult(Types.Answer(query));
            }

            query.EntityName.Should().Be(EntityName);
            query.ColumnSet.AllColumns.Should().BeTrue();
            var system = (string)query.Criteria.Conditions.Single(c => c.AttributeName == LandingColumns.SourceSystem).Values.Single();
            var ids = query.Criteria.Conditions.Single(c => c.AttributeName == LandingColumns.SourceId && c.Operator == ConditionOperator.In)
                .Values.Cast<string>().ToList();
            lock (_sync)
            {
                KeyedReads.Add(ids);
                if (KeyedReadFailures > 0)
                {
                    KeyedReadFailures--;
                    throw new TimeoutException("keyed read timed out");
                }
            }

            var found = new EntityCollection();
            lock (_sync)
            {
                foreach (var id in Masked.Contains(LandingColumns.SourceId) || Masked.Contains(LandingColumns.SourceSystem) ? [] : ids)
                {
                    if (!_rows.TryGetValue(id, out var stored))
                    {
                        continue;
                    }

                    foreach (var row in stored)
                    {
                        var entity = new Entity(EntityName, row.Id) { RowVersion = row.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                        foreach (var (name, value) in row.Values)
                        {
                            entity[name] = value;
                        }

                        entity[LandingColumns.SourceSystem] = StoredSystem.GetValueOrDefault(id, system);
                        entity[LandingColumns.SourceId] = id;
                        entity[LandingColumns.ImportBatch] = row.Batch is { } batch
                            ? new EntityReference(LandingColumns.ImportBatchTable, batch)
                            : null;
                        foreach (var hidden in Masked)
                        {
                            entity.Attributes.Remove(hidden);
                        }

                        found.Entities.Add(entity);
                    }
                }
            }

            AfterKeyedRead?.Invoke();
            return Task.FromResult(found);
        }

        private EntityCollection PermissionRows(QueryExpression query)
        {
            if (PermissionReadFails)
            {
                throw new InvalidOperationException("no read privilege on " + query.EntityName);
            }

            if (query.EntityName == "systemuser")
            {
                return new EntityCollection([new Entity("systemuser", Approver)]);
            }

            var leg = query.LinkEntities.Single().LinkToEntityName == "teamprofiles" ? "team" : "own";
            var table = SecuredGrant == leg ? EntityName : SecuredGrant == "other table" ? "sprk_other" : null;
            var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "attributelogicalname").Values.Cast<string>();
            return new EntityCollection(table is null
                ? []
                : [.. asked.Select(column => new Entity("fieldpermission") { ["attributelogicalname"] = column, ["entityname"] = table })]);
        }

        public Task<BulkMessageResult> CreateMultipleAsync(IReadOnlyList<Entity> targets, bool suppressFlows, CancellationToken ct = default) =>
            suppressFlows ? BulkAsync("CreateMultiple", targets, create: true, ct) : throw new InvalidOperationException("A loaded row must start no cloud flow.");

        public Task<BulkMessageResult> UpsertMultipleAsync(IReadOnlyList<Entity> targets, CancellationToken ct = default) =>
            BulkAsync("UpsertMultiple", targets, create: false, ct);

        public async Task<BulkMessageResult> ExecuteMultipleContinueOnErrorAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default)
        {
            if (requests.Any(r => !r.Parameters.TryGetValue("SuppressCallbackRegistrationExpanderJob", out var suppressed) || suppressed is not true))
            {
                throw new InvalidOperationException("A loaded row must start no cloud flow.");
            }

            var targets = requests.Select(r => (Entity)r.Parameters["Target"]).ToList();
            var number = Begin("ExecuteMultiple", targets, requests);
            try
            {
                if (await Interrupt(number, "ExecuteMultiple", targets, ct) is { } throttled)
                {
                    return throttled;
                }

                var outcomes = requests.Select((request, i) =>
                {
                    var key = KeyOf(targets[i]);
                    if (Poison.Contains(key))
                    {
                        return new BulkRowOutcome(i, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted, ErrorCode: PoisonErrorCode, Message: PoisonMessage);
                    }

                    if (RowFaults.TryGetValue(key, out var fault))
                    {
                        var response = new ExecuteMultipleResponse();
                        response.Results["Responses"] = new ExecuteMultipleResponseItemCollection { new() { RequestIndex = 0, Fault = fault } };
                        return DataverseServiceClientImpl.MapExecuteMultipleResponse(EntityName, [request], response).Rows[0] with { Index = i };
                    }

                    if (TakeTransient(key) is { } transient)
                    {
                        return new BulkRowOutcome(i, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted, ErrorCode: transient, Message: PoisonMessage);
                    }

                    return request switch
                    {
                        CreateRequest when Exists(key) || OtherKeyTaken.Contains(key) =>
                            new BulkRowOutcome(i, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted, ErrorCode: DuplicateKeyErrorCode, Message: PoisonMessage),
                        CreateRequest => Apply(i, targets[i]),
                        UpdateRequest update => ApplyUpdate(i, update),
                        _ => throw new NotSupportedException(request.GetType().Name),
                    };
                }).ToList();
                return Result("ExecuteMultiple", outcomes);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public Task<IReadOnlyDictionary<string, ColumnMetadata>> GetColumnMetadataAsync(string entityLogicalName, CancellationToken ct = default)
        {
            if (entityLogicalName == LandingColumns.ImportBatchTable)
            {
                return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(BatchColumns);
            }

            MetadataCalls++;
            return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(new Dictionary<string, ColumnMetadata>(Columns));
        }

        private async Task<BulkMessageResult> BulkAsync(string message, IReadOnlyList<Entity> targets, bool create, CancellationToken ct)
        {
            var number = Begin(message, targets, []);
            try
            {
                if (await Interrupt(number, message, targets, ct) is { } throttled)
                {
                    return throttled;
                }

                if (BulkUnsupported)
                {
                    return Result(message, Fail(targets.Count, BulkFaultCodes.MessageNotSupported), BulkFaultCodes.MessageNotSupported, rolledBack: true);
                }

                var keys = targets.Select(KeyOf).ToList();
                if (keys.Any(k => Poison.Contains(k) || TransientFaults.ContainsKey(k) || RowFaults.ContainsKey(k)))
                {
                    return Result(message, Fail(targets.Count, BulkFaultCodes.BulkRequestFaulted), BulkFaultCodes.BulkRequestFaulted, rolledBack: true);
                }

                if (UnknownOutcomesWithoutApply > 0)
                {
                    UnknownOutcomesWithoutApply--;
                    return Result(message, Fail(targets.Count, BulkFaultCodes.OutcomeUnknown), BulkFaultCodes.OutcomeUnknown, unknown: true);
                }

                if (create && keys.Any(k => Exists(k) || OtherKeyTaken.Contains(k)))
                {
                    // As DataverseServiceClientImpl.MapBulkMessageFailure maps a duplicate key: unknown, never a rollback.
                    return Result(message, Fail(targets.Count, BulkFaultCodes.OutcomeUnknown, errorCode: DuplicateKeyErrorCode), BulkFaultCodes.OutcomeUnknown, unknown: true);
                }

                var applied = targets.Select((target, i) => Apply(i, target)).ToList();
                if (number == UnknownOutcomeAfterApplyOnCall)
                {
                    return Result(message, Fail(targets.Count, BulkFaultCodes.OutcomeUnknown), BulkFaultCodes.OutcomeUnknown, unknown: true);
                }

                if (number == DuplicateKeyAfterApplyOnCall)
                {
                    return Result(message, Fail(targets.Count, BulkFaultCodes.OutcomeUnknown, errorCode: DuplicateKeyErrorCode), BulkFaultCodes.OutcomeUnknown, unknown: true);
                }

                return Result(message, applied);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private int Begin(string message, IReadOnlyList<Entity> targets, IReadOnlyList<OrganizationRequest> requests)
        {
            lock (_sync)
            {
                Calls.Add(new SentCall(message, targets, requests, Clock.GetUtcNow()));
                return ++_callNumber;
            }
        }

        private async Task<BulkMessageResult?> Interrupt(int number, string message, IReadOnlyList<Entity> targets, CancellationToken ct)
        {
            var inFlight = Interlocked.Increment(ref _inFlight);
            var count = targets.Count;
            if (Gated)
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _arrivals.Writer.TryWrite(new Arrival(release, inFlight, targets.Select(KeyOf).ToList(), ct));
                await release.Task;
            }

            if (FaultOnKey is { } faultKey && targets.Any(t => string.Equals(KeyOf(t), faultKey, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("fault on " + message);
            }

            if (number == StopOnCall)
            {
                Stop?.Invoke();
                throw new OperationCanceledException(ct);
            }

            lock (_sync)
            {
                if (Throttles.Count > 0)
                {
                    var wait = Throttles.Dequeue();
                    return Result(message, Fail(count, BulkFaultCodes.Throttled, BulkRowOutcomeKind.NotSent), BulkFaultCodes.Throttled, waits: [wait]);
                }
            }

            return null;
        }

        private int? TakeTransient(string key)
        {
            lock (_sync)
            {
                return TransientFaults.Remove(key, out var code) ? code : null;
            }
        }

        private BulkRowOutcome Apply(int index, Entity target)
        {
            var key = KeyOf(target);
            lock (_sync)
            {
                WriteCounts.AddOrUpdate(key, 1, (_, n) => n + 1);
                var stored = new Stored { Id = Guid.NewGuid(), Batch = ((EntityReference)target[LandingColumns.ImportBatch]).Id };
                Copy(target, stored);
                stored.Values["createdby"] = new EntityReference("systemuser", Loader);
                _rows[key] = [stored];
                return new BulkRowOutcome(index, BulkRowOutcomeKind.Created, AnswersWithoutIds ? null : stored.Id);
            }
        }

        private BulkRowOutcome ApplyUpdate(int index, UpdateRequest update)
        {
            var target = update.Target;
            var key = KeyOf(target);
            lock (_sync)
            {
                var stored = _rows[key].Single(r => r.Id == target.Id);
                if (update.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches
                    || target.RowVersion != stored.Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
                {
                    return new BulkRowOutcome(index, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted,
                        ErrorCode: BulkRecordWriter.ConcurrencyVersionMismatchErrorCode, Message: PoisonMessage);
                }

                WriteCounts.AddOrUpdate(key, 1, (_, n) => n + 1);
                Copy(target, stored);
                stored.Version++;
                if (ConflictAfterApply.Remove(key))
                {
                    return new BulkRowOutcome(index, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted,
                        ErrorCode: BulkRecordWriter.ConcurrencyVersionMismatchErrorCode, Message: PoisonMessage);
                }

                return new BulkRowOutcome(index, BulkRowOutcomeKind.Updated, stored.Id);
            }
        }

        private void Copy(Entity target, Stored stored)
        {
            foreach (var (name, value) in target.Attributes.Concat(SetByDataverse))
            {
                if (name is not (LandingColumns.SourceId or LandingColumns.SourceSystem or LandingColumns.ImportBatch))
                {
                    stored.Values[name] = value;
                }
            }
        }

        private bool Exists(string key)
        {
            lock (_sync)
            {
                return _rows.ContainsKey(key);
            }
        }

        /// <summary>The source id of a target. An update of a later pass carries none, so its record says it.</summary>
        private string KeyOf(Entity entity)
        {
            if (entity.Attributes.TryGetValue(LandingColumns.SourceId, out var key))
            {
                return (string)key;
            }

            lock (_sync)
            {
                return _rows.Single(row => row.Value.Any(stored => stored.Id == entity.Id)).Key;
            }
        }

        private static List<BulkRowOutcome> Fail(
            int count, string code, BulkRowOutcomeKind kind = BulkRowOutcomeKind.Failed, int? errorCode = null) =>
            Enumerable.Range(0, count).Select(i => new BulkRowOutcome(i, kind, FaultCode: code, ErrorCode: errorCode)).ToList();

        private BulkMessageResult Result(
            string message, IReadOnlyList<BulkRowOutcome> rows, string? fault = null, bool rolledBack = false, bool unknown = false,
            IReadOnlyList<TimeSpan>? waits = null) =>
            new()
            {
                MessageName = message,
                EntityLogicalName = EntityName,
                Rows = rows,
                RequestFaultCode = fault,
                RequestRolledBack = rolledBack,
                OutcomeUnknown = unknown,
                RetryAfterWaits = waits ?? [],
                RecommendedDegreesOfParallelism = Hint,
            };

        // Members the writer never calls.
        public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>A registry that admits <see cref="Table"/>, rejects named source ids, and records what it was asked and when.</summary>
    internal sealed class FakeRegistry(FakeDataverse dataverse) : IRecordInvariantRegistry
    {
        public const string RejectCode = "invariant.I-9.test";

        public RecordTableAdmission Admission { get; init; } = RecordTableAdmission.Admitted;
        public HashSet<string> RejectSourceIds { get; } = new(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, object?>? Derive { get; init; }

        /// <summary>The derived values of one row, when they depend on it (else <see cref="Derive"/>).</summary>
        public Func<InvariantRow, IReadOnlyDictionary<string, object?>>? DeriveFor { get; init; }

        /// <summary>Runs on every row the registry is handed, before it decides (a stub that tampers with the target).</summary>
        public Action<InvariantRow>? OnEvaluate { get; init; }

        /// <summary>For each call, how many requests had been sent to Dataverse before it.</summary>
        public List<int> EvaluateCalls { get; } = [];
        public List<InvariantWriteContext> Contexts { get; } = [];
        public List<InvariantRow> Rows { get; } = [];

        public RecordTableAdmission GetTableAdmission(string tableLogicalName) =>
            tableLogicalName == Table ? Admission : RecordTableAdmission.Unregistered;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default)
        {
            EvaluateCalls.Add(dataverse.Calls.Count);
            Contexts.Add(context);
            Rows.AddRange(rows);
            foreach (var row in rows)
            {
                OnEvaluate?.Invoke(row);
            }

            IReadOnlyList<InvariantRowDecision> decisions = rows
                .Select(row => RejectSourceIds.Contains((string)row.Row[LandingColumns.SourceId])
                    ? InvariantRowDecision.Reject(RejectCode, "sprk_name", $"Name '{row.Row["sprk_name"]}' is not allowed", isLasting: true)
                    : InvariantRowDecision.Accept(DeriveFor?.Invoke(row) ?? Derive))
                .ToList();
            return Task.FromResult(decisions);
        }
    }

    /// <summary>A clock that moves only when the writer waits, by exactly that wait (no test sleeps).</summary>
    internal sealed class PacedClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly ConcurrentQueue<TimeSpan> _pending = new();
        private readonly List<TimeSpan> _waits = new();

        public IReadOnlyList<TimeSpan> Waits
        {
            get { lock (_waits) return _waits.ToList(); }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            lock (_waits) _waits.Add(dueTime);
            _pending.Enqueue(dueTime);
            return timer;
        }

        public async Task<T> RunAsync<T>(Task<T> task)
        {
            for (var spins = 0; !task.IsCompleted; spins++)
            {
                spins.Should().BeLessThan(5_000_000, "the write must settle");
                if (_pending.TryDequeue(out var due))
                    Advance(due);
                else
                    await Task.Yield();
            }

            return await task;
        }
    }

    /// <summary>A ledger that refuses to record once the token it is given is cancelled, as a staging-store call would.</summary>
    private sealed class CancellationHonouringLedger : IBulkWriteLedger
    {
        private readonly InMemoryBulkWriteLedger _inner = new();

        public Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
            Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default) =>
            _inner.ReadAsync(batchId, table, pass, level, round, ct);

        public Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _inner.RecordAsync(entry, ct);
        }

        public Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default) =>
            _inner.MarkStartedAsync(batchId, table, pass, level, round, ct);

        public Task<IReadOnlyList<BulkWriteCreatedRecord>> ReadCreatedAsync(Guid batchId, string table, CancellationToken ct = default) =>
            _inner.ReadCreatedAsync(batchId, table, ct);

        public Task RecordCreatedAsync(
            Guid batchId, string table, IReadOnlyList<BulkWriteCreatedRecord> records, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _inner.RecordCreatedAsync(batchId, table, records, ct);
        }
    }

    private static Task WhenCancelled(CancellationToken token)
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        token.Register(() => cancelled.TrySetResult());
        return cancelled.Task;
    }

    internal sealed class CapturingLogger : ILogger<BulkRecordWriter>
    {
        private readonly ConcurrentQueue<string> _lines = new();

        /// <summary>Each line's rendered text plus every structured value, so a value hidden in a placeholder is caught too.</summary>
        public IReadOnlyList<string> Text => _lines.ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join("|", pairs.Select(p => $"{p.Key}={p.Value}"))
                : string.Empty;
            _lines.Enqueue(formatter(state, exception) + " || " + values + " || " + exception);
        }
    }
}
