using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;

/// <summary>
/// #4948: the after-create step (<see cref="CoreAncestorAfterWriteRestamp"/>, the real one) in the states a writer must answer the same in:
/// one that throws, one that reports a failure, and one that does not end. Shared by the tests of every writer that creates a row directly.
/// </summary>
internal static class AfterCreateSteps
{
    public const string Throws = "throws", Fails = "fails", DoesNotEnd = "does-not-end";

    /// <summary>The text of the fault: no log a writer keeps may hold it.</summary>
    public const string FaultText = "the text of a fault";

    public static CoreAncestorAfterWriteRestamp Of(string state) => state switch
    {
        Throws => new(new CoreAncestorRestamper(Mock.Of<IGenericEntityService>(), Resolver(Faulting), new ThrowingLogger())),
        Fails => new(new CoreAncestorRestamper(Mock.Of<IGenericEntityService>(), Resolver(Faulting), NullLogger<CoreAncestorRestamper>.Instance)),
        DoesNotEnd => new(new CoreAncestorRestamper(
            Mock.Of<IGenericEntityService>(), Resolver(new TaskCompletionSource<IReadOnlySet<string>>().Task), NullLogger<CoreAncestorRestamper>.Instance)),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    /// <summary>A step that still runs at the time limit and faults, with <paramref name="text"/>, when <c>Fault</c> is called.</summary>
    public static (CoreAncestorAfterWriteRestamp Step, Action Fault) FaultsLate(string text)
    {
        var columns = new TaskCompletionSource<IReadOnlySet<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (new(new CoreAncestorRestamper(Mock.Of<IGenericEntityService>(), Resolver(columns.Task), new ThrowingLogger(text))),
            () => columns.SetException(new TimeoutException(text)));
    }

    /// <summary>Store <paramref name="sent"/> in <paramref name="world"/> under <paramref name="id"/>, as its create does.</summary>
    public static void Store(this StampWorld world, Entity sent, Guid id)
    {
        var row = new Entity(sent.LogicalName, id);
        foreach (var attribute in sent.Attributes) row[attribute.Key] = attribute.Value;
        world.Service.CreateAsync(row, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>The columns of <paramref name="row"/> the step may not write: every one but the stamp's.</summary>
    public static Dictionary<string, object> BesidesTheStamp(Entity row) => row.Attributes
        .Where(a => !CoreAncestorResolver.CoreAncestorLookups.Any(l => l.LookupAttribute == a.Key))
        .ToDictionary(a => a.Key, a => a.Value);

    private static Task<IReadOnlySet<string>> Faulting => Task.FromException<IReadOnlySet<string>>(new TimeoutException(FaultText));

    private static CoreAncestorResolver Resolver(Task<IReadOnlySet<string>> columns) =>
        new(Mock.Of<IGenericEntityService>(), (_, _) => columns, NullLogger<CoreAncestorResolver>.Instance);

    /// <summary>The restamper catches what its reads and writes throw; its own log call is outside that, so this makes the step itself throw.</summary>
    private sealed class ThrowingLogger(string text = FaultText) : ILogger<CoreAncestorRestamper>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException(text);
    }
}
