using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// spaarke-ip-module-r1 task 032c (owner decision 2026-12-09, option 1a; uac-r2 conditions (a) and the multi-root rule): the
/// FAIL-CLOSED cases of IP storage. An ordinary family is an ordinary root (its business unit's container, like a matter); every
/// case below is refused, never given a container, and each refusal is PERMANENT for the inbound processor (an email filed so
/// is skipped, not retried forever):
/// <list type="bullet">
/// <item>a SECURE family or right (option 2b is not built): <c>container_ip_secure_family_not_supported</c>;</item>
/// <item>a family whose <c>owningbusinessunit</c> is absent, or a right naming no single family: <c>container_ancestor_unresolved</c> 409.</item>
/// </list>
/// The multi-root rule is the resolver's existing one for two roots: secure-if-any (a secure matter's own container), two
/// ordinary roots the record's own business unit; a secure family refuses whatever else the record names.
/// </summary>
public partial class ChildRecordContainerResolutionTests
{
    private static readonly Guid IpStorageFamilyId = Guid.Parse("032c0000-0000-0000-0000-0000000000f1");
    private static readonly Guid IpStorageRightId = Guid.Parse("032c0000-0000-0000-0000-0000000000f2");
    private static readonly Guid IpStorageOtherFamilyId = Guid.Parse("032c0000-0000-0000-0000-0000000000f3");

    // ── a SECURE family or right ────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> SecureIpShapes() => new()
    {
        "family asked directly",
        "right asked directly (secure itself)",
        "to-do under the family",
        "to-do under a right of the family",
    };

    [Theory(DisplayName = "Task 032c: a SECURE IP family or right — asked directly or reached by the walk — is refused with container_ip_secure_family_not_supported; no business unit is read")]
    [MemberData(nameof(SecureIpShapes))]
    public async Task ASecureIpFamilyOrRight_IsRefused_IpSecureFamilyNotSupported(string shape)
    {
        var secureRight = shape == "right asked directly (secure itself)";
        var world = new World()
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: !secureRight)
            .WithRow("sprk_ipright", IpStorageRightId,
                [("sprk_familyid", "sprk_ipfamily", IpStorageFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)],
                isSecure: secureRight)
            .WithBusinessUnit(BusinessUnitContainer);
        (string Entity, Guid Id) asked = shape switch
        {
            "family asked directly" => ("sprk_ipfamily", IpStorageFamilyId),
            "right asked directly (secure itself)" => ("sprk_ipright", IpStorageRightId),
            _ => ("sprk_todo", ChildId),
        };
        if (shape == "to-do under the family")
            world.WithRow("sprk_todo", ChildId, [("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)]);
        if (shape == "to-do under a right of the family")
            world.WithRow("sprk_todo", ChildId,
                [("sprk_regardingipright", "sprk_ipright", IpStorageRightId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)]);

        var act = () => world.Resolver().ResolveForRecordAsync(asked.Entity, asked.Id);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>(shape)).Which;
        ex.Code.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode, shape);
        ex.StatusCode.Should().Be(409);
        world.Reads("businessunit").Should().Be(0, "no shared container may be in scope for a secure IP record");
    }

    [Fact(DisplayName = "Task 032c: an inbound email filed under a SECURE IP family is refused with container_ip_secure_family_not_supported, PERMANENT for the inbound processor; never the archive container")]
    public async Task ACommunicationUnderASecureIpFamily_IsRefused_AndThatIsPermanentForTheInboundProcessor()
    {
        var world = new World()
            .WithRow("sprk_communication", CommunicationId, [("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)])
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: true);

        var act = async () => await world.CommunicationResolver().ResolveContainerAsync(CommunicationId, ArchiveContainer);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        ex.Code.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode);
        IncomingCommunicationProcessor.IsPermanentContainerRefusal(ex).Should().BeTrue(
            "no retry changes the answer until option 2b; a transient code would retry the message forever");
        // uac-r2 review item 4: the operator is told why, not sent after a container that cannot exist.
        IncomingCommunicationProcessor.PermanentRefusalRemedy(ex).Should().Contain("option 2b")
            .And.NotContain("Resolve the secure record's container");
    }

    [Fact(DisplayName = "Task 032c (uac-r2 review item 4): every other permanent refusal keeps its remedy — resolve the secure record's container")]
    public void APermanentRefusalOtherThanTheIpCode_KeepsItsRemedy()
    {
        var ex = new SdapProblemException(code: "secure_record_container_missing", title: "t", detail: "d", statusCode: 409);

        IncomingCommunicationProcessor.PermanentRefusalRemedy(ex).Should().Contain("Resolve the secure record's container");
    }

    // ── a SECURE right whose family is ordinary, reached by the walk (uac-r2 review item 5) ─────────────────────────

    [Theory(DisplayName = "Task 032c (uac-r2 review item 5): a To Do or a document under a SECURE right of an ORDINARY family is refused with container_ip_secure_family_not_supported, reached by the walk")]
    [InlineData("to-do")]
    [InlineData("document")]
    public async Task ARecordUnderASecureRightOfAnOrdinaryFamily_IsRefused_IpSecureFamilyNotSupported(string record)
    {
        var world = new World()
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: false)
            .WithRow("sprk_ipright", IpStorageRightId,
                [("sprk_familyid", "sprk_ipfamily", IpStorageFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)],
                isSecure: true)
            .WithRow("sprk_todo", ChildId,
                [("sprk_regardingipright", "sprk_ipright", IpStorageRightId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)])
            .WithRow("sprk_document", IpStorageDocumentId, [("sprk_relatedipright", "sprk_ipright", IpStorageRightId)])
            .WithBusinessUnit(BusinessUnitContainer);

        if (record == "to-do")
        {
            var act = () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

            var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
            ex.Code.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode);
            ex.StatusCode.Should().Be(409);
        }
        else
        {
            var derived = await world.Resolver().DeriveDocumentContainersAsync(IpStorageDocumentId);

            derived.Decided.Should().BeFalse();
            derived.RefusalCode.Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode, derived.Reason);
            derived.AllowedContainers.Should().BeEmpty();
        }

        world.Reads("businessunit").Should().Be(0, "no shared container may be in scope for a record under a secure right");
    }

    // ── a right in a DIFFERENT business unit from its family (uac-r2 review item 2) ─────────────────────────────────

    private static readonly Guid IpStorageRightUnitId = Guid.Parse("032c0000-0000-0000-0000-0000000000b4");
    private const string IpStorageRightUnitContainer = "b!ip-storage-right-own-bu-container-0";
    private static readonly Guid IpStorageDocumentId = Guid.Parse("032c0000-0000-0000-0000-0000000000d4");

    public static TheoryData<string> RecordsOnARightInAnotherUnit() => new() { "right asked directly", "document on the right" };

    [Theory(DisplayName = "Task 032c (uac-r2 review item 2): a right owned in a DIFFERENT business unit from its family resolves ITS OWN unit's container (matter-child parity), after the family is read")]
    [MemberData(nameof(RecordsOnARightInAnotherUnit))]
    public async Task ARightInAnotherBusinessUnit_ResolvesItsOwnUnitsContainer(string shape)
    {
        var world = new World()
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: false) // the world's business unit: BusinessUnitContainer
            .WithRow("sprk_ipright", IpStorageRightId,
                [("sprk_familyid", "sprk_ipfamily", IpStorageFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)],
                isSecure: false, businessUnit: IpStorageRightUnitId)
            .WithRow("sprk_document", IpStorageDocumentId, [("sprk_relatedipright", "sprk_ipright", IpStorageRightId)])
            .WithBusinessUnit(BusinessUnitContainer)
            .WithBusinessUnit(IpStorageRightUnitId, IpStorageRightUnitContainer);

        if (shape == "right asked directly")
        {
            var decision = await world.Resolver().ResolveForRecordAsync("sprk_ipright", IpStorageRightId);

            decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
            decision.ContainerId.Should().Be(IpStorageRightUnitContainer, "the right's own business unit wins, as a matter child's does");
        }
        else
        {
            var derived = await world.Resolver().DeriveDocumentContainersAsync(IpStorageDocumentId);

            derived.Decided.Should().BeTrue(derived.Reason);
            derived.AllowedContainers.Should().Equal(IpStorageRightUnitContainer);
            derived.Allows(BusinessUnitContainer).Should().BeFalse("the family's unit is not the right's");
        }

        world.Reads("sprk_ipfamily").Should().Be(1, "the family is still read for its flag and business unit");
    }

    // ── a family with no readable business unit (uac-r2 condition (a)) ──────────────────────────────────────────────

    public static TheoryData<string> FamilyWithoutBusinessUnitShapes() => new()
    {
        "family asked directly",
        "right asked directly",
        "to-do under the family",
        "to-do under a right of the family",
        "family asked directly, fixed fallback",
    };

    [Theory(DisplayName = "Task 032c (uac-r2 condition (a)): an IP family whose owningbusinessunit is absent — asked directly or reached by the walk — is refused, container_ancestor_unresolved 409; never another container")]
    [MemberData(nameof(FamilyWithoutBusinessUnitShapes))]
    public async Task AnIpFamilyWithNoReadableBusinessUnit_IsRefused(string shape)
    {
        var world = new World()
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: false, businessUnit: Guid.Empty)
            .WithRow("sprk_ipright", IpStorageRightId,
                [("sprk_familyid", "sprk_ipfamily", IpStorageFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)],
                isSecure: false)
            .WithRow("sprk_todo", ChildId,
                shape == "to-do under a right of the family"
                    ? [("sprk_regardingipright", "sprk_ipright", IpStorageRightId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)]
                    : [("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)])
            .WithBusinessUnit(BusinessUnitContainer);
        (string Entity, Guid Id) asked = shape switch
        {
            "right asked directly" => ("sprk_ipright", IpStorageRightId),
            "to-do under the family" or "to-do under a right of the family" => ("sprk_todo", ChildId),
            _ => ("sprk_ipfamily", IpStorageFamilyId),
        };

        Func<Task<ContainerDecision>> act = shape.EndsWith("fixed fallback", StringComparison.Ordinal)
            ? () => world.Resolver().ResolveForRecordAsync(asked.Entity, asked.Id, ArchiveContainer)
            : () => world.Resolver().ResolveForRecordAsync(asked.Entity, asked.Id);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>(shape)).Which;
        ex.Code.Should().Be(RecordContainerResolver.AncestorUnresolvedCode, shape);
        ex.StatusCode.Should().Be(409, "undecidable data, not a failed read: permanent");
        IncomingCommunicationProcessor.IsPermanentContainerRefusal(ex).Should().BeTrue(shape);
        world.Reads("businessunit").Should().Be(0, "no business unit stands in for the family's");
    }

    [Fact(DisplayName = "Task 032c (uac-r2 condition (a)): an inbound email filed under an IP family with no readable business unit is a PERMANENT refusal for the inbound processor")]
    public async Task ACommunicationUnderAnIpFamilyWithNoBusinessUnit_IsAPermanentRefusal()
    {
        var world = new World()
            .WithRow("sprk_communication", CommunicationId, [("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)])
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: false, businessUnit: Guid.Empty);

        var act = async () => await world.CommunicationResolver().ResolveContainerAsync(CommunicationId, ArchiveContainer);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        ex.Code.Should().Be(RecordContainerResolver.AncestorUnresolvedCode);
        ex.StatusCode.Should().Be(409);
        IncomingCommunicationProcessor.IsPermanentContainerRefusal(ex).Should().BeTrue();
    }

    // ── a right whose family cannot be resolved (uac-r2 condition (a)) ──────────────────────────────────────────────

    public static TheoryData<string, string> RightsWithoutOneFamily() => new()
    {
        { "no family", "asked directly" },
        { "no family", "to-do under it" },
        { "two families", "asked directly" },
        { "two families", "to-do under it" },
    };

    [Theory(DisplayName = "Task 032c (uac-r2 condition (a)): an IP right naming no family, or two different ones, is refused — container_ancestor_unresolved 409 — asked directly or under a to-do; never its own business unit's container")]
    [MemberData(nameof(RightsWithoutOneFamily))]
    public async Task AnIpRightWithoutExactlyOneFamily_IsRefused(string family, string asked)
    {
        (string, string, Guid)[] rightLinks = family == "no family"
            ? []
            : [("sprk_familyid", "sprk_ipfamily", IpStorageFamilyId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageOtherFamilyId)];
        var world = new World()
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: false)
            .WithRow("sprk_ipfamily", IpStorageOtherFamilyId, [], isSecure: false)
            .WithRow("sprk_ipright", IpStorageRightId, rightLinks, isSecure: false)
            .WithRow("sprk_todo", ChildId, [("sprk_regardingipright", "sprk_ipright", IpStorageRightId)])
            .WithBusinessUnit(BusinessUnitContainer);

        Func<Task<ContainerDecision>> act = asked == "asked directly"
            ? () => world.Resolver().ResolveForRecordAsync("sprk_ipright", IpStorageRightId)
            : () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>($"{family}, {asked}")).Which;
        ex.Code.Should().Be(RecordContainerResolver.AncestorUnresolvedCode);
        ex.StatusCode.Should().Be(409);
        IncomingCommunicationProcessor.IsPermanentContainerRefusal(ex).Should().BeTrue();
        world.Reads("businessunit").Should().Be(0);
    }

    // ── the multi-root rule: a to-do filed under a matter AND an IP family ──────────────────────────────────────────

    [Theory(DisplayName = "Task 032c (multi-root rule): a to-do under matter M and IP family F follows the resolver's two-root rule — secure-if-any, both ordinary its own business unit; a secure F refuses whatever M is")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ATodoUnderAMatterAndAnIpFamily_FollowsTheTwoRootRule(bool secureMatter, bool secureFamily)
    {
        var world = new World()
            .WithRow("sprk_todo", ChildId,
                [("sprk_regardingmatter", "sprk_matter", MatterId), ("sprk_regardingipfamily", "sprk_ipfamily", IpStorageFamilyId)])
            .WithRoot("sprk_matter", MatterId, isSecure: secureMatter, secureMatter ? RootContainer : null)
            .WithRow("sprk_ipfamily", IpStorageFamilyId, [], isSecure: secureFamily)
            .WithBusinessUnit(BusinessUnitContainer);

        var act = () => world.Resolver().ResolveForRecordAsync("sprk_todo", ChildId);

        if (secureFamily)
        {
            (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code
                .Should().Be(RecordContainerResolver.IpSecureFamilyNotSupportedCode, "a secure family refuses beside any matter");
            world.Reads("businessunit").Should().Be(0);
            return;
        }

        var decision = await act();
        if (secureMatter)
        {
            decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedSecure, "secure-if-any: the matter's own container");
            decision.ContainerId.Should().Be(RootContainer);
            world.Reads("businessunit").Should().Be(0, "no business-unit container is in scope while a secure root decides");
        }
        else
        {
            decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback, "two ordinary roots: the record's own business unit");
            decision.ContainerId.Should().Be(BusinessUnitContainer);
        }

        world.Reads("sprk_ipfamily").Should().Be(1, "the family is walked for its flag and business unit whatever the matter is");
    }
}
