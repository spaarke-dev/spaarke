using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>spaarke-rules-engine-r1 task 511: match and persist of the docketing harness, over the real gate and an in-memory candidate store.</summary>
public sealed class DocketingPersistStepTests
{
    private const string Ctnf = "US.PAT.OA.NONFINAL.MAILED";
    private const int Standard = InheritedAccessPermission.Standard, Limited = InheritedAccessPermission.Limited, Restricted = InheritedAccessPermission.Restricted;
    private static readonly DateOnly OfficeDate = new(2026, 12, 1), FiledOn = new(2026, 12, 10);

    private const string Head = "Document Code: CTNF\nMail Date: December 1, 2026\n";

    private static string Line(int n) => $"US Application No. 99/000,00{n}";

    private static string Norm(int n) => $"9900000{n}";

    private static DocketingWorld World() => new(Head + Line(1));

    private static DocketingItem Whole(Guid right) => new()
    {
        Number = 1,
        RightId = right,
        Office = "US",
        ActionTypeCode = Ctnf,
        Method = ResolutionMethod.Code,
        Trust = SignalMapTrust.Yellow,
        OfficeDate = OfficeDate,
    };

    private static DocketingItem Without(string reason, params Guid[] among) => new() { Number = 1, Reason = reason, AmongRightIds = among.Length == 0 ? null : among };

    /// <summary>A whole item, and one of every reason.</summary>
    private static async Task<IntakeHarnessStepOutcome> MixedAsync(DocketingWorld world)
    {
        var rights = Enumerable.Range(1, 5).Select(n => world.Add(app: Norm(n)).Id).ToList();
        return await world.StageAsync(
            Whole(rights[0]), Without(IntakeUnplacedReasons.RightNotFound),
            Whole(rights[1]) with { Reason = IntakeUnplacedReasons.NoOfficeDate, OfficeDate = null },
            Whole(rights[2]) with { Reason = IntakeUnplacedReasons.ActionUnresolved, ActionTypeCode = null, Method = null, Trust = null, OfficeDate = null },
            Without(IntakeUnplacedReasons.RightAmbiguous, rights[3], rights[4]), Without(IntakeUnplacedReasons.NotReadWhole));
    }

    private static IntakeUnplacedItem Unplaced(int number, string code) => new(number, code);

    [Theory]
    [MemberData(nameof(DocketingWorld.Letters), MemberType = typeof(DocketingWorld))]
    public async Task ALetter_GivesOneRedCandidateForAPerson(string letter, string text)
    {
        var world = new DocketingWorld(text);
        var right = world.Add(app: Norm(1), reference: "P2099-0001-US01");

        var result = await world.RunAsync();

        var candidate = world.Store.All.Should().ContainSingle(letter + string.Join('\n', world.Logs)).Subject;
        candidate.Should().BeEquivalentTo(new
        {
            RightId = right.Id,
            RightMatch = RightMatch.Weak,
            OfficeDate,
            Band = ConfidenceBand.Red,
            State = CandidateState.Pending,
            SourceDocumentId = (Guid?)DocketingWorld.DocumentId,
            ActionEventId = (Guid?)null,
        });
        candidate.Resolution.ActionTypeCode.Should().Be(Ctnf);
        candidate.Sources.Should().Equal(new CandidateSource(CandidateChannel.Request, $"document:{DocketingWorld.DocumentId:D}", FiledOn));
        result.Should().BeEquivalentTo(new IntakeHarnessPersistResult
        {
            ApprovalRequired = false,
            NothingToReturn = true,
            ResultIdsByKind = new Dictionary<string, Guid> { ["docket-candidate-1"] = candidate.Id },
        });
    }

    /// <summary>The day it was filed here is no fact of the Action: a deadline is counted from the facts.</summary>
    [Fact]
    public async Task TheDayItWasFiled_IsOnlyTheSourcesDay()
    {
        var world = World();
        world.Add(app: Norm(1));

        await world.RunAsync();

        var candidate = world.Store.All.Should().ContainSingle().Subject;
        candidate.Facts.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOfficeDateAfterTheDayItWasFiled_IsAFailedCheck()
    {
        var world = new DocketingWorld(Head.Replace("December 1", "December 20") + Line(1));
        world.Add(app: Norm(1));

        await world.RunAsync();

        world.Store.All.Should().ContainSingle().Which.BandReasons.Should().Contain(GateCodes.PostCheckFailed);
    }

    [Fact]
    public async Task AMixedReport_FilesWhatItCanAndLeavesTheRest()
    {
        var world = World();

        var result = await world.PersistAsync(await MixedAsync(world));

        world.Store.All.Should().ContainSingle();
        result.ResultIdsByKind.Keys.Should().Equal("docket-candidate-1");
        result.NothingToReturn.Should().BeFalse();
        result.ApprovalRequired.Should().BeFalse();
        result.UnplacedItems.Should().Equal(
            Unplaced(2, IntakeUnplacedReasons.RightNotFound), Unplaced(3, IntakeUnplacedReasons.NoOfficeDate),
            Unplaced(4, IntakeUnplacedReasons.ActionUnresolved), Unplaced(5, IntakeUnplacedReasons.RightAmbiguous),
            Unplaced(6, IntakeUnplacedReasons.NotReadWhole));
    }

    [Fact]
    public async Task ADocumentThatCannotBeRead_IsOneItemForAPerson()
    {
        var result = await new DocketingWorld().RunAsync();

        result.UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.NotReadWhole));
        result.ResultIdsByKind.Should().BeEmpty();
        result.NothingToReturn.Should().BeFalse();
    }

    public static TheoryData<string> WaysARightMayNotBeUsed => new() { "unusable", "secure or restricted document", "pair to repair", "stricter document", "right of an unknown level", "restricted right", "closed right" };

    private static void Forbid(DocketingWorld world, string way)
    {
        void Level(int? level)
        {
            for (var i = 0; i < world.Rights.Count; i++)
                world.Rights[i] = world.Rights[i] with { Level = level };
        }

        switch (way)
        {
            case "unusable": world.Unusable.UnionWith(world.Rights.Select(r => r.Id)); break;
            case "secure or restricted document": world.Filing = new IntakeFilingAnswer.No(); break;
            case "pair to repair": world.Filing = new IntakeFilingAnswer.No(("sprk_project", Guid.NewGuid())); break;
            case "stricter document": world.Filing = new IntakeFilingAnswer.Yes(Limited); break;
            case "right of an unknown level": Level(999); break;
            case "restricted right": Level(Restricted); break;
            case "closed right":
                for (var i = 0; i < world.Rights.Count; i++)
                    world.Rights[i] = world.Rights[i] with { Active = false };
                break;
            default: throw new ArgumentOutOfRangeException(nameof(way), way, null);
        }
    }

    /// <summary>
    /// The whole answer, the staged result and the log are those of a document whose numbers and references no right holds: with a number that is
    /// labelled, one that is not, one of two rights, and two numbers of one right.
    /// </summary>
    [Theory]
    [MemberData(nameof(WaysARightMayNotBeUsed))]
    public async Task ARightThatMayNotBeUsed_LeavesNoTrace(string way)
    {
        var text = Line(1) + "\n" + Line(2) + "\nUS Patent No. 99,000,111\n99/000,003\nYour ref: P2099-0004\n" + Line(5);

        async Task<(string Staged, IntakeHarnessPersistResult Result, IReadOnlyList<string> Logs)> Run(bool hasRights)
        {
            var world = new DocketingWorld(text);
            if (hasRights)
            {
                world.Add(new DocketingWorld.Right(Guid.NewGuid(), Norm(1), "99000111") { HasNumberForms = true });
                world.Add(app: Norm(2));
                world.Add(app: Norm(2));
                world.Add(app: Norm(3));
                world.Add(reference: "P2099-0004");
                for (var i = 0; i < 11; i++)
                    world.Add(app: Norm(5));
                Forbid(world, way);
            }

            var match = await world.RunMatchAsync();
            var result = await world.PersistAsync(match);
            world.Store.All.Should().BeEmpty();
            return (world.Json(match), result, [.. world.Logs.Where(l => !l.StartsWith("Docketing: the filing of document", StringComparison.Ordinal))]);
        }

        (await Run(hasRights: true)).Should().BeEquivalentTo(await Run(hasRights: false), o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task APairToRepair_IsLoggedWithTheDocumentOnly()
    {
        var world = World();
        var record = Guid.NewGuid();
        world.Filing = new IntakeFilingAnswer.No(("sprk_project", record));

        await world.RunMatchAsync();

        world.Logs.Should().ContainSingle(l => l.Contains("has to be repaired") && l.Contains(DocketingWorld.DocumentId.ToString()));
        world.Logs.Should().NotContain(l => l.Contains(record.ToString()));
    }

    /// <summary>What changed between the two steps counts, and it hides every other reason.</summary>
    [Theory]
    [MemberData(nameof(WaysARightMayNotBeUsed))]
    public async Task ARightThatMayNoLongerBeUsed_IsNotFound_WhateverElseIsToBeSaid(string way)
    {
        var world = World();
        var match = await MixedAsync(world);
        Decide(world, world.Rights[0].Id);
        Forbid(world, way);
        world.Logs.Clear();

        var result = await world.PersistAsync(match);

        result.UnplacedItems.Should().Equal(Enumerable.Range(1, 5).Select(n => Unplaced(n, IntakeUnplacedReasons.RightNotFound)).Append(Unplaced(6, IntakeUnplacedReasons.NotReadWhole)));
        world.Store.All.Should().ContainSingle().Which.Sources.Should().ContainSingle();
        world.Logs.Should().NotBeEmpty().And.NotContain(line => world.Rights.Any(r => line.Contains(r.Id.ToString())));
    }

    /// <summary>More rights carry an earlier reference than are read: the one that was read may not be the only holder.</summary>
    [Fact]
    public async Task OneHolderInACutOffListOfEarlierReferences_IsNotTaken()
    {
        var world = new DocketingWorld(Head + "Your ref: P2098-0001");
        world.Add(new DocketingWorld.Right(Guid.NewGuid()) { Alias = "P2098-0001" });
        for (var i = 0; i < 500; i++)
            world.Add(new DocketingWorld.Right(Guid.NewGuid()) { Alias = $"P1999-{i:D4}" });

        (await world.RunAsync()).UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.RightNotFound));
        world.Store.All.Should().BeEmpty();

        world.Rights.RemoveAt(world.Rights.Count - 1);
        (await world.RunAsync()).NothingToReturn.Should().BeTrue();
    }

    [Fact]
    public async Task OfSeveralRights_OneThatIsLeftAtPersist_IsNotTaken()
    {
        var world = World();
        world.Add(app: Norm(1));
        var other = world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();
        world.Unusable.Add(other.Id);

        (await world.PersistAsync(match)).UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.RightNotFound));
        world.Store.All.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Standard, null, true)]
    [InlineData(Standard, Standard, true)]
    [InlineData(Standard, Limited, true)]
    [InlineData(Limited, Limited, true)]
    [InlineData(Limited, Standard, false)]
    [InlineData(Limited, null, false)]
    [InlineData(Restricted, Limited, false)]
    public async Task TheRightsOwnLevelHasToBeAsStrictAsTheDocuments(int document, int? right, bool isFiled)
    {
        var world = World();
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), Norm(1)) { Level = right });
        world.Filing = new IntakeFilingAnswer.Yes(document);

        var result = await world.RunAsync();

        world.Store.All.Count.Should().Be(isFiled ? 1 : 0);
        result.UnplacedItems.Should().Equal(isFiled ? [] : [Unplaced(1, IntakeUnplacedReasons.RightNotFound)]);
    }

    [Theory]
    [InlineData(10, 2, IntakeUnplacedReasons.RightAmbiguous)]
    [InlineData(11, 11, IntakeUnplacedReasons.RightAmbiguous)]
    [InlineData(11, 2, IntakeUnplacedReasons.RightAmbiguous)]
    [InlineData(11, 1, IntakeUnplacedReasons.RightNotFound)]
    [InlineData(11, 0, IntakeUnplacedReasons.RightNotFound)]
    [InlineData(10, 1, null)]
    public async Task ManyHolders_OfANumberOrAReference_AreJudgedByTheUsableOnes(int holders, int usable, string? reason)
    {
        foreach (var byReference in new[] { false, true })
        {
            var world = byReference
                ? new DocketingWorld(Head + "Your ref: P2099-0001")
                : World();
            for (var i = 0; i < holders; i++)
            {
                var right = world.Add(app: byReference ? null : Norm(1), reference: byReference ? "P2099-0001" : null);
                if (i >= usable)
                    world.Unusable.Add(right.Id);
            }

            (await world.RunAsync()).UnplacedItems.Should().Equal(reason is null ? [] : [Unplaced(1, reason)]);
            world.Store.All.Count.Should().Be(reason is null ? 1 : 0);
        }
    }

    [Fact]
    public async Task AFilingThatCannotBeTold_Throws_BeforeTheTextIsRead()
    {
        var world = World();
        world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();
        world.Queries.Clear();
        world.Reads.Clear();

        var atMatch = async () => await world.RunMatchAsync();
        var atPersist = async () => await world.PersistAsync(match);

        world.Filing = new IntakeFilingAnswer.NotTold();
        foreach (var step in new Func<Task>[] { atMatch, atPersist })
            (await step.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be($"How document {DocketingWorld.DocumentId:D} is filed cannot be told.");
        world.FilingQuestion = (_, _) => throw new TimeoutException();
        foreach (var step in new Func<Task>[] { atMatch, atPersist })
            await step.Should().ThrowAsync<TimeoutException>();
        world.Queries.Should().BeEmpty();
        world.Reads.Should().OnlyContain(table => table == "sprk_document");
        world.Store.All.Should().BeEmpty();
    }

    /// <summary>Gone means gone whatever the document named: nothing of it is asked or looked up.</summary>
    [Fact]
    public async Task ADeletedDocument_IsOneItemForAPerson()
    {
        var world = World();
        world.Add(app: Norm(1));
        world.DocumentFault = DocketingWorld.Gone();
        world.Filing = new IntakeFilingAnswer.NotTold();

        var result = await world.RunAsync();

        result.UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.NotReadWhole));
        result.ResultIdsByKind.Should().BeEmpty();
        (world.FilingAsked, world.UsableAsked.Count, world.Queries.Count).Should().Be((0, 0, 0));
        world.Reads.Should().Equal("sprk_document");
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("time-out")]
    [InlineData("empty answer")]
    public async Task ADocumentRowThatCannotBeRead_IsNotGone(string fault)
    {
        var world = World();
        world.HasCreatedDate = fault != "empty answer";
        world.DocumentFault = fault switch
        {
            "forbidden" => new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220960 }, "forbidden"),
            "time-out" => new TimeoutException(),
            _ => null,
        };

        var match = async () => await world.RunMatchAsync();

        await match.Should().ThrowAsync<Exception>();
        world.FilingAsked.Should().Be(0);
    }

    [Fact]
    public async Task ADocumentDeletedWhileItIsRead_Throws_AndTheNextTryGivesTheItem()
    {
        var world = World();
        world.FilingQuestion = (_, _) =>
        {
            world.DocumentFault = DocketingWorld.Gone();
            return Task.FromResult<IntakeFilingAnswer>(new IntakeFilingAnswer.NotTold());
        };

        var match = async () => await world.RunMatchAsync();

        await match.Should().ThrowAsync<InvalidOperationException>();
        (await world.RunAsync()).UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.NotReadWhole));
    }

    [Fact]
    public async Task HowTheDocumentIsFiled_IsAskedAtPersist_WhenAnItemNamesARight()
    {
        var world = World();
        world.Filing = new IntakeFilingAnswer.NotTold();

        await world.PersistAsync(await world.StageAsync(Without(IntakeUnplacedReasons.RightNotFound), Without(IntakeUnplacedReasons.NotReadWhole)));
        world.FilingAsked.Should().Be(0);

        var ambiguous = await world.StageAsync(Without(IntakeUnplacedReasons.RightAmbiguous, Guid.NewGuid(), Guid.NewGuid()));
        var persist = async () => await world.PersistAsync(ambiguous);
        await persist.Should().ThrowAsync<InvalidOperationException>();
        world.FilingAsked.Should().Be(1);
    }

    /// <summary>A masked level reads as empty, and empty counts as Standard: both steps stop before a right is looked up.</summary>
    [Fact]
    public async Task LevelsThatCannotBeRead_Throw()
    {
        var world = World();
        world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();
        world.ProtectionIsReadable = false;
        world.Queries.Clear();

        var atMatch = async () => await world.RunMatchAsync();
        var atPersist = async () => await world.PersistAsync(match);

        foreach (var step in new Func<Task>[] { atMatch, atPersist })
            await step.Should().ThrowAsync<InvalidOperationException>();
        world.Queries.Should().BeEmpty();
        world.Store.All.Should().BeEmpty();
    }

    /// <summary>The columns that decide whether a right may be used. Each one alone stops docketing while it cannot be told that it is read.</summary>
    public static TheoryData<string, string> ProtectionColumns => new()
    {
        { "sprk_ipright", "sprk_accesspermission" },
        { "sprk_ipright", "sprk_issecure" },
        { "sprk_ipright", "sprk_familyid" },
        { "sprk_ipright", "sprk_regardingipfamily" },
        { "sprk_ipright", "sprk_parentrightid" },
        { "sprk_ipfamily", "sprk_accesspermission" },
        { "sprk_ipfamily", "sprk_issecure" },
    };

    [Theory]
    [MemberData(nameof(ProtectionColumns))]
    public async Task Protection_IsReadable_OnlyWhenEveryColumnIs(string table, string column)
    {
        var entities = new Mock<IGenericEntityService>();
        Task<bool> Asked() => DocketingAccess.ProtectionIsReadableAsync(entities.Object, NullLogger.Instance, CancellationToken.None);

        DocketingWorld.SetUpProtection(entities);
        (await Asked()).Should().BeTrue();
        foreach (bool? isSecured in new bool?[] { true, null })
        {
            DocketingWorld.SetUpProtection(entities, except: (table, column, new ColumnMetadata(column, "Picklist", true, isSecured, null)));
            (await Asked()).Should().BeFalse("nothing proves the read");
        }

        DocketingWorld.SetUpProtection(entities, except: (table, column, null));
        (await Asked()).Should().BeFalse("the column is not there");
    }

    /// <summary>The items it had are not kept: how the document was filed can no longer be told.</summary>
    [Fact]
    public async Task ADocumentDeletedAfterTheMatch_IsOneItemForAPerson()
    {
        var world = World();
        world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();
        world.DocumentFault = DocketingWorld.Gone();
        world.Filing = new IntakeFilingAnswer.NotTold();

        var result = await world.PersistAsync(match);

        result.UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.NotReadWhole));
        world.Store.All.Should().BeEmpty();
        world.DocumentFault = new TimeoutException();
        var persist = async () => await world.PersistAsync(match);
        await persist.Should().ThrowAsync<TimeoutException>("only a deleted document is gone");
    }

    [Fact]
    public async Task AFaultOfTheLevelRead_ThrowsAndFilesNothing()
    {
        var world = World();
        var match = await world.StageAsync(Whole(world.Add(app: Norm(1)).Id), Whole(world.Add(app: Norm(2)).Id));
        world.FaultingTable = "sprk_ipright";

        var persist = async () => await world.PersistAsync(match);

        await persist.Should().ThrowAsync<TimeoutException>();
        world.Store.All.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepeat_ChangesNothingAndAnswersTheSame()
    {
        var world = World();
        var match = await world.StageAsync(
            Whole(world.Add(app: Norm(1)).Id), Whole(world.Add(app: Norm(2)).Id), Without(IntakeUnplacedReasons.RightNotFound));
        var first = await world.PersistAsync(match);

        (await world.PersistAsync(match)).Should().BeEquivalentTo(first);
        foreach (var candidate in world.Store.All)
            world.Store.Mutate(candidate.Id, c => c with { State = CandidateState.Dismissed, DispositionedBy = Guid.NewGuid(), DispositionedAt = DateTimeOffset.UnixEpoch });
        (await world.PersistAsync(match)).Should().BeEquivalentTo(first, "a person decided what this document had filed");

        (world.Store.Creates, world.Store.Replaces).Should().Be((2, 0));
    }

    [Fact]
    public async Task AFaultOfTheSecondSubmit_IsRepairedByTheRepeat()
    {
        var world = World();
        var match = await world.StageAsync([.. Enumerable.Range(1, 3).Select(n => Whole(world.Add(app: Norm(n)).Id))]);
        Decide(world, world.Rights[2].Id);
        var creates = 0;
        world.Store.BeforeCreate = _ =>
        {
            if (++creates == 2)
                throw new TimeoutException("PRIVATE");
        };

        var persist = async () => await world.PersistAsync(match);

        (await persist.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().NotContain("PRIVATE");
        world.Store.All.Should().HaveCount(2);

        var result = await world.PersistAsync(match);

        result.ResultIdsByKind.Should().HaveCount(2);
        result.UnplacedItems.Should().Equal(Unplaced(3, IntakeUnplacedReasons.AlreadyDecided));
        (await world.PersistAsync(match)).Should().BeEquivalentTo(result);
        world.Store.All.Should().HaveCount(3);
    }

    public static TheoryData<string> Decisions => new() { "confirmed", "corrected", "dismissed" };

    private static Guid Decide(DocketingWorld world, Guid right, string decision = "dismissed")
    {
        var id = Guid.NewGuid();
        world.Store.Put(new DocketCandidate
        {
            Id = id,
            RightId = right,
            Resolution = new CandidateResolution(Ctnf, ResolutionMethod.Code),
            OfficeDate = OfficeDate,
            Band = ConfidenceBand.Red,
            Sources = [new CandidateSource(CandidateChannel.Request, "document:another", FiledOn)],
            State = decision switch { "confirmed" => CandidateState.Confirmed, "corrected" => CandidateState.Corrected, "dismissed" => CandidateState.Dismissed, _ => CandidateState.Pending },
            DispositionedBy = decision == "pending" ? null : Guid.NewGuid(),
            DispositionedAt = decision == "pending" ? null : DateTimeOffset.UnixEpoch,
            Version = 1,
        });
        return id;
    }

    [Theory]
    [MemberData(nameof(Decisions))]
    public async Task WhatAPersonHadDecided_GetsTheSourceAndIsSaid(string decision)
    {
        var world = World();
        var id = Decide(world, world.Add(app: Norm(1)).Id, decision);
        var state = world.Store.All[0].State;
        var match = await world.RunMatchAsync();

        for (var call = 0; call < 2; call++)
        {
            var result = await world.PersistAsync(match);
            result.UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.AlreadyDecided));
            result.ResultIdsByKind.Should().BeEmpty();
        }

        var candidate = world.Store.All.Should().ContainSingle().Subject;
        candidate.Id.Should().Be(id);
        candidate.State.Should().Be(state);
        candidate.Sources.Should().HaveCount(2);
    }

    /// <summary>A person corrected the office date: the letter still names the one the candidate was filed under.</summary>
    [Fact]
    public async Task WhatAPersonCorrectedToAnotherDate_IsSaidToo()
    {
        var world = World();
        var id = Decide(world, world.Add(app: Norm(1)).Id, "corrected");
        world.Store.Mutate(id, c => c with { Original = c, OfficeDate = OfficeDate.AddDays(-7) });

        var result = await world.RunAsync();

        result.UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.AlreadyDecided));
        world.Store.All.Should().ContainSingle().Which.Id.Should().Be(id);
    }

    [Fact]
    public async Task APersonWhoDecidesBetweenTwoCalls_OnWhatAnotherSourceFiled_IsSaidAtTheRepeat()
    {
        var world = World();
        var id = Decide(world, world.Add(app: Norm(1)).Id, "pending");
        var match = await world.RunMatchAsync();
        (await world.PersistAsync(match)).ResultIdsByKind.Values.Should().Equal(id);
        world.Store.Mutate(id, c => c with { State = CandidateState.Dismissed, DispositionedBy = Guid.NewGuid(), DispositionedAt = DateTimeOffset.UnixEpoch });

        (await world.PersistAsync(match)).UnplacedItems.Should().Equal(Unplaced(1, IntakeUnplacedReasons.AlreadyDecided));
        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task TheHarnessRunsItsOneStep()
    {
        var world = World();
        world.Add(app: Norm(1));
        var harness = world.Harness();

        var step = harness.Steps.Should().ContainSingle().Subject;
        var outcome = await harness.RunStepAsync(step, DocketingWorld.Request(), new Dictionary<string, IntakeHarnessResultReference>(), CancellationToken.None);

        (await world.PersistAsync(outcome)).NothingToReturn.Should().BeTrue();
    }

    [Fact]
    public async Task WhatStillWaits_GetsTheSourceAndIsFiled()
    {
        var world = World();
        var id = Decide(world, world.Add(app: Norm(1)).Id, "pending");

        var result = await world.RunAsync();

        result.NothingToReturn.Should().BeTrue();
        result.ResultIdsByKind.Values.Should().Equal(id);
        world.Store.All.Should().ContainSingle().Which.Sources.Should().HaveCount(2);
    }

    [Fact]
    public async Task CandidatesThatAreNotStored_Throw()
    {
        var world = World();
        world.Add(app: Norm(1));
        world.OtherStore = new UnavailableCandidateStore();

        var persist = async () => await world.RunAsync();

        await persist.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task WithCandidatesOff_TheMatchStepIsHeld()
    {
        var world = World();
        world.CandidatesAreStored = false;

        var outcome = await world.RunMatchAsync();

        outcome.HoldCode.Should().Be(DocketingReasons.CandidatesOff);
        world.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallWithMoreThanOneDocument_IsNotTaken()
    {
        var world = World();
        world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();
        var two = DocketingWorld.Request() with
        {
            Content = [new IntakeContentReference { DocumentId = DocketingWorld.DocumentId }, new IntakeContentReference { DocumentId = Guid.NewGuid() }],
        };

        (await world.RunMatchAsync(two)).HoldCode.Should().Be(IntakeRunCodes.ContentInvalid);
        var persist = async () => await world.PersistAsync(match, two);
        await persist.Should().ThrowAsync<InvalidOperationException>();
        world.Store.All.Should().BeEmpty();
    }

    [Fact]
    public async Task TheMatchOfAnotherDocumentOrSubject_IsNotPersisted()
    {
        var world = World();
        world.Add(app: Norm(1));
        var match = await world.RunMatchAsync();

        foreach (var request in new[]
        {
            DocketingWorld.Request() with { Content = [new IntakeContentReference { DocumentId = Guid.NewGuid() }] },
            DocketingWorld.Request() with { Subject = 1 },
        })
        {
            var persist = async () => await world.PersistAsync(match, request);
            await persist.Should().ThrowAsync<InvalidOperationException>();
        }

        world.Store.All.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondDocumentOfTheRequest_IsPersistedFromItsOwnMatch()
    {
        var world = World();
        world.Add(app: Norm(1));
        var second = DocketingWorld.Request() with { Subject = 1 };

        var result = await world.PersistAsync(await world.RunMatchAsync(second), second);

        result.NothingToReturn.Should().BeTrue();
        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task ADocumentGivesAtMostItsLimitOfItems()
    {
        var world = new DocketingWorld(string.Join('\n', Enumerable.Range(1, 7).Select(Line)
            .Concat(Enumerable.Range(1, 8).Select(n => $"Application No. 99-000-10{n}"))
            .Concat(Enumerable.Range(1, 8).Select(n => $"99/000,20{n}"))
            .Concat(Enumerable.Range(1, 8).Select(n => $"Your ref: P2099-000{n}"))));
        for (var n = 1; n <= 8; n++)
            world.Add(app: $"9900020{n}");

        var result = await world.RunAsync();

        result.UnplacedItems.Should().HaveCount(DocketingResult.MaxItems + 1);
        result.UnplacedItems.Select(i => i.Number).Should().Equal(Enumerable.Range(1, result.UnplacedItems.Count));
        result.UnplacedItems[^1].Code.Should().Be(IntakeUnplacedReasons.NotReadWhole);
    }

    [Theory]
    [InlineData("docketing", true)]
    [InlineData("Docketing", true)]
    [InlineData("nda", false)]
    public void TheHarnessTakesItsOwnRequestTypeOnly(string type, bool isTaken) =>
        World().Harness().CanHandle(new IntakeHarnessRoute(type, null)).Should().Be(isTaken);

    /// <summary>The real filing question over the real container rules: a submitted document is filed on its request and on nothing else.</summary>
    [Theory]
    [InlineData(null, null, true, false)]
    [InlineData(Limited, null, false, false)]
    [InlineData(Limited, Limited, true, false)]
    [InlineData(Restricted, Limited, false, false)]
    [InlineData(null, null, true, true)]
    [InlineData(Restricted, Limited, false, true)]
    public async Task ADocumentOnItsRequest_IsJudgedByTheRequest(int? request, int? right, bool isFiled, bool isFromAnEmail)
    {
        var filed = new SubmitAsRequestWorld();
        var requestId = Guid.NewGuid();
        var row = new Entity(IntakeRunStore.RequestEntity, requestId) { ["statecode"] = new OptionSetValue(0) };
        if (request is { } level)
            row[InheritedAccessPermission.Column] = new OptionSetValue(level);
        if (isFromAnEmail)
        {
            // The request names its email, and the email names the request.
            row["sprk_regardingcommunication"] = new EntityReference(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email);
            filed.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, IntakeMailboxStep.CommunicationRequest, new EntityReference(IntakeRunStore.RequestEntity, requestId));
        }

        filed.Dataverse.Seed(row);
        filed.SeedDocument(DocketingWorld.DocumentId, "letter.pdf");
        filed.Set(IntakeRunStore.DocumentEntity, DocketingWorld.DocumentId, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, requestId));
        var world = World();
        world.Add(new DocketingWorld.Right(Guid.NewGuid(), Norm(1)) { Level = right });
        world.FilingQuestion = (id, ct) => filed.Filing().AskDocumentAsync(id, ct);

        var result = await world.RunAsync();

        world.Store.All.Count.Should().Be(isFiled ? 1 : 0);
        result.UnplacedItems.Should().Equal(isFiled ? [] : [Unplaced(1, IntakeUnplacedReasons.RightNotFound)]);
    }
}
