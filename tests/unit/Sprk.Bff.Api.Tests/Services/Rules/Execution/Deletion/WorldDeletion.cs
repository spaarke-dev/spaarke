using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>
/// spaarke-rules-engine-r1 task 405an: a person deletes an Action of a <see cref="MissWorld"/>: the real read and the real marks, applied as the delete's own transaction does.
/// </summary>
internal static class WorldDeletion
{
    private static readonly Guid Team = Guid.Parse("405a4000-0000-4000-8000-0000000000bb");

    /// <summary>When a person deletes, unless a test says another time.</summary>
    internal static readonly DateTimeOffset DeletedAt = new(2027, 4, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Deletes <paramref name="actionId"/> alone. Its rows go with it, a later Action is kept and Dataverse empties its link; the marks are in the store. A mark that is
    /// there already is left, as the preparation leaves it.</summary>
    internal static async Task DeleteActionAsync(this MissWorld world, Guid actionId, DateTimeOffset? at = null)
    {
        world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit" || q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection([new Entity(q.EntityName, Team)]));
        var deletion = new ActionDeletion(world.Dataverse.Object, new ConfigurationBuilder().Build(), new FakeTimeProvider(at ?? DeletedAt),
            NullLogger<ActionDeletion>.Instance);
        var read = await deletion.ReadAsync(actionId, CancellationToken.None);
        var prepared = read.State == ActionDeletionReadState.Read
            ? await deletion.PrepareAsync(read, ActionDeletionChoice.ThisAction, MissWorld.Person, CancellationToken.None)
            : throw new InvalidOperationException($"The Action is not read: {read.State} {read.Code}.");
        var part = prepared.Parts?.Single() ?? throw new InvalidOperationException($"The delete is not prepared: {prepared.Code}.");

        var app = new EntityReference("systemuser", await world.Dataverse.Object.GetCurrentIdentityIdAsync());
        foreach (var request in part.Requests)
        {
            var mark = request.Target;
            mark["createdby"] = mark["modifiedby"] = app;
            if (!world.Rows.TryAdd(mark.Id, mark))
                throw new InvalidOperationException("Dataverse refuses a second row of the same id.");
        }

        foreach (var id in read.Chosen!.Rows.Select(r => r.Id).Append(actionId))
            world.Rows.TryRemove(id, out _);
        foreach (var kept in world.Rows.Values.Where(r => r.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id == actionId))
            kept[EngineEventColumns.SourceAction] = null;
        world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, actionId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(SourceDeletedTestData.NotFound);
    }

    /// <summary>A store that holds no mark: the application is known, and the read of any run row is Dataverse's own "does not exist".</summary>
    internal static Mock<IGenericEntityService> WithNoMarks(this Mock<IGenericEntityService> dataverse)
    {
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(MissWorld.App);
        dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(SourceDeletedTestData.NotFound);
        return dataverse;
    }

    /// <summary>The stored mark of what <paramref name="action"/> recorded: with its run, or the one every recorder asks for.</summary>
    internal static Entity OutcomeMarkOf(this MissWorld world, Entity action, bool withItsRun) => world.Rows[RunRecorder.DeletedOutcomeMarkIdOf(new ActionDeletionOutcome(
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey), action.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id,
        withItsRun ? Guid.Parse(action.GetAttributeValue<string>(EngineEventColumns.RunId)) : null))];
}
