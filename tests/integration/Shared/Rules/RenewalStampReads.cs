using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: the app-only stamp read <c>RenewalTaskCloseGuard</c> makes before a BFF path completes an event, answered at its
/// module boundary. Every event is a person's ordinary one unless a test names it: with <see cref="MemberKeys"/> it is an engine Task of that member key,
/// with <see cref="Missing"/> the read finds no row, with <see cref="Fault"/> the read throws.
/// </summary>
public sealed class RenewalStampReads
{
    public const string RenewalDue = "period:3/due";
    public const string RenewalGrace = "period:3/grace";
    public const string RenewalInstruction = "period:3/instruction";
    public const string BlockMember = "response";

    /// <summary>The engine Tasks, by event id: the member key each carries.</summary>
    public Dictionary<Guid, string> MemberKeys { get; } = [];

    /// <summary>The engine Tasks whose source Action was deleted: the lookup is empty.</summary>
    public HashSet<Guid> ActionGone { get; } = [];

    public HashSet<Guid> Missing { get; } = [];

    public Exception? Fault { get; set; }

    /// <summary>The renewals switch the check follows (uac-r2, 2026-12-22). On unless a test turns it off; production's default is off.</summary>
    public bool RenewalsOn { get; set; } = true;

    /// <summary>The switch as the host registers it, read at each ask.</summary>
    public IOptions<IpRenewalsOptions> Renewals => new SwitchOptions(this);

    private sealed class SwitchOptions(RenewalStampReads owner) : IOptions<IpRenewalsOptions>
    {
        public IpRenewalsOptions Value => new() { Enabled = owner.RenewalsOn };
    }

    /// <summary>The events asked about.</summary>
    public List<Guid> Asked { get; } = [];

    public void Reset()
    {
        MemberKeys.Clear();
        ActionGone.Clear();
        Missing.Clear();
        RenewalsOn = true;
        Fault = null;
        Asked.Clear();
    }

    /// <summary>Answers the stamp read on <paramref name="entities"/>, and nothing else.</summary>
    public RenewalStampReads On(Mock<IGenericEntityService> entities)
    {
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsStampRead(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));
        return this;
    }

    public static bool IsStampRead(QueryExpression query) =>
        query.EntityName == EngineEventColumns.Table && query.ColumnSet.Columns.Contains(EngineEventColumns.MemberKey)
        && query.Criteria.Conditions.Count == 1 && query.Criteria.Conditions[0].AttributeName == EngineEventColumns.Table + "id";

    public EntityCollection Answer(QueryExpression query)
    {
        var id = (Guid)query.Criteria.Conditions.Single().Values.Single();
        Asked.Add(id);
        if (Fault is not null)
            throw Fault;
        if (Missing.Contains(id))
            return new EntityCollection();

        var row = new Entity(EngineEventColumns.Table, id) { [EngineEventColumns.Source] = new OptionSetValue(0) };
        if (MemberKeys.TryGetValue(id, out var member))
        {
            row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
            foreach (var stamp in EngineEventColumns.RequiredStamps)
                row[stamp] = "stamped";
            row[EngineEventColumns.MemberKey] = member;
            if (!ActionGone.Contains(id))
                row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid());
        }

        return new EntityCollection([row.To(query.ColumnSet)]);
    }
}
