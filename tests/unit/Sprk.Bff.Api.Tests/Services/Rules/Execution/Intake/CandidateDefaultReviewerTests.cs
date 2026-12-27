using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>Who reviews a new docket candidate (task 500b, owner decision 2026-12-27): the responsible person on the right's matter, else on its family's.</summary>
public sealed class CandidateDefaultReviewerTests
{
    private static readonly Guid Right = Cand.Right;

    private readonly CandidateWorld _world = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly ListLogger<CandidateDefaultReviewer> _log = new();
    private readonly Guid _person = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public CandidateDefaultReviewerTests()
    {
        _access.ReadableUsers.Add(_person);
        _access.ReadableUsers.Add(_other);
    }

    private Task<Guid?> Reviewer(CancellationToken ct = default) => _world.Reviewers(_access, _log).ForAsync(Right, ct);

    [Fact(DisplayName = "500b: the responsible person on the right's matter is the reviewer, and the family is not asked")]
    public async Task TheRightsMatter_NamesTheReviewer()
    {
        var matter = _world.PutMatter(inHouse: _world.PutContact(_person));
        _world.PutRight(Right, matter, _world.PutFamily(_world.PutMatter(inHouse: _world.PutContact(_other))));

        (await Reviewer()).Should().Be(_person);

        _world.ParentsRead.Should().Equal(matter);
        _access.UserChecks.Should().Equal(_person);
    }

    [Fact(DisplayName = "500b: the in-house person comes before the attorney, as for a Task; without one it is the attorney")]
    public async Task TheMattersPeople_InTheOrderOfATask()
    {
        _world.PutRight(Right, _world.PutMatter(inHouse: _world.PutContact(_person), attorney: _world.PutContact(_other)));
        (await Reviewer()).Should().Be(_person);

        _world.PutRight(Right, _world.PutMatter(attorney: _world.PutContact(_other)));
        (await Reviewer()).Should().Be(_other);
    }

    [Theory(DisplayName = "500b: the family's matter is asked when the right gives no responsible person: it names no matter, or its matter names nobody")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFamilysMatter_IsAsked_WhenTheRightGivesNobody(bool hasMatter)
    {
        _world.PutRight(Right, hasMatter ? _world.PutMatter() : null, _world.PutFamily(_world.PutMatter(inHouse: _world.PutContact(_other))));

        (await Reviewer()).Should().Be(_other);
    }

    [Theory(DisplayName = "500b: nobody is named anywhere: the candidate needs a reviewer")]
    [InlineData("no matter, no family")]
    [InlineData("a family without a matter")]
    [InlineData("two matters that name nobody")]
    [InlineData("one matter of both that names nobody")]
    public async Task NobodyNamed_IsNoReviewer(string what)
    {
        var empty = _world.PutMatter();
        switch (what)
        {
            case "no matter, no family": _world.PutRight(Right); break;
            case "a family without a matter": _world.PutRight(Right, family: _world.PutFamily()); break;
            case "two matters that name nobody": _world.PutRight(Right, empty, _world.PutFamily(_world.PutMatter())); break;
            default: _world.PutRight(Right, empty, _world.PutFamily(empty)); break;
        }

        (await Reviewer()).Should().BeNull();
        _access.UserChecks.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: a person the right's matter names who cannot review it gives no reviewer, and nobody else is looked for")]
    [InlineData("has no user")]
    [InlineData("has two users")]
    [InlineData("has a disabled user")]
    [InlineData("may not see the right")]
    public async Task ANamedPersonWhoCannot_IsNoReviewer(string why)
    {
        var stranger = Guid.NewGuid();
        var contact = why switch
        {
            "has no user" => _world.PutContact(),
            "has two users" => _world.PutContact(_person, _other),
            "has a disabled user" => _world.PutContactOfDisabled(_person),
            _ => _world.PutContact(stranger),
        };
        var matter = _world.PutMatter(inHouse: contact, attorney: _world.PutContact(_other));
        _world.PutRight(Right, matter, _world.PutFamily(_world.PutMatter(inHouse: _world.PutContact(_other))));

        (await Reviewer()).Should().BeNull();

        _world.ParentsRead.Should().Equal([matter], "the family is not asked");
        _access.UserChecks.Should().Equal(why == "may not see the right" ? [stranger] : []);
    }

    [Theory(DisplayName = "500b must-fire: what cannot be told gives no reviewer and no error; the log names the right and nobody")]
    [InlineData("the right is not found")]
    [InlineData("the right's read faults")]
    [InlineData("the matter is not found")]
    [InlineData("the matter's read faults")]
    [InlineData("the family's read faults")]
    [InlineData("the access check faults")]
    public async Task WhatCannotBeTold_IsNoReviewer(string what)
    {
        var matter = _world.PutMatter(inHouse: _world.PutContact(_person));
        var family = _world.PutFamily(_world.PutMatter(inHouse: _world.PutContact(_other)));
        _world.PutRight(Right, matter, family);
        switch (what)
        {
            case "the right is not found": _world.Rights.Clear(); break;
            case "the right's read faults": _world.BeforeRightRead = () => throw new TimeoutException("down"); break;
            case "the matter is not found": _world.Parents.Remove(matter); break;
            case "the matter's read faults": _world.UnreadableParents.Add(matter); break;
            case "the family's read faults":
                _world.PutRight(Right, family: family);
                _world.UnreadableParents.Add(family);
                break;
            default: _access.UserCheckFaults = true; break;
        }

        (await Reviewer()).Should().BeNull();

        if (what.StartsWith("the matter", StringComparison.Ordinal))
            _world.ParentsRead.Should().Equal([matter], "a matter that was not read has not said that it names nobody");
        var said = string.Join('\n', _log.Lines);
        said.Should().Contain(Right.ToString()).And.NotContain(_person.ToString()).And.NotContain(_other.ToString());
    }

    [Fact(DisplayName = "500b: the caller's own cancellation is not an answer")]
    public async Task ACancelledCall_Throws()
    {
        using var stop = new CancellationTokenSource();
        _world.PutRight(Right);
        _world.BeforeRightRead = () =>
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        };

        await FluentActions.Awaiting(() => Reviewer(stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
