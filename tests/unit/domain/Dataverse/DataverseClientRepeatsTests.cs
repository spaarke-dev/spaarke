using System.Diagnostics;
using System.Reflection;
using FluentAssertions;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk.Messages;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The wait the installed Dataverse client makes between two repeats of a call: a cancelled token ends it at once. A write whose time limit is a token
/// (<c>WriteTimeLimit</c>) relies on it. The client then sends nothing more: it looks at the token before every send, and before every wait.
/// </summary>
/// <remarks>The wait is a method of the client that is not public, so by reflection. A version of the client that no longer has it is a reason to look again
/// at what a cancelled token does.</remarks>
public sealed class DataverseClientRepeatsTests
{
    private static async Task WaitAsync(TimeSpan pause, CancellationToken token)
    {
        var assembly = typeof(ServiceClient).Assembly;
        var wait = assembly.GetType("Microsoft.PowerPlatform.Dataverse.Client.Utilities", throwOnError: true)!
            .GetMethod("RetryRequest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        wait.Should().NotBeNull("the client waits here between two repeats");
        var log = Activator.CreateInstance(assembly.GetType("Microsoft.PowerPlatform.Dataverse.Client.DataverseTraceLogger", throwOnError: true)!,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.OptionalParamBinding, null, [""], null);
        await (Task)wait!.Invoke(null,
            [new UpdateRequest(), Guid.NewGuid(), pause, Stopwatch.StartNew(), log, null, false, pause, new TimeoutException(), "", 0, true, "", token])!;
    }

    [Fact]
    public async Task TheClientWaitsBetweenTwoRepeats()
    {
        var watch = Stopwatch.StartNew();

        await WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);

        watch.Elapsed.Should().BeGreaterThan(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task ACancelledToken_EndsTheWaitAtOnce()
    {
        await WaitAsync(TimeSpan.Zero, CancellationToken.None); // the first call takes longer than the limit below
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();

        await FluentActions.Awaiting(() => WaitAsync(TimeSpan.FromMinutes(5), limit.Token)).Should().ThrowAsync<OperationCanceledException>();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(1));
    }
}
