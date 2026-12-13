using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Notifications;

/// <summary>
/// spaarke-rules-engine-r1 task 407a (main-session ruling A, 2026-12-13): the rules engine's Notify outcome writes its outbox row under a
/// DETERMINISTIC id (<see cref="NotifyHandler.OutboxRowIdFor"/>) and reads a second create with that id as "already delivered". So a row
/// planted under that id before the engine writes would silence the notice. <c>sprk_notificationoutbox</c> is writer-only (#4168,
/// <see cref="RecordTableRule.CreatedOnlyByItsWriter"/>; its generic create, update and delete refusals are pinned by
/// <c>RecordCreationServicePipelineSeamTests.WriterOnlyTables</c> and <c>WriterOnlyTablesUpdateRefusalTests</c>). These tests add only what
/// the deterministic id makes newly load-bearing: the generic update paths PATCH without If-Match, which Dataverse runs as an UPSERT (it
/// creates the row when the id does not exist), so each is driven at the id of a notice NOT YET WRITTEN and must refuse before any read or
/// write. No playbook node creates a row of a chosen table ("Create Record node" exists in no executor type); the Update Record node, the
/// only node that takes a table, is the node must-fire here.
/// <para><b>Rule for the future (uac-r2, 2026-12-13): any FUTURE executor node that creates a row of a chosen table must get its own
/// <c>sprk_notificationoutbox</c> must-fire in this file.</b> <see cref="EveryExecutorType_IsAccountedFor"/> enforces the trigger: a new
/// <see cref="ExecutorType"/> fails it until its author has said, there, whether the node can write a row of a chosen table.</para>
/// </summary>
public sealed class RulesNoticeOutboxWriterOnlyTests
{
    private const string Outbox = "sprk_notificationoutbox";
    private static readonly Guid Recipient = Guid.Parse("40700000-0000-4000-8000-0000000004e1");
    private static readonly Guid Person = Guid.Parse("40700000-0000-4000-8000-0000000004ca");

    /// <summary>The id the engine would write the next notice under: no row exists with it yet.</summary>
    private static readonly Guid PlantedId = NotifyHandler.OutboxRowIdFor(
        "sha256:" + new string('4', 64), Recipient);

    // Strict: any read or write the refusal should have prevented fails the test with the call named.
    private readonly Mock<IFieldMappingDataverseService> _writes = new(MockBehavior.Strict);

    [Fact(DisplayName = "407a (ruling A, must fire): an Update Record node upserting the outbox at a notice's deterministic id is refused, nothing read or written")]
    public async Task Node_UpsertAtTheDeterministicId_IsRefused()
    {
        var result = await new UpdateRecordNodeExecutor(
                new TemplateEngine(NullLogger<TemplateEngine>.Instance), _writes.Object,
                new Mock<IServiceScopeFactory>(MockBehavior.Strict).Object, NullLogger<UpdateRecordNodeExecutor>.Instance)
            .ExecuteAsync(NodeContext(PlantedId), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(NodeErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Be(RecordTableRules.ChangedOnlyByItsWriterMessage(Outbox));
        _writes.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "407a (ruling A, must fire): the Update Record core upserting the outbox at a notice's deterministic id is refused for every source and identity")]
    [InlineData("configuration-app-only")]
    [InlineData("configuration-as-person")]
    [InlineData("confirmed-proposal-as-person")]
    public async Task Core_UpsertAtTheDeterministicId_IsRefused(string source)
    {
        var core = new UpdateRecordActionCore(
            _writes.Object,
            new ServiceCollection().AddSingleton(EntitySetNameFixtures.Service()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger.Instance);
        var input = new UpdateRecordActionInput(
            Outbox, PlantedId, FieldMappings: null,
            LegacyFields: new Dictionary<string, string?> { ["sprk_dismissed"] = "true" }, Lookups: null,
            ImpersonateSystemUserId: source == "configuration-app-only" ? null : Person,
            PayloadSource: source == "confirmed-proposal-as-person" ? UpdateRecordPayloadSource.ConfirmedProposal : UpdateRecordPayloadSource.Configuration);

        var refused = (await core.Invoking(c => c.UpdateAsync(input, CancellationToken.None)).Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        (refused.RefusalCode, refused.EntityLogicalName).Should().Be((RecordTableRules.ChangedOnlyByItsWriterReasonCode, Outbox));
        _writes.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "407a (ruling A, must fire): a playbook's output mapping upserting the outbox at a notice's deterministic id is refused, app-only and as the run's user")]
    [InlineData(ConcurrencyMode.None, false)]
    [InlineData(ConcurrencyMode.None, true)]
    [InlineData(ConcurrencyMode.Optimistic, false)]
    [InlineData(ConcurrencyMode.Optimistic, true)]
    public async Task OutputMapping_UpsertAtTheDeterministicId_IsRefused(ConcurrencyMode mode, bool asPerson)
    {
        var world = new StampWorld(); // the planted id is not in it: an upsert would create it
        var handler = new DataverseUpdateHandler(
            _writes.Object, world.Service, world.Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());

        var refused = (await handler.Invoking(h => h.UpdateAsync(
                Outbox, PlantedId, new Dictionary<string, object?> { ["sprk_kind"] = "rules-notice" }, mode, maxRetries: 1, CancellationToken.None,
                impersonateSystemUserId: asPerson ? Person : null))
            .Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        (refused.RefusalCode, refused.EntityLogicalName).Should().Be((RecordTableRules.ChangedOnlyByItsWriterReasonCode, Outbox));
        _writes.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "407a (ruling A, must fire): the field-mapping push upserting the outbox at a notice's deterministic id writes nothing")]
    public async Task Push_UpsertAtTheDeterministicId_WritesNothing()
    {
        var world = new StampWorld();

        var (updated, failed, skipped, errors, _) = await Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, world.Restamper,
            [new Sprk.Bff.Api.Models.FieldMapping.FieldMappingRuleDto
            {
                SourceField = "sprk_name", TargetField = "sprk_kind", SourceFieldType = "String", TargetFieldType = "String", Priority = 1,
            }],
            new Dictionary<string, object?> { ["sprk_name"] = "rules-notice" },
            Outbox, [PlantedId], Person, NullLogger.Instance, CancellationToken.None);

        (updated, failed, skipped).Should().Be((0, 1, 0));
        errors.Should().ContainSingle().Which.RecordId.Should().Be(PlantedId);
        _writes.Invocations.Should().BeEmpty();
    }

    /// <summary>
    /// Every executor node type that exists today, and what it can do to a table of the caller's choosing. Only <c>UpdateRecord</c> writes one
    /// (an upsert; must-fire above). <c>QueryDataverse</c> takes a table but only reads. <c>CreateTask</c> and <c>CreateNotification</c> create
    /// a row of a FIXED table (<c>sprk_event</c>, <c>appnotification</c>) and <c>ObservationEmit</c> writes observations (its own fixed tables), never the
    /// outbox. Every other type writes no Dataverse row, or none of a chosen table.
    /// </summary>
    private static readonly string[] AccountedExecutorTypes =
    [
        "AiAnalysis", "AiCompletion", "AiEmbedding", "RuleEngine", "Calculation", "DataTransform", "CreateTask", "SendEmail", "UpdateRecord",
        "CallWebhook", "SendTeamsMessage", "Condition", "Parallel", "Wait", "Start", "DeliverOutput", "DeliverToIndex", "DeliverComposite",
        "CreateNotification", "QueryDataverse", "LookupUserMembership", "AgentService", "GroundingVerify", "LiveFact", "IndexRetrieve",
        "EvidenceSufficiency", "DeclineToFind", "ReturnInsightArtifact", "Sanitization", "ObservationEmit", "EntityNameValidator", "LoadKnowledge",
        "ReturnResponse",
    ];

    [Fact(DisplayName = "407a (uac-r2 2026-12-13, guard): every executor node type is accounted for; a new one must be classified here, and if it can create a row of a chosen table it needs its own sprk_notificationoutbox must-fire")]
    public void EveryExecutorType_IsAccountedFor()
    {
        Enum.GetNames<ExecutorType>().Should().BeEquivalentTo(
            AccountedExecutorTypes,
            "any FUTURE executor node that creates a row of a chosen table must get its own sprk_notificationoutbox must-fire in this file "
            + "(a notice's outbox row is written under a deterministic id the engine reads as already delivered, so a row planted by a node would "
            + "silence a notice); add the new type to AccountedExecutorTypes only together with that must-fire, or with a note that it writes no "
            + "row of a chosen table");
    }

    [Fact(DisplayName = "407a (ruling A): the outbox stays writer-only for create, update and delete; no writer kind exempts it")]
    public void TheOutbox_StaysWriterOnly()
    {
        var rule = RecordTableRules.Find(Outbox)!;
        rule.CreatedOnlyByItsWriter.Should().BeTrue();
        RecordTableRules.RefuseWriterOnlyTableUpdate(Outbox).Should().NotBeNull();
    }

    private static NodeExecutionContext NodeContext(Guid recordId)
    {
        var actionId = Guid.NewGuid();
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Update Record Node",
                ExecutionOrder = 1,
                OutputVariable = "updateResult",
                ConfigJson = $$"""{ "entityLogicalName": "{{Outbox}}", "recordId": "{{recordId}}", "fields": { "sprk_kind": "rules-notice" } }""",
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Update Record" },
            ExecutorType = ExecutorType.UpdateRecord,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "test-tenant",
            StartedBy = PlaybookRunStartedBy.System,
        };
    }
}
