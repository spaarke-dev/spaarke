using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Release;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Catalog.EventTypeCatalogFixtures;

namespace Sprk.Bff.Api.Tests.Services.Rules.Catalog;

/// <summary>
/// spaarke-rules-engine-r1 task 301 (FR-06, design 6.7): the catalog sync keys <c>sprk_eventtype_ref</c> rows by code, updates labels and
/// outcomes, never changes a code and never deletes. The table is an in-memory fake that pages its reads and applies a write
/// transaction all or nothing.
/// </summary>
public sealed class EventTypeCatalogSyncTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static CatalogSet TwoKinds() => CatalogOf(
        [A("US.PAT.OA.NONFINAL.MAILED", "Non-final Office action mailed"), A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing")],
        [T("PAT.RESP.OA", "Respond to Office action", ("Completed", "US.PAT.OA.RESPONSE.FILED"), ("Abandoned", null), ("NotApplicable", null))]);

    [Fact(DisplayName = "AC1: syncing a catalog creates the missing codes, both kinds, with label, class, outcomes and release")]
    public async Task CreatesTheMissingCodes()
    {
        var table = new EventTypeTableFake();

        var result = await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);

        result.Should().Be(new EventTypeSyncResult(Created: 3, Adopted: 0, Updated: 0, Deactivated: 0, Reactivated: 0, Unchanged: 0, Rejected: 0, Duplicates: 0));
        table.Rows.Should().HaveCount(3);
        var action = table.Find(EventTypeCatalogKind.Action, "US.PAT.OA.NONFINAL.MAILED")!;
        action.GetAttributeValue<string>("sprk_name").Should().Be("Non-final Office action mailed");
        action.GetAttributeValue<string>("sprk_cataloglabel").Should().Be("Non-final Office action mailed");
        action.GetAttributeValue<string>("sprk_catalogclass").Should().Be("office");
        action.GetAttributeValue<string>("sprk_catalogreleaseid").Should().Be(ReleaseOne);
        action.Contains("sprk_completionoutcomes").Should().BeFalse("an Action type has no outcomes");
        action.GetAttributeValue<string>("sprk_catalogremovedin").Should().BeNull();
        var task = table.Find(EventTypeCatalogKind.Task, "PAT.RESP.OA")!;
        task.GetAttributeValue<string>("sprk_catalogclass").Should().Be("response");
        task.GetAttributeValue<string>("sprk_completionoutcomes").Should().Be(
            """[{"outcome":"Completed","completionAction":"US.PAT.OA.RESPONSE.FILED"},{"outcome":"Abandoned"},{"outcome":"NotApplicable"}]""");
        table.Rows.Should().OnlyContain(r => EventTypeTableFake.IsActive(r));
    }

    [Fact(DisplayName = "AC1: a created row's id is deterministic per (kind, code), and differs between the kinds")]
    public async Task CreatedIds_AreDeterministic_AndKindsAreSeparate()
    {
        var table = new EventTypeTableFake();
        var catalog = CatalogOf([A("ONE.CODE.ONE")], [T("TWO.CODE.ONE")]);

        await table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);

        table.Rows.Should().HaveCount(2);
        table.Find(EventTypeCatalogKind.Action, "ONE.CODE.ONE")!.Id.Should().Be(table.IdOf(EventTypeCatalogKind.Action, "ONE.CODE.ONE"));
        table.Find(EventTypeCatalogKind.Task, "TWO.CODE.ONE")!.Id.Should().Be(table.IdOf(EventTypeCatalogKind.Task, "TWO.CODE.ONE"));
        ReleaseManifestRow.EventTypeIdFor(100000000, "SAME.CODE").Should().NotBe(ReleaseManifestRow.EventTypeIdFor(100000001, "SAME.CODE"));
    }

    [Fact(DisplayName = "The code is the table's alternate key: a code used by both kinds, by two entries differing only in case, or by the Task row gets one row; the other entry is rejected, not created (a duplicate key would roll back its whole batch)")]
    public void CodeIsUniqueAcrossKinds_TheSecondEntryIsRejected()
    {
        // The loader's own check (CM-6) keeps a catalog from reaching this state, but the importer never runs it, so the sync decides.
        var desired = new List<DesiredEventType>
        {
            new(EventTypeCatalogKind.Action, "SHARED.CODE.ONE", "A", "office", null),
            new(EventTypeCatalogKind.Action, "CASE.CODE.ONE", "B", "office", null),
            new(EventTypeCatalogKind.Action, "OK.CODE.ONE", "C", "office", null),
            new(EventTypeCatalogKind.Task, "SHARED.CODE.ONE", "D", "response", null),
            new(EventTypeCatalogKind.Task, "case.code.one", "E", "response", null),
        };

        var plan = EventTypeSyncPlanner.Plan(ReleaseOne, desired, []);

        plan.Counts.Created.Should().Be(3);
        plan.Counts.Rejected.Should().Be(2, "the second claimant of a code (the other kind, or a case-only difference) is not created: the alternate key would roll the batch back");
        plan.Writes.Select(w => (string)w.Fields["sprk_eventtypecode"]!).Should().BeEquivalentTo(["SHARED.CODE.ONE", "CASE.CODE.ONE", "OK.CODE.ONE"]);
        plan.Writes.Should().OnlyContain(w => ((OptionSetValue)w.Fields["sprk_catalogkind"]!).Value == (int)EventTypeCatalogKind.Action);
    }

    [Fact(DisplayName = "AC1: a changed outcome set and class are updated; the row id and code stay")]
    public async Task UpdatesChangedOutcomes()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var before = table.Find(EventTypeCatalogKind.Task, "PAT.RESP.OA")!.Id;
        var next = CatalogOf(
            [A("US.PAT.OA.NONFINAL.MAILED", "Non-final Office action mailed"), A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing"), A("US.PAT.EXT.FILED", "Extension filed", "filing")],
            [T("PAT.RESP.OA", "Respond to Office action", ("Completed", "US.PAT.OA.RESPONSE.FILED"), ("Extended", "US.PAT.EXT.FILED"), ("NotApplicable", null))]);

        var result = await table.NewSync().SyncAsync(ReleaseTwo, next, Ct);

        result.Created.Should().Be(1, "only the new extension Action type");
        result.Updated.Should().Be(1);
        result.Unchanged.Should().Be(2);
        var task = table.Find(EventTypeCatalogKind.Task, "PAT.RESP.OA")!;
        task.Id.Should().Be(before);
        task.GetAttributeValue<string>("sprk_completionoutcomes").Should().Be(
            """[{"outcome":"Completed","completionAction":"US.PAT.OA.RESPONSE.FILED"},{"outcome":"Extended","completionAction":"US.PAT.EXT.FILED"},{"outcome":"NotApplicable"}]""");
        task.GetAttributeValue<string>("sprk_catalogreleaseid").Should().Be(ReleaseTwo, "the release that changed the row stamps it");
        table.Find(EventTypeCatalogKind.Action, "US.PAT.OA.RESPONSE.FILED")!.GetAttributeValue<string>("sprk_catalogreleaseid")
            .Should().Be(ReleaseOne, "a release that changed nothing on a row does not stamp it");
    }

    [Fact(DisplayName = "AC3: a label change keeps the code and the row id, and the name follows it")]
    public async Task LabelChange_KeepsCodeAndId()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, CatalogOf(A("DE.PAT.GRANT.NOTICE", "Notice of grant")), Ct);
        var row = table.Find(EventTypeCatalogKind.Action, "DE.PAT.GRANT.NOTICE")!;
        var id = row.Id;

        var result = await table.NewSync().SyncAsync(ReleaseTwo, CatalogOf(A("DE.PAT.GRANT.NOTICE", "Grant notice (DPMA)")), Ct);

        result.Updated.Should().Be(1);
        result.Created.Should().Be(0);
        table.Rows.Should().ContainSingle();
        var after = table.Find(EventTypeCatalogKind.Action, "DE.PAT.GRANT.NOTICE")!;
        after.Id.Should().Be(id);
        after.GetAttributeValue<string>("sprk_eventtypecode").Should().Be("DE.PAT.GRANT.NOTICE");
        after.GetAttributeValue<string>("sprk_name").Should().Be("Grant notice (DPMA)");
        after.GetAttributeValue<string>("sprk_cataloglabel").Should().Be("Grant notice (DPMA)");
    }

    [Fact(DisplayName = "AC3 (design 6.7): a name a firm renamed is not overwritten by a catalog label change; the catalog label still moves")]
    public async Task FirmRename_IsNotOverwritten()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, CatalogOf(A("DE.PAT.GRANT.NOTICE", "Notice of grant")), Ct);
        table.Find(EventTypeCatalogKind.Action, "DE.PAT.GRANT.NOTICE")!["sprk_name"] = "Our grant letter";

        await table.NewSync().SyncAsync(ReleaseTwo, CatalogOf(A("DE.PAT.GRANT.NOTICE", "Grant notice (DPMA)")), Ct);

        var row = table.Find(EventTypeCatalogKind.Action, "DE.PAT.GRANT.NOTICE")!;
        row.GetAttributeValue<string>("sprk_name").Should().Be("Our grant letter");
        row.GetAttributeValue<string>("sprk_cataloglabel").Should().Be("Grant notice (DPMA)");
    }

    [Fact(DisplayName = "AC4: re-syncing the same catalog is a no-op: nothing is read-modified, no write is sent")]
    public async Task ResyncSameCatalog_IsNoOp()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var writesBefore = table.Requests.Count;
        var snapshot = table.Rows.OrderBy(r => r.Id).Select(r => string.Join("|", r.Attributes.OrderBy(a => a.Key).Select(a => a.Key + "=" + Render(a.Value)))).ToList();

        var again = await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var newerRelease = await table.NewSync().SyncAsync(ReleaseTwo, TwoKinds(), Ct);

        again.Should().Be(new EventTypeSyncResult(0, 0, 0, 0, 0, Unchanged: 3, 0, 0));
        newerRelease.Writes.Should().Be(0, "an identical catalog under a newer release changes no row");
        table.Requests.Count.Should().Be(writesBefore);
        table.Rows.OrderBy(r => r.Id).Select(r => string.Join("|", r.Attributes.OrderBy(a => a.Key).Select(a => a.Key + "=" + Render(a.Value)))).Should().Equal(snapshot);
    }

    [Fact(DisplayName = "AC2 (negative): a code the catalog dropped is deactivated and marked, never deleted; the row and its code stay")]
    public async Task RemovedCode_IsDeactivated_NeverDeleted()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var id = table.IdOf(EventTypeCatalogKind.Action, "US.PAT.OA.NONFINAL.MAILED");

        var result = await table.NewSync().SyncAsync(
            ReleaseTwo, CatalogOf([A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing")], [T("PAT.RESP.OA", "Respond to Office action", ("Completed", "US.PAT.OA.RESPONSE.FILED"), ("Abandoned", null), ("NotApplicable", null))]), Ct);

        result.Deactivated.Should().Be(1);
        table.Rows.Should().HaveCount(3, "no row is deleted");
        var row = table.Row(id);
        EventTypeTableFake.IsActive(row).Should().BeFalse();
        row.GetAttributeValue<OptionSetValue>("statuscode")!.Value.Should().Be(2);
        row.GetAttributeValue<string>("sprk_catalogremovedin").Should().Be(ReleaseTwo);
        row.GetAttributeValue<string>("sprk_eventtypecode").Should().Be("US.PAT.OA.NONFINAL.MAILED");
        row.GetAttributeValue<string>("sprk_name").Should().Be("Non-final Office action mailed");
        table.Requests.Should().NotContain(r => r is DeleteRequest);
    }

    [Fact(DisplayName = "AC2: a dropped code is deactivated once; a second sync of the same catalog changes nothing")]
    public async Task RemovedCode_SecondSync_IsNoOp()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var smaller = CatalogOf(A("US.PAT.OA.NONFINAL.MAILED", "Non-final Office action mailed"));
        await table.NewSync().SyncAsync(ReleaseTwo, smaller, Ct);
        var requests = table.Requests.Count;

        var again = await table.NewSync().SyncAsync(ReleaseTwo, smaller, Ct);

        again.Writes.Should().Be(0);
        table.Requests.Count.Should().Be(requests);
    }

    [Fact(DisplayName = "A code that comes back is reactivated and its removal mark cleared")]
    public async Task ReturningCode_IsReactivated()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        await table.NewSync().SyncAsync(ReleaseTwo, CatalogOf(A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing")), Ct);
        var id = table.IdOf(EventTypeCatalogKind.Task, "PAT.RESP.OA");
        EventTypeTableFake.IsActive(table.Row(id)).Should().BeFalse();

        var result = await table.NewSync().SyncAsync("docketing/test/2027.Q1.3", TwoKinds(), Ct);

        result.Reactivated.Should().Be(2, "the Task type and the other Action type");
        result.Created.Should().Be(0);
        var row = table.Row(id);
        EventTypeTableFake.IsActive(row).Should().BeTrue();
        row.GetAttributeValue<OptionSetValue>("statuscode")!.Value.Should().Be(1);
        row.Contains("sprk_catalogremovedin").Should().BeFalse();
        row.GetAttributeValue<string>("sprk_catalogreleaseid").Should().Be("docketing/test/2027.Q1.3");
    }

    [Fact(DisplayName = "A row an administrator deactivated by hand is left inactive while its code is listed, and when it is not (must not fire)")]
    public async Task AdminDeactivatedRow_IsNotReactivated()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);
        var id = table.IdOf(EventTypeCatalogKind.Action, "US.PAT.OA.NONFINAL.MAILED");
        table.Row(id)["statecode"] = new OptionSetValue(1);

        var listed = await table.NewSync().SyncAsync(ReleaseTwo, TwoKinds(), Ct);
        var dropped = await table.NewSync().SyncAsync("docketing/test/2027.Q1.3", CatalogOf(A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing")), Ct);

        listed.Writes.Should().Be(0);
        EventTypeTableFake.IsActive(table.Row(id)).Should().BeFalse();
        table.Row(id).Contains("sprk_catalogremovedin").Should().BeFalse("it was never active to deactivate, so it is not marked removed");
        dropped.Deactivated.Should().Be(1, "only the Task type, which was still active");
    }

    [Fact(DisplayName = "AC5 (negative): a changed code is a different code: a new row is created, the old row keeps its code and is deactivated")]
    public async Task ChangedCode_NeverRewritesTheOldCode()
    {
        var table = new EventTypeTableFake();
        await table.NewSync().SyncAsync(ReleaseOne, CatalogOf(A("US.PAT.OA.NONFINAL.MAILED", "Non-final Office action mailed")), Ct);
        var oldId = table.IdOf(EventTypeCatalogKind.Action, "US.PAT.OA.NONFINAL.MAILED");

        // The same Action type "renamed" in its code (here: lower-cased, and a different segment), which the catalog schema forbids as a rename.
        var result = await table.NewSync().SyncAsync(ReleaseTwo, CatalogOf(A("US.PAT.OA.NONFINAL.ISSUED", "Non-final Office action mailed")), Ct);

        result.Created.Should().Be(1);
        result.Deactivated.Should().Be(1);
        table.Row(oldId).GetAttributeValue<string>("sprk_eventtypecode").Should().Be("US.PAT.OA.NONFINAL.MAILED");
        table.Find(EventTypeCatalogKind.Action, "US.PAT.OA.NONFINAL.ISSUED")!.Id.Should().NotBe(oldId);
    }

    [Fact(DisplayName = "AC5 (negative): over a full life of creates, updates, drops and returns, no write ever carries the code column of an existing row")]
    public async Task NoUpdateEverWritesTheCodeColumn()
    {
        var table = new EventTypeTableFake();
        var sync = table.NewSync();
        await sync.SyncAsync(ReleaseOne, TwoKinds(), Ct);
        await sync.SyncAsync(ReleaseTwo, CatalogOf([A("US.PAT.OA.NONFINAL.MAILED", "Renamed label"), A("US.PAT.OA.RESPONSE.FILED", "Response filed", "instruction")], []), Ct);
        await sync.SyncAsync("docketing/test/2027.Q1.3", TwoKinds(), Ct);

        var updates = table.Requests.OfType<UpdateRequest>().ToList();
        updates.Should().NotBeEmpty();
        updates.Should().OnlyContain(u => !u.Target.Contains("sprk_eventtypecode"), "the code is identity: only a create writes it");
        updates.Should().OnlyContain(u => !u.Target.Contains("sprk_catalogkind"), "the kind of an existing row never changes either");
        table.Requests.OfType<CreateRequest>().Should().OnlyContain(c => c.Target.Contains("sprk_eventtypecode"));
    }

    [Fact(DisplayName = "405ad: the outcomes column holds what each outcome records; a notPayableAction is not an outcome's, so the column keeps its text")]
    public void TheOutcomesColumn_LeavesTheNotPayableActionOut()
    {
        var task = CatalogOf([A("US.PAT.FEE.PAID", "Fee paid", "completion")], [T("PAT.FEE", "Pay the fee", ("Completed", "US.PAT.FEE.PAID"), ("NotApplicable", null))]).FindTaskType("PAT.FEE")!;

        EventTypeCatalogSync.OutcomesJson(task with { NotPayableActionCode = "US.PAT.FEE.NOT_PAYABLE" })
            .Should().Be("""[{"outcome":"Completed","completionAction":"US.PAT.FEE.PAID"},{"outcome":"NotApplicable"}]""").And.Be(EventTypeCatalogSync.OutcomesJson(task));
    }

    [Fact(DisplayName = "A hand-maintained row with a catalog code is taken over, keeping its own name; a code in both kinds is not taken over and its entries are rejected (no second row)")]
    public async Task HandMadeRows_AreAdoptedOnlyWhenUnambiguous()
    {
        var table = new EventTypeTableFake();
        var adopted = table.AddHandMade("Respond to OA (our name)", "PAT.RESP.OA");
        table.AddHandMade("Both kinds", "BOTH.CODE.ONE");
        var catalog = CatalogOf(
            [A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing"), A("BOTH.CODE.ONE")],
            [T("PAT.RESP.OA", "Respond to Office action", ("Completed", "US.PAT.OA.RESPONSE.FILED")), T("BOTH.CODE.ONE")]);

        var plan = EventTypeSyncPlanner.Plan(ReleaseOne, EventTypeCatalogSync.DesiredOf(catalog), table.Rows.Select(EventTypeCatalogSync.Read).ToList());
        var act = () => table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);
        await act.Should().ThrowAsync<InvalidOperationException>();
        var result = plan.Counts;

        result.Adopted.Should().Be(1);
        result.Created.Should().Be(1);
        result.Rejected.Should().Be(2, "the code both kinds use is held by a hand-made row neither may take, and a second row would break the alternate key");
        table.Row(adopted.Id).GetAttributeValue<string>("sprk_name").Should().Be("Respond to OA (our name)");
        table.Row(adopted.Id).GetAttributeValue<OptionSetValue>("sprk_catalogkind")!.Value.Should().Be((int)EventTypeCatalogKind.Task);
        table.Row(adopted.Id).GetAttributeValue<string>("sprk_cataloglabel").Should().Be("Respond to Office action");
        table.Rows.Count(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "BOTH.CODE.ONE").Should().Be(1, "the hand-made row stays as it is");
        table.Row(table.Rows.Single(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "BOTH.CODE.ONE").Id).Contains("sprk_catalogkind").Should().BeFalse();
    }

    [Fact(DisplayName = "The Task row every event binds, and a row with no code, are never touched (negative)")]
    public async Task TheTaskRow_IsNeverTouched()
    {
        var table = new EventTypeTableFake();
        var task = table.AddHandMade("Task", "PAT.RESP.OA", EventTypeRef.Task);
        var unnamed = table.AddHandMade("No code at all", null);
        var other = table.AddHandMade("Reminder", "REMINDER");
        var before = (task.Attributes.Count, unnamed.Attributes.Count, other.Attributes.Count);

        var catalog = CatalogOf([A("US.PAT.OA.RESPONSE.FILED", "Response filed", "filing")], [T("PAT.RESP.OA", "Respond", ("Completed", "US.PAT.OA.RESPONSE.FILED"))]);
        var result = EventTypeSyncPlanner.Plan(ReleaseOne, EventTypeCatalogSync.DesiredOf(catalog), table.Rows.Select(EventTypeCatalogSync.Read).ToList()).Counts;
        var act = () => table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);
        await act.Should().ThrowAsync<InvalidOperationException>();

        result.Adopted.Should().Be(0);
        result.Created.Should().Be(1);
        result.Rejected.Should().Be(1, "a Task type whose code is the Task row's code cannot take it over and cannot have a second row (alternate key)");
        (table.Row(EventTypeRef.Task).Attributes.Count, table.Row(unnamed.Id).Attributes.Count, table.Row(other.Id).Attributes.Count).Should().Be(before);
        table.Requests.OfType<UpdateRequest>().Should().NotContain(u => u.Target.Id == EventTypeRef.Task || u.Target.Id == unnamed.Id || u.Target.Id == other.Id);
    }

    [Fact(DisplayName = "A hand-maintained row whose code the catalog does not list is left alone: only catalog rows are ever deactivated (negative)")]
    public async Task HandMadeRows_AreNeverDeactivated()
    {
        var table = new EventTypeTableFake();
        var mine = table.AddHandMade("Reminder", "REMINDER");

        var result = await table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);

        result.Deactivated.Should().Be(0);
        EventTypeTableFake.IsActive(table.Row(mine.Id)).Should().BeTrue();
        table.Row(mine.Id).Contains("sprk_catalogkind").Should().BeFalse();
    }

    [Fact(DisplayName = "Two rows found for one code: the row under the deterministic id is the one kept, the other is left alone and counted")]
    public async Task DuplicateRows_KeepTheDeterministicOne()
    {
        var table = new EventTypeTableFake();
        var kept = table.AddCatalogRow(EventTypeCatalogKind.Action, "DE.PAT.GRANT.NOTICE", "Old label", ReleaseOne);
        var other = new Entity("sprk_eventtype_ref", Guid.NewGuid());
        foreach (var attribute in kept.Attributes) { other[attribute.Key] = attribute.Value; }
        table.AddRaw(other);

        var result = await table.NewSync().SyncAsync(ReleaseTwo, CatalogOf(A("DE.PAT.GRANT.NOTICE", "New label")), Ct);

        result.Duplicates.Should().Be(1);
        result.Updated.Should().Be(1);
        table.Row(kept.Id).GetAttributeValue<string>("sprk_name").Should().Be("New label");
        table.Row(other.Id).GetAttributeValue<string>("sprk_name").Should().Be("Old label");
    }

    [Fact(DisplayName = "Scale: the full release's shape (3,000 types, every jurisdiction, 100-character codes) is read in pages and written in bounded transactions; a re-sync writes nothing")]
    public async Task FullReleaseScale_PagesAndBatches()
    {
        var jurisdictions = Enumerable.Range(0, 200).Select(i => "J" + i.ToString("D3")).ToList();
        var actions = jurisdictions.SelectMany(j => Enumerable.Range(0, 10).Select(n => A($"{j}.PAT.EVENT_{n:D2}", $"{j} event {n}"))).ToList();
        var longCode = "J999.PAT." + new string('X', 100 - "J999.PAT.".Length);
        longCode.Length.Should().Be(100);
        actions.Add(A(longCode, "The longest code the column holds"));
        var tasks = jurisdictions.SelectMany(j => Enumerable.Range(0, 5).Select(n => T($"{j}.TASK_{n:D2}", $"{j} task {n}", ("Completed", $"{j}.PAT.EVENT_00"), ("Abandoned", null), ("NotApplicable", null)))).ToList();
        var catalog = CatalogOf(actions, tasks);
        var table = new EventTypeTableFake { ServerPageLimit = 700 };

        var first = await table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);

        first.Created.Should().Be(2001 + 1000);
        table.Rows.Should().HaveCount(3001);
        table.Batches.Should().OnlyContain(n => n <= EventTypeCatalogSync.WriteBatchSize);
        table.Batches.Sum().Should().Be(3001);
        table.Batches.Count.Should().Be((3001 + EventTypeCatalogSync.WriteBatchSize - 1) / EventTypeCatalogSync.WriteBatchSize);
        table.Find(EventTypeCatalogKind.Action, longCode).Should().NotBeNull("a 100-character code fits sprk_eventtypecode exactly");
        table.Rows.Select(r => r.GetAttributeValue<string>("sprk_eventtypecode").Length).Max().Should().BeLessThanOrEqualTo(100);

        table.Batches.Clear();
        table.Reads = 0;
        var second = await table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);

        second.Unchanged.Should().Be(3001);
        second.Writes.Should().Be(0);
        table.Batches.Should().BeEmpty();
        table.Reads.Should().Be(5, "3,001 rows at 700 per page: the read follows the paging cookie to the end");
    }

    [Fact(DisplayName = "Scale: dropping a whole jurisdiction deactivates its types in bounded transactions and nothing else")]
    public async Task DroppingAJurisdiction_IsBounded()
    {
        var table = new EventTypeTableFake { ServerPageLimit = 500 };
        CatalogSet Of(int jurisdictions) => CatalogOf(
            Enumerable.Range(0, jurisdictions).SelectMany(j => Enumerable.Range(0, 300).Select(n => A($"J{j:D3}.PAT.EVENT_{n:D3}"))), []);
        await table.NewSync().SyncAsync(ReleaseOne, Of(3), Ct);
        table.Batches.Clear();

        var result = await table.NewSync().SyncAsync(ReleaseTwo, Of(2), Ct);

        result.Deactivated.Should().Be(300);
        result.Unchanged.Should().Be(600);
        table.Batches.Should().Equal(200, 100);
        table.Rows.Count(EventTypeTableFake.IsActive).Should().Be(600);
        table.Rows.Should().HaveCount(900);
    }

    [Fact(DisplayName = "The planner skips an entry the columns cannot hold (code over 100, label over 850) and counts it as rejected; it is not read as a removed code")]
    public void OversizeEntries_AreReported_NotSilentlyDropped()
    {
        var tooLong = "X.PAT." + new string('Y', 101);
        // The loader forbids a code over 100 characters, so this reaches the sync only by way of its own check; build the plan directly.
        var desired = new List<DesiredEventType>
        {
            new(EventTypeCatalogKind.Action, "OK.CODE.ONE", "Fine", "office", null),
            new(EventTypeCatalogKind.Action, tooLong, "Too long", "office", null),
            new(EventTypeCatalogKind.Action, "LABEL.TOO.LONG", new string('L', 851), "office", null),
        };
        var existing = new List<ExistingEventType>
        {
            new(Guid.NewGuid(), "Kept", "LABEL.TOO.LONG", (int)EventTypeCatalogKind.Action, "office", null, "Kept", ReleaseOne, null, true),
        };

        var plan = EventTypeSyncPlanner.Plan(ReleaseTwo, desired, existing);

        plan.Counts.Rejected.Should().Be(2);
        plan.Counts.Created.Should().Be(1);
        plan.Counts.Deactivated.Should().Be(0, "a rejected entry is not a removed one");
        plan.Writes.Should().ContainSingle();
    }

    [Fact(DisplayName = "A failed write batch stops the sync with the fault, keeps the earlier batches, and a re-run finishes the job")]
    public async Task FailedBatch_IsResumable()
    {
        var table = new EventTypeTableFake();
        var catalog = CatalogOf(Enumerable.Range(0, 450).Select(n => A($"J001.PAT.EVENT_{n:D3}")), []);
        table.FailAtBatchNumber = 2; // batches of 200, 200 and 50: the first lands, the second faults

        var act = () => table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);

        await act.Should().ThrowAsync<DataverseTransactionException>();
        table.Rows.Should().HaveCount(200, "the first batch committed and the failed one changed nothing");
        table.Batches.Should().Equal(200, 200);

        table.FailAtBatchNumber = null;
        var rerun = await table.NewSync().SyncAsync(ReleaseOne, catalog, Ct);

        rerun.Created.Should().Be(250);
        rerun.Unchanged.Should().Be(200);
        table.Rows.Should().HaveCount(450);
    }

    [Fact(DisplayName = "A fault reading the table (the schema script not applied: a column is missing) propagates; nothing is written")]
    public async Task ReadFault_Propagates()
    {
        var table = new EventTypeTableFake { FailReads = new InvalidOperationException("sprk_catalogkind does not exist") };

        var act = () => table.NewSync().SyncAsync(ReleaseOne, TwoKinds(), Ct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*sprk_catalogkind*");
        table.Requests.Should().BeEmpty();
    }

    private static string Render(object? value) => value switch
    {
        OptionSetValue o => o.Value.ToString(),
        null => "<null>",
        _ => value.ToString() ?? string.Empty,
    };
}
