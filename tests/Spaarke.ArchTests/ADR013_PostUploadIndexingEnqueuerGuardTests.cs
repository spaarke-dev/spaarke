using System.Reflection;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ADR-013 path C (spaarkeai-word-add-in-r1 task 154, owner decision; uac-r2 condition 4): CRUD code takes the AI indexing seam
/// only through <c>Services/Ai/PublicContracts</c> (<see cref="IRelocatedFileIndexing"/>), never <see cref="IPostUploadIndexingEnqueuer"/>.
/// </summary>
/// <remarks>
/// <para><b>What counts.</b> A type outside <c>Services.Ai.*</c> and <c>Infrastructure.DI.*</c> (the AI domain and the composition
/// root: the sanctioned zones) that DEPENDS on the enqueuer: a constructor or method parameter (an endpoint handler's too), a
/// field, a property, a return type, or in its IL a <c>GetRequiredService&lt;IPostUploadIndexingEnqueuer&gt;()</c> (any generic
/// method argument), a <c>typeof</c> or a cast of it. This is wider than "constructor parameter" on purpose: a scope-resolved
/// enqueuer is the same dependency by another door. Compiler-generated nested types (closures, state machines) count towards
/// their outermost type. <b>Limit:</b> a type chosen at run time (reflection by name) is beyond a static scan.</para>
/// <para><b>Ratchet.</b> <see cref="Baseline"/> lists the types that depended on the enqueuer before this guard, each with a reason.
/// A NEW dependency fails; a baseline entry that no longer depends on it fails as STALE (remove it: the list only shrinks).
/// <c>EmailDocumentFilingMirror</c> is not in it: task 154 moved it onto the facade.</para>
/// <para><b>Controls.</b> Must-fire: a type that takes the enqueuer by constructor, by a static method parameter, and through a
/// scope's <c>GetRequiredService</c>. Must-not-fire: a type that takes the facade, and the facade's own implementation in
/// <c>Services.Ai</c> (which does take the enqueuer, in the sanctioned zone).</para>
/// </remarks>
public class ADR013_PostUploadIndexingEnqueuerGuardTests
{
    private static readonly string[] SanctionedPrefixes =
    {
        "Sprk.Bff.Api.Services.Ai.",
        "Sprk.Bff.Api.Infrastructure.DI.",
    };

    /// <summary>
    /// The types that depended on <see cref="IPostUploadIndexingEnqueuer"/> outside the sanctioned zones when this guard was added
    /// (found by this guard's own scan on master plus task 154's branch), with why each still does. Work this list DOWN: move each
    /// onto a PublicContracts facade method, then delete its line. Do not add to it; a new dependency is a failure to fix.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Baseline = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Api.Ai.AnalysisEndpoints"] =
            "AI API surface (Api/Ai): its post-analysis re-index takes the enqueuer as a handler parameter; move it into an AI facade method.",
        ["Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints"] =
            "External SPA upload endpoints enqueue the app-only index job for the BFF-written file as handler parameters; needs a facade method.",
        ["Sprk.Bff.Api.Services.Communication.CommunicationEnrichmentService"] =
            "Enrichment indexes a communication's documents through a per-operation scope (GetRequiredService), the Phase 1 enqueue pattern; needs a facade method.",
        ["Sprk.Bff.Api.Services.Communication.IncomingCommunicationProcessor"] =
            "Inbound email-to-document indexing, resolved from a per-operation scope (GetRequiredService); needs a facade method.",
        ["Sprk.Bff.Api.Services.Compose.ComposeService"] =
            "Compose save re-indexes the saved version (constructor-injected enqueuer, VersionDiscriminator per save); needs a facade method.",
        ["Sprk.Bff.Api.Services.Intake.IntakeRequestSubmitService"] =
            "Console intake (merged from master with FR-14 after this guard was written): passes the enqueuer, constructor-injected, to the shared document-create helper for the chat upload it turns into a request; needs a facade method.",
        ["Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker"] =
            "Office add-in finalize indexes the MI-written file, resolved from a per-operation scope (GetRequiredService); needs a facade method.",
    };

    private static Type EnqueuerType => typeof(IPostUploadIndexingEnqueuer);

    private static bool IsSanctioned(Type outermost) =>
        SanctionedPrefixes.Any(prefix => (outermost.FullName ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal));

    private static bool IsEnqueuer(Type? type)
    {
        if (type is null)
        {
            return false;
        }

        while (type.HasElementType)
        {
            type = type.GetElementType()!;
        }

        return type == EnqueuerType || (type.IsGenericType && type.GetGenericArguments().Any(IsEnqueuer));
    }

    private static bool Takes(MethodBase method) =>
        method.GetParameters().Any(p => IsEnqueuer(p.ParameterType)) || (method is MethodInfo m && IsEnqueuer(m.ReturnType));

    /// <summary>The outermost types among <paramref name="types"/> that depend on the enqueuer (see the class remarks), sanctioned zones excluded.</summary>
    internal static List<string> Dependents(IEnumerable<Type> types, bool includeSanctioned = false)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var outermost = types.Select(IlCallScan.Outermost).Distinct().Where(t => includeSanctioned || !IsSanctioned(t)).ToList();

        foreach (var outer in outermost)
        {
            var family = IlCallScan.WithNested(outer).ToList();
            var byShape = family.Any(t =>
                t.GetConstructors(all).Any(Takes)
                || t.GetMethods(all).Any(Takes)
                || t.GetFields(all).Any(f => IsEnqueuer(f.FieldType))
                || t.GetProperties(all).Any(p => IsEnqueuer(p.PropertyType)));
            var byIl = !byShape && (
                IlCallScan.MethodReferences(family).Any(r => r.Target is MethodInfo { IsGenericMethod: true } generic
                    && generic.GetGenericArguments().Any(IsEnqueuer))
                || IlCallScan.TypeReferences(family).Any(r => IsEnqueuer(r.Target)));
            if (byShape || byIl)
            {
                found.Add(outer.FullName!);
            }
        }

        return found.ToList();
    }

    [Fact(DisplayName = "ADR-013 path C: CRUD code outside Services.Ai takes the indexing facade, never IPostUploadIndexingEnqueuer (ratchet)")]
    public void NoNewCrudCodeDependsOnThePostUploadIndexingEnqueuer()
    {
        var assembly = typeof(Program).Assembly;
        var dependents = Dependents(assembly.GetTypes());

        var added = dependents.Where(name => !Baseline.ContainsKey(name)).ToList();
        var stale = Baseline.Keys.Where(name => !dependents.Contains(name)).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(
            added.Count == 0,
            "ADR-013 path C violation: CRUD code must reach AI indexing through Services/Ai/PublicContracts "
            + "(IRelocatedFileIndexing.RefreshRefiledDocumentIndexAsync / ReindexRelocatedFileAsync, or a new facade method), "
            + $"not IPostUploadIndexingEnqueuer. New dependents: [{string.Join(", ", added)}]");
        Assert.True(
            stale.Count == 0,
            "ADR-013 path C ratchet: these baseline entries no longer depend on IPostUploadIndexingEnqueuer; delete their lines "
            + $"from Baseline: [{string.Join(", ", stale)}]");
    }

    [Fact(DisplayName = "ADR-013 path C: the email-document filing mirror (task 154) is not in the baseline and takes the facade")]
    public void TheEmailDocumentFilingMirror_TakesTheFacade_AndIsNotBaselined()
    {
        const string mirror = "Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror";
        var type = typeof(Program).Assembly.GetType(mirror, throwOnError: true)!;

        Assert.DoesNotContain(mirror, Baseline.Keys);
        Assert.Empty(Dependents(new[] { type }));
        Assert.Contains(
            type.GetConstructors().Single().GetParameters(),
            p => p.ParameterType == typeof(IRelocatedFileIndexing));
    }

    [Fact(DisplayName = "ADR-013 path C: every baseline entry names a real type with a reason")]
    public void EveryBaselineEntry_IsARealType_WithAReason()
    {
        var assembly = typeof(Program).Assembly;
        foreach (var (name, reason) in Baseline)
        {
            Assert.True(assembly.GetType(name) is not null, $"Baseline entry {name} is not a type of Sprk.Bff.Api; delete it.");
            Assert.False(string.IsNullOrWhiteSpace(reason), $"Baseline entry {name} has no reason.");
            Assert.False(IsSanctionedName(name), $"Baseline entry {name} is in a sanctioned zone; it needs no entry.");
        }
    }

    private static bool IsSanctionedName(string name) => SanctionedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    // ── Controls (the seeded types are below the class) ──────────────────────────────────────────────────────

    [Theory(DisplayName = "ADR-013 path C must-fire: a type that takes the enqueuer is reported (constructor, endpoint parameter, scope resolution)")]
    [InlineData(typeof(TakesItByConstructor))]
    [InlineData(typeof(TakesItAsAnEndpointParameter))]
    [InlineData(typeof(ResolvesItFromAScope))]
    [InlineData(typeof(ResolvesItGenerically))]
    public void TheScan_FiresOnATypeThatTakesTheEnqueuer(Type seeded)
    {
        Assert.Equal(new[] { seeded.FullName! }, Dependents(new[] { seeded }, includeSanctioned: true));
    }

    [Fact(DisplayName = "ADR-013 path C must-not-fire: a type that takes the facade is not reported")]
    public void TheScan_DoesNotFireOnATypeThatTakesTheFacade()
    {
        Assert.Empty(Dependents(new[] { typeof(TakesTheFacade) }, includeSanctioned: true));
    }

    [Fact(DisplayName = "ADR-013 path C must-not-fire: the facade's own implementation is in the sanctioned zone")]
    public void TheFacadeImplementation_TakesTheEnqueuer_AndIsSanctioned()
    {
        // It does depend on the enqueuer (it is the one place CRUD's indexing reaches it) ...
        Assert.Contains(typeof(RelocatedFileIndexing).FullName!, Dependents(new[] { typeof(RelocatedFileIndexing) }, includeSanctioned: true));
        // ... and the guard, run as it runs on the assembly, does not report it.
        Assert.DoesNotContain(typeof(RelocatedFileIndexing).FullName!, Dependents(typeof(Program).Assembly.GetTypes()));
    }
}

// Seeded controls: top-level types (so each is its own outermost type), never registered or called.
internal sealed class TakesItByConstructor
{
    public TakesItByConstructor(IPostUploadIndexingEnqueuer enqueuer) => _ = enqueuer;
}

internal sealed class TakesItAsAnEndpointParameter
{
    public static Task<int> Handle(string id, IPostUploadIndexingEnqueuer enqueuer) => Task.FromResult(id.Length + enqueuer.GetHashCode());
}

internal sealed class ResolvesItFromAScope
{
    public object Resolve(IServiceProvider scope) => scope.GetService(typeof(IPostUploadIndexingEnqueuer))!;
}

internal sealed class ResolvesItGenerically
{
    public object Resolve(IServiceProvider scope) =>
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IPostUploadIndexingEnqueuer>(scope);
}

internal sealed class TakesTheFacade
{
    public TakesTheFacade(IRelocatedFileIndexing indexing) => _ = indexing;
}
