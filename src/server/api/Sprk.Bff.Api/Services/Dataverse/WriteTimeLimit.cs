namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): how long what a write was decided on may be used, measured on a monotonic clock from before it was read.
/// Every send starts with <see cref="StartSend"/>, which looks at the limit and gives the send a limit of its own; <see cref="SendAsync{T}"/> does both.
/// </summary>
/// <remarks>
/// <para><b>Three answers.</b> The limit is past: <see cref="WriteTooLateException"/>, and nothing was sent. The send met <see cref="MaxCommitTime"/>:
/// <see cref="TimeoutException"/> (with <see cref="StartSend"/> the cancellation itself), and whether it was stored is not known. Anything else is the send's own answer or fault, the caller's cancellation included.</para>
/// <para><b>What <see cref="MaxCommitTime"/> ends.</b> The token ends a wait for a sign-in, and the waits and repeats the Dataverse client makes by itself; nothing
/// is sent after it. A call that is on its way when the token is cancelled can still be stored, within the time limit of one call.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: the version condition of a write covers the record that is written, and cancellation tokens
/// cover the caller. (2) Extension: neither says how old another record's values are that the write carries. (3) Cost of doing nothing: the time
/// the follow-up of a changed right waits before it closes a request (<c>IpFactsChangedJob.LateAfter</c>) has nothing to be derived from.</para>
/// <para>ADR-010: a plain class; no DI registration.</para>
/// </remarks>
internal sealed class WriteTimeLimit
{
    /// <summary>The longest one send may take, with the repeats its client makes.</summary>
    internal static readonly TimeSpan MaxCommitTime = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _clock;
    private readonly TimeSpan _validFor;
    private readonly long _started;

    private WriteTimeLimit(TimeProvider clock, TimeSpan validFor)
    {
        _clock = clock;
        _validFor = validFor;
        _started = clock.GetTimestamp();
    }

    /// <summary>A limit that starts now: made before the first read of what the write is decided on.</summary>
    internal static WriteTimeLimit Starting(TimeProvider clock, TimeSpan validFor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new(clock, validFor);
    }

    /// <summary>The time left; zero or less when the limit is past.</summary>
    internal TimeSpan Left => _validFor - _clock.GetElapsedTime(_started);

    /// <summary>Starts one send: what it sends goes out with <see cref="Send.Token"/>, directly after this. Asked for every send, a repeat with other values
    /// included.</summary>
    /// <exception cref="WriteTooLateException">The limit is past. Nothing may be sent.</exception>
    internal Send StartSend(CancellationToken ct) => Left > TimeSpan.Zero ? new(_clock, ct) : throw new WriteTooLateException();

    /// <summary>Sends one write (see the class remarks). Called for every send, a repeat with other values included.</summary>
    /// <exception cref="WriteTooLateException">The limit is past. Nothing was sent.</exception>
    /// <exception cref="TimeoutException">The send met <see cref="MaxCommitTime"/>. Whether it was stored is not known.</exception>
    internal async Task<T> SendAsync<T>(Func<CancellationToken, Task<T>> send, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(send);
        using var started = StartSend(ct);
        try
        {
            return await send(started.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (started.MetItsLimit && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("The write met its time limit. Whether it was stored is not known.", ex);
        }
    }

    /// <inheritdoc cref="SendAsync{T}"/>
    internal Task SendAsync(Func<CancellationToken, Task> send, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(send);
        return SendAsync(async token =>
        {
            await send(token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    /// <summary>One send and its own limit, <see cref="MaxCommitTime"/> from its start.</summary>
    internal sealed class Send : IDisposable
    {
        private readonly CancellationTokenSource _limit;
        private readonly CancellationTokenSource _stop;

        internal Send(TimeProvider clock, CancellationToken ct)
        {
            _limit = new CancellationTokenSource(MaxCommitTime, clock);
            _stop = CancellationTokenSource.CreateLinkedTokenSource(_limit.Token, ct);
        }

        /// <summary>Cancelled at the send's limit, and with the caller's token.</summary>
        internal CancellationToken Token => _stop.Token;

        /// <summary>The send met its limit: whether it was stored is not known.</summary>
        internal bool MetItsLimit => _limit.IsCancellationRequested;

        /// <inheritdoc />
        public void Dispose()
        {
            _stop.Dispose();
            _limit.Dispose();
        }
    }
}

/// <summary>What a write was decided on is older than its <see cref="WriteTimeLimit"/>. That write was not sent.</summary>
internal sealed class WriteTooLateException() : Exception("What the write was decided on was read too long ago. It was not sent.");
