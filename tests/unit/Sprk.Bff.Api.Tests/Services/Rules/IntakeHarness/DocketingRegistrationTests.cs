using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>spaarke-rules-engine-r1 task 511: the docketing harness as it is registered, and over the real check of the rights.</summary>
public sealed class DocketingRegistrationTests
{
    private static readonly Guid Above = Guid.Parse("51100000-0000-4000-8000-0000000000f1");

    private static OrdinaryRightCheck Check(OdpWorld rights) => new(
        rights.Rows.Mock.Object,
        new SecureChildShareSynchronizer(
            rights.Rows.Mock.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            SecureChildShareWorld.Configuration(), NullLogger<SecureChildShareSynchronizer>.Instance),
        NullLogger.Instance);

    private static Entity Family(bool isSecure, int? level)
    {
        var row = new Entity("sprk_ipfamily", Above) { ["sprk_issecure"] = isSecure, ["owningteam"] = new EntityReference("team", isSecure ? SecureTeam : OrdinaryTeam) };
        if (level is { } value)
            row[InheritedAccessPermission.Column] = new OptionSetValue(value);
        return row;
    }

    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("secure itself", false)]
    [InlineData("in a secure family", false)]
    [InlineData("in an ordinary family", true)]
    [InlineData("in a restricted family", false)]
    public async Task ARight_IsUsed_WhenTheRealCheckFindsItOrdinary(string right, bool isFiled)
    {
        using var rights = new OdpWorld();
        var row = rights.Rights[0];
        switch (right)
        {
            case "secure itself":
                row["sprk_issecure"] = true;
                break;
            case not "ordinary":
                row["sprk_familyid"] = new EntityReference("sprk_ipfamily", Above);
                rights.Parents.Add(Family(right == "in a secure family", right == "in a restricted family" ? InheritedAccessPermission.Restricted : null));
                break;
        }

        var world = World(rights);

        var result = await world.RunAsync();

        world.Store.All.Count.Should().Be(isFiled ? 1 : 0);
        result.UnplacedItems.Should().Equal(isFiled ? [] : [new IntakeUnplacedItem(1, IntakeUnplacedReasons.RightNotFound)]);
    }

    [Fact]
    public async Task ASecureSetupThatCannotBeTold_Throws_AndIsNeverRightNotFound()
    {
        using var rights = new OdpWorld();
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
    [InlineData("figures.xlsx", false)]
    [InlineData("letter", false)]
    [InlineData(null, false)]
    public void ALetter_IsAFileTheTextReaderReads(string? file, bool isReviewable)
    {
        IntakeSubjectClassifier.IsReviewableFileName(DocketingIntakeHarness.HarnessKey, file).Should().Be(isReviewable);
        if (isReviewable)
            new DocumentIntelligenceOptions().IsFileTypeSupported(Path.GetExtension(file!)).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public async Task TheModuleMakesTheHarness_AndTheSettingDecidesWhetherItReads(string? setting, bool reads)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Rules:DocketCandidates:Enabled"] = setting }).Build());
        services.AddRulesModule();
        services.AddSingleton(new Mock<IGenericEntityService>().Object);
        services.AddSingleton(new Mock<IRecordOwnershipResolver>().Object);
        foreach (var type in new[] { typeof(IntakeContentTextReader), typeof(IntakeFilingQuestion), typeof(IpRightNumberMatcher), typeof(SecureChildShareSynchronizer),
            typeof(RecordCreationService), typeof(JobSubmissionService), typeof(ContactUserRepresentation), typeof(OutboxService), typeof(SignalRDeliveryService) })
            services.AddSingleton(type, RuntimeHelpers.GetUninitializedObject(type));
        services.AddSingleton(new Mock<ISystemUserIdentityResolver>().Object);
        services.AddSingleton(new Mock<IScheduledJobLease>().Object);
        services.AddSingleton(new IntakeEngineStaging(new InMemoryBlobGateway(), "staging", NullLogger<IntakeEngineStaging>.Instance));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var harness = scope.ServiceProvider.GetRequiredService<DocketingIntakeHarness>();
        var noDocument = DocketingWorld.Request() with { Content = [] };
        var outcome = await harness.RunStepAsync(harness.Steps[0], noDocument, new Dictionary<string, IntakeHarnessResultReference>(), CancellationToken.None);

        outcome.HoldCode.Should().Be(reads ? IntakeRunCodes.ContentInvalid : DocketingReasons.CandidatesOff);
    }
}
