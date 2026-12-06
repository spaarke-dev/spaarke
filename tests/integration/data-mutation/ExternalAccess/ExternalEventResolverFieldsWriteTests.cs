// field-mapping-server-write-path-r1 task 077 (#2686) — the external event create writes the ADR-024 resolver fields.
//
// POST /api/v1/external/{projects|matters|workassignments}/{id}/events created sprk_event with the root's regarding lookup
// only. The four resolver fields (sprk_regardingrecordid / …name / …url / sprk_RegardingRecordType) were never written, so
// an externally created event was missed by every read keyed on them (GET /api/v1/events?regardingRecordId=…), although
// the internal event create and the external to-do create both write them.
//
// Rule: the event create sends ONE POST carrying the root bind and the four fields together (never a follow-up PATCH),
// naming the route root's own table; a missing record-type row leaves only the type bind out (one warning); a record-type
// read that FAILS refuses the create; and a request the builder refuses costs no Dataverse call at all.
// Run against the pre-077 code, the POST-body tests fail (no resolver field is sent, no record-type read is made).

using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

[Trait("status", "task-077-field-mapping-server-write-path-r1")]
[Trait("category", "external-access")]
public sealed class ExternalEventResolverFieldsWriteTests
{
    private static readonly Guid RootId = Guid.Parse("a0770000-0000-4000-8000-0000000000e1");
    private static readonly Guid Team = Guid.Parse("a0770000-0000-4000-8000-0000000000e2");
    private static readonly Guid TypeRef = Guid.Parse("a0770000-0000-4000-8000-0000000000e3");
    private static readonly Guid Contact = Guid.Parse("a0770000-0000-4000-8000-0000000000e4");

    public static TheoryData<ExternalDataService.TodoRootKind, string> Roots() => new()
    {
        { ExternalDataService.TodoRootKind.Project, "sprk_project" },
        { ExternalDataService.TodoRootKind.Matter, "sprk_matter" },
        { ExternalDataService.TodoRootKind.WorkAssignment, "sprk_workassignment" },
    };

    private static CreateExternalEventRequest ValidRequest() =>
        new() { SprkName = "Hearing", SprkDuedate = "2026-12-01", EventTypeId = EventTypeRef.Task };

    private static CallerPrincipal Creator() => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = Contact,
        Email = "external.user@example.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    // ── One POST: the root bind and all four fields together, no PATCH ─────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task CreateEvent_SendsOnePost_CarryingTheRootBindAndTheFourResolverFields_AndNoPatch(
        ExternalDataService.TodoRootKind kind, string table)
    {
        var binding = ExternalDataService.TryGetRootBinding(kind)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row);

        await service.CreateEventAsync(kind, RootId, ValidRequest(), Team, Creator());

        wire.Requests.Select(r => r.Method).Should().NotContain(HttpMethod.Patch, "the fields are never a follow-up PATCH");
        var posts = wire.Requests.Where(r => r.Method == HttpMethod.Post).ToList();
        posts.Should().ContainSingle("one create request");
        posts[0].Url.Should().EndWith("/sprk_events");
        wire.Requests.Last().Method.Should().Be(HttpMethod.Post, "the reads come first; nothing is sent after the create");

        var body = Parse(posts[0].Body!);
        var id = RootId.ToString("D").ToLowerInvariant();
        body[binding.BindKey].Should().Be($"/{binding.EntitySet}({RootId})");
        body["sprk_regardingrecordid"].Should().Be(id);
        body["sprk_regardingrecordname"].Should().Be("The Root");
        body["sprk_regardingrecordurl"].Should().Be($"/main.aspx?pagetype=entityrecord&etn={table}&id={id}");
        body["sprk_RegardingRecordType@odata.bind"].Should().Be($"/sprk_recordtype_refs({TypeRef})");
        body.Keys.Count(k => k.StartsWith("sprk_Regarding", StringComparison.OrdinalIgnoreCase)
                             && k.EndsWith("@odata.bind", StringComparison.Ordinal)
                             && !k.StartsWith("sprk_RegardingRecordType", StringComparison.Ordinal))
            .Should().Be(1, "exactly one parent bind");

        // The record type was asked for the ROUTE root's own table.
        wire.Requests.Should().Contain(r => r.Method == HttpMethod.Get
            && Uri.UnescapeDataString(r.Url).Contains("/sprk_recordtype_refs?")
            && Uri.UnescapeDataString(r.Url).Contains($"sprk_recordlogicalname eq '{table}'"));
    }

    [Fact]
    public async Task CreateEvent_WhenNoRecordTypeRowIsConfigured_WritesTheThreeTextFields_NoTypeBind_AndOneWarning()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, log) = NewService(binding, recordType: RecordTypeAnswer.None);

        await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body.Should().ContainKeys("sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl");
        body.Should().NotContainKey("sprk_RegardingRecordType@odata.bind");
        log.Warnings.Should().ContainSingle(w => w.Contains("sprk_recordtype_ref not found for entity 'sprk_matter'"));
    }

    [Fact]
    public async Task CreateEvent_WhenTheRecordTypeReadFails_RefusesTheCreate_AndPostsNothing()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Fault);

        var act = () => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());

        var refused = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refused.StatusCode.Should().Be(503);
        refused.Code.Should().Be("event_record_type_unreadable", "an event refusal must not report a to-do failure");
        refused.Title.Should().NotContainEquivalentOf("to-do");
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post,
            "an unreadable record type is not an absent one: the create is never written without its type bind");
    }

    // ── #1409: a root-name read that fails refuses the create; a 404 does not ──────────────────────────────────

    [Theory]
    [InlineData(RootAnswer.Fault)]
    [InlineData(RootAnswer.Transport)]
    public async Task CreateEvent_WhenTheRootNameReadFails_RefusesTheCreate_AndPostsNothing(RootAnswer root)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row, root);

        var act = () => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());

        var refused = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refused.StatusCode.Should().Be(503);
        refused.Code.Should().Be("event_root_unreadable");
        refused.Title.Should().NotContainEquivalentOf("to-do");
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post,
            "an unreadable root is not a nameless one: the create is never written with an empty regarding name");
    }

    [Fact]
    public async Task CreateEvent_WhenTheRootIsNotFound_ProceedsWithAnEmptyRegardingName()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row, RootAnswer.NotFound);

        await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body["sprk_regardingrecordname"].Should().Be(string.Empty, "a 404 keeps the empty name; only a failed read refuses");
    }

    // ── DI-058 (#3600): the fifth ADR-024 resolver field, the root's reference number ──────────────────────────
    //
    // The number column is the one the root's sprk_recordtype_ref row names in sprk_regardingrecordnumberfield; it is read in
    // the SAME single read of the root that gives the display name (no extra round trip) and written in the same create POST.
    // A root whose catalog row names no number column, or whose number is empty, writes nothing for the field.

    public static TheoryData<ExternalDataService.TodoRootKind, string> RootsWithNumberColumns() => new()
    {
        { ExternalDataService.TodoRootKind.Project, "sprk_projectnumber" },
        { ExternalDataService.TodoRootKind.Matter, "sprk_matternumber" },
        { ExternalDataService.TodoRootKind.WorkAssignment, "sprk_workassignmentnumber" },
    };

    private static CreateExternalTodoRequest ValidTodo() => new() { SprkName = "Respond", SprkDuedate = "2026-12-01" };

    [Theory]
    [MemberData(nameof(RootsWithNumberColumns))]
    public async Task CreateEvent_WritesTheRootsReferenceNumber_ReadInTheSameRootRead(
        ExternalDataService.TodoRootKind kind, string numberField)
    {
        var binding = ExternalDataService.TryGetRootBinding(kind)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.Row, numberField: numberField, number: "REF-0042");

        await service.CreateEventAsync(kind, RootId, ValidRequest(), Team, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body["sprk_regardingrecordnumber"].Should().Be("REF-0042");
        RootReads(wire, binding).Should().ContainSingle("the number rides on the one read of the root, not a second one")
            .Which.Should().Contain($"$select={binding.DisplayNameAttribute},{numberField}");
    }

    [Theory]
    [MemberData(nameof(RootsWithNumberColumns))]
    public async Task CreateTodo_WritesTheRootsReferenceNumber_ReadInTheSameRootRead(
        ExternalDataService.TodoRootKind kind, string numberField)
    {
        var binding = ExternalDataService.TryGetRootBinding(kind)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.Row, numberField: numberField, number: "REF-0042");

        await service.CreateTodoAsync(kind, RootId, ValidTodo(), Team, callerContactId: null, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body["sprk_regardingrecordnumber"].Should().Be("REF-0042");
        RootReads(wire, binding).Should().ContainSingle().Which.Should().Contain($"$select={binding.DisplayNameAttribute},{numberField}");
    }

    [Theory]
    [InlineData("event", "")]
    [InlineData("event", "   ")]
    [InlineData("todo", "")]
    [InlineData("todo", "   ")]
    public async Task Create_WithAnEmptyRootNumber_WritesNoNumberField_AndDoesNotFail(string row, string emptyNumber)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.Row, numberField: "sprk_matternumber", number: emptyNumber);

        if (row == "event")
            await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());
        else
            await service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body.Should().NotContainKey("sprk_regardingrecordnumber");
        body.Should().ContainKeys("sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl");
    }

    [Theory]
    [InlineData("event")]
    [InlineData("todo")]
    public async Task Create_ForARootWhoseCatalogRowNamesNoNumberColumn_WritesNoNumberField_AndSelectsOnlyTheName(string row)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Project)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.Row, numberField: null, number: "IGNORED-1");

        if (row == "event")
            await service.CreateEventAsync(ExternalDataService.TodoRootKind.Project, RootId, ValidRequest(), Team, Creator());
        else
            await service.CreateTodoAsync(ExternalDataService.TodoRootKind.Project, RootId, ValidTodo(), Team, null, Creator());

        Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!).Should().NotContainKey("sprk_regardingrecordnumber");
        RootReads(wire, binding).Should().ContainSingle().Which.Should().EndWith($"$select={binding.DisplayNameAttribute}");
    }

    [Theory]
    [InlineData("event")]
    [InlineData("todo")]
    public async Task Create_WhenNoRecordTypeRowIsConfigured_WritesNoNumberField(string row)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.None, numberField: "sprk_matternumber", number: "REF-1");

        if (row == "event")
            await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());
        else
            await service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!).Should().NotContainKey("sprk_regardingrecordnumber");
    }

    [Theory]
    [InlineData("event", "event_root_unreadable")]
    [InlineData("todo", "todo_root_unreadable")]
    public async Task Create_WhenTheRootReadFails_StillRefuses503WithTheRootCode_AndPostsNothing(string row, string code)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(
            binding, RecordTypeAnswer.Row, RootAnswer.Fault, numberField: "sprk_matternumber", number: "REF-1");

        var act = row == "event"
            ? (Func<Task>)(() => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator()))
            : () => service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        var refused = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refused.StatusCode.Should().Be(503);
        refused.Code.Should().Be(code);
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    // ── The number is display-only: only a 400 on the combined read degrades; everything else keeps the 503 ──────

    [Theory]
    [InlineData("event")]
    [InlineData("todo")]
    public async Task Create_WhenTheCatalogNamesAColumnTheRootLacks_RetriesTheNameAlone_AndCreatesWithoutTheNumber(string row)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, log) = NewService(
            binding, RecordTypeAnswer.Row, RootAnswer.NumberColumnRefused, numberField: "sprk_missingnumber", number: "REF-1");

        if (row == "event")
            await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());
        else
            await service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        var body = Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!);
        body["sprk_regardingrecordname"].Should().Be("The Root", "the name is read on its own after the 400");
        body.Should().NotContainKey("sprk_regardingrecordnumber");
        var reads = RootReads(wire, binding);
        reads.Should().HaveCount(2);
        reads[0].Should().Contain("sprk_missingnumber");
        reads[1].Should().EndWith($"$select={binding.DisplayNameAttribute}");
        log.Warnings.Should().ContainSingle(w => w.Contains("regarding number is left unset") && w.Contains("sprk_missingnumber") && w.Contains("sprk_matter"))
            .Which.Should().NotContain("REF-1", "the warning names the column and table, never a value");
    }

    [Theory]
    [InlineData("event", "event_root_unreadable")]
    [InlineData("todo", "todo_root_unreadable")]
    public async Task Create_WhenTheNameAloneRetryAlsoFails_Is503WithTheRootCode(string row, string code)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(
            binding, RecordTypeAnswer.Row, RootAnswer.BadRequest, numberField: "sprk_matternumber", number: "REF-1");

        var act = row == "event"
            ? (Func<Task>)(() => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator()))
            : () => service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(code);
        RootReads(wire, binding).Should().HaveCount(2, "the one retry, then refuse");
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Theory]
    [InlineData("event", RootAnswer.Fault)]
    [InlineData("event", RootAnswer.Transport)]
    [InlineData("todo", RootAnswer.Fault)]
    [InlineData("todo", RootAnswer.Transport)]
    public async Task Create_WhenTheCombinedReadFailsWithA5xxOrATimeout_Is503_AfterExactlyOneRootRead(string row, RootAnswer failure)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(
            binding, RecordTypeAnswer.Row, failure, numberField: "sprk_matternumber", number: "REF-1");

        var act = row == "event"
            ? (Func<Task>)(() => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator()))
            : () => service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        RootReads(wire, binding).Should().ContainSingle("only a 400 earns the name-alone retry");
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Theory]
    [InlineData("event", "event_root_unreadable")]
    [InlineData("todo", "todo_root_unreadable")]
    public async Task Create_WhenBothTheTypeReadAndTheRootReadFail_TheRootCodeWins(string row, string code)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, RecordTypeAnswer.Fault, RootAnswer.Fault);

        var act = row == "event"
            ? (Func<Task>)(() => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator()))
            : () => service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(code);
        wire.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Theory]
    [InlineData("event", "sprk_matternumber),sprk_secret")]
    [InlineData("event", "sprk_matternumber,sprk_secret")]
    [InlineData("todo", "sprk_matternumber)")]
    [InlineData("todo", "sprk_matternumber&$expand=sprk_secret")]
    public async Task Create_WhenTheCatalogValueIsNotAPlainLogicalName_IsRejected_NothingIsAddedToTheSelect(string row, string hostile)
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, log) = NewService(
            binding, RecordTypeAnswer.Row, numberField: hostile, number: "REF-1");

        if (row == "event")
            await service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidRequest(), Team, Creator());
        else
            await service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, RootId, ValidTodo(), Team, null, Creator());

        RootReads(wire, binding).Should().ContainSingle().Which.Should().EndWith($"$select={binding.DisplayNameAttribute}");
        Parse(wire.Requests.Single(r => r.Method == HttpMethod.Post).Body!).Should().NotContainKey("sprk_regardingrecordnumber");
        log.Warnings.Should().ContainSingle(w => w.Contains("not a plain logical name"));
    }

    private static List<string> RootReads(RecordingHandler wire, ExternalDataService.TodoRootBinding binding) =>
        wire.Requests
            .Where(r => r.Method == HttpMethod.Get && Uri.UnescapeDataString(r.Url).Contains($"/{binding.EntitySet}({RootId})"))
            .Select(r => Uri.UnescapeDataString(r.Url))
            .ToList();

    // ── An invalid request makes no Dataverse call at all ──────────────────────────────────────────────────────

    [Fact]
    public async Task CreateEvent_WithADisallowedStatus_ThrowsBeforeAnyHttpCall()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row);
        var request = new CreateExternalEventRequest
        {
            SprkName = "Hearing",
            SprkDuedate = "2026-12-01",
            EventTypeId = EventTypeRef.Task,
            SprkStatus = 659490002, // Completed — not creatable
        };

        var act = () => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, RootId, request, Team, Creator());

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        wire.Requests.Should().BeEmpty("a request the builder refuses costs no token, no read and no write");
    }

    [Fact]
    public async Task CreateEvent_WithAnEventTypeOutsideTheClosedSet_ThrowsBeforeAnyHttpCall()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.WorkAssignment)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row);
        var request = new CreateExternalEventRequest { SprkName = "x", EventType = "todo" };

        var act = () => service.CreateEventAsync(ExternalDataService.TodoRootKind.WorkAssignment, RootId, request, Team, Creator());

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        wire.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateEvent_ForADenyStateRoot_ThrowsBeforeAnyHttpCall()
    {
        var binding = ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Project)!;
        var (service, wire, _) = NewService(binding, recordType: RecordTypeAnswer.Row);

        var act = () => service.CreateEventAsync(ExternalDataService.TodoRootKind.Ambiguous, RootId, ValidRequest(), Team, Creator());

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        wire.Requests.Should().BeEmpty();
    }

    // ── Wiring ────────────────────────────────────────────────────────────────────────────────────────────────

    private enum RecordTypeAnswer { Row, None, Fault }

    public enum RootAnswer { Name, NotFound, Fault, Transport, NumberColumnRefused, BadRequest }

    private static Dictionary<string, string?> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().ToDictionary(
            p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText());
    }

    private static (ExternalDataService Service, RecordingHandler Wire, ListLogger Log) NewService(
        ExternalDataService.TodoRootBinding binding, RecordTypeAnswer recordType, RootAnswer root = RootAnswer.Name,
        string? numberField = null, string? number = null)
    {
        var wire = new RecordingHandler(request =>
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri);
            if (request.Method == HttpMethod.Post)
                return Json(HttpStatusCode.Created,
                    $"{{\"sprk_eventid\":\"{Guid.NewGuid():D}\",\"sprk_eventname\":\"Hearing\",\"sprk_todoid\":\"{Guid.NewGuid():D}\",\"sprk_name\":\"Respond\"}}");
            if (url.Contains("/sprk_recordtype_refs?"))
            {
                // Like Dataverse, answer the number-field column only when the read selected it.
                var numberFieldJson = numberField is not null && url.Contains("sprk_regardingrecordnumberfield")
                    ? $",\"sprk_regardingrecordnumberfield\":\"{numberField}\""
                    : string.Empty;
                return recordType switch
                {
                    RecordTypeAnswer.Row => Json(HttpStatusCode.OK,
                        $"{{\"value\":[{{\"sprk_recordtype_refid\":\"{TypeRef:D}\",\"sprk_recorddisplayname\":\"Root\"{numberFieldJson}}}]}}"),
                    RecordTypeAnswer.None => Json(HttpStatusCode.OK, "{\"value\":[]}"),
                    _ => Json(HttpStatusCode.InternalServerError, "{}"),
                };
            }
            if (url.Contains($"/{binding.EntitySet}({RootId})"))
            {
                return root switch
                {
                    RootAnswer.NotFound => Json(HttpStatusCode.NotFound, "{}"),
                    RootAnswer.Fault => Json(HttpStatusCode.InternalServerError, "{}"),
                    RootAnswer.Transport => throw new HttpRequestException("connection reset"),
                    RootAnswer.BadRequest => Json(HttpStatusCode.BadRequest, "{}"),
                    // Dataverse refuses a $select naming a column the table lacks (0x80060888): any read that asks for one.
                    RootAnswer.NumberColumnRefused when url.Contains("$select=") && url.Split("$select=")[1].Contains(',')
                        => Json(HttpStatusCode.BadRequest, "{}"),
                    _ => Json(HttpStatusCode.OK,
                        // Like Dataverse, answer a column only when the read selected it.
                        number is not null && numberField is not null && url.Contains($"$select={binding.DisplayNameAttribute},{numberField}")
                            ? $"{{\"{binding.DisplayNameAttribute}\":\"The Root\",\"{numberField}\":\"{number}\"}}"
                            : $"{{\"{binding.DisplayNameAttribute}\":\"The Root\"}}"),
                };
            }
            return Json(HttpStatusCode.NotFound, "{}");
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" })
            .Build();
        var log = new ListLogger();
        var service = new ExternalDataService(new HttpClient(wire), config, new StubCredential(), log);
        return (service, wire, log);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            return respond(request);
        }
    }

    private sealed class ListLogger : ILogger<ExternalDataService>
    {
        public List<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(new AccessToken("test-token", DateTimeOffset.MaxValue));
    }
}
