using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: a right's reinstatement records as Dataverse holds them, and the reader of them
/// (<see cref="IpReinstatementReader"/>) as IP's factory builds it, for the tests of its readers.
/// </summary>
internal static class IpReinstatementSamples
{
    internal static readonly Guid Writer = Guid.Parse("a064e000-0000-4000-8000-0000000000a1");
    internal static readonly Guid Person = Guid.Parse("a064e000-0000-4000-8000-0000000000b1");

    /// <summary>The reader over <paramref name="entities"/>.</summary>
    internal static IpReinstatementReader Reader(IGenericEntityService entities, Func<CancellationToken, Task<Guid>>? writer = null) =>
        new(entities, writer ?? (_ => Task.FromResult(Writer)), new HashSet<Guid>());

    /// <summary>The reader over a Dataverse that holds no Decision Record, for a test that is not about a reinstatement.</summary>
    internal static IpReinstatementReader NoneReader()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection());
        return Reader(entities.Object);
    }

    internal static IpReinstatementFacts Facts(Guid right, int? lapsedPeriod, string reinstatedOn = "2026-12-01", string version = "7") =>
        new(right, version, "LAPSED", "GRANTED",
            new IpReinstatementAnswers(Guid.Parse("a064e000-0000-4000-8000-0000000000e1"), DateOnly.ParseExact(reinstatedOn, "yyyy-MM-dd"), "NOT_APPLICABLE", null, null, lapsedPeriod),
            LapsedPeriodOpen: lapsedPeriod is null ? null : true, HasDesignItemRows: false);

    /// <summary>A trusted record of <paramref name="facts"/>, created at <paramref name="createdOn"/>.</summary>
    internal static Entity Record(IpReinstatementFacts facts, string createdOn = "2026-12-02") =>
        new("sprk_decisionrecord", IpReinstateDecisionKey.RecordIdOf(facts.RightId, facts.RowVersion))
        {
            ["sprk_actioncode"] = "ip-reinstate",
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", facts.RightId),
            ["sprk_confirmedby"] = new EntityReference("systemuser", Person),
            ["sprk_factsnapshot"] = JsonSerializer.Serialize(new { facts = facts.ToFactValues() }),
            ["createdon"] = InMemoryEntityWorld.Day(createdOn),
            ["createdby"] = new EntityReference("systemuser", Writer),
            ["modifiedby"] = new EntityReference("systemuser", Writer),
        };

    /// <summary>The record, changed on behalf of a person: not trusted.</summary>
    internal static Entity ChangedForAPerson(Entity record)
    {
        record["modifiedonbehalfby"] = new EntityReference("systemuser", Person);
        return record;
    }

    internal static Entity Store(InMemoryEntityWorld world, Entity record) =>
        world.Add(record.LogicalName, record.Id, record.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());
}
