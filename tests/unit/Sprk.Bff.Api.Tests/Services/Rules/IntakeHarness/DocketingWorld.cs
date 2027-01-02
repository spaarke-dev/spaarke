using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>
/// The docketing match step over in-memory stand-ins: rights and offices as Dataverse answers the queries, the document's text, the blob
/// store, the rules release with the curated US signal maps, and the two checks. Every number is synthetic.
/// </summary>
internal sealed class DocketingWorld
{
    private const string Container = "staging";

    public static readonly Guid DocumentId = Guid.Parse("d0c00000-0000-0000-0000-000000000001");
    public static readonly Guid RunId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly string[] Offices = ["US", "EP", "WO", "DE", "JP", "CN", "CA", "KR"];

    private static Guid OfficeId(string code) => new(Array.IndexOf(Offices, code) + 1, 0, 0, new byte[8]);

    internal sealed record Right(Guid Id, string? App = null, string? Reg = null, string? Reference = null, bool Active = true)
    {
        public string Office { get; init; } = "US";

        public string? Publication { get; init; }

        public string? International { get; init; }

        /// <summary>Earlier references, as the row keeps them.</summary>
        public string? Alias { get; init; }

        /// <summary>The normalised forms of the registration, publication and design number are stored. Not every environment has them yet.</summary>
        public bool HasNumberForms { get; init; }

        /// <summary>The right's own stored Access Permission.</summary>
        public int? Level { get; init; }
    }

    /// <summary>Letters as they arrive, all about US 99/000,001, P2099-0001-US01.</summary>
    public static TheoryData<string, string> Letters => new()
    {
        {
            "office action cover",
            """
            UNITED STATES PATENT AND TRADEMARK OFFICE
            United States Patent and Trademark Office
            Address: COMMISSIONER FOR PATENTS, P.O. Box 1450, Alexandria, Virginia 22313-1450
            www.uspto.gov
            APPLICATION NO. 99/000,001   FILING DATE 03/14/2025   FIRST NAMED INVENTOR A. Example
            ATTORNEY DOCKET NO. P2099-0001-US01   CONFIRMATION NO. 4521
            Example LLP, 1 Main Street, San Francisco, CA 94105-2482
            ART UNIT 2100   PAPER NUMBER
            Document Code: CTNF
            MAIL DATE: December 1, 2026
            Claims 1-20 are rejected under 35 U.S.C. 103. The patent examiner can be reached at (571) 272-1234.
            The central fax number for patent applications is 571-273-8300.
            U.S. Patent and Trademark Office PTOL-326 (Rev. 08-06) Part of Paper No./Mail Date 20261201
            """
        },
        {
            "associate's report",
            """
            From: Agent <agent@example.com>
            Sent: Thursday, December 3, 2026 10:15
            To: Docketing
            Subject: US Patent Application No. 99/000,001 (P2099-0001-US01) - Our ref: 12345-0001US1

            Dear colleague,
            Your ref: P2099-0001-US01
            We report the enclosed action in the above application.
            Document Code: CTNF
            Mail Date: December 1, 2026
            Our fee is USD 1,250.00; please pay to IBAN DE89 3704 0044 0532 0130 00.
            Example Pty Ltd, ABN 51 824 753 556, Tel. +61 2 9123 4567
            """
        },
    };

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IntakeContentTextReader> _content;
    private readonly IpRightNumberMatcher _matcher;
    private readonly IntakeEngineStaging _staging;
    private readonly OfficeSignalMapSource _maps = new();

    public DocketingWorld(string? text = null)
    {
        Text = text;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => Query(query));
        _entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => Row(table, id));

        var entities = _entities.Object;
        _content = new Mock<IntakeContentTextReader>(
            entities,
            new RecordContainerResolver(new Mock<ISecurableEntityRegistry>().Object, entities, NullLogger<RecordContainerResolver>.Instance),
            new Mock<ISpeFileOperations>().Object,
            new Mock<ITextExtractor>().Object,
            NullLogger<IntakeContentTextReader>.Instance);
        _content.Setup(c => c.ReadTextAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, CancellationToken _) =>
            {
                Reads.Add("text");
                return ReadFault is null ? Text : throw ReadFault;
            });

        _matcher = new IpRightNumberMatcher(entities, NullLogger<IpRightNumberMatcher>.Instance);
        _staging = new IntakeEngineStaging(Blobs, Container, NullLogger<IntakeEngineStaging>.Instance);
    }

    public string? Text { get; set; }

    public Exception? ReadFault { get; set; }

    /// <summary>The table whose reads fail.</summary>
    public string? FaultingTable { get; set; }

    public RuleStoreLoad Release { get; set; } = OfficeNoticeTestSupport.Loaded();

    public List<Right> Rights { get; } = [];

    public HashSet<Guid> Unusable { get; } = [];

    public List<IReadOnlyCollection<Guid>> UsableAsked { get; } = [];

    /// <summary>How the document is filed.</summary>
    public IntakeFilingAnswer Filing { get; set; } = new IntakeFilingAnswer.Yes(InheritedAccessPermission.Standard);

    /// <summary>How many times it was asked how the document is filed.</summary>
    public int FilingAsked { get; private set; }

    /// <summary>Whether the application can read the rights' levels.</summary>
    public bool ProtectionIsReadable { get; set; } = true;

    /// <summary>The real check, in place of <see cref="Unusable"/>.</summary>
    public UsableRights? RightCheck { get; set; }

    /// <summary>What the read of the document's row throws.</summary>
    public Exception? DocumentFault { get; set; }

    /// <summary>The documents that are deleted.</summary>
    public HashSet<Guid> Deleted { get; } = [];

    /// <summary>The document's row has its created date.</summary>
    public bool HasCreatedDate { get; set; } = true;

    /// <summary>Dataverse's answer for a row that does not exist.</summary>
    public static Exception Gone() => new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "gone");

    /// <summary>Replaces <see cref="Filing"/>, as the real question answers it.</summary>
    public DocumentFiling? FilingQuestion { get; set; }

    public bool CandidatesAreStored { get; set; } = true;

    public InMemoryCandidateStore Store { get; } = new();

    /// <summary>The store that is submitted to, when it is not <see cref="Store"/>.</summary>
    public ICandidateStore? OtherStore { get; set; }

    public bool SetupIsKnown { get; set; } = true;

    public bool StagingIsConfigured { get; set; } = true;

    public List<string> Logs { get; } = [];

    /// <summary>How many times a pattern times out before the text can be read.</summary>
    public int TimeOuts { get; set; }

    public List<QueryExpression> Queries { get; } = [];

    /// <summary>The rows and texts that were read, by table or "text".</summary>
    public List<string> Reads { get; } = [];

    public InMemoryBlobGateway Blobs { get; } = new();

    public OfficeNoticePatterns Patterns { get; set; } = OfficeNoticeTestSupport.Patterns;

    public Right Add(string? app = null, string? reference = null, bool active = true, Guid? id = null)
    {
        var right = new Right(id ?? Guid.NewGuid(), app, null, reference, active);
        Rights.Add(right);
        return right;
    }

    public Right Add(Right right)
    {
        Rights.Add(right);
        return right;
    }

    public static IntakeHarnessRequest Request() => new()
    {
        RequestId = Guid.Parse("b0000000-0000-0000-0000-000000000001"),
        RunId = RunId,
        Route = new IntakeHarnessRoute(DocketingIntakeHarness.HarnessKey, null),
        Content = [new IntakeContentReference { DocumentId = DocumentId }],
    };

    public Task<IntakeHarnessStepOutcome> RunMatchAsync(IntakeHarnessRequest? request = null, CancellationToken ct = default) =>
        MatchStep().RunAsync(request ?? Request(), ct);

    public DocketingIntakeHarness Harness() => new(MatchStep(), PersistStep());

    private DocketingPersistStep PersistStep() => new(
        _staging, Access(), new CandidateIntake(OtherStore ?? Store, NullLogger<CandidateIntake>.Instance), new LogLines<DocketingPersistStep>(Logs));

    /// <summary>Persists what <paramref name="match"/> staged.</summary>
    public Task<IntakeHarnessPersistResult> PersistAsync(IntakeHarnessStepOutcome match, IntakeHarnessRequest? request = null) =>
        Harness().PersistAsync(
            request ?? Request(),
            new Dictionary<string, IntakeHarnessResultReference> { [DocketingStaging.MatchStep] = match.Result! }, CancellationToken.None);

    /// <summary>Stages <paramref name="items"/>, numbered in their order, as the match step would.</summary>
    public async Task<IntakeHarnessStepOutcome> StageAsync(params DocketingItem[] items)
    {
        var blob = await DocketingStaging.WriteAsync(
            _staging, RunId, DocketingStaging.MatchStep, 0,
            new DocketingResult(DocketingResult.CurrentVersion, DocumentId, new DateOnly(2026, 12, 10), [.. items.Select((item, i) => item with { Number = i + 1 })]),
            CancellationToken.None);
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = DocketingStaging.MatchKind, Reference = blob! });
    }

    /// <summary>Match and persist.</summary>
    public async Task<IntakeHarnessPersistResult> RunAsync() => await PersistAsync(await RunMatchAsync());

    /// <summary>Every column that protects rights and families is there and open, but for one: null for a column that is not there.</summary>
    public static void SetUpProtection(Mock<IGenericEntityService> entities, (string Table, string Column, ColumnMetadata? Metadata)? except = null)
    {
        string[] both = ["sprk_accesspermission", "sprk_issecure"];
        foreach (var (table, names) in new[] { ("sprk_ipright", [.. both, "sprk_familyid", "sprk_regardingipfamily", "sprk_parentrightid"]), ("sprk_ipfamily", both) })
        {
            var columns = names.ToDictionary(name => name, name => new ColumnMetadata(name, "Picklist", true, false, null));
            if (except is { } other && other.Table == table)
            {
                columns.Remove(other.Column);
                if (other.Metadata is { } metadata)
                    columns[other.Column] = metadata;
            }

            entities.Setup(e => e.GetColumnMetadataAsync(table, It.IsAny<CancellationToken>())).ReturnsAsync(columns);
        }
    }

    private DocketingAccess Access() => new(
        (id, ct) =>
        {
            FilingAsked++;
            return FilingQuestion?.Invoke(id, ct) ?? Task.FromResult(Filing);
        },
        (ids, ct) =>
        {
            UsableAsked.Add(ids);
            if (TimeOuts-- > 0)
                throw new RegexMatchTimeoutException("the text of the letter", "the pattern", TimeSpan.FromSeconds(1));
            return RightCheck?.Invoke(ids, ct) ?? Task.FromResult<IReadOnlySet<Guid>>(ids.Where(id => !Unusable.Contains(id)).ToHashSet());
        },
        _ => Task.FromResult(ProtectionIsReadable),
        _entities.Object, new LogLines<DocketingAccess>(Logs));

    private DocketingMatchStep MatchStep() => new(
        _content.Object, _matcher, _entities.Object, _maps, _ => Task.FromResult(Release),
        OfficeNoticeTestSupport.Wrap(OfficeNoticeTestSupport.Options()), StagingIsConfigured ? _staging : NoStaging(),
        Access(),
        () => CandidatesAreStored,
        _ => Task.FromResult(SetupIsKnown),
        new LogLines<DocketingMatchStep>(Logs), Patterns);

    /// <summary>Runs match and reads what it staged.</summary>
    public async Task<IReadOnlyList<DocketingItem>> MatchAsync() => (await ReadAsync(await RunMatchAsync())).Items;

    public byte[] Bytes(string blobName) => Blobs.Get(Container, blobName)!.Content;

    public void Overwrite(string blobName, byte[] content) => Blobs.Seed(Container, blobName, content);

    public string Json(IntakeHarnessStepOutcome outcome) => Encoding.UTF8.GetString(Bytes(outcome.Result!.Reference));

    public async Task<DocketingResult> ReadAsync(IntakeHarnessStepOutcome outcome)
    {
        outcome.Kind.Should().Be(IntakeHarnessStepOutcomeKind.Completed);
        var result = await DocketingStaging.ReadAsync(_staging, RunId, DocketingStaging.MatchStep, 0, outcome.Result!.Reference, CancellationToken.None);
        result.Should().NotBeNull();
        return result!;
    }

    /// <summary>Stages <paramref name="items"/> as the match step would and reads them back.</summary>
    public async Task<DocketingResult?> StoreAndReadAsync(params DocketingItem[] items)
    {
        var blob = await DocketingStaging.WriteAsync(
            _staging, RunId, DocketingStaging.MatchStep, 0, new DocketingResult(DocketingResult.CurrentVersion, DocumentId, null, items), CancellationToken.None);
        return await DocketingStaging.ReadAsync(_staging, RunId, DocketingStaging.MatchStep, 0, blob!, CancellationToken.None);
    }

    private static IntakeEngineStaging NoStaging() => new(
        Mock.Of<IOptionsMonitor<IntakePipelineOptions>>(o => o.CurrentValue == new IntakePipelineOptions()),
        Mock.Of<TokenCredential>(), NullLogger<IntakeEngineStaging>.Instance);

    private EntityCollection Query(QueryExpression query)
    {
        Queries.Add(query);
        Fault(query.EntityName);
        var rows = query.EntityName switch
        {
            "sprk_countryregion_ref" => [.. Offices.Select(o => new Entity(query.EntityName, OfficeId(o)) { ["sprk_st3code"] = o })],
            "sprk_ipright" => Rights.Where(r => Holds(RightColumn(r), query.Criteria)).Select(r =>
            {
                var row = new Entity(query.EntityName, r.Id) { ["sprk_referencenumberalias"] = r.Alias };
                if (query.ColumnSet.Columns.Contains("statecode"))
                    row["statecode"] = new OptionSetValue(r.Active ? 0 : 1);
                if (query.ColumnSet.Columns.Contains(InheritedAccessPermission.Column) && r.Level is { } level)
                    row[InheritedAccessPermission.Column] = new OptionSetValue(level);
                return row;
            }).ToList(),
            _ => throw new InvalidOperationException("Unexpected query of " + query.EntityName),
        };
        return new EntityCollection(query.TopCount is { } top ? [.. rows.Take(top)] : rows);
    }

    private static Func<string, object?> RightColumn(Right right) => column => column switch
    {
        "sprk_iprightid" => right.Id,
        "statecode" => right.Active ? 0 : 1,
        "sprk_officeid" => OfficeId(right.Office),
        "sprk_applicationnumber" or "sprk_applicationnumbernorm" or "sprk_identitynumbernorm" => right.App,
        "sprk_registrationnumber" => right.Reg,
        "sprk_registrationnumbernorm" => right.HasNumberForms ? right.Reg : null,
        "sprk_publicationnumber" => right.Publication,
        "sprk_publicationnumbernorm" => right.HasNumberForms ? right.Publication : null,
        "sprk_internationalnumber" or "sprk_internationalnumbernorm" => right.International,
        "sprk_referencenumbernorm" => right.Reference,
        "sprk_referencenumberalias" => right.Alias,
        _ => throw new InvalidOperationException("Unexpected column " + column),
    };

    private static bool Holds(Func<string, object?> column, FilterExpression filter)
    {
        bool Condition(ConditionExpression condition) => condition.Operator switch
        {
            ConditionOperator.NotNull => column(condition.AttributeName) is not null,
            ConditionOperator.Null => column(condition.AttributeName) is null,
            ConditionOperator.Equal or ConditionOperator.In => condition.Values.Any(v => Equals(v, column(condition.AttributeName))),
            _ => throw new InvalidOperationException("Unexpected operator " + condition.Operator),
        };

        var parts = filter.Conditions.Select(Condition).Concat(filter.Filters.Select(f => Holds(column, f)));
        return filter.FilterOperator == LogicalOperator.And ? parts.All(p => p) : parts.Any(p => p);
    }

    private Entity Row(string table, Guid id)
    {
        Reads.Add(table);
        Fault(table);
        var row = new Entity(table, id);
        switch (table)
        {
            case "sprk_document":
                if (Deleted.Contains(id))
                    throw Gone();
                if (DocumentFault is { } fault)
                    throw fault;
                if (HasCreatedDate)
                    row["createdon"] = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
                break;
            case "sprk_countryregion_ref":
                row["sprk_st3code"] = Offices.Single(o => OfficeId(o) == id);
                break;
            case "sprk_ipright":
                var right = Rights.Single(r => r.Id == id);
                row["sprk_officeid"] = new EntityReference("sprk_countryregion_ref", OfficeId(right.Office));
                row["sprk_iptype"] = new OptionSetValue(659490000);
                row["sprk_applicationnumber"] = right.App;
                row["sprk_registrationnumber"] = right.Reg;
                break;
            default:
                throw new InvalidOperationException("Unexpected read of " + table);
        }

        return row;
    }

    private void Fault(string table)
    {
        if (table == FaultingTable)
        {
            throw new TimeoutException("Dataverse did not answer.");
        }
    }

    private sealed class LogLines<T>(List<string> lines) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }
}
