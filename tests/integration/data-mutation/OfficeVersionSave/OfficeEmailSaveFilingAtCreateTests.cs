// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155b-2 (#3879) — the Outlook .eml an Office save creates for an email whose
//     communication C already exists takes C's filing when C is a Resolved email (the create-time helper's plan), is refused before
//     any write when the caller may not file to every record of that filing (M5) or the plan cannot be decided, and otherwise stays
//     on the pane's pick (owner D3) with the Access Permission the shared new-document decision gives it (M6). Closed test set:
//     projects/spaarkeai-word-add-in-r1/notes/155-notes.md §6.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155b-2: the Office email save over the shared host (<see cref="OfficeVersionSaveTestWebAppFactory"/>), with the email
/// capture reconciling to an existing C on demand (<see cref="EmailFilingSaveHost"/>). The REAL route, filter, <c>OfficeService</c>,
/// create-time helper (<c>EmailDocumentFilingMirror.CreateFiling</c>) and persistence run; C, its parents and the caller's rights are
/// the host's seeded facts (<see cref="OfficeEmailFilingFacts"/>).
/// </summary>
[Trait("status", "task-155b2-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingAtCreateTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingAtCreateTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    // ── 1. C Resolved to X, pick Y ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolvedToX_PickY_TheEmlCarriesX_DirectAndRelated_WithXsContainerAndOwner_CIsUnchanged_AndEmailFiledToNamesX()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association.Should().NotBeNull();
        created.Association!.Field.LogicalName.Should().Be("sprk_project", "X's primary goes to its direct column");
        created.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "the mapping source is the record written: X, never the pick");
        created.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent));
        created.RelatedCommunicationId.Should().Be(host.CommunicationId, "the .eml stays linked to C in the same create");
        created.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam, "the plan's owner, not the pick's");
        created.ContainerId.Should().Be(EmailFilingSaveHost.XContainer, "the container is X's primary record's");
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the plan's Access Permission");
        created.AccessInheritanceRecord.Should().NotBeNullOrEmpty("written with its record in the same create");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");

        var filedTo = (await host.BodyAsync(response))["emailFiledTo"];
        filedTo.Should().NotBeNull("the plan's primary is not the pick");
        filedTo!["entityType"]!.GetValue<string>().Should().Be("sprk_project");
        filedTo["id"]!.GetValue<Guid>().Should().Be(EmailFilingSaveHost.X);
        filedTo["name"]!.GetValue<string>().Should().Be(EmailFilingSaveHost.XName);
    }

    // ── 2-4. M5: refused before any write, with the filter's exact 403 ─────────────────────────────────────────────

    [Fact]
    public async Task TheCallerCannotReadX_IsRefused_WithTheFiltersExact403_NamingThePicksType_NothingWritten_XNotNamed()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.X, DataverseAccessRightsMapper.FromAccessRightsString("AppendToAccess"));

        var refused = await host.SaveAsync();

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = await refused.Content.ReadAsStringAsync();
        host.ShouldHaveWrittenNothing();
        body.Should().NotContain(EmailFilingSaveHost.X.ToString()).And.NotContain("sprk_project").And.NotContain(EmailFilingSaveHost.XName);

        // The filter's own 403 for a pick the caller may not file to, on the same host: the body is the same, byte for byte, but
        // for the correlation id.
        var deniedPick = Guid.NewGuid();
        host.World.EmailFiling.SetCallerRights(deniedPick, DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess"));
        var filter = await host.SaveAsync(pick: deniedPick);
        filter.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        WithoutCorrelation(body).Should().Be(WithoutCorrelation(await filter.Content.ReadAsStringAsync()));
        JsonNode.Parse(body)!["entityType"]!.GetValue<string>().Should().Be("matter", "the PICK's type, never X's");
    }

    [Fact]
    public async Task TheCallerLacksAppendToOnOneRelatedRecordOfX_IsRefused_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.XEvent, DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess"));

        var refused = await host.SaveAsync();

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_009");
        body["reasonCode"]!.GetValue<string>().Should().Be("insufficient_rights");
        body["entityType"]!.GetValue<string>().Should().Be("matter");
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task ASecureXTheCallerCannotRead_NothingIsCreated_AndNoCreatorPersonIsWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        // A real "no": the rights hold neither Read nor Append To (task 155e F4: an unanswered question is a retryable OFFICE_014).
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.X, DataverseAccessRightsMapper.FromAccessRightsString("WriteAccess"));

        var refused = await host.SaveAsync();

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.ShouldHaveWrittenNothing();
        host.World.CreatedDocumentPersons.Should().BeEmpty("no sprk_createdbyperson is written anywhere");
    }

    // ── 5. New capture: unchanged ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewCapture_PickY_IsFiledToY_AsToday_NoEmailFiledTo_AndItsAccessPermissionIsDecided_Standard()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.CommunicationId.Should().NotBeEmpty("the capture created C");
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.Field.LogicalName.Should().Be("sprk_matter");
        created.Association.RecordId.Should().Be(EmailFilingSaveHost.Y, "the pick, as today");
        created.RelatedFiling.Should().BeNull();
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId, "the pick's owner");
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer, "the pick's container");
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "M6: decided in the create, no longer left unset");
        created.AccessInheritanceRecord.Should().NotBeNullOrEmpty();
        (await host.BodyAsync(response))["emailFiledTo"].Should().BeNull();
    }

    // ── 6. D3: C not Resolved keeps the pick ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task D3_AnExistingCSuggestedToZ_PickY_TheEmlIsOnY_NoEmailFiledTo_AndItsAccessIsDecided()
    {
        var z = Guid.NewGuid();
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", z));

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the user's pick is kept");
        created.RelatedFiling.Should().BeNull("nothing of C's unconfirmed filing is copied");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Standard);
        host.CommunicationWrites.Should().BeEmpty();
        (await host.BodyAsync(response))["emailFiledTo"].Should().BeNull();
    }

    // ── 8. Refusal classes for a Resolved C whose plan is undecided: before any write, naming no record ───────────

    [Fact]
    public async Task ATransientReadFaultOfC_IsRefused_RetryableOffice014_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.FaultingCommunicationReads.Add(host.CommunicationId);

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue();
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task AnOwnerRefusedForXsFiling_IsRefused_Office022_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.DocumentOwnership.AnswerFor = context => EmailFilingSaveHost.Mentions(context, EmailFilingSaveHost.X)
            ? RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureParentNotIsolated, "test: refused")
            : null;

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_022");
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task AnUndecidedAccessPermissionForXsFiling_IsRefused_NotRetryableOffice014_NothingWritten()
    {
        // filing_conflict is in the same class (not retryable), but cannot arise from the save: its probe .eml holds no filing link.
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.FaultParentRead("sprk_project", EmailFilingSaveHost.X);

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        host.ShouldHaveWrittenNothing();
    }

    // ── 9a. D3 with an undecided Access Permission: never refused, created fail-closed ──────────────────────────────

    [Fact]
    public async Task D3_AnUndecidedAccessPermission_IsNeverRefused_TheEmlIsCreatedRestricted_ProvisionalAndLinkedToC_InTheCreate()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.FaultParentRead("sprk_matter", EmailFilingSaveHost.Y);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted);
        var (record, unreadable) = AccessInheritance.Parse(created.AccessInheritanceRecord);
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().Be(EmailFilingSaveHost.Restricted);
        record.OwnProvisional.Should().BeTrue("the provisional marker, so the reconciler releases it once C's parents are read");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId, "linked to C in the same create");
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y);
    }

    private static string WithoutCorrelation(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("correlationId");
        node.Remove("traceId");
        return node.ToJsonString();
    }
}

/// <summary>
/// One Office email save over <see cref="OfficeVersionSaveTestWebAppFactory"/> (task 155b-2), shared by the 155b-2 test files. The
/// email capture runs over a store that answers the race-proof create: a new C, or (<c>existing</c>) the C that already exists for the
/// email's Message-ID (<c>ReconciledToExisting</c>). Task 121's filing of a reconciled C reads C as the host's facts hold it and records
/// every write to C (<see cref="CommunicationWrites"/>). The document owner is a <see cref="RecordOwnershipResolverDouble"/> that
/// answers <see cref="XTeam"/> for a question that names X.
/// </summary>
/// <remarks>bff-test-host-sharing-r1: the save runs over the test class's ONE host (<see cref="OfficeVersionSaveEmailFilingHost"/>,
/// its class fixture). This helper sets, for its test, what the per-test host registered: the world and the document owner when it
/// is made, the capture, the column probe and the securable registry at the first request (when the per-test host was built, so
/// <see cref="DocumentsLackAccessRecordColumn"/> and <see cref="KnownNonSecurableTables"/> are still read then). Disposing it never
/// disposes the class fixture.</remarks>
internal sealed class EmailFilingSaveHost : IDisposable
{
    internal const int Standard = 100000000;
    internal const int Restricted = 100000002;
    internal const string RfcId = "<CAF0-155b2@mail.example.com>";
    internal const string DefaultContainer = "b!test-office-save-drive";
    internal const string XContainer = "b!x-container-155b2";
    internal const string XName = "Project X (155b-2)";

    /// <summary>The pane's pick (a matter).</summary>
    internal static readonly Guid Y = Guid.Parse("155b2000-0000-4000-8000-0000000000a1");

    /// <summary>C's primary record when it is Resolved: a SECURE project with its own container.</summary>
    internal static readonly Guid X = Guid.Parse("155b2000-0000-4000-8000-0000000000b1");

    /// <summary>C's other record when it is Resolved: an event (a related column).</summary>
    internal static readonly Guid XEvent = Guid.Parse("155b2000-0000-4000-8000-0000000000b2");

    /// <summary>The owner team the document owner answers for a question that names X.</summary>
    internal static readonly Guid XTeam = Guid.Parse("155b2000-0000-4000-8000-0000000000f1");

    private readonly bool _existing;
    private readonly OfficeVersionSaveEmailFilingHost _host;
    private readonly bool _ownsHost;
    private readonly Lazy<OfficeVersionSaveEmailFilingHost> _arranged;

    /// <summary>One save over <paramref name="host"/>, the test class's fixture (a <c>SharedHostTest</c> has begun the test).</summary>
    internal EmailFilingSaveHost(OfficeVersionSaveEmailFilingHost host, bool existing = false)
    {
        _host = host;
        _existing = existing;
        CommunicationId = existing ? Guid.Parse("155b2000-0000-4000-8000-0000000000c1") : Guid.Empty;
        DocumentOwnership.AnswerFor = context => Mentions(context, X) ? RecordOwnerResolution.Owned(XTeam) : null;
        World.SecureRecords[("sprk_project", X)] = XContainer;
        World.RecordNames[("sprk_project", X)] = XName;

        Store.Setup(d => d.CreateCommunicationRaceProofAsync(It.IsAny<DataverseEntity>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataverseEntity _, string? _, CancellationToken _) =>
            {
                if (_existing)
                    return (CommunicationId, true);
                CommunicationId = Guid.NewGuid();
                return (CommunicationId, false);
            });
        Store.Setup(d => d.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => World.EmailFiling.CommunicationRow(id));
        Store.Setup(d => d.UpdateAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object>, CancellationToken>((_, id, fields, _) =>
            {
                lock (CommunicationWrites)
                    CommunicationWrites.Add((id, fields));
            })
            .Returns(Task.CompletedTask);

        host.UseWorld(World);
        host.UseOwnership(DocumentOwnership);
        _arranged = new Lazy<OfficeVersionSaveEmailFilingHost>(Arrange);
    }

    /// <summary>
    /// One save over a host of its own, for a test class that does not share one.
    /// </summary>
    // Keeps its own host: its one caller, ChildAccessPermissionReconcileTests (a uac-r2 class; only its Task155 partial is ours),
    // would have to take the shared fixture for every one of its tests.
    internal EmailFilingSaveHost(bool existing)
        : this(BeganOwnHost(), existing)
    {
        _ownsHost = true;
    }

    /// <summary>C exists and is a Resolved email filed to <see cref="X"/> (primary) and <see cref="XEvent"/>.</summary>
    internal static EmailFilingSaveHost ResolvedToX(OfficeVersionSaveEmailFilingHost fixture)
    {
        var host = new EmailFilingSaveHost(fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId,
            AssociationStatusCodes.Resolved,
            primary: new EntityReference("sprk_project", X),
            alsoFiledTo: [new EntityReference("sprk_event", XEvent)]);
        return host;
    }

    internal OfficeVersionSaveWorld World { get; } = new();

    /// <summary>The capture's and the reconciled filing's Dataverse.</summary>
    internal Mock<IDataverseService> Store { get; } = new();

    internal RecordOwnershipResolverDouble DocumentOwnership { get; } = new();

    /// <summary>
    /// Task 155f (C1): this environment's documents have no own-narrowing record column (<c>sprk_accessinheritance</c>), so the
    /// new-document decision raises a value without its record. Set before the first request.
    /// </summary>
    internal bool DocumentsLackAccessRecordColumn { get; set; }

    /// <summary>
    /// Task 155f (C2): tables this world knows as real and NOT securable beyond the association map (a service request, an
    /// organization), as production classifies them; their rows then resolve to a business-unit or the configured default
    /// container rather than being refused as unknown. Empty by default (the world's own classification). Set before the first
    /// request.
    /// </summary>
    internal HashSet<string> KnownNonSecurableTables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>C: the existing one, or the one the capture created (set by the save).</summary>
    internal Guid CommunicationId { get; private set; }

    /// <summary>Every write to a <c>sprk_communication</c> through the capture's and filing's Dataverse, in order.</summary>
    internal List<(Guid Id, Dictionary<string, object> Fields)> CommunicationWrites { get; } = [];

    internal static bool Mentions(RecordOwnershipContext context, Guid record) =>
        context.TargetRecordId == record
        || context.Parents.Any(p => p.RecordId == record)
        || context.SecureOnlyParents.Any(p => p.RecordId == record);

    internal static SaveRequest EmailSave(Guid pick) => new()
    {
        ContentType = SaveContentType.Email,
        TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = pick },
        Email = new EmailMetadata
        {
            Subject = "Settlement position",
            SenderEmail = "counsel@test.com",
            SentDate = new DateTimeOffset(2026, 12, 8, 9, 30, 0, TimeSpan.Zero),
            InternetMessageId = RfcId,
            Body = "<p>The email text</p>",
            IsBodyHtml = true,
            IsNameSystemDerived = true,
        },
    };

    internal Task<HttpResponseMessage> SaveAsync(Guid? pick = null) =>
        _arranged.Value.CreateClient().PostAsJsonAsync("/api/office/save", EmailSave(pick ?? Y));

    /// <summary>Task 171: the arranged host's services (its real container resolver over this test's world).</summary>
    internal IServiceProvider Services => _arranged.Value.Services;

    /// <summary>Task 155e (F3): any request to the host (an email save with attachments, an attachments add).</summary>
    internal Task<HttpResponseMessage> SendAsync(HttpRequestMessage message) => _arranged.Value.CreateClient().SendAsync(message);

    internal async Task<JsonNode> BodyAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    /// <summary>A refusal's body (the save is not accepted).</summary>
    internal async Task<JsonNode> RefusalAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400, text);
        return JsonNode.Parse(text)!;
    }

    /// <summary>No job row, no upload, no document, no finalization, no change to C.</summary>
    internal void ShouldHaveWrittenNothing()
    {
        World.Jobs.Should().BeEmpty("the refusal precedes the job row");
        World.UploadSmallCalls.Should().Be(0, "nothing is uploaded");
        World.DocumentCreates.Should().Be(0, "no document is created");
        World.FinalizationPayloads.Should().BeEmpty();
        CommunicationWrites.Should().BeEmpty("C is not changed");
    }

    /// <summary>
    /// What the per-test host registered when it was built (the first request), set on the shared host for this test: the capture
    /// over <see cref="Store"/>, the communication store the host kept (its own Dataverse), the column probe and the securable
    /// registry — the host's defaults unless <see cref="DocumentsLackAccessRecordColumn"/> or <see cref="KnownNonSecurableTables"/>.
    /// </summary>
    private OfficeVersionSaveEmailFilingHost Arrange()
    {
        var dataverse = Store;
        var captureOwnership = new RecordOwnershipResolverDouble();
        var options = new AutoFileOptions { Enabled = true, Threshold = 0.85 };
        var resolver = new IncomingAssociationResolver(
            new IAssociationRung[] { new ExplicitReferenceRung(dataverse.Object) }, dataverse.Object, dataverse.Object,
            new AssociationStatusMapper(new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m => m.CurrentValue == options)),
                NullLogger<AssociationStatusMapper>.Instance),
            CoreAncestorResolverFixtures.Inert(), captureOwnership, NullLogger<IncomingAssociationResolver>.Instance);

        var host = _host;
        var hostDataverse = host.Services.GetRequiredService<IDataverseService>(); // builds the host once, for the whole class

        host.Capture.Set(new OfficeVersionSaveCaptureHost.CaptureArrangement(
            new EmailUploadCaptureService(
                dataverse.Object, resolver, EmailCaptureEnrichmentQueue.Accepting(), EmailCaptureEnrichmentQueue.NoScope, captureOwnership,
                NullLogger<EmailUploadCaptureService>.Instance),
            dataverse.Object,
            resolver,
            Probe: null!, // unused: OfficeVersionSaveEmailFilingHost files a reconciled C over the request's own caller probe
            EnricherGraph: null,
            Logs: null));
        // The per-test host kept the registered communication store: the host's own Dataverse.
        host.Communications.Set(hostDataverse);

        host.ColumnProbe.Set(DocumentsLackAccessRecordColumn
            ? WithoutDocumentAccessRecordColumn(Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.ColumnProbe())
            : Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.ColumnProbe());

        host.Securable.Set(KnownNonSecurableTables.Count > 0 ? KnownTablesRegistry() : host.DefaultSecurable);
        return host;
    }

    /// <summary>Task 155f (C1): the shared column probe, less the document's record column.</summary>
    private static CoreAncestorResolver.EntityColumnProbe WithoutDocumentAccessRecordColumn(CoreAncestorResolver.EntityColumnProbe probe) =>
        async (table, ct) =>
        {
            var columns = new HashSet<string>(await probe(table, ct), StringComparer.OrdinalIgnoreCase);
            if (string.Equals(table, "sprk_document", StringComparison.OrdinalIgnoreCase))
                columns.Remove(AccessInheritance.Column);
            return columns;
        };

    /// <summary>Task 155f (C2): the world's own registry double, with <see cref="KnownNonSecurableTables"/> known (and not securable).</summary>
    private Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry KnownTablesRegistry()
    {
        var world = World;
        var known = KnownNonSecurableTables;
        var securable = new Mock<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry>();
        securable
            .Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => world.SecureRecords.Keys.Select(k => k.Entity).ToHashSet(StringComparer.OrdinalIgnoreCase));
        // Task 161: as the world's own registry answers it (a secure-root walk asks which securable tables carry a container).
        securable
            .Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => world.SecureRecords.Keys.Select(k => k.Entity).ToHashSet(StringComparer.OrdinalIgnoreCase));
        securable
            .Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(
                name,
                isSecurable: n => world.SecureRecords.Keys.Any(k => k.Entity == n),
                isKnown: n => OfficeTestWebAppFactory.IsAssociationLogicalName(n) || known.Contains(n)));
        return securable.Object;
    }

    private static OfficeVersionSaveEmailFilingHost BeganOwnHost()
    {
        var host = new OfficeVersionSaveEmailFilingHost();
        host.SharedHost.BeginTest(nameof(EmailFilingSaveHost));
        return host;
    }

    public void Dispose()
    {
        if (!_ownsHost)
            return; // the class fixture: xUnit disposes it after the class

        _host.SharedHost.EndTest();
        _host.Dispose();
    }
}
