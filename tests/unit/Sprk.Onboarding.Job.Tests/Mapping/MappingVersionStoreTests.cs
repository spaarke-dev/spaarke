using System.Globalization;
using FluentAssertions;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>Task 032 (spec FR-06): every saved change is a new version with its diff, and a save without a change is none.</summary>
public sealed class MappingVersionStoreTests : IDisposable
{
    private const string Customer = "acme1";
    private const string System = "legacy-ipms";

    private readonly MappingFixture _fixture = new();

    private MappingVersionStore Store => _fixture.Versions;

    public void Dispose() => _fixture.Dispose();

    private static MappingFiles Files(string definition, params (string Name, string Yaml)[] companions) =>
        new(definition, companions.ToDictionary(file => file.Name, file => file.Yaml));

    private async Task<MappingVersion> SaveNew(MappingFiles files)
    {
        var result = await Store.SaveAsync(Customer, files);
        result.Errors.Should().BeEmpty();
        result.Created.Should().BeTrue();
        return result.Version!;
    }

    [Fact]
    public async Task SaveAsync_ChangedDefinition_CreatesTheNextVersionWithWhatChanged()
    {
        var first = await SaveNew(Files(MappingFixture.Definition));
        var changed = MappingFixture.With("fn: trim, args: [LAST_NAME]", "fn: upper, args: [LAST_NAME]");

        var second = await SaveNew(Files(changed));

        first.Version.Should().Be(1);
        first.Changes.Should().BeEmpty();
        second.Version.Should().Be(2);
        second.Hash.Should().NotBe(first.Hash);
        second.Changes.Should().Equal(new MappingChange(
            MappingChangeKind.Changed, "entities.people.fields.lastname", "trim({LAST_NAME})", "upper({LAST_NAME})"));

        var stored = await Store.GetAsync(Customer, System, 2);
        stored!.Files.Definition.Should().Be(changed);
        stored.Changes.Should().Equal(second.Changes);
        (await Store.GetAsync(Customer, System, 1))!.Files.Definition.Should().Be(MappingFixture.Definition, "a later save leaves a version as it is");
        (await Store.GetLatestAsync(Customer, System))!.Version.Should().Be(2);
    }

    /// <summary>Something else among the versions: which one is the newest is not known, so neither a read of it nor a save goes on.</summary>
    [Fact]
    public async Task ANameThatIsNoVersion_StopsTheReadOfTheLatest_AndASavedOneIsStillRead()
    {
        await SaveNew(Files(MappingFixture.Definition));
        _fixture.Staging.Plant(StagingPaths.LedgerPrefix(MappingVersionStore.HistoryIdFor(Customer, System), "mapping_versions") + "Copy of v.json", [1]);

        foreach (var call in new Func<Task>[] { () => Store.GetLatestAsync(Customer, System), () => Store.SaveAsync(Customer, Files(MappingFixture.Definition)) })
            (await call.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.LedgerUnreadable);

        (await Store.GetAsync(Customer, System, 1))!.Version.Should().Be(1);
    }

    [Fact]
    public async Task SaveAsync_OtherKeyOrderCommentsQuotesOrCulture_CreatesNoVersion()
    {
        var first = await SaveNew(Files(MappingFixture.Definition));
        var rewritten = MappingFixture.With("  name: Sample practice\n  description: Synthetic data for the tests\n", "\n  description:   'Synthetic data for the tests' # moved\n  name: \"Sample practice\"\n")
            .Replace("CASE_TYPE: { in: [PAT, UM] }\n        STATUS: { notIn: [DELETED, 9] }", "STATUS: { notIn: ['9', DELETED] }\n        CASE_TYPE:\n          in:\n            - UM\n            - PAT", StringComparison.Ordinal)
            .Replace("lastname: { fn: trim, args: [LAST_NAME] }", "lastname: { args: [LAST_NAME], fn: trim }", StringComparison.Ordinal)
            .Replace("      order: 2\n", "      order: 2 # after the patents\n", StringComparison.Ordinal);
        rewritten.Should().NotBe(MappingFixture.Definition);

        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        var again = await Store.SaveAsync(Customer, Files(rewritten));

        again.Created.Should().BeFalse();
        again.Version!.Version.Should().Be(1);
        again.Version.Hash.Should().Be(first.Hash);
        (await Store.GetAsync(Customer, System, 2)).Should().BeNull();
    }

    [Fact]
    public async Task SaveAsync_KnownDefinition_HasTheSameHashInEveryRelease() =>
        // Another hash for the same file would make a version, and a full re-map, out of nothing.
        (await SaveNew(Files(MappingFixture.Definition, ("docket-crosswalk.yaml", "codes: { B: 1.0, A: x }")))).Hash.Should().Be("03eaaf040a39018f172da49dc1dc2d993fc099abeef70b710bd29d968dbc9d90");

    [Fact]
    public async Task GetAsync_VersionStoredWithTheFirstMembers_IsReadable()
    {
        // As version 1 of the format writes it. A later member of the record is optional, or every stored version becomes unreadable.
        const string stored = """
            {"Version":1,"Hash":"ab","Files":{"Definition":"mapping: {}","Companions":{"docket-crosswalk.yaml":"a: 1"}},
             "Changes":[{"Kind":"Changed","Path":"name","OldValue":"a","NewValue":"b"}],"Content":{"name":"b"}}
            """;
        await _fixture.Staging.AppendLedgerEntryAsync(MappingVersionStore.HistoryIdFor(Customer, System), "mapping_versions", "v000000001", BinaryData.FromString(stored));

        var version = await Store.GetAsync(Customer, System, 1);

        version!.Files.Companions.Should().ContainKey("docket-crosswalk.yaml");
        version.Changes.Should().Equal(new MappingChange(MappingChangeKind.Changed, "name", "a", "b"));
        version.Content.Should().ContainKey("name");
    }

    [Fact]
    public async Task SaveAsync_BackToAnEarlierContent_IsANewVersion()
    {
        await SaveNew(Files(MappingFixture.Definition));
        await SaveNew(Files(MappingFixture.With("order: 2", "order: 3")));

        (await SaveNew(Files(MappingFixture.Definition))).Version.Should().Be(3);
    }

    [Fact]
    public async Task SaveAsync_CompanionFileChanged_CreatesAVersionThatHoldsIt()
    {
        await SaveNew(Files(MappingFixture.Definition, ("docket-crosswalk.yaml", "codes: { A: x, B: y }\n")));

        var same = await Store.SaveAsync(Customer, Files(MappingFixture.Definition, ("docket-crosswalk.yaml", "# reordered\ncodes: { B: y, A: x }\n")));
        var second = await SaveNew(Files(MappingFixture.Definition, ("docket-crosswalk.yaml", "codes: { A: x, B: z }\n")));
        var third = await SaveNew(Files(MappingFixture.Definition));

        same.Created.Should().BeFalse();
        second.Changes.Should().ContainSingle().Which.Path.Should().Be("companions[\"docket-crosswalk.yaml\"]");
        (await Store.GetAsync(Customer, System, 2))!.Files.Companions.Should().Equal(second.Files.Companions);
        third.Changes.Should().ContainSingle().Which.Kind.Should().Be(MappingChangeKind.Removed);
    }

    // The reader of a companion may take a number as text, where 1.0 is another code than 1.
    [Theory]
    [InlineData("1.0", "1")]
    [InlineData("1.0", "1.00")]
    [InlineData("1", "\"1\"")]
    [InlineData("0.12345678901234567890123456789", "0.123456789012345678901234567890")]
    public async Task SaveAsync_CompanionNumberWrittenAnotherWay_IsAnotherContent(string before, string after)
    {
        await SaveNew(Files(MappingFixture.Definition, ("docket-crosswalk.yaml", $"codes: {{ A: [{before}] }}\n")));

        (await SaveNew(Files(MappingFixture.Definition, ("docket-crosswalk.yaml", $"codes: {{ A: [{after}] }}\n")))).Changes
            .Should().ContainSingle().Which.Path.Should().Be("companions[\"docket-crosswalk.yaml\"]");
    }

    [Fact]
    public async Task SaveAsync_FilesThatDoNotLoad_StoresNothingAndSaysWhy()
    {
        var result = await Store.SaveAsync(Customer, Files(MappingFixture.With("fn: trim", "fn: shout"), ("docket-crosswalk.yaml", "a: 1\na: 2")));

        result.Version.Should().BeNull();
        result.Created.Should().BeFalse();
        result.Errors.Select(error => error.Reason).Should().HaveCount(2)
            .And.Contain(reason => reason.StartsWith("There is no function 'shout'.", StringComparison.Ordinal))
            .And.Contain("docket-crosswalk.yaml: This key already stands on line 1.");
        (await Store.GetLatestAsync(Customer, System)).Should().BeNull();
    }

    [Fact]
    public async Task SaveAsync_OtherCustomerOrSourceSystem_HasItsOwnVersions()
    {
        await SaveNew(Files(MappingFixture.Definition));

        var other = await Store.SaveAsync("beta2", Files(MappingFixture.Definition));
        var otherSystem = await Store.SaveAsync(Customer, Files(MappingFixture.With("system: legacy-ipms", "system: other-ipms")));

        other.Version!.Version.Should().Be(1);
        otherSystem.Version!.Version.Should().Be(1);
    }

    [Fact]
    public async Task SaveAsync_AnotherSaveTakesTheNumberFirst_KeepsBothVersions()
    {
        await SaveNew(Files(MappingFixture.Definition));
        var other = Files(MappingFixture.With("order: 2", "order: 3"));
        var late = Over(new RecordingStore(_fixture.Staging, () => SaveNew(other)));

        var result = await late.SaveAsync(Customer, Files(MappingFixture.With("order: 2", "order: 4")));

        result.Created.Should().BeTrue();
        result.Version!.Version.Should().Be(3);
        result.Version.Changes.Should().Equal(new MappingChange(MappingChangeKind.Changed, "entities.trademarks.order", "3", "4"));
        (await Store.GetAsync(Customer, System, 2))!.Files.Definition.Should().Be(other.Definition);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# another comment\n")]
    public async Task SaveAsync_AnotherSaveOfTheSameContentComesFirst_CreatesNoSecondVersion(string comment)
    {
        var late = Over(new RecordingStore(_fixture.Staging, () => SaveNew(Files(MappingFixture.Definition))));

        var result = await late.SaveAsync(Customer, Files(comment + MappingFixture.Definition));

        result.Created.Should().BeFalse();
        result.Version!.Version.Should().Be(1);
        (await Store.GetAsync(Customer, System, 2)).Should().BeNull();
    }

    [Theory]
    [InlineData("Acme1")]
    [InlineData("ab")]
    [InlineData("acme-1")]
    [InlineData("acme1\n")]
    public async Task SaveAsync_CustomerIdInAnotherSpelling_IsRefused(string customer) =>
        await FluentActions.Awaiting(() => Store.SaveAsync(customer, Files(MappingFixture.Definition))).Should().ThrowAsync<ArgumentException>();

    [Fact]
    public async Task SaveAsync_AnyOutcome_LogsNoContent()
    {
        await SaveNew(Files(MappingFixture.Definition));
        await SaveNew(Files(MappingFixture.With("j.smith@example.test", "jane.smith@example.test")));
        await Store.SaveAsync(Customer, Files(MappingFixture.With("fn: trim", "fn: shout")));

        _fixture.Logs.Lines.Should().HaveCount(2).And.OnlyContain(line => line.Contains("CustomerId=acme1 SourceSystem=legacy-ipms Version=", StringComparison.Ordinal));
        _fixture.Logs.Lines.Should().NotContain(line => line.Contains("smith", StringComparison.OrdinalIgnoreCase) || line.Contains("shout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Between_RulesAddedRemovedAndChanged_ListsExactlyThoseInPathOrder()
    {
        var older = await SaveNew(Files(MappingFixture.Definition));
        var newer = await SaveNew(Files(MappingFixture.With("        lastname: { fn: trim, args: [LAST_NAME] }\n", "")
            .Replace("values: { PAT: Patent, TM: Trademark }", "values: { PAT: Patent, \"T.M\": Trademark }", StringComparison.Ordinal)
            .Replace("sprk_eventname: { fn: copy, args: [ACTION] }", "sprk_eventname: { fn: concat, args: [{ const: \"\" }, ACTION, REMARK] }", StringComparison.Ordinal)
            .Replace("args: [CLIENT_ID] }\n      sprk_assignedattorney1", "args: [OWNER_ID] }\n      sprk_assignedattorney1", StringComparison.Ordinal)
            .Replace("withinSource: keepFirst", "withinSource: flag", StringComparison.Ordinal)));

        var changes = MappingDiff.Between(older, newer);

        changes.Select(change => change.ToString()).Should().Equal(
            "- codeLists.matter_type.values.TM: \"Trademark\"",
            "+ codeLists.matter_type.values[\"T.M\"]: \"Trademark\"",
            "- entities.people.fields.lastname: trim({LAST_NAME})",
            "~ entities.sprk_event.fields.sprk_eventname: copy({ACTION}) -> concat(\"\", {ACTION}, {REMARK})",
            "~ qualityRules.patents.dedupe.by_name: [\"sprk_mattername\", \"sprk_openeddate\"], within the source KeepFirst, against Dataverse Skip"
                + " -> [\"sprk_mattername\", \"sprk_openeddate\"], within the source Flag, against Dataverse Skip",
            "~ relationships.patents.sprk_assignedlawfirm1: clients = parent_key({CLIENT_ID}) -> clients = parent_key({OWNER_ID})");
        newer.Changes.Should().Equal(changes);
        MappingDiff.Between(older, older).Should().BeEmpty();
    }

    // Any change of meaning is a change of content: each row changes one setting that no other test touches.
    [Theory]
    [InlineData("description: Synthetic data for the tests", "description: Other", "description")]
    [InlineData("format: csv", "format: json", "source.format")]
    [InlineData("headerRows: 1", "headerRows: 2", "source.options.headerRows")]
    [InlineData("headerRows: 1", "headerRows: 1.0", "source.options.headerRows")]
    [InlineData("source: PEOPLE", "source: PERSONS", "entities.people.source")]
    [InlineData("in: [TM]", "in: [TM, SM]", "entities.trademarks.filter.CASE_TYPE.in")]
    [InlineData("notIn: [DELETED, 9]", "notIn: [DELETED]", "entities.patents.filter.STATUS.notIn")]
    [InlineData("notIn: [DELETED, 9]", "notIn: [DELETED, 9.0]", "entities.patents.filter.STATUS.notIn")]
    [InlineData("order: 2", "order: 3", "entities.trademarks.order")]
    [InlineData("E-Mail: emailaddress1", "E Mail: emailaddress1", "entities.people.fields.emailaddress1")]
    [InlineData("matchOn: sprk_organizationname", "matchOn: sprk_domain", "relationships.patents.sprk_billingfirm")]
    [InlineData("matchColumn: sprk_name", "matchColumn: sprk_code", "codeLists.matter_type.target")]
    [InlineData("default: Other", "default: None", "codeLists.matter_type.default")]
    [InlineData("ignoreCase: true", "ignoreCase: false", "codeLists.matter_type.ignoreCase")]
    [InlineData("PEND: 1,", "PEND: \"1\",", "codeLists.status.values.PEND")]
    [InlineData("sourceKey: P-100", "sourceKey: P-101", "users.map.AOLD")]
    [InlineData("{ kind: placeholder, upn: departed@example.test }", "{ kind: contact }", "users.departedPolicy")]
    [InlineData("sourceKey: [ep, P-200]", "sourceKey: [us, P-200]", "users.map.BGONE")]
    [InlineData("kind: departed, sourceKey: [ep, P-200]", "kind: departed", "users.map.BGONE")]
    [InlineData("patents: OPENED_BY", "patents: CREATED_BY", "users.creators.patents")]
    [InlineData("allOrNothing: true", "allOrNothing: false", "qualityRules.patents.allOrNothing")]
    [InlineData("args: [sprk_mattername]", "args: [sprk_openeddate]", "qualityRules.patents.rules.name_required")]
    [InlineData("againstDataverse: skip", "againstDataverse: update", "qualityRules.patents.dedupe.by_name")]
    public async Task SaveAsync_OneSettingChanged_IsOneChangeAtItsPath(string text, string replacement, string path)
    {
        await SaveNew(Files(MappingFixture.Definition));

        (await SaveNew(Files(MappingFixture.With(text, replacement)))).Changes.Should().ContainSingle().Which.Path.Should().Be(path);
    }

    [Fact]
    public async Task SaveAsync_AnyDefinition_WritesToNoBatchAndNoOtherPartOfStaging()
    {
        var staging = new RecordingStore(_fixture.Staging);

        (await Over(staging).SaveAsync(Customer, Files(MappingFixture.Definition))).Created.Should().BeTrue();

        var history = MappingVersionStore.HistoryIdFor(Customer, System);
        staging.Writes.Should().Equal($"ledger {history} mapping_versions v000000001");
        history.Should().NotBe(Spaarke.Dataverse.Onboarding.ImportBatchStore.BatchIdFor(Customer, System));
    }

    private MappingVersionStore Over(IStagingStore staging) => new(staging, _fixture.Loader, _fixture.Logs.For<MappingVersionStore>());

    /// <summary>
    /// The staging store with a record of every write to it, and where a test asks for it with another save between this one's read of the
    /// latest version and its first write.
    /// </summary>
    private sealed class RecordingStore(IStagingStore inner, Func<Task>? saveInBetween = null) : IStagingStore
    {
        private Func<Task>? _saveInBetween = saveInBetween;

        public List<string> Writes { get; } = [];

        public async Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default)
        {
            Writes.Add($"ledger {batchId} {table} {chunkId}");
            if (_saveInBetween is { } save)
            {
                _saveInBetween = null;
                await save();
            }

            return await inner.AppendLedgerEntryAsync(batchId, table, chunkId, entry, ct);
        }

        public IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default) =>
            inner.ReadLedgerAsync(batchId, table, chunkId, ct);

        public Task<long> WriteRowsAsync(
            Guid batchId, StagingArea area, string table, int part, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows, bool overwrite = false, CancellationToken ct = default)
        {
            Writes.Add($"rows {batchId} {area} {table} {part}");
            return inner.WriteRowsAsync(batchId, area, table, part, rows, overwrite, ct);
        }

        public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
            Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default) => inner.ReadRowsAsync(batchId, area, table, part, ct);

        public Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default) => inner.ListTablesAsync(batchId, area, ct);

        public Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default)
        {
            Writes.Add($"remove {batchId} {table}");
            return inner.RemoveRawTableAsync(batchId, table, ct);
        }

        public Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default)
        {
            Writes.Add($"report {batchId} {name}");
            return inner.PutReportAsync(batchId, name, content, overwrite, ct);
        }

        public Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default) => inner.GetReportAsync(batchId, name, ct);

        public Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default) => inner.PutValidationReportAsync(batchId, content, ct);

        public Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default) => inner.PutPairsFileAsync(batchId, content, ct);

        public Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default) =>
            inner.PutTextFileAsync(batchId, write, ct);
    }
}
