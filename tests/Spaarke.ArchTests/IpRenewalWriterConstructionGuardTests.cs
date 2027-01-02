using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 review 1, K): W3 (<c>IpRenewalPeriodWriter</c>) and W5 (<c>IpRenewalDecisionWriter</c>) are
/// constructed ONLY by their DI factories in <c>IpModule.AddIpModule</c> (lambdas count as that method). uac-r2's probe built a second W5
/// with a forged record-writer identity, so a record created by anyone would pass W5's record check; every other ArchTest let it through.
/// IL scan of <c>Sprk.Bff.Api</c> and <c>Spaarke.Rules.Data</c>: any <c>newobj</c> (or other reference) of either constructor from another method fails.
/// Enforced by: this guard, with must-fire controls (a second construction site, direct and in a lambda, for each writer) and must-not-fire
/// controls (the allowed site, a method that only names the types, the real assembly). Not covered: reflection, <c>ActivatorUtilities</c>
/// and a type-based DI registration (<c>AddScoped&lt;T&gt;()</c>), which construct without a <c>newobj</c> (code review; the factory
/// registrations in <c>AddIpModule</c> are the writers' only registrations).
/// </summary>
public class IpRenewalWriterConstructionGuardTests
{
    internal const string W3 = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter";
    internal const string W5 = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter";

    /// <summary>Task 064 slice R1b: the reader of a right's reinstatement takes the record writer's identity too, so it is constructed in one place as well.</summary>
    internal const string ReinstatementReader = "Spaarke.Rules.Data.IpReinstatementReader";

    internal static readonly MemberSig AddIpModule =
        Sig("Sprk.Bff.Api.Infrastructure.DI.IpModule", "AddIpModule", "Microsoft.Extensions.DependencyInjection.IServiceCollection");

    /// <summary>Every reference to a constructor of <paramref name="writer"/> from a source other than <paramref name="allowed"/>; and, when
    /// <paramref name="requireAllowed"/>, the allowed source not constructing it at all (renamed? update the pin).</summary>
    internal static List<string> ConstructionProblems(IReadOnlyList<Reference> references, string writer, MemberSig allowed, bool requireAllowed)
    {
        var constructions = references.Where(r => r.TargetType == writer && r.TargetName == ".ctor").ToList();
        var problems = constructions
            .Where(r => r.Source != allowed.ToString())
            .Select(r => $"{r.Source} constructs {writer} ({r.Opcode}); only {allowed} may (uac-r2 review 1: no second construction site)")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (requireAllowed && !constructions.Any(r => r.Source == allowed.ToString() && r.Opcode == "Newobj"))
            problems.Add($"{writer}: its allowed construction site {allowed} never constructs it (renamed? update the pin)");
        return problems;
    }

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpRenewalWriterConstructionFixtures).Assembly.Location);

    private static ModuleDefinition Library() => ModuleDefinition.ReadModule(RulesDataLibrary.Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpRenewalWriterConstructionFixtures";

    [Theory(DisplayName = "IP renewal W3/W5 (uac-r2 review 1, K): each writer is constructed only by its DI factory in IpModule.AddIpModule")]
    [InlineData(W3)]
    [InlineData(W5)]
    [InlineData(ReinstatementReader)]
    public void EachWriterIsConstructedOnlyByItsFactory(string writer)
    {
        using var module = Bff();

        using var library = Library();

        var problems = ConstructionProblems(References(module), writer, AddIpModule, requireAllowed: true)
            .Concat(ConstructionProblems(References(library), writer, AddIpModule, requireAllowed: false)).ToList();

        Assert.True(problems.Count == 0, "uac-r2 review 1: a second construction site could hand a writer a forged identity or another W5:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP renewal W3/W5 construction guard control (must fire): the scan sees a construction inside the library Spaarke.Rules.Data")]
    public void AConstructionInsideTheLibrary_IsSeen()
    {
        using var library = Library();

        // A type the library does construct (a row of the judge's answer) stands in for a writer.
        Assert.NotEmpty(ConstructionProblems(References(library), "Spaarke.Rules.Data.IpRenewalUnreadableRow", AddIpModule, requireAllowed: false));
    }

    [Fact(DisplayName = "IP renewal W3/W5: each writer has exactly one constructor")]
    public void EachWriterHasOneConstructor()
    {
        Assert.Single(typeof(IpRenewalPeriodWriter).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));
        Assert.Single(typeof(IpRenewalDecisionWriter).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));
    }

    [Theory(DisplayName = "IP renewal W3/W5 construction guard control (must fire): a second construction site, direct and in a lambda")]
    [InlineData(W5, nameof(IpRenewalWriterConstructionFixtures.ForgedW5))]
    [InlineData(W5, nameof(IpRenewalWriterConstructionFixtures.ForgedW5Lambda))]
    [InlineData(W3, nameof(IpRenewalWriterConstructionFixtures.SecondW3))]
    [InlineData(ReinstatementReader, nameof(IpRenewalWriterConstructionFixtures.ForgedReinstatementReader))]
    public void FiresOnASecondConstructionSite(string writer, string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(ConstructionProblems(references, writer, AddIpModule, requireAllowed: false),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W3/W5 construction guard control (must not fire): the allowed site passes; a method that only names the types does not fire")]
    public void TheAllowedSitePasses_AndANameOnlyDoesNotFire()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = references.First(r => r.TargetType == W3 && r.TargetName == ".ctor").Source;
        var allowedSig = Sig(Fixtures, nameof(IpRenewalWriterConstructionFixtures.SecondW3),
            "Spaarke.Dataverse.IGenericEntityService", "Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver", "Spaarke.Scheduling.IScheduledJobLease", W5, ReinstatementReader,
            "Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper");

        Assert.Equal(allowedSig.ToString(), allowed);
        Assert.Empty(ConstructionProblems(references, W3, allowedSig, requireAllowed: true));
        foreach (var writer in new[] { W3, W5, ReinstatementReader })
        {
            Assert.DoesNotContain(ConstructionProblems(references, writer, AddIpModule, requireAllowed: false),
                p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalWriterConstructionFixtures.NameOnly)}(", StringComparison.Ordinal));
        }
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpRenewalWriterConstructionGuardTests"/>: never called (they live in the test assembly).</summary>
internal static class IpRenewalWriterConstructionFixtures
{
    private static readonly Guid Forged = Guid.Parse("064a0000-0000-4000-8000-00000000f00d");

    internal static IpRenewalDecisionWriter ForgedW5(Spaarke.Dataverse.IGenericEntityService entities, Spaarke.Scheduling.IScheduledJobLease lease) =>
        new(entities, lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(Forged), (_, _) => Task.CompletedTask, NoChange, TimeProvider.System,
            ForgedReinstatementReader(entities), ForgedMistakeReader(entities), Microsoft.Extensions.Logging.Abstractions.NullLogger<IpRenewalDecisionWriter>.Instance);

    internal static Func<IpRenewalDecisionWriter> ForgedW5Lambda(Spaarke.Dataverse.IGenericEntityService entities, Spaarke.Scheduling.IScheduledJobLease lease) =>
        () => new IpRenewalDecisionWriter(entities, lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(Forged),
            (_, _) => Task.CompletedTask, NoChange, TimeProvider.System, ForgedReinstatementReader(entities), ForgedMistakeReader(entities),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<IpRenewalDecisionWriter>.Instance);

    private static Task<Sprk.Bff.Api.Services.Signals.DecisionRecordWriteResult> NoChange(
        IpDecisionChangeFacts facts, string? reason, Spaarke.Rules.Data.ApplicationRecordIdentities identities, CancellationToken ct) =>
        Task.FromException<Sprk.Bff.Api.Services.Signals.DecisionRecordWriteResult>(new InvalidOperationException());

    internal static IpRenewalPeriodWriter SecondW3(
        Spaarke.Dataverse.IGenericEntityService entities, Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        Spaarke.Scheduling.IScheduledJobLease lease, IpRenewalDecisionWriter decisions,
        Spaarke.Rules.Data.IpReinstatementReader reinstatements, Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper restamper) =>
        new(entities, ownership, lease, decisions, reinstatements, restamper, Microsoft.Extensions.Logging.Abstractions.NullLogger<IpRenewalPeriodWriter>.Instance);

    internal static Spaarke.Rules.Data.IpReinstatementReader ForgedReinstatementReader(Spaarke.Dataverse.IGenericEntityService entities) =>
        new(entities, _ => Task.FromResult(Forged), new HashSet<Guid>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Spaarke.Rules.Data.IpReinstatementReader>.Instance);

    private static Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader ForgedMistakeReader(Spaarke.Dataverse.IGenericEntityService entities) =>
        new(entities, ForgedReinstatementReader(entities), Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader>.Instance);

    internal static string NameOnly() => typeof(IpRenewalPeriodWriter).FullName + nameof(IpRenewalDecisionWriter) + nameof(Spaarke.Rules.Data.IpReinstatementReader);
}
