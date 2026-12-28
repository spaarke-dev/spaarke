namespace Sprk.Rules.Job;

/// <summary>The one message an execution works on.</summary>
internal interface IRunMessage
{
    ReadOnlyMemory<byte> Body { get; }

    /// <summary>How many times the broker has delivered it, this delivery included.</summary>
    int DeliveryCount { get; }

    Task RenewLockAsync(CancellationToken ct);

    Task CompleteAsync(CancellationToken ct);

    Task DeadLetterAsync(string reason, string code, CancellationToken ct);
}

/// <summary>The job's completion queue.</summary>
internal interface ICompletionSender
{
    Task SendAsync(RunRequest request, string outcome, CancellationToken ct);
}

/// <summary>The private container that holds the runs.</summary>
internal interface IRunStore
{
    /// <summary>The blob's bytes, or null when it does not exist.</summary>
    Task<byte[]?> ReadAsync(string path, CancellationToken ct);

    Task<bool> ExistsAsync(string path, CancellationToken ct);

    /// <summary>Creates the blob; does nothing when it already exists.</summary>
    Task CreateIfAbsentAsync(string path, byte[] content, CancellationToken ct);

    /// <summary>Takes the exclusive lease on a blob, or returns null when another execution has it. It lapses by itself if this process dies.</summary>
    Task<IRunLease?> TryLeaseAsync(string path, CancellationToken ct);
}

internal interface IRunLease
{
    Task RenewAsync(CancellationToken ct);

    Task ReleaseAsync(CancellationToken ct);
}
