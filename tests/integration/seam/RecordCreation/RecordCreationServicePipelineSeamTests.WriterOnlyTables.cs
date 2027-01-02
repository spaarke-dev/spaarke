using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// field-mapping-server-write-path-r1 task 042c fix round 4 (owner decision 2026-11-04, ontology D-204): a Signal, a Decision
/// Record and a Budget Revision are created only by their writers. The general create refuses the three tables
/// (<see cref="RecordTableRule.CreatedOnlyByItsWriter"/>) at the start of its pipeline, for the caller and the system principal,
/// with the refusal of a table it does not create (400 <c>record_creation.table_unsupported</c>), before anything is read,
/// mapped, checked or written. Driven through this harness's journal, which records every dependency call as it happens.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>The three tables and the three ways in: a caller's Web API body (the route's shape), a caller's mapped item (the
    /// chat's and the decision executors' shape) and a system principal's mapped item.</summary>
    public static readonly TheoryData<string, string> WriterOnlyCreates = new()
    {
        { "sprk_signal", "caller-webapi" }, { "sprk_signal", "caller-mapped" }, { "sprk_signal", "system" },
        { "sprk_decisionrecord", "caller-webapi" }, { "sprk_decisionrecord", "caller-mapped" }, { "sprk_decisionrecord", "system" },
        { "sprk_budgetrevision", "caller-webapi" }, { "sprk_budgetrevision", "caller-mapped" }, { "sprk_budgetrevision", "system" },
        { "sprk_invoicecorrection", "caller-webapi" }, { "sprk_invoicecorrection", "caller-mapped" }, { "sprk_invoicecorrection", "system" },
        // spaarke-data-onboarding-r1 task 036b (uac-r2 gate review): an import batch is created only by its writers.
        { "sprk_importbatch", "caller-webapi" }, { "sprk_importbatch", "caller-mapped" }, { "sprk_importbatch", "system" },
        { "sprk_processingjob", "caller-webapi" }, { "sprk_processingjob", "caller-mapped" }, { "sprk_processingjob", "system" },
        { "sprk_rulesimulation", "caller-webapi" }, { "sprk_rulesimulation", "caller-mapped" }, { "sprk_rulesimulation", "system" },
        { "sprk_docketreminder", "caller-webapi" }, { "sprk_docketreminder", "caller-mapped" }, { "sprk_docketreminder", "system" },
        { "sprk_renewalcheck", "caller-webapi" }, { "sprk_renewalcheck", "caller-mapped" }, { "sprk_renewalcheck", "system" },
        // spaarke-rules-engine-r1 task 418 (uac-r2 pass 1 item 2): registered for their rule columns only (GenericCreateOnlyRefused); the create stays refused.
        { "sprk_policy", "caller-webapi" }, { "sprk_policy", "caller-mapped" }, { "sprk_policy", "system" },
        { "sprk_policyversion", "caller-webapi" }, { "sprk_policyversion", "caller-mapped" }, { "sprk_policyversion", "system" },
        { "sprk_notificationoutbox", "caller-webapi" }, { "sprk_notificationoutbox", "caller-mapped" }, { "sprk_notificationoutbox", "system" },
    };

    [Theory(DisplayName = "042c fix round 4 (D-204, must fire): a create of a table only its writer creates is refused before any read, for the caller and the system principal")]
    [MemberData(nameof(WriterOnlyCreates))]
    public async Task CreateAsync_ATableOnlyItsWriterCreates_IsRefused_BeforeAnyReadOrWrite(string table, string way)
    {
        var (request, principal) = WriterOnlyRequest(table, way);

        var outcome = await Service().CreateAsync(request, principal, CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Invalid);
        outcome.Refusal.Code.Should().Be(RecordCreationRefusal.TableUnsupportedCode);
        outcome.Refusal.Detail.Should().Be($"'{table}' records are not created here.");
        var problem = Problem(outcome, table);
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Extensions["errorCode"].Should().Be(RecordCreationRefusal.TableUnsupportedCode);

        // Nothing written, and nothing needed: no question as the caller (not even WhoAmI), no owner, no pre-write rule, no
        // app-only read or write, no re-stamp, no sharee mirror, no event.
        _createAttempts.Should().BeEmpty();
        _creates.Should().BeEmpty();
        _journal.Should().BeEmpty("refused before the pipeline asks anything");
        _restampReads.Should().BeEmpty();
        _appOnly.Invocations.Should().BeEmpty();
        _readBack.Invocations.Should().BeEmpty();
        _scripted.Posts.Should().BeEmpty();
        _scripted.Patches.Should().BeEmpty();
        _publisher.Published.Should().BeEmpty();
        outcome.Steps.Should().BeEmpty("no step began");
    }

    [Theory(DisplayName = "042c fix round 4 (D-204): the refusal is a table the service does not create, word for word")]
    [InlineData("sprk_signal")]
    [InlineData("sprk_decisionrecord")]
    [InlineData("sprk_budgetrevision")]
    [InlineData("sprk_invoicecorrection")]
    [InlineData("sprk_importbatch")]
    [InlineData("sprk_processingjob")]
    [InlineData("sprk_rulesimulation")]
    [InlineData("sprk_docketreminder")]
    [InlineData("sprk_renewalcheck")]
    [InlineData("sprk_notificationoutbox")]
    public async Task CreateAsync_ATableOnlyItsWriterCreates_IsRefusedAsAnUnregisteredTableIs(string table)
    {
        const string unregistered = "sprk_notregisteredfixture";
        var refused = await Service().CreateAsync(WriterOnlyRequest(table, "system").Request, RecordCreationPrincipal.ForSystem(),
            CancellationToken.None);
        var unknown = await Service().CreateAsync(WriterOnlyRequest(unregistered, "system").Request, RecordCreationPrincipal.ForSystem(),
            CancellationToken.None);

        RecordTableRules.Find(unregistered).Should().BeNull("the fixture table is unregistered");
        refused.Refusal!.Kind.Should().Be(unknown.Refusal!.Kind);
        refused.Refusal.Code.Should().Be(unknown.Refusal.Code);
        refused.Refusal.Detail.Should().Be(unknown.Refusal.Detail.Replace(unregistered, table, StringComparison.Ordinal));
        refused.Steps.Should().Equal(unknown.Steps);
    }

    [Fact(DisplayName = "042c fix round 4 (D-204, must not fire): another child table, an event, is still created")]
    public async Task CreateAsync_AnEvent_IsStillCreated_TheRefusalDoesNotFire()
    {
        var outcome = await Service().CreateAsync(
            WebApiRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_RegardingMatter_bind = $"/sprk_matters({OrdinaryMatter:D})" }),
            AsCaller(), CancellationToken.None);

        RecordTableRules.Get("sprk_event").CreatedOnlyByItsWriter.Should().BeFalse();
        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle().Which.Table.Should().Be("sprk_event");
        Owner(_creates[0].Fields).Should().Be(Directory.ChildTeam);
    }

    // ── ebilling-r1 task 164a-1 (uac-r2 Q6): an invoice line's generic create alone is refused ─────────────────────────
    // RecordTableRule.GenericCreateOnlyRefused: the same refusal, at the same point, as the three writer-only tables, while the
    // line's update and delete stay open (CreatedOnlyByItsWriter is false; D-96's detach / move / re-attach updates it).

    [Theory(DisplayName = "164a-1 (must fire): a create of an invoice line is refused before any read, for the caller and the system principal")]
    [InlineData("caller-webapi")]
    [InlineData("caller-mapped")]
    [InlineData("system")]
    public async Task CreateAsync_AnInvoiceLine_IsRefused_BeforeAnyReadOrWrite(string way)
    {
        var rule = RecordTableRules.Get("sprk_billingevent");
        rule.GenericCreateRefused.Should().BeTrue();
        rule.CreatedOnlyByItsWriter.Should().BeFalse("create only: the line's update and delete are not refused");

        await CreateAsync_ATableOnlyItsWriterCreates_IsRefused_BeforeAnyReadOrWrite("sprk_billingevent", way);
    }

    [Fact(DisplayName = "164a-1: an invoice line's refusal is a table the service does not create, word for word")]
    public Task CreateAsync_AnInvoiceLine_IsRefusedAsAnUnregisteredTableIs() =>
        CreateAsync_ATableOnlyItsWriterCreates_IsRefusedAsAnUnregisteredTableIs("sprk_billingevent");

    [Fact(DisplayName = "164a-1 (must not fire): another table's create, an event, is unaffected by the invoice line's refusal")]
    public async Task CreateAsync_AnEvent_IsStillCreated_TheInvoiceLineRefusalDoesNotFire()
    {
        RecordTableRules.Get("sprk_event").GenericCreateRefused.Should().BeFalse();

        await CreateAsync_AnEvent_IsStillCreated_TheRefusalDoesNotFire();
    }

    // ── spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): each column that decides whether a batch may load ─────────

    public static TheoryData<string, string> ImportBatchColumnsAndWays()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in Spaarke.Dataverse.Onboarding.ImportBatchSecuredColumns.All)
        {
            foreach (var way in new[] { "caller-webapi", "caller-mapped", "system" }) data.Add(column, way);
        }

        return data;
    }

    [Theory(DisplayName = "049 (must fire): a create of an import batch carrying a secured column is refused before any read, for the caller and the system principal")]
    [MemberData(nameof(ImportBatchColumnsAndWays))]
    public async Task CreateAsync_AnImportBatchCarryingASecuredColumn_IsRefused(string column, string way)
    {
        const string table = ImportBatchSecuredColumnCases.Table;
        var (key, value) = ImportBatchSecuredColumnCases.WebApiProperty(column);
        var body = new Dictionary<string, object?> { [key] = value };
        RecordCreationPayload payload = way == "caller-webapi"
            ? new RecordCreationPayload.WebApi(JsonSerializer.SerializeToElement(body))
            : new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(JsonSerializer.Serialize(body), [column])
            {
                Lookups = ImportBatchSecuredColumnCases.LookupOf(column) is { } lookup
                    ? [new DataverseWriteItemMapper.MappedLookup(column, lookup.Table, lookup.Set, lookup.Id)]
                    : [],
            });

        var outcome = await Service().CreateAsync(new RecordCreationRequest(table, payload) { CorrelationId = FixedCorrelation },
            way == "system" ? RecordCreationPrincipal.ForSystem() : AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.TableUnsupportedCode);
        outcome.Refusal.Detail.Should().Be($"'{table}' records are not created here.");
        _createAttempts.Should().BeEmpty();
        _journal.Should().BeEmpty("refused before the pipeline asks anything");
        _scripted.Posts.Should().BeEmpty();
        _scripted.Patches.Should().BeEmpty();
    }

    /// <summary>A create of <paramref name="table"/> filed under the Secure matter, the way <paramref name="way"/> names.</summary>
    private (RecordCreationRequest Request, RecordCreationPrincipal Principal) WriterOnlyRequest(string table, string way)
    {
        if (way == "caller-webapi")
        {
            return (WebApiRequest(table, new { sprk_name = "Written by hand", sprk_Matter_bind = $"/sprk_matters({SecureMatter:D})" }),
                AsCaller());
        }

        var item = new DataverseWriteItemMapper.MappedItem(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["sprk_name"] = "Written by hand",
                ["sprk_Matter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            }),
            ["sprk_name", "sprk_matter"])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_matter", "sprk_matter", "sprk_matters", SecureMatter)],
        };
        var request = new RecordCreationRequest(table, new RecordCreationPayload.Mapped(item)) { CorrelationId = FixedCorrelation };
        return (request, way == "system" ? RecordCreationPrincipal.ForSystem() : AsCaller());
    }
}
