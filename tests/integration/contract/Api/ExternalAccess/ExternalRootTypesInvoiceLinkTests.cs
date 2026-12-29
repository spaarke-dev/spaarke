using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// #4817: the record route decides the invoice link of a returned root over a principal that composed that root's type alone, through the
/// <see cref="ExternalInvoiceHiding"/> that <c>AddExternalAccess</c> registers and its real predicate (<see cref="InvoiceWorld"/>).
/// </summary>
/// <remarks>
/// The work assignment is the one root table with an invoice link (<see cref="InvoiceLinks.IsRootWithInvoiceLink"/>), and its production
/// module does not return that column, so this host registers the same module with the column readable. A project or a matter has no link
/// to decide. The fetch route needs a live <c>ServiceClient</c> to return rows; <c>Issue4817_ComposedRootTypesTests</c> runs its pipeline
/// over the same predicate.
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalRootTypesInvoiceLinkTests : IClassFixture<ExternalRootTypesInvoiceLinkTests.Fixture>
{
    private const string InvoiceLink = "sprk_regardinginvoice";

    private static readonly Guid Record = Guid.Parse("a4817300-0000-4000-8000-0000000000a1");
    private static readonly Guid Contact = Guid.Parse("a4817300-0000-4000-8000-0000000000c1");
    private static readonly Guid LinkedContact = Guid.Parse("a4817300-0000-4000-8000-0000000000c2");
    private static readonly Guid SystemUser = Guid.Parse("a4817300-0000-4000-8000-000000000051");
    private static readonly Guid OtherFirm = Guid.Parse("a4817300-0000-4000-8000-0000000000f9");

    private readonly Fixture _fixture;

    public ExternalRootTypesInvoiceLinkTests(Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
        _fixture.Sets.Reset();
        _fixture.Sets.ContactRecord = Record;
        _fixture.Sets.LinkedRecord = Record;
        _fixture.FirmReads = 0;
    }

    /// <summary>An internal user sees every link; a contact and a partner see the link of their own firm's invoice only.</summary>
    [Theory]
    [InlineData("contact", true, true, 1)]
    [InlineData("contact", false, false, 1)]
    [InlineData("partner", true, true, 1)]
    [InlineData("partner", false, false, 1)]
    [InlineData("linked user", true, true, 0)]
    [InlineData("linked user", false, true, 0)]
    public async Task AWorkAssignmentsInvoiceLink_IsDecided_OverTheWorkAssignmentsAlone(
        string caller, bool ownFirmsInvoice, bool shown, int firmReads)
    {
        var invoice = _fixture.Invoices.OwnedInvoice();
        if (!ownFirmsInvoice)
            _fixture.Invoices.InvoiceFirm(invoice, OtherFirm);
        RowsNameTheInvoice(invoice);

        var (status, text) = await ReadAsync("sprk_workassignment", $"sprk_workassignmentid,{InvoiceLink}", caller);

        status.Should().Be(HttpStatusCode.OK, text);
        text.Should().NotContain(CallerPrincipalAuthorizationFilterExtensions.RootTypeNotComposedCode);
        _fixture.Sets.Composed.Should().Be("W");
        _fixture.FirmReads.Should().Be(firmReads, "the registered predicate reads the firms of every caller but an internal one");
        using var row = JsonDocument.Parse(text);
        row.RootElement.GetProperty("sprk_workassignmentid").GetString().Should().Be(Record.ToString());
        var link = row.RootElement.GetProperty(InvoiceLink);
        if (shown)
            link.GetProperty("id").GetString().Should().Be(invoice.ToString());
        else
            link.ValueKind.Should().Be(JsonValueKind.Null, "the link of an invoice the caller may not see is blanked");
    }

    [Theory]
    [InlineData("sprk_project", "P", "contact")]
    [InlineData("sprk_project", "P", "partner")]
    [InlineData("sprk_matter", "M", "contact")]
    [InlineData("sprk_matter", "M", "partner")]
    public async Task AProjectOrAMatter_HasNoInvoiceLinkToDecide(string entity, string types, string caller)
    {
        InvoiceLinks.LinkColumnsOf(entity).Should().BeEmpty();
        RowsNameTheInvoice(_fixture.Invoices.OwnedInvoice());

        var (status, text) = await ReadAsync(entity, $"{entity}id", caller);

        status.Should().Be(HttpStatusCode.OK, text);
        text.Should().Contain(Record.ToString()).And.NotContain(InvoiceLink);
        _fixture.Sets.Composed.Should().Be(types);
        _fixture.FirmReads.Should().Be(0);
    }

    private void RowsNameTheInvoice(Guid invoice) =>
        _fixture.DataverseServiceMock
            .Setup(d => d.RetrieveAsync(It.IsAny<string>(), Record, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken _) => new Entity(entity, id)
            {
                [entity + "id"] = id,
                [InvoiceLink] = new EntityReference("sprk_invoice", invoice),
            });

    private async Task<(HttpStatusCode Status, string Body)> ReadAsync(string entity, string select, string caller)
    {
        _fixture.Sets.Clear();
        _fixture.Workforce.Resolution = caller == "contact"
            ? WorkforcePrincipalResolution.ForContact(Contact, "oid", "tid")
            : WorkforcePrincipalResolution.ForSystemUser(SystemUser, Contact, "oid", "tid", linkedHomeContactId: LinkedContact);
        using var client = _fixture.CreateAuthenticatedClient(Array.Empty<Guid>(), workforce: caller != "partner");
        using var response = await client.GetAsync($"/api/v1/external/api/dataverse/record/{entity}/{Record}?$select={select}");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The production work-assignment module, returning its invoice link too.</summary>
    internal static ExternalModuleDescriptor WithInvoiceLink(ExternalModuleDescriptor module) => new()
    {
        Name = module.Name,
        RecordEntity = module.RecordEntity,
        RecordIdAttribute = module.RecordIdAttribute,
        AccessibleRecordIds = module.AccessibleRecordIds,
        StatedRootTypes = module.StatedRootTypes,
        PrimaryNameAttribute = module.PrimaryNameAttribute,
        ReadableColumns = module.ReadableColumns.Append(InvoiceLink).ToHashSet(),
    };

    public sealed class Fixture : ExternalRootTypesReadTests.Fixture
    {
        internal InvoiceWorld Invoices { get; } = new();

        /// <summary>How often the registered predicate read a caller's firms.</summary>
        public int FirmReads { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ExternalDataService>();
                services.AddScoped(_ => Invoices.NewService(AccessibleRecordSetTestFactory.InternalSystemUsers()));
                services.RemoveAll<ExternalParticipationService>();
                services.AddScoped<ExternalParticipationService>(sp => new FirmParticipations(this, sp.GetRequiredService<IHttpContextAccessor>()));

                var module = services.Single(s => s.ImplementationInstance is ExternalModuleDescriptor { RecordEntity: "sprk_workassignment" });
                services.Remove(module);
                services.AddSingleton(WithInvoiceLink((ExternalModuleDescriptor)module.ImplementationInstance!));
            });
        }
    }

    /// <summary>Every contact belongs to <see cref="InvoiceWorld.Firm"/>.</summary>
    private sealed class FirmParticipations(Fixture fixture, IHttpContextAccessor accessor) : StubExternalParticipationService(accessor)
    {
        internal override Task<ActiveOrgMemberships> ReadOrganizationMembershipsAsync(Guid contactId, CancellationToken ct = default)
        {
            fixture.FirmReads++;
            return Task.FromResult(new ActiveOrgMemberships(new[] { InvoiceWorld.Firm }, new[] { InvoiceWorld.Firm }, Unreadable: false));
        }
    }
}
