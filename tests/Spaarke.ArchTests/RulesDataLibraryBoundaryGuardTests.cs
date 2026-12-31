using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: what the library <c>Spaarke.Rules.Data</c> may be given and what it may reach. It reads as the application and
/// asks nothing as a person, so a caller decides who may ask before it calls in, and hands no person over.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>No person comes in.</b> No member takes, returns or holds a type that stands for a caller (<see cref="CallerTypes"/>), and no parameter with a
/// <see cref="Guid"/> is named like a person unless it is listed with what it is (<see cref="PersonLikeIds"/>). <b>The second rule goes by the parameter's
/// name.</b></item>
/// <item><b>Every delegate is listed</b> (<see cref="Delegates"/>): a function a caller hands in runs the caller's code inside the library, so each one is named
/// with what it is for.</item>
/// <item>For both lists a property with a <c>set</c> or an <c>init</c> and a field that is not private count like a parameter
/// (<see cref="RulesDataLibrary.SettableMembers"/>); a positional property is listed once, as the parameter of its constructor.</item>
/// <item><b>Who checks every right's reinstatement records is listed</b> (<see cref="EveryRecordCallers"/>): each caller that names
/// <c>IpReinstatementReader.EveryRecord</c>, with its condition and its reason. <b>Known limit.</b> A function of the caller's own that returns every right is not seen.</item>
/// <item><b>It reaches no BFF, no AI, no Graph and no ASP.NET Core</b>, directly or through what it references (ADR-052).</item>
/// </list>
/// <para>Enforced by: this guard (CI and the Stop hook), with must-fire controls (a class that takes, holds and returns each, a new delegate and a new id of a
/// person as a parameter, an <c>init</c> property, a <c>set</c> property and a field, a chain that reaches each family) and must-not-fire controls (a class that takes none of them, the real library).</para>
/// <para><b>Maintenance.</b> A new delegate, or a new parameter, property or field that names a person, gets an entry with its reason, reviewed by the access owner (uac-r2). An
/// entry whose member is gone is removed (the lists are exact). ADR-052, ADR-028.</para>
/// </remarks>
public sealed class RulesDataLibraryBoundaryGuardTests
{
    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>The types that stand for the person who asks, or for the request they ask in; by name, so one of the BFF's counts too.</summary>
    private static readonly HashSet<string> CallerTypes = new(StringComparer.Ordinal)
    {
        "FactCaller", nameof(ClaimsPrincipal), nameof(ClaimsIdentity), "Claim", "IPrincipal", "IIdentity",
        nameof(HttpContext), nameof(HttpRequest), nameof(IHttpContextAccessor),
    };

    /// <summary>Every delegate a caller can hand in ("Type.Method(parameter)", "Type.Member") and what it is for. Exact: a new one fails, one that is gone fails.</summary>
    private static readonly IReadOnlyDictionary<string, string> Delegates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ApplicationRecordIdentities..ctor(ontologyWriter)"] = "the identity that writes Decision Records, asked for only when a row needs it",
        ["ApplicationDecisionRecord.CheckAsync(ontologyWriter)"] = "the same identity, handed on",
        ["ApplicationDecisionRecord.CheckAsync(acceptedCreator)"] = "which application identity may have created the record",
        ["ApplicationDecisionRecord.KnownAsync(identity)"] = "one of those identities, asked for once",
        ["IpReinstatementReader..ctor(writerIdentity)"] = "the identity that writes Decision Records (DecisionRecordUpdateGuardTests pins what the BFF hands in)",
        ["IpReinstatementReader.ReadAsync(mayCheck)"] = "the caller's own answer to which rights' records may be checked, asked before a record is read by its id",
        ["IpReinstatementRecord.ReadAsync(writerIdentity)"] = "the identity that writes Decision Records",
        ["IpRenewalHistory.LastPaid(paidOn)"] = "which date of the caller's row says when it was paid",
    };

    private const string Services = "src/server/api/Sprk.Bff.Api/Services/";
    private const string Always = "IpReinstatementReader.EveryRecord";

    /// <summary>Every place that asks for every right's records ("file: what it passes") and why. Exact: a new one fails. A read whose answer goes to a person
    /// passes the answer to what that person may read instead.</summary>
    private static readonly IReadOnlyDictionary<string, string> EveryRecordCallers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Services + "Ip/IpFactSource.cs: reader is null ? " + Always] = "a read as the background system: an engine run, or the engine's check of a held item that a person confirms, which hands on a code; with a reader the question is asked",
        [Services + "Ip/IpClosedByMistakeReader.cs: " + Always] = "takes the skip limit of each right, no record",
        [Services + "Ip/Renewals/IpRenewalDecisionWriter.cs: " + Always] = "W5's judgement of what may be written; hands on a code or the skip limit, no record",
        // A caller of IpRenewalPeriodWriter.WouldCreateAsync (none today) makes this reason untrue: that change corrects it, and uac-r2 reviews it.
        [Services + "Ip/Renewals/IpRenewalPeriodWriter.cs: " + Always] = "W3, in the background evaluation only (a person's commit with a renewal part is refused): judges what may be written; hands on a code",
        [Services + "Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs: " + Always] = "the engine's judgement of what may be written, in a background run and for a person's action; hands on a code, the period's state or a comparison, no record",
    };

    /// <summary>"file: argument" of every use of the choice in <paramref name="code"/> (path → comment-free code): the text from the comma before it, spaces made one.</summary>
    private static List<string> EveryRecordUses(IReadOnlyDictionary<string, string> code) =>
        code.SelectMany(f => Regex.Matches(f.Value, @"\bEveryRecord\b", RegexOptions.CultureInvariant).Select(m =>
            $"{f.Key}: {Regex.Replace(f.Value[(f.Value.LastIndexOf(',', m.Index) + 1)..(m.Index + m.Length)], @"\s+", " ", RegexOptions.CultureInvariant).Trim()}"))
            .Order(StringComparer.Ordinal).ToList();

    private static List<string> EveryRecordCallerTypes(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(IpReinstatementReader) && r.Target.Name == nameof(IpReinstatementReader.EveryRecord))
            .Select(r => IlCallScan.Outermost(r.Caller).Name).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>Every parameter, settable property and field with an id that is named like a person, and what it is: an identity a stored row is compared with, or a value of a stored row.
    /// None is the person who asks.</summary>
    private static readonly IReadOnlyDictionary<string, string> PersonLikeIds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ApplicationRecordIdentities..ctor(ontologyWriter)"] = "a delegate (Delegates)",
        ["ApplicationDecisionRecord.CheckAsync(ontologyWriter)"] = "a delegate (Delegates)",
        ["ApplicationDecisionRecord.CheckAsync(acceptedCreator)"] = "a delegate (Delegates)",
        ["ApplicationDecisionRecord.KnownAsync(identity)"] = "a delegate (Delegates)",
        ["IpReinstatementReader..ctor(writerIdentity)"] = "a delegate (Delegates)",
        ["IpReinstatementRecord.ReadAsync(writerIdentity)"] = "a delegate (Delegates)",
        ["ApplicationDecisionRecord.ChangedByTheBffAsync(changer)"] = "the last writer a stored record names",
        ["IpFactAssembly.JudgeHistories(me)"] = "the application's own identity, handed on to IpRenewalHistory.Judge",
        ["IpFactAssembly.JudgeHistories(creators)"] = "what each creator of the rows is, handed on to IpRenewalHistory.Judge",
        ["IpRenewalHistory.Judge(me)"] = "the application's own identity, which a row's creator is compared with",
        ["IpRenewalHistory.Judge(creators)"] = "what each creator of the rows is",
        ["IpRenewalHistory.KindOf(me)"] = "the application's own identity",
        ["IpRenewalHistory.KindOf(creators)"] = "what each creator of the rows is",
        ["IpRenewalHistory.CountedPeriod(me)"] = "the application's own identity",
        ["IpRenewalHistory.PeriodAtItsId(me)"] = "the application's own identity",
        ["IpRenewalHistory.KindOfUser(user)"] = "a creator a stored row names",
        ["IpRenewalHistory.KindOfUser(me)"] = "the application's own identity",
        ["IpRenewalHistory.KindOfUser(creators)"] = "what each creator of the rows is",
        ["IpRenewalHistorySource.CreatorKindsAsync(me)"] = "the application's own identity",
        ["IpRenewalHistorySource.UserKindAsync(user)"] = "a creator a stored row names",
        ["WriterCreatedRecord.AddConditions(writerUserId)"] = "the identity that writes Decision Records",
        ["WriterCreatedRecord.FetchXmlFilter(writerUserId)"] = "the same",
        ["WriterCreatedRecord.Allowed(writerUserId)"] = "the same",
        ["IpFactRight.ApprovedByUserId"] = "a value of a stored right",
        ["IpFactRight.ApprovedByContactId"] = "a value of a stored right",
        ["IpFactRenewal.CreatedBy"] = "the creator a stored row names",
        ["IpFactRenewal.CreatedOnBehalfBy"] = "the on-behalf-of user a stored row names",
        ["OwnershipRow..ctor(ContactId)"] = "a value of a stored ownership row",
        ["Trusted..ctor(ConfirmedBy)"] = "a value of a stored Decision Record",
    };

    /// <summary>A name that says "a person or an identity", at a word of the name.</summary>
    private static readonly Regex PersonLike = new(
        @"(?:^|(?<=[a-z_]))(?:[Mm]e|[Uu]sers?|[Uu]pn|[Oo]id|[Cc]allers?|[Pp]ersons?|[Pp]eople|[Rr]equest(?:e|o)rs?|[Aa]sker|[Aa]ctors?|[Pp]rincipals?|[Cc]ontacts?|[Cc]hangers?|[Ww]riters?|[Cc]reators?|[Ii]dentit(?:y|ies)|[Mm]embers?|[Ii]mpersonat\w*|By)(?=$|[A-Z_])",
        RegexOptions.CultureInvariant);

    private static readonly string[] BannedFamilies =
    [
        "Sprk", "Microsoft.AspNetCore", "Microsoft.Graph", "Microsoft.SemanticKernel", "Microsoft.Extensions.AI", "Microsoft.Agents", "ModelContextProtocol",
        "OpenAI", "Azure.AI", "Azure.Search",
    ];

    private static bool IsBannedReference(string name) =>
        BannedFamilies.Any(f => name.StartsWith(f, StringComparison.Ordinal) && (name.Length == f.Length || name[f.Length] == '.'));

    // ── What comes in ──────────────────────────────────────────────────────────────────────

    /// <summary>What a caller can hand in: every parameter, settable property and field. The compiler's own members (a closure, a property's setter) stand beside the
    /// member they belong to, and an <c>out</c> parameter brings nothing in.</summary>
    private static IEnumerable<(string Name, string Named, Type Type)> WaysIn(IReadOnlyList<Type> types) =>
        types.Where(t => !t.FullName!.Contains('<', StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared))
                .Where(m => !m.Name.Contains('<', StringComparison.Ordinal) && !m.Name.StartsWith("set_", StringComparison.Ordinal))
                .SelectMany(m => m.GetParameters().Where(p => !p.IsOut).Select(p => ($"{ShortName(t)}.{m.Name}({p.Name})", p.Name!, p.ParameterType))))
            .Concat(RulesDataLibrary.SettableMembers(types));

    private static string ShortName(Type type) => type.Name.Split('`')[0];

    /// <summary><paramref name="type"/> and every type it is made of: element types and type arguments, at any depth.</summary>
    private static IEnumerable<Type> MadeOf(Type type) =>
        new[] { type }
            .Concat(type.HasElementType ? MadeOf(type.GetElementType()!) : [])
            .Concat(type.IsGenericType ? type.GetGenericArguments().SelectMany(MadeOf) : []);

    private static List<string> CallerProblems(IEnumerable<Type> types)
    {
        var all = types.ToList();
        bool IsCaller(Type type) => MadeOf(type).Any(t => CallerTypes.Contains(ShortName(t)) || t.GetInterfaces().Any(i => CallerTypes.Contains(i.Name)));
        return all.SelectMany(t => t.GetFields(Declared).Where(f => IsCaller(f.FieldType)).Select(f => $"{ShortName(t)}.{f.Name} holds {f.FieldType.Name}"))
            .Concat(all.SelectMany(t => t.GetMethods(Declared).Where(m => IsCaller(m.ReturnType)).Select(m => $"{ShortName(t)}.{m.Name} returns {m.ReturnType.Name}")))
            .Concat(all.SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared))
                .SelectMany(m => m.GetParameters().Where(p => IsCaller(p.ParameterType)).Select(p => $"{ShortName(t)}.{m.Name} takes {p.ParameterType.Name}"))))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    private static List<string> DelegatesOf(IReadOnlyList<Type> types) =>
        WaysIn(types).Where(p => MadeOf(p.Type).Any(t => typeof(Delegate).IsAssignableFrom(t)))
            .Select(p => p.Name).Distinct().Order(StringComparer.Ordinal).ToList();

    private static List<string> PersonLikeIdsOf(IReadOnlyList<Type> types) =>
        WaysIn(types).Where(p => MadeOf(p.Type).Any(t => t == typeof(Guid)) && PersonLike.IsMatch(p.Named))
            .Select(p => p.Name).Distinct().Order(StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "414c: no member of Spaarke.Rules.Data takes, returns or holds a caller, a principal or a request")]
    public void NoCallerComesIn() => Assert.Empty(CallerProblems(RulesDataLibrary.Types));

    [Fact(DisplayName = "414c: every delegate that Spaarke.Rules.Data takes, as a parameter, a property or a field, is listed with what it is for")]
    public void EveryDelegate_IsListed() => Assert.Equal(Delegates.Keys.Order(StringComparer.Ordinal), DelegatesOf(RulesDataLibrary.Types));

    [Fact(DisplayName = "414c: every caller that has all reinstatement records checked is listed with its condition and its reason")]
    public void EveryRecord_HasListedCallersOnly()
    {
        var code = SourceScan.ServerSourceFiles().Where(f => !RulesDataLibrary.IsSource(f))
            .ToDictionary(f => SourceScan.Relative(f).Replace('\\', '/'), f => SourceScan.CodeText(SourceScan.ReadLines(f)), StringComparer.Ordinal);
        Assert.Equal(EveryRecordCallers.Keys.Order(StringComparer.Ordinal), EveryRecordUses(code));
        Assert.All(EveryRecordCallers, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));

        // The compiled code knows no other caller, inside the library either.
        Assert.Equal(EveryRecordCallers.Keys.Select(k => Path.GetFileNameWithoutExtension(k.Split(':')[0])).Order(StringComparer.Ordinal),
            EveryRecordCallerTypes(typeof(Program).Assembly.GetTypes().Concat(RulesDataLibrary.Types)));
    }

    [Fact(DisplayName = "414c control: a sixth caller, a second use and a dropped condition fire, also in compiled code; a comment and a filter of the caller's own do not")]
    public void EveryRecord_Controls()
    {
        static List<string> Of(string file, string code) =>
            EveryRecordUses(new Dictionary<string, string>(StringComparer.Ordinal) { [Services + file] = SourceScan.CodeText(code.Split('\n')) });

        var added = Assert.Single(Of("Ip/NewReader.cs", "await reader.ReadAsync([right], ids,\n    IpReinstatementReader.EveryRecord, ct);"));
        Assert.Equal(Services + "Ip/NewReader.cs: " + Always, added);
        Assert.False(EveryRecordCallers.ContainsKey(added));
        Assert.False(EveryRecordCallers.ContainsKey(Assert.Single(Of("Ip/IpFactSource.cs", "await r.ReadAsync(judged, identities, IpReinstatementReader.EveryRecord, ct);"))));
        Assert.Equal(2, Of("Ip/Renewals/IpRenewalPeriodWriter.cs", "r.ReadAsync(a, b, IpReinstatementReader.EveryRecord, ct); r.ReadAsync(c, d, IpReinstatementReader.EveryRecord, ct);").Count);
        Assert.Empty(Of("Ip/NewReader.cs", "// IpReinstatementReader.EveryRecord\nawait r.ReadAsync(a, b, recordsOf => MayReadAsync(recordsOf), ct);"));

        Assert.Equal([nameof(RulesDataChecksEveryRecord)], EveryRecordCallerTypes(
            typeof(RulesDataChecksEveryRecord).Assembly.GetTypes().Where(t => IlCallScan.Outermost(t).Name is nameof(RulesDataChecksEveryRecord) or nameof(RulesDataPlainReader))));
    }

    [Fact(DisplayName = "414c: every id that Spaarke.Rules.Data takes, as a parameter, a property or a field, named like a person is listed with what it is; none is the person who asks")]
    public void EveryIdNamedLikeAPerson_IsListed()
    {
        Assert.Equal(PersonLikeIds.Keys.Order(StringComparer.Ordinal), PersonLikeIdsOf(RulesDataLibrary.Types));
        Assert.All(PersonLikeIds.Concat(Delegates), e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));
    }

    [Fact(DisplayName = "414c control: a member that takes, returns or holds a caller, a new delegate and a new id of a person fire; a plain reader does not")]
    public void WhatComesIn_Controls()
    {
        var taken = CallerProblems([typeof(RulesDataTakesACaller)]);
        Assert.Contains("RulesDataTakesACaller..ctor takes ClaimsPrincipal", taken);
        Assert.Contains("RulesDataTakesACaller._context holds HttpContext", taken);
        Assert.Contains("RulesDataTakesACaller.Of returns Task`1", taken);
        Assert.Contains("RulesDataTakesACaller.Read takes Func`2", taken);
        Assert.Contains("RulesDataTakesACaller.Facts takes FactCaller", taken);

        Assert.Equal(["RulesDataTakesACaller.Read(ask)", "RulesDataTakesAPerson.Read(filter)"], DelegatesOf([typeof(RulesDataTakesACaller), typeof(RulesDataTakesAPerson)]));
        Assert.Equal(
            ["RulesDataTakesAPerson.Read(callerId)", "RulesDataTakesAPerson.Read(onBehalfOfUserId)", "RulesDataTakesAPerson.Read(personIds)", "RulesDataTakesAPerson.Read(requestedBy)"],
            PersonLikeIdsOf([typeof(RulesDataTakesAPerson)]));

        Assert.Empty(CallerProblems([typeof(RulesDataPlainReader)]));
        Assert.Empty(DelegatesOf([typeof(RulesDataPlainReader)]));
        Assert.Empty(PersonLikeIdsOf([typeof(RulesDataPlainReader)]));
    }

    [Fact(DisplayName = "414c control: a delegate and an id of a person fire as an init property, a set property and a field; a positional one is listed once, and one that no caller can set does not fire")]
    public void SettableMembers_Controls()
    {
        Assert.Equal(["RulesDataIsHandedAPerson.Ask", "RulesDataIsHandedAPerson.Choose", "RulesDataIsHandedAPerson.Filter"], DelegatesOf([typeof(RulesDataIsHandedAPerson)]));
        Assert.Equal(
            ["RulesDataIsHandedAPerson.ActorId", "RulesDataIsHandedAPerson.CallerId", "RulesDataIsHandedAPerson.RequestedBy"],
            PersonLikeIdsOf([typeof(RulesDataIsHandedAPerson)]));

        Assert.Equal(["RulesDataPositional..ctor(Ask)"], DelegatesOf([typeof(RulesDataPositional)]));
        Assert.Equal(["RulesDataPositional..ctor(CallerId)"], PersonLikeIdsOf([typeof(RulesDataPositional)]));

        Assert.Empty(DelegatesOf([typeof(RulesDataSetsItsOwn)]));
        Assert.Empty(PersonLikeIdsOf([typeof(RulesDataSetsItsOwn)]));
    }

    // ── What it reaches ────────────────────────────────────────────────────────────────────

    /// <summary>What the compiled library references itself. Exact: a type of any other assembly cannot be used in it, and the guards about such a type rest on this.</summary>
    private static readonly string[] DirectReferences =
    [
        "Microsoft.Extensions.Logging.Abstractions", "Microsoft.Xrm.Sdk", "NodaTime", "Spaarke.Dataverse", "Spaarke.Rules", "System.Collections", "System.Linq",
        "System.Memory", "System.Runtime", "System.Security.Cryptography", "System.ServiceModel.Primitives", "System.Text.Json", "System.Xml.XDocument",
    ];

    [Fact(DisplayName = "414c: Spaarke.Rules.Data references exactly the listed assemblies")]
    public void ItReferencesOnlyTheListedAssemblies() =>
        Assert.Equal(DirectReferences, AssemblyReferenceWalk.ReferencesOf(RulesDataLibrary.Name).Order(StringComparer.Ordinal));

    [Fact(DisplayName = "414c: Spaarke.Rules.Data reaches no BFF, AI, Graph or ASP.NET Core assembly, directly or through what it references")]
    public void ItReachesNoHostNoAiNoGraphNoAspNetCore()
    {
        var reached = AssemblyReferenceWalk.From(RulesDataLibrary.Name);

        Assert.Contains("Spaarke.Rules", reached.Keys);
        Assert.Contains("Spaarke.Dataverse", reached.Keys);
        var problems = AssemblyReferenceWalk.Problems(reached, IsBannedReference);
        Assert.True(problems.Count == 0, "Spaarke.Rules.Data reaches:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "414c control: each banned family fires, two steps away as well, and so does the BFF's own file; a name that only starts the same does not")]
    public void WhatItReaches_Controls()
    {
        foreach (var family in BannedFamilies)
        {
            var reached = AssemblyReferenceWalk.From("Library", name => name switch
            {
                "Library" => ["Middle", family + ".First"],
                "Middle" => [family + ".Second", family + "Tools"],
                _ => [],
            });
            Assert.Equal(new[] { $"Library → Middle → {family}.Second", $"Library → {family}.First" }.Order(StringComparer.Ordinal), AssemblyReferenceWalk.Problems(reached, IsBannedReference));
        }

        // The real files: the BFF reaches ASP.NET Core, Graph and the AI libraries, and the walk sees them.
        var bff = AssemblyReferenceWalk.Problems(AssemblyReferenceWalk.From("Sprk.Bff.Api"), IsBannedReference);
        Assert.Contains(bff, way => way.Contains("Microsoft.AspNetCore", StringComparison.Ordinal));
        Assert.Contains(bff, way => way.Contains("Microsoft.Graph", StringComparison.Ordinal));
        Assert.Contains(bff, way => way.Contains("OpenAI", StringComparison.Ordinal));

        // A circle ends.
        Assert.Equal(["B"], AssemblyReferenceWalk.From("A", name => name == "A" ? ["B"] : ["A", "B"]).Keys);
    }
}

// Compiled control fixtures for RulesDataLibraryBoundaryGuardTests. Top-level types; never run, only their members are read.

/// <summary>MUST FIRE: takes, holds and returns a caller, each in its own way.</summary>
internal sealed class RulesDataTakesACaller(ClaimsPrincipal user)
{
    private readonly HttpContext? _context = null;

    internal Task<ClaimsPrincipal> Of() => Task.FromResult(_context?.User ?? user);

    internal static bool Read(Func<HttpContext, bool> ask) => ask(new DefaultHttpContext());

    internal static string? Facts(Sprk.Bff.Api.Services.Rules.Facts.FactCaller caller) => caller.ToString();
}

/// <summary>MUST FIRE: takes a person's id, in four spellings, and a delegate.</summary>
internal static class RulesDataTakesAPerson
{
    internal static bool Read(Guid callerId, Guid? onBehalfOfUserId, IReadOnlyList<Guid> personIds, Guid requestedBy, Func<Guid, bool> filter) =>
        filter(callerId) || onBehalfOfUserId is null || personIds.Contains(requestedBy);
}

/// <summary>MUST FIRE: a person's id and a delegate, each as an <c>init</c> property, a <c>set</c> property and a field.</summary>
internal sealed class RulesDataIsHandedAPerson
{
    internal Guid ActorId = Guid.Empty;
    internal Func<Guid, bool>? Choose = null;

    internal Guid CallerId { get; init; }

    internal Guid? RequestedBy { get; set; }

    internal Func<Guid, bool>? Ask { get; init; }

    internal Func<Guid, bool>? Filter { get; set; }
}

/// <summary>MUST FIRE ONCE EACH: a positional property is the parameter of its constructor.</summary>
internal sealed record RulesDataPositional(Guid CallerId, Func<Guid, bool> Ask);

/// <summary>MUST NOT FIRE: members no caller can set, and a settable id of a row.</summary>
internal sealed class RulesDataSetsItsOwn
{
    private readonly Guid _callerId = Guid.NewGuid();

    internal Guid RightId { get; init; }

    internal Guid UserId => _callerId;

    internal Guid WriterId { get; private set; }

    internal Func<bool>? Ask { get; private set; }

    internal void Reset() => (WriterId, Ask) = (Guid.Empty, () => true);
}

/// <summary>MUST FIRE: a caller that has every record checked, in an async body and through a delegate it keeps.</summary>
internal static class RulesDataChecksEveryRecord
{
    internal static async Task<int> ReadAsync(IpReinstatementReader reader, Guid right, CancellationToken ct)
    {
        var every = IpReinstatementReader.EveryRecord;
        return (await reader.ReadAsync([right], reader.NewIdentities(), every, ct)).Count;
    }
}

/// <summary>MUST NOT FIRE: ids of rows, and a text that names a person's column.</summary>
internal static class RulesDataPlainReader
{
    internal static string Read(Guid rightId, IReadOnlyCollection<Guid> rowIds, Guid standby, string createdBy) => $"{rightId}{rowIds.Count}{standby}{createdBy}";
}
