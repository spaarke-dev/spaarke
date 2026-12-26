using System.Text.RegularExpressions;
using FluentAssertions;
using Spaarke.Scheduling;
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

        string[] expectedPlaces = code.SubjectKind is AlertSubjectKind.Job or AlertSubjectKind.Queue ? [SystemAlertCode.NamePlace] : [];
        OpenPlaces(code.Title).Should().Equal(expectedPlaces);
        OpenPlaces(code.WhatToDo).Should().BeEmpty();
        OpenPlaces(code.Link ?? "").Should().BeEmpty();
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

    [Fact]
    public void QueueAndReason_ValueOnTheList_GiveTheListedValue()
    {
        var queue = AlertSubject.Queue(" engine-requests ", AllowedQueues)!;

        queue.Id.Should().Be("engine-requests");
        queue.DisplayName.Should().Be("Engine-Requests");
        AlertSubject.Reason("RUN-FAILED")!.Id.Should().Be(SystemAlertReason.RunFailed.Code);
    }

    [Fact]
    public void For_RefusedOrWrongSubject_GivesNoProblem()
    {
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, AlertSubject.Job(null)).Should().BeNull("a refused subject must not become a row without one");
        SystemAlertProblem.For(SystemAlertCode.JobsFailed, AlertSubject.Queue("sdap-jobs", AllowedQueues)).Should().BeNull();
    }

    private static IEnumerable<string> OpenPlaces(string text) => Regex.Matches(text, @"\{[^}]*\}").Select(match => match.Value);

    private static AlertSubject? Job(string jobId) =>
        AlertSubject.Job(new BackgroundJobDefinition(jobId, "Docketing Date-Passed Sweep", "Test", true, "0 6 * * *", null));
}
