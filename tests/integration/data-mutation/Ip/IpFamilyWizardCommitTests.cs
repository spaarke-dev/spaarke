using System.Data;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2b): the family wizard's synchronous commit (<see cref="IpFamilyWizardService.CommitAsync"/>) over the
/// real preview composition, caller gate, run binding, run token and run writer. Module boundaries: the caller's Dataverse
/// (<see cref="IpWizardDataverse"/>), the application's Dataverse (an in-memory run table with its run-id key and row version, the family's
/// rights as the application sees them, the Planned stage), Dataverse's answers for the caller (<see cref="CallerRecordAccessProbe"/>'s virtual
/// questions) and the create pipeline (<see cref="IpWizardMemberWriter.CreateThroughPipelineAsync"/>: an in-memory right table with the
/// run key's alternate key enforced). KEEP path: tests/integration/data-mutation (ADR-038, write paths and retries).
/// </summary>
public sealed partial class IpFamilyWizardCommitTests
{
    private const string CallerToken = "caller-bearer-token";
    private const string Action = "pct-national-phase";
    private static readonly Guid Family = Guid.Parse("037b2b00-0000-4000-8000-0000000000f1");
    private static readonly Guid Pct = Guid.Parse("037b2b00-0000-4000-8000-0000000000b0");
    private static readonly Guid CallerId = Guid.Parse("037b2b00-0000-4000-8000-00000000000a");
    private static readonly Guid OtherUser = Guid.Parse("037b2b00-0000-4000-8000-00000000000b");
    private static readonly Guid StageId = Guid.Parse("037b2b00-0000-4000-8000-0000000000c0");
    private static readonly Guid ApprovedToFileStageId = Guid.Parse("037b2b00-0000-4000-8000-0000000000c1");

    private readonly IpWizardDataverse _user = IpWizardDataverse.WithSeed("XA", "XB", "XC");
    private readonly IGenericEntityService _reference;
    private readonly Mock<IGenericEntityService> _app = new(MockBehavior.Loose);
    private readonly Mock<CallerRecordAccessProbe> _probe;
    private readonly Mock<NotificationRecipientAccess> _recipients = NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Allowed);
    private readonly Dictionary<(string Set, Guid Id), AccessRights> _rights = new()
    {
        [("sprk_ipfamilies", Family)] = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo,
        [("sprk_iprights", Pct)] = AccessRights.Read | AccessRights.AppendTo,
    };
    private readonly Mock<Microsoft.Extensions.Logging.ILogger<IpWizardMemberWriter>> _writerLog = new();
    private readonly List<Entity> _runs = [];
    private readonly List<string> _events = [];
    private readonly object _gate = new();
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new(TimeProvider.System.GetUtcNow());
    private readonly IpWizardRunTokenProtector _tokens;
    private readonly FakeMembers _members;
    private int _version = 1;

    /// <summary>Task 037b b3a: the run-completion jobs the commit submitted, in order; a submit throws when <see cref="_failSubmit"/> is set.</summary>
    private readonly List<Sprk.Bff.Api.Services.Jobs.JobContract> _submitted = [];
    private bool _failSubmit;

    /// <summary>Task 037b b3b pass 1 (F2): runs once after the next run-progress write lands (the caller closes the wizard then).</summary>
    private Action? _afterProgress;

    /// <summary>The rules engine's run question (task 037b engine path); NotKnown for everything unless a test sets it.</summary>
    private IEngineRunConfirmation _engine = new UnavailableEngineRunConfirmation();

    public IpFamilyWizardCommitTests()
    {
        _tokens = new(new EphemeralDataProtectionProvider(), _clock);
        _user.AddRight(Family, "WO-PAT-PCT", "WO", lifecycle: 659490001, id: Pct);
        _reference = _user.AsApp();

        _probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        _probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, string set, Guid id, CancellationToken _) =>
                token == CallerToken && _rights.TryGetValue((set, id), out var r) ? r : AccessRights.None);
        _probe.Setup(p => p.CallerHoldsPrivilegeAsync(CallerToken, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _probe.Setup(p => p.GetCallerSystemUserIdAsync(CallerToken, It.IsAny<CancellationToken>())).ReturnsAsync(() => _who);
        _members = new FakeMembers(this);

        _app.Setup(a => a.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => new Entity("systemuser", id)
            {
                ["isdisabled"] = false,
                ["accessmode"] = new OptionSetValue(0),
                ["sprk_isexternal"] = false,
            });
        _app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => q.EntityName switch
            {
                "sprk_ipwizardrun" => Task.FromResult(RunsOf(q)),
                "sprk_ipright" => Task.FromResult(RightsAsTheApp(q)),
                // Approved to file is Planned too, and later in order: never the stage a member starts in.
                "sprk_ipstage_ref" => Task.FromResult(new EntityCollection([PlannedStage(ApprovedToFileStageId, 5L), PlannedStage(StageId, 1L)])),
                _ => _reference.RetrieveMultipleAsync(q, ct),
            });
        _app.Setup(a => a.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                lock (_gate)
                {
                    if (_runs.Any(r => (string)r["sprk_runid"] == (string)row["sprk_runid"]))
                        throw new InvalidOperationException("A record with matching key values already exists (0x80060892).");
                    var stored = new Entity(row.LogicalName, Guid.NewGuid()) { RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture) };
                    foreach (var (k, v) in row.Attributes)
                        stored[k] = v;
                    stored["sprk_createdbyperson"] ??= new EntityReference("systemuser", CallerId);
                    _runs.Add(stored);
                    _events.Add("run-created");
                    return stored.Id;
                }
            });
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipwizardrun", It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                lock (_gate)
                {
                    if (_failProgress)
                        throw new HttpRequestException("The progress write timed out.");
                    var row = _runs.Single(r => r.Id == id);
                    if (row.RowVersion != version)
                        throw new DBConcurrencyException("ConcurrencyVersionMismatch (0x80060882)");
                    foreach (var (k, v) in fields)
                        row[k] = v is DBNull ? null : v;
                    row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    _events.Add("run-progress");
                    var after = _afterProgress;
                    _afterProgress = null;
                    after?.Invoke();
                    return Task.CompletedTask;
                }
            });
    }

    // =====================================================================================
    // Harness
    // =====================================================================================

    private IpFamilyWizardService Service()
    {
        var gate = new OpenWallGate(this);
        var runs = new IpWizardRunWriter(_app.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, Log<IpWizardRunWriter>());
        var binding = new IpWizardRunBinding(gate, _tokens, _engine, runs, Log<IpWizardRunBinding>());
        var mappings = new Mock<IFieldMappingDataverseService>();
        mappings.Setup(m => m.GetFieldMappingProfilesForPurposeWithRulesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var jobs = new Mock<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>(MockBehavior.Strict,
            Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions { QueueName = "sdap-jobs" }),
            NullLogger<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>.Instance, new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<Sprk.Bff.Api.Services.Jobs.JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((Sprk.Bff.Api.Services.Jobs.JobContract job, CancellationToken _) =>
            {
                lock (_gate)
                {
                    _submitted.Add(job);
                }

                return _failSubmit ? Task.FromException(new InvalidOperationException("The queue is unavailable.")) : Task.CompletedTask;
            });
        return new IpFamilyWizardService(_user, _app.Object, mappings.Object, new NoEngineTasksPreview(), _tokens, binding, runs, _members,
            jobs.Object, _records.Writer, Shares(), Log<IpFamilyWizardService>());
    }

    private static IpFamilyWizardRequest Request(string? token, params IpFamilyWizardMemberRequest[] members) =>
        new(Pct, Action, members.Length > 0 ? members : [new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB")], RunToken: token);

    private static readonly IpWizardCommitCaller Caller = new(CallerToken, Guid.NewGuid());

    private async Task<(IpFamilyWizardRequest Request, string Token, IpFamilyWizardPreview Preview)> PreviewedAsync(params IpFamilyWizardMemberRequest[] members)
    {
        var preview = (await Service().PreviewAsync(Request(null, members), "t-preview", default)).Should().BeOfType<Ok<IpFamilyWizardPreview>>().Subject.Value!;
        return (Request(preview.RunToken, members), preview.RunToken, preview);
    }

    private Task<IpFamilyWizardCommitResult> CommitAsync(IpFamilyWizardRequest request, IpWizardCommitCaller? caller = null) =>
        Service().CommitAsync(request, caller ?? Caller, "t-commit", default);

    private List<JsonObject> RunRights(string runId) =>
        [.. _user.Rows("sprk_iprights").Where(r => r["sprk_filingbatchid"]?.GetValue<string>() == runId)];

    /// <summary>The one generic refusal: the gate's 403, the same body for every reason.</summary>
    private static bool IsGateRefusal(IResult? result) =>
        result is ProblemHttpResult p && IpWizardCallerGate.Refusal("t-commit") is ProblemHttpResult g
        && p.StatusCode == g.StatusCode && p.ProblemDetails.Detail == g.ProblemDetails.Detail && p.ProblemDetails.Title == g.ProblemDetails.Title
        && Equals(p.ProblemDetails.Extensions["reasonCode"], g.ProblemDetails.Extensions["reasonCode"]);

    private int WriterLogged(Microsoft.Extensions.Logging.LogLevel level, string text) =>
        _writerLog.Invocations.Count(i => i.Method.Name == "Log" && (Microsoft.Extensions.Logging.LogLevel)i.Arguments[0] == level
                                          && i.Arguments[2]?.ToString()?.Contains(text, StringComparison.Ordinal) == true);

    private void NothingWritten()
    {
        _runs.Should().BeEmpty("no run row");
        _members.Bodies.Should().BeEmpty("no member right");
        _user.Writes.Should().BeEmpty();
    }

    private EntityCollection RunsOf(QueryExpression q)
    {
        var runId = (string)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_runid").Values.Single();
        lock (_gate)
        {
            var found = new EntityCollection();
            foreach (var r in _runs.Where(r => (string)r["sprk_runid"] == runId))
            {
                var copy = new Entity(r.LogicalName, r.Id) { RowVersion = r.RowVersion };
                foreach (var (k, v) in r.Attributes)
                    copy[k] = v;
                found.Entities.Add(copy);
            }

            return found;
        }
    }

    /// <summary>The family's rights as the application reads them (hidden rows included): Equal conditions on id, family.</summary>
    private EntityCollection RightsAsTheApp(QueryExpression q)
    {
        static string KeyOf(string column) => column switch
        {
            "sprk_iprightid" or "sprk_filingbatchid" or "sprk_wizardmemberkey" => column,
            _ => "_" + column + "_value",
        };

        var found = new EntityCollection();
        List<JsonObject> rows;
        lock (_gate)
            rows = [.. _user.Rows("sprk_iprights")];
        foreach (var row in rows.Where(r => q.Criteria.Conditions.All(c => r[KeyOf(c.AttributeName)]?.ToString() == Convert.ToString(c.Values.Single()))))
        {
            var e = new Entity("sprk_ipright", Guid.Parse(row["sprk_iprightid"]!.GetValue<string>()));
            foreach (var column in new[] { "sprk_parentrightid", "sprk_officeid", "sprk_filingtypeid" })
            {
                if (row["_" + column + "_value"]?.GetValue<string>() is { } id)
                    e[column] = new EntityReference("x", Guid.Parse(id));
            }

            e["sprk_lifecycle"] = row["sprk_lifecycle"]?.GetValue<long>();
            e["sprk_filingbatchid"] = row["sprk_filingbatchid"]?.GetValue<string>();
            e["sprk_wizardmemberkey"] = row["sprk_wizardmemberkey"]?.GetValue<string>();
            found.Entities.Add(e);
        }

        return found;
    }

    private sealed class OpenWallGate(IpFamilyWizardCommitTests t) : IpWizardCallerGate(
        t._probe.Object, null!, t._recipients.Object, t._app.Object, t.Log<IpWizardCallerGate>())
    {
        internal override Task<SecureShareWallDecision> CallerWallAsync(Guid callerId, Guid familyId, CancellationToken ct) =>
            Task.FromResult(new SecureShareWallDecision(t._walled.Contains(callerId) ? SecureShareWallOutcome.Walled : SecureShareWallOutcome.NotWalled, []));
    }

    /// <summary>The create pipeline over the caller's right table, with the run key's alternate key (filing batch + member key) enforced.</summary>
    private sealed class FakeMembers(IpFamilyWizardCommitTests t) : IpWizardMemberWriter(null!, null!, t._probe.Object, null!, t._writerLog.Object)
    {
        public List<JsonElement> Bodies { get; } = [];

        public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

        /// <summary>The pipeline's refusal per member key (uac-r2 b2b pass 1, K3).</summary>
        public Dictionary<string, RecordCreationRefusal> Refusing { get; } = new(StringComparer.Ordinal);

        public TimeSpan Delay { get; set; } = TimeSpan.Zero;

        public Action? BeforeCreate { get; set; }

        internal override async Task<RecordCreationOutcome> CreateThroughPipelineAsync(RecordCreationRequest request, IpWizardCommitCaller caller, CancellationToken ct)
        {
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, ct);
            var body = ((RecordCreationPayload.WebApi)request.Payload).Body;
            var batch = body.GetProperty("sprk_filingbatchid").GetString()!;
            var key = body.GetProperty("sprk_wizardmemberkey").GetString()!;
            lock (t._gate)
            {
                BeforeCreate?.Invoke();
                BeforeCreate = null;
                Bodies.Add(body.Clone());
                if (Failing.Contains(key))
                    return new RecordCreationOutcome { Refusal = new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, "dataverse_unavailable", "down") };
                if (Refusing.TryGetValue(key, out var refusal))
                    return new RecordCreationOutcome { Refusal = refusal };
                if (t._user.Rows("sprk_iprights").Any(r => r["sprk_filingbatchid"]?.GetValue<string>() == batch && r["sprk_wizardmemberkey"]?.GetValue<string>() == key))
                    throw new HttpRequestException("A record with matching key values already exists.", null, HttpStatusCode.PreconditionFailed);
                t._events.Add("member-created");
                var id = Guid.NewGuid();
                t._user.Add("sprk_iprights", new JsonObject
                {
                    ["sprk_iprightid"] = id.ToString(),
                    ["_sprk_familyid_value"] = Family.ToString(),
                    ["_sprk_filingtypeid_value"] = IdIn(body, "sprk_FilingTypeId@odata.bind"),
                    ["_sprk_officeid_value"] = IdIn(body, "sprk_OfficeId@odata.bind"),
                    ["_sprk_parentrightid_value"] = body.TryGetProperty("sprk_ParentRightId@odata.bind", out _) ? IdIn(body, "sprk_ParentRightId@odata.bind") : null,
                    ["sprk_iptype"] = 659490000,
                    ["sprk_lifecycle"] = 659490000L,
                    ["sprk_filingbatchid"] = batch,
                    ["sprk_wizardmemberkey"] = key,
                });
                return new RecordCreationOutcome { CreatedId = id };
            }
        }

        internal override Task<IReadOnlyDictionary<string, IReadOnlyList<(int Value, string Label)>>> ReadFactOptionsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<(int Value, string Label)>>>(new Dictionary<string, IReadOnlyList<(int Value, string Label)>>
            {
                ["sprk_entitysize"] = [(100000000, "Large"), (100000001, "Small"), (100000002, "Micro")],
                ["sprk_markform"] = [(100000000, "Word"), (100000003, "3D shape")],
                ["sprk_kindofmark"] = [(100000000, "Individual")],
            });

        private static string IdIn(JsonElement body, string bind)
        {
            var text = body.GetProperty(bind).GetString()!;
            return text[(text.IndexOf('(') + 1)..text.IndexOf(')')];
        }
    }

    // =====================================================================================
    // Must not fire: a new run, and its retries
    // =====================================================================================

    [Fact]
    public async Task Commit_ANewRun_WritesTheRunRowFirst_ThenEachMemberPlanned_AndAnswersCreatedWithLinksPending()
    {
        var (request, token, preview) = await PreviewedAsync();

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        result.Members.Select(m => m.ErrorCode).Should().OnlyContain(c => c == null);
        result.RunId.Should().Be(preview.RunId);
        result.FamilyId.Should().Be(Family);
        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        result.Members.Select(m => (m.Index, m.Status)).Should().Equal((0, IpWizardCommitMemberStatus.Created), (1, IpWizardCommitMemberStatus.Created));
        result.Members.Should().OnlyContain(m => m.RightId != null && m.RunKey!.StartsWith(preview.RunId + "|", StringComparison.Ordinal));
        result.CreatedAny.Should().BeTrue("201");
        _events.First().Should().Be("run-created", "the run row is the audit anchor, written before any member right (uac-r2 037b condition 1)");
        RunRights(preview.RunId).Should().HaveCount(2);

        var run = _runs.Should().ContainSingle("the create of a right makes no change request row").Subject;
        run.LogicalName.Should().Be("sprk_ipwizardrun");
        ((OptionSetValue)run["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
        run["sprk_linkspending"].Should().Be(true);
        ((EntityReference)run["sprk_createdbyperson"]).Id.Should().Be(CallerId, "the starter is the caller the gate resolved");
        // K4: the row's hash is the hash the run was bound with (the token's, re-derived by the server).
        run["sprk_inputshash"].Should().Be(_tokens.TryRead(token)!.InputsHash);
        IpWizardRunWriter.InputsHashOf((string)run["sprk_inputs"]).Should().Be((string)run["sprk_inputshash"]);
    }

    [Fact]
    public async Task Commit_TheMemberBody_IsTheServersOwn_PlannedStage_NoOwnerOrPartyColumn_AndTheTokenIsNeverStored()
    {
        var (request, token, _) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA", new Dictionary<string, string?> { ["entitySize"] = "small" }));

        await CommitAsync(request);

        var body = _members.Bodies.Should().ContainSingle().Subject;
        body.EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(IpWizardMemberWriter.BodyKeys);
        body.GetProperty("sprk_StageId@odata.bind").GetString().Should().Be($"/sprk_ipstage_refs({StageId:D})", "every member is created Planned");
        body.GetProperty("sprk_entitysize").GetInt32().Should().Be(100000001, "the fact's label maps to its option value");
        body.GetProperty("sprk_name").GetString().Should().NotBeNullOrWhiteSpace("no mapping profile names it, so the server does");
        body.EnumerateObject().Should().NotContain(p => p.Name.StartsWith("ownerid", StringComparison.Ordinal) || p.Name.Contains("Inventor", StringComparison.Ordinal)
                                                         || p.Name.Contains("Ownership", StringComparison.Ordinal));
        // The run token is a handle, never stored (uac-r2 run token item 2).
        body.GetRawText().Should().NotContain(token);
        _runs.SelectMany(r => r.Attributes.Values).OfType<string>().Should().NotContain(v => v.Contains(token, StringComparison.Ordinal));
    }

    private static Entity PlannedStage(Guid id, long order) => new("sprk_ipstage_ref", id)
    {
        ["sprk_iptype"] = 659490000L,
        ["sprk_lifecycle"] = 659490000L,
        ["sprk_order"] = order,
    };

    [Fact]
    public void ARequest_HasNoFieldForAStage_SoAMembersStageIsAlwaysTheOneTheServerResolves()
    {
        // The stage itself is asserted above: the lowest-ordered Planned stage, never Approved to file.
        foreach (var body in new[] { typeof(IpFamilyWizardRequest), typeof(IpFamilyWizardMemberRequest), typeof(IpFamilyWizardEngineApproval) })
            body.GetProperties().Select(p => p.Name).Should().NotContain(name => name.Contains("stage", StringComparison.OrdinalIgnoreCase), body.Name);
    }

    [Fact]
    public async Task Commit_RetriedWithTheSameToken_AnswersAlreadyCreated_AndCreatesNoSecondMember()
    {
        var (request, _, preview) = await PreviewedAsync();
        await CommitAsync(request);
        var bodies = _members.Bodies.Count;

        var retry = await CommitAsync(request);

        retry.Failure.Should().BeNull();
        retry.Members.Should().OnlyContain(m => m.Status == IpWizardCommitMemberStatus.AlreadyCreated && m.RightId != null);
        retry.CreatedAny.Should().BeFalse("200");
        _members.Bodies.Should().HaveCount(bodies, "no create was attempted for a member this run already created");
        RunRights(preview.RunId).Should().HaveCount(2);
        _runs.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_APartialFailure_LeavesTheRunFailedAndRedrivable_AndTheRetryCreatesOnlyTheMissingMember()
    {
        var (request, _, preview) = await PreviewedAsync();
        var failingKey = preview.Members[1].MemberKey!;
        _members.Failing.Add(failingKey);

        var first = await CommitAsync(request);

        first.JobState.Should().Be(IpWizardJobState.Failed);
        first.Members.Select(m => m.Status).Should().Equal(IpWizardCommitMemberStatus.Created, IpWizardCommitMemberStatus.Refused);
        first.Members[1].ErrorCode.Should().Be(IpErrorCodes.CheckFailed, "a fault code is not on the stable list");
        var run = _runs.Single();
        ((OptionSetValue)run["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed);
        run["sprk_statusreason"].Should().Be(IpFamilyWizardService.MemberCreateFailedReason);

        _members.Failing.Clear();
        _members.Bodies.Clear();
        var retry = await CommitAsync(request);

        retry.JobState.Should().Be(IpWizardJobState.LinksPending);
        retry.Members.Select(m => m.Status).Should().Equal(IpWizardCommitMemberStatus.AlreadyCreated, IpWizardCommitMemberStatus.Created);
        _members.Bodies.Should().ContainSingle().Which.GetProperty("sprk_wizardmemberkey").GetString().Should().Be(failingKey);
        RunRights(preview.RunId).Should().HaveCount(2);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
    }

    [Fact]
    public async Task Commit_TwoConcurrentSubmitsOfOneRun_CreateEachMemberOnce_NoCheckThenCreate()
    {
        var (request, _, preview) = await PreviewedAsync(
            new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB"), new IpFamilyWizardMemberRequest("XC"));
        _members.Delay = TimeSpan.FromMilliseconds(30);

        var results = await Task.WhenAll(CommitAsync(request), CommitAsync(request));

        RunRights(preview.RunId).GroupBy(r => r["sprk_wizardmemberkey"]!.GetValue<string>()).Should().HaveCount(3).And.OnlyContain(g => g.Count() == 1);
        results.Should().OnlyContain(r => r.Failure == null);
        // The run row's row version decides the progress: one submit records it; the other loses the race, re-reads the run through the
        // writer and answers its real state (K-b2b-1 fixed): both answer links-pending.
        results.Should().OnlyContain(r => r.JobState == IpWizardJobState.LinksPending);
        var retry = await CommitAsync(request);
        retry.JobState.Should().Be(IpWizardJobState.LinksPending);
        retry.Members.Should().OnlyContain(m => m.Status == IpWizardCommitMemberStatus.AlreadyCreated);
        results.SelectMany(r => r.Members).Should().OnlyContain(m => m.Status == IpWizardCommitMemberStatus.Created || m.Status == IpWizardCommitMemberStatus.AlreadyCreated);
        _runs.Should().ContainSingle("the run id's key binds the second start to the first row");
    }

    // K-b2b-1 (must fire): the submit that loses the row-version race answers the run's real state, re-read through the writer, never
    // "failed" for a run another submit moved on; its members are not created a second time.
    [Theory]
    [InlineData((int)IpWizardRunStatus.Completing, IpWizardJobState.LinksPending)]
    [InlineData((int)IpWizardRunStatus.Completed, IpWizardJobState.Completed)]
    // uac-r2 b2b pass 1 (K2): a faulted submit that won the race leaves the row Failed; this call settled every member, so the writer moves
    // the run to Completing rather than leaving it Failed while every member exists.
    [InlineData((int)IpWizardRunStatus.Failed, IpWizardJobState.LinksPending)]
    public async Task Commit_ThatLosesTheProgressRace_AnswersTheRunsRealState(int winner, string expected)
    {
        var (request, _, preview) = await PreviewedAsync();
        // Another submit of this run records its progress between this call's start and its own progress write: the row version moves.
        _members.BeforeCreate = () =>
        {
            var row = _runs.Single();
            row["sprk_status"] = new OptionSetValue(winner);
            row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
        };

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        result.JobState.Should().Be(expected);
        if (winner == (int)IpWizardRunStatus.Failed)
            ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing, "K2: never Failed while every member exists");
        else
            _events.Should().NotContain("run-progress", "this call lost the row-version check and wrote no progress");
        RunRights(preview.RunId).GroupBy(r => r["sprk_wizardmemberkey"]!.GetValue<string>()).Should().HaveCount(2).And.OnlyContain(g => g.Count() == 1);
        _members.Bodies.Should().HaveCount(2, "each member is created once");
    }

    // uac-r2 b2b pass 1 (F4, must fire): run-key matching hardened. A right under this member's run key is adopted only when it is of this
    // family and IS this member (parent, office, filing type); otherwise the member is refused (check failed), nothing adopted, run Failed.
    [Theory]
    [InlineData("another family")]
    [InlineData("another office")]
    public async Task Commit_ARightUnderTheRunKeyThatIsNotTheMember_IsRefused_NeverAdopted(string because)
    {
        var (request, _, preview) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB"));
        var xa = preview.Members[0];
        var planted = Guid.NewGuid();
        _user.Add("sprk_iprights", new JsonObject
        {
            ["sprk_iprightid"] = planted.ToString(),
            ["_sprk_familyid_value"] = (because == "another family" ? Guid.NewGuid() : Family).ToString(),
            ["_sprk_officeid_value"] = (because == "another office" ? preview.Members[1].OfficeId : xa.OfficeId).ToString(),
            ["_sprk_filingtypeid_value"] = xa.FilingTypeId.ToString(),
            ["_sprk_parentrightid_value"] = xa.ParentRightId?.ToString(),
            ["sprk_filingbatchid"] = preview.RunId,
            ["sprk_wizardmemberkey"] = xa.MemberKey,
            ["sprk_lifecycle"] = 659490000L,
        });

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        var member = result.Members.Single(m => m.Index == 0);
        member.Status.Should().Be(IpWizardCommitMemberStatus.Refused, because);
        member.ErrorCode.Should().Be(IpErrorCodes.CheckFailed);
        member.RightId.Should().BeNull("the planted right is never adopted");
        if (because == "another family")
            result.Members.Single(m => m.Index == 1).Status.Should().Be(IpWizardCommitMemberStatus.Created, "the other member is unaffected");
        result.JobState.Should().Be(IpWizardJobState.Failed);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed);
        ((string)_runs.Single()["sprk_members"]).Should().NotContain(planted.ToString());
    }

    // uac-r2 b2b pass 1 (F2, must fire): the progress is written whenever the row's member list differs from the computed one, even when
    // nothing is created.
    [Fact]
    public async Task Commit_ARetryWithNothingToCreate_StillWritesTheProgress_WhenTheRowsMemberListDiffers()
    {
        var (request, _, _) = await PreviewedAsync();
        await CommitAsync(request);
        _runs.Single()["sprk_members"] = "[]";
        _events.Clear();

        var retry = await CommitAsync(request);

        retry.JobState.Should().Be(IpWizardJobState.LinksPending);
        _events.Should().Equal("run-progress");
        ((string)_runs.Single()["sprk_members"]).Should().NotBe("[]");
    }

    // uac-r2 b2b pass 1 (K3) and pass 2 (K1), must fire: a transient answer (an unavailable number allocator of any kind, an unavailable
    // service, an upstream fault) is a fault: the run Failed and re-drivable, never a refusal that completes the run.
    [Theory]
    [InlineData("an unavailable number, answered as a conflict")]
    [InlineData("an unavailable number, answered as invalid")]
    [InlineData("an unavailable service")]
    [InlineData("an upstream fault")]
    public async Task Commit_ATransientAnswer_IsAFault_TheRunIsFailed(string because)
    {
        var (request, _, preview) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"));
        _members.Refusing[preview.Members[0].MemberKey!] = because switch
        {
            "an unavailable number, answered as a conflict" =>
                new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, RecordCreationRefusal.NumberUnavailableCode, "no number"),
            "an unavailable number, answered as invalid" =>
                new RecordCreationRefusal(RecordCreationRefusalKind.Invalid, RecordCreationRefusal.NumberUnavailableCode, "no number"),
            "an unavailable service" => new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, "dataverse_unavailable", "down"),
            "an upstream fault" => new RecordCreationRefusal(RecordCreationRefusalKind.Upstream, "upstream_failed", "upstream"),
            _ => throw new ArgumentOutOfRangeException(nameof(because)),
        };

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.Failed, because);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed);
        result.Members.Single().ErrorCode.Should().Be(IpErrorCodes.CheckFailed);
    }

    // uac-r2 b2b pass 2 (K1), must fire the other way: a settled conflict (an identity duplicate, a number collision) is not transient. The
    // member is Refused with its own stable code and the run is not left Failed, so a retry does not re-drive a member that cannot be created.
    [Theory]
    [InlineData(IpErrorCodes.IdentityDuplicate)]
    [InlineData(IpErrorCodes.NumberCollision)]
    public async Task Commit_ASettledConflict_IsARefusalWithItsCode_NotAFault(string code)
    {
        var (request, _, preview) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"));
        _members.Refusing[preview.Members[0].MemberKey!] = new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, code, "settled");

        var result = await CommitAsync(request);

        var member = result.Members.Single();
        member.Status.Should().Be(IpWizardCommitMemberStatus.Refused, code);
        member.ErrorCode.Should().Be(code);
        member.RightId.Should().BeNull();
        result.JobState.Should().NotBe(IpWizardJobState.Failed, "a settled conflict is not re-driven");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().NotBe((int)IpWizardRunStatus.Failed);
    }

    [Fact]
    public void TheRunKeysDuplicate_IsRecognisedOnlyAsTheAlternateKeysAnswer()
    {
        // The member writer's AlreadyExists: Dataverse's 412 on the run key (or the SDK's duplicate-key fault), nothing else.
        IpWizardMemberWriter.IsRunKeyTaken(new HttpRequestException("dup", null, HttpStatusCode.PreconditionFailed)).Should().BeTrue();
        IpWizardMemberWriter.IsRunKeyTaken(new HttpRequestException("down", null, HttpStatusCode.ServiceUnavailable)).Should().BeFalse();
        IpWizardMemberWriter.IsRunKeyTaken(new InvalidOperationException("other")).Should().BeFalse();
    }

    [Fact]
    public async Task Commit_AMemberRefusedByTheRunKey_IsAlreadyCreated_WithoutAFault_InTheWritersOwnAnswer()
    {
        var (request, _, preview) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"));
        var member = preview.Members[0];
        // Another request of this run created the member between this request's composition and its create.
        _members.BeforeCreate = () => _user.Add("sprk_iprights", new JsonObject
        {
            ["sprk_iprightid"] = Guid.NewGuid().ToString(),
            ["_sprk_familyid_value"] = Family.ToString(),
            ["_sprk_officeid_value"] = member.OfficeId.ToString(),
            ["_sprk_filingtypeid_value"] = member.FilingTypeId.ToString(),
            ["_sprk_parentrightid_value"] = member.ParentRightId?.ToString(),
            ["sprk_filingbatchid"] = preview.RunId,
            ["sprk_wizardmemberkey"] = member.MemberKey,
            ["sprk_lifecycle"] = 659490000L,
        });

        var result = await CommitAsync(request);

        WriterLogged(Microsoft.Extensions.Logging.LogLevel.Information, "already created by this run").Should().Be(1, "the run key's duplicate is AlreadyExists");
        WriterLogged(Microsoft.Extensions.Logging.LogLevel.Warning, "member not created").Should().Be(0, "not a fault");
        result.Members.Single().Status.Should().Be(IpWizardCommitMemberStatus.AlreadyCreated);
        result.JobState.Should().Be(IpWizardJobState.LinksPending);
    }

    // =====================================================================================
    // Existing rows (uac-r2 b1+b2a pass 2)
    // =====================================================================================

    [Fact]
    public async Task Commit_OfACompletedRun_WritesNothing_AndAnswersAlreadyCreated()
    {
        var (request, _, _) = await PreviewedAsync();
        await CommitAsync(request);
        _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);
        _events.Clear();
        _members.Bodies.Clear();

        var again = await CommitAsync(request);

        again.JobState.Should().Be(IpWizardJobState.Completed);
        again.Members.Should().OnlyContain(m => m.Status == IpWizardCommitMemberStatus.AlreadyCreated);
        _events.Should().BeEmpty("a completed run is final: no member and no progress write");
        _members.Bodies.Should().BeEmpty();
    }

    [Fact]
    public async Task Commit_OfAnotherPersonsRun_IsTheGenericRefusal_AndNeverReturnsRunRowContent()
    {
        var (request, _, _) = await PreviewedAsync();
        await CommitAsync(request);
        _runs.Single()["sprk_createdbyperson"] = new EntityReference("systemuser", OtherUser);
        _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Failed);
        _events.Clear();
        _members.Bodies.Clear();

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), "b2c: another person's Failed run is not completable; its starter re-drives it");
        _events.Should().BeEmpty();
        _members.Bodies.Should().BeEmpty();
        var json = JsonSerializer.Serialize(result);
        json.Should().NotContain(OtherUser.ToString()).And.NotContain("inputs").And.NotContain("members\":[{\"index\":0,\"memberKey");
    }

    [Fact]
    public async Task Commit_TheAnswer_NeverCarriesTheRunRowsInputsMembersRequesterOrReason()
    {
        var (request, _, _) = await PreviewedAsync();

        var result = await CommitAsync(request);

        var json = JsonSerializer.SerializeToElement(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("runId", "familyId", "jobState", "members");
        json.GetRawText().Should().NotContain(CallerId.ToString()).And.NotContain("sprk_");
    }

    // =====================================================================================
    // Must fire: refused before any write
    // =====================================================================================

    [Fact]
    public async Task Commit_ACallerWithoutWriteOnTheFamily_IsRefusedAtTheGate_BeforeAnyWrite()
    {
        var (request, _, _) = await PreviewedAsync();
        _rights[("sprk_ipfamilies", Family)] = AccessRights.Read;

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r));
        NothingWritten();
    }

    [Fact]
    public async Task Commit_WithoutARunToken_OrWithAnEngineRunTheEngineDoesNotKnow_IsTheGenericRefusal_NothingWritten()
    {
        var (request, _, _) = await PreviewedAsync();

        var noToken = await CommitAsync(request with { RunToken = null });
        var engine = await CommitAsync(new IpFamilyWizardRequest(null, null, null, RunId: Guid.NewGuid().ToString("D"), FamilyId: Family,
            IntentId: Guid.NewGuid()));

        noToken.Failure.Should().Match<IResult?>(r => IsGateRefusal(r));
        engine.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), "an engine run the engine does not confirm binds nothing");
        NothingWritten();
    }

    [Fact]
    public async Task Commit_AWalledDuplicate_IsRefusedExactlyAsAnUnknownOffice_AllOrNothing()
    {
        var (walledRequest, _, preview) = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"));
        // An open right of the family at the member's parent, office and filing type that the caller cannot read.
        var member = preview.Members[0];
        var hidden = Guid.NewGuid();
        _user.Add("sprk_iprights", new JsonObject
        {
            ["sprk_iprightid"] = hidden.ToString(),
            ["_sprk_familyid_value"] = Family.ToString(),
            ["_sprk_filingtypeid_value"] = member.FilingTypeId.ToString(),
            ["_sprk_officeid_value"] = member.OfficeId.ToString(),
            ["_sprk_parentrightid_value"] = member.ParentRightId?.ToString(),
            ["sprk_lifecycle"] = 659490001L,
        });
        _user.Hidden.Add(hidden);

        var walled = await CommitAsync(walledRequest);
        var (unknownRequest, _, _) = await PreviewedAsync(new IpFamilyWizardMemberRequest("ZZ"));
        var unknown = await CommitAsync(unknownRequest);

        var w = walled.Failure.Should().BeOfType<ProblemHttpResult>().Subject;
        var u = unknown.Failure.Should().BeOfType<ProblemHttpResult>().Subject;
        w.StatusCode.Should().Be(u.StatusCode);
        w.ProblemDetails.Detail.Should().Be(u.ProblemDetails.Detail);
        w.ProblemDetails.Extensions["errorCode"].Should().Be(u.ProblemDetails.Extensions["errorCode"]);
        NothingWritten();
    }

    // =====================================================================================
    // Facts
    // =====================================================================================

    [Fact]
    public async Task Commit_AnUnknownOrInapplicableFact_RefusesThatMemberOnly_WithAStableCode()
    {
        var (request, _, _) = await PreviewedAsync(
            new IpFamilyWizardMemberRequest("XA", new Dictionary<string, string?> { ["entitySize"] = "huge" }),
            new IpFamilyWizardMemberRequest("XB", new Dictionary<string, string?> { ["markForm"] = "word" }),
            new IpFamilyWizardMemberRequest("XC"));

        var result = await CommitAsync(request);

        result.Members.Select(m => (m.Status, m.ErrorCode)).Should().Equal(
            (IpWizardCommitMemberStatus.Refused, IpRefusalCodes.ClassificationUndecided),
            (IpWizardCommitMemberStatus.Refused, IpRefusalCodes.IpTypeMismatch),
            (IpWizardCommitMemberStatus.Created, (string?)null));
        result.Members.Select(m => m.ErrorCode).Where(c => c != null)
            .Should().OnlyContain(c => Sprk.Bff.Api.Services.Signals.DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes.Contains(c!));
    }
}
