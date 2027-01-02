// spaarke-ai-platform-consolidation-r1 task 063f (FR-24a, FR-15; design notes/task-063-design.md §3.2 as overridden by §8 item 2; uac-r2's
// binding of 2026-12-10 in notes/task-062-notes.md): RunOnBehalfOfResolver decides, at a run's START, who may be named as acting on behalf
// of (an enabled, interactive systemuser; a team or an application user never) and with which read scope (Full only when the BFF's
// per-person record evaluator, asked AS that user, allows the subject record and every subject document; anything else Status).
//
// WHAT IS REAL: RunOnBehalfOfResolver, InternalShareEndpoints.ClassifyEligibility (the one eligibility rule).
// SUBSTITUTED at the boundaries only: the app-only Dataverse seam (the systemuser read), and NotificationRecipientAccess.CheckReadAsync (the
// evaluator's answer per record; its own composition, Dataverse's answer plus the No Access wall plus external visibility, is pinned by
// NotificationRecipientAccessTests).
// KEEP path: auth (who a run may name, and how much they may read).

using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>Task 063f: the start-time on-behalf-of decision (who, and which scope).</summary>
public sealed class RunOnBehalfOfResolverTests
{
    private static readonly Guid UserId = Guid.Parse("5a5e063f-0000-4000-8000-000000000001");
    private static readonly Guid RunId = Guid.Parse("6a5e063f-0000-4000-8000-000000000001");
    private static readonly Guid Request = Guid.Parse("7a5e063f-0000-4000-8000-0000000000a0");
    private static readonly Guid DocumentA = Guid.Parse("7a5e063f-0000-4000-8000-00000000000a");
    private static readonly Guid DocumentB = Guid.Parse("7a5e063f-0000-4000-8000-00000000000b");

    private static readonly RunOnBehalfOfSubject IntakeSubject =
        new(new PlaybookRunRegarding("sprk_servicerequest", Request), [DocumentA, DocumentB]);

    // ── Who ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f full: an enabled person the evaluator allows on the request and every document is named at Full; each record is asked AS that user")]
    public async Task EligiblePerson_AllAllowed_IsFull()
    {
        var world = new World();

        var decision = await world.Resolve(IntakeSubject);

        decision.Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Full));
        world.Asked.Should().Equal(
            (UserId, "sprk_servicerequest", Request), (UserId, "sprk_document", DocumentA), (UserId, "sprk_document", DocumentB));
        world.UserReads.Should().ContainSingle().Which.ColumnSet.Columns.Should().BeEquivalentTo("isdisabled", "accessmode", "applicationid");
    }

    [Theory(DisplayName = "063f who: an application user, a disabled user (or an unreadable flag), or a non-person access mode is named NOBODY, and the evaluator is never asked")]
    [InlineData("application-user")]
    [InlineData("disabled")]
    [InlineData("disabled-unreadable")]
    [InlineData("non-interactive")]
    [InlineData("support-user")]
    [InlineData("delegated-admin")]
    [InlineData("access-mode-unreadable")]
    public async Task IneligibleUser_IsNone(string kind)
    {
        var world = new World();
        world.User = kind switch
        {
            "application-user" => User(applicationId: Guid.NewGuid()),
            "disabled" => User(disabled: true),
            "disabled-unreadable" => User(disabled: null),
            "non-interactive" => User(accessMode: 4),
            "support-user" => User(accessMode: 3),
            "delegated-admin" => User(accessMode: 5),
            _ => User(accessMode: null),
        };

        (await world.Resolve(IntakeSubject)).Should().Be(RunOnBehalfOfDecision.None);
        world.Asked.Should().BeEmpty("nobody is named, so no scope is checked");
    }

    [Theory(DisplayName = "063f who: an enabled person in access mode Read-Write, Administrative or Read is eligible (the one share-eligibility rule)")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PersonAccessModes_AreEligible(int accessMode)
    {
        var world = new World { User = User(accessMode: accessMode) };
        (await world.Resolve(IntakeSubject)).UserId.Should().Be(UserId);
    }

    [Fact(DisplayName = "063f who: a TEAM owner names nobody, with no systemuser read and no evaluator call")]
    public async Task TeamOwner_IsNone()
    {
        var world = new World();

        var decision = await world.Resolver().ResolveAsync(RunId, new EntityReference("team", UserId), IntakeSubject, CancellationToken.None);

        decision.Should().Be(RunOnBehalfOfDecision.None);
        world.UserReads.Should().BeEmpty();
        world.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "063f who: no principal, an empty id, or a user that is not there names nobody")]
    public async Task MissingPrincipal_IsNone()
    {
        var world = new World();
        (await world.Resolver().ResolveAsync(RunId, null, IntakeSubject, CancellationToken.None)).Should().Be(RunOnBehalfOfDecision.None);
        (await world.Resolver().ResolveAsync(RunId, new EntityReference("systemuser", Guid.Empty), IntakeSubject, CancellationToken.None))
            .Should().Be(RunOnBehalfOfDecision.None);

        world.User = null;
        (await world.Resolve(IntakeSubject)).Should().Be(RunOnBehalfOfDecision.None);
        world.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "063f who: a systemuser read that throws, or never answers (ignoring its token), names nobody within the 3 s budget; the log has codes only")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserReadFault_IsNone(bool hang)
    {
        var world = new World { UserReadFault = hang ? World.Fault.Hang : World.Fault.Throw };

        var decision = await world.Resolve(IntakeSubject).WaitAsync(TimeSpan.FromSeconds(15));

        decision.Should().Be(RunOnBehalfOfDecision.None);
        world.Asked.Should().BeEmpty();
        world.Log.Should().ContainSingle().Which.Should().Contain(RunOnBehalfOfResolver.NoneOutcome).And.Contain("user_read_failed")
            .And.Contain(hang ? "TimeoutException" : nameof(InvalidOperationException));
        world.Log.Single().Should().NotContain(UserId.ToString("D")).And.NotContain("SECRET");
    }

    // ── Scope ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063f scope: an evaluator veto (Refused: No Access wall, Restricted for a flagged-external user, no Read) or an unverifiable answer on ANY subject gives Status; the person is still named")]
    [InlineData("request", NotificationRecipientDecision.Refused)]
    [InlineData("document-b", NotificationRecipientDecision.Refused)]
    [InlineData("document-a", NotificationRecipientDecision.Unverified)]
    public async Task EvaluatorVeto_IsStatus(string where, NotificationRecipientDecision answer)
    {
        var world = new World();
        world.Answers[where switch { "request" => Request, "document-a" => DocumentA, _ => DocumentB }] = answer;

        (await world.Resolve(IntakeSubject)).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        world.Log.Should().ContainSingle().Which.Should().Contain(RunOnBehalfOfResolver.StatusScopeOutcome)
            .And.Contain(answer == NotificationRecipientDecision.Refused ? "subject_refused" : "subject_unverified");
    }

    [Theory(DisplayName = "063f scope: an evaluator that throws, or never answers, gives Status within the 3 s budget (never Full by default)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EvaluatorFault_IsStatus(bool hang)
    {
        var world = new World { EvaluatorFault = hang ? World.Fault.Hang : World.Fault.Throw };

        var decision = await world.Resolve(IntakeSubject).WaitAsync(TimeSpan.FromSeconds(15));

        decision.Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        world.Log.Should().ContainSingle().Which.Should().Contain("scope_check_failed")
            .And.Contain(hang ? "TimeoutException" : nameof(InvalidOperationException)).And.NotContain("SECRET");
    }

    [Fact(DisplayName = "063f scope: the request alone, or the documents alone, decide when the other is absent; a run with no subject at all is Status")]
    public async Task SubjectShapes()
    {
        var world = new World();
        (await world.Resolve(new RunOnBehalfOfSubject(new PlaybookRunRegarding("sprk_servicerequest", Request), [])))
            .Scope.Should().Be(RunOnBehalfOfScope.Full);
        (await world.Resolve(new RunOnBehalfOfSubject(null, [DocumentA, DocumentA, Guid.Empty]))).Scope.Should().Be(RunOnBehalfOfScope.Full);
        world.Asked.Count(a => a.Id == DocumentA).Should().Be(1, "a repeated document is asked once and an empty id never");
        world.Asked.Should().NotContain(a => a.Id == Guid.Empty);

        world.Asked.Clear();
        (await world.Resolve(new RunOnBehalfOfSubject(null, []))).Should().Be(new RunOnBehalfOfDecision(UserId, RunOnBehalfOfScope.Status));
        world.Asked.Should().BeEmpty();
    }

    // ── Spoofed input ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f spoof: the resolver takes only a server-recorded principal and the run's subject; no parameter or member can carry a requested user or scope, and it assigns no OnBehalfOf")]
    public void NoRequestPathCanSetTheUserOrTheScope()
    {
        var resolve = typeof(RunOnBehalfOfResolver).GetMethod(nameof(RunOnBehalfOfResolver.ResolveAsync))!;
        resolve.GetParameters().Select(p => p.ParameterType).Should().Equal(
            typeof(Guid), typeof(EntityReference), typeof(RunOnBehalfOfSubject), typeof(CancellationToken));
        typeof(RunOnBehalfOfSubject).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(
            nameof(RunOnBehalfOfSubject.Record), nameof(RunOnBehalfOfSubject.DocumentIds));
        typeof(RunOnBehalfOfResolver).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.Name).Should().Equal(nameof(RunOnBehalfOfResolver.ResolveAsync));
        typeof(RunOnBehalfOfDecision).GetProperties().Select(p => p.Name).Should().NotContain("OnBehalfOf", "it returns a value; the producer assigns");
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Entity User(bool? disabled = false, int? accessMode = 0, Guid? applicationId = null)
    {
        var user = new Entity("systemuser", UserId);
        if (disabled is { } d)
        {
            user["isdisabled"] = d;
        }

        if (accessMode is { } mode)
        {
            user["accessmode"] = new OptionSetValue(mode);
        }

        if (applicationId is { } app)
        {
            user["applicationid"] = app;
        }

        return user;
    }

    private sealed class World
    {
        public enum Fault
        {
            None,
            Throw,
            Hang,
        }

        public Entity? User { get; set; } = RunOnBehalfOfResolverTests.User();

        public Fault UserReadFault { get; init; }

        public Fault EvaluatorFault { get; init; }

        public Dictionary<Guid, NotificationRecipientDecision> Answers { get; } = new();

        public List<(Guid User, string Table, Guid Id)> Asked { get; } = new();

        public List<QueryExpression> UserReads { get; } = new();

        public List<string> Log { get; } = new();

        public RunOnBehalfOfResolver Resolver()
        {
            var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    UserReads.Add(query);
                    query.EntityName.Should().Be("systemuser");
                    query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "systemuserid" && Equals(c.Values[0], UserId));
                    return UserReadFault switch
                    {
                        Fault.Throw => Task.FromException<EntityCollection>(new InvalidOperationException("SECRET-063f user read")),
                        Fault.Hang => new TaskCompletionSource<EntityCollection>().Task,
                        _ => Task.FromResult(new EntityCollection(User is null ? [] : [User])),
                    };
                });

            var access = new Mock<NotificationRecipientAccess>(MockBehavior.Strict, null!, null!, null!, null!, null!, null!, null!, null!);
            access.Setup(a => a.CheckReadAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid user, string? table, Guid id, CancellationToken _) =>
                {
                    Asked.Add((user, table!, id));
                    return EvaluatorFault switch
                    {
                        Fault.Throw => Task.FromException<(NotificationRecipientDecision, string)>(new InvalidOperationException("SECRET-063f evaluator")),
                        Fault.Hang => new TaskCompletionSource<(NotificationRecipientDecision, string)>().Task,
                        _ => Task.FromResult((Answers.TryGetValue(id, out var answer) ? answer : NotificationRecipientDecision.Allowed, "test_reason")),
                    };
                });

            return new RunOnBehalfOfResolver(dataverse.Object, access.Object, new ListLogger(Log));
        }

        public Task<RunOnBehalfOfDecision> Resolve(RunOnBehalfOfSubject subject) =>
            Resolver().ResolveAsync(RunId, new EntityReference("systemuser", UserId), subject, CancellationToken.None);
    }

    private sealed class ListLogger(List<string> entries) : ILogger<RunOnBehalfOfResolver>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (entries)
            {
                entries.Add(formatter(state, exception) + " " + exception);
            }
        }
    }
}
