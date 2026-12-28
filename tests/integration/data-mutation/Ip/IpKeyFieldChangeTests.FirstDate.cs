using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a parent or filing type change that brings the first filing date of a PCT application or a European patent while the setting for a
/// correction is off. It is saved like any other change: its change request first, then the caller's own write on the version read.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    /// <summary>A Planned right without a filing date, whose type (<paramref name="onPhase"/>: on a phase route) is the European patent through the PCT or an ordinary one.</summary>
    private void FirstDateWorld(bool onPhase, Guid? parent)
    {
        PhaseWorld(onPhase, parent, filingDate: null);
        _caller.Rows[TypeRow(PhaseType)]["sprk_code"] = "EP-PAT-EPCT";
        _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490004;
        _caller.OnPatch = () => _jobs.Order.Add("change");
    }

    private void SavedAsAFirstDate(string date, params IpFactsChangeKind[] kinds)
    {
        WrittenFilingDate().Should().Be(date);
        _jobs.Order.Should().Equal("row", "change");
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, kinds, Caller), "nothing was replaced");
    }

    [Fact]
    public async Task FirstDate_ThatComesWithTheNewParent_IsSaved_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: true, parent: null);

        (await ChangePct(Body(Parent(PctOne)), on: false)).Should().BeOfType<NoContent>("the answer of a change without a date");

        SavedAsAFirstDate("2023-06-01", IpFactsChangeKind.Parent, IpFactsChangeKind.FilingDate);
    }

    [Theory]
    [InlineData("WO-PAT-PCT")]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-DIV")]
    public async Task FirstDate_ThatIsNamedWithTheNewType_IsSaved_WithTheSettingOff(string code)
    {
        FirstDateWorld(onPhase: true, PctOne);
        _caller.Rows[TypeRow(PctType)]["sprk_code"] = "WO-PAT-PCT";
        _caller.Rows[TypeRow(FilingType)]["sprk_code"] = code;
        _caller.Rows[TypeRow(FilingType)]["sprk_parentrule"] = 659490000;

        (await ChangePct(Body(Type(FilingType), Parent(null), Filed("2024-06-01")), on: false)).Should().BeOfType<NoContent>();

        SavedAsAFirstDate("2024-06-01", IpFactsChangeKind.Parent, IpFactsChangeKind.FilingType, IpFactsChangeKind.FilingDate);
    }

    [Fact]
    public async Task FirstDate_ThatComesWithTheNewType_FromTheParent_IsSaved_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: false, PctOne);

        (await ChangePct(Body(Type(PhaseType)), on: false)).Should().BeOfType<NoContent>();

        SavedAsAFirstDate("2023-06-01", IpFactsChangeKind.FilingType, IpFactsChangeKind.FilingDate);
    }

    [Fact]
    public async Task FirstDate_OfARightThatStopsBeingAPctApplication_IsSaved_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: true, parent: null);
        _caller.Rows[TypeRow(PhaseType)]["sprk_code"] = "TT-PAT-NP";
        StoredRightRow["_sprk_filingtypeid_value"] = PctType.ToString("D");

        (await ChangePct(Body(Type(PhaseType), Parent(PctOne)), on: false)).Should().BeOfType<NoContent>();

        SavedAsAFirstDate("2023-06-01", IpFactsChangeKind.Parent, IpFactsChangeKind.FilingType, IpFactsChangeKind.FilingDate);
    }

    [Fact]
    public async Task FirstDate_OnceItIsThere_IsNotReplaced_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: true, PctOne);
        StoredRightRow["sprk_filingdate"] = "2023-06-01";

        Refused(await ChangePct(Body(Parent(PctTwo)), on: false), "ip_pct_filing_date_not_available", StatusCodes.Status503ServiceUnavailable);
        _jobs.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task FirstDate_WhenTheRightChangedInBetween_Is409_AndTheCallersWriteIsNotStored()
    {
        FirstDateWorld(onPhase: true, parent: null);
        _jobs.BeforeCreate = _ =>
        {
            _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
            StoredRightRow["sprk_filingdate"] = "2022-02-02";
            StoredRightRow["versionnumber"] = Version + 1;
        };

        Problem(await ChangePct(Body(Parent(PctOne)), on: false), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        _caller.Patches.Should().BeEmpty();
        StoredRightRow["sprk_filingdate"].Should().Be("2022-02-02");
        _jobs.Single().Change.ReplacedDate.Should().BeNull("the row is stored before the write; the follow-up goes by what the right holds then");
    }

    [Fact]
    public async Task FirstDate_WithoutItsRow_IsNotSaved_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: true, parent: null);
        _jobs.CreateFault = new TimeoutException("down");

        Refused(await ChangePct(Body(Parent(PctOne)), on: false), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
        _jobs.Order.Should().BeEmpty();
        _jobs.Stored.Should().BeEmpty();
    }

    /// <summary>The answer, every read and write in their order, and the log are the same whatever is below the right.</summary>
    [Fact]
    public async Task FirstDate_ThatComesWithTheNewParent_AnswersAndWorksTheSame_WithAndWithoutRightsBelow()
    {
        FirstDateWorld(onPhase: true, parent: null);
        async Task<(string Answer, List<string> Reads, List<string> Application, List<string> Log)> Once()
        {
            _caller.Reads.Clear();
            _caller.Patches.Clear();
            _appOnly.Invocations.Clear();
            _jobs.Stored.Clear();
            var log = new IpCreatingActionRaiseTests.ListLogger<object>();
            var result = await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(Body(Parent(PctOne))), _caller, _appOnly.Object,
                new ConfigurationBuilder().Build(), log, "trace-pct", CancellationToken.None);
            var rowId = _jobs.Single().Id.ToString("D");
            return (result.GetType().Name + _caller.Patches.Should().ContainSingle().Subject, [.. _caller.Reads],
                [.. _appOnly.Invocations.Select(i => i.Method.Name + " " + (i.Arguments[0] is QueryExpression q ? q.EntityName : i.Arguments[0] as string))],
                [.. log.Entries.Select(l => $"{l.Level} {l.Message.Replace(rowId, "row", StringComparison.Ordinal)}")]);
        }

        var without = await Once();
        without.Answer.Should().StartWith(nameof(NoContent));

        _caller.Rows["sprk_iprights"] = new Dictionary<string, object?>
        {
            ["value"] = new[] { new Dictionary<string, object?> { ["sprk_iprightid"] = Guid.NewGuid().ToString("D"), ["_sprk_filingtypeid_value"] = PhaseType.ToString("D") } },
        };
        AppOnlyChildren = 3;
        var with = await Once();

        with.Answer.Should().Be(without.Answer);
        with.Reads.Should().Equal(without.Reads).And.NotContain(r => r.StartsWith("sprk_iprights?", StringComparison.Ordinal));
        with.Application.Should().Equal(without.Application);
        with.Log.Should().Equal(without.Log).And.NotBeEmpty();
    }

    [Fact]
    public async Task FirstDate_WithTheSettingOn_HasTheTwoSentences()
    {
        FirstDateWorld(onPhase: true, parent: null);

        (await ChangePct(Body(Parent(PctOne)), on: true)).Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value!
            .Notices.Select(n => n.Code).Should().Equal("ip_filing_date.others_follow", "ip_filing_date.tasks_keep_dates");
        SavedAsAFirstDate("2023-06-01", IpFactsChangeKind.Parent, IpFactsChangeKind.FilingDate);
    }
}
