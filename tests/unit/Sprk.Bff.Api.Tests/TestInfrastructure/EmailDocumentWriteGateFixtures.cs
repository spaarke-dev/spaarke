using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarkeai-word-add-in-r1 task 156c — the <see cref="EmailDocumentWriteGate"/> a writer test passes when it is NOT about email
/// documents: a REAL gate over an app-only read that answers every document as linked to no communication, so a document's
/// link change is the writer's own (OwnRefile). A writer given no gate refuses every document link change (fail closed).
/// </summary>
internal static class EmailDocumentWriteGateFixtures
{
    /// <summary>A gate under which no document is an email document.</summary>
    internal static EmailDocumentWriteGate NoEmailDocuments()
    {
        var unlinked = new Mock<IGenericEntityService>();
        unlinked
            .Setup(a => a.RetrieveAsync("sprk_document", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id));
        return new EmailDocumentWriteGate(unlinked.Object, NullLogger<EmailDocumentWriteGate>.Instance);
    }

    /// <summary>
    /// The impersonated read a writer test passes when visibility is NOT what it is about (task 156c: a person's document link
    /// change is read as that person before the gate): every document is visible. Strict: any other read throws.
    /// </summary>
    internal static IImpersonatedCommunicationQuery SeesEveryDocument()
    {
        var query = new Mock<IImpersonatedCommunicationQuery>(MockBehavior.Strict);
        query
            .Setup(q => q.QueryAsync(
                It.Is<string>(s => s == "sprk_documents"), It.Is<string?>(o => o != null && o.Contains("sprk_documentid eq")),
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Dictionary<string, System.Text.Json.JsonElement>()]);
        return query.Object;
    }
}
