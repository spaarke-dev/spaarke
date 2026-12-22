using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-8 on the bulk path (<see cref="RegardingRecordUrlCheck"/>, data-onboarding task 015 slice 4d-1): the table set and
/// the column pinned against the BFF, the check's must-fire and must-not-fire cases on Create and Update, its
/// <see cref="RegardingRecordUrlCheck.RecordTypeTable"/> fact, its place in <see cref="RecordInvariants.Entries"/>, and the stated
/// difference from the single path (<see cref="RegardingPairWrite.TryAdmitRecordUrl"/>).
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class RegardingRecordUrlCheckTests
{
    private const string UrlColumn = RecordColumnSets.RegardingRecordUrlColumn;
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string Mismatch = RegardingRecordUrlCheck.RecordUrlMismatchCode;

    private const string Id = "aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb";
    private const string OtherId = "aaaaaaaa-1111-2222-3333-cccccccccccc";
    private const string Canonical = "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=" + Id;
    private const string ExpectedForm = "/main.aspx?pagetype=entityrecord&etn={table}&id={lower-case id}";

    private static readonly Guid MatterType = Guid.Parse("dddddddd-1111-2222-3333-eeeeeeeeeeee");

    private static readonly string[] Tables = ["sprk_communication", "sprk_event", "sprk_project"];

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    /// <summary>The catalog names <c>sprk_matter</c> for <see cref="MatterType"/>.</summary>
    private static readonly IReferenceSnapshot MatterNamed = Named("sprk_matter");

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheR1RegardingRecordUrlTables_AreThoseTheBffsRuleAppliesTo_RestrictedToTheR1Tables()
    {
        RecordColumnSets.R1RegardingRecordUrlTables.Should().BeEquivalentTo(
            RecordColumnSets.R1TableColumnPolicies.Keys.Where(OwnedChildWrite.RegardingRecordUrlRuleApplies));
        RecordColumnSets.R1RegardingRecordUrlTables.Should().BeEquivalentTo(Tables);
        RecordColumnSets.R1RegardingRecordUrlTables.Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheColumnAndTheCanonicalForm_AreTheBffs()
    {
        RecordColumnSets.RegardingRecordUrlColumn.Should().Be("sprk_regardingrecordurl").And.Be(RegardingPairWrite.RecordUrlColumn);
        InvoiceFamilyCoreRecordGuard.CanonicalRecordUrl("sprk_matter", Guid.Parse(Id)).Should().Be(Canonical);
        RegardingRecordType.BuildRecordUrl("sprk_matter", Id).Should().Be(Canonical);
    }

    [Fact]
    public void TheCodesNameAndOrder_AreTheContractsStableOnes()
    {
        RegardingRecordUrlCheck.RecordUrlMismatchCode.Should().Be("invariant.NEW-8.record_url_mismatch");
        RegardingRecordUrlCheck.UndecidedCode.Should().Be("invariant.NEW-8.undecided");
        RegardingRecordUrlCheck.InvariantName.Should().Be("RegardingRecordUrlCanonical");
        RegardingRecordUrlCheck.Order.Should().Be(250);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("contact")]
    [InlineData("sprk_document")]
    public void TheConstructor_RefusesATableTheRuleDoesNotApplyTo(string table) =>
        FluentActions.Invoking(() => new RegardingRecordUrlCheck(table)).Should().Throw<ArgumentException>();

    // ── A whole pair ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void TheCanonicalUrl_IsAccepted_OnCreateAndOnUpdate_AndAWrongOneIsRefused(string table)
    {
        Check(table, Create(table, Canonical, Id, Type()), MatterNamed).IsAccepted.Should().BeTrue();
        Check(table, Update(table, Payload(table, Canonical, Id, Type())), MatterNamed).IsAccepted.Should().BeTrue();

        var wrong = Canonical.Replace(Id, OtherId, StringComparison.Ordinal);
        ShouldMismatch(Check(table, Create(table, wrong, Id, Type()), MatterNamed));
        ShouldMismatch(Check(table, Update(table, Payload(table, wrong, Id, Type())), MatterNamed));
    }

    [Theory]
    [InlineData("AAAAAAAA-1111-2222-3333-BBBBBBBBBBBB")]
    [InlineData("{aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb}")]
    [InlineData("  {AAAAAAAA-1111-2222-3333-BBBBBBBBBBBB} ")]
    public void ThePairId_InAnyCaseOrBraced_NamesTheRecord_AndTheUrlStaysLowerCase(string pairId) =>
        Check("sprk_event", Create("sprk_event", Canonical, pairId, Type()), MatterNamed).IsAccepted.Should().BeTrue();

    [Theory]
    [InlineData(" sprk_matter ")]
    [InlineData("SPRK_Matter")]
    public void TheCatalogsTable_IsTrimmedAndLowerCased_AsTheBffReadsIt(string catalogTable) =>
        Check("sprk_event", Create("sprk_event", Canonical, Id, Type()), Named(catalogTable)).IsAccepted.Should().BeTrue();

    /// <summary>URLs that name the right record in another form. The single path admits and rewrites each; the bulk path refuses.</summary>
    public static TheoryData<string> NonCanonicalUrlsOfTheRightRecord() => new()
    {
        "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=AAAAAAAA-1111-2222-3333-BBBBBBBBBBBB",
        "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb}",
        "/main.aspx?pagetype=entityrecord&etn=SPRK_Matter&id=" + Id,
        "https://contoso.example" + Canonical,
        "/main.aspx?etn=sprk_matter&pagetype=entityrecord&id=" + Id,
        Canonical + "&appid=00000000-0000-0000-0000-000000000001",
        " " + Canonical,
        Canonical + " ",
    };

    [Theory]
    [MemberData(nameof(NonCanonicalUrlsOfTheRightRecord))]
    public void ANonCanonicalUrlOfTheRightRecord_IsRefused_WithOrWithoutAType_WhereTheSinglePathRewritesIt(string url)
    {
        ShouldMismatch(Check("sprk_event", Create("sprk_event", url, Id, Type()), MatterNamed));
        ShouldMismatch(Check("sprk_event", Create("sprk_event", url, Id, type: null), ReferenceSnapshot.Empty));

        RegardingPairWrite.TryAdmitRecordUrl(url, "sprk_matter", Guid.Parse(Id), out var rewritten)
            .Should().BeTrue("the stated difference: the single path admits it");
        rewritten.Should().Be(Canonical);
    }

    /// <summary>URLs that name another record, or none.</summary>
    public static TheoryData<string> WrongUrls() => new()
    {
        "/main.aspx?pagetype=entityrecord&etn=sprk_project&id=" + Id,
        "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=" + OtherId,
        "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=",
        "/main.aspx?pagetype=entityrecord&etn=&id=" + Id,
        "/main.aspx?pagetype=entityrecord",
        "not a url",
    };

    [Theory]
    [MemberData(nameof(WrongUrls))]
    public void AUrlOfAnotherRecordOrOfNone_IsRefusedOnBothPaths(string url)
    {
        ShouldMismatch(Check("sprk_event", Create("sprk_event", url, Id, Type()), MatterNamed));
        RegardingPairWrite.TryAdmitRecordUrl(url, "sprk_matter", Guid.Parse(Id), out _).Should().BeFalse();
    }

    [Fact]
    public void AUrlThatIsNotText_IsRefused() =>
        ShouldMismatch(Check("sprk_event", Create("sprk_event", new Uri("https://contoso.example"), Id, Type()), MatterNamed));

    // ── A pair that names no record ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-id")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void AUrlWithNoPairIdOrAMalformedOne_IsRefused_WithOrWithoutAType(string? pairId)
    {
        foreach (var table in Tables)
        {
            ShouldMismatch(Check(table, Create(table, Canonical, pairId, Type()), MatterNamed));
            ShouldMismatch(Check(table, Create(table, Canonical, pairId, type: null), ReferenceSnapshot.Empty));
        }
    }

    [Fact]
    public void AnAllZeroPairId_NamesNoRecord_EvenWhenTheUrlNamesTheSameId_WithOrWithoutAType()
    {
        // The URL matches the id, so only the rule that an all-zero id is no id refuses it.
        const string zero = "00000000-0000-0000-0000-000000000000";
        var url = RegardingRecordType.BuildRecordUrl("sprk_matter", zero);

        foreach (var table in Tables)
        {
            ShouldMismatch(Check(table, Create(table, url, zero, Type()), MatterNamed));
            ShouldMismatch(Check(table, Create(table, url, zero, type: null), ReferenceSnapshot.Empty));
        }
    }

    [Fact]
    public void ATypeThatIsNotAReferenceToACatalogRow_IsRefused_NeverReadAsNoType()
    {
        object[] unreadable =
        [
            new EntityReference("sprk_recordtype_ref", Guid.Empty),
            new EntityReference("sprk_matter", MatterType),
            MatterType,
            "/sprk_recordtype_refs(" + MatterType.ToString("D") + ")",
        ];

        foreach (var type in unreadable)
            ShouldMismatch(Check("sprk_event", Create("sprk_event", Canonical, Id, type), MatterNamed));
    }

    // ── A pair with an id and no type: the URL's own table stands (as the single path) ────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("account")]
    [InlineData("sprk_anything2")]
    public void WithNoType_TheCanonicalUrlOfItsOwnTable_IsAccepted_AndAsksNoFact(string etn)
    {
        var url = RegardingRecordType.BuildRecordUrl(etn, Id);
        foreach (var table in Tables)
        {
            var create = Create(table, url, Id, type: null);
            var update = Update(table, Payload(table, url, Id, type: null));

            new RegardingRecordUrlCheck(table).FactsNeeded(create, Context).Should().BeEmpty();
            new RegardingRecordUrlCheck(table).FactsNeeded(update, Context).Should().BeEmpty();
            Check(table, create, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
            Check(table, update, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
        }

        RegardingPairWrite.TryAdmitRecordUrl(url, null, Guid.Parse(Id), out var canonical).Should().BeTrue("the single path agrees");
        canonical.Should().Be(url);
    }

    [Theory]
    [InlineData("Sprk_matter")]
    [InlineData("1sprk_matter")]
    [InlineData("sprk matter")]
    [InlineData("sprk_matter&etn=sprk_project")]
    [InlineData("sprk_matt\u00E9r")]
    [InlineData("a2345678901234567890123456789012345678901234567890123456789012345")]
    public void WithNoType_ATableNameThatIsNotAWellFormedLowerCaseLogicalName_IsRefused(string etn) =>
        ShouldMismatch(Check(
            "sprk_event", Create("sprk_event", RegardingRecordType.BuildRecordUrl(etn, Id), Id, type: null), ReferenceSnapshot.Empty));

    [Fact]
    public void WithNoType_AnotherRecordsId_IsRefused() =>
        ShouldMismatch(Check(
            "sprk_event", Create("sprk_event", RegardingRecordType.BuildRecordUrl("sprk_matter", OtherId), Id, type: null),
            ReferenceSnapshot.Empty));

    // ── Not judged ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankUrl_CountsAsAbsent_WhateverThePair(string? url)
    {
        foreach (var table in Tables)
        {
            foreach (var pairId in new[] { null, Id, "not-an-id" })
            {
                var create = Create(table, url, pairId, Type());
                new RegardingRecordUrlCheck(table).FactsNeeded(create, Context).Should().BeEmpty();
                Check(table, create, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
                Check(table, Update(table, Payload(table, url, pairId, Type())), ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
            }
        }
    }

    [Fact]
    public void ARowWithNoUrlKey_IsAccepted() =>
        Check("sprk_event", new InvariantRow(new Entity("sprk_event") { [IdColumn] = Id, [TypeColumn] = Type() }, InvariantOperation.Create),
            ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();

    [Fact]
    public void AnUpdateNamingNeitherTheUrlNorThePair_IsNotJudged_WhateverTheStoredUrl()
    {
        var stored = Payload("sprk_event", "https://contoso.example/anything", Id, Type());
        var ordinary = Update("sprk_event", new Entity("sprk_event") { ["sprk_description"] = "d" }, stored);
        var blank = Update("sprk_event", Payload("sprk_event", " ", null, null), stored);

        foreach (var row in new[] { ordinary, blank })
        {
            new RegardingRecordUrlCheck("sprk_event").FactsNeeded(row, Context).Should().BeEmpty();
            Check("sprk_event", row, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
        }
    }

    // ── Update: the merged row ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AnUpdateSendingOnlyTheUrl_IsJudgedAgainstTheStoredPair()
    {
        var stored = Payload("sprk_event", null, Id, Type());

        Check("sprk_event", Update("sprk_event", new Entity("sprk_event") { [UrlColumn] = Canonical }, stored), MatterNamed)
            .IsAccepted.Should().BeTrue();
        ShouldMismatch(Check("sprk_event",
            Update("sprk_event", new Entity("sprk_event") { [UrlColumn] = Canonical.Replace(Id, OtherId, StringComparison.Ordinal) }, stored),
            MatterNamed));
    }

    [Fact]
    public void AnUpdateMovingEitherHalfOfThePair_AwayFromTheStoredUrl_IsRefused_UnlessItSendsTheNewUrl()
    {
        var stored = Payload("sprk_event", Canonical, Id, Type());
        var newUrl = RegardingRecordType.BuildRecordUrl("sprk_matter", OtherId);

        ShouldMismatch(Check("sprk_event", Update("sprk_event", new Entity("sprk_event") { [IdColumn] = OtherId }, stored), MatterNamed));
        ShouldMismatch(Check("sprk_event", Update("sprk_event", new Entity("sprk_event") { [TypeColumn] = Type() }, stored), Named("sprk_project")));
        Check("sprk_event", Update("sprk_event", new Entity("sprk_event") { [IdColumn] = OtherId, [UrlColumn] = newUrl }, stored), MatterNamed)
            .IsAccepted.Should().BeTrue();
        Check("sprk_event", Update("sprk_event", new Entity("sprk_event") { [IdColumn] = Id }, stored), MatterNamed)
            .IsAccepted.Should().BeTrue("the same pair, sent again");
    }

    // ── The fact ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AWholePairWithACanonicalLookingUrl_AsksTheTypesTable()
    {
        var requests = new RegardingRecordUrlCheck("sprk_event").FactsNeeded(Create("sprk_event", Canonical, Id, Type()), Context).ToList();

        requests.Should().ContainSingle();
        requests[0].Kind.Should().BeSameAs(RegardingRecordUrlCheck.RecordTypeTable);
        requests[0].Key.Should().Be(MatterType);
    }

    [Fact]
    public void ATypeTheCatalogDoesNotHave_OrThatNamesNoTable_IsRefusedMismatch()
    {
        foreach (var table in Tables)
        {
            var row = Create(table, Canonical, Id, Type());
            ShouldMismatch(Check(table, row, Named(null)));
            ShouldMismatch(Check(table, row, Named("  ")));
        }
    }

    [Fact]
    public void AFactThatWasNotLoaded_IsRefusedUndecided_OnCreateAndOnUpdate_NeverAccepted()
    {
        foreach (var table in Tables)
        {
            CheckResult[] results =
            [
                Check(table, Create(table, Canonical, Id, Type()), ReferenceSnapshot.Empty),
                Check(table, Update(table, Payload(table, Canonical, Id, Type())), ReferenceSnapshot.Empty),
            ];
            foreach (var result in results)
            {
                result.IsAccepted.Should().BeFalse();
                result.Code.Should().Be(RegardingRecordUrlCheck.UndecidedCode);
                result.Column.Should().Be(UrlColumn);
                result.Reason.Should().NotContain(Id).And.NotContain(MatterType.ToString("D"));
            }
        }
    }

    // ── Through the registry over RecordInvariants.Entries ─────────────────────────────────────────────────────────────

    [Fact]
    public void RowNewEight_IsRegisteredAfterRowNewSeven_ForExactlyTheRulesTables()
    {
        RegardingRecordUrlCheck.Order.Should().BeGreaterThan(TypeOnlyRegardingPairCheck.Order);
        var entries = RecordInvariants.Entries.Where(e => e.Invariant is RegardingRecordUrlCheck).ToList();
        entries.Select(e => e.TableLogicalName).Should().BeEquivalentTo(Tables);
        entries.Should().AllSatisfy(e => e.Order.Should().Be(RegardingRecordUrlCheck.Order));
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public async Task ThroughTheRegistry_TheTypesTableIsLoadedOnce_AndEachDecisionReachesTheRow(string table)
    {
        var loader = new TypeTableLoader(new Dictionary<Guid, string> { [MatterType] = "sprk_matter" });
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, [RecordNumberFixture.NoNumberTaken, loader]);

        var decisions = await registry.EvaluateAsync(
            table,
            [
                Writers(Payload(table, Canonical, Id, Type())),
                Writers(Payload(table, RegardingRecordType.BuildRecordUrl("sprk_project", Id), Id, Type())),
                Writers(Payload(table, Canonical, null, Type())),
                Writers(Payload(table, Canonical, Id, type: null)),
            ],
            Context);

        decisions.Select(d => d.Code).Should().Equal(
            null, Mismatch, TypeOnlyRegardingPairCheck.TypeOnlyPairCode, null);
        loader.Asked.Should().Equal([MatterType], "one set read for the chunk, one distinct key");
    }

    [Fact]
    public async Task ThroughTheRegistry_WithNoLoader_AWholePairsUrlIsUndecided()
    {
        var decision = (await RecordNumberFixture.Registry.EvaluateAsync(
            "sprk_event", [Writers(Payload("sprk_event", Canonical, Id, Type()))], Context)).Single();

        decision.Code.Should().Be(RegardingRecordUrlCheck.UndecidedCode);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EntityReference Type() => new("sprk_recordtype_ref", MatterType);

    private static CheckResult Check(string table, InvariantRow row, IReferenceSnapshot refs) =>
        new RegardingRecordUrlCheck(table).Check(row, Context, refs);

    private static Entity Payload(string table, object? url, string? pairId, object? type) =>
        new(table) { [UrlColumn] = url, [IdColumn] = pairId, [TypeColumn] = type };

    private static InvariantRow Create(string table, object? url, string? pairId, object? type) =>
        new(Payload(table, url, pairId, type), InvariantOperation.Create);

    private static InvariantRow Update(string table, Entity payload, Entity? stored = null) =>
        new(payload, InvariantOperation.Update(stored ?? new Entity(table, Guid.NewGuid())));

    /// <summary>The Create seam's row: the source's columns declared, a legacy number where the table needs one, then the owner bind.</summary>
    private static InvariantRow Writers(Entity payload) =>
        RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(new InvariantRow(payload, InvariantOperation.Create)
        {
            SuppliedColumns = payload.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));

    /// <summary>A snapshot where <see cref="MatterType"/> was read: the catalog names <paramref name="table"/>, or has no row (null).</summary>
    private static IReferenceSnapshot Named(string? table) =>
        new ReferenceSnapshot.Builder()
            .AddLoaded(RegardingRecordUrlCheck.RecordTypeTable, [MatterType],
                table is null ? new Dictionary<Guid, string>() : new Dictionary<Guid, string> { [MatterType] = table })
            .Build();

    private static void ShouldMismatch(CheckResult result)
    {
        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(Mismatch);
        result.Column.Should().Be(UrlColumn);
        result.Reason.Should().Contain(ExpectedForm, "the refusal states the expected form literally")
            .And.NotContain(Id).And.NotContain(OtherId).And.NotContain("contoso").And.NotContain("sprk_matter");
    }

    private sealed class TypeTableLoader(IReadOnlyDictionary<Guid, string> catalog) : ReferenceFactLoader<Guid, string>
    {
        private readonly List<Guid> _asked = [];

        public IReadOnlyList<Guid> Asked => _asked;

        public override ReferenceFactKind<Guid, string> Kind => RegardingRecordUrlCheck.RecordTypeTable;

        protected override Task<IReadOnlyDictionary<Guid, string>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            _asked.AddRange(keys);
            return Task.FromResult(catalog);
        }
    }
}
