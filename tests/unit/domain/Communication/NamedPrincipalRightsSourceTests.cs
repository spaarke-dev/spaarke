using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Access;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 156c (uac-r2 ruling Q1): the named-principal form of the Write-on-C rule's rights source. (b)/(c):
/// only an enabled internal person gets a source — an empty id, a missing, disabled, non-person or external user and a read fault get
/// none, and no rights question is asked. (d): the same rights matrix through the token form and the named-principal form decides
/// alike, for Write on the document, Write on C and AppendTo on the target. Doubles: the probe and the app-only reader (module
/// boundaries).
/// </summary>
public class NamedPrincipalRightsSourceTests
{
    private const string Token = "caller-token";
    private static readonly Guid Person = Guid.Parse("15615615-0000-4000-8000-0000000000a1");
    private static readonly Guid Document = Guid.Parse("15615615-0000-4000-8000-0000000000d1");
    private static readonly Guid C = Guid.Parse("15615615-0000-4000-8000-0000000000c1");
    private static readonly Guid Target = Guid.Parse("15615615-0000-4000-8000-0000000000e1");

    /// <summary>(rights held; expected decision) for each question the delegated re-file asks of its principal.</summary>
    public static TheoryData<string, Guid, AccessRights, AccessRights, bool> Matrix
    {
        get
        {
            var data = new TheoryData<string, Guid, AccessRights, AccessRights, bool>();
            foreach (var (set, id, required) in new[]
                     {
                         ("sprk_documents", Document, AccessRights.Write),
                         ("sprk_communications", C, AccessRights.Write),
                         ("sprk_matters", Target, AccessRights.AppendTo),
                     })
            {
                data.Add(set, id, required, required, true);
                data.Add(set, id, required, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo, true);
                data.Add(set, id, required, AccessRights.Read, false);
                data.Add(set, id, required, AccessRights.None, false);
                data.Add(set, id, required, AccessRights.Read | (required == AccessRights.Write ? AccessRights.AppendTo : AccessRights.Write), false);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task SameRightsMatrix_TokenAndNamedPrincipal_DecideAlike(
        string entitySet, Guid recordId, AccessRights required, AccessRights held, bool expected)
    {
        var probe = Probe(held);
        var token = new CallerTokenRightsSource(() => probe.Object, Token);
        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            Users(User()).Object, () => probe.Object, Person, NullLogger.Instance, CancellationToken.None);
        named.Should().NotBeNull();

        var byToken = await CommunicationWriteRule.HoldsAsync(token, entitySet, recordId, required, CancellationToken.None);
        var byName = await CommunicationWriteRule.HoldsAsync(named!, entitySet, recordId, required, CancellationToken.None);

        byToken.Should().Be(expected);
        byName.Should().Be(byToken);
        probe.Verify(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(Person, entitySet, recordId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WriteOnC_NamedPrincipalUnknownAnswer_IsDenied()
    {
        var probe = Probe(null);
        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            Users(User()).Object, () => probe.Object, Person, NullLogger.Instance, CancellationToken.None);

        (await CommunicationWriteRule.MayWriteCommunicationAsync(named!, C, CancellationToken.None)).Should().BeFalse();
    }

    public static TheoryData<string, Entity?> Refused => new()
    {
        { "disabled", User(disabled: true) },
        { "disabled unreadable", User(disabled: null) },
        { "external", User(external: true) },
        { "application user", User(applicationId: Guid.NewGuid()) },
        { "non-interactive", User(accessMode: 4) },
        { "not there", null },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task PrincipalCheck_RefusesAnythingButAnEnabledInternalPerson_AndAsksNoRights(string why, Entity? user)
    {
        var resolved = 0;
        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            Users(user).Object, () => { resolved++; return Probe(AccessRights.Write).Object; }, Person, NullLogger.Instance,
            CancellationToken.None);

        named.Should().BeNull(why);
        resolved.Should().Be(0);
    }

    [Fact]
    public async Task PrincipalCheck_EmptyId_IsRefused_WithoutReadingAnything()
    {
        var users = Users(User());

        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            users.Object, () => Probe(AccessRights.Write).Object, Guid.Empty, NullLogger.Instance, CancellationToken.None);

        named.Should().BeNull();
        users.Verify(u => u.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PrincipalCheck_ReadFault_IsRefused()
    {
        var users = new Mock<IGenericEntityService>(MockBehavior.Strict);
        users.Setup(u => u.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));

        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            users.Object, () => Probe(AccessRights.Write).Object, Person, NullLogger.Instance, CancellationToken.None);

        named.Should().BeNull();
    }

    [Fact]
    public async Task PrincipalCheck_NoAppOnlyReader_IsRefused()
    {
        (await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            null, () => Probe(AccessRights.Write).Object, Person, NullLogger.Instance, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task PrincipalCheck_BlankExternalFlag_IsInternal()
    {
        var named = await NamedPrincipalRightsSource.ForEligiblePrincipalAsync(
            Users(User(external: null)).Object, () => Probe(AccessRights.Write).Object, Person, NullLogger.Instance,
            CancellationToken.None);

        named.Should().NotBeNull();
        named!.PrincipalSystemUserId.Should().Be(Person);
    }

    private static Entity User(bool? disabled = false, bool? external = false, Guid? applicationId = null, int accessMode = 0)
    {
        var user = new Entity("systemuser", Person);
        if (disabled is not null)
            user["isdisabled"] = disabled.Value;
        if (external is not null)
            user["sprk_isexternal"] = external.Value;
        if (applicationId is not null)
            user["applicationid"] = applicationId.Value;
        user["accessmode"] = new OptionSetValue(accessMode);
        return user;
    }

    private static Mock<IGenericEntityService> Users(Entity? user)
    {
        var users = new Mock<IGenericEntityService>(MockBehavior.Strict);
        users.Setup(u => u.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(user is null ? [] : [user]));
        return users;
    }

    private static Mock<CallerRecordAccessProbe> Probe(AccessRights? rights)
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights ?? AccessRights.None);
        probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);
        return probe;
    }
}
