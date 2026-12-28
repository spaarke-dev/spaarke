using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Tracking;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Match = System.Text.RegularExpressions.Match;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// intake-pipeline-r1 task 040: a rung reports (<see cref="AssociationContext.ReportFailedLookup"/>) that its matches are not all there
/// are, and does not report when nothing was left out. The REAL rungs run; Dataverse, the record search and the token signer's key are
/// doubled. <see cref="IpOfficeNumberRung"/> is in <see cref="IpOfficeNumberRungTests"/>.
/// </summary>
public sealed class AssociationFailedLookupReportTests
{
    private sealed record Case(IAssociationRung Rung, NormalizedMessage Message, AssociationContext? Context = null);

    private static readonly FixedKeyTrackingTokenSigner Signer = new(FixedKeyTrackingTokenSigner.KeyA);

    // ── The cases ────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, Func<Task<Case>>> LeftOut = new()
    {
        ["affinity: the store cannot be read"] = () => Done(Affinity(fails: true)),
        ["affinity: a second record"] = () => Done(Remembering([(MatterA, "Sender"), (MatterB, "Domain")])),
        ["affinity: a second record, after every row of the first"] =
            () => Done(Remembering([(MatterA, "Sender"), (MatterA, "Domain"), (MatterA, "Keyword"), (MatterA, "Participants"), (MatterB, "Sender")])),
        ["affinity: a full page of one record"] = () => Done(Remembering(Enumerable.Repeat((MatterA, "Sender"), 30).ToArray())),
        ["affinity: a row without a record"] = () => Done(Remembering([("", "Sender")])),
        ["affinity: a record without a regarding field"] = () => Done(Affinity(fails: false, remembers: "sprk_agreement")),
        ["attachment documents: the query fails"] = () => Done(AttachmentDocuments(files: 1, documents: null)),
        ["attachment documents: an 11th file name"] = () => Done(AttachmentDocuments(files: 11, documents: [])),
        ["attachment documents: a 26th document"] = () => Done(AttachmentDocuments(files: 1, documents: MatterDocuments(26))),
        ["attachment documents: a linked record without a regarding field"] = () => Done(AttachmentDocuments(files: 1,
            documents: [Document(("sprk_matter", "sprk_matter")), Document(("sprk_relatedipright", "sprk_ipright"))])),
        ["contact names: a 26th contact"] = () => Done(ContactNames(10, 10, 6)),
        ["contact names: the scan times out"] = () => Done(new Case(
            new ContactNameMatchRung(Mock.Of<ICommunicationDataverseService>(),
                Options.Create(new ContactNameMatchOptions { MaxTextChars = int.MaxValue }), NullLogger<ContactNameMatchRung>.Instance),
            Mail(body: string.Concat(Enumerable.Repeat("Aa-", 60_000))))),
        ["identifiers: the record types cannot be read"] = () => Done(Identifiers(tokens: 1, rosterFails: true)),
        ["identifiers: a number query fails"] = () => Done(Identifiers(tokens: 1, queryFails: true)),
        ["identifiers: a 26th number"] = () => Done(Identifiers(tokens: 26)),
        ["identifiers: a 26th number, in a later text"] = () => Done(Identifiers(tokens: 25, subject: "about 987654")),
        ["matter numbers: a second matter, by the subject"] = () => Done(MatterNumber(alias: false, matters: 2)),
        ["matter numbers: a second matter, by the MAT- form"] = () => Done(MatterNumber(alias: false, matters: 2, storedAs: "MAT-4711")),
        ["matter numbers: a second matter, by the address"] = () => Done(MatterNumber(alias: true, matters: 2)),
        ["matter numbers: a second matter, by the address and the MAT- form"] =
            () => Done(MatterNumber(alias: true, matters: 2, storedAs: "MAT-4711")),
        ["matter numbers: a further number in the same notation"] = () => Done(MatterNumber(alias: false, matters: 1, subject: "MAT-4711 and MAT-4712")),
        ["matter numbers: a further number in another notation"] = () => Done(MatterNumber(alias: false, matters: 1, subject: "MAT-4711, Matter #4712")),
        ["matter numbers: a further number, and no matter has the first"] =
            () => Done(MatterNumber(alias: false, matters: 0, subject: "MAT-4711 and MAT-4712")),
        ["matter numbers: a matter with each form, by the subject"] = () => Done(BothForms(alias: false, sameMatter: false)),
        ["matter numbers: a matter with each form, by the address"] = () => Done(BothForms(alias: true, sameMatter: false)),
        ["matter numbers: the second form's look-up fails, by the subject"] = () => Done(SecondFormFails(alias: false)),
        ["matter numbers: the second form's look-up fails, by the address"] = () => Done(SecondFormFails(alias: true)),
        ["participants: a second contact with the sender's address"] = () => Done(Known("contact", "counsel@firm.example", rows: 2)),
        ["participants: a second contact with a recipient's address"] = () => Done(Known("contact", "person@other.example", rows: 2)),
        ["participants: a second organization with the domain"] = () => Done(Known("sprk_organization", "firm.example", rows: 2)),
        ["participants: a second account with the domain"] = () => Done(Known("account", "firm.example", rows: 2)),
        ["participants: a 26th recipient"] = () => Done(Participants(recipients: 26, memberships: [])),
        ["participants: a sender's record without a regarding field"] = () => Done(Participants(recipients: 0, memberships: ["sprk_matter", "sprk_agreement"])),
        ["participants: a recipient's record without a regarding field"] =
            () => Done(Participants(recipients: 1, memberships: ["sprk_matter", "sprk_agreement"], senderIsKnown: false)),
        ["record names: a 21st reference number"] = () => Done(RecordNames(references: 21, named: 0)),
        ["record names: a 26th record with one of the numbers"] = () => Done(RecordNames(references: 1, named: 0, withTheNumbers: 26)),
        ["record names: an 11th verified record"] = () => Done(RecordNames(references: 0, named: 11)),
        ["semantic: the search used keywords alone"] = () => Done(Semantic(RecordHybridSearchMode.KeywordOnly, 0.7)),
        ["semantic: a sixth candidate at the floor"] = () => Done(Semantic(RecordHybridSearchMode.Rrf, 0.9, 0.9, 0.8, 0.8, 0.7, 0.50)),
        ["tokens: the signature cannot be checked"] = () => Done(TokenThatCannotBeChecked()),
        ["tokens: the signature is not valid"] = async () => Tokens(await new FixedKeyTrackingTokenSigner(FixedKeyTrackingTokenSigner.KeyB)
            .SignAsync("sprk_matter", Guid.NewGuid(), null, DateTimeOffset.UtcNow)),
        ["tokens: a signed record without a regarding field"] = async () => Tokens(await SignedAsync("sprk_agreement")),
        ["tokens: a 26th token"] = async () => Tokens(await SignedAsync(26)),
        ["tokens: a 26th token, in the html"] = async () => Tokens(await SignedAsync(25), html: await SignedAsync("sprk_matter")),
        ["tokens: a 26th plain reference"] = () => Done(Tokens(References(1, 26))),
        ["tokens: a 26th plain reference, in the html"] = () => Done(Tokens(References(1, 25), html: References(26, 1))),
    };

    private static readonly Dictionary<string, Func<Task<Case>>> NothingLeftOut = new()
    {
        ["affinity"] = () => Done(Affinity(fails: false)),
        ["affinity: a matter"] = () => Done(Affinity(fails: false, remembers: "sprk_matter")),
        ["affinity: one record, remembered by every signal"] =
            () => Done(Remembering([(MatterA, "Sender"), (MatterA.ToUpperInvariant(), "Domain"), (MatterA, "Keyword"), (MatterA, "Participants")])),
        ["matter numbers: one matter, by the subject"] = () => Done(MatterNumber(alias: false, matters: 1)),
        ["matter numbers: one matter, by the address"] = () => Done(MatterNumber(alias: true, matters: 1, storedAs: "MAT-4711")),
        ["matter numbers: one number twice"] = () => Done(MatterNumber(alias: false, matters: 1, subject: "MAT-4711 (was: mat-4711)")),
        ["matter numbers: one number in three notations"] =
            () => Done(MatterNumber(alias: false, matters: 1, subject: "MAT-4711 / Matter #4711 [MATTER:4711]")),
        ["matter numbers: two numbers, each looked up"] = () => Done(MatterNumber(alias: false, matters: 1, storedAs: "4712", subject: "MAT-4711 / SPRK-4712")),
        ["matter numbers: no number"] = () => Done(MatterNumber(alias: false, matters: 1, subject: "about the matter")),
        ["matter numbers: one matter answers to both forms, by the subject"] = () => Done(BothForms(alias: false, sameMatter: true)),
        ["matter numbers: one matter answers to both forms, by the address"] = () => Done(BothForms(alias: true, sameMatter: true)),
        ["participants: one contact with the sender's address"] = () => Done(Known("contact", "counsel@firm.example", rows: 1)),
        ["participants: one contact with a recipient's address"] = () => Done(Known("contact", "person@other.example", rows: 1)),
        ["participants: one organization with the domain"] = () => Done(Known("sprk_organization", "firm.example", rows: 1)),
        ["participants: one account with the domain"] = () => Done(Known("account", "firm.example", rows: 1)),
        ["attachment documents: 10 names, one of them twice, and a short one"] = () => Done(AttachmentDocuments(files: 10, documents: [], repeat: true)),
        ["attachment documents: 25 documents"] = () => Done(AttachmentDocuments(files: 1, documents: MatterDocuments(25))),
        ["contact names: 25 contacts"] = () => Done(ContactNames(10, 10, 5)),
        ["identifiers: 25 numbers, one of them twice"] = () => Done(Identifiers(tokens: 25, subject: "MAT-10001")),
        ["participants: 25 recipients, the sender and one of them twice"] = () => Done(Participants(recipients: 25, memberships: ["sprk_matter"], repeat: true)),
        ["record names: 20 reference numbers, one of them twice"] = () => Done(RecordNames(references: 20, named: 0, repeat: true)),
        ["record names: 25 records with one of the numbers"] = () => Done(RecordNames(references: 1, named: 0, withTheNumbers: 25)),
        ["record names: 10 verified records"] = () => Done(RecordNames(references: 0, named: 10)),
        ["semantic: five candidates, and one under the floor"] = () => Done(Semantic(RecordHybridSearchMode.Rrf, 0.9, 0.9, 0.8, 0.8, 0.7, 0.49)),
        ["tokens: 25 tokens, one of them twice"] = async () =>
        {
            var tokens = await SignedAsync(25);
            return Tokens(tokens, html: tokens);
        },
        ["tokens: 25 plain references, one of them twice"] = () => Done(Tokens(References(1, 25), html: References(1, 25))),
    };

    public static TheoryData<string> LeftOutCases => new(LeftOut.Keys);
    public static TheoryData<string> NothingLeftOutCases => new(NothingLeftOut.Keys);

    [Theory]
    [MemberData(nameof(LeftOutCases))]
    public async Task ARungThatLeftSomethingOut_ReportsIt(string name) => (await ReportsAsync(await LeftOut[name]())).Should().Be(1);

    [Theory]
    [MemberData(nameof(NothingLeftOutCases))]
    public async Task ARungThatLeftNothingOut_ReportsNothing(string name) => (await ReportsAsync(await NothingLeftOut[name]())).Should().Be(0);

    private static async Task<int> ReportsAsync(Case c)
    {
        var reports = 0;
        var context = (c.Context ?? new AssociationContext()) with { ReportFailedLookup = () => reports++ };
        await c.Rung.EvaluateAsync(c.Message, context, CancellationToken.None);
        return reports;
    }

    /// <summary>A report changes no match: what a cap keeps is what it kept before.</summary>
    [Fact]
    public async Task ACapThatIsPassed_StillKeepsTheSameMatches()
    {
        var c = AttachmentDocuments(files: 1, documents: MatterDocuments(26));
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None)).Should().HaveCount(25);
        c = RecordNames(references: 0, named: 11);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None)).Should().HaveCount(10);
        c = Semantic(RecordHybridSearchMode.Rrf, 0.9, 0.9, 0.8, 0.8, 0.7, 0.6);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None)).Select(m => m.Confidence)
            .Should().Equal(0.8, 0.8, 0.8, 0.8, 0.7);
        c = MatterNumber(alias: false, matters: 2);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None)).Should().ContainSingle();
        c = Remembering([(MatterA, "Sender"), (MatterB, "Domain")]);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None))
            .Should().ContainSingle().Which.Target!.Id.Should().Be(Guid.Parse(MatterA));
        c = Tokens(await SignedAsync(26));
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None)).Should().HaveCount(25);
    }

    /// <summary>
    /// The patterns' time limit cannot be reached with a text of a reasonable size (only the contact names' and the office numbers' can, and
    /// those have a case of their own), so the source is read: each rung that goes on after a timeout reports it.
    /// </summary>
    [Fact]
    public void EveryRungThatGoesOnAfterAPatternTimedOut_ReportsIt()
    {
        var silent = new List<string>();
        var found = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(EngineFolder(), "Rungs"), "*.cs"))
        {
            foreach (Match handler in Regex.Matches(File.ReadAllText(file), @"catch \(RegexMatchTimeoutException\)\s*\{(?<body>[^}]*)\}"))
            {
                found++;
                if (!Regex.IsMatch(handler.Groups["body"].Value, @"^\s*(?:context\.R|r)eportFailedLookup\?\.Invoke\(\);", RegexOptions.Multiline))
                    silent.Add($"{Path.GetFileName(file)} at {handler.Index}");
            }
        }

        found.Should().Be(Directory.GetFiles(Path.Combine(EngineFolder(), "Rungs"), "*.cs")
            .Sum(f => Regex.Matches(File.ReadAllText(f), "RegexMatchTimeoutException").Count), "every handler was read");
        found.Should().BeGreaterThanOrEqualTo(9);
        silent.Should().BeEmpty();
    }

    /// <summary>A candidate under 0.50 is not listed on the trail and is not reported, so no rung may propose a record under it by default.</summary>
    [Fact]
    public void NoRungsDefaultConfidence_IsUnderTheFloorOfTheTrail()
    {
        var rungs = Directory.GetFiles(Path.Combine(EngineFolder(), "Rungs"), "*.cs");
        var detectors = Directory.GetFiles(Path.Combine(EngineFolder(), "Detectors"), "*.cs");
        var constants = rungs.Concat(detectors).SelectMany(file => Regex
                .Matches(File.ReadAllText(file), @"(?:const double \w+|\bConfidence) = (?<value>\d+(?:\.\d+)?)[;,]")
                .Select(m => (Where: Path.GetFileName(file), Value: double.Parse(m.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture))))
            .ToList();
        var (names, contacts, semantic) = (new RecordNameMatchOptions(), new ContactNameMatchOptions(), new SemanticMatchOptions());
        (string Where, double Value)[] options =
        [
            ("RecordNameMatch", names.NumberConfidence), ("RecordNameMatch", names.BodyNumberConfidence),
            ("RecordNameMatch", names.AttachmentNumberConfidence), ("RecordNameMatch", names.SubjectNameConfidence),
            ("RecordNameMatch", names.BodyNameConfidence), ("RecordNameMatch", names.AttachmentNameConfidence),
            ("ContactNameMatch", contacts.SubjectNameConfidence), ("ContactNameMatch", contacts.BodyNameConfidence),
            ("ContactNameMatch", contacts.AttachmentNameConfidence),
            ("SemanticMatch", semantic.MinScore), ("SemanticMatch", semantic.ScoreCeiling),
            ("Affinity", new AffinityOptions().SuggestConfidence),
        ];

        // A rung whose confidence is neither a constant in its file nor one of the options above would escape this test.
        var withoutAConstant = rungs.Where(f => File.ReadAllText(f).Contains(": IAssociationRung")).Select(f => Path.GetFileName(f))
            .Except(constants.Select(c => c.Where)).ToList();
        withoutAConstant.Should().BeSubsetOf(
            ["AffinityRung.cs", "ContactNameMatchRung.cs", "RecordNameMatchRung.cs", "SemanticMatchRung.cs", "StructuralDetectorRung.cs"]);
        constants.Should().HaveCountGreaterThanOrEqualTo(20);
        constants.Concat(options).Where(c => c.Value < 0.50).Should().BeEmpty();
    }

    // ── From the report to the trail ─────────────────────────────────────────────

    /// <summary>Through the real resolver and mapper: a report, a rung that threw and a message with a missing part each end on the trail.</summary>
    [Theory]
    [InlineData("nothing left out", false)]
    [InlineData("a rung reported", true)]
    [InlineData("a rung threw", true)]
    [InlineData("the labels' rung threw", false)] // it names no record
    [InlineData("part of the message is missing", true)]
    public async Task TheTrailSaysWhetherItIsIncomplete_AndTheFilingIsTheSame(string what, bool incomplete)
    {
        var matter = Guid.NewGuid();
        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.QueryMatterByReferenceNumberAsync("4711", It.IsAny<CancellationToken>(), It.IsAny<Action?>()))
            .ReturnsAsync(new DataverseEntity("sprk_matter", matter));
        if (what == "a rung threw")
            dataverse.Setup(d => d.QueryContactByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<Action?>())).ThrowsAsync(new TimeoutException());
        var classifier = new Mock<ICommunicationClassificationAi>();
        if (what == "the labels' rung threw")
            classifier.Setup(c => c.ClassifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        var search = Semantic(what == "a rung reported" ? RecordHybridSearchMode.KeywordOnly : RecordHybridSearchMode.Rrf);
        var resolver = new IncomingAssociationResolver(
            [
                new ExplicitReferenceRung(dataverse.Object), new ParticipantCorrelationRung(dataverse.Object), search.Rung,
                new AiClassificationRung(RungTestSupport.ScopeFactoryFor(classifier.Object), Options.Create(new AiClassificationOptions()),
                    NullLogger<AiClassificationRung>.Instance),
            ],
            dataverse.Object, dataverse.Object, AssociationTestSupport.Mapper(), CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(), NullLogger<IncomingAssociationResolver>.Instance);

        var decision = await resolver.EvaluateAsync(
            Mail(subject: "MAT-4711", from: "jane@acme.example") with { MatchSurfaceIncomplete = what == "part of the message is missing" },
            new AssociationContext(), CancellationToken.None);

        decision.Provenance.Incomplete.Should().Be(incomplete);
        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.RegardingWrites.Should().ContainSingle().Which.Value.Id.Should().Be(matter);
        var stored = AssociationProvenanceJson.Read(IncomingAssociationResolver.SerializeProvenance(decision.Provenance));
        stored.Should().NotBeNull();
        stored!.Incomplete.Should().Be(incomplete, "a reader gets what was written");
    }

    /// <summary>A trail from before trails said so is never read as complete.</summary>
    [Theory]
    [InlineData(1, false, true)]
    [InlineData(2, false, true)]
    [InlineData(3, false, false)]
    [InlineData(3, true, true)]
    [InlineData(4, false, false)]
    public void AnOlderTrail_ReadsAsIncomplete(int version, bool written, bool read)
    {
        var trail = AssociationProvenanceJson.Read(StoredTrail(version, written));

        trail.Should().NotBeNull();
        trail!.Version.Should().Be(version);
        trail.Incomplete.Should().Be(read);
    }

    /// <summary>A trail as it is stored.</summary>
    internal static string StoredTrail(int version, bool incomplete) =>
        IncomingAssociationResolver.SerializeProvenance(new AssociationProvenance
        {
            Version = version,
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = "Suggested",
                AutoFiled = false,
                KillSwitchEnabled = true,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 0.65,
                TopConfidence = 0.65,
                AiInvolved = false,
                Reason = "Below the threshold.",
            },
            RungsFired = [],
            Candidates = [],
            Signals = [],
            Incomplete = incomplete,
        });

    // ── Doubles ──────────────────────────────────────────────────────────────────

    private static Task<Case> Done(Case c) => Task.FromResult(c);

    private static NormalizedMessage Mail(string? subject = null, string? body = null, string? html = null, string? from = null) => new()
    {
        Direction = CommunicationDirection.Incoming,
        Subject = subject,
        BodyText = body,
        BodyHtml = html,
        From = from,
    };

    private static Case Affinity(bool fails, string? remembers = null)
    {
        var dataverse = new Mock<IGenericEntityService>();
        var query = dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()));
        if (fails) query.ThrowsAsync(new TimeoutException());
        else query.ReturnsAsync(remembers is null ? new EntityCollection() : new EntityCollection([new DataverseEntity("sprk_affinity", Guid.NewGuid())
        {
            ["sprk_targetentity"] = remembers,
            ["sprk_targetid"] = Guid.NewGuid().ToString("D"),
            ["sprk_confirmationcount"] = 5,
        }]));
        var options = new AffinityOptions { Enabled = true };
        return new Case(
            new AffinityRung(new AffinityStore(dataverse.Object, NullLogger<AffinityStore>.Instance),
                Mock.Of<IOptionsMonitor<AffinityOptions>>(m => m.CurrentValue == options), NullLogger<AffinityRung>.Instance),
            Mail(subject: "Status update", from: "counsel@firm.example"), new AssociationContext { TenantKey = "t1" });
    }

    private const string MatterA = "04000000-0000-4000-8000-00000000000a";
    private const string MatterB = "04000000-0000-4000-8000-00000000000b";

    /// <summary>The affinity rows that qualify, the most confirmed first, answered as Dataverse does: no more than were asked for. The mail
    /// has four signals (sender, domain, one subject word, participants).</summary>
    private static Case Remembering(params (string Matter, string By)[] rows)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(rows.Take(q.TopCount!.Value)
                .Select((row, i) => new DataverseEntity("sprk_affinity", Guid.NewGuid())
                {
                    ["sprk_targetentity"] = "sprk_matter",
                    ["sprk_targetid"] = row.Matter,
                    ["sprk_confirmationcount"] = 90 - i,
                    ["sprk_signalvalue"] = row.By,
                }).ToList()));
        var options = new AffinityOptions { Enabled = true };
        var mail = Mail(subject: "Kestrel", from: "counsel@firm.example");
        AffinityRung.ExtractSignals(mail, options).Should().HaveCount(4);
        return new Case(
            new AffinityRung(new AffinityStore(dataverse.Object, NullLogger<AffinityStore>.Instance),
                Mock.Of<IOptionsMonitor<AffinityOptions>>(m => m.CurrentValue == options), NullLogger<AffinityRung>.Instance),
            mail, new AssociationContext { TenantKey = "t1" });
    }

    /// <summary>The REAL Dataverse look-ups over <paramref name="rows"/> rows of one table that have <paramref name="value"/>, answered as
    /// Dataverse does: no more than were asked for, and only to a question about active rows with that value.</summary>
    private static DataverseServiceClientImpl DataverseWith(string table, string column, string value, int rows)
    {
        var organization = new Mock<IOrganizationServiceAsync2>();
        organization.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryBase query, CancellationToken _) =>
            {
                var q = (QueryExpression)query;
                var asked = q.EntityName == table
                    && q.Criteria.Conditions.Any(c => c.AttributeName == column && Equals(c.Values.Single(), value))
                    && q.Criteria.Conditions.Any(c => c.AttributeName == "statecode" && Equals(c.Values.Single(), 0));
                return new EntityCollection(Enumerable.Range(0, asked ? Math.Min(rows, q.TopCount!.Value) : 0)
                    .Select(_ => new DataverseEntity(table, Guid.NewGuid())).ToList());
            });
        return new DataverseServiceClientImpl(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dataverse:ServiceUrl"] = "https://org.crm.dynamics.com",
                ["Graph:ManagedIdentity:Enabled"] = "true",
            }).Build(),
            NullLogger<DataverseServiceClientImpl>.Instance, null, Mock.Of<Azure.Core.TokenCredential>())
        {
            OrganizationServiceOverride = organization.Object,
        };
    }

    /// <summary>Matter A has the bare number, and matter A or B the <c>MAT-</c> form.</summary>
    private static Case BothForms(bool alias, bool sameMatter)
    {
        var dataverse = new Mock<ICommunicationDataverseService>();
        void Stored(string number, string matter) => dataverse
            .Setup(d => d.QueryMatterByReferenceNumberAsync(number, It.IsAny<CancellationToken>(), It.IsAny<Action?>()))
            .ReturnsAsync(new DataverseEntity("sprk_matter", Guid.Parse(matter)));
        Stored("4711", MatterA);
        Stored("MAT-4711", sameMatter ? MatterA : MatterB);
        return MatterNumber(alias, dataverse.Object, "MAT-4711");
    }

    /// <summary>Matter A has the bare number, and the look-up of the <c>MAT-</c> form fails.</summary>
    private static Case SecondFormFails(bool alias)
    {
        var dataverse = new Mock<ICommunicationDataverseService>();
        dataverse.Setup(d => d.QueryMatterByReferenceNumberAsync("4711", It.IsAny<CancellationToken>(), It.IsAny<Action?>()))
            .ReturnsAsync(new DataverseEntity("sprk_matter", Guid.Parse(MatterA)));
        dataverse.Setup(d => d.QueryMatterByReferenceNumberAsync("MAT-4711", It.IsAny<CancellationToken>(), It.IsAny<Action?>()))
            .ThrowsAsync(new TimeoutException());
        return MatterNumber(alias, dataverse.Object, "MAT-4711");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMatterThatWasFound_IsKept_WhenTheSecondFormsLookupFails(bool alias)
    {
        var c = SecondFormFails(alias);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None))
            .Should().ContainSingle().Which.Target!.Id.Should().Be(Guid.Parse(MatterA));
    }

    /// <summary>The bare form wins, as before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMatterWithEachForm_AnswersTheBareOne(bool alias)
    {
        var c = BothForms(alias, sameMatter: false);
        (await c.Rung.EvaluateAsync(c.Message, new AssociationContext(), CancellationToken.None))
            .Should().ContainSingle().Which.Target!.Id.Should().Be(Guid.Parse(MatterA));
    }

    private static Case MatterNumber(bool alias, int matters, string storedAs = "4711", string subject = "MAT-4711") =>
        MatterNumber(alias, DataverseWith("sprk_matter", "sprk_referencenumber", storedAs, matters), subject);

    private static Case MatterNumber(bool alias, ICommunicationDataverseService dataverse, string subject)
    {
        return alias
            ? new Case(new RecipientAliasRung(dataverse), Mail() with { To = ["matter-4711@intake.example"] })
            : new Case(new ExplicitReferenceRung(dataverse), Mail(subject: subject));
    }

    private static Case Known(string table, string value, int rows) => new(
        new ParticipantCorrelationRung(DataverseWith(table, table == "contact" ? "emailaddress1" : "sprk_domain", value, rows)),
        Mail(from: "counsel@firm.example") with { To = ["person@other.example"] });

    private static DataverseEntity Document(params (string Column, string Table)[] links)
    {
        var row = new DataverseEntity("sprk_document", Guid.NewGuid());
        foreach (var (column, table) in links)
            row[column] = new EntityReference(table, Guid.NewGuid());
        return row;
    }

    private static DataverseEntity[] MatterDocuments(int count) =>
        Enumerable.Range(0, count).Select(_ => Document(("sprk_matter", "sprk_matter"))).ToArray();

    /// <param name="files">The distinct attachment names.</param>
    /// <param name="documents">The documents with one of the names, answered as Dataverse does: no more than were asked for. Null: the query fails.</param>
    /// <param name="repeat">Also list the first name again, and a name too short to look up.</param>
    private static Case AttachmentDocuments(int files, DataverseEntity[]? documents, bool repeat = false)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => documents is null
                ? throw new TimeoutException()
                : new EntityCollection(documents.Take(q.TopCount!.Value).ToList()));
        var names = Enumerable.Range(1, files).Select(i => $"exhibit {i:D3}.pdf").ToList();
        if (repeat) names.AddRange(["EXHIBIT 001.pdf", "a"]);
        return new Case(new AttachmentDocumentAssociationRung(dataverse.Object, NullLogger<AttachmentDocumentAssociationRung>.Instance),
            Mail() with { Attachments = names.Select(n => new NormalizedAttachment { Name = n }).ToArray() });
    }

    /// <summary>One name for each of <paramref name="contacts"/>, which so many contacts have.</summary>
    private static Case ContactNames(params int[] contacts)
    {
        string[] names = ["Sara Chen", "Tom Baker", "Ann Miller"];
        var dataverse = new Mock<ICommunicationDataverseService>();
        dataverse.Setup(d => d.QueryContactsByFullNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => Enumerable.Range(0, contacts[Array.IndexOf(names, name)])
                .Select(_ => new DataverseEntity("contact", Guid.NewGuid()) { ["fullname"] = name }).ToArray());
        return new Case(
            new ContactNameMatchRung(dataverse.Object, Options.Create(new ContactNameMatchOptions()), NullLogger<ContactNameMatchRung>.Instance),
            Mail(body: $"please ask {string.Join(" or ", names)} about it"));
    }

    private static Case Identifiers(int tokens, string? subject = null, bool rosterFails = false, bool queryFails = false)
    {
        var dataverse = new Mock<ICommunicationDataverseService>();
        var roster = dataverse.Setup(d => d.QueryAllRecordTypeRefsAsync(It.IsAny<CancellationToken>()));
        if (rosterFails) roster.ThrowsAsync(new TimeoutException());
        else roster.ReturnsAsync([new DataverseEntity("sprk_recordtype_ref", Guid.NewGuid())
            { ["sprk_recordlogicalname"] = "sprk_matter", ["sprk_regardingrecordnumberfield"] = "sprk_matternumber" }]);
        var query = dataverse.Setup(d => d.QueryRecordsByNumberFieldValuesAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()));
        if (queryFails) query.ThrowsAsync(new TimeoutException());
        else query.ReturnsAsync([]);
        return new Case(new IdentifierReverseLookupRung(dataverse.Object, NullLogger<IdentifierReverseLookupRung>.Instance),
            Mail(subject, string.Join(", ", Enumerable.Range(1, tokens).Select(i => $"MAT-{10000 + i}"))));
    }

    private static Case Participants(int recipients, string[] memberships, bool senderIsKnown = true, bool repeat = false)
    {
        const string sender = "counsel@firm.example";
        var contact = new DataverseEntity("contact", Guid.NewGuid());
        var dataverse = new Mock<ICommunicationDataverseService>();
        dataverse.Setup(d => d.QueryContactByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<Action?>()))
            .ReturnsAsync((string address, CancellationToken _, Action? _) => address != sender || senderIsKnown ? contact : null);
        dataverse.Setup(d => d.QueryContactMembershipsAsync(contact.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(memberships.Select(table => new DataverseEntity("sprk_userentityassociation", Guid.NewGuid())
            {
                ["sprk_entitylogicalname"] = table,
                ["sprk_entityrecordid"] = Guid.NewGuid().ToString("D"),
            }).ToArray());
        var to = Enumerable.Range(1, recipients).Select(i => $"person{i}@firm.example").ToList();
        if (repeat) to.AddRange(["PERSON1@firm.example", sender]);
        return new Case(new ParticipantCorrelationRung(dataverse.Object), Mail(from: sender) with { To = to });
    }

    /// <param name="references">The distinct reference numbers in the body.</param>
    /// <param name="named">The records whose names are in the subject.</param>
    /// <param name="withTheNumbers">The records that have one of the numbers; the search answers its page of them and the count.</param>
    /// <param name="repeat">Also write the first number again.</param>
    private static Case RecordNames(int references, int named, int withTheNumbers = 0, bool repeat = false)
    {
        string NameOf(int i) => $"Kestrel{i:D3} v Harrier{i:D3}";
        var search = new Mock<IRecordMatchingAi>();
        search.Setup(s => s.SearchAsync(It.IsAny<RecordSearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordSearchRequest request, CancellationToken _) =>
            {
                var found = request.Filters is null ? named : withTheNumbers;
                var response = RungTestSupport.SearchResponse(Enumerable.Range(1, Math.Min(found, request.Options!.Limit))
                    .Select(i => RungTestSupport.Hit(RecordEntityType.Matter, Guid.NewGuid(), 0.7, NameOf(i))).ToArray());
                return response with { Metadata = response.Metadata with { TotalCount = found } };
            });
        var numbers = Enumerable.Range(1, references).Select(i => $"LIT-{20000 + i}").ToList();
        if (repeat) numbers.Add(numbers[0]);
        return new Case(
            new RecordNameMatchRung(RungTestSupport.ScopeFactoryFor(search.Object), Options.Create(new RecordNameMatchOptions()),
                NullLogger<RecordNameMatchRung>.Instance),
            Mail(subject: named > 0 ? string.Join(", ", Enumerable.Range(1, named).Select(NameOf)) : "numbers", body: string.Join(", ", numbers)));
    }

    private static Case Semantic(string answered, params double[] scores)
    {
        var search = new Mock<IRecordMatchingAi>();
        search.Setup(s => s.SearchAsync(It.IsAny<RecordSearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var response = RungTestSupport.SearchResponse(
                    scores.Select(score => RungTestSupport.Hit(RecordEntityType.Matter, Guid.NewGuid(), score)).ToArray());
                return response with { Metadata = response.Metadata with { HybridMode = answered } };
            });
        return new Case(
            new SemanticMatchRung(RungTestSupport.ScopeFactoryFor(search.Object), Options.Create(new SemanticMatchOptions()),
                NullLogger<SemanticMatchRung>.Instance),
            RungTestSupport.Envelope());
    }

    private static async Task<string> SignedAsync(string table) => (await Signer.SignAsync(table, Guid.NewGuid(), null, DateTimeOffset.UtcNow))!;

    private static async Task<string> SignedAsync(int count) =>
        string.Join(" ", await Task.WhenAll(Enumerable.Range(0, count).Select(_ => SignedAsync("sprk_matter"))));

    private static string References(int first, int count) =>
        string.Join(", ", Enumerable.Range(first, count).Select(i => $"sprk_matter 04000000-0000-4000-8000-{i:D12}"));

    private static Case Tokens(string? text, string? html = null)
    {
        text.Should().NotBeNullOrEmpty();
        return new Case(new TrackingTokenRung(Signer, NullLogger<TrackingTokenRung>.Instance), Mail(body: text, html: html));
    }

    private static Case TokenThatCannotBeChecked()
    {
        var signer = new Mock<ITrackingTokenSigner>();
        signer.Setup(s => s.VerifyAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        return new Case(new TrackingTokenRung(signer.Object, NullLogger<TrackingTokenRung>.Instance),
            Mail(body: $"{new string('a', 20)}.{new string('b', 20)}"));
    }

    private static string EngineFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "server")))
            dir = dir.Parent;

        return Path.Combine(dir!.FullName, "src", "server", "api", "Sprk.Bff.Api", "Services", "Communication", "Engine");
    }
}
