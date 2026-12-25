using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Models.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.Models;

/// <summary>
/// spaarkeai-word-add-in-r1 task 155a (D4): <see cref="SaveResponse.EmailFiledTo"/> is an ADDITIVE member — it names the record an
/// email save filed the email's documents to (when that is not the pane's pick), serialised camelCase, and it is OMITTED when null
/// so a client that does not know the field sees exactly the payload it saw before. KEEP path: tests/unit/** (ADR-038 §2, pure
/// serialisation contract; the save endpoints serialise with the web defaults).
/// </summary>
public class SaveResponseEmailFiledToTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void EmailFiledTo_WhenSet_SerialisesCamelCase_WithItsTypeIdAndName()
    {
        var id = Guid.Parse("155a155a-0000-4000-8000-0000000000a1");
        var response = new SaveResponse
        {
            Success = true,
            EmailFiledTo = new EmailFiledToReference { EntityType = "sprk_matter", Id = id, Name = "Acme v. Roe" },
        };

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, Web));

        var filedTo = json.RootElement.GetProperty("emailFiledTo");
        filedTo.GetProperty("entityType").GetString().Should().Be("sprk_matter");
        filedTo.GetProperty("id").GetGuid().Should().Be(id);
        filedTo.GetProperty("name").GetString().Should().Be("Acme v. Roe");
    }

    [Fact]
    public void EmailFiledTo_WhenNull_IsOmitted_SoTheAnswerIsAsItWasForEveryClient()
    {
        var response = new SaveResponse { Success = true, EmailFiling = EmailFilingOutcome.Filed };

        var text = JsonSerializer.Serialize(response, Web);

        text.Should().NotContain("emailFiledTo");
        text.Should().Contain("\"emailFiling\":\"Filed\"", "task 131's member is unchanged");
    }
}
