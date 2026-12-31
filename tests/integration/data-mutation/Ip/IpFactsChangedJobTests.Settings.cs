using System.Text.Json;
using FluentAssertions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the follow-up runs for the setting of the filing date's copy or for that of the engine's renewals. Under the second alone it tells the
/// engine and writes its own change request only; a row that owes a copy waits for the first, with one pass a day.
/// </summary>
public sealed partial class IpFactsChangedJobTests
{
    private const string PctKey = "Ip:PctFilingDateCorrection:Enabled";
    private const string RenewalsKey = "Rules:IpRenewals:Enabled";
    private const string SettingOff = "ip_date_copy.setting_off";

    private Task<JobRunResult> RunWith(string? pct, string? renewals)
    {
        _configuration[RenewalsKey] = renewals;
        return Run(pct);
    }

    private Task<JobRunResult> RunForRenewals() => RunWith(null, "true");

    /// <summary>How many passes start in <paramref name="time"/>, with a run every five minutes.</summary>
    private async Task<int> PassesForRenewalsIn(TimeSpan time)
    {
        _engine.FactsPassStarts.Clear();
        var end = _time.GetUtcNow() + time;
        while (_time.GetUtcNow() < end)
        {
            await RunForRenewals();
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        return _engine.FactsPassStarts.Distinct().Count();
    }

    /// <summary>Every write the application's client was asked for, whatever it is: anything but the reads there are.</summary>
    private List<(string Method, object? Table, object? Id)> WritesAsked() => [.. _app.Invocations
        .Where(i => i.Method.Name is not ("RetrieveAsync" or "RetrieveMultipleAsync" or "GetCurrentIdentityIdAsync"))
        .Select(i => (i.Method.Name, i.Arguments[0] as object, i.Arguments.Count > 1 ? i.Arguments[1] : null))];

    private void OnlyItsOwnRowWasWritten()
    {
        WritesAsked().Should().NotBeEmpty().And.OnlyContain(w => w.Method == "UpdateIfRowVersionMatchesAsync" && Equals(w.Table, "sprk_processingjob") && Equals(w.Id, ChangeId));
        _rows.Stored.Should().ContainSingle("no other request was made");
    }

    // ── Which setting does what ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("true", null, true)]
    [InlineData("true", "false", true)]
    [InlineData(null, "true", false)]
    [InlineData("false", "True", false)]
    [InlineData("true", "true", true)]
    public async Task EitherSetting_LetsARunWork_AndOnlyTheFirstLetsItCopy(string? pct, string? renewals, bool copies)
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();

        var result = await RunWith(pct, renewals);

        (result.Success, result.Skipped).Should().Be((true, false));
        Told().Should().Equal(Pct, N(1));
        DateOf(N(1)).Should().Be(copies ? New : Old);
        var counts = JsonDocument.Parse(result.ResultJson!).RootElement;
        var (first, second) = (pct == "true", renewals is "true" or "True");
        (counts.GetProperty("off").GetBoolean(), counts.GetProperty("pctSetting").GetBoolean(), counts.GetProperty("renewalsSetting").GetBoolean())
            .Should().Be((false, first, second));
        TheHeartbeat().Should().Be($"[IP-FACTS-CHANGED] heartbeat run=corr off=False pctSetting={first} renewalsSetting={second} open=1 olderThanAnHour=0 notTrusted=0 "
            + $"refused=0 copied={(copies ? 1 : 0)} otherDate=0 accepted=2 closed=0 faulted=0");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("false", "false")]
    [InlineData("on", "1")]
    public async Task WithNeitherSetting_ARunReadsAndWritesNothing_AndSaysSo(string? pct, string? renewals)
    {
        Changed();
        _app.Invocations.Clear();

        var result = await RunWith(pct, renewals);

        (result.Success, result.Skipped).Should().Be((true, true));
        _app.Invocations.Should().BeEmpty();
        _engine.FactsCalls.Should().BeEmpty();
        TheHeartbeat().Should().Contain(" off=True pctSetting=False renewalsSetting=False ");
    }

    /// <summary>Every kind of write a copy makes is owed here: a right alone, a right with its Action, and an Action whose right has the date already.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutTheCopysSetting_TheEngineIsTold_AndNothingButTheOwnRowIsWritten(bool copies)
    {
        WithActions();
        Right(N(1), Pct, EuroPctType, New);
        Right(N(2), N(1), ValidationType, New);
        Right(N(3), N(1), UnitaryType, null);
        Right(N(4), N(1), ValidationType, Old);
        Right(N(5), Pct, NationalType, Old);
        Right(N(6), Pct, DirectType, Old);
        var (late, own) = (ActionOf(N(2), Old), ActionOf(N(4), Old));
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();

        var result = await RunWith(copies ? "true" : null, "true");

        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4), N(5), N(6));
        if (copies)
        {
            // The control: the same rights and Actions are all written under the copy's setting.
            new[] { N(2), N(3), N(4), N(5) }.Select(DateOf).Should().OnlyContain(d => d == New);
            (BaseDateOf(late), BaseDateOf(own), StatusOf()).Should().Be((New, New, ProcessingJobStatus.Completed));
            return;
        }

        OnlyItsOwnRowWasWritten();
        _writes.Should().BeEmpty();
        _transactions.Should().BeEmpty();
        new[] { N(2), N(3), N(4), N(5) }.Select(DateOf).Should().Equal(New, null, Old, Old);
        (BaseDateOf(late), BaseDateOf(own)).Should().Be((Old, Old));
        (Count(result, "copied"), Count(result, "closed"), Count(result, "faulted")).Should().Be((0, 0, 0));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person, Old, LastPassOn: started,
            NotCopied: [new(N(2), SettingOff), new(N(3), SettingOff), new(N(4), SettingOff), new(N(5), SettingOff)]));
        _log.Messages.Should().ContainSingle(m => m.Contains($"Code: {SettingOff}", StringComparison.Ordinal))
            .Which.Should().Contain(ChangeId.ToString("D")).And.Contain(N(2).ToString("D"));
        _log.Messages.Should().NotContain(m => NamesYear(m, "2026-0"), "ids and codes only");
    }

    /// <summary>The late Action alone: its right has the date, and only the move is owed.</summary>
    [Fact]
    public async Task WithoutTheCopysSetting_ALateActionIsNotMoved_AndTheRowStaysOpen()
    {
        WithActions();
        Right(N(1), null, EuropeanType, New);
        Right(N(2), N(1), ValidationType, New);
        var late = ActionOf(N(2), Old);
        Changed(right: N(1));
        _time.Advance(IpFactsChangedJob.LateAfter);

        await RunForRenewals();

        OnlyItsOwnRowWasWritten();
        BaseDateOf(late).Should().Be(Old);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().NotCopied.Should().Equal(new IpRefusedRight(N(2), SettingOff));

        _time.Advance(IpFactsChangedJob.RareInterval);
        await RunWith("true", "true");
        BaseDateOf(late).Should().Be(New);
    }

    // ── Rows that owe no copy ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IpFactsChangeKind.Family)]
    [InlineData(IpFactsChangeKind.Parent)]
    [InlineData(IpFactsChangeKind.FilingType)]
    [InlineData(IpFactsChangeKind.EntryDate)]
    [InlineData(IpFactsChangeKind.ActionDate)]
    public async Task WithoutTheCopysSetting_ARowOfAnotherFact_ClosesAsUsual(IpFactsChangeKind kind)
    {
        Right(N(1), Pct, NationalType, Old);
        Changed(kinds: kind);
        await RunForRenewals();
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "that pass started too early");

        _time.Advance(IpFactsChangedJob.LateAfter);
        Count(await RunForRenewals(), "closed").Should().Be(1);

        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [kind], Person));
        OnlyItsOwnRowWasWritten();
    }

    /// <summary>A filing date that no right below waits for: that of a right that gives it to no other, and one the rights below hold already or never take.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutTheCopysSetting_ADateThatNoRightWaitsFor_ClosesItsRow(bool gives)
    {
        Right(Pct, null, gives ? PctType : DirectType, New);
        Right(N(1), Pct, NationalType, gives ? New : Old);
        Right(N(2), Pct, NationalType, Newer);
        Right(N(3), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        await RunForRenewals();

        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        OnlyItsOwnRowWasWritten();
    }

    // ── The rhythm of a row that owes a copy ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowThatOnlyTheSettingHoldsBack_StartsAPassWithEveryRunUntilOneIsLate_AndThenOneADay()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();

        (await PassesForRenewalsIn(IpFactsChangedJob.LateAfter)).Should().Be(6, "an early pass could not have closed the row");
        Content().LastPassOn.Should().BeNull();
        Content().NotCopied.Should().BeNull("an early pass does not say that only the setting is left");

        (await PassesForRenewalsIn(IpFactsChangedJob.RareInterval)).Should().Be(1);
        Content().LastPassOn.Should().Be(Start + IpFactsChangedJob.LateAfter);
        Content().NotCopied.Should().Equal(new IpRefusedRight(N(1), SettingOff));

        (await PassesForRenewalsIn(3 * IpFactsChangedJob.RareInterval)).Should().Be(3);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        OnlyItsOwnRowWasWritten();
    }

    /// <summary>The setting goes on: the row waits for its next daily pass, whenever that was set, and that pass copies and closes it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterTheSettingGoesOn_TheRowIsCopiedAndClosed_AtItsNextDailyPass_AndNotBefore(bool firstDate)
    {
        Right(N(1), Pct, NationalType, firstDate ? null : Old);
        if (firstDate)
            FirstDateRow();
        else
            Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        await RunForRenewals();
        Told().Should().Equal(Pct, N(1));
        var next = _time.GetUtcNow() + IpFactsChangedJob.RareInterval;
        _engine.FactsCalls.Clear();

        _time.Advance(TimeSpan.FromMinutes(5));
        while (_time.GetUtcNow() < next)
        {
            await RunWith("true", "true");
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        _writes.Should().BeEmpty();
        _engine.FactsCalls.Should().BeEmpty();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        _time.GetUtcNow().Should().Be(next);
        var result = await RunWith("true", "true");
        (Count(result, "copied"), Count(result, "closed")).Should().Be((1, 1));
        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person));
    }

    /// <summary>The engine has no answer for one right: the row keeps the rhythm of such a row, an hour, and does not say that only the setting is left.</summary>
    [Fact]
    public async Task ARowTheEngineHasNotAnsweredFor_KeepsItsHour_AndWaitsADayOnceTheEngineAnswered()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        NoAnswerFor(N(1));

        await RunForRenewals();
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person, Old, LastPassOn: _time.GetUtcNow()));
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(TimeSpan.FromMinutes(5));
        (await PassesForRenewalsIn(IpFactsChangedJob.UnansweredInterval - TimeSpan.FromMinutes(5))).Should().Be(0);

        (await PassesForRenewalsIn(IpFactsChangedJob.RareInterval)).Should().Be(1, "all answered now");
        Content().NotCopied.Should().Equal(new IpRefusedRight(N(1), SettingOff));
    }

    /// <summary>A right the copy can't use is left over with the setting on too: the row keeps today's rhythm, and names that right only.</summary>
    [Fact]
    public async Task ARowThatSomethingElseHoldsBackToo_KeepsStartingAPassWithEveryRun()
    {
        Right(N(1), Pct, NationalType, Old);
        Right(N(2), Pct, NationalType, Old)["sprk_filingdate"] = "soon";
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        (await PassesForRenewalsIn(TimeSpan.FromHours(1))).Should().Be(12);

        Content().NotCopied.Should().Equal(new IpRefusedRight(N(2), "ip_date_copy.not_read"));
        Content().LastPassOn.Should().BeNull();
    }

    /// <summary>A right between the levels that was changed just now holds the row back too, until it is settled.</summary>
    [Fact]
    public async Task ARightThatWasChangedJustNow_HoldsTheRowBackToo_UntilItIsSettled()
    {
        WithActions();
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        Between(N(1), Pct, EuroPctType, New, TimeSpan.Zero);
        Right(N(2), N(1), UnitaryType, Old);

        (await PassesForRenewalsIn(TimeSpan.FromMinutes(20))).Should().Be(4, "it is settled after thirteen minutes, for the fourth run");
        Content().WaitsForSetting.Should().BeTrue();
        (await PassesForRenewalsIn(TimeSpan.FromHours(23))).Should().Be(0);
    }

    /// <summary>The pass goes on in a later run: what held its start back still counts, and the next pass comes with the next run.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APassThatGoesOnInAnotherRun_WaitsADay_OnlyWhenTheSettingAloneHeldItBackFromItsStart(bool settled)
    {
        WithActions();
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();
        Between(N(1), Pct, EuroPctType, New, settled ? TimeSpan.FromDays(1) : TimeSpan.Zero);
        Right(N(2), N(1), UnitaryType, Old);
        foreach (var n in Enumerable.Range(3, 3))
            Right(N(n), Pct, DirectType, Old);
        NoAnswerFor(N(3), N(4), N(5));
        await RunForRenewals();
        Content().Place.Should().Be(new IpFactsPlace(started, N(2), NotAllCopied: true));

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(IpFactsChangedJob.SettlesAfter);
        await RunForRenewals();

        Told().TakeLast(3).Should().Equal(N(3), N(4), N(5));
        Content().LastPassOn.Should().Be(settled ? started : null);
        Content().WaitsForSetting.Should().Be(settled);
        OnlyItsOwnRowWasWritten();
    }

    /// <summary>Two rows of one right: the older one waits for the younger, which is another reason; the younger one waits for the setting alone.</summary>
    [Fact]
    public async Task ARowThatWaitsForAYoungerOne_KeepsItsRhythm_AndBothCloseAfterTheSettingGoesOn()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        Changed(SecondChangeId);
        _rows.Stored[SecondChangeId]["createdon"] = Start.UtcDateTime.AddSeconds(1);
        _time.Advance(IpFactsChangedJob.LateAfter + TimeSpan.FromMinutes(5));

        (await PassesForRenewalsIn(TimeSpan.FromHours(1))).Should().Be(12);
        Told(SecondChangeId).Should().Equal(Pct, N(1));
        (Content().WaitsForSetting, Content(SecondChangeId).WaitsForSetting).Should().Be((false, true));
        Content().NotCopied.Should().BeNull();

        _configuration[RenewalsKey] = "true";
        await UntilClosed(TimeSpan.FromHours(25));
        DateOf(N(1)).Should().Be(New);
        _writes.Should().ContainSingle();
    }

    /// <summary>A younger row that is open at the start of a pass only, or at its end only, is another reason too: the next pass comes with the next run.</summary>
    [Theory]
    [InlineData("never", true)]
    [InlineData("at the start", false)]
    [InlineData("at the end", false)]
    public async Task AYoungerRowThatWasOpenForAPartOfThePass_IsAnotherReasonToo(string younger, bool waitsForSetting)
    {
        Right(N(1), Pct, NationalType, Old);
        foreach (var n in Enumerable.Range(2, 3))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();
        if (younger == "at the start")
            Changed(SecondChangeId);
        NoAnswerFor(N(2), N(3), N(4));
        await RunForRenewals();
        Content().Place.Should().Be(new IpFactsPlace(started, N(1), NotAllCopied: true));

        if (younger == "at the start")
            _rows.Stored[SecondChangeId]["sprk_status"] = new Microsoft.Xrm.Sdk.OptionSetValue((int)ProcessingJobStatus.Completed);
        if (younger == "at the end")
            Changed(SecondChangeId);
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await RunForRenewals();

        Content().Place.Should().BeNull();
        (Content().LastPassOn, Content().WaitsForSetting).Should().Be((waitsForSetting ? started : null, waitsForSetting));
        _writes.Should().BeEmpty();
    }

    /// <summary>A row that waited for the setting, and a younger correction made after the setting went on: every run copies the older one too.</summary>
    [Fact]
    public async Task ARowThatWaitedForTheSetting_IsCopiedWithEveryRun_WhileAYoungerCorrectionIsOpen()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        await RunForRenewals();
        Content().WaitsForSetting.Should().BeTrue();

        Right(Pct, null, PctType, Newer);
        _time.Advance(TimeSpan.FromHours(1));
        Changed(SecondChangeId, replaced: New);
        await RunWith("true", "true");

        DateOf(N(1)).Should().Be(Newer, "it holds the date that only the older row replaces");
    }

    // ── The settings are read once ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A setting that changes while a run is at its first row has no effect on the second one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASettingThatChangesDuringARun_CountsFromTheNextRunOn(bool copies)
    {
        var other = N(500);
        Right(other, null, PctType, New);
        Right(N(501), other, NationalType, Old);
        Right(N(1), Pct, NationalType, Old);
        Changed();
        Changed(SecondChangeId, other);
        _engine.FactsAnswer = _ =>
        {
            _configuration[PctKey] = copies ? "false" : "true";
            _configuration[RenewalsKey] = "false";
            return IpFactsChangedOutcome.Accepted;
        };

        await RunWith(copies ? "true" : "false", "true");

        Told().Should().Equal(Pct, N(1));
        Told(SecondChangeId).Should().Equal(other, N(501));
        new[] { N(1), N(501) }.Select(DateOf).Should().OnlyContain(d => d == (copies ? New : Old));
        TheHeartbeat().Should().Contain($"pctSetting={copies} renewalsSetting=True");
    }

    /// <summary>The person of the request goes to the engine as they stand in it, under either setting, and into no write of a run that copies nothing.</summary>
    [Fact]
    public async Task ThePersonOfTheRequest_IsHandedOver_AndStandsInNoOtherWrite()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        await RunForRenewals();

        _engine.FactsCalls.Should().Equal((Pct, ChangeId, (Guid?)Person), (N(1), ChangeId, (Guid?)Person));
        _rows.Updates.Should().OnlyContain(u => u.Fields.Keys.Order().SequenceEqual(new[] { "sprk_payload", "sprk_status" }));
        OnlyItsOwnRowWasWritten();
    }
}
