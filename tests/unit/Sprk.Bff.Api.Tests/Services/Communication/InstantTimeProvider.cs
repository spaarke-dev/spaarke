namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// A clock whose timers fire at once, for tests that build the real <c>EmailChannelSender</c> over a Graph fake whose Sent Items read
/// finds nothing: the sender's retry wait (task 243) then ends immediately instead of sleeping on the real clock
/// (testing.md: a clock, never <c>Task.Delay</c>). Tests that assert the wait itself use a paced fake clock instead.
/// </summary>
internal sealed class InstantTimeProvider : TimeProvider
{
    public static InstantTimeProvider Instance { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
}
