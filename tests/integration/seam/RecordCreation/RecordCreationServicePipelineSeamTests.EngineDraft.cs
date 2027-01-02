using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 407b (uac-r2 option A, field-mapping-r1's review, 2026-12-13): the engine's email draft through the one
/// server create. A <see cref="CreateOnlyRecordId"/> create runs the whole pipeline unchanged and is then written ONLY create-only
/// (<see cref="IFieldMappingDataverseService.CreateRecordFieldsOnlyAsync"/>, <c>If-None-Match: *</c>); a held id is the typed refusal
/// <see cref="RecordCreationService.RecordIdTakenCode"/>, never an update, never retried, and the service does not read that row. The
/// handler-level tests run <see cref="EmailDraftHandler"/> over the real service: only the handler reads the row at the id.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid DraftRecipient = Guid.Parse("a0130000-0000-4000-8000-0000000407e1");
    private static readonly Guid DraftContact = Guid.Parse("a0130000-0000-4000-8000-0000000407c1");
    private static readonly Guid BffApplicationUser = Guid.Parse("a0130000-0000-4000-8000-0000000407b1");
    private static readonly Guid DraftPlanter = Guid.Parse("a0130000-0000-4000-8000-0000000407b9");
    private static readonly Guid DraftAction = Guid.Parse("a0130000-0000-4000-8000-0000000407a1");

    /// <summary>The rows at a create-only id, as Dataverse holds them (a planted row, or a draft this application made).</summary>
    private readonly Dictionary<Guid, Entity> _draftRows = [];

    /// <summary>Every create-only write attempt (the If-None-Match: * PATCH).</summary>
    private readonly List<(string Table, Guid Id)> _createOnlyAttempts = [];

    /// <summary>When set, the create-only write fails as Dataverse does on a 412 whose code is NOT the probed id-taken code.</summary>
    private bool _createOnlyAnswersAnother412;

    private void TheCreateOnlyWriteIsArmed()
    {
        _appOnly
            .Setup(a => a.CreateRecordFieldsOnlyAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object?> fields, CancellationToken _) =>
            {
                _journal.Add("create-only");
                _createOnlyAttempts.Add((table, id));
                if (_createOnlyAnswersAnother412)
                    throw new HttpRequestException("412", null, System.Net.HttpStatusCode.PreconditionFailed);
                if (_draftRows.ContainsKey(id))
                    throw new RecordIdTakenException(table, id); // 412: the row is not touched
                _creates.Add((table, id, fields));
                Materialize(table, id, fields);
                _draftRows[id] = new Entity(table, id)
                {
                    ["createdby"] = new EntityReference("systemuser", BffApplicationUser),
                    ["sprk_sentby"] = new EntityReference("systemuser", DraftRecipient),
                };
                return Task.CompletedTask;
            });
    }

    private Entity PlantADraftRow(Guid id, Guid createdBy, Guid sentBy)
    {
        var row = new Entity("sprk_communication", id)
        {
            ["createdby"] = new EntityReference("systemuser", createdBy),
            ["sprk_sentby"] = new EntityReference("systemuser", sentBy),
            ["ownerid"] = new EntityReference("systemuser", createdBy),
            ["sprk_subject"] = "planted",
            ["statuscode"] = new OptionSetValue(659490002),
        };
        _draftRows[id] = row;
        return row;
    }

    private static EmailDraftIntent DraftIntent(bool external = false)
    {
        var rule = new PlanRuleReference { RuleKey = "US-PAT-OA-DRAFT", Version = 1, ContentHash = "sha256:" + new string('d', 64) };
        return new EmailDraftIntent
        {
            IntentId = IntentId.Compute(DraftAction.ToString("D"), rule, IntentKind.EmailDraft, "OA_REPORT_LETTER"),
            MemberKey = "OA_REPORT_LETTER",
            Gate = ContentGate.Draft,
            Trace = new DerivationTrace { Rule = rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
            Template = "OA_REPORT_LETTER",
            RecipientRole = "assignedAttorney1",
            External = external,
        };
    }

    private static RecordCreationRequest DraftRequest(Guid matter, CreateOnlyRecordId id) =>
        EmailDraftHandler.RequestFor(id, DraftIntent(), DraftRecipient, ("sprk_matter", matter), FixedCorrelation);

    // ── The service: create-only, after the whole pipeline ────────────────────────────────────────────────────

    [Fact]
    public async Task EngineDraft_IsWrittenCreateOnly_OwnedByTheMattersTeam_AndNeverByUpdate()
    {
        TheCreateOnlyWriteIsArmed();
        var id = CreateOnlyRecordId.ForEngineDraft("intent-1", DraftRecipient);

        var outcome = await Service().CreateAsync(DraftRequest(OrdinaryMatter, id), RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        outcome.CreatedId.Should().Be(id.Value);
        _createOnlyAttempts.Should().Equal(("sprk_communication", id.Value));
        _createAttempts.Should().BeEmpty("a create-only id is never written by the upsert PATCH");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Owner(fields).Should().Be(Directory.ChildTeam, "the resolver's team owner (D2), never a user");
        IntOf(fields, "statuscode").Should().Be(1);
        Bind(fields, "sprk_SentBy@odata.bind").Should().Be($"/systemusers({DraftRecipient:D})");
        _stamps.Lookup("sprk_communication", id.Value, "sprk_regardingmatter").Should().Be(OrdinaryMatter, "the core-ancestor stamp still runs");
    }

    [Fact]
    public async Task EngineDraft_UnderASecureMatter_IsOwnedByTheSecureTeam()
    {
        TheCreateOnlyWriteIsArmed();

        var outcome = await Service().CreateAsync(
            DraftRequest(SecureMatter, CreateOnlyRecordId.ForEngineDraft("intent-2", DraftRecipient)), RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Owner(_creates.Should().ContainSingle().Subject.Fields).Should().Be(Directory.SecureNamedTeam);
    }

    [Fact]
    public async Task EngineDraft_RunsTheSamePipeline_AsAnUpsertCreate_BeforeItsWrite()
    {
        // field-mapping-r1 condition 1: decide, mapping, owner and stamp run unchanged; only the write differs.
        TheCreateOnlyWriteIsArmed();
        var createOnly = await Service().CreateAsync(
            DraftRequest(OrdinaryMatter, CreateOnlyRecordId.ForEngineDraft("intent-3", DraftRecipient)), RecordCreationPrincipal.ForSystem(), CancellationToken.None);
        var createOnlyJournal = Journal();
        _journal.Clear();

        var plain = DraftRequest(OrdinaryMatter, CreateOnlyRecordId.ForEngineDraft("intent-4", DraftRecipient)) with { CreateOnlyId = null };
        var upsert = await Service().CreateAsync(plain, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        createOnly.Succeeded.Should().BeTrue(createOnly.Refusal?.Detail);
        upsert.Succeeded.Should().BeTrue(upsert.Refusal?.Detail);
        Steps(createOnly).Should().Equal(Steps(upsert));
        createOnlyJournal.Select(e => e == "create-only" ? "create" : e).Should().Equal(Journal());
        Owner(_creates[0].Fields).Should().Be(Owner(_creates[1].Fields));
        _creates[0].Fields.Keys.Should().BeEquivalentTo(_creates[1].Fields.Keys);
    }

    [Fact]
    public async Task EngineDraft_WhoseIdIsHeld_IsTheTypedIdTakenRefusal_NeverAnUpdate_AndTheRowIsUntouched()
    {
        // uac-r2 option A condition 2 (must fire): a 412 never leads to an update call; the service never reads or judges the row.
        TheCreateOnlyWriteIsArmed();
        var id = CreateOnlyRecordId.ForEngineDraft("intent-5", DraftRecipient);
        var planted = PlantADraftRow(id.Value, DraftPlanter, DraftRecipient);
        var before = planted.Attributes.Select(a => (a.Key, Describe(a.Value))).ToList();

        var outcome = await Service().CreateAsync(DraftRequest(OrdinaryMatter, id), RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Code.Should().Be(RecordCreationService.RecordIdTakenCode);
        outcome.Refusal.Kind.Should().Be(RecordCreationRefusalKind.Conflict);
        outcome.CreatedId.Should().BeNull();
        _createOnlyAttempts.Should().ContainSingle("never retried");
        _createAttempts.Should().BeEmpty("no update-by-id after the 412");
        _appOnly.Verify(a => a.UpdateRecordFieldsAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), It.IsAny<Guid?>()), Times.Never());
        _readBack.Invocations.Should().NotContain(i => i.Arguments.OfType<string>().Contains("sprk_communication"), "the service does not read the row");
        planted.Attributes.Select(a => (a.Key, Describe(a.Value))).Should().Equal(before);
        Steps(outcome).Last().Should().Be((RecordCreationStep.Create, RecordCreationStepState.Refused));
    }

    [Fact]
    public async Task EngineDraft_On412WithAnotherCode_IsACreateFault_NeverIdTaken_NeverAnUpdate()
    {
        // uac-r2 F1-a (must not fire): a 412 whose code is not the probed 0x80040237 leaves DataverseWebApiService as a plain HTTP
        // failure. The one server create treats it as a create fault (fail closed): it propagates, once, with no update and no refusal.
        TheCreateOnlyWriteIsArmed();
        _createOnlyAnswersAnother412 = true;
        var id = CreateOnlyRecordId.ForEngineDraft("intent-412", DraftRecipient);

        var act = () => Service().CreateAsync(DraftRequest(OrdinaryMatter, id), RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(System.Net.HttpStatusCode.PreconditionFailed);
        _createOnlyAttempts.Should().ContainSingle("never retried");
        _createAttempts.Should().BeEmpty("never an update-by-id");
        _appOnly.Verify(a => a.UpdateRecordFieldsAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), It.IsAny<Guid?>()), Times.Never());
    }

    [Fact]
    public async Task EngineDraft_BothIds_IsRefusedAsAnArgumentError_AndWritesNothing()
    {
        TheCreateOnlyWriteIsArmed();
        var both = DraftRequest(OrdinaryMatter, CreateOnlyRecordId.ForEngineDraft("intent-6", DraftRecipient)) with { PreChosenId = FreshRecordId.Create() };

        await FluentActions.Awaiting(() => Service().CreateAsync(both, RecordCreationPrincipal.ForSystem(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        _createOnlyAttempts.Should().BeEmpty();
        _createAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task AFreshRecordIdCreate_IsUnchanged_AnUpsertByIdThatNeverCallsTheCreateOnlyWrite()
    {
        // Must not fire (DI-183 unchanged): a pre-chosen fresh id is still written by UpdateRecordFieldsAsync, never create-only.
        TheCreateOnlyWriteIsArmed();
        var fresh = FreshRecordId.Create();
        var request = DraftRequest(OrdinaryMatter, CreateOnlyRecordId.ForEngineDraft("intent-7", DraftRecipient)) with { CreateOnlyId = null, PreChosenId = fresh };

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _createAttempts.Should().Equal(("sprk_communication", fresh.Value));
        _createOnlyAttempts.Should().BeEmpty();
    }

    // ── The handler over the real service: only the handler reads the row at the id ────────────────────────────

    private EmailDraftHandler DraftHandler(List<string> reads)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                reads.Add(table);
                var row = new Entity(table, id);
                if (table == "sprk_event")
                    row["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter);
                if (table == "sprk_matter" && columns.Contains("sprk_assignedattorney1"))
                    row["sprk_assignedattorney1"] = new EntityReference("contact", DraftContact);
                return row;
            });
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                reads.Add("lookup:" + q.EntityName);
                var id = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_communicationid").Values.Single();
                return new EntityCollection(_draftRows.TryGetValue(id, out var row)
                    ? [new Entity(row.LogicalName, row.Id) { ["createdby"] = row["createdby"], ["sprk_sentby"] = row["sprk_sentby"] }]
                    : []);
            });
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(BffApplicationUser);

        var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
        links.UsersByLink[DraftContact] = [new AssignedLinkCandidate(DraftRecipient, DraftContact, null, false, 0, null, false)];
        var contacts = new Mock<IContactIdentityStore>();
        contacts.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => ContactLookup.Of(new ContactBindingRow(id, 0, null, null)));
        var identities = new Mock<ISystemUserIdentityResolver>();
        identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => new AllowingAccess()).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

        return new EmailDraftHandler(dataverse.Object, AssignedAccessTestDoubles.Representation(links, contacts.Object), identities.Object, scopes,
            Service(), NullLogger<EmailDraftHandler>.Instance);
    }

    private static OutcomeContext DraftContext(EmailDraftIntent intent)
    {
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = DraftAction.ToString("D"), ActionTypeCode = "US.PAT.OA.FINAL.MAILED" },
            AsOf = new LocalDate(2026, 12, 1),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = [],
            Intents = [intent],
            Diagnostics = [],
        };
        var request = new PlanExecutionRequest(EngineRunId, DraftAction, Guid.NewGuid(), null, "2027.Q1-full-draft", "settings-1", FixedCorrelation, plan, false);
        return new OutcomeContext(request, intent, ContentGate.Draft, EngineRoute);
    }

    [Fact]
    public async Task EmailDraftHandler_OverTheRealService_DraftsOnce_AndARetryFindsItsOwnRow()
    {
        TheCreateOnlyWriteIsArmed();
        var reads = new List<string>();
        var handler = DraftHandler(reads);
        var context = DraftContext(DraftIntent());

        (await handler.ApplyAsync(context, OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        (await handler.ApplyAsync(context, OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        _createOnlyAttempts.Should().ContainSingle("the retry is a no-op: the app's own row for this recipient");
        _creates.Should().ContainSingle().Which.Fields.Keys.Should().Contain(
            ["sprk_subject", "sprk_body", "statuscode"], "the draft writes its own message columns");
        _draftRows.Should().ContainSingle();
        _createAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task EmailDraftHandler_OverTheRealService_ARowPlantedBeforeTheWrite_IsIdTaken_AndUntouched()
    {
        // Must fire: the lookup sees nothing; a row is planted before the write; the create-only write refuses; the handler's re-read
        // finds a row this application did not create: rules.email.id_taken, and the planted row's fields and owner are unchanged.
        var intent = DraftIntent();
        var id = CreateOnlyRecordId.ForEngineDraft(intent.IntentId, DraftRecipient).Value;
        Entity? planted = null;
        List<(string, string)>? before = null;
        _appOnly
            .Setup(a => a.CreateRecordFieldsOnlyAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid rowId, Dictionary<string, object?> _, CancellationToken _) =>
            {
                _createOnlyAttempts.Add((table, rowId));
                planted = PlantADraftRow(rowId, DraftPlanter, DraftRecipient);
                before = planted.Attributes.Select(a => (a.Key, Describe(a.Value))).ToList();
                throw new RecordIdTakenException(table, rowId);
            });
        var reads = new List<string>();

        var result = await DraftHandler(reads).ApplyAsync(DraftContext(intent), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
        _createOnlyAttempts.Should().Equal(("sprk_communication", id));
        _createAttempts.Should().BeEmpty("no update-by-id");
        planted!.Attributes.Select(a => (a.Key, Describe(a.Value))).Should().Equal(before!);
        reads.Count(r => r == "lookup:sprk_communication").Should().Be(2, "the handler's lookup, then its re-read after the refusal");
    }

    [Fact]
    public async Task EmailDraftHandler_OverTheRealService_TheAppsRowForAnotherRecipient_IsIdTaken()
    {
        // field-mapping-r1 (3): createdby = the app alone is not enough.
        TheCreateOnlyWriteIsArmed();
        var intent = DraftIntent();
        PlantADraftRow(CreateOnlyRecordId.ForEngineDraft(intent.IntentId, DraftRecipient).Value, BffApplicationUser, DraftPlanter);

        var result = await DraftHandler([]).ApplyAsync(DraftContext(intent), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
        _createOnlyAttempts.Should().BeEmpty();
    }

    private sealed class AllowingAccess() : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
    {
        public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
            Task.FromResult(NotificationRecipientDecision.Allowed);
    }
}
