// #4249 regression — the shared SPE upload path must not write the FILE NAME into logs, trace tags or the
// exceptions it builds.
//
// The defect: UploadSessionManager (the one upload body behind the Console wizard, chat, Office, Compose,
// communication ingest and the Copilot record tools) logged the upload path — which is the file name — at
// Information on every upload, tagged it on the caller's request Activity ("filePath"), and put it in the
// exception messages of its 403/409/412/423/429 translations (the 409 read "A file named '<name>' already
// exists"). Legal file names carry client and matter names, and these logs go to shared telemetry (NFR-05).
// Owner decision (option A, projects/spaarkeai-mcp-bff-api-r3/notes/decisions.md "#4249"): log the drive or
// container id, item id, size and extension instead; behaviour otherwise unchanged (same exception types,
// statuses and conflict handling).
//
// KEEP-path classification (ADR-038 §2 + tests/CLAUDE.md): regression — "every bug = one regression file".
// Banned-pattern compliance: no Mock<HttpMessageHandler>; a REAL GraphServiceClient runs over a concrete,
// scripted handler (the Def14_UploadSessionManagerOdataTranslationTests shape), so the Kiota ODataError the
// production catches see is the real type. The Graph error text itself names the file (worst case), so a
// message built from Graph's text is covered too.

using System.Diagnostics;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

[Trait("status", "new")]
public sealed class Issue4249_UploadLogsCarryNoFileNameTests
{
    // Two tokens of the sentinel: the whole name, and a part that would survive a partial redaction.
    private const string FileName = "Sentinel4249 Acme Holdings v Smith.docx";
    private static readonly string[] Forbidden = ["Sentinel4249", "Acme Holdings", "Acme%20Holdings"];

    [Fact]
    public async Task UploadSmall_Success_LogsAndTagsCarryNoFileName_ButDriveItemSizeAndExtension()
    {
        var world = new World(HttpStatusCode.Created, DriveItemJson());

        var result = await world.Run(m => m.UploadSmallAsync(
            "drive-4249", FileName, new MemoryStream([1, 2, 3]), ConflictBehavior.Fail, CancellationToken.None));

        result.Should().NotBeNull();
        result!.Id.Should().Be("item-4249", "the upload itself is unchanged");
        world.AssertNoFileName(thrown: null);
        world.Logs.Should().Contain(l => l.Text.Contains("drive-4249") && l.Text.Contains("item-4249"),
            "the success line names the container and the new item id instead of the path");
        world.Logs.Should().Contain(l => l.Text.Contains(".docx"), "the extension is the one file property logged");
        world.Tags.Should().ContainKey("driveId").WhoseValue.Should().Be("drive-4249");
    }

    [Theory]
    [InlineData("J.Smith")]
    [InlineData("Acme Inc.Holdings")]
    public async Task UploadSmall_ANameWithoutAKnownExtension_LogsNoTailOfTheNameAsItsExtension(string name)
    {
        var world = new World(HttpStatusCode.Created, DriveItemJson());

        await world.Run(m => m.UploadSmallAsync("drive-4249", name, new MemoryStream([1, 2, 3]), ConflictBehavior.Fail, CancellationToken.None));

        var tail = name[(name.LastIndexOf('.') + 1)..];
        world.Logs.Should().NotBeEmpty();
        world.Logs.Should().NotContain(l => l.Text.Contains(tail, StringComparison.OrdinalIgnoreCase), "the name's last dot-segment is part of the name");
        world.Tags.Should().ContainKey("fileExtension").WhoseValue.Should().Be("(other)");
    }

    [Fact]
    public async Task UploadSmall_NameCollision409_StillSpaarkeStorage409_WithANamelessMessage()
    {
        var world = new World(HttpStatusCode.Conflict, ErrorJson("nameAlreadyExists"));

        var act = () => world.Run(m => m.UploadSmallAsync(
            "drive-4249", FileName, new MemoryStream([1, 2, 3]), ConflictBehavior.Fail, CancellationToken.None));

        var thrown = (await act.Should().ThrowAsync<SpaarkeStorageException>()).Which;
        thrown.StatusCode.Should().Be(409, "the collision contract (status) is unchanged");
        thrown.ErrorCode.Should().Be("nameAlreadyExists", "Graph's code still rides on the exception");
        thrown.Message.Should().Contain("already exists in this location",
            "callers that pass the message on (OBO upload route ProblemDetails, Office job record) still read sensibly");
        world.AssertNoFileName(thrown);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "accessDenied", typeof(UnauthorizedAccessException))]
    [InlineData(HttpStatusCode.PreconditionFailed, "preconditionFailed", typeof(EtagPreconditionFailedException))]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "tooLarge", typeof(ArgumentException))]
    [InlineData(HttpStatusCode.Locked, "resourceLocked", typeof(DocumentLockedByWordException))]
    [InlineData(HttpStatusCode.TooManyRequests, "throttled", typeof(GraphThrottledException))]
    [InlineData(HttpStatusCode.BadRequest, "invalidRequest", typeof(InvalidOperationException))]
    public async Task UploadSmall_GraphError_SameExceptionType_NoFileNameAnywhere(
        HttpStatusCode status, string code, Type expected)
    {
        var world = new World(status, ErrorJson(code));

        Exception? thrown = null;
        try
        {
            await world.Run(m => m.UploadSmallAsync(
                "drive-4249", FileName, new MemoryStream([1, 2, 3]), ConflictBehavior.Fail, CancellationToken.None));
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        thrown.Should().NotBeNull().And.BeOfType(expected, "the translation's exception type is unchanged");
        world.AssertNoFileName(thrown);
    }

    [Fact]
    public async Task UploadSmallToStagingAsUser_Success_LogsCarryNoFileName()
    {
        var world = new World(HttpStatusCode.Created, DriveItemJson());

        var result = await world.Run(m => m.UploadSmallToStagingAsUserAsync(
            new DefaultHttpContext(), "drive-4249", FileName, new MemoryStream([1, 2, 3]), CancellationToken.None));

        result.Should().NotBeNull();
        world.AssertNoFileName(thrown: null);
    }

    [Fact]
    public async Task CreateUploadSession_SuccessAndGraphError_LogsCarryNoFileName()
    {
        var ok = new World(HttpStatusCode.OK,
            "{\"uploadUrl\":\"https://upload.example/session?guid=4249\",\"expirationDateTime\":\"2026-12-13T12:00:00Z\"}");
        var session = await ok.Run(m => m.CreateUploadSessionAsync(
            "drive-4249", FileName, ConflictBehavior.Fail, CancellationToken.None));
        session.Should().NotBeNull();
        ok.AssertNoFileName(thrown: null);

        var failing = new World(HttpStatusCode.BadRequest, ErrorJson("invalidRequest"));
        var act = () => failing.Run(m => m.CreateUploadSessionAsync(
            "drive-4249", FileName, ConflictBehavior.Fail, CancellationToken.None));
        await act.Should().ThrowAsync<Exception>("the Graph error still propagates for GraphCallScope to translate");
        failing.AssertNoFileName(thrown: null);
    }

    private static string DriveItemJson()
        => "{\"id\":\"item-4249\",\"name\":\"" + FileName + "\",\"size\":3,"
           + "\"parentReference\":{\"driveId\":\"drive-4249\",\"id\":\"root\"}}";

    // Worst case: Graph's own error text names the file.
    private static string ErrorJson(string code)
        => "{\"error\":{\"code\":\"" + code + "\",\"message\":\"The item " + FileName + " could not be written.\"}}";

    private sealed class World
    {
        private readonly UploadSessionManager _manager;
        private readonly CapturingLogger _logger = new();

        public World(HttpStatusCode status, string body)
        {
            var http = new HttpClient(new ScriptedGraphHandler(status, body))
            {
                BaseAddress = new Uri("https://graph.microsoft.com/v1.0/"),
            };
            var factory = new FixedGraphClientFactory(new GraphServiceClient(http));
            _manager = new UploadSessionManager(
                factory, TestSpeOwnership.AllowAll(factory), Mock.Of<IHttpClientFactory>(), _logger);
        }

        public List<LogLine> Logs => _logger.Lines;

        public Dictionary<string, object?> Tags { get; } = new();

        /// <summary>Runs the call inside a request Activity, as a real request does, and keeps its tags.</summary>
        public async Task<T> Run<T>(Func<UploadSessionManager, Task<T>> call)
        {
            using var source = new ActivitySource("Tests.Issue4249." + Guid.NewGuid());
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == source.Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            };
            ActivitySource.AddActivityListener(listener);
            using var request = source.StartActivity("request");
            try
            {
                return await call(_manager);
            }
            finally
            {
                foreach (var (key, value) in request!.TagObjects)
                {
                    Tags[key] = value;
                }
            }
        }

        public void AssertNoFileName(Exception? thrown)
        {
            Logs.Should().NotBeEmpty("the upload path logs every call; an empty capture would prove nothing");
            foreach (var line in Logs)
            {
                foreach (var token in Forbidden)
                {
                    line.Text.Should().NotContain(token, $"log line text must not carry the file name ({line.Text})");
                    line.Properties.Should().NotContain(p => p.Contains(token), "no structured property carries it");
                    line.Scopes.Should().NotContain(s => s.Contains(token), "no logging scope carries it");
                    (line.Exception ?? "").Should().NotContain(token, "no logged exception carries it");
                }
            }

            foreach (var (key, value) in Tags)
            {
                foreach (var token in Forbidden)
                {
                    (value?.ToString() ?? "").Should().NotContain(token, $"activity tag '{key}' must not carry the file name");
                }
            }

            if (thrown is not null)
            {
                foreach (var token in Forbidden)
                {
                    thrown.Message.Should().NotContain(token, "the exception this method builds must not carry the file name");
                }
            }
        }
    }

    internal sealed record LogLine(string Text, IReadOnlyList<string> Properties, IReadOnlyList<string> Scopes, string? Exception);

    private sealed class CapturingLogger : ILogger<UploadSessionManager>
    {
        private readonly AsyncLocal<ImmutableStack> _scopes = new();

        public List<LogLine> Lines { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            var parent = _scopes.Value;
            _scopes.Value = new ImmutableStack(Describe(state), parent);
            return new Pop(() => _scopes.Value = parent!);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(p => $"{p.Key}={p.Value}").ToList()
                : new List<string>();
            var scopes = new List<string>();
            for (var s = _scopes.Value; s is not null; s = s.Parent)
            {
                scopes.Add(s.Text);
            }

            lock (Lines)
            {
                Lines.Add(new LogLine(formatter(state, exception), properties, scopes, exception?.ToString()));
            }
        }

        private static string Describe(object state)
            => state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(";", pairs.Select(p => $"{p.Key}={p.Value}"))
                : state.ToString() ?? "";

        private sealed record ImmutableStack(string Text, ImmutableStack? Parent);

        private sealed class Pop(Action pop) : IDisposable
        {
            public void Dispose() => pop();
        }
    }

    /// <summary>Concrete (non-Moq) handler: one scripted Graph response for every request.</summary>
    private sealed class ScriptedGraphHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (status == HttpStatusCode.TooManyRequests)
            {
                response.Headers.TryAddWithoutValidation("Retry-After", "7");
            }

            return Task.FromResult(response);
        }
    }

    private sealed class FixedGraphClientFactory(GraphServiceClient client) : IGraphClientFactory
    {
        public Task<GraphServiceClient> ForUserAsync(HttpContext ctx, CancellationToken ct = default) => Task.FromResult(client);
        public Task<GraphServiceClient> ForUserBetaAsync(HttpContext ctx, CancellationToken ct = default) => Task.FromResult(client);
        public GraphServiceClient ForApp() => client;
    }
}
