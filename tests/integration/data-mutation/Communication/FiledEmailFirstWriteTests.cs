// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: word-add-in-r1 task 172 — every file of one received email is written to one container, once, and its row says which.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Communication.InboundMailWorld;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>Task 172 slice 1: a received email's files, through the real job handler, processor and container resolvers.</summary>
public sealed class FiledEmailFirstWriteTests
{
    private const string RecordsContainer = "b!bu"; // InboundMailWorld's matters' business unit

    [Theory]
    [InlineData(null, 0.95, null, ArchiveDrive)]
    [InlineData("2026-12-25T00:00:00Z", 0.95, null, RecordsContainer)]
    [InlineData("2026-12-25T00:00:00Z", 0.6, null, ArchiveDrive)] // a suggested filing
    [InlineData("2026-12-26T00:00:00Z", 0.95, null, ArchiveDrive)] // the email's row is created on the 25th
    [InlineData("2026-12-25T00:00:00Z", 0.95, InheritedAccessPermission.Limited, ArchiveDrive)]
    public async Task AReceivedEmailsFiles_AllGoToOneContainer(string? since, double confidence, int? matterLevel, string container)
    {
        var world = new InboundMailWorld { MatchConfidence = confidence };
        world.Pointers.FiledEmailContainerSince = since;
        if (matterLevel is { } level)
        {
            world.Change(world.Rows[("sprk_matter", Matter)], ("sprk_accesspermission", new OptionSetValue(level)));
        }

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().HaveCount(4).And.OnlyContain(f => f.Drive == container);
        world.Documents.Should().HaveCount(4).And.OnlyContain(d => d.GetAttributeValue<string>("sprk_graphdriveid") == container);
        world.AttachmentRows.Should().OnlyContain(r => r.GetAttributeValue<string>("sprk_graphdriveid") == container);
    }

    [Fact]
    public async Task ARunThatStopped_IsFinishedInTheSameContainer_WithNoSecondFile()
    {
        var world = new InboundMailWorld { MatchConfidence = 0.95 };
        world.Pointers.FiledEmailContainerSince = "2026-12-25T00:00:00Z";
        world.EndAfter("upload", RunEnd.ProcessDies);
        await world.DeliverAsync();

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().HaveCount(4).And.OnlyContain(f => f.Drive == RecordsContainer);
        world.Documents.Should().HaveCount(4);
    }

    [Fact]
    public async Task ASecureRecordsEmail_StillGoesToItsOwnContainer()
    {
        var world = new InboundMailWorld { MatchConfidence = 0.95, Match = new EntityReference("sprk_matter", SecureMatter) };
        world.Pointers.FiledEmailContainerSince = "2026-12-25T00:00:00Z";

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().NotBeEmpty().And.OnlyContain(f => f.Drive == SecureDrive);
    }
}
