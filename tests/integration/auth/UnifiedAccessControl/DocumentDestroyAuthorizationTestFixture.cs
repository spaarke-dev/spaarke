using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Azure.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Tests.Integration.Workspace;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// Test host for the two document DESTROY routes gated by task 022 (findings C2 and C3), with the
/// access data source substituted so the caller's rights can be STATED, and both destroy paths
/// substituted so a test can assert the destroy did not happen.
/// </summary>
/// <remarks>
/// <para><b>Why the rights must be substitutable.</b> Offline, <c>DataverseAccessDataSource</c> fails
/// closed, so every caller is denied before AND after the gate exists — the vacuity trap this project
/// has hit repeatedly. Rights ride on the bearer token (<c>Bearer rights=ReadAccess,DeleteAccess</c>),
/// the same convention as <see cref="OfficeSaveTestFixture"/> and <c>DelegationRuleTestFixture</c>, and
/// for the same reason: the fixture stays immutable across a test class while the double remains a
/// function of the credential, as the production type is.</para>
///
/// <para><b>Why the destroy paths must be substitutable.</b> Task 009's lesson, applied here: a 403
/// assertion alone would pass even if the destroy had already been issued. The load-bearing assertions
/// in this class are <see cref="DeletedDocumentIds"/> and <see cref="DeletedDataverseDocumentIds"/> —
/// the status code is corroboration. Both destroy paths are also genuinely destructive (C2 removes the
/// SPE file as well as the row), so an unsubstituted "allowed" case could not be written at all.</para>
///
/// <para><b>Not sealed</b> — same reason as <c>ExternalCollaborationTestFixture</c>: a later task
/// covering the H2/H3 mutate routes on these same groups will want to extend this rather than fork it.</para>
/// </remarks>
public class DocumentDestroyAuthorizationTestFixture : WorkspaceTestFixture
{
    /// <summary>Every document id that reached <c>DocumentCheckoutService.DeleteAsync</c> (C2's path).</summary>
    public ConcurrentBag<Guid> DeletedDocumentIds { get; } = new();

    /// <summary>Every document id that reached <c>IDocumentDataverseService.DeleteDocumentAsync</c> (C3's path).</summary>
    public ConcurrentBag<string> DeletedDataverseDocumentIds { get; } = new();

    /// <summary>Every document id that reached <c>IDocumentDataverseService.UpdateDocumentAsync</c> (H2's PUT).</summary>
    public ConcurrentBag<string> UpdatedDataverseDocumentIds { get; } = new();

    /// <summary>
    /// #2143: called with every <c>UpdateDocumentAsync</c> after it is recorded — a derived fixture lands the update on its
    /// own rows (the ownership resolver reads the row after the change). Null: recorded only.
    /// </summary>
    public Action<string, UpdateDocumentRequest>? OnDocumentUpdated { get; set; }

    /// <summary>Every SPE item id whose BYTES were fetched (C1's bulk-download path).</summary>
    public ConcurrentBag<string> DownloadedItemIds { get; } = new();

    /// <summary>
    /// Task 188 slice D: how many child documents (<c>sprk_parentdocument</c>) a document id has. Both destroy paths read
    /// it: C2's double answers <see cref="HasChildDocumentsDeleteResult"/> and C3's parent query returns that many rows.
    /// Absent = none.
    /// </summary>
    public ConcurrentDictionary<Guid, int> ChildDocumentCounts { get; } = new();

    /// <summary>
    /// Task 188 slice D (security pass 2): document ids whose ROW delete Dataverse refuses with this SDK fault code, as if a
    /// child appeared after the count (<c>0x80040227</c> CannotDeleteDueToAssociation). C3's double throws it from
    /// <c>DeleteDocumentAsync</c>; C2's double answers <see cref="HasChildDocumentsDeleteResult"/> with the file gone
    /// for <c>0x80040227</c>. Absent = the delete succeeds.
    /// </summary>
    public ConcurrentDictionary<Guid, int> RowDeleteFaultCodes { get; } = new();

    /// <summary>
    /// ebilling-r1 task 094 (ontology-r1 088 gate F1): how many Stored Files name a document id as their source
    /// (<c>sprk_sourcedocument</c>, Delete = Restrict). C3's route counts them app-only through <see cref="IGenericEntityService"/>;
    /// this fixture answers that one query from here. Absent = none.
    /// </summary>
    public ConcurrentDictionary<Guid, int> StoredFileCopyCounts { get; } = new();

    /// <summary>
    /// R3 ISS-004 (#1650): document ids whose SPE FILE delete is not done, so C2's double answers
    /// <see cref="FileNotDeletedDeleteResult"/> (the row kept) with this HTTP status: 503
    /// (<see cref="DocumentCheckoutService.FileNotDeletedCode"/>, a Graph fault) or 409 (the pointer check refused).
    /// Absent = the file delete succeeds.
    /// </summary>
    public ConcurrentDictionary<Guid, int> FileNotDeletedStatuses { get; } = new();

    /// <summary>
    /// #2271 (spaarke-SPA-external-access-platform-r4 task 002): document ids that are checked out, so C2's double answers
    /// <see cref="CheckedOutDeleteResult"/> with this lock (the real service refuses before deleting anything). Absent = not
    /// checked out.
    /// </summary>
    public ConcurrentDictionary<Guid, DocumentLockedError> CheckedOutLocks { get; } = new();

    /// <summary>
    /// A document id for which the access check THROWS. ADR-003 requires an errored check to deny;
    /// this is the only way a test can reach that catch block.
    /// </summary>
    public const string ThrowingDocumentId = "dead0000-0000-0000-0000-00000000dead";

    /// <summary>
    /// Clears both recorders. A shared <c>IClassFixture</c> gives ONE instance per class, so a
    /// <c>ConcurrentBag</c> accumulates across every test in it — a "destroyed nothing" assertion
    /// would then fail on another test's residue, or worse, pass on it. Call from the test-class
    /// constructor (the trap recorded in <c>ProvisionProjectTestFixture</c>).
    /// </summary>
    public void Reset()
    {
        DeletedDocumentIds.Clear();
        DeletedDataverseDocumentIds.Clear();
        UpdatedDataverseDocumentIds.Clear();
        DownloadedItemIds.Clear();
        ChildDocumentCounts.Clear();
        RowDeleteFaultCodes.Clear();
        FileNotDeletedStatuses.Clear();
        StoredFileCopyCounts.Clear();
        CheckedOutLocks.Clear();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            // A tenant-bearing auth scheme. WorkspaceTestFixture's FakeAuthHandler emits oid,
            // NameIdentifier, name and roles but NO "tid" — so every route behind a tenant check
            // (BulkDownloadAuthorizationFilter, SemanticSearchAuthorizationFilter) answers 401 under
            // that fixture regardless of the code under test. That is very likely WHY bulk-download
            // had zero test coverage before task 022: it was unreachable from the shared fixture.
            //
            // Overriding the scheme here rather than adding "tid" to the shared FakeAuthHandler is
            // deliberate: that handler backs a large number of tests, and widening the claims it
            // issues could quietly make a route reachable in some other suite that was asserting the
            // 401. Zero blast radius beats one fewer class.
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = TenantBearingFakeAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TenantBearingFakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, TenantBearingFakeAuthHandler>(
                TenantBearingFakeAuthHandler.SchemeName, _ => { });

            // Rights stated by the caller's token. Registered SCOPED to mirror production — the
            // task-008 constraint on task 032 records why that matters for the real type
            // (DataverseAccessDataSource mutates DefaultRequestHeaders, so a singleton would bleed
            // one caller's OBO token into another's request).
            services.RemoveAll<IAccessDataSource>();
            services.AddScoped<IAccessDataSource, TokenStatedAccessDataSource>();

            // C2's destroy path.
            services.RemoveAll<DocumentCheckoutService>();
            services.AddSingleton<DocumentCheckoutService>(sp => new RecordingCheckoutService(
                new HttpClient(),
                sp.GetRequiredService<SpeFileStore>(),
                sp.GetRequiredService<IConfiguration>(),
                sp.GetRequiredService<TokenCredential>(),
                NullLogger<DocumentCheckoutService>.Instance,
                DeletedDocumentIds,
                ChildDocumentCounts,
                RowDeleteFaultCodes,
                FileNotDeletedStatuses,
                CheckedOutLocks));

            // C3's Stored File copy count (task 094): the base fixture's IDataverseService mock answers every QueryExpression with
            // three matters, so the sprk_storedfiles query is answered from StoredFileCopyCounts; every other call goes to it as before.
            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton<IGenericEntityService>(sp => StoredFileCopyAnswering.Over(
                sp.GetRequiredService<IDataverseService>(), StoredFileCopyCounts));

            // C3's destroy path.
            services.RemoveAll<IDocumentDataverseService>();
            services.AddSingleton<IDocumentDataverseService>(
                new RecordingDocumentDataverseService(
                    DeletedDataverseDocumentIds, UpdatedDataverseDocumentIds, ChildDocumentCounts, RowDeleteFaultCodes,
                    (id, request) => OnDocumentUpdated?.Invoke(id, request)));

            // C1's byte source. Substituted so a bulk-download test can assert WHICH documents' bytes
            // reached the zip — the only assertion that actually distinguishes "excluded by
            // authorization" from "included but the download happened to fail offline".
            services.RemoveAll<SpeFileStore>();
            services.AddSingleton<SpeFileStore>(sp => new StubSpeFileStore(sp, DownloadedItemIds));

            // The download routes verify a row's pointer before following it app-only (unified-access-control-r2
            // task 166 r1). Every document here points into "drive-{id}", a business-unit container of this test
            // environment, so these tests stay about the per-document AUTHORIZATION decision.
            services.RemoveAll<RecordContainerResolver>();
            services.AddScoped(_ => TestRecordContainerResolver.ForBusinessUnitContainers(
                c => c.StartsWith("drive-", StringComparison.Ordinal)));
        });
    }

    /// <summary>
    /// An authenticated caller holding exactly <paramref name="dataverseRights"/> on every document,
    /// stated in Dataverse's own wire vocabulary (e.g. <c>"ReadAccess,DeleteAccess"</c>).
    /// </summary>
    public HttpClient CreateClientWithRights(string dataverseRights)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", $"rights={dataverseRights}");
        return client;
    }

    /// <summary>
    /// <see cref="IGenericEntityService"/> over the base fixture's: a <c>sprk_storedfiles</c> QueryExpression filtered on one
    /// <c>sprk_sourcedocument</c> answers that many rows from the counts; every other call is forwarded unchanged.
    /// </summary>
    public class StoredFileCopyAnswering : System.Reflection.DispatchProxy
    {
        private IGenericEntityService _inner = null!;
        private ConcurrentDictionary<Guid, int> _counts = null!;

        public static IGenericEntityService Over(IGenericEntityService inner, ConcurrentDictionary<Guid, int> counts)
        {
            var proxy = Create<IGenericEntityService, StoredFileCopyAnswering>();
            var self = (StoredFileCopyAnswering)(object)proxy;
            self._inner = inner;
            self._counts = counts;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IGenericEntityService.RetrieveMultipleAsync)
                && args![0] is Microsoft.Xrm.Sdk.Query.QueryExpression { EntityName: "sprk_storedfiles" or "sprk_storedfile" } query)
            {
                var source = query.Criteria.Conditions
                    .Where(c => c.AttributeName == "sprk_sourcedocument")
                    .Select(c => c.Values.Single())
                    .OfType<Guid>()
                    .Single();
                var rows = Enumerable.Range(0, _counts.TryGetValue(source, out var n) ? n : 0)
                    .Select(_ => new Microsoft.Xrm.Sdk.Entity(query.EntityName, Guid.NewGuid()))
                    .ToList();
                return Task.FromResult(new Microsoft.Xrm.Sdk.EntityCollection(rows));
            }

            try
            {
                return targetMethod.Invoke(_inner, args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// Returns deterministic bytes for any SPE pointer and records which item ids were fetched, so a
    /// bulk-download test can assert which documents' bytes actually entered the archive.
    /// </summary>
    private sealed class StubSpeFileStore : SpeFileStore
    {
        private readonly ConcurrentBag<string> _downloaded;

        public StubSpeFileStore(IServiceProvider sp, ConcurrentBag<string> downloaded)
            : base(sp.GetRequiredService<ContainerOperations>(),
                   sp.GetRequiredService<DriveItemOperations>(),
                   sp.GetRequiredService<UploadSessionManager>(),
                   sp.GetRequiredService<UserOperations>())
        {
            _downloaded = downloaded;
        }

        public override Task<Stream?> DownloadFileAsync(
            string driveId, string itemId, CancellationToken ct = default)
        {
            _downloaded.Add(itemId);
            return Task.FromResult<Stream?>(
                new MemoryStream(Encoding.UTF8.GetBytes($"bytes-for-{itemId}")));
        }
    }

    /// <summary>
    /// Same identity as <c>WorkspaceTestFixture</c>'s handler, plus the <c>tid</c> claim that
    /// tenant-checking filters require. No Authorization header still fails authentication, so the
    /// 401 cases stay testable.
    /// </summary>
    internal sealed class TenantBearingFakeAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "TenantBearingFakeAuth";

        /// <summary>
        /// The claim type .NET rewrites <c>oid</c> to when inbound claim-type mapping is enabled — which
        /// is the default and what this app runs. Production principals carry THIS, not the short form.
        /// </summary>
        private const string OidSchemaClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

        /// <summary>
        /// Stands in for Entra's <c>sub</c>: pairwise per (user, application), base64url-shaped, and
        /// joining to nothing outside this app. Deliberately UNLIKE
        /// <see cref="WorkspaceTestConstants.TestUserId"/> — if the two were equal, a filter resolving
        /// the wrong claim would still get the right answer and no test could see it. That is exactly
        /// how a deny-everyone outage passed 11,186 tests.
        /// </summary>
        private const string PairwiseSubject = "d12L59FRq8kZ0m2Xr7bTn4wPqLzYhVcJ8sNdEuRkjg";
        public const string TenantId = "00000000-0000-0000-0000-0000000000t1";

        public TenantBearingFakeAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("Authorization"))
                return Task.FromResult(AuthenticateResult.Fail("No Authorization header"));

            var authHeader = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(authHeader))
                return Task.FromResult(AuthenticateResult.Fail("Empty Authorization header"));

            // ⚠️ REWRITTEN 2026-08-27. This previously issued `oid` and ClaimTypes.NameIdentifier as
            // the SAME constant (WorkspaceTestConstants.TestUserId), and issued `oid` in its SHORT form.
            // Both were wrong, and together they made every auth test in this fixture's blast radius
            // structurally unable to distinguish correct caller resolution from broken:
            //
            //   1. IDENTICAL VALUES — reading `oid` or `sub` returned the same string, so a filter that
            //      resolved the WRONG claim still got the right answer and the test passed.
            //   2. SHORT `oid` — this app runs with inbound claim-type mapping ON (the default), so .NET
            //      renames `oid` to the schema URI below and `sub` to ClaimTypes.NameIdentifier. The
            //      short form therefore DOES NOT EXIST in production. A fixture that supplies it lets
            //      `FindFirst("oid")` succeed in tests while returning null in production.
            //
            // Together those hid a real deny-everyone outage: SemanticSearchAuthorizationFilter and
            // RecordSearchAuthorizationFilter both read `FindFirst("oid") ?? FindFirst(NameIdentifier)`
            // and therefore authorized on a pairwise `sub` that joins to no systemuser. The suite was
            // 11,186/0 both before and after that fix — not one test changed verdict.
            //
            // This now reproduces PRODUCTION's mapped claim shape, with DIVERGENT values so that
            // resolving the wrong claim is detectable. Do not re-collapse them, and do not re-add the
            // short form "to be safe" — CallerResolution reads both forms, so correct code needs neither
            // accommodation. See Infrastructure/Authentication/CallerResolution and PR #832.
            var claims = new[]
            {
                new Claim(OidSchemaClaim, WorkspaceTestConstants.TestUserId),
                new Claim(ClaimTypes.NameIdentifier, PairwiseSubject),
                new Claim(ClaimTypes.Name, "Test User"),
                new Claim("name", "Test User"),
                new Claim("roles", "SystemAdmin"),
                new Claim("tid", TenantId),
            };

            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    /// <summary>
    /// Reads the rights off the caller's bearer token via the SAME mapper production uses
    /// (<see cref="DataverseAccessRightsMapper"/>), so a transposition in that mapper cannot be
    /// masked by a hand-rolled test parser.
    /// </summary>
    private sealed class TokenStatedAccessDataSource : IAccessDataSource
    {
        public Task<AccessSnapshot> GetUserAccessAsync(
            string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default)
        {
            // An errored access check must DENY, never pass through (ADR-003). Without a document
            // that can actually make the check throw, the fail-closed catch in
            // BulkDownloadAuthorizationFilter is unreachable from any test — and a perturbation that
            // turns it into fail-OPEN then breaks nothing. This sentinel is what makes that
            // perturbation bite.
            if (string.Equals(resourceId, ThrowingDocumentId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Simulated access-check failure for the fail-closed test.");
            }

            var rights = userAccessToken?.StartsWith("rights=", StringComparison.Ordinal) == true
                ? userAccessToken["rights=".Length..]
                : null;

            return Task.FromResult(new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceId,
                AccessRights = DataverseAccessRightsMapper.FromAccessRightsString(rights)
            });
        }

        /// <summary>
        /// Mirrors <see cref="GetUserAccessAsync"/> for the entity-agnostic path (unified-access-control-r2
        /// task 070): the same "rights=" bearer-token convention via
        /// <see cref="DataverseAccessRightsMapper"/>, and the same <see cref="ThrowingDocumentId"/>
        /// sentinel so the fail-closed catch (ADR-003) is reachable from a record-scoped check too.
        /// </summary>
        public Task<AccessSnapshot> GetRecordAccessAsync(
            string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default)
        {
            if (string.Equals(recordId.ToString(), ThrowingDocumentId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Simulated access-check failure for the fail-closed test.");
            }

            var rights = userAccessToken?.StartsWith("rights=", StringComparison.Ordinal) == true
                ? userAccessToken["rights=".Length..]
                : null;

            return Task.FromResult(new AccessSnapshot
            {
                UserId = userId,
                ResourceId = recordId.ToString(),
                AccessRights = DataverseAccessRightsMapper.FromAccessRightsString(rights)
            });
        }
    }

    private sealed class RecordingCheckoutService : DocumentCheckoutService
    {
        private readonly ConcurrentBag<Guid> _deleted;
        private readonly ConcurrentDictionary<Guid, int> _childCounts;
        private readonly ConcurrentDictionary<Guid, int> _rowDeleteFaults;
        private readonly ConcurrentDictionary<Guid, int> _fileNotDeletedStatuses;
        private readonly ConcurrentDictionary<Guid, DocumentLockedError> _checkedOut;

        public RecordingCheckoutService(
            HttpClient httpClient,
            SpeFileStore speFileStore,
            IConfiguration configuration,
            TokenCredential credential,
            ILogger<DocumentCheckoutService> logger,
            ConcurrentBag<Guid> deleted,
            ConcurrentDictionary<Guid, int> childCounts,
            ConcurrentDictionary<Guid, int> rowDeleteFaults,
            ConcurrentDictionary<Guid, int> fileNotDeletedStatuses,
            ConcurrentDictionary<Guid, DocumentLockedError> checkedOut)
            : base(httpClient, speFileStore, configuration, credential, new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(), logger,
                // Only DeleteAsync is exercised (overridden); no preview/edit URL is minted.
                TestRecordContainerResolver.ForBusinessUnitContainers())
        {
            _deleted = deleted;
            _childCounts = childCounts;
            _rowDeleteFaults = rowDeleteFaults;
            _fileNotDeletedStatuses = fileNotDeletedStatuses;
            _checkedOut = checkedOut;
        }

        public override Task<DeleteResult> DeleteAsync(
            Guid documentId, string correlationId, CancellationToken ct = default)
        {
            // #2271: the real service refuses a checked-out document before deleting anything.
            if (_checkedOut.TryGetValue(documentId, out var locked))
                return Task.FromResult(DeleteResult.CheckedOut(locked, correlationId));

            // The real service refuses a parent BEFORE deleting anything (task 188 slice D).
            if (_childCounts.TryGetValue(documentId, out var children) && children > 0)
                return Task.FromResult<DeleteResult>(new HasChildDocumentsDeleteResult(children, correlationId));

            // ... and maps Dataverse's Restrict refusal at the row, after the file went, to the same result with no count.
            if (_rowDeleteFaults.TryGetValue(documentId, out var code)
                && code == unchecked((int)0x80040227))
                return Task.FromResult<DeleteResult>(new HasChildDocumentsDeleteResult(null, correlationId, FileGone: true));

            // R3 ISS-004: the file step did not delete the file, so the real service keeps the row (503 for a Graph fault).
            if (_fileNotDeletedStatuses.TryGetValue(documentId, out var fileStatus))
                return Task.FromResult<DeleteResult>(new FileNotDeletedDeleteResult(
                    fileStatus == 503 ? DocumentCheckoutService.FileNotDeletedCode : "document_storage_unverified",
                    fileStatus, correlationId));

            _deleted.Add(documentId);

            return Task.FromResult(DeleteResult.Success(
                new DeleteDocumentResponse(
                    Success: true,
                    Message: $"Document {documentId} deleted",
                    CorrelationId: correlationId),
                correlationId));
        }
    }

    /// <summary>
    /// Records deletes and answers <c>GetDocumentAsync</c> with a real row, so the C3 handler reaches
    /// its delete rather than short-circuiting on 404 — a 404 would make the allowed case indistinguishable
    /// from a denial.
    /// </summary>
    private sealed class RecordingDocumentDataverseService : IDocumentDataverseService
    {
        private readonly ConcurrentBag<string> _deleted;
        private readonly ConcurrentBag<string> _updated;
        private readonly ConcurrentDictionary<Guid, int> _childCounts;
        private readonly ConcurrentDictionary<Guid, int> _rowDeleteFaults;
        private readonly Action<string, UpdateDocumentRequest> _onUpdated;

        public RecordingDocumentDataverseService(
            ConcurrentBag<string> deleted, ConcurrentBag<string> updated, ConcurrentDictionary<Guid, int> childCounts,
            ConcurrentDictionary<Guid, int> rowDeleteFaults, Action<string, UpdateDocumentRequest> onUpdated)
        {
            _deleted = deleted;
            _updated = updated;
            _childCounts = childCounts;
            _rowDeleteFaults = rowDeleteFaults;
            _onUpdated = onUpdated;
        }

        // Task 188 slice D: C3 counts a document's children before its delete.
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByParentAsync(Guid parentDocumentId, CancellationToken ct = default) =>
            Task.FromResult(Enumerable.Range(0, _childCounts.TryGetValue(parentDocumentId, out var n) ? n : 0)
                .Select(_ => new DocumentEntity { Id = Guid.NewGuid().ToString(), Name = "attachment" }));

        public Task DeleteDocumentAsync(string id, CancellationToken ct = default)
        {
            // Task 188 slice D: the SDK's refusal, as ServiceClient raises it (a typed fault carrying the error code).
            if (Guid.TryParse(id, out var guid) && _rowDeleteFaults.TryGetValue(guid, out var code))
                throw new System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>(
                    new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = code, Message = "Dataverse fault (test double)" },
                    new System.ServiceModel.FaultReason("Dataverse fault (test double)"));

            _deleted.Add(id);
            return Task.CompletedTask;
        }

        public Task UpdateDocumentAsync(string id, UpdateDocumentRequest request, CancellationToken ct = default)
        {
            _updated.Add(id);
            _onUpdated(id, request);
            return Task.CompletedTask;
        }

        public Task<DocumentEntity?> GetDocumentAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<DocumentEntity?>(new DocumentEntity
            {
                Id = id,
                Name = "Test Document",
                FileName = $"{id}.pdf",
                ContainerId = Guid.NewGuid().ToString(),
                // SPE pointers are REQUIRED for bulk download to resolve a document at all — without
                // them the handler records "no file attached" and the request degrades to a total
                // failure, which looks exactly like a denial. The filename is keyed on the id so a
                // test can tell WHICH documents made it into the zip.
                GraphDriveId = $"drive-{id}",
                GraphItemId = $"item-{id}"
            });

        // Nothing else on this interface is exercised by the destroy routes. These throw rather than
        // returning defaults so a future test that strays onto an unmodelled path fails loudly instead
        // of quietly asserting against a fabricated empty answer.
        public Task<string> CreateDocumentAsync(CreateDocumentRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task UpdateDocumentFieldsAsync(string documentId, Dictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByContainerAsync(string containerId, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<DocumentAccessLevel> GetUserAccessAsync(string userId, string documentId, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<DocumentEntity?> GetDocumentByEmailLookupAsync(Guid emailId, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<DocumentEntity?> GetEmailArchiveByCommunicationAsync(Guid communicationId, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByMatterAsync(Guid matterId, Guid? excludeDocumentId = null, int limit = IDocumentDataverseService.DocumentsByRecordDefaultLimit, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByProjectAsync(Guid projectId, Guid? excludeDocumentId = null, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByInvoiceAsync(Guid invoiceId, Guid? excludeDocumentId = null, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByWorkAssignmentAsync(Guid workAssignmentId, Guid? excludeDocumentId = null, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IReadOnlyList<DocumentEntity>> GetDocumentSearchDetailsAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);
        public Task<IEnumerable<DocumentEntity>> GetDocumentsByConversationIndexAsync(string conversationIndexPrefix, Guid? excludeDocumentId = null, CancellationToken ct = default) =>
            throw new NotSupportedException(NotModelled);

        private const string NotModelled =
            "DocumentDestroyAuthorizationTestFixture models only the destroy routes' reads and writes. " +
            "If a test needs this member, model it deliberately rather than returning an empty default.";
    }
}
