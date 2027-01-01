using System.Reflection;
using System.Runtime.CompilerServices;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3, uac-r2 condition 4: <c>sprk_event.sprk_engineright</c> (the right an engine row is about) is set
/// once, by the engine creator, from a right the caller verified. Three pins, each with must-fire controls (and a fourth on the same create
/// record, task 405c: who may create a row already closed, section 1c):
/// <list type="number">
/// <item><b>Who names the right (IL).</b> Only the four reviewed create sites build an <see cref="EngineEventCreate"/> (whose
/// <see cref="EngineEventCreate.EngineRightId"/> the creator binds): <see cref="PlanExecutor"/> (the job-verified right),
/// <see cref="ClaimOnlyRow"/> and <see cref="HeldFieldChange"/> (recalculation's matched Task's own right) and
/// <see cref="CompletionActionEnqueuer"/> (the completed Task's own right; task 411c-2: and the missed Task's own right, after K3, for its
/// TaskMissed Action). No code re-points a create's right with a <c>with</c>.</item>
/// <item><b>Where the column is named (source).</b> <c>sprk_engineright</c> (any casing, its constant, its bind and every helper named
/// after it) appears in <c>src/server</c> only in the reviewed rules-engine files (<see cref="NamingFiles"/>), never in
/// <c>EngineEventWriter.cs</c> (no update path writes it) or any other Rules file (a direct update elsewhere would re-write the stamp). So
/// no family edge, ownership map, membership allow-list or filing map names it. One exception, accepted by uac-r2 (2026-12-17): the
/// <c>("sprk_event", "sprk_engineright")</c> entry of <c>OwnershipParents.Citations</c>, exactly ONE mention in that file
/// (<see cref="IsTheAllowedCitationMention"/>).</item>
/// <item><b>What it files (runtime).</b> The bind the creator sends is no filing lookup, no family edge, no lineage or core-ancestor lookup,
/// and, because <c>sprk_ipright</c> IS an ownership parent (spaarke-ip-module-r1 task 030), it is declared a citation lookup on
/// <c>sprk_event</c> (<c>RecordOwnershipResolver.IsCitation</c>), so it files the engine row under nothing.</item>
/// </list>
/// </summary>
public class EngineRightStampGuardTests
{
    private const string Column = "sprk_engineright";

    /// <summary>The reviewed create sites (uac-r2 ruling C). Named, never a namespace.</summary>
    private static readonly Type[] CreateSites =
        [typeof(PlanExecutor), typeof(ClaimOnlyRow), typeof(CompletionActionEnqueuer), typeof(HeldFieldChange),
         typeof(Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.RightNotice)]; // task 405d: a notice on a right; who gives it the right is pinned in RightNoticeGuardTests

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    // ── 1. Who names the right ──

    [Fact(DisplayName = "411c condition 4: only the reviewed create sites build an engine create (and so name its engine right); none re-points it")]
    public void OnlyTheReviewedSites_NameTheEngineRight()
    {
        var builders = Builders(BffTypes.Value);

        Assert.True(builders.All(CreateSites.Contains),
            "An engine create's EngineRightId is bound as sprk_engineright, set once. Only PlanExecutor, ClaimOnlyRow, HeldFieldChange, " +
            "CompletionActionEnqueuer and RightNotice may build one (uac-r2 ruling C). Found:\n" + string.Join("\n", builders.Where(b => !CreateSites.Contains(b)).Select(b => b.FullName)));
        Assert.True(CreateSites.All(builders.Contains), "every reviewed site is found building a create (the allowance is not stale)");
        Assert.Empty(RightSetters(BffTypes.Value));
    }

    [Fact(DisplayName = "411c condition 4 controls: a create built, or its right re-pointed, anywhere else fires (inside the engine's namespace too); naming it does not")]
    public void WhoNamesTheRight_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(EngineRightControlOutsideBuilder), Builders(IlCallScan.WithNested(typeof(EngineRightControlOutsideBuilder))));
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineRightControlInsideTheEngine),
            Builders(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineRightControlInsideTheEngine))));
        Assert.Contains(typeof(EngineRightControlRepoint), RightSetters(IlCallScan.WithNested(typeof(EngineRightControlRepoint))));
        Assert.Empty(Builders([typeof(EngineRightControlNameOnly)]));
        Assert.Empty(RightSetters([typeof(EngineRightControlNameOnly)]));
    }

    private static Type[] Builders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(EngineEventCreate) && r.Target.Name == ".ctor")
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(EngineEventCreate))
            .Distinct()
            .ToArray();

    private static Type[] RightSetters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(EngineEventCreate) && r.Target.Name == "set_" + nameof(EngineEventCreate.EngineRightId))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(EngineEventCreate))
            .Distinct()
            .ToArray();

    // ── 1b. Where each create site's right comes from (review pass 1, F2-a) ──

    /// <summary>
    /// The four create sites take the right as a parameter; these are the only places a right is handed to them, each with its verified
    /// source: the evaluate job's right read from the Action (ruling A); recalculation's matched Task's own right
    /// (<c>TaskEngineRightAsync</c>, ruling C), passed through <see cref="FieldWriteRequest.EngineRightId"/> to
    /// <see cref="UpdateFieldHandler"/>, the one builder of a held change's request. No code re-points a request's right with a <c>with</c>.
    /// Task 405b part 2: a renewal period's completion takes its right from the intake (the right its verified claim row carries) or from the
    /// RaiseRenewal handler (the run's own right).
    /// Task 405n: <c>RenewalTaskWrites</c> builds a request for the renewal guard's comparison only (no intents, never executed) from the matched Task's own
    /// verified right (<c>TaskEngineRightAsync</c>, ruling C), the one its caller stamps with.
    /// </summary>
    private static readonly (Type Target, string Member, Type[] Allowed)[] RightOrigins =
    [
        (typeof(PlanExecutionRequest), ".ctor", [typeof(EvaluateActionJobHandler), typeof(RenewalTaskWrites),
            typeof(Sprk.Bff.Api.Services.Rules.Evaluation.HeldRenewalItem)]), // task 405n slice 2c: the verified held item's own right; the request is compared, never executed
        (typeof(PlanExecutionRequest), "set_" + nameof(PlanExecutionRequest.RightId), []),
        (typeof(ClaimOnlyRow), nameof(ClaimOnlyRow.Create), [typeof(RecalculationService)]),
        (typeof(FieldWriteRequest), "set_" + nameof(FieldWriteRequest.EngineRightId), [typeof(RecalculationService)]),
        (typeof(HeldFieldChangeRequest), ".ctor", [typeof(UpdateFieldHandler)]),
        (typeof(HeldFieldChangeRequest), "set_" + nameof(HeldFieldChangeRequest.EngineRightId), []),
        (typeof(RenewalPeriodCompletion), ".ctor", [typeof(IpRenewalCompletionIntake), typeof(RaiseRenewalHandler)]),
        (typeof(RenewalPeriodCompletion), "set_" + nameof(RenewalPeriodCompletion.RightId), []),
    ];

    [Fact(DisplayName = "411c condition 4: a create site's right is handed to it only from a verified source (the job, recalculation's Task read)")]
    public void TheRightsOrigins_AreOnlyTheVerifiedSources()
    {
        var found = Origins(BffTypes.Value);

        var outside = found.Where(f => !RightOrigins.Single(o => o.Target == f.Target && o.Member == f.Member).Allowed.Contains(f.Caller)).ToArray();
        Assert.True(outside.Length == 0,
            "An engine right reaches sprk_engineright only from a verified source (uac-r2 rulings A and C). Found:\n" +
            string.Join("\n", outside.Select(f => $"{f.Caller.FullName} -> {f.Target.Name}.{f.Member}")));

        // Armed, and not stale: every allowed origin is found.
        foreach (var (target, member, allowed) in RightOrigins)
            foreach (var caller in allowed)
                Assert.Contains(found, f => f.Target == target && f.Member == member && f.Caller == caller);
    }

    [Fact(DisplayName = "411c condition 4 controls: a right handed to a create site from anywhere else fires (a request, a claim, a field write, a re-point); naming one does not")]
    public void TheRightsOrigins_MustFireAndMustNotFire()
    {
        var fired = Origins(IlCallScan.WithNested(typeof(EngineRightControlOrigins)));
        foreach (var (target, member, _) in RightOrigins)
            Assert.True(fired.Any(f => f.Target == target && f.Member == member && f.Caller == typeof(EngineRightControlOrigins)), $"{target.Name}.{member} must fire");
        Assert.Empty(Origins([typeof(EngineRightControlNameOnly)]));
    }

    private static (Type Caller, Type Target, string Member)[] Origins(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => RightOrigins.Any(o => o.Target == r.Target.DeclaringType && o.Member == r.Target.Name))
            .Select(r => (Caller: IlCallScan.Outermost(r.Caller), Target: r.Target.DeclaringType!, Member: r.Target.Name))
            .Where(f => f.Caller != f.Target)
            .Distinct()
            .ToArray();

    // ── 1c. Who creates a row already closed (task 405c) ──

    /// <summary>
    /// The one method that may name the closed part of an engine create: <c>PlanExecutor.ClaimOf</c>, compared by metadata identity, so an
    /// overload or a lambda inside it is another method. The lookup throws when the name is no longer unique.
    /// </summary>
    private static readonly MethodInfo ClosedCreateSite =
        typeof(PlanExecutor).GetMethod(nameof(PlanExecutor.ClaimOf), BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)!;

    [Fact(DisplayName = "405c: only PlanExecutor.ClaimOf sets EngineEventCreate.Closed or builds an EngineEventClosed (IL)")]
    public void OnlyTheExecutorsClaim_CreatesARowClosed()
    {
        var outside = ClosedCreateUses(BffTypes.Value, ClosedCreateSite);
        Assert.True(outside.Length == 0,
            "A row is created already closed only for a Task the plan names closed (CreateTaskIntent.ClosedOutcome), and PlanExecutor.ClaimOf is the one " +
            "place that decides it. Set nothing closed elsewhere; a Task somebody closes goes through ClosureService. Found:\n" + string.Join("\n", outside));

        // Armed, and not stale: with no method allowed, the claim is the one site found, for both members.
        Assert.Equal(
            new[]
            {
                $"{typeof(PlanExecutor).FullName}.{nameof(PlanExecutor.ClaimOf)} -> EngineEventClosed..ctor",
                $"{typeof(PlanExecutor).FullName}.{nameof(PlanExecutor.ClaimOf)} -> EngineEventCreate.set_Closed",
            },
            ClosedCreateUses(BffTypes.Value, allowed: null));
    }

    [Fact(DisplayName = "405c controls: a closed create named by another method of PlanExecutor, an overload, a lambda, another class (an initializer, a with, a constructor, a changed copy) fires; reading or naming it does not")]
    public void WhoCreatesARowClosed_MustFireAndMustNotFire()
    {
        // Another method of PlanExecutor: with one of its other methods as the allowed one, the real claim fires.
        var sibling = typeof(PlanExecutor).GetMethod(nameof(PlanExecutor.HeldItemColumns), BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Contains(ClosedCreateUses(IlCallScan.WithNested(typeof(PlanExecutor)), sibling), u => u.EndsWith("ClaimOf -> EngineEventCreate.set_Closed", StringComparison.Ordinal));

        // The same shape in a control class: its allowed method is quiet; its sibling, its overload and its lambda fire.
        var allowed = typeof(ClosedCreateControlExecutor).GetMethod(nameof(ClosedCreateControlExecutor.Claim), BindingFlags.NonPublic | BindingFlags.Static, [typeof(EngineEventCreate), typeof(EngineEventClosed)])!;
        Assert.Equal(2, ClosedCreateUses(IlCallScan.WithNested(typeof(ClosedCreateControlExecutor)), allowed: null).Count(u => u.Contains("ClosedCreateControlExecutor.Claim ->", StringComparison.Ordinal)));
        var siblings = ClosedCreateUses(IlCallScan.WithNested(typeof(ClosedCreateControlExecutor)), allowed);
        Assert.Equal(3, siblings.Length);
        Assert.Single(siblings, u => u.Contains("ClosedCreateControlExecutor.Claim ->", StringComparison.Ordinal)); // the overload only
        Assert.Single(siblings, u => u.Contains("ClosedCreateControlExecutor.Sibling ->", StringComparison.Ordinal));
        Assert.Single(siblings, u => u.Contains("b__", StringComparison.Ordinal)); // the lambda

        // Another class, each shape alone.
        (Type Control, string Member)[] fire =
        [
            (typeof(ClosedCreateControlInitializer), "EngineEventCreate.set_Closed"),
            (typeof(ClosedCreateControlWith), "EngineEventCreate.set_Closed"),
            (typeof(ClosedCreateControlConstructor), "EngineEventClosed..ctor"),
            (typeof(ClosedCreateControlChangedCopy), "EngineEventClosed.set_Outcome"),
        ];
        foreach (var (control, member) in fire)
            Assert.Contains(ClosedCreateUses(IlCallScan.WithNested(control), ClosedCreateSite), u => u.EndsWith("-> " + member, StringComparison.Ordinal));

        Assert.Empty(ClosedCreateUses(IlCallScan.WithNested(typeof(ClosedCreateControlQuiet)), ClosedCreateSite));
    }

    /// <summary>
    /// Every method outside <paramref name="allowed"/> that sets a create's closed part, builds one, or changes a copy of one. An object
    /// initializer and a <c>with</c> are both the init setter in IL. The two records' own compiler-generated members are left out.
    /// </summary>
    private static string[] ClosedCreateUses(IEnumerable<Type> types, MethodInfo? allowed) =>
        IlCallScan.MethodReferences(types)
            .Where(r => (r.Target.DeclaringType == typeof(EngineEventCreate) && r.Target.Name == "set_" + nameof(EngineEventCreate.Closed))
                        || (r.Target.DeclaringType == typeof(EngineEventClosed)
                            && (r.Target.Name is ".ctor" or "<Clone>$" || r.Target.Name.StartsWith("set_", StringComparison.Ordinal))))
            .Where(r => !((r.Caller == typeof(EngineEventCreate) || r.Caller == typeof(EngineEventClosed))
                          && (r.CallerMethod.Name.StartsWith('<') || r.CallerMethod.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))))
            .Where(r => allowed is null || IlCallScan.SourceMethod(r.Caller, r.CallerMethod)?.HasSameMetadataDefinitionAs(allowed) != true)
            .Select(r => $"{IlCallScan.Outermost(r.Caller).FullName}.{IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)} -> {r.Target.DeclaringType!.Name}.{r.Target.Name}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    // ── 2. Where the column is named ──

    /// <summary>
    /// The only files in <c>src/server</c> that may name the engine right (review pass 2: a file list, not the Rules folder). Each reads it or
    /// hands a verified one to the creator; only <c>EngineEventCreator.cs</c> binds it. A new file here is a uac-r2 review item.
    /// </summary>
    private static readonly string[] NamingFiles =
    [
        "Services/Rules/Closures/ClosureRightSource.cs", // task 408b B1: reads the closed row's own stamp and its Action's (K3), never writes
        "Services/Rules/Closures/TaskRowCloseSource.cs", // task 405as: under which right a close is listed whose row is not verified, when this column and the shown one agree; never writes it
        "Services/Rules/Evaluation/EngineOpenBlockReader.cs", // task 411c S3: reads by the stamp (the query's filter and its K3 re-check), never writes
        "Services/Rules/Evaluation/EvaluateActionJobHandler.cs",
        "Services/Rules/Execution/ClaimOnlyRow.cs",
        "Services/Rules/Execution/EngineEventColumns.cs",
        "Services/Rules/Execution/EngineEventCreator.cs",
        "Services/Rules/Execution/EngineRowSeal.cs", // task 405h: one of the values the seal covers; read to check the row, never written
        "Services/Rules/Execution/SourceDeletedAction.cs", // task 405h (uac-r2 2026-12-23): the sealed values with the candidate source Action; compares, never writes
        "Services/Rules/Execution/Core/RenewalPeriodTaskGuard.cs", // task 405n: finds a period's Tasks by the stamp (the query's filter and its K3 re-check), never writes it
        "Services/Rules/Execution/Intake/CandidateEventCreator.cs", // task 500b: a docket candidate's create binds the right it is filed under, once
        "Services/Rules/Execution/Intake/CandidateRow.cs", // task 500b: holds the row's right against its payload's; never writes it
        "Services/Rules/Execution/Intake/DataverseCandidateStore.cs", // task 500b: the join to the right's office; never writes it
        "Services/Rules/Intake/Gate/FactResolverCandidateAccess.cs", // task 500b: a filter of a read as the caller, for an Action already on the right; never writes it
        "Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs",
        "Services/Rules/Execution/Outcomes/Events/RightNotice.cs", // task 405d: hands its caller's right to the creator and finds the right's notices by the stamp (the check follows)
        "Services/Rules/Execution/Outcomes/Fields/HeldFieldChange.cs",
        "Services/Rules/Execution/Outcomes/Fields/UpdateFieldHandler.cs",
        "Services/Rules/Execution/Outcomes/Ip/EngineRenewalCloseInProgress.cs", // task 405ad: finds a period's Tasks by the stamp (the query's filter and its K3 re-check), never writes it
        "Services/Rules/Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs", // task 405b part 2: reads by the stamp (the query's filter and its K3 re-check), never writes it
        "Services/Rules/Recalculation/RecalculationService.cs",
        "Services/Rules/Recalculation/RollbackService.cs",
        "Services/Rules/Timeline/ActualEventReader.cs", // task 405ad (uac-r2 2026-12-26): in the one method TimelineFilter names: finds rows by the stamp for rights the caller was resolved for; the check follows; never writes
        "Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.cs", // task 405l: finds the Tasks of a page of rights by the stamp (the query's filter; the check follows), never writes it
        "Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.Runs.cs", // task 405l: a query's filter for the right's Actions, whose ids lead to runs; never writes it
        "Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.Completions.cs", // task 405l: a query's filter for the Actions of a page of rights (the check follows); never writes it
    ];

    /// <summary>
    /// The one shared-library file that may name the column, by repo-relative path. Data-onboarding task 015 step 4 (slice 4a): the
    /// shared copy of <c>EngineEventColumns.WriterOnly</c> (<c>RecordColumnSets.EventWriterOnlyColumns</c>), a read-only
    /// REFUSAL set: the server-owned-columns rule refuses a payload that names it, on the BFF and the onboarding bulk path
    /// alike. It writes nothing and files nothing. A test pins it equal to <c>EngineEventColumns.WriterOnly</c>.
    /// </summary>
    private const string SharedNamingFile = "src/server/shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs";

    /// <summary>
    /// Where, in <see cref="SharedNamingFile"/>, the one mention may sit: the initializer of the shared writer-only set, anchored on
    /// the WHOLE declaration at the start of a line (uac-r2 pass 1: a substring would also match the tail of another field's name,
    /// such as <c>WritableEventWriterOnlyColumns = Of(</c>).
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex SharedNamingInitializer = new(
        @"^\s*public static readonly FrozenSet<string> EventWriterOnlyColumns = Of\(",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether this is the allowed shared mention: the file IS <see cref="SharedNamingFile"/> (repo-relative path equality), it holds
    /// exactly ONE <see cref="SharedNamingInitializer"/> declaration, it names the column exactly ONCE, and that one mention sits inside
    /// that declaration's initializer (from its opening to the <c>;</c> that ends it). A second declaration, a second mention anywhere
    /// in the file, or the one mention outside the initializer, is not allowed.
    /// </summary>
    private static bool IsTheAllowedSharedMention(string path, string text)
    {
        if (!string.Equals(path.Replace('\\', '/'), SharedNamingFile, StringComparison.Ordinal))
            return false;

        var mentions = new List<int>();
        for (var at = text.IndexOf("engineright", StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf("engineright", at + 1, StringComparison.OrdinalIgnoreCase))
            mentions.Add(at);
        if (mentions.Count != 1)
            return false;

        var declarations = SharedNamingInitializer.Matches(text);
        if (declarations.Count != 1)
            return false;
        var start = declarations[0].Index + declarations[0].Length;
        var end = text.IndexOf(';', start);
        return end > start && mentions[0] > start && mentions[0] < end;
    }

    /// <summary>
    /// Task 405h: the pure form of the seal, whose input record has the right as one of its values. It reads and writes nothing (<c>Spaarke.Rules</c> has
    /// no data access), so the whole file is allowed, by repo-relative path equality.
    /// </summary>
    private const string SealFile = "src/server/shared/Spaarke.Rules/Plans/EventSeal.cs";

    /// <summary>
    /// Task 414c: the files of the library <c>Spaarke.Rules.Data</c> that may name the column, by repo-relative path equality: its name, which the BFF's constant refers to, and the reader
    /// of the Actions and Tasks about a page of rights. The library has no member that writes (<see cref="RulesDataLibrarySurfaceGuardTests"/>).
    /// </summary>
    private static readonly string[] LibraryFiles =
    [
        "src/server/shared/Spaarke.Rules.Data/RulesEventColumns.cs",
        "src/server/shared/Spaarke.Rules.Data/RulesEventPageReader.cs",
        "src/server/shared/Spaarke.Rules.Data/RulesEventRow.cs",
    ];

    /// <summary>The ownership parents, whose <c>Citations</c> declares the engine right a citation (uac-r2, 2026-12-17: accepted).</summary>
    private const string CitationFile = "src/server/shared/Spaarke.Dataverse/Invariants/OwnershipParents.cs";

    /// <summary>The one allowed mention, as written: the tuple of the <c>Citations</c> entry, the literal in plain sight (never behind a constant).</summary>
    private static readonly System.Text.RegularExpressions.Regex CitationEntry = new(
        @"\(\s*""sprk_event""\s*,\s*""sprk_engineright""\s*\)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether this is the allowed citation mention: the file IS <see cref="CitationFile"/> (repo-relative path equality), it names the column
    /// (any casing, in code or a comment) exactly ONCE, and that one mention is the <c>("sprk_event", "sprk_engineright")</c> tuple. A
    /// second mention anywhere in the file, or the one mention in another shape (a constant, another table's tuple), is not allowed.
    /// </summary>
    private static bool IsTheAllowedCitationMention(string path, string text)
    {
        if (!string.Equals(path.Replace('\\', '/'), CitationFile, StringComparison.Ordinal))
            return false;

        var mentions = new List<int>();
        for (var at = text.IndexOf("engineright", StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf("engineright", at + 1, StringComparison.OrdinalIgnoreCase))
            mentions.Add(at);
        if (mentions.Count != 1)
            return false;

        var entries = CitationEntry.Matches(text);
        return entries.Count == 1 && mentions[0] > entries[0].Index && mentions[0] < entries[0].Index + entries[0].Length;
    }

    [Fact(DisplayName = "411c condition 4: sprk_engineright is named in src/server only by the reviewed rules-engine files, never by the engine writer")]
    public void TheColumn_IsNamedOnlyByTheRulesEngine()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f), SourceScan.ReadText(f))).ToArray();

        var outside = NamedOutsideTheEngine(files);
        Assert.True(outside.Length == 0,
            "sprk_engineright is the engine's own lookup: no family edge, ownership map, membership allow-list or filing map may name it, and " +
            "no update path writes it. Named outside Services/Rules/ (or by EngineEventWriter.cs):\n" + string.Join("\n", outside));

        // Armed, and not stale: every reviewed file is found naming it.
        foreach (var allowed in NamingFiles)
            Assert.Contains(files, f => f.Item1.Replace('\\', '/').EndsWith("/Sprk.Bff.Api/" + allowed, StringComparison.Ordinal) && Names(f.Item2));
        Assert.Contains(files, f => IsTheAllowedSharedMention(f.Item1, f.Item2));
        Assert.Contains(files, f => IsTheAllowedCitationMention(f.Item1, f.Item2));
        Assert.Contains(files, f => f.Item1.Replace('\\', '/') == SealFile && Names(f.Item2));
        Assert.All(LibraryFiles, file => Assert.Contains(files, f => f.Item1.Replace('\\', '/') == file && Names(f.Item2)));
    }

    [Fact(DisplayName = "411c condition 4 controls: the name outside the reviewed files fires (another Rules file, the engine writer, outside Rules), in any casing; in a reviewed file it does not")]
    public void WhereTheColumnIsNamed_MustFireAndMustNotFire()
    {
        (string, string)[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs", "new Edge(Event, \"sprk_engineright\", IpRight)"),
            ("src/server/api/Sprk.Bff.Api/Services/Ai/Membership/Allow.cs", "[\"sprk_EngineRight@odata.bind\"]"),
            ("src/server/shared/Spaarke.Dataverse/Columns.cs", "const string X = \"SPRK_ENGINERIGHT\";"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs", "fields[EngineEventColumns.EngineRight] = right;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.cs", "fields[EngineEventColumns.EngineRight] = right;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs.bak/Other.cs", "EngineRight"),
            // Data-onboarding 015 step 4a: the shared allowance is the file AND its one initializer mention, nothing wider.
            (SharedNamingFile, SharedFile(initializerMentions: 2)), // a second mention in the initializer's file
            (SharedNamingFile, SharedFile(initializerMentions: 1) + "    const string Other = \"sprk_engineright\";\n"), // a second mention outside it
            (SharedNamingFile, SharedFile(initializerMentions: 0) + "    private static void M() { var c = \"sprk_engineright\"; }\n"), // the one mention, in a method body
            ("src/server/shared/Spaarke.Dataverse/Invariants/ServerOwnedColumnRule.cs", SharedFile(initializerMentions: 1)), // the same mention, another shared file
            // uac-r2 pass 1: the locator is the whole declaration, the file is path-equal, and there is one declaration only.
            (SharedNamingFile, // the mention in ANOTHER field whose name ends with the shared set's, which the shared set then copies
                "public static class RecordColumnSets\n{\n"
                + "    public static readonly FrozenSet<string> WritableEventWriterOnlyColumns = Of(\"sprk_engineright\");\n"
                + "    public static readonly FrozenSet<string> EventWriterOnlyColumns = Of([.. WritableEventWriterOnlyColumns]);\n"),
            (SharedNamingFile, SharedFile(initializerMentions: 1) // a second declaration of the shared set
                + "    public static readonly FrozenSet<string> EventWriterOnlyColumns = Of(\"sprk_rulekey\");\n"),
            ("src/server/shared/Copy/" + SharedNamingFile, SharedFile(initializerMentions: 1)), // a path that only ENDS with the file's
            ("other/" + SharedNamingFile, SharedFile(initializerMentions: 1)),
            // uac-r2 2026-12-17: the ownership parents may name it exactly once, as the Citations tuple, and nowhere else.
            (CitationFile, CitationFileText() + "         // sprk_engineright names the right the row is about\n"), // a second mention, in a comment
            (CitationFile, CitationFileText() + "    private const string EngineRight = \"sprk_engineright\";\n"), // a second mention, behind a constant
            (CitationFile, CitationFileText() + "    (\"sprk_event\", \"sprk_engineright\"),\n"), // a second tuple
            (CitationFile, CitationFileText().Replace("(\"sprk_event\", \"sprk_engineright\")", "(\"sprk_task\", \"sprk_engineright\")")), // the one mention, on another table
            (CitationFile, "private const string EngineRight = \"sprk_engineright\";\n"), // the one mention, behind a constant
            (CitationFile + ".bak/Other.cs", CitationFileText()), // a path that only STARTS with the file's
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs", CitationFileText()), // the resolver asks the list; it keeps no copy
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs", CitationFileText()), // the same mention, another file
            ("other/" + CitationFile, CitationFileText()),
            ("src/server/shared/Spaarke.Rules.Data/IpFactPageReader.cs", "RulesEventColumns.EngineRight"), // task 414c: another file of the library
            ("other/" + LibraryFiles[0], "EngineRight"),
            ("other/" + SealFile, "public Guid? EngineRight { get; init; }"), // task 405h: the seal's own file only
            ("src/server/shared/Spaarke.Rules/Plans/Other.cs", "public Guid? EngineRight { get; init; }"),
        ];
        foreach (var file in fire)
            Assert.True(NamedOutsideTheEngine([file]).Length == 1, file.Item1 + " must fire");

        (string, string)[] quiet =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs", "body[EngineRightBind] = right;"),
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs", "new Edge(Event, \"sprk_regardingipright\", IpRight)"),
            (SharedNamingFile, SharedFile(initializerMentions: 1)), // the one mention, inside the initializer
            (CitationFile, CitationFileText()), // the one mention, the Citations tuple
            (SealFile, "public Guid? EngineRight { get; init; }"),
        ];
        Assert.Empty(NamedOutsideTheEngine(quiet));
    }

    /// <summary>A stand-in for <c>OwnershipParents.cs</c>: the citation set, naming the column once, as its tuple.</summary>
    private static string CitationFileText() =>
        "public static class OwnershipParents\n{\n    private static readonly FrozenSet<(string Table, string Column)> Citations = new[]\n        {\n"
        + "            (\"sprk_signal\", \"sprk_policy\"),\n            (\"sprk_event\", \"sprk_engineright\"),\n        }.ToFrozenSet();\n";

    /// <summary>A stand-in for <c>RecordColumnSets.cs</c>: the writer-only initializer, naming the column <paramref name="initializerMentions"/> times.</summary>
    private static string SharedFile(int initializerMentions) =>
        "public static class RecordColumnSets\n{\n    public static readonly FrozenSet<string> EventWriterOnlyColumns = Of(\n        \"sprk_rulekey\",\n"
        + string.Concat(Enumerable.Repeat("        \"sprk_engineright\",\n", initializerMentions))
        + "        \"sprk_blockid\");\n";

    private static bool Names(string text) => text.Contains("engineright", StringComparison.OrdinalIgnoreCase);

    private static string[] NamedOutsideTheEngine(IEnumerable<(string Path, string Text)> files) =>
        files.Where(f => Names(f.Text) && !IsTheAllowedSharedMention(f.Path, f.Text) && !IsTheAllowedCitationMention(f.Path, f.Text))
            .Select(f => f.Path.Replace('\\', '/'))
            .Where(p => p != SealFile && !LibraryFiles.Contains(p) && !NamingFiles.Any(allowed => p.EndsWith("/Sprk.Bff.Api/" + allowed, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToArray();

    // ── 2b. Who reads the engine's read set (task 412, uac-r2 pass 2) ──

    /// <summary>
    /// The only BFF types that may reference <see cref="EvaluateActionJobHandler.ClaimsEngineReadColumns"/> (with their nested types). The
    /// property hands out the engine's read set, <c>sprk_engineright</c> included, under a name the source pin above does not match, so a file
    /// outside <see cref="NamingFiles"/> could reach the column through it unseen (uac-r2 pass 2 mutant A03: a write dictionary built from it).
    /// <see cref="IpActionEntry"/> selects it to refuse an engine row; it writes nothing. A new reader is a uac-r2 review item.
    /// </summary>
    private static readonly Type[] ReadSetReaders = [typeof(IpActionEntry), typeof(EvaluateActionJobHandler)];

    [Fact(DisplayName = "412 (uac-r2 pass 2): only IpActionEntry and EvaluateActionJobHandler reference ClaimsEngineReadColumns (IL)")]
    public void OnlyTheReviewedTypes_ReadTheEngineReadSet()
    {
        var readers = ReadSetReadersIn(BffTypes.Value);

        Assert.True(readers.All(ReadSetReaders.Contains),
            "EvaluateActionJobHandler.ClaimsEngineReadColumns carries sprk_engineright past the source pin. Only IpActionEntry (and the handler " +
            "itself) may reference it. Found:\n" + string.Join("\n", readers.Where(r => !ReadSetReaders.Contains(r)).Select(r => r.FullName)));
        Assert.Contains(typeof(IpActionEntry), readers); // armed: the known reader is found (its static column list)
    }

    [Fact(DisplayName = "412 (uac-r2 pass 2) controls: another type reading ClaimsEngineReadColumns fires (a method, a static initializer, a lambda); the two reviewed types and a name only do not")]
    public void WhoReadsTheEngineReadSet_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(EngineReadSetControlMethod), typeof(EngineReadSetControlStaticInitializer), typeof(EngineReadSetControlLambda) })
            Assert.Equal([control], ReadSetReadersIn(IlCallScan.WithNested(control)));

        Assert.Equal([typeof(IpActionEntry)], ReadSetReadersIn(IlCallScan.WithNested(typeof(IpActionEntry))));
        Assert.All(ReadSetReadersIn(IlCallScan.WithNested(typeof(EvaluateActionJobHandler))), r => Assert.Equal(typeof(EvaluateActionJobHandler), r));
        Assert.Empty(ReadSetReadersIn([typeof(EngineReadSetControlNameOnly)]));
    }

    private static Type[] ReadSetReadersIn(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == "get_" + nameof(EvaluateActionJobHandler.ClaimsEngineReadColumns))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();

    // ── 2c. Who compares an engine row's right (tasks 405b, 405h) ──

    /// <summary>
    /// The only BFF types that may read an engine row's right from the row itself: <see cref="VerifiedEngineRow.RightId"/>, the sealed value behind it
    /// (<see cref="Spaarke.Rules.Plans.EventSealValues.EngineRight"/>) and <see cref="EngineEventColumns.StillNames"/>. They carry <c>sprk_engineright</c>
    /// under names the source pin above does not match, as in 2b. Each compares the right with the one its write, evaluation, notice or renewal is about, or
    /// hands the verified one on. A new reader is a uac-r2 review item.
    /// </summary>
    private static readonly Type[] RightReaders =
    [
        typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService),
        typeof(EngineEventCreator), // a claim holder's own right, for the caller to compare
        typeof(EngineEventWriter), // in the read a close's or a confirm's conditional write is bound to
        typeof(EngineEventRegardingLock), // task 405ag: an Action may go back only to the right all its verified rows are sealed to
        typeof(CompletionActionEnqueuer), typeof(CompletionRegarding), typeof(TaskMissedRegarding),
        typeof(EngineRenewalTaskConfirmation), typeof(IpRenewalCompletionIntake),
        typeof(IpRenewalCorrectionIntake), // task 405ad: a period's Action and people count for a correction Task only from rows sealed to the raise's right; it reads, and writes no stamp
        typeof(EngineRenewalCloseInProgress), // task 405ad: a Task counts for the asked right only when it is sealed to it; it reads, and writes nothing
        typeof(Sprk.Bff.Api.Services.Rules.Evaluation.EngineOpenBlockReader),
        typeof(RecalculationService),
        typeof(RecalculationCorrections), // task 405ad (uac-r2 2026-12-26): in the one method CorrectedActionLookUp names; gives ids and the right to the correction check only
        typeof(Sprk.Bff.Api.Services.Rules.Execution.Deletion.ActionDeletion), // task 405an: in the methods ActionDeletionReaders names; the right goes into the answer and the marks of a delete; it writes no stamp
        typeof(SourceDeletedAction), // task 405h: the right the key is for, and the one its answer gives the run (its readers: EngineRowSealGuardTests)
        typeof(Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalPeriodTaskGuard), // task 405n: in the one method PeriodTaskLookUp names
        typeof(Sprk.Bff.Api.Services.Rules.Evaluation.HeldRenewalItem), // task 405n (uac-r2 2026-12-24, item 1): the comparison is about the held item's own right
        typeof(Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields.AcceptHeldChangeService), // task 405n: a held change and its Task must name the same right
        typeof(Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartActions), // task 405o: an Action may be run for a right only when it is sealed to it; it reads, and writes nothing
        typeof(Sprk.Bff.Api.Services.Rules.Execution.Intake.CandidateRow), // task 500b: a docket candidate's row and its payload must name the same right
        typeof(Sprk.Bff.Api.Services.Rules.Closures.TaskRowCloseSource), // task 405as: the verified Task's own right, which its source Action and the new Action must have too, and under which a close is listed; writes no event
    ];

    /// <summary>
    /// The one method of <c>RenewalPeriodTaskGuard</c> that reads a row's right (uac-r2 2026-12-22). Reason: before a renewal Task is created, a row counts as the
    /// Task the period already has only when this application created it for nobody, it is verified and it is about this right. It reads, and answers ids only.
    /// </summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig PeriodTaskLookUp = IpCloseWriterCallSiteGuardTests.Sig(
        "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalPeriodTaskGuard", "FindAsync",
        "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest", "Spaarke.Rules.Plans.CreateTaskIntent", "System.Nullable`1<System.Guid>", "System.Threading.CancellationToken");

    /// <summary>
    /// The other one (task 405n, slices 2e and 2g). Reason: an evaluation plans a held renewal Task again only when it is a verified row. It asks for the
    /// rows of one right, and answers verified rows.
    /// </summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig PeriodHeldItemLookUp = IpCloseWriterCallSiteGuardTests.Sig(
        "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalPeriodTaskGuard", "FindHeldAsync",
        "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest", "Sprk.Bff.Api.Services.Rules.Evaluation.RenewalCheckPeriod", "System.Threading.CancellationToken");

    /// <summary>
    /// The one method of <c>RecalculationCorrections</c> that reads a row's right (task 405ad, uac-r2 2026-12-26). Reason: whether an Action is a verified
    /// completion Action of a renewal period, and of which right. It reads, and gives ids and the right to the correction check only.
    /// </summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig CorrectedActionLookUp = IpCloseWriterCallSiteGuardTests.Sig(
        "Sprk.Bff.Api.Services.Rules.Recalculation.RecalculationCorrections", "RecordedAsync",
        "Spaarke.Dataverse.IGenericEntityService", "System.Collections.Generic.IReadOnlyList`1<System.Guid>", "System.Collections.Generic.ICollection`1<System.Guid>",
        "System.Threading.CancellationToken");

    /// <summary>The methods of <paramref name="type"/>, by full signature, that ask the shared check or read a row's right.</summary>
    private static List<string> RowReadersOf(Mono.Cecil.ModuleDefinition module, string type) =>
        IpCloseWriterCallSiteGuardTests.References(module)
            .Where(r => r.Outer == type
                && ((r.TargetType == typeof(EngineRowSeal).FullName && r.TargetName is nameof(EngineRowSeal.Verify) or nameof(EngineRowSeal.VerifyAndLog))
                    || (r.TargetType == typeof(VerifiedEngineRow).FullName && r.TargetName == "get_" + nameof(VerifiedEngineRow.RightId))
                    || (r.TargetType == typeof(EngineEventColumns).FullName && r.TargetName is nameof(EngineEventColumns.StillNames) or nameof(EngineEventColumns.ReadEngineRight))))
            .Select(r => r.Source).Distinct().Order(StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "405ad (uac-r2 2026-12-26): of RecalculationCorrections one method reads a row's right, pinned by full signature; a second method of a type fires")]
    public void TheCorrectedActionLookUp_IsOneMethod()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        Assert.Equal([CorrectedActionLookUp.ToString()], RowReadersOf(module, CorrectedActionLookUp.Type));

        using var controls = Mono.Cecil.ModuleDefinition.ReadModule(typeof(RowRightControlSecondMethod).Assembly.Location);
        var found = RowReadersOf(controls, typeof(RowRightControlSecondMethod).FullName!);
        Assert.Equal(3, found.Count);
        Assert.All(new[] { "::RecordedAsync(", "::Another(", "::Asks(" }, name => Assert.Contains(found, f => f.Contains(name, StringComparison.Ordinal)));
    }

    private const string TimelineReader = "Sprk.Bff.Api.Services.Rules.Timeline.ActualEventReader";

    /// <summary>
    /// The one method of the timeline's reader that names the engine's right as a column (task 405ad, uac-r2 2026-12-26). Reason: the read as the signed-in person
    /// finds rows by it, for rights that person was resolved for. <see cref="TimelineAnswer"/> takes its value from the answer, <see cref="TimelineCheck"/> follows,
    /// and nothing is written.
    /// </summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig TimelineFilter = IpCloseWriterCallSiteGuardTests.Sig(TimelineReader, "FetchXmlOf",
        "System.Collections.Generic.IReadOnlyList`1<System.Guid>");

    /// <summary>The one method that takes the value of the column from the caller's answer: it only says that the row is one to ask about.</summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig TimelineAnswer = IpCloseWriterCallSiteGuardTests.Sig(TimelineReader, "EventOf",
        "System.Text.Json.JsonElement", "System.Collections.Generic.IReadOnlySet`1<System.Guid>");

    /// <summary>The one method that asks, as the application, which rows are verified and of which right (<see cref="EvaluateActionJobHandler.VerifiedRightsAsync"/>).</summary>
    internal static readonly IpCloseWriterCallSiteGuardTests.MemberSig TimelineCheck = IpCloseWriterCallSiteGuardTests.Sig(TimelineReader, "ShownAsync",
        $"System.Collections.Generic.List`1<{TimelineReader}/ReadRow>", "System.Collections.Generic.HashSet`1<System.Guid>", "System.Threading.CancellationToken");

    /// <summary>
    /// The methods of <paramref name="type"/>, with its nested and generated types, whose code has a text that names the engine's right:
    /// <paramref name="asColumn"/>, the column itself; otherwise in any other form.
    /// </summary>
    private static List<string> NamersOf(Mono.Cecil.ModuleDefinition module, string type, bool asColumn)
    {
        static IEnumerable<Mono.Cecil.TypeDefinition> WithNested(Mono.Cecil.TypeDefinition t) => t.NestedTypes.SelectMany(WithNested).Prepend(t);
        return WithNested(module.GetType(type)).SelectMany(t => t.Methods).Where(m => m.HasBody
                && m.Body.Instructions.Any(i => i.Operand is string text && text.Contains("engineright", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(text, Column, StringComparison.OrdinalIgnoreCase) == asColumn))
            .Select(m => $"{m.DeclaringType.FullName}::{m.Name}({string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName))})").Order(StringComparer.Ordinal).ToList();
    }

    [Fact(DisplayName = "405ad (uac-r2 2026-12-26): of the timeline's reader one method finds rows by the engine's right, one takes its value from the answer and one asks the check, which nobody else asks, pinned by full signature; another method of a type fires")]
    public void TheTimelinesStamp_IsOneMethod_AndTheCheckFollows()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        Assert.Equal([TimelineFilter.ToString()], NamersOf(module, TimelineReader, asColumn: true));
        Assert.Equal([TimelineAnswer.ToString()], NamersOf(module, TimelineReader, asColumn: false));
        Assert.Equal([TimelineCheck.ToString()], IpCloseWriterCallSiteGuardTests.References(module)
            .Where(r => r.TargetType == typeof(EvaluateActionJobHandler).FullName && r.TargetName == nameof(EvaluateActionJobHandler.VerifiedRightsAsync))
            .Select(r => r.Source).Distinct().ToList());

        using var controls = Mono.Cecil.ModuleDefinition.ReadModule(typeof(StampNameControl).Assembly.Location);
        var found = NamersOf(controls, typeof(StampNameControl).FullName!, asColumn: true);
        Assert.Equal(3, found.Count);
        Assert.All(new[] { "::Filter(", "::.cctor(", "b__" }, name => Assert.Contains(found, f => f.Contains(name, StringComparison.Ordinal)));
        Assert.Contains("::Answer(", Assert.Single(NamersOf(controls, typeof(StampNameControl).FullName!, asColumn: false)));
    }

    /// <summary>Task 405an: the methods of <c>ActionDeletion</c> that ask the check or read a row's right: the read of the chosen Action, of the rows under it, and what each is.</summary>
    private static readonly string[] ActionDeletionReaders = ["ChosenAsync", "NodeOf", "ReadAllAsync", "WhenKeptOf"];

    [Fact(DisplayName = "405an: of ActionDeletion only the listed methods ask the check or read a row's right")]
    public void TheReadOfADelete_IsTheListedMethods()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var found = RowReadersOf(module, typeof(Sprk.Bff.Api.Services.Rules.Execution.Deletion.ActionDeletion).FullName!);

        Assert.True(found.Count == ActionDeletionReaders.Length && ActionDeletionReaders.All(name => found.Count(f => f.Contains($"::{name}(", StringComparison.Ordinal)) == 1),
            "ActionDeletion asks the check or reads a row's right in other methods than the listed ones. Found:\n" + string.Join("\n", found));
    }

    /// <summary>Task 405ap: the right's open renewal Tasks, whose description may have to say that an instruction was not applied. The write checks the right again.</summary>
    private static readonly IpCloseWriterCallSiteGuardTests.MemberSig OpenTasksLookUp = IpCloseWriterCallSiteGuardTests.Sig(
        "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalPeriodTaskGuard", "FindOpenAsync",
        "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest", "System.Threading.CancellationToken");

    private static readonly string[] PeriodLookUps = [PeriodTaskLookUp.ToString(), PeriodHeldItemLookUp.ToString(), OpenTasksLookUp.ToString()];

    [Fact(DisplayName = "405n (uac-r2 2026-12-22), 405h: the period's look-ups, for its Task, for its held items and for the open Tasks (405ap), each ask the shared check, and the first alone reads the right, pinned by full signature")]
    public void ThePeriodLookUps_AskTheCheck()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = IpCloseWriterCallSiteGuardTests.References(module).Where(r => r.Outer == PeriodTaskLookUp.Type).ToList();
        List<string> Askers(Type target, params string[] names) =>
            references.Where(r => r.TargetType == target.FullName && names.Contains(r.TargetName)).Select(r => r.Source).Distinct().ToList();

        Assert.Equal(PeriodLookUps.Order(StringComparer.Ordinal), Askers(typeof(EngineRowSeal), nameof(EngineRowSeal.Verify), nameof(EngineRowSeal.VerifyAndLog)).Order(StringComparer.Ordinal));
        Assert.Equal([PeriodTaskLookUp.ToString()], Askers(typeof(VerifiedEngineRow), "get_" + nameof(VerifiedEngineRow.RightId)));
        Assert.Empty(Askers(typeof(EngineEventColumns), nameof(EngineEventColumns.StillNames), nameof(EngineEventColumns.ReadEngineRight)));
    }

    [Fact(DisplayName = "405b, 408b B1, 405h: only the reviewed types read an engine row's right from the row (IL)")]
    public void OnlyTheReviewedTypes_ReadTheRowsRight()
    {
        var users = RightReadersIn(BffTypes.Value);

        Assert.True(users.All(RightReaders.Contains),
            "A verified row hands out sprk_engineright past the source pin. Found:\n" +
            string.Join("\n", users.Where(u => !RightReaders.Contains(u)).Select(u => u.FullName)));
        Assert.All(RightReaders, reviewed => Assert.Contains(reviewed, users)); // armed, and not stale
    }

    [Fact(DisplayName = "405b, 405h controls: another type reading a row's right fires (a method, a static initializer, a lambda, the sealed value); a name only does not")]
    public void WhoReadsTheRowsRight_MustFireAndMustNotFire()
    {
        foreach (var control in new[]
                 {
                     typeof(RowRightControlMethod), typeof(RowRightControlStaticInitializer), typeof(RowRightControlLambda), typeof(RowRightControlSealedValue),
                 })
            Assert.Equal([control], RightReadersIn(IlCallScan.WithNested(control)));

        Assert.Empty(RightReadersIn([typeof(RowRightControlNameOnly)]));
    }

    private static Type[] RightReadersIn(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => (r.Target.DeclaringType == typeof(VerifiedEngineRow) && r.Target.Name == "get_" + nameof(VerifiedEngineRow.RightId))
                        || (r.Target.DeclaringType == typeof(Spaarke.Rules.Plans.EventSealValues)
                            && r.Target.Name == "get_" + nameof(Spaarke.Rules.Plans.EventSealValues.EngineRight))
                        || (r.Target.DeclaringType == typeof(EngineEventColumns) && r.Target.Name == nameof(EngineEventColumns.StillNames)))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(EngineEventColumns) && t != typeof(VerifiedEngineRow))
            .Distinct()
            .ToArray();

    // ── 3. What it files ──

    [Fact(DisplayName = "411c condition 4: the engine right files nothing: no filing lookup, family edge, lineage or core-ancestor lookup; it is a citation, never an ownership parent lookup")]
    public void TheEngineRight_FilesNothing()
    {
        var bind = new DataverseWriteItemMapper.MappedLookup(Column, EngineEventColumns.EngineRightTable, "sprk_iprights", Guid.NewGuid());

        Assert.False(RecordCreationService.IsFilingLookup(EngineEventColumns.Table, bind), "the creator's bind would file the engine row under the right");
        Assert.DoesNotContain(RecordFamilyEdges.All, e => string.Equals(e.LookupColumn, Column, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Column, SecureChildLineage.Children[EngineEventColumns.Table].Lookups.Keys);
        Assert.DoesNotContain(CoreAncestorResolver.CoreAncestorLookups, l => string.Equals(l.LookupAttribute, Column, StringComparison.OrdinalIgnoreCase));
        // Merge with spaarke-ip-module-r1 task 030 (2026-12-17): sprk_ipright IS an ownership parent there (a right files its links,
        // classes and the activities regarding it), so the engine right is declared a citation on sprk_event instead: it names the right
        // the row is about and files nothing (OwnershipParents.Citations). The filing check above reads that declaration.
        Assert.True(RecordOwnershipResolver.IsCitation(EngineEventColumns.Table, Column),
            "sprk_event.sprk_engineright must be a citation lookup while sprk_ipright is an ownership parent");
    }

    [Fact(DisplayName = "411c condition 4 control: the filing check fires for a lookup to an ownership parent (the same shape, another table)")]
    public void WhatItFiles_MustFire()
    {
        var toTheSourceAction = new DataverseWriteItemMapper.MappedLookup("sprk_regardingevent", EngineEventColumns.Table, "sprk_events", Guid.NewGuid());
        Assert.True(RecordCreationService.IsFilingLookup(EngineEventColumns.Table, toTheSourceAction));
    }
}

// Compiled control fixtures for EngineRightStampGuardTests. Never run; only their IL is read.

/// <summary>MUST FIRE (2c): compares the row's right in a method.</summary>
internal static class RowRightControlMethod
{
    internal static bool Ask(Microsoft.Xrm.Sdk.Entity row, Guid action, Guid right) => EngineEventColumns.StillNames(row, action, right);
}

/// <summary>MUST FIRE (the pin of one method): a second method of a type reads the right, in a lambda, and a third asks the check.</summary>
internal static class RowRightControlSecondMethod
{
    internal static async Task<Guid?> RecordedAsync(VerifiedEngineRow row)
    {
        await Task.Yield();
        return row.RightId;
    }

    internal static Func<Guid?> Another(VerifiedEngineRow row) => () => row.RightId;

    internal static object Asks(Microsoft.Xrm.Sdk.Entity row, Guid app) => EngineRowSeal.Verify(row, app);
}

/// <summary>MUST FIRE (task 405ad): beside the one method, a static list and a lambda name the column, and one method its value. The last method names neither.</summary>
internal static class StampNameControl
{
    private static readonly string[] Listed = ["sprk_eventid", EngineEventColumns.EngineRight];

    internal static string Filter() => EngineEventColumns.EngineRight;

    internal static string Answer() => $"_{EngineEventColumns.EngineRight}_value";

    internal static Func<string> Lambda() => () => EngineEventColumns.EngineRight.Trim(Listed[0][0]);

    internal static string Another() => EngineEventColumns.SourceAction;
}

/// <summary>MUST FIRE (2c): takes the comparison in a static initializer.</summary>
internal static class RowRightControlStaticInitializer
{
    internal static readonly Func<Microsoft.Xrm.Sdk.Entity, Guid?, Guid?, bool> Compare = EngineEventColumns.StillNames;
}

/// <summary>MUST FIRE (2c): reads a verified row's right in a lambda.</summary>
internal static class RowRightControlLambda
{
    internal static Func<Guid?> Of(VerifiedEngineRow row) => () => row.RightId;
}

/// <summary>MUST FIRE (2c): reads the sealed value behind it.</summary>
internal static class RowRightControlSealedValue
{
    internal static Guid? Of(VerifiedEngineRow row) => row.Values.EngineRight;
}

/// <summary>MUST NOT FIRE (2c): names the members only.</summary>
internal static class RowRightControlNameOnly
{
    internal static string Name() => nameof(EngineEventColumns.StillNames) + nameof(VerifiedEngineRow.RightId);
}

/// <summary>MUST FIRE: a class that is not a reviewed create site builds an engine create.</summary>
internal static class EngineRightControlOutsideBuilder
{
    internal static EngineEventCreate Build(EngineEventStamp stamp) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "k", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green);
}

/// <summary>MUST FIRE: re-points a create's engine right.</summary>
internal static class EngineRightControlRepoint
{
    internal static EngineEventCreate Repoint(EngineEventCreate create, Guid right) => create with { EngineRightId = right };
}

/// <summary>MUST FIRE (each origin pin): hands a right to a create site from a class that is no verified source.</summary>
internal static class EngineRightControlOrigins
{
    internal static object[] Build(PlanExecutionRequest request, FieldWriteRequest write, HeldFieldChangeRequest held, EngineEventStamp stamp, Guid right,
        RenewalPeriodCompletion period) =>
    [
        new PlanExecutionRequest(Guid.NewGuid(), Guid.NewGuid(), right, null, "evaluate", default!, default!, default!),
        request with { RightId = right },
        ClaimOnlyRow.Create(Guid.NewGuid(), right, "k", stamp),
        write with { EngineRightId = right },
        new HeldFieldChangeRequest(Guid.NewGuid(), right, stamp, Guid.NewGuid(), "c", null, "v", null),
        held with { EngineRightId = right },
        new RenewalPeriodCompletion(Guid.NewGuid(), right, 1, "t", default, stamp, "r"),
        period with { RightId = right },
    ];
}

/// <summary>MUST NOT FIRE: only names the property.</summary>
internal static class EngineRightControlNameOnly
{
    internal static string Name() => nameof(EngineEventCreate.EngineRightId);
}

/// <summary>MUST FIRE: a method reading the engine read set (mutant A03's shape: a write dictionary built from it).</summary>
internal static class EngineReadSetControlMethod
{
    internal static Dictionary<string, object?> Run() => EvaluateActionJobHandler.ClaimsEngineReadColumns.ToDictionary(c => c, _ => (object?)null);
}

/// <summary>MUST FIRE: a static field initialized from the engine read set.</summary>
internal static class EngineReadSetControlStaticInitializer
{
    internal static readonly string[] Columns = [.. EvaluateActionJobHandler.ClaimsEngineReadColumns, "sprk_name"];
}

/// <summary>MUST FIRE: a lambda reading the engine read set.</summary>
internal static class EngineReadSetControlLambda
{
    internal static Func<int> Run() => () => EvaluateActionJobHandler.ClaimsEngineReadColumns.Length;
}

/// <summary>MUST NOT FIRE: only names the property.</summary>
internal static class EngineReadSetControlNameOnly
{
    internal static string Name() => nameof(EvaluateActionJobHandler.ClaimsEngineReadColumns);
}

/// <summary>CONTROL (task 405c): <see cref="Claim(EngineEventCreate, EngineEventClosed)"/> is the allowed method; every other member MUST FIRE.</summary>
internal static class ClosedCreateControlExecutor
{
    internal static EngineEventCreate Claim(EngineEventCreate create, EngineEventClosed closed) => create with { Closed = closed };

    internal static EngineEventCreate Claim(EngineEventCreate create) => create with { Closed = null };

    internal static EngineEventCreate Sibling(EngineEventCreate create, EngineEventClosed closed) => create with { Closed = closed };

    internal static Func<EngineEventCreate, EngineEventCreate> InALambda() => static create => create with { Closed = null };
}

/// <summary>MUST FIRE: an object initializer sets the closed part.</summary>
internal static class ClosedCreateControlInitializer
{
    internal static EngineEventCreate Build(EngineEventStamp stamp, EngineEventClosed closed) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "k", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green) { Closed = closed };
}

/// <summary>MUST FIRE: a <c>with</c> sets the closed part of a create somebody else built.</summary>
internal static class ClosedCreateControlWith
{
    internal static EngineEventCreate Close(EngineEventCreate create, EngineEventClosed closed) => create with { Closed = closed };
}

/// <summary>MUST FIRE: builds the closed part, whoever sets it.</summary>
internal static class ClosedCreateControlConstructor
{
    internal static EngineEventClosed Build() => new(ContentCompletionOutcome.Abandoned, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));
}

/// <summary>MUST FIRE: a <c>with</c> on the closed part itself.</summary>
internal static class ClosedCreateControlChangedCopy
{
    internal static EngineEventClosed Change(EngineEventClosed closed) => closed with { Outcome = ContentCompletionOutcome.Completed };
}

/// <summary>MUST NOT FIRE: reads and names the closed part, and builds and copies a create without it.</summary>
internal static class ClosedCreateControlQuiet
{
    internal static string Name() => nameof(EngineEventCreate.Closed) + nameof(EngineEventClosed);

    internal static bool Read(EngineEventCreate create) => create.Closed is { Outcome: ContentCompletionOutcome.Abandoned };

    internal static EngineEventCreate Open(EngineEventStamp stamp) =>
        new EngineEventCreate(Guid.NewGuid(), Guid.NewGuid(), "k", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green) with { MemberKey = "m" };
}
