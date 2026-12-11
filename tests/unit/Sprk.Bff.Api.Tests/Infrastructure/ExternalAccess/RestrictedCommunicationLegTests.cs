using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;

/// <summary>
/// spaarkeai-word-add-in-r1 task 160 (uac-r2 review M4, R2-M2a/b/d): the Restricted-communication leg of
/// <see cref="ExternalDocumentNarrowing"/> at the decision level, and its two contracts with the shared 065 read
/// (<see cref="CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(IEnumerable{Guid}, CommunicationOpenThreadGate.RowQuery, CancellationToken)"/>):
/// the access value rides in the SAME request (no read is added), and <see cref="ExternalVisibility"/>'s communication-node
/// verdicts do not change. The route-level must-fire / must-not-fire cases through the real root rule are in
/// <c>RestrictedCommunicationDocumentNarrowingTests</c>.
/// </summary>
/// <remarks>
/// The in-memory Web API here returns ONLY the columns a row was seeded with, projected through <c>$select</c>: a
/// communication seeded without <c>sprk_accesspermission</c> answers without the column (R2-M2a's "absent column"), one seeded
/// with an explicit null answers null. Every communication is NOT internal-only and on an EXPLICITLY Open thread, so the
/// access value is the only variable.
/// </remarks>
[Trait("category", "external-access")]
[Trait("status", "new")]
public sealed class RestrictedCommunicationLegTests
{
    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;
    private const int Open = 100000000;
    private const int Private = 100000001;

    private readonly WebApi _api = new();

    // ── R2-M2a: the leg's reading of the communication's own value ─────────────────────────────────────────────────

    public static TheoryData<string> HidingValues => new() { "restricted", "absent", "unknown-option", "string", "fraction", "boolean" };

    public static TheoryData<string> NonHidingValues => new() { "null", "standard", "limited" };

    [Theory]
    [MemberData(nameof(HidingValues))]
    public async Task ADocumentLinkedToACommunicationWhoseOwnValueIsRestrictedOrUnreadable_IsHidden(string value)
    {
        var doc = Row(communication: _api.Communication(Access(value)));

        (await Decide(doc)).ReasonFor(doc).Should().Be(DocumentNarrowingReason.CommunicationRestricted, value);
    }

    [Theory]
    [MemberData(nameof(NonHidingValues))]
    public async Task ADocumentLinkedToACommunicationWhoseOwnValueIsNullStandardOrLimited_IsVisible(string value)
    {
        var doc = Row(communication: _api.Communication(Access(value)));

        (await Decide(doc)).IsVisible(doc).Should().BeTrue(value);
    }

    [Fact]
    public async Task AnAttachmentWithNoLink_UnderAnEmlLinkedToARestrictedCommunication_IsHidden()
    {
        var eml = _api.Document(communication: _api.Communication(Access("restricted")));
        var attachment = Row(parent: eml);

        (await Decide(attachment)).ReasonFor(attachment).Should().Be(DocumentNarrowingReason.CommunicationRestricted);
    }

    [Fact]
    public async Task OnlyTheFirstLinkDecides_AnOwnStandardLinkUnderAnEmlLinkedToARestrictedCommunication_IsVisible()
    {
        var restricted = _api.Communication(Access("restricted"));
        var standard = _api.Communication(Access("standard"));
        var doc = Row(communication: standard, parent: _api.Document(communication: restricted));

        (await Decide(doc)).IsVisible(doc).Should().BeTrue("the communication leg takes the FIRST link (task 188), and so does this one");
    }

    [Fact]
    public async Task OnlyTheFirstLinkDecides_AnOwnRestrictedLinkUnderAnEmlLinkedToAStandardCommunication_IsHidden()
    {
        var restricted = _api.Communication(Access("restricted"));
        var standard = _api.Communication(Access("standard"));
        var doc = Row(communication: restricted, parent: _api.Document(communication: standard));

        (await Decide(doc)).ReasonFor(doc).Should().Be(DocumentNarrowingReason.CommunicationRestricted);
    }

    [Fact]
    public async Task TheAppOnlyByIdSeam_AppliesTheLeg()
    {
        var hidden = _api.Document(communication: _api.Communication(Access("restricted")));
        var shown = _api.Document(communication: _api.Communication(Access("standard")));

        var result = await ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { hidden, shown }, _api.Query, CancellationToken.None);

        result.ReasonFor(hidden).Should().Be(DocumentNarrowingReason.CommunicationRestricted);
        result.IsVisible(shown).Should().BeTrue();
    }

    [Theory]
    [InlineData("restricted", false)]
    [InlineData("standard", true)]
    public async Task TheMarkerAwareInvoiceDecision_AppliesTheLeg_TheMarkerSkipsOnlyTheOwnLeg(string communicationValue, bool visible)
    {
        // A marked submission .eml (ebilling-r1 task 098): own value Restricted, sprk_isemailarchive and the submission marker
        // both JSON true, read through the marker-reading overload. The marker skips its OWN leg (the Standard control is
        // visible, so the skip really ran); it never skips the communication leg (the Restricted case is hidden).
        var id = Guid.NewGuid();
        var doc = ExternalDocumentNarrowing.FromWebApi(id, new Dictionary<string, JsonElement>
        {
            ["sprk_documentid"] = JsonSerializer.SerializeToElement(id.ToString()),
            [ExternalDocumentNarrowing.AccessPermissionField] = JsonSerializer.SerializeToElement(Restricted),
            [ExternalDocumentNarrowing.RelatedCommunicationValue] =
                JsonSerializer.SerializeToElement(_api.Communication(Access(communicationValue)).ToString()),
            [ExternalDocumentNarrowing.ParentDocumentValue] = JsonSerializer.SerializeToElement<object?>(null),
            [ExternalDocumentNarrowing.EmailArchiveField] = JsonSerializer.SerializeToElement(true),
            [ExternalDocumentNarrowing.SubmissionMarkerField] = JsonSerializer.SerializeToElement(true),
        }, readSubmissionMarker: true);
        doc.SubmissionMarked.Should().BeTrue("the row carries both marker columns as JSON true");

        var result = await ExternalDocumentNarrowing.DecideAsync(new[] { doc }, _api.Query, CancellationToken.None, honourSubmissionMarker: true);

        result.ReasonFor(doc).Should().Be(
            visible ? DocumentNarrowingReason.Visible : DocumentNarrowingReason.CommunicationRestricted, communicationValue);
    }

    // ── Decision B (uac-r2 2026-12-09): a vetoed communication says CommunicationRestricted, a merely hidden one CommunicationHidden ──

    [Theory]
    [InlineData("restricted")]
    [InlineData("absent")]
    public async Task AnInternalOnlyCommunicationThatIsAlsoNarrowed_IsCommunicationRestricted_NotCommunicationHidden(string value)
    {
        // The veto is decided BEFORE the internal-only test, so the narrowing is not masked by the (benign) internal-only flag.
        var doc = Row(communication: _api.Communication(Access(value), internalOnly: true));

        (await Decide(doc)).ReasonFor(doc).Should().Be(DocumentNarrowingReason.CommunicationRestricted, value);
    }

    [Theory]
    [InlineData("internal")]
    [InlineData("private")]
    public async Task ACommunicationHiddenOnlyAsInternalOnlyOrNotOpen_IsCommunicationHidden(string shape)
    {
        var communication = shape == "internal"
            ? _api.Communication(Access("standard"), internalOnly: true)
            : _api.Communication(Access("standard"), threadPrivacy: Private);
        var doc = Row(communication: communication);

        (await Decide(doc)).ReasonFor(doc).Should().Be(DocumentNarrowingReason.CommunicationHidden, shape);
    }

    [Theory]
    [InlineData("marker")]
    [InlineData("absent")]
    public async Task ACommunicationWhoseDocumentFilingIsPending_IsCommunicationRestricted(string marker)
    {
        var doc = Row(communication: _api.Communication(Access("standard"),
            filingPending: marker == "absent" ? "absent" : "[\"00000000-0000-0000-0000-000000000001\"]"));

        (await Decide(doc)).ReasonFor(doc).Should().Be(DocumentNarrowingReason.CommunicationRestricted, marker);
    }

    [Fact]
    public async Task TheVetoRead_ReportsTheVetoedSet_AndLeavesTheMerelyHiddenOut()
    {
        var restricted = _api.Communication(Access("restricted"));
        var internalAndRestricted = _api.Communication(Access("restricted"), internalOnly: true);
        var internalOnly = _api.Communication(Access("standard"), internalOnly: true);
        var notOpen = _api.Communication(Access("standard"), threadPrivacy: Private);
        var visible = _api.Communication(Access("standard"));
        var missing = Guid.NewGuid();

        var read = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(
            new[] { restricted, internalAndRestricted, internalOnly, notOpen, visible, missing }, _api.Query,
            hideRestrictedAccess: true, CancellationToken.None);

        read.Visible.Should().BeEquivalentTo(new[] { visible });
        read.Vetoed.Should().BeEquivalentTo(new[] { restricted, internalAndRestricted, missing });
    }

    [Fact]
    public async Task The065Read_WithoutTheOptIn_ReportsNoVeto()
    {
        var restricted = _api.Communication(Access("restricted"));

        var read = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(
            new[] { restricted, Guid.NewGuid() }, _api.Query, hideRestrictedAccess: false, CancellationToken.None);

        read.Visible.Should().BeEquivalentTo(new[] { restricted });
        read.Vetoed.Should().BeEmpty("without the opt-in the veto columns are not read");
    }

    [Fact]
    public void CommunicationRestricted_HasItsOwnLogCode()
    {
        DocumentNarrowingResult.CodeOf(DocumentNarrowingReason.CommunicationRestricted).Should().Be("related_communication_restricted");
        DocumentNarrowingResult.CodeOf(DocumentNarrowingReason.CommunicationHidden).Should().Be("related_communication_hidden");
    }

    // ── R2-M2d: the value rides in the same request ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NDocuments_CostTheSameRequests_AndEveryCommunicationReadSelectsTheValue()
    {
        // 120 documents, each linked to its own communication on its own Open thread: ⌈120/50⌉ = 3 communication reads and
        // 3 thread reads, as before the leg. No document read (every row decides on its own link).
        var rows = Enumerable.Range(0, 120).Select(_ => Row(communication: _api.Communication(Access("standard")))).ToArray();

        var result = await Decide(rows);

        rows.Should().OnlyContain(r => result.IsVisible(r));
        result.Cost.Should().Be(new DocumentNarrowingCost(Rows: 120, HopLevels: 0, DocumentReads: 0, CommunicationReads: 3, ThreadReads: 3));
        _api.ReadsOf("sprk_communications").Should().HaveCount(3)
            .And.OnlyContain(odata => SelectOf(odata).Contains("sprk_accesspermission"));
    }

    [Fact]
    public async Task TheVetoRead_AndThe065Read_MakeTheSameNumberOfRequests_OverTheSameCommunications()
    {
        var ids = Enumerable.Range(0, 120).Select(_ => _api.Communication(Access("standard"))).ToList();

        await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(ids, _api.Query, CancellationToken.None);
        var without = _api.Reads.Count;
        _api.ClearReads();
        await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(ids, _api.Query, CancellationToken.None, hideRestrictedAccess: true);

        _api.Reads.Count.Should().Be(without).And.Be(6, "3 communication chunks and 3 thread chunks, with or without the value");
    }

    [Fact]
    public async Task ARestrictedCommunication_IsLeftOutBeforeTheThreadRead_SoNoRequestIsAdded()
    {
        var doc = Row(communication: _api.Communication(Access("restricted")));

        var result = await Decide(doc);

        result.Cost.Should().Be(new DocumentNarrowingCost(Rows: 1, HopLevels: 0, DocumentReads: 0, CommunicationReads: 1, ThreadReads: 0));
    }

    // ── R2-M2b: the shared 065 read without the opt-in is unchanged ────────────────────────────────────────────────

    [Fact]
    public async Task The065Read_WithoutTheOptIn_SelectsExactlyWhatItSelectedBefore()
    {
        var id = _api.Communication(Access("standard"));

        await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(new[] { id }, _api.Query, CancellationToken.None);

        _api.ReadsOf("sprk_communications").Should().ContainSingle().Which.Should().Be(
            $"$select=sprk_communicationid,sprk_isinternalonly,_sprk_communicationthread_value&$filter=sprk_communicationid eq {id:D}&$top=1");
    }

    [Theory]
    [MemberData(nameof(HidingValues))]
    [MemberData(nameof(NonHidingValues))]
    public async Task The065Read_WithoutTheOptIn_IgnoresTheValue(string value)
    {
        var id = _api.Communication(Access(value));

        var visible = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(new[] { id }, _api.Query, CancellationToken.None);

        visible.Should().Contain(id, "the 065 rule decides a communication on its flag and thread only ({0})", value);
    }

    [Fact]
    public async Task TheOptIn_NeverShowsACommunicationThe065RuleHides()
    {
        var internalOnly = _api.Communication(Access("standard"), internalOnly: true);
        var privateThread = _api.Communication(Access("standard"), threadPrivacy: Private);

        var visible = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(
            new[] { internalOnly, privateThread }, _api.Query, CancellationToken.None, hideRestrictedAccess: true);

        visible.Should().BeEmpty("the veto only ever removes");
    }

    // ── R2-M2b: ExternalVisibility's communication-node verdicts are unchanged ─────────────────────────────────────

    /// <summary>
    /// The composed predicate over <see cref="ExternalVisibilityTests.World"/>, with each communication's own value served as
    /// the Web API would serve it. The communication NODE is decided by its roots and THE 065 rule exactly as before (a
    /// Restricted or unreadable own value does not hide it); the document linked to it is decided by the narrowing, which the
    /// leg now hides.
    /// </summary>
    [Theory]
    [MemberData(nameof(HidingValues))]
    [MemberData(nameof(NonHidingValues))]
    public async Task ExternalVisibility_TheCommunicationNodeVerdict_IsUnchanged_TheLinkedDocumentFollowsTheLeg(string value)
    {
        var world = new ExternalVisibilityTests.World();
        var matter = world.Root();
        var communication = world.Communication(internalOnly: false, world.Thread(Open), matter);
        var document = world.Document(communication: communication, matter: matter);
        var readers = WithCommunicationAccess(world, communication, Access(value), out var communicationSelects);

        var result = await ExternalVisibility.DecideAsync(
            new[] { ("sprk_communication", communication), ("sprk_document", document) }, readers, CancellationToken.None);

        result.For("sprk_communication", communication).Verdict.Should().Be(ExternalVisibilityVerdict.Visible, value);
        result.For("sprk_communication", communication).Reason.Should().Be(ExternalVisibilityReason.Visible);
        result.For("sprk_document", document).Verdict.Should().Be(
            HidingValues.Any(v => (string)v[0] == value) ? ExternalVisibilityVerdict.Hidden : ExternalVisibilityVerdict.Visible, value);
        communicationSelects.Should().Contain(s => !s.Contains("sprk_accesspermission"),
            "the communication node's read is the 065 read, without the value");
    }

    [Theory]
    [InlineData("internal")]
    [InlineData("private")]
    [InlineData("nothread")]
    public async Task ExternalVisibility_AHiddenCommunicationNode_StaysHiddenForTheSameReason_WhateverItsOwnValue(string shape)
    {
        foreach (var value in new[] { "standard", "restricted", "absent" })
        {
            var world = new ExternalVisibilityTests.World();
            var matter = world.Root();
            var communication = shape switch
            {
                "internal" => world.Communication(internalOnly: true, world.Thread(Open), matter),
                "private" => world.Communication(internalOnly: false, world.Thread(Private), matter),
                _ => world.Communication(internalOnly: false, thread: null, matter),
            };
            var baseline = (await ExternalVisibility.DecideAsync(
                new[] { ("sprk_communication", communication) }, world.Readers(), CancellationToken.None)).For("sprk_communication", communication);
            var readers = WithCommunicationAccess(world, communication, Access(value), out _);

            var decision = (await ExternalVisibility.DecideAsync(
                new[] { ("sprk_communication", communication) }, readers, CancellationToken.None)).For("sprk_communication", communication);

            decision.Verdict.Should().Be(ExternalVisibilityVerdict.Hidden, $"{shape}/{value}");
            decision.Reason.Should().Be(baseline.Reason, $"{shape}/{value}");
        }
    }

    /// <summary>
    /// <paramref name="world"/>'s readers, with <paramref name="communication"/>'s own <c>sprk_accesspermission</c> answered as
    /// <paramref name="access"/> whenever a communication read selects it (<see cref="Absent"/>: left out of the answer), and the document
    /// narrowing reading through the same query. Records every communication read's <c>$select</c>.
    /// </summary>
    private static ExternalVisibility.Readers WithCommunicationAccess(
        ExternalVisibilityTests.World world, Guid communication, JsonElement? access, out List<string> communicationSelects)
    {
        var selects = new List<string>();
        communicationSelects = selects;
        var readers = world.Readers();

        async Task<IReadOnlyList<Dictionary<string, JsonElement>>> Query(string set, string odata, CancellationToken ct)
        {
            var rows = await world.Query(set, odata, ct);
            if (set != CommunicationOpenThreadGate.CommunicationSet)
                return rows;
            lock (selects) selects.Add(SelectOf(odata));
            if (!SelectOf(odata).Split(',').Contains("sprk_accesspermission"))
                return rows;
            foreach (var row in rows.Where(r => r["sprk_communicationid"].GetString() == communication.ToString()))
            {
                if (access is { } value)
                    row["sprk_accesspermission"] = value;
                else
                    row.Remove("sprk_accesspermission"); // the column is absent from the answer
            }

            return rows;
        }

        return readers with
        {
            Query = Query,
            Documents = (ids, ct) => ExternalDocumentNarrowing.ReadAndDecideAsync(ids, Query, ct),
        };
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A communication's own value as the Web API answers it; <see langword="null"/>: the column is absent.</summary>
    private static JsonElement? Access(string value) => value switch
    {
        "restricted" => JsonSerializer.SerializeToElement(Restricted),
        "standard" => JsonSerializer.SerializeToElement(Standard),
        "limited" => JsonSerializer.SerializeToElement(Limited),
        "null" => JsonSerializer.SerializeToElement<object?>(null),
        "unknown-option" => JsonSerializer.SerializeToElement(123),
        "string" => JsonSerializer.SerializeToElement("100000000"),
        "fraction" => JsonSerializer.SerializeToElement(100000000.5),
        "boolean" => JsonSerializer.SerializeToElement(false),
        "absent" => Absent,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    private static readonly JsonElement? Absent = null;

    private static string SelectOf(string odata) => Regex.Match(odata, @"\$select=([^&]*)").Groups[1].Value;

    private Task<DocumentNarrowingResult> Decide(params DocumentNarrowingRow[] rows) =>
        ExternalDocumentNarrowing.DecideAsync(rows, _api.Query, CancellationToken.None);

    /// <summary>A document row as a surface reads it: own value an explicit null.</summary>
    private static DocumentNarrowingRow Row(Guid? communication = null, Guid? parent = null)
    {
        var id = Guid.NewGuid();
        return ExternalDocumentNarrowing.FromWebApi(id, new Dictionary<string, JsonElement>
        {
            ["sprk_documentid"] = JsonSerializer.SerializeToElement(id.ToString()),
            ["sprk_accesspermission"] = JsonSerializer.SerializeToElement<object?>(null),
            ["_sprk_relatedcommunication_value"] = JsonSerializer.SerializeToElement(communication?.ToString()),
            ["_sprk_parentdocument_value"] = JsonSerializer.SerializeToElement(parent?.ToString()),
        });
    }

    /// <summary>
    /// An in-memory Web API over the three sets the narrowing reads by key: each read answers the seeded rows whose key is in
    /// the <c>$filter</c>, projected through <c>$select</c> over the columns the row was SEEDED with, and is recorded.
    /// </summary>
    private sealed class WebApi
    {
        private readonly Dictionary<string, (string Key, List<Dictionary<string, JsonElement>> Rows)> _sets = new()
        {
            ["sprk_documents"] = ("sprk_documentid", new()),
            ["sprk_communications"] = ("sprk_communicationid", new()),
            ["sprk_communicationthreads"] = ("sprk_communicationthreadid", new()),
        };

        private readonly List<(string Set, string OData)> _reads = new();

        public IReadOnlyList<(string Set, string OData)> Reads { get { lock (_reads) return _reads.ToList(); } }

        public void ClearReads() { lock (_reads) _reads.Clear(); }

        public IReadOnlyList<string> ReadsOf(string set) => Reads.Where(r => r.Set == set).Select(r => r.OData).ToList();

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> Query(string set, string odata, CancellationToken ct)
        {
            lock (_reads) _reads.Add((set, odata));
            var (key, rows) = _sets[set];
            var ids = Regex.Matches(odata, $@"{key} eq ([0-9a-fA-F-]{{36}})").Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var select = SelectOf(odata).Split(',').ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<Dictionary<string, JsonElement>> hit = rows
                .Where(r => ids.Contains(r[key].GetString()!))
                .Select(r => r.Where(kv => select.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))
                .ToList();
            return Task.FromResult(hit);
        }

        public Guid Document(Guid? communication = null, Guid? parent = null)
        {
            var id = Guid.NewGuid();
            _sets["sprk_documents"].Rows.Add(new Dictionary<string, JsonElement>
            {
                ["sprk_documentid"] = JsonSerializer.SerializeToElement(id.ToString()),
                ["sprk_accesspermission"] = JsonSerializer.SerializeToElement<object?>(null),
                ["_sprk_relatedcommunication_value"] = JsonSerializer.SerializeToElement(communication?.ToString()),
                ["_sprk_parentdocument_value"] = JsonSerializer.SerializeToElement(parent?.ToString()),
            });
            return id;
        }

        /// <summary>A communication on its own thread; <paramref name="access"/> <see langword="null"/>: no such column.</summary>
        /// <param name="filingPending">The task 154 retry marker: <c>"null"</c> an explicit null (finished), <c>"absent"</c> no such
        /// column, anything else a marker string (pending).</param>
        public Guid Communication(JsonElement? access, bool internalOnly = false, int threadPrivacy = Open, string filingPending = "null")
        {
            var thread = Guid.NewGuid();
            _sets["sprk_communicationthreads"].Rows.Add(new Dictionary<string, JsonElement>
            {
                ["sprk_communicationthreadid"] = JsonSerializer.SerializeToElement(thread.ToString()),
                ["sprk_privacystate"] = JsonSerializer.SerializeToElement(threadPrivacy),
            });
            var id = Guid.NewGuid();
            var row = new Dictionary<string, JsonElement>
            {
                ["sprk_communicationid"] = JsonSerializer.SerializeToElement(id.ToString()),
                ["sprk_isinternalonly"] = JsonSerializer.SerializeToElement(internalOnly),
                ["_sprk_communicationthread_value"] = JsonSerializer.SerializeToElement(thread.ToString()),
                // Task 154 (R1-2): the retry marker rides in the same read; unset is an explicit null (an ABSENT one hides).
                ["sprk_documentfilingpending"] = JsonSerializer.SerializeToElement<object?>(null),
            };
            if (access is { } value)
                row["sprk_accesspermission"] = value;
            if (filingPending == "absent")
                row.Remove("sprk_documentfilingpending");
            else if (filingPending != "null")
                row["sprk_documentfilingpending"] = JsonSerializer.SerializeToElement(filingPending);
            _sets["sprk_communications"].Rows.Add(row);
            return id;
        }
    }
}
