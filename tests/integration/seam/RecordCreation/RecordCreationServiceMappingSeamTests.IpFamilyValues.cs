using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// DEF-31: a right created with values mapped from its family has them recorded by the application (<see cref="IpFamilyValues"/>) after every
/// other step of the create: the family's value for each one that landed, "nothing" where the family had none, "changed" where the person sent
/// another value, and no entry for a value that was not written. Without an entry the next push asks and Repair may still fill.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private const string FamilyTable = IpFamilyInvariant.FamilyTable;
    private const string RightTable = IpFamilyInvariant.RightTable;

    /// <summary>The created right as the application reads it back, and what was recorded on it.</summary>
    private sealed class CreatedRight
    {
        public Guid Id { get; set; }

        public Dictionary<string, object> Values { get; } = [];

        public string? Record { get; set; }

        public int Writes { get; set; }

        public int JournalAtRead { get; set; } = -1;

        /// <summary>What happens to the row between the create and the application's read.</summary>
        public Action<CreatedRight>? Meanwhile { get; set; }

        public bool Faults { get; set; }

        public bool Holds(string column, object? familysValue) =>
            IpFamilyValues.Parse(Record).TryGetValue(column, out var entry)
            && entry == IpFamilyValues.Fingerprint(Id, column, IpFamilyValues.Canonical(familysValue)!);

        public IEnumerable<string> Columns => IpFamilyValues.Parse(Record).Keys;
    }

    private async Task<(RecordCreationOutcome Outcome, CreatedRight Right)> CreateRightUnderItsFamily(
        Dictionary<string, object?> family, FieldMappingRuleEntity[] rules, Dictionary<string, object?>? body = null,
        string sourceTable = FamilyTable, Action<CreatedRight>? arrange = null)
    {
        var (request, right) = ARightUnderItsFamily(family, rules, body, sourceTable, arrange);
        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        return (outcome, right);
    }

    /// <summary>The create of a right under its family, and the right as it will be: an internal user who may read the source.</summary>
    private (RecordCreationRequest Request, CreatedRight Right) ARightUnderItsFamily(
        Dictionary<string, object?> family, FieldMappingRuleEntity[] rules, Dictionary<string, object?>? body = null,
        string sourceTable = FamilyTable, Action<CreatedRight>? arrange = null)
    {
        _world.WithIpOwnerTeams();
        _world.WithRecord(FamilyTable, RightsFamily, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
        _stamps.Row(FamilyTable, RightsFamily);
        _scripted.BusinessUnitOf[Caller] = Directory.ChildBu;
        _scripted.Held.UnionWith(["prvCreatesprk_ipright", "prvAppendsprk_ipright", "prvAppendTosprk_ipfamily", "prvAppendTocontact"]);
        _scripted.Depths["prvAppendToUser"] = "Local";
        _user.Columns[RightTable] = new()
        {
            ["sprk_title"] = ("String", true),
            ["sprk_goodsnotes"] = ("Memo", true),
            ["sprk_markform"] = ("Picklist", true),
            ["sprk_isdivisional"] = ("Boolean", true),
            ["sprk_claimscount"] = ("Integer", true),
            ["sprk_assignedto"] = ("Lookup", true),
            ["sprk_clientreference"] = ("String", false), // not writable on a create: a value mapped onto it is dropped
        };

        var sourceId = sourceTable == FamilyTable ? RightsFamily : OrdinaryMatter;
        var row = new Entity(sourceTable, sourceId) { ["sprk_issecure"] = false };
        foreach (var (column, value) in family)
            row[column] = value;
        _sources[(sourceTable, sourceId)] = row;
        _readable.Add(sourceId);
        Profile(sourceTable, RightTable, rules);

        var right = new CreatedRight();
        arrange?.Invoke(right);
        var numbers = new IpNumberStore();
        numbers.AddRecord(new Entity(FamilyTable, RightsFamily) { [IpReferenceNumberAllocator.NumberColumn] = "ACME-P2027-0099" });
        _sourceReader.Setup(e => e.RetrieveAsync(FamilyTable, It.IsAny<Guid>(), It.Is<string[]>(c => c.Contains(IpReferenceNumberAllocator.NumberColumn)), It.IsAny<CancellationToken>()))
            .Returns(async (string t, Guid id, string[] columns, CancellationToken ct) => (await numbers.RecordAsync(t, id, columns, ct))!);
        _sourceReader.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => q.ColumnSet.Columns.Contains(IpFamilyValues.Column) ? ReadBack(q, ct) : numbers.QueryAsync(q, ct));
        _sourceReader.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                RightTable, It.IsAny<Guid>(), "7", It.IsAny<Dictionary<string, object>>(), CancellationToken.None))
            .Callback((string _, Guid id, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                id.Should().Be(right.Id);
                fields.Keys.Should().Equal(IpFamilyValues.Column);
                right.Record = (string)fields[IpFamilyValues.Column];
                right.Writes++;
            })
            .Returns(Task.CompletedTask);
        _onCreate = (table, id, fields) =>
        {
            if (table != RightTable)
                return;
            right.Id = id;
            fields.Should().NotContainKey(IpFamilyValues.Column, "the record is never part of the person's own create");
            foreach (var (column, value) in fields.Where(f => _user.Columns[RightTable].ContainsKey(f.Key)))
            {
                if (Stored(_user.Columns[RightTable][column].Type, value) is { } stored)
                    right.Values[column] = stored;
            }
        };

        var payload = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = 659490000,
            ["sprk_FamilyId@odata.bind"] = $"/sprk_ipfamilies({RightsFamily:D})",
        };
        foreach (var (column, value) in body ?? [])
            payload[column] = value;

        var request = Request(RightTable, payload, mappingSource: (sourceTable, sourceId));
        if (sourceTable == FamilyTable)
        {
            request = request with
            {
                Mapping = RecordCreationMapping.ForCaller(
                    _probe, CallerToken, sourceTable, sourceId, callerIsInternal: _ => Task.FromResult(true)),
            };
        }

        return (request, right);

        Task<EntityCollection> ReadBack(QueryExpression query, CancellationToken token)
        {
            token.CanBeCanceled.Should().BeFalse();
            right.JournalAtRead = _journal.Count;
            if (right.Faults)
                throw new HttpRequestException("x");
            right.Meanwhile?.Invoke(right);
            query.Criteria.Conditions.Single().Values.Should().Equal(right.Id);
            var held = new Entity(RightTable, right.Id) { ["versionnumber"] = 7L };
            if (right.Record is not null)
                held[IpFamilyValues.Column] = right.Record;
            foreach (var (column, value) in right.Values.Where(v => query.ColumnSet.Columns.Contains(v.Key)))
                held[column] = value;
            return Task.FromResult(new EntityCollection([held]));
        }
    }

    /// <summary>A written value as the SDK returns it.</summary>
    private static object? Stored(string type, object? written)
    {
        var value = written is JsonElement json ? json : JsonSerializer.SerializeToElement(written);
        return value.ValueKind == JsonValueKind.Null ? null : type switch
        {
            "Picklist" => new OptionSetValue(value.GetInt32()),
            "Integer" => value.GetInt32(),
            "Boolean" => value.GetBoolean(),
            _ => value.GetString(),
        };
    }

    private static FieldMappingRuleEntity Expression(string expression, string target, int type) => new()
    {
        Name = $"{expression} to {target}",
        TargetField = target,
        TargetFieldType = Memo,
        MappingType = type,
        Expression = expression,
        SourceField = string.Empty,
        IsActive = true,
    };

    [Fact]
    public async Task CreateAsync_ARightsValuesFromItsFamily_AreRecorded_ForEveryKindOfRule_AndAnEmptyOneAsNothing()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "Widget ", ["sprk_goods"] = "Bolts", ["sprk_markform"] = new OptionSetValue(3) },
            [
                Rule("sprk_title", "sprk_title", Text),
                Expression("Goods: {sprk_goods}", "sprk_goodsnotes", CreateTimeFieldMapping.MappingTypeTemplate),
                Rule("sprk_markform", "sprk_markform", OptionSet),
                Rule(null, "sprk_claimscount", Number, Default, "4"),
                Rule("sprk_isdivisional", "sprk_isdivisional", CreateTimeFieldMapping.FieldTypeBoolean),
            ]);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Holds("sprk_title", "Widget").Should().BeTrue();
        right.Holds("sprk_goodsnotes", "Goods: Bolts").Should().BeTrue();
        right.Holds("sprk_markform", 3).Should().BeTrue();
        right.Holds("sprk_claimscount", 4).Should().BeTrue();
        right.Holds("sprk_isdivisional", null).Should().BeTrue("the family has nothing for it");
        right.Columns.Should().HaveCount(5);
        right.Writes.Should().Be(1);
        right.JournalAtRead.Should().Be(_journal.Count, "it is the last step of the create");
    }

    [Fact]
    public async Task CreateAsync_AFamilyWithNothingToGive_IsRecordedToo()
    {
        var (outcome, right) = await CreateRightUnderItsFamily([], [Rule("sprk_title", "sprk_title", Text)]);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Holds("sprk_title", null).Should().BeTrue();
    }

    [Fact]
    public async Task CreateAsync_AValueThePersonEntered_IsRecordedAsChanged_AndOneThatWasDroppedHasNoEntry()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_clientreference"] = "REF", ["sprk_goods"] = "Bolts" },
            [
                Rule("sprk_title", "sprk_title", Text),
                Rule("sprk_clientreference", "sprk_clientreference", Text),
                Rule("sprk_nothing", "sprk_claimscount", Number),
                Rule("sprk_goods", "sprk_goodsnotes", Memo),
            ],
            new() { ["sprk_title"] = "My own", ["sprk_claimscount"] = 9 });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values["sprk_title"].Should().Be("My own");
        right.Values.Should().NotContainKey("sprk_clientreference");
        outcome.MappingWarnings.Should().Contain(w => w.Column == "sprk_clientreference");
        var entries = IpFamilyValues.Parse(right.Record);
        entries.Keys.Should().BeEquivalentTo("sprk_title", "sprk_claimscount", "sprk_goodsnotes");
        entries["sprk_title"].Should().Be(IpFamilyValues.ChangedSince);
        entries["sprk_claimscount"].Should().Be(IpFamilyValues.ChangedSince, "the family has nothing for it");
        right.Holds("sprk_goodsnotes", "Bolts").Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_AValueThePersonSent_IsComparedByValueWithTheFamilys(bool same)
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new()
            {
                ["sprk_title"] = "The family's",
                ["sprk_markform"] = new OptionSetValue(3),
                ["sprk_isdivisional"] = true,
                ["sprk_claimscount"] = 4,
            },
            [
                Rule("sprk_title", "sprk_title", Text),
                Rule("sprk_markform", "sprk_markform", OptionSet),
                Rule("sprk_isdivisional", "sprk_isdivisional", CreateTimeFieldMapping.FieldTypeBoolean),
                Rule("sprk_claimscount", "sprk_claimscount", Number),
            ],
            same
                ? new() { ["sprk_title"] = " The family's ", ["sprk_markform"] = 3, ["sprk_isdivisional"] = true, ["sprk_claimscount"] = 4 }
                : new() { ["sprk_title"] = "the family's", ["sprk_markform"] = 5, ["sprk_isdivisional"] = false, ["sprk_claimscount"] = 0 });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Columns.Should().HaveCount(4);
        if (!same)
        {
            IpFamilyValues.Parse(right.Record).Values.Should().OnlyContain(e => e == IpFamilyValues.ChangedSince);
            return;
        }

        right.Holds("sprk_title", "The family's").Should().BeTrue();
        right.Holds("sprk_markform", 3).Should().BeTrue();
        right.Holds("sprk_isdivisional", true).Should().BeTrue();
        right.Holds("sprk_claimscount", 4).Should().BeTrue();
    }

    [Fact]
    public async Task CreateAsync_AValueThePersonSent_BesideAFamilysValueThatCannotBeWritten_HasNoEntry()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_goods"] = "Bolts" },
            [Rule("sprk_title", "sprk_claimscount", Text), Rule("sprk_goods", "sprk_goodsnotes", Memo)],
            new() { ["sprk_claimscount"] = 9 });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Columns.Should().Equal("sprk_goodsnotes");
    }

    // A choice or a yes/no that the body names as empty stays empty: the engine takes it as sent.
    [Fact]
    public async Task CreateAsync_AChoiceOrYesNoThePersonEmptied_StaysEmpty_AndIsRecordedAsTheFamilysValue()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_markform"] = new OptionSetValue(3), ["sprk_isdivisional"] = true },
            [Rule("sprk_markform", "sprk_markform", OptionSet), Rule("sprk_isdivisional", "sprk_isdivisional", CreateTimeFieldMapping.FieldTypeBoolean)],
            new() { ["sprk_markform"] = null, ["sprk_isdivisional"] = null });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values.Should().BeEmpty();
        right.Holds("sprk_markform", 3).Should().BeTrue();
        right.Holds("sprk_isdivisional", true).Should().BeTrue();
        IpFamilyValues.WasGivenAValue(right.Id, "sprk_markform", IpFamilyValues.Parse(right.Record)).Should().BeTrue();
    }

    // Known limit: the create takes an empty text or number in the body as "not sent" and fills it.
    [Fact]
    public async Task CreateAsync_ATextOrNumberThePersonEmptied_IsFilledByTheCreate_AndRecordedAsAnyValueThatLanded()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_claimscount"] = 4 },
            [Rule("sprk_title", "sprk_title", Text), Rule("sprk_claimscount", "sprk_claimscount", Number)],
            new() { ["sprk_title"] = null, ["sprk_claimscount"] = null });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values["sprk_title"].Should().Be("The family's");
        right.Holds("sprk_title", "The family's").Should().BeTrue();
        right.Holds("sprk_claimscount", 4).Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_issecure")]
    [InlineData("sprk_accesspermission")]
    public async Task CreateAsync_AFamilyWhoseValuesMayNotBeCopiedToTheRight_LeavesNoEntry(string column)
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new()
            {
                ["sprk_title"] = "The family's",
                ["sprk_markform"] = new OptionSetValue(3),
                ["sprk_claims"] = 4,
                [column] = column == "sprk_issecure" ? true : new OptionSetValue(100000002),
            },
            [
                Rule("sprk_title", "sprk_title", Text),
                Rule("sprk_nothing", "sprk_goodsnotes", Memo),
                Rule("sprk_markform", "sprk_markform", OptionSet),
                Rule("sprk_claims", "sprk_claimscount", Number),
            ],
            new() { ["sprk_markform"] = null, ["sprk_claimscount"] = 9 });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values.Keys.Should().Equal("sprk_claimscount");
        right.Record.Should().BeNull();
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("emptied")]
    public async Task CreateAsync_AValueThatIsNotThereWhenItIsReadBack_HasNoEntry(string what)
    {
        var (_, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_goods"] = "Bolts" },
            [Rule("sprk_title", "sprk_title", Text), Rule("sprk_goods", "sprk_goodsnotes", Memo)],
            arrange: r => r.Meanwhile = held =>
            {
                if (what == "changed")
                    held.Values["sprk_title"] = "Edited";
                else
                    held.Values.Remove("sprk_title");
            });

        right.Columns.Should().Equal("sprk_goodsnotes");
    }

    [Fact]
    public async Task CreateAsync_AValueDroppedOnItsOwn_TakesNoOtherColumnsEntryWithIt()
    {
        _scripted.NoAppendToIn.Add(("contacts", Assignee));
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_contact"] = new EntityReference("contact", Assignee), ["sprk_markform"] = new OptionSetValue(3) },
            [
                Rule("sprk_contact", "sprk_assignedto", Lookup),
                Rule("sprk_markform", "sprk_markform", OptionSet),
                Rule("sprk_nothing", "sprk_goodsnotes", Memo),
            ],
            new() { ["sprk_markform"] = null });

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        outcome.MappingWarnings.Should().ContainSingle(w => w.Code == RecordCreationWarning.MappedValueDroppedCode && w.Column == "sprk_assignedto");
        right.Values.Should().BeEmpty();
        right.Columns.Should().BeEquivalentTo("sprk_markform", "sprk_goodsnotes");
        right.Holds("sprk_markform", 3).Should().BeTrue();
        right.Holds("sprk_goodsnotes", null).Should().BeTrue();
    }

    [Fact]
    public async Task CreateAsync_WhenAPushCameFirst_ItsEntryStays()
    {
        var (_, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_goods"] = "Bolts" },
            [Rule("sprk_title", "sprk_title", Text), Rule("sprk_goods", "sprk_goodsnotes", Memo)],
            arrange: r => r.Meanwhile = held => held.Record = $"1;sprk_title:{IpFamilyValues.ChangedSince}");

        IpFamilyValues.Parse(right.Record)["sprk_title"].Should().Be(IpFamilyValues.ChangedSince);
        right.Holds("sprk_goodsnotes", "Bolts").Should().BeTrue();
    }

    [Fact]
    public async Task CreateAsync_WhenTheRecordCannotBeWritten_TheRightStands()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's" }, [Rule("sprk_title", "sprk_title", Text)], arrange: r => r.Faults = true);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        outcome.Warnings.Should().BeEmpty();
        right.Writes.Should().Be(0);
    }

    [Fact]
    public async Task CreateAsync_ARightsValuesFromAnotherSource_AreNotRecorded()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The matter's" }, [Rule("sprk_title", "sprk_title", Text)], sourceTable: "sprk_matter");

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values["sprk_title"].Should().Be("The matter's");
        right.JournalAtRead.Should().Be(-1, "nothing is read or written for the record");
    }
}
