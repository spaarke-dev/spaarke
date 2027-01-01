using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: the Tasks a person left out when recording an Action. Four rules over the server code:
/// <list type="number">
/// <item>Every file that reads the stored choice, the diagnostic about it, the named fact or one of the types made from them is listed in <see cref="Files"/> with what it does with
/// it. An output that shows any of it asks <c>LeftOutTaskVisibility</c> first, for each Task.</item>
/// <item>One function decides which Tasks of a plan a choice leaves out, <c>TaskChoices.Apply</c>: no other file compares the entries of a choice with a member key.</item>
/// <item>Only <c>TimelineService</c> tells <c>LeftOutTaskVisibility</c> that a person can read an Action (<c>ShownTo</c>), and only with the reader's own answer: every other
/// output has the Action asked for.</item>
/// <item>The text of a reason is handled by the files of <see cref="ReasonFiles"/> only, and read by <c>LeftOutTaskVisibility</c> only, after it has asked.</item>
/// <item>One output tells a reason, the route of <see cref="ReasonRoute"/>: nothing else calls <c>LeftOutTaskVisibility.ReasonAsync</c>, and the route asks <c>MayShowAsync</c>
/// before it reads the stored choice.</item>
/// </list>
/// </summary>
/// <remarks>
/// Not covered: a value read through a type that is not named (a <c>var</c>, a serialized plan as text) in a file that names none of the words; a file that gets such a value gets it from a
/// listed one. Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls.
/// </remarks>
public sealed class LeftOutTaskOutputGuardTests
{
    private const string Rules = "src/server/shared/Spaarke.Rules/";
    private const string Bff = "src/server/api/Sprk.Bff.Api/Services/Rules/";
    private const string Matcher = Rules + "Evaluation/TaskChoices.cs";
    private const string Row = Bff + "Evaluation/RunRecorder.TaskChoice.cs";
    private const string CloseRecord = Bff + "Evaluation/RunRecorder.CloseChoice.cs";
    private const string Reasons = Bff + "Evaluation/TaskChoiceReasons.cs";
    private const string Visibility = Bff + "Evaluation/LeftOutTaskVisibility.cs";
    private const string ReasonRoute = "src/server/api/Sprk.Bff.Api/Api/Rules/RulesTimelineEndpoints.cs";

    /// <summary>The files that name it, each with why that is no output, or how the output asks.</summary>
    private static readonly IReadOnlyDictionary<string, string> Files = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        [ReasonRoute] = "Reads the choice for the route of one reason after LeftOutTaskVisibility said yes for the Action and the right; answers the reason, and names nothing else of it.",
        [Rules + "Evaluation/RuleRun.cs"] = "Writes the diagnostic and the named fact into the plan; shows nothing.",
        [Rules + "Evaluation/RuleTypes/DeadlineFamilyEvaluator.cs"] = "Decides when the evaluation writes them; shows nothing.",
        [Rules + "Explanation/IntentText.cs"] = "The fixed text of the diagnostic; its caller is asked, and no route gives it a stored plan.",
        [Rules + "Plans/OutcomePlan.cs"] = "Defines the kind of the diagnostic; shows nothing.",
        [Rules + "Timeline/ProjectedItem.cs"] = "Defines the left-out Task of a projection, which only gets the choices its host may show.",
        [Rules + "Timeline/ProjectionRun.cs"] = "Makes it from the choices its host gives; the host has asked.",
        [Rules + "Timeline/TimelineProjection.cs"] = "Holds it outside the serialized projection.",
        [Rules + "Timeline/TimelineProjector.cs"] = "Says that the timeline never shows the diagnostic.",
        [Bff + "Evaluation/RulesRunState.cs"] = "The run document that stores the choice; app-only.",
        [Bff + "Evaluation/RunDiagnostics.cs"] = "Copies the diagnostic into the run document (kind, rule and member, never who or why), which no route serves.",
        [Row] = "Writes and reads the choice, app-only; answers the engine.",
        [Bff + "Evaluation/LeftOutTaskVisibility.cs"] = "Is what an output asks; tells a reason only after it has asked for the person itself.",
        [Bff + "Evaluation/EngineLeftOutTaskReader.cs"] = "Reads the choices for the engine's own evaluation, app-only; nothing it reads is put in a response.",
        [Bff + "Closures/ClosureService.LeaveOut.cs"] = "Opens the record of a close with its list, app-only; its answers are fixed texts and codes, to the person who sent the list.",
        [Bff + "Closures/ListedCloseSource.cs"] = "Reads the records of closes that are not finished; hands on ids, the outcome and the day, never a Task that was left out.",
        [Bff + "Intake/ReviewQueue/ReviewQueueService.cs"] = "Lists a close that was not finished by its Task, its right and a code, to a person who can read the right; names no Task that was left out.",
        [Bff + "Closures/ClosureService.cs"] = "Takes the left-out Tasks out of the block's plan with TaskChoices.Apply before it closes siblings; its answer names nothing of them.",
        [Bff + "Execution/Core/PlanExecutor.TaskChoice.cs"] = "Leaves the Tasks uncreated with TaskChoices.Apply; its outcomes and review item are ids and codes in the run document, which no route serves.",
        [Bff + "Execution/Outcomes/Events/CompletionActionEnqueuer.cs"] = "Keeps what a close left out as its Action's choice before the submit; its answers and logs are ids and codes.",
        [CloseRecord] = "Writes and reads the record of a close, app-only; answers the engine.",
        [Bff + "Execution/Intake/CandidateActionRecorder.cs"] = "Stores what the confirmation left out before the Action's evaluation is enqueued; its answers and logs are ids and codes.",
        [Bff + "Execution/Intake/CandidateRow.cs"] = "Reads the stored candidate and marks a choice the application did not write last; app-only.",
        [Bff + "Intake/Gate/CandidateDispositions.cs"] = "Keeps the choice with the decision; the routes project the candidate without it.",
        [Bff + "Intake/Gate/CandidatePayload.cs"] = "Checks that a stored choice is whole; shows nothing.",
        [Bff + "Intake/Gate/DocketCandidate.cs"] = "Defines what the candidate's payload keeps, which no route serves.",
        [Bff + "Recalculation/ChangeSet.cs"] = "Defines the left-out Tasks of a change set: ids, keys and dates, never who or why.",
        [Bff + "Recalculation/ChangeSetReport.cs"] = "Stores them in the change set's report, which no route serves.",
        [Bff + "Recalculation/ChangeSetStore.cs"] = "Reads that report back for the apply; no route calls it.",
        [Bff + "Recalculation/RecalculationService.cs"] = "Computes them and stores the newer date; defines the rollback's answer about them, which no route serves.",
        [Bff + "Recalculation/RollbackService.cs"] = "Puts the dates back; its result names ids, keys and dates, never who or why, and no route serves it.",
        [Bff + "Timeline/TimelineMerger.cs"] = "Makes the timeline's list from what TimelineService gives it; the service has asked.",
        [Bff + "Timeline/TimelineModels.cs"] = "Defines the member of the timeline's answer.",
        [Bff + "Timeline/TimelineService.cs"] = "Asks LeftOutTaskVisibility for each Task before the projection gets it; gives it the events it read as the caller, unchanged. Names the people of the listed Tasks as the caller.",
    };

    /// <summary>The files that name the reasons' column, its type or the read of it.</summary>
    private static readonly IReadOnlyDictionary<string, string> ReasonFiles = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        [Reasons] = "Makes and reads the text of the column; the one place that knows its form.",
        [Row] = "Writes it with the choice's one create, reads it for LeftOutTaskVisibility.",
        [CloseRecord] = "Writes it with the record's one create, and copies it into the choice row of the close's Action.",
        [Visibility] = "Tells it to a person who may see that the Task was left out.",
        [Bff + "Evaluation/TaskChoiceDoor.cs"] = "Refuses every list where the column is missing or not field-secured; names the column in that log line, never a text.",
    };

    private static readonly Regex Reason = new(@"\bTaskChoiceReasons\b|sprk_taskchoicereasons|\bReadReasonAsync\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Word = new(
        @"\bLeftOutByPerson\b|block\.leftOut|\b(StoredTaskChoice|RunTaskChoice|LeftOutTaskDate|LeftOutDateOutcome|ProjectedLeftOutTask|TimelineLeftOutTask|CandidateTaskChoice|CandidateLeftOutTask|RunCloseChoice|StoredCloseChoice|CloseChoicePage)\b|\.(TaskChoice|CloseChoice|CloseChoiceCasesAsync)\b|\b(Read|Find)TaskChoices?(OfRights)?Async\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // LeftOutTaskVisibility.ReasonAsync by its whole name, so not RunRecorder.ReadReasonAsync.
    private static readonly Regex Told = new(@"\bReasonAsync\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex HandOver = new(@"\bShownTo\s*(\(|\)|;|,)", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Choice = new(@"\b(entry|entries|Entries|left|leftOut|choice|choices|Choice|TaskChoiceEntry|RunLeftOutTask)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // The types and reads that give a file the entries of a choice. The codes that say what became of one (ExecutorCodes.TaskChoiceUnavailable) give none.
    private static readonly Regex HoldsAChoice = new(
        @"\b(TaskChoice|TaskChoiceEntry|StoredTaskChoice|RunTaskChoice|CandidateTaskChoice|RunCloseChoice|StoredCloseChoice|RunLeftOutTask|CandidateLeftOutTask|(Read|Find)TaskChoices?(OfRights)?Async)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MemberCompared = new(
        @"\bMemberKey\s*(==|!=)|(==|!=)\s*[\w.!?]*\bMemberKey\b|\bEquals\([^;]*\bMemberKey\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Lazy<IReadOnlyList<(string File, string Code)>> Server = new(() =>
        SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f).Replace('\\', '/'), SourceScan.CodeText(SourceScan.ReadLines(f)))).ToList());

    private static bool Names(string code) => Word.IsMatch(code);

    /// <summary>The statements that compare an entry of a choice with a member key, in code that has to do with choices.</summary>
    private static IReadOnlyList<string> Matches(string code) =>
        !HoldsAChoice.IsMatch(code)
            ? []
            : code.Split(';').Where(statement => Choice.IsMatch(statement) && MemberCompared.IsMatch(statement)).Select(s => s.Trim()).ToList();

    [Fact(DisplayName = "408b-2: every server file that reads what a person left out is listed with what it does with it, and every listed file still does")]
    public void EveryReader_IsListed()
    {
        var found = Server.Value.Where(f => Names(f.Code)).Select(f => f.File).ToHashSet(StringComparer.Ordinal);

        var missing = found.Except(Files.Keys).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0,
            "A new file reads what a person left out when recording an Action. If it shows any of it, ask LeftOutTaskVisibility.MayShowAsync for each Task first; then list the file with what it does:\n"
            + string.Join("\n", missing));
        var stale = Files.Keys.Except(found).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0, "Listed, and reads it no longer:\n" + string.Join("\n", stale));
    }

    [Fact(DisplayName = "408b-2: the one output that shows it to a person asks for each Task; the interactive, provenance and MCP code name nothing of it")]
    public void TheOutput_Asks()
    {
        Assert.Contains("_leftOut.MayShowAsync(user, choice.ActionId, task.RightId, ct)", Server.Value.Single(f => f.File == Bff + "Timeline/TimelineService.cs").Code, StringComparison.Ordinal);

        var others = Server.Value.Where(f => f.File.StartsWith(Bff + "Interactive/", StringComparison.Ordinal) || f.File.StartsWith(Bff + "Provenance/", StringComparison.Ordinal)
                                             || f.File.StartsWith("src/server/api/Sprk.Bff.Api/Api/Mcp/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(others);
        Assert.DoesNotContain(others, f => Names(f.Code) || f.Code.Contains("TaskChoice", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "408b-2: only the timeline says that a person can read an Action, once, with the events ActualEventReader answered it")]
    public void OnlyTheTimeline_HandsItsReadOver()
    {
        const string Timeline = Bff + "Timeline/TimelineService.cs";
        Assert.Equal([Timeline], HandOvers(Server.Value));

        var code = Server.Value.Single(f => f.File == Timeline).Code;
        Assert.Single(HandOver.Matches(code));
        Assert.Contains("_leftOut.ShownTo(user, read);", code, StringComparison.Ordinal);
        Assert.Contains("ChoicesForAsync(read, user, ct)", code, StringComparison.Ordinal);
        Assert.Contains("var read = await _actual.ReadAsync(", code, StringComparison.Ordinal);
        Assert.DoesNotContain("new ActualEventsResult", code, StringComparison.Ordinal);
    }

    /// <summary>The files that call it. The file that declares it is left out by its declaration, not by its name.</summary>
    private static IReadOnlyList<string> HandOvers(IEnumerable<(string File, string Code)> files) =>
        files.Where(f => HandOver.IsMatch(f.Code.Replace("void ShownTo(", string.Empty, StringComparison.Ordinal))).Select(f => f.File).ToList();

    [Fact(DisplayName = "408b-2: the text of a reason is named by the listed files only, and read for a person by LeftOutTaskVisibility alone, after it has asked")]
    public void TheReason_HasOneReader()
    {
        var found = Server.Value.Where(f => Reason.IsMatch(f.Code)).Select(f => f.File).Order(StringComparer.Ordinal).ToList();
        Assert.True(found.SequenceEqual(ReasonFiles.Keys),
            "A person's reason for leaving out a Task is told by LeftOutTaskVisibility.ReasonAsync alone: call it. Files that name the column, its type or the read of it:\n" + string.Join("\n", found));

        Assert.Equal([Visibility], ReasonReaders(Server.Value));
        var code = Server.Value.Single(f => f.File == Visibility).Code;
        Assert.True(code.IndexOf("if (!await MayShowAsync(person, choice.ActionId, task.RightId, ct)", StringComparison.Ordinal) is var asked and >= 0
            && asked < code.IndexOf("ReadReasonAsync(", StringComparison.Ordinal), "ReasonAsync reads the text without asking for the person first.");
    }

    /// <summary>The files that call the read. The file that declares it is left out by its declaration, not by its name.</summary>
    private static IReadOnlyList<string> ReasonReaders(IEnumerable<(string File, string Code)> files) =>
        files.Where(f => Regex.IsMatch(f.Code.Replace("Task<string?> ReadReasonAsync(", string.Empty, StringComparison.Ordinal), @"\bReadReasonAsync\b")).Select(f => f.File).ToList();

    [Fact(DisplayName = "408b-2: one route tells a reason, and reads the choice only after LeftOutTaskVisibility said yes for the Action and the right it was asked for")]
    public void TheReason_HasOneOutput()
    {
        var found = Tellers(Server.Value);
        Assert.True(found.SequenceEqual([ReasonRoute]), "A reason is told by one route. Another output of it is decided first, then listed here. Files that call LeftOutTaskVisibility.ReasonAsync:\n" + string.Join("\n", found));
        Assert.True(AsksBeforeItReads(Server.Value.Single(f => f.File == ReasonRoute).Code), "The route reads the stored choice without asking for the person first, or reads it twice.");
    }

    /// <summary>The files that call it. The file that declares it is left out by its declaration, not by its name.</summary>
    private static IReadOnlyList<string> Tellers(IEnumerable<(string File, string Code)> files) =>
        files.Where(f => Told.IsMatch(f.Code.Replace("Task<LeftOutReason> ReasonAsync(", string.Empty, StringComparison.Ordinal))).Select(f => f.File).ToList();

    /// <summary>Whether the code leaves on a no for the Action and right of the request, then reads the choice, once, then has the reason told.</summary>
    private static bool AsksBeforeItReads(string code)
    {
        var asked = Regex.Match(code, @"if \(!await leftOut\.MayShowAsync\(http\.User, actionId, right, ct\)\)\s*return ProblemDetailsHelper\.UniformRecordNotFound\(http\);", RegexOptions.CultureInvariant);
        var reads = Regex.Matches(code, @"\b(Read|Find)TaskChoices?(OfRights)?Async\b", RegexOptions.CultureInvariant);
        return asked.Success && reads.Count == 1 && asked.Index < reads[0].Index && Told.Match(code) is { Success: true } told && reads[0].Index < told.Index;
    }

    [Fact(DisplayName = "408b-2: only TaskChoices compares a choice with the member keys of a plan; the rows' recorder and the reasons' text compare those of their own entries")]
    public void OneFunction_MatchesEntries()
    {
        var found = Server.Value.Where(f => Matches(f.Code).Count > 0).Select(f => f.File).Order(StringComparer.Ordinal).ToList();

        Assert.True(found.SequenceEqual(new[] { Matcher, Row, CloseRecord, Reasons }.Order(StringComparer.Ordinal)),
            "Which Tasks a choice leaves out is decided by TaskChoices.Apply alone: call it. Files that compare the entries themselves:\n" + string.Join("\n", found));
    }

    // ── the checks themselves ──

    [Theory(DisplayName = "408b-2 control: another caller of the hand-over fires, also through a delegate; the declaration, a comment and another name do not")]
    [InlineData("_visibility.ShownTo(person, read);", true)]
    [InlineData("Action<ClaimsPrincipal, ActualEventsResult> tell = _visibility.ShownTo;", true)]
    [InlineData("internal void ShownTo(ClaimsPrincipal person, ActualEventsResult read) { }", false)]
    [InlineData("// _visibility.ShownTo(person, read);", false)]
    [InlineData("card.NotShownTo(person);", false)]
    public void Control_AHandOver(string code, bool fires) => Assert.Equal(fires, HandOvers([("x.cs", SourceScan.CodeText([code]))]).Count == 1);

    [Theory(DisplayName = "408b-2 control: a use of the reasons fires; a comment and the word alone do not")]
    [InlineData("var text = TaskChoiceReasons.TextOf(entries);", true)]
    [InlineData("var row = await store.RetrieveAsync(\"sprk_processingjob\", id, [\"sprk_taskchoicereasons\"], ct);", true)]
    [InlineData("return await recorder.ReadReasonAsync(choice, task, ct);", true)]
    [InlineData("// sprk_taskchoicereasons", false)]
    [InlineData("var hasReason = task.HasReason; var reasons = refusal.Reasons;", false)]
    public void Control_AReason(string code, bool fires) => Assert.Equal(fires, Reason.IsMatch(SourceScan.CodeText([code])));

    [Theory(DisplayName = "408b-2 control: another caller of the read fires, also through a delegate; its declaration does not")]
    [InlineData("var text = await recorder.ReadReasonAsync(choice, task, ct);", true)]
    [InlineData("var read = recorder.ReadReasonAsync;", true)]
    [InlineData("internal virtual async Task<string?> ReadReasonAsync(StoredTaskChoice choice, RunLeftOutTask task, CancellationToken ct) { }", false)]
    public void Control_AReasonReader(string code, bool fires) => Assert.Equal(fires, ReasonReaders([("x.cs", SourceScan.CodeText([code]))]).Count == 1);

    [Theory(DisplayName = "408b-2 control: another output of a reason fires, also through a delegate; its declaration, the read behind it and a comment do not")]
    [InlineData("var reason = await _visibility.ReasonAsync(person, choice, task, ct);", true)]
    [InlineData("var tell = visibility.ReasonAsync;", true)]
    [InlineData("internal async Task<LeftOutReason> ReasonAsync(ClaimsPrincipal person, StoredTaskChoice choice, RunLeftOutTask task, CancellationToken ct) { }", false)]
    [InlineData("var text = await recorder.ReadReasonAsync(choice, task, ct);", false)]
    [InlineData("// visibility.ReasonAsync(person, choice, task, ct)", false)]
    public void Control_ATeller(string code, bool fires) => Assert.Equal(fires, Tellers([("x.cs", SourceScan.CodeText([code]))]).Count == 1);

    [Theory(DisplayName = "408b-2 control: a read of the choice before the question, without it, for another right or a second time is not the order of the route")]
    [InlineData(Asks + Reads + Tells, true)]
    [InlineData(Reads + Asks + Tells, false)]
    [InlineData(Reads + Tells, false)]
    [InlineData(Asks + Reads + Reads + Tells, false)]
    [InlineData("if (!await leftOut.MayShowAsync(http.User, actionId, other, ct)) return ProblemDetailsHelper.UniformRecordNotFound(http); " + Reads + Tells, false)]
    [InlineData("await leftOut.MayShowAsync(http.User, actionId, right, ct); " + Reads + Tells, false)]
    public void Control_TheOrder(string code, bool holds) => Assert.Equal(holds, AsksBeforeItReads(SourceScan.CodeText([code])));

    private const string Asks = "if (!await leftOut.MayShowAsync(http.User, actionId, right, ct)) return ProblemDetailsHelper.UniformRecordNotFound(http); ";
    private const string Reads = "var answer = await runs.ReadTaskChoiceAsync(actionId, right, ct); ";
    private const string Tells = "var reason = await leftOut.ReasonAsync(http.User, choice, task, ct); ";

    [Theory(DisplayName = "408b-2 control: each way to read it fires")]
    [InlineData("if (diagnostic.Kind == PlanDiagnosticKind.LeftOutByPerson) return diagnostic.Message;")]
    [InlineData("facts.Where(f => f.Name.StartsWith(\"block.leftOut.\", StringComparison.Ordinal))")]
    [InlineData("IReadOnlyList<StoredTaskChoice> choices = [];")]
    [InlineData("RunTaskChoice? choice = state.TaskChoice;")]
    [InlineData("return set.LeftOutByPerson.Count;")]
    [InlineData("var tasks = state.CloseChoice!.Tasks;")]
    [InlineData("var page = await runs.CloseChoiceCasesAsync(ct);")]
    [InlineData("StoredCloseChoice close = Read();")]
    [InlineData("var tasks = candidate.TaskChoice?.Tasks;")]
    [InlineData("var answer = await recorder.ReadTaskChoiceAsync(action, right, ct);")]
    public void Control_AReader(string code) => Assert.True(Names(SourceScan.CodeText([code])));

    [Theory(DisplayName = "408b-2 control: a comment and another name do not fire")]
    [InlineData("/// <summary>See <see cref=\"PlanDiagnosticKind.LeftOutByPerson\"/>.</summary>")]
    [InlineData("var x = 1; // block.leftOut.bar")]
    [InlineData("var count = NotLeftOutByPersonCount;")]
    [InlineData("return passKey.StartsWith(RunRecorder.CloseChoicePassKeyPrefix);")]
    public void Control_NotAReader(string code) => Assert.False(Names(SourceScan.CodeText([code])));

    [Theory(DisplayName = "408b-2 control: a comparison of a choice's entries with a member key fires")]
    [InlineData("var c = found.ToChoice(); TaskChoice x; var left = c.Entries.Any(entry => entry.MemberKey == task.MemberKey);")]
    [InlineData("RunLeftOutTask t; choice.Tasks.Find(t => string.Equals(t.MemberKey, intent.MemberKey, StringComparison.Ordinal));")]
    [InlineData("var answer = await recorder.ReadTaskChoiceAsync(action, right, ct); var left = answer.Found.Tasks.Any(entry => entry.MemberKey == task.MemberKey);")]
    public void Control_AMatch(string code) => Assert.NotEmpty(Matches(SourceScan.CodeText([code])));

    [Theory(DisplayName = "408b-2 control: the one function, and a comparison of other member keys, do not fire")]
    [InlineData("var left = TaskChoices.Apply(plan, choice, right, firstRun: false).LeftOut;")]
    [InlineData("TaskChoice x; var same = row.MemberKey == intent.MemberKey;")]
    [InlineData("var same = entry.MemberKey == intent.MemberKey;")]
    [InlineData("var code = ExecutorCodes.TaskChoiceUnavailable; var choice = periods.Find(p => p.MemberKey == raise.MemberKey);")]
    public void Control_NotAMatch(string code) => Assert.Empty(Matches(SourceScan.CodeText([code])));
}
