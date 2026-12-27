using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run-binding and run token): the family wizard's run-id rule
/// (<see cref="IpWizardRunBinding"/>) over its caller gate (<see cref="IpWizardCallerGate"/>), its run token
/// (<see cref="IpWizardRunTokenProtector"/>) and the engine question (<see cref="IEngineRunConfirmation"/>). Only a server-known run binds:
/// a token the preview issued for this family, basis, action and inputs, or an engine run with its open Confirm-gated intent. Every refusal
/// is the same answer, nothing is written, and the gate runs first, fresh, for whoever calls.
/// </summary>
/// <remarks>Module boundaries: Dataverse's answers for the caller (<see cref="CallerRecordAccessProbe"/>'s virtual questions), the approver
/// evaluator (<see cref="NotificationRecipientAccess"/>), the application's Dataverse (<see cref="IGenericEntityService"/>, Strict: any write
/// throws and is visible), the No Access decision (the gate's wall seam) and the engine (a fake modelling "the run's Confirm-gated intent,
/// still open, in the right family"). The Data Protection key ring is the in-memory ephemeral one. KEEP path: tests/integration/auth (ADR-038).</remarks>
public sealed class IpWizardRunBindingTests
{
    private const string CallerToken = "caller-token";
    private const string Action = "pct-national-phase";
    private static readonly Guid FamilyId = Guid.Parse("037b2a00-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherFamilyId = Guid.Parse("037b2a00-0000-4000-8000-0000000000f2");
    private static readonly Guid BasisId = Guid.Parse("037b2a00-0000-4000-8000-0000000000b0");
    private static readonly Guid CallerId = Guid.Parse("037b2a00-0000-4000-8000-00000000000a");
    private static readonly Guid ApproverId = Guid.Parse("037b2a00-0000-4000-8000-0000000000a9");
    private static readonly Guid EngineRun = Guid.Parse("037b2a00-0000-4000-8000-0000000000e1");
    private static readonly Guid OpenIntent = Guid.Parse("037b2a00-0000-4000-8000-0000000000c1");
    private static readonly Guid DecidedIntent = Guid.Parse("037b2a00-0000-4000-8000-0000000000c2");
    private static readonly Guid OtherIntent = Guid.Parse("037b2a00-0000-4000-8000-0000000000c3");
    private static readonly Guid SecondOpenIntent = Guid.Parse("037b2a00-0000-4000-8000-0000000000c4");

    /// <summary>A proposed member (task 037b engine path); the binding never reads its content, the commit's composition does.</summary>
    private static readonly EngineWizardProposalMember ProposedMember = new("US", "X", "key|US");
    private static readonly IpWizardRunInputs.InputsHash InputsHash = HashFor("US");
    private static readonly IpWizardRunInputs.InputsHash OtherInputsHash = HashFor("EP");
    private static readonly Guid TeamId = Guid.Parse("037b2a00-0000-4000-8000-0000000000aa");
    private static readonly Guid ContactId = Guid.Parse("037b2a00-0000-4000-8000-0000000000ac");

    private readonly FakeTimeProvider _time = new(TimeProvider.System.GetUtcNow());
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly Mock<CallerRecordAccessProbe> _probe;
    private readonly Mock<NotificationRecipientAccess> _recipients = NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Allowed);
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly FakeEngine _engine = new();
    private readonly List<Entity> _runRows = [];
    /// <summary>The caller's rights per (entity set, record) (uac-r2 pass 2, F3-b): a check aimed at the wrong record gets None.</summary>
    private readonly Dictionary<(string Set, Guid Id), AccessRights> _rights = new()
    {
        [("sprk_ipfamilies", FamilyId)] = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo,
        [("sprk_iprights", BasisId)] = AccessRights.Read | AccessRights.AppendTo,
        [("sprk_matters", MatterId)] = AccessRights.Read | AccessRights.AppendTo,
    };
    private static readonly Guid MatterId = Guid.Parse("037b2a00-0000-4000-8000-0000000000d1");
    private static readonly Guid OtherMatterId = Guid.Parse("037b2a00-0000-4000-8000-0000000000d2");
    private static readonly Guid OtherRightId = Guid.Parse("037b2a00-0000-4000-8000-0000000000e2");
    private readonly Dictionary<Guid, Entity> _users = [];
    private readonly HashSet<Guid> _faultingUsers = [];
    private readonly LineLogger _log = new();
    private SecureShareWallDecision _wall = new(SecureShareWallOutcome.NotWalled, []);

    /// <summary>The caller the token resolves to (the gate's caller); a test may name another.</summary>
    private Guid _tokenCaller = CallerId;

    public IpWizardRunBindingTests()
    {
        _probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        _probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, string set, Guid id, CancellationToken _) =>
                token == CallerToken && _rights.TryGetValue((set, id), out var r) ? r : AccessRights.None);
        _probe.Setup(p => p.CallerHoldsPrivilegeAsync(CallerToken, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _probe.Setup(p => p.GetCallerSystemUserIdAsync(CallerToken, It.IsAny<CancellationToken>())).ReturnsAsync(CallerId);

        _users[CallerId] = Person(CallerId);
        _users[ApproverId] = Person(ApproverId);
        _entities.Setup(e => e.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
                _faultingUsers.Contains(id)
                    ? throw new InvalidOperationException("systemuser With Id = " + id + " Does Not Exist")
                    : _users.TryGetValue(id, out var user) ? user : null!);
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                q.EntityName.Should().Be("sprk_ipwizardrun");
                var runId = (string)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_runid").Values.Single();
                var found = new EntityCollection();
                foreach (var row in _runRows.Where(r => (string)r["sprk_runid"] == runId))
                    found.Entities.Add(row);
                return found;
            });
    }

    private IpWizardRunTokenProtector Tokens() => new(_keys, _time);

    private IpWizardRunBinding Binding() => new(
        new WallGate(this), Tokens(), _engine,
        new IpWizardRunWriter(_entities.Object, new RecordOwnershipResolverDouble(), _time, NullLogger<IpWizardRunWriter>.Instance),
        _log.For<IpWizardRunBinding>());

    private static IpWizardGateSubject Subject(Guid? approver = null) =>
        new(FamilyId, BasisId, MatterId, approver is { } a ? [a] : [ApproverId], []);

    /// <summary>A real inputs hash (the only kind there is, K3): the server's hash of a one-member request at <paramref name="office"/>.</summary>
    private static IpWizardRunInputs.InputsHash HashFor(string office)
    {
        var request = new IpFamilyWizardRequest(BasisId, Action, [new IpFamilyWizardMemberRequest(office, ApprovedByUserId: ApproverId)]);
        var composed = new IpFamilyWizardMemberPreview(0, office, Guid.NewGuid(), IpWizardMemberStatus.Ready, null, null, Guid.NewGuid(), "X", BasisId,
            "national-phase", "key|" + office, "run|key|" + office, null, false, false, false, null, null, [], [], [], [], new Dictionary<string, string>(),
            ApproverId, null, null, null, []);
        return IpWizardRunInputs.InputsHash.Canonical.Of(FamilyId, BasisId, Action, request, [composed]).Hash;
    }

    private string Token(Guid? runId = null, Guid? family = null, Guid? basis = null, string action = Action, string? hash = null) =>
        Tokens().Issue(new IpWizardRunTokenPayload(IpWizardRunTokenProtector.PayloadVersion, runId ?? RunId, family ?? FamilyId, basis ?? BasisId,
            action, hash ?? InputsHash.Value)).Token;

    private static readonly Guid RunId = Guid.Parse("037b2a00-0000-4000-8000-0000000000a1");

    private static IpWizardBindRequest ByToken(string? token, IpWizardRunInputs.InputsHash? hash = null) =>
        new(CallerToken, Subject(), Action, hash ?? InputsHash, token, null, null);

    /// <summary>The engine path's request (task 037b, stricter form): the family only, no action or hash; the commit's composition of the
    /// proposal is <see cref="ComposeProposal"/>.</summary>
    private IpWizardBindRequest ByEngine(Guid run, Guid? intent) =>
        new(CallerToken, new IpWizardGateSubject(FamilyId, Guid.Empty, null, [], []), string.Empty, null, null, run, intent)
        {
            EngineCompose = ComposeProposal,
        };

    /// <summary>What the commit's composition answers (null: not composable); by default the subject of the proposal's basis right with its approver.</summary>
    private Func<EngineRunConfirmationResult.Known, IpWizardEngineComposed?> _composed = known =>
        new IpWizardEngineComposed(Subject() with { BasisRightId = known.Proposal.BasisRightId }, known.WizardAction, InputsHash);

    private readonly List<EngineRunConfirmationResult.Known> _composedFor = [];

    private Task<IpWizardEngineComposed?> ComposeProposal(EngineRunConfirmationResult.Known known, CancellationToken ct)
    {
        _composedFor.Add(known);
        return Task.FromResult(_composed(known));
    }

    private static Entity Person(Guid id, bool disabled = false, bool external = false) => new("systemuser", id)
    {
        ["isdisabled"] = disabled,
        ["accessmode"] = new OptionSetValue(0),
        ["sprk_isexternal"] = external,
    };

    private void NothingWasWritten() =>
        _entities.Invocations.Should().NotContain(i => i.Method.Name.StartsWith("Create", StringComparison.Ordinal)
                                                       || i.Method.Name.StartsWith("Update", StringComparison.Ordinal)
                                                       || i.Method.Name.StartsWith("Delete", StringComparison.Ordinal)
                                                       || i.Method.Name.StartsWith("Associate", StringComparison.Ordinal));

    // =====================================================================================
    // Must not fire
    // =====================================================================================

    [Fact]
    public async Task BindAsync_AValidTokenForTheSameInputs_IsBindable_AndAgainOnRetry()
    {
        var token = Token();

        var first = await Binding().BindAsync(ByToken(token), CancellationToken.None);
        var retry = await Binding().BindAsync(ByToken(token), CancellationToken.None);

        (first with { Run = null }).Should().Be(new IpWizardBindResult(true, RunId, false, IpWizardBindStage.None, "bindable"));
        first.Run.Should().NotBeNull();
        (first.Run!.RunId, first.Run.FamilyId, first.Run.BasisRightId, first.Run.Action, first.Run.CallerId, first.Run.RowExists)
            .Should().Be((RunId, FamilyId, BasisId, Action, CallerId, false), "task 037b b2b (K4): the bound run carries what the gate and handle checked");
        first.Run.InputsHash.Should().BeSameAs(InputsHash);
        (retry with { Run = null }).Should().Be(first with { Run = null }, "a retry after a timeout binds the same run");
        NothingWasWritten();
    }

    [Fact]
    public async Task BindAsync_AValidTokenWhoseRunRowMatches_IsBindable_WithTheRowFound_NeverThePerson()
    {
        _runRows.Add(RunRow(FamilyId, InputsHash.Value, requestedBy: Guid.NewGuid()));

        var result = await Binding().BindAsync(ByToken(Token()), CancellationToken.None);

        result.Bindable.Should().BeTrue("a row binds to (family, run id, basis, action, inputs), not to the person who started it");
        result.RunRowExists.Should().BeTrue();
        NothingWasWritten();
    }

    [Fact]
    public async Task BindAsync_AnOpenConfirmGatedEngineIntentOfThisFamily_IsBindable()
    {
        var derived = EngineWizardRunId.Derive(EngineRun, OpenIntent);

        var result = await Binding().BindAsync(ByEngine(EngineRun, OpenIntent), CancellationToken.None);

        // Task 037b engine path (stricter form item 1): the binding uses only the engine's derived wizard run id, never the engine run id.
        (result with { Run = null }).Should().Be(new IpWizardBindResult(true, derived, false, IpWizardBindStage.None, "bindable"));
        derived.Should().NotBe(EngineRun);
        (result.Run!.RunId, result.Run.FamilyId, result.Run.BasisRightId, result.Run.Action, result.Run.CallerId)
            .Should().Be((derived, FamilyId, BasisId, Action, CallerId), "the bound run is the composition's: proposal basis, engine action, gate caller");
        result.Run.InputsHash.Should().BeSameAs(InputsHash, "the run's hash is the composition's");
        _engine.Asked.Should().ContainSingle().Which.Should().Be((EngineRun, FamilyId, OpenIntent, CallerId), "the engine is told the gate's caller");
        _composedFor.Should().ContainSingle("the commit composes only after the engine answered Known");
        NothingWasWritten();
    }

    // uac-r2 b2b pass 2 (precondition for rules-engine task 406): the engine is asked with the caller the gate resolved under the caller's
    // token, the same id the bound run carries as its starter, so the engine can answer Known only for the intent's confirmer.
    [Fact]
    public async Task BindAsync_EnginePath_TellsTheEngineTheGatesCaller_TheBoundRunsStarter()
    {
        var gateCaller = Guid.Parse("037b2a00-0000-4000-8000-0000000000ca");
        _users[gateCaller] = Person(gateCaller);
        _tokenCaller = gateCaller;
        _probe.Setup(p => p.GetCallerSystemUserIdAsync(CallerToken, It.IsAny<CancellationToken>())).ReturnsAsync(gateCaller);

        var result = await Binding().BindAsync(ByEngine(EngineRun, OpenIntent), CancellationToken.None);

        result.Bindable.Should().BeTrue(result.ReasonCode);
        result.Run!.CallerId.Should().Be(gateCaller);
        _engine.Asked.Should().ContainSingle().Which.Caller.Should().Be(result.Run.CallerId, "the engine is asked about the bound run's starter")
            .And.NotBe(Guid.Empty);
    }

    [Fact]
    public async Task BindAsync_TwoIntentsOfOneEngineRun_BindTwoDistinctDerivedRuns_NeitherTheEngineRun()
    {
        var one = await Binding().BindAsync(ByEngine(EngineRun, OpenIntent), CancellationToken.None);
        var two = await Binding().BindAsync(ByEngine(EngineRun, SecondOpenIntent), CancellationToken.None);

        one.Bindable.Should().BeTrue();
        two.Bindable.Should().BeTrue();
        one.RunId.Should().Be(EngineWizardRunId.Derive(EngineRun, OpenIntent)).And.NotBe(two.RunId).And.NotBe(EngineRun);
        two.RunId.Should().Be(EngineWizardRunId.Derive(EngineRun, SecondOpenIntent)).And.NotBe(EngineRun);
    }

    [Fact]
    public async Task BindAsync_OnTheEnginePath_TheFullGateRunsFresh_OnTheComposedSubject()
    {
        _rights[("sprk_iprights", OtherRightId)] = AccessRights.Read; // the proposal's basis right: Read but no AppendTo
        _engine.RightId = OtherRightId;

        var result = await Binding().BindAsync(ByEngine(EngineRun, OpenIntent), CancellationToken.None);

        result.Bindable.Should().BeFalse();
        result.RefusedAt.Should().Be(IpWizardBindStage.Gate, "the family-scope gate passed; the full gate on the composed subject refused");
        _composedFor.Should().ContainSingle();
        NothingWasWritten();
    }

    // =====================================================================================
    // Must fire: the run handle (the gate passed)
    // =====================================================================================

    public static TheoryData<string> RunRefusals() =>
    new()
    {
        "a tampered token", "an expired token", "another family's token", "another basis right's token", "another action's token",
        "inputs drift", "a raw GUID with no token and no engine intent", "a token and an engine run", "an unknown engine run",
        "another intent on the same run", "a decided intent", "an engine run with no intent", "a run row bound to another family",
        "a token protected under another purpose", "an engine run for another basis right", "an engine run whose intent proposes another action",
        "an engine answer naming another run", "an engine answer naming another family", "an engine answer naming another intent",
        // Task 037b engine path (stricter form): the derived run id, the proposal and the composition.
        "a wizard run id that is not the derivation", "the engine run id as the wizard run id", "a run right that is not the proposal's basis",
        "an empty proposal", "a proposal the commit cannot compose", "a composition naming another action", "a composition on another family",
        "an engine handle with no composition",
    };

    private IpWizardBindRequest RunCase(string because)
    {
        switch (because)
        {
            case "a tampered token":
                var token = Token();
                var flipped = token[^5] == 'A' ? 'B' : 'A';
                return ByToken(token[..^5] + flipped + token[^4..]);
            case "an expired token":
                var issued = Token();
                _time.Advance(IpWizardRunTokenProtector.Lifetime + TimeSpan.FromSeconds(1));
                return ByToken(issued);
            case "another family's token": return ByToken(Token(family: OtherFamilyId));
            case "another basis right's token": return ByToken(Token(basis: Guid.NewGuid()));
            case "another action's token": return ByToken(Token(action: "divisional"));
            case "inputs drift": return ByToken(Token(), hash: OtherInputsHash);
            case "a raw GUID with no token and no engine intent": return ByToken(RunId.ToString("D"));
            case "a token and an engine run": return ByToken(Token()) with { EngineRunId = EngineRun, EngineIntentId = OpenIntent };
            case "an unknown engine run": return ByEngine(Guid.NewGuid(), OpenIntent);
            case "another intent on the same run": return ByEngine(EngineRun, OtherIntent);
            case "a decided intent": return ByEngine(EngineRun, DecidedIntent);
            case "an engine run with no intent": return ByEngine(EngineRun, null);
            case "a run row bound to another family":
                _runRows.Add(RunRow(OtherFamilyId, InputsHash.Value, requestedBy: CallerId));
                return ByToken(Token());
            case "a token protected under another purpose":
                var other = _keys.CreateProtector("Some.Other.Purpose").ToTimeLimitedDataProtector();
                var payload = JsonSerializer.SerializeToUtf8Bytes(new IpWizardRunTokenPayload(1, RunId, FamilyId, BasisId, Action, InputsHash.Value));
                return ByToken(System.Buffers.Text.Base64Url.EncodeToString(other.Protect(payload, _time.GetUtcNow().AddMinutes(5))));
            case "an engine run for another basis right":
                // The run is about another right than the proposal's basis (an engine run's right the full gate would also refuse).
                _engine.RightId = Guid.NewGuid();
                _engine.Proposal = new EngineWizardProposal(BasisId, [ProposedMember]);
                return ByEngine(EngineRun, OpenIntent);
            case "an engine run whose intent proposes another action":
                // The engine path's action is the intent's (stricter form): one the wizard does not know refuses.
                _engine.WizardAction = "not-a-wizard-action";
                return ByEngine(EngineRun, OpenIntent);
            case "a wizard run id that is not the derivation":
                _engine.WizardRunId = Guid.NewGuid();
                return ByEngine(EngineRun, OpenIntent);
            case "the engine run id as the wizard run id":
                _engine.WizardRunId = EngineRun;
                return ByEngine(EngineRun, OpenIntent);
            case "a run right that is not the proposal's basis":
                _engine.Proposal = new EngineWizardProposal(OtherRightId, [ProposedMember]);
                return ByEngine(EngineRun, OpenIntent);
            case "an empty proposal":
                _engine.Proposal = new EngineWizardProposal(BasisId, []);
                return ByEngine(EngineRun, OpenIntent);
            case "a proposal the commit cannot compose":
                _composed = _ => null;
                return ByEngine(EngineRun, OpenIntent);
            case "a composition naming another action":
                _composed = known => new IpWizardEngineComposed(Subject(), "divisional", InputsHash);
                return ByEngine(EngineRun, OpenIntent);
            case "a composition on another family":
                _composed = known => new IpWizardEngineComposed(Subject() with { FamilyId = OtherFamilyId }, known.WizardAction, InputsHash);
                return ByEngine(EngineRun, OpenIntent);
            case "an engine handle with no composition":
                return ByEngine(EngineRun, OpenIntent) with { EngineCompose = null };
            // uac-r2 pass 2 (F3-a): each comparison of the engine answer, on its own.
            case "an engine answer naming another run":
                _engine.AnswerRunId = Guid.NewGuid();
                return ByEngine(EngineRun, OpenIntent);
            case "an engine answer naming another family":
                _engine.AnswerFamilyId = Guid.NewGuid();
                return ByEngine(EngineRun, OpenIntent);
            case "an engine answer naming another intent":
                _engine.AnswerIntentId = Guid.NewGuid();
                return ByEngine(EngineRun, OpenIntent);
            default: throw new ArgumentOutOfRangeException(nameof(because));
        }
    }

    [Theory]
    [MemberData(nameof(RunRefusals))]
    public async Task BindAsync_AHandleTheServerDoesNotKnowForThisRun_IsTheOneRefusal_NothingWritten(string because)
    {
        var request = RunCase(because);

        var result = await Binding().BindAsync(request, CancellationToken.None);

        result.Bindable.Should().BeFalse(because);
        result.RunId.Should().BeEmpty("a refusal names no run");
        result.RunRowExists.Should().BeFalse("a refusal says nothing about a row");
        result.RefusedAt.Should().Be(IpWizardBindStage.Run, "the gate passed; the handle was refused");
        NothingWasWritten();
    }

    // =====================================================================================
    // Must fire: the gate (fresh, first)
    // =====================================================================================

    public static TheoryData<string> GateRefusals() =>
    new()
    {
        "no Write on the family", "no AppendTo on the basis right", "no Create privilege", "no AppendTo on the matter", "a walled caller",
        "an unverifiable wall", "a disabled caller", "an external caller", "an approver no longer allowed to read the family",
        "an approver who is disabled", "an approver who is an application user", "an approver whose check faults", "no caller token",
        "no Read on the basis right (AppendTo only)", "a contact approver", "a team approver", "an approver whose systemuser read faults",
        "Write on the basis right but not on the family", "Read and AppendTo on another right but not the basis", "no prvCreatesprk_ipright",
        "AppendTo on another matter but not the given one",
    };

    private IpWizardBindRequest GateCase(string because, IpWizardBindRequest valid)
    {
        switch (because)
        {
            case "no Write on the family": _rights[("sprk_ipfamilies", FamilyId)] = AccessRights.Read | AccessRights.AppendTo; break;
            case "no AppendTo on the basis right": _rights[("sprk_iprights", BasisId)] = AccessRights.Read; break;
            case "no Create privilege":
                _probe.Setup(p => p.CallerHoldsPrivilegeAsync(CallerToken, "prvCreatesprk_iprightlink", It.IsAny<CancellationToken>())).ReturnsAsync(false);
                break;
            case "no AppendTo on the matter": _rights[("sprk_matters", MatterId)] = AccessRights.Read; break;
            // uac-r2 pass 2 (F3-b): each check aimed at its own record and privilege.
            case "Write on the basis right but not on the family":
                _rights[("sprk_ipfamilies", FamilyId)] = AccessRights.Read | AccessRights.AppendTo;
                _rights[("sprk_iprights", BasisId)] = AccessRights.Read | AccessRights.AppendTo | AccessRights.Write;
                break;
            case "Read and AppendTo on another right but not the basis":
                _rights[("sprk_iprights", BasisId)] = AccessRights.None;
                _rights[("sprk_iprights", OtherRightId)] = AccessRights.Read | AccessRights.AppendTo;
                break;
            case "no prvCreatesprk_ipright":
                _probe.Setup(p => p.CallerHoldsPrivilegeAsync(CallerToken, "prvCreatesprk_ipright", It.IsAny<CancellationToken>())).ReturnsAsync(false);
                break;
            case "AppendTo on another matter but not the given one":
                _rights[("sprk_matters", MatterId)] = AccessRights.Read;
                _rights[("sprk_matters", OtherMatterId)] = AccessRights.Read | AccessRights.AppendTo;
                break;
            case "a walled caller": _wall = new SecureShareWallDecision(SecureShareWallOutcome.Walled, [Guid.NewGuid()]); break;
            case "an unverifiable wall": _wall = new SecureShareWallDecision(SecureShareWallOutcome.Unverifiable, [], "fault"); break;
            case "a disabled caller": _users[CallerId] = Person(CallerId, disabled: true); break;
            case "an external caller": _users[CallerId] = Person(CallerId, external: true); break;
            case "an approver no longer allowed to read the family":
                _recipients.Setup(r => r.CheckAsync(ApproverId, "sprk_ipfamily", FamilyId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(NotificationRecipientDecision.Refused);
                break;
            case "an approver who is disabled": _users[ApproverId] = Person(ApproverId, disabled: true); break;
            case "an approver who is an application user":
                _users[ApproverId] = Person(ApproverId);
                _users[ApproverId]["applicationid"] = Guid.NewGuid();
                break;
            case "an approver whose check faults":
                _recipients.Setup(r => r.CheckAsync(ApproverId, "sprk_ipfamily", FamilyId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(NotificationRecipientDecision.Unverified);
                break;
            case "no caller token": return valid with { CallerToken = null };
            case "no Read on the basis right (AppendTo only)": _rights[("sprk_iprights", BasisId)] = AccessRights.AppendTo; break;
            case "a contact approver": return valid with { Subject = valid.Subject with { ApproverContactIds = [ContactId] } };
            case "a team approver": return valid with { Subject = valid.Subject with { ApproverUserIds = [TeamId] } };
            case "an approver whose systemuser read faults":
                _faultingUsers.Add(TeamId);
                return valid with { Subject = valid.Subject with { ApproverUserIds = [TeamId] } };
            default: throw new ArgumentOutOfRangeException(nameof(because));
        }

        return valid;
    }

    [Theory]
    [MemberData(nameof(GateRefusals))]
    public async Task BindAsync_AGateFailureWithAValidToken_GetsTheGateAnswer_BeforeTheTokenIsRead_NothingWritten(string because)
    {
        var request = GateCase(because, ByToken(Token()));

        var result = await Binding().BindAsync(request, CancellationToken.None);

        result.Should().Be(IpWizardBindResult.Refused(IpWizardBindStage.Gate, result.ReasonCode), because);
        _entities.Invocations.Should().NotContain(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync),
            "the run table is never looked at for a caller the gate refused");
        NothingWasWritten();
    }

    public static TheoryData<string> NotUserApprovers() => new() { "a contact approver", "a team approver", "an approver whose systemuser read faults" };

    [Theory]
    [MemberData(nameof(NotUserApprovers))]
    public async Task BindAsync_AnApproverWhoIsNotAUser_IsRefusedWithTheIneligibleUserCode(string because)
    {
        // uac-r2 b2a ruling K5: R1 has user approvers only; a contact or a team is refused, fail closed, like a disabled user.
        _users[ApproverId] = Person(ApproverId, disabled: true);
        var disabled = await Binding().BindAsync(ByToken(Token()), CancellationToken.None);
        _users[ApproverId] = Person(ApproverId);

        var result = await Binding().BindAsync(GateCase(because, ByToken(Token())), CancellationToken.None);

        result.Should().Be(IpWizardBindResult.Refused(IpWizardBindStage.Gate, IpWizardCallerGate.ApproverNotEligible), because);
        disabled.ReasonCode.Should().Be(result.ReasonCode, "the same per-member code as an ineligible user");
    }

    [Fact]
    public async Task BindAsync_TheTokens_NeverAppearInAnyLogLine_OnRefusalOrSuccess()
    {
        // uac-r2 b2a review F3.5: the run token and the caller's token are never logged (refusal at the gate, at the run, and a bind).
        var token = Token();
        var success = await Binding().BindAsync(ByToken(token), CancellationToken.None);
        var runRefusal = await Binding().BindAsync(ByToken(token, hash: OtherInputsHash), CancellationToken.None);
        _faultingUsers.Add(ApproverId);
        var gateRefusal = await Binding().BindAsync(ByToken(token), CancellationToken.None);

        success.Bindable.Should().BeTrue();
        runRefusal.RefusedAt.Should().Be(IpWizardBindStage.Run);
        gateRefusal.RefusedAt.Should().Be(IpWizardBindStage.Gate);
        _log.Lines.Should().HaveCountGreaterThanOrEqualTo(3, "each outcome logs");
        _log.Lines.Should().NotContain(l => l.Contains(token, StringComparison.Ordinal) || l.Contains(CallerToken, StringComparison.Ordinal));
        _log.Lines.Should().NotContain(l => l.Contains(RunId.ToString("D"), StringComparison.OrdinalIgnoreCase), "at most a run reference");
    }

    [Fact]
    public void TheWizardRequest_ThePreview_AndAnIssuedToken_PrintWithTheRunTokenRedacted()
    {
        // uac-r2 pass 2 (K3).
        var issued = Tokens().Issue(new IpWizardRunTokenPayload(IpWizardRunTokenProtector.PayloadVersion, RunId, FamilyId, BasisId, Action, InputsHash.Value));
        var request = new IpFamilyWizardRequest(BasisId, Action, [new IpFamilyWizardMemberRequest("US")], RunToken: issued.Token);
        var preview = new IpFamilyWizardPreview(RunId.ToString("D"), BasisId, FamilyId, Action, null, [], [], issued.Token, issued.ExpiresOn);

        foreach (var printed in new[] { request.ToString(), preview.ToString(), issued.ToString() })
            printed.Should().NotContain(issued.Token).And.Contain(IpWizardBindRequest.Redacted);
        request.Should().Be(request with { }, "equality is unchanged");
    }

    [Fact]
    public void ABindRequest_PrintsWithBothTokensRedacted()
    {
        // uac-r2 b2a review K4.
        var token = Token();

        var printed = ByToken(token).ToString();

        printed.Should().NotContain(token).And.NotContain(CallerToken).And.Contain(IpWizardBindRequest.Redacted);
        printed.Should().Contain(Action, "the rest of the request still prints");
        (ByToken(null) with { CallerToken = null }).ToString().Should().Contain("CallerToken = null").And.Contain("RunToken = null");
    }

    [Fact]
    public async Task BindAsync_AGateFailureWithAnEngineHandle_NeverAsksTheEngine()
    {
        _rights[("sprk_ipfamilies", FamilyId)] = AccessRights.Read;

        var result = await Binding().BindAsync(ByEngine(EngineRun, OpenIntent), CancellationToken.None);

        result.RefusedAt.Should().Be(IpWizardBindStage.Gate);
        _engine.Asked.Should().BeEmpty("the engine is asked only for a caller who passed the gate");
    }

    [Fact]
    public async Task BindAsync_PersonBReplayingAsToken_PassesOnlyOnBsOwnFreshChecks()
    {
        var token = Token();
        _probe.Setup(p => p.GetCallerRightsAsync("b-token", It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read);

        var b = await Binding().BindAsync(ByToken(token) with { CallerToken = "b-token" }, CancellationToken.None);

        b.RefusedAt.Should().Be(IpWizardBindStage.Gate, "A's pass never carries over: B without Write on the family is refused");
    }

    // =====================================================================================
    // The one refusal
    // =====================================================================================

    [Fact]
    public async Task Refusal_IsTheRecordFiltersForbiddenForAnUnreachableFamily_NamingNothing()
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        context.Response.Body = new MemoryStream();

        await IpWizardCallerGate.Refusal("trace-1").ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        body.Should().Contain(RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode)
            .And.Contain(RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail)
            .And.NotContain(FamilyId.ToString("D")).And.NotContain(RunId.ToString("D"));
    }

    // =====================================================================================
    // Doubles
    // =====================================================================================

    private static Entity RunRow(Guid family, string hash, Guid requestedBy) => new("sprk_ipwizardrun", Guid.NewGuid())
    {
        ["sprk_runid"] = RunId.ToString("D"),
        ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family),
        ["sprk_basisrightid"] = new EntityReference("sprk_ipright", BasisId),
        ["sprk_action"] = Action,
        ["sprk_createdbyperson"] = new EntityReference("systemuser", requestedBy),
        ["sprk_inputs"] = "{}",
        ["sprk_inputshash"] = hash,
        ["sprk_membercount"] = 1,
        ["sprk_status"] = new OptionSetValue(100000000),
    };

    /// <summary>The gate with its No Access seam answering the test's decision.</summary>
    private sealed class WallGate(IpWizardRunBindingTests t) : IpWizardCallerGate(
        t._probe.Object, null!, t._recipients.Object, t._entities.Object, t._log.For<IpWizardCallerGate>())
    {
        internal override Task<SecureShareWallDecision> CallerWallAsync(Guid callerId, Guid familyId, CancellationToken ct)
        {
            callerId.Should().Be(t._tokenCaller, "the wall is asked for the caller resolved from the token");
            familyId.Should().Be(FamilyId);
            return Task.FromResult(t._wall);
        }
    }

    /// <summary>The engine: Known only for the run's open Confirm-gated intent, in the right family; a decided intent is not open.</summary>
    private sealed class FakeEngine : IEngineRunConfirmation
    {
        /// <summary>Every question, with the caller the binding named (uac-r2 b2b pass 2: the gate's caller).</summary>
        public List<(Guid Run, Guid Family, Guid Intent, Guid Caller)> Asked { get; } = [];

        /// <summary>The basis right the engine's run is about (another one: uac-r2 b2a review F4).</summary>
        public Guid RightId { get; set; } = BasisId;

        /// <summary>The wizard action the intent proposes (another one: uac-r2 b2a pass 2, F4).</summary>
        public string WizardAction { get; set; } = Action;

        /// <summary>Answer Known naming another run, family or intent than asked (uac-r2 pass 2, F3-a); null echoes what was asked.</summary>
        public Guid? AnswerRunId { get; set; }

        public Guid? AnswerFamilyId { get; set; }

        public Guid? AnswerIntentId { get; set; }

        /// <summary>The wizard run id the engine derives (task 037b engine path); null answers the derivation of the asked run and intent.</summary>
        public Guid? WizardRunId { get; set; }

        /// <summary>The intent's proposal (task 037b engine path); null answers one member on <see cref="RightId"/>.</summary>
        public EngineWizardProposal? Proposal { get; set; }

        public Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct)
        {
            Asked.Add((runId, familyId, intentId, callerSystemUserId));
            return Task.FromResult(runId == EngineRun && familyId == FamilyId && (intentId == OpenIntent || intentId == SecondOpenIntent)
                ? new EngineRunConfirmationResult.Known(AnswerRunId ?? runId, Guid.NewGuid(), RightId, AnswerFamilyId ?? familyId, AnswerIntentId ?? intentId, WizardAction,
                    WizardRunId ?? EngineWizardRunId.Derive(runId, intentId), Proposal ?? new EngineWizardProposal(RightId, [ProposedMember]))
                : EngineRunConfirmationResult.NotKnown);
        }
    }

    /// <summary>Every log line the binding and its gate write: the formatted message, each structured value and the exception, as text.</summary>
    private sealed class LineLogger
    {
        public List<string> Lines { get; } = [];

        public ILogger<T> For<T>() => new Typed<T>(this);

        private sealed class Typed<T>(LineLogger owner) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var values = state as IEnumerable<KeyValuePair<string, object?>> ?? [];
                owner.Lines.Add(string.Join(" | ", [formatter(state, exception), .. values.Select(v => $"{v.Key}={v.Value}"), exception?.ToString() ?? string.Empty]));
            }
        }
    }
}
