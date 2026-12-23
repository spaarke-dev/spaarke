using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarkeai-mcp-bff-api-r1 task 013: builds the REAL <see cref="DecisionCapability"/> the worklist, decision-plan and suppression routes
/// now call, from the collaborators a test scripts. A collaborator the test leaves out is one its path never reaches: an object with no
/// state (<see cref="Unused{T}"/>), so a call into it fails the test loudly instead of passing quietly.
/// </summary>
internal static class DecisionCapabilityFixtures
{
    public const string TenantId = "tenant-013";

    public static readonly Guid CallerOid = Guid.Parse("01300000-0000-4000-8000-000000000001");
    public static readonly Guid SignalId = Guid.Parse("01300000-0000-4000-8000-0000000000a1");
    public static readonly Guid VersionId = Guid.Parse("01300000-0000-4000-8000-0000000000a2");
    public static readonly Guid CoreTypeId = Guid.Parse("01300000-0000-4000-8000-0000000000a3");
    public static readonly Guid MatterId = Guid.Parse("01300000-0000-4000-8000-0000000000a4");

    /// <summary>A Decide-lane plan whose only action needs no further caller read (no inquiry, budget or To Do check).</summary>
    public const string ApproveVariancePlan = """{"actions":["approve-variance"],"nextSteps":[]}""";

    /// <summary>A request as the routes see it after <c>RequireAuthorization</c>: an authenticated caller with a tenant and an object id.</summary>
    public static HttpContext SignedIn(string traceIdentifier = "trace-013", Guid? oid = null) =>
        new DefaultHttpContext
        {
            TraceIdentifier = traceIdentifier,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tid", TenantId), new Claim("oid", (oid ?? CallerOid).ToString("D"))],
                authenticationType: "Test")),
        };

    public static DecisionCapability Capability(
        SignalCoreRecordAccess? access = null,
        DecisionPlanService? plans = null,
        RuleBodyDescriber? describer = null,
        SignalSuppressionService? suppression = null,
        IDataverseUserClient? caller = null,
        SignalReadService? signalRead = null,
        DecisionPlanReadStamp? planReadStamp = null,
        DecisionParameterSources? parameterSources = null,
        ILogger<SignalSuppressionService>? suppressionLogger = null,
        DecisionCommitService? commits = null,
        IWorkItemClaimHandler? claims = null) =>
        new(
            signalRead ?? SignalReadFor(new CallerDouble()),
            access ?? Unused<SignalCoreRecordAccess>(),
            plans ?? Unused<DecisionPlanService>(),
            describer ?? Unused<RuleBodyDescriber>(),
            suppression ?? Unused<SignalSuppressionService>(),
            caller ?? new Mock<IDataverseUserClient>(MockBehavior.Strict).Object,
            suppressionLogger ?? NullLogger<SignalSuppressionService>.Instance,
            commits ?? NoUnfinishedReviews(),
            new WorkItemPrivilege(NullLogger<WorkItemPrivilege>.Instance),
            planReadStamp,
            parameterSources,
            claims is null ? null : [claims]);

    /// <summary>
    /// The commit service as the plan read meets it (ontology task 191, merged into this branch): the plan read asks it for the caller's
    /// unfinished review (<see cref="DecisionCommitService.ReadUnfinishedAsync"/>), and here the tenant cache holds none, so the plan carries
    /// <c>unfinished: null</c>, as master's plan route answers when nothing is unfinished. Every other collaborator is <see cref="Unused{T}"/>:
    /// a commit through this instance fails the test loudly.
    /// </summary>
    public static DecisionCommitService NoUnfinishedReviews() =>
        new(
            Unused<SignalCoreRecordAccess>(),
            Unused<DecisionPlanService>(),
            Unused<DecisionActionExecutors>(),
            Unused<DecisionRecordWriter>(),
            Unused<OntologyWriterDataverseClient>(),
            new Mock<IGenericEntityService>(MockBehavior.Strict).Object,
            Unused<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(),
            new Mock<IIdentityNormalizationService>(MockBehavior.Strict).Object,
            Unused<Sprk.Bff.Api.Services.ExternalAccess.ContactUserRepresentation>(),
            new Mock<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>().Object, // loose: every read finds nothing
            Unused<DecisionCommitFollowUps>(),
            new Mock<Spaarke.Scheduling.IScheduledJobLease>(MockBehavior.Strict).Object,
            Unused<DecisionPlanReadStamp>(),
            Unused<Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer>(),
            new WorkItemPrivilege(NullLogger<WorkItemPrivilege>.Instance),
            new Mock<IDataverseUserClient>(MockBehavior.Strict).Object,
            new Mock<ICallerSystemUserResolver>(MockBehavior.Strict).Object,
            new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict).Object,
            TimeProvider.System,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            NullLogger<DecisionCommitService>.Instance);

    /// <summary>
    /// A Decide-lane Signal on a matter, at the module boundaries: the caller's Dataverse client (strict, so an unscripted read fails)
    /// reads the Signal and, when <paramref name="matterReadable"/>, the matter; the BFF's own reader resolves the core type and the
    /// version's plan. The access check and the plan resolver are the real services.
    /// </summary>
    public static (SignalCoreRecordAccess Access, DecisionPlanService Plans, Mock<IDataverseUserClient> Users, Mock<IGenericEntityService> Entities)
        DecideSignalOnAMatter(bool matterReadable = true, string plan = ApproveVariancePlan, string? ruleBody = null)
    {
        var users = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        users.Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith("sprk_signals(", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new Dictionary<string, object>
            {
                ["sprk_lane"] = (int)DecisionLane.Decide,
                ["_sprk_policyversion_value"] = VersionId,
                ["_sprk_corerecordtype_value"] = CoreTypeId,
                ["sprk_corerecordid"] = MatterId.ToString(),
            }));
        users.Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith("sprk_matters(", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matterReadable
                ? Ok(new { createdon = "2026-11-07T00:00:00Z" })
                : DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not readable"));

        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveAsync("sprk_recordtype_ref", CoreTypeId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_recordtype_ref", CoreTypeId) { ["sprk_recordlogicalname"] = "sprk_matter" });
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
        entities.Setup(e => e.RetrieveAsync("sprk_policyversion", VersionId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_policyversion", VersionId) { ["sprk_decisionplan"] = plan, ["sprk_rulebody"] = ruleBody });

        var access = new SignalCoreRecordAccess(
            users.Object, entities.Object, new Mock<IIdentityNormalizationService>(MockBehavior.Strict).Object, NullLogger<SignalCoreRecordAccess>.Instance);
        return (access, new DecisionPlanService(entities.Object, NullLogger<DecisionPlanService>.Instance), users, entities);
    }

    /// <summary>#4478: the worklist reader as the plan read meets it: it answers who the caller is (<paramref name="caller"/>), and any
    /// worklist read through it fails the test loudly.</summary>
    public static SignalReadService SignalReadFor(CallerDouble caller) =>
        new(new Mock<IDataverseUserClient>(MockBehavior.Strict).Object, new Mock<IGenericEntityService>(MockBehavior.Strict).Object,
            new Mock<IIdentityNormalizationService>(MockBehavior.Strict).Object, Unused<SignalSuppressionService>(), Unused<DecisionRecordWriter>(),
            Unused<EarlierInvoiceReadability>(), caller.Resolver, caller.SystemUsers, TimeProvider.System, NullLogger<SignalReadService>.Instance,
            new HttpContextAccessor());

    /// <summary>The rule-body describer; these fixtures store no rule body, so the plan is served without a description.</summary>
    public static RuleBodyDescriber Describer()
    {
        var schema = new RuleBodySchemaValidator();
        return new RuleBodyDescriber(
            new PolicyVersionValidator(schema, new PredicateCompiler(schema, TimeProvider.System), NullLogger<PolicyVersionValidator>.Instance),
            new Mock<IGenericEntityService>().Object, NullLogger<RuleBodyDescriber>.Instance);
    }

    private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));

    /// <summary>A collaborator this test's path never calls: no constructor ran, so any call into it throws.</summary>
    public static T Unused<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
}

/// <summary>
/// #4478: the two resolvers that say who the caller is, scripted: <c>internal</c>, <c>external</c>, <c>unresolved</c>, or a lookup that
/// fails (<c>resolver-throws</c>, <c>flag-read-throws</c>, <c>lookup-failed</c>). Counts the lookups.
/// </summary>
internal sealed class CallerDouble
{
    private int _lookups;

    public CallerDouble(string caller = "internal")
    {
        Caller = caller;
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns((ClaimsPrincipal? _, CancellationToken ct) =>
            {
                Interlocked.Increment(ref _lookups);
                OnLookup?.Invoke();
                ct.ThrowIfCancellationRequested();
                return Caller switch
                {
                    "resolver-throws" => throw new TimeoutException("scripted"),
                    "unresolved" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                    "lookup-failed" => Task.FromResult(CallerSystemUserResolution.Unresolved("lookup-failed")),
                    _ => Task.FromResult(CallerSystemUserResolution.Resolved(DecisionCapabilityFixtures.CallerOid.ToString("D"))),
                };
            });
        var users = new Mock<ISystemUserIdentityResolver>();
        users.Setup(u => u.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller == "flag-read-throws" ? throw new TimeoutException("scripted") : Task.FromResult(Caller == "external"));
        Resolver = resolver.Object;
        SystemUsers = users.Object;
    }

    /// <summary>The lookups that fail: who the caller is stays unknown.</summary>
    public static readonly string[] Faults = ["resolver-throws", "flag-read-throws", "lookup-failed"];

    /// <summary>Every caller that is not a resolved internal systemuser, a failed lookup included.</summary>
    public static readonly string[] Narrowed = ["external", "unresolved", .. Faults];

    /// <summary>What the next lookup answers; set it to script a lookup that answers differently later.</summary>
    public string Caller { get; set; }

    /// <summary>Runs inside each lookup, before it answers.</summary>
    public Action? OnLookup { get; set; }

    public ICallerSystemUserResolver Resolver { get; }

    public ISystemUserIdentityResolver SystemUsers { get; }

    public int Lookups => Volatile.Read(ref _lookups);
}
