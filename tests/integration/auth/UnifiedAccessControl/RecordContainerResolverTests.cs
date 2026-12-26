using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// unified-access-control-r2 task 075 — behavioural tests for the record-aware container resolver.
///
/// <para><b>Why these are behavioural and not wiring tests.</b> Provisioning has stamped
/// <c>sprk_project.sprk_containerid</c> since task 021 and nothing read it, so every secure document landed
/// in a shared container. A test asserting "the resolver is registered in DI" would have passed throughout
/// that entire period (ADR-038 bans exactly that shape). These assert the DECISION on a record, and each one
/// fails if the secure branch is removed.</para>
///
/// <para><b>The thing that makes the failure irreversible</b>, and therefore the reason a returned-and-ignored
/// error was not good enough: SharePoint Embedded permissions are additive-only — inheritance cannot be
/// broken on an individual file — so no later per-item permission can retract a document from a shared
/// container. Fail-closed here is the only mechanism available.</para>
/// </summary>
public class RecordContainerResolverTests
{
    private const string SecureProjectEntity = "sprk_project";
    private const string NonSecurableEntity = "sprk_invoice";
    private const string OwnContainer = "b!secure-own-container-0000000000";
    private const string SharedBuContainer = "b!shared-bu-container-000000000000";

    private static readonly Guid RecordId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>
    /// The entities this double's org contains (task 151). LOGICAL names only — the real registry's
    /// known-entity set is built from metadata <c>LogicalName</c>, so it never contains an alias or an entity
    /// SET name. <c>account</c> is deliberately included: it is a real entity that is in NO alias table, which
    /// is what pins "a real logical name outside DocumentAssociationMap still resolves as before".
    /// </summary>
    private static readonly string[] OrgEntityLogicalNames =
    [
        "sprk_project", "sprk_matter", "sprk_workassignment", "sprk_invoice", "sprk_event", "sprk_todo",
        "sprk_document", "sprk_communication", "contact", "account", "email", "businessunit", "systemuser"
    ];

    /// <summary>
    /// The three securable roots this project names. NOTE: live dev metadata (task 151 live gate, 2026-09-30)
    /// reports a FOURTH entity carrying <c>sprk_issecure</c> — <c>sprk_invoice</c> — which the real registry does
    /// NOT treat as securable since task 150 (owner round 10 item 11: an invoice follows its matter;
    /// <c>SecurableEntityRegistry.FlagIsNotASecurityInput</c>). This double's world matches that.
    /// </summary>
    private static readonly string[] SecurableRoots = ["sprk_project", "sprk_matter", "sprk_workassignment"];

    // ============================================================================================
    // FORWARD — the storage decision
    // ============================================================================================

    [Fact(DisplayName = "Task 075: a secure record resolves to its OWN container, not the shared fallback")]
    public async Task SecureRecord_ResolvesToItsOwnContainer()
    {
        var resolver = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: true, containerId: OwnContainer));

        var decision = await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedSecure);

        decision.ContainerId.Should().Be(
            OwnContainer,
            "this is the whole point of the seam — provisioning stamped a container and it must now be read. "
            + "Resolving to the shared BU container here is the isolation failure task 075 exists to remove.");

        decision.ContainerId.Should().NotBe(SharedBuContainer);
    }

    [Fact(DisplayName = "Task 075: a secure record with NO container FAILS CLOSED even though a fallback is available")]
    public async Task SecureRecord_WithoutContainer_FailsClosed_AndDoesNotFallBack()
    {
        // THE most important assertion in the task. A usable fallback is deliberately supplied: the failure
        // mode being prevented is not "no container available" but "a shared container was available and got
        // used silently, and the upload succeeded".
        var resolver = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: true, containerId: null));

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        var ex = await act.Should().ThrowAsync<SdapProblemException>();

        ex.Which.Code.Should().Be("secure_record_container_missing");
        ex.Which.StatusCode.Should().Be(409);
        ex.Which.Detail.Should().Contain("Provision the record's container first");
    }

    [Theory(DisplayName = "Task 075: every blank form of a secure record's container fails closed")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task SecureRecord_WithBlankContainer_FailsClosed(string? containerId)
    {
        // Dataverse returns an unset NVARCHAR as an empty string as readily as null. A null-only check would
        // resolve to a blank container id and surface as a confusing Graph error rather than a refusal.
        var resolver = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: true, containerId: containerId));

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, SharedBuContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("secure_record_container_missing");
    }

    /// <summary>
    /// Task 150 — the owner's ABSENT-branch decision (fail closed, after the NULL backfill). <c>sprk_issecure</c> is
    /// field-secured; a column this identity cannot read comes back ABSENT, not refused. Before task 150 that read as
    /// "not secure" and resolved the shared fallback supplied right here — the one outcome SPE cannot take back.
    /// </summary>
    [Theory(DisplayName = "Task 150: a securable record whose sprk_issecure is ABSENT is refused, never resolved to the fallback")]
    [InlineData("sprk_project")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_workassignment")]
    public async Task SecurableRecord_WithAbsentFlag_IsRefused(string entity)
    {
        var row = new Entity(entity, RecordId) { ["sprk_containerid"] = OwnContainer };
        var resolver = Build(securable: SecurableRoots, record: row);

        var act = async () => await resolver.ResolveForRecordAsync(
            entity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.Code.Should().Be(RecordContainerResolver.SecureFlagUnreadableCode);
        refusal.StatusCode.Should().Be(503);
    }

    [Fact(DisplayName = "Task 150: an explicit FALSE still resolves the fallback — only ABSENT refuses")]
    public async Task SecurableRecord_WithExplicitFalse_StillResolvesTheFallback()
    {
        var resolver = Build(securable: SecurableRoots, record: Row(isSecure: false, containerId: null));

        var decision = await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        decision.ContainerId.Should().Be(SharedBuContainer);
    }

    [Fact(DisplayName = "Task 075: a NON-secure record still resolves through the BU cascade, unchanged")]
    public async Task NonSecureRecord_ResolvesThroughTheBusinessUnitCascade()
    {
        var resolver = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: false, containerId: null));

        var decision = await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        decision.ContainerId.Should().Be(SharedBuContainer, "non-secure behaviour must not change");
    }

    [Fact(DisplayName = "Task 075: a non-secure record's own stamped container is IGNORED in favour of the cascade")]
    public async Task NonSecureRecord_IgnoresItsOwnStampedContainer()
    {
        // Deliberate. Three live projects currently carry the ROOT business unit's container id because the
        // creation wizard's BU cascade writes this column (which task 076 removes). Reading a non-secure
        // record's own stamp would silently redirect content for any record carrying a stale one.
        var resolver = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: false, containerId: "b!some-stale-stamp-00000000000000"));

        var decision = await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.ContainerId.Should().Be(SharedBuContainer);
    }

    [Fact(DisplayName = "Task 075: a non-securable entity with no ancestor concept never reads the record when given a fallback")]
    public async Task NonSecurableEntity_ShortCircuits_WithoutReadingTheRecord()
    {
        // Both a correctness and a cost assertion: an entity that cannot carry sprk_issecure cannot be
        // secure, so the fallback is right AND no Dataverse round trip should be spent proving it. That is
        // what keeps this seam cheap enough to sit on every upload path.
        //
        // Task 155: the entity under test moved from sprk_invoice to contact. An invoice is a CHILD record —
        // owner C10 part 2 makes every child of a secure record secure — so it can no longer be decided without
        // reading its root link (ChildRecordContainerResolutionTests). The zero-read guarantee now belongs to
        // entities with no ancestor concept, which is what this asserts, unchanged.
        //
        // Task 155 f3: moved again, contact → account. The f3 live sweep found contact's own sprk_invoice lookup,
        // whose target can belong to a matter, so a contact must now be read. account names no root by any column.
        var entityService = new Mock<IGenericEntityService>();
        var resolver = Build(securable: [SecureProjectEntity], entityService: entityService.Object);

        var decision = await resolver.ResolveForRecordAsync(
            "account", RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        decision.ContainerId.Should().Be(SharedBuContainer);

        entityService.Verify(
            s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact(DisplayName = "Task 075: 'unresolved' is reachable ONLY for a non-secure record")]
    public async Task Unresolved_IsReachable_OnlyForANonSecureRecord()
    {
        // Preserves the existing skip on an unconfigured Communication:ArchiveContainerId — a config absence
        // on a non-secure path is not a security event and must not start throwing.
        var nonSecure = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: false, containerId: null));

        var decision = await nonSecure.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, nonSecureFallbackContainerId: null);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.Unresolved);
        decision.ContainerId.Should().BeNull();

        // The same inputs on a SECURE record must throw rather than reach the quiet-skip path, because a
        // caller treating Unresolved as "skip" cannot tell it apart from success.
        var secure = Build(
            securable: [SecureProjectEntity],
            record: Row(isSecure: true, containerId: null));

        var act = async () => await secure.ResolveForRecordAsync(SecureProjectEntity, RecordId, null);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("secure_record_container_missing");
    }

    // ============================================================================================
    // FORWARD — "I could not find out" must not become "not secure"
    // ============================================================================================

    [Fact(DisplayName = "Task 075: a metadata failure PROPAGATES rather than defaulting to not-secure")]
    public async Task MetadataFailure_Propagates_AndDoesNotDefaultToNonSecure()
    {
        // The subtle version of the same bug. If an unavailable metadata service were read as "this entity
        // is not securable", every record would silently resolve to the shared fallback — the identical
        // isolation failure, with an extra step and no log line saying so.
        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse metadata unavailable"));

        var resolver = new RecordContainerResolver(
            registry.Object, new Mock<IGenericEntityService>().Object,
            NullLogger<RecordContainerResolver>.Instance);

        // Both a securable and a non-securable name: the single classification call is the only place either
        // could learn its answer, so a swallowed failure would surface as a decision for one of them.
        foreach (var name in new[] { SecureProjectEntity, NonSecurableEntity })
        {
            var act = async () => await resolver.ResolveForRecordAsync(name, RecordId, SharedBuContainer);

            await act.Should().ThrowAsync<InvalidOperationException>(
                "an undetermined securability answer must never resolve to a shared container, nor be relabelled "
                + "as a 400 'not an entity' the caller cannot fix");
        }
    }

    [Fact(DisplayName = "Task 075: a record-read failure PROPAGATES rather than defaulting to not-secure")]
    public async Task RecordReadFailure_Propagates()
    {
        var entityService = new Mock<IGenericEntityService>();
        entityService.Setup(s => s.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse timed out"));

        var resolver = Build(securable: [SecureProjectEntity], entityService: entityService.Object);

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, SharedBuContainer);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "Task 075: a securable entity with an empty record id refuses rather than falling back")]
    public async Task SecurableEntity_WithEmptyRecordId_Refuses()
    {
        var resolver = Build(securable: [SecureProjectEntity]);

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, Guid.Empty, SharedBuContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_record_not_found");
    }

    [Fact(DisplayName = "Task 075: a missing securable record refuses rather than falling back")]
    public async Task MissingSecurableRecord_Refuses()
    {
        var resolver = Build(securable: [SecureProjectEntity], record: null);

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, SharedBuContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_record_not_found");
    }

    // ============================================================================================
    // FORWARD — the entity NAME (task 151, #1038): aliases map, non-entities are refused
    // ============================================================================================

    [Theory(DisplayName = "Task 151: a SECURE record named by alias resolves to the same own container as by logical name")]
    [InlineData("project", "sprk_project")]
    [InlineData("matter", "sprk_matter")]
    [InlineData("workassignment", "sprk_workassignment")]
    [InlineData("  Project ", "sprk_project")]
    public async Task SecureRecord_NamedByAlias_ResolvesLikeItsLogicalName(string alias, string logicalName)
    {
        // #1038 itself: "project" was not in the (logical-name-keyed) securable set, so a SECURE project read as
        // "not securable" and its content resolved to a shared container that SPE cannot un-share.
        var byAlias = new Mock<IGenericEntityService>();
        var byLogical = new Mock<IGenericEntityService>();
        foreach (var svc in new[] { byAlias, byLogical })
        {
            svc.Setup(s => s.RetrieveAsync(logicalName, RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(Row(isSecure: true, containerId: OwnContainer)));
        }

        var aliasDecision = await Build(securable: SecurableRoots, entityService: byAlias.Object)
            .ResolveForRecordAsync(alias, RecordId, nonSecureFallbackContainerId: SharedBuContainer);
        var logicalDecision = await Build(securable: SecurableRoots, entityService: byLogical.Object)
            .ResolveForRecordAsync(logicalName, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        aliasDecision.Should().Be(logicalDecision);
        aliasDecision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedSecure);
        aliasDecision.ContainerId.Should().Be(OwnContainer,
            "an alias must reach the secure branch — reading it as non-securable is the #1038 fail-open");

        // The SAME record is read: the logical entity, never the alias spelling.
        byAlias.Verify(
            s => s.RetrieveAsync(logicalName, RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Exactly(1));
    }

    [Theory(DisplayName = "Task 151: a SECURE record with no container FAILS CLOSED by alias exactly as by logical name")]
    [InlineData("project", "sprk_project")]
    [InlineData("matter", "sprk_matter")]
    [InlineData("workassignment", "sprk_workassignment")]
    public async Task SecureRecord_WithoutContainer_NamedByAlias_FailsClosedLikeItsLogicalName(
        string alias, string logicalName)
    {
        foreach (var name in new[] { alias, logicalName })
        {
            var svc = new Mock<IGenericEntityService>();
            svc.Setup(s => s.RetrieveAsync(logicalName, RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(Row(isSecure: true, containerId: null)));

            var resolver = Build(securable: SecurableRoots, entityService: svc.Object);

            var act = async () => await resolver.ResolveForRecordAsync(
                name, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

            var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
            ex.Code.Should().Be("secure_record_container_missing", $"'{name}' must fail closed");
            ex.StatusCode.Should().Be(409);
        }
    }

    [Theory(DisplayName = "Task 151: a NON-secure record named by alias resolves like its logical name")]
    [InlineData("project", "sprk_project")]
    [InlineData("invoice", "sprk_invoice")]
    [InlineData("event", "sprk_event")]
    [InlineData("todo", "sprk_todo")]
    public async Task NonSecureRecord_NamedByAlias_ResolvesLikeItsLogicalName(string alias, string logicalName)
    {
        // Covers both non-secure shapes: a securable entity whose record is not secure (project), and a
        // non-securable entity (invoice / event / todo), which short-circuits before any record read.
        var aliasSvc = new Mock<IGenericEntityService>();
        var logicalSvc = new Mock<IGenericEntityService>();
        foreach (var svc in new[] { aliasSvc, logicalSvc })
        {
            svc.Setup(s => s.RetrieveAsync(logicalName, RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(Row(isSecure: false, containerId: null)));
        }

        var aliasDecision = await Build(securable: SecurableRoots, entityService: aliasSvc.Object)
            .ResolveForRecordAsync(alias, RecordId, nonSecureFallbackContainerId: SharedBuContainer);
        var logicalDecision = await Build(securable: SecurableRoots, entityService: logicalSvc.Object)
            .ResolveForRecordAsync(logicalName, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        aliasDecision.Should().Be(logicalDecision);
        aliasDecision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        aliasDecision.ContainerId.Should().Be(SharedBuContainer);
    }

    [Theory(DisplayName = "Task 151: a real non-securable logical name resolves exactly as before with an explicit fallback (no record read)")]
    [InlineData("account")]
    public async Task RealNonSecurableEntity_ResolvesAsBefore(string logicalName)
    {
        // `account` is in NO alias table: a real logical name the shared map does not know must still resolve,
        // because the refusal is for names that are not ENTITIES, not for names that are not ALIASES.
        //
        // Task 155 f3 removed the `contact` row: the live sweep found contact's own sprk_invoice lookup, whose target
        // can belong to a matter, so a contact is now READ (and held when that lookup is set) even with a fallback —
        // ChildRecordContainerResolutionTests.Child_UnderARootOwnedNonCoreRecord_WithNoStamp_IsRefused.
        //
        // Task 155 changed TWO things this theory used to pin, both deliberately:
        //   * sprk_invoice left the data set — it is a CHILD record whose root must be read (owner C10 part 2);
        //     ChildRecordContainerResolutionTests covers it.
        //   * the NO-fallback leg used to assert Unresolved with no read. That was the defect: the two-argument
        //     overload's documented contract is the RECORD's own business unit, and Unresolved is the misleading
        //     "No storage container is configured" 409. It now reads the record —
        //     RecordContainerResolverTests.NonSecurableEntity_WithoutFallback_DerivesTheRecordsBusinessUnit.
        // The explicit-fallback leg below is the four-argument path, and its assertions are unchanged.
        var entityService = new Mock<IGenericEntityService>();
        var resolver = Build(securable: SecurableRoots, entityService: entityService.Object);

        var withFallback = await resolver.ResolveForRecordAsync(logicalName, RecordId, SharedBuContainer);

        withFallback.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        withFallback.ContainerId.Should().Be(SharedBuContainer);

        entityService.Verify(
            s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Theory(DisplayName = "Task 155: with NO fallback, a non-securable entity derives the RECORD's own business-unit container (no misleading Unresolved)")]
    [InlineData("contact")]
    [InlineData("account")]
    public async Task NonSecurableEntity_WithoutFallback_DerivesTheRecordsBusinessUnit(string logicalName)
    {
        var buId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        var entityService = new Mock<IGenericEntityService>();
        entityService.Setup(s => s.RetrieveAsync(logicalName, RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new Entity(logicalName, RecordId)
            {
                ["owningbusinessunit"] = new EntityReference("businessunit", buId)
            }));
        entityService.Setup(s => s.RetrieveAsync("businessunit", buId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new Entity("businessunit", buId) { ["sprk_containerid"] = SharedBuContainer }));

        var resolver = Build(securable: SecurableRoots, entityService: entityService.Object);

        var twoArg = await resolver.ResolveForRecordAsync(logicalName, RecordId);
        var nullFallback = await resolver.ResolveForRecordAsync(logicalName, RecordId, null);

        foreach (var decision in new[] { twoArg, nullFallback })
        {
            decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
            decision.ContainerId.Should().Be(SharedBuContainer);
        }
    }

    [Theory(DisplayName = "Task 151: a name that is NOT an entity is REFUSED (400 container_entity_unknown) by both overloads — never a decision")]
    [InlineData("not_an_entity")]
    [InlineData("sprk_projectt")]
    [InlineData("sprk_projects")] // an entity SET name — never mapped silently
    [InlineData("projects")]      // an alias from neither DocumentAssociationMap nor Dataverse
    [InlineData("organization")]  // a friendly name no alias table carries
    public async Task UnknownEntityName_IsRefused_ByBothOverloads_WithoutReadingAnyRecord(string name)
    {
        var entityService = new Mock<IGenericEntityService>();
        var resolver = Build(securable: SecurableRoots, entityService: entityService.Object);

        // A usable non-secure fallback is supplied on purpose: the failure being prevented is "a fallback was
        // available and the unknown name quietly used it".
        var withFallback = async () => await resolver.ResolveForRecordAsync(name, RecordId, SharedBuContainer);
        var twoArg = async () => await resolver.ResolveForRecordAsync(name, RecordId);

        foreach (var act in new[] { withFallback, twoArg })
        {
            var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
            ex.Code.Should().Be("container_entity_unknown");
            ex.StatusCode.Should().Be(400,
                "distinct from 404 container_record_not_found and 409 secure_record_container_missing, which "
                + "clients branch on");
        }

        entityService.Verify(
            s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact(DisplayName = "Task 151: the bare name 'invoice' means sprk_invoice — the alias table wins over a same-named OOB entity (stated exception to the byte-for-byte rule)")]
    public async Task BareInvoice_ResolvesAsSprkInvoice_EvenWhenTheOrgHasTheOobInvoiceEntity()
    {
        // "invoice" is BOTH a DocumentAssociationMap alias (→ sprk_invoice) AND the logical name of the
        // out-of-the-box Dynamics 365 Sales Invoice entity, present in any org with Sales installed. The
        // byte-for-byte rule ("a real logical name resolves exactly as before") would send it to the OOB entity;
        // the resolver deliberately lets the ALIAS win, because every Spaarke caller that says "invoice" means
        // sprk_invoice and the route filter AUTHORIZES "invoice" against sprk_invoices — resolving it anywhere
        // else reads a different record from the one authorized. This world therefore KNOWS the OOB "invoice"
        // and files the sprk_invoice under a SECURE matter, so the two readings give different answers: only the
        // alias reading follows the invoice's matter link to the secure matter's own container. (Until task 150 this
        // test made sprk_invoice SECURABLE in its own right, as live dev's metadata has it; owner round 10 item 11
        // ruled an invoice follows its matter, so its own flag is no longer a security input.)
        var matterId = Guid.Parse("15015015-0000-0000-0000-0000000a11a5");
        var svc = new Mock<IGenericEntityService>();
        svc.Setup(s => s.RetrieveAsync("sprk_invoice", RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new Entity("sprk_invoice", RecordId)
            {
                ["sprk_matter"] = new EntityReference("sprk_matter", matterId)
            }));
        svc.Setup(s => s.RetrieveAsync("sprk_matter", matterId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new Entity("sprk_matter", matterId)
            {
                ["sprk_issecure"] = true,
                ["sprk_containerid"] = OwnContainer
            }));

        var resolver = Build(
            securable: SecurableRoots,
            entityService: svc.Object,
            extraKnownEntities: ["invoice"]);

        var decision = await resolver.ResolveForRecordAsync("invoice", RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedSecure);
        decision.ContainerId.Should().Be(OwnContainer,
            "'invoice' is sprk_invoice here; reading it as the OOB entity would route the content of an invoice under a "
            + "secure matter to the shared fallback");

        svc.Verify(
            s => s.RetrieveAsync("sprk_invoice", RecordId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Exactly(1));
        svc.Verify(
            s => s.RetrieveAsync("invoice", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    // ============================================================================================
    // REVERSE — container -> owning record (consumed by tasks 073 and 078)
    // ============================================================================================

    [Fact(DisplayName = "Task 075 reverse: a secure record's container resolves back to that record")]
    public async Task Reverse_ResolvesTheOwningSecureRecord()
    {
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants: [(SecureProjectEntity, RecordId, true)]);

        var owner = await resolver.ResolveOwningRecordAsync(OwnContainer);

        owner.Should().NotBeNull();
        owner!.EntityLogicalName.Should().Be(SecureProjectEntity);
        owner.RecordId.Should().Be(RecordId, "this is the authorization subject for tasks 073 and 078");
    }

    [Fact(DisplayName = "Task 075 reverse: a shared container with no secure claimant resolves to null, not an error")]
    public async Task Reverse_SharedContainer_ResolvesToNull()
    {
        // The live state: three projects share the ROOT BU container id, all non-secure. "No record owns
        // this container" is an ANSWER — 073/078 decide what it means for them — not a failure.
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants:
            [
                (SecureProjectEntity, Guid.NewGuid(), false),
                (SecureProjectEntity, Guid.NewGuid(), false),
                (SecureProjectEntity, Guid.NewGuid(), false)
            ]);

        var owner = await resolver.ResolveOwningRecordAsync(SharedBuContainer);

        owner.Should().BeNull();
    }

    [Fact(DisplayName = "Task 075 reverse: a container claimed by no record at all resolves to null")]
    public async Task Reverse_UnclaimedContainer_ResolvesToNull()
    {
        var resolver = Build(securable: [SecureProjectEntity], claimants: []);

        (await resolver.ResolveOwningRecordAsync(SharedBuContainer)).Should().BeNull();
    }

    [Fact(DisplayName = "Task 075 reverse: a secure record SHARING its container with a non-secure record refuses")]
    public async Task Reverse_SecureSharingWithNonSecure_Refuses()
    {
        // This is the condition the whole wave exists to prevent, observed from the other direction: a
        // secure record's container is also some non-secure record's container, so content is co-mingled.
        // Naming one owner would authorize against the wrong record; SPE cannot retract the co-mingling.
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants:
            [
                (SecureProjectEntity, RecordId, true),
                (SecureProjectEntity, Guid.NewGuid(), false)
            ],
            storedContainerOverride: SharedBuContainer);

        var act = async () => await resolver.ResolveOwningRecordAsync(SharedBuContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_ambiguous");
    }

    [Fact(DisplayName = "Task 075 reverse: two secure records claiming one container refuses")]
    public async Task Reverse_TwoSecureClaimants_Refuses()
    {
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants:
            [
                (SecureProjectEntity, Guid.NewGuid(), true),
                (SecureProjectEntity, Guid.NewGuid(), true)
            ]);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_ambiguous");
    }

    [Fact(DisplayName = "Task 075 reverse (C-1): a PADDED stored container still resolves to its owner")]
    public async Task Reverse_PaddedStoredContainer_StillResolves()
    {
        // C-1 regression. The forward direction trims, so a record stamped "  b!x  " stores content in b!x.
        // If the reverse direction filtered Dataverse on the trimmed value it would MISS that row — Dataverse
        // does not trim stored values — yielding zero secure claimants and the fail-OPEN answer "this is an
        // ordinary shared container". Tasks 073/078 would then authorize a secure container as unowned.
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants: [(SecureProjectEntity, RecordId, true)],
            storedContainerOverride: $"  {OwnContainer}  ");

        var owner = await resolver.ResolveOwningRecordAsync(OwnContainer);

        owner.Should().NotBeNull("a padded stored container id must still resolve to its owning record");
        owner!.RecordId.Should().Be(RecordId);
    }

    [Fact(DisplayName = "Task 075 reverse (C-1): a container that merely CONTAINS the query as a substring is not a match")]
    public async Task Reverse_SubstringContainer_IsNotAMatch()
    {
        // The other half of C-1: the fix must not over-match. SPE drive ids routinely contain '_', which is a
        // LIKE single-character wildcard, so a `Like '%…%'` filter would match unrelated containers. Matching
        // is exact-after-trim, so a superstring is not an owner.
        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants: [(SecureProjectEntity, RecordId, true)],
            storedContainerOverride: OwnContainer + "-suffix");

        (await resolver.ResolveOwningRecordAsync(OwnContainer)).Should().BeNull();
    }

    [Fact(DisplayName = "Task 075 reverse (C-2): a page full of claimants of THIS container refuses")]
    public async Task Reverse_ProbeTruncation_Refuses()
    {
        // C-2 regression. TopCount does not populate MoreRecords, so a full page is the only signal that a
        // claimant may lie beyond it. 25 secure records all claiming ONE container is pathological
        // co-mingling in its own right, so refusing is both honest and correct.
        //
        // NOTE this test was rewritten: its first version built 25 secure claimants whose stored container
        // did NOT match, which is the N-1 defect (a probe with no container filter) dressed up as intended
        // behaviour. The rows must actually claim the queried container for the bound to mean anything.
        var manyClaimants = Enumerable.Range(0, 25)
            .Select(_ => (SecureProjectEntity, Guid.NewGuid(), true))
            .ToArray();

        var resolver = Build(
            securable: [SecureProjectEntity],
            claimants: manyClaimants,
            storedContainerOverride: OwnContainer);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_indeterminate");
    }

    [Fact(DisplayName = "Task 075 reverse (D-1): the refusal is driven by the query's CAP, not by fixture size")]
    public async Task Reverse_TruncationRefusal_IsDrivenByTheCap_NotTheFixtureSize()
    {
        // D-1 regression, and the reason the sibling test above was not enough.
        //
        // That test supplies exactly ClaimantProbeLimit rows, so it cannot distinguish "the page filled"
        // from "the fixture happened to contain 25 rows" — the count check and the cap read the same
        // constant. Before the double honoured TopCount, DELETING the cap from the production query left
        // both truncation tests green: Dataverse would return up to 5000, the double returned the 25
        // supplied, and Count >= limit still fired.
        //
        // Supplying THIRTY matching rows breaks that coupling. The resolver may only ever see the first 25,
        // so the refusal can only come from the cap actually being applied.
        var thirty = Enumerable.Range(0, 30)
            .Select(_ => new Claimant(SecureProjectEntity, Guid.NewGuid(), true, OwnContainer))
            .ToArray();

        var resolver = Build(securable: [SecureProjectEntity], explicitClaimants: thirty);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_indeterminate");
    }

    [Fact(DisplayName = "Task 075 reverse (D-1): a page one short of the cap resolves normally")]
    public async Task Reverse_JustUnderTheCap_DoesNotRefuse()
    {
        // The other side of the boundary, so the cap is pinned as a threshold rather than as "any largish
        // number refuses". 24 unrelated secure records plus the real owner = 25 rows returned... which WOULD
        // fill the page. So 23 unrelated + 1 owner = 24 rows, one short.
        var justUnder = Enumerable.Range(0, 23)
            .Select(i => new Claimant(SecureProjectEntity, Guid.NewGuid(), true, $"b!unrelated-{i:D4}"))
            .Append(new Claimant(SecureProjectEntity, RecordId, true, OwnContainer))
            .ToArray();

        var resolver = Build(securable: [SecureProjectEntity], explicitClaimants: justUnder);

        // The unrelated rows do not match the LIKE filter, so only the owner comes back — one row, well
        // under the cap.
        var owner = await resolver.ResolveOwningRecordAsync(OwnContainer);

        owner.Should().NotBeNull();
        owner!.RecordId.Should().Be(RecordId);
    }

    [Fact(DisplayName = "Task 075 reverse (N-1): 25 secure records that DON'T claim this container must not break resolution")]
    public async Task Reverse_ManyUnrelatedSecureRecords_StillResolvesTheOwner()
    {
        // N-1 regression, and the reason it matters: 25 secure records EACH WITH THEIR OWN CONTAINER is the
        // intended steady state of this feature, not an edge case.
        //
        // The first version of the C-1/C-2 fix filtered the secure probe on `sprk_issecure == true AND
        // sprk_containerid NOT NULL` with no container-VALUE condition. It therefore returned "any 25 secure
        // records" rather than "claimants of THIS container", the page filled as soon as the org merely HELD
        // 25 secure records, and the truncation guard then threw for EVERY container — including the correct
        // owner's. Tasks 073 (write) and 078 (read) would have been permanently dead at a trivially
        // reachable number. Fail-closed, so not a disclosure, but a hard availability cliff.
        var unrelated = Enumerable.Range(0, 25)
            .Select(i => new Claimant(SecureProjectEntity, Guid.NewGuid(), true, $"b!unrelated-container-{i:D4}"))
            .Append(new Claimant(SecureProjectEntity, RecordId, true, OwnContainer))
            .ToArray();

        var resolver = Build(securable: [SecureProjectEntity], explicitClaimants: unrelated);

        var owner = await resolver.ResolveOwningRecordAsync(OwnContainer);

        owner.Should().NotBeNull(
            "the probe must be scoped to claimants of THIS container, so unrelated secure records — however "
            + "many — cannot fill the page and turn every lookup into a refusal");
        owner!.RecordId.Should().Be(RecordId);
    }

    [Fact(DisplayName = "Task 075 reverse (N-2): a PADDED non-secure claimant is still detected as co-mingling")]
    public async Task Reverse_PaddedNonSecureClaimant_IsDetected()
    {
        // N-2 regression. The co-mingling probe originally filtered `container Equal <trimmed>` with
        // ColumnSet(false) — verbatim the C-1 defect, mirrored onto the detector. A non-secure record stamped
        // "  b!x  " sharing a secure record's b!x was invisible, so nonSecureClaimantCount stayed 0, the
        // ambiguity refusal never fired, and the reverse lookup named the secure record as SOLE owner of a
        // co-mingled container. Fail-open on exactly the condition this wave exists to detect.
        var resolver = Build(
            securable: [SecureProjectEntity],
            explicitClaimants:
            [
                new Claimant(SecureProjectEntity, RecordId, true, OwnContainer),
                new Claimant(SecureProjectEntity, Guid.NewGuid(), false, $"  {OwnContainer}  ")
            ]);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_ambiguous");
    }

    [Fact(DisplayName = "Task 075 reverse (N-3): a NULL-flagged non-secure claimant is still detected as co-mingling")]
    public async Task Reverse_NullFlaggedNonSecureClaimant_IsDetected()
    {
        // N-3 regression. `sprk_issecure NotEqual true` is SQL `<> 1`, and `NULL <> 1` is UNKNOWN, so rows
        // with a NULL flag were EXCLUDED from the co-mingling probe. Those rows are legitimate and expected —
        // Dataverse does not back-fill a Two Options column on existing rows, and field-level security
        // returns the row with the attribute masked rather than erroring. A second, independent blind spot in
        // the same detector.
        var resolver = Build(
            securable: [SecureProjectEntity],
            explicitClaimants:
            [
                new Claimant(SecureProjectEntity, RecordId, true, OwnContainer),
                new Claimant(SecureProjectEntity, Guid.NewGuid(), null, OwnContainer)
            ]);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_ownership_ambiguous");
    }

    [Fact(DisplayName = "Task 075 (N-4): a typed ObjectDoesNotExist fault becomes the documented 404")]
    public async Task RecordNotFound_IsClassifiedFromTheTypedFault()
    {
        var entityService = new Mock<IGenericEntityService>();
        entityService.Setup(s => s.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969 },
                // Deliberately NOT an English "does not exist" message: the classification must come from the
                // error code, because Dataverse fault messages are localized and the old substring match
                // silently stopped working on a non-English org.
                new FaultReason("Die angeforderte Entität existiert nicht.")));

        var resolver = Build(securable: [SecureProjectEntity], entityService: entityService.Object);

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, SharedBuContainer);

        (await act.Should().ThrowAsync<SdapProblemException>())
            .Which.Code.Should().Be("container_record_not_found");
    }

    [Fact(DisplayName = "Task 075 (N-4): a schema/FLS 'attribute was not found' fault is NOT mis-reported as a missing record")]
    public async Task AttributeNotFoundFault_IsNotMisclassifiedAsRecordNotFound()
    {
        // The over-breadth half of N-4. "Attribute sprk_issecure was not found" is a schema or field-level
        // security error — precisely the masked-attribute case the absent-flag warning exists to surface —
        // and reporting it to an operator as "the record does not exist" misdiagnoses it. It must propagate.
        var entityService = new Mock<IGenericEntityService>();
        entityService.Setup(s => s.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147217149 },
                new FaultReason("Attribute sprk_issecure was not found in the metadata cache.")));

        var resolver = Build(securable: [SecureProjectEntity], entityService: entityService.Object);

        var act = async () => await resolver.ResolveForRecordAsync(
            SecureProjectEntity, RecordId, SharedBuContainer);

        await act.Should().ThrowAsync<FaultException<OrganizationServiceFault>>(
            "a schema or field-level-security fault must propagate, not be relabelled as a missing record");
    }

    [Fact(DisplayName = "Task 075 reverse: a blank container id resolves to null without querying")]
    public async Task Reverse_BlankContainerId_ResolvesToNull()
    {
        var entityService = new Mock<IGenericEntityService>();
        var resolver = Build(securable: [SecureProjectEntity], entityService: entityService.Object);

        (await resolver.ResolveOwningRecordAsync("   ")).Should().BeNull();

        entityService.Verify(
            s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    // ============================================================================================
    // Builders
    // ============================================================================================

    // ============================================================================================
    // #3980 — a securable table WITHOUT sprk_containerid (sprk_ipright, sprk_ipfamily)
    // ============================================================================================

    private const string NoContainerTable = "sprk_ipright";

    /// <summary>
    /// A Dataverse double that FAULTS, as live dev does, on any query or read that names sprk_containerid on
    /// <see cref="NoContainerTable"/>, and answers the reverse probes for one secure project claiming
    /// <see cref="OwnContainer"/>. Records every table queried and every column set read.
    /// </summary>
    private static Mock<IGenericEntityService> FaultingWithoutTheColumn(
        List<string> queried, List<string[]> readColumns, Entity? record = null, string table = NoContainerTable)
    {
        var noContainerTable = table;
        static Exception Fault(string table) => new FaultException(
            $"'{table}' entity doesn't contain attribute with Name = 'sprk_containerid' and NameMapping = 'Logical'.");

        var svc = new Mock<IGenericEntityService>();
        svc.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                queried.Add(query.EntityName);
                if (query.EntityName == noContainerTable)
                {
                    return Task.FromException<EntityCollection>(Fault(query.EntityName));
                }

                var collection = new EntityCollection();
                var isSecureProbe = query.Criteria.Filters.Count == 0; // pass 2 carries the nested Or on the flag
                if (query.EntityName == SecureProjectEntity && isSecureProbe)
                {
                    collection.Entities.Add(new Entity(SecureProjectEntity, RecordId)
                    {
                        ["sprk_issecure"] = true,
                        ["sprk_containerid"] = OwnContainer,
                    });
                }

                return Task.FromResult(collection);
            });
        svc.Setup(s => s.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid _, string[] columns, CancellationToken _) =>
            {
                readColumns.Add(columns);
                return table == noContainerTable && columns.Contains("sprk_containerid")
                    ? Task.FromException<Entity>(Fault(table))
                    : Task.FromResult(record!);
            });
        return svc;
    }

    [Fact(DisplayName = "#3980 reverse: a securable table without sprk_containerid is never queried, and the owner still resolves")]
    public async Task Reverse_SkipsASecurableTableWithoutTheContainerColumn()
    {
        var queried = new List<string>();
        var resolver = Build(
            securable: [SecureProjectEntity, NoContainerTable],
            noContainerColumn: [NoContainerTable],
            entityService: FaultingWithoutTheColumn(queried, []).Object);

        var owner = await resolver.ResolveOwningRecordAsync(OwnContainer);

        owner.Should().NotBeNull();
        owner!.EntityLogicalName.Should().Be(SecureProjectEntity);
        queried.Should().NotContain(NoContainerTable,
            "the table cannot claim a container, and a query naming the column on it faults (live dev, 255 faults)");
        queried.Should().Contain(SecureProjectEntity);
    }

    [Fact(DisplayName = "#3980 reverse control: a securable table that DOES carry sprk_containerid is still queried")]
    public async Task Reverse_StillQueriesASecurableTableWithTheContainerColumn()
    {
        var queried = new List<string>();
        var resolver = Build(
            securable: [SecureProjectEntity, "sprk_matter"],
            noContainerColumn: [],
            entityService: FaultingWithoutTheColumn(queried, []).Object);

        (await resolver.ResolveOwningRecordAsync(OwnContainer))!.EntityLogicalName.Should().Be(SecureProjectEntity);

        queried.Should().Contain("sprk_matter",
            "a securable table with the column can claim a container; skipping it would hide a claimant");
    }

    [Fact(DisplayName = "#3980 reverse: when which tables own a container cannot be read, the lookup propagates — never 'unowned'")]
    public async Task Reverse_ContainerOwnerCatalogFailure_Propagates()
    {
        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { SecureProjectEntity }));
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("metadata unavailable (test)"));
        var resolver = new RecordContainerResolver(
            registry.Object, new Mock<IGenericEntityService>(MockBehavior.Strict).Object, NullLogger<RecordContainerResolver>.Instance);

        var act = async () => await resolver.ResolveOwningRecordAsync(OwnContainer);

        await act.Should().ThrowAsync<InvalidOperationException>(
            "an unanswerable ownership question must not read as 'no secure record owns this container'");
    }

    /// <summary>A securable table without <c>sprk_containerid</c> that is NOT an IP table (spaarke-ip-module-r1 task 032c,
    /// uac-r2 review item 6): the IP tables now refuse with their own code first, so the generic "cannot hold stored content"
    /// branch is asserted on a synthetic table — any future securable table without the column reaches it.</summary>
    private const string SyntheticNoContainerTable = "sprk_containerlesstable";

    [Theory(DisplayName = "#3980 forward: a SECURE record on a table without sprk_containerid fails closed, and the column is never read")]
    [InlineData(SyntheticNoContainerTable)]
    [InlineData(NoContainerTable)]
    public async Task Forward_SecureRecordOnATableWithoutTheColumn_FailsClosed(string table)
    {
        var reads = new List<string[]>();
        var record = new Entity(table, RecordId) { ["sprk_issecure"] = true };
        var resolver = Build(
            securable: [SecureProjectEntity, table],
            noContainerColumn: [table],
            entityService: FaultingWithoutTheColumn([], reads, record, table).Object);

        var act = async () => await resolver.ResolveForRecordAsync(
            table, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        var ex = await act.Should().ThrowAsync<SdapProblemException>(
            "a secure record with no container of its own is refused; a shared fallback must never be used");
        if (table == NoContainerTable)
        {
            // spaarke-ip-module-r1 task 032c: an IP table (the right) refuses with the secure IP family code.
            ex.Which.Code.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode);
        }
        else
        {
            ex.Which.Code.Should().Be("secure_record_container_missing");
            ex.Which.Detail.Should().Contain("cannot hold stored content");
        }

        ex.Which.Detail.Should().NotContain("Provision", "never send the caller after a container that cannot exist");
        reads.Should().NotBeEmpty().And.OnlyContain(columns => !columns.Contains("sprk_containerid"));

        var own = await resolver.ResolveOwnContainerAsync(table, RecordId);
        own.Outcome.Should().NotBe(ContainerDecisionOutcome.ResolvedSecure);
        own.ContainerId.Should().BeNull();
    }

    [Fact(DisplayName = "#3980 forward control: a NON-secure record on a table without sprk_containerid takes its fallback")]
    public async Task Forward_NonSecureRecordOnATableWithoutTheColumn_TakesTheFallback()
    {
        // spaarke-ip-module-r1 task 032c: a right names its family (FR-09), and the walk reads that family (also without the
        // column) for its flag and business unit; this double answers every read with the same row.
        var family = Guid.Parse("032c0000-0000-4000-8000-000000003980");
        var record = new Entity(NoContainerTable, RecordId)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", Guid.Parse("032c0000-0000-4000-8000-000000003981")),
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", family),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family),
        };
        var resolver = Build(
            securable: [SecureProjectEntity, NoContainerTable, "sprk_ipfamily"],
            noContainerColumn: [NoContainerTable, "sprk_ipfamily"],
            entityService: FaultingWithoutTheColumn([], [], record).Object);

        var decision = await resolver.ResolveForRecordAsync(
            NoContainerTable, RecordId, nonSecureFallbackContainerId: SharedBuContainer);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        decision.ContainerId.Should().Be(SharedBuContainer);
    }

    private static Entity Row(bool isSecure, string? containerId)
    {
        var row = new Entity(SecureProjectEntity, RecordId)
        {
            ["sprk_issecure"] = isSecure
        };

        if (containerId is not null)
        {
            row["sprk_containerid"] = containerId;
        }

        return row;
    }

    /// <summary>
    /// A claimant of a container, in the shape the reverse-lookup probes actually see.
    /// </summary>
    /// <param name="Entity">Entity logical name.</param>
    /// <param name="Id">Record id.</param>
    /// <param name="Flag">
    /// The <c>sprk_issecure</c> value. <c>null</c> means the attribute is ABSENT on the returned row — a NULL
    /// flag, which is what Dataverse returns for an unset Two Options column and for a field-level-security
    /// masked value. That is exactly the shape a <c>NotEqual true</c>-only filter silently excludes.
    /// </param>
    /// <param name="Stored">The stored <c>sprk_containerid</c> value, verbatim (may be padded).</param>
    private sealed record Claimant(string Entity, Guid Id, bool? Flag, string Stored);

    /// <summary>
    /// Evaluates the query's real <c>sprk_issecure</c> conditions against a row's flag value under SQL
    /// three-valued logic, so the double reflects what Dataverse would return rather than what the probe was
    /// intended to mean.
    ///
    /// <para>The load-bearing rule is <c>NotEqual</c>: it maps to SQL <c>&lt;&gt; 1</c>, and <c>NULL &lt;&gt;
    /// 1</c> is UNKNOWN, so a NULL-flagged row is EXCLUDED by it. Modelling that is what makes the N-3
    /// regression test bite instead of passing vacuously.</para>
    /// </summary>
    private static bool FlagConditionsMatch(QueryExpression query, bool? flag)
    {
        const string flagAttribute = "sprk_issecure";

        static bool Satisfies(ConditionExpression condition, bool? flag) => condition.Operator switch
        {
            // NULL = 1 is UNKNOWN → excluded.
            ConditionOperator.Equal => flag.HasValue && flag.Value == (bool)condition.Values[0],

            // NULL <> 1 is UNKNOWN → excluded. THE N-3 SEMANTIC.
            ConditionOperator.NotEqual => flag.HasValue && flag.Value != (bool)condition.Values[0],

            ConditionOperator.Null => !flag.HasValue,

            _ => throw new InvalidOperationException(
                $"The test double does not model ConditionOperator.{condition.Operator} on {flagAttribute}. "
                + "Add it rather than defaulting, or a query change will silently stop being verified.")
        };

        var topLevel = query.Criteria.Conditions
            .Where(c => c.AttributeName == flagAttribute)
            .ToList();

        // Top-level flag conditions are ANDed (the secure probe's `flag Equal true`).
        if (topLevel.Any(c => !Satisfies(c, flag)))
        {
            return false;
        }

        // Nested filters are the co-mingle probe's Or group.
        foreach (var nested in query.Criteria.Filters)
        {
            var conditions = nested.Conditions.Where(c => c.AttributeName == flagAttribute).ToList();
            if (conditions.Count == 0)
            {
                continue;
            }

            var satisfied = nested.FilterOperator == LogicalOperator.Or
                ? conditions.Any(c => Satisfies(c, flag))
                : conditions.All(c => Satisfies(c, flag));

            if (!satisfied)
            {
                return false;
            }
        }

        // Guard against a probe that carries no flag condition at all — that would make both passes see every
        // row and the secure/non-secure split would stop being tested.
        if (topLevel.Count == 0 && query.Criteria.Filters.Count == 0)
        {
            throw new InvalidOperationException(
                $"A reverse-lookup probe carried NO {flagAttribute} condition. "
                + "Both passes would then see every row and the secure/non-secure split would be untested.");
        }

        return true;
    }

    /// <summary>
    /// Evaluates the query's real <c>sprk_containerid</c> condition against a row's stored value, honouring
    /// the operator the resolver actually used.
    ///
    /// <para><b>Why this evaluates rather than assumes.</b> An earlier version looked only for a
    /// <c>Like</c> condition and fell back to "match everything" when it found none. That made the N-2 test
    /// pass VACUOUSLY: reverting the co-mingle probe to <c>Equal</c> removed the Like, the fallback matched
    /// every row, and the padded claimant was still "detected" — so the perturbation did not bite. A double
    /// that defaults to permissive cannot test a filter.</para>
    ///
    /// <para><c>Like</c> is mirrored as a substring match after unescaping the bracket forms the resolver
    /// applies (<c>[_]</c> → <c>_</c>), because that is what T-SQL <c>LIKE '%…%'</c> means — deliberately
    /// WIDER than the answer, with the resolver's code-side trim-compare as the authority. <c>Equal</c> is
    /// mirrored as an exact, UNTRIMMED comparison, which is precisely why it misses a padded stored value.
    /// </para>
    /// </summary>
    private static bool ContainerConditionMatches(QueryExpression query, string stored)
    {
        const string containerAttribute = "sprk_containerid";

        // Only TOP-LEVEL container conditions are ANDed. Flattening the nested filters in here would
        // silently mis-model the day a container condition lands inside the Or group, because ANDing the
        // members of an Or is simply wrong. FlagConditionsMatch already honours FilterOperator; rather than
        // duplicate that for a case no probe produces, this throws — a silent mis-model is what this double
        // has repeatedly been caught doing.
        var nestedContainer = query.Criteria.Filters
            .SelectMany(f => f.Conditions)
            .Where(c => c.AttributeName == containerAttribute)
            .ToList();

        if (nestedContainer.Count > 0)
        {
            throw new InvalidOperationException(
                $"A {containerAttribute} condition appeared inside a NESTED filter. This double models only "
                + "top-level container conditions (ANDed). Extend it to honour FilterOperator before moving "
                + "a container condition into an Or group, or the filter will stop being verified.");
        }

        var conditions = query.Criteria.Conditions
            .Where(c => c.AttributeName == containerAttribute)
            .ToList();

        if (conditions.Count == 0)
        {
            throw new InvalidOperationException(
                $"A reverse-lookup probe carried NO {containerAttribute} condition. The probe would then "
                + "return 'any N secure records' rather than claimants of the queried container — the N-1 "
                + "defect — so the double refuses to model it as a match-all.");
        }

        foreach (var condition in conditions)
        {
            var value = condition.Values.FirstOrDefault() as string ?? string.Empty;

            var matches = condition.Operator switch
            {
                ConditionOperator.Like => stored.Contains(
                    value.Trim('%')
                        .Replace("[_]", "_", StringComparison.Ordinal)
                        .Replace("[%]", "%", StringComparison.Ordinal)
                        .Replace("[[]", "[", StringComparison.Ordinal),
                    StringComparison.Ordinal),

                // Exact and UNTRIMMED — this is the operator whose use on a padded stored value is the bug.
                ConditionOperator.Equal => string.Equals(stored, value, StringComparison.Ordinal),

                // NotNull / Null are deliberately NOT modelled: neither probe emits them on the container
                // column any more, so an arm for them would be dead code that quietly asserts nothing. If a
                // probe starts emitting one, this throws — the correct, loud outcome.
                _ => throw new InvalidOperationException(
                    $"The test double does not model ConditionOperator.{condition.Operator} on "
                    + $"{containerAttribute}. Add it rather than defaulting, or a query change will silently "
                    + "stop being verified.")
            };

            if (!matches)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes the simple tuple form plus any explicit <see cref="Claimant"/> rows into one list.
    ///
    /// <para>It deliberately does NOT decide which probe a row belongs to. Routing is done purely by
    /// evaluating the query's real conditions (<see cref="FlagConditionsMatch"/> /
    /// <see cref="ContainerConditionMatches"/>), so there is no discriminator to mis-key — an earlier
    /// version pre-computed the answer here, and that is exactly what made the N-2 and N-3 regressions
    /// pass vacuously.</para>
    /// </summary>
    private static List<Claimant> ExpandClaimants(
        (string Entity, Guid Id, bool IsSecure)[]? simple,
        Claimant[]? explicitRows,
        string stored)
    {
        var result = new List<Claimant>();

        foreach (var (entity, id, isSecure) in simple ?? [])
        {
            result.Add(new Claimant(entity, id, isSecure, stored));
        }

        result.AddRange(explicitRows ?? []);

        return result;
    }

    private static RecordContainerResolver Build(
        string[] securable,
        Entity? record = null,
        (string Entity, Guid Id, bool IsSecure)[]? claimants = null,
        IGenericEntityService? entityService = null,
        string? storedContainerOverride = null,
        Claimant[]? explicitClaimants = null,
        string[]? extraKnownEntities = null,
        string[]? noContainerColumn = null)
    {
        var registry = new Mock<ISecurableEntityRegistry>();
        var set = new HashSet<string>(securable.Select(s => s.ToLowerInvariant()), StringComparer.Ordinal);

        // #3980: the securable tables that carry sprk_containerid. Every securable root does; a table named in
        // noContainerColumn (sprk_ipright, sprk_ipfamily on live dev) does not.
        var containerOwners = new HashSet<string>(set, StringComparer.Ordinal);
        containerOwners.ExceptWith((noContainerColumn ?? []).Select(s => s.ToLowerInvariant()));
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlySet<string>>(containerOwners));

        // Task 151: the org's entity catalog, keyed on LOGICAL names only — exactly as the production registry
        // is (it is built from metadata LogicalName). An alias ("project") or an entity SET name
        // ("sprk_projects") is therefore NOT known to this double, so a resolver that stopped mapping aliases
        // would see its alias tests refused, and one that stopped asking would see its unknown-name tests pass
        // through to a decision. The securable set is a subset, as in production (one query yields both).
        var known = new HashSet<string>(OrgEntityLogicalNames, StringComparer.Ordinal);
        known.UnionWith(set);
        known.UnionWith(extraKnownEntities ?? []);

        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlySet<string>>(set));
        registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, CancellationToken _) => Task.FromResult(TestEntityCatalog.Classify(entity, set, known)));

        var svcMock = entityService is null ? new Mock<IGenericEntityService>() : null;
        var svc = entityService ?? svcMock!.Object;

        if (svcMock is not null)
        {
            svcMock.Setup(s => s.RetrieveAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(record!));

            // The reverse direction issues TWO queries per securable entity (the C-2 fix), so this double
            // must answer them SEPARATELY — a blended collection would pass against the very truncation bug
            // the split exists to remove.
            //
            //   pass 1, secure probe    — filters sprk_issecure == true AND container LIKE …
            //   pass 2, co-mingle probe — filters container LIKE … AND a NESTED Or on the flag
            //
            // DISCRIMINATED ON THE NESTED FILTER, deliberately not on the ColumnSet. Both probes now select
            // sprk_containerid — they must, because the LIKE filter is wider than the answer and the exact
            // compare happens in code — so a ColumnSet-based discriminator would silently route both queries
            // to the same branch and the suite would mis-report. The nested Or is unique to pass 2 and is
            // load-bearing there (it is the NULL-flag fix), so it is a stable key.
            var stored = storedContainerOverride ?? OwnContainer;

            svcMock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    var collection = new EntityCollection();

                    // TopCount IS HONOURED, and that is the D-1 fix.
                    //
                    // Without it the double returned every matching row, so both
                    // container_ownership_indeterminate tests passed only because the fixture happened to
                    // supply exactly ClaimantProbeLimit rows. Deleting the cap from the production query
                    // outright would NOT have turned them red: Dataverse would return up to 5000, the double
                    // would still return the 25 supplied, and Count >= limit would still fire. The refusal's
                    // whole correctness rests on the cap being applied, and nothing pinned it — the count
                    // check and the cap read the same constant, so the test could not tell "the page filled"
                    // from "there are 25 rows".
                    var page = 0;
                    var cap = query.TopCount ?? int.MaxValue;

                    foreach (var claimant in ExpandClaimants(claimants, explicitClaimants, stored))
                    {
                        if (page >= cap)
                        {
                            break;
                        }

                        // Evaluate the query's ACTUAL flag conditions against the row, under SQL three-valued
                        // logic — do NOT assume what the probe "means".
                        //
                        // An earlier version of this double classified rows by `Flag == true` and routed them
                        // to pass 1 / pass 2 accordingly. That made the N-3 test pass VACUOUSLY: reverting the
                        // nested Or to `NotEqual true` alone changed the query but not the double, so the
                        // NULL-flag row still reached the co-mingling probe and the perturbation did not bite.
                        // Modelling `NULL <> 1 → UNKNOWN → excluded` is the whole point of that test.
                        if (!FlagConditionsMatch(query, claimant.Flag))
                        {
                            continue;
                        }

                        // The LIKE filter is also mirrored, because it is wider than the answer: it matches a
                        // superstring, and the resolver's code-side compare is what narrows it. A double that
                        // pre-filtered exactly would hide whether that compare exists at all.
                        if (!ContainerConditionMatches(query, claimant.Stored))
                        {
                            continue;
                        }

                        var row = new Entity(claimant.Entity, claimant.Id);

                        // A NULL flag is represented by the attribute being ABSENT, which is how Dataverse
                        // returns an unset Two Options column — and is exactly the shape the NotEqual-only
                        // filter used to exclude.
                        if (claimant.Flag.HasValue)
                        {
                            row["sprk_issecure"] = claimant.Flag.Value;
                        }

                        row["sprk_containerid"] = claimant.Stored;

                        collection.Entities.Add(row);
                        page++;
                    }

                    return Task.FromResult(collection);
                });
        }

        return new RecordContainerResolver(registry.Object, svc, NullLogger<RecordContainerResolver>.Instance);
    }
}
