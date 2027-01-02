using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using AuthorizationResult = Sprk.Bff.Api.Services.Ai.AuthorizationResult;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// The decisions of <see cref="AiAuthorizationFilter"/> about what a stored session names, asked outside its pipeline: the context of a
/// dispatch into a session the route does not name, the document of a stored draft, and the record of a stored ledger row.
/// </summary>
/// <remarks>
/// The route-level tests of the same checks are contract tests, which the nightly mutation run does not select (alert #1821). The filter
/// and the record evaluator are real; the document decision, the access data, the caller and the file store are stated.
/// </remarks>
[Trait("category", "security-auth")]
public sealed class ChatStoredContextDecisionTests
{
    private const string MatterSet = "sprk_matters";
    private const string Drive = "b!drive";
    private const string Item = "01ITEMABCDEFGHIJKLMNOPQRS";
    private const string Denied = "[AI-AUTH-FILTER] Chat-context DENIED for caller ";

    private readonly string _callerOid = Guid.NewGuid().ToString();
    private readonly Mock<IAiAuthorizationService> _documents = new(MockBehavior.Strict);
    private readonly Mock<IAccessDataSource> _access = new(MockBehavior.Strict);
    private readonly CollectingLoggerProvider _logs = new();
    private NarrowingCallerMode _caller = NarrowingCallerMode.Internal;

    // ── a dispatch into a session the route does not name ─────────────────────────────────────────────────────────

    [Fact]
    public async Task A_session_that_names_nothing_is_allowed_and_nobody_is_asked()
    {
        (await AiAuthorizationFilter.DecideDispatchContextAsync(null, Session())).Should().Be(FinanceCheckVerdict.Allowed);
    }

    [Fact]
    public async Task The_sessions_playbook_is_not_part_of_the_question()
    {
        // With a document, so the checks run: this caller may not use any playbook, which would refuse the session if it were asked.
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable: true);
        var session = Session() with { DocumentId = document.ToString(), PlaybookId = Guid.NewGuid() };

        (await AiAuthorizationFilter.DecideDispatchContextAsync(Http(), session)).Should().Be(FinanceCheckVerdict.Allowed);
    }

    [Fact]
    public async Task A_host_whose_type_cannot_be_authorized_is_a_refusal()
    {
        var session = Session() with { HostContext = new ChatHostContext("not_a_host_type", Guid.NewGuid().ToString()) };

        (await AiAuthorizationFilter.DecideDispatchContextAsync(Http(), session)).Should().Be(FinanceCheckVerdict.Denied);
    }

    [Theory]
    [InlineData("document")]
    [InlineData("record")]
    [InlineData("drive item")]
    [InlineData("analysis")]
    [InlineData("undecidable id")]
    public async Task Without_a_caller_a_session_that_names_something_gets_no_answer(string named)
    {
        var id = Guid.NewGuid().ToString();
        var session = named switch
        {
            "document" => Session() with { DocumentId = id },
            "record" => Session() with { HostContext = new ChatHostContext("sprk_matter", id) },
            "drive item" => Session() with { DocumentId = Item, DocumentDriveId = Drive },
            "analysis" => Session() with { HostContext = new ChatHostContext("sprk_analysis", id) },
            _ => Session() with { DocumentId = Item },
        };

        (await AiAuthorizationFilter.DecideDispatchContextAsync(null, session)).Should().Be(FinanceCheckVerdict.Faulted);
    }

    [Theory]
    [InlineData(true, false, nameof(FinanceCheckVerdict.Allowed))]
    [InlineData(false, false, nameof(FinanceCheckVerdict.Denied))]
    [InlineData(false, true, nameof(FinanceCheckVerdict.Faulted))]
    public async Task The_sessions_document_is_decided_for_the_caller(bool readable, bool unanswered, string verdict)
    {
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable, unanswered);

        var decided = await AiAuthorizationFilter.DecideDispatchContextAsync(Http(), Session() with { DocumentId = document.ToString() });

        decided.ToString().Should().Be(verdict);
        if (!readable)
        {
            Logged($"{Denied}{_callerOid}: 1 document(s) not readable");
        }
    }

    [Fact]
    public async Task A_caller_with_no_object_id_is_logged_as_none()
    {
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable: false);

        await AiAuthorizationFilter.DecideDispatchContextAsync(Http(withOid: false), Session() with { DocumentId = document.ToString() });

        Logged($"{Denied}: 1 document(s) not readable");
    }

    // ── the record of a stored ledger row ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AccessRights.Read, false, nameof(FinanceCheckVerdict.Allowed))]
    [InlineData(AccessRights.None, false, nameof(FinanceCheckVerdict.Denied))]
    [InlineData(AccessRights.None, true, nameof(FinanceCheckVerdict.Faulted))]
    public async Task A_ledger_rows_record_needs_the_callers_own_Read(AccessRights rights, bool unanswered, string verdict)
    {
        var matter = Guid.NewGuid();
        _access.Setup(a => a.GetRecordAccessAsync(_callerOid, MatterSet, matter, "caller-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessSnapshot { UserId = _callerOid, ResourceId = matter.ToString(), AccessRights = rights, Faulted = unanswered });
        var http = Http();

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredRecordReadAsync(http, MatterSet, matter);

        decided.ToString().Should().Be(verdict);
        if (rights == AccessRights.None)
        {
            Logged($"{Denied}{_callerOid}: no Read on {MatterSet}({matter}) [session.ledger]");
        }
    }

    [Fact]
    public async Task A_ledger_rows_record_is_not_read_for_a_caller_with_no_object_id()
    {
        var http = Http(withOid: false);

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredRecordReadAsync(http, MatterSet, Guid.NewGuid());

        decided.Should().Be(FinanceCheckVerdict.Faulted);
        _access.VerifyNoOtherCalls();
        _logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.Message.Should().Be(
            "[AI-AUTH-FILTER] Chat-context decision faulted for caller ; denying (fail closed)");
    }

    // ── the document of a stored draft ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_drafts_document_is_decided_for_the_caller(bool withOid)
    {
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable: false);
        var http = Http(withOid);

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredSpeDocumentReadAsync(http, document.ToString(), driveId: null);

        decided.Should().Be(FinanceCheckVerdict.Denied);
        Logged($"{Denied}{(withOid ? _callerOid : string.Empty)}: 1 document(s) not readable");
    }

    [Fact]
    public async Task A_drafts_file_is_allowed_to_an_internal_caller_who_can_open_it()
    {
        var http = Http();

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredSpeDocumentReadAsync(http, Item, Drive);

        decided.Should().Be(FinanceCheckVerdict.Allowed);
        _logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData(false, nameof(FinanceCheckVerdict.Denied))]
    [InlineData(true, nameof(FinanceCheckVerdict.Faulted))]
    public async Task A_drafts_file_whose_document_is_withheld_is_refused_to_an_external_caller_who_can_open_it(bool unanswered, string verdict)
    {
        _caller = NarrowingCallerMode.External;
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable: false, unanswered);
        var http = Http(documentOnTheItem: document);

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredSpeDocumentReadAsync(http, Item, Drive);

        decided.ToString().Should().Be(verdict);
        Logged($"{Denied}{_callerOid}: the SPE item's document is not shown to the caller ({verdict})");
    }

    [Fact]
    public async Task A_drafts_file_whose_document_is_shown_is_allowed_to_an_external_caller()
    {
        _caller = NarrowingCallerMode.External;
        var document = Guid.NewGuid();
        DocumentAnswers(document, readable: true);
        var http = Http(documentOnTheItem: document);

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredSpeDocumentReadAsync(http, Item, Drive);

        decided.Should().Be(FinanceCheckVerdict.Allowed);
    }

    [Theory]
    [InlineData(StatusCodes.Status403Forbidden, nameof(FinanceCheckVerdict.Denied))]
    [InlineData(StatusCodes.Status503ServiceUnavailable, nameof(FinanceCheckVerdict.Faulted))]
    public async Task An_external_callers_own_document_read_that_fails_is_a_refusal_only_when_Dataverse_refused_it(int status, string verdict)
    {
        _caller = NarrowingCallerMode.External;
        var http = Http(ownRead: new DataverseUserResponse { StatusCode = status, IsSuccess = false });

        var decided = await AiAuthorizationFilter.ForCaller(http).DecideStoredSpeDocumentReadAsync(http, Item, Drive);

        decided.ToString().Should().Be(verdict);
        Logged($"{Denied}{_callerOid}: the SPE item's document is not shown to the caller ({verdict})");
    }

    // ── what is stated ────────────────────────────────────────────────────────────────────────────────────────────

    private static ChatSession Session() => new(
        SessionId: "0123456789abcdef0123456789abcdef", TenantId: "tenant", DocumentId: null, PlaybookId: null,
        CreatedAt: DateTimeOffset.UnixEpoch, LastActivity: DateTimeOffset.UnixEpoch, Messages: []);

    private void DocumentAnswers(Guid document, bool readable, bool unanswered = false) =>
        _documents.Setup(d => d.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(), It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == document),
                It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(readable
                ? AuthorizationResult.Authorized([document])
                : AuthorizationResult.Denied("no access") with { AnswerIncomplete = unanswered });

    private DefaultHttpContext Http(bool withOid = true, Guid? documentOnTheItem = null, DataverseUserResponse? ownRead = null)
    {
        var files = new Mock<ISpeFileOperations>();
        files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), Drive, Item, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileHandleDto(Item, "draft.docx", null, 10, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, null));
        var rows = new Mock<IGenericEntityService>();
        if (documentOnTheItem is { } document)
        {
            rows.Setup(r => r.RetrieveByAlternateKeyAsync(
                    "sprk_document", It.Is<KeyAttributeCollection>(k => (string)k["sprk_graphitemid"] == Item), It.IsAny<string[]?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_document", document));
        }

        var callersOwn = new Mock<IDataverseUserClient>();
        callersOwn.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownRead ?? DataverseUserResponse.Ok(200, JsonDocument.Parse("""{"value":[]}""").RootElement.Clone()));

        var world = new AppOnlyDocumentWorld();
        var services = new ServiceCollection()
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs))
            .AddSingleton(_documents.Object)
            .AddSingleton(_access.Object)
            .AddScoped<IAuthorizationRule, OperationAccessRule>()
            .AddScoped<AuthorizationService>()
            .AddSingleton(files.Object)
            .AddSingleton(rows.Object)
            .AddSingleton(callersOwn.Object);
        StatedNarrowingCaller.AddStatedNarrowingCaller(services, () => _caller, () => world);

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(withOid ? [new Claim("oid", _callerOid)] : [], "test")),
        };
        http.Request.Headers.Authorization = "Bearer caller-token";
        return http;
    }

    private void Logged(string message) =>
        _logs.Entries.Where(e => e.Message.StartsWith(Denied, StringComparison.Ordinal))
            .Select(e => (e.Level, e.Message)).Should().Equal((LogLevel.Warning, message));
}
