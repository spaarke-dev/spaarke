using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// Whether a landing column (task 012's <c>sprk_importbatch</c>, <c>sprk_contentnotmigrated</c>) exists in this environment,
/// asked of Dataverse metadata once and remembered (data onboarding task 016, owner decision 2026-12-14). An interactive read
/// that selects such a column fails with "attribute does not exist" where task 012's schema is not applied; the read asks this
/// probe first and leaves the column out when it is absent, so the BFF can deploy before task 012 is applied. The guard then
/// sees "no batch" (the pre-016 behaviour) and is inert until the schema lands.
/// </summary>
/// <remarks>
/// <para><b>Cached.</b> A present column is remembered for the life of the process (a column is not removed). An absent one is
/// remembered for <see cref="AbsentRecheck"/> only, so applying task 012 is seen within minutes with no restart: the guard must
/// not stay inert for a process's life after the schema it guards lands.</para>
/// <para><b>Fails closed.</b> A probe that faults answers "present" and is not cached: the read then selects the column, and a
/// fault that is real surfaces on the read as it did before this probe. Answering "absent" would silently disable the guard.</para>
/// <para>The probe is a delegate (<c>table, column, ct</c> → exists), so the SDK client and the Web API client each supply their
/// own metadata call and a test supplies a counting fake.</para>
/// </remarks>
public sealed class LandingColumnProbe
{
    /// <summary>How long an "absent" answer is trusted before the metadata is asked again.</summary>
    public static readonly TimeSpan AbsentRecheck = TimeSpan.FromMinutes(5);

    private readonly Func<string, string, CancellationToken, Task<bool>> _exists;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(string Table, string Column), Answer> _answers = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LandingColumnProbe(
        Func<string, string, CancellationToken, Task<bool>> exists, ILogger logger, TimeProvider? time = null)
    {
        _exists = exists ?? throw new ArgumentNullException(nameof(exists));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>True when <paramref name="column"/> exists on <paramref name="table"/> (or when that cannot be told: see the type remarks).</summary>
    public async Task<bool> ExistsAsync(string table, string column, CancellationToken ct = default)
    {
        var key = (table.ToLowerInvariant(), column.ToLowerInvariant());
        if (TryCached(key, out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryCached(key, out cached))
            {
                return cached;
            }

            bool exists;
            try
            {
                exists = await _exists(table, column, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex, "Landing column probe for {Table}.{Column} failed ({ExceptionType}); the column is selected (fail closed) and the probe is not cached",
                    table, column, ex.GetType().Name);
                return true;
            }

            _answers[key] = new Answer(exists, exists ? null : _time.GetUtcNow() + AbsentRecheck);
            if (!exists)
            {
                _logger.LogInformation(
                    "{Table}.{Column} does not exist in this environment (data onboarding schema not applied); reads leave it out and MigrationGuard sees no batch until it does",
                    table, column);
            }

            return exists;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The members of <paramref name="columns"/> that exist on <paramref name="table"/>, in the order given.</summary>
    public async Task<IReadOnlyList<string>> PresentAsync(string table, IEnumerable<string> columns, CancellationToken ct = default)
    {
        var present = new List<string>();
        foreach (var column in columns)
        {
            if (await ExistsAsync(table, column, ct).ConfigureAwait(false))
            {
                present.Add(column);
            }
        }

        return present;
    }

    private bool TryCached((string Table, string Column) key, out bool exists)
    {
        if (_answers.TryGetValue(key, out var answer) && (answer.Exists || _time.GetUtcNow() < answer.RecheckAt))
        {
            exists = answer.Exists;
            return true;
        }

        exists = false;
        return false;
    }

    private readonly record struct Answer(bool Exists, DateTimeOffset? RecheckAt);
}
