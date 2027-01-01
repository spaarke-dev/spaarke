using System.Text.RegularExpressions;
using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>spaarke-rules-engine-r1 task 511: the deterministic step of the docketing harness, through <c>RunAsync</c>.</summary>
public sealed class DocketingMatchStepTests
{
    private const string Ctnf = "US.PAT.OA.NONFINAL.MAILED";
    private const string Ctfr = "US.PAT.OA.FINAL.MAILED";
    private const string Head = "Document Code: CTNF\nMail Date: December 1, 2026\n";

    private static string Numbered(int n) => $"99/000,00{n}";

    private static string Norm(int n) => $"9900000{n}";

    [Fact]
    public async Task OneRightByApplicationNumber_HasItsActionAndOfficeDate()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001");
        var right = world.Add(app: Norm(1));

        var outcome = await world.RunMatchAsync();

        outcome.Result!.Kind.Should().Be(DocketingStaging.MatchKind);
        outcome.Result.Reference.Should().MatchRegex($"^{DocketingWorld.RunId:D}/in/docketing/match-[0-9a-f]{{64}}\\.json$");
        var result = await world.ReadAsync(outcome);
        result.DocumentId.Should().Be(DocketingWorld.DocumentId);
        result.FiledOn.Should().Be(new DateOnly(2026, 12, 10));
        result.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new DocketingItem
        {
            Number = 1,
            RightId = right.Id,
            Office = "US",
            ActionTypeCode = Ctnf,
            Method = ResolutionMethod.Code,
            Trust = SignalMapTrust.Yellow,
            OfficeDate = new DateOnly(2026, 12, 1),
        });
        world.UsableAsked.Should().ContainSingle().Which.Should().Equal(right.Id);
    }

    [Fact]
    public async Task AStoredItemWithAnActionOrDateButNoRight_IsNotRead()
    {
        var world = new DocketingWorld(Head);
        var right = Guid.NewGuid();
        var date = new DateOnly(2026, 12, 1);

        var notFound = new DocketingItem { Number = 1, Reason = DocketingReasons.RightNotFound };
        var ambiguous = new DocketingItem { Number = 1, Reason = DocketingReasons.RightAmbiguous };
        foreach (var broken in new[]
        {
            notFound with { Reason = null },
            notFound with { ActionTypeCode = Ctnf },
            notFound with { OfficeDate = date },
            notFound with { AmongRightIds = [right, Guid.NewGuid()] },
            ambiguous,
            ambiguous with { AmongRightIds = [right] },
            new DocketingItem { Number = 1, RightId = right, AmongRightIds = [right, Guid.NewGuid()] },
        })
            (await world.StoreAndReadAsync(broken)).Should().BeNull();
        (await world.StoreAndReadAsync(ambiguous with { AmongRightIds = [right, Guid.NewGuid()] })).Should().NotBeNull();
        (await world.StoreAndReadAsync(new DocketingItem { Number = 1, RightId = right }, null!)).Should().BeNull();
        (await world.StoreAndReadAsync(
            new DocketingItem { Number = 1, RightId = right, ActionTypeCode = Ctnf, OfficeDate = date },
            new DocketingItem { Number = 2, Reason = DocketingReasons.RightNotFound }))!.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task SeveralNumbersOfOneRight_AreOneItem_FromTheWholeText()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nUS Patent No. 99,000,111");
        var right = world.Add(new DocketingWorld.Right(Guid.NewGuid(), Norm(1), "99000111") { HasNumberForms = true });

        var items = await world.MatchAsync();

        var item = items.Should().ContainSingle().Subject;
        item.RightId.Should().Be(right.Id);
        item.ActionTypeCode.Should().Be(Ctnf);
        item.Reason.Should().BeNull();
    }

    [Fact]
    public async Task TwoRightsInRows_EachTakesItsActionFromItsOwnLine()
    {
        var world = new DocketingWorld(
            "Document Code: CTNF for US Application No. 99/000,001\nDocument Code: CTFR for US Application No. 99/000,002");
        var first = world.Add(app: Norm(1));
        var second = world.Add(app: Norm(2));

        var items = await world.MatchAsync();

        items.Select(i => (i.Number, i.RightId, i.ActionTypeCode, i.Reason)).Should().Equal(
            (1, first.Id, Ctnf, DocketingReasons.NoOfficeDate),
            (2, second.Id, Ctfr, DocketingReasons.NoOfficeDate));
    }

    [Fact]
    public async Task ALineNamingTwoRights_BelongsToNeither()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001 and US Application No. 99/000,002");
        world.Add(app: Norm(1));
        world.Add(app: Norm(2));

        var items = await world.MatchAsync();

        items.Should().HaveCount(2);
        items.Should().OnlyContain(i => i.Reason == DocketingReasons.ActionUnresolved && i.ActionTypeCode == null && i.OfficeDate == null);
    }

    [Fact]
    public async Task ANumberSaidToBeAnothersRight_IsNotOneTheDocumentIsAbout()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nParent US Application No. 99/000,002");
        var right = world.Add(app: Norm(1));
        world.Add(app: Norm(2));

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Should().Match<DocketingItem>(i => i.RightId == right.Id && i.ActionTypeCode == Ctnf);
        world.UsableAsked.Single().Should().Contain(right.Id);
    }

    [Fact]
    public async Task AnUnknownNumber_IsAnItemOnlyWhenItIsLabelled()
    {
        var world = new DocketingWorld("US Application No. 99/000,001\nUS Application No. 99/000,008\nsee US 99000009");
        var right = world.Add(app: Norm(1));

        var items = await world.MatchAsync();

        items.Select(i => (i.RightId, i.Reason)).Should().Equal(
            ((Guid?)right.Id, DocketingReasons.ActionUnresolved),
            (null, DocketingReasons.RightNotFound));
    }

    [Fact]
    public async Task ALabelledNumberWithoutItsOffice_IsMatched()
    {
        var world = new DocketingWorld(Head + "Application No. 99000001");
        var right = world.Add(app: Norm(1));

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        (item.RightId, item.RightMatch, item.ActionTypeCode).Should().Be((right.Id, RightMatch.Weak, Ctnf));
    }

    [Fact]
    public async Task ALabelledNumberWithoutItsOffice_ThatNoRightHolds_IsAnotherRight()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nPatent No. 4020231234567\nParent Application No. 4020231234568");
        var own = world.Add(app: Norm(1));

        var items = await world.MatchAsync();

        items.Select(i => (i.RightId, i.Reason)).Should().Equal(
            ((Guid?)own.Id, DocketingReasons.ActionUnresolved),
            (null, DocketingReasons.RightNotFound));
    }

    [Fact]
    public async Task TheSameNumberWithAndWithoutItsOffice_IsOneItem_AndNeverExact()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nApplication No. 99000001");
        world.Add(app: Norm(1));

        (await world.MatchAsync()).Should().ContainSingle().Which.RightMatch.Should().Be(RightMatch.Weak);
    }

    [Fact]
    public async Task ANumberPastTheLimit_KeepsItsLineFromTheRightBesideIt()
    {
        var world = new DocketingWorld(
            string.Join('\n', Enumerable.Range(1, 8).Select(n => $"US Application No. 99/000,00{n}"))
            + "\nDocument code: CTNF, US Application No. 99/000,001 and US Application No. 99/000,009");
        var right = world.Add(app: Norm(1));

        var items = await world.MatchAsync();

        items.Single(i => i.RightId == right.Id).Reason.Should().Be(DocketingReasons.ActionUnresolved);
        items[^1].Reason.Should().Be(DocketingReasons.NotReadWhole);
        items.Should().HaveCount(9);
    }

    [Fact]
    public async Task MoreNumbersWithoutAnOfficeThanAreRead_EndsWithNotReadWhole()
    {
        var world = new DocketingWorld(string.Join('\n', Enumerable.Range(1, 9).Select(n => $"Application No. 99-000-00{n}")));

        (await world.MatchAsync())[^1].Reason.Should().Be(DocketingReasons.NotReadWhole);
    }

    [Fact]
    public async Task ANumberWithoutAnOfficeBesideAFullList_EndsWithNotReadWhole()
    {
        var world = new DocketingWorld(
            string.Join('\n', Enumerable.Range(1, 8).Select(n => "US Application No. " + Numbered(n))) + "\nApplication No. 99-000-009");

        (await world.MatchAsync())[^1].Reason.Should().Be(DocketingReasons.NotReadWhole);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public async Task MoreReferencesThanAreRead_EndsWithNotReadWhole(int count, bool isCut)
    {
        var world = new DocketingWorld(string.Join('\n', Enumerable.Range(1, count).Select(n => $"Your ref: P2099-000{n}")));

        var items = await world.MatchAsync();

        items.Select(i => i.Reason).Should().Equal([.. Enumerable.Repeat(DocketingReasons.RightNotFound, 8), .. isCut ? [DocketingReasons.NotReadWhole] : Array.Empty<string>()]);
    }

    [Fact]
    public async Task ANumberTwoRightsHold_IsAmbiguousAndNamesNeither()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001");
        Guid[] rights = [world.Add(app: Norm(1)).Id, world.Add(app: Norm(1)).Id];

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new DocketingItem { Number = 1, Reason = DocketingReasons.RightAmbiguous, AmongRightIds = [.. rights.Order()] });
    }

    [Fact]
    public async Task YourReferenceAlone_IsAWeakMatch()
    {
        var world = new DocketingWorld(Head + "Your ref: P2099-0001");
        var right = world.Add(reference: "P2099-0001");

        var items = await world.MatchAsync();

        var item = items.Should().ContainSingle().Subject;
        item.RightId.Should().Be(right.Id);
        item.RightMatch.Should().Be(RightMatch.Weak);
        item.ActionTypeCode.Should().Be(Ctnf);
    }

    [Fact]
    public async Task OurReference_IsNeverLookedUp()
    {
        var world = new DocketingWorld("Our ref: P2099-0001");
        world.Add(reference: "P2099-0001");

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Reason.Should().Be(DocketingReasons.RightNotFound);
        world.Queries.Should().NotContain(q => q.EntityName == "sprk_ipright");
    }

    [Fact]
    public async Task AReferenceAndANumberNamingDifferentRights_AreAmbiguous()
    {
        var world = new DocketingWorld(Head + "Your ref: P2099-0002\nUS Application No. 99/000,001");
        Guid[] rights = [world.Add(app: Norm(1), reference: "P2099-0001").Id, world.Add(reference: "P2099-0002").Id];

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new DocketingItem { Number = 1, Reason = DocketingReasons.RightAmbiguous, AmongRightIds = [.. rights.Order()] });
    }

    [Theory]
    [InlineData("A letter that names no right.", DocketingReasons.RightNotFound)]
    [InlineData(null, DocketingReasons.NotReadWhole)]
    public async Task NothingNamedOrNoText_IsOneItemWithNoRight(string? text, string reason)
    {
        var world = new DocketingWorld(text);

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Should().BeEquivalentTo(new DocketingItem { Number = 1, Reason = reason });
        world.UsableAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoActionTypesForOneRight_LeaveTheActionOpen()
    {
        var world = new DocketingWorld("Document Code: CTNF\nDocument Code: CTFR\nMail Date: December 1, 2026\nUS Application No. 99/000,001");
        world.Add(app: Norm(1));

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        item.Reason.Should().Be(DocketingReasons.ActionUnresolved);
        item.ActionTypeCode.Should().BeNull();
        item.OfficeDate.Should().Be(new DateOnly(2026, 12, 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Mail Date: December 1, 2026\nIssue Date: December 2, 2026\n")]
    public async Task AMissingOrConflictingDate_IsNoOfficeDate(string dates)
    {
        var world = new DocketingWorld("Document Code: CTNF\n" + dates + "US Application No. 99/000,001");
        world.Add(app: Norm(1));

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        item.Reason.Should().Be(DocketingReasons.NoOfficeDate);
        item.ActionTypeCode.Should().Be(Ctnf);
        item.OfficeDate.Should().BeNull();
    }

    [Fact]
    public async Task MoreNumbersThanAreRead_KeepsTheItemsAndEndsWithNotReadWhole()
    {
        var world = new DocketingWorld(string.Join('\n', Enumerable.Range(1, 9).Select(n => "US Application No. " + Numbered(n))));
        world.Add(app: Norm(1));

        var items = await world.MatchAsync();

        items.Select(i => i.Number).Should().Equal(Enumerable.Range(1, 9));
        items[0].RightId.Should().NotBeNull();
        items.Take(8).Should().NotContain(i => i.Reason == DocketingReasons.NotReadWhole);
        items[^1].Should().BeEquivalentTo(new DocketingItem { Number = 9, Reason = DocketingReasons.NotReadWhole });
    }

    [Fact]
    public async Task APatternTimeOut_KeepsOnlyNotReadWhole()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001");
        world.Add(app: Norm(1));
        world.Patterns = world.Patterns with
        {
            SpecificDate = new Regex(@"^(([\s\S])+)+\0$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(1)),
        };

        var items = await world.MatchAsync();

        items.Should().ContainSingle().Which.Should().BeEquivalentTo(new DocketingItem { Number = 1, Reason = DocketingReasons.NotReadWhole });
        world.Logs.Count(l => l.Contains("a pattern timed out")).Should().Be(DocketingMatchStep.MaxTries);
        world.Logs.Should().NotContain(l => l.Contains("99/000,001"));
    }

    [Theory]
    [InlineData(DocketingMatchStep.MaxTries - 1, true)]
    [InlineData(DocketingMatchStep.MaxTries, false)]
    public async Task ATimeOutOfABusyServer_IsTriedAgain_AndLogged(int timeOuts, bool isRead)
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001") { TimeOuts = timeOuts };
        var right = world.Add(app: Norm(1));

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        item.RightId.Should().Be(isRead ? right.Id : null);
        (item.Reason == DocketingReasons.NotReadWhole).Should().Be(!isRead);
        world.Logs.Where(l => l.Contains("a pattern timed out")).Should().HaveCount(timeOuts).And.OnlyContain(l => l.Contains("the pattern"));
        world.Logs.Should().NotContain(l => l.Contains("the text of the letter"));
    }

    // ---------- whose text it is ----------

    [Theory]
    [InlineData("US Application No. 99/000,001 and 99/000,002\n" + Head)]
    [InlineData("US Application No. 99/000,001: no change.\n\n99/000,002\n" + Head)]
    [InlineData("US Application Nos. 99/000,001 and 99/000,002\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nEuropean Patent Application No. 23 123 456.7\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nEP 23 123 456.7\n" + Head)]
    [InlineData("US Application No. 99/000,001\nSee US Patent Nos. 11,234,567 and 11,234,568\n" + Head)]
    [InlineData("US Application No. 99/000,001\nSee the patents 11,234,567\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nEuropean Patent No. 3 456 789\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nEP 3 456 789 B1\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nInternational Registration No. 1 234 567\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nUS Design Patent No. D987,654\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nCN 2023 1 0123456.7\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nAppl.No.99/000,002\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nPat. No. 11,711,072\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nSer. No. 88222222\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nOur file: 99/000,002\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nRef: EP 3 456 789\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nBrazilian Patent No. 10 2023 012345\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\n3 456 789\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nalso in 99/000,002 now\n" + Head)]
    [InlineData("US Application No. 99/000,001\n\nTel. 030 123456, EP 23123456\n" + Head)]
    [InlineData("US Application No. 99/000,001\nIn our earlier letter on US Application No. 99/000,002 we sent the action.\n" + Head)]
    [InlineData("US Application No. 99/000,001\nGranted. No action needed.\n\nContinuation US Application No. 99/000,002\n" + Head)]
    [InlineData("US Application No. 99/000,001\r\n\r\n99/000,002\r\nDocument Code: CTNF\r\nMail Date: December 1, 2026")]
    public async Task ANumberOfAnotherRight_KeepsItsActionAndDateFromTheFirst(string text)
    {
        var world = new DocketingWorld(text);
        var first = world.Add(app: Norm(1));

        var item = (await world.MatchAsync()).Single(i => i.RightId == first.Id);

        (item.Reason, item.ActionTypeCode, item.OfficeDate).Should().Be((DocketingReasons.ActionUnresolved, null, null));
    }

    [Theory]
    [InlineData("US Application No. 99/000,001 and 99/000,002")]
    [InlineData("US Application No. 99/000,001\n99/000,002")]
    [InlineData("US Application No. 99/000,001\nFurther to our earlier letter, a new action issued in US Application No. 99/000,002.")]
    [InlineData("US Application No. 99/000,001\nYour ref: P2099-0001 and P2099-0002")]
    public async Task TheSecondRight_IsAnItemToo(string text)
    {
        var world = new DocketingWorld(text);
        var first = world.Add(app: Norm(1), reference: "P2099-0001");
        var second = world.Add(app: Norm(2));
        world.Add(app: Norm(3), reference: "P2099-0002");

        var items = await world.MatchAsync();

        if (text.Contains("0002") && text.Contains("ref"))
            items.Should().ContainSingle().Which.Reason.Should().Be(DocketingReasons.RightAmbiguous);
        else
            items.Select(i => i.RightId).Should().Equal(first.Id, second.Id);
    }

    [Theory]
    [InlineData("US Application No. 99/000,001, a continuation of US Application No. 99/000,002\n" + Head, true, true)]
    [InlineData("Document Code: CTNF, US Application No. 99/000,001, a continuation of US Application No. 99/000,002\nMail Date: December 1, 2026", true, true)]
    [InlineData("US Application No. 99/000,001\nDocument Code: CTNF\n\nParent US Application No. 99/000,002\nMail Date: January 5, 2024", false, false)]
    [InlineData("US Application No. 99/000,001\nNo action is needed.\n\nDocument Code: CTNF\nMail Date: December 1, 2026\nParent US Application No. 99/000,002", false, false)]
    [InlineData("US Application No. 99/000,001 is a continuation of US Application No. 99/000,002, now US Patent No. 11,711,072.\n" + Head, true, true)]
    [InlineData("Parent US Application No. 99/000,002\nMail Date: January 5, 2024\nUS Application No. 99/000,001\n" + Head, true, true)]
    [InlineData("Further to our earlier letter regarding US Application No. 99/000,001, please find the action.\n" + Head, true, true)]
    public async Task APartSaidToBeOfAnotherRight_IsLeftOut(string text, bool hasAction, bool hasDate)
    {
        var world = new DocketingWorld(text);
        var right = world.Add(app: Norm(1));
        world.Add(app: Norm(2));

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        item.RightId.Should().Be(right.Id);
        item.ActionTypeCode.Should().Be(hasAction ? Ctnf : null);
        item.OfficeDate.Should().Be(hasDate ? new DateOnly(2026, 12, 1) : null);
    }

    [Theory]
    [InlineData("1 Main Street, San Francisco, CA 94105-2482")]
    [InlineData("Tel. 49 89 123 456 789, +49 89 123 456")]
    [InlineData("> Your ref: BR-4411")]
    [InlineData("Please update your docket 2026-12-01")]
    [InlineData("The fee is 1,250,000 yen")]
    [InlineData("The application fee is USD 1,250,000")]
    [InlineData("Smith Pty Ltd ABN 51 824 753 556")]
    [InlineData("RCS Paris 123 456 789")]
    [InlineData("USt-IdNr. DE 123 456 789")]
    [InlineData("VAT 99/000,002")]
    [InlineData("T: 089 123 456 78")]
    [InlineData("Konto 12 345 678 90")]
    [InlineData("We updated your file 3 days ago")]
    [InlineData("From: A\nSent: Monday\nTo: B\nYour ref: BR-4411")]
    [InlineData("See US 2019/0123456 A1 to Smith")]
    [InlineData("The patent publication 2019/0123456 to Smith")]
    [InlineData("See EP 3 456 789 A1 to Smith")]
    [InlineData("See EP Patent No. 3456789 A1 to Smith")]
    [InlineData("See European Patent No. 3456789A1 to Smith")]
    [InlineData("Patent matter, our file 1234567")]
    [InlineData("Patent matter ABC1234567")]
    [InlineData("US patent application (1234-00012US1)")]
    [InlineData("Order QX 7123456 was paid")]
    public async Task WhatIsNoOfficeNumberOrReferenceOfOurs_ChangesNothing(string line)
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\n" + line);
        world.Add(app: Norm(1));

        (await world.MatchAsync()).Should().ContainSingle().Which.Should().Match<DocketingItem>(
            i => i.Reason == null && i.ActionTypeCode == Ctnf);
    }

    [Theory]
    [InlineData("European Patent No. 3456789")]
    [InlineData("Registration No. 3456789")]
    public async Task ANumberWithoutItsCode_IsMatchedAtTheOfficeAndAsTheKindTheWordsName(string text)
    {
        var world = new DocketingWorld(text);
        var registered = world.Add(new DocketingWorld.Right(Guid.NewGuid(), Reg: "3456789") { HasNumberForms = true, Office = text[0] == 'E' ? "EP" : "US" });
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), App: "3456789") { Office = "US" });
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), App: "3456789") { Office = "EP" });

        (await world.MatchAsync()).Should().ContainSingle().Which.RightId.Should().Be(registered.Id);
    }

    [Fact]
    public async Task AnEuropeanNumber_IsNeverAnAmericanRight()
    {
        var world = new DocketingWorld("European Patent No. 3456789");
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), Reg: "3456789") { HasNumberForms = true });

        (await world.MatchAsync()).Should().ContainSingle().Which.Reason.Should().Be(DocketingReasons.RightNotFound);
    }

    [Theory]
    [InlineData("P2099-0009")]
    [InlineData("P2099-0001/JS")]
    public async Task AnEarlierReferenceOrOneWithInitials_IsAWeakMatch(string quoted)
    {
        var world = new DocketingWorld(Head + "Your ref: " + quoted);
        var right = world.Add(new DocketingWorld.Right(Guid.NewGuid(), Reference: "P2099-0001") { Alias = "P2098-1; P2099/0009" });

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        (item.RightId, item.RightMatch, item.ActionTypeCode).Should().Be((right.Id, RightMatch.Weak, Ctnf));
    }

    [Fact]
    public async Task AReferenceThatMatchesNothing_LeavesTheRightItsOwnLineOnly()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nYour ref: P2099-0002");
        var right = world.Add(app: Norm(1));

        var items = await world.MatchAsync();

        items.Select(i => (i.RightId, i.RightMatch, i.Reason)).Should().Equal(
            ((Guid?)right.Id, (RightMatch?)RightMatch.Weak, DocketingReasons.ActionUnresolved),
            (null, null, DocketingReasons.RightNotFound));
    }

    [Theory]
    [InlineData("Re: Washing Machine, Application No. 99/000,001\n" + Head)]
    [InlineData("Further to our earlier letter on US Application No. 99/000,001:\n" + Head)]
    [InlineData("Teaching aid, Application No. 99/000,001\n" + Head)]
    [InlineData("Your ref: P2099-0001, 99/000,001\n" + Head)]
    [InlineData("Your ref: P2099-0001\u306E\n" + Head)]
    [InlineData("US Application No. 99/000,001\uFFFE\n" + Head)]
    public async Task AnOrdinaryLetter_GivesTheRightAndItsAction(string text)
    {
        var world = new DocketingWorld(text);
        var right = world.Add(app: Norm(1), reference: "P2099-0001");

        (await world.MatchAsync()).Should().ContainSingle().Which.Should().Match<DocketingItem>(
            i => i.RightId == right.Id && i.ActionTypeCode == Ctnf && i.OfficeDate == new DateOnly(2026, 12, 1));
    }

    [Theory]
    [MemberData(nameof(DocketingWorld.Letters), MemberType = typeof(DocketingWorld))]
    public async Task AWholeLetterAboutOneRight_GivesTheRightItsActionAndDate(string name, string text)
    {
        var world = new DocketingWorld(text);
        var right = world.Add(app: Norm(1), reference: "P2099-0001-US01");

        (await world.MatchAsync()).Should().ContainSingle(name).Which.Should().Match<DocketingItem>(
            i => i.RightId == right.Id && i.ActionTypeCode == Ctnf && i.OfficeDate == new DateOnly(2026, 12, 1));
    }

    [Fact]
    public async Task AReferenceOfDigitsOnly_IsNoOfficeNumber()
    {
        var world = new DocketingWorld("US Patent Application No. 99/000,001, your ref: P2099-0001 and 2023-0012-01\n" + Head);
        var right = world.Add(new DocketingWorld.Right(Guid.NewGuid(), Norm(1), Reference: "P2099-0001") { Alias = "2023-0012-01" });

        (await world.MatchAsync()).Should().ContainSingle().Which.Should().Match<DocketingItem>(
            i => i.RightId == right.Id && i.ActionTypeCode == Ctnf);
    }

    [Fact]
    public void EveryCharacter_CanBeRead()
    {
        var text = string.Concat(Enumerable.Range(0, char.MaxValue + 1).Select(c => (char)c));

        DocketingText.Fold(text).Should().HaveLength(text.Length);
    }

    [Fact]
    public async Task AFootnoteMark_IsNoDigitOfTheNumber()
    {
        var world = new DocketingWorld("US Patent No. 1,123,456\u00B2\n" + Head);
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), Reg: "11234562") { HasNumberForms = true });

        (await world.MatchAsync()).Should().ContainSingle().Which.Reason.Should().Be(DocketingReasons.RightNotFound);
    }

    // ---------- the run ----------

    [Fact]
    public async Task AWordAfterALabelledNumber_IsNoPublicationCode()
    {
        var world = new DocketingWorld(Head + "Application No. 99/000,001 A response is due.");
        var right = world.Add(app: Norm(1));

        (await world.MatchAsync()).Should().ContainSingle().Which.RightId.Should().Be(right.Id);
    }

    [Fact]
    public async Task WithoutTheStagingStore_TheRunIsHeld_AndNothingIsRead()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001") { StagingIsConfigured = false };
        world.Add(app: Norm(1));

        var outcome = await world.RunMatchAsync();

        (outcome.Kind, outcome.HoldCode).Should().Be((IntakeHarnessStepOutcomeKind.Held, IntakeEngineCodes.NotConfigured));
        world.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutADocument_TheRunIsHeld()
    {
        var world = new DocketingWorld(Head);

        var outcome = await world.RunMatchAsync(DocketingWorld.Request() with { Content = [] });

        (outcome.Kind, outcome.HoldCode).Should().Be((IntakeHarnessStepOutcomeKind.Held, IntakeRunCodes.ContentInvalid));
    }

    [Theory]
    [InlineData("US Application No. 99/000,001")]
    [InlineData("A letter that names no right.")]
    public async Task WithoutTheSecureRecordSetup_TheRunIsHeldWithAConfigurationCode(string text)
    {
        var world = new DocketingWorld(text) { SetupIsKnown = false };
        world.Add(app: Norm(1));

        var outcome = await world.RunMatchAsync();

        (outcome.Kind, outcome.HoldCode).Should().Be((IntakeHarnessStepOutcomeKind.Held, "docketing.secure_record_setup_unknown"));
        world.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondSubject_HasItsOwnResult()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001");
        world.Add(app: Norm(1));

        var first = await world.RunMatchAsync();
        var second = await world.RunMatchAsync(DocketingWorld.Request() with { Subject = 1 });

        second.Result!.Reference.Should().NotBe(first.Result!.Reference);
    }

    // ---------- rights that may not be used ----------

    [Theory]
    [InlineData("1234-7-DIV", null)]
    [InlineData("P2099-0002", "P2099-0002")]
    public async Task AReferenceOfAProtectedRight_StagesWhatAReferenceNoRightHoldsStages(string quoted, string? earlierOfOwn)
    {
        var own = Guid.NewGuid();
        async Task<string> StagedAsync(bool exists)
        {
            var world = new DocketingWorld(Head + "Your ref: " + quoted);
            world.Add(new DocketingWorld.Right(own, Reference: "1234-7") { Alias = earlierOfOwn });
            if (exists)
                world.Unusable.Add(world.Add(reference: quoted).Id);
            return world.Json(await world.RunMatchAsync());
        }

        var missing = await StagedAsync(exists: false);

        (await StagedAsync(exists: true)).Should().Be(missing);
        missing.Contains(own.ToString()).Should().Be(earlierOfOwn is not null);
    }

    [Theory]
    [InlineData("US Application No. 99/000,002")]
    [InlineData("US Application No. 99/000,001\nSee also US Application No. 99/000,002")]
    [InlineData("US Application No. 99/000,001\nSee also US 99000002")]
    [InlineData("US Application No. 99/000,001\nApplication No. 99000002")]
    [InlineData("US Application No. 99/000,001 and 99/000,002")]
    [InlineData("US Application No. 99/000,001\nYour ref: P2099-0009")]
    [InlineData("US Application No. 99/000,001\nYour ref: P2099-0001 and P2099-0002")]
    [InlineData("US Application No. 99/000,001\nYour ref: P2099-0002/JS")]
    [InlineData("US Application No. 99/000,001\nYour ref: P2099-0002")]
    [InlineData("Your ref: P2099-0002\nUS Application No. 99/000,002")]
    [InlineData("US Application No. 99/000,001\n\nPat. No. 99000002")]
    [InlineData("US Application No. 99/000,001\n\nSer. No. 99000002")]
    [InlineData("US Application No. 99/000,001\n\nOur file: 99/000,002")]
    [InlineData("Your ref: P2099-0002\nYour ref: A-0001\nYour ref: A-0002\nYour ref: A-0003\nYour ref: A-0004\nYour ref: A-0005\nYour ref: A-0006\nYour ref: A-0007\nYour ref: A-0008")]
    public async Task ARightThatMayNotBeUsed_StagesExactlyWhatANumberNoRightHoldsStages(string named)
    {
        var other = Guid.NewGuid();
        var own = Guid.NewGuid();

        async Task<string> StagedAsync(bool otherExists, bool otherUsable)
        {
            var world = new DocketingWorld(Head + named);
            world.Add(app: Norm(1), reference: "P2099-0001", id: own);
            if (otherExists)
            {
                world.Add(new DocketingWorld.Right(other, Norm(2), Reference: "P2099-0002") { Alias = "P2098-1; P2099-0009" });
                if (!otherUsable)
                {
                    world.Unusable.Add(other);
                }
            }

            return world.Json(await world.RunMatchAsync()) + string.Join('\n', world.Logs);
        }

        var unusable = await StagedAsync(otherExists: true, otherUsable: false);

        unusable.Should().Be(await StagedAsync(otherExists: false, otherUsable: false));
        unusable.Should().NotContain(other.ToString("D"));
        unusable.Should().NotBe(await StagedAsync(otherExists: true, otherUsable: true));
    }

    /// <summary>What a document names, and what another right holds of it: a number, a number without a label, a reference, an earlier one.</summary>
    [Theory]
    [InlineData("US Application No. 99/000,001", "app", 1)]
    [InlineData("US Application No. 99/000,001", "app", 2)]
    [InlineData("US 99,000,001", "app", 1)]
    [InlineData("US 99,000,001", "registration", 1)]
    [InlineData("US 99,000,001", "registration", 2)]
    [InlineData("Your ref: P2098-0001", "alias", 1)]
    [InlineData("Your ref: P2098-0001", "alias", 2)]
    [InlineData("Your ref: P2098-0001", "reference", 1)]
    [InlineData("Your ref: P2098-0001", "same reference", 1)]
    [InlineData("Your ref: P2098-0001", "same reference", 2)]
    [InlineData("US Application No. 99/000,001\nYour ref: P2098-0001", "alias", 1)]
    [InlineData("US Application No. 99/000,001\nUS Application No. 99/000,002", "app", 1)]
    public async Task ARightThatMayNotBeUsed_ChangesNothingOfWhatAnotherRightSharingItsNumberGives(string named, string shared, int usable)
    {
        async Task<(string Staged, IEnumerable<string> Logs, IReadOnlyList<DocketingItem> Items)> RunAsync(bool? protectedFirst)
        {
            var world = new DocketingWorld(Head + named);
            void AddProtected()
            {
                var id = Guid.Parse("e0000000-0000-0000-0000-000000000009");
                world.Add(shared switch
                {
                    "app" => new DocketingWorld.Right(id, Norm(1)),
                    "registration" => new DocketingWorld.Right(id, Reg: Norm(1)) { HasNumberForms = true },
                    "alias" => new DocketingWorld.Right(id) { Alias = "P2098-0001" },
                    _ => new DocketingWorld.Right(id, Reference: "P2098-0001"),
                });
                world.Unusable.Add(id);
            }

            if (protectedFirst == true)
                AddProtected();
            for (var n = 1; n <= usable; n++)
                world.Add(new DocketingWorld.Right(Guid.Parse($"e0000000-0000-0000-0000-00000000000{n}"), Norm(1), Reference: shared == "same reference" ? "P2098-0001" : null)
                {
                    Alias = shared == "same reference" ? null : "P2098-0001",
                });
            if (protectedFirst == false)
                AddProtected();

            var outcome = await world.RunMatchAsync();
            return (world.Json(outcome), world.Logs, (await world.ReadAsync(outcome)).Items);
        }

        var alone = await RunAsync(protectedFirst: null);

        foreach (var first in new[] { true, false })
        {
            var beside = await RunAsync(first);
            beside.Staged.Should().Be(alone.Staged);
            beside.Logs.Should().Equal(alone.Logs);
        }

        if (usable == 1)
            alone.Items[0].RightId.Should().NotBeNull();
        else
            alone.Items[0].Reason.Should().Be(DocketingReasons.RightAmbiguous);
    }

    [Fact]
    public async Task ARightNamedBesideOneThatMayNotBeUsed_TakesNothingFromTheWholeText()
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001\nSee also US 99000002");
        var own = world.Add(app: Norm(1));
        world.Unusable.Add(world.Add(app: Norm(2)).Id);

        var item = (await world.MatchAsync()).Should().ContainSingle().Subject;

        item.RightId.Should().Be(own.Id);
        item.Reason.Should().Be(DocketingReasons.ActionUnresolved);
        item.OfficeDate.Should().BeNull();
    }

    // ---------- faults and the staged blob ----------

    [Theory]
    [InlineData("sprk_countryregion_ref")]
    [InlineData("sprk_ipright")]
    [InlineData("sprk_document")]
    [InlineData("text")]
    [InlineData("release")]
    public async Task AFault_Throws_AndStagesNothing(string source)
    {
        var world = new DocketingWorld(Head + "US Application No. 99/000,001");
        world.Add(app: Norm(1));
        world.FaultingTable = source;
        if (source == "text")
        {
            world.ReadFault = new HttpRequestException("The file store did not answer.");
        }

        if (source == "release")
        {
            world.Release = new RuleStoreLoad(RuleStoreLoadState.NoRelease);
        }

        (await world.Invoking(w => w.RunMatchAsync()).Should().ThrowAsync<Exception>())
            .Which.Message.Should().NotStartWith("Unexpected");

        world.Blobs.Names.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSameInput_GivesTheSameBlob_AndHoldsNoTextNumberOrReference()
    {
        var world = new DocketingWorld(Head + "Your ref: P2099-0001\nUS Application No. 99/000,001\nUS Application No. 99/000,008");
        world.Add(app: Norm(1), reference: "P2099-0001");

        var first = await world.RunMatchAsync();
        var bytes = world.Bytes(first.Result!.Reference);
        var second = await world.RunMatchAsync();

        second.Result.Should().Be(first.Result);
        world.Bytes(second.Result!.Reference).Should().Equal(bytes);
        world.Blobs.Names.Should().ContainSingle();
        world.Json(first).Should().NotContainAny("99/000", Norm(1), Norm(8), "P2099", "Mail Date", "Document Code", "Application");
    }
}
