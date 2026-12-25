using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeSubmitTestWorld;

namespace Sprk.Bff.Api.Tests.Api.Intake;

/// <summary>
/// The wire contract of <c>POST /api/intake/requests</c> (spaarke-intake-pipeline-r1 task 022, FR-14): the door switch, the idempotency key,
/// the request type and the session gates in their order, one 404 for everything about a session or file the caller cannot reach, the stable
/// <c>errorCode</c> of every refusal, 201 then 200 with the same ids, and that no refusal creates anything. A minimal in-process host maps ONLY
/// <see cref="IntakeSubmitEndpoints.MapIntakeSubmitEndpoints"/> with a bearer-presence auth handler and a no-op <c>dataverse-query</c> limiter;
/// behind it are the REAL <see cref="IntakeRequestSubmitService"/>, <see cref="IntakeRunStore"/> and <see cref="IntakeSubmitTestWorld"/>'s
/// in-memory Dataverse. The doubles are the boundaries: the chat session store, the session's upload cache, SPE, the ownership resolver.
/// </summary>
/// <remarks>Maintain-class (ADR-038, contract). The write order and the idempotency of the service are <c>IntakeRequestSubmitServiceTests</c>'s.</remarks>
public sealed class IntakeSubmitEndpointsContractTests
{
    private const string Path = "/api/intake/requests";
    private static readonly Guid SessionId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000b1");
    private static readonly Guid FileId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000f1"); // = IntakeSubmitTestWorld.SourceKey
    private static readonly Guid OtherFileId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000f2");
    private static readonly Guid MissingFileId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000f3");
    private const string RequestNumber = "SR-0099";

    /// <summary>One host: the world, a session store with one owned session (two files), the session's upload cache and the door switch.</summary>
    private sealed class Host
    {
        public IntakeSubmitTestWorld World { get; } = new();
        public Dictionary<string, ChatSession> Sessions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]?> Bytes { get; } = new(StringComparer.Ordinal);
        public bool DoorOn { get; set; } = true;
        /// <summary>When set, the session's upload cache throws this on a read.</summary>
        public Func<Exception>? CacheFault { get; set; }
        /// <summary>Every log entry the host wrote (level, message), so a test can see what was and was not logged.</summary>
        public List<(LogLevel Level, string Message)> Logs { get; } = [];

        public Host(string sessionSpelling = "N", string? owner = Oid, string fileSpelling = "D", string fileName = FileName)
        {
            var uploaded = new[] { FileId, OtherFileId }
                .Select(id => new ChatSessionFile(id.ToString(fileSpelling), id == FileId ? fileName : "Other.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    10, string.Empty, DateTimeOffset.UnixEpoch))
                .ToList();
            var session = new ChatSession(SessionId.ToString(sessionSpelling), TenantOid, null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [], UploadedFiles: uploaded)
            {
                OwnerOid = owner,
            };
            Sessions[SessionId.ToString(sessionSpelling)] = session;
            Bytes[FileId.ToString(fileSpelling)] = System.Text.Encoding.UTF8.GetBytes(SecretText);
            Bytes[OtherFileId.ToString(fileSpelling)] = [9, 9, 9];

            var previous = World.Bed.Dataverse.PlatformDefaults[IntakeRunStore.RequestEntity];
            World.Bed.Dataverse.PlatformDefaults[IntakeRunStore.RequestEntity] = row =>
            {
                previous(row);
                row["sprk_servicerequestnumber"] = RequestNumber;
            };
        }

        public async Task<(HttpStatusCode Status, JsonObject? Body, string Text, HttpResponseMessage Response)> PostAsync(
            object? body = null, string? key = "click-1", bool signedIn = true)
        {
            World.Bed.Options.CurrentValue = new IntakePipelineOptions { Doors = { ["Console"] = DoorOn } };

            var sessions = new Mock<ChatSessionManager>(
                Mock.Of<ITenantCache>(), Mock.Of<IChatDataverseRepository>(), NullLogger<ChatSessionManager>.Instance, null!, null!);
            sessions
                .Setup(m => m.GetSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string tenant, string id, CancellationToken _) => tenant == TenantOid && Sessions.TryGetValue(id, out var s) ? s : null);

            var cache = new Mock<ITenantCache>(MockBehavior.Loose);
            cache
                .Setup(c => c.GetAsync<byte[]>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string _, string id, int _, string _, CancellationToken _) =>
                    CacheFault is { } fault ? throw fault() : Bytes.TryGetValue(id[(id.LastIndexOf(':') + 1)..], out var bytes) ? bytes : null);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new CapturingLoggerProvider(Logs));
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = IntakeSubmitFakeAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = IntakeSubmitFakeAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, IntakeSubmitFakeAuthHandler>(IntakeSubmitFakeAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(opt =>
                opt.AddPolicy("dataverse-query", _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("dataverse-query-test")));
            builder.Services.AddSingleton(World.Service());
            builder.Services.AddSingleton(sessions.Object);
            builder.Services.AddSingleton(cache.Object);
            builder.Services.AddSingleton<IOptionsMonitor<IntakePipelineOptions>>(World.Bed.Options);
            builder.WebHost.UseTestServer();

            await using var app = builder.Build();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.MapIntakeSubmitEndpoints();
            await app.StartAsync();

            var client = app.GetTestClient();
            if (signedIn)
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "token");
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, Path)
            {
                Content = JsonContent.Create(body ?? new { sessionId = SessionId, sessionFileId = FileId, requestType = FrontDoorIntake.NdaRequestType }),
            };
            if (key is not null)
            {
                request.Headers.Add(IntakeSubmitEndpoints.IdempotencyHeader, key);
            }

            var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)!.AsObject(), text, response);
        }

        public void NothingWasCreated()
        {
            World.Writes.Should().BeEmpty("a refused submit creates no request, no document and no run");
            World.Uploads.Should().BeEmpty();
            World.DocumentCreates.Should().BeEmpty();
            World.Bed.Enqueued.Should().BeEmpty();
        }
    }

    private static void ShouldBeProblem(JsonObject? body, string code)
    {
        body.Should().NotBeNull();
        body!["errorCode"]!.GetValue<string>().Should().Be(code);
        body["correlationId"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace("ADR-019: the response can be joined to its log line");
        body.ToJsonString().Should().NotContain(FileName).And.NotContain(SecretText).And.NotContain(Oid, "a body never carries a file's name or text or a caller's id");
    }

    private static string WithoutCorrelation(JsonObject body)
    {
        var copy = body.DeepClone().AsObject();
        copy.Remove("correlationId");
        copy.Remove("traceId");
        return copy.ToJsonString();
    }

    // ── the success path ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_TheFirstTime_Is201_WithTheIds_TheRequestNumber_AndALocation()
    {
        var host = new Host();

        var (status, body, _, response) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.Created);
        var requestId = IntakeRequestSubmitService.RequestIdFor(Caller, "click-1");
        var json = body!;
        json.Select(p => p.Key).Should().BeEquivalentTo("requestId", "documentId", "runId", "requestNumber");
        json["requestId"]!.GetValue<Guid>().Should().Be(requestId);
        json["documentId"]!.GetValue<Guid>().Should().Be(IntakeRequestSubmitService.DocumentIdFor(requestId, FileId.ToString("D")));
        json["runId"]!.GetValue<Guid>().Should().Be(IntakeRunStore.RunIdFor(requestId, IntakeSubmitEndpoints.ConsolePass.PassKey));
        json["requestNumber"]!.GetValue<string>().Should().Be(RequestNumber);
        response.Headers.Location!.ToString().Should().Be($"/api/intake/requests/{requestId}/runs", "the run-status route is where the Console follows the request");
        host.World.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Post_TheSameKeyAgain_Is200_WithTheSameIds_AndCreatesNothingMore()
    {
        var host = new Host();
        var (_, first, _, _) = await host.PostAsync();
        var writes = host.World.Writes.Count;

        var (status, again, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.OK);
        again!.ToJsonString().Should().Be(first!.ToJsonString());
        host.World.Writes.Should().HaveCount(writes);
        host.World.Uploads.Should().ContainSingle();
        host.World.RunJobsSent.Should().Be(1);
    }

    [Theory]
    [InlineData("N")]
    [InlineData("D")]
    public async Task Post_ASessionStoredUnderEitherSpellingOfItsId_IsFound(string spelling)
    {
        var host = new Host(spelling);

        var (status, _, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.Created);
    }

    /// <summary>
    /// The ids exactly as the Console holds them: the chat store mints both in the 32-digit "N" form, and the Console sends them back as JSON strings.
    /// Before this test, every fixture sent "D" GUIDs, so the 400 every real submit met (the body could not be read as a Guid) never showed (A1, 2026-12-10).
    /// </summary>
    [Theory]
    [InlineData("N", "N")]
    [InlineData("D", "D")]
    [InlineData("N", "D")]
    [InlineData("D", "N")]
    public async Task Post_WithTheIdsInEitherSpelling_AsTheConsoleSendsThem_Is201(string sessionIdSent, string fileIdSent)
    {
        var host = new Host(sessionSpelling: "N", fileSpelling: "N");

        var (status, _, text, _) = await host.PostAsync(new
        {
            sessionId = SessionId.ToString(sessionIdSent),
            sessionFileId = FileId.ToString(fileIdSent),
            requestType = FrontDoorIntake.NdaRequestType,
        });

        status.Should().Be(HttpStatusCode.Created, text);
        host.World.Uploads.Should().ContainSingle();
        host.World.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Post_WithNoRequestType_Is201_AndTheRunClassifies()
    {
        var host = new Host();

        var (status, _, _, _) = await host.PostAsync(new { sessionId = SessionId, sessionFileId = FileId });

        status.Should().Be(HttpStatusCode.Created);
        host.World.Bed.Run(IntakeRunStore.RunIdFor(IntakeRequestSubmitService.RequestIdFor(Caller, "click-1"), "console")).State.AssertedSubjectIds.Should().BeNull();
    }

    // ── the gates, in order, before anything is created ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_WithoutAToken_Is401_AndCreatesNothing()
    {
        var host = new Host();

        var (status, _, _, _) = await host.PostAsync(signedIn: false);

        status.Should().Be(HttpStatusCode.Unauthorized);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_WhileTheDoorIsOff_Is503_IntakeDisabled_AndCreatesNothing()
    {
        var host = new Host { DoorOn = false };

        var (status, body, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ShouldBeProblem(body, IntakeSubmitEndpoints.DisabledCode);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_TheDoorSwitch_IsCheckedBeforeTheKey()
    {
        var host = new Host { DoorOn = false };

        var (_, body, _, _) = await host.PostAsync(key: null);

        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeSubmitEndpoints.DisabledCode, "an off door says so before it asks for anything");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Post_WithNoIdempotencyKey_Is400_AndCreatesNothing(string? key)
    {
        var host = new Host();

        var (status, body, _, _) = await host.PostAsync(key: key);

        status.Should().Be(HttpStatusCode.BadRequest);
        ShouldBeProblem(body, IntakeSubmitEndpoints.KeyRequiredCode);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_WithAKeyLongerThanTheLimit_Is400_AndCreatesNothing()
    {
        var host = new Host();

        var (status, body, _, _) = await host.PostAsync(key: new string('k', IntakeSubmitEndpoints.MaxKeyLength + 1));

        status.Should().Be(HttpStatusCode.BadRequest);
        ShouldBeProblem(body, IntakeSubmitEndpoints.KeyRequiredCode);
        host.NothingWasCreated();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100000001)]
    [InlineData(-1)]
    public async Task Post_WithARequestTypeOtherThanNda_Is400_AndCreatesNothing(int type)
    {
        var host = new Host();

        var (status, body, _, _) = await host.PostAsync(new { sessionId = SessionId, sessionFileId = FileId, requestType = type });

        status.Should().Be(HttpStatusCode.BadRequest);
        ShouldBeProblem(body, IntakeSubmitEndpoints.RequestTypeUnsupportedCode);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_NdaReviewOfAFileThatIsNotADocx_Is400_NotReviewable_AndCreatesNoRequestAndNoRun()
    {
        const string pdf = "Acme NDA.pdf";
        var host = new Host(fileName: pdf);

        var (status, body, text, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.BadRequest);
        ShouldBeProblem(body, IntakeSubmitEndpoints.NotReviewableCode);
        body!["errorCode"]!.GetValue<string>().Should().Be("INTAKE_NOT_REVIEWABLE", "the code is a stable part of the contract");
        text.Should().NotContain(pdf, "a body never carries a file's name");
        host.NothingWasCreated();
        host.World.Bed.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.RequestEntity || w.Entity == IntakeRunStore.RunEntity);
    }

    [Fact]
    public async Task Post_WithNoRequestType_ForAFileThatIsNotADocx_Is201()
    {
        var host = new Host(fileName: "Acme NDA.pdf");

        var (status, _, _, _) = await host.PostAsync(new { sessionId = SessionId, sessionFileId = FileId });

        status.Should().Be(HttpStatusCode.Created, "an untyped request asks for no review: its run triages a file no harness can review");
        host.World.RunJobsSent.Should().Be(1);
    }

    // ── one 404 for every session or file the caller cannot reach ────────────────────────────────────────────────

    public static TheoryData<string> Unreachable => new()
    {
        "a session that is not the caller's",
        "a session that does not exist",
        "a session with no owner",
        "a file that is not in the session",
        "a file whose bytes have expired",
        "a file with empty bytes",
        "no session id",
        "no file id",
        "an empty body",
        "a session id that is not an id",
        "an empty file id",
    };

    [Theory]
    [MemberData(nameof(Unreachable))]
    public async Task Post_ForASessionOrFileTheCallerCannotReach_Is404_TheSameBody_AndCreatesNothing(string shape)
    {
        var host = new Host(owner: shape == "a session with no owner" ? null : shape == "a session that is not the caller's" ? "someone-else" : Oid);
        object? body = shape switch
        {
            "a session that does not exist" => new { sessionId = Guid.NewGuid(), sessionFileId = FileId },
            "a file that is not in the session" => new { sessionId = SessionId, sessionFileId = MissingFileId },
            "no session id" => new { sessionFileId = FileId },
            "no file id" => new { sessionId = SessionId },
            "an empty body" => new { },
            "a session id that is not an id" => new { sessionId = "not-an-id", sessionFileId = FileId },
            "an empty file id" => new { sessionId = SessionId, sessionFileId = Guid.Empty.ToString("N") },
            _ => null,
        };
        if (shape == "a file whose bytes have expired")
        {
            host.Bytes[FileId.ToString("D")] = null;
        }

        if (shape == "a file with empty bytes")
        {
            host.Bytes[FileId.ToString("D")] = [];
        }

        var (status, got, _, _) = await host.PostAsync(body);

        status.Should().Be(HttpStatusCode.NotFound);
        ShouldBeProblem(got, IntakeSubmitEndpoints.DocumentNotFoundCode);
        host.NothingWasCreated();

        // The bodies are one: nothing tells a caller which of these it was.
        var (_, reference, _, _) = await new Host().PostAsync(new { sessionId = Guid.NewGuid(), sessionFileId = FileId });
        WithoutCorrelation(got!).Should().Be(WithoutCorrelation(reference!));
    }

    // ── the refusals of the service ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_WhenNoInternalUserResolves_Is403_Forbidden_AndCreatesNothing()
    {
        var host = new Host();
        host.World.Owner = RecordOwnerResolution.Refused(RecordOwnerRefusal.ActingUserUnresolved, "no systemuser");

        var (status, body, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.Forbidden);
        ShouldBeProblem(body, IntakeSubmitEndpoints.ForbiddenCode);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_WhenNoOwningTeamResolves_Is500_OwnerUnresolved_AndCreatesNothing()
    {
        var host = new Host();
        host.World.Owner = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no team");

        var (status, body, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.InternalServerError);
        ShouldBeProblem(body, IntakeSubmitEndpoints.OwnerUnresolvedCode);
        host.NothingWasCreated();
    }

    [Fact]
    public async Task Post_TheSameKeyForAnotherFile_Is409_KeyReused_AndChangesNothing()
    {
        var host = new Host();
        await host.PostAsync();
        var writes = host.World.Writes.Count;

        var (status, body, _, _) = await host.PostAsync(new { sessionId = SessionId, sessionFileId = OtherFileId, requestType = FrontDoorIntake.NdaRequestType });

        status.Should().Be(HttpStatusCode.Conflict);
        ShouldBeProblem(body, IntakeSubmitEndpoints.KeyReusedCode);
        host.World.Writes.Should().HaveCount(writes);
        host.World.Uploads.Should().ContainSingle();
    }

    [Fact]
    public async Task Post_TheSameKeyForAnotherRequestType_Is409_KeyReused()
    {
        var host = new Host();
        await host.PostAsync();

        var (status, body, _, _) = await host.PostAsync(new { sessionId = SessionId, sessionFileId = FileId });

        status.Should().Be(HttpStatusCode.Conflict);
        ShouldBeProblem(body, IntakeSubmitEndpoints.KeyReusedCode);
    }

    [Fact]
    public async Task Post_WhenTheRequestHasNoUsableContainer_Is422_ContainerRefused_AndUploadsNothing()
    {
        var host = new Host();
        host.World.Bed.Dataverse.Seed(new Entity("businessunit", BusinessUnitId)); // the unit has no container stamped

        var (status, body, _, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.UnprocessableEntity);
        ShouldBeProblem(body, IntakeSubmitEndpoints.ContainerRefusedCode);
        host.World.Uploads.Should().BeEmpty();
        host.World.DocumentCreates.Should().BeEmpty();
        host.World.Bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_WhenTheSessionUploadCacheFaults_Is503_AndLogsAWarningWithTheExceptionTypeAndCorrelationOnly()
    {
        var host = new Host();
        host.CacheFault = () => new TimeoutException("SYNTHETIC-CACHE-FAULT-TEXT " + FileName);

        var (status, body, text, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ShouldBeProblem(body, IntakeSubmitEndpoints.UnavailableCode);
        host.NothingWasCreated();
        var warning = host.Logs.Should().ContainSingle(l => l.Level == LogLevel.Warning && l.Message.Contains("upload cache")).Subject;
        warning.Message.Should().Contain(nameof(TimeoutException)).And.Contain(body!["correlationId"]!.GetValue<string>());
        host.Logs.Should().OnlyContain(
            l => !l.Message.Contains("SYNTHETIC-CACHE-FAULT-TEXT") && !l.Message.Contains(FileName) && !l.Message.Contains(Oid),
            "ADR-015: the log line carries the exception type and the correlation id, never the message, a file name or a caller id");
        text.Should().NotContain("SYNTHETIC-CACHE-FAULT-TEXT");
    }

    [Fact]
    public async Task Post_WhenTheUploadFaults_Is503_Unavailable_AndTheSameKeyThenSucceeds()
    {
        var host = new Host();
        host.World.UploadFault = _ => new InvalidOperationException("SYNTHETIC-SPE-FAULT-TEXT");

        var (status, body, text, _) = await host.PostAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ShouldBeProblem(body, IntakeSubmitEndpoints.UnavailableCode);
        text.Should().NotContain("SYNTHETIC-SPE-FAULT-TEXT");
        host.World.Bed.Enqueued.Should().BeEmpty();

        host.World.UploadFault = null;
        var (retry, _, _, _) = await host.PostAsync();

        retry.Should().Be(HttpStatusCode.OK, "the request already existed from the first attempt, so the retry is a repeat that completes it");
        host.World.RunJobsSent.Should().Be(1);
    }
}

/// <summary>Collects what a host logs, as (level, formatted message).</summary>
internal sealed class CapturingLoggerProvider(List<(LogLevel Level, string Message)> sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Capturing(sink);

    public void Dispose()
    {
    }

    private sealed class Capturing(List<(LogLevel Level, string Message)> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Add((logLevel, formatter(state, exception)));
    }
}

/// <summary>A bearer-presence auth handler for the submit route: any bearer is the signed-in test user (oid and tid of <see cref="IntakeSubmitTestWorld"/>).</summary>
public sealed class IntakeSubmitFakeAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IntakeSubmitFakeAuth";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey("Authorization"))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim("oid", Oid), new Claim("tid", TenantOid)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
