using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Provenance stores ids, not display values, so the Outlook picker's record number is read at display time:
/// <see cref="SuggestionCandidateAccess.EvaluateForCallerAsync"/> selects each candidate table's reference-number column
/// (named by its <c>sprk_recordtype_ref</c> row) in the SAME caller-scoped (OBO) read that decides the candidate is
/// readable, and returns the values in a <c>Numbers</c> map keyed exactly like <c>Names</c>. Runs the REAL engine
/// (<see cref="IncomingAssociationResolver"/> + ladder) over one scripted rung; the delegated client and the catalog are
/// the mocked boundaries (ADR-038).
/// </summary>
public class SuggestionCandidateNumbersTests
{
    private const string MatterName = "Acme v Widgets";
    private const string MatterNumber = "MAT-0042";
    private const string HiddenNumber = "MAT-9999";

    private readonly Guid _readable = Guid.NewGuid();
    private readonly Guid _hidden = Guid.NewGuid();
    private readonly Mock<IDataverseUserClient> _userClient = new();
    private readonly Mock<ICommunicationDataverseService> _recordTypes = new();
    private readonly List<string> _reads = new();

    public SuggestionCandidateNumbersTests()
    {
        _userClient
            .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => _reads.Add(path))
            .ReturnsAsync((string path, CancellationToken _) =>
            {
                if (path.Contains($"sprk_matters({_hidden})", StringComparison.OrdinalIgnoreCase))
                {
                    return DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied");
                }

                return Ok($"{{\"sprk_mattername\":\"{MatterName}\",\"sprk_matternumber\":\"{MatterNumber}\"}}");
            });

        _recordTypes
            .Setup(r => r.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordTypeRow("sprk_matternumber"));
    }

    [Fact]
    public async Task ReadableCandidate_GetsItsRecordNumber_FromTheCallersOwnRead_WithNoExtraRequest()
    {
        var scoped = await EvaluateAsync(
            _recordTypes.Object,
            Match("sprk_regardingmatter", "sprk_matter", _readable),
            Match("sprk_regardingmatter", "sprk_matter", _hidden));

        // Must fire: the readable candidate's number, keyed like its name.
        var key = _readable.ToString("D");
        scoped.Numbers.Should().ContainKey(key).WhoseValue.Should().Be(MatterNumber);
        scoped.Names.Should().ContainKey(key).WhoseValue.Should().Be(MatterName);

        // The number column rides on the existing $select: one read per candidate, none extra.
        _reads.Should().HaveCount(2, "one caller-scoped read per candidate, the number in the same request");
        _reads.Should().ContainSingle(p => p.Contains($"sprk_matters({_readable})", StringComparison.OrdinalIgnoreCase))
            .Which.Should().EndWith("?$select=sprk_mattername,sprk_matternumber");

        // The catalog row is read once per table, not once per candidate.
        _recordTypes.Verify(r => r.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnreadableCandidate_HasNoNumber_AndNeitherMapMentionsIt()
    {
        // The hidden record has a number in Dataverse (MAT-9999); the caller's own read of it is refused (403, set up in
        // the constructor), so neither its id nor its number may appear.
        var scoped = await EvaluateAsync(
            _recordTypes.Object,
            Match("sprk_regardingmatter", "sprk_matter", _readable),
            Match("sprk_regardingmatter", "sprk_matter", _hidden));

        var hiddenKey = _hidden.ToString("D");
        scoped.Numbers.Should().NotContainKey(hiddenKey);
        scoped.Names.Should().NotContainKey(hiddenKey);
        var maps = JsonSerializer.Serialize(new { scoped.Names, scoped.Numbers });
        maps.Should().NotContain(hiddenKey).And.NotContain(HiddenNumber);
        JsonSerializer.Serialize(scoped.Suggestions).Should().NotContain(hiddenKey);
        scoped.Numbers.Keys.Should().BeEquivalentTo(scoped.Names.Keys, "both maps are keyed by the readable candidates only");
    }

    [Fact]
    public async Task TableWithNoNumberColumn_IsReadForItsNameOnly_AndGetsNoNumber()
    {
        var contactId = Guid.NewGuid();
        _recordTypes
            .Setup(r => r.QueryRecordTypeRefAsync("contact", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordTypeRow(null));
        _userClient
            .Setup(c => c.GetAsync(It.Is<string>(p => p.StartsWith("contacts(")), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => _reads.Add(path))
            .ReturnsAsync(Ok("{\"fullname\":\"Synthetic Person\"}"));

        var scoped = await EvaluateAsync(_recordTypes.Object, Match("sprk_regardingperson", "contact", contactId));

        _reads.Should().ContainSingle().Which.Should().EndWith("?$select=fullname");
        scoped.Names.Should().ContainKey(contactId.ToString("D"));
        scoped.Numbers.Should().BeEmpty();
    }

    [Fact]
    public async Task CatalogNamingAColumnTheTableDoesNotHave_CostsTheNumber_NotTheCandidate()
    {
        _recordTypes
            .Setup(r => r.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordTypeRow("sprk_nosuchcolumn"));
        _userClient
            .Setup(c => c.GetAsync(It.Is<string>(p => p.Contains("sprk_nosuchcolumn")), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => _reads.Add(path))
            .ReturnsAsync(DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Could not find a property named 'sprk_nosuchcolumn'"));

        var scoped = await EvaluateAsync(_recordTypes.Object, Match("sprk_regardingmatter", "sprk_matter", _readable));

        scoped.Suggestions.Candidates.Should().ContainSingle().Which.TargetId.Should().Be(_readable.ToString("D"));
        scoped.Names.Should().ContainKey(_readable.ToString("D"));
        scoped.Numbers.Should().BeEmpty();
        _reads.Should().HaveCount(2).And.Contain(p => p.EndsWith("?$select=sprk_mattername"));
    }

    [Theory]
    [InlineData(403, DataverseUserClientErrorCodes.AccessDenied)]
    [InlineData(404, DataverseUserClientErrorCodes.NotFound)]
    public async Task NameOnlyRetryRefused_AfterA400_RemovesTheCandidateEverywhere(int retryStatus, string retryCode)
    {
        // The combined name+number read is rejected as malformed (400), so the name is read again on its own; that
        // retry is refused. A retry is a read like any other: a refusal means the caller may not read the candidate.
        _recordTypes
            .Setup(r => r.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordTypeRow("sprk_nosuchcolumn"));
        _userClient
            .Setup(c => c.GetAsync(It.Is<string>(p => p.Contains($"sprk_matters({_hidden})", StringComparison.OrdinalIgnoreCase)), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => _reads.Add(path))
            .ReturnsAsync((string path, CancellationToken _) => path.Contains("sprk_nosuchcolumn")
                ? DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Could not find a property named 'sprk_nosuchcolumn'")
                : DataverseUserResponse.Fail(retryStatus, retryCode, "refused"));

        var scoped = await EvaluateAsync(_recordTypes.Object, Match("sprk_regardingmatter", "sprk_matter", _hidden));

        // Both reads happened: the combined one, then the name-only retry.
        _reads.Should().HaveCount(2);
        _reads.Should().Contain(p => p.EndsWith("?$select=sprk_mattername,sprk_nosuchcolumn"));
        _reads.Should().Contain(p => p.EndsWith("?$select=sprk_mattername"));

        var hiddenKey = _hidden.ToString("D");
        scoped.Names.Should().NotContainKey(hiddenKey);
        scoped.Numbers.Should().NotContainKey(hiddenKey);
        scoped.Suggestions.Candidates.Should().NotContain(c => c.TargetId == hiddenKey);
        JsonSerializer.Serialize(scoped.Suggestions).Should().NotContain(hiddenKey);

        // The Outlook route's filing verdicts are asked only for named candidates. With none named the search service is
        // never reached (a named candidate would reach it, so a mutation admitting this one fails here too).
        var filingAccess = await Sprk.Bff.Api.Api.Office.OfficeCommunicationsEndpoints.ResolveCandidateFilingAccessAsync(
            searchService: null!, scoped.Suggestions.Candidates, scoped.Names, callerBearerToken: null, CancellationToken.None);
        filingAccess.Should().NotContainKey(hiddenKey);
    }

    [Fact]
    public async Task WithoutACatalog_TheReadSelectsTheNameOnly()
    {
        var scoped = await EvaluateAsync(recordTypes: null, Match("sprk_regardingmatter", "sprk_matter", _readable));

        _reads.Should().ContainSingle().Which.Should().EndWith("?$select=sprk_mattername");
        scoped.Numbers.Should().BeEmpty();
        scoped.Names.Should().ContainKey(_readable.ToString("D"));
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<SuggestionCandidateAccess.CallerScopedSuggestions> EvaluateAsync(
        ICommunicationDataverseService? recordTypes, params RungMatch[] matches)
    {
        var dv = new Mock<IDataverseService>();
        var resolver = new IncomingAssociationResolver(
            new IAssociationRung[] { new ScriptedRung(matches) }, dv.Object, dv.Object, AssociationTestSupport.Mapper(),
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            Mock.Of<ILogger<IncomingAssociationResolver>>());

        return await SuggestionCandidateAccess.EvaluateForCallerAsync(
            Guid.NewGuid(),
            new NormalizedMessage { Direction = CommunicationDirection.Incoming, Subject = "Re: synthetic", From = "a@b.example" },
            new AssociationContext(),
            resolver,
            _userClient.Object,
            recordTypes,
            NullLogger.Instance,
            CancellationToken.None);
    }

    private static RungMatch Match(string field, string entity, Guid id) => new()
    {
        Rung = RungKind.ExplicitReference,
        RegardingFieldName = field,
        Target = new EntityReference(entity, id),
        Confidence = 0.95,
        Provenance = $"explicit reference to {entity} {id:D}",
    };

    private static DataverseEntity RecordTypeRow(string? numberField)
    {
        var row = new DataverseEntity("sprk_recordtype_ref", Guid.NewGuid());
        if (numberField is not null)
        {
            row[RegardingRecordType.RecordNumberFieldColumn] = numberField;
        }

        return row;
    }

    private static DataverseUserResponse Ok(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return DataverseUserResponse.Ok(200, doc.RootElement.Clone());
    }

    private sealed class ScriptedRung(IReadOnlyList<RungMatch> matches) : IAssociationRung
    {
        public RungKind Kind => RungKind.ExplicitReference;

        public int Order => 0;

        public Task<IReadOnlyList<RungMatch>> EvaluateAsync(NormalizedMessage message, AssociationContext context, CancellationToken ct)
            => Task.FromResult(matches);
    }
}
