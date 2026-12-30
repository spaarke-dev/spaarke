using System.Globalization;
using FluentAssertions;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The decision lists and the accepted rows (task 034): which rows the load takes, in which form, and the hash that changes with them.
/// </summary>
public class AcceptedRowsTests
{
    private static readonly Guid Record = Guid.Parse("03400000-0000-4000-8000-0000000000d1");

    private static Task<MappedRowsFixture> FiveRowsAsync() =>
        WithAsync(2, Row("a"), Row("b"), Row("c", ("sprk_client", "k1")), Row("d"), Row("e"));

    private static async Task RefusedAsync(Func<Task> act) =>
        (await act.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_DECISIONS_INVALID");

    private static void Refused(Func<RowDecision> make) =>
        make.Should().Throw<StageRefusedException>().Which.Code.Should().Be("ONBOARDING_DECISIONS_INVALID");

    // ---- which rows ----

    [Fact]
    public async Task RejectedDroppedAndSkippedRows_AreLeftOut_AndTheOthersComeInOrder()
    {
        var fixture = await FiveRowsAsync();

        var rows = await fixture.AcceptedAsync(RowDecision.Skip(At(2, 1), Record, "7"), RowDecision.Reject(At(0, 1)), RowDecision.Drop(At(1, 2)));

        rows.Select(row => (row.SourceId, row.Position)).Should().Equal(("b", At(0, 2)), ("c", At(1, 1)));
        rows.Should().OnlyContain(row => row.RecordId == null && row.RowVersion == null);
    }

    [Fact]
    public async Task AMatchedRow_NamesItsRecord_AndARepointedOneTheOtherParent()
    {
        var fixture = await FiveRowsAsync();

        var rows = await fixture.AcceptedAsync(
            RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2"), RowDecision.Match(At(1, 1), Record, "7", RecordTie.SourceKey), RowDecision.Match(At(0, 1), Record, "8", RecordTie.SourceKey));

        rows.Should().HaveCount(5);
        (rows[0].RecordId, rows[0].RowVersion, rows[0].Tie, rows[0].Rule).Should().Be((Record, "8", RecordTie.SourceKey, null));
        (rows[2].RecordId, rows[2].RowVersion, rows[2].Values["sprk_client"], rows[2].SourceId).Should().Be((Record, "7", "k2", "c"));
        rows[1].RecordId.Should().BeNull();
    }

    [Theory]
    [InlineData(RecordTie.SourceKey, null, "sourceKey")]
    [InlineData(RecordTie.AnotherBatch, null, "anotherBatch")]
    [InlineData(RecordTie.Update, "by_name", "key")]
    public async Task AMatch_KeepsItsKindAndItsRule_InTheListAndOnTheRow(RecordTie tie, string? rule, string kind)
    {
        var fixture = await FiveRowsAsync();
        var match = RowDecision.Match(At(0, 1), Record, "7", tie, rule);

        var list = await fixture.DecideAsync(match);
        var rows = await fixture.AcceptedAsync(match);

        var line = await fixture.Staging.ReadRowsAsync(Batch, StagingArea.Mapped, list.StagedTable).SingleAsync();
        (line["kind"], line.GetValueOrDefault("rule")).Should().Be((kind, rule));
        (rows[0].Tie, rows[0].Rule, rows[1].Tie).Should().Be((tie, rule, null));
    }

    [Fact]
    public async Task ARepointThatNamesTheParentsColumn_GivesItToTheRow_AndAnotherGivesNone()
    {
        var fixture = await FiveRowsAsync();

        var named = await fixture.AcceptedAsync(RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2", "sprk_sourceid"));
        var plain = await fixture.AcceptedAsync(RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2"));

        (named[2].Values["sprk_client"], named[2].Values["$parentby.sprk_client"]).Should().Be(("k2", "sprk_sourceid"));
        plain[2].Values.Should().NotContainKey("$parentby.sprk_client");
    }

    [Fact]
    public async Task ARowWithoutAColumn_HasNoSuchMember_AndKeepsTheRecordItIsMatchedTo()
    {
        var fixture = await WithAsync(2, Row("a"), Row("b"), Row("c", ("sprk_client", "k1"), ("sprk_person", "p1")));
        RowDecision[] decisions =
            [RowDecision.Without(At(1, 1), "sprk_person", "p1"), RowDecision.Match(At(1, 1), Record, "7", RecordTie.SourceKey), RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2")];

        var rows = await fixture.AcceptedAsync(decisions);

        rows[2].Values.Should().NotContainKey("sprk_person", "a blank would be another thing than nothing");
        (rows[2].RecordId, rows[2].Values["sprk_client"]).Should().Be((Record, "k2"));
        var line = await fixture.Staging.ReadRowsAsync(Batch, StagingArea.Mapped, (await fixture.DecideAsync(decisions)).StagedTable).LastAsync();
        ((string)line["action"]!, line["column"], line["from"], line.ContainsKey("to")).Should().Be(("without", "sprk_person", "p1", false));
    }

    [Fact]
    public async Task ARowWithoutTwoColumns_HasNeither()
    {
        var fixture = await WithAsync(2, Row("a", ("sprk_client", "k1"), ("sprk_person", "p1")));

        var rows = await fixture.AcceptedAsync(RowDecision.Without(At(0, 1), "sprk_person", "p1"), RowDecision.Without(At(0, 1), "sprk_client", "k1"));

        rows.Should().ContainSingle().Which.Values.Keys.Should().NotContain(["sprk_client", "sprk_person"]);
    }

    [Theory]
    [InlineData("sprk_client", "k9")]
    [InlineData("sprk_other", "k1")]
    public async Task AColumnLeftOutWithAValueTheRowDoesNotHold_IsRefused(string column, string from)
    {
        var fixture = await FiveRowsAsync();

        await RefusedAsync(() => fixture.HashAsync(RowDecision.Without(At(1, 1), column, from)));
    }

    [Fact]
    public async Task AColumnThatIsLeftOutAndRepointed_IsRefused()
    {
        var fixture = await FiveRowsAsync();

        await RefusedAsync(() => fixture.HashAsync(RowDecision.Without(At(1, 1), "sprk_client", "k1"), RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2")));
    }

    [Fact]
    public async Task WithoutADecision_EveryRowIsAccepted()
    {
        var fixture = await FiveRowsAsync();
        var list = await fixture.DecideAsync();
        var given = new List<string?>();

        var content = await fixture.Accepted.HashAsync(Batch, fixture.Summary, list, row => given.Add(row.SourceId), CancellationToken.None);

        given.Should().Equal("a", "b", "c", "d", "e");
        content.Rows.Should().Be(5);
        content.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public async Task ARowWithoutASourceId_IsAcceptedWithoutOne()
    {
        var fixture = await WithAsync(2, Row(null));

        (await fixture.AcceptedAsync()).Should().ContainSingle().Which.SourceId.Should().BeNull();
    }

    [Fact]
    public async Task MappedRowsThatAreNotWhole_AreRefused()
    {
        var fixture = await FiveRowsAsync();
        fixture.State(3, 6);

        var act = () => fixture.HashAsync();

        (await act.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }

    // ---- decisions that fit no row, or each other ----

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    public async Task ADecisionAboutARowThatIsNotThere_IsRefused(int part, long row)
    {
        var fixture = await FiveRowsAsync();

        await RefusedAsync(() => fixture.HashAsync(RowDecision.Reject(At(part, row))));
        await RefusedAsync(() => fixture.HashAsync(RowDecision.Reject(At(0, 1)), RowDecision.Reject(At(part, row))));
    }

    [Fact]
    public async Task ADecisionAboutARowThatIsNotThere_ShowsWhereTheRowWouldStand()
    {
        var fixture = await FiveRowsAsync();
        var list = await fixture.DecideAsync(RowDecision.Reject(At(0, 3)));
        var given = new List<string?>();

        await RefusedAsync(() => fixture.Accepted.HashAsync(Batch, fixture.Summary, list, row => given.Add(row.SourceId), CancellationToken.None));

        given.Should().Equal("a", "b");
    }

    [Fact]
    public async Task ADecisionAboutATableWithoutRows_IsRefused()
    {
        var fixture = await WithAsync(2);

        await RefusedAsync(() => fixture.HashAsync(RowDecision.Reject(At(0, 1))));
    }

    [Theory]
    [InlineData("sprk_client", "K1")]
    [InlineData("sprk_other", "k1")]
    public async Task ARepointOfAValueTheRowDoesNotHold_IsRefused(string column, string from)
    {
        var fixture = await FiveRowsAsync();

        await RefusedAsync(() => fixture.HashAsync(RowDecision.Repoint(At(1, 1), column, from, "k2")));
    }

    public static TheoryData<string> Contradictions() => new() { "reject and drop", "drop and skip", "skip and match", "reject and match", "reject and repoint", "reject and without", "two records", "two parents" };

    [Theory]
    [MemberData(nameof(Contradictions))]
    public async Task TwoDecisionsThatContradictEachOther_AreRefused_InEitherOrder(string what)
    {
        var fixture = await FiveRowsAsync();
        var at = At(1, 1);
        RowDecision[] pair = what switch
        {
            "reject and drop" => [RowDecision.Reject(at), RowDecision.Drop(at)],
            "drop and skip" => [RowDecision.Drop(at), RowDecision.Skip(at, Record, "7")],
            "skip and match" => [RowDecision.Skip(at, Record, "7"), RowDecision.Match(at, Record, "7", RecordTie.SourceKey)],
            "reject and match" => [RowDecision.Reject(at), RowDecision.Match(at, Record, "7", RecordTie.SourceKey)],
            "reject and repoint" => [RowDecision.Reject(at), RowDecision.Repoint(at, "sprk_client", "k1", "k2")],
            "reject and without" => [RowDecision.Reject(at), RowDecision.Without(at, "sprk_client", "k1")],
            "two records" => [RowDecision.Match(at, Record, "7", RecordTie.SourceKey), RowDecision.Match(at, Batch, "7", RecordTie.SourceKey)],
            _ => [RowDecision.Repoint(at, "sprk_client", "k1", "k2"), RowDecision.Repoint(at, "sprk_client", "k1", "k3")],
        };

        await RefusedAsync(() => fixture.DecideAsync(pair));
        await RefusedAsync(() => fixture.DecideAsync(pair[1], pair[0]));
        fixture.Staging.Names.Should().NotContain(name => name.Contains("/mapped/d"));
    }

    [Fact]
    public void ADecisionThatIsNotWhole_CannotBeMade()
    {
        Refused(() => RowDecision.Reject(At(0, 0)));
        Refused(() => RowDecision.Drop(At(-1, 1)));
        Refused(() => RowDecision.Skip(At(0, 1), Guid.Empty, "7"));
        Refused(() => RowDecision.Match(At(0, 1), Record, "", RecordTie.SourceKey));
        Refused(() => RowDecision.Match(At(0, 1), Record, "7", RecordTie.Skip, "by_name"));
        Refused(() => RowDecision.Match(At(0, 1), Record, "7", RecordTie.Update));
        Refused(() => RowDecision.Match(At(0, 1), Record, "7", RecordTie.Update, ""));
        Refused(() => RowDecision.Match(At(0, 1), Record, "7", RecordTie.SourceKey, "by_name"));
        Refused(() => RowDecision.Without(At(0, 1), "sprk_client", ""));
        Refused(() => RowDecision.Without(At(0, 1), "$entity", "k1"));
        Refused(() => RowDecision.Repoint(At(0, 1), "sprk_client", "k1", "k2", ""));
        Refused(() => RowDecision.Repoint(At(0, 1), "sprk_client", "k1", ""));
        Refused(() => RowDecision.Repoint(At(0, 1), "", "k1", "k2"));
        Refused(() => RowDecision.Repoint(At(0, 1), "$entity", "k1", "k2"));
    }

    [Fact]
    public async Task ADefaultDecision_IsRefused() => await RefusedAsync(async () => await (await FiveRowsAsync()).DecideAsync(default(RowDecision)));

    // ---- the stored list ----

    [Fact]
    public async Task TheSameDecisions_InAnyOrderAndGivenTwice_AreTheSameList()
    {
        var fixture = await FiveRowsAsync();
        RowDecision[] decisions =
        [
            RowDecision.Reject(At(0, 2)), RowDecision.Match(At(1, 1), Record, "7", RecordTie.SourceKey), RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2"), RowDecision.Drop(At(0, 1)),
        ];

        var first = await fixture.DecideAsync(decisions);
        var bytes = fixture.Staging.Stored(StagingPaths.RowPart(Batch, StagingArea.Mapped, first.StagedTable, 0));
        var second = await fixture.DecideAsync([.. decisions.Reverse(), decisions[0]]);

        second.Should().Be(first);
        first.StagedTable.Should().Be($"d{first.Sha256[..32]}_sprk_matter");
        fixture.Staging.Stored(StagingPaths.RowPart(Batch, StagingArea.Mapped, first.StagedTable, 0)).Should().Equal(bytes!);
        (await fixture.Staging.ReadRowsAsync(Batch, StagingArea.Mapped, first.StagedTable).ToListAsync()).Select(row => ((long)row["part"]!, (long)row["row"]!, (string)row["action"]!))
            .Should().Equal((0, 1, "drop"), (0, 2, "reject"), (1, 1, "match"), (1, 1, "repoint"));
        (await fixture.DecideAsync(decisions[1..])).Should().NotBe(first);
    }

    [Fact]
    public async Task AStoredListThatIsNotTheStatedOne_IsRefused_BeforeTheFirstRow()
    {
        var fixture = await FiveRowsAsync();
        var list = await fixture.DecideAsync(RowDecision.Reject(At(2, 1)));
        var other = await fixture.DecideAsync(RowDecision.Reject(At(1, 1)));
        fixture.Staging.Plant(
            StagingPaths.RowPart(Batch, StagingArea.Mapped, list.StagedTable, 0),
            fixture.Staging.Stored(StagingPaths.RowPart(Batch, StagingArea.Mapped, other.StagedTable, 0))!);
        var given = 0;

        await RefusedAsync(() => fixture.Accepted.HashAsync(Batch, fixture.Summary, list, _ => given++, CancellationToken.None));
        await RefusedAsync(() => fixture.Accepted.HashAsync(Batch, fixture.Summary, new StagedDecisionList(Table, Hash), _ => given++, CancellationToken.None));

        given.Should().Be(0);
    }

    [Theory]
    [InlineData("""{"part":0,"row":1}""")]
    [InlineData("""{"part":0,"row":1,"action":"Reject"}""")]
    [InlineData("""{"part":0,"row":"1","action":"reject"}""")]
    [InlineData("""{"part":4294967296,"row":1,"action":"reject"}""")]
    [InlineData("""{"part":0,"row":1,"action":"skip"}""")]
    [InlineData("""{"part":0,"row":1,"action":"match","recordId":"03400000-0000-4000-8000-0000000000b1","rowVersion":"7"}""")]
    [InlineData("""{"part":0,"row":1,"action":"match","recordId":"03400000-0000-4000-8000-0000000000b1","rowVersion":"7","kind":"skip"}""")]
    [InlineData("""{"part":0,"row":1,"action":"match","recordId":"03400000-0000-4000-8000-0000000000b1","rowVersion":"7","kind":"key"}""")]
    [InlineData("""{"part":0,"row":1,"action":"reject","kind":"sourceKey"}""")]
    public async Task AStoredLineThatIsNoDecision_IsRefused(string line)
    {
        var fixture = await FiveRowsAsync();
        fixture.Staging.Plant(StagingPaths.RowPart(Batch, StagingArea.Mapped, StagingPaths.DecisionTable(Hash, Table), 0), System.Text.Encoding.UTF8.GetBytes(line));

        await RefusedAsync(() => fixture.Accepted.HashAsync(Batch, fixture.Summary, new StagedDecisionList(Table, Hash), null, CancellationToken.None));
    }

    // ---- the content hash ----

    [Fact]
    public async Task TheSameRows_HaveTheSameHash_WhateverTheCultureTheOrderOfMembersAndTheParts()
    {
        var before = CultureInfo.CurrentCulture;
        var first = await (await WithAsync(1, Row("a", ("x", 1.5m), ("y", -2L)), Row("b"))).HashAsync();
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE") { NumberFormat = { NegativeSign = "~" } };
            var turned = new Dictionary<string, object?> { ["y"] = -2L, ["sprk_sourceid"] = "a", ["$row"] = 1L, ["x"] = 1.5m, ["$entity"] = "matters" };

            (await (await WithAsync(5, turned, Row("b"))).HashAsync()).Should().Be(first);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    public static TheoryData<string> Changes() =>
        new() { "value", "value null", "value absent", "type", "reserved member", "member name", "added", "removed", "moved", "source id", "matched", "other record", "other row version", "other kind", "other rule", "repointed", "repointed by", "without" };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AChangeOfTheAcceptedRows_ChangesTheHash(string what)
    {
        Dictionary<string, object?>[] Rows() => [Row("a", ("x", "1")), Row("b"), Row("c", ("sprk_client", "k1")), Row("d")];
        RowDecision[] decisions = [RowDecision.Match(At(0, 2), Record, "7", RecordTie.SourceKey), RowDecision.Reject(At(1, 2))];
        var before = await (await WithAsync(2, Rows())).HashAsync(decisions);
        var rows = Rows();
        switch (what)
        {
            case "value": rows[0]["x"] = "2"; break;
            case "value null": rows[0]["x"] = null; break;
            case "value absent": rows[0].Remove("x"); break;
            case "type": rows[0]["x"] = 1L; break;
            case "reserved member": rows[0]["$row"] = 2L; break;
            case "member name": rows[0].Remove("x"); rows[0]["y"] = "1"; break;
            case "added": rows = [.. rows, Row("e")]; break;
            case "removed": decisions = [.. decisions, RowDecision.Reject(At(0, 1))]; break;
            case "moved": (rows[0], rows[2]) = (rows[2], rows[0]); break;
            case "source id": rows[0]["sprk_sourceid"] = "a2"; break;
            case "matched": decisions = [decisions[1]]; break;
            case "other record": decisions[0] = RowDecision.Match(At(0, 2), Batch, "7", RecordTie.SourceKey); break;
            case "other row version": decisions[0] = RowDecision.Match(At(0, 2), Record, "8", RecordTie.SourceKey); break;
            case "other kind": decisions[0] = RowDecision.Match(At(0, 2), Record, "7", RecordTie.AnotherBatch); break;
            case "other rule":
                before = await (await WithAsync(2, Rows())).HashAsync(RowDecision.Match(At(0, 2), Record, "7", RecordTie.Update, "by_name"), decisions[1]);
                decisions[0] = RowDecision.Match(At(0, 2), Record, "7", RecordTie.Update, "by_mail");
                break;
            case "without": decisions = [.. decisions, RowDecision.Without(At(1, 1), "sprk_client", "k1")]; break;
            case "repointed by":
                before = await (await WithAsync(2, Rows())).HashAsync([.. decisions, RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2")]);
                decisions = [.. decisions, RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2", "sprk_sourceid")];
                break;
            default: decisions = [.. decisions, RowDecision.Repoint(At(1, 1), "sprk_client", "k1", "k2")]; break;
        }

        var after = await (await WithAsync(2, rows)).HashAsync(decisions);

        after.Sha256.Should().NotBe(before.Sha256);
    }

    [Fact]
    public async Task AChangeOfARejectedRow_DoesNotChangeTheHash()
    {
        var before = await (await WithAsync(2, Row("a"), Row("b", ("x", "1")), Row("c"))).HashAsync(RowDecision.Reject(At(0, 2)));

        var after = await (await WithAsync(2, Row("a"), Row("b", ("x", "2")), Row("c"))).HashAsync(RowDecision.Reject(At(0, 2)));

        after.Should().Be(before);
    }

    [Fact]
    public async Task TextsThatOnlyJoinToTheSame_HaveOtherHashes()
    {
        var first = await (await WithAsync(2, Row("a", ("x", "sy")))).HashAsync(); // "s" is also the mark of a text

        (await (await WithAsync(2, Row("a", ("xs", "y")))).HashAsync()).Should().NotBe(first);
    }

    public static TheoryData<object?> Values() =>
        new() { null, "", "caf\u00e9 \uFFFD\n", true, false, 5, (byte)5, long.MinValue, 5m, 5.0m, 5.10m, -0.0m, 0.0000001m, 79228162514264337593543950335m, 0.1d, 0.1f, 5d, -0d, 1e20, 1e300, 1e-40, 0.30000000000000004 };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task AValue_HasTheSameHash_BeforeAndAfterStaging(object? value)
    {
        using var hasher = new AcceptedRowsHasher();
        hasher.Add(new AcceptedRow(At(0, 1), "a", null, null, Row("a", ("x", value))));

        var staged = await (await WithAsync(2, Row("a", ("x", value)))).HashAsync();

        staged.Should().Be(hasher.Finish());
    }

    [Fact]
    public void AValueStagingDoesNotTake_IsRefused_WithoutTheValue()
    {
        using var hasher = new AcceptedRowsHasher();
        foreach (var value in new object[] { Guid.Parse("03400000-0000-4000-8000-00000000abcd"), double.NaN, "Zq9\uD83D" })
        {
            var act = () => hasher.Add(new AcceptedRow(At(0, 1), "a", null, null, Row("a", ("x", value))));

            act.Should().Throw<ArgumentException>().Which.Message.Should().NotContain("abcd").And.NotContain("Zq9");
        }
    }
}
