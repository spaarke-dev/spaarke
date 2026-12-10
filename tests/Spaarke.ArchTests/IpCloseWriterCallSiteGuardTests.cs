using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 (uac-r2 conditions, 2026-12-09; review items 1, 2 and 5, 2026-12-10): the ontology writer identity
/// holds a Global Write on <c>sprk_ipright</c>, so it may update an IP right through ONE call chain only, the non-routine close. An IL scan of
/// <c>Sprk.Bff.Api</c> (Mono.Cecil, the <see cref="BillingRuleDefinitionCallerGuardTests"/> pattern) pins:
/// <list type="number">
/// <item><b>The chain.</b> Every reference (a call, a delegate or method group <c>ldftn</c>/<c>ldvirtftn</c>, an expression tree <c>ldtoken</c>, a
/// <c>newobj</c>) to each <see cref="PinnedMembers"/> target comes from its ONE allowed source method, and each target is declared exactly once
/// (an overload fails): the writer client's <c>ExecuteTransactionAsync</c> from <c>DecisionRecordWriter.CommitIpCloseAsync</c>;
/// <c>CommitIpCloseAsync</c> from <c>IpStageChange.CloseNonRoutineAsync</c>; <c>IpCloseDecisionRecord.Of</c> (the record's one factory; its
/// constructor is private) from <c>DecisionRecordWriter.BuildIpCloseDecisionAsync</c>.</item>
/// <item><b>The one Decision Record create.</b> Inside <c>DecisionRecordWriter</c> (every nested and compiler-generated type), exactly one
/// <c>newobj CreateRequest</c>, in <c>CommitIpCloseAsync</c> (review item 1; the source-scan half is in
/// <see cref="DecisionRecordContextImmutabilityTests"/>).</item>
/// <item><b>No other writer update of an IP table.</b> Every reference to the writer client's <c>UpdateAsync</c>,
/// <c>UpdateIfRowVersionMatchesAsync</c> and <c>AssignAsync</c>, in EVERY type (the Decision Record writer included), has a table argument that is
/// a string constant naming a non-IP table (not <c>sprk_ip*</c>). A table passed as a variable, a parameter, a field, a call result, or a reference
/// that is not a direct call (a method group), fails unless its source method is in <see cref="ReviewedVariableTableSites"/> with a reason.</item>
/// <item><b>The writer client grows no new public method</b> (reflection; a general "update any record" or a second transaction entry point fails).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Must-fire controls: <see cref="IpCloseGuardControlFixtures"/>.
/// </summary>
/// <remarks>
/// <para><b>How a reference is attributed.</b> To its source method: a compiler-generated async state machine (<c>&lt;M&gt;d__N</c>), lambda
/// (<c>&lt;M&gt;b__N</c>), closure or local function (<c>&lt;M&gt;g__L|N</c>) counts as the method <c>M</c> it was written in, under the outermost
/// declaring type. So a local function or lambda written INSIDE an allowed method counts as that method (it is that method's source).</para>
/// <para><b>How a table argument is read.</b> Backwards from the call over straight-line IL (stack effects from Cecil's opcode metadata and the
/// callee signatures) to the instruction that pushed the argument. Any branch, merge point or unknown stack effect on the way makes the table
/// "not a constant" (fail closed). C# <c>const</c> strings are inlined as <c>ldstr</c>, so a named constant is a constant here.</para>
/// <para><b>Source-scan supplement (kept, and why).</b> <see cref="NoOtherWriterClientHolderNamesAnIpTable"/> stays a text scan: it covers the
/// writer client's OTHER members (<c>CreateAsync(Entity)</c>, <c>RetrieveAsync</c>), whose table rides inside an <c>Entity</c> or a query built
/// elsewhere, which IL argument tracing cannot follow cleanly. Dataverse refuses those anyway (the writer role has no Create or Read on IP tables;
/// <see cref="IpCloseWriterRoleGuardTests"/>).</para>
/// <para><b>Not covered.</b> Reflection, <c>dynamic</c>, and a generic <c>OrganizationRequest("Create")</c> / <c>("Update")</c> built by name and
/// sent through the one transaction (that transaction is pinned to <c>CommitIpCloseAsync</c>, which refuses any update but the right's close
/// columns and any create but its own record). Code review covers these.</para>
/// <para><b>Maintenance.</b>
/// (a) A NEW CALLER of a pinned member, or a second overload: needs uac-r2's sign-off; change <see cref="PinnedMembers"/> with the reason in a
/// comment, and keep a must-fire fixture for the old shape.
/// (b) A RENAMED pinned member or caller: the guard fails ("declared 0 times" or "allowed caller never references it"); move the names here.
/// (c) A NEW writer-client update or assign whose table is not a literal constant: prefer a <c>const string</c> (it compiles to <c>ldstr</c> and
/// passes). If the table genuinely varies, add the source method to <see cref="ReviewedVariableTableSites"/> with the reason it can never be an IP
/// table, and have uac-r2 review it. An IP table constant never passes.
/// (d) A NEW writer-client method: <see cref="WriterClientGrowsNoNewMethod"/> fails; if it writes, add it to <see cref="WriterUpdateMethods"/>.</para>
/// </remarks>
public class IpCloseWriterCallSiteGuardTests
{
    internal const string WriterClient = "Sprk.Bff.Api.Services.Signals.OntologyWriterDataverseClient";
    internal const string RecordsWriter = "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter";
    internal const string CloseRecord = "Sprk.Bff.Api.Services.Signals.IpCloseDecisionRecord";
    internal const string StageChange = "Sprk.Bff.Api.Services.Ip.IpStageChange";
    private const string CreateRequestType = "Microsoft.Xrm.Sdk.Messages.CreateRequest";

    /// <summary>Each pinned member (declaring type, name) and the ONE source method (outermost type::method) allowed to reference it.</summary>
    internal static readonly IReadOnlyDictionary<(string Type, string Method), string> PinnedMembers = new Dictionary<(string, string), string>
    {
        [(WriterClient, "ExecuteTransactionAsync")] = $"{RecordsWriter}::CommitIpCloseAsync",
        [(RecordsWriter, "CommitIpCloseAsync")] = $"{StageChange}::CloseNonRoutineAsync",
        [(CloseRecord, "Of")] = $"{RecordsWriter}::BuildIpCloseDecisionAsync",
        [(CloseRecord, ".ctor")] = $"{CloseRecord}::Of",
    };

    /// <summary>The writer client's methods that write a row named by their FIRST argument (the table).</summary>
    internal static readonly IReadOnlySet<string> WriterUpdateMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "UpdateAsync", "UpdateIfRowVersionMatchesAsync", "AssignAsync",
    };

    /// <summary>Source methods (outermost type::method) whose writer-client update or assign takes its table from a variable, each with the
    /// reviewed reason it can never be an IP table. Empty today: every site passes a constant.</summary>
    internal static readonly IReadOnlyDictionary<string, string> ReviewedVariableTableSites = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The writer client's declared public methods (besides constructors). A new one fails <see cref="WriterClientGrowsNoNewMethod"/>.</summary>
    internal static readonly IReadOnlyList<string> PinnedWriterClientMethods =
    [
        "AssignAsync", "CreateAsync", "Dispose", "ExecuteTransactionAsync", "GetWriterUserIdAsync", "RetrieveAsync", "RetrieveByAlternateKeyAsync",
        "RetrieveMultipleAsync", "UpdateAsync", "UpdateIfRowVersionMatchesAsync",
    ];

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpCloseGuardControlFixtures).Assembly.Location);

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP close: each pinned member (writer transaction, CommitIpCloseAsync, the record's factory) is declared once and referenced only by its one caller")]
    public void EachPinnedMemberHasOneDeclarationAndOneCaller()
    {
        using var module = Bff();
        var references = References(module);

        var problems = PinProblems(module, references, PinnedMembers);
        Assert.True(problems.Count == 0,
            "The writer identity's IP right update must stay reachable from the non-routine close only (uac-r2, task 023 criterion 4):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close: the Decision Record writer has exactly one CreateRequest, in CommitIpCloseAsync")]
    public void TheWriterBuildsOneCreateRequest_InCommitIpCloseAsync()
    {
        using var module = Bff();

        var creates = References(module).Where(r => r.Outer == RecordsWriter && r.TargetType == CreateRequestType && r.TargetName == ".ctor").ToList();

        Assert.True(creates.Count == 1 && creates[0].Source == $"{RecordsWriter}::CommitIpCloseAsync",
            "DecisionRecordWriter must build exactly one CreateRequest, in CommitIpCloseAsync (uac-r2 review item 1); found: "
            + string.Join("; ", creates.Select(c => $"{c.Source} ({c.Opcode})")));
    }

    [Fact(DisplayName = "IP close: every writer-client update or assign names a non-IP table constant (or a reviewed variable site)")]
    public void EveryWriterUpdateNamesANonIpTableConstant()
    {
        using var module = Bff();
        var updates = References(module).Where(IsWriterUpdate).ToList();
        Assert.True(updates.Count >= 1, "No writer-client update was found; the scan is looking at the wrong assembly or type.");

        var problems = UpdateProblems(updates, ReviewedVariableTableSites);
        Assert.True(problems.Count == 0,
            "A writer-client update or assign could reach an IP table (uac-r2 review items 2 and 5); its table must be a non-IP constant:\n  "
            + string.Join("\n  ", problems));

        // Reviewed entries must still exist (a stale entry would silently bless a future site of the same name).
        var stale = ReviewedVariableTableSites.Keys.Where(k => updates.All(u => u.Source != k)).ToList();
        Assert.True(stale.Count == 0, "Stale ReviewedVariableTableSites entries: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP close: the writer client grows no new public method (no general update-any-record entry point)")]
    public void WriterClientGrowsNoNewMethod()
    {
        var declared = typeof(OntologyWriterDataverseClient)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(PinnedWriterClientMethods.OrderBy(n => n, StringComparer.Ordinal), declared);
    }

    // ── Source-scan supplement (see remarks): the writer client's non-update members ────────────────────────────────────────

    private static readonly Regex IpTableName = new("\"sprk_ip[a-z_]*\"|IpRightTable|IpFamilyTable|IpFamilyInvariant\\.RightTable", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "IP close (source-scan supplement): no other file holding the writer client names an IP table")]
    public void NoOtherWriterClientHolderNamesAnIpTable()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = IpTableNamers(code);
        Assert.True(problems.Count == 0,
            "A file that holds OntologyWriterDataverseClient names an IP table; the writer's IP update is the close transaction only:\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close source-scan supplement controls: an IP table in a writer holder fires; a comment and a non-holder do not")]
    public void SourceScanSupplement_Controls()
    {
        Assert.Single(IpTableNamers(new Dictionary<string, string>
        {
            [@"C:\src\server\Sneaky.cs"] = SourceScan.CodeText(["OntologyWriterDataverseClient _w;", "Task A() => _w.CreateAsync(new Entity(\"sprk_ipright\"), ct);"]),
        }));
        Assert.Empty(IpTableNamers(new Dictionary<string, string>
        {
            [@"C:\src\server\Notes.cs"] = SourceScan.CodeText(["OntologyWriterDataverseClient _w; // \"sprk_ipright\""]),
            [@"C:\src\server\Other.cs"] = SourceScan.CodeText(["IGenericEntityService _e;", "Task A() => _e.UpdateAsync(\"sprk_ipright\", id, f, ct);"]),
        }));
    }

    /// <summary>Files holding the writer client, other than the Decision Record writer, that name an IP table.</summary>
    internal static List<string> IpTableNamers(IReadOnlyDictionary<string, string> code) =>
        code.Where(kv => kv.Value.Contains("OntologyWriterDataverseClient", StringComparison.Ordinal)
                         && !Path.GetFileName(kv.Key).Equals("DecisionRecordWriter.cs", StringComparison.Ordinal)
                         && IpTableName.IsMatch(kv.Value))
            .Select(kv => $"{Path.GetFileName(kv.Key)} names an IP table ({IpTableName.Match(kv.Value).Value})")
            .ToList();

    // =====================================================================================
    // Must-fire controls (IpCloseGuardControlFixtures, in this test assembly)
    // =====================================================================================

    private const string Fixtures = "Spaarke.ArchTests.IpCloseGuardControlFixtures";

    [Theory(DisplayName = "IP close guard control (must fire): a second caller, a method group, an expression tree and a lambda each reference a pinned member from outside its caller")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondTransactionCaller), "ExecuteTransactionAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.TransactionMethodGroup), "ExecuteTransactionAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondCommitCaller), "CommitIpCloseAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitMethodGroup), "CommitIpCloseAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitInALambda), "CommitIpCloseAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitExpressionTree), "CommitIpCloseAsync", "Ldtoken")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ForgedRecord), "Of", "Call")]
    public void PinFiresOnEachForbiddenShape(string fixture, string member, string opcode)
    {
        using var module = Controls();
        var problems = PinProblems(module, References(module).Where(r => r.Outer == Fixtures).ToList(), PinnedMembers, checkDeclarations: false);

        Assert.Contains(problems, p => p.Contains($"{Fixtures}::{fixture}", StringComparison.Ordinal)
                                       && p.Contains($"::{member} ", StringComparison.Ordinal) && p.Contains($"({opcode})", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close guard control (must fire): a second declaration (an overload) of a pinned member, and a missing allowed caller")]
    public void PinFiresOnAnOverloadAndOnAMissingCaller()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var overloaded = new Dictionary<(string, string), string>
        {
            [("Spaarke.ArchTests.IpCloseGuardOverloadFixture", "CommitIpCloseAsync")] = $"{Fixtures}::SecondCommitCaller",
        };

        var problems = PinProblems(module, references, overloaded);

        Assert.Contains(problems, p => p.Contains("CommitIpCloseAsync is declared 2 times", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("never references it", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "IP close guard control (must fire): a writer update of an IP table, a variable table, a method group, and an IP update with no writer exemption")]
    [InlineData(nameof(IpCloseGuardControlFixtures.IpTableUpdate), "an IP table")]
    [InlineData(nameof(IpCloseGuardControlFixtures.IpTableConditionalUpdate), "an IP table")]
    [InlineData(nameof(IpCloseGuardControlFixtures.IpTableAssign), "an IP table")]
    [InlineData(nameof(IpCloseGuardControlFixtures.VariableTableUpdate), "not a constant")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ParameterTableUpdate), "not a constant")]
    [InlineData(nameof(IpCloseGuardControlFixtures.BranchedTableUpdate), "not a constant")]
    [InlineData(nameof(IpCloseGuardControlFixtures.UpdateMethodGroup), "not a direct call")]
    public void UpdateRuleFiresOnEachForbiddenShape(string fixture, string why)
    {
        using var module = Controls();
        var updates = References(module).Where(r => r.Outer == Fixtures && r.Source == $"{Fixtures}::{fixture}" && IsWriterUpdate(r)).ToList();
        Assert.NotEmpty(updates);

        // The rule has no holder exemption: the same updates written inside DecisionRecordWriter would be judged identically, because the
        // rule reads only the reference and its table argument, never the declaring type (asserted on the real assembly's own writer below).
        Assert.Contains(UpdateProblems(updates, ReviewedVariableTableSites), p => p.Contains(why, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close guard control: a reviewed variable site passes, an unreviewed one does not; the writer is not exempt")]
    public void ReviewedListBlessesOnlyItsOwnSite_AndTheWriterIsNotExempt()
    {
        using var module = Controls();
        var updates = References(module).Where(r => r.Outer == Fixtures && IsWriterUpdate(r)).ToList();
        var reviewed = new Dictionary<string, string>(StringComparer.Ordinal) { [$"{Fixtures}::VariableTableUpdate"] = "control" };

        var problems = UpdateProblems(updates, reviewed);
        Assert.DoesNotContain(problems, p => p.Contains("::VariableTableUpdate ", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("::ParameterTableUpdate ", StringComparison.Ordinal));

        // An IP table constant is never blessed by the reviewed list.
        var ipReviewed = new Dictionary<string, string>(StringComparer.Ordinal) { [$"{Fixtures}::IpTableUpdate"] = "control" };
        Assert.Contains(UpdateProblems(updates, ipReviewed), p => p.Contains("::IpTableUpdate ", StringComparison.Ordinal));

        // The real Decision Record writer's own references are scanned (no exemption by holder): each of its writer-client references is
        // attributed under DecisionRecordWriter, and the update rule runs over every type, the writer included.
        using var bff = Bff();
        Assert.Contains(References(bff), r => r.Outer == RecordsWriter && r.TargetType == WriterClient);
    }

    [Fact(DisplayName = "IP close guard control (must not fire): a non-IP constant table, a const field, and the real chain's shapes")]
    public void GuardIgnoresNonIpConstantsAndTheRealChain()
    {
        using var module = Controls();
        var updates = References(module).Where(r => r.Outer == Fixtures && IsWriterUpdate(r)).ToList();
        var problems = UpdateProblems(updates, ReviewedVariableTableSites);

        foreach (var safe in new[] { nameof(IpCloseGuardControlFixtures.NonIpConstantUpdate), nameof(IpCloseGuardControlFixtures.NonIpConstFieldUpdate),
                     nameof(IpCloseGuardControlFixtures.NonIpConstantAssign) })
        {
            Assert.Contains(updates, u => u.Source == $"{Fixtures}::{safe}");
            Assert.DoesNotContain(problems, p => p.Contains($"::{safe} ", StringComparison.Ordinal));
        }

        // The real chain: each allowed caller references its member, nothing else does (the real-assembly test, restated as a control).
        using var bff = Bff();
        var references = References(bff);
        foreach (var ((type, name), caller) in PinnedMembers)
            Assert.Contains(references, r => r.TargetType == type && r.TargetName == name && r.Source == caller);
    }

    // =====================================================================================
    // The scan
    // =====================================================================================

    /// <summary>One IL reference to a method: who (outermost type, source method), what (target type and name), how (opcode), and for a direct
    /// call the instruction that pushed the first argument (null when it cannot be read on straight-line code).</summary>
    internal sealed record Reference(string Outer, string Source, string TargetType, string TargetName, string Opcode, Instruction? FirstArgument);

    private static bool IsWriterUpdate(Reference r) => r.TargetType == WriterClient && WriterUpdateMethods.Contains(r.TargetName);

    internal static List<Reference> References(ModuleDefinition module)
    {
        var found = new List<Reference>();
        foreach (var type in module.GetTypes())
        {
            var outer = type;
            while (outer.DeclaringType is not null) outer = outer.DeclaringType;
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                var source = $"{outer.FullName}::{SourceMethodName(type, method)}";
                var targets = BranchTargets(method.Body);
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is not MethodReference target
                        || instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Ldftn or Code.Ldvirtftn or Code.Ldtoken or Code.Newobj))
                    {
                        continue;
                    }

                    Instruction? first = null;
                    if (instruction.OpCode.Code is Code.Call or Code.Callvirt && target.Parameters.Count > 0)
                    {
                        var depth = target.Parameters.Count - 1; // values above the first argument on the stack at the call
                        first = Producer(instruction, depth, targets);
                    }

                    found.Add(new Reference(outer.FullName, source, target.DeclaringType.FullName, target.Name, instruction.OpCode.Code.ToString(), first));
                }
            }
        }

        return found;
    }

    private static readonly Regex GeneratedName = new(@"^<+([^<>]+)>", RegexOptions.CultureInvariant);

    /// <summary>The method a compiler-generated method or type was written in (lambda, local function, state machine), else the method itself.</summary>
    private static string SourceMethodName(TypeDefinition type, MethodDefinition method)
    {
        var fromMethod = GeneratedName.Match(method.Name);
        if (fromMethod.Success)
            return fromMethod.Groups[1].Value;
        for (var t = type; t is not null; t = t.DeclaringType)
        {
            var fromType = GeneratedName.Match(t.Name);
            if (fromType.Success)
                return fromType.Groups[1].Value;
        }

        return method.Name;
    }

    internal static List<string> PinProblems(
        ModuleDefinition module, IReadOnlyList<Reference> references, IReadOnlyDictionary<(string Type, string Method), string> pinned, bool checkDeclarations = true)
    {
        var problems = new List<string>();
        foreach (var ((type, name), allowed) in pinned)
        {
            if (checkDeclarations)
            {
                var declared = module.GetType(type)?.Methods.Count(m => m.Name == name) ?? 0;
                if (declared != 1)
                    problems.Add($"{type}::{name} is declared {declared} times (expected exactly 1; an overload is a second entry point)");
                if (!references.Any(r => r.TargetType == type && r.TargetName == name && r.Source == allowed))
                    problems.Add($"{type}::{name}: its allowed caller {allowed} never references it (renamed? update PinnedMembers)");
            }

            foreach (var r in references.Where(r => r.TargetType == type && r.TargetName == name && r.Source != allowed))
                problems.Add($"{r.Source} references {type}::{name} ({r.Opcode}); only {allowed} may");
        }

        return problems;
    }

    internal static List<string> UpdateProblems(IEnumerable<Reference> updates, IReadOnlyDictionary<string, string> reviewed)
    {
        var problems = new List<string>();
        foreach (var u in updates)
        {
            var site = $"{u.Source} -> {u.TargetName} ({u.Opcode})";
            if (u.Opcode is not ("Call" or "Callvirt"))
            {
                if (!reviewed.ContainsKey(u.Source))
                    problems.Add($"{site}: not a direct call (a method group or expression), so its table cannot be read");
                continue;
            }

            if (u.FirstArgument is { OpCode.Code: Code.Ldstr, Operand: string table })
            {
                if (table.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{site}: names an IP table ('{table}'); the writer's only IP write is the close transaction");
                continue;
            }

            if (!reviewed.ContainsKey(u.Source))
                problems.Add($"{site}: its table is not a constant ({u.FirstArgument?.OpCode.Code.ToString() ?? "unreadable"}); use a const or review it");
        }

        return problems;
    }

    private static HashSet<Instruction> BranchTargets(Mono.Cecil.Cil.MethodBody body)
    {
        var targets = new HashSet<Instruction>();
        foreach (var i in body.Instructions)
        {
            if (i.Operand is Instruction one) targets.Add(one);
            else if (i.Operand is Instruction[] many) targets.UnionWith(many);
        }

        foreach (var h in body.ExceptionHandlers)
        {
            if (h.HandlerStart is not null) targets.Add(h.HandlerStart);
            if (h.FilterStart is not null) targets.Add(h.FilterStart);
            if (h.TryStart is not null) targets.Add(h.TryStart);
        }

        return targets;
    }

    /// <summary>The instruction that pushed the value <paramref name="depth"/> slots below the top of the stack just before <paramref name="at"/>,
    /// walking back over straight-line code only; null at any merge point, branch or unknown stack effect (fail closed).</summary>
    private static Instruction? Producer(Instruction at, int depth, HashSet<Instruction> branchTargets)
    {
        var need = depth;
        for (var i = at.Previous; i is not null; i = i.Previous)
        {
            if (branchTargets.Contains(i.Next))
                return null;
            if (i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw)
                return null;
            if (Pushes(i) is not { } push || Pops(i) is not { } pop)
                return null;
            if (need < push)
                return push == 1 ? i : null; // dup and other multi-pushers: not a readable constant
            need = need - push + pop;
        }

        return null;
    }

    private static int? Pushes(Instruction i) => i.OpCode.StackBehaviourPush switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        StackBehaviour.Varpush when i.Operand is MethodReference m => m.ReturnType.MetadataType == MetadataType.Void && i.OpCode.Code != Code.Newobj ? 0 : 1,
        _ => null,
    };

    private static int? Pops(Instruction i) => i.OpCode.StackBehaviourPop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4
            or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
        StackBehaviour.Varpop when i.Operand is MethodReference m =>
            m.Parameters.Count + (m.HasThis && !m.ExplicitThis && i.OpCode.Code != Code.Newobj ? 1 : 0),
        _ => null,
    };
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpCloseWriterCallSiteGuardTests"/>: never called. Each commits one shape the guard forbids (or, for
/// the <c>NonIp*</c> members, one it allows); they live in the test assembly, so they are not themselves violations (the rule scans
/// <c>Sprk.Bff.Api</c>).</summary>
internal static class IpCloseGuardControlFixtures
{
    private const string EventTable = "sprk_event";
    private static readonly string IpRightField = "sprk_ipright";

    internal static Task SecondTransactionCaller(OntologyWriterDataverseClient w) =>
        w.ExecuteTransactionAsync([new UpdateRequest { Target = new Entity("sprk_ipright", Guid.Empty) }], CancellationToken.None);

    internal static Func<IReadOnlyList<OrganizationRequest>, CancellationToken, Task> TransactionMethodGroup(OntologyWriterDataverseClient w) =>
        w.ExecuteTransactionAsync;

    internal static Task SecondCommitCaller(DecisionRecordWriter records, IpCloseDecisionRecord record, UpdateRequest update) =>
        records.CommitIpCloseAsync(record, update, CancellationToken.None);

    internal static Func<IpCloseDecisionRecord, UpdateRequest, CancellationToken, Task> CommitMethodGroup(DecisionRecordWriter records) =>
        records.CommitIpCloseAsync;

    internal static Func<Task> CommitInALambda(DecisionRecordWriter records, IpCloseDecisionRecord record, UpdateRequest update) =>
        () => records.CommitIpCloseAsync(record, update, CancellationToken.None);

    internal static System.Linq.Expressions.Expression<Func<DecisionRecordWriter, Task>> CommitExpressionTree(IpCloseDecisionRecord record, UpdateRequest update) =>
        records => records.CommitIpCloseAsync(record, update, CancellationToken.None);

    internal static IpCloseDecisionRecord ForgedRecord() =>
        IpCloseDecisionRecord.Of(Guid.Empty, new Entity("sprk_ipright", Guid.Empty), default, null);

    internal static Task IpTableUpdate(OntologyWriterDataverseClient w) =>
        w.UpdateAsync("sprk_ipright", Guid.Empty, new Dictionary<string, object> { ["sprk_familyid"] = Guid.Empty }, CancellationToken.None);

    internal static Task IpTableConditionalUpdate(OntologyWriterDataverseClient w) =>
        w.UpdateIfRowVersionMatchesAsync("sprk_ipfamily", Guid.Empty, "1", new Dictionary<string, object>(), CancellationToken.None);

    internal static Task IpTableAssign(OntologyWriterDataverseClient w) =>
        w.AssignAsync("sprk_ipright", Guid.Empty, new EntityReference("team", Guid.Empty), CancellationToken.None);

    internal static Task VariableTableUpdate(OntologyWriterDataverseClient w) =>
        w.UpdateAsync(IpRightField, Guid.Empty, new Dictionary<string, object>(), CancellationToken.None);

    internal static Task ParameterTableUpdate(OntologyWriterDataverseClient w, string table) =>
        w.UpdateAsync(table, Guid.Empty, new Dictionary<string, object>(), CancellationToken.None);

    internal static Task BranchedTableUpdate(OntologyWriterDataverseClient w, bool which) =>
        w.UpdateAsync(which ? "sprk_event" : "sprk_ipright", Guid.Empty, new Dictionary<string, object>(), CancellationToken.None);

    internal static Func<string, Guid, Dictionary<string, object>, CancellationToken, Task> UpdateMethodGroup(OntologyWriterDataverseClient w) =>
        w.UpdateAsync;

    internal static Task NonIpConstantUpdate(OntologyWriterDataverseClient w) =>
        w.UpdateAsync("sprk_signal", Guid.Empty, new Dictionary<string, object> { ["sprk_status"] = 1 }, CancellationToken.None);

    internal static Task NonIpConstFieldUpdate(OntologyWriterDataverseClient w) =>
        w.UpdateIfRowVersionMatchesAsync(EventTable, Guid.Empty, "1", new Dictionary<string, object>(), CancellationToken.None);

    internal static Task NonIpConstantAssign(OntologyWriterDataverseClient w) =>
        w.AssignAsync("sprk_decisionrecord", Guid.Empty, new EntityReference("team", Guid.Empty), CancellationToken.None);
}

/// <summary>Must-fire control for the declaration count: two <c>CommitIpCloseAsync</c> declarations (an overload).</summary>
internal sealed class IpCloseGuardOverloadFixture
{
    internal Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest update, CancellationToken ct) => Task.CompletedTask;

    internal Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest update) => Task.CompletedTask;
}
