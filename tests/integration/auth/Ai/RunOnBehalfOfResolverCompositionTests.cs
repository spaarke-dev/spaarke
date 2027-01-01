// spaarke-ai-platform-consolidation-r1 task 063f (uac-r2's ruling of 2026-12-11, relayed by the coordinator): the Full scope's three
// conditions, each proven through the REAL NotificationRecipientAccess composition the resolver asks, per subject record and per subject
// document:
//   1. CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync (app-only RetrievePrincipalAccess, Principal = the user) includes Read;
//   2. SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync (AsFlagged) on every governing root (the request itself; a document's core
//      ancestors through the real CoreAncestorResolver) is neither Walled nor Unverifiable;
//   3. the user is enabled (K-a, the resolver's own eligibility read), and a flagged-external user (sprk_isexternal) sees only what THE
//      external visibility predicate shows (the stricter rule; it only narrows).
// Any fault or timeout gives Status. Each condition has a must-fire test.
//
// WHAT IS REAL: RunOnBehalfOfResolver, NotificationRecipientAccess (its whole decision), CoreAncestorResolver.
// SUBSTITUTED at the boundaries only: the probe's HTTP answer (CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync), the
// guard's answer (NotificationRecipientAccess.WallAsync, the documented seam that calls the guard unchanged; the guard itself is pinned with
// a real deny list in NotificationRecipientAccessTests and SecureShareNoAccessGuard's tests), the sprk_isexternal read
// (ISystemUserIdentityResolver), the external visibility predicate (ExternalVisibilitySeamStub), and the Dataverse rows.
// KEEP path: auth.

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>Task 063f: the Full scope's three conditions through the real record evaluator.</summary>
public sealed class RunOnBehalfOfResolverCompositionTests
{
    private static readonly Guid UserId = Guid.Parse("5a5e063f-0000-4000-8000-0000000000c1");
    private static readonly Guid RunId = Guid.Parse("6a5e063f-0000-4000-8000-0000000000c1");
    private static readonly Guid Request = Guid.Parse("7a5e063f-0000-4000-8000-0000000000c0");
    private static readonly Guid DocumentA = Guid.Parse("7a5e063f-0000-4000-8000-0000000000ca");
    private static readonly Guid DocumentB = Guid.Parse("7a5e063f-0000-4000-8000-0000000000cb");
    private static readonly Guid Matter = Guid.Parse("7a5e063f-0000-4000-8000-0000000000cd");

    private const string RequestTable = "sprk_servicerequest";
    private const string DocumentTable = "sprk_document";
    private const string MatterTable = "sprk_matter";

    private static readonly RunOnBehalfOfSubject Subject =
        new(new PlaybookRunRegarding(RequestTable, Request), [DocumentA, DocumentB]);

    [Fact(DisplayName = "063f composed: all three conditions pass on the request and on each document: Full; each record asked app-only AS the user; every governing root (the request; each document's matter) asked of the guard")]
    public async Task AllConditionsPass_IsFull()
    {
        var rig = new Rig();

        (await rig.Resolve()).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Full));

        rig.ProbeAsked.Should().Equal(
            (UserId, RequestTable + "s", Request), (UserId, DocumentTable + "s", DocumentA), (UserId, DocumentTable + "s", DocumentB));
        rig.WallAsked.Should().Contain((RequestTable, Request, UserId)).And.Contain((MatterTable, Matter, UserId))
            .And.OnlyContain(w => w.User == UserId);
        rig.Visibility.Calls.Should().BeEmpty("an internal user is not asked the external predicate");
    }

    // ── 1. principal access ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063f condition 1 (must fire): principal access WITHOUT Read on the request or on any one document gives Status")]
    [InlineData("request", AccessRights.None)]
    [InlineData("request", AccessRights.Write | AccessRights.Append)]
    [InlineData("document-b", AccessRights.None)]
    [InlineData("document-a", AccessRights.Write | AccessRights.Delete)]
    public async Task PrincipalAccessWithoutRead_IsStatus(string where, AccessRights rights)
    {
        var rig = new Rig();
        rig.Rights[Pick(where)] = rights;

        (await rig.Resolve()).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.ReasonLogged.Should().Contain("subject_refused:recipient_cannot_read").And.NotContain(UserId.ToString("D"));
        rig.AccessLog.Should().BeEmpty("a run's start sends no notification");
    }

    [Theory(DisplayName = "063f condition 1 fault (must fire): the principal-access question unanswered, throwing, or never answering gives Status (within the 3 s budget)")]
    [InlineData("unanswered")]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task PrincipalAccessFault_IsStatus(string fault)
    {
        var rig = new Rig { ProbeFault = fault };

        (await rig.Resolve().WaitAsync(TimeSpan.FromSeconds(15)))
            .Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.ReasonLogged.Should().Contain(fault switch
        {
            "hangs" => "scope_check_failed",
            "throws" => "subject_unverified:exception:InvalidOperationException",
            _ => "subject_unverified:principal_access_unanswered",
        }).And.NotContain(UserId.ToString("D"));
        rig.AccessLog.Should().BeEmpty("a run's start sends no notification");
    }

    [Fact(DisplayName = "063g: CheckReadAsync and CheckAsync give one kept answer; only CheckAsync logs, a refusal once, also when CheckReadAsync kept it first")]
    public async Task ReadCheck_SharesTheAnswer_AndLeavesTheNotificationLogToCheckAsync()
    {
        var rig = new Rig();
        rig.Rights[Request] = AccessRights.None;
        var access = rig.Access();

        (await access.CheckReadAsync(UserId, RequestTable, Request, CancellationToken.None))
            .Should().Be((NotificationRecipientDecision.Refused, "recipient_cannot_read"));
        (await access.CheckReadAsync(Guid.Empty, RequestTable, Request, CancellationToken.None))
            .Should().Be((NotificationRecipientDecision.Unverified, "missing_record_or_recipient"));
        rig.AccessLog.Should().BeEmpty();

        (await access.CheckAsync(UserId, RequestTable, Request, CancellationToken.None)).Should().Be(NotificationRecipientDecision.Refused);
        (await access.CheckAsync(UserId, RequestTable, Request, CancellationToken.None)).Should().Be(NotificationRecipientDecision.Refused);
        rig.AccessLog.Should().ContainSingle().Which.Should().Contain("recipient_cannot_read");
        rig.ProbeAsked.Should().ContainSingle("the answer is kept for both");
    }

    // ── 2. No Access ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063f condition 2 (must fire): the No Access guard answering Walled, or Unverifiable, on the request or on a document's governing matter gives Status")]
    [InlineData(RequestTable, SecureShareWallOutcome.Walled)]
    [InlineData(MatterTable, SecureShareWallOutcome.Walled)]
    [InlineData(RequestTable, SecureShareWallOutcome.Unverifiable)]
    [InlineData(MatterTable, SecureShareWallOutcome.Unverifiable)]
    public async Task NoAccessGuard_WalledOrUnverifiable_IsStatus(string rootTable, SecureShareWallOutcome outcome)
    {
        var rig = new Rig();
        rig.Walls[(rootTable, rootTable == MatterTable ? Matter : Request)] = outcome;

        (await rig.Resolve()).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.ReasonLogged.Should().Contain(outcome == SecureShareWallOutcome.Walled ? "subject_refused" : "subject_unverified");
    }

    [Theory(DisplayName = "063f condition 2 fault (must fire): a guard that throws or never answers, or a document whose governing records cannot be resolved, gives Status")]
    [InlineData("guard-throws")]
    [InlineData("guard-hangs")]
    [InlineData("ancestors-unresolvable")]
    public async Task NoAccessFault_IsStatus(string fault)
    {
        var rig = new Rig { WallFault = fault, AncestorsFail = fault == "ancestors-unresolvable" };

        (await rig.Resolve().WaitAsync(TimeSpan.FromSeconds(15)))
            .Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.ReasonLogged.Should().Contain(fault == "guard-hangs" ? "scope_check_failed" : "subject_unverified");
    }

    // ── 3. enabled, and the external rule ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063f condition 3 (must fire): a disabled user (or an unreadable flag) is named NOBODY; no record question is asked")]
    [InlineData(true)]
    [InlineData(null)]
    public async Task DisabledUser_IsNone(bool? disabled)
    {
        var rig = new Rig { Disabled = disabled };

        (await rig.Resolve()).Should().Be(RunOnBehalfOfDecision.None);
        rig.ProbeAsked.Should().BeEmpty();
        rig.WallAsked.Should().BeEmpty();
    }

    [Theory(DisplayName = "063f condition 3 (must fire): a flagged-external user gives Status when the external predicate hides (a Restricted root) or cannot decide a document or the request")]
    [InlineData(DocumentTable, "hidden")]
    [InlineData(RequestTable, "hidden")]
    [InlineData(DocumentTable, "undecided")]
    public async Task ExternalUser_HiddenOrUndecided_IsStatus(string table, string verdict)
    {
        var rig = new Rig { External = true };
        rig.Visibility.Set(
            table, table == RequestTable ? Request : DocumentB,
            verdict == "hidden" ? ExternalVisibilityVerdict.Hidden : ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.RootRestricted);

        (await rig.Resolve()).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.Visibility.Calls.Should().NotBeEmpty("a flagged-external user is asked the stricter rule");
    }

    [Fact(DisplayName = "063f condition 3: the external rule only narrows: a flagged-external user who passes 1 and 2 and sees every subject is Full, as an internal user is")]
    public async Task ExternalUser_AllVisible_IsFull()
    {
        var rig = new Rig { External = true };
        (await rig.Resolve()).Scope.Should().Be(RunOnBehalfOfScope.Full);
        rig.Visibility.Calls.Should().HaveCount(3);
    }

    [Theory(DisplayName = "063f condition 3 fault (must fire): an unreadable sprk_isexternal, or an external predicate that throws or answers faulted, gives Status")]
    [InlineData("isexternal-throws")]
    [InlineData("visibility-throws")]
    [InlineData("visibility-faulted")]
    public async Task ExternalFault_IsStatus(string fault)
    {
        var rig = new Rig { External = true, ExternalReadThrows = fault == "isexternal-throws" };
        rig.Visibility.Throws = fault == "visibility-throws" ? new InvalidOperationException("SECRET-063f visibility") : null;
        rig.Visibility.Faulted = fault == "visibility-faulted";

        (await rig.Resolve()).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        rig.ReasonLogged.Should().Contain("subject_unverified");
    }

    // ── The shared No Access step alone (uac-r2 F3): the REAL NotificationRecipientAccess.CheckNoAccessAsync ──────────────────────

    [Theory(DisplayName = "063f F3 (must fire): the real CheckNoAccessAsync answers Refused for a Walled root and Unverified for an Unverifiable one, on the request itself or on a document's governing matter")]
    [InlineData(RequestTable, SecureShareWallOutcome.Walled, NotificationRecipientDecision.Refused)]
    [InlineData(MatterTable, SecureShareWallOutcome.Walled, NotificationRecipientDecision.Refused)]
    [InlineData(RequestTable, SecureShareWallOutcome.Unverifiable, NotificationRecipientDecision.Unverified)]
    [InlineData(MatterTable, SecureShareWallOutcome.Unverifiable, NotificationRecipientDecision.Unverified)]
    public async Task CheckNoAccess_WalledOrUnverifiable(string rootTable, SecureShareWallOutcome outcome, NotificationRecipientDecision expected)
    {
        var rig = new Rig();
        rig.Walls[(rootTable, rootTable == MatterTable ? Matter : Request)] = outcome;
        var (table, id) = rootTable == MatterTable ? (DocumentTable, DocumentA) : (RequestTable, Request);

        (await rig.Access().CheckNoAccessAsync(UserId, table, id, CancellationToken.None)).Should().Be(expected);
        rig.WallAsked.Should().Contain((rootTable, rootTable == MatterTable ? Matter : Request, UserId));
        NeverAskedTheOtherSteps(rig);
    }

    [Theory(DisplayName = "063f F3 (must fire): the real CheckNoAccessAsync answers Unverified when the governing records cannot be resolved, the table is unclassified, the guard throws, or the id or table is empty")]
    [InlineData("ancestors-unresolvable")]
    [InlineData("unclassified-table")]
    [InlineData("guard-throws")]
    [InlineData("empty-id")]
    [InlineData("empty-table")]
    [InlineData("null-table")]
    [InlineData("empty-user")]
    public async Task CheckNoAccess_Unverified(string fault)
    {
        var rig = new Rig { AncestorsFail = fault == "ancestors-unresolvable", WallFault = fault == "guard-throws" ? "guard-throws" : null };
        var (user, table, id) = fault switch
        {
            "unclassified-table" => (UserId, "sprk_nosuchtable", DocumentA),
            "empty-id" => (UserId, DocumentTable, Guid.Empty),
            "empty-table" => (UserId, " ", DocumentA),
            "null-table" => (UserId, (string?)null, DocumentA),
            "empty-user" => (Guid.Empty, DocumentTable, DocumentA),
            _ => (UserId, DocumentTable, DocumentA),
        };

        (await rig.Access().CheckNoAccessAsync(user, table, id, CancellationToken.None))
            .Should().Be(NotificationRecipientDecision.Unverified);
        NeverAskedTheOtherSteps(rig);
    }

    [Fact(DisplayName = "063f F3 (must fire): the real CheckNoAccessAsync answers Allowed when no list walls the user (the request; a document under its matter) and when a record is filed under nothing; it never asks the rights probe or the external rule")]
    public async Task CheckNoAccess_Allowed_AndAsksNothingElse()
    {
        var rig = new Rig { External = true };
        var access = rig.Access();

        (await access.CheckNoAccessAsync(UserId, RequestTable, Request, CancellationToken.None)).Should().Be(NotificationRecipientDecision.Allowed);
        (await access.CheckNoAccessAsync(UserId, DocumentTable, DocumentB, CancellationToken.None)).Should().Be(NotificationRecipientDecision.Allowed);
        rig.WallAsked.Should().Contain((RequestTable, Request, UserId)).And.Contain((MatterTable, Matter, UserId));

        var unfiled = new Rig { External = true, NoAncestors = true };
        (await unfiled.Access().CheckNoAccessAsync(UserId, DocumentTable, DocumentA, CancellationToken.None))
            .Should().Be(NotificationRecipientDecision.Allowed);
        unfiled.WallAsked.Should().BeEmpty("a document filed under nothing has no governing root to ask");

        NeverAskedTheOtherSteps(rig);
        NeverAskedTheOtherSteps(unfiled);
    }

    private static void NeverAskedTheOtherSteps(Rig rig)
    {
        rig.ProbeAsked.Should().BeEmpty("CheckNoAccessAsync is step 2 alone: Dataverse's rights are not asked");
        rig.ExternalAsked.Should().Be(0, "nor is the sprk_isexternal read");
        rig.Visibility.Calls.Should().BeEmpty("nor the external visibility predicate");
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Guid Pick(string where) => where switch
    {
        "request" => Request,
        "document-a" => DocumentA,
        _ => DocumentB,
    };

    private sealed class Rig
    {
        public bool? Disabled { get; init; } = false;

        public Dictionary<Guid, AccessRights> Rights { get; } = new();

        public string? ProbeFault { get; init; }

        public Dictionary<(string Table, Guid Id), SecureShareWallOutcome> Walls { get; } = new();

        public string? WallFault { get; init; }

        public bool AncestorsFail { get; init; }

        public bool NoAncestors { get; init; }

        private int _externalAsked;

        /// <summary>How many times the sprk_isexternal read (the external rule's first step) was asked.</summary>
        public int ExternalAsked => Volatile.Read(ref _externalAsked);

        public bool External { get; init; }

        public bool ExternalReadThrows { get; init; }

        public ExternalVisibilitySeamStub Visibility { get; } = new();

        public List<(Guid User, string EntitySet, Guid Id)> ProbeAsked { get; } = new();

        public List<(string Table, Guid Id, Guid User)> WallAsked { get; } = new();

        public List<string> Log { get; } = new();

        /// <summary>What the evaluator itself logged.</summary>
        public List<string> AccessLog { get; } = new();

        public string ReasonLogged => string.Join("\n", Log);

        public Task<RunOnBehalfOfDecision> Resolve()
        {
            var user = new Entity("systemuser", UserId) { ["accessmode"] = new OptionSetValue(0) };
            if (Disabled is { } disabled)
            {
                user["isdisabled"] = disabled;
            }

            var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EntityCollection([user]));

            var resolver = new RunOnBehalfOfResolver(dataverse.Object, Access(), new ListLogger<RunOnBehalfOfResolver>(Log));
            return resolver.ResolveAsync(RunId, new EntityReference("systemuser", UserId), Subject, CancellationToken.None);
        }

        /// <summary>The REAL evaluator over this rig's boundaries (probe, guard seam, ancestors, identity, external predicate).</summary>
        public NotificationRecipientAccess Access()
        {
            var entities = new Mock<IGenericEntityService>(MockBehavior.Loose);
            entities.Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) => table + "s");

            var probe = new Mock<CallerRecordAccessProbe>(
                new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
            probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(
                    It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid principal, string entitySet, Guid id, CancellationToken _) =>
                {
                    ProbeAsked.Add((principal, entitySet, id));
                    return ProbeFault switch
                    {
                        "unanswered" => Task.FromResult<AccessRights?>(null),
                        "throws" => Task.FromException<AccessRights?>(new InvalidOperationException("SECRET-063f probe")),
                        "hangs" => new TaskCompletionSource<AccessRights?>().Task,
                        _ => Task.FromResult<AccessRights?>(Rights.TryGetValue(id, out var r) ? r : AccessRights.Read | AccessRights.Write),
                    };
                });

            // The real resolver: the request is a core record (its own root); each document is filed under the matter.
            var ancestors = AncestorsFail
                ? CoreAncestorResolverFixtures.Failing()
                : NoAncestors
                    ? CoreAncestorResolverFixtures.Inert()
                    : CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter));

            var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Interlocked.Increment(ref _externalAsked))
                .Returns(() => ExternalReadThrows
                    ? Task.FromException<bool>(new InvalidOperationException("SECRET-063f isexternal"))
                    : Task.FromResult(External));

            var access = new Mock<NotificationRecipientAccess>(
                probe.Object, null!, ancestors, identities.Object, Visibility.Seam, Mock.Of<IDirectThreadAccessService>(), entities.Object,
                new ListLogger<NotificationRecipientAccess>(AccessLog))
            {
                CallBase = true,
            };
            access.Setup(a => a.WallAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, Guid who, CancellationToken _) =>
                {
                    WallAsked.Add((table, id, who));
                    return WallFault switch
                    {
                        "guard-throws" => Task.FromException<SecureShareWallDecision>(new InvalidOperationException("SECRET-063f guard")),
                        "guard-hangs" => new TaskCompletionSource<SecureShareWallDecision>().Task,
                        _ => Task.FromResult(new SecureShareWallDecision(
                            Walls.TryGetValue((table, id), out var outcome) ? outcome : SecureShareWallOutcome.NotSecure,
                            Array.Empty<Guid>(),
                            Walls.TryGetValue((table, id), out var o) && o == SecureShareWallOutcome.Unverifiable ? "deny_list_unreadable" : null)),
                    };
                });

            return access.Object;
        }
    }

    private sealed class ListLogger<T>(List<string> entries) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (entries)
            {
                entries.Add(formatter(state, exception));
            }
        }
    }
}
