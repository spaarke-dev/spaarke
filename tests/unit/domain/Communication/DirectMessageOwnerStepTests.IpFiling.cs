using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarke-ip-module-r1 (uac-r2 2026-12-25, rule 6): a Message filed under an IP family or an IP right is filed. It never goes to the
/// Direct message owner team, it is never routed as a Direct send, and its owner is decided from that record. A reply that takes its
/// records from such a Message is refused before the send, until the send can address the two tables (#4023):
/// <c>CommunicationRecordAuthorizationFilter</c>, tested in <c>CommunicationRecordAuthorizationContractTests</c>. Taking the filing off
/// makes it an unfiled Message again, as with every other record.
/// </summary>
public partial class DirectMessageOwnerStepTests
{
    [Theory]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    public async Task AMessageFiledUnderAnIpFamilyOrRight_InADirectTypeThread_KeepsItsOwner(string column, string table)
    {
        var row = DirectMessage();
        row[column] = new EntityReference(table, Guid.NewGuid());
        Store(row);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull("a filed Message is never the Direct team's");
        _log.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    public void AMessageFiledUnderAnIpFamilyOrRight_FollowsTheFilingRule(string column, string table)
    {
        var row = DirectMessage();
        var record = new EntityReference(table, Guid.NewGuid());
        row[column] = record;

        RecordOwnershipContext.ParentsOf(row).Should().ContainSingle(p => p.EntityLogicalName == table && p.RecordId == record.Id);
        DirectMessageRecipient.CarriesATypedRegarding(row).Should().BeTrue();
        CommunicationService.IsUnfiledMessageSend(MessageSend(), row).Should().BeFalse("its owner is decided from the record");
        CommunicationService.IsOutboundDirectSend(MessageSend(), row).Should().BeFalse("it is routed to no pair's Direct thread");

        row[column] = null;
        CommunicationService.IsUnfiledMessageSend(MessageSend(), row).Should().BeTrue("the control: the same Message under no record");
    }

    [Theory]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    public async Task TakingTheIpFilingOff_ReturnsTheMessageToTheDirectTeam_AndNotBefore(string column, string table)
    {
        var filed = DirectMessage();
        filed[column] = new EntityReference(table, Guid.NewGuid());
        filed["ownerid"] = new EntityReference("team", RecordTeam);
        filed["owningteam"] = new EntityReference("team", RecordTeam);

        var untouched = DirectMessageOwnerStep.RowAfterChange(
            filed, new Dictionary<string, EntityReference?> { ["sprk_regardingmatter"] = null }, new Dictionary<string, EntityReference>(), ThreadId);
        var taken = DirectMessageOwnerStep.RowAfterChange(
            filed, new Dictionary<string, EntityReference?> { [column] = null }, new Dictionary<string, EntityReference>(), ThreadId);

        (await Decide(Resolved(), untouched, unfile: false)).Verdict.Should().Be(DirectUnfileVerdict.KeepOwner, "it is still filed");
        (await Decide(Resolved(), taken, unfile: false)).Verdict.Should().Be(DirectUnfileVerdict.ToDirectTeam);
    }

    private static SendCommunicationRequest MessageSend() =>
        new() { To = [], Subject = "x", Body = "x", CommunicationType = CommunicationType.Message };
}
