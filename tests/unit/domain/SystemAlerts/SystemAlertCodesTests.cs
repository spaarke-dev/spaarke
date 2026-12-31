using System.Text.RegularExpressions;
using FluentAssertions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.SystemAlerts;

/// <summary>
/// The closed lists of the system alerts, the subjects and the key (admin-monitoring-list-r1 FR-02, FR-06): a producer cannot bring its own
/// text, and the same problem always has the same row.
/// </summary>
public sealed class SystemAlertCodesTests
{
    private static readonly string[] AllowedQueues = ["sdap-jobs", "Engine-Requests"];

    public static TheoryData<string> CodeNames => new(SystemAlertCode.All.Select(code => code.Name));

    [Fact]
    public void All_CodeList_HoldsEachCodeOnceAndIncludesJobsFailed()
    {
        SystemAlertCode.All.Should().Contain(SystemAlertCode.JobsFailed);
        SystemAlertCode.All.Select(code => code.Name).Should().OnlyHaveUniqueItems("two codes with one name would share a row");
        SystemAlertCode.JobsFailed.Name.Should().Be("jobs:failed");
        SystemAlertCode.JobsFailed.Severity.Should().Be(SystemAlertSeverity.Warning);
        SystemAlertCode.JobsFailed.Link.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(CodeNames))]
    public void All_EachCode_HasEveryFixedTextAndNoOpenPlaceButTheDisplayName(string name)
    {
        var code = SystemAlertCode.All.Single(candidate => candidate.Name == name);

        code.Title.Should().NotBeNullOrWhiteSpace();
        code.WhatToDo.Should().NotBeNullOrWhiteSpace();
        code.WhatToDo.Length.Should().BeLessThanOrEqualTo(1000, "a longer text does not fit sprk_whattodo, and every write of the row would fail");
        Enum.IsDefined(code.Area).Should().BeTrue();
        Enum.IsDefined(code.Severity).Should().BeTrue();
        code.Name.Should().MatchRegex($"^{code.Area.ToString().ToLowerInvariant()}:[a-z]+(-[a-z]+)*$");
        if (code.Link is not null)
        {
            SystemAlertLinks.All.Should().Contain(code.Link);
        }

        string[] expectedPlaces = code.SubjectKind is AlertSubjectKind.Job or AlertSubjectKind.Queue or AlertSubjectKind.HeldEmail ? [SystemAlertCode.NamePlace] : [];
        OpenPlaces(code.Title).Should().Equal(expectedPlaces);
        OpenPlaces(code.WhatToDo).Should().BeEmpty();
        OpenPlaces(code.Link ?? "").Should().BeEmpty();
    }

    // FR-24, the daily renewal check. The texts are agreed, so a change of them is a decision.
    [Fact]
    public void TheDailyRenewalCheck_HasItsThreeCodes_WithoutSubjectOrLink()
    {
        SystemAlertCode[] codes = [SystemAlertCode.RulesRenewalCheckNotFinished, SystemAlertCode.RulesRenewalCheckLook, SystemAlertCode.RulesRenewalFindingsUnassigned];

        codes.Select(code => (code.Name, code.Severity, code.Title)).Should().Equal(
            ("rules:renewal-check-not-finished", SystemAlertSeverity.Critical, "The daily renewal check has not finished"),
            ("rules:renewal-check-look", SystemAlertSeverity.Warning, "The daily renewal check needs a look"),
            ("rules:renewal-findings-unassigned", SystemAlertSeverity.Warning, "Renewal findings have nobody assigned"));
        codes.Should().OnlyContain(code => code.SubjectKind == AlertSubjectKind.None && code.Link == null);
        codes[1].WhatToDo.Should().Be("Search the application log for the correlation id of this alert to see what the check found, and correct the cause. "
            + "Close the alert when this is done; it does not close by itself.");
        codes[2].WhatToDo.Should().Contain("\"" + Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings.RenewalFindingText.Title + "\"", "the text names the tasks as they are called");
    }

    [Fact]
    public void For_SameJob_GivesTheSameKeyAndTheFixedRowId()
    {
        var problem = SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job("Rules-Miss-Sweep"))!;

        problem.Key.Should().Be("jobs:failed:rules-miss-sweep");
        problem.Title.Should().Be("Scheduled job keeps failing: Docketing Date-Passed Sweep");
        // Computed outside this code: SHA-256 of "system-alert|jobs:failed:rules-miss-sweep", first 16 bytes, version 5 and variant bits set.
        problem.RowId.Should().Be(Guid.Parse("3b951083-6844-568a-9444-093c8e2911f9"));
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job("rules-miss-sweep"))!.RowId.Should().Be(problem.RowId);
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job("rules-reminder-sweep"))!.RowId.Should().NotBe(problem.RowId);
    }

    [Theory]
    [InlineData("another-queue")]
    [InlineData("")]
    [InlineData(null)]
    public void Queue_NameNotOnTheList_GivesNoSubject(string? name) =>
        AlertSubject.Queue(name, AllowedQueues).Should().BeNull();

    [Theory]
    [InlineData("The file for the client was not found")]
    [InlineData("")]
    [InlineData(null)]
    public void Reason_CodeNotOnTheList_GivesNoSubject(string? code) =>
        AlertSubject.Reason(code).Should().BeNull();

    // Only the listed codes of a rules run are shown under their own name; every other code shares rules:run-stopped-other (FR-24). A code that
    // fails here stays off the list. An exception needs the agreement of the owners of the rules engine and of access.

    [Fact]
    public void Reasons_ShownCodes_HoldNoneThatBelongsToTheGeneralCode() =>
        SystemAlertReason.All.Select(reason => reason.Code).Where(BelongsToTheGeneralCode).Should().BeEmpty();

    // The same rule for what the row of an alert shows: its code and its title.
    [Fact]
    public void AlertCodesAndTitles_HoldNoneThatBelongsToTheGeneralCode() =>
        SystemAlertCode.All.SelectMany(code => new[] { code.Name, code.Title }).Where(BelongsToTheGeneralCode).Should().BeEmpty();

    [Theory]
    [InlineData("rules:renewal-tasks-unsealed", true)]
    [InlineData("Renewal rows with an identity mismatch", true)]
    [InlineData("rules:renewal-rows-replaced", true)]
    [InlineData("Records of the check were replaced", true)]
    [InlineData("rules:renewal-tasks-changed", true)]
    [InlineData("Renewal Tasks changed", true)]
    [InlineData("A renewal Task was altered", true)]
    [InlineData("rules:renewal-task-modified", true)]
    [InlineData("Renewal replacement Tasks are not yet planned", false)]
    [InlineData("The rows of the check are unchanged", false)]
    [InlineData("AI tool runs have changed sharply", false)]
    [InlineData("rules:renewal-check-not-finished", false)]
    [InlineData("rules:renewal-findings-unassigned", false)]
    [InlineData("rules:renewal-check-look", false)]
    [InlineData("The daily renewal check needs a look", false)]
    [InlineData(RunRecorder.TamperedCode, true)]
    [InlineData(ExecutorCodes.SealRefused, true)]
    [InlineData(EvaluateActionJobHandler.EngineActionUntrustedCode, true)]
    [InlineData(EvaluateActionJobHandler.RightMismatchCode, true)]
    [InlineData(EvaluateActionJobHandler.CandidateMismatchCode, true)]
    [InlineData(EvaluateActionJobHandler.BaseDateMismatchCode, true)]
    [InlineData("rules.evaluate.missed_task_identity", true)]
    [InlineData(EngineOpenBlockCodes.IdentityMismatch, true)]
    [InlineData("rules.release.none", false)]
    [InlineData(EvaluateActionJobHandler.CandidateUnavailableCode, false)]
    public void BelongsToTheGeneralCode_Control_TellsTheTwoApart(string code, bool expected) =>
        BelongsToTheGeneralCode(code).Should().Be(expected);

    private static bool BelongsToTheGeneralCode(string code) =>
        code == ExecutorCodes.SealRefused
        || new[] { "tampered", "untrusted", "seal", "identity", "mismatch" }.Any(word => code.Contains(word, StringComparison.OrdinalIgnoreCase))
        || HasWord(code, "replaced|altered|modified")
        || (HasWord(code, "changed") && HasWord(code, "tasks?|records?|rows?"));

    private static bool HasWord(string text, string words) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, $"(?<![a-z])({words})(?![a-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    [Fact]
    public void QueueAndReason_ValueOnTheList_GiveTheListedValue()
    {
        var queue = AlertSubject.Queue(" engine-requests ", AllowedQueues)!;

        queue.Id.Should().Be("engine-requests");
        queue.DisplayName.Should().Be("Engine-Requests");
        AlertSubject.Reason("RUN-FAILED")!.Id.Should().Be(SystemAlertReason.RunFailed.Code);
    }

    // FR-27: every code the admin command can show has a text of its own, and the texts are these. A text names the kind of fault only.
    [Fact]
    public void HeldEmail_EveryReasonCode_HasItsFixedText()
    {
        var texts = new Dictionary<string, string>
        {
            ["RecordOwnerUnresolved"] = "its filing could not be decided",
            ["StorageIncomplete"] = "not all files are stored",
            ["LookupFailed"] = "a read failed",
            ["NotStarted"] = "the run could not start",
            ["NotCreated"] = "it could not be filed",
            ["MessageGone"] = "it is no longer in the mailbox",
            ["StateUnknown"] = "the state of its run could not be read",
            ["TooOldToResume"] = "it is too old to continue",
            ["LockNotAcquired"] = "another run was working on it",
            ["IntakeIncomplete"] = "its request is not complete",
            ["IntakeRefused"] = "its request must be completed by hand",
            ["Other"] = "a step after filing failed",
            ["InvalidPayload"] = "the message does not name an e-mail",
            ["InvalidFormat"] = "the message could not be read",
            ["WrongQueue"] = "the message is not about an e-mail",
            ["Poisoned"] = "its run failed",
            ["MaxRetriesExceeded"] = "its run failed on every try",
            ["MaxDeliveryCountExceeded"] = "its run failed on every try",
            ["ProcessingError"] = "an unexpected error",
            ["TTLExpiredException"] = "the message waited too long",
            ["Unknown"] = "reason not known",
        };
        var codes = HeldEmail.HeldReasonCodes.Append(HeldEmail.UnknownReason).ToList();

        codes.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(texts.Keys);
        codes.Should().AllSatisfy(code => SystemAlertReason.HeldEmail(code).Code.Should().Be(code));
        codes.Should().AllSatisfy(code => SystemAlertReason.HeldEmail(code).Text.Should().Be(texts[code]));
        codes.Should().AllSatisfy(code => AlertSubject.Reason(code).Should().BeNull("a reason of a held e-mail is not the subject of a rules alert"));
        SystemAlertReason.HeldEmail("counsel@firm.example").Code.Should().Be("Unknown");
    }

    [Theory]
    [InlineData("https://org.example.test/", "https://org.example.test" + SystemAlertLinks.HeldEmails)]
    [InlineData("http://org.example.test", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Absolute_EnvironmentAddress_GivesAFullLinkOrNone(string? environmentUrl, string? expected) =>
        SystemAlertLinks.Absolute(environmentUrl, SystemAlertLinks.HeldEmails).Should().Be(expected);

    [Fact]
    public void For_RefusedOrWrongSubject_GivesNoProblem()
    {
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, AlertSubject.Job(null)).Should().BeNull("a refused subject must not become a row without one");
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, AlertSubject.Queue("sdap-jobs", AllowedQueues)).Should().BeNull();
    }

    // Everybody who holds the role reads every row, so a row never leads to a business record (rights review of task 002).

    [Fact]
    public void SubjectKinds_AreJobQueueReasonAndHeldEmailOnly() =>
        Enum.GetNames<AlertSubjectKind>().Should().Equal("None", "Job", "Queue", "Reason", "HeldEmail");

    [Fact]
    public void Links_HoldNoRecordId() =>
        SystemAlertLinks.All.Where(HoldsRecordId).Should().BeEmpty("a link opens a list, a view or a run, never one business record");

    [Theory]
    [InlineData("/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=0b6e3a0e-7a5c-4f0e-9d55-0d1b8a2f4c11", true)]
    [InlineData("/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=%7B0B6E3A0E7A5C4F0E9D550D1B8A2F4C11%7D", true)]
    [InlineData("/main.aspx?pagetype=entitylist&etn=sprk_systemalert", false)]
    [InlineData("/main.aspx?pagetype=entitylist&etn=sprk_systemalert&viewid=%7Bb522f53f-5161-2702-f13b-fa9c39f9314c%7D", false)]
    [InlineData("/main.aspx?pagetype=entitylist&etn=sprk_systemalert&viewid=%7B0b6e3a0e-7a5c-4f0e-9d55-0d1b8a2f4c11%7D", true)]
    public void HoldsRecordId_Control_FindsALinkToOneRecord(string link, bool expected) =>
        HoldsRecordId(link).Should().Be(expected);

    /// <summary>
    /// A link to one record names the record page or carries an id. The one exception, by its value: the view "Held e-mails" of the alerts table,
    /// whose id is fixed in the code (FR-27). A link to another saved view needs its own exception here, with the reason.
    /// </summary>
    private static bool HoldsRecordId(string link) =>
        link.Contains("entityrecord", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(link.Replace("b522f53f-5161-2702-f13b-fa9c39f9314c", ""), "[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", RegexOptions.IgnoreCase);

    private static IEnumerable<string> OpenPlaces(string text) => Regex.Matches(text, @"\{[^}]*\}").Select(match => match.Value);

    private static AlertSubject? Job(string jobId) =>
        AlertSubject.Job(new BackgroundJobDefinition(jobId, "Docketing Date-Passed Sweep", "Test", true, "0 6 * * *", null));
}
