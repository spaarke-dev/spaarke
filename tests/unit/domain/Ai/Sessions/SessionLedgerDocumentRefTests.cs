using FluentAssertions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.Sessions;

/// <summary>The document a new ledger output carries (<see cref="SessionLedger.DocumentRefOf"/>).</summary>
public class SessionLedgerDocumentRefTests
{
    private const string Active = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string Own = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

    [Theory]
    [InlineData(Active, Own, Active)]
    [InlineData(Active, null, Active)]
    [InlineData(null, Own, Own)]
    [InlineData(null, "7C9E6679742540DE944BE07FC1F90AE7", Own)]
    [InlineData(null, null, SessionLedger.NoDocument)]
    // A stored file without a document record is not "no document": the session's own document decides.
    [InlineData(null, "01ABCDEFGHIJKLMNOPQRSTUVWXYZ234567", null)]
    public void IsTheActiveDocument_ElseTheSessionsDocument_ElseNone(string? active, string? own, string? expected) =>
        SessionLedger.DocumentRefOf(new ChatSession("s", "t", own, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [])
        {
            ActiveDocument = active is null ? null : new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: active),
        }).Should().Be(expected);
}
