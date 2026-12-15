using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// #4311 with #4331: the refresh a thread join runs after it re-files a message decides the message with its own narrowing, as
/// every other re-file writer does. A message a user set Restricted by hand keeps it when it joins a Standard matter's thread.
/// (master's refresh before #4311 wrote the parents' Standard over it.) Same world as the #4331 tests
/// (<c>SecureChildOwnershipAiToolTests.ThreadJoinAccessPermission.cs</c>), with the record column on communications.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    [Fact(DisplayName = "#4311/#4331 must not loosen: a message set Restricted by hand JOINING a Standard matter's thread stays Restricted, recorded as its own")]
    public async Task ThreadJoin_AMessageNarrowedByHand_IntoAStandardMattersThread_StaysRestricted_4311()
    {
        AStandardMessage_AndAThreadOfAMatterAt(StandardLevel);
        ShareWorld.CommunicationsHaveAccessRecordColumn = true;
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessPermissionColumn, new OptionSetValue(RestrictedLevel));
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{OrdinaryMatter:D}"], false, StandardLevel, false, RestrictedLevel).Serialize());

        var assignment = await JoiningResolver(StepScopesWithTheAncestorServices()).ResolveAndAssignAsync(JoinRequest(), CancellationToken.None);

        assignment.Should().Be(ThreadAssignment.Anchored(JoinedThread, "sprk_matter", LeveledMatter), "the join landed");
        JoiningMessageAccessPermission().Should().Be(RestrictedLevel, "a re-file never lowers a message's own narrowing");
        var (record, _) = AccessInheritance.Parse(ShareWorld.ValueOf<string>("sprk_communication", JoiningMessage, AccessInheritance.Column));
        record!.OwnPermission.Should().Be(RestrictedLevel);
        record.Parents.Should().Contain($"sprk_communicationthread:{JoinedThread:D}", "the refresh ran: the record names the joined thread now");
    }
}
