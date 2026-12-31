using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Data;
using Spaarke.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1, fact contract 1.14.0: <c>priorityClaim</c>. Which right answers, by the filing types of the right and of the two above it; and what it answers, by what is
/// stated on it, its claimed priority links and whether its links are all written.
/// </summary>
/// <remarks>Scope (one justification line): the stated contract of one fact, over rows that are already read (ADR-038 domain logic).</remarks>
public class IpPriorityClaimFactTests
{
    private const long Claimed = 100000000;
    private const long None = 100000001;
    private const long NotAnOption = 100000007;

    private const string Validation = "XX-PAT-VAL";
    private const string Unitary = "EP-PAT-UP";
    private const string EuroPct = "EP-PAT-EPCT";
    private const string European = "EP-PAT-APP";
    private const string Divisional = "EP-PAT-DIV";
    private const string Pct = "WO-PAT-PCT";
    private const string NationalPhase = "US-PAT-NS";
    private const string National = "US-PAT";

    /// <summary>The filing types and their routes, as the reference data has them.</summary>
    private static readonly IReadOnlyDictionary<string, long> Routes = new Dictionary<string, long>
    {
        [National] = 659490000,
        [Pct] = 659490001,
        [NationalPhase] = 659490002,
        [European] = 659490003,
        [Divisional] = 659490003,
        [EuroPct] = 659490004,
        [Unitary] = 659490005,
        [Validation] = 659490006,
    };

    private static readonly string[] LinkTypes = ["PRIORITY", "US_PROVISIONAL_BENEFIT", "CONTINUATION", "CONTINUATION_IN_PART", "DIVISIONAL"];

    /// <summary>The right itself, its parent and the one above that, and a right elsewhere.</summary>
    private static readonly Guid[] Chain = [Id(1), Id(2), Id(3), Id(4)];
    private static readonly Guid Elsewhere = Id(9);

    /// <summary>A chain in which the right, its parent, and the right above that answers.</summary>
    private static readonly string[][] AnsweredAt = [[National], [NationalPhase, Pct], [Validation, EuroPct, Pct]];

    // ── What the right answers ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false, false, null, false)]
    [InlineData(null, false, true, null, true)]
    [InlineData(null, true, false, "CLAIMED", false)]
    [InlineData(null, true, true, "CLAIMED", false)]
    [InlineData(Claimed, false, false, "CLAIMED", false)]
    [InlineData(Claimed, false, true, "CLAIMED", false)]
    [InlineData(Claimed, true, false, "CLAIMED", false)]
    [InlineData(Claimed, true, true, "CLAIMED", false)]
    [InlineData(None, false, false, "NONE", false)]
    [InlineData(None, false, true, "NONE", false)]
    [InlineData(None, true, false, null, false)]
    [InlineData(None, true, true, null, false)]
    [InlineData(NotAnOption, false, false, null, true)]
    [InlineData(NotAnOption, false, true, null, true)]
    [InlineData(NotAnOption, true, false, null, true)]
    [InlineData(NotAnOption, true, true, null, true)]
    public void TheStatedValue_TheClaimedLink_AndLinksThatAreNotAllWritten_GiveTheAnswer(long? stated, bool link, bool pending, string? code, bool named)
    {
        for (var level = 0; level < AnsweredAt.Length; level++)
        {
            var document = Build(AnsweredAt[level], stated: [(level, stated)], links: link ? [Link(Chain[level], Elsewhere)] : [], pending: pending ? level : null);

            Answer(document).Should().Be((code, named), $"the right {level} above answers");
        }
    }

    [Theory]
    [InlineData("US_PROVISIONAL_BENEFIT", true, true)]
    [InlineData("PRIORITY", true, true)]
    [InlineData("PRIORITY", false, false)]
    [InlineData("US_PROVISIONAL_BENEFIT", false, false)]
    [InlineData("CONTINUATION", true, false)]
    [InlineData("CONTINUATION_IN_PART", true, false)]
    [InlineData("DIVISIONAL", true, false)]
    [InlineData(null, true, false)]
    public void OnlyAClaimedPriorityOrProvisionalBenefitLink_Counts(string? type, bool claimed, bool counts)
    {
        for (var level = 0; level < AnsweredAt.Length; level++)
        {
            foreach (var to in new Guid?[] { Elsewhere, null })
            {
                var link = Link(Chain[level], to, type, claimed);

                Answer(Build(AnsweredAt[level], links: [link])).Should().Be((counts ? "CLAIMED" : null, false), $"the right {level} above answers");
                Answer(Build(AnsweredAt[level], stated: [(level, None)], links: [link])).Should().Be((counts ? null : "NONE", false));
            }
        }
    }

    [Fact]
    public void ALinkIntoTheRight_AndALinkOfAnotherRight_DoNotCount()
    {
        for (var level = 0; level < AnsweredAt.Length; level++)
        {
            var into = Link(Elsewhere, Chain[level]);
            var ofTheOthers = Chain.Where(id => id != Chain[level]).Select(id => Link(id, Elsewhere));

            Answer(Build(AnsweredAt[level], links: [into, .. ofTheOthers])).Should().Be((null, false));
        }
    }

    [Fact]
    public void LinksThatAreNotAllWritten_AreThoseOfTheRightThatAnswers()
    {
        foreach (var level in new[] { 1, 2 })
        {
            Answer(Build(AnsweredAt[level], pending: 0)).Should().Be((null, false), "the document's right waits for its links, and the one that answers does not");
            Answer(Build(AnsweredAt[level], pending: level)).Should().Be((null, true));
        }
    }

    // ── Which right answers ─────────────────────────────────────────────────────────────────────

    public static TheoryData<string[], int> Answering() => new()
    {
        { [National], 0 },
        { [National, NationalPhase, Pct], 0 },
        { [Pct], 0 },
        { [European], 0 },
        { [Divisional, European], 0 },
        { [Divisional, EuroPct, Pct], 0 },
        { [NationalPhase, Pct], 1 },
        { [EuroPct, Pct], 1 },
        { [Validation, European], 1 },
        { [Unitary, European], 1 },
        { [Unitary, Divisional, EuroPct, Pct], 1 },
        { [Validation, EuroPct, Pct], 2 },
        { [Unitary, EuroPct, Pct], 2 },
    };

    [Theory]
    [MemberData(nameof(Answering))]
    public void OneRightAnswers_ByTheFilingTypes(string[] types, int level)
    {
        // Every other right states a claim and has a claimed link.
        var others = Enumerable.Range(0, types.Length).Where(n => n != level).ToList();
        var document = Build(types, stated: [.. others.Select(n => (n, (long?)Claimed)), (level, None)], links: [.. others.Select(n => Link(Chain[n], Elsewhere))]);

        Answer(document).Should().Be(("NONE", false));
    }

    /// <summary>The filing types from the right upwards, and how many of these rights were read.</summary>
    public static TheoryData<string[], int> NotAnswering() => new()
    {
        { [NationalPhase], 1 },
        { [NationalPhase, National], 2 },
        { [NationalPhase, European], 2 },
        { [NationalPhase, NationalPhase, Pct], 3 },
        { [EuroPct], 1 },
        { [Validation], 1 },
        { [Validation, Pct], 2 },
        { [Validation, National], 2 },
        { [Validation, Validation, European], 3 },
        { [Validation, EuroPct], 2 },
        { [Unitary, EuroPct, European], 3 },
        { [NationalPhase, Pct], 1 },
        { [Validation, European], 1 },
        { [Validation, EuroPct, Pct], 2 },
    };

    [Theory]
    [MemberData(nameof(NotAnswering))]
    public void ARightOnTheWayThatIsMissing_OfAnotherType_OrNotRead_GivesNoAnswer_AndNoOtherRightAnswersInstead(string[] types, int read)
    {
        foreach (var stated in new long?[] { Claimed, None, NotAnOption, null })
        {
            var document = Build(types, stated: [.. types.Select((_, n) => (n, stated))], links: [.. types.Select((_, n) => Link(Chain[n], Elsewhere))], pending: 0, read: read);

            Answer(document).Should().Be((null, false));
        }
    }

    // ── The document ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheObjectIsAlwaysThere_AndOnlyItsCodeIsNull(bool asApplication)
    {
        foreach (var (types, stated) in new[] { ([National], Claimed), ([National], null), ([National], NotAnOption), (new[] { NationalPhase }, (long?)null) })
        {
            var document = Build(types, stated: [(0, stated)], asApplication: asApplication);

            document["priorityClaim"].Should().BeOfType<JsonObject>().Which.Select(p => p.Key).Should().Equal("code");
            var facts = IpFactDocument.Read(JsonSerializer.SerializeToElement(document)).Facts;
            facts.TryGet("asset.priorityClaim.code", out var value).Should().BeTrue();
            (value!.Kind == FactKind.Null).Should().Be(stated != Claimed);
            facts.TryGet("asset.priorityClaim", out _).Should().BeFalse("the engine reads the code, never the object as a null");
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private static (string? Code, bool Named) Answer(JsonObject document) =>
        (document["priorityClaim"]!["code"]?.GetValue<string>(), document["unavailableFacts"]?.AsArray().Any(f => f!.GetValue<string>() == "priorityClaim") ?? false);

    private static IpFactLink Link(Guid from, Guid? to, string? type = "PRIORITY", bool claimed = true) =>
        new(Guid.NewGuid(), from, to, type is null ? null : TypeId(type), claimed, null, null, null);

    /// <summary>The document of a right whose filing type is the first of <paramref name="types"/>, under rights of the others, each the parent of the one before it.</summary>
    /// <param name="types">The filing types from the right upwards.</param>
    /// <param name="stated">What is stated on a right, by its place in the chain.</param>
    /// <param name="links">Every link there is. The world gets those a reader reads.</param>
    /// <param name="pending">The place of the right whose links are not all written.</param>
    /// <param name="read">How many rights of the chain were read.</param>
    /// <param name="asApplication">Whether the application reads.</param>
    private static JsonObject Build(
        string[] types, (int Level, long? Value)[]? stated = null, IpFactLink[]? links = null, int? pending = null, int? read = null, bool asApplication = true)
    {
        var rights = types.Select((type, n) => new IpFactRight
        {
            Id = Chain[n],
            ParentId = n + 1 < types.Length ? Chain[n + 1] : null,
            FilingTypeId = TypeId(type),
            PriorityClaim = (stated ?? []).Where(s => s.Level == n).Select(s => s.Value).SingleOrDefault(),
        }).Take(read ?? types.Length).ToDictionary(r => r.Id);
        var filingTypes = types.Distinct().ToDictionary(TypeId, type => new IpFactFilingType(TypeId(type), type, Routes[type], null, null, null, null));
        var linkTypes = LinkTypes.ToDictionary(TypeId, type => new IpFactLinkType(TypeId(type), type, false, false, false, false, null));
        var owners = rights.Keys.Take(2).ToList();
        var answering = IpFactAssembly.PriorityClaimRight(rights[Chain[0]], rights, filingTypes);
        return IpFactReadModel.Build(new IpFactWorld
        {
            Subject = rights[Chain[0]],
            ReadAsApplication = asApplication,
            Rights = rights,
            FilingTypes = filingTypes,
            LinkTypes = linkTypes,
            Links = (links ?? []).Where(l => (l.FromRightId is { } from && owners.Contains(from)) || l.ToRightId == Chain[0]).ToList(),
            PriorityClaimLinks = answering is { } id && !owners.Contains(id) ? IpFactAssembly.PriorityClaimLinks(id, links ?? [], linkTypes) : [],
            LinksPending = pending == 0,
            PriorityClaimLinksPending = pending is > 0,
            RenewalHistories = owners.ToDictionary(o => o, o => IpRenewalSamples.Judge(new List<IpFactRenewal>(), o, IpRenewalSamples.Me)),
            Reinstatements = owners.ToDictionary(o => o, IpLastingReinstatement (_) => new IpLastingReinstatement.None()),
        }, Instant.FromUtc(2026, 12, 31, 9, 0));
    }

    private static Guid Id(int number) => Guid.Parse($"a0650000-0000-4000-8000-{number:D12}");

    private static Guid TypeId(string code) => Id(100 + (Routes.ContainsKey(code) ? Routes.Keys.ToList().IndexOf(code) : 50 + Array.IndexOf(LinkTypes, code)));
}
