using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: a renewal due or grace Task is completed by the engine's own close only, because that close makes IP
/// record the period as paid. #4428: so is an engine Task whose type records an Action when it is completed, because only that close records the Action. Every method of the BFF that can set an event's status through <c>UpdateEventStatusAsync</c> or
/// <c>EventStateColumns</c>, or write columns to an existing row through <c>UpdateRecordFieldsAsync</c> or
/// <c>UpdateExistingRecordFieldsAsync</c>, asks <c>RenewalTaskCloseGuard</c> before that call, or is listed below with its reason.
/// </summary>
/// <remarks>
/// <para><b>How the scan works.</b> <see cref="IlCallScan"/> reads the compiled calls, so a comment, a string or a <c>nameof</c> is not one, and a
/// call in a lambda, a local function or an async state machine belongs to the method it is written in. A method asks the guard when it calls
/// <c>RefuseCompletionAsync</c> or <c>RefuseUpdateAsync</c>; when both calls are in one compiled body, the question comes first. The types that
/// implement the two Dataverse interfaces, and <c>EventStateColumns</c> itself, are the API and are not callers.</para>
/// <para><b>Closed lists.</b> A guarded or listed entry that is no longer found fails the test, so the lists only follow the code.
/// <b>Controls:</b> <see cref="Detector_MustFireAndMustNotFire"/>, over the <c>RenewalCloseControl*</c> fixtures below.</para>
/// <para><b>When this fails:</b> a new method that can complete an existing event asks the guard in the same method, before the write, and answers
/// its refusal (409 <c>rules.close.use_closure_route</c>, 503 when the check could not be made); then it is added to <see cref="Guarded"/>. List a
/// method only when it cannot complete such a Task, with the reason.</para>
/// <para>Enforced by: this census (ArchTests in CI and the Stop hook); the behaviour is in <c>RenewalTaskCloseGuardPathTests</c>.</para>
/// </remarks>
public class RenewalTaskCloseGuardCensusTests
{
    /// <summary>The methods that ask the guard: each writer that can complete an event a person or a playbook names.</summary>
    private static readonly string[] Guarded =
    [
        "EventsCapability.CompleteCoreAsync",
        "ExternalProjectDataEndpoints.UpdateEvent",
        "FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync",
        "UpdateRecordActionCore.UpdateAsync",
        "DataverseUpdateHandler.UpdateAsync",
        // The caller's own PATCH (the child-record core, the Assistant's update tool): it makes none of the counted writes.
        "OwnedChildWrite.RefileAsync",
    ];

    private const string NotAnEvent = "Never writes an event: ";

    /// <summary>
    /// The callers that need not ask, each with its reason. A <c>CoveredBy</c> method asks for its entry, and is the only way to reach it: every
    /// chain of callers ends there.
    /// </summary>
    private static readonly (string Method, string Reason, string? CoveredBy)[] Listed =
    [
        ("ExternalDataService.BuildEventUpdatePayload", "Builds columns and writes nothing; the route asks before it writes them.",
            "ExternalProjectDataEndpoints.UpdateEvent"),
        ("DataverseUpdateHandler.PatchAsync", "The one PATCH of the output mapping, which asks before it calls this.", "DataverseUpdateHandler.UpdateAsync"),
        ("EngineEventWriter.AddStatus", "The engine's own event writer, which the engine's close and changes write through.", null),
        ("EngineEventCreator.AddClosed", "Create only: the body of a new row (task 405c's do-not-pay record), and it refuses the Completed outcome.",
            null),
        ("CommunicationCreateTaskApplyService.StatusMappings", "Sets the status of the Task this service has just created, never of an engine Task.", null),
        ("EngineEventCreator.AddClosed", "Create only: the columns of a new row the engine creates closed, a do-not-pay record (task 405c).", null),
        ("RenewalFindingTasks.NoTaskAsync", "Create only: the open status of the renewal check's own new Task (task 405m).", null),
        ("RenewalFindingTasks.WithTaskAsync", "Completes the renewal check's own Task only, known by its computed id, its mark, its creator and its right "
            + "(task 405m); it is no renewal Task and no notice, and has no rule stamp and no source Action.", null),
        ("RecordCreationService.CreateAsync", "Create only: the row is new, and a renewal Task is raised by the engine.", null),
        ("InvoiceFamilyCoreRecordGuard.UpdateExistingAsync", NotAnEvent + "an invoice, its lines or its documents.", null),
        ("InvoiceFamilyLockedWrite.PatchAsCallerAsync", NotAnEvent + "an invoice or a record of its family.", null),
        ("FinanceRollupService.WriteRollupAsync", NotAnEvent + "the finance totals of a matter or a project.", null),
        ("InvoiceTotalsService.RecalculateAsync", NotAnEvent + "the totals of an invoice.", null),
        ("ScorecardCalculatorService.UpdateEntityGradesAsync", NotAnEvent + "the grades of a matter or a project.", null),
    ];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => new[]
        {
            typeof(Program).Assembly,
            typeof(Spaarke.Core.Auth.AuthorizationService).Assembly,
            typeof(IEventDataverseService).Assembly,
        }
        .Distinct()
        .SelectMany(a => a.GetTypes())
        .ToList());

    /// <summary>A method that makes a counted write or asks the guard, and whether it asks before it writes.</summary>
    internal sealed record Writer(string Method, bool Writes, bool AsksFirst);

    [Fact(DisplayName = "405b: every method that can complete an existing event asks RenewalTaskCloseGuard first, or is listed with its reason")]
    public void EveryWriterThatCanCompleteAnEvent_AsksTheGuard_OrIsListed()
    {
        var writers = Writers(BffTypes.Value).ToDictionary(w => w.Method, StringComparer.Ordinal);
        var problems = new List<string>();

        foreach (var writer in writers.Values.OrderBy(w => w.Method, StringComparer.Ordinal))
        {
            if (!writer.AsksFirst && Listed.All(l => l.Method != writer.Method))
                problems.Add($"{writer.Method}: can complete an existing event and does not ask RenewalTaskCloseGuard before its write.");
            if (writer.AsksFirst && !Guarded.Contains(writer.Method))
                problems.Add($"{writer.Method}: asks the guard; add it to Guarded.");
        }

        foreach (var method in Guarded.Where(m => writers.GetValueOrDefault(m) is not { AsksFirst: true }))
            problems.Add($"{method}: is listed as guarded, and no longer asks the guard first.");
        foreach (var (method, _, coveredBy) in Listed)
        {
            if (writers.GetValueOrDefault(method) is not { Writes: true })
                problems.Add($"STALE entry {method}: it makes none of the counted writes; remove it.");
            if (coveredBy is null)
                continue;
            if (!Guarded.Contains(coveredBy))
                problems.Add($"{method}: is covered by {coveredBy}, which is not a guarded writer.");
            foreach (var other in RootsReaching(BffTypes.Value, method, coveredBy))
                problems.Add($"{method}: is also reached from {other}, which does not ask the guard for it.");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact(DisplayName = "405b census control: a write with no question, one asked after the write, and one in a local function are found; an asked write and a nameof are not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var found = Writers(new[]
        {
            typeof(RenewalCloseControlUnasked), typeof(RenewalCloseControlInLocalFunction), typeof(RenewalCloseControlAskedTooLate),
            typeof(RenewalCloseControlGenericWrite), typeof(RenewalCloseControlStatusColumns), typeof(RenewalCloseControlAsked),
            typeof(RenewalCloseControlNameOnly),
        }.SelectMany(IlCallScan.WithNested)).ToDictionary(w => w.Method.Split('.')[0], w => w.AsksFirst, StringComparer.Ordinal);
        var covered = typeof(RenewalCloseControlCovered);
        Assert.Equal(
            [$"{covered.Name}.{nameof(RenewalCloseControlCovered.Other)}"],
            RootsReaching(IlCallScan.WithNested(covered), $"{covered.Name}.{nameof(RenewalCloseControlCovered.Build)}",
                $"{covered.Name}.{nameof(RenewalCloseControlCovered.Asks)}"));

        Assert.Equal(
            new[]
            {
                nameof(RenewalCloseControlAskedTooLate), nameof(RenewalCloseControlGenericWrite), nameof(RenewalCloseControlInLocalFunction),
                nameof(RenewalCloseControlStatusColumns), nameof(RenewalCloseControlUnasked),
            },
            found.Where(w => !w.Value).Select(w => w.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.True(found[nameof(RenewalCloseControlAsked)]);
        Assert.DoesNotContain(nameof(RenewalCloseControlNameOnly), found.Keys);
    }

    private static bool IsTheApiItself(Type type) =>
        IlCallScan.Outermost(type) is var outer
        && (outer == typeof(EventStateColumns) || typeof(IEventDataverseService).IsAssignableFrom(outer) || typeof(IFieldMappingDataverseService).IsAssignableFrom(outer));

    private static bool IsWrite(MethodBase target) => target.DeclaringType is { } declaring && target.Name switch
    {
        nameof(IEventDataverseService.UpdateEventStatusAsync) => typeof(IEventDataverseService).IsAssignableFrom(declaring),
        nameof(IFieldMappingDataverseService.UpdateRecordFieldsAsync) or nameof(IFieldMappingDataverseService.UpdateExistingRecordFieldsAsync) =>
            typeof(IFieldMappingDataverseService).IsAssignableFrom(declaring),
        nameof(EventStateColumns.AddStatus) or nameof(EventStateColumns.Status) => declaring == typeof(EventStateColumns),
        _ => false,
    };

    private static bool IsQuestion(MethodBase target) =>
        target.DeclaringType == typeof(RenewalTaskCloseGuard)
        && target.Name is nameof(RenewalTaskCloseGuard.RefuseCompletionAsync) or nameof(RenewalTaskCloseGuard.RefuseUpdateAsync);

    /// <summary>The method a body is written in, as <c>Type.Method</c>; the body of a lambda or a local function names it between angle brackets.</summary>
    private static string WrittenIn(Type caller, MethodBase body)
    {
        var name = IlCallScan.SourceMethodName(caller, body);
        var inner = Regex.Match(name, @"<(\w+)>");
        return $"{IlCallScan.Outermost(caller).Name}.{(inner.Success ? inner.Groups[1].Value : name)}";
    }

    /// <summary>The detector: each source method that makes a counted write or asks; it asks first unless a write precedes the question.</summary>
    internal static IReadOnlyList<Writer> Writers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.Where(t => !IsTheApiItself(t) && IlCallScan.Outermost(t) != typeof(RenewalTaskCloseGuard)))
            .Where(r => IsWrite(r.Target) || IsQuestion(r.Target))
            .GroupBy(r => WrittenIn(r.Caller, r.CallerMethod), StringComparer.Ordinal)
            .Select(g => new Writer(g.Key, g.Any(r => IsWrite(r.Target)),
                g.Any(r => IsQuestion(r.Target)) && !g.GroupBy(r => r.CallerMethod).Any(WritesBeforeItAsks)))
            .ToList();

    /// <summary>The methods other than <paramref name="allowed"/> at which a chain of callers of <paramref name="method"/> starts.</summary>
    private static IReadOnlyList<string> RootsReaching(IEnumerable<Type> types, string method, string allowed)
    {
        var callers = IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is not null)
            .Select(r => (From: WrittenIn(r.Caller, r.CallerMethod), To: WrittenIn(r.Target.DeclaringType!, r.Target)))
            .Where(c => c.From != c.To)
            .ToLookup(c => c.To, c => c.From, StringComparer.Ordinal);
        var roots = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { allowed };
        var open = new Queue<string>([method]);
        while (open.TryDequeue(out var next))
        {
            if (!seen.Add(next))
                continue;
            if (!callers.Contains(next))
                roots.Add(next);
            foreach (var caller in callers[next])
                open.Enqueue(caller);
        }

        return roots.ToList();
    }

    /// <summary>One compiled body that holds both calls and writes first (its references are in source order).</summary>
    private static bool WritesBeforeItAsks(IEnumerable<(Type Caller, MethodBase CallerMethod, MethodBase Target)> body)
    {
        var calls = body.ToList();
        var asked = calls.FindIndex(r => IsQuestion(r.Target));
        return asked >= 0 && calls.FindIndex(r => IsWrite(r.Target)) is >= 0 and var wrote && wrote < asked;
    }
}

// Compiled control fixtures for RenewalTaskCloseGuardCensusTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: the status write alone.</summary>
internal static class RenewalCloseControlUnasked
{
    internal static Task Complete(IEventDataverseService events, Guid id) => events.UpdateEventStatusAsync(id, EventStatusCode.Completed);
}

/// <summary>MUST FIRE: the status write in an async local function.</summary>
internal static class RenewalCloseControlInLocalFunction
{
    internal static async Task Complete(IEventDataverseService events, Guid id)
    {
        async Task Write() => await events.UpdateEventStatusAsync(id, EventStatusCode.Completed, null, CancellationToken.None);
        await Write();
    }
}

/// <summary>MUST FIRE: the guard is asked after the write.</summary>
internal static class RenewalCloseControlAskedTooLate
{
    internal static async Task Complete(IEventDataverseService events, IGenericEntityService entities, Guid id)
    {
        await events.UpdateEventStatusAsync(id, EventStatusCode.Completed);
        _ = await RenewalTaskCloseGuard.RefuseCompletionAsync(
            entities, null, null, id, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);
    }
}

/// <summary>MUST FIRE: a write of any columns to a row that exists.</summary>
internal static class RenewalCloseControlGenericWrite
{
    internal static Task Write(IFieldMappingDataverseService writes, string table, Guid id, Dictionary<string, object?> fields) =>
        writes.UpdateExistingRecordFieldsAsync(table, id, fields);
}

/// <summary>MUST FIRE: the status columns, whichever writer then sends them.</summary>
internal static class RenewalCloseControlStatusColumns
{
    internal static void Build(Dictionary<string, object?> fields) => EventStateColumns.AddStatus(fields, EventStatusCode.Completed);
}

/// <summary>MUST NOT FIRE: the guard is asked, then the status is written.</summary>
internal static class RenewalCloseControlAsked
{
    internal static async Task Complete(IEventDataverseService events, IGenericEntityService entities, Guid id)
    {
        if (await RenewalTaskCloseGuard.RefuseCompletionAsync(
                entities, null, null, id, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None) is null)
            await events.UpdateEventStatusAsync(id, EventStatusCode.Completed);
    }
}

/// <summary>MUST FIRE once: <see cref="Build"/> is reached through <see cref="Asks"/>, and through <see cref="Other"/> as well.</summary>
internal static class RenewalCloseControlCovered
{
    internal static void Build(Dictionary<string, object?> fields) => EventStateColumns.AddStatus(fields, EventStatusCode.Completed);

    internal static void Between(Dictionary<string, object?> fields) => Build(fields);

    internal static void Asks() => Between([]);

    internal static void Other() => Between([]);
}

/// <summary>MUST NOT FIRE: only names the API (this comment calls UpdateEventStatusAsync; the code does not).</summary>
internal static class RenewalCloseControlNameOnly
{
    internal static string Name() => nameof(IEventDataverseService.UpdateEventStatusAsync) + nameof(IFieldMappingDataverseService.UpdateRecordFieldsAsync);
}
