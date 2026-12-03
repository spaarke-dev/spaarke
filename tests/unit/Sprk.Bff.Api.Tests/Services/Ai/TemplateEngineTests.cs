using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// Unit tests for TemplateEngine.
/// Tests variable substitution, nested access, and edge cases.
/// </summary>
public class TemplateEngineTests
{
    private readonly TemplateEngine _engine;
    private readonly Mock<ILogger<TemplateEngine>> _loggerMock;

    public TemplateEngineTests()
    {
        _loggerMock = new Mock<ILogger<TemplateEngine>>();
        _engine = new TemplateEngine(_loggerMock.Object);
    }

    #region ConvertJsonElement numbers (#3432)

    [Fact]
    public void ConvertJsonElement_SixteenDigitInteger_RendersInFull()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"accountNumber\":1234567890123456}");
        var context = (Dictionary<string, object?>)TemplateEngine.ConvertJsonElement(doc.RootElement)!;

        context["accountNumber"].Should().BeOfType<long>().Which.Should().Be(1234567890123456L);
        _engine.Render("Acct {{accountNumber}}", context).Should().Be("Acct 1234567890123456");
    }

    [Fact]
    public void ConvertJsonElement_FractionalNumber_StillRendersAsBefore()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"rate\":1500.25}");
        var context = (Dictionary<string, object?>)TemplateEngine.ConvertJsonElement(doc.RootElement)!;

        context["rate"].Should().BeOfType<double>().Which.Should().Be(1500.25);
        _engine.Render("{{rate}}", context).Should().Be("1500.25");
    }

    #endregion

    #region Simple Variable Substitution

    [Fact]
    public void Render_SimpleVariable_SubstitutesCorrectly()
    {
        // Arrange
        var template = "Hello {{name}}!";
        var context = new Dictionary<string, object?> { ["name"] = "World" };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Hello World!");
    }

    [Fact]
    public void Render_MultipleVariables_SubstitutesAll()
    {
        // Arrange
        var template = "{{greeting}} {{name}}, you have {{count}} messages.";
        var context = new Dictionary<string, object?>
        {
            ["greeting"] = "Hello",
            ["name"] = "John",
            ["count"] = 5
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Hello John, you have 5 messages.");
    }

    [Fact]
    public void Render_SameVariableMultipleTimes_SubstitutesAll()
    {
        // Arrange
        var template = "{{name}} said hello. {{name}} then left.";
        var context = new Dictionary<string, object?> { ["name"] = "Alice" };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Alice said hello. Alice then left.");
    }

    #endregion

    #region Nested Object Access

    [Fact]
    public void Render_NestedObject_AccessesPropertyCorrectly()
    {
        // Arrange
        var template = "The document has {{analysis.parties}} parties.";
        var context = new Dictionary<string, object?>
        {
            ["analysis"] = new { parties = 3 }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("The document has 3 parties.");
    }

    [Fact]
    public void Render_DeeplyNestedObject_AccessesCorrectly()
    {
        // Arrange
        var template = "Value: {{node.output.data.value}}";
        var context = new Dictionary<string, object?>
        {
            ["node"] = new
            {
                output = new
                {
                    data = new { value = "deep" }
                }
            }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Value: deep");
    }

    [Fact]
    public void Render_NestedDictionary_AccessesCorrectly()
    {
        // Arrange
        var template = "Result: {{analysis.summary}}";
        var context = new Dictionary<string, object?>
        {
            ["analysis"] = new Dictionary<string, object>
            {
                ["summary"] = "Document analyzed successfully"
            }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Result: Document analyzed successfully");
    }

    #endregion

    #region Missing Variables (Graceful Handling)

    [Fact]
    public void Render_MissingVariable_RendersEmptyString()
    {
        // Arrange
        var template = "Hello {{name}}!";
        var context = new Dictionary<string, object?>();

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Hello !");
    }

    [Fact]
    public void Render_MissingNestedProperty_RendersEmptyString()
    {
        // Arrange
        var template = "Value: {{node.output.missing}}";
        var context = new Dictionary<string, object?>
        {
            ["node"] = new { output = new { exists = true } }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Value: ");
    }

    [Fact]
    public void Render_NullValue_RendersEmptyString()
    {
        // Arrange
        var template = "Value: {{value}}";
        var context = new Dictionary<string, object?> { ["value"] = null };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Value: ");
    }

    [Fact]
    public void Render_NullContext_RendersTemplateWithEmptyVariables()
    {
        // Arrange
        var template = "Hello {{name}}!";

        // Act
        var result = _engine.Render(template, (IDictionary<string, object?>)null!);

        // Assert
        result.Should().Be("Hello !");
    }

    #endregion

    #region Edge Cases

    [Fact]
    public void Render_EmptyTemplate_ReturnsEmpty()
    {
        // Arrange
        var context = new Dictionary<string, object?> { ["name"] = "test" };

        // Act
        var result = _engine.Render(string.Empty, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_NullTemplate_ReturnsEmpty()
    {
        // Arrange
        var context = new Dictionary<string, object?> { ["name"] = "test" };

        // Act
        var result = _engine.Render(null!, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_NoVariables_ReturnsOriginalTemplate()
    {
        // Arrange
        var template = "Plain text without variables.";
        var context = new Dictionary<string, object?> { ["unused"] = "value" };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Plain text without variables.");
    }

    [Fact]
    public void Render_SpecialCharacters_PreservesContent()
    {
        // Arrange
        var template = "Special: {{content}}";
        var context = new Dictionary<string, object?>
        {
            ["content"] = "<script>alert('xss')</script>"
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert - NoEscape is set, so special chars are preserved
        result.Should().Be("Special: <script>alert('xss')</script>");
    }

    #endregion

    #region Generic Render<T>

    [Fact]
    public void RenderGeneric_WithObject_UsesProperties()
    {
        // Arrange
        var template = "Name: {{Name}}, Age: {{Age}}";
        var context = new { Name = "John", Age = 30 };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Name: John, Age: 30");
    }

    [Fact]
    public void RenderGeneric_NullContext_RendersEmptyVariables()
    {
        // Arrange
        var template = "Hello {{Name}}!";

        // Act
        var result = _engine.Render<object>(template, null!);

        // Assert
        result.Should().Be("Hello !");
    }

    #endregion

    #region HasVariables

    [Fact]
    public void HasVariables_WithVariables_ReturnsTrue()
    {
        // Arrange
        var template = "Hello {{name}}!";

        // Act
        var result = _engine.HasVariables(template);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void HasVariables_WithoutVariables_ReturnsFalse()
    {
        // Arrange
        var template = "Plain text.";

        // Act
        var result = _engine.HasVariables(template);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void HasVariables_EmptyTemplate_ReturnsFalse()
    {
        // Act
        var result = _engine.HasVariables(string.Empty);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void HasVariables_NullTemplate_ReturnsFalse()
    {
        // Act
        var result = _engine.HasVariables(null!);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region GetVariableNames

    [Fact]
    public void GetVariableNames_SingleVariable_ReturnsName()
    {
        // Arrange
        var template = "Hello {{name}}!";

        // Act
        var result = _engine.GetVariableNames(template);

        // Assert
        result.Should().ContainSingle().Which.Should().Be("name");
    }

    [Fact]
    public void GetVariableNames_MultipleVariables_ReturnsAll()
    {
        // Arrange
        var template = "{{greeting}} {{name}}, count: {{count}}";

        // Act
        var result = _engine.GetVariableNames(template);

        // Assert
        result.Should().HaveCount(3);
        result.Should().Contain("greeting");
        result.Should().Contain("name");
        result.Should().Contain("count");
    }

    [Fact]
    public void GetVariableNames_NestedVariable_ReturnsRootName()
    {
        // Arrange
        var template = "Value: {{node.output.data}}";

        // Act
        var result = _engine.GetVariableNames(template);

        // Assert
        result.Should().ContainSingle().Which.Should().Be("node");
    }

    [Fact]
    public void GetVariableNames_DuplicateVariable_ReturnsUnique()
    {
        // Arrange
        var template = "{{name}} and {{name}} again";

        // Act
        var result = _engine.GetVariableNames(template);

        // Assert
        result.Should().ContainSingle().Which.Should().Be("name");
    }

    [Fact]
    public void GetVariableNames_NoVariables_ReturnsEmpty()
    {
        // Arrange
        var template = "Plain text.";

        // Act
        var result = _engine.GetVariableNames(template);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void GetVariableNames_EmptyTemplate_ReturnsEmpty()
    {
        // Act
        var result = _engine.GetVariableNames(string.Empty);

        // Assert
        result.Should().BeEmpty();
    }

    #endregion

    #region Default Helper (FR-3H1.1)

    // Covers acceptance criteria for R3 task 001 / FR-3H1.1 / AC-H1.1:
    // {{default X "Y"}} returns X if non-empty, else "Y".
    // Replaces broken `{{X ?? 'Y'}}` usage in playbook configs.

    [Fact]
    public void Render_DefaultHelper_NonEmptyValue_ReturnsValue()
    {
        // Arrange — AC: {{default "X" "Y"}} renders "X"
        var template = "{{default name 'fallback'}}";
        var context = new Dictionary<string, object?> { ["name"] = "X" };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("X");
    }

    [Fact]
    public void Render_DefaultHelper_EmptyString_ReturnsFallback()
    {
        // Arrange — AC: {{default "" "Y"}} renders "Y"
        var template = "{{default name 'Y'}}";
        var context = new Dictionary<string, object?> { ["name"] = "" };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Y");
    }

    [Fact]
    public void Render_DefaultHelper_NullValue_ReturnsFallback()
    {
        // Arrange — AC: {{default null "Y"}} renders "Y"
        var template = "{{default name 'Y'}}";
        var context = new Dictionary<string, object?> { ["name"] = null };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Y");
    }

    [Fact]
    public void Render_DefaultHelper_MissingVariable_ReturnsFallback()
    {
        // Arrange — AC: {{default undefinedVar "Y"}} renders "Y"
        var template = "{{default undefinedVar 'Y'}}";
        var context = new Dictionary<string, object?>(); // undefinedVar not in context

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Y");
    }

    [Fact]
    public void Render_DefaultHelper_InsideLargerTemplate_SubstitutesCorrectly()
    {
        // Arrange — realistic playbook-style usage (motivation for FR-3H1.1)
        var template = "Hello {{default name 'friend'}}, your role is {{default role 'guest'}}.";
        var context = new Dictionary<string, object?>
        {
            ["name"] = "Alice",
            ["role"] = null
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Hello Alice, your role is guest.");
    }

    #endregion

    #region JoinIds Helper (FR-1B.2 + FR-3H1.2)

    // Covers acceptance criteria for R3 task 002 / FR-1B.2 / FR-3H1.2 / AC-1B.2 / AC-H1.1:
    // {{joinIds arr}} produces a comma-separated list. NOT for FetchXML (ISS-018, #1452): Dataverse ignores the value
    // attribute of a list operator; FetchXML uses fetchInGuids (region below).
    // Single implementation shared between FR-1B.2 (LookupUserMembership consumers)
    // and FR-3H1.2 (Workstream H1 template helpers).

    [Fact]
    public void Render_JoinIdsHelper_ArrayOfStrings_RendersCommaSeparated()
    {
        // Arrange — AC: {{joinIds ['a','b','c']}} → "a,b,c"
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = new List<string> { "a", "b", "c" }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("a,b,c");
    }

    [Fact]
    public void Render_JoinIdsHelper_ArrayOfGuids_RendersCommaSeparated()
    {
        // Arrange — realistic LookupUserMembership output: List<Guid>
        var g1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var g2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = new List<Guid> { g1, g2 }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert — Guid.ToString() default is "D" format (lowercase hex w/ hyphens, no braces)
        result.Should().Be($"{g1},{g2}");
    }

    [Fact]
    public void Render_JoinIdsHelper_EmptyArray_RendersEmpty()
    {
        // Arrange — AC: {{joinIds []}} → ""
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = new List<string>()
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_JoinIdsHelper_NullArray_RendersEmpty()
    {
        // Arrange — AC: {{joinIds null}} → ""
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = null
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_JoinIdsHelper_UnresolvedBinding_RendersEmpty()
    {
        // Arrange — Handlebars.NET passes UndefinedBindingResult (NOT null) for unresolved
        // variables (per task 001 empirical finding). Helper must treat that as empty.
        var template = "{{joinIds undefinedIds}}";
        var context = new Dictionary<string, object?>(); // undefinedIds not in context

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_JoinIdsHelper_StringValue_RendersEmpty()
    {
        // Arrange — defensive: caller passed a scalar string, not an enumerable.
        // String is technically IEnumerable<char>, but we exclude it (FetchXML IN
        // expects discrete IDs, not characters of an ID).
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = "abc"
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Render_JoinIdsHelper_MixedArray_PreservesOrderAndStringification()
    {
        // Arrange — heterogeneous List<object> (e.g., from JSON-deserialized array)
        var template = "{{joinIds ids}}";
        var context = new Dictionary<string, object?>
        {
            ["ids"] = new List<object?> { "alpha", 42, Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc") }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("alpha,42,cccccccc-cccc-cccc-cccc-cccccccccccc");
    }

    #endregion

    #region fetchInGuids Helper (ISS-018, #1452, D-77)

    // The joinIds FetchXML test this region replaces asserted `in value="a,b"` — the shape Dataverse reads as an EMPTY
    // list (every notification playbook failed on it in dev). fetchInGuids writes one <value> child per id.

    private const string Empty = "<value>00000000-0000-0000-0000-000000000000</value>";
    private const string A = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string B = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";

    private string RenderFetchInGuids(object? ids) =>
        _engine.Render("{{fetchInGuids ids}}", new Dictionary<string, object?> { ["ids"] = ids });

    [Fact]
    public void FetchInGuids_ManyIds_OneValueChildPerId_Sorted()
    {
        RenderFetchInGuids(new List<object?> { B, A }).Should().Be($"<value>{A}</value><value>{B}</value>");
    }

    [Fact]
    public void FetchInGuids_OneId_OneValueChild()
    {
        RenderFetchInGuids(new List<Guid> { Guid.Parse(A) }).Should().Be($"<value>{A}</value>");
    }

    [Fact]
    public void FetchInGuids_DuplicatesAndCase_AreCollapsed()
    {
        RenderFetchInGuids(new List<object?> { A, A.ToUpperInvariant(), "{" + A + "}" }).Should().Be($"<value>{A}</value>");
    }

    [Fact]
    public void FetchInGuids_EmptyList_SelectsNothing()
    {
        RenderFetchInGuids(new List<object?>()).Should().Be(Empty);
    }

    [Fact]
    public void FetchInGuids_NullOrUnresolvedOrScalar_SelectsNothing()
    {
        RenderFetchInGuids(null).Should().Be(Empty);
        _engine.Render("{{fetchInGuids missing.ids}}", new Dictionary<string, object?>()).Should().Be(Empty);
        RenderFetchInGuids(A).Should().Be(Empty, "a bare string is a scalar, not a list");
    }

    [Fact]
    public void FetchInGuids_AnyNonGuidElement_SelectsNothing_NeverAPartialList()
    {
        RenderFetchInGuids(new List<object?> { A, "not-a-guid" }).Should().Be(Empty);
        RenderFetchInGuids(new List<object?> { A, null }).Should().Be(Empty);
    }

    [Fact]
    public void FetchInGuids_InjectionString_NeverReachesTheMarkup()
    {
        var hostile = A + "\"/><condition attribute=\"ownerid\" operator=\"not-null\"/><x a=\"";
        RenderFetchInGuids(new List<object?> { hostile }).Should().Be(Empty);
    }

    [Fact]
    public void FetchInGuids_InACondition_RendersAWellShapedInList()
    {
        var xml = _engine.Render(
            "<fetch><entity name=\"sprk_event\"><filter><condition attribute=\"sprk_regardingmatter\" operator=\"in\">{{fetchInGuids myMatters.ids}}</condition></filter></entity></fetch>",
            new Dictionary<string, object?> { ["myMatters"] = new { ids = new List<string> { A, B } } });

        var condition = System.Xml.Linq.XDocument.Parse(xml).Descendants("condition").Single();
        condition.Attribute("value").Should().BeNull();
        condition.Elements("value").Select(v => v.Value).Should().Equal(A, B);
        Sprk.Bff.Api.Services.Ai.Nodes.FetchXmlShapeValidator.Validate(xml).Should().BeEmpty();
    }

    [Fact]
    public void LookupHelper_ReadsAnAliasedColumnKey_ThatADottedPathCannot()
    {
        // QueryDataverse output keys a link-entity column as "alias.column" (e.g. "m.sprk_mattername"); the repo
        // notification templates read it with {{lookup item 'm.sprk_mattername'}} (they used {{item.m_sprk_mattername}},
        // which never resolved).
        var item = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>("{\"m.sprk_mattername\":\"Acme v. Beta\"}");
        _engine.Render("{{lookup item 'm.sprk_mattername'}}", new Dictionary<string, object?> { ["item"] = item })
            .Should().Be("Acme v. Beta");
    }

    #endregion

    #region Real-World Playbook Scenarios

    [Fact]
    public void Render_EmailTemplate_SubstitutesPlaybookData()
    {
        // Arrange - Real playbook scenario: email with analysis results
        var template = @"Dear {{recipient.name}},

Your document analysis is complete.

Summary: {{analysis.summary}}
Key parties identified: {{analysis.parties}}

Regards,
{{sender.name}}";

        var context = new Dictionary<string, object?>
        {
            ["recipient"] = new { name = "John Smith" },
            ["analysis"] = new
            {
                summary = "Contract analyzed successfully",
                parties = "Acme Corp, Widget Inc"
            },
            ["sender"] = new { name = "AI Assistant" }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Contain("Dear John Smith,");
        result.Should().Contain("Summary: Contract analyzed successfully");
        result.Should().Contain("Key parties identified: Acme Corp, Widget Inc");
        result.Should().Contain("Regards,");
        result.Should().Contain("AI Assistant");
    }

    [Fact]
    public void Render_TaskDescription_SubstitutesNodeOutputs()
    {
        // Arrange - Real playbook scenario: create task with node outputs
        var template = "Review document: {{extract_entities.output.documentName}} - {{summarize.output.summary}}";

        var context = new Dictionary<string, object?>
        {
            ["extract_entities"] = new
            {
                output = new { documentName = "Contract_2024.pdf" }
            },
            ["summarize"] = new
            {
                output = new { summary = "5-year service agreement" }
            }
        };

        // Act
        var result = _engine.Render(template, context);

        // Assert
        result.Should().Be("Review document: Contract_2024.pdf - 5-year service agreement");
    }

    #endregion

    #region R7 Wave 11 Task 112 — Custom Handlebars helpers (Option B Layer 1)

    // {{json X}}

    [Fact]
    public void JsonHelper_WithObject_SerializesToJson()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["data"] = new { name = "Alice", age = 30 }
        };
        var result = _engine.Render("{{json data}}", ctx);
        result.Should().Contain("\"name\":\"Alice\"").And.Contain("\"age\":30");
    }

    [Fact]
    public void JsonHelper_WithNull_ReturnsLiteralNull()
    {
        var ctx = new Dictionary<string, object?> { ["x"] = null };
        var result = _engine.Render("{{json x}}", ctx);
        result.Should().Be("null");
    }

    [Fact]
    public void JsonHelper_WithMissingBinding_ReturnsLiteralNull()
    {
        var result = _engine.Render("{{json nonexistent}}", new Dictionary<string, object?>());
        result.Should().Be("null");
    }

    // {{map COLL 'field'}}

    [Fact]
    public void MapHelper_WithDictionaryItems_ExtractsField()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["items"] = new List<object?>
            {
                new Dictionary<string, object?> { ["name"] = "Alice" },
                new Dictionary<string, object?> { ["name"] = "Bob" }
            }
        };
        var result = _engine.Render("{{json (map items 'name')}}", ctx);
        result.Should().Contain("\"Alice\"").And.Contain("\"Bob\"");
    }

    [Fact]
    public void MapHelper_WithDottedPath_TraversesNestedField()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["items"] = new List<object?>
            {
                new Dictionary<string, object?> { ["matter"] = new Dictionary<string, object?> { ["name"] = "Acme" } },
                new Dictionary<string, object?> { ["matter"] = new Dictionary<string, object?> { ["name"] = "Beta" } }
            }
        };
        var result = _engine.Render("{{json (map items 'matter.name')}}", ctx);
        result.Should().Contain("\"Acme\"").And.Contain("\"Beta\"");
    }

    [Fact]
    public void MapHelper_WithEmptyCollection_ReturnsEmptyArray()
    {
        var ctx = new Dictionary<string, object?> { ["items"] = new List<object?>() };
        var result = _engine.Render("{{json (map items 'name')}}", ctx);
        result.Should().Be("[]");
    }

    // {{flatten COLL}}

    [Fact]
    public void FlattenHelper_FlattensArrayOfArrays()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["nested"] = new List<object?>
            {
                new List<object?> { "a", "b" },
                new List<object?> { "c" }
            }
        };
        var result = _engine.Render("{{json (flatten nested)}}", ctx);
        result.Should().Contain("\"a\"").And.Contain("\"b\"").And.Contain("\"c\"");
    }

    // {{distinct COLL}}

    [Fact]
    public void DistinctHelper_PreservesFirstOccurrenceOrder_CaseInsensitive()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["names"] = new List<object?> { "Alice", "Bob", "alice", "Charlie", "BOB" }
        };
        var result = _engine.Render("{{json (distinct names)}}", ctx);
        result.Should().Contain("\"Alice\"").And.Contain("\"Bob\"").And.Contain("\"Charlie\"");
        // "alice" + "BOB" deduplicated case-insensitively (preserves first occurrence)
        result.Should().NotContain("\"alice\"").And.NotContain("\"BOB\"");
    }

    // {{concat A B C}}

    [Fact]
    public void ConcatHelper_ConcatenatesMultipleEnumerables()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["a"] = new List<object?> { "x", "y" },
            ["b"] = new List<object?> { "z" }
        };
        var result = _engine.Render("{{json (concat a b)}}", ctx);
        result.Should().Contain("\"x\"").And.Contain("\"y\"").And.Contain("\"z\"");
    }

    // {{join SEP A B}}

    [Fact]
    public void JoinHelper_JoinsWithSeparator()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["parts"] = new List<object?> { "a", "b", "c" }
        };
        var result = _engine.Render("{{join ', ' parts}}", ctx);
        result.Should().Be("a, b, c");
    }

    [Fact]
    public void JoinHelper_WithMultipleEnumerableArgs_ConcatenatesThenJoins()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["a"] = new List<object?> { "1", "2" },
            ["b"] = new List<object?> { "3" }
        };
        var result = _engine.Render("{{join '|' a b}}", ctx);
        result.Should().Be("1|2|3");
    }

    // Subexpression composition — the load-bearing case

    // {{flatMap COLL 'nested.path'}} — R7 Wave 11 T113

    [Fact]
    public void FlatMapHelper_ExpandsArrayOfArrayObjects()
    {
        // Mirrors the DAILY-BRIEFING-NARRATE allowList pattern that previously required
        // inline lambda syntax: `(lambda c (map c.items 'regardingName'))`.
        var ctx = new Dictionary<string, object?>
        {
            ["categories"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["items"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["regardingName"] = "Acme" },
                        new Dictionary<string, object?> { ["regardingName"] = "Beta" }
                    }
                },
                new Dictionary<string, object?>
                {
                    ["items"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["regardingName"] = "Gamma" }
                    }
                }
            }
        };
        var result = _engine.Render("{{json (flatMap categories 'items.regardingName')}}", ctx);
        result.Should().Contain("\"Acme\"").And.Contain("\"Beta\"").And.Contain("\"Gamma\"");
    }

    [Fact]
    public void FlatMapHelper_WithEmptyCollection_ReturnsEmptyArray()
    {
        var ctx = new Dictionary<string, object?> { ["categories"] = new List<object?>() };
        var result = _engine.Render("{{json (flatMap categories 'items.x')}}", ctx);
        result.Should().Be("[]");
    }

    [Fact]
    public void FlatMapHelper_WithMissingPath_SkipsNullEntries()
    {
        var ctx = new Dictionary<string, object?>
        {
            ["categories"] = new List<object?>
            {
                new Dictionary<string, object?> { ["items"] = null },
                new Dictionary<string, object?> { ["items"] = new List<object?> { "a" } }
            }
        };
        var result = _engine.Render("{{json (flatMap categories 'items')}}", ctx);
        // Null path skipped, "a" makes it through
        result.Should().Contain("\"a\"");
    }

    [Fact]
    public void SubexpressionComposition_DistinctConcatMapAcrossTwoCollections_Works()
    {
        // Mirrors the DAILY-BRIEFING-NARRATE ValidateEntityNames allowList pattern (simplified).
        var ctx = new Dictionary<string, object?>
        {
            ["priorityItems"] = new List<object?>
            {
                new Dictionary<string, object?> { ["regardingName"] = "Acme Litigation" },
                new Dictionary<string, object?> { ["regardingName"] = "Beta Matter" }
            },
            ["recentItems"] = new List<object?>
            {
                new Dictionary<string, object?> { ["regardingName"] = "Acme Litigation" },
                new Dictionary<string, object?> { ["regardingName"] = "Gamma Project" }
            }
        };
        var result = _engine.Render(
            "{{json (distinct (concat (map priorityItems 'regardingName') (map recentItems 'regardingName')))}}",
            ctx);
        result.Should().Contain("Acme Litigation");
        result.Should().Contain("Beta Matter");
        result.Should().Contain("Gamma Project");
        // Deduplicated — "Acme Litigation" appears only once
        var acmeCount = result.Split("Acme Litigation").Length - 1;
        acmeCount.Should().Be(1);
    }

    #endregion
}
