extern alias OnboardingJobHost;

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Azure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OnboardingJobHost::Sprk.Onboarding.Job.Staging;
using OnboardingJobHost::Sprk.Onboarding.Job.Stages.Validate;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Storage;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 034: a validation report that the onboarding job writes is one that the BFF's approval reads and takes,
/// over the same bytes. It stands here because no other test project sees both sides: the job references no part of the BFF.
/// </summary>
public class OnboardingStagedReportRoundTripTests
{
    private const string Container = "onboarding-staging";
    private static readonly Guid Batch = Guid.Parse("03400000-0000-4000-8000-0000000000b1");
    private static readonly Guid Team = Guid.Parse("03400000-0000-4000-8000-0000000000a1");
    private static readonly string Hash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
    private static readonly string PolicyHash = ImportBatchStateMachine.PolicyHashOf("{\"rules\":[]}");

    [Theory(DisplayName = "Task 034: a report the job writes is read by the approval, with its policy, team and people")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReportOfTheJob_IsTakenByTheApproval(bool hasTeam)
    {
        Guid? team = hasTeam ? Team : null;
        long? people = hasTeam ? 3 : null;
        var staging = new Staging();

        var hash = await WriteAsync(staging, team, people);
        var read = await ReadAsync(staging, hash);

        Assert.Equal(OnboardingStagedReportStatus.Verified, read.Status);
        Assert.Equal(hash, read.Sha256);
        Assert.Equal(staging.Blobs[OnboardingStagedReportReader.PathOf(Batch, hash)], read.Content);
        Assert.Equal(PolicyHash, OnboardingApprovalService.PolicyHashStatedBy(read.Content!));
        Assert.Equal((true, team, people), OnboardingApprovalService.FallbackTeamStatedBy(read.Content!));
    }

    /// <summary>
    /// The file is the report of a batch that the job extracted, mapped and validated; <c>ValidateStageTests</c> of the job's tests holds the
    /// stage to these bytes.
    /// </summary>
    [Fact(DisplayName = "Task 034: the report of the job's validate stage is taken by the approval")]
    public async Task TheReportOfTheValidateStage_IsTakenByTheApproval()
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(
            SourceScan.RepoRoot, "tests", "unit", "Sprk.Onboarding.Job.Tests", "Stages", "Validate", "Fixtures", "validation-report.json"));
        var stated = JsonNode.Parse(bytes)!;
        var staging = new Staging();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var batch = stated["batchId"]!.GetValue<Guid>();
        staging.Blobs[StagingPaths.ValidationReport(batch, hash)] = bytes;

        var read = await ReadAsync(staging, hash, batch);

        Assert.Equal(OnboardingStagedReportStatus.Verified, read.Status);
        Assert.False(stated["blocked"]!.GetValue<bool>());
        Assert.Equal(stated["triggerPolicyHash"]!.GetValue<string>(), OnboardingApprovalService.PolicyHashStatedBy(read.Content!));
        Assert.Equal((true, Team, 3), OnboardingApprovalService.FallbackTeamStatedBy(read.Content!));
    }

    [Theory(DisplayName = "Task 034 (must fire): the approval does not take the job's report without one of the members it reads")]
    [InlineData("triggerPolicyHash")]
    [InlineData("fallbackTeam")]
    [InlineData("fallbackTeamPeople")]
    public async Task AReportWithoutAMemberTheApprovalReads_IsNotTaken(string member)
    {
        var staging = new Staging();
        var hash = await WriteAsync(staging, Team, 3);
        var report = JsonNode.Parse((await ReadAsync(staging, hash)).Content!)!.AsObject();
        Assert.True(report.Remove(member));
        var bytes = BinaryData.FromString(report.ToJsonString());

        var read = await ReadAsync(staging, await staging.PutValidationReportAsync(Batch, bytes));

        Assert.Equal(OnboardingStagedReportStatus.Verified, read.Status);
        var isTaken = OnboardingApprovalService.PolicyHashStatedBy(read.Content!) == PolicyHash
            && OnboardingApprovalService.FallbackTeamStatedBy(read.Content!) == (true, Team, 3);
        Assert.False(isTaken);
    }

    [Fact(DisplayName = "Task 034 (must fire): a report of the job with one byte changed is not given to the approval")]
    public async Task AChangedReport_IsNotGiven()
    {
        var staging = new Staging();
        var hash = await WriteAsync(staging, Team, 3);
        staging.Blobs[OnboardingStagedReportReader.PathOf(Batch, hash)][^1] = (byte)' ';

        var read = await ReadAsync(staging, hash);

        Assert.Equal(OnboardingStagedReportStatus.HashMismatch, read.Status);
        Assert.Null(read.Content);
    }

    private static Task<string> WriteAsync(Staging staging, Guid? team, long? people) =>
        new ValidationReportWriter(staging, Options.Create(new ValidationOptions())).WriteAsync(
            new ValidationReport
            {
                BatchId = Batch,
                ExtractRunId = Guid.Parse("03400000-0000-4000-8000-0000000000e1"),
                MapRunId = Guid.Parse("03400000-0000-4000-8000-0000000000e2"),
                MappingVersion = 3,
                MappingHash = Hash,
                Blocked = false,
                BlockingChecks = [],
                NotBuilt = [],
                NotRun = new Dictionary<string, string>(),
                TriggerPolicyHash = PolicyHash,
                FallbackTeam = team,
                FallbackTeamPeople = people,
                Tables = new Dictionary<string, ValidationReportTable>(),
                Sections = new Dictionary<string, JsonObject>(),
                Profile = new Dictionary<string, JsonNode?>(),
                CheckedAtVerify = [],
                RowsCsv = new StagedRowsCsv(new StagedTextFile($"rows-{Hash}.csv", Hash), 0),
            },
            Guid.NewGuid(), CancellationToken.None);

    private static Task<OnboardingStagedReport> ReadAsync(Staging staging, string hash, Guid? batch = null) =>
        new OnboardingStagedReportReader(new Gateway(staging), Container, OnboardingAdminOptions.DefaultMaxReportBytes, NullLogger.Instance)
            .ReadVerifiedAsync(batch ?? Batch, hash, CancellationToken.None);

    /// <summary>The staging container as the job writes the two reports to it.</summary>
    private sealed class Staging : IStagingStore
    {
        public Dictionary<string, byte[]> Blobs { get; } = new(StringComparer.Ordinal);

        public Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
        {
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
            Blobs[StagingPaths.ValidationReport(batchId, sha256)] = content.ToArray();
            return Task.FromResult(sha256);
        }

        public Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
        {
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
            Blobs[StagingPaths.PairsFile(batchId, sha256)] = content.ToArray();
            return Task.FromResult(sha256);
        }

        public Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default)
        {
            Blobs[StagingPaths.Report(batchId, name)] = content.ToArray();
            return Task.CompletedTask;
        }

        public Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default) => throw Unused();

        public Task<long> WriteRowsAsync(
            Guid batchId, StagingArea area, string table, int part, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows, bool overwrite = false,
            CancellationToken ct = default) => throw Unused();

        public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
            Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default) => throw Unused();

        public Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default) => throw Unused();

        public Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default) => throw Unused();

        public Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default) => throw Unused();

        public Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default) => throw Unused();

        public Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default) => throw Unused();

        public IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default) => throw Unused();
    }

    /// <summary>The same container as the BFF reads it.</summary>
    private sealed class Gateway(Staging staging) : BlobGateway
    {
        public override Task<BlobPropertiesInfo?> GetPropertiesAsync(string container, string blobName, CancellationToken cancellationToken) =>
            Task.FromResult(staging.Blobs.TryGetValue(blobName, out var bytes)
                ? new BlobPropertiesInfo(bytes.Length, null, default, default, new ETag("1"), new Dictionary<string, string>())
                : null);

        public override Task<Stream?> OpenReadAsync(string container, string blobName, ETag? ifMatch, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(staging.Blobs.TryGetValue(blobName, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

        public override Task UploadAsync(string container, string blobName, BinaryData content, string? contentType, CancellationToken cancellationToken) => throw Unused();

        public override Task<BlobCreateResult> CreateIfNotExistsAsync(
            string container, string blobName, Stream content, string? contentType, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken) => throw Unused();

        public override Task<BlobOverwriteResult> OverwriteIfMatchAsync(
            string container, string blobName, Stream content, string? contentType, IReadOnlyDictionary<string, string> metadata, ETag ifMatch,
            CancellationToken cancellationToken) => throw Unused();

        public override Task<(BinaryData Content, string? ContentType)?> DownloadContentAsync(string container, string blobName, CancellationToken cancellationToken) => throw Unused();

        public override Task<IReadOnlyDictionary<string, string>?> GetTagsAsync(string container, string blobName, CancellationToken cancellationToken) => throw Unused();

        public override IAsyncEnumerable<BlobListingItem> ListAsync(string container, string prefix, bool includeMetadata, CancellationToken cancellationToken) => throw Unused();

        public override Task<bool> DeleteIfExistsAsync(string container, string blobName, ETag? ifMatch, CancellationToken cancellationToken) => throw Unused();
    }

    private static NotSupportedException Unused([CallerMemberName] string member = "") => new($"{member} is no part of this round trip.");
}
