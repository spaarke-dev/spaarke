using System.Data;
using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// spaarke-ip-module-r1 (FR-13, FR-20; DEF-31) — a family push into the rights of an IP family: a field that holds what the family gave last is
/// updated on every right; one changed on a right, in whatever way, keeps its value and comes back as a Confirm item; a confirmed one is
/// overwritten and follows the family again. The application marks the columns before the values are written and records what the family gave
/// after them, so no entry describes an older value once a new one may be there. Another table's
/// push is unchanged (the other tests of this class).
/// </summary>
/// <remarks>Direct calls of the preview and the apply. One scripted set of rights serves the person's query, the push's write as the person
/// and the application's read and write, on real row versions, so what lands between two steps is what the next step sees.</remarks>
public partial class FieldMappingPushFamilyContractTests
{
    private static readonly Guid FamilyId = Guid.Parse("16616616-3333-4000-8000-000000000166");
    private const string Given = "GIVEN-NOW";
    private const string Before = "GIVEN-BEFORE";
    private const string Own = "MY-OWN-VALUE";

    /// <summary>The rights, as Dataverse holds them: SDK values, a row version, and what the person's own read leaves out.</summary>
    private sealed class RightsWorld : IImpersonatedCommunicationQuery, ILogger
    {
        private readonly Dictionary<Guid, Dictionary<string, object>> _rows = [];
        private readonly Dictionary<Guid, long> _versions = [];

        public RightsWorld()
        {
            foreach (var id in new[] { ChildA, ChildB, ChildC })
                (_rows[id], _versions[id]) = ([], 1);

            Application.Setup(e => e.GetEntitySetNameAsync("sprk_ipright", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_iprights");
            Application.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id)
                {
                    ["ownerid"] = new EntityReference("team", Guid.NewGuid()),
                    ["sprk_issecure"] = false,
                });
            Application.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken token) =>
                {
                    query.EntityName.Should().Be("sprk_ipright");
                    var asked = query.Criteria.Conditions.Single().Values.Cast<Guid>().ToList();
                    ApplicationReads.AddRange(asked);
                    ApplicationReadTokens.Add(token);
                    OnApplicationRead?.Invoke(ApplicationReadTokens.Count);
                    return Task.FromResult(new EntityCollection(asked.Where(id => !NotForTheApplication.Contains(id)).Select(id =>
                    {
                        var row = new Entity("sprk_ipright", id) { ["versionnumber"] = _versions[id] };
                        foreach (var column in query.ColumnSet.Columns.Where(_rows[id].ContainsKey))
                            row[column] = _rows[id][column];
                        return row;
                    }).ToList()));
                });
            Application.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    "sprk_ipright", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken token) =>
                {
                    fields.Keys.Should().Equal(IpFamilyValues.Column);
                    var held = IpFamilyValues.Parse(this[id, IpFamilyValues.Column] as string);
                    var marks = fields[IpFamilyValues.Column].Equals(this[id, IpFamilyValues.Column])
                        || IpFamilyValues.Parse((string)fields[IpFamilyValues.Column]).Any(e => e.Value == IpFamilyValues.ChangedSince && held.GetValueOrDefault(e.Key) != e.Value);
                    if (!marks)
                        token.CanBeCanceled.Should().BeFalse("the values are written, so the last step is not the request's to cancel");
                    (marks ? BeforeMark : BeforeRecord)?.Invoke(id);
                    if (version != _versions[id].ToString(CultureInfo.InvariantCulture))
                        return Task.FromException(new DBConcurrencyException());
                    Set(id, IpFamilyValues.Column, fields[IpFamilyValues.Column]);
                    Order.Add(marks ? "mark" : "record");
                    return Task.CompletedTask;
                });
        }

        public Mock<IGenericEntityService> Application { get; } = new();

        /// <summary>Rights the person's own query does not return, and rights the application's read does not.</summary>
        public HashSet<Guid> NotForThePerson { get; } = [];

        public HashSet<Guid> NotForTheApplication { get; } = [];

        /// <summary>Columns the person's own read returns as empty (field security).</summary>
        public HashSet<string> SecuredForThePerson { get; } = [];

        /// <summary>What the metadata says of a column's field security; null: it says nothing.</summary>
        public Func<string, bool?>? IsSecured { get; set; }

        /// <summary>Lookup columns of the right, each with the table it references.</summary>
        public Dictionary<string, string> Lookups { get; } = [];

        public bool MetadataFaults { get; set; }

        public List<string?> PersonQueries { get; } = [];

        public List<Guid> ApplicationReads { get; } = [];

        public List<CancellationToken> ApplicationReadTokens { get; } = [];

        public List<string> Order { get; } = [];

        public List<string> Log { get; } = [];

        public Action<int>? OnApplicationRead { get; set; }

        /// <summary>Runs just before the application's write reaches the row: the mark before the values, and the record after them.</summary>
        public Action<Guid>? BeforeMark { get; set; }

        public Action<Guid>? BeforeRecord { get; set; }

        public long Version(Guid id) => _versions[id];

        public object? this[Guid id, string column] => _rows[id].GetValueOrDefault(column);

        /// <summary>Any write of a right, by anybody: the value, and the row's next version.</summary>
        public void Set(Guid id, string column, object? value)
        {
            _versions[id]++;
            if (value is null)
                _rows[id].Remove(column);
            else
                _rows[id][column] = value;
        }

        /// <summary>The right holds <paramref name="holds"/>, and the family gave it <paramref name="given"/> last (null: it had nothing).</summary>
        public void Recorded(Guid id, object? holds, object? given, string column = Column)
        {
            Set(id, column, holds);
            Set(id, IpFamilyValues.Column, IpFamilyValues.Merge(
                this[id, IpFamilyValues.Column] as string, new Dictionary<string, string> { [column] = Print(id, given, column) }).Text);
        }

        public string? Entry(Guid id, string column = Column) =>
            IpFamilyValues.Parse(this[id, IpFamilyValues.Column] as string).GetValueOrDefault(column);

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
        {
            callerSystemUserId.Should().Be(CallerSystemUserId);
            PersonQueries.Add(odataQuery);
            IEnumerable<Dictionary<string, object?>> rows;
            if (entitySetName == "EntityDefinitions(LogicalName='sprk_ipright')/Attributes")
            {
                if (MetadataFaults)
                    return Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(new HttpRequestException("x"));
                rows = new[] { Column, "sprk_title", "sprk_other" }.Concat(Lookups.Keys).Select(name =>
                {
                    var row = new Dictionary<string, object?>
                    {
                        ["LogicalName"] = name,
                        ["AttributeType"] = Lookups.ContainsKey(name) ? "Lookup" : "String",
                        ["IsValidODataAttribute"] = true,
                    };
                    if ((IsSecured is null ? SecuredForThePerson.Contains(name) : IsSecured(name)) is { } secured && odataQuery!.Contains("IsSecured", StringComparison.Ordinal))
                        row["IsSecured"] = secured;
                    return row;
                });
            }
            else
            {
                entitySetName.Should().Be("sprk_iprights");
                rows = _rows.Where(r => !NotForThePerson.Contains(r.Key) && odataQuery!.Contains(r.Key.ToString("D"), StringComparison.Ordinal)).Select(r =>
                {
                    var row = new Dictionary<string, object?>
                    {
                        ["sprk_iprightid"] = r.Key.ToString("D"),
                        [RecordFamilyReader.NameColumnOf("sprk_ipright")!] = $"Right {(r.Key == ChildA ? 'A' : r.Key == ChildB ? 'B' : 'C')}",
                    };
                    foreach (var (column, value) in r.Value.Where(v => !SecuredForThePerson.Contains(v.Key) && odataQuery!.Contains(v.Key, StringComparison.Ordinal)))
                    {
                        row[value is EntityReference ? $"_{column}_value" : column] = value switch
                        {
                            Money money => money.Value,
                            OptionSetValue choice => choice.Value,
                            EntityReference reference => reference.Id.ToString("D").ToUpperInvariant(),
                            DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            _ => value,
                        };
                    }

                    return row;
                });
            }

            return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(
                rows.Select(r => r.ToDictionary(c => c.Key, c => JsonSerializer.SerializeToElement(c.Value))).ToList());
        }

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Log.Add($"{logLevel}: {formatter(state, exception)}");
    }

    private static string Print(Guid id, object? value, string column = Column) =>
        IpFamilyValues.Fingerprint(id, column, IpFamilyValues.Canonical(value)!);

    private static FieldMappingRuleDto RuleFor(string column) => new()
    {
        Id = Guid.NewGuid(),
        SourceField = column,
        SourceFieldType = "Text",
        TargetField = column,
        TargetFieldType = "Text",
        Priority = 1,
        MappingType = "Copy",
    };

    private static FieldMappingPushSourceGate GateOf(RightsWorld rights, string source, Guid? id = null) => new(
        rights.Application.Object, source, id ?? (source == "sprk_ipfamily" ? FamilyId : MatterId),
        _ => Task.FromResult<(Guid? TeamId, string? Refusal)>((null, null)));

    private static Task<PushFieldMappingsResponse> PreviewIp(
        RightsWorld rights, string? value = Given, string source = "sprk_ipfamily", bool hiddenSource = false, Guid? sourceId = null) =>
        FieldMappingPushFamily.PreviewAsync(
            new FieldMappingPushFamily.PreviewInput(
                "sprk_ipright",
                [.. new[] { ChildA, ChildB, ChildC }.Select((id, i) => new RecordFamilyMember(
                    "sprk_ipright", id, $"Right {(char)('A' + i)}", null, null, null, RecordFamilyEdges.FamilyKind.Filing, null, null, 1))],
                false, [RuleFor(Column)], new Dictionary<string, object?> { [Column] = value },
                new Dictionary<FieldMappingRuleDto, LookupBindPlan>(), 0, (_, _) => false, SourceGate: GateOf(rights, source, sourceId),
                HiddenSourceFields: hiddenSource ? new HashSet<string> { Column } : null),
            "token", CallerSystemUserId, new FamilyProbe(writable: [ChildA, ChildB, ChildC]), rights, rights.Application.Object, null,
            CancellationToken.None, rights);

    private sealed record IpApplied(
        int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] Results,
        Dictionary<Guid, Dictionary<string, object?>> Writes, List<PushConfirmItem> Confirm);

    private static async Task<IpApplied> ApplyIp(
        RightsWorld rights, IEnumerable<PushConfirmItem>? confirmed = null, string? value = Given, string source = "sprk_ipfamily",
        bool withCallerQuery = true, Action<Guid>? afterValues = null, Guid[]? writable = null, string[]? columns = null, CancellationToken ct = default,
        Action<Guid>? beforeValues = null, bool rightsFault = false, bool hiddenSource = false, Guid? sourceId = null,
        FieldMappingEndpoints.PushChildBudget? budget = null)
    {
        var writes = new Dictionary<Guid, Dictionary<string, object?>>();
        var writer = new Mock<IFieldMappingDataverseService>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync(
                "sprk_ipright", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid id, Dictionary<string, object?> payload, Guid? person, CancellationToken _) =>
            {
                person.Should().Be(CallerSystemUserId, "the values are written as the person");
                payload.Should().NotContainKey(IpFamilyValues.Column, "no write of a person holds the record");
                beforeValues?.Invoke(id);
                writes[id] = new Dictionary<string, object?>(payload);
                foreach (var (column, written) in payload)
                    rights.Set(id, column, written);
                rights.Order.Add("values");
                afterValues?.Invoke(id);
            })
            .Returns(Task.CompletedTask);

        var confirmList = new List<PushConfirmItem>();
        columns ??= [Column];
        writable ??= [ChildA, ChildB, ChildC];
        var (updated, failed, skipped, errors, results) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            GateOf(rights, source, sourceId),
            writer.Object,
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            [.. columns.Select(RuleFor)],
            columns.ToDictionary(c => c, object? (_) => value),
            "sprk_ipright",
            [ChildA, ChildB, ChildC],
            CallerSystemUserId,
            rights,
            ct,
            appOnlyEntities: rights.Application.Object,
            callerQuery: withCallerQuery ? rights : null,
            writableAmong: (ids, _) => rightsFault
                ? Task.FromException<IReadOnlyCollection<Guid>>(new HttpRequestException("no answer"))
                : Task.FromResult<IReadOnlyCollection<Guid>>([.. ids.Intersect(writable)]),
            confirmedOverwrites: confirmed?.Select(c => new PushConfirmedOverwrite { RecordId = c.RecordId, Column = c.Column, Token = c.Token }).ToArray(),
            confirmItems: confirmList,
            hiddenSourceFields: hiddenSource ? new HashSet<string> { Column } : null,
            budget: budget);
        return new IpApplied(updated, failed, skipped, errors, results, writes, confirmList);
    }

    /// <summary>A and C hold the family's value already; B holds what <paramref name="holds"/> says, and the family gave it <paramref name="given"/>.</summary>
    private static RightsWorld OnlyB(object? holds, object? given)
    {
        var rights = new RightsWorld();
        rights.Recorded(ChildA, Given, Given);
        rights.Recorded(ChildB, holds, given);
        rights.Recorded(ChildC, Given, Given);
        return rights;
    }

    // ───────────────────────── the table: preview and apply give one answer ─────────────────────────

    [Theory]
    [InlineData(Given, "same")] // already the family's new value, with an old fingerprint
    [InlineData(Before, "written")]
    [InlineData(Own, "confirm")]
    [InlineData(null, "confirm")] // emptied on the right
    [InlineData(Own, "confirm", false)] // nothing recorded, another value
    [InlineData(null, "written", false)] // nothing recorded, empty
    public async Task Ip_EachRowOfTheTable_ThePreviewSaysWhatTheApplyDoes(string? holds, string expected, bool recorded = true)
    {
        var rights = OnlyB(holds, Before);
        if (!recorded)
            rights.Set(ChildB, IpFamilyValues.Column, null);

        var preview = await PreviewIp(rights);
        var applied = await ApplyIp(rights);

        preview.Changes!.Select(c => (c.RecordId, c.From, c.To)).Should().Equal(expected == "written" ? [(ChildB, holds, Given)] : []);
        preview.ConfirmItems!.Select(c => (c.RecordId, c.Old, c.New)).Should().Equal(expected == "confirm" ? [(ChildB, holds, Given)] : []);
        preview.Errors.Should().BeEmpty();
        applied.Writes.Keys.Should().Equal(expected == "written" ? [ChildB] : []);
        applied.Confirm.Should().BeEquivalentTo(preview.ConfirmItems, "the apply asks about what the preview showed, with the same token");
        applied.Errors.Should().BeEmpty();
        (applied.Updated, applied.Skipped).Should().Be(expected == "written" ? (1, 2) : (0, 3));
        rights[ChildB, Column].Should().Be(expected == "written" ? Given : holds);
        applied.Results.Any(r => r.RecordId == ChildB && r.Status == FieldMappingStatus.Skipped && r.ErrorMessage == FieldMappingPushFamilyValues.KeptMessage)
            .Should().Be(expected == "confirm");
    }

    [Fact]
    public async Task Ip_AnEditMadeAnywhere_IsAskedAbout_AfterAPushThatRecordedTheFamilysValue()
    {
        var rights = OnlyB(Before, Before);
        await ApplyIp(rights);
        rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
        rights.Set(ChildB, Column, Own); // in a grid, on a form, by an import: nothing marks it

        var applied = await ApplyIp(rights, value: "NEXT");

        rights[ChildA, Column].Should().Be("NEXT");
        rights[ChildB, Column].Should().Be(Own);
        applied.Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == Own && c.New == "NEXT");
    }

    // ───────────────────────── the confirmation ─────────────────────────

    [Fact]
    public async Task Ip_AConfirmedField_IsOverwritten_ThenRecorded_AndFollowsTheFamilyAgain()
    {
        var rights = OnlyB(Own, Before);
        using var request = new CancellationTokenSource();

        var applied = await ApplyIp(rights, (await PreviewIp(rights)).ConfirmItems, ct: request.Token);

        applied.Confirm.Should().BeEmpty();
        applied.Writes[ChildB].Should().Equal(new Dictionary<string, object?> { [Column] = Given });
        rights.Order.Should().Equal("mark", "values", "record");
        rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
        (await ApplyIp(rights, value: "NEXT")).Confirm.Should().BeEmpty();
        rights[ChildB, Column].Should().Be("NEXT");
    }

    [Fact]
    public async Task Ip_AConfirmationWhoseOldValueHasChanged_IsNotHonoured_AndIsAskedAgain()
    {
        var rights = OnlyB(Own, Before);
        var shown = (await PreviewIp(rights)).ConfirmItems;
        rights.Set(ChildB, Column, "EDITED-AGAIN");

        var applied = await ApplyIp(rights, shown);

        applied.Writes.Should().BeEmpty();
        applied.Confirm.Should().ContainSingle().Which.Old.Should().Be("EDITED-AGAIN");
    }

    [Fact]
    public async Task Ip_AConfirmationNamingAnotherRecordOrColumn_ChangesNothing()
    {
        var rights = OnlyB(Own, Before);
        var shown = (await PreviewIp(rights)).ConfirmItems!.Single();

        var applied = await ApplyIp(rights, [shown with { RecordId = ChildA }, shown with { Column = "sprk_other" }, shown with { Token = "x" }]);

        applied.Writes.Should().BeEmpty();
        applied.Confirm.Should().ContainSingle().Which.RecordId.Should().Be(ChildB);
    }

    // ───────────────────────── a value the person can't see ─────────────────────────

    [Fact]
    public async Task Ip_AValueThePersonCannotSee_IsNotTakenForEmpty_AndIsNotShown_ButCanBeConfirmed()
    {
        var rights = OnlyB(Own, Before);
        rights.SecuredForThePerson.Add(Column);

        var preview = await PreviewIp(rights);
        var unconfirmed = await ApplyIp(rights);

        preview.Changes.Should().BeEmpty();
        preview.ConfirmItems.Should().HaveCount(3).And.OnlyContain(c => c.Old == "Empty, or a value you can't see" && c.New == Given);
        unconfirmed.Writes.Should().BeEmpty();
        unconfirmed.Confirm.Should().BeEquivalentTo(preview.ConfirmItems);
        JsonSerializer.Serialize(new { preview, unconfirmed.Confirm, unconfirmed.Results }).Should().NotContain(Own);
        rights.Log.Should().NotContain(l => l.Contains(Own, StringComparison.Ordinal));

        var confirmed = await ApplyIp(rights, preview.ConfirmItems);
        confirmed.Writes.Keys.Should().BeEquivalentTo([ChildA, ChildB, ChildC]);
        (confirmed.Updated, confirmed.Skipped).Should().Be((3, 0));
    }

    [Theory]
    [InlineData(false)] // the metadata says that the column is secured
    [InlineData(true)] // it doesn't say
    public async Task Ip_AFieldThePersonCannotSee_GivesOneAnswer_WhateverItHolds(bool metadataIsSilent)
    {
        var answers = new List<string>();
        foreach (var (holds, given) in new (string?, string?)[]
                 {
                     (Given, Given), (Given, Before), (Before, Before), (Own, Before), (null, Before), (null, null), ("12.50", "12.50"),
                 })
        {
            foreach (var recorded in new[] { true, false })
            {
                var rights = OnlyB(holds, given);
                if (!recorded)
                    rights.Set(ChildB, IpFamilyValues.Column, null);
                rights.SecuredForThePerson.Add(Column);
                rights.IsSecured = _ => metadataIsSilent ? null : true;

                var preview = await PreviewIp(rights);
                var asked = await ApplyIp(rights);
                asked.Confirm.Should().BeEquivalentTo(preview.ConfirmItems);
                var confirmed = await ApplyIp(rights, preview.ConfirmItems!.Where(c => c.RecordId == ChildB));
                rights[ChildB, Column].Should().Be(Given);

                answers.Add(JsonSerializer.Serialize(new object[]
                {
                    preview,
                    new object[] { asked.Updated, asked.Failed, asked.Skipped, asked.Errors, asked.Results, asked.Confirm },
                    new object[] { confirmed.Updated, confirmed.Failed, confirmed.Skipped, confirmed.Errors, confirmed.Results, confirmed.Confirm },
                }));
            }
        }

        answers.Distinct().Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, "written")]
    [InlineData(true, "confirm")]
    [InlineData(null, "confirm")]
    public async Task Ip_AnEmptyField_IsShownAsEmpty_OnlyWhenTheMetadataSaysItIsNotSecured(bool? secured, string expected)
    {
        var rights = OnlyB(null, null);
        rights.IsSecured = _ => secured;

        var preview = await PreviewIp(rights);
        var applied = await ApplyIp(rights);

        preview.Changes!.Select(c => (c.RecordId, c.From)).Should().Equal(expected == "written" ? [(ChildB, null)] : []);
        preview.ConfirmItems!.Select(c => (c.RecordId, c.Old)).Should().Equal(expected == "confirm" ? [(ChildB, FieldMappingPushFamilyValues.HiddenOldValue)] : []);
        applied.Writes.Keys.Should().Equal(expected == "written" ? [ChildB] : []);
    }

    [Fact]
    public async Task Ip_WhenTheTargetsMetadataCannotBeRead_NoRightIsWritten()
    {
        var rights = OnlyB(Before, Before);
        rights.MetadataFaults = true;

        var applied = await ApplyIp(rights);

        applied.Writes.Should().BeEmpty();
        applied.Failed.Should().Be(3);
        applied.Errors.Should().OnlyContain(e => e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
    }

    [Theory]
    [InlineData(Before, Before)] // the field follows the family
    [InlineData(Given, Given)]
    [InlineData(null, null)]
    [InlineData(Own, Before)]
    [InlineData(Given, Before)]
    [InlineData(null, Before)]
    public async Task Ip_AFamilyValueThePersonCannotSee_IsNeverShown_DecidesNothing_AndIsAlwaysAskedAbout(string? holds, string? given)
    {
        var rights = OnlyB(holds, given);
        var value = holds == Given ? Given : "NOT-FOR-THEM";

        var preview = await PreviewIp(rights, value, hiddenSource: true);
        var applied = await ApplyIp(rights, value: value, hiddenSource: true);

        foreach (var other in new[] { "SOMETHING-ELSE", null })
        {
            JsonSerializer.Serialize(await PreviewIp(rights, other, hiddenSource: true))
                .Should().Be(JsonSerializer.Serialize(preview), "no part of the answer depends on the value");
        }

        preview.Changes.Should().BeEmpty();
        preview.ConfirmItems!.Select(c => (c.RecordId, c.Old, c.New)).Should().Equal(
            (ChildA, Given, "Nothing, or a value you can't see"),
            (ChildB, holds, "Nothing, or a value you can't see"),
            (ChildC, Given, "Nothing, or a value you can't see"));
        applied.Confirm.Should().BeEquivalentTo(preview.ConfirmItems);
        applied.Writes.Should().BeEmpty();
        (applied.Updated, applied.Skipped).Should().Be((0, 3));

        var confirmed = await ApplyIp(rights, preview.ConfirmItems, value, hiddenSource: true);
        rights[ChildB, Column].Should().Be(value);
        (JsonSerializer.Serialize(new { preview, applied.Confirm, applied.Results, applied.Errors, r = confirmed.Results, e = confirmed.Errors })
         + string.Concat(rights.Log)).Should().NotContain("NOT-FOR-THEM");
    }

    [Fact]
    public async Task Ip_WhenThePersonCanSeeNeitherValue_TheAnswerIsTheSame_WhateverTheFamilyHolds()
    {
        var rights = OnlyB(Own, Before);
        rights.SecuredForThePerson.Add(Column);

        var preview = await PreviewIp(rights, hiddenSource: true);
        var other = await PreviewIp(rights, "SOMETHING-ELSE", hiddenSource: true);

        preview.ConfirmItems.Should().HaveCount(3).And.OnlyContain(c =>
            c.Old == FieldMappingPushFamilyValues.HiddenOldValue && c.New == FieldMappingPushFamilyValues.HiddenValue);
        JsonSerializer.Serialize(preview).Should().Be(JsonSerializer.Serialize(other), "no part of the answer depends on the value");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ip_AConfirmation_CountsOnlyForTheSourceRecordItWasGivenFor(bool hiddenSource)
    {
        var rights = OnlyB(Own, Before);

        var applied = await ApplyIp(
            rights, (await PreviewIp(rights, sourceId: MatterId, hiddenSource: hiddenSource)).ConfirmItems, hiddenSource: hiddenSource);

        applied.Writes.Should().BeEmpty();
        applied.Confirm.Should().HaveCount(hiddenSource ? 3 : 1);
    }

    [Fact]
    public async Task Ip_AConfirmationOfAFamilyColumnThePersonCannotSee_CountsWhateverItHoldsByThen_ForItsRightAndColumnOnly()
    {
        var rights = OnlyB(Own, Before);
        var whileEmpty = (await PreviewIp(rights, null, hiddenSource: true)).ConfirmItems!;
        var forB = whileEmpty.Single(c => c.RecordId == ChildB);
        var forA = whileEmpty.Single(c => c.RecordId == ChildA);

        var refused = await ApplyIp(rights, [forA with { RecordId = ChildB }, forB with { Column = "sprk_title" }], hiddenSource: true);
        refused.Writes.Should().BeEmpty();
        refused.Confirm.Should().HaveCount(3);

        var applied = await ApplyIp(rights, [forB], hiddenSource: true);
        applied.Writes.Keys.Should().Equal(ChildB);
        rights[ChildB, Column].Should().Be(Given);
        rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
    }

    [Theory]
    [InlineData("sprk_ipfamily", false)]
    [InlineData("sprk_ipfamily", true)] // no answer
    [InlineData("sprk_matter", false)]
    public async Task Ip_AConfirmedFamilyColumnThePersonCannotSee_NeedsTheirWriteOnTheRight_WhateverItHolds(string source, bool noAnswer)
    {
        foreach (var value in new[] { Given, null })
        {
            var rights = OnlyB(Own, Before);
            var asked = (await PreviewIp(rights, value, source, hiddenSource: true)).ConfirmItems;

            var applied = await ApplyIp(rights, asked, value, source, writable: [ChildA], rightsFault: noAnswer, hiddenSource: true);

            (applied.Updated, applied.Failed, applied.Skipped).Should().Be(noAnswer ? (0, 3, 0) : (1, 2, 0));
            applied.Errors.Select(e => (e.RecordId, e.ReasonCode)).Should().Equal(
                (noAnswer ? new[] { ChildA, ChildB, ChildC } : [ChildB, ChildC]).Select(id => (id, (string?)FieldMappingEndpoints.ChildNotWritableCode)));
            applied.Writes.Keys.Should().Equal(value is null || noAnswer ? [] : [ChildA]);
        }
    }

    [Fact]
    public void Ip_ARuleOnAFamilyColumnThePersonCannotSee_HasOneResult_AndItsProblemIsLoggedByItsIdOnly()
    {
        var hidden = new HashSet<string> { Column };
        var rights = new RightsWorld();
        FieldMappingPushFamilyValues.RuleOutcome Outcome(FieldMappingRuleDto rule, object? value) =>
            FieldMappingPushFamilyValues.ApplyRule(rule, new Dictionary<string, object?> { [Column] = value }, hidden, null, rights);

        foreach (var rule in new[]
                 {
                     RuleFor(Column), // written
                     RuleFor(Column) with { TargetFieldType = "Number" }, // the types do not fit
                     RuleFor(Column) with { MappingType = "Default" },
                     RuleFor(Column) with { TargetField = "sprk_regardingrecordid" },
                 })
        {
            var (with, without) = (Outcome(rule, "NOT-FOR-THEM"), Outcome(rule, null));
            with.Result.Should().BeEquivalentTo(without.Result);
            (with.Key, with.Hidden).Should().Be((without.Key, without.Hidden));
            without.Key.Should().Be(rule.MappingType == "Default" || rule.TargetField != Column ? null : Column);
        }

        rights.Log.Should().ContainSingle("only the value that does not fit is a problem");
        rights.Log.Single().Should().NotContain("NOT-FOR-THEM");
    }

    [Fact]
    public async Task Ip_AConfirmationOfAFieldThePersonCannotSee_StillNeedsTheFamilysValueTheyWereShown()
    {
        var rights = OnlyB(Own, Before);
        rights.SecuredForThePerson.Add(Column);

        var applied = await ApplyIp(rights, (await PreviewIp(rights)).ConfirmItems, value: "NEXT");

        applied.Writes.Should().BeEmpty();
        applied.Confirm.Should().HaveCount(3);
    }

    [Fact]
    public async Task Ip_NoAnswerAndNoLogHoldsTheRecord_AndThePersonNeverReadsIt()
    {
        var rights = OnlyB(Own, Before);
        rights.Set(ChildC, Column, Before);

        var preview = await PreviewIp(rights);
        var applied = await ApplyIp(rights);

        rights.PersonQueries.Should().NotBeEmpty().And.NotContain(q => q!.Contains(IpFamilyValues.Column, StringComparison.OrdinalIgnoreCase));
        var said = JsonSerializer.Serialize(new { preview, applied.Confirm, applied.Results, applied.Errors }) + string.Concat(rights.Log);
        said.Should().NotContain(Print(ChildB, Before)).And.NotContain(Print(ChildB, Given)).And.NotContain(IpFamilyValues.Column);
        string.Concat(rights.Log).Should().NotContain(Own).And.NotContain(Given).And.NotContain(Before);
    }

    // ───────────────────────── a read that fails or does not answer ─────────────────────────

    [Fact]
    public async Task Ip_TheApplicationReadsOnlyRightsThePersonsOwnReadReturned()
    {
        var rights = OnlyB(Before, Before);
        rights.NotForThePerson.Add(ChildC);

        var preview = await PreviewIp(rights);
        var applied = await ApplyIp(rights);

        rights.ApplicationReads.Should().NotContain(ChildC).And.Contain(ChildB);
        preview.Errors.Should().ContainSingle(e => e.RecordId == ChildC && e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
        applied.Errors.Should().ContainSingle(e => e.RecordId == ChildC && e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
        applied.Writes.Keys.Should().Equal(ChildB);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ip_WhenTheApplicationCannotReadARight_ThePreviewFails_AndTheApplyDoesNotWriteIt(bool faults)
    {
        var rights = OnlyB(null, null); // as the person sees it: empty
        rights.NotForTheApplication.Add(ChildB);
        if (faults)
            rights.OnApplicationRead = _ => throw new HttpRequestException("the read failed");

        var preview = () => PreviewIp(rights);
        await (faults
            ? (Task)preview.Should().ThrowAsync<HttpRequestException>()
            : preview.Should().ThrowAsync<InvalidOperationException>().WithMessage("A record could not be checked for fields edited on it."));

        var applied = await ApplyIp(rights);

        applied.Writes.Should().BeEmpty();
        applied.Errors.Should().Contain(e => e.RecordId == ChildB && e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
        applied.Failed.Should().Be(faults ? 3 : 1);
    }

    [Fact]
    public async Task Ip_WithNoQueryAsThePerson_NothingIsWritten()
    {
        var applied = await ApplyIp(OnlyB(Before, Before), withCallerQuery: false);

        applied.Writes.Should().BeEmpty("a push never overwrites what it could not check");
        applied.Failed.Should().Be(3);
        applied.Errors.Should().OnlyContain(e => e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
    }

    [Theory]
    [InlineData("2;sprk_clientreference:0123456789abcdef")]
    [InlineData("1;sprk_clientreference:0123")]
    [InlineData("sprk_clientreference")]
    public async Task Ip_ARecordThatCannotBeRead_IsNoRecord_AFilledFieldIsAsked_AnEmptyOneIsWritten(string stored)
    {
        var rights = OnlyB(Own, Before);
        rights.Set(ChildB, IpFamilyValues.Column, stored);
        rights.Set(ChildC, Column, null);
        rights.Set(ChildC, IpFamilyValues.Column, stored);

        var applied = await ApplyIp(rights);

        applied.Confirm.Should().ContainSingle().Which.RecordId.Should().Be(ChildB);
        applied.Writes.Keys.Should().Equal(ChildC);
        rights.Entry(ChildC).Should().Be(Print(ChildC, Given), "the record is written anew");
    }

    // ───────────────────────── between two steps ─────────────────────────

    [Theory]
    [InlineData(Own)] // another value
    [InlineData(Before)] // the old value put back
    [InlineData(null)] // emptied
    public async Task Ip_AnEditRightAfterTheValuesLanded_IsNotRecordedAsTheFamilys_AndTheNextPushAsks(string? edited)
    {
        var rights = OnlyB(Before, Before);

        var applied = await ApplyIp(rights, afterValues: id => rights.Set(id, Column, edited));

        (applied.Updated, applied.Failed).Should().Be((1, 0));
        rights.Entry(ChildB).Should().NotBe(Print(ChildB, Given));
        var next = await ApplyIp(rights, value: "NEXT");
        rights[ChildB, Column].Should().Be(edited);
        next.Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == edited);
    }

    [Theory]
    [InlineData(null)] // the family had nothing before
    [InlineData("none")] // nothing was recorded before
    public async Task Ip_AFieldThatWasEmpty_EmptiedAgainRightAfterTheValuesLanded_IsAskedAbout(string? recorded)
    {
        var rights = OnlyB(null, null);
        if (recorded == "none")
            rights.Set(ChildB, IpFamilyValues.Column, null);

        await ApplyIp(rights, afterValues: id => rights.Set(id, Column, null));

        rights.Entry(ChildB).Should().Be(IpFamilyValues.ChangedSince);
        (await ApplyIp(rights, value: "NEXT")).Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == null);
    }

    [Fact]
    public async Task Ip_AnEditBetweenTheReadBackAndTheRecord_IsReadAgain_AndNotRecorded()
    {
        var rights = OnlyB(Before, Before);
        rights.BeforeRecord = id =>
        {
            rights.BeforeRecord = null;
            rights.Set(id, Column, Own);
        };

        await ApplyIp(rights);

        rights.Entry(ChildB).Should().Be(IpFamilyValues.ChangedSince, "the row changed under the write, so it was decided again on what it holds");
        rights.Order.Should().Equal("mark", "values");
    }

    [Fact]
    public async Task Ip_AnotherPushsRecordInBetween_KeepsBothEntries()
    {
        var rights = OnlyB(Before, Before);
        rights.BeforeRecord = id =>
        {
            rights.BeforeRecord = null;
            rights.Recorded(id, "THEIRS", "THEIRS", "sprk_title");
        };

        await ApplyIp(rights);

        rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
        rights.Entry(ChildB, "sprk_title").Should().Be(Print(ChildB, "THEIRS", "sprk_title"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ip_TwoPushesOfOneField_TheLastValueIsTheOneRecorded_WhicheverRecordsFirst(bool theOtherIsRecordedFirst)
    {
        var rights = OnlyB(Before, Before);

        // The second push writes its value after the first one's, before the first one reads back.
        await ApplyIp(rights, afterValues: id =>
        {
            if (theOtherIsRecordedFirst)
                rights.Recorded(id, "SECOND", "SECOND");
            else
                rights.Set(id, Column, "SECOND");
        });
        if (!theOtherIsRecordedFirst)
            await ApplyIp(rights, value: "SECOND", writable: [ChildA, ChildB, ChildC]); // its last step: the value is there, its record is not

        rights.Entry(ChildB).Should().Be(Print(ChildB, "SECOND"));
        rights[ChildB, Column].Should().Be("SECOND");
    }

    [Theory]
    [InlineData("the read back fails")]
    [InlineData("the row keeps changing")]
    public async Task Ip_WhenTheLastStepFails_TheValuesStand_ThereIsOneWarning_AndTheNextPushAsks(string what)
    {
        var rights = OnlyB(Before, Before);
        var tries = 0;
        if (what == "the read back fails")
        {
            rights.OnApplicationRead = _ =>
            {
                if (rights.Order.Contains("values") && tries++ == 0)
                    throw new HttpRequestException("x");
            };
        }
        else
        {
            rights.BeforeRecord = id =>
            {
                tries++;
                rights.Set(id, "sprk_title", $"{tries}");
            };
        }

        var applied = await ApplyIp(rights);

        rights[ChildB, Column].Should().Be(Given);
        (applied.Updated, applied.Failed).Should().Be((1, 0));
        applied.Errors.Should().BeEmpty();
        rights.Log.Should().ContainSingle(l => l.StartsWith("Warning", StringComparison.Ordinal))
            .Which.Should().Contain(ChildB.ToString()).And.Contain(Column).And.NotContain(Given);
        tries.Should().Be(what == "the row keeps changing" ? IpFamilyValueWriter.MaxTries : 2, "the read that failed, and the next right's");
        rights.OnApplicationRead = null;
        rights.BeforeRecord = null;
        (await ApplyIp(rights, value: "NEXT")).Confirm.Should().Contain(c => c.RecordId == ChildB);
    }

    // ───────────────────────── the mark before the values ─────────────────────────

    [Theory]
    [InlineData("the record write fails", Before)] // the old value put back
    [InlineData("the record write fails", null)] // emptied
    [InlineData("the request is cancelled in flight", Before)]
    [InlineData("the request is cancelled in flight", null)]
    [InlineData("the outcome is not known", Before)]
    [InlineData("the outcome is not known", null)]
    public async Task Ip_WhenTheValueLandedAndItsRecordDidNot_WhatAPersonPutsThereNext_IsAskedAbout(string what, string? next)
    {
        var rights = OnlyB(Before, Before);
        using var request = new CancellationTokenSource();
        if (what == "the record write fails")
            rights.BeforeRecord = _ => throw new HttpRequestException("x");

        var push = () => ApplyIp(rights, ct: request.Token, afterValues: _ =>
        {
            if (what == "the request is cancelled in flight")
            {
                request.Cancel();
                throw new OperationCanceledException(request.Token);
            }

            if (what == "the outcome is not known")
                throw new TaskCanceledException("no answer in time");
        });
        if (what == "the request is cancelled in flight")
            await push.Should().ThrowAsync<OperationCanceledException>();
        else
            await push();
        rights.BeforeRecord = null;
        rights[ChildB, Column].Should().Be(Given);
        rights.Entry(ChildB).Should().Be(IpFamilyValues.ChangedSince);
        rights.Set(ChildB, Column, next);

        (await PreviewIp(rights)).ConfirmItems.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == next);
        var applied = await ApplyIp(rights);

        applied.Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == next);
        rights[ChildB, Column].Should().Be(next);
        IpFamilyValues.WasGivenAValue(ChildB, Column, IpFamilyValues.Parse(rights[ChildB, IpFamilyValues.Column] as string))
            .Should().BeTrue("Repair takes an empty one as emptied on the right");
    }

    // Stated limit: nothing is put back after a refused write, so the next push asks.
    [Fact]
    public async Task Ip_WhenThePersonsWriteIsRefused_TheMarkStays_AndTheNextPushAsks()
    {
        var rights = OnlyB(Before, Before);
        rights.Recorded(ChildB, "X", "X", "sprk_other");

        var applied = await ApplyIp(rights, beforeValues: _ => throw new HttpRequestException("refused", null, System.Net.HttpStatusCode.Forbidden));

        applied.Failed.Should().Be(1);
        applied.Errors.Should().ContainSingle(e => e.RecordId == ChildB && e.Error == FieldMappingEndpoints.ChildUpdateFailedMessage);
        rights[ChildB, Column].Should().Be(Before);
        rights.Order.Should().Equal("mark");
        rights.Entry(ChildB).Should().Be(IpFamilyValues.ChangedSince);
        rights.Entry(ChildB, "sprk_other").Should().Be(Print(ChildB, "X", "sprk_other"));
        (await ApplyIp(rights)).Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == Before);
    }

    [Fact]
    public async Task Ip_ARefusedPush_NeverLeavesAnOldEntryOnAnotherPushsValue()
    {
        var rights = OnlyB(Before, Before);

        // A marks. Before A's values are refused, B (a person confirms) marks and writes, and B's record write fails.
        await ApplyIp(rights, beforeValues: _ =>
        {
            rights.BeforeRecord = _ => throw new HttpRequestException("x");
            var asked = PreviewIp(rights, "THEIRS").GetAwaiter().GetResult().ConfirmItems;
            ApplyIp(rights, asked, "THEIRS").GetAwaiter().GetResult();
            rights.BeforeRecord = null;
            throw new HttpRequestException("refused", null, System.Net.HttpStatusCode.Forbidden);
        });

        rights[ChildB, Column].Should().Be("THEIRS");
        rights.Entry(ChildB).Should().Be(IpFamilyValues.ChangedSince);
        rights.Set(ChildB, Column, Before);
        (await ApplyIp(rights)).Confirm.Should().Contain(c => c.RecordId == ChildB && c.Old == Before);
    }

    [Theory]
    [InlineData(Own)]
    [InlineData(null)]
    public async Task Ip_ARightEditedBetweenItsDecisionAndItsMark_IsDecidedAgain(string? edited)
    {
        var rights = OnlyB(Before, Before);
        rights.BeforeMark = id =>
        {
            rights.BeforeMark = null;
            rights.Set(id, Column, edited);
        };

        var applied = await ApplyIp(rights);

        applied.Writes.Should().BeEmpty();
        applied.Errors.Should().BeEmpty();
        rights[ChildB, Column].Should().Be(edited);
        applied.Confirm.Should().ContainSingle(c => c.RecordId == ChildB && c.Old == edited);
        applied.Skipped.Should().Be(3);
    }

    [Fact]
    public async Task Ip_ARightThatChangesInAnotherField_IsDecidedAgain_AndWrittenOnce()
    {
        var rights = OnlyB(Before, Before);
        rights.BeforeMark = id =>
        {
            rights.BeforeMark = null;
            rights.Set(id, "sprk_title", "X");
        };

        var applied = await ApplyIp(rights);

        (applied.Updated, applied.Failed, applied.Skipped).Should().Be((1, 0, 2));
        applied.Results.Should().HaveCount(3);
        rights.Order.Should().Equal("mark", "values", "record");
    }

    [Fact]
    public async Task Ip_ARightThatKeepsChanging_IsNotWritten_AfterThreeTries_AndTheNextOneIs()
    {
        var rights = OnlyB(Before, Before);
        rights.Recorded(ChildB, Own, Before, "sprk_title");
        rights.Recorded(ChildC, Before, Before);
        var tries = 0;
        rights.BeforeMark = id =>
        {
            if (id != ChildB)
                return;
            tries++;
            rights.Set(id, "sprk_other", $"{tries}");
        };

        var applied = await ApplyIp(rights, columns: [Column, "sprk_title"]);

        tries.Should().Be(IpFamilyValueWriter.MaxTries);
        applied.Writes.Keys.Should().BeEquivalentTo([ChildA, ChildC], "the others have no title yet");
        applied.Errors.Should().ContainSingle().Which.Error.Should().Be("Not written: the record changed while it was updated; try again.");
        applied.Confirm.Should().BeEmpty("a record that was not decided is not asked about");
        rights.Entry(ChildB).Should().Be(Print(ChildB, Before));
    }

    [Fact]
    public async Task Ip_WhenTheMarkFails_TheRightIsNotWritten()
    {
        var rights = OnlyB(Before, Before);
        rights.BeforeMark = _ => throw new HttpRequestException("x");

        var applied = await ApplyIp(rights);

        applied.Writes.Should().BeEmpty();
        applied.Errors.Should().ContainSingle(e => e.RecordId == ChildB && e.Error == FieldMappingPushFamilyValues.UnreadableMessage);
        rights.Entry(ChildB).Should().Be(Print(ChildB, Before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // no answer
    public async Task Ip_APersonWhoMayNotWriteTheRight_LeavesItAsItIs_AlsoItsVersion(bool noAnswer)
    {
        var rights = OnlyB(Before, Before);
        var version = rights.Version(ChildB);

        var applied = await ApplyIp(rights, writable: [], rightsFault: noAnswer);

        rights.Version(ChildB).Should().Be(version);
        applied.Writes.Should().BeEmpty();
        applied.Confirm.Should().BeEmpty();
        applied.Errors.Should().ContainSingle(e => e.RecordId == ChildB
            && e.Error == FieldMappingEndpoints.ChildNotWritableMessage && e.ReasonCode == FieldMappingEndpoints.ChildNotWritableCode);
    }

    [Fact]
    public async Task Ip_TwoPushesAtOnce_TheSecondNeverOverwritesUnasked_BetweenTheFirstOnesMarkAndItsValues()
    {
        var rights = OnlyB(Before, Before);
        IpApplied? second = null;

        await ApplyIp(rights, beforeValues: _ => second ??= ApplyIp(rights, value: "SECOND").GetAwaiter().GetResult());

        second!.Writes.Should().NotContainKey(ChildB);
        second.Confirm.Should().Contain(c => c.RecordId == ChildB);
        rights[ChildB, Column].Should().Be(Given);
        rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
    }

    // ───────────────────────── nothing to write; another source; other columns ─────────────────────────

    [Theory]
    [InlineData(true, "sprk_ipfamily", true)]
    [InlineData(false, "sprk_ipfamily", false)] // the person may not write the right
    [InlineData(true, "sprk_matter", false)]
    public async Task Ip_ARightThatHoldsTheFamilysValueAlready_IsNotWritten_AndRecordedOnlyForAPersonWhoMayWriteIt(
        bool mayWrite, string source, bool recorded)
    {
        var rights = OnlyB(Given, Before);
        var before = rights[ChildB, IpFamilyValues.Column];

        var applied = await ApplyIp(rights, source: source, writable: mayWrite ? [ChildB] : []);

        applied.Writes.Should().BeEmpty();
        applied.Skipped.Should().Be(3);
        if (recorded)
            rights.Entry(ChildB).Should().Be(Print(ChildB, Given));
        else
            rights[ChildB, IpFamilyValues.Column].Should().Be(before);
        rights.Order.Should().Equal(recorded ? ["record"] : [], "the others are recorded already");
    }

    [Fact]
    public async Task Ip_APushFromAnotherSource_AsksTheSameQuestion_AndRecordsNothing()
    {
        var rights = OnlyB(Before, Before);
        rights.Set(ChildC, Column, Own);

        var applied = await ApplyIp(rights, source: "sprk_matter");

        applied.Writes.Keys.Should().Equal(ChildB);
        applied.Confirm.Should().ContainSingle().Which.RecordId.Should().Be(ChildC);
        rights.Order.Should().Equal("values");
        rights.Entry(ChildB).Should().Be(Print(ChildB, Before));
        (await ApplyIp(rights, value: "NEXT")).Confirm.Should().Contain(c => c.RecordId == ChildB, "that value was not the family's");
    }

    [Fact]
    public async Task Ip_OneRightsFields_AreDecidedOneByOne()
    {
        var rights = OnlyB(Own, Before);
        rights.Recorded(ChildB, Before, Before, "sprk_title");
        rights.Recorded(ChildB, "X", "X", "sprk_other");

        var applied = await ApplyIp(rights, columns: [Column, "sprk_title"], ct: default);

        applied.Writes[ChildB].Keys.Should().Equal("sprk_title");
        applied.Confirm.Should().ContainSingle(c => c.RecordId == ChildB).Which.Column.Should().Be(Column);
        rights.Entry(ChildB, "sprk_title").Should().Be(Print(ChildB, Given, "sprk_title"));
        rights.Entry(ChildB).Should().Be(Print(ChildB, Before), "a kept field is not recorded");
        rights.Entry(ChildB, "sprk_other").Should().Be(Print(ChildB, "X", "sprk_other"));
    }

    /// <summary>The value as Dataverse holds it, the value the push sends for the same one, and one for another.</summary>
    public static TheoryData<string, object, object, object> SentValues() => new()
    {
        { "sprk_filingdate", new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), "2026-01-15", "2026-01-16" },
        { "sprk_claimscount", 12, 12, 13 },
        { "sprk_isdivisional", false, false, true },
        { "sprk_budget", new Money(100.5000m), 100.5m, 100.51m },
        { "sprk_righttype", new OptionSetValue(100000001), 100000001, 100000002 },
        { "sprk_ApplicantId@odata.bind", new EntityReference("contact", FamilyId), $"/contacts({FamilyId:D})", $"/contacts({MatterId:D})" },
    };

    [Theory]
    [MemberData(nameof(SentValues))]
    public async Task Ip_EveryValueShape_IsComparedByValue_AndShownAsThePersonReadsIt(string key, object holds, object same, object other)
    {
        var column = FieldMappingPushFamilyValues.ColumnOfKey(key);
        var rights = new RightsWorld();
        rights.Recorded(ChildB, holds, holds, column);

        Task<FieldMappingPushFamilyValues.Gate> Gate(object sent) => FieldMappingPushFamilyValues.GateAsync(
            rights, rights.Application.Object, "sprk_ipright", ChildB, new Dictionary<string, object?> { [key] = sent }, null, CallerSystemUserId,
            new HashSet<string>(), _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { column }), "source", default);

        (await Gate(same)).SameKeys.Should().Equal(key);
        (await Gate(same)).Give.Should().BeEmpty("it is recorded already");
        (await Gate(other)).Give.Should().ContainSingle("the field follows the family").Which.Given.Should().Be(other);

        rights.Set(ChildB, IpFamilyValues.Column, null);
        var asked = await Gate(other);
        asked.KeptKeys.Should().Equal(key);
        asked.Confirm.Single().Old.Should().NotBeNullOrEmpty().And.NotBe(FieldMappingPushFamilyValues.HiddenOldValue);
    }

    [Fact]
    public void Ip_ARuleMayNotWriteTheRecord()
    {
        FieldMappingEndpoints.PushMayWrite("sprk_ipright", IpFamilyValues.Column).Should().BeFalse();
        FieldMappingEndpoints.PushMayWrite("sprk_ipright", Column).Should().BeTrue();
    }

    [Fact]
    public async Task AnotherTable_WithTheSameValues_IsWrittenAsBefore_WithNoQuestionAndNoRecord()
    {
        var rights = OnlyB(Own, Before);
        var written = new List<Guid>();
        var writer = new Mock<IFieldMappingDataverseService>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync(
                "sprk_event", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid id, Dictionary<string, object?> _, Guid? _, CancellationToken _) => written.Add(id))
            .Returns(Task.CompletedTask);
        var confirm = new List<PushConfirmItem>();

        var (updated, _, _, errors, _) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            GateOf(rights, "sprk_ipfamily"), writer.Object,
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            [RuleFor(Column)], new Dictionary<string, object?> { [Column] = Given }, "sprk_event", [ChildA, ChildB], CallerSystemUserId, rights,
            CancellationToken.None, appOnlyEntities: rights.Application.Object, callerQuery: rights, confirmItems: confirm);

        errors.Should().BeEmpty();
        updated.Should().Be(2);
        written.Should().Equal(ChildA, ChildB);
        confirm.Should().BeEmpty();
        rights.ApplicationReads.Should().BeEmpty();
        rights.Order.Should().BeEmpty();
    }
}
