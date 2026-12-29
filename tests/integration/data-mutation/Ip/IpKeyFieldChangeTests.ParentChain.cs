using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a right is filed neither under itself nor under a right that is filed below it. The parents above the new parent are read as the
/// application, after the caller's own rights and before anything is recorded or written.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string NotPossibleText = "This IP right can't be filed under the right you chose, so nothing was changed. Choose another parent.";
    private const string CheckFailedText = "A check could not be completed, so nothing was changed.";
    private const string OverLimitLog = "ip_key_change.parent_chain_over_limit", NotReadLog = "ip_key_change.parent_chain_not_read";

    /// <summary>The rights the application read by their ids, one list for each read: the parents above the new parent, level by level.</summary>
    private readonly List<IReadOnlyList<Guid>> _parentsRead = [];

    /// <summary>The application's read of rights by their ids: every scripted right, also one the caller can't open. It asks for the ids and nothing else.</summary>
    private void ApplicationReadsTheParentsAbove() =>
        _appOnly.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright" && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_iprightid")), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                query.Criteria.Filters.Should().BeEmpty();
                var ids = query.Criteria.Conditions.Should().ContainSingle("an inactive right counts like any other").Subject.Values.Cast<Guid>().ToList();
                query.ColumnSet.Columns.Should().Contain("sprk_parentrightid");
                _parentsRead.Add(ids);
                return new EntityCollection([.. ids.Where(id => _caller.Rows.ContainsKey(RightRow(id))).Select(id =>
                {
                    var row = new Entity("sprk_ipright", id);
                    if (_caller.Rows[RightRow(id)].GetValueOrDefault("_sprk_parentrightid_value") is string parent)
                        row["sprk_parentrightid"] = new EntityReference("sprk_ipright", Guid.Parse(parent));
                    return row;
                })]);
            });

    private static Guid Filed(int n) => Guid.Parse($"a0270000-0000-4000-8000-0000000002{n:x2}");

    /// <summary>The right on an ordinary route under <paramref name="parent"/>, with nothing filed anywhere else.</summary>
    private void ParentWorld(Guid? parent = null) => PhaseWorld(onPhase: false, parent, filingDate: "2024-06-01");

    /// <summary>Files <paramref name="ids"/>, each under the next one; the last one has no parent.</summary>
    private void FileUp(params Guid[] ids)
    {
        for (var i = 0; i < ids.Length; i++)
        {
            if (!_caller.Rows.ContainsKey(RightRow(ids[i])))
                _caller.Rows[RightRow(ids[i])] = new Dictionary<string, object?>(_caller.Rows[RightRow(PctOne)]) { ["_sprk_parentrightid_value"] = null };
            if (i + 1 < ids.Length)
                _caller.Rows[RightRow(ids[i])]["_sprk_parentrightid_value"] = ids[i + 1].ToString("D");
        }
    }

    /// <summary>The change refused, with nothing sent to the reparent, written or recorded.</summary>
    private async Task<ProblemHttpResult> ParentRefusedAsync(Guid parent, int status, string code, string text)
    {
        var problem = Problem(await Move(Body(Parent(parent)), AnyParentMove()), status, code);
        problem.ProblemDetails.Detail.Should().Be(text);
        _parentMoves.Should().BeEmpty();
        NothingWritten();
        NoStepAfterIt();
        return problem;
    }

    [Theory]
    [InlineData("itself")]
    [InlineData("a child")]
    [InlineData("a grandchild")]
    [InlineData("a grandchild below an inactive child")]
    public async Task ParentChain_TheRightItselfOrOneBelowIt_Is400NotPossible_AndNothingIsWrittenOrRecorded(string what)
    {
        ParentWorld();
        FileUp(Filed(2), Filed(1), RightId);
        if (what == "a grandchild below an inactive child")
            _caller.Rows[RightRow(Filed(1))]["statecode"] = 1;

        await ParentRefusedAsync(what switch { "itself" => RightId, "a child" => Filed(1), _ => Filed(2) },
            StatusCodes.Status400BadRequest, "ip_parent_not_possible", NotPossibleText);

        var line = _moveLog.Messages.Should().ContainSingle(m => m.Contains("ip_parent_not_possible", StringComparison.Ordinal)).Subject;
        line.Should().NotContain(Filed(1).ToString("D")).And.NotContain(Filed(2).ToString("D"));
    }

    [Fact]
    public async Task ParentChain_EveryRefusal_HasTheSameBytesAndTheSameLogLine_AlsoThroughARightTheCallerCantOpen()
    {
        ParentWorld();
        FileUp(Filed(3), Filed(2), Filed(1), RightId);
        List<string> answers = [];
        foreach (var (parent, hidden) in new (Guid, Guid?)[] { (RightId, null), (Filed(1), null), (Filed(2), null), (Filed(2), Filed(1)), (Filed(3), Filed(2)) })
        {
            _caller.Denied.Clear();
            if (hidden is { } closed)
                _caller.Denied.Add(RightRow(closed));
            _moveLog.Entries.Clear();
            var problem = await ParentRefusedAsync(parent, StatusCodes.Status400BadRequest, "ip_parent_not_possible", NotPossibleText);
            answers.Add($"{problem.StatusCode} {JsonSerializer.Serialize(problem.ProblemDetails)} {string.Join("|", _moveLog.Messages)}");
        }

        answers.Should().HaveCount(5).And.OnlyContain(a => a == answers[0]);
    }

    [Fact]
    public async Task ParentChain_OneBelowIt_TogetherWithAnotherFilingType_IsRefusedAsWell()
    {
        ParentWorld();
        FileUp(Filed(1), RightId);
        _caller.Rows[TypeRow(OtherFilingType)] = _caller.Rows[TypeRow(FilingType)];

        var problem = Problem(await Move(Body(Parent(Filed(1)), Type(OtherFilingType)), AnyParentMove()), StatusCodes.Status400BadRequest, "ip_parent_not_possible");

        problem.ProblemDetails.Detail.Should().Be(NotPossibleText);
        _parentMoves.Should().BeEmpty();
        NothingWritten();
        NoStepAfterIt();
    }

    /// <summary>The right is still recognised as the parent of the last one that is followed; beyond it the parents are over the limit.</summary>
    [Theory]
    [InlineData(20, StatusCodes.Status400BadRequest, "ip_parent_not_possible", NotPossibleText)]
    [InlineData(21, StatusCodes.Status500InternalServerError, "ip_check_failed", CheckFailedText)]
    public async Task ParentChain_TheRightAboveAsManyParentsAsAreFollowed(int between, int status, string code, string text)
    {
        ParentWorld();
        FileUp([.. Enumerable.Range(1, between).Select(Filed), RightId]);

        await ParentRefusedAsync(Filed(1), status, code, text);
    }

    [Fact]
    public async Task ParentChain_AnUnrelatedParentWithParentsOfItsOwn_IsWritten()
    {
        ParentWorld();
        FileUp(Filed(9), RightId);
        FileUp(PctOne, Filed(1), Filed(2));

        (await Move(Body(Parent(PctOne)), AnyParentMove())).Should().BeOfType<NoContent>();

        WrittenByTheApplication()["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", PctOne));
        _parentsRead.Should().BeEquivalentTo(new[] { new[] { PctOne }, [Filed(1)], [Filed(2)] }, o => o.WithStrictOrdering());
    }

    /// <summary>The new parent and the rights above it, 20 together, are followed; one more is over the limit, which the log tells from a fault.</summary>
    [Theory]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public async Task ParentChain_TwentyParentsPass_AndTwentyOneAreRefused_WithALogCodeOfTheirOwn(int parents, bool passes)
    {
        ParentWorld();
        FileUp([.. Enumerable.Range(1, parents).Select(Filed)]);

        if (passes)
        {
            (await Move(Body(Parent(Filed(1))), AnyParentMove())).Should().BeOfType<NoContent>();
            WrittenByTheApplication();
            _moveLog.Messages.Should().NotContain(m => m.Contains("parent_chain", StringComparison.Ordinal));
            return;
        }

        await ParentRefusedAsync(Filed(1), StatusCodes.Status500InternalServerError, "ip_check_failed", CheckFailedText);
        _moveLog.Messages.Should().ContainSingle(m => m.Contains(OverLimitLog, StringComparison.Ordinal)).Which.Should().NotContain(Filed(1).ToString("D"));
        _moveLog.Messages.Should().NotContain(m => m.Contains(NotReadLog, StringComparison.Ordinal));
    }

    /// <summary>A loop as long as the limit is a loop, and no long line of parents.</summary>
    [Theory]
    [InlineData("a parent is missing")]
    [InlineData("a loop above")]
    [InlineData("a parent that names itself")]
    [InlineData("a loop as long as the limit")]
    [InlineData("the first read faults")]
    [InlineData("a later read faults")]
    public async Task ParentChain_ThatIsNotReadToItsEnd_Is500CheckFailed_AndNothingIsWrittenOrRecorded(string what)
    {
        ParentWorld();
        FileUp(what switch
        {
            "a loop above" => [Filed(1), Filed(2), Filed(3), Filed(2)],
            "a parent that names itself" => [Filed(1), Filed(1)],
            "a loop as long as the limit" => [.. Enumerable.Range(1, 20).Select(Filed), Filed(1)],
            _ => [Filed(1), Filed(2), Filed(3)],
        });
        if (what == "a parent is missing")
            _caller.Rows.Remove(RightRow(Filed(2)));
        var faulty = what switch { "the first read faults" => Filed(1), "a later read faults" => Filed(2), _ => Guid.Empty };
        if (faulty != Guid.Empty)
        {
            _appOnly.Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright" && q.Criteria.Conditions.Any(c => c.Values.Contains(faulty))), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("down"));
        }

        await ParentRefusedAsync(Filed(1), StatusCodes.Status500InternalServerError, "ip_check_failed", CheckFailedText);

        _moveLog.Messages.Should().ContainSingle(m => m.Contains(NotReadLog, StringComparison.Ordinal))
            .Which.Should().Contain(faulty == Guid.Empty ? "ExceptionType: none" : "ExceptionType: TimeoutException").And.NotContain(Filed(1).ToString("D"));
        _moveLog.Messages.Should().NotContain(m => m.Contains(OverLimitLog, StringComparison.Ordinal));
    }

    /// <summary>Two rights filed under each other: one of them moves out, under a parent whose own parents are whole. Under the other one it stays refused.</summary>
    [Fact]
    public async Task ParentChain_ARightMovesOutOfALoop()
    {
        ParentWorld(PctOne);
        FileUp(PctOne, Filed(1), RightId);

        await ParentRefusedAsync(Filed(1), StatusCodes.Status400BadRequest, "ip_parent_not_possible", NotPossibleText);
        (await Move(Body(Parent(PctTwo)), AnyParentMove())).Should().BeOfType<NoContent>();

        WrittenByTheApplication()["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", PctTwo));
    }

    [Theory]
    [InlineData("the parent is cleared")]
    [InlineData("the parent is named as it is")]
    public async Task ParentChain_WithoutAnotherParent_AsksNothing(string what)
    {
        ParentWorld(PctOne);
        FileUp(PctOne, RightId);
        _caller.Rows[TypeRow(OtherFilingType)] = _caller.Rows[TypeRow(FilingType)];

        (await Move(what == "the parent is cleared" ? Body(Parent(null)) : Body(Parent(PctOne), Type(OtherFilingType)), AnyParentMove())).Should().BeOfType<NoContent>();

        WrittenByTheApplication();
        _parentsRead.Should().BeEmpty();
    }

    /// <summary>Without the rights on the new parent the answer is the one of any parent the caller may not use, also for a right below, and no parent is read.</summary>
    [Fact]
    public async Task ParentChain_WithoutTheRightsOnTheNewParent_IsNotAsked()
    {
        ParentWorld();
        FileUp(Filed(1), RightId);
        List<string> answers = [];
        foreach (var parent in new[] { PctOne, Filed(1) })
        {
            _caller.NoAppendTo.Clear();
            _caller.NoAppendTo.Add(parent);
            var result = await Move(Body(Parent(parent)), AnyParentMove());
            Denied(result);
            answers.Add(JsonSerializer.Serialize(((ProblemHttpResult)result).ProblemDetails));
        }

        answers.Should().OnlyContain(a => a == answers[0]);
        _parentsRead.Should().BeEmpty();
        _parentMoves.Should().BeEmpty();
        NothingWritten();
        NoStepAfterIt();
    }
}
