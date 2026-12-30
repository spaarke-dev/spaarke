using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4948: a row created directly runs the same after-create step as one <c>RecordCreationService</c> creates. A member that sends the create of a
/// row of a stamped table (<see cref="CoreAncestorResolver.StampSourceColumns"/>, the registry the restamper uses) awaits the shared step
/// (<see cref="CoreAncestorAfterWriteRestamp"/>'s <c>RestampAfterCreateAsync</c>) after it, or is a named exception here with its reason.
/// </summary>
/// <remarks>
/// <para><b>What is a create.</b> The files that build a row of a stamped table are the owner census scanner's
/// (<see cref="RecordOwnerAssignmentCensusTests.ScanSites"/>), so both guards read creates the same way. In such a file every member that sends a
/// create is judged, unless the row it sends is visibly another table's. A row that comes from elsewhere (a parameter, a builder) counts as a
/// stamped one. A create through <c>RecordCreationService</c> needs no entry.</para>
/// <para><b>Maintenance.</b> A new direct create: take <see cref="CoreAncestorAfterWriteRestamp"/> and await its <c>RestampAfterCreateAsync</c>
/// directly after the create, with the columns written and the writer's own logger. The time limit, the catch and the log are in it: write no
/// method of your own around <c>AfterWriteAsync</c>. An exception needs a reason that holds for every row the member writes.</para>
/// </remarks>
public class DirectCreateRestampGuardTests
{
    private static readonly string[] StampedTables = [.. CoreAncestorResolver.StampSourceColumns.Keys];

    /// <summary>A member that sends a create of a stamped table and does not run the step.</summary>
    internal sealed record Finding(string File, string Member, int Line);

    /// <summary>A member that creates such a row and runs no step after it, with the reason that holds for every row it creates.</summary>
    internal sealed record NamedException(string File, string Member, string Reason);

    private const string NoCreateRecognised = "(no create is recognised in this file)";
    private const string SharedClient = "the shared Dataverse client: the step after the create is its caller's";
    private const string IncomingEmail = "own change, tracked in the messaging project (ISSUE-TBD)";
    private const string Analysis = "an analysis filed directly under a core record, or that names only a document it analyses, which is not a stamp "
        + "source for it: it has no stamp to copy";
    private const string IpRow = "an IP row filed under a right: IpKeyFieldChange re-stamps the rows under a right when its filing changes";
    private const string InquiryReplyFile = "InquiryReplyTodoCreator.cs";

    private static readonly NamedException[] Exceptions =
    [
        new(InquiryReplyFile, "CreateIfNeededAsync",
            "always filed directly under a matter; the stamp is not a copy (TheInquiryReplyException_HoldsWhileItsOnlyRegardingTypeIsAMatter)"),

        // The step runs in the caller, after the commit.
        new("IpRenewalPeriodWriter.cs", "CreateAsync", "WriteAsync, its one caller, awaits the step after the create's commit"),

        // The shared client: the step is its callers', which this guard judges.
        new("DataverseServiceClientImpl.cs", "CreateAsync", SharedClient),
        new("DataverseServiceClientImpl.cs", "UpsertAsync", SharedClient),
        new("DataverseServiceClientImpl.cs", "CreateAnalysisAsync", SharedClient),
        new("DataverseServiceClientImpl.cs", "CreateCommunicationRaceProofAsync", SharedClient),

        // Another table's row, handed over by a parameter or a builder.
        new("DataverseServiceClientImpl.cs", "CreateAnalysisOutputAsync", "creates sprk_analysisoutput, which carries no stamp"),
        new("CommunicationService.cs", "CreateEmailDocumentAsync", "creates sprk_document, through EmailDocumentFilingMirror.CreateFiling"),
        new("IncomingCommunicationProcessor.cs", "CreateEmailDocumentAsync", "creates sprk_document, through EmailDocumentFilingMirror.CreateFiling"),

        // Rows with no stamp to copy, and the writers that are a change of their own.
        new("EmailUploadCaptureService.cs", "CaptureWithOutcomeAsync", IncomingEmail),
        new("IncomingCommunicationProcessor.cs", "CreateCommunicationRecordAsync", IncomingEmail),
        new("AnalysisEndpoints.cs", "PromoteSession", Analysis),
        new("AnalysisResultPersistence.cs", "StoreDocumentProfileOutputsAsync", Analysis),
        new("NdaIntakeHarness.cs", "RecordAnalysisAsync", Analysis),
        new("ObservationMirrorMapper.cs", NoCreateRecognised, "builds the row DataverseObservationMirror sends; " + Analysis),
        new("IpCreatingActionWriter.cs", "WriteAsync", IpRow),
        new("IpWizardLinkWriter.cs", "WriteOneAsync", IpRow),
    ];

    [Fact(DisplayName = "#4948: every member that creates a row of a stamped table directly runs the after-create step, or is a named exception")]
    public void EveryDirectCreate_RunsTheAfterCreateStep()
    {
        var problems = Problems(Findings(RecordOwnerAssignmentCensusTests.ServerFiles()), Exceptions);

        Assert.True(problems.Count == 0,
            "A row created directly runs the same after-create step as one RecordCreationService creates (#4948). Await "
            + "CoreAncestorAfterWriteRestamp.RestampAfterCreateAsync after the create, or name the member in Exceptions with a reason.\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "#4948: InquiryReplyTodoCreator files its to-do under a matter only, which its exception relies on")]
    public void TheInquiryReplyException_HoldsWhileItsOnlyRegardingTypeIsAMatter() =>
        Assert.True(FilesOnlyUnder(RecordOwnerAssignmentCensusTests.ServerFiles()[InquiryReplyFile], "sprk_matter"),
            $"{InquiryReplyFile} passes a regarding type other than \"sprk_matter\": its exception no longer holds, so run the after-create step there.");

    // ── Controls ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private const string Create = "var row = new Entity(\"sprk_todo\"); var id = await _entities.CreateAsync(row, ct);";
    private const string Step = "await _restamp.RestampAfterCreateAsync(\"sprk_todo\", id, row.Attributes.Keys.ToArray(), _logger, \"To-do\").ConfigureAwait(false);";

    /// <summary>A copy of the step in the writer's own file.</summary>
    private const string OwnStep = "private async Task RestampAfterCreateAsync(Guid id, string[] c) { await _restamp.AfterWriteAsync(\"sprk_todo\", id, c); }";

    private static IReadOnlyList<Finding> Scan(string body, string otherMembers = "") => Findings(new Dictionary<string, string>
    {
        ["Sample.cs"] = $"public sealed class Sample\n{{\n    public async Task<Guid> WriteAsync(CancellationToken ct)\n    {{\n        {body}\n    }}\n    {otherMembers}\n}}\n",
    });

    [Theory(DisplayName = "#4948 must fire: a create without the awaited step after it")]
    [InlineData(Create + " return id;")]
    [InlineData("await _restamp.RestampAfterCreateAsync(table, known, columns, _logger, name); " + Create + " return id;")]
    [InlineData(Create + " _ = _restamp.RestampAfterCreateAsync(table, id, columns, _logger, name); return id;")]
    [InlineData(Create + " await HandOnAsync(() => _restamp.RestampAfterCreateAsync(table, id, columns, _logger, name)); return id;")]
    [InlineData(Create + " await RestampAfterCreateAsync(id, columns); return id;", OwnStep)]
    [InlineData(Create + " await _restamp.AfterWriteAsync(\"sprk_todo\", id, columns); return id;")]
    [InlineData(Create + " " + Step + " return await _entities.CreateAsync(new Entity(\"sprk_todo\"), ct);")]
    [InlineData("var row = new Entity(\"sprk_todo\"); var r = new CreateRequest { Target = row }; await _client.ExecuteAsync(r, ct); return row.Id;")]
    [InlineData("var made = await _client.CreateCommunicationRaceProofAsync(built, key, ct); return made.Id;")]
    public void MustFire_ACreateWithoutTheStep(string body, string otherMembers = "") =>
        Assert.Contains(Scan(body, otherMembers), f => f.File == "Sample.cs" && f.Member == "WriteAsync" && f.Line > 0);

    [Theory(DisplayName = "#4948 must not fire: the awaited step after the create, another table, or no create")]
    [InlineData(Create + " " + Step + " return id;")]
    [InlineData("var row = new Entity(\"sprk_todo\"); var r = new CreateRequest { Target = row }; await _client.ExecuteAsync(r, ct); var id = row.Id; " + Step + " return id;")]
    [InlineData("var row = new Entity(\"sprk_unlisted\"); return await _entities.CreateAsync(row, ct);")]
    public void MustNotFire_TheStepAfterTheCreate_OrNoCreateOfAStampedTable(string body) => Assert.Empty(Scan(body));

    [Theory(DisplayName = "#4948 controls: a row handed to RecordCreationService needs no entry; one handed on elsewhere does")]
    [InlineData("private readonly RecordCreationService _creation;", 0)]
    [InlineData("private readonly RowMapper _creation;", 1)]
    public void ARowHandedOn_IsAcceptedForRecordCreationServiceOnly(string field, int findings) =>
        Assert.Equal(findings, Scan("var row = new Entity(\"sprk_todo\"); return await _creation.CreateAsync(new CreateCommand(row), ct);", field).Count);

    [Theory(DisplayName = "#4948 must fire on the writers themselves: each create of theirs is one the guard reads")]
    [InlineData("SignalWriter.cs", 1)]
    [InlineData("DecisionRecordWriter.cs", 3)]
    [InlineData("CommunicationService.cs", 2)]
    [InlineData("TodoGenerationService.cs", 1)]
    [InlineData("TaskActionCore.cs", 1)]
    public void MustFire_OnEachWriter_WhenItsStepIsTakenOut(string file, int members)
    {
        var files = new Dictionary<string, string>(RecordOwnerAssignmentCensusTests.ServerFiles());
        files[file] = files[file].Replace("await _restamp.RestampAfterCreateAsync(", "await _restamp.TakenOutAsync(", StringComparison.Ordinal);

        Assert.Equal(members, Findings(files)
            .Where(f => f.File == file && !Exceptions.Any(e => e.File == f.File && e.Member == f.Member)).Select(f => f.Member).Distinct().Count());
    }

    [Fact(DisplayName = "#4948 controls: an exception covers its own member only, and one that names nothing any more is a problem")]
    public void AnException_CoversItsOwnMemberOnly_AndAStaleOneIsAProblem()
    {
        var findings = Scan(Create + " return id;");

        Assert.Single(Problems(findings, []));
        Assert.Empty(Problems(findings, [new("Sample.cs", "WriteAsync", "reason")]));
        Assert.Equal(2, Problems(findings, [new("Sample.cs", "AnotherAsync", "reason")]).Count);
    }

    [Theory(DisplayName = "#4948 controls: the inquiry-reply check accepts a matter only")]
    [InlineData("await b.ApplyResolverFieldsAsync(entity, \"sprk_matter\", id, name, number, ct);", true)]
    [InlineData("await b.ApplyResolverFieldsAsync(entity, \"sprk_servicerequest\", id, name, number, ct);", false)]
    [InlineData("await b.ApplyResolverFieldsAsync(entity, type, id, name, number, ct);", false)]
    [InlineData("await b.ApplyResolverFieldsAsync(entity, \"sprk_matter\", id, name, number, ct); entity[\"sprk_regardinginvoice\"] = invoice;", false)]
    [InlineData("entity[\"sprk_name\"] = name;", false)]
    public void FilesOnlyUnder_AcceptsTheOneRegardingType(string body, bool expected) =>
        Assert.Equal(expected, FilesOnlyUnder($"public sealed class Sample {{ public async Task M() {{ {body} }} }}", "sprk_matter"));

    /// <summary>The findings no exception names, and the exceptions that name no finding.</summary>
    private static List<string> Problems(IReadOnlyList<Finding> findings, IReadOnlyCollection<NamedException> exceptions) =>
    [
        .. findings.Where(f => !exceptions.Any(e => e.File == f.File && e.Member == f.Member))
            .Select(f => $"  {f.File}:{f.Line} {f.Member} creates a row of a stamped table and does not await the step after it"),
        .. exceptions.Where(e => !findings.Any(f => f.File == e.File && f.Member == e.Member))
            .Select(e => $"  the exception for {e.File} {e.Member} names no such create any more: remove it"),
    ];

    /// <summary>Every regarding type the file hands the shared builder is this literal, there is one, and no regarding column is set beside it.</summary>
    private static bool FilesOnlyUnder(string code, string table)
    {
        var nodes = CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes().ToList();
        var types = nodes.OfType<InvocationExpressionSyntax>().Where(i => CalledName(i) == "ApplyResolverFieldsAsync")
            .Select(i => (i.ArgumentList.Arguments.ElementAtOrDefault(1)?.Expression as LiteralExpressionSyntax)?.Token.Value as string).ToList();
        var setBeside = nodes.OfType<AssignmentExpressionSyntax>().Any(a => a.Left is ElementAccessExpressionSyntax left
            && left.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax { Token.Value: string column }
            && column.StartsWith("sprk_regarding", StringComparison.Ordinal));
        return types.Count > 0 && types.All(t => t == table) && !setBeside;
    }

    // ── The scan ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly HashSet<string> CreateCalls = new(StringComparer.Ordinal)
    {
        "CreateAsync", "UpsertAsync", "CreateMultipleAsync", "UpsertMultipleAsync",
        "CreateRecordFieldsOnlyAsync", "PostAsync", "PostAsJsonAsync",
    };

    private static readonly HashSet<string> CreateRequests = new(StringComparer.Ordinal) { "CreateRequest", "UpsertRequest" };

    /// <summary>The shared Dataverse client's own creates of one stamped table: the caller of one creates that row, whatever it hands over.</summary>
    private static readonly HashSet<string> TableCreateCalls = new(StringComparer.Ordinal) { "CreateAnalysisAsync", "CreateCommunicationRaceProofAsync" };

    internal static IReadOnlyList<Finding> Findings(IReadOnlyDictionary<string, string> files)
    {
        var building = RecordOwnerAssignmentCensusTests.ScanSites(files, StampedTables).Keys.Select(k => k.File).ToHashSet(StringComparer.Ordinal);
        return files.Where(f => building.Contains(f.Key) || TableCreateCalls.Any(c => f.Value.Contains("." + c + "(", StringComparison.Ordinal)))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .SelectMany(f => FindingsIn(f.Key, f.Value, building.Contains(f.Key)))
            .ToList();
    }

    private static IEnumerable<Finding> FindingsIn(string file, string code, bool buildsAStampedRow)
    {
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        var tables = root.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(v => v.Parent?.Parent is FieldDeclarationSyntax f && f.Modifiers.Any(SyntaxKind.ConstKeyword)
                && v.Initializer?.Value is LiteralExpressionSyntax { Token.Value: string })
            .GroupBy(v => v.Identifier.Text)
            .ToDictionary(g => g.Key, g => (string)((LiteralExpressionSyntax)g.First().Initializer!.Value).Token.Value!);

        var sends = 0;
        foreach (var member in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
        {
            foreach (var send in member.DescendantNodes().Where(n => SendsAStampedRow(n, member, tables, buildsAStampedRow)))
            {
                sends++;
                if (!RunsTheStepAfter(member, send.Span.End))
                    yield return new Finding(file, NameOf(member), root.SyntaxTree.GetLineSpan(send.Span).StartLinePosition.Line + 1);
            }
        }

        // A file that builds the row and sends nothing hands it to RecordCreationService, or to a member elsewhere that has to be named.
        var throughTheService = root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.Text == "RecordCreationService");
        if (sends == 0 && !throughTheService)
            yield return new Finding(file, NoCreateRecognised, 0);
    }

    private static string NameOf(BaseMethodDeclarationSyntax member) =>
        member is MethodDeclarationSyntax m ? m.Identifier.Text : member.Kind().ToString();

    /// <summary>The awaited shared step, after the create: a method of the file's own, a step that is only handed on (a lambda) or one that comes
    /// first does not count.</summary>
    private static bool RunsTheStepAfter(SyntaxNode member, int afterTheCreate) => member.DescendantNodes().OfType<AwaitExpressionSyntax>()
        .Where(a => a.SpanStart >= afterTheCreate)
        .SelectMany(a => a.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax).OfType<InvocationExpressionSyntax>())
        .Any(i => i.Expression is MemberAccessExpressionSyntax && CalledName(i) == "RestampAfterCreateAsync");

    private static string? CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax m => m.Name.Identifier.Text,
        MemberBindingExpressionSyntax b => b.Name.Identifier.Text,
        IdentifierNameSyntax i => i.Identifier.Text,
        _ => null,
    };

    private static bool SendsAStampedRow(
        SyntaxNode node, SyntaxNode member, IReadOnlyDictionary<string, string> tables, bool buildsAStampedRow)
    {
        if (node is InvocationExpressionSyntax client && client.Expression is MemberAccessExpressionSyntax && TableCreateCalls.Contains(CalledName(client)!))
            return true;
        if (!buildsAStampedRow)
            return false;

        var row = node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax } call when CreateCalls.Contains(CalledName(call)!) =>
                call.ArgumentList.Arguments.FirstOrDefault()?.Expression,
            BaseObjectCreationExpressionSyntax request when TypeName(request) is { } type && CreateRequests.Contains(type) =>
                request.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                    .FirstOrDefault(a => a.Left.ToString() == "Target")?.Right,
            _ => null,
        };
        return row is not null && TableOf(row, member, tables) is var table && (table is null || StampedTables.Contains(table, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The table of the row an expression names when the member shows it; <c>"(not a row)"</c> for another kind of object; null when
    /// the row comes from elsewhere.</summary>
    private static string? TableOf(ExpressionSyntax row, SyntaxNode member, IReadOnlyDictionary<string, string> tables)
    {
        if (row is IdentifierNameSyntax name)
        {
            var built = member.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .FirstOrDefault(v => v.Identifier.Text == name.Identifier.Text)?.Initializer?.Value;
            return built is BaseObjectCreationExpressionSyntax ? TableOf(built, member, tables) : null;
        }

        if (row is not BaseObjectCreationExpressionSyntax creation)
            return null;
        if (TypeName(creation) is not ("Entity" or "DataverseEntity"))
            return "(not a row)";
        return creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression switch
        {
            LiteralExpressionSyntax { Token.Value: string literal } => literal,
            IdentifierNameSyntax constant when tables.TryGetValue(constant.Identifier.Text, out var value) => value,
            _ => null,
        };
    }

    private static string? TypeName(BaseObjectCreationExpressionSyntax creation) =>
        creation is ObjectCreationExpressionSyntax { Type: var type } ? type.ToString().Split('.')[^1] : null;
}
