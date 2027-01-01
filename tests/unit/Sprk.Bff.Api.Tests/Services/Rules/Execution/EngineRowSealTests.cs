using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 2: <see cref="EngineRowSeal"/> (when a stored row is verified, and why not) and <see cref="EngineSealStart"/>
/// (when a start of sealing is valid). The expected seal is computed here from the row's values by this class's own mapping, never by the code under test.
/// </summary>
public sealed class EngineRowSealTests
{
    private static readonly Guid RowId = Guid.Parse("405a0000-0000-4000-8000-000000000001");
    private static readonly Guid OtherRowId = Guid.Parse("405a0000-0000-4000-8000-000000000002");
    private static readonly Guid App = Guid.Parse("405a0000-0000-4000-8000-0000000000aa");
    private static readonly Guid Other = Guid.Parse("405a0000-0000-4000-8000-0000000000ff");

    /// <summary>The values of a full engine Task: every sealed value is present.</summary>
    private static readonly EventSealValues Full = new()
    {
        EventId = RowId,
        Source = 5,
        IntentKey = "sha256:intent",
        RuleKey = "US-PAT-OA-NONFINAL",
        RuleVersion = "7",
        ReleaseId = "2027.Q1",
        ContentHash = "sha256:content",
        EngineRight = Guid.Parse("405a0000-0000-4000-8000-0000000000b1"),
        SourceAction = Guid.Parse("405a0000-0000-4000-8000-0000000000b2"),
        MemberKey = "ssp",
        BlockId = "block-1",
        ClosureGroup = "group-1",
        TypeCode = "US.PAT.OA.RESPOND",
        BaseDate = new DateOnly(2027, 3, 1),
        RegardingRight = Guid.Parse("405a0000-0000-4000-8000-0000000000b3"),
        OfficeTimeZone = "America/New_York",
    };

    /// <summary>The stored row of <paramref name="values"/>, by this class's own column mapping, with the seal of <paramref name="sealedAs"/>.</summary>
    private static Entity Row(EventSealValues values, EventSealValues? sealedAs = null)
    {
        var row = new Entity("sprk_event", values.EventId) { ["createdby"] = new EntityReference("systemuser", App) };
        void Put(string column, object? value)
        {
            if (value is not null)
                row[column] = value; // Dataverse leaves an empty column out of its answer
        }

        Put("sprk_source", values.Source is { } source ? new OptionSetValue(source) : null);
        Put("sprk_intentkey", values.IntentKey);
        Put("sprk_rulekey", values.RuleKey);
        Put("sprk_ruleversion", values.RuleVersion);
        Put("sprk_releaseid", values.ReleaseId);
        Put("sprk_contenthash", values.ContentHash);
        Put("sprk_engineright", values.EngineRight is { } right ? new EntityReference("sprk_ipright", right) : null);
        Put("sprk_sourceaction", values.SourceAction is { } action ? new EntityReference("sprk_event", action) : null);
        Put("sprk_memberkey", values.MemberKey);
        Put("sprk_blockid", values.BlockId);
        Put("sprk_closuregroup", values.ClosureGroup);
        Put("sprk_eventtypecode", values.TypeCode);
        Put("sprk_basedate", values.BaseDate is { } day ? day.ToDateTime(TimeOnly.MinValue) : null);
        Put("sprk_regardingipright", values.RegardingRight is { } regarding ? new EntityReference("sprk_ipright", regarding) : null);
        Put("sprk_officetimezone", values.OfficeTimeZone);
        row["sprk_engineseal"] = EventSeal.Compute(sealedAs ?? values);
        return row;
    }

    private static string? Reason(Entity row)
    {
        var verdict = EngineRowSeal.Verify(row, App);
        (verdict.Verified is null).Should().Be(verdict.Reason is not null, "a verdict is the verified row or one reason, never both");
        return verdict.Reason;
    }

    // ── Verified ──

    [Fact(DisplayName = "405h: a row carrying the seal of its own id and stamps is verified, and the verified row gives those values")]
    public void ARowWithItsOwnSeal_IsVerified()
    {
        var verified = EngineRowSeal.Verify(Row(Full), App).Verified;

        verified.Should().NotBeNull();
        verified!.Values.Should().Be(Full);
    }

    [Fact(DisplayName = "405h: a row with only the required stamps is verified: an absent value is sealed as absent")]
    public void ARowWithOnlyTheRequiredStamps_IsVerified()
    {
        var least = Full with
        {
            IntentKey = null,
            EngineRight = null,
            SourceAction = null,
            MemberKey = null,
            BlockId = null,
            ClosureGroup = null,
            TypeCode = null,
            BaseDate = null,
            RegardingRight = null,
            OfficeTimeZone = null,
        };
        Reason(Row(least)).Should().BeNull();
    }

    [Fact(DisplayName = "405h: columns the seal does not cover change freely")]
    public void ColumnsOutsideTheSeal_DoNotMatter()
    {
        var row = Row(Full);
        row["sprk_duedate"] = new DateTime(2027, 9, 9);
        row["sprk_eventstatus"] = new OptionSetValue(2);
        row["sprk_regardingevent"] = new EntityReference("sprk_event", Other);
        row["ownerid"] = new EntityReference("team", Other);
        Reason(row).Should().BeNull();
    }

    // ── Each sealed value alone ──

    public static TheoryData<string, string> EachSealedValue() => new()
    {
        { "id", EngineRowSeal.SealMismatch },
        { "sprk_source", EngineRowSeal.NotEngine },
        { "sprk_intentkey", EngineRowSeal.SealMismatch },
        { "sprk_rulekey", EngineRowSeal.SealMismatch },
        { "sprk_ruleversion", EngineRowSeal.SealMismatch },
        { "sprk_releaseid", EngineRowSeal.SealMismatch },
        { "sprk_contenthash", EngineRowSeal.SealMismatch },
        { "sprk_engineright", EngineRowSeal.SealMismatch },
        { "sprk_sourceaction", EngineRowSeal.SealMismatch },
        { "sprk_memberkey", EngineRowSeal.SealMismatch },
        { "sprk_blockid", EngineRowSeal.SealMismatch },
        { "sprk_closuregroup", EngineRowSeal.SealMismatch },
        { "sprk_eventtypecode", EngineRowSeal.SealMismatch },
        { "sprk_basedate", EngineRowSeal.SealMismatch },
        { "sprk_regardingipright", EngineRowSeal.SealMismatch },
        { "sprk_officetimezone", EngineRowSeal.SealMismatch },
    };

    private static EventSealValues Changed(string column) => column switch
    {
        "id" => Full with { EventId = OtherRowId },
        "sprk_source" => Full with { Source = 1 },
        "sprk_intentkey" => Full with { IntentKey = "sha256:other" },
        "sprk_rulekey" => Full with { RuleKey = "US-PAT-OA-FINAL" },
        "sprk_ruleversion" => Full with { RuleVersion = "8" },
        "sprk_releaseid" => Full with { ReleaseId = "2027.Q2" },
        "sprk_contenthash" => Full with { ContentHash = "sha256:other" },
        "sprk_engineright" => Full with { EngineRight = Other },
        "sprk_sourceaction" => Full with { SourceAction = Other },
        "sprk_memberkey" => Full with { MemberKey = "bar" },
        "sprk_blockid" => Full with { BlockId = "block-2" },
        "sprk_closuregroup" => Full with { ClosureGroup = "group-2" },
        "sprk_eventtypecode" => Full with { TypeCode = "US.PAT.OA.REVIEW" },
        "sprk_basedate" => Full with { BaseDate = new DateOnly(2027, 3, 2) },
        "sprk_regardingipright" => Full with { RegardingRight = Other },
        "sprk_officetimezone" => Full with { OfficeTimeZone = "Europe/Berlin" },
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    [Theory(DisplayName = "405h: each sealed value changed alone, the id included, is not verified")]
    [MemberData(nameof(EachSealedValue))]
    public void EachSealedValue_ChangedAlone_IsNotVerified(string column, string reason)
    {
        Reason(Row(Changed(column), sealedAs: Full)).Should().Be(reason);
    }

    [Theory(DisplayName = "405h: each sealed column left out of the read, or emptied, is not verified")]
    [MemberData(nameof(EachSealedValue))]
    public void EachSealedColumn_LeftOut_IsNotVerified(string column, string reason)
    {
        if (column == "id")
            return; // an SDK row always has its id

        var row = Row(Full);
        row.Attributes.Remove(column);
        var expected = column is "sprk_rulekey" or "sprk_ruleversion" or "sprk_releaseid" or "sprk_contenthash" ? EngineRowSeal.NotEngine : reason;
        Reason(row).Should().Be(expected);

        row[column] = null;
        Reason(row).Should().Be(expected);
    }

    [Fact(DisplayName = "405h: every sealed column has a case above, and the check's read selects each, the seal and the creator")]
    public void TheColumnList_IsWhatTheCasesCover()
    {
        EngineRowSeal.SealedColumns.Append("id").Should().BeEquivalentTo(EachSealedValue().Select(c => (string)c[0]));
        EngineRowSeal.ReadColumns.Should().BeEquivalentTo([.. EngineRowSeal.SealedColumns, "sprk_engineseal", "createdby", "createdonbehalfby", "sprk_createdbyperson"]);
        EngineRowSeal.With("sprk_duedate", "sprk_rulekey").Should().OnlyHaveUniqueItems().And.Contain("sprk_duedate").And.Contain(EngineRowSeal.ReadColumns);
    }

    [Fact(DisplayName = "405h: a stamp of a type its column does not have is not verified, and nothing is thrown")]
    public void AValueOfAnotherType_IsNotVerified()
    {
        var row = Row(Full);
        row["sprk_basedate"] = "2027-03-01";
        Reason(row).Should().Be(EngineRowSeal.SealMismatch);

        row = Row(Full);
        row["sprk_memberkey"] = "\ud800";
        Reason(row).Should().Be(EngineRowSeal.SealMismatch, "text with no UTF-8 form has no seal");
    }

    // ── The seal itself ──

    [Fact(DisplayName = "405h: a seal that is missing, empty or blank is seal_missing; in another case, with a space, of an unknown version or not text it is seal_mismatch")]
    public void TheSealItself_IsExact()
    {
        var own = EventSeal.Compute(Full);
        string? With(object? seal)
        {
            var row = Row(Full);
            row["sprk_engineseal"] = seal;
            return Reason(row);
        }

        var leftOut = Row(Full);
        leftOut.Attributes.Remove("sprk_engineseal");
        Reason(leftOut).Should().Be(EngineRowSeal.SealMissing);
        With(null).Should().Be(EngineRowSeal.SealMissing);
        With("").Should().Be(EngineRowSeal.SealMissing);
        With("   ").Should().Be(EngineRowSeal.SealMissing);

        With(own).Should().BeNull();
        With(own.ToUpperInvariant()).Should().Be(EngineRowSeal.SealMismatch);
        With(own + " ").Should().Be(EngineRowSeal.SealMismatch);
        With(" " + own).Should().Be(EngineRowSeal.SealMismatch);
        With("v2" + own[2..]).Should().Be(EngineRowSeal.SealMismatch);
        With(own["v1:".Length..]).Should().Be(EngineRowSeal.SealMismatch);
        With(5).Should().Be(EngineRowSeal.SealMismatch);
    }

    [Fact(DisplayName = "405h: another row's stamps and seal, copied onto this row, are not verified")]
    public void AnotherRowsStampsAndSeal_AreNotVerified()
    {
        var other = Row(Full with { EventId = OtherRowId });
        var copy = new Entity("sprk_event", RowId);
        foreach (var (column, value) in other.Attributes)
            copy[column] = value;

        Reason(other).Should().BeNull();
        Reason(copy).Should().Be(EngineRowSeal.SealMismatch);
    }

    [Fact(DisplayName = "405h: a row this application did not create for nobody is not_app_created, whatever its seal")]
    public void ARowOfAnotherCreator_IsNotVerified()
    {
        var person = Row(Full);
        person["createdby"] = new EntityReference("systemuser", Other);
        Reason(person).Should().Be(EngineRowSeal.NotAppCreated);

        var onBehalf = Row(Full);
        onBehalf["createdonbehalfby"] = new EntityReference("systemuser", Other);
        Reason(onBehalf).Should().Be(EngineRowSeal.NotAppCreated);

        var unread = Row(Full);
        unread.Attributes.Remove("createdby");
        Reason(unread).Should().Be(EngineRowSeal.NotAppCreated);
    }

    [Fact(DisplayName = "405h: a refusal is logged once with the row's id, the code and the reason, and no value of the row; not_engine is not logged")]
    public void ARefusal_IsLoggedWithIdsAndReasonsOnly()
    {
        var logger = new RecordingLogger();
        var row = Row(Changed("sprk_memberkey"), sealedAs: Full);

        EngineRowSeal.VerifyAndLog(row, App, logger, "Close");
        EngineRowSeal.VerifyAndLog(Row(Full with { Source = 1 }), App, logger, "Close");
        EngineRowSeal.VerifyAndLog(Row(Full), App, logger, "Close");

        var (level, id, text) = logger.Entries.Should().ContainSingle().Subject;
        level.Should().Be(LogLevel.Warning);
        id.Should().Be(RulesExecutionEvents.EngineSealRefused);
        text.Should().Contain(RowId.ToString()).And.Contain(ExecutorCodes.SealRefused).And.Contain(EngineRowSeal.SealMismatch);
        foreach (var value in row.Attributes.Values.OfType<string>().Where(v => v.Length > 3))
            text.Should().NotContain(value);
    }

    // ── Resealing ──

    [Fact(DisplayName = "405h: a reseal covers the values the write stores and, for every other, the ones the row was verified with")]
    public void AReseal_IsTheSealOfTheRowAfterTheWrite()
    {
        var verified = EngineRowSeal.Verify(Row(Full), App).Verified!;

        EngineRowSeal.Reseal(verified, new Dictionary<string, object> { ["sprk_ruleversion"] = "8", ["sprk_basedate"] = new DateTime(2027, 4, 1), ["sprk_duedate"] = new DateTime(2027, 9, 9) })
            .Should().Be(EventSeal.Compute(Full with { RuleVersion = "8", BaseDate = new DateOnly(2027, 4, 1) }));
        EngineRowSeal.Reseal(verified, new Dictionary<string, object>()).Should().Be(EventSeal.Compute(Full));
    }

    [Fact(DisplayName = "405h: a write holding a stamp the seal cannot read is not resealed: it throws")]
    public void AReseal_OfAnUnreadableValue_Throws()
    {
        var verified = EngineRowSeal.Verify(Row(Full), App).Verified!;
        var act = () => EngineRowSeal.Reseal(verified, new Dictionary<string, object> { ["sprk_basedate"] = "2027-04-01" });
        act.Should().Throw<InvalidOperationException>();
    }

    [Theory(DisplayName = "405h: a text that starts or ends with a space is sealed by no write: a create gets no seal, an update throws")]
    [InlineData(" 8")]
    [InlineData("8 ")]
    [InlineData("8\t")]
    public void ATextWithAnOuterSpace_IsNotSealed(string version)
    {
        EngineRowSeal.ForCreate(RowId, new Dictionary<string, object?> { ["sprk_ruleversion"] = version }).Should().BeNull();
        EngineRowSeal.ForCreate(RowId, new Dictionary<string, object?> { ["sprk_ruleversion"] = "8" }).Should().NotBeNull();

        var verified = EngineRowSeal.Verify(Row(Full), App).Verified!;
        var act = () => EngineRowSeal.Reseal(verified, new Dictionary<string, object> { ["sprk_ruleversion"] = version });
        act.Should().Throw<InvalidOperationException>();
        EngineRowSeal.Reseal(verified, new Dictionary<string, object> { ["sprk_ruleversion"] = "8", ["sprk_eventname"] = version }).Should().NotBeNull("the name is not sealed");
    }

    // ── Why a row has no seal ──

    private static readonly DateTime Started = new(2027, 1, 10, 8, 0, 0, DateTimeKind.Utc);

    private static Entity Unsealed(DateTime? createdOn, DateTime? overridden = null)
    {
        var row = Row(Full);
        row.Attributes.Remove("sprk_engineseal");
        if (createdOn is { } created)
            row["createdon"] = created;
        if (overridden is { } given)
            row["overriddencreatedon"] = given;
        return row;
    }

    [Fact(DisplayName = "405h: a missing seal is made_before_seal only for a row created strictly before a valid start; at it, after it, without one, overridden or unread it is has_no_seal; never verified")]
    public async Task AMissingSeal_IsNamedByTheRowsCreation()
    {
        var start = await StartAsync(new StartStore());
        var none = await StartAsync(new StartStore { Values = [] });
        start.StartedOn.Should().Be(new DateTimeOffset(Started));
        none.StartedOn.Should().BeNull();

        var before = Unsealed(Started.AddSeconds(-1));
        EngineRowSeal.MissingSealKind(before, start).Should().Be(EngineRowSeal.MadeBeforeSeal);
        EngineRowSeal.MissingSealKind(Unsealed(Started), start).Should().Be(EngineRowSeal.HasNoSeal);
        EngineRowSeal.MissingSealKind(Unsealed(Started.AddDays(1)), start).Should().Be(EngineRowSeal.HasNoSeal);
        EngineRowSeal.MissingSealKind(Unsealed(Started.AddDays(-9), overridden: Started.AddDays(-30)), start).Should().Be(EngineRowSeal.HasNoSeal);
        EngineRowSeal.MissingSealKind(Unsealed(null), start).Should().Be(EngineRowSeal.HasNoSeal);
        EngineRowSeal.MissingSealKind(before, none).Should().Be(EngineRowSeal.HasNoSeal);

        Reason(before).Should().Be(EngineRowSeal.SealMissing, "the date names the refusal; it never makes a row trusted");
    }

    [Fact(DisplayName = "405h: a row that has a seal is never made_before_seal: one that does not match is seal_mismatch whatever its dates")]
    public async Task APresentSeal_HasNoMissingKind()
    {
        var row = Row(Changed("sprk_memberkey"), sealedAs: Full);
        row["createdon"] = Started.AddYears(-1);
        EngineRowSeal.MissingSealKind(row, await StartAsync(new StartStore())).Should().BeNull();
        Reason(row).Should().Be(EngineRowSeal.SealMismatch);
    }

    // ── The start of sealing ──

    public static TheoryData<string, string> NoValidStart() => new()
    {
        { "no definition", "no_definition" },
        { "two definitions", "definitions" },
        { "a definition of another type", "definition_shape" },
        { "a default value", "definition_shape" },
        { "no value", "no_value" },
        { "two values", "values" },
        { "another id", "value_row_id" },
        { "modified", "value_row_modified" },
        { "no creation date", "value_row_modified" },
        { "overridden creation date", "value_row_created_overridden" },
        { "not an instant", "value_form" },
        { "an offset instead of Z", "value_form" },
        { "with a fraction", "value_form" },
        { "with a space", "value_form" },
        { "empty", "value_form" },
        { "61 seconds before its creation", "value_not_at_creation" },
        { "61 seconds after its creation", "value_not_at_creation" },
        { "in the future", "value_in_the_future" },
    };

    private static StartStore Broken(string how)
    {
        var store = new StartStore();
        var definition = store.Definitions[0];
        var value = store.Values[0];
        switch (how)
        {
            case "no definition": store.Definitions = []; break;
            case "two definitions": store.Definitions = [definition, StartStore.Definition()]; break;
            case "a definition of another type": definition["type"] = new OptionSetValue(100000002); break;
            case "a default value": definition["defaultvalue"] = StartStore.Text(Started); break;
            case "no value": store.Values = []; break;
            case "two values": store.Values = [value, StartStore.Value(OtherRowId)]; break;
            case "another id": store.Values = [StartStore.Value(OtherRowId)]; break;
            case "modified": value["modifiedon"] = Started.AddSeconds(1); break;
            case "no creation date": value.Attributes.Remove("createdon"); break;
            case "overridden creation date": value["overriddencreatedon"] = Started; break;
            case "not an instant": value["value"] = "yes"; break;
            case "an offset instead of Z": value["value"] = "2027-01-10T08:00:00+00:00"; break;
            case "with a fraction": value["value"] = "2027-01-10T08:00:00.000Z"; break;
            case "with a space": value["value"] = "2027-01-10T08:00:00Z "; break;
            case "empty": value.Attributes.Remove("value"); break;
            case "61 seconds before its creation": value["value"] = StartStore.Text(Started.AddSeconds(-61)); break;
            case "61 seconds after its creation": value["value"] = StartStore.Text(Started.AddSeconds(61)); break;
            case "in the future":
                value["value"] = StartStore.Text(Started.AddSeconds(30));
                store.MinuteHasPassed = false;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(how));
        }

        return store;
    }

    [Theory(DisplayName = "405h: anything but the one valid value is no start, logged as an error with its reason")]
    [MemberData(nameof(NoValidStart))]
    public async Task AnInvalidStart_IsNoStart(string how, string reason)
    {
        var logger = new RecordingLogger();

        (await StartAsync(Broken(how), logger)).StartedOn.Should().BeNull();

        var (level, _, text) = logger.Entries.Should().ContainSingle().Subject;
        level.Should().Be(LogLevel.Error);
        text.Should().Contain(EngineSealStart.NotRecordedCode).And.Contain(reason);
    }

    [Theory(DisplayName = "405h: a start within a minute of its row's creation is valid once Dataverse's own time has passed it")]
    [InlineData(-60)]
    [InlineData(0)]
    [InlineData(60)]
    public async Task AStartWithinAMinute_IsValid(int seconds)
    {
        var logger = new RecordingLogger();
        var store = new StartStore();
        store.Values[0]["value"] = StartStore.Text(Started.AddSeconds(seconds));

        (await StartAsync(store, logger)).StartedOn.Should().Be(new DateTimeOffset(Started.AddSeconds(seconds)));
        logger.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h: a start that cannot be read is a fault, thrown and logged under its own code; never \"not recorded\"")]
    [InlineData("environmentvariabledefinition")]
    [InlineData("environmentvariablevalue")]
    public async Task AnUnreadableStart_IsAFault(string table)
    {
        var logger = new RecordingLogger();
        var act = () => StartAsync(new StartStore { FaultOn = table }, logger);

        await act.Should().ThrowAsync<TimeoutException>();
        logger.Entries.Should().ContainSingle().Which.Text.Should().Contain(EngineSealStart.UnreadableCode).And.NotContain(EngineSealStart.NotRecordedCode);
    }

    [Fact(DisplayName = "405as: the same check reads another start: its own variable, and only the value row with its own id")]
    public async Task TheCheck_ReadsTheVariableAndTheRowItIsGiven()
    {
        var store = new StartStore { Variable = "sprk_AnotherStart", Values = [StartStore.Value(OtherRowId)] };

        (await EngineSealStart.JudgeAsync(store.Service(), "sprk_AnotherStart", OtherRowId, CancellationToken.None)).Should().Be((new DateTimeOffset(Started), (string?)null));

        store.Values = [StartStore.Value(EngineSealStart.ValueRowId)];
        (await EngineSealStart.JudgeAsync(store.Service(), "sprk_AnotherStart", OtherRowId, CancellationToken.None)).Should().Be(((DateTimeOffset?)null, "value_row_id"));
    }

    private static Task<EngineSealStart> StartAsync(StartStore store, ILogger? logger = null) =>
        EngineSealStart.ReadAsync(store.Service(), logger ?? new RecordingLogger(), CancellationToken.None);

    /// <summary>The environment variable's rows, valid until a test changes them.</summary>
    private sealed class StartStore
    {
        internal string Variable { get; init; } = "sprk_RulesSealStartedOn";

        internal List<Entity> Definitions { get; set; } = [Definition()];

        internal List<Entity> Values { get; set; } = [Value(Guid.Parse("405b5ea1-0000-4000-8000-000000000001"))];

        internal bool MinuteHasPassed { get; set; } = true;

        internal string? FaultOn { get; init; }

        internal static Entity Definition() => new("environmentvariabledefinition", Guid.NewGuid()) { ["type"] = new OptionSetValue(100000000) };

        internal static Entity Value(Guid id) =>
            new("environmentvariablevalue", id) { ["value"] = Text(Started), ["createdon"] = Started, ["modifiedon"] = Started };

        internal static string Text(DateTime instant) => instant.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

        internal IGenericEntityService Service()
        {
            var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).Returns<QueryExpression, CancellationToken>((query, _) =>
            {
                if (query.EntityName == FaultOn)
                    throw new TimeoutException();
                if (query.EntityName == "environmentvariabledefinition")
                {
                    query.Criteria.Conditions.Should().ContainSingle().Which.Values.Should().Equal(Variable);
                    return Task.FromResult(new EntityCollection(Definitions));
                }

                query.EntityName.Should().Be("environmentvariablevalue");
                var old = query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.OlderThanXMinutes);
                return Task.FromResult(new EntityCollection(old && !MinuteHasPassed ? [] : Values));
            });
            return dataverse.Object;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        internal List<(LogLevel Level, EventId Id, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
