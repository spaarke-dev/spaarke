using System.Data;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 036c (FR-03): <see cref="OnboardingApprovalService"/> over the REAL batch store, the REAL staged-report
/// reader (over an in-memory staging container), the REAL stored-file service (<see cref="StoredFileRig"/>) and the REAL Decision Record
/// writer (<see cref="DecisionRecordWriterTests.Harness"/>). Dataverse is the only double. Every refusal is proved to write nothing: no file,
/// no Decision Record, no batch update.
/// </summary>
public sealed class OnboardingApprovalServiceTests
{
    private static readonly Guid Batch = Guid.Parse("0036c000-0000-4000-8000-0000000000b1");
    private static readonly Guid Approver = Guid.Parse("0036c000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherApprover = Guid.Parse("0036c000-0000-4000-8000-0000000000a2");
    private static readonly Guid Stager = Guid.Parse("0036c000-0000-4000-8000-0000000000c1");
    private static readonly Guid Validator = Guid.Parse("0036c000-0000-4000-8000-0000000000c2");
    private static readonly Guid Creator = Guid.Parse("0036c000-0000-4000-8000-0000000000c3");
    private const string Policy = "{\"preset\":\"initial-import\",\"rules\":[]}";
    private const string StagingContainer = "onboarding-staging";
    private const string Token = "caller-token";
    private static readonly string PolicyHash = ImportBatchStateMachine.PolicyHashOf(Policy);

    /// <summary>When the batch entered Validated (<c>sprk_statuschangedon</c>): the validation cycle the approval's key names.</summary>
    private static readonly DateTime ValidatedAt = new(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>The world: one batch row, its stage runs, the staging container, the stores and the writer.</summary>
    private sealed class World
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);
        public Entity BatchRow { get; set; }
        public bool BatchExists { get; set; } = true;
        public List<Entity> Runs { get; } = [];

        /// <summary>The number of the read of the runs that fails; 0: none.</summary>
        public int FailedRunRead { get; init; }
        public List<(Guid Id, string Version, Dictionary<string, object> Fields)> Updates { get; } = [];
        public Func<Exception?>? UpdateFault { get; set; }
        public InMemoryBlobGateway Staging { get; } = new();
        public StoredFileRig Files { get; } = new();
        public DecisionRecordWriterTests.Harness Decisions { get; } = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
        public RecordingRightsProbe Probe { get; } = new();
        public OnboardingAdminOptions Options { get; } = new() { StagingBlobEndpoint = "https://staging.blob.core.windows.net" };
        public List<QueryExpression> RunQueries { get; } = [];
        public byte[] Report { get; private set; } = [];
        public string ReportHash { get; private set; } = string.Empty;
        public bool StagingConfigured { get; set; } = true;
        public int MaxReportBytes { get; set; } = OnboardingAdminOptions.DefaultMaxReportBytes;
        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
        public CapturingLogger Log { get; } = new();

        /// <summary>False: the environment has none of the three fallback team columns, so a read naming one faults.</summary>
        public bool FallbackTeamsExist { get; set; } = true;

        public Exception? BatchReadFault { get; set; }

        /// <summary>The batch columns a field security profile of the BFF's user grants Read on.</summary>
        public HashSet<string> ReadGrants { get; } = [.. ImportBatchSecuredColumns.FallbackTeam];

        /// <summary>Thrown by the first read of the secured-column proof, when set.</summary>
        public Exception? ProofFault { get; set; }

        private Guid? _reportedTeam;
        private long? _reportedPeople;
        private int _version = 7001;

        public World(ImportBatchStatus status = ImportBatchStatus.Validated, Guid? stagedBy = null, bool noStager = false,
            Guid? createdBy = null, bool noCreator = false, Guid? requestedBy = null, bool noRequester = false)
        {
            SetReport(PolicyHash);
            BatchRow = Row(status, noStager ? null : stagedBy ?? Stager);
            if (!noCreator)
            {
                // Task 048: the batch's own creator (the operator who chose its trigger policy request).
                BatchRow[ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", createdBy ?? Creator);
            }

            if (!noRequester)
            {
                // Task 048 (uac-r2 F1(A)): the author of the request in force; the creator unless someone changed it.
                BatchRow[ImportBatchStore.TriggerPolicyRequestedByColumn] = new EntityReference("systemuser", requestedBy ?? createdBy ?? Creator);
            }

            Runs.Add(Run(Stager));
            Runs.Add(Run(Validator));
            Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.Read);

            Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string[] columns, CancellationToken _) =>
                    BatchReadFault is { } fault ? Task.FromException<Entity>(fault)
                    : !BatchExists ? Task.FromException<Entity>(NotFound())
                    : !FallbackTeamsExist && columns.Intersect(ImportBatchSecuredColumns.FallbackTeam).Any()
                        ? Task.FromException<Entity>(Fault(unchecked((int)0x80041103), "no such column"))
                    : Task.FromResult(BatchRow));
            Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName != "sprk_processingjob"), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) => ReadPermissionAnswer(query));
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    "sprk_importbatch", Batch, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Updates.Add((id, version, fields));
                    if (UpdateFault?.Invoke() is { } fault)
                    {
                        return Task.FromException(fault);
                    }

                    foreach (var (column, value) in fields)
                    {
                        if (value is DBNull)
                        {
                            BatchRow.Attributes.Remove(column);
                        }
                        else
                        {
                            BatchRow[column] = value;
                        }
                    }

                    BumpVersion();
                    return Task.CompletedTask;
                });
            // The approval's Decision Record, as the writer stored it (the store reads its regarding, code and outcome; a repeat reads
            // its confirmer).
            Entities.Setup(e => e.RetrieveAsync("sprk_decisionrecord", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string[] _, CancellationToken _) =>
                {
                    lock (Decisions.Created)
                    {
                        return Decisions.Created.FirstOrDefault(c => c.Id == id) is { } row
                            ? Task.FromResult(row)
                            : Task.FromException<Entity>(NotFound());
                    }
                });
            Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_processingjob"), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_importbatch" && Equals(c.Values[0], Batch));
                    query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_jobtype" && c.Operator == ConditionOperator.Equal && Equals(c.Values[0], 8), "only a stage run is counted");
                    RunQueries.Add(query);
                    if (RunQueries.Count == FailedRunRead) throw new TimeoutException("slow");
                    return Task.FromResult(new EntityCollection(Runs.ToList()));
                });
        }

        /// <summary>The reads of the secured-column proof: the BFF's own user, their System Administrator role (none), their grants.</summary>
        private Task<EntityCollection> ReadPermissionAnswer(QueryExpression query)
        {
            if (ProofFault is { } fault)
            {
                return Task.FromException<EntityCollection>(fault);
            }

            var user = Guid.Parse("0036c000-0000-4000-8000-0000000000f1");
            return Task.FromResult(query.EntityName switch
            {
                "systemuser" => new EntityCollection([new Entity("systemuser", user) { ["systemuserid"] = user }]),
                "role" => new EntityCollection(),
                "fieldpermission" => new EntityCollection(ReadGrants
                    .Select(c => new Entity("fieldpermission", Guid.NewGuid()) { ["entityname"] = "sprk_importbatch", ["attributelogicalname"] = c })
                    .ToList()),
                _ => throw new InvalidOperationException($"unexpected query of {query.EntityName}"),
            });
        }

        /// <summary>The batch's fallback team and who chose or cleared it, and a staged report that states the team.</summary>
        public void ChooseTeam(Guid? team, Guid? by, long? people = 2)
        {
            if (team is { } id) BatchRow[ImportBatchStore.FallbackTeamColumn] = new EntityReference("team", id);
            if (by is { } person) BatchRow[ImportBatchStore.FallbackTeamByColumn] = new EntityReference("systemuser", person);
            _reportedTeam = team;
            _reportedPeople = team is null ? null : people;
            SetReport(PolicyHash);
        }

        public void SetReport(string statedPolicyHash, string? text = null)
        {
            Report = Encoding.UTF8.GetBytes(text ?? JsonSerializer.Serialize(new
            {
                triggerPolicyHash = statedPolicyHash,
                fallbackTeam = _reportedTeam,
                fallbackTeamPeople = _reportedPeople,
                rows = 12,
            }));
            ReportHash = Convert.ToHexStringLower(SHA256.HashData(Report));
            Staging.Seed(StagingContainer, OnboardingStagedReportReader.PathOf(Batch, ReportHash), Report);
            if (BatchRow is not null)
            {
                BatchRow["sprk_reporthash"] = ReportHash;
            }
        }

        public Entity Row(ImportBatchStatus status, Guid? stagedBy)
        {
            var row = new Entity("sprk_importbatch", Batch) { RowVersion = _version.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            row["sprk_batchstatus"] = new OptionSetValue((int)status);
            row["sprk_statuschangedon"] = ValidatedAt;
            row["sprk_mappingversion"] = 3;
            row["sprk_reporthash"] = ReportHash;
            row["sprk_triggerpolicy"] = Policy;
            if (stagedBy is { } s)
            {
                row["sprk_stagedby"] = new EntityReference("systemuser", s);
            }

            return row;
        }

        public static Entity Run(Guid? person)
        {
            var run = new Entity("sprk_processingjob", Guid.NewGuid()) { ["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusCompleted) };
            if (person is { } p)
            {
                run["sprk_createdbyperson"] = new EntityReference("systemuser", p);
            }

            return run;
        }

        /// <summary>A batch signal claim (task 063): a job type 8 row of the batch that is not a stage run and names nobody.</summary>
        public static Entity Claim()
        {
            var claim = new Entity("sprk_processingjob", ImportBatchSignalClaim.ClaimIdFor("rules-docket-build", Batch, "Loaded"));
            claim["sprk_idempotencykey"] = ImportBatchSignalClaim.KeyFor(Batch, "Loaded");
            claim["sprk_currentstage"] = "signal-loaded";
            return claim;
        }

        /// <summary>The real batch store over this world's row, on this world's clock.</summary>
        public ImportBatchStore Store() => new(Entities.Object, Time, NullLogger<ImportBatchStore>.Instance);

        public OnboardingApprovalService Service()
        {
            var reader = new OnboardingStagedReportReader(StagingConfigured ? Staging : null, StagingContainer, MaxReportBytes, NullLogger.Instance);
            return new OnboardingApprovalService(Store(), new ImportBatchStageRuns(Entities.Object, TimeProvider.System, NullLogger<ImportBatchStageRuns>.Instance), Entities.Object, reader, Files.Service, Decisions.Writer, Probe,
                Microsoft.Extensions.Options.Options.Create(Options), Log);
        }

        /// <summary>A concurrent request's write, applied before this request's conditional update: the batch Approved with
        /// <paramref name="recordId"/> as its approval, at a new row version.</summary>
        public void ApplyConcurrentApproval(Guid recordId)
        {
            BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Approved);
            BatchRow["sprk_approvedmappingversion"] = 3;
            BatchRow["sprk_approvedreporthash"] = ReportHash;
            BatchRow["sprk_triggerpolicyhash"] = PolicyHash;
            BatchRow["sprk_approval"] = new EntityReference("sprk_decisionrecord", recordId);
            BumpVersion();
        }

        private void BumpVersion() =>
            BatchRow.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public OnboardingApprovalInput Input(string? reportHash = null, int mappingVersion = 3, string? policyHash = null) =>
            new(reportHash ?? ReportHash, mappingVersion, policyHash ?? PolicyHash);

        public Task<OnboardingApprovalResult> ApproveAsync(Guid? approver = null, OnboardingApprovalInput? input = null, string? token = Token) =>
            Service().ApproveAsync(Batch, input ?? Input(), approver ?? Approver, token, CancellationToken.None);

        /// <summary>Nothing was written: no report file, no Decision Record, no batch update.</summary>
        public void NothingWritten()
        {
            Files.Dataverse.Rows.Should().BeEmpty("no report file is stored");
            Files.Gateway.Names.Should().BeEmpty("no report blob is copied");
            Decisions.Created.Should().BeEmpty("no Decision Record is written");
            Updates.Should().BeEmpty("the batch is not updated");
        }

        private static FaultException<OrganizationServiceFault> NotFound() => Fault(-2147220969, "does not exist");

        private static FaultException<OrganizationServiceFault> Fault(int code, string reason) =>
            new(new OrganizationServiceFault { ErrorCode = code, Message = reason }, new FaultReason(reason));
    }

    // ── Success ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c: a validated batch is approved: the report is stored, one approval record is written, and the batch is Approved")]
    public async Task AValidatedBatch_IsApproved()
    {
        var world = new World();

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);

        var fileId = OnboardingApprovalService.ReportFileIdOf(Batch, world.ReportHash);
        result.ReportFileId.Should().Be(fileId);
        var file = world.Files.Dataverse.Rows[fileId];
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.ImportReport);
        file.GetAttributeValue<EntityReference>("sprk_importbatch").Id.Should().Be(Batch);

        var record = world.Decisions.Created.Should().ContainSingle().Which;
        record.Id.Should().Be(result.DecisionRecordId!.Value);
        record.GetAttributeValue<string>("sprk_actioncode").Should().Be(ImportBatchStore.ApprovalActionCode);

        var update = world.Updates.Should().ContainSingle().Which;
        update.Version.Should().Be("7001", "conditioned on the row version the approval read");
        update.Fields["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue((int)ImportBatchStatus.Approved));
        update.Fields["sprk_approvedmappingversion"].Should().Be(3);
        update.Fields["sprk_approvedreporthash"].Should().Be(world.ReportHash);
        update.Fields["sprk_triggerpolicyhash"].Should().Be(PolicyHash);
        update.Fields["sprk_approval"].Should().BeEquivalentTo(new EntityReference("sprk_decisionrecord", record.Id));
        update.Fields.Keys.Should().NotContain(["sprk_stagedby", "sprk_releasedby", "sprk_rolledbackby"], "the Approved move records no person on the batch");
    }

    [Fact(DisplayName = "036c item (g): the approver recorded is the authenticated caller passed in, never another person")]
    public async Task TheApproverRecorded_IsTheCaller()
    {
        var world = new World();

        await world.ApproveAsync(approver: OtherApprover);

        world.Decisions.Row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(OtherApprover);
        world.Files.Dataverse.Rows.Values.Single().GetAttributeValue<EntityReference>("sprk_createdbyperson")?.Id.Should().Be(OtherApprover);
    }

    [Fact(DisplayName = "036c: the record states the stager, every stage run's person and that four-eyes was on")]
    public async Task TheRecord_StatesTheStagersAndFourEyes()
    {
        var world = new World();

        await world.ApproveAsync();

        var facts = world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot");
        facts.Should().Contain(Stager.ToString()).And.Contain(Validator.ToString()).And.Contain(PolicyHash).And.Contain(world.ReportHash)
            .And.Contain("\"on\"");
    }

    [Fact(DisplayName = "048 (uac-r2 2026-12-09): the record states the batch's creator as an additive fact; its content hash is unchanged by it")]
    public async Task TheRecord_StatesTheCreator_OutsideTheHash()
    {
        var world = new World();

        await world.ApproveAsync();

        world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot").Should().Contain("\"createdBy\"").And.Contain(Creator.ToString());
        var request = new ImportBatchDecisionRecordRequest(Batch, Approver, "ab", 3, "cd", Stager, [Stager, Validator], true, Guid.NewGuid(),
            ValidatedAt);
        DecisionRecordWriter.ImportBatchDecisionHash(request with { CreatedBy = Creator })
            .Should().Be(DecisionRecordWriter.ImportBatchDecisionHash(request), "a record written before the fact existed still matches its retry");
    }

    // ── Idempotent repeat ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c: a repeat by the same approver with the same values answers Already approved and writes nothing more")]
    public async Task ARepeat_BySameApprover_WritesNothingMore()
    {
        var world = new World();
        var first = await world.ApproveAsync();

        var again = await world.ApproveAsync();

        again.Outcome.Should().Be(OnboardingApprovalOutcome.AlreadyApproved, again.Detail);
        again.DecisionRecordId.Should().Be(first.DecisionRecordId);
        world.Decisions.Created.Should().ContainSingle();
        world.Files.Dataverse.Rows.Should().ContainSingle();
        world.Updates.Should().ContainSingle();
    }

    [Fact(DisplayName = "036c must-fire: an approved batch is not approved again by someone else, even with the same values")]
    public async Task AnApprovedBatch_ByAnotherApprover_IsWrongState()
    {
        var world = new World();
        await world.ApproveAsync();

        var again = await world.ApproveAsync(approver: OtherApprover);

        again.Code.Should().Be(ImportBatchStateMachine.WrongStateCode);
        world.Decisions.Created.Should().ContainSingle();
        world.Updates.Should().ContainSingle();
    }

    [Fact(DisplayName = "036c must-fire: an approved batch with other values is the wrong state")]
    public async Task AnApprovedBatch_WithOtherValues_IsWrongState()
    {
        var world = new World();
        await world.ApproveAsync();

        var again = await world.ApproveAsync(input: world.Input(mappingVersion: 4));

        again.Code.Should().Be(ImportBatchStateMachine.WrongStateCode);
        world.Updates.Should().ContainSingle();
    }

    // ── Not found (item e) and state ──────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c item (e): no such batch and a batch the caller may not read give one identical answer; nothing is written")]
    public async Task NoSuchBatch_AndAnUnreadableBatch_AreOneAnswer()
    {
        var missing = new World { BatchExists = false };
        var unreadable = new World();
        unreadable.Probe.Rights.Clear();

        var a = await missing.ApproveAsync();
        var b = await unreadable.ApproveAsync();

        a.Outcome.Should().Be(OnboardingApprovalOutcome.NotFound);
        b.Should().BeEquivalentTo(a, "the answer does not reveal whether the batch exists");
        missing.NothingWritten();
        unreadable.NothingWritten();
    }

    [Fact(DisplayName = "036c item (e): the caller's Read is asked with the caller's own token")]
    public async Task TheCallersRead_IsAskedWithTheirToken()
    {
        var world = new World();

        await world.ApproveAsync();

        world.Probe.Calls.Should().Contain((StoredFileSchema.ImportBatchEntitySet, Batch, Token));
    }

    [Fact(DisplayName = "036c item (e): the caller's Read is asked for a batch that does not exist too, so both answers take the same path")]
    public async Task TheCallersRead_IsAskedEvenForAMissingBatch()
    {
        var world = new World { BatchExists = false };

        await world.ApproveAsync();

        world.Probe.Calls.Should().ContainSingle().Which.Should().Be((StoredFileSchema.ImportBatchEntitySet, Batch, Token));
    }

    [Fact(DisplayName = "036c item (e): a batch the caller may not read is not read app-only")]
    public async Task AnUnreadableBatch_IsNotReadAppOnly()
    {
        var world = new World();
        world.Probe.Rights.Clear();

        await world.ApproveAsync();

        world.Entities.Verify(e => e.RetrieveAsync("sprk_importbatch", Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "036c must-fire: a batch that is not Validated cannot be approved; nothing is written")]
    [InlineData(ImportBatchStatus.Draft)]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Loading)]
    [InlineData(ImportBatchStatus.Failed)]
    public async Task ANonValidatedBatch_IsWrongState(ImportBatchStatus status)
    {
        var world = new World(status);

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStateMachine.WrongStateCode);
        world.NothingWritten();
    }

    // ── Changed ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "036c must-fire: a request naming another report hash, mapping version or policy hash is CHANGED; nothing is written")]
    [InlineData("report")]
    [InlineData("version")]
    [InlineData("policy")]
    public async Task ARequestThatDiffers_IsChanged(string which)
    {
        var world = new World();
        var input = which switch
        {
            "report" => world.Input(reportHash: new string('0', 64)),
            "version" => world.Input(mappingVersion: 2),
            _ => world.Input(policyHash: new string('0', 64)),
        };

        var result = await world.ApproveAsync(input: input);

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-fire: a policy hash that the report states but the stored policy does not hash to is CHANGED; nothing is written")]
    public async Task APolicyHashOnlyTheReportStates_IsChanged()
    {
        var world = new World();
        var other = new string('7', 64);
        world.SetReport(other);

        var result = await world.ApproveAsync(input: world.Input(policyHash: other));

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-not-fire: the hashes are compared without regard to case")]
    public async Task HashCasing_DoesNotMatter()
    {
        var world = new World();

        var result = await world.ApproveAsync(input: world.Input(reportHash: world.ReportHash.ToUpperInvariant(), policyHash: PolicyHash.ToUpperInvariant()));

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
    }

    [Fact(DisplayName = "036c must-fire: a row-version race on the transition is CHANGED")]
    public async Task ARowVersionRace_IsChanged()
    {
        var world = new World { UpdateFault = () => new DBConcurrencyException("row changed") };

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.Updates.Should().ContainSingle("one conditional update was tried");
    }

    // ── Four-eyes (items c, h) ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-fire: with four-eyes on, the stager (sprk_stagedby) cannot approve; nothing is written")]
    public async Task FourEyesOn_TheStager_IsRefused()
    {
        var world = new World(stagedBy: Approver);

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.FourEyesRequired);
        result.Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-fire (item h): an approver who ran an EARLIER stage run is refused, though a later run was someone else's")]
    public async Task FourEyesOn_AnEarlierRunByTheApprover_IsRefused()
    {
        var world = new World();
        world.Runs.Clear();
        world.Runs.Add(World.Run(Approver));   // the first stage run (staged)
        world.Runs.Add(World.Run(Validator));  // a later run (re-validated) by someone else; sprk_stagedby is the stager

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        world.NothingWritten();
    }

    [Theory(DisplayName = "042 must-fire: a batch whose last extract, map or validate run is Failed is not approved; nothing is written")]
    [InlineData("extract")]
    [InlineData("map")]
    [InlineData("validate")]
    public async Task ALastRunThatFailed_IsNotPassedOver(string stage)
    {
        var world = new World();
        world.Runs.Add(StageRun(stage, 1, ImportBatchStageRuns.StatusCompleted));
        world.Runs.Add(StageRun(stage, 2, ImportBatchStageRuns.StatusFailed));

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.LastRunFailed);
        result.Code.Should().Be("ONBOARDING_LAST_STAGE_RUN_FAILED");
        world.NothingWritten();

        world.Runs.Add(StageRun(stage, 3, ImportBatchStageRuns.StatusCompleted));
        (await world.ApproveAsync()).Outcome.Should().Be(OnboardingApprovalOutcome.Approved, "the stage was started again and completed");
    }

    [Fact(DisplayName = "042: a failed profile stops no approval; runs that are not clear do")]
    public async Task AFailedProfile_StopsNothing_UnclearRunsDo()
    {
        var world = new World();
        world.Runs.Add(StageRun("profile", 1, ImportBatchStageRuns.StatusFailed));
        (await world.ApproveAsync()).Outcome.Should().Be(OnboardingApprovalOutcome.Approved);

        world = new World();
        world.Runs.Add(StageRun("validate", 2, ImportBatchStageRuns.StatusCompleted));
        var result = await world.ApproveAsync();
        result.Outcome.Should().Be(OnboardingApprovalOutcome.RunsUnclear);
        result.Code.Should().Be(ImportBatchStageRuns.RunsUnclearCode);
        world.NothingWritten();
    }

    [Theory(DisplayName = "042 must-fire: while a run of the batch is waiting or running, of any stage, nothing is approved")]
    [InlineData("map", ImportBatchStageRuns.StatusQueued)]
    [InlineData("validate", ImportBatchStageRuns.StatusRunning)]
    [InlineData("load", ImportBatchStageRuns.StatusQueued)]
    public async Task AnOpenRun_IsNotPassedOver(string stage, int status)
    {
        var world = new World();
        world.Runs.Add(StageRun(stage, 1, status));

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.RunOpen);
        result.Code.Should().Be("ONBOARDING_STAGE_ALREADY_RUNNING");
        world.NothingWritten();
    }

    [Theory(DisplayName = "042: a failed read of the runs is this route's own 503; nothing is written")]
    [InlineData(1)] // who started them
    [InlineData(2)] // how they ended
    public async Task AFailedReadOfTheRuns_IsUnavailable(int which)
    {
        var world = new World { FailedRunRead = which };

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Unavailable);
        world.NothingWritten();
    }

    private static Entity StageRun(string stage, int attempt, int status) =>
        new("sprk_processingjob", ImportBatchStageRuns.RunIdFor(Batch, stage, attempt))
        {
            ["sprk_currentstage"] = stage,
            ["sprk_idempotencykey"] = ImportBatchStageRuns.IdempotencyKeyFor(Batch, stage, attempt),
            ["sprk_status"] = new OptionSetValue(status),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", Stager),
        };

    [Fact(DisplayName = "048 must-fire: with four-eyes on, the batch's creator (who chose its trigger policy) cannot approve; nothing is written")]
    public async Task FourEyesOn_TheCreator_IsRefused()
    {
        var world = new World(createdBy: Approver);

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        world.NothingWritten();
    }

    /// <summary>
    /// uac-r2 ruling F1(A), 2026-12-09: Alice (<see cref="Stager"/>, who ran the stage run) staged the batch; each of
    /// <paramref name="writers"/> then changed its trigger policy request through the real store, in order; then <see cref="Validator"/>
    /// STARTED VALIDATE the way task 042's stage start does (a move into Staged with the starter as acting person, which overwrites
    /// <c>sprk_stagedby</c>; their run is the world's <see cref="Validator"/> run), and the run validated it. Returns the world, Validated.
    /// </summary>
    private static async Task<World> StagedThenRequestChangedByAsync(params Guid[] writers)
    {
        var world = new World(status: ImportBatchStatus.Staged);
        var store = world.Store();
        for (var i = 0; i < writers.Length; i++)
        {
            world.Time.Advance(TimeSpan.FromMinutes(1));
            var snapshot = await store.ReadAsync(
                Batch, [ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.CreatedByPersonColumn], CancellationToken.None);
            (await store.SetTriggerPolicyRequestAsync(snapshot!, RequestBy(i), writers[i], CancellationToken.None))
                .Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        }

        // The validate start (task 042 step 3): sprk_stagedby becomes the starter, so a request author recorded only there would be lost.
        world.Time.Advance(TimeSpan.FromMinutes(1));
        (await StartAsync(store, ImportBatchStageRuns.ValidateStage, Validator))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        world.BatchRow.GetAttributeValue<EntityReference>(ImportBatchStore.StagedByColumn).Id.Should().Be(Validator,
            "the validate start overwrote the stager");

        world.Time.Advance(TimeSpan.FromHours(1));
        (await store.TransitionAsync(Batch, ImportBatchStatus.Validated, null, new Dictionary<string, object>
        {
            ["sprk_mappingversion"] = 3,
            ["sprk_reporthash"] = world.ReportHash,
            ["sprk_triggerpolicy"] = Policy,
        }, CancellationToken.None)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, "a validation run validates the stored request");
        return world;
    }

    private static string RequestBy(int writer) => $$"""{"preset":"initial-import","recordCutoff":"2026-0{{writer + 1}}-01"}""";

    private static readonly Guid Bob = Guid.Parse("00480000-0000-4000-8000-0000000000b0");
    private static readonly Guid Carol = Guid.Parse("00480000-0000-4000-8000-0000000000c0");
    private static readonly Guid Dave = Guid.Parse("00480000-0000-4000-8000-0000000000d0");

    [Fact(DisplayName = "048 must-fire (uac-r2 F1(A), required): Alice stages, Bob changes the request, a validate start overwrites the stager: Bob is still refused")]
    public async Task FourEyesOn_TheRequestAuthor_IsBarred_AfterAValidateStart()
    {
        var world = await StagedThenRequestChangedByAsync(Bob);
        world.BatchRow.GetAttributeValue<EntityReference>(ImportBatchStore.StagedByColumn).Id.Should().NotBe(Bob, "the stager no longer names Bob");

        (await world.ApproveAsync(approver: Bob)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode,
            "Bob wrote the request in force: sprk_triggerpolicyrequestedby names him, and no stage start overwrites it");
        (await world.ApproveAsync(approver: Stager)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode,
            "Alice is barred through her stage run's person");
        (await world.ApproveAsync(approver: Validator)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode,
            "the validate starter is the stager and a run's person");
        world.Decisions.Created.Should().BeEmpty();

        var daves = await world.ApproveAsync(approver: Dave);

        daves.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, daves.Detail);
        world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot").Should().Contain("\"policyRequestedBy\"").And.Contain(Bob.ToString());
    }

    [Fact(DisplayName = "048 (uac-r2 F1(A) test ii): Alice stages, Bob then Carol change the request, then validate: Alice and Carol are barred; Bob is not")]
    public async Task FourEyesOn_AFullyReplacedRequestWriter_IsNotBarred()
    {
        var world = await StagedThenRequestChangedByAsync(Bob, Carol);

        (await world.ApproveAsync(approver: Stager)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode, "Alice ran the stage run");
        (await world.ApproveAsync(approver: Carol)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode,
            "Carol wrote the request the batch now holds");
        world.Decisions.Created.Should().BeEmpty();

        // Bob is NOT barred, and that is acceptable ONLY because of uac-r2's condition 1 (full replacement): Carol's request replaced
        // Bob's whole, so nothing Bob wrote is in what the approval covers, and the request-author column keeps only the last writer.
        // If a request ever merged or patched an earlier one, Bob's content could survive and this would be a four-eyes hole.
        world.BatchRow.GetAttributeValue<string>(ImportBatchStore.TriggerPolicyRequestColumn).Should().Be(RequestBy(1),
            "the stored request is Carol's whole; none of Bob's remains");
        var bobs = await world.ApproveAsync(approver: Bob);

        bobs.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, bobs.Detail);
    }

    [Fact(DisplayName = "048 must-fire (uac-r2 F1(A)): with four-eyes on, the author of the request in force cannot approve; nothing is written")]
    public async Task FourEyesOn_TheRequestAuthor_IsRefused()
    {
        var world = new World(requestedBy: Approver);

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "048 must-not-fire: with four-eyes off, the creator may approve")]
    public async Task FourEyesOff_TheCreatorMayApprove()
    {
        var world = new World(createdBy: Approver);
        world.Options.RequireFourEyes = false;

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
    }

    [Theory(DisplayName = "036c/048 must-fire: with four-eyes on, an unknown creator, stager or run person is STAGER_UNKNOWN; nothing is written")]
    [InlineData("no-stagedby")]
    [InlineData("a-run-without-a-person")]
    [InlineData("no-runs")]
    [InlineData("no-creator")]
    [InlineData("no-request-author")]
    public async Task FourEyesOn_AnUnknownPerson_IsStagerUnknown(string shape)
    {
        var world = new World(noStager: shape == "no-stagedby", noCreator: shape == "no-creator", noRequester: shape == "no-request-author");
        if (shape == "a-run-without-a-person") world.Runs.Add(World.Run(null));
        if (shape == "no-runs") world.Runs.Clear();

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.StagerUnknownCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "063 (review F2) must-not-fire: a batch signal claim row is not a stage run; the four-eyes check is unaffected")]
    public async Task FourEyesOn_ASignalClaimRow_IsNotAStageRun_AndDoesNotBlockTheApproval()
    {
        var world = new World();
        world.Runs.Add(World.Claim());

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        var facts = world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot");
        facts.Should().Contain(Stager.ToString()).And.Contain(Validator.ToString());
    }

    [Fact(DisplayName = "063 (review F2) must-fire: signal claims alone are no stage run; with four-eyes on that is STAGER_UNKNOWN")]
    public async Task FourEyesOn_OnlyASignalClaimRow_IsNoStageRun_SoStagerUnknown()
    {
        var world = new World();
        world.Runs.Clear();
        world.Runs.Add(World.Claim());

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.StagerUnknownCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "063 (review F2): the stage run query itself excludes signal claims, so they cannot spend the MaxStageRuns allowance")]
    public async Task TheStageRunQuery_ExcludesSignalClaims_OnTheServer()
    {
        var world = new World();

        await world.ApproveAsync();

        var query = world.RunQueries.Should().NotBeEmpty().And.Subject.First();
        var filter = query.Criteria.Filters.Should().ContainSingle().Subject;
        filter.FilterOperator.Should().Be(LogicalOperator.Or);
        filter.Conditions.Should().Contain(c => c.AttributeName == "sprk_idempotencykey" && c.Operator == ConditionOperator.Null);
        filter.Conditions.Should().Contain(c => c.AttributeName == "sprk_idempotencykey" && c.Operator == ConditionOperator.DoesNotBeginWith
            && Equals(c.Values[0], "onb-sig:"));
    }

    [Fact(DisplayName = "036c must-not-fire: with four-eyes off, the stager may approve, and the record says four-eyes was off")]
    public async Task FourEyesOff_TheStagerMayApprove()
    {
        var world = new World(stagedBy: Approver);
        world.Options.RequireFourEyes = false;
        world.Runs.Add(World.Run(null));

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        var facts = world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot");
        facts.Should().Contain("\"off\"").And.Contain(Approver.ToString()).And.Contain(Validator.ToString());
    }

    [Theory(DisplayName = "049 (uac-r2 DEF-45): the approval's record states the configured two-person setting, the batch's creator and the approver, on and off")]
    [InlineData(true, "on")]
    [InlineData(false, "off")]
    public async Task TheRecord_StatesTheSettingTheCreatorAndTheApprover_OnAndOff(bool requireFourEyes, string stated)
    {
        var world = new World();
        world.Options.RequireFourEyes = requireFourEyes;

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        using var snapshot = JsonDocument.Parse(world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        var facts = snapshot.RootElement.GetProperty("facts");
        using var all = new FluentAssertions.Execution.AssertionScope();
        facts.GetProperty("fourEyes").GetString().Should().Be(stated);
        facts.GetProperty("createdBy").GetString().Should().Be(Creator.ToString());
        facts.GetProperty("approver").GetString().Should().Be(Approver.ToString());
    }

    [Theory(DisplayName = "049 (uac-r2 DEF-45, must fire): a batch whose creator is not known is refused with the two-person setting on and off; nothing is written")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AnUnknownCreator_IsRefused_OnAndOff(bool requireFourEyes, bool emptyId)
    {
        var world = new World(noCreator: true, requestedBy: Creator);
        if (emptyId) world.BatchRow[ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", Guid.Empty);
        world.Options.RequireFourEyes = requireFourEyes;

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.StagerUnknown);
        result.Code.Should().Be(OnboardingApprovalService.StagerUnknownCode);
        result.Detail.Should().Be("Who created this batch is not known, so it cannot be approved.");
        world.NothingWritten();
        world.BatchRow.GetAttributeValue<OptionSetValue>(ImportBatchStore.StatusColumn).Value.Should().Be((int)ImportBatchStatus.Validated);
    }

    [Fact(DisplayName = "036c: four-eyes is on unless configured off")]
    public void FourEyes_DefaultsOn() => new OnboardingAdminOptions().RequireFourEyes.Should().BeTrue();

    // ── The fallback team (035) ───────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid Team = Guid.Parse("03500000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherTeam = Guid.Parse("03500000-0000-4000-8000-0000000000b1");
    private static readonly Guid Chooser = Guid.Parse("03500000-0000-4000-8000-0000000000c1");

    [Theory(DisplayName = "035: the record states who chose the team or cleared it; null when nobody is recorded")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task WhoChoseTheTeam_IsStatedByTheRecord(bool team, bool recorded)
    {
        var world = new World();
        world.ChooseTeam(team ? Team : null, recorded ? Chooser : null);

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        TeamStatedByTheRecord(world, "fallbackTeamBy").Should().Be(recorded ? Chooser.ToString() : null);
    }

    /// <summary>The team, or who chose it, as the approval's Decision Record states it; the member must be there, also for none.</summary>
    private static string? TeamStatedByTheRecord(World world, string fact = "fallbackTeam")
    {
        using var snapshot = JsonDocument.Parse(world.Decisions.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        return snapshot.RootElement.GetProperty("facts").GetProperty(fact).GetString();
    }

    [Fact(DisplayName = "035: a chosen team is approved: the record states its id and the batch gets it in the approval's own update")]
    public async Task AChosenTeam_IsApproved_AndStated()
    {
        var world = new World();
        world.ChooseTeam(Team, Chooser);

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        TeamStatedByTheRecord(world).Should().Be("03500000-0000-4000-8000-0000000000a1");
        world.Updates.Should().ContainSingle().Which.Fields["sprk_approvedfallbackteam"].Should().BeEquivalentTo(new EntityReference("team", Team));
    }

    [Fact(DisplayName = "035: no team and nobody who ever chose is approved: the record states none, and the batch's approved team is written empty")]
    public async Task NoTeam_IsApproved_AndStatedAsNone()
    {
        var world = new World();

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
        TeamStatedByTheRecord(world).Should().BeNull();
        world.Updates.Should().ContainSingle().Which.Fields["sprk_approvedfallbackteam"].Should().Be(DBNull.Value);
    }

    [Fact(DisplayName = "035: a repeat of an approval with a team answers Already approved and writes nothing more")]
    public async Task ARepeat_WithATeam_WritesNothingMore()
    {
        var world = new World();
        world.ChooseTeam(Team, Chooser);
        var first = await world.ApproveAsync();

        var again = await world.ApproveAsync();

        again.Outcome.Should().Be(OnboardingApprovalOutcome.AlreadyApproved, again.Detail);
        again.DecisionRecordId.Should().Be(first.DecisionRecordId);
        world.Decisions.Created.Should().ContainSingle();
        world.Updates.Should().ContainSingle();
    }

    [Theory(DisplayName = "035: where the fallback team cannot be known the approval is unavailable and nothing is written")]
    [InlineData("the columns do not exist")]
    [InlineData("the batch read fails")]
    [InlineData("no read of the chosen team")]
    [InlineData("no read of the person")]
    [InlineData("no read of the approved team")]
    [InlineData("the proof fails")]
    [InlineData("the chosen team is a person")]
    [InlineData("the approved team is text")]
    [InlineData("the person is a team")]
    public async Task AFallbackTeamThatIsNotKnown_IsUnavailable(string why)
    {
        var world = new World();
        switch (why)
        {
            case "the columns do not exist": world.FallbackTeamsExist = false; break;
            case "the batch read fails": world.BatchReadFault = new TimeoutException(); break;
            case "no read of the chosen team": world.ReadGrants.Remove(ImportBatchStore.FallbackTeamColumn); break;
            case "no read of the person": world.ReadGrants.Remove(ImportBatchStore.FallbackTeamByColumn); break;
            case "no read of the approved team": world.ReadGrants.Remove(ImportBatchStore.ApprovedFallbackTeamColumn); break;
            case "the proof fails": world.ProofFault = new TimeoutException(); break;
            case "the chosen team is a person": world.BatchRow[ImportBatchStore.FallbackTeamColumn] = new EntityReference("systemuser", Team); break;
            case "the approved team is text": world.BatchRow[ImportBatchStore.ApprovedFallbackTeamColumn] = Team.ToString("D"); break;
            default: world.BatchRow[ImportBatchStore.FallbackTeamByColumn] = new EntityReference("team", Chooser); break;
        }

        foreach (var fourEyes in new[] { true, false })
        {
            world.Options.RequireFourEyes = fourEyes;

            var result = await world.ApproveAsync();

            result.Outcome.Should().Be(OnboardingApprovalOutcome.Unavailable);
            result.Code.Should().Be(OnboardingApprovalService.UnavailableCode);
            world.NothingWritten();
        }
    }

    [Fact(DisplayName = "035: a chosen team is not enough: the approved team that reads empty needs the proof too")]
    public async Task AChosenTeam_WithoutAProvenRead_IsUnavailable()
    {
        var world = new World();
        world.ChooseTeam(Team, Chooser);
        world.ReadGrants.Clear();

        (await world.ApproveAsync()).Code.Should().Be(OnboardingApprovalService.UnavailableCode);
        world.NothingWritten();
    }

    [Theory(DisplayName = "035: a report that does not state the batch's fallback team is CHANGED; nothing is written")]
    [InlineData(true, "{}")]
    [InlineData(false, "{}")]
    [InlineData(true, "{\"fallbackTeam\":null,\"fallbackTeamPeople\":null}")]
    [InlineData(true, "{\"fallbackTeam\":\"03500000-0000-4000-8000-0000000000b1\",\"fallbackTeamPeople\":2}")]
    [InlineData(true, "{\"fallbackTeam\":7,\"fallbackTeamPeople\":2}")]
    [InlineData(true, "{\"fallbackTeam\":\"\",\"fallbackTeamPeople\":2}")]
    [InlineData(false, "{\"fallbackTeam\":\"03500000-0000-4000-8000-0000000000a1\",\"fallbackTeamPeople\":2}")]
    [InlineData(false, "{\"fallbackTeam\":\"\"}")]
    [InlineData(false, "{\"fallbackTeam\":\"00000000-0000-0000-0000-000000000000\"}")]
    public async Task AReportThatStatesAnotherTeam_IsChanged(bool chosen, string members)
    {
        var world = new World();
        if (chosen) world.ChooseTeam(Team, Chooser);
        world.SetReport(PolicyHash, $"{{\"triggerPolicyHash\":\"{PolicyHash}\",{members.TrimStart('{')}".Replace(",}", "}", StringComparison.Ordinal));

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Changed);
        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        result.Detail.Should().Contain("fallback team");
        world.NothingWritten();
    }

    [Theory(DisplayName = "035: a team without a stated enabled person is refused with its own code; nothing is written")]
    [InlineData("")]
    [InlineData(",\"fallbackTeamPeople\":null")]
    [InlineData(",\"fallbackTeamPeople\":0")]
    [InlineData(",\"fallbackTeamPeople\":-1")]
    [InlineData(",\"fallbackTeamPeople\":1.5")]
    [InlineData(",\"fallbackTeamPeople\":\"3\"")]
    public async Task ATeamWithoutPeople_IsRefused(string people)
    {
        var world = new World();
        world.ChooseTeam(Team, Chooser);
        world.SetReport(PolicyHash, $"{{\"triggerPolicyHash\":\"{PolicyHash}\",\"fallbackTeam\":\"{Team:D}\"{people}}}");

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.FallbackTeamWithoutPeople);
        result.Code.Should().Be("ONBOARDING_FALLBACK_TEAM_WITHOUT_PEOPLE");
        world.NothingWritten();
    }

    [Fact(DisplayName = "035 must-not-fire: a team with one person is approved")]
    public async Task ATeamWithOnePerson_IsApproved()
    {
        var world = new World();
        world.ChooseTeam(Team, Chooser, people: 1);

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, result.Detail);
    }

    [Theory(DisplayName = "035: with four-eyes on, the person who chose or cleared the team cannot approve; with it off they can")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePersonWhoChoseOrClearedTheTeam_IsBarred_WithFourEyesOn(bool cleared)
    {
        var world = new World();
        world.ChooseTeam(cleared ? null : Team, Approver);

        var refused = await world.ApproveAsync();

        refused.Outcome.Should().Be(OnboardingApprovalOutcome.FourEyesRequired);
        refused.Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        world.NothingWritten();

        world.Options.RequireFourEyes = false;
        var allowed = await world.ApproveAsync();
        allowed.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, allowed.Detail);
    }

    [Fact(DisplayName = "035: a team that one person chose and another cleared bars the one who cleared it")]
    public async Task ATeamClearedByAnotherPerson_BarsThatPerson()
    {
        var world = new World(status: ImportBatchStatus.Staged);
        var store = world.Store();
        foreach (var (team, person) in new[] { ((Guid?)Team, Chooser), (null, Bob) })
        {
            var snapshot = await store.ReadAsync(Batch, [ImportBatchStore.FallbackTeamColumn], CancellationToken.None);
            (await store.SetFallbackTeamAsync(snapshot!, team, person, CancellationToken.None)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        }

        world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Validated);

        (await world.ApproveAsync(approver: Bob)).Code.Should().Be(OnboardingApprovalService.FourEyesRequiredCode);
        var chooser = await world.ApproveAsync(approver: Chooser);
        chooser.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, chooser.Detail);
    }

    [Fact(DisplayName = "035: with four-eyes on, a chosen team without a recorded person is STAGER_UNKNOWN; nothing is written")]
    public async Task AChosenTeamWithoutAPerson_IsStagerUnknown()
    {
        var world = new World();
        world.ChooseTeam(Team, null);

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.StagerUnknown);
        result.Code.Should().Be(OnboardingApprovalService.StagerUnknownCode);
        world.NothingWritten();
    }

    // ── The staged report ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-fire: a staged report whose SHA-256 differs from the batch's is CHANGED and nothing is copied")]
    public async Task AReportThatDiffers_IsChanged_AndNothingIsCopied()
    {
        var world = new World();
        world.Staging.Overwrite(StagingContainer, OnboardingStagedReportReader.PathOf(Batch, world.ReportHash), Encoding.UTF8.GetBytes("{\"tampered\":true}"),
            DateTimeOffset.UtcNow);

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-fire: a missing staged report is CHANGED; nothing is written")]
    public async Task AMissingReport_IsChanged()
    {
        var world = new World();
        world.Staging.Remove(StagingContainer, OnboardingStagedReportReader.PathOf(Batch, world.ReportHash));

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-fire: a report over the size cap is refused before it is read; nothing is written")]
    public async Task AReportOverTheCap_IsNotRead()
    {
        var world = new World { MaxReportBytes = 8 };

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.Staging.Calls.Should().NotContain(c => c.StartsWith("open ", StringComparison.Ordinal), "the size is checked before any read");
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c must-fire: a report stating another trigger policy is CHANGED; nothing is written")]
    public async Task AReportStatingAnotherPolicy_IsChanged()
    {
        var world = new World();
        world.SetReport(new string('9', 64));

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "034 must-fire: a report that states no trigger policy is CHANGED; nothing is written")]
    public async Task AReportStatingNoPolicy_IsChanged()
    {
        var world = new World();
        world.SetReport(PolicyHash, "{\"fallbackTeam\":null,\"fallbackTeamPeople\":null}");

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c: with no staging store configured the approval is unavailable; nothing is written")]
    public async Task NoStaging_IsUnavailable()
    {
        var world = new World { StagingConfigured = false };

        var result = await world.ApproveAsync();

        result.Code.Should().Be(OnboardingApprovalService.UnavailableCode);
        world.NothingWritten();
    }

    [Fact(DisplayName = "036c: the BFF reads exactly one staging blob, at the path built from the batch id and its report hash")]
    public async Task OnlyTheReportBlob_IsRead()
    {
        var world = new World();

        await world.ApproveAsync();

        world.Staging.Calls.Should().NotBeEmpty().And.OnlyContain(
            c => c.EndsWith($"{StagingContainer}/{Batch:D}/reports/validation-{world.ReportHash}.json", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "034 must-fire: a batch whose own report hash is no hash is CHANGED, whatever the request states; storage is not asked")]
    [InlineData("upper case")]
    [InlineData("short")]
    [InlineData("a path")]
    public async Task ABatchWhoseReportHashIsNoHash_IsChanged_WithoutAReadOfStorage(string what)
    {
        var world = new World();
        var hash = what switch
        {
            "upper case" => world.ReportHash.ToUpperInvariant(),
            "short" => world.ReportHash[..63],
            _ => $"{world.ReportHash}/../x",
        };
        world.BatchRow["sprk_reporthash"] = hash;

        var result = await world.ApproveAsync(input: world.Input(reportHash: hash));

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
        world.Staging.Calls.Should().BeEmpty();
        world.NothingWritten();
    }

    // ── Review pass 1, F1: one approval attempt within one validation cycle ─────────────────────────────────────────────

    [Fact(DisplayName = "036c review F1 (A): A's record is written and A's transition fails; B then approves, and A's orphan record is not linked")]
    public async Task AFailedAttempt_DoesNotBlockAnotherApprover()
    {
        var world = new World();
        var faults = 1;
        world.UpdateFault = () => faults-- > 0 ? new DBConcurrencyException("row changed") : null;
        var a = await world.ApproveAsync(approver: Approver);
        a.Code.Should().Be(ImportBatchStore.ChangedCode, "A's transition lost");
        var orphan = world.Decisions.Created.Should().ContainSingle().Which.Id;

        var b = await world.ApproveAsync(approver: OtherApprover);

        b.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, b.Detail);
        b.DecisionRecordId.Should().NotBe(orphan, "B's approval is B's own record (another key)");
        world.Decisions.Created.Should().HaveCount(2);
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_approval").Id.Should().Be(b.DecisionRecordId!.Value).And.NotBe(orphan);
        world.Decisions.Created.Single(r => r.Id == b.DecisionRecordId).GetAttributeValue<EntityReference>("sprk_confirmedby").Id
            .Should().Be(OtherApprover);
    }

    /// <summary>What the start of a stage does to the batch (task 042).</summary>
    private static async Task<ImportBatchTransitionResult> StartAsync(ImportBatchStore store, string stage, Guid person) =>
        await store.StageForStartAsync((await store.ReadAsync(Batch, null, CancellationToken.None))!, stage, new Starter(person), voidApproval: true, CancellationToken.None);

    private sealed record Starter(Guid SystemUserId) : IImportBatchStageStarter;

    [Fact(DisplayName = "036c review F1 (B): approve, re-map, re-validate with the same report hash and version, approve again: Approved with a NEW record")]
    public async Task AReValidatedBatch_IsApprovedAgain_WithANewRecord()
    {
        var world = new World();
        var first = await world.ApproveAsync();
        first.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, first.Detail);
        var store = world.Store();
        world.Time.Advance(TimeSpan.FromHours(1));
        (await StartAsync(store, ImportBatchStageRuns.ExtractStage, Stager))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, "a re-map voids the approval");
        world.Time.Advance(TimeSpan.FromHours(1));
        (await store.TransitionAsync(Batch, ImportBatchStatus.Validated, null, new Dictionary<string, object>
        {
            ["sprk_mappingversion"] = 3,
            ["sprk_reporthash"] = world.ReportHash,
            ["sprk_triggerpolicy"] = Policy,
        }, CancellationToken.None)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, "re-validated with the same deterministic report");
        world.BatchRow.Contains("sprk_approval").Should().BeFalse("the re-map cleared the approval link");

        var second = await world.ApproveAsync();

        second.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, second.Detail);
        second.DecisionRecordId.Should().NotBe(first.DecisionRecordId!.Value, "a new validation cycle is a new approval");
        world.Decisions.Created.Should().HaveCount(2);
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_approval").Id.Should().Be(second.DecisionRecordId!.Value);
    }

    [Fact(DisplayName = "036c review F1 must-not-fire: the same approver retrying in the same cycle converges on the same record; nothing is duplicated")]
    public async Task TheSameApprover_RetryingInOneCycle_ConvergesOnOneRecord()
    {
        var world = new World();
        var faults = 1;
        world.UpdateFault = () => faults-- > 0 ? new DBConcurrencyException("row changed") : null;
        var first = await world.ApproveAsync();
        first.Code.Should().Be(ImportBatchStore.ChangedCode);
        var record = world.Decisions.Created.Should().ContainSingle().Which.Id;

        var retry = await world.ApproveAsync();

        retry.Outcome.Should().Be(OnboardingApprovalOutcome.Approved, retry.Detail);
        retry.DecisionRecordId.Should().Be(record);
        world.Decisions.Created.Should().ContainSingle("the retry found the first attempt's record");
        world.Files.Dataverse.Rows.Should().ContainSingle();
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_approval").Id.Should().Be(record);
    }

    [Fact(DisplayName = "036c review F1 must-fire: a Validated batch with no validation time is the wrong state; nothing is written")]
    public async Task AValidatedBatch_WithNoValidationTime_IsWrongState()
    {
        var world = new World();
        world.BatchRow.Attributes.Remove("sprk_statuschangedon");

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStateMachine.WrongStateCode);
        world.NothingWritten();
    }

    // ── Review pass 1, F1: a double submit ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c review F1 must-fire: a lost race won by a request of this SAME approval answers the repeat's 200, not 409")]
    public async Task ALostRace_WonByThisSameApproval_IsSuccess()
    {
        var world = new World();
        var raced = false;
        world.UpdateFault = () =>
        {
            if (raced) return null;
            raced = true;
            // The concurrent request of the same approver in the same cycle wrote the same derived record and linked it first.
            world.ApplyConcurrentApproval(world.Decisions.Created.Single().Id);
            return new DBConcurrencyException("row changed");
        };

        var result = await world.ApproveAsync();

        result.Outcome.Should().Be(OnboardingApprovalOutcome.AlreadyApproved, result.Detail);
        result.Code.Should().BeNull();
        result.DecisionRecordId.Should().Be(world.Decisions.Created.Single().Id);
        result.ReportFileId.Should().Be(OnboardingApprovalService.ReportFileIdOf(Batch, world.ReportHash));
        world.Updates.Should().ContainSingle("this request's own update lost; nothing more is written");
    }

    [Fact(DisplayName = "036c review F1 must-not-fire: a lost race to ANOTHER approval is still 409 CHANGED")]
    public async Task ALostRace_ToAnotherApproval_IsStillChanged()
    {
        var world = new World();
        var raced = false;
        world.UpdateFault = () =>
        {
            if (raced) return null;
            raced = true;
            world.ApplyConcurrentApproval(Guid.NewGuid());
            return new DBConcurrencyException("row changed");
        };

        var result = await world.ApproveAsync();

        result.Code.Should().Be(ImportBatchStore.ChangedCode);
    }

    // ── Review pass 1, finding 3 (F4): the Read probe's 404 is diagnosable ──────────────────────────────────────────────────────

    [Fact(DisplayName = "036c review finding 3 (F4): a 404 from the caller's Read probe is logged (ids only) so a role without Read can be diagnosed")]
    public async Task A404FromTheReadProbe_IsLogged()
    {
        var unreadable = new World();
        unreadable.Probe.Rights.Clear();
        var missing = new World { BatchExists = false };

        var a = await unreadable.ApproveAsync();
        var b = await missing.ApproveAsync();

        a.Should().BeEquivalentTo(b, "the HTTP answer is the same");
        unreadable.Log.Entries.Should().ContainSingle(e => e.Message.Contains("Read probe", StringComparison.Ordinal))
            .Which.Message.Should().Contain(Batch.ToString()).And.Contain(Approver.ToString());
        missing.Log.Entries.Should().NotContain(e => e.Message.Contains("Read probe", StringComparison.Ordinal),
            "a batch the caller may read but that does not exist is not the probe's 404");
    }

    /// <summary>Records every log entry the service writes (level and formatted message).</summary>
    private sealed class CapturingLogger : ILogger<OnboardingApprovalService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
