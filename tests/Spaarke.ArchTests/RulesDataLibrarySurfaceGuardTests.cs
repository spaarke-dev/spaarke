using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: everything the library <c>Spaarke.Rules.Data</c> uses from outside itself is on a list here. The library reads two tables and
/// the users that wrote their rows, and judges what it read: it writes nothing, calls out to nothing and keeps nothing.
/// </summary>
/// <remarks>
/// <para>Read from the compiled code: every body of every type, so an async method, a lambda, a constructor and a property's setter count like any other.</para>
/// <list type="bullet">
/// <item><see cref="LibraryMembers"/>: each member of <c>Spaarke.Dataverse</c>, <c>Spaarke.Rules</c>, the Dataverse SDK, the logger and any other library, with its
/// parameter types, so <c>ColumnSet(bool)</c> is not <c>ColumnSet(string[])</c>. Exact in both directions.</item>
/// <item><see cref="PlatformMembers"/>: each member of the platform (<c>System.*</c>), by type and name. None of them opens a file or a connection, starts a process,
/// keeps a cache or finds a member at run time.</item>
/// <item><see cref="Tables"/>, <see cref="Columns"/>, <see cref="OtherWords"/>: every text of the code that could be the name of a table or a column. Exact.</item>
/// <item><see cref="ColumnParameters"/>: every parameter through which a caller chooses the columns or the conditions of a read. Exact. For the ones the BFF
/// uses, <see cref="ColumnCallers"/> lists each caller, what it passes and where that list is declared; <see cref="IpRenewalW5ColumnGuardTests"/> sees the names there.</item>
/// </list>
/// <para>Also refused, whatever the lists say: a call through a function pointer, an external method (<c>DllImport</c>, <c>UnsafeAccessor</c>), and a text that is a
/// query of its own (FetchXML). A late-bound (<c>dynamic</c>) call uses members of <c>Microsoft.CSharp</c>, and reflection members of <c>System.Reflection</c>
/// or <c>System.Activator</c>; none is listed.</para>
/// <para>Enforced by: this guard (CI and the Stop hook), with must-fire controls (a write in an async method, a lambda, a constructor and a setter; another read; a
/// query as text; another helper of <c>Spaarke.Dataverse</c>; every column; a new column; a new table; a new column parameter; an HTTP call; a cache;
/// reflection; a late-bound call; an external method) and must-not-fire controls (a read of the listed form; the library as it is).</para>
/// <para><b>Elsewhere.</b> Who calls the library, and what is done with an answer: the callers' own guards. Which value a listed member is given: the reader's tests.</para>
/// <para><b>Maintenance.</b> A new entry needs a reason in the pull request, and the access owner's review (uac-r2) when it is a member of another library, a table, a
/// column or a column parameter: other guards rest on this list. ADR-052 (workload placement), ADR-028.</para>
/// </remarks>
public sealed class RulesDataLibrarySurfaceGuardTests
{
    /// <summary>Entry → its members, "Type::Member(parameter types)". Each entry's name says what the library may do with it.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> LibraryMembers = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Dataverse service: read a row by its id, read rows by a query"] =
        [
            "Spaarke.Dataverse.IGenericEntityService::RetrieveAsync(String, Guid, String[], CancellationToken)",
            "Spaarke.Dataverse.IGenericEntityService::RetrieveMultipleAsync(QueryExpression, CancellationToken)",
        ],
        ["Spaarke.Dataverse.Ip: pure rules"] =
        [
            "Spaarke.Dataverse.Ip.IpInternationalFilingDate::IsOrigin(IpFilingDateOrigin, String)",
            "Spaarke.Dataverse.Ip.IpInternationalFilingDate::IsPhaseRoute(Nullable`1)",
            "Spaarke.Dataverse.Ip.IpInternationalFilingDate::OriginOf(Nullable`1)",
            "Spaarke.Dataverse.Ip.IpRenewalRowId::RowIdOf(Guid, Nullable`1, Int32)",
        ],
        ["Spaarke.Rules: pure rules"] =
        [
            "Spaarke.Rules.Evaluation.Cycles.InstructionWalk::EndsAt(String, Nullable`1)",
            "Spaarke.Rules.Evaluation.Cycles.InstructionWalk::RelatedLevelThatEnds(String, Nullable`1)",
        ],
        ["Dataverse SDK: a query with named columns"] =
        [
            "Microsoft.Xrm.Sdk.Query.ColumnSet::.ctor(String[])",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::.ctor(LogicalOperator)",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::AddCondition(String, ConditionOperator, Object[])",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::AddFilter(FilterExpression)",
            "Microsoft.Xrm.Sdk.Query.LinkEntity::get_LinkCriteria()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::.ctor(String)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::get_Criteria()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_ColumnSet(ColumnSet)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_NoLock(Boolean)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_TopCount(Nullable`1)",
        ],
        ["Dataverse SDK: the values of a row that was read, and a fault's code"] =
        [
            "Microsoft.Xrm.Sdk.BaseServiceFault::get_ErrorCode()",
            "Microsoft.Xrm.Sdk.Entity::Contains(String)",
            "Microsoft.Xrm.Sdk.Entity::GetAttributeValue(String)",
            "Microsoft.Xrm.Sdk.Entity::get_Id()",
            "Microsoft.Xrm.Sdk.Entity::get_Item(String)",
            "Microsoft.Xrm.Sdk.EntityCollection::get_Entities()",
            "Microsoft.Xrm.Sdk.EntityCollection::get_MoreRecords()",
            "Microsoft.Xrm.Sdk.EntityReference::get_Id()",
        ],
        ["Logger: a warning or an error without an exception"] =
        [
            "Microsoft.Extensions.Logging.LoggerExtensions::LogError(ILogger, String, Object[])",
            "Microsoft.Extensions.Logging.LoggerExtensions::LogWarning(ILogger, String, Object[])",
        ],
        ["NodaTime: a moment as a date"] = ["NodaTime.Instant::ToDateTimeUtc()"],
    };

    /// <summary>Platform type → the members of it the library may use (any overload). A type listed here and no longer used fails.</summary>
    internal static readonly IReadOnlyDictionary<string, string> PlatformMembers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["System.ArgumentException"] = ".ctor",
        ["System.ArgumentNullException"] = ".ctor ThrowIfNull",
        ["System.Array"] = "Empty SetValue",
        ["System.Collections.Generic.CollectionExtensions"] = "GetValueOrDefault",
        ["System.Collections.Generic.Dictionary`2"] = ".ctor ContainsKey TryGetValue get_Item set_Item",
        ["System.Collections.Generic.EqualityComparer`1"] = "Equals GetHashCode get_Default",
        ["System.Collections.Generic.HashSet`1"] = ".ctor Add Contains",
        ["System.Collections.Generic.ICollection`1"] = "Contains CopyTo",
        ["System.Collections.Generic.IEnumerable`1"] = "GetEnumerator",
        ["System.Collections.Generic.IEnumerator`1"] = "get_Current",
        ["System.Collections.Generic.IList`1"] = "IndexOf",
        ["System.Collections.Generic.IReadOnlyCollection`1"] = "get_Count",
        ["System.Collections.Generic.IReadOnlyDictionary`2"] = "ContainsKey TryGetValue get_Keys get_Values",
        ["System.Collections.Generic.KeyValuePair`2"] = "get_Key get_Value",
        ["System.Collections.Generic.List`1"] = ".ctor Add AddRange GetEnumerator ToArray get_Count get_Item",
        ["System.Collections.Generic.List`1+Enumerator"] = "MoveNext get_Current",
        ["System.Collections.ICollection"] = "CopyTo",
        ["System.Collections.IEnumerable"] = "GetEnumerator",
        ["System.Collections.IEnumerator"] = "MoveNext",
        ["System.Collections.IList"] = "Contains IndexOf",
        ["System.Collections.ObjectModel.Collection`1"] = "get_Count get_Item",
        ["System.DateOnly"] = "FromDateTime ParseExact ToString get_MaxValue get_MinValue op_Equality op_GreaterThanOrEqual op_LessThan op_LessThanOrEqual",
        ["System.DateTime"] = "ToString op_LessThan",
        ["System.Exception"] = "GetType get_InnerException",
        ["System.FormatException"] = ".ctor",
        ["System.Func`2"] = ".ctor Invoke",
        ["System.Globalization.CultureInfo"] = "get_InvariantCulture",
        ["System.Guid"] = ".ctor ParseExact ToString TryParse op_Equality op_Inequality",
        ["System.IDisposable"] = "Dispose",
        ["System.IndexOutOfRangeException"] = ".ctor",
        ["System.InvalidOperationException"] = ".ctor",
        ["System.Linq.Enumerable"] = "Any Cast Chunk Concat Contains Distinct FirstOrDefault Max Min OfType OrderBy OrderByDescending Range Select SelectMany Take ThenBy ThenByDescending ToArray ToDictionary ToHashSet ToList Union Where",
        ["System.Math"] = "Max Min",
        ["System.MemoryExtensions"] = "AsSpan",
        ["System.NotSupportedException"] = ".ctor",
        ["System.Nullable`1"] = ".ctor GetValueOrDefault get_HasValue get_Value",
        ["System.Object"] = ".ctor Equals ToString",
        ["System.ReadOnlySpan`1"] = ".ctor CopyTo get_Length",
        ["System.Reflection.MemberInfo"] = "get_Name",
        ["System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1"] = "AwaitUnsafeOnCompleted Create SetException SetResult Start get_Task",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1"] = "GetAwaiter",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter"] = "GetResult get_IsCompleted",
        ["System.Runtime.CompilerServices.DefaultInterpolatedStringHandler"] = ".ctor AppendFormatted AppendLiteral ToStringAndClear",
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = "EnsureSufficientExecutionStack",
        ["System.Security.Cryptography.SHA256"] = "HashData",
        ["System.ServiceModel.FaultException`1"] = "get_Detail",
        ["System.Span`1"] = ".ctor Slice op_Implicit",
        ["System.String"] = "Concat Contains Equals IsNullOrWhiteSpace Join ToLowerInvariant Trim op_Equality",
        ["System.StringComparer"] = "get_Ordinal",
        ["System.Text.Encoding"] = "GetBytes get_UTF8",
        ["System.Text.Json.JsonDocument"] = "Parse get_RootElement",
        ["System.Text.Json.JsonElement"] = "GetBoolean GetInt32 GetProperty GetString get_ValueKind",
        ["System.Text.Json.JsonSerializer"] = "SerializeToElement",
        ["System.Text.Json.Nodes.JsonArray"] = ".ctor Add get_Count",
        ["System.Text.Json.Nodes.JsonNode"] = "get_Item op_Implicit set_Item",
        ["System.Text.Json.Nodes.JsonObject"] = ".ctor",
        ["System.Text.Json.Nodes.JsonValue"] = "Create",
        ["System.Text.StringBuilder"] = ".ctor Append",
        ["System.Threading.CancellationToken"] = "get_IsCancellationRequested",
        ["System.Threading.Tasks.Task`1"] = "ConfigureAwait",
        ["System.Type"] = "GetTypeFromHandle op_Equality",
        ["System.ValueTuple`2"] = ".ctor",
        ["System.ValueTuple`3"] = ".ctor",
        ["System.ValueTuple`4"] = ".ctor",
        ["System.Xml.Linq.XAttribute"] = ".ctor",
        ["System.Xml.Linq.XElement"] = ".ctor",
        ["System.Xml.Linq.XName"] = "op_Implicit",
    };

    internal static readonly IReadOnlySet<string> PlatformFields = new HashSet<string>(StringComparer.Ordinal) { "System.Guid::Empty", "System.String::Empty" };

    internal static readonly IReadOnlySet<string> Tables = Words("sprk_iprenewal sprk_decisionrecord systemuser");

    internal static readonly IReadOnlySet<string> Columns = Words(
        "sprk_iprenewalid sprk_rightid sprk_designitemid sprk_periodnumber sprk_periodscovered sprk_outcome "
        + "sprk_decisionrecordid sprk_actioncode sprk_regardingipright sprk_confirmedby sprk_factsnapshot "
        + "createdby createdon createdonbehalfby modifiedby modifiedonbehalfby systemuserid applicationid");

    /// <summary>The other lower-case texts: parts of the paths of the facts a right is judged by, and the XML names of <c>WriterCreatedRecord.FetchXmlFilter</c>;
    /// and the start of the key text of a reinstatement's record.</summary>
    internal static readonly IReadOnlySet<string> OtherWords = Words(
        "allowance and attribute claimed classes code condition date dates designation designations direction entities eq expiry facts family fee "
        + "filing filter flags grant id inherited kind language lifecycle links logger none null numbers office operator outside parent parties "
        + "planning publication registration reinstatement renewal role share source stage status treaties type value")
        .Append("ip-reinstate-dr-sprk_ipright-").ToHashSet(StringComparer.Ordinal);

    /// <summary>Every parameter through which a caller chooses columns or conditions, or that has the form of one, and what it is.</summary>
    internal static readonly IReadOnlyDictionary<string, string> ColumnParameters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IpRenewalHistorySource.ReadRowsAsync(columns)"] = "the columns of a right's renewal rows (ColumnCallers)",
        ["IpRenewalHistorySource.ReadRowAsync(columns)"] = "the columns of one renewal row, besides the judge's (ColumnCallers)",
        ["IpRenewalHistorySource.ReadRowsAtAsync(columns)"] = "the columns of renewal rows at known ids, besides the judge's (ColumnCallers)",
        ["WriterCreatedRecord.AddConditions(criteria)"] = "the caller's own query, to which the two creator conditions are added",
        ["WriterCreatedRecord.AddConditions(link)"] = "the same, for a link of it",
        ["ApplicationDecisionRecord.UserIn(column)"] = "which column of a row that was read names the user; private, and its callers name the column (Columns)",
        ["IpFactReadModel.Strings(values)"] = "texts of a fact, no columns",
        ["IpFactOffice..ctor(Treaties)"] = "a value of a stored office, no columns",
    };

    /// <summary>One place where the BFF passes columns to the library: the file, what it passes, and the file that declares that list.</summary>
    internal sealed record ColumnCaller(string File, string Method, string Argument, string DeclaredIn);

    private const string Ip = "src/server/api/Sprk.Bff.Api/Services/Ip/";
    private const string Outcomes = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/";
    private const string W5 = Ip + "Renewals/IpRenewalDecisionWriter.cs";
    private const string W3 = Ip + "Renewals/IpRenewalPeriodWriter.cs";
    private const string RowReader = Outcomes + "IpRenewalRowReader.cs";

    internal static readonly IReadOnlyList<ColumnCaller> ColumnCallers =
    [
        new(Ip + "IpClosedByMistakeReader.cs", "ReadRowsAsync", "IpRenewalDecisionWriter.PersonCloseRowColumns", W5),
        new(Ip + "IpClosedByMistakeReader.cs", "ReadRowsAtAsync", "IpRenewalDecisionWriter.PersonCloseRowColumns", W5),
        new(Ip + "IpFactSource.cs", "ReadRowsAsync", "RenewalColumns", Ip + "IpFactSource.cs"),
        new(Ip + "IpStageChange.Reinstatement.cs", "ReadRowsAsync", "HistoryColumns", Ip + "IpStageChange.Reinstatement.cs"),
        new(W5, "ReadRowsAsync", "RowColumns", W5),
        new(W5, "ReadRowAsync", "columns", W5),
        new(W3, "ReadRowsAsync", "RowColumns", W3),
        new(RowReader, "ReadRowAsync", "ValueColumns", RowReader),
        new(RowReader, "ReadRowsAsync", "RowColumns", RowReader),
        new(RowReader, "ReadRowAsync", "RowColumns", RowReader),
        new(Outcomes + "RenewalMistakeStatements.cs", "ReadRowAsync", "IpRenewalDecisionWriter.PersonCloseRowColumns", W5),
    ];

    private static IReadOnlySet<string> Words(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // ── The scan ───────────────────────────────────────────────────────────────────────────

    /// <summary>What a set of types uses from outside its own assembly.</summary>
    internal sealed record Surface(IReadOnlySet<string> Library, IReadOnlySet<string> Platform, IReadOnlySet<string> Fields, IReadOnlySet<string> Texts, IReadOnlySet<string> Refused);

    private static bool IsPlatform(Assembly assembly) =>
        assembly.GetName().Name is { } name && (name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "mscorlib" or "netstandard" or "Microsoft.CSharp");

    /// <summary>A method as it was declared: a constructed generic one gives its definition, so its parameters read the same everywhere.</summary>
    private static MethodBase Declaration(MethodBase method)
    {
        if (method.DeclaringType is { IsConstructedGenericType: true } type)
            method = MethodBase.GetMethodFromHandle(method.MethodHandle, type.GetGenericTypeDefinition().TypeHandle)!;
        return method is MethodInfo { IsGenericMethod: true } generic ? generic.GetGenericMethodDefinition() : method;
    }

    private static string NameOf(Type type) => (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? type.Name;

    internal static Surface SurfaceOf(IEnumerable<Type> types)
    {
        var (library, platform, fields, texts, refused) = (NewSet(), NewSet(), NewSet(), NewSet(), NewSet());
        foreach (var type in types)
        {
            foreach (var body in IlCallScan.DeclaredBodies(type))
            {
                var where = IlCallScan.Describe(body);
                if (body.Attributes.HasFlag(MethodAttributes.PinvokeImpl) || body.GetCustomAttribute<UnsafeAccessorAttribute>() is not null)
                    refused.Add($"{where} is an external method");
                foreach (var target in IlCallScan.ReferencedMethods(body).Where(t => t.DeclaringType is { } d && d.Assembly != type.Assembly))
                {
                    if (IsPlatform(target.DeclaringType!.Assembly))
                        platform.Add($"{NameOf(target.DeclaringType)}::{target.Name}");
                    else
                        library.Add($"{NameOf(target.DeclaringType)}::{target.Name}({string.Join(", ", Declaration(target).GetParameters().Select(p => p.ParameterType.Name))})");
                }

                var instructions = IlCallScan.Instructions(body);
                for (var i = 0; i < instructions.Count; i++)
                {
                    var instruction = instructions[i];
                    if (instruction.OpCode == OpCodes.Calli)
                        refused.Add($"{where} calls through a function pointer");
                    else if (instruction.OpCode.OperandType == OperandType.InlineField
                             && IlCallScan.Resolve(body, instruction.Operand, (module, token, ta, ma) => module.ResolveField(token, ta, ma)) is { IsStatic: true } field
                             && field.DeclaringType is { } holder && holder.Assembly != type.Assembly)
                        fields.Add($"{NameOf(holder)}::{field.Name}");
                    else if (instruction.OpCode.OperandType == OperandType.InlineString && !NamesAnArgument(body, instructions, i))
                        texts.Add(body.Module.ResolveString(instruction.Operand));
                }
            }
        }

        return new Surface(library, platform, fields, texts, refused);

        static HashSet<string> NewSet() => new(StringComparer.Ordinal);
    }

    /// <summary>Whether the text at <paramref name="at"/> is the argument's name the compiler hands to <c>ArgumentNullException.ThrowIfNull</c>.</summary>
    private static bool NamesAnArgument(MethodBase body, IReadOnlyList<IlCallScan.IlInstruction> instructions, int at) =>
        at + 1 < instructions.Count && instructions[at + 1].OpCode == OpCodes.Call
        && IlCallScan.Resolve(body, instructions[at + 1].Operand, (module, token, ta, ma) => module.ResolveMethod(token, ta, ma)) is { Name: nameof(ArgumentNullException.ThrowIfNull) } called
        && called.DeclaringType == typeof(ArgumentNullException);

    /// <summary>A text that could name a table or a column: lower case with digits and underscores (the platform's own names, the Web API's <c>_name_value</c>), or one
    /// that has this product's prefix anywhere in it.</summary>
    private static readonly Regex CouldBeAName = new(@"\A[a-z_][a-z0-9_]*\z|(?i:sprk_)", RegexOptions.CultureInvariant);

    /// <summary>The start of a query written as text.</summary>
    private static readonly Regex QueryText = new(@"<\s*(?:fetch|entity|link-entity|attribute|all-attributes|filter|condition)\b|\$select=|\$filter=", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>What <paramref name="surface"/> uses that no list has.</summary>
    internal static List<string> Unlisted(Surface surface)
    {
        var members = LibraryMembers.Values.SelectMany(m => m).ToHashSet(StringComparer.Ordinal);
        return surface.Library.Where(m => !members.Contains(m)).Select(m => $"member: {m}")
            .Concat(surface.Platform.Where(m => !IsListedPlatformMember(m)).Select(m => $"platform member: {m}"))
            .Concat(surface.Fields.Where(f => !PlatformFields.Contains(f)).Select(f => $"field: {f}"))
            .Concat(surface.Texts.Where(t => CouldBeAName.IsMatch(t) && !Tables.Contains(t) && !Columns.Contains(t) && !OtherWords.Contains(t)).Select(t => $"name: {t}"))
            .Concat(surface.Texts.Where(t => QueryText.IsMatch(t)).Select(t => $"query text: {t}"))
            .Concat(surface.Refused.Select(r => $"refused: {r}"))
            .Order(StringComparer.Ordinal).ToList();
    }

    private static bool IsListedPlatformMember(string member)
    {
        var at = member.IndexOf("::", StringComparison.Ordinal);
        return PlatformMembers.TryGetValue(member[..at], out var names) && names.Split(' ').Contains(member[(at + 2)..], StringComparer.Ordinal);
    }

    /// <summary>What a list has that <paramref name="surface"/> does not use.</summary>
    private static List<string> Unused(Surface surface)
    {
        var platformTypes = surface.Platform.Select(m => m[..m.IndexOf("::", StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        return LibraryMembers.Values.SelectMany(m => m).Except(surface.Library).Select(m => $"member: {m}")
            .Concat(PlatformMembers.Keys.Except(platformTypes).Select(t => $"platform type: {t}"))
            .Concat(PlatformFields.Except(surface.Fields).Select(f => $"field: {f}"))
            .Concat(Tables.Concat(Columns).Concat(OtherWords).Except(surface.Texts).Select(t => $"name: {t}"))
            .Order(StringComparer.Ordinal).ToList();
    }

    private static readonly Regex ColumnLikeName = new(@"(?i:columns?|attributes?|fields?|tables?|entit(?:y|ies)names?|logicalnames?|select|fetchxml|query)$", RegexOptions.CultureInvariant);

    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Every parameter ("Type.Method(parameter)") that can carry the columns or the conditions of a read: a set of texts, a part of a query, or one text named
    /// like a column or a table. An <c>out</c> parameter brings nothing in; the compiler's own members and a property's setter stand beside the member they belong to.</summary>
    internal static List<string> ColumnParametersOf(IEnumerable<Type> types)
    {
        static IEnumerable<Type> PartsOf(Type type) => (type.HasElementType ? PartsOf(type.GetElementType()!) : [])
            .Concat(type.IsGenericType ? type.GetGenericArguments().SelectMany(PartsOf) : []).Append(type);
        static bool CarriesColumns(ParameterInfo p) =>
            PartsOf(p.ParameterType).Any(t => t.Namespace == typeof(ColumnSet).Namespace && t != typeof(ConditionOperator) && t != typeof(LogicalOperator))
            || (p.ParameterType != typeof(string) && PartsOf(p.ParameterType).Contains(typeof(string)))
            || (p.ParameterType == typeof(string) && ColumnLikeName.IsMatch(p.Name!));
        return types.Where(t => !t.FullName!.Contains('<', StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared))
                .Where(m => !m.Name.Contains('<', StringComparison.Ordinal) && !m.Name.StartsWith("set_", StringComparison.Ordinal))
                .SelectMany(m => m.GetParameters().Where(p => !p.IsOut && CarriesColumns(p)).Select(p => $"{t.Name.Split('`')[0]}.{m.Name}({p.Name})")))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    // ── The library ────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "414c: Spaarke.Rules.Data uses only the listed members, tables and columns, and every entry of the lists is used")]
    public void TheLibrary_UsesOnlyWhatIsListed()
    {
        var surface = SurfaceOf(RulesDataLibrary.Types);

        var unlisted = Unlisted(surface);
        Assert.True(unlisted.Count == 0, "Spaarke.Rules.Data uses something that no list has (see Maintenance):\n  " + string.Join("\n  ", unlisted));
        var unused = Unused(surface);
        Assert.True(unused.Count == 0, "Listed but no longer used (remove it):\n  " + string.Join("\n  ", unused));
        Assert.Empty(Tables.Intersect(Columns).Concat(Tables.Intersect(OtherWords)).Concat(Columns.Intersect(OtherWords)));
    }

    [Fact(DisplayName = "414c: every parameter of Spaarke.Rules.Data through which a caller chooses columns or conditions is listed")]
    public void EveryColumnParameter_IsListed() =>
        Assert.Equal(ColumnParameters.Keys.Order(StringComparer.Ordinal), ColumnParametersOf(RulesDataLibrary.Types));

    private static readonly Regex ColumnCall = new(@"\bIpRenewalHistorySource\s*\.\s*(?<method>Read(?:Rows|Row|RowsAt)Async)\b(?<call>\s*\()?", RegexOptions.CultureInvariant);

    /// <summary>"file method argument" of every use of the three reads in <paramref name="code"/> (path → comment-free code); the argument is the third.</summary>
    internal static List<string> ColumnCallsIn(IReadOnlyDictionary<string, string> code) =>
        code.SelectMany(f => ColumnCall.Matches(f.Value).Select(m =>
            $"{f.Key} {m.Groups["method"].Value} {(m.Groups["call"].Success ? ArgumentAt(f.Value, m.Index + m.Length, 2) : "not called here")}"))
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>The argument with index <paramref name="number"/> of the call whose arguments start at <paramref name="at"/>, its spaces made one.</summary>
    private static string ArgumentAt(string code, int at, int number)
    {
        var (depth, start, index) = (1, at, 0);
        for (var i = at; i < code.Length; i++)
        {
            if (code[i] is '(' or '[' or '{')
                depth++;
            else if ((code[i] is ')' or ']' or '}' && --depth == 0) || (code[i] == ',' && depth == 1))
            {
                if (index++ == number)
                    return Regex.Replace(code[start..i], @"\s+", " ", RegexOptions.CultureInvariant).Trim();
                start = i + 1;
                if (depth == 0)
                    break;
            }
        }

        return "no such argument";
    }

    [Fact(DisplayName = "414c: every BFF caller that passes columns to Spaarke.Rules.Data is listed with the list it passes, and the guard on a renewal's columns sees the names of that list")]
    public void EveryColumnCaller_IsListed_AndItsNamesAreSeen()
    {
        var code = SourceScan.ServerSourceFiles().Where(f => !RulesDataLibrary.IsSource(f))
            .ToDictionary(f => SourceScan.Relative(f).Replace('\\', '/'), f => SourceScan.CodeText(SourceScan.ReadLines(f)), StringComparer.Ordinal);
        Assert.Equal(ColumnCallers.Select(c => $"{c.File} {c.Method} {c.Argument}").Order(StringComparer.Ordinal), ColumnCallsIn(code));

        // The compiled code knows no other caller (one that hides the type behind an alias, or keeps the read as a delegate).
        var compiled = IlCallScan.MethodReferences(typeof(Program).Assembly.GetTypes().Concat(RulesDataLibrary.Types))
            .Where(r => r.Target.DeclaringType == typeof(IpRenewalHistorySource) && ColumnParameters.ContainsKey($"{nameof(IpRenewalHistorySource)}.{r.Target.Name}(columns)"))
            .Select(r => IlCallScan.Outermost(r.Caller).Name).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(ColumnCallers.Select(c => Path.GetFileName(c.File).Split('.')[0]).Distinct().Order(StringComparer.Ordinal), compiled);

        foreach (var caller in ColumnCallers)
        {
            // The list is declared where the entry says, or the method itself is handed one by its own file.
            var list = caller.Argument.Split('.')[^1];
            Assert.Matches(new Regex($@"\b(?:string\[\]|IReadOnlyList<string>)\s+{list}\b", RegexOptions.CultureInvariant), code[caller.DeclaredIn]);
            // A name in that list, and one written at the call, is a name the column guard reads.
            foreach (var file in new[] { caller.File, caller.DeclaredIn })
                Assert.Contains("sprk_decisionreason", IpRenewalW5ColumnGuardTests.ColumnsSeen(file, code[file] + "\nvar planted = \"sprk_decisionreason\";"));
        }
    }

    [Fact(DisplayName = "414c controls, the callers: another file, a list of its own at the call and a read kept as a delegate are found with what they pass")]
    public void ColumnCalls_Controls()
    {
        const string file = "src/server/api/Sprk.Bff.Api/Services/NewFile.cs";
        static List<string> Of(string code) => ColumnCallsIn(new Dictionary<string, string>(StringComparer.Ordinal) { [file] = SourceScan.CodeText(code.Split('\n')) });

        Assert.Equal([$"{file} ReadRowsAsync [\"sprk_paidon\", Other(1, 2)]"], Of("await IpRenewalHistorySource.ReadRowsAsync(entities, new[] { a, b },\n    [\"sprk_paidon\", Other(1, 2)], ct);"));
        Assert.Equal([$"{file} ReadRowAsync not called here"], Of("var read = IpRenewalHistorySource.ReadRowAsync;"));
        Assert.Empty(Of("// IpRenewalHistorySource.ReadRowAsync(entities, id, columns, ct)\nawait IpRenewalHistorySource.ReadRightOfAsync(entities, id, ct);"));
    }

    // ── Controls ───────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "414c controls (must fire): each use of something that is not on a list")]
    [InlineData(typeof(SurfaceWritesInAsync), "member: Spaarke.Dataverse.IGenericEntityService::UpdateAsync(String, Guid, Dictionary`2, CancellationToken)")]
    [InlineData(typeof(SurfaceWritesInALambda), "member: Spaarke.Dataverse.IGenericEntityService::DeleteAsync(String, Guid, CancellationToken)")]
    [InlineData(typeof(SurfaceWritesInAConstructor), "member: Spaarke.Dataverse.IGenericEntityService::CreateAsync(Entity, CancellationToken)")]
    [InlineData(typeof(SurfaceWritesInASetter), "member: Microsoft.Xrm.Sdk.Entity::set_Item(String, Object)")]
    [InlineData(typeof(SurfaceReadsAnotherWay), "member: Spaarke.Dataverse.IGenericEntityService::GetCurrentIdentityIdAsync(CancellationToken)")]
    [InlineData(typeof(SurfaceReadsByText), "member: Spaarke.Dataverse.IGenericEntityService::RetrieveMultipleAsync(FetchExpression, CancellationToken)")]
    [InlineData(typeof(SurfaceReadsByText), "query text: <fetch><entity name='sprk_iprenewal'><all-attributes/></entity></fetch>")]
    [InlineData(typeof(SurfaceCallsAnotherHelper), "member: Spaarke.Dataverse.Ip.IpInternationalFilingDate::GivesItsDate(String)")]
    [InlineData(typeof(SurfaceReadsEveryColumn), "member: Microsoft.Xrm.Sdk.Query.ColumnSet::.ctor(Boolean)")]
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: sprk_paidon")]
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: accessmode")]
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: _sprk_paidby_value")]
    [InlineData(typeof(SurfaceNamesAnotherTable), "name: sprk_ipright")]
    [InlineData(typeof(SurfaceCallsOut), "platform member: System.Net.Http.HttpClient::GetStringAsync")]
    [InlineData(typeof(SurfaceKeeps), "member: Microsoft.Extensions.Caching.Memory.MemoryCache::.ctor(IOptions`1)")]
    [InlineData(typeof(SurfaceFindsAMember), "platform member: System.Type::GetMethod")]
    [InlineData(typeof(SurfaceFindsAMember), "platform member: System.Activator::CreateInstance")]
    [InlineData(typeof(SurfaceBindsLate), "platform member: Microsoft.CSharp.RuntimeBinder.Binder::InvokeMember")]
    [InlineData(typeof(SurfaceIsExternal), "refused: Spaarke.ArchTests.SurfaceIsExternal.GetTickCount is an external method")]
    [InlineData(typeof(SurfaceLogsAnException), "member: Microsoft.Extensions.Logging.LoggerExtensions::LogError(ILogger, Exception, String, Object[])")]
    public void SomethingUnlisted_Fires(Type fixture, string problem) => Assert.Contains(problem, Unlisted(SurfaceOf(IlCallScan.WithNested(fixture))));

    [Fact(DisplayName = "414c control (must not fire): a read of the listed form, async and in a lambda, uses nothing that is not listed")]
    public void AListedRead_DoesNotFire() => Assert.Empty(Unlisted(SurfaceOf(IlCallScan.WithNested(typeof(SurfaceReadsAsListed)))));

    [Fact(DisplayName = "414c control: each way to take columns from a caller fires; a parameter that takes none does not")]
    public void ColumnParameters_Controls()
    {
        Assert.Equal(
            ["SurfaceTakesColumns.Read(attribute)", "SurfaceTakesColumns.Read(columnSet)", "SurfaceTakesColumns.Read(filter)", "SurfaceTakesColumns.Read(names)", "SurfaceTakesColumns.Read(table)"],
            ColumnParametersOf([typeof(SurfaceTakesColumns)]));
        Assert.Empty(ColumnParametersOf([typeof(SurfaceReadsAsListed)]));
    }
}

// Compiled control fixtures for RulesDataLibrarySurfaceGuardTests. Top-level types; never run, only their IL is read.

internal static class SurfaceWritesInAsync
{
    internal static async Task Run(IGenericEntityService entities, Guid id) => await entities.UpdateAsync("sprk_iprenewal", id, [], CancellationToken.None).ConfigureAwait(false);
}

internal static class SurfaceWritesInALambda
{
    internal static Func<Guid, Task> Run(IGenericEntityService entities) => id => entities.DeleteAsync("sprk_iprenewal", id, CancellationToken.None);
}

internal sealed class SurfaceWritesInAConstructor
{
    internal SurfaceWritesInAConstructor(IGenericEntityService entities, Entity row) => Created = entities.CreateAsync(row, CancellationToken.None);

    internal Task<Guid> Created { get; }
}

internal sealed class SurfaceWritesInASetter(Entity row)
{
    internal object Outcome { set => row["sprk_outcome"] = value; }
}

internal static class SurfaceReadsAnotherWay
{
    internal static Task<Guid> Run(IGenericEntityService entities) => entities.GetCurrentIdentityIdAsync(CancellationToken.None);
}

internal static class SurfaceReadsByText
{
    internal static Task<EntityCollection> Run(IGenericEntityService entities) =>
        entities.RetrieveMultipleAsync(new FetchExpression("<fetch><entity name='sprk_iprenewal'><all-attributes/></entity></fetch>"), CancellationToken.None);
}

internal static class SurfaceCallsAnotherHelper
{
    internal static bool Run(string code) => Spaarke.Dataverse.Ip.IpInternationalFilingDate.GivesItsDate(code);
}

internal static class SurfaceReadsEveryColumn
{
    internal static QueryExpression Run() => new("sprk_iprenewal") { ColumnSet = new ColumnSet(true) };
}

internal static class SurfaceNamesAnotherColumn
{
    internal static ColumnSet Run() => new("sprk_paidon", "accessmode", "_sprk_paidby_value");
}

internal static class SurfaceNamesAnotherTable
{
    internal static QueryExpression Run() => new("sprk_ipright");
}

internal static class SurfaceCallsOut
{
    internal static async Task<string> Run(HttpClient http) => await http.GetStringAsync(new Uri("https://example.invalid/")).ConfigureAwait(false);
}

internal static class SurfaceKeeps
{
    internal static object Run() => new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
}

internal static class SurfaceFindsAMember
{
    internal static object? Run(string name) => Activator.CreateInstance(typeof(object))!.GetType().GetMethod(name);
}

internal static class SurfaceBindsLate
{
    internal static object Run(dynamic entities) => entities.Update("sprk_iprenewal");
}

internal static class SurfaceIsExternal
{
    [System.Runtime.InteropServices.DllImport("kernel32")]
    internal static extern uint GetTickCount();
}

internal static class SurfaceLogsAnException
{
#pragma warning disable CA2254, CA1848 // a control: the call is only read
    internal static void Run(ILogger logger, Exception ex) => logger.LogError(ex, "Not read");
#pragma warning restore CA2254, CA1848
}

internal static class SurfaceTakesColumns
{
    internal static bool Read(IEnumerable<string> names, ColumnSet columnSet, FilterExpression filter, string attribute, string table, Guid id, string code) =>
        names.Any() || columnSet.AllColumns || filter.Filters.Count > 0 || attribute == table || code == id.ToString();
}

/// <summary>MUST NOT FIRE: the form of the library's own reads.</summary>
internal static class SurfaceReadsAsListed
{
    internal static async Task<IReadOnlyList<Guid>> Read(IGenericEntityService entities, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var query = new QueryExpression("sprk_iprenewal") { ColumnSet = new ColumnSet("sprk_rightid"), TopCount = 1 };
        query.Criteria.AddCondition("sprk_iprenewalid", ConditionOperator.In, ids.Cast<object>().ToArray());
        var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return answer.Entities.Where(e => e.Contains("sprk_rightid")).Select(e => e.GetAttributeValue<EntityReference>("sprk_rightid").Id).ToList();
    }
}
