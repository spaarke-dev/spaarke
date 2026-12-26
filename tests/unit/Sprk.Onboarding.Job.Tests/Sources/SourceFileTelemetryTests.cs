using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Azure.Storage.Blobs;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// What Application Insights receives when the job reads the customer's files (task 031, ADR-015): the requests of the job's own exporter,
/// taken in place of the network.
/// </summary>
public sealed class SourceFileTelemetryTests
{
    private static readonly Guid BatchId = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");

    [Fact]
    public async Task ReadingTheSourceFiles_ExportsNoFileName_AndKeepsTheBatch()
    {
        var azure = new FakeAzure();
        var logs = new TestLogs();
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [OnboardingJobModule.ConnectionStringConfigKey] =
                "InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=https://ingestion.example.invalid/",
            ["Dataverse:ServiceUrl"] = "https://stamp.crm.example.invalid",
            ["AZURE_CLIENT_ID"] = "22222222-2222-2222-2222-222222222222",
        });
        builder.Logging.ClearProviders().AddProvider(logs);
        builder.Services.AddSingleton(new JobInvocation("noop", Guid.Empty, "c"));
        builder.Services.AddOnboardingJob(builder.Configuration);
        builder.Services.Configure<AzureMonitorOptions>(options =>
        {
            options.Transport = new HttpClientTransport(azure);
            options.EnableLiveMetrics = false;
        });
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.SetSampler(new AlwaysOnSampler()));
        using var host = builder.Build();
        await host.StartAsync();
        var storage = new BlobClientOptions { Transport = new HttpClientTransport(azure) };
        storage.Retry.MaxRetries = 0;
        var container = new BlobContainerClient(new Uri("https://account.example.invalid/staging"), storage);
        var files = new BlobSourceFiles(() => container);

        var listed = await files.ListAsync(StagingPaths.SourcePrefix(BatchId), CancellationToken.None);
        await using (var stream = await files.OpenReadAsync(listed.Single(), CancellationToken.None))
        {
            await stream.CopyToAsync(Stream.Null);
        }

        var missing = () => files.OpenReadAsync(new SourceFile($"{BatchId:D}/source/missing/Zq9Client.csv", 1), CancellationToken.None);
        await missing.Should().ThrowAsync<Azure.RequestFailedException>();
        await container.GetBlobClient($"{BatchId:D}/raw/x_set_001/00000.ndjson.gz").ExistsAsync();
        host.Services.GetRequiredService<TracerProvider>().ForceFlush().Should().BeTrue();
        await host.StopAsync();

        var exported = string.Join('\n', azure.Exported);
        listed.Single().Name.Should().Be(FakeAzure.Name);
        azure.Downloads.Should().BeGreaterThan(2, "the stream asks again while it is read");
        exported.Should().Contain($"{BatchId:D}/raw/x_set_001/00000.ndjson.gz", "the job's own names stay");
        exported.Should().NotContain("Zq9Client").And.NotContain(FakeAzure.Marker).And.NotContain(Uri.EscapeDataString(FakeAzure.Marker));
        exported.Split($"{BatchId:D}/source/").Length.Should().BeGreaterThan(4 + azure.Downloads, "each request is still seen, with its batch");
        logs.Lines.Should().NotContain(line => line.Contains("Zq9Client"));
    }

    [Fact]
    public void Redaction_CoversEachTextOfASpan_AndDropsOneWhoseEventNamesAFile()
    {
        var path = $"{BatchId:D}/source/Zq9Client.csv";
        var exported = new List<Activity>();
        using var source = new ActivitySource(nameof(SourceFileTelemetryTests));
        using var tracer = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new SourceFileRedaction())
            .AddProcessor(new SimpleActivityExportProcessor(new Kept(exported)))
            .Build();

        using (var span = source.StartActivity("request")!)
        {
            span.DisplayName = $"GET /staging/{path}";
            span.SetTag("http.url", new Uri($"https://account.example.invalid/staging/{path}"));
            span.SetTag("other", $"prefix={Uri.EscapeDataString(path.ToUpperInvariant())}&marker=x");
            span.SetTag("rows", 3);
            span.SetTag("mapped", $"{BatchId:D}/mapped/sprk_matter/00000.ndjson.gz");
            span.SetStatus(ActivityStatusCode.Error, $"IOException: {path}");
            span.AddEvent(new ActivityEvent("retry"));
        }

        using (var span = source.StartActivity("failed")!)
        {
            span.AddException(new IOException($"No file {path}"));
        }

        var kept = exported.Should().ContainSingle().Subject;
        kept.DisplayName.Should().Be($"https://redacted/{BatchId:D}/source/redacted");
        kept.StatusDescription.Should().Be(kept.DisplayName);
        kept.Status.Should().Be(ActivityStatusCode.Error);
        kept.TagObjects.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["http.url"] = kept.DisplayName,
            ["other"] = kept.DisplayName.Replace($"{BatchId:D}", $"{BatchId:D}".ToUpperInvariant()),
            ["rows"] = 3,
            ["mapped"] = $"{BatchId:D}/mapped/sprk_matter/00000.ndjson.gz",
        });
    }

    private sealed class Kept(List<Activity> spans) : BaseExporter<Activity>
    {
        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var span in batch)
            {
                spans.Add(span);
            }

            return ExportResult.Success;
        }
    }

    /// <summary>The storage account, with one file, and the endpoint telemetry is sent to.</summary>
    private sealed class FakeAzure : HttpMessageHandler
    {
        private const int FileBytes = 9 * 1024 * 1024; // more than one download of an open stream

        public static readonly string Name = $"{BatchId:D}/source/sub/Zq9Client v Other.csv";

        /// <summary>The list's second page is asked for with it. A real one holds the last name of the first page, too.</summary>
        public static readonly string Marker = Convert.ToBase64String(Encoding.UTF8.GetBytes(Name));

        public List<string> Exported { get; } = [];

        public int Downloads { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host != "account.example.invalid")
            {
                using var body = new MemoryStream(await (request.Content?.ReadAsByteArrayAsync(ct) ?? Task.FromResult(Array.Empty<byte>())));
                var zipped = request.Content?.Headers.ContentEncoding.Contains("gzip") == true;
                using var reader = new StreamReader(zipped ? new GZipStream(body, CompressionMode.Decompress) : body);
                var text = await reader.ReadToEndAsync(ct);
                lock (Exported)
                {
                    Exported.Add(text);
                }

                var items = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                return Answer(new StringContent($"{{\"itemsReceived\":{items},\"itemsAccepted\":{items},\"errors\":[]}}", Encoding.UTF8, "application/json"));
            }

            if (uri.Query.Contains("comp=list"))
            {
                var first = !uri.Query.Contains("marker=");
                return Answer(new StringContent(
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><EnumerationResults ServiceEndpoint=\"https://account.example.invalid/\" ContainerName=\"staging\"><Blobs>"
                    + (first ? $"<Blob><Name>{Name}</Name><Properties><Content-Length>{FileBytes}</Content-Length></Properties></Blob>" : "")
                    + $"</Blobs><NextMarker>{(first ? Marker : "")}</NextMarker></EnumerationResults>",
                    Encoding.UTF8,
                    "application/xml"));
            }

            if (!Uri.UnescapeDataString(uri.AbsolutePath).EndsWith(Name, StringComparison.Ordinal))
            {
                var missing = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
                missing.Headers.Add("x-ms-error-code", "BlobNotFound");
                return missing;
            }

            if (request.Method == HttpMethod.Head)
            {
                var properties = Answer(new ByteArrayContent([]));
                properties.Content.Headers.ContentLength = FileBytes;
                return properties;
            }

            Downloads++;
            var ends = request.Headers.GetValues("x-ms-range").Single()["bytes=".Length..].Split('-').Select(long.Parse).ToArray();
            var last = Math.Min(ends[1], FileBytes - 1);
            var part = Answer(new ByteArrayContent(new byte[last - ends[0] + 1]), HttpStatusCode.PartialContent);
            part.Content.Headers.ContentRange = new ContentRangeHeaderValue(ends[0], last, FileBytes);
            return part;
        }

        private static HttpResponseMessage Answer(HttpContent content, HttpStatusCode status = HttpStatusCode.OK)
        {
            var answer = new HttpResponseMessage(status) { Content = content };
            answer.Headers.ETag = new EntityTagHeaderValue("\"1\"");
            answer.Headers.Add("x-ms-blob-type", "BlockBlob");
            answer.Content.Headers.LastModified = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
            return answer;
        }
    }
}
