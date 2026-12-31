using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// Unit tests for the decision action executors (task 044; spec FR-52, FR-61; D-18, D-19, D-27, D-54, D-55).
/// </summary>
/// <remarks>
/// <para>Maintain-class (ADR-038, <c>tests/unit/domain/**</c>): the executors are pure orchestration over narrow seams — the
/// caller-rights probe, the caller-identity Dataverse client, the writer's SDK service and <see cref="DecisionRouteCores"/>
/// (the adapter over the shipped event, child-record and communications cores, which have their own suites). What these
/// pin is the contract: <b>refuse before writing</b>, <b>exactly its write</b>, <b>the written ids come back</b>, and
/// <b>nothing ever names <c>sprk_finalduedate</c></b>. The live proof as a low-privilege user is NOT in this file (see the task 044 notes: it
/// is blocked on role grants and a low-privilege token).</para>
/// </remarks>
public class DecisionActionExecutorsTests
{
    private static readonly Guid SignalId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid MatterId = Guid.Parse("22222222-0000-0000-0000-000000000001");
    private static readonly Guid BudgetId = Guid.Parse("33333333-0000-0000-0000-000000000001");
    private static readonly Guid OtherMatterId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid CallerUserId = Guid.Parse("44444444-0000-0000-0000-000000000001");
    private static readonly Guid ItemId = Guid.Parse("55555555-0000-0000-0000-000000000001");
    private static readonly Guid ContactId = Guid.Parse("66666666-0000-0000-0000-000000000001");
    private static readonly Guid FirmId = Guid.Parse("77777777-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------------------------------------------------------
    // Fakes
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The caller-identity client: scripted GETs, recorded PATCHes. Anything unscripted is a 404.</summary>
    private sealed class FakeUserClient : IDataverseUserClient
    {
        private readonly List<(string Prefix, DataverseUserResponse Response)> _gets = new();
        public List<string> Gets { get; } = new();
        public List<(string Path, string Body)> Patches { get; } = new();
        public int PatchStatus { get; set; } = 204;
        public Exception? PatchThrows { get; set; }

        /// <summary>Task 240: every GET throws this (a read that timed out or faulted).</summary>
        public Exception? GetThrows { get; set; }

        /// <summary>The status a read with no prepared answer gets.</summary>
        public int GetMissStatus { get; set; } = 404;

        public FakeUserClient OnGet(string prefix, object body)
        {
            _gets.Add((prefix, DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body))));
            return this;
        }

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Gets.Add(relativePath);
            if (GetThrows is not null) throw GetThrows;
            var hit = _gets.FirstOrDefault(g => relativePath.StartsWith(g.Prefix, StringComparison.Ordinal));
            return Task.FromResult(hit.Prefix is null ? DataverseUserResponse.Fail(GetMissStatus, "not_found", "no") : hit.Response);
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
        {
            Patches.Add((relativePath, jsonBody));
            if (PatchThrows is not null) throw PatchThrows;
            return Task.FromResult(PatchStatus is >= 200 and < 300
                ? DataverseUserResponse.Ok(PatchStatus, null)
                : DataverseUserResponse.Fail(PatchStatus, "denied", "no"));
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An executor posted through the user client.");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An executor posted through the user client.");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An executor deleted through the user client.");
    }

    /// <summary>The probe: reports <paramref name="rights"/> on every record.</summary>
    /// <remarks><paramref name="notAnswered"/> (#5004): the entity set, <see cref="PrivilegeQuestion"/> or <see cref="IdentityQuestion"/>, whose question gets no answer.</remarks>
    private static Mock<CallerRecordAccessProbe> Probe(
        AccessRights rights, Guid? userId = null, bool createPrivilege = true, Func<string, AccessRights>? bySet = null, string? notAnswered = null)
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!)
        { CallBase = false };
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns<string?, string, Guid, CancellationToken>((_, set, _, _) => Task.FromResult(bySet is null ? rights : bySet(set)));
        probe.Setup(p => p.GetCallerSystemUserIdAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(userId ?? CallerUserId);
        probe.Setup(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(createPrivilege);
        // #5028: the three-state form of the caller's identity; the plain question's null is "nobody" here.
        probe.Setup(p => p.GetCallerIdentityAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string? token, CancellationToken ct) => notAnswered == IdentityQuestion ? CallerIdentityAnswer.NotAnswered
                : await probe.Object.GetCallerSystemUserIdAsync(token, ct) is { } id ? CallerIdentityAnswer.Known(id) : CallerIdentityAnswer.Nobody);
        // The forms the executors ask; each answers from the plain question above, so a test that counts or overrides those still decides.
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(
                It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(async (string? token, string set, Guid id, CancellationToken ct) =>
                set == notAnswered ? (AccessRights?)null : await probe.Object.GetCallerRightsAsync(token, set, id, ct));
        probe.Setup(p => p.CallerPrivilegeAnswerAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string? token, string privilege, CancellationToken ct) =>
                notAnswered == PrivilegeQuestion ? CallerPrivilegeAnswer.Faulted
                : await probe.Object.CallerHoldsPrivilegeAsync(token, privilege, ct) ? CallerPrivilegeAnswer.Held : CallerPrivilegeAnswer.NotHeld);
        return probe;
    }

    private const string PrivilegeQuestion = "(privilege)";

    /// <summary>#5028: "who is the caller", as the unanswered question.</summary>
    private const string IdentityQuestion = "(identity)";
    private const AccessRights CanWrite = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;
    private const AccessRights CanCreate = AccessRights.Read | AccessRights.AppendTo;
    private const AccessRights ReadOnly = AccessRights.Read;

    /// <summary>The ownership resolver: answers <paramref name="team"/> for every child of a budget and matter.</summary>
    private static Mock<IRecordOwnershipResolver> Owner(Guid? team = null, bool secure = false, bool refuse = false)
    {
        var owner = new Mock<IRecordOwnershipResolver>();
        owner.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(refuse
                ? new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "no_owner", "No owner team.")
                : new RecordOwnerResolution(RecordOwnerOutcome.Owned, team ?? MatterTeam, null, null) { IsSecureOwner = secure });
        return owner;
    }

    private static readonly Guid MatterTeam = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");
    private static readonly Guid SecureTeam = Guid.Parse("eeeeeeee-0000-0000-0000-000000000002");

    /// <summary>A caller-identity client whose event reads answer "Open" (the open-work gate passes).</summary>
    private static FakeUserClient OpenEventUser() =>
        new FakeUserClient().OnGet("sprk_events(", new Dictionary<string, object?> { ["statuscode"] = 659490001 });

    private sealed class WriterHarness
    {
        public Mock<IOrganizationServiceAsync2> Org { get; } = new();
        public List<Entity> Created { get; } = new();

        /// <summary>Every create the executor SENT, including ones the fake then failed.</summary>
        public List<Entity> Attempted { get; } = new();

        /// <summary>The id the executor chose for the revision (it is supplied on the create, so it is known even when the create fails).</summary>
        public Guid RevisionId => Attempted.Single().Id;

        public bool Throw { get; set; }
        public Exception? ThrowWith { get; set; }

        public OntologyWriterDataverseClient Build()
        {
            Org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns<Entity, CancellationToken>((e, _) =>
                {
                    Attempted.Add(e);
                    if (ThrowWith is not null) throw ThrowWith;
                    if (Throw) throw new InvalidOperationException("writer refused");
                    Created.Add(e);
                    return Task.FromResult(e.Id);
                });
            return new OntologyWriterDataverseClient(() => Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance);
        }
    }

    private static DecisionActionRequest Request(
        Dictionary<string, string?> parameters,
        DecisionRecordRef? subject = null,
        DecisionCoreRecord? core = null,
        Guid? matter = null) =>
        new(CallerRequest(), SignalId, subject, core, matter ?? MatterId, parameters);

    /// <summary>A request with a caller token: without one the rights checks refuse before they ask (#5004).</summary>
    private static DefaultHttpContext CallerRequest()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = "Bearer caller-token";
        return http;
    }

    private static Mock<DecisionRouteCores> Cores() => new() { CallBase = false };

    private static RouteReply Reply(int status, string? reason = null, string? detail = null, object? body = null) =>
        new(status, body is null ? null : JsonSerializer.SerializeToElement(body), reason, detail);

    // ---------------------------------------------------------------------------------------------------------------
    // revise-budget (D-18, D-55)
    // ---------------------------------------------------------------------------------------------------------------

    private static FakeUserClient BudgetUser(Guid matter, decimal current = 100_000m) =>
        new FakeUserClient().OnGet("sprk_budgets(", new Dictionary<string, object?>
        {
            ["sprk_totalbudget"] = current,
            ["_sprk_matter_value"] = matter.ToString("D"),
        });

    private static Dictionary<string, string?> ReviseParams(string amount = "125000.50") => new()
    {
        ["budget"] = BudgetId.ToString("D"),
        ["amount"] = amount,
        ["reason"] = "Scope grew after the second amendment",
    };

    [Fact]
    public async Task ReviseBudget_CallerCanWriteBudget_WriterCreatesTheRevision_AndTheUserWritesTheAmount()
    {
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        writer.Created.Should().ContainSingle();
        var revision = writer.Created[0];
        revision.LogicalName.Should().Be("sprk_budgetrevision");
        revision.GetAttributeValue<EntityReference>("sprk_budget").Id.Should().Be(BudgetId);
        revision.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(MatterId);
        revision.GetAttributeValue<DateTime>("sprk_revisedon").Should().Be(Now.UtcDateTime);
        revision.GetAttributeValue<Money>("sprk_newamount").Value.Should().Be(125000.50m);
        revision.GetAttributeValue<Money>("sprk_prioramount").Value.Should().Be(100_000m);
        revision.GetAttributeValue<EntityReference>("sprk_revisedby").Id.Should().Be(CallerUserId);

        // D-55: the amount is the SIGNED-IN USER's write, on sprk_budget, through the caller-identity client.
        user.Patches.Should().ContainSingle();
        user.Patches[0].Path.Should().Be($"sprk_budgets({BudgetId:D})");
        JsonDocument.Parse(user.Patches[0].Body).RootElement.GetProperty("sprk_totalbudget").GetDecimal().Should().Be(125000.50m);

        // The writer never writes sprk_budget: it was asked to create exactly the revision and nothing else.
        writer.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        writer.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);

        outcome.Written.Should().Equal(
            new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application },
            new DecisionRecordRef("sprk_budget", BudgetId) { Writer = DecisionRefWriter.Caller });
    }

    /// <summary>An ownership resolver that records the context it was asked about and answers as the real one does for a
    /// requester given by systemuserid: the owner team, with <c>CreatedByPerson</c> = that user (ontology task 147).</summary>
    private static Mock<IRecordOwnershipResolver> OwnerThatRecordsTheRequester(Action<RecordOwnershipContext> capture)
    {
        var owner = new Mock<IRecordOwnershipResolver>();
        owner.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext context, CancellationToken _) =>
            {
                capture(context);
                return new RecordOwnerResolution(RecordOwnerOutcome.Owned, MatterTeam, null, null)
                {
                    CreatedByPerson = context.RequestedBy?.SystemUserId,
                };
            });
        return owner;
    }

    [Fact]
    public async Task ReviseBudget_RecordsTheActingUserAsTheCreatorPerson_D135()
    {
        RecordOwnershipContext? asked = null;
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(),
            OwnerThatRecordsTheRequester(c => asked = c).Object, new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        asked.Should().NotBeNull();
        asked!.RequestedBy.Should().NotBeNull("the person whose decision commit caused the revision is the requester");
        asked.RequestedBy!.SystemUserId.Should().Be(CallerUserId);

        var revision = writer.Created.Should().ContainSingle().Which;
        revision.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(MatterTeam, "the person decides nothing about the owner");
        var person = revision.GetAttributeValue<EntityReference>("sprk_createdbyperson");
        person.Should().NotBeNull("sprk_budgetrevision is a stamped child table, so ApplyTo writes the creator person");
        person.LogicalName.Should().Be("systemuser");
        person.Id.Should().Be(CallerUserId);
    }

    [Fact]
    public async Task ReviseBudget_AsksAboutTheRevisionInItsTablesPrimaryOrder_TheBudgetFirst()
    {
        // UAC task 194b R3b-2: sprk_budgetrevision's primary order is its budget, then its matter — the order the reconciler
        // asks the written revision in; never the matter named first.
        var questions = new List<RecordOwnershipContext>();
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(),
            OwnerThatRecordsTheRequester(questions.Add).Object, new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var asked = questions.Should().ContainSingle("the plan asks once, before anything is written").Subject;
        asked.TargetEntityLogicalName.Should().Be("sprk_budget");
        asked.TargetRecordId.Should().Be(BudgetId);
        asked.Parents.Should().Equal(new RecordOwnershipParent("sprk_budget", BudgetId), new RecordOwnershipParent("sprk_matter", MatterId));
        asked.Parents.Should().Equal(RecordOwnershipContext.OrderedParentsOf(writer.Created.Single()),
            "the writer asks exactly the question the reconciler asks about the written revision");
    }

    [Fact]
    public async Task ReviseBudget_WhenTheOwnerDecisionNamesNoPerson_RecordsNoPerson_AndStillCreatesOwnedByTheTeam()
    {
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var revision = writer.Created.Should().ContainSingle().Which;
        revision.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(MatterTeam);
        revision.Contains("sprk_createdbyperson").Should().BeFalse("a requester the resolver could not name records nobody (no throw)");
    }

    [Fact]
    public async Task ReviseBudget_WhenTheCallerHasNoDataverseUser_RefusesBeforeAnyWrite_AndAsksNoOwner()
    {
        var probe = Probe(CanWrite);
        probe.Setup(p => p.GetCallerSystemUserIdAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness();
        var owner = Owner();
        var executor = new ReviseBudgetExecutor(probe.Object, user, writer.Build(), owner.Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.CallerUnresolved);
        writer.Created.Should().BeEmpty();
        user.Patches.Should().BeEmpty();
        owner.Verify(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReviseBudget_CallerWithoutWriteOnTheBudget_WritesNothing_AndRefuses()
    {
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(ReadOnly).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        outcome.Written.Should().BeEmpty();
        writer.Created.Should().BeEmpty("a refused revise must not create the revision");
        user.Patches.Should().BeEmpty();
        user.Gets.Should().BeEmpty("the caller's right is asked before anything about the budget is read");
    }

    [Fact]
    public async Task ReviseBudget_BudgetOfAnotherMatter_WritesNothing()
    {
        var user = BudgetUser(OtherMatterId);
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.BudgetNotOnMatter);
        writer.Created.Should().BeEmpty();
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviseBudget_UserCannotWriteTheAmount_StopsAndReportsTheRevision_WithoutAnotherIdentity()
    {
        var user = BudgetUser(MatterId);
        user.PatchStatus = 403;
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.BudgetAmountNotWritten);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
        outcome.PossiblyWritten.Should().BeEmpty("a 403 is a clear refusal: the amount was not written");
        user.Patches.Should().ContainSingle("one attempt, as the user, no retry");
        writer.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReviseBudget_WriterFails_NothingIsPatched()
    {
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness { Throw = true };
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Written.Should().BeEmpty();
        user.Patches.Should().BeEmpty("the amount follows the revision, never precedes it");
        outcome.PossiblyWritten.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
    }

    [Theory]
    [InlineData("budget", null)]
    [InlineData("budget", "not-a-guid")]
    [InlineData("amount", "-5")]
    [InlineData("amount", "abc")]
    [InlineData("reason", " ")]
    public async Task ReviseBudget_BadInput_RefusesBeforeAnyCall(string parameter, string? value)
    {
        var parameters = ReviseParams();
        parameters[parameter] = value;
        var probe = Probe(CanWrite);
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(probe.Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(parameters), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        writer.Created.Should().BeEmpty();
        user.Gets.Should().BeEmpty();
        user.Patches.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // approve-variance (D-19)
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApproveVariance_IsRecordOnly_ItHasNothingToWriteWith()
    {
        typeof(ApproveVarianceExecutor).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Should().BeEmpty("record-only means no collaborator that could write a row");

        var outcome = await new ApproveVarianceExecutor().ExecuteAsync(
            Request(new Dictionary<string, string?> { ["amount"] = "5000" }), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Do lane
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly DecisionRecordRef EventItem = new("sprk_event", ItemId);
    private static readonly DecisionRecordRef TodoItem = new("sprk_todo", ItemId);
    private static readonly DecisionRecordRef WorkAssignmentItem = new("sprk_workassignment", ItemId);

    [Fact]
    public async Task MarkComplete_Event_UsesTheEventsCompleteCore_AndReturnsTheEvent()
    {
        var cores = Cores();
        cores.Setup(c => c.CompleteEventAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<CancellationToken>())).ReturnsAsync(Reply(200));
        var executor = new MarkCompleteExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object, new FakeTimeProvider(Now));

        var outcome = await executor.ExecuteAsync(Request([], EventItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(EventItem with { Writer = DecisionRefWriter.Application });
        cores.Verify(c => c.CompleteEventAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkComplete_Todo_IsTheChildRecordsUpdate_WithTheSameColumnsAsTheTodoDetail()
    {
        var cores = Cores();
        JsonElement? sent = null;
        cores.Setup(c => c.UpdateChildAsync(It.IsAny<HttpContext>(), "sprk_todo", ItemId, It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, Guid, JsonElement, CancellationToken>((_, _, _, body, _) => sent = body)
            .ReturnsAsync(Reply(204));
        var executor = new MarkCompleteExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object, new FakeTimeProvider(Now));

        var outcome = await executor.ExecuteAsync(Request([], TodoItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(TodoItem with { Writer = DecisionRefWriter.Caller });
        sent!.Value.GetProperty("statecode").GetInt32().Should().Be(1);
        sent.Value.GetProperty("statuscode").GetInt32().Should().Be(2);
        sent.Value.GetProperty("sprk_completedon").GetString().Should().Be("2026-10-09T12:00:00Z");
        sent.Value.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("statecode", "statuscode", "sprk_completedon");
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("sprk_todo")]
    public async Task MarkComplete_CallerWithoutWrite_WritesNothing(string entity)
    {
        var cores = Cores();
        var executor = new MarkCompleteExecutor(Probe(ReadOnly).Object, OpenEventUser(), cores.Object, new FakeTimeProvider(Now));

        var outcome = await executor.ExecuteAsync(Request([], new DecisionRecordRef(entity, ItemId)), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkComplete_WorkAssignment_IsNotSupported_AndWritesNothing()
    {
        var cores = Cores();
        var outcome = await new MarkCompleteExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object, new FakeTimeProvider(Now))
            .ExecuteAsync(Request([], WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.SubjectUnsupported);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkComplete_TheCoreRefusesAnInvalidTransition_IsRefused_NotFailed()
    {
        var cores = Cores();
        cores.Setup(c => c.CompleteEventAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(400, null, "Cannot complete event with status 'Closed'."));
        var outcome = await new MarkCompleteExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object, new FakeTimeProvider(Now))
            .ExecuteAsync(Request([], EventItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task Reschedule_Event_WritesDueDateThroughTheNarrowEventWrite_NeverFinalDueDate()
    {
        var cores = Cores();
        UpdateEventDueAssigneeRequest? sent = null;
        cores.Setup(c => c.WriteEventDueAssigneeAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<UpdateEventDueAssigneeRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, Guid, UpdateEventDueAssigneeRequest, CancellationToken>((_, _, r, _) => sent = r)
            .ReturnsAsync(new EventDueAssigneeResult(EventDueAssigneeOutcome.Written));
        var executor = new RescheduleExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object);

        var outcome = await executor.ExecuteAsync(
            Request(new() { ["dueDate"] = "2026-11-02", ["reason"] = "Client asked" }, EventItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(EventItem with { Writer = DecisionRefWriter.Caller });
        sent.Should().Be(new UpdateEventDueAssigneeRequest(new DateOnly(2026, 11, 2), null));
    }

    [Fact]
    public async Task Reschedule_Todo_WritesOnlyTheDueDate_NeverFinalDueDate()
    {
        var cores = Cores();
        JsonElement? sent = null;
        cores.Setup(c => c.UpdateChildAsync(It.IsAny<HttpContext>(), "sprk_todo", ItemId, It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, Guid, JsonElement, CancellationToken>((_, _, _, body, _) => sent = body)
            .ReturnsAsync(Reply(204));

        var outcome = await new RescheduleExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["dueDate"] = "2026-11-02", ["reason"] = "x" }, TodoItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent!.Value.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_duedate");
        sent.Value.GetProperty("sprk_duedate").GetString().Should().Be("2026-11-02");
    }

    [Theory]
    [InlineData("11/02/2026")]
    [InlineData("2026-11-02T00:00:00Z")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Reschedule_MalformedDate_RefusesBeforeAnyWrite(string? date)
    {
        var cores = Cores();
        var outcome = await new RescheduleExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object)
            .ExecuteAsync(Request(new() { ["dueDate"] = date }, EventItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        cores.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("sprk_todo")]
    public async Task Reschedule_CallerWithoutWrite_WritesNothing(string entity)
    {
        var cores = Cores();
        var outcome = await new RescheduleExecutor(Probe(ReadOnly).Object, OpenEventUser(), cores.Object)
            .ExecuteAsync(Request(new() { ["dueDate"] = "2026-11-02" }, new DecisionRecordRef(entity, ItemId)), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Reassign_Event_ReassignsToAContact_ThroughTheNarrowEventWrite()
    {
        var cores = Cores();
        UpdateEventDueAssigneeRequest? sent = null;
        cores.Setup(c => c.WriteEventDueAssigneeAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<UpdateEventDueAssigneeRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, Guid, UpdateEventDueAssigneeRequest, CancellationToken>((_, _, r, _) => sent = r)
            .ReturnsAsync(new EventDueAssigneeResult(EventDueAssigneeOutcome.Written));

        var outcome = await new ReassignExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D") }, EventItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent.Should().Be(new UpdateEventDueAssigneeRequest(null, ContactId));
    }

    [Fact]
    public async Task Reassign_Todo_BindsTheAssigneeContact_AndNothingElse()
    {
        var cores = Cores();
        JsonElement? sent = null;
        cores.Setup(c => c.UpdateChildAsync(It.IsAny<HttpContext>(), "sprk_todo", ItemId, It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, Guid, JsonElement, CancellationToken>((_, _, _, body, _) => sent = body)
            .ReturnsAsync(Reply(204));

        var outcome = await new ReassignExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D") }, TodoItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent!.Value.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_assignedto@odata.bind");
        sent.Value.GetProperty("sprk_assignedto@odata.bind").GetString().Should().Be($"/contacts({ContactId:D})");
    }

    [Fact]
    public async Task Reassign_NoAssignee_Refuses_AndCallerWithoutWriteRefuses()
    {
        var cores = Cores();
        (await new ReassignExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["assignee"] = "nobody" }, EventItem), CancellationToken.None)).Status.Should().Be(DecisionActionStatus.Refused);
        (await new ReassignExecutor(Probe(ReadOnly).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D") }, EventItem), CancellationToken.None)).ReasonCode
            .Should().Be(DecisionActionReasons.NotAuthorized);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExtendResponseDate_WritesTheResponseDueDateAsTheCaller_OnTheWorkAssignment()
    {
        var user = new FakeUserClient();
        var outcome = await new ExtendResponseDateExecutor(Probe(CanWrite).Object, user).ExecuteAsync(
            Request(new() { ["responseDate"] = "2026-10-30", ["reason"] = "Awaiting counsel" }, WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(WorkAssignmentItem with { Writer = DecisionRefWriter.Caller });
        user.Patches.Should().ContainSingle();
        user.Patches[0].Path.Should().Be($"sprk_workassignments({ItemId:D})");
        JsonDocument.Parse(user.Patches[0].Body).RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("sprk_responseduedate");
    }

    [Fact]
    public async Task ExtendResponseDate_WithoutWrite_OrOnAnEvent_WritesNothing()
    {
        var user = new FakeUserClient();
        (await new ExtendResponseDateExecutor(Probe(ReadOnly).Object, user).ExecuteAsync(
            Request(new() { ["responseDate"] = "2026-10-30" }, WorkAssignmentItem), CancellationToken.None)).ReasonCode
            .Should().Be(DecisionActionReasons.NotAuthorized);
        (await new ExtendResponseDateExecutor(Probe(CanWrite).Object, user).ExecuteAsync(
            Request(new() { ["responseDate"] = "2026-10-30" }, EventItem), CancellationToken.None)).ReasonCode
            .Should().Be(DecisionActionReasons.SubjectUnsupported);
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task RecordTheResponse_WritesTheD54ResponseColumns_AsTheCaller()
    {
        var user = new FakeUserClient();
        var cores = Cores();
        cores.Setup(c => c.TodayForCallerAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(new DateOnly(2026, 10, 9));

        var outcome = await new RecordTheResponseExecutor(Probe(CanWrite).Object, user, cores.Object).ExecuteAsync(
            Request(new() { ["response"] = "delivered-on-the-matter", ["note"] = "Sent by courier" }, WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(WorkAssignmentItem with { Writer = DecisionRefWriter.Caller });
        user.Patches.Should().ContainSingle();
        user.Patches[0].Path.Should().Be($"sprk_workassignments({ItemId:D})");
        var body = JsonDocument.Parse(user.Patches[0].Body).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_respondedon", "sprk_responseoutcome");
        body.GetProperty("sprk_respondedon").GetString().Should().Be("2026-10-09");
        body.GetProperty("sprk_responseoutcome").GetInt32().Should().Be(100000001);
    }

    [Theory]
    [InlineData("received-outside-spaarke", 100000000)]
    [InlineData("delivered-on-the-matter", 100000001)]
    [InlineData("no-longer-needed", 100000002)]
    public void RecordTheResponse_OutcomeCodes_MapToTheLiveOptionValues(string code, int value) =>
        RecordTheResponseExecutor.OutcomeValues[code].Should().Be(value);

    [Fact]
    public void RecordTheResponse_EveryCatalogOptionHasAValue()
    {
        DecisionActionCatalog.TryGet("record-the-response", out var definition).Should().BeTrue();
        var options = definition.Parameters.Single(p => p.Code == "response").Options!.Select(o => o.Value);
        options.Should().BeEquivalentTo(RecordTheResponseExecutor.OutcomeValues.Keys);
    }

    [Fact]
    public async Task RecordTheResponse_BadOutcome_WithoutWrite_OrOnAnEvent_WritesNothing()
    {
        var user = new FakeUserClient();
        var cores = Cores();
        var executor = (Func<AccessRights, RecordTheResponseExecutor>)(r => new RecordTheResponseExecutor(Probe(r).Object, user, cores.Object));

        (await executor(CanWrite).ExecuteAsync(Request(new() { ["response"] = "shrugged" }, WorkAssignmentItem), CancellationToken.None))
            .ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        (await executor(ReadOnly).ExecuteAsync(Request(new() { ["response"] = "no-longer-needed" }, WorkAssignmentItem), CancellationToken.None))
            .ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        (await executor(CanWrite).ExecuteAsync(Request(new() { ["response"] = "no-longer-needed" }, EventItem), CancellationToken.None))
            .ReasonCode.Should().Be(DecisionActionReasons.SubjectUnsupported);
        user.Patches.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Messages: send-reminder and send-email (#30)
    // ---------------------------------------------------------------------------------------------------------------

    private static Dictionary<string, string?> Message(string? to) => new()
    {
        ["to"] = to,
        ["subject"] = "Reminder: response due",
        ["body"] = "Please respond by Friday.",
    };

    private static Mock<DecisionRouteCores> SendingCores(List<SendCommunicationRequest> sent, Guid? communicationId = null)
    {
        var cores = Cores();
        cores.Setup(c => c.SendCommunicationAsync(It.IsAny<HttpContext>(), It.IsAny<SendCommunicationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, SendCommunicationRequest, CancellationToken>((_, r, _) => sent.Add(r))
            .ReturnsAsync((Reply(200), communicationId ?? Guid.Parse("99999999-0000-0000-0000-000000000001")));
        return cores;
    }

    [Fact]
    public async Task SendReminder_TypedAddress_SendsOnce_AndReturnsTheCommunicationId()
    {
        var sent = new List<SendCommunicationRequest>();
        var cores = SendingCores(sent);
        var executor = new SendReminderExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, new FakeUserClient(), cores.Object);

        var outcome = await executor.ExecuteAsync(Request(Message("counsel@firm.example"), WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent.Should().ContainSingle().Which.To.Should().Equal("counsel@firm.example");
        outcome.Written.Should().ContainSingle().Which.Should().Match<DecisionRecordRef>(r => r.Entity == "sprk_communication" && r.Writer == DecisionRefWriter.Application);
    }

    [Fact]
    public async Task SendReminder_LawFirmId_ResolvesToThePrimaryContactWithAnEmailAddress()
    {
        var user = new FakeUserClient()
            .OnGet($"sprk_organizations({FirmId:D})", new Dictionary<string, object?>
            {
                ["_sprk_primarycontact1_value"] = "aaaaaaaa-0000-0000-0000-000000000001",
                ["_sprk_primarycontact2_value"] = "aaaaaaaa-0000-0000-0000-000000000002",
            })
            .OnGet("contacts(aaaaaaaa-0000-0000-0000-000000000002)", new Dictionary<string, object?> { ["emailaddress1"] = "second@firm.example" });
        var sent = new List<SendCommunicationRequest>();
        var executor = new SendReminderExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, SendingCores(sent).Object);

        var outcome = await executor.ExecuteAsync(Request(Message(FirmId.ToString("D")), WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent.Single().To.Should().Equal("second@firm.example");
    }

    [Fact]
    public async Task SendReminder_NoRecipientTyped_UsesTheSubjectsAssignedLawFirm()
    {
        var user = new FakeUserClient()
            .OnGet($"sprk_workassignments({ItemId:D})", new Dictionary<string, object?> { ["_sprk_assignedlawfirm1_value"] = FirmId.ToString("D") })
            .OnGet($"sprk_organizations({FirmId:D})", new Dictionary<string, object?> { ["_sprk_primarycontact1_value"] = ContactId.ToString("D") })
            .OnGet($"contacts({ContactId:D})", new Dictionary<string, object?> { ["emailaddress1"] = "lead@firm.example" });
        var sent = new List<SendCommunicationRequest>();
        var executor = new SendReminderExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, SendingCores(sent).Object);

        var outcome = await executor.ExecuteAsync(Request(Message(null), WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent.Single().To.Should().Equal("lead@firm.example");
    }

    [Fact]
    public async Task SendReminder_LawFirmWithNoContactEmail_RefusesAndSendsNothing()
    {
        var user = new FakeUserClient()
            .OnGet($"sprk_organizations({FirmId:D})", new Dictionary<string, object?> { ["_sprk_primarycontact1_value"] = ContactId.ToString("D") })
            .OnGet($"contacts({ContactId:D})", new Dictionary<string, object?> { ["emailaddress1"] = null });
        var sent = new List<SendCommunicationRequest>();
        var executor = new SendReminderExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, SendingCores(sent).Object);

        var outcome = await executor.ExecuteAsync(Request(Message($"good@firm.example {FirmId:D}"), WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        sent.Should().BeEmpty("one unresolvable recipient stops the whole send, including the address that was fine");
    }

    [Fact]
    public async Task SendReminder_CallerCannotAppendToTheCoreRecord_SendsNothing()
    {
        var sent = new List<SendCommunicationRequest>();
        var core = new DecisionCoreRecord("sprk_matter", MatterId, null, "Acme v. Roe");
        var executor = new SendReminderExecutor(Probe(ReadOnly).Object, new FakeUserClient(), SendingCores(sent).Object);

        var outcome = await executor.ExecuteAsync(Request(Message("a@b.example"), WorkAssignmentItem, core), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_FilesTheMessageAgainstTheCoreRecord_ForAnAuthorizedCaller()
    {
        var sent = new List<SendCommunicationRequest>();
        var core = new DecisionCoreRecord("sprk_matter", MatterId, null, "Acme v. Roe");
        var executor = new SendEmailExecutor(Probe(AccessRights.Read | AccessRights.AppendTo).Object, new FakeUserClient(), SendingCores(sent).Object);

        var outcome = await executor.ExecuteAsync(Request(Message("a@b.example"), null, core), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var request = sent.Single();
        request.Associations.Should().ContainSingle().Which.Should().Match<CommunicationAssociation>(a =>
            a.EntityType == "sprk_matter" && a.EntityId == MatterId);
        request.BodyFormat.Should().Be(BodyFormat.PlainText);
    }

    [Fact]
    public async Task SendEmail_TheSendRefuses_IsReportedWithoutAWrittenId()
    {
        var cores = Cores();
        cores.Setup(c => c.SendCommunicationAsync(It.IsAny<HttpContext>(), It.IsAny<SendCommunicationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Reply(400, "INVALID_SENDER", "no"), (Guid?)null));
        var outcome = await new SendEmailExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, new FakeUserClient(), cores.Object)
            .ExecuteAsync(Request(Message("a@b.example")), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.Written.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Next-step creators (#23)
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly DecisionCoreRecord MatterCore = new("sprk_matter", MatterId, Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"), "Acme v. Roe");

    private static IGenericEntityService Entities()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
        return entities.Object;
    }

    [Fact]
    public async Task AddTodo_CreatesThroughTheChildRecordsCore_FiledUnderTheCoreRecord_AndReturnsTheId()
    {
        var created = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
        var cores = Cores();
        string? table = null;
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, t, b, _) => { table = t; sent = b; })
            .ReturnsAsync(Reply(201, body: new { id = created }));

        var outcome = await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "Chase the revised budget", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-10-20" }, null, MatterCore),
            CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_todo", created) { Writer = DecisionRefWriter.Application });
        table.Should().Be("sprk_todo");
        var body = sent!.Value;
        body.GetProperty("sprk_name").GetString().Should().Be("Chase the revised budget");
        body.GetProperty("sprk_duedate").GetString().Should().Be("2026-10-20");
        body.GetProperty("sprk_assignedto@odata.bind").GetString().Should().Be($"/contacts({ContactId:D})");
        body.GetProperty("sprk_regardingmatter@odata.bind").GetString().Should().Be($"/sprk_matters({MatterId:D})");
        body.GetProperty("sprk_regardingrecordid").GetString().Should().Be(MatterId.ToString("D"));
        body.GetProperty("sprk_regardingrecordname").GetString().Should().Be("Acme v. Roe");
        // Found in passing (task 045b): the pair type is bound by the table's own navigation property, which is case-sensitive.
        body.GetProperty("sprk_RegardingRecordType@odata.bind").GetString().Should().Be($"/sprk_recordtype_refs({MatterCore.RecordTypeRefId:D})");
        body.TryGetProperty("sprk_regardingrecordtype@odata.bind", out _).Should().BeFalse("sprk_todo's navigation property is sprk_RegardingRecordType");
    }

    [Fact]
    public async Task CreateEvent_CreatesThroughTheChildRecordsCore_WithTheDateAsDueDate()
    {
        var created = Guid.Parse("cccccccc-0000-0000-0000-000000000002");
        var cores = Cores();
        string? table = null;
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, t, b, _) => { table = t; sent = b; })
            .ReturnsAsync(Reply(201, body: new { id = created }));

        var outcome = await new CreateEventExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "Budget call", ["date"] = "2026-10-22", ["attendees"] = "A. Smith, B. Jones" }, null, MatterCore),
            CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_event", created) { Writer = DecisionRefWriter.Application });
        table.Should().Be("sprk_event");
        sent!.Value.GetProperty("sprk_eventname").GetString().Should().Be("Budget call");
        sent.Value.GetProperty("sprk_duedate").GetString().Should().Be("2026-10-22");
        sent.Value.GetProperty("sprk_description").GetString().Should().Be("Attendees: A. Smith, B. Jones");
        sent.Value.GetProperty("sprk_regardingmatter@odata.bind").GetString().Should().Be($"/sprk_matters({MatterId:D})");
    }

    [Theory]
    [InlineData(403, DecisionActionReasons.NotAuthorized)]
    [InlineData(404, DecisionActionReasons.NotFound)]
    [InlineData(409, DecisionActionReasons.Conflict)]
    public async Task NextStep_TheCoreRefusesTheCaller_IsRefusedWithNoId(int status, string reason)
    {
        var cores = Cores();
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(status, "child_record.denied", "no"));

        var outcome = await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "t", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-10-20" }, null, MatterCore),
            CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(reason);
        outcome.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task NextStep_BadInput_RefusesBeforeTheCore()
    {
        var cores = Cores();
        (await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "t", ["assignee"] = "x", ["dueDate"] = "2026-10-20" }), CancellationToken.None)).Status
            .Should().Be(DecisionActionStatus.Refused);
        (await new CreateEventExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "t", ["date"] = "soon" }), CancellationToken.None)).Status
            .Should().Be(DecisionActionStatus.Refused);
        cores.VerifyNoOtherCalls();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The set as a whole
    // ---------------------------------------------------------------------------------------------------------------

    private static IDecisionActionExecutor[] AllExecutors()
    {
        var probe = Probe(CanWrite).Object;
        var user = new FakeUserClient();
        var cores = Cores().Object;
        var entities = Entities();
        return
        [
            new ReviseBudgetExecutor(probe, user, new WriterHarness().Build(), Owner().Object, new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance),
            new CreateBudgetExecutor(probe, cores, entities, new FakeTimeProvider(Now), Sources().Object),
            new ApproveVarianceExecutor(),
            new MarkCompleteExecutor(probe, user, cores, new FakeTimeProvider(Now)),
            new RescheduleExecutor(probe, OpenEventUser(), cores),
            new ReassignExecutor(probe, OpenEventUser(), cores),
            new SendReminderExecutor(probe, user, cores),
            new ExtendResponseDateExecutor(probe, user),
            new RecordTheResponseExecutor(probe, user, cores),
            new AddTodoExecutor(probe, cores, entities),
            new CreateEventExecutor(probe, cores, entities),
            new SendEmailExecutor(probe, user, cores),
            new AssignWorkExecutor(probe, cores, entities),
            new AssignTaskExecutor(probe, cores, entities),
            new BudgetInquiryActionExecutor(Inquiry()),
            // spaarke-intake-pipeline-r1 task 017: the two intake approval actions. Their service is never run here (registry
            // tests only); their behaviour is pinned in tests/integration/data-mutation/Intake and tests/integration/auth/Intake.
            new ApproveIntakeExecutor(UnrunIntakeApprovals()),
            new RejectIntakeExecutor(UnrunIntakeApprovals()),
            // Task 016: the intake triage action.
            new CompleteTriageExecutor(UnrunIntakeApprovals()),
        ];
    }

    private static Sprk.Bff.Api.Services.Intake.IntakeApprovalService UnrunIntakeApprovals() =>
        (Sprk.Bff.Api.Services.Intake.IntakeApprovalService)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            typeof(Sprk.Bff.Api.Services.Intake.IntakeApprovalService));

    /// <summary>070's executor, built only so the adapter can be constructed; these tests never run it.</summary>
    private static BudgetInquiryExecutor Inquiry() =>
        new(new FakeUserClient(),
            new InquiryEmailSender(null!, new HttpContextAccessor()), new HttpContextAccessor(), NullLogger<BudgetInquiryExecutor>.Instance);

    [Fact]
    public void Registry_EveryCatalogActionHasAnExecutor()
    {
        var registry = new DecisionActionExecutors(AllExecutors());

        registry.MissingCodes().Should().BeEmpty("task 043 registered the inquiry adapter and Assign Work, the last two");
        foreach (var action in DecisionActionCatalog.All)
            registry.TryGet(action.Code, out _).Should().BeTrue($"{action.Code} must be executable by the commit route");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // assign-work (task 043; D-113, uac-r2 pair rule on sprk_workassignment)
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AssignWork_BindsTheTypedRegardingLookupAndTheTypedPair_AndTheInternalAssignee()
    {
        var created = Guid.Parse("cccccccc-0000-0000-0000-0000000000a1");
        var cores = Cores();
        string? table = null;
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, t, b, _) => { table = t; sent = b; })
            .ReturnsAsync(Reply(201, body: new { id = created }));
        var probe = Probe(CanCreate);

        var outcome = await new AssignWorkExecutor(probe.Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D"), ["description"] = "Review the revised budget\nwith the firm" }, null, MatterCore),
            CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_workassignment", created) { Writer = DecisionRefWriter.Application });
        table.Should().Be("sprk_workassignment");
        var body = sent!.Value;
        body.GetProperty("sprk_name").GetString().Should().Be("Review the revised budget");
        body.GetProperty("sprk_description").GetString().Should().Be("Review the revised budget\nwith the firm");
        body.GetProperty("sprk_assignedtointernal@odata.bind").GetString().Should().Be($"/contacts({ContactId:D})");
        body.GetProperty("sprk_regardingmatter@odata.bind").GetString().Should().Be($"/sprk_matters({MatterId:D})",
            "uac-r2: on a work assignment the typed pair counts only when the typed regarding lookup repeats it");
        body.GetProperty("sprk_RegardingRecordType@odata.bind").GetString().Should().Be($"/sprk_recordtype_refs({MatterCore.RecordTypeRefId:D})");
        body.GetProperty("sprk_regardingrecordid").GetString().Should().Be(MatterId.ToString("D"));
        probe.Verify(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), "prvCreatesprk_WorkAssignment", It.IsAny<CancellationToken>()), Times.Once,
            "the live privilege name (spaarkedev1 2026-10-11)");
    }

    [Theory]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_servicerequest")]
    [InlineData(null)]
    public async Task AssignWork_UnderACoreThatIsNotAMatterOrProject_IsRefusedBeforeAnyWrite(string? coreEntity)
    {
        var cores = Cores();
        var core = coreEntity is null ? null : new DecisionCoreRecord(coreEntity, Guid.NewGuid(), Guid.NewGuid());

        var outcome = await new AssignWorkExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D"), ["description"] = "x" }, null, core), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.SubjectUnsupported);
        cores.VerifyNoOtherCalls();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // assign-task (task 159; D-178): a sprk_event of type Task, assigned to a contact
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The Task row of <c>sprk_eventtype_ref</c> (spaarkedev1, read 2026-10-22). Written out here on purpose: the executor's
    /// own constant must equal the live id, so the test does not borrow it.</summary>
    private const string LiveTaskEventTypeId = "124f5fc9-98ff-f011-8406-7c1e525abd8b";

    private static async Task<(DecisionActionOutcome Outcome, string? Table, JsonElement? Sent, Mock<CallerRecordAccessProbe> Probe)> RunAssignTaskAsync(
        Dictionary<string, string?> parameters, Guid created)
    {
        var cores = Cores();
        string? table = null;
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, t, b, _) => { table = t; sent = b; })
            .ReturnsAsync(Reply(201, body: new { id = created }));
        var probe = Probe(CanCreate);

        var outcome = await new AssignTaskExecutor(probe.Object, cores.Object, Entities())
            .ExecuteAsync(Request(parameters, null, MatterCore), CancellationToken.None);
        return (outcome, table, sent, probe);
    }

    [Fact]
    public async Task AssignTask_CreatesAnOpenTaskEvent_AssignedToTheContact_FiledUnderTheCore_AndReturnsTheId()
    {
        var created = Guid.Parse("cccccccc-0000-0000-0000-0000000000b1");

        var (outcome, table, sent, probe) = await RunAssignTaskAsync(new()
        {
            ["assignee"] = ContactId.ToString("D"),
            ["description"] = "Set up the budget for this matter\nuse the standard rate card",
            ["dueDate"] = "2026-10-30",
        }, created);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_event", created) { Writer = DecisionRefWriter.Application }); // its id is in the step's written list
        table.Should().Be("sprk_event", "a Task is a sprk_event, not a sprk_todo and not a sprk_workassignment");
        var body = sent!.Value;
        body.GetProperty("sprk_eventname").GetString().Should().Be("Set up the budget for this matter");
        body.GetProperty("sprk_description").GetString().Should().Be("Set up the budget for this matter\nuse the standard rate card");
        body.GetProperty("sprk_duedate").GetString().Should().Be("2026-10-30");
        body.GetProperty("statuscode").GetInt32().Should().Be(659490001, "Open");
        body.GetProperty("sprk_eventtype_ref@odata.bind").GetString().Should().Be($"/sprk_eventtype_refs({LiveTaskEventTypeId})");
        body.GetProperty("sprk_assignedto@odata.bind").GetString().Should().Be($"/contacts({ContactId:D})");
        body.GetProperty("sprk_regardingmatter@odata.bind").GetString().Should().Be($"/sprk_matters({MatterId:D})");
        body.GetProperty("sprk_regardingrecordid").GetString().Should().Be(MatterId.ToString("D"));
        body.GetProperty("sprk_regardingrecordname").GetString().Should().Be("Acme v. Roe");
        body.GetProperty("sprk_RegardingRecordType@odata.bind").GetString().Should().Be($"/sprk_recordtype_refs({MatterCore.RecordTypeRefId:D})");
        body.TryGetProperty("sprk_assignedtointernal@odata.bind", out _).Should().BeFalse("that is the work assignment's assignee column, not the event's");
        probe.Verify(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.CreateEventPrivilege, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AssignTask_WithoutADueDate_WritesNoDueDateColumn()
    {
        var (outcome, _, sent, _) = await RunAssignTaskAsync(
            new() { ["assignee"] = ContactId.ToString("D"), ["description"] = "Set up the budget" }, Guid.NewGuid());

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent!.Value.TryGetProperty("sprk_duedate", out _).Should().BeFalse("the due date is optional; none is invented");
        sent.Value.GetProperty("sprk_eventname").GetString().Should().Be("Set up the budget");
    }

    [Fact]
    public async Task AssignTask_ALongFirstLine_IsTruncatedToTheNameColumn()
    {
        var (_, _, sent, _) = await RunAssignTaskAsync(
            new() { ["assignee"] = ContactId.ToString("D"), ["description"] = new string('x', 300) }, Guid.NewGuid());

        sent!.Value.GetProperty("sprk_eventname").GetString().Should().HaveLength(200).And.EndWith("...");
        sent.Value.GetProperty("sprk_description").GetString().Should().HaveLength(300);
    }

    [Fact]
    public async Task AssignTask_ADescriptionOverTheColumnMaximum_IsRefusedBeforeTheCore_WithAnAccurateMessage()
    {
        var cores = Cores();

        var outcome = await new AssignTaskExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["assignee"] = ContactId.ToString("D"), ["description"] = new string('x', 2001) }, null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        outcome.Detail.Should().Be("Keep 'What to do' under 2,000 characters.");
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public void AssignTask_TheDescriptionLimit_EqualsTheMaxLengthOfSprkEventSprkDescription()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs"))) dir = dir.Parent;
        var xml = System.Xml.Linq.XDocument.Load(Path.Combine(dir!.FullName, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_Event", "Entity.xml"));
        var attribute = xml.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_description");

        ((int)attribute.Element("MaxLength")!).Should().Be(AssignTaskExecutor.DescriptionMaxLength);
    }

    [Fact]
    public async Task AssignTask_ADescriptionOfExactlyTheColumnMaximum_IsAccepted()
    {
        var (outcome, _, sent, _) = await RunAssignTaskAsync(
            new() { ["assignee"] = ContactId.ToString("D"), ["description"] = new string('x', 2000) }, Guid.NewGuid());

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent!.Value.GetProperty("sprk_description").GetString().Should().HaveLength(2000);
    }

    [Theory]
    [InlineData(null, "Set up the budget", "2026-10-30")]
    [InlineData("not-a-guid", "Set up the budget", "2026-10-30")]
    [InlineData("66666666-0000-0000-0000-000000000001", null, "2026-10-30")]
    [InlineData("66666666-0000-0000-0000-000000000001", "Set up the budget", "soon")]
    public async Task AssignTask_BadInput_IsRefusedBeforeTheCore(string? assignee, string? description, string? dueDate)
    {
        var cores = Cores();

        var outcome = await new AssignTaskExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["assignee"] = assignee, ["description"] = description, ["dueDate"] = dueDate }, null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Preflight_AssignTask_RefusesWithoutTheCreatePrivilege_OrAppendToOnTheCoreTheAssigneeOrTheTaskType_AndWritesNothing()
    {
        var parameters = new Dictionary<string, string?> { ["assignee"] = ContactId.ToString("D"), ["description"] = "t" };

        var noPrivilege = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AssignTaskExecutor(Probe(CanCreate, createPrivilege: false).Object, noPrivilege.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noPrivilege, DecisionActionReasons.NotAuthorized);

        var noCore = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AssignTaskExecutor(Probe(CanCreate, bySet: set => set == "sprk_matters" ? ReadOnly : CanCreate).Object, noCore.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noCore, DecisionActionReasons.NotAuthorized);

        var noAssignee = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AssignTaskExecutor(Probe(CanCreate, bySet: set => set == "contacts" ? ReadOnly : CanCreate).Object, noAssignee.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noAssignee, DecisionActionReasons.NotAuthorized);

        // The core also asks AppendTo on the Task type row it binds; a caller whose role lacks it is refused up front.
        var noTaskType = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AssignTaskExecutor(Probe(CanCreate, bySet: set => set == "sprk_eventtype_refs" ? ReadOnly : CanCreate).Object, noTaskType.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noTaskType, DecisionActionReasons.NotAuthorized);
    }

    // -- #5004: a rights question Dataverse did not answer is "could not be checked" (503), never "not authorized" (403) ---

    [Theory]
    [InlineData(PrivilegeQuestion)]
    [InlineData("sprk_matters")]
    [InlineData("contacts")]
    [InlineData("sprk_eventtype_refs")]
    public async Task I5004_AssignTask_WhoseRightsQuestionIsNotAnswered_CouldNotBeChecked_AndWritesNothing(string question)
    {
        var parameters = new Dictionary<string, string?> { ["assignee"] = ContactId.ToString("D"), ["description"] = "t" };
        var spy = new Spy();
        await AssertNotAnswered(new AssignTaskExecutor(Probe(CanCreate, notAnswered: question).Object, spy.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), spy);
    }

    /// <summary>Only Dataverse's 403 or 404 says the budget is not there; a read it did not answer is "could not be checked".</summary>
    [Theory]
    [InlineData(404, true)]
    [InlineData(403, true)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    [InlineData(0, false)]
    public async Task ReviseBudget_WhoseBudgetReadFails_IsNotFoundOnlyWhenDataverseSaysSo_AndWritesNothing(int status, bool notFound)
    {
        var spy = new Spy { User = new FakeUserClient { GetMissStatus = status } };
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, spy.User, spy.Writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        if (!notFound)
            await executor.Awaiting(e => e.PreflightAsync(Request(ReviseParams()), CancellationToken.None)).Should().ThrowAsync<HttpRequestException>();
        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(notFound ? DecisionActionReasons.NotFound : DecisionCommitReasons.StepFailed);
        spy.Writes.Should().Be(0);
    }

    [Theory]
    [InlineData("sprk_budgets")]
    [InlineData(IdentityQuestion)]
    public async Task I5004_ReviseBudget_WhoseRightsOrIdentityQuestionIsNotAnswered_CouldNotBeChecked_AndWritesNothing(string question)
    {
        var spy = new Spy { User = BudgetUser(MatterId) };
        await AssertNotAnswered(new ReviseBudgetExecutor(Probe(CanWrite, notAnswered: question).Object, spy.User, spy.Writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance), Request(ReviseParams()), spy);
    }

    [Theory]
    [InlineData("sprk_events")]
    [InlineData("contacts")]
    public async Task I5004_Reassign_WhoseRightsQuestionIsNotAnswered_CouldNotBeChecked_AndWritesNothing(string question)
    {
        var spy = new Spy { User = OpenEventUser() };
        await AssertNotAnswered(new ReassignExecutor(Probe(CanWrite, notAnswered: question).Object, spy.User, spy.Cores.Object),
            Request(new() { ["assignee"] = ContactId.ToString("D") }, EventItem), spy);
    }

    [Fact]
    public async Task I5004_SendEmail_WhoseRightsQuestionIsNotAnswered_CouldNotBeChecked_NeverMayHaveBeenSent()
    {
        var spy = new Spy();
        await AssertNotAnswered(new SendEmailExecutor(Probe(CanCreate, notAnswered: "sprk_matters").Object, spy.User, spy.Cores.Object),
            Request(Message("a@b.example"), null, new DecisionCoreRecord("sprk_matter", MatterId)), spy);
    }

    [Fact]
    public async Task I5004_ARightsQuestionThatTimesOut_IsNotAnswered_ButTheCallersOwnCancellationStillEndsTheRequest()
    {
        var probe = Probe(CanWrite);
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("the HTTP client timed out"));
        var http = CallerRequest();
        Task<bool?> Ask(CancellationToken ct) => DecisionExec.CallerHoldsOrUnknownAsync(probe.Object, http, "sprk_budgets", BudgetId, "write", ct);

        (await Ask(CancellationToken.None)).Should().BeNull();

        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        await FluentActions.Awaiting(() => Ask(gone.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>The preflight throws (the commit route answers that 503, nothing done) and the execute refuses as a check fault (503 too).
    /// Without a caller token there is nothing to ask again with: that stays the ordinary refusal.</summary>
    private static async Task AssertNotAnswered(IDecisionActionExecutor executor, DecisionActionRequest request, Spy spy)
    {
        request.Http.Request.Headers.Remove("Authorization");
        await AssertPreflightRefusesWithoutWriting(executor, request, spy, DecisionActionReasons.NotAuthorized);

        request.Http.Request.Headers.Authorization = "Bearer caller-token";
        await executor.Awaiting(e => e.PreflightAsync(request, CancellationToken.None)).Should().ThrowAsync<CallerCheckNotAnsweredException>();
        var executed = await executor.ExecuteAsync(request, CancellationToken.None);
        executed.Status.Should().Be(DecisionActionStatus.Refused);
        executed.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        executed.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        executed.PossiblyWritten.Should().BeEmpty();
        spy.Writes.Should().Be(0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // create-budget (task 161, D-180): a matter with no active budget; the child-records create core, as the caller
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly Guid EuroId = Guid.Parse("cccccccc-0000-0000-0000-0000000000e1");

    /// <summary>Task 167 (D-193): the resolver of option lists and the budget currency. By default the live Category / Period lists hold
    /// two options each and the matter's business-unit currency is the euro.</summary>
    private static Mock<DecisionParameterSources> Sources(BudgetCurrency? currency = null, bool optionsUnreadable = false)
    {
        var sources = new Mock<DecisionParameterSources>(
            new Mock<IDataverseUserClient>().Object, new Mock<IGenericEntityService>().Object, new Mock<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>().Object,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            new Mock<Microsoft.Extensions.Options.IOptionsMonitor<Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalAccessOptions>>().Object,
            NullLogger<DecisionParameterSources>.Instance)
        { CallBase = false };
        sources.Setup(s => s.OptionsAsync(It.IsAny<HttpContext>(), "metadata:sprk_budget.sprk_budgetcategory", It.IsAny<CancellationToken>()))
            .ReturnsAsync(optionsUnreadable ? null : new List<DecisionParameterOption> { new("100000000", "Fees"), new("100000001", "Expenses") });
        sources.Setup(s => s.OptionsAsync(It.IsAny<HttpContext>(), "metadata:sprk_budget.sprk_budgetperiod", It.IsAny<CancellationToken>()))
            .ReturnsAsync(optionsUnreadable ? null : new List<DecisionParameterOption> { new("0", "Annual"), new("1", "Quarter 1") });
        sources.Setup(s => s.ResolveBudgetCurrencyAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(currency ?? new BudgetCurrency(EuroId, "EUR", null));
        return sources;
    }

    private static Dictionary<string, string?> CreateBudgetParams() =>
        new() { ["amount"] = "250000.50", ["reason"] = "No budget was ever set; the estimate from counsel" };

    [Fact]
    public async Task CreateBudget_CreatesOneBudgetUnderTheMatterThroughTheChildRecordsCore_AsTheCaller_AndReturnsItsId()
    {
        var created = Guid.Parse("cccccccc-0000-0000-0000-0000000000b1");
        var cores = Cores();
        string? table = null;
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, t, b, _) => { table = t; sent = b; })
            .ReturnsAsync(Reply(201, body: new { id = created }));
        var probe = Probe(CanCreate);

        var outcome = await new CreateBudgetExecutor(probe.Object, cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(CreateBudgetParams(), null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Code.Should().Be("create-budget");
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_budget", created) { Writer = DecisionRefWriter.Application });
        table.Should().Be("sprk_budget");
        var body = sent!.Value;
        body.GetProperty("sprk_name").GetString().Should().Be("Budget 2026-10-09");
        body.GetProperty("sprk_totalbudget").GetDecimal().Should().Be(250000.50m);
        body.GetProperty("sprk_matter@odata.bind").GetString().Should().Be($"/sprk_matters({MatterId:D})");
        var names = body.EnumerateObject().Select(p => p.Name).ToList();
        names.Should().OnlyContain(n => !n.StartsWith("sprk_regarding", StringComparison.Ordinal),
            "a budget has no regarding lookups: it is filed through sprk_matter");
        names.Should().NotContain("ownerid@odata.bind").And.NotContain("sprk_createdbyperson",
            "the create core owns the owner and the creator person; the executor sends neither");
        probe.Verify(p => p.CallerHoldsPrivilegeAsync(It.IsAny<string?>(), "prvCreatesprk_Budget", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("-1", "a reason")]
    [InlineData("lots", "a reason")]
    [InlineData("", "a reason")]
    [InlineData("1000", "")]
    [InlineData("1000", null)]
    public async Task CreateBudget_BadAmountOrNoReason_IsRefusedBeforeAnyWrite(string amount, string? reason)
    {
        var cores = Cores();

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(new() { ["amount"] = amount, ["reason"] = reason }, null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        outcome.Written.Should().BeEmpty();
        cores.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sprk_project")]
    [InlineData("sprk_workassignment")]
    [InlineData(null)]
    public async Task CreateBudget_UnderACoreThatIsNotAMatter_IsRefusedBeforeAnyWrite(string? coreEntity)
    {
        var cores = Cores();
        var core = coreEntity is null ? null : new DecisionCoreRecord(coreEntity, Guid.NewGuid(), Guid.NewGuid());

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(CreateBudgetParams(), null, core), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.BudgetNotOnMatter);
        cores.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Preflight_CreateBudget_RefusesWithoutTheCreatePrivilege_OrAppendToOnTheMatter_WithZeroWrites()
    {
        var noPrivilege = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new CreateBudgetExecutor(Probe(CanCreate, createPrivilege: false).Object, noPrivilege.Cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object),
            Request(CreateBudgetParams(), null, MatterCore), noPrivilege, DecisionActionReasons.NotAuthorized);

        var noMatter = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new CreateBudgetExecutor(Probe(CanCreate, bySet: set => set == "sprk_matters" ? ReadOnly : CanCreate).Object, noMatter.Cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object),
            Request(CreateBudgetParams(), null, MatterCore), noMatter, DecisionActionReasons.NotAuthorized);
    }

    [Theory]
    [InlineData(403, DecisionActionReasons.NotAuthorized)]
    [InlineData(404, DecisionActionReasons.NotFound)]
    public async Task CreateBudget_TheCoreRefusesTheCaller_IsRefusedWithNoId(int status, string reason)
    {
        var cores = Cores();
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(status, "child_record.denied", "no"));

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(CreateBudgetParams(), null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(reason);
        outcome.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateBudget_AServerError_IsFailed_NeverSilentlyDone()
    {
        var cores = Cores();
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(503, null, "unavailable"));

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(CreateBudgetParams(), null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.WriteFailed);
    }

    [Fact]
    public async Task CreateBudget_WhenTheMattersEntitySetCannotBeResolved_IsACheckThatCouldNotBeRun_NothingIsCreated_K3()
    {
        var cores = Cores();
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("metadata is down"));

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, entities.Object, new FakeTimeProvider(Now), Sources().Object).ExecuteAsync(
            Request(CreateBudgetParams(), null, MatterCore), CancellationToken.None);

        // Task 240: a read before the create: Refused(step_failed), so the commit route answers 503 and frees the review id (it was Failed).
        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        outcome.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        outcome.Fault.Should().BeOfType<InvalidOperationException>();
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().BeEmpty();
        cores.Verify(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()), Times.Never,
            "a budget that cannot be filed under its matter is never created");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // create-budget fields (task 167, D-193): category, year, dates, period, and the currency pair
    // ---------------------------------------------------------------------------------------------------------------

    private static async Task<(DecisionActionOutcome Outcome, JsonElement? Sent, Mock<DecisionRouteCores> Cores)> RunCreateBudgetAsync(
        Dictionary<string, string?> parameters, Mock<DecisionParameterSources>? sources = null)
    {
        var cores = Cores();
        JsonElement? sent = null;
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, _, b, _) => sent = b)
            .ReturnsAsync(Reply(201, body: new { id = Guid.NewGuid() }));
        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), (sources ?? Sources()).Object)
            .ExecuteAsync(Request(parameters, null, MatterCore), CancellationToken.None);
        return (outcome, sent, cores);
    }

    [Fact]
    public async Task CreateBudget_WritesEverySuppliedField_AndTheCurrencyPair_NeverTheBudgetNumber_D193()
    {
        var parameters = CreateBudgetParams();
        parameters["category"] = "100000001";
        parameters["year"] = "2026";
        parameters["startDate"] = "2026-01-01";
        parameters["endDate"] = "2026-12-31";
        parameters["period"] = "0";
        parameters["currency"] = EuroId.ToString("D");
        var sources = Sources();

        var (outcome, sent, _) = await RunCreateBudgetAsync(parameters, sources);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var body = sent!.Value;
        body.GetProperty("sprk_budgetcategory").GetInt32().Should().Be(100000001);
        body.GetProperty("sprk_budgetyear").GetString().Should().Be("2026");
        body.GetProperty("sprk_budgetstartdate").GetString().Should().Be("2026-01-01");
        body.GetProperty("sprk_budgetenddate").GetString().Should().Be("2026-12-31");
        body.GetProperty("sprk_budgetperiod").GetInt32().Should().Be(0);
        body.GetProperty("transactioncurrencyid@odata.bind").GetString().Should().Be($"/transactioncurrencies({EuroId:D})");
        body.GetProperty("sprk_currency").GetString().Should().Be("EUR", "the ISO code of the chosen currency, never blank");
        var names = body.EnumerateObject().Select(p => p.Name).ToList();
        names.Should().NotContain("sprk_budgetnumber", "the platform autonumber fills it");
        names.Should().NotContain(n => n.Contains("reason", StringComparison.OrdinalIgnoreCase), "the reason goes to the Decision Record only");
        sources.Verify(s => s.ResolveBudgetCurrencyAsync(MatterId, EuroId.ToString("D"), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task CreateBudget_WithNoOptionalFields_StillWritesTheDefaultCurrencyPair_AndNoneOfTheOthers_D193()
    {
        var sources = Sources();

        var (outcome, sent, _) = await RunCreateBudgetAsync(CreateBudgetParams(), sources);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var body = sent!.Value;
        body.GetProperty("transactioncurrencyid@odata.bind").GetString().Should().Be($"/transactioncurrencies({EuroId:D})");
        body.GetProperty("sprk_currency").GetString().Should().Be("EUR");
        var names = body.EnumerateObject().Select(p => p.Name).ToList();
        names.Should().NotContain(["sprk_budgetcategory", "sprk_budgetyear", "sprk_budgetstartdate", "sprk_budgetenddate", "sprk_budgetperiod", "sprk_budgetnumber"]);
        sources.Verify(s => s.ResolveBudgetCurrencyAsync(MatterId, null, It.IsAny<CancellationToken>()), Times.AtLeastOnce,
            "an omitted currency is resolved by the server to the business-unit default");
        sources.Verify(s => s.OptionsAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "no option list is read for a field that was not supplied");
    }

    [Fact]
    public async Task CreateBudget_AnUnknownInactiveOrUndeterminedCurrency_IsRefused_NothingIsWritten_D193()
    {
        var parameters = CreateBudgetParams();
        parameters["currency"] = Guid.NewGuid().ToString("D");

        var (outcome, sent, cores) = await RunCreateBudgetAsync(parameters, Sources(new BudgetCurrency(null, null, "That is not an existing, active currency.")));

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        outcome.Detail.Should().Be("That is not an existing, active currency.");
        outcome.Written.Should().BeEmpty();
        sent.Should().BeNull();
        cores.Verify(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("category", "100000009")]  // a number that is not in the live option set
    [InlineData("category", "Fees")]       // a label is not a value
    [InlineData("period", "9")]
    [InlineData("period", "Q1")]
    [InlineData("year", "20267")]          // longer than the column's MaxLength (4)
    [InlineData("startDate", "01/02/2026")]
    [InlineData("startDate", "2026-13-01")]
    [InlineData("endDate", "soon")]
    public async Task CreateBudget_ABadOptionalField_IsRefused_NothingIsWritten_D193(string field, string value)
    {
        var parameters = CreateBudgetParams();
        parameters[field] = value;

        var (outcome, sent, cores) = await RunCreateBudgetAsync(parameters);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        outcome.Written.Should().BeEmpty();
        sent.Should().BeNull();
        cores.Verify(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateBudget_AnEndDateBeforeTheStartDate_IsRefused_ButTheSameDayIsAccepted_D193()
    {
        var before = CreateBudgetParams();
        before["startDate"] = "2026-06-02";
        before["endDate"] = "2026-06-01";
        var (refused, sentBefore, _) = await RunCreateBudgetAsync(before);

        var sameDay = CreateBudgetParams();
        sameDay["startDate"] = "2026-06-01";
        sameDay["endDate"] = "2026-06-01";
        var (accepted, sentSame, _) = await RunCreateBudgetAsync(sameDay);

        refused.Status.Should().Be(DecisionActionStatus.Refused);
        refused.ReasonCode.Should().Be(DecisionActionReasons.InvalidParameter);
        sentBefore.Should().BeNull();
        accepted.Status.Should().Be(DecisionActionStatus.Done, "must-not-fire: an end date equal to the start date is a one-day budget");
        sentSame!.Value.GetProperty("sprk_budgetstartdate").GetString().Should().Be("2026-06-01");
    }

    [Fact]
    public async Task CreateBudget_AnEndDateWithNoStartDate_IsAccepted_D193()
    {
        var parameters = CreateBudgetParams();
        parameters["endDate"] = "2026-12-31";

        var (outcome, sent, _) = await RunCreateBudgetAsync(parameters);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        sent!.Value.TryGetProperty("sprk_budgetstartdate", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Preflight_CreateBudget_RefusesABadCurrencyOrOption_WithZeroWrites_D193()
    {
        var parameters = CreateBudgetParams();
        parameters["category"] = "100000009";
        var spy = new Spy();

        await AssertPreflightRefusesWithoutWriting(
            new CreateBudgetExecutor(Probe(CanCreate).Object, spy.Cores.Object, Entities(), new FakeTimeProvider(Now), Sources().Object),
            Request(parameters, null, MatterCore), spy, DecisionActionReasons.InvalidParameter);

        var currency = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new CreateBudgetExecutor(Probe(CanCreate).Object, currency.Cores.Object, Entities(), new FakeTimeProvider(Now), Sources(new BudgetCurrency(null, null, "No currency.")).Object),
            Request(CreateBudgetParams(), null, MatterCore), currency, DecisionActionReasons.InvalidParameter);
    }

    [Fact]
    public async Task Preflight_CreateBudget_WhenTheLiveOptionsCannotBeRead_Throws_SoTheCommitIs503_NotAnAcceptedGuess_D193()
    {
        var parameters = CreateBudgetParams();
        parameters["period"] = "0";
        var executor = new CreateBudgetExecutor(Probe(CanCreate).Object, Cores().Object, Entities(), new FakeTimeProvider(Now), Sources(optionsUnreadable: true).Object);

        var act = () => executor.PreflightAsync(Request(parameters, null, MatterCore), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // send-budget-inquiry adapter (task 043 over 070; the #1512/#1515 mapping)
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void InquiryAdapter_MapsEveryOutcome_AsTheReviewsFixedIt()
    {
        var sr = Guid.NewGuid();
        var comm = Guid.NewGuid();

        var sent = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm));
        sent.Status.Should().Be(DecisionActionStatus.Done);
        sent.Written.Should().Equal(new DecisionRecordRef("sprk_servicerequest", sr) { Writer = DecisionRefWriter.Application }, new DecisionRecordRef("sprk_communication", comm) { Writer = DecisionRefWriter.Application });

        foreach (var refused in new[] { BudgetInquiryOutcome.NotConfirmed, BudgetInquiryOutcome.Invalid, BudgetInquiryOutcome.Refused })
        {
            var outcome = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(refused, Error: "no"));
            outcome.Status.Should().Be(DecisionActionStatus.Refused, refused.ToString());
            outcome.Written.Should().BeEmpty();
        }

        var createFailed = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.CreateFailed));
        createFailed.Status.Should().Be(DecisionActionStatus.Refused, "DI-183: a create refused before anything was written is a check that could not be run");
        createFailed.Written.Should().BeEmpty();

        var sendFailed = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.SendFailed, sr));
        sendFailed.Status.Should().Be(DecisionActionStatus.Failed);
        sendFailed.Written.Should().Equal(new[] { new DecisionRecordRef("sprk_servicerequest", sr) { Writer = DecisionRefWriter.Application } }, "the row exists; the email did not go");
        sendFailed.SendFailure.Should().Be(DecisionSendFailure.NotSent, "task 191: SendFailed means definitely not sent");

        var unknown = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.SendOutcomeUnknown, sr));
        unknown.Status.Should().Be(DecisionActionStatus.Failed);
        unknown.SendFailure.Should().Be(DecisionSendFailure.Unknown, "task 191: the email may have gone out");
        unknown.Written.Should().Equal(new[] { new DecisionRecordRef("sprk_servicerequest", sr) { Writer = DecisionRefWriter.Application } });
        unknown.Detail.Should().Contain("may have been sent");

        sent.SendFailure.Should().BeNull();
        createFailed.SendFailure.Should().BeNull("nothing landed, so there is no send to classify");
    }

    [Fact]
    public void InquiryAdapter_ALandedServiceRequest_IsReadOnlyFromTheRoutesLandedRefs_Task191()
    {
        var sr = Guid.NewGuid();
        var plain = Request(new() { ["to"] = "a@x.example", ["subject"] = "s", ["body"] = "b" });

        BudgetInquiryActionExecutor.LandedServiceRequest(plain).Should().BeNull("a first attempt creates the service request");
        BudgetInquiryActionExecutor.LandedServiceRequest(plain with { Landed = [new("sprk_servicerequest", sr)] }).Should().Be(sr);
        BudgetInquiryActionExecutor.LandedServiceRequest(plain with { Landed = [new("sprk_communication", sr)] }).Should().BeNull();
        BudgetInquiryActionExecutor.LandedServiceRequest(plain with { Landed = [new("sprk_servicerequest", Guid.Empty)] }).Should().BeNull();
    }

    [Fact]
    public void InquiryAdapter_ASentInquiryWhoseEmlWasNotArchived_IsDone_WithTheFixedCommitWarning_Task176()
    {
        var sr = Guid.NewGuid();
        var comm = Guid.NewGuid();

        var unarchived = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm, ArchivalWarning: "archival failed: container x/secret"));
        var archived = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm));

        unarchived.Status.Should().Be(DecisionActionStatus.Done, "the email is out; the decision stands");
        unarchived.Warning.Should().Be("inquiry_email_not_archived", "a fixed code, never the core's text");
        unarchived.Detail.Should().BeNull();
        archived.Warning.Should().BeNull();
    }

    [Fact]
    public void InquiryAdapter_RepliesNotTracked_IsDone_WithTheFixedCommitWarning_DI195()
    {
        var sr = Guid.NewGuid();
        var comm = Guid.NewGuid();

        var untracked = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm, RepliesNotTracked: true));
        var both = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm, ArchivalWarning: "archival failed", RepliesNotTracked: true));
        var neither = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm));

        untracked.Status.Should().Be(DecisionActionStatus.Done, "the email is out; the decision stands");
        untracked.Warning.Should().Be("inquiry_replies_not_tracked");
        both.Warning.Should().Be("inquiry_email_not_archived", "the archival warning keeps its slot when both apply");
        both.AlsoWarnings.Should().Equal(new[] { "inquiry_replies_not_tracked" }, "the replies warning is not hidden by it");
        untracked.AlsoWarnings.Should().BeNull();
        neither.Warning.Should().BeNull();
        neither.AlsoWarnings.Should().BeNull();
    }

    [Fact]
    public void InquiryAdapter_ReplyRoutingNotChecked_IsDone_WithTheFixedCommitWarning_DI195()
    {
        var sr = Guid.NewGuid();
        var comm = Guid.NewGuid();

        var notChecked = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm, ReplyRoutingNotChecked: true));
        var withArchival = BudgetInquiryActionExecutor.ToOutcome(
            new BudgetInquiryResult(BudgetInquiryOutcome.Sent, sr, comm, ArchivalWarning: "archival failed", ReplyRoutingNotChecked: true));

        notChecked.Status.Should().Be(DecisionActionStatus.Done);
        notChecked.Warning.Should().Be("inquiry_reply_routing_not_checked");
        notChecked.AlsoWarnings.Should().BeNull();
        withArchival.Warning.Should().Be("inquiry_email_not_archived");
        withArchival.AlsoWarnings.Should().Equal("inquiry_reply_routing_not_checked");
    }

    /// <summary>Captures what is logged, to show where the inquiry's raw error text goes.</summary>
    private sealed class CapturingLogger : ILogger
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    [Theory]
    [InlineData(BudgetInquiryOutcome.Refused, DecisionActionReasons.InvalidState)]
    [InlineData(BudgetInquiryOutcome.Invalid, DecisionActionReasons.InvalidParameter)]
    [InlineData(BudgetInquiryOutcome.SendFailed, DecisionActionReasons.WriteFailed)]
    [InlineData(BudgetInquiryOutcome.SendOutcomeUnknown, DecisionActionReasons.WriteFailed)]
    [InlineData(BudgetInquiryOutcome.CreateOutcomeUnknown, DecisionActionReasons.WriteFailed)]
    public void InquiryAdapter_NeverPassesTheRawErrorText_ToTheCaller_OnlyAFixedMessageAndTheCode_UacK4(BudgetInquiryOutcome outcome, string reason)
    {
        const string raw = "0x80040220 SecLib::AccessCheckEx failed. Returned hr = -2147187962, ObjectID: 1a2b..., OwnerId: 3c4d...";
        var logger = new CapturingLogger();

        var mapped = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(outcome, Error: raw), logger);

        mapped.ReasonCode.Should().Be(reason);
        mapped.Detail.Should().NotContain("0x80040220").And.NotContain("SecLib").And.EndWith($"({reason})");
        logger.Lines.Should().ContainSingle(l => l.Contains(raw), "the raw text is logged server-side only");
    }

    [Fact]
    public void InquiryAdapter_ACreateOutcomeUnknown_IsFailed_NonResumable_NamesTheRowAsPossiblyWritten_AndNeverClaimsItWasNotCreated_DI183()
    {
        var sr = Guid.NewGuid();

        var outcome = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.CreateOutcomeUnknown, sr));

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.WriteFailed);
        outcome.PossiblyWritten.Should().Equal(new DecisionRecordRef("sprk_servicerequest", sr) { Writer = DecisionRefWriter.Application });
        outcome.Written.Should().BeEmpty("it is not known to have landed");
        outcome.SendFailure.Should().BeNull("no send was attempted, and a send classification is what lets the route resume an inquiry");
        outcome.Detail.Should().Be($"The service request may have been created; check before trying again. Nothing was sent. ({DecisionActionReasons.WriteFailed})");
        outcome.Detail.Should().NotContain("could not be created", "it may exist");
    }

    [Fact]
    public void InquiryAdapter_ACreateRefusedBeforeAnythingWasWritten_IsACheckFault_RefusedStepFailed_NothingWritten_DI183()
    {
        var outcome = BudgetInquiryActionExecutor.ToOutcome(new BudgetInquiryResult(BudgetInquiryOutcome.CreateFailed, Error: "The service request could not be created."));

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        outcome.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        outcome.Fault.Should().NotBeNull("the route logs it");
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().BeEmpty();
    }

    [Fact]
    public void InquiryAdapter_PassesTheOutsideFirmAndConfirmation_AndSplitsRecipients()
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = "a@firm.example; b@firm.example",
            ["subject"] = "Budget",
            ["body"] = "Please revise",
            ["outsideFirm"] = FirmId.ToString("D"),
        }));

        refusal.Should().BeNull();
        request!.MatterId.Should().Be(MatterId);
        request.To.Should().Equal("a@firm.example", "b@firm.example");
        request.OutsideFirmId.Should().Be(FirmId);
        request.Confirmed.Should().BeTrue("the commit route runs executors only for a confirmed review (D-52)");
    }

    [Theory]
    [InlineData(null, "s", "b", null)]
    [InlineData("a@x.example", null, "b", null)]
    [InlineData("a@x.example", "s", null, null)]
    [InlineData("a@x.example", "s", "b", "not-a-guid")]
    public void InquiryAdapter_RefusesAnIncompleteInquiry_WithoutCallingTheInquiry(string? to, string? subject, string? body, string? firm)
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = to,
            ["subject"] = subject,
            ["body"] = body,
            ["outsideFirm"] = firm,
        }));

        request.Should().BeNull();
        refusal!.Status.Should().Be(DecisionActionStatus.Refused);
    }

    [Theory]
    [InlineData("lead@firm")]
    [InlineData("lead")]
    [InlineData("@firm.example")]
    [InlineData("good@firm.example; lead@firm")]
    public async Task InquiryAdapter_RefusesAnAddressThatIsNotOne_BeforeAnyReadOrWrite(string to)
    {
        // Fix round 1 (F1 pre-existing): `lead@firm` passed Next, the service request was written, then Graph refused the address and
        // left an orphan row. Every token must be an address, and the refusal comes before the preflight reads anything.
        var user = new FakeUserClient();
        var appOnly = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        var inquiry = new BudgetInquiryExecutor(
            user, new InquiryEmailSender(null!, new HttpContextAccessor()), new HttpContextAccessor(),
            NullLogger<BudgetInquiryExecutor>.Instance);
        var executor = new BudgetInquiryActionExecutor(inquiry);
        var request = Request(new() { ["to"] = to, ["subject"] = "s", ["body"] = "b", ["outsideFirm"] = FirmId.ToString("D") });

        var (mapped, refusal) = BudgetInquiryActionExecutor.Map(request);
        mapped.Should().BeNull();
        refusal!.Status.Should().Be(DecisionActionStatus.Refused);
        refusal.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);

        var preflight = await executor.PreflightAsync(request, CancellationToken.None);
        preflight!.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        var executed = await executor.ExecuteAsync(request, CancellationToken.None);
        executed.Status.Should().Be(DecisionActionStatus.Refused);
        executed.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        executed.Written.Should().BeNullOrEmpty("no service request is written for a bad address");

        user.Gets.Should().BeEmpty("nothing is read as the caller before the refusal");
        user.Patches.Should().BeEmpty();
        appOnly.VerifyNoOtherCalls();
    }

    [Fact]
    public void InquiryAdapter_AcceptsOrdinaryAddresses_IncludingPlusTagsAndSubdomains()
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = "Lead.Name+tag@mail.firm.example, second@firm.example",
            ["subject"] = "s",
            ["body"] = "b",
        }));

        refusal.Should().BeNull();
        request!.To.Should().Equal("Lead.Name+tag@mail.firm.example", "second@firm.example");
    }

    [Fact]
    public void InquiryAdapter_CarriesCcAndBcc_TrimmedAndDeDuplicated_Task190()
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = "a@firm.example",
            ["cc"] = " c1@firm.example; c2@firm.example,C1@Firm.example ",
            ["bcc"] = "b1@firm.example\nb2@firm.example;B1@firm.example",
            ["subject"] = "Budget",
            ["body"] = "Please revise",
        }));

        refusal.Should().BeNull();
        request!.To.Should().Equal("a@firm.example");
        request.Cc.Should().Equal("c1@firm.example", "c2@firm.example");
        request.Bcc.Should().Equal("b1@firm.example", "b2@firm.example");
    }

    [Fact]
    public void InquiryAdapter_AnAddressInToIsNotRepeatedInCcOrBcc_AndOneInCcIsNotRepeatedInBcc_AnyCase_Task190()
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = "a@firm.example",
            ["cc"] = "A@FIRM.example; c@firm.example",
            ["bcc"] = "a@firm.example; C@Firm.example; b@firm.example",
            ["subject"] = "s",
            ["body"] = "b",
        }));

        refusal.Should().BeNull();
        request!.To.Should().Equal("a@firm.example");
        request.Cc.Should().Equal(new[] { "c@firm.example" }, "an address in To once is not in Cc");
        request.Bcc.Should().Equal(new[] { "b@firm.example" }, "an address in To or Cc is not in Bcc");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    [InlineData(";, ", "\n")]
    [InlineData("a@firm.example", "a@firm.example")]
    public void InquiryAdapter_EmptyAbsentOrFullyDuplicatedCcAndBcc_AreNull_SoTheRequestIsToOnly_Task190(string? cc, string? bcc)
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(Request(new()
        {
            ["to"] = "a@firm.example",
            ["cc"] = cc,
            ["bcc"] = bcc,
            ["subject"] = "s",
            ["body"] = "b",
        }));

        refusal.Should().BeNull();
        request!.Cc.Should().BeNull();
        request.Bcc.Should().BeNull();
    }

    [Theory]
    [InlineData("cc", "copy@firm", "Cc")]
    [InlineData("cc", "good@firm.example; copy", "Cc")]
    [InlineData("bcc", "@firm.example", "Bcc")]
    [InlineData("bcc", "good@firm.example; hidden@firm", "Bcc")]
    public async Task InquiryAdapter_RefusesACcOrBccThatIsNotAnAddress_NamingTheField_BeforeAnyReadOrWrite_Task190(
        string field, string value, string fieldLabel)
    {
        // As for To: a bad token is refused before the preflight reads anything and before the service request is written; the send
        // seam (a sender with no communication core) is never reached.
        var user = new FakeUserClient();
        var inquiry = new BudgetInquiryExecutor(
            user, new InquiryEmailSender(null!, new HttpContextAccessor()), new HttpContextAccessor(),
            NullLogger<BudgetInquiryExecutor>.Instance);
        var executor = new BudgetInquiryActionExecutor(inquiry);
        var request = Request(new()
        {
            ["to"] = "good@firm.example",
            [field] = value,
            ["subject"] = "s",
            ["body"] = "b",
            ["outsideFirm"] = FirmId.ToString("D"),
        });

        var (mapped, refusal) = BudgetInquiryActionExecutor.Map(request);
        mapped.Should().BeNull();
        refusal!.Status.Should().Be(DecisionActionStatus.Refused);
        refusal.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        refusal.Detail.Should().Contain($"Check the {fieldLabel} field");

        (await executor.PreflightAsync(request, CancellationToken.None))!.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        var executed = await executor.ExecuteAsync(request, CancellationToken.None);
        executed.Status.Should().Be(DecisionActionStatus.Refused);
        executed.ReasonCode.Should().Be(DecisionActionReasons.RecipientUnresolved);
        executed.Written.Should().BeNullOrEmpty("no service request is written for a bad address");
        user.Gets.Should().BeEmpty("nothing is read as the caller before the refusal");
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public void InquiryAdapter_WithoutAMatter_IsRefused()
    {
        var (request, refusal) = BudgetInquiryActionExecutor.Map(
            new DecisionActionRequest(new DefaultHttpContext(), SignalId, null, null, null,
                new Dictionary<string, string?> { ["to"] = "a@x.example", ["subject"] = "s", ["body"] = "b" }));

        request.Should().BeNull();
        refusal!.ReasonCode.Should().Be(DecisionActionReasons.SubjectUnsupported);
    }

    [Fact]
    public void Registry_RefusesADuplicateCode()
    {
        var executors = AllExecutors().Append(new ApproveVarianceExecutor());
        FluentActions.Invoking(() => new DecisionActionExecutors(executors)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Registry_RefusesACodeThatIsNotInTheCatalog()
    {
        var rogue = new Mock<IDecisionActionExecutor>();
        rogue.SetupGet(e => e.Code).Returns("delete-everything");
        FluentActions.Invoking(() => new DecisionActionExecutors([rogue.Object])).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Registry_RefusesAnExecutorForABillingCode_AndTheCompleteSetStaysComplete_Ebilling074()
    {
        // ebilling-r1 task 074: billing decisions are recorded by the eBilling endpoints, never executed by the Signals commit route,
        // so no executor (and no no-op stand-in) can be registered for one.
        DecisionActionCatalog.BillingActions.Should().NotBeEmpty();
        foreach (var billing in DecisionActionCatalog.BillingActions)
        {
            var stand_in = new Mock<IDecisionActionExecutor>();
            stand_in.SetupGet(e => e.Code).Returns(billing.Code);
            FluentActions.Invoking(() => new DecisionActionExecutors(AllExecutors().Append(stand_in.Object)))
                .Should().Throw<InvalidOperationException>(because: billing.Code);
        }

        new DecisionActionExecutors(AllExecutors()).MissingCodes().Should().BeEmpty("billing codes are not commit-route actions");
    }

    [Fact]
    public async Task NoExecutor_EverNamesFinalDueDate()
    {
        // Every write body any executor produces is captured, then searched for the informational column (D-27/D-63).
        var bodies = new List<string>();
        var user = new FakeUserClient();
        var cores = Cores();
        cores.Setup(c => c.UpdateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, Guid, JsonElement, CancellationToken>((_, _, _, b, _) => bodies.Add(b.GetRawText())).ReturnsAsync(Reply(204));
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, string, JsonElement, CancellationToken>((_, _, b, _) => bodies.Add(b.GetRawText())).ReturnsAsync(Reply(201, body: new { id = ItemId }));
        cores.Setup(c => c.WriteEventDueAssigneeAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<UpdateEventDueAssigneeRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HttpContext, Guid, UpdateEventDueAssigneeRequest, CancellationToken>((_, _, r, _) =>
                bodies.Add(EventDueAssigneeWrite.BuildPatchJson(r, ContactId, Now)))
            .ReturnsAsync(new EventDueAssigneeResult(EventDueAssigneeOutcome.Written));
        cores.Setup(c => c.CompleteEventAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(Reply(200));
        cores.Setup(c => c.TodayForCallerAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(new DateOnly(2026, 10, 9));
        var probe = Probe(CanWrite | AccessRights.AppendTo).Object;

        var due = new Dictionary<string, string?> { ["dueDate"] = "2026-11-02", ["responseDate"] = "2026-11-02", ["date"] = "2026-11-02", ["assignee"] = ContactId.ToString("D"), ["title"] = "t", ["response"] = "no-longer-needed" };
        foreach (var subject in new[] { EventItem, TodoItem, WorkAssignmentItem })
        {
            await new RescheduleExecutor(probe, OpenEventUser(), cores.Object).ExecuteAsync(Request(due, subject), CancellationToken.None);
            await new ReassignExecutor(probe, OpenEventUser(), cores.Object).ExecuteAsync(Request(due, subject), CancellationToken.None);
            await new MarkCompleteExecutor(probe, OpenEventUser(), cores.Object, new FakeTimeProvider(Now)).ExecuteAsync(Request(due, subject), CancellationToken.None);
            await new ExtendResponseDateExecutor(probe, user).ExecuteAsync(Request(due, subject), CancellationToken.None);
            await new RecordTheResponseExecutor(probe, user, cores.Object).ExecuteAsync(Request(due, subject), CancellationToken.None);
        }

        await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(Request(due, null, MatterCore), CancellationToken.None);
        await new CreateEventExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(Request(due, null, MatterCore), CancellationToken.None);

        (bodies.Count + user.Patches.Count).Should().BeGreaterThan(8, "the sweep must actually have written something to search");
        bodies.Concat(user.Patches.Select(p => p.Body)).Should().NotContain(b => b.Contains("finalduedate", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The narrow event write (#29) and the reply reader
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EventDueAssigneeWrite_Reschedule_WritesDueDateAndRescheduleAudit_Only()
    {
        var json = EventDueAssigneeWrite.BuildPatchJson(new UpdateEventDueAssigneeRequest(new DateOnly(2026, 11, 2), null), ContactId, Now);

        var names = JsonDocument.Parse(json).RootElement.EnumerateObject().Select(p => p.Name).ToList();
        names.Should().BeEquivalentTo("sprk_duedate", "sprk_rescheduleddate", "sprk_RescheduledBy@odata.bind");
        JsonDocument.Parse(json).RootElement.GetProperty("sprk_duedate").GetString().Should().Be("2026-11-02");
    }

    [Fact]
    public void EventDueAssigneeWrite_Reassign_WritesContactStatusReassignedAndAudit()
    {
        var json = EventDueAssigneeWrite.BuildPatchJson(new UpdateEventDueAssigneeRequest(null, ContactId), FirmId, Now);

        var root = JsonDocument.Parse(json).RootElement;
        root.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "sprk_AssignedTo@odata.bind", "statuscode", "sprk_reassigneddate", "sprk_ReassignedBy@odata.bind");
        root.GetProperty("sprk_AssignedTo@odata.bind").GetString().Should().Be($"/contacts({ContactId:D})");
        root.GetProperty("statuscode").GetInt32().Should().Be(659490007);
        root.GetProperty("sprk_ReassignedBy@odata.bind").GetString().Should().Be($"/contacts({FirmId:D})");
    }

    [Theory]
    [InlineData(659490001, true)]  // Open
    [InlineData(1, true)]          // Draft
    [InlineData(659490006, true)]  // On Hold
    [InlineData(659490007, true)]  // Reassigned
    [InlineData(659490002, false)] // Completed
    [InlineData(659490004, false)] // Cancelled
    public async Task EventDueAssigneeWrite_OnlyOpenWorkIsChanged(int statusCode, bool written)
    {
        var user = new FakeUserClient().OnGet("sprk_events(", new Dictionary<string, object?> { ["statuscode"] = statusCode });

        var result = await EventDueAssigneeWrite.ApplyAsync(
            user, ItemId, new UpdateEventDueAssigneeRequest(new DateOnly(2026, 11, 2), null), ContactId, Now, CancellationToken.None);

        result.IsWritten.Should().Be(written);
        user.Patches.Count.Should().Be(written ? 1 : 0);
        if (!written) result.Outcome.Should().Be(EventDueAssigneeOutcome.InvalidState);
    }

    [Fact]
    public async Task EventDueAssigneeWrite_UnreadableEvent_IsNotFound_AndNothingIsPatched()
    {
        var user = new FakeUserClient(); // every GET is a 404
        var result = await EventDueAssigneeWrite.ApplyAsync(
            user, ItemId, new UpdateEventDueAssigneeRequest(null, ContactId), ContactId, Now, CancellationToken.None);

        result.Outcome.Should().Be(EventDueAssigneeOutcome.NotFound);
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task EventDueAssigneeWrite_ReadButNotWritable_IsDenied()
    {
        var user = new FakeUserClient { PatchStatus = 403 }.OnGet("sprk_events(", new Dictionary<string, object?> { ["statuscode"] = 659490001 });
        var result = await EventDueAssigneeWrite.ApplyAsync(
            user, ItemId, new UpdateEventDueAssigneeRequest(new DateOnly(2026, 11, 2), null), null, Now, CancellationToken.None);

        result.Outcome.Should().Be(EventDueAssigneeOutcome.Denied);
    }

    [Fact]
    public void EventDueAssigneeWrite_ShapeNeedsADateOrAnAssignee()
    {
        EventDueAssigneeWrite.ShapeProblem(null).Should().NotBeNull();
        EventDueAssigneeWrite.ShapeProblem(new UpdateEventDueAssigneeRequest(null, null)).Should().NotBeNull();
        EventDueAssigneeWrite.ShapeProblem(new UpdateEventDueAssigneeRequest(null, Guid.Empty)).Should().NotBeNull();
        EventDueAssigneeWrite.ShapeProblem(new UpdateEventDueAssigneeRequest(new DateOnly(2026, 11, 2), null)).Should().BeNull();
        EventDueAssigneeWrite.ShapeProblem(new UpdateEventDueAssigneeRequest(null, ContactId)).Should().BeNull();
    }

    [Fact]
    public async Task RouteReply_ReadsStatusReasonAndCreatedId_FromTheShippedHandlersResults()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        var created = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

        var ok = await DecisionRouteCores.ReadAsync(Results.Created("/x", new { id = created }), http);
        ok.IsSuccess.Should().BeTrue();
        ok.CreatedId.Should().Be(created);

        var problem = await DecisionRouteCores.ReadAsync(
            Results.Problem(statusCode: 403, detail: "no", extensions: new Dictionary<string, object?> { ["reasonCode"] = "child_record.denied" }), http);
        problem.Status.Should().Be(403);
        problem.ReasonCode.Should().Be("child_record.denied");
        problem.Detail.Should().Be("no");

        (await DecisionRouteCores.ReadAsync(Results.NoContent(), http)).Status.Should().Be(204);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Round 2: the revision's owner (D-33/D-38)
    // ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviseBudget_TheRevisionIsOwnedByTheTeamTheOwnershipRuleNames(bool secureMatter)
    {
        var team = secureMatter ? SecureTeam : MatterTeam;
        var owner = Owner(team, secure: secureMatter);
        RecordOwnershipContext? asked = null;
        owner.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => asked = c)
            .ReturnsAsync(new RecordOwnerResolution(RecordOwnerOutcome.Owned, team, null, null) { IsSecureOwner = secureMatter });
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(), owner.Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        var revision = writer.Created.Should().ContainSingle().Subject;
        revision.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", team),
            "the revision must not fall to the writer's own business unit");
        // UAC task 194b R3b-2: asked over both, in sprk_budgetrevision's primary order (the budget first, then the matter).
        asked!.TargetEntityLogicalName.Should().Be("sprk_budget");
        asked.TargetRecordId.Should().Be(BudgetId);
        asked.Parents.Should().Contain(new RecordOwnershipParent("sprk_matter", MatterId));
    }

    [Fact]
    public async Task ReviseBudget_NoOwnerCanBeResolved_RefusesBeforeAnyWrite()
    {
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner(refuse: true).Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.OwnerUnresolved);
        writer.Created.Should().BeEmpty();
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public void OwnerRoleConfig_NamesTheBudgetRevisionAsAChild()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "config", "secure-record-owner-role.json")))
            root = Path.GetDirectoryName(root);
        root.Should().NotBeNull();

        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "config", "secure-record-owner-role.json")));
        var entry = config.RootElement.EnumerateObject()
            .SelectMany(p => p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Single(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("logicalName", out var n) && n.GetString() == "sprk_budgetrevision");
        entry.GetProperty("kind").GetString().Should().Be("child");
        entry.GetProperty("privilegeName").GetString().Should().Be("prvReadsprk_BudgetRevision");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Round 2: preflight (no write) and "possibly written"
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Every write an executor could make, counted: the user client, the writer, and the route cores.</summary>
    private sealed class Spy
    {
        public FakeUserClient User { get; init; } = new();
        public WriterHarness Writer { get; } = new();
        public Mock<DecisionRouteCores> Cores { get; } = DecisionActionExecutorsTests.Cores();

        public int Writes => User.Patches.Count + Writer.Created.Count + Cores.Invocations.Count(i =>
            i.Method.Name is "CompleteEventAsync" or "CreateChildAsync" or "UpdateChildAsync" or "WriteEventDueAssigneeAsync" or "SendCommunicationAsync");
    }

    private static async Task AssertPreflightRefusesWithoutWriting(
        IDecisionActionExecutor executor, DecisionActionRequest request, Spy spy, string reason)
    {
        var preflight = await executor.PreflightAsync(request, CancellationToken.None);
        preflight.Should().NotBeNull($"{executor.Code} preflight must refuse");
        preflight!.Status.Should().Be(DecisionActionStatus.Refused);
        preflight.ReasonCode.Should().Be(reason);
        preflight.Written.Should().BeEmpty();
        spy.Writes.Should().Be(0, "a preflight never writes");

        var executed = await executor.ExecuteAsync(request, CancellationToken.None);
        executed.Status.Should().Be(DecisionActionStatus.Refused, "ExecuteAsync runs the preflight first");
        executed.ReasonCode.Should().Be(reason);
        spy.Writes.Should().Be(0, "a refused execute writes nothing either");
    }

    private static Dictionary<string, string?> ReassignParams() => new() { ["assignee"] = ContactId.ToString("D") };

    [Fact]
    public async Task Preflight_ReviseBudget_RefusesAtTheLateChecks_WithZeroWrites()
    {
        var spy = new Spy { User = BudgetUser(MatterId) };
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, spy.User, spy.Writer.Build(), Owner(refuse: true).Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance);
        await AssertPreflightRefusesWithoutWriting(executor, Request(ReviseParams()), spy, DecisionActionReasons.OwnerUnresolved);
    }

    [Fact]
    public async Task Preflight_ApproveVariance_HasNothingToRefuse()
    {
        (await new ApproveVarianceExecutor().PreflightAsync(Request([]), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Preflight_MarkComplete_RefusesAClosedEvent_WithZeroWrites()
    {
        var spy = new Spy { User = new FakeUserClient().OnGet("sprk_events(", new Dictionary<string, object?> { ["statuscode"] = 659490002 }) };
        var executor = new MarkCompleteExecutor(Probe(CanWrite).Object, spy.User, spy.Cores.Object, new FakeTimeProvider(Now));
        await AssertPreflightRefusesWithoutWriting(executor, Request([], EventItem), spy, DecisionActionReasons.InvalidState);
    }

    [Fact]
    public async Task Preflight_Reschedule_RefusesAClosedEvent_WithZeroWrites()
    {
        var spy = new Spy { User = new FakeUserClient().OnGet("sprk_events(", new Dictionary<string, object?> { ["statuscode"] = 659490004 }) };
        var executor = new RescheduleExecutor(Probe(CanWrite).Object, spy.User, spy.Cores.Object);
        await AssertPreflightRefusesWithoutWriting(executor, Request(new() { ["dueDate"] = "2026-11-02" }, EventItem), spy, DecisionActionReasons.InvalidState);
    }

    [Fact]
    public async Task Preflight_Reassign_RefusesWithoutAppendToOnTheAssigneeContact_WithZeroWrites()
    {
        var spy = new Spy { User = OpenEventUser() };
        var probe = Probe(CanWrite, bySet: set => set == "contacts" ? ReadOnly : CanWrite);
        var executor = new ReassignExecutor(probe.Object, spy.User, spy.Cores.Object);
        await AssertPreflightRefusesWithoutWriting(executor, Request(ReassignParams(), EventItem), spy, DecisionActionReasons.NotAuthorized);
    }

    [Fact]
    public async Task Preflight_ExtendResponseDate_RefusesWithoutWrite_WithZeroWrites()
    {
        var spy = new Spy();
        var executor = new ExtendResponseDateExecutor(Probe(ReadOnly).Object, spy.User);
        await AssertPreflightRefusesWithoutWriting(executor, Request(new() { ["responseDate"] = "2026-10-30" }, WorkAssignmentItem), spy, DecisionActionReasons.NotAuthorized);
    }

    [Fact]
    public async Task Preflight_RecordTheResponse_RefusesWithoutWrite_WithZeroWrites()
    {
        var spy = new Spy();
        var executor = new RecordTheResponseExecutor(Probe(ReadOnly).Object, spy.User, spy.Cores.Object);
        await AssertPreflightRefusesWithoutWriting(executor, Request(new() { ["response"] = "no-longer-needed" }, WorkAssignmentItem), spy, DecisionActionReasons.NotAuthorized);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Preflight_Messages_RefuseAnUnresolvableRecipient_WithZeroWrites(bool reminder)
    {
        var spy = new Spy();
        var probe = Probe(CanWrite).Object;
        IDecisionActionExecutor executor = reminder
            ? new SendReminderExecutor(probe, spy.User, spy.Cores.Object)
            : new SendEmailExecutor(probe, spy.User, spy.Cores.Object);
        await AssertPreflightRefusesWithoutWriting(executor, Request(Message(FirmId.ToString("D")), WorkAssignmentItem), spy, DecisionActionReasons.RecipientUnresolved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Preflight_Messages_RefuseWithoutAppendToOnTheCoreRecord_WithZeroWrites(bool reminder)
    {
        var spy = new Spy();
        var probe = Probe(ReadOnly).Object;
        IDecisionActionExecutor executor = reminder
            ? new SendReminderExecutor(probe, spy.User, spy.Cores.Object)
            : new SendEmailExecutor(probe, spy.User, spy.Cores.Object);
        await AssertPreflightRefusesWithoutWriting(executor, Request(Message("a@b.example"), WorkAssignmentItem, MatterCore), spy, DecisionActionReasons.NotAuthorized);
    }

    [Fact]
    public async Task Preflight_AddTodo_RefusesWithoutTheCreatePrivilege_OrAppendToOnTheCoreOrTheAssignee()
    {
        var parameters = new Dictionary<string, string?> { ["title"] = "t", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-10-20" };

        var noPrivilege = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AddTodoExecutor(Probe(CanCreate, createPrivilege: false).Object, noPrivilege.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noPrivilege, DecisionActionReasons.NotAuthorized);

        var noCore = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AddTodoExecutor(Probe(CanCreate, bySet: set => set == "sprk_matters" ? ReadOnly : CanCreate).Object, noCore.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noCore, DecisionActionReasons.NotAuthorized);

        var noAssignee = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new AddTodoExecutor(Probe(CanCreate, bySet: set => set == "contacts" ? ReadOnly : CanCreate).Object, noAssignee.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noAssignee, DecisionActionReasons.NotAuthorized);
    }

    [Fact]
    public async Task Preflight_CreateEvent_RefusesWithoutTheCreatePrivilege_OrAppendToOnTheCore()
    {
        var parameters = new Dictionary<string, string?> { ["title"] = "t", ["date"] = "2026-10-22" };

        var noPrivilege = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new CreateEventExecutor(Probe(CanCreate, createPrivilege: false).Object, noPrivilege.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noPrivilege, DecisionActionReasons.NotAuthorized);

        var noCore = new Spy();
        await AssertPreflightRefusesWithoutWriting(
            new CreateEventExecutor(Probe(CanCreate, bySet: set => set == "sprk_matters" ? ReadOnly : CanCreate).Object, noCore.Cores.Object, Entities()),
            Request(parameters, null, MatterCore), noCore, DecisionActionReasons.NotAuthorized);
    }

    [Fact]
    public async Task Preflight_ForEveryExecutor_OnAValidRequest_ProceedsAndWritesNothing()
    {
        var spy = new Spy { User = OpenEventUser() };
        spy.User.OnGet("sprk_budgets(", new Dictionary<string, object?> { ["sprk_totalbudget"] = 1m, ["_sprk_matter_value"] = MatterId.ToString("D") });
        var probe = Probe(CanWrite).Object;
        var cores = spy.Cores.Object;

        var cases = new (IDecisionActionExecutor Executor, DecisionActionRequest Request)[]
        {
            (new ReviseBudgetExecutor(probe, spy.User, spy.Writer.Build(), Owner().Object, new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance), Request(ReviseParams())),
            (new MarkCompleteExecutor(probe, spy.User, cores, new FakeTimeProvider(Now)), Request([], EventItem)),
            (new RescheduleExecutor(probe, spy.User, cores), Request(new() { ["dueDate"] = "2026-11-02" }, TodoItem)),
            (new ReassignExecutor(probe, spy.User, cores), Request(ReassignParams(), EventItem)),
            (new ExtendResponseDateExecutor(probe, spy.User), Request(new() { ["responseDate"] = "2026-10-30" }, WorkAssignmentItem)),
            (new RecordTheResponseExecutor(probe, spy.User, cores), Request(new() { ["response"] = "no-longer-needed" }, WorkAssignmentItem)),
            (new SendReminderExecutor(probe, spy.User, cores), Request(Message("a@b.example"), WorkAssignmentItem, MatterCore)),
            (new SendEmailExecutor(probe, spy.User, cores), Request(Message("a@b.example"), null, MatterCore)),
            (new AddTodoExecutor(probe, cores, Entities()), Request(new() { ["title"] = "t", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-10-20" }, null, MatterCore)),
            (new CreateEventExecutor(probe, cores, Entities()), Request(new() { ["title"] = "t", ["date"] = "2026-10-22" }, null, MatterCore)),
            (new AssignTaskExecutor(probe, cores, Entities()), Request(new() { ["assignee"] = ContactId.ToString("D"), ["description"] = "t" }, null, MatterCore)),
            (new CreateBudgetExecutor(probe, cores, Entities(), new FakeTimeProvider(Now), Sources().Object), Request(CreateBudgetParams(), null, MatterCore)),
        };

        foreach (var (executor, request) in cases)
        {
            (await executor.PreflightAsync(request, CancellationToken.None)).Should().BeNull($"{executor.Code} would proceed");
        }

        spy.Writes.Should().Be(0);
    }

    [Fact]
    public async Task PossiblyWritten_AServerErrorOrATimeout_NamesTheSubject()
    {
        // an update that answers 5xx
        var cores = Cores();
        cores.Setup(c => c.UpdateChildAsync(It.IsAny<HttpContext>(), "sprk_todo", ItemId, It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Reply(503, null, "unavailable"));
        var fiveHundred = await new RescheduleExecutor(Probe(CanWrite).Object, OpenEventUser(), cores.Object).ExecuteAsync(
            Request(new() { ["dueDate"] = "2026-11-02" }, TodoItem), CancellationToken.None);
        fiveHundred.Status.Should().Be(DecisionActionStatus.Failed);
        fiveHundred.PossiblyWritten.Should().Equal(TodoItem with { Writer = DecisionRefWriter.Caller });
        fiveHundred.Written.Should().BeEmpty();

        // a core that never answers (the HTTP client's timeout surfaces as TaskCanceledException while the request lives)
        var timing = Cores();
        timing.Setup(c => c.CompleteEventAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException("timeout"));
        var timedOut = await new MarkCompleteExecutor(Probe(CanWrite).Object, OpenEventUser(), timing.Object, new FakeTimeProvider(Now)).ExecuteAsync(
            Request([], EventItem), CancellationToken.None);
        timedOut.Status.Should().Be(DecisionActionStatus.Failed);
        timedOut.PossiblyWritten.Should().Equal(EventItem with { Writer = DecisionRefWriter.Application });
        timedOut.Written.Should().BeEmpty();

        // a work assignment patch that answers 500
        var user = new FakeUserClient { PatchStatus = 500 };
        var patched = await new ExtendResponseDateExecutor(Probe(CanWrite).Object, user).ExecuteAsync(
            Request(new() { ["responseDate"] = "2026-10-30" }, WorkAssignmentItem), CancellationToken.None);
        patched.Status.Should().Be(DecisionActionStatus.Failed);
        patched.PossiblyWritten.Should().Equal(WorkAssignmentItem with { Writer = DecisionRefWriter.Caller });
        patched.Written.Should().BeEmpty();

        // the narrow event write failing
        var eventCores = Cores();
        eventCores.Setup(c => c.WriteEventDueAssigneeAsync(It.IsAny<HttpContext>(), ItemId, It.IsAny<UpdateEventDueAssigneeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EventDueAssigneeResult(EventDueAssigneeOutcome.Failed, 500));
        var eventFail = await new ReassignExecutor(Probe(CanWrite).Object, OpenEventUser(), eventCores.Object).ExecuteAsync(
            Request(ReassignParams(), EventItem), CancellationToken.None);
        eventFail.Status.Should().Be(DecisionActionStatus.Failed);
        eventFail.PossiblyWritten.Should().Equal(EventItem with { Writer = DecisionRefWriter.Caller });
        eventFail.Written.Should().BeEmpty();

        // the budget amount write answering 500: the revision AND the budget are possibly written
        var writer = new WriterHarness();
        var budgetUser = BudgetUser(MatterId);
        budgetUser.PatchStatus = 500;
        var revise = await new ReviseBudgetExecutor(Probe(CanWrite).Object, budgetUser, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);
        revise.Status.Should().Be(DecisionActionStatus.Failed);
        revise.Written.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
        revise.PossiblyWritten.Should().Equal(new DecisionRecordRef("sprk_budget", BudgetId) { Writer = DecisionRefWriter.Caller });
    }

    /// <summary>An executor whose author did not state who writes its subject.</summary>
    private sealed class UndeclaredWriterExecutor(bool faults) : DecisionExecutorBase
    {
        public override string Code => "undeclared-writer";

        public override Task<DecisionActionOutcome?> PreflightAsync(DecisionActionRequest request, CancellationToken ct) =>
            Task.FromResult<DecisionActionOutcome?>(null);

        protected override Task<DecisionActionOutcome> WriteAsync(DecisionActionRequest request, CancellationToken ct) =>
            faults ? throw new TimeoutException("no answer") : Task.FromResult(DecisionActionOutcome.Done(Code, WrittenSubject(request)));
    }

    [Theory(DisplayName = "4478: an executor that does not state its subject's writer yields a ref whose writer is unknown")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubjectWriter_NotStated_IsUnknown_WrittenOrPossiblyWritten(bool faults)
    {
        var outcome = await new UndeclaredWriterExecutor(faults).ExecuteAsync(Request([], EventItem), CancellationToken.None);

        outcome.Status.Should().Be(faults ? DecisionActionStatus.Failed : DecisionActionStatus.Done);
        var subject = (faults ? outcome.PossiblyWritten : outcome.Written).Should().ContainSingle().Which;
        (subject.Entity, subject.Id).Should().Be((EventItem.Entity, EventItem.Id));
        subject.Writer.Should().Be(DecisionRefWriter.Unknown);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Round 3: confirmed vs possible writes; a timeout after the revision exists
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly DecisionRecordRef BudgetRef = new("sprk_budget", BudgetId) { Writer = DecisionRefWriter.Caller };

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(0)]
    public async Task ReviseBudget_AmountWriteWithNoClearAnswer_RevisionIsWritten_BudgetIsPossiblyWritten(int status)
    {
        var writer = new WriterHarness();
        var user = BudgetUser(MatterId);
        user.PatchStatus = status;

        var outcome = await new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.BudgetAmountNotWritten);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
        outcome.PossiblyWritten.Should().Equal(BudgetRef);
    }

    [Fact]
    public async Task ReviseBudget_AnHttpClientTimeoutAfterTheCreate_KeepsTheRevisionId()
    {
        var writer = new WriterHarness();
        var user = BudgetUser(MatterId);
        user.PatchThrows = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout");

        // the request's own token is NOT cancelled: this is the client's timeout, not the caller walking away
        var outcome = await new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Written.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
        outcome.PossiblyWritten.Should().Equal(BudgetRef);
    }

    [Fact]
    public async Task ReviseBudget_TheCallerCancelling_StillPropagates()
    {
        var writer = new WriterHarness();
        var user = BudgetUser(MatterId);
        using var cts = new CancellationTokenSource();
        user.PatchThrows = new OperationCanceledException(cts.Token);
        cts.Cancel();

        var act = () => new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Failed_SeparatesConfirmedFromPossibleWrites_InEveryExecutorPath()
    {
        var done = DecisionActionOutcome.Done("x", EventItem);
        done.Written.Should().Equal(EventItem);
        done.PossiblyWritten.Should().BeEmpty();

        var refused = DecisionActionOutcome.Refused("x", "r", "d");
        refused.Written.Should().BeEmpty();
        refused.PossiblyWritten.Should().BeEmpty();

        // a create that never answered names nothing (no id exists yet)
        var cores = Cores();
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("timeout"));
        var created = await new CreateEventExecutor(Probe(CanCreate).Object, cores.Object, Entities()).ExecuteAsync(
            Request(new() { ["title"] = "t", ["date"] = "2026-10-22" }, null, MatterCore), CancellationToken.None);
        created.Status.Should().Be(DecisionActionStatus.Failed);
        created.Written.Should().BeEmpty();
        created.PossiblyWritten.Should().BeEmpty();
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Round 4: the writer's create may have committed even when it throws
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReviseBudget_TheCreateIsSentWithAnIdTheExecutorChose()
    {
        var writer = new WriterHarness();
        var outcome = await new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        writer.Attempted.Single().Id.Should().NotBe(Guid.Empty);
        outcome.Written.Should().Contain(new DecisionRecordRef("sprk_budgetrevision", writer.Attempted.Single().Id) { Writer = DecisionRefWriter.Application });
    }

    public static IEnumerable<object[]> UnansweredCreateFaults() =>
    [
        [new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout")],
        [new TimeoutException("timed out")],
        [new HttpRequestException("503 Service Unavailable", null, System.Net.HttpStatusCode.ServiceUnavailable)],
    ];

    [Theory]
    [MemberData(nameof(UnansweredCreateFaults))]
    public async Task ReviseBudget_ACreateThatGetsNoAnswer_NamesTheRevisionAsPossiblyWritten_AndPatchesNothing(Exception fault)
    {
        var writer = new WriterHarness { ThrowWith = fault };
        var user = BudgetUser(MatterId);

        var outcome = await new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().Equal(new DecisionRecordRef("sprk_budgetrevision", writer.RevisionId) { Writer = DecisionRefWriter.Application });
        user.Patches.Should().BeEmpty("the amount is never written when the revision is unconfirmed");
    }

    [Fact]
    public async Task ReviseBudget_ACreateTheServiceRefuses_WritesNothing_AndNamesNothing()
    {
        var writer = new WriterHarness
        {
            ThrowWith = new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { Message = "AppendTo denied" }),
        };
        var user = BudgetUser(MatterId);

        var outcome = await new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().BeEmpty("a refusal Dataverse answered wrote nothing");
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviseBudget_TheCallerCancellingTheCreate_StillPropagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var writer = new WriterHarness { ThrowWith = new OperationCanceledException(cts.Token) };

        var act = () => new ReviseBudgetExecutor(Probe(CanWrite).Object, BudgetUser(MatterId), writer.Build(), Owner().Object,
            new FakeTimeProvider(Now), NullLogger<ReviseBudgetExecutor>.Instance).ExecuteAsync(Request(ReviseParams()), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }


    // ---------------------------------------------------------------------------------------------------------------
    // Task 240: a read that throws in an executor's own pre-write check is a refusal that could not be answered (503 StepFailed
    // at the commit route), never a thrown exception the route would report as "may have been applied". Only the check phase:
    // a fault in the write stays Failed (the tests above).
    // ---------------------------------------------------------------------------------------------------------------

    private static void AssertCheckCouldNotBeRun(DecisionActionOutcome outcome, string code)
    {
        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.Code.Should().Be(code);
        outcome.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        outcome.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().BeEmpty("the fault was before any write");
        outcome.Fault.Should().BeOfType<TimeoutException>("the route logs the exception");
    }

    [Fact]
    public async Task ReviseBudget_AReadThatThrowsInThePlan_IsACheckThatCouldNotBeRun_NothingWritten()
    {
        var user = BudgetUser(MatterId);
        user.GetThrows = new TimeoutException("no answer");
        var writer = new WriterHarness();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        AssertCheckCouldNotBeRun(outcome, "revise-budget");
        writer.Attempted.Should().BeEmpty();
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviseBudget_AWriteThatTimesOut_StaysFailed_MustNotFire()
    {
        var user = BudgetUser(MatterId);
        var writer = new WriterHarness { ThrowWith = new TimeoutException("no answer") };
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, writer.Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var outcome = await executor.ExecuteAsync(Request(ReviseParams()), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Fault.Should().BeNull();
    }

    [Fact]
    public async Task ReviseBudget_ACallerCancelledPlanRead_IsNeverSwallowed()
    {
        using var cts = new CancellationTokenSource();
        var user = BudgetUser(MatterId);
        user.GetThrows = new OperationCanceledException(cts.Token);
        cts.Cancel();
        var executor = new ReviseBudgetExecutor(Probe(CanWrite).Object, user, new WriterHarness().Build(), Owner().Object, new FakeTimeProvider(Now),
            NullLogger<ReviseBudgetExecutor>.Instance);

        var act = () => executor.ExecuteAsync(Request(ReviseParams()), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SendReminder_AReadThatThrowsInThePreparation_IsACheckThatCouldNotBeRun_NothingSent()
    {
        var user = new FakeUserClient { GetThrows = new TimeoutException("no answer") };
        var sent = new List<SendCommunicationRequest>();
        var cores = SendingCores(sent);
        var executor = new SendReminderExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, cores.Object);

        // No recipient typed, so the preparation reads the subject's law firm.
        var outcome = await executor.ExecuteAsync(Request(Message(null), WorkAssignmentItem), CancellationToken.None);

        AssertCheckCouldNotBeRun(outcome, "send-reminder");
        sent.Should().BeEmpty("a fault before the send sends nothing");
    }

    [Fact]
    public async Task SendEmail_ASendThatThrows_StaysFailedAndMayHaveBeenSent_MustNotFire()
    {
        var cores = Cores();
        cores.Setup(c => c.SendCommunicationAsync(It.IsAny<HttpContext>(), It.IsAny<SendCommunicationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("no answer"));
        var executor = new SendEmailExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, new FakeUserClient(), cores.Object);

        var outcome = await executor.ExecuteAsync(Request(Message("counsel@firm.example"), WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.Fault.Should().BeNull();
    }

    [Fact]
    public async Task BudgetInquiry_TheMatterTypeReadThrowing_IsACheckThatCouldNotBeRun_NoServiceRequestCreated()
    {
        var user = new FakeUserClient { GetThrows = new TimeoutException("no answer") };
        var inquiry = new BudgetInquiryExecutor(user, new InquiryEmailSender(null!, new HttpContextAccessor()),
            new HttpContextAccessor(), NullLogger<BudgetInquiryExecutor>.Instance);
        var parameters = new Dictionary<string, string?> { ["to"] = "billing@firm.example", ["subject"] = "Budget", ["body"] = "Please confirm" };

        var outcome = await new BudgetInquiryActionExecutor(inquiry).ExecuteAsync(Request(parameters), CancellationToken.None);

        AssertCheckCouldNotBeRun(outcome, BudgetInquiryExecutor.ActionCode);
        user.Gets.Should().ContainSingle("the matter's record type was the read that faulted, before any create");
    }


    // ---------------------------------------------------------------------------------------------------------------
    // Task 240 (final review F4): reads that run inside the base write's try, before the first outbound write.
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateBudget_TheSecondReadOfTheLiveOptions_Throwing_IsACheckThatCouldNotBeRun_NoCreateAttempted()
    {
        // ExecuteAsync runs the checks (the first ExtendColumnsAsync), then the write runs it AGAIN: the second read faults.
        var sources = Sources();
        sources.SetupSequence(s => s.OptionsAsync(It.IsAny<HttpContext>(), "metadata:sprk_budget.sprk_budgetcategory", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<DecisionParameterOption> { new("100000000", "Fees") })
            .ReturnsAsync((IReadOnlyList<DecisionParameterOption>?)null);
        var cores = Cores();
        var parameters = CreateBudgetParams();
        parameters["category"] = "100000000";

        var outcome = await new CreateBudgetExecutor(Probe(CanCreate).Object, cores.Object, Entities(), new FakeTimeProvider(Now), sources.Object)
            .ExecuteAsync(Request(parameters, null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Refused);
        outcome.ReasonCode.Should().Be(DecisionCommitReasons.StepFailed);
        outcome.Detail.Should().Be(DecisionExec.CheckFaultDetail);
        outcome.Written.Should().BeEmpty();
        outcome.PossiblyWritten.Should().BeEmpty();
        outcome.Fault.Should().BeOfType<InvalidOperationException>();
        cores.Verify(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddTodo_TheFilingEntitySetReadThrowing_IsACheckThatCouldNotBeRun_NoCreateAttempted()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("no answer"));
        var cores = Cores();
        var parameters = new Dictionary<string, string?> { ["title"] = "t", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-11-02" };

        var outcome = await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, entities.Object)
            .ExecuteAsync(Request(parameters, null, MatterCore), CancellationToken.None);

        AssertCheckCouldNotBeRun(outcome, "add-todo");
        cores.Verify(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddTodo_ACreateThatThrows_StaysFailedAndMayHaveBeenApplied_MustNotFire()
    {
        // The create is outside the new try: the base's write catch still reports it as a possibly-written failure.
        var cores = Cores();
        cores.Setup(c => c.CreateChildAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<JsonElement>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("no answer"));
        var parameters = new Dictionary<string, string?> { ["title"] = "t", ["assignee"] = ContactId.ToString("D"), ["dueDate"] = "2026-11-02" };

        var outcome = await new AddTodoExecutor(Probe(CanCreate).Object, cores.Object, Entities())
            .ExecuteAsync(Request(parameters, null, MatterCore), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.ReasonCode.Should().Be(DecisionActionReasons.WriteFailed);
        outcome.Fault.Should().BeNull();
    }

    [Fact]
    public async Task RecordTheResponse_TheTimeZoneReadThrowing_IsACheckThatCouldNotBeRun_NoPatchSent()
    {
        var cores = Cores();
        cores.Setup(c => c.TodayForCallerAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("no answer"));
        var user = new FakeUserClient();

        var outcome = await new RecordTheResponseExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, cores.Object)
            .ExecuteAsync(Request(new() { ["response"] = "no-longer-needed" }, WorkAssignmentItem), CancellationToken.None);

        AssertCheckCouldNotBeRun(outcome, "record-the-response");
        user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task RecordTheResponse_APatchThatThrows_StaysFailedAndNamesTheItem_MustNotFire()
    {
        var cores = Cores();
        cores.Setup(c => c.TodayForCallerAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(new DateOnly(2026, 10, 9));
        var user = new FakeUserClient { PatchThrows = new TimeoutException("no answer") };

        var outcome = await new RecordTheResponseExecutor(Probe(CanWrite | AccessRights.AppendTo).Object, user, cores.Object)
            .ExecuteAsync(Request(new() { ["response"] = "no-longer-needed" }, WorkAssignmentItem), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Failed);
        outcome.PossiblyWritten.Should().ContainSingle().Which.Should().Be(WorkAssignmentItem with { Writer = DecisionRefWriter.Caller });
    }
}
