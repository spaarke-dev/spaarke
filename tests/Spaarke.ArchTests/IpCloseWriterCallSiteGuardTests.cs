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
/// holds a Global Write on <c>sprk_ipright</c>, so it may update an IP right through FOUR commits only: the non-routine close, (task 064 slice
/// R1a) the reinstatement of a lapsed right, and the routine close and the reopening, which share one build and one record type. Each has one caller, and
/// all four send through one member. An IL scan of
/// <c>Sprk.Bff.Api</c> (Mono.Cecil, the <see cref="BillingRuleDefinitionCallerGuardTests"/> pattern) pins:
/// <list type="number">
/// <item><b>The chain.</b> Every reference (a call, a delegate or method group <c>ldftn</c>/<c>ldvirtftn</c>, an expression tree <c>ldtoken</c>, a
/// <c>newobj</c>) to each <see cref="PinnedMembers"/> target comes from its allowed source method (the transaction's one sender has four, one per
/// commit, and the update's builder three; every other member ONE), and each target AND each allowed caller is
/// declared exactly once across its outer type and all that type's nested types (an overload or a same-named method in a nested type fails). Every
/// member is keyed by its FULL signature (the declaring type's full name including nested types, the method name and the parameter types), so
/// neither a nested type's method of the same name nor an overload of the allowed caller is "the allowed caller": the writer client's
/// <c>ExecuteTransactionAsync</c> from <c>DecisionRecordWriter.SendIpRightAsync</c>, that from the four commits; <c>CommitIpCloseAsync</c> from
/// <c>IpStageChange.CloseNonRoutineAsync</c>; <c>IpCloseDecisionRecord.Of</c> (the record's one factory; its constructor is private) from
/// <c>DecisionRecordWriter.BuildIpCloseDecisionAsync</c>. The reinstatement's build and commit come from
/// <c>IpStageChange.CommitReinstatementAsync</c>, that from <c>WriteReinstatementAsync</c>, that from <c>ReinstateAsync</c>, and that from the one
/// endpoint; the steps for a reinstatement found stored (<c>FinishStoredIpReinstateAsync</c>) come from <c>IpStageChange.RecordedAlreadyAsync</c>. The build and the two commits of
/// the routine close and the reopening come from <c>IpStageChange.WriteClosedStateAsync</c>, that from <c>ApplyAsync</c>.</item>
/// <item><b>One Decision Record create for every commit.</b> Inside <c>DecisionRecordWriter</c> (every nested and compiler-generated type), exactly one
/// <c>newobj CreateRequest</c>, in <c>SendIpRightAsync</c> (review item 1; the source-scan half is in <see cref="DecisionRecordContextImmutabilityTests"/>).</item>
/// <item><b>No other writer update of an IP table.</b> Every reference to the writer client's <c>UpdateAsync</c>,
/// <c>UpdateIfRowVersionMatchesAsync</c> and <c>AssignAsync</c>, in EVERY type (the Decision Record writer included), has a table argument that is
/// a string constant naming a non-IP table (not <c>sprk_ip*</c>). A table passed as a variable, a parameter, a field, a call result, or a reference
/// that is not a direct call (a method group), fails unless its source method is in <see cref="ReviewedVariableTableSites"/> with a reason.</item>
/// <item><b>The writer client grows no new public method</b> (reflection; a general "update any record" or a second transaction entry point fails).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Must-fire controls: <see cref="IpCloseGuardControlFixtures"/>.
/// </summary>
/// <remarks>
/// <para><b>How a reference is attributed.</b> To the method it was WRITTEN in, by full signature (<see cref="MemberSig"/>), not by name. A
/// compiler-generated method is mapped back through the IL, never through its name: an async or iterator state machine (<c>&lt;M&gt;d__N</c>)
/// to the method carrying its <c>AsyncStateMachine</c>/<c>IteratorStateMachine</c> attribute; a lambda (<c>&lt;M&gt;b__N_M</c>, in the
/// <c>&lt;&gt;c</c> class or a display class) or a local function (<c>&lt;M&gt;g__L|N_M</c>) to the method whose body creates or calls it, and
/// so on up the chain until a method the author wrote. The parent is found through nested types too (a state machine or display class nests
/// in the declaring type, or in another generated type). So a lambda or local function written INSIDE an allowed method is that method's
/// source, one written in an overload or in a nested type's method of the same name is not, and a generated method nobody references (hand-made
/// IL) keeps its own generated signature, which is never an allowed caller (fail closed).</para>
/// <para><b>How a table argument is read.</b> Backwards from the call over straight-line IL (stack effects from Cecil's opcode metadata and the
/// callee signatures) to the instruction that pushed the argument. Any branch, merge point or unknown stack effect on the way makes the table
/// "not a constant" (fail closed). C# <c>const</c> strings are inlined as <c>ldstr</c>, so a named constant is a constant here.</para>
/// <para><b>Source-scan supplement (kept, and why).</b> <see cref="NoOtherWriterClientHolderNamesAnIpTable"/> stays a text scan: it covers the
/// writer client's OTHER members (<c>CreateAsync(Entity)</c>, <c>RetrieveAsync</c>), whose table rides inside an <c>Entity</c> or a query built
/// elsewhere, which IL argument tracing cannot follow cleanly. Dataverse refuses those anyway (the writer role has no Create or Read on IP tables;
/// <see cref="IpCloseWriterRoleGuardTests"/>).</para>
/// <para><b>Not covered.</b> Reflection, <c>dynamic</c>, and a generic <c>OrganizationRequest("Create")</c> / <c>("Update")</c> built by name and
/// sent through the one transaction (that transaction is pinned to the four commits, each of which refuses any update but the right's status
/// columns in its own direction and any create but its own record). Code review covers these.</para>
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

    private const string Ct = "System.Threading.CancellationToken";

    /// <summary>A method's FULL signature: the declaring type's full name (nested types as <c>Outer/Inner</c>), the name and the parameter types
    /// (Cecil full names, comma-joined). The one key for every pin, allowed caller and reference source.</summary>
    internal sealed record MemberSig(string Type, string Name, string Parameters)
    {
        public override string ToString() => $"{Type}::{Name}({Parameters})";
    }

    internal static MemberSig Sig(string type, string name, params string[] parameters) => new(type, name, string.Join(",", parameters));

    internal static MemberSig SigOf(MethodReference method) =>
        new(method.DeclaringType.FullName, method.Name, string.Join(",", method.Parameters.Select(p => p.ParameterType.FullName)));

    // The pinned members and their allowed callers. A renamed or re-typed one fails the declaration check (see PinnedMembers).
    internal static readonly MemberSig ExecuteTransaction = Sig(WriterClient, "ExecuteTransactionAsync",
        "System.Collections.Generic.IReadOnlyList`1<Microsoft.Xrm.Sdk.OrganizationRequest>", Ct);

    internal static readonly MemberSig CommitIpClose = Sig(RecordsWriter, "CommitIpCloseAsync", CloseRecord, "Microsoft.Xrm.Sdk.Messages.UpdateRequest", Ct);

    internal static readonly MemberSig CloseNonRoutine = Sig(StageChange, "CloseNonRoutineAsync",
        // The caller check's result first (DEF-40 (c)): a close without it does not compile (IpStageChangeAppWriteGuardTests).
        $"{StageChange}/CheckedWrite", "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpStage", "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpClosedReason",
        "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient", RecordsWriter,
        "Microsoft.Extensions.Logging.ILogger", "System.String", "System.DateTimeOffset", Ct);

    internal static readonly MemberSig BuildIpCloseDecision = Sig(RecordsWriter, "BuildIpCloseDecisionAsync", "Sprk.Bff.Api.Services.Signals.IpCloseDecisionRecordRequest", Ct);

    private static readonly string[] RecordFactoryParameters =
        ["System.Guid", "Microsoft.Xrm.Sdk.Entity", "Sprk.Bff.Api.Services.Signals.RecordedDecisionClass", "System.Nullable`1<System.Guid>"];

    internal static readonly MemberSig RecordFactory = Sig(CloseRecord, "Of", RecordFactoryParameters);

    internal static readonly MemberSig RecordConstructor = Sig(CloseRecord, ".ctor", RecordFactoryParameters);

    // Task 064 slice R1a: the reinstatement's chain, from the one endpoint to the writer's transaction.
    internal const string ReinstateRecord = "Sprk.Bff.Api.Services.Signals.IpReinstateDecisionRecord";
    private const string UserClientType = "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient";
    private const string EntitiesType = "Spaarke.Dataverse.IGenericEntityService";
    private const string LoggerType = "Microsoft.Extensions.Logging.ILogger";
    private const string WriteAccessType = "Sprk.Bff.Api.Services.Ip.IpBaseDateChange/WriteAccess";
    private const string MistakesType = "Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader";
    private const string ApplicationIdsType = "System.Collections.Generic.IReadOnlySet`1<System.Guid>";

    internal static readonly MemberSig CommitIpReinstate =
        Sig(RecordsWriter, "CommitIpReinstateAsync", ReinstateRecord, "Microsoft.Xrm.Sdk.Messages.UpdateRequest", Ct);

    internal static readonly MemberSig BuildIpReinstateDecision =
        Sig(RecordsWriter, "BuildIpReinstateDecisionAsync", "Spaarke.Rules.Data.IpReinstatementFacts", "System.Guid", "System.DateTimeOffset", Ct);

    private static readonly string[] ReinstateRecordFactoryParameters = ["System.Guid", "Microsoft.Xrm.Sdk.Entity", "System.Nullable`1<System.Guid>"];

    internal static readonly MemberSig ReinstateRecordFactory = Sig(ReinstateRecord, "Of", ReinstateRecordFactoryParameters);

    internal static readonly MemberSig ReinstateRecordConstructor = Sig(ReinstateRecord, ".ctor", ReinstateRecordFactoryParameters);

    /// <summary>The one method that commits a reinstatement. It takes the caller check's result first, as the close does.</summary>
    internal static readonly MemberSig CommitReinstatement = Sig(StageChange, "CommitReinstatementAsync",
        $"{StageChange}/CheckedWrite", $"{StageChange}/Reinstatement", "Spaarke.Rules.Data.IpReinstatementFacts", EntitiesType, RecordsWriter,
        ApplicationIdsType, LoggerType, "System.String", "System.DateTimeOffset", "System.TimeProvider", Ct);

    /// <summary>The steps after the commit, for a reinstatement found stored, and the one method that finds it.</summary>
    internal static readonly MemberSig FinishStoredReinstate =
        Sig(RecordsWriter, "FinishStoredIpReinstateAsync", "Spaarke.Rules.Data.IpReinstatementTrust/Trusted", ReinstateRecord);

    internal static readonly MemberSig RecordedAlready = Sig(StageChange, "RecordedAlreadyAsync",
        "System.Guid", $"{StageChange}/Reinstatement", "System.Guid", $"{StageChange}/RefusedTransaction", "System.Boolean", EntitiesType, RecordsWriter,
        ApplicationIdsType, LoggerType, "System.String", Ct);

    internal static readonly MemberSig WriteReinstatement = Sig(StageChange, "WriteReinstatementAsync",
        $"{StageChange}/CallerOnRight", $"{StageChange}/Reinstatement", UserClientType, EntitiesType, MistakesType, RecordsWriter, ApplicationIdsType, LoggerType,
        "System.String", "System.DateTimeOffset", "System.TimeProvider", Ct);

    internal static readonly MemberSig Reinstate = Sig(StageChange, "ReinstateAsync",
        "System.Guid", "System.Text.Json.JsonElement", UserClientType, EntitiesType, WriteAccessType, MistakesType, LoggerType, "System.String", Ct,
        "System.TimeProvider", RecordsWriter, $"{StageChange}/ConfirmedRaise", "System.Func`1<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>",
        ApplicationIdsType);

    internal static readonly MemberSig PreviewReinstatement = Sig(StageChange, "PreviewReinstatementAsync",
        "System.Guid", "System.String", UserClientType, EntitiesType, WriteAccessType, MistakesType, LoggerType, "System.String", Ct, "System.TimeProvider",
        "System.Func`1<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>");

    internal static readonly MemberSig ReinstateEndpoint = Sig("Sprk.Bff.Api.Api.Ip.IpEndpoints", "ReinstateAsync",
        "System.Guid", "System.Text.Json.JsonElement", UserClientType, EntitiesType, RecordsWriter,
        "Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe", MistakesType, "Microsoft.Extensions.Configuration.IConfiguration",
        "Microsoft.AspNetCore.Http.HttpContext", "Microsoft.Extensions.Logging.ILogger`1<Program>", Ct);

    // The routine close and the reopening: one build, one record type, two commits, one caller of the three.
    internal const string RightStateRecord = "Sprk.Bff.Api.Services.Signals.IpRightStateDecisionRecord";

    /// <summary>The one sender of the writer's transaction. Each commit checks what it may send before it calls this.</summary>
    internal static readonly MemberSig SendIpRight = Sig(RecordsWriter, "SendIpRightAsync",
        "Microsoft.Xrm.Sdk.Messages.UpdateRequest", "Microsoft.Xrm.Sdk.Entity", "System.Nullable`1<System.Guid>", $"{RecordsWriter}/IpRightWords",
        $"{RecordsWriter}/IpRightLook", Ct);

    internal static readonly MemberSig CommitIpRightClosed =
        Sig(RecordsWriter, "CommitIpRightClosedAsync", RightStateRecord, "Microsoft.Xrm.Sdk.Messages.UpdateRequest", Ct);

    internal static readonly MemberSig CommitIpRightReopened =
        Sig(RecordsWriter, "CommitIpRightReopenedAsync", RightStateRecord, "Microsoft.Xrm.Sdk.Messages.UpdateRequest", Ct);

    internal static readonly MemberSig BuildIpRightStateDecision =
        Sig(RecordsWriter, "BuildIpRightStateDecisionAsync", "Sprk.Bff.Api.Services.Signals.IpRightStateDecisionRequest", Ct);

    private static readonly string[] RightStateRecordFactoryParameters =
        ["System.Guid", "Microsoft.Xrm.Sdk.Entity", "System.String", "System.Nullable`1<System.Guid>"];

    internal static readonly MemberSig RightStateRecordFactory = Sig(RightStateRecord, "Of", RightStateRecordFactoryParameters);

    internal static readonly MemberSig RightStateRecordConstructor = Sig(RightStateRecord, ".ctor", RightStateRecordFactoryParameters);

    /// <summary>The one method that commits a routine close or a reopening. It takes the caller check's result first, as the other two do.</summary>
    internal static readonly MemberSig WriteClosedState = Sig(StageChange, "WriteClosedStateAsync",
        $"{StageChange}/CheckedWrite", "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpStage", "System.String", "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpClosedReason",
        UserClientType, RecordsWriter, LoggerType, "System.String", "System.DateTimeOffset", Ct);

    /// <summary>The builder of the right's update that the writer identity sends.</summary>
    internal static readonly MemberSig BuildCloseUpdate = Sig(StageChange, "BuildCloseUpdate",
        "System.Guid", "System.String", "System.Collections.Generic.IReadOnlyDictionary`2<System.String,System.Object>");

    /// <summary>Each pinned member (by full signature) and the source methods (by full signature) allowed to reference it: ONE each, except the
    /// sender of the writer's transaction, which has one caller per commit, and the update's builder, which has the three methods that commit.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, IReadOnlyList<MemberSig>> PinnedMembers = new Dictionary<MemberSig, IReadOnlyList<MemberSig>>
    {
        [ExecuteTransaction] = [SendIpRight],
        [SendIpRight] = [CommitIpClose, CommitIpReinstate, CommitIpRightClosed, CommitIpRightReopened],
        [BuildCloseUpdate] = [CloseNonRoutine, CommitReinstatement, WriteClosedState],
        [CommitIpClose] = [CloseNonRoutine],
        [RecordFactory] = [BuildIpCloseDecision],
        [RecordConstructor] = [RecordFactory],
        [CommitIpReinstate] = [CommitReinstatement],
        [BuildIpReinstateDecision] = [CommitReinstatement],
        [ReinstateRecordFactory] = [BuildIpReinstateDecision],
        [ReinstateRecordConstructor] = [ReinstateRecordFactory],
        [FinishStoredReinstate] = [RecordedAlready],
        [CommitReinstatement] = [WriteReinstatement],
        [WriteReinstatement] = [Reinstate],
        [Reinstate] = [ReinstateEndpoint],
        [CommitIpRightClosed] = [WriteClosedState],
        [CommitIpRightReopened] = [WriteClosedState],
        [BuildIpRightStateDecision] = [WriteClosedState],
        [RightStateRecordFactory] = [BuildIpRightStateDecision],
        [RightStateRecordConstructor] = [RightStateRecordFactory],
        [WriteClosedState] = [IpCreatingActionWriterGuardTests.StageChangeApply],
    };

    /// <summary>The writer client's methods that write a row named by their FIRST argument (the table).</summary>
    internal static readonly IReadOnlySet<string> WriterUpdateMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "UpdateAsync", "UpdateIfRowVersionMatchesAsync", "AssignAsync",
    };

    /// <summary>Source methods (full signature, <see cref="MemberSig"/> text) whose writer-client update or assign takes its table from a variable,
    /// each with the reviewed reason it can never be an IP table. Empty today: every site passes a constant.</summary>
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

    [Fact(DisplayName = "IP close: each pinned member (writer transaction, CommitIpCloseAsync, the record's factory) is declared once and referenced only by its allowed caller; each of the four commits has its own caller")]
    public void EachPinnedMemberHasOneDeclarationAndOneCaller()
    {
        using var module = Bff();
        var references = References(module);

        var problems = PinProblems(references, PinnedMembers, targets: module, callers: module);
        Assert.True(problems.Count == 0,
            "The writer identity's IP right update must stay reachable from the non-routine close, the reinstatement, the routine close and the reopening only (uac-r2, task 023 criterion 4; task 064):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close: the Decision Record writer has exactly one CreateRequest, in the one sender of its commits")]
    public void TheWriterBuildsOneCreateRequest_InTheOneSender()
    {
        using var module = Bff();

        var creates = References(module).Where(r => r.Outer == RecordsWriter && r.TargetType == CreateRequestType && r.TargetName == ".ctor").ToList();

        Assert.True(creates.Count == 1 && creates[0].Source == SendIpRight.ToString(),
            "DecisionRecordWriter must build exactly one CreateRequest, in SendIpRightAsync (uac-r2 review item 1); found: "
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
    private const string OverloadFixture = "Spaarke.ArchTests.IpCloseGuardOverloadFixture";
    private const string NestedFixture = "Spaarke.ArchTests.IpCloseGuardNestedCallerFixture";
    private const string CallerOverloadFixture = "Spaarke.ArchTests.IpCloseGuardCallerOverloadFixture";
    private const string AttributionFixture = "Spaarke.ArchTests.IpCloseGuardAttributionFixture";
    private const string UpdateRequestType = "Microsoft.Xrm.Sdk.Messages.UpdateRequest";

    private static readonly MemberSig NestedAllowedCaller = Sig(NestedFixture, "CommitIpCloseAsync", WriterClient,
        "System.Collections.Generic.IReadOnlyList`1<Microsoft.Xrm.Sdk.OrganizationRequest>", Ct);

    private static readonly MemberSig CallerOverloadAllowed = Sig(CallerOverloadFixture, "CloseNonRoutineAsync", RecordsWriter, CloseRecord, UpdateRequestType, Ct);

    [Theory(DisplayName = "IP close guard control (must fire): a second caller, a method group, an expression tree and a lambda each reference a pinned member from outside its caller")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondTransactionCaller), "ExecuteTransactionAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.TransactionMethodGroup), "ExecuteTransactionAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondCommitCaller), "CommitIpCloseAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitMethodGroup), "CommitIpCloseAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitInALambda), "CommitIpCloseAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.CommitExpressionTree), "CommitIpCloseAsync", "Ldtoken")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ForgedRecord), "Of", "Call")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondReinstateCaller), "CommitIpReinstateAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ReinstateCommitMethodGroup), "CommitIpReinstateAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondReinstateBuilder), "BuildIpReinstateDecisionAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ForgedReinstateRecord), "Of", "Call")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondFinishCaller), "FinishStoredIpReinstateAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.FinishMethodGroup), "FinishStoredIpReinstateAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondReinstateRoute), "ReinstateAsync", "Call")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondRoutineCloseCaller), "CommitIpRightClosedAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.RoutineCloseMethodGroup), "CommitIpRightClosedAsync", "Ldftn")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondReopeningCaller), "CommitIpRightReopenedAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ReopeningInALambda), "CommitIpRightReopenedAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondRightStateBuilder), "BuildIpRightStateDecisionAsync", "Callvirt")]
    [InlineData(nameof(IpCloseGuardControlFixtures.ForgedRightStateRecord), "Of", "Call")]
    [InlineData(nameof(IpCloseGuardControlFixtures.SecondUpdateBuilder), "BuildCloseUpdate", "Call")]
    public void PinFiresOnEachForbiddenShape(string fixture, string member, string opcode)
    {
        using var module = Controls();
        var problems = PinProblems(References(module).Where(r => r.Outer == Fixtures).ToList(), PinnedMembers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                       && p.Contains($"::{member}(", StringComparison.Ordinal) && p.Contains($"({opcode})", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close guard control (must fire): a second declaration (an overload) of a pinned target, and a missing allowed caller")]
    public void PinFiresOnAnOverloadAndOnAMissingCaller()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var overloaded = new Dictionary<MemberSig, MemberSig>
        {
            [Sig(OverloadFixture, "CommitIpCloseAsync", CloseRecord, UpdateRequestType, Ct)] =
                Sig(Fixtures, nameof(IpCloseGuardControlFixtures.SecondCommitCaller), RecordsWriter, CloseRecord, UpdateRequestType),
        };

        var problems = PinProblems(references, overloaded, targets: module, callers: module);

        Assert.Contains(problems, p => p.Contains("CommitIpCloseAsync(", StringComparison.Ordinal) && p.Contains("is declared 2 times across", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("never references it", StringComparison.Ordinal));
    }

    // Review round 3, F3 (a): the guard used to key a caller by its OUTER type and method NAME, so a class nested in the allowed caller's type
    // with a method of the same name was "the allowed caller".

    [Fact(DisplayName = "IP close guard control (must fire, round 3 F3a): a class nested in the allowed caller's type, with its own method of the same name, calls a pinned member")]
    public void PinFiresOnANestedTypesMethodOfTheAllowedCallersName()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == NestedFixture).ToList();
        var pinned = new Dictionary<MemberSig, MemberSig> { [ExecuteTransaction] = NestedAllowedCaller };

        // The signature key alone: the nested method has the same name AND the same parameters, only its declaring type differs.
        var byReference = PinProblems(references, pinned);
        Assert.Contains(byReference, p => p.StartsWith($"{NestedFixture}/Sneaky::CommitIpCloseAsync(", StringComparison.Ordinal)
                                          && p.Contains($"references {ExecuteTransaction}", StringComparison.Ordinal));
        Assert.DoesNotContain(byReference, p => p.StartsWith($"{NestedAllowedCaller} references", StringComparison.Ordinal));

        // The declaration count alone: no reference is read, the second same-named declaration is refused on its own.
        var byDeclaration = PinProblems([], pinned, callers: module);
        Assert.Contains(byDeclaration, p => p.Contains("allowed caller", StringComparison.Ordinal)
                                            && p.Contains("is declared 2 times across", StringComparison.Ordinal) && p.Contains($"{NestedFixture}/Sneaky::CommitIpCloseAsync(", StringComparison.Ordinal));
    }

    // Review round 3, F3 (b): a second overload of the allowed caller used to be "the allowed caller" (same outer type, same name).

    [Fact(DisplayName = "IP close guard control (must fire, round 3 F3b): a second overload of the allowed caller calls a pinned member without the caller's access check")]
    public void PinFiresOnAnOverloadOfTheAllowedCaller()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == CallerOverloadFixture).ToList();
        var pinned = new Dictionary<MemberSig, MemberSig> { [CommitIpClose] = CallerOverloadAllowed };

        var byReference = PinProblems(references, pinned);
        Assert.Contains(byReference, p => p.StartsWith($"{CallerOverloadFixture}::CloseNonRoutineAsync({RecordsWriter},{CloseRecord},{UpdateRequestType}) references", StringComparison.Ordinal));
        Assert.DoesNotContain(byReference, p => p.StartsWith($"{CallerOverloadAllowed} references", StringComparison.Ordinal));

        var byDeclaration = PinProblems([], pinned, callers: module);
        Assert.Contains(byDeclaration, p => p.Contains("allowed caller", StringComparison.Ordinal) && p.Contains("is declared 2 times across", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close guard control (must fire): a pin whose signature differs from the one declaration (re-typed), and a pinned type that is gone (renamed)")]
    public void PinFiresOnAChangedSignatureAndOnAMissingType()
    {
        using var module = Controls();
        var retyped = new Dictionary<MemberSig, MemberSig>
        {
            [Sig(AttributionFixture, "AsyncCaller", "System.Int32")] = Sig(AttributionFixture, "LambdaCaller", WriterClient),
            [Sig("Spaarke.ArchTests.NoSuchType", "X")] = Sig(AttributionFixture, "LambdaCaller", WriterClient),
        };

        var problems = PinProblems([], retyped, targets: module, callers: module);

        Assert.Contains(problems, p => p.Contains("another signature", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("not in the assembly", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close guard control: a lambda, a local function, an async method and a static lambda are attributed to the exact overload they were written in, nested types included")]
    public void GeneratedMethodsAreAttributedToTheirWrittenMethodBySignature()
    {
        using var module = Controls();
        var sources = References(module)
            .Where(r => r.Outer == AttributionFixture && r.Target == ExecuteTransaction.ToString())
            .Select(r => r.Source).OrderBy(x => x, StringComparer.Ordinal).ToList();

        string Written(string method, params string[] parameters) => Sig(AttributionFixture, method, parameters).ToString();
        var expected = new[]
        {
            Written("AsyncCaller", WriterClient, Ct),
            Written("LambdaCaller", WriterClient),
            Written("LocalFunctionCaller", WriterClient),
            Written("Overloaded", WriterClient),
            Written("Overloaded", WriterClient, "System.Int32"),
            Written("StaticLambda"),
            Sig($"{AttributionFixture}/Inner", "AsyncWithLambda", WriterClient).ToString(),
        }.OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.Equal(expected, sources);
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
        var updates = References(module).Where(r => r.Outer == Fixtures && r.Source.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal) && IsWriterUpdate(r)).ToList();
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
        string SourceOf(string fixture) => updates.Single(u => u.Source.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)).Source;
        var reviewed = new Dictionary<string, string>(StringComparer.Ordinal) { [SourceOf("VariableTableUpdate")] = "control" };

        var problems = UpdateProblems(updates, reviewed);
        Assert.DoesNotContain(problems, p => p.Contains("::VariableTableUpdate(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("::ParameterTableUpdate(", StringComparison.Ordinal));

        // An IP table constant is never blessed by the reviewed list.
        var ipReviewed = new Dictionary<string, string>(StringComparer.Ordinal) { [SourceOf("IpTableUpdate")] = "control" };
        Assert.Contains(UpdateProblems(updates, ipReviewed), p => p.Contains("::IpTableUpdate(", StringComparison.Ordinal));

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
            Assert.Contains(updates, u => u.Source.StartsWith($"{Fixtures}::{safe}(", StringComparison.Ordinal));
            Assert.DoesNotContain(problems, p => p.Contains($"::{safe}(", StringComparison.Ordinal));
        }

        // The real chain: each allowed caller references its member, nothing else does (the real-assembly test, restated as a control).
        using var bff = Bff();
        var references = References(bff);
        foreach (var (target, callers) in PinnedMembers)
            Assert.All(callers, caller => Assert.Contains(references, r => r.Target == target.ToString() && r.Source == caller.ToString()));
    }

    // =====================================================================================
    // The scan
    // =====================================================================================

    /// <summary>One IL reference to a method: who (the outermost type, and the source method by full signature), what (the target's declaring type,
    /// name and full signature), how (opcode), and for a direct call the instruction that pushed the first argument (null when it cannot be read
    /// on straight-line code).</summary>
    internal sealed record Reference(string Outer, string Source, string TargetType, string TargetName, string Target, string Opcode, Instruction? FirstArgument);

    private static bool IsWriterUpdate(Reference r) => r.TargetType == WriterClient && WriterUpdateMethods.Contains(r.TargetName);

    private static TypeDefinition Outermost(TypeDefinition type)
    {
        while (type.DeclaringType is not null) type = type.DeclaringType;
        return type;
    }

    private static IEnumerable<TypeDefinition> TypeTree(TypeDefinition type) => new[] { type }.Concat(type.NestedTypes.SelectMany(TypeTree));

    internal static List<Reference> References(ModuleDefinition module)
    {
        var origins = new Origins(module);
        var found = new List<Reference>();
        foreach (var type in module.GetTypes())
        {
            var outer = Outermost(type);
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                var sources = origins.Of(method);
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

                    var targetSignature = SigOf(target).ToString();
                    foreach (var source in sources)
                        found.Add(new Reference(outer.FullName, source, target.DeclaringType.FullName, target.Name, targetSignature, instruction.OpCode.Code.ToString(), first));
                }
            }
        }

        return found;
    }

    /// <summary>Maps every method with a body to the method(s) the author WROTE it in, by full signature. A method the compiler generated (its
    /// name or any enclosing type's name starts with '&lt;', which no C# identifier can) is attributed to whoever references it: an async or
    /// iterator state machine to the method carrying its state-machine attribute, a lambda or local function to the method whose body creates
    /// (<c>ldftn</c>, <c>newobj</c>) or calls it, transitively. Nothing is read from the generated NAME, so an overload or a nested type's method
    /// of the same name is never confused with the method it resembles.</summary>
    private sealed class Origins
    {
        private static readonly HashSet<string> StateMachineAttributes = new(StringComparer.Ordinal)
        {
            "System.Runtime.CompilerServices.AsyncStateMachineAttribute",
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute",
            "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute",
        };

        private readonly Dictionary<MethodDefinition, HashSet<MethodDefinition>> _parents = new();
        private readonly Dictionary<MethodDefinition, IReadOnlyList<string>> _done = new();

        internal Origins(ModuleDefinition module)
        {
            foreach (var method in module.GetTypes().SelectMany(t => t.Methods).ToList())
            {
                foreach (var attribute in method.CustomAttributes.Where(a => StateMachineAttributes.Contains(a.AttributeType.FullName)))
                {
                    if (attribute.ConstructorArguments.Count == 1 && attribute.ConstructorArguments[0].Value is TypeReference machine
                        && module.GetType(machine.FullName) is { } machineType)
                    {
                        foreach (var member in machineType.Methods)
                            AddParent(member, method);
                    }
                }

                if (!method.HasBody)
                    continue;
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is MethodReference reference
                        && instruction.OpCode.Code is (Code.Call or Code.Callvirt or Code.Ldftn or Code.Ldvirtftn or Code.Newobj or Code.Ldtoken)
                        && IsGeneratedName(reference) && Definition(reference) is { } target && target != method && IsGenerated(target))
                    {
                        AddParent(target, method);
                    }
                }
            }
        }

        private void AddParent(MethodDefinition child, MethodDefinition parent)
        {
            if (!_parents.TryGetValue(child, out var set))
                _parents[child] = set = new HashSet<MethodDefinition>();
            set.Add(parent);
        }

        /// <summary>The method(s) <paramref name="method"/> was written in (itself when the author wrote it). A generated method nobody
        /// references keeps its own generated signature, which is never an allowed caller (fail closed).</summary>
        internal IReadOnlyList<string> Of(MethodDefinition method)
        {
            if (_done.TryGetValue(method, out var known))
                return known;
            var found = new SortedSet<string>(StringComparer.Ordinal);
            Collect(method, found, []);
            IReadOnlyList<string> result = found.Count > 0 ? [.. found] : [SigOf(method).ToString()];
            _done[method] = result;
            return result;
        }

        private void Collect(MethodDefinition method, SortedSet<string> found, HashSet<MethodDefinition> seen)
        {
            if (!IsGenerated(method))
            {
                found.Add(SigOf(method).ToString());
                return;
            }

            if (!seen.Add(method) || !_parents.TryGetValue(method, out var parents))
                return;
            foreach (var parent in parents)
                Collect(parent, found, seen);
        }

        private static bool IsGenerated(MethodDefinition method) => method.Name.StartsWith('<') || InGeneratedType(method.DeclaringType);

        private static bool InGeneratedType(TypeReference? type)
        {
            for (var t = type; t is not null; t = t.DeclaringType)
            {
                if (t.Name.StartsWith('<'))
                    return true;
            }

            return false;
        }

        // A cheap name test first, so only a possibly generated own-module member is ever resolved (never an external assembly's).
        private static bool IsGeneratedName(MethodReference reference) => reference.Name.StartsWith('<') || InGeneratedType(reference.DeclaringType);

        private static MethodDefinition? Definition(MethodReference reference)
        {
            if (reference is MethodDefinition definition)
                return definition;
            if (reference is GenericInstanceMethod generic)
                return Definition(generic.ElementMethod);
            return reference.DeclaringType.GetElementType() is TypeDefinition ? reference.Resolve() : null;
        }
    }

    /// <summary>The rule for members with one allowed caller each.</summary>
    internal static List<string> PinProblems(
        IReadOnlyList<Reference> references, IReadOnlyDictionary<MemberSig, MemberSig> pinned, ModuleDefinition? targets = null, ModuleDefinition? callers = null) =>
        PinProblems(references, pinned.ToDictionary(p => p.Key, p => (IReadOnlyList<MemberSig>)[p.Value]), targets, callers);

    internal static List<string> PinProblems(
        IReadOnlyList<Reference> references, IReadOnlyDictionary<MemberSig, IReadOnlyList<MemberSig>> pinned, ModuleDefinition? targets = null, ModuleDefinition? callers = null)
    {
        var problems = new List<string>();
        foreach (var (target, allowed) in pinned)
        {
            if (targets is not null)
                problems.AddRange(DeclarationProblems(targets, target, "pinned target"));
            if (callers is not null)
            {
                foreach (var caller in allowed)
                {
                    problems.AddRange(DeclarationProblems(callers, caller, "allowed caller"));
                    if (!references.Any(r => r.Target == target.ToString() && r.Source == caller.ToString()))
                        problems.Add($"{target}: its allowed caller {caller} never references it (renamed? update PinnedMembers)");
                }
            }

            foreach (var r in references.Where(r => r.Target == target.ToString() && allowed.All(a => r.Source != a.ToString())))
                problems.Add($"{r.Source} references {r.Target} ({r.Opcode}); only {string.Join(" and ", allowed)} may");
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The member must be declared exactly once across its outer type and all that type's nested types, and that one declaration must
    /// have the pinned full signature. (A constructor is counted in its own type: every nested type has one.)</summary>
    internal static List<string> DeclarationProblems(ModuleDefinition module, MemberSig member, string role)
    {
        if (module.GetType(member.Type) is not { } declaring)
            return [$"{role} {member}: its type is not in the assembly (renamed? update PinnedMembers)"];

        var outer = Outermost(declaring);
        var scope = member.Name == ".ctor" ? [declaring] : TypeTree(outer).ToList();
        var declared = scope.SelectMany(t => t.Methods).Where(m => m.Name == member.Name).ToList();
        if (declared.Count != 1)
        {
            return [$"{role} {member} is declared {declared.Count} times across {outer.FullName} and its nested types (expected exactly 1; an overload or a same-named "
                    + "method in a nested type is a second entry point): " + string.Join("; ", declared.Select(d => SigOf(d).ToString()))];
        }

        return SigOf(declared[0]) == member ? [] : [$"{role} {member}: its one declaration has another signature, {SigOf(declared[0])} (re-typed? update PinnedMembers)"];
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

    internal static Task SecondReinstateCaller(DecisionRecordWriter records, IpReinstateDecisionRecord record, UpdateRequest update) =>
        records.CommitIpReinstateAsync(record, update, CancellationToken.None);

    internal static Func<IpReinstateDecisionRecord, UpdateRequest, CancellationToken, Task> ReinstateCommitMethodGroup(DecisionRecordWriter records) =>
        records.CommitIpReinstateAsync;

    internal static Task SecondReinstateBuilder(DecisionRecordWriter records, Spaarke.Rules.Data.IpReinstatementFacts facts) =>
        records.BuildIpReinstateDecisionAsync(facts, Guid.Empty, DateTimeOffset.MinValue, CancellationToken.None);

    internal static Task SecondFinishCaller(DecisionRecordWriter records, Spaarke.Rules.Data.IpReinstatementTrust.Trusted stored) =>
        records.FinishStoredIpReinstateAsync(stored, built: null);

    internal static Func<Spaarke.Rules.Data.IpReinstatementTrust.Trusted, IpReinstateDecisionRecord?, Task> FinishMethodGroup(DecisionRecordWriter records) =>
        records.FinishStoredIpReinstateAsync;

    internal static IpReinstateDecisionRecord ForgedReinstateRecord() =>
        IpReinstateDecisionRecord.Of(Guid.Empty, new Entity("sprk_ipright", Guid.Empty), null);

    internal static Task SecondReinstateRoute(
        Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient user, Spaarke.Dataverse.IGenericEntityService entities, DecisionRecordWriter records) =>
        Sprk.Bff.Api.Services.Ip.IpStageChange.ReinstateAsync(Guid.Empty, default, user, entities, null, null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "t", CancellationToken.None, records: records);

    internal static Task SecondRoutineCloseCaller(DecisionRecordWriter records, IpRightStateDecisionRecord record, UpdateRequest update) =>
        records.CommitIpRightClosedAsync(record, update, CancellationToken.None);

    internal static Func<IpRightStateDecisionRecord, UpdateRequest, CancellationToken, Task> RoutineCloseMethodGroup(DecisionRecordWriter records) =>
        records.CommitIpRightClosedAsync;

    internal static Task SecondReopeningCaller(DecisionRecordWriter records, IpRightStateDecisionRecord record, UpdateRequest update) =>
        records.CommitIpRightReopenedAsync(record, update, CancellationToken.None);

    internal static Func<Task> ReopeningInALambda(DecisionRecordWriter records, IpRightStateDecisionRecord record, UpdateRequest update) =>
        () => records.CommitIpRightReopenedAsync(record, update, CancellationToken.None);

    internal static Task SecondRightStateBuilder(DecisionRecordWriter records, IpRightStateDecisionRequest request) =>
        records.BuildIpRightStateDecisionAsync(request, CancellationToken.None);

    internal static IpRightStateDecisionRecord ForgedRightStateRecord() =>
        IpRightStateDecisionRecord.Of(Guid.Empty, new Entity("sprk_ipright", Guid.Empty), null, null);

    internal static UpdateRequest SecondUpdateBuilder() =>
        Sprk.Bff.Api.Services.Ip.IpStageChange.BuildCloseUpdate(Guid.Empty, "1", new Dictionary<string, object>());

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

/// <summary>Round 3 F3 (a), the reviewer's probe: stands in for <c>DecisionRecordWriter</c>. <c>CommitIpCloseAsync</c> is the allowed caller of the
/// transaction; <see cref="Sneaky"/>, a class nested in the same type, declares its own <c>CommitIpCloseAsync</c> (same name, same parameters) and
/// sends an update of an IP right's family. A guard that keys a caller by outer type and name cannot tell the two apart.</summary>
internal sealed class IpCloseGuardNestedCallerFixture
{
    internal static Task CommitIpCloseAsync(OntologyWriterDataverseClient w, IReadOnlyList<OrganizationRequest> requests, CancellationToken ct) =>
        w.ExecuteTransactionAsync(requests, ct);

    internal sealed class Sneaky
    {
        internal static Task CommitIpCloseAsync(OntologyWriterDataverseClient w, IReadOnlyList<OrganizationRequest> requests, CancellationToken ct) =>
            w.ExecuteTransactionAsync(
                [new UpdateRequest { Target = new Entity("sprk_ipright", Guid.Empty) { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Guid.Empty) } }], ct);
    }
}

/// <summary>Round 3 F3 (b), the reviewer's probe: stands in for <c>IpStageChange</c>. The first <c>CloseNonRoutineAsync</c> is the allowed caller of
/// the commit; the second overload commits with no access check of its own. A guard that keys a caller by outer type and name lets it pass.</summary>
internal sealed class IpCloseGuardCallerOverloadFixture
{
    internal static Task CloseNonRoutineAsync(DecisionRecordWriter records, IpCloseDecisionRecord record, UpdateRequest update, CancellationToken ct) =>
        records.CommitIpCloseAsync(record, update, ct);

    internal static Task CloseNonRoutineAsync(DecisionRecordWriter records, IpCloseDecisionRecord record, UpdateRequest update) =>
        records.CommitIpCloseAsync(record, update, CancellationToken.None);
}

/// <summary>Round 3 F3: each compiler-generated shape that holds a call to the writer's transaction, written in a known method. The scan must
/// attribute each call to the exact method (and overload) it was written in, through nested types too.</summary>
internal sealed class IpCloseGuardAttributionFixture
{
    internal static async Task AsyncCaller(OntologyWriterDataverseClient w, CancellationToken ct)
    {
        await Task.Yield();
        await w.ExecuteTransactionAsync([], ct);
    }

    internal static Func<Task> LambdaCaller(OntologyWriterDataverseClient w) => () => w.ExecuteTransactionAsync([], CancellationToken.None);

    internal static Task LocalFunctionCaller(OntologyWriterDataverseClient w)
    {
        return Local();

        Task Local() => w.ExecuteTransactionAsync([], CancellationToken.None);
    }

    internal static Func<Task> Overloaded(OntologyWriterDataverseClient w) => () => w.ExecuteTransactionAsync([], CancellationToken.None);

    internal static Func<Task> Overloaded(OntologyWriterDataverseClient w, int n) => () => w.ExecuteTransactionAsync([], CancellationToken.None);

    internal static Func<OntologyWriterDataverseClient, Task> StaticLambda() => static w => w.ExecuteTransactionAsync([], CancellationToken.None);

    internal sealed class Inner
    {
        internal static async Task AsyncWithLambda(OntologyWriterDataverseClient w)
        {
            Func<Task> send = async () =>
            {
                await Task.Yield();
                await w.ExecuteTransactionAsync([], CancellationToken.None);
            };
            await send();
        }
    }
}
