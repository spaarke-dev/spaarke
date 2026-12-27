using Sprk.Bff.Api.Tests.TestInfrastructure;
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
/// spaarke-rules-engine-r1 task 405a (uac-r2 pass 1, and its ruling on modifiedby): <see cref="EngineEventCreator.FindClaimAsync"/> marks a
/// holder verified on its CREATOR only: an engine row (origin Engine) this application created for nobody (<see cref="RunRecorder.CreatedByApp"/>).
/// People legitimately edit engine Tasks (a due date), so the last modifier never unverifies a holder; it only decides whether the holder is
/// resumable (<see cref="RunRecorder.IntegrityOf"/> Intact, the run row's check, unchanged for run rows). Consumers refuse an unverified holder
/// and treat a verified, non-resumable one as AlreadyApplied (RaiseRenewalHandlerTests, CompletionActionEnqueuerTests, UpdateFieldHandlerTests).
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
            [EngineEventColumns.IntentKey] = Key,
            [EngineEventColumns.RuleKey] = "US-TM-RENEWAL",
            [EngineEventColumns.RuleVersion] = "3",
            [EngineEventColumns.ReleaseId] = "docketing/us/2027.Q1.1",
            [EngineEventColumns.ContentHash] = "sha256:" + new string('a', 64),
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", creator),
            [RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", modifier),
        };
        if (onBehalfOf is { } person)
            row[RunRecorder.CreatedOnBehalfByColumn] = new EntityReference("systemuser", person);
        return row.Sealed();
    }

    private static EngineEventCreator Creator(Entity row, Guid app)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection([row]));
        return new EngineEventCreator((RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), // never called
            dataverse.Object, NullLogger<EngineEventCreator>.Instance);
    }

    private static async Task<(EngineClaimHolder? Holder, QueryExpression? Query)> FindAsync(Entity? row, Guid app, Exception? fault = null)
    {
        QueryExpression? asked = null;
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                asked = q;
                return fault is not null ? throw fault : new EntityCollection(row is null ? [] : [row]);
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
        holder.Resumable.Should().BeTrue();
        holder.EventId.Should().Be(row.Id);
        query!.ColumnSet.Columns.Should().Contain([EngineEventColumns.Source, RunRecorder.CreatedByColumn, RunRecorder.ModifiedByColumn,
            RunRecorder.CreatedOnBehalfByColumn, RunRecorder.ModifiedOnBehalfByColumn]);
    }

    [Fact(DisplayName = "405c: null means that no row holds the key; a read that faults throws (a row that cannot be verified is a holder, below)")]
    public async Task NoHolder_MeansNoRow_AndAReadFaultThrows()
    {
        (await FindAsync(null, App)).Holder.Should().BeNull();

        var faulted = () => FindAsync(null, App, new TimeoutException("dataverse"));
        await faulted.Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "405c: a verified holder names the right it is about; an unverified one names none")]
    public async Task AVerifiedHolder_NamesItsRight()
    {
        var right = Guid.NewGuid();
        Entity About(Guid creator)
        {
            var row = Holder(creator, creator);
            row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
            return row.Sealed();
        }

        var (holder, query) = await FindAsync(About(App), App);

        holder!.RightId.Should().Be(right);
        query!.ColumnSet.Columns.Should().Contain(EngineEventColumns.EngineRight);
        (await FindAsync(About(Person), App)).Holder!.RightId.Should().BeNull();
        (await FindAsync(Holder(App, App), App)).Holder!.RightId.Should().BeNull();
    }

    [Fact(DisplayName = "405a must-fire: a holder a person wrote is not verified")]
    public async Task APersonWrittenHolder_IsNotVerified() =>
        (await FindAsync(Holder(Person, Person), App)).Holder!.Verified.Should().BeFalse();

    [Fact(DisplayName = "405a ruling on modifiedby (must not fire): an engine holder a person later edited (a moved due date) is still verified, and not resumable")]
    public async Task APersonEditedEngineHolder_IsVerified_ButNotResumable()
    {
        var row = Holder(App, Person);
        row[RunRecorder.ModifiedOnBehalfByColumn] = new EntityReference("systemuser", Person);

        var holder = (await FindAsync(row, App)).Holder!;

        holder.Verified.Should().BeTrue("the creator is the engine; a person's later edit is legitimate");
        holder.Resumable.Should().BeFalse("it is AlreadyApplied: never resumed, its id never reused, its content never read");
    }

    [Theory(DisplayName = "405a must-fire: a holder created by a person, created on someone's behalf, not of Engine origin, or read with no known application identity is not verified (nor resumable)")]
    [InlineData("createdByPerson")]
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

        var holder = (await FindAsync(row, app)).Holder!;
        holder.Verified.Should().BeFalse();
        holder.Resumable.Should().BeFalse();
    }

    [Theory(DisplayName = "405h must-fire: a holder whose stamps do not match its seal, or that has none, is not verified, not resumable and names no right; its claim is not released")]
    [InlineData("changed")]
    [InlineData("no seal")]
    public async Task AHolderThatDoesNotMatchItsSeal_IsNotVerified(string how)
    {
        var row = Holder(App, App);
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
        if (how == "no seal")
            row.Attributes.Remove(EngineEventColumns.EngineSeal);

        var (holder, query) = await FindAsync(row, App);

        (holder!.Verified, holder.Resumable, holder.RightId).Should().Be((false, false, null));
        query!.ColumnSet.Columns.Should().Contain(EngineRowSeal.ReadColumns);

        // The run that wrote the row cannot release it either: no delete is asked of the strict store.
        var run = Guid.Parse(row.GetAttributeValue<string>(EngineEventColumns.RunId));
        (await Creator(row, App).ReleaseClaimAsync(new EngineRunRoute(EngineRunKind.Evaluation, run), row.Id, Key, CancellationToken.None)).Should().BeFalse();
    }

    [Fact(DisplayName = "405a ruling on modifiedby: run rows keep the full check (RunRecorder.IntegrityOf is unchanged: a person's edit is ForeignModified)")]
    public void RunRows_KeepTheFullCheck()
    {
        RunRecorder.IntegrityOf(Holder(App, Person), App).Should().Be(RunIntegrity.ForeignModified);
        RunRecorder.IntegrityOf(Holder(App, App), App).Should().Be(RunIntegrity.Intact);
        RunRecorder.CreatedByApp(Holder(App, Person), App).Should().BeTrue();
        RunRecorder.CreatedByApp(Holder(Person, App), App).Should().BeFalse();
    }
}
