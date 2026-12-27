using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: a docket candidate's register entry around its create through the real <c>RecordCreationService</c>, and the intake that
/// meets a create that wrote nothing.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    [Theory(DisplayName = "500b must-fire: the register entry is there before the candidate's create, holds its id and right, and is marked stored after it, with the reviewer in the same write")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheEntry_IsOpenedBeforeTheCreate(bool withReviewer)
    {
        Guid? reviewer = withReviewer ? Cand.Reviewer : null;
        TheMatchedRight();
        var uses = new List<(string Use, int Creates)>();
        _candidates.OnRegister = use => uses.Add((use, _creates.Count));

        var created = (await CandidateStore().CreateAsync(Cand.Candidate() with { OwnerId = reviewer }, CancellationToken.None)).Candidate!;

        uses.Where(u => u.Use is "create" or "update").Should().Equal(("create", 0), ("update", 1));
        _candidates.EntryOf(created.Id).Should().Be(new RunCandidate { CandidateId = created.Id, Stored = true, Reviewer = reviewer });
        _candidates.IsOpen(created.Id).Should().BeTrue();
        (await _candidates.Register.ReadCandidateAsync(created.Id, CancellationToken.None))!.RightId.Should().Be(Cand.Right);
    }

    [Theory(DisplayName = "500b must-fire: without its register entry a candidate is not created, the office event is answered with try again, and the next run stores it")]
    [InlineData("no team")]
    [InlineData("two teams")]
    [InlineData("two units")]
    [InlineData("team read faults")]
    [InlineData("create faults")]
    [InlineData("another row at the id")]
    public async Task WithoutItsEntry_NoCandidate(string how)
    {
        TheMatchedRight();
        switch (how)
        {
            case "no team": _candidates.SecureTeams.Clear(); break;
            case "two teams": _candidates.SecureTeams.Add(Guid.NewGuid()); break;
            case "two units": _candidates.SecureUnits.Add(Guid.NewGuid()); break;
            default:
                _candidates.OnRegister = use =>
                {
                    if (use == (how == "team read faults" ? "team" : "create"))
                        throw how == "another row at the id" ? CandidateWorld.IdTaken() : new TimeoutException("down");
                };
                break;
        }

        await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None))
            .Should().ThrowAsync<CandidateUnavailableException>();

        _creates.Should().BeEmpty();
        _candidates.Entries.Should().BeEmpty();
        _creatorLog.Lines.Should().ContainSingle(l => l.StartsWith("Error ")).Which.Should().Contain(Cand.Right.ToString());

        _candidates.OnRegister = null;
        _candidates.SecureTeams.RemoveAll(t => t != CandidateWorld.SecureTeam);
        if (_candidates.SecureTeams.Count == 0)
            _candidates.SecureTeams.Add(CandidateWorld.SecureTeam);
        _candidates.SecureUnits.RemoveAll(u => u != CandidateWorld.SecureUnit);
        (await CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None)).Outcome.Should().Be(CandidateStoreOutcome.Created);
        _creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: a candidate whose entry could not be marked stored is stored all the same")]
    public async Task AMarkThatFails_DoesNotUndoTheCandidate()
    {
        TheMatchedRight();
        _candidates.OnRegister = use =>
        {
            if (use == "update")
                throw new TimeoutException("down");
        };

        var created = await CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None);

        created.Outcome.Should().Be(CandidateStoreOutcome.Created);
        _candidates.EntryOf(created.Candidate!.Id)!.Stored.Should().BeFalse("the register check marks it");
        _candidates.IsOpen(created.Candidate.Id).Should().BeTrue();
    }

    [Theory(DisplayName = "500b must-fire: why a feed candidate was stored red is in no log line of its create")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCreateLog_DoesNotTellCausesApart(bool withoutTeam)
    {
        TheMatchedRight();
        if (withoutTeam)
            _candidates.SecureTeams.Clear();
        var logs = new List<string>();
        CandidateSignal[] signals = [Cand.Signal(trust: Spaarke.Rules.Model.SignalMapTrust.Red), Cand.Signal(match: RightMatch.Weak), Cand.Signal()];
        foreach (var signal in signals)
        {
            _creatorLog.Lines.Clear();
            var created = Guid.Empty;
            try
            {
                created = (await CandidateStore().CreateAsync(Cand.Candidate(signal), CancellationToken.None)).Candidate!.Id;
            }
            catch (CandidateUnavailableException) when (withoutTeam)
            {
            }

            logs.Add(string.Join("\n", _creatorLog.Lines).Replace(created.ToString("D"), "{candidate}"));
            _creates.Clear();
        }

        logs.Should().OnlyContain(l => l.Length > 0);
        logs.Distinct().Should().ContainSingle();
    }
}
