using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Facts;

/// <summary>
/// spaarke-rules-engine-r1 task 408: <see cref="RightStatusFacts.Names"/> is the list of facts that are read from the status columns. The list is derived
/// here from the real fact document: rights that differ only in those columns give facts that differ only in the facts of the list.
/// </summary>
public sealed class RightStatusFactsTests
{
    /// <summary>The <c>asset.status.*</c> facts that are not read from a status column, each with its reason. None today.</summary>
    private static readonly Dictionary<string, string> NotOfAStatusColumn = [];

    private static readonly Guid Subject = Guid.Parse("40800000-0000-4000-8000-000000000001");
    private static readonly Guid Parent = Guid.Parse("40800000-0000-4000-8000-000000000002");
    private static readonly Guid Child = Guid.Parse("40800000-0000-4000-8000-000000000003");
    private static readonly Guid Filed = Guid.Parse("40800000-0000-4000-8000-000000000011");
    private static readonly Guid Closed = Guid.Parse("40800000-0000-4000-8000-000000000012");
    private static readonly Guid Continued = Guid.Parse("40800000-0000-4000-8000-000000000021");
    private static readonly Guid Designation = Guid.Parse("40800000-0000-4000-8000-000000000031");
    private static readonly Guid Lapsed = Guid.Parse("40800000-0000-4000-8000-000000000022");

    /// <summary>The three columns of a right: the stage, the closed reason and the lifecycle.</summary>
    private sealed record Status(Guid? Stage, Guid? ClosedReason, long? Lifecycle);

    private static readonly Status[] EveryStatus =
        [new(null, null, null), new(Filed, null, null), new(Filed, null, 659490002), new(Closed, Continued, 659490003), new(Closed, Lapsed, 659490003)];

    private static JsonObject Document(Status status, DateOnly? grant = null)
    {
        IpFactRight Right(Guid id, Guid? parent) => new()
        {
            Id = id,
            ParentId = parent,
            StageId = status.Stage,
            FilingTypeId = id == Child ? Designation : null,
            ClosedReasonId = status.ClosedReason,
            Lifecycle = status.Lifecycle,
            FilingDate = new DateOnly(2024, 3, 4),
            GrantDate = grant,
            IdentityDiscriminator = "BASE",
        };
        var rights = new[] { Right(Subject, Parent), Right(Parent, null), Right(Child, Subject) }.ToDictionary(r => r.Id);
        return IpFactReadModel.Build(new IpFactWorld
        {
            Subject = rights[Subject],
            ReadAsApplication = true,
            Rights = rights,
            Children = [rights[Child]],
            FilingTypes = new Dictionary<Guid, IpFactFilingType> { [Designation] = new(Designation, "MADRID-DESIGNATION", 659490008, null, null, null, "v1") },
            Stages = new[] { new IpFactStage(Filed, "FILED", 659490001, 659490000, "v1"), new IpFactStage(Closed, "CLOSED", 659490003, 659490001, "v1") }.ToDictionary(s => s.Id),
            ClosedReasons = new[] { new IpFactClosedReason(Continued, "CONTINUED", true, 659490001, "v1"), new IpFactClosedReason(Lapsed, "LAPSED", false, 659490002, "v1") }
                .ToDictionary(r => r.Id),
            RenewalHistories = new[] { Subject, Parent }.ToDictionary(
                id => id, id => IpRenewalHistory.Judge<IpFactRenewal>([], id, Guid.Empty, new Dictionary<Guid, IpRenewalCreatorKind>(), null)),
            Reinstatements = new[] { Subject, Parent }.ToDictionary(id => id, IpLastingReinstatement (_) => new IpLastingReinstatement.None()),
        }, Instant.FromUtc(2026, 12, 30, 9, 0));
    }

    private static Dictionary<string, string?> FactsOf(JsonObject document)
    {
        var facts = IpFactDocument.Read(IpFactReadModel.ToElement(document)).Facts;
        return facts.Names.ToDictionary(n => n, n => facts.TryGet(n, out var value) ? value.ToTraceText() : "(missing)");
    }

    /// <summary>The facts that differ between any two of <paramref name="documents"/>.</summary>
    private static HashSet<string> Differing(IEnumerable<JsonObject> documents)
    {
        var read = documents.Select(FactsOf).ToList();
        return read.SelectMany(f => f.Keys).Where(name => read.Select(f => f.GetValueOrDefault(name, "(missing)")).Distinct().Count() > 1).ToHashSet();
    }

    /// <summary>The <c>asset.status.*</c> facts of <paramref name="document"/> that are on neither list.</summary>
    private static IEnumerable<string> Unlisted(JsonObject document) => FactsOf(document).Keys
        .Where(n => n.StartsWith("asset.status.", StringComparison.Ordinal) && !RightStatusFacts.Names.Contains(n) && !NotOfAStatusColumn.ContainsKey(n));

    [Fact(DisplayName = "Status facts: the list is exactly the facts that change with the status columns of the right, its parent or a child")]
    public void TheList_IsWhatFollowsFromTheColumns() =>
        Differing(EveryStatus.Select(s => Document(s))).Should().BeEquivalentTo(RightStatusFacts.Names);

    [Fact(DisplayName = "Status facts: the child of the documents above is a designation, whose status is in the document")]
    public void TheChild_IsADesignation() =>
        EveryStatus.Select(s => Document(s)["designations"]!.AsArray().Should().ContainSingle().Subject!["lifecycle"]?.ToString()).Distinct().Should().HaveCountGreaterThan(1);

    [Fact(DisplayName = "Status facts: every asset.status.* fact is on the list, or named here with its reason")]
    public void EveryStatusFact_IsListed() => EveryStatus.SelectMany(s => Unlisted(Document(s))).Should().BeEmpty();

    [Fact(DisplayName = "Status facts: none of them is a date, so no date of a plan starts from one")]
    public void NoStatusFact_IsADate()
    {
        foreach (var status in EveryStatus)
        {
            var facts = IpFactDocument.Read(IpFactReadModel.ToElement(Document(status))).Facts;
            foreach (var name in RightStatusFacts.Names)
            {
                facts.TryGet(name, out var value).Should().BeTrue(name);
                value.Kind.Should().NotBe(FactKind.Date, name);
            }
        }
    }

    [Theory(DisplayName = "Status facts, must fire: a fact that is new under asset.status, and one elsewhere that follows a status column, are found")]
    [InlineData("status", "reopened", "asset.status.reopened")]
    [InlineData("parent", "closedReasonCode", "asset.parent.closedReasonCode")]
    [InlineData("family", "stageOfFirst", "asset.family.stageOfFirst")]
    public void ANewStatusFact_IsFound(string part, string name, string fact)
    {
        var documents = EveryStatus.Select(s =>
        {
            var document = Document(s);
            if (document[part] is not JsonObject)
                document[part] = new JsonObject();
            document[part]![name] = s.Stage?.ToString();
            return document;
        }).ToList();

        Differing(documents).Except(RightStatusFacts.Names).Should().Equal(fact);
        Unlisted(documents[0]).Should().Equal(part == "status" ? [fact] : Array.Empty<string>());
    }

    [Fact(DisplayName = "Status facts, must not fire: a fact that does not follow the status columns is not taken for one")]
    public void AnotherFact_IsNotFound()
    {
        Differing([Document(EveryStatus[1]), Document(EveryStatus[1])]).Should().BeEmpty();
        Differing([Document(EveryStatus[1]), Document(EveryStatus[1], new DateOnly(2025, 6, 7))]).Should()
            .Contain("asset.dates.grant").And.NotIntersectWith(RightStatusFacts.Names);
    }

    [Fact(DisplayName = "Status facts: the columns are those the environment check expects to be secured on the right's status")]
    public void TheColumns_AreTheExpectedSecuredOnes()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "scripts", "common", "IpRenewalExpectedSecuredColumns.psd1")))
            directory = directory.Parent;
        var text = File.ReadAllText(Path.Combine(directory!.FullName, "scripts", "common", "IpRenewalExpectedSecuredColumns.psd1"));
        var target = Regex.Match(text, @"^\s+IpRightStatus\s*=\s*@\{\s*sprk_ipright\s*=\s*@\((?<columns>[^)]*)\)\s*\}", RegexOptions.Multiline);
        target.Success.Should().BeTrue();

        var expected = Regex.Matches(target.Groups["columns"].Value, "'([^']+)'").Select(m => m.Groups[1].Value);

        RightStatusFacts.Columns.Should().BeEquivalentTo(expected);
    }
}
