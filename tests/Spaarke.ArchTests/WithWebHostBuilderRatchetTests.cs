using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// bff-test-host-sharing-r1 FR-12 (task 004; design section 4.7): no new <c>WithWebHostBuilder</c> inside a test method or a
/// per-test helper in <c>Sprk.Bff.Api.Tests</c> and the KEEP folders compiled into it. Today's sites are listed in
/// <see cref="Baseline"/> and worked down phase by phase by the conversion tasks (010-051).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> Every <c>WithWebHostBuilder</c> call builds a new BFF host, which lives until its parent fixture is disposed.
/// Called once per test, it brings back the host-per-test pattern the project removes (pattern P2/P3 in design section 3): the
/// shards slow down weeks later and nothing says why. A per-test variation goes through the class fixture's per-test state
/// instead (<c>SharedHostTest&lt;TFixture&gt;</c>, <c>Slot&lt;T&gt;</c>; <c>notes/conversion-procedure.md</c> section 2).</para>
/// <para><b>Enforced by:</b> this source scan (CI and the Stop hook). It reads each <c>.cs</c> file through
/// <see cref="SourceScan.ReadText"/> and parses it as a C# syntax tree (no semantic model), so comments and string literals
/// cannot hide or fake a call. A site is an invocation named <c>WithWebHostBuilder</c> (<c>x.WithWebHostBuilder(..)</c>,
/// <c>x?.WithWebHostBuilder(..)</c> or a bare call inside a factory). Each site is classified by where it runs:</para>
/// <list type="bullet">
/// <item><b>Fixture construction</b> (allowed): the constructor, <c>InitializeAsync</c> or a field initialiser of a class or
/// collection fixture, or a <c>??=</c> cache in one; or a static field initialiser, static constructor or static <c>??=</c>
/// cache anywhere. These run once per fixture (or process), not once per test. A fixture type is one named as the type argument
/// of <c>IClassFixture&lt;T&gt;</c> or <c>ICollectionFixture&lt;T&gt;</c> anywhere in the scanned folders. The argument is
/// resolved against the types its own file declares (enclosing types' nested types from the inside out, then the file's
/// top-level types) and then matched on that exact nested type path: <c>IClassFixture&lt;Fixture&gt;</c> inside
/// <c>ExternalDeleteOwnTests</c> is <c>ExternalDeleteOwnTests.Fixture</c>, so a nested <c>Fixture</c> or <c>Host</c> built per
/// test in another file is not taken for it. An argument its file does not declare (a fixture in a file of its own) is matched
/// as written, as a suffix of the nested type path (<c>Outer.Host</c> matches <c>Outer.Host</c> and <c>Ns.Outer.Host</c>).</item>
/// <item><b>Per-test</b> (ratcheted): anything else: a test method, a helper a test calls, the constructor of a class built
/// per test (a test class, or a <c>Host</c> made with <c>new</c> in each test), and any site inside a lambda or local function
/// (deferred, so it can run per call even in a fixture).</item>
/// </list>
/// <para>A file with more per-test sites than its baseline count fails (a new per-test host). A baseline entry whose file has
/// fewer sites than listed, or none, or no longer exists, fails too (stale), so the list only shrinks.
/// Controls: planted test methods and per-test helpers fire; a planted class-fixture constructor, <c>InitializeAsync</c>, lazy
/// <c>??=</c> property and static field do not; a baseline-listed site does not; a stale entry fails.</para>
/// <para><b>Scope.</b> <c>tests/unit/Sprk.Bff.Api.Tests</c>, <c>tests/integration/{auth,regression,data-mutation,tenant,contract,seam}</c>
/// and <c>tests/unit/domain</c> (spec FR-12). <c>Spe.Integration.Tests</c> and <c>Sprk.Bff.Api.IntegrationTests</c> are out of
/// project scope and not scanned.</para>
/// <para><b>Known limits.</b> Fixture types are resolved within their own file only (no semantic model): an argument declared in
/// another file, or inherited as a nested type of a base class, is matched by its written name as a suffix, so a same-named nested
/// type elsewhere is treated as a fixture too. A fixture class that is also built per test somewhere is treated as a fixture,
/// and a site in a base class of a fixture is treated as per-test (it fires; list the base type as a fixture or move the call). A <c>Lazy&lt;T&gt;</c> built in a fixture is a deferred site and fires. Granularity is
/// per file: moving a site within a file, or swapping one per-test site for another, is not seen.</para>
/// <para><b>Maintenance procedure.</b></para>
/// <list type="number">
/// <item>A conversion task removes the entries of the files it converted: the entry line and the comment lines above it (reason, citation),
/// never the blank separator line, never another task's entry. Parallel PRs then delete non-adjacent lines and merge
/// cleanly; on a conflict here, keep every removal from both sides.</item>
/// <item>If a converted file keeps some per-test sites (a start-up assertion that keeps its own host, FR-05), the task sets
/// the entry's count to the sites left and rewrites its reason to start with "keeps its own host (FR-05):" and the reason.
/// That entry is then permanent, owned by the task that accepted it.</item>
/// <item>Never add an entry, or raise a count, to make a new per-test site pass: convert it to the class fixture instead. The
/// only exception is an owner decision, recorded in the reason beside the entry with its date and where it was made.</item>
/// <item>The layout control checks every entry: sorted by path, comment lines directly above starting with "// Reason:", a blank line after,
/// and an owning task id 010-051.</item>
/// </list>
/// </remarks>
public sealed class WithWebHostBuilderRatchetTests
{
    private const string MethodName = "WithWebHostBuilder";

    /// <summary>The scanned folders (repo-relative, forward slashes), spec FR-12.</summary>
    private static readonly string[] ScannedRoots =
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

    /// <summary>
    /// Today's per-test sites, one entry per file (repo-relative, forward slashes): the number of per-test
    /// <c>WithWebHostBuilder</c> calls in the file and the task that converts it (<c>tasks/TASK-INDEX.md</c>). Worked down,
    /// never added to without an owner's decision recorded beside the entry. <b>Every entry carries a written reason and an ADR
    /// citation</b> (tests/CLAUDE.md; ADR-038 Amendment A1 makes <c>tests/Spaarke.ArchTests/**</c> the protected home of
    /// structural fitness functions). Inventory:
    /// <c>projects/bff-test-host-sharing-r1/notes/task-004-withwebhostbuilder-inventory.md</c>.
    /// </summary>
    private static readonly Dictionary<string, (int Sites, string Owner)> Baseline = new(StringComparer.Ordinal)
    {
        // Reason: the test swaps IWorkforcePrincipalResolver with a derived host to make the binder fault (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/auth/ExternalAccess/BinderFaultStatusTests.cs"] = (1, "035"),

        // Reason: the test swaps IWorkforcePrincipalResolver and adds a claims transformation with a derived host (P2).
        // Not named in task 035's file list; assigned to 035 here (same folder and shape as BinderFaultStatusTests).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/auth/ExternalAccess/LicensedFirstSignInHintTests.cs"] = (1, "035"),

        // Reason: RealBffHost() builds a host with Mcp:Enabled=true for each test that calls it (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/auth/Mcp/McpCallerPathTests.cs"] = (1, "041"),

        // Reason: the test registers a recording IMembershipCacheInvalidator with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/auth/UnifiedAccessControl/AccessCacheInvalidationTests.Shares.cs"] = (1, "041"),

        // Reason: HostWith(fixture, keyspace) builds a derived host over a per-test Redis keyspace (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/auth/UnifiedAccessControl/AccessCacheInvalidationTests.cs"] = (1, "041"),

        // Reason: OverLimitHost() builds a host with a lower AiSpendLimit:MonthlyLimitUsd per test (P3; start-up configuration).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Ai/AiSpendLimitContractTests.cs"] = (1, "036"),

        // Reason: the test swaps TimeProvider and the identity-key health check with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/CatalogHealthMemoContractTests.cs"] = (1, "036"),

        // Reason: the 401 test registers an anonymous authentication scheme with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Communication/CommunicationSendContractBaselineTests.cs"] = (1, "036"),

        // Reason: the test swaps ComposeIdentityKeyHealthCheck with a derived host (P2). Not named in task 036's file list;
        // assigned to 036 here (Api classes with a health check).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Compose/ComposeIdentityKeyHealthCheckContractTests.cs"] = (1, "036"),

        // Reason: two tests set ContentUnderstanding:* settings read at start-up with a derived host; one asserts the host fails
        // to start (start-up assertion, likely keeps its own host under FR-05).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/ContentUnderstandingHostContractTests.cs"] = (2, "036"),

        // Reason: ExternalCaller(..) builds a derived host with the stated narrowing caller for each test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Documents/DocumentEmailIdentityContractTests.cs"] = (1, "031"),

        // Reason: Host(..) builds a derived host with a per-test IDataverseService mock (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Documents/DocumentEmailIdentitySavedAttachmentsBatchTests.cs"] = (1, "031"),

        // Reason: Host(..) builds a derived host with a per-test IDataverseService mock (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Documents/DocumentEmailIdentitySavedAttachmentsContractTests.cs"] = (1, "031"),

        // Reason: Host(..) builds a derived host with a per-test IDataverseService mock and narrowing world (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Documents/DocumentEmailIdentityStandaloneAttachmentsContractTests.cs"] = (1, "031"),

        // Reason: CreateClientWithTid and CreateAuthenticatedTenantClientWithInsightsAskBindings vary the caller's claims and the
        // routing service per test (P2: 21 tests, 21 hosts).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Insights/InsightEndpointsContractTests.cs"] = (2, "030"),

        // Reason: CreateClientWithTid varies the caller's tid claim per test (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Insights/InsightsAssistantEndpointContractTests.cs"] = (1, "030"),

        // Reason: CreateClientWithTid varies the caller's tid claim per test (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Insights/InsightsSearchEndpointContractTests.cs"] = (1, "030"),

        // Reason: two tests add a per-test capturing logger provider with a derived host (log capture, P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Mcp/Briefing/GetBriefingToolTests.cs"] = (2, "036"),

        // Reason: the telemetry test adds a per-test capturing logger provider with a derived host (log capture, P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Mcp/Finance/GetMatterFinanceToolContractTests.cs"] = (1, "036"),

        // Reason: the theory builds a host per row with Mcp:Enabled on or off (P4; start-up configuration).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Mcp/McpHostContractTests.cs"] = (1, "036"),

        // Reason: the telemetry test adds a per-test capturing logger provider with a derived host (log capture, P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Mcp/Portfolio/GetPortfolioToolTests.cs"] = (1, "036"),

        // Reason: CreateClientWithClaims varies the caller's tid claim per test (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Memory/PinnedMemoryEndpointsContractTests.cs"] = (1, "033"),

        // Reason: BuildHost(..) builds a derived host with a per-test impersonated communication query (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Office/OfficeEntitySearchAuthorizationContractTests.cs"] = (1, "024"),

        // Reason: a test and WithDataverseClient(..) swap DataverseWebApiClient with a derived host (P2/P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Office/OfficeMatterTypeLookupContractTests.cs"] = (2, "024"),

        // Reason: WithMakersContact(..) swaps IIdentityNormalizationService with a derived host per test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Office/OfficeQuickCreateAdapterContractTests.cs"] = (1, "021"),

        // Reason: WithMakersContact(..) swaps IIdentityNormalizationService with a derived host per test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Office/OfficeQuickCreateFieldsContractTests.cs"] = (1, "021"),

        // Reason: Arrange(..) registers a recording IMembershipEventPublisher with a derived host per test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Api/Office/OfficeQuickCreateMembershipPublishTests.cs"] = (1, "020"),

        // Reason: CreateSummaryReaderClient() swaps IAccessDataSource with a derived host per test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/contract/Integration/Workspace/WorkspaceEndpointsContractTests.cs"] = (1, "033"),

        // Reason: SaveAVersionAsync(caller) swaps ICallerSystemUserResolver with a derived host per call (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/DocumentModifiedByPerson/DocumentModifierPersonToleranceTests.cs"] = (1, "034"),

        // Reason: OfficeHost(..) builds a derived quick-create host with per-test doubles and logs (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/ExternalAccess/AssignedAccessWriterTriggerTests.cs"] = (1, "040"),

        // Reason: ProvisionRecordingEvictionsAsync(..) registers a recording invalidator with a derived host (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/ExternalAccess/ProvisionAssignCascadeChildOwnerTests.cs"] = (1, "040"),

        // Reason: the timeout test swaps TimeProvider with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/ExternalAccess/ProvisionProjectIdempotencyTests.cs"] = (1, "040"),

        // Reason: a test and ClientRecording(..) register a recording invalidator with a derived host (P2/P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/ExternalAccess/SecureChildTransitionTests.cs"] = (2, "040"),

        // Reason: the nested Host, built with new in each test, derives a host with the stated narrowing caller (P1).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeAttachmentContentDuplicateTests.cs"] = (1, "010"),

        // Reason: IdentityHost(..) swaps IDataverseService with a derived host per test (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeAttachmentSaveNamingTests.cs"] = (1, "014"),

        // Reason: the nested Host, built with new in each test, derives a host with the stated narrowing caller (P1).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeCollisionDocumentNarrowingTests.cs"] = (1, "013"),

        // Reason: the nested Host, built with new in each test, derives a host with the stated narrowing caller (P1).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeContentDuplicateJobStatusTests.cs"] = (1, "010"),

        // Reason: WithRealCapture(..) builds a per-test factory with a real EmailUploadCaptureService (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailAttachmentsAddReviewTests.cs"] = (1, "011"),

        // Reason: the test builds a per-test factory with a Graph-backed OfficeEmailEnricher (P1).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailAttachmentsAddSameNameTests.cs"] = (1, "011"),

        // Reason: Host(..) builds a per-test factory with a real EmailUploadCaptureService (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailDocumentCommunicationLinkTests.cs"] = (1, "010"),

        // Reason: the test swaps CallerRecordAccessProbe for a read-only caller with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailReSaveAddsAttachmentsTests.cs"] = (1, "012"),

        // Reason: the test swaps IAuthorizationService for a faulting one with a derived host (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailReSaveFailClosedTests.cs"] = (1, "012"),

        // Reason: the test builds a per-test factory with a real EmailUploadCaptureService (P1).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSaveMessageKeyTests.cs"] = (1, "012"),

        // Reason: Host(world, graph) builds a per-test factory with a Graph-backed OfficeEmailEnricher (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSentDateTests.cs"] = (1, "012"),

        // Reason: Host(..) builds a per-test factory with a real EmailUploadCaptureService (P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/OfficeVersionSave/OfficeSaveConfirmsSuggestedFilingTests.cs"] = (1, "013"),

        // Reason: CommunicationSend_..._StaysWithinItsCallBudget derives a host per test to count the send route's boundary calls (P3);
        // added on master by bff-performance-r1 task 021 (082b6dc7c7) while Phase 0 was open.
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/data-mutation/RouteBudgets/RouteCallBudgetTests.cs"] = (1, "034"),

        // Reason: the test adds a per-test capturing logger provider and a rate-limit setup with a derived host (log capture,
        // P1). Not named in task 042's file list; assigned to 042 here (Regression namespace).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/Issue2756_RateLimitRejectionLogTests.cs"] = (1, "042"),

        // Reason: CreateClient(logs, ..) adds a per-test capturing logger provider with a derived host (log capture, P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/Issue2762_AuthFailureLogTests.cs"] = (1, "035"),

        // Reason: the test adds a per-test capturing logger provider with a derived host (log capture, P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/Issue3232_BriefingAppliesSavedPreferencesTests.cs"] = (1, "035"),

        // Reason: the test adds a per-test capturing logger provider with a derived host (log capture, P2). Not named in task
        // 035's file list; assigned to 035 here (Integration.Regression namespace).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/Issue3313_ExternalAccessLogHygieneTests.cs"] = (1, "035"),

        // Reason: BriefingAsync(..) sets the content root with a derived host; a measurement run by Mcp.Conformance.Host, not an
        // xUnit test. Not named in task 042's file list; assigned to 042 here (Regression namespace), which keeps or converts it.
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/Mcp/McpSizeMeasurement.cs"] = (1, "042"),

        // Reason: CreateClient(logs) adds a per-test capturing logger provider with a derived host (log capture, P3).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/regression/PreAuthTokenClaimLoggingRetirementTests.cs"] = (1, "035"),

        // Reason: the test turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-05/FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/integration/seam/Signals/RecordProcedureRepairSeamTests.cs"] = (1, "042"),

        // Reason: CreateAuthenticatedTenantClient() registers the test authentication scheme with a derived host per call (P2).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/EndToEnd/Phase1SmokeTest.cs"] = (1, "042"),

        // Reason: CreateAuthenticatedTenantClient() registers the test authentication scheme with a derived host per call (P2/P4).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Eval/PredictMatterCostEvalHarnessTests.cs"] = (1, "042"),

        // Reason: the test turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/AssignTaskNotifierRegistrationTests.cs"] = (1, "051"),

        // Reason: the test turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/BillingDecisionRecorderRegistrationTests.cs"] = (1, "051"),

        // Reason: Validating() turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/EmailDocumentCreateShareeMirrorRegistrationTests.cs"] = (1, "051"),

        // Reason: the test turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/GateDecisionRecordSharingRegistrationTests.cs"] = (1, "051"),

        // Reason: Validating() turns on ValidateScopes with a derived host to prove the DI graph (start-up validation; FR-07).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DI/RefileWriterReconcilerRegistrationTests.cs"] = (1, "051"),

        // Reason: the tests prove a factory derived with WithWebHostBuilder marks finalization in the host that saved; the derived
        // host is the subject under test (likely keeps its own host under FR-05).
        // Citation: ADR-038 Amendment A1; spec FR-12.
        ["tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OfficeVersionSaveFactoryTests.cs"] = (2, "014"),

    };

    /// <summary>One <c>WithWebHostBuilder</c> call: its 1-based line, the member it is in, and whether it runs per test.</summary>
    internal sealed record Site(int Line, string Member, bool PerTest);

    private static string Key(string file) => SourceScan.Relative(file).Replace('\\', '/');

    private static bool InScope(string key) => ScannedRoots.Any(root => key.StartsWith(root, StringComparison.Ordinal));

    private static SyntaxNode Parse(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();

    /// <summary>
    /// A type named as the argument of <c>IClassFixture&lt;T&gt;</c> or <c>ICollectionFixture&lt;T&gt;</c>, as name segments.
    /// <paramref name="Resolved"/>: the name was found among the types its own file declares, and <paramref name="Path"/> is that
    /// type's full nested path (matched exactly); otherwise <paramref name="Path"/> is the name as written (matched as a suffix).
    /// </summary>
    internal sealed record FixtureType(string[] Path, bool Resolved)
    {
        public override string ToString() => $"{string.Join('.', Path)}{(Resolved ? "" : " (unresolved)")}";
    }

    /// <summary>
    /// The fixture types named as the type argument of <c>IClassFixture&lt;T&gt;</c> or <c>ICollectionFixture&lt;T&gt;</c> in the
    /// given sources. A name is resolved, as the compiler would, against the types declared in its own file: the nested types of
    /// each enclosing type from the inside out, then the file's top-level types. So <c>IClassFixture&lt;Fixture&gt;</c> inside
    /// <c>ExternalDeleteOwnTests</c> gives [ExternalDeleteOwnTests, Fixture], not a bare <c>Fixture</c> that every nested
    /// <c>Fixture</c> of every other file would match. A name declared in no type of its file (a fixture in a file of its own, or
    /// namespace-qualified) stays as written.
    /// </summary>
    internal static IReadOnlyList<FixtureType> FixtureTypes(IEnumerable<string> sources) =>
        sources
            .Where(s => s.Contains("ClassFixture<", StringComparison.Ordinal) || s.Contains("CollectionFixture<", StringComparison.Ordinal))
            .SelectMany(s => Parse(s).DescendantNodes().OfType<GenericNameSyntax>())
            .Where(g => g.Identifier.ValueText is "IClassFixture" or "ICollectionFixture" && g.TypeArgumentList.Arguments.Count == 1)
            .Select(g => Resolve(g, Segments(g.TypeArgumentList.Arguments[0])))
            .Where(f => f.Path.Length > 0)
            .ToList();

    /// <summary>Resolves the first segment of a fixture argument against the types declared in the argument's own file.</summary>
    private static FixtureType Resolve(SyntaxNode at, string[] segments)
    {
        if (segments.Length == 0)
        {
            return new FixtureType(segments, Resolved: false);
        }

        // Nested types of each enclosing type, innermost first (a base list sees the nested types of its own class).
        foreach (var enclosing in at.Ancestors().OfType<BaseTypeDeclarationSyntax>())
        {
            if (enclosing is TypeDeclarationSyntax type
                && type.Members.OfType<BaseTypeDeclarationSyntax>().Any(m => m.Identifier.ValueText == segments[0]))
            {
                return new FixtureType([.. TypePath(enclosing), .. segments], Resolved: true);
            }
        }

        // Then the file's top-level types.
        var topLevel = at.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<BaseTypeDeclarationSyntax>();
        return topLevel.Any(t => t.Identifier.ValueText == segments[0])
            ? new FixtureType(segments, Resolved: true)
            : new FixtureType(segments, Resolved: false);
    }

    /// <summary>The nested type path of a declaration (outermost first, no namespace), as <see cref="Classify"/> computes it.</summary>
    private static List<string> TypePath(SyntaxNode node) =>
        node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText).ToList();

    private static string[] Segments(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax q => [.. Segments(q.Left), .. Segments(q.Right)],
        AliasQualifiedNameSyntax a => Segments(a.Name),
        SimpleNameSyntax n => [n.Identifier.ValueText],
        _ => [],
    };

    /// <summary>Whether one path is a suffix of the other (a fixture named <c>Host</c> inside its outer class, or fully qualified).</summary>
    private static bool SamePath(IReadOnlyList<string> typePath, IReadOnlyList<string> fixture)
    {
        var n = Math.Min(typePath.Count, fixture.Count);
        for (var i = 1; i <= n; i++)
        {
            if (!string.Equals(typePath[^i], fixture[^i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return n > 0;
    }

    /// <summary>Every <c>WithWebHostBuilder</c> call in the source, classified as per-test or fixture construction.</summary>
    internal static IReadOnlyList<Site> Sites(string source, IReadOnlyList<FixtureType> fixtureTypes)
    {
        if (!source.Contains(MethodName, StringComparison.Ordinal))
        {
            return [];
        }

        var root = Parse(source);
        return root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(call => CalledName(call.Expression) == MethodName)
            .Select(call => Classify(call, fixtureTypes))
            .ToList();
    }

    private static string? CalledName(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax b => b.Name.Identifier.ValueText,
        SimpleNameSyntax s => s.Identifier.ValueText,
        _ => null,
    };

    private static Site Classify(InvocationExpressionSyntax call, IReadOnlyList<FixtureType> fixtureTypes)
    {
        var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var member = call.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not BaseNamespaceDeclarationSyntax);
        if (member is null)
        {
            return new Site(line, "(top level)", PerTest: true);
        }

        var between = call.Ancestors().TakeWhile(a => a != member).ToList();
        var deferred = between.Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
        var cached = between.OfType<AssignmentExpressionSyntax>()
            .Any(a => a.IsKind(SyntaxKind.CoalesceAssignmentExpression) && a.Right.Span.Contains(call.Span));
        var isStatic = member.Modifiers.Any(SyntaxKind.StaticKeyword);
        var typePath = TypePath(call);
        var isFixtureType = typePath.Count > 0
            && fixtureTypes.Any(f => f.Resolved ? typePath.SequenceEqual(f.Path, StringComparer.Ordinal) : SamePath(typePath, f.Path));
        var name = MemberName(member);

        var construction = !deferred && (
            (isStatic && (member is FieldDeclarationSyntax or ConstructorDeclarationSyntax || cached))
            || (isFixtureType && (member is ConstructorDeclarationSyntax or FieldDeclarationSyntax or BaseTypeDeclarationSyntax
                || member is MethodDeclarationSyntax { Identifier.ValueText: "InitializeAsync" }
                || cached)));

        return new Site(line, $"{string.Join('.', typePath)}.{name}", PerTest: !construction);
    }

    private static string MemberName(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax m => m.Identifier.ValueText,
        ConstructorDeclarationSyntax => ".ctor",
        PropertyDeclarationSyntax p => p.Identifier.ValueText,
        BaseFieldDeclarationSyntax f => string.Join(",", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
        BaseTypeDeclarationSyntax => "(primary constructor)",
        _ => member.Kind().ToString(),
    };

    /// <summary>
    /// The ratchet's verdict: per file, the per-test sites found against the baseline. Empty when every per-test site is listed and
    /// no entry is stale.
    /// </summary>
    internal static List<string> Problems(
        IReadOnlyDictionary<string, IReadOnlyList<Site>> perTestSites,
        IReadOnlyDictionary<string, (int Sites, string Owner)> baseline)
    {
        var problems = new List<string>();
        foreach (var (file, sites) in perTestSites.Where(x => x.Value.Count > 0).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var where = string.Join(", ", sites.Select(s => $"line {s.Line} ({s.Member})"));
            if (!baseline.TryGetValue(file, out var entry))
            {
                problems.Add($"{file}: {where}: WithWebHostBuilder in a test method or per-test helper starts a new BFF host per test. "
                    + "Take the variation through the class fixture's per-test state (SharedHostTest<TFixture>, Slot<T>; "
                    + "projects/bff-test-host-sharing-r1/notes/conversion-procedure.md section 2) instead (FR-12).");
            }
            else if (sites.Count > entry.Sites)
            {
                problems.Add($"{file} (task {entry.Owner}): {sites.Count} per-test WithWebHostBuilder sites, the baseline allows "
                    + $"{entry.Sites} ({where}): a new per-test host. Use the class fixture instead; never raise the count (FR-12).");
            }
            else if (sites.Count < entry.Sites)
            {
                problems.Add($"{file} (task {entry.Owner}): the baseline lists {entry.Sites} per-test WithWebHostBuilder sites but the "
                    + $"file has {sites.Count}; the baseline is stale: set the count to {sites.Count}, or remove the entry when none is left.");
            }
        }

        foreach (var (file, entry) in baseline.Where(e => !perTestSites.TryGetValue(e.Key, out var s) || s.Count == 0))
        {
            problems.Add($"{file} (task {entry.Owner}): in the baseline but has no per-test WithWebHostBuilder site (or no longer "
                + "exists); remove the entry (its comment lines and entry line, not the blank line after it).");
        }

        return problems;
    }

    [Fact(DisplayName = "FR-12: every WithWebHostBuilder in a test method or per-test helper is in the baseline, and no baseline entry is stale")]
    public void EveryPerTestWithWebHostBuilder_IsInTheBaseline_AndNoEntryIsStale()
    {
        foreach (var root in ScannedRoots)
        {
            var dir = Path.Combine(SourceScan.RepoRoot, root.TrimEnd('/'));
            Assert.True(Directory.Exists(dir), $"{root} was not found; the scan would be vacuous for it.");
        }

        var files = SourceScan.TestSourceFiles().Where(f => InScope(Key(f))).ToList();
        Assert.True(files.Count > 1000, $"Only {files.Count} source files were found in the scanned folders; the guard would be vacuous.");

        var texts = files.ToDictionary(Key, SourceScan.ReadText, StringComparer.Ordinal);
        var fixtures = FixtureTypes(texts.Values);
        Assert.True(fixtures.Count >= 50, $"Only {fixtures.Count} IClassFixture/ICollectionFixture type arguments were found; the classifier would be vacuous.");

        var perTest = texts.ToDictionary(
            t => t.Key,
            t => (IReadOnlyList<Site>)Sites(t.Value, fixtures).Where(s => s.PerTest).ToList(),
            StringComparer.Ordinal);

        var problems = Problems(perTest, Baseline);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private const string PlantedFixture = """
        namespace Planted;
        public sealed class PlantedHost : PlantedFactoryBase
        {
            public WebApplicationFactory<Program> Derived { get; }
            public PlantedHost() { Derived = new CustomWebAppFactory().WithWebHostBuilder(b => b.UseSetting("X", "1")); }
        }
        public sealed class PlantedHostUser : IClassFixture<PlantedHost> { }
        """;

    [Theory(DisplayName = "FR-12: the ratchet fires on a planted test method and on planted per-test helpers (must-fire control)")]
    [InlineData("test method", """
        public sealed class PlantedTests : IClassFixture<PlantedHost>
        {
            private readonly PlantedHost _fixture;
            public PlantedTests(PlantedHost fixture) => _fixture = fixture;
            [Fact]
            public void Planted()
            {
                using var factory = _fixture.WithWebHostBuilder(b => b.ConfigureTestServices(s => { }));
            }
        }
        """)]
    [InlineData("expression-bodied helper", """
        public sealed class PlantedTests : IClassFixture<PlantedHost>
        {
            private readonly PlantedHost _fixture;
            public PlantedTests(PlantedHost fixture) => _fixture = fixture;
            private HttpClient ClientFor(bool tid) => _fixture.WithWebHostBuilder(b => b.UseSetting("tid", tid.ToString())).CreateClient();
            [Fact]
            public void Planted() => ClientFor(true).Dispose();
        }
        """)]
    [InlineData("factory method called per test", """
        public sealed class PlantedHost2 : PlantedFactoryBase
        {
            public HttpClient CreateClientWithTid(bool includeTid)
            {
                var factory = this?.WithWebHostBuilder(b => b.UseSetting("tid", includeTid.ToString()));
                return factory!.CreateClient();
            }
        }
        public sealed class PlantedTests : IClassFixture<PlantedHost2> { }
        """)]
    [InlineData("nested Host built with new in each test", """
        public sealed class PlantedTests
        {
            private sealed class Host : IDisposable
            {
                private readonly WebApplicationFactory<Program> _factory;
                public Host() { _factory = new CustomWebAppFactory().WithWebHostBuilder(b => { }); }
                public void Dispose() => _factory.Dispose();
            }
            [Fact]
            public void Planted() { using var host = new Host(); }
        }
        """)]
    [InlineData("deferred call in a fixture constructor", """
        public sealed class PlantedHost3 : IDisposable
        {
            private readonly Func<WebApplicationFactory<Program>> _perCall;
            public PlantedHost3() { _perCall = () => new CustomWebAppFactory().WithWebHostBuilder(b => { }); }
            public void Dispose() { }
        }
        public sealed class PlantedTests : IClassFixture<PlantedHost3> { }
        """)]
    public void TheRatchet_FiresOnAPlantedPerTestSite(string shape, string planted)
    {
        var source = PlantedFixture + Environment.NewLine + planted;
        var fixtures = FixtureTypes([source]);
        var sites = Sites(source, fixtures);

        var perTest = sites.Where(s => s.PerTest).ToList();
        Assert.True(perTest.Count == 1, $"{shape}: expected one per-test site, found {perTest.Count} ({string.Join(", ", sites)})");

        var problems = Problems(
            new Dictionary<string, IReadOnlyList<Site>> { ["tests/unit/Sprk.Bff.Api.Tests/Planted.cs"] = perTest },
            new Dictionary<string, (int Sites, string Owner)>());
        Assert.Contains(problems, p => p.Contains("starts a new BFF host per test", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "FR-12: the ratchet stays quiet on class- and collection-fixture construction (must-not-fire control)")]
    [InlineData("class fixture constructor", 1, "")]
    [InlineData("collection fixture InitializeAsync", 2, """
        public sealed class PlantedCollectionHost : IAsyncLifetime
        {
            public WebApplicationFactory<Program> Factory { get; private set; } = null!;
            public Task InitializeAsync() { Factory = new CustomWebAppFactory().WithWebHostBuilder(b => { }); return Task.CompletedTask; }
            public Task DisposeAsync() => Task.CompletedTask;
        }
        [CollectionDefinition("planted")]
        public sealed class PlantedCollection : ICollectionFixture<PlantedCollectionHost> { }
        """)]
    [InlineData("lazy ??= property of a class fixture", 2, """
        public sealed class PlantedLazyHost : IDisposable
        {
            private readonly WebApplicationFactory<Program> _base = new CustomWebAppFactory();
            private WebApplicationFactory<Program>? _factory;
            private WebApplicationFactory<Program> Factory => _factory ??= _base.WithWebHostBuilder(b => { });
            public void Dispose() { }
        }
        public sealed class PlantedLazyTests : IClassFixture<PlantedLazyHost> { }
        """)]
    [InlineData("static field initialiser", 2, """
        public sealed class PlantedStaticTests
        {
            private static readonly WebApplicationFactory<Program> Shared = new CustomWebAppFactory().WithWebHostBuilder(b => { });
        }
        """)]
    [InlineData("comment and string literal", 1, """
        public sealed class PlantedTextTests
        {
            // using var factory = _fixture.WithWebHostBuilder(b => { });
            private const string Text = "_fixture.WithWebHostBuilder(b => { })";
        }
        """)]
    public void TheRatchet_StaysQuiet_OnFixtureConstruction(string shape, int calls, string planted)
    {
        var source = PlantedFixture + Environment.NewLine + planted;
        var fixtures = FixtureTypes([source]);
        var sites = Sites(source, fixtures);

        Assert.True(sites.Count == calls, $"{shape}: expected {calls} WithWebHostBuilder calls to be seen, found {sites.Count}; the control would be vacuous.");
        var perTest = sites.Where(s => s.PerTest).ToList();
        Assert.True(perTest.Count == 0, $"{shape}: expected no per-test site, found {string.Join(", ", perTest)}");
        Assert.Empty(Problems(
            new Dictionary<string, IReadOnlyList<Site>> { ["tests/unit/Sprk.Bff.Api.Tests/Planted.cs"] = perTest },
            new Dictionary<string, (int Sites, string Owner)>()));
    }

    // Two planted files (task 008 fix round 1): A names its nested Fixture unqualified (ExternalDeleteOwnTests shape); B has a
    // nested Fixture of the same name that each test builds with new. Matched by the bare name, A's argument made B's constructor
    // look like fixture construction and hid B's per-test host.
    private const string FileAWithUnqualifiedFixture = """
        namespace PlantedA;
        public sealed class OwnerTests
        {
            public sealed class Fixture : PlantedFactoryBase
            {
                public WebApplicationFactory<Program> Derived { get; }
                public Fixture() { Derived = new CustomWebAppFactory().WithWebHostBuilder(b => { }); }
            }
            public sealed class InterimRule : IClassFixture<Fixture> { }
        }
        """;

    private const string FileBWithPerTestFixture = """
        namespace PlantedB;
        public sealed class OtherTests
        {
            public sealed class Fixture : IDisposable
            {
                private readonly WebApplicationFactory<Program> _factory;
                public Fixture() { _factory = new CustomWebAppFactory().WithWebHostBuilder(b => { }); }
                public void Dispose() => _factory.Dispose();
            }
            [Fact]
            public void Planted() { using var fixture = new Fixture(); }
        }
        """;

    [Fact(DisplayName = "FR-12: an unqualified IClassFixture<Fixture> is resolved in its own file and does not hide a per-test new Fixture() in another file (must-fire and must-not-fire control)")]
    public void AnUnqualifiedFixtureArgument_IsResolvedInItsOwnFile()
    {
        var fixtures = FixtureTypes([FileAWithUnqualifiedFixture, FileBWithPerTestFixture]);

        // Must fire: B's Fixture is built per test.
        var b = Assert.Single(Sites(FileBWithPerTestFixture, fixtures));
        Assert.True(b.PerTest, $"file B: {b} was taken for fixture construction; fixture types: {string.Join(", ", fixtures)}");

        // Must not fire: A's own Fixture is a class fixture.
        var a = Assert.Single(Sites(FileAWithUnqualifiedFixture, fixtures));
        Assert.False(a.PerTest, $"file A: {a} was taken for a per-test site; fixture types: {string.Join(", ", fixtures)}");
        Assert.Contains(fixtures, f => f.Resolved && f.Path.SequenceEqual(["OwnerTests", "Fixture"], StringComparer.Ordinal));
    }

    [Fact(DisplayName = "FR-12: a baseline-listed site passes, and one more site in the same file fails (must-not-fire and must-fire control)")]
    public void ABaselineSite_Passes_AndOneMoreSiteInTheFile_Fails()
    {
        const string file = "tests/unit/Sprk.Bff.Api.Tests/Planted.cs";
        var baseline = new Dictionary<string, (int Sites, string Owner)> { [file] = (1, "042") };

        Assert.Empty(Problems(new Dictionary<string, IReadOnlyList<Site>> { [file] = [new Site(10, "PlantedTests.Planted", true)] }, baseline));

        var two = Problems(new Dictionary<string, IReadOnlyList<Site>>
        {
            [file] = [new Site(10, "PlantedTests.Planted", true), new Site(20, "PlantedTests.Another", true)],
        }, baseline);
        Assert.Contains(two, p => p.Contains("a new per-test host", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "FR-12: a baseline entry whose file has fewer sites than listed, or none, fails with 'remove the entry' (stale-entry control)")]
    public void AStaleBaselineEntry_Fails()
    {
        const string file = "tests/unit/Sprk.Bff.Api.Tests/Planted.cs";
        var baseline = new Dictionary<string, (int Sites, string Owner)> { [file] = (2, "042") };

        var fewer = Problems(new Dictionary<string, IReadOnlyList<Site>> { [file] = [new Site(10, "PlantedTests.Planted", true)] }, baseline);
        Assert.Contains(fewer, p => p.StartsWith(file, StringComparison.Ordinal) && p.Contains("remove the entry", StringComparison.Ordinal));

        var none = Problems(new Dictionary<string, IReadOnlyList<Site>>(), baseline);
        Assert.Contains(none, p => p.StartsWith(file, StringComparison.Ordinal) && p.Contains("remove the entry", StringComparison.Ordinal));
    }

    private static readonly Regex EntryLine = new(
        @"^\s*\[""(?<path>[^""]+)""\] = \((?<sites>\d+), ""(?<owner>\d{3})""\),\s*$", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "FR-12: every baseline entry is sorted by path, has a reason above it, an owning task 010-051 and a blank line after it (layout control)")]
    public void TheBaselineLayout_LetsParallelConversionsRemoveEntriesWithoutConflicts()
    {
        var self = Path.Combine(SourceScan.RepoRoot, "tests", "Spaarke.ArchTests", "WithWebHostBuilderRatchetTests.cs");
        Assert.True(File.Exists(self), $"{self} was not found; the layout control would be vacuous.");
        var lines = SourceScan.ReadLines(self);

        var start = Array.FindIndex(lines, l => l.Contains("Dictionary<string, (int Sites, string Owner)> Baseline = new(", StringComparison.Ordinal));
        Assert.True(start >= 0, "the Baseline declaration was not found");
        var end = Array.FindIndex(lines, start, l => l.Trim() == "};");
        Assert.True(end > start, "the end of the Baseline initialiser was not found");

        var problems = new List<string>();
        var paths = new List<string>();
        for (var i = start + 2; i < end; i++)
        {
            var match = EntryLine.Match(lines[i]);
            if (!match.Success)
            {
                if (lines[i].Trim().Length > 0 && !lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    problems.Add($"line {i + 1}: not an entry, a comment or a blank line: {lines[i].Trim()}");
                }

                continue;
            }

            var path = match.Groups["path"].Value;
            paths.Add(path);

            var top = i - 1;
            while (top > start + 1 && lines[top].TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                top--;
            }

            if (top == i - 1 || !lines[top + 1].TrimStart().StartsWith("// Reason:", StringComparison.Ordinal))
            {
                problems.Add($"{path}: needs its reason comment, starting '// Reason:', directly above the entry");
            }

            if (top > start + 1 && lines[top].Trim().Length > 0)
            {
                problems.Add($"{path}: needs a blank line above its reason comment");
            }

            if (lines[i + 1].Trim().Length > 0)
            {
                problems.Add($"{path}: needs a blank line after the entry");
            }

            var owner = int.Parse(match.Groups["owner"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (owner is < 10 or > 51)
            {
                problems.Add($"{path}: owner {match.Groups["owner"].Value} is not a conversion task (010-051)");
            }

            if (!Baseline.TryGetValue(path, out var entry) || entry.Sites.ToString(System.Globalization.CultureInfo.InvariantCulture) != match.Groups["sites"].Value)
            {
                problems.Add($"{path}: the parsed entry does not match the Baseline dictionary");
            }
        }

        if (!paths.SequenceEqual(paths.Order(StringComparer.Ordinal)))
        {
            problems.Add("the entries are not sorted by path (ordinal)");
        }

        if (paths.Count != Baseline.Count)
        {
            problems.Add($"parsed {paths.Count} entry lines but the Baseline has {Baseline.Count} entries: every entry must be on one line");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
