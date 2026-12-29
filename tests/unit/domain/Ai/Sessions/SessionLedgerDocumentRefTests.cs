using FluentAssertions;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai.Chat;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.Sessions;

/// <summary>What a ledger output belongs to (<see cref="SessionLedger.DocumentRefOf"/>).</summary>
public class SessionLedgerDocumentRefTests
{
    private const string Active = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string Own = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
    private const string Item = "01ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string Drive = "b!drive";

    [Theory]
    [InlineData(Active, Own, null, Active + ";" + Own)]
    [InlineData(Own, Own, null, Own)]
    [InlineData(Active, null, null, Active)]
    [InlineData(null, Own, null, Own)]
    [InlineData(null, "7C9E6679742540DE944BE07FC1F90AE7", null, Own)]
    [InlineData(null, Item, Drive, "spe:" + Drive + "|" + Item)]
    [InlineData(Active, Item, Drive, Active + ";spe:" + Drive + "|" + Item)]
    [InlineData(null, Item, null, "spe:|" + Item)]
    [InlineData(null, null, null, SessionLedger.NoDocument)]
    [InlineData(null, "00000000-0000-0000-0000-000000000000", null, SessionLedger.NoDocument)]
    public void IsTheSessionsDocument_AndTheActiveOneWhenItIsAnother(string? active, string? own, string? drive, string expected) =>
        SessionLedger.DocumentRefOf(Session(active, own, drive)).Should().Be(expected);

    [Theory]
    [InlineData("sprk_analysis", Own, null, "analysis:" + Own)]
    [InlineData("sprk_analysisoutput", Own, null, "analysis:" + Own)]
    [InlineData("sprk_analysis", Own, Active, Active + ";analysis:" + Own)]
    [InlineData("sprk_document", Own, null, Own)]
    [InlineData("sprk_document", Own, Active, Active + ";" + Own)]
    [InlineData("sprk_matter", Own, Active, Active + ";record:sprk_matter|" + Own)]
    [InlineData("sprk_matter", Own, null, "record:sprk_matter|" + Own)]
    [InlineData("matter", Own, null, "record:sprk_matter|" + Own)]
    [InlineData("sprk_project", Own, null, "record:sprk_project|" + Own)]
    [InlineData("project", Own, null, "record:sprk_project|" + Own)]
    [InlineData("SPRK_WorkAssignment", Own, null, "record:sprk_workassignment|" + Own)]
    [InlineData("workassignment", Own, null, "record:sprk_workassignment|" + Own)]
    [InlineData("sprk_invoice", Own, null, "record:sprk_invoice|" + Own)]
    [InlineData("invoice", Own, null, "record:sprk_invoice|" + Own)]
    [InlineData("sprk_analysis", "Acme review", null, SessionLedger.UnreadableHost)]
    [InlineData("sprk_document", "Acme review", null, SessionLedger.UnreadableHost)]
    [InlineData("sprk_matter", "Acme review", null, SessionLedger.UnreadableHost)]
    [InlineData("sprk_matter", "00000000-0000-0000-0000-000000000000", null, SessionLedger.UnreadableHost)]
    [InlineData("contact", Own, null, SessionLedger.NoDocument)]
    [InlineData("contact", "Acme review", Active, Active)]
    public void IsWhatTheSessionIsOpenedOnToo(string host, string hostId, string? own, string expected) =>
        SessionLedger.DocumentRefOf(Session(null, own, null) with { HostContext = new ChatHostContext(host, hostId) }).Should().Be(expected);

    [Fact]
    public void ALoadedOutputWithoutAValue_BelongsToTheDocumentTheAdditionalDocumentsAndTheHost()
    {
        const string additional = "1b4e28ba-2fa1-41d2-883f-0016d3cca427";
        var session = Session(null, Own, null) with
        {
            AdditionalDocumentIds = [additional],
            HostContext = new ChatHostContext("sprk_matter", Active),
            Outputs = [Output(null)],
        };

        SessionLedger.WithDocumentRefs(session).Outputs!.Single().DocumentRef.Should().Be($"{additional};{Own};record:sprk_matter|{Active}");
    }

    // ── what a request on the session is checked against ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_document")]
    [InlineData("sprk_analysis")]
    [InlineData("contact")]
    public void NamesEverythingARequestOnTheSessionIsCheckedAgainst_ExceptThePlaybook(string host)
    {
        foreach (var file in new[] { false, true })
        {
            var session = Filled(host, file);
            typeof(ChatSession).GetProperties().Where(member => member.GetValue(session) is null).Select(member => member.Name)
                .Should().BeEmpty("a member this test leaves out could name something the check asks for");
            var checks = new AiAuthorizationFilter.ChatContextChecks();

            AiAuthorizationFilter.AddStoredContext(session, checks, includeDocument: true, includePlaybook: true);

            checks.Undecidable.Should().BeFalse();
            checks.Playbooks.Should().Equal(session.PlaybookId!.Value);
            SessionLedger.SourcesOf(SessionLedger.DocumentRefOf(session)).Should().Contain(SourcesOf(checks));
        }
    }

    [Theory]
    [InlineData("document")]
    [InlineData("additional document")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_document")]
    [InlineData("sprk_analysis")]
    public void NamesNothingThatCanBeRead_WhereTheCheckCannotDecide(string malformed)
    {
        var session = malformed switch
        {
            "document" => Session(null, "Acme review", null),
            "additional document" => Session(null, null, null) with { AdditionalDocumentIds = ["Acme review"] },
            _ => Session(null, null, null) with { HostContext = new ChatHostContext(malformed, "Acme review") },
        };
        var checks = new AiAuthorizationFilter.ChatContextChecks();
        AiAuthorizationFilter.AddStoredContext(session, checks, includeDocument: true, includePlaybook: true);
        checks.Undecidable.Should().BeTrue();

        var source = SessionLedger.SourcesOf(SessionLedger.DocumentRefOf(session)).Should().ContainSingle().Which;

        SessionLedger.DocumentRecordOf(source).Should().BeNull();
        SessionLedger.AnalysisOf(source).Should().BeNull();
        SessionLedger.StoredFileOf(source).Should().BeNull();
        SessionLedger.RecordOf(source).Should().BeNull();
    }

    /// <summary>Every check that was collected, as a source. A kind of check without a case here fails the test.</summary>
    private static List<string> SourcesOf(AiAuthorizationFilter.ChatContextChecks checks) =>
        typeof(AiAuthorizationFilter.ChatContextChecks).GetProperties().SelectMany(kind => kind.Name switch
        {
            nameof(checks.Documents) => checks.Documents.Select(id => id.ToString("D")),
            nameof(checks.Records) => checks.Records.Select(record => SessionLedger.RecordSource(record.EntitySet, record.RecordId)),
            nameof(checks.SpeItems) => checks.SpeItems.Select(item => SessionLedger.StoredFileSource(item.DriveId, item.ItemId)),
            nameof(checks.Analyses) => checks.Analyses.Select(SessionLedger.AnalysisSource),
            nameof(checks.Playbooks) or nameof(checks.Undecidable) or nameof(checks.DropRequestHost) or nameof(checks.DropStoredHostOf) => [],
            _ => throw new InvalidOperationException($"A ledger output has no source for the check '{kind.Name}'."),
        }).ToList();

    /// <summary>A session with a value in every member, each id another one.</summary>
    private static ChatSession Filled(string host, bool file) =>
        new("s", "t", file ? Item : Guid.NewGuid().ToString("D"), Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [],
            new ChatHostContext(host, Guid.NewGuid().ToString("D")), [Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D")], [])
        {
            OwnerOid = Guid.NewGuid().ToString("D"),
            DocumentDriveId = Drive,
            Title = "Acme",
            Outputs = [],
            ToolChains = [],
            WidgetEvents = [],
            Gates = [],
            ContextFingerprints = [],
            AnchoredAnnotations = [],
            DefinedTermsTracking = [],
            ReferenceMap = [],
            ActiveDocument = new ActiveDocumentIdentity(
                ActiveDocumentIdentity.SourceStored, Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), "01ACTIVE", "b!active",
                "Acme.docx", DateTimeOffset.UtcNow, Guid.NewGuid().ToString("D")),
        };

    [Fact]
    public void ALoadedSession_HasAValueInEveryOutput_AndAStoredValueStays()
    {
        var session = Session(null, Own, null) with { Outputs = [Output(null), Output(SessionLedger.NoDocument), Output(Active)] };

        SessionLedger.WithDocumentRefs(session).Outputs!.Select(output => output.DocumentRef)
            .Should().Equal(Own, SessionLedger.NoDocument, Active);
    }

    [Fact]
    public void OutputsOfAFileThatWasStoredWithoutItsDrive_GetTheDriveItWasOpenedFrom()
    {
        var outputs = new[] { Output("spe:|" + Item), Output($"{Active};spe:|{Item}"), Output("spe:|other"), Output(Own) };

        SessionLedger.WithDriveOf(outputs, Item, Drive)!.Select(output => output.DocumentRef)
            .Should().Equal($"spe:{Drive}|{Item}", $"{Active};spe:{Drive}|{Item}", "spe:|other", Own);
        SessionLedger.WithDriveOf(outputs, Item, null).Should().BeSameAs(outputs);
    }

    [Theory]
    [InlineData(Active + ";" + Own, Own, Active, Own + ";" + Active)]
    [InlineData(Own, SessionLedger.NoDocument, Own)]
    [InlineData(SessionLedger.NoDocument, SessionLedger.NoDocument)]
    [InlineData(Own + ";Acme review", Own, "Acme review")]
    [InlineData(";" + Own, Own, "")]
    [InlineData(Own + ";" + SessionLedger.TooManySources, SessionLedger.TooManySources, Own)]
    public void Joined_NeedsEverySourceOnce_InAFixedOrder(string expected, params string[] documentRefs) =>
        SessionLedger.Join(documentRefs).Should().Be(expected);

    [Theory]
    [InlineData(55, true)]
    [InlineData(56, false)]
    public void Joined_IsOneValueThatNamesNothing_WhenItDoesNotFit(int documents, bool fits)
    {
        var refs = Enumerable.Range(1, documents).Select(n => new Guid(n, 0, 0, new byte[8]).ToString("D")).ToList();

        var joined = SessionLedger.Join(refs);

        joined.Should().Be(fits ? string.Join(';', refs) : SessionLedger.TooManySources);
        SessionLedger.SourcesOf(joined).Should().HaveCount(fits ? documents : 1);
        SessionLedger.DocumentRecordOf(SessionLedger.TooManySources).Should().BeNull();
    }

    private static ChatSession Session(string? active, string? own, string? drive) =>
        new("s", "t", own, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [])
        {
            DocumentDriveId = drive,
            ActiveDocument = active is null ? null : new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: active),
        };

    private static SessionOutput Output(string? documentRef) => new()
    {
        Key = "loop@t1",
        BindingId = "loop",
        UcId = "draft",
        Turn = 1,
        Disposition = "compose",
        Payload = default,
        DocumentRef = documentRef,
    };
}
