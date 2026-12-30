using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): the time limit of a create whose pre-write rule gave one (<see cref="PreWriteResult.Limit"/>). It is looked at
/// directly before every send. Only then may the answer say that nothing was created; a send that met its own limit is a create that faulted.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly TimeSpan ParentAge = IpInternationalFilingDateRule.MaxParentAge;

    private static bool ReadsThePct(string path) => path.Contains($"sprk_iprights({IpPctApplication:D})?$select=", StringComparison.Ordinal);

    private void RefusedAsTooLate(RecordCreationOutcome outcome)
    {
        outcome.CreatedId.Should().BeNull();
        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status500InternalServerError);
        problem.Detail.Should().Be(IpBaseDateRule.CreateCheckFailedDetail);
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(IpInternationalFilingDateRule.TooLateCode, StringComparison.Ordinal));
        _creates.Should().NotContain(c => c.Table == IpFamilyInvariant.RightTable);
    }

    /// <summary>The right's send: what happens to it, given the token it was sent with. Every other create is as before.</summary>
    private void RightSends(Func<Guid, CancellationToken, Task> send) =>
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(IpFamilyInvariant.RightTable, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), null))
            .Returns((string table, Guid id, Dictionary<string, object?> _, CancellationToken token, Guid? _) =>
            {
                _createAttempts.Add((table, id));
                return send(id, token);
            });

    private Task NoAnswerWithinTheLimit(CancellationToken token)
    {
        _createClock.Advance(WriteTimeLimit.MaxCommitTime);
        return token.IsCancellationRequested ? Task.FromCanceled(token) : Task.FromException(new InvalidOperationException("The send was not ended."));
    }

    /// <summary>A part of a European patent, with the date given or taken from the patent (by the base-date rule too, for an active one).</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(-1, "2023-06-01")]
    [InlineData(0, "2023-06-01")]
    public async Task APartOfAEuropeanPatent_IsSentOnlyWithinTheTimeItsParentMayBeUsed(int secondsPast, string? given)
    {
        PartCreateWorld();
        _numbers.AfterSequenceRead = () =>
        {
            _createClock.Advance(ParentAge + TimeSpan.FromSeconds(secondsPast));
            return Task.CompletedTask;
        };

        var outcome = await CreatePhaseRight(IpStageFiled, given is null ? [UnderThePct] : [UnderThePct, ("sprk_filingdate", given)]);

        if (secondsPast < 0)
            outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        else
            RefusedAsTooLate(outcome);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public async Task APhaseRight_IsSentOnlyWithinTheTimeItsParentMayBeUsed_MeasuredFromBeforeItsRead(int secondsPast, bool created)
    {
        PhaseCreateWorld();
        var reads = 0;
        _user.ThrowOn = path =>
        {
            // The rule's own read is the last one of the parent; one half passes in it, the other before the number is settled.
            if (ReadsThePct(path))
                reads++;
            return null;
        };
        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate)).Succeeded.Should().BeTrue();
        var last = reads;
        _creates.Clear();
        _createAttempts.Clear();
        reads = 0;
        _user.ThrowOn = path =>
        {
            if (ReadsThePct(path) && ++reads == last)
                _createClock.Advance(ParentAge / 2);
            return null;
        };
        _numbers.AfterSequenceRead = () =>
        {
            _createClock.Advance((ParentAge / 2) + TimeSpan.FromSeconds(secondsPast));
            return Task.CompletedTask;
        };

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate);

        if (created)
        {
            outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
            CreatedFilingDate().Should().Be("2023-06-01");
            return;
        }

        RefusedAsTooLate(outcome);
        _createAttempts.Should().BeEmpty();
    }

    /// <summary>The number's key refused the first send whole, so the second one, which is not made, leaves nothing behind.</summary>
    [Fact]
    public async Task APhaseRight_WhoseNumberWasTaken_IsNotSentAgainAfterTheLimit()
    {
        PhaseCreateWorld();
        (await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate)).Succeeded.Should().BeTrue();
        var next = Text(_creates.Should().ContainSingle().Subject.Fields, "sprk_referencenumber")!.Replace("-TT01", "-TT02", StringComparison.Ordinal);
        next.Should().EndWith("-TT02");
        _creates.Clear();
        _createAttempts.Clear();
        var scans = 0;
        _numbers.AfterSequenceRead = () =>
        {
            if (++scans == 1)
            {
                _numbers.AddNumbered(IpFamilyInvariant.RightTable, next,
                    ("sprk_familyid", new EntityReference(IpFamilyInvariant.FamilyTable, IpExistingFamily)),
                    ("sprk_officeid", new EntityReference(IpReferenceNumberAllocator.OfficeTable, IpOffice)));
                _createFaults.Enqueue(IpNumberStore.DuplicateKey());
            }
            else
            {
                _createClock.Advance(ParentAge);
            }

            return Task.CompletedTask;
        };

        var outcome = await CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate);

        scans.Should().Be(2);
        RefusedAsTooLate(outcome);
        _createAttempts.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APhaseRight_WhoseSendMetItsOwnLimit_IsACreateThatFaulted_StoredOrNot_AndIsNotSentAgain(bool stored)
    {
        PhaseCreateWorld();
        RightSends((id, token) =>
        {
            if (stored)
                _creates.Add((IpFamilyInvariant.RightTable, id, []));
            return NoAnswerWithinTheLimit(token);
        });

        await FluentActions.Awaiting(() => CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate))
            .Should().ThrowAsync<TimeoutException>("as for any create that faulted, no answer says that nothing was created");

        _createAttempts.Should().ContainSingle();
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("faulted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APhaseRight_WhoseSendFaults_IsNotSentAgain()
    {
        PhaseCreateWorld();
        _createFaults.Enqueue(new HttpRequestException("Dataverse answered 503", null, HttpStatusCode.ServiceUnavailable));

        await FluentActions.Awaiting(() => CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate)).Should().ThrowAsync<HttpRequestException>();

        _createAttempts.Should().ContainSingle();
        _creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightOnAnotherRoute_OrWithNoParent_HasNoLimit_AndItsSendHasNone(bool parent)
    {
        PhaseCreateWorld();
        if (parent)
            _scripted.RowValues[IpPhaseType]["sprk_route"] = 659490000;
        else
            _scripted.RowValues[IpPhaseType]["sprk_parentrule"] = 659490000;
        _numbers.AfterSequenceRead = () =>
        {
            _createClock.Advance(TimeSpan.FromHours(1));
            return Task.CompletedTask;
        };
        var sentWith = new CancellationToken(true);
        RightSends((_, token) =>
        {
            sentWith = token;
            return Task.CompletedTask;
        });

        var outcome = await (parent ? CreatePhaseRight(IpStageFiled, UnderThePct, EntryDate) : CreatePhaseRight(IpStageFiled, EntryDate));

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        sentWith.CanBeCanceled.Should().BeFalse("the caller's own token, as before");
    }

    /// <summary>The right may have been stored: its family's removal is tried as after any fault, and the platform refuses it (IpRightFamilyDeleteGuardTests).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APhaseRightWithItsOneMemberFamily_WhoseSendMetItsLimit_KeepsTheFamilyWhenItWasStored(bool stored)
    {
        PhaseCreateWorld();
        RightSends((_, token) => NoAnswerWithinTheLimit(token));
        var removals = 0;
        _readBack
            .Setup(e => e.DeleteAsync(IpFamilyInvariant.FamilyTable, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, CancellationToken _) =>
            {
                removals++;
                if (stored)
                    return Task.FromException(new InvalidOperationException("The record is used by another record."));
                _deletedFamilies.Add(id);
                return Task.CompletedTask;
            });

        await FluentActions.Awaiting(() => Service().CreateAsync(
                ActiveRightRequest(IpStageFiled, IpPhaseType, null, null, UnderThePct, EntryDate), AsCaller(), CancellationToken.None))
            .Should().ThrowAsync<TimeoutException>();

        removals.Should().Be(1);
        _deletedFamilies.Should().HaveCount(stored ? 0 : 1);
        _createAttempts.Should().ContainSingle(a => a.Table == IpFamilyInvariant.RightTable).And.HaveCount(2);
    }

    [Fact]
    public async Task APhaseRightWithItsOneMemberFamily_ThatComesTooLate_IsRefused_AndTheFamilyIsRemoved()
    {
        PhaseCreateWorld();
        _numbers.AfterSequenceRead = () =>
        {
            _createClock.Advance(ParentAge);
            return Task.CompletedTask;
        };

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpPhaseType, null, null, UnderThePct, EntryDate), AsCaller(), CancellationToken.None);

        RefusedAsTooLate(outcome);
        _deletedFamilies.Should().Equal(_creates.Should().ContainSingle().Subject.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWizardMember_WhoseSendMetItsLimitOrComesTooLate_IsFaulted_SoItsRunCanGoOn(bool sent)
    {
        PhaseCreateWorld();
        _scripted.RowValues[IpStagePlanned] = _scripted.RowValues[IpStageDraftPlanned];
        RightSends((_, token) => NoAnswerWithinTheLimit(token));
        if (!sent)
        {
            _numbers.AfterSequenceRead = () =>
            {
                _createClock.Advance(ParentAge);
                return Task.CompletedTask;
            };
        }

        var result = await MemberWriter().CreateAsync(
            WizardBound(), WizardMember() with { FilingTypeId = IpPhaseType, ParentRightId = IpPctApplication }, WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Faulted);
        _createAttempts.Should().HaveCount(sent ? 1 : 0);
    }

    [Theory]
    [InlineData(3, 10, "first")]
    [InlineData(10, 3, "second")]
    [InlineData(10, null, null)]
    public async Task OfSeveralRulesLimits_TheEarliestCounts_AndItsRuleAnswers(int first, int? second, string? answers)
    {
        PreWriteRule Limited(string name, int? minutes, bool time = false) => new(new NamedRule(name, "A fixture rule with a time limit."), (_, _) =>
        {
            var result = minutes is { } valid
                ? PreWriteResult.Admit with
                {
                    Limit = new(WriteTimeLimit.Starting(_createClock, TimeSpan.FromMinutes(valid)), PreWriteRefusal.Undecided(name, "Nothing was created.")),
                }
                : PreWriteResult.Admit;
            if (time)
                _createClock.Advance(TimeSpan.FromMinutes(4));
            return Task.FromResult(result);
        });
        var rule = RecordTableRules.Get("sprk_event") with { PreWriteRules = [Limited("first", first), Limited("second", second, time: true)] };
        _tableRules = t => t == "sprk_event" ? rule : RecordTableRules.Find(t);

        var outcome = await Service().CreateAsync(WebApiRequest("sprk_event", new { sprk_eventname = "Hearing" }), AsCaller(), CancellationToken.None);

        outcome.Refusal?.Code.Should().Be(answers);
        _creates.Should().HaveCount(answers is null ? 1 : 0);
        outcome.Succeeded.Should().Be(answers is null);
    }
}
