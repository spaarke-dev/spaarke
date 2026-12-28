using System.Data;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 048: <see cref="OnboardingBatchCreateService"/> over the REAL batch store, with Dataverse and the
/// ownership resolver as the doubles (the resolver's own batch-row rule is proved in <c>ImportBatchDecisionOwnerTests</c>), and the
/// strict request parsing of <see cref="OnboardingBatchRequests"/>. Every refusal is proved to write nothing.
/// </summary>
public sealed class OnboardingBatchCreateServiceTests
{
    private static readonly Guid Team = Guid.Parse("00480000-0000-4000-8000-0000000000e1");
    private static readonly Guid Caller = Guid.Parse("00480000-0000-4000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private const string Request = """{"preset":"delta"}""";
    private const string OtherRequest = """{"preset":"initial-import","recordCutoff":"2026-12-01"}""";
    private const string RowVersion = "7001";

    private static readonly OnboardingBatchCreateInput Input = new(
        "Acme main load 1", "acme", "legacy-pm", ImportBatchKind.Main, new DateOnly(2027, 1, 15), Request);

    private sealed class Rig
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);
        public Mock<IRecordOwnershipResolver> Ownership { get; } = new(MockBehavior.Strict);
        public List<Entity> Creates { get; } = [];
        public List<RecordOwnershipContext> Questions { get; } = [];
        public List<(Guid Id, string Version, Dictionary<string, object> Fields)> Updates { get; } = [];
        public Exception? CreateFault { get; set; }
        public Exception? UpdateFault { get; set; }
        public Entity? Stored { get; set; }

        /// <summary>A row another request created between this create's read and its write (the race).</summary>
        public Entity? StoredByARace { get; set; }

        public int CreateCalls { get; private set; }
        public RecordOwnerResolution Owner { get; set; } = RecordOwnerResolution.Owned(Team);
        public OnboardingBatchCreateService Service { get; }

        public Rig()
        {
            Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((RecordOwnershipContext context, CancellationToken _) =>
                {
                    Questions.Add(context);
                    return Owner;
                });
            Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity entity, CancellationToken _) =>
                {
                    CreateCalls++;
                    if (StoredByARace is { } raced)
                    {
                        Stored = raced;
                        return Task.FromException<Guid>(DuplicateKey);
                    }

                    if (CreateFault is { } fault) return Task.FromException<Guid>(fault);
                    Creates.Add(entity);
                    return Task.FromResult(entity.Id);
                });
            Entities.Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string[] _, CancellationToken _) => Stored is { } row && row.Id == id
                    ? Task.FromResult(row)
                    : Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 })));
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    ImportBatchStore.EntityName, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    if (UpdateFault is { } fault) return Task.FromException(fault);
                    Updates.Add((id, version, fields));
                    return Task.CompletedTask;
                });
            var store = new ImportBatchStore(Entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStore>.Instance);
            Service = new OnboardingBatchCreateService(Entities.Object, Ownership.Object, store, new ConfigurationBuilder().Build(),
                DirectMessageOwnerTeamDouble.Unconfigured(), NullLogger<OnboardingBatchCreateService>.Instance);
        }
    }

    /// <summary>The batch row as Dataverse would return it after <see cref="Input"/> was created by the team (by <see cref="Caller"/>
    /// unless <paramref name="creator"/> says otherwise; <see cref="Guid.Empty"/> leaves the creator unrecorded).</summary>
    private static Entity ExistingRow(
        OnboardingBatchCreateInput input, Guid? ownerTeam = null, ImportBatchStatus status = ImportBatchStatus.Draft, Guid? creator = null)
    {
        var row = Row(input, ownerTeam, status);
        if ((creator ?? Caller) is var person && person != Guid.Empty)
        {
            row[ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", person);
        }

        return row;
    }

    private static Entity Row(OnboardingBatchCreateInput input, Guid? ownerTeam, ImportBatchStatus status) =>
        new(ImportBatchStore.EntityName, ImportBatchStore.BatchIdFor(input.CustomerId, input.Name))
        {
            RowVersion = RowVersion,
            [ImportBatchStore.NameColumn] = input.Name,
            [ImportBatchStore.CustomerIdColumn] = input.CustomerId,
            [ImportBatchStore.SourceSystemColumn] = input.SourceSystem,
            [ImportBatchStore.BatchKindColumn] = new OptionSetValue((int)input.Kind),
            [ImportBatchStore.CutoverDateColumn] = input.CutoverDate.ToDateTime(TimeOnly.MinValue),
            [ImportBatchStore.TriggerPolicyRequestColumn] = input.TriggerPolicyRequest,
            [ImportBatchStore.OwnerColumn] = new EntityReference("team", ownerTeam ?? Team),
            [ImportBatchStore.StatusColumn] = new OptionSetValue((int)status),
        };

    private static readonly FaultException<OrganizationServiceFault> DuplicateKey = new(new OrganizationServiceFault { ErrorCode = -2147220937 });

    // ── Create ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "048: a create writes one Draft batch owned by the resolved team, the caller as person, the request, and no policy or hash")]
    public async Task Create_WritesTheDraftBatch()
    {
        var rig = new Rig();

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingBatchCreateOutcome.Created);
        result.Status.Should().Be(ImportBatchStatus.Draft);
        var row = rig.Creates.Should().ContainSingle().Which;
        row.LogicalName.Should().Be(ImportBatchStore.EntityName);
        row.Id.Should().Be(ImportBatchStore.BatchIdFor("acme", "Acme main load 1")).And.Be(result.BatchId);
        row.GetAttributeValue<EntityReference>(ImportBatchStore.OwnerColumn).Should().BeEquivalentTo(new EntityReference("team", Team));
        row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column).Id.Should().Be(Caller);
        row.GetAttributeValue<OptionSetValue>(ImportBatchStore.StatusColumn).Value.Should().Be((int)ImportBatchStatus.Draft);
        row.GetAttributeValue<OptionSetValue>(ImportBatchStore.BatchKindColumn).Value.Should().Be(100000001);
        row.GetAttributeValue<DateTime>(ImportBatchStore.CutoverDateColumn).Should().Be(new DateTime(2027, 1, 15));
        row.GetAttributeValue<string>(ImportBatchStore.TriggerPolicyRequestColumn).Should().Be(Request);
        row.Attributes.Keys.Should().NotContain([ImportBatchStore.TriggerPolicyColumn, ImportBatchStore.TriggerPolicyHashColumn, ImportBatchStore.StagedByColumn]);
        row.GetAttributeValue<EntityReference>(ImportBatchStore.TriggerPolicyRequestedByColumn).Id.Should().Be(Caller,
            "the create's request is the caller's, recorded where no stage start overwrites it");
        rig.Questions.Should().ContainSingle().Which.ChildEntityLogicalName.Should().Be(ImportBatchStore.EntityName,
            "the owner is the resolver's answer for a batch row, never a caller's choice");
    }

    [Fact(DisplayName = "048 must-fire: a resolver refusal creates nothing (OwnerUnresolved)")]
    public async Task Create_OwnerRefused_CreatesNothing()
    {
        var rig = new Rig { Owner = RecordOwnerResolution.Refused(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, "unset") };

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingBatchCreateOutcome.OwnerUnresolved);
        rig.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: Dataverse refusing the team as owner (0x80040299) is ApproverRoleMissing, not a 500")]
    public async Task Create_TeamLacksTheRole_IsApproverRoleMissing()
    {
        var rig = new Rig { CreateFault = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = OnboardingBatchCreateService.OwnerLacksPrivilegeErrorCode }) };

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingBatchCreateOutcome.ApproverRoleMissing);
    }

    [Fact(DisplayName = "048: a repeat with equal fields under the same team is Existing and writes nothing")]
    public async Task Create_ARepeat_IsExisting()
    {
        var rig = new Rig { CreateFault = DuplicateKey, Stored = ExistingRow(Input, status: ImportBatchStatus.Staged) };

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingBatchCreateOutcome.Existing);
        result.Status.Should().Be(ImportBatchStatus.Staged);
        rig.Updates.Should().BeEmpty();
        rig.CreateCalls.Should().Be(0, "a repeat is answered from the read, so Dataverse never sees (and logs) a failed create");
    }

    [Theory(DisplayName = "048 must-fire: a repeat that races the read fails on the key and is answered from the row (Existing or Conflict)")]
    [InlineData(false, OnboardingBatchCreateOutcome.Existing)]
    [InlineData(true, OnboardingBatchCreateOutcome.Conflict)]
    public async Task Create_ARacingRepeat_IsAnsweredFromTheRow(bool differs, OnboardingBatchCreateOutcome expected)
    {
        var rig = new Rig { StoredByARace = ExistingRow(differs ? Input with { Kind = ImportBatchKind.Delta } : Input) };

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(expected);
        rig.CreateCalls.Should().Be(1);
        rig.Creates.Should().BeEmpty();
    }

    public static TheoryData<string> Differences() => new() { "source", "kind", "cutover", "request", "owner" };

    [Theory(DisplayName = "048 must-fire: a repeat that differs in any field, or under another owner, is Conflict and writes nothing")]
    [MemberData(nameof(Differences))]
    public async Task Create_ADifferentRepeat_IsConflict(string difference)
    {
        var stored = difference switch
        {
            "source" => ExistingRow(Input with { SourceSystem = "other" }),
            "kind" => ExistingRow(Input with { Kind = ImportBatchKind.Delta }),
            "cutover" => ExistingRow(Input with { CutoverDate = new DateOnly(2027, 2, 1) }),
            "request" => ExistingRow(Input with { TriggerPolicyRequest = OtherRequest }),
            _ => ExistingRow(Input, ownerTeam: Guid.NewGuid()),
        };
        var rig = new Rig { CreateFault = DuplicateKey, Stored = stored };

        var result = await rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingBatchCreateOutcome.Conflict);
        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: a create failure that is not a duplicate (the row cannot be read) surfaces, never a silent success")]
    public async Task Create_AnotherFailure_Rethrows()
    {
        var rig = new Rig { CreateFault = new TimeoutException("dataverse") };

        var act = () => rig.Service.CreateAsync(Input, Caller, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "048: a Correction batch and an empty person are refused before anything is asked")]
    public async Task Create_GuardsItsInputs()
    {
        var rig = new Rig();

        await rig.Service.Invoking(s => s.CreateAsync(Input with { Kind = ImportBatchKind.Correction }, Caller, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await rig.Service.Invoking(s => s.CreateAsync(Input, Guid.Empty, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        rig.Questions.Should().BeEmpty();
    }

    [Fact(DisplayName = "048: the batch id is stable for customer + name and differs when either differs")]
    public void TheBatchId_IsNameBased()
    {
        var id = ImportBatchStore.BatchIdFor("acme", "Main 1");

        ImportBatchStore.BatchIdFor("acme", "Main 1").Should().Be(id);
        ImportBatchStore.BatchIdFor("acme", "Main 2").Should().NotBe(id);
        ImportBatchStore.BatchIdFor("acmf", "Main 1").Should().NotBe(id);
        ImportBatchStore.BatchIdFor("acme", "main 1").Should().NotBe(id, "the name is compared as written");
        id.ToString()[14].Should().Be('5', "a version 5 (name-based) Guid");
    }

    // ── Trigger policy request ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "048: on a Draft batch its creator's request alone is stored, replacing the old one whole, on the row version")]
    public async Task Policy_Draft_TheCreatorStoresTheRequestOnly()
    {
        var rig = new Rig { Stored = ExistingRow(Input, status: ImportBatchStatus.Draft) };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.Stored);
        result.Status.Should().Be(ImportBatchStatus.Draft);
        var (id, version, fields) = rig.Updates.Should().ContainSingle().Which;
        id.Should().Be(rig.Stored.Id);
        version.Should().Be(RowVersion);
        fields.Keys.Should().BeEquivalentTo([ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.TriggerPolicyRequestedByColumn]);
        fields[ImportBatchStore.TriggerPolicyRequestColumn].Should().Be(OtherRequest);
        ((EntityReference)fields[ImportBatchStore.TriggerPolicyRequestedByColumn]).Id.Should().Be(Caller);
    }

    [Theory(DisplayName = "048 must-fire (uac-r2 F1(B) 5): on a Draft batch anyone but its recorded creator is CreatorOnly; nothing is written")]
    [InlineData("another person")]
    [InlineData("no creator recorded")]
    public async Task Policy_Draft_NotTheCreator_IsCreatorOnly(string who)
    {
        var creator = who == "another person" ? Guid.NewGuid() : Guid.Empty;
        var rig = new Rig { Stored = ExistingRow(Input, status: ImportBatchStatus.Draft, creator: creator) };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.CreatorOnly);
        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire (uac-r2 F1(A) 3): on a Staged batch the request and the CALLER as its author are ONE write; never the stager")]
    public async Task Policy_Staged_RecordsTheRequestAuthor()
    {
        var someoneElse = Guid.NewGuid();
        var rig = new Rig { Stored = ExistingRow(Input, status: ImportBatchStatus.Staged, creator: someoneElse) };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.Stored);
        result.Status.Should().Be(ImportBatchStatus.Staged);
        var (_, version, fields) = rig.Updates.Should().ContainSingle().Which;
        version.Should().Be(RowVersion);
        fields.Keys.Should().BeEquivalentTo([ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.TriggerPolicyRequestedByColumn],
            "no status move, no stager (the stage start is its only writer), no policy, no hash: the request and its author only");
        fields[ImportBatchStore.TriggerPolicyRequestColumn].Should().Be(OtherRequest);
        var author = (EntityReference)fields[ImportBatchStore.TriggerPolicyRequestedByColumn];
        author.Id.Should().Be(Caller, "the author is the caller's own identity");
        author.LogicalName.Should().Be("systemuser");
    }

    public static TheoryData<ImportBatchStatus> PastValidation() => new()
    {
        ImportBatchStatus.Validated, ImportBatchStatus.Approved, ImportBatchStatus.Loading, ImportBatchStatus.Loaded, ImportBatchStatus.Verified,
        ImportBatchStatus.Baselining, ImportBatchStatus.Released, ImportBatchStatus.Failed, ImportBatchStatus.RolledBack,
    };

    [Theory(DisplayName = "048 must-fire (uac-r2 F1(B) 4): from Validated on the request is WrongState and nothing is written")]
    [MemberData(nameof(PastValidation))]
    public async Task Policy_PastValidation_IsWrongState(ImportBatchStatus status)
    {
        var rig = new Rig { Stored = ExistingRow(Input, status: status) };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "048: an equal request on a Staged batch is Unchanged and writes nothing (it changes no content, so records no person)")]
    public async Task Policy_Equal_IsUnchanged()
    {
        var rig = new Rig { Stored = ExistingRow(Input, status: ImportBatchStatus.Staged, creator: Guid.NewGuid()) };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, Request, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.Unchanged);
        result.Status.Should().Be(ImportBatchStatus.Staged);
        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: a lost race (the row version moved) is Changed")]
    public async Task Policy_LostRace_IsChanged()
    {
        var rig = new Rig { Stored = ExistingRow(Input, status: ImportBatchStatus.Draft), UpdateFault = new DBConcurrencyException("moved") };

        var result = await rig.Service.SetTriggerPolicyRequestAsync(rig.Stored.Id, OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.Changed);
    }

    [Fact(DisplayName = "048: a batch that vanished after the filter is NotFound")]
    public async Task Policy_Vanished_IsNotFound()
    {
        var rig = new Rig();

        var result = await rig.Service.SetTriggerPolicyRequestAsync(Guid.NewGuid(), OtherRequest, Caller, CancellationToken.None);

        result.Outcome.Should().Be(OnboardingPolicyRequestOutcome.NotFound);
        rig.Updates.Should().BeEmpty();
    }

    // ── Request parsing ──────────────────────────────────────────────────────────────────────────────────────────────

    private static (string? Canonical, OnboardingBatchRequests.Refusal? Refusal) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return OnboardingBatchRequests.ParsePolicyRequest(document.RootElement);
    }

    [Theory(DisplayName = "048: a request is stored in one canonical spelling whatever its property order or spacing")]
    [InlineData("""{ "preset" : "delta" }""", """{"preset":"delta"}""")]
    [InlineData("""{"preset":"initial-import","recordCutoff":"1753-01-01"}""", """{"preset":"initial-import","recordCutoff":"1753-01-01"}""")]
    [InlineData("""{"recordCutoff":"2026-12-01","preset":"initial-import"}""", """{"preset":"initial-import","recordCutoff":"2026-12-01"}""")]
    public void TheRequest_IsCanonical(string json, string canonical)
    {
        Parse(json).Canonical.Should().Be(canonical);
    }

    [Fact(DisplayName = "048: a custom document is stored as its canonical policy, so two spellings of one policy are equal")]
    public void ACustomDocument_IsCanonical()
    {
        const string Document = """
            { "tables": { "sprk_matter": { "liveWhen": [ { "when": [ { "statusIn": [ "1" ] } ], "name": "open" } ] } },
              "schemaVersion": 1, "columns": { "sprk_matter": { "sprk_matterstatus": "status" } }, "default": "baseline" }
            """;
        var policy = ImportTriggerPolicy.Parse(Document);

        var (canonical, refusal) = Parse($$"""{"preset":"custom","document":{{Document}}}""");

        refusal.Should().BeNull();
        canonical.Should().Be($$"""{"document":{{policy.ToCanonicalJson()}},"preset":"custom"}""");
        canonical.Should().NotContain(" ", "the stored request is the canonical, unspaced spelling");
    }

    [Theory(DisplayName = "048 must-fire: a malformed request is refused naming the field")]
    [InlineData("""{"preset":"initial-import","recordCutoff":"2026-02-30"}""", "recordCutoff")]
    [InlineData("""{"preset":"initial-import","recordCutoff":"2026-12-01T00:00:00"}""", "recordCutoff")]
    [InlineData("""{"preset":"initial-import","recordCutoff":"1752-12-31"}""", "recordCutoff")]
    [InlineData("""{"preset":"custom","document":"{}"}""", "document")]
    [InlineData("""{"preset":"custom","document":{"schemaVersion":99}}""", "document")]
    [InlineData("""{"preset":"custom","document":{"schemaVersion":1},"recordCutoff":"2026-12-01"}""", "recordCutoff")]
    [InlineData("""{"preset":"delta","preset":"delta"}""", "request")]
    [InlineData("""{"preset":1}""", "preset")]
    [InlineData("""{}""", "preset")]
    [InlineData("""[]""", "request")]
    public void AMalformedRequest_IsRefused(string json, string field)
    {
        var (canonical, refusal) = Parse(json);

        canonical.Should().BeNull();
        refusal!.Field.Should().Be(field);
    }
}
