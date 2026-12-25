using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>Synthetic facts and envelopes for the batch signal tests (task 063). Nothing here is customer data.</summary>
internal static class ImportBatchSignalTestData
{
    public static readonly Guid BatchId = Guid.Parse("06300000-0000-4000-8000-0000000000b1");
    public const string CustomerId = "acme";
    public const string PolicyHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    public static readonly DateOnly Cutover = new(2027, 1, 15);
    public static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 30, 0, TimeSpan.Zero);

    public static readonly ImportBatchSignalType[] AllTypes = Enum.GetValues<ImportBatchSignalType>();

    // xUnit needs public test members and the contract's types are internal, so theories carry the type as its int value.
    public static IEnumerable<object[]> Types() => AllTypes.Select(t => new object[] { (int)t });

    public static ImportBatchSignalType Type(int value) => (ImportBatchSignalType)value;

    /// <summary>The person a test batch names for its release and its rollback.</summary>
    public static readonly Guid PersonId = Guid.Parse("06300000-0000-4000-8000-0000000000a1");

    /// <summary>Facts of a batch in the status <paramref name="type"/> needs, with the persons of both end statuses.</summary>
    public static ImportBatchSignalFacts FactsFor(ImportBatchSignalType type) =>
        new(BatchId, ImportBatchSignalContract.RequiredBatchStatus(type), PersonId, PersonId, CustomerId, Cutover, PolicyHash);

    public static ImportBatchSignalEnvelope EnvelopeFor(ImportBatchSignalType type, string? releaseId = null, string? correlationId = "corr-063")
    {
        var refusal = ImportBatchSignalContract.TryPrepare(FactsFor(type), type, correlationId, releaseId, Now, out var envelope);
        if (refusal is not null)
        {
            throw new InvalidOperationException($"The test envelope was refused: {refusal}");
        }

        return envelope!;
    }
}
