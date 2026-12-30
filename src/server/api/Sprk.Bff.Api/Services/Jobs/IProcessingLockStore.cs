namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// The four atomic operations the processing lock of <see cref="IdempotencyService"/> needs of its store. Each write names the exact value it
/// expects to find, so two callers at the same moment can never both succeed. A store that gives no answer throws
/// <see cref="ProcessingLockUnavailableException"/>.
/// </summary>
/// <remarks>
/// Component Justification (CLAUDE.md §11): (1) Existing: <c>IDistributedCache</c>, which the lock used, and <c>IScheduledJobLease</c>, whose
/// Redis approach this copies. (2) Extension: <c>IDistributedCache</c> has no set-if-absent and no compare-and-replace, and the scheduler's
/// lease is keyed by job id, has no owner a redelivery can take over from, and is reserved for the scheduler host (WorkloadPlacementGuardTests).
/// (3) Cost of doing nothing: two callers that arrive together both read "free" and both hold the lock, so the work runs twice (#4300).
/// </remarks>
public interface IProcessingLockStore
{
    /// <summary>The value stored under <paramref name="key"/>, or <see langword="null"/> when there is none or it has expired.</summary>
    Task<string?> ReadAsync(string key);

    /// <summary>Stores <paramref name="value"/> for <paramref name="duration"/> only when <paramref name="key"/> holds nothing. True when it did.</summary>
    Task<bool> TakeAsync(string key, string value, TimeSpan duration);

    /// <summary>Replaces the value for <paramref name="duration"/> only while <paramref name="key"/> holds exactly <paramref name="expected"/>. True when it did.</summary>
    Task<bool> ReplaceAsync(string key, string expected, string value, TimeSpan duration);

    /// <summary>Removes <paramref name="key"/> only while it holds exactly <paramref name="expected"/>. True when it did.</summary>
    Task<bool> RemoveAsync(string key, string expected);
}
