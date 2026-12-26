using Mono.Cecil;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405a (uac-r2 re-check of a223f8f2e4, item 2): claim holders are verified like run rows, by EVERY consumer. A
/// method of the BFF that calls the engine creator's <c>CreateAsync</c> (whose ClaimHeld answer names a holder) or <c>FindClaimAsync</c> must
/// also read <c>EngineClaimHolder.Verified</c> in the same method (an async method's state machine counts as the method), so a new consumer
/// cannot act on a holder a person created. The required <c>Verified</c> member makes every CONSTRUCTION state it; this guard is for the
/// READS. Exempt, by full signature: the creator's own <c>CreateAsync</c> (the producer: it passes the holder's id on and decides nothing) and
/// <c>ReleaseClaimAsync</c> (it deletes only the row this delivery's own Created answer returned, of this run).
/// Not covered: <c>dynamic</c>, reflection, and a consumer that reads <c>Verified</c> but then ignores it (review covers the use).
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a consumer that never reads Verified, through
/// <c>FindClaimAsync</c> and through <c>CreateAsync</c>) and must-not-fire controls (one that reads it; the real assembly).
/// </summary>
public sealed class EngineClaimHolderVerifiedGuardTests
{
    private const string Ns = "Sprk.Bff.Api.Services.Rules.Execution";
    private const string CreatorInterface = Ns + ".IEngineEventCreator";
    private const string Creator = Ns + ".EngineEventCreator";
    private const string Holder = Ns + ".EngineClaimHolder";
    private const string Route = Ns + ".EngineRunRoute";
    private const string Token = "System.Threading.CancellationToken";

    private static readonly IReadOnlySet<string> ClaimMembers = new HashSet<string>(StringComparer.Ordinal) { "CreateAsync", "FindClaimAsync" };

    /// <summary>The consumers that need not read Verified, each with why.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, string> Exempt = new Dictionary<MemberSig, string>
    {
        [Sig(Creator, "CreateAsync", Route, Ns + ".EngineEventCreate", "System.String", Token)] =
            "the producer: on ClaimHeld it passes the holder's id on and decides nothing; every consumer reads Verified itself",
        [Sig(Creator, "ReleaseClaimAsync", Route, "System.Guid", "System.String", Token)] =
            "compensation: deletes only the row this delivery's own Created answer returned, of this run",
    };

    /// <summary>Every method in <paramref name="references"/> that reaches a claim holder without reading <c>Verified</c>.</summary>
    internal static List<string> Problems(IReadOnlyList<Reference> references, ModuleDefinition? declared = null)
    {
        var readers = references.Where(r => r.TargetType == Holder && r.TargetName == "get_Verified").Select(r => r.Source).ToHashSet(StringComparer.Ordinal);
        var exempt = Exempt.Keys.Select(k => k.ToString()).ToHashSet(StringComparer.Ordinal);
        var problems = references
            .Where(r => r.TargetType is CreatorInterface or Creator && ClaimMembers.Contains(r.TargetName))
            .Where(r => !exempt.Contains(r.Source) && !readers.Contains(r.Source))
            .Select(r => $"{r.Source} calls {r.Target} ({r.Opcode}) but never reads EngineClaimHolder.Verified: refuse an unverified holder "
                         + "(rules.exec.claim_holder_unverified) and never resume or reuse one that is not Resumable")
            .ToList();

        if (declared is not null)
        {
            foreach (var member in Exempt.Keys)
            {
                problems.AddRange(DeclarationProblems(declared, member, "exempt consumer"));
                if (!references.Any(r => r.Source == member.ToString() && r.TargetType is CreatorInterface or Creator && ClaimMembers.Contains(r.TargetName)))
                    problems.Add($"{member}: exempt, but it no longer reaches a claim holder (renamed? update Exempt)");
            }
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    [Fact(DisplayName = "405a (must not fire): every BFF consumer of the creator's CreateAsync or FindClaimAsync reads EngineClaimHolder.Verified")]
    public void EveryConsumerReadsVerified()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = References(module);

        var problems = Problems(references, declared: module);

        Assert.True(problems.Count == 0, "uac-r2 405a: a claim holder a person created is never acted on:\n  " + string.Join("\n  ", problems));
        // The scan sees async consumers through their state machines (a guard that saw none would pass vacuously).
        var consumers = references.Where(r => r.TargetType is CreatorInterface or Creator && ClaimMembers.Contains(r.TargetName)).Select(r => r.Source).ToHashSet();
        Assert.Contains(consumers, s => s.StartsWith("Sprk.Bff.Api.Services.Rules.Execution.Core.PlanExecutor::RunIntentAsync(", StringComparison.Ordinal));
        Assert.Contains(consumers, s => s.StartsWith("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields.HeldFieldChange::RaiseAsync(", StringComparison.Ordinal));
        Assert.Contains(consumers, s => s.StartsWith("Sprk.Bff.Api.Services.Rules.Recalculation.RecalculationService::ClaimAsync(", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405a (must fire): a consumer that never reads Verified is reported, through FindClaimAsync and through CreateAsync")]
    [InlineData(nameof(ClaimHolderReadProbes.IgnoresVerified), "::FindClaimAsync(")]
    [InlineData(nameof(ClaimHolderReadProbes.TrustsTheClaimHeldId), "::CreateAsync(")]
    public void AConsumerThatNeverReadsVerifiedIsReported(string probe, string target)
    {
        using var module = ModuleDefinition.ReadModule(typeof(ClaimHolderReadProbes).Assembly.Location);
        var references = References(module).Where(r => r.Outer == Probes).ToList();

        Assert.Contains(Problems(references), p => p.StartsWith($"{Probes}::{probe}(", StringComparison.Ordinal) && p.Contains(target, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405a control (must not fire): a consumer that reads Verified is not reported")]
    public void AConsumerThatReadsVerifiedIsNotReported()
    {
        using var module = ModuleDefinition.ReadModule(typeof(ClaimHolderReadProbes).Assembly.Location);
        var references = References(module).Where(r => r.Outer == Probes).ToList();

        Assert.DoesNotContain(Problems(references), p => p.StartsWith($"{Probes}::{nameof(ClaimHolderReadProbes.ReadsVerified)}(", StringComparison.Ordinal));
    }

    private const string Probes = "Spaarke.ArchTests.ClaimHolderReadProbes";
}

/// <summary>CONTROLS (task 405a): consumers of a claim holder. Never called.</summary>
internal static class ClaimHolderReadProbes
{
    /// <summary>Must fire: takes the holder's id without asking whether the engine created it.</summary>
    internal static async Task<Guid?> IgnoresVerified(IEngineEventCreator creator, CancellationToken ct) =>
        (await creator.FindClaimAsync("intent", ct).ConfigureAwait(false))?.EventId;

    /// <summary>Must fire: trusts the id a ClaimHeld answer names, without finding and verifying its holder.</summary>
    internal static async Task<Guid?> TrustsTheClaimHeldId(IEngineEventCreator creator, EngineRunRoute route, EngineEventCreate create, CancellationToken ct) =>
        (await creator.CreateAsync(route, create, null, ct).ConfigureAwait(false)).EventId;

    /// <summary>Must not fire: refuses a holder that is not verified.</summary>
    internal static async Task<Guid?> ReadsVerified(IEngineEventCreator creator, CancellationToken ct) =>
        await creator.FindClaimAsync("intent", ct).ConfigureAwait(false) is { Verified: true } holder ? holder.EventId : null;
}
