// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ExternalAccess/**`
//   - Justification: spaarke-rules-engine-r1 task 502 — an open docket candidate follows when its right moves into a secure family: its row is
//     an sprk_event like any other, and the pass over what is filed under the right leaves out no event type. The real reconciler over task 148's world.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

public class CandidateRowProtectionTests
{
    private const int CollaborateMask = 1 | 2 | 4 | 16;

    private static readonly Guid Family = Guid.Parse("50200000-0000-4000-8000-000000000a01");
    private static readonly Guid Right = Guid.Parse("50200000-0000-4000-8000-000000000a02");
    private static readonly Guid Candidate = Guid.Parse("50200000-0000-4000-8000-000000000a03");
    private static readonly Guid Sharee = Guid.Parse("50200000-0000-4000-8000-000000000a04");

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly FakeRecordShareTable _shares = new();

    [Theory(DisplayName = "502 must fire: an open candidate row goes to the secure team with its right, and gets the family's shares")]
    [InlineData(true)]
    [InlineData(false)] // the row reaches the family through its right only
    public async Task AnOpenCandidate_FollowsItsRight_IntoASecureFamily(bool hasFamilyStamp)
    {
        object general = new EntityReference("team", SecureChildShareWorld.GeneralTeam);
        _world.SecureRoot("sprk_ipfamily", Family);
        _world.Add("sprk_ipright", Right, ("owningteam", new EntityReference("team", SecureChildShareWorld.SecureTeam)), ("sprk_familyid", new EntityReference("sprk_ipfamily", Family)), ("versionnumber", 1L));
        _world.Add("sprk_event", Candidate, ("owningteam", general), ("sprk_regardingipright", new EntityReference("sprk_ipright", Right)),
            ("sprk_eventtypecode", DocketCandidate.TypeCode), ("versionnumber", 1L));
        if (hasFamilyStamp)
            _world.Set("sprk_event", Candidate, "sprk_regardingipfamily", new EntityReference("sprk_ipfamily", Family));
        _shares.Seed("sprk_ipfamily", Family, DataversePrincipalRef.User(Sharee), CollaborateMask);

        var report = await SecureChildShareWorld.ReconcilerOver(() => _world, _shares, new SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi(() => _world))
            .AfterRefileAsync("sprk_ipright", Right, () => Task.FromResult(false), CancellationToken.None);

        report.Should().NotBeNull();
        report!.Status.Should().Be(SecureChildReconcileStatus.Completed, report.Detail);
        _world.OwnerOf("sprk_event", Candidate).Should().Be(DataversePrincipalRef.Team(SecureChildShareWorld.SecureTeam));
        _shares.MaskOf("sprk_event", Candidate, DataversePrincipalRef.User(Sharee)).Should().Be(CollaborateMask);
    }
}
