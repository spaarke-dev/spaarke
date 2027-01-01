using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>spaarke-rules-engine-r1 task 511: the docketing harness as it is registered, and over the real check of the rights.</summary>
public sealed class DocketingRegistrationTests
{
    private static readonly Guid Above = Guid.Parse("51100000-0000-4000-8000-0000000000f1");
    private static readonly Guid OwnFamily = Guid.Parse("51100000-0000-4000-8000-0000000000f2");

    /// <summary>Rights that are filed under an ordinary family of their own, as every ordinary right is.</summary>
    private static OdpWorld FiledRights()
    {
        var rights = new OdpWorld();
        rights.Rights[0]["sprk_familyid"] = new EntityReference("sprk_ipfamily", OwnFamily);
        rights.Parents.Add(Parent("sprk_ipfamily", isSecure: false, level: null, OwnFamily));
        return rights;
    }

    private static OrdinaryRightCheck Check(OdpWorld rights) => new(
        rights.Rows.Mock.Object,
        new SecureChildShareSynchronizer(
            rights.Rows.Mock.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            SecureChildShareWorld.Configuration(), NullLogger<SecureChildShareSynchronizer>.Instance),
        NullLogger.Instance);

    private static Entity Parent(string table, bool isSecure, int? level, Guid? id = null)
    {
        var row = new Entity(table, id ?? Above) { ["sprk_issecure"] = isSecure, ["owningteam"] = new EntityReference("team", isSecure ? SecureTeam : OrdinaryTeam) };
        if (level is { } value)
            row[InheritedAccessPermission.Column] = new OptionSetValue(value);
        if (table == "sprk_ipright")
            row["sprk_familyid"] = new EntityReference("sprk_ipfamily", OwnFamily);
        return row;
    }

    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("secure itself", false)]
    [InlineData("without a family", false)]
    [InlineData("in a secure family", false)]
    [InlineData("in an ordinary family", true)]
    [InlineData("in a restricted family", false)]
    [InlineData("below a secure right", false)]
    [InlineData("below a restricted right", false)]
    [InlineData("below an ordinary right", true)]
    public async Task ARight_IsUsed_WhenTheRealCheckFindsItOrdinary(string right, bool isFiled)
    {
        using var rights = FiledRights();
        var row = rights.Rights[0];
        switch (right)
        {
            case "secure itself":
                row["sprk_issecure"] = true;
                break;
            case "without a family":
                row.Attributes.Remove("sprk_familyid");
                break;
            case not "ordinary":
                var (column, table) = right.StartsWith("in ", StringComparison.Ordinal) ? ("sprk_familyid", "sprk_ipfamily") : ("sprk_parentrightid", "sprk_ipright");
                row[column] = new EntityReference(table, Above);
                rights.Parents.Add(Parent(table, right.Contains("secure"), right.Contains("restricted") ? InheritedAccessPermission.Restricted : null));
                break;
        }

        var world = World(rights);

        var result = await world.RunAsync();

        world.Store.All.Count.Should().Be(isFiled ? 1 : 0);
        result.UnplacedItems.Should().Equal(isFiled ? [] : [new IntakeUnplacedItem(1, IntakeUnplacedReasons.RightNotFound)]);
    }

    [Fact]
    public async Task ACitedMatter_DoesNotDecideWhetherARightIsUsed_ByDecision()
    {
        using var rights = FiledRights();
        rights.Rights[0]["sprk_matterid"] = new EntityReference("sprk_matter", Above);
        rights.Parents.Add(Parent("sprk_matter", isSecure: true, level: null));
        var world = World(rights);

        await world.RunAsync();

        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task ASecureSetupThatCannotBeTold_Throws_AndIsNeverRightNotFound()
    {
        using var rights = FiledRights();
        var world = World(rights);
        var match = await world.RunMatchAsync();
        rights.SecureTeams.Clear();

        (await Check(rights).SecureTeamAsync(CancellationToken.None)).IsUnknown.Should().BeTrue("the match step is held on it");
        var atMatch = async () => await world.RunMatchAsync();
        var atPersist = async () => await world.PersistAsync(match);
        foreach (var step in new Func<Task>[] { atMatch, atPersist })
            await step.Should().ThrowAsync<InvalidOperationException>();
        world.Store.All.Should().BeEmpty();
    }

    /// <summary>A whole run of a docketing request with two documents, through the real run handler and the committed request type.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunOfTwoDocuments_AsksEachOnItsOwn_AndADeletedOneDoesNotStopTheOther(bool isFirstDeleted)
    {
        var second = Guid.Parse("51100000-0000-4000-8000-0000000000d2");
        var world = new DocketingWorld("Document Code: CTNF\nMail Date: December 1, 2026\nUS Application No. 99/000,001");
        world.Add(app: "99000001", id: Right);
        var asked = new List<Guid>();
        world.FilingQuestion = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult(world.Filing);
        };
        if (isFirstDeleted)
            world.Deleted.Add(IntakeRunTestBed.DocumentId);

        var bed = new IntakeRunTestBed(requestType: 100000004);
        bed.SeedDocument(second);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, second]);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, second);
        var routing = new Mock<IConsumerRoutingService>();
        routing.Setup(r => r.ResolveBindingAsync(ConsumerTypes.IntakeHarness, DocketingIntakeHarness.HarnessKey, It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding { BindingId = Guid.NewGuid(), ConsumerType = ConsumerTypes.IntakeHarness, ConsumerCode = DocketingIntakeHarness.HarnessKey });
        var handler = new IntakeRunJobHandler(
            bed.Store, new IntakeHarnessRegistry([world.Harness()], routing.Object, NullLogger<IntakeHarnessRegistry>.Instance),
            bed.CreateClassifier(), [bed.Door], bed.Options, bed.Signals.Object, bed.Time, NullLogger<IntakeRunJobHandler>.Instance);

        var outcome = await handler.ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(0, "docketing calls no AI");
        asked.Distinct().Should().Equal(isFirstDeleted ? [second] : [IntakeRunTestBed.DocumentId, second]);
        world.Store.All.Should().ContainSingle("both letters are about one event").Which.Sources.Should().HaveCount(isFirstDeleted ? 1 : 2);
        var outputs = bed.Run(runId).State.Outputs!;
        if (isFirstDeleted)
            outputs.UnplacedCounts.Should().Equal(1, 0);
        else
            outputs.UnplacedCounts.Should().BeNull();
    }

    private static DocketingWorld World(OdpWorld rights)
    {
        var world = new DocketingWorld("Document Code: CTNF\nMail Date: December 1, 2026\nUS Application No. 99/000,001") { RightCheck = Check(rights).OrdinaryAsync };
        world.Add(app: "99000001", id: Right);
        return world;
    }

    [Fact]
    public void TheRequestType_IsTheHarness_AndHasNoClassifier()
    {
        IntakeRunJobHandler.RequestTypeTokens[100000004].Should().Be(DocketingIntakeHarness.HarnessKey);
        IntakeSubjectClassifier.SubDomainOf(DocketingIntakeHarness.HarnessKey).Should().BeNull();
    }

    [Theory]
    [InlineData("letter.PDF", true)]
    [InlineData("letter.docx", true)]
    [InlineData("letter.doc", true)]
    [InlineData("letter.txt", true)]
    [InlineData("letter.html", true)]
    [InlineData("report.eml", true)]
    [InlineData("report.msg", true)]
    [InlineData("logo.png", false)]
    [InlineData("logo.JPG", false)]
    [InlineData("logo.jpeg", false)]
    [InlineData("logo.gif", false)]
    [InlineData("logo.bmp", false)]
    [InlineData("logo.webp", false)]
    [InlineData("scan.tiff", true)]
    [InlineData("scan.tif", true)]
    [InlineData("letter.rtf", true)]
    [InlineData("figures.xlsx", true)]
    [InlineData("letters.zip", true)]
    [InlineData("letter", true)]
    [InlineData(null, true)]
    public void EveryFile_MayBeALetter_ExceptASignaturePicture(string? file, bool isReviewable) =>
        IntakeSubjectClassifier.IsReviewableFileName(DocketingIntakeHarness.HarnessKey, file).Should().Be(isReviewable);

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public async Task TheModuleMakesTheHarness_AndTheSettingDecidesWhetherItReads(string? setting, bool reads)
    {
        using var provider = Provider(setting, new Mock<IGenericEntityService>());
        using var scope = provider.CreateScope();

        var harness = scope.ServiceProvider.GetRequiredService<DocketingIntakeHarness>();
        var noDocument = DocketingWorld.Request() with { Content = [] };
        var outcome = await harness.RunStepAsync(harness.Steps[0], noDocument, new Dictionary<string, IntakeHarnessResultReference>(), CancellationToken.None);

        outcome.HoldCode.Should().Be(reads ? IntakeRunCodes.ContentInvalid : DocketingReasons.CandidatesOff);
    }

    /// <summary>The real questions behind the registered harness: a document that is filed as ordinary, in an environment with Secure Records.</summary>
    [Fact]
    public async Task TheModulesHarness_IsHeld_WhenTheSecureSetupCannotBeTold()
    {
        using var provider = Provider("true", Environment(hasSecureTeam: false));
        using var scope = provider.CreateScope();
        var harness = scope.ServiceProvider.GetRequiredService<DocketingIntakeHarness>();

        var outcome = await harness.RunStepAsync(
            harness.Steps[0], DocketingWorld.Request(), new Dictionary<string, IntakeHarnessResultReference>(), CancellationToken.None);

        outcome.HoldCode.Should().Be(DocketingReasons.SecureSetupUnknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheModulesAccess_Throws_WhenWhatProtectsARightCannotBeRead(bool isMasked)
    {
        var entities = Environment(hasSecureTeam: true);
        if (isMasked)
            DocketingWorld.SetUpProtection(entities, ("sprk_ipright", "sprk_parentrightid", new ColumnMetadata("sprk_parentrightid", "Lookup", true, true, null)));
        using var provider = Provider("true", entities);
        using var scope = provider.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<DocketingAccess>();

        var asked = async () => await access.OfDocumentAsync(DocketingWorld.DocumentId, CancellationToken.None);

        if (isMasked)
            await asked.Should().ThrowAsync<InvalidOperationException>().WithMessage("*what protects*");
        else
            await asked.Should().NotThrowAsync();
    }

    [Fact]
    public void TheHarnessesOfTheApplication_AreNdaAndDocketing()
    {
        var harnesses = ContractEngineRegistrationTests.ProductionServices().Where(d => d.ServiceType == typeof(IIntakeHarness)).ToList();

        harnesses.Should().HaveCount(2);
        harnesses.Should().ContainSingle(d => d.ImplementationType == typeof(NdaIntakeHarness));
        var docketing = (DocketingIntakeHarness)RuntimeHelpers.GetUninitializedObject(typeof(DocketingIntakeHarness));
        using var provider = new ServiceCollection().AddSingleton(docketing).BuildServiceProvider();
        harnesses.Single(d => d.ImplementationFactory is not null).ImplementationFactory!(provider).Should().BeSameAs(docketing);
    }

    private static Mock<IGenericEntityService> Environment(bool hasSecureTeam)
    {
        var entities = new Mock<IGenericEntityService>().WithUnsecuredFilingColumns();
        entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id));
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => query.EntityName switch
            {
                "businessunit" => new EntityCollection([new Entity("businessunit", SecureUnit)]),
                "team" when hasSecureTeam => new EntityCollection([new Entity("team", SecureTeam)]),
                "team" => new EntityCollection(),
                _ => new EntityCollection([.. query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().Select(id => new Entity(query.EntityName, id))]),
            });
        DocketingWorld.SetUpProtection(entities);
        return entities;
    }

    private static ServiceProvider Provider(string? setting, Mock<IGenericEntityService> entities)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Rules:DocketCandidates:Enabled"] = setting }).Build());
        services.AddRulesModule();
        services.AddSingleton(entities.Object);
        var records = new RecordContainerResolver(new Mock<ISecurableEntityRegistry>().Object, entities.Object, NullLogger<RecordContainerResolver>.Instance);
        services.AddSingleton(new IntakeFilingQuestion(
            entities.Object,
            new CommunicationContainerResolver(records, new Mock<ISecurableEntityRegistry>().Object, NullLogger<CommunicationContainerResolver>.Instance),
            records, SecureChildShareWorld.ColumnProbe(), NullLogger.Instance));
        services.AddSingleton(new SecureChildShareSynchronizer(
            entities.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            SecureChildShareWorld.Configuration(), NullLogger<SecureChildShareSynchronizer>.Instance));
        services.AddSingleton(new Mock<IRecordOwnershipResolver>().Object);
        foreach (var type in new[] { typeof(IntakeContentTextReader), typeof(IpRightNumberMatcher),
            typeof(RecordCreationService), typeof(JobSubmissionService), typeof(ContactUserRepresentation), typeof(OutboxService), typeof(SignalRDeliveryService) })
            services.AddSingleton(type, RuntimeHelpers.GetUninitializedObject(type));
        services.AddSingleton(new Mock<ISystemUserIdentityResolver>().Object);
        services.AddSingleton(new Mock<IScheduledJobLease>().Object);
        services.AddSingleton(new IntakeEngineStaging(new InMemoryBlobGateway(), "staging", NullLogger<IntakeEngineStaging>.Instance));
        return services.BuildServiceProvider();
    }
}
