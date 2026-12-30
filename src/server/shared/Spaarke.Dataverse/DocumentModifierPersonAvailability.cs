using Microsoft.Extensions.Logging;

namespace Spaarke.Dataverse;

/// <summary>
/// Whether <see cref="DocumentModifierPersonColumn.LogicalName"/> exists in this environment, learned from the faults that say
/// it does not (GitHub #3677). The BFF can be deployed before <c>scripts/Set-DocumentModifiedByPersonSchema.ps1</c> has added the
/// column; a read or write that names it then faults. This type turns that fault into "retry once without the column", and
/// remembers it for <see cref="AbsentFor"/> so the next requests do not each pay a failed round trip. The latch expires, so the
/// column is used again soon after the script runs, with no restart.
/// </summary>
/// <remarks>
/// <para><b>Precise.</b> Only a fault that names <c>sprk_modifiedbyperson</c> as the missing column latches
/// (<see cref="DataverseSchemaFaults.IsMissingColumnFault"/>); every other fault propagates unchanged.</para>
/// <para><b>Shared and thread-safe.</b> One instance serves every writer and reader of the column in the process
/// (<see cref="Shared"/>); the latch is a single timestamp read and written atomically. Time comes from a
/// <see cref="TimeProvider"/>, so a test drives expiry with a fake clock.</para>
/// <para><b>Logged once per latch</b> at Warning, with <see cref="MissingColumnEvent"/>: the request that latches logs, the
/// ones that find the latch already set do not.</para>
/// </remarks>
public sealed class DocumentModifierPersonAvailability
{
    /// <summary>How long the column is treated as absent after a fault that says it is.</summary>
    public static readonly TimeSpan DefaultAbsentFor = TimeSpan.FromMinutes(10);

    /// <summary>The Warning logged once each time the column is latched as absent.</summary>
    public static readonly EventId MissingColumnEvent = new(36771, "DocumentModifiedByPersonColumnMissing");

    /// <summary>The instance every production reader and writer uses unless it is handed another (tests hand their own).</summary>
    public static DocumentModifierPersonAvailability Shared { get; } = new();

    private readonly TimeProvider _time;
    private long _absentUntilTicks; // UTC ticks; 0 = not latched. Written with Volatile/Interlocked.

    public DocumentModifierPersonAvailability(TimeProvider? time = null, TimeSpan? absentFor = null)
    {
        _time = time ?? TimeProvider.System;
        AbsentFor = absentFor ?? DefaultAbsentFor;
    }

    /// <summary>How long a latch lasts.</summary>
    public TimeSpan AbsentFor { get; }

    /// <summary>True while the latch is set: the column is not read or written.</summary>
    public bool IsAbsent => _time.GetUtcNow().UtcTicks < Volatile.Read(ref _absentUntilTicks);

    /// <summary>
    /// If <paramref name="fault"/> is Dataverse saying the column does not exist, latches it absent and logs once; returns true so
    /// the caller retries without the column. False for any other fault, which the caller rethrows (nothing is latched).
    /// </summary>
    public bool OnFault(Exception? fault, ILogger logger)
    {
        if (!DataverseSchemaFaults.IsMissingColumnFault(fault, DocumentModifierPersonColumn.LogicalName))
            return false;

        Latch(logger, fault);
        return true;
    }

    /// <summary><see cref="OnFault"/> for a Web API response whose body text is the error (the check-in PATCH).</summary>
    public bool OnFaultText(string? errorBody, ILogger logger)
    {
        if (string.IsNullOrEmpty(errorBody))
            return false;
        return OnFault(new InvalidOperationException(errorBody), logger);
    }

    /// <summary>
    /// Runs <paramref name="operation"/> with the column (<c>true</c>) unless it is latched absent; on a fault that says the column
    /// is missing, latches it and runs the operation once more without it (<c>false</c>). Any other fault propagates unchanged.
    /// <paramref name="usesColumn"/> = false (a write with no person to record) skips all of it.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<bool, Task<T>> operation, ILogger logger, bool usesColumn = true)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!usesColumn || IsAbsent)
            return await operation(false).ConfigureAwait(false);

        try
        {
            return await operation(true).ConfigureAwait(false);
        }
        catch (Exception ex) when (OnFault(ex, logger))
        {
            return await operation(false).ConfigureAwait(false);
        }
    }

    private void Latch(ILogger logger, Exception? fault)
    {
        var until = _time.GetUtcNow().UtcTicks + AbsentFor.Ticks;
        var previous = Interlocked.Exchange(ref _absentUntilTicks, until);
        var wasLatched = _time.GetUtcNow().UtcTicks < previous;
        if (!wasLatched)
        {
            logger.LogWarning(
                MissingColumnEvent, fault,
                "{Column} does not exist on sprk_document in this environment; \"Modified by\" falls back to modifiedby until it is added "
                + "(run scripts/Set-DocumentModifiedByPersonSchema.ps1). The column is not used for {Minutes} minutes.",
                DocumentModifierPersonColumn.LogicalName, AbsentFor.TotalMinutes);
        }
    }
}
