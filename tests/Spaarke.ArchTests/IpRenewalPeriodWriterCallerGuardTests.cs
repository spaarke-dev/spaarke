using System.Reflection;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a; uac-r2 conditions 1 and a/e/f, 2026-12-17): the rules engine's renewal period output reaches the IP
/// module through ONE pinned seam. The pins, IL scan of <c>Sprk.Bff.Api</c> (task 062's scan reused, as <see cref="IpCreatingActionWriterGuardTests"/>):
/// <list type="number">
/// <item><b>The writer.</b> <c>IpRenewalPeriodWriter.WriteAsync</c> is app-only and takes no principal, so a write is exactly as trusted as its
/// caller. <see cref="AllowedWriterCallers"/> is exactly <see cref="RaiseRenewalRaise"/>.</item>
/// <item><b>The payload.</b> <c>IpRenewalPeriod</c> has one private constructor and one factory, <c>FromIntent</c>, which builds it only from the
/// engine's <c>RaiseRenewalIntent</c> and its run (ruling 2b). <see cref="AllowedFactoryCallers"/> is exactly <see cref="RaiseRenewalRaise"/>.</item>
/// <item><b>The row state.</b> <c>IpRenewalPeriodWriter.ReadRowStateAsync</c> is called only by the engine's renewal guard, before it reads what it
/// compares a plan with (<see cref="AllowedRowStateCallers"/>, rules task 405n); the write gets that same state through the guard's proof
/// (<see cref="RenewalWriteProofGuardTests"/>). <c>IpRenewalExpectedRow</c> has one private constructor, used only by its own read, and only
/// <c>ReadRowStateAsync</c> calls that read, so a state always comes from the stored row.</item>
/// <item><b>The would-create read.</b> <c>IpRenewalPeriodWriter.WouldCreateAsync</c> writes nothing; <see cref="AllowedWouldCreateCallers"/> is
/// empty, and a caller is added only under uac-r2 review.</item>
/// </list>
/// <para><b>Who is listed.</b> Rules task 405a added its executor method for <c>RaiseRenewalIntent</c>, <c>RaiseRenewalHandler.RaiseAsync</c> (named
/// <c>ApplyAsync</c> until task 405n, which gave it the guard's proof to take), to both lists (one full signature, never a namespace or a wildcard), under uac-r2 review, with its own tests. <c>InteractiveRulesService.CommitAsync</c>
/// (the in-request commit through <c>IPlanExecutor</c>) is NEVER listed (uac-r2 condition e): it reaches the handler only through the executor,
/// is acceptable only while RightSource is unset (<c>RightSourceWiringGuardTests</c>), and if RightSource is ever wired, W3 and 405 go back to
/// uac-r2 first.</para>
/// <para><b>Receivers.</b> The writer implements no interface, is sealed, and nothing derives from it; the payload is a sealed class (no record copy
/// constructor) with exactly one constructor, private. Both pinned below, so a call cannot hide behind an interface or a subclass.</para>
/// <para><b>No way round the two pins</b> (uac-r2 pass 1 F3). <c>newobj IpRenewalPeriod::.ctor</c> appears only inside <c>FromIntent</c>, so a
/// second construction site inside the payload class cannot build one from anything but the intent. Only <c>WriteAsync</c> reaches
/// <c>WritePeriodAsync</c> (shape check, lease) and the standing hand-off (task 064a); only <c>WritePeriodAsync</c> reaches <c>WriteUnderLeaseAsync</c>, and only that reaches <c>CreateAsync</c>, <c>UpdateTarget</c>, <c>RightUpdate</c>,
/// <c>SetEngineColumns</c> and the writer's Dataverse writes (<see cref="InternalPath"/>): a new member of the writer, private or not, that
/// calls them fails.</para>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI), with must-fire controls (a direct call, an awaited call, a method group, a
/// lambda; a lookalike <c>RaiseAsync</c> on another type against the real list; a second construction site of the payload or of the row state; a new member calling the internal
/// path or writing Dataverse) and must-not-fire controls (an allowed caller, a name only, the factory's own construction, the real path's shape,
/// the real assembly with the handler listed). Not covered: reflection and <c>dynamic</c>
/// (code review).
/// </summary>
public class IpRenewalPeriodWriterCallerGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    internal const string Writer = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter";
    internal const string Period = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriod";

    internal const string RowState = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalExpectedRow";

    internal static readonly MemberSig WriteAsync = Sig(Writer, "WriteAsync", Period, RowState, Ct);

    /// <summary>The read of the state every write takes.</summary>
    internal static readonly MemberSig ReadRowState = Sig(Writer, "ReadRowStateAsync", "System.Guid", "System.Nullable`1<System.Guid>", "System.Int32", Ct);

    /// <summary>The read-only "would W3 create this row now".</summary>
    internal static readonly MemberSig WouldCreate = Sig(Writer, "WouldCreateAsync", Period, Ct);

    /// <summary>The row state's own read, its one factory.</summary>
    internal static readonly MemberSig RowStateRead = Sig(RowState, "ReadAsync", EntityService, "System.Guid", "System.Nullable`1<System.Guid>", "System.Int32", Ct);

    internal static readonly MemberSig RowStateConstructor = Sig(RowState, ".ctor", "System.Guid", "System.String");

    internal static readonly MemberSig FromIntent = Sig(Period, "FromIntent", "Spaarke.Rules.Plans.RaiseRenewalIntent", "System.Guid", "System.String", "System.Guid", "System.String");

    /// <summary>The rules engine's RaiseRenewal outcome handler (rules task 405a): the one engine method that builds and writes a W3 period.</summary>
    internal const string RaiseRenewalHandler = "Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.RaiseRenewalHandler";

    /// <summary><c>RaiseRenewalHandler.RaiseAsync</c>, by its full signature (its async state machine counts as the method).</summary>
    internal static readonly MemberSig RaiseRenewalRaise = Sig(RaiseRenewalHandler, "RaiseAsync",
        "Sprk.Bff.Api.Services.Rules.Execution.Core.OutcomeContext", "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalWriteProof", Ct);

    /// <summary>The rules engine's renewal guard, one pass (rules task 405n): the row state first, then the inputs it compares, then the proof that carries both to the write.</summary>
    internal const string GuardSession = "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalRightGuard/Session";

    internal static readonly MemberSig GuardPass = Sig(GuardSession, "PassAsync",
        "System.String", "System.Int32", "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>", "System.Boolean", Ct);

    /// <summary>
    /// The methods allowed to call <c>IpRenewalPeriodWriter.WriteAsync</c>: exactly <see cref="RaiseRenewalRaise"/> (rules task 405a, under uac-r2
    /// review); <c>InteractiveRulesService.CommitAsync</c> never.
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedWriterCallers = new HashSet<MemberSig> { RaiseRenewalRaise };

    /// <summary>
    /// The methods allowed to call <c>IpRenewalPeriod.FromIntent</c>: exactly <see cref="RaiseRenewalRaise"/> (rules task 405a, under uac-r2
    /// review); <c>InteractiveRulesService.CommitAsync</c> never.
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedFactoryCallers = new HashSet<MemberSig> { RaiseRenewalRaise };

    /// <summary>The methods allowed to call <c>IpRenewalPeriodWriter.ReadRowStateAsync</c>: exactly the guard's pass, <see cref="GuardPass"/>.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedRowStateCallers = new HashSet<MemberSig> { GuardPass };

    /// <summary>The methods allowed to call <c>IpRenewalPeriodWriter.WouldCreateAsync</c>: none. Rules task 405s adds itself under uac-r2 review.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedWouldCreateCallers = new HashSet<MemberSig>();

    // =====================================================================================
    // uac-r2 pass 1 F3: the payload's one construction site, and the writer's internal path
    // =====================================================================================

    /// <summary>The payload's constructor: <c>newobj IpRenewalPeriod::.ctor</c> is allowed ONLY inside <see cref="FromIntent"/>, so a second
    /// construction site inside the class (a static helper, a nested type, a lambda) cannot build a payload from anything but the intent.</summary>
    internal static readonly MemberSig PeriodConstructor = Sig(Period, ".ctor");

    /// <summary>
    /// The writer's internal write path, by member NAME (every overload counts), and the members allowed to reach each, by full signature. Only
    /// <c>WriteAsync</c> reaches <c>WritePeriodAsync</c> (shape check, lease) and <c>HandOffStandingAsync</c> (task 064a); only
    /// <c>WritePeriodAsync</c> reaches <c>WriteUnderLeaseAsync</c>; only that reaches the create and the update helpers. A new
    /// member of the writer, private or not, that calls any of them fails here.
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<MemberSig>> InternalPath(string writer, string period, string ct, string result = Result)
    {
        var writeAsync = Sig(writer, "WriteAsync", period, RowState, ct);
        var writePeriod = Sig(writer, "WritePeriodAsync", period, RowState, ct); // task 064a: WriteAsync = the period, then the standing hand-off
        var underLease = Sig(writer, "WriteUnderLeaseAsync", period, "System.Guid", RowState, "System.String", ct);
        var create = Sig(writer, "CreateAsync", period, "System.Guid", "System.Nullable`1<System.Guid>", "System.String", ct);
        var updateTarget = Sig(writer, "UpdateTarget", period, "System.Guid", "System.String", "System.String", "System.Boolean"); // task 064a: conditional on the version read; the office zone, alone or with the rest
        return new Dictionary<string, IReadOnlySet<MemberSig>>(StringComparer.Ordinal)
        {
            ["WritePeriodAsync"] = new HashSet<MemberSig> { writeAsync },
            ["HandOffStandingAsync"] = new HashSet<MemberSig> { writeAsync },
            ["WriteUnderLeaseAsync"] = new HashSet<MemberSig> { writePeriod },
            ["CreateAsync"] = new HashSet<MemberSig> { underLease },
            ["UpdateTarget"] = new HashSet<MemberSig> { underLease },
            ["RightUpdate"] = new HashSet<MemberSig> { underLease, create },
            ["SetEngineColumns"] = new HashSet<MemberSig> { create, updateTarget },
            // The application's Dataverse writes: only the two members that write under the lease.
            [WriteTransaction] = new HashSet<MemberSig> { underLease, create },
        };
    }

    /// <summary>The key of <see cref="InternalPath"/> for the Dataverse transaction (any <c>IGenericEntityService</c> write the writer makes).</summary>
    internal const string WriteTransaction = "IGenericEntityService writes";

    internal const string Result = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalWriteResult";

    /// <summary>Task 064a (uac-r2 ruling on the 064a stop point, condition 2): W3's post-commit standing hand-off, the ONE caller of W5's
    /// standing entry and of <c>IpRenewalDecisionInput.ForStanding</c> (<see cref="IpRenewalDecisionWriterCallerGuardTests"/>).</summary>
    internal static readonly MemberSig HandOffStanding = Sig(Writer, "HandOffStandingAsync", Period, Result, "System.Boolean", Ct);

    /// <summary>The <c>IGenericEntityService</c> members the writer may call outside the pinned path: the reads only.</summary>
    private static readonly HashSet<string> EntityReads = new(StringComparer.Ordinal) { "RetrieveMultipleAsync", "GetCurrentIdentityIdAsync" };

    private const string EntityService = "Spaarke.Dataverse.IGenericEntityService";

    /// <summary>
    /// The references inside <paramref name="writer"/> (its own members, nested and generated types included) to its internal path or to an
    /// <c>IGenericEntityService</c> write, from a member that is not allowed to make them. Also a pinned name that is no longer referenced at
    /// all (renamed: update the pin).
    /// </summary>
    internal static List<string> InternalPathProblems(IReadOnlyList<Reference> references, string writer, IReadOnlyDictionary<string, IReadOnlySet<MemberSig>> path)
    {
        var problems = new List<string>();
        var inWriter = references.Where(r => r.Outer == writer).ToList();
        foreach (var r in inWriter)
        {
            string? key = r.TargetType == writer && path.ContainsKey(r.TargetName) ? r.TargetName
                : r.TargetType == EntityService && !EntityReads.Contains(r.TargetName) ? WriteTransaction
                : null;
            if (key is null)
                continue;
            if (!path[key].Any(a => a.ToString() == r.Source))
                problems.Add($"{r.Source} references {r.Target} ({r.Opcode}); only {string.Join(", ", path[key])} may (the W3 write path goes through WriteAsync's shape check and lease)");
        }

        foreach (var (name, allowed) in path)
        {
            foreach (var caller in allowed)
            {
                var reaches = name == WriteTransaction
                    ? inWriter.Any(r => r.TargetType == EntityService && !EntityReads.Contains(r.TargetName) && r.Source == caller.ToString())
                    : inWriter.Any(r => r.TargetType == writer && r.TargetName == name && r.Source == caller.ToString());
                if (!reaches)
                    problems.Add($"{writer}::{name}: its allowed caller {caller} never references it (renamed? update InternalPath)");
            }
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The files that may name the renewal table, by what they do with it. A renewal history is read through <c>IpRenewalHistorySource</c> and
    /// judged by <c>IpRenewalHistory</c>, never by a new query: a file added here states why it reads no history.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RenewalTableFiles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Rules.Data/IpRenewalHistorySource.cs"] = "THE read of the history",
        ["Spaarke.Rules.Data/IpFactReadList.cs"] = "the names of the tables and columns a run must be able to read; it reads no row",
        ["Services/Ip/Renewals/IpRenewalReadRights.cs"] = "a person's rights on the rows; it reads only which rows a right has",
        ["Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = "W3: the state of one row, and whether an id is taken",
        ["Services/Ip/Renewals/IpRenewalDecisionWriter.cs"] = "W5: its one row, by the judge's per-row check",
        ["Services/Ip/Renewals/IpRenewalRules.cs"] = "column classification",
        ["Services/Ip/Renewals/IpRenewalCloseAvailability.cs"] = "whether W5's columns are secured and readable; it reads no row (IpRenewalW5ColumnGuardTests)",
        ["Services/RecordCreation/RecordTableRules.Ip.cs"] = "table registry",
        ["Services/RecordCreation/RecordCreationService.Repair.cs"] = "table registry",
        ["Services/Dataverse/RecordCreatorPerson.cs"] = "table registry",
        ["Services/Dataverse/RecordFamilyEdges.cs"] = "record relations",
        ["Services/Dataverse/RecordFamilyReader.cs"] = "record relations",
        ["Services/Dataverse/RecordOwnershipResolver.cs"] = "record relations: a table whose rows the IP owner team owns",
        ["Spaarke.Dataverse/Invariants/OwnershipParents.cs"] = "record relations: the invoice a period names is a citation",
        ["Services/Access/SecureChildLineage.cs"] = "record access",
        ["Services/Signals/Actions/DecisionActionCatalog.cs"] = "a lookup parameter's table",
        ["Spaarke.Dataverse/CoreAncestorTaxonomy.cs"] = "table registry: a stamped table and the right its stamp comes from",
        ["Spaarke.Dataverse/Ip/IpLanding.cs"] = "table registry",
        ["Spaarke.Dataverse/Ip/IpRenewalRowIdCheck.cs"] = "the computed row id",
        ["Spaarke.Dataverse/Ip/IpInvariants.cs"] = "the registry of that check",
    };

    /// <summary>The table as a string, or in single quotes inside one (FetchXML), or as a constant.</summary>
    private static readonly Regex NamesRenewalTable = new(
        "[\"']sprk_iprenewals?[\"']|\\bIpRenewal(?:PeriodWriter|Rules|RowIdCheck)\\.Table\\b", RegexOptions.CultureInvariant);

    private static readonly Regex MakesAnAnswer = new(@"new\s+IpRenewalJudgedHistory\s*<[^>]*>\s*\.\s*(?:Readable|Unreadable)\b", RegexOptions.CultureInvariant);

    /// <summary>The problems in <paramref name="code"/> (path → comment-free code): the renewal table named in a file that is not listed, or an
    /// answer about a history made outside the judge.</summary>
    internal static List<string> HistoryProblems(IReadOnlyDictionary<string, string> code) =>
        code.Select(c => (Path: c.Key.Replace('\\', '/'), c.Value)).SelectMany(c => new[]
        {
            NamesRenewalTable.IsMatch(c.Value) && !RenewalTableFiles.Keys.Any(f => c.Path.EndsWith("/" + f, StringComparison.Ordinal)) ? $"{c.Path} names the renewal table" : null,
            MakesAnAnswer.IsMatch(c.Value) && !c.Path.EndsWith("/Spaarke.Rules.Data/IpRenewalHistory.cs", StringComparison.Ordinal) ? $"{c.Path} makes a judged history" : null,
        }).OfType<string>().ToList();

    [Fact(DisplayName = "IP renewal history: only the listed files name the renewal table, and only the judge makes an answer about a history")]
    public void TheRenewalHistory_IsReadAndJudgedInOnePlace()
    {
        var code = SourceScan.ServerSourceFiles().Where(f => !f.Replace('\\', '/').Contains("/src/server/services/", StringComparison.Ordinal))
            .ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = HistoryProblems(code);
        Assert.True(problems.Count == 0, "Read the renewal history through IpRenewalHistorySource and judge it with IpRenewalHistory.Judge:\n  " + string.Join("\n  ", problems));
        foreach (var file in RenewalTableFiles.Keys)
        {
            Assert.True(code.Any(c => c.Key.Replace('\\', '/').EndsWith("/" + file, StringComparison.Ordinal) && NamesRenewalTable.IsMatch(c.Value)),
                $"{file} no longer names the renewal table (update RenewalTableFiles)");
        }
    }

    [Fact(DisplayName = "IP renewal history guard controls: a new file naming the table (each form) or making an answer fires; the listed files, the judge, a comment and another table do not")]
    public void TheRenewalHistory_GuardControls()
    {
        static List<string> At(string path, string code) =>
            HistoryProblems(new Dictionary<string, string>(StringComparer.Ordinal) { [path] = SourceScan.CodeText([code]) });
        static List<string> Of(string path, string code) => At("src/server/api/Sprk.Bff.Api/Services/" + path, code);

        foreach (var named in new[]
                 {
                     "var q = new QueryExpression(\"sprk_iprenewal\");", "var rows = await http.GetAsync(\"sprk_iprenewals\");",
                     "var q = new QueryExpression(IpRenewalPeriodWriter.Table);", "var q = new QueryExpression(IpRenewalRules.Table);",
                     "var f = new FetchExpression(\"<fetch><entity name='sprk_iprenewal'><all-attributes/></entity></fetch>\");",
                 })
            Assert.Single(Of("Ip/NewReader.cs", named));
        Assert.Single(Of("Ip/IpFactSource.cs", "var h = new IpRenewalJudgedHistory<IpFactRenewal>.Readable([], []);"));
        Assert.Single(Of("Ip/Renewals/IpRenewalPeriodWriter.cs", "var h = new IpRenewalJudgedHistory<IpRenewalRow>.Unreadable(rows, []);"));

        // In the library too: a second file that names the table or makes an answer; and the two files at their place in the BFF, where they no longer are.
        Assert.Single(At(RulesDataLibrary.Folder + "NewReader.cs", "var q = new QueryExpression(IpRenewalRowIdCheck.Table);"));
        Assert.Single(At(RulesDataLibrary.Folder + "NewReader.cs", "var h = new IpRenewalJudgedHistory<T>.Readable([], [], null);"));
        Assert.Single(Of("Ip/Renewals/IpRenewalHistorySource.cs", "var q = new QueryExpression(IpRenewalRowIdCheck.Table);"));
        Assert.Single(Of("Ip/Renewals/IpRenewalHistory.cs", "return new IpRenewalJudgedHistory<T>.Readable(counted, ids);"));

        Assert.Empty(At(RulesDataLibrary.Folder + "IpRenewalHistorySource.cs", "var q = new QueryExpression(IpRenewalPeriodWriter.Table);"));
        Assert.Empty(At(RulesDataLibrary.Folder + "IpRenewalHistory.cs", "return new IpRenewalJudgedHistory<T>.Readable(counted, ids);"));
        Assert.Empty(Of("Ip/NewReader.cs", "// new QueryExpression(\"sprk_iprenewal\")"));
        Assert.Empty(Of("Ip/NewReader.cs", "var f = \"<entity name='sprk_iprenewalfee'>\";"));
        Assert.Empty(Of("Ip/NewReader.cs", "var q = new QueryExpression(\"sprk_iprenewalfee\"); if (h is IpRenewalJudgedHistory<IpFactRenewal>.Readable r) { }"));
    }

    [Fact(DisplayName = "IP renewal W3 (uac-r2 pass 1 F3): the payload is constructed only inside FromIntent")]
    public void ThePayloadIsConstructedOnlyInsideTheFactory()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            References(module), PeriodConstructor, new HashSet<MemberSig> { FromIntent }, callers: module);

        Assert.True(problems.Count == 0, "uac-r2 pass 1 F3 (ruling 2b): IpRenewalPeriod is built only by FromIntent, from the engine's intent:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP renewal W3 row state: constructed only inside its own read, which reads the row and is called only by ReadRowStateAsync")]
    public void TheRowStateIsConstructedOnlyInsideItsOwnRead()
    {
        using var module = Bff();
        var references = References(module);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            references, RowStateConstructor, new HashSet<MemberSig> { RowStateRead }, callers: module);
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            references, RowStateRead, new HashSet<MemberSig> { ReadRowState }, callers: module));
        problems.AddRange(DeclarationProblems(module, RowStateConstructor, "pinned target"));

        Assert.True(problems.Count == 0, "A row state comes only from a read of the stored row, through W3:\n  " + string.Join("\n  ", problems));
        Assert.Equal(["RetrieveMultipleAsync"], references.Where(r => r.Outer == RowState && r.TargetType == EntityService).Select(r => r.TargetName));

        var state = typeof(IpRenewalExpectedRow);
        var constructor = Assert.Single(state.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.True(constructor.IsPrivate, "IpRenewalExpectedRow's one constructor must be private");
        Assert.True(state.IsSealed);
        Assert.Null(state.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        // The row id is all a caller sees; the version is only compared.
        Assert.Equal(["RowId"], state.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(p => p.Name));
        Assert.All(state.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), f => Assert.True(f.IsPrivate && f.IsInitOnly, f.Name));
    }

    [Fact(DisplayName = "IP renewal W3 guard control (must fire): a second construction site of a row state, and a second caller of its read")]
    public void FiresOnASecondConstructionSiteOfTheRowState()
    {
        using var module = Controls();
        var references = References(module);
        var read = Sig(RowStateLookalike, nameof(IpRenewalRowStateLookalike.ReadAsync), "System.String");

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            references, Sig(RowStateLookalike, ".ctor", "System.String"), new HashSet<MemberSig> { read });

        Assert.Contains(problems, p => p.StartsWith($"{RowStateLookalike}::{nameof(IpRenewalRowStateLookalike.SecondSite)}(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{RowStateLookalike}::{nameof(IpRenewalRowStateLookalike.SecondSiteLambda)}(", StringComparison.Ordinal));
        Assert.Equal(2, problems.Count); // Must not fire: the read itself.

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RowStateRead, new HashSet<MemberSig> { ReadRowState }),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignFactoryRead)}(", StringComparison.Ordinal));
    }

    private const string RowStateLookalike = "Spaarke.ArchTests.IpRenewalRowStateLookalike";

    [Fact(DisplayName = "IP renewal W3 (uac-r2 pass 1 F3): only WriteAsync reaches the writer's internal write path")]
    public void OnlyWriteAsyncReachesTheInternalWritePath()
    {
        using var module = Bff();

        var problems = InternalPathProblems(References(module), Writer, InternalPath(Writer, Period, Ct));

        Assert.True(problems.Count == 0, "uac-r2 pass 1 F3: the W3 writer's internal path is reached only through WriteAsync (shape check, lease):\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP renewal W3 guard control (must fire): a second construction site of the payload")]
    public void FiresOnASecondConstructionSite()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == PeriodLookalike).ToList();
        var ctor = Sig(PeriodLookalike, ".ctor");
        var allowed = new HashSet<MemberSig> { Sig(PeriodLookalike, nameof(IpRenewalPeriodLookalike.FromIntent), "System.Int32") };

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ctor, allowed);

        Assert.Contains(problems, p => p.StartsWith($"{PeriodLookalike}::{nameof(IpRenewalPeriodLookalike.SecondSite)}(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{PeriodLookalike}::{nameof(IpRenewalPeriodLookalike.SecondSiteLambda)}(", StringComparison.Ordinal));
        // Must not fire: the factory itself.
        Assert.DoesNotContain(problems, p => p.StartsWith($"{PeriodLookalike}::{nameof(IpRenewalPeriodLookalike.FromIntent)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W3 guard control (must fire): a new writer member that calls the internal path or writes Dataverse; the real shape passes")]
    public void FiresOnANewMemberCallingTheInternalPath()
    {
        using var module = Controls();
        var references = References(module).ToList();
        var path = InternalPath(WriterLookalike, PeriodLookalike, Ct);

        var problems = InternalPathProblems(references, WriterLookalike, path);

        Assert.Contains(problems, p => p.StartsWith($"{WriterLookalike}::{nameof(IpRenewalWriterLookalike.Bypass)}(", StringComparison.Ordinal)
                                       && p.Contains("::WriteUnderLeaseAsync(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{WriterLookalike}::RecalculateAsync(", StringComparison.Ordinal)
                                       && p.Contains("::CreateAsync(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{WriterLookalike}::{nameof(IpRenewalWriterLookalike.DirectWrite)}(", StringComparison.Ordinal)
                                       && p.Contains("ExecuteTransactionAsync", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{WriterLookalike}::{nameof(IpRenewalWriterLookalike.BypassLambda)}(", StringComparison.Ordinal));
        Assert.Equal(4, problems.Count);
    }

    private const string PeriodLookalike = "Spaarke.ArchTests.IpRenewalPeriodLookalike";
    private const string WriterLookalike = "Spaarke.ArchTests.IpRenewalWriterLookalike";

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpRenewalGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpRenewalGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP renewal W3: no BFF method but RaiseRenewalHandler.RaiseAsync calls IpRenewalPeriodWriter.WriteAsync, and it does")]
    public void TheWriterIsCalledOnlyByTheAllowList()
    {
        using var module = Bff();

        // callers: module also fails when the listed handler is not declared once or never calls the writer (renamed? update the pin).
        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WriteAsync, AllowedWriterCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WriteAsync, "pinned target"));

        Assert.True(problems.Count == 0, "uac-r2 condition 1/a: the W3 writer is app-only and takes no principal; a caller is added only under uac-r2 "
                                         + "review (rules task 405a's RaiseRenewalHandler.RaiseAsync; never InteractiveRulesService.CommitAsync):\n  "
                                         + string.Join("\n  ", problems));
        Assert.Equal([RaiseRenewalRaise.ToString()], AllowedWriterCallers.Select(c => c.ToString()));
    }

    [Fact(DisplayName = "IP renewal W3 row state: no BFF method but the renewal guard's pass calls ReadRowStateAsync, and it does")]
    public void TheRowStateIsReadOnlyByTheAllowList()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), ReadRowState, AllowedRowStateCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, ReadRowState, "pinned target"));

        Assert.True(problems.Count == 0, "The state is read by the renewal guard, before the inputs it compares; a caller is added only under uac-r2 review:\n  "
                                         + string.Join("\n  ", problems));
        Assert.Equal([GuardPass.ToString()], AllowedRowStateCallers.Select(c => c.ToString()));
    }

    [Fact(DisplayName = "IP renewal W3 would-create: no BFF method calls WouldCreateAsync")]
    public void TheWouldCreateReadHasNoCaller()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WouldCreate, AllowedWouldCreateCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WouldCreate, "pinned target"));

        Assert.True(problems.Count == 0, "A caller of the would-create read is added only under uac-r2 review (rules task 405s):\n  " + string.Join("\n  ", problems));
        Assert.Empty(AllowedWouldCreateCallers);
    }

    [Fact(DisplayName = "IP renewal W3: no BFF method but RaiseRenewalHandler.RaiseAsync calls IpRenewalPeriod.FromIntent, and it does")]
    public void TheFactoryIsCalledOnlyByTheAllowList()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), FromIntent, AllowedFactoryCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, FromIntent, "pinned target"));

        Assert.True(problems.Count == 0, "uac-r2 condition 1 (ruling 2b): the W3 payload is built only from the engine's intent, by the engine's "
                                         + "RaiseRenewal handler; a caller is added only under uac-r2 review:\n  " + string.Join("\n  ", problems));
        Assert.Equal([RaiseRenewalRaise.ToString()], AllowedFactoryCallers.Select(c => c.ToString()));
    }

    [Fact(DisplayName = "IP renewal W3 (rules task 405a): the allow-lists name one full signature, never a namespace, a wildcard or the interactive commit")]
    public void TheAllowListsNameOneFullSignature()
    {
        foreach (var list in new[] { AllowedWriterCallers, AllowedFactoryCallers, AllowedRowStateCallers })
        {
            var only = Assert.Single(list);
            Assert.Equal(list == AllowedRowStateCallers ? (GuardSession, "PassAsync") : (RaiseRenewalHandler, "RaiseAsync"), (only.Type, only.Name));
            Assert.DoesNotContain("*", only.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("InteractiveRulesService", only.ToString(), StringComparison.Ordinal);
        }

        // The listed type is the real handler: a rename that left the pin behind fails here as well as in the IL scan.
        Assert.NotNull(typeof(Program).Assembly.GetType(RaiseRenewalHandler));
    }

    [Theory(DisplayName = "IP renewal W3 guard control (must fire, rules task 405a): a RaiseAsync of the same shape on another type, against the real lists")]
    [InlineData(nameof(RaiseRenewalHandlerLookalike.RaiseAsync))]
    [InlineData(nameof(RaiseRenewalHandlerLookalike.CompensateAsync))]
    public void FiresOnALookalikeHandlerAgainstTheRealLists(string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == HandlerLookalike).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, AllowedWriterCallers),
            p => p.StartsWith($"{HandlerLookalike}::{fixture}(", StringComparison.Ordinal));
        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, AllowedFactoryCallers),
            p => p.StartsWith($"{HandlerLookalike}::{fixture}(", StringComparison.Ordinal));
        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ReadRowState, AllowedRowStateCallers),
            p => p.StartsWith($"{HandlerLookalike}::{fixture}(", StringComparison.Ordinal));
    }

    private const string HandlerLookalike = "Spaarke.ArchTests.RaiseRenewalHandlerLookalike";

    [Fact(DisplayName = "IP renewal W3: the payload has one private constructor and one factory; the writer is sealed, has no interface and no subclass")]
    public void ThePayloadAndTheWriterCannotBeReachedAnotherWay()
    {
        var period = typeof(IpRenewalPeriod);
        var constructors = period.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.Single(constructors);
        Assert.True(constructors[0].IsPrivate, "IpRenewalPeriod's one constructor must be private");
        Assert.Empty(constructors[0].GetParameters());
        Assert.True(period.IsSealed);
        Assert.Null(period.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        var factories = period.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.ReturnType == period).Select(m => m.Name).ToList();
        Assert.Equal(["FromIntent"], factories);

        var writer = typeof(IpRenewalPeriodWriter);
        Assert.True(writer.IsSealed);
        Assert.Empty(writer.GetInterfaces());
        Assert.DoesNotContain(typeof(Program).Assembly.GetTypes(), t => t != writer && writer.IsAssignableFrom(t));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Theory(DisplayName = "IP renewal W3 guard control (must fire): a writer call outside the allow-list, as a call, an await, a method group, a lambda")]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWrite))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignAwaitedWrite))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWriteMethodGroup))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWriteLambda))]
    public void FiresOnAWriterCallOutsideTheAllowList(string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, AllowedWriterCallers),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "IP renewal W3 guard control (must fire): a factory call outside the allow-list, as a call and a lambda")]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignBuild))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignBuildLambda))]
    public void FiresOnAFactoryCallOutsideTheAllowList(string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, AllowedFactoryCallers),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "IP renewal W3 guard control (must fire): a state read or a would-create read outside the allow-list, as a call and a lambda")]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignRowState), true)]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignRowStateLambda), true)]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWouldCreate), false)]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWouldCreateLambda), false)]
    public void FiresOnAReadOutsideTheAllowList(string fixture, bool rowState)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
                references, rowState ? ReadRowState : WouldCreate, rowState ? AllowedRowStateCallers : AllowedWouldCreateCallers),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W3 guard control (must not fire): an allowed caller passes; a method that only names the targets does not fire")]
    public void AnAllowedCallerPasses_AndANameOnlyDoesNotFire()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowedWriter = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignWrite), Writer, Period, RowState) };
        var allowedFactory = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignBuild), "Spaarke.Rules.Plans.RaiseRenewalIntent"),
        };

        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, allowedWriter, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignWrite)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, allowedFactory, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignBuild)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, AllowedWriterCallers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, AllowedFactoryCallers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));

        var allowedState = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignRowState), Writer) };
        var allowedWouldCreate = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignWouldCreate), Writer, Period) };
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ReadRowState, allowedState, callers: module),
            p => p.Contains($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignRowState)}(", StringComparison.Ordinal)
                 && !p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignRowStateLambda)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WouldCreate, allowedWouldCreate, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignWouldCreate)}(", StringComparison.Ordinal));
        foreach (var (target, allowed) in new[] { (ReadRowState, AllowedRowStateCallers), (WouldCreate, AllowedWouldCreateCallers) })
        {
            Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed),
                p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
        }
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpRenewalPeriodWriterCallerGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpRenewalGuardControlFixtures
{
    internal static Task<IpRenewalWriteResult> ForeignWrite(IpRenewalPeriodWriter writer, IpRenewalPeriod period, IpRenewalExpectedRow state) =>
        writer.WriteAsync(period, state, CancellationToken.None);

    internal static async Task<bool> ForeignAwaitedWrite(IpRenewalPeriodWriter writer, IpRenewalPeriod period, IpRenewalExpectedRow state, CancellationToken ct)
    {
        var result = await writer.WriteAsync(period, state, ct).ConfigureAwait(false);
        return result.Outcome == IpRenewalWriteOutcome.Written;
    }

    internal static Func<IpRenewalPeriod, IpRenewalExpectedRow, CancellationToken, Task<IpRenewalWriteResult>> ForeignWriteMethodGroup(IpRenewalPeriodWriter writer) =>
        writer.WriteAsync;

    internal static Func<Task<IpRenewalWriteResult>> ForeignWriteLambda(IpRenewalPeriodWriter writer, IpRenewalPeriod period, IpRenewalExpectedRow state) =>
        () => writer.WriteAsync(period, state, CancellationToken.None);

    internal static Task<IpRenewalExpectedRow> ForeignRowState(IpRenewalPeriodWriter writer) =>
        writer.ReadRowStateAsync(Guid.Empty, null, 1, CancellationToken.None);

    internal static Func<Task<IpRenewalExpectedRow>> ForeignRowStateLambda(IpRenewalPeriodWriter writer) =>
        () => writer.ReadRowStateAsync(Guid.Empty, null, 1, CancellationToken.None);

    internal static Task<IpRenewalExpectedRow> ForeignFactoryRead(Spaarke.Dataverse.IGenericEntityService entities) =>
        IpRenewalExpectedRow.ReadAsync(entities, Guid.Empty, null, 1, CancellationToken.None);

    internal static Task<IpRenewalWouldCreate> ForeignWouldCreate(IpRenewalPeriodWriter writer, IpRenewalPeriod period) =>
        writer.WouldCreateAsync(period, CancellationToken.None);

    internal static Func<Task<IpRenewalWouldCreate>> ForeignWouldCreateLambda(IpRenewalPeriodWriter writer, IpRenewalPeriod period) =>
        () => writer.WouldCreateAsync(period, CancellationToken.None);

    internal static IpRenewalPeriod ForeignBuild(Spaarke.Rules.Plans.RaiseRenewalIntent intent) =>
        IpRenewalPeriod.FromIntent(intent, Guid.NewGuid(), "release", Guid.NewGuid(), null);

    internal static Func<IpRenewalPeriod> ForeignBuildLambda(Spaarke.Rules.Plans.RaiseRenewalIntent intent, Guid right) =>
        () => IpRenewalPeriod.FromIntent(intent, right, "release", right, null);

    internal static string NameOnly() => nameof(IpRenewalPeriodWriter.WriteAsync) + nameof(IpRenewalPeriod.FromIntent)
        + nameof(IpRenewalPeriodWriter.ReadRowStateAsync) + nameof(IpRenewalPeriodWriter.WouldCreateAsync);
}

/// <summary>CONTROL for the 405a allow-lists (must fire): the handler's name and <c>ApplyAsync</c> shape on ANOTHER type, so the pin is proven to be
/// the full type and signature, never a method name; and a second member of that type. Never called.</summary>
internal sealed class RaiseRenewalHandlerLookalike(IpRenewalPeriodWriter writer)
{
    internal async Task<bool> RaiseAsync(Spaarke.Rules.Plans.RaiseRenewalIntent intent, Guid right, CancellationToken ct) =>
        (await writer.WriteAsync(IpRenewalPeriod.FromIntent(intent, right, "release", right, null),
            await writer.ReadRowStateAsync(right, null, 1, ct).ConfigureAwait(false), ct).ConfigureAwait(false)).Outcome == IpRenewalWriteOutcome.Written;

    internal async Task<IpRenewalWriteResult> CompensateAsync(Spaarke.Rules.Plans.RaiseRenewalIntent intent, Guid right, CancellationToken ct) =>
        await writer.WriteAsync(IpRenewalPeriod.FromIntent(intent, right, "release", right, null),
            await writer.ReadRowStateAsync(right, null, 1, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
}

/// <summary>CONTROL for the row state's construction pin: the real state's shape (one private constructor, one read) plus two extra construction
/// sites the scan must report. Never called.</summary>
internal sealed class IpRenewalRowStateLookalike
{
    private readonly string _version;

    private IpRenewalRowStateLookalike(string version) => _version = version;

    internal static async Task<IpRenewalRowStateLookalike> ReadAsync(string version)
    {
        await Task.Yield();
        return new IpRenewalRowStateLookalike(version);
    }

    internal static object SecondSite() => new IpRenewalRowStateLookalike("1");

    internal static Func<object> SecondSiteLambda() => () => new IpRenewalRowStateLookalike("2");

    public override string ToString() => _version;
}

/// <summary>CONTROL for the payload's construction pin: the real payload's constructor is private, so the control is a lookalike with the same
/// shape (one private constructor, one factory) plus two extra construction sites the scan must report. Never called.</summary>
internal sealed class IpRenewalPeriodLookalike
{
    private IpRenewalPeriodLookalike()
    {
    }

    public int Number { get; private init; }

    internal static IpRenewalPeriodLookalike FromIntent(int number) => new() { Number = number };

    internal static object SecondSite() => new IpRenewalPeriodLookalike { Number = -1 };

    internal static Func<object> SecondSiteLambda() => () => new IpRenewalPeriodLookalike();
}

/// <summary>CONTROL for the writer's internal-path pin: a lookalike of <c>IpRenewalPeriodWriter</c>'s shape. The real path (WriteAsync, then
/// WriteUnderLeaseAsync, then CreateAsync and the update helpers) must not fire; <see cref="Bypass"/>, <c>RecalculateAsync</c> (a private member),
/// <see cref="DirectWrite"/> and <see cref="BypassLambda"/> must. Never called.</summary>
internal sealed class IpRenewalWriterLookalike(Spaarke.Dataverse.IGenericEntityService entities)
{
    internal async Task<int> WriteAsync(IpRenewalPeriodLookalike period, IpRenewalExpectedRow expected, CancellationToken ct)
    {
        var written = await WritePeriodAsync(period, expected, ct).ConfigureAwait(false);
        return await HandOffStandingAsync(period, null!, false, ct).ConfigureAwait(false) + written;
    }

    private async Task<int> WritePeriodAsync(IpRenewalPeriodLookalike period, IpRenewalExpectedRow expected, CancellationToken ct) =>
        await WriteUnderLeaseAsync(period, Guid.Empty, expected, "t", ct).ConfigureAwait(false);

    private static Task<int> HandOffStandingAsync(IpRenewalPeriodLookalike period, Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalWriteResult result, bool owesUpdate, CancellationToken ct) =>
        Task.FromResult(period.Number + (result is null ? 0 : 1) + (ct.IsCancellationRequested ? 1 : 0));

    // A new member reaching the internal path: no shape check, no lease.
    internal Task<int> Bypass(IpRenewalPeriodLookalike period) => WriteUnderLeaseAsync(period, Guid.Empty, null!, "t", CancellationToken.None);

    internal Func<Task<int>> BypassLambda(IpRenewalPeriodLookalike period) => () => WriteUnderLeaseAsync(period, Guid.NewGuid(), null!, "t", CancellationToken.None);

    internal Task DirectWrite(CancellationToken ct) => entities.ExecuteTransactionAsync([], ct);

    internal Task<IReadOnlyList<int>> Recalculate(IpRenewalPeriodLookalike period, CancellationToken ct) => RecalculateAsync(period, ct);

    private async Task<int> WriteUnderLeaseAsync(IpRenewalPeriodLookalike period, Guid id, IpRenewalExpectedRow expected, string leaseToken, CancellationToken ct)
    {
        _ = expected.RowId;
        _ = await entities.RetrieveMultipleAsync(new Microsoft.Xrm.Sdk.Query.QueryExpression("x"), ct).ConfigureAwait(false);
        await entities.ExecuteTransactionAsync([new Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target = UpdateTarget(period, id, "1", null, false) }, .. RightUpdate(period)], ct)
            .ConfigureAwait(false);
        return await CreateAsync(period, id, null, leaseToken, ct).ConfigureAwait(false) ? 1 : 0;
    }

    private async Task<IReadOnlyList<int>> RecalculateAsync(IpRenewalPeriodLookalike period, CancellationToken ct) =>
        [await CreateAsync(period, Guid.NewGuid(), null, "t", ct).ConfigureAwait(false) ? 1 : 0];

    private async Task<bool> CreateAsync(IpRenewalPeriodLookalike period, Guid id, Guid? family, string leaseToken, CancellationToken ct)
    {
        _ = leaseToken;
        var row = new Microsoft.Xrm.Sdk.Entity("x", id);
        SetEngineColumns(row, period);
        await entities.ExecuteTransactionAsync([new Microsoft.Xrm.Sdk.Messages.CreateRequest { Target = row }, .. RightUpdate(period)], ct).ConfigureAwait(false);
        return family is null;
    }

    private static Microsoft.Xrm.Sdk.Entity UpdateTarget(IpRenewalPeriodLookalike period, Guid id, string version, string? zone, bool zoneOnly)
    {
        var row = new Microsoft.Xrm.Sdk.Entity("x", id) { RowVersion = version };
        SetEngineColumns(row, period);
        return row;
    }

    private static void SetEngineColumns(Microsoft.Xrm.Sdk.Entity row, IpRenewalPeriodLookalike period) => row["n"] = period.Number;

    private static IEnumerable<Microsoft.Xrm.Sdk.OrganizationRequest> RightUpdate(IpRenewalPeriodLookalike period)
    {
        if (period.Number < 0)
            yield break;
        yield return new Microsoft.Xrm.Sdk.Messages.UpdateRequest();
    }
}
