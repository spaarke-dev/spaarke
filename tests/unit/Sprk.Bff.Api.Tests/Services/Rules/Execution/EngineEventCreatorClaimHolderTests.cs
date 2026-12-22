using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405a (uac-r2 pass 1): claim holders are verified like run rows. <see cref="EngineEventCreator.FindClaimAsync"/>
/// marks a holder verified only when it is an engine row (origin Engine) created and last modified by this application for nobody
/// (<see cref="RunRecorder.IntegrityOf"/>, the run row's check, reused); the executor refuses any other holder (RaiseRenewalHandlerTests).
/// </summary>
public sealed class EngineEventCreatorClaimHolderTests
{
    private static readonly Guid App = Guid.Parse("405a0000-0000-4000-8000-0000000000c1");
    private static readonly Guid Person = Guid.Parse("405a0000-0000-4000-8000-0000000000c2");
    private const string Key = "intent-405a";

    private static Entity Holder(Guid creator, Guid modifier, int source = EngineEventColumns.EngineSourceValue, Guid? onBehalfOf = null)
    {
        var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EngineEventColumns.RunId] = Guid.NewGuid().ToString("D"),
            [EngineEventColumns.Source] = new OptionSetValue(source),
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", creator),
            [RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", modifier),
        };
        if (onBehalfOf is { } person)
            row[RunRecorder.CreatedOnBehalfByColumn] = new EntityReference("systemuser", person);
        return row;
    }

    private static async Task<(EngineClaimHolder? Holder, QueryExpression? Query)> FindAsync(Entity row, Guid app)
    {
        QueryExpression? asked = null;
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                asked = q;
                return new EntityCollection([row]);
            });
        var creator = new EngineEventCreator((RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), // never called
            dataverse.Object, NullLogger<EngineEventCreator>.Instance);

        return (await creator.FindClaimAsync(Key, CancellationToken.None), asked);
    }

    [Fact(DisplayName = "405a must-not-fire: a genuine engine holder (origin Engine, created and modified by this application) is verified")]
    public async Task AGenuineEngineHolder_IsVerified()
    {
        var row = Holder(App, App);

        var (holder, query) = await FindAsync(row, App);

        holder!.Verified.Should().BeTrue();
        holder.EventId.Should().Be(row.Id);
        query!.ColumnSet.Columns.Should().Contain([EngineEventColumns.Source, RunRecorder.CreatedByColumn, RunRecorder.ModifiedByColumn,
            RunRecorder.CreatedOnBehalfByColumn, RunRecorder.ModifiedOnBehalfByColumn]);
    }

    [Fact(DisplayName = "405a must-fire: a holder a person wrote is not verified")]
    public async Task APersonWrittenHolder_IsNotVerified() =>
        (await FindAsync(Holder(Person, Person), App)).Holder!.Verified.Should().BeFalse();

    [Theory(DisplayName = "405a must-fire: a holder created by a person, modified by a person, written on someone's behalf, not of Engine origin, or read with no known application identity is not verified")]
    [InlineData("createdByPerson")]
    [InlineData("modifiedByPerson")]
    [InlineData("onBehalfOf")]
    [InlineData("notEngineOrigin")]
    [InlineData("noAppIdentity")]
    public async Task AnyOtherHolder_IsNotVerified(string shape)
    {
        var (row, app) = shape switch
        {
            "createdByPerson" => (Holder(Person, App), App),
            "modifiedByPerson" => (Holder(App, Person), App),
            "onBehalfOf" => (Holder(App, App, onBehalfOf: Person), App),
            "notEngineOrigin" => (Holder(App, App, source: 0), App),
            _ => (Holder(App, App), Guid.Empty),
        };

        (await FindAsync(row, app)).Holder!.Verified.Should().BeFalse();
    }
}
