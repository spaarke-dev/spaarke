using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// Task 160 (D-179, D-181; owner 2026-10-23): the budget inquiry's composer hint and To pre-fill on the plan, the record link chosen
/// by recipient at send time, and the footer that names the record. The Dataverse boundaries are faked at
/// <see cref="IDataverseUserClient"/> (as the caller), <see cref="IFieldMappingDataverseService"/> (the BFF's own read) and
/// <see cref="IContactIdentityStore"/> (the A9 licensed-user read).
/// </summary>
public sealed class BudgetInquiryComposerAndLinkTests
{
    private const string Env = "https://spaarkedev1.crm.dynamics.com";
    private const string Portal = "https://portal.spaarke.test";
    private const string Key = "acme";

    private static readonly Guid Matter = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Firm = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Contact1 = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid Contact2 = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid UserId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid FlaggedUserId = Guid.Parse("77777777-7777-7777-7777-777777777778");

    // sprk_accesspermission option values (ExternalParticipationService / InheritedAccessPermission).
    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;

    // =================================================================================================
    // Composer hint (D-179)
    // =================================================================================================

    [Theory]
    [InlineData("send-budget-inquiry")]
    [InlineData("send-reminder")]
    [InlineData("send-email")]
    public void The_three_message_actions_declare_the_email_composer(string code)
    {
        var action = DecisionActionCatalog.All.Single(a => a.Code == code);

        action.Composer.Should().Be(DecisionActionCatalog.EmailComposer);
        DecisionActionDto.From(action, isRecommended: false).Composer.Should().Be("email");
    }

    [Fact]
    public void No_other_action_declares_a_composer()
    {
        DecisionActionCatalog.All
            .Where(a => a.Code is not ("send-budget-inquiry" or "send-reminder" or "send-email"))
            .Should().OnlyContain(a => a.Composer == null);
    }

    // =================================================================================================
    // To pre-fill (D-179): the matter's outside firm's primary contact, read AS THE CALLER
    // =================================================================================================

    [Fact]
    public async Task Prefill_is_the_outside_firms_primary_contact_with_an_email_address()
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .On($"sprk_organizations({Firm:D})", new { sprk_organizationname = "Acme Law LLP", _sprk_primarycontact1_value = Contact1.ToString("D"), _sprk_primarycontact2_value = Contact2.ToString("D") })
            .On($"contacts({Contact1:D})", new { emailaddress1 = (string?)null, fullname = "No Mail" })
            .On($"contacts({Contact2:D})", new { emailaddress1 = "lead@firm.example", fullname = "Lead Counsel" });

        var recipient = await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None);

        recipient.Should().Be(new OutsideFirmContact(Contact2, "Lead Counsel", "lead@firm.example", Firm, "Acme Law LLP"));
        users.Gets.Should().OnlyContain(p => p.StartsWith("sprk_matters(") || p.StartsWith("sprk_organizations(") || p.StartsWith("contacts("),
            "every read is the caller's own, through the caller's client");
    }

    [Fact]
    public async Task Prefill_is_none_when_the_matter_has_no_outside_firm()
    {
        var users = new Users().On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = (string?)null });

        (await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Prefill_is_never_returned_when_the_caller_cannot_read_the_contact()
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .On($"sprk_organizations({Firm:D})", new { _sprk_primarycontact1_value = Contact1.ToString("D") })
            .Deny($"contacts({Contact1:D})");

        (await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Prefill_is_never_returned_when_the_caller_cannot_read_the_firm()
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .Deny($"sprk_organizations({Firm:D})")
            .On($"contacts({Contact1:D})", new { emailaddress1 = "lead@firm.example", fullname = "Lead" });

        (await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Prefill_reads_nothing_for_a_plan_without_the_inquiry_or_a_core_that_is_not_a_matter()
    {
        var users = new Users();

        (await Access(users).ReadInquiryRecipientAsync(Plan("revise-budget"), Allowed(), CancellationToken.None)).Should().BeNull();
        (await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed() with { CoreTable = "sprk_project" }, CancellationToken.None))
            .Should().BeNull();
        users.Gets.Should().BeEmpty("must-not-fire: only the inquiry on a matter reads a pre-fill");
    }

    [Fact]
    public void The_plan_dto_carries_the_prefill_on_the_inquiry_only()
    {
        var plan = Plan("send-budget-inquiry", "revise-budget");
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), plan,
            inquiryRecipient: new OutsideFirmContact(Contact2, "Lead Counsel", "lead@firm.example"));

        response.Actions[0].PrefillTo.Should().ContainSingle().Which.Should().Be(new DecisionRecipientDto(Contact2, "Lead Counsel", "lead@firm.example"));
        response.Actions[1].PrefillTo.Should().BeNull();
        DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), plan).Actions[0].PrefillTo.Should().BeNull();
    }

    // =================================================================================================
    // Addressee firm pre-fill (issue #3549, DI-194): the firm whose contact supplied the To pre-fill, and only then
    // =================================================================================================

    [Fact]
    public async Task Firm_prefill_is_carried_on_the_inquiry_when_the_firms_contact_supplied_To()
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .On($"sprk_organizations({Firm:D})", new { sprk_organizationname = " Acme Law LLP ", _sprk_primarycontact1_value = Contact1.ToString("D") })
            .On($"contacts({Contact1:D})", new { emailaddress1 = "lead@firm.example", fullname = "Lead Counsel" });

        var recipient = await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None);
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), Plan("send-budget-inquiry"), inquiryRecipient: recipient);

        response.Actions[0].PrefillTo.Should().ContainSingle();
        response.Actions[0].PrefillFirm.Should().Be(new DecisionLookupPrefillDto(Firm, "Acme Law LLP"));
        users.Gets.Count(g => g.StartsWith("sprk_organizations(")).Should().Be(1, "the firm name rides the request the contact resolver already makes");
    }

    [Fact]
    public async Task Firm_prefill_is_none_when_the_firm_has_no_contact_with_an_email_address()
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .On($"sprk_organizations({Firm:D})", new { sprk_organizationname = "Acme Law LLP", _sprk_primarycontact1_value = Contact1.ToString("D") })
            .On($"contacts({Contact1:D})", new { emailaddress1 = (string?)null, fullname = "No Mail" });

        var recipient = await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None);
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), Plan("send-budget-inquiry"), inquiryRecipient: recipient);

        response.Actions[0].PrefillTo.Should().BeNull();
        response.Actions[0].PrefillFirm.Should().BeNull("no To pre-fill, no firm pre-fill");
    }

    [Fact]
    public async Task Firm_prefill_is_none_when_the_matter_has_no_outside_firm()
    {
        var users = new Users().On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = (string?)null });

        var recipient = await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None);
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), Plan("send-budget-inquiry"), inquiryRecipient: recipient);

        response.Actions[0].PrefillTo.Should().BeNull();
        response.Actions[0].PrefillFirm.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Firm_prefill_is_none_when_the_firm_name_is_blank_but_To_is_still_prefilled(string? name)
    {
        var users = new Users()
            .On($"sprk_matters({Matter:D})", new { _sprk_assignedlawfirm1_value = Firm.ToString("D") })
            .On($"sprk_organizations({Firm:D})", new { sprk_organizationname = name, _sprk_primarycontact1_value = Contact1.ToString("D") })
            .On($"contacts({Contact1:D})", new { emailaddress1 = "lead@firm.example", fullname = "Lead Counsel" });

        var recipient = await Access(users).ReadInquiryRecipientAsync(InquiryPlan(), Allowed(), CancellationToken.None);
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), Plan("send-budget-inquiry"), inquiryRecipient: recipient);

        response.Actions[0].PrefillTo.Should().ContainSingle();
        response.Actions[0].PrefillFirm.Should().BeNull();
    }

    [Fact]
    public void Firm_prefill_is_never_carried_on_another_action()
    {
        var plan = Plan("send-budget-inquiry", "revise-budget");
        var response = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), plan,
            inquiryRecipient: new OutsideFirmContact(Contact2, "Lead Counsel", "lead@firm.example", Firm, "Acme Law LLP"));

        response.Actions[0].PrefillFirm.Should().NotBeNull();
        response.Actions[1].PrefillFirm.Should().BeNull();
        var nextSteps = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(),
            new ResolvedDecisionPlan([], [DecisionActionCatalog.All.Single(a => a.Code == "send-budget-inquiry")], []),
            inquiryRecipient: new OutsideFirmContact(Contact2, "Lead Counsel", "lead@firm.example", Firm, "Acme Law LLP"));
        nextSteps.NextSteps.Should().ContainSingle().Which.PrefillFirm.Should().BeNull("a Next step never carries a pre-fill");
    }

    [Fact]
    public void Firm_prefill_serializes_only_when_present()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var plan = Plan("send-budget-inquiry");
        var with = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), plan,
            inquiryRecipient: new OutsideFirmContact(Contact2, "Lead Counsel", "lead@firm.example", Firm, "Acme Law LLP"));
        var without = DecisionPlanResponse.From(Guid.NewGuid(), DecisionLane.Decide, Guid.NewGuid(), plan);

        JsonSerializer.Serialize(with.Actions[0], options).Should().Contain($"\"prefillFirm\":{{\"id\":\"{Firm:D}\",\"name\":\"Acme Law LLP\"}}");
        JsonSerializer.Serialize(without.Actions[0], options).Should().NotContain("prefillFirm");
    }

    // =================================================================================================
    // The portal link builder (D-181): the token overload, and the enum overload unchanged (must-not-fire)
    // =================================================================================================

    [Theory]
    [InlineData(ExternalGrantRootType.Project, "project")]
    [InlineData(ExternalGrantRootType.Matter, "matter")]
    [InlineData(ExternalGrantRootType.WorkAssignment, "workassignment")]
    public void The_enum_overload_returns_the_same_link_as_before(ExternalGrantRootType type, string token)
    {
        var id = Guid.NewGuid();

        GrantAccessNotifier.BuildPortalLink(Portal + "/", Key, type, id).Should().Be($"{Portal}/?customer={Key}&record={token}:{id:D}");
        GrantAccessNotifier.BuildPortalLink(Portal, Key, token, id).Should().Be($"{Portal}/?customer={Key}&record={token}:{id:D}");
    }

    [Theory]
    [InlineData("event")]
    [InlineData("Matter")]
    [InlineData("matter:x")]
    [InlineData("")]
    public void The_token_overload_refuses_a_token_the_portal_does_not_parse(string token)
    {
        GrantAccessNotifier.BuildPortalLink(Portal, Key, token, Guid.NewGuid()).Should().BeNull();
    }

    [Fact]
    public void The_token_overload_applies_the_same_url_and_key_rules()
    {
        GrantAccessNotifier.BuildPortalLink("http://portal.test", Key, "matter", Guid.NewGuid()).Should().BeNull();
        GrantAccessNotifier.BuildPortalLink(Portal, " ", "matter", Guid.NewGuid()).Should().BeNull();
        GrantAccessNotifier.BuildPortalLink(Portal, Key, "matter", Guid.Empty).Should().BeNull();
    }

    // =================================================================================================
    // The link by recipient (D-181; owner 2026-10-23: an ENABLED systemuser gets the app link, sprk_isexternal included)
    // =================================================================================================

    [Fact]
    public async Task All_internal_recipients_get_the_app_link_and_no_portal_link()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example", "b@spaarke.example"]);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "b@spaarke.example"], CancellationToken.None);

        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord");
    }

    [Fact]
    public async Task All_external_recipients_get_the_portal_link_and_no_app_link()
    {
        var facts = Facts(internalAddresses: []);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["counsel@firm.example"], CancellationToken.None);

        extras.LinkLines.Should().Equal(
            $"Open this matter in the Spaarke portal (if you have portal access): {Portal}/?customer={Key}&record=matter:{Matter:D}");
    }

    [Fact]
    public async Task Mixed_recipients_get_both_lines_each_labelled_for_its_audience()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"]);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "counsel@firm.example"], CancellationToken.None);

        extras.LinkLines.Should().Equal(
            $"Spaarke users, open this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord",
            $"External recipients, open this matter in the Spaarke portal (if you have portal access): {Portal}/?customer={Key}&record=matter:{Matter:D}");
    }

    [Fact]
    public async Task A_disabled_systemuser_is_external()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"], disabled: true);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None);

        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in the Spaarke portal (if you have portal access): ");
    }

    [Fact]
    public async Task A_recipient_whose_user_read_fails_is_treated_as_external_and_logged()
    {
        var log = new Warnings();
        var facts = Facts(internalAddresses: [], readFails: true, log: log);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None);

        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in the Spaarke portal (if you have portal access): ");
        log.Lines.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("sprk_event", Portal, Key)]
    [InlineData("sprk_matter", Portal, null)]
    [InlineData("sprk_matter", "http://portal.spaarke.test", Key)]
    [InlineData("sprk_matter", null, Key)]
    public async Task No_portal_line_for_an_unparsed_type_no_key_or_an_unusable_portal_url_and_a_warning_is_logged(
        string coreType, string? portalUrl, string? key)
    {
        var log = new Warnings();
        var facts = Facts(internalAddresses: [], portalUrl: portalUrl, customerKey: key, log: log);

        var extras = await facts.ResolveAsync(coreType, Matter, ["counsel@firm.example"], CancellationToken.None);

        extras.LinkLines.Should().BeEmpty();
        log.Lines.Should().ContainSingle(w => w.Contains("portal link", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task No_app_line_when_the_environment_url_is_not_https()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"], environmentUrl: "http://spaarkedev1.crm.dynamics.com");

        (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).LinkLines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_link_is_built_only_from_configured_bases_a_token_and_a_guid_never_from_a_recipient()
    {
        var facts = Facts(internalAddresses: []);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["x@evil.example?record=matter:00000000-0000-0000-0000-000000000000"], CancellationToken.None);

        extras.LinkLines.Should().ContainSingle().Which.Should().NotContain("evil");
    }

    // =================================================================================================
    // K3 (fix round 1): the recipient reads run concurrently, capped, under ONE deadline
    // =================================================================================================

    [Fact]
    public async Task Recipients_are_checked_concurrently_and_at_most_ten_at_a_time()
    {
        var inFlight = 0;
        var max = 0;
        var addresses = Enumerable.Range(0, 12).Select(i => $"u{i}@spaarke.example").ToArray();
        var facts = Facts(internalAddresses: [], classify: async email =>
        {
            var now = Interlocked.Increment(ref inFlight);
            lock (addresses) max = Math.Max(max, now);
            await Task.Delay(40);
            Interlocked.Decrement(ref inFlight);
            return SystemUserEmailLookup.Of(new SystemUserEmailRow(UserId, false, email, null));
        });

        var extras = await facts.ResolveAsync("sprk_matter", Matter, addresses, CancellationToken.None);

        max.Should().Be(10, "twelve recipients are checked ten at a time, not one after another");
        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in Spaarke: ", "all twelve were classified");
    }

    [Fact]
    public async Task A_recipient_check_that_never_returns_is_external_after_the_one_deadline_and_the_rest_are_kept()
    {
        var log = new Warnings();
        var facts = Facts(
            internalAddresses: [], log: log, readDeadline: TimeSpan.FromMilliseconds(150),
            classify: email => email.StartsWith("slow@", StringComparison.Ordinal)
                ? new TaskCompletionSource<SystemUserEmailLookup>().Task // never completes, ignores the token
                : Task.FromResult(SystemUserEmailLookup.Of(new SystemUserEmailRow(UserId, false, email, null))));
        var clock = Stopwatch.StartNew();

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "slow@firm.example"], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the send does not wait on a hung read");
        extras.LinkLines.Should().HaveCount(2, "the checked user is internal (app link), the hung one is external (portal link)");
        extras.LinkLines[0].Should().StartWith("Spaarke users, open this matter in Spaarke: ");
        extras.LinkLines[1].Should().StartWith("External recipients, open this matter in the Spaarke portal");
        extras.RecordLabel.Should().BeNull("one recipient is not confirmed internal, so the footer does not name the matter");
        log.Lines.Should().Contain(w => w.Contains("1 of 2 recipient(s)"));
        log.Lines.Should().OnlyContain(w => !w.Contains('@'), "a warning carries counts only, never an address");
    }

    [Fact]
    public async Task When_every_read_hangs_the_email_still_resolves_with_the_portal_link_and_no_label()
    {
        var facts = Facts(
            internalAddresses: [], readDeadline: TimeSpan.FromMilliseconds(100),
            classify: _ => new TaskCompletionSource<SystemUserEmailLookup>().Task);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "b@firm.example"], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in the Spaarke portal");
    }

    [Fact]
    public async Task A_cancelled_request_surfaces_the_cancellation_and_does_not_log_the_deadline_warning()
    {
        var log = new Warnings();
        var facts = Facts(
            internalAddresses: [], log: log, readDeadline: TimeSpan.FromSeconds(30),
            classify: _ => new TaskCompletionSource<SystemUserEmailLookup>().Task); // never completes, ignores the token
        using var request = new CancellationTokenSource();
        request.CancelAfter(TimeSpan.FromMilliseconds(100));

        var act = () => facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], request.Token)
            .WaitAsync(TimeSpan.FromSeconds(20));

        await act.Should().ThrowAsync<OperationCanceledException>();
        log.Lines.Should().NotContain(w => w.Contains("did not finish"), "the request was cancelled, the deadline did not pass");
    }

    // =================================================================================================
    // F3a (fix round 1): the send-time wiring of InquiryRecordFacts, through the real InquiryEmailSender.PrepareAsync
    // (SendAsync calls it, then the communication core). The executor tests fake SendAsync and never reach it.
    // =================================================================================================

    [Fact]
    public async Task PrepareAsync_asks_the_facts_about_the_matter_and_the_recipients_and_puts_the_result_in_the_send()
    {
        var link = $"{Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord";
        var facts = StubFacts(new InquiryEmailExtras("Acme v. Roe (MAT-000123)", [$"Open this matter in Spaarke: {link}"]));
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor(), facts.Object);
        var request = new BudgetInquiryRequest(Matter, ["counsel@firm.example", "second@firm.example"], "Budget inquiry: Acme", "Please explain.", true, Firm);
        var serviceRequest = Guid.NewGuid();

        var send = await sender.PrepareAsync(request, serviceRequest, CancellationToken.None);

        facts.Verify(f => f.ResolveAsync(
            "sprk_matter", Matter, It.Is<IReadOnlyList<string>>(r => r.SequenceEqual(new[] { "counsel@firm.example", "second@firm.example" })),
            It.Is<IReadOnlyList<string>>(r => r.SequenceEqual(new[] { "counsel@firm.example", "second@firm.example" })),
            It.IsAny<CancellationToken>()), Times.Once);
        send.To.Should().Equal("counsel@firm.example", "second@firm.example");
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {link}");
        send.Associations![0].EntityType.Should().Be("sprk_servicerequest");
        send.Associations![0].EntityId.Should().Be(serviceRequest);
        send.Associations![0].EntityName.Should().Be("Acme v. Roe (MAT-000123)");
        send.Associations![1].EntityType.Should().Be("sprk_matter");
        send.Associations![1].EntityId.Should().Be(Matter);
    }

    [Fact]
    public async Task PrepareAsync_chooses_the_link_on_To_only_and_the_label_over_To_Cc_and_Bcc_task190()
    {
        // D-222: a Bcc must not change the link (an "External recipients" line would reveal a hidden recipient), but the record's name
        // goes to every recipient, so the label is decided over To, Cc and Bcc.
        var facts = StubFacts(new InquiryEmailExtras("Acme v. Roe (MAT-000123)", ["Open this matter in Spaarke: https://org.example/m"]));
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor(), facts.Object);
        var request = new BudgetInquiryRequest(Matter, ["counsel@firm.example"], "Budget inquiry: Acme", "Please explain.", true, Firm,
            ["copy@firm.example"], ["hidden@firm.example"]);

        var send = await sender.PrepareAsync(request, Guid.NewGuid(), CancellationToken.None);

        facts.Verify(f => f.ResolveAsync(
            "sprk_matter", Matter,
            It.Is<IReadOnlyList<string>>(r => r.SequenceEqual(new[] { "counsel@firm.example" })),
            It.Is<IReadOnlyList<string>>(r => r.SequenceEqual(new[] { "counsel@firm.example", "copy@firm.example", "hidden@firm.example" })),
            It.IsAny<CancellationToken>()), Times.Once);
        send.Cc.Should().Equal("copy@firm.example");
        send.Bcc.Should().Equal("hidden@firm.example");
        send.Body.Should().NotContain("hidden@firm.example");
    }

    [Theory]
    [InlineData("cc")]
    [InlineData("bcc")]
    public async Task PrepareAsync_names_no_record_when_a_Cc_or_Bcc_recipient_is_not_confirmed_internal_task190(string externalLine)
    {
        // To is internal, so the old To-only decision would name the matter; the external Cc/Bcc receives the same footer and
        // sprk_regardingrecordname, so it must not. The link lines are decided on To alone: no "External recipients" line appears.
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor(), Facts(internalAddresses: ["a@spaarke.example"]));
        var request = new BudgetInquiryRequest(Matter, ["a@spaarke.example"], "Budget inquiry: Acme", "Please explain.", true, null,
            externalLine == "cc" ? ["counsel@firm.example"] : null, externalLine == "bcc" ? ["counsel@firm.example"] : null);

        var send = await sender.PrepareAsync(request, Guid.NewGuid(), CancellationToken.None);

        send.Associations![0].EntityName.Should().Be("Budget inquiry: Acme", "the inquiry is named by its subject, not the matter");
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord");
        send.Body.Should().NotContain("External recipients").And.NotContain("portal").And.NotContain("counsel@firm.example");
    }

    [Fact]
    public async Task PrepareAsync_names_the_record_when_To_Cc_and_Bcc_are_all_confirmed_internal_task190()
    {
        var sender = new InquiryEmailSender(
            null!, new HttpContextAccessor(), Facts(internalAddresses: ["a@spaarke.example", "b@spaarke.example", "c@spaarke.example"]));
        var request = new BudgetInquiryRequest(Matter, ["a@spaarke.example"], "Budget inquiry: Acme", "Please explain.", true, null,
            ["b@spaarke.example"], ["c@spaarke.example"]);

        var send = await sender.PrepareAsync(request, Guid.NewGuid(), CancellationToken.None);

        send.Associations![0].EntityName.Should().Be("Acme v. Roe (MAT-000123)");
    }

    [Fact]
    public async Task PrepareAsync_with_the_real_facts_links_each_audience_and_names_the_matter()
    {
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor(), Facts(internalAddresses: ["a@spaarke.example"]));
        var request = new BudgetInquiryRequest(Matter, ["a@spaarke.example", "counsel@firm.example"], "Budget inquiry: Acme", "Please explain.", true);

        var send = await sender.PrepareAsync(request, Guid.NewGuid(), CancellationToken.None);

        send.Body.Should().Be(
            "Please explain.\n\n" +
            $"Spaarke users, open this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord\n" +
            $"External recipients, open this matter in the Spaarke portal (if you have portal access): {Portal}/?customer={Key}&record=matter:{Matter:D}");
        send.Associations![0].EntityName.Should().Be("Budget inquiry: Acme", "an external recipient is on the To line, so the footer names the inquiry");
    }

    [Fact]
    public async Task PrepareAsync_without_facts_sends_the_body_unchanged_and_names_the_inquiry_by_its_subject()
    {
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor());

        var send = await sender.PrepareAsync(Request(), Guid.NewGuid(), CancellationToken.None);

        send.Body.Should().Be("Please explain.");
        send.Associations![0].EntityName.Should().Be("Budget inquiry: Acme");
    }

    // =================================================================================================
    // The footer (D-181 as decided by the owner 2026-10-23): EntityName names the RECORD, with no prefix
    // =================================================================================================

    [Theory]
    [InlineData("Acme v. Roe", "MAT-000123", "Acme v. Roe (MAT-000123)")]
    [InlineData("Acme v. Roe", null, "Acme v. Roe")]
    [InlineData("Acme v. Roe", " ", "Acme v. Roe")]
    [InlineData(null, "MAT-000123", "MAT-000123")]
    public async Task The_record_label_is_the_core_name_and_number(string? name, string? number, string expected)
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"], matterName: name, matterNumber: number);

        (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).RecordLabel.Should().Be(expected);
    }

    [Fact]
    public async Task The_record_label_is_none_when_the_matter_cannot_be_read_and_the_email_still_goes()
    {
        var facts = Facts(internalAddresses: [], matterReadThrows: true);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["counsel@firm.example"], CancellationToken.None);

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().ContainSingle("a failed name read never stops the link");
    }

    [Fact]
    public void Build_names_the_record_on_the_service_request_association_and_keeps_the_association_order()
    {
        var sr = Guid.NewGuid();
        var built = InquiryEmailSender.Build(Request(), sr, new InquiryEmailExtras("Acme v. Roe (MAT-000123)", ["Open this matter in Spaarke: x"]));

        built.Associations![0].EntityType.Should().Be("sprk_servicerequest");
        built.Associations![0].EntityId.Should().Be(sr);
        built.Associations![0].EntityName.Should().Be("Acme v. Roe (MAT-000123)");
        built.Associations![1].EntityType.Should().Be("sprk_matter");
        built.Body.Should().Be("Please explain.\n\nOpen this matter in Spaarke: x");
    }

    [Fact]
    public void Build_without_a_record_label_names_the_inquiry_by_its_subject_never_a_logical_name_or_guid()
    {
        var built = InquiryEmailSender.Build(Request(), Guid.NewGuid(), new InquiryEmailExtras(null, []));

        built.Associations![0].EntityName.Should().Be("Budget inquiry: Acme");
        built.Body.Should().Be("Please explain.");
    }

    [Fact]
    public void A_record_label_longer_than_the_regarding_column_is_cut_to_100()
    {
        InquiryRecordFacts.RecordLabel(new string('n', 150), "MAT-1")!.Length.Should().Be(100);
    }

    // =================================================================================================
    // The footer's label is internal-only (uac-r2 review F1): a Standard matter AND every recipient an internal systemuser
    // =================================================================================================

    [Fact]
    public async Task A_restricted_matter_with_an_external_recipient_has_no_label_and_the_executor_names_the_inquiry_by_its_subject()
    {
        var sender = new InquiryEmailSender(null!, new HttpContextAccessor(), Facts(internalAddresses: [], accessPermission: Restricted));

        var send = await sender.PrepareAsync(Request(), Guid.NewGuid(), CancellationToken.None);

        send.Associations![0].EntityName.Should().Be("Budget inquiry: Acme");
        send.Associations![0].EntityName.Should().NotContain("Acme v. Roe").And.NotContain("MAT-000123");
        (await Facts(internalAddresses: [], accessPermission: Restricted)
            .ResolveAsync("sprk_matter", Matter, ["counsel@firm.example"], CancellationToken.None)).RecordLabel.Should().BeNull();
    }

    [Fact]
    public async Task A_standard_matter_whose_recipients_are_all_enabled_unflagged_systemusers_is_named_in_the_footer()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example", "b@spaarke.example"]);

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "b@spaarke.example"], CancellationToken.None);

        extras.RecordLabel.Should().Be("Acme v. Roe (MAT-000123)");
    }

    [Fact]
    public async Task A_flagged_external_systemuser_gets_no_label_on_the_To_line_but_still_gets_the_app_link()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example", "flagged@spaarke.example"], flaggedExternal: ["flagged@spaarke.example"]);

        var mixed = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "flagged@spaarke.example"], CancellationToken.None);
        var alone = await facts.ResolveAsync("sprk_matter", Matter, ["flagged@spaarke.example"], CancellationToken.None);

        mixed.RecordLabel.Should().BeNull();
        alone.RecordLabel.Should().BeNull();
        // D-187: an enabled systemuser gets the app link even when flagged sprk_isexternal. Only the label uses the stricter test.
        alone.LinkLines.Should().Equal($"Open this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord");
        mixed.LinkLines.Should().Equal($"Open this matter in Spaarke: {Env}/main.aspx?etn=sprk_matter&id={Matter:D}&pagetype=entityrecord");
    }

    [Fact]
    public async Task A_failed_externality_check_gives_no_label_and_leaves_the_link_and_the_send_alone()
    {
        var log = new Warnings();
        var facts = Facts(
            internalAddresses: ["a@spaarke.example"], log: log,
            externality: _ => Task.FromException<bool>(new InvalidOperationException("dataverse down")));

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None);

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in Spaarke: ");
        log.Lines.Should().NotBeEmpty();
    }

    [Fact]
    public async Task An_externality_check_that_never_returns_gives_no_label_at_the_one_deadline_and_keeps_the_app_link()
    {
        var facts = Facts(
            internalAddresses: ["a@spaarke.example"], readDeadline: TimeSpan.FromMilliseconds(150),
            externality: _ => new TaskCompletionSource<bool>().Task); // never completes, ignores the token
        var clock = Stopwatch.StartNew();

        var extras = await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the send does not wait on a hung check");
        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().ContainSingle().Which.Should().StartWith("Open this matter in Spaarke: ");
    }

    [Fact]
    public async Task A_limited_matter_with_all_internal_recipients_has_no_label()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"], accessPermission: Limited);

        (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).RecordLabel.Should().BeNull();
    }

    [Fact]
    public async Task A_matter_whose_access_permission_is_blank_or_unknown_has_no_label_fail_closed()
    {
        foreach (var value in new int?[] { null, 100000099 })
        {
            var facts = Facts(internalAddresses: ["a@spaarke.example"], accessPermission: value);

            (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).RecordLabel
                .Should().BeNull($"a value of {(value?.ToString() ?? "null")} is not positively Standard");
        }
    }

    [Fact]
    public async Task The_access_permission_is_read_with_the_name_and_number_in_one_call()
    {
        var requested = new List<string[]>();
        var facts = Facts(internalAddresses: ["a@spaarke.example"], onMatterRead: requested.Add);

        await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None);

        requested.Should().ContainSingle().Which.Should()
            .BeEquivalentTo("sprk_mattername", "sprk_matternumber", "sprk_accesspermission", "sprk_issecure");
    }

    [Fact]
    public async Task A_secure_matter_or_an_unconfirmed_secure_flag_has_no_label_fail_closed()
    {
        // uac-r2 review (DI-185 round 2): a secure matter at Standard is visible only to its secure family. Only a boolean false is named.
        foreach (var secure in new object?[] { true, null, "false", "true", 0, 1, 0.0 })
        {
            var facts = Facts(internalAddresses: ["a@spaarke.example"], secure: () => secure);

            (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).RecordLabel
                .Should().BeNull($"a sprk_issecure of {(secure ?? "null")} is not a positively non-secure matter");
        }

        (await Facts(internalAddresses: ["a@spaarke.example"], secure: () => false)
            .ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None)).RecordLabel
            .Should().Be("Acme v. Roe (MAT-000123)");
    }

    [Fact]
    public async Task No_recipients_gives_no_label()
    {
        var facts = Facts(internalAddresses: []);

        (await facts.ResolveAsync("sprk_matter", Matter, [], CancellationToken.None)).RecordLabel.Should().BeNull();
    }

    [Fact]
    public async Task A_standard_matter_with_a_mix_of_internal_and_external_recipients_has_no_label()
    {
        var facts = Facts(internalAddresses: ["a@spaarke.example"]);

        (await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example", "counsel@firm.example"], CancellationToken.None)).RecordLabel
            .Should().BeNull();
    }

    // =================================================================================================
    // Rig
    // =================================================================================================

    private static BudgetInquiryRequest Request() =>
        new(Matter, ["counsel@firm.example"], "Budget inquiry: Acme", "Please explain.", true);

    private static ResolvedDecisionPlan InquiryPlan() => Plan("send-budget-inquiry", "revise-budget", "approve-variance");

    private static ResolvedDecisionPlan Plan(params string[] codes) =>
        new(codes.Select(c => DecisionActionCatalog.All.Single(a => a.Code == c)).ToList(), [], DecisionActionCatalog.DismissalReasons(DecisionLane.Decide));

    private static SignalAccessDecision Allowed() =>
        new(SignalAccessOutcome.Allowed, DecisionLane.Decide, Guid.NewGuid(), Guid.NewGuid(), Matter, CoreTable: "sprk_matter");

    private static SignalCoreRecordAccess Access(Users users) =>
        new(users, Mock.Of<IGenericEntityService>(), Mock.Of<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>(),
            NullLogger<SignalCoreRecordAccess>.Instance);

    private static InquiryRecordFacts Facts(
        string[] internalAddresses, bool disabled = false, bool readFails = false, string? portalUrl = Portal, string? customerKey = Key,
        string environmentUrl = Env, string? matterName = "Acme v. Roe", string? matterNumber = "MAT-000123", bool matterReadThrows = false,
        Warnings? log = null, Func<string, Task<SystemUserEmailLookup>>? classify = null, TimeSpan? readDeadline = null,
        int? accessPermission = Standard, string[]? flaggedExternal = null, Func<Guid, Task<bool>>? externality = null,
        Action<string[]>? onMatterRead = null, Func<object?>? secure = null)
    {
        var appOnly = new Mock<IFieldMappingDataverseService>();
        var read = appOnly.Setup(a => a.RetrieveRecordFieldsAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()));
        if (matterReadThrows)
            read.ThrowsAsync(new InvalidOperationException("dataverse down"));
        else
            read.Returns((string _, Guid _, string[] fields, CancellationToken _) =>
            {
                onMatterRead?.Invoke(fields);
                // As the real service answers: a key per requested field, and a picklist as a DOUBLE (DataverseWebApiService boxes every
                // JSON number as one; DI-185 found this fake had been handing back a long, which the real reader never does).
                // InquiryRecordFactsRealShapeTests runs the real reader.
                return Task.FromResult(new Dictionary<string, object?>
                {
                    ["sprk_mattername"] = matterName,
                    ["sprk_matternumber"] = matterNumber,
                    ["sprk_accesspermission"] = accessPermission is { } i ? (double)i : null,
                    // A two-option comes back as a bool (DataverseWebApiService.ConvertJsonElementToObject); null when never set or masked.
                    ["sprk_issecure"] = secure is null ? false : secure(),
                });
            });

        var identities = new Mock<IContactIdentityStore>();
        identities.Setup(i => i.FindEnabledSystemUsersByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string email, CancellationToken _) => classify is not null
                ? classify(email)
                : Task.FromResult(
                    readFails
                        ? SystemUserEmailLookup.Failed
                        : internalAddresses.Contains(email, StringComparer.OrdinalIgnoreCase)
                            ? SystemUserEmailLookup.Of(new SystemUserEmailRow(
                                flaggedExternal?.Contains(email, StringComparer.OrdinalIgnoreCase) == true ? FlaggedUserId : UserId, disabled, email, null))
                            : SystemUserEmailLookup.Of()));

        // IsExternalAsync: true for a flagged systemuser, false otherwise, unless the test supplies its own answer (or fault).
        var resolver = new Mock<ISystemUserIdentityResolver>();
        resolver.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken _) => externality is not null ? externality(id) : Task.FromResult(id == FlaggedUserId));

        var (config, customer) = Settings(portalUrl, customerKey);
        return new InquiryRecordFacts(appOnly.Object, identities.Object, resolver.Object, customer, config,
            Options.Create(new DataverseOptions { EnvironmentUrl = environmentUrl }), (ILogger<InquiryRecordFacts>?)log ?? NullLogger<InquiryRecordFacts>.Instance)
        {
            ReadDeadline = readDeadline ?? TimeSpan.FromSeconds(10),
        };
    }

    private static (IConfiguration Config, CustomerIdentity Customer) Settings(string? portalUrl, string? customerKey)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ExternalAccess:PortalUrl"] = portalUrl })
            .Build();
        var customer = new CustomerIdentity(
            Options.Create(new CustomerOptions { Id = customerKey ?? string.Empty }), config, NullLogger<CustomerIdentity>.Instance);
        return (config, customer);
    }

    /// <summary>A facts double: <c>ResolveAsync</c> (virtual) answers <paramref name="extras"/> and records its arguments.</summary>
    private static Mock<InquiryRecordFacts> StubFacts(InquiryEmailExtras extras)
    {
        var (config, customer) = Settings(Portal, Key);
        var facts = new Mock<InquiryRecordFacts>(
            Mock.Of<IFieldMappingDataverseService>(), Mock.Of<IContactIdentityStore>(), Mock.Of<ISystemUserIdentityResolver>(), customer, config,
            Options.Create(new DataverseOptions { EnvironmentUrl = Env }), NullLogger<InquiryRecordFacts>.Instance);
        // The sender asks with the link recipients AND the label audience (task 190), so the five-argument overload is the one it calls.
        facts.Setup(f => f.ResolveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(extras);
        return facts;
    }

    private sealed class Warnings : ILogger<InquiryRecordFacts>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Lines.Add(formatter(state, exception));
        }
    }

    /// <summary>The caller's client: a GET answers the first registered prefix, else 404.</summary>
    private sealed class Users : IDataverseUserClient
    {
        private readonly List<(string Prefix, DataverseUserResponse Response)> _gets = [];
        public List<string> Gets { get; } = [];

        public Users On(string prefix, object body)
        {
            _gets.Add((prefix, DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body))));
            return this;
        }

        public Users Deny(string prefix)
        {
            _gets.Add((prefix, DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied")));
            return this;
        }

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Gets.Add(relativePath);
            var hit = _gets.FirstOrDefault(g => relativePath.StartsWith(g.Prefix, StringComparison.Ordinal));
            return Task.FromResult(hit.Prefix is null ? DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no") : hit.Response);
        }

        public Task<DataverseUserResponse> PatchAsync(string p, string j, CancellationToken ct) => throw new InvalidOperationException("no patch");
        public Task<DataverseUserResponse> PostAsync(string a, string j, CancellationToken ct) => throw new InvalidOperationException("no post");
        public Task<DataverseUserResponse> PostAsync(string a, string j, bool prefer, CancellationToken ct) => throw new InvalidOperationException("no post");
        public Task<DataverseUserResponse> DeleteAsync(string p, CancellationToken ct) => throw new InvalidOperationException("no delete");
    }
}
