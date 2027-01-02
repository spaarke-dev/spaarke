using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: whether Tasks can be left out is ONE constant, <c>TaskChoiceDoor.AppliedByTheExecutor</c>. It may be true only when the executor applies the
/// choice (<c>TaskChoices.Apply</c>), and no server code opens a door by itself: only tests set <c>TaskChoiceDoor.IsOpen</c>. The closings have a constant of their own,
/// <c>TaskChoiceDoor.ClosingAcceptsAList</c>, a literal too, so neither switch follows the other. It may be true only when the finisher of closes is registered as well.
/// </summary>
/// <remarks>
/// The other conditions are not in the code: no environment gets the open door before <c>sprk_event.sprk_candidatepayload</c> and <c>sprk_processingjob.sprk_taskchoicereasons</c>
/// exist there, are field-secured and are not audited. In EVERY environment their scripts are applied and <c>-Verify</c>, which asks for all of it, ends with 0 before a server with
/// the switch on is deployed there, and so before the first list with a reason.
/// Also not in the code: the finisher is registered disabled, and the closings' switch needs it enabled in each environment (see the constant).
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls.
/// </remarks>
public sealed class TaskChoiceDoorGuardTests
{
    private const string Door = "src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/TaskChoiceDoor.cs";
    private const string Executor = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/";

    private static readonly Regex Switch = new(@"\bconst\s+bool\s+AppliedByTheExecutor\s*=\s*(\w+)\s*;", RegexOptions.CultureInvariant);
    private static readonly Regex Applies = new(@"\bTaskChoices\s*\.\s*Apply\s*\(", RegexOptions.CultureInvariant);
    private const string ClosuresModule = "src/server/api/Sprk.Bff.Api/Infrastructure/DI/RulesModule.Closures.cs";

    private static readonly Regex ClosingSwitch = new(@"\bconst\s+bool\s+ClosingAcceptsAList\s*=\s*(\w+)\s*;", RegexOptions.CultureInvariant);
    private static readonly Regex Finisher = new(@"\bAddScheduledJob\s*<\s*TaskCloseFinishJob\s*>", RegexOptions.CultureInvariant);
    private static readonly Regex Opens = new(@"\bnew\s+TaskChoiceDoor\b|\b(IsOpen|ClosingTakesAList)\s*=(?![=>])", RegexOptions.CultureInvariant);

    private static readonly Lazy<IReadOnlyList<(string File, string Code)>> Server = new(() =>
        SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f).Replace('\\', '/'), SourceScan.CodeText(SourceScan.ReadLines(f)))).ToList());

    /// <summary>What is wrong with the switch, or null.</summary>
    private static string? Problem(string door, IEnumerable<string> executor) =>
        Switch.Matches(door) is not [var found] ? "The switch is not one constant with a literal value."
        : found.Groups[1].Value == "false" ? null
        : found.Groups[1].Value != "true" ? "The switch is not a literal."
        : executor.Any(code => Applies.IsMatch(code)) ? null
        : "The switch is on and the executor does not call TaskChoices.Apply: a Task that a person left out would be created.";

    /// <summary>What is wrong with the closings' switch, or null.</summary>
    private static string? ClosingProblem(string door, IEnumerable<string> executor, string closures) =>
        ClosingSwitch.Matches(door) is not [var found] ? "The closings' switch is not one constant with a literal value."
        : found.Groups[1].Value == "false" ? null
        : found.Groups[1].Value != "true" ? "The closings' switch is not a literal: it would follow another one."
        : !executor.Any(code => Applies.IsMatch(code)) ? "The closings' switch is on and the executor does not call TaskChoices.Apply."
        : Finisher.IsMatch(closures) ? null
        : "The closings' switch is on and the finisher of closes is not registered. (Registered is not enabled: the guard cannot see whether the job runs in an environment.)";

    [Fact(DisplayName = "408b-2: the closing of a Task takes a list only by its own switch, with the executor and the finisher in place")]
    public void TheClosingSwitch_IsItsOwn() => Assert.Null(ClosingProblem(
        Server.Value.Single(f => f.File == Door).Code,
        Server.Value.Where(f => f.File.StartsWith(Executor, StringComparison.Ordinal) && f.File.Contains("/PlanExecutor", StringComparison.Ordinal)).Select(f => f.Code),
        Server.Value.Single(f => f.File == ClosuresModule).Code));

    [Theory(DisplayName = "408b-2 control: the closings' switch on without the executor or the finisher, and one that follows another, fire; off, or on with both, does not")]
    [InlineData("internal const bool ClosingAcceptsAList = true;", "executor.Run(plan);", "services.AddScheduledJob<TaskCloseFinishJob>(cron);", true)]
    [InlineData("internal const bool ClosingAcceptsAList = true;", "TaskChoices.Apply(plan, choice);", "", true)]
    [InlineData("internal const bool ClosingAcceptsAList = AppliedByTheExecutor;", "TaskChoices.Apply(plan, choice);", "services.AddScheduledJob<TaskCloseFinishJob>(cron);", true)]
    [InlineData("internal const bool AppliedByTheExecutor = false;", "", "", true)]
    [InlineData("internal const bool ClosingAcceptsAList = false;", "", "", false)]
    [InlineData("internal const bool ClosingAcceptsAList = true;", "TaskChoices.Apply(plan, choice);", "services.AddScheduledJob<TaskCloseFinishJob>(cron);", false)]
    public void Control_TheClosingSwitch(string door, string executor, string closures, bool fires) =>
        Assert.Equal(fires, ClosingProblem(SourceScan.CodeText([door]), [SourceScan.CodeText([executor])], SourceScan.CodeText([closures])) is not null);

    private static bool OpensOne(string code) => code.Contains("TaskChoiceDoor", StringComparison.Ordinal) && Opens.IsMatch(code);

    [Fact(DisplayName = "408b-2: Tasks can be left out only when the executor applies the choice")]
    public void TheSwitch_FollowsTheExecutor() => Assert.Null(Problem(
        Server.Value.Single(f => f.File == Door).Code,
        Server.Value.Where(f => f.File.StartsWith(Executor, StringComparison.Ordinal) && f.File.Contains("/PlanExecutor", StringComparison.Ordinal)).Select(f => f.Code)));

    [Fact(DisplayName = "408b-2: the executor's files are where the guard looks for them")]
    public void TheExecutor_IsFound() =>
        Assert.Contains(Server.Value, f => f.File.StartsWith(Executor, StringComparison.Ordinal) && f.File.Contains("/PlanExecutor", StringComparison.Ordinal));

    [Fact(DisplayName = "408b-2: no server code opens a door or builds one itself")]
    public void NoServerCode_OpensADoor() => Assert.Empty(Server.Value.Where(f => f.File != Door && OpensOne(f.Code)).Select(f => f.File));

    [Theory(DisplayName = "408b-2 control: the switch on without the executor, and a switch that is no literal, fire")]
    [InlineData("internal const bool AppliedByTheExecutor = true;", "executor.Run(plan);")]
    [InlineData("internal const bool AppliedByTheExecutor = !Off;", "TaskChoices.Apply(plan, choice, right, firstRun: true);")]
    [InlineData("internal static bool AppliedByTheExecutor => Read();", "TaskChoices.Apply(plan, choice, right, firstRun: true);")]
    public void Control_Fires(string door, string executor) => Assert.NotNull(Problem(SourceScan.CodeText([door]), [SourceScan.CodeText([executor])]));

    [Theory(DisplayName = "408b-2 control: the switch off, or on with the executor, does not fire")]
    [InlineData("internal const bool AppliedByTheExecutor = false;", "executor.Run(plan);")]
    [InlineData("internal const bool AppliedByTheExecutor = true;", "var result = TaskChoices.Apply(plan, choice, right, firstRun: true);")]
    public void Control_DoesNotFire(string door, string executor) => Assert.Null(Problem(SourceScan.CodeText([door]), [SourceScan.CodeText([executor])]));

    [Theory(DisplayName = "408b-2 control: what opens a door")]
    [InlineData("var door = new TaskChoiceDoor(services, log) { IsOpen = true };", true)]
    [InlineData("var door = new Door { ClosingTakesAList = true }; TaskChoiceDoor.Use(door);", true)]
    [InlineData("if (!Get<TaskChoiceDoor>().ClosingTakesAList) return refused;", false)]
    [InlineData("TaskChoiceDoor door = Make(); Set(door with { IsOpen = on });", true)]
    [InlineData("if (TaskChoiceDoor.Asks(list) && !_choices.IsOpen) return refused;", false)]
    [InlineData("var x = new Candidate { IsOpen = true };", false)]
    public void Control_Opens(string code, bool fires) => Assert.Equal(fires, OpensOne(SourceScan.CodeText([code])));
}
