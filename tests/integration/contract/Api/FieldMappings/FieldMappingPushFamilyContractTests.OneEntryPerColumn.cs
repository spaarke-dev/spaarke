using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using PushHost = Sprk.Bff.Api.Tests.Api.FieldMappings.FieldMappingPushAuthorizationContractTests.PushHost;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>#4671: two rules on one column. The preview and the push have one entry for it, the last rule's.</summary>
public partial class FieldMappingPushFamilyContractTests
{
    private const string Second = "sprk_secondsource";

    /// <summary>The first rule reads a column the person sees, the second one <see cref="Second"/>, onto the same column.</summary>
    private static async Task<World> StartWithTwoRulesAsync(bool? secured, string? hidden, bool secondRuleFirst = false, int secondTargetType = 0)
    {
        var first = PushHost.Rule(Column, 0, Column, 0);
        var second = PushHost.Rule(Second, 0, Column, secondTargetType);
        second.ExecutionOrder = secondRuleFirst ? 0 : 2;
        var world = await World.StartAsync(writable: [ChildA, ChildB], rules: [first, second]);
        world.Host.ExtraSourceAttributes.Add(Second);
        world.Host.SourceColumnSecurity[Second] = secured;
        if (hidden is not null)
            world.Host.AppOnly.ExtraColumns[Second] = JsonSerializer.SerializeToElement(hidden);
        world.Dataverse.Current[ChildA] = "OLD";
        world.Dataverse.Current[ChildB] = "REF-166"; // what the first rule gives
        return world;
    }

    private static async Task<string> PreviewBodyAsync(World world)
    {
        var response = await world.PostAsync(new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event", preview = true });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        world.Host.Writes.Should().BeEmpty();
        return body;
    }

    private static IEnumerable<(string Id, string? To)> ChangesIn(string body) =>
        JsonNode.Parse(body)!["changes"]!.AsArray().Select(c => (c!["recordId"]!.GetValue<string>(), c["to"]?.GetValue<string>()));

    /// <summary>
    /// The last rule reads a column the person's own read returns nothing for, and that is or may be field-secured. Every child is listed
    /// once with the fixed text, and the whole answer is the same whether the column holds a value or not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task Preview_WhenTheLastRuleReadsAFieldThePersonMayNotSee_SaysSo_AndIsTheSameWhateverItHolds(bool? secured)
    {
        await using var holds = await StartWithTwoRulesAsync(secured, Secret);
        await using var empty = await StartWithTwoRulesAsync(secured, hidden: null);

        var body = await PreviewBodyAsync(holds);

        body.Should().NotContain(Secret);
        ChangesIn(body).Should().Equal(
            (ChildA.ToString("D"), "REF-166, or a value you can't see"), (ChildB.ToString("D"), "REF-166, or a value you can't see"));
        (await PreviewBodyAsync(empty)).Should().Be(body);
        holds.Host.Logs.Should().NotContain(l => l.Message.Contains(Secret));
    }

    /// <summary>
    /// The same for a lookup: one line with the first rule's record, the same answer whether the unseen lookup is filled or not. An unseen
    /// lookup that can name several tables is never copied, so it changes nothing.
    /// </summary>
    [Theory]
    [InlineData("sprk_assignedattorney2", "Alpha, or a value you can't see")]
    [InlineData("sprk_client", "Alpha")]
    public async Task Preview_OfALookup_WhenTheLastRuleReadsAFieldThePersonMayNotSee_IsTheSameWhateverItHolds(string unseen, string shown)
    {
        const string target = "sprk_assignedtoattorney1";
        var hidden = Guid.NewGuid();
        async Task<string> BodyAsync(bool filled)
        {
            await using var world = await World.StartAsync(writable: [ChildA]);
            var second = PushHost.Rule(unseen, 1, target, 1);
            second.ExecutionOrder = 2;
            world.Host.ArrangeHappyPathData(
                rules: [PushHost.Rule("sprk_assignedattorney1", 1, target, 1), second],
                extraSourceColumns: new()
                {
                    ["_sprk_assignedattorney1_value"] = JsonSerializer.SerializeToElement(ChildC.ToString("D")),
                    ["_sprk_assignedattorney1_value" + FieldMappingPushLookups.FormattedValueAnnotation] = JsonSerializer.SerializeToElement("Alpha"),
                });
            world.Dataverse.LookupNames.Add(target);
            world.Host.SourceColumnSecurity[unseen] = true;
            if (filled)
                world.Host.AppOnly.ExtraColumns[$"_{unseen}_value"] = JsonSerializer.SerializeToElement(hidden.ToString("D"));
            var response = await world.PostAsync(new
            {
                sourceEntity = "sprk_matter",
                sourceRecordId = MatterId,
                targetEntity = "sprk_event",
                preview = true,
                includeAssignedTo = true,
            });
            world.Host.MetadataQueries.Count(q => q.Path == "EntityDefinitions(LogicalName='sprk_matter')/Attributes").Should().Be(1);
            return await response.Content.ReadAsStringAsync();
        }

        var body = await BodyAsync(filled: true);

        body.Should().NotContain(hidden.ToString("D"));
        ChangesIn(body).Should().Equal((ChildA.ToString("D"), shown));
        (await BodyAsync(filled: false)).Should().Be(body);
    }

    /// <summary>Must not fire: the person sees the last rule's value, though its column is secured.</summary>
    [Fact]
    public async Task Preview_WhenThePersonSeesTheLastRulesValue_ListsIt()
    {
        await using var world = await StartWithTwoRulesAsync(secured: true, hidden: null);
        var last = PushHost.Rule(Second, 0, Column, 0);
        last.ExecutionOrder = 2;
        world.Host.ArrangeHappyPathData(
            rules: [PushHost.Rule(Column, 0, Column, 0), last],
            extraSourceColumns: new() { [Second] = JsonSerializer.SerializeToElement("SEEN") });

        ChangesIn(await PreviewBodyAsync(world)).Should().Equal((ChildA.ToString("D"), "SEEN"), (ChildB.ToString("D"), "SEEN"));
    }

    /// <summary>Must not fire: an access-model column (the push writes the person's own value of it), a value, an unsecured column.</summary>
    [Fact]
    public void UnseenSourceFields_AreTheEmptySecuredOnes_ButNoAccessModelColumn()
    {
        var values = new Dictionary<string, object?> { ["sprk_a"] = null, ["sprk_b"] = "seen", ["sprk_c"] = null, ["sprk_accesspermission"] = null };

        FieldMappingPushFamily.UnseenSourceFields(values, new HashSet<string> { "sprk_a", "sprk_b", "sprk_accesspermission" })
            .Should().Equal("sprk_a");
    }

    /// <summary>
    /// The source gate is asked without the column that depends on the unseen field, the earlier rule's value included, so a secure source
    /// does not turn that value into a refusal of the child.
    /// </summary>
    [Fact]
    public async Task Preview_AsksTheSourceGateWithoutTheColumnThatDependsOnAnUnseenField()
    {
        var secureTeam = Guid.NewGuid();
        var otherMatter = Guid.NewGuid();
        var dataverse = new ScriptedDataverse { Inner = Mock.Of<IImpersonatedCommunicationQuery>() };
        dataverse.Children.Add(ChildA);
        dataverse.LookupNames.Add("sprk_regardingmatter");
        var entities = SecureSourceWithChildFiledUnderIt(secureTeam);
        var (rules, sourceValues, binds) = ATextRuleAndALookupRuleBoundThroughTheMatterLookup(otherMatter, "sprk_regardingmatter");
        var unseen = rules[1] with { Id = Guid.NewGuid(), SourceField = Second, Priority = 3 };
        sourceValues[Second] = null;

        async Task<PushFieldMappingsResponse> PreviewAsync(FieldMappingRuleDto[] asked) => await FieldMappingPushFamily.PreviewAsync(
            new FieldMappingPushFamily.PreviewInput(
                "sprk_event", [new("sprk_event", ChildA, "Event A", null, null, null, RecordFamilyEdges.FamilyKind.Filing, null, null, 1)],
                false, asked, sourceValues, binds, 0, (_, _) => false,
                SourceGate: new FieldMappingPushSourceGate(
                    entities.Object, "sprk_matter", MatterId, _ => Task.FromResult<(Guid? TeamId, string? Refusal)>((secureTeam, null))),
                UnseenSourceFields: new HashSet<string> { Second }),
            "token", CallerSystemUserId, new FamilyProbe(writable: [ChildA]), dataverse, entities.Object, null, CancellationToken.None);

        (await PreviewAsync(rules)).Errors.Should().ContainSingle("the lookup alone would re-file the child");
        var preview = await PreviewAsync([.. rules, unseen]);

        preview.Errors.Should().BeEmpty();
        preview.Changes!.Select(c => c.Column).Should().Equal(Column, "sprk_regardingmatter");
    }

    /// <summary>Must not fire: the column is not secured (so it is empty), the rule comes first, or its field types do not fit.</summary>
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, false, NumberType)]
    public async Task Preview_WhenTheUnseenFieldDoesNotDecideTheColumn_ListsTheVisibleValue(bool secured, bool secondRuleFirst, int secondTargetType)
    {
        await using var world = await StartWithTwoRulesAsync(secured, hidden: null, secondRuleFirst, secondTargetType);

        ChangesIn(await PreviewBodyAsync(world)).Should().Equal((ChildA.ToString("D"), "REF-166"));
    }

    private const int NumberType = Spaarke.Dataverse.FieldMapping.CreateTimeFieldMapping.FieldTypeNumber;

    /// <summary>
    /// The push itself: the last rule's value where it has one, else the earlier rule's. The copy of an unseen field is logged only when its
    /// value is the one written.
    /// </summary>
    [Theory]
    [InlineData(Secret, false, Secret)]
    [InlineData(null, false, "REF-166")]
    [InlineData(Secret, true, "REF-166")]
    public async Task Apply_WhenTheLastRuleReadsAFieldThePersonMayNotSee_WritesOneValue(string? hidden, bool secondRuleFirst, string written)
    {
        await using var world = await StartWithTwoRulesAsync(secured: true, hidden, secondRuleFirst);

        var response = await world.PostAsync(new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event", childIds = new[] { ChildA } });

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().NotContain(Secret);
        world.Host.Writes.Should().ContainSingle().Which.Payload.Should().ContainSingle().Which.Value.Should().Be(written);
        world.Host.Logs.Count(l => l.Message.Contains(PushLogMarker)).Should().Be(written == Secret ? 1 : 0);
    }

    /// <summary>A lookup that can name two tables, one rule for each: the push writes the last rule's bind only, and the preview lists it only.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoRulesOnALookupThatCanNameTwoTables_TheLastOneIsListedAndWritten(bool contactLast)
    {
        const string table = "sprk_fileversion";
        Guid account = Guid.NewGuid(), contact = Guid.NewGuid();
        FieldMappingRuleDto Rule(string source, int priority) => new()
        {
            Id = Guid.NewGuid(),
            SourceField = source,
            SourceFieldType = "Lookup",
            TargetField = source == "sprk_sourceaccount" ? "sprk_payer" : "SPRK_Payer",
            TargetFieldType = "Lookup",
            Priority = priority,
            MappingType = "Copy",
        };
        var toAccount = Rule("sprk_sourceaccount", contactLast ? 1 : 2);
        var toContact = Rule("sprk_sourcecontact", contactLast ? 2 : 1);
        FieldMappingRuleDto[] rules = [toAccount, toContact];
        var binds = new Dictionary<FieldMappingRuleDto, LookupBindPlan>(ReferenceEqualityComparer.Instance)
        {
            [toAccount] = new("sprk_payer_account@odata.bind", $"/accounts({account:D})", null),
            [toContact] = new("sprk_payer_contact@odata.bind", $"/contacts({contact:D})", null),
        };
        var values = new Dictionary<string, object?>
        {
            ["sprk_sourceaccount"] = new SourceLookupValue(account, "account", "The account"),
            ["sprk_sourcecontact"] = new SourceLookupValue(contact, "contact", "The contact"),
        };
        var dataverse = new ScriptedDataverse { Inner = Mock.Of<IImpersonatedCommunicationQuery>(), Table = table, Set = "sprk_fileversions" };
        dataverse.Children.Add(ChildA);
        dataverse.LookupNames.Add("sprk_payer");
        var entities = SecureSourceWithChildFiledUnderIt(Guid.NewGuid());
        entities.Setup(e => e.GetEntitySetNameAsync(table, It.IsAny<CancellationToken>())).ReturnsAsync("sprk_fileversions");
        entities.Setup(e => e.RetrieveAsync("sprk_matter", MatterId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_matter", MatterId)
            {
                ["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", PushHost.SourceOwnerUserId),
                ["sprk_issecure"] = false,
            });
        var gate = new FieldMappingPushSourceGate(
            entities.Object, "sprk_matter", MatterId, _ => Task.FromResult<(Guid? TeamId, string? Refusal)>((null, null)));
        var writes = new List<Dictionary<string, object?>>();
        var writer = new Mock<IFieldMappingDataverseService>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid _, Dictionary<string, object?> payload, Guid? _, CancellationToken _) => writes.Add(new(payload)))
            .Returns(Task.CompletedTask);

        var preview = await FieldMappingPushFamily.PreviewAsync(
            new FieldMappingPushFamily.PreviewInput(
                table, [new(table, ChildA, "Version A", null, null, null, RecordFamilyEdges.FamilyKind.Filing, null, null, 1)],
                false, rules, values, binds, 0, (_, _) => false, SourceGate: gate),
            "token", CallerSystemUserId, new FamilyProbe(writable: [ChildA]), dataverse, entities.Object, null, CancellationToken.None);
        var (_, _, _, errors, fieldResults) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            gate, writer.Object, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            rules, values, table, [ChildA], CallerSystemUserId, NullLogger.Instance, CancellationToken.None,
            lookupBinds: binds, appOnlyEntities: entities.Object);

        errors.Should().BeEmpty();
        fieldResults.Should().OnlyContain(r => r.Status == FieldMappingStatus.Mapped, string.Join(" | ", fieldResults.Select(r => r.ErrorMessage)));
        preview.Errors.Should().BeEmpty();
        preview.Changes.Should().ContainSingle().Which.To.Should().Be(contactLast ? "The contact" : "The account");
        writes.Should().ContainSingle().Which.Should().ContainSingle().Which.Key
            .Should().Be(contactLast ? "sprk_payer_contact@odata.bind" : "sprk_payer_account@odata.bind");
    }
}
