using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>What <see cref="FiledAccessLevel"/> reports beside the level does not change the email door's own answer: the door asks about a document's
/// request itself, and the container rules have judged that request's pair first.</summary>
public sealed class IntakeMailboxStepFiledLevelTests
{
    [Theory(DisplayName = "A document of a request whose pair repeats its contact: the door's answer follows the levels only")]
    [InlineData(null, true)]
    [InlineData(InheritedAccessPermission.Restricted, false)]
    public async Task ADocumentOfARequest(int? requestLevel, bool isOrdinary)
    {
        var world = new World();
        var contact = Guid.NewGuid();
        world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_accesspermission", requestLevel is { } level ? new OptionSetValue(level) : null);
        world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_regardingcontact", new EntityReference("contact", contact));
        world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_regardingrecordid", contact.ToString("D"));
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_relatedservicerequest",
            new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId));

        (await Door(world).MayBeAcceptedAsync(World.Email, [World.FirstDocument], CancellationToken.None)).Should().Be(isOrdinary);

        // The two reports are really there in this world: the test would prove nothing without them.
        (await FiledAccessLevel.ReadAsync(world.Dataverse.Object, Columns, (IntakeRunStore.DocumentEntity, World.FirstDocument), CancellationToken.None))
            .Should().BeOfType<FiledAccessLevel.Answer.Told>().Which.RequestsNotRead.Should().Equal(IntakeRunTestBed.RequestId);
        if (isOrdinary)
            (await FiledAccessLevel.ReadAsync(world.Dataverse.Object, Columns, (IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId), CancellationToken.None))
                .Should().BeOfType<FiledAccessLevel.Answer.Told>().Which.HasUntypedPair.Should().BeTrue();
    }

    /// <summary>The columns of the shared world, and the lookups to a service request, which it leaves out.</summary>
    private static async Task<IReadOnlySet<string>> Columns(string table, CancellationToken ct) =>
        new HashSet<string>(await SecureChildShareWorld.ColumnProbe()(table, ct), StringComparer.OrdinalIgnoreCase)
        {
            "sprk_relatedservicerequest", "sprk_regardingservicerequest", "sprk_regardingrecordid", "sprk_regardingrecordtype",
        };

    private static IntakeMailboxStep Door(World world)
    {
        var logs = world.Intake.Bed.Logs;
        var records = new RecordContainerResolver(world.Intake.Registry.Object, world.Dataverse.Object, logs.CreateLogger<RecordContainerResolver>());
        return new IntakeMailboxStep(
            world.Intake.Service(), world.Dataverse.Object,
            new CommunicationContainerResolver(records, world.Intake.Registry.Object, logs.CreateLogger<CommunicationContainerResolver>()),
            records, Columns, world.Intake.Bed.Options, world.Intake.Bed.Time, logs.CreateLogger<IntakeMailboxStep>());
    }
}
