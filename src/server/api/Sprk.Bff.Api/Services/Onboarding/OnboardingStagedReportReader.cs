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
/// The BFF's ONE read of onboarding staging (spaarke-data-onboarding-r1 task 036c; uac-r2 ruling 2026-12-08 (b)-(d)): a batch's
/// validation report, at a path built server-side from the batch id and the batch's own report hash (<see cref="PathOf"/>, the job's
/// <c>StagingPaths.ValidationReport</c> rule; an ArchTest pins the two), never from a request. The size is checked BEFORE the read, the read is pinned to the
/// blob the size check saw (ETag), and the SHA-256 is compared with the batch's report hash before anything is returned: on a mismatch
/// nothing is returned, so nothing can be copied. There is no listing and no other read: the BFF's grant on staging would let it read the
/// raw staged rows, and this class is the only code that reads staging at all.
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
    public static string PathOf(Guid batchId, string batchReportHash)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A batch id (a non-empty GUID) is required.", nameof(batchId));
        }

        if (!IsReportHash(batchReportHash))
        {
            throw new ArgumentException("A report hash (64 lower-case hex characters) is required.", nameof(batchReportHash));
        }

        return $"{batchId:D}/reports/validation-{batchReportHash}.json";
    }

    /// <summary>
    /// Reads the batch's validation report and hashes the bytes it read. The hash names the report and is what the bytes are compared with.
    /// Storage faults propagate.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="batchReportHash">The batch's own <c>sprk_reporthash</c>, as it is stored; never a request's.</param>
    /// <param name="ct">Cancels the read.</param>
    public virtual async Task<OnboardingStagedReport> ReadVerifiedAsync(Guid batchId, string batchReportHash, CancellationToken ct)
    {
        if (!IsReportHash(batchReportHash))
        {
            _logger.LogWarning("Import batch {BatchId}: its report hash is not a hash; the staged validation report was not read", batchId);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.HashInvalid);
        }

        var path = PathOf(batchId, batchReportHash);
        if (_gateway is null)
        {
            return new OnboardingStagedReport(OnboardingStagedReportStatus.NotConfigured);
        }

        var properties = await _gateway.GetPropertiesAsync(_container, path, ct).ConfigureAwait(false);
        if (properties is null)
        {
            _logger.LogWarning("Import batch {BatchId}: no staged validation report", batchId);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.Missing);
        }

        if (properties.ContentLength > _maxBytes)
        {
            _logger.LogWarning("Import batch {BatchId}: staged validation report is {Length} bytes, over the cap {Cap}; not read",
                batchId, properties.ContentLength, _maxBytes);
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
            _logger.LogWarning("Import batch {BatchId}: staged validation report changed during the read; not read", batchId);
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
        var buffer = new byte[Math.Min(Math.Max(properties.ContentLength, 0), _maxBytes) + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        if (total > _maxBytes)
        {
            return new OnboardingStagedReport(OnboardingStagedReportStatus.TooLarge);
        }

        var content = buffer.AsSpan(0, total).ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        if (!string.Equals(sha, batchReportHash, StringComparison.Ordinal))
        {
            _logger.LogWarning("Import batch {BatchId}: staged validation report does not match the batch's report hash; nothing copied", batchId);
            return new OnboardingStagedReport(OnboardingStagedReportStatus.HashMismatch, Sha256: sha);
        }

        return new OnboardingStagedReport(OnboardingStagedReportStatus.Verified, content, sha);
    }

    [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReportHash();
}
