using System.Net;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// DI-185 (#3415): the budget inquiry footer's record label, decided over the REAL readers. Where
/// <see cref="BudgetInquiryComposerAndLinkTests"/> fakes <see cref="IFieldMappingDataverseService"/>,
/// <see cref="IContactIdentityStore"/> and <see cref="ISystemUserIdentityResolver"/> at their interfaces (and so hands back the very type
/// the code under test expects: its picklist fake returned a long, which the real reader never does), these tests run
/// <see cref="InquiryRecordFacts"/> on the production <see cref="DataverseWebApiService"/> (the matter read),
/// <see cref="DataverseContactIdentityStore"/> (the email lookup) and <see cref="SystemUserIdentityResolver"/> (the externality read and
/// its distributed cache). Only the wire is faked: the Web API's JSON, the Xrm SDK's <see cref="Entity"/> rows. The values are made up;
/// the shapes are what Dataverse sends (a choice as a bare JSON number, a never-set two-option as an absent attribute, an address in a
/// different case).
/// </summary>
public sealed class InquiryRecordFactsRealShapeTests
{
    private const string Env = "https://org.crm.example";
    private const string Portal = "https://portal.spaarke.test";
    private const string Key = "acme";

    /// <summary>The marker every "the name is left out" Warning carries (one per send).</summary>
    private const string LeftOut = "left out of the footer";

    private static readonly Guid Matter = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserA = Guid.Parse("77777777-7777-7777-7777-777777777771");
    private static readonly Guid UserB = Guid.Parse("77777777-7777-7777-7777-777777777772");

    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;

    private const string Label = "Acme v. Roe (MAT-000123)";
    private const string AppLink = Env + "/main.aspx?etn=sprk_matter&id=22222222-2222-2222-2222-222222222222&pagetype=entityrecord";

    // =================================================================================================
    // The dev case: one To recipient, an enabled systemuser whose sprk_isexternal was never set, a Standard matter
    // =================================================================================================

    [Fact]
    public async Task The_dev_case_an_enabled_systemuser_with_no_external_flag_on_a_Standard_matter_is_named()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().Be(Label);
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.Warnings.Should().BeEmpty("nothing was left out");
    }

    [Fact]
    public async Task The_real_reader_hands_a_choice_back_in_a_shape_the_label_test_reads()
    {
        // The cause of DI-185, pinned from the reader's side: whatever number type the Web API reader boxes a choice as, the label test
        // must accept it. (It was a double until DI-189; it is a long now. RecordReadValueTypeTests pins the exact type.)
        var rig = new Rig();

        var row = await rig.ReadMatterAsync();

        row["sprk_accesspermission"].Should().Match(v => v is double || v is long || v is int, "a JSON number is boxed as a number");
        Convert.ToInt64(row["sprk_accesspermission"]).Should().Be(Standard);
    }

    [Theory]
    [InlineData("A@Spaarke.Example", "a@spaarke.example")]
    [InlineData("a@spaarke.example", "A@SPAARKE.EXAMPLE")]
    public async Task The_address_is_matched_in_any_case(string typed, string stored)
    {
        var rig = new Rig().WithUser(stored, UserA);

        (await rig.ResolveAsync(typed)).RecordLabel.Should().Be(Label);
        rig.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_user_found_only_by_domainname_is_named()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA, internalEmail: null);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().Be(Label);
    }

    [Fact]
    public async Task An_empty_cache_and_a_cache_holding_an_earlier_internal_answer_both_name_the_record()
    {
        var empty = new Rig().WithUser("a@spaarke.example", UserA);
        var cached = new Rig().WithUser("a@spaarke.example", UserA).WithCachedExternality(UserA, external: false);

        (await empty.ResolveAsync("a@spaarke.example")).RecordLabel.Should().Be(Label);
        (await cached.ResolveAsync("a@spaarke.example")).RecordLabel.Should().Be(Label);
        empty.ExternalityReads.Should().Be(1);
        cached.ExternalityReads.Should().Be(1, "a cached internal answer is a miss and is read live (issue #3732)");
    }

    [Fact]
    public async Task Two_recipients_that_are_both_internal_are_named()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA).WithUser("b@spaarke.example", UserB);

        (await rig.ResolveAsync("a@spaarke.example", "b@spaarke.example")).RecordLabel.Should().Be(Label);
        rig.Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Standard, true)]
    [InlineData(Limited, false)]
    [InlineData(Restricted, false)]
    public async Task The_label_follows_the_access_permission_the_real_reader_returns(int access, bool named)
    {
        var rig = new Rig { AccessPermission = access }.WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().Be(named ? Label : null);
    }

    // =================================================================================================
    // Every numeric shape a choice can arrive in (the reader gives a double today; int and long are what the code used to expect)
    // =================================================================================================

    [Fact]
    public async Task A_Standard_choice_is_named_whether_it_arrives_as_an_int_a_long_or_a_double()
    {
        foreach (object shape in new object[] { Standard, (long)Standard, (double)Standard })
        {
            (await ShapeFacts(shape).ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None))
                .RecordLabel.Should().Be(Label, $"a {shape.GetType().Name} Standard is Standard");
        }
    }

    [Fact]
    public async Task A_value_that_is_not_exactly_Standard_is_not_named_in_any_shape()
    {
        foreach (var shape in new object?[]
                 {
                     Limited, (long)Limited, (double)Limited, (double)Restricted, 100000000.5, double.NaN, double.PositiveInfinity, 0.0,
                     "100000000", true, (decimal)Standard, null,
                 })
        {
            (await ShapeFacts(shape).ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None))
                .RecordLabel.Should().BeNull($"{shape ?? "null"} is not positively Standard");
        }
    }

    // =================================================================================================
    // Must-not-fire (D-181): each keeps the name out, with exactly ONE Warning that says why, and never moves the link
    // =================================================================================================

    [Fact]
    public async Task A_systemuser_flagged_external_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA, external: true);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task A_cache_holding_an_earlier_external_answer_is_not_named()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA).WithCachedExternality(UserA, external: true);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task An_address_no_enabled_systemuser_carries_is_not_named_and_gets_the_portal_link()
    {
        var rig = new Rig();

        var extras = await rig.ResolveAsync("counsel@firm.example");

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in the Spaarke portal (if you have portal access): {Portal}/?customer={Key}&record=matter:{Matter:D}");
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task An_unknown_recipient_whose_lookup_failed_is_not_named_and_gets_the_portal_link()
    {
        var rig = new Rig { UserLookupStatus = HttpStatusCode.InternalServerError };

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().ContainSingle().Which.Should().Contain("portal");
        // The link's own Warning (the recipient is given the portal link) is a separate line, unchanged; the name has ONE reason line.
        rig.Left().Should().ContainSingle().Which.Should().Contain("recipient not confirmed internal");
        rig.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_Bcc_recipient_who_is_external_keeps_the_name_out_and_the_link_lines_on_To_only()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync(["a@spaarke.example"], ["a@spaarke.example", "hidden@firm.example"]);

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    // =================================================================================================
    // DI-185 round 2 (uac-r2 access review): a SECURE matter is visible only to its secure family, so it is never named in the footer
    // =================================================================================================

    [Theory]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public async Task The_real_reader_hands_a_two_option_back_as_a_bool_the_secure_test_reads(string json, bool expected)
    {
        // Pinned from the reader's side, as the choice is: JSON true/false reach the caller as a boxed bool.
        var rig = new Rig { SecureJson = json };

        var row = await rig.ReadMatterAsync();

        row["sprk_issecure"].Should().BeOfType<bool>().Which.Should().Be(expected);
    }

    [Fact]
    public async Task A_Standard_matter_that_is_not_secure_is_still_named_to_all_internal_recipients()
    {
        var rig = new Rig { SecureJson = "false" }.WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().Be(Label);
        rig.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_Standard_matter_that_is_secure_is_not_named_to_all_internal_recipients_and_the_reason_is_logged_once()
    {
        var rig = new Rig { SecureJson = "true" }.WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull("a secure matter's name must not reach an internal user outside its secure family");
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("record is secure");
        rig.Entries.Should().ContainSingle().Which.Properties.Should().NotContainKey("Fault");
    }

    [Theory]
    [InlineData("null")]       // never set, or masked by field-level security
    [InlineData(null)]         // the attribute is not in the row at all
    [InlineData("\"false\"")] // a string, not a two-option
    [InlineData("\"true\"")]
    [InlineData("0")]          // a number, not a two-option
    [InlineData("1")]
    public async Task A_Standard_matter_whose_secure_flag_is_not_a_boolean_false_is_not_named_and_the_reason_is_logged_once(string? json)
    {
        var rig = new Rig { SecureJson = json }.WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull("only a positively non-secure matter is named");
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("secure flag not confirmed");
        rig.Entries.Should().ContainSingle().Which.Properties.Should().NotContainKey("Fault");
    }

    [Fact]
    public async Task A_secure_matter_that_is_also_not_Standard_logs_the_access_permission_as_its_one_reason()
    {
        var rig = new Rig { SecureJson = "true", AccessPermission = Limited }.WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("record not Standard");
    }

    [Fact]
    public async Task The_secure_flag_is_read_in_the_same_call_as_the_name_number_and_access_permission()
    {
        var requested = new List<string[]>();
        var appOnly = new Mock<IFieldMappingDataverseService>();
        appOnly.Setup(a => a.RetrieveRecordFieldsAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid _, string[] fields, CancellationToken _) => requested.Add(fields))
            .ReturnsAsync(new Dictionary<string, object?>());
        var facts = new InquiryRecordFacts(appOnly.Object, Mock.Of<IContactIdentityStore>(), Mock.Of<ISystemUserIdentityResolver>(),
            new CustomerIdentity(Options.Create(new CustomerOptions { Id = Key }), new ConfigurationBuilder().Build(),
                NullLogger<CustomerIdentity>.Instance),
            new ConfigurationBuilder().Build(), Options.Create(new DataverseOptions { EnvironmentUrl = Env }), NullLogger<InquiryRecordFacts>.Instance);

        await facts.ResolveAsync("sprk_matter", Matter, ["a@spaarke.example"], CancellationToken.None);

        requested.Should().ContainSingle().Which.Should()
            .BeEquivalentTo("sprk_mattername", "sprk_matternumber", "sprk_accesspermission", "sprk_issecure");
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Restricted)]
    [InlineData(null)]
    public async Task A_matter_that_is_not_Standard_is_not_named_and_the_reason_is_logged_once(int? access)
    {
        var rig = new Rig { AccessPermission = access }.WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("record not Standard");
    }

    [Fact]
    public async Task A_matter_read_that_fails_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig { MatterStatus = HttpStatusCode.InternalServerError }.WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example");

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("label read null");
    }

    [Fact]
    public async Task A_matter_that_is_missing_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig { MatterStatus = HttpStatusCode.NotFound }.WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("label read null");
    }

    [Fact]
    public async Task A_matter_with_no_name_and_no_number_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig { MatterName = null, MatterNumber = null }.WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("label read null");
    }

    [Fact]
    public async Task A_read_that_runs_past_the_deadline_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig { ReadDeadline = TimeSpan.FromMilliseconds(200), ExternalityDelay = TimeSpan.FromSeconds(30) }
            .WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example").WaitAsync(TimeSpan.FromSeconds(20));

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("deadline").And.Contain("did not finish");
    }

    [Fact]
    public async Task A_failed_externality_check_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig { ExternalityFails = true }.WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("a@spaarke.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task A_failed_externality_check_logs_the_fault_type_so_it_does_not_read_as_an_external_recipient()
    {
        var failed = new Rig { ExternalityFails = true }.WithUser("a@spaarke.example", UserA);
        var external = new Rig().WithUser("a@spaarke.example", UserA, external: true);

        await failed.ResolveAsync("a@spaarke.example");
        await external.ResolveAsync("a@spaarke.example");

        failed.OnlyWarning().Should().Contain("recipient not confirmed internal").And.Contain("InvalidOperationException");
        var entry = failed.Entries.Should().ContainSingle().Subject;
        entry.Properties["Fault"].Should().Be(nameof(InvalidOperationException), "the type name of the externality read's fault, nothing else");
        entry.Properties["Reason"].Should().Be("recipient not confirmed internal");
        entry.Message.Should().NotContain("dataverse down", "the exception's message is detail, not the Warning");
        entry.Exception.Should().BeNull("the Warning carries the type name, not the exception");

        // A genuinely external recipient has no fault to name, so the two cases read differently in the logs.
        external.OnlyWarning().Should().Contain("recipient not confirmed internal").And.NotContain("fault");
        external.Entries.Should().ContainSingle().Which.Properties.Should().NotContainKey("Fault");
    }

    [Fact]
    public async Task A_failed_matter_read_logs_the_fault_type_and_not_its_text()
    {
        var rig = new Rig { MatterStatus = HttpStatusCode.InternalServerError }.WithUser("a@spaarke.example", UserA);

        await rig.ResolveAsync("a@spaarke.example");

        var entry = rig.Entries.Should().ContainSingle().Subject;
        entry.Properties["Reason"].Should().Be("label read null");
        entry.Properties["Fault"].Should().BeOfType<string>().Which.Should().EndWith("Exception").And.NotContain(" ");
        entry.Message.Should().NotContain("0x80040217", "the service's error text is detail, not the Warning");
        entry.Exception.Should().BeNull();
    }

    [Fact]
    public async Task A_reason_that_is_not_a_fault_logs_no_Fault()
    {
        var rigs = new[]
        {
            new Rig { AccessPermission = Restricted }.WithUser("a@spaarke.example", UserA),
            new Rig { MatterStatus = HttpStatusCode.NotFound }.WithUser("a@spaarke.example", UserA),
            new Rig { MatterName = null, MatterNumber = null }.WithUser("a@spaarke.example", UserA),
            new Rig { SecureJson = "true" }.WithUser("a@spaarke.example", UserA),
            new Rig { SecureJson = null }.WithUser("a@spaarke.example", UserA),
            new Rig().WithUser("a@spaarke.example", UserA, external: true),
            new Rig(),
        };

        foreach (var rig in rigs)
        {
            await rig.ResolveAsync("a@spaarke.example");
            rig.Entries.Should().ContainSingle().Which.Properties.Should().NotContainKey("Fault");
        }
    }

    [Fact]
    public async Task Several_recipients_that_are_not_internal_still_log_the_reason_once()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA, external: true).WithUser("b@spaarke.example", UserB, external: true);

        (await rig.ResolveAsync("a@spaarke.example", "b@spaarke.example", "counsel@firm.example")).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task No_recipients_is_not_named_and_the_reason_is_logged_once()
    {
        var rig = new Rig();

        (await rig.ResolveAsync([], [])).RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task A_core_type_with_no_label_columns_is_not_named_and_is_not_a_warning()
    {
        // An assignment notice about a project: the label was never going to be read (the commit route supplies a matter only).
        var rig = new Rig().WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("sprk_project", ["a@spaarke.example"], ["a@spaarke.example"]);

        extras.RecordLabel.Should().BeNull();
        rig.Warnings.Should().BeEmpty("nothing was left out that could have been shown");
    }

    [Theory]
    [InlineData("sprk_project")]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_invoice")]
    public async Task A_core_type_with_no_label_columns_and_a_recipient_not_confirmed_internal_is_not_a_warning(string core)
    {
        // AssignTaskNotifier asks the facts about these cores; master logged nothing here, and there was never a name to leave out.
        var rigs = new[]
        {
            new Rig().WithUser("a@spaarke.example", UserA, external: true), // flagged external
            new Rig().WithUser("a@spaarke.example", UserA),                  // internal; a second recipient is unknown
            new Rig { ExternalityFails = true }.WithUser("a@spaarke.example", UserA), // externality read failed
            new Rig(),                                                       // no recipient matches
        };

        foreach (var rig in rigs)
        {
            var extras = await rig.ResolveAsync(core, ["a@spaarke.example", "counsel@firm.example"], ["a@spaarke.example", "counsel@firm.example"]);

            extras.RecordLabel.Should().BeNull();
            rig.Left().Should().BeEmpty("a core type with no label columns never had a name to leave out");
            rig.Warnings.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_core_type_with_no_label_columns_still_logs_a_deadline()
    {
        // The deadline branch is shared (master logged it for every core type): the email goes without what was read.
        var rig = new Rig { ReadDeadline = TimeSpan.FromMilliseconds(200), ExternalityDelay = TimeSpan.FromSeconds(30) }
            .WithUser("a@spaarke.example", UserA);

        (await rig.ResolveAsync("sprk_project", ["a@spaarke.example"], ["a@spaarke.example"]).WaitAsync(TimeSpan.FromSeconds(20)))
            .RecordLabel.Should().BeNull();
        rig.OnlyWarning().Should().Contain("deadline");
    }

    [Fact]
    public async Task A_deadline_that_races_the_completion_of_the_reads_is_still_a_deadline()
    {
        // The externality read answers "internal" at the instant the deadline cancels it, so every read completes and the facts' wait
        // returns normally while the deadline is already cancelled. Whatever the reads returned then is not trusted: fail closed.
        var rig = new Rig { ReadDeadline = TimeSpan.FromMilliseconds(500), ExternalityAnswersAtDeadline = true }
            .WithUser("a@spaarke.example", UserA);

        var extras = await rig.ResolveAsync("a@spaarke.example").WaitAsync(TimeSpan.FromSeconds(20));

        extras.RecordLabel.Should().BeNull();
        extras.LinkLines.Should().Equal($"Open this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("deadline");
    }

    [Fact]
    public async Task The_Warning_names_the_core_record_and_carries_no_address_name_or_other_id()
    {
        var restricted = new Rig { AccessPermission = Restricted }.WithUser("a@spaarke.example", UserA);
        var secure = new Rig { SecureJson = "true" }.WithUser("a@spaarke.example", UserA);
        var failed = new Rig { MatterStatus = HttpStatusCode.InternalServerError }.WithUser("a@spaarke.example", UserA);
        var external = new Rig().WithUser("a@spaarke.example", UserA, external: true);
        var broken = new Rig { ExternalityFails = true }.WithUser("a@spaarke.example", UserA);
        var slow = new Rig { ReadDeadline = TimeSpan.FromMilliseconds(150), ExternalityDelay = TimeSpan.FromSeconds(30) }
            .WithUser("a@spaarke.example", UserA);

        var rigs = new[] { restricted, secure, failed, external, broken, slow };
        foreach (var rig in rigs)
            await rig.ResolveAsync("a@spaarke.example").WaitAsync(TimeSpan.FromSeconds(20));

        foreach (var line in rigs.SelectMany(r => r.Left()))
        {
            line.Should().Contain("sprk_matter").And.Contain(Matter.ToString("D"));
            line.Should().NotContain("a@spaarke.example").And.NotContain("spaarke.example")
                .And.NotContain(UserA.ToString("D")).And.NotContain("Acme").And.NotContain("MAT-000123")
                .And.NotContain("dataverse down").And.NotContain("0x80040217");
        }

        // What is allowed beyond the core record: a fault's TYPE name, and no exception object (whose message would be written).
        rigs.SelectMany(r => r.Entries).Should().OnlyContain(e => e.Exception == null);
        broken.Entries.Single().Properties["Fault"].Should().Be(nameof(InvalidOperationException));
    }

    // =================================================================================================
    // The send as the executor builds it (InquiryEmailSender.PrepareAsync): the service request association's EntityName is the footer's
    // record reference and sprk_communication.sprk_regardingrecordname
    // =================================================================================================

    private const string Subject = "Budget inquiry: MAT-000123 Acme v. Roe";

    [Fact]
    public async Task The_send_for_the_dev_case_names_the_matter_by_name_and_number_not_by_the_subject()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA);

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(Matter, ["a@spaarke.example"], Subject, "Please explain.", true));

        send.Associations![0].EntityType.Should().Be("sprk_servicerequest");
        send.Associations![0].EntityName.Should().Be(Label);
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {AppLink}");
        rig.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task The_send_names_the_matter_when_To_Cc_and_Bcc_are_all_internal()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA).WithUser("b@spaarke.example", UserB).WithUser("c@spaarke.example", Guid.NewGuid());

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(
            Matter, ["a@spaarke.example"], Subject, "Please explain.", true, null, ["b@spaarke.example"], ["c@spaarke.example"]));

        send.Associations![0].EntityName.Should().Be(Label);
    }

    [Fact]
    public async Task The_send_names_the_inquiry_by_its_subject_when_To_is_external_and_keeps_the_portal_link()
    {
        var rig = new Rig();

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(Matter, ["counsel@firm.example"], Subject, "Please explain.", true));

        send.Associations![0].EntityName.Should().Be(Subject);
        send.Body.Should().Be(
            $"Please explain.\n\nOpen this matter in the Spaarke portal (if you have portal access): {Portal}/?customer={Key}&record=matter:{Matter:D}");
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Fact]
    public async Task The_send_names_the_inquiry_by_its_subject_when_a_Bcc_is_external_and_the_body_does_not_mention_it()
    {
        var rig = new Rig().WithUser("a@spaarke.example", UserA);

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(
            Matter, ["a@spaarke.example"], Subject, "Please explain.", true, null, null, ["hidden@firm.example"]));

        send.Associations![0].EntityName.Should().Be(Subject);
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {AppLink}");
        send.Bcc.Should().Equal("hidden@firm.example");
        rig.OnlyWarning().Should().Contain("recipient not confirmed internal");
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Restricted)]
    public async Task The_send_names_the_inquiry_by_its_subject_when_the_matter_is_not_Standard(int access)
    {
        var rig = new Rig { AccessPermission = access }.WithUser("a@spaarke.example", UserA);

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(Matter, ["a@spaarke.example"], Subject, "Please explain.", true));

        send.Associations![0].EntityName.Should().Be(Subject);
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain("record not Standard");
    }

    [Theory]
    [InlineData("true", "record is secure")]
    [InlineData("null", "secure flag not confirmed")]
    [InlineData(null, "secure flag not confirmed")]
    public async Task The_send_names_the_inquiry_by_its_subject_when_the_Standard_matter_is_secure_or_not_confirmed_non_secure(
        string? json, string reason)
    {
        var rig = new Rig { SecureJson = json }.WithUser("a@spaarke.example", UserA);

        var send = await rig.PrepareAsync(new BudgetInquiryRequest(Matter, ["a@spaarke.example"], Subject, "Please explain.", true));

        send.Associations![0].EntityName.Should().Be(Subject, "the footer and sprk_regardingrecordname never carry a secure matter's name");
        send.Body.Should().Be($"Please explain.\n\nOpen this matter in Spaarke: {AppLink}");
        rig.OnlyWarning().Should().Contain(reason);
    }

    [Fact]
    public async Task The_send_names_the_inquiry_by_its_subject_when_the_matter_read_fails_or_times_out()
    {
        var failed = new Rig { MatterStatus = HttpStatusCode.InternalServerError }.WithUser("a@spaarke.example", UserA);
        var slow = new Rig { ReadDeadline = TimeSpan.FromMilliseconds(150), ExternalityDelay = TimeSpan.FromSeconds(30) }
            .WithUser("a@spaarke.example", UserA);
        var request = new BudgetInquiryRequest(Matter, ["a@spaarke.example"], Subject, "Please explain.", true);

        var afterFailure = await failed.PrepareAsync(request);
        var afterTimeout = await slow.PrepareAsync(request).WaitAsync(TimeSpan.FromSeconds(20));

        afterFailure.Associations![0].EntityName.Should().Be(Subject);
        afterTimeout.Associations![0].EntityName.Should().Be(Subject);
        failed.OnlyWarning().Should().Contain("label read null");
        slow.OnlyWarning().Should().Contain("deadline");
    }

    // =================================================================================================
    // Rig: the real readers over a faked wire
    // =================================================================================================

    /// <summary>Facts whose matter read answers <paramref name="access"/> in exactly the shape given, and whose one recipient is internal.</summary>
    private static InquiryRecordFacts ShapeFacts(object? access)
    {
        var appOnly = new Mock<IFieldMappingDataverseService>();
        appOnly.Setup(a => a.RetrieveRecordFieldsAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, object?>
            {
                ["sprk_mattername"] = "Acme v. Roe",
                ["sprk_matternumber"] = "MAT-000123",
                ["sprk_accesspermission"] = access,
                ["sprk_issecure"] = false,
            });
        var identities = new Mock<IContactIdentityStore>();
        identities.Setup(i => i.FindEnabledSystemUsersByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserEmailLookup.Of(new SystemUserEmailRow(UserA, false, "a@spaarke.example", null)));
        var resolver = new Mock<ISystemUserIdentityResolver>();
        resolver.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ExternalAccess:PortalUrl"] = Portal })
            .Build();
        var customer = new CustomerIdentity(Options.Create(new CustomerOptions { Id = Key }), config, NullLogger<CustomerIdentity>.Instance);
        return new InquiryRecordFacts(appOnly.Object, identities.Object, resolver.Object, customer, config,
            Options.Create(new DataverseOptions { EnvironmentUrl = Env }), NullLogger<InquiryRecordFacts>.Instance);
    }

    private sealed class Rig
    {
        private readonly List<(string Email, Guid Id, string? InternalEmail, bool? External)> _users = [];
        private const string CacheTenant = "3732cccc-0000-0000-0000-000000000003";
        private readonly IDistributedCache _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        private readonly Logs _log = new();
        private int _externalityReads;

        public int? AccessPermission { get; init; } = Standard;
        public string? MatterName { get; init; } = "Acme v. Roe";
        public string? MatterNumber { get; init; } = "MAT-000123";
        public HttpStatusCode MatterStatus { get; init; } = HttpStatusCode.OK;
        public HttpStatusCode UserLookupStatus { get; init; } = HttpStatusCode.OK;
        public TimeSpan ReadDeadline { get; init; } = TimeSpan.FromSeconds(10);
        public TimeSpan ExternalityDelay { get; init; } = TimeSpan.Zero;
        public bool ExternalityFails { get; init; }

        /// <summary>
        /// The raw JSON the matter's <c>sprk_issecure</c> arrives as: <c>false</c>/<c>true</c> as Dataverse sends a two-option, <c>null</c>
        /// as a value masked by field-level security can arrive; a C# null leaves the attribute out of the row altogether.
        /// </summary>
        public string? SecureJson { get; init; } = "false";

        /// <summary>The externality read answers (as it would for an internal user) the instant the deadline cancels it.</summary>
        public bool ExternalityAnswersAtDeadline { get; init; }

        /// <summary>Every Warning the facts logged.</summary>
        public IReadOnlyList<string> Warnings => _log.Warnings;

        /// <summary>Every Warning with its structured properties and exception, as a log sink receives it.</summary>
        public IReadOnlyList<LogEntry> Entries => _log.Entries;

        /// <summary>The Warnings that say the record's name was left out of the footer.</summary>
        public IReadOnlyList<string> Left() => _log.Warnings.Where(w => w.Contains(LeftOut, StringComparison.Ordinal)).ToList();

        /// <summary>The send's only Warning, which is the one naming why the name was left out.</summary>
        public string OnlyWarning()
        {
            Warnings.Should().ContainSingle("a send that leaves the name out logs exactly one Warning").Which.Should().Contain(LeftOut);
            return Warnings[0];
        }

        public int ExternalityReads => _externalityReads;

        /// <summary>An ENABLED systemuser. <paramref name="external"/> null is "never set" (the attribute is absent on the row).</summary>
        public Rig WithUser(string email, Guid id, bool? external = null, string? internalEmail = "")
        {
            _users.Add((email, id, internalEmail == "" ? email : internalEmail, external));
            return this;
        }

        /// <summary>An answer already in the tenant-scoped externality cache (issue #3732), under the rig's caller tenant.</summary>
        public Rig WithCachedExternality(Guid id, bool external)
        {
            _cache.Set($"tenant:{CacheTenant}:sysuser-isexternal:{id:D}:v1", Encoding.UTF8.GetBytes(external ? "true" : "false"));
            return this;
        }

        public Task<InquiryEmailExtras> ResolveAsync(params string[] recipients) => ResolveAsync(recipients, recipients);

        public Task<InquiryEmailExtras> ResolveAsync(IReadOnlyList<string> link, IReadOnlyList<string> audience) =>
            ResolveAsync("sprk_matter", link, audience);

        public Task<InquiryEmailExtras> ResolveAsync(string core, IReadOnlyList<string> link, IReadOnlyList<string> audience) =>
            Facts().ResolveAsync(core, Matter, link, audience, CancellationToken.None);

        /// <summary>The send request the executor builds, with the facts on the real readers.</summary>
        public Task<Sprk.Bff.Api.Services.Communication.Models.SendCommunicationRequest> PrepareAsync(BudgetInquiryRequest request) =>
            new InquiryEmailSender(null!, new HttpContextAccessor(), Facts()).PrepareAsync(request, Guid.NewGuid(), CancellationToken.None);

        /// <summary>The matter read through the production Web API service, as the facts make it.</summary>
        public Task<Dictionary<string, object?>> ReadMatterAsync() =>
            Reader().RetrieveRecordFieldsAsync(
                "sprk_matter", Matter, ["sprk_mattername", "sprk_matternumber", "sprk_accesspermission", "sprk_issecure"], CancellationToken.None);

        private IConfiguration Config() =>
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dataverse:ServiceUrl"] = Env,
                    ["ExternalAccess:PortalUrl"] = Portal,
                })
                .Build();

        private WebApiReader Reader() => new(new HttpClient(new Wire(this)), Config());

        private InquiryRecordFacts Facts()
        {
            var config = Config();
            var customer = new CustomerIdentity(
                Options.Create(new CustomerOptions { Id = Key }), config, NullLogger<CustomerIdentity>.Instance);

            var store = new DataverseContactIdentityStore(
                new FixedClientFactory(new Wire(this)), _ => Task.FromResult("test-token"), Env, NullLogger.Instance);

            var dataverse = new Mock<IDataverseService>();
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns(async (QueryExpression query, CancellationToken ct) =>
                {
                    Interlocked.Increment(ref _externalityReads);
                    if (ExternalityDelay > TimeSpan.Zero)
                        await Task.Delay(ExternalityDelay, ct);
                    if (ExternalityAnswersAtDeadline)
                    {
                        // Registers AFTER the facts' own wait does, so on the deadline this runs first and the read completes.
                        await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                        var cancelled = new TaskCompletionSource();
                        using (ct.Register(() => cancelled.TrySetResult()))
                            await cancelled.Task.ConfigureAwait(false);
                    }

                    if (ExternalityFails)
                        throw new InvalidOperationException("dataverse down");
                    return SystemUserRow(query);
                });
            var http = new Mock<IHttpContextAccessor>();
            http.SetupGet(a => a.HttpContext).Returns(new DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim("tid", CacheTenant)], "test")),
            });
            var resolver = new SystemUserIdentityResolver(dataverse.Object, _cache, NullLogger<SystemUserIdentityResolver>.Instance,
                new Sprk.Bff.Api.Infrastructure.Cache.TenantCache(_cache, NullLogger<Sprk.Bff.Api.Infrastructure.Cache.TenantCache>.Instance),
                http.Object);

            return new InquiryRecordFacts(Reader(), store, resolver, customer, config,
                Options.Create(new DataverseOptions { EnvironmentUrl = Env }), _log)
            {
                ReadDeadline = ReadDeadline,
            };
        }

        /// <summary>The systemuser row as the Xrm SDK hands it back: only the columns the query asked for, a never-set two-option absent.</summary>
        private EntityCollection SystemUserRow(QueryExpression query)
        {
            var id = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
            var user = _users.FirstOrDefault(u => u.Id == id);
            var rows = new EntityCollection();
            if (user.Id == Guid.Empty)
                return rows;

            var row = new Entity("systemuser", user.Id);
            if (user.External is { } external)
                row["sprk_isexternal"] = external;
            rows.Entities.Add(row);
            return rows;
        }

        /// <summary>Dataverse's JSON for the three reads InquiryRecordFacts makes.</summary>
        internal HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("EntityDefinitions(LogicalName='sprk_matter')", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"@odata.context\":\"$metadata#EntityDefinitions(EntitySetName)/$entity\",\"EntitySetName\":\"sprk_matters\",\"MetadataId\":\"00000000-0000-0000-0000-000000000001\"}");

            if (url.Contains("sprk_matters(", StringComparison.Ordinal))
            {
                if (MatterStatus != HttpStatusCode.OK)
                    return Json(MatterStatus, "{\"error\":{\"code\":\"0x80040217\",\"message\":\"x\"}}");

                var secure = SecureJson is null ? "" : $"\"sprk_issecure\":{SecureJson},";
                var access = AccessPermission is { } value
                    ? $"\"sprk_accesspermission\":{value},\"sprk_accesspermission@OData.Community.Display.V1.FormattedValue\":\"Standard\","
                    : "\"sprk_accesspermission\":null,";
                access += secure;
                return Json(HttpStatusCode.OK,
                    "{\"@odata.context\":\"" + Env + "/api/data/v9.2/$metadata#sprk_matters(sprk_mattername,sprk_matternumber,sprk_accesspermission)/$entity\","
                    + "\"@odata.etag\":\"W/\\\"900001\\\"\",\"sprk_mattername\":" + JsonText(MatterName) + ",\"sprk_matternumber\":" + JsonText(MatterNumber) + ","
                    + access + "\"sprk_matterid\":\"" + Matter.ToString("D") + "\"}");
            }

            if (url.Contains("systemusers?", StringComparison.Ordinal))
            {
                if (UserLookupStatus != HttpStatusCode.OK)
                    return Json(UserLookupStatus, "{\"error\":{\"code\":\"0x80040217\",\"message\":\"x\"}}");

                var wanted = Uri.UnescapeDataString(url);
                var rows = _users
                    .Where(u => wanted.Contains($"eq '{u.Email}'", StringComparison.OrdinalIgnoreCase))
                    .Select(u => "{\"@odata.etag\":\"W/\\\"1\\\"\",\"systemuserid\":\"" + u.Id.ToString("D") + "\",\"isdisabled\":false,"
                        + (u.InternalEmail is null ? "\"internalemailaddress\":null" : $"\"internalemailaddress\":\"{u.InternalEmail}\"")
                        + $",\"domainname\":\"{u.Email}\"" + "}");
                return Json(HttpStatusCode.OK,
                    "{\"@odata.context\":\"" + Env + "/api/data/v9.2/$metadata#systemusers(systemuserid,isdisabled,internalemailaddress,domainname)\",\"value\":["
                    + string.Join(",", rows) + "]}");
            }

            return Json(HttpStatusCode.NotFound, "{}");
        }

        private static string JsonText(string? value) => value is null ? "null" : "\"" + value + "\"";

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class Wire(Rig rig) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(rig.Answer(request));
    }

    private sealed class FixedClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>The production Web API service, through its protected test constructor with a static token.</summary>
    private sealed class WebApiReader(HttpClient http, IConfiguration config) : DataverseWebApiService(
        http, config, NullLogger<DataverseWebApiService>.Instance,
        new NullMembershipCacheInvalidator(NullLogger<NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null, credential: new StaticTokenCredential());

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }

    /// <summary>One Warning as a sink receives it: the written text, the structured properties and the exception object.</summary>
    private sealed record LogEntry(string Message, IReadOnlyDictionary<string, object?> Properties, Exception? Exception);

    /// <summary>The facts' own log: every Warning's text, formatted as it would be written.</summary>
    private sealed class Logs : ILogger<InquiryRecordFacts>
    {
        public List<string> Warnings { get; } = [];
        public List<LogEntry> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning)
                return;

            var properties = new Dictionary<string, object?>();
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var pair in pairs)
                    properties[pair.Key] = pair.Value;
            }

            lock (Warnings)
            {
                Warnings.Add(formatter(state, exception));
                Entries.Add(new LogEntry(Warnings[^1], properties, exception));
            }
        }
    }
}
