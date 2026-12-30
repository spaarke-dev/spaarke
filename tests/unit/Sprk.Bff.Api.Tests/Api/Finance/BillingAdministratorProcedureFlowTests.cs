using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ISS-082 (#4452): one run of the Procedure page's work (create, add a version, upload its file, draft, publish) by a caller who holds exactly
/// what <c>config/billing-admin-role-grants.json</c> ships. The routes, the filters, the Procedure and rule set services and the file store are
/// the real ones over ONE in-memory store; the caller's rights and privileges are answered from the role file, never granted by the test. Every
/// earlier test granted Write on the version, which no role gives, so the refusal a billing administrator met was not seen.
/// </summary>
/// <remarks>Maintain-class (ADR-038): the authorization the page depends on, stated from the shipped role.</remarks>
public sealed class BillingAdministratorProcedureFlowTests
{
    private const string Base = "/api/finance/procedures";

    [Fact(DisplayName = "ISS-082: with only the shipped Billing Administrator and Core User grants, a Procedure can be created, versioned, given its file, drafted and published")]
    public async Task TheShippedRole_CarriesTheWholeFlow()
    {
        await using var host = await Host.StartAsync();

        var created = await host.SendAsync("POST", Base, JsonContent.Create(new { name = "Acme OCG", type = "Guideline" }), HttpStatusCode.Created);
        var procedure = created["id"]!.GetValue<Guid>();
        var added = await host.SendAsync("POST", $"{Base}/{procedure}/versions", JsonContent.Create(new { }), HttpStatusCode.Created);
        var version = added["version"]!["id"]!.GetValue<Guid>();
        var versionUrl = $"{Base}/{procedure}/versions/{version}";

        (await host.RightsAsync(ProcedureEntity.VersionEntitySet, version)).Should().Be(AccessRights.Read, "the shipped roles give no Write on a version");

        var stored = await host.SendAsync("PUT", $"{versionUrl}/file", File(), HttpStatusCode.OK);
        await host.SendAsync("POST", $"{versionUrl}/draft", JsonContent.Create(new { }), HttpStatusCode.Accepted);
        await host.RunTheDraftingJobAsync(version, stored["fileId"]!.GetValue<Guid>());
        await host.SendAsync("POST", $"{versionUrl}/publish", JsonContent.Create(new { effectiveFrom = "2027-03-01" }), HttpStatusCode.OK);

        host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<OptionSetValue>(ProcedureEntity.VersionStatusColumn).Value
            .Should().Be(ProcedureEntity.VersionStatusActive);
    }

    [Fact(DisplayName = "ISS-082 must-fire: a caller who reads both and holds Write on neither (the shipped Core User) can neither upload nor draft; nothing is stored or queued")]
    public async Task ReadOnBoth_WriteOnNeither_IsRefused()
    {
        await using var host = await Host.StartAsync();
        var target = host.Store.DraftVersion();
        host.Role.WithoutBillingAdministratorRecordRights = true;
        var versionUrl = $"{Base}/{target.Procedure}/versions/{target.Version}";
        var filesBefore = host.Store.Rows[StoredFileSchema.Entity].Count;

        (await host.RightsAsync(ProcedureEntity.EntitySet, target.Procedure)).Should().Be(AccessRights.Read);
        await host.SendAsync("PUT", $"{versionUrl}/file", File(), HttpStatusCode.Forbidden);
        await host.SendAsync("POST", $"{versionUrl}/draft", JsonContent.Create(new { }), HttpStatusCode.Forbidden);

        host.Store.Rows[StoredFileSchema.Entity].Should().HaveCount(filesBefore);
        host.Queued.Should().BeEmpty();
    }

    [Fact(DisplayName = "ISS-084: with only the shipped grants, a rate card can be imported onto a rate card Procedure's version and published")]
    public async Task TheShippedRole_ImportsAndPublishesARateCard()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();

        (await host.RightsAsync(ProcedureEntity.VersionEntitySet, version)).Should().Be(AccessRights.Read, "the shipped roles give no Write on a version");
        await host.SendGetAsync("/api/finance/ratecards/import-template", HttpStatusCode.OK);
        var imported = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created);
        var card = imported["rateCardId"]!.GetValue<Guid>();
        await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);

        host.Store.Row("sprk_ratecard", card).GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardPublished);
    }

    [Fact(DisplayName = "ISS-084 must-fire: the same caller without Write on the Procedure can neither import nor publish a rate card; no row is written")]
    public async Task RateCard_WithoutWriteOnTheProcedure_IsRefused()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var imported = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created);
        var card = imported["rateCardId"]!.GetValue<Guid>();
        host.Role.WithoutBillingAdministratorRecordRights = true;

        var refused = await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Forbidden);
        await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.Forbidden);

        refused["detail"]!.GetValue<string>().Should().Be("You need Write on this version's Procedure.");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle()
            .Which.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardDraft);
    }

    [Fact(DisplayName = "ISS-083: with only the shipped grants, a version is refused until its rates are published, a leftover draft does not block it, and the draft can be deleted")]
    public async Task TheShippedRole_PublishesARateCardVersion_AndDeletesTheLeftoverDraft()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        var publishVersion = $"{Base}/{procedure}/versions/{version}/publish";
        var body = () => JsonContent.Create(new { effectiveFrom = "2026-01-01" });
        var leftover = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        var wanted = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();

        var refused = await host.SendAsync("POST", publishVersion, body(), HttpStatusCode.Conflict);
        refused["errorCode"]!.GetValue<string>().Should().Be("procedure.rates_missing");

        await host.SendAsync("POST", $"/api/finance/ratecards/{wanted}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);
        await host.SendAsync("POST", publishVersion, body(), HttpStatusCode.OK);
        (await host.SendAsync("DELETE", $"/api/finance/ratecards/{wanted}", null, HttpStatusCode.Conflict))["errorCode"]!.GetValue<string>()
            .Should().Be("ratecard.not_draft", "published rates are never deleted");
        await host.DeleteAsync($"/api/finance/ratecards/{leftover}", HttpStatusCode.NoContent);

        host.Store.Rows["sprk_ratecard"].Should().ContainSingle().Which.Id.Should().Be(wanted);
    }

    [Fact(DisplayName = "ISS-083 must-fire: without Write on the Procedure the draft is not deleted (403)")]
    public async Task DeleteDraft_WithoutWriteOnTheProcedure_IsRefused()
    {
        await using var host = await Host.StartAsync();
        var card = (await host.SendAsync("POST", ImportUrl(await host.RateCardVersionAsync()), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        host.Role.WithoutBillingAdministratorRecordRights = true;

        await host.DeleteAsync($"/api/finance/ratecards/{card}", HttpStatusCode.Forbidden);

        host.Store.Rows["sprk_ratecard"].Should().ContainSingle().Which.Id.Should().Be(card);
    }

    [Theory(DisplayName = "ISS-083 must-fire (uac-r2): only a card that says Draft is deleted; a Published one and one without a status are 409 ratecard.not_draft and kept")]
    [InlineData(RateCardImportService.CardPublished)]
    [InlineData(null)]
    public async Task DeleteDraft_NotADraft_IsKept(int? status)
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var card = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        host.Store.ConcurrentWrite("sprk_ratecard", card, new() { ["statuscode"] = status is { } s ? new OptionSetValue(s) : null! });

        var refused = await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.Conflict);

        refused["errorCode"]!.GetValue<string>().Should().Be("ratecard.not_draft");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle();
    }

    [Fact(DisplayName = "ISS-083 must-fire: a draft that changed after it was read (published meanwhile) is refused 409 ratecard.changed and kept")]
    public async Task DeleteDraft_ChangedMeanwhile_IsKept()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var card = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        var reads = 0;
        host.Store.AfterQuery = q =>
        {
            if (q.EntityName == "sprk_ratecard" && q.ColumnSet.Columns.Contains("versionnumber") && reads++ == 0)
            {
                host.Store.ConcurrentWrite("sprk_ratecard", card, new() { ["statuscode"] = new OptionSetValue(RateCardImportService.CardPublished) });
            }
        };

        var refused = await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.Conflict);

        refused["errorCode"]!.GetValue<string>().Should().Be("ratecard.changed");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle();
    }

    [Theory(DisplayName = "ISS-083: a second card is published only when billing could still choose one rate")]
    [InlineData("800", HttpStatusCode.OK)]        // the same amounts
    [InlineData("900", HttpStatusCode.Conflict)]  // another amount for the same timekeeper and dates
    public async Task PublishingASecondCard_ThatDisagrees_IsRefused(string approved, HttpStatusCode expected)
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        async Task<Guid> ImportAsync(string rate) => (await host.SendAsync("POST", ImportUrl(version), WorkbookAt(rate), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        await host.SendAsync("POST", $"/api/finance/ratecards/{await ImportAsync("800")}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);
        var second = await ImportAsync(approved);

        var answer = await host.SendAsync("POST", $"/api/finance/ratecards/{second}/publish", JsonContent.Create(new { }), expected);

        if (expected == HttpStatusCode.Conflict)
        {
            answer["errorCode"]!.GetValue<string>().Should().Be("ratecard.conflict");
            answer["detail"]!.GetValue<string>().Should().Contain("Jane Partner", "the caller may read the cards, so the text names the rate to correct");
            host.Role.WithoutRateCardRead = true;
            (await host.SendAsync("POST", $"/api/finance/ratecards/{second}/publish", JsonContent.Create(new { }), expected))["detail"]!.GetValue<string>()
                .Should().NotContain("Jane Partner", "a caller who may not read them learns nothing from them");
        }

        host.Store.Row("sprk_ratecard", second).GetAttributeValue<OptionSetValue>("statuscode").Value
            .Should().Be(expected == HttpStatusCode.OK ? RateCardImportService.CardPublished : RateCardImportService.CardDraft);
    }

    [Fact(DisplayName = "ISS-083 must-fire (uac-r2): of two overlapping publishes of cards that disagree, only one is Published")]
    public async Task TwoOverlappingCardPublishes_OnlyOneIsPublished()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        async Task<Guid> ImportAsync(string rate) => (await host.SendAsync("POST", ImportUrl(version), WorkbookAt(rate), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        var (first, second) = (await ImportAsync("800"), await ImportAsync("900"));
        // The other publish runs whole, right after this one read the version's published rates and found none.
        host.AfterThePublishedRatesAreRead(() =>
            host.SendAsync("POST", $"/api/finance/ratecards/{second}/publish", JsonContent.Create(new { }), HttpStatusCode.OK));

        var refused = await host.SendAsync("POST", $"/api/finance/ratecards/{first}/publish", JsonContent.Create(new { }), HttpStatusCode.Conflict);

        refused["errorCode"]!.GetValue<string>().Should().Be("ratecard.changed");
        host.StatusOfCard(first).Should().Be(RateCardImportService.CardDraft);
        host.StatusOfCard(second).Should().Be(RateCardImportService.CardPublished);
    }

    [Fact(DisplayName = "ISS-083 must-fire (uac-r2): a card published while its version is being published stops the version's publish")]
    public async Task ACardPublishedDuringTheVersionsPublish_StopsIt()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        async Task<Guid> ImportAsync() => (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        var (first, second) = (await ImportAsync(), await ImportAsync());
        await host.SendAsync("POST", $"/api/finance/ratecards/{first}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);
        host.AfterThePublishedRatesAreRead(() =>
            host.SendAsync("POST", $"/api/finance/ratecards/{second}/publish", JsonContent.Create(new { }), HttpStatusCode.OK));

        await host.SendAsync("POST", $"{Base}/{procedure}/versions/{version}/publish", JsonContent.Create(new { effectiveFrom = "2026-01-01" }), HttpStatusCode.Conflict);

        host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<OptionSetValue>(ProcedureEntity.VersionStatusColumn).Value
            .Should().Be(ProcedureEntity.VersionStatusDraft);
    }

    [Fact(DisplayName = "ISS-083 must-fire (uac-r2): a caller who may not read rate cards gets none listed, is told so, and a delete answers as for a card that is not there")]
    public async Task WithoutReadOnTheCards_NoneIsListed_AndTheDeleteIsNotFound()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        var card = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();

        var seen = await host.SendAsync("GET", $"{Base}/{procedure}", null, HttpStatusCode.OK);
        seen["rateCardsHidden"]!.GetValue<bool>().Should().BeFalse();
        seen["versions"]![0]!["rateCards"]!.AsArray().Should().ContainSingle().Which!["id"]!.GetValue<Guid>().Should().Be(card);

        host.Role.WithoutRateCardRead = true;
        var hidden = await host.SendAsync("GET", $"{Base}/{procedure}", null, HttpStatusCode.OK);
        hidden["rateCardsHidden"]!.GetValue<bool>().Should().BeTrue();
        hidden["versions"]![0]!["rateCards"]!.AsArray().Should().BeEmpty();
        var unreadable = await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.NotFound);
        var missing = await host.SendAsync("DELETE", $"/api/finance/ratecards/{Guid.NewGuid()}", null, HttpStatusCode.NotFound);

        unreadable["errorCode"]!.GetValue<string>().Should().Be("ratecard.not_found");
        unreadable["detail"]!.GetValue<string>().Should().Be(missing["detail"]!.GetValue<string>());
        missing["errorCode"]!.GetValue<string>().Should().Be("ratecard.not_found");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle();
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2 F1): while its import runs, a card is not listed, cannot be published and cannot be deleted; afterwards it is whole")]
    public async Task ACardBeingImported_IsOutOfReach()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        var seenDuring = new List<string>();
        async Task TryAllAsync(string when)
        {
            var card = host.Store.Rows["sprk_ratecard"].Single().Id;
            var view = await host.SendAsync("GET", $"{Base}/{procedure}", null, HttpStatusCode.OK);
            view["versions"]![0]!["rateCards"]!.AsArray().Should().BeEmpty(when);
            await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.Forbidden);
            await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.NotFound);
            seenDuring.Add(when);
        }

        host.Store.BeforeCreate = async entity =>
        {
            if (entity.LogicalName == "sprk_ratecardrate" && host.Store.Rows.GetValueOrDefault("sprk_ratecardrate")?.Count == 1)
            {
                await TryAllAsync("after the first rate");
            }
            else if (entity.LogicalName == StoredFileSchema.Entity)
            {
                await TryAllAsync("while the workbook is stored");
            }
        };

        var card = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();

        seenDuring.Should().Equal("after the first rate", "while the workbook is stored");
        host.StatusOfCard(card).Should().Be(RateCardImportService.CardDraft);
        host.Store.Rows["sprk_ratecardrate"].Should().HaveCount(3);
        (await host.SendAsync("GET", $"{Base}/{procedure}", null, HttpStatusCode.OK))["versions"]![0]!["rateCards"]!.AsArray().Should().ContainSingle();
        await host.SendAsync("POST", $"/api/finance/ratecards/{card}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2 F2): a conflict between two Published cards does not refuse a card that has no part in it")]
    public async Task PublishingACard_IsNotRefusedForOthersConflict()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        async Task<Guid> ImportAsync(HttpContent workbook) => (await host.SendAsync("POST", ImportUrl(version), workbook, HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        foreach (var rate in new[] { "800", "900" })
        {
            // Published around the check, as a direct edit could.
            host.Store.ConcurrentWrite("sprk_ratecard", await ImportAsync(WorkbookAt(rate)), new() { ["statuscode"] = new OptionSetValue(RateCardImportService.CardPublished) });
        }

        var other = await ImportAsync(WorkbookAt("500", "Pat Associate"));
        await host.SendAsync("POST", $"/api/finance/ratecards/{other}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);

        host.StatusOfCard(other).Should().Be(RateCardImportService.CardPublished);
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2): a card whose rates start later is judged from their own first day, and the refusal names that day")]
    public async Task PublishingACard_ForALaterPeriod_IsJudgedFromItsOwnStart()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        async Task<Guid> ImportAsync(HttpContent workbook) => (await host.SendAsync("POST", ImportUrl(version), workbook, HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        await host.SendAsync("POST", $"/api/finance/ratecards/{await ImportAsync(WorkbookAt("800"))}/publish", JsonContent.Create(new { }), HttpStatusCode.OK);
        var later = await ImportAsync(WorkbookAt("900", rateFrom: "2026-07-01"));

        var refused = await host.SendAsync("POST", $"/api/finance/ratecards/{later}/publish", JsonContent.Create(new { }), HttpStatusCode.Conflict);

        refused["errorCode"]!.GetValue<string>().Should().Be("ratecard.conflict");
        refused["detail"]!.GetValue<string>().Should().Contain("2026-07-01");
        host.StatusOfCard(later).Should().Be(RateCardImportService.CardDraft);
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2): cards whose rights cannot be told, and cards that cannot be read, are never shown as cards or as 'none'")]
    public async Task CardsThatCannotBeTold_AreNotListed_AndNotCalledNone()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created);
        async Task BothAreUnknownAsync(string why)
        {
            var view = await host.SendAsync("GET", $"{Base}/{procedure}", null, HttpStatusCode.OK);
            view["rateCardsHidden"].Should().BeNull(why);
            view["versions"]![0]!["rateCards"].Should().BeNull(why);
        }

        host.Role.RateCardReadHasNoAnswer = true;
        await BothAreUnknownAsync("the caller's rights could not be asked");

        host.Role.RateCardReadHasNoAnswer = false;
        host.Store.AfterQuery = q =>
        {
            if (q.EntityName == "sprk_ratecard") throw new InvalidOperationException("simulated read failure");
        };
        await BothAreUnknownAsync("the cards could not be read");
    }

    [Theory(DisplayName = "#4465 must-fire (uac-r2): a version refused for conflicting rates names the rate only to a caller who may read the cards")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishingAVersion_WithConflictingRates_NamesTheRateOnlyToAReader(bool withoutRead)
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var procedure = host.Store.Row(ProcedureEntity.VersionEntity, version).GetAttributeValue<EntityReference>("sprk_procedure").Id;
        foreach (var rate in new[] { "800", "900" })
        {
            var card = (await host.SendAsync("POST", ImportUrl(version), WorkbookAt(rate), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
            host.Store.ConcurrentWrite("sprk_ratecard", card, new() { ["statuscode"] = new OptionSetValue(RateCardImportService.CardPublished) });
        }

        host.Role.WithoutRateCardRead = withoutRead;
        var refused = await host.SendAsync("POST", $"{Base}/{procedure}/versions/{version}/publish", JsonContent.Create(new { effectiveFrom = "2026-01-01" }), HttpStatusCode.Conflict);

        refused["errorCode"]!.GetValue<string>().Should().Be("procedure.rates_conflict");
        refused["detail"]!.GetValue<string>().Contains("Jane Partner", StringComparison.Ordinal).Should().Be(!withoutRead);
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2): a draft moved to another version after the check is kept (409 version_changed); a delete with no answer says it may not have happened (500 delete_failed)")]
    public async Task DeleteDraft_MovedMeanwhile_OrWithoutAnAnswer()
    {
        await using var host = await Host.StartAsync();
        var version = await host.RateCardVersionAsync();
        var card = (await host.SendAsync("POST", ImportUrl(version), Workbook(), HttpStatusCode.Created))["rateCardId"]!.GetValue<Guid>();
        host.Store.TransactionOutcomeUnknown = true;
        (await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.InternalServerError))["errorCode"]!.GetValue<string>()
            .Should().Be("ratecard.delete_failed");
        host.Store.TransactionOutcomeUnknown = false;

        host.Store.AfterQuery = q =>
        {
            if (q.EntityName == "sprk_ratecard" && q.ColumnSet.Columns is ["sprk_procedureversion"]) // the route's own check has read it
            {
                host.Store.AfterQuery = null;
                host.Store.ConcurrentWrite("sprk_ratecard", card, new() { ["sprk_procedureversion"] = new EntityReference(ProcedureEntity.VersionEntity, Guid.NewGuid()) });
            }
        };
        (await host.SendAsync("DELETE", $"/api/finance/ratecards/{card}", null, HttpStatusCode.Conflict))["errorCode"]!.GetValue<string>()
            .Should().Be("ratecard.version_changed");
        host.Store.Rows["sprk_ratecard"].Should().ContainSingle();
    }

    private static MultipartFormDataContent WorkbookAt(string approved, string timekeeper = "Jane Partner", string rateFrom = "2026-01-01") => new()
    {
        {
            new ByteArrayContent(RateCardImportServiceTests.Workbook(
                [RateCardImportServiceTests.Tk(timekeeper)], [RateCardImportServiceTests.Rate(timekeeper, null, approved, from: rateFrom)])),
            "file", "rates.xlsx"
        },
    };

    private static string ImportUrl(Guid version) => $"/api/finance/ratecards/import?procedureVersionId={version}&name=2027%20rates";

    private static MultipartFormDataContent Workbook() => new() { { new ByteArrayContent(RateCardImportServiceTests.ValidWorkbook()), "file", "rates.xlsx" } };

    private static MultipartFormDataContent File() => new() { { new ByteArrayContent("%PDF-1.7 guideline"u8.ToArray()), "file", "ocg.pdf" } };

    /// <summary>The caller's rights and privileges, answered from the shipped role file.</summary>
    internal sealed class ShippedRole : CallerRecordAccessProbe, IAccessDataSource
    {
        private readonly Dictionary<string, AccessRights> _administrator = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AccessRights> _coreUser = new(StringComparer.Ordinal);
        private readonly HashSet<string> _privileges = new(StringComparer.Ordinal);

        public ShippedRole()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
            using var file = JsonDocument.Parse(System.IO.File.ReadAllText(RoleFile()));
            var root = file.RootElement;
            foreach (var table in root.GetProperty("adminTables").EnumerateArray())
            {
                foreach (var verb in root.GetProperty("adminVerbs").EnumerateArray())
                {
                    Add(_administrator, table.GetProperty("logicalName").GetString()!, table.GetProperty("schemaName").GetString()!, verb);
                }
            }

            foreach (var grant in root.GetProperty("procedureGrants").EnumerateArray())
            {
                Add(_administrator, grant.GetProperty("table").GetString()!, grant.GetProperty("table").GetString()!, grant);
            }

            foreach (var grant in root.GetProperty("rateCardGrants").EnumerateArray())
            {
                Add(_administrator, grant.GetProperty("table").GetString()!, grant.GetProperty("schemaName").GetString()!, grant);
            }

            foreach (var grant in root.GetProperty("coreUser").GetProperty("grants").EnumerateArray())
            {
                Add(_coreUser, grant.GetProperty("table").GetString()!, grant.GetProperty("table").GetString()!, grant);
            }

            if (CoreUserReadsRateCards())
            {
                _coreUser["sprk_ratecard"] = AccessRights.Read;
            }
        }

        /// <summary>Whether the shipped Core User role itself gives Read on rate cards beyond the caller's own rows (the role source, not the grants file).</summary>
        private static bool CoreUserReadsRateCards()
        {
            var path = Path.Combine(Path.GetDirectoryName(RoleFile())!, "..", "src", "dataverse", "solutions", "SpaarkeMaster", "Roles", "Spaarke Core User.xml");
            return System.Xml.Linq.XDocument.Load(path).Descendants("RolePrivilege")
                .Any(p => (string?)p.Attribute("name") == "prvReadsprk_ratecard" && (string?)p.Attribute("level") is "Local" or "Deep" or "Global");
        }

        /// <summary>The caller may read no rate card.</summary>
        public bool WithoutRateCardRead { get; set; }

        /// <summary>The question whether the caller may read a rate card faults.</summary>
        public bool RateCardReadHasNoAnswer { get; set; }

        /// <summary>The caller keeps the table privileges and Core User's record rights only.</summary>
        public bool WithoutBillingAdministratorRecordRights { get; set; }

        private void Add(Dictionary<string, AccessRights> role, string table, string schemaName, JsonElement grant)
        {
            var verb = grant.GetProperty("verb").GetString()!;
            _privileges.Add($"prv{verb}{schemaName}");

            // Every row here is owned by the customer's restricted-content owner team, so a Basic (own rows) grant gives no right on it.
            if (grant.GetProperty("depth").GetString() != "Basic" && Enum.TryParse<AccessRights>(verb, out var right))
            {
                role[table] = role.GetValueOrDefault(table) | right;
            }
        }

        private AccessRights On(string entitySet)
        {
            var table = entitySet switch
            {
                ProcedureEntity.EntitySet => ProcedureEntity.Entity,
                ProcedureEntity.VersionEntitySet => ProcedureEntity.VersionEntity,
                "sprk_rulesets" => "sprk_ruleset",
                "sprk_ratecards" => "sprk_ratecard",
                _ => throw new InvalidOperationException($"No shipped grant is mapped for {entitySet}."),
            };
            if (table == "sprk_ratecard" && WithoutRateCardRead)
            {
                return AccessRights.None;
            }

            return _coreUser.GetValueOrDefault(table)
                | (WithoutBillingAdministratorRecordRights ? AccessRights.None : _administrator.GetValueOrDefault(table));
        }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is null ? AccessRights.None : On(entitySet));

        public override async Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default) =>
            callerBearerToken is null ? null : await GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct);

        public override Task<bool> CallerHoldsPrivilegeAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is not null && _privileges.Contains(privilegeName));

        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is not null && _privileges.Contains(privilegeName) ? CallerPrivilegeAnswer.Held : CallerPrivilegeAnswer.NotHeld);

        public Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("No document is asked about here.");

        public Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
            RateCardReadHasNoAnswer && entitySetName == "sprk_ratecards"
                ? throw new HttpRequestException("simulated: the rights question got no answer")
                : Task.FromResult(new AccessSnapshot { UserId = userId, ResourceId = recordId.ToString(), AccessRights = On(entitySetName) });

        private static string RoleFile()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "config", "billing-admin-role-grants.json");
                if (System.IO.File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("config/billing-admin-role-grants.json was not found above the test output folder.");
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly IdempotencyService _locks = ProcedureEndpointsTests.Host.NewLocks();
        private readonly Mock<JobSubmissionService> _jobs = ProcedureEndpointsTests.Host.NewJobs();
        private WebApplication _app = null!;
        private HttpClient _client = null!;

        public RuleSetServiceTests.Harness Store { get; } = new();
        public ShippedRole Role { get; } = new();
        public List<JobContract> Queued { get; } = [];

        public static async Task<Host> StartAsync()
        {
            var host = new Host();
            host.TheStoreAnswersReadsAndConditionalUpdatesByIdToo();
            host._jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback((JobContract job, CancellationToken _) => host.Queued.Add(job))
                .Returns(Task.CompletedTask);
            var entities = host.Store.Entities.Object;
            var rig = new StoredFileRig();
            var ruleSets = host.Store.Service();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = FinanceAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = FinanceAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, FinanceAuthzTestAuthHandler>(FinanceAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            StatedCaller.Register(builder.Services);
            builder.Services.AddOptions<EbillingOptions>().Configure(o =>
            {
                o.Enabled = true;
                o.MaxSubmissionFileSizeMb = 25;
            });
            builder.Services.AddSingleton<IIdempotencyService>(host._locks);
            builder.Services.AddSingleton(ruleSets);
            builder.Services.AddSingleton(host._jobs.Object);
            var files = new StoredFileService(
                entities, rig.Blobs, host.Role, rig.Owners.Object, rig.Provider, rig.Dataverse.Columns, NullLogger<StoredFileService>.Instance);
            builder.Services.AddSingleton(files);
            builder.Services.AddSingleton(new RateCardImportService(
                entities, files, host.Store.Ownership.Object, NullLogger<RateCardImportService>.Instance));
            builder.Services.AddSingleton(new ProcedureService(
                entities, ruleSets,
                (SignalClosureService)RuntimeHelpers.GetUninitializedObject(typeof(SignalClosureService)), // retire only
                (AffectedInvoiceCounter)RuntimeHelpers.GetUninitializedObject(typeof(AffectedInvoiceCounter)), // retire only
                host.Store.Ownership.Object, NullLogger<ProcedureService>.Instance));
            builder.Services.AddSingleton<IAccessDataSource>(host.Role);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddSingleton<CallerRecordAccessProbe>(host.Role);
            builder.Services.AddSingleton(entities);
            builder.WebHost.UseTestServer();
            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();
            host._app.MapProcedureEndpoints();
            host._app.MapRateCardImportEndpoints();
            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        /// <summary>The two by-id members of the store the file store uses and the shared harness does not have.</summary>
        private void TheStoreAnswersReadsAndConditionalUpdatesByIdToo()
        {
            Store.Entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    if (Store.Rows.GetValueOrDefault(table)?.SingleOrDefault(r => r.Id == id) is not { } row)
                    {
                        return Task.FromException<Entity>(StoredFileDataverse.NotFound());
                    }

                    var answer = new Entity(table, id) { RowVersion = Store.RowVersions[id].ToString(System.Globalization.CultureInfo.InvariantCulture) };
                    foreach (var column in columns.Where(row.Contains))
                    {
                        answer[column] = row[column];
                    }

                    return Task.FromResult(answer);
                });
            Store.Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    version.Should().Be(Store.RowVersions[id].ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Store.ConcurrentWrite(table, id, fields);
                    return Task.CompletedTask;
                });
        }

        public Task<AccessRights> RightsAsync(string entitySet, Guid id) => Role.GetCallerRightsAsync("caller-token", entitySet, id);

        /// <summary>A rate card Procedure of the seeded firm and its Draft version, both through the routes.</summary>
        public async Task<Guid> RateCardVersionAsync()
        {
            Store.Seed(new Entity("transactioncurrency", Guid.NewGuid()) { ["isocurrencycode"] = "USD" });
            var created = await SendAsync("POST", Base,
                JsonContent.Create(new { name = "Acme rates", type = "RateCard", firmId = Store.Rows["sprk_organization"].Single().Id }), HttpStatusCode.Created);
            var added = await SendAsync("POST", $"{Base}/{created["id"]!.GetValue<Guid>()}/versions", JsonContent.Create(new { }), HttpStatusCode.Created);
            return added["version"]!["id"]!.GetValue<Guid>();
        }

        public async Task SendGetAsync(string url, HttpStatusCode expected) =>
            (await _client.SendAsync(RateCardImportEndpointsTests.Req("GET", url))).StatusCode.Should().Be(expected);

        public int StatusOfCard(Guid card) => Store.Row("sprk_ratecard", card).GetAttributeValue<OptionSetValue>("statuscode").Value;

        /// <summary>Runs <paramref name="other"/> once, right after the next read of a version's published rates.</summary>
        public void AfterThePublishedRatesAreRead(Func<Task> other) => Store.AfterQuery = q =>
        {
            if (q.EntityName == "sprk_ratecardrate" && q.LinkEntities.Count > 0)
            {
                Store.AfterQuery = null;
                Task.Run(other).GetAwaiter().GetResult();
            }
        };

        public async Task DeleteAsync(string url, HttpStatusCode expected) =>
            (await _client.SendAsync(RateCardImportEndpointsTests.Req("DELETE", url))).StatusCode.Should().Be(expected);

        public async Task<JsonObject> SendAsync(string method, string url, HttpContent? content, HttpStatusCode expected)
        {
            var response = await _client.SendAsync(RateCardImportEndpointsTests.Req(method, url, content: content));
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(expected, $"{method} {url} answered {body}");
            return JsonNode.Parse(body)!.AsObject();
        }

        /// <summary>What the queued drafting job does with the file, a reviewer's Accept, and the job's release of its pending key.</summary>
        public async Task RunTheDraftingJobAsync(Guid version, Guid file)
        {
            var job = Queued.Should().ContainSingle().Subject;
            var (headline, template) = BillingRuleDraftTranslator.Wording(RuleType.TimeIncrement);
            var rule = new DraftedRule(
                nameof(RuleType.TimeIncrement), """{"type":"TimeIncrement","incrementHours":0.1}""", template, headline, "Flag",
                "Time must be billed in tenth-hour increments.", "Section 4");
            var added = await Store.Service().AddDraftsAsync(version, file, [rule], [], Guid.NewGuid(), CancellationToken.None);
            added.Kind.Should().Be(RuleSetOutcomeKind.Done, added.Detail);
            foreach (var draft in Store.Rows["sprk_policyversion"].Select(r => r.Id).ToList())
            {
                Store.ConcurrentWrite("sprk_policyversion", draft, new Dictionary<string, object>
                {
                    ["sprk_proposalstatus"] = new OptionSetValue((int)ProposalState.Accepted),
                });
            }

            await _locks.ReleaseProcessingLockAsync(
                BillingRuleDraftJobHandler.PendingKeyFor(version), BillingRuleDraftJobHandler.PendingOwnerFor(job.JobId), CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
