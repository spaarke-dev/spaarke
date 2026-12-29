using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// unified-access-control-r2 task 147 r1 (owner round 28 item 1, E1 = A1): the BFF routes every BROWSER child writer now
/// sends its Web API payload to — <c>POST /api/v1/child-records/{table}</c> (G5 create) and the ONE re-file core behind
/// <c>PATCH /api/v1/child-records/{table}/{id}</c>, <c>PATCH /api/v1/events/{id}/filing</c> and
/// <c>PATCH /api/communications/{id}/filing</c>. Driven through the REAL handlers, the REAL OwnedChildWrite
/// core, the REAL resolver over <see cref="Directory"/> and the caller's scripted Dataverse (the same harness as the chat
/// tools: one G5 core, one harness).
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid Event = Guid.Parse("a2470000-0000-4000-8000-000000000001");
    private static readonly Guid Todo = Guid.Parse("a2470000-0000-4000-8000-000000000003");
    private static readonly Guid Sharee = Guid.Parse("a2470000-0000-4000-8000-0000000000b1");

    /// <summary>Collaborate on the record, as a Manage Access share writes it (Read|Write|Append|AppendTo, no Share).</summary>
    private const int CollaborateMask = 1 | 2 | 4 | 16;

    /// <summary>
    /// The REAL task 149 synchronizer's world (the same team / business-unit ids as <see cref="Directory"/>): the secure
    /// matter, shared with <see cref="Sharee"/>; every row the application creates lands here as written, and every owner
    /// assignment the resolver makes is mirrored here, so the route's inline mirror is asserted end to end.
    /// </summary>
    private SecureChildShareWorld? _shareWorldField;
    private readonly FakeRecordShareTable _shareTable = new();

    private SecureChildShareWorld ShareWorld
    {
        get
        {
            if (_shareWorldField is null)
            {
                _shareWorldField = SecureChildShareWorld.Standard()
                    .SecureRoot("sprk_matter", SecureMatter)
                    .OrdinaryRoot("sprk_matter", OrdinaryMatter);
                _shareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(Sharee), CollaborateMask);
                _world.OnAssign = (entity, id, team) =>
                    _shareWorldField.MoveOwner(entity, id, DataversePrincipalRef.Team(team));
            }

            return _shareWorldField;
        }
    }

    /// <summary>The app-only create, as Dataverse would store it: the owner bind and every lookup bind as columns.</summary>
    private void MaterializeInShareWorld(string table, Guid id, Dictionary<string, object?> fields)
    {
        if (!SecureChildLineage.IsChild(table))
            return;

        var columns = new List<(string Column, object Value)>();
        foreach (var (key, value) in fields)
        {
            if (!key.EndsWith("@odata.bind", StringComparison.Ordinal))
                continue;
            var path = value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : value as string;
            if (path is null)
                continue;
            var set = path.TrimStart('/')[..path.TrimStart('/').IndexOf('(')];
            var target = Guid.Parse(path[(path.IndexOf('(') + 1)..path.IndexOf(')')]);
            var navigation = key[..^"@odata.bind".Length];
            if (navigation == "ownerid")
                columns.Add(("owningteam", new Microsoft.Xrm.Sdk.EntityReference("team", target)));
            else if (set != "systemusers")
                columns.Add((navigation.ToLowerInvariant(), new Microsoft.Xrm.Sdk.EntityReference(set.TrimEnd('s'), target)));
        }

        ShareWorld.Add(table, id, columns.ToArray());
    }

    private SecureChildShareSynchronizer Shares() => ShareWorld.Synchronizer(_shareTable);

    /// <summary>
    /// Task 147 r1c (round 36): the REAL task 148 reconciler over the same share world — the after-re-file step every re-file
    /// writer runs (the row's mirror, then the pass over what is filed under it). A pass below a CHILD row never reads the
    /// platform-cascade rows, so it needs no Web API client.
    /// </summary>
    private SecureChildReconciler Children(Sprk.Bff.Api.Services.Communication.IThreadResolver? threads = null) =>
        SecureChildShareWorld.ReconcilerOver(
            () => ShareWorld, _shareTable, null!, threads: threads, gateDecisionRecords: _gateOverShareWorld ?? _gate.Sharing,
            logger: _reconcilerLog, sharesLogger: _sharesLogger ?? _sharesLog);

    /// <summary>#2143 round 10: what the reconciler's synchronizer logged (unless a test swaps in <see cref="_sharesLogger"/>).</summary>
    private readonly Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<SecureChildShareSynchronizer> _sharesLog = new();

    /// <summary>#2143 round 10 (K1 pin): a test's own logger for the reconciler's synchronizer, in place of <see cref="_sharesLog"/>.</summary>
    private Microsoft.Extensions.Logging.ILogger<SecureChildShareSynchronizer>? _sharesLogger;

    /// <summary>#2143 round 9: what the reconciler's step after a re-file logged.</summary>
    private readonly Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<SecureChildReconciler> _reconcilerLog = new();

    /// <summary>Ontology task 042b round 2 (D-169): the gate Decision Records the reconciler's after-re-file step re-owns (empty unless a
    /// test seeds it).</summary>
    private readonly Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld _gate = new();

    /// <summary>Ontology task 042b round 4: when set, the reconciler's gate helper is <see cref="GateHelperOverTheShareWorld"/>'s.</summary>
    private Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing? _gateOverShareWorld;

    /// <summary>The ontology writer's systemuser in <see cref="GateHelperOverTheShareWorld"/> (WhoAmI): the gate records' creator.</summary>
    private static readonly Guid GateWriter = Guid.Parse("a2470000-0000-4000-8000-0000000000d7");

    /// <summary>
    /// Ontology task 042b round 4: the REAL gate helper over THE SAME share world and share table as the engine — its reads are this world's
    /// queries and single-row reads, the REAL <see cref="RecordOwnershipResolver"/> over the same rows answers its owner question, and its
    /// Assign moves the owner here. Only the writer's connection (WhoAmI, the Assign) and the cache eviction are doubles.
    /// </summary>
    private (Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing Sharing,
        Moq.Mock<Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2> Org,
        Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing> Log)
        GateHelperOverTheShareWorld()
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => ShareWorld);
        entities
            .Setup(e => e.RetrieveAsync(Moq.It.IsAny<string>(), Moq.It.IsAny<Guid>(), Moq.It.IsAny<string[]>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(ShareWorld.Retrieve(table, id, columns)));
        var org = new Moq.Mock<Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2>();
        org.Setup(o => o.ExecuteAsync(Moq.It.IsAny<Microsoft.Crm.Sdk.Messages.WhoAmIRequest>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<OrganizationResponse>(
                new Microsoft.Crm.Sdk.Messages.WhoAmIResponse { Results = { ["UserId"] = GateWriter } }));
        org.Setup(o => o.ExecuteAsync(Moq.It.IsAny<Microsoft.Crm.Sdk.Messages.AssignRequest>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest request, CancellationToken _) =>
            {
                var assign = (Microsoft.Crm.Sdk.Messages.AssignRequest)request;
                ShareWorld.MoveOwner(assign.Target.LogicalName, assign.Target.Id, DataversePrincipalRef.Team(assign.Assignee.Id));
                return Task.FromResult(new OrganizationResponse());
            });
        var log = new Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing>();
        var sharing = new Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing(
            entities.Object,
            _shareTable,
            new Sprk.Bff.Api.Services.Signals.OntologyWriterDataverseClient(
                () => org.Object, NullLogger<Sprk.Bff.Api.Services.Signals.OntologyWriterDataverseClient>.Instance),
            new RecordOwnershipResolver(entities.Object, SecureChildShareWorld.Configuration(), NullLogger<RecordOwnershipResolver>.Instance),
            Moq.Mock.Of<Sprk.Bff.Api.Services.Ai.Membership.IMembershipCacheInvalidator>(),
            log,
            // spaarke-ip-module-r1 task 030 fix (uac-r2 review F2): the host's column probe for the gate-record read.
            coreAncestors: Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld.DecisionRecordProbe(entities.Object));
        return (sharing, org, log);
    }

    /// <summary>A user-owned gate record of <paramref name="communication"/> in the share world, created by <see cref="GateWriter"/>.</summary>
    private void ShareWorldGateRecord(Guid record, Guid communication)
    {
        ShareWorld.UserOwnedChild("sprk_decisionrecord", record, ("sprk_regardingcommunication", "sprk_communication", communication));
        ShareWorld.Set("sprk_decisionrecord", record, "createdby", new EntityReference("systemuser", GateWriter));
    }

    // ── Create (G5) ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChildCreate_AToDoUnderASecureMatter_IsCreatedByTheApp_OwnedByTheNamedTeam_ForTheCaller()
    {
        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created);
        _user.Posts.Should().BeEmpty("a browser child is never created as, or owned by, the user");
        var (table, id, fields) = _appCreates.Should().ContainSingle().Subject;
        table.Should().Be("sprk_todo");
        Owner(fields).Should().Be(Directory.SecureNamedTeam);
        _shareTable.MaskOf("sprk_todo", id, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
            "the secure matter's sharee sees the new to-do at once (task 149's mirror, run inline by the route)");
        Bind(fields, "sprk_RegardingMatter@odata.bind").Should().Be($"/sprk_matters({SecureMatter:D})",
            "the server rebuilt the bind from the lookup's own metadata");
        fields.Should().ContainKey("sprk_CreatedByPerson@odata.bind")
            .WhoseValue.Should().Be($"/systemusers({Caller:D})", "createdby is the application; the person is recorded");
        ((IValueHttpResult)result).Value.Should().BeEquivalentTo(new { id });
    }

    // ── An ORGANIZATION-OWNED lookup target (the ADR-024 record-type catalog every resolver payload binds). Live,
    //    RetrievePrincipalAccess refuses such a table (400 0x80040800), so before this fix every wizard payload carrying
    //    sprk_RegardingRecordType was answered "not found" — for every caller, a System Administrator included (measured on
    //    spaarkedev1 2026-10-07 through this route: the same to-do is 201 without the lookup, 404 with it). ──────────────

    private static readonly Guid RecordTypeMatter = Guid.Parse("a2470000-0000-4000-8000-0000000000c1");

    [Fact]
    public async Task ChildCreate_AToDoBindingTheRecordTypeCatalog_IsCreated_WhenTheCallerHoldsItsAppendToPrivilege()
    {
        // Task 045a fix round 1 (F3): the catalog row names its table, as a real matter type's does (a row naming none is
        // now cleared by step 4½); the to-do's matter then completes the pair.
        CatalogKnowsTheMatterType();

        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({RecordTypeMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        Bind(_appCreates.Should().ContainSingle().Subject.Fields, "sprk_RegardingRecordType@odata.bind")
            .Should().Be($"/sprk_recordtype_refs({RecordTypeMatter:D})");
    }

    [Fact]
    public async Task ChildCreate_AToDoBindingTheRecordTypeCatalog_WithoutItsAppendToPrivilege_IsTheUniform404_AndNothingIsCreated()
    {
        _user.Held.Remove("prvAppendTosprk_recordtype_ref");

        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({RecordTypeMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        _appCreates.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildCreate_AToDoBindingARecordTypeRowThatDoesNotExist_IsTheSame404_AndNothingIsCreated()
    {
        _user.InvisibleRows.Add(RecordTypeMatter);

        var missing = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({RecordTypeMatter:D})",
        });
        _user.InvisibleRows.Clear();
        _user.Held.Remove("prvAppendTosprk_recordtype_ref");
        var denied = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({RecordTypeMatter:D})",
        });

        (Status(missing), ReasonCode(missing), Detail(missing)).Should().Be((Status(denied), ReasonCode(denied), Detail(denied)),
            "a missing reference row and one the caller may not append to answer alike");
        Status(missing).Should().Be(StatusCodes.Status404NotFound);
        _appCreates.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildCreate_AToDoUnderAnOrdinaryMatter_IsOwnedByThatMattersBusinessUnitTeam()
    {
        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created);
        var created = _appCreates.Should().ContainSingle().Subject;
        Owner(created.Fields).Should().Be(Directory.ChildTeam);
        _shareTable.WriteLog.Should().BeEmpty("an ordinary record's child is never mirrored or shared");
    }

    [Fact(DisplayName = "Owner decision 2026-10-29 must fire: a child created through the route under a FILED person-owned work assignment is owned by its matter's business-unit team")]
    public async Task ChildCreate_AToDoUnderAFiledPersonOwnedWorkAssignment_IsOwnedByItsMattersBusinessUnitTeam()
    {
        var workAssignment = Guid.NewGuid();
        _world.WithRecord("sprk_workassignment", workAssignment, Directory.GeneralBu, owningTeam: null,
            extra: new() { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter) });

        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "Call back",
            ["sprk_RegardingWorkAssignment@odata.bind"] = $"/sprk_workassignments({workAssignment:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        Owner(_appCreates.Should().ContainSingle().Subject.Fields).Should().Be(Directory.ChildTeam,
            $"the work assignment belongs to its matter: the matter's unit, never the work assignment's own ({Directory.GeneralTeam:D})");
    }

    [Fact]
    public async Task ChildCreate_AMemoUnderASecureMatter_IsOwnedByTheNamedTeam()
    {
        var result = await CreateChild("sprk_memo", new()
        {
            ["sprk_name"] = "Untitled",
            ["sprk_memobody"] = "",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created);
        var (table, memoId, fields) = _appCreates.Should().ContainSingle().Subject;
        table.Should().Be("sprk_memo");
        Owner(fields).Should().Be(Directory.SecureNamedTeam);
        _shareTable.MaskOf("sprk_memo", memoId, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
        fields.Should().ContainKey("sprk_CreatedByPerson@odata.bind", "task 147 r1 added sprk_memo to the stamped child tables");
    }

    [Fact]
    public async Task ChildCreate_ABudgetUnderASecureMatter_FromTheRibbonsNewBudget_IsOwnedByTheNamedTeam()
    {
        // Owner round 28 item 2 (E2): the native subgrid "+ New" under a secure matter is replaced by a command that creates
        // the budget through this route and then opens it.
        var result = await CreateChild("sprk_budget", new()
        {
            ["sprk_name"] = "New budget",
            ["sprk_Matter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created);
        _user.Posts.Should().BeEmpty();
        var (table, budgetId, fields) = _appCreates.Should().ContainSingle().Subject;
        table.Should().Be("sprk_budget");
        Owner(fields).Should().Be(Directory.SecureNamedTeam);
        _shareTable.MaskOf("sprk_budget", budgetId, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
        fields.Should().ContainKey("sprk_CreatedByPerson@odata.bind", "task 147 r1 added sprk_budget to the stamped child tables");
    }

    [Fact]
    public async Task ChildCreate_UnderAFlaggedButNotIsolatedProject_IsRefused409_WithTheStableCode_AndCreatesNothing()
    {
        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "x",
            ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({FlaggedProject:D})",
        });

        Status(result).Should().Be(StatusCodes.Status409Conflict);
        ReasonCode(result).Should().Be(RecordOwnerRefusal.SecureParentNotIsolated);
        Detail(result).Should().StartWith("The to-do was not saved");
        _appCreates.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildCreate_UnderARecordTheCallerCannotAppendTo_AndUnderOneThatDoesNotExist_GetTheSameNotFound()
    {
        var missing = Guid.Parse("a2470000-0000-4000-8000-0000000000ff");
        _user.NoAppendTo.Add(SecureMatter);
        _user.Missing.Add(missing);

        var denied = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "x",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });
        var absent = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "x",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({missing:D})",
        });

        Status(denied).Should().Be(StatusCodes.Status404NotFound);
        Status(absent).Should().Be(StatusCodes.Status404NotFound);
        (ReasonCode(denied), Detail(denied)).Should().Be((ReasonCode(absent), Detail(absent)),
            "a record the caller may not file under answers exactly as a record that does not exist (round 9)");
        Detail(denied).Should().NotContain("secure");
        _appCreates.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildCreate_WithoutTheTablesCreatePrivilege_IsRefused403_AndCreatesNothing()
    {
        _user.Held.Remove("prvCreatesprk_todo");

        var result = await CreateChild("sprk_todo", new() { ["sprk_name"] = "x" });

        Status(result).Should().Be(StatusCodes.Status403Forbidden);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.DeniedCode);
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ownerid@odata.bind", "/systemusers(a2460000-0000-4000-8000-0000000000aa)")]
    [InlineData("sprk_CreatedByPerson@odata.bind", "/systemusers(a2460000-0000-4000-8000-0000000000ee)")]
    public async Task ChildCreate_NamingAServerOwnedColumn_IsRefused_AndCreatesNothing(string key, string value)
    {
        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "x",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            [key] = value,
        });

        Status(result).Should().Be(StatusCodes.Status403Forbidden, "the client never sets the owner or the creator person");
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ownerid@odata.bind", "/systemusers(a2460000-0000-4000-8000-0000000000aa)")]
    [InlineData("sprk_CreatedByPerson@odata.bind", "/systemusers(a2460000-0000-4000-8000-0000000000ee)")]
    public async Task ChildRefile_NamingAServerOwnedColumn_IsRefused403_AndNothingIsWritten(string key, string value)
    {
        var result = await RefileChild("sprk_todo", Todo, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            [key] = value,
        });

        Status(result).Should().Be(StatusCodes.Status403Forbidden, "a re-file never sets the owner or the creator person");
        ReasonCode(result).Should().Be(ChildRecordEndpoints.DeniedCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildCreate_SettingAFieldSecuredColumn_IsRefused_AndCreatesNothing()
    {
        _user.SecuredColumns.Add("sprk_notes");

        var result = await CreateChild("sprk_todo", new() { ["sprk_name"] = "x", ["sprk_notes"] = "privileged" });

        Status(result).Should().Be(StatusCodes.Status403Forbidden, "an app-only create must never pass field security");
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_RegardingMatter@odata.bind", "/sprk_projects(a2460000-0000-4000-8000-000000000001)")] // re-pointed set
    [InlineData("sprk_RegardingMatter@odata.bind", "/sprk_matters(not-a-guid)")]
    [InlineData("sprk_Unknown@odata.bind", "/sprk_matters(a2460000-0000-4000-8000-000000000001)")]
    [InlineData("sprk_name@OData.Community.Display.V1.FormattedValue", "x")]
    public async Task ChildCreate_AMalformedOrRepointedBind_IsRefused400_AndCreatesNothing(string key, string value)
    {
        var result = await CreateChild("sprk_todo", new() { ["sprk_name"] = "x", [key] = value });

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.InvalidPayloadCode);
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_servicerequest")]
    [InlineData("sprk_communication")]
    [InlineData("account")]
    // ebilling-r1 task 096b (EB-D-201): invoices and their lines are created only by submission, Add line and extraction.
    [InlineData("sprk_invoice")]
    [InlineData("sprk_billingevent")]
    public async Task ChildCreate_OfATableOutsideTheCensus_IsRefused400(string table)
    {
        var result = await CreateChild(table, new() { ["sprk_name"] = "x" });

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        _user.Posts.Should().BeEmpty("no write as the caller");
        ReasonCode(result).Should().Be(ChildRecordEndpoints.UnsupportedTableCode);
        _appCreates.Should().BeEmpty();
    }

    // ── Per census table (task 147 r1c, AC13): secure / ordinary / refusal for EVERY table the route creates ────

    /// <summary>Every create table, with the lookup a writer names a matter through (live navigation properties).</summary>
    public static TheoryData<string, string> CensusCreateTablesUnderAMatter => new()
    {
        { "sprk_todo", "sprk_RegardingMatter" },
        { "sprk_event", "sprk_RegardingMatter" },
        { "sprk_memo", "sprk_RegardingMatter" },
        { "sprk_reportcard", "sprk_RegardingMatter" },
        { "sprk_analysis", "sprk_RegardingMatter" },
        { "sprk_document", "sprk_Matter" },
        { "sprk_budget", "sprk_Matter" },
        { "sprk_kpiassessment", "sprk_Matter" },
        // ebilling-r1 task 164a-1 (uac-r2 Q6): sprk_billingevent left the route; its refusal is in
        // SecureChildOwnershipAiToolTests.InvoiceFamilyGuard.cs. Task 096b (EB-D-201): so did sprk_invoice (the same file, and
        // ChildCreate_OfATableOutsideTheCensus_IsRefused400).
    };

    /// <summary>
    /// spaarke-ip-module-r1 task 030: the IP tables are on the route but never filed under a matter. The family is the IP
    /// module's own secure ROOT (SecureChildLineage.NonGrantRoots) and the rest are filed under it or under a right, so their
    /// secure / ordinary / refusal create cases are over a family, not a matter: RecordCreationServiceIpRightSeamTests
    /// (tests/integration/seam/RecordCreation, "Task 030 census": a right under a secure family, an ordinary family, and one
    /// the caller cannot append to) through the same service, and IpFamilyStampTests (the owner of a right, and of an inventor
    /// link or ownership row through its right alone). KNOWN LIMIT: a right link's owner has no case of its own (it follows its
    /// from-right like the other rows on a right); the family is an unfiled root (owned by the caller's unit team, the root
    /// rule) and an inventor is a party row with no parent.
    /// </summary>
    private static readonly string[] IpTablesCensusedOverTheirFamily =
        ["sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventor", "sprk_ipinventorlink", "sprk_ipownership",
         "sprk_iptrademarkclass", "sprk_ipdesignitem"];

    [Fact]
    public void TheCensusTheory_CoversEveryCreateTable()
    {
        // The list names only tables the route really creates (a stale entry fails here, not silently).
        ChildRecordEndpoints.CreateTables.Should().Contain(IpTablesCensusedOverTheirFamily);

        // Ontology task 046: a work assignment is a ROOT on this route — under a secure matter it is created INTO isolation
        // (not owned by the named team as a child), so its secure/ordinary/refusal cases are its own
        // (SecureChildOwnershipAiToolTests.WorkAssignmentCreate.cs, SecureRootInheritanceWriterTests.ChildRecordRoute.cs).
        CensusCreateTablesUnderAMatter.Select(row => (string)row[0]).Should()
            // Field-mapping task 020: a top root (a parent that inherits from nothing: sprk_matter) is not a secure child; its cases are ChildRecordMatterProjectCreateSeamTests'.
            .BeEquivalentTo(ChildRecordEndpoints.CreateTables.Where(t => !SecureRootInheritance.Inherits(t) && !SecureRootInheritance.IsParent(t))
                    .Except(IpTablesCensusedOverTheirFamily, StringComparer.OrdinalIgnoreCase),
                "a table added to the route gets its secure/ordinary/refusal cases");
    }

    [Theory]
    [MemberData(nameof(CensusCreateTablesUnderAMatter))]
    public async Task ChildCreate_EveryCensusTable_UnderASecureMatter_IsCreatedByTheApp_OwnedByTheNamedTeam_AndMirrored(
        string table, string navigation)
    {
        var result = await CreateChild(table, new()
        {
            ["sprk_name"] = "x",
            [$"{navigation}@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        _user.Posts.Should().BeEmpty("a browser child is never created as, or owned by, the user");
        var (created, id, fields) = _appCreates.Should().ContainSingle().Subject;
        created.Should().Be(table);
        Owner(fields).Should().Be(Directory.SecureNamedTeam);
        _shareTable.MaskOf(table, id, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
            "the secure matter's sharee sees the new row at once");
        fields.Should().ContainKey("sprk_CreatedByPerson@odata.bind",
            "createdby is the application; the person who asked is recorded (RecordCreatorPerson)");
    }

    [Theory]
    [MemberData(nameof(CensusCreateTablesUnderAMatter))]
    public async Task ChildCreate_EveryCensusTable_UnderAnOrdinaryMatter_IsOwnedByThatMattersBusinessUnitTeam_AndNotShared(
        string table, string navigation)
    {
        var result = await CreateChild(table, new()
        {
            ["sprk_name"] = "x",
            [$"{navigation}@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        Owner(_appCreates.Should().ContainSingle().Subject.Fields).Should().Be(Directory.ChildTeam,
            "round 35 item 6 / I-6: a child of a non-secure parent is owned by that parent's business-unit team");
        _shareTable.WriteLog.Should().BeEmpty("an ordinary record's child is never mirrored or shared");
    }

    [Theory]
    [MemberData(nameof(CensusCreateTablesUnderAMatter))]
    public async Task ChildCreate_EveryCensusTable_UnderAMatterTheCallerCannotAppendTo_IsTheUniformNotFound_AndCreatesNothing(
        string table, string navigation)
    {
        _user.NoAppendTo.Add(SecureMatter);

        var result = await CreateChild(table, new()
        {
            ["sprk_name"] = "x",
            [$"{navigation}@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        _appCreates.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
    }

    // ── Round 34 item 6: CreateEventWizard's documents bind the event through sprk_relatedevent ────────────

    [Fact]
    public async Task ChildCreate_ADocumentFiledUnderAnEvent_BindsSprkRelatedEvent()
    {
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);

        var result = await CreateChild("sprk_document", new()
        {
            ["sprk_documentname"] = "brief.pdf",
            ["sprk_RelatedEvent@odata.bind"] = $"/sprk_events({Event:D})",
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        var fields = _appCreates.Should().ContainSingle().Subject.Fields;
        Bind(fields, "sprk_RelatedEvent@odata.bind").Should().Be($"/sprk_events({Event:D})",
            "sprk_document's event lookup is sprk_relatedevent (navigation property sprk_RelatedEvent)");
        fields.Keys.Should().NotContain(k => k.Equals("sprk_Event@odata.bind", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChildCreate_ADocumentBindingTheNonexistentSprkEventColumn_IsRefused400_AndCreatesNothing()
    {
        // The defect round 34 item 6 names: `sprk_Event@odata.bind` on sprk_document — no such column. The mapper resolves
        // every bind from the table's own metadata, so the wrong key is refused rather than written.
        var result = await CreateChild("sprk_document", new()
        {
            ["sprk_documentname"] = "brief.pdf",
            ["sprk_Event@odata.bind"] = $"/sprk_events({Event:D})",
        });

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.InvalidPayloadCode);
        _appCreates.Should().BeEmpty();
    }

    // ── Re-file (the ONE core) ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChildRefile_AToDoMovedUnderASecureMatter_IsPatchedAsTheCaller_ThenOwnedByTheNamedTeam()
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        // The share world holds the row as the caller's PATCH leaves it: filed under the secure matter (its owner follows
        // the resolver's assignment through OnAssign).
        ShareWorld.OrdinaryChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));

        var result = await RefileChild("sprk_todo", Todo, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            ["sprk_regardingrecordname"] = "Secure matter",
        });

        Status(result).Should().Be(StatusCodes.Status204NoContent);
        _user.Patches.Should().ContainSingle().Which.Path.Should().Be($"sprk_todos({Todo:D})");
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
            "a child moved under a secure record is shared with its sharees in the same request");
    }

    [Fact]
    public async Task ChildRefile_AToDoMovedOutOfASecureMatter_ByAFullAccessHolder_ReturnsToTheBusinessUnitTeam_AndLosesTheMirror()
    {
        // AC3: re-parenting OUT of every secure record restores the new parent's business-unit team and takes the mirrored
        // shares off (owner round 22: only a row that WAS isolated carries the mirror).
        _world.WithRecord("sprk_todo", Todo, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        ShareWorld.SecureChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        _shareTable.Seed("sprk_todo", Todo, DataversePrincipalRef.User(Sharee), CollaborateMask);
        _user.FullAccessOn.Add(SecureMatter);
        _user.OwningTeamOf[Todo] = Directory.SecureNamedTeam;
        ShareWorld.Set("sprk_todo", Todo, "sprk_regardingmatter", new EntityReference("sprk_matter", OrdinaryMatter));

        var result = await RefileChild("sprk_todo", Todo, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status204NoContent);
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.ChildTeam));
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().BeNull(
            "the secure record's sharees no longer reach a child that left it");
    }

    [Fact]
    public async Task ChildRefile_MovingADocumentOutOfASecureMatter_ByAWriteOnlyHolder_IsRefusedByF3_AndNothingIsWritten()
    {
        // The document's re-file route is PUT /api/v1/documents/{id}; the shared core is exercised through the to-do's
        // twin: a to-do filed under the secure matter, moved to an ordinary one by someone who is neither a Full Access
        // holder nor its creator.
        _world.WithRecord("sprk_todo", Todo, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
            ["createdby"] = new EntityReference("systemuser", Guid.Parse("a2460000-0000-4000-8000-0000000000ee")),
        });

        var result = await RefileChild("sprk_todo", Todo, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        });

        Status(result).Should().Be(StatusCodes.Status403Forbidden);
        ReasonCode(result).Should().Be("sdap.unsecure.not_permitted");
        _user.Patches.Should().BeEmpty("refused before the caller's PATCH");
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildRefile_ARowTheCallerCannotRead_AndOneThatDoesNotExist_GetTheSameNotFound()
    {
        var absent = Guid.Parse("a2470000-0000-4000-8000-0000000000fe");
        _user.InvisibleRows.Add(Todo);
        _user.InvisibleRows.Add(absent);

        var hidden = await RefileChild("sprk_todo", Todo, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });
        var missing = await RefileChild("sprk_todo", absent, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(hidden).Should().Be(StatusCodes.Status404NotFound);
        (ReasonCode(hidden), Status(hidden)).Should().Be((ReasonCode(missing), Status(missing)));
        _user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildRefile_UnderARecordTheCallerCannotAppendTo_IsTheUniformNotFound_AndNothingIsWritten()
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _user.NoAppendTo.Add(SecureMatter);

        var result = await RefileChild("sprk_todo", Todo, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildRefile_AnUpdateThatFilesNothing_IsTheCallersOwnPatch_AndReownsNothing()
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);

        var result = await RefileChild("sprk_todo", Todo, new() { ["sprk_name"] = "renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent);
        _user.Patches.Should().ContainSingle();
        _world.Assignments.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public async Task ChildRefile_OfATableReFiledThroughItsOwnFamily_IsRefused400_OnTheChildRecordsRoute(string table)
    {
        var result = await RefileChild(table, Guid.NewGuid(), new() { ["sprk_name"] = "x" });

        Status(result).Should().Be(StatusCodes.Status400BadRequest, "one re-file route per table (round 28)");
        _user.Patches.Should().BeEmpty();
    }

    // ── PATCH /api/v1/events/{id}/filing and PATCH /api/communications/{id}/filing (round 36) ───────────────────

    [Fact]
    public async Task EventFiling_AnEventMovedUnderASecureMatter_IsOwnedByTheNamedTeam()
    {
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);

        ShareWorld.UserOwnedChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", SecureMatter));

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _world.Assignments.Should().Equal(("sprk_event", Event, Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_event", Event, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Fact]
    public async Task EventFiling_TheRegardingLookupsAndTheResolverFields_AreTheFiling_AndAreWrittenAsTheCaller()
    {
        // The RegardingResolver's saved-host payload: the chosen lookup, the cleared siblings, the ADR-024 resolver fields.
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));

        var result = await RefileEvent(new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            ["sprk_RegardingProject@odata.bind"] = null,
            ["sprk_regardingrecordid"] = OrdinaryMatter.ToString("D"),
            ["sprk_regardingrecordname"] = "Smith v. Jones",
            ["sprk_regardingrecordurl"] = $"/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={OrdinaryMatter:D}",
        });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var patch = _user.Patches.Should().ContainSingle().Subject;
        patch.Path.Should().Be($"sprk_events({Event:D})");
        // Task 147 r1c-v1 (verifier item 1): the body Dataverse receives. The pre-cleared sibling stays a NAVIGATION
        // PROPERTY's null bind — its logical name (sprk_regardingproject) is not a Web API property, and a body naming it
        // is refused (0x80060888), which is what broke every resolver selection on a saved host.
        var body = BodyOf(patch.Body);
        // Task 045b (owner ruling Q7): the move clears the display column the payload did not send (the catalog row names no
        // number column here) — it never keeps the old record's number.
        // spaarkeai-word-add-in-r1 task 157, planner rule 5 (owner 2026-12-15): the payload sends the new id and no type, and one
        // lookup (the matter) names it, so the matter's type is filled from the catalog and written with the pair.
        body.Keys.Should().BeEquivalentTo(
            "sprk_RegardingMatter@odata.bind", "sprk_RegardingProject@odata.bind",
            "sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl", "sprk_regardingrecordnumber",
            "sprk_RegardingRecordType@odata.bind");
        body["sprk_RegardingRecordType@odata.bind"].GetString().Should()
            .Be($"/sprk_recordtype_refs({ScriptedUserClient.CatalogTypeIdOf("sprk_matter"):D})");
        body["sprk_regardingrecordnumber"].ValueKind.Should().Be(JsonValueKind.Null);
        body["sprk_regardingrecordname"].GetString().Should().Be("Smith v. Jones", "a display column the payload sends is its own");
        body["sprk_RegardingProject@odata.bind"].ValueKind.Should().Be(JsonValueKind.Null);
        body["sprk_RegardingMatter@odata.bind"].GetString().Should().Be($"/sprk_matters({OrdinaryMatter:D})");
        _user.RefusedBodies.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_name")]
    [InlineData("statuscode")]
    [InlineData("sprk_CompletedBy@odata.bind")]
    [InlineData("ownerid@odata.bind")]
    public async Task EventFiling_APayloadNamingAnythingButTheFiling_Is400_AndNothingIsWritten(string property)
    {
        // Owner round 36: "it changes only the filing" — every other change to an event is the caller's own update.
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);

        var result = await RefileEvent(new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            [property] = property.EndsWith("@odata.bind", StringComparison.Ordinal) ? $"/systemusers({Caller:D})" : "x",
        });

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFilingCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task EventFiling_MovedUnderASecureMatter_TakesTheToDoFiledUnderTheEventIntoIsolation_AndMirrorsIt()
    {
        // Round 36: "then 148/149's child pass runs when the event moves under ... a secure parent". Before r1c a to-do of the
        // event stayed readable by the business unit under the secure matter until the next sweep.
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000011");
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        ShareWorld.OrdinaryChild("sprk_todo", todoOfEvent, ("sprk_regardingevent", "sprk_event", Event));

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam),
            "the to-do follows its event into isolation in the same request");
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
            "and the secure matter's sharee sees it at once");
    }

    [Fact]
    public async Task EventFiling_ATransientFailureMovingTheToDo_IsCompletedByTheSecondPass()
    {
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000016");
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        ShareWorld.OrdinaryChild("sprk_todo", todoOfEvent, ("sprk_regardingevent", "sprk_event", Event));
        // The first re-own of the to-do is refused; the fault has cleared by the second.
        var writes = 0;
        ShareWorld.RefusingOwnerWritesOf(todoOfEvent);
        ShareWorld.Sequence = () =>
        {
            if (++writes == 2)
                ShareWorld.ClearOwnerWriteFaults();
            return writes;
        };

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        ShareWorld.OwnerWrites.Where(w => w.Id == todoOfEvent).Should().HaveCount(2, "one pass, then the one retry");
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Fact]
    public async Task EventFiling_WhenTheToDoCannotBeMoved_TheReFileStands_AndTheToDoIsLeftAsItWas()
    {
        // ADR-003: the pass never fails the re-file it follows, and never guesses — after the retry the to-do is reported
        // (an ERROR) and left as it was; the two-minute recent-changes pass moves it in (it sees the event's modification).
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000017");
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        ShareWorld.OrdinaryChild("sprk_todo", todoOfEvent, ("sprk_regardingevent", "sprk_event", Event));
        ShareWorld.RefusingOwnerWritesOf(todoOfEvent);

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _world.Assignments.Should().Equal(("sprk_event", Event, Directory.SecureNamedTeam));
        ShareWorld.OwnerWrites.Where(w => w.Id == todoOfEvent).Should().HaveCount(Sprk.Bff.Api.Services.Access.SecureChildReconciler.RefileChildPassAttempts);
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam));
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().BeNull();
    }

    [Fact]
    public async Task EventFiling_MovedOutOfASecureMatter_ByAFullAccessHolder_ReleasesTheToDoFiledUnderIt_AndTakesItsMirrorOff()
    {
        // The release rides the event's own F3 (Full Access on the matter left): the to-do was isolated only through it.
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000012");
        MovedOutOfTheSecureMatter(todoOfEvent, alsoUnderTheSecureMatter: false);

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _world.Assignments.Should().Equal(("sprk_event", Event, Directory.ChildTeam));
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(Directory.ChildTeam),
            "it follows the event out to the event's business unit team");
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().BeNull(
            "owner round 22: its mirror of the secure matter's sharees goes with it");
    }

    [Fact]
    public async Task EventFiling_MovedOutOfASecureMatter_KeepsAToDoAlsoFiledUnderThatMatterIsolated()
    {
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000013");
        MovedOutOfTheSecureMatter(todoOfEvent, alsoUnderTheSecureMatter: true);

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam),
            "secure-if-any: it is still filed under the secure matter itself");
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Fact]
    public async Task EventFiling_OfAnEventThatWasNeverIsolated_ReleasesNothingFiledUnderIt()
    {
        // Owner round 24 item 2: no F3 was asked (the event left no secure record), so an isolated to-do under it — held
        // for an F3 holder's act — is not this re-file's to release.
        var heldTodo = Guid.Parse("a2470000-0000-4000-8000-000000000014");
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        ShareWorld.SecureChild("sprk_todo", heldTodo, ("sprk_regardingevent", "sprk_event", Event));
        _shareTable.Seed("sprk_todo", heldTodo, DataversePrincipalRef.User(Sharee), CollaborateMask);

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        ShareWorld.OwnerOf("sprk_todo", heldTodo).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_todo", heldTodo, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
        ShareWorld.OwnerWrites.Should().NotContain(w => w.Id == heldTodo);
    }

    [Fact]
    public async Task EventFiling_MovedBetweenSecureMatters_MovesTheToDosMirrorToTheNewMattersSharees()
    {
        var secondMatter = Guid.Parse("a2470000-0000-4000-8000-0000000000c1");
        var secondSharee = Guid.Parse("a2470000-0000-4000-8000-0000000000b2");
        var todoOfEvent = Guid.Parse("a2470000-0000-4000-8000-000000000015");
        _world.WithSecureRoot("sprk_matter", secondMatter);
        _world.WithRecord("sprk_event", Event, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        _user.FullAccessOn.Add(SecureMatter);
        _user.OwningTeamOf[Event] = Directory.SecureNamedTeam;
        ShareWorld.SecureRoot("sprk_matter", secondMatter);
        _shareTable.Seed("sprk_matter", secondMatter, DataversePrincipalRef.User(secondSharee), CollaborateMask);
        ShareWorld.SecureChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", secondMatter));
        ShareWorld.SecureChild("sprk_todo", todoOfEvent, ("sprk_regardingevent", "sprk_event", Event));
        _shareTable.Seed("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee), CollaborateMask);

        var result = await RefileEvent(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({secondMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        ShareWorld.OwnerOf("sprk_todo", todoOfEvent).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee)).Should().BeNull(
            "the first matter's sharee loses the to-do with the event");
        _shareTable.MaskOf("sprk_todo", todoOfEvent, DataversePrincipalRef.User(secondSharee)).Should().Be(CollaborateMask,
            "and the second matter's sharee gains it");
    }

    [Fact]
    public async Task CommunicationFiling_ACommunicationMovedUnderASecureMatter_IsPatchedAsTheCaller_ThenOwnedByTheNamedTeam_AndMirrored()
    {
        // PATCH /api/communications/{id}/filing (the communications family, round 28/36) — the Connections writers' route.
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", SecureMatter));

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.Patches.Should().ContainSingle().Which.Path.Should().Be($"sprk_communications({communication:D})");
        _world.Assignments.Should().Equal(("sprk_communication", communication, Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_communication", communication, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Fact]
    public async Task CommunicationFiling_UnderARecordTheCallerCannotAppendTo_IsTheUniformNotFound_AndNothingIsWritten()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _user.NoAppendTo.Add(SecureMatter);

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task CommunicationFiling_AWrittenFiling_ReconcilesTheCommunicationsThread_AfterTheOwnerIsAssigned()
    {
        // spaarkeai-word-add-in-r1 task 129: the thread follows the filing, so the email shows on the record's Messages panel.
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();
        threads
            .Setup(t => t.ReconcileThreadForFilingAsync(communication, Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()))
            .Callback(() => _world.Assignments.Should().NotBeEmpty("the reconcile runs after the filing and its owner are written"))
            .Returns(Task.CompletedTask);

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" }, threads.Object);

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        threads.Verify(t => t.ReconcileThreadForFilingAsync(communication, Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.Is<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(c => c != null), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact]
    public async Task CommunicationFiling_ARefusedFiling_LeavesTheThreadAlone()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _user.NoAppendTo.Add(SecureMatter);
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" }, threads.Object);

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        threads.Verify(t => t.ReconcileThreadForFilingAsync(Moq.It.IsAny<Guid>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Never);
    }

    [Fact]
    public async Task UpdateTool_ReFilingACommunication_ReconcilesItsThreadOnce_ThroughTheAfterRefileStep()
    {
        // Behaviour review F3: dataverse.update_record re-files a communication through the ONE re-file core and then runs
        // SecureChildReconciler.AfterRefileAsync — which now reconciles the thread, so the tool needs no call of its own.
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();

        var result = await UpdateRecordWithShares(
            "sprk_communication", communication, threads.Object, Lookup("sprk_regardingmatter", "sprk_matter", SecureMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        threads.Verify(t => t.ReconcileThreadForFilingAsync(communication, Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.Is<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(c => c != null), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact]
    public async Task UpdateTool_ARefusedReFileOfACommunication_NeverReconcilesItsThread()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _user.NoAppendTo.Add(SecureMatter);
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();

        var result = await UpdateRecordWithShares(
            "sprk_communication", communication, threads.Object, Lookup("sprk_regardingmatter", "sprk_matter", SecureMatter));

        result.Success.Should().BeFalse();
        threads.Verify(t => t.ReconcileThreadForFilingAsync(Moq.It.IsAny<Guid>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Never);
    }

    // ── Ontology task 042b round 2 (D-169, uac-r2 choice A): both re-file paths end in the gate record's re-own ──────────

    [Fact]
    public async Task CommunicationFiling_IntoASecureMatter_RemovesTheGateDecisionRecordsParticipantShares_D169_042bRound3()
    {
        // uac-r2 (042b round 3 K5): a communication whose user-owned gate Decision Record carries D-169 participant shares is re-filed into a
        // SECURE matter. The REAL reconciler's pass over the communication's descendants and the REAL synchronizer (which revokes direct shares
        // outside the mirror) leave none of the participant shares on the record. Round 4: the gate helper runs over THE SAME world (its
        // after-re-file step finds the record, now Secure-team-owned and carrying the mirror's user share), asks the REAL resolver, gets the
        // Secure answer and leaves the record and its shares to the engine.
        var (gate, gateOrg, gateLog) = GateHelperOverTheShareWorld();
        _gateOverShareWorld = gate;
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        var gateRecord = Guid.Parse("a2470000-0000-4000-8000-0000000000d5");
        var participant = Guid.Parse("a2470000-0000-4000-8000-0000000000d6");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        ShareWorldGateRecord(gateRecord, communication);
        _shareTable.Seed("sprk_decisionrecord", gateRecord, DataversePrincipalRef.User(participant), 1);

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _shareTable.MaskOf("sprk_decisionrecord", gateRecord, DataversePrincipalRef.User(participant)).Should().BeNull(
            "a participant who is not a sharee of the secure matter keeps no access to the gate record");
        ShareWorld.OwnerOf("sprk_decisionrecord", gateRecord).Should().Be(DataversePrincipalRef.Team(Directory.SecureNamedTeam),
            "the record follows its communication into isolation");
        _shareTable.MaskOf("sprk_decisionrecord", gateRecord, DataversePrincipalRef.User(Sharee)).Should().NotBeNull(
            "the secure matter's sharee keeps the mirror's share: the gate helper does not revoke a Secure-team-owned record's shares");
        gateLog.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Information
                                              && e.Message.Contains($"Gate Decision Record {gateRecord}", StringComparison.Ordinal)
                                              && e.Message.Contains("left as they are", StringComparison.Ordinal),
            "the helper saw the record, asked the real resolver and skipped it on the Secure answer");
        gateOrg.Verify(o => o.ExecuteAsync(Moq.It.IsAny<Microsoft.Crm.Sdk.Messages.AssignRequest>(), Moq.It.IsAny<CancellationToken>()),
            Moq.Times.Never, "the helper never re-owns a record of a secure matter");
        gateLog.Entries.Should().NotContain(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task GateRecordSharing_OverTheRealResolver_AContactOnlyCommunicationIsUnfiledAndShared_AMatterOneIsFiledAndReowned_D169_042bRound4()
    {
        // 042b round 4: the helper's "filed" test (IsFiled) paired with the REAL RecordOwnershipResolver over the same rows. A communication
        // regarding only a contact is unfiled for both: its record is shared at write, and the resolver's answer on a filing pass keeps it
        // user-owned and shared. One regarding an ordinary matter is filed for both: no participant share, and the record is re-owned at write
        // to the matter's team.
        var (gate, gateOrg, gateLog) = GateHelperOverTheShareWorld();
        var contactOnly = Guid.Parse("a2470000-0000-4000-8000-0000000000e3");
        var matterFiled = Guid.Parse("a2470000-0000-4000-8000-0000000000e4");
        var contactRecord = Guid.Parse("a2470000-0000-4000-8000-0000000000e5");
        var matterRecord = Guid.Parse("a2470000-0000-4000-8000-0000000000e6");
        var participant = Guid.Parse("a2470000-0000-4000-8000-0000000000e7");
        var owner = SecureChildShareWorld.SomeUser;
        ShareWorld.User(participant, SecureChildShareWorld.GeneralBu); // no external flag: internal
        ShareWorld.UserOwnedChild("sprk_communication", contactOnly, ("sprk_regardingperson", "contact", Guid.NewGuid()));
        ShareWorld.UserOwnedChild("sprk_communication", matterFiled, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        foreach (var communication in new[] { contactOnly, matterFiled })
        {
            ShareWorld.Set("sprk_communication", communication, "ownerid", new EntityReference("systemuser", owner));
            _shareTable.Seed("sprk_communication", communication, DataversePrincipalRef.User(participant), 1);
        }

        ShareWorldGateRecord(contactRecord, contactOnly);
        ShareWorldGateRecord(matterRecord, matterFiled);

        await gate.ShareAtWriteAsync(contactRecord, contactOnly, owner);
        await gate.ShareAtWriteAsync(matterRecord, matterFiled, owner);
        await gate.ReownAfterFilingAsync(contactOnly);

        _shareTable.MaskOf("sprk_decisionrecord", contactRecord, DataversePrincipalRef.User(participant)).Should().Be(1,
            "unfiled: the record is shared Read with the communication's internal sharee");
        ShareWorld.OwnerOf("sprk_decisionrecord", contactRecord).Should().Be(DataversePrincipalRef.User(owner),
            "the real resolver answers Unchanged for a communication regarding only a contact");
        ShareWorld.OwnerOf("sprk_decisionrecord", matterRecord).Should().Be(DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam),
            "filed: the real resolver answers the ordinary matter's team and the record is re-owned at write");
        _shareTable.MaskOf("sprk_decisionrecord", matterRecord, DataversePrincipalRef.User(participant)).Should().BeNull(
            "a filed communication's record gets no participant share");
        gateOrg.Verify(o => o.ExecuteAsync(Moq.It.IsAny<Microsoft.Crm.Sdk.Messages.AssignRequest>(), Moq.It.IsAny<CancellationToken>()),
            Moq.Times.Once);
        gateLog.Entries.Should().NotContain(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    private static readonly Guid GateRecord = Guid.Parse("d0d0d0d0-0000-4000-8000-0000000000e1");
    private static readonly Guid GateSharee = Guid.Parse("a0000000-0000-4000-8000-0000000000e2");

    /// <summary>The communication's user-owned gate record, shared with a participant, and the ordinary matter's team as the answer.</summary>
    private void SeedGateRecordOf(Guid communication)
    {
        _gate.WithGateRecord(GateRecord, communication, Caller).Share(Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld.Record, GateRecord, GateSharee);
        _gate.OwnerAnswers(RecordOwnerResolution.Owned(Directory.ChildTeam));
    }

    private void TheGateRecordIsTeamOwnedAndUnshared()
    {
        _gate.Rows[(Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld.Record, GateRecord)]
            .GetAttributeValue<EntityReference>("owningteam").Id.Should().Be(Directory.ChildTeam);
        _gate.RecordSharees(GateRecord).Should().BeEmpty("its participant shares are revoked once the team owner reads back");
    }

    [Fact]
    public async Task CommunicationFiling_UnderAnOrdinaryMatter_ReownsTheGateDecisionRecord_AndRevokesItsShares_D169()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        SeedGateRecordOf(communication);

        var result = await RefileCommunication(
            communication, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        TheGateRecordIsTeamOwnedAndUnshared();
    }

    [Fact]
    public async Task UpdateTool_ReFilingACommunication_ReownsTheGateDecisionRecord_AndRevokesItsShares_D169()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.UserOwnedChild("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        SeedGateRecordOf(communication);

        var result = await UpdateRecordWithShares(
            "sprk_communication", communication, Lookup("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        TheGateRecordIsTeamOwnedAndUnshared();
    }

    // ── #2091: a filing route's write that moves none of the row's parents (RecordOwnerResolution.ParentsUnchanged — every lookup
    //    it sets already names that record in that column, every column it clears held no parent) is no re-file ─────────────

    public static TheoryData<string, string> FilingRoutesAndTheLookupOfAToDoUnderTheirRow => new()
    {
        { "event-filing", "sprk_regardingevent" },
        { "communication-filing", "sprk_regardingcommunication" },
    };

    [Theory(DisplayName = "#2091: a filing route re-binding the matter the row is already filed under writes it and runs no step after a re-file")]
    [MemberData(nameof(FilingRoutesAndTheLookupOfAToDoUnderTheirRow))]
    public async Task FilingRoute_ReBindingTheHeldMatter_IsWritten_AndRunsNoStepAfterARefile(string route, string todoLookup)
    {
        var (table, id) = route == "event-filing"
            ? ("sprk_event", Event)
            : ("sprk_communication", Guid.Parse("a2091000-0000-4000-8000-0000000000a1"));
        var todo = Guid.Parse("a2091000-0000-4000-8000-0000000000a2");
        _world.WithRecord(table, id, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        _user.OwningTeamOf[id] = Directory.SecureNamedTeam;
        ShareWorld.SecureChild(table, id, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        // An ordinary to-do under the isolated row (drift the two-minute net corrects): the step's pass would isolate it now.
        ShareWorld.OrdinaryChild("sprk_todo", todo, (todoLookup, table, id));
        SeedGateRecordOf(id);
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();

        var result = await RefileThroughWithThreads(
            route, id, new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" }, threads.Object);

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.Patches.Should().ContainSingle("the caller's own update is written");
        _world.Assignments.Should().BeEmpty("nothing it is filed under moved, so its owner is not re-decided");
        _shareTable.MaskOf(table, id, DataversePrincipalRef.User(Sharee)).Should().BeNull("the step's mirror did not run");
        ShareWorld.OwnerOf("sprk_todo", todo).Should().Be(DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam),
            "the step's pass over what is filed under the row did not run");
        threads.Verify(t => t.ReconcileThreadForFilingAsync(Moq.It.IsAny<Guid>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.IsAny<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Never);
        _gate.Entities.Verify(
            e => e.RetrieveMultipleAsync(Moq.It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), Moq.It.IsAny<CancellationToken>()),
            Moq.Times.Never, "the step's gate Decision Record re-own did not run");
        _gate.RecordSharees(GateRecord).Should().Equal(GateSharee);
    }

    [Fact(DisplayName = "#2091 (b): the held matter re-bound WITH a different secure ancestor (a secure project) is a re-file — the step runs")]
    public async Task CommunicationFiling_TheHeldMatterPlusASecureProject_IsARefile_TheStepRuns()
    {
        // ParentsUnchanged compares COLUMN BY COLUMN: sprk_regardingmatter re-binds the matter it holds (unchanged), but
        // sprk_regardingproject now names a secure project it did not hold — a parent change, so the row is re-filed.
        var communication = Guid.Parse("a2091000-0000-4000-8000-0000000000a3");
        var secureProject = Guid.Parse("a2091000-0000-4000-8000-0000000000a4");
        _world.WithSecureRoot("sprk_project", secureProject);
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter),
        });
        ShareWorld.SecureRoot("sprk_project", secureProject);
        _shareTable.Seed("sprk_project", secureProject, DataversePrincipalRef.User(Sharee), CollaborateMask);
        // What the caller's PATCH leaves: the same matter, and the secure project too.
        ShareWorld.OrdinaryChild("sprk_communication", communication,
            ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter), ("sprk_regardingproject", "sprk_project", secureProject));
        SeedGateRecordOf(communication);
        var threads = new Moq.Mock<Sprk.Bff.Api.Services.Communication.IThreadResolver>();

        var result = await RefileCommunication(communication, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({secureProject:D})",
        }, threads.Object);

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _world.Assignments.Should().Equal(("sprk_communication", communication, Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_communication", communication, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
            "the step's mirror ran: the secure project's sharee sees the message");
        threads.Verify(t => t.ReconcileThreadForFilingAsync(communication, Moq.It.IsAny<Sprk.Bff.Api.Services.Communication.FilingReconcileHost>(), Moq.It.Is<Sprk.Bff.Api.Services.Access.SecureRemovalCaller?>(c => c != null), Moq.It.IsAny<Func<CancellationToken, Task>?>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Once,
            "the step ran once (it reconciles a communication's thread)");
        TheGateRecordIsTeamOwnedAndUnshared();
    }

    /// <summary><see cref="RefileThrough"/> for the two filing routes, with the step's thread seam.</summary>
    private Task<IResult> RefileThroughWithThreads(
        string route, Guid id, Dictionary<string, object?> payload, Sprk.Bff.Api.Services.Communication.IThreadResolver threads) =>
        route == "event-filing"
            ? Sprk.Bff.Api.Api.Events.EventEndpoints.RefileEventAsync(
                id, Payload(payload), _user, _world.Resolver(), Restamper(), Children(threads), HttpContextOfCaller(),
                NullLogger<Program>.Instance, CancellationToken.None)
            : RefileCommunication(id, payload, threads);

    [Fact]
    public async Task CommunicationFiling_WithTheAssociationStatus_Is400_TheStatusIsTheCallersOwnUpdate()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000005");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam);

        var result = await RefileCommunication(communication, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = null,
            ["sprk_associationstatus"] = null,
        });

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFilingCode);
        _user.Patches.Should().BeEmpty();
    }

    public static TheoryData<string, bool> FilingShapes => new()
    {
        { "{}", false },
        { "[]", false },
        { "\"x\"", false },
        { "{\"sprk_regarding\":null}", false },
        { "{\"@odata.etag\":\"W/1\"}", false },
        { "{\"sprk_regardingrecordid\":\"x\",\"sprk_name\":\"y\"}", false },
        { "{\"sprk_RegardingMatter@odata.bind\":\"/sprk_matters(00000000-0000-0000-0000-000000000001)\"}", true },
        { "{\"sprk_RegardingRecordType@odata.bind\":null,\"sprk_regardingrecordid\":null}", true },
        { "{\"sprk_regardingrecordnumber\":\"MAT-1\",\"sprk_regardingrecordurl\":null,\"sprk_regardingrecordname\":\"A\"}", true },
    };

    [Theory]
    [MemberData(nameof(FilingShapes))]
    public void FilingShape_AcceptsOnlyTheRegardingLookupsAndTheResolverFields(string json, bool accepted)
    {
        using var document = JsonDocument.Parse(json);

        var problem = ChildRecordEndpoints.FilingShapeProblem(document.RootElement.Clone(), "sprk_event");

        if (accepted)
        {
            problem.Should().BeNull();
        }
        else
        {
            Status(problem!).Should().Be(StatusCodes.Status400BadRequest);
            ReasonCode(problem!).Should().Be(ChildRecordEndpoints.NotFilingCode);
        }
    }

    /// <summary>
    /// An event filed under the secure matter (isolated, with a to-do under it isolated and mirrored), that a Full Access
    /// holder moves to the ordinary matter. The share world sees the PATCH's result (the event under the ordinary matter);
    /// the event's business unit team is known to it so the released to-do's owner can be derived.
    /// </summary>
    private void MovedOutOfTheSecureMatter(Guid todoOfEvent, bool alsoUnderTheSecureMatter)
    {
        _world.WithRecord("sprk_event", Event, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        _user.FullAccessOn.Add(SecureMatter);
        _user.OwningTeamOf[Event] = Directory.SecureNamedTeam;
        ShareWorld.Add("businessunit", Directory.ChildBu, ("name", "Spaarke Business Unit 1"));
        ShareWorld.Team(Directory.ChildTeam, Directory.ChildBu, "Spaarke Business Unit 1", isDefault: true, teamType: 0);
        ShareWorld.SecureChild("sprk_event", Event, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        var lookups = alsoUnderTheSecureMatter
            ? new[] { ("sprk_regardingevent", "sprk_event", Event), ("sprk_regardingmatter", "sprk_matter", SecureMatter) }
            : new[] { ("sprk_regardingevent", "sprk_event", Event) };
        ShareWorld.SecureChild("sprk_todo", todoOfEvent, lookups);
        _shareTable.Seed("sprk_todo", todoOfEvent, DataversePrincipalRef.User(Sharee), CollaborateMask);
    }

    /// <summary>
    /// Every table moved through <c>PATCH /api/v1/child-records/{table}/{id}</c>, with its matter lookup. An invoice is on the
    /// route but never moved (task 045g rule 1, owner EB-D-231): its cases are <see cref="ChildRefile_AnInvoice_IsNeverMovedUnderAnotherMatter_AndKeepsItsOwnerAndShares"/>.
    /// </summary>
    public static TheoryData<string, string, string> CensusRefileTablesUnderAMatter => new()
    {
        { "sprk_todo", "sprk_RegardingMatter", "sprk_regardingmatter" },
        { "sprk_memo", "sprk_RegardingMatter", "sprk_regardingmatter" },
        { "sprk_reportcard", "sprk_RegardingMatter", "sprk_regardingmatter" },
        { "sprk_analysis", "sprk_RegardingMatter", "sprk_regardingmatter" },
    };

    [Fact]
    public void TheRefileTheory_CoversEveryRefileTable()
    {
        CensusRefileTablesUnderAMatter.Select(row => (string)row[0]).Append("sprk_invoice").Should()
            .BeEquivalentTo(ChildRecordEndpoints.RefileTables, "a table added to the re-file route gets its cases");
    }

    [Theory]
    [InlineData("into a secure matter")]
    [InlineData("out of a secure matter")]
    [InlineData("under a matter the caller cannot append to")]
    public async Task ChildRefile_AnInvoice_IsNeverMovedUnderAnotherMatter_AndKeepsItsOwnerAndShares(string move)
    {
        var row = Guid.Parse("a2470000-0000-4000-8000-00000000000a");
        var (from, to) = move == "out of a secure matter" ? (SecureMatter, OrdinaryMatter) : (OrdinaryMatter, SecureMatter);
        _user.RowValues[row] = new Dictionary<string, object?> { ["_sprk_matter_value"] = from.ToString("D") };
        _world.WithRecord("sprk_invoice", row, Directory.ChildBu, owningTeam: Directory.ChildTeam,
            extra: new() { ["sprk_matter"] = new EntityReference("sprk_matter", from) });
        if (move == "under a matter the caller cannot append to")
            _user.NoAppendTo.Add(SecureMatter);

        var result = await RefileChild("sprk_invoice", row, new() { ["sprk_Matter@odata.bind"] = $"/sprk_matters({to:D})" });

        Status(result).Should().Be(StatusCodes.Status400BadRequest, Detail(result));
        ReasonCode(result).Should().Be(InvoiceFamilyCoreRecordGuard.InvoiceCoreRecordFixedCode);
        Detail(result).Should().NotContain(to.ToString("D")).And.NotContain(from.ToString("D"));
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(CensusRefileTablesUnderAMatter))]
    public async Task ChildRefile_EveryCensusTable_MovedUnderASecureMatter_IsOwnedByTheNamedTeam_AndMirrored(
        string table, string navigation, string column)
    {
        var row = Guid.Parse("a2470000-0000-4000-8000-000000000007");
        _world.WithRecord(table, row, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild(table, row, (column, "sprk_matter", SecureMatter));

        var result = await RefileChild(table, row, new() { [$"{navigation}@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.Patches.Should().ContainSingle();
        _world.Assignments.Should().Equal((table, row, Directory.SecureNamedTeam));
        _shareTable.MaskOf(table, row, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Theory]
    [MemberData(nameof(CensusRefileTablesUnderAMatter))]
    public async Task ChildRefile_EveryCensusTable_MovedOutOfASecureMatter_ByAFullAccessHolder_ReturnsToTheBusinessUnitTeam_AndLosesTheMirror(
        string table, string navigation, string column)
    {
        var row = Guid.Parse("a2470000-0000-4000-8000-000000000008");
        _world.WithRecord(table, row, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            [column] = new EntityReference("sprk_matter", SecureMatter),
        });
        ShareWorld.SecureChild(table, row, (column, "sprk_matter", SecureMatter));
        _shareTable.Seed(table, row, DataversePrincipalRef.User(Sharee), CollaborateMask);
        _user.FullAccessOn.Add(SecureMatter);
        _user.OwningTeamOf[row] = Directory.SecureNamedTeam;
        ShareWorld.Set(table, row, column, new EntityReference("sprk_matter", OrdinaryMatter));

        var result = await RefileChild(table, row, new() { [$"{navigation}@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _world.Assignments.Should().Equal((table, row, Directory.ChildTeam));
        _shareTable.MaskOf(table, row, DataversePrincipalRef.User(Sharee)).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(CensusRefileTablesUnderAMatter))]
    public async Task ChildRefile_EveryCensusTable_UnderAMatterTheCallerCannotAppendTo_IsTheUniformNotFound_AndNothingIsWritten(
        string table, string navigation, string column)
    {
        _ = column;
        var row = Guid.Parse("a2470000-0000-4000-8000-000000000009");
        _world.WithRecord(table, row, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _user.NoAppendTo.Add(SecureMatter);

        var result = await RefileChild(table, row, new() { [$"{navigation}@odata.bind"] = $"/sprk_matters({SecureMatter:D})" });

        Status(result).Should().Be(StatusCodes.Status404NotFound);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    // ── Task 147 r1c: the chat update tool runs the SAME after-re-file mirror (one implementation) ──────────────

    [Fact]
    public async Task UpdateTool_MovingAToDoUnderASecureMatter_SharesItWithTheMattersSharees_Inline()
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));

        var result = await UpdateRecordWithShares(
            "sprk_todo", Todo, Lookup("sprk_regardingmatter", "sprk_matter", SecureMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.SecureNamedTeam));
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }

    [Fact]
    public async Task UpdateTool_MovingAToDoOutOfASecureMatter_ByAFullAccessHolder_TakesTheMirroredSharesOff()
    {
        // Before r1c the chat tool's move out left the secure record's sharees on the row for good: the two-minute share
        // job looks only at Secure-team-owned rows, so nothing ever took them off.
        _world.WithRecord("sprk_todo", Todo, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        ShareWorld.SecureChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        _shareTable.Seed("sprk_todo", Todo, DataversePrincipalRef.User(Sharee), CollaborateMask);
        _user.FullAccessOn.Add(SecureMatter);
        ShareWorld.Set("sprk_todo", Todo, "sprk_regardingmatter", new EntityReference("sprk_matter", OrdinaryMatter));

        var result = await UpdateRecordWithShares(
            "sprk_todo", Todo, Lookup("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.ChildTeam));
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().BeNull();
    }

    [Theory(DisplayName = "#2091 r5: the chat update tool shares the writers' isolation read — one fault is retried and the move out releases; a second is a faulted answer that releases nothing")]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task UpdateTool_MovingAToDoOutOfASecureMatter_RetriesTheIsolationReadOnce(int faultsBeforeItHeals, bool released)
    {
        _world.WithRecord("sprk_todo", Todo, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        ShareWorld.SecureChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        _shareTable.Seed("sprk_todo", Todo, DataversePrincipalRef.User(Sharee), CollaborateMask);
        _user.FullAccessOn.Add(SecureMatter);
        ShareWorld.Set("sprk_todo", Todo, "sprk_regardingmatter", new EntityReference("sprk_matter", OrdinaryMatter));
        var faults = 0;
        ShareWorld.QueryFault = () =>
        {
            if (++faults == faultsBeforeItHeals)
                ShareWorld.ClearQueryFaults();
            return new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.");
        };
        ShareWorld.FailingQueriesOf("sprk_todo");

        var result = await UpdateRecordWithShares(
            "sprk_todo", Todo, Lookup("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        faults.Should().Be(faultsBeforeItHeals, "the read, and at most one retry");
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.ChildTeam));
        if (released)
            _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().BeNull("the retried read answered");
        else
            _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask,
                "whether the row WAS isolated is unknown, so nothing is released");
    }

    [Fact]
    public async Task UpdateTool_ReFilingANeverIsolatedToDo_KeepsItsOwnShares()
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));
        _shareTable.Seed("sprk_todo", Todo, DataversePrincipalRef.User(Sharee), 1);

        var result = await UpdateRecordWithShares(
            "sprk_todo", Todo, Lookup("sprk_regardingmatter", "sprk_matter", OrdinaryMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().Be(1,
            "owner round 22: a share on a never-isolated row is its user's own intent");
    }

    /// <summary>The chat update tool with a scope that resolves the REAL reconciler (and its synchronizer) over this test's
    /// share world.</summary>
    private Task<Sprk.Bff.Api.Services.Ai.ToolResult> UpdateRecordWithShares(
        string table, Guid id, params (string Column, JsonElement Value)[] item) =>
        UpdateRecordWithShares(table, id, threads: null, item);

    private Task<Sprk.Bff.Api.Services.Ai.ToolResult> UpdateRecordWithShares(
        string table, Guid id, Sprk.Bff.Api.Services.Communication.IThreadResolver? threads,
        params (string Column, JsonElement Value)[] item)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped(services, _ => Children(threads));
        var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var scopes = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(provider);

        return new Sprk.Bff.Api.Services.Ai.Handlers.DataverseUpdateRecordHandler(
                _user,
                new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                NullLogger<Sprk.Bff.Api.Services.Ai.Handlers.DataverseUpdateRecordHandler>.Instance,
                _world.Resolver(),
                Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
                scopes, appOnlyEntities: GuardReaderOverTheWorld())
            .ExecuteChatAsync(
                BuildChatInvocationContext(
                    toolArgumentsJson: JsonSerializer.Serialize(new
                    {
                        tablename = table,
                        recordId = id,
                        item = item.ToDictionary(i => i.Column, i => i.Value),
                    })) with
                { UserId = Guid.NewGuid().ToString() },
                BuildAnalysisTool(nameof(Sprk.Bff.Api.Services.Ai.Handlers.DataverseUpdateRecordHandler)), CancellationToken.None);
    }

    // ── Task 147 r1c-v1 (verifier item 1): the body Dataverse RECEIVES. A lookup is set AND cleared through its navigation
    //    property (`{Nav}@odata.bind`); its logical name is not a Web API property. The scripted Dataverse refuses a body
    //    that names one (`RefusedBodies`, 400 0x80060888), as the real one does — before r1c-v1 every clear reached it as
    //    `"<logical name>": null`, so every re-file that cleared a lookup (the resolver's pre-clear, Connections' unlink
    //    and clear, the side pane's clear, the chat tool's clear) failed live while these tests passed. ─────────────────

    [Fact]
    public async Task ChildRefile_TheResolversSetAndPreClear_ReachDataverseAsNavigationPropertyBinds_NeverALogicalName()
    {
        // A RegardingResolver selection on a saved to-do: the chosen lookup, the pre-cleared sibling, a resolver field.
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        ShareWorld.OrdinaryChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));

        var result = await RefileChild("sprk_todo", Todo, new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
            ["sprk_RegardingProject@odata.bind"] = null,
            ["sprk_regardingrecordname"] = "Secure matter",
        });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.RefusedBodies.Should().BeEmpty();
        var body = BodyOf(_user.Patches.Should().ContainSingle().Subject.Body);
        body.Keys.Should().BeEquivalentTo(
            "sprk_RegardingMatter@odata.bind", "sprk_RegardingProject@odata.bind", "sprk_regardingrecordname");
        body["sprk_RegardingProject@odata.bind"].ValueKind.Should().Be(JsonValueKind.Null);
        body["sprk_RegardingMatter@odata.bind"].GetString().Should().Be($"/sprk_matters({SecureMatter:D})");
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.SecureNamedTeam));
    }

    [Fact]
    public async Task ChildRefile_AClearOnlyMoveOutOfASecureMatter_ClearsThroughTheNavigationProperty_ReturnsTheRowToItsBusinessUnit_AndTakesTheMirrorOff()
    {
        // AC3 through a CLEAR (the resolver's "clear", a move out of every secure record) by a Full Access holder.
        _world.WithRecord("sprk_todo", Todo, Directory.SecureBu, owningTeam: Directory.SecureNamedTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        });
        ShareWorld.SecureChild("sprk_todo", Todo, ("sprk_regardingmatter", "sprk_matter", SecureMatter));
        _shareTable.Seed("sprk_todo", Todo, DataversePrincipalRef.User(Sharee), CollaborateMask);
        _user.FullAccessOn.Add(SecureMatter);
        _user.OwningTeamOf[Todo] = Directory.SecureNamedTeam;
        ShareWorld.Set("sprk_todo", Todo, "sprk_regardingmatter", null); // what the caller's PATCH leaves

        var result = await RefileChild("sprk_todo", Todo, new() { ["sprk_RegardingMatter@odata.bind"] = null });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.RefusedBodies.Should().BeEmpty();
        _user.Patches.Should().ContainSingle().Which.Body.Should().Be("{\"sprk_RegardingMatter@odata.bind\":null}");
        _world.Assignments.Should().Equal(("sprk_todo", Todo, Directory.ChildTeam));
        _shareTable.MaskOf("sprk_todo", Todo, DataversePrincipalRef.User(Sharee)).Should().BeNull(
            "the secure record's sharees no longer reach a child cleared out of it");
    }

    [Fact]
    public async Task CommunicationFiling_AConnectionsUnlink_ClearsThroughTheNavigationProperty()
    {
        var communication = Guid.Parse("a2470000-0000-4000-8000-000000000006");
        _world.WithRecord("sprk_communication", communication, Directory.ChildBu, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter),
            ["createdby"] = new EntityReference("systemuser", Caller),
        });

        var result = await RefileCommunication(communication, new() { ["sprk_RegardingMatter@odata.bind"] = null });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.RefusedBodies.Should().BeEmpty();
        _user.Patches.Should().ContainSingle().Which.Body.Should().Be("{\"sprk_RegardingMatter@odata.bind\":null}");
    }

    [Fact]
    public async Task UpdateTool_ClearingALookupByItsLogicalName_ClearsThroughItsNavigationProperty()
    {
        // The chat tool's item is keyed by logical name (the GA MCP contract); the body is not.
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter),
        });

        var result = await UpdateRecord("sprk_todo", Todo, ("sprk_regardingmatter", JsonNull));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.RefusedBodies.Should().BeEmpty();
        _user.Patches.Should().ContainSingle().Which.Body.Should().Be("{\"sprk_RegardingMatter@odata.bind\":null}");
    }

    [Fact]
    public async Task UpdateTool_ClearingAPolymorphicLookup_ClearsThroughOneNavigationProperty_TheFirstByName()
    {
        var task = Guid.Parse("a2470000-0000-4000-8000-000000000021");

        var result = await UpdateRecord("task", task, ("regardingobjectid", JsonNull), ("description", JsonNull));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.RefusedBodies.Should().BeEmpty();
        _user.Patches.Should().ContainSingle().Which.Body.Should().Be(
            "{\"regardingobjectid_sprk_matter@odata.bind\":null,\"description\":null}",
            "every navigation property of a polymorphic lookup binds the same column; a plain column's null stays its own");
    }

    [Fact]
    public async Task ChildCreate_APayloadClearingALookup_CreatesWithTheNavigationPropertysNullBind()
    {
        var result = await CreateChild("sprk_todo", new()
        {
            ["sprk_name"] = "x",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            ["sprk_RegardingProject@odata.bind"] = null,
        });

        Status(result).Should().Be(StatusCodes.Status201Created, Detail(result));
        var fields = _appCreates.Should().ContainSingle().Subject.Fields;
        fields.Should().ContainKey("sprk_RegardingProject@odata.bind")
            .WhoseValue.Should().BeOfType<JsonElement>().Which.ValueKind.Should().Be(JsonValueKind.Null);
        fields.Keys.Should().NotContain(k => k.Equals("sprk_regardingproject", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("{\"sprk_RegardingMatter@odata.bind\":\"/sprk_matters(a2460000-0000-4000-8000-000000000002)\",\"sprk_regardingmatter@odata.bind\":null}")]
    [InlineData("{\"sprk_regardingmatter\":null,\"sprk_RegardingMatter@odata.bind\":\"/sprk_matters(a2460000-0000-4000-8000-000000000002)\"}")]
    [InlineData("{\"sprk_RegardingMatter@odata.bind\":\"/sprk_matters(a2460000-0000-4000-8000-000000000002)\",\"sprk_regardingmatter@odata.bind\":\"/sprk_matters(a2460000-0000-4000-8000-000000000001)\"}")]
    [InlineData("{\"sprk_RegardingMatter@odata.bind\":null,\"sprk_regardingMatter@odata.bind\":null}")]
    public async Task ChildRefile_APayloadNamingOneLookupTwice_IsRefused400_AndNothingIsWritten(string json)
    {
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        using var document = JsonDocument.Parse(json);

        var result = await ChildRecordEndpoints.RefileAsync(
            "sprk_todo", Todo, document.RootElement.Clone(), _user, _world.Resolver(), Restamper(), Children(), AppEntities(),
            HttpContextOfCaller(), NullLogger<Program>.Instance, CancellationToken.None);

        Status(result).Should().Be(StatusCodes.Status400BadRequest);
        ReasonCode(result).Should().Be(ChildRecordEndpoints.InvalidPayloadCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task ChildRefile_WhenTheOwnerCannotBeSettledAgainstConcurrentWriters_Answers409RecordOwnerUnsettled_NotA500()
    {
        // #2143 F2: the shared re-file core (child records, event filing, communication filing) answers the resolver's typed
        // "owner unsettled" as a 409 with a stable reason code — reload and retry — never the global 500.
        _world.WithRecord("sprk_todo", Todo, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        var ownership = new RecordOwnershipResolverDouble
        {
            FaultAfterChange = new RecordOwnerUnsettledException("sprk_todo", Todo, "test: unsettled"),
        };

        var result = await ChildRecordEndpoints.RefileAsync(
            "sprk_todo", Todo, Payload(new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" }),
            _user, ownership, Restamper(), Children(), AppEntities(), HttpContextOfCaller(), NullLogger<Program>.Instance,
            CancellationToken.None);

        Status(result).Should().Be(StatusCodes.Status409Conflict, Detail(result));
        ReasonCode(result).Should().Be(RecordOwnerUnsettledException.ReasonCode);
        Detail(result).Should().Contain("Reload it and try again").And.NotContain(Todo.ToString("D"));
        ownership.Reparents.Should().ContainSingle("the re-file reached the resolver");
    }

    // ── Task 147 r1c-v1 (verifier item 2, AC9): a row the caller may not READ answers exactly as a row that does not
    //    exist, on every route that runs the ONE re-file (Dataverse answers the first 403, the second 404) ─────────────

    public static TheoryData<string> RowReadRoutes => new() { "child-records", "event-filing", "communication-filing" };

    [Theory]
    [MemberData(nameof(RowReadRoutes))]
    public async Task ARowTheCallerMayNotRead_AnswersExactlyAsARowThatDoesNotExist(string route)
    {
        var unreadable = Guid.Parse("a2470000-0000-4000-8000-0000000000f1");
        var absent = Guid.Parse("a2470000-0000-4000-8000-0000000000f2");
        _user.UnreadableRows.Add(unreadable);
        _user.InvisibleRows.Add(absent);
        var payload = new Dictionary<string, object?> { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})" };

        var denied = await RefileThrough(route, unreadable, payload);
        var missing = await RefileThrough(route, absent, payload);

        Status(denied).Should().Be(StatusCodes.Status404NotFound, "an existing row the caller cannot read is not disclosed");
        ProblemOf(denied).Should().Be(ProblemOf(missing),
            "the same status, title, detail and reason code as a row that does not exist (round 9, AC9)");
        Detail(denied).Should().NotContain("privilege").And.NotContain(unreadable.ToString("D"));
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    private Task<IResult> RefileThrough(string route, Guid id, Dictionary<string, object?> payload) => route switch
    {
        "child-records" => RefileChild("sprk_todo", id, payload),
        "event-filing" => Sprk.Bff.Api.Api.Events.EventEndpoints.RefileEventAsync(
            id, Payload(payload), _user, _world.Resolver(), Restamper(), Children(), HttpContextOfCaller(),
            NullLogger<Program>.Instance, CancellationToken.None),
        _ => RefileCommunication(id, payload),
    };

    private static (int? Status, string? Title, string? Detail, string? ReasonCode) ProblemOf(IResult result) =>
        (Status(result), (result as ProblemHttpResult)?.ProblemDetails.Title, Detail(result), ReasonCode(result));

    private static readonly JsonElement JsonNull = JsonSerializer.SerializeToElement<object?>(null);

    private static Dictionary<string, JsonElement> BodyOf(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    // ── Harness ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// POST /api/v1/child-records/{table}'s REAL handler. The secure-create plan is a gate over a Dataverse with no rows (no
    /// record is filed under anything secure) unless a test passes its own (ontology task 046: a work assignment's plan);
    /// the host has no AssignedAccessMaterializer (its inline step logs and leaves a root to the job — never fails).
    /// </summary>
    private Task<IResult> CreateChild(
        string table, Dictionary<string, object?> payload, SecureRootFilingGate? gate = null, IDataverseUserClient? user = null,
        IServiceScopeFactory? scopes = null) =>
        ChildRecordEndpoints.CreateAsync(
            table, Payload(payload), user ?? _user,
            RouteRecordCreation.Over(
                _world.Resolver(), _appOnly.Object, Restamper(), Shares(), gate ?? SecureRootFilingGateFixtures.NothingSecure(),
                scopes, _routeMembership.Object),
            HttpContextOfCaller(), NullLogger<Program>.Instance, CancellationToken.None);

    /// <summary>Task 017: the membership publisher the route's create (through the service) publishes to.</summary>
    private readonly Moq.Mock<Sprk.Bff.Api.Services.Ai.Membership.Events.IMembershipEventPublisher> _routeMembership = new();

    private Task<IResult> RefileChild(string table, Guid id, Dictionary<string, object?> payload) =>
        ChildRecordEndpoints.RefileAsync(
            table, id, Payload(payload), _user, _world.Resolver(), Restamper(), Children(), AppEntities(), HttpContextOfCaller(),
            NullLogger<Program>.Instance, CancellationToken.None);

    /// <summary>PATCH /api/v1/events/{id}/filing's REAL handler (the route's filters are pinned through the real mapper by
    /// EventEndpointsAuthorizationContractTests).</summary>
    private Task<IResult> RefileEvent(Dictionary<string, object?> payload) =>
        Sprk.Bff.Api.Api.Events.EventEndpoints.RefileEventAsync(
            Event, Payload(payload), _user, _world.Resolver(), Restamper(), Children(), HttpContextOfCaller(),
            NullLogger<Program>.Instance, CancellationToken.None);

    /// <summary>The ONE re-file core (<see cref="ChildRecordEndpoints.UpdateAsync"/>, filing columns only) that
    /// PATCH /api/communications/{id}/filing calls. It does NOT run the route handler, so it queues no Signal trigger; the
    /// route's trigger is driven by <c>RefileCommunicationWithTrigger</c>.</summary>
    /// <remarks>Task 129: <paramref name="threads"/> is the reconciler's thread resolver — the route reaches the thread
    /// reconcile only through SecureChildReconciler.AfterRefileAsync.</remarks>
    private Task<IResult> RefileCommunication(
        Guid communication, Dictionary<string, object?> payload,
        Sprk.Bff.Api.Services.Communication.IThreadResolver? threads = null) =>
        ChildRecordEndpoints.UpdateAsync(
            "sprk_communication", communication, Payload(payload), _user, _world.Resolver(), Restamper(), Children(threads),
            HttpContextOfCaller(), NullLogger<Program>.Instance, CancellationToken.None, filingOnly: true,
            appOnlyEntities: GuardReaderOverTheWorld());

    private static CoreAncestorRestamper Restamper() =>
        new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper;

    private static JsonElement Payload(Dictionary<string, object?> payload) => JsonSerializer.SerializeToElement(payload);

    /// <remarks>#2799: with the host's application writer of locked invoice-family columns in its request services.</remarks>
    private HttpContext HttpContextOfCaller() => new DefaultHttpContext
    {
        RequestServices = LockedWriteServices(),
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("oid", CallerOid.ToString()),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", CallerOid.ToString()),
        }, "test")),
    };

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string? ReasonCode(IResult result) =>
        result is ProblemHttpResult problem && problem.ProblemDetails.Extensions.TryGetValue("reasonCode", out var code)
            ? code?.ToString()
            : null;

    private static string? Detail(IResult result) => (result as ProblemHttpResult)?.ProblemDetails.Detail;
}
