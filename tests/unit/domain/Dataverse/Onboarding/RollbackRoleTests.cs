using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Onboarding;

/// <summary>Whether a user holds the rollback role (spaarke-data-onboarding-r1 task 042): read to the end, by the root role's name too, and an
/// answer that is not whole is no "no".</summary>
public class RollbackRoleTests
{
    private static readonly Guid User = Guid.Parse("04200000-0000-4000-8000-0000000000d1");
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly List<(string Table, int Page)> _asked = [];

    /// <summary>The pages of each table; a missing cookie is given by <paramref name="hasCookie"/>.</summary>
    private Task<bool> AskAsync(Dictionary<string, Entity[][]> pages, bool hasCookie = true)
    {
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                _asked.Add((query.EntityName, query.PageInfo.PageNumber));
                var all = pages.GetValueOrDefault(query.EntityName) ?? [[]];
                var page = query.PageInfo.PageNumber;
                var isMore = page < all.Length;
                return new EntityCollection(all[page - 1].ToList()) { MoreRecords = isMore, PagingCookie = isMore && hasCookie ? $"cookie {page}" : null };
            });
        return RollbackRole.IsHeldAsync(_entities.Object, User, CancellationToken.None);
    }

    private static Entity Link(string table, string column, Guid? id) => new(table, Guid.NewGuid()) { [column] = id };

    private static Entity Role(Guid id, string? name, string? root = null)
    {
        var role = new Entity("role", id) { ["name"] = name };
        if (root is not null)
        {
            role["parentrootroleid"] = new EntityReference("role", Guid.NewGuid()) { Name = root };
        }

        return role;
    }

    [Theory]
    [InlineData("Spaarke Onboarding Rollback", null, true)]
    [InlineData("SPAARKE onboarding ROLLBACK", null, true)]
    [InlineData("A copy with another name", "spaarke onboarding rollback", true)]
    [InlineData("Spaarke Onboarding Migration", "Spaarke Onboarding Migration", false)]
    [InlineData("Not Spaarke Onboarding Rollback", null, false)]
    public async Task TheRoleOrItsRoot_IsToldByItsName(string name, string? root, bool expected)
    {
        var id = Guid.NewGuid();

        (await AskAsync(new() { ["systemuserroles"] = [[Link("systemuserroles", "roleid", id)]], ["role"] = [[Role(id, name, root)]] }))
            .Should().Be(expected);
    }

    [Theory]
    [InlineData("systemuserroles")]
    [InlineData("teamroles")]
    [InlineData("role")]
    public async Task ARoleOnALaterPage_IsFound(string table)
    {
        var (other, held, team) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Entity[] Links(string of, Guid id) => [Link(of, "roleid", id)];
        var isTeam = table == "teamroles";
        var pages = new Dictionary<string, Entity[][]>
        {
            ["systemuserroles"] = isTeam ? [Links("systemuserroles", other)] : [Links("systemuserroles", other), Links("systemuserroles", held)],
            ["teammembership"] = isTeam ? [[], [Link("teammembership", "teamid", team)]] : [[]],
            ["teamroles"] = [Links("teamroles", other), Links("teamroles", held)],
            ["role"] = [[Role(other, "Other")], [Role(held, RollbackRole.Name)]],
        };

        (await AskAsync(pages)).Should().BeTrue();
        _asked.Should().Contain((table, 2));
    }

    [Theory]
    [InlineData("no role at all")]
    [InlineData("a role that is not shown")]
    [InlineData("a role without a name")]
    [InlineData("a link that names no role")]
    [InlineData("a page without its cookie")]
    public async Task AnAnswerThatIsNotWhole_IsNoAnswer(string what)
    {
        var (shown, hidden) = (Guid.NewGuid(), Guid.NewGuid());
        var links = new[] { Link("systemuserroles", "roleid", shown) };
        var pages = new Dictionary<string, Entity[][]> { ["systemuserroles"] = [links], ["role"] = [[Role(shown, "Other")]] };
        switch (what)
        {
            case "no role at all": pages["systemuserroles"] = [[]]; break;
            case "a role that is not shown": pages["systemuserroles"] = [[.. links, Link("systemuserroles", "roleid", hidden)]]; break;
            case "a role without a name": pages["role"] = [[Role(shown, " ")]]; break;
            case "a link that names no role": pages["systemuserroles"] = [[.. links, Link("systemuserroles", "roleid", null)]]; break;
            default: pages["systemuserroles"] = [links, []]; break;
        }

        await ((Func<Task>)(() => AskAsync(pages, hasCookie: what != "a page without its cookie"))).Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task WithoutAUser_NothingIsAsked() =>
        await ((Func<Task>)(() => RollbackRole.IsHeldAsync(_entities.Object, Guid.Empty, CancellationToken.None))).Should().ThrowAsync<ArgumentException>();
}
