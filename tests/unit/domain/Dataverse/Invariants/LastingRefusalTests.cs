using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Which refusals say that they are lasting (data-onboarding task 015 slice 4d-4): those the source row alone causes. Each row goes
/// through every registered rule. A refusal in which a fact, a catalog, the stored row or the context has a part is not lasting, and one
/// that does not say is not.
/// </summary>
/// <remarks>What the bulk writer does with the answer: <c>BulkRecordWriterRegistryInputTests</c>. <c>tests/unit/domain/**</c>
/// (ADR-038 §2 path 6).</remarks>
public class LastingRefusalTests
{
    private const string Event = "sprk_event";
    private const string Message = "sprk_communication";
    private const string Document = "sprk_document";
    private const string Matter = "sprk_matter";
    private const string Project = "sprk_project";
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;
    private const string UrlColumn = RecordColumnSets.RegardingRecordUrlColumn;
    private static readonly Guid RecordId = Guid.Parse("a1000000-0000-0000-0000-0000000000a1");
    private static readonly Guid OtherId = Guid.Parse("a2000000-0000-0000-0000-0000000000a2");
    private static readonly Guid MatterType = Guid.Parse("a3000000-0000-0000-0000-0000000000a3");
    private static readonly EntityReference OfMatterType = new("sprk_recordtype_ref", MatterType);

    private static (string, object?) To(string column, string table, Guid? id = null) => (column, new EntityReference(table, id ?? RecordId));

    public static TheoryData<string, string, string, (string, object?)[], (string, object?)[]?> SourceRowAlone()
    {
        var data = new TheoryData<string, string, string, (string, object?)[], (string, object?)[]?>();
        void New(string because, string table, string code, params (string, object?)[] row) => data.Add(because, table, code, row, null);
        void Stored(string because, string table, string code, params (string, object?)[] row) => data.Add(because, table, code, row, []);

        New("a column Spaarke sets", Event, ServerOwnedColumnRule.BlockedColumnCode, ("createdby", "x"));
        Stored("a column Spaarke sets, on a stored row", Event, ServerOwnedColumnRule.BlockedColumnCode, ("createdby", "x"));
        New("a column only Spaarke's own writers set", "contact", AppOnlyColumnRule.Codes.AccessColumn, (RecordColumnSets.ContactAccessColumns.Order().First(), "x"));
        New("a column no source row gives", Event, ColumnSupplyCheck.NotFromSourceCode, ("sprk_accesspermission", new OptionSetValue(1)));
        New("a column only the indexing sets", Matter, SearchIndexColumnsCheck.ServerOnlyCode, (RecordColumnSets.SearchIndexLookupColumn, "x"));
        New("a key that is no logical name", Event, RecordInvariantRegistry.NonCanonicalColumnCode, ("Sprk_Name", "x"));
        New("a key that is no column name", Event, AppOnlyColumnRule.Codes.Malformed, ("sprk name", "x"));
        New("a document under a document", Document, EmailDocumentLinkCheck.ParentDocumentCode, To("sprk_parentdocument", Document));
        New("a document that comes from an email", Document, EmailDocumentLinkCheck.NoCommunicationCode, ("sprk_emailfrom", "a"));
        New("no record number", Event, RecordNumberCheck.NumberRequiredCode, ("sprk_eventnumber", " "));
        New("a number of the platform's shape", Event, RecordNumberCheck.PlatformNumberShapeCode, ("sprk_eventnumber", "EVT-000001"));
        New("a type without an id", Event, TypeOnlyRegardingPairCheck.TypeOnlyPairCode, (TypeColumn, OfMatterType));
        New("an id without a type", Event, TypeOnlyRegardingPairCheck.IdOnlyPairCode, (IdColumn, RecordId.ToString()));
        New("an id that is none", Event, TypeOnlyRegardingPairCheck.UnusablePairCode, (TypeColumn, OfMatterType), (IdColumn, "x"));
        New("a type that is none", Event, TypeOnlyRegardingPairCheck.UnusablePairCode, (TypeColumn, "x"), (IdColumn, RecordId.ToString()));
        New("a URL and no pair", Event, RegardingRecordUrlCheck.RecordUrlMismatchCode, (UrlColumn, "x"));
        New("a lookup a load does not support", Event, CoreAncestorStampCheck.UnsupportedRegardingTableCode, To("sprk_regardingipright", "sprk_ipright"));
        Stored("a lookup a load does not support, on a stored row", Event, CoreAncestorStampCheck.UnsupportedRegardingTableCode,
            To("sprk_regardingipright", "sprk_ipright"));
        New("two records and no pair", Event, CoreAncestorStampCheck.AmbiguousSourceCode,
            To("sprk_regardinginvoice", "sprk_invoice"), To("sprk_regardingbudget", "sprk_budget"));
        New("a message that says it is private", Message, ServerOwnedColumnRule.BlockedColumnCode, To(PrivateContextReference.Matter, Matter));
        New("a row that says it is Secure", Matter, AppOnlyColumnRule.Codes.SecureRoot, ("sprk_issecure", true));
        New("a project with a pair", Project, ProjectPairCheck.RefileCode, (TypeColumn, OfMatterType), (IdColumn, RecordId.ToString()));
        return data;
    }

    [Theory]
    [MemberData(nameof(SourceRowAlone))]
    public async Task ARefusalTheSourceRowAloneCauses_IsLasting(
        string because, string table, string code, (string, object?)[] row, (string, object?)[]? stored)
    {
        var decision = await Decide(table, row, stored, OwnerFixture.Creator);

        (decision.Code, decision.IsLasting).Should().Be((code, true), $"{because}: {decision.Reason}");
    }

    public static TheoryData<string, string, string, (string, object?)[], (string, object?)[]?> NotTheSourceRowAlone()
    {
        var data = new TheoryData<string, string, string, (string, object?)[], (string, object?)[]?>();
        void New(string because, string table, string code, params (string, object?)[] row) => data.Add(because, table, code, row, null);
        void Stored(string because, string table, string code, (string, object?)[] row, params (string, object?)[] stored) =>
            data.Add(because, table, code, row, stored);

        New("a number another record holds", Event, RecordNumberCheck.NumberTakenCode, ("sprk_eventnumber", "TAKEN"));
        Stored("the stored row has no number yet", Event, RecordNumberCheck.PlatformNumberShapeCode, [("sprk_eventnumber", "EVT-000001")]);
        Stored("the stored number is another", Event, RecordNumberCheck.RenumberRefusedCode, [("sprk_eventnumber", "B")], ("sprk_eventnumber", "A"));
        New("the catalog names the table of the pair's type", Event, RegardingRecordUrlCheck.RecordUrlMismatchCode,
            (TypeColumn, OfMatterType), (IdColumn, RecordId.ToString()), (UrlColumn, "x"), To("sprk_regardingmatter", Matter));
        Stored("the pair is the stored one", Event, RegardingRecordUrlCheck.RecordUrlMismatchCode, [(UrlColumn, "x")]);
        Stored("the stored document names no communication", Document, EmailDocumentLinkCheck.NoCommunicationCode, [("sprk_emailfrom", "a")]);
        Stored("the unsupported lookup is the stored one", Event, CoreAncestorStampCheck.UnsupportedRegardingTableCode,
            [To("sprk_regardingcontact", "contact")], To("sprk_regardingipright", "sprk_ipright"));
        Stored("one of the two records is the stored one", Event, CoreAncestorStampCheck.AmbiguousSourceCode,
            [To("sprk_regardinginvoice", "sprk_invoice")], To("sprk_regardingbudget", "sprk_budget"));
        New("the record it is filed under gives another", Event, CoreAncestorStampCheck.SourceNotFoundCode, To("sprk_regardinginvoice", "sprk_invoice"));
        Stored("the stored message is the private one", Message, PrivateContextReference.NotFileableCode,
            [To("sprk_regardingmatter", Matter)], To(PrivateContextReference.Matter, Matter));
        Stored("the stored flag says it", Matter, SecureSinglePathCheck.SecureCode, [("sprk_name", "n")], ("sprk_issecure", true));
        Stored("half of the project's pair is stored", Project, ProjectPairCheck.RefileCode,
            [("sprk_name", "n")], (TypeColumn, OfMatterType), (IdColumn, RecordId.ToString()));
        Stored("it is filed under another", Event, FilingNotMovedCheck.ReparentCode,
            [To("sprk_regardingmatter", Matter)], To("sprk_regardingmatter", Matter, OtherId));
        Stored("somebody changed it", Event, UnchangedSinceLoadCheck.ChangedCode, [("sprk_name", "n")], To("modifiedby", "systemuser", OtherId));
        New("its text says to load the row again", Event, ParentByIdCheck.NotByIdCode, To("sprk_regardingmatter", Project));
        New("nothing says who owns it", Event, OwnerCheck.NoSourceCode, ("sprk_name", "n"));
        New("a rule that failed", Event, RecordInvariantRegistry.FaultCode, ("sprk_name", Faulty));
        return data;
    }

    [Theory]
    [MemberData(nameof(NotTheSourceRowAlone))]
    public async Task ARefusalSomethingElseHasAPartIn_IsNotLasting(
        string because, string table, string code, (string, object?)[] row, (string, object?)[]? stored)
    {
        var decision = await Decide(table, row, stored, code == OwnerCheck.NoSourceCode ? null : OwnerFixture.Creator);

        (decision.Code, decision.IsLasting).Should().Be((code, false), $"{because}: {decision.Reason}");
    }

    /// <summary>No fact is loaded, so every rule that needs one cannot tell.</summary>
    [Fact]
    public async Task WhatCouldNotBeTold_IsNeverLasting()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);
        (string Table, (string, object?)[] Row)[] rows =
        [
            (Event, []), (Event, [To("sprk_regardinginvoice", "sprk_invoice")]), (Message, [To("sprk_regardingmatter", Matter)]),
            (Document, [To("sprk_matter", Matter)]), (Matter, []), (Project, []), ("contact", []),
            (Event, [(TypeColumn, OfMatterType), (IdColumn, RecordId.ToString())]),
            (Event, [(TypeColumn, OfMatterType), (IdColumn, RecordId.ToString()), (UrlColumn, "x")]),
        ];

        foreach (var (table, columns) in rows)
        {
            var decision = (await registry.EvaluateAsync(table, [Create(table, columns, OwnerFixture.Creator)], OwnerFixture.Context)).Single();
            (decision.IsAccepted, decision.IsLasting).Should().Be((false, false), $"{table} {decision.Code}");
        }
    }

    /// <summary>The default of each result, and that a decision is as lasting as the result it comes from.</summary>
    [Fact]
    public async Task ARefusalThatDoesNotSay_IsNotLasting_AndADecisionSaysWhatItsRuleSaid()
    {
        CheckResult.Reject("a", null, "r").IsLasting.Should().BeFalse();
        DerivationResult.Reject("a", null, "r").IsLasting.Should().BeFalse();
        InvariantRowDecision.Reject("a", null, "r").IsLasting.Should().BeFalse();
        (CheckResult.Accept.IsLasting, DerivationResult.None.IsLasting, InvariantRowDecision.Accept().IsLasting).Should().Be((false, false, false));

        foreach (var lasting in new[] { true, false })
        {
            foreach (IRowInvariant rule in new IRowInvariant[] { new Refusing(lasting), new RefusingDerivation(lasting) })
            {
                var registry = new RecordInvariantRegistry([new InvariantEntry("contact", 1, rule)], []);
                var decision = (await registry.EvaluateAsync("contact", [new(new Entity("contact"), InvariantOperation.Create)], OwnerFixture.Context)).Single();
                (decision.IsAccepted, decision.IsLasting).Should().Be((false, lasting), rule.Name);
            }
        }
    }

    // ── Builders ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private const string Faulty = "faulty";

    private static async Task<InvariantRowDecision> Decide(
        string table, (string, object?)[] columns, (string, object?)[]? stored, Guid? creator)
    {
        InvariantRow row;
        if (stored is null)
        {
            row = Create(table, columns, creator);
        }
        else
        {
            var held = Entity(table, stored);
            (held.Id, held.RowVersion) = (OtherId, "1");
            var loaded = OwnerFixture.AsLoaded(new InvariantRow(Entity(table, columns), InvariantOperation.Update(held, StoredColumns.All)));
            foreach (var (column, value) in stored)
                loaded.Operation.StoredRow![column] = value;
            row = loaded;
        }

        var types = new Dictionary<Guid, string> { [MatterType] = Matter };
        var taken = RecordNumberCheck.NumberKey(Event, "TAKEN");
        var registry = new RecordInvariantRegistry(
            RecordInvariants.Entries.Append(new InvariantEntry(Event, 1, new Faults())),
            [
                new RecordNumberFixture.TakenLoader(new Dictionary<RecordNumberKey, RecordNumberHolders> { [taken] = RecordNumberHolders.One(OtherId) }),
                RecordNumberFixture.EveryParentStandard,
                new OwnerFixture.FactLoader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, id => types[id]),
                new NoRecord(),
                .. OwnerFixture.Loaders(types),
            ]);
        return (await registry.EvaluateAsync(table, [row], OwnerFixture.Context)).Single();
    }

    private static InvariantRow Create(string table, (string, object?)[] columns, Guid? creator)
    {
        var row = Entity(table, columns);
        var handed = RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));
        return handed with { MappedCreatorId = creator };
    }

    private static Entity Entity(string table, (string Column, object? Value)[] columns)
    {
        var row = new Entity(table);
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    /// <summary>Finds none of the records a row is filed under.</summary>
    private sealed class NoRecord : ReferenceFactLoader<IntermediateRowKey, CoreAncestorRowDerivation>
    {
        public override ReferenceFactKind<IntermediateRowKey, CoreAncestorRowDerivation> Kind => CoreAncestorStampCheck.IntermediateRow;

        protected override Task<IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>> LoadAsync(
            IReadOnlyCollection<IntermediateRowKey> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<IntermediateRowKey, CoreAncestorRowDerivation>>(
                new Dictionary<IntermediateRowKey, CoreAncestorRowDerivation>());
    }

    private sealed class Faults : IRowCheck
    {
        public string Name => "faults";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            Equals(row.GetMergedValue("sprk_name"), Faulty) ? throw new InvalidOperationException("Test.") : CheckResult.Accept;
    }

    private sealed class Refusing(bool lasting) : IRowCheck
    {
        public string Name => "check";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Reject("a", null, "r", lasting);
    }

    private sealed class RefusingDerivation(bool lasting) : IRowDerivation
    {
        public string Name => "derivation";

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Reject("a", null, "r", lasting);
    }
}
