using System.Reflection;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405n (uac-r2 2026-12-22): a write of one renewal period needs a <c>RenewalWriteProof</c>, and only the renewal guard makes
/// one. The type holds what a type can: one proof, one write, for one right, run, slot and period. This IL scan of <c>Sprk.Bff.Api</c> holds the rest:
/// <list type="number">
/// <item>Only the guard's pass creates a proof (<c>Give</c>). The type is sealed, with one private constructor and no clone.</item>
/// <item>Only the guard's pass calls W3's state read, and only the raise calls W3's write. The lists are those of
/// <see cref="IpRenewalPeriodWriterCallerGuardTests"/>, which also holds W3's own inner path.</item>
/// <item>The methods that may use a proof (<c>SpendAsync</c>) are <see cref="AllowedSpenders"/>, each with its reason.</item>
/// <item>Every method that can create an engine Event, write a date of one, confirm a held one or plan a held one again is in <see cref="TaskWriters"/>, with
/// its reason. One that can do so for a renewal Task names the step in which it takes the proof, and must call that step. A method that is not listed fails, so a
/// new path says how it takes a proof, or why it needs none.</item>
/// <item>A held renewal item has one way for every evaluation (<see cref="HeldItemCallers"/>): the loop over a plan's intents, which an ordinary run and a check
/// pass share, and the plan of such an item is read by the two methods named there.</item>
/// </list>
/// <para><b>Order.</b> This guard pins which member calls which. That the step comes before the write, for every renewal Task, is tested by the path tests: the
/// executor faults on a renewal Task without a proof, and each path has its own class (<c>RenewalExecutorGuardTests</c>, <c>RenewalHeldItemTests</c>,
/// <c>RecalculationRenewalGuardTests</c>, <c>ClosureConfirmRenewalTests</c>, <c>HeldChangeAcceptRenewalTests</c>). Reflection and <c>dynamic</c> are for code review. The writer's
/// methods that close an Event or mark it missed write no date and create nothing; <c>RenewalTaskCloseGuardCensusTests</c> holds the closes.</para>
/// Enforced by: this guard (Stop hook and CI), with a must-fire control for each rule (as a call; for the proof also as a lambda and a method group; a listed
/// writer without its step) and must-not-fire controls (the real assembly; a member that only holds a proof, and one that only names the writes).
/// </summary>
public sealed class RenewalWriteProofGuardTests
{
    private const string CoreNs = "Sprk.Bff.Api.Services.Rules.Execution.Core";
    private const string Proof = CoreNs + ".RenewalWriteProof";
    private const string Executor = CoreNs + ".PlanExecutor";
    private const string Request = "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest";
    private const string ExecutionNs = "Sprk.Bff.Api.Services.Rules.Execution";
    private const string Creator = ExecutionNs + ".IEngineEventCreator";
    private const string Writer = ExecutionNs + ".EngineEventWriter";
    private const string Fields = ExecutionNs + ".Outcomes.Fields.UpdateFieldHandler";
    private const string Route = ExecutionNs + ".EngineRunRoute";
    private const string Recalculation = "Sprk.Bff.Api.Services.Rules.Recalculation";
    private const string Token = "System.Threading.CancellationToken";

    internal static readonly MemberSig Give = Sig(Proof, "Give", "System.Guid", "System.Guid", "System.String", "System.Int32",
        IpRenewalPeriodWriterCallerGuardTests.RowState, "System.Collections.Generic.IReadOnlyDictionary`2<System.Guid,System.String>",
        "System.Func`2<System.Threading.CancellationToken,System.Threading.Tasks.Task>",
        "System.Func`2<System.Threading.CancellationToken,System.Threading.Tasks.Task`1<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalPeriodRowState>>");

    internal static readonly MemberSig Spend = Sig(Proof, "SpendAsync", "System.Guid", "System.Guid", "System.String", "System.Int32", Token);

    /// <summary>The executor's step before a renewal Task's create.</summary>
    internal static readonly MemberSig BeforePeriodTask = Sig(Executor, "BeforePeriodTaskAsync",
        Request, "Spaarke.Rules.Plans.CreateTaskIntent", "System.Int32", "System.Nullable`1<" + Executor + "/HeldUpdate>", Proof, Token);

    /// <summary>
    /// Task 405n slice 2b: one try of a recalculation to write one date of a renewal Task. It answers the row version the pass read, and the field write that
    /// follows is conditional on it, so a proof reaches exactly one conditional write.
    /// </summary>
    internal static readonly MemberSig RecalculationTurn = Sig("Sprk.Bff.Api.Services.Rules.Recalculation.RenewalTaskWrites", "NextAsync",
        "Sprk.Bff.Api.Services.Rules.Recalculation.ChangeSetItem", Token);

    /// <summary>
    /// Task 405n slice 2c: the last step before a held renewal item is confirmed or accepted. The one write that follows is conditional on the versions the pass
    /// read (<c>HeldRenewalItem.VersionOf</c>).
    /// </summary>
    internal static readonly MemberSig HeldItemReady = Sig("Sprk.Bff.Api.Services.Rules.Evaluation.HeldRenewalItem", "ReadyAsync", Token);

    /// <summary>
    /// Task 405n slices 2e and 2g: an evaluation, ordinary or a check pass, plans one held Task of the period again. It takes the same step before its write as a create does, and its one write is
    /// conditional on the version the pass read (<c>EngineEventWriter.PlanHeldItemAgainAsync</c>, whose only caller it is).
    /// </summary>
    internal static readonly MemberSig UpdateHeldItem = Sig(Executor, "UpdateHeldItemAsync",
        Request, "Sprk.Bff.Api.Services.Rules.Execution.EngineRunRoute", "Spaarke.Rules.Plans.CreateTaskIntent", "Spaarke.Rules.Model.ContentGate",
        Executor + "/JudgedItem", CoreNs + ".RenewalRightGuard/Session", "System.Int32", Executor + "/PeriodChoice",
        "System.Collections.Generic.List`1<Sprk.Bff.Api.Services.Rules.Evaluation.RunDiagnostic>", Token);

    /// <summary>
    /// Task 405ap: the executor's last step for one open renewal Task that is there already: whether its description says that an instruction was not applied. It takes the proof and the period's
    /// row itself, and its one write is conditional on the version the pass read.
    /// </summary>
    internal static readonly MemberSig TellTask = Sig(Executor, "TellTaskAsync",
        Request, "Sprk.Bff.Api.Services.Rules.Execution.EngineRunRoute", CoreNs + ".RenewalRightGuard/Session", "Spaarke.Rules.Plans.RaiseRenewalIntent",
        "Sprk.Bff.Api.Services.Rules.Execution.VerifiedEngineRow", "System.Boolean", Executor + "/PeriodChoice",
        "System.Collections.Generic.List`1<Sprk.Bff.Api.Services.Rules.Evaluation.RunDiagnostic>", Token);

    /// <summary>Task 405n slice 2g: what an evaluation does with the held items of a period's Task; the only way to <see cref="UpdateHeldItem"/>.</summary>
    internal static readonly MemberSig HeldItem = Sig(Executor, "HeldItemAsync",
        Request, "Sprk.Bff.Api.Services.Rules.Execution.EngineRunRoute", "Spaarke.Rules.Plans.CreateTaskIntent", "Spaarke.Rules.Model.ContentGate",
        CoreNs + ".RenewalRightGuard/Session", "System.Int32", "Sprk.Bff.Api.Services.Rules.Evaluation.RenewalInputsNow", Executor + "/PeriodChoice",
        "System.Collections.Generic.List`1<Sprk.Bff.Api.Services.Rules.Evaluation.RunDiagnostic>", Token);

    /// <summary>Task 405n slice 2g: the plan of a held renewal item, whose run may be another Action's of the same right.</summary>
    internal static readonly MemberSig ReadPlanOfItem = Sig("Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder", "ReadPlanOfItemAsync",
        "Sprk.Bff.Api.Services.Rules.Execution.VerifiedEngineRow", "System.Guid", "System.Guid", Token);

    /// <summary>The steps of a held renewal item that have no proof of their own, and every method that may call each, with its reason.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, IReadOnlyDictionary<MemberSig, string>> HeldItemCallers = new Dictionary<MemberSig, IReadOnlyDictionary<MemberSig, string>>
    {
        [HeldItem] = new Dictionary<MemberSig, string>
        {
            [Sig(Executor, "ExecuteAsync", Request, Token)] = "the one loop over a plan's intents, for both callers: an ordinary run (no CheckPeriod) and a check pass",
        },
        [UpdateHeldItem] = new Dictionary<MemberSig, string>
        {
            [HeldItem] = "the item that is out of date and the engine's to update",
        },
        [ReadPlanOfItem] = new Dictionary<MemberSig, string>
        {
            [Sig(Executor, "JudgeAsync", Request, CoreNs + ".RenewalRightGuard/Session", "Spaarke.Rules.Plans.CreateTaskIntent", "System.Int32", CoreNs + ".HeldPeriodItem",
                "Sprk.Bff.Api.Services.Rules.Evaluation.RenewalInputsNow", Token)] = "what an item was planned from, before it is updated",
            [Sig("Sprk.Bff.Api.Services.Rules.Closures.ClosureService", "ReadStoredPlanAsync", "Microsoft.Xrm.Sdk.Entity", "System.Guid", "System.Guid", Token,
                "Sprk.Bff.Api.Services.Rules.Execution.VerifiedEngineRow")] = "the confirmation of a renewal period's item",
        },
    };

    /// <summary>The methods that may use a proof, and what for.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, string> AllowedSpenders = new Dictionary<MemberSig, string>
    {
        [IpRenewalPeriodWriterCallerGuardTests.RaiseRenewalRaise] = "the period's row: the one call of W3's write, with the row state the proof carries",
        [BeforePeriodTask] = "the executor's last step before it creates a renewal Task or plans a held one again: the lease, and the period's row once more",
        [RecalculationTurn] = "one try of a recalculation's apply or rollback to write one date of an existing renewal Task, at the version the proof names",
        [TellTask] = "the executor's one write of an open renewal Task's description (task 405ap): no date, at the version the proof names",
        [HeldItemReady] = "the last step before a person's confirmation of a held renewal Task or acceptance of a held renewal date, at the version the proof names",
    };

    /// <summary>A method that writes engine Events: why it may, and the step in which it takes the proof for a renewal Task. No step: it writes no renewal Task or date.</summary>
    internal sealed record Way(string Reason, MemberSig? ProofStep = null);

    /// <summary>The create of any engine Event (the one implementation is called through its interface only).</summary>
    internal static readonly MemberSig CreateEvent = Sig(Creator, "CreateAsync", Route, ExecutionNs + ".EngineEventCreate", "System.String", Token);

    internal static readonly MemberSig CreateEventDirectly = Sig(ExecutionNs + ".EngineEventCreator", "CreateAsync", Route, ExecutionNs + ".EngineEventCreate", "System.String", Token);

    /// <summary>The write of a date of an existing engine Event.</summary>
    internal static readonly MemberSig UpdateEvent = Sig(Writer, "UpdateAsync", Route, ExecutionNs + ".EngineEventUpdate", Token);

    /// <summary>The one way to <see cref="UpdateEvent"/>: a field under the trust order.</summary>
    internal static readonly MemberSig WriteField = Sig(Fields, "WriteFieldAsync", ExecutionNs + ".Outcomes.Fields.FieldWriteRequest", Token);

    /// <summary>The write that turns a held item into its Task.</summary>
    internal static readonly MemberSig ConfirmEvent = Sig(Writer, "ConfirmAsync", Route, ExecutionNs + ".EngineEventConfirm", Token);

    /// <summary>The write that plans a held item again.</summary>
    internal static readonly MemberSig PlanHeldItemAgain = Sig(Writer, "PlanHeldItemAgainAsync", Route, ExecutionNs + ".EngineEventHeldPlan", Token);

    /// <summary>The write of the sentence that an instruction was not applied, on an open renewal Task (task 405ap).</summary>
    internal static readonly MemberSig SetNotAppliedText = Sig(Writer, "SetNotAppliedTextAsync", Route, ExecutionNs + ".EngineEventNotAppliedText", Token);

    private const string Completions = ExecutionNs + ".Outcomes.Events.CompletionActionEnqueuer";

    /// <summary>Every write that can make a renewal Task or a date of one, and every method that may call it.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, IReadOnlyDictionary<MemberSig, Way>> TaskWriters = new Dictionary<MemberSig, IReadOnlyDictionary<MemberSig, Way>>
    {
        [CreateEvent] = new Dictionary<MemberSig, Way>
        {
            [RulesOutcomeHandlerCallerGuardTests.ExecutorRunIntent] = new("the executor's claim of an intent, which is the Task itself", BeforePeriodTask),
            [Sig(Completions, "ClaimAndEnqueueAsync", "System.String", "System.String", "System.Guid", "System.Guid", "System.String", "NodaTime.LocalDate",
                ExecutionNs + ".EngineEventStamp", "System.String", "System.String", Token, "System.Boolean", "System.Nullable`1<NodaTime.Instant>",
                Completions + "/CloseWithList", "System.Boolean")] = // task 408b-2: what was left out at the close, and whether an earlier choice is dropped
                new("an Action that is recorded, never a Task"),
            [Sig(Completions, "RecordMissAsync", ExecutionNs + ".Outcomes.Events.MissedTask", "System.String",
                "System.Collections.Generic.Dictionary`2<System.Guid,System.Nullable`1<System.Guid>>", Token)] = new("the TaskMissed Action, never a Task"),
            [Sig(ExecutionNs + ".Outcomes.Fields.HeldFieldChange", "RaiseAsync", Route, ExecutionNs + ".Outcomes.Fields.HeldFieldChangeRequest", Token)] =
                new("a held change: the date is written when a person accepts it, which is a listed way of its own"),
            [Sig(ExecutionNs + ".Outcomes.Events.RightNotice", "CreateOnceAsync", Route, ExecutionNs + ".Outcomes.Events.RightNoticeRequest",
                ExecutionNs + ".EngineEventCreate")] =
                new("a notice on a right (task 405d): its member key is never a renewal period's"),
            [Sig(Recalculation + ".RecalculationService", "ClaimAsync", Route, Recalculation + ".ChangeSetItem", "System.Guid", "System.String", "System.String", Token)] =
                new("a row that holds a claim, with no member, Task type or date"),
        },
        [CreateEventDirectly] = new Dictionary<MemberSig, Way>(),
        [UpdateEvent] = new Dictionary<MemberSig, Way>
        {
            [WriteField] = new("the one field write; who calls it is listed next"),
        },
        [WriteField] = new Dictionary<MemberSig, Way>
        {
            [Sig(Recalculation + ".RecalculationService", "WriteAsync", Fields, Route, Recalculation + ".ChangeSetItem", "System.DateOnly", "System.Nullable`1<System.DateOnly>",
                ExecutionNs + ".EngineEventStamp", "System.String", "System.String", "System.Nullable`1<System.Guid>", "System.Guid", Recalculation + ".RenewalTaskWrites",
                "System.Boolean", Token)] = new("a date of a recalculation's apply or rollback", RecalculationTurn),
            [Sig(ExecutionNs + ".Outcomes.Fields.AcceptHeldChangeService", "AcceptAsync", "System.Guid", "System.Guid", "System.Guid", "System.String", Token)] =
                new("a date that a person accepts", HeldItemReady),
        },
        [ConfirmEvent] = new Dictionary<MemberSig, Way>
        {
            [Sig("Sprk.Bff.Api.Services.Rules.Closures.ClosureService", "ConfirmCoreAsync", "System.Guid", "Sprk.Bff.Api.Services.Rules.Closures.TaskConfirmRequest",
                "Sprk.Bff.Api.Services.Rules.Closures.ClosureCaller", Token)] = new("a held Task that a person confirms", HeldItemReady),
        },
        [PlanHeldItemAgain] = new Dictionary<MemberSig, Way>
        {
            [UpdateHeldItem] = new("an evaluation, ordinary or a check pass, that plans a held renewal Task again", BeforePeriodTask),
        },
        [SetNotAppliedText] = new Dictionary<MemberSig, Way>
        {
            [TellTask] = new("the description of an open renewal Task that is there already, and no other column", Spend),
        },
    };

    /// <summary>Every reference in <paramref name="references"/> that breaks one of the pins.</summary>
    internal static List<string> Problems(IReadOnlyList<Reference> references, ModuleDefinition? callers = null)
    {
        List<string> problems = [];
        void Only(MemberSig target, IEnumerable<MemberSig> allowed) =>
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed.ToHashSet(), callers));

        Only(Give, [IpRenewalPeriodWriterCallerGuardTests.GuardPass]);
        Only(IpRenewalPeriodWriterCallerGuardTests.ReadRowState, IpRenewalPeriodWriterCallerGuardTests.AllowedRowStateCallers);
        Only(IpRenewalPeriodWriterCallerGuardTests.WriteAsync, IpRenewalPeriodWriterCallerGuardTests.AllowedWriterCallers);
        Only(Spend, AllowedSpenders.Keys);
        foreach (var (step, allowed) in HeldItemCallers)
            Only(step, allowed.Keys);
        Only(BeforePeriodTask, TaskWriters.Values.SelectMany(w => w).Where(w => w.Value.ProofStep == BeforePeriodTask).Select(w => w.Key));
        foreach (var (write, ways) in TaskWriters)
        {
            Only(write, ways.Keys);
            problems.AddRange(ways
                .Where(w => w.Value.ProofStep is { } step && references.Any(r => r.Source == w.Key.ToString() && r.Target == write.ToString())
                            && !references.Any(r => r.Source == w.Key.ToString() && r.Target == step.ToString()))
                .Select(w => $"{w.Key} calls {write} and never {w.Value.ProofStep}, the step in which it takes the proof of a renewal Task"));
        }

        return problems;
    }

    [Fact(DisplayName = "405n proof (must not fire): only the guard gives a proof and reads W3's row state, only the raise calls W3's write, and every method that uses a proof or writes engine Events is listed and takes its step")]
    public void ARenewalWriteIsMadeOnlyWithTheGuardsProof()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = References(module);

        var problems = Problems(references, callers: module);
        foreach (var target in TaskWriters.Keys.Concat([Give, Spend]).Concat(HeldItemCallers.Keys).Concat(HeldItemCallers.Values.SelectMany(c => c.Keys)))
            problems.AddRange(DeclarationProblems(module, target, "pinned target"));

        Assert.True(problems.Count == 0, "A renewal write is made only with the renewal guard's proof (task 405n). List a new method with its reason, and the step in which it takes the proof:\n  "
                                         + string.Join("\n  ", problems));
        Assert.All(AllowedSpenders.Values.Concat(TaskWriters.Values.SelectMany(w => w.Values).Select(w => w.Reason)).Concat(HeldItemCallers.Values.SelectMany(c => c.Values)), reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "405n proof control (must fire): each listed writer of a renewal Task fails when it no longer calls the step in which it takes the proof")]
    public void AWriterWithoutItsStepFires()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = References(module);
        var stepped = TaskWriters.Values.SelectMany(w => w).Where(w => w.Value.ProofStep is not null).ToList();

        Assert.Equal(6, stepped.Count);
        Assert.All(stepped, way => Assert.Contains(
            Problems(references.Where(r => !(r.Source == way.Key.ToString() && r.Target == way.Value.ProofStep!.ToString())).ToList()),
            p => p.StartsWith($"{way.Key} calls ", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "405n proof: sealed, one private constructor used only by its factory, no copy, and nothing of the row state is shown")]
    public void TheProofCannotBeMadeOrCopiedAnotherWay()
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var proof = typeof(RenewalWriteProof);

        Assert.True(proof.IsSealed);
        Assert.True(Assert.Single(proof.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)).IsPrivate);
        Assert.Null(proof.GetMethod("<Clone>$", All));
        Assert.Equal(["Give"], proof.GetMethods(All).Where(m => m.ReturnType == proof).Select(m => m.Name));
        Assert.All(proof.GetFields(All), f => Assert.True(f.IsPrivate, f.Name));
        Assert.Empty(proof.GetProperties(All));
        // The state leaves the proof only when it is used.
        Assert.DoesNotContain(proof.GetMethods(All), m => m.ReturnType == typeof(IpRenewalExpectedRow));

        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        Assert.Equal([Give.ToString()], References(module).Where(r => r.TargetType == Proof && r.TargetName == ".ctor").Select(r => r.Source).Distinct());
    }

    [Theory(DisplayName = "405n proof controls: a second giver or user of a proof fires, as a call, a lambda or a method group; so does another caller of W3 and of each write; a member that only holds a proof or names the writes does not")]
    [InlineData(nameof(RenewalProofControls.GivesOne), "RenewalWriteProof::Give(")]
    [InlineData(nameof(RenewalProofControls.GivesOneInALambda), "RenewalWriteProof::Give(")]
    [InlineData(nameof(RenewalProofControls.UsesOneAsync), "RenewalWriteProof::SpendAsync(")]
    [InlineData(nameof(RenewalProofControls.KeepsItsUse), "RenewalWriteProof::SpendAsync(")]
    [InlineData(nameof(RenewalProofControls.ReadsW3StateAsync), "IpRenewalPeriodWriter::ReadRowStateAsync(")]
    [InlineData(nameof(RenewalProofControls.CallsW3Async), "IpRenewalPeriodWriter::WriteAsync(")]
    [InlineData(nameof(RenewalProofControls.CreatesATaskAsync), "IEngineEventCreator::CreateAsync(")]
    [InlineData(nameof(RenewalProofControls.CreatesATaskDirectlyAsync), "EngineEventCreator::CreateAsync(")]
    [InlineData(nameof(RenewalProofControls.WritesADateAsync), "UpdateFieldHandler::WriteFieldAsync(")]
    [InlineData(nameof(RenewalProofControls.UpdatesAnEventAsync), "EngineEventWriter::UpdateAsync(")]
    [InlineData(nameof(RenewalProofControls.ConfirmsAnItemAsync), "EngineEventWriter::ConfirmAsync(")]
    [InlineData(nameof(RenewalProofControls.PlansAnItemAgainAsync), "EngineEventWriter::PlanHeldItemAgainAsync(")]
    [InlineData(nameof(RenewalProofControls.SaysItOnATaskAsync), "EngineEventWriter::SetNotAppliedTextAsync(")]
    [InlineData(nameof(RenewalProofControls.ReadsAnItemsPlanAsync), "RunRecorder::ReadPlanOfItemAsync(")]
    [InlineData(nameof(RenewalProofControls.HoldsOne), null)]
    [InlineData(nameof(RenewalProofControls.NamesTheWrites), null)]
    public void Controls(string member, string? expected)
    {
        using var module = ModuleDefinition.ReadModule(typeof(RenewalProofControls).Assembly.Location);
        var source = $"Spaarke.ArchTests.RenewalProofControls::{member}(";
        var references = References(module).Where(r => r.Source.StartsWith(source, StringComparison.Ordinal)).ToList();

        var problems = Problems(references).Where(p => p.StartsWith(source, StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(references);
        if (expected is null)
            Assert.Empty(problems);
        else
            Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405n proof control (must fire): a third caller of the step for held items, or of the update itself, in the executor")]
    public void AnotherCallerOfTheHeldItemStepFires()
    {
        foreach (var step in new[] { HeldItem, UpdateHeldItem })
        {
            var name = step.ToString().Split("::")[1].Split('(')[0];
            var other = new Reference(Executor, $"{Executor}::OtherAsync({Token})", Executor, name, step.ToString(), "Call", null);

            Assert.Contains(Problems([other]), p => p.StartsWith($"{Executor}::OtherAsync(", StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "405n proof control (must fire): another method of the executor that creates an engine Event")]
    public void AnotherCreateInTheExecutorFires()
    {
        var other = new Reference(Executor, $"{Executor}::OtherAsync({Token})", Creator, "CreateAsync", CreateEvent.ToString(), "Callvirt", null);

        Assert.Contains(Problems([other]), p => p.StartsWith($"{Executor}::OtherAsync(", StringComparison.Ordinal));
    }
}

/// <summary>CONTROLS (task 405n): ways to give or use a proof, or to write, outside the listed methods, and two that do neither. Never called.</summary>
internal static class RenewalProofControls
{
    internal static RenewalWriteProof GivesOne(IpRenewalExpectedRow state) =>
        RenewalWriteProof.Give(Guid.Empty, Guid.Empty, "R", 1, state, new Dictionary<Guid, string>(), _ => Task.CompletedTask, _ => Task.FromResult(IpRenewalPeriodRowState.NoRow));

    internal static Func<IpRenewalExpectedRow, RenewalWriteProof> GivesOneInALambda() =>
        state => RenewalWriteProof.Give(Guid.Empty, Guid.Empty, "R", 1, state, new Dictionary<Guid, string>(), _ => Task.CompletedTask, _ => Task.FromResult(IpRenewalPeriodRowState.NoRow));

    internal static async Task<bool> UsesOneAsync(RenewalWriteProof proof, CancellationToken ct) =>
        await proof.SpendAsync(Guid.Empty, Guid.Empty, "R", 1, ct).ConfigureAwait(false) is not null;

    internal static Func<Guid, Guid, string, int, CancellationToken, Task<IpRenewalExpectedRow?>> KeepsItsUse(RenewalWriteProof proof) => proof.SpendAsync;

    internal static async Task<object> ReadsW3StateAsync(IpRenewalPeriodWriter w3, CancellationToken ct) =>
        await w3.ReadRowStateAsync(Guid.Empty, null, 1, ct).ConfigureAwait(false);

    internal static async Task<object> CallsW3Async(IpRenewalPeriodWriter w3, IpRenewalPeriod period, IpRenewalExpectedRow state, CancellationToken ct) =>
        await w3.WriteAsync(period, state, ct).ConfigureAwait(false);

    internal static async Task<object> CreatesATaskAsync(IEngineEventCreator creator, EngineRunRoute route, EngineEventCreate create, CancellationToken ct) =>
        await creator.CreateAsync(route, create, null, ct).ConfigureAwait(false);

    internal static async Task<object> CreatesATaskDirectlyAsync(EngineEventCreator creator, EngineRunRoute route, EngineEventCreate create, CancellationToken ct) =>
        await creator.CreateAsync(route, create, null, ct).ConfigureAwait(false);

    internal static async Task<object> WritesADateAsync(UpdateFieldHandler fields, FieldWriteRequest request, CancellationToken ct) =>
        await fields.WriteFieldAsync(request, ct).ConfigureAwait(false);

    internal static async Task<object> UpdatesAnEventAsync(EngineEventWriter writer, EngineRunRoute route, EngineEventUpdate update, CancellationToken ct) =>
        await writer.UpdateAsync(route, update, ct).ConfigureAwait(false);

    internal static async Task<object> ConfirmsAnItemAsync(EngineEventWriter writer, EngineRunRoute route, EngineEventConfirm confirm, CancellationToken ct) =>
        await writer.ConfirmAsync(route, confirm, ct).ConfigureAwait(false);

    internal static async Task<object> PlansAnItemAgainAsync(EngineEventWriter writer, EngineRunRoute route, EngineEventHeldPlan again, CancellationToken ct) =>
        await writer.PlanHeldItemAgainAsync(route, again, ct).ConfigureAwait(false);

    internal static async Task<object> SaysItOnATaskAsync(EngineEventWriter writer, EngineRunRoute route, EngineEventNotAppliedText change, CancellationToken ct) =>
        await writer.SetNotAppliedTextAsync(route, change, ct).ConfigureAwait(false);

    internal static async Task<object> ReadsAnItemsPlanAsync(Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder runs, VerifiedEngineRow item, CancellationToken ct) =>
        await runs.ReadPlanOfItemAsync(item, Guid.Empty, Guid.Empty, ct).ConfigureAwait(false);

    internal static string HoldsOne(RenewalWriteProof proof) => proof.ToString() ?? string.Empty;

    internal static string NamesTheWrites(object writer) => writer.ToString() + nameof(IEngineEventCreator.CreateAsync) + nameof(EngineEventWriter.UpdateAsync)
        + nameof(EngineEventWriter.ConfirmAsync) + nameof(UpdateFieldHandler.WriteFieldAsync) + nameof(IpRenewalPeriodWriter.WriteAsync);
}
