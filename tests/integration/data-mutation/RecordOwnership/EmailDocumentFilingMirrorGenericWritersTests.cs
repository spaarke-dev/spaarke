// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3e (owner 2026-12-06, option A) — the three generic writers whose
//     plain write (no ownership parent moves) used to skip the email-document mirror: the playbook output mapping
//     (DataverseUpdateHandler), the Update Record node (UpdateRecordActionCore) and the field-mapping push
//     (FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync). A plain write of an email communication's non-parent regarding
//     lookup or its association status now runs the mirror's session around it, so the email documents that follow the
//     communication take its filing; any other write, and any other table, is as before. A switch of the primary through these
//     writers reaches the re-file (the pair planner adds the lookup C holds), so it is a control here (part 3d's session).
//
// The REAL writers, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorGenericWritersTests
{
    private static readonly Guid Organization = Guid.Parse("15415415-0000-4000-8000-000000000801");
    private static readonly Guid MatterType = Guid.Parse("15415415-0000-4000-8000-000000000802");
    private static readonly Guid ProjectType = Guid.Parse("15415415-0000-4000-8000-000000000803");

    /// <summary>A to-do: a table other than the communication, written the same way.</summary>
    private static readonly Guid Event = Guid.Parse("15415415-0000-4000-8000-000000000804");

    private static readonly Guid Person = OwnershipDirectory.CallerUserId;
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    /// <summary>The person's own read (MSCRMCallerID) of a moved pair's display: it finds nothing, so the display is cleared.</summary>
    private static IImpersonatedCommunicationQuery PersonsRead()
    {
        var query = new Mock<IImpersonatedCommunicationQuery>();
        query.Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Dictionary<string, System.Text.Json.JsonElement>>());
        return query.Object;
    }

    private readonly EmailFilingMirrorWorld _world = new();

    /// <summary>Every write a path sent through the field-mapping service (table, id, payload).</summary>
    private readonly List<(string Table, Guid Id, Dictionary<string, object?> Fields)> _writes = new();

    public EmailDocumentFilingMirrorGenericWritersTests()
    {
        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
        _world.AppOnly
            .Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string table, CancellationToken _) => Task.FromResult(table switch
            {
                "sprk_organization" => "sprk_organizations",
                "sprk_recordtype_ref" => "sprk_recordtype_refs",
                _ => table + "s",
            }));
        _world.Directory
            .WithRecord("sprk_organization", Organization, OwnershipDirectory.ChildBu)
            .WithRecord("sprk_recordtype_ref", MatterType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" })
            .WithRecord("sprk_recordtype_ref", ProjectType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_project" })
            .WithRecord("sprk_event", Event, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The communication, its documents, and the three changes of its filing
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public enum Change
    {
        /// <summary>An organization linked (a regarding lookup that is no ownership parent).</summary>
        Organization,

        /// <summary>The project C already holds made its primary record (the regarding pair alone).</summary>
        PrimarySwitch,

        /// <summary>A Suggested filing confirmed (the association status set to Resolved).</summary>
        Resolved,
    }

    /// <summary>C as each change starts from, and its email documents (each holding what C's filing gave it, or nothing).</summary>
    private void Given(Change change)
    {
        if (change == Change.Resolved)
        {
            // C suggested on the old matter alone; a Suggested filing writes no document, so they are filed to nothing.
            _world.EmailCommunication(
                ("sprk_regardingmatter", MatterRef(OldMatter)),
                ("sprk_regardingrecordid", OldMatter.ToString("D")),
                ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)),
                ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
            _world.EmlArchive();
            _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
            _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
            return;
        }

        // C filed to the old matter (its primary) and the project, confirmed; its documents hold that filing.
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
        _world.Document(Attachment,
            ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource,
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
        _world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
    }

    /// <summary>What each change leaves on every email document: C's filing as THE shared mapping gives it, and the change's mark.</summary>
    private void TheDocumentsFollow(Change change)
    {
        var targets = EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow);
        targets.Should().NotBeNull("C's filing is confirmed after the change");
        foreach (var document in EmailDocuments)
        {
            foreach (var (column, target) in targets!)
                Held(_world.Row(document), column).Should().Be(target?.Id, $"{column} of {document} holds C's filing");

            switch (change)
            {
                case Change.Organization:
                    Held(_world.Row(document), "sprk_relatedorganization").Should().Be(Organization);
                    Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
                    break;
                case Change.PrimarySwitch:
                    Held(_world.Row(document), "sprk_project").Should().Be(Project, "the direct column follows the new primary");
                    Held(_world.Row(document), "sprk_matter").Should().BeNull();
                    Held(_world.Row(document), "sprk_relatedmatter").Should().Be(OldMatter, "the old primary stays related");
                    break;
                default:
                    Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter, "a confirmed filing files the documents");
                    break;
            }
        }

        _world.MarkerWrites.Should().BeEmpty("a finished alignment marks nothing");
    }

    /// <summary>The change as a generic payload (what a playbook output mapping hands the update handler).</summary>
    private static Dictionary<string, object?> PayloadOf(Change change) => change switch
    {
        Change.Organization => new() { ["sprk_RegardingOrganization@odata.bind"] = $"/sprk_organizations({Organization:D})" },
        Change.PrimarySwitch => new()
        {
            ["sprk_regardingrecordid"] = Project.ToString("D"),
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
        },
        _ => new() { ["sprk_associationstatus"] = AssociationStatusCodes.Resolved },
    };

    /// <summary>The field-mapping service every path writes through: the write lands on the world's row (the pair's text id too).</summary>
    private IFieldMappingDataverseService FieldWrites()
    {
        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((table, id, payload, _, _) =>
            {
                _writes.Add((table, id, new Dictionary<string, object?>(payload)));
                _world.Directory.ApplyPatch(table, id, payload);
                var plain = payload
                    .Where(p => p.Key is "sprk_regardingrecordid" or "sprk_subject")
                    .ToDictionary(p => p.Key, p => p.Value);
                if (plain.Count > 0)
                    _world.Directory.Write(table, id, plain);
            })
            .Returns(Task.CompletedTask);
        return fields.Object;
    }

    /// <summary>Whether the mirror read C for a session (its read is the only one that asks for the retry marker).</summary>
    private void NoSessionReadTheCommunication() =>
        _world.AppOnly.Verify(
            e => e.RetrieveAsync(
                "sprk_communication", CommunicationId,
                It.Is<string[]>(columns => columns.Contains(EmailDocumentFilingMirror.PendingMarkerColumn)),
                It.IsAny<CancellationToken>()),
            Times.Never, "no session ran");

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Path 1: the playbook output mapping (DataverseUpdateHandler), as the person the run acts for
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private DataverseUpdateHandler Handler() => new(
        FieldWrites(), _world.AppOnly.Object, _world.Restamper, _world.Resolver, SecureRootFilingGateFixtures.NothingSecure(),
        NullLogger<DataverseUpdateHandler>.Instance, _world.Children, shares: _world.RightsOf(ReadAndAppendTo),
        readAsPerson: PersonsRead(), mirror: _world.NewMirror());

    [Theory]
    [InlineData(Change.Organization)]
    [InlineData(Change.Resolved)]
    public async Task TheUpdateHandler_APlainChangeOfAnEmailsFiling_MovesTheDocumentsThatFollowIt(Change change)
    {
        // Must fire: no ownership parent moves, so the write took the plain branch and ran no session before part 3e.
        Given(change);

        await Handler().UpdateAsync("sprk_communication", CommunicationId, PayloadOf(change), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication", "one write of C");
        TheDocumentsFollow(change);
        _world.RightsAsked.Should().NotBeEmpty("the person's Read and AppendTo were asked before the write (M5)");
    }

    [Fact]
    public async Task Control_TheUpdateHandler_SwitchingThePrimary_ReachesTheReFile_AndMovesTheDocuments()
    {
        // Control (passes before and after part 3e): the pair planner (task 045b) adds the lookup C already holds for the record
        // the pair names, so the switch is a re-bind through ReparentAsync, whose session part 3d runs; never also a plain one.
        Given(Change.PrimarySwitch);

        await Handler().UpdateAsync("sprk_communication", CommunicationId, PayloadOf(Change.PrimarySwitch), ConcurrencyMode.None,
            maxRetries: 1, CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication", "one write of C");
        TheDocumentsFollow(Change.PrimarySwitch);
    }

    [Fact]
    public async Task TheUpdateHandler_APlainChangeOfAnEmailsFiling_ByAPersonWithoutAppendTo_IsNotFound_AndWritesNothing()
    {
        // Must fire (M5): the person may not file under the organization, so nothing is written, C included.
        Given(Change.Organization);
        var handler = new DataverseUpdateHandler(
            FieldWrites(), _world.AppOnly.Object, _world.Restamper, _world.Resolver, SecureRootFilingGateFixtures.NothingSecure(),
            NullLogger<DataverseUpdateHandler>.Instance, _world.Children, shares: _world.RightsOf(ReadAndAppendTo, Organization),
            readAsPerson: PersonsRead(), mirror: _world.NewMirror());

        var act = () => handler.UpdateAsync("sprk_communication", CommunicationId, PayloadOf(Change.Organization), ConcurrencyMode.None,
            maxRetries: 1, CancellationToken.None, impersonateSystemUserId: Person);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateHandler_WithNoPerson_FollowsTheNoPersonRule_AndMovesTheDocumentsFiledExactlyToC()
    {
        // A system run (app identity): the mirror's no-person rule (NoPersonScope) vouches for the documents filed to exactly C's
        // records before the write, so they follow the organization; no right is asked of anyone.
        Given(Change.Organization);

        await Handler().UpdateAsync("sprk_communication", CommunicationId, PayloadOf(Change.Organization), ConcurrencyMode.None,
            maxRetries: 1, CancellationToken.None);

        TheDocumentsFollow(Change.Organization);
        _world.RightsAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateHandler_AWriteOfAnUnrelatedColumn_RunsNoSession()
    {
        Given(Change.Organization);

        await Handler().UpdateAsync("sprk_communication", CommunicationId, new() { ["sprk_subject"] = "Renamed" }, ConcurrencyMode.None,
            maxRetries: 1, CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle();
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateHandler_AnotherTable_IsUnchanged()
    {
        Given(Change.Organization);

        await Handler().UpdateAsync("sprk_event", Event,
            new() { ["sprk_associationstatus"] = AssociationStatusCodes.Resolved, ["sprk_regardingrecordid"] = Project.ToString("D") },
            ConcurrencyMode.None, maxRetries: 1, CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_event");
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Path 2: the Update Record node (UpdateRecordActionCore), as the person the run acts for
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private UpdateRecordActionCore UpdateRecordCore(Guid[]? denied = null) => new(
        FieldWrites(),
        new ServiceCollection()
            .AddSingleton(_world.Restamper)
            .AddSingleton<IRecordOwnershipResolver>(_world.Resolver)
            .AddSingleton(_world.AppOnly.Object)
            .AddSingleton(_world.RightsOf(ReadAndAppendTo, denied ?? []))
            .AddSingleton(PersonsRead())
            .AddScoped(_ => _world.NewMirror())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private static UpdateRecordActionInput InputOf(Change change, Guid? person = null) => change switch
    {
        Change.Organization => new("sprk_communication", CommunicationId, FieldMappings: null, LegacyFields: null,
            Lookups: [new RenderedLookup("sprk_RegardingOrganization", "sprk_organization", Organization.ToString("D"))],
            ImpersonateSystemUserId: person),
        Change.PrimarySwitch => new("sprk_communication", CommunicationId, FieldMappings: null,
            LegacyFields: new Dictionary<string, string?> { ["sprk_regardingrecordid"] = Project.ToString("D") },
            Lookups: [new RenderedLookup("sprk_RegardingRecordType", "sprk_recordtype_ref", ProjectType.ToString("D"))],
            ImpersonateSystemUserId: person),
        _ => new("sprk_communication", CommunicationId, FieldMappings: null,
            LegacyFields: new Dictionary<string, string?>
            {
                ["sprk_associationstatus"] = AssociationStatusCodes.Resolved.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            Lookups: null, ImpersonateSystemUserId: person),
    };

    [Theory]
    [InlineData(Change.Organization)]
    [InlineData(Change.Resolved)]
    public async Task TheUpdateRecordNode_APlainChangeOfAnEmailsFiling_MovesTheDocumentsThatFollowIt(Change change)
    {
        // Must fire: no ownership parent moves, so the PATCH took the plain branch and ran no session before part 3e.
        Given(change);

        await UpdateRecordCore().UpdateAsync(InputOf(change, Person), CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(change);
        _world.RightsAsked.Should().NotBeEmpty("the person's Read and AppendTo were asked before the write (M5)");
    }

    [Fact]
    public async Task Control_TheUpdateRecordNode_SwitchingThePrimary_ReachesTheReFile_AndMovesTheDocuments()
    {
        // Control (passes before and after part 3e): as the update handler's, the pair planner makes the switch a re-bind.
        Given(Change.PrimarySwitch);

        await UpdateRecordCore().UpdateAsync(InputOf(Change.PrimarySwitch, Person), CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(Change.PrimarySwitch);
    }

    [Fact]
    public async Task TheUpdateRecordNode_APlainChangeOfAnEmailsFiling_ByAPersonWithoutAppendTo_IsNotFound_AndWritesNothing()
    {
        Given(Change.Organization);

        var act = () => UpdateRecordCore(denied: [Organization]).UpdateAsync(InputOf(Change.Organization, Person), CancellationToken.None);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateRecordNode_WithNoPerson_FollowsTheNoPersonRule_AndMovesTheDocumentsFiledExactlyToC()
    {
        Given(Change.Organization);

        await UpdateRecordCore().UpdateAsync(InputOf(Change.Organization), CancellationToken.None);

        TheDocumentsFollow(Change.Organization);
        _world.RightsAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateRecordNode_AWriteOfAnUnrelatedColumn_RunsNoSession()
    {
        Given(Change.Organization);

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_communication", CommunicationId, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_subject"] = "Renamed" }, Lookups: null,
                ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle();
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheUpdateRecordNode_AnotherTable_IsUnchanged()
    {
        Given(Change.Organization);

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_event", Event, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?>
                {
                    ["sprk_associationstatus"] = AssociationStatusCodes.Resolved.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["sprk_regardingrecordid"] = Project.ToString("D"),
                },
                Lookups: null, ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_event");
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Path 3: the field-mapping push (FieldMappingEndpoints), as its caller
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>One push of <paramref name="rule"/> from <paramref name="sourceValue"/> onto <paramref name="table"/>'s row
    /// <paramref name="childId"/>, as the world's caller; the share service answers Read and AppendTo but none on
    /// <paramref name="denied"/>.</summary>
    private Task<(int Updated, int Failed, int Skipped, Sprk.Bff.Api.Api.FieldMappings.Dtos.PushFieldMappingsError[] Errors,
        Sprk.Bff.Api.Api.FieldMappings.Dtos.FieldMappingResultDto[] FieldResults)> PushAsync(
        FieldMappingRuleDto rule, object sourceValue, LookupBindPlan? plan = null, string table = "sprk_communication",
        Guid? childId = null, params Guid[] denied) =>
        PushRulesAsync([(rule, sourceValue, plan)], table, childId, denied);

    /// <summary>One push of several rules (each with its source value and, for a lookup, its bind plan) onto one row.</summary>
    private Task<(int Updated, int Failed, int Skipped, Sprk.Bff.Api.Api.FieldMappings.Dtos.PushFieldMappingsError[] Errors,
        Sprk.Bff.Api.Api.FieldMappings.Dtos.FieldMappingResultDto[] FieldResults)> PushRulesAsync(
        (FieldMappingRuleDto Rule, object SourceValue, LookupBindPlan? Plan)[] rules, string table = "sprk_communication",
        Guid? childId = null, params Guid[] denied)
    {
        var plans = new Dictionary<FieldMappingRuleDto, LookupBindPlan>(ReferenceEqualityComparer.Instance);
        foreach (var (rule, _, plan) in rules)
        {
            if (plan is not null)
                plans[rule] = plan;
        }

        var scopes = new ServiceCollection()
            .AddSingleton<IRecordOwnershipResolver>(_world.Resolver)
            .AddSingleton(_world.Children)
            .AddSingleton(_world.RightsOf(ReadAndAppendTo, denied))
            .AddScoped(_ => _world.NewMirror())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

        return FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            PermissivePushSourceGate.AllowingEveryChild(), FieldWrites(), _world.Restamper,
            rules.Select(r => r.Rule).ToArray(),
            rules.ToDictionary(r => r.Rule.SourceField, r => (object?)r.SourceValue),
            table, [childId ?? CommunicationId], Person, NullLogger.Instance, CancellationToken.None,
            scopes, rootFiling: null, lookupBinds: plans, appOnlyEntities: _world.AppOnly.Object, callerQuery: PersonsRead());
    }

    private static FieldMappingRuleDto Rule(string source, string target, string type) => new()
    {
        SourceField = source,
        TargetField = target,
        SourceFieldType = type,
        TargetFieldType = type,
        Priority = 1,
    };

    private Task<(int Updated, int Failed, int Skipped, Sprk.Bff.Api.Api.FieldMappings.Dtos.PushFieldMappingsError[] Errors,
        Sprk.Bff.Api.Api.FieldMappings.Dtos.FieldMappingResultDto[] FieldResults)> PushAsync(Change change, params Guid[] denied) =>
        change switch
        {
            Change.Organization => PushAsync(
                Rule("sprk_organizationsource", "sprk_regardingorganization", "Lookup"), Organization,
                new LookupBindPlan("sprk_RegardingOrganization@odata.bind", $"/sprk_organizations({Organization:D})", null),
                denied: denied),
            _ => PushAsync(Rule("sprk_statussource", "sprk_associationstatus", "OptionSet"), AssociationStatusCodes.Resolved,
                denied: denied),
        };

    // The regarding pair is never a push's target (a rule aimed at it is skipped: "set by the caller, never by a field-mapping
    // rule"), so a push switches no primary; its plain changes of C's filing are a non-parent lookup and the status.
    [Theory]
    [InlineData(Change.Organization)]
    [InlineData(Change.Resolved)]
    public async Task TheFieldMappingPush_APlainChangeOfAnEmailsFiling_MovesTheDocumentsThatFollowIt(Change change)
    {
        Given(change);

        var push = await PushAsync(change);

        push.Failed.Should().Be(0, string.Join("; ", push.Errors.Select(e => e.Error)));
        push.Updated.Should().Be(1);
        TheDocumentsFollow(change);
        _world.RightsAsked.Should().NotBeEmpty("the caller's Read and AppendTo were asked before the write (M5)");
    }

    [Fact]
    public async Task TheFieldMappingPush_APlainChangeOfAnEmailsFiling_ByACallerWithoutAppendTo_FailsThatChildAsNotFound_AndWritesNothing()
    {
        Given(Change.Organization);

        var push = await PushAsync(Change.Organization, Organization);

        push.Updated.Should().Be(0);
        push.Failed.Should().Be(1);
        push.Errors.Should().ContainSingle().Which.Error.Should().Contain(RecordOwnerRefusal.RecordMissing.ToString())
            .And.NotContain(Organization.ToString());
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFieldMappingPush_AWriteOfAnUnrelatedColumn_RunsNoSession()
    {
        Given(Change.Organization);

        var push = await PushAsync(Rule("sprk_subjectsource", "sprk_subject", "Text"), "Renamed");

        push.Updated.Should().Be(1, string.Join("; ", push.Errors.Select(e => e.Error)));
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFieldMappingPush_AnotherTable_IsUnchanged()
    {
        Given(Change.Organization);

        var push = await PushAsync(
            Rule("sprk_statussource", "sprk_associationstatus", "OptionSet"), AssociationStatusCodes.Resolved,
            table: "sprk_event", childId: Event);

        push.Updated.Should().Be(1, string.Join("; ", push.Errors.Select(e => e.Error)));
        _writes.Should().ContainSingle(w => w.Table == "sprk_event");
        NoSessionReadTheCommunication();
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Fix round 2, item G: a status CLEAR through these writers runs the session, with the filing PATCH's signal
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>C re-filed OldMatter → NewMatter and confirmed; the .eml could not follow and is pending in C's marker.</summary>
    private void AMarkedResolvedEmail()
    {
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            (Marker, (object)EmailDocumentFilingPendingMarker.Serialize(
                new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Eml]).Value!));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
    }

    /// <summary>The status is cleared and the marker is PARKED (fix round 3): kept as it is, never written, as on the filing PATCH.
    /// No document moves.</summary>
    private void TheStatusIsClearedAndTheMarkerParked(string marker)
    {
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Should().BeNull("the status was cleared");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker, "the marker is kept for a later confirm");
        _world.MarkerWrites.Should().BeEmpty("a parked marker is not written");
        _world.DocumentWrites.Should().BeEmpty("a status clear moves no document");
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    private string MarkerNow() => _world.CommunicationRow.GetAttributeValue<string>(Marker);

    [Fact]
    public async Task TheUpdateHandler_AStatusClearOfAMarkedResolvedEmail_IsWritten_AndTheMarkerIsParked()
    {
        // Item G, end to end: a playbook output mapping sets sprk_associationstatus to null. The handler carries the "cleared"
        // signal, so the session runs as on the filing PATCH (pinned at the signal below). Since fix round 3 that session parks
        // the marker rather than clearing it, so the outcome is: status written, marker kept, nothing moved.
        AMarkedResolvedEmail();
        var marker = MarkerNow();

        await Handler().UpdateAsync("sprk_communication", CommunicationId, new() { ["sprk_associationstatus"] = null },
            ConcurrencyMode.None, maxRetries: 1, CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication", "one write of C");
        TheStatusIsClearedAndTheMarkerParked(marker);
    }

    [Fact]
    public async Task TheUpdateRecordNode_AStatusClearOfAMarkedResolvedEmail_IsWritten_AndTheMarkerIsParked()
    {
        // Item G: the Update Record node carries the same signal; the session parks the marker (fix round 3).
        AMarkedResolvedEmail();
        var marker = MarkerNow();

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_communication", CommunicationId, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_associationstatus"] = null },
                Lookups: null, ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheStatusIsClearedAndTheMarkerParked(marker);
    }

    [Theory]
    [MemberData(nameof(StatusClears))]
    public void TheStatusClearSignal_IsReadFromEveryPayloadShapeTheWritersSend(object? cleared)
    {
        // Item G, at the signal: the field-mapping push and the update handler send a Dictionary<string, object?> (a CLR null),
        // the filing PATCH a JSON body (a JSON null). Each is THE one clear signal; a set status, no status and another table are not.
        RecordReparent.AssociationStatusClearedIn("sprk_communication",
                new Dictionary<string, object?> { ["sprk_associationstatus"] = cleared })
            .Should().BeTrue();
        RecordReparent.AssociationStatusClearedIn("sprk_communication",
                new Dictionary<string, object?> { [" sprk_associationstatus "] = cleared })
            .Should().BeTrue("a column name is trimmed, as the mapper trims it");
        RecordReparent.AssociationStatusClearedIn("sprk_event", new Dictionary<string, object?> { ["sprk_associationstatus"] = cleared })
            .Should().BeFalse("another table");
    }

    public static TheoryData<object?> StatusClears => new()
    {
        null,
        System.Text.Json.JsonDocument.Parse("null").RootElement.Clone(),
    };

    [Fact]
    public void TheStatusClearSignal_IsNotRaised_ByASetStatus_OrNoStatus()
    {
        RecordReparent.AssociationStatusClearedIn("sprk_communication",
                new Dictionary<string, object?> { ["sprk_associationstatus"] = AssociationStatusCodes.Suggested })
            .Should().BeFalse();
        RecordReparent.AssociationStatusClearedIn("sprk_communication",
                new Dictionary<string, object?> { ["sprk_associationstatus"] = System.Text.Json.JsonDocument.Parse("100000003").RootElement.Clone() })
            .Should().BeFalse();
        RecordReparent.AssociationStatusClearedIn("sprk_communication", new Dictionary<string, object?> { ["sprk_subject"] = null })
            .Should().BeFalse();
    }

    [Fact]
    public async Task TheFieldMappingPush_ASourceWithNoValue_IsSkipped_SoAPushNeverClearsTheStatus()
    {
        // Item G, the push: it carries the same signal (TheStatusClearSignal_*), but a rule whose source value is null is skipped
        // (ApplyMappingRule, "Source value is null"), so no push writes a status clear today: nothing is written, the marker stays
        // for the retry job, as before.
        AMarkedResolvedEmail();

        var push = await PushAsync(Rule("sprk_statussource", "sprk_associationstatus", "OptionSet"), null!);

        push.Updated.Should().Be(0);
        _writes.Should().BeEmpty();
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value
            .Should().Be(AssociationStatusCodes.Resolved);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Task 158 review: a REPARENT request carries the status the write SETS (the mirror's confirm gate reads it)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    //
    // A confirm (status Resolved) that also sends a null (every null is a candidate clear) or re-sends the parent lookup C already
    // holds takes the writers' REPARENT branch yet moves no parent. The resolver runs the email-document mirror for it only when the
    // request says AssociationStatusSet == Resolved, so before the fix C was saved Resolved with its email documents unfiled and no
    // retry marker. Each test is the end to end outcome over the REAL writer, resolver and mirror; the must-not-fire controls start
    // from the SAME state and send the same shape with no status, so only the status differs.

    private static Dictionary<string, object?> HeldMatterBind() => new()
    {
        ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OldMatter:D})",
    };

    private static RenderedLookup HeldMatterLookup() => new("sprk_RegardingMatter", "sprk_matter", OldMatter.ToString("D"));

    private void TheDocumentsAreLeftAlone()
    {
        _world.DocumentWrites.Should().BeEmpty("no status was set, so no session ran and no document moved");
        _world.MarkerWrites.Should().BeEmpty();
        _world.RightsAsked.Should().BeEmpty("no session ran");
    }

    [Fact]
    public async Task TheUpdateHandler_AConfirmThatAlsoSendsANull_RunsTheMirror_AndMovesTheDocuments()
    {
        Given(Change.Resolved);
        var payload = PayloadOf(Change.Resolved);
        payload["sprk_subject"] = null;

        await Handler().UpdateAsync("sprk_communication", CommunicationId, payload, ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(Change.Resolved);
    }

    [Fact]
    public async Task TheUpdateHandler_AConfirmThatReSendsTheParentCHolds_RunsTheMirror_AndMovesTheDocuments()
    {
        Given(Change.Resolved);
        var payload = PayloadOf(Change.Resolved);
        foreach (var (key, value) in HeldMatterBind())
            payload[key] = value;

        await Handler().UpdateAsync("sprk_communication", CommunicationId, payload, ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(Change.Resolved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheUpdateHandler_AReparentThatSetsNoStatus_RunsNoMirror(bool reSendsTheHeldParent)
    {
        // Must-not-fire: the same two shapes without the status carry no AssociationStatusSet, so C's documents are left alone.
        Given(Change.Resolved);
        var payload = reSendsTheHeldParent ? HeldMatterBind() : new Dictionary<string, object?> { ["sprk_subject"] = null };

        await Handler().UpdateAsync("sprk_communication", CommunicationId, payload, ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsAreLeftAlone();
    }

    private static Dictionary<string, string?> ResolvedStatus() => new()
    {
        ["sprk_associationstatus"] = AssociationStatusCodes.Resolved.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    [Fact]
    public async Task TheUpdateRecordNode_AConfirmThatAlsoSendsANull_RunsTheMirror_AndMovesTheDocuments()
    {
        Given(Change.Resolved);
        var fields = ResolvedStatus();
        fields["sprk_subject"] = null;

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_communication", CommunicationId, FieldMappings: null, LegacyFields: fields,
                Lookups: null, ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(Change.Resolved);
    }

    [Fact]
    public async Task TheUpdateRecordNode_AConfirmThatReSendsTheParentCHolds_RunsTheMirror_AndMovesTheDocuments()
    {
        Given(Change.Resolved);

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_communication", CommunicationId, FieldMappings: null, LegacyFields: ResolvedStatus(),
                Lookups: [HeldMatterLookup()], ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsFollow(Change.Resolved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheUpdateRecordNode_AReparentThatSetsNoStatus_RunsNoMirror(bool reSendsTheHeldParent)
    {
        Given(Change.Resolved);

        await UpdateRecordCore().UpdateAsync(
            new UpdateRecordActionInput("sprk_communication", CommunicationId, FieldMappings: null,
                LegacyFields: reSendsTheHeldParent ? null : new Dictionary<string, string?> { ["sprk_subject"] = null },
                Lookups: reSendsTheHeldParent ? [HeldMatterLookup()] : null,
                ImpersonateSystemUserId: Person),
            CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_communication");
        TheDocumentsAreLeftAlone();
    }

    private static LookupBindPlan HeldMatterPlan() =>
        new("sprk_RegardingMatter@odata.bind", $"/sprk_matters({OldMatter:D})", null);

    [Fact]
    public async Task TheFieldMappingPush_AConfirmThatReSendsTheParentCHolds_RunsTheMirror_AndMovesTheDocuments()
    {
        // A push never sends a null (a rule whose source value is null is skipped, as the test above pins), so the re-sent held
        // parent is the push's way onto the reparent branch with a confirm.
        Given(Change.Resolved);

        var push = await PushRulesAsync(
        [
            (Rule("sprk_statussource", "sprk_associationstatus", "OptionSet"), AssociationStatusCodes.Resolved, null),
            (Rule("sprk_mattersource", "sprk_regardingmatter", "Lookup"), OldMatter, HeldMatterPlan()),
        ]);

        push.Failed.Should().Be(0, string.Join("; ", push.Errors.Select(e => e.Error)));
        push.Updated.Should().Be(1);
        TheDocumentsFollow(Change.Resolved);
    }

    [Fact]
    public async Task TheFieldMappingPush_AReparentThatSetsNoStatus_RunsNoMirror()
    {
        Given(Change.Resolved);

        var push = await PushAsync(Rule("sprk_mattersource", "sprk_regardingmatter", "Lookup"), OldMatter, HeldMatterPlan());

        push.Failed.Should().Be(0, string.Join("; ", push.Errors.Select(e => e.Error)));
        push.Updated.Should().Be(1);
        TheDocumentsAreLeftAlone();
    }
}
