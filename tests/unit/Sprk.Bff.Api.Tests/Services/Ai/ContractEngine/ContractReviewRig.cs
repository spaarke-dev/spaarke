using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Sprk.Bff.Api.Tests.Seam.Intake;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The arrangement of the general contract review tests (specialist-legal-agents-contracts-r2 task 020): the REAL review service, profile
/// resolver chain, review identity, run store, engine dispatcher, staging and completion handler over in-memory boundaries
/// (<see cref="ContractRunDataverse"/>, <see cref="AgentProfileTestRig"/>, <see cref="EngineBed"/>). Doubled: the access trim, the document reader and
/// the agreement AI facade (its own seams are tested in <c>AgreementAiPositionPlanSeamTests</c>). Everything is synthetic.
/// </summary>
internal sealed class ContractReviewRig
{
    /// <summary>The document the review is about (readable by the caller unless a test says otherwise).</summary>
    public static readonly Guid DocumentId = Guid.Parse("0a0a0a0a-0020-4020-8020-000000000001");

    /// <summary>A synthetic segmentation as <c>segment_clauses.py</c> writes it: written by hand (the script is not run by this suite), two clauses.</summary>
    public const string ClausesJson = """
        {"has_tracked_changes":false,"has_comments":false,"has_hidden_text":false,
         "sections":[{"index":0,"number":"1","heading":"Term","para_key":"p1","text":"This agreement lasts two years."},
                     {"index":1,"number":"2","heading":"Liability","para_key":"p2","text":"Liability is unlimited."}]}
        """;

    public const string Tenant = AgentProfileTestData.TenantId;

    public ContractReviewRig(bool enabled = true, bool addProfile = true, bool withReviewJobSender = true)
    {
        Profiles = new AgentProfileTestRig();
        if (addProfile)
        {
            Firm = Profiles.AddFirm(body: FirmBody());
        }

        Ai = new Mock<IAgreementAi>();
        Trim = new Mock<IRetrievalAccessTrim>();
        Trim.Setup(t => t.CanEvaluate(It.IsAny<string?>())).Returns(true);
        MakeReadable(true);

        var entities = new Mock<IGenericEntityService>().Object;
        Content = new Mock<IntakeContentTextReader>(
            entities,
            new RecordContainerResolver(new Mock<ISecurableEntityRegistry>().Object, entities, NullLogger<RecordContainerResolver>.Instance),
            new Mock<ISpeFileOperations>().Object,
            new Mock<ITextExtractor>().Object,
            NullLogger<IntakeContentTextReader>.Instance);
        Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new IntakeSourceFile(id, "drive-1", "item-1", "Synthetic MSA.docx"));
        Content.Setup(c => c.OpenSourceAsync(It.IsAny<IntakeSourceFile>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IntakeSourceFile _, CancellationToken _) => (Stream)new MemoryStream(Encoding.UTF8.GetBytes("synthetic docx bytes")));

        Engine = new ContractEngineRig(
            enabled,
            configure: (rig, services) =>
            {
                services.AddSingleton(Profiles.Resolver);
                services.AddSingleton(Ai.Object);
                services.AddSingleton(rig.Bed.Staging);
            },
            withReviewJobSender: withReviewJobSender);
        Identity = new ReviewIdentityService(Engine.Store, NullLogger<ReviewIdentityService>.Instance, Engine.Bed.Run.Time);
        Service = new ContractReviewService(
            Engine.Monitor,
            Profiles.Resolver,
            Trim.Object,
            Content.Object,
            Identity,
            Engine.Dispatch,
            Engine.Store,
            new HeaderHasher(),
            Engine.Bed.Run.Time,
            Engine.Bed.Run.Logs.CreateLogger<ContractReviewService>());

        // The two users the review tests read as: the caller (A) and another attorney of the same firm (B). Their run rows join to these.
        Engine.Dataverse.AddUser(AgentProfileTestData.CallerAUser, AgentProfileTestData.CallerAOid);
        Engine.Dataverse.AddUser(AgentProfileTestData.CallerBUser, AgentProfileTestData.CallerBOid);
    }

    public AgentProfileTestRig Profiles { get; }

    /// <summary>The seeded firm profile (null when the rig was built without one).</summary>
    public SeededProfile? Firm { get; }

    public Mock<IAgreementAi> Ai { get; }

    public Mock<IRetrievalAccessTrim> Trim { get; }

    public Mock<IntakeContentTextReader> Content { get; }

    public ContractEngineRig Engine { get; }

    public ReviewIdentityService Identity { get; }

    public ContractReviewService Service { get; }

    public ContractRunDataverse Dataverse => Engine.Dataverse;

    /// <summary>Whether the caller may read the document (the trim keeps or drops its row).</summary>
    public void MakeReadable(bool readable) =>
        Trim.Setup(t => t.TrimAsync(
                It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid> rows, Func<Guid, string?> _, string? _, CancellationToken _) =>
                new RetrievalTrimResult<Guid>(readable ? rows : [], RetrievalTrimOutcome.Evaluated, readable ? 0 : rows.Count));

    /// <summary>The trim cannot judge (no verified caller, or the check failed): rows are withheld.</summary>
    public void MakeTrimWithhold(RetrievalTrimOutcome outcome) =>
        Trim.Setup(t => t.TrimAsync(
                It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid> rows, Func<Guid, string?> _, string? _, CancellationToken _) =>
                new RetrievalTrimResult<Guid>([], outcome, rows.Count));

    /// <summary>A firm layer with positions for every practice and side (a topic per practice, ordered as the profile compiles them).</summary>
    public static ProfileLayer FirmBody() => new()
    {
        Kind = ProfileLayerKind.Firm,
        GateFloor = GateRiskTier.Tier2a,
        AllowedTools = ["spaarke_review_agreement", "spaarke_get_agreement_review", "spaarke_summarize_redline"],
        AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard, AiModelTier.Reasoning],
        DefaultModelTier = AiModelTier.Reasoning,
        Positions =
        [
            P("nda.term", "mutual", "Two years from disclosure."),
            P("nda.residuals", "mutual", "No residuals clause."),
            P("nda.term", "disclosing", "Five years from disclosure."),
            P("msa.term", "customer", "Initial term of three years with a renewal right."),
            P("msa.liability", "customer", "Liability is capped at twelve months of fees."),
            P("msa.indemnity", "customer", "The supplier indemnifies for third-party IP claims."),
            P("msa.term", "supplier", "Initial term of one year."),
            P("svc.sla", "customer", "A service level with credits."),
            P("svc.sla", "provider", "Credits are the sole remedy."),
            P("lic.scope", "licensee", "A non-exclusive worldwide licence."),
            P("lic.scope", "licensor", "A territory-limited licence."),
            P("dpa.subprocessors", "controller", "Prior written approval of subprocessors."),
            P("dpa.subprocessors", "processor", "General authorisation of subprocessors."),
        ],
    };

    private static AgentPosition P(string topic, string side, string text) => new() { TopicId = topic, OnBehalfOf = side, Text = text, Source = "firm" };

    /// <summary>The caller as the MCP host sees one: signed in, with an Entra oid and tenant, and the services the review reads from the request.</summary>
    public static HttpContext CallerContext(Guid? oid = null, bool withConsoleLink = true, IDictionary<string, string>? headers = null)
    {
        var services = new ServiceCollection();
        if (withConsoleLink)
        {
            services.AddSingleton(new HandoffUrlBuilder("https://spaarke-test.crm.dynamics.com"));
        }

        var http = new DefaultHttpContext
        {
            User = AgentProfileTestData.TenantPrincipal(oid ?? AgentProfileTestData.CallerAOid),
            RequestServices = services.BuildServiceProvider(),
            TraceIdentifier = "trace-020",
        };
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            http.Request.Headers[name] = value;
        }

        return http;
    }

    /// <summary>The positions of the caller's profile that a review of <paramref name="practice"/> on <paramref name="side"/> measures (what "in force" means).</summary>
    public async Task<IReadOnlyList<AgentPosition>> PositionsInForceAsync(string practice, string side)
    {
        var resolution = await Profiles.Resolver.ResolveAsync(AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid), null, CancellationToken.None);
        return resolution.Profile!.Positions.Where(p => p.OnBehalfOf == side && p.TopicId.StartsWith(practice + ".", StringComparison.Ordinal)).ToList();
    }

    /// <summary>The facade answers every request with one outcome per position it was given: <c>meets</c> for the first, <c>deviates_edited</c> for the rest.</summary>
    public void FacadeAnswersEveryPosition()
    {
        Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementPositionPlanRequest request, CancellationToken _) => new AgreementPositionPlan
            {
                Plan = new AgreementEditPlan
                {
                    PlanJson = "{}",
                    StandardName = AgreementPositionPlanRequest.StandardName,
                    StandardVersion = request.ProfileVersion,
                    TopicIds = [],
                    EditCount = 0,
                    RefusedEdits = [],
                    UnplaceableFindings = [],
                },
                PositionOutcomes = request.Positions
                    .Select((p, i) => new AgreementPositionOutcome(
                        p.TopicId, request.PartySide, i == 0 ? AgreementPositionOutcomeCodes.Meets : AgreementPositionOutcomeCodes.DeviatesEdited))
                    .ToList(),
            });
    }

    /// <summary>Task 021: starts a redline summary as caller A and returns the issued run's id.</summary>
    public async Task<(ContractReviewStartResult Start, Guid RunId)> StartRedlineAsync(string practice = "msa", string side = "customer", Guid? documentId = null)
    {
        var start = await Service.StartRedlineAsCallerAsync(CallerContext(), practice, side, documentId ?? DocumentId, CancellationToken.None);
        return (start, start.RunId ?? Guid.Empty);
    }

    /// <summary>Task 021: the engine's output for the markup dispatch of <paramref name="runId"/>: <c>markup.json</c> in the staging container (the reader's own output in these tests).</summary>
    public void StageMarkup(Guid runId, string json, int attempt = 1)
    {
        var dispatch = new IntakeEngineDispatchId(runId, ContractEngineOperations.Markup, attempt);
        Engine.Bed.Blobs.Seed(EngineBed.Container, dispatch.Output(ContractRedlineContinuation.MarkupFile), Encoding.UTF8.GetBytes(json));
    }

    /// <summary>
    /// Task 021: the facade summarises every change it is given: <c>deviates</c> for a change that has a matching position (the first position's topic), <c>no_position</c>
    /// with no topic for every other, one short line each. Records the request it was given in <see cref="RedlineRequests"/>.
    /// </summary>
    public void FacadeSummarisesEveryChange(Func<AgreementRedlineChange, int, AgreementRedlineItem>? item = null)
    {
        Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementRedlineSummaryRequest request, CancellationToken _) =>
            {
                // The continuation asks several batches at once: the list is added to under a lock, and read once the run is over.
                lock (RedlineRequests)
                {
                    RedlineRequests.Add(request);
                }

                return new AgreementRedlineSummary
                {
                    Items = request.Changes
                        .Select((c, i) => item is not null
                            ? item(c, i)
                            : i == 0 && request.Positions.Count > 0
                                ? new AgreementRedlineItem(c.ChangeId, c.Clause, request.Positions[0].TopicId, AgreementRedlineRatings.Deviates, "Changes the position.")
                                : new AgreementRedlineItem(c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "No position covers it."))
                        .ToList(),
                };
            });
    }

    /// <summary>The requests the facade was given by <see cref="FacadeSummarisesEveryChange"/>.</summary>
    public List<AgreementRedlineSummaryRequest> RedlineRequests { get; } = [];

    /// <summary>Starts a review as caller A and returns the issued run's id (fails the test when the start did not start).</summary>
    public async Task<(ContractReviewStartResult Start, Guid RunId)> StartAsync(string practice = "msa", string side = "customer", Guid? documentId = null)
    {
        var start = await Service.StartAsCallerAsync(CallerContext(), practice, side, documentId ?? DocumentId, CancellationToken.None);
        return (start, start.RunId ?? Guid.Empty);
    }

    /// <summary>The engine's output for the review-segment dispatch of <paramref name="runId"/>: <c>clauses.json</c> in the staging container.</summary>
    public void StageClauses(Guid runId, string json = ClausesJson, int attempt = 1)
    {
        var dispatch = new IntakeEngineDispatchId(runId, ContractEngineOperations.ReviewSegment, attempt);
        Engine.Bed.Blobs.Seed(EngineBed.Container, dispatch.Output(ContractReviewContinuation.ClausesFile), Encoding.UTF8.GetBytes(json));
    }

    /// <summary>
    /// Delivers the engine's completion of the review-segment dispatch (the completion handler as the processor calls it): it records the end and, for a
    /// review that is still Running, sends the ONE follow-up job (<see cref="ReviewJobs"/>) and the marker. The plan is NOT built here.
    /// </summary>
    public Task<JobOutcome> CompleteAsync(Guid runId, string engineOutcome = "completed", int attempt = 1, string operation = ContractEngineOperations.ReviewSegment)
    {
        var dispatch = new IntakeEngineDispatchId(runId, operation, attempt);
        var job = Engine.Bed.CompletionJob(runId, operation, attempt, engineOutcome);
        return Engine.Completion.HandleAsync(job, new IntakeEngineCompletion(dispatch, engineOutcome, null, 0), CancellationToken.None);
    }

    /// <summary>
    /// The whole of a review's tail as the queue runs it: the completion (<see cref="CompleteAsync"/>), then every follow-up job it sent, delivered once each to the
    /// job handler. Returns the job handler's outcome when a job was sent, the completion's outcome when none was (a failed or cancelled run, a redelivery).
    /// </summary>
    public async Task<JobOutcome> CompleteAndRunAsync(
        Guid runId, string engineOutcome = "completed", int attempt = 1, string operation = ContractEngineOperations.ReviewSegment)
    {
        var before = ReviewJobs.Count;
        var completed = await CompleteAsync(runId, engineOutcome, attempt, operation);
        JobOutcome last = completed;
        foreach (var sent in ReviewJobs.Skip(before).ToList())
        {
            last = await RunJobAsync(sent);
        }

        return last;
    }

    /// <summary>Delivers a follow-up job to the job handler (as the queue does).</summary>
    public Task<JobOutcome> RunJobAsync(JobContract job) => Engine.ReviewJob.ProcessAsync(job, CancellationToken.None);

    /// <summary>The follow-up jobs the completion handler sent (what the queue would deliver).</summary>
    public List<JobContract> ReviewJobs => Engine.ReviewJobs;

    /// <summary>The doubled submission service behind the review job sender (what the BFF asked of the queue).</summary>
    public Mock<JobSubmissionService> Jobs => Engine.Jobs;

    /// <summary>The follow-up job markers written (<c>engine:review-continued@1</c> rows), across runs.</summary>
    public int MarkerRows => Dataverse.Created.Count(e => e.LogicalName == ContractRunDataverse.NodeRunTable
        && e.GetAttributeValue<string>("sprk_name") == EngineNodeRunName.Build(ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt));

    /// <summary>The run row's status option value (0 Pending, 1 Running, 2 Completed, 3 Failed, 4 Cancelled).</summary>
    public int StatusOf(Guid runId) => Dataverse.StatusOf(ContractRunDataverse.RunTable, runId);

    /// <summary>Reads the review as caller <paramref name="oid"/> (default A) through the service.</summary>
    public Task<ContractReviewView?> ReadAsync(Guid runId, Guid? oid = null) =>
        Service.ReadAsCallerAsync(CallerContext(oid), runId, CancellationToken.None);

    /// <summary>How many engine dispatches the BFF has sent (requests on the engine queue).</summary>
    public int Dispatches => Engine.Bed.Requests.Count;

    /// <summary>The engine dispatch rows written (<c>engine:...</c> node rows, the follow-up marker excluded), across runs.</summary>
    public int DispatchRows => Dataverse.Created.Count(e => e.LogicalName == ContractRunDataverse.NodeRunTable
        && e.GetAttributeValue<string>("sprk_name").StartsWith(EngineNodeRunName.Prefix, StringComparison.Ordinal)
        && e.GetAttributeValue<string>("sprk_name") != EngineNodeRunName.Build(ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt));

    public static string JsonOf(object value) => JsonSerializer.Serialize(value);
}
