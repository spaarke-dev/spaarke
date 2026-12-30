using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Azure.Core;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.Storage;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>What <see cref="OnboardingStagedReportReader.ReadVerifiedAsync"/> found.</summary>
public enum OnboardingStagedReportStatus
{
    /// <summary>The report was read and its SHA-256 equals the batch's report hash.</summary>
    Verified,

    /// <summary>No staging endpoint is configured.</summary>
    NotConfigured,

    /// <summary>The batch's report hash is not a hash (<see cref="OnboardingStagedReportReader.IsReportHash"/>); storage was not asked.</summary>
    HashInvalid,

    /// <summary>No report blob exists at the batch's path (or it changed between the size check and the read).</summary>
    Missing,

    /// <summary>The report is larger than <see cref="OnboardingAdminOptions.MaxReportBytes"/>; it was not read.</summary>
    TooLarge,

    /// <summary>The report's SHA-256 differs from the batch's report hash; its bytes are not returned.</summary>
    HashMismatch,
}

/// <summary>The result of reading a batch's staged validation report. <see cref="Content"/> is set only when <see cref="Status"/> is Verified.</summary>
public sealed record OnboardingStagedReport(OnboardingStagedReportStatus Status, byte[]? Content = null, string? Sha256 = null);

/// <summary>
/// The BFF's reads of onboarding staging, two and no more (spaarke-data-onboarding-r1 tasks 036c and 034): a batch's validation report
/// (<see cref="ReadVerifiedAsync"/>), named by the batch's own report hash, and the pairs that a person may confirm
/// (<see cref="ReadPairsAsync"/>), named by the hash on the validate run's own row, whose caller compares the batch and map run that the file states. Each path is
/// built here from the batch id and a hash (<see cref="PathOf"/>, <see cref="PairsPathOf"/>; ArchTests pin them to the job's rules). The size
/// is checked BEFORE the read, the read is pinned to the blob the size check saw (ETag), and the SHA-256 is compared with the hash before
/// anything is returned. There is no listing: the BFF's grant on staging would let it read the raw staged rows, and this class is the only
/// code that reads staging at all.
/// </summary>
public partial class OnboardingStagedReportReader
{
    private readonly BlobGateway? _gateway;
    private readonly string _container;
    private readonly int _maxBytes;
    private readonly ILogger _logger;

    /// <summary>Production: a managed-identity gateway over <see cref="OnboardingAdminOptions.StagingBlobEndpoint"/> (none when unset).</summary>
    public OnboardingStagedReportReader(IOptions<OnboardingAdminOptions> options, TokenCredential credential, ILogger<OnboardingStagedReportReader> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credential);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var value = options.Value;
        _container = value.StagingContainer;
        _maxBytes = value.MaxReportBytes;
        if (value.IsStagingConfigured)
        {
            var endpoint = BlobEndpointRules.ParseManagedIdentityEndpoint(
                value.StagingBlobEndpoint!, $"{OnboardingAdminOptions.SectionName}:StagingBlobEndpoint");
            _gateway = new AzureBlobGateway(endpoint, credential);
        }
    }

    /// <summary>Test constructor: a substitute gateway (<c>null</c> = not configured).</summary>
    internal OnboardingStagedReportReader(BlobGateway? gateway, string container, int maxBytes, ILogger logger)
    {
        _gateway = gateway;
        _container = container;
        _maxBytes = maxBytes;
        _logger = logger;
    }

    /// <summary>Whether <paramref name="hash"/> is a report hash as the job writes it: 64 lower-case hex characters and nothing else.</summary>
    public static bool IsReportHash(string? hash) => hash is not null && ReportHash().IsMatch(hash);

    /// <summary>The blob name of the validation report of <paramref name="batchId"/> whose bytes have the hash
    /// <paramref name="batchReportHash"/>: <c>{batchId}/reports/validation-{hash}.json</c>.</summary>
    /// <exception cref="ArgumentException">The empty batch id, or no report hash (<see cref="IsReportHash"/>).</exception>
    public static string PathOf(Guid batchId, string batchReportHash) => PathOf(batchId, "validation", batchReportHash);

    /// <summary>The blob name of the pairs of <paramref name="batchId"/> whose bytes have the hash <paramref name="pairsHash"/>:
    /// <c>{batchId}/reports/pairs-{hash}.json</c>.</summary>
    /// <exception cref="ArgumentException">The empty batch id, or no hash (<see cref="IsReportHash"/>).</exception>
    public static string PairsPathOf(Guid batchId, string pairsHash) => PathOf(batchId, "pairs", pairsHash);

    private static string PathOf(Guid batchId, string name, string hash)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A batch id (a non-empty GUID) is required.", nameof(batchId));
        }

        if (!IsReportHash(hash))
        {
            throw new ArgumentException("A report hash (64 lower-case hex characters) is required.", nameof(hash));
        }

        return $"{batchId:D}/reports/{name}-{hash}.json";
    }

    /// <summary>
    /// Reads the batch's validation report and hashes the bytes it read. The hash names the report and is what the bytes are compared with.
    /// Storage faults propagate.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="batchReportHash">The batch's own <c>sprk_reporthash</c>, as it is stored; never a request's.</param>
    /// <param name="ct">Cancels the read.</param>
    public virtual Task<OnboardingStagedReport> ReadVerifiedAsync(Guid batchId, string batchReportHash, CancellationToken ct) =>
        ReadAsync(batchId, "validation", batchReportHash, _maxBytes, ct);

    /// <summary>
    /// Reads the batch's pairs, at most <see cref="Spaarke.Dataverse.Onboarding.MatchPairs.MaxFileBytes"/>, and hashes the bytes it read. The
    /// caller compares the batch and map run that the file states. Storage faults propagate.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="pairsHash">The hash on the validate run's own row; never a request's.</param>
    /// <param name="ct">Cancels the read.</param>
    public virtual Task<OnboardingStagedReport> ReadPairsAsync(Guid batchId, string pairsHash, CancellationToken ct) =>
        ReadAsync(batchId, "pairs", pairsHash, Spaarke.Dataverse.Onboarding.MatchPairs.MaxFileBytes, ct);

    private async Task<OnboardingStagedReport> ReadAsync(Guid batchId, string name, string hash, int maxBytes, CancellationToken ct)
    {
        if (!IsReportHash(hash))
        {
            _logger.LogWarning("Import batch {BatchId}: the hash of its staged {Report} report is not a hash; it was not read", batchId, name);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.HashInvalid);
        }

        var path = PathOf(batchId, name, hash);
        if (_gateway is null)
        {
            return new OnboardingStagedReport(OnboardingStagedReportStatus.NotConfigured);
        }

        var properties = await _gateway.GetPropertiesAsync(_container, path, ct).ConfigureAwait(false);
        if (properties is null)
        {
            _logger.LogWarning("Import batch {BatchId}: no staged {Report} report", batchId, name);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.Missing);
        }

        if (properties.ContentLength > maxBytes)
        {
            _logger.LogWarning("Import batch {BatchId}: staged {Report} report is {Length} bytes, over the cap {Cap}; not read",
                batchId, name, properties.ContentLength, maxBytes);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.TooLarge);
        }

        Stream? stream;
        try
        {
            stream = await _gateway.OpenReadAsync(_container, path, properties.ETag, ct).ConfigureAwait(false);
        }
        catch (Azure.RequestFailedException ex) when (ex.Status == 412)
        {
            // The blob changed after the size check: not the report that was measured, so it is not read.
            _logger.LogWarning("Import batch {BatchId}: staged {Report} report changed during the read; not read", batchId, name);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.Missing);
        }

        await using var _ = stream;
        if (stream is null)
        {
            return new OnboardingStagedReport(OnboardingStagedReportStatus.Missing);
        }

        // At most one byte past the measured size (itself within the cap) is read, so the buffer is sized by the report, not by the cap
        // (review pass 1, K3). A blob that grew after the size check is never read whole: the bytes read are not the measured report, so
        // the cap check below or the hash check refuses it.
        var buffer = new byte[Math.Min(Math.Max(properties.ContentLength, 0), maxBytes) + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        if (total > maxBytes)
        {
            return new OnboardingStagedReport(OnboardingStagedReportStatus.TooLarge);
        }

        var content = buffer.AsSpan(0, total).ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        if (!string.Equals(sha, hash, StringComparison.Ordinal))
        {
            _logger.LogWarning("Import batch {BatchId}: staged {Report} report does not match its hash; nothing returned", batchId, name);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.HashMismatch, Sha256: sha);
        }

        return new OnboardingStagedReport(OnboardingStagedReportStatus.Verified, content, sha);
    }

    [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReportHash();
}
