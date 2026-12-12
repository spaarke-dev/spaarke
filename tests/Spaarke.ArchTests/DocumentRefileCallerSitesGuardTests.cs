using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Documents;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 159, uac-r2 access review of #3708 (K3): no server code builds a
/// <see cref="DocumentRefileCaller"/> of the kinds <see cref="DocumentRefileCaller.None"/> or
/// <see cref="DocumentRefileCaller.ForImpersonatedUser"/> unless its file is registered in <see cref="RegisteredCallers"/>.
/// One caller is registered: task 154's email-document filing mirror (<c>None</c>).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> These two kinds re-file a document with no HTTP caller, so the core cannot check everything for them:</para>
/// <list type="bullet">
/// <item>it cannot tell that the reader handed to <c>None</c> is the app-only one;</item>
/// <item>a cleared lookup is not checked for any kind (only F3 applies, when the move leaves a secure record).</item>
/// </list>
/// <para>uac-r2 made K1 binding on task 154: for <c>None</c>, refuse any changed column that is not a document column
/// mapped to the communication's regarding fields, and refuse clearing <c>sprk_parentdocument</c> for <c>None</c> and
/// <c>ForImpersonatedUser</c>. Tasks 154 and 156 must therefore register each caller here, with its reason, in the PR that
/// adds it, where the reviewer checks those conditions. A caller added without registering fails this guard.</para>
/// <para><b>What counts.</b></para>
/// <list type="bullet">
/// <item>Source (<c>src/server/**</c>, comments stripped): every <c>DocumentRefileCaller.None</c> and
/// <c>DocumentRefileCaller.ForImpersonatedUser</c>, called or used as a method group, and any <c>using static</c> of
/// <c>DocumentRefileCaller</c>, which would let a bare <c>None(</c> through.</item>
/// <item>Compiled (<see cref="IlCallScan"/>): every type in the BFF assembly whose IL references either method (a call, or an
/// <c>ldftn</c> of a method group), whatever the receiver expression. <see cref="DocumentRefileCaller"/> itself is not
/// counted.</item>
/// </list>
/// <para>A registered entry with no remaining caller is reported STALE (the ratchet).</para>
/// <para><b>Limit.</b> A method chosen at run time (reflection) is beyond both scans.</para>
/// <para><b>Controls.</b></para>
/// <list type="bullet">
/// <item>Must-fire: seeded source and seeded compiled types for each factory, as a call and as a method group, plus the
/// <c>using static</c> form.</item>
/// <item>Must-not-fire: <c>ForRequest</c>, <c>DocumentRefileCallerKind.None</c>, a comment, and a registered caller.</item>
/// <item>STALE: a registered entry with no caller fires.</item>
/// </list>
/// </remarks>
public class DocumentRefileCallerSitesGuardTests
{
    private static readonly string[] GuardedFactories = [nameof(DocumentRefileCaller.None), nameof(DocumentRefileCaller.ForImpersonatedUser)];

    /// <summary>One registered caller: its file (repo-relative, <c>/</c> separators), the factory it uses, and why it may.</summary>
    private sealed record RegisteredCaller(string File, string Factory, string Reason);

    /// <summary>
    /// Code allowed to build a <see cref="DocumentRefileCaller"/> with no HTTP caller. Task 154 (the email filing mirror,
    /// <c>None</c>) is registered; task 156 (the delegated document re-file, <c>ForImpersonatedUser</c>) adds its entry in the
    /// PR that adds the caller, citing uac-r2's K1 conditions.
    /// </summary>
    private static readonly IReadOnlyList<RegisteredCaller> RegisteredCallers =
    [
        new(
            "src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentFilingMirror.cs",
            nameof(DocumentRefileCaller.None),
            "Task 154 email filing mirror: K1 refuses unmapped columns and parent-document clears; a direct column only for the "
            + "communication's stored governing record (option A, EmailDocumentFilingMap.GoverningOf); stored filing only; "
            + "app-only reader."),
    ];

    private static readonly Regex GuardedReference =
        new(@"\bDocumentRefileCaller\s*\.\s*(?<factory>None|ForImpersonatedUser)\b", RegexOptions.Compiled);

    private static readonly Regex UsingStatic =
        new(@"\busing\s+static\s+(?:global::)?[\w.]*\bDocumentRefileCaller\s*;", RegexOptions.Compiled);

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    private sealed record Site(string File, int Line, string Factory);

    /// <summary>The code with <c>//</c> and <c>/* */</c> comments blanked, line structure kept.</summary>
    private static string Code(IReadOnlyList<string> lines) =>
        BlockComment.Replace(SourceScan.CodeText(lines), m => new string(m.Value.Where(c => c == '\n').ToArray()));

    private static IReadOnlyList<Site> SitesIn(IEnumerable<(string File, IReadOnlyList<string> Lines)> files)
    {
        var sites = new List<Site>();
        foreach (var (file, lines) in files)
        {
            var code = Code(lines);
            sites.AddRange(GuardedReference.Matches(code)
                .Select(m => new Site(file, SourceScan.LineOf(code, m.Index), m.Groups["factory"].Value)));
            sites.AddRange(UsingStatic.Matches(code)
                .Select(m => new Site(file, SourceScan.LineOf(code, m.Index), "using static")));
        }

        return sites;
    }

    private static List<string> Problems(IReadOnlyList<Site> sites, IReadOnlyList<RegisteredCaller> registered)
    {
        var problems = sites
            .Where(s => !registered.Any(r => r.File == s.File && r.Factory == s.Factory))
            .Select(s => s.Factory == "using static"
                ? $"UNREGISTERED: {s.File}:{s.Line} imports DocumentRefileCaller with using static, which hides a None( or " +
                  "ForImpersonatedUser( call from this guard. Call the factory by its class name."
                : $"UNREGISTERED caller: {s.File}:{s.Line} builds DocumentRefileCaller.{s.Factory}. Register it in " +
                  "DocumentRefileCallerSitesGuardTests.RegisteredCallers with its task and reason; the review checks uac-r2's " +
                  "K1 conditions for it.")
            .ToList();

        problems.AddRange(registered
            .Where(r => !sites.Any(s => s.File == r.File && s.Factory == r.Factory))
            .Select(r => $"STALE registered caller {r.File} ({r.Factory}): it no longer builds that caller; remove the entry (the ratchet)."));

        return problems;
    }

    private static IReadOnlyList<(string File, IReadOnlyList<string> Lines)> ServerFiles() =>
        SourceScan.ServerSourceFiles()
            .Select(f => (SourceScan.Relative(f).Replace('\\', '/'), (IReadOnlyList<string>)SourceScan.ReadLines(f)))
            .ToList();

    [Fact]
    public void NoServerCode_BuildsADocumentRefileCallerWithNoHttpCaller_UnlessRegistered()
    {
        var files = ServerFiles();

        // Non-vacuity: the guarded factories exist under these names, and the scan reads the file that builds the request
        // caller (a rename or a lost file set fails here instead of passing with nothing to see).
        foreach (var factory in GuardedFactories)
        {
            Assert.NotNull(typeof(DocumentRefileCaller).GetMethod(factory, BindingFlags.Public | BindingFlags.Static));
        }

        Assert.True(files.Any(f => Regex.IsMatch(Code(f.Lines), @"\bDocumentRefileCaller\s*\.\s*ForRequest\s*\(")),
            "the scan did not see DocumentRefileCaller.ForRequest( in any server file; it lost its signal.");

        var problems = Problems(SitesIn(files), RegisteredCallers);

        Assert.True(problems.Count == 0,
            "DocumentRefileCaller.None and .ForImpersonatedUser have no HTTP caller, so each caller is registered and reviewed " +
            "against uac-r2's K1 conditions (task 159 review of #3708):\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Guard_MustFire_EachUnregisteredFormInSeededSource()
    {
        const string seedFile = "src/server/api/Sprk.Bff.Api/Services/Seeded/Mirror.cs";
        var problems = Problems(SitesIn([(seedFile, SeededUnregistered)]), []);

        Assert.True(problems.Count == 5 && problems.All(p => p.StartsWith("UNREGISTERED", StringComparison.Ordinal)),
            "must fire: None( and ForImpersonatedUser( calls (qualified and fully qualified), a None method group, and a using " +
            "static of DocumentRefileCaller. Got: " + string.Join(" | ", problems));
    }

    [Fact]
    public void Guard_MustNotFire_ForRequest_TheKindEnum_AComment_OrARegisteredCaller()
    {
        const string seedFile = "src/server/api/Sprk.Bff.Api/Services/Seeded/Route.cs";
        Assert.Empty(Problems(SitesIn([(seedFile, SeededQuiet)]), []));

        const string registeredFile = "src/server/api/Sprk.Bff.Api/Services/Seeded/Registered.cs";
        Assert.Empty(Problems(
            SitesIn([(registeredFile, ["var caller = DocumentRefileCaller.None(communicationId, appOnly);"])]),
            [new RegisteredCaller(registeredFile, "None", "seeded")]));
    }

    [Fact]
    public void Guard_MustFire_AStaleRegisteredCaller()
    {
        var problems = Problems([], [new RegisteredCaller("src/server/api/Sprk.Bff.Api/Services/Seeded/Gone.cs", "None", "seeded")]);

        Assert.True(problems.Count == 1 && problems[0].StartsWith("STALE", StringComparison.Ordinal),
            "must fire: a registered entry whose file no longer builds the caller. Got: " + string.Join(" | ", problems));
    }

    // ── the compiled companion ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The outermost types (other than <see cref="DocumentRefileCaller"/>) whose IL references a guarded factory.</summary>
    private static IReadOnlyList<Type> CompiledCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(DocumentRefileCaller) && GuardedFactories.Contains(r.Target.Name))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(DocumentRefileCaller))
            .Distinct()
            .ToList();

    /// <summary>Compiled callers whose file (named after the type) has no registered entry.</summary>
    private static List<string> UnregisteredCompiledCallers(IReadOnlyList<Type> compiled, IReadOnlyList<RegisteredCaller> registered)
    {
        var files = registered.Select(r => Path.GetFileNameWithoutExtension(r.File).Split('.')[0]).ToHashSet(StringComparer.Ordinal);
        return compiled
            .Where(t => !files.Contains(t.Name))
            .Select(t => $"UNREGISTERED compiled caller: {t.FullName} references DocumentRefileCaller.None or " +
                         ".ForImpersonatedUser (a call or a method group). Register its file in RegisteredCallers.")
            .ToList();
    }

    [Fact]
    public void NoCompiledBffType_ReferencesAGuardedFactory_UnlessRegistered()
    {
        var types = typeof(DocumentRefileCore).Assembly.GetTypes();

        // Non-vacuity: the IL scan sees the PUT route build the request caller.
        var requestCallers = IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(DocumentRefileCaller) && r.Target.Name == nameof(DocumentRefileCaller.ForRequest))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .ToList();
        Assert.True(requestCallers.Count > 0, "the IL scan saw no reference to DocumentRefileCaller.ForRequest; it lost its signal.");

        var problems = UnregisteredCompiledCallers(CompiledCallers(types), RegisteredCallers);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void CompiledGuard_MustFire_ACallAndAMethodGroup_AndNotForRequest()
    {
        var firing = CompiledCallers([typeof(DocumentRefileCallerCallSeed), typeof(DocumentRefileCallerMethodGroupSeed)]);
        Assert.Equal(new[] { typeof(DocumentRefileCallerCallSeed), typeof(DocumentRefileCallerMethodGroupSeed) }, firing.OrderBy(t => t.Name).ToArray());
        Assert.Equal(2, UnregisteredCompiledCallers(firing, []).Count);

        Assert.Empty(CompiledCallers([typeof(DocumentRefileCallerQuietSeed)]));

        // Must not fire: a registered file.
        Assert.Empty(UnregisteredCompiledCallers(
            [typeof(DocumentRefileCallerCallSeed)],
            [new RegisteredCaller("src/server/api/Sprk.Bff.Api/Services/Seeded/DocumentRefileCallerCallSeed.cs", "ForImpersonatedUser", "seeded")]));
    }

    // ── seeded source ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<string> SeededUnregistered =
    [
        "using static Sprk.Bff.Api.Services.Documents.DocumentRefileCaller;",
        "var mirror = DocumentRefileCaller.None(communicationId, appOnlyDataverse);",
        "var delegated = Sprk.Bff.Api.Services.Documents.DocumentRefileCaller.ForImpersonatedUser(person, shares);",
        "Func<Guid, IGenericEntityService, DocumentRefileCaller> make = DocumentRefileCaller.None;",
        "var other = DocumentRefileCaller",
        "    .ForImpersonatedUser(person, shares);",
    ];

    private static readonly IReadOnlyList<string> SeededQuiet =
    [
        "var caller = DocumentRefileCaller.ForRequest(httpContext, authorization, probe);",
        "if (caller.Kind == DocumentRefileCallerKind.None) return;",
        "// DocumentRefileCaller.None(communicationId, reader) is task 154's.",
        "/* DocumentRefileCaller.ForImpersonatedUser(person, shares) */",
    ];
}

/// <summary>Seeded compiled caller: a direct call to a guarded factory. Never run.</summary>
internal static class DocumentRefileCallerCallSeed
{
    internal static DocumentRefileCaller Seed(Guid person, IDataverseRecordShareService shares) =>
        DocumentRefileCaller.ForImpersonatedUser(person, shares);
}

/// <summary>Seeded compiled caller: a guarded factory as a method group. Never run.</summary>
internal static class DocumentRefileCallerMethodGroupSeed
{
    internal static Func<Guid, IGenericEntityService, Microsoft.Xrm.Sdk.EntityReference?, DocumentRefileCaller> Seed() =>
        DocumentRefileCaller.None;
}

/// <summary>Seeded compiled reference to the request factory only: must not fire. Never run.</summary>
internal static class DocumentRefileCallerQuietSeed
{
    internal static Func<HttpContext, Spaarke.Core.Auth.AuthorizationService, CallerRecordAccessProbe, DocumentRefileCaller> Seed() =>
        DocumentRefileCaller.ForRequest;
}
