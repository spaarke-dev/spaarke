using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1, contract 1.12.0: the one judgement of a right's filing date (<see cref="IpFilingDateFact.Judge"/>). Domain-logic tests (ADR-038): rows in,
/// a date and its basis out. The document that uses it is in <see cref="IpFactReadModelTests"/>; the reads are in <c>IpFactSourceFilingDateTests</c>.
/// </summary>
/// <remarks>Scope (one justification line): every case of the stated rule, for the application, a person who can read the PCT application and one who can't.</remarks>
public class IpFilingDateFactTests
{
    private const string Filed = "2025-01-10";
    private const string Later = "2026-07-15";

    private static readonly IpFactFilingType NationalPhase = Type("US-PAT-NS", 659490002);
    private static readonly IpFactFilingType RegionalPhase = Type("EP-PAT-EPCT", 659490004);
    private static readonly IpFactFilingType Pct = Type(IpInternationalFilingDate.PctApplicationCode, 659490001);
    private static readonly IpFactFilingType Provisional = Type("US-PAT-PROV", 659490000);
    private static readonly Guid ParentId = Guid.NewGuid();

    // =====================================================================================
    // 1 and 2. Another route; no stored date
    // =====================================================================================

    [Theory]
    [InlineData(659490000L)] // national: a bypass continuation, a divisional
    [InlineData(659490001L)] // the PCT application itself
    [InlineData(null)]
    public void OnAnotherRoute_TheStoredDateIsGiven_WithoutABasis_WhateverTheParentAndTheEntryDay(long? route)
    {
        foreach (var asApplication in new[] { true, false })
        {
            Judge(Right(Later, entry: Filed), Type("XX", route), Right(Filed), Pct, asApplication).Should().Be(Given(Later));
            Judge(Right(Later) with { ParentId = ParentId }, Type("XX", route), null, null, asApplication).Should().Be(Given(Later), "its parent does not decide anything");
        }

        Judge(Right(Later, entry: Filed), null, Right(Filed), Pct, asApplication: true).Should().Be(Given(Later), "no filing type, no route");
    }

    [Fact]
    public void WithoutAStoredDate_ThereIsNoDateAndNoBasis_AlsoWhenThePctApplicationHasOne()
    {
        foreach (var asApplication in new[] { true, false })
            Judge(Right(null), NationalPhase, Right(Filed), Pct, asApplication).Should().Be(None);
    }

    // =====================================================================================
    // 3. The PCT application is recorded, this reader can read it, and it has a filing date
    // =====================================================================================

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, Filed)] // the entry day itself
    [InlineData(false, Filed)]
    public void EqualToThePctApplication_IsPctRecorded_ForAPersonToo_AlsoOnTheEntryDay(bool asApplication, string? entry)
    {
        foreach (var type in new[] { NationalPhase, RegionalPhase })
            Judge(Right(Filed, entry), type, Right(Filed), Pct, asApplication).Should().Be(Given(Filed, "PCT_RECORDED"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DifferentFromThePctApplication_IsNoDate(bool asApplication)
    {
        foreach (var type in new[] { NationalPhase, RegionalPhase })
        {
            Judge(Right(Later), type, Right(Filed), Pct, asApplication).Should().Be(None);
            Judge(Right("2025-01-09", entry: Later), type, Right(Filed), Pct, asApplication).Should().Be(None, "one day earlier, and before the entry");
        }
    }

    // =====================================================================================
    // 4. The application, and a parent that was not loaded
    // =====================================================================================

    [Fact]
    public void AParentThatWasNotLoaded_IsNoDateForTheApplication_AndTheOwnDateForAPerson()
    {
        var right = Right(Filed, entry: Later) with { ParentId = ParentId };

        Judge(right, NationalPhase, null, null, asApplication: true).Should().Be(None, "not loaded is not 'none recorded'");
        Judge(right, NationalPhase, null, null, asApplication: false).Should().Be(Given(Filed));

        // The parent's row is there and its filing type's is not: whether it is a PCT application is not known.
        var typeless = Right(Filed) with { FilingTypeId = Guid.NewGuid() };
        Judge(right, NationalPhase, typeless, null, asApplication: true).Should().Be(None);
        Judge(right, NationalPhase, typeless, null, asApplication: false).Should().Be(Given(Filed));
    }

    // =====================================================================================
    // 5. No PCT application with a filing date is recorded, as far as this reader knows
    // =====================================================================================

    public static TheoryData<string> NoPctDate => new() { "no parent", "a parent of another type", "a parent without a filing type", "a PCT application without a filing date" };

    [Theory]
    [MemberData(nameof(NoPctDate))]
    public void WithoutARecordedPctFilingDate_TheOwnDateIsGiven_AsEnteredForTheApplicationOnly(string which)
    {
        var (parentId, parent, type) = which switch
        {
            "no parent" => ((Guid?)null, (IpFactRight?)null, (IpFactFilingType?)null),
            "a parent of another type" => (ParentId, Right("2024-01-15"), Provisional),
            "a parent without a filing type" => (ParentId, Right("2024-01-15"), null),
            _ => (ParentId, Right(null), Pct),
        };
        IpFactRight Of(string? entry) => Right(Filed, entry) with { ParentId = parentId };

        foreach (var entry in new[] { null, "2025-01-11", Later })
        {
            Judge(Of(entry), NationalPhase, parent, type, asApplication: true).Should().Be(Given(Filed, "ENTERED"));
            Judge(Of(entry), NationalPhase, parent, type, asApplication: false).Should().Be(Given(Filed), "never a basis for a person");
        }

        foreach (var entry in new[] { Filed, "2025-01-09" })
        {
            foreach (var asApplication in new[] { true, false })
                Judge(Of(entry), RegionalPhase, parent, type, asApplication).Should().Be(None, "the entry day is never the filing date");
        }
    }

    // =====================================================================================
    // Contract 1.12.0: a validation and a unitary patent, by their European patent
    // =====================================================================================

    private static readonly IpFactFilingType[] Parts = [Type("EP-PAT-UP", 659490005), Type("XX-PAT-VAL", 659490006)];

    [Theory]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public void APart_EqualToItsEuropeanPatent_IsParentRecorded_AndDifferentIsNoDate_ForAPersonToo(string parentCode)
    {
        foreach (var type in Parts)
        {
            foreach (var asApplication in new[] { true, false })
            {
                Judge(Right(Filed, entry: Filed), type, Right(Filed), Type(parentCode, 659490003), asApplication)
                    .Should().Be(Given(Filed, "PARENT_RECORDED"), "it is never compared with an entry day");
                Judge(Right(Later), type, Right(Filed), Type(parentCode, 659490003), asApplication).Should().Be(None);
                Judge(Right(null), type, Right(Filed), Type(parentCode, 659490003), asApplication).Should().Be(None);
            }
        }
    }

    [Fact]
    public void APart_WhoseParentWasNotLoaded_IsNoDateForTheApplication_AndTheOwnDateForAPerson()
    {
        foreach (var type in Parts)
        {
            var part = Right(Filed) with { ParentId = ParentId };
            Judge(part, type, null, null, asApplication: true).Should().Be(None);
            Judge(part, type, null, null, asApplication: false).Should().Be(Given(Filed));
        }
    }

    [Theory]
    [InlineData("no parent")]
    [InlineData("a PCT application")]
    [InlineData("another type")]
    [InlineData("a European patent without a filing date")]
    public void APart_WithNoEuropeanFilingDateRecorded_HasItsOwn_AsEnteredForTheApplicationOnly(string which)
    {
        var (parentId, parent, parentType) = which switch
        {
            "no parent" => ((Guid?)null, (IpFactRight?)null, (IpFactFilingType?)null),
            "a PCT application" => (ParentId, Right(Later), Pct),
            "another type" => (ParentId, Right(Later), Provisional),
            _ => (ParentId, Right(null), Type("EP-PAT-APP", 659490003)),
        };

        foreach (var type in Parts)
        {
            foreach (var entry in new[] { null, Filed, "2025-01-09" })
            {
                var part = Right(Filed, entry) with { ParentId = parentId };
                Judge(part, type, parent, parentType, asApplication: true).Should().Be(Given(Filed, "ENTERED"));
                Judge(part, type, parent, parentType, asApplication: false).Should().Be(Given(Filed));
            }
        }
    }

    private static IpFilingDate Judge(IpFactRight right, IpFactFilingType? type, IpFactRight? parent, IpFactFilingType? parentType, bool asApplication) =>
        IpFilingDateFact.Judge(right, type, parent, parentType, asApplication);

    private static readonly IpFilingDate None = new(null, null);

    private static IpFilingDate Given(string date, string? basis = null) => new(DateOnly.Parse(date), basis);

    private static IpFactRight Right(string? filed, string? entry = null) => new()
    {
        Id = Guid.NewGuid(),
        FilingDate = filed is null ? null : DateOnly.Parse(filed),
        NationalPhaseEntryDate = entry is null ? null : DateOnly.Parse(entry),
    };

    private static IpFactFilingType Type(string code, long? route) => new(Guid.NewGuid(), code, route, null, null, null, null);
}
