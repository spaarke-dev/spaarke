using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-010 part C (uac-r2 design §6 and amendment A3): nothing that runs AFTER the record create asks a caller-access
/// question. The decision commit's access window keeps a caller's access answers between the writes of one executor step
/// and clears them after each step; that is sound only because a step's access questions all come before its one write.
/// A post-create service (or the tail of <c>RecordCreationService.CreateAsync</c>) that asked "may the caller ...?" would
/// get an answer from before the write, so this guard fails it.
/// </summary>
/// <remarks>
/// <para><b>Part 1, the step-12 services.</b> The files of <c>CoreAncestorRestamper</c>, <c>SecureChildShareSynchronizer</c>,
/// <c>AssignedAccessMaterializer</c>, <c>SecureRootFilingGate</c> and <c>SecureRootInheritance</c> (every partial) must name
/// none of <c>IDataverseUserClient</c>, <c>CallerRecordAccessProbe</c> or <c>CallerWriteAuthorization</c>. The scan is over
/// identifier tokens, so comments, XML documentation and string text are not seen.</para>
/// <para><b>Part 2, <c>RecordCreationService</c> after step 11.</b> Roslyn, over every partial of the class. The "tail" is every
/// top-level statement of <c>CreateAsync</c> after the one that holds the step 11 app-only create (the statement that calls
/// <c>UpdateRecordFieldsAsync</c>). The scan follows the tail into every method of the class that it names (by simple name,
/// transitively: step 12's <c>AfterCreateAsync</c> and what it calls) and fails when any of that code names one of the three
/// types above. In the tail itself it also fails on <c>principal</c> and <c>user</c>, the two ways <c>CreateAsync</c> holds
/// the caller's client. If the step 11 statement is not found exactly once, the guard fails (it never passes without a tail).</para>
/// <para><b>Part 2b, calls into other classes</b> (uac-r2, dateless active create 3c). A call in the tail (or in a method it reaches) of the
/// form <c>Type.Method(...)</c> fails, unless <see cref="AllowedPostCreateCalls"/> lists that class and method with its reason, when that
/// method of that BFF class asks a caller-access question: its own declaration names a caller-access type, or a field or property of the class
/// declared with one, or (transitively) another method of the same class that does. A pure helper of such a class (a noun, a parent list)
/// does not fire. Every allow entry must still ask and must be seen in the real scan (a stale entry fails).</para>
/// <para><b>Limits.</b> A name match, not a type-resolved one: a call into another class is not followed (the services above
/// are covered by part 1, and any new class a post-create step reaches must be added to <c>StepTwelveServices</c>); part 2b sees a call
/// written with the class name (static or qualified), not one through an instance field; a method
/// the tail names is followed by name, so two methods with one name are both checked (over-approximation, never under). A
/// caller-access question asked through a type this guard does not list is not seen; the three types are the whole of the
/// caller-access surface the part C window serves.</para>
/// <para>Enforced by: this guard (ArchTests, CI and the Stop hook). Must-fire and must-not-fire controls below.</para>
/// </remarks>
public class PostCreateNoCallerAccessGuardTests
{
    /// <remarks>Create-latency item 2 (2026-12-07, uac-r2 condition): the access window and its caller-client view are caller-access
    /// surfaces too, so no post-write step may name them (nor the request property that carries a create's own window).</remarks>
    private static readonly string[] CallerAccessTypes =
    [
        "IDataverseUserClient", "CallerRecordAccessProbe", "CallerWriteAuthorization",
        "DecisionAccessWindow", "DecisionAccessWindowCallerClient", "ICallerClientView", "AccessWindowClosedAtWrite",
    ];

    /// <summary>The request property that carries the route's own window, and the call that ends it.</summary>
    private const string WindowProperty = "AccessWindowClosedAtWrite";
    private const string WindowCloseCall = "Close";

    /// <summary>In the tail of <c>CreateAsync</c> only: the names under which it holds the caller's client.</summary>
    private static readonly string[] CallerHolders = ["principal", "user"];

    /// <summary>The step 12 services, by class name; each is scanned in every file named <c>Name.cs</c> or <c>Name.*.cs</c>.</summary>
    private static readonly string[] StepTwelveServices =
    [
        "CoreAncestorRestamper",
        "SecureChildShareSynchronizer",
        "AssignedAccessMaterializer",
        "SecureRootFilingGate",
        "SecureRootInheritance",
    ];

    private const string CreateMethod = "CreateAsync";
    private const string StepElevenCall = "UpdateRecordFieldsAsync";

    /// <summary>
    /// Part 2b: the calls the post-create tail may make into a method that asks caller-access questions, each with its reason. Any other such
    /// method, called after the write, fails.
    /// </summary>
    internal static readonly (string Class, string Method, string Reason)[] AllowedPostCreateCalls =
    [
        ("IpCreatingActionRaiser", "AfterCreateHookAsync",
            "post-commit AppendTo probe for the creating-Action raise (062), not the decision window"),
    ];

    private static readonly string BffRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");

    // ── Part 1: the step 12 services ──────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "ISS-010 C: the step-12 post-create services reference no caller-access type")]
    public void StepTwelveServices_ReferenceNoCallerAccessType()
    {
        var violations = new List<string>();
        foreach (var service in StepTwelveServices)
        {
            var files = ServiceFiles(service).ToList();
            Assert.True(files.Count > 0, $"No source file found for the step 12 service {service}; rename it here too.");
            foreach (var file in files)
                violations.AddRange(ServiceViolations(SourceScan.Relative(file), File.ReadAllText(file)));
        }

        Assert.True(violations.Count == 0,
            "A step 12 post-create service asks a caller-access question. It runs after the record's create, so the decision "
            + "commit's access window (ISS-010 part C) could serve it an answer from before that write:\n  "
            + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "ISS-010 C: the step-12 scan fires on each caller-access type and not on a comment or string")]
    public void ServiceScan_MustFireAndMustNotFire()
    {
        foreach (var type in CallerAccessTypes)
        {
            var fired = ServiceViolations("fixture.cs", $"class Svc {{ private readonly {type} _x; }}");
            Assert.Single(fired);
            Assert.Contains(type, fired[0], StringComparison.Ordinal);
        }

        Assert.Single(ServiceViolations("fixture.cs", "class Svc { async Task Go() { await CallerWriteAuthorization.WhoAmIAsync(c, ct); } }"));

        const string clean = """
            /// <summary>Not <see cref="CallerWriteAuthorization"/> and not IDataverseUserClient.</summary>
            class Svc
            {
                // CallerRecordAccessProbe is mentioned in a comment only.
                private const string Text = "IDataverseUserClient CallerWriteAuthorization";
                private readonly IDataverseWebApiClient _webApi;
            }
            """;
        Assert.Empty(ServiceViolations("fixture.cs", clean));
    }

    // ── Part 2: RecordCreationService after step 11 ───────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "ISS-010 C: RecordCreationService after the step-11 create asks no caller-access question")]
    public void RecordCreationService_AfterStepEleven_AsksNoCallerAccessQuestion()
    {
        var files = Directory.EnumerateFiles(Path.Combine(BffRoot, "Services", "RecordCreation"), "RecordCreationService*.cs").ToList();
        Assert.NotEmpty(files);
        var askingMethods = CallerAccessMethods();
        var result = TailViolations(files.Select(f => (SourceScan.Relative(f), File.ReadAllText(f))).ToList(), askingMethods);

        Assert.True(result.AnchorFound,
            $"RecordCreationService.{CreateMethod} no longer has exactly one top-level statement calling {StepElevenCall} (the step 11 "
            + "app-only create), so the post-create tail cannot be found. Update this guard to the new shape; do not skip it.");

        // A pass must not be vacuous: the tail must reach step 12's method and what it calls.
        Assert.Contains("AfterCreateAsync", result.MethodsChecked);
        Assert.Contains("GrantAssignedAccessAsync", result.MethodsChecked);

        // Part 2b is not vacuous either: every allow entry names a method that asks a caller-access question, and the tail makes that call.
        foreach (var (cls, method, reason) in AllowedPostCreateCalls)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), $"The allow entry {cls}.{method} has no reason.");
            Assert.True(askingMethods.TryGetValue(cls, out var asks) && asks.Contains(method),
                $"The allow entry {cls}.{method} names a method that no longer asks a caller-access question (or was renamed); remove or update it.");
            Assert.True(result.AllowedCallsSeen.Contains($"{cls}.{method}"),
                $"The allow entry {cls}.{method} is stale: the post-create tail no longer makes that call. Remove it.");
        }

        Assert.True(result.Violations.Count == 0,
            "RecordCreationService's code after the step 11 create asks (or can reach) a caller-access question. The decision "
            + "commit's access window (ISS-010 part C) could serve it an answer from before that write:\n  "
            + string.Join("\n  ", result.Violations));
    }

    [Fact(DisplayName = "ISS-010 C: the tail scan fires directly, through a callee and on the caller's client, and not before the create")]
    public void TailScan_MustFireAndMustNotFire()
    {
        // Must fire: a direct reference in the tail.
        Assert.Single(Tail(Fixture(after: "await CallerWriteAuthorization.WhoAmIAsync(null, ct);")).Violations);

        // Must fire: the tail names the caller's client by its holder name.
        Assert.NotEmpty(Tail(Fixture(after: "await principal.Client.GetAsync(ct);")).Violations);
        Assert.NotEmpty(Tail(Fixture(after: "await user.GetAsync(ct);")).Violations);

        // Must fire: through a callee, two hops down, and through a method group.
        const string hops = """
            private async Task Post() { await Deeper(); }
            private async Task Deeper() { var p = CallerRecordAccessProbe.Create(); await Task.CompletedTask; }
            """;
        var transitive = Tail(Fixture(after: "await Post();", members: hops));
        Assert.Single(transitive.Violations);
        Assert.Contains("Deeper", transitive.Violations[0], StringComparison.Ordinal);
        Assert.Contains("Post", transitive.MethodsChecked);

        const string group = "private Task Grab(IDataverseUserClient c) => Task.CompletedTask;";
        Assert.NotEmpty(Tail(Fixture(after: "Run(Grab);", members: group)).Violations);

        // Must NOT fire: the same references before the create, and in a method only the pre-create code calls.
        const string before = "await CallerWriteAuthorization.WhoAmIAsync(null, ct); await user.GetAsync(ct); await Decide();";
        const string preOnly = "private async Task Decide(IDataverseUserClient user) { await CallerRecordAccessProbe.Ask(user); }";
        var clean = Tail(Fixture(before: before, after: "await AfterOnly();", members: preOnly + " private Task AfterOnly() => Task.CompletedTask;"));
        Assert.True(clean.AnchorFound);
        Assert.Empty(clean.Violations);
        Assert.Contains("AfterOnly", clean.MethodsChecked);
        Assert.DoesNotContain("Decide", clean.MethodsChecked);

        // Must NOT fire: comments and strings in the tail.
        Assert.Empty(Tail(Fixture(after: "var s = \"CallerWriteAuthorization user\"; // principal user CallerRecordAccessProbe")).Violations);

        // The anchor is required: no step 11 statement, or two of them, is reported, never passed.
        Assert.False(Tail("class RecordCreationService { Task<int> CreateAsync() { return Task.FromResult(1); } }").AnchorFound);
        Assert.False(Tail(Fixture(after: "await _appOnly.UpdateRecordFieldsAsync(t, id, f, ct);")).AnchorFound);
    }

    [Fact(DisplayName = "uac-r2 3c: a post-create call to a caller-access method fails unless allow-listed, directly and through a callee")]
    public void CrossClassCallScan_MustFireAndMustNotFire()
    {
        // The census of the fixture classes: what asks and what does not.
        var asking = CallerAccessMethods([
            ("raiser.cs", """
                class IpCreatingActionRaiser
                {
                    private readonly CallerRecordAccessProbe _probe;
                    internal static Task AfterCreateHookAsync(object c) => Raise(c);
                    internal static Task AfterStageMoveHookAsync(IDataverseUserClient user) => Task.CompletedTask;
                    private static Task Raise(object c) => Ask();
                    private Task Ask() => _probe.GetCallerRightsAsync();
                    internal static string Noun(string table) => table;
                }
                """),
            ("asker.cs", "class SomeAccessAsker { internal static Task AskAsync(Guid id) => CallerWriteAuthorization.WhoAmIAsync(null, default); }"),
            ("plain.cs", "class PlainHelper { /* CallerRecordAccessProbe */ internal static Task DoAsync(Guid id) => Task.CompletedTask; }"),
        ]);
        Assert.Equal(["AfterCreateHookAsync", "AfterStageMoveHookAsync", "Ask", "Raise"], asking["IpCreatingActionRaiser"].Order(StringComparer.Ordinal));
        Assert.Contains("AskAsync", asking["SomeAccessAsker"]);
        Assert.False(asking.ContainsKey("PlainHelper"), "a comment is not a question");

        // Must NOT fire: the allow-listed call, written short or fully qualified; a pure helper of an asking class; a plain class.
        var allowed = Tail(Fixture(after: "await IpCreatingActionRaiser.AfterCreateHookAsync(ctx, table, id, raise, _logger);"), asking);
        Assert.Empty(allowed.Violations);
        Assert.Contains("IpCreatingActionRaiser.AfterCreateHookAsync", allowed.AllowedCallsSeen);
        Assert.Empty(Tail(Fixture(after: "await Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.AfterCreateHookAsync(ctx, table, id, raise, _logger);"), asking).Violations);
        Assert.Empty(Tail(Fixture(after: "var n = IpCreatingActionRaiser.Noun(table);"), asking).Violations);
        Assert.Empty(Tail(Fixture(after: "await PlainHelper.DoAsync(id);"), asking).Violations);

        // Must fire: any other post-create call to an asking method, the same class's other hook included.
        var other = Tail(Fixture(after: "await IpCreatingActionRaiser.AfterStageMoveHookAsync(null);"), asking);
        Assert.Single(other.Violations);
        Assert.Contains("IpCreatingActionRaiser.AfterStageMoveHookAsync", other.Violations[0], StringComparison.Ordinal);
        Assert.Single(Tail(Fixture(after: "await SomeAccessAsker.AskAsync(id);"), asking).Violations);
        Assert.Single(Tail(Fixture(after: "await Sprk.Bff.Api.Services.SomeAccessAsker.AskAsync(id);"), asking).Violations);

        // Must fire: through a method of RecordCreationService that the tail reaches.
        var hop = Tail(Fixture(after: "await Post();", members: "private Task Post() => SomeAccessAsker.AskAsync(id);"), asking);
        Assert.Single(hop.Violations);
        Assert.Contains("Post", hop.Violations[0], StringComparison.Ordinal);

        // Must NOT fire: the same call before the write.
        Assert.Empty(Tail(Fixture(before: "await SomeAccessAsker.AskAsync(id);", after: ""), asking).Violations);
    }

    // ── Part 3: the route's own access window closes before the write ─────────────────────────────────────────────────

    [Fact(DisplayName = "Create-latency item 2: RecordCreationService closes the route's access window before the step-11 write")]
    public void RecordCreationService_ClosesTheRoutesAccessWindow_BeforeTheWrite()
    {
        var files = Directory.EnumerateFiles(Path.Combine(BffRoot, "Services", "RecordCreation"), "RecordCreationService*.cs").ToList();
        var result = WindowClose(files.Select(f => (SourceScan.Relative(f), File.ReadAllText(f))).ToList());

        Assert.True(result.AnchorFound, $"RecordCreationService.{CreateMethod} has no single step-11 statement; update this guard.");
        Assert.True(result.Problems.Count == 0,
            "The route's own access window (create-latency item 2) must stop answering at the write: RecordCreationService.CreateAsync "
            + "closes it exactly once, before the step-11 create, and nothing else names it:\n  " + string.Join("\n  ", result.Problems));
    }

    [Fact(DisplayName = "Create-latency item 2: the window-close scan fires on a close after the write, a missing close and a second close")]
    public void WindowCloseScan_MustFireAndMustNotFire()
    {
        const string close = "request.AccessWindowClosedAtWrite?.Close();";
        const string guarded = "try { decision = await Decide(); } finally { " + close + " }";

        // Must NOT fire: the production shape (closed in the checks' finally, before the write), and a plain statement before it.
        var clean = WindowClose([("fixture.cs", Fixture(after: "await AfterCreateAsync();", before: guarded))]);
        Assert.True(clean.AnchorFound);
        Assert.Empty(clean.Problems);
        Assert.Empty(WindowClose([("fixture.cs", Fixture(after: "", before: close))]).Problems);

        // Must fire: closed only after the write; never closed; closed twice; closed in a method; named in the tail.
        Assert.NotEmpty(WindowClose([("fixture.cs", Fixture(after: close))]).Problems);
        Assert.NotEmpty(WindowClose([("fixture.cs", Fixture(after: ""))]).Problems);
        Assert.NotEmpty(WindowClose([("fixture.cs", Fixture(after: "", before: close + " " + close))]).Problems);
        Assert.NotEmpty(WindowClose([("fixture.cs", Fixture(after: "", before: "Shut();", members: "private void Shut() { " + close + " }"))]).Problems);

        // The tail scan (part 2) fires on the window types and the property, directly and through a callee.
        Assert.NotEmpty(Tail(Fixture(after: "var w = DecisionAccessWindow.Of(http);")).Violations);
        Assert.NotEmpty(Tail(Fixture(after: "await Later();", members: "private Task Later(ICallerClientView v) => Task.CompletedTask;")).Violations);
        Assert.NotEmpty(Tail(Fixture(after: "var w = request.AccessWindowClosedAtWrite;")).Violations);
        Assert.NotEmpty(ServiceViolations("fixture.cs", "class Svc { void M(HttpContext h) { var w = DecisionAccessWindow.Of(h); } }"));
    }

    internal sealed record WindowCloseResult(bool AnchorFound, IReadOnlyList<string> Problems);

    /// <summary>
    /// The close of <see cref="WindowProperty"/> in <c>RecordCreationService</c>: exactly one <c>….AccessWindowClosedAtWrite?.Close()</c>
    /// (or <c>.Close()</c>) in the class, inside a top-level statement of <c>CreateAsync</c> that comes BEFORE the step-11 statement.
    /// </summary>
    internal static WindowCloseResult WindowClose(IReadOnlyList<(string File, string Source)> partials)
    {
        MethodDeclarationSyntax? create = null;
        var closes = new List<(string File, InvocationExpressionSyntax Call)>();
        foreach (var (file, source) in partials)
        {
            var root = CSharpSyntaxTree.ParseText(source).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == "RecordCreationService"))
            {
                closes.AddRange(cls.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsWindowClose).Select(c => (file, c)));
                create ??= cls.Members.OfType<MethodDeclarationSyntax>()
                    .FirstOrDefault(m => m.Identifier.ValueText == CreateMethod && m.Body is not null && CreateStatements(m).Any(CallsStepEleven));
            }
        }

        if (create is null)
            return new WindowCloseResult(false, []);
        var statements = CreateStatements(create).ToList();
        var anchors = statements.Where(CallsStepEleven).ToList();
        if (anchors.Count != 1)
            return new WindowCloseResult(false, []);

        var problems = new List<string>();
        if (closes.Count != 1)
            problems.Add($"{WindowProperty} is closed {closes.Count} time(s); it is closed exactly once, before the write");

        var anchorIndex = statements.IndexOf(anchors[0]);
        foreach (var (file, call) in closes)
        {
            var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var holder = statements.FirstOrDefault(s => s.Span.Contains(call.Span));
            if (holder is null || !ReferenceEquals(call.FirstAncestorOrSelf<MethodDeclarationSyntax>(), create))
                problems.Add($"{file}:{line} closes {WindowProperty} outside CreateAsync's own statements");
            else if (statements.IndexOf(holder) >= anchorIndex)
                problems.Add($"{file}:{line} closes {WindowProperty} at or after the step-11 write");
        }

        return new WindowCloseResult(true, problems);
    }

    private static bool IsWindowClose(InvocationExpressionSyntax call)
    {
        var (name, target) = call.Expression switch
        {
            MemberAccessExpressionSyntax m => (m.Name.Identifier.ValueText, (ExpressionSyntax)m.Expression),
            MemberBindingExpressionSyntax b when call.Parent is ConditionalAccessExpressionSyntax c => (b.Name.Identifier.ValueText, c.Expression),
            _ => (null, null),
        };
        return name == WindowCloseCall
               && target is MemberAccessExpressionSyntax { Name.Identifier.ValueText: WindowProperty } or IdentifierNameSyntax { Identifier.ValueText: WindowProperty };
    }

    // ── The scanners ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static IEnumerable<string> ServiceFiles(string service) =>
        Directory.EnumerateFiles(BffRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return name.Equals(service + ".cs", StringComparison.Ordinal)
                       || (name.StartsWith(service + ".", StringComparison.Ordinal) && name.EndsWith(".cs", StringComparison.Ordinal));
            });

    internal static IReadOnlyList<string> ServiceViolations(string file, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        return tree.GetRoot().DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken) && CallerAccessTypes.Contains(t.ValueText, StringComparer.Ordinal))
            .Select(t => $"{file}:{t.GetLocation().GetLineSpan().StartLinePosition.Line + 1} names {t.ValueText}")
            .ToList();
    }

    internal sealed record TailResult(
        bool AnchorFound, IReadOnlyList<string> Violations, IReadOnlyCollection<string> MethodsChecked, IReadOnlyCollection<string> AllowedCallsSeen);

    /// <summary>Part 2b: per BFF class, the methods that ask a caller-access question (files pre-filtered by text, then parsed).</summary>
    private static IReadOnlyDictionary<string, HashSet<string>> CallerAccessMethods() =>
        CallerAccessMethods(Directory.EnumerateFiles(BffRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (SourceScan.Relative(f), File.ReadAllText(f)))
            .Where(f => CallerAccessTypes.Any(t => f.Item2.Contains(t, StringComparison.Ordinal)))
            .ToList());

    /// <summary>
    /// Per class (by simple name; partials merged): the methods whose declaration names a caller-access type or a field or property of the class
    /// declared with one, and, to a fixed point, the methods that name such a method of the same class. RecordCreationService itself is left out:
    /// its own methods are followed by part 2.
    /// </summary>
    internal static IReadOnlyDictionary<string, HashSet<string>> CallerAccessMethods(IReadOnlyList<(string File, string Source)> sources)
    {
        static bool IsAccessType(SyntaxToken t) => t.IsKind(SyntaxKind.IdentifierToken) && CallerAccessTypes.Contains(t.ValueText, StringComparer.Ordinal);

        var members = new Dictionary<string, (HashSet<string> Fields, List<MethodDeclarationSyntax> Methods)>(StringComparer.Ordinal);
        foreach (var (_, source) in sources)
        {
            foreach (var type in CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var name = type.Identifier.ValueText;
                if (name == "RecordCreationService")
                    continue;
                if (!members.TryGetValue(name, out var entry))
                    members[name] = entry = (new HashSet<string>(StringComparer.Ordinal), []);
                foreach (var field in type.Members.OfType<FieldDeclarationSyntax>().Where(f => f.Declaration.Type.DescendantTokens().Any(IsAccessType)))
                    entry.Fields.UnionWith(field.Declaration.Variables.Select(v => v.Identifier.ValueText));
                foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>().Where(p => p.Type.DescendantTokens().Any(IsAccessType)))
                    entry.Fields.Add(property.Identifier.ValueText);
                if (type.ParameterList is { } primary)
                    entry.Fields.UnionWith(primary.Parameters.Where(p => p.Type?.DescendantTokens().Any(IsAccessType) == true).Select(p => p.Identifier.ValueText));
                entry.Methods.AddRange(type.Members.OfType<MethodDeclarationSyntax>());
            }
        }

        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (name, (fields, methods)) in members)
        {
            var asks = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in methods)
            {
                if (method.DescendantTokens().Any(t => IsAccessType(t) || (t.IsKind(SyntaxKind.IdentifierToken) && fields.Contains(t.ValueText))))
                    asks.Add(method.Identifier.ValueText);
            }

            bool grew;
            do
            {
                grew = false;
                foreach (var method in methods.Where(m => !asks.Contains(m.Identifier.ValueText)))
                {
                    if (method.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && asks.Contains(t.ValueText)))
                        grew |= asks.Add(method.Identifier.ValueText);
                }
            }
            while (grew);

            if (asks.Count > 0)
                result[name] = asks;
        }

        return result;
    }

    internal static TailResult TailViolations(
        IReadOnlyList<(string File, string Source)> partials, IReadOnlyDictionary<string, HashSet<string>>? askingMethods = null)
    {
        var methods = new Dictionary<string, List<(string File, MethodDeclarationSyntax Method)>>(StringComparer.Ordinal);
        MethodDeclarationSyntax? create = null;
        var createFile = string.Empty;
        foreach (var (file, source) in partials)
        {
            var root = CSharpSyntaxTree.ParseText(source).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                         .Where(c => c.Identifier.ValueText == "RecordCreationService"))
            {
                foreach (var method in cls.Members.OfType<MethodDeclarationSyntax>())
                {
                    var name = method.Identifier.ValueText;
                    if (!methods.TryGetValue(name, out var list))
                        methods[name] = list = [];
                    list.Add((file, method));
                    if (name == CreateMethod && method.Body is not null)
                    {
                        // The one CreateAsync with a step 11 statement is the pipeline; any other overload is not it.
                        if (CreateStatements(method).Any(s => CallsStepEleven(s)))
                        {
                            create = method;
                            createFile = file;
                        }
                    }
                }
            }
        }

        if (create is null)
            return new TailResult(false, [], [], []);

        var statements = CreateStatements(create);
        var anchors = statements.Where(CallsStepEleven).ToList();
        if (anchors.Count != 1)
            return new TailResult(false, [], [], []);

        var tail = statements.SkipWhile(s => s != anchors[0]).Skip(1).ToList();
        var violations = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var allowedSeen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string Where, SyntaxNode Node, bool IsTail)>();
        foreach (var s in tail)
            queue.Enqueue(($"{createFile} (CreateAsync after step 11)", s, true));

        while (queue.Count > 0)
        {
            var (where, node, isTail) = queue.Dequeue();
            if (askingMethods is not null)
            {
                foreach (var call in node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                {
                    if (call.Expression is not MemberAccessExpressionSyntax member || RightmostName(member.Expression) is not { } target
                        || !askingMethods.TryGetValue(target, out var asks) || !asks.Contains(member.Name.Identifier.ValueText))
                    {
                        continue;
                    }

                    var method = member.Name.Identifier.ValueText;
                    if (AllowedPostCreateCalls.Any(a => a.Class == target && a.Method == method))
                    {
                        allowedSeen.Add($"{target}.{method}");
                        continue;
                    }

                    var callLine = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{where} line {callLine}: calls {target}.{method}, which asks a caller-access question (not in AllowedPostCreateCalls)");
                }
            }

            foreach (var token in node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)))
            {
                var text = token.ValueText;
                var line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                if (CallerAccessTypes.Contains(text, StringComparer.Ordinal) || (isTail && CallerHolders.Contains(text, StringComparer.Ordinal)))
                    violations.Add($"{where} line {line}: names {text}");

                if (methods.TryGetValue(text, out var targets) && text != CreateMethod && visited.Add(text))
                {
                    foreach (var (file, method) in targets)
                        queue.Enqueue(($"{file} method {text} (reached from the post-create tail)", method, false));
                }
            }
        }

        return new TailResult(true, violations, visited.ToList(), allowedSeen.ToList());
    }

    private static string? RightmostName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        _ => null,
    };

    private static IReadOnlyList<StatementSyntax> CreateStatements(MethodDeclarationSyntax create) =>
        create.Body?.Statements.ToList() ?? [];

    private static bool CallsStepEleven(StatementSyntax statement) =>
        statement.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i =>
            i.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText == StepElevenCall,
                IdentifierNameSyntax n => n.Identifier.ValueText == StepElevenCall,
                _ => false,
            });

    // ── Fixtures ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private static TailResult Tail(string source, IReadOnlyDictionary<string, HashSet<string>>? askingMethods = null) =>
        TailViolations([("fixture.cs", source)], askingMethods);

    /// <summary>A <c>RecordCreationService</c> whose <c>CreateAsync</c> has one step 11 create between <paramref name="before"/> and <paramref name="after"/>.</summary>
    private static string Fixture(string after, string before = "", string members = "") =>
        $$"""
        partial class RecordCreationService
        {
            internal async Task<int> CreateAsync(Request request, Principal principal, CancellationToken ct)
            {
                {{before}}
                for (var attempt = 1; ; attempt++)
                {
                    await _appOnly.UpdateRecordFieldsAsync(table, id, fields, ct);
                    break;
                }
                {{after}}
                return 1;
            }
            {{members}}
        }
        """;
}
