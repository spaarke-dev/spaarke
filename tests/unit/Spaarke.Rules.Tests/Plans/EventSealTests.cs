using System.Security.Cryptography;
using System.Text;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>Task 405h slice 2: the seal of an engine event is one fixed value for one set of values, and no two different sets share one.</summary>
public class EventSealTests
{
    private const string Golden = "v1:sha256:7cc87e500a4f2c0e56c8e331db11674ca6d1606da86cdc6fd1db6d7d3545514b";

    private static readonly EventSealValues Full = new()
    {
        EventId = Guid.Parse("11111111-1111-4111-8111-1111111111AB"),
        Source = 5,
        IntentKey = "sha256:intent",
        RuleKey = "US-PAT-OA",
        RuleVersion = "3",
        ReleaseId = "2027.Q1",
        ContentHash = "sha256:content",
        EngineRight = Guid.Parse("22222222-2222-4222-8222-222222222222"),
        SourceAction = Guid.Parse("33333333-3333-4333-8333-333333333333"),
        MemberKey = "period:1/due",
        BlockId = "block",
        ClosureGroup = "group",
        TypeCode = "TASK.OA",
        BaseDate = new DateOnly(2027, 1, 9),
        RegardingRight = null,
        OfficeTimeZone = "America/New_York",
    };

    private static readonly EventSealValues Bare = new()
    {
        EventId = Full.EventId,
        Source = null,
        IntentKey = null,
        RuleKey = null,
        RuleVersion = null,
        ReleaseId = null,
        ContentHash = null,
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

    // Written by hand from the brief's canonical form (sorted keys, no spaces), so the field names, their order-independence and the encodings are pinned
    // against the text and not only against the code under test.
    private const string FullCanonical =
        """{"baseDate":"2027-01-09","blockId":"block","closureGroup":"group","contentHash":"sha256:content","engineRight":"22222222-2222-4222-8222-222222222222","id":"11111111-1111-4111-8111-1111111111ab","intentKey":"sha256:intent","memberKey":"period:1/due","officeTimeZone":"America/New_York","regardingRight":null,"releaseId":"2027.Q1","ruleKey":"US-PAT-OA","ruleVersion":"3","scheme":"spaarke.rules.event-seal/1","source":5,"sourceAction":"33333333-3333-4333-8333-333333333333","typeCode":"TASK.OA"}""";

    [Fact(DisplayName = "405h: fixed values give one pinned 74-character seal. Stored seals depend on it: a change here is a new scheme, never an edit of this test")]
    public void TheSealIsAFixedLiteral()
    {
        var seal = EventSeal.Compute(Full);

        Assert.Equal(Golden, seal);
        Assert.Equal(EventSeal.Length, seal.Length);
        Assert.Equal("v1:sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FullCanonical))), seal);
    }

    [Theory(DisplayName = "405h: the seal does not depend on the thread culture")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void TheSealIgnoresTheCulture(string culture) => Assert.Equal(Golden, CultureScope.Run(culture, () => EventSeal.Compute(Full)));

    public static TheoryData<string> Fields => new(Changed.Keys);

    private static readonly Dictionary<string, (EventSealValues Other, EventSealValues OnBare)> Changed = new(StringComparer.Ordinal)
    {
        ["id"] = (Full with { EventId = Guid.NewGuid() }, Bare with { EventId = Guid.NewGuid() }),
        ["source"] = (Full with { Source = 1 }, Bare with { Source = 0 }),
        ["intentKey"] = (Full with { IntentKey = "sha256:Intent" }, Bare with { IntentKey = "x" }),
        ["ruleKey"] = (Full with { RuleKey = "us-pat-oa" }, Bare with { RuleKey = "x" }),
        ["ruleVersion"] = (Full with { RuleVersion = "03" }, Bare with { RuleVersion = "x" }),
        ["releaseId"] = (Full with { ReleaseId = "2027.Q1 " }, Bare with { ReleaseId = "x" }),
        ["contentHash"] = (Full with { ContentHash = "sha256:other" }, Bare with { ContentHash = "x" }),
        ["engineRight"] = (Full with { EngineRight = Guid.NewGuid() }, Bare with { EngineRight = Full.EngineRight }),
        ["sourceAction"] = (Full with { SourceAction = Guid.NewGuid() }, Bare with { SourceAction = Full.EngineRight }),
        ["memberKey"] = (Full with { MemberKey = "period:2/due" }, Bare with { MemberKey = "x" }),
        ["blockId"] = (Full with { BlockId = "Block" }, Bare with { BlockId = "x" }),
        ["closureGroup"] = (Full with { ClosureGroup = null }, Bare with { ClosureGroup = "x" }),
        ["typeCode"] = (Full with { TypeCode = "TASK.OTHER" }, Bare with { TypeCode = "x" }),
        ["baseDate"] = (Full with { BaseDate = new DateOnly(2027, 9, 1) }, Bare with { BaseDate = Full.BaseDate }),
        ["regardingRight"] = (Full with { RegardingRight = Guid.NewGuid() }, Bare with { RegardingRight = Full.EngineRight }),
        ["officeTimeZone"] = (Full with { OfficeTimeZone = "America/new_york" }, Bare with { OfficeTimeZone = "x" }),
    };

    [Theory(DisplayName = "405h: a change of any one sealed value, the id included, gives another seal")]
    [MemberData(nameof(Fields))]
    public void EachValueIsSealed(string field)
    {
        Assert.NotEqual(EventSeal.Compute(Full), EventSeal.Compute(Changed[field].Other));
        Assert.NotEqual(EventSeal.Compute(Bare), EventSeal.Compute(Changed[field].OnBare));
    }

    [Fact(DisplayName = "405h: the same text in one field after another gives another seal each time (a value cannot move to the field beside it)")]
    public void AValueMovedToAnotherField_IsAnotherSeal()
    {
        // Every text field holds "x" in turn, and every id field one id: no two of them, nor the empty row, may agree.
        var seals = Changed.Values.Skip(1).Select(c => EventSeal.Compute(c.OnBare)).Append(EventSeal.Compute(Bare)).ToList();

        Assert.Equal(seals.Count, seals.Distinct(StringComparer.Ordinal).Count());
        Assert.NotEqual(
            EventSeal.Compute(Full with { MemberKey = "a", BlockId = "bc" }),
            EventSeal.Compute(Full with { MemberKey = "ab", BlockId = "c" }));
    }

    [Fact(DisplayName = "405h: an empty text and no value are one seal; a space, or the word null, is a value")]
    public void AnEmptyText_IsNoValue()
    {
        Assert.Equal(EventSeal.Compute(Bare), EventSeal.Compute(Bare with
        {
            IntentKey = "",
            RuleKey = "",
            RuleVersion = "",
            ReleaseId = "",
            ContentHash = "",
            MemberKey = "",
            BlockId = "",
            ClosureGroup = "",
            TypeCode = "",
            OfficeTimeZone = "",
        }));
        Assert.Equal(EventSeal.Compute(Bare), EventSeal.Compute(Bare with { EngineRight = Guid.Empty }));
        Assert.NotEqual(EventSeal.Compute(Bare), EventSeal.Compute(Bare with { BlockId = " " }));
        Assert.NotEqual(EventSeal.Compute(Bare), EventSeal.Compute(Bare with { BlockId = "null" }));
    }

    [Fact(DisplayName = "405h: a text with no UTF-8 form, and an event with no id, are refused rather than sealed")]
    public void WhatHasNoStableForm_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => EventSeal.Compute(Full with { MemberKey = "a\uD800" }));
        Assert.Throws<ArgumentException>(() => EventSeal.Compute(Full with { EventId = Guid.Empty }));
    }
}
