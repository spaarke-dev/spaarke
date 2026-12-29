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
    private const string Document = "sprk_document", Request = "sprk_servicerequest", Matter = "sprk_matter", Email = "sprk_communication", Event = "sprk_event", Thread = "sprk_communicationthread";

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = [];
    private bool _down;
    private string? _tableDown;

    private const string RecordType = "sprk_recordtype_ref", User = "systemuser";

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

    private Task<FiledAccessLevel.Answer> Read(
        (string Table, Guid Id) self, bool throughRequests = false, IReadOnlyDictionary<Guid, int>? documentLevels = null)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _down || _tableDown == query.EntityName
                ? throw new TimeoutException("down")
                : new EntityCollection([.. query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>()
                    .Select(id => _rows.GetValueOrDefault((query.EntityName, id))).OfType<Entity>().Select(row => Selected(row, query.ColumnSet))]));
        CoreAncestorResolver.EntityColumnProbe columns = (table, _) => Task.FromResult<IReadOnlySet<string>>(
            _rows.Values.Where(r => r.LogicalName == table).SelectMany(r => r.Attributes.Keys)
                .Append(InheritedAccessPermission.Column).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return throughRequests
            ? FiledAccessLevel.ReadThroughRequestsAsync(dataverse.Object, columns, self, CancellationToken.None, documentLevels)
            : FiledAccessLevel.ReadAsync(dataverse.Object, columns, self, CancellationToken.None);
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

    /// <summary>A document on the first of a chain of requests, each named by the email above the one before it.</summary>
    private (string Table, Guid Id) DocumentOnRequests(params (string Table, Guid Id)[] requests)
    {
        for (var i = 0; i + 1 < requests.Length; i++)
            _rows[requests[i]]["sprk_regardingcommunication"] =
                new EntityReference(Email, Row(Email, null, ("sprk_regardingservicerequest", requests[i + 1])).Id);
        return Row(Document, null, ("sprk_relatedservicerequest", requests[0]));
    }

    [Fact(DisplayName = "Asked through the requests: every request on the way is asked in turn, and one answer covers them all")]
    public async Task ThroughEveryRequestOnTheWay()
    {
        var matter = Row(Matter, InheritedAccessPermission.Limited);
        var (first, second) = (Row(Request), Row(Request, null, ("sprk_regardingmatter", matter)));

        var answer = (await Read(DocumentOnRequests(first, second, first), throughRequests: true)).Should().BeOfType<FiledAccessLevel.Answer.Told>().Subject;

        answer.Level.Should().Be(InheritedAccessPermission.Limited);
        answer.IsComplete.Should().BeTrue();
        answer.Above.Should().Contain([first, second, matter]);

        _rows[matter][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
        (await Read(DocumentOnRequests(first, second), throughRequests: true)).Should().BeOfType<FiledAccessLevel.Answer.Restricted>();
        (await Read(DocumentOnRequests(first, (Request, Guid.NewGuid())), throughRequests: true)).Should()
            .Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.RecordMissing));
    }

    [Fact(DisplayName = "Asked through the requests: one that names an unread record makes the whole answer incomplete, and it is said which")]
    public async Task ARequestOnTheWayThatNamesAnUnreadRecord()
    {
        var (first, second) = (Row(Request), Row(Request, null, ("sprk_regardingrecordid", "no id")));

        var answer = (await Read(DocumentOnRequests(first, second), throughRequests: true)).Should().BeOfType<FiledAccessLevel.Answer.Told>().Subject;

        answer.IsComplete.Should().BeFalse();
        answer.NamingUnread.Should().Equal(second);
    }

    [Fact(DisplayName = "Asked through the requests: more requests than the walk has levels are not told")]
    public async Task TooManyRequests()
    {
        var requests = Enumerable.Range(0, ParentLineageWalk.MaxDepth + 1).Select(_ => Row(Request)).ToArray();

        (await Read(DocumentOnRequests(requests[1..]), throughRequests: true)).Should().BeOfType<FiledAccessLevel.Answer.Told>();
        (await Read(DocumentOnRequests(requests), throughRequests: true)).Should().Be(new FiledAccessLevel.Answer.NotTold(FiledAccessLevel.TooDeep));
    }

    [Fact(DisplayName = "A document counts with the level it is given instead of the one it stores")]
    public async Task ALevelGivenForADocument()
    {
        var parent = Row(Document, InheritedAccessPermission.Restricted);
        var document = Row(Document, InheritedAccessPermission.Restricted, ("sprk_parentdocument", parent));
        var given = new Dictionary<Guid, int> { [document.Id] = InheritedAccessPermission.Standard, [parent.Id] = InheritedAccessPermission.Limited };

        (await Read(document, throughRequests: true, given)).Should().BeOfType<FiledAccessLevel.Answer.Told>().Which.Level.Should().Be(InheritedAccessPermission.Limited);
        given.Remove(parent.Id);
        (await Read(document, throughRequests: true, given)).Should().BeOfType<FiledAccessLevel.Answer.Restricted>();
    }

    [Theory(DisplayName = "Every kind of record an email can be filed to is known to the walk, and one filed nowhere is complete")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_servicerequest")]
    [InlineData("sprk_event")]
    [InlineData("sprk_invoice")]
    [InlineData("sprk_analysis")]
    [InlineData("sprk_budget")]
    [InlineData("sprk_reportcard")]
    [InlineData("sprk_ipfamily")]
    [InlineData("sprk_ipright")]
    [InlineData("sprk_communicationthread")]
    public async Task EveryKindOfFilingRecord(string kind) => (await Told(Row(kind))).IsComplete.Should().BeTrue();

    [Fact(DisplayName = "A record that names one the walk read names nothing unread")]
    public async Task ARecordThatNamesOneThatWasRead()
    {
        var assignment = Row("sprk_workassignment");
        var email = Row(Email, null, ("sprk_regardingworkassignment", assignment));
        _rows[assignment]["sprk_regardingcommunication"] = new EntityReference(Email, email.Id);

        (await Told(email)).IsComplete.Should().BeTrue();
        (await Told(assignment)).NamingUnread.Should().Equal(assignment);
    }

    [Fact(DisplayName = "A pair that no lookup of the row repeats makes the answer incomplete, on the row and above it; a repeated or empty one does not")]
    public async Task APairOnlyThePairNames()
    {
        var matter = Row(Matter);
        (string, object) pair = ("sprk_regardingrecordid", matter.Id.ToString("D"));
        var type = TypeOf(Event, Matter);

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
            TypeOf(Request, Matter)));

        answer.Level.Should().Be(InheritedAccessPermission.Limited);
        answer.Above.Should().Equal(matter);
        answer.IsComplete.Should().BeTrue();
    }

    /// <summary>The type of a pair on a row of <paramref name="on"/>, with its own type row; a thread has its own column for it.</summary>
    private (string Column, object Value) TypeOf(string on, string? named) =>
        (on == Thread ? "sprk_regardingrecordtype_ref" : "sprk_regardingrecordtype",
            Row(RecordType, null, named is null ? [] : [("sprk_recordlogicalname", named)]));

    private static (string Column, object Value) PairOf(Guid named) => ("sprk_regardingrecordid", named.ToString("D"));

    public static TheoryData<string, string> PeopleInPairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var on in new[] { Request, Event, Email, Thread, "sprk_project" })
        {
            foreach (var person in new[] { "systemuser", "contact", "account", "sprk_organization", "sprk_timekeeper", " SystemUser " })
                data.Add(on, person);
        }

        return data;
    }

    [Theory(DisplayName = "A pair whose type names a person names no filing: alone it leaves the answer complete, on the row and above it")]
    [MemberData(nameof(PeopleInPairs))]
    public async Task APairThatNamesAPerson(string on, string person)
    {
        var row = Row(on, null, PairOf(Guid.NewGuid()), TypeOf(on, person));

        (await Told(row)).IsComplete.Should().BeTrue();
        if (on == Thread)
            (await Told(Row(Document, null, ("sprk_relatedcommunication", Row(Email, null, ("sprk_communicationthread", row)))))).IsComplete.Should().BeTrue();
    }

    [Theory(DisplayName = "A pair whose type is missing, gone, empty or unknown, or names a record, does not say that it names a person")]
    [InlineData("none")]
    [InlineData("the type row is gone")]
    [InlineData("the type row has no name")]
    [InlineData("  ")]
    [InlineData("sprk_somethingelse")]
    [InlineData("team")]
    [InlineData(Matter)]
    [InlineData(Document)]
    public async Task APairThatDoesNotNameAPerson(string type)
    {
        foreach (var on in new[] { Event, Thread, Request })
        {
            var row = Row(on, null, PairOf(Row(type == Document ? Document : Matter).Id));
            if (type != "none")
            {
                var (column, value) = TypeOf(on, type == "the type row has no name" ? null : type);
                _rows[row][column] = type == "the type row is gone"
                    ? new EntityReference(RecordType, Guid.NewGuid())
                    : new EntityReference(RecordType, ((ValueTuple<string, Guid>)value).Item2);
            }

            var answer = await Read(row);

            // A request's typed pair is followed, so there the matter or the document is read.
            var isRead = on == Request && (type == Matter || type == Document);
            (answer is FiledAccessLevel.Answer.Told { IsComplete: true }).Should().Be(isRead, "{0} on {1}", type, on);
        }
    }

    [Fact(DisplayName = "A pair that names a person and holds no record id, or none that is one, is not complete")]
    public async Task APersonsTypeWithoutAnId()
    {
        (await Told(Row(Event, null, TypeOf(Event, "contact")))).IsComplete.Should().BeFalse();
        (await Told(Row(Event, null, TypeOf(Event, "contact"), ("sprk_regardingrecordid", "no id")))).IsComplete.Should().BeFalse();
        (await Told(Row(Event, null, TypeOf(Event, "contact"), PairOf(Guid.Empty)))).IsComplete.Should().BeFalse();
    }

    [Fact(DisplayName = "The pair of a thread that holds no type names a person when a user has exactly this id, on the row and above it")]
    public async Task AThreadsPairWithoutAType()
    {
        var pair = PairOf(Row(User).Id);

        var thread = Row(Thread, null, pair);
        (await Told(thread)).IsComplete.Should().BeTrue();
        (await Told(Row(Email, null, ("sprk_communicationthread", thread)))).IsComplete.Should().BeTrue();

        (await Told(Row(Thread, null, PairOf(Guid.NewGuid())))).IsComplete.Should().BeFalse("no user has this id");
        (await Told(Row(Thread, null, PairOf(Row(Matter).Id)))).IsComplete.Should().BeFalse("the id is a matter's");
        (await Told(Row(Thread, null, PairOf(Guid.NewGuid()), ("sprk_isdefaultthread", true), ("sprk_threadtype", new OptionSetValue(100000001)))))
            .IsComplete.Should().BeFalse("what the thread says of itself is no evidence");
    }

    [Theory(DisplayName = "A user's id without a type names no person on any other table")]
    [InlineData(Event)]
    [InlineData(Email)]
    [InlineData(Request)]
    [InlineData(Document)]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_project")]
    public async Task AUsersIdWithoutATypeOnAnotherTable(string on) =>
        (await Read(Row(on, null, PairOf(Row(User).Id))) is FiledAccessLevel.Answer.Told { IsComplete: true }).Should().BeFalse();

    [Theory(DisplayName = "A user's id on a thread beside a type, in either column, that has no row or no name is not complete")]
    [InlineData("sprk_regardingrecordtype", false)]
    [InlineData("sprk_regardingrecordtype", true)]
    [InlineData("sprk_regardingrecordtype_ref", false)]
    [InlineData("sprk_regardingrecordtype_ref", true)]
    public async Task AUsersIdBesideATypeWithoutAName(string column, bool hasRow)
    {
        var type = hasRow ? Row(RecordType) : (RecordType, Guid.NewGuid());

        (await Told(Row(Thread, null, PairOf(Row(User).Id), (column, type)))).IsComplete.Should().BeFalse();
    }

    [Fact(DisplayName = "A user's id on a thread changes nothing else: lookups are followed, the own level counts, another unread link counts")]
    public async Task AUsersIdBesideOtherNames()
    {
        var pair = PairOf(Row(User).Id);

        (await Told(Row(Thread, InheritedAccessPermission.Limited, pair))).Level.Should().Be(InheritedAccessPermission.Limited);
        (await Read(Row(Thread, InheritedAccessPermission.Restricted, pair))).Should().BeOfType<FiledAccessLevel.Answer.Restricted>();
        (await Read(Row(Thread, null, pair, ("sprk_regardingmatter", Row(Matter, InheritedAccessPermission.Restricted)))))
            .Should().BeOfType<FiledAccessLevel.Answer.Restricted>();
        (await Told(Row(Thread, null, pair, ("sprk_regardingservicerequest", Row(Request))))).IsComplete.Should().BeFalse();
    }

    [Fact(DisplayName = "Users that cannot be read are a fault")]
    public async Task UsersThatCannotBeRead()
    {
        var thread = Row(Thread, null, PairOf(Row(User).Id));
        _tableDown = User;

        var read = () => Read(thread);

        await read.Should().ThrowAsync<TimeoutException>();
    }

    [Theory(DisplayName = "A pair with a type and no record is named, whatever the type is, also through a request; a pair with a record is not")]
    [InlineData(Event, "sprk_regardingrecordtype")]
    [InlineData(Email, "sprk_regardingrecordtype")]
    [InlineData(Request, "sprk_regardingrecordtype")]
    [InlineData("sprk_workassignment", "sprk_regardingrecordtype")]
    [InlineData(Thread, "sprk_regardingrecordtype_ref")]
    [InlineData(Thread, "sprk_regardingrecordtype")]
    public async Task ATypeWithoutARecord(string on, string column)
    {
        foreach (var named in new[] { Matter, "contact", "systemuser", null })
        {
            var row = Row(on, null, (column, TypeOf(on, named).Value), ("sprk_regardingrecordid", " "));

            var answer = await Told(row);
            answer.IsComplete.Should().BeFalse();
            answer.PairsWithoutRecord.Should().Equal(row);
        }

        var request = Row(Request, null, TypeOf(Request, Matter));
        (await Read(DocumentOnRequests(request), throughRequests: true)).Should().BeOfType<FiledAccessLevel.Answer.Told>()
            .Which.PairsWithoutRecord.Should().Equal(request);
        (await Told(Row(on, null, PairOf(Guid.NewGuid())))).PairsWithoutRecord.Should().BeEmpty();
    }

    [Fact(DisplayName = "A project's pair with a type and no record is named; one that is whole or empty is not")]
    public async Task AProjectsPair()
    {
        const string project = "sprk_project";
        var typeOnly = Row(project, null, TypeOf(project, Matter));

        (await Told(typeOnly)).PairsWithoutRecord.Should().Equal(typeOnly);
        (await Told(Row(Email, null, ("sprk_regardingproject", typeOnly)))).PairsWithoutRecord.Should().Equal(typeOnly);
        (await Told(Row(project, null, TypeOf(project, Matter), PairOf(Row(Matter).Id)))).IsComplete.Should().BeTrue();
        (await Told(Row(project))).IsComplete.Should().BeTrue();
    }

    [Fact(DisplayName = "A matter has a record type and no regarding pair: its type alone says nothing")]
    public async Task AMattersType() => (await Told(Row(Matter, null, TypeOf(Matter, "sprk_servicerequest")))).IsComplete.Should().BeTrue();

    [Fact(DisplayName = "A pair that names a person changes nothing else: lookups are followed, the own level counts, another unread link counts")]
    public async Task APersonsPairBesideOtherNames()
    {
        var type = TypeOf(Thread, "systemuser");
        var pair = PairOf(Guid.NewGuid());

        (await Told(Row(Thread, InheritedAccessPermission.Limited, pair, type))).Level.Should().Be(InheritedAccessPermission.Limited);
        (await Read(Row(Thread, null, pair, type, ("sprk_regardingmatter", Row(Matter, InheritedAccessPermission.Restricted)))))
            .Should().BeOfType<FiledAccessLevel.Answer.Restricted>();

        var other = Row("sprk_workassignment", null, pair, TypeOf("sprk_workassignment", "contact"), ("sprk_regardingcommunication", (Email, Guid.NewGuid())));
        (await Told(other)).IsComplete.Should().BeFalse();
        (await Told(Row(Email, null, pair, TypeOf(Email, "contact"), ("sprk_regardingservicerequest", Row(Request))))).IsComplete.Should().BeFalse();
    }

    [Theory(DisplayName = "A type row that cannot be read is a fault")]
    [InlineData(Thread)]
    [InlineData(Request)]
    public async Task ATypeRowThatCannotBeRead(string on)
    {
        var row = Row(on, null, PairOf(Guid.NewGuid()), TypeOf(on, "contact"));
        _tableDown = RecordType;

        var read = () => Read(row);

        await read.Should().ThrowAsync<TimeoutException>();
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

        (await Read(Row(Request, null, ("sprk_regardingrecordid", "no id"), TypeOf(Request, Matter))))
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
