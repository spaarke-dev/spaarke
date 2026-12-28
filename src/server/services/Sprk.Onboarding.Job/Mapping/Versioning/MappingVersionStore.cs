using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Versioning;

/// <summary>The files of a mapping: the definition, and the YAML files beside it by name (<c>docket-crosswalk.yaml</c>).</summary>
public sealed record MappingFiles(string Definition, IReadOnlyDictionary<string, string> Companions);

/// <summary>One stored version of a customer's mapping for one source system. It never changes once written.</summary>
/// <remarks>A version is stored as this record reads it, for good: a further member is optional, never <c>required</c>.</remarks>
public sealed record MappingVersion
{
    /// <summary>The version number, from 1 without a gap; a batch pins it (<c>sprk_mappingversion</c>).</summary>
    public required int Version { get; init; }

    /// <summary>The SHA-256 (hex) of the content. It does not change with comments, white space or key order.</summary>
    public required string Hash { get; init; }

    /// <summary>The files as they were saved.</summary>
    public required MappingFiles Files { get; init; }

    /// <summary>What this version changes in the one before it; empty for the first.</summary>
    public required IReadOnlyList<MappingChange> Changes { get; init; }

    /// <summary>What the files say, by path: what the hash and the changes are taken from.</summary>
    public required IReadOnlyDictionary<string, string> Content { get; init; }
}

/// <summary>The outcome of a save.</summary>
/// <param name="Version">The version that holds the saved content, or null when the files do not load.</param>
/// <param name="Created">Whether this save made it; false when the latest version already says the same.</param>
/// <param name="Errors">Why the files do not load; a companion's reason starts with its name.</param>
public sealed record MappingSaveResult(MappingVersion? Version, bool Created, IReadOnlyList<MappingLoadError> Errors);

/// <summary>
/// The versions of each customer's mapping per source system (spec FR-06, design §7.5). A save that says something new makes the next
/// version, with its hash and what it changes; a save that says the same makes none. Only files that load are stored.
/// </summary>
/// <remarks>
/// <para>The versions live in the staging store and nowhere else (NFR-07), as entries of its ledger: that is where the store keeps
/// content it writes once and never replaces. They outlive a batch, so they stand under an id of their own, made from the customer and
/// the source system (<see cref="HistoryIdFor"/>). Two saves at the same moment cannot both take a number: the ledger refuses the second,
/// which then takes the next one.</para>
/// <para>Logs carry the customer id, the source system, version, hash and counts.</para>
/// </remarks>
public sealed partial class MappingVersionStore(IStagingStore staging, MappingDefinitionLoader loader, ILogger<MappingVersionStore> logger)
{
    private const string Ledger = "mapping_versions";

    /// <summary>Saves <paramref name="files"/> as the customer's mapping for the source system the definition names.</summary>
    /// <param name="customerId">The customer id (<c>sprk_customerid</c> of the batch).</param>
    /// <param name="files">The definition with every companion file: one that is left out is gone from the new version.</param>
    /// <param name="ct">Cancels the save.</param>
    public async Task<MappingSaveResult> SaveAsync(string customerId, MappingFiles files, CancellationToken ct = default)
    {
        CheckCustomer(customerId);
        ArgumentNullException.ThrowIfNull(files);

        var loaded = loader.Load(files.Definition);
        var errors = loaded.Errors.ToList();
        var companions = files.Companions.Select(file => KeyValuePair.Create(file.Key, Read(file.Key, file.Value, errors))).ToList();
        if (loaded.Definition is not { } definition || errors.Count > 0)
        {
            return new(null, false, errors);
        }

        var content = MappingContent.Of(definition, companions!);
        var hash = MappingContent.HashOf(content);
        var history = HistoryIdFor(customerId, definition.Source.System);
        while (true)
        {
            var latest = await GetLatestAsync(customerId, definition.Source.System, ct).ConfigureAwait(false);
            if (latest?.Hash == hash)
            {
                return new(latest, false, []);
            }

            var next = new MappingVersion
            {
                Version = (latest?.Version ?? 0) + 1,
                Hash = hash,
                Files = files with { Companions = new SortedDictionary<string, string>(files.Companions.ToDictionary(), StringComparer.Ordinal) },
                Changes = latest is null ? [] : MappingDiff.Between(latest.Content, content),
                Content = content,
            };

            bool created;
            try
            {
                created = await staging.AppendLedgerEntryAsync(history, Ledger, EntryId(next.Version), BinaryData.FromObjectAsJson(next), ct).ConfigureAwait(false);
            }
            catch (StagingException ex) when (ex.Code == StagingErrorCodes.LedgerConflict)
            {
                continue; // another save took the number; compare with what it stored
            }

            if (!created)
            {
                return new(next, false, []); // another save stored the very same version first
            }

            logger.LogInformation(
                "Mapping version saved. CustomerId={CustomerId} SourceSystem={SourceSystem} Version={Version} Hash={Hash} Changes={Changes}",
                customerId, definition.Source.System, next.Version, hash, next.Changes.Count);
            return new(next, true, []);
        }
    }

    /// <summary>The version <paramref name="version"/>, or null when it was never saved.</summary>
    public async Task<MappingVersion?> GetAsync(string customerId, string sourceSystem, int version, CancellationToken ct = default)
    {
        await foreach (var entry in staging.ReadLedgerAsync(Checked(customerId, sourceSystem), Ledger, EntryId(version), ct).ConfigureAwait(false))
        {
            return entry.Content.ToObjectFromJson<MappingVersion>();
        }

        return null;
    }

    /// <summary>The newest version, or null when none was saved.</summary>
    public async Task<MappingVersion?> GetLatestAsync(string customerId, string sourceSystem, CancellationToken ct = default)
    {
        BinaryData? latest = null;
        await foreach (var entry in staging.ReadLedgerAsync(Checked(customerId, sourceSystem), Ledger, ct: ct).ConfigureAwait(false))
        {
            latest = entry.Content; // the ledger gives its entries in id order
        }

        return latest?.ToObjectFromJson<MappingVersion>();
    }

    /// <summary>The newest version for the customer and the source system of <paramref name="batch"/>, or null when none was saved.</summary>
    /// <param name="batch">The batch, read with <see cref="ImportBatchStore.CustomerIdColumn"/> and <see cref="ImportBatchStore.SourceSystemColumn"/>.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<MappingVersion?> GetLatestAsync(ImportBatchSnapshot batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);

        if (batch.Extra[ImportBatchStore.CustomerIdColumn] is not string customer || batch.Extra[ImportBatchStore.SourceSystemColumn] is not string system)
        {
            return null;
        }

        try
        {
            return await GetLatestAsync(customer, system, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return null; // no mapping can stand under a customer or a source system of another form
        }
    }

    /// <summary>
    /// The id the versions of one customer and source system stand under in the staging store, in the place of a batch id: a name-based
    /// Guid, as <c>ImportBatchStore.BatchIdFor</c> makes one for a batch.
    /// </summary>
    internal static Guid HistoryIdFor(string customerId, string sourceSystem)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"onboarding-mapping|{customerId}|{sourceSystem}")).AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    private static MarkedNode? Read(string file, string yaml, List<MappingLoadError> errors)
    {
        var found = new List<MappingLoadError>();
        var root = MarkedYaml.Read(yaml, found);
        errors.AddRange(found.Select(error => error with { Reason = $"{file}: {error.Reason}" }));
        return root;
    }

    private static string EntryId(int version)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        return FormattableString.Invariant($"v{version:D9}");
    }

    private static Guid Checked(string customerId, string sourceSystem)
    {
        CheckCustomer(customerId);
        return SourceKey.ValidateSourceSystem(sourceSystem) is { } code
            ? throw new ArgumentException($"The source system is not a registered code ({code}).", nameof(sourceSystem))
            : HistoryIdFor(customerId, sourceSystem);
    }

    // One spelling per customer: another one would start a history of its own.
    private static void CheckCustomer(string customerId)
    {
        if (customerId is null || !CustomerId().IsMatch(customerId))
        {
            throw new ArgumentException("The customer id does not have the form of the customerId standard.", nameof(customerId));
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9]{2,7}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CustomerId();
}
