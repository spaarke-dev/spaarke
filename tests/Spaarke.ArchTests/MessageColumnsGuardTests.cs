using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The message columns of a communication (<see cref="RecordColumnSets.MessageColumns"/>) are written only by the services that own
/// message rows. Three guards: every column the data model names is in the set or left out here with a reason; every general record
/// writer asks the one function (<see cref="RecordTableRules.RefuseMessageColumns"/>); and only the draft writers create a
/// communication through the shared create service.
/// </summary>
/// <remarks>
/// <para><b>Which members are general writers.</b> The compiled members that ask one of the general writers' questions
/// (<see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>, <see cref="RecordTableRules.RefuseWriterOnlyTableUpdate"/>,
/// <see cref="RecordTableRules.RefuseWriterOnlyColumns"/>, <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/>).
/// <c>CoreRecordPairUpdateCheckGuardTests</c> and <c>ExternalDocumentNarrowingGuardTests</c> make every member that sends a generic
/// update ask one of them or be listed there with the reason its table or columns are fixed, so a new general writer is found by them
/// and then by this guard. Each such member asks the message question too, or is in <see cref="NotAGeneralWriter"/>.
/// <c>IGenericEntityService.UpdateAsync</c>, <c>BulkUpdateAsync</c>, <c>BulkUpdateIfRowVersionsMatchAsync</c> and <c>UpsertAsync</c>,
/// which those two do not scan, are read here from source: a call whose table is not a constant is in
/// <see cref="VariableTableUpdates"/> with its fixed columns, or asks. An upsert takes a row and no table, so each of its callers
/// is.</para>
/// <para><b>Known limits.</b> A table name held in a variable that only ever has one value reads as a variable (and is listed). A
/// hand-written HTTP request is not seen. Nor is <c>ExecuteTransactionAsync</c>: it takes a list of requests, whose rows and tables
/// are mostly built in other members than the one that sends them, so the call does not say which table it writes.</para>
/// </remarks>
public class MessageColumnsGuardTests
{
    private const string ModelDocument = "docs/data-model/sprk_communication.md";

    // ── a. The set holds every message column of the data model ─────────────────────────────────────────────────

    /// <summary>The columns of the table that are not message columns, each with the reason. A derived text twin of a listed or a
    /// message column (<c>…name</c>, <c>…yominame</c>, <c>…type</c>) is read-only in Dataverse and needs no entry.</summary>
    private static readonly IReadOnlyDictionary<string, string> LeftOut = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_name"] = "A label of the record.",
        ["sprk_privilegeclassification"] = "An assessment about the message.",

        ["sprk_communicationid"] = "The record's own key.",
        ["sprk_containerid"] = "Where the record's files are kept.",
        ["sprk_billingexport"] = "The export batch that holds the record.",

        // Filing: which record the message belongs to, and how that was decided.
        ["sprk_associationcount"] = "Filing.",
        ["sprk_associationprovenance"] = "Filing.",
        ["sprk_associationstatus"] = "Filing.",
        ["sprk_regardinganalysis"] = "Filing.",
        ["sprk_regardingbudget"] = "Filing.",
        ["sprk_regardinginvoice"] = "Filing.",
        ["sprk_regardingmatter"] = "Filing.",
        ["sprk_regardingorganization"] = "Filing.",
        ["sprk_regardingperson"] = "Filing.",
        ["sprk_regardingproject"] = "Filing.",
        ["sprk_regardingservicerequest"] = "Filing.",
        ["sprk_regardingworkassignment"] = "Filing.",
        ["sprk_regardingrecordid"] = "Filing.",
        ["sprk_regardingrecordname"] = "Filing.",
        ["sprk_regardingrecordtype"] = "Filing.",
        ["sprk_regardingrecordurl"] = "Filing.",

        // In RecordColumnSets.BffOwnedCommunicationColumns, which every general writer refuses.
        ["sprk_sentby"] = BffOwned,
        ["sprk_communicationthread"] = BffOwned,

        // The platform's own columns: the owner and the creator have their own refusals, the rest is read-only.
        ["createdby"] = Platform,
        ["createdon"] = Platform,
        ["createdonbehalfby"] = Platform,
        ["importsequencenumber"] = Platform,
        ["modifiedby"] = Platform,
        ["modifiedon"] = Platform,
        ["modifiedonbehalfby"] = Platform,
        ["ownerid"] = Platform,
        ["owningbusinessunit"] = Platform,
        ["owningteam"] = Platform,
        ["owninguser"] = Platform,
        ["timezoneruleversionnumber"] = Platform,
        ["utcconversiontimezonecode"] = Platform,
        ["versionnumber"] = Platform,
    };

    private const string BffOwned = "In BffOwnedCommunicationColumns, which every general writer refuses.";
    private const string Platform = "A platform column.";

    private static readonly Regex TableRow = new(
        @"^\|[^|]*\|\s*(?<table>[a-z_]+)\s*\|\s*(?<column>[a-z_0-9]+)\s*\|", RegexOptions.CultureInvariant);

    /// <summary>The columns of the message table in the data model's text, in order.</summary>
    internal static IReadOnlyList<string> ModelColumns(IEnumerable<string> lines) =>
        lines.Select(l => TableRow.Match(l))
            .Where(m => m.Success && m.Groups["table"].Value == RecordColumnSets.MessageTable)
            .Select(m => m.Groups["column"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The columns that are neither a message column, nor left out, nor the text twin of one that is.</summary>
    internal static IReadOnlyList<string> Unclassified(IReadOnlyList<string> columns)
    {
        bool Known(string c) => RecordColumnSets.MessageColumns.Contains(c) || LeftOut.ContainsKey(c);
        bool Twin(string c) => new[] { "yominame", "name", "type" }.Any(s =>
            c.EndsWith(s, StringComparison.Ordinal) && columns.Contains(c[..^s.Length], StringComparer.Ordinal) && Known(c[..^s.Length]));
        return columns.Where(c => !Known(c) && !Twin(c)).ToList();
    }

    private static string[] ModelLines() =>
        SourceScan.ReadLines(Path.Combine(SourceScan.RepoRoot, ModelDocument.Replace('/', Path.DirectorySeparatorChar)));

    [Fact(DisplayName = "Message columns: every column of the communication data model is in the set or left out with a reason")]
    public void EveryModelColumn_IsAMessageColumn_OrLeftOutWithAReason()
    {
        var columns = ModelColumns(ModelLines());
        Assert.True(columns.Count > 80, $"Only {columns.Count} columns were read from {ModelDocument}; the guard would be vacuous.");

        var unclassified = Unclassified(columns);
        Assert.True(unclassified.Count == 0,
            $"Add each column to RecordColumnSets.MessageColumns, or to LeftOut here with the reason it is no part of the message: "
            + string.Join(", ", unclassified));

        var both = LeftOut.Keys.Where(RecordColumnSets.MessageColumns.Contains).ToList();
        Assert.True(both.Count == 0, "In the set and left out: " + string.Join(", ", both));
        var stale = LeftOut.Keys.Where(c => !columns.Contains(c, StringComparer.Ordinal)).ToList();
        Assert.True(stale.Count == 0, $"Left out here but not in {ModelDocument}; remove the entry: " + string.Join(", ", stale));
        foreach (var column in LeftOut.Where(e => e.Value == BffOwned).Select(e => e.Key))
            Assert.Contains(column, RecordColumnSets.BffOwnedCommunicationColumns[RecordColumnSets.MessageTable]);
    }

    [Fact(DisplayName = "Message columns control: a new model column is found; a text twin, another table's column and prose are not")]
    public void ModelDetector_MustFireAndMustNotFire()
    {
        var lines = ModelLines();
        Assert.Equal(["sprk_replyto"], Unclassified(ModelColumns(lines.Append(
            "| Communication | sprk_communication | sprk_replyto | sprk_ReplyTo | Reply To | Text |"))));

        Assert.Empty(Unclassified(ModelColumns(lines.Append(
            "| Communication | sprk_communication | sprk_sentatname | sprk_sentatName | N/A | Virtual |"))));
        Assert.Empty(Unclassified(ModelColumns(lines.Append(
            "| Communication Account | sprk_communicationaccount | sprk_replyto | sprk_ReplyTo | Reply To | Text |"))));
        Assert.Empty(Unclassified(ModelColumns(lines.Append("The sprk_communication column sprk_replyto is described elsewhere."))));
    }

    // ── b. Every general writer asks the one function ───────────────────────────────────────────────────────────

    /// <summary>The general writers, each of which the scan must see asking (non-vacuity).</summary>
    private static readonly IReadOnlyList<string> Doors =
    [
        Key(typeof(Sprk.Bff.Api.Services.Records.RecordUpdateService), "CheckColumns"),
        Key(typeof(Sprk.Bff.Api.Services.Records.RecordUpdateService), "ApplyAsync"),
        Key(typeof(Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordActionCore), "UpdateAsync"),
        Key(typeof(DataverseUpdateHandler), "UpdateAsync"),
        Key(typeof(Sprk.Bff.Api.Services.Ai.TopicRegistryWorkProductPersister), "PersistAsync"),
        Key(typeof(Sprk.Bff.Api.Api.ChildRecordEndpoints), "UpdateAsync"),
        Key(typeof(OwnedChildWrite), "RefileAsync"),
        Key(typeof(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints), "PushFieldMappingsAsync"),
        Key(typeof(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints), "ApplyMappingsToChildRecordsAsync"),
        Key(typeof(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints), "PushMayWrite"),
        Key(typeof(RecordCreationService), "RepairAsync"),
        Key(typeof(RecordCreationService), "DocumentServerOwnedRefusal"),
        Key(typeof(RecordCreationService), "ReadMappingInputsAsync"),
    ];

    /// <summary>The members that ask a general writer's question and are no general writer of a message row, each with the reason.</summary>
    private static readonly IReadOnlyDictionary<string, string> NotAGeneralWriter = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Key(typeof(InheritedAccessPermission), "RefuseAppOnlyWrite")] = "The app-only question itself; it asks the writer-only column question.",
        [Key(typeof(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints), "ValidatePushRequest")] =
            "The push's request check knows the table only; the endpoint asks once the rules are selected.",
        [Key(typeof(Sprk.Bff.Api.Api.FieldMappings.PushRuleSelection), "TypedWriterTargetRefusal")] =
            "Rule selection: a rule for a message column stays valid, because the send applies it.",
        [Key(typeof(Sprk.Bff.Api.Services.Ai.DocumentProfileOutputMapper), "BuildFields")] = "Writes a sprk_document only.",
        [Key(typeof(Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror), "WriteDocumentAsync")] = "Writes a sprk_document only.",
        [Key(typeof(Sprk.Bff.Api.Services.Jobs.Handlers.InvoiceAttachmentClassificationJobHandler), "WriteAsync")] = "Writes a sprk_document only.",

        // The shared create service: a draft writer's own message columns go through it. Its mapping asks in ReadMappingInputsAsync.
        [Key(typeof(RecordCreationService), "DecideAsync")] = "The shared create: the draft writers create their message through it.",
        [Key(typeof(RecordCreationService), "CallerBlockedColumnRefusal")] = "The shared create's column policy, for the same reason.",
        [Key(typeof(RecordCreationService), "DropAppOnlyRefusedRules")] = "Create-time mapping; ReadMappingInputsAsync asks right after it.",
        [Key(typeof(RecordCreationService), "IsCopyInvariantColumn")] = "Classifies a column for the create's own-rights checks; writes nothing.",
    };

    /// <summary>The updates through <c>IGenericEntityService</c> whose table is not a constant, each with its fixed columns.</summary>
    private static readonly IReadOnlyDictionary<string, string> VariableTableUpdates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Access.ChildAccessPermissionReconciler.RunAsync"] = PermissionAndRecord,
        ["Sprk.Bff.Api.Services.Access.SecureRootInheritance.WriteMarkerAsync"] = PermissionAndRecord,
        ["Sprk.Bff.Api.Services.Access.SecureRootInheritance.WritePermissionAsync"] = PermissionAndRecord,
        ["Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.RefreshDocumentAccessPermissionAsync"] = PermissionAndRecord,
        ["Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.RefreshInheritedAccessPermissionAsync"] = PermissionAndRecord,
        ["Sprk.Bff.Api.Services.Access.SecureChildReconciler.AssignAsync"] = "ownerid.",
        ["Sprk.Bff.Api.Services.Access.SecureChildReconciler.RestoreStartOwnerAsync"] = "ownerid.",
        ["Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.SettleOwnerAsync"] = "ownerid.",
        ["Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.PutBackFilingAsync"] =
            "The filing columns of the re-file it undoes, with the values they held before it.",
        ["Sprk.Bff.Api.Services.ExternalAccess.ExternalAccessReconciliationJob.ApplyAsync"] =
            "The external grant and the contact-organization junction: their state and expiry.",
        ["Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsStore.UpdateAsync"] = "The docketing policy and its versions.",
        ["Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore.WriteRunAsync"] = "An upsert of a sprk_playbookrun row.",
        ["Sprk.Bff.Api.Services.Compose.ComposeCreateOnSavePromoter.PromoteIfEphemeralAsync"] = "An upsert of a sprk_document row.",
    };

    private const string PermissionAndRecord = "sprk_accesspermission and the access record.";

    private static string Key(Type type, string member) => $"{type.FullName}.{member}";

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    private static bool IsTheMessageQuestion(System.Reflection.MethodBase target) =>
        target.DeclaringType == typeof(RecordTableRules) && target.Name == nameof(RecordTableRules.RefuseMessageColumns);

    private static bool IsAGeneralWritersQuestion(System.Reflection.MethodBase target) =>
        (target.DeclaringType == typeof(RecordTableRules)
         && target.Name is nameof(RecordTableRules.RefuseFixedAfterCreateColumns) or nameof(RecordTableRules.RefuseWriterOnlyTableUpdate)
             or nameof(RecordTableRules.RefuseWriterOnlyColumns))
        || (target.DeclaringType == typeof(InheritedAccessPermission) && target.Name == nameof(InheritedAccessPermission.RefuseAppOnlyWrite));

    /// <summary>The source members that ask the message question, and those that ask a general writer's question.</summary>
    internal static (IReadOnlySet<string> Asking, IReadOnlySet<string> Writers) Scan(IEnumerable<Type> types)
    {
        var asking = new HashSet<string>(StringComparer.Ordinal);
        var writers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (caller, callerMethod, target) in IlCallScan.MethodReferences(types))
        {
            var isMessage = IsTheMessageQuestion(target);
            if (!isMessage && !IsAGeneralWritersQuestion(target))
                continue;
            (isMessage ? asking : writers).Add(
                Key(IlCallScan.Outermost(caller), CoreRecordPairUpdateCheckGuardTests.SourceMember(caller, callerMethod)));
        }

        return (asking, writers);
    }

    [Fact(DisplayName = "Message columns: every general record writer asks RefuseMessageColumns, or is listed with the reason it writes no message row")]
    public void EveryGeneralWriter_AsksTheMessageQuestion_OrIsListed()
    {
        var (asking, writers) = Scan(BffTypes.Value);
        var problems = writers.Where(w => !asking.Contains(w) && !NotAGeneralWriter.ContainsKey(w))
            .Select(w => $"{w}: asks a general writer's question but not RecordTableRules.RefuseMessageColumns")
            .Concat(Doors.Where(d => !asking.Contains(d)).Select(d => $"{d}: expected to ask RecordTableRules.RefuseMessageColumns"))
            .Concat(NotAGeneralWriter.Keys.Where(k => asking.Contains(k) || !writers.Contains(k))
                .Select(k => $"STALE entry {k}: it asks the message question or no general writer's question; remove it"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(problems.Count == 0,
            "The message columns of a communication are written only by the services that own message rows. A general record writer asks "
            + "RecordTableRules.RefuseMessageColumns before it reads or writes a row:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Message columns: an IGenericEntityService update whose table is not a constant is listed with its fixed columns, or asks")]
    public void EveryVariableTableUpdate_AsksTheMessageQuestion_OrIsListed()
    {
        var (asking, _) = Scan(BffTypes.Value);
        var senders = IlCallScan.MethodReferences(BffTypes.Value)
            .Where(r => r.Target.DeclaringType is { } d && typeof(IGenericEntityService).IsAssignableFrom(d)
                        && r.Target.Name is nameof(IGenericEntityService.UpdateAsync) or nameof(IGenericEntityService.BulkUpdateAsync)
                            or nameof(IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync) or nameof(IGenericEntityService.UpsertAsync))
            .Select(r => Key(IlCallScan.Outermost(r.Caller), CoreRecordPairUpdateCheckGuardTests.SourceMember(r.Caller, r.CallerMethod)))
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(senders.Count > 20, $"Only {senders.Count} senders were found; the guard would be vacuous.");

        var found = VariableTableUpdatesIn(ServerFiles.Value, ServerFiles.Value).Where(senders.Contains).ToHashSet(StringComparer.Ordinal);
        var problems = found.Where(f => !asking.Contains(f) && !VariableTableUpdates.ContainsKey(f))
            .Select(f => $"{f}: updates a table it is given; ask RecordTableRules.RefuseMessageColumns, or list its fixed columns here")
            .Concat(VariableTableUpdates.Keys.Where(k => !found.Contains(k)).Select(k => $"STALE entry {k}: remove it"))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact(DisplayName = "Message columns control: a general writer that does not ask is found; one that asks, and a constant table, are not")]
    public void WriterDetector_MustFireAndMustNotFire()
    {
        var (asking, writers) = Scan(new[] { typeof(MessageColumnsControlDoesNotAsk), typeof(MessageColumnsControlAsks) }
            .SelectMany(IlCallScan.WithNested));
        Assert.Equal([Key(typeof(MessageColumnsControlDoesNotAsk), "Update")], writers.Where(w => !asking.Contains(w)));
        Assert.Equal([Key(typeof(MessageColumnsControlAsks), "Update")], writers.Where(asking.Contains));

        const string Variable = "namespace N; class C { Task M(string table) => _rows.UpdateAsync(table, id, fields, ct); }";
        const string Constant = "namespace N; class C { const string T = \"sprk_event\"; Task M() => _rows.UpdateAsync(T, id, fields, ct); }";
        Assert.Equal(["N.C.M"], VariableTableUpdatesIn([File("v.cs", Variable)], [File("v.cs", Variable)]));
        Assert.Empty(VariableTableUpdatesIn([File("c.cs", Constant)], [File("c.cs", Constant)]));

        const string Conditional = """
            namespace N;
            class C
            {
                const string T = "sprk_event";
                Task A(string table) => _rows.BulkUpdateIfRowVersionsMatchAsync(table, updates, ct);
                Task B() => _rows.BulkUpdateIfRowVersionsMatchAsync(T, updates, ct);
                Task D(Entity row) => _rows.UpsertAsync(row, ct);
                Task E(Entity row) => _rows.UpsertAsync(row);
            }
            """;
        Assert.Equal(["N.C.A", "N.C.D", "N.C.E"], VariableTableUpdatesIn([File("r.cs", Conditional)], [File("r.cs", Conditional)]));
    }

    /// <summary>The members (<c>Namespace.Type.Member</c>) of <paramref name="files"/> that call <c>UpdateAsync</c>,
    /// <c>BulkUpdateAsync</c> or <c>BulkUpdateIfRowVersionsMatchAsync</c> with a first argument that is no constant, or
    /// <c>UpsertAsync</c>, whose first argument is the row.</summary>
    internal static IReadOnlyList<string> VariableTableUpdatesIn(
        IReadOnlyList<SharedColumnSetNoCopyGuardTests.SourceFile> files, IReadOnlyList<SharedColumnSetNoCopyGuardTests.SourceFile> sources)
    {
        var constants = new SharedColumnSetNoCopyGuardTests.ConstantTable(sources);
        return (from file in files
                from call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                let name = (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.Text
                where name is "UpdateAsync" or "BulkUpdateAsync" or "BulkUpdateIfRowVersionsMatchAsync" or "UpsertAsync"
                      && call.ArgumentList.Arguments.Count >= (name == "UpsertAsync" ? 1 : 2)
                      && constants.Resolve(call.ArgumentList.Arguments[0].Expression, file.Path) is null
                select MemberOf(call)).Distinct(StringComparer.Ordinal).ToList();
    }

    // ── c. Who creates a communication through the shared create service ─────────────────────────────────────────

    /// <summary>The only members that build a create request for <see cref="RecordColumnSets.MessageTable"/>.</summary>
    private static readonly IReadOnlyList<string> DraftWriters =
    [
        "Sprk.Bff.Api.Services.Ai.Handlers.EmailDraftToolHandler.ExecuteDraftAsync",
        "Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify.EmailDraftHandler.RequestFor",
    ];

    /// <summary>The members that build a create request for a table they are given, each with why it is never a message.</summary>
    private static readonly IReadOnlyDictionary<string, string> VariableTableCreates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Ai.Handlers.DataverseCreateRecordHandler.ExecuteChatAsync"] =
            "Asks RecordTableRules.RefuseMessageCreate first.",
        ["Sprk.Bff.Api.Api.ChildRecordEndpoints.CreateAsCallerAsync"] = "ChildRecordEndpoints.CreateTables, which does not hold it.",
        ["Sprk.Bff.Api.Api.Mcp.LegalOperations.Records.CreateRecordTool.DecideAsync"] = "RecordFieldSets, which does not hold it.",
        ["Sprk.Bff.Api.Services.Office.OfficeService.CreateTodoAsync"] = "OfficeService.TodoTableName, the To Do table.",
        ["Sprk.Bff.Api.Services.Office.OfficeService.QuickCreateViaCreationServiceAsync"] =
            "QuickCreateFieldRequirements.GetLogicalName, which does not name it.",
    };

    /// <summary>Each member that builds a <see cref="RecordCreationRequest"/>, with the table it names (null: not a constant).</summary>
    internal static IReadOnlyList<(string Member, string? Table)> CreateRequestsIn(
        IReadOnlyList<SharedColumnSetNoCopyGuardTests.SourceFile> files, IReadOnlyList<SharedColumnSetNoCopyGuardTests.SourceFile> sources)
    {
        var constants = new SharedColumnSetNoCopyGuardTests.ConstantTable(sources);
        var takers = (from file in sources
                      from parameter in file.Root.DescendantNodes().OfType<ParameterSyntax>()
                      where IsCreateRequest(parameter.Type?.ToString()) && parameter.Parent is ParameterListSyntax { Parent: MethodDeclarationSyntax }
                      let method = (MethodDeclarationSyntax)parameter.Parent!.Parent!
                      select (method.Identifier.Text, method.ParameterList.Parameters.IndexOf(parameter), parameter.Identifier.Text)).ToHashSet();
        return (from file in files
                from creation in file.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
                where (IsCreateRequest(CreatedType(creation)) || IsArgumentOf(creation, takers))
                      && creation.ArgumentList is { Arguments.Count: > 0 }
                select (MemberOf(creation), constants.Resolve(creation.ArgumentList!.Arguments[0].Expression, file.Path))).ToList();
    }

    private static bool IsCreateRequest(string? type) => type?.Split('.')[^1].TrimEnd('?') == nameof(RecordCreationRequest);

    /// <summary><c>new(...)</c> written straight as the argument that a method takes as a create request, by place or by name.</summary>
    private static bool IsArgumentOf(BaseObjectCreationExpressionSyntax creation, IReadOnlySet<(string Method, int Place, string Name)> takers)
    {
        if (creation is not ImplicitObjectCreationExpressionSyntax
            || creation.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument)
        {
            return false;
        }

        var method = call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
            SimpleNameSyntax name => name.Identifier.Text,
            _ => null,
        };
        return takers.Any(t => t.Method == method
            && (argument.NameColon is { } named ? named.Name.Identifier.Text == t.Name : list.Arguments.IndexOf(argument) == t.Place));
    }

    /// <summary>The type a creation names, for <c>new(...)</c> the one of the method that returns it or the variable that holds it.</summary>
    private static string? CreatedType(BaseObjectCreationExpressionSyntax creation) => creation switch
    {
        ObjectCreationExpressionSyntax named => named.Type.ToString(),
        { Parent: ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax method } } => method.ReturnType.ToString(),
        { Parent: ReturnStatementSyntax } => creation.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.ReturnType.ToString(),
        { Parent: EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variable } } } =>
            variable.Type.ToString(),
        _ => null,
    };

    [Fact(DisplayName = "Message creates: only the draft writers create a communication through the shared create service")]
    public void OnlyTheDraftWriters_CreateACommunication_ThroughTheSharedService()
    {
        var requests = CreateRequestsIn(ServerFiles.Value, ServerFiles.Value);
        Assert.True(requests.Count >= 10, $"Only {requests.Count} create requests were found; the guard would be vacuous.");

        AssertSame("The members that create a communication", DraftWriters,
            requests.Where(r => string.Equals(r.Table?.Trim(), RecordColumnSets.MessageTable, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.Member));
        AssertSame("The members that create a row of a table they are given", VariableTableCreates.Keys,
            requests.Where(r => r.Table is null).Select(r => r.Member));

        // The compiled callers of the constructor are the members the source scan found, so another way to write the call is seen too.
        var compiled = IlCallScan.MethodReferences(BffTypes.Value)
            .Where(r => r.Target is System.Reflection.ConstructorInfo && r.Target.DeclaringType == typeof(RecordCreationRequest)
                        && IlCallScan.Outermost(r.Caller) != typeof(RecordCreationRequest))
            .Select(r => Key(IlCallScan.Outermost(r.Caller), CoreRecordPairUpdateCheckGuardTests.SourceMember(r.Caller, r.CallerMethod)));
        AssertSame("The compiled callers of the request's constructor", requests.Select(r => r.Member), compiled);

        // The reasons hold: the closed table lists do not name the table, and the general create tool asks.
        var quickCreateTables = Enum.GetValues<Sprk.Bff.Api.Models.Office.QuickCreateEntityType>().Select(QuickCreateTable).ToList();
        Assert.Contains("sprk_matter", quickCreateTables);
        Assert.DoesNotContain(RecordColumnSets.MessageTable, quickCreateTables);
        Assert.DoesNotContain(RecordColumnSets.MessageTable, Sprk.Bff.Api.Api.ChildRecordEndpoints.CreateTables);
        Assert.DoesNotContain(Sprk.Bff.Api.Services.Records.RecordFieldSets.All, s => s.Table == RecordColumnSets.MessageTable);
        var refusers = IlCallScan.MethodReferences(BffTypes.Value)
            .Where(r => r.Target.DeclaringType == typeof(RecordTableRules) && r.Target.Name == nameof(RecordTableRules.RefuseMessageCreate))
            .Select(r => CoreRecordPairUpdateCheckGuardTests.SourceMember(r.Caller, r.CallerMethod)).ToHashSet();
        Assert.Superset(new HashSet<string> { "ValidateChat", "ExecuteChatAsync" }, refusers);
    }

    /// <summary>The table a quick create of <paramref name="type"/> writes, or null for a type that has none: its create is refused.</summary>
    private static string? QuickCreateTable(Sprk.Bff.Api.Models.Office.QuickCreateEntityType type)
    {
        try
        {
            return Sprk.Bff.Api.Models.Office.QuickCreateFieldRequirements.GetLogicalName(type);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [Fact(DisplayName = "Message creates control: a request naming the table, by a literal or a constant, is found; another table is not")]
    public void CreateDetector_MustFireAndMustNotFire()
    {
        const string Code = """
            namespace N;
            class C
            {
                const string T = "sprk_communication";
                object A() => new RecordCreationRequest(T, p);
                object B() => new X.RecordCreationRequest("sprk_communication", p);
                object D() => new RecordCreationRequest("sprk_event", p);
                object E(string table) => new RecordCreationRequest(table, p);
                RecordCreationRequest F() => new(T, p) { Id = 1 };
                RecordCreationRequest G() { return new(T, p); }
                void H() { RecordCreationRequest r = new("sprk_event", p); }
                Other I() => new(T, p);
                Task Create(int n, RecordCreationRequest request) => null;
                void Write(Other other) { }
                void J() { service.Create(1, new(T, p) { Id = 1 }); }
                void K() { Create(request: new(T, p), n: 1); }
                void L() { Write(new(T, p)); service?.Create(1, new("sprk_event", p)); }
            }
            """;
        var found = CreateRequestsIn([File("c.cs", Code)], [File("c.cs", Code)]);
        Assert.Equal(["N.C.A", "N.C.B", "N.C.F", "N.C.G", "N.C.J", "N.C.K"], found.Where(f => f.Table == RecordColumnSets.MessageTable).Select(f => f.Member));
        Assert.Equal(["N.C.E"], found.Where(f => f.Table is null).Select(f => f.Member));
        Assert.Contains(found, f => f == ("N.C.D", "sprk_event"));
        Assert.Contains(found, f => f == ("N.C.H", "sprk_event"));
        Assert.DoesNotContain(found, f => f.Member == "N.C.I");
        Assert.Equal(["sprk_event"], found.Where(f => f.Member == "N.C.L").Select(f => f.Table));
    }

    /// <summary>The two hold the same members; a difference is named in full.</summary>
    private static void AssertSame(string what, IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var (wanted, found) = (expected.ToHashSet(StringComparer.Ordinal), actual.ToHashSet(StringComparer.Ordinal));
        var problems = found.Except(wanted).Select(f => $"not listed: {f}").Concat(wanted.Except(found).Select(w => $"listed but not found: {w}"))
            .Order(StringComparer.Ordinal).ToList();
        Assert.True(problems.Count == 0, $"{what}:\n" + string.Join("\n", problems));
    }

    // ── Source helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Lazy<IReadOnlyList<SharedColumnSetNoCopyGuardTests.SourceFile>> ServerFiles = new(() =>
        SourceScan.ServerSourceFiles().Select(f => File(SourceScan.Relative(f).Replace('\\', '/'), SourceScan.ReadText(f))).ToList());

    private static SharedColumnSetNoCopyGuardTests.SourceFile File(string path, string code) =>
        new(path, CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot());

    /// <summary><c>Namespace.OutermostType.Member</c> of the member <paramref name="node"/> is written in.</summary>
    private static string MemberOf(Microsoft.CodeAnalysis.SyntaxNode node)
    {
        var type = node.Ancestors().OfType<TypeDeclarationSyntax>().LastOrDefault()?.Identifier.Text;
        var space = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
        var member = node.Ancestors().Select(a => a switch
        {
            MethodDeclarationSyntax m => m.Identifier.Text,
            ConstructorDeclarationSyntax => ".ctor",
            PropertyDeclarationSyntax p => p.Identifier.Text,
            _ => null,
        }).FirstOrDefault(n => n is not null);
        return $"{space}.{type}.{member}";
    }
}

// Compiled control fixtures for MessageColumnsGuardTests.WriterDetector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a general writer's question without the message question.</summary>
internal static class MessageColumnsControlDoesNotAsk
{
    internal static bool Update(string table, IEnumerable<string> keys) => RecordTableRules.RefuseFixedAfterCreateColumns(table, keys) is null;
}

/// <summary>MUST NOT FIRE: both questions.</summary>
internal static class MessageColumnsControlAsks
{
    internal static bool Update(string table, IReadOnlyList<string> keys) =>
        RecordTableRules.RefuseFixedAfterCreateColumns(table, keys) is null && RecordTableRules.RefuseMessageColumns(table, keys) is null;
}
