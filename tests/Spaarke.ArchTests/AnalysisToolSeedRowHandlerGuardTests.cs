using System.Runtime.CompilerServices;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Task 055 (spaarke-ai-platform-consolidation-r1; issues #4234, #4235): every <c>sprk_analysistool</c> seed row
/// must agree with the handler code it names. Two seeds are scanned: the per-row files
/// <c>infra/dataverse/sprk_analysistool-*-row.json</c> (<c>scripts/Seed-TypedHandlers.ps1</c>) and the <c>rows[]</c> of
/// <c>scripts/seed-data/ai-content/sprk_analysistool.json</c>, the AI content set that customer provisioning (H12a)
/// writes into every new environment.
/// <list type="number">
///   <item><c>sprk_handlerclass</c> names a handler the BFF compiles in (an <see cref="IToolHandler"/> whose
///   <c>HandlerId</c> equals the value). A row that names a deleted handler is dropped with a warning on every chat
///   turn.</item>
///   <item>A row whose <c>sprk_availableincontexts</c> is Chat (100000001) or Both (100000002) names a handler whose
///   <see cref="IToolHandler.SupportedInvocationContexts"/> includes <see cref="InvocationContextKind.Chat"/>. Otherwise
///   the chat tool projector refuses the row on every chat turn (the FR-10 guard in
///   <c>ToolHandlerToAIFunctionAdapter</c>).</item>
/// </list>
/// The handler id and supported contexts are read from an uninitialized instance (no constructor runs); the registry
/// keys handlers by <c>HandlerId</c>, case-insensitively, keeping the first. This relies on every handler declaring both
/// properties as constant expressions; a handler that computes them from injected state breaks this guard's reading.
/// <para>
/// Rows already in an environment are not covered: this guards the seeds that create them. Retired rows in an
/// environment are retired by a data change on the owner's go (task 055 notes).
/// </para>
/// Enforced by: this test (ArchTests run in the Stop hook and CI). Must-fire and must-not-fire controls below; known
/// drift is a shrink-only baseline.
/// </summary>
public sealed class AnalysisToolSeedRowHandlerGuardTests
{
    private const int AvailabilityChat = 100000001;
    private const int AvailabilityBoth = 100000002;
    private const string SeedFolder = "infra/dataverse";
    private const string SeedPattern = "sprk_analysistool-*-row.json";
    private const string ContentSetSeed = "scripts/seed-data/ai-content/sprk_analysistool.json";

    /// <summary>
    /// Known drift, one entry per problem line ("file: problem"). Shrink-only: a new problem fails the guard, and so
    /// does an entry here that no longer occurs (delete it in the PR that fixes it).
    /// </summary>
    internal static readonly string[] KnownDrift =
    {
        // Empty. Task 055 set the three Playbook-only handlers' rows (clause comparison, financial calculation,
        // financial calculator) to Playbook.
    };

    [Fact]
    public void Seed_rows_name_compiled_handlers_and_chat_rows_name_chat_handlers()
    {
        var root = FindRepoRoot();
        var files = Directory.GetFiles(Path.Combine(root, SeedFolder), SeedPattern);
        Assert.NotEmpty(files); // must-fire on a moved folder: an empty scan would pass silently

        var rows = files.Select(f => ReadRow(Path.GetFileName(f), File.ReadAllText(f))).ToList();
        var contentSetRows = ReadContentSetRows(File.ReadAllText(Path.Combine(root, ContentSetSeed)));
        Assert.NotEmpty(contentSetRows);
        rows.AddRange(contentSetRows);
        var handlers = CompiledHandlers();
        Assert.NotEmpty(handlers);

        var problems = FindProblems(rows, handlers);

        var unexpected = problems.Except(KnownDrift, StringComparer.Ordinal).ToList();
        var stale = KnownDrift.Except(problems, StringComparer.Ordinal).ToList();
        Assert.True(unexpected.Count == 0,
            "Seed rows disagree with the handler code:\n  " + string.Join("\n  ", unexpected) +
            "\nFix the row (sprk_handlerclass / sprk_availableincontexts) or opt the handler into chat " +
            "(SupportedInvocationContexts + ValidateChat/ExecuteChatAsync).");
        Assert.True(stale.Count == 0,
            "KnownDrift entries no longer occur; delete them:\n  " + string.Join("\n  ", stale));
    }

    // ---- controls --------------------------------------------------------------------------------------------------

    [Fact]
    public void Control_fires_on_a_row_naming_a_missing_handler()
    {
        var rows = new[] { new SeedRow("x-row.json", "DeletedHandler", AvailabilityChat) };
        var problems = FindProblems(rows, new Dictionary<string, InvocationContextKind>());
        Assert.Single(problems);
        Assert.Contains("not compiled in", problems[0]);
    }

    [Fact]
    public void Control_fires_on_a_chat_row_naming_a_playbook_only_handler()
    {
        var handlers = new Dictionary<string, InvocationContextKind> { ["PlaybookOnly"] = InvocationContextKind.Playbook };
        Assert.Single(FindProblems(new[] { new SeedRow("a.json", "PlaybookOnly", AvailabilityChat) }, handlers));
        Assert.Single(FindProblems(new[] { new SeedRow("b.json", "PlaybookOnly", AvailabilityBoth) }, handlers));
    }

    [Fact]
    public void Control_passes_matching_rows()
    {
        var handlers = new Dictionary<string, InvocationContextKind>
        {
            ["PlaybookOnly"] = InvocationContextKind.Playbook,
            ["ChatOnly"] = InvocationContextKind.Chat,
            ["Either"] = InvocationContextKind.Both,
        };
        var rows = new[]
        {
            new SeedRow("a.json", "PlaybookOnly", 100000000),
            new SeedRow("b.json", "PlaybookOnly", null),
            new SeedRow("c.json", "ChatOnly", AvailabilityChat),
            new SeedRow("d.json", "Either", AvailabilityBoth),
            new SeedRow("e.json", null, AvailabilityChat), // no handler class: not this guard's concern
        };
        Assert.Empty(FindProblems(rows, handlers));
    }

    [Fact]
    public void Control_reads_handler_ids_and_contexts_from_the_compiled_handlers()
    {
        var handlers = CompiledHandlers();
        // A chat-only handler, a both handler, and one of the playbook-only handlers this task re-seeded.
        Assert.Equal(InvocationContextKind.Chat, handlers["WebSearchHandler"]);
        Assert.Equal(InvocationContextKind.Both, handlers["DocumentSearchHandler"]);
        Assert.Equal(InvocationContextKind.Playbook, handlers["FinancialCalculatorHandler"]);
        // HandlerId differs from the class name here (SemanticSearchToolHandler).
        Assert.True(handlers.ContainsKey("SemanticSearchHandler"));
    }

    // ---- implementation --------------------------------------------------------------------------------------------

    internal sealed record SeedRow(string File, string? HandlerClass, int? Availability);

    internal static List<string> FindProblems(
        IEnumerable<SeedRow> rows, IReadOnlyDictionary<string, InvocationContextKind> handlers)
    {
        var problems = new List<string>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.HandlerClass))
            {
                continue;
            }

            if (!handlers.TryGetValue(row.HandlerClass, out var supported))
            {
                problems.Add($"{row.File}: sprk_handlerclass '{row.HandlerClass}' is not compiled in");
                continue;
            }

            var chatRow = row.Availability is AvailabilityChat or AvailabilityBoth;
            if (chatRow && (supported & InvocationContextKind.Chat) == 0)
            {
                problems.Add(
                    $"{row.File}: available in chat ({row.Availability}) but '{row.HandlerClass}' supports {supported} only");
            }
        }

        return problems;
    }

    private static SeedRow ReadRow(string file, string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return ReadRow(file, doc.RootElement);
    }

    private static List<SeedRow> ReadContentSetRows(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => ReadRow(
                "ai-content/sprk_analysistool.json[" +
                (r.TryGetProperty("sprk_name", out var n) ? n.GetString() : "?") + "]", r))
            .ToList();
    }

    private static SeedRow ReadRow(string file, JsonElement r)
    {
        string? handler = r.TryGetProperty("sprk_handlerclass", out var h) && h.ValueKind == JsonValueKind.String
            ? h.GetString()
            : null;
        int? availability = r.TryGetProperty("sprk_availableincontexts", out var a) && a.ValueKind == JsonValueKind.Number
            ? a.GetInt32()
            : null;
        return new SeedRow(file, handler, availability);
    }

    private static Dictionary<string, InvocationContextKind> CompiledHandlers()
    {
        var result = new Dictionary<string, InvocationContextKind>(StringComparer.OrdinalIgnoreCase);
        var types = typeof(IToolHandler).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IToolHandler).IsAssignableFrom(t));
        foreach (var type in types)
        {
            var instance = (IToolHandler)RuntimeHelpers.GetUninitializedObject(type);
            result.TryAdd(instance.HandlerId, instance.SupportedInvocationContexts); // the registry keeps the first
        }

        return result;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
               ?? throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
