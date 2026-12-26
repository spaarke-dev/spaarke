using System.Collections.Frozen;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 2's pure rule (<see cref="AppOnlyColumnRule"/>, data-onboarding task 015 slice 4b): each arm fires and a control
/// column does not, a missing input refuses (uac-r2 condition 2), the caller identity skips the two app-only arms, and the arm
/// order is pinned where sets overlap. The BFF's <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> calls this rule; its answers
/// over every table, column and identity are pinned by <c>RefuseAppOnlyWriteCharacterizationTests</c>.
/// </summary>
/// <remarks>Pure function, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class AppOnlyColumnRuleTests
{
    private static readonly IReadOnlySet<string> None = FrozenSet<string>.Empty;

    /// <summary>The thread's access set as the BFF declares it: it holds <c>sprk_threadtype</c>, which is also a BFF-owned thread column.</summary>
    private static readonly IReadOnlySet<string> ThreadAccessColumns = InheritedAccessPermission.AccessColumns["sprk_communicationthread"];

    private static AppOnlyColumnHit? Ask(
        string table, string[] keys, bool appOnly = true, bool isSecureRoot = false,
        IReadOnlySet<string>? accessColumns = null, IReadOnlySet<string>? writerOnlyColumns = null) =>
        AppOnlyColumnRule.FirstRefusal(table, keys, appOnly, isSecureRoot, accessColumns ?? None, writerOnlyColumns ?? None);

    // ── Must-fire: each arm ──────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 015 4b: each column arm fires on its own column (must-fire)")]
    [InlineData("sprk_document", "sprk_accesspermission", AppOnlyColumnArm.Narrowing, "sprk_accesspermission")]
    [InlineData("sprk_document", "sprk_AccessInheritance", AppOnlyColumnArm.Narrowing, "sprk_accessinheritance")]
    [InlineData("sprk_document", "sprk_restrictedbysubmission", AppOnlyColumnArm.Narrowing, "sprk_restrictedbysubmission")]
    [InlineData("SPRK_Communication", "sprk_accesspermission", AppOnlyColumnArm.Narrowing, "sprk_accesspermission")]
    [InlineData("sprk_document", "_sprk_parentdocument_value", AppOnlyColumnArm.DocumentLink, "sprk_parentdocument")]
    [InlineData("sprk_document", "sprk_RelatedCommunication@odata.bind", AppOnlyColumnArm.DocumentLink, "sprk_relatedcommunication")]
    [InlineData("sprk_document", "sprk_FilePath", AppOnlyColumnArm.DocumentBffColumn, "sprk_filepath")]
    [InlineData("sprk_communication", "sprk_sentby", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    [InlineData("sprk_communicationthread", "sprk_isdefaultthread", AppOnlyColumnArm.BffOwnedCommunication, "sprk_isdefaultthread")]
    [InlineData("sprk_plaintable", "OwnerId", AppOnlyColumnArm.Owner, "ownerid")]
    [InlineData("sprk_plaintable", "_owninguser_value", AppOnlyColumnArm.Owner, "owninguser")]
    [InlineData("sprk_plaintable", "sprk_createdbycontact", AppOnlyColumnArm.Creator, "sprk_createdbycontact")]
    public void EachArm_Fires(string table, string key, AppOnlyColumnArm arm, string column)
    {
        Ask(table, ["sprk_name", key]).Should().Be(new AppOnlyColumnHit(arm, column));
    }

    [Fact(DisplayName = "Task 015 4b: the secure-root arm fires on a secure root's columns, app-only (must-fire)")]
    public void TheSecureRootArm_Fires()
    {
        foreach (var column in RecordColumnSets.SecureRootColumns)
        {
            Ask("sprk_matter", ["sprk_name", column], isSecureRoot: true).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, column));
        }
    }

    [Theory(DisplayName = "Task 015 4b (uac-r2 condition 4): the access-column arm fires on the table's access set, in every key form (must-fire)")]
    [InlineData("sprk_standinggrant")]
    [InlineData("SPRK_StandingGrant")]
    [InlineData("sprk_standinggrant@odata.bind")]
    [InlineData("_sprk_standinggrant_value")]
    [InlineData(" sprk_standinggrant ")]
    [InlineData(" sprk_standinggrant @odata.bind")]                            // uac-r2 B' (a): an ASCII @ with a space before it
    [InlineData("sprk_standinggrant@OData.Community.Display.V1.FormattedValue")] // uac-r2 B' (b): an annotation suffix
    public void TheAccessColumnArm_Fires(string key)
    {
        Ask("contact", ["firstname", key], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_standinggrant"));
    }

    [Theory(DisplayName = "Task 015 4b (uac-r2 condition 4): the communication arm fires in every key form (must-fire)")]
    [InlineData("sprk_directrecipient")]
    [InlineData("SPRK_DirectRecipient")]
    [InlineData("sprk_DirectRecipient@odata.bind")]
    [InlineData("_sprk_directrecipient_value")]
    [InlineData(" sprk_directrecipient ")]
    [InlineData("sprk_directrecipient @odata.bind")]
    public void TheCommunicationArm_Fires(string key)
    {
        Ask("SPRK_Communication", ["sprk_subject", key])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_directrecipient"));
    }

    [Fact(DisplayName = "Task 015 4b: the writer-only arm fires on the table's writer-only set, for every identity (must-fire)")]
    public void TheWriterOnlyArm_Fires()
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask("sprk_event", ["sprk_name", "sprk_RuleKey"], appOnly, writerOnlyColumns: RecordColumnSets.EventWriterOnlyColumns)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "sprk_rulekey"));
            Ask("sprk_event", ["sprk_name", "sprk_EngineSeal"], appOnly, writerOnlyColumns: RecordColumnSets.EventWriterOnlyColumns)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "sprk_engineseal"), "rules-engine task 405h: the onboarding import refuses the seal too");
        }
    }

    // ── Must-not-fire ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 015 4b: a control column, or a set member on a table its arm does not cover, is not refused (must-not-fire)")]
    [InlineData("sprk_document", "sprk_name")]
    [InlineData("sprk_matter", "sprk_name")]
    [InlineData("sprk_communication", "sprk_restrictedbysubmission")]
    [InlineData("sprk_communication", "sprk_parentdocument")]
    [InlineData("sprk_communication", "sprk_filepath")]
    [InlineData("sprk_event", "sprk_accesspermission")]
    [InlineData("sprk_event", "sprk_sentby")]
    public void AControlColumn_IsNotRefused(string table, string key)
    {
        Ask(table, [key], isSecureRoot: table == "sprk_matter").Should().BeNull();
    }

    [Fact(DisplayName = "Task 015 4b: an empty payload is not refused")]
    public void AnEmptyPayload_IsNotRefused() =>
        Ask("sprk_matter", [], isSecureRoot: true, accessColumns: RecordColumnSets.ContactAccessColumns).Should().BeNull();

    [Fact(DisplayName = "Task 015 4b: as the caller (appOnly false), the secure-root and access-column arms are skipped; the others still fire")]
    public void TheCaller_SkipsTheSecureRootAndAccessColumnArms()
    {
        Ask("sprk_matter", ["sprk_issecure"], appOnly: false, isSecureRoot: true).Should().BeNull();
        Ask("contact", ["sprk_standinggrant"], appOnly: false, accessColumns: RecordColumnSets.ContactAccessColumns).Should().BeNull();

        Ask("sprk_matter", ["sprk_issecure", "ownerid"], appOnly: false, isSecureRoot: true)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "ownerid"));
        Ask("sprk_document", ["sprk_accesspermission"], appOnly: false).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "sprk_accesspermission"));
        Ask("sprk_communication", ["sprk_sentby"], appOnly: false).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby"));
    }

    // ── Fail closed (uac-r2 condition 2) ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null access-column set is Undecided, never no refusal")]
    public void ANullAccessColumnSet_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal("sprk_plaintable", ["sprk_name"], true, false, null, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "sprk_name"));
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null writer-only set is Undecided, never no refusal")]
    public void ANullWriterOnlySet_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal("sprk_plaintable", ["Sprk_Name@odata.bind", "ownerid"], false, false, None, null)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "Sprk_Name@odata.bind"), "the first key, as given");
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): a null table is Undecided; with no keys the column is empty")]
    public void ANullTable_IsUndecided()
    {
        AppOnlyColumnRule.FirstRefusal(null, [], true, false, None, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, string.Empty));
    }

    [Fact(DisplayName = "Task 015 4b: null keys throw")]
    public void NullKeys_Throw()
    {
        var ask = () => AppOnlyColumnRule.FirstRefusal("sprk_plaintable", null!, true, false, None, None);
        ask.Should().Throw<ArgumentNullException>();
    }

    // ── Arm order (uac-r2 condition 2) ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 2): sprk_threadtype, in a thread's access set AND its BFF-owned set, is AccessColumn app-only and BffOwnedCommunication as the caller")]
    public void ArmOrder_AccessColumnBeforeBffOwnedCommunication()
    {
        ThreadAccessColumns.Should().Contain("sprk_threadtype", "the pin needs a column in both sets");
        RecordColumnSets.BffOwnedCommunicationColumns["sprk_communicationthread"].Should().Contain("sprk_threadtype");

        Ask("sprk_communicationthread", ["sprk_threadtype"], appOnly: true, accessColumns: ThreadAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_threadtype"));
        Ask("sprk_communicationthread", ["sprk_threadtype"], appOnly: false, accessColumns: ThreadAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_threadtype"));
    }

    [Fact(DisplayName = "Task 015 4b: a document's narrowing column wins over a D7 link named before it")]
    public void ArmOrder_NarrowingBeforeDocumentLink()
    {
        Ask("sprk_document", ["sprk_parentdocument", "sprk_accesspermission"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "sprk_accesspermission"));
        Ask("sprk_document", ["sprk_filepath", "sprk_parentdocument"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.DocumentLink, "sprk_parentdocument"));
    }

    [Fact(DisplayName = "Task 015 4b: a secure root's column wins over the owner named before it")]
    public void ArmOrder_SecureRootBeforeOwner()
    {
        Ask("sprk_matter", ["ownerid", "sprk_issecure"], isSecureRoot: true)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, "sprk_issecure"));
        Ask("sprk_plaintable", ["sprk_createdbycontact", "ownerid"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "ownerid"), "the owner arm comes before the creator arm");
    }

    // ── Malformed keys (task 015 slice 4b commit 3, uac-r2 proposal B') ─────────────────────────────────────────
    // Every arm runs first on NormalizeColumn(key).Trim(); only when none refused does a key whose RAW form is not well-formed
    // refuse the payload as Malformed, for every identity.

    /// <summary>The malformed forms of a column, each a key whose raw form is not a well-formed write key.</summary>
    private static string[] MalformedFormsOf(string column) =>
    [
        " " + column,                                          // leading space
        column + " ",                                          // trailing space
        column[..5] + " " + column[5..],                       // inner space
        column + " @odata.bind",                               // a space before the suffix
        column + "\uFF20odata.bind",                           // fullwidth ＠
        column + "\u00A0",                                     // a non-breaking space
        column + "@odata.type",                                // another @ suffix
        column + "@OData.Community.Display.V1.FormattedValue", // an annotation suffix
        column + "é",                                          // any other non-ASCII character
    ];

    public static TheoryData<string, string> MalformedKeysNamingNoProtectedColumn()
    {
        var data = new TheoryData<string, string>();
        foreach (var table in new[] { "contact", "sprk_communication", "sprk_plaintable" })
        {
            foreach (var key in MalformedFormsOf("sprk_name"))
                data.Add(table, key);
        }

        return data;
    }

    [Theory(DisplayName = "Task 015 4b commit 3 (B' (c)): a malformed key naming no protected column is refused as Malformed, the key as given, for every identity (must-fire)")]
    [MemberData(nameof(MalformedKeysNamingNoProtectedColumn))]
    public void AMalformedKey_NamingNoProtectedColumn_IsRefusedAsMalformed(string table, string key)
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask(table, ["sprk_description", key], appOnly, accessColumns: table == "contact" ? RecordColumnSets.ContactAccessColumns : null)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, key), $"appOnly={appOnly}");
        }
    }

    /// <summary>
    /// What B' answers for each malformed form of a protected column: the arm's code when <c>NormalizeColumn(key).Trim()</c> is
    /// the column (surrounding whitespace, a non-breaking space, a space before the @, any ASCII @ suffix), otherwise Malformed
    /// (inner whitespace, a fullwidth ＠, which NormalizeColumn does not cut at, and another non-ASCII character).
    /// </summary>
    public static TheoryData<string, string, bool> MalformedFormsOfProtectedColumns()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var (table, column) in new[] { ("contact", "sprk_standinggrant"), ("sprk_communication", "sprk_sentby") })
        {
            foreach (var key in MalformedFormsOf(column))
            {
                var reachesTheArm = ServerOwnedColumnRule.NormalizeColumn(key).Trim() == column;
                data.Add(table, key, reachesTheArm);
            }
        }

        return data;
    }

    [Theory(DisplayName = "Task 015 4b commit 3 (B'): a malformed form of a protected column keeps the arm's code when it normalises to the column, else is Malformed")]
    [MemberData(nameof(MalformedFormsOfProtectedColumns))]
    public void AMalformedFormOfAProtectedColumn_KeepsTheArmsCode_WhenItNormalisesToTheColumn(string table, string key, bool reachesTheArm)
    {
        var isContact = table == "contact";
        var hit = Ask(table, ["sprk_description", key], accessColumns: isContact ? RecordColumnSets.ContactAccessColumns : null);

        hit.Should().Be(reachesTheArm
            ? new AppOnlyColumnHit(isContact ? AppOnlyColumnArm.AccessColumn : AppOnlyColumnArm.BffOwnedCommunication,
                isContact ? "sprk_standinggrant" : "sprk_sentby")
            : new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, key));
    }

    [Fact(DisplayName = "Task 015 4b commit 3 (B'): which malformed forms of a protected column keep the arm's code, pinned")]
    public void WhichMalformedForms_KeepTheArmsCode_ArePinned()
    {
        // Pinned so a change to NormalizeColumn shows here: these normalise (trimmed) to the column; the rest do not.
        MalformedFormsOf("sprk_standinggrant").Where(k => ServerOwnedColumnRule.NormalizeColumn(k).Trim() == "sprk_standinggrant")
            .Should().Equal(
                " sprk_standinggrant", "sprk_standinggrant ", "sprk_standinggrant @odata.bind", "sprk_standinggrant\u00A0",
                "sprk_standinggrant@odata.type", "sprk_standinggrant@OData.Community.Display.V1.FormattedValue");

        Ask("contact", ["sprk_standinggrant\uFF20odata.bind"], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "sprk_standinggrant\uFF20odata.bind"),
                "a fullwidth ＠ is not an @, so the key names no column and is malformed (uac-r2 B' (a), the fullwidth variant)");
        Ask("contact", ["sprk_ standinggrant"], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "sprk_ standinggrant"));
        Ask("sprk_communication", ["sprk_sentbyé"]).Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "sprk_sentbyé"));
    }

    [Theory(DisplayName = "Task 015 4b commit 3: a key with no column (empty, bare _value, __value) is refused as Malformed on every table (must-fire)")]
    [InlineData("contact", "")]
    [InlineData("contact", "_value")]
    [InlineData("contact", "_VALUE")]
    [InlineData("contact", "__value")]
    [InlineData("contact", "_value@odata.bind")]
    [InlineData("contact", "@odata.bind")]
    [InlineData("sprk_communication", "")]
    [InlineData("sprk_communication", "_value")]
    [InlineData("sprk_communication", "__value")]
    [InlineData("sprk_plaintable", "")]
    [InlineData("sprk_plaintable", "_value")]
    [InlineData("sprk_plaintable", "__value")]
    public void AKeyWithNoColumn_IsRefusedAsMalformed(string table, string key)
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask(table, [key], appOnly, accessColumns: table == "contact" ? RecordColumnSets.ContactAccessColumns : null)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, key));
        }
    }

    [Fact(DisplayName = "Task 015 4b commit 3: a null key is refused as Malformed, named as the empty string (must-fire)")]
    public void ANullKey_IsRefusedAsMalformed()
    {
        AppOnlyColumnRule.FirstRefusal("sprk_plaintable", ["sprk_name", null!], true, false, None, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, string.Empty));
    }

    [Fact(DisplayName = "Task 015 4b commit 3 (B'): every arm sees the trimmed-equivalent form of its column and refuses it with its own code (replaces commit 2's pin)")]
    public void EveryArm_SeesTheTrimmedEquivalentForm_WithItsOwnCode()
    {
        // One column per arm, with the inputs that make the arm fire on its plain form.
        var arms = new (string Table, string Column, bool SecureRoot, IReadOnlySet<string>? Access, IReadOnlySet<string>? WriterOnly, AppOnlyColumnArm Arm)[]
        {
            ("sprk_document", "sprk_accesspermission", false, null, null, AppOnlyColumnArm.Narrowing),
            ("sprk_document", "sprk_parentdocument", false, null, null, AppOnlyColumnArm.DocumentLink),
            ("sprk_document", "sprk_filepath", false, null, null, AppOnlyColumnArm.DocumentBffColumn),
            ("sprk_matter", "sprk_issecure", true, null, null, AppOnlyColumnArm.SecureRoot),
            ("contact", "sprk_standinggrant", false, RecordColumnSets.ContactAccessColumns, null, AppOnlyColumnArm.AccessColumn),
            ("sprk_event", "sprk_rulekey", false, null, RecordColumnSets.EventWriterOnlyColumns, AppOnlyColumnArm.WriterOnly),
            ("sprk_communication", "sprk_sentby", false, null, null, AppOnlyColumnArm.BffOwnedCommunication),
            ("sprk_plaintable", "ownerid", false, null, null, AppOnlyColumnArm.Owner),
            ("sprk_plaintable", "sprk_createdbycontact", false, null, null, AppOnlyColumnArm.Creator),
        };

        foreach (var (table, column, secureRoot, access, writerOnly, arm) in arms)
        {
            foreach (var key in new[] { column, " " + column, column + " ", " " + column + " ", column + " @odata.bind", " " + column + "@odata.bind" })
            {
                Ask(table, [key], isSecureRoot: secureRoot, accessColumns: access, writerOnlyColumns: writerOnly)
                    .Should().Be(new AppOnlyColumnHit(arm, column), $"'{key}' on {table} reaches its arm, whichever arm that is");
            }
        }
    }

    [Fact(DisplayName = "Task 015 4b commit 3 (B' (d)): with a malformed key and a protected column in one payload, the arm's code wins in either order")]
    public void AProtectedColumn_WinsOverAMalformedKey_InEitherOrder()
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask("sprk_communication", ["sprk_name\uFF20odata.bind", "sprk_sentby"], appOnly)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby"), "malformed key first");
            Ask("sprk_communication", ["sprk_sentby", "sprk_name\uFF20odata.bind"], appOnly)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby"), "malformed key last");
        }

        Ask("contact", ["sprk_na me", "sprk_standinggrant"], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_standinggrant"));
        Ask("contact", ["sprk_standinggrant", "sprk_na me"], accessColumns: RecordColumnSets.ContactAccessColumns)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "sprk_standinggrant"));
        Ask("sprk_document", ["sprk_name ", "sprk_accesspermission"])
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "sprk_accesspermission"));
    }

    [Fact(DisplayName = "Task 015 4b commit 3 (B'): one clean key and one malformed key are refused, for every identity; the first malformed key is named")]
    public void ACleanKeyAndAMalformedKey_AreRefused_ForEveryIdentity()
    {
        foreach (var appOnly in new[] { true, false })
        {
            Ask("sprk_plaintable", ["sprk_name", "sprk_other "], appOnly)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "sprk_other "));
            Ask("sprk_plaintable", ["sprk_name@odata.type", "sprk_name", "sprk_other "], appOnly)
                .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "sprk_name@odata.type"), "the first malformed key, in payload order");
        }
    }

    [Fact(DisplayName = "Task 015 4b commit 3: a missing input is still Undecided before a malformed key is looked at")]
    public void AMissingInput_IsUndecided_BeforeAMalformedKey()
    {
        AppOnlyColumnRule.FirstRefusal("contact", [" bad key"], true, false, null, None)
            .Should().Be(new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, " bad key"));
    }

    [Theory(DisplayName = "Task 015 4b commit 3: the three well-formed forms are not malformed; they reach the arm (must-not-fire)")]
    [InlineData("contact", "SpRk_StandingGrant", AppOnlyColumnArm.AccessColumn, "sprk_standinggrant")]
    [InlineData("contact", "sprk_StandingGrant@odata.bind", AppOnlyColumnArm.AccessColumn, "sprk_standinggrant")]
    [InlineData("contact", "sprk_standinggrant@ODATA.BIND", AppOnlyColumnArm.AccessColumn, "sprk_standinggrant")]
    [InlineData("contact", "_sprk_standinggrant_value", AppOnlyColumnArm.AccessColumn, "sprk_standinggrant")]
    [InlineData("sprk_communication", "SPRK_SentBy", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    [InlineData("sprk_communication", "sprk_SentBy@odata.bind", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    [InlineData("sprk_communication", "_sprk_sentby_value", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    [InlineData("sprk_communication", "_SPRK_SENTBY_VALUE@odata.bind", AppOnlyColumnArm.BffOwnedCommunication, "sprk_sentby")]
    public void TheWellFormedForms_ReachTheArm(string table, string key, AppOnlyColumnArm arm, string column)
    {
        Ask(table, [key], accessColumns: table == "contact" ? RecordColumnSets.ContactAccessColumns : null)
            .Should().Be(new AppOnlyColumnHit(arm, column));
    }

    [Theory(DisplayName = "Task 015 4b commit 3: the three well-formed forms of a column no arm holds are not refused (must-not-fire)")]
    [InlineData("Sprk_Name")]
    [InlineData("sprk_name@odata.bind")]
    [InlineData("_sprk_name_value")]
    [InlineData("_x")]
    public void TheWellFormedForms_OfAControlColumn_AreNotRefused(string key)
    {
        Ask("sprk_plaintable", ["sprk_other", key]).Should().BeNull();
    }

    [Theory(DisplayName = "Task 015 4b commit 3: the classifier maps a well-formed key exactly as NormalizeColumn does, and refuses a malformed one")]
    [InlineData("Sprk_Name", "sprk_name")]
    [InlineData("sprk_RegardingMatter@odata.bind", "sprk_regardingmatter")]
    [InlineData("_sprk_regardingmatter_value", "sprk_regardingmatter")]
    [InlineData("_SPRK_X_VALUE@odata.bind", "sprk_x")]
    [InlineData("_x", "_x")]
    [InlineData(" sprk_name", null)]
    [InlineData("sprk_name\t", null)]
    [InlineData("sprk_name@odata.bind@odata.bind", null)]
    [InlineData("sprk_name@", null)]
    [InlineData("1sprk_name", null)]
    [InlineData("sprk-name", null)]
    [InlineData("_value", null)]
    [InlineData("__value", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TheClassifier_MatchesNormalizeColumn(string? key, string? expected)
    {
        ServerOwnedColumnRule.TryNormalizeWellFormedColumn(key, out var column).Should().Be(expected is not null);
        column.Should().Be(expected);
        if (expected is not null)
            column.Should().Be(ServerOwnedColumnRule.NormalizeColumn(key!));
    }

    // ── Codes ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b: each arm's code, and the BFF's constants are the shared codes")]
    public void TheCodes_AreTheSharedOnes()
    {
        new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, "c").Code.Should().Be("sdap.access.document_access_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.DocumentLink, "c").Code.Should().Be("sdap.access.document_link_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.DocumentBffColumn, "c").Code.Should().Be("sdap.access.document_bff_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, "c").Code.Should().Be("sdap.access.secure_root_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, "c").Code.Should().Be("sdap.access.access_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, "c").Code.Should().Be("record_update.changed_only_by_its_writer.column");
        new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, "c").Code.Should().Be("sdap.access.communication_bff_column_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Owner, "c").Code.Should().Be("sdap.access.owner_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Creator, "c").Code.Should().Be("sdap.access.creator_server_only");
        new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, "c").Code.Should().Be("sdap.access.column_rule_undecided");
        new AppOnlyColumnHit(AppOnlyColumnArm.Malformed, "c").Code.Should().Be("sdap.access.column_key_malformed");

        InheritedAccessPermission.AppOnlyDocumentWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Narrowing);
        InheritedAccessPermission.AppOnlyDocumentLinkWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.DocumentLink);
        InheritedAccessPermission.AppOnlyDocumentBffColumnWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.DocumentBffColumn);
        InheritedAccessPermission.AppOnlySecureRootWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.SecureRoot);
        InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.AccessColumn);
        RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode.Should().Be(ServerOwnedColumnRule.WriterOnlyColumnCode);
        InheritedAccessPermission.BffOwnedCommunicationColumnReasonCode.Should().Be(AppOnlyColumnRule.Codes.BffOwnedCommunication);
        InheritedAccessPermission.AppOnlyOwnerWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Owner);
        InheritedAccessPermission.AppOnlyCreatorWriteReasonCode.Should().Be(AppOnlyColumnRule.Codes.Creator);
        InheritedAccessPermission.ColumnKeyMalformedReasonCode.Should().Be(AppOnlyColumnRule.Codes.Malformed);
    }

    [Fact(DisplayName = "Task 015 4b: the arms are declared in precedence order, Malformed after the column arms, Undecided last")]
    public void TheArms_AreInPrecedenceOrder()
    {
        Enum.GetValues<AppOnlyColumnArm>().Should().Equal(
            AppOnlyColumnArm.Narrowing, AppOnlyColumnArm.DocumentLink, AppOnlyColumnArm.DocumentBffColumn, AppOnlyColumnArm.SecureRoot,
            AppOnlyColumnArm.AccessColumn, AppOnlyColumnArm.WriterOnly, AppOnlyColumnArm.BffOwnedCommunication, AppOnlyColumnArm.Owner,
            AppOnlyColumnArm.Creator, AppOnlyColumnArm.Malformed, AppOnlyColumnArm.Undecided);
    }
}
