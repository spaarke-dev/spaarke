using System.Reflection;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: both reinstatement routes ask whether a right can be reinstated here (<c>IpStageChange.NotAvailableRefusal</c>) after the request's shape
/// and the caller's access to the right, and before anything else. Read from the compiled IL of <c>PreviewReinstatementAsync</c> and <c>ReinstateAsync</c>: what each
/// calls of ours before that question is a closed list (<see cref="AllowedBefore"/>), and the caller's access is in it. That <c>ReinstateAsync</c> is the one way to
/// <c>DecisionRecordWriter.CommitIpReinstateAsync</c> is <see cref="IpCloseWriterCallSiteGuardTests"/>'s to show, and what the answer does is the host tests'.
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls.
/// </summary>
public sealed class IpReinstatementAvailabilityGuardTests
{
    private const string Question = "NotAvailableRefusal";
    private const string Access = "CheckRightAsync";

    /// <summary>The request's shape and its refusal, the right read as the caller, the caller's access.</summary>
    private static readonly string[] AllowedBefore = ["ParseReinstatement", "LatestToday", "Refuse", "ReadStoredAsync", Access];

    private static List<string> Problems(Type type, string method)
    {
        var body = IlCallScan.CompiledBody(type.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!);
        // Ours only, and no accessor: what it can read or write goes through one of these.
        var calls = IlCallScan.ReferencedMethods(body)
            .Where(m => !m.IsSpecialName && m.DeclaringType?.Assembly.GetName().Name is { } name
                        && (name.StartsWith("Sprk.", StringComparison.Ordinal) || name.StartsWith("Spaarke.", StringComparison.Ordinal)))
            .Select(m => m.Name).ToList();
        var asked = calls.IndexOf(Question);
        if (asked < 0)
            return [$"{method} never asks {Question}"];
        var before = calls.Take(asked).ToList();
        var problems = before.Except(AllowedBefore, StringComparer.Ordinal).Select(c => $"{method} calls {c} before it asks {Question}").ToList();
        if (!before.Contains(Access))
            problems.Add($"{method} asks {Question} before the caller's access ({Access})");
        return problems;
    }

    [Theory(DisplayName = "IP reinstatement: whether it is available is asked after the caller's access and before anything else")]
    [InlineData("PreviewReinstatementAsync")]
    [InlineData("ReinstateAsync")]
    public void TheQuestionComesFirst(string route) => Assert.Empty(Problems(typeof(IpStageChange), route));

    [Theory(DisplayName = "IP reinstatement availability controls: a record read first, access asked after, and no question fire; the right order does not")]
    [InlineData(nameof(IpReinstatementAvailabilityControls.InOrderAsync), 0)]
    [InlineData(nameof(IpReinstatementAvailabilityControls.RecordFirstAsync), 1)]
    [InlineData(nameof(IpReinstatementAvailabilityControls.AccessAfterAsync), 1)]
    [InlineData(nameof(IpReinstatementAvailabilityControls.NeverAskedAsync), 1)]
    public void Controls(string method, int problems) => Assert.Equal(problems, Problems(typeof(IpReinstatementAvailabilityControls), method).Count);
}

/// <summary>CONTROLS for <see cref="IpReinstatementAvailabilityGuardTests"/>, never called by product code.</summary>
internal static class IpReinstatementAvailabilityControls
{
    private static Task CheckRightAsync() => Task.CompletedTask;

    private static Task RecordedAlreadyAsync() => Task.CompletedTask;

    private static object? NotAvailableRefusal() => null;

    internal static async Task InOrderAsync()
    {
        await CheckRightAsync();
        if (NotAvailableRefusal() is null)
            await RecordedAlreadyAsync();
    }

    internal static async Task RecordFirstAsync()
    {
        await CheckRightAsync();
        await RecordedAlreadyAsync();
        _ = NotAvailableRefusal();
    }

    internal static async Task AccessAfterAsync()
    {
        _ = NotAvailableRefusal();
        await CheckRightAsync();
    }

    internal static async Task NeverAskedAsync()
    {
        await CheckRightAsync();
        await RecordedAlreadyAsync();
    }
}
