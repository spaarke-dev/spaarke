namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// The processing lock could not be asked for: its store gave no answer (issues #4300, #984). It says neither "taken" nor "held by another
/// owner", so the caller must not work as if it held the lock, and must not report the work as another's either: a job fails retryably, a
/// route answers "try again".
/// </summary>
/// <remarks>
/// Deliberately not an <see cref="OperationCanceledException"/>: a store fault is not the caller's own cancellation, and the callers' catch
/// filters tell the two apart by type.
/// </remarks>
public sealed class ProcessingLockUnavailableException : Exception
{
    /// <summary>The <see cref="JobOutcome"/> error text of a job that could not ask for its lock (a log and dead-letter reason).</summary>
    public const string JobError = "ProcessingLockUnavailable";

    public ProcessingLockUnavailableException(string message)
        : base(message)
    {
    }

    public ProcessingLockUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
