using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Seam.Ai.Convergence;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 050 (FR-23, NFR-06, #3664 pair "Search documents"): the parity test that has to pass BEFORE
/// the Assistant's document discovery (<see cref="DocumentSearchHandler"/>, method <c>SearchDiscovery</c>, tool row
/// <c>DOCUMENT-DISCOVERY</c>) is switched from <c>IRagService</c> + <see cref="IRetrievalAccessTrim"/> to the component Copilot's
/// <c>spaarke_search_documents</c> uses, <see cref="SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(HttpContext?, SemanticSearchRequest?, CancellationToken)"/>
/// (CAPABILITY-INDEX row 43).
/// </summary>
/// <remarks>
/// <para><b>What is compared.</b> For every recorded input (caller, host scope, query) both paths run over ONE world: the same index
/// page (chunks for the old path; the same rows one per document, as <c>SemanticSearchService</c> returns them, for the new one), the
/// same caller principal and bearer token, the same Dataverse answers (parent records through the real <see cref="AuthorizationService"/>
/// over <see cref="RecordingAccessDataSource"/>; documents through the REAL <see cref="RetrievalAccessTrim"/> over
/// <see cref="ReadableDocumentsUserClient"/>; the external narrowing through the real app-only narrowing over
/// <see cref="AppOnlyDocumentWorld"/>). Only the index and the Dataverse wire are simulated (ADR-038 module boundaries).</para>
/// <para><b>The rule.</b> The new path returns the same document ids in the same order, or a NARROWER answer whose every difference
/// is named in the recorded case (a document whose parent record the caller cannot read, a document with no parent record, a host the
/// caller cannot read now refused with its reason code). It never returns a document the old path's access decision withholds: every
/// id the new path returns is one the old path returns for the same caller and query when its window reaches that row
/// (<see cref="TheNewPath_NeverReturnsADocumentTheOldAccessDecisionWithholds"/>).</para>
/// <para><b>The switch.</b> The parity facts passed on the code before the switch (commits <c>2e19c72b66</c> and <c>3fe5b48c15</c>, the
/// latter proving <see cref="OldDiscoveryReplicaAsync"/> equal to the old handler). After it, the old path runs through that replica and
/// the switched handler is held to the shared method's recorded answers and to <c>spaarke_search_documents</c>'s hits.</para>
/// <para><b>Recorded inputs.</b> <see cref="Cases"/> holds the inputs and both paths' answers as recorded on 2026-12-11 from the code
/// at <c>origin/master</c> <c>ce25bdb14e</c> (synthetic ids, synthetic text: ADR-015). The live facts below re-run both paths and must
/// reproduce the recording exactly.</para>
/// </remarks>
[Trait("category", "authorization")]
public sealed class DocumentSearchParityTests : TypedToolHandlerTestFixture
{
    // ── The recorded inputs ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One recorded input and both paths' answers. <see cref="Difference"/> names why the new answer differs, or is null.</summary>
    public sealed record ParityCase(
        string Name,
        CallerProfile Caller,
        string? HostType,
        Guid? HostId,
        string Query,
        int TopK,
        Answer Old,
        Answer New,
        Difference Difference,
        string? Why);

    public enum CallerProfile
    {
        /// <summary>Internal systemuser; Read on every parent and every document.</summary>
        InternalAll,

        /// <summary>Internal systemuser; Read on matter A and project C (not matter B); every document except the secure D2.</summary>
        InternalPartial,

        /// <summary>External systemuser; Read on matter A and project C; documents D1, D4 and D6 (D6 is an internal-only email).</summary>
        External,

        /// <summary>Internal systemuser with Read on nothing.</summary>
        NoAccess,

        /// <summary>InternalAll, but the caller's document read fails (Dataverse 500).</summary>
        DocumentCheckFails,
    }

    public enum Difference
    {
        /// <summary>Same ids, same order, same outcome.</summary>
        None,

        /// <summary>The new answer is the old one with rows removed (order kept) or a refusal where the old answered; <see cref="ParityCase.Why"/> says why.</summary>
        Narrower,

        /// <summary>
        /// The new path reads a deeper window of the index (3 × limit documents against the old 2 × topK chunks), so it can return a
        /// document the old path ranked below its window. Every such id is returned by the old path for the same caller once its
        /// window reaches the row (the access decision is never wider); recall, not access.
        /// </summary>
        DeeperWindow,
    }

    public enum Kind
    {
        Rows,
        Denied,
        WithheldCheckFailed,
        WithheldNoVerifiedCaller,
    }

    /// <summary>An answer: rows (document ids in order), a refusal (its reason code) or a withheld page.</summary>
    public sealed record Answer(Kind Kind, IReadOnlyList<Guid> Ids, string? Code = null)
    {
        public override string ToString() => Kind switch
        {
            Kind.Rows => "Rows[" + string.Join(", ", Ids.Select(Label)) + "]",
            Kind.Denied => "Denied(" + Code + ")",
            _ => Kind.ToString(),
        };

        public bool SameAs(Answer other) => Kind == other.Kind && Code == other.Code && Ids.SequenceEqual(other.Ids);
    }

    private static Answer Rows(params Guid[] ids) => new(Kind.Rows, ids);

    private static Answer Denied(string code) => new(Kind.Denied, [], code);

    private static readonly Answer CheckFailed = new(Kind.WithheldCheckFailed, []);

    // Parents.
    internal static readonly Guid MatterA = Guid.Parse("0a050000-0000-4000-8000-0000000000a1");
    internal static readonly Guid MatterB = Guid.Parse("0a050000-0000-4000-8000-0000000000b2");
    internal static readonly Guid ProjectC = Guid.Parse("0a050000-0000-4000-8000-0000000000c3");

    // Documents.
    internal static readonly Guid D1 = Guid.Parse("d0500000-0000-4000-8000-000000000001"); // matter A, readable
    internal static readonly Guid D2 = Guid.Parse("d0500000-0000-4000-8000-000000000002"); // matter A, secure (no Read for partial callers)
    internal static readonly Guid D3 = Guid.Parse("d0500000-0000-4000-8000-000000000003"); // matter B, shared directly with the partial caller
    internal static readonly Guid D4 = Guid.Parse("d0500000-0000-4000-8000-000000000004"); // project C
    internal static readonly Guid D5 = Guid.Parse("d0500000-0000-4000-8000-000000000005"); // no parent record
    internal static readonly Guid D6 = Guid.Parse("d0500000-0000-4000-8000-000000000006"); // matter A, the .eml of an internal-only email

    /// <summary>
    /// Review round 2 (K1): matter A, access permission Restricted. On no recorded page, so every recorded case is unchanged; only
    /// <see cref="AnExternalCaller_NeverGetsARestrictedDocument"/> asks for it.
    /// </summary>
    internal static readonly Guid D7 = Guid.Parse("d0500000-0000-4000-8000-000000000007");

    /// <summary><c>sprk_accesspermission</c> Restricted.</summary>
    internal const int RestrictedPermission = 100000002;

    private static string Label(Guid id) =>
        id == D1 ? "D1" : id == D2 ? "D2" : id == D3 ? "D3" : id == D4 ? "D4" : id == D5 ? "D5" : id == D6 ? "D6" : id == D7 ? "D7" : id.ToString();

    /// <summary>Query text → the ranked index page both paths read (chunk id, document). "filed": every document has a parent.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Chunk, Guid Document)>> IndexPages =
        new Dictionary<string, IReadOnlyList<(string, Guid)>>(StringComparer.Ordinal)
        {
            ["indemnity cap"] = [("c1a", D1), ("c3", D3), ("c2", D2), ("c4", D4), ("c1b", D1), ("c6", D6)],
            ["engagement letter"] = [("c1a", D1), ("c3", D3), ("c2", D2), ("c4", D4), ("c5", D5), ("c6", D6)],
            ["window"] = [("c3", D3), ("c3b", D3), ("c4", D4)],
        };

    internal static (string? Type, Guid? Id) ParentOf(Guid document) =>
        document == D1 || document == D2 || document == D6 || document == D7 ? ("matter", MatterA)
        : document == D3 ? ("matter", MatterB)
        : document == D4 ? ("project", ProjectC)
        : (null, null);

    private const string Filed = "indemnity cap";
    private const string Unfiled = "engagement letter";

    /// <summary>The recorded inputs and answers (2026-12-11, <c>ce25bdb14e</c>).</summary>
    public static readonly ParityCase[] Cases =
    [
        new("internal-all / tenant-wide", CallerProfile.InternalAll, null, null, Filed, 10,
            Old: Rows(D1, D3, D2, D4, D6), New: Rows(D1, D3, D2, D4, D6), Difference.None, null),
        new("internal-all / tenant-wide / an unfiled document", CallerProfile.InternalAll, null, null, Unfiled, 10,
            Old: Rows(D1, D3, D2, D4, D5, D6), New: Rows(D1, D3, D2, D4, D6), Difference.Narrower,
            "D5 has no parent record: scope=all authorizes each row against its parent and drops a row with none (fail closed)"),
        new("internal-all / matter A host", CallerProfile.InternalAll, "sprk_matter", MatterA, Filed, 10,
            Old: Rows(D1, D2, D6), New: Rows(D1, D2, D6), Difference.None, null),
        new("internal-partial / tenant-wide", CallerProfile.InternalPartial, null, null, Filed, 10,
            Old: Rows(D1, D3, D4, D6), New: Rows(D1, D4, D6), Difference.Narrower,
            "D3 is shared with the caller directly, but its parent matter B is not readable: scope=all drops rows whose parent the caller cannot read"),
        new("internal-partial / matter A host", CallerProfile.InternalPartial, "sprk_matter", MatterA, Filed, 10,
            Old: Rows(D1, D6), New: Rows(D1, D6), Difference.None, null),
        new("internal-partial / matter B host (parent not readable)", CallerProfile.InternalPartial, "sprk_matter", MatterB, Filed, 10,
            Old: Rows(D3), New: Denied(SearchErrorCodes.EntityAccessDenied), Difference.Narrower,
            "scope=entity checks Read on the host record first: a caller without it gets the refusal, not the documents shared with them under it"),
        new("external / tenant-wide", CallerProfile.External, null, null, Filed, 10,
            Old: Rows(D1, D4), New: Rows(D1, D4), Difference.None, null),
        new("external / matter A host", CallerProfile.External, "sprk_matter", MatterA, Filed, 10,
            Old: Rows(D1), New: Rows(D1), Difference.None, null),
        new("no access / tenant-wide", CallerProfile.NoAccess, null, null, Filed, 10,
            Old: Rows(), New: Rows(), Difference.None, null),
        new("no access / matter A host", CallerProfile.NoAccess, "sprk_matter", MatterA, Filed, 10,
            Old: Rows(), New: Denied(SearchErrorCodes.EntityAccessDenied), Difference.Narrower,
            "no Read on the host record: refused with its reason code instead of an empty page"),
        new("document check fails / tenant-wide", CallerProfile.DocumentCheckFails, null, null, Filed, 10,
            Old: CheckFailed, New: CheckFailed, Difference.None, null),
        new("internal-partial / tenant-wide / a window of one", CallerProfile.InternalPartial, null, null, "window", 1,
            Old: Rows(D3), New: Rows(D4), Difference.DeeperWindow,
            "old: 2 chunks (both D3; readable directly, parent not). New: 3 documents; D3 dropped for its parent, D4 is the first permitted row. "
            + "D4 is in the old answer once the old window reaches it"),
    ];

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Cases)
        {
            data.Add(c.Name);
        }

        return data;
    }

    private static ParityCase CaseNamed(string name) => Cases.Single(c => c.Name == name);

    // ── The facts ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Parity: both paths reproduce the recorded answers for each recorded caller and query")]
    [MemberData(nameof(CaseNames))]
    public async Task BothPaths_ReproduceTheRecording(string name)
    {
        var c = CaseNamed(name);

        var old = await OldPathAsync(c);
        var @new = await NewPathAsync(c);

        old.SameAs(c.Old).Should().BeTrue($"the old path's recorded answer for '{c.Name}' is {c.Old}, live {old}");
        @new.SameAs(c.New).Should().BeTrue($"the new path's recorded answer for '{c.Name}' is {c.New}, live {@new}");
    }

    [Theory(DisplayName = "Parity: the new answer is the same as the old, or narrower for a named reason, or a deeper window of the same decision")]
    [MemberData(nameof(CaseNames))]
    public void TheRecording_IsSameOrSafelyNarrower(string name)
    {
        var c = CaseNamed(name);

        switch (c.Difference)
        {
            case Difference.None:
                c.New.SameAs(c.Old).Should().BeTrue($"'{c.Name}' is recorded as the same answer");
                c.Why.Should().BeNull();
                break;

            case Difference.Narrower:
                c.Why.Should().NotBeNullOrWhiteSpace("a narrower answer names its reason");
                c.New.SameAs(c.Old).Should().BeFalse();
                if (c.New.Kind == Kind.Rows)
                {
                    c.Old.Kind.Should().Be(Kind.Rows);
                    IsOrderedSubsequence(c.New.Ids, c.Old.Ids).Should().BeTrue(
                        $"'{c.Name}': the new rows are the old rows with some removed, order kept (old {c.Old}, new {c.New})");
                }
                else
                {
                    c.New.Kind.Should().Be(Kind.Denied, "a narrower non-row answer is a refusal with its reason code");
                    c.New.Code.Should().NotBeNullOrWhiteSpace();
                }

                break;

            case Difference.DeeperWindow:
                c.Why.Should().NotBeNullOrWhiteSpace();
                c.New.Kind.Should().Be(Kind.Rows);
                break;
        }
    }

    [Theory(DisplayName = "Never wider: every document the new path returns is returned by the old path for the same caller and query once its window covers the page")]
    [MemberData(nameof(CaseNames))]
    public async Task TheNewPath_NeverReturnsADocumentTheOldAccessDecisionWithholds(string name)
    {
        var c = CaseNamed(name);
        var widest = c with { TopK = 20 }; // the old path's largest window (MaxTopK); every recorded page fits inside it

        var oldWidest = await OldPathAsync(widest);
        var @new = await NewPathAsync(c);

        if (@new.Kind != Kind.Rows)
        {
            return; // a refusal or a withheld page returns nothing
        }

        oldWidest.Kind.Should().Be(Kind.Rows);
        @new.Ids.Except(oldWidest.Ids).Should().BeEmpty(
            $"'{c.Name}': the new path returned {@new}, the old path's widest window {oldWidest}; a document outside it would be an access widening");
    }

    [Fact(DisplayName = "Parity: both paths search the same tenant, and the new path searches the host scope the old path bound (matter/project/invoice) as scope=entity")]
    public async Task BothPaths_SearchTheSameScope()
    {
        var c = CaseNamed("internal-all / matter A host");
        await using var world = DocumentSearchWorld.For(c.Caller);

        await OldDiscoveryReplicaAsync(world, c);
        await world.RunNewAsync(c);

        world.OldRequests.Should().ContainSingle();
        world.OldRequests[0].TenantId.Should().Be(DocumentSearchWorld.TenantId);
        world.OldRequests[0].ParentEntityType.Should().Be("matter");
        world.OldRequests[0].ParentEntityId.Should().Be(MatterA.ToString("D"));

        world.NewRequests.Should().ContainSingle();
        world.NewTenants.Should().Equal(DocumentSearchWorld.TenantId);
        world.NewRequests[0].Scope.Should().Be(SearchScope.Entity);
        world.NewRequests[0].EntityType.Should().Be("matter");
        world.NewRequests[0].EntityId.Should().Be(MatterA.ToString("D"));
    }

    [Fact(DisplayName = "Parity: with no signed-in principal the new path is refused before any search (fail closed, as the old path withholds)")]
    public async Task NoPrincipal_NewPathIsRefused_BeforeAnySearch()
    {
        await using var world = DocumentSearchWorld.For(CallerProfile.InternalAll);
        var anonymous = new DefaultHttpContext { RequestServices = world.Services };

        var access = await SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(
            anonymous, new SemanticSearchRequest { Query = Filed, Scope = SearchScope.All }, CancellationToken.None);

        access.Outcome.Should().Be(SemanticSearchAccessOutcome.UserContextRequired);
        world.NewRequests.Should().BeEmpty();
    }

    // ── After the switch: the Assistant answers through the shared method ────────────────────────────────────────────

    [Theory(DisplayName = "Switched: the Assistant's discovery gives the shared method's recorded answer, without touching IRagService")]
    [MemberData(nameof(CaseNames))]
    public async Task TheSwitchedHandler_GivesTheNewPathsAnswer(string name)
    {
        var c = CaseNamed(name);
        await using var world = DocumentSearchWorld.For(c.Caller);

        var answer = AnswerOf(await world.Handler(CreateLogger<DocumentSearchHandler>())
            .ExecuteChatAsync(world.Chat(c), DiscoveryTool(), CancellationToken.None));

        answer.SameAs(c.New).Should().BeTrue($"'{c.Name}': recorded {c.New}, the switched handler {answer}");
        world.OldRequests.Should().BeEmpty("discovery no longer reads the index through IRagService");
    }

    [Theory(DisplayName = "Switched: the Assistant's discovery returns spaarke_search_documents' hit ids in its order, and its refusal code, for the same caller and input")]
    [MemberData(nameof(CaseNames))]
    public async Task TheSwitchedHandler_MatchesSpaarkeSearchDocuments(string name)
    {
        var c = CaseNamed(name);
        await using var world = DocumentSearchWorld.For(c.Caller);

        var assistant = AnswerOf(await world.Handler()
            .ExecuteChatAsync(world.Chat(c), DiscoveryTool(), CancellationToken.None));

        var (type, id) = DocumentSearchHandler.CanonicalParentScope(c.HostType, c.HostId?.ToString("D"));
        var arguments = new Dictionary<string, JsonElement>
        {
            ["query"] = JsonSerializer.SerializeToElement(c.Query),
            ["limit"] = JsonSerializer.SerializeToElement(c.TopK),
        };
        if (type is not null)
        {
            arguments["entityType"] = JsonSerializer.SerializeToElement(type);
            arguments["entityId"] = JsonSerializer.SerializeToElement(id);
        }

        var copilot = await Sprk.Bff.Api.Api.Mcp.LegalOperations.Search.SearchDocumentsTool.RunAsync(
            arguments, world.Http, environmentUrl: null, NullLogger.Instance, CancellationToken.None);
        var body = copilot.StructuredContent!.Value;

        switch (assistant.Kind)
        {
            case Kind.Rows:
                copilot.IsError.Should().NotBe(true);
                DistinctIds(body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()))
                    .Should().Equal(assistant.Ids, $"'{c.Name}': the same hit ids in the same order");
                break;
            case Kind.Denied:
                copilot.IsError.Should().BeTrue();
                body.GetProperty("reasonCode").GetString().Should().Be(assistant.Code);
                break;
            case Kind.WithheldCheckFailed:
                copilot.IsError.Should().BeTrue();
                body.GetProperty("reasonCode").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
                break;
            default:
                throw new InvalidOperationException($"no recorded case is {assistant.Kind}");
        }
    }

    [Fact(DisplayName = "Switched: an external caller gets no hit the Copilot path withholds (the internal-only email D6, the secure D2)")]
    public async Task AnExternalCaller_GetsNoHitTheCopilotPathWithholds()
    {
        var c = CaseNamed("external / tenant-wide");
        await using var world = DocumentSearchWorld.For(c.Caller);

        var result = await world.Handler().ExecuteChatAsync(world.Chat(c), DiscoveryTool(), CancellationToken.None);

        AnswerOf(result).Ids.Should().Equal(D1, D4);
        var everything = JsonSerializer.Serialize(result.Data) + JsonSerializer.Serialize(result.Metadata);
        everything.Should().NotContain(D6.ToString("D")).And.NotContain(D2.ToString("D")).And.NotContain(D3.ToString("D"));
        world.AppOnly.Calls.Should().BeGreaterThan(0, "the external narrowing ran");
    }

    /// <summary>
    /// Review round 2 (K1): a Restricted document under a matter the external caller can read, which the caller's own read also
    /// lets through, so only the external veto can stop it. The veto runs for real: task 188's app-only narrowing over the
    /// app-only world (<see cref="AppOnlyDocumentWorld"/>) and THE visibility predicate (task 191h) over uac-r2's leak world
    /// (<see cref="ExternalVisibilityLeakWorld"/>), as <c>RetrievalAccessTrimTests</c> wires them.
    /// </summary>
    [Fact(DisplayName = "Switched (K1): an external caller never gets a Restricted document its own read allows; the real external veto removes it from the text, the citations and the widget")]
    public async Task AnExternalCaller_NeverGetsARestrictedDocument()
    {
        const string query = "restricted memo";
        var leak = new ExternalVisibilityLeakWorld();
        leak.World.Document(matter: leak.Matter, id: D1);
        leak.World.Document(matter: leak.Matter, permission: RestrictedPermission, id: D7);
        var asked = new List<IReadOnlyCollection<(string Table, Guid Id)>>();
        await using var world = DocumentSearchWorld.For(CallerProfile.External, ExternalVisibilitySeams.Recording(asked, leak.Seam));
        world.UserClient.Allow("sprk_documents", D7.ToString("D"));
        world.ExtraPages[query] = [("c7", D7), ("c1", D1)];

        var result = await world.Handler(CreateLogger<DocumentSearchHandler>()).ExecuteChatAsync(
            world.Chat(JsonSerializer.Serialize(new { query })), DiscoveryTool(), CancellationToken.None);

        result.Success.Should().BeTrue();
        var restricted = D7.ToString("D");
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        payload.Content.Should().NotContain(restricted).And.Contain(D1.ToString("D"), "the text lists only the readable document");
        ((ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!).Select(c => c.ChunkId)
            .Should().Equal([D1.ToString("D")], "the citations carry only the readable document");
        var widget = JsonSerializer.SerializeToElement(((ToolResultWidget)result.Metadata[ToolResultMetadataKeys.Widget]!).Data);
        widget.GetProperty("results").EnumerateArray().Select(i => i.GetProperty("id").GetString())
            .Should().Equal([D1.ToString("D")], "the widget shows only the readable document");
        widget.GetRawText().Should().NotContain(restricted);
        (JsonSerializer.Serialize(result.Data) + JsonSerializer.Serialize(result.Metadata)).Should().NotContain(restricted);
        payload.ResultCount.Should().Be(1);

        world.AppOnly.Calls.Should().BeGreaterThan(0, "task 188's narrowing ran");
        asked.SelectMany(a => a).Should().Contain(("sprk_document", D7), "THE predicate was asked about the Restricted document");
    }

    [Fact(DisplayName = "Switched: a declared caller that is not the request's principal is withheld before any search, as before")]
    public async Task ADeclaredCallerThatIsNotThePrincipal_IsWithheld_BeforeAnySearch()
    {
        var c = CaseNamed("internal-all / tenant-wide");
        await using var world = DocumentSearchWorld.For(c.Caller);

        var other = await world.Handler().ExecuteChatAsync(world.Chat(c, userId: Guid.NewGuid().ToString()), DiscoveryTool(), CancellationToken.None);
        var none = await world.Handler().ExecuteChatAsync(world.Chat(c, userId: null), DiscoveryTool(), CancellationToken.None);

        AnswerOf(other).Kind.Should().Be(Kind.WithheldNoVerifiedCaller);
        AnswerOf(none).Kind.Should().Be(Kind.WithheldNoVerifiedCaller);
        world.NewRequests.Should().BeEmpty();
        world.OldRequests.Should().BeEmpty();
    }

    // ── The two paths ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The old path: <see cref="OldDiscoveryReplicaAsync"/>, proven identical to the old handler before the switch.</summary>
    private static async Task<Answer> OldPathAsync(ParityCase c)
    {
        await using var world = DocumentSearchWorld.For(c.Caller);
        return await OldDiscoveryReplicaAsync(world, c);
    }

    /// <summary>
    /// The old discovery's retrieval and access decision, kept here because task 050 deletes it from the handler: the options
    /// <c>DocumentSearchHandler.ExecuteSearchDiscoveryAsync</c> built at <c>ce25bdb14e</c> (tenant, clamped topK, MinScore 0.5, hybrid +
    /// semantic, the host scope from <see cref="DocumentSearchHandler.CanonicalParentScope"/>), run through the same
    /// <c>ReadableRagSearch.SearchReadableAsync</c> (2 × topK chunks, the caller's trim, cut to topK). Its answers were proven equal to
    /// the old handler's for every recorded case before the switch (<c>TheReplica_IsTheOldHandler</c>, commit <c>3fe5b48c15</c>; removed with
    /// the old code in the switch commit).
    /// </summary>
    internal static async Task<Answer> OldDiscoveryReplicaAsync(DocumentSearchWorld world, ParityCase c)
    {
        var (type, id) = DocumentSearchHandler.CanonicalParentScope(c.HostType, c.HostId?.ToString("D"));
        var options = new RagSearchOptions
        {
            TenantId = DocumentSearchWorld.TenantId,
            TopK = Math.Clamp(c.TopK, 1, 20),
            MinScore = 0.5f,
            UseSemanticRanking = true,
            UseVectorSearch = true,
            UseKeywordSearch = true,
            ParentEntityType = type,
            ParentEntityId = id,
        };

        var (response, trim) = await world.Trim.SearchReadableAsync(
            world.OldIndex, c.Query, options, DocumentSearchWorld.CallerOid, CancellationToken.None);

        return trim.Outcome switch
        {
            RetrievalTrimOutcome.CheckFailed => CheckFailed,
            RetrievalTrimOutcome.NoVerifiedCaller => new Answer(Kind.WithheldNoVerifiedCaller, []),
            _ => new Answer(Kind.Rows, DistinctIds(response.Results.Select(r => r.DocumentId))),
        };
    }

    /// <summary>The new path: the shared as-caller method itself, as the switched handler calls it.</summary>
    private static async Task<Answer> NewPathAsync(ParityCase c)
    {
        await using var world = DocumentSearchWorld.For(c.Caller);
        return AnswerOf(await world.RunNewAsync(c));
    }

    internal static AnalysisTool DiscoveryTool() =>
        BuildAnalysisTool(nameof(DocumentSearchHandler), "{\"method\":\"SearchDiscovery\"}");

    /// <summary>The handler's answer: a refusal, a withheld page (by its fixed message), or the widget's document ids in order.</summary>
    internal static Answer AnswerOf(ToolResult result)
    {
        if (!result.Success)
        {
            return Denied(result.ErrorCode ?? "(none)");
        }

        var message = result.Data?.TryGetProperty("message", out var m) == true ? m.GetString() : null;
        if (message == WithheldMessage(RetrievalTrimOutcome.CheckFailed))
        {
            return CheckFailed;
        }

        if (message == WithheldMessage(RetrievalTrimOutcome.NoVerifiedCaller))
        {
            return new Answer(Kind.WithheldNoVerifiedCaller, []);
        }

        if (result.Metadata?.TryGetValue(ToolResultMetadataKeys.Widget, out var w) != true || w is not ToolResultWidget widget)
        {
            return Rows();
        }

        using var data = JsonDocument.Parse(JsonSerializer.Serialize(widget.Data));
        return new Answer(Kind.Rows, DistinctIds(data.RootElement.GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("documentId").GetString())));
    }

    /// <summary>The shared method's answer, classified the same way.</summary>
    internal static Answer AnswerOf(SemanticSearchAccess access)
    {
        if (access.Outcome == SemanticSearchAccessOutcome.AccessCheckUnavailable)
        {
            return CheckFailed;
        }

        if (access is not { Outcome: SemanticSearchAccessOutcome.Allowed, Response: { } response })
        {
            return Denied(access.ReasonCode ?? "(none)");
        }

        if (response.Metadata.Warnings?.Any(w => w.Code == SearchWarningCode.AccessCheckUnavailable) == true)
        {
            response.Results.Should().BeEmpty("a withheld page carries no rows");
            return CheckFailed;
        }

        return new Answer(Kind.Rows, DistinctIds(response.Results.Select(r => r.DocumentId)));
    }

    internal static string? WithheldMessage(RetrievalTrimOutcome outcome) =>
        new RetrievalTrimResult<object>([], outcome, 0).WithheldMessage;

    private static IReadOnlyList<Guid> DistinctIds(IEnumerable<string?> ids) =>
        ids.Select(id => Guid.Parse(id!)).Distinct().ToList();

    private static bool IsOrderedSubsequence(IReadOnlyList<Guid> sub, IReadOnlyList<Guid> full)
    {
        var i = 0;
        foreach (var id in full)
        {
            if (i < sub.Count && sub[i] == id)
            {
                i++;
            }
        }

        return i == sub.Count;
    }
}

/// <summary>
/// One world both document-search paths read (task 050): the caller's principal and bearer token, the index page, and the Dataverse
/// answers for parents (real <see cref="AuthorizationService"/>) and documents (real <see cref="RetrievalAccessTrim"/>, real external
/// narrowing). Also used by the switched handler's tests.
/// </summary>
internal sealed class DocumentSearchWorld : IAsyncDisposable
{
    public const string CallerOid = "0c050000-0000-4000-8000-000000000050";
    public const string TenantId = "tenant-050";

    private static readonly Guid CallerSystemUser = Guid.Parse("5c050000-0000-4000-8000-000000000050");

    private readonly ServiceProvider _root;
    private readonly IServiceScope _scope;
    private readonly DefaultHttpContext _http;
    private readonly Mock<IRagService> _oldIndex = new(MockBehavior.Strict);

    private DocumentSearchWorld(DocumentSearchParityTests.CallerProfile profile, AppOnlyExternalVisibility? visibility)
    {
        var external = profile == DocumentSearchParityTests.CallerProfile.External;

        // Parents, asked through the real AuthorizationService (scope=entity, and scope=all per row).
        foreach (var (set, id) in ReadableParents(profile))
        {
            Access.Grant(set, id, AccessRights.Read);
        }

        // Documents, asked through the real trim's caller-scoped read.
        foreach (var document in ReadableDocuments(profile))
        {
            UserClient.Allow("sprk_documents", document.ToString("D"));
        }

        if (profile == DocumentSearchParityTests.CallerProfile.DocumentCheckFails)
        {
            UserClient.FailWithStatus = 500;
        }

        // The app-only world the external narrowing reads: D6 is the .eml of an internal-only email; the others are plain documents.
        var thread = Guid.NewGuid();
        var communication = Guid.NewGuid();
        AppOnly.Thread(thread, 100000000);
        AppOnly.Communication(communication, internalOnly: true, thread);
        AppOnly.Document(DocumentSearchParityTests.D6, communication: communication);
        foreach (var d in new[] { DocumentSearchParityTests.D1, DocumentSearchParityTests.D2, DocumentSearchParityTests.D3, DocumentSearchParityTests.D4, DocumentSearchParityTests.D5 })
        {
            AppOnly.Document(d);
        }

        // D7 (review round 2, K1): Restricted. On no recorded page, so the narrowing is never asked about it there.
        AppOnly.Document(DocumentSearchParityTests.D7, permission: DocumentSearchParityTests.RestrictedPermission);

        var callerResolver = new Mock<ICallerSystemUserResolver>();
        callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CallerSystemUser.ToString("D")));
        var identityResolver = new Mock<ISystemUserIdentityResolver>();
        identityResolver
            .Setup(r => r.IsExternalAsync(CallerSystemUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync(external);

        Trim = new RetrievalAccessTrim(
            Accessor, UserClient, callerResolver.Object, identityResolver.Object, AppOnly.Narrowing,
            visibility ?? ExternalVisibilitySeams.AllVisible,
            NullLogger<RetrievalAccessTrim>.Instance);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IAccessDataSource>(Access);
        services.AddScoped<IAuthorizationRule, OperationAccessRule>();
        services.AddScoped<AuthorizationService>();
        services.AddSingleton<IRetrievalAccessTrim>(Trim);
        services.AddSingleton<ISemanticSearchService>(new NewIndex(this));
        services.AddSingleton<IHttpContextAccessor>(Accessor);
        _root = services.BuildServiceProvider();
        _scope = _root.CreateScope();

        _http = TestHttpContexts.Authenticated(CallerOid, TenantId);
        _http.RequestServices = _scope.ServiceProvider;
        _http.Request.Headers.Authorization = "Bearer caller-token";
        Accessor.HttpContext = _http;

        _oldIndex
            .Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string query, RagSearchOptions options, CancellationToken _) =>
            {
                OldRequests.Add(options);
                var rows = Page(query, options.ParentEntityType, options.ParentEntityId)
                    .Take(options.TopK)
                    .Select(r => new RagSearchResult
                    {
                        Id = r.Chunk,
                        DocumentId = r.Document.ToString("D"),
                        DocumentName = "Document " + r.Document.ToString("N")[..8] + ".docx",
                        Content = "Synthetic excerpt " + r.Chunk,
                        ChunkIndex = 0,
                        ChunkCount = 1,
                        Score = 0.9,
                    })
                    .ToList();
                return new RagSearchResponse { Query = query, Results = rows, TotalCount = rows.Count };
            });
    }

    public static DocumentSearchWorld For(DocumentSearchParityTests.CallerProfile profile) => new(profile, visibility: null);

    /// <summary>
    /// A world whose trim asks <paramref name="visibility"/> (THE external visibility predicate) instead of
    /// <see cref="ExternalVisibilitySeams.AllVisible"/>; every recorded case uses the overload above.
    /// </summary>
    public static DocumentSearchWorld For(DocumentSearchParityTests.CallerProfile profile, AppOnlyExternalVisibility visibility) =>
        new(profile, visibility);

    public RecordingAccessDataSource Access { get; } = new();

    public ReadableDocumentsUserClient UserClient { get; } = new();

    public AppOnlyDocumentWorld AppOnly { get; } = new();

    public HttpContextAccessor Accessor { get; } = new();

    public RetrievalAccessTrim Trim { get; }

    public IServiceProvider Services => _scope.ServiceProvider;

    public HttpContext Http => _http;

    /// <summary>The old path's index (chunks); strict, so a path that should not reach it fails.</summary>
    public IRagService OldIndex => _oldIndex.Object;

    public List<RagSearchOptions> OldRequests { get; } = [];

    public List<SemanticSearchRequest> NewRequests { get; } = [];

    public List<string> NewTenants { get; } = [];

    /// <summary>The Assistant's chat context for <paramref name="c"/>: the caller, the host scope as PlaybookChatContextProvider builds it.</summary>
    public ChatInvocationContext Chat(DocumentSearchParityTests.ParityCase c, string? userId = CallerOid) =>
        Chat(JsonSerializer.Serialize(new { query = c.Query, topK = c.TopK }), c.HostType, c.HostId?.ToString("D"), userId);

    /// <summary>A chat context with raw tool arguments and an optional host, as PlaybookChatContextProvider builds the scope.</summary>
    public ChatInvocationContext Chat(string toolArgumentsJson, string? hostType = null, string? hostId = null, string? userId = CallerOid) => new()
    {
        ChatSessionId = Guid.NewGuid(),
        TenantId = TenantId,
        UserId = userId,
        KnowledgeScope = hostType is null
            ? null
            : new ChatKnowledgeScope([], null, null, null, ParentEntityType: hostType, ParentEntityId: hostId),
        ToolArgumentsJson = toolArgumentsJson,
    };

    /// <summary>Names a test gives to documents of the semantic index, in place of the recorded ones.</summary>
    public Dictionary<Guid, string> Names { get; } = [];

    /// <summary>A name a test gives to every parent record of the semantic index.</summary>
    public string? ParentName { get; set; }

    /// <summary>Extra index pages a test adds (query → ranked chunks), beside the recorded ones.</summary>
    public Dictionary<string, IReadOnlyList<(string Chunk, Guid Document)>> ExtraPages { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Matches the index reports beyond the rows it returns (0 by default: the recorded cases are unchanged). A test sets it to make
    /// the index total differ from the page, so a consumer that exposed <c>Metadata.TotalResults</c> would show it (#1533).
    /// </summary>
    public int IndexTotalExtra { get; set; }

    /// <summary>The switched handler over this world (the old index is strict: discovery must not reach it).</summary>
    public DocumentSearchHandler Handler(ILogger<DocumentSearchHandler>? logger = null) =>
        new(OldIndex, Trim, Accessor, logger ?? NullLogger<DocumentSearchHandler>.Instance);

    /// <summary>The new path: the request spaarke_search_documents builds for the same input, through the shared as-caller method.</summary>
    public Task<SemanticSearchAccess> RunNewAsync(DocumentSearchParityTests.ParityCase c)
    {
        var (type, id) = DocumentSearchHandler.CanonicalParentScope(c.HostType, c.HostId?.ToString("D"));
        var request = new SemanticSearchRequest
        {
            Query = c.Query,
            Scope = type is null ? SearchScope.All : SearchScope.Entity,
            EntityType = type,
            EntityId = id,
            Options = new SearchOptions { Limit = c.TopK },
        };

        return SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(Http, request, CancellationToken.None);
    }

    /// <summary>The ranked index page for <paramref name="query"/>, held to a parent when one is given (the index's parent filter).</summary>
    internal IEnumerable<(string Chunk, Guid Document)> Page(string query, string? parentType, string? parentId) =>
        (ExtraPages.TryGetValue(query, out var extra) ? extra : DocumentSearchParityTests.IndexPages[query]).Where(r =>
            parentType is null
            || (ParentOf(r.Document).Type == parentType && ParentOf(r.Document).Id?.ToString("D") == parentId));

    private static (string? Type, Guid? Id) ParentOf(Guid document) => DocumentSearchParityTests.ParentOf(document);

    private static IEnumerable<(string Set, Guid Id)> ReadableParents(DocumentSearchParityTests.CallerProfile profile) => profile switch
    {
        DocumentSearchParityTests.CallerProfile.InternalAll or DocumentSearchParityTests.CallerProfile.DocumentCheckFails =>
            [("sprk_matters", DocumentSearchParityTests.MatterA), ("sprk_matters", DocumentSearchParityTests.MatterB), ("sprk_projects", DocumentSearchParityTests.ProjectC)],
        DocumentSearchParityTests.CallerProfile.InternalPartial or DocumentSearchParityTests.CallerProfile.External =>
            [("sprk_matters", DocumentSearchParityTests.MatterA), ("sprk_projects", DocumentSearchParityTests.ProjectC)],
        _ => [],
    };

    private static IEnumerable<Guid> ReadableDocuments(DocumentSearchParityTests.CallerProfile profile) => profile switch
    {
        DocumentSearchParityTests.CallerProfile.InternalAll or DocumentSearchParityTests.CallerProfile.DocumentCheckFails =>
            [DocumentSearchParityTests.D1, DocumentSearchParityTests.D2, DocumentSearchParityTests.D3, DocumentSearchParityTests.D4, DocumentSearchParityTests.D5, DocumentSearchParityTests.D6],
        DocumentSearchParityTests.CallerProfile.InternalPartial =>
            [DocumentSearchParityTests.D1, DocumentSearchParityTests.D3, DocumentSearchParityTests.D4, DocumentSearchParityTests.D5, DocumentSearchParityTests.D6],
        DocumentSearchParityTests.CallerProfile.External =>
            [DocumentSearchParityTests.D1, DocumentSearchParityTests.D4, DocumentSearchParityTests.D6],
        _ => [],
    };

    public ValueTask DisposeAsync()
    {
        _scope.Dispose();
        return _root.DisposeAsync();
    }

    /// <summary>
    /// The document index as <c>SemanticSearchService</c> answers: the same ranked page, one row per document (its first chunk), best
    /// first, with the index position the per-row parent check walks; held to the request's entity scope and limit.
    /// </summary>
    private sealed class NewIndex(DocumentSearchWorld world) : ISemanticSearchService
    {
        public Task<SemanticSearchResponse> SearchAsync(
            SemanticSearchRequest request, string tenantId, CancellationToken cancellationToken = default)
        {
            world.NewRequests.Add(request);
            world.NewTenants.Add(tenantId);
            var entity = string.Equals(request.Scope, SearchScope.Entity, StringComparison.OrdinalIgnoreCase);
            var documents = world.Page(request.Query!, entity ? request.EntityType : null, entity ? request.EntityId : null)
                .Select(r => r.Document)
                .Distinct()
                .Take(request.Options?.Limit ?? 20)
                .ToList();
            var rows = documents.Select((d, i) => new SearchResult
            {
                DocumentId = d.ToString("D"),
                Name = world.Names.GetValueOrDefault(d, "Document " + d.ToString("N")[..8] + ".docx"),
                FileType = "docx",
                CombinedScore = 0.9 - (i * 0.01),
                Highlights = ["Synthetic <em>excerpt</em> " + Label(d)],
                ParentEntityType = ParentOf(d).Type,
                ParentEntityId = ParentOf(d).Id?.ToString("D"),
                ParentEntityName = ParentOf(d).Type is null ? null : world.ParentName ?? "Parent " + ParentOf(d).Type,
                IndexPosition = i,
                DriveId = "drive-" + i,
                SpeFileId = "item-" + i,
            }).ToList();

            return Task.FromResult(new SemanticSearchResponse
            {
                Results = rows,
                Metadata = new SearchMetadata { TotalResults = rows.Count + world.IndexTotalExtra, ReturnedResults = rows.Count, ExecutedMode = "rrf" },
            });
        }

        public Task<SemanticSearchCountResponse> CountAsync(
            SemanticSearchRequest request, string tenantId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Discovery does not count.");

        private static string Label(Guid id) => id.ToString("N")[..8];
    }
}
