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
using Sprk.Bff.Api.Models.FieldMapping;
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

        /// <summary>What the metadata says of a family column's field security; null: it says nothing.</summary>
        public Func<string, bool?>? IsSecured { get; set; }

        /// <summary>Lookup columns of the family, each with the table it references; the value is the id.</summary>
        public Dictionary<string, string> Lookups { get; } = [];

        public static async Task<FamilyPushWorld> StartAsync(
            string caller = CallerVerdictServices.Internal, AccessRights rights = AccessRights.Read | AccessRights.Write,
            Entity? family = null, Guid[]? writable = null, params FieldMappingRuleEntity[] rules)
        {
            var world = new FamilyPushWorld();
            var application = world.Rights.Application;
            application.Setup(e => e.GetEntitySetNameAsync("sprk_ipfamily", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_ipfamilies");
            application.Setup(e => e.GetEntitySetNameAsync("contact", It.IsAny<CancellationToken>())).ReturnsAsync("contacts");
            application.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
            application.Setup(e => e.RetrieveAsync("sprk_ipfamily", FamilyId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Callback(() => world.FamilyReads++)
                .ReturnsAsync(family ?? new Entity("sprk_ipfamily", FamilyId) { ["ownerid"] = AnOwner, ["sprk_issecure"] = false });
            application.Setup(e => e.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id) { ["ownerid"] = AnOwner });
            world._host = await PushHost.StartAsync(configure: services => services
                .AddSingleton<IImpersonatedCommunicationQuery>(world)
                .AddSingleton<IAppOnlyCommunicationQuery>(world)
                .AddSingleton(application.Object)
                .AddSingleton<CallerRecordAccessProbe>(new FamilyProbe(writable ?? [ChildA, ChildB, ChildC]) { SourceRights = rights, SourceId = FamilyId, Asked = world.Asked })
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
                    foreach (var (key, value) in payload)
                    {
                        var column = FieldMappingPushFamilyValues.ColumnOfKey(key);
                        world.Rights.Set(id, column, FieldMappingPushFamilyValues.IsBind(key)
                            ? new EntityReference(world.Rights.Lookups[column], FieldMappingPushFamily.LookupIdOf((string)value!)!.Value)
                            : value);
                    }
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

        /// <summary>The apply with every Confirm item of <paramref name="asked"/> confirmed.</summary>
        public Task<(HttpStatusCode Status, JsonNode Body)> ConfirmAsync(JsonNode asked, params Guid[] ids) => PushAsync(new
        {
            sourceEntity = "sprk_ipfamily",
            sourceRecordId = FamilyId,
            targetEntity = "sprk_ipright",
            childIds = ids.Length > 0 ? ids : [ChildA, ChildB, ChildC],
            confirmedOverwrites = (asked["confirmItems"]?.AsArray() ?? []).Select(c => new
            {
                recordId = c!["recordId"]!.GetValue<Guid>(),
                column = c["column"]!.GetValue<string>(),
                token = c["token"]!.GetValue<string>(),
            }),
        });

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
                    return Rows(new Dictionary<string, object?>(Family
                        .Where(c => !asThePerson || !SecuredForThePerson.Contains(c.Key))
                        .Select(c => KeyValuePair.Create(Lookups.ContainsKey(c.Key) ? $"_{c.Key}_value" : c.Key, c.Value)))
                    {
                        ["sprk_ipfamilyid"] = FamilyId,
                    });
                case "EntityDefinitions(LogicalName='sprk_ipfamily')/Attributes":
                    return Rows([.. Family.Keys.Select(column =>
                    {
                        var row = new Dictionary<string, object?>
                        {
                            ["LogicalName"] = column, ["AttributeType"] = Lookups.ContainsKey(column) ? "Lookup" : "String", ["IsValidODataAttribute"] = true,
                        };
                        if ((IsSecured is null ? SecuredForThePerson.Contains(column) : IsSecured(column)) is { } secured
                            && odataQuery!.Contains("IsSecured", StringComparison.Ordinal))
                            row["IsSecured"] = secured;
                        return row;
                    })]);
                case "EntityDefinitions(LogicalName='sprk_ipfamily')/ManyToOneRelationships":
                    return Rows([.. Lookups.Select(l => Relationship(l.Key, l.Value))]);
                case "EntityDefinitions(LogicalName='sprk_ipright')/ManyToOneRelationships":
                    return Rows([Relationship("sprk_familyid", "sprk_ipfamily"), .. Rights.Lookups.Select(l => Relationship(l.Key, l.Value))]);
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

            static Dictionary<string, object?> Relationship(string column, string table) => new()
            {
                ["ReferencingAttribute"] = column,
                ["ReferencedEntity"] = table,
                ["ReferencingEntityNavigationPropertyName"] = $"sprk_{char.ToUpperInvariant(column[5])}{column[6..]}",
            };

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
        world.Writes.Should().BeEmpty("nobody confirmed");
        var (_, confirmed) = await world.ConfirmAsync(applied, ChildB);

        foreach (var answer in new[] { preview, applied, confirmed })
            answer.ToJsonString().Should().NotContain(Given);
        preview["changes"]!.AsArray().Should().BeEmpty();
        foreach (var answer in new[] { preview, applied })
        {
            answer["confirmItems"]!.AsArray().Select(c => (c!["recordId"]!.GetValue<Guid>(), c["new"]!.GetValue<string>())).Should().Equal(
                new[] { ChildA, ChildB, ChildC }.Select(id => (id, FieldMappingPushFamilyValues.HiddenValue)));
        }

        confirmed["updatedCount"]!.GetValue<int>().Should().Be(1);
        world.Writes.Should().ContainSingle();
        world.Rights[ChildB, Column].Should().Be(Given);
    }

    // ───────────────────────── a family column the person can't see: one answer, whether it holds a value or not ─────────────────────────

    private const string Applicant = "sprk_applicantid";
    private static readonly Guid OwnApplicant = Guid.Parse("0c0c0c0c-3333-4000-8000-000000000001");

    private static FieldMappingRuleEntity RuleOf(string source, string target, int order = 1, int type = 0, int? targetType = null)
    {
        var rule = PushHost.Rule(source, type, target, targetType ?? type);
        rule.ExecutionOrder = order;
        return rule;
    }

    /// <summary>
    /// The preview, the unconfirmed apply and the confirmed apply of one push, once with <paramref name="value"/> in the family's
    /// <paramref name="column"/>, which the person can't see, and once with nothing there: the same three answers, as text.
    /// </summary>
    private static async Task<JsonNode[]> OneAnswerAsync(
        object value, Action<FamilyPushWorld>? arrange = null, Action<FamilyPushWorld, bool>? check = null, string column = Column,
        Func<Entity>? family = null, Guid[]? writable = null, bool theRightShowsIt = false, params FieldMappingRuleEntity[] rules)
    {
        JsonNode[] first = [];
        foreach (var held in new[] { value, null })
        {
            await using var world = await FamilyPushWorld.StartAsync(family: family?.Invoke(), writable: writable, rules: rules);
            world.SecuredForThePerson.Add(column);
            arrange?.Invoke(world);
            world.Family[column] = held;

            var preview = (await world.PreviewAsync()).Body;
            world.Writes.Should().BeEmpty();
            var asked = (await world.ApplyAsync()).Body;
            world.Writes.SelectMany(w => w.Payload.Keys).Select(FieldMappingPushFamilyValues.ColumnOfKey).Should().NotContain(column, "nobody confirmed");
            JsonNode[] answers = [preview, asked, (await world.ConfirmAsync(asked)).Body];

            foreach (var answer in answers)
            {
                foreach (var perRequest in new[] { "traceId", "correlationId" })
                    answer.AsObject().Remove(perRequest);
                answer["success"].Should().NotBeNull("{0}", answer.ToJsonString());
                if (!theRightShowsIt)
                    answer.ToJsonString().Should().NotContain(value.ToString());
            }

            check?.Invoke(world, held is not null);
            if (held is not null)
                first = answers;
            else
                answers.Select(a => a.ToJsonString()).Should().Equal(first.Select(a => a.ToJsonString()));
        }

        return first;
    }

    private static int CountOf(JsonNode answer, string name) => answer[name]!.GetValue<int>();

    private static IEnumerable<(Guid Id, string Column, string? Old, string? New)> AskedIn(JsonNode answer) =>
        answer["confirmItems"]!.AsArray().Select(c =>
            (c!["recordId"]!.GetValue<Guid>(), c["column"]!.GetValue<string>(), c["old"]?.GetValue<string>(), c["new"]?.GetValue<string>()));

    [Theory]
    [InlineData("holds its own value", Own)]
    [InlineData("follows the family", Before)]
    [InlineData("holds the family's value", Given)]
    [InlineData("is empty", null)]
    [InlineData("can't be seen", FieldMappingPushFamilyValues.HiddenOldValue)]
    public async Task IpFamilySource_AFamilyColumnThePersonCannotSee_GetsOneAnswer_WhetherItHoldsAValueOrNot(string field, string? old)
    {
        var answers = await OneAnswerAsync(
            Given,
            world =>
            {
                foreach (var id in new[] { ChildA, ChildB, ChildC })
                {
                    if (field != "is empty")
                        world.Rights.Recorded(id, field == "can't be seen" ? Own : old, field == "holds its own value" ? Before : old);
                }

                if (field == "can't be seen")
                    world.Rights.SecuredForThePerson.Add(Column);
                world.Rights.Order.Clear();
            },
            (world, holds) =>
            {
                world.Writes.Should().HaveCount(holds ? 3 : 0);
                if (holds)
                {
                    world.Rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
                    return;
                }

                world.Rights.Order.Should().BeEmpty("nothing is marked and nothing is recorded");
                world.Rights[ChildB, Column].Should().Be(field == "can't be seen" ? Own : old);
            },
            theRightShowsIt: old == Given,
            rules: RuleOf(Column, Column));

        foreach (var asked in answers.Take(2))
        {
            asked["success"]!.GetValue<bool>().Should().BeTrue();
            AskedIn(asked).Should().Equal(new[] { ChildA, ChildB, ChildC }.Select(id => (id, Column, old, (string?)"Nothing, or a value you can't see")));
        }

        answers[0]["changes"]!.AsArray().Should().BeEmpty();
        (CountOf(answers[1], "updatedCount"), CountOf(answers[1], "skippedCount")).Should().Be((0, 3));
        (CountOf(answers[2], "updatedCount"), CountOf(answers[2], "skippedCount")).Should().Be((3, 0));
        AskedIn(answers[2]).Should().BeEmpty();
        answers[2]["fieldResults"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()).Should().Equal("Mapped", "Mapped", "Mapped");
    }

    [Theory]
    [InlineData("a lookup", true)]
    [InlineData("a lookup whose table can't be resolved", false)]
    [InlineData("a lookup to another table", false)]
    [InlineData("types that don't fit", false)]
    public async Task IpFamilySource_AHiddenLookup_OrAValueThatCannotBeWritten_GetsTheSameAnswerAsNothing(string what, bool written)
    {
        var lookup = what != "types that don't fit";
        object value = lookup ? Guid.NewGuid() : "NOT-A-NUMBER";
        var column = lookup ? Applicant : Column;

        var answers = await OneAnswerAsync(
            value,
            world =>
            {
                if (!lookup)
                    return;
                world.Family[Applicant] = null;
                world.Lookups[Applicant] = what == "a lookup to another table" ? "sprk_matter" : "contact";
                world.Rights.Lookups[Applicant] = "contact";
                world.Rights.Set(ChildB, Applicant, new EntityReference("contact", OwnApplicant));
                if (what == "a lookup whose table can't be resolved")
                {
                    world.Rights.Application.Setup(e => e.GetEntitySetNameAsync("contact", It.IsAny<CancellationToken>()))
                        .ThrowsAsync(new HttpRequestException("x"));
                }
            },
            (world, holds) => world.Writes.Should().HaveCount(holds && written ? 3 : 0),
            column,
            rules: lookup ? RuleOf(Applicant, Applicant, type: 1) : RuleOf(Column, Column, targetType: 3));

        AskedIn(answers[0]).Select(a => (a.Id, a.Column)).Should().Equal((ChildA, column), (ChildB, column), (ChildC, column));
        AskedIn(answers[0]).Select(a => a.Old is null).Should().Equal(true, !lookup, true);
        AskedIn(answers[0]).Should().NotContain(a => a.Old == FieldMappingPushFamilyValues.HiddenOldValue, "the person can see what the right holds");
        CountOf(answers[2], "updatedCount").Should().Be(3);
    }

    [Fact]
    public async Task IpFamilySource_AHiddenColumnBesideOneThePersonSees_LeavesThatOnesAnswerAlone()
    {
        var answers = await OneAnswerAsync(
            Given,
            world =>
            {
                (world.Family["sprk_title"], world.Family["sprk_other"]) = ("SEEN-TITLE", "SEEN-OTHER");
                world.Rights.Recorded(ChildB, Own, Before, "sprk_other");
            },
            (world, _) =>
            {
                world.Rights[ChildA, "sprk_title"].Should().Be("SEEN-TITLE");
                world.Rights.Entry(ChildA, "sprk_title").Should().Be(Print(ChildA, "SEEN-TITLE", "sprk_title"));
            },
            rules: [RuleOf("sprk_title", "sprk_title", 1), RuleOf(Column, Column, 2), RuleOf("sprk_other", "sprk_other", 3)]);

        AskedIn(answers[0]).Where(a => a.Id == ChildB).Select(a => a.Column).Should().Equal(Column, "sprk_other");
        CountOf(answers[1], "updatedCount").Should().Be(3, "the title is written without asking");
        CountOf(answers[2], "updatedCount").Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IpFamilySource_AnEarlierRuleOnTheSameColumn_IsWhatIsWritten_WhenTheHiddenOneHasNothing(bool lookup)
    {
        var (column, type) = lookup ? (Applicant, 1) : (Column, 0);
        var (seen, value) = lookup ? ((object)Guid.NewGuid(), (object)Guid.NewGuid()) : ("SEEN", Given);

        var answers = await OneAnswerAsync(
            value,
            world => WithTwoSources(world, column, seen, lookup),
            (world, holds) => HeldBy(world, ChildB, column).Should().Be(holds ? value : seen),
            column,
            rules: [RuleOf("sprk_seen", column, 1, type), RuleOf(column, column, 2, type)]);

        AskedIn(answers[0]).Should().HaveCount(3).And.OnlyContain(a => a.New == FieldMappingPushFamilyValues.HiddenValue);
        CountOf(answers[2], "updatedCount").Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IpFamilySource_ALaterRuleOnTheSameColumn_IsTheOneThatIsShownAndWritten(bool lookup)
    {
        var (column, type) = lookup ? (Applicant, 1) : (Column, 0);
        var (seen, value) = lookup ? ((object)Guid.NewGuid(), (object)Guid.NewGuid()) : ("SEEN", Given);

        var answers = new List<JsonNode[]>();
        await using (var world = await FamilyPushWorld.StartAsync(
                         rules: [RuleOf(column, column, 1, type), RuleOf("sprk_title", "sprk_title", 2), RuleOf("sprk_seen", column, 3, type)]))
        {
            // Not the shared check: the column is written here without a question, as the last rule's value can be seen.
            foreach (var held in new[] { value, null })
            {
                world.SecuredForThePerson.Add(column);
                WithTwoSources(world, column, seen, lookup);
                world.Family["sprk_title"] = "SEEN-TITLE";
                world.Family[column] = held;
                foreach (var id in new[] { ChildA, ChildB, ChildC })
                {
                    foreach (var written in new[] { column, "sprk_title", IpFamilyValues.Column })
                        world.Rights.Set(id, written, null);
                }

                answers.Add([(await world.PreviewAsync()).Body, (await world.ApplyAsync()).Body]);
                HeldBy(world, ChildB, column).Should().Be(seen);
            }
        }

        answers[1].Select(a => a.ToJsonString()).Should().Equal(answers[0].Select(a => a.ToJsonString()));
        answers[0][0]["changes"]!.AsArray().Where(c => c!["recordId"]!.GetValue<Guid>() == ChildB).Select(c => c!["column"]!.GetValue<string>())
            .Should().Equal(column, "sprk_title");
        AskedIn(answers[0][0]).Should().BeEmpty();
        CountOf(answers[0][1], "updatedCount").Should().Be(3);
    }

    private static void WithTwoSources(FamilyPushWorld world, string column, object seen, bool lookup)
    {
        world.Family[column] = null;
        world.Family["sprk_seen"] = seen;
        if (lookup)
            world.Lookups[column] = world.Lookups["sprk_seen"] = world.Rights.Lookups[column] = "contact";
    }

    private static object? HeldBy(FamilyPushWorld world, Guid id, string column) =>
        world.Rights[id, column] is EntityReference reference ? reference.Id : world.Rights[id, column];

    [Fact]
    public async Task IpFamilySource_AHiddenColumn_OnARightThePersonMayNotWrite_GetsOneAnswer()
    {
        var answers = await OneAnswerAsync(Given, writable: [ChildA, ChildC], rules: RuleOf(Column, Column));

        CountOf(answers[0], "skippedNoWriteCount").Should().Be(1);
        AskedIn(answers[0]).Select(a => a.Id).Should().Equal(ChildA, ChildC);
        (CountOf(answers[2], "updatedCount"), CountOf(answers[2], "failedCount")).Should().Be((2, 1));
        answers[2]["errors"]!.AsArray().Select(e => (e!["recordId"]!.GetValue<Guid>(), e["reasonCode"]!.GetValue<string>()))
            .Should().Equal((ChildB, FieldMappingEndpoints.ChildNotWritableCode));
    }

    private static Entity AFamily(bool secure) => new("sprk_ipfamily", FamilyId)
    {
        ["ownerid"] = FamilyPushWorld.AnOwner,
        ["sprk_issecure"] = secure,
        [InheritedAccessPermission.Column] = new OptionSetValue(secure ? InheritedAccessPermission.Standard : InheritedAccessPermission.Restricted),
    };

    [Theory]
    [InlineData(true, FieldMappingPushSourceGate.NotIsolatedReasonCode)]
    [InlineData(false, FieldMappingPushSourceGate.RestrictedSourceNotRestrictedReasonCode)]
    public async Task IpFamilySource_ASecureOrRestrictedFamily_RefusesTheRight_WhateverItsHiddenColumnHolds(bool secure, string reasonCode)
    {
        var answers = await OneAnswerAsync(
            Given, check: (world, _) => world.Writes.Should().BeEmpty(), family: () => AFamily(secure), rules: RuleOf(Column, Column));

        foreach (var answer in answers)
        {
            answer["errors"]!.AsArray().Select(e => (e!["recordId"]!.GetValue<Guid>(), e["reasonCode"]!.GetValue<string>()))
                .Should().Equal((ChildA, reasonCode), (ChildB, reasonCode), (ChildC, reasonCode));
            AskedIn(answer).Should().BeEmpty();
        }
    }

    // No rule may write a right's filing columns (they are fixed after create), so the source rule is asked here directly.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IpFamilySource_TheSourceRulesQuestion_HasOneAnswerForAHiddenFilingColumn_WhateverItHolds(bool secure)
    {
        const string filing = "sprk_familyid";
        var filedUnder = Guid.NewGuid();
        var rights = new RightsWorld();
        rights.Application.Setup(e => e.RetrieveAsync("sprk_ipfamily", FamilyId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AFamily(secure));
        rights.Application.Setup(e => e.RetrieveAsync("sprk_ipright", ChildA, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_ipright", ChildA)
            {
                ["ownerid"] = FamilyPushWorld.AnOwner,
                [filing] = new EntityReference("sprk_ipfamily", filedUnder),
            });
        var rule = RuleFor(filing) with { SourceFieldType = "Lookup", TargetFieldType = "Lookup" };

        foreach (var held in new Guid?[] { filedUnder, Guid.NewGuid(), null })
        {
            var binds = new Dictionary<FieldMappingRuleDto, LookupBindPlan>
            {
                [rule] = held is null ? LookupBindPlan.NoValue : new LookupBindPlan("sprk_FamilyId@odata.bind", $"/sprk_ipfamilies({held:D})", null),
            };
            var outcome = FieldMappingPushFamilyValues.ApplyRule(
                rule, new Dictionary<string, object?> { [filing] = held }, new HashSet<string> { filing }, binds, rights);
            var (payload, hiddenKeys) = (new Dictionary<string, object?>(), new HashSet<string>());
            FieldMappingPushFamilyValues.Put(payload, hiddenKeys, outcome.Key!, outcome.Wire, outcome.Hidden);

            (await GateOf(rights, "sprk_ipfamily").RefusalForChildAsync(
                    "sprk_ipright", ChildA, FieldMappingPushFamilyValues.ForTheSourceRule(payload, hiddenKeys), CancellationToken.None))
                .Should().Be(FieldMappingPushSourceGate.RefileNotAllowedReasonCode);
        }
    }

    [Theory]
    [InlineData(true, true)] // secured, and empty for everybody: the person may read the column or not
    [InlineData(null, true)] // the metadata doesn't say
    [InlineData(false, false)]
    public async Task IpFamilySource_AnEmptyFamilyColumn_IsAskedAbout_UnlessTheMetadataSaysItIsNotSecured(bool? secured, bool asked)
    {
        await using var world = await FamilyPushWorld.StartAsync();
        world.Family[Column] = null;
        world.IsSecured = _ => secured;
        world.Rights.Recorded(ChildB, Own, Before);

        var (_, preview) = await world.PreviewAsync();
        var (_, applied) = await world.ApplyAsync();

        preview["changes"]!.AsArray().Should().BeEmpty();
        foreach (var answer in new[] { preview, applied })
            AskedIn(answer).Select(a => a.Id).Should().Equal(asked ? [ChildA, ChildB, ChildC] : []);
        applied["fieldResults"]!.AsArray().Select(r => r!["errorMessage"]!.GetValue<string>()).Distinct()
            .Should().Equal(asked ? FieldMappingPushFamilyValues.KeptMessage : "Source value is null");
    }

    [Fact]
    public async Task IpFamilySource_AColumnThatIsNotSecured_AndWasEmptyWhenThePersonReadIt_IsNotWritten()
    {
        await using var world = await FamilyPushWorld.StartAsync();
        world.SecuredForThePerson.Add(Column); // filled between the person's read and the application's
        world.IsSecured = _ => false;

        var (_, preview) = await world.PreviewAsync();
        var (_, applied) = await world.ApplyAsync();

        foreach (var answer in new[] { preview, applied })
        {
            AskedIn(answer).Should().BeEmpty();
            answer.ToJsonString().Should().NotContain(Given);
        }

        preview["changes"]!.AsArray().Should().BeEmpty();
        world.Writes.Should().BeEmpty();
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
