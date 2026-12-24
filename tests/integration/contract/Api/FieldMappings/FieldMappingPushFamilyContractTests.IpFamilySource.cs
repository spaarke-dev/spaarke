using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using PushHost = Sprk.Bff.Api.Tests.Api.FieldMappings.FieldMappingPushAuthorizationContractTests.PushHost;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// spaarke-ip-module-r1 - a push from an IP family into its rights through the route and the real source check: an internal user who may read the
/// family reaches its rights; everybody else gets the one 404, before anything is read. A push from a right is the same 404.
/// </summary>
public partial class FieldMappingPushFamilyContractTests
{
    /// <summary>The route over one family and its three rights (<see cref="RightsWorld"/>).</summary>
    private sealed class FamilyPushWorld : IImpersonatedCommunicationQuery, IAppOnlyCommunicationQuery, IAsyncDisposable
    {
        private PushHost _host = null!;

        /// <summary>An owner that is no isolation owner (this host configures no Secure Record team to compare a team with).</summary>
        public static EntityReference AnOwner { get; } = new("systemuser", Guid.NewGuid());

        public RightsWorld Rights { get; } = new();

        /// <summary>Every read of the family's own row, as the caller or by the application.</summary>
        public int FamilyReads { get; private set; }

        public List<(string Set, Guid Id)> Asked { get; } = [];

        public Dictionary<string, object?> Family { get; } = new() { [Column] = Given };

        /// <summary>Family columns the person's own read returns as empty (field security); the application's read returns them.</summary>
        public HashSet<string> SecuredForThePerson { get; } = [];

        public static async Task<FamilyPushWorld> StartAsync(
            string caller = CallerVerdictServices.Internal, AccessRights rights = AccessRights.Read | AccessRights.Write,
            Entity? family = null, params FieldMappingRuleEntity[] rules)
        {
            var world = new FamilyPushWorld();
            var application = world.Rights.Application;
            application.Setup(e => e.GetEntitySetNameAsync("sprk_ipfamily", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_ipfamilies");
            application.Setup(e => e.RetrieveAsync("sprk_ipfamily", FamilyId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Callback(() => world.FamilyReads++)
                .ReturnsAsync(family ?? new Entity("sprk_ipfamily", FamilyId) { ["ownerid"] = AnOwner, ["sprk_issecure"] = false });
            application.Setup(e => e.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id) { ["ownerid"] = AnOwner });
            world._host = await PushHost.StartAsync(configure: services => services
                .AddSingleton<IImpersonatedCommunicationQuery>(world)
                .AddSingleton<IAppOnlyCommunicationQuery>(world)
                .AddSingleton(application.Object)
                .AddSingleton<CallerRecordAccessProbe>(new FamilyProbe([ChildA, ChildB, ChildC]) { SourceRights = rights, SourceId = FamilyId, Asked = world.Asked })
                .AddSingleton(new RecordFamilyReader(world, new EphemeralDataProtectionProvider(), NullLogger<RecordFamilyReader>.Instance))
                .AddCallerVerdict(caller, CallerSystemUserId));
            world._host.FieldMappings
                .Setup(f => f.GetFieldMappingProfileWithRulesAsync(It.IsAny<string>(), "sprk_ipright", true, It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, string target, bool _, CancellationToken _) => new FieldMappingProfileEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "Family to right",
                    SourceEntity = source,
                    TargetEntity = target,
                    IsActive = true,
                    Rules = rules.Length > 0 ? [.. rules] : [PushHost.Rule(Column, 0, Column, 0)],
                });
            world._host.FieldMappings
                .Setup(f => f.UpdateExistingRecordFieldsAsync(
                    "sprk_ipright", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), CallerSystemUserId, It.IsAny<CancellationToken>()))
                .Callback((string _, Guid id, Dictionary<string, object?> payload, Guid? _, CancellationToken _) =>
                {
                    world._host.Writes.Add((id, payload));
                    foreach (var (column, value) in payload)
                        world.Rights.Set(id, column, value);
                })
                .Returns(Task.CompletedTask);
            return world;
        }

        public async Task<(HttpStatusCode Status, JsonNode Body)> PushAsync(object body)
        {
            var response = await new World { Host = _host, Dataverse = new ScriptedDataverse() }.PostAsync(body);
            return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
        }

        public Task<(HttpStatusCode Status, JsonNode Body)> PreviewAsync(string source = "sprk_ipfamily") =>
            PushAsync(new { sourceEntity = source, sourceRecordId = FamilyId, targetEntity = "sprk_ipright", preview = true });

        public Task<(HttpStatusCode Status, JsonNode Body)> ApplyAsync(string source = "sprk_ipfamily", bool includeAssignedTo = false) =>
            PushAsync(new { sourceEntity = source, sourceRecordId = FamilyId, targetEntity = "sprk_ipright", includeAssignedTo, childIds = new[] { ChildA, ChildB, ChildC } });

        public List<(Guid Id, Dictionary<string, object?> Payload)> Writes => _host.Writes;

        public void NothingWasReadOrWritten()
        {
            FamilyReads.Should().Be(0);
            Rights.PersonQueries.Should().BeEmpty();
            Rights.ApplicationReads.Should().BeEmpty();
            Writes.Should().BeEmpty();
            _host.FieldMappings.Verify(f => f.GetFieldMappingProfileWithRulesAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(string entitySetName, string? odataQuery, CancellationToken ct) =>
            ReadAsync(entitySetName, odataQuery, CallerSystemUserId, asThePerson: false, ct);

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct) =>
            ReadAsync(entitySetName, odataQuery, callerSystemUserId, asThePerson: true, ct);

        private Task<IReadOnlyList<Dictionary<string, JsonElement>>> ReadAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, bool asThePerson, CancellationToken ct)
        {
            switch (entitySetName)
            {
                case "sprk_ipfamilies":
                    FamilyReads++;
                    return Rows(new Dictionary<string, object?>(Family.Where(c => !asThePerson || !SecuredForThePerson.Contains(c.Key)))
                    {
                        ["sprk_ipfamilyid"] = FamilyId,
                    });
                case "EntityDefinitions(LogicalName='sprk_ipfamily')/Attributes":
                    return Rows([.. Family.Keys.Select(column => new Dictionary<string, object?>
                    {
                        ["LogicalName"] = column, ["AttributeType"] = "String", ["IsValidODataAttribute"] = true, ["IsSecured"] = SecuredForThePerson.Contains(column),
                    })]);
                case "EntityDefinitions(LogicalName='sprk_ipright')/ManyToOneRelationships":
                    return Rows(new Dictionary<string, object?>
                    {
                        ["ReferencingAttribute"] = "sprk_familyid",
                        ["ReferencedEntity"] = "sprk_ipfamily",
                        ["ReferencingEntityNavigationPropertyName"] = "sprk_FamilyId",
                    });
                case "sprk_iprights" when odataQuery!.Contains(FamilyId.ToString("D"), StringComparison.OrdinalIgnoreCase):
                    // The walk: the rights filed under the family.
                    return Rows([.. new[] { ChildA, ChildB, ChildC }.Select(id => new Dictionary<string, object?>
                    {
                        ["sprk_iprightid"] = id, ["_sprk_familyid_value"] = FamilyId, [RecordFamilyReader.NameColumnOf("sprk_ipright")!] = "Right",
                    })]);
                case var set when set.StartsWith("EntityDefinitions", StringComparison.Ordinal) && !set.Contains("sprk_ipright", StringComparison.Ordinal):
                    return Rows();
                default:
                    return Rights.QueryAsync(entitySetName, odataQuery, callerSystemUserId, ct);
            }

            static Task<IReadOnlyList<Dictionary<string, JsonElement>>> Rows(params Dictionary<string, object?>[] rows) =>
                Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(
                    rows.Select(r => r.ToDictionary(c => c.Key, c => JsonSerializer.SerializeToElement(c.Value))).ToList());
        }

        public ValueTask DisposeAsync() => _host.DisposeAsync();
    }

    [Fact]
    public async Task IpFamilySource_ThePreviewAndTheApply_ReachTheFamilysRights()
    {
        await using var world = await FamilyPushWorld.StartAsync();

        var (status, preview) = await world.PreviewAsync();

        status.Should().Be(HttpStatusCode.OK, "{0}", preview.ToJsonString());
        preview["changes"]!.AsArray().Select(c => c!["recordId"]!.GetValue<Guid>()).Should().BeEquivalentTo([ChildA, ChildB, ChildC]);
        world.Writes.Should().BeEmpty();

        var (applied, body) = await world.ApplyAsync();

        applied.Should().Be(HttpStatusCode.OK, "{0}", body.ToJsonString());
        body["updatedCount"]!.GetValue<int>().Should().Be(3);
        world.Rights[ChildB, Column].Should().Be(Given);
        world.Rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
        world.Asked.Should().Contain(("sprk_ipfamilies", FamilyId));
    }

    [Theory]
    [InlineData(CallerVerdictServices.Internal, AccessRights.None)]
    [InlineData(CallerVerdictServices.Internal, AccessRights.Write)]
    [InlineData(CallerVerdictServices.FlaggedExternal, AccessRights.Read | AccessRights.Write)]
    [InlineData(CallerVerdictServices.NoSystemUser, AccessRights.Read | AccessRights.Write)]
    [InlineData(CallerVerdictServices.LookupFailed, AccessRights.Read | AccessRights.Write)]
    [InlineData(CallerVerdictServices.FlagUnreadable, AccessRights.Read | AccessRights.Write)]
    [InlineData(CallerVerdictServices.NotRegistered, AccessRights.Read | AccessRights.Write)]
    public async Task IpFamilySource_WithoutRead_OrForACallerNotKnownToBeInternal_IsTheOne404_AndNothingIsRead(string caller, AccessRights rights)
    {
        await using var world = await FamilyPushWorld.StartAsync(caller, rights);
        await using var another = await FamilyPushWorld.StartAsync(rights: AccessRights.None);

        foreach (var push in new Func<FamilyPushWorld, Task<(HttpStatusCode Status, JsonNode Body)>>[] { w => w.PreviewAsync(), w => w.ApplyAsync(includeAssignedTo: true) })
        {
            var (status, body) = await push(world);
            var withoutRead = (await push(another)).Body;

            status.Should().Be(HttpStatusCode.NotFound);
            foreach (var answer in new[] { body, withoutRead })
            {
                foreach (var perRequest in new[] { "traceId", "correlationId" })
                    answer.AsObject().Remove(perRequest);
            }

            body.ToJsonString().Should().Be(withoutRead.ToJsonString());
        }

        world.NothingWasReadOrWritten();
    }

    [Fact]
    public async Task IpFamilySource_IncludeAssignedTo_WithoutWriteOnTheFamily_Is403_AndNothingIsWritten()
    {
        await using var world = await FamilyPushWorld.StartAsync(rights: AccessRights.Read);

        var (status, body) = await world.ApplyAsync(includeAssignedTo: true);

        status.Should().Be(HttpStatusCode.Forbidden);
        body["reasonCode"]!.GetValue<string>().Should().Be(FieldMappingEndpoints.AssignedToNeedsSourceWriteReasonCode);
        world.NothingWasReadOrWritten();
        (await world.ApplyAsync()).Status.Should().Be(HttpStatusCode.OK, "Write on the family is asked for the Assigned-To rules only");
    }

    [Theory]
    [InlineData(CreateTimeFieldMapping.MappingTypeCopy, " SPRK_FamilyValues ", null, "sprk_goodsnotes")]
    [InlineData(CreateTimeFieldMapping.MappingTypeConcat, "", "{sprk_title}{ sprk_familyvalues }", "sprk_goodsnotes")]
    [InlineData(CreateTimeFieldMapping.MappingTypeTemplate, "", "Holds {sprk_familyvalues}", "sprk_goodsnotes")]
    [InlineData(CreateTimeFieldMapping.MappingTypeCopy, Column, null, IpFamilyValues.Column)]
    public async Task IpFamilySource_ARuleThatNamesTheValueRecord_IsNeverPushed_AndIsNamed_AndTheOtherRuleIsPushed(
        int type, string source, string? expression, string target)
    {
        var named = PushHost.Rule(source, 0, target, 0);
        named.MappingType = type;
        named.Expression = expression;
        await using var world = await FamilyPushWorld.StartAsync(rules: [PushHost.Rule(Column, 0, Column, 0), named]);
        world.Family[IpFamilyValues.Column] = "1;x:0123456789abcdef";

        var (_, preview) = await world.PreviewAsync();
        var (_, applied) = await world.ApplyAsync();

        preview["changes"]!.AsArray().Select(c => c!["column"]!.GetValue<string>()).Distinct().Should().Equal(Column);
        foreach (var answer in new[] { preview, applied })
        {
            answer["skippedRuleCount"]!.GetValue<int>().Should().Be(1);
            answer["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).Should().ContainSingle(w => w.Contains($"\"{target}\""));
            answer.ToJsonString().Should().NotContain("0123456789abcdef");
        }

        world.Writes.Should().HaveCount(3).And.OnlyContain(w => w.Payload.Keys.Single() == Column);
    }

    [Fact]
    public async Task IpFamilySource_AFamilyValueThePersonCannotSee_IsInNoAnswer_AndIsWrittenOnlyWhereItMayBe()
    {
        await using var world = await FamilyPushWorld.StartAsync();
        world.SecuredForThePerson.Add(Column);
        world.Rights.Recorded(ChildB, Own, Before);

        var (_, preview) = await world.PreviewAsync();
        var (_, applied) = await world.ApplyAsync();
        world.Rights[ChildB, Column].Should().Be(Own, "it was changed on the right, and nobody confirmed");
        var (_, confirmed) = await world.PushAsync(new
        {
            sourceEntity = "sprk_ipfamily",
            sourceRecordId = FamilyId,
            targetEntity = "sprk_ipright",
            childIds = new[] { ChildB },
            confirmedOverwrites = applied["confirmItems"]!.AsArray().Select(c => new
            {
                recordId = c!["recordId"]!.GetValue<Guid>(),
                column = c["column"]!.GetValue<string>(),
                token = c["token"]!.GetValue<string>(),
            }),
        });

        foreach (var answer in new[] { preview, applied, confirmed })
            answer.ToJsonString().Should().NotContain(Given);
        preview["changes"]!.AsArray().Select(c => c!["to"]!.GetValue<string>()).Should().Equal(
            FieldMappingPushFamilyValues.HiddenValue, FieldMappingPushFamilyValues.HiddenValue);
        foreach (var answer in new[] { preview, applied })
        {
            var item = answer["confirmItems"]!.AsArray().Should().ContainSingle().Subject!;
            (item["recordId"]!.GetValue<Guid>(), item["new"]!.GetValue<string>()).Should().Be((ChildB, FieldMappingPushFamilyValues.HiddenValue));
        }

        confirmed["updatedCount"]!.GetValue<int>().Should().Be(1);
        foreach (var id in new[] { ChildA, ChildB, ChildC })
            world.Rights[id, Column].Should().Be(Given);
    }

    [Fact]
    public async Task ARightAsThePushSource_IsTheOne404_WithNoRightsAsked()
    {
        await using var world = await FamilyPushWorld.StartAsync();

        (await world.PreviewAsync("sprk_ipright")).Status.Should().Be(HttpStatusCode.NotFound);
        (await world.ApplyAsync("sprk_ipright", includeAssignedTo: true)).Status.Should().Be(HttpStatusCode.NotFound);

        world.Asked.Should().BeEmpty();
        world.NothingWasReadOrWritten();
    }

    [Theory]
    [InlineData("secure", FieldMappingPushSourceGate.NotIsolatedReasonCode)]
    [InlineData("restricted", FieldMappingPushSourceGate.RestrictedSourceNotRestrictedReasonCode)]
    public async Task IpFamilySource_ThatIsSecureOrRestricted_GivesARightThatIsNot_Nothing_AndSaysSoForEachRight(string what, string reasonCode)
    {
        await using var world = await FamilyPushWorld.StartAsync(family: new Entity("sprk_ipfamily", FamilyId)
        {
            ["ownerid"] = FamilyPushWorld.AnOwner,
            ["sprk_issecure"] = what == "secure",
            [InheritedAccessPermission.Column] = new OptionSetValue(what == "secure" ? InheritedAccessPermission.Standard : InheritedAccessPermission.Restricted),
        });
        world.Rights.Recorded(ChildB, Own, Before);

        var (_, preview) = await world.PreviewAsync();
        var (_, applied) = await world.ApplyAsync();

        preview["changes"]!.AsArray().Should().BeEmpty();
        foreach (var answer in new[] { preview, applied })
        {
            answer["errors"]!.AsArray().Select(e => (e!["recordId"]!.GetValue<Guid>(), e["reasonCode"]!.GetValue<string>()))
                .Should().BeEquivalentTo([(ChildA, reasonCode), (ChildB, reasonCode), (ChildC, reasonCode)]);
            (answer["confirmItems"]?.AsArray().Count ?? 0).Should().Be(0, "a right that is refused is not asked about");
        }

        world.Writes.Should().BeEmpty();
        world.Rights.Entry(ChildA).Should().BeNull();
    }
}
