using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using static Spaarke.ArchTests.IpStageChangeAppWriteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: the Ontology writer's code neither reads nor writes a right's two base dates (<c>sprk_filingdate</c>,
/// <c>sprk_nationalphaseentrydate</c>), its filing type (<c>sprk_filingtypeid</c>) or its parent (<c>sprk_parentrightid</c>), and runs no shared rule that
/// reads them. <c>scripts/Set-IpFieldSecurity.ps1 -Verify</c> states this for the targets <c>IpRightBaseDates</c> and <c>IpRightTypeAndParent</c> when it
/// leaves the Ontology writer out of its questions; a change here changes that statement. Below, "a date" stands for each of the four columns.
/// <para><b>Where that code runs.</b> The identity signs in at one place, <c>OntologyWriterDataverseClient</c>, and only the types on
/// <see cref="Holders"/> and <see cref="IdentityOnly"/> have that client.</para>
/// <list type="number">
/// <item><b>One way in.</b> No other type uses the client or its credential, and the client gives its connection to nobody (<see cref="ConnectionProblems"/>):
/// a shared rule takes another client type, so it cannot run on this one.</item>
/// <item><b>What comes back.</b> Only the client's three reads return a row, never with every column, and each place that calls one is on
/// <see cref="Reads"/> with its table (<see cref="ReadProblems"/>).</item>
/// <item><b>No reader of the dates.</b> From the types on <see cref="Holders"/> no call leads to a method that names a date, a shared list that holds one,
/// or a shared rule that reads one (<see cref="PathsToTheDates"/>).</item>
/// <item><b>No write.</b> The writer's one update of a right carries <see cref="IpStageChange.NonRoutineCloseColumns"/>, without the dates.</item>
/// </list>
/// <para><b>A right's family</b> (<c>sprk_familyid</c>) and its stamp of it (<c>sprk_regardingipfamily</c>), for the target <c>IpRightFamily</c>: items 1, 2 and 4
/// hold for both, so the writer's own connection reads no right and writes neither. Item 3 is not asked of them: many tables
/// have columns of these names, and the walks over a record's parents, which name them, run on the application's client.</para>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls that fire and controls that do not.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> Calls are followed to the method they name. A call through an interface or a delegate that the application makes on its own client
/// is not followed: it runs under the application's identity, which rule 1 keeps apart. A column name put together from parts is not seen,
/// nor is a static list made from another type's static list.</para>
/// <para><b>The two maps of a record's parents</b> (<see cref="ParentMaps"/>) name the parent of a right among the parent lookups of every table: the
/// writer's types ask them which records a Signal or a decision belongs to. The rows of a right that such a walk reads are read with the application's
/// client, because the maps' types do not have the writer's (<see cref="TheParentMapsAreKeptApart"/>) and what the writer's client returns is a Signal or
/// a Decision Record (<see cref="Reads"/>). The parent column in these two maps alone is therefore no reader; any other of the four columns there is.
/// <c>SecureChildLineage</c> takes the column from <see cref="IpRightParents.FilingLookups"/>, the one definition: a map that takes it from there counts
/// as naming it, and every other use of that type, or of <see cref="OrdinaryIpRightChain"/>, is a reader of the parent.</para>
/// <para><b>Maintenance.</b> When one of these types needs a base date, do not list it here: give the Ontology writer Read on the columns in its own
/// profile and take it back into the <c>-Verify</c> questions, with uac-r2's agreement. A new read of another table goes on <see cref="Reads"/>.</para>
/// </remarks>
public class OntologyWriterBaseDateGuardTests
{
    private const string Client = IpCloseWriterCallSiteGuardTests.WriterClient;
    private const string Credential = "Sprk.Bff.Api.Infrastructure.Auth.OntologyWriterCredentialFactory";
    private const string Signals = "Sprk.Bff.Api.Services.Signals.";
    private const string Signal = "sprk_signal";

    /// <summary>The types that read or write on the Ontology writer's connection.</summary>
    internal static readonly IReadOnlySet<string> Holders = new HashSet<string>(StringComparer.Ordinal)
    {
        Signals + "SignalWriter", Signals + "SignalSuppressionService", Signals + "DecisionRecordWriter", Signals + "DecisionCommitService",
        Signals + "GateDecisionRecordSharing", Signals + "Actions.ReviseBudgetExecutor",
    };

    /// <summary>The types that make the client or ask it for its own user id, and nothing else.</summary>
    internal static readonly IReadOnlySet<string> IdentityOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Infrastructure.DI.SignalsModule", Signals + "SignalEvaluator", "Sprk.Bff.Api.Services.RecordCreation.RecordRepairPassJob",
    };

    /// <summary>Every place that reads a row on the connection, with the one table it reads.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Reads = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Signals + "SignalWriter::WriteAsync"] = Signal,
        [Signals + "SignalWriter::CloseActedByDecisionAsync"] = Signal,
        [Signals + "SignalWriter::LinkConditionClearedRecordAsync"] = Signal,
        [Signals + "DecisionCommitService::ReadSignalAsync"] = Signal,
        [Signals + "DecisionCommitService::ReadSignalsAsync"] = Signal,
        [Signals + "DecisionRecordWriter::VerifySecureOwnerAsync"] = "sprk_decisionrecord",
    };

    /// <summary>The types whose static maps hold the parent lookups of every table.</summary>
    internal static readonly IReadOnlySet<string> ParentMaps = new HashSet<string>(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Services.Access.SecureChildLineage", "Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver",
    };

    private static readonly string[] TypeAndParent = [IpNumbering.FilingTypeColumn, IpClassification.ParentColumn];

    private static readonly HashSet<string> IdentityMembers = new(StringComparer.Ordinal) { ".ctor", "GetWriterUserIdAsync" };

    private static readonly HashSet<string> ReadMembers = new(StringComparer.Ordinal) { "RetrieveAsync", "RetrieveMultipleAsync", "RetrieveByAlternateKeyAsync" };

    /// <summary>The four columns, the two lookups in every spelling the platform has for them.</summary>
    private static readonly Regex Dates = new(
        WholeName([IpBaseDateMap.FilingDateColumn, IpBaseDateMap.NationalPhaseEntryDateColumn])
        + $"|(?<![A-Za-z0-9])_?({string.Join('|', TypeAndParent)})(_value)?(?![A-Za-z0-9_])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex IpTable = new("(?<![A-Za-z0-9_])sprk_ip[a-z]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Generated = new("<([A-Za-z_][A-Za-z0-9_]*)>", RegexOptions.CultureInvariant);

    private static ModuleDefinition Module(Type type) => ModuleDefinition.ReadModule(type.Assembly.Location);

    // ── The code as compiled ────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Outermost(TypeReference type)
    {
        var outer = type.GetElementType();
        while (outer.DeclaringType is not null)
            outer = outer.DeclaringType;
        return outer.FullName;
    }

    /// <summary><c>Outermost type::method</c> as written in the source: a closure's or an async body's own method.</summary>
    private static string Authored(MethodDefinition method)
    {
        var name = Generated.Match(method.Name) is { Success: true } inner ? inner.Groups[1].Value : null;
        for (var type = method.DeclaringType; type.DeclaringType is not null; type = type.DeclaringType)
            name ??= Generated.Match(type.Name) is { Success: true } nested ? nested.Groups[1].Value : null;
        return $"{Outermost(method.DeclaringType)}::{name ?? method.Name}";
    }

    private static string Named(MethodReference method) => $"{Outermost(method.DeclaringType)}::{method.Name}";

    private static ILookup<string, MethodDefinition> Bodies(IEnumerable<ModuleDefinition> modules) =>
        modules.SelectMany(m => m.GetTypes()).SelectMany(t => t.Methods).Where(m => m.HasBody).ToLookup(Authored, StringComparer.Ordinal);

    private static IEnumerable<Instruction> CodeOf(IEnumerable<MethodDefinition> bodies) => bodies.SelectMany(m => m.Body.Instructions);

    private static bool Mentions(TypeReference? type, string name) =>
        type is not null && (type.GetElementType().FullName == name || type is GenericInstanceType generic && generic.GenericArguments.Any(a => Mentions(a, name)));

    // ── 1. One way in ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What uses the client or its credential without being listed, or does more with it than its list allows.</summary>
    internal static List<string> UseProblems(ModuleDefinition module, IReadOnlySet<string> holders, IReadOnlySet<string> identityOnly)
    {
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in module.GetTypes())
        {
            var owner = Outermost(type);
            if (owner is Client or Credential)
                continue;

            var listed = holders.Contains(owner) || identityOnly.Contains(owner);
            if (!listed && (type.Fields.Any(f => Mentions(f.FieldType, Client)) || type.Methods.Any(m => Mentions(m.ReturnType, Client) || m.Parameters.Any(p => Mentions(p.ParameterType, Client)))))
                problems.Add($"{owner} holds or receives the Ontology writer's client");

            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                foreach (var used in method.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>())
                {
                    if (used.DeclaringType.FullName == Credential && used.Name != ".cctor")
                        problems.Add($"{Authored(method)} uses the Ontology writer's credential ({used.Name})");
                    var its = used.DeclaringType.FullName == Client;
                    if (!listed && (its || used is GenericInstanceMethod generic && generic.GenericArguments.Any(a => Mentions(a, Client))))
                        problems.Add($"{Authored(method)} uses the Ontology writer's client ({used.Name})");
                    if (its && identityOnly.Contains(owner) && !IdentityMembers.Contains(used.Name))
                        problems.Add($"{Authored(method)} calls {used.Name}; {owner} may only ask the client for its user id");
                }
            }
        }

        return [.. problems];
    }

    /// <summary>How the client <paramref name="name"/> could hand on its connection, or return a row by something other than its three reads.</summary>
    internal static List<string> ConnectionProblems(ModuleDefinition module, string name)
    {
        var client = module.GetTypes().Single(t => t.FullName == name);
        var problems = client.Interfaces.Select(i => i.InterfaceType.FullName).Where(i => i != "System.IDisposable").Select(i => $"it implements {i}").ToList();
        if (client.BaseType.FullName != "System.Object")
            problems.Add($"it derives from {client.BaseType.FullName}");

        static bool IsConnection(TypeReference type) => type.Name.StartsWith("IOrganizationService", StringComparison.Ordinal) || type.Name == "ServiceClient"
            || type is GenericInstanceType generic && generic.GenericArguments.Any(IsConnection);
        static bool IsRow(TypeReference type) => type.Name is "Entity" or "EntityCollection" or "Object" || type.Name.EndsWith("Response", StringComparison.Ordinal)
            || type is GenericInstanceType generic && generic.GenericArguments.Any(IsRow);

        problems.AddRange(client.Fields.Where(f => !f.IsPrivate).Select(f => $"its field {f.Name} is not private"));
        foreach (var method in client.Methods.Where(m => !m.IsPrivate))
        {
            if (IsConnection(method.ReturnType))
                problems.Add($"{method.Name} returns the connection");
            if (IsRow(method.ReturnType) && !ReadMembers.Contains(method.Name))
                problems.Add($"{method.Name} returns a row and is not one of the three reads");
        }

        problems.AddRange(client.Methods.Concat(client.NestedTypes.SelectMany(t => t.Methods)).Where(m => m.HasBody).Where(m => EveryColumn(m.Body.Instructions, orComputed: true))
            .Select(m => $"{Authored(m)} asks for every column, or for as many as its caller says"));
        problems.AddRange(client.Methods.Concat(client.NestedTypes.SelectMany(t => t.Methods)).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
            .Where(i => i.Operand is MethodReference { Name: "set_ReturnResponses" }
                && (i.Previous.Operand is MethodReference { DeclaringType.Name: "Nullable`1" } ? i.Previous.Previous : i.Previous).OpCode.Code != Code.Ldc_I4_0)
            .Select(_ => "a transaction returns its responses"));
        return problems;
    }

    /// <summary>Whether the code asks Dataverse for every column of a row: <c>new ColumnSet(true)</c> or <c>AllColumns = true</c>. With
    /// <paramref name="orComputed"/>, also when it does not say <c>false</c> in so many words.</summary>
    private static bool EveryColumn(IEnumerable<Instruction> code, bool orComputed) => code.Any(i =>
        i.Operand is MethodReference { DeclaringType.Name: nameof(ColumnSet) } made
        && (made.Name == "set_AllColumns" || made.Name == ".ctor" && made.Parameters.Count == 1 && made.Parameters[0].ParameterType.FullName == "System.Boolean")
        && (orComputed ? i.Previous.OpCode.Code != Code.Ldc_I4_0 : i.Previous.OpCode.Code == Code.Ldc_I4_1));

    [Fact(DisplayName = "Ontology writer and the base dates: only the listed types use the writer's client, and it keeps its connection to itself")]
    public void OnlyTheListedTypesUseTheClient()
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        var problems = UseProblems(bff, Holders, IdentityOnly).Concat(UseProblems(shared, Holders, IdentityOnly))
            .Concat(ConnectionProblems(bff, Client).Select(p => $"{Client}: {p}")).ToList();
        Assert.True(problems.Count == 0,
            "The Ontology writer's connection is used in a place this guard does not follow. List the type (Holders: it reads or writes; IdentityOnly: it asks for the id):\n  "
            + string.Join("\n  ", problems));

        // A listed type that no longer uses the client would bless a later one of its name.
        var unused = Holders.Concat(IdentityOnly).Except(UseProblems(bff, new HashSet<string>(), new HashSet<string>())
            .Where(p => p.Contains(" uses the Ontology writer's client", StringComparison.Ordinal)).Select(p => p[..p.IndexOf("::", StringComparison.Ordinal)])).ToList();
        Assert.True(unused.Count == 0, "Stale entries: " + string.Join(", ", unused));
    }

    [Fact(DisplayName = "Ontology writer and the base dates: no other server project signs in as the writer")]
    public void NoOtherServerProjectSignsInAsTheWriter()
    {
        var names = new[] { "OntologyWriterCredentialFactory", "OntologyWriterDataverseClient" };
        var found = SourceScan.ServerSourceFiles().Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), File: f))
            .Where(f => !f.Path.StartsWith("src/server/api/Sprk.Bff.Api/", StringComparison.Ordinal))
            .Where(f => SourceScan.CodeText(SourceScan.ReadLines(f.File)) is var code && names.Any(n => code.Contains(n, StringComparison.Ordinal))).Select(f => f.Path).ToList();
        Assert.True(found.Count == 0, "These files are outside the assemblies this guard follows:\n  " + string.Join("\n  ", found));
    }

    // ── 2. What comes back ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The places that read a row on the connection, against <paramref name="reads"/>: unlisted, stale, of another table, or with every column.</summary>
    internal static List<string> ReadProblems(ModuleDefinition module, IReadOnlyDictionary<string, string> reads)
    {
        var problems = new List<string>();
        var found = Bodies([module]).Where(m => !m.Key.StartsWith(Client + "::", StringComparison.Ordinal)
            && CodeOf(m).Any(i => i.Operand is MethodReference { DeclaringType.FullName: Client } read && ReadMembers.Contains(read.Name))).ToList();
        foreach (var place in found)
        {
            if (!reads.TryGetValue(place.Key, out var table))
            {
                problems.Add($"{place.Key} reads a row and is not listed");
                continue;
            }

            var texts = CodeOf(place).Select(i => i.Operand).OfType<string>().ToList();
            if (!texts.Contains(table, StringComparer.Ordinal))
                problems.Add($"{place.Key} does not name its table {table}");
            if (texts.Any(t => IpTable.IsMatch(t)))
                problems.Add($"{place.Key} names an IP table or column");
            if (EveryColumn(CodeOf(place), orComputed: true))
                problems.Add($"{place.Key} asks for every column");
        }

        problems.AddRange(reads.Keys.Except(found.Select(m => m.Key)).Select(stale => $"{stale} is listed and reads nothing"));
        return problems;
    }

    [Fact(DisplayName = "Ontology writer and the base dates: every read on the writer's connection is listed with its table, and none asks for every column")]
    public void EveryReadIsListed()
    {
        using var bff = Module(typeof(Program));
        var problems = ReadProblems(bff, Reads);
        Assert.True(problems.Count == 0, "A read on the Ontology writer's connection (Reads):\n  " + string.Join("\n  ", problems));
    }

    // ── 3. No reader of the dates ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The shared rules and reads of the dates, and the shared lists that hold them, by name, so that a name that moves away from its column
    /// still counts.</summary>
    private static bool IsSharedReader(MethodReference method) =>
        method.DeclaringType.Name is nameof(IpBaseDateRequiredCheck) or nameof(IpBaseDateMap) || IsOfTheParentReader(method)
        || method.DeclaringType.Name == nameof(IpFilingTypeReader) && method.Name == nameof(IpFilingTypeReader.ReadParentRightAsync);

    /// <summary>A member of the type that defines and reads what a right is filed under, or of the rule over it, which hands its columns on.</summary>
    private static bool IsOfTheParentReader(MethodReference method) =>
        Outermost(method.DeclaringType) is var type && (type == typeof(IpRightParents).FullName || type == typeof(OrdinaryIpRightChain).FullName);

    /// <summary>The calls that lead from the types on <paramref name="holders"/> to a method that names a date or belongs to a shared rule that reads one,
    /// each as the way there. A closure, an async body and a method handed on as a delegate count as called where they are named; a static list counts
    /// where it is read, when its type fills it with a date.</summary>
    internal static List<string> PathsToTheDates(IReadOnlyList<ModuleDefinition> modules, IReadOnlySet<string> holders, IReadOnlySet<string>? parentMaps = null)
    {
        var bodies = Bodies(modules);
        bool IsAParentMap(string initializer) => (parentMaps ?? ParentMaps).Contains(initializer[..^"::.cctor".Length]);
        bool InAParentMap(string initializer, string text) => text == IpClassification.ParentColumn && IsAParentMap(initializer);
        var listTypes = bodies.Where(m => m.Key.EndsWith("::.cctor", StringComparison.Ordinal))
            .Where(m => CodeOf(m).Any(i => i.Operand is string text && Dates.IsMatch(text) && !InAParentMap(m.Key, text)
                || i.Operand is MethodReference { DeclaringType.Name: nameof(IpBaseDateMap) }
                || i.Operand is MethodReference used && IsOfTheParentReader(used) && !IsAParentMap(m.Key)))
            .Select(m => m.Key[..^"::.cctor".Length]).ToHashSet(StringComparer.Ordinal);

        bool Names(Instruction i) => i.Operand switch
        {
            string text => Dates.IsMatch(text),
            FieldReference field => i.OpCode.Code is Code.Ldsfld or Code.Ldsflda && listTypes.Contains(Outermost(field.DeclaringType))
                && !field.Name.StartsWith('<') && !field.DeclaringType.Name.StartsWith('<'),
            MethodReference method => IsSharedReader(method),
            _ => false,
        };

        var from = bodies.Select(m => m.Key).Where(m => holders.Contains(m[..m.IndexOf("::", StringComparison.Ordinal)])).ToDictionary(m => m, _ => "", StringComparer.Ordinal);
        var open = new Queue<string>(from.Keys);
        var paths = new List<string>();
        while (open.TryDequeue(out var method))
        {
            var code = CodeOf(bodies[method]).ToList();
            if (code.Any(Names))
            {
                var way = new List<string>();
                for (var step = method; step.Length > 0; step = from[step])
                    way.Insert(0, step);
                paths.Add(string.Join(" -> ", way));
            }

            foreach (var called in code.Select(i => i.Operand).OfType<MethodReference>().Select(Named))
            {
                if (bodies.Contains(called) && from.TryAdd(called, method))
                    open.Enqueue(called);
            }
        }

        return paths;
    }

    [Fact(DisplayName = "Ontology writer and the base dates: no call from the writer's code leads to a reader of them")]
    public void NoCallLeadsToAReaderOfTheDates()
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        using var library = Module(typeof(IpRenewalHistorySource)); // code the BFF uses from the library
        ModuleDefinition[] modules = [bff, shared, library];
        Assert.Contains(modules.SelectMany(m => m.GetTypes()), t => t.FullName == typeof(IpRenewalHistorySource).FullName);
        Assert.All(Holders, holder => Assert.Contains(modules.SelectMany(m => m.GetTypes()), t => t.FullName == holder));

        var paths = PathsToTheDates(modules, Holders);
        Assert.True(paths.Count == 0,
            "The Ontology writer's code reaches a reader of a right's base dates, filing type or parent. Give it Read on the columns in its own profile, and take it back into the questions of "
            + "Set-IpFieldSecurity.ps1 -Verify, with uac-r2's agreement:\n  " + string.Join("\n  ", paths));
    }

    [Fact(DisplayName = "Ontology writer and the parent: the two maps of a record's parents do not have the writer's client, and only they are let through")]
    public void TheParentMapsAreKeptApart()
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        Assert.Empty(ParentMaps.Intersect(Holders.Concat(IdentityOnly)));

        // Must fire: each map without its entry, from the writer's types; an entry that is no longer needed fails here, too.
        foreach (var map in ParentMaps)
            Assert.NotEmpty(PathsToTheDates([bff, shared], Holders, ParentMaps.Where(m => m != map).ToHashSet(StringComparer.Ordinal)));

        // Must fire: a list with a date, also when its type is let through for the parent.
        using var module = Module(typeof(OntologyWriterDateFixtures));
        Assert.Contains($"{Here}{nameof(OntologyWriterDateFixtures)}::{nameof(OntologyWriterDateFixtures.UsesItsOwnList)}",
            PathsToTheDates([module, shared], One(nameof(OntologyWriterDateFixtures)), One(nameof(OntologyWriterDateListFixture))));
    }

    [Theory(DisplayName = "Ontology writer and the base dates, controls (must fire): the server's own readers of the dates are found")]
    [InlineData(typeof(IpBaseDateChange))]
    [InlineData(typeof(IpBaseDateRule))]
    [InlineData(typeof(IpInternationalFilingDateRule))]
    public void TheServersOwnReaders_Fire(Type reader)
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        Assert.NotEmpty(PathsToTheDates([bff, shared], new HashSet<string>(StringComparer.Ordinal) { reader.FullName! }));
    }

    // ── 4. No write ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Ontology writer and the base dates: its one update of a right carries neither")]
    public void TheUpdateOfARightCarriesNeitherDate()
    {
        Assert.NotEmpty(IpStageChange.NonRoutineCloseColumns);
        Assert.Empty(IpStageChange.NonRoutineCloseColumns.Intersect(IpBaseDateMap.BaseDateColumns, StringComparer.OrdinalIgnoreCase));
        foreach (var column in IpBaseDateMap.BaseDateColumns)
            Assert.Equal([column], DecisionRecordWriter.IpCloseStrayAttributes(new Entity("sprk_ipright", Guid.NewGuid()) { [column] = DateTime.UtcNow }));
    }

    [Fact(DisplayName = "Ontology writer, the filing type and the parent: its one update of a right carries neither")]
    public void TheUpdateOfARightCarriesNeitherTypeNorParent()
    {
        Assert.Equal("sprk_filingtypeid, sprk_parentrightid", string.Join(", ", TypeAndParent));
        Assert.Empty(IpStageChange.NonRoutineCloseColumns.Intersect(TypeAndParent, StringComparer.OrdinalIgnoreCase));
        foreach (var column in TypeAndParent)
            Assert.Equal([column], DecisionRecordWriter.IpCloseStrayAttributes(new Entity("sprk_ipright", Guid.NewGuid()) { [column] = new EntityReference("sprk_x", Guid.NewGuid()) }));
    }

    // The questions about every application that reads a right leave the Ontology writer out because of this fact. If a read of sprk_ipright is ever added to
    // Reads for the writer's connection, that exclusion ends and goes back to unified-access-control-r2 for a decision.
    [Fact(DisplayName = "Ontology writer and a right's family: its connection reads no right, and its one update of a right carries neither the family nor its stamp")]
    public void TheWritersConnectionUsesNeitherTheFamilyNorItsStamp()
    {
        string[] family = [IpNumbering.FamilyColumn, IpFamilyInvariant.StampColumn];
        Assert.Equal("sprk_familyid, sprk_regardingipfamily", string.Join(", ", family));
        Assert.Equal(["sprk_decisionrecord", Signal], Reads.Values.Distinct().Order(StringComparer.Ordinal)); // EveryReadIsListed proves the list
        Assert.Empty(IpStageChange.NonRoutineCloseColumns.Intersect(family, StringComparer.OrdinalIgnoreCase));
        foreach (var column in family)
            Assert.Equal([column], DecisionRecordWriter.IpCloseStrayAttributes(new Entity("sprk_ipright", Guid.NewGuid()) { [column] = new EntityReference("sprk_x", Guid.NewGuid()) }));
    }

    // ── Controls ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private const string Here = "Spaarke.ArchTests.";

    private static HashSet<string> One(string fixture) => new(StringComparer.Ordinal) { Here + fixture };

    [Theory(DisplayName = "Ontology writer and the base dates, controls (must fire): a type that is not listed, one that takes the client from the container, and one that takes the credential")]
    [InlineData(nameof(OntologyWriterUnlistedFixture), "holds or receives the Ontology writer's client")]
    [InlineData(nameof(OntologyWriterResolvingFixture), "uses the Ontology writer's client (GetRequiredService)")]
    [InlineData(nameof(OntologyWriterCredentialFixture), "uses the Ontology writer's credential (Create)")]
    public void AnUnlistedUse_Fires(string fixture, string expected)
    {
        using var module = Module(typeof(OntologyWriterUnlistedFixture));
        Assert.Contains(UseProblems(module, new HashSet<string>(), new HashSet<string>()), p => p.StartsWith(Here + fixture, StringComparison.Ordinal) && p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Ontology writer and the base dates, controls: a type listed for the id fires when it reads, and does not when it asks for the id")]
    public void AnIdentityOnlyUse_Controls()
    {
        using var module = Module(typeof(OntologyWriterUnlistedFixture));
        Assert.Contains(UseProblems(module, new HashSet<string>(), One(nameof(OntologyWriterUnlistedFixture))), p => p.Contains("may only ask the client for its user id", StringComparison.Ordinal));
        Assert.DoesNotContain(UseProblems(module, new HashSet<string>(), One(nameof(OntologyWriterIdFixture))), p => p.StartsWith(Here + nameof(OntologyWriterIdFixture), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Ontology writer and the base dates, controls: a client that hands on its connection, returns a written row or asks for every column fires")]
    public void AClientThatHandsOnItsConnection_Fires()
    {
        using var module = Module(typeof(OntologyWriterOpenClientFixture));
        var problems = ConnectionProblems(module, Here + nameof(OntologyWriterOpenClientFixture));
        foreach (var expected in new[] { "it implements ", "Connection returns the connection", "CreateAndReturnAsync returns a row", "RetrieveAsync asks for every column", "a transaction returns its responses" })
            Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
        Assert.Empty(ConnectionProblems(module, Here + nameof(OntologyWriterClosedClientFixture)));
    }

    [Theory(DisplayName = "Ontology writer and the base dates, controls: a read that is not listed, of a right, joined to a right or with every column fires; one of a Signal does not")]
    [InlineData(nameof(OntologyWriterReadFixture.Right), "names an IP table")]
    [InlineData(nameof(OntologyWriterReadFixture.Joined), "names an IP table")]
    [InlineData(nameof(OntologyWriterReadFixture.EveryColumn), "asks for every column")]
    [InlineData(nameof(OntologyWriterReadFixture.AnyTable), "does not name its table")]
    [InlineData(nameof(OntologyWriterReadFixture.ASignal), null)]
    public void AReadOfARight_Fires(string method, string? expected)
    {
        using var module = Module(typeof(OntologyWriterReadFixture));
        var place = $"{Here}{nameof(OntologyWriterReadFixture)}::{method}";
        Assert.Contains($"{place} reads a row and is not listed", ReadProblems(module, new Dictionary<string, string>()));
        var problems = ReadProblems(module, new Dictionary<string, string> { [place] = Signal }).Where(p => p.StartsWith(place + " ", StringComparison.Ordinal)).ToList();
        if (expected is null)
            Assert.Empty(problems);
        else
            Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Ontology writer and the base dates, controls: the column, a shared list, a list of its own, the shared check and the shared read fire, also through another type; other dates do not")]
    [InlineData(nameof(OntologyWriterDateFixtures.NamesTheColumn), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.NamesItInASelect), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesTheSharedList), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesItsOwnList), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.RunsTheSharedCheck), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.RunsTheSharedRead), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.AsksAnotherType), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.HandsItOn), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.NamesTheFilingType), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.NamesTheParentInASelect), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.BindsTheParent), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesTheSharedParentLookups), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesTheColumnsOfTheChain), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesAListMadeFromTheParentLookups), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.UsesAListMadeFromTheColumnsOfTheChain), true)]
    [InlineData(nameof(OntologyWriterDateFixtures.NamesAnotherLookup), false)]
    [InlineData(nameof(OntologyWriterDateFixtures.ReadsOtherDates), false)]
    [InlineData(nameof(OntologyWriterDateFixtures.RunsAnotherSharedRead), false)]
    public void AReaderOfTheDates_Fires(string fixture, bool fires)
    {
        using var module = Module(typeof(OntologyWriterDateFixtures));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        var method = $"{Here}{nameof(OntologyWriterDateFixtures)}::{fixture}";
        var bodies = Bodies([module]);
        Assert.True(bodies.Contains(method));
        var paths = PathsToTheDates([module, shared], One(nameof(OntologyWriterDateFixtures))).Where(p => p == method || p.StartsWith(method + " -> ", StringComparison.Ordinal));
        Assert.Equal(fires, paths.Any());
    }
}

// CONTROL FIXTURES for OntologyWriterBaseDateGuardTests: never called. The guard scans the server's assemblies, so they are not themselves violations.

/// <summary>MUST FIRE: a type that is not listed receives the client and reads with it.</summary>
internal static class OntologyWriterUnlistedFixture
{
    internal static Task<Entity> Read(OntologyWriterDataverseClient writer, Guid id) => writer.RetrieveAsync("sprk_signal", id, ["sprk_name"]);
}

/// <summary>MUST FIRE: the client taken from the container.</summary>
internal static class OntologyWriterResolvingFixture
{
    internal static object Take(IServiceProvider services) => services.GetRequiredService<OntologyWriterDataverseClient>();
}

/// <summary>MUST FIRE: the writer's credential, for a connection of its own.</summary>
internal static class OntologyWriterCredentialFixture
{
    internal static object Take(IConfiguration configuration) => OntologyWriterCredentialFactory.Create(configuration);
}

/// <summary>MUST NOT FIRE as a type listed for the id.</summary>
internal static class OntologyWriterIdFixture
{
    internal static Task<Guid> Ask(OntologyWriterDataverseClient writer, CancellationToken ct) => writer.GetWriterUserIdAsync(ct);
}

/// <summary>MUST FIRE: gives its connection away in three ways, and reads every column.</summary>
internal sealed class OntologyWriterOpenClientFixture(IOrganizationServiceAsync2 connection) : IEquatable<string>
{
    internal IOrganizationServiceAsync2 Connection() => connection;

    internal Task<Entity> CreateAndReturnAsync(Entity row, CancellationToken ct) => connection.CreateAndReturnAsync(row, ct);

    internal Task<Entity> RetrieveAsync(string table, Guid id, bool everyColumn) => connection.RetrieveAsync(table, id, new ColumnSet(everyColumn));

    internal Task WriteAsync(CancellationToken ct) => connection.ExecuteAsync(new ExecuteTransactionRequest { Requests = [], ReturnResponses = true }, ct);

    public bool Equals(string? other) => false;
}

/// <summary>MUST NOT FIRE: a read with the caller's columns, and a transaction without responses.</summary>
internal sealed class OntologyWriterClosedClientFixture(IOrganizationServiceAsync2 connection) : IDisposable
{
    internal Task<Entity> RetrieveAsync(string table, Guid id, string[] columns) =>
        connection.RetrieveAsync(table, id, columns.Length > 0 ? new ColumnSet(columns) : new ColumnSet(false));

    internal Task WriteAsync(CancellationToken ct) => connection.ExecuteAsync(new ExecuteTransactionRequest { Requests = [], ReturnResponses = false }, ct);

    public void Dispose()
    {
    }
}

/// <summary>MUST FIRE, except <see cref="ASignal"/>.</summary>
internal static class OntologyWriterReadFixture
{
    internal static async Task<Entity> Right(OntologyWriterDataverseClient writer, Guid id)
    {
        await Task.Yield();
        return await writer.RetrieveAsync("sprk_ipright", id, ["sprk_name"]);
    }

    internal static Task<EntityCollection> Joined(OntologyWriterDataverseClient writer)
    {
        var query = new QueryExpression("sprk_signal") { ColumnSet = new ColumnSet("sprk_name") };
        query.AddLink("sprk_ipright", "sprk_corerecordid", "sprk_iprightid").Columns = new ColumnSet("sprk_name");
        return writer.RetrieveMultipleAsync(query);
    }

    internal static Task<EntityCollection> EveryColumn(OntologyWriterDataverseClient writer) =>
        writer.RetrieveMultipleAsync(new QueryExpression("sprk_signal") { ColumnSet = new ColumnSet(true) });

    internal static Task<Entity> AnyTable(OntologyWriterDataverseClient writer, string table, Guid id) => writer.RetrieveAsync(table, id, ["sprk_name"]);

    internal static Task<Entity> ASignal(OntologyWriterDataverseClient writer, Guid id) => writer.RetrieveAsync("sprk_signal", id, ["sprk_name"]);
}

/// <summary>MUST FIRE, except the last three.</summary>
internal static class OntologyWriterDateFixtures
{
    internal static DateTime? NamesTheColumn(Entity right) => right.GetAttributeValue<DateTime?>("sprk_filingdate");

    internal static string NamesItInASelect(Guid id) => $"sprk_iprights({id})?$select=sprk_name,sprk_nationalphaseentrydate";

    internal static ColumnSet UsesTheSharedList() => new([.. IpBaseDateMap.BaseDateColumns]);

    internal static ColumnSet UsesItsOwnList() => new(OntologyWriterDateListFixture.Columns);

    internal static ColumnSet UsesTheSharedParentLookups() => new([.. IpRightParents.FilingLookups.Select(l => l.Column)]);

    internal static ColumnSet UsesTheColumnsOfTheChain() => new([.. OrdinaryIpRightChain.Columns]);

    internal static ColumnSet UsesAListMadeFromTheParentLookups() => new(OntologyWriterParentListFixture.Columns);

    internal static ColumnSet UsesAListMadeFromTheColumnsOfTheChain() => new(OntologyWriterChainListFixture.Columns);

    internal static object RunsTheSharedCheck() => IpBaseDateRequiredCheck.Instance;

    internal static async Task<bool> RunsTheSharedRead(IpRecordLookup read, Guid id, CancellationToken ct)
    {
        await Task.Yield();
        return (await IpFilingTypeReader.ReadParentRightAsync(read, id, null, ct)).State == IpRecordReadState.Read;
    }

    internal static bool AsksAnotherType(Entity right) => OntologyWriterDateReaderFixture.HasDate(right);

    internal static bool HandsItOn(IEnumerable<Entity> rights) => rights.Any(OntologyWriterDateReaderFixture.HasEntryDate);

    internal static EntityReference? NamesTheFilingType(Entity right) => right.GetAttributeValue<EntityReference>("sprk_filingtypeid");

    internal static string NamesTheParentInASelect(Guid id) => $"sprk_iprights({id})?$select=sprk_name,_sprk_parentrightid_value";

    internal static Dictionary<string, object> BindsTheParent(Guid id) => new() { ["sprk_ParentRightId@odata.bind"] = $"/sprk_iprights({id})" };

    internal static string NamesAnotherLookup(Guid id) => $"sprk_iprights({id})?$select=_sprk_filingtypeid2_value,_sprk_officeid_value,sprk_parentrightidname";

    internal static DateTime? ReadsOtherDates(Entity right) => right.GetAttributeValue<DateTime?>("sprk_grantdate") ?? right.GetAttributeValue<DateTime?>("sprk_targetfilingdate");

    internal static async Task<bool> RunsAnotherSharedRead(IpRecordLookup read, Guid id, CancellationToken ct) =>
        (await IpFilingTypeReader.ReadFilingTypeCodeAsync(read, id, ct)).State == IpRecordReadState.Read;
}

/// <summary>A static list that holds a date.</summary>
internal static class OntologyWriterDateListFixture
{
    internal static readonly string[] Columns = ["sprk_name", "sprk_filingdate"];
}

/// <summary>Another type that reads a date.</summary>
internal static class OntologyWriterDateReaderFixture
{
    internal static bool HasDate(Entity right) => right.Contains("sprk_filingdate");

    internal static bool HasEntryDate(Entity right) => right.Contains("sprk_nationalphaseentrydate");
}

/// <summary>MUST FIRE where it is read: a static list that takes the parent from the shared definition and does not name it.</summary>
internal static class OntologyWriterParentListFixture
{
    internal static readonly string[] Columns = [.. IpRightParents.FilingLookups.Select(l => l.Column)];
}

/// <summary>MUST FIRE where it is read: a static list that takes the parent from the columns of the chain.</summary>
internal static class OntologyWriterChainListFixture
{
    internal static readonly string[] Columns = [.. OrdinaryIpRightChain.Columns];
}
