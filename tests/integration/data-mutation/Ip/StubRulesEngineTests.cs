using System.Reflection;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-21, FR-23; rules engine §8.8, D-DK-27 revised): the stub engine's canned answers. A creating Action gets
/// canned tasks and a CycleSchedule renewal for the next period only; a renewal completion Action (<c>TM.RENEWAL</c> → <c>TM.RENEWAL.FILED</c>)
/// gets the following period, anchored on the asset date (the term expiry), never the completion date; and the stub never reaches Dataverse.
/// </summary>
public sealed class StubRulesEngineTests
{
    private static readonly Guid Right = Guid.Parse("06200000-0000-4000-8000-0000000001a1");
    private static readonly Guid Action = Guid.Parse("06200000-0000-4000-8000-0000000001e1");
    private static readonly DateOnly AssetDate = new(2016, 5, 2);
    private static readonly StubAsset Trademark = new(AssetDate, 10, "TM.RENEWAL", "TM.RENEWAL.FILED");

    [Fact]
    public async Task ACreatingAction_IsAnsweredWithCannedTasks_AndTheNextRenewalPeriodOnly()
    {
        var stub = new StubRulesEngine();
        stub.Assets[Right] = Trademark;

        var outcome = await stub.RaiseCreatingActionAsync(Action, Right, null, IpCreatingTrigger.Created, Guid.NewGuid(), CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Enqueued);
        var answer = stub.Answers.Should().ContainSingle().Subject;
        answer.ActionEventId.Should().Be(Action);
        answer.Tasks.Select(t => t.TaskCode).Should().Equal(StubRulesEngine.ReportFilingTaskCode, "TM.RENEWAL");
        answer.CycleSchedule.Should().ContainSingle("only the next period exists as a row")
            .Which.Should().Be(new StubCyclePeriod(1, AssetDate, new DateOnly(2026, 5, 2)));
    }

    [Fact]
    public void ARenewalCompletion_IsAnsweredWithTheFollowingPeriod_AnchoredOnTheTermExpiry_NeverTheCompletionDate()
    {
        var stub = new StubRulesEngine();
        stub.Assets[Right] = Trademark;
        var termExpiry = new DateOnly(2026, 5, 2);
        var filedEarly = new DateOnly(2025, 11, 20);

        var answer = stub.AnswerRenewalCompletion(Action, Right, "TM.RENEWAL.FILED", completedPeriod: 1, termExpiry, completedOn: filedEarly);

        var next = answer.CycleSchedule.Should().ContainSingle().Subject;
        next.PeriodNumber.Should().Be(2);
        next.AnchorDate.Should().Be(termExpiry, "the asset date (term expiry) anchors the next period");
        next.Expiry.Should().Be(new DateOnly(2036, 5, 2)).And.NotBe(filedEarly.AddYears(10), "never the completion date");
        answer.Tasks.Should().ContainSingle().Which.Should().Be(new StubEngineTask("TM.RENEWAL", new DateOnly(2036, 5, 2)));
    }

    [Fact]
    public void ACompletionThatIsNotTheAssetsRenewal_IsRefused()
    {
        var stub = new StubRulesEngine();
        stub.Assets[Right] = Trademark;

        var act = () => stub.AnswerRenewalCompletion(Action, Right, "PAT.ANNUITY.PAID", 1, new DateOnly(2026, 5, 2), new DateOnly(2026, 5, 1));

        act.Should().Throw<InvalidOperationException>();
        stub.Answers.Should().BeEmpty();
    }

    [Fact]
    public void TheStub_HoldsNoDataverseOrHttpDependency()
    {
        // The stub returns data only: no field, property or constructor parameter of a Dataverse, HTTP or BFF service type (ADR-002: engine
        // writes reach Dataverse only through the BFF write path, task 063).
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(StubRulesEngine);
        var held = type.GetFields(all).Select(f => f.FieldType)
            .Concat(type.GetProperties(all).Select(p => p.PropertyType))
            .Concat(type.GetConstructors(all).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
            .SelectMany(Flatten)
            .ToList();

        held.Should().NotContain(t => IsForbidden(t), "the stub never touches Dataverse");
        type.GetConstructors(all).Should().OnlyContain(c => c.GetParameters().Length == 0);
    }

    private static bool IsForbidden(Type t) =>
        (t.Namespace ?? string.Empty) is var ns
        && (ns.StartsWith("Spaarke.Dataverse", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.Xrm", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.PowerPlatform", StringComparison.Ordinal)
            || ns.StartsWith("System.Net.Http", StringComparison.Ordinal)
            || ns.StartsWith("Sprk.Bff.Api.Services.Dataverse", StringComparison.Ordinal)
            || ns.StartsWith("Sprk.Bff.Api.Services.RecordCreation", StringComparison.Ordinal)
            || t == typeof(IServiceProvider));

    private static IEnumerable<Type> Flatten(Type t) =>
        t.IsGenericType ? new[] { t }.Concat(t.GetGenericArguments().SelectMany(Flatten)) : [t];
}
