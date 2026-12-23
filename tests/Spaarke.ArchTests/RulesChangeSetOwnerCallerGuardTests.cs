using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 413a-2b (D6, uac-r2 ruling 2026-12-11, condition 1): the rules change set owner — the customer's
/// restricted-content owner team above the BFF application user's own business unit — is asked for by <c>ChangeSetStore</c> ONLY,
/// for its two row kinds (the <c>sprk_rulesimulation</c> row and its report Stored File). Modelled on
/// <see cref="OfficialRulesReleaseOwnerCallerGuardTests"/>. Pinned here by compiled call site:
/// <list type="bullet">
/// <item><see cref="RecordOwnershipContext.ForRulesChangeSet"/> (the only setter of <c>RulesChangeSet</c>, which is <c>private init</c>)
/// is called by <see cref="ChangeSetStore.OwnerQuestionOf"/> (the row) and <c>StoredFileService.RulesChangeSetQuestionOf</c> (the
/// report's question) and nothing else.</item>
/// <item><see cref="StoredFileService.CreateRulesChangeSetReportFileAsync"/> is called by <c>ChangeSetStore.SaveAsync</c> and nothing
/// else; it alone passes the change-set kind to <c>StageCreateFlipAsync</c>, which reaches <c>RulesChangeSetQuestionOf</c> only through
/// <c>AskRulesChangeSetOwnerAsync</c>, the one method that asks the resolver the change-set question for a file.</item>
/// <item><see cref="ChangeSetStore.OwnerQuestionOf"/> is called by <c>ChangeSetStore.CreateRowAsync</c> only, and the resolver's
/// <c>RulesChangeSetOwnerAsync</c> is reached only from <c>ResolveOwnerOnlyAsync</c>, behind the <c>RulesChangeSet</c> flag.</item>
/// <item>Task 412: <see cref="RecordOwnershipContext.ForRulesReminder"/>, the same team for a <c>sprk_docketreminder</c> row, is called by
/// <see cref="ReminderStore.OwnerQuestionOf"/> only.</item>
/// </list>
/// Enforced by: this guard (Stop hook and CI). IL, so a call in a lambda or a state machine counts and a <c>nameof</c> does not
/// (<see cref="IlCallScan"/>); a caller is pinned by its source method.
/// </summary>
public class RulesChangeSetOwnerCallerGuardTests
{
    private const string QuestionOf = "RulesChangeSetQuestionOf";

    /// <summary>The one method that puts the change-set question to the resolver for a file; <c>StageCreateFlipAsync</c> is its only caller.</summary>
    internal const string AskChangeSet = "AskRulesChangeSetOwnerAsync";

    /// <summary>The resolver's answer for the change-set question: reached only from its one decision entry.</summary>
    private const string OwnerAnswer = "RulesChangeSetOwnerAsync";

    private static readonly IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> AllowList = new[]
    {
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForRulesChangeSet), typeof(ChangeSetStore), nameof(ChangeSetStore.OwnerQuestionOf)),
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForRulesChangeSet), typeof(StoredFileService), QuestionOf),
        (typeof(StoredFileService), QuestionOf, typeof(StoredFileService), AskChangeSet),
        (typeof(StoredFileService), AskChangeSet, typeof(StoredFileService), "StageCreateFlipAsync"),
        (typeof(StoredFileService), nameof(StoredFileService.CreateRulesChangeSetReportFileAsync), typeof(ChangeSetStore), nameof(ChangeSetStore.SaveAsync)),
        (typeof(ChangeSetStore), nameof(ChangeSetStore.OwnerQuestionOf), typeof(ChangeSetStore), "CreateRowAsync"),
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForRulesReminder), typeof(ReminderStore), nameof(ReminderStore.OwnerQuestionOf)),
        (typeof(ReminderStore), nameof(ReminderStore.OwnerQuestionOf), typeof(ReminderStore), nameof(ReminderStore.LogDeliveredAsync)),
        (typeof(RecordOwnershipResolver), OwnerAnswer, typeof(RecordOwnershipResolver), "ResolveOwnerOnlyAsync"),
    };

    private static readonly (Type Type, string Method)[] Targets = AllowList.Select(a => (a.Target, a.TargetMethod)).Distinct().ToArray();

    [Fact(DisplayName = "413a-2b D6: only ChangeSetStore reaches the rules change set owner (the customer's restricted-content team)")]
    public void OnlyTheChangeSetStoreReachesTheChangeSetOwner()
    {
        var calls = CallsOf(typeof(Program).Assembly.GetTypes(), Targets);

        var outside = calls
            .Where(c => !AllowList.Any(a => a.Target == c.Target && a.TargetMethod == c.TargetMethod && a.Caller == c.Caller && a.CallerMethod == c.CallerMethod))
            .Select(c => $"{c.Caller.FullName}.{c.CallerMethod} -> {c.Target.Name}.{c.TargetMethod}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(outside.Length == 0,
            "The rules change set owner (the customer's restricted-content owner team above the application user's own business unit, "
            + "413a-2b D6) is ChangeSetStore's only. Every other row asks its own question (ForRow / ForChild). Not on the list:\n"
            + string.Join("\n", outside));

        var stale = AllowList
            .Where(a => !calls.Any(c => c.Target == a.Target && c.TargetMethod == a.TargetMethod && c.Caller == a.Caller && c.CallerMethod == a.CallerMethod))
            .Select(a => $"{a.Caller.Name}.{a.CallerMethod} -> {a.TargetMethod}")
            .ToArray();
        Assert.True(stale.Length == 0, "An allow-list entry is no longer a call (the scan lost its signal, or remove it): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "413a-2b D6 control: a direct or lambda call of the change-set question or the report create is found; ForRow and a nameof are not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[]
        {
            typeof(ChangeSetOwnerControlDirectCaller), typeof(ChangeSetOwnerControlLambdaCaller), typeof(ChangeSetOwnerControlReportCaller),
            typeof(ChangeSetOwnerControlForRowCaller), typeof(ChangeSetOwnerControlNameOnly),
        };
        var found = CallsOf(fixtures.SelectMany(IlCallScan.WithNested), Targets)
            .Select(c => c.Caller.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { nameof(ChangeSetOwnerControlDirectCaller), nameof(ChangeSetOwnerControlLambdaCaller), nameof(ChangeSetOwnerControlReportCaller) },
            found);
    }

    private static IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> CallsOf(
        IEnumerable<Type> types, IReadOnlyCollection<(Type Type, string Method)> targets) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is { } declaring && targets.Contains((declaring, r.Target.Name)))
            .Select(r => (r.Target.DeclaringType!, r.Target.Name, IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

internal static class ChangeSetOwnerControlDirectCaller
{
    public static RecordOwnershipContext Ask() => RecordOwnershipContext.ForRulesChangeSet("sprk_rulesimulation");
}

internal static class ChangeSetOwnerControlLambdaCaller
{
    public static Func<RecordOwnershipContext> Ask() => () => RecordOwnershipContext.ForRulesChangeSet("sprk_storedfile");
}

internal static class ChangeSetOwnerControlReportCaller
{
    public static Task<StoredFileCreateResult> Ask(StoredFileService files, StoredFileRowSpec spec) =>
        files.CreateRulesChangeSetReportFileAsync(spec, Stream.Null, requestedBy: null, CancellationToken.None);
}

internal static class ChangeSetOwnerControlForRowCaller
{
    public static RecordOwnershipContext Ask() =>
        RecordOwnershipContext.ForRow("sprk_rulesimulation", Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>());
}

internal static class ChangeSetOwnerControlNameOnly
{
    public static string Ask() =>
        nameof(RecordOwnershipContext.ForRulesChangeSet) + nameof(StoredFileService.CreateRulesChangeSetReportFileAsync) + nameof(RestrictedContentOwnerTeam);
}
