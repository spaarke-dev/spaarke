// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 159 (uac-r2 review 2026-12-04, M2 / R2-M1c) — the ONE document re-file
//     core: the order of its five steps, and each of its three caller kinds (request, impersonated user, none). The PUT
//     route's own tests pin that the route behaves exactly as before the extraction.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL SecureChildReconciler and CoreAncestorRestamper over task
// 148's world; the ownership resolver is the module double, or the REAL resolver over OwnershipDirectory where the F3
// refusal itself is the contract.

using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class DocumentRefileCoreTests
{
    private static readonly Guid DocumentId = Guid.Parse("15915915-0000-4000-8000-000000000001");
    private static readonly Guid OldMatter = Guid.Parse("15915915-0000-4000-8000-000000000002");
    private static readonly Guid NewMatter = Guid.Parse("15915915-0000-4000-8000-000000000003");
    private static readonly Guid ParentDocument = Guid.Parse("15915915-0000-4000-8000-000000000004");
    private static readonly Guid ActingUser = Guid.Parse("15915915-0000-4000-8000-000000000005");
    private static readonly Guid CallerOid = Guid.Parse("15915915-0000-4000-8000-000000000006");
    private static readonly Guid SecureProject = Guid.Parse("15915915-0000-4000-8000-000000000007");
    private static readonly Guid SomeoneElse = Guid.Parse("15915915-0000-4000-8000-000000000008");
    private static readonly Guid Communication = Guid.Parse("15915915-0000-4000-8000-000000000009");
    private static readonly Guid OtherCommunication = Guid.Parse("15915915-0000-4000-8000-00000000000a");
    private static readonly Guid EmlDocument = Guid.Parse("15915915-0000-4000-8000-00000000000b");

    private static EntityReference CommunicationRef(Guid id) => new("sprk_communication", id);

    private static IReadOnlyDictionary<string, EntityReference?> Changes(params (string Column, EntityReference? Target)[] changes) =>
        changes.ToDictionary(c => c.Column, c => c.Target);

    private static EntityReference Matter(Guid id) => new("sprk_matter", id);

    /// <summary>
    /// The core over task 148's world, with every step it runs recorded in <see cref="Steps"/> together with how many reads
    /// the reconciler's world had answered at that moment (<see cref="ReconcilerReads"/>) — the isolation read and the
    /// after-refile step are the reconciler's only calls, so the count places them between the recorded steps.
    /// </summary>
    private sealed class Rig
    {
        public SecureChildShareWorld Shares { get; } = SecureChildShareWorld.Standard();
        public SecureChildShareWorld Stamps { get; } = SecureChildShareWorld.Standard();
        public RecordOwnershipResolverDouble Ownership { get; } = new();
        public Mock<IDataverseRecordShareService> Access { get; } = new(MockBehavior.Strict);
        public List<(string Step, int ReconcilerReads)> Steps { get; } = new();
        public List<RecordReparent> Reparents { get; } = new();
        public int Writes { get; private set; }
        public List<CancellationToken> RestampTokens { get; } = new();

        public Rig()
        {
            Shares.Add("sprk_document", DocumentId,
                ("owningteam", new EntityReference("team", SecureChildShareWorld.GeneralTeam)),
                ("sprk_matter", Matter(OldMatter)));
            Stamps.Add("sprk_document", DocumentId, ("sprk_matter", Matter(NewMatter)));
        }

        /// <summary>The rows the NO-caller kind reads app-only (the document, its parent .eml, the communication) — a world of
        /// its own, so those reads never count as the reconciler's.</summary>
        public SecureChildShareWorld Filing { get; } = SecureChildShareWorld.Standard();

        /// <summary>No caller, re-filing an email document of <see cref="Communication"/>.</summary>
        public DocumentRefileCaller NoCaller(EntityReference? primary = null) =>
            DocumentRefileCaller.None(Communication, SecureChildShareWorld.EntitiesOver(() => Filing).Object, primary);

        /// <summary>The document is <see cref="Communication"/>'s own (its sprk_relatedcommunication), and the
        /// communication is filed to <paramref name="regarding"/> (typed regarding lookups).</summary>
        public Rig DocumentOfTheCommunication(params (string Column, EntityReference Record)[] regarding)
        {
            Filing.Add("sprk_document", DocumentId, ("sprk_relatedcommunication", CommunicationRef(Communication)));
            return FiledTo(regarding);
        }

        public Rig FiledTo(params (string Column, EntityReference Record)[] regarding)
        {
            Filing.Add("sprk_communication", Communication, regarding.Select(r => (r.Column, (object)r.Record)).ToArray());
            return this;
        }

        public int ReconcilerReads => Shares.Queries.Count + Shares.RowReads;

        public void Mark(string step) => Steps.Add((step, ReconcilerReads));

        /// <summary>AppendTo as the impersonated user: <paramref name="rights"/> on every record, each ask recorded.</summary>
        public Rig Granting(AccessRights rights)
        {
            Access
                .Setup(a => a.GetPrincipalRightsAsync(ActingUser, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid _, string set, Guid id, CancellationToken _) =>
                {
                    Mark($"appendto {set}({id})");
                    return Task.FromResult(rights);
                });
            return this;
        }

        public DocumentRefileCore Core(IRecordOwnershipResolver? ownership = null) => new(
            new RecordingResolver(ownership ?? Ownership, this),
            RecordingRestamper(),
            SecureChildShareWorld.ReconcilerOver(() => Shares, new FakeRecordShareTable(), null!),
            NullLogger.Instance);

        public DocumentRefileRequest Request(IReadOnlyDictionary<string, EntityReference?> changes, DocumentRefileCaller caller) => new()
        {
            DocumentId = DocumentId,
            ParentChanges = changes,
            Caller = caller,
            WriteAsync = _ =>
            {
                Writes++;
                Mark("write");
                return Task.CompletedTask;
            },
            RestampColumns = changes.Keys.ToArray(),
        };

        /// <summary>The REAL restamper over <see cref="Stamps"/> (as <c>SecureChildShareWorld.RestamperOver</c>), each read
        /// recorded as a restamp step.</summary>
        private CoreAncestorRestamper RecordingRestamper()
        {
            var entities = SecureChildShareWorld.EntitiesOver(() => Stamps);
            entities
                .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken ct) =>
                {
                    Mark("restamp");
                    RestampTokens.Add(ct);
                    return Task.FromResult(Stamps.Answer(query));
                });
            entities
                .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken ct) =>
                {
                    Mark("restamp");
                    RestampTokens.Add(ct);
                    return Task.FromResult(Stamps.Retrieve(table, id, columns));
                });
            entities
                .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Mark("restamp");
                    Stamps.ApplyStampWriteIfVersion(table, id, version, fields);
                    return Task.CompletedTask;
                });
            var resolver = new CoreAncestorResolver(
                entities.Object, SecureChildShareWorld.ColumnProbe(), NullLogger<CoreAncestorResolver>.Instance);
            return new CoreAncestorRestamper(entities.Object, resolver, NullLogger<CoreAncestorRestamper>.Instance);
        }
    }

    /// <summary>Records each reparent the core asks, then hands it to the resolver under test.</summary>
    private sealed class RecordingResolver(IRecordOwnershipResolver inner, Rig rig) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwningTeamAsync(context, ct);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwnerAsync(context, ct);

        public Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            rig.Reparents.Add(request);
            rig.Mark("reparent");
            return inner.ReparentAsync(request, applyChange, ct);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The order
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task RefileAsync_ImpersonatedUser_RunsAppendToIsolationReadReparentRestampAndAfterRefile_InThatOrder()
    {
        var rig = new Rig().Granting(AccessRights.Read | AccessRights.AppendTo);
        using var request = new CancellationTokenSource();

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), DocumentRefileCaller.ForImpersonatedUser(ActingUser, rig.Access.Object)),
            request.Token);

        outcome.IsWritten.Should().BeTrue();
        outcome.Refiled.Should().NotBeNull("the change moved a parent");
        var steps = rig.Steps.Select(s => s.Step).ToList();
        steps.Take(3).Should().Equal($"appendto sprk_matters({NewMatter})", "reparent", "write");
        steps.Skip(3).Should().NotBeEmpty().And.OnlyContain(s => s == "restamp", "the restamp runs after the write");

        var appendTo = rig.Steps[0].ReconcilerReads;
        var reparent = rig.Steps[1].ReconcilerReads;
        appendTo.Should().Be(0, "AppendTo is asked before the isolation read");
        reparent.Should().BeGreaterThan(0, "the isolation read runs before the reparent");
        rig.Steps.Skip(1).Should().OnlyContain(s => s.ReconcilerReads == reparent,
            "nothing else is read on the reconciler between the reparent and the end of the restamp");
        rig.ReconcilerReads.Should().BeGreaterThan(reparent, "the after-refile step runs last");
        rig.RestampTokens.Should().NotBeEmpty().And.OnlyContain(t => !t.CanBeCanceled,
            "the restamp runs with CancellationToken.None once the change is written, not the request's token");

        var asked = rig.Reparents.Should().ContainSingle().Subject;
        asked.EntityLogicalName.Should().Be("sprk_document");
        asked.CallerSystemUserId.Should().Be(ActingUser);
        asked.CallerObjectId.Should().BeNull();
        asked.SecureExitCaller.Should().NotBeNull("the impersonated user's F3 rights are asked on a move out of a secure record");
    }

    [Fact]
    public async Task RefileAsync_ClearOnly_AsksNoAppendTo_AndStillWritesRestampsAndRunsTheAfterRefileStep()
    {
        var rig = new Rig(); // a strict access seam with no setup: any AppendTo ask throws (and would deny)

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", null)), DocumentRefileCaller.ForImpersonatedUser(ActingUser, rig.Access.Object)),
            CancellationToken.None);

        outcome.IsWritten.Should().BeTrue();
        rig.Access.Invocations.Should().BeEmpty("a cleared lookup names no record, so no AppendTo is asked");
        rig.Writes.Should().Be(1);
        rig.Reparents.Should().ContainSingle().Which.ParentChanges.Should().ContainKey("sprk_matter").WhoseValue.Should().BeNull();
        var afterRestamp = rig.Steps.Last().ReconcilerReads;
        rig.Steps.Select(s => s.Step).Should().Contain("restamp");
        rig.ReconcilerReads.Should().BeGreaterThan(afterRestamp, "the after-refile step runs on a clear too");
    }

    [Fact]
    public async Task RefileAsync_NoParentChange_IsAPlainWrite_ThenTheRestamp_WithNoReparent()
    {
        var rig = new Rig();

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(), DocumentRefileCaller.ForImpersonatedUser(ActingUser, rig.Access.Object)), CancellationToken.None);

        outcome.IsWritten.Should().BeTrue();
        outcome.Refiled.Should().BeNull();
        rig.Reparents.Should().BeEmpty();
        rig.Access.Invocations.Should().BeEmpty();
        rig.Writes.Should().Be(1);
        rig.ReconcilerReads.Should().Be(0, "no isolation read and no after-refile step for a change with no parent lookup");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Request caller
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static (DocumentRefileCaller Caller, Mock<IAccessDataSource> Rights) RequestCaller(AccessRights rights)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", CallerOid.ToString()) }, "Test")),
        };
        context.Request.Headers.Authorization = "Bearer caller-token";
        var source = new Mock<IAccessDataSource>(MockBehavior.Strict);
        source
            .Setup(s => s.GetRecordAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string user, string _, Guid id, string? _, CancellationToken _) =>
                new AccessSnapshot { UserId = user, ResourceId = id.ToString(), AccessRights = rights });
        var authorization = new AuthorizationService(source.Object, Array.Empty<IAuthorizationRule>(), NullLogger<AuthorizationService>.Instance);
        var probe = new CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance);
        return (DocumentRefileCaller.ForRequest(context, authorization, probe), source);
    }

    [Fact]
    public async Task RefileAsync_RequestCaller_AsksAppendToAsTheCallerOnTheTarget_AndHandsTheReparentTheCaller()
    {
        var rig = new Rig();
        var (caller, source) = RequestCaller(AccessRights.Read | AccessRights.AppendTo);

        var outcome = await rig.Core().RefileAsync(rig.Request(Changes(("sprk_matter", Matter(NewMatter))), caller), CancellationToken.None);

        outcome.IsWritten.Should().BeTrue();
        source.Verify(s => s.GetRecordAccessAsync(CallerOid.ToString(), "sprk_matters", NewMatter, "caller-token", It.IsAny<CancellationToken>()), Times.Once);
        var asked = rig.Reparents.Should().ContainSingle().Subject;
        asked.CallerObjectId.Should().Be(CallerOid);
        asked.CallerSystemUserId.Should().BeNull();
        asked.SecureExitCaller.Should().NotBeNull("the request caller's F3 rights are asked on a move out of a secure record");
        rig.Writes.Should().Be(1);
    }

    [Fact]
    public async Task RefileAsync_RequestCallerWithoutAppendTo_IsDenied_AndNothingIsWritten()
    {
        var rig = new Rig();
        var (caller, _) = RequestCaller(AccessRights.Read | AccessRights.Write);

        var outcome = await rig.Core().RefileAsync(rig.Request(Changes(("sprk_matter", Matter(NewMatter))), caller), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.InsufficientRightsReasonCode);
        outcome.IsWritten.Should().BeFalse();
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
        rig.Steps.Should().BeEmpty("no restamp");
        rig.ReconcilerReads.Should().Be(0, "no isolation read and no after-refile step");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Impersonated user
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task RefileAsync_ImpersonatedUserWithoutAppendTo_IsDenied_AndNothingIsWritten()
    {
        var rig = new Rig().Granting(AccessRights.Read | AccessRights.Write);

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), DocumentRefileCaller.ForImpersonatedUser(ActingUser, rig.Access.Object)),
            CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.InsufficientRightsReasonCode);
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
        rig.ReconcilerReads.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_ImpersonatedUser_UnderAParentDocument_IsDenied_WithoutAsking()
    {
        var rig = new Rig();

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_parentdocument", new EntityReference("sprk_document", ParentDocument))),
                DocumentRefileCaller.ForImpersonatedUser(ActingUser, rig.Access.Object)),
            CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode,
            "an impersonated user can be an external B2B guest, whose filing under a document needs the external document " +
            "narrowing, which this caller cannot run: denied (fails closed)");
        rig.Access.Invocations.Should().BeEmpty();
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // No caller
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Task 154 (K1, option A): with no caller the communication's primary is set only into the direct column of its table, with
    // the primary the writer read as context (the matter here); the K1 refusals themselves are DocumentRefileK1BoundaryTests.

    [Fact]
    public async Task RefileAsync_NoCaller_UnderTheCommunicationsStoredFiling_IsWrittenWithoutACheck_AndHandsTheReparentNoCaller()
    {
        var rig = new Rig().DocumentOfTheCommunication(("sprk_regardingmatter", Matter(NewMatter)));

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.IsWritten.Should().BeTrue();
        rig.Writes.Should().Be(1);
        var asked = rig.Reparents.Should().ContainSingle().Subject;
        asked.SecureExitCaller.Should().BeNull("there is no person whose F3 rights could be checked");
        asked.CallerObjectId.Should().BeNull();
        asked.CallerSystemUserId.Should().BeNull();
    }

    [Fact]
    public async Task RefileAsync_NoCaller_AnAttachmentOfTheCommunicationsEml_IsTheCommunicationsDocument_AndIsWritten()
    {
        var rig = new Rig().FiledTo(("sprk_regardingmatter", Matter(NewMatter)));
        rig.Filing.Add("sprk_document", EmlDocument,
            ("sprk_relatedcommunication", CommunicationRef(Communication)), ("sprk_isemailarchive", true));
        rig.Filing.Add("sprk_document", DocumentId, ("sprk_parentdocument", new EntityReference("sprk_document", EmlDocument)));

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Writes.Should().Be(1);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_UnderARecordOutsideTheCommunicationsStoredFiling_IsDenied_AndNothingIsWritten()
    {
        // The communication is filed to OldMatter; the writer asks for NewMatter. Only the communication's own stored
        // regarding records may be written without a check — whatever the writer believes the filing is.
        var rig = new Rig().DocumentOfTheCommunication(("sprk_regardingmatter", Matter(OldMatter)));

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
        rig.ReconcilerReads.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_ADocumentThatIsNotTheCommunications_IsRefused_EvenUnderItsFiling_AndNothingIsWritten()
    {
        // The document belongs to ANOTHER communication; its parent is the communication's own record but not an .eml.
        // Neither makes it an email document of the communication (review R2-S4), so nothing is written, even to a target
        // that IS the communication's filing.
        var rig = new Rig().FiledTo(("sprk_regardingmatter", Matter(NewMatter)));
        rig.Filing.Add("sprk_document", EmlDocument, ("sprk_relatedcommunication", CommunicationRef(Communication)));
        rig.Filing.Add("sprk_document", DocumentId,
            ("sprk_relatedcommunication", CommunicationRef(OtherCommunication)),
            ("sprk_parentdocument", new EntityReference("sprk_document", EmlDocument)));

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
        rig.Steps.Should().BeEmpty("no restamp");
        rig.ReconcilerReads.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_WhenTheMembershipReadFaults_IsDenied_AndNothingIsWritten()
    {
        var rig = new Rig().DocumentOfTheCommunication(("sprk_regardingmatter", Matter(NewMatter)));
        rig.Filing.FailingRowReadsOf("sprk_document", DocumentId);

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.SystemFailureReasonCode, "fails closed");
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_AnAttachmentOfAnotherCommunicationsEml_IsRefused_AndNothingIsWritten()
    {
        var rig = new Rig().FiledTo(("sprk_regardingmatter", Matter(NewMatter)));
        rig.Filing.Add("sprk_document", EmlDocument,
            ("sprk_relatedcommunication", CommunicationRef(OtherCommunication)), ("sprk_isemailarchive", true));
        rig.Filing.Add("sprk_document", DocumentId, ("sprk_parentdocument", new EntityReference("sprk_document", EmlDocument)));

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_WhenTheParentEmlReadFaults_IsDenied_AndNothingIsWritten()
    {
        var rig = new Rig().FiledTo(("sprk_regardingmatter", Matter(NewMatter)));
        rig.Filing.Add("sprk_document", EmlDocument,
            ("sprk_relatedcommunication", CommunicationRef(Communication)), ("sprk_isemailarchive", true));
        rig.Filing.Add("sprk_document", DocumentId, ("sprk_parentdocument", new EntityReference("sprk_document", EmlDocument)));
        rig.Filing.FailingRowReadsOf("sprk_document", EmlDocument);

        var outcome = await rig.Core().RefileAsync(
            rig.Request(Changes(("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))), CancellationToken.None);

        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.SystemFailureReasonCode, "fails closed");
        rig.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task RefileAsync_NoCaller_MovingASecureDocumentOutOfItsSecureRecord_IsHeld_AndNothingIsWritten()
    {
        // The REAL resolver: a secure document, filed under the secure project, moved to its communication's ordinary matter.
        var directory = OwnershipDirectory.Standard()
            .WithSecureRoot("sprk_project", SecureProject)
            .WithOrdinaryRoot("sprk_matter", NewMatter)
            .WithRecord("sprk_document", DocumentId, OwnershipDirectory.SecureBu, owningTeam: OwnershipDirectory.SecureNamedTeam,
                extra: new()
                {
                    ["sprk_project"] = new EntityReference("sprk_project", SecureProject),
                    ["createdby"] = new EntityReference("systemuser", SomeoneElse),
                });
        var rig = new Rig().DocumentOfTheCommunication(("sprk_regardingmatter", Matter(NewMatter)));

        var outcome = await rig.Core(directory.Resolver()).RefileAsync(
            rig.Request(Changes(("sprk_project", null), ("sprk_matter", Matter(NewMatter))), rig.NoCaller(Matter(NewMatter))),
            CancellationToken.None);

        outcome.IsWritten.Should().BeFalse();
        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.IsForbidden.Should().BeTrue(outcome.Refusal.Reason);
        rig.Writes.Should().Be(0, "held: the move out of a secure record is not written");
        directory.Assignments.Should().BeEmpty();
        rig.Steps.Select(s => s.Step).Should().Equal(["reparent"], "no write, no restamp");
        rig.ReconcilerReads.Should().Be(rig.Steps[0].ReconcilerReads, "no after-refile step");
    }

    [Fact]
    public void Callers_ThatNameNobody_AreRefused_WhenBuilt()
    {
        // uac-r2 review of #3708, K2: an impersonated re-file with an empty user id names nobody, as None with an empty
        // communication does; both are refused before any re-file can be asked.
        var noUser = () => DocumentRefileCaller.ForImpersonatedUser(Guid.Empty, new Mock<IDataverseRecordShareService>().Object);
        var noCommunication = () => DocumentRefileCaller.None(Guid.Empty, new Mock<IGenericEntityService>().Object);

        noUser.Should().Throw<ArgumentException>().WithParameterName("systemUserId");
        noCommunication.Should().Throw<ArgumentException>().WithParameterName("communicationId");
    }
}
