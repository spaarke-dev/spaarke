using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// field-mapping-server-write-path-r1 task 077 (#2686): the external event create's payload carries the four ADR-024
/// resolver fields (<c>sprk_regardingrecordid</c>, <c>sprk_regardingrecordname</c>, <c>sprk_regardingrecordurl</c>,
/// <c>sprk_RegardingRecordType@odata.bind</c>) next to its one root bind, naming the route root's OWN table — so a read keyed
/// on those fields (for example <c>GET /api/v1/events?regardingRecordId=</c>) finds an externally created event.
/// </summary>
/// <remarks>
/// Read from the REAL pure builders (<see cref="ExternalDataService.BuildEventCreatePayload"/>,
/// <see cref="ExternalDataService.BuildTodoCreatePayload"/>) and the one shared writer
/// (<see cref="ExternalDataService.WriteRegardingResolverFields"/>). Before task 077 the event payload carried the root bind
/// only, so every must-fire case here fails against that code. Placement: <c>tests/integration/contract/**</c> (ADR-038, the
/// create's payload contract).
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalEventResolverFieldsContractTests
{
    private static readonly Guid Team = Guid.Parse("a0770000-0000-4000-8000-0000000000aa");
    private static readonly Guid TypeRef = Guid.Parse("a0770000-0000-4000-8000-0000000000bb");
    private static readonly Guid Assignee = Guid.Parse("a0770000-0000-4000-8000-0000000000cc");

    // Upper-case hex in the source GUID literal: the resolver id must still be written lower-case D format.
    private static readonly Guid Project = Guid.Parse("A0770000-0000-4000-8000-0000000000D1");
    private static readonly Guid Matter = Guid.Parse("A0770000-0000-4000-8000-0000000000D2");
    private static readonly Guid WorkAssignment = Guid.Parse("A0770000-0000-4000-8000-0000000000D3");

    /// <summary>Each root: its kind, a record, its own table, and its regarding bind key.</summary>
    public static TheoryData<ExternalDataService.TodoRootKind, Guid, string, string> Roots() => new()
    {
        { ExternalDataService.TodoRootKind.Project, Project, "sprk_project", "sprk_RegardingProject@odata.bind" },
        { ExternalDataService.TodoRootKind.Matter, Matter, "sprk_matter", "sprk_RegardingMatter@odata.bind" },
        { ExternalDataService.TodoRootKind.WorkAssignment, WorkAssignment, "sprk_workassignment", "sprk_RegardingWorkAssignment@odata.bind" },
    };

    private static CreateExternalEventRequest Request() =>
        new() { SprkName = "Hearing", SprkDuedate = "2026-12-01", EventTypeId = EventTypeRef.Task, AssignedToContactId = Assignee };

    private static string[] ParentBinds(IDictionary<string, object?> body) =>
        body.Keys.Where(k => k.StartsWith("sprk_Regarding", StringComparison.OrdinalIgnoreCase)
                             && k.EndsWith("@odata.bind", StringComparison.OrdinalIgnoreCase)
                             && !k.StartsWith("sprk_RegardingRecordType", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    // ── Must fire: the four fields, naming the root's OWN table ─────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Roots))]
    public void EventPayload_CarriesTheFourResolverFields_NamingTheRootsOwnTable(
        ExternalDataService.TodoRootKind kind, Guid rootId, string table, string bindKey)
    {
        var payload = ExternalDataService.BuildEventCreatePayload(kind, rootId, Request(), Team, "The Root", TypeRef);

        var id = rootId.ToString("D").ToLowerInvariant();
        payload["sprk_regardingrecordid"].Should().Be(id);
        payload["sprk_regardingrecordid"].As<string>().Should().MatchRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
            "lower-case D format, as the to-do create and the internal event create write it");
        payload["sprk_regardingrecordname"].Should().Be("The Root");
        payload["sprk_regardingrecordurl"].Should().Be($"/main.aspx?pagetype=entityrecord&etn={table}&id={id}");
        payload["sprk_RegardingRecordType@odata.bind"].Should().Be($"/sprk_recordtype_refs({TypeRef})");

        // The same request carries the one root bind: the fields are never a follow-up write.
        payload[bindKey].Should().Be($"/{ExternalDataService.TryGetRootBinding(kind)!.EntitySet}({rootId})");
    }

    [Theory]
    [InlineData(ExternalDataService.TodoRootKind.Matter, "sprk_matter")]
    [InlineData(ExternalDataService.TodoRootKind.WorkAssignment, "sprk_workassignment")]
    public void EventPayload_OnANonProjectRoot_NeverNamesTheProjectTable(ExternalDataService.TodoRootKind kind, string table)
    {
        var payload = ExternalDataService.BuildEventCreatePayload(kind, Matter, Request(), Team, "The Root", TypeRef);

        payload["sprk_regardingrecordurl"].As<string>().Should().Contain($"etn={table}&")
            .And.NotContain("etn=sprk_project", "a matter or work-assignment event links to its own record, not a project");
    }

    [Fact]
    public void EventPayload_WithNoRootDisplayName_WritesAnEmptyName_NotNull()
    {
        var payload = ExternalDataService.BuildEventCreatePayload(
            ExternalDataService.TodoRootKind.Matter, Matter, Request(), Team, rootDisplayName: null!, TypeRef);

        payload["sprk_regardingrecordname"].Should().Be(string.Empty, "an absent root yields an empty name, as on the to-do path");
    }

    // ── DI-058 (#3600): the fifth ADR-024 resolver field, sprk_regardingrecordnumber ──────────────────────────────

    public static TheoryData<ExternalDataService.TodoRootKind, Guid, string> RootBinds() => new()
    {
        { ExternalDataService.TodoRootKind.Project, Project, "sprk_RegardingProject@odata.bind" },
        { ExternalDataService.TodoRootKind.Matter, Matter, "sprk_RegardingMatter@odata.bind" },
        { ExternalDataService.TodoRootKind.WorkAssignment, WorkAssignment, "sprk_RegardingWorkAssignment@odata.bind" },
    };

    public static TheoryData<ExternalDataService.TodoRootKind, Guid> RootIds() => new()
    {
        { ExternalDataService.TodoRootKind.Project, Project },
        { ExternalDataService.TodoRootKind.Matter, Matter },
        { ExternalDataService.TodoRootKind.WorkAssignment, WorkAssignment },
    };

    [Theory]
    [MemberData(nameof(RootBinds))]
    public void EventPayload_CarriesTheRootsReferenceNumber_ForEachSupportedRoot(
        ExternalDataService.TodoRootKind kind, Guid rootId, string bindKey)
    {
        var payload = ExternalDataService.BuildEventCreatePayload(kind, rootId, Request(), Team, "The Root", TypeRef, "REF-0042");

        payload["sprk_regardingrecordnumber"].Should().Be("REF-0042");
        payload.Should().ContainKey(bindKey, "the number is in the same body as the one root bind");
    }

    [Theory]
    [MemberData(nameof(RootBinds))]
    public void TodoPayload_CarriesTheRootsReferenceNumber_ForEachSupportedRoot(
        ExternalDataService.TodoRootKind kind, Guid rootId, string bindKey)
    {
        var binding = ExternalDataService.TryGetRootBinding(kind)!;

        var payload = ExternalDataService.BuildTodoCreatePayload(
            new CreateExternalTodoRequest { SprkName = "Respond" }, binding, rootId, "The Root", TypeRef, Team, Assignee, "REF-0042");

        payload["sprk_regardingrecordnumber"].Should().Be("REF-0042");
        payload.Should().ContainKey(bindKey);
    }

    [Theory]
    [MemberData(nameof(RootIds))]
    public void Payloads_WithNoRootNumber_LeaveTheNumberFieldOut_AndDoNotThrow(
        ExternalDataService.TodoRootKind kind, Guid rootId)
    {
        var binding = ExternalDataService.TryGetRootBinding(kind)!;
        foreach (var number in new string?[] { null, string.Empty, "   " })
        {
            var @event = ExternalDataService.BuildEventCreatePayload(kind, rootId, Request(), Team, "The Root", TypeRef, number);
            var todo = ExternalDataService.BuildTodoCreatePayload(
                new CreateExternalTodoRequest { SprkName = "Respond" }, binding, rootId, "The Root", TypeRef, Team, Assignee, number);

            @event.Should().NotContainKey("sprk_regardingrecordnumber", $"an empty number ('{number}') writes nothing");
            todo.Should().NotContainKey("sprk_regardingrecordnumber");
            @event.Should().ContainKeys("sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl");
        }
    }

    [Fact]
    public void TheNumber_IsNotAParentBind_AndTheOneParentGuardStillHolds()
    {
        var payload = ExternalDataService.BuildEventCreatePayload(
            ExternalDataService.TodoRootKind.Matter, Matter, Request(), Team, "The Root", TypeRef, "REF-0042");

        ParentBinds(payload).Should().Equal("sprk_RegardingMatter@odata.bind");
        var act = () => ExternalDataService.AssertSingleRegardingLookup(payload);
        act.Should().NotThrow();
    }

    // ── A missing record-type row: three text fields, no type bind, no throw ───────────────────────────────────

    [Theory]
    [MemberData(nameof(Roots))]
    public void EventPayload_WithNoRecordTypeRef_WritesTheThreeTextFields_AndNoTypeBind(
        ExternalDataService.TodoRootKind kind, Guid rootId, string table, string bindKey)
    {
        var act = () => ExternalDataService.BuildEventCreatePayload(kind, rootId, Request(), Team, "The Root", recordTypeRefId: null);

        var payload = act.Should().NotThrow().Subject;
        payload.Should().ContainKeys("sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl");
        payload["sprk_regardingrecordurl"].As<string>().Should().Contain($"etn={table}&");
        payload.Should().NotContainKey("sprk_RegardingRecordType@odata.bind");
        payload.Should().ContainKey(bindKey);
    }

    // ── Must not fire: one parent bind; a second one throws ──────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Roots))]
    public void EventPayload_HasExactlyOneParentBind_BesideTheResolverTypeBind(
        ExternalDataService.TodoRootKind kind, Guid rootId, string table, string bindKey)
    {
        var payload = ExternalDataService.BuildEventCreatePayload(kind, rootId, Request(), Team, "The Root", TypeRef);

        ParentBinds(payload).Should().Equal(new[] { bindKey }, "ONE root, ONE bind (ADR-024) — never a second root");
        payload["sprk_regardingrecordurl"].As<string>().Should().Contain($"etn={table}&", "the fields name the bound root");
        payload.Should().ContainKey("sprk_RegardingRecordType@odata.bind",
            "the resolver's type reference coexists with the parent and is not counted as one");
        var act = () => ExternalDataService.AssertSingleRegardingLookup(payload);
        act.Should().NotThrow();
    }

    [Fact]
    public void EventPayload_GivenASecondParentBind_FailsTheOneParentGuard_WithAMessageThatNamesNoTable()
    {
        var payload = ExternalDataService.BuildEventCreatePayload(
            ExternalDataService.TodoRootKind.Matter, Matter, Request(), Team, "The Root", TypeRef);
        payload.Should().ContainKey("sprk_regardingrecordurl", "the guard is run over the finished body, resolver fields included");
        payload["sprk_regardingproject@odata.bind"] = $"/sprk_projects({Project})"; // wrongly cased: still a parent

        var act = () => ExternalDataService.AssertSingleRegardingLookup(payload);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("ADR-024 violation: a create must set EXACTLY ONE regarding parent lookup, found 2*")
            .Which.Message.Should().NotContain("to-do", "the guard runs on the event create too");
    }

    // ── The to-do payload is unchanged, byte for byte ───────────────────────────────────────────────────────

    [Fact]
    public void TodoPayload_IsByteForByteThePreTask077Payload()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;

        var actual = ExternalDataService.BuildTodoCreatePayload(
            new CreateExternalTodoRequest { SprkName = "Respond", SprkDuedate = "2026-12-01" },
            binding, Matter, "The Matter", TypeRef, Team, Assignee);

        // What the inline block in BuildTodoCreatePayload wrote before task 077, in the same order.
        var id = Matter.ToString("D").ToLowerInvariant();
        var expected = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Respond",
            ["sprk_duedate"] = "2026-12-01",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({Matter})",
            ["sprk_regardingrecordid"] = id,
            ["sprk_regardingrecordname"] = "The Matter",
            ["sprk_regardingrecordurl"] = $"/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={id}",
            ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({TypeRef})",
            [ExternalDataService.OwnerBindKey] = $"/teams({Team})",
            [ExternalDataService.AssignedToBindKey] = $"/contacts({Assignee:D})",
        };

        JsonSerializer.Serialize(actual).Should().Be(JsonSerializer.Serialize(expected),
            "the to-do create posts the same bytes: same keys, same values, same order");
    }

    [Fact]
    public void TheSharedWriter_WritesWhatBothCreatesSend()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.WorkAssignment)!;
        var written = new Dictionary<string, object?>();

        ExternalDataService.WriteRegardingResolverFields(written, binding, WorkAssignment, "The Assignment", TypeRef);

        var todo = ExternalDataService.BuildTodoCreatePayload(
            new CreateExternalTodoRequest { SprkName = "Respond" }, binding, WorkAssignment, "The Assignment", TypeRef, Team);
        var @event = ExternalDataService.BuildEventCreatePayload(
            ExternalDataService.TodoRootKind.WorkAssignment, WorkAssignment, Request(), Team, "The Assignment", TypeRef);

        written.Keys.Should().Equal("sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl",
            "sprk_RegardingRecordType@odata.bind");
        foreach (var (key, value) in written)
        {
            todo[key].Should().Be(value, $"the to-do create writes {key} through the shared writer");
            @event[key].Should().Be(value, $"the event create writes {key} through the shared writer");
        }
    }
}
