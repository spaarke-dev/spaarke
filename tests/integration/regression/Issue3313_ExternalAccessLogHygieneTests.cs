using System.Net;
using System.Net.Http.Json;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3313 (R4 D-46, NFR-04): the external plane's logs carry no raw Dataverse response body and no exception text, either
/// of which can echo column values into App Insights. Pins, each with a marker that must never reach a log line:
/// <list type="bullet">
///   <item><see cref="ExternalDataService"/>'s failed writes log the status and the Dataverse error code only (the REAL
///     service over a scripted HTTP handler, as <c>ExternalDataServiceServiceRequestCreateTests</c> drives it);</item>
///   <item>the event create's event-type AppendTo probe logs the exception's type only, never the exception object (the REAL
///     route on <see cref="ExternalTodoScopeTestFixture"/>, as <c>ExternalEventTypeCreateContractTests</c> drives it);</item>
///   <item><see cref="ContactIdentityBinder"/>'s failed marker and collision-flag writes log the store status and the error
///     code, never the store's <c>"{status}: {body}"</c> error text (the binder over <see cref="InMemoryContactIdentityStore"/>);</item>
///   <item><see cref="DataverseContactIdentityStore.ErrorCodeOf"/> returns a code only when it is code-shaped.</item>
/// </list>
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3313_ExternalAccessLogHygieneTests
    : SharedHostTest<Issue3313_ExternalAccessLogHygieneTests.Host>, IClassFixture<Issue3313_ExternalAccessLogHygieneTests.Host>
{
    private const string BodyMarker = "BODYMARKER-3313-MUST-NOT-BE-LOGGED";
    private const string ThrownMarker = "THROWNMARKER-3313-MUST-NOT-BE-LOGGED";
    private const string ErrorCode = "0x80040217";

    /// <summary>A Dataverse error whose message echoes a column value and a recognisable marker.</summary>
    private static readonly string FailureBody =
        $"{{\"error\":{{\"code\":\"{ErrorCode}\",\"message\":\"sprk_name 'Confidential deal' {BodyMarker}\"}}}}";

    private static readonly Guid Contact = Guid.Parse("a3313000-0000-4000-8000-0000000000c1");
    private static readonly Guid Team = Guid.Parse("a3313000-0000-4000-8000-0000000000e1");
    private static readonly Guid Root = Guid.Parse("a3313000-0000-4000-8000-0000000000a1");

    private readonly ExternalTodoScopeTestFixture _fixture;

    public Issue3313_ExternalAccessLogHygieneTests(Host fixture)
        : base(fixture)
    {
        _fixture = fixture.State;
    }

    // ── ExternalDataService: a failed write logs the status and the error code, never the body ─────────────────────────

    public static TheoryData<string> Writes => new()
    {
        "create document", "create service request", "create event", "create to-do", "update to-do", "delete",
    };

    private static readonly CallerPrincipal Creator = new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = Contact,
        Email = "external.user@example.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights>(),
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private static Task Write(ExternalDataService service, string write) => write switch
    {
        "create document" => service.CreateDocumentAsync(ExternalDataService.DocumentParentKind.Matter, Root,
            new ExternalUploadedFilePointers("b!drive", "item-1", "a.pdf", 3, null), Team, Creator),
        "create service request" => service.CreateServiceRequestAsync(Contact, Team, 100000000, "t", "{}"),
        "create event" => service.CreateEventAsync(ExternalDataService.TodoRootKind.Matter, Root,
            new CreateExternalEventRequest { SprkName = "Send the draft" }, Team, Creator),
        "create to-do" => service.CreateTodoAsync(ExternalDataService.TodoRootKind.Matter, Root,
            new CreateExternalTodoRequest { SprkName = "n" }, Team, Contact, Creator),
        "update to-do" => service.UpdateTodoAsync(Root, new UpdateExternalTodoRequest { SprkName = "renamed" }),
        "delete" => service.DeleteRecordAsync(ExternalDataService.DeletableKind.Todo, Root),
        _ => throw new ArgumentOutOfRangeException(nameof(write), write, null),
    };

    /// <summary>Reads succeed empty (the to-do create's root name and record-type reads); every write fails with
    /// <paramref name="body"/>.</summary>
    private static ExternalDataService FailingWrites(CapturingLogger<ExternalDataService> logger, string body)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" })
            .Build();
        return new ExternalDataService(new HttpClient(new StubHandler(request => request.Method == HttpMethod.Get
                ? Json(HttpStatusCode.OK, "{\"value\":[]}")
                : Json(HttpStatusCode.BadRequest, body))),
            config, new StubCredential(), logger);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task AFailedWrite_LogsTheStatusAndTheErrorCode_NeverTheResponseBody(string write)
    {
        var logger = new CapturingLogger<ExternalDataService>();

        var act = () => Write(FailingWrites(logger, FailureBody), write);

        await act.Should().ThrowAsync<Exception>("the write failed");
        var line = logger.Entries.Where(e => e.Text.Contains("failed")).Should().ContainSingle(write).Subject;
        line.Text.Should().Contain(nameof(HttpStatusCode.BadRequest)).And.Contain(ErrorCode);
        logger.Entries.Should().OnlyContain(e => !e.Text.Contains(BodyMarker) && !e.Text.Contains("Confidential deal"),
            "no line carries the response body");
    }

    /// <summary>MUST NOT FIRE (control, B-3): free text in the code field is not a code, so it is not logged as one.</summary>
    [Theory]
    [MemberData(nameof(Writes))]
    public async Task AFailedWrite_WhoseCodeFieldIsFreeText_LogsNoCode(string write)
    {
        var logger = new CapturingLogger<ExternalDataService>();
        var body = $"{{\"error\":{{\"code\":\"free text with spaces and {BodyMarker}\",\"message\":\"x\"}}}}";

        var act = () => Write(FailingWrites(logger, body), write);

        await act.Should().ThrowAsync<Exception>();
        logger.Entries.Where(e => e.Text.Contains("failed")).Should().ContainSingle(write)
            .Which.Text.Should().Contain("(no error code)");
        logger.Entries.Should().OnlyContain(e => !e.Text.Contains(BodyMarker));
    }

    // ── The event create's event-type AppendTo probe: the exception's type only ───────────────────────────────────────

    private static readonly Guid SystemUserId = Guid.Parse("a3313000-0000-4000-8000-0000000000b1");

    [Fact]
    public async Task AThrownEventTypeAppendToProbe_LogsTheExceptionType_NeverItsText_NorTheExceptionObject()
    {
        // A Dataverse-decided creator with everything on the matter; only the event type's AppendTo question throws.
        _fixture.Probe.AnswerAppOnly(SystemUserId, ExternalDataService.TryGetRootBinding(ExternalDataService.TodoRootKind.Matter)!.EntitySet,
                Root, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, "prvCreatesprk_Event");
        _fixture.Probe.AppOnlyFaultFor = (entitySet, _) => entitySet == EventTypeRef.EntitySet
            ? new InvalidOperationException($"principal access read failed for {Contact:D} {ThrownMarker}")
            : null;
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Contact,
            SystemUserId = SystemUserId,
            Email = "caller@outside.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [Root] = AccessRights.Read },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
            DataverseConfirmsWrites = true,
        };
        var logs = Fixture.Logs;
        using var client = Fixture.Server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", "caller-token");

        using var response = await client.PostAsJsonAsync($"/api/v1/external/matters/{Root}/events",
            new { sprk_name = "Send the draft", sprk_duedate = "2026-12-01", eventType = "task" });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(0);
        var entries = logs.Entries;
        var entry = entries.Where(e => e.Text.Contains("AppendTo on event type")).Should().ContainSingle().Subject;
        entry.Text.Should().Contain(nameof(InvalidOperationException));
        entries.Should().OnlyContain(e => e.Exception == null || !e.Text.Contains("AppendTo"),
            "the probe's line logs no exception object");
        entry.Exception.Should().BeNull();
        entries.Should().OnlyContain(e => !e.Text.Contains(ThrownMarker), "no line carries the thrown text");
    }

    // ── ContactIdentityBinder: a failed store write logs the status and the error code, never the error text ──────────

    private static string StoreError(int status) =>
        $"{status}: {{\"error\":{{\"code\":\"{ErrorCode}\",\"message\":\"emailaddress1 'pat@customer.example' {BodyMarker}\"}}}}";

    [Fact]
    public async Task AFailedInviteMarkerWrite_LogsTheStatusAndTheErrorCode_NeverTheStoreErrorText()
    {
        var store = new InMemoryContactIdentityStore();
        var contact = store.AddContact(Guid.NewGuid(), email: "pat@customer.example");
        store.MarkerWriteFailure = StoreWriteStatus.Failed;
        store.MarkerWriteError = StoreError(500);
        var log = new BindingLogCapture<ContactIdentityBinder>();

        var result = await IdentityBindingTestKit.Binder(store, log)
            .MarkInviteSentAsync(contact.Id, $"W/\"{contact.Version}\"", "pat@customer.example", null, CancellationToken.None);

        result.Write.Status.Should().Be(StoreWriteStatus.Failed);
        var line = log.Messages.Where(m => m.Contains("Pending-invite marker")).Should().ContainSingle().Subject;
        line.Should().Contain(nameof(StoreWriteStatus.Failed)).And.Contain(ErrorCode);
        log.Messages.Should().OnlyContain(m => !m.Contains(BodyMarker) && !m.Contains("pat@customer.example"));
    }

    [Fact]
    public async Task AFailedCollisionFlagWrite_LogsTheStatusAndTheErrorCode_NeverTheStoreErrorText()
    {
        var store = new InMemoryContactIdentityStore();
        store.AddContact(Guid.NewGuid(), email: "pat@customer.example", stateCode: 1);
        store.FailFlagWrites = true;
        store.FlagWriteError = StoreError(503);
        var log = new BindingLogCapture<ContactIdentityBinder>();

        // An inactive contact on the registering email: the registration is refused and the collision is flagged.
        await IdentityBindingTestKit.Binder(store, log).RegisterHomeContactAsync(
            new HomeRegistrationRequest(Guid.Parse("99999999-eeee-4eee-8eee-999999999999"), Guid.NewGuid(), "pat@customer.example",
                "Pat", "Example", null, false, Guid.Parse("b0b0b0b0-0000-4000-8000-b0b0b0b0b0b0"), "Secure Record"),
            CancellationToken.None);

        var line = log.Entries.Where(e => e.Level == LogLevel.Error && e.Message.Contains("could NOT be flagged"))
            .Should().ContainSingle().Subject.Message;
        line.Should().Contain(nameof(StoreWriteStatus.Failed)).And.Contain(ErrorCode);
        log.Messages.Should().OnlyContain(m => !m.Contains(BodyMarker));
    }

    // ── ContactIdentityBinder: a read that throws logs the exception's type only, never the exception ──────────────────

    private static (ContactIdentityBinder Binder, CapturingLogger<ContactIdentityBinder> Log) BinderOverThrowingIntentRead(
        InMemoryContactIdentityStore store)
    {
        store.ThrowOnIntentRead = true;
        store.IntentReadFaultMessage = $"intent read failed for pat@customer.example {ThrownMarker}";
        var log = new CapturingLogger<ContactIdentityBinder>();
        return (new ContactIdentityBinder(store, IdentityBindingTestKit.Tenants(IdentityBindingTestKit.CustomerTenant),
            new Microsoft.Extensions.Time.Testing.FakeTimeProvider(IdentityBindingTestKit.Now), log,
            IdentityBindingTestKit.NoOwnerUnderTest), log);
    }

    [Fact]
    public async Task AThrownInviteReadBack_LogsTheExceptionType_NeverItsText_NorTheExceptionObject()
    {
        var store = new InMemoryContactIdentityStore();
        var (binder, log) = BinderOverThrowingIntentRead(store);

        var outcome = await binder.RetractUnsentInviteAsync(Guid.NewGuid(), "email-hash", CancellationToken.None);

        outcome.Should().Be(InviteRetractOutcome.Failed);
        log.Entries.Where(e => e.Text.Contains("could not be read back")).Should().ContainSingle()
            .Which.Text.Should().Contain(nameof(HttpRequestException));
        log.Entries.Should().OnlyContain(e => e.Exception == null, "no entry carries the exception object");
        log.Entries.Should().OnlyContain(e => !e.Text.Contains(ThrownMarker), "no entry carries the thrown text");
    }

    [Fact]
    public async Task AThrownBindIntentRead_LogsTheExceptionType_NeverItsText_NorTheExceptionObject()
    {
        var store = new InMemoryContactIdentityStore();
        var contactId = Guid.NewGuid();
        var invite = InviteCode.Create(contactId);
        store.AddContact(contactId, email: "pat@customer.example", invitedOn: IdentityBindingTestKit.Now, inviteCodeHash: invite.StoredValue);
        store.StampInvite(contactId, "pat@customer.example");
        var (binder, log) = BinderOverThrowingIntentRead(store);

        var result = await binder.ResolveCiamCallerAsync(Guid.NewGuid().ToString(), "pat@customer.example", invite.Code,
            CancellationToken.None);

        result.DenyCode.Should().Be(ContactBindingDecision.DenyContactLookupFailed);
        log.Entries.Where(e => e.Text.Contains("bind-intent read")).Should().ContainSingle()
            .Which.Text.Should().Contain(nameof(HttpRequestException));
        log.Entries.Should().OnlyContain(e => e.Exception == null, "no entry carries the exception object");
        log.Entries.Should().OnlyContain(e => !e.Text.Contains(ThrownMarker), "no entry carries the thrown text");
    }

    // ── B-3: ErrorCodeOf returns a code only when it is code-shaped ───────────────────────────────────────────────────

    [Theory]
    [InlineData("{\"error\":{\"code\":\"0x80040217\",\"message\":\"x\"}}", "0x80040217")]
    [InlineData("{\"error\":{\"code\":\"free text with spaces and a BODYMARKER-3313-MUST-NOT-BE-LOGGED\"}}", null)]
    [InlineData("{\"error\":{\"code\":\"\"}}", null)]
    [InlineData("{\"error\":{\"code\":\"0123456789012345678901234567890123456789012345678901234567890123456789\"}}", null)]
    [InlineData("{\"error\":{\"code\":\"pat@customer.example\"}}", null)]
    public void ErrorCodeOf_ReturnsOnlyACodeShapedCode(string body, string? expected)
        => DataverseContactIdentityStore.ErrorCodeOf(body).Should().Be(expected);

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(new AccessToken("test-token", DateTimeOffset.MaxValue));
    }

    /// <summary>Every entry at any level: its formatted text with the exception's full text appended (a log sink prints
    /// both), and the exception object.</summary>
    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<(string Text, Exception? Exception)> _entries = new();

        public IReadOnlyList<(string Text, Exception? Exception)> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public void Clear()
        {
            lock (_entries) _entries.Clear();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_entries) _entries.Add((formatter(state, exception) + (exception is null ? string.Empty : " " + exception), exception));
        }
    }

    /// <summary>The host's every log entry, as <see cref="CapturingLogger{T}"/> records them.</summary>
    internal sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly CapturingLogger<object> _logger = new();

        public IReadOnlyList<(string Text, Exception? Exception)> Entries => _logger.Entries;

        public void Clear() => _logger.Clear();

        public ILogger CreateLogger(string categoryName) => _logger;

        public void Dispose() { }
    }

    /// <summary>
    /// The class fixture (bff-test-host-sharing-r1 task 035): ONE host for the through-the-host test, derived from
    /// <see cref="ExternalTodoScopeTestFixture"/> in this constructor with a capturing logger provider attached once (at every level).
    /// <see cref="State"/> carries the doubles and is never started itself; the reset restores them and clears the capture.
    /// </summary>
    public sealed class Host : SharedHostFixture, IDisposable
    {
        public Host()
        {
            State = new ExternalTodoScopeTestFixture();
            Logs = new CapturingLoggerProvider();
            Register(State.Reset);
            Register(State.WorkforceCeiling.Reset);
            Register(Logs.Clear);
            Server = State.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
                logging.AddProvider(Logs).AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace)));
        }

        /// <summary>The fixture whose doubles the host uses; its own host is never built. Never call CreateClient or Services on it; use <c>Server</c> or the doubles.</summary>
        public ExternalTodoScopeTestFixture State { get; }

        /// <summary>Every entry the host wrote since the current test began.</summary>
        internal CapturingLoggerProvider Logs { get; }

        /// <summary>The one host, derived from <see cref="State"/> in this constructor.</summary>
        public WebApplicationFactory<Program> Server { get; }

        public void Dispose()
        {
            Server.Dispose();
            State.Dispose();
        }
    }
}
