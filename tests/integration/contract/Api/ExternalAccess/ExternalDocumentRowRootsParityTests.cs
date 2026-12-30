using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// D-58 (#3744) second review, item 2: ONE Dataverse document row, fed to both production paths that decide the row on its roots,
/// is decided on the SAME multi-root rule input. The list's per-row <c>canDelete</c> trusts the rule input the list decided the row
/// on (<c>RuleRoots</c>, built by <c>ExternalDataService.GetDocumentsAsync</c> from the typed <c>DocumentRow</c>) in place of the
/// delete route's step 3 (<c>CheckLiveParentsAsync</c>, built from the raw row by <c>DocumentRootLinks.From</c>); the two parse the
/// same JSON through different code, so a root link one of them drops would let the list offer a Delete the route refuses (or hide
/// one it would allow). The parity tests in <c>ExternalDeleteOwnTests</c> build both sides of a double from one helper and cannot
/// see that; this runs both REAL reads over one <see cref="ExternalRootEventReadTests.FakeDataverse"/> row and compares what each
/// hands the secure-flag read (the rule input of the row, <see cref="ExternalDataService.ReadSecureRootFlagsAsync"/>).
/// </summary>
[Trait("category", "external-access")]
public sealed class ExternalDocumentRowRootsParityTests : IClassFixture<ExternalRootEventReadTests.Fixture>
{
    private static readonly Guid CallerContact = Guid.Parse("99999999-9999-9999-9999-999999999358");
    private static readonly Guid M = Guid.Parse("a3580000-0000-4000-8000-00000000000a");
    private static readonly Guid RelatedMatter = Guid.Parse("a3580000-0000-4000-8000-00000000000b");
    private static readonly Guid Project = Guid.Parse("a3580000-0000-4000-8000-00000000000c");
    private static readonly Guid RelatedProject = Guid.Parse("a3580000-0000-4000-8000-00000000000d");
    private static readonly Guid WorkAssignment = Guid.Parse("a3580000-0000-4000-8000-00000000000e");
    private static readonly Guid RelatedWorkAssignment = Guid.Parse("a3580000-0000-4000-8000-00000000000f");
    private static readonly Guid Invoice = Guid.Parse("a3580000-0000-4000-8000-0000000000a1");
    private static readonly Guid InvoiceMatter = Guid.Parse("a3580000-0000-4000-8000-0000000000a2");
    private static readonly Guid InvoiceProject = Guid.Parse("a3580000-0000-4000-8000-0000000000a3");

    private readonly ExternalRootEventReadTests.Fixture _fixture;

    public ExternalDocumentRowRootsParityTests(ExternalRootEventReadTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    private ExternalRootEventReadTests.FakeDataverse Data => _fixture.Data;

    /// <summary>Every root link column of a document other than the one the list route binds (<c>_sprk_matter_value</c>), with the
    /// root it names.</summary>
    public static TheoryData<string> OtherRootLinkColumns
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var column in ExternalDataService.DocumentRootLinks.SelectColumns.Where(c => c != "_sprk_matter_value"))
                data.Add(column);
            return data;
        }
    }

    public static TheoryData<string> AllRootLinkColumns
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var column in ExternalDataService.DocumentRootLinks.SelectColumns)
                data.Add(column);
            return data;
        }
    }

    private static Guid RootOf(string column) => column switch
    {
        "_sprk_project_value" => Project,
        "_sprk_relatedproject_value" => RelatedProject,
        "_sprk_matter_value" => M,
        "_sprk_relatedmatter_value" => RelatedMatter,
        "_sprk_workassignment_value" => WorkAssignment,
        "_sprk_relatedworkassignment_value" => RelatedWorkAssignment,
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, "Not a root link column (test)."),
    };

    /// <summary>A real <see cref="ExternalDataService"/> that records the rule input of every row its secure-flag read is asked about.</summary>
    private sealed class RuleInputRecordingService(HttpClient http, IGenericEntityService filing) : ExternalDataService(
        http,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" }).Build(),
        new ExternalRecordDocumentRoutesTests.InMemoryExternalDataService.TestCredential(),
        NullLogger<ExternalDataService>.Instance,
        filing,
        visibility: Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.AllVisible)
    {
        public List<IReadOnlyList<(ExternalGrantRootType Root, string? LookupValue)>> Rows { get; } = new();

        public override Task<SecureRootFlags> ReadSecureRootFlagsAsync(
            CallerPrincipal caller, IEnumerable<IEnumerable<(ExternalGrantRootType Root, string? LookupValue)>> rowRoots, CancellationToken ct = default)
        {
            var rows = rowRoots.Select(r => (IReadOnlyList<(ExternalGrantRootType Root, string? LookupValue)>)r.ToList()).ToList();
            lock (Rows) Rows.AddRange(rows);
            return base.ReadSecureRootFlagsAsync(caller, rows, ct);
        }
    }

    private static CallerPrincipal Caller() => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = CallerContact,
        Email = "external.user@example.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights>(),
    };

    /// <summary>The rule input of the one row, as the list decides it and as the delete route's live-parent check decides it.</summary>
    private async Task<(IReadOnlyList<(ExternalGrantRootType Root, string? LookupValue)> List,
        IReadOnlyList<(ExternalGrantRootType Root, string? LookupValue)> Delete,
        IReadOnlyList<ExternalDocumentDtoRoots> Listed)> BothPathsAsync(string documentId)
    {
        var caller = Caller();
        var list = new RuleInputRecordingService(new HttpClient(Data), Data.FilingReader);
        var page = await list.GetDocumentsAsync(ExternalDataService.DocumentParentKind.Matter, M, caller);
        var delete = new RuleInputRecordingService(new HttpClient(Data), Data.FilingReader);
        await delete.CheckLiveParentsAsync(ExternalDataService.DeletableKind.Document, Guid.Parse(documentId), caller);

        return (list.Rows.Should().ContainSingle("the list read the one row").Subject,
            delete.Rows.Should().ContainSingle("the live-parent check read the one row").Subject,
            page.Value.Select(d => new ExternalDocumentDtoRoots(d.RuleRoots.ToList())).ToList());
    }

    private sealed record ExternalDocumentDtoRoots(IReadOnlyList<(ExternalGrantRootType Root, string? LookupValue)> RuleRoots);

    private void AllRootsAreOpen()
    {
        foreach (var (root, id) in new[]
                 {
                     (ExternalGrantRootType.Matter, M), (ExternalGrantRootType.Matter, RelatedMatter),
                     (ExternalGrantRootType.Project, Project), (ExternalGrantRootType.Project, RelatedProject),
                     (ExternalGrantRootType.WorkAssignment, WorkAssignment), (ExternalGrantRootType.WorkAssignment, RelatedWorkAssignment),
                     (ExternalGrantRootType.Matter, InvoiceMatter), (ExternalGrantRootType.Project, InvoiceProject),
                 })
            Data.AddOpenRoot(root, id);
    }

    [Fact]
    public async Task ADocumentFiledUnderEveryRootAndAnInvoice_IsDecidedOnTheSameRoots_ByTheListAndTheDeleteRoutesLiveParentCheck()
    {
        // Must fire: all six root links and an invoice parent (whose live roots join the rule) on one row. A link either path
        // drops is missing from its input. Must not fire (control): the input names all of them, so a pair that both drop the same
        // link cannot pass.
        AllRootsAreOpen();
        Data.AddInvoice(Invoice, InvoiceMatter, InvoiceProject);
        var id = Data.AddDocument("matters", M, "everywhere.pdf",
            ("_sprk_relatedmatter_value", RelatedMatter), ("_sprk_project_value", Project), ("_sprk_relatedproject_value", RelatedProject),
            ("_sprk_workassignment_value", WorkAssignment), ("_sprk_relatedworkassignment_value", RelatedWorkAssignment),
            ("_sprk_invoice_value", Invoice));

        var (list, delete, listed) = await BothPathsAsync(id);

        delete.Should().Equal(list, "one row, one rule input, whichever path decides it");
        listed.Should().ContainSingle("the row is listed (every root is open)").Which.RuleRoots.Should().Equal(list,
            "the DTO carries the input the list decided the row on, which the per-row canDelete reuses");
        var named = list.Select(l => l.LookupValue).ToList();
        named.Should().Contain(new[] { M, RelatedMatter, Project, RelatedProject, WorkAssignment, RelatedWorkAssignment, InvoiceMatter, InvoiceProject }
            .Select(g => g.ToString("D")), "every root link and the invoice's live roots are in the input");
    }

    [Theory]
    [MemberData(nameof(OtherRootLinkColumns))]
    public async Task ADocumentWithOneRootLinkSet_IsDecidedOnTheSameRoots_ByBothPaths(string column)
    {
        // Must fire: one link at a time, so a path that drops (or swaps) exactly that column differs from the other.
        AllRootsAreOpen();
        var id = Data.AddDocument("matters", M, "one-link.pdf", (column, RootOf(column)));

        var (list, delete, listed) = await BothPathsAsync(id);

        delete.Should().Equal(list);
        list.Select(l => l.LookupValue).Should().Contain(RootOf(column).ToString("D"), $"{column} names a root of the row");
        listed.Should().ContainSingle().Which.RuleRoots.Should().Equal(list);
    }

    [Theory]
    [MemberData(nameof(AllRootLinkColumns))]
    public async Task ARootLinkColumnTheReadDidNotReturn_IsUnreadableOnBothPaths(string column)
    {
        // Must fire: a column Dataverse did not return is not "not filed there" on either path (fail closed). The list then
        // withholds the row, so only the rule input both paths hand the flag read can be compared.
        AllRootsAreOpen();
        var id = Data.AddDocument("matters", M, "masked.pdf");
        Data.MaskedColumns.Add(column);

        var (list, delete, _) = await BothPathsAsync(id);

        delete.Should().Equal(list);
        list.Select(l => l.LookupValue).Should().Contain(ExternalDataService.DocumentRootLinks.Unreadable, $"{column} was not read");
    }

    [Fact]
    public async Task AMalformedRootLink_IsDecidedOnTheSameRoots_ByBothPaths()
    {
        // Must fire: a link that is not a GUID is carried as it came on both paths (the rule withholds it).
        AllRootsAreOpen();
        var id = Data.AddDocumentRaw("matters", M, "malformed.pdf", ("_sprk_relatedproject_value", "not-a-guid"));

        var (list, delete, _) = await BothPathsAsync(id);

        delete.Should().Equal(list);
        list.Select(l => l.LookupValue).Should().Contain("not-a-guid");
    }
}
