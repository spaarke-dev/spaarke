using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// The emails and documents a candidate's facts were read from, as the caller sees them: the REAL
/// <see cref="CommunicationThreadReadService"/> over the impersonated-query seam, and the document authorization service. A part that is in
/// neither set is gone or unreadable.
/// </summary>
internal sealed class CandidateSourceWorld
{
    internal static readonly Guid Email = Guid.Parse("50000000-0000-4000-8000-0000000000e1");
    internal static readonly Guid Attachment = Guid.Parse("50000000-0000-4000-8000-0000000000d1");

    public HashSet<Guid> ReadableEmails { get; } = [Email];

    public HashSet<Guid> ReadableDocuments { get; } = [Attachment];

    /// <summary>When set, every source check throws.</summary>
    public bool Faults { get; set; }

    public List<Guid> EmailChecks { get; } = [];

    public List<Guid> DocumentChecks { get; } = [];

    internal static ExtractedFact EmailFact(string name, string value) =>
        new(name, value, new GroundingSpan(CandidateSourcePart.Email(Email).ToRef(), 0, value.Length));

    internal static ExtractedFact AttachmentFact(string name, string value) =>
        new(name, value, new GroundingSpan(CandidateSourcePart.Document(Attachment).ToRef(), 5, value.Length));

    /// <summary>Registers both readers. The caller resolvers are the host's own registrations.</summary>
    public void AddTo(IServiceCollection services)
    {
        var query = new Mock<IImpersonatedCommunicationQuery>(MockBehavior.Strict);
        query.Setup(q => q.QueryAsync("sprk_communications", It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string? odata, Guid _, CancellationToken _) => Task.FromResult(Rows(odata!)));

        var documents = new Mock<IAiAuthorizationService>(MockBehavior.Strict);
        documents.Setup(d => d.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .Returns((ClaimsPrincipal _, IReadOnlyList<Guid> ids, HttpContext _, CancellationToken _) =>
            {
                DocumentChecks.AddRange(ids);
                if (Faults)
                    throw new HttpRequestException("down");
                return Task.FromResult(ids.All(ReadableDocuments.Contains) ? AuthorizationResult.Authorized(ids) : AuthorizationResult.Denied("no read"));
            });

        services.RemoveAll<IAiAuthorizationService>();
        services.AddSingleton(documents.Object);
        services.RemoveAll<CommunicationThreadReadService>();
        services.AddScoped(sp => new CommunicationThreadReadService(
            query.Object,
            new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
            sp.GetRequiredService<ICallerSystemUserResolver>(),
            sp.GetRequiredService<ISystemUserIdentityResolver>(),
            NullLogger<CommunicationThreadReadService>.Instance));
    }

    private IReadOnlyList<Dictionary<string, JsonElement>> Rows(string odata)
    {
        var id = Guid.Parse(odata[(odata.IndexOf(" eq ", StringComparison.Ordinal) + 4)..odata.IndexOf("&$top", StringComparison.Ordinal)]);
        EmailChecks.Add(id);
        if (Faults)
            throw new HttpRequestException("down");
        return ReadableEmails.Contains(id)
            ? [new Dictionary<string, JsonElement> { ["sprk_communicationid"] = JsonSerializer.SerializeToElement(id.ToString("D")) }]
            : [];
    }
}
