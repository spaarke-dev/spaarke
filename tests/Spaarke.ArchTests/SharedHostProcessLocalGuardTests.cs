using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The test source the two shared-host guards (<see cref="SharedHostProcessLocalGuardTests"/> and
/// <see cref="SharedHostDerivationGuardTests"/>) scan: <c>tests/unit/Sprk.Bff.Api.Tests</c>, the KEEP folders compiled into it
/// (<c>tests/integration/{auth,regression,data-mutation,tenant,contract,seam}</c>, <c>tests/unit/domain</c>) and nothing else
/// (bff-test-host-sharing-r1 spec FR-10, FR-11). Read through <see cref="SourceScan"/>, parsed once per test process.
/// </summary>
internal static class SharedHostGuardScope
{
    /// <summary>The scanned folders (repo-relative, forward slashes).</summary>
    internal static readonly string[] Roots =
    [
        "tests/unit/Sprk.Bff.Api.Tests/",
        "tests/integration/auth/",
        "tests/integration/regression/",
        "tests/integration/data-mutation/",
        "tests/integration/tenant/",
        "tests/integration/contract/",
        "tests/integration/seam/",
        "tests/unit/domain/",
    ];

    private static readonly Lazy<IReadOnlyList<(string Key, string File)>> ScopeFiles = new(() =>
        SourceScan.TestSourceFiles()
            .Select(f => (Key: SourceScan.Relative(f).Replace('\\', '/'), File: f))
            .Where(f => Roots.Any(root => f.Key.StartsWith(root, StringComparison.Ordinal)))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .ToList());

    /// <summary>
    /// Every in-scope <c>.cs</c> file (repo-relative path) with its syntax tree, ordered by path. Parsed as it is enumerated and not
    /// kept: about 60 MB of source parses into far more than that in trees, and this test process already holds the text snapshot.
    /// </summary>
    internal static IEnumerable<(string Path, SyntaxTree Tree)> Files => FilesWhere(_ => true);

    /// <summary>The in-scope files whose repo-relative path passes <paramref name="include"/>, parsed only after the filter.</summary>
    internal static IEnumerable<(string Path, SyntaxTree Tree)> FilesWhere(Func<string, bool> include) =>
        ScopeFiles.Value.Where(f => include(f.Key)).Select(f => (f.Key, Parse(SourceScan.ReadText(f.File))));

    /// <summary>Syntax only (no semantic model); comments and string literals are never mistaken for code.</summary>
    internal static SyntaxTree Parse(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
}

/// <summary>
/// bff-test-host-sharing-r1 FR-10 (task 003; design section 4.6): a test host lives inside the test process and nothing a test
/// takes is shared with another process. No test source in scope may listen on a fixed port, take a named OS object, map a
/// file, or write to a fixed path under the temp folder.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> Twenty sessions run <c>dotnet test</c> on one machine, and CI runs shards side by side. A fixture that binds a
/// fixed port, takes a named <c>Mutex</c>, <c>Semaphore</c> or <c>EventWaitHandle</c>, maps a file, or writes a fixed-name file in
/// the temp folder makes those runs queue behind each other or fail on each other, and the symptom (a hang or a bind error in
/// someone else's run) does not point at the test that caused it. The owner's requirement (2026-12-09) is that sharing a host
/// stays inside one process, so the sessions never share a resource. Sanctioned today and not flagged: a random port (port 0:
/// <c>UseKestrel</c> listening on 0, <c>UseUrls("http://127.0.0.1:0")</c>, <c>WireMockServer.Start()</c> as in
/// <c>GraphWireMockFixture</c>), an in-memory <c>TestServer</c>, an unnamed or in-process primitive (<c>new Mutex()</c>,
/// <c>SemaphoreSlim</c>), and a temp path with a unique component.</para>
/// <para><b>Enforced by:</b> this source scan (CI and the Stop hook; a structural fitness function, ADR-038 Amendment A1). It reads each <c>.cs</c> file through
/// <see cref="SourceScan.ReadText"/> (shared per-process snapshot) and parses it as a C# syntax tree (no semantic model; a
/// <c>//</c> inside a URL string breaks <see cref="SourceScan.CodeText"/>, which would hide a fixed <c>UseUrls</c> port). Flagged:</para>
/// <list type="bullet">
/// <item><b>Fixed port.</b> <c>UseUrls(..)</c> with any URL whose port is not the literal <c>0</c> (missing, fixed, or an argument that is
/// not a string literal); <c>ListenLocalhost</c>, <c>ListenAnyIP</c> and <c>Listen(IPAddress.., port)</c> (also
/// <c>Listen(new IPEndPoint(.., port))</c>) with a port that is not the literal <c>0</c> (<c>UseKestrel(k =&gt; k.Listen(..))</c> is the
/// usual home); <c>WireMockServer.Start(port)</c> with a non-zero literal.</item>
/// <item><b>Named OS object.</b> <c>new Mutex(.., name, ..)</c>, <c>new Semaphore(.., .., name)</c>, <c>new EventWaitHandle(.., .., name)</c>
/// with a name that is not <c>null</c> (positional or <c>name:</c>); and <c>Mutex.OpenExisting</c>, <c>Semaphore.OpenExisting</c>,
/// <c>EventWaitHandle.OpenExisting</c> (and the <c>Try</c> forms), which open a named object by definition.</item>
/// <item><b><c>MemoryMappedFile</c>.</b> Any use of the type.</item>
/// <item><b>Fixed temp path.</b> A path built from <c>Path.GetTempPath()</c> and constants only (<c>Path.Combine</c>/<c>Path.Join</c>, <c>+</c>, an
/// interpolated string with no interpolation; a <c>const</c> or <c>static readonly</c> string with a constant initialiser counts as
/// a constant). Any non-constant part (<c>Guid.NewGuid()</c>, <c>Path.GetRandomFileName()</c>, a variable) makes it unique.</item>
/// </list>
/// <para>Beyond the constructs spec FR-10 names, two are included because each is the same hazard reached by the obvious other
/// route: a fixed WireMock port (the design names <c>GraphWireMockFixture</c> as the sanctioned random-port shape, so a fixed one is its
/// direct counterpart) and <c>OpenExisting</c> (taking a named object without constructing it).</para>
/// <para><b>Scope.</b> Every <c>.cs</c> file in <see cref="SharedHostGuardScope.Roots"/>, not only fixtures: a fixture cannot be told
/// from a helper by name, and none of these constructs is acceptable in a test or a helper either. The arch tests' own
/// <c>HandshakeOnlyRedis</c> (random loopback port) is outside the scanned folders and needs no entry.</para>
/// <para><b>Today's tree</b> has no violation, so there is no allowlist. If an owner decision ever accepts one, add an entry to
/// <see cref="Allowlist"/> (repo-relative file path to written reason and ADR citation); <see cref="EveryAllowlistEntryHasAReasonAndACitation"/>
/// and <see cref="NoAllowlistEntryIsStale"/> hold it to that and stop it outliving the code.</para>
/// <para><b>Known limits (K-class).</b> A fixed temp path through an identifier the scan cannot resolve to a constant is treated as
/// unique (it passes); a bare <c>UseKestrel()</c> (Kestrel's default fixed port) and the <c>ASPNETCORE_URLS</c> environment variable are
/// not seen; <c>Listen</c> is recognised by an <c>IPAddress</c>/<c>IPEndPoint</c> argument, so another API that listens is not seen;
/// types are matched by their last name segment, not resolved.</para>
/// <para><b>Maintenance procedure.</b></para>
/// <list type="number">
/// <item>A new construct goes in <see cref="Scan"/> with one row in <see cref="MustFire"/> (and, if it has a sanctioned look-alike, one
/// in <see cref="MustNotFire"/>) in the same change.</item>
/// <item>On a failure, fix the fixture: bind port 0, drop the name (or use <c>SemaphoreSlim</c>), add a unique component to the path.
/// Do not add an allowlist entry to make a fixture pass; the only exception is an owner decision, recorded in the entry's reason with its
/// date and where it was made.</item>
/// <item>Removing a scanned folder or a construct needs the same owner decision; the vacuity control
/// (<see cref="TheScanReachesTheSanctionedRandomPortSites"/>) fails if the scan stops seeing today's random-port sites.</item>
/// </list>
/// </remarks>
public sealed class SharedHostProcessLocalGuardTests
{
    /// <summary>
    /// Files (repo-relative) allowed to contain a construct this guard flags, each with a written reason and an ADR citation.
    /// Empty today: the tree has no violation.
    /// </summary>
    private static readonly Dictionary<string, string> Allowlist = new(StringComparer.Ordinal);

    private const string FixHint =
        "Keep a test host inside the test process: bind port 0 (UseKestrel + Listen(.., 0), UseUrls(\"http://127.0.0.1:0\"), "
        + "WireMockServer.Start()) or use an in-memory TestServer; no named Mutex/Semaphore/EventWaitHandle (SemaphoreSlim is "
        + "fine); no MemoryMappedFile; give every temp path a unique component (Guid.NewGuid()). See "
        + "projects/bff-test-host-sharing-r1/design.md section 4.6.";

    internal readonly record struct Finding(string Construct, int Line, string Code);

    [Fact]
    public void NoTestSourceHoldsAProcessSharedResource()
    {
        var offenders = new List<string>();

        foreach (var (path, tree) in SharedHostGuardScope.Files)
        {
            if (Allowlist.ContainsKey(path))
            {
                continue;
            }

            foreach (var finding in Scan(tree))
            {
                offenders.Add($"{path}:{finding.Line}  [{finding.Construct}]  {finding.Code}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Test source holds a resource shared outside its process (a fixed port, a named OS object, a mapped file or a "
            + "fixed temp path), so two sessions or shards running dotnet test can collide on it.\n"
            + FixHint + "\n\n" + string.Join("\n", offenders));
    }

    // ---- Controls: every construct fires; every sanctioned look-alike stays silent ---------------------------------------

    public static TheoryData<string, string> MustFire => new()
    {
        { "fixed-port UseUrls", """UseUrls("http://127.0.0.1:5057");""" },
        { "fixed-port UseUrls", """UseUrls("http://127.0.0.1:0;http://127.0.0.1:5058");""" },
        { "fixed-port UseUrls", """UseUrls("http://localhost");""" },
        { "fixed-port UseUrls", "UseUrls(url);" },
        { "fixed-port Listen", "UseKestrel(k => k.Listen(IPAddress.Loopback, 5001));" },
        { "fixed-port Listen", "UseKestrel(k => k.ListenLocalhost(5002));" },
        { "fixed-port Listen", "UseKestrel(k => k.ListenAnyIP(port));" },
        { "fixed-port Listen", "UseKestrel(k => k.Listen(new IPEndPoint(IPAddress.Loopback, 5003)));" },
        { "fixed-port WireMock", "var server = WireMockServer.Start(9091);" },
        { "named Mutex", """var m = new Mutex(false, "Global\\sprk-test-host");""" },
        { "named Mutex", """var m = new Mutex(initiallyOwned: false, name: "sprk-test-host");""" },
        { "named Mutex", """Mutex m = new(false, "sprk-test-host");""" },
        { "named Semaphore", """var s = new Semaphore(1, 1, "sprk-test-host");""" },
        { "named EventWaitHandle", """var e = new EventWaitHandle(false, EventResetMode.AutoReset, "sprk-test-host");""" },
        { "named OS object (OpenExisting)", """var m = Mutex.OpenExisting("sprk-test-host");""" },
        { "named OS object (OpenExisting)", """Semaphore.TryOpenExisting("sprk-test-host", out var s);""" },
        { "MemoryMappedFile", """var f = MemoryMappedFile.CreateNew("sprk-map", 4096);""" },
        { "fixed temp path", """var dir = Path.Combine(Path.GetTempPath(), "sprk-test-host");""" },
        { "fixed temp path", """var dir = Path.GetTempPath() + "sprk-test-host.json";""" },
        { "fixed temp path", """var dir = $"{Path.GetTempPath()}sprk-test-host.json";""" },
        { "fixed temp path", """var dir = Path.Join(Path.Combine(Path.GetTempPath(), "sprk"), "host");""" },
        { "fixed temp path", """const string FolderName = "sprk-test-host"; var dir = Path.Combine(Path.GetTempPath(), FolderName);""" },
    };

    public static TheoryData<string, string> MustNotFire => new()
    {
        { "random port (UseUrls)", """UseUrls("http://127.0.0.1:0");""" },
        { "random port (UseUrls, two)", """UseUrls("http://127.0.0.1:0", "https://localhost:0/");""" },
        { "random port (Kestrel Listen)", "UseKestrel(k => k.Listen(IPAddress.Loopback, 0));" },
        { "random port (Kestrel ListenLocalhost)", "UseKestrel(k => k.ListenLocalhost(0));" },
        { "random port (IPEndPoint)", "UseKestrel(k => k.Listen(new IPEndPoint(IPAddress.Loopback, 0)));" },
        { "random port (WireMock, GraphWireMockFixture)", "var server = WireMockServer.Start();" },
        { "TestServer fixture", "builder.WebHost.UseTestServer();" },
        { "TestServer fixture (builder chain)", "new WebHostBuilder().UseTestServer().Configure(app => { });" },
        { "unrelated Listen (MeterListener)", """using var l = Listen(scope, out var reasons, "billing.rule.invalid");""" },
        { "unnamed Mutex", "var m = new Mutex();" },
        { "unnamed Mutex (null name)", "var m = new Mutex(false, null);" },
        { "unnamed Semaphore", "var s = new Semaphore(1, 1);" },
        { "unnamed EventWaitHandle", "var e = new EventWaitHandle(false, EventResetMode.AutoReset);" },
        { "in-process SemaphoreSlim", "var s = new SemaphoreSlim(1, 1);" },
        { "unique temp path (Guid)", """var dir = Path.Combine(Path.GetTempPath(), "compose-042-" + Guid.NewGuid().ToString("N"));""" },
        { "unique temp path (random name)", "var dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());" },
        { "unique temp path (nested Combine)", """var dir = Path.Combine(Path.Combine(Path.GetTempPath(), "sprk"), Guid.NewGuid().ToString("N"));""" },
        { "unique temp path (interpolated)", """var dir = $"{Path.GetTempPath()}sprk-{Guid.NewGuid():N}";""" },
        { "unique temp path (const prefix)", """const string Prefix = "sprk-"; var dir = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));""" },
        { "temp folder alone", "var temp = Path.GetTempPath();" },
        {
            "comment and string mentions",
            "// new Mutex(false, \"x\"); MemoryMappedFile; UseUrls(\"http://h:80\")\n"
            + "var note = \"new Mutex(false, \\\"x\\\") and Path.Combine(Path.GetTempPath(), \\\"fixed\\\")\";"
        },
    };

    [Theory]
    [MemberData(nameof(MustFire))]
    public void NegativeControl_EachProcessSharedConstructIsFlagged(string construct, string snippet)
    {
        var findings = Scan(Wrap(snippet));

        Assert.Contains(findings, f => f.Construct == construct);
    }

    [Theory]
    [MemberData(nameof(MustNotFire))]
    public void PositiveControl_SanctionedShapesAreNotFlagged(string description, string snippet)
    {
        var findings = Scan(Wrap(snippet));

        Assert.True(findings.Count == 0,
            $"'{description}' is a sanctioned shape but was flagged: {string.Join("; ", findings.Select(f => $"[{f.Construct}] {f.Code}"))}");
    }

    [Fact]
    public void NegativeControl_EveryConstructNamedInSpecFr10HasARow()
    {
        // The controls above are one table; this fails if a construct loses its last row, so a shrinking table cannot
        // silently turn a construct into an unguarded one.
        var covered = MustFire.Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);
        string[] required =
        [
            "fixed-port UseUrls", "fixed-port Listen", "named Mutex", "named Semaphore", "named EventWaitHandle",
            "MemoryMappedFile", "fixed temp path",
        ];

        Assert.Empty(required.Where(c => !covered.Contains(c)));
    }

    [Fact]
    public void TheScanReachesTheSanctionedRandomPortSites()
    {
        // Guards against the vacuous pass: if the folders or the parse were wrong the rule above would be green while
        // checking nothing. Today's tree has about ten sites that bind port 0; they are the shape the guard must see and accept.
        var fileCount = 0;
        var randomPortSites = 0;
        foreach (var (_, tree) in SharedHostGuardScope.Files)
        {
            fileCount++;
            randomPortSites += RandomPortSites(tree);
        }

        Assert.True(fileCount > 1000,
            $"Expected the scan to cover the Sprk.Bff.Api.Tests tree and the KEEP folders; it saw {fileCount} files.");
        Assert.True(randomPortSites >= 5,
            $"Expected the tree to contain several random-port (port 0) Kestrel/UseUrls sites; found {randomPortSites}. Either the scan "
            + "no longer reaches the fixtures (making the rule above vacuous) or the fixtures were consolidated; verify which before lowering this floor.");
    }

    [Fact]
    public void EveryAllowlistEntryHasAReasonAndACitation()
    {
        var weak = Allowlist
            .Where(e => e.Value.Length < 20 || !Regex.IsMatch(e.Value, @"ADR-\d+"))
            .Select(e => e.Key)
            .ToList();

        Assert.True(weak.Count == 0, "Allowlist entries need a written reason and an ADR citation (ADR-038 A1): " + string.Join(", ", weak));
    }

    [Fact]
    public void NoAllowlistEntryIsStale()
    {
        // Only the allowlisted files are parsed (none while the allowlist is empty), not the whole tree.
        var live = SharedHostGuardScope.FilesWhere(Allowlist.ContainsKey)
            .Where(f => Scan(f.Tree).Count > 0)
            .Select(f => f.Path)
            .ToHashSet(StringComparer.Ordinal);
        var stale = Allowlist.Keys.Where(path => !live.Contains(path)).ToList();

        Assert.True(stale.Count == 0, "Allowlist entries whose file is gone or no longer holds a flagged construct (remove them): " + string.Join(", ", stale));
    }

    // ---- The scan ------------------------------------------------------------------------------------------------------

    private static SyntaxTree Wrap(string snippet) =>
        SharedHostGuardScope.Parse("class PlantedFixture { void Run() {\n" + snippet + "\n} }");

    internal static IReadOnlyList<Finding> Scan(SyntaxTree tree)
    {
        var root = tree.GetRoot();
        var constants = ConstantStrings(root);
        var found = new List<Finding>();

        void Add(string construct, SyntaxNode node) =>
            found.Add(new Finding(construct, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, Compact(node)));

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation:
                    ScanInvocation(invocation, constants, Add);
                    break;

                case BaseObjectCreationExpressionSyntax creation:
                    var type = CreatedTypeName(creation);
                    var args = creation.ArgumentList?.Arguments ?? default;
                    var construct = type switch
                    {
                        "Mutex" when IsNamed(args, 1) => "named Mutex",
                        "Semaphore" when IsNamed(args, 2) => "named Semaphore",
                        "EventWaitHandle" when IsNamed(args, 2) => "named EventWaitHandle",
                        _ => null,
                    };
                    if (construct is not null)
                    {
                        Add(construct, creation);
                    }

                    break;

                case IdentifierNameSyntax { Identifier.ValueText: "MemoryMappedFile" }:
                    Add("MemoryMappedFile", node);
                    break;

                case AssignmentExpressionSyntax
                {
                    Left: IdentifierNameSyntax { Identifier.ValueText: "Port" },
                    Right: LiteralExpressionSyntax port,
                    Parent: InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax settings },
                } when CreatedTypeName(settings) == "WireMockServerSettings" && !IsZero(port):
                    Add("fixed-port WireMock", node);
                    break;
            }
        }

        return found;
    }

    private static void ScanInvocation(
        InvocationExpressionSyntax invocation, IReadOnlyDictionary<string, ExpressionSyntax> constants, Action<string, SyntaxNode> add)
    {
        var (name, receiver) = Callee(invocation);
        var args = invocation.ArgumentList.Arguments;

        switch (name)
        {
            case "UseUrls" when !args.All(a => IsRandomPortUrl(a.Expression)) || args.Count == 0:
                add("fixed-port UseUrls", invocation);
                break;

            case "ListenLocalhost" or "ListenAnyIP" when args.Count > 0 && !IsZero(args[0].Expression):
                add("fixed-port Listen", invocation);
                break;

            case "Listen" when args.Count >= 2 && args[0].Expression.ToString().Contains("IPAddress", StringComparison.Ordinal)
                               && !IsZero(args[1].Expression):
                add("fixed-port Listen", invocation);
                break;

            case "Listen" when args.Count == 1 && args[0].Expression is BaseObjectCreationExpressionSyntax endpoint
                               && CreatedTypeName(endpoint) == "IPEndPoint"
                               && endpoint.ArgumentList is { Arguments.Count: >= 2 } endpointArgs
                               && !IsZero(endpointArgs.Arguments[1].Expression):
                add("fixed-port Listen", invocation);
                break;

            case "Start" when LastSegment(receiver) == "WireMockServer" && args.Count == 1
                              && args[0].Expression is LiteralExpressionSyntax wireMockPort && !IsZero(wireMockPort):
                add("fixed-port WireMock", invocation);
                break;

            case "OpenExisting" or "TryOpenExisting" when LastSegment(receiver) is "Mutex" or "Semaphore" or "EventWaitHandle":
                add("named OS object (OpenExisting)", invocation);
                break;

            case "GetTempPath" when args.Count == 0 && LastSegment(receiver) == "Path" && IsFixedTempPath(invocation, constants):
                add("fixed temp path", invocation);
                break;
        }
    }

    /// <summary>The method name and the expression it is called on (null for a bare call).</summary>
    private static (string? Name, ExpressionSyntax? Receiver) Callee(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => (member.Name.Identifier.ValueText, member.Expression),
            MemberBindingExpressionSyntax binding => (binding.Name.Identifier.ValueText, null),
            IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, null),
            _ => (null, null),
        };

    /// <summary>The last identifier of a name (<c>System.IO.Path</c> gives <c>Path</c>); null for anything else.</summary>
    private static string? LastSegment(ExpressionSyntax? expression) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>The created type's last name; for a target-typed <c>new(..)</c>, the declared type it initialises.</summary>
    private static string? CreatedTypeName(BaseObjectCreationExpressionSyntax creation)
    {
        TypeSyntax? type = creation is ObjectCreationExpressionSyntax explicitCreation
            ? explicitCreation.Type
            : (creation.Parent?.Parent?.Parent as VariableDeclarationSyntax)?.Type;

        return type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
    }

    /// <summary>
    /// True when the argument at <paramref name="positionalIndex"/> (or the one named <c>name:</c>) is a name that is not the literal
    /// <c>null</c>. An argument that is not a literal counts as a name: the scan cannot see that it is null at run time.
    /// </summary>
    private static bool IsNamed(SeparatedSyntaxList<ArgumentSyntax> args, int positionalIndex)
    {
        var byName = args.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "name");
        var argument = byName ?? (args.Count > positionalIndex && args[positionalIndex].NameColon is null ? args[positionalIndex] : null);

        return argument is not null && !argument.Expression.IsKind(SyntaxKind.NullLiteralExpression);
    }

    private static bool IsZero(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax { Token.Value: int value } && value == 0;

    /// <summary>A string literal whose every <c>;</c>-separated URL ends in the port <c>0</c>.</summary>
    private static bool IsRandomPortUrl(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
        && literal.Token.ValueText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(url => Regex.IsMatch(url, @":0/?$"));

    /// <summary>
    /// A temp-folder path is fixed when the whole expression it is part of is made only of string constants plus the temp folder
    /// itself, and has at least one constant part (the bare temp folder is not a fixed file or folder name).
    /// </summary>
    private static bool IsFixedTempPath(InvocationExpressionSyntax tempPath, IReadOnlyDictionary<string, ExpressionSyntax> constants)
    {
        SyntaxNode whole = tempPath;
        while (true)
        {
            var parent = whole.Parent;
            if (parent is ParenthesizedExpressionSyntax || (parent is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AddExpression)))
            {
                whole = parent;
            }
            else if (parent is InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax interpolated })
            {
                whole = interpolated;
            }
            else if (parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                     && Callee(call) is ("Combine" or "Join", { } callReceiver) && LastSegment(callReceiver) == "Path")
            {
                whole = call;
            }
            else
            {
                break;
            }
        }

        return whole != tempPath && IsConstantPath((ExpressionSyntax)whole, constants, new HashSet<string>(StringComparer.Ordinal));
    }

    private static bool IsConstantPath(ExpressionSyntax expression, IReadOnlyDictionary<string, ExpressionSyntax> constants, HashSet<string> seen)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return literal.IsKind(SyntaxKind.StringLiteralExpression);

            case ParenthesizedExpressionSyntax parenthesized:
                return IsConstantPath(parenthesized.Expression, constants, seen);

            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                return IsConstantPath(binary.Left, constants, seen) && IsConstantPath(binary.Right, constants, seen);

            case InterpolatedStringExpressionSyntax interpolated:
                return interpolated.Contents.OfType<InterpolationSyntax>()
                    .All(i => i.FormatClause is null && IsConstantPath(i.Expression, constants, seen));

            case IdentifierNameSyntax identifier:
                var key = identifier.Identifier.ValueText;
                return constants.TryGetValue(key, out var initializer) && seen.Add(key) && IsConstantPath(initializer, constants, seen);

            case InvocationExpressionSyntax invocation:
                var (name, receiver) = Callee(invocation);
                if (name == "GetTempPath" && LastSegment(receiver) == "Path")
                {
                    return true;
                }

                return name is "Combine" or "Join" && LastSegment(receiver) == "Path"
                       && invocation.ArgumentList.Arguments.All(a => IsConstantPath(a.Expression, constants, seen));

            default:
                return false;
        }
    }

    /// <summary>
    /// Names of <c>const</c> locals/fields and <c>static readonly</c> fields with an initialiser, so a fixed name held in one still
    /// counts as a constant. Keyed by simple name (the scan does not resolve scopes; two members with one name keep the last).
    /// </summary>
    private static IReadOnlyDictionary<string, ExpressionSyntax> ConstantStrings(SyntaxNode root)
    {
        var map = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);

        foreach (var declaration in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (declaration.Initializer?.Value is null)
            {
                continue;
            }

            var modifiers = declaration.Parent?.Parent switch
            {
                FieldDeclarationSyntax field => field.Modifiers,
                LocalDeclarationStatementSyntax local => local.Modifiers,
                _ => default,
            };
            var isConst = modifiers.Any(SyntaxKind.ConstKeyword)
                          || (modifiers.Any(SyntaxKind.StaticKeyword) && modifiers.Any(SyntaxKind.ReadOnlyKeyword));
            if (isConst)
            {
                map[declaration.Identifier.ValueText] = declaration.Initializer.Value;
            }
        }

        return map;
    }

    private static int RandomPortSites(SyntaxTree tree) =>
        tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Count(invocation =>
        {
            var (name, _) = Callee(invocation);
            var args = invocation.ArgumentList.Arguments;
            return (name == "UseUrls" && args.Count > 0 && args.All(a => IsRandomPortUrl(a.Expression)))
                   || (name == "Listen" && args.Count >= 2 && args[0].Expression.ToString().Contains("IPAddress", StringComparison.Ordinal)
                       && IsZero(args[1].Expression));
        });

    private static string Compact(SyntaxNode node)
    {
        var text = Regex.Replace(node.ToString(), @"\s+", " ").Trim();
        return text.Length <= 140 ? text : text[..137] + "...";
    }
}
