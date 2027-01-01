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
/// spaarke-rules-engine-r1 task 414c: everything the library <c>Spaarke.Rules.Data</c> uses from outside itself is on a list here. The library reads the facts of
/// IP rights and the users that wrote their rows, and judges what it read: it writes nothing, calls out to nothing and keeps nothing in a
/// static field.
/// </summary>
/// <remarks>
/// <para>Read from the compiled code: every body of every type, so an async method, a lambda, a constructor and a property's setter count like any other.</para>
/// <list type="bullet">
/// <item><see cref="LibraryMembers"/>: each member of <c>Spaarke.Dataverse</c>, <c>Spaarke.Rules</c>, the Dataverse SDK, the logger and any other library, with its
/// parameter types, so <c>ColumnSet(bool)</c> is not <c>ColumnSet(string[])</c>. Exact in both directions.</item>
/// <item><see cref="PlatformMembers"/>: each member of the platform (<c>System.*</c>), by type and name. None of them opens a file or a connection, starts a process,
/// keeps a cache or finds a member at run time.</item>
/// <item><see cref="Tables"/>, <see cref="Columns"/>, <see cref="FactColumns"/>, <see cref="OtherWords"/>: every text of the code that could be the name of a table or a column. Exact.</item>
/// <item><see cref="StaticData"/>: every static field that is not a constant or a readonly simple value, with the reason why it holds constant data. Exact. A static
/// field that is not readonly fails, listed or not.</item>
/// <item><see cref="Openings"/>: every interface, and every abstract or virtual member. Exact: an implementation outside the library runs in its flow.</item>
/// <item><see cref="ColumnParameters"/>: every parameter, settable property and field through which a caller chooses the columns or the conditions of a read. Exact. For the ones the BFF
/// uses, <see cref="ColumnCallers"/> lists each caller, what it passes and where that list is declared; <see cref="IpRenewalW5ColumnGuardTests"/> sees the names there.</item>
/// </list>
/// <para>Also refused, whatever the lists say: a call through a function pointer, an external method (<c>DllImport</c>, <c>UnsafeAccessor</c>), and a text that is a
/// query of its own (FetchXML). A late-bound (<c>dynamic</c>) call uses members of <c>Microsoft.CSharp</c>, and reflection members of <c>System.Reflection</c>
/// or <c>System.Activator</c>; none is listed.</para>
/// <para>Enforced by: this guard (CI and the Stop hook), with must-fire controls (a write in an async method, a lambda, a constructor and a setter; another read; a
/// query as text; another helper of <c>Spaarke.Dataverse</c>; every column; a new column; a new table; a new column parameter, property and field; an HTTP call; a
/// cache; reflection; a late-bound call; an external method; a static field of each kind that can hold state; a new interface member) and must-not-fire controls (a read of the listed form; the library as it is).</para>
/// <para><b>Elsewhere.</b> Who calls the library, and what is done with an answer: the callers' own guards. Which value a listed member is given: the reader's tests.</para>
/// <para><b>Maintenance.</b> A new entry needs a reason in the pull request, and the access owner's review (uac-r2) when it is a member of another library, a table, a
/// column, a column parameter, a static field or an opening: other guards rest on this list. ADR-052 (workload placement), ADR-028.</para>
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
        ["Whether a right is ordinary: the shared rule, and its read of what is above a right"] =
        [
            "Spaarke.Dataverse.Ip.OrdinaryIpRightChain::IsFlaggedOrdinaryWithOwner(Entity)",
            "Spaarke.Dataverse.Ip.OrdinaryIpRightChain::IsOrdinary(Nullable`1)",
            "Spaarke.Dataverse.Ip.OrdinaryIpRightChain::Of(Entity, IpRightParents)",
            "Spaarke.Dataverse.Ip.OrdinaryIpRightChain::get_Columns()",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents+Walk::Up()",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents+Walk::get_Current()",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents::From(Entity)",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents::ReadAsync(IGenericEntityService, IReadOnlyList`1, CancellationToken)",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents::get_FamilyColumns()",
            "Spaarke.Dataverse.Ip.Reading.IpRightParents::get_FilingLookups()",
        ],
        ["What a run proves before it reads a right: metadata and the rights of its own user, no row of a right"] =
        [
            "Spaarke.Dataverse.ColumnMetadata::get_IsSecured()",
            "Spaarke.Dataverse.ColumnReadProof::ProvenAsync(IColumnReadPermissionSource, Guid, String, IReadOnlyCollection`1, Boolean, CancellationToken)",
            "Spaarke.Dataverse.HeldPrivilege::get_Id()",
            "Spaarke.Dataverse.HeldPrivilege::get_ReachesEveryRow()",
            "Spaarke.Dataverse.IColumnReadPermissionSource::ReadOwnUserIdAsync(CancellationToken)",
            "Spaarke.Dataverse.IGenericEntityService::GetColumnMetadataAsync(String, CancellationToken)",
            "Spaarke.Dataverse.IGenericEntityService::GetHeldPrivilegesAsync(Guid, IReadOnlyCollection`1, CancellationToken)",
            "Spaarke.Dataverse.IGenericEntityService::GetTablePrivilegesAsync(String, CancellationToken)",
            "Spaarke.Dataverse.SdkColumnReadPermissionSource::.ctor(IGenericEntityService)",
            "Spaarke.Dataverse.TablePrivilege::get_Id()",
            "Spaarke.Dataverse.TablePrivilege::get_Name()",
            "Spaarke.Dataverse.TablePrivilege::get_Right()",
        ],
        ["Spaarke.Rules: pure rules"] =
        [
            "Spaarke.Rules.Evaluation.Cycles.InstructionWalk::EndsAt(String, Nullable`1)",
            "Spaarke.Rules.Evaluation.Cycles.InstructionWalk::RelatedLevelThatEnds(String, Nullable`1)",
            "Spaarke.Rules.Evaluation.OpenBlock::.ctor()",
            "Spaarke.Rules.Evaluation.OpenBlock::set_BaseDate(Nullable`1)",
            "Spaarke.Rules.Evaluation.OpenBlock::set_BlockId(String)",
            "Spaarke.Rules.Evaluation.OpenBlock::set_Members(IReadOnlyList`1)",
            "Spaarke.Rules.Evaluation.OpenBlock::set_RuleKey(String)",
            "Spaarke.Rules.Evaluation.OpenBlock::set_RuleVersion(Int32)",
            "Spaarke.Rules.Evaluation.OpenBlockMember::.ctor()",
            "Spaarke.Rules.Evaluation.OpenBlockMember::set_CompletionDate(Nullable`1)",
            "Spaarke.Rules.Evaluation.OpenBlockMember::set_DueDate(Nullable`1)",
            "Spaarke.Rules.Evaluation.OpenBlockMember::set_MemberKey(String)",
            "Spaarke.Rules.Plans.IntentId::Compute(String, String, Int32, IntentKind, String)",
        ],
        ["Dataverse SDK: a query with named columns"] =
        [
            "Microsoft.Xrm.Sdk.Query.ColumnSet::.ctor(String[])",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::.ctor(LogicalOperator)",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::AddCondition(String, ConditionOperator, Object[])",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::AddFilter(FilterExpression)",
            "Microsoft.Xrm.Sdk.Query.FilterExpression::AddFilter(LogicalOperator)",
            "Microsoft.Xrm.Sdk.Query.LinkEntity::get_LinkCriteria()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::.ctor(String)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::get_Criteria()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_ColumnSet(ColumnSet)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_NoLock(Boolean)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_TopCount(Nullable`1)",
        ],
        ["Dataverse SDK: the pages of a query"] =
        [
            "Microsoft.Xrm.Sdk.EntityCollection::.ctor(IList`1)",
            "Microsoft.Xrm.Sdk.EntityCollection::get_PagingCookie()",
            "Microsoft.Xrm.Sdk.Query.PagingInfo::.ctor()",
            "Microsoft.Xrm.Sdk.Query.PagingInfo::set_Count(Int32)",
            "Microsoft.Xrm.Sdk.Query.PagingInfo::set_PageNumber(Int32)",
            "Microsoft.Xrm.Sdk.Query.PagingInfo::set_PagingCookie(String)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::get_EntityName()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::get_TopCount()",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_Criteria(FilterExpression)",
            "Microsoft.Xrm.Sdk.Query.QueryExpression::set_PageInfo(PagingInfo)",
        ],
        ["Dataverse SDK: the values of a row that was read, and a fault's code"] =
        [
            "Microsoft.Xrm.Sdk.BaseServiceFault::get_ErrorCode()",
            "Microsoft.Xrm.Sdk.DataCollection`2::TryGetValue(TKey, TValue&)",
            "Microsoft.Xrm.Sdk.Entity::Contains(String)",
            "Microsoft.Xrm.Sdk.Entity::get_Attributes()",
            "Microsoft.Xrm.Sdk.Entity::GetAttributeValue(String)",
            "Microsoft.Xrm.Sdk.Entity::get_Id()",
            "Microsoft.Xrm.Sdk.Entity::get_Item(String)",
            "Microsoft.Xrm.Sdk.EntityCollection::get_Entities()",
            "Microsoft.Xrm.Sdk.EntityCollection::get_MoreRecords()",
            "Microsoft.Xrm.Sdk.EntityReference::get_Id()",
            "Microsoft.Xrm.Sdk.OptionSetValue::get_Value()",
        ],
        ["Logger: an information, a warning or an error without an exception"] =
        [
            "Microsoft.Extensions.Logging.LoggerExtensions::LogError(ILogger, String, Object[])",
            "Microsoft.Extensions.Logging.LoggerExtensions::LogWarning(ILogger, String, Object[])",
        ],
        ["NodaTime: a moment as a date, and a stored date or moment as one"] =
        [
            "NodaTime.Instant::FromDateTimeUtc(DateTime)",
            "NodaTime.Instant::ToDateTimeUtc()",
            "NodaTime.LocalDate::.ctor(Int32, Int32, Int32)",
        ],
        ["Whether an event is ordinary: what its Access Permission means, and the lookups that file it"] =
        [
            "Spaarke.Dataverse.Invariants.AccessPermissionLevels::RankOf(Nullable`1)",
            "Spaarke.Dataverse.Invariants.RecordFilingLookups::get_ByTable()",
        ],
    };

    /// <summary>Platform type → the members of it the library may use (any overload). A type listed here and no longer used fails.</summary>
    internal static readonly IReadOnlyDictionary<string, string> PlatformMembers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["System.ArgumentException"] = ".ctor",
        ["System.ArgumentNullException"] = ".ctor ThrowIfNull",
        ["System.Array"] = "Empty SetValue",
        ["System.Collections.Frozen.FrozenDictionary`2"] = "get_Item",
        ["System.Collections.Generic.CollectionExtensions"] = "GetValueOrDefault",
        ["System.Collections.Generic.Dictionary`2"] = ".ctor Add ContainsKey GetEnumerator Remove TryAdd TryGetValue get_Item get_Keys get_Values set_Item",
        ["System.Collections.Generic.Dictionary`2+Enumerator"] = "MoveNext get_Current",
        ["System.Collections.Generic.Dictionary`2+ValueCollection"] = "GetEnumerator",
        ["System.Collections.Generic.Dictionary`2+ValueCollection+Enumerator"] = "MoveNext get_Current",
        ["System.Collections.Generic.EqualityComparer`1"] = "Equals GetHashCode get_Default",
        ["System.Collections.Generic.HashSet`1"] = ".ctor Add Contains UnionWith get_Count",
        ["System.Collections.Generic.ICollection`1"] = "Contains CopyTo",
        ["System.Collections.Generic.IEnumerable`1"] = "GetEnumerator",
        ["System.Collections.Generic.IEnumerator`1"] = "get_Current",
        ["System.Collections.Generic.IList`1"] = "IndexOf",
        ["System.Collections.Generic.IReadOnlyCollection`1"] = "get_Count",
        ["System.Collections.Generic.IReadOnlyDictionary`2"] = "ContainsKey TryGetValue get_Item get_Keys get_Values",
        ["System.Collections.Generic.IReadOnlyList`1"] = "get_Item",
        ["System.Collections.Generic.IReadOnlySet`1"] = "Contains",
        ["System.Collections.Generic.KeyValuePair`2"] = "Deconstruct get_Key get_Value",
        ["System.Collections.Generic.List`1"] = ".ctor Add AddRange Contains CopyTo GetEnumerator IndexOf RemoveAll ToArray get_Count get_Item",
        ["System.Collections.Generic.List`1+Enumerator"] = "MoveNext get_Current",
        ["System.Collections.ICollection"] = "CopyTo",
        ["System.Collections.IEnumerable"] = "GetEnumerator",
        ["System.Collections.IEnumerator"] = "MoveNext",
        ["System.Collections.IList"] = "Contains IndexOf",
        ["System.Collections.ObjectModel.Collection`1"] = "get_Count get_Item",
        ["System.DateOnly"] = "FromDateTime ParseExact ToString get_MaxValue get_MinValue op_Equality op_GreaterThanOrEqual op_LessThan op_LessThanOrEqual",
        ["System.DateTime"] = "SpecifyKind ToString get_Day get_Month get_Year op_LessThan",
        ["System.Exception"] = ".ctor GetType get_InnerException",
        ["System.FormatException"] = ".ctor",
        ["System.Func`2"] = ".ctor Invoke",
        ["System.Globalization.CultureInfo"] = "get_InvariantCulture",
        ["System.Guid"] = ".ctor ParseExact ToString TryParse op_Equality op_Inequality",
        ["System.IDisposable"] = "Dispose",
        ["System.IndexOutOfRangeException"] = ".ctor",
        ["System.InvalidOperationException"] = ".ctor",
        ["System.Linq.Enumerable"] = "All Any Append Cast Chunk Concat Contains Count Distinct DistinctBy FirstOrDefault GroupBy Max Min OfType OrderBy OrderByDescending Range Reverse Select SelectMany Take ThenBy ThenByDescending ToArray ToDictionary ToHashSet ToList ToLookup Union Where",
        ["System.Linq.IGrouping`2"] = "get_Key",
        ["System.Linq.ILookup`2"] = "get_Item",
        ["System.Math"] = "Max Min",
        ["System.MemoryExtensions"] = "AsSpan",
        ["System.NotSupportedException"] = ".ctor",
        ["System.Nullable`1"] = ".ctor GetValueOrDefault get_HasValue get_Value",
        ["System.Object"] = ".ctor Equals ToString",
        ["System.Predicate`1"] = ".ctor",
        ["System.ReadOnlySpan`1"] = ".ctor CopyTo get_Length",
        ["System.Reflection.MemberInfo"] = "get_Name",
        ["System.Runtime.CompilerServices.AsyncTaskMethodBuilder"] = "AwaitUnsafeOnCompleted Create SetException SetResult Start get_Task",
        ["System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1"] = "AwaitUnsafeOnCompleted Create SetException SetResult Start get_Task",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable"] = "GetAwaiter",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter"] = "GetResult get_IsCompleted",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1"] = "GetAwaiter",
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter"] = "GetResult get_IsCompleted",
        ["System.Runtime.CompilerServices.DefaultInterpolatedStringHandler"] = ".ctor AppendFormatted AppendLiteral ToStringAndClear",
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = "EnsureSufficientExecutionStack",
        ["System.Security.Cryptography.SHA256"] = "HashData",
        ["System.ServiceModel.FaultException`1"] = "get_Detail",
        ["System.Span`1"] = ".ctor Slice op_Implicit",
        ["System.String"] = "Concat Contains Equals IsNullOrEmpty IsNullOrWhiteSpace Join StartsWith ToLowerInvariant Trim op_Equality op_Inequality",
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
        ["System.Threading.Tasks.Task"] = "ConfigureAwait FromResult",
        ["System.Threading.Tasks.Task`1"] = "ConfigureAwait",
        ["System.Type"] = "GetTypeFromHandle op_Equality",
        ["System.ValueTuple`2"] = ".ctor",
        ["System.ValueTuple`3"] = ".ctor",
        ["System.ValueTuple`4"] = ".ctor",
        ["System.Xml.Linq.XAttribute"] = ".ctor",
        ["System.Xml.Linq.XElement"] = ".ctor",
        ["System.Xml.Linq.XName"] = "op_Implicit",
    };

    internal static readonly IReadOnlySet<string> PlatformFields = new HashSet<string>(StringComparer.Ordinal) { "System.Guid::Empty", "System.String::Empty",
        // Not the platform's: the shared taxonomy of core records, whose lookups also file an event (task 414c).
        "Spaarke.Dataverse.CoreAncestorTaxonomy::CoreAncestorLookups" };

    internal static readonly IReadOnlySet<string> Tables = Words(
        "sprk_iprenewal sprk_decisionrecord systemuser "
        // The facts of a page of rights (IpFactPageReader), and the team a run finds first (IpSecureTeam).
        + "sprk_ipright sprk_ipfamily sprk_iprightlink sprk_iptrademarkclass sprk_ipdesignitem sprk_ipownership sprk_ipwizardrun "
        + "sprk_countryregion_ref sprk_ipstage_ref sprk_ipclosedreason_ref sprk_iplinktype_ref sprk_ipfilingtype_ref businessunit team "
        // The Actions and Tasks about a page of rights, and their types (RulesEventPageReader).
        + "sprk_event sprk_eventtype_ref");

    internal static readonly IReadOnlySet<string> Columns = Words(
        "sprk_iprenewalid sprk_rightid sprk_designitemid sprk_periodnumber sprk_periodscovered sprk_outcome "
        + "sprk_decisionrecordid sprk_actioncode sprk_regardingipright sprk_confirmedby sprk_factsnapshot "
        + "createdby createdon createdonbehalfby modifiedby modifiedonbehalfby systemuserid applicationid "
        // The ids rights and families are found by, a wizard run's three columns, and those the restricted records' team is found by.
        + "sprk_iprightid sprk_ipfamilyid sprk_runid sprk_regardingipfamily businessunitid name teamtype isdefault "
        // Whether an event may be read (RulesEventColumns.RestrictionColumns; the lookups that file it come from the two shared lists).
        + "sprk_eventid sprk_accesspermission owningteam owninguser sprk_engineright sprk_sourceaction versionnumber "
        // What it says (RulesEventColumns.FactColumns), and its type. RulesEventColumnGuardTests holds what is never asked.
        + "sprk_eventtypecode sprk_eventtype_refid sprk_catalogkind sprk_source sprk_basedate sprk_duedate sprk_finalduedate sprk_completeddate "
        + "sprk_rulekey sprk_ruleversion sprk_releaseid sprk_contenthash sprk_engineversion sprk_calendarversion sprk_blockid sprk_memberkey "
        + "sprk_closuregroup sprk_intentkey sprk_createdbyperson statecode statuscode");

    /// <summary>The columns only the facts of a right are made from (<c>IpFactRows</c>): each stands in a list there and in the function next to it.</summary>
    internal static readonly IReadOnlySet<string> FactColumns = Words(
        "sprk_affectsfilingdeadline sprk_affectsterm sprk_allowancedate sprk_annuityproviderid sprk_applicationnumbernorm "
        + "sprk_approvedbycontactid sprk_approvedbyuserid sprk_approvedtofileon sprk_claimed sprk_claimscount sprk_clientid "
        + "sprk_closedreasonid sprk_code sprk_contactid sprk_contentversion sprk_continuedinlaterfilings sprk_designationdate "
        + "sprk_earliestprioritydate sprk_entitysize sprk_expirydate sprk_familyid sprk_filingbasis sprk_filingbatchid sprk_filingdate "
        + "sprk_filingkind sprk_filingtypeid sprk_firstfilingrightid sprk_firstusedate sprk_firstuseincommercedate sprk_fromdate "
        + "sprk_fromrightid sprk_grantdate sprk_identitydiscriminator sprk_identitynumbernorm sprk_inheritedfromfamily "
        + "sprk_inheritsdatesfromparent sprk_internationalnumbernorm sprk_iptype sprk_itemnumber sprk_kindofmark sprk_languagecode "
        + "sprk_lifecycle sprk_linktypeid sprk_locarnoclass sprk_markform sprk_maxclasses sprk_nationalphaseentrydate "
        + "sprk_nextrenewaldate sprk_niceclass sprk_niceedition sprk_officeid sprk_officekind sprk_oneclassperapplication "
        + "sprk_onedesignperapplication sprk_organizationid sprk_outsidedate sprk_outsidenumbernorm sprk_outsideofficeid "
        + "sprk_ownershiprole sprk_paidon sprk_parentrightid sprk_priorityclaim sprk_publicationdate sprk_publicationnumbernorm sprk_recordedatofficedate "
        + "sprk_registrationdate sprk_registrationnumbernorm sprk_renewalhandledatparent sprk_renewalinstruction "
        + "sprk_renewalinstructionfromperiod sprk_renewalscope sprk_renewalservicestartdate sprk_route sprk_sharepercent sprk_st27state "
        + "sprk_st3code sprk_stageid sprk_status sprk_subtype sprk_targetfilingdate sprk_todate sprk_torightid sprk_treatyepc "
        + "sprk_treatyeu sprk_treatyhague sprk_treatymadrid sprk_treatyparis sprk_treatypct sprk_treatyup");

    /// <summary>The other lower-case texts: parts of the paths of the facts a right is judged by, and the XML names of <c>WriterCreatedRecord.FetchXmlFilter</c>;
    /// the start of the key text of a reinstatement's record; and the names of arguments in an exception.</summary>
    internal static readonly IReadOnlySet<string> OtherWords = Words(
        "allowance and attribute claimed classes code condition date dates designation designations direction entities eq expiry facts family fee "
        + "filing filter flags grant id inherited kind language lifecycle links logger none null numbers office operator outside parent parties "
        + "planning publication registration reinstatement renewal role share source stage status treaties type value "
        + "me proof query references reinstatements")
        .Append("ip-reinstate-dr-sprk_ipright-").ToHashSet(StringComparer.Ordinal);

    /// <summary>Every parameter, settable property and field through which a caller chooses columns or conditions, or that has the form of one, and what it is.</summary>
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
        ["ApplicationDecisionRecord.Columns"] = "the columns that check reads, for a reader's query (StaticData)",
        ["IpReinstatementRecord.Columns"] = "the columns that check reads (StaticData)",
        ["IpFactRows.RightColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.FilingDateParentColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.LinkColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.OfficeColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.StageColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.ClosedReasonColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.LinkTypeColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.FilingTypeColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.FamilyColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.ClassColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.DesignItemColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.RenewalColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.OwnershipColumns"] = "the columns of one table, for a reader's query (StaticData)",
        ["IpFactRows.Ref(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpFactRows.Opt(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpFactRows.Date(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpFactRows.Str(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpFactRows.Int(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpFactRows.Flag(column)"] = "which column of a row that was read gives the value; private, and the functions of IpFactRows name it (FactColumns)",
        ["IpRenewalHistorySource.Columns"] = "the columns the judge needs, for a reader's query (StaticData)",
        ["IpFactPageReader.FamiliesAsync(columns)"] = "private; one family column, or the family's list of IpFactRows",
        ["IpFactPageReader.IdOf(column)"] = "which column of a row that was read names a record; private",
        ["IpFactPageReader.LinksAsync(columns)"] = "private; a link's two ends, or the link's list of IpFactRows",
        ["IpFactPageReader.Where(column)"] = "which column holds one of the ids; private",
        ["IpFactPageReader.WhereAsync(columns)"] = "private; the reader's own lists, and those of IpFactRows",
        ["IpFactPageReader.WhereAsync(filters)"] = "private; conditions on ids that the reader makes itself",
        ["IpFactPageReader.WhereAsync(table)"] = "private; a table of Tables",
        ["RulesEventPageReader.AskAsync(filter)"] = "private; conditions that the reader makes itself",
        ["RulesEventPageReader.IdOf(column)"] = "which column of a row that was read names a record; private",
        ["RulesEventPageReader.In(column)"] = "which column holds one of the ids; private",
        ["RulesEventPageReader.MayStand(filing)"] = "one entry of the shared filing lists, compared with a row that was read; no read",
        ["RulesEventPageReader.RowsAsync(columns)"] = "private; the two lists of RulesEventColumns",
        ["RulesEventPageReader.RowsAsync(filter)"] = "private; conditions that the reader makes itself",
        ["RulesEventPageReader.Where(column)"] = "which of the two links names a right of the page; private",
        ["RulesEventRow.Date(column)"] = "which column of a row that was read gives the value; private",
        ["RulesEventRow.IdOf(column)"] = "which column of a row that was read gives the value; private",
        ["RulesEventRow.Text(column)"] = "which column of a row that was read gives the value; private",
        ["IpFactReadProof.Require(failing)"] = "the names of columns for an exception, no read",
        ["IpFactReadProof.Require(table)"] = "the name of a table for an exception, no read",
        ["IpFactReferenceTables.Named(table)"] = "the name of a table for an exception, no read",
        ["IpSecureTeam.FirstTwoAsync(query)"] = "private; the two queries of this class",
        ["IpSecureTeam.One(table)"] = "the name of a table for an exception, no read",
        ["WholeRead.ByIdsAsync(columns)"] = "the columns of rows at known ids; its callers are in the library and pass a list of Columns or FactColumns",
        ["WholeRead.ByIdsAsync(idColumn)"] = "the column of the row's own id",
        ["WholeRead.ByIdsAsync(table)"] = "a table of Tables; its callers are in the library",
        ["WholeRead.NotWhole(query)"] = "the query whose table an exception names, no read",
        ["WholeRead.RowsAsync(query)"] = "a query of the library, or of the shared rule on ordinary rights, sent as it is but page by page",
        ["WholeReadService.RetrieveAsync(columns)"] = "handed on as they are",
        ["WholeReadService.RetrieveAsync(entityLogicalName)"] = "handed on as it is",
        ["WholeReadService.RetrieveMultipleAsync(query)"] = "handed to WholeRead.RowsAsync; one with a top is sent as it is",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.AssociateAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.BulkUpdateAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.BulkUpdateAsync(updates)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.DeleteAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.GetCollectionNavigationAsync(parentEntityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.GetEntitySetNameAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.GetLookupNavigationAsync(childEntityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.RetrieveByAlternateKeyAsync(columns)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.RetrieveByAlternateKeyAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.RetrieveMultipleAsync(fetch)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.UpdateAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.UpdateAsync(fields)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.UpdateIfRowVersionMatchesAsync(entityLogicalName)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["WholeReadService.Spaarke.Dataverse.IGenericEntityService.UpdateIfRowVersionMatchesAsync(fields)"] = "part of the Dataverse service that the library does not use: throws, reads and writes nothing",
        ["IpWizardRunRows.Columns"] = "the three columns of a wizard run, for its reader's query (StaticData)",
        ["IpLastingReinstatement.Records"] = "the ids of the records that were judged, each with its code, no columns",
        ["Found.Records"] = "the same",
        ["Found.OlderNotTrusted"] = "the same, of the older records",
        ["NotTrusted.Records"] = "the same",
    };

    /// <summary>Every static field that is not a constant or a readonly simple value, and why it holds constant data.</summary>
    internal static readonly IReadOnlyDictionary<string, string> StaticData = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ApplicationDecisionRecord.Columns"] = "the names of the columns the check reads, written once in code; its readers copy them into a query",
        ["IpReinstatementRecord.Columns"] = "the names of the columns the check reads, written once in code; its reader copies them into a query",
        ["IpRenewalHistorySource.Columns"] = "the names of the columns the judge needs, written once in code; its readers copy them into a query",
        ["IpFactRows.RightColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.FilingDateParentColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.LinkColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.OfficeColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.StageColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.ClosedReasonColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.LinkTypeColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.FilingTypeColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.FamilyColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.ClassColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.DesignItemColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.RenewalColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactRows.OwnershipColumns"] = "the names of the columns a fact is made from, written once in code; its readers copy them into a query",
        ["IpFactPageReader.LinkEndColumns"] = "the names of a link's two ends, written once in code; private",
        ["IpFactPageReader.PriorityClaimRightColumns"] = "the names of a right's parent and filing type, written once in code; private",
        ["IpFactPageReader.PriorityClaimLinkColumns"] = "the names of a link's two ends, its type and whether it is claimed, written once in code; private",
        ["IpWizardRunRows.Columns"] = "the names of the three columns of a wizard run, written once in code; its reader copies them into a query",
        ["OpenBlockGrouping.NotOpenStatuses"] = "the statuses of a Task that is not open, written once in code; open for reading only",
        ["IpFactFilingDateParents.None"] = "the value for \"no parents were read\": two empty sets, open for reading only",
    };

    /// <summary>What can be implemented or overridden outside the library: what it is → the interfaces ("interface Name") and the abstract or virtual members
    /// ("Type::Member(parameter types)").</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Openings = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["A renewal row as the judge reads it: a caller's own row type gives its stored values"] =
        [
            "interface IIpRenewalHistoryRow",
            "IIpRenewalHistoryRow::get_CreatedBy()",
            "IIpRenewalHistoryRow::get_CreatedOnBehalfBy()",
            "IIpRenewalHistoryRow::get_DesignItemId()",
            "IIpRenewalHistoryRow::get_Id()",
            "IIpRenewalHistoryRow::get_Outcome()",
            "IIpRenewalHistoryRow::get_PeriodNumber()",
            "IIpRenewalHistoryRow::get_PeriodsCovered()",
            "IIpRenewalHistoryRow::get_RightId()",
        ],
        ["The answer about a reinstatement: its kinds are nested in it, and its own constructor is private"] =
        [
            "IpLastingReinstatement::get_Records()",
            "IpLastingReinstatement::get_SkippedThroughPeriod()",
            "IpLastingReinstatement::set_Records(IReadOnlyList`1)",
        ],
    };

    /// <summary>One place where the BFF, or a reader of the library itself, passes columns to the library: the file, what it passes, and the file that declares that list.</summary>
    internal sealed record ColumnCaller(string File, string Method, string Argument, string DeclaredIn);

    private const string Library = "src/server/shared/Spaarke.Rules.Data/";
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
        new(Ip + "Renewals/IpRenewalReadRights.cs", "ReadRowsAsync", "[IpRenewalPeriodWriter.RightColumn]", Ip + "Renewals/IpRenewalReadRights.cs"),
        new(W5, "ReadRowsAsync", "RowColumns", W5),
        new(W5, "ReadRowAsync", "columns", W5),
        new(W3, "ReadRowsAsync", "RowColumns", W3),
        new(RowReader, "ReadRowAsync", "ValueColumns", RowReader),
        new(RowReader, "ReadRowsAsync", "RowColumns", RowReader),
        new(RowReader, "ReadRowsAsync", "CheckColumns", RowReader),
        new(RowReader, "ReadRowAsync", "RowColumns", RowReader),
        new(Library + "IpFactPageReader.cs", "ReadRowsAsync", "IpFactRows.RenewalColumns", Library + "IpFactRows.cs"),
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
            .Concat(surface.Texts.Where(t => CouldBeAName.IsMatch(t) && !Tables.Contains(t) && !Columns.Contains(t) && !FactColumns.Contains(t) && !OtherWords.Contains(t)).Select(t => $"name: {t}"))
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
            .Concat(Tables.Concat(Columns).Concat(FactColumns).Concat(OtherWords).Except(surface.Texts).Select(t => $"name: {t}"))
            .Order(StringComparer.Ordinal).ToList();
    }

    private static readonly Regex ColumnLikeName = new(@"(?i:columns?|attributes?|fields?|tables?|entit(?:y|ies)names?|logicalnames?|select|fetchxml|query)$", RegexOptions.CultureInvariant);

    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Every parameter ("Type.Method(parameter)"), settable property and field ("Type.Member") that can carry the columns or the conditions of a read: a set of
    /// texts, a part of a query, or one text named like a column or a table. An <c>out</c> parameter brings nothing in; the compiler's own members and a property's setter stand beside the member they belong to.</summary>
    internal static List<string> ColumnParametersOf(IReadOnlyList<Type> types)
    {
        static IEnumerable<Type> PartsOf(Type type) => (type.HasElementType ? PartsOf(type.GetElementType()!) : [])
            .Concat(type.IsGenericType ? type.GetGenericArguments().SelectMany(PartsOf) : []).Append(type);
        static bool CarriesColumns(string name, Type type) =>
            PartsOf(type).Any(t => t.Namespace == typeof(ColumnSet).Namespace && t != typeof(ConditionOperator) && t != typeof(LogicalOperator))
            || (type != typeof(string) && PartsOf(type).Contains(typeof(string)))
            || (type == typeof(string) && ColumnLikeName.IsMatch(name));
        return types.Where(t => !t.FullName!.Contains('<', StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared))
                .Where(m => !m.Name.Contains('<', StringComparison.Ordinal) && !m.Name.StartsWith("set_", StringComparison.Ordinal))
                .SelectMany(m => m.GetParameters().Where(p => !p.IsOut && CarriesColumns(p.Name!, p.ParameterType)).Select(p => $"{t.Name.Split('`')[0]}.{m.Name}({p.Name})")))
            .Concat(RulesDataLibrary.SettableMembers(types).Where(m => CarriesColumns(m.Member, m.Type)).Select(m => m.Name))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The simple values: a readonly field of one cannot change.</summary>
    private static bool IsSimple(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid) || type == typeof(DateOnly) || type == typeof(TimeOnly)
        || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) || (Nullable.GetUnderlyingType(type) is { } of && IsSimple(of));

    /// <summary>Whether the compiler made <paramref name="field"/> for a constant or for code: all of the class in which it puts the values of
    /// lists written in code (no source can write there), and, in the class it makes for lambdas or for methods used as delegates, the one object of that class and the
    /// delegate of code that captures nothing.</summary>
    private static bool IsCompilerData(FieldInfo field)
    {
        var holder = field.DeclaringType!;
        return holder.Name == "<PrivateImplementationDetails>"
            || (holder.IsNested && holder.Name.StartsWith("<>c", StringComparison.Ordinal) && !holder.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)
                && ((field.Name == "<>9" && field.IsInitOnly) || (field.Name.StartsWith("<>9__", StringComparison.Ordinal) && typeof(Delegate).IsAssignableFrom(field.FieldType))))
            || (holder.IsNested && holder.Name.StartsWith("<>O", StringComparison.Ordinal) && typeof(Delegate).IsAssignableFrom(field.FieldType));
    }

    /// <summary>The static fields of <paramref name="types"/> that can hold state: each one that is not readonly, and each readonly one that is no simple value ("Type.Field").
    /// A constant and what the compiler makes for constants and lambdas (<see cref="IsCompilerData"/>) hold none.</summary>
    internal static (List<string> NotReadonly, List<string> Readonly) StaticFieldsOf(IEnumerable<Type> types)
    {
        var fields = types.SelectMany(t => t.GetFields(Declared)).Where(f => f.IsStatic && !f.IsLiteral && !IsCompilerData(f)).ToList();
        return (Names(fields.Where(f => !f.IsInitOnly)), Names(fields.Where(f => f.IsInitOnly && !IsSimple(f.FieldType))));

        static List<string> Names(IEnumerable<FieldInfo> fields) =>
            fields.Select(f => $"{f.DeclaringType!.Name.Split('`')[0]}.{f.Name}").Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>What code outside can implement or override in <paramref name="types"/>: every interface with its members, and every abstract or virtual member (an override
    /// that is not sealed too) of a type that is not sealed. The members the compiler writes for a record are left out.</summary>
    internal static List<string> OpeningsOf(IEnumerable<Type> types)
    {
        var open = types.Where(t => !t.FullName!.Contains('<', StringComparison.Ordinal) && !t.IsSealed).ToList();
        return open.Where(t => t.IsInterface).Select(t => $"interface {t.Name.Split('`')[0]}")
            .Concat(open.SelectMany(t => t.GetMethods(Declared).Where(m => m.IsVirtual && !m.IsFinal && !IsWrittenForARecord(m))
                .Select(m => $"{t.Name.Split('`')[0]}::{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")))
            .Distinct().Order(StringComparer.Ordinal).ToList();

        // The accessors of a property without a body are the compiler's as well; the property is not.
        static bool IsWrittenForARecord(MethodInfo method) =>
            method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) && (!method.IsSpecialName || method.Name == "get_EqualityContract");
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
        Assert.Empty(Tables.Intersect(Columns).Concat(Tables.Intersect(OtherWords)).Concat(Columns.Intersect(OtherWords)).Concat(FactColumns.Intersect(Tables.Concat(Columns).Concat(OtherWords))));
    }

    [Fact(DisplayName = "414c: every parameter, settable property and field of Spaarke.Rules.Data through which a caller chooses columns or conditions is listed")]
    public void EveryColumnParameter_IsListed() =>
        AssertExact(ColumnParameters.Keys, ColumnParametersOf(RulesDataLibrary.Types));

    /// <summary>The list and the library have the same entries, each once; the message names every one that is on one side only.</summary>
    private static void AssertExact(IEnumerable<string> listed, IReadOnlyList<string> found)
    {
        var expected = listed.ToList();
        Assert.True(found.Except(expected).Concat(expected.Except(found)).ToList() is [],
            $"Not listed (see Maintenance):\n  {string.Join("\n  ", found.Except(expected))}\nListed but not there (remove it):\n  {string.Join("\n  ", expected.Except(found))}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), found);
    }

    [Fact(DisplayName = "414c: Spaarke.Rules.Data has no static field that can hold state, but for the listed constant data")]
    public void TheLibrary_KeepsNothing()
    {
        var (notReadonly, constantData) = StaticFieldsOf(RulesDataLibrary.Types);

        Assert.True(notReadonly.Count == 0, "A static field that is not readonly keeps what a call left in it:\n  " + string.Join("\n  ", notReadonly));
        AssertExact(StaticData.Keys, constantData);
        Assert.All(StaticData, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));
    }

    [Fact(DisplayName = "414c: every interface and every abstract or virtual member of Spaarke.Rules.Data is listed: an implementation outside it runs in its flow")]
    public void EveryOpening_IsListed() =>
        Assert.Equal(Openings.Values.SelectMany(m => m).Order(StringComparer.Ordinal), OpeningsOf(RulesDataLibrary.Types));

    private static readonly Regex ColumnCall = new(@"\bIpRenewalHistorySource\s*\.\s*(?<method>Read(?:Rows|Row|RowsAt)Async)\b(?<call>\s*\()?", RegexOptions.CultureInvariant);

    /// <summary>"file method argument" of every use of the three reads in <paramref name="code"/> (path → comment-free code); the argument is the third.</summary>
    internal static List<string> ColumnCallsIn(IReadOnlyDictionary<string, string> code) =>
        code.SelectMany(f => ColumnCall.Matches(f.Value).Select(m =>
            $"{f.Key} {m.Groups["method"].Value} {(m.Groups["call"].Success ? ArgumentAt(f.Value, m.Index + m.Length, 2) : "not called here")}"))
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>The argument with index <paramref name="number"/> of the call whose arguments start at <paramref name="at"/>, its spaces made one.</summary>
    internal static string ArgumentAt(string code, int at, int number)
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

    [Fact(DisplayName = "414c: every caller that passes columns to the renewal reads of Spaarke.Rules.Data is listed with the list it passes, and the guard on a renewal's columns sees the names of that list")]
    public void EveryColumnCaller_IsListed_AndItsNamesAreSeen()
    {
        var code = SourceScan.ServerSourceFiles()
            .ToDictionary(f => SourceScan.Relative(f).Replace('\\', '/'), f => SourceScan.CodeText(SourceScan.ReadLines(f)), StringComparer.Ordinal);
        Assert.Equal(ColumnCallers.Select(c => $"{c.File} {c.Method} {c.Argument}").Order(StringComparer.Ordinal), ColumnCallsIn(code));

        // The compiled code knows no other caller (one that hides the type behind an alias, or keeps the read as a delegate).
        var compiled = IlCallScan.MethodReferences(typeof(Program).Assembly.GetTypes().Concat(RulesDataLibrary.Types))
            .Where(r => r.Target.DeclaringType == typeof(IpRenewalHistorySource) && ColumnParameters.ContainsKey($"{nameof(IpRenewalHistorySource)}.{r.Target.Name}(columns)"))
            .Select(r => IlCallScan.Outermost(r.Caller).Name).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(ColumnCallers.Select(c => Path.GetFileName(c.File).Split('.')[0]).Distinct().Order(StringComparer.Ordinal), compiled);

        foreach (var caller in ColumnCallers)
        {
            // The list is declared where the entry says, or the method itself is handed one by its own file. Names written at the call are the entry itself.
            var list = caller.Argument.Split('.')[^1];
            if (!NamesAtTheCall.IsMatch(caller.Argument) || caller.File != caller.DeclaredIn)
                Assert.Matches(new Regex($@"\b(?:string\[\]|IReadOnlyList<string>)\s+{list}\b", RegexOptions.CultureInvariant), code[caller.DeclaredIn]);
            // A name in that list, and one written at the call, is a name the column guard reads.
            foreach (var file in new[] { caller.File, caller.DeclaredIn })
                Assert.Contains("sprk_decisionreason", IpRenewalW5ColumnGuardTests.ColumnsSeen(file, code[file] + "\nvar planted = \"sprk_decisionreason\";"));
        }
    }

    /// <summary>A list written at the call that holds only names: texts, or the <c>...Column</c> constant of a type. Not a spread, a variable or a call.</summary>
    private static readonly Regex NamesAtTheCall = new(
        @"^\[(?:""\w+""|\w+\.\w+Column)(?:, (?:""\w+""|\w+\.\w+Column))*\]$", RegexOptions.CultureInvariant);

    [Theory(DisplayName = "414c controls, a list at the call: names only are the entry itself; a spread, a variable, a call and a list of columns are not")]
    [InlineData("[IpRenewalPeriodWriter.RightColumn]", true)]
    [InlineData("[\"sprk_periodnumber\", IpRenewalPeriodWriter.RightColumn]", true)]
    [InlineData("[.. Shared.Columns]", false)]
    [InlineData("[column]", false)]
    [InlineData("[Other(1, 2)]", false)]
    [InlineData("[IpRenewalPeriodWriter.RightColumn, .. Shared.Columns]", false)]
    [InlineData("RowColumns", false)]
    public void NamesAtTheCall_Controls(string argument, bool names) => Assert.Equal(names, NamesAtTheCall.IsMatch(argument));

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
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: sprk_decisionreason")]
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: accessmode")]
    [InlineData(typeof(SurfaceNamesAnotherColumn), "name: _sprk_paidby_value")]
    [InlineData(typeof(SurfaceNamesAnotherTable), "name: sprk_matter")]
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
        Assert.Equal(
            ["SurfaceIsHandedColumns.Attribute", "SurfaceIsHandedColumns.Columns", "SurfaceIsHandedColumns.Criteria", "SurfaceIsHandedColumns.Names", "SurfaceIsHandedColumns.Table"],
            ColumnParametersOf([typeof(SurfaceIsHandedColumns)]));
        Assert.Equal(["SurfacePositionalColumns..ctor(Columns)"], ColumnParametersOf([typeof(SurfacePositionalColumns)]));
        Assert.Empty(ColumnParametersOf([typeof(SurfaceChoosesItsOwnColumns)]));
    }

    [Fact(DisplayName = "414c control: a static field that is not readonly, and a readonly collection, cache, Lazy, weak table, delegate and object fire; a constant, a simple value, a list written in code and a lambda do not")]
    public void StaticFields_Controls()
    {
        var (notReadonly, open) = StaticFieldsOf(IlCallScan.WithNested(typeof(SurfaceKeepsInAField)));
        Assert.Equal(["SurfaceKeepsInAField.<Last>k__BackingField", "SurfaceKeepsInAField._count", "SurfaceKeepsInAField._ofThisThread"], notReadonly);
        Assert.Equal(
            ["SurfaceKeepsInAField.Any", "SurfaceKeepsInAField.Cache", "SurfaceKeepsInAField.Later", "SurfaceKeepsInAField.Names", "SurfaceKeepsInAField.OfARow", "SurfaceKeepsInAField.Rows", "SurfaceKeepsInAField.Runs"],
            open);

        // With the types the compiler makes for them: the class of a lambda, the class of a method used as a delegate, and the values of a list.
        var made = IlCallScan.WithNested(typeof(SurfaceKeepsNothing)).ToList();
        Assert.Contains(made, t => t.Name == "<>c");
        Assert.Contains(made, t => t.Name == "<>O");
        var values = typeof(SurfaceKeepsNothing).Assembly.GetType("<PrivateImplementationDetails>", throwOnError: true)!;
        var (none, noneOpen) = StaticFieldsOf(made.Append(values));
        Assert.Empty(none);
        Assert.Empty(noneOpen);
    }

    [Fact(DisplayName = "414c control: a new interface and each member of it, and a new abstract, virtual and overridden member fire; a sealed type, a sealed member and what the compiler writes for a record do not")]
    public void Openings_Controls()
    {
        Assert.Equal(["ISurfaceRow::Read(Guid)", "ISurfaceRow::get_Id()", "interface ISurfaceRow"], OpeningsOf([typeof(ISurfaceRow)]));
        Assert.Equal(
            ["SurfaceIsOpen::Judge(Guid)", "SurfaceIsOpen::ToString()", "SurfaceIsOpen::get_Limit()", "SurfaceIsOpen::set_Limit(Nullable`1)"],
            OpeningsOf([typeof(SurfaceIsOpen)]));
        Assert.Empty(OpeningsOf([typeof(SurfaceIsClosed), typeof(SurfaceIsAnOpenRecord), typeof(SurfaceReadsAsListed)]));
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
    internal static ColumnSet Run() => new("sprk_decisionreason", "accessmode", "_sprk_paidby_value");
}

internal static class SurfaceNamesAnotherTable
{
    internal static QueryExpression Run() => new("sprk_matter");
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

/// <summary>MUST FIRE: columns and conditions, as an <c>init</c> property, a <c>set</c> property and a field.</summary>
internal sealed class SurfaceIsHandedColumns
{
    internal static readonly string[] Names = ["sprk_rightid"];

    internal FilterExpression? Criteria = null;

    internal IReadOnlyList<string> Columns { get; init; } = [];

    internal string? Attribute { get; set; }

    internal string? Table { get; init; }
}

/// <summary>MUST FIRE ONCE: a positional property is the parameter of its constructor.</summary>
internal sealed record SurfacePositionalColumns(IReadOnlyList<string> Columns);

/// <summary>MUST NOT FIRE: columns no caller can set, a constant, and a settable text that is no column.</summary>
internal sealed class SurfaceChoosesItsOwnColumns
{
    internal const string RightColumn = "sprk_rightid";
    private static readonly string[] Own = [RightColumn];

    internal IReadOnlyList<string> Columns => Own;

    internal string? Attribute { get; private set; }

    internal string? Language { get; init; }

    internal void Reset() => Attribute = null;
}

/// <summary>MUST FIRE: each static field that can hold state.</summary>
internal static class SurfaceKeepsInAField
{
    internal static readonly Dictionary<Guid, string> Rows = [];
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> Cache = new();
    internal static readonly string[] Names = ["sprk_rightid"];
    internal static readonly Lazy<Guid> Later = new(Guid.NewGuid);
    internal static readonly ConditionalWeakTable<Entity, object> OfARow = [];
    internal static readonly Func<int> Runs = () => ++_count;
    internal static readonly object Any = new();
    private static int _count;

    [ThreadStatic]
    private static string? _ofThisThread;

    internal static string? Last { get; set; }

    internal static void Keep(string value) => _ofThisThread = value + _ofThisThread;
}

/// <summary>MUST NOT FIRE: constants, simple values, and what the compiler makes for a list written in code, a lambda and a method used as a delegate.</summary>
internal static class SurfaceKeepsNothing
{
    internal const string Column = "sprk_rightid";
    internal static readonly Guid Id = new("10000000-0000-4000-8000-000000000001");
    internal static readonly DateOnly? First = new DateOnly(2027, 1, 1);

    internal static int Sum(IReadOnlyList<int> numbers) => numbers.Where(n => n > 0).Select(Math.Abs).Concat(new[] { 1, 2, 3, 4, 5, 6 }).Sum();
}

/// <summary>MUST FIRE: a new interface, and each of its members.</summary>
internal interface ISurfaceRow
{
    Guid Id { get; }

    bool Read(Guid rightId);
}

/// <summary>MUST FIRE: an abstract, a virtual and an overridden member of a type that is not sealed.</summary>
internal abstract class SurfaceIsOpen
{
    internal virtual int? Limit { get; init; }

    public override string ToString() => $"{Limit}";

    internal abstract bool Judge(Guid rightId);

    internal bool Judged(Guid rightId) => Judge(rightId);
}

/// <summary>MUST NOT FIRE: a sealed type that implements and overrides.</summary>
internal sealed class SurfaceIsClosed : SurfaceIsOpen, ISurfaceRow
{
    public Guid Id => Guid.Empty;

    internal override bool Judge(Guid rightId) => rightId == Id;

    public bool Read(Guid rightId) => Judged(rightId);
}

/// <summary>MUST NOT FIRE: a record with no member of its own to override.</summary>
internal record SurfaceIsAnOpenRecord(Guid Id);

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
