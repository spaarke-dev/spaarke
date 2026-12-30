using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>D-ON-30: a firm whose main contact is refused, missing or more than one loads without that contact, and the report says so.</summary>
public class OptionalParentTests
{
    private const string Main = "sprk_primarycontact1";
    private const string Second = "sprk_primarycontact2";
    private const string Billing = "sprk_billingcontact";
    private const string End = "The row is loaded without it.";

    private static RowFinding Refuse(string table, int row) => new(table, new StagedRowPosition(0, row), "x", RowFindingSeverity.Rejected, "sample-code", "Sample reason.");

    private static Dictionary<string, object?> Firm(string id, string? main, params (string Column, object? Value)[] more) => Row("clients", id, [(Main, main), .. more]);

    private static ParentScene Scene()
    {
        var scene = new ParentScene { RowsPerPart = 9 };
        scene.MoreRelationships.Add(Parent("clients", Second, "people"));
        return scene;
    }

    [Fact]
    public async Task AMissingMainContact_IsLeftOut_AndTheFirmAndItsMattersStay()
    {
        var scene = await Scene()
            .With(Clients, Firm("f1", "gone"), Firm("f2", "p1"), Firm("f3", null))
            .With(People, Row("people", "p1"))
            .With(Matters, Row("matters", "m1", ("sprk_assignedlawfirm1", "f1")))
            .CheckAsync();

        scene.Rejected.Should().BeEmpty();
        scene.Without.Should().Equal($"{Clients}:1:{Main}:gone");
        scene.Lines.Should().Equal($"{Clients} 0 1 f1 referential warned ONBOARDING_PARENT_MISSING {Main}: neither the batch nor Dataverse has this {People}. {End}");
        scene.Findings.Sections["referential"].ToJsonString().Should().Be(
            """{"tables":{"sprk_organization":{"rows":3,"rejected":0,"findings":[]}"""
            + ""","sprk_matter":{"rows":1,"rejected":0,"findings":[]}},"rejectedParents":{"tables":{}},"loadedWithout":{"tables":{"sprk_organization":{"sprk_primarycontact1":{"rows":1,"withoutIt":"E-mails to the organization go to main contact 2. Without both, reminders have no address to fall back on."}}}}}""");
        scene.Findings.Warned(Clients).Should().Be(1);
    }

    [Fact]
    public async Task ARefusedMainContact_IsLeftOut_AndTheFirmAndItsMattersStay()
    {
        var scene = Scene()
            .With(Clients, Firm("f1", "p1", (Second, "p2")), Firm("f2", "p2"))
            .With(People, Row("people", "p1"), Row("people", "p2"))
            .With(Matters, Row("matters", "m1", ("sprk_assignedlawfirm1", "f1")));
        scene.AllOrNothing.Add(Clients);
        scene.Later.Add(Refuse(People, 1));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{People}:1");
        scene.Without.Should().Equal($"{Clients}:1:{Main}:p1");
        scene.Lines.Should().Contain($"{Clients} 0 1 f1 referential warned ONBOARDING_PARENT_REJECTED {Main}: the parent p1 is rejected. {End}").And.HaveCount(2);
        scene.Findings.Sections["referential"]["rejectedParents"]!.ToJsonString().Should().Be("""{"tables":{}}""");
        scene.Findings.Blocking.Should().BeEmpty();
    }

    [Fact]
    public async Task BothMainContacts_AreLeftOut_EachWithItsReason()
    {
        var scene = Scene().With(Clients, Firm("f1", "gone", (Second, "p1"))).With(People, Row("people", "p1"));
        scene.Later.Add(Refuse(People, 1));
        await scene.CheckAsync();

        scene.Without.Should().Equal($"{Clients}:1:{Main}:gone", $"{Clients}:1:{Second}:p1");
        scene.Rejected.Should().Equal($"{People}:1");
        scene.Findings.Warned(Clients).Should().Be(1, "a row counts once");
    }

    [Fact]
    public async Task AKeyThatTwoRecordsOrTwoRowsHave_IsLeftOut()
    {
        var scene = Scene();
        scene.Records.Add(People, "p1");
        scene.Records.Add(People, "P1");
        await scene.With(Clients, Firm("f1", "p1"), Firm("f2", "p2")).With(People, Row("people", "p2"), Row("people", "P2")).CheckAsync();

        scene.Rejected.Should().Equal($"{People}:1", $"{People}:2");
        scene.Without.Should().Equal($"{Clients}:1:{Main}:p1", $"{Clients}:2:{Main}:p2");
        scene.Lines.Should().Contain($"{Clients} 0 1 f1 referential warned ONBOARDING_PARENT_NOT_UNIQUE {Main}: more than one {People} has this key. {End}");
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("p1")]
    public async Task TheBillingContact_StillRejectsTheFirm_WhichThenHasNoOtherLine(string billing)
    {
        var scene = Scene()
            .With(Clients, Firm("f1", "gone", (Billing, billing)))
            .With(People, Row("people", "p1"))
            .With(Matters, Row("matters", "m1", ("sprk_assignedlawfirm1", "f1")));
        scene.Later.Add(Refuse(People, 1));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{Clients}:1", $"{People}:1", $"{Matters}:1");
        scene.Without.Should().BeEmpty("a rejected row has the line that rejects it and no other");
        scene.Lines.Should().NotContain(line => line.Contains(End, StringComparison.Ordinal), "the firm is not loaded");
    }

    [Fact]
    public async Task AContactThatFallsWithItsOwnFirm_IsLeftOutOfAnother()
    {
        var scene = Scene();
        scene.MoreRelationships.Add(Parent("people", "sprk_organization", "clients"));
        scene.Later.Add(Refuse(Clients, 1));
        await scene.With(Clients, Firm("f1", null), Firm("f2", "p1")).With(People, Row("people", "p1", ("sprk_organization", "f1"))).CheckAsync();

        scene.Rejected.Should().Equal($"{Clients}:1", $"{People}:1");
        scene.Without.Should().Equal($"{Clients}:2:{Main}:p1");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADroppedContact_GivesWayToTheOneThatStands_UnlessThatIsRefused(bool isRefused)
    {
        var scene = Scene().Rule("people", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "lastname")
            .With(Clients, Firm("f1", "p2"))
            .With(People, Row("people", "p1", ("lastname", "Ibis")), Row("people", "p2", ("lastname", "Ibis")));
        if (isRefused)
        {
            scene.Later.Add(Refuse(People, 1));
        }

        await scene.CheckAsync();

        scene.Repointed.Should().Equal(isRefused ? [] : [$"{Clients}:{Main}:p2:p1"]);
        scene.Without.Should().Equal(isRefused ? [$"{Clients}:1:{Main}:p2"] : []);
        scene.Findings.Rejected(Clients).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AContactMatchedByName_IsLeftOut_WhenTheRowThatDecidesItIsRefused(bool isRefused)
    {
        // No mapping can match a person by a column today; this holds the rule for a table that can be.
        // The record of p1 has the name too; the row p1 takes it away, so that p2 alone has it.
        var scene = Scene();
        scene.MoreEntities.Add(ValidationContexts.Entity("firms", Clients));
        scene.MoreRelationships.Add(Parent("firms", Main, "people", "lastname"));
        scene.Records.Add(People, "p1", columns: ("lastname", "Ibis"));
        if (isRefused)
        {
            scene.Later.Add(Refuse(People, 1));
        }

        await scene.With(Clients, Row("firms", "f1", (Main, "Ibis")))
            .With(People, Row("people", "p1", ("lastname", "Vole")), Row("people", "p2", ("lastname", "Ibis"))).CheckAsync();

        scene.Without.Should().Equal(isRefused ? [$"{Clients}:1:{Main}:Ibis"] : []);
        scene.Findings.Rejected(Clients).Should().BeEmpty();
        scene.Lines.Should().NotContain(line => line.Contains("Ibis", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADroppedFirm_HasNoLineOfItsOwn()
    {
        var scene = Scene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_organizationname")
            .With(Clients, Firm("f1", null, ("sprk_organizationname", "Lynx")), Firm("f2", "gone", ("sprk_organizationname", "Lynx")));
        await scene.CheckAsync();

        scene.Decided.Survivors.Should().HaveCount(1);
        scene.Without.Should().BeEmpty("a dropped row has the line that drops it and no other");
        scene.Lines.Should().NotContain(line => line.Contains(End, StringComparison.Ordinal), "the firm is not loaded");
    }
}
