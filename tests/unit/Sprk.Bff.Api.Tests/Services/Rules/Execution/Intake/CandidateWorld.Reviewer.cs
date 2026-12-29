using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.AccessControl;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// Who a new candidate's reviewer is looked up by in the world: the right's own row (Rights), its family, the matters, and the users each contact is linked to.
internal sealed partial class CandidateWorld
{
    /// <summary>The families and the matters a read by id finds.</summary>
    internal Dictionary<Guid, Entity> Parents { get; } = [];

    /// <summary>The families and the matters whose read faults.</summary>
    internal HashSet<Guid> UnreadableParents { get; } = [];

    /// <summary>The families and the matters that were read, in order.</summary>
    internal List<Guid> ParentsRead { get; } = [];

    internal AssignedAccessTestDoubles.FakeAssignedAccessStore Links { get; } = new();

    internal CandidateDefaultReviewer Reviewers(ICandidateAccess access, ILogger<CandidateDefaultReviewer>? logger = null) => new(
        Mock.Object, AssignedAccessTestDoubles.Representation(Links), access, logger ?? NullLogger<CandidateDefaultReviewer>.Instance);

    /// <summary>A right, as the look-up reads it.</summary>
    internal void PutRight(Guid right, Guid? matter = null, Guid? family = null) => Rights[right] = Naming("sprk_ipright", right, matter, family);

    internal Guid PutFamily(Guid? matter = null)
    {
        var id = Guid.NewGuid();
        Parents[id] = Naming("sprk_ipfamily", id, matter, null);
        return id;
    }

    /// <summary>A matter that names these contacts.</summary>
    internal Guid PutMatter(Guid? inHouse = null, Guid? attorney = null)
    {
        var id = Guid.NewGuid();
        var row = new Entity("sprk_matter", id);
        if (inHouse is { } first)
            row["sprk_assignedtointernal"] = new EntityReference("contact", first);
        if (attorney is { } second)
            row["sprk_assignedattorney1"] = new EntityReference("contact", second);
        Parents[id] = row;
        return id;
    }

    /// <summary>A contact and the users linked to it.</summary>
    internal Guid PutContact(params Guid[] users)
    {
        var id = Guid.NewGuid();
        Links.UsersByLink[id] = [.. users.Select(user => Linked(id, user, disabled: false))];
        return id;
    }

    /// <summary>A contact and its one user, who is disabled.</summary>
    internal Guid PutContactOfDisabled(Guid user)
    {
        var id = Guid.NewGuid();
        Links.UsersByLink[id] = [Linked(id, user, disabled: true)];
        return id;
    }

    private static AssignedLinkCandidate Linked(Guid contact, Guid user, bool disabled) =>
        new(user, contact, Guid.NewGuid(), disabled, AccessMode: 0, ApplicationId: null, IsExternal: false);

    private static Entity Naming(string table, Guid id, Guid? matter, Guid? family)
    {
        var row = new Entity(table, id);
        if (matter is { } m)
            row["sprk_matterid"] = new EntityReference("sprk_matter", m);
        if (family is { } f)
            row["sprk_familyid"] = new EntityReference("sprk_ipfamily", f);
        return row;
    }

    private EntityCollection AnswerParent(QueryExpression query)
    {
        var asked = query.Criteria.Conditions.Should().ContainSingle().Subject;
        (asked.AttributeName, asked.Operator).Should().Be((query.EntityName + "id", ConditionOperator.Equal));
        var id = (Guid)asked.Values[0];
        ParentsRead.Add(id);
        if (UnreadableParents.Contains(id))
            throw new TimeoutException("down");
        return new EntityCollection(Parents.TryGetValue(id, out var row) && row.LogicalName == query.EntityName ? [Selected(row, query.ColumnSet, null)] : []);
    }
}
