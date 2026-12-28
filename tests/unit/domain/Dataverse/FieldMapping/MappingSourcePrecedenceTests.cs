using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// data-onboarding task 015 slice 4d-4: the shared source precedence tells a record-type read that failed
/// (<see cref="MappingSourceAnswerKind.Undecided"/>) from a source that cannot be told (<see cref="MappingSourceAnswerKind.Unclear"/>).
/// <see cref="MappingSourceResolverTests"/> pins the precedence itself through the BFF, where both are one outcome and one warning.
/// </summary>
public class MappingSourcePrecedenceTests
{
    private static readonly Guid MatterId = Guid.Parse("0154d400-0000-4000-8000-000000000011");
    private static readonly Guid ProjectId = Guid.Parse("0154d400-0000-4000-8000-000000000012");
    private static readonly Guid TypeId = Guid.Parse("0154d400-0000-4000-8000-000000000013");

    private static Dictionary<string, object> Pair(object? id, bool typed)
    {
        var row = new Dictionary<string, object> { ["sprk_regardingrecordid"] = id! };
        if (typed)
            row["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", TypeId);
        return row;
    }

    private static MappingSourceAnswer Decide(
        Dictionary<string, object> row, RecordTypeAnswer? type = null, params MappingSourceRecord[] parents) =>
        MappingSourcePrecedence.Decide(null, null, row, parents, type);

    [Fact]
    public void AFailedTypeRead_IsUndecided_AndSoIsOneThatWasNotMade()
    {
        var row = Pair(MatterId.ToString(), typed: true);

        MappingSourcePrecedence.RecordTypeToRead(null, null, row).Should().Be(TypeId);
        Decide(row, RecordTypeAnswer.Fault).Should().Be(new MappingSourceAnswer(MappingSourceAnswerKind.Undecided));
        Decide(row).Should().Be(new MappingSourceAnswer(MappingSourceAnswerKind.Undecided));
        Decide(row, new RecordTypeAnswer("sprk_matter", false)).Should()
            .Be(new MappingSourceAnswer(MappingSourceAnswerKind.RegardingPair, new MappingSourceRecord("sprk_matter", MatterId)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Not A Table")]
    public void ATypeThatNamesNoTable_IsUnclear(string? table) =>
        Decide(Pair(MatterId.ToString(), typed: true), new RecordTypeAnswer(table, false)).Kind.Should().Be(MappingSourceAnswerKind.Unclear);

    [Fact]
    public void ABadPairId_IsUnclear_AndNeedsNoRead()
    {
        var row = Pair("not an id", typed: true);

        MappingSourcePrecedence.RecordTypeToRead(null, null, row).Should().BeNull();
        Decide(row).Kind.Should().Be(MappingSourceAnswerKind.Unclear);
    }

    [Fact]
    public void APairWithNoType_IsUnclear_UnlessOneParentAgrees()
    {
        var row = Pair(MatterId.ToString(), typed: false);

        Decide(row, null, new MappingSourceRecord("sprk_project", ProjectId)).Kind.Should().Be(MappingSourceAnswerKind.Unclear);
        Decide(row, null, new MappingSourceRecord("sprk_matter", MatterId)).Kind.Should().Be(MappingSourceAnswerKind.RegardingPair);
    }

    [Fact]
    public void SeveralParents_AreUnclear_OneIsTheSource_AndNoneIsNone()
    {
        var matter = new MappingSourceRecord("SPRK_Matter", MatterId);

        Decide([], null, matter, new MappingSourceRecord("sprk_project", ProjectId)).Kind.Should().Be(MappingSourceAnswerKind.Unclear);
        Decide([], null, matter).Should()
            .Be(new MappingSourceAnswer(MappingSourceAnswerKind.TypedParent, new MappingSourceRecord("sprk_matter", MatterId)));
        Decide([]).Kind.Should().Be(MappingSourceAnswerKind.None);
    }

    [Fact]
    public void AnExplicitSource_NeedsNoRead_AndAHalfNamedOneIsUnclear()
    {
        var row = Pair(MatterId.ToString(), typed: true);

        MappingSourcePrecedence.RecordTypeToRead("sprk_project", ProjectId, row).Should().BeNull();
        MappingSourcePrecedence.Decide("sprk_project", null, row, [], null).Kind.Should().Be(MappingSourceAnswerKind.Unclear);
    }

    /// <summary>In the BFF both answers stay one outcome with one warning.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheBffsResolver_AnswersUndetermined_ForBoth(bool fault)
    {
        var resolution = await MappingSourceResolver.ResolveAsync(
            "sprk_event", null, null, Pair(MatterId.ToString(), typed: true),
            (_, _) => fault ? throw new TimeoutException() : Task.FromResult<string?>(null), CancellationToken.None);

        resolution.Should().Be(new MappingSourceResolution(
            null, MappingSourceOrigin.Undetermined, MappingSourceResolver.SourceUndeterminedWarning));
    }
}
