using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>The strictest stored level of a record and of everything it is filed under (<see cref="FiledAccessLevel"/>); the email door's own tests cover its use there.</summary>
public sealed class FiledAccessLevelTests
{
    private const string Document = "sprk_document", Request = "sprk_servicerequest", Matter = "sprk_matter", Email = "sprk_communication", Event = "sprk_event";

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = [];
    private bool _down;

    private static readonly Guid MatterType = Guid.NewGuid();

    private (string Table, Guid Id) Row(string table, int? level = null, params (string Column, object Value)[] values)
    {
        var row = new Entity(table, Guid.NewGuid());
        if (level is { } value)
            row[InheritedAccessPermission.Column] = new OptionSetValue(value);
        foreach (var (column, set) in values)
            row[column] = set is ValueTuple<string, Guid> to ? new EntityReference(to.Item1, to.Item2) : set;
        _rows[(table, row.Id)] = row;
        return (table, row.Id);
    }

    private Task<FiledAccessLevel.Answer> Read((string Table, Guid Id) self)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveAsync("sprk_recordtype_ref", MatterType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_recordtype_ref", MatterType) { ["sprk_recordlogicalname"] = Matter });
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _down
                ? throw new TimeoutException("down")
                : new EntityCollection([.. query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>()
                    .Select(id => _rows.GetValueOrDefault((query.EntityName, id))).OfType<Entity>().Select(row => Selected(row, query.ColumnSet))]));
        return FiledAccessLevel.ReadAsync(dataverse.Object, (table, _) => Task.FromResult<IReadOnlySet<string>>(
            _rows.Values.Where(r => r.LogicalName == table).SelectMany(r => r.Attributes.Keys)
                .Append(InheritedAccessPermission.Column).ToHashSet(StringComparer.OrdinalIgnoreCase)), self, CancellationToken.None);
    }

    /// <summary>Only the columns that were asked for come back, as from Dataverse.</summary>
    private static Entity Selected(Entity row, ColumnSet asked)
    {
        var answer = new Entity(row.LogicalName, row.Id);
        foreach (var column in row.Attributes.Where(column => asked.Columns.Contains(column.Key)))
            answer[column.Key] = column.Value;
        return answer;
    }

    private async Task<FiledAccessLevel.Answer.Told> Told((string Table, Guid Id) self) =>
        (await Read(self)).Should().BeOfType<FiledAccessLevel.Answer.Told>().Subject;

    [Theory(DisplayName = "The strictest level of the whole walk counts, wherever it is stored; an empty one is Standard")]
    [InlineData(null, null, InheritedAccessPermission.Standard)]
    [InlineData(InheritedAccessPermission.Limited, null, InheritedAccessPermission.Limited)]
    [InlineData(InheritedAccessPermission.Limited, InheritedAccessPermission.Standard, InheritedAccessPermission.Limited)]
    [InlineData(null, InheritedAccessPermission.Limited, InheritedAccessPermission.Limited)]
    public async Task TheStrictestLevelCounts(int? own, int? above, int expected)
    {
        var matter = Row(Matter, above);
        var answer = await Told(Row(Document, own, ("sprk_matter", matter)));

        answer.Level.Should().Be(expected);
        answer.Above.Should().Equal(matter);
        answer.IsComplete.Should().BeTrue();
    }

    [Theory(DisplayName = "Restricted on the row or above it is the answer, also after a Limited one; a level that is not known counts as Restricted")]
    [InlineData(InheritedAccessPermission.Restricted, null)]
    [InlineData(InheritedAccessPermission.Limited, InheritedAccessPermission.Restricted)]
    [InlineData(null, 999)]
    public async Task ARestrictedRecord_IsTheAnswer(int? own, int? above) =>
        (await Read(Row(Document, own, ("sprk_matter", Row(Matter, above))))).Should().BeOfType<FiledAccessLevel.Answer.Restricted>();

    [Fact(DisplayName = "A Restricted record is the answer although a record further up does not exist")]
    public async Task Restricted_EndsTheWalk() =>
        (await Read(Row(Document, InheritedAccessPermission.Restricted, ("sprk_matter", (Matter, Guid.NewGuid())))))
            .Should().BeOfType<FiledAccessLevel.Answer.Restricted>();

    [Fact(DisplayName = "The walk goes on through a service request to the record it is filed under")]
    public async Task ThroughARequest()
    {
        var matter = Row(Matter, InheritedAccessPermission.Restricted);

        (await Read(Row(Request, null, ("sprk_regardingmatter", matter)))).Should().BeOfType<FiledAccessLevel.Answer.Restricted>();
    }

    [Fact(DisplayName = "A service request that the row or a record above it names is said to be unread; the request the walk started at is not")]
    public async Task ARequestThatIsNotFollowed_IsNamed()
    {
        var request = Row(Request, InheritedAccessPermission.Restricted);
        var email = Row(Email, null, ("sprk_regardingservicerequest", request));

        var answer = await Told(Row(Document, null, ("sprk_relatedservicerequest", request)));
        answer.RequestsNotRead.Should().Equal(request.Id);
        answer.IsComplete.Should().BeFalse();
        (await Told(Row(Document, null, ("sprk_relatedcommunication", email)))).RequestsNotRead.Should().Equal(request.Id);
        (await Told(Row(Document))).RequestsNotRead.Should().BeEmpty();

        var own = Row(Request);
        var answered = Row(Email, null, ("sprk_regardingservicerequest", own));
        _rows[own]["sprk_regardingcommunication"] = new EntityReference(Email, answered.Id);
        var fromTheRequest = await Told(own);
        fromTheRequest.Above.Should().Equal(answered);
        fromTheRequest.RequestsNotRead.Should().BeEmpty();
    }

    [Fact(DisplayName = "A pair that no lookup of the row repeats makes the answer incomplete, on the row and above it; a repeated or empty one does not")]
    public async Task APairOnlyThePairNames()
    {
        var matter = Row(Matter);
        (string, object) pair = ("sprk_regardingrecordid", matter.Id.ToString("D"));
        (string, object) type = ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType));

        (await Told(Row(Document, null, pair))).IsComplete.Should().BeFalse();
        (await Told(Row(Document, null, ("sprk_relatedevent", Row(Event, null, pair, type))))).IsComplete.Should().BeFalse();
        (await Told(Row(Document, null, ("sprk_relatedevent", Row(Event, null, pair))))).IsComplete.Should().BeFalse();
        (await Told(Row(Document, null, ("sprk_relatedevent", Row(Event, null, ("sprk_regardingrecordid", "no id")))))).IsComplete.Should().BeFalse();
        (await Told(Row(Request, null, pair))).IsComplete.Should().BeFalse();
        (await Told(Row(Request, null, ("sprk_regardingrecordid", "no id")))).IsComplete.Should().BeFalse();

        (await Told(Row(Document, null, ("sprk_relatedevent", Row(Event, null, pair, type, ("sprk_regardingmatter", matter)))))).IsComplete.Should().BeTrue();
        (await Told(Row(Request, null, pair, ("sprk_regardingmatter", matter)))).IsComplete.Should().BeTrue();
        (await Told(Row(Request))).IsComplete.Should().BeTrue();

        var contact = Guid.NewGuid();
        (await Told(Row(Request, null, ("sprk_regardingrecordid", contact.ToString("D")), ("sprk_regardingcontact", ("contact", contact)))))
            .IsComplete.Should().BeTrue();
    }

    [Fact(DisplayName = "A request's typed pair is followed: the level of the record it names counts")]
    public async Task ATypedPairOfARequest_IsFollowed()
    {
        var matter = Row(Matter, InheritedAccessPermission.Limited);
        var answer = await Told(Row(Request, null, ("sprk_regardingrecordid", matter.Id.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType))));

        answer.Level.Should().Be(InheritedAccessPermission.Limited);
        answer.Above.Should().Equal(matter);
        answer.IsComplete.Should().BeTrue();
    }

    [Fact(DisplayName = "A link of the container rules that is not followed makes the answer incomplete")]
    public async Task ALinkThatIsNotFollowed()
    {
        (await Told(Row(Document, null, ("sprk_email", ("email", Guid.NewGuid()))))).IsComplete.Should().BeFalse();
        (await Told(Row("sprk_workassignment", null, ("sprk_regardingcommunication", (Email, Guid.NewGuid()))))).IsComplete.Should().BeFalse();
    }

    [Fact(DisplayName = "A table whose filing is not known, a filing that is too deep and a pair that is no id give no level")]
    public async Task WhatTheWalkCannotFollow_IsNotTold()
    {
        (await Read(Row("sprk_processingjob"))).Should().Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.TableUnknown));

        var top = Row(Document);
        for (var i = 0; i <= ParentLineageWalk.MaxDepth; i++)
            top = Row(Document, null, ("sprk_parentdocument", top));
        (await Read(top)).Should().Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.TooDeep));

        (await Read(Row(Request, null, ("sprk_regardingrecordid", "no id"), ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)))))
            .Should().Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.PairUnknown));
    }

    [Fact(DisplayName = "A record that does not exist gives no level; a read fault is thrown")]
    public async Task WhatCannotBeRead_IsNotTold()
    {
        (await Read(Row(Document, null, ("sprk_matter", (Matter, Guid.NewGuid()))))).Should()
            .Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.RecordMissing));

        _down = true;
        var read = () => Read(Row(Document));
        await read.Should().ThrowAsync<TimeoutException>();
    }
}
